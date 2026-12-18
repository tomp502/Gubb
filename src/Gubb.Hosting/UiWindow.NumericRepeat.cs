using Gubb.Controls;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private NumericRepeatPress? _numericRepeatWakePress;
    private CancellationTokenSource? _numericRepeatWakeCancellation;

    private void NumericRepeatChanged(NumericRepeatPress press, bool schedule)
    {
        if (!schedule)
        {
            if (ReferenceEquals(_numericRepeatWakePress, press)) StopNumericRepeat();
            return;
        }
        if (_state != UiWindowState.Open || _interactionsStopped || _posts is null ||
            !ReferenceEquals(_coordinator, press.Coordinator)) return;
        StopNumericRepeat();
        _numericRepeatWakePress = press;
        var cancellation = new CancellationTokenSource();
        _numericRepeatWakeCancellation = cancellation;
        _ = DelayNumericRepeat(this, press, _posts, cancellation,
            TimeSpan.FromMilliseconds(press.DelayMilliseconds));
    }

    private static async Task DelayNumericRepeat(UiWindow window, NumericRepeatPress press, UiPostHandle posts,
        CancellationTokenSource cancellation, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, cancellation.Token).ConfigureAwait(false);
            posts.TryPost(() => window.CompleteNumericRepeatWake(press, cancellation));
        }
        catch (OperationCanceledException) { }
    }

    private void CompleteNumericRepeatWake(NumericRepeatPress press, CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(_numericRepeatWakePress, press) || !ReferenceEquals(_numericRepeatWakeCancellation, cancellation) ||
            !ReferenceEquals(_coordinator, press.Coordinator) ||
            _state != UiWindowState.Open || _interactionsStopped) return;
        _numericRepeatWakeCancellation = null;
        cancellation.Dispose();
        _numericRepeatWakePress = null;
        press.Owner.RunNumericRepeatTick(press);
    }

    private void StopNumericRepeat()
    {
        _numericRepeatWakePress = null;
        CancellationTokenSource? cancellation = _numericRepeatWakeCancellation;
        _numericRepeatWakeCancellation = null;
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        cancellation?.Dispose();
    }
}
