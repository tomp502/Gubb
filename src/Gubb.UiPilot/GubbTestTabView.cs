using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

public sealed partial class GubbTestElement
{
    /// <summary>Creates a typed view for this runtime TabView ID.</summary>
    /// <remarks>TabView action observation and input are currently supported only by the Win32 driver.</remarks>
    public GubbTestTabView AsTabView()
    {
        if (_anchoredPopupRootIdentity is not null)
            throw new NotSupportedException("Typed TabView operations are not supported inside anchored popup scopes.");
        return new GubbTestTabView(_session, _id, _dialogToken);
    }
}

/// <summary>Typed inspection and Win32 input actions for one ordinary TabView.</summary>
public sealed class GubbTestTabView
{
    private readonly GubbTestSession _session;
    private readonly string _id;
    private readonly string? _dialogToken;

    internal GubbTestTabView(GubbTestSession session, string id, string? dialogToken)
    {
        _session = session;
        _id = id;
        _dialogToken = dialogToken;
    }

    /// <summary>Reads committed page order and the generated-button admission geometry from one observation.</summary>
    public async Task<GubbTestTabActionSnapshot> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        if (_dialogToken is not null)
            throw new NotSupportedException("Typed TabView action snapshots are scoped to an ordinary Win32 window.");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            GubbTestTabState pages = await _session.ReadTabStateAsync(_id, _dialogToken, cancellationToken).ConfigureAwait(false);
            GubbTestTabActionSnapshot actions = await _session.ReadTabActionStateAsync(_id, _dialogToken, this, cancellationToken).ConfigureAwait(false);
            if (SameCommittedPages(pages, actions)) return actions;
        }
        throw new InvalidOperationException("TabView structure changed while reading committed page and button state; no action was attempted.");
    }

    private static bool SameCommittedPages(GubbTestTabState pages, GubbTestTabActionSnapshot actions) =>
        pages.SelectedIndex == actions.SelectedIndex && pages.Pages.Count == actions.Pages.Count &&
        pages.Pages.Select((page, index) => page.Index == actions.Pages[index].Index &&
            string.Equals(page.Title, actions.Pages[index].Title, StringComparison.Ordinal) &&
            string.Equals(page.Id, actions.Pages[index].Id, StringComparison.Ordinal)).All(matches => matches);

    /// <summary>Resolves exactly one page by its runtime ID from a committed observation.</summary>
    public async Task<GubbTestTabPageLocator> PageAsync(string runtimeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(runtimeId);
        GubbTestTabActionSnapshot state = await ReadStateAsync(cancellationToken).ConfigureAwait(false);
        GubbTestTabActionPage[] matches = state.Pages.Where(page => string.Equals(page.Id, runtimeId, StringComparison.Ordinal)).ToArray();
        return matches.Length switch
        {
            1 when matches[0].Locator is { } locator => locator,
            0 => throw new InvalidOperationException($"No TabView page has runtime ID '{runtimeId}'."),
            1 => throw new InvalidOperationException("The selected TabView page has no current visible Win32 header hit."),
            _ => throw new InvalidOperationException($"TabView page runtime ID '{runtimeId}' is ambiguous.")
        };
    }

    /// <summary>Resolves the explicit ordinal in the supplied committed observation snapshot.</summary>
    public GubbTestTabPageLocator PageAt(GubbTestTabActionSnapshot state, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!ReferenceEquals(state.Owner, this)) throw new ArgumentException("The snapshot belongs to another typed TabView view.", nameof(state));
        if ((uint)ordinal >= (uint)state.Pages.Count) throw new ArgumentOutOfRangeException(nameof(ordinal));
        return state.Pages[ordinal].Locator ?? throw new InvalidOperationException("The selected TabView page has no current visible Win32 header hit.");
    }

    /// <summary>Clicks an existing page header only while its exact page and generated header remain admitted.</summary>
    public Task SelectAsync(GubbTestTabPageLocator page, CancellationToken cancellationToken = default) =>
        _session.ClickTabActionAsync(_id, _dialogToken, page, "select", cancellationToken);

    /// <summary>Clicks the app-owned inline new-tab request button. The application remains responsible for adding a page.</summary>
    public async Task RequestInlineAddAsync(CancellationToken cancellationToken = default)
    {
        GubbTestTabActionSnapshot state = await ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(state.Owner, this)) throw new InvalidOperationException("The TabView snapshot owner changed.");
        if (state.NewTabLocator is not { } locator)
            throw new InvalidOperationException("The TabView has no current visible inline new-tab button hit.");
        await _session.ClickTabActionAsync(_id, _dialogToken, locator, "add", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clicks the app-owned close request button for the exact page. The application chooses whether to remove it.</summary>
    public Task RequestCloseAsync(GubbTestTabPageLocator page, CancellationToken cancellationToken = default) =>
        _session.ClickTabActionAsync(_id, _dialogToken, page, "close", cancellationToken);

    internal Task TransferPageToAsync(GubbTestTabView destination, GubbTestTabPageLocator sourcePage,
        GubbTestTabPageLocator destinationPage, CancellationToken cancellationToken = default,
        bool abortAfterMove = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(sourcePage);
        ArgumentNullException.ThrowIfNull(destinationPage);
        if (_dialogToken is not null || destination._dialogToken is not null || ReferenceEquals(this, destination) || sourcePage.ElementId != _id ||
            destinationPage.ElementId != destination._id || sourcePage.SessionIdentity != destinationPage.SessionIdentity ||
            sourcePage.WindowId != destinationPage.WindowId)
            throw new InvalidOperationException("A linked transfer requires exact page locators from two TabViews in one test session and window.");
        return _session.TransferTabPageAsync(_id, destination._id, sourcePage, destinationPage,
            abortAfterMove, cancellationToken);
    }
}

/// <summary>A committed TabView observation with per-page action availability.</summary>
public sealed class GubbTestTabActionSnapshot
{
    internal object Owner { get; }
    internal TestingWindow Window { get; }
    internal long DockLinkIdentity { get; }
    internal long PeerOwnerIdentity { get; }
    internal long PeerOwnerAttachment { get; }
    internal long PeerStructureRevision { get; }
    internal GubbTestTabPageLocator? NewTabLocator { get; }
    /// <summary>Selected page index, or null when no page is selected.</summary>
    public int? SelectedIndex { get; }
    /// <summary>Pages in committed order with exact captions and current header/close action availability.</summary>
    public IReadOnlyList<GubbTestTabActionPage> Pages { get; }

    internal GubbTestTabActionSnapshot(object owner, TestingWindow window, int? selectedIndex,
        IReadOnlyList<GubbTestTabActionPage> pages, GubbTestTabPageLocator? newTabLocator,
        long dockLinkIdentity, long peerOwnerIdentity, long peerOwnerAttachment, long peerStructureRevision)
    {
        Owner = owner;
        Window = window;
        SelectedIndex = selectedIndex;
        Pages = pages;
        NewTabLocator = newTabLocator;
        DockLinkIdentity = dockLinkIdentity;
        PeerOwnerIdentity = peerOwnerIdentity;
        PeerOwnerAttachment = peerOwnerAttachment;
        PeerStructureRevision = peerStructureRevision;
    }
}

/// <summary>A page row from a committed TabView action snapshot.</summary>
public sealed record GubbTestTabActionPage(int Index, string Title, string? Id, bool HeaderEnabled,
    bool HeaderVisible, bool HeaderActionable, bool CloseEnabled, bool CloseVisible, bool CloseActionable)
{
    internal GubbTestTabPageLocator? Locator { get; init; }
}

/// <summary>An opaque page locator tied to one testing session, window and exact committed page/header pair.</summary>
public sealed class GubbTestTabPageLocator
{
    internal string ElementId { get; }
    internal string SessionIdentity { get; }
    internal string WindowId { get; }
    internal TestingTabActionTarget? Target { get; }
    internal TestingTabActionTarget? CloseTarget { get; }

    internal GubbTestTabPageLocator(string elementId, string sessionIdentity, string windowId,
        TestingTabActionTarget target, TestingTabActionTarget? closeTarget = null)
    {
        ElementId = elementId;
        SessionIdentity = sessionIdentity;
        WindowId = windowId;
        Target = target;
        CloseTarget = closeTarget;
    }
}

internal abstract partial class GubbTestSession
{
    private readonly string _tabActionSessionIdentity = Guid.NewGuid().ToString("N");

    internal Task<GubbTestTabActionSnapshot> ReadTabActionStateAsync(string id, string? dialogToken, object owner, CancellationToken token) =>
        StartValueActionAsync(new GubbTestStep("read TabView action state", clean(id)), async (attempt, deadline) =>
        {
            Update(attempt, step => step with { Phase = "observe committed TabView action state" });
            while (true)
            {
                TestingObservation observation = await ObserveAsync(new TestingRequest(id)
                {
                    TabActionProtocol = TestingProtocol.TabViewActionProtocolName
                }, attempt, deadline, allowUnsupported: true, allowAmbiguous: true, recordText: false,
                    dialogToken: dialogToken).ConfigureAwait(false);
                if (observation.TabActionProtocol != TestingProtocol.TabViewActionProtocolName)
                    throw new NotSupportedException("The application host does not support typed TabView action protocol 'gubb-tab-actions-v1'.");
                if (observation.Status == "not-ready")
                {
                    await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    continue;
                }
                if (observation.Status == "unsupported") throw new NotSupportedException(CleanNullable(observation.Detail) ?? "Typed TabView actions are unsupported.");
                if (observation.Status == "ambiguous") throw new InvalidOperationException(CleanNullable(observation.Detail) ?? "The TabView runtime ID is ambiguous.");
                if (observation.Status != "ok" || observation.Window is not { } window || observation.TabAction is not { } state)
                    throw new InvalidOperationException($"TabView action observation returned '{clean(observation.Status)}'. {CleanNullable(observation.Detail)}");
                GubbTestTabActionPage[] pages = state.Pages.Select(page =>
                {
                    bool headerActionable = page.Enabled && page.Visible && page.HeaderGeometry is not null;
                    TestingTabActionTarget? target = headerActionable
                        ? CreateTabActionTarget(state, page.Index, page.PageIdentity, page.PageAttachment,
                            page.HeaderIdentity, page.HeaderAttachment, "select", page.HeaderGeometry!) : null;
                    bool closeActionable = page.CloseEnabled && page.CloseVisible && page.CloseGeometry is not null;
                    TestingTabActionTarget? closeTarget = closeActionable
                        ? CreateTabActionTarget(state, page.Index, page.PageIdentity, page.PageAttachment,
                            page.CloseIdentity, page.CloseAttachment, "close", page.CloseGeometry!) : null;
                    return new GubbTestTabActionPage(page.Index, clean(page.Title), page.Id is null ? null : clean(page.Id),
                        page.Enabled, page.Visible, headerActionable, page.CloseEnabled, page.CloseVisible, closeActionable)
                    {
                        Locator = target is null && closeTarget is null ? null : new GubbTestTabPageLocator(id,
                            _tabActionSessionIdentity, window.Id, target ?? closeTarget!, closeTarget)
                    };
                }).ToArray();
                TestingTabActionButton? add = state.NewTabButton;
                TestingTabActionTarget? addTarget = add is { Enabled: true, Visible: true, Geometry: not null }
                    ? CreateTabActionTarget(state, -1, 0, 0, add.Identity, add.Attachment, "add", add.Geometry)
                    : null;
                GubbTestTabPageLocator? addLocator = addTarget is null ? null : new GubbTestTabPageLocator(id,
                    _tabActionSessionIdentity, window.Id, addTarget);
                return new GubbTestTabActionSnapshot(owner, window, state.SelectedIndex, Array.AsReadOnly(pages),
                    addLocator, state.DockLinkIdentity, state.PeerOwnerIdentity,
                    state.PeerOwnerAttachment, state.PeerStructureRevision);
            }
        }, token);

    internal Task ClickTabActionAsync(string id, string? dialogToken, GubbTestTabPageLocator locator,
        string action, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!string.Equals(locator.ElementId, id, StringComparison.Ordinal) || locator.SessionIdentity != _tabActionSessionIdentity ||
            WindowInfo?.Id is not { } windowId || locator.WindowId != windowId)
            throw new InvalidOperationException("The TabView page locator belongs to another test driver, element or window; no input was sent.");
        if (action is not ("select" or "close" or "add")) throw new ArgumentOutOfRangeException(nameof(action));
        TestingTabActionTarget? target = action switch
        {
            "close" => locator.CloseTarget,
            "select" => locator.Target,
            "add" => locator.Target,
            _ => null
        };
        if (target is null || target.Action != action)
            throw new InvalidOperationException("The TabView locator does not name the requested generated button; no input was sent.");
        return StartActionAsync(new GubbTestStep(action == "add" ? "request inline TabView add" : $"TabView {action}", clean(id)),
            async (attempt, deadline) => await ClickTabActionCoreAsync(id, dialogToken, target,
                locator.WindowId, attempt, deadline).ConfigureAwait(false), token);
    }

    internal Task TransferTabPageAsync(string sourceId, string destinationId, GubbTestTabPageLocator source,
        GubbTestTabPageLocator destination, bool abortAfterMove, CancellationToken token)
    {
        if (source.SessionIdentity != _tabActionSessionIdentity || destination.SessionIdentity != _tabActionSessionIdentity ||
            WindowInfo is not { } windowInfo || windowInfo.Id != source.WindowId || windowInfo.Id != destination.WindowId ||
            source.ElementId != sourceId || destination.ElementId != destinationId)
            throw new InvalidOperationException("The linked page locators do not belong to this exact test session, element pair and window; no input was sent.");
        return StartActionAsync(new GubbTestStep("transfer exact TabView page", clean(sourceId)),
            (attempt, deadline) => TransferTabPageCoreAsync(sourceId, destinationId, source, destination, abortAfterMove,
                attempt, deadline), token);
    }

    protected virtual Task ClickTabActionCoreAsync(string id, string? dialogToken, TestingTabActionTarget target,
        string windowId, ActionAttempt attempt, CancellationToken token) =>
        throw new NotSupportedException("Typed TabView input actions are supported only by the Win32 test driver.");

    protected virtual Task TransferTabPageCoreAsync(string sourceId, string destinationId,
        GubbTestTabPageLocator source, GubbTestTabPageLocator destination, bool abortAfterMove, ActionAttempt attempt,
        CancellationToken token) =>
        throw new NotSupportedException("Linked TabView transfer proof is supported only by the Win32 test driver.");

    private static TestingTabActionTarget CreateTabActionTarget(TestingTabActionState state, int index,
        long pageIdentity, long pageAttachment, long buttonIdentity, long buttonAttachment, string action,
        TestingTabActionGeometry geometry) => new(state.OwnerIdentity, state.OwnerAttachment,
            state.StructureRevision, index, pageIdentity, pageAttachment, buttonIdentity, buttonAttachment,
            action, geometry.HitX, geometry.HitY, geometry);
}
