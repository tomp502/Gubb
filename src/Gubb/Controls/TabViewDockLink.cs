using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>App-owned link that permits header dragging between two TabViews in one window.</summary>
public sealed class TabViewDockLink : IDisposable
{
    private static long _nextTestingIdentity;
    private readonly int _ownerThread;
    private ControlCoordinator? _coordinator;
    private TabView? _first;
    private TabView? _second;
    internal long TestingIdentity { get; } = Interlocked.Increment(ref _nextTestingIdentity);

    internal TabViewDockLink(TabView first, TabView second, ControlCoordinator coordinator, int ownerThread)
    {
        _first = first;
        _second = second;
        _coordinator = coordinator;
        _ownerThread = ownerThread;
    }

    /// <summary>Moves the exact page object from either linked TabView to the other.</summary>
    public void MovePage(TabView source, UiElement page)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(page);
        VerifyOwnerThread();
        TabView first = _first ?? throw new ObjectDisposedException(nameof(TabViewDockLink));
        TabView second = _second ?? throw new ObjectDisposedException(nameof(TabViewDockLink));
        TabView destination;
        if (ReferenceEquals(source, first)) destination = second;
        else if (ReferenceEquals(source, second)) destination = first;
        else throw new ArgumentException("The source TabView is not part of this dock link.", nameof(source));

        ControlCoordinator coordinator = _coordinator ?? throw new ObjectDisposedException(nameof(TabViewDockLink));
        if (!source.IsLinkedTransferPairAttached(destination) ||
            !coordinator.AreTabViewDockEndpointsEligible(source, destination))
            throw new InvalidOperationException("The dock link is no longer attached to its ordinary window.");
        bool canTransfer = source.CanTransferPageTo(destination, page, out int index);
        if (index < 0) throw new ArgumentException("The page is not currently owned by the source TabView.", nameof(page));
        if (!canTransfer) throw new InvalidOperationException("The page cannot be moved into the linked TabView.");
        source.TransferPageTo(destination, index);
    }

    public void Dispose()
    {
        if (_first is null) return;
        VerifyOwnerThread();
        Retire();
    }

    internal void RetireFromEndpoint(TabView endpoint)
    {
        if (_first is null) return;
        if (!ReferenceEquals(endpoint, _first) && !ReferenceEquals(endpoint, _second)) return;
        Retire();
    }

    private void Retire()
    {
        TabView? first = _first;
        TabView? second = _second;
        if (first is null) return;
        ControlCoordinator? coordinator = _coordinator;
        _first = null;
        _second = null;
        _coordinator = null;
        first.ClearDockLink(this);
        second?.ClearDockLink(this);
        coordinator?.RetireTabViewDockLink(this, first, second);
    }

    private void VerifyOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("A TabView dock link must be used on its owner thread.");
    }
}
