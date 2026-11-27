using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Gubb.Testing.Protocol;
using Microsoft.Win32.SafeHandles;

namespace Gubb.Testing;

public static partial class GubbTest
{
    private const string ReceiptKey = "Gubb.Testing.Receipt";
    private const int MaximumOutput = 16_384;
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(2);

    public static GubbTestReceipt? GetReceipt(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Data[ReceiptKey] as GubbTestReceipt;
    }

    public static async Task<GubbTestReceipt> RunAsync(string executable, Func<GubbTestApp, CancellationToken, Task> script,
        GubbTestOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        ArgumentNullException.ThrowIfNull(script);
        options ??= new GubbTestOptions();
        ValidateTimeout(options.ReadyTimeout, nameof(options.ReadyTimeout));
        ValidateTimeout(options.ActionTimeout, nameof(options.ActionTimeout));
        ValidateTimeout(options.CloseTimeout, nameof(options.CloseTimeout));
        string path = Path.GetFullPath(executable);
        string directory = options.WorkingDirectory is { } workingDirectory
            ? Path.GetFullPath(workingDirectory) : Path.GetDirectoryName(path)!;
        string[] arguments = options.Arguments.ToArray();

        string sessionId = Guid.NewGuid().ToString("N");
        string pipeName = $"gubb-test-{sessionId}";
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string Clean(string text) => text.Replace(secret, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(pipeName, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(sessionId, "[redacted]", StringComparison.OrdinalIgnoreCase);

        var stdout = new OutputCapture(secret, pipeName, sessionId);
        var stderr = new OutputCapture(secret, pipeName, sessionId);
        using var runLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var readyTimeout = new CancellationTokenSource(options.ReadyTimeout);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(runLifetime.Token, readyTimeout.Token);
        using var drainLifetime = new CancellationTokenSource();
        FileStream? desktopLease = null;
        Process? child = null;
        SafeProcessHandle? childHandle = null;
        NamedPipeServerStream? pipe = null;
        Win32GubbTestSession? session = null;
        Task? exit = null;
        Task? scriptTask = null;
        Task? drains = null;
        uint? processId = null;
        bool childStarted = false;
        Exception? failure = null;
        string phase = "launch preparation";

        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Gubb.Testing currently requires Win32.");
            if (!File.Exists(path)) throw new FileNotFoundException("Gubb application executable was not found.", path);
            phase = "desktop lease";
            desktopLease = await Win32TestDesktop.AcquireAsync(ready.Token).ConfigureAwait(false);

            phase = "child launch";
            ready.Token.ThrowIfCancellationRequested();
            pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var start = new ProcessStartInfo(path)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            start.Environment[TestingProtocol.PipeEnvironment] = pipeName;
            start.Environment[TestingProtocol.SessionEnvironment] = sessionId;
            start.Environment[TestingProtocol.SecretEnvironment] = secret;
            child = new Process { StartInfo = start };
            if (!child.Start()) throw new InvalidOperationException("Windows did not start a new child process.");
            childStarted = true;
            childHandle = child.SafeHandle;
            processId = (uint)child.Id;
            exit = child.WaitForExitAsync();
            drains = Task.WhenAll(stdout.DrainAsync(child.StandardOutput, drainLifetime.Token),
                stderr.DrainAsync(child.StandardError, drainLifetime.Token));

            phase = "observation authentication";
            await UntilExitAsync(AuthenticateAsync(pipe, processId.Value, sessionId, secret, ready.Token),
                exit, child, phase, ready.Token).ConfigureAwait(false);

            phase = "window readiness";
            session = new Win32GubbTestSession(pipe, processId.Value, options.ActionTimeout, runLifetime.Token, Clean,
                options.Win32PointerRouteTraceElementId);
            await UntilExitAsync(session.WaitForReadyAsync(ready.Token), exit, child, phase, ready.Token).ConfigureAwait(false);

            phase = "script";
            CancellationToken scriptToken = runLifetime.Token;
            scriptToken.ThrowIfCancellationRequested();
            var app = new GubbTestApp(new GubbTestWindow(session));
            scriptTask = Task.Run(() => script(app, scriptToken), CancellationToken.None);
            await UntilExitAsync(scriptTask, exit, child, phase, scriptToken,
                () => session.UserCloseAttempted, () => session.UserCloseRequested, options.CloseTimeout).ConfigureAwait(false);
            session.VerifyScriptComplete();
        }
        catch (OperationCanceledException error) when (phase != "script" && readyTimeout.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested)
        {
            failure = new TimeoutException($"Readiness deadline elapsed during {phase}.", error);
        }
        catch (Exception error)
        {
            failure = error;
        }

        var cleanupErrors = new List<string>();
        Task? lastAction = session?.Stop();
        try { await runLifetime.CancelAsync().WaitAsync(CleanupTimeout).ConfigureAwait(false); }
        catch (Exception error) { cleanupErrors.Add($"Run cancellation failed. {Clean(error.Message)}"); }
        if (scriptTask is not null) ObserveFault(scriptTask);
        if (lastAction is not null)
        {
            try { await lastAction.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception) when (lastAction.IsCompleted) { }
            catch (TimeoutException) { cleanupErrors.Add("An in-flight action did not stop before the cleanup deadline."); }
        }
        try { pipe?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Observation pipe teardown failed. {Clean(error.Message)}"); }

        bool closeRequested = false;
        bool forcedTermination = false;
        int? exitCode = null;
        if (child is not null && childStarted)
        {
            try
            {
                processId ??= (uint)child.Id;
                uint pid = processId.Value;
                if (!child.HasExited)
                {
                    if (session?.UserCloseRequested != true)
                    {
                        nint window = session?.WindowHandle ?? 0;
                        if (window == 0) window = Win32TestDesktop.FindCloseWindow(pid);
                        if (window == 0) throw new InvalidOperationException("No unique child window was available for WM_CLOSE.");
                        Win32TestDesktop.RequestClose(window, pid);
                        closeRequested = true;
                    }
                    await (exit ??= child.WaitForExitAsync()).WaitAsync(options.CloseTimeout).ConfigureAwait(false);
                }
                else if (failure is null && !(session?.UserCloseRequested == true && child.ExitCode == 0))
                    failure = ChildExited(child, phase);
            }
            catch (Exception error)
            {
                cleanupErrors.Add($"Normal close failed. {Clean(error.Message)}");
            }

            try
            {
                if (!child.HasExited)
                {
                    // The original Process retains the CreateProcess handle, including if its SafeHandle getter failed above.
                    if (childHandle is null)
                    {
                        child.Kill();
                        forcedTermination = true;
                    }
                    else if (TerminateProcess(childHandle, 1)) forcedTermination = true;
                    else
                    {
                        int error = Marshal.GetLastPInvokeError();
                        if (!child.HasExited) throw new Win32Exception(error, "Cannot terminate the retained child process.");
                    }
                    if (forcedTermination) cleanupErrors.Add("The child required forced termination.");
                    await (exit ??= child.WaitForExitAsync()).WaitAsync(CleanupTimeout).ConfigureAwait(false);
                }
                if (child.HasExited) exitCode = child.ExitCode;
                if (exitCode is { } code && code != 0 && !forcedTermination && failure is null)
                    cleanupErrors.Add($"The child exited with code {code} after the close request.");
            }
            catch (Exception error)
            {
                cleanupErrors.Add($"Child teardown failed. {Clean(error.Message)}");
            }
        }

        if (drains is not null)
        {
            try { await drains.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception error)
            {
                drainLifetime.Cancel();
                ObserveFault(drains);
                cleanupErrors.Add($"Child output capture did not finish. {Clean(error.Message)}");
            }
        }
        try { child?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Child handle teardown failed. {Clean(error.Message)}"); }
        try { desktopLease?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Desktop lease teardown failed. {Clean(error.Message)}"); }

        if (failure is null && cleanupErrors.Count != 0)
        {
            phase = "teardown";
            failure = new InvalidOperationException(string.Join(" ", cleanupErrors));
        }
        string outcome = failure switch { null => "passed", OperationCanceledException => "cancelled", _ => "failed" };
        var receipt = new GubbTestReceipt(outcome, failure is null ? "complete" : phase, failure is null ? null : Clean(failure.Message),
            path, directory, processId, exitCode, session?.WindowInfo, session?.Steps() ?? [], closeRequested, forcedTermination,
            cleanupErrors.AsReadOnly(), stdout.Snapshot(Clean), stderr.Snapshot(Clean))
        { UserCloseRequested = session?.UserCloseRequested == true };
        if (failure is not null)
        {
            failure.Data[ReceiptKey] = receipt;
            ExceptionDispatchInfo.Throw(failure);
        }
        return receipt;
    }

    private static async Task AuthenticateAsync(NamedPipeServerStream pipe, uint expectedPid, string sessionId, string secret, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint actualPid))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot verify the observation pipe client PID.");
        if (actualPid != expectedPid)
            throw new InvalidOperationException($"Observation connection came from PID {actualPid}, expected child PID {expectedPid}.");
        TestingHello hello = await TestingProtocol.ReadAsync<TestingHello>(pipe, token).ConfigureAwait(false);
        if (hello.Version != TestingProtocol.Version || !string.Equals(hello.Session, sessionId, StringComparison.Ordinal) ||
            hello.Secret is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hello.Secret), Encoding.UTF8.GetBytes(secret)))
            throw new InvalidOperationException("The child observation protocol version or credentials did not match this run.");
    }

    private static async Task UntilExitAsync(Task work, Task exit, Process child, string phase, CancellationToken token,
        Func<bool>? normalCloseAttempted = null, Func<bool>? normalCloseSucceeded = null,
        TimeSpan? normalCloseTimeout = null)
    {
        try
        {
            await Task.WhenAny(work, exit).WaitAsync(token).ConfigureAwait(false);
            if (phase == "script" && normalCloseAttempted?.Invoke() == true)
            {
                if (!work.IsCompleted)
                    await work.WaitAsync(normalCloseTimeout ?? TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                await work.ConfigureAwait(false);
                if (normalCloseSucceeded?.Invoke() != true) throw ChildExited(child, phase);
                if (exit.IsCompleted && child.ExitCode != 0) throw ChildExited(child, phase);
                return;
            }
            if (work.IsCompleted) await work.ConfigureAwait(false);
            if (exit.IsCompleted) throw ChildExited(child, phase);
        }
        finally
        {
            ObserveFault(work);
        }
    }

    private static void ObserveFault(Task task) => _ = task.ContinueWith(static completed => { _ = completed.Exception; },
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static InvalidOperationException ChildExited(Process child, string phase) =>
        new($"Child PID {child.Id} exited during {phase} with code {child.ExitCode}.");

    private static void ValidateTimeout(TimeSpan timeout, string name)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(name, "The deadline must be positive and finite.");
    }

    private sealed class OutputCapture
    {
        private readonly StringBuilder _start = new();
        private readonly string[] _redactions;
        private readonly int _redactionLookahead;
        private bool _truncated;

        internal OutputCapture(string secret, string pipeName, string sessionId)
        {
            _redactions = [secret, pipeName, sessionId];
            _redactionLookahead = Math.Max(secret.Length, Math.Max(pipeName.Length, sessionId.Length));
        }

        internal async Task DrainAsync(StreamReader stream, CancellationToken token)
        {
            var buffer = new char[4096];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                lock (_start)
                {
                    int keep = Math.Min(count, MaximumOutput + _redactionLookahead - _start.Length);
                    _start.Append(buffer, 0, keep);
                    _truncated |= keep != count;
                }
            }
        }

        internal string Snapshot(Func<string, string> clean)
        {
            lock (_start)
            {
                string raw = _start.ToString();
                if (!_truncated && raw.Length <= MaximumOutput) return clean(raw);

                int end = Math.Min(raw.Length, MaximumOutput);
                while (true)
                {
                    int firstPossibleStart = Math.Max(0, end - _redactionLookahead + 1);
                    bool moved = false;
                    for (int start = end - 1; start >= firstPossibleStart; start--)
                    {
                        foreach (string redaction in _redactions)
                        {
                            if (start + redaction.Length > end && raw.AsSpan(start).StartsWith(redaction, StringComparison.OrdinalIgnoreCase))
                            {
                                end = start;
                                moved = true;
                                break;
                            }
                        }
                        if (moved) break;
                    }
                    if (!moved) break;
                }

                return clean(raw[..end]) + "\n[output truncated]";
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
}

public sealed class GubbTestOptions
{
    internal string? Win32PointerRouteTraceElementId { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

public sealed class GubbTestApp
{
    internal GubbTestApp(GubbTestWindow mainWindow) => MainWindow = mainWindow;
    public GubbTestWindow MainWindow { get; }
}

public sealed class GubbTestWindow
{
    private readonly GubbTestSession _session;
    private readonly string? _dialogToken;

    internal GubbTestWindow(GubbTestSession session, string? dialogToken = null) => (_session, _dialogToken) = (session, dialogToken);

    public GubbTestElement ById(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return new GubbTestElement(_session, id, _dialogToken);
    }

    /// <summary>Observes one exact action in the current blocking in-client prompt.</summary>
    internal Task<GubbTestPromptAction> ObservePromptActionAsync(string exactActionId, string exactVisibleLabel,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new NotSupportedException("In-client prompt actions are available on the ordinary window only.");
        ArgumentException.ThrowIfNullOrWhiteSpace(exactActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactVisibleLabel);
        if (exactActionId.Length > 512 || exactActionId.IndexOf('\0') >= 0 ||
            exactVisibleLabel.Length > 512 || exactVisibleLabel.IndexOf('\0') >= 0)
            throw new ArgumentOutOfRangeException(nameof(exactActionId), "Prompt action IDs and labels are limited to 512 characters and cannot contain null characters.");
        return _session.ObservePromptActionAsync(exactActionId, exactVisibleLabel, cancellationToken);
    }

    /// <summary>Creates a bounded tester view of a DataGrid identified by its ordinary element ID.</summary>
    public GubbTestDataGrid DataGrid(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_dialogToken is not null) throw new NotSupportedException("DataGrid testing is available on the ordinary window only.");
        return new GubbTestDataGrid(_session, id);
    }

    internal Task<GubbTestTreeViewLeafLocator> ReadTreeViewLeafLocatorAsync(string id,
        IReadOnlyList<string> exactPath, CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new NotSupportedException("TreeView row input is available on the ordinary window only.");
        return _session.ReadTreeViewLeafLocatorAsync(id, exactPath, cancellationToken);
    }

    internal Task ClickTreeViewLeafAsync(string id, GubbTestTreeViewLeafLocator locator,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new NotSupportedException("TreeView row input is available on the ordinary window only.");
        return _session.ClickTreeViewLeafAsync(id, locator, cancellationToken);
    }

    /// <summary>Creates typed date access for an exact-ID Calendar or DatePicker in this ordinary window.</summary>
    public GubbTestCalendarDate CalendarDate(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_dialogToken is not null) throw new NotSupportedException("Calendar date state is available on the ordinary window only.");
        return new GubbTestCalendarDate(_session, id);
    }

    public Task PressAsync(GubbTestKey key, CancellationToken cancellationToken = default) =>
        _session.PressAsync(key, _dialogToken, cancellationToken);

    /// <summary>Presses one supported keyboard chord on the verified Win32 target.</summary>
    public Task PressChordAsync(GubbTestChord chord, CancellationToken cancellationToken = default) =>
        _session.PressChordAsync(chord, _dialogToken, cancellationToken);

    public Task<GubbTestMenuSnapshot?> ReadMenuAsync(CancellationToken cancellationToken = default) =>
        _session.ReadMenuAsync(_dialogToken, cancellationToken);

    /// <summary>Reads the current projected geometry for this ordinary Win32 window.</summary>
    public Task<GubbTestWindowGeometry> ReadGeometryAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new NotSupportedException("Window geometry is available for the ordinary main window only.");
        return _session.ReadWindowGeometryAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionButtonReceipt> ReadCaptionButtonHitAsync(GubbTestCaptionButton button,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption button checks are available for the ordinary main window only.");
        return _session.ReadCaptionButtonHitAsync(button, cancellationToken);
    }

    internal Task<GubbTestCaptionBoundaryReceipt> ReadGroupedCaptionBoundaryHitsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption boundary checks are available for the ordinary main window only.");
        return _session.ReadGroupedCaptionBoundaryHitsAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionMinimiseReceipt> MinimiseCaptionAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption actions are available for the ordinary main window only.");
        return _session.MinimiseCaptionAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionMoveReceipt> MoveGroupedCaptionWindowAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption movement is available for the ordinary main window only.");
        return _session.MoveGroupedCaptionWindowAsync(cancellationToken);
    }

    internal Task RunToolTipProofAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Tool-tip lifecycle checks are available for the ordinary main window only.");
        return _session.RunToolTipProofAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption button actions are available for the ordinary main window only.");
        return _session.ToggleCaptionMaximiseAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionThemeSwitchProofReceipt> RunCaptionThemeSwitchProofAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption theme-switch checks are available for the ordinary main window only.");
        return _session.RunCaptionThemeSwitchProofAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionButtonActionReceipt> CancelCaptionButtonDragAsync(GubbTestCaptionButton button,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption button actions are available for the ordinary main window only.");
        return _session.CancelCaptionButtonDragAsync(button, cancellationToken);
    }

    internal Task ActivateCaptionCloseAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Caption button actions are available for the ordinary main window only.");
        return _session.ActivateCaptionCloseAsync(cancellationToken);
    }

    /// <summary>Performs one bounded native horizontal resize from the ordinary window's right edge.</summary>
    /// <remarks>The target is projected client width in logical units. The Win32 host must confirm the exact right-edge hit and native sizing loop.</remarks>
    public Task<GubbTestWindowGeometry> ResizeRightEdgeAsync(double targetContentWidth,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new NotSupportedException("Window resizing is available for the ordinary main window only.");
        return _session.ResizeRightEdgeAsync(targetContentWidth, cancellationToken);
    }

    /// <summary>Requests normal closure of this exact ordinary Win32 main window.</summary>
    public Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new NotSupportedException("Main-window closure is available from the ordinary window only.");
        return _session.RequestMainWindowCloseAsync(cancellationToken);
    }

    /// <summary>Sends one bounded native vertical wheel event over a committed row in the exact current registered menu pane.</summary>
    public Task WheelMenuAsync(GubbTestMenuSnapshot expectedMenu, GubbTestMenuRow anchor, int detents = 1,
        CancellationToken cancellationToken = default) =>
        _session.WheelMenuAsync(expectedMenu, anchor, detents, _dialogToken, cancellationToken);

    public Task<GubbTestDialog> WaitForDialogAsync(GubbTestDialogRole role, string exactTitle,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null) throw new InvalidOperationException("Dialogs cannot be selected from a scoped dialog.");
        return _session.WaitForDialogAsync(role, exactTitle, cancellationToken);
    }
}

internal sealed class GubbTestPromptAction
{
    private readonly GubbTestSession _session;

    internal GubbTestPromptAction(GubbTestSession session, string identity, string actionId, string label,
        TestingWindow window, TestingElement element)
    {
        _session = session;
        Identity = identity;
        ActionId = actionId;
        Label = label;
        ObservationWindow = window;
        ObservationElement = element;
    }

    internal string Identity { get; }
    internal TestingWindow ObservationWindow { get; }
    internal TestingElement ObservationElement { get; }
    internal string ActionId { get; }
    internal string Label { get; }

    /// <summary>Clicks this observed action only while the same prompt identity and button attachment remain current.</summary>
    internal Task ClickAsync(CancellationToken cancellationToken = default) =>
        _session.ClickPromptActionAsync(this, cancellationToken);
}

public sealed partial class GubbTestElement
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    private readonly string? _dialogToken;
    private readonly string? _dialogPart;
    private readonly string? _dialogLabel;

    internal GubbTestElement(GubbTestSession session, string id, string? dialogToken = null,
        string? dialogPart = null, string? dialogLabel = null) =>
        (_session, _id, _dialogToken, _dialogPart, _dialogLabel) =
            (session, id, dialogToken, dialogPart, dialogLabel);

    /// <summary>Creates an owner-scoped tester for an ordinary editable ComboBox.</summary>
    public GubbTestComboBox AsComboBox()
    {
        if (_dialogToken is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("ComboBox popup testing supports ordinary window controls only.");
        return new GubbTestComboBox(_session, _id);
    }

    public Task ClickAsync(CancellationToken cancellationToken = default) =>
        _session.ClickAsync(_id, _dialogToken, _dialogPart, _dialogLabel, cancellationToken);

    internal Task<GubbTestElementObservation> ObserveForCaseAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _dialogPart is not null)
            throw new NotSupportedException("Case element observation supports ordinary runtime-ID controls only.");
        return _session.ObserveElementForCaseAsync(_id, cancellationToken);
    }

    public Task ExpectTextAsync(string expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return _session.ExpectTextAsync(_id, expected, _dialogToken, _dialogPart, _dialogLabel, cancellationToken);
    }

    public Task ExpectFocusedAsync(CancellationToken cancellationToken = default) =>
        _session.ExpectFocusedAsync(_id, _dialogToken, _dialogPart, _dialogLabel, cancellationToken);

    /// <summary>Reads bounded text, caret and selection state from a live TextBox or TextEditor identified by this element ID.</summary>
    /// <remarks>Password TextBox content and positions are masked. Text longer than 4096 UTF-16 code units is omitted whole; its length and positions remain available.</remarks>
    public Task<GubbTestTextState> ReadTextStateAsync(CancellationToken cancellationToken = default) =>
        _session.ReadTextStateAsync(_id, _dialogToken, _dialogPart, _dialogLabel, cancellationToken);

    /// <summary>Reads the stored highlighting state and up to 32 foreground samples from an ordinary TextEditor by runtime ID.</summary>
    /// <remarks>Positions are UTF-16 offsets and may include the end offset. A null foreground means no highlighting span covers that position. This reads the current stored snapshot; it does not force highlighting or drawing.</remarks>
    public Task<GubbTestTextEditorHighlightingState> ReadTextEditorHighlightingAsync(
        IReadOnlyList<int> utf16Positions, CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _dialogPart is not null)
            throw new NotSupportedException("TextEditor highlighting observation supports ordinary runtime-ID controls, not scoped dialog controls.");
        return _session.ReadTextEditorHighlightingAsync(_id, utf16Positions, cancellationToken);
    }

    /// <summary>Reads bounded layout and scroll state for this ordinary TextEditor.</summary>
    /// <remarks>Bounds use logical coordinates relative to the window content origin; clip bounds show the visible part.</remarks>
    public Task<GubbTestTextEditorScrollState> ReadTextEditorScrollAsync(CancellationToken cancellationToken = default) =>
        ReadOrdinaryTextEditorStateAsync(cancellationToken);

    internal Task<GubbTestTextEditorScrollFingerprintState> ReadTextEditorScrollFingerprintAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryTextEditor();
        return _session.ReadTextEditorScrollFingerprintAsync(_id, cancellationToken);
    }

    /// <summary>Moves to a point inside the editor's visible text viewport and sends a native middle click.</summary>
    /// <remarks>The point uses logical coordinates relative to the editor text viewport's top-left corner.</remarks>
    public Task MiddleClickTextEditorAsync(double x, double y, CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.MiddleClickTextEditorAsync(_id, x, y,
            editorRelative: true, cancellationToken));

    /// <summary>Double-clicks an exact point inside this editor's visible text viewport.</summary>
    /// <remarks>The point uses logical coordinates relative to the editor text viewport's top-left corner.</remarks>
    public Task DoubleClickTextEditorAsync(double x, double y, CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.DoubleClickTextEditorAsync(_id, x, y,
            editorRelative: true, cancellationToken));

    /// <summary>Drags a selection between two points inside this editor's visible text viewport.</summary>
    /// <remarks>Both points use logical coordinates relative to the editor text viewport's top-left corner.</remarks>
    public Task DragTextEditorSelectionAsync(double startX, double startY, double endX, double endY,
        CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.DragTextEditorSelectionAsync(_id, startX, startY, endX, endY,
            editorRelative: true, cancellationToken));

    /// <summary>Moves the native pointer to a point inside the editor's visible text viewport.</summary>
    /// <remarks>The point uses logical coordinates relative to the editor text viewport's top-left corner.</remarks>
    public Task MovePointerWithinTextEditorAsync(double x, double y, CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.MovePointerWithinTextEditorAsync(_id, x, y,
            editorRelative: true, cancellationToken));

    internal Task MiddleClickTextEditorWindowRelativeAsync(double x, double y,
        CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.MiddleClickTextEditorAsync(_id, x, y,
            editorRelative: false, cancellationToken));

    internal Task MovePointerWithinTextEditorWindowRelativeAsync(double x, double y,
        CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.MovePointerWithinTextEditorAsync(_id, x, y,
            editorRelative: false, cancellationToken));

    /// <summary>Clicks the page track of an existing visible editor scrollbar at a logical point relative to the window content origin.</summary>
    public Task ClickTextEditorScrollTrackAsync(GubbTestScrollOrientation orientation, double x, double y,
        CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.ClickTextEditorScrollTrackAsync(_id, orientation, x, y, cancellationToken));

    /// <summary>Drags an existing visible editor scrollbar thumb between logical points relative to the window content origin.</summary>
    public Task DragTextEditorScrollThumbAsync(GubbTestScrollOrientation orientation, double startX, double startY,
        double endX, double endY, CancellationToken cancellationToken = default) =>
        RunOrdinaryTextEditorAction(() => _session.DragTextEditorScrollThumbAsync(_id, orientation,
            startX, startY, endX, endY, cancellationToken));

    private async Task<GubbTestTextEditorScrollState> ReadOrdinaryTextEditorStateAsync(CancellationToken token)
    {
        EnsureOrdinaryTextEditor();
        return await _session.ReadPublicTextEditorScrollAsync(_id, token).ConfigureAwait(false);
    }

    private Task RunOrdinaryTextEditorAction(Func<Task> action)
    {
        EnsureOrdinaryTextEditor();
        return action();
    }

    private void EnsureOrdinaryTextEditor()
    {
        if (_dialogToken is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("TextEditor scroll observation and input support ordinary runtime-ID elements only.");
    }


    internal Task<GubbTestComboBoxPopupRow> ReadComboBoxPopupRowAsync(string exactLabel,
        CancellationToken cancellationToken = default) =>
        _session.ReadComboBoxPopupRowAsync(_id, exactLabel, cancellationToken);

    internal Task PressComboBoxPopupKeyAsync(long ownerIdentity, long ownerAttachment, long popupGeneration, GubbTestKey key,
        CancellationToken cancellationToken = default) =>
        _session.PressComboBoxPopupKeyAsync(_id, ownerIdentity, ownerAttachment, popupGeneration, key, cancellationToken);

    internal Task ClickComboBoxDisclosureAsync(CancellationToken cancellationToken = default) =>
        _session.ClickComboBoxDisclosureAsync(_id, cancellationToken);

    internal Task<GubbTestComboBoxPopupActionResult> ClickComboBoxPopupRowAsync(GubbTestComboBoxPopupRow row,
        CancellationToken cancellationToken = default) => _session.ClickComboBoxPopupRowAsync(row, cancellationToken);
    /// <summary>Types up to 2,048 printable ASCII or Latin-1 characters into this focused text control without using the clipboard.</summary>
    public Task TypeTextAsync(string text, CancellationToken cancellationToken = default) =>
        _session.TypeTextAsync(_id, text, _dialogToken, _dialogPart, _dialogLabel, cancellationToken);

    /// <summary>Scrolls the current visible file row's ListBox by a bounded number of vertical wheel detents.</summary>
    public Task WheelAsync(int verticalDetents, CancellationToken cancellationToken = default)
    {
        if (_dialogPart != "FileRow" || _dialogToken is null || _dialogLabel is null)
            throw new InvalidOperationException("Wheel input is available only for an exact file-picker row locator.");
        return _session.WheelFilePickerRowAsync(_id, _dialogToken, _dialogLabel, verticalDetents, cancellationToken);
    }

    /// <summary>Reads current state for one generated picker row or dialog button.</summary>
    /// <exception cref="NotSupportedException">This element is not a generated part in a scoped dialog.</exception>
    public Task<GubbTestDialogPartState> ReadDialogPartStateAsync(CancellationToken cancellationToken = default) =>
        _session.ReadDialogPartStateAsync(_id, _dialogToken, _dialogPart, _dialogLabel, cancellationToken);

    /// <summary>Reads the ordered pages and selected page from a live TabView identified by this element ID.</summary>
    /// <remarks>Page titles are exact display captions and duplicate titles are preserved. Snapshots over 256 pages or 4096 combined UTF-16 title and ID units fail without returning partial data.</remarks>
    public Task<GubbTestTabState> ReadTabStateAsync(CancellationToken cancellationToken = default) =>
        _session.ReadTabStateAsync(_id, _dialogToken, cancellationToken);

    /// <summary>Reads exact-ID control state without returning text or authorising native input.</summary>
    public Task<GubbTestControlState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        _session.ReadControlStateAsync(_id, _dialogToken, cancellationToken);

    /// <summary>Reads committed pane geometry, exact divider identity and current capture for this SplitContainer.</summary>
    public async Task<GubbTestSplitContainerState> ReadSplitContainerStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinarySplitContainer();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "SplitContainer" || state.SplitContainer is not { } split)
            throw new InvalidOperationException($"Element '{_id}' is not a present SplitContainer with committed divider geometry.");
        return split;
    }

    /// <summary>Drags this exact SplitContainer divider towards a bounded first-pane size and returns committed post-release state.</summary>
    /// <remarks>The native endpoint is projected through the current window scale; the returned size records any clamping or pixel rounding.</remarks>
    public Task<GubbTestSplitContainerState> ResizeSplitContainerDividerToAsync(double firstSize,
        CancellationToken cancellationToken = default)
    {
        EnsureOrdinarySplitContainer();
        return _session.ResizeSplitContainerDividerToAsync(_id, firstSize, cancellationToken);
    }

    private void EnsureOrdinarySplitContainer()
    {
        if (_dialogToken is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("SplitContainer observation and input support ordinary runtime-ID controls only.");
    }

    /// <summary>Waits for read-only state facts from the exact-ID control. The wait sends no input.</summary>
    public Task ExpectStateAsync(GubbTestControlStateExpectation expected, CancellationToken cancellationToken = default) =>
        _session.ExpectControlStateAsync(_id, _dialogToken, expected, cancellationToken);

    public Task<GubbTestMenuSnapshot> OpenMenuAsync(CancellationToken cancellationToken = default) =>
        _session.OpenMenuAsync(_id, _dialogToken, cancellationToken);

    public Task DismissMenuAsync(CancellationToken cancellationToken = default) =>
        _session.DismissMenuAsync(_id, _dialogToken, cancellationToken);

    public Task<GubbTestMenuActionResult> ActivateMenuRowAsync(string exactVisibleLabel,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(exactVisibleLabel);
        return _session.ActivateMenuRowAsync(_id, exactVisibleLabel, null, _dialogToken, cancellationToken);
    }

    public Task<GubbTestMenuActionResult> ActivateMenuRowAsync(GubbTestMenuRow row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _session.ActivateMenuRowAsync(_id, null, row, _dialogToken, cancellationToken);
    }
}

internal sealed record GubbTestElementObservation(string Kind, bool Enabled, bool Visible,
    double? Left, double? Top, double? Width, double? Height, string? Text);

/// <summary>Owner-scoped operations for one ordinary editable ComboBox.</summary>
public sealed class GubbTestComboBox
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    internal GubbTestComboBox(GubbTestSession session, string id) => (_session, _id) = (session, id);

    /// <summary>Clicks the current exact ComboBox disclosure after native hit revalidation.</summary>
    public Task OpenAsync(CancellationToken cancellationToken = default) =>
        _session.ClickComboBoxDisclosureAsync(_id, cancellationToken);

    /// <summary>Resolves one exact visible option label in the current popup generation.</summary>
    public async Task<GubbTestComboBoxOption> ReadOptionAsync(string exactLabel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exactLabel);
        if (exactLabel.Length > 512 || exactLabel.IndexOf('\0') >= 0)
            throw new ArgumentException("The exact option label must contain at most 512 UTF-16 code units and no NUL character.", nameof(exactLabel));
        GubbTestComboBoxPopupRow row = await _session.ReadComboBoxPopupRowAsync(_id, exactLabel, cancellationToken).ConfigureAwait(false);
        return new GubbTestComboBoxOption(_session, _id, row);
    }

    /// <summary>Reads committed selection; tentative popup navigation is not committed state.</summary>
    public async Task<GubbTestComboBoxSelection> ReadSelectionAsync(CancellationToken cancellationToken = default)
    {
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "ComboBox" ||
            state.Value is not { SelectedIndex: { } index, SelectedItemOmitted: { } omitted } value)
            throw new InvalidOperationException("The exact element is not a ComboBox with committed selection state.");
        return new GubbTestComboBoxSelection(index, value.SelectedItem,
            value.SelectedItemLength, omitted);
    }

    /// <summary>Sends an admitted Down or Escape key to the exact current popup generation.</summary>
    public Task<GubbTestComboBoxActionResult> PressAsync(GubbTestComboBoxOption option, GubbTestKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (key is not (GubbTestKey.Down or GubbTestKey.Escape))
            throw new ArgumentOutOfRangeException(nameof(key), "The current Win32 ComboBox popup route admits Down and Escape only.");
        if (!option.IsFor(_session, _id)) return _session.RefuseComboBoxScopeAsync(_id, cancellationToken);
        return PressCurrentAsync(option, key, cancellationToken);
    }

    private async Task<GubbTestComboBoxActionResult> PressCurrentAsync(GubbTestComboBoxOption option,
        GubbTestKey key, CancellationToken token)
    {
        await _session.PressComboBoxPopupKeyAsync(_id, option.Row.OwnerIdentity, option.Row.OwnerAttachment,
            option.Row.PopupGeneration, key, token).ConfigureAwait(false);
        return new GubbTestComboBoxActionResult(true, "pressed");
    }

    /// <summary>Clicks the exact option only while its owner, attachment and popup generation remain current.</summary>
    public Task<GubbTestComboBoxActionResult> ClickAsync(GubbTestComboBoxOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (!option.IsFor(_session, _id)) return _session.RefuseComboBoxScopeAsync(_id, cancellationToken);
        return ClickCurrentAsync(option, cancellationToken);
    }

    private async Task<GubbTestComboBoxActionResult> ClickCurrentAsync(GubbTestComboBoxOption option, CancellationToken token)
    {
        GubbTestComboBoxPopupActionResult result = await _session.ClickComboBoxPopupRowAsync(option.Row, token).ConfigureAwait(false);
        return new GubbTestComboBoxActionResult(result.InputSent, result.Status, result.ObservedPopupGeneration, result.Detail);
    }
}

/// <summary>An opaque option locator tied to the ComboBox tester that resolved it.</summary>
public sealed class GubbTestComboBoxOption
{
    internal GubbTestComboBoxOption(GubbTestSession session, string ownerId, GubbTestComboBoxPopupRow row) =>
        (Session, OwnerId, Row) = (session, ownerId, row);
    internal GubbTestSession Session { get; }
    internal string OwnerId { get; }
    internal GubbTestComboBoxPopupRow Row { get; }
    internal bool IsFor(GubbTestSession session, string ownerId) => ReferenceEquals(Session, session) &&
        string.Equals(OwnerId, ownerId, StringComparison.Ordinal);
    public string Label => Row.Label;
    public int Index => Row.Index;
    public int TentativeIndex => Row.TentativeIndex;
    public long PopupGeneration => Row.PopupGeneration;
}

/// <summary>The current committed item index and bounded caption.</summary>
public sealed record GubbTestComboBoxSelection(int SelectedIndex, string? SelectedItem,
    int? SelectedItemLength, bool SelectedItemOmitted);

/// <summary>Outcome of a bounded ComboBox popup input operation.</summary>
public sealed record GubbTestComboBoxActionResult(bool InputSent, string Status,
    long? ObservedPopupGeneration = null, string? Detail = null);

/// <summary>Reads and locates committed cells in a live DataGrid without changing application state.</summary>
public sealed class GubbTestDataGrid
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    internal GubbTestDataGrid(GubbTestSession session, string id) => (_session, _id) = (session, id);

    public Task<GubbTestDataGridState> ReadStateAsync(IReadOnlyList<GubbTestDataGridCellAddress>? cells = null,
        CancellationToken cancellationToken = default) => _session.ReadDataGridStateAsync(_id, cells, cancellationToken);

    /// <summary>Finds exactly one committed row by exact ordinal key value and a uniquely named destination column.</summary>
    public Task<GubbTestDataGridCellLocator> FindUniqueCellAsync(string keyHeader, string exactValue,
        string destinationHeader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyHeader);
        ArgumentNullException.ThrowIfNull(exactValue);
        ArgumentNullException.ThrowIfNull(destinationHeader);
        return _session.FindUniqueDataGridCellAsync(_id, keyHeader, exactValue, destinationHeader, cancellationToken);
    }

    /// <summary>Resolves the current row and cell identity at an index and exact header.</summary>
    public Task<GubbTestDataGridCellLocator> CellAsync(int row, string exactHeader,
        CancellationToken cancellationToken = default)
    {
        if (row < 0) throw new ArgumentOutOfRangeException(nameof(row));
        ArgumentNullException.ThrowIfNull(exactHeader);
        return _session.ResolveDataGridCellAsync(_id, row, exactHeader, cancellationToken);
    }

    /// <summary>Resolves the current row and column identity at zero-based indices.</summary>
    public Task<GubbTestDataGridCellLocator> CellAsync(int row, int column,
        CancellationToken cancellationToken = default)
    {
        if (row < 0) throw new ArgumentOutOfRangeException(nameof(row));
        if (column < 0) throw new ArgumentOutOfRangeException(nameof(column));
        return _session.ResolveDataGridCellAsync(_id, row, column, cancellationToken);
    }

    public Task ClickAsync(GubbTestDataGridCellLocator cell, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return _session.ClickDataGridCellAsync(_id, cell, cancellationToken);
    }

    /// <summary>Types a bounded batch of lowercase ASCII letters and spaces into the focused cell draft.</summary>
    public Task TypeLatinKeysAsync(GubbTestDataGridCellLocator cell, string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(text);
        return _session.TypeLatinKeysDataGridAsync(_id, cell, text, cancellationToken);
    }

    /// <summary>Clicks the current cell twice within the native DataGrid recognition interval.</summary>
    public Task DoubleClickAsync(GubbTestDataGridCellLocator cell, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return _session.DoubleClickDataGridCellAsync(_id, cell, cancellationToken);
    }

    /// <summary>Scrolls the current view over this cell by a bounded number of native wheel detents.</summary>
    public Task WheelAsync(GubbTestDataGridCellLocator cell, GubbTestDataGridWheelAxis axis, int detents = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return _session.WheelDataGridCellAsync(_id, cell, axis, detents, cancellationToken);
    }
}

public sealed class GubbTestDialog
{
    private readonly GubbTestSession _session;
    private readonly string _token;

    internal GubbTestDialog(GubbTestSession session, string token, GubbTestDialogRole role, string title)
    {
        _session = session;
        _token = token;
        Role = role;
        Title = title;
        Window = new GubbTestWindow(session, token);
    }

    public GubbTestDialogRole Role { get; }
    public string Title { get; }
    public GubbTestWindow Window { get; }
    public GubbTestElement ById(string id) => Window.ById(id);
    public GubbTestElement ByFileName()
    {
        RequireFilePicker();
        return new GubbTestElement(_session, "gubb-dialog-file-name", _token, "FileName");
    }

    /// <summary>Locates the current file picker's Location text box.</summary>
    public GubbTestElement ByLocation()
    {
        RequireFilePicker();
        return new GubbTestElement(_session, "gubb-dialog-file-picker-location", _token, "FilePickerLocation");
    }

    public GubbTestElement FileRow(string exactVisibleLabel)
    {
        RequireFilePicker();
        ValidateVisibleLabel(exactVisibleLabel);
        return new GubbTestElement(_session, "gubb-dialog-file-row", _token, "FileRow", exactVisibleLabel);
    }

    public GubbTestElement ByButtonLabel(string exactVisibleLabel)
    {
        ValidateVisibleLabel(exactVisibleLabel);
        return new GubbTestElement(_session, "gubb-dialog-button-label", _token, "ButtonLabel", exactVisibleLabel);
    }

    /// <summary>Locates an exact action in the current file-picker overwrite prompt.</summary>
    public GubbTestElement OverwriteAction(string exactLabel)
    {
        RequireFilePicker();
        ValidateVisibleLabel(exactLabel);
        if (exactLabel is not ("Cancel" or "Replace"))
            throw new ArgumentException("The overwrite action must be exactly Cancel or Replace.", nameof(exactLabel));
        return new GubbTestElement(_session, "gubb-dialog-picker-overwrite-action", _token,
            "PickerOverwriteAction", exactLabel);
    }
    public Task PressAsync(GubbTestKey key, CancellationToken cancellationToken = default) =>
        Window.PressAsync(key, cancellationToken);
    public Task PressChordAsync(GubbTestChord chord, CancellationToken cancellationToken = default) =>
        Window.PressChordAsync(chord, cancellationToken);
    public Task WaitForRetirementAsync(CancellationToken cancellationToken = default) =>
        _session.WaitForDialogRetirementAsync(_token, Role, cancellationToken);

    /// <summary>Activates this owned MessageBox's exact Gubb-drawn Close caption button on Win32.</summary>
    internal Task ActivateCaptionCloseAsync(CancellationToken cancellationToken = default)
    {
        if (Role != GubbTestDialogRole.MessageBox)
            throw new InvalidOperationException("Caption Close is available only for an owned MessageBox.");
        return _session.ActivateDialogCaptionCloseAsync(_token, cancellationToken);
    }

    internal Task<GubbTestOwnedDialogInputFacts> ReadNativeInputFactsAsync(CancellationToken cancellationToken = default) =>
        _session.ReadOwnedDialogInputFactsAsync(_token, cancellationToken);

    private static void ValidateVisibleLabel(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (label.Length > 512 || label.IndexOf('\0') >= 0)
            throw new ArgumentOutOfRangeException(nameof(label), "Dialog labels are limited to 512 characters and cannot contain null characters.");
    }

    private void RequireFilePicker()
    {
        if (Role != GubbTestDialogRole.FilePicker)
            throw new InvalidOperationException("File name and row locators are available only on a file picker.");
    }
}

public enum GubbTestDialogRole
{
    FilePicker,
    MessageDialog,
    MessageBox
}

/// <summary>Current read-only state for an identified generated dialog part.</summary>
public sealed record GubbTestDialogPartState(bool Visible, bool Enabled, bool Focused, bool? Selected);

internal sealed record GubbTestOwnedDialogInputFacts(nint ChildHandle, nint OwnerHandle, bool ChildEnabled,
    bool OwnerEnabled, bool OwnerInputBlocked, uint ChildThreadId, uint OwnerThreadId);

public enum GubbTestKey
{
    Digit7,
    Enter,
    Escape,
    Tab,
    Left,
    Up,
    Right,
    Down,
    F2,
    F6,
    F8,
    Space,
    F3,
    Home,
    End
}

/// <summary>A bounded read-only snapshot of a live TextBox or TextEditor.</summary>
/// <param name="Kind">The observed control kind.</param>
/// <param name="Text">The complete text when it is ordinary and at most 4096 UTF-16 code units; otherwise null.</param>
/// <param name="TextLength">The UTF-16 code-unit length, or null for a password TextBox.</param>
/// <param name="CaretIndex">The caret UTF-16 index, or null for a password TextBox.</param>
/// <param name="SelectionStart">The selected range start in UTF-16 code units, or null for a password TextBox.</param>
/// <param name="SelectionLength">The selected range length in UTF-16 code units, or null for a password TextBox.</param>
/// <param name="IsMasked">Whether the control is a password TextBox whose text state is withheld.</param>
/// <param name="TextOmitted">Whether text was withheld because it was masked or exceeded the full-text limit.</param>
public sealed record GubbTestTextState(string Kind, string? Text, int? TextLength, int? CaretIndex,
    int? SelectionStart, int? SelectionLength, bool IsMasked, bool TextOmitted);

/// <summary>A bounded read-only observation of a TextEditor's current stored highlighting state.</summary>
public sealed record GubbTestTextEditorHighlightingState(string Appearance, string Profile, string? Palette,
    int Utf16Length, string? Diagnostic, IReadOnlyList<GubbTestTextEditorHighlightingPosition> Positions);

/// <summary>A sampled foreground at a UTF-16 offset; null indicates that no highlighting span covers it.</summary>
public sealed record GubbTestTextEditorHighlightingPosition(int Utf16Index, string? Foreground);

public enum GubbTestScrollOrientation { Vertical, Horizontal }

public sealed record GubbTestTextEditorScrollState(double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, bool WordWrap, bool VerticalBarVisible,
    bool HorizontalBarVisible, double HorizontalOffset, double HorizontalUpperBound,
    double VerticalOffset, double VerticalUpperBound, GubbTestTextEditorScrollBar? VerticalBar,
    GubbTestTextEditorScrollBar? HorizontalBar, int TextLength);

public sealed record GubbTestTextEditorScrollBar(GubbTestGeometry Track, GubbTestGeometry Thumb);

internal sealed record GubbTestTextEditorScrollFingerprintState(double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, double VerticalOffset, double VerticalUpperBound,
    double? PointerX, double? PointerY, long ElementAttachment, long ContentRevision, long LayoutRevision,
    int TextLength, string TextFingerprint);

public sealed record GubbTestGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight);

internal sealed record GubbTestComboBoxPopupRow(string Id, long OwnerIdentity, long OwnerAttachment, long PopupGeneration,
    int TentativeIndex, int Index,
    string Label, long RowAttachment, double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight,
    double AncestorClipLeft, double AncestorClipTop, double AncestorClipWidth, double AncestorClipHeight,
    double X, double Y);

internal sealed record GubbTestComboBoxPopupActionResult(bool InputSent, string Status, long? ObservedPopupGeneration = null,
    string? Detail = null);

public enum GubbTestChord
{
    ControlF,
    ControlS,
    ControlZ,
    ControlY,
    ShiftEnter,
    ShiftTab,
    ControlA,
    ShiftF8,
    ShiftF3,
    ShiftHome,
    ShiftEnd,
    ControlC,
    ControlX,
    ControlV
}

/// <summary>A bounded read-only snapshot of a live TabView.</summary>
/// <param name="SelectedIndex">The selected page ordinal, or null when the TabView has no pages.</param>
/// <param name="Pages">Pages in current source order, with exact display titles and optional runtime IDs.</param>
public sealed record GubbTestTabState(int? SelectedIndex, IReadOnlyList<GubbTestTabPage> Pages);

/// <summary>A page in the current TabView order.</summary>
/// <param name="Index">The zero-based page ordinal.</param>
/// <param name="Title">The exact visible page caption.</param>
/// <param name="Id">The optional runtime ID assigned to the page.</param>
public sealed record GubbTestTabPage(int Index, string Title, string? Id);

public enum GubbTestControlStateStatus { Present, Missing, NotReady }

/// <summary>Read-only state for an exact-ID control. Geometry is logical and may include zero-size clipped bounds.</summary>
/// <param name="Status">Present when the exact ID resolved, Missing only on a verified host reply, or NotReady while the host cannot inspect it.</param>
/// <param name="PointerCandidateEligible">Whether the host hit test and current input guard admit a pointer candidate; this does not authorise input.</param>
/// <param name="Identity">Stable identity for this element object within the app process.</param>
/// <param name="Attachment">This element's attachment revision, which is meaningful only with its identity and window context.</param>
/// <param name="WindowRevision">The geometry revision reported by the opted-in window.</param>
/// <param name="WindowId">The observed window identity.</param>
/// <param name="Bounds">The committed, uncut layout bounds when the control has placement.</param>
/// <param name="ClipBounds">The committed bounds clipped to the ancestor clip and window viewport; a zero extent is retained when fully clipped.</param>
public sealed record GubbTestControlState(GubbTestControlStateStatus Status, string? Kind = null,
    bool? Enabled = null, bool? Visible = null, bool? Focused = null, bool? PointerCandidateEligible = null,
    long? Identity = null, long? Attachment = null, long? WindowRevision = null,
    string? WindowId = null, GubbTestBounds? Bounds = null, GubbTestBounds? ClipBounds = null)
{
    public GubbTestControlValue? Value { get; init; }
    public GubbTestSplitContainerState? SplitContainer { get; init; }
}

/// <summary>Committed geometry and live capture facts for an exact SplitContainer.</summary>
public sealed record GubbTestSplitContainerState(string Orientation, GubbTestBounds Bounds,
    GubbTestBounds ClipBounds, GubbTestBounds DividerBounds, GubbTestBounds DividerClipBounds,
    double FirstSize, double SecondSize, double PreferredFirstSize, double MinimumFirstSize,
    double MinimumSecondSize, double DividerThickness, long DividerIdentity, long DividerAttachment,
    long FirstPaneIdentity, long FirstPaneAttachment, long SecondPaneIdentity, long SecondPaneAttachment,
    bool CaptureActive, long? CaptureOperationIdentity, double? CapturePointerX, double? CapturePointerY);

/// <summary>Typed values for the explicitly supported controls; fields are populated only for the matching Kind.</summary>
public sealed record GubbTestControlValue(bool? IsChecked = null, int? Value = null, int? Minimum = null,
    int? Maximum = null, decimal? DecimalValue = null, decimal? DecimalMinimum = null,
    decimal? DecimalMaximum = null, decimal? Increment = null)
{
    public bool? EditorFocused { get; init; }
    public int? SelectedIndex { get; init; }
    public int? ItemCount { get; init; }
    public string? SelectedItem { get; init; }
    public int? SelectedItemLength { get; init; }
    public bool? SelectedItemOmitted { get; init; }
    public long? ContentRevision { get; init; }
}

/// <summary>Optional exact facts for a read-only control-state wait.</summary>
/// <remarks>An empty expectation is invalid unless <see cref="WaitForAppearance"/> is true. With no other facts, <see cref="Present"/> true waits for existence. Missing replies are retried only when <see cref="WaitForAppearance"/> is true or absence is expected.</remarks>
public sealed record GubbTestControlStateExpectation(bool? Present = null, string? Kind = null,
    bool? Enabled = null, bool? Visible = null, bool? Focused = null,
    bool? PointerCandidateEligible = null, bool WaitForAppearance = false);

/// <summary>Finite logical bounds, with non-negative extents.</summary>
public sealed record GubbTestBounds(double Left, double Top, double Width, double Height);

public sealed record GubbTestDataGridCellAddress(int Row, int Column);

public sealed record GubbTestDataGridCellLocator(string GridId, string SessionIdentity, string WindowId,
    long GridIdentity, long GridAttachment, long RowGeneration, long RowIdentity, int Row, int Column, string Header);

public enum GubbTestDataGridWheelAxis { Vertical, Horizontal }

public sealed record GubbTestDataGridGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight, double? HitX, double? HitY,
    long ContentRevision, long LayoutRevision, long ElementAttachment);

public sealed record GubbTestDataGridHeader(int Index, string Header, bool Enabled, bool Visible,
    GubbTestDataGridGeometry? Geometry);

public sealed record GubbTestDataGridCell(int Row, int Column, long RowIdentity, string Header,
    string CommittedText, bool ReadOnly, bool RowEnabled, bool ColumnEnabled, bool Enabled, bool Visible,
    bool Focused, GubbTestDataGridGeometry? Geometry);

public sealed record GubbTestDataGridState(string SessionIdentity, string WindowId,
    long GridIdentity, long GridAttachment, long RowGeneration,
    int RowCount, bool Enabled, bool Visible, bool GridFocused, bool SelectedEditorFocused,
    GubbTestDataGridCellLocator? SelectedCell, GubbTestDataGridCellLocator? DraftCell, string? DraftText,
    bool DraftEditorFocused, bool DraftParked, double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, double HorizontalOffset, double VerticalOffset,
    IReadOnlyList<GubbTestDataGridHeader> Headers, IReadOnlyList<GubbTestDataGridCell> Cells);

public sealed record GubbTestMenuSnapshot(string? HeaderId, bool HasOpenSubmenu, IReadOnlyList<GubbTestMenuRow> Rows)
{
    internal TestingMenuSnapshot? ObservedMenu { get; init; }
}

public sealed record GubbTestMenuRow(int Index, int Level, string Label, string Kind, bool Enabled,
    bool Checked, bool Selected)
{
    internal TestingMenuActionTarget? ActionTarget { get; init; }
}

public enum GubbTestMenuActionOutcome { SubmenuOpened, PopupRetired, PopupReplaced, Unsupported }

public sealed record GubbTestMenuActionResult(GubbTestMenuActionOutcome Outcome, int AttemptedInputEvents,
    int InsertedInputEvents);

public sealed record GubbTestReceipt(string Outcome, string Phase, string? Error, string Executable, string WorkingDirectory,
    uint? ChildProcessId, int? ChildExitCode, GubbTestWindowInfo? Window, IReadOnlyList<GubbTestStep> Steps, bool CloseRequested,
    bool ForcedTermination, IReadOnlyList<string> CleanupErrors, string StandardOutput, string StandardError)
{
    public bool UserCloseRequested { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GubbTestWslgReceipt? Wslg { get; init; }
}

public sealed record GubbTestWindowInfo(string Id, long Handle, string Host, string Renderer, string Frame, string Title,
    double Scale, double ContentX, double ContentY, double ContentWidth, double ContentHeight, int PixelWidth, int PixelHeight,
    string KeyboardLayout);

/// <summary>Committed projected window geometry checked against the exact native client extent.</summary>
public sealed record GubbTestWindowGeometry(string Id, long Handle, uint ProcessId, string Host, string Renderer,
    string Frame, double Scale, double ContentWidth, double ContentHeight, int PixelWidth, int PixelHeight, long Revision);

internal enum GubbTestCaptionButton { Minimise = 1, Maximise = 2, Close = 3 }

internal sealed record GubbTestCaptionButtonReceipt(string WindowId, long WindowHandle, GubbTestCaptionButton Button,
    double Left, double Top, double Width, double Height, double Scale, int ClientX, int ClientY,
    int ScreenX, int ScreenY, uint Dpi, int ClientWidth, int ClientHeight,
    int ExpectedHitCode, int ActualHitCode, int AttemptedInputEvents, int InsertedInputEvents);

internal sealed record GubbTestCaptionButtonActionReceipt(string WindowId, long WindowHandle,
    GubbTestCaptionButton Button, bool MaximisedBefore, bool? MaximisedAfter, bool Cancelled,
    int ExpectedHitCode, int ActualHitCode, int AttemptedInputEvents, int InsertedInputEvents);
internal sealed record GubbTestCaptionThemeSwitchProofReceipt(string WindowId, long WindowHandle,
    int PressClientX, int PressClientY, int PressScreenX, int PressScreenY, int XpRightEdgeHitAfterSwitch,
    int StillMaximiseHitAtPressPoint, long XpLayoutRevision, long Windows7LayoutRevision,
    bool MaximisedAfterRelease, bool CaptureRetired, int AttemptedInputEvents, int InsertedInputEvents);
internal sealed record GubbTestCaptionBoundaryReceipt(string WindowId, long WindowHandle, string Renderer,
    int Dpi, double Scale, double SurfaceWidth, double SurfaceHeight, double Border, double TitleHeight,
    long LayoutRevision, IReadOnlyList<TestingWin32CaptionBoundaryHit> Hits,
    int AttemptedInputEvents, int InsertedInputEvents);
internal sealed record GubbTestCaptionMinimiseReceipt(string WindowId, long WindowHandle,
    bool IconicAfter, int ExpectedHitCode, int ActualHitCode,
    int AttemptedInputEvents, int InsertedInputEvents);
internal sealed record GubbTestCaptionMoveReceipt(string WindowId, long WindowHandle,
    int SafeTitleClientX, int SafeTitleClientY, int DeltaX, int DeltaY,
    int InitialLeft, int InitialTop, int FinalLeft, int FinalTop,
    int ClientWidth, int ClientHeight, uint Dpi,
    int AttemptedInputEvents, int InsertedInputEvents);

public sealed record GubbTestStep(string Action, string? Locator)
{
    public string Phase { get; init; } = "starting";
    public string? Status { get; init; }
    public string? Error { get; init; }
    public string? ExpectedText { get; init; }
    public string? ObservedText { get; init; }
    public string? ElementKind { get; init; }
    public string? ElementScope { get; init; }
    public bool? ElementEnabled { get; init; }
    public bool? ElementVisible { get; init; }
    public bool? ElementFocused { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ElementPointerCandidateEligible { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ElementIdentity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ElementAttachment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ElementRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ElementWindowId { get; init; }
    public double? TargetLeft { get; init; }
    public double? TargetTop { get; init; }
    public double? TargetWidth { get; init; }
    public double? TargetHeight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipLeft { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipTop { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipWidth { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipHeight { get; init; }
    public double? LogicalHitX { get; init; }
    public double? LogicalHitY { get; init; }
    public int? ScreenHitX { get; init; }
    public int? ScreenHitY { get; init; }
    public int AttemptedInputEvents { get; init; }
    public int InsertedInputEvents { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ExpectedWindowHandle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? ExpectedProcessId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GubbTestWaylandInput? WaylandInput { get; init; }
}
