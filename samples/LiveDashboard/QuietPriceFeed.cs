using System.Threading;
using Gubb.Hosting;

namespace Gubb.LiveDashboard;

internal sealed class QuietPriceFeed : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(125);
    private readonly DashboardView _view;
    private readonly UiPostHandle _posts;
    private readonly PriceFlashes _flashes;
    private readonly Timer _timer;
    private readonly int[] _prices = new int[24 * PriceSimulation.PriceColumns];
    private int _pending;
    private int _generation;
    private int _index;
    private int _closed;
    private int _active;

    internal QuietPriceFeed(DashboardView view, UiPostHandle posts, PriceFlashes flashes)
    {
        _view = view;
        _posts = posts;
        _flashes = flashes;
        ResetPrices();
        _timer = new Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    internal void ResetPrices()
    {
        for (int cell = 0; cell < _prices.Length; cell++)
            _prices[cell] = PriceSimulation.InitialCents(cell / PriceSimulation.PriceColumns, cell % PriceSimulation.PriceColumns);
        _index = 0;
    }

    internal void Resume()
    {
        if (Volatile.Read(ref _closed) != 0) return;
        Volatile.Write(ref _active, 1);
        _timer.Change(Interval, Interval);
    }

    internal void Pause()
    {
        Volatile.Write(ref _active, 0);
        Interlocked.Increment(ref _generation);
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    // The ordinary feed allows one timer post at a time. Apply changes the controls on the UI thread.
    private void Tick(object? state)
    {
        int generation = Volatile.Read(ref _generation);
        if (Volatile.Read(ref _closed) != 0 || Volatile.Read(ref _active) == 0 ||
            Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return;
        if (Volatile.Read(ref _closed) != 0 || Volatile.Read(ref _active) == 0 ||
            generation != Volatile.Read(ref _generation))
        {
            Volatile.Write(ref _pending, 0);
            return;
        }
        if (!_posts.TryPost(() => Apply(generation))) Volatile.Write(ref _pending, 0);
    }

    private void Apply(int generation)
    {
        try
        {
            if (Volatile.Read(ref _closed) != 0 || Volatile.Read(ref _active) == 0 ||
                generation != Volatile.Read(ref _generation)) return;
            PriceArrival arrival = PriceSimulation.QuietArrival(_index++);
            int cell = arrival.Row * PriceSimulation.PriceColumns + arrival.Column;
            int oldCents = _prices[cell];
            _prices[cell] = arrival.Cents;
            _view.SetPrice(arrival.Row, arrival.Column, PriceSimulation.FormatPrice(arrival.Cents));
            _flashes.PriceChanged(arrival.Row, arrival.Column, oldCents, arrival.Cents);
        }
        finally
        {
            Volatile.Write(ref _pending, 0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        Pause();
        _timer.Dispose();
    }
}
