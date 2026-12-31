using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Gubb.UiPilot.Protocol;
using Microsoft.Win32.SafeHandles;

namespace Gubb.UiPilot;

/// <summary>Runs an opted-in application and provides a guarded driver for its real window.</summary>
/// <remarks>The driver authenticates the child through its private pipe, verifies the window and input target, and closes the child during cleanup. Actions are bounded but not transactional: a failure can follow input already sent, which is reported in the receipt attached to the exception.</remarks>
public static partial class GubbTest
{
    private const string ReceiptKey = "Gubb.UiPilot.Receipt";
    private const int MaximumOutput = 16_384;
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Returns the run receipt attached to a failure from <see cref="RunAsync(string, Func{GubbTestApp, CancellationToken, Task}, GubbTestOptions?, CancellationToken)"/>, if present.</summary>
    /// <param name="exception">The exception caught from the run.</param>
    /// <returns>The run receipt, or <see langword="null"/> when the exception has no attached Gubb test receipt.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is <see langword="null"/>.</exception>
    public static GubbTestReceipt? GetReceipt(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Data[ReceiptKey] as GubbTestReceipt;
    }

    internal static void AttachReceipt(Exception exception, GubbTestReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(receipt);
        if (GetReceipt(exception) is null)
            exception.Data[ReceiptKey] = receipt;
    }

    /// <summary>Starts a local Windows or Linux application, runs actions against its authenticated main window, and returns the run receipt.</summary>
    /// <param name="executable">Path to the application executable.</param>
    /// <param name="script">Actions to run after the opted-in host reports a usable main window.</param>
    /// <param name="options">Child arguments, working directory and readiness, action and close deadlines.</param>
    /// <param name="cancellationToken">Cancels readiness or the active script; cleanup still retires the owned child.</param>
    /// <returns>A receipt describing the child, observed window, completed actions and cleanup outcome.</returns>
    /// <remarks>
    /// Windows uses the Win32 testing host. On Linux, build UiPilot from source and run it in the logged-in
    /// X11 or Wayland session with <c>XDG_RUNTIME_DIR</c>, the matching <c>DISPLAY</c> or <c>WAYLAND_DISPLAY</c>
    /// and permission to create a uinput device. There is no Linux UiPilot NuGet package. Linux replaces the main window's
    /// native title with a private run marker and requires that title to remain unchanged until the run ends. Each route verifies the exact
    /// child window and input target before sending supported input. A failed action does not undo earlier input. If the script fails, its
    /// exception carries the run receipt retrievable through <see cref="GetReceipt(Exception)"/>.</remarks>
    /// <exception cref="ArgumentException">The executable path is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="script"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The executable does not exist.</exception>
    /// <exception cref="PlatformNotSupportedException">The current platform has no supported ordinary test driver or required native process support.</exception>
    public static async Task<GubbTestReceipt> RunAsync(string executable, Func<GubbTestApp, CancellationToken, Task> script,
        GubbTestOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        ArgumentNullException.ThrowIfNull(script);
        options ??= new GubbTestOptions();
        ValidateTimeout(options.ReadyTimeout, nameof(options.ReadyTimeout));
        ValidateTimeout(options.ActionTimeout, nameof(options.ActionTimeout));
        ValidateTimeout(options.CloseTimeout, nameof(options.CloseTimeout));
        if (OperatingSystem.IsLinux())
            return await RunLinuxAsync(executable, script, options, cancellationToken).ConfigureAwait(false);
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
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Gubb.UiPilot currently requires Win32.");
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
                options.Win32PointerRouteTraceElementId, options.AllowInitialCaptionClick);
            await UntilExitAsync(session.WaitForReadyAsync(ready.Token), exit, child, phase, ready.Token).ConfigureAwait(false);

            if (options.PlaceInPrimaryLeftThird)
            {
                phase = "initial placement";
                await UntilExitAsync(session.PlaceInPrimaryLeftThirdAsync(ready.Token), exit, child, phase, ready.Token)
                    .ConfigureAwait(false);
            }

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

/// <summary>Configures child launch and the separate deadlines used by a test run.</summary>
public sealed class GubbTestOptions
{
    internal string? Win32PointerRouteTraceElementId { get; init; }
    internal bool PlaceInPrimaryLeftThird { get; init; }
    internal bool AllowInitialCaptionClick { get; init; }
    /// <summary>Arguments passed to the child without shell parsing.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
    /// <summary>Child working directory; defaults to the executable's directory.</summary>
    public string? WorkingDirectory { get; init; }
    /// <summary>Positive deadline for authentication and a usable main window. Defaults to 20 seconds.</summary>
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(20);
    /// <summary>Positive deadline applied separately to each driver action. Defaults to 5 seconds.</summary>
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Positive deadline for child exit after ordinary closure is requested. Defaults to 5 seconds.</summary>
    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>Provides access to the application window after the test host authenticates.</summary>
public sealed class GubbTestApp
{
    internal GubbTestApp(GubbTestWindow mainWindow) => MainWindow = mainWindow;
    /// <summary>The authenticated main window used by the script.</summary>
    public GubbTestWindow MainWindow { get; }
}

/// <summary>Actions and observations scoped to one application window or owned dialog.</summary>
public sealed class GubbTestWindow
{
    private readonly GubbTestSession _session;
    private readonly string? _dialogToken;
    private readonly TestingOwnedWindowScope? _ownedWindowScope;

    internal GubbTestWindow(GubbTestSession session, string? dialogToken = null,
        TestingOwnedWindowScope? ownedWindowScope = null) =>
        (_session, _dialogToken, _ownedWindowScope) = (session, dialogToken, ownedWindowScope);
    internal GubbTestSession Session => _session;

    internal GubbTestWindowInfo? WindowInfo => _session.WindowInfo;

    internal Task BeginPerformanceCaptureAsync(CancellationToken token)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Renderer frame capture is available on the ordinary window only.");
        return _session.BeginPerformanceCaptureAsync(token);
    }

    internal Task<System.Text.Json.JsonElement> EndPerformanceCaptureAsync(CancellationToken token)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Renderer frame capture is available on the ordinary window only.");
        return _session.EndPerformanceCaptureAsync(token);
    }

    /// <summary>Creates a view for an element addressed by its exact runtime ID.</summary>
    /// <param name="id">The non-empty ID assigned by the application.</param>
    /// <returns>A view that resolves the element when an action or observation is requested.</returns>
    public GubbTestElement ById(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return new GubbTestElement(_session, id, _dialogToken, ownedWindowScope: _ownedWindowScope);
    }

    internal Task<GubbTestWindow> OpenOwnedWindowAsync(string openerId, string childRootId,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Owned windows can be opened from the ordinary main window only.");
        return _session.OpenOwnedWindowAsync(openerId, childRootId, cancellationToken);
    }

    internal Task<GubbTestStep> ObserveOwnedClickAdmissionAsync(string id,
        CancellationToken cancellationToken = default)
    {
        if (_ownedWindowScope is not { } scope)
            throw new InvalidOperationException("Owned-window click admission requires an owned-window scope.");
        return _session.ObserveOwnedClickAdmissionAsync(scope, id, cancellationToken);
    }

    internal Task DragToScrollEdgeAndBackAsync(string sourceId, string viewportId, string destinationId,
        CancellationToken cancellationToken = default) =>
        _session.DragToScrollEdgeAndBackAsync(sourceId, viewportId, destinationId, cancellationToken);

    internal Task ClickOwnerAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_ownedWindowScope is not { } scope || _dialogToken is not null)
            throw new NotSupportedException("An owner click requires a selected owned-window view.");
        return _session.ClickOwnedOwnerAsync(scope, id, cancellationToken);
    }

    /// <summary>Reads the current window tree, or the current subtree rooted at one exact runtime ID.</summary>
    /// <param name="rootId">Optional exact runtime ID for a smaller subtree.</param>
    /// <param name="cancellationToken">Cancels the bounded read.</param>
    /// <returns>Current element observations in tree order. The read does not send input.</returns>
    /// <remarks>This operation is available for the ordinary window, not an owned-dialog view. A subtree ID must identify
    /// one current element. Element identities describe the current process and attachment only. They are not stable across
    /// launches. Use <see cref="Target(GubbTestInspectionElement)"/> to create a target that rechecks an observation before acting.</remarks>
    /// <exception cref="ArgumentException"><paramref name="rootId"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The window is closed, the requested root is missing, ambiguous or stale, or the tree exceeds the host's bound.</exception>
    /// <exception cref="NotSupportedException">The view is for an owned dialog or the host does not support live inspection.</exception>
    public Task<IReadOnlyList<GubbTestInspectionElement>> InspectAsync(string? rootId = null,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Live inspection is available on the ordinary window only.");
        if (rootId is not null) ArgumentException.ThrowIfNullOrEmpty(rootId);
        return _session.InspectAsync(this, rootId, cancellationToken);
    }

    /// <summary>Creates a safe action target from one element in an inspection made by this window.</summary>
    /// <param name="element">The exact element returned by this window's inspection.</param>
    /// <returns>A target whose actions recheck the inspected object before using input.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The observation came from another window or UiPilot session.</exception>
    public GubbTestTarget Target(GubbTestInspectionElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!ReferenceEquals(element.Origin.Window, this) || !ReferenceEquals(element.Origin.Session, _session))
            throw new InvalidOperationException("The inspected element belongs to another window or UiPilot session.");
        return new GubbTestTarget(GubbTestExactTarget.FromInspection(element, null, null));
    }

    /// <summary>Creates a safe action target identified by another element from the same inspection.</summary>
    /// <param name="element">The exact element to act on.</param>
    /// <param name="marker">The caller-selected element that identifies or labels the target.</param>
    /// <param name="relation">The concrete relationship the host must recheck.</param>
    /// <returns>A target whose actions recheck both inspected objects and their relationship.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> or <paramref name="marker"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="relation"/> is not a supported relation.</exception>
    /// <exception cref="InvalidOperationException">The observations are not from this window and session, the marker is not an
    /// exact-caption Label, or the observed Label.Target relationship does not identify the target.</exception>
    public GubbTestTarget Target(GubbTestInspectionElement element, GubbTestInspectionElement marker,
        GubbTestTargetRelation relation)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(marker);
        if (!Enum.IsDefined(relation)) throw new ArgumentOutOfRangeException(nameof(relation));
        if (!ReferenceEquals(element.Origin, marker.Origin) || !ReferenceEquals(element.Origin.Window, this) ||
            !ReferenceEquals(element.Origin.Session, _session))
            throw new InvalidOperationException("The target and marker must come from one inspection made by this window and UiPilot session.");
        if (marker.Kind != "Label" || marker.CaptionStatus != GubbTestCaptionStatus.Exact ||
            marker.Caption is null)
            throw new InvalidOperationException("An identifying marker must be an observed Label with exact caption text.");
        if (relation == GubbTestTargetRelation.LabelTarget &&
            (marker.AssociatedTargetIdentity != element.Identity || marker.AssociatedTargetAttachment != element.Attachment))
            throw new InvalidOperationException("The observed Label.Target association does not name the selected target.");
        return new GubbTestTarget(GubbTestExactTarget.FromInspection(element, marker, relation));
    }

    /// <summary>Captures the currently open anchored popup so later actions remain tied to that opening.</summary>
    /// <param name="cancellationToken">Cancels the bounded observation.</param>
    /// <returns>A scope for controls in the current anchored popup.</returns>
    internal Task<GubbTestAnchoredPopupScope> OpenAnchoredPopupAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Anchored popup scopes are available on the ordinary window only.");
        return _session.OpenAnchoredPopupAsync(cancellationToken);
    }

    /// <summary>Observes one exact action in the current blocking in-client prompt.</summary>
    internal Task<GubbTestPromptAction> ObservePromptActionAsync(string exactActionId, string exactVisibleLabel,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("In-client prompt actions are available on the ordinary window only.");
        ArgumentException.ThrowIfNullOrWhiteSpace(exactActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactVisibleLabel);
        if (exactActionId.Length > 512 || exactActionId.IndexOf('\0') >= 0 ||
            exactVisibleLabel.Length > 512 || exactVisibleLabel.IndexOf('\0') >= 0)
            throw new ArgumentOutOfRangeException(nameof(exactActionId), "Prompt action IDs and labels are limited to 512 characters and cannot contain null characters.");
        return _session.ObservePromptActionAsync(exactActionId, exactVisibleLabel, cancellationToken);
    }

    /// <summary>Creates typed state and input access for one DataGrid in the ordinary window.</summary>
    /// <param name="id">The DataGrid's runtime ID.</param>
    /// <returns>A DataGrid view tied to this testing session.</returns>
    public GubbTestDataGrid DataGrid(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("DataGrid testing is available on the ordinary window only.");
        return new GubbTestDataGrid(_session, id);
    }

    /// <summary>Creates typed occurrence access for one ListBox in the ordinary window.</summary>
    public GubbTestListBox ListBox(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("ListBox row testing is available on the ordinary window only.");
        return new GubbTestListBox(_session, id);
    }

    /// <summary>Reads a Label through one container's sole direct card UiInstance.</summary>
    public Task<GubbTestScopedLabelState?> ReadScopedLabelAsync(string scopeHostId, string labelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(scopeHostId);
        ArgumentException.ThrowIfNullOrEmpty(labelId);
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Scoped card Labels are available on the ordinary window only.");
        return _session.ReadScopedLabelAsync(scopeHostId, labelId, cancellationToken);
    }

    internal Task<GubbTestTreeViewLeafLocator> ReadTreeViewLeafLocatorAsync(string id,
        IReadOnlyList<string> exactPath, CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("TreeView row input is available on the ordinary window only.");
        return _session.ReadTreeViewLeafLocatorAsync(id, exactPath, cancellationToken);
    }

    internal Task ClickTreeViewLeafAsync(string id, GubbTestTreeViewLeafLocator locator,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("TreeView row input is available on the ordinary window only.");
        return _session.ClickTreeViewLeafAsync(id, locator, cancellationToken);
    }

    /// <summary>Creates date access for one Calendar or DatePicker in the ordinary window.</summary>
    /// <param name="id">The control's runtime ID.</param>
    /// <returns>A date view whose locators remain scoped to this view and control.</returns>
    public GubbTestCalendarDate CalendarDate(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Calendar date state is available on the ordinary window only.");
        return new GubbTestCalendarDate(_session, id);
    }

    /// <summary>Sends one supported key to the current keyboard target in this window.</summary>
    /// <param name="key">A key supported by the driver.</param>
    /// <param name="cancellationToken">Cancels the bounded action before or during input.</param>
    /// <remarks>The driver verifies the exact window and input admission first. Cancellation or refusal can follow partial input; inspect the receipt for attempted and inserted events.</remarks>
    public Task PressAsync(GubbTestKey key, CancellationToken cancellationToken = default) => _ownedWindowScope is { } scope
        ? _session.PressOwnedAsync(scope, key, cancellationToken)
        : _session.PressAsync(key, _dialogToken, cancellationToken);

    /// <summary>Holds one supported key on the current keyboard target for a bounded duration.</summary>
    /// <param name="key">A key supported by the native Wayland driver.</param>
    /// <param name="duration">How long to hold the key, from greater than zero through three seconds. The action timeout still bounds the complete operation.</param>
    /// <param name="cancellationToken">Cancels the action and releases the key if it has been pressed.</param>
    /// <remarks>The driver checks authenticated keyboard focus before pressing and while holding. This operation is currently supported only by the native Wayland driver.</remarks>
    public Task HoldKeyAsync(GubbTestKey key, TimeSpan duration, CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("Held-key input is not available in owned-window scopes.")
            : _session.HoldKeyAsync(key, duration, _dialogToken, cancellationToken);

    internal Task HoldShiftRightAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Held Shift+Right input is available on the ordinary main window only.");

        return _session.HoldShiftRightAsync(duration, cancellationToken);
    }

    internal Task<GubbTestAnchoredPopupScope> HoldKeyIntoAnchoredPopupAsync(GubbTestKey key, TimeSpan duration,
        string focusedElementId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(focusedElementId);
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Held-key anchored popup input is available on the ordinary window only.");
        return _session.HoldKeyIntoAnchoredPopupAsync(key, duration, focusedElementId, cancellationToken);
    }

    internal Task PressTerminalEscapeAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Terminal Escape is available for the ordinary main window only.");
        return _session.PressTerminalEscapeAsync(cancellationToken);
    }

    /// <summary>Presses one chord supported by the selected driver on its current keyboard target.</summary>
    /// <param name="chord">A supported key combination.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    /// <remarks>The selected route may report an unsupported chord. Verify the target window and foreground before relying on native input counts in the run receipt.</remarks>
    public Task PressChordAsync(GubbTestChord chord, CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("Key chords are not available in owned-window scopes.")
            : _session.PressChordAsync(chord, _dialogToken, cancellationToken);

    /// <summary>Reads the registered menu popup, or returns <see langword="null"/> when none is open.</summary>
    /// <param name="cancellationToken">Cancels the bounded observation.</param>
    /// <returns>The current menu rows and state, or <see langword="null"/> when no menu is registered.</returns>
    public Task<GubbTestMenuSnapshot?> ReadMenuAsync(CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("Menu state is not available in owned-window scopes.")
            : _session.ReadMenuAsync(_dialogToken, cancellationToken);

    internal Task<GubbTestMenuSnapshot> OpenMenuByKeyboardAsync(string headerId,
        CancellationToken cancellationToken = default) => _ownedWindowScope is not null
            ? throw new NotSupportedException("Menu-bar keyboard input is available on the ordinary main window only.")
            : _session.OpenMenuByKeyboardAsync(headerId, _dialogToken, cancellationToken);

    internal Task PressMenuKeyAsync(GubbTestMenuSnapshot expectedMenu, GubbTestKey key, string exactRowLabel,
        CancellationToken cancellationToken = default) => _ownedWindowScope is not null
            ? throw new NotSupportedException("Menu actions are not available in owned-window scopes.")
            : _session.PressMenuKeyAsync(expectedMenu, key, exactRowLabel, _dialogToken, cancellationToken);

    internal Task DismissMenuAsync(GubbTestMenuSnapshot expectedMenu, CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("Menu actions are not available in owned-window scopes.")
            : _session.DismissMenuAsync(expectedMenu, _dialogToken, cancellationToken);

    /// <summary>Reads committed client geometry and verifies it against the selected native window.</summary>
    /// <param name="cancellationToken">Cancels the bounded observation.</param>
    /// <returns>Current logical client size, physical pixel size, scale and geometry revision.</returns>
    /// <remarks>
    /// The driver checks the Win32 window and process, the X11 window or the Wayland surface against the application window.
    /// It retries until the action deadline. On timeout, check the last host status and Detail in the exception or receipt.
    /// </remarks>
    /// <exception cref="NotSupportedException">The selected test host does not expose native window geometry.</exception>
    public Task<GubbTestWindowGeometry> ReadGeometryAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Window geometry is available for the ordinary main window only.");
        return _session.ReadWindowGeometryAsync(cancellationToken);
    }

    internal Task<GubbTestScreenshot> CaptureScreenshotAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Main-window screenshots are available for the ordinary main window only.");
        return _session.CaptureScreenshotAsync(cancellationToken);
    }

    internal Task ActivateMainWindowForScreenshotAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Screenshot activation is available for the ordinary main window only.");
        return _session.ActivateMainWindowForScreenshotAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionButtonReceipt> ReadCaptionButtonHitAsync(GubbTestCaptionButton button,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption button checks are available for the ordinary main window only.");
        return _session.ReadCaptionButtonHitAsync(button, cancellationToken);
    }

    internal Task<GubbTestCaptionBoundaryReceipt> ReadGroupedCaptionBoundaryHitsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption boundary checks are available for the ordinary main window only.");
        return _session.ReadGroupedCaptionBoundaryHitsAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionMinimiseReceipt> MinimiseCaptionAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption actions are available for the ordinary main window only.");
        return _session.MinimiseCaptionAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionMoveReceipt> MoveGroupedCaptionWindowAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption movement is available for the ordinary main window only.");
        return _session.MoveGroupedCaptionWindowAsync(cancellationToken);
    }

    internal Task<GubbTestWindowPlacement> ReadNativePlacementAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Native placement is not available in generated dialog scopes.");
        return _session.ReadWindowPlacementAsync(_ownedWindowScope, cancellationToken);
    }

    internal Task MoveOwnedWindowToAsync(int targetLeft, int targetTop,
        CancellationToken cancellationToken = default)
    {
        TestingOwnedWindowScope scope = _ownedWindowScope
            ?? throw new NotSupportedException("Caption movement requires a pinned owned-window scope.");
        return _session.MoveOwnedWindowAsync(scope, targetLeft, targetTop, cancellationToken);
    }

    internal Task RunToolTipProofAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Tool-tip lifecycle checks are available for the ordinary main window only.");
        return _session.RunToolTipProofAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption button actions are available for the ordinary main window only.");
        return _session.ToggleCaptionMaximiseAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionThemeSwitchProofReceipt> RunCaptionThemeSwitchProofAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption theme-switch checks are available for the ordinary main window only.");
        return _session.RunCaptionThemeSwitchProofAsync(cancellationToken);
    }

    internal Task<GubbTestWaylandCaptionThemeSwitchProofReceipt> RunWaylandCaptionThemeSwitchProofAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption theme-switch checks are available for the ordinary main window only.");
        return _session.RunWaylandCaptionThemeSwitchProofAsync(cancellationToken);
    }

    internal Task<GubbTestCaptionButtonActionReceipt> CancelCaptionButtonDragAsync(GubbTestCaptionButton button,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption button actions are available for the ordinary main window only.");
        return _session.CancelCaptionButtonDragAsync(button, cancellationToken);
    }

    internal Task ActivateCaptionCloseAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Caption button actions are available for the ordinary main window only.");
        return _session.ActivateCaptionCloseAsync(cancellationToken);
    }

    /// <summary>Drags the right edge of the Gubb-drawn main window on Windows, X11 or Wayland.</summary>
    /// <param name="targetContentWidth">Requested content width in logical pixels. It must differ from the current width by more than one physical pixel.</param>
    /// <param name="cancellationToken">Cancels the bounded native resize.</param>
    /// <returns>The committed client geometry after the right-edge sizing operation.</returns>
    /// <remarks>The drivers verify the window and its right edge before dragging. On X11 use a single drag of
    /// up to 160 pixels at scale 1. The window manager can constrain the resulting width to the window minimum.
    /// Use a restored window. On Wayland the main surface must have keyboard focus, the pointer must enter the surface
    /// and the compositor must handle and release the resize gesture.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The width is non-finite, non-positive or within one physical pixel of the current width.</exception>
    /// <exception cref="InvalidOperationException">The driver cannot verify the main window, the right-edge hit or the resulting resize.</exception>
    /// <exception cref="NotSupportedException">The target is an owned dialogue or the driver does not support right-edge resizing.</exception>
    public Task<GubbTestWindowGeometry> ResizeRightEdgeAsync(double targetContentWidth,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Window resizing is available for the ordinary main window only.");
        return _session.ResizeRightEdgeAsync(targetContentWidth, cancellationToken);
    }

    internal Task<GubbTestWindowGeometry> ResizeRightEdgeAsync(double targetContentWidth,
        GubbTestOutlineResizeOutcome outcome, CancellationToken cancellationToken)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Window resizing is available for the ordinary main window only.");
        return _session.ResizeRightEdgeAsync(targetContentWidth, outcome, cancellationToken);
    }

    /// <summary>Requests normal closure of this exact main window.</summary>
    /// <param name="cancellationToken">Cancels the bounded close request.</param>
    /// <returns>A task that completes after the driver sends the close request.</returns>
    /// <remarks>Win32 posts a close request to the verified Gubb-drawn window. On Linux the authenticated X11 window or Wayland surface must
    /// currently own keyboard focus and the driver sends Alt+F4. The window manager or compositor must handle that shortcut as a close request. The application
    /// receives its ordinary close request. The run still waits for the child to exit within
    /// <see cref="GubbTestOptions.CloseTimeout"/>.</remarks>
    /// <exception cref="InvalidOperationException">The current window is not freshly authenticated and eligible for a normal close request.</exception>
    /// <exception cref="NotSupportedException">The active test driver does not support normal main-window closure.</exception>
    public Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_ownedWindowScope is { } scope) return _session.CloseOwnedWindowAsync(scope, cancellationToken);
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new NotSupportedException("Main-window closure is available from the ordinary window only.");
        return _session.RequestMainWindowCloseAsync(cancellationToken);
    }

    internal Task RequestCloseForPromptAsync(CancellationToken cancellationToken)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null)
            throw new NotSupportedException("Main-window close requests are available from the ordinary window only.");
        return _session.RequestMainWindowCloseForPromptAsync(cancellationToken);
    }

    /// <summary>Sends bounded native wheel input over a committed row in the exact current registered menu pane.</summary>
    /// <param name="expectedMenu">The menu snapshot that supplies the exact current popup.</param>
    /// <param name="anchor">A visible row in that snapshot to identify the pane and wheel point.</param>
    /// <param name="detents">Signed vertical wheel steps. Windows and Wayland accept 1 to 8 in either direction. X11 accepts only −1 or 1.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    /// <remarks>Scrolling the menu does not select or activate the anchor row.</remarks>
    public Task WheelMenuAsync(GubbTestMenuSnapshot expectedMenu, GubbTestMenuRow anchor, int detents = 1,
        CancellationToken cancellationToken = default) => _ownedWindowScope is not null
            ? throw new NotSupportedException("Menu input is not available in owned-window scopes.")
            : _session.WheelMenuAsync(expectedMenu, anchor, detents, _dialogToken, cancellationToken);

    /// <summary>Waits for an owned dialog with the requested role and exact title.</summary>
    /// <param name="role">The supported dialog role to match.</param>
    /// <param name="exactTitle">The exact, non-blank title, up to 512 UTF-16 code units without a null character.</param>
    /// <param name="cancellationToken">Cancels the bounded wait.</param>
    /// <returns>A view scoped to the matching dialog window.</returns>
    /// <remarks>The application opens the dialogue. This method waits for a matching title, role and owner.</remarks>
    public Task<GubbTestDialog> WaitForDialogAsync(GubbTestDialogRole role, string exactTitle,
        CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null) throw new InvalidOperationException("Dialogs cannot be selected from a scoped dialog.");
        return _session.WaitForDialogAsync(role, exactTitle, cancellationToken);
    }

    internal Task<GubbTestDialog> ClickAndWaitForDialogAsync(string openerId, GubbTestDialogRole role,
        string exactTitle, CancellationToken cancellationToken) => _ownedWindowScope is not null
            ? throw new NotSupportedException("Owned dialogs cannot be selected from owned-window scopes.")
            : _session.ClickAndWaitForDialogAsync(openerId, role, exactTitle, cancellationToken);

    internal Task<GubbTestDialog> ActivateMenuRowAndWaitForDialogAsync(string headerId, string exactLabel,
        GubbTestDialogRole role, string exactTitle, CancellationToken cancellationToken) => _ownedWindowScope is not null
            ? throw new NotSupportedException("Owned dialogs cannot be selected from owned-window scopes.")
            : _session.ActivateMenuRowAndWaitForDialogAsync(headerId, exactLabel, role, exactTitle, cancellationToken);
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

/// <summary>Actions scoped to the exact opening of an anchored popup.</summary>
/// <remarks>The scope does not own or close the popup. Opening a replacement creates a different scope.</remarks>
internal sealed class GubbTestAnchoredPopupScope
{
    private readonly GubbTestSession _session;
    private readonly long _rootIdentity;

    internal GubbTestAnchoredPopupScope(GubbTestSession session, long rootIdentity) =>
        (_session, _rootIdentity) = (session, rootIdentity);

    /// <summary>Creates a view for an element inside this exact popup opening.</summary>
    internal GubbTestElement ById(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return new GubbTestElement(_session, id, anchoredPopupRootIdentity: _rootIdentity);
    }

    /// <summary>Sends one supported key to the current keyboard target in this popup.</summary>
    internal Task PressAsync(GubbTestKey key, CancellationToken cancellationToken = default) =>
        _session.PressAsync(key, null, _rootIdentity, cancellationToken);

    /// <summary>Presses one supported key chord in the current popup keyboard target.</summary>
    internal Task PressChordAsync(GubbTestChord chord, CancellationToken cancellationToken = default) =>
        _session.PressChordAsync(chord, null, _rootIdentity, cancellationToken);
}

/// <summary>The axis used by an ordinary element wheel action.</summary>
internal enum GubbTestWheelAxis
{
    /// <summary>Scroll vertically over the current element hit.</summary>
    Vertical,
    /// <summary>Scroll horizontally over the current element hit.</summary>
    Horizontal
}

/// <summary>Actions and typed observations for one runtime ID or scoped native-dialog part.</summary>
public sealed partial class GubbTestElement
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    private readonly string? _dialogToken;
    private readonly string? _dialogPart;
    private readonly string? _dialogLabel;
    private readonly long? _anchoredPopupRootIdentity;
    private readonly TestingOwnedWindowScope? _ownedWindowScope;

    internal GubbTestElement(GubbTestSession session, string id, string? dialogToken = null,
        string? dialogPart = null, string? dialogLabel = null, long? anchoredPopupRootIdentity = null,
        TestingOwnedWindowScope? ownedWindowScope = null) =>
        (_session, _id, _dialogToken, _dialogPart, _dialogLabel, _anchoredPopupRootIdentity, _ownedWindowScope) =
            (session, id, dialogToken, dialogPart, dialogLabel, anchoredPopupRootIdentity, ownedWindowScope);

    /// <summary>Creates an owner-scoped tester for an ordinary editable ComboBox.</summary>
    public GubbTestComboBox AsComboBox()
    {
        EnsureOrdinaryElement();
        return new GubbTestComboBox(_session, _id);
    }

    /// <summary>Clicks the current admitted hit for this element.</summary>
    /// <param name="cancellationToken">Cancels the bounded action. A native down can already have been sent when cancellation is observed.</param>
    /// <remarks>The driver resolves and rechecks the target, window and foreground before input. The returned task completes after the action's release and observation path.</remarks>
    public Task ClickAsync(CancellationToken cancellationToken = default) => _ownedWindowScope is { } scope
        ? _dialogToken is null && _dialogPart is null && _anchoredPopupRootIdentity is null
            ? _session.ClickOwnedAsync(scope, _id, cancellationToken)
            : throw new InvalidOperationException("Owned-window clicks cannot be combined with another scope.")
        : _session.ClickAsync(_id, _dialogToken, _dialogPart, _dialogLabel, _anchoredPopupRootIdentity, cancellationToken);

    internal Task<GubbTestElementObservation> ObserveForCaseAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null || _dialogPart is not null || _anchoredPopupRootIdentity is not null)
            throw new NotSupportedException("Case element observation supports ordinary runtime-ID controls only.");
        return _ownedWindowScope is { } scope
            ? _session.ObserveElementForCaseAsync(_id, cancellationToken, scope)
            : _session.ObserveElementForCaseAsync(_id, cancellationToken);
    }

    /// <summary>Waits until the host reports the exact text for this element.</summary>
    /// <param name="expected">The exact expected string.</param>
    /// <param name="cancellationToken">Cancels the bounded wait.</param>
    /// <remarks>This is an observation, not a text-entry operation. Password contents are not exposed by the host.</remarks>
    public Task ExpectTextAsync(string expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (_ownedWindowScope is { } scope)
            return _session.ExpectTextOwnedAsync(scope, _id, expected, cancellationToken);
        return _session.ExpectTextAsync(_id, expected, _dialogToken, _dialogPart, _dialogLabel,
            _anchoredPopupRootIdentity, cancellationToken);
    }

    /// <summary>Waits for this exact element to own keyboard focus.</summary>
    /// <param name="cancellationToken">Cancels the bounded wait.</param>
    public Task ExpectFocusedAsync(CancellationToken cancellationToken = default) => _ownedWindowScope is { } scope
        ? _session.ExpectFocusedOwnedAsync(scope, _id, cancellationToken)
        : _session.ExpectFocusedAsync(_id, _dialogToken, _dialogPart, _dialogLabel,
            _anchoredPopupRootIdentity, cancellationToken);

    /// <summary>Reads bounded text, caret and selection state from a live TextBox or TextEditor identified by this element ID.</summary>
    /// <remarks>Password TextBox content and positions are masked. Text longer than 4096 UTF-16 code units is omitted whole; its length and positions remain available.</remarks>
    public Task<GubbTestTextState> ReadTextStateAsync(CancellationToken cancellationToken = default) =>
        _ownedWindowScope is { } scope
            ? _session.ReadOwnedTextStateAsync(scope, _id, cancellationToken)
            : _session.ReadTextStateAsync(_id, _dialogToken, _dialogPart, _dialogLabel,
                _anchoredPopupRootIdentity, cancellationToken);

    /// <summary>Reads the stored highlighting state and up to 32 foreground samples from an ordinary TextEditor by runtime ID.</summary>
    /// <remarks>Positions are UTF-16 offsets and may include the end offset. A null foreground means no highlighting span covers that position. This reads the current stored snapshot; it does not force highlighting or drawing.</remarks>
    public Task<GubbTestTextEditorHighlightingState> ReadTextEditorHighlightingAsync(
        IReadOnlyList<int> utf16Positions, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        if (_dialogToken is not null || _dialogPart is not null || _anchoredPopupRootIdentity is not null)
            throw new NotSupportedException("TextEditor highlighting observation supports ordinary runtime-ID controls, not scoped dialog controls.");
        return _session.ReadTextEditorHighlightingAsync(_id, utf16Positions, cancellationToken);
    }

    /// <summary>Reads bounded layout and scroll state for this ordinary TextEditor.</summary>
    /// <remarks>Bounds use logical coordinates relative to the window content origin; clip bounds show the visible part.</remarks>
    public Task<GubbTestTextEditorScrollState> ReadTextEditorScrollAsync(CancellationToken cancellationToken = default) =>
        ReadTextEditorScrollStateAsync(cancellationToken);

    internal Task<GubbTestTextEditorScrollFingerprintState> ReadTextEditorScrollFingerprintAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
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

    internal Task MovePointerToAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        return _session.MovePointerToAsync(_id, duration, cancellationToken);
    }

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

    private async Task<GubbTestTextEditorScrollState> ReadTextEditorScrollStateAsync(CancellationToken token)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("TextEditor scroll observation does not support scoped dialog parts.");
        return await _session.ReadPublicTextEditorScrollAsync(_id, _anchoredPopupRootIdentity, token).ConfigureAwait(false);
    }

    private Task RunOrdinaryTextEditorAction(Func<Task> action)
    {
        EnsureOrdinaryElement();
        return action();
    }

    private void EnsureOrdinaryElement()
    {
        if (_dialogToken is not null || _ownedWindowScope is not null || _dialogPart is not null ||
            _dialogLabel is not null || _anchoredPopupRootIdentity is not null)
            throw new NotSupportedException("This operation supports ordinary runtime-ID elements only.");
    }

    /// <summary>Types up to 2,048 printable characters into this focused text control without using the clipboard.</summary>
    /// <param name="text">Printable ASCII on either platform. Windows also accepts Latin-1 characters from U+00A0 to U+00FF.</param>
    /// <param name="cancellationToken">Cancels the input still to be sent.</param>
    /// <remarks>On Linux the active keymap must provide each character. Turn off Caps Lock, Num Lock and Scroll Lock.
    /// X11 does not support typing into a scoped dialogue.
    /// On Wayland, use <see cref="GubbTestDialog.ByFileName"/> or <see cref="GubbTestDialog.ByLocation"/> to type in the Gubb file picker.
    /// Wayland types into a scoped UiForm TextBox selected by ID only after the current child, revision,
    /// writability, focus, identity and attachment are confirmed before each key. Other dialog TextBoxes
    /// selected by ID remain unsupported; generated file-picker parts use their own authenticated locator.
    /// Check the receipt for any text entered before a refusal or cancellation.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The text exceeds 2,048 characters.</exception>
    /// <exception cref="ArgumentException">The text contains a control character or a character outside the supported range.</exception>
    public Task TypeTextAsync(string text, CancellationToken cancellationToken = default) => _ownedWindowScope is { } scope
        ? _session.TypeOwnedTextAsync(scope, _id, text, cancellationToken)
        : _session.TypeTextAsync(_id, text, _dialogToken, _dialogPart, _dialogLabel,
            _anchoredPopupRootIdentity, cancellationToken);

    /// <summary>Scrolls the current visible file row's ListBox by a bounded number of vertical wheel detents.</summary>
    public Task WheelAsync(int verticalDetents, CancellationToken cancellationToken = default)
    {
        if (_dialogPart != "FileRow" || _dialogToken is null || _dialogLabel is null)
            throw new InvalidOperationException("Wheel input is available only for an exact file-picker row locator.");
        return _session.WheelFilePickerRowAsync(_id, _dialogToken, _dialogLabel, verticalDetents, cancellationToken);
    }

    /// <summary>Scrolls over the current hit for this element using the selected platform's wheel input.</summary>
    /// <param name="axis">The vertical or horizontal wheel axis.</param>
    /// <param name="amount">A non-zero amount from −8 to 8. X11 accepts only vertical steps of −1 or 1.
    /// Windows uses wheel detents and Wayland records the delivered axis value.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    /// <remarks>The driver rechecks the authenticated window, current hit and native input admission before sending input.</remarks>
    internal Task<double> WheelAsync(GubbTestWheelAxis axis, int amount, CancellationToken cancellationToken = default) =>
        WheelElementAsync(axis, amount, cancellationToken);

    private Task<double> WheelElementAsync(GubbTestWheelAxis axis, int amount, CancellationToken token)
    {
        if (_dialogToken is not null || _ownedWindowScope is not null || _dialogPart is not null || _dialogLabel is not null)
            throw new NotSupportedException("Ordinary element wheel input is not available for scoped dialog parts.");
        return _session.WheelElementAsync(_id, axis, amount, _anchoredPopupRootIdentity, token);
    }

    /// <summary>Reads current state for one generated picker row or dialog button.</summary>
    /// <exception cref="NotSupportedException">This element is not a generated part in a scoped dialog.</exception>
    public Task<GubbTestDialogPartState> ReadDialogPartStateAsync(CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("Generated dialog part state is not available in owned-window scopes.")
            : _anchoredPopupRootIdentity is null
            ? _session.ReadDialogPartStateAsync(_id, _dialogToken, _dialogPart, _dialogLabel, cancellationToken)
            : throw new NotSupportedException("Generated dialog part state is not supported inside anchored popup scopes.");

    /// <summary>Reads the ordered pages and selected page from a live TabView identified by this element ID.</summary>
    /// <remarks>Page titles are exact display captions and duplicate titles are preserved. Snapshots over 256 pages or 4096 combined UTF-16 title and ID units fail without returning partial data.</remarks>
    public Task<GubbTestTabState> ReadTabStateAsync(CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("TabView state reads are not available in owned-window scopes.")
            : _anchoredPopupRootIdentity is null
            ? _session.ReadTabStateAsync(_id, _dialogToken, cancellationToken)
            : throw new NotSupportedException("TabView state reads are not supported inside anchored popup scopes.");

    /// <summary>Reads exact-ID control state without returning text or authorising native input.</summary>
    /// <remarks>A not-ready reply is reported as <see cref="GubbTestControlStateStatus.NotReady"/>, not treated as absence. Use <see cref="ExpectStateAsync(GubbTestControlStateExpectation, CancellationToken)"/> to wait for selected facts.</remarks>
    public Task<GubbTestControlState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        _ownedWindowScope is { } scope
            ? _session.ReadOwnedControlStateAsync(scope, _id, cancellationToken)
            : _session.ReadControlStateAsync(_id, _dialogToken, _anchoredPopupRootIdentity, cancellationToken);

    /// <summary>Reads the scalar values and named regions that this control explicitly exposes to live inspection.</summary>
    /// <param name="cancellationToken">Cancels the bounded read.</param>
    /// <returns>The declared values and each region's full local bounds and current visible intersection.</returns>
    /// <remarks>This is a separate, on-demand read. It does not expose application models or invoke values that the control
    /// has not declared. The ordinary element must have an exact runtime ID.</remarks>
    /// <exception cref="NotSupportedException">The element is scoped to an owned dialog or anchored popup, or the host does not support declared control inspection.</exception>
    /// <exception cref="InvalidOperationException">The ID is missing or ambiguous, or an inspected target is stale.</exception>
    public Task<GubbTestControlDetails> ReadDetailsAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        return _session.ReadControlDetailsAsync(_id, cancellationToken);
    }

    /// <summary>Reads committed pane geometry, exact divider identity and current capture for this SplitContainer.</summary>
    public async Task<GubbTestSplitContainerState> ReadSplitContainerStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        GubbTestControlState state = await _session.ReadControlStateAsync(_id, null,
            _anchoredPopupRootIdentity, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "SplitContainer" || state.SplitContainer is not { } split)
            throw new InvalidOperationException($"Element '{_id}' is not a present SplitContainer with committed divider geometry.");
        return split;
    }

    /// <summary>Drags this exact SplitContainer divider towards a bounded first-pane size and returns committed post-release state.</summary>
    /// <remarks>The native endpoint is projected through the current window scale; the returned size records any clamping or pixel rounding.</remarks>
    public Task<GubbTestSplitContainerState> ResizeSplitContainerDividerToAsync(double firstSize,
        CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        return _session.ResizeSplitContainerDividerToAsync(_id, firstSize, cancellationToken);
    }

    /// <summary>Waits for read-only state facts from the exact-ID control. The wait sends no input.</summary>
    /// <param name="expected">The exact facts to match, including optional appearance waiting.</param>
    /// <param name="cancellationToken">Cancels the bounded wait.</param>
    /// <remarks>Not-ready observations are retried. A missing ID is retried only with <see cref="GubbTestControlStateExpectation.WaitForAppearance"/>; without it, an absence expectation completes and other expectations fail.</remarks>
    public Task ExpectStateAsync(GubbTestControlStateExpectation expected, CancellationToken cancellationToken = default) =>
        _ownedWindowScope is not null
            ? throw new NotSupportedException("State waits are not available in owned-window scopes.")
            : _session.ExpectControlStateAsync(_id, _dialogToken, expected, _anchoredPopupRootIdentity, cancellationToken);

    /// <summary>Opens this element's registered menu and reads the resulting rows.</summary>
    /// <param name="cancellationToken">Cancels the bounded action and observation.</param>
    /// <returns>The committed menu snapshot after the opening action.</returns>
    public Task<GubbTestMenuSnapshot> OpenMenuAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        return _session.OpenMenuAsync(_id, _dialogToken, cancellationToken);
    }

    /// <summary>Dismisses the current menu through its supported keyboard dismissal route.</summary>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    public Task DismissMenuAsync(CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        return _session.DismissMenuAsync(_id, _dialogToken, cancellationToken);
    }

    /// <summary>Activates the unique current menu row with this exact visible label.</summary>
    /// <param name="exactVisibleLabel">The row caption, matched ordinally.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    /// <returns>The observed menu outcome and native input counts.</returns>
    public Task<GubbTestMenuActionResult> ActivateMenuRowAsync(string exactVisibleLabel,
        CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        ArgumentException.ThrowIfNullOrEmpty(exactVisibleLabel);
        return _session.ActivateMenuRowAsync(_id, exactVisibleLabel, null, _dialogToken, cancellationToken);
    }

    /// <summary>Activates a row from a current menu snapshot.</summary>
    /// <param name="row">The observed row, including its ordinal and popup level.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    /// <returns>The observed menu outcome and native input counts.</returns>
    public Task<GubbTestMenuActionResult> ActivateMenuRowAsync(GubbTestMenuRow row,
        CancellationToken cancellationToken = default)
    {
        EnsureOrdinaryElement();
        ArgumentNullException.ThrowIfNull(row);
        return _session.ActivateMenuRowAsync(_id, null, row, _dialogToken, cancellationToken);
    }
}

internal sealed record GubbTestElementObservation(string Kind, bool Enabled, bool Visible,
    double? Left, double? Top, double? Width, double? Height, string? Text);

internal sealed record GubbTestWindowPlacement(int Left, int Top, int Right, int Bottom,
    int WorkLeft, int WorkTop, int WorkRight, int WorkBottom, uint Dpi);

/// <summary>Owner-scoped operations for one ordinary editable ComboBox.</summary>
public sealed class GubbTestComboBox
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    internal GubbTestComboBox(GubbTestSession session, string id) => (_session, _id) = (session, id);

    /// <summary>Resolves the current editable TextBox owned by this ComboBox.</summary>
    /// <param name="cancellationToken">Cancels the bounded owner/editor observation.</param>
    /// <returns>A target pinned to this ComboBox and its current editor.</returns>
    public Task<GubbTestTarget> GetEditorAsync(CancellationToken cancellationToken = default) =>
        _session.GetComboBoxEditorTargetAsync(_id, cancellationToken);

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
        (GubbTestControlState state, string? detail) = await _session.ReadControlStateWithDetailAsync(
            _id, cancellationToken).ConfigureAwait(false);
        if (state.Status != GubbTestControlStateStatus.Present)
            throw new InvalidOperationException($"ComboBox '{_id}' selection observation returned '{state.Status}'. " +
                (detail ?? "The host did not report selection state."));
        if (state.Kind != "ComboBox" ||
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
    /// <summary>The exact visible option label.</summary>
    public string Label => Row.Label;
    /// <summary>The option's zero-based index in the current popup generation.</summary>
    public int Index => Row.Index;
    /// <summary>The current tentative selection index, which may differ from the committed selection.</summary>
    public int TentativeIndex => Row.TentativeIndex;
    /// <summary>The popup generation in which this option was observed.</summary>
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

    /// <summary>Reads committed grid, viewport and selection state, optionally including exact cell addresses.</summary>
    /// <param name="cells">Cells to include; <see langword="null"/> requests the default bounded snapshot.</param>
    /// <param name="cancellationToken">Cancels the bounded observation.</param>
    /// <returns>A snapshot containing only the requested cell values and current grid facts.</returns>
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

    /// <summary>Sends an admitted Down or Escape to the open popup owned by this exact selected fixed-choice draft.</summary>
    public Task PressChoicePopupKeyAsync(GubbTestDataGridCellLocator cell, GubbTestKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (key is not (GubbTestKey.Down or GubbTestKey.Escape))
            throw new ArgumentOutOfRangeException(nameof(key), "The current DataGrid choice popup route admits Down and Escape only.");
        return _session.PressDataGridChoicePopupKeyAsync(_id, cell, key, cancellationToken);
    }

    /// <summary>Opens the selected fixed-choice draft popup with an authenticated Space key.</summary>
    public Task OpenChoicePopupAsync(GubbTestDataGridCellLocator cell,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return _session.OpenDataGridChoicePopupAsync(_id, cell, cancellationToken);
    }

    /// <summary>Clicks the exact current cell identified by this grid's locator.</summary>
    /// <param name="cell">A locator created from this grid and current row generation.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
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

/// <summary>Reads ListBox occurrence identity and admits physical clicks on a labelled row field.</summary>
/// <remarks>Both hosts report count, selection, row and scoped label state. Resolving a row for physical input and clicking it require the Win32 driver.</remarks>
public sealed class GubbTestListBox
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    internal GubbTestListBox(GubbTestSession session, string id) => (_session, _id) = (session, id);

    /// <summary>Reads the current count and all selected occurrence indexes, including when the list is empty.</summary>
    /// <param name="cancellationToken">Cancels the bounded read.</param>
    /// <returns>The current ListBox identity, attachment, count and selected zero-based occurrences.</returns>
    public Task<GubbTestListBoxState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        _session.ReadListBoxStateAsync(_id, cancellationToken);

    /// <summary>Resolves one zero-based occurrence and the visible hit area of one named card Label for guarded Win32 input.</summary>
    /// <param name="index">The zero-based occurrence in the current list.</param>
    /// <param name="labelId">The exact runtime ID of the Label inside that row's card.</param>
    /// <param name="cancellationToken">Cancels the bounded read.</param>
    /// <returns>A locator tied to the current list, row occurrence, window and visible Label hit point.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="labelId"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="labelId"/> is empty.</exception>
    /// <exception cref="NotSupportedException">The active host can report ListBox state but does not support guarded Win32 row input.</exception>
    public Task<GubbTestListBoxRowLocator> RowAsync(int index, string labelId,
        CancellationToken cancellationToken = default)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        ArgumentException.ThrowIfNullOrEmpty(labelId);
        return _session.ReadListBoxRowAsync(_id, index, labelId, cancellationToken);
    }

    /// <summary>Reads one occurrence's semantic text and visible geometry. Without a label ID, the text is the ListItem text and the bounds are the clipped row rectangle.</summary>
    /// <param name="index">The zero-based occurrence to read.</param>
    /// <param name="labelId">An optional non-empty card Label ID. When supplied, only that Label's text and visible bounds are returned.</param>
    /// <param name="cancellationToken">Cancels the read before it completes.</param>
    /// <returns>The current occurrence and either its clipped row bounds or the named Label's visible bounds. The observation does not authorise a click.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
    public Task<GubbTestListBoxRow> ReadRowAsync(int index, string? labelId = null,
        CancellationToken cancellationToken = default)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        return _session.ReadListBoxRowStateAsync(_id, index, labelId, cancellationToken);
    }

    /// <summary>Clicks the exact current row occurrence at its observed Label hit point.</summary>
    /// <param name="row">A current locator returned by <see cref="RowAsync(int, string, CancellationToken)"/>.</param>
    /// <param name="cancellationToken">Cancels the bounded action. A native press may already have been sent when cancellation is observed.</param>
    /// <returns>A task that completes after the guarded click and post-action observation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The row, ListBox, window or visible Label hit changed after the locator was read.</exception>
    /// <exception cref="NotSupportedException">The active host does not support guarded Win32 row input.</exception>
    public Task ClickAsync(GubbTestListBoxRowLocator row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _session.ClickListBoxRowAsync(_id, row, cancellationToken);
    }
}

/// <summary>Current ListBox item count and selected occurrence indexes.</summary>
public sealed record GubbTestListBoxState(long ListIdentity, long ListAttachment, int Count,
    IReadOnlyList<int> SelectedIndexes);

/// <summary>Observed state for one ListBox occurrence. Without a label ID, text and bounds describe the item and clipped row; with a label ID, they describe only that card Label. A read does not grant permission to click the row.</summary>
public sealed record GubbTestListBoxRow(int Index, long Identity, bool Selected, bool Checked,
    bool Focused, bool Visible, string? LabelText, double? Left, double? Top,
    double? Width, double? Height, double? HitX, double? HitY);

/// <summary>Label text and current visible bounds resolved inside one card instance.</summary>
public sealed record GubbTestScopedLabelState(long Identity, bool Visible, bool Focused,
    string? Text, double? Left, double? Top, double? Width, double? Height);

/// <summary>A row occurrence tied to one current ListBox and window identity.</summary>
public sealed record GubbTestListBoxRowLocator(string ListId, string SessionIdentity, string WindowId,
    long ListIdentity, long ListAttachment, int Index, long RowIdentity, string LabelId,
    double HitX, double HitY)
{
    internal TestingListBoxTarget Target => new(Index, RowIdentity, LabelId, HitX, HitY);
}

/// <summary>Actions scoped to one owned native dialog discovered during a test run.</summary>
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

    /// <summary>The role used to match this owned dialog.</summary>
    public GubbTestDialogRole Role { get; }
    /// <summary>The exact title used to match this owned dialog.</summary>
    public string Title { get; }
    /// <summary>A window view scoped to this dialog's exact native identity.</summary>
    public GubbTestWindow Window { get; }
    /// <summary>Creates an element view within this dialog.</summary>
    public GubbTestElement ById(string id) => Window.ById(id);
    /// <summary>Creates a view for the file picker's file-name entry.</summary>
    public GubbTestElement ByFileName()
    {
        RequireFilePicker();
        return new GubbTestElement(_session,
            TestingProtocol.GeneratedDialogPartId("FileName")!, _token, "FileName");
    }

    /// <summary>Locates the current file picker's Location text box.</summary>
    public GubbTestElement ByLocation()
    {
        RequireFilePicker();
        return new GubbTestElement(_session,
            TestingProtocol.GeneratedDialogPartId("FilePickerLocation")!, _token, "FilePickerLocation");
    }

    /// <summary>Creates a locator for the file row with this exact visible label.</summary>
    /// <param name="exactVisibleLabel">The visible row label to resolve in the current picker listing.</param>
    public GubbTestElement FileRow(string exactVisibleLabel)
    {
        RequireFilePicker();
        ValidateVisibleLabel(exactVisibleLabel);
        return new GubbTestElement(_session, TestingProtocol.GeneratedDialogPartId("FileRow")!, _token,
            "FileRow", exactVisibleLabel);
    }

    /// <summary>Creates a view for the unique current dialog button with this exact label.</summary>
    /// <param name="exactVisibleLabel">The button's exact visible caption.</param>
    public GubbTestElement ByButtonLabel(string exactVisibleLabel)
    {
        ValidateVisibleLabel(exactVisibleLabel);
        return new GubbTestElement(_session, TestingProtocol.GeneratedDialogPartId("ButtonLabel")!, _token,
            "ButtonLabel", exactVisibleLabel);
    }

    /// <summary>Locates an exact action in the current file-picker overwrite prompt.</summary>
    public GubbTestElement OverwriteAction(string exactLabel)
    {
        RequireFilePicker();
        ValidateVisibleLabel(exactLabel);
        if (exactLabel is not ("Cancel" or "Replace"))
            throw new ArgumentException("The overwrite action must be exactly Cancel or Replace.", nameof(exactLabel));
        return new GubbTestElement(_session, TestingProtocol.GeneratedDialogPartId("PickerOverwriteAction")!, _token,
            "PickerOverwriteAction", exactLabel);
    }
    /// <summary>Sends one supported key to the current target in this exact dialog.</summary>
    /// <param name="key">A supported key.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    public Task PressAsync(GubbTestKey key, CancellationToken cancellationToken = default) =>
        Window.PressAsync(key, cancellationToken);
    /// <summary>Sends one supported chord to the current target in this exact dialog.</summary>
    /// <param name="chord">A supported key chord.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    public Task PressChordAsync(GubbTestChord chord, CancellationToken cancellationToken = default) =>
        Window.PressChordAsync(chord, cancellationToken);
    /// <summary>Waits until this dialog's exact native window is no longer current.</summary>
    /// <param name="cancellationToken">Cancels the bounded wait.</param>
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

/// <summary>Owned dialog roles that a supported test host identifies by exact title and ownership.</summary>
public enum GubbTestDialogRole
{
    /// <summary>A Gubb-drawn owner-modal file picker opened with <c>UiFilePickerProvider.Gubb</c>.</summary>
    FilePicker,
    /// <summary>A supported message dialog owned by the application window.</summary>
    MessageDialog,
    /// <summary>A supported message box owned by the application window.</summary>
    MessageBox,
    /// <summary>A C# or compiled UiForm opened as an owner-modal window.</summary>
    UiForm
}

/// <summary>Current read-only state for an identified generated dialog part.</summary>
public sealed record GubbTestDialogPartState(bool Visible, bool Enabled, bool Focused, bool? Selected);

internal sealed record GubbTestOwnedDialogInputFacts(nint ChildHandle, nint OwnerHandle, bool ChildEnabled,
    bool OwnerEnabled, bool OwnerInputBlocked, uint ChildThreadId, uint OwnerThreadId);

/// <summary>Individual keys supported by the guarded input routes.</summary>
/// <remarks>On Wayland, the active keymap must expose the requested key or the action is refused before input is sent.</remarks>
public enum GubbTestKey
{
    /// <summary>The 7 key on the main keyboard.</summary>
    Digit7,
    /// <summary>Enter.</summary>
    Enter,
    /// <summary>Escape.</summary>
    Escape,
    /// <summary>Tab.</summary>
    Tab,
    /// <summary>Left arrow.</summary>
    Left,
    /// <summary>Up arrow.</summary>
    Up,
    /// <summary>Right arrow.</summary>
    Right,
    /// <summary>Down arrow.</summary>
    Down,
    /// <summary>F2.</summary>
    F2,
    /// <summary>F6.</summary>
    F6,
    /// <summary>F8.</summary>
    F8,
    /// <summary>Space.</summary>
    Space,
    /// <summary>F3.</summary>
    F3,
    /// <summary>Home.</summary>
    Home,
    /// <summary>End.</summary>
    End,
    /// <summary>Page up.</summary>
    PageUp,
    /// <summary>Page down.</summary>
    PageDown,
    /// <summary>The Z key.</summary>
    Z,
    /// <summary>Backspace.</summary>
    Backspace,
    /// <summary>F10.</summary>
    F10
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

/// <summary>Which existing TextEditor scrollbar to inspect or operate.</summary>
public enum GubbTestScrollOrientation
{
    /// <summary>The vertical scrollbar.</summary>
    Vertical,
    /// <summary>The horizontal scrollbar.</summary>
    Horizontal
}

/// <summary>Committed TextEditor viewport, clipping, wrapping and scroll ranges.</summary>
/// <param name="ViewportLeft">Viewport left in logical window-content coordinates.</param>
/// <param name="ViewportTop">Viewport top in logical window-content coordinates.</param>
/// <param name="ViewportWidth">Viewport width in logical units.</param>
/// <param name="ViewportHeight">Viewport height in logical units.</param>
/// <param name="ViewportClipLeft">Visible clipped viewport left in logical window-content coordinates.</param>
/// <param name="ViewportClipTop">Visible clipped viewport top in logical window-content coordinates.</param>
/// <param name="ViewportClipWidth">Visible clipped viewport width.</param>
/// <param name="ViewportClipHeight">Visible clipped viewport height.</param>
/// <param name="WordWrap">Whether the editor wraps text at the viewport width.</param>
/// <param name="VerticalBarVisible">Whether the vertical scrollbar is visible.</param>
/// <param name="HorizontalBarVisible">Whether the horizontal scrollbar is visible.</param>
/// <param name="HorizontalOffset">Current horizontal scroll offset in logical units.</param>
/// <param name="HorizontalUpperBound">Maximum reported horizontal offset.</param>
/// <param name="VerticalOffset">Current vertical scroll offset in logical units.</param>
/// <param name="VerticalUpperBound">Maximum reported vertical offset.</param>
/// <param name="VerticalBar">Committed vertical track and thumb, when visible.</param>
/// <param name="HorizontalBar">Committed horizontal track and thumb, when visible.</param>
/// <param name="TextLength">Current text length in UTF-16 code units.</param>
public sealed record GubbTestTextEditorScrollState(double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, bool WordWrap, bool VerticalBarVisible,
    bool HorizontalBarVisible, double HorizontalOffset, double HorizontalUpperBound,
    double VerticalOffset, double VerticalUpperBound, GubbTestTextEditorScrollBar? VerticalBar,
    GubbTestTextEditorScrollBar? HorizontalBar, int TextLength);

/// <summary>Logical track and thumb bounds for one visible TextEditor scrollbar.</summary>
/// <param name="Track">The scrollbar's committed track geometry.</param>
/// <param name="Thumb">The scrollbar's committed thumb geometry.</param>
public sealed record GubbTestTextEditorScrollBar(GubbTestGeometry Track, GubbTestGeometry Thumb);

internal sealed record GubbTestTextEditorScrollFingerprintState(double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, double VerticalOffset, double VerticalUpperBound,
    double? PointerX, double? PointerY, long ElementAttachment, long ContentRevision, long LayoutRevision,
    int TextLength, string TextFingerprint);

/// <summary>Logical bounds and their visible intersection with the window content clip.</summary>
/// <param name="Left">Left edge in logical window-content coordinates.</param>
/// <param name="Top">Top edge in logical window-content coordinates.</param>
/// <param name="Width">Unclipped width in logical units.</param>
/// <param name="Height">Unclipped height in logical units.</param>
/// <param name="ClipLeft">Left edge of the visible intersection.</param>
/// <param name="ClipTop">Top edge of the visible intersection.</param>
/// <param name="ClipWidth">Visible width; zero when fully clipped.</param>
/// <param name="ClipHeight">Visible height; zero when fully clipped.</param>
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

/// <summary>Supported key combinations sent as one bounded input action.</summary>
public enum GubbTestChord
{
    /// <summary>Control+F.</summary>
    ControlF,
    /// <summary>Control+S.</summary>
    ControlS,
    /// <summary>Control+Z.</summary>
    ControlZ,
    /// <summary>Control+Y.</summary>
    ControlY,
    /// <summary>Shift+Enter.</summary>
    ShiftEnter,
    /// <summary>Shift+Tab.</summary>
    ShiftTab,
    /// <summary>Control+A.</summary>
    ControlA,
    /// <summary>Shift+F8.</summary>
    ShiftF8,
    /// <summary>Shift+F3.</summary>
    ShiftF3,
    /// <summary>Shift+Home.</summary>
    ShiftHome,
    /// <summary>Shift+End.</summary>
    ShiftEnd,
    /// <summary>Control+C.</summary>
    ControlC,
    /// <summary>Control+X.</summary>
    ControlX,
    /// <summary>Control+V.</summary>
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

/// <summary>Whether the host resolved an exact runtime ID in a committed observation.</summary>
public enum GubbTestControlStateStatus
{
    /// <summary>The ID resolved and the host returned current state.</summary>
    Present,
    /// <summary>The completed observation confirms that the ID is absent.</summary>
    Missing,
    /// <summary>The host could not inspect completed state; this does not prove absence.</summary>
    NotReady
}

/// <summary>Read-only state for an exact-ID control. Geometry is logical and may include zero-size clipped bounds.</summary>
/// <param name="Status">Present when the exact ID resolved, Missing only on a verified host reply, or NotReady while the host cannot inspect it.</param>
/// <param name="Kind">The host-reported control kind when present.</param>
/// <param name="Enabled">Whether the control accepts its ordinary enabled interaction.</param>
/// <param name="Visible">Whether the control is visible in the committed tree.</param>
/// <param name="Focused">Whether the control owns keyboard focus.</param>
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
    /// <summary>Exact displayed caption, including an empty string when the host reports an empty caption.</summary>
    public string? Caption { get; init; }
    /// <summary>How the host reported the displayed caption. Null means an older host did not send caption fields.</summary>
    public GubbTestCaptionStatus? CaptionStatus { get; init; }
    /// <summary>Typed values for the supported control kind, when supplied by the host.</summary>
    public GubbTestControlValue? Value { get; init; }
    /// <summary>Committed divider, pane and capture facts for a SplitContainer.</summary>
    public GubbTestSplitContainerState? SplitContainer { get; init; }
}

/// <summary>Describes whether a current displayed caption was included in a control observation.</summary>
public enum GubbTestCaptionStatus
{
    /// <summary>The exact, non-empty displayed caption is available.</summary>
    Exact,
    /// <summary>The host supports captions for this element, and its displayed caption is empty.</summary>
    Empty,
    /// <summary>The element belongs to a hidden branch and no caption is returned.</summary>
    Hidden,
    /// <summary>The host omitted caption text for this element.</summary>
    Omitted,
    /// <summary>The host intentionally withheld the caption.</summary>
    Suppressed,
    /// <summary>The displayed caption exceeds the host's bounded text limit.</summary>
    OverLimit
}

/// <summary>A read-only observation of one element in a live Gubb window.</summary>
/// <remarks>Identities are current-process observations, not stable identifiers across launches. An observation does not authorise input.</remarks>
public sealed class GubbTestInspectionElement
{
    internal GubbTestInspectionElement(GubbTestInspectionOrigin origin, long identity, long attachment,
        long? parentIdentity, long? nearestInstanceIdentity,
        long? associatedTargetIdentity, long? associatedTargetAttachment,
        string? id, string kind, bool enabled, bool visible, bool focused, string? caption,
        GubbTestCaptionStatus captionStatus, GubbTestBounds? bounds, GubbTestBounds? clippedBounds)
    {
        Origin = origin;
        Identity = identity;
        Attachment = attachment;
        ParentIdentity = parentIdentity;
        NearestInstanceIdentity = nearestInstanceIdentity;
        AssociatedTargetIdentity = associatedTargetIdentity;
        AssociatedTargetAttachment = associatedTargetAttachment;
        Id = id;
        Kind = kind;
        Enabled = enabled;
        Visible = visible;
        Focused = focused;
        Caption = caption;
        CaptionStatus = captionStatus;
        Bounds = bounds;
        ClippedBounds = clippedBounds;
    }

    /// <summary>The exact runtime ID, or null for an unnamed element.</summary>
    public string? Id { get; }
    /// <summary>The framework-reported element kind.</summary>
    public string Kind { get; }
    /// <summary>Identity of this element object within the current process.</summary>
    public long Identity { get; }
    /// <summary>Attachment revision for this identity.</summary>
    public long Attachment { get; }
    /// <summary>Parent identity in the inspected tree, when present.</summary>
    public long? ParentIdentity { get; }
    /// <summary>Nearest containing UiInstance identity, when present.</summary>
    public long? NearestInstanceIdentity { get; }
    /// <summary>Identity of the current control selected by a Label.Target association, when present.</summary>
    public long? AssociatedTargetIdentity { get; }
    /// <summary>Attachment revision for the control selected by Label.Target, when present.</summary>
    public long? AssociatedTargetAttachment { get; }
    /// <summary>Whether the element accepts its ordinary enabled interaction.</summary>
    public bool Enabled { get; }
    /// <summary>Whether the element is visible in the completed tree.</summary>
    public bool Visible { get; }
    /// <summary>Whether the element currently owns keyboard focus.</summary>
    public bool Focused { get; }
    /// <summary>The exact displayed caption when available; no diagnostic shortening is applied.</summary>
    public string? Caption { get; }
    /// <summary>Whether caption text is available, empty, omitted, suppressed or over the host limit.</summary>
    public GubbTestCaptionStatus CaptionStatus { get; }
    /// <summary>Committed logical bounds before clipping, when the element has placement.</summary>
    public GubbTestBounds? Bounds { get; }
    /// <summary>Committed logical bounds intersected with ancestor clipping and the window viewport.</summary>
    public GubbTestBounds? ClippedBounds { get; }

    internal GubbTestInspectionOrigin Origin { get; }
}

internal sealed class GubbTestInspectionOrigin(GubbTestWindow window, string windowId,
    string scope, long rootIdentity, long rootAttachment)
{
    internal GubbTestWindow Window { get; } = window;
    internal GubbTestSession Session => Window.Session;
    internal string WindowId { get; } = windowId;
    internal string Scope { get; } = scope;
    internal long RootIdentity { get; } = rootIdentity;
    internal long RootAttachment { get; } = rootAttachment;
}

/// <summary>The explicit observed relationship used to identify an action target.</summary>
public enum GubbTestTargetRelation
{
    /// <summary>The marker and action are children of the same observed row.</summary>
    SameRow,
    /// <summary>The target is the TextBox after the marker, before the next Label under that parent.</summary>
    FollowingTextBoxBeforeNextLabel,
    /// <summary>The marker Label currently names this exact target through its Target property.</summary>
    LabelTarget
}

/// <summary>A current inspected element whose identity is rechecked before UiPilot acts on it.</summary>
public sealed class GubbTestTarget
{
    internal GubbTestTarget(GubbTestExactTarget exactTarget) => ExactTarget = exactTarget;

    internal GubbTestExactTarget ExactTarget { get; }
    private GubbTestSession Session => ExactTarget.Session;

    /// <summary>Clicks the current target after rechecking its inspected identity and relationship.</summary>
    /// <param name="cancellationToken">Cancels the bounded action. A native press may already have been sent when cancellation is observed.</param>
    /// <returns>A task that completes after release and the driver's post-action observation.</returns>
    public Task ClickAsync(CancellationToken cancellationToken = default) =>
        Session.ClickTargetAsync(this, cancellationToken);

    /// <summary>Clicks a named visible rectangle exposed by this exact control.</summary>
    /// <param name="key">The case-sensitive region key returned in its control details.</param>
    /// <param name="cancellationToken">Cancels the bounded action.</param>
    /// <returns>A task that completes after the admitted click and its post-action observation.</returns>
    /// <remarks>The host resolves the current rectangle and admits a point inside its visible clipped area. It does not fall back to the centre of the control.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty or invalid.</exception>
    /// <exception cref="InvalidOperationException">The inspected target or region is missing, ambiguous or stale.</exception>
    public Task ClickRegionAsync(string key, CancellationToken cancellationToken = default) =>
        Session.ClickTargetRegionAsync(this, key, cancellationToken);

    internal Task DragControlAsync((double X, double Y) start, string? region,
        (double X, double Y)[] moves, int? interruptAfter,
        Func<int, GubbTestControlDetails, bool> reached, CancellationToken cancellationToken = default) =>
        Session.DragControlTargetAsync(this, start, region, moves, interruptAfter, reached, cancellationToken);

    /// <summary>Waits for the current target to own keyboard focus.</summary>
    public Task ExpectFocusedAsync(CancellationToken cancellationToken = default) =>
        Session.ExpectTargetFocusedAsync(this, cancellationToken);

    /// <summary>Reads text from the exact current target.</summary>
    public Task<GubbTestTextState> ReadTextStateAsync(CancellationToken cancellationToken = default) =>
        Session.ReadTargetTextStateAsync(this, cancellationToken);

    /// <summary>Reads scalar values and named regions exposed by the exact inspected control.</summary>
    /// <param name="cancellationToken">Cancels the bounded read.</param>
    /// <returns>The values and named regions declared by that control.</returns>
    /// <remarks>The host rechecks the same control identity and attachment. A replacement at the same ID is not read.
    /// Region bounds are in the control's full local logical coordinates. Use <see cref="ClickRegionAsync(string, CancellationToken)"/>
    /// to request input within a region's currently visible intersection.</remarks>
    public Task<GubbTestControlDetails> ReadDetailsAsync(CancellationToken cancellationToken = default) =>
        Session.ReadTargetControlDetailsAsync(this, cancellationToken);

    /// <summary>Types printable text into the exact focused target.</summary>
    /// <remarks>Windows accepts printable ASCII and Latin-1. On Wayland, use printable ASCII available on the active
    /// keymap with Caps Lock, Num Lock and Scroll Lock off.</remarks>
    public Task TypeTextAsync(string text, CancellationToken cancellationToken = default) =>
        Session.TypeTargetTextAsync(this, text, cancellationToken);

    internal Task HoldBackspaceAsync(TimeSpan duration, CancellationToken cancellationToken = default) =>
        Session.HoldComboBoxEditorBackspaceAsync(this, duration, cancellationToken);
}

/// <summary>Scalar values and named regions explicitly exposed by one control.</summary>
/// <param name="Target">The exact control reference returned with the values.</param>
/// <param name="Values">The declared scalar values in the order supplied by the control.</param>
/// <remarks><see cref="Regions"/> reports each control-local logical rectangle and its visible clipped intersection.
/// <see cref="GubbTestTarget.ClickRegionAsync(string, CancellationToken)"/> admits input only within that intersection.</remarks>
public sealed record GubbTestControlDetails(GubbTestTarget Target,
    IReadOnlyList<GubbTestControlDetailValue> Values)
{
    /// <summary>Named full local rectangles and their current visible window intersections.</summary>
    public IReadOnlyList<GubbTestControlDetailRegion> Regions { get; init; } = Array.Empty<GubbTestControlDetailRegion>();

    /// <summary>Looks up an integer by its declared name without confusing a missing value with zero.</summary>
    /// <param name="name">The exact, case-sensitive name declared by the control.</param>
    /// <returns>The lookup status and value when the declared integer is available.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="System.IO.InvalidDataException">The host reports an available value without its integer value.</exception>
    public GubbTestInspectionLookup<int> GetInteger(string name) => Lookup<int>(name, "integer",
        static value => value.IntegerValue);

    /// <summary>Looks up a Boolean by its declared name without confusing a missing value with false.</summary>
    /// <param name="name">The exact, case-sensitive name declared by the control.</param>
    /// <returns>The lookup status and value when the declared Boolean is available.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="System.IO.InvalidDataException">The host reports an available value without its Boolean value.</exception>
    public GubbTestInspectionLookup<bool> GetBoolean(string name) => Lookup<bool>(name, "boolean",
        static value => value.BooleanValue);

    private GubbTestInspectionLookup<T> Lookup<T>(string name, string kind, Func<GubbTestControlDetailValue, T?> select)
        where T : struct
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(Values);
        GubbTestControlDetailValue? value = Values.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, name, StringComparison.Ordinal));
        if (value is null) return new(GubbTestInspectionLookupStatus.Missing);
        if (value.Kind != kind) return new(GubbTestInspectionLookupStatus.WrongType);
        if (value.Status == GubbTestInspectionValueStatus.Unavailable)
            return new(GubbTestInspectionLookupStatus.Unavailable);
        return select(value) is { } result
            ? new(GubbTestInspectionLookupStatus.Available, result)
            : throw new InvalidDataException("The inspected scalar value is missing its typed value.");
    }
}

/// <summary>A named local rectangle declared by the control and its current visible intersection.</summary>
/// <param name="Name">The case-sensitive region key.</param>
/// <param name="LocalBounds">The complete rectangle in the control's local logical coordinates.</param>
/// <param name="ClippedBounds">The rectangle intersected with the current visible bounds and window viewport, or null when the control has no committed placement.</param>
public sealed record GubbTestControlDetailRegion(string Name, GubbTestBounds LocalBounds,
    GubbTestBounds? ClippedBounds);

/// <summary>A declared scalar value returned for one control.</summary>
public sealed record GubbTestControlDetailValue(string Name, string Kind,
    GubbTestInspectionValueStatus Status, int? IntegerValue = null, bool? BooleanValue = null);

/// <summary>Whether a scalar lookup found a value of the requested type.</summary>
public enum GubbTestInspectionLookupStatus
{
    /// <summary>The declared value is available.</summary>
    Available,
    /// <summary>The control did not declare this name.</summary>
    Missing,
    /// <summary>The control declared the name but could not supply its current value.</summary>
    Unavailable,
    /// <summary>The name is declared with another scalar type.</summary>
    WrongType
}

/// <summary>The current availability of a declared scalar value.</summary>
public enum GubbTestInspectionValueStatus
{
    /// <summary>The typed value is available.</summary>
    Available,
    /// <summary>The target does not currently supply this value.</summary>
    Unavailable
}

/// <summary>The result of a typed scalar lookup.</summary>
/// <typeparam name="T">The requested scalar type.</typeparam>
public readonly record struct GubbTestInspectionLookup<T>(GubbTestInspectionLookupStatus Status, T? Value = null)
    where T : struct;

internal sealed record GubbTestExactTarget(GubbTestSession Session, string? Id,
    TestingExactTargetReference Reference)
{
    internal static GubbTestExactTarget FromInspection(GubbTestInspectionElement element,
        GubbTestInspectionElement? marker, GubbTestTargetRelation? relation)
    {
        GubbTestInspectionOrigin origin = element.Origin;
        TestingExactTargetMarker? exactMarker = marker is null
            ? null
            : new TestingExactTargetMarker(marker.Identity, marker.Attachment, marker.Caption!, relation switch
            {
                GubbTestTargetRelation.SameRow => TestingProtocol.ExactTargetSameRowRelation,
                GubbTestTargetRelation.FollowingTextBoxBeforeNextLabel => TestingProtocol.ExactTargetFollowingTextBoxRelation,
                GubbTestTargetRelation.LabelTarget => TestingProtocol.ExactTargetLabelTargetRelation,
                _ => throw new InvalidOperationException("The target marker relation is missing.")
            });
        TestingExactTargetReference reference = new(origin.WindowId, origin.Scope,
            origin.RootIdentity, origin.RootAttachment, element.Identity, element.Attachment,
            element.ParentIdentity, element.NearestInstanceIdentity, exactMarker);
        return new GubbTestExactTarget(origin.Session, element.Id, reference);
    }

    internal static GubbTestExactTarget FromComboBox(GubbTestSession session, string? editorId,
        TestingExactTargetReference reference) => new(session, editorId, reference);
}

/// <summary>Committed geometry and live capture facts for an exact SplitContainer.</summary>
/// <param name="Orientation">The layout orientation of the two panes.</param>
/// <param name="Bounds">Committed bounds of the container.</param>
/// <param name="ClipBounds">Visible clipped bounds of the container.</param>
/// <param name="DividerBounds">Committed divider bounds.</param>
/// <param name="DividerClipBounds">Visible clipped divider bounds.</param>
/// <param name="FirstSize">Current first-pane size in logical units.</param>
/// <param name="SecondSize">Current second-pane size in logical units.</param>
/// <param name="PreferredFirstSize">Preferred first-pane size before constraint clamping.</param>
/// <param name="MinimumFirstSize">Minimum size for the first pane.</param>
/// <param name="MinimumSecondSize">Minimum size for the second pane.</param>
/// <param name="DividerThickness">Committed divider thickness.</param>
/// <param name="DividerIdentity">Identity of the current divider element.</param>
/// <param name="DividerAttachment">Attachment revision of the divider.</param>
/// <param name="FirstPaneIdentity">Identity of the first pane.</param>
/// <param name="FirstPaneAttachment">Attachment revision of the first pane.</param>
/// <param name="SecondPaneIdentity">Identity of the second pane.</param>
/// <param name="SecondPaneAttachment">Attachment revision of the second pane.</param>
/// <param name="CaptureActive">Whether the divider currently owns pointer capture.</param>
/// <param name="CaptureOperationIdentity">Identity of the active capture operation, when present.</param>
/// <param name="CapturePointerX">Current logical pointer X for the capture, when present.</param>
/// <param name="CapturePointerY">Current logical pointer Y for the capture, when present.</param>
public sealed record GubbTestSplitContainerState(string Orientation, GubbTestBounds Bounds,
    GubbTestBounds ClipBounds, GubbTestBounds DividerBounds, GubbTestBounds DividerClipBounds,
    double FirstSize, double SecondSize, double PreferredFirstSize, double MinimumFirstSize,
    double MinimumSecondSize, double DividerThickness, long DividerIdentity, long DividerAttachment,
    long FirstPaneIdentity, long FirstPaneAttachment, long SecondPaneIdentity, long SecondPaneAttachment,
    bool CaptureActive, long? CaptureOperationIdentity, double? CapturePointerX, double? CapturePointerY);

/// <summary>Typed values for the explicitly supported controls; fields are populated only for the matching Kind.</summary>
/// <param name="IsChecked">Toggle, checkbox or radio selection state.</param>
/// <param name="Value">Integer control value, such as Slider or ProgressBar position.</param>
/// <param name="Minimum">Integer minimum where the control has one.</param>
/// <param name="Maximum">Integer maximum where the control has one.</param>
/// <param name="DecimalValue">Current decimal value for NumericUpDown.</param>
/// <param name="DecimalMinimum">NumericUpDown minimum.</param>
/// <param name="DecimalMaximum">NumericUpDown maximum.</param>
/// <param name="Increment">NumericUpDown step size.</param>
public sealed record GubbTestControlValue(bool? IsChecked = null, int? Value = null, int? Minimum = null,
    int? Maximum = null, decimal? DecimalValue = null, decimal? DecimalMinimum = null,
    decimal? DecimalMaximum = null, decimal? Increment = null)
{
    /// <summary>Whether a CheckBox is in its indeterminate state; absent for other controls.</summary>
    public bool? IsIndeterminate { get; init; }
    /// <summary>Lower selected value for a RangeSlider.</summary>
    public int? LowerValue { get; init; }
    /// <summary>Upper selected value for a RangeSlider.</summary>
    public int? UpperValue { get; init; }
    /// <summary>Whether the generated value editor owns keyboard focus.</summary>
    public bool? EditorFocused { get; init; }
    /// <summary>Selected item index for a list-like control.</summary>
    public int? SelectedIndex { get; init; }
    /// <summary>Number of current items for a list-like control.</summary>
    public int? ItemCount { get; init; }
    /// <summary>Selected item text when it is included in the bounded response.</summary>
    public string? SelectedItem { get; init; }
    /// <summary>Selected item length in UTF-16 code units when reported.</summary>
    public int? SelectedItemLength { get; init; }
    /// <summary>Whether selected item text was omitted from the response.</summary>
    public bool? SelectedItemOmitted { get; init; }
    /// <summary>Revision of the content from which item facts were read.</summary>
    public long? ContentRevision { get; init; }
}

/// <summary>Optional exact facts for a read-only control-state wait.</summary>
/// <param name="Present">Expected presence. False waits for verified absence and cannot be combined with other facts or <paramref name="WaitForAppearance"/>.</param>
/// <param name="Kind">Expected control kind.</param>
/// <param name="Enabled">Expected enabled state.</param>
/// <param name="Visible">Expected visibility.</param>
/// <param name="Focused">Expected keyboard focus state.</param>
/// <param name="PointerCandidateEligible">Expected host pointer-candidate admission.</param>
/// <param name="WaitForAppearance">Allows a missing ID to be retried until it appears or the action deadline expires.</param>
/// <remarks>An expectation with no facts is invalid unless <see cref="WaitForAppearance"/> is true. Not-ready replies are retried until state is available or the action deadline expires. A missing ID is retried only when <see cref="WaitForAppearance"/> is true; otherwise it completes when <see cref="Present"/> is false and fails for every other expectation.</remarks>
public sealed record GubbTestControlStateExpectation(bool? Present = null, string? Kind = null,
    bool? Enabled = null, bool? Visible = null, bool? Focused = null,
    bool? PointerCandidateEligible = null, bool WaitForAppearance = false);

/// <summary>A rectangle in logical units with non-negative extents.</summary>
/// <param name="Left">Left coordinate.</param>
/// <param name="Top">Top coordinate.</param>
/// <param name="Width">Rectangle width.</param>
/// <param name="Height">Rectangle height.</param>
public sealed record GubbTestBounds(double Left, double Top, double Width, double Height);

/// <summary>Zero-based DataGrid row and column address for an optional state read.</summary>
/// <param name="Row">Zero-based row index.</param>
/// <param name="Column">Zero-based column index.</param>
public sealed record GubbTestDataGridCellAddress(int Row, int Column);

/// <summary>Opaque cell locator tied to a session, window, row generation and exact cell identity.</summary>
/// <param name="GridId">The grid runtime ID.</param>
/// <param name="SessionIdentity">Identity of the session that created the locator.</param>
/// <param name="WindowId">Identity of the observed window.</param>
/// <param name="GridIdentity">Identity of the DataGrid element.</param>
/// <param name="GridAttachment">Grid attachment revision.</param>
/// <param name="RowGeneration">Generation of the current row collection.</param>
/// <param name="RowIdentity">Identity of the row.</param>
/// <param name="Row">Zero-based row index.</param>
/// <param name="Column">Zero-based column index.</param>
/// <param name="Header">Exact column header used to resolve the cell.</param>
public sealed record GubbTestDataGridCellLocator(string GridId, string SessionIdentity, string WindowId,
    long GridIdentity, long GridAttachment, long RowGeneration, long RowIdentity, int Row, int Column, string Header);

/// <summary>DataGrid scroll axis used by a bounded wheel action.</summary>
public enum GubbTestDataGridWheelAxis
{
    /// <summary>Vertical scrolling.</summary>
    Vertical,
    /// <summary>Horizontal scrolling.</summary>
    Horizontal
}

/// <summary>Committed DataGrid geometry and the point admitted for a cell action.</summary>
/// <param name="Left">Left coordinate in logical window-content units.</param>
/// <param name="Top">Top coordinate.</param>
/// <param name="Width">Unclipped width.</param>
/// <param name="Height">Unclipped height.</param>
/// <param name="ClipLeft">Visible clipped left coordinate.</param>
/// <param name="ClipTop">Visible clipped top coordinate.</param>
/// <param name="ClipWidth">Visible clipped width.</param>
/// <param name="ClipHeight">Visible clipped height.</param>
/// <param name="HitX">Admitted logical X coordinate, when available.</param>
/// <param name="HitY">Admitted logical Y coordinate, when available.</param>
/// <param name="ContentRevision">Grid content revision used by the observation.</param>
/// <param name="LayoutRevision">Grid layout revision used by the observation.</param>
/// <param name="ElementAttachment">Attachment revision of the addressed element.</param>
public sealed record GubbTestDataGridGeometry(double Left, double Top, double Width, double Height,
    double ClipLeft, double ClipTop, double ClipWidth, double ClipHeight, double? HitX, double? HitY,
    long ContentRevision, long LayoutRevision, long ElementAttachment);

/// <summary>One DataGrid column header in a bounded state snapshot.</summary>
/// <param name="Index">Zero-based column index.</param>
/// <param name="Header">Exact visible header text.</param>
/// <param name="Enabled">Whether the header is enabled.</param>
/// <param name="Visible">Whether the header is visible.</param>
/// <param name="Geometry">Committed header geometry, when available.</param>
public sealed record GubbTestDataGridHeader(int Index, string Header, bool Enabled, bool Visible,
    GubbTestDataGridGeometry? Geometry);

/// <summary>One requested DataGrid cell in a bounded state snapshot.</summary>
/// <param name="Row">Zero-based row index.</param>
/// <param name="Column">Zero-based column index.</param>
/// <param name="RowIdentity">Identity of the row at observation time.</param>
/// <param name="Header">Exact column header.</param>
/// <param name="CommittedText">Committed cell text; a draft is reported separately.</param>
/// <param name="ReadOnly">Whether the cell is read-only.</param>
/// <param name="RowEnabled">Whether its row is enabled.</param>
/// <param name="ColumnEnabled">Whether its column is enabled.</param>
/// <param name="Enabled">Whether the cell can take ordinary input.</param>
/// <param name="Visible">Whether the cell is visible.</param>
/// <param name="Focused">Whether the cell currently owns focus.</param>
/// <param name="Geometry">Committed geometry when present.</param>
public sealed record GubbTestDataGridCell(int Row, int Column, long RowIdentity, string Header,
    string CommittedText, bool ReadOnly, bool RowEnabled, bool ColumnEnabled, bool Enabled, bool Visible,
    bool Focused, GubbTestDataGridGeometry? Geometry);

/// <summary>Bounded DataGrid state from one committed host observation.</summary>
/// <param name="SessionIdentity">Identity of the testing session that read this snapshot.</param>
/// <param name="WindowId">Identity of the observed window.</param>
/// <param name="GridIdentity">Identity of the DataGrid element.</param>
/// <param name="GridAttachment">Grid attachment revision.</param>
/// <param name="RowGeneration">Generation of the current row collection.</param>
/// <param name="RowCount">Current number of rows.</param>
/// <param name="Enabled">Whether the grid accepts ordinary input.</param>
/// <param name="Visible">Whether the grid is visible.</param>
/// <param name="GridFocused">Whether the grid owns focus.</param>
/// <param name="SelectedEditorFocused">Whether the selected cell editor owns focus.</param>
/// <param name="SelectedCell">Current selected cell locator, when present.</param>
/// <param name="DraftCell">Cell with a pending edit, when present.</param>
/// <param name="DraftText">Draft text when included in the bounded observation.</param>
/// <param name="DraftEditorFocused">Whether the pending draft editor owns focus.</param>
/// <param name="DraftParked">Whether a draft remains pending while its editor is inactive.</param>
/// <param name="ViewportLeft">Viewport left in logical content coordinates.</param>
/// <param name="ViewportTop">Viewport top in logical content coordinates.</param>
/// <param name="ViewportWidth">Viewport width in logical units.</param>
/// <param name="ViewportHeight">Viewport height in logical units.</param>
/// <param name="ViewportClipLeft">Visible clipped viewport left.</param>
/// <param name="ViewportClipTop">Visible clipped viewport top.</param>
/// <param name="ViewportClipWidth">Visible clipped viewport width.</param>
/// <param name="ViewportClipHeight">Visible clipped viewport height.</param>
/// <param name="HorizontalOffset">Current horizontal scroll offset.</param>
/// <param name="VerticalOffset">Current vertical scroll offset.</param>
/// <param name="Headers">Current headers in source order.</param>
/// <param name="Cells">Cells requested by the caller or included by the default bounded snapshot.</param>
public sealed record GubbTestDataGridState(string SessionIdentity, string WindowId,
    long GridIdentity, long GridAttachment, long RowGeneration,
    int RowCount, bool Enabled, bool Visible, bool GridFocused, bool SelectedEditorFocused,
    GubbTestDataGridCellLocator? SelectedCell, GubbTestDataGridCellLocator? DraftCell, string? DraftText,
    bool DraftEditorFocused, bool DraftParked, double ViewportLeft, double ViewportTop,
    double ViewportWidth, double ViewportHeight, double ViewportClipLeft, double ViewportClipTop,
    double ViewportClipWidth, double ViewportClipHeight, double HorizontalOffset, double VerticalOffset,
    IReadOnlyList<GubbTestDataGridHeader> Headers, IReadOnlyList<GubbTestDataGridCell> Cells);

/// <summary>Rows and open-submenu state observed for a registered menu popup.</summary>
/// <param name="HeaderId">Runtime ID of the registered header, or null for a context menu.</param>
/// <param name="HasOpenSubmenu">Whether a submenu is open.</param>
/// <param name="Rows">Visible rows in the current popup hierarchy.</param>
public sealed record GubbTestMenuSnapshot(string? HeaderId, bool HasOpenSubmenu, IReadOnlyList<GubbTestMenuRow> Rows)
{
    internal TestingMenuSnapshot? ObservedMenu { get; init; }
}

/// <summary>One visible menu row in a snapshot.</summary>
/// <param name="Index">Zero-based position within its popup level.</param>
/// <param name="Level">Zero for the root popup; larger values indicate nested submenus.</param>
/// <param name="Label">Exact visible row caption.</param>
/// <param name="Kind">Row kind reported by the menu provider.</param>
/// <param name="Enabled">Whether the row is enabled.</param>
/// <param name="Checked">Whether the row is checked.</param>
/// <param name="Selected">Whether the row is selected.</param>
public sealed record GubbTestMenuRow(int Index, int Level, string Label, string Kind, bool Enabled,
    bool Checked, bool Selected)
{
    internal TestingMenuActionTarget? ActionTarget { get; init; }
}

/// <summary>Observed result of one menu-row request.</summary>
public enum GubbTestMenuActionOutcome
{
    /// <summary>The requested row opened its submenu.</summary>
    SubmenuOpened,
    /// <summary>The popup retired after the action.</summary>
    PopupRetired,
    /// <summary>A successor popup replaced the original.</summary>
    PopupReplaced,
    /// <summary>The host does not support this menu action.</summary>
    Unsupported
}

/// <summary>Menu outcome and native input counts for one row request.</summary>
/// <param name="Outcome">Popup transition observed after the request.</param>
/// <param name="AttemptedInputEvents">Native events attempted.</param>
/// <param name="InsertedInputEvents">Native events successfully inserted.</param>
public sealed record GubbTestMenuActionResult(GubbTestMenuActionOutcome Outcome, int AttemptedInputEvents,
    int InsertedInputEvents);

/// <summary>Run outcome, child process, action steps and cleanup evidence.</summary>
/// <param name="Outcome">Passed, failed or cancelled run outcome.</param>
/// <param name="Phase">Phase reached when the run completed or failed.</param>
/// <param name="Error">Sanitised failure message, or null after success.</param>
/// <param name="Executable">Resolved executable path.</param>
/// <param name="WorkingDirectory">Resolved child working directory.</param>
/// <param name="ChildProcessId">Child process ID when a process was started.</param>
/// <param name="ChildExitCode">Child exit code when it exited.</param>
/// <param name="Window">Authenticated main-window facts when observed.</param>
/// <param name="Steps">Action steps in execution order, including attempted and inserted input counts.</param>
/// <param name="CloseRequested">Whether ordinary close was requested.</param>
/// <param name="ForcedTermination">Whether cleanup had to terminate the child.</param>
/// <param name="CleanupErrors">Cleanup failures observed while retiring owned resources.</param>
/// <param name="StandardOutput">Captured and sanitised child standard output.</param>
/// <param name="StandardError">Captured and sanitised child standard error.</param>
/// <remarks>Exceptions from a run carry this receipt through <see cref="GubbTest.GetReceipt(Exception)"/>. Counts distinguish attempted input from successfully inserted input.</remarks>
public sealed record GubbTestReceipt(string Outcome, string Phase, string? Error, string Executable, string WorkingDirectory,
    uint? ChildProcessId, int? ChildExitCode, GubbTestWindowInfo? Window, IReadOnlyList<GubbTestStep> Steps, bool CloseRequested,
    bool ForcedTermination, IReadOnlyList<string> CleanupErrors, string StandardOutput, string StandardError)
{
    /// <summary>Whether the application requested its own close during the script.</summary>
    public bool UserCloseRequested { get; init; }

    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal GubbTestX11WindowInfo? X11Window { get; init; }

}

/// <summary>Authenticated identity and initial projected client facts for the main window.</summary>
/// <param name="Id">Window identity used by the testing protocol.</param>
/// <param name="Handle">The Win32 HWND, or zero for an X11 or Wayland window.</param>
/// <param name="Host">Host name reported by the application.</param>
/// <param name="Renderer">Renderer reported by the application.</param>
/// <param name="Frame">Frame mode reported by the application.</param>
/// <param name="Title">Observed window title.</param>
/// <param name="Scale">Logical-to-pixel scale factor.</param>
/// <param name="ContentX">Logical X offset of the content viewport within the host surface.</param>
/// <param name="ContentY">Logical Y offset of the content viewport within the host surface.</param>
/// <param name="ContentWidth">Logical width of the content viewport.</param>
/// <param name="ContentHeight">Logical height of the content viewport.</param>
/// <param name="PixelWidth">Physical-pixel width of the full client surface.</param>
/// <param name="PixelHeight">Physical-pixel height of the full client surface.</param>
/// <param name="KeyboardLayout">Keyboard layout reported by Windows, or <c>unavailable</c> on Linux.</param>
/// <remarks>For Wayland, <paramref name="Handle"/> is zero and the content offsets locate the viewport inside the surface.</remarks>
public sealed record GubbTestWindowInfo(string Id, long Handle, string Host, string Renderer, string Frame, string Title,
    double Scale, double ContentX, double ContentY, double ContentWidth, double ContentHeight, int PixelWidth, int PixelHeight,
    string KeyboardLayout);

/// <summary>Current committed client geometry paired with the exact native window identity.</summary>
/// <param name="Id">Window identity reported by the authenticated host.</param>
/// <param name="Handle">The exact Win32 HWND, or zero for an X11 or Wayland window, verified with <paramref name="ProcessId"/>.</param>
/// <param name="ProcessId">Process that owns the window.</param>
/// <param name="Host">Current host name.</param>
/// <param name="Renderer">Current renderer name.</param>
/// <param name="Frame">Current frame mode.</param>
/// <param name="Scale">Logical-to-pixel scale factor.</param>
/// <param name="ContentWidth">Committed logical width of the client viewport.</param>
/// <param name="ContentHeight">Committed logical height of the client viewport.</param>
/// <param name="PixelWidth">Physical-pixel width of the full client surface.</param>
/// <param name="PixelHeight">Physical-pixel height of the full client surface.</param>
/// <param name="Revision">Revision used to detect stale geometry.</param>
public sealed record GubbTestWindowGeometry(string Id, long Handle, uint ProcessId, string Host, string Renderer,
    string Frame, double Scale, double ContentWidth, double ContentHeight, int PixelWidth, int PixelHeight, long Revision)
{
    /// <summary>Gets the effective theme reported by the authenticated window, when the host provides it.</summary>
    public string? ThemeAppearance { get; init; }
}

internal sealed record GubbTestScreenshot(int Width, int Height, byte[] Pixels,
    bool PremultipliedAlpha = false, bool RoundedFrameCorners = false,
    int ClientLeft = 0, int ClientTop = 0);

internal enum GubbTestCaptionButton { Minimise = 1, Maximise = 2, Close = 3 }

internal enum GubbTestOutlineResizeOutcome { Commit = 1, Cancel = 2 }

// Caption receipt input counts cover the caption operation after preparation; any activation click is counted in enclosing GubbTestStep totals.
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
internal sealed record GubbTestWaylandCaptionThemeSwitchProofReceipt(string WindowId, uint SurfaceId,
    double PressSurfaceX, double PressSurfaceY, int ButtonBeforeSwitch, int ButtonAfterSwitch,
    long XpLayoutRevision, long Windows7LayoutRevision, bool MaximisedAfterRelease,
    bool PressRetired, int AttemptedInputEvents, int InsertedInputEvents);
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

/// <summary>One action's phase, observations, target geometry and native input counts.</summary>
/// <param name="Action">Action name recorded by the driver.</param>
/// <param name="Locator">Sanitised runtime ID or other action locator.</param>
public sealed record GubbTestStep(string Action, string? Locator)
{
    /// <summary>Current phase, such as target resolution or input release.</summary>
    public string Phase { get; init; } = "starting";
    /// <summary>Final action status when known.</summary>
    public string? Status { get; init; }
    /// <summary>Sanitised action failure detail when one occurred.</summary>
    public string? Error { get; init; }
    /// <summary>The named hit region requested by this action, when applicable.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedRegionKey { get; init; }
    /// <summary>Exact text expected by an assertion, when applicable.</summary>
    public string? ExpectedText { get; init; }
    /// <summary>Last text or host detail observed by the action.</summary>
    public string? ObservedText { get; init; }
    /// <summary>Host-reported kind of the resolved element.</summary>
    public string? ElementKind { get; init; }
    /// <summary>Scope in which the element was resolved, such as the main window or a dialog.</summary>
    public string? ElementScope { get; init; }
    /// <summary>Enabled state observed before action admission.</summary>
    public bool? ElementEnabled { get; init; }
    /// <summary>Visibility observed before action admission.</summary>
    public bool? ElementVisible { get; init; }
    /// <summary>Focus state observed before action admission.</summary>
    public bool? ElementFocused { get; init; }
    /// <summary>Whether the host admitted this element as a pointer candidate.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ElementPointerCandidateEligible { get; init; }
    /// <summary>Identity of the element observed for this action.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ElementIdentity { get; init; }
    /// <summary>Attachment revision of the element at observation time.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ElementAttachment { get; init; }
    /// <summary>Content or geometry revision returned with the observation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ElementRevision { get; init; }
    /// <summary>Window identity associated with the element observation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ElementWindowId { get; init; }
    /// <summary>Unclipped target left in logical window-content coordinates.</summary>
    public double? TargetLeft { get; init; }
    /// <summary>Unclipped target top in logical window-content coordinates.</summary>
    public double? TargetTop { get; init; }
    /// <summary>Unclipped target width in logical units.</summary>
    public double? TargetWidth { get; init; }
    /// <summary>Unclipped target height in logical units.</summary>
    public double? TargetHeight { get; init; }
    /// <summary>Visible clip left in logical window-content coordinates.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipLeft { get; init; }
    /// <summary>Visible clip top in logical window-content coordinates.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipTop { get; init; }
    /// <summary>Visible clip width in logical units.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipWidth { get; init; }
    /// <summary>Visible clip height in logical units.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetClipHeight { get; init; }
    /// <summary>Logical pointer point admitted by the host.</summary>
    public double? LogicalHitX { get; init; }
    /// <summary>Logical pointer point admitted by the host.</summary>
    public double? LogicalHitY { get; init; }
    /// <summary>Physical screen-pixel X used for native input.</summary>
    public int? ScreenHitX { get; init; }
    /// <summary>Physical screen-pixel Y used for native input.</summary>
    public int? ScreenHitY { get; init; }
    /// <summary>Number of native events attempted for this action.</summary>
    public int AttemptedInputEvents { get; init; }
    /// <summary>Number of native events inserted successfully.</summary>
    public int InsertedInputEvents { get; init; }
    /// <summary>Wheel axis requested by this action, when applicable.</summary>
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? WheelAxis { get; init; }
    /// <summary>Signed wheel detents requested by this action, when applicable.</summary>
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal int? WheelDetents { get; init; }
    /// <summary>Window handle the action expected to remain current.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ExpectedWindowHandle { get; init; }
    /// <summary>Process ID expected to own the target window.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? ExpectedProcessId { get; init; }
    /// <summary>Wayland events collected for an input observation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GubbTestWaylandInput? WaylandInput { get; init; }
    /// <summary>X11 events collected for an input observation.</summary>
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal GubbTestX11Input? X11Input { get; init; }
}
