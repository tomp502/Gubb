using System.Diagnostics;
using Gubb.Styling;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.LiveDashboard;

internal sealed class PriceFlashes : IDisposable
{
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TimerInterval = TimeSpan.FromMilliseconds(16);
    private static readonly RgbaColor UpColour = new(34, 139, 84, 88);
    private static readonly RgbaColor DownColour = new(196, 58, 58, 88);

    private readonly DashboardView _view;
    private readonly UiPostHandle _posts;
    private readonly System.Threading.Timer _timer;
    private Effect[] _effects = [];
    private int _activeCount;
    private int _enabled = 1;
    private int _stopped;
    private int _disposed;
    private int _tickOutstanding;

    internal PriceFlashes(DashboardView view, UiPostHandle posts)
    {
        _view = view;
        _posts = posts;
        _timer = new System.Threading.Timer(TimerTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    internal void SetEnabled(bool enabled)
    {
        if (Volatile.Read(ref _stopped) != 0 || Volatile.Read(ref _disposed) != 0) return;
        Volatile.Write(ref _enabled, enabled ? 1 : 0);
        if (!enabled) ClearEffects();
    }

    internal void Reset(int rowCount)
    {
        if (Volatile.Read(ref _stopped) != 0 || Volatile.Read(ref _disposed) != 0) return;
        ClearEffects();
        _effects = new Effect[rowCount * PriceSimulation.PriceColumns];
    }

    internal void PriceChanged(int row, int column, int oldCents, int newCents)
    {
        if (oldCents == newCents || Volatile.Read(ref _enabled) == 0 ||
            Volatile.Read(ref _stopped) != 0 || Volatile.Read(ref _disposed) != 0) return;
        if ((uint)row >= (uint)(_effects.Length / PriceSimulation.PriceColumns) ||
            (uint)column >= PriceSimulation.PriceColumns) return;

        int cell = row * PriceSimulation.PriceColumns + column;
        ref Effect effect = ref _effects[cell];
        if (!effect.Active)
        {
            _activeCount++;
            if (_activeCount == 1) _timer.Change(TimerInterval, TimerInterval);
        }
        effect = new Effect(newCents > oldCents, Stopwatch.GetTimestamp(), true);
        _view.SetPriceFlash(row, column, Tint(effect.IsUp, 1));
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        Volatile.Write(ref _enabled, 0);
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        ClearEffects();
    }

    private void TimerTick(object? state)
    {
        if (Volatile.Read(ref _stopped) != 0 || Volatile.Read(ref _disposed) != 0 ||
            Volatile.Read(ref _enabled) == 0 ||
            Interlocked.CompareExchange(ref _tickOutstanding, 1, 0) != 0) return;

        if (!_posts.TryPost(TickOnUi)) Volatile.Write(ref _tickOutstanding, 0);
    }

    private void TickOnUi()
    {
        try
        {
            if (Volatile.Read(ref _stopped) != 0 || Volatile.Read(ref _disposed) != 0 ||
                Volatile.Read(ref _enabled) == 0) return;

            long now = Stopwatch.GetTimestamp();
            for (int cell = 0; cell < _effects.Length; cell++)
            {
                ref Effect effect = ref _effects[cell];
                if (!effect.Active) continue;
                int row = cell / PriceSimulation.PriceColumns;
                int column = cell % PriceSimulation.PriceColumns;
                double progress = Stopwatch.GetElapsedTime(effect.StartedAt, now).TotalMilliseconds / FadeDuration.TotalMilliseconds;
                if (progress >= 1)
                {
                    effect = default;
                    _activeCount--;
                    _view.SetPriceFlash(row, column, null);
                }
                else
                {
                    _view.SetPriceFlash(row, column, Tint(effect.IsUp, 1 - progress));
                }
            }

            if (_activeCount == 0) _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        finally
        {
            Volatile.Write(ref _tickOutstanding, 0);
        }
    }

    private void ClearEffects()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        for (int cell = 0; cell < _effects.Length; cell++)
        {
            if (!_effects[cell].Active) continue;
            _effects[cell] = default;
            _view.SetPriceFlash(cell / PriceSimulation.PriceColumns, cell % PriceSimulation.PriceColumns, null);
        }
        _activeCount = 0;
    }

    private static RgbaColor? Tint(bool isUp, double opacity) =>
        (isUp ? UpColour : DownColour) with { A = (byte)Math.Clamp((int)Math.Round(88 * opacity), 0, 88) };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Volatile.Write(ref _stopped, 1);
        Volatile.Write(ref _enabled, 0);
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        ClearEffects();
        _timer.Dispose();
    }

    private struct Effect(bool isUp, long startedAt, bool active)
    {
        internal bool IsUp = isUp;
        internal long StartedAt = startedAt;
        internal bool Active = active;
    }
}
