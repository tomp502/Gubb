using Gubb.Controls;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private NumericRepeatPress? _numericRepeatWakePress;
    private CancellationTokenSource? _numericRepeatWakeCancellation;
    private long _numericRepeatWakeGeneration;

    private void NumericRepeatChanged(NumericRepeatPress press, bool schedule)
    {
        if (!schedule)
        {
            if (ReferenceEquals(_numericRepeatWakePress, press)) StopNumericRepeat();
            return;
        }
        if (_state != UiWindowState.Open || _interactionsStopped || _posts is null ||
            !ReferenceEquals(_coordinator, press.Coordinator)) return;
        _numericRepeatWakePress = press;
        CancellationTokenSource? previous = _numericRepeatWakeCancellation;
        _numericRepeatWakeCancellation = null;
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        previous?.Dispose();
        long generation = unchecked(++_numericRepeatWakeGeneration);
        press.WakeGeneration = generation;
        var cancellation = new CancellationTokenSource();
        _numericRepeatWakeCancellation = cancellation;
        _ = DelayNumericRepeat(this, press, _posts, generation,
            TimeSpan.FromMilliseconds(press.AttemptStarted ? 75 : 400), cancellation.Token);
    }

    private static async Task DelayNumericRepeat(UiWindow window, NumericRepeatPress press, UiPostHandle posts,
        long generation, TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            posts.TryPost(() => window.CompleteNumericRepeatWake(press, generation));
        }
        catch (OperationCanceledException) { }
    }

    private void CompleteNumericRepeatWake(NumericRepeatPress press, long generation)
    {
        if (!ReferenceEquals(_numericRepeatWakePress, press) || _numericRepeatWakeGeneration != generation ||
            press.WakeGeneration != generation || !ReferenceEquals(_coordinator, press.Coordinator) ||
            _state != UiWindowState.Open || _interactionsStopped) return;
        _numericRepeatWakeCancellation?.Dispose();
        _numericRepeatWakeCancellation = null;
        _numericRepeatWakePress = null;
        press.Coordinator.RunNumericRepeatTick(press);
    }

    private void StopNumericRepeat()
    {
        _numericRepeatWakePress = null;
        unchecked { _numericRepeatWakeGeneration++; }
        CancellationTokenSource? cancellation = _numericRepeatWakeCancellation;
        _numericRepeatWakeCancellation = null;
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        cancellation?.Dispose();
    }
}
