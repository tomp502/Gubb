using System.Globalization;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.BackgroundWork.Consumer;

internal sealed class BackgroundWorkForm : UiForm
{
    private BackgroundWorkControls _controls = null!;
    private UiPostHandle? _posts;
    private WorkRequest? _currentRequest;
    private long _nextRequestId;

    internal BackgroundWorkForm()
        : base("BackgroundWork.gubb",
            new UiWindowOptions("Background work", 560, 520))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        _posts = window.Posts;
        _controls = new BackgroundWorkControls(Instance);
        _controls.Start.Click += (_, _) => Start();
        _controls.Cancel.Click += (_, _) => Cancel();
        window.Closed += (_, _) => RetireCurrent();
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private void Start()
    {
        TextBox limitControl = _controls.Limit;
        CheckBox failControl = _controls.FailNext;
        Label status = _controls.Status;
        if (!int.TryParse(limitControl.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int limit) ||
            limit is < 1 or > 500_000)
        {
            status.Text = "Enter a whole number from 1 to 500,000.";
            return;
        }

        bool fail = failControl.IsChecked;
        var input = new WorkInput(limit, fail);
        RetireCurrent();
        var request = new WorkRequest(++_nextRequestId);
        _currentRequest = request;
        status.Text = $"Working on request {request.Id}…";

        UiPostHandle posts = _posts ?? throw new InvalidOperationException("The window post handle is not available.");
        _ = RunWorkerAsync(request, input, posts);
    }

    private void Cancel()
    {
        Label status = _controls.Status;
        if (_currentRequest is null)
        {
            status.Text = "No work is running.";
            return;
        }

        RetireCurrent();
        status.Text = "Cancelled. The last successful result is unchanged.";
    }

    private void RetireCurrent()
    {
        WorkRequest? request = _currentRequest;
        _currentRequest = null;
        request?.Retire();
    }

    private async Task RunWorkerAsync(WorkRequest request, WorkInput input, UiPostHandle posts)
    {
        WorkOutcome outcome;
        try
        {
            try
            {
                long sum = await Task.Run(() => CalculateAsync(input, request.Token)).ConfigureAwait(false);
                outcome = WorkOutcome.Success(sum);
            }
            catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
            {
                return;
            }
            catch (DeliberateWorkException error)
            {
                outcome = WorkOutcome.Failure(error.Message);
            }
            catch (Exception error)
            {
                outcome = WorkOutcome.Failure($"Work failed: {error.GetType().Name}: {error.Message}");
            }

            _ = posts.TryPost(() => ApplyOutcome(request, outcome));
        }
        catch (Exception error)
        {
            // A failed post is a worker-side failure; callbacks themselves run later on the UI thread.
            Console.Error.WriteLine($"Background work request {request.Id} could not post its result: {error}");
        }
        finally
        {
            request.DisposeCancellation();
        }
    }

    private void ApplyOutcome(WorkRequest request, WorkOutcome outcome)
    {
        // Cancellation cannot take an already-posted result out of the UI queue.
        // Only the current request can update the controls.
        if (!ReferenceEquals(_currentRequest, request)) return;

        _currentRequest = null;
        Label status = _controls.Status;
        if (outcome.Error is not null)
        {
            status.Text = outcome.Error;
            return;
        }

        _controls.Result.Text = $"Last successful result: {outcome.Sum.ToString(CultureInfo.InvariantCulture)}";
        status.Text = $"Request {request.Id} completed.";
    }

    private static async Task<long> CalculateAsync(WorkInput input, CancellationToken cancellationToken)
    {
        if (input.Fail)
            throw new DeliberateWorkException("The deliberate failure was requested.");

        long sum = 0;
        const int chunks = 10;
        for (int chunk = 0; chunk < chunks; chunk++)
        {
            int first = input.Limit * chunk / chunks + 1;
            int last = input.Limit * (chunk + 1) / chunks;
            for (int value = first; value <= last; value++)
            {
                if ((value & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                sum += value;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return sum;
    }

    private readonly record struct WorkInput(int Limit, bool Fail);

    private readonly record struct WorkOutcome(long Sum, string? Error)
    {
        internal static WorkOutcome Success(long sum) => new(sum, null);
        internal static WorkOutcome Failure(string error) => new(0, error);
    }

    private sealed class DeliberateWorkException(string message) : Exception(message) { }

    private sealed class WorkRequest
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly CancellationToken _token;
        private bool _workerFinished;
        private bool _cancellationCallActive;

        internal WorkRequest(long id)
        {
            Id = id;
            _token = _cancellation.Token;
        }

        internal long Id { get; }
        internal CancellationToken Token => _token;

        internal void Retire()
        {
            CancellationTokenSource? cancellation = null;
            lock (_gate)
            {
                if (!_workerFinished)
                {
                    _cancellationCallActive = true;
                    cancellation = _cancellation;
                }
            }

            if (cancellation is null) return;
            // Cancel can invoke callbacks synchronously. Leave the lock free for worker completion.
            try { cancellation.Cancel(); }
            finally
            {
                lock (_gate)
                {
                    _cancellationCallActive = false;
                    DisposeWhenWorkerFinished();
                }
            }
        }

        internal void DisposeCancellation()
        {
            lock (_gate)
            {
                _workerFinished = true;
                DisposeWhenWorkerFinished();
            }
        }

        private void DisposeWhenWorkerFinished()
        {
            // The worker can still use the token, and Dispose must not run during Cancel.
            if (!_workerFinished || _cancellationCallActive) return;
            _cancellation.Dispose();
        }
    }
}
