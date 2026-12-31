using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Owns the link that permits page transfer between two <see cref="TabView"/> instances.</summary>
/// <remarks>The link belongs to the UI thread on which it was created and ends when disposed or either endpoint detaches. Transfer requires both endpoints to remain attached to the same ordinary window. Moving a page preserves the page object; it does not copy or dispose it.</remarks>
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
    /// <param name="source">One of the two linked tab views.</param>
    /// <param name="page">A page currently owned by <paramref name="source"/>.</param>
    /// <remarks>The transfer commits before selection events run. Editing other pages in a source handler preserves the destination event. Selecting a different destination page supersedes it, even if the handler then selects the transferred page again. If a handler throws, the transfer remains committed and a still-current destination event is attempted before the error is propagated.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="page"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="source"/> is not linked, or <paramref name="page"/> is not owned by it.</exception>
    /// <exception cref="ObjectDisposedException">The link has been disposed or retired.</exception>
    /// <exception cref="InvalidOperationException">The call is on the wrong thread, the endpoints are no longer eligible, or the destination cannot accept the page.</exception>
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

    /// <summary>Ends the link and prevents further page transfers.</summary>
    /// <remarks>Disposal does not dispose either tab view or their pages.</remarks>
    /// <exception cref="InvalidOperationException">The link is active and disposal is called from a thread other than its owner thread.</exception>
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
        coordinator?.CancelOwnedPhysicalInputIfAffected(first, second);
        first.RetireTransferTargetForLink(this);
        second?.RetireTransferTargetForLink(this);
    }

    private void VerifyOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("A TabView dock link must be used on its owner thread.");
    }
}
