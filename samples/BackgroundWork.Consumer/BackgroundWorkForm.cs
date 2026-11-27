using System.Globalization;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.BackgroundWork.Consumer;

internal sealed class BackgroundWorkForm : UiForm
{
    private readonly object _formIdentity = new();
    private UiPostHandle? _posts;
    private WorkRequest? _currentRequest;
    private long _nextRequestId;
    private bool _closed;

    internal BackgroundWorkForm()
        : base("Gubb.BackgroundWork.Consumer.BackgroundWork.gubb",
            new UiWindowOptions("Background work", 560, 520))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        _posts = window.Posts;
        Button start = GetControl<Button>("start");
        Button cancel = GetControl<Button>("cancel");
        TextBox limit = GetControl<TextBox>("limit");
        CheckBox failNext = GetControl<CheckBox>("fail-next");
        Label status = GetControl<Label>("status");
        start.Click += (_, _) => Start(limit, failNext, status);
        cancel.Click += (_, _) => Cancel(status);
        window.Closed += (_, _) =>
        {
            _closed = true;
            RetireCurrent();
        };
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private void Start(TextBox limitControl, CheckBox failControl, Label status)
    {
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
        _ = RunWorkerAsync(_formIdentity, request, input, posts);
    }

    private void Cancel(Label status)
    {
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

    private async Task RunWorkerAsync(object formIdentity, WorkRequest request, WorkInput input, UiPostHandle posts)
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
                outcome = WorkOutcome.Cancelled();
            }
            catch (DeliberateWorkException error)
            {
                outcome = WorkOutcome.Failure(error.Message);
            }
            catch (Exception error)
            {
                outcome = WorkOutcome.Failure($"Work failed: {error.GetType().Name}: {error.Message}");
            }

            _ = posts.TryPost(() => ApplyOutcome(formIdentity, request, outcome));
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

    private void ApplyOutcome(object formIdentity, WorkRequest request, WorkOutcome outcome)
    {
        if (_closed || !ReferenceEquals(_formIdentity, formIdentity) || !ReferenceEquals(_currentRequest, request))
            return;

        _currentRequest = null;
        Label status = GetControl<Label>("status");
        if (outcome.IsCancelled)
        {
            status.Text = "Cancelled. The last successful result is unchanged.";
            return;
        }
        if (outcome.Error is not null)
        {
            status.Text = outcome.Error;
            return;
        }

        GetControl<Label>("result").Text = $"Last successful result: {outcome.Sum.ToString(CultureInfo.InvariantCulture)}";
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

    private readonly record struct WorkOutcome(long Sum, string? Error, bool IsCancelled)
    {
        internal static WorkOutcome Success(long sum) => new(sum, null, false);
        internal static WorkOutcome Failure(string error) => new(0, error, false);
        internal static WorkOutcome Cancelled() => new(0, null, true);
    }

    private sealed class DeliberateWorkException(string message) : Exception(message) { }

    private sealed class WorkRequest
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly CancellationToken _token;
        private bool _retired;
        private bool _workerFinished;
        private bool _disposed;
        private int _activeCancellationCalls;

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
                if (_retired) return;
                _retired = true;
                if (!_disposed && !_workerFinished)
                {
                    _activeCancellationCalls++;
                    cancellation = _cancellation;
                }
            }

            if (cancellation is null) return;
            try { cancellation.Cancel(); }
            finally
            {
                lock (_gate)
                {
                    _activeCancellationCalls--;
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
            if (!_workerFinished || _activeCancellationCalls != 0 || _disposed) return;
            _disposed = true;
            _cancellation.Dispose();
        }
    }
}
