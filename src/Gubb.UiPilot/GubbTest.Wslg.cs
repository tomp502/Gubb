using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

public static partial class GubbTest
{
    /// <summary>Runs an opted-in Linux application through the WSLg relay and returns its session receipt.</summary>
    /// <param name="target">The Linux distribution, application path and relay executable.</param>
    /// <param name="script">Actions to run after the relay authenticates and projects the application's window.</param>
    /// <param name="options">Child arguments, working directory and readiness, action and close deadlines.</param>
    /// <param name="cancellationToken">Cancels readiness or the active script; relay and child cleanup still run.</param>
    /// <returns>A receipt containing relay, projected-window, Wayland and child-exit facts.</returns>
    /// <remarks>This path requires Windows with WSLg and the named distribution. Pointer movement and key input are supported only where the relay can identify a current Wayland target; a projected Win32 HWND is not proof of Wayland input delivery. Failed actions do not roll back earlier input.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="script"/> is <see langword="null"/>.</exception>
    /// <exception cref="PlatformNotSupportedException">The caller is not running on Windows.</exception>
    public static async Task<GubbTestReceipt> RunAsync(GubbTestWslgTarget target, Func<GubbTestApp, CancellationToken, Task> script,
        GubbTestOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Distribution);
        if (target.Distribution[0] == '-' || target.Distribution.Contains('\0'))
            throw new ArgumentException("A named WSL distribution is required.", nameof(target));
        string executable = RequireLinuxPath(target.ApplicationPath, nameof(target.ApplicationPath));
        string relayPath = RequireLinuxPath(target.RelayPath, nameof(target.RelayPath));
        options ??= new GubbTestOptions();
        string directory = options.WorkingDirectory is { } cwd ? RequireLinuxPath(cwd, nameof(options.WorkingDirectory)) :
            executable[..Math.Max(1, executable.LastIndexOf('/'))];
        string[] arguments = options.Arguments.ToArray();
        if (arguments.Any(argument => argument is null || argument.Contains('\0')))
            throw new ArgumentException("Linux child arguments cannot be null or contain a NUL character.", nameof(options));

        string sessionId = Guid.NewGuid().ToString("N");
        string marker = Guid.NewGuid().ToString("N");
        string pipeName = TestingRelayProtocol.PipePrefix + sessionId;
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string Clean(string text) => text.Replace(secret, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(pipeName, "[redacted]", StringComparison.OrdinalIgnoreCase)
            .Replace(sessionId, "[redacted]", StringComparison.OrdinalIgnoreCase);
        var launch = new TestingRelayLaunch(TestingRelayProtocol.Version, executable, directory, arguments, pipeName, sessionId, secret, marker,
            WslgMilliseconds(options.ReadyTimeout, nameof(options.ReadyTimeout)), WslgMilliseconds(options.ActionTimeout, nameof(options.ActionTimeout)),
            WslgMilliseconds(options.CloseTimeout, nameof(options.CloseTimeout)));

        using var runLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var readyTimeout = new CancellationTokenSource(options.ReadyTimeout);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(runLifetime.Token, readyTimeout.Token);
        using var transportLifetime = new CancellationTokenSource();
        using var heartbeatLifetime = new CancellationTokenSource();
        var relayStderr = new OutputCapture(secret, pipeName, sessionId);
        FileStream? desktopLease = null;
        Process? transport = null;
        WslgTestRelay? relay = null;
        WslgGubbTestSession? session = null;
        Task? pump = null;
        Task? drain = null;
        Task? heartbeat = null;
        bool transportStarted = false;
        int? transportId = null;
        int? transportExitCode = null;
        Exception? failure = null;
        string phase = "launch preparation";

        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The WSLg test target requires Windows.");
            phase = "desktop lease";
            desktopLease = await Win32TestDesktop.AcquireAsync(ready.Token).ConfigureAwait(false);
            phase = "WSL relay launch";
            ready.Token.ThrowIfCancellationRequested();
            transport = new Process { StartInfo = WslgStartInfo(target) };
            transportStarted = transport.Start();
            if (!transportStarted) throw new InvalidOperationException("Windows did not start the WSL relay transport.");
            transportId = transport.Id;
            drain = relayStderr.DrainAsync(transport.StandardError, transportLifetime.Token);
            relay = new WslgTestRelay(transport.StandardInput.BaseStream, transport.StandardOutput.BaseStream);
            pump = relay.PumpAsync(transportLifetime.Token);

            phase = "authenticate Linux child";
            await UntilRelayEndsAsync(relay.StartAsync(launch, ready.Token), relay, ready.Token).ConfigureAwait(false);
            heartbeat = relay.KeepAliveAsync(options.ActionTimeout, heartbeatLifetime.Token);
            phase = "verify projected window readiness";
            session = new WslgGubbTestSession(relay, marker, target.Distribution, options.ActionTimeout, runLifetime.Token, Clean);
            await UntilRelayEndsAsync(session.WaitForReadyAsync(ready.Token), relay, ready.Token).ConfigureAwait(false);

            phase = "script";
            CancellationToken scriptToken = runLifetime.Token;
            scriptToken.ThrowIfCancellationRequested();
            var app = new GubbTestApp(new GubbTestWindow(session));
            await UntilRelayEndsAsync(Task.Run(() => script(app, scriptToken), CancellationToken.None), relay, scriptToken).ConfigureAwait(false);
            session.VerifyScriptComplete();
        }
        catch (OperationCanceledException error) when (phase != "script" && readyTimeout.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested)
        {
            failure = new TimeoutException($"Readiness deadline elapsed during {phase}.", error);
        }
        catch (Exception error) { failure = error; }

        var cleanupErrors = new List<string>();
        Task? lastAction = session?.Stop();
        heartbeatLifetime.Cancel();
        try { await runLifetime.CancelAsync().WaitAsync(CleanupTimeout).ConfigureAwait(false); }
        catch (Exception error) { cleanupErrors.Add($"Run cancellation failed. {Clean(error.Message)}"); }
        if (lastAction is not null)
        {
            try { await lastAction.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception) when (lastAction.IsCompleted) { }
            catch (TimeoutException) { cleanupErrors.Add("An in-flight WSLg action did not stop before the cleanup deadline."); }
        }
        if (heartbeat is not null)
        {
            try { await heartbeat.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception error) { cleanupErrors.Add($"Relay heartbeat did not stop. {Clean(error.Message)}"); }
        }

        TestingRelayTerminal? terminal = null;
        bool closeRequested = false;
        if (relay is not null)
        {
            if (session?.Native is not null && (!relay.Completed.IsCompletedSuccessfully || relay.Completed.Result is null))
            {
                try
                {
                    session.RequestProjectedClose();
                    closeRequested = true;
                }
                catch (Exception error) { cleanupErrors.Add($"Projected close failed. {Clean(error.Message)}"); }
            }

            using var finishWrite = new CancellationTokenSource(CleanupTimeout);
            try { await relay.FinishAsync(finishWrite.Token).WaitAsync(finishWrite.Token).ConfigureAwait(false); }
            catch (Exception error) { cleanupErrors.Add($"Could not finish the Linux relay. {Clean(error.Message)}"); }
        }
        if (transportStarted)
        {
            Task closeInput = Task.Run(() => transport!.StandardInput.Close());
            try { await closeInput.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception error)
            {
                ObserveFault(closeInput);
                cleanupErrors.Add($"WSL relay input cleanup failed. {Clean(error.Message)}");
            }
        }
        if (relay is not null)
        {
            try { terminal = (await relay.Completed.WaitAsync(options.CloseTimeout + TimeSpan.FromSeconds(8)).ConfigureAwait(false))?.Terminal; }
            catch (TimeoutException) { }
            if (terminal is null) cleanupErrors.Add("The relay did not confirm the Linux child exit. Linux child status is unknown.");
        }

        if (transportStarted)
        {
            try
            {
                try { await transport!.WaitForExitAsync().WaitAsync(CleanupTimeout).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    transport!.Kill();
                    cleanupErrors.Add("The retained Windows WSL transport process required termination.");
                    await transport.WaitForExitAsync().WaitAsync(CleanupTimeout).ConfigureAwait(false);
                }
                transportExitCode = transport!.ExitCode;
            }
            catch (Exception error) { cleanupErrors.Add($"WSL transport teardown failed. {Clean(error.Message)}"); }
        }
        if (pump is not null || drain is not null)
        {
            Task transportReaders = Task.WhenAll(pump ?? Task.CompletedTask, drain ?? Task.CompletedTask);
            try { await transportReaders.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
            catch (Exception error)
            {
                transportLifetime.Cancel();
                ObserveFault(transportReaders);
                cleanupErrors.Add($"WSL relay output did not finish. {Clean(error.Message)}");
            }
        }
        try { transport?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"WSL relay handle cleanup failed. {Clean(error.Message)}"); }
        try { desktopLease?.Dispose(); }
        catch (Exception error) { cleanupErrors.Add($"Desktop lease teardown failed. {Clean(error.Message)}"); }

        if (terminal is not null)
        {
            cleanupErrors.AddRange(terminal.CleanupErrors.Select(Clean));
            if (terminal.Error is { } relayError) cleanupErrors.Add(Clean(relayError));
            if (terminal.ChildStatus != TestingRelayChildStatus.Exited || terminal.LinuxExitCode != 0)
                cleanupErrors.Add($"Linux child finished with status {terminal.ChildStatus} and exit code {terminal.LinuxExitCode?.ToString() ?? "unknown"}.");
        }
        if (failure is null && (!closeRequested || transportExitCode != 0))
            cleanupErrors.Add("The WSLg run did not complete a projected close and clean WSL relay exit.");
        if (failure is null && cleanupErrors.Count != 0)
        {
            phase = "teardown";
            failure = new InvalidOperationException(string.Join(" ", cleanupErrors));
        }

        string outcome = failure switch { null => "passed", OperationCanceledException => "cancelled", _ => "failed" };
        var native = session?.Native;
        var wayland = session?.Wayland;
        var receipt = new GubbTestReceipt(outcome, failure is null ? "complete" : phase, failure is null ? null : Clean(failure.Message),
            executable, directory, relay?.LinuxProcessId is int pid ? (uint)pid : null, terminal?.LinuxExitCode, session?.WindowInfo,
            session?.Steps() ?? [], closeRequested, terminal?.ChildStatus == TestingRelayChildStatus.Forced, cleanupErrors.AsReadOnly(),
            terminal?.StandardOutput is { } stdout ? Clean(stdout) : string.Empty, terminal?.StandardError is { } stderr ? Clean(stderr) : string.Empty)
        {
            Wslg = new GubbTestWslgReceipt(target.Distribution, relayPath, marker, native?.Handle, native?.ProcessId, native?.Dpi,
                native?.Origin.X, native?.Origin.Y, native?.Width, native?.Height, wayland?.SurfaceId, wayland?.Geometry.ConfigureGeneration,
                wayland?.Geometry.SurfaceWidth, wayland?.Geometry.SurfaceHeight, wayland?.Geometry.BufferScale, session?.Probes ?? [],
                transportId, transportExitCode, terminal?.ChildStatus.ToString() ?? (transportStarted ? "Unknown" : "NotStarted"),
                terminal?.Phase, relay?.TransportFailure is { } transportError ? Clean(transportError.Message) : null, relayStderr.Snapshot(Clean))
        };
        if (failure is not null)
        {
            failure.Data[ReceiptKey] = receipt;
            ExceptionDispatchInfo.Throw(failure);
        }
        return receipt;
    }

    private static ProcessStartInfo WslgStartInfo(GubbTestWslgTarget target)
    {
        string directory = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative") : Environment.SystemDirectory;
        var start = new ProcessStartInfo(Path.Combine(directory, "wsl.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };
        foreach (string argument in new[] { "--distribution", target.Distribution, "--exec", target.RelayPath, TestingRelayProtocol.CommandLineSwitch })
            start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task UntilRelayEndsAsync(Task work, WslgTestRelay relay, CancellationToken token)
    {
        try
        {
            await Task.WhenAny(work, relay.Completed, relay.HeartbeatFailure).WaitAsync(token).ConfigureAwait(false);
            if (work.IsCompleted) await work.ConfigureAwait(false);
            if (relay.Completed.IsCompleted) throw relay.Ended();
            if (relay.HeartbeatFailure.IsCompleted)
                throw new InvalidOperationException("The WSL relay stopped responding to keepalive requests.", await relay.HeartbeatFailure.ConfigureAwait(false));
        }
        finally { ObserveFault(work); }
    }

    private static string RequireLinuxPath(string value, string name)
    {
        if (value is not { Length: > 0 } || value[0] != '/' || value.Contains('\0'))
            throw new ArgumentException("An absolute Linux path is required.", name);
        return value;
    }

    private static int WslgMilliseconds(TimeSpan timeout, string name)
    {
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(name, "A WSLg deadline must be positive and at most 60 seconds.");
        return (int)Math.Ceiling(timeout.TotalMilliseconds);
    }
}

/// <summary>Paths and distribution name needed to launch one WSLg test session.</summary>
/// <param name="Distribution">The installed WSL distribution to launch.</param>
/// <param name="ApplicationPath">The absolute Linux path of the opted-in application executable.</param>
/// <param name="RelayPath">The absolute Linux path of the matching Gubb test relay.</param>
public sealed record GubbTestWslgTarget(string Distribution, string ApplicationPath, string RelayPath);

/// <summary>WSLg projection and relay facts captured when a test run finishes.</summary>
/// <param name="Distribution">The selected WSL distribution.</param>
/// <param name="RelayPath">The relay executable used for this run.</param>
/// <param name="WindowMarker">The per-run marker used to identify the projected application window.</param>
/// <param name="ProjectedWindowHandle">The projected HWND, when one was observed.</param>
/// <param name="ProjectionOwnerProcessId">The Windows process that owns the projection, when reported.</param>
/// <param name="ProjectionDpi">The projected window DPI.</param>
/// <param name="ProjectionClientX">The projected client origin on screen, in pixels.</param>
/// <param name="ProjectionClientY">The projected client origin on screen, in pixels.</param>
/// <param name="ProjectionClientWidth">The projected client width, in pixels.</param>
/// <param name="ProjectionClientHeight">The projected client height, in pixels.</param>
/// <param name="SurfaceId">The observed Wayland surface ID.</param>
/// <param name="ConfigureGeneration">The last observed surface configure generation.</param>
/// <param name="SurfaceWidth">The last configured surface width, in surface pixels.</param>
/// <param name="SurfaceHeight">The last configured surface height, in surface pixels.</param>
/// <param name="BufferScale">The last observed Wayland buffer scale.</param>
/// <param name="Calibration">Pointer probes and corresponding relay motion events.</param>
/// <param name="TransportProcessId">The Windows WSL transport process ID, when started.</param>
/// <param name="TransportExitCode">The Windows transport exit code, when available.</param>
/// <param name="LinuxChildStatus">The relay's final child status, or an explicit unknown/not-started value.</param>
/// <param name="RelayPhase">The relay phase at failure, when reported.</param>
/// <param name="TransportError">A transport exception message, if the relay reported one.</param>
/// <param name="TransportStandardError">Captured standard error from the WSL transport.</param>
public sealed record GubbTestWslgReceipt(string Distribution, string RelayPath, string WindowMarker, long? ProjectedWindowHandle,
    uint? ProjectionOwnerProcessId, uint? ProjectionDpi, int? ProjectionClientX, int? ProjectionClientY, int? ProjectionClientWidth,
    int? ProjectionClientHeight, uint? SurfaceId, long? ConfigureGeneration, int? SurfaceWidth, int? SurfaceHeight, int? BufferScale,
    IReadOnlyList<GubbTestWslgProbe> Calibration, int? TransportProcessId, int? TransportExitCode, string LinuxChildStatus,
    string? RelayPhase, string? TransportError, string TransportStandardError);

/// <summary>One screen-pixel pointer probe and the Wayland motion event observed after it.</summary>
/// <param name="ScreenX">The pointer's screen X coordinate in physical pixels.</param>
/// <param name="ScreenY">The pointer's screen Y coordinate in physical pixels.</param>
/// <param name="Motion">The matching event observed by the relay.</param>
public sealed record GubbTestWslgProbe(int ScreenX, int ScreenY, GubbTestWaylandEvent Motion);

/// <summary>One result from reading Wayland input events after a relay sequence number.</summary>
/// <param name="Status">The relay result status.</param>
/// <param name="AfterSequence">The sequence number supplied as the lower bound.</param>
/// <param name="Code">The requested key or button code.</param>
/// <param name="TargetMotion">The matching current-surface motion event, when one was found.</param>
/// <param name="Events">Events observed after the sequence lower bound.</param>
public sealed record GubbTestWaylandInput(string Status, long AfterSequence, uint Code, GubbTestWaylandEvent? TargetMotion,
    IReadOnlyList<GubbTestWaylandEvent> Events);

/// <summary>A copied Wayland pointer or keyboard event reported by the WSLg relay.</summary>
/// <param name="Sequence">Monotonic relay event sequence.</param>
/// <param name="Kind">Wayland event kind, such as motion, button, key or axis.</param>
/// <param name="SurfaceId">The surface associated with the event.</param>
/// <param name="Serial">Wayland serial for events that carry one.</param>
/// <param name="Time">Wayland event timestamp in milliseconds when supplied.</param>
/// <param name="Code">Button or key code when the event has one.</param>
/// <param name="Down">Whether a button or key event is a press.</param>
/// <param name="FixedX">Surface-local X in Wayland fixed-point units.</param>
/// <param name="FixedY">Surface-local Y in Wayland fixed-point units.</param>
/// <param name="ContentX">Surface-local X projected to logical content units when known.</param>
/// <param name="ContentY">Surface-local Y projected to logical content units when known.</param>
/// <param name="ConfigureGeneration">Surface configure generation current when the relay observed the event.</param>
public sealed record GubbTestWaylandEvent(long Sequence, string Kind, uint SurfaceId, uint? Serial, uint? Time, uint? Code,
    bool? Down, int? FixedX, int? FixedY, double? ContentX, double? ContentY, long ConfigureGeneration)
{
    // wl_pointer.axis carries a signed wl_fixed value; v4 seats provide no discrete detent count.
    /// <summary>Signed axis delta in Wayland fixed-point units, when the event is an axis event.</summary>
    public int? Value { get; init; }
}
