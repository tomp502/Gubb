using System.Threading;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Proofs.Shared;

internal sealed class NativeAwaitingContextForm : UiForm
{
    private readonly Label _result;
    private readonly Action<UiWindow>? _completed;
    private readonly TaskCompletionSource _workerFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _wakeTimeout;
    private Task _wakeTimeoutTask = Task.CompletedTask;
    private int _ownerThread;
    private int _callbackCount;
    private int _wrongCallbackThread;
    private int _wakeTimedOut;

    internal NativeAwaitingContextForm(Action<UiWindow>? completed = null)
        : this(new Label { Id = "result", Text = "waiting" }, completed) { }

    private NativeAwaitingContextForm(Label result, Action<UiWindow>? completed)
        : base(new UiWindowOptions("Native await context", 320, 160), () => CreateAwaitingContent(result))
    {
        _result = result;
        _completed = completed;
    }

    internal SynchronizationContext? LoadContext { get; private set; }
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal int CallbackCount => Volatile.Read(ref _callbackCount);
    internal bool CallbacksRanOnOwnerThread => Volatile.Read(ref _wrongCallbackThread) == 0;
    internal bool AwaitResumedOnOwnerThread { get; private set; }
    internal string? ResultText { get; private set; }
    internal bool WakeTimedOut => Volatile.Read(ref _wakeTimedOut) != 0;

    internal static UiInstance CreateAwaitingContent(Label result)
    {
        var content = new UiInstance();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        result.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.AddChild(result);
        return content;
    }

    protected override void OnLoad(UiWindow window)
    {
        _ownerThread = Environment.CurrentManagedThreadId;
        LoadContext = SynchronizationContext.Current
            ?? throw new InvalidOperationException("Gubb did not install a synchronization context for OnLoad.");
        Completion = CompleteAsync(window);
        _wakeTimeout = new CancellationTokenSource();
        _wakeTimeoutTask = ExitIfWakeStallsAsync(window.Context, _wakeTimeout.Token);
        if (!window.Posts.TryPost(StartWorker))
            throw new InvalidOperationException("The native proof could not queue its worker start.");
    }

    internal void CancelWakeTimeout()
    {
        CancellationTokenSource? timeout = Interlocked.Exchange(ref _wakeTimeout, null);
        if (timeout is null) return;

        timeout.Cancel();
        try { _wakeTimeoutTask.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        timeout.Dispose();
    }

    private async Task ExitIfWakeStallsAsync(UiContext context, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }

        if (token.IsCancellationRequested) return;
        Interlocked.Exchange(ref _wakeTimedOut, 1);
        try { context.RequestExit(); }
        catch (ObjectDisposedException) { }
    }

    private void StartWorker()
    {
        _ = Task.Run(() =>
        {
            try
            {
                SynchronizationContext context = LoadContext
                    ?? throw new InvalidOperationException("OnLoad did not capture the UI context.");
                for (int index = 0; index < 20; index++)
                {
                    context.Post(_ =>
                    {
                        if (Environment.CurrentManagedThreadId != _ownerThread)
                            Interlocked.Exchange(ref _wrongCallbackThread, 1);
                        Interlocked.Increment(ref _callbackCount);
                    }, null);
                }
                _workerFinished.SetResult();
            }
            catch (Exception error)
            {
                _workerFinished.TrySetException(error);
            }
        });
    }

    private async Task CompleteAsync(UiWindow window)
    {
        try
        {
            await _workerFinished.Task;
            if (CallbackCount != 20)
                throw new InvalidOperationException($"The context processed {CallbackCount} of 20 worker posts.");
            if (!CallbacksRanOnOwnerThread)
                throw new InvalidOperationException("A worker post ran away from the UI thread.");

            AwaitResumedOnOwnerThread = Environment.CurrentManagedThreadId == _ownerThread;
            if (!AwaitResumedOnOwnerThread)
                throw new InvalidOperationException("The worker await resumed away from the UI thread.");

            _result.Text = "complete";
            ResultText = _result.Text;
            CancelWakeTimeout();

            if (_completed is null)
            {
                window.RequestClose();
                return;
            }

            _completed(window);
        }
        catch
        {
            window.RequestClose();
            throw;
        }
    }
}