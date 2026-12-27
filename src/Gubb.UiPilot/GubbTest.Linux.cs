using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Gubb.UiPilot.Protocol;
using Microsoft.Win32.SafeHandles;

namespace Gubb.UiPilot;

public static partial class GubbTest
{
    private static async Task<GubbTestReceipt> RunLinuxAsync(string executable, Func<GubbTestApp, CancellationToken, Task> script,
        GubbTestOptions options, CancellationToken cancellationToken)
    {
        string path = Path.GetFullPath(executable);
        string directory = options.WorkingDirectory is { } workingDirectory
            ? Path.GetFullPath(workingDirectory) : Path.GetDirectoryName(path)!;
        string[] arguments = options.Arguments.ToArray();
        if (arguments.Any(argument => argument is null || argument.Contains('\0')))
            throw new ArgumentException("Linux child arguments cannot be null or contain a NUL character.", nameof(options));

        string sessionId = Guid.NewGuid().ToString("N");
        string marker = Guid.NewGuid().ToString("N");
        string pipeName = $"gubb-test-{sessionId}";
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string Clean(string text) => text.Replace(secret, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(pipeName, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(sessionId, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(marker, "[redacted]", StringComparison.OrdinalIgnoreCase);

        var stdout = new OutputCapture(secret, pipeName, sessionId);
        var stderr = new OutputCapture(secret, pipeName, sessionId);
        using var runLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var readyTimeout = new CancellationTokenSource(options.ReadyTimeout);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(runLifetime.Token, readyTimeout.Token);
        using var drainLifetime = new CancellationTokenSource();
        FileStream? desktopLease = null;
        Process? child = null;
        SafeFileHandle? childHandle = null;
        NamedPipeServerStream? pipe = null;
        LinuxUInputDevice? input = null;
        GubbTestSession? session = null;
        Task? exit = null;
        Task? scriptTask = null;
        Task? drains = null;
        int? processId = null;
        bool childStarted = false;
        bool closeRequested = false;
        bool forcedTermination = false;
        int? exitCode = null;
        Exception? failure = null;
        string phase = "launch preparation";

        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Gubb application executable was not found.", path);
            if (GetEffectiveUserId() == 0)
                throw new InvalidOperationException("Local Linux UiPilot must run as the logged-in desktop user.");
            string? sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            bool x11Session = string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase);
            bool waylandSession = string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase);
            if (!x11Session && !waylandSession)
                throw new InvalidOperationException("Local Linux UiPilot requires an ordinary logged-in X11 or Wayland desktop session.");
            if ((x11Session && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))) ||
                (waylandSession && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")))
                throw new InvalidOperationException("Local Linux UiPilot requires the active X11 or Wayland display and XDG runtime directory.");
            LinuxRelayNative.ProbeProcessHandle();
            phase = "Linux desktop lease";
            desktopLease = await AcquireLinuxDesktopLeaseAsync(ready.Token).ConfigureAwait(false);
            phase = "Linux uinput device";
            input = LinuxUInputDevice.Create();
            phase = "child launch";
            ready.Token.ThrowIfCancellationRequested();
            pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
            var start = new ProcessStartInfo(path)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            start.Environment[TestingProtocol.PipeEnvironment] = pipeName;
            start.Environment[TestingProtocol.SessionEnvironment] = sessionId;
            start.Environment[TestingProtocol.SecretEnvironment] = secret;
            start.Environment[TestingProtocol.WindowMarkerEnvironment] = marker;
            child = new Process { StartInfo = start };
            if (!child.Start()) throw new InvalidOperationException("Linux did not start a new child process.");
            childStarted = true;
            processId = child.Id;
            childHandle = LinuxRelayNative.RetainChild(child);
            if (childHandle is null) throw new InvalidOperationException("The Linux child exited during launch.");
            exit = child.WaitForExitAsync();
            drains = Task.WhenAll(stdout.DrainAsync(child.StandardOutput, drainLifetime.Token),
                stderr.DrainAsync(child.StandardError, drainLifetime.Token));
            child.StandardInput.Close();

            phase = "Linux observation authentication";
            Task authenticate = AuthenticateLinuxAsync(pipe, processId.Value, sessionId, secret, ready.Token);
            await UntilExitAsync(authenticate, exit, child, phase, ready.Token).ConfigureAwait(false);

            phase = x11Session ? "focused Linux X11 window readiness" : "focused Linux Wayland window readiness";
            session = x11Session
                ? new X11GubbTestSession(pipe, checked((uint)processId.Value), marker, options.ActionTimeout,
                    runLifetime.Token, Clean, input)
                : new LinuxGubbTestSession(pipe, checked((uint)processId.Value), marker, options.ActionTimeout,
                    runLifetime.Token, Clean, input);
            await UntilExitAsync(session.WaitForReadyAsync(ready.Token), exit, child, phase, ready.Token).ConfigureAwait(false);
            phase = "script";
            cancellationToken.ThrowIfCancellationRequested();
            var app = new GubbTestApp(new GubbTestWindow(session));
            scriptTask = Task.Run(() => script(app, runLifetime.Token), CancellationToken.None);
            await UntilExitAsync(scriptTask, exit, child, phase, runLifetime.Token,
                () => session.UserCloseAttempted, () => session.UserCloseRequested, options.CloseTimeout).ConfigureAwait(false);
            session.VerifyScriptComplete();
        }
        catch (OperationCanceledException error) when (phase != "script" && readyTimeout.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested)
        {
            failure = new TimeoutException($"Readiness deadline elapsed during {phase}.", error);
        }
        catch (Exception error) { failure = error; }

        var cleanupErrors = new List<string>();
        Task? lastAction = session?.Stop(preserveCurrentDialogBinding: true);
        bool actionsQuiesced = true;
        try { await runLifetime.CancelAsync().WaitAsync(CleanupTimeout).ConfigureAwait(false); }
        catch (Exception error) { cleanupErrors.Add($"Run cancellation failed. {Clean(error.Message)}"); }
        if (scriptTask is not null) ObserveFault(scriptTask);
        if (lastAction is not null)
        {
            try { await lastAction.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception) when (lastAction.IsCompleted) { }
            catch (TimeoutException)
            {
                actionsQuiesced = false;
                cleanupErrors.Add("An in-flight Linux action did not stop before the cleanup deadline.");
            }
        }
        bool inputsReleased = true;
        try { input?.ReleaseHeldInputs(); }
        catch (Exception error)
        {
            inputsReleased = false;
            cleanupErrors.Add($"Linux uinput could not release held input before close. {Clean(error.Message)}");
        }

        if (session is not null && child is { HasExited: false } && !session.UserCloseRequested &&
            !cancellationToken.IsCancellationRequested && actionsQuiesced && session.PipeSynchronized && inputsReleased)
        {
            try
            {
                using var close = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                close.CancelAfter(options.CloseTimeout);
                await session.RequestCleanupCloseAsync(close.Token).ConfigureAwait(false);
                closeRequested = true;
            }
            catch (Exception error) { cleanupErrors.Add($"Normal Linux compositor close failed. {Clean(error.Message)}"); }
        }
        else closeRequested = session?.UserCloseRequested == true;
        try { pipe?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Linux observation pipe teardown failed. {Clean(error.Message)}"); }

        if (child is not null && childStarted)
        {
            try
            {
                if (!child.HasExited)
                {
                    try { await (exit ??= child.WaitForExitAsync()).WaitAsync(options.CloseTimeout).ConfigureAwait(false); }
                    catch (TimeoutException)
                    {
                        if (childHandle is null) throw new InvalidOperationException("No retained pidfd was available for exact-child teardown.");
                        if (LinuxRelayNative.Signal(childHandle, 15)) forcedTermination = true;
                        try { await (exit ??= child.WaitForExitAsync()).WaitAsync(CleanupTimeout).ConfigureAwait(false); }
                        catch (TimeoutException)
                        {
                            if (LinuxRelayNative.Signal(childHandle, 9)) forcedTermination = true;
                            await (exit ??= child.WaitForExitAsync()).WaitAsync(CleanupTimeout).ConfigureAwait(false);
                        }
                    }
                }
                if (child.HasExited) exitCode = child.ExitCode;
                if (exitCode != 0 && failure is null)
                    cleanupErrors.Add($"The Linux child exited with code {exitCode?.ToString() ?? "unknown"} after close.");
                if (!closeRequested && failure is null)
                    cleanupErrors.Add("The Linux run did not request normal compositor close.");
            }
            catch (Exception error) { cleanupErrors.Add($"Linux child teardown failed. {Clean(error.Message)}"); }
        }
        if (forcedTermination) cleanupErrors.Add("The Linux child required forced termination.");
        if (drains is not null)
        {
            try { await drains.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception error)
            {
                drainLifetime.Cancel();
                ObserveFault(drains);
                cleanupErrors.Add($"Linux child output capture did not finish. {Clean(error.Message)}");
            }
        }
        try { input?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Linux uinput device cleanup failed. {Clean(error.Message)}"); }
        childHandle?.Dispose();
        try { child?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Linux child handle teardown failed. {Clean(error.Message)}"); }
        try { desktopLease?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Linux desktop lease teardown failed. {Clean(error.Message)}"); }

        if (failure is null && cleanupErrors.Count != 0)
        {
            phase = "teardown";
            failure = new InvalidOperationException(string.Join(" ", cleanupErrors));
        }
        string outcome = failure switch { null => "passed", OperationCanceledException => "cancelled", _ => "failed" };
        var receipt = new GubbTestReceipt(outcome, failure is null ? "complete" : phase,
            failure is null ? null : Clean(failure.Message), path, directory, processId is int pid ? checked((uint)pid) : null,
            exitCode, session?.WindowInfo, session?.Steps() ?? [], closeRequested, forcedTermination,
            cleanupErrors.AsReadOnly(), stdout.Snapshot(Clean), stderr.Snapshot(Clean))
        {
            UserCloseRequested = session?.UserCloseRequested == true,
            X11Window = session?.X11WindowInfo
        };
        if (failure is not null)
        {
            failure.Data[ReceiptKey] = receipt;
            ExceptionDispatchInfo.Throw(failure);
        }
        return receipt;
    }

    private static Task<FileStream> AcquireLinuxDesktopLeaseAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ??
            throw new InvalidOperationException("XDG_RUNTIME_DIR is unavailable; UiPilot requires an ordinary logged-in X11 or Wayland desktop session.");
        string path = Path.Combine(runtime, "gubb-uipilot.lock");
        try { return Task.FromResult(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
        catch (IOException error) { throw new InvalidOperationException("Another local Linux UiPilot run owns the desktop input lease.", error); }
    }

    private static async Task AuthenticateLinuxAsync(NamedPipeServerStream pipe, int childId, string sessionId, string secret,
        CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        LinuxRelayNative.VerifyPipePeer(pipe.SafePipeHandle, childId);
        TestingHello hello = await TestingProtocol.ReadAsync<TestingHello>(pipe, token).ConfigureAwait(false);
        if (hello.Version != TestingProtocol.Version || hello.Session != sessionId || hello.Secret is null ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hello.Secret), Encoding.UTF8.GetBytes(secret)))
            throw new UnauthorizedAccessException("The Linux child observation credentials did not match this run.");
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
