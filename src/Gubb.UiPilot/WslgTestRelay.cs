using System.Threading.Channels;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed class WslgTestRelay
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly Channel<TestingRelayReply> _replies = Channel.CreateBounded<TestingRelayReply>(1);
    private readonly TaskCompletionSource<TestingRelayReply?> _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Exception> _heartbeatFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _canWrite = true;
    private bool _exchangesClosed;

    internal WslgTestRelay(Stream input, Stream output)
    {
        _input = input;
        _output = output;
    }

    internal int? LinuxProcessId { get; private set; }
    internal Exception? TransportFailure { get; private set; }
    internal Task<TestingRelayReply?> Completed => _completed.Task;
    internal Task<Exception> HeartbeatFailure => _heartbeatFailure.Task;

    internal async Task PumpAsync(CancellationToken token)
    {
        TestingRelayReply? terminal = null;
        try
        {
            while (true)
            {
                TestingRelayReply reply = await TestingProtocol.ReadAsync<TestingRelayReply>(_output, token).ConfigureAwait(false);
                if (reply.Version != TestingRelayProtocol.Version || reply.LinuxProcessId is <= 0 ||
                    (LinuxProcessId is int pid && reply.LinuxProcessId != pid))
                    throw new InvalidDataException("The WSL relay protocol version or Linux child PID changed.");
                if (reply.Kind == TestingRelayReplyKind.Terminal)
                {
                    if (reply.Terminal is not { } details || reply.Observation is not null ||
                        !Enum.IsDefined(details.ChildStatus) ||
                        string.IsNullOrEmpty(details.Phase) || details.CleanupErrors is null || details.CleanupErrors.Any(error => error is null) ||
                        (details.ChildStatus == TestingRelayChildStatus.NotStarted && reply.LinuxProcessId is not null) ||
                        ((details.ChildStatus is TestingRelayChildStatus.Exited or TestingRelayChildStatus.Forced) &&
                            (reply.LinuxProcessId is null || details.LinuxExitCode is null)))
                        throw new InvalidDataException("The WSL relay terminal frame is incomplete.");
                    LinuxProcessId = reply.LinuxProcessId;
                    terminal = reply;
                    return;
                }
                if (reply.Terminal is not null || reply.LinuxProcessId is null ||
                    (LinuxProcessId is null ? reply.Kind != TestingRelayReplyKind.Ready : reply.Kind == TestingRelayReplyKind.Ready) ||
                    (reply.Kind == TestingRelayReplyKind.Observation ? reply.Observation is null : reply.Observation is not null))
                    throw new InvalidDataException("Unexpected WSL relay reply.");
                LinuxProcessId = reply.LinuxProcessId;
                if (!_replies.Writer.TryWrite(reply)) throw new InvalidDataException("The WSL relay sent an unsolicited reply.");
            }
        }
        catch (Exception error)
        {
            TransportFailure = error;
        }
        finally
        {
            _completed.TrySetResult(terminal);
            _replies.Writer.TryComplete();
        }
    }

    internal async Task StartAsync(TestingRelayLaunch launch, CancellationToken token)
    {
        await WriteAsync(launch, token).ConfigureAwait(false);
        await ReadAsync(TestingRelayReplyKind.Ready, token).ConfigureAwait(false);
    }

    internal async Task<TestingObservation> ObserveAsync(TestingRequest request, CancellationToken token)
    {
        TestingRelayReply reply = await ExchangeAsync(TestingRelayCommandKind.Observe, TestingRelayReplyKind.Observation, request, token)
            .ConfigureAwait(false);
        return reply.Observation!;
    }

    internal async Task KeepAliveAsync(TimeSpan timeout, CancellationToken token)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
                await ExchangeAsync(TestingRelayCommandKind.Ping, TestingRelayReplyKind.Pong, null, token,
                    timeoutAfterAdmission: timeout).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _heartbeatFailure.TrySetResult(error); }
    }

    internal async Task FinishAsync(CancellationToken token)
    {
        await _exchange.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_canWrite && !Completed.IsCompleted)
                await WriteAsync(new TestingRelayCommand(TestingRelayProtocol.Version, TestingRelayCommandKind.Finish), token)
                    .ConfigureAwait(false);
        }
        finally { _exchange.Release(); }
    }

    internal InvalidOperationException Ended()
    {
        TestingRelayTerminal? terminal = Completed.IsCompletedSuccessfully ? Completed.Result?.Terminal : null;
        return terminal is not null
            ? new InvalidOperationException(terminal.Error ?? $"Linux child ended during {terminal.Phase} (exit code {terminal.LinuxExitCode?.ToString() ?? "unknown"}).")
            : new InvalidOperationException("The WSL relay ended without a terminal frame. Linux child status is unknown.", TransportFailure);
    }

    private async Task<TestingRelayReply> ExchangeAsync(TestingRelayCommandKind command, TestingRelayReplyKind reply,
        TestingRequest? request, CancellationToken token, TimeSpan? timeoutAfterAdmission = null)
    {
        await _exchange.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var deadline = timeoutAfterAdmission is null
                ? null
                : CancellationTokenSource.CreateLinkedTokenSource(token);
            if (deadline is not null) deadline.CancelAfter(timeoutAfterAdmission!.Value);
            CancellationToken exchangeToken = deadline?.Token ?? token;
            if (Completed.IsCompleted) throw Ended();
            if (_exchangesClosed) throw new InvalidOperationException("The previous WSL relay exchange did not complete.");
            await WriteAsync(new TestingRelayCommand(TestingRelayProtocol.Version, command, request), exchangeToken).ConfigureAwait(false);
            return await ReadAsync(reply, exchangeToken).ConfigureAwait(false);
        }
        catch
        {
            _exchangesClosed = true;
            throw;
        }
        finally { _exchange.Release(); }
    }

    private async Task WriteAsync<T>(T command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A cancelled write may have transmitted a partial frame. EOF then tells the Linux relay to clean up.
        _canWrite = false;
        Task write = WriteFrameAsync(command, token);
        try
        {
            await write.WaitAsync(token).ConfigureAwait(false);
            _canWrite = true;
        }
        catch
        {
            _ = write.ContinueWith(static faulted => { _ = faulted.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private async Task WriteFrameAsync<T>(T command, CancellationToken token)
    {
        await TestingProtocol.WriteAsync(_input, command, token).ConfigureAwait(false);
        await _input.FlushAsync(token).ConfigureAwait(false);
    }

    private async Task<TestingRelayReply> ReadAsync(TestingRelayReplyKind kind, CancellationToken token)
    {
        TestingRelayReply reply;
        try { reply = await _replies.Reader.ReadAsync(token).ConfigureAwait(false); }
        catch (ChannelClosedException) { throw Ended(); }
        if (reply.Kind != kind) throw new InvalidDataException("The WSL relay reply did not match the request.");
        return reply;
    }
}
