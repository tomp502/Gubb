using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;
using Microsoft.Win32.SafeHandles;

internal static class LinuxTestRelay
{
    private const int TerminateSignal = 15;
    private const int KillSignal = 9;
    private static readonly TimeSpan InitialDeadline = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FailureGrace = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CleanupDeadline = TimeSpan.FromSeconds(2);

    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux() || !Console.IsInputRedirected || !Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("The Linux test relay requires Linux and redirected stdin and stdout.");
            return 2;
        }

        // Console.OpenStandardOutput suppresses EPIPE. The controller must hear about a broken transport.
        // Infer the raw handle mode and leave the streams unbuffered so disposal cannot flush a partial frame.
        using var input = new FileStream(new SafeFileHandle(0, ownsHandle: false), FileAccess.Read, bufferSize: 1);
        using var output = new FileStream(new SafeFileHandle(1, ownsHandle: false), FileAccess.Write, bufferSize: 1);
        using var stopped = new CancellationTokenSource();
        using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Cancel);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Cancel);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Cancel);
        void Cancel(PosixSignalContext context)
        {
            context.Cancel = true;
            stopped.Cancel();
        }

        return await RunAsync(input, output, stopped.Token).ConfigureAwait(false);
    }

    private static async Task<int> RunAsync(Stream input, Stream output, CancellationToken stopped)
    {
        TestingRelayLaunch? launch = null;
        using var child = new Process();
        using var drainLifetime = new CancellationTokenSource();
        using var commandLifetime = CancellationTokenSource.CreateLinkedTokenSource(stopped);
        NamedPipeServerStream? appPipe = null;
        SafeFileHandle? childHandle = null;
        Task? childExit = null;
        Task? drains = null;
        Task<TestingRelayCommand>? command = null;
        var stdout = new OutputCapture();
        var stderr = new OutputCapture();
        var cleanupErrors = new List<string>();
        int? pid = null;
        bool childStarted = false;
        bool transportWriteFailed = false;
        bool finish = false;
        string phase = "launch request";
        string? error = null;

        // A queued stdio syscall can outlive cancellation. Bound the waits on full protocol frames.
        async Task ReplyAsync(TestingRelayReplyKind kind, TimeSpan timeout, TestingObservation? observation = null,
            TestingRelayTerminal? terminal = null, CancellationToken token = default)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
            var reply = new TestingRelayReply(TestingRelayProtocol.Version, kind, pid, observation, terminal);
            Task write = TestingProtocol.WriteAsync(output, reply, deadline.Token).AsTask();
            try { await write.WaitAsync(deadline.Token).ConfigureAwait(false); }
            catch (InvalidDataException) { throw; } // Serialisation rejected the payload before writing its header.
            catch
            {
                transportWriteFailed = true;
                ObserveFault(write);
                throw;
            }
        }

        try
        {
            using (var initial = CancellationTokenSource.CreateLinkedTokenSource(stopped))
            {
                initial.CancelAfter(InitialDeadline);
                Task<TestingRelayLaunch> read = TestingProtocol.ReadAsync<TestingRelayLaunch>(input, initial.Token).AsTask();
                try { launch = await read.WaitAsync(initial.Token).ConfigureAwait(false); }
                finally { ObserveFault(read); }
            }
            ValidateLaunch(launch);

            phase = "launch child";
            LinuxRelayNative.ProbeProcessHandle();
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(stopped);
            ready.CancelAfter(launch.ReadyMilliseconds);
            ready.Token.ThrowIfCancellationRequested();
            appPipe = new NamedPipeServerStream(launch.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
            child.StartInfo = CreateChildStartInfo(launch);
            childStarted = child.Start();
            if (!childStarted) throw new InvalidOperationException("No Linux child process was started.");
            pid = child.Id;
            childHandle = LinuxRelayNative.RetainChild(child);
            childExit = child.WaitForExitAsync();
            drains = Task.WhenAll(stdout.DrainAsync(child.StandardOutput, drainLifetime.Token),
                stderr.DrainAsync(child.StandardError, drainLifetime.Token));
            child.StandardInput.Close();
            if (childHandle is null) throw new InvalidOperationException("The Linux child exited during launch.");

            phase = "authenticate child";
            command = TestingProtocol.ReadAsync<TestingRelayCommand>(input, commandLifetime.Token).AsTask();
            Task authenticate = AuthenticateAsync(appPipe, launch, pid.Value, ready.Token);
            try
            {
                await Task.WhenAny(authenticate, childExit, command).WaitAsync(ready.Token).ConfigureAwait(false);
                if (childExit.IsCompleted) throw new InvalidOperationException("The Linux child exited before authentication.");
                if (command.IsCompleted && !authenticate.IsCompleted)
                {
                    await command.ConfigureAwait(false);
                    throw new InvalidOperationException("A relay command arrived before the child authenticated.");
                }
                await authenticate.ConfigureAwait(false);
                if (child.HasExited) throw new InvalidOperationException("The Linux child exited during authentication.");
            }
            finally { ObserveFault(authenticate); }

            var actionTimeout = TimeSpan.FromMilliseconds(launch.ActionMilliseconds);
            phase = "send child readiness";
            await ReplyAsync(TestingRelayReplyKind.Ready, actionTimeout, token: ready.Token).ConfigureAwait(false);
            while (true)
            {
                phase = "await relay command";
                command ??= TestingProtocol.ReadAsync<TestingRelayCommand>(input, commandLifetime.Token).AsTask();
                await Task.WhenAny(command, childExit).WaitAsync(TimeSpan.FromMilliseconds(TestingRelayProtocol.IdleMilliseconds), stopped)
                    .ConfigureAwait(false);
                // A projected close can exit the child before the controller sends Finish.
                if (childExit.IsCompleted && !command.IsCompleted)
                {
                    phase = "child exit";
                    break;
                }
                var request = await command.ConfigureAwait(false);
                command = null;
                ValidateCommand(request);
                if (request.Kind == TestingRelayCommandKind.Finish)
                {
                    phase = "await ordinary close";
                    finish = true;
                    break;
                }
                if (childExit.IsCompleted)
                    throw new InvalidOperationException("The Linux child exited before the relay could handle the command.");
                if (request.Kind == TestingRelayCommandKind.Ping)
                {
                    await ReplyAsync(TestingRelayReplyKind.Pong, actionTimeout, token: stopped).ConfigureAwait(false);
                    continue;
                }

                phase = "observe child";
                using var action = CancellationTokenSource.CreateLinkedTokenSource(stopped);
                action.CancelAfter(actionTimeout);
                Task<TestingObservation> observe = ObserveChildAsync(appPipe, request.Request!, action.Token);
                try
                {
                    await Task.WhenAny(observe, childExit).WaitAsync(action.Token).ConfigureAwait(false);
                    if (!observe.IsCompleted)
                        throw new InvalidOperationException("The Linux child exited during an observation.");
                    TestingObservation observation = await observe.ConfigureAwait(false);
                    phase = "send child observation";
                    try
                    {
                        await ReplyAsync(TestingRelayReplyKind.Observation, actionTimeout, observation, token: action.Token).ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        var tooLarge = new TestingObservation("error", Detail: "The observation exceeds the relay frame limit.");
                        await ReplyAsync(TestingRelayReplyKind.Observation, actionTimeout, tooLarge, token: action.Token).ConfigureAwait(false);
                    }
                }
                finally { ObserveFault(observe); }
            }
        }
        catch (Exception failure)
        {
            error = Describe(failure, stopped);
        }

        // Abandon the input frame before cleanup, even if its current syscall is still pending.
        commandLifetime.Cancel();
        if (command is not null) ObserveFault(command);
        try { appPipe?.Dispose(); }
        catch (Exception failure) { cleanupErrors.Add($"Observation pipe cleanup failed. {Describe(failure, stopped)}"); }

        var status = TestingRelayChildStatus.NotStarted;
        int? exitCode = null;
        if (childStarted)
        {
            TimeSpan grace = finish ? TimeSpan.FromMilliseconds(launch!.CloseMilliseconds) : FailureGrace;
            (status, exitCode) = await FinishChildAsync(child, childExit, childHandle, grace, cleanupErrors).ConfigureAwait(false);
        }
        childHandle?.Dispose();

        if (drains is not null)
        {
            try { await drains.WaitAsync(CleanupDeadline).ConfigureAwait(false); }
            catch (Exception failure)
            {
                drainLifetime.Cancel();
                ObserveFault(drains);
                cleanupErrors.Add($"Output capture did not finish. {Describe(failure, stopped)}");
            }
        }

        if (transportWriteFailed) return MissingTerminalReply();
        var terminal = new TestingRelayTerminal(status, exitCode, phase, error is null ? null : Diagnostic(error, launch),
            cleanupErrors.Select(value => Diagnostic(value, launch)).ToArray(),
            stdout.GetText(launch), stderr.GetText(launch));
        try { await ReplyAsync(TestingRelayReplyKind.Terminal, CleanupDeadline, terminal: terminal).ConfigureAwait(false); }
        catch (Exception) { return MissingTerminalReply(); }
        return error is null && cleanupErrors.Count == 0 && status == TestingRelayChildStatus.Exited && exitCode == 0 ? 0 : 1;
    }

    private static async Task<(TestingRelayChildStatus Status, int? ExitCode)> FinishChildAsync(Process child,
        Task? childExit, SafeFileHandle? childHandle, TimeSpan grace, List<string> errors)
    {
        bool forced = false;
        try
        {
            childExit ??= child.WaitForExitAsync();
            if (!await WaitForExitAsync(childExit, grace).ConfigureAwait(false))
            {
                if (childHandle is null)
                {
                    errors.Add("No verified kernel handle was retained for the Linux child.");
                    return (TestingRelayChildStatus.Unknown, null);
                }

                try { forced = LinuxRelayNative.Signal(childHandle, TerminateSignal); }
                catch (Exception failure) { errors.Add($"Targeted SIGTERM failed. {Describe(failure, CancellationToken.None)}"); }
                if (!await WaitForExitAsync(childExit, CleanupDeadline).ConfigureAwait(false))
                {
                    forced |= LinuxRelayNative.Signal(childHandle, KillSignal);
                    if (!await WaitForExitAsync(childExit, CleanupDeadline).ConfigureAwait(false))
                    {
                        errors.Add("The Linux child exit could not be confirmed after signalling its retained handle.");
                        return (TestingRelayChildStatus.Unknown, null);
                    }
                }
            }
            if (forced) errors.Add("The Linux child required a termination signal.");
            return (forced ? TestingRelayChildStatus.Forced : TestingRelayChildStatus.Exited, child.ExitCode);
        }
        catch (Exception failure)
        {
            errors.Add($"Linux child teardown failed. {Describe(failure, CancellationToken.None)}");
            return (TestingRelayChildStatus.Unknown, null);
        }
    }

    private static async Task<bool> WaitForExitAsync(Task exit, TimeSpan timeout)
    {
        try { await exit.WaitAsync(timeout).ConfigureAwait(false); return true; }
        catch (TimeoutException) { return false; }
    }

    private static ProcessStartInfo CreateChildStartInfo(TestingRelayLaunch launch)
    {
        var start = new ProcessStartInfo(launch.Executable)
        {
            WorkingDirectory = launch.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in launch.Arguments) start.ArgumentList.Add(argument);
        start.Environment[TestingProtocol.PipeEnvironment] = launch.PipeName;
        start.Environment[TestingProtocol.SessionEnvironment] = launch.Session;
        start.Environment[TestingProtocol.SecretEnvironment] = launch.Secret;
        start.Environment[TestingRelayProtocol.WindowMarkerEnvironment] = launch.WindowMarker;
        return start;
    }

    private static async Task AuthenticateAsync(NamedPipeServerStream pipe, TestingRelayLaunch launch, int pid, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        LinuxRelayNative.VerifyPipePeer(pipe.SafePipeHandle, pid);
        TestingHello hello = await TestingProtocol.ReadAsync<TestingHello>(pipe, token).ConfigureAwait(false);
        if (hello.Version != TestingProtocol.Version || hello.Session != launch.Session || hello.Secret is null ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hello.Secret), Encoding.UTF8.GetBytes(launch.Secret)))
            throw new UnauthorizedAccessException("The Linux child observation credentials did not match this run.");
    }

    private static async Task<TestingObservation> ObserveChildAsync(Stream pipe, TestingRequest request, CancellationToken token)
    {
        await TestingProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
        return await TestingProtocol.ReadAsync<TestingObservation>(pipe, token).ConfigureAwait(false);
    }

    private static void ValidateLaunch(TestingRelayLaunch launch)
    {
        if (launch.Version != TestingRelayProtocol.Version)
            throw new InvalidOperationException("The Linux relay protocol version did not match.");
        if (!IsAbsolutePath(launch.Executable) || !IsAbsolutePath(launch.WorkingDirectory) || launch.Arguments is null ||
            launch.Arguments.Any(argument => argument is null || argument.Contains('\0')))
            throw new InvalidOperationException("Linux relay launch requires absolute paths and a valid argument array.");
        if (!IsLowerHex(launch.Session, 32) || !IsLowerHex(launch.WindowMarker, 32) || launch.Session == launch.WindowMarker ||
            launch.Secret is null || launch.Secret.Length != 64 || !launch.Secret.All(Uri.IsHexDigit) ||
            launch.PipeName is null || !launch.PipeName.StartsWith(TestingRelayProtocol.PipePrefix, StringComparison.Ordinal) ||
            !IsLowerHex(launch.PipeName[TestingRelayProtocol.PipePrefix.Length..], 32))
            throw new InvalidOperationException("Linux relay launch requires a valid pipe, session, secret and window marker.");
        if (launch.ReadyMilliseconds is < 1 or > 60_000 || launch.ActionMilliseconds is < 1 or > 60_000 ||
            launch.CloseMilliseconds is < 1 or > 60_000)
            throw new InvalidOperationException("Linux relay deadlines must be between 1 and 60,000 milliseconds.");
    }

    private static void ValidateCommand(TestingRelayCommand request)
    {
        if (request.Version != TestingRelayProtocol.Version || request.Kind switch
            {
                TestingRelayCommandKind.Observe => request.Request is null,
                TestingRelayCommandKind.Finish or TestingRelayCommandKind.Ping => request.Request is not null,
                _ => true
            })
            throw new InvalidOperationException("Invalid Linux relay command.");
    }

    private static bool IsAbsolutePath(string? text) => text is { Length: > 0 } && text[0] == '/' && !text.Contains('\0');

    private static bool IsLowerHex(string? text, int length) =>
        text is not null && text.Length == length && text.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string Describe(Exception error, CancellationToken stopped) => error switch
    {
        EndOfStreamException => "The framed stream ended.",
        InvalidDataException or JsonException => "The framed message was invalid or exceeded the frame limit.",
        TimeoutException => "The relay deadline elapsed.",
        OperationCanceledException when stopped.IsCancellationRequested => "The Linux relay was interrupted.",
        OperationCanceledException => "The relay deadline elapsed.",
        Win32Exception native => $"Linux process setup failed (errno {native.NativeErrorCode}).",
        IOException => "The framed stream could not be read or written.",
        InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException => error.Message,
        _ => $"The relay operation failed ({error.GetType().Name})."
    };

    private static string Diagnostic(string text, TestingRelayLaunch? launch)
    {
        string redacted = Redact(text, launch);
        return redacted[..Math.Min(redacted.Length, 512)];
    }

    private static string Redact(string text, TestingRelayLaunch? launch)
    {
        if (launch is null || text.Length == 0) return text;
        foreach (string? value in new[] { launch.Secret, launch.PipeName, launch.Session })
            if (!string.IsNullOrEmpty(value)) text = text.Replace(value, "[redacted]", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static void ObserveFault(Task task) => _ = task.ContinueWith(static faulted => { _ = faulted.Exception; },
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static int MissingTerminalReply()
    {
        Console.Error.WriteLine("The Linux test relay could not deliver its terminal frame.");
        return 1;
    }

    private sealed class OutputCapture
    {
        // Two buffers and JSON escape sequences must fit in a single terminal frame.
        private const int MaximumCharacters = 4096;
        private const int LookAhead = 64;
        private readonly StringBuilder _text = new();
        private bool _truncated;

        internal async Task DrainAsync(StreamReader reader, CancellationToken token)
        {
            var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                lock (_text)
                {
                    int take = Math.Min(count, MaximumCharacters + LookAhead - _text.Length);
                    _text.Append(buffer, 0, take);
                    _truncated |= take != count;
                }
            }
        }

        internal string GetText(TestingRelayLaunch? launch)
        {
            lock (_text)
            {
                string value = Redact(_text.ToString(), launch);
                bool truncated = _truncated || value.Length > MaximumCharacters;
                return truncated ? value[..Math.Min(value.Length, MaximumCharacters)] + "\n[output truncated]" : value;
            }
        }
    }
}
