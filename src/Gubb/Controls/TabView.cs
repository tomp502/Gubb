using System.Text.Json;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed class TabPageCloseRequestedEventArgs(UiElement page, int pageIndex) : EventArgs
{
    public UiElement Page { get; } = page;
    public int PageIndex { get; } = pageIndex;
}

public sealed class TabViewSelectionChangedEventArgs(UiElement? oldPage, UiElement? newPage) : EventArgs
{
    public UiElement? OldPage { get; } = oldPage;
    public UiElement? NewPage { get; } = newPage;
}

/// <summary>A provisional retained tab composition. Pages stay attached while hidden.</summary>
public sealed partial class TabView : UiElement
{
    internal enum HeaderRevealIntent { RevealOnly, RevealThenFocus }
    internal sealed record HeaderSelectionRequest(long Identity, TabView Owner, Button Header, int Index,
        long SelectionRevision, long OwnerAttachment, long HeaderAttachment, ControlCoordinator Coordinator, UiRoot Root, long RootAttachment,
        ControlCoordinator.TypeAheadAncestorStamp[] Ancestry,
        Control? PriorFocus, long PriorFocusAttachment, long KeyboardFocusRevision, bool KeyboardFocused,
        long InputRevision, int InputOwner, long InteractionGeneration, HeaderRevealIntent Intent, bool Ready);

    private UiElement? _headers;
    private UiElement? _headerStrip;
    private UiElement? _headerViewport;
    private Button? _previousHeader;
    private Button? _newTabButton;
    private Button? _nextHeader;
    private UiElement[]? _pages;
    private UiElement[]? _wrappers;
    private Button[]? _headersByPage;
    private Button[]? _closeButtonsByPage;
    private bool _showCloseButtons;
    private bool _showNewTabButton;
    private bool _allowReordering;
    private TabView? _linkedTransferPeer;
    private TabViewDockLink? _dockLink;
    private long _allowReorderingGeneration;
    private long _closeVisibilityGeneration;

    internal bool OwnsHeader(Button button) => !IsPageMutationInProgress && _headersByPage?.Contains(button) == true;
    internal long CloseVisibilityGeneration => _closeVisibilityGeneration;
    internal long AllowReorderingGeneration => _allowReorderingGeneration;
    internal bool TryGetClosePageIndex(Button button, out int index)
    {
        index = _closeButtonsByPage is null ? -1 : Array.FindIndex(_closeButtonsByPage, candidate => ReferenceEquals(candidate, button));
        return !_pageMutation && _showCloseButtons && index >= 0;
    }
    internal static bool TryGetCloseButtonOwner(Button button, out TabView owner, out int index)
    {
        if (!button.IsDisposed && button.Parent is UiElement { IsDisposed: false } row &&
            row.Parent is UiElement { IsDisposed: false } viewport && viewport.Parent is UiElement { IsDisposed: false } strip &&
            strip.Parent is TabView { IsDisposed: false } tabs && ReferenceEquals(row, tabs._headers) &&
            tabs.TryGetHeaderViewport(viewport, out _) && tabs.TryGetClosePageIndex(button, out index) &&
            ReferenceEquals(button, tabs._closeButtonsByPage![index]))
        { owner = tabs; return true; }
        owner = null!; index = -1; return false;
    }
    internal static bool TryGetOwnedPageWrapper(UiElement element, out TabView owner)
    {
        if (!element.IsDisposed && element.Parent is TabView tabs && !tabs.IsDisposed &&
            tabs._loadingPhase == LoadingPhase.Ready && !tabs.IsPageMutationInProgress &&
            tabs._wrappers is { } wrappers && tabs._pages is { } pages && wrappers.Length == pages.Length)
        {
            int index = Array.FindIndex(wrappers, wrapper => ReferenceEquals(wrapper, element));
            if (index >= 0 && ReferenceEquals(element.Parent, tabs) && element.InternalChildren.Count == 1 &&
                ReferenceEquals(element.InternalChildren[0], pages[index]) && ReferenceEquals(pages[index].Parent, element) &&
                !pages[index].IsDisposed)
            { owner = tabs; return true; }
        }
        owner = null!;
        return false;
    }
    internal bool TryGetHeaderViewport(UiElement element, out UiElement viewport)
    {
        if (!IsPageMutationInProgress && !IsDisposed && _headerViewport is { IsDisposed: false } candidate && ReferenceEquals(element, candidate) &&
            _headerStrip is { IsDisposed: false } && _headers is { IsDisposed: false } &&
            ReferenceEquals(candidate.Parent, _headerStrip) && ReferenceEquals(_headerStrip?.Parent, this) &&
            ReferenceEquals(_headers?.Parent, candidate))
        { viewport = candidate; return true; }
        viewport = null!;
        return false;
    }
    internal bool TryGetOwnedHeaderLayoutParts(UiElement candidate, out UiElement strip, out UiElement viewport,
        out UiElement row, out Button previous, out Button newTab, out Button next)
    {
        strip = viewport = row = null!;
        previous = newTab = next = null!;
        if (IsPageMutationInProgress || IsDisposed || _headerStrip is not { IsDisposed: false } ownedStrip ||
            _headerViewport is not { IsDisposed: false } ownedViewport || _headers is not { IsDisposed: false } ownedRow ||
            _previousHeader is not { IsDisposed: false } ownedPrevious || _newTabButton is not { IsDisposed: false } ownedNewTab ||
            _nextHeader is not { IsDisposed: false } ownedNext ||
            !ReferenceEquals(candidate, ownedStrip) && !ReferenceEquals(candidate, ownedViewport) ||
            !ReferenceEquals(ownedStrip.Parent, this) || !ReferenceEquals(ownedViewport.Parent, ownedStrip) ||
            !ReferenceEquals(ownedRow.Parent, ownedViewport) || !ReferenceEquals(ownedPrevious.Parent, ownedStrip) ||
            !ReferenceEquals(ownedNewTab.Parent, ownedStrip) || !ReferenceEquals(ownedNext.Parent, ownedStrip) || ownedStrip.InternalChildren.Count != 4 ||
            !ReferenceEquals(ownedStrip.InternalChildren[0], ownedPrevious) ||
            !ReferenceEquals(ownedStrip.InternalChildren[1], ownedViewport) ||
            !ReferenceEquals(ownedStrip.InternalChildren[2], ownedNewTab) ||
            !ReferenceEquals(ownedStrip.InternalChildren[3], ownedNext) ||
            !ownedViewport.InternalChildren.SequenceEqual([ownedRow], ReferenceEqualityComparer.Instance) ||
            _headersByPage is null || _closeButtonsByPage is null || _wrappers is null || _pages is null ||
            _headersByPage.Length != _wrappers.Length || _closeButtonsByPage.Length != _pages.Length || _wrappers.Length != _pages.Length ||
            !ownedRow.InternalChildren.SequenceEqual(ComposeHeaderChildren(_headersByPage, _closeButtonsByPage), ReferenceEqualityComparer.Instance) ||
            _headersByPage.Any(header => header.IsDisposed || !ReferenceEquals(header.Parent, ownedRow)) ||
            _closeButtonsByPage.Any(button => button.IsDisposed || !ReferenceEquals(button.Parent, ownedRow)) ||
            _wrappers.Where((wrapper, index) => wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this) ||
                wrapper.InternalChildren.Count != 1 || !ReferenceEquals(wrapper.InternalChildren[0], _pages[index]) ||
                !ReferenceEquals(_pages[index].Parent, wrapper)).Any())
            return false;
        strip = ownedStrip; viewport = ownedViewport; row = ownedRow;
        previous = ownedPrevious; newTab = ownedNewTab; next = ownedNext;
        return true;
    }
    internal bool IsHeaderStripButton(Button button) =>
        ReferenceEquals(button, _previousHeader) || ReferenceEquals(button, _nextHeader);
    internal bool OwnsHeaderStripButton(Button button) => !IsPageMutationInProgress && !IsDisposed && !button.IsDisposed && IsHeaderStripButton(button) &&
        _headerStrip is { IsDisposed: false } strip && _headerViewport is { IsDisposed: false } viewport &&
        _headers is { IsDisposed: false } headers && ReferenceEquals(button.Parent, strip) &&
        ReferenceEquals(strip.Parent, this) && ReferenceEquals(headers.Parent, viewport) && ReferenceEquals(viewport.Parent, strip);
    internal static bool TryGetOwnedOverflowButton(Button button, out TabView owner)
    {
        if (!button.IsDisposed && button.Parent is UiElement strip && strip.Parent is TabView tabs && !tabs.IsDisposed && !tabs.IsPageMutationInProgress &&
            ReferenceEquals(tabs._headerStrip, strip) &&
            (ReferenceEquals(button, tabs._previousHeader) || ReferenceEquals(button, tabs._newTabButton) || ReferenceEquals(button, tabs._nextHeader)) &&
            !strip.IsDisposed && ReferenceEquals(strip.Parent, tabs))
        { owner = tabs; return true; }
        owner = null!; return false;
    }
    internal UiElement? HeaderViewport => _headerViewport;
    internal UiElement? HeaderStrip => _headerStrip;
    internal TabViewDockLink? DockLink => _dockLink;
    private int _selectedIndex;
    private UiElement? _committedSelectedPage;
    private long _selectionRevision;
    private long _structureRevision;
    private LoadingPhase _loadingPhase;
    private string[]? _stagedTitles;
    private double? _stagedSelectedIndex;
    private bool? _stagedShowCloseButtons;
    private bool? _stagedAllowReordering;
    private bool _titlesStaged;
    private bool _selectedIndexStaged;
    private HeaderSelectionRequest? _pendingHeaderReveal;
    private long _selectionRequestIdentity;
    private ControlCoordinator? _selectionCoordinator;
    private UiRoot? _selectionRoot;
    private object? _selectionBinding;
    private EventHandler<TabViewSelectionChangedEventArgs>? _selectionChanged;

    private enum LoadingPhase { Ready, Pending, Initialising }

    public TabView(IEnumerable<(string Title, UiElement Page)> pages)
    {
        var items = ValidatePages(pages);
        _loadingPhase = LoadingPhase.Initialising;
        Build(items.Select(item => item.Title).ToArray(), items.Select(item => item.Page).ToArray(), items.Length == 0 ? -1 : 0);
        _loadingPhase = LoadingPhase.Ready;
    }

    private TabView(bool pending) => _loadingPhase = pending ? LoadingPhase.Pending : LoadingPhase.Ready;

    internal static TabView CreateForCompiledLoading() => new(pending: true);

    internal void SetCompiledPageTitles(string json)
    {
        VerifyPending();
        if (_titlesStaged) throw new InvalidOperationException("TabView page titles were already staged.");
        _stagedTitles = ParseCompiledPageTitles(json);
        _titlesStaged = true;
    }

    internal void SetCompiledSelectedIndex(double value)
    {
        VerifyPending();
        if (_selectedIndexStaged) throw new InvalidOperationException("TabView selected index was already staged.");
        if (!double.IsFinite(value) || value < 0 || value > int.MaxValue || Math.Truncate(value) != value)
            throw new InvalidDataException("A TabView selected index must be a non-negative Int32.");
        _stagedSelectedIndex = value;
        _selectedIndexStaged = true;
    }

    internal void SetCompiledShowCloseButtons(bool value)
    {
        VerifyPending();
        if (_stagedShowCloseButtons.HasValue) throw new InvalidOperationException("TabView close button visibility was already staged.");
        _stagedShowCloseButtons = value;
    }

    internal void SetCompiledAllowReordering(bool value)
    {
        VerifyPending();
        if (_stagedAllowReordering.HasValue) throw new InvalidOperationException("TabView drag reordering was already staged.");
        _stagedAllowReordering = value;
    }

    internal bool IsPendingCompiledLoad => _loadingPhase == LoadingPhase.Pending;

    internal bool StagedMetadataMatches(string json, double? selectedIndex, bool? showCloseButtons, bool? allowReordering)
    {
        if (!IsPendingCompiledLoad || !_titlesStaged || _stagedTitles is null ||
            !_stagedTitles.SequenceEqual(ParseCompiledPageTitles(json), StringComparer.Ordinal)) return false;
        return _selectedIndexStaged == selectedIndex.HasValue && _stagedSelectedIndex == selectedIndex &&
            _stagedShowCloseButtons == showCloseButtons && _stagedAllowReordering == allowReordering;
    }

    internal void InitializeFromCompiled(IReadOnlyList<UiElement> pages)
    {
        VerifyPending();
        _loadingPhase = LoadingPhase.Initialising;
        var titles = _stagedTitles ?? throw new InvalidOperationException("TabView page titles were not staged.");
        if (pages.Count != titles.Length) throw new InvalidDataException("TabView page title and child counts differ.");
        var validated = ValidatePages(pages.Select((page, index) => (titles[index], page)));
        if (validated.Length == 0 && _selectedIndexStaged)
            throw new InvalidDataException("An empty TabView cannot have an authored selected index.");
        int selectedIndex = validated.Length == 0 ? -1 : checked((int)(_stagedSelectedIndex ?? 0));
        if (validated.Length != 0 && (uint)selectedIndex >= (uint)validated.Length)
            throw new InvalidDataException("The TabView selected index is outside its page range.");
        Build(titles, validated.Select(item => item.Page).ToArray(), selectedIndex);
        _loadingPhase = LoadingPhase.Ready;
        if (_stagedShowCloseButtons is bool showCloseButtons) ShowCloseButtons = showCloseButtons;
        if (_stagedAllowReordering is bool allowReordering) AllowReordering = allowReordering;
    }

    public int PageCount { get { EnsureReady(); VerifyOwnerThread(); return _pages!.Length; } }
    public UiElement GetPage(int index) { EnsureReady(); VerifyOwnerThread(); return _pages![index]; }
    /// <summary>Updates the caption for an owned page without replacing its generated header.</summary>
    public bool TrySetPageTitle(UiElement page, string title)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A tab title cannot be blank.", nameof(title));
        int index = Array.FindIndex(_pages!, candidate => ReferenceEquals(candidate, page));
        if (index < 0) return false;
        ValidateCurrentStructure();
        Button header = _headersByPage![index];
        if (string.Equals(header.Caption, title, StringComparison.Ordinal)) return true;
        header.Caption = title;
        return true;
    }
    public LocalStyle HeaderRowStyle { get { EnsureReady(); VerifyOwnerThread(); return _headers!.LocalStyle; } }
    public LocalStyle GetHeaderStyle(int index) { EnsureReady(); VerifyOwnerThread(); return _headersByPage![index].LocalStyle; }
    public LocalStyle GetPageContainerStyle(int index) { EnsureReady(); VerifyOwnerThread(); return _wrappers![index].LocalStyle; }
    public int SelectedIndex
    {
        get { EnsureReady(); VerifyOwnerThread(); return _selectedIndex; }
        set
        {
            ApplySelectedIndex(value, HeaderRevealIntent.RevealOnly);
        }
    }

    /// <summary>Gets or sets whether each page header has an app-owned close request button.</summary>
    public bool ShowCloseButtons
    {
        get { EnsureReady(); VerifyOwnerThread(); return _showCloseButtons; }
        set
        {
            EnsureReady(); VerifyOwnerThread();
            if (_pageMutation) throw new InvalidOperationException("Close buttons cannot change during a page mutation.");
            if (_showCloseButtons == value) return;
            ValidateCurrentStructure();
            _showCloseButtons = value;
            _closeVisibilityGeneration = checked(_closeVisibilityGeneration + 1);
            ApplyStructuralStyles();
        }
    }

    /// <summary>Gets or sets whether the tab strip shows an app-owned new-tab request button. Defaults to false.</summary>
    public bool ShowNewTabButton
    {
        get { EnsureReady(); VerifyOwnerThread(); return _showNewTabButton; }
        set
        {
            EnsureReady(); VerifyOwnerThread();
            if (_pageMutation) throw new InvalidOperationException("The new-tab button cannot change during a page mutation.");
            if (_showNewTabButton == value) return;
            ValidateCurrentStructure();
            _showNewTabButton = value;
            _newTabButton!.IsTabStop = value;
            _newTabButton.LocalStyle.Set(LayoutProperties.Display, value ? LayoutDisplay.Block : LayoutDisplay.None);
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Raised when the app-owned new-tab button is activated. The TabView does not add a page.</summary>
    public event EventHandler? NewTabRequested;

    /// <summary>Gets or sets whether visible page titles can be reordered by dragging. Defaults to false.</summary>
    public bool AllowReordering
    {
        get { EnsureReady(); VerifyOwnerThread(); return _allowReordering; }
        set
        {
            EnsureReady(); VerifyOwnerThread();
            if (_allowReordering == value) return;
            _allowReordering = value;
            _allowReorderingGeneration = checked(_allowReorderingGeneration + 1);
            NotifyChanged(UiChangeKind.State);
        }
    }

    internal static TabViewDockLink CreateDockLink(TabView first, TabView second, ControlCoordinator coordinator, UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(root);
        first.EnsureReady(); first.VerifyOwnerThread();
        second.EnsureReady(); second.VerifyOwnerThread();
        if (ReferenceEquals(first, second)) throw new ArgumentException("A TabView cannot be linked to itself.", nameof(second));
        if (first._dockLink is not null || second._dockLink is not null)
            throw new InvalidOperationException("A TabView can belong to only one live dock link.");
        if (first.IsDisposed || second.IsDisposed || first.IsDetaching || second.IsDetaching ||
            first.IsInDisposeDrain || second.IsInDisposeDrain || first.HasDetachingSubtree() || second.HasDetachingSubtree())
            throw new InvalidOperationException("A dock link requires TabViews that are not being retired.");
        if (!ReferenceEquals(first._selectionCoordinator, coordinator) || !ReferenceEquals(second._selectionCoordinator, coordinator) ||
            !ReferenceEquals(first._selectionRoot, root) || !ReferenceEquals(second._selectionRoot, root) ||
            first.OwnerThreadId != Environment.CurrentManagedThreadId || second.OwnerThreadId != Environment.CurrentManagedThreadId ||
            !UiNode.ShareAttachedInstanceScope(first, second))
            throw new InvalidOperationException("A dock link requires attached TabViews in the same ordinary window and instance scope.");
        if (!coordinator.AreTabViewDockEndpointsEligible(first, second))
            throw new InvalidOperationException("A dock link requires enabled TabViews outside disabled ancestor branches.");
        var link = new TabViewDockLink(first, second, coordinator, Environment.CurrentManagedThreadId);
        first._dockLink = second._dockLink = link;
        first._linkedTransferPeer = second;
        second._linkedTransferPeer = first;
        return link;
    }

    internal void RetireDockLinkForDetachment()
    {
        _dockLink?.RetireFromEndpoint(this);
    }

    internal bool IsLinkedPage(UiElement page, out int index)
    {
        index = _pages is null ? -1 : Array.FindIndex(_pages, candidate => ReferenceEquals(candidate, page));
        return index >= 0;
    }

    internal bool CanTransferPageTo(TabView destination, UiElement page, out int index)
    {
        index = -1;
        if (ReferenceEquals(this, destination) || _loadingPhase != LoadingPhase.Ready || destination._loadingPhase != LoadingPhase.Ready ||
            IsDisposed || IsDetaching || IsInDisposeDrain || HasDetachingSubtree() || HasDisposeDrainSubtree() ||
            destination.IsDisposed || destination.IsDetaching || destination.IsInDisposeDrain ||
            destination.HasDetachingSubtree() || destination.HasDisposeDrainSubtree() ||
            !IsLinkedPage(page, out index)) return false;
        UiElement wrapper = _wrappers![index];
        if (wrapper.IsDisposed || wrapper.IsDetaching || wrapper.IsInDisposeDrain || wrapper.HasDisposeDrainSubtree() ||
            page.IsDisposed || page.IsInDisposeDrain || page.HasDisposeDrainSubtree() ||
            !ReferenceEquals(wrapper.Parent, this) || wrapper.InternalChildren.Count != 1 ||
            !ReferenceEquals(wrapper.InternalChildren[0], page) || !ReferenceEquals(page.Parent, wrapper) ||
            !UiNode.ShareAttachedInstanceScope(this, destination)) return false;
        for (UiNode? current = destination; current is not null; current = current.Parent)
            if (ReferenceEquals(current, wrapper)) return false;
        return true;
    }

    internal void ClearDockLink(TabViewDockLink link)
    {
        if (!ReferenceEquals(_dockLink, link)) return;
        _dockLink = null;
        _linkedTransferPeer = null;
    }

    internal bool IsLinkedTransferPeer(TabView candidate) => !IsDisposed &&
        ReferenceEquals(_linkedTransferPeer, candidate) && !candidate.IsDisposed && ReferenceEquals(candidate._linkedTransferPeer, this);
    internal TabView? LinkedTransferPeer => _linkedTransferPeer;
    internal bool IsLinkedTransferPairAttached(TabView candidate) => IsLinkedTransferPeer(candidate) &&
        OwnerThreadId.HasValue && OwnerThreadId == candidate.OwnerThreadId && OwnerThreadId == Environment.CurrentManagedThreadId &&
        _selectionCoordinator is not null && ReferenceEquals(_selectionCoordinator, candidate._selectionCoordinator) &&
        _selectionRoot is not null && ReferenceEquals(_selectionRoot, candidate._selectionRoot);

    /// <summary>Raised when an app-owned close button is activated. The page remains attached unless the handler removes it.</summary>
    public event EventHandler<TabPageCloseRequestedEventArgs>? PageCloseRequested;

    /// <summary>Raised after the selected page changes and its visibility and reveal intent are committed.</summary>
    public event EventHandler<TabViewSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    internal IReadOnlyList<Button> Headers { get { EnsureReady(); return _headersByPage!; } }
    internal UiElement HeaderRow { get { EnsureReady(); return _headers!; } }
    internal UiElement? SelectedPage { get { EnsureReady(); return _selectedIndex < 0 ? null : _pages![_selectedIndex]; } }
    internal UiElement? CommittedSelectedPage => _committedSelectedPage;
    internal bool TryGetSelectedHeaderParts(out UiElement? page, out Button? header, out Button? closeButton)
    {
        page = SelectedPage;
        header = closeButton = null;
        if (_pageMutation || page is null || _selectedIndex < 0 || _headersByPage is null || _closeButtonsByPage is null) return false;
        header = _headersByPage[_selectedIndex];
        closeButton = _showCloseButtons ? _closeButtonsByPage[_selectedIndex] : null;
        return !header.IsDisposed && (closeButton is null || !closeButton.IsDisposed);
    }
    internal Button? PreviousHeaderButton => _previousHeader;
    internal Button? NextHeaderButton => _nextHeader;
    internal HeaderSelectionRequest? PendingHeaderReveal => _pendingHeaderReveal;
    internal long SelectionRequestIdentity => _selectionRequestIdentity;
    internal bool IsHeaderSelectionRequestCurrent(long identity) => _selectionRequestIdentity == identity;
    internal bool TakeHeaderSelectionRequest(long identity)
    {
        if (_pendingHeaderReveal?.Identity != identity) return false;
        _pendingHeaderReveal = null;
        return true;
    }
    internal void RetireHeaderSelectionRequest()
    {
        _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
        _pendingHeaderReveal = null;
    }
    internal void BindSelectionCoordinator(object binding, ControlCoordinator coordinator, UiRoot root)
    {
        if (_selectionBinding is not null && !ReferenceEquals(_selectionBinding, binding))
            throw new InvalidOperationException("The TabView is already bound to another control coordinator.");
        _selectionBinding = binding;
        _selectionCoordinator = coordinator;
        _selectionRoot = root;
    }
    internal void UnbindSelectionCoordinator(object binding)
    {
        if (!ReferenceEquals(_selectionBinding, binding)) return;
        _selectionBinding = null;
        _selectionCoordinator = null;
        _selectionRoot = null;
        RetireHeaderSelectionRequest();
    }
    internal long SelectFromKeyboard(int index) => ApplySelectedIndex(index, HeaderRevealIntent.RevealThenFocus);
    internal void SetHeaderStripButtonEnabled(Button? button, bool enabled)
    {
        if (button is not null && OwnsHeaderStripButton(button) && !button.IsDisposed && button.IsEnabled != enabled)
            button.IsEnabled = enabled;
    }
    internal bool ScrollHeaderStrip(Button button, bool forward, double viewportWidth)
    {
        if (IsDisposed || button.IsDisposed || _loadingPhase != LoadingPhase.Ready || !OwnsHeaderStripButton(button) ||
            !double.IsFinite(viewportWidth) || viewportWidth <= 0) return false;
        _headerViewport!.ScrollBy(forward ? viewportWidth : -viewportWidth, 0);
        return true;
    }
    internal long SelectionRevision { get { EnsureReady(); VerifyOwnerThread(); return _selectionRevision; } }
    internal long StructureRevision { get { EnsureReady(); VerifyOwnerThread(); return _structureRevision; } }
    internal bool IsPageMutationInProgress => _pageMutation;
    internal UiElement PageWrapper(int index) { EnsureReady(); return _wrappers![index]; }
    internal bool TryGetHeaderIndex(Control control, out int index)
    {
        EnsureReady();
        if (_pageMutation) { index = -1; return false; }
        for (int i = 0; i < _headersByPage!.Length; i++)
            if (ReferenceEquals(_headersByPage[i], control)) { index = i; return true; }
        index = -1;
        return false;
    }
    internal static bool TryGetOwnedHeaderIndex(UiElement element, out TabView owner, out int index)
    {
        if (element is Button { IsDisposed: false } header && header.Parent is UiElement { IsDisposed: false } headerRow &&
            headerRow.Parent is UiElement { IsDisposed: false } viewport && viewport.Parent is UiElement { IsDisposed: false } strip &&
            strip.Parent is TabView { IsDisposed: false } tabs && tabs._loadingPhase == LoadingPhase.Ready && ReferenceEquals(headerRow, tabs._headers) &&
            tabs.TryGetHeaderViewport(viewport, out _) && tabs.TryGetHeaderIndex(header, out index))
        {
            owner = tabs;
            return true;
        }
        owner = null!;
        index = -1;
        return false;
    }
    internal bool OwnsPage(UiNode node, int index)
    {
        EnsureReady();
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, _wrappers![index])) return true;
        return false;
    }

    public void InsertPage(int index, string title, UiElement page)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A tab title cannot be blank.", nameof(title));
        ArgumentNullException.ThrowIfNull(page);
        ValidateNewPage(page);
        if ((uint)index > (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(index));
        ValidateCurrentStructure();
        Button[] currentHeaders = _headersByPage!;
        Button[] currentCloseButtons = _closeButtonsByPage!;
        UiElement[] currentWrappers = _wrappers!;
        UiElement[] currentPages = _pages!;
        UiElement? oldSelectedPage = _committedSelectedPage;
        long committedSelectionRevision = -1;
        long committedStructureRevision = -1;
        long intendedAttachment = AttachmentVersion;
        List<Exception>? errors = null;
        bool failedBeforeAttach = false;
        MutatePageStructure(() =>
        {
            var header = CreateHeader(title);
            var closeButton = CreateCloseButton();
            closeButton.IsTabStop = _showCloseButtons;
            closeButton.LocalStyle.Set(LayoutProperties.Display, _showCloseButtons ? LayoutDisplay.Block : LayoutDisplay.None);
            var wrapper = CreatePageWrapper(false);
            wrapper.Add(page);
            Button[] headers = currentHeaders.Take(index).Append(header).Concat(currentHeaders.Skip(index)).ToArray();
            Button[] closeButtons = currentCloseButtons.Take(index).Append(closeButton).Concat(currentCloseButtons.Skip(index)).ToArray();
            UiElement[] wrappers = currentWrappers.Take(index).Append(wrapper).Concat(currentWrappers.Skip(index)).ToArray();
            UiElement[] pages = currentPages.Take(index).Append(page).Concat(currentPages.Skip(index)).ToArray();
            Button[] oldHeaders = currentHeaders; UiElement[] oldWrappers = currentWrappers; UiElement[] oldPages = currentPages;
            int oldSelected = _selectedIndex;
            bool wasEmpty = oldSelected < 0;
            int selected = wasEmpty ? 0 : oldSelected >= index ? oldSelected + 1 : oldSelected;
            PublishStructure(pages, wrappers, headers, closeButtons, selected);
            committedSelectionRevision = _selectionRevision;
            committedStructureRevision = _structureRevision;
            try { _headers!.Insert(index * 2, header); } catch (Exception error) { (errors ??= []).Add(error); }
            try { _headers!.Insert(index * 2 + 1, closeButton); } catch (Exception error) { (errors ??= []).Add(error); }
            try { InsertWrapper(index, wrapper); } catch (Exception error) { (errors ??= []).Add(error); }
            bool physicallyComplete = !IsDisposed && !header.IsDisposed && !closeButton.IsDisposed && !wrapper.IsDisposed && !page.IsDisposed &&
                ReferenceEquals(header.Parent, _headers) && ReferenceEquals(closeButton.Parent, _headers) && ReferenceEquals(wrapper.Parent, this) && ReferenceEquals(page.Parent, wrapper);
            if (!physicallyComplete)
            {
                failedBeforeAttach = true;
                (errors ??= []).Add(new InvalidOperationException("The page could not be attached to the TabView."));
                try { if (!wrapper.IsDisposed && !page.IsDisposed && ReferenceEquals(page.Parent, wrapper)) wrapper.Remove(page); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!IsDisposed && !wrapper.IsDisposed && ReferenceEquals(wrapper.Parent, this)) Remove(wrapper); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!IsDisposed && _headers is { IsDisposed: false } row && !header.IsDisposed && ReferenceEquals(header.Parent, row)) row.Remove(header); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!IsDisposed && _headers is { IsDisposed: false } row && !closeButton.IsDisposed && ReferenceEquals(closeButton.Parent, row)) row.Remove(closeButton); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (IsDisposableGeneratedHeader(header)) header.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (IsDisposableGeneratedHeader(closeButton)) closeButton.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!wrapper.IsDisposed && wrapper.Parent is null && wrapper.InternalChildren.Count == 0) wrapper.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
                bool restored = !IsDisposed && (header.IsDisposed || !ReferenceEquals(header.Parent, _headers)) &&
                    (closeButton.IsDisposed || !ReferenceEquals(closeButton.Parent, _headers)) &&
                    (wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this)) &&
                    (wrapper.IsDisposed || wrapper.InternalChildren.Count == 0) &&
                    _headers is { IsDisposed: false } ownedRow && ownedRow.InternalChildren.SequenceEqual(ComposeHeaderChildren(oldHeaders, currentCloseButtons), ReferenceEqualityComparer.Instance) &&
                    InternalChildren.Skip(1).SequenceEqual(oldWrappers, ReferenceEqualityComparer.Instance) &&
                    OldPageTopologyCurrent(oldPages, oldWrappers);
                if (restored)
                    PublishStructure(oldPages, oldWrappers, oldHeaders, currentCloseButtons, oldSelected);
                else RetireUncommittablePageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment);
                committedSelectionRevision = -1;
                return;
            }
            _pageMutation = false;
            HeaderSelectionRequest? revealRequest = null;
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { revealRequest = CaptureStructuralReveal(committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { CompleteStructuralReveal(revealRequest, committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
        });
        CommitPageMutation(oldSelectedPage, committedSelectionRevision, committedStructureRevision,
            intendedAttachment, ref errors);
        ThrowCollected(errors, failedBeforeAttach
            ? "Tab page insertion failed before the new page was attached."
            : "Tab page insertion completed with callback errors.");
    }

    internal void ReorderPage(int oldIndex, int newIndex)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        if ((uint)oldIndex >= (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(oldIndex));
        if ((uint)newIndex >= (uint)_pages.Length) throw new ArgumentOutOfRangeException(nameof(newIndex));
        if (oldIndex == newIndex) return;
        ValidateCurrentStructure();

        UiElement[] pages = MoveItem(_pages, oldIndex, newIndex);
        UiElement[] wrappers = MoveItem(_wrappers!, oldIndex, newIndex);
        Button[] headers = MoveItem(_headersByPage!, oldIndex, newIndex);
        Button[] closeButtons = MoveItem(_closeButtonsByPage!, oldIndex, newIndex);
        UiNode[] pageChildren = new UiNode[_wrappers!.Length + 1];
        pageChildren[0] = _headerStrip!;
        for (int i = 0; i < _wrappers.Length; i++) pageChildren[i + 1] = _wrappers[i];
        UiNode[] reorderedPageChildren = MoveItem(pageChildren, oldIndex + 1, newIndex + 1);
        UiNode[] headerChildren = ComposeHeaderChildren(_headersByPage!, _closeButtonsByPage!).Cast<UiNode>().ToArray();
        UiNode[] reorderedHeaderChildren = MoveItems(headerChildren, oldIndex * 2, newIndex * 2, 2);
        UiElement? selectedPage = _selectedIndex < 0 ? null : _pages[_selectedIndex];
        int selected = selectedPage is null ? -1 : Array.FindIndex(pages, page => ReferenceEquals(page, selectedPage));

        long nextSelectionRevision = checked(_selectionRevision + 1);
        long nextStructureRevision = checked(_structureRevision + 1);
        long nextRequestIdentity = checked(_selectionRequestIdentity + 1);
        List<Exception>? errors = null;
        _pageMutation = true;
        try
        {
            try
            {
                UiNode.CommitChildPermutationBatch(this, reorderedPageChildren, _headers!, reorderedHeaderChildren, () =>
                {
                    _pages = pages;
                    _wrappers = wrappers;
                    _headersByPage = headers;
                    _closeButtonsByPage = closeButtons;
                    _selectedIndex = selected;
                    _selectionRevision = nextSelectionRevision;
                    _structureRevision = nextStructureRevision;
                    _selectionRequestIdentity = nextRequestIdentity;
                    _pendingHeaderReveal = null;
                });
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        finally { _pageMutation = false; }

        ThrowCollected(errors, "Tab page reorder completed with callback errors.");
    }

    internal void TransferPageTo(TabView destination, int sourceIndex)
    {
        EnsureReady(); VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(destination);
        destination.EnsureReady(); destination.VerifyOwnerThread();
        if (ReferenceEquals(this, destination)) throw new ArgumentException("A page transfer needs two different TabViews.", nameof(destination));
        if (_pageMutation || destination._pageMutation) throw new InvalidOperationException("A TabView page mutation is already in progress.");
        if ((uint)sourceIndex >= (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        if (!OwnerThreadId.HasValue || OwnerThreadId != destination.OwnerThreadId || OwnerThreadId != Environment.CurrentManagedThreadId ||
            !ReferenceEquals(_selectionCoordinator, destination._selectionCoordinator) || _selectionCoordinator is null ||
            !ReferenceEquals(_selectionRoot, destination._selectionRoot) || _selectionRoot is null)
            throw new InvalidOperationException("A page transfer requires two TabViews in the same attached UI root and thread.");
        if (IsDisposed || destination.IsDisposed || IsDetaching || destination.IsDetaching || IsInDisposeDrain || destination.IsInDisposeDrain ||
            HasDetachingSubtree() || destination.HasDetachingSubtree() || HasDisposeDrainSubtree() || destination.HasDisposeDrainSubtree())
            throw new InvalidOperationException("A page transfer cannot run while either TabView is being retired.");
        if (_selectionCoordinator.HasActiveTabPageTransferGesture(this, destination))
            throw new InvalidOperationException("Finish the active gesture in either TabView before transferring a page.");

        ValidateCurrentStructure();
        destination.ValidateCurrentStructure();
        UiElement page = _pages[sourceIndex];
        UiElement wrapper = _wrappers![sourceIndex];
        Button header = _headersByPage![sourceIndex];
        Button closeButton = _closeButtonsByPage![sourceIndex];
        if (page.IsDisposed || wrapper.IsDisposed || header.IsDisposed || closeButton.IsDisposed ||
            page.IsInDisposeDrain || page.HasDisposeDrainSubtree() || wrapper.IsInDisposeDrain || header.IsInDisposeDrain || closeButton.IsInDisposeDrain ||
            !ReferenceEquals(page.Parent, wrapper) || !ReferenceEquals(wrapper.Parent, this) ||
            !ReferenceEquals(header.Parent, _headers) || !ReferenceEquals(closeButton.Parent, _headers))
            throw new InvalidOperationException("The page and its generated header pair must still belong to the source TabView.");

        UiElement? oldSourcePage = _committedSelectedPage;
        UiElement? oldDestinationPage = destination._committedSelectedPage;
        UiElement[] sourcePages = _pages.Where((_, index) => index != sourceIndex).ToArray();
        UiElement[] sourceWrappers = _wrappers.Where((_, index) => index != sourceIndex).ToArray();
        Button[] sourceHeaders = _headersByPage.Where((_, index) => index != sourceIndex).ToArray();
        Button[] sourceCloseButtons = _closeButtonsByPage.Where((_, index) => index != sourceIndex).ToArray();
        UiElement[] destinationPages = [.. destination._pages!, page];
        UiElement[] destinationWrappers = [.. destination._wrappers!, wrapper];
        Button[] destinationHeaders = [.. destination._headersByPage!, header];
        Button[] destinationCloseButtons = [.. destination._closeButtonsByPage!, closeButton];

        int sourceSelected = sourcePages.Length == 0 ? -1 : _selectedIndex > sourceIndex ? _selectedIndex - 1 :
            _selectedIndex == sourceIndex ? Math.Min(sourceIndex, sourcePages.Length - 1) : _selectedIndex;
        int destinationSelected = destinationPages.Length - 1;
        UiElement? nextSourcePage = sourceSelected < 0 ? null : sourcePages[sourceSelected];
        UiElement? nextDestinationPage = page;
        UiNode[] sourceTabChildren = InternalChildren.Where(node => !ReferenceEquals(node, wrapper)).ToArray();
        UiNode[] sourceHeaderChildren = _headers!.InternalChildren.Where(node => !ReferenceEquals(node, header) && !ReferenceEquals(node, closeButton)).ToArray();
        UiNode[] destinationTabChildren = [.. destination.InternalChildren, wrapper];
        UiNode[] destinationHeaderChildren = [.. destination._headers!.InternalChildren, header, closeButton];
        UiNode[] deferredStyleNodes = [.. sourceWrappers, .. destinationWrappers, .. sourceHeaders, .. destinationHeaders,
            .. sourceCloseButtons, .. destinationCloseButtons];
        long sourceSelectionRevision = checked(_selectionRevision + 1);
        long destinationSelectionRevision = checked(destination._selectionRevision + 1);
        long sourceStructureRevision = checked(_structureRevision + 1);
        long destinationStructureRevision = checked(destination._structureRevision + 1);
        long sourceAttachment = AttachmentVersion;
        long destinationAttachment = destination.AttachmentVersion;
        long sourceRequestIdentity = checked(_selectionRequestIdentity + 1);
        long destinationRequestIdentity = checked(destination._selectionRequestIdentity + 1);

        List<Exception>? errors = null;
        _pageMutation = true;
        destination._pageMutation = true;
        HeaderSelectionRequest? sourceReveal = null;
        HeaderSelectionRequest? destinationReveal = null;
        try
        {
            UiNode.CommitRetainedTabPageTransferBatch(this, sourceTabChildren, _headers, sourceHeaderChildren,
                destination, destinationTabChildren, destination._headers!, destinationHeaderChildren,
                wrapper, header, closeButton, deferredStyleNodes, () =>
                {
                    _pages = sourcePages; _wrappers = sourceWrappers; _headersByPage = sourceHeaders; _closeButtonsByPage = sourceCloseButtons;
                    _selectedIndex = sourceSelected; _committedSelectedPage = nextSourcePage;
                    _selectionRevision = sourceSelectionRevision; _structureRevision = sourceStructureRevision;
                    _selectionRequestIdentity = sourceRequestIdentity; _pendingHeaderReveal = null;
                    destination._pages = destinationPages; destination._wrappers = destinationWrappers;
                    destination._headersByPage = destinationHeaders; destination._closeButtonsByPage = destinationCloseButtons;
                    destination._selectedIndex = destinationSelected; destination._committedSelectedPage = nextDestinationPage;
                    destination._selectionRevision = destinationSelectionRevision; destination._structureRevision = destinationStructureRevision;
                    destination._selectionRequestIdentity = destinationRequestIdentity; destination._pendingHeaderReveal = null;

                    _pageMutation = false;
                    destination._pageMutation = false;
                    try { sourceReveal = CaptureStructuralReveal(sourceStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    try { destinationReveal = destination.CaptureStructuralReveal(destinationStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    try { ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
                    try { destination.ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
                    try { CompleteStructuralReveal(sourceReveal, sourceStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    try { destination.CompleteStructuralReveal(destinationReveal, destinationStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    _pageMutation = true;
                    destination._pageMutation = true;
                });
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        finally { _pageMutation = false; destination._pageMutation = false; }

        if (!ReferenceEquals(oldSourcePage, nextSourcePage) && !IsDisposed && _selectionRevision == sourceSelectionRevision &&
            _structureRevision == sourceStructureRevision && AttachmentVersion == sourceAttachment)
            RaiseStampedSelectionChanged(oldSourcePage, nextSourcePage, sourceSelectionRevision, sourceStructureRevision,
                sourceAttachment, ref errors);
        if (!ReferenceEquals(oldDestinationPage, nextDestinationPage) && !destination.IsDisposed &&
            destination._selectionRevision == destinationSelectionRevision && destination._structureRevision == destinationStructureRevision &&
            destination.AttachmentVersion == destinationAttachment)
            destination.RaiseStampedSelectionChanged(oldDestinationPage, nextDestinationPage,
                destinationSelectionRevision, destinationStructureRevision, destinationAttachment, ref errors);

        ThrowCollected(errors, "Tab page transfer completed with callback errors.");
    }

    private void RaiseStampedSelectionChanged(UiElement? oldPage, UiElement? newPage, long selectionRevision,
        long structureRevision, long attachmentVersion, ref List<Exception>? errors)
    {
        EventHandler<TabViewSelectionChangedEventArgs>? handlers = _selectionChanged;
        if (handlers is null || ReferenceEquals(oldPage, newPage)) return;
        var args = new TabViewSelectionChangedEventArgs(oldPage, newPage);
        foreach (EventHandler<TabViewSelectionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (IsDisposed || AttachmentVersion != attachmentVersion || _selectionRevision != selectionRevision || _structureRevision != structureRevision ||
                !ReferenceEquals(_committedSelectedPage, newPage) || !ReferenceEquals(SelectedPage, newPage)) break;
            try { handler(this, args); } catch (Exception error) { (errors ??= []).Add(error); }
        }
    }

    public bool RemovePage(UiElement page)
    {
        EnsureReady(); VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(page);
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        int index = Array.FindIndex(_pages!, candidate => ReferenceEquals(candidate, page));
        if (index < 0) return false;
        ValidateCurrentStructure();
        var pages = _pages!.Where((_, i) => i != index).ToArray();
        var wrappers = _wrappers!.Where((_, i) => i != index).ToArray();
        var headers = _headersByPage!.Where((_, i) => i != index).ToArray();
        var closeButtons = _closeButtonsByPage!.Where((_, i) => i != index).ToArray();
        int selected = pages.Length == 0 ? -1 : _selectedIndex > index ? _selectedIndex - 1 : _selectedIndex == index ? Math.Min(index, pages.Length - 1) : _selectedIndex;
        UiElement[] currentWrappers = _wrappers!;
        Button[] currentHeaders = _headersByPage!;
        var wrapper = currentWrappers[index]; var header = currentHeaders[index];
        var closeButton = _closeButtonsByPage![index];
        UiElement? oldSelectedPage = _committedSelectedPage;
        long committedSelectionRevision = -1;
        long committedStructureRevision = -1;
        long intendedAttachment = AttachmentVersion;
        List<Exception>? errors = null;
        MutatePageStructure(() =>
        {
            _selectionCoordinator?.CaptureTabPageRemovalFocus(this, page, _headersByPage![index], closeButton);
            PublishStructure(pages, wrappers, headers, closeButtons, selected);
            committedSelectionRevision = _selectionRevision;
            committedStructureRevision = _structureRevision;
            try { if (!wrapper.IsDisposed && wrapper.InternalChildren.Contains(page)) wrapper.Remove(page); } catch (Exception error) { (errors ??= []).Add(error); }
            try { if (!header.IsDisposed && ReferenceEquals(header.Parent, _headers)) _headers!.Remove(header); } catch (Exception error) { (errors ??= []).Add(error); }
            try { if (!closeButton.IsDisposed && ReferenceEquals(closeButton.Parent, _headers)) _headers!.Remove(closeButton); } catch (Exception error) { (errors ??= []).Add(error); }
            try { if (!wrapper.IsDisposed && ReferenceEquals(wrapper.Parent, this)) Remove(wrapper); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsDisposableGeneratedHeader(header))
                try { header.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsDisposableGeneratedHeader(closeButton))
                try { closeButton.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (!wrapper.IsDisposed && wrapper.Parent is null && wrapper.InternalChildren.Count == 0)
                try { wrapper.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            _pageMutation = false;
            HeaderSelectionRequest? revealRequest = null;
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { revealRequest = CaptureStructuralReveal(committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { CompleteStructuralReveal(revealRequest, committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
        });
        CommitPageMutation(oldSelectedPage, committedSelectionRevision, committedStructureRevision,
            intendedAttachment, ref errors);
        ThrowCollected(errors, "Tab page removal cleanup failed.");
        return true;
    }

    private bool _pageMutation;

    private void ValidateNewPage(UiElement page)
    {
        if (page.IsDisposed || page is UiRoot || page.Parent is not null || page.OwnerThreadId.HasValue)
            throw new ArgumentException("A page must be live and unattached.", nameof(page));
        for (UiNode? current = this; current is not null; current = current.Parent)
            if (ReferenceEquals(current, page)) throw new ArgumentException("A TabView cannot be inserted into itself or its ancestor page.", nameof(page));
    }

    private void ValidateCurrentStructure()
    {
        if (_headerStrip is null || !TryGetOwnedHeaderLayoutParts(_headerStrip, out _, out _, out _, out _, out _, out _) ||
            InternalChildren.Count != _wrappers!.Length + 1 || !ReferenceEquals(InternalChildren[0], _headerStrip) ||
            !_wrappers.SequenceEqual(InternalChildren.Skip(1), ReferenceEqualityComparer.Instance))
            throw new InvalidOperationException("The TabView's private page topology is inconsistent.");
    }

    private void MutatePageStructure(Action mutation)
    {
        _pageMutation = true;
        try { mutation(); }
        finally { _pageMutation = false; }
    }

    private bool IsCurrentPageMutation(long selectionRevision, long structureRevision, long attachmentVersion) =>
        !IsDisposed && _selectionRevision == selectionRevision && _structureRevision == structureRevision &&
        AttachmentVersion == attachmentVersion;

    private void CommitPageMutation(UiElement? oldPage, long selectionRevision, long structureRevision,
        long intendedAttachment, ref List<Exception>? errors)
    {
        if (selectionRevision < 0 || IsDisposed || _selectionRevision != selectionRevision ||
            _structureRevision != structureRevision) return;

        UiElement? selectedPage;
        if (_pages is null || _wrappers is null || _pages.Length != _wrappers.Length ||
            _selectedIndex < -1 || _selectedIndex >= _pages.Length)
        {
            RetireUncommittablePageMutation(selectionRevision, structureRevision, intendedAttachment);
            return;
        }
        if (_selectedIndex == -1)
        {
            if (_pages.Length != 0)
            {
                RetireUncommittablePageMutation(selectionRevision, structureRevision, intendedAttachment);
                return;
            }
            selectedPage = null;
        }
        else
        {
            selectedPage = _pages[_selectedIndex];
            UiElement wrapper = _wrappers[_selectedIndex];
            if (selectedPage.IsDisposed || wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this) ||
                !ReferenceEquals(selectedPage.Parent, wrapper) || wrapper.InternalChildren.Count != 1 ||
                !ReferenceEquals(wrapper.InternalChildren[0], selectedPage))
            {
                RetireUncommittablePageMutation(selectionRevision, structureRevision, intendedAttachment);
                return;
            }
        }

        _committedSelectedPage = selectedPage;
        RaiseStampedSelectionChanged(oldPage, selectedPage, selectionRevision, structureRevision,
            intendedAttachment, ref errors);
    }

    private void RetireUncommittablePageMutation(long selectionRevision, long structureRevision, long intendedAttachment)
    {
        if (IsDisposed || AttachmentVersion != intendedAttachment || _selectionRevision != selectionRevision ||
            _structureRevision != structureRevision) return;
        _selectedIndex = -1;
        _committedSelectedPage = null;
        _selectionRevision = checked(_selectionRevision + 1);
        RetireHeaderSelectionRequest();
    }

    private void PublishStructure(UiElement[] pages, UiElement[] wrappers, Button[] headers, Button[] closeButtons, int selected)
    {
        long nextSelectionRevision = checked(_selectionRevision + 1);
        long nextStructureRevision = checked(_structureRevision + 1);
        _pages = pages; _wrappers = wrappers; _headersByPage = headers; _closeButtonsByPage = closeButtons; _selectedIndex = selected;
        _selectionRevision = nextSelectionRevision;
        _structureRevision = nextStructureRevision;
        RetireHeaderSelectionRequest();
    }

    private void ApplyStructuralStyles()
    {
        UiElement[] wrappers = _wrappers!;
        Button[] headers = _headersByPage!;
        Button[] closeButtons = _closeButtonsByPage!;
        int selected = _selectedIndex;
        long selectionRevision = _selectionRevision, structureRevision = _structureRevision;
        long closeVisibilityGeneration = _closeVisibilityGeneration;
        bool showCloseButtons = _showCloseButtons;
        bool Current() => !IsDisposed && ReferenceEquals(_wrappers, wrappers) && ReferenceEquals(_headersByPage, headers) &&
            ReferenceEquals(_closeButtonsByPage, closeButtons) && _selectedIndex == selected &&
            _selectionRevision == selectionRevision && _structureRevision == structureRevision &&
            _closeVisibilityGeneration == closeVisibilityGeneration && _showCloseButtons == showCloseButtons;
        for (int i = 0; i < _wrappers!.Length; i++)
        {
            wrappers[i].LocalStyle.Set(LayoutProperties.Display, i == selected ? LayoutDisplay.Block : LayoutDisplay.None);
            if (!Current()) return;
            if (i == selected) headers[i].AddClass("tab-selected"); else headers[i].RemoveClass("tab-selected");
            if (!Current()) return;
            closeButtons[i].IsTabStop = showCloseButtons;
            if (!Current()) return;
            closeButtons[i].LocalStyle.Set(LayoutProperties.Display, showCloseButtons ? LayoutDisplay.Block : LayoutDisplay.None);
            if (!Current()) return;
        }
    }

    private HeaderSelectionRequest? CaptureStructuralReveal(long expectedStructureRevision)
    {
        if (IsDisposed || _structureRevision != expectedStructureRevision || _selectedIndex < 0 ||
            _selectionCoordinator is not { } coordinator || _selectionRoot is not { } root) return null;
        int selected = _selectedIndex;
        long revision = _selectionRevision;
        long identity = _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
        HeaderSelectionRequest? request = coordinator.CaptureTabHeaderSelectionRequest(this, _headersByPage![selected], selected,
            revision, identity, HeaderRevealIntent.RevealOnly, root);
        if (!IsDisposed && _selectionRevision == revision && _structureRevision == expectedStructureRevision &&
            _selectedIndex == selected && _selectionRequestIdentity == identity)
            _pendingHeaderReveal = request;
        return request;
    }

    private void CompleteStructuralReveal(HeaderSelectionRequest? request, long expectedStructureRevision)
    {
        if (request is null || IsDisposed || _structureRevision != expectedStructureRevision ||
            _selectionRevision != request.SelectionRevision || _selectedIndex != request.Index ||
            _selectionRequestIdentity != request.Identity || _selectionCoordinator is not { } coordinator ||
            !coordinator.IsCurrentTabHeaderRevealRequest(request))
        {
            if (request is not null && _selectionRequestIdentity == request.Identity) RetireHeaderSelectionRequest();
            return;
        }
        _pendingHeaderReveal = request with { Ready = true };
    }

    private void InsertWrapper(int pageIndex, UiElement wrapper)
    {
        int childIndex = 1;
        for (int i = 0; i < pageIndex; i++) childIndex++;
        Insert(childIndex, wrapper);
    }

    private static T[] MoveItem<T>(T[] items, int oldIndex, int newIndex)
        => MoveItems(items, oldIndex, newIndex, 1);

    private static T[] MoveItems<T>(T[] items, int oldIndex, int newIndex, int count)
    {
        var reordered = items.ToList();
        T[] moved = reordered.GetRange(oldIndex, count).ToArray();
        reordered.RemoveRange(oldIndex, count);
        reordered.InsertRange(newIndex, moved);
        return reordered.ToArray();
    }

    private bool OldPageTopologyCurrent(UiElement[] pages, UiElement[] wrappers)
    {
        if (pages.Length != wrappers.Length || IsDisposed) return false;
        for (int i = 0; i < pages.Length; i++)
        {
            UiElement page = pages[i], wrapper = wrappers[i];
            if (page.IsDisposed || wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this) ||
                !ReferenceEquals(page.Parent, wrapper) || wrapper.InternalChildren.Count != 1 ||
                !ReferenceEquals(wrapper.InternalChildren[0], page)) return false;
        }
        return true;
    }

    private static bool IsDisposableGeneratedHeader(Button header) => !header.IsDisposed && header.Parent is null &&
        (header.InternalChildren.Count == 0 || header.InternalChildren.Count == 1 && header.InternalChildren[0] is UiText);

    private static void ThrowCollected(List<Exception>? errors, string message)
    {
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException(message, errors);
    }

    private void Build(string[] titles, UiElement[] pages, int selectedIndex)
    {
        _pages = pages;
        _wrappers = new UiElement[pages.Length];
        _headersByPage = new Button[pages.Length];
        _closeButtonsByPage = new Button[pages.Length];
        _selectedIndex = selectedIndex;
        try
        {
            LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
            var strip = new UiElement();
            _headerStrip = strip;
            strip.AddClass("gubb-tab-header-strip");
            SetZeroEdges(strip);
            strip.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            strip.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            var previous = new Button("‹") { IsTabStop = false, IsEnabled = false };
            var newTab = new Button("+") { IsTabStop = false };
            var next = new Button("›") { IsTabStop = false, IsEnabled = false };
            previous.SetFrameworkThemeFace(false);
            newTab.SetFrameworkThemeFace(false);
            next.SetFrameworkThemeFace(false);
            previous.AddClass("gubb-tab-overflow-button");
            newTab.AddClass("gubb-tab-overflow-button");
            newTab.SetSemanticNameOverride("New tab");
            next.AddClass("gubb-tab-overflow-button");
            _previousHeader = previous;
            _newTabButton = newTab;
            _nextHeader = next;
            newTab.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            newTab.Click += (_, _) => RequestNewTab(newTab);
            previous.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            newTab.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            next.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            previous.LocalStyle.Set(LayoutProperties.MarginLeft, 0);
            previous.LocalStyle.Set(LayoutProperties.MarginRight, 0);
            previous.LocalStyle.Set(LayoutProperties.MarginTop, 0);
            previous.LocalStyle.Set(LayoutProperties.MarginBottom, 0);
            newTab.LocalStyle.Set(LayoutProperties.MarginLeft, 0);
            newTab.LocalStyle.Set(LayoutProperties.MarginRight, 0);
            newTab.LocalStyle.Set(LayoutProperties.MarginTop, 0);
            newTab.LocalStyle.Set(LayoutProperties.MarginBottom, 0);
            next.LocalStyle.Set(LayoutProperties.MarginLeft, 0);
            next.LocalStyle.Set(LayoutProperties.MarginRight, 0);
            next.LocalStyle.Set(LayoutProperties.MarginTop, 0);
            next.LocalStyle.Set(LayoutProperties.MarginBottom, 0);
            previous.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
            newTab.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
            next.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
            var viewport = new UiElement();
            _headerViewport = viewport;
            SetZeroEdges(viewport);
            viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            viewport.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            viewport.LocalStyle.Set(LayoutProperties.FlexGrow, 1);
            viewport.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
            viewport.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
            try
            {
                Add(strip);
                strip.Add(previous);
                strip.Add(viewport);
                strip.Add(newTab);
                strip.Add(next);
            }
            catch { if (strip.Parent is null && !strip.IsDisposed) strip.Dispose(); throw; }
            var headers = new UiElement();
            _headers = headers;
            try { viewport.Add(headers); }
            catch { if (headers.Parent is null && !headers.IsDisposed) headers.Dispose(); throw; }
            headers.AddClass("gubb-tab-header-row");
            headers.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            headers.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            for (int i = 0; i < pages.Length; i++)
            {
                var header = CreateHeader(titles[i]);
                var closeButton = CreateCloseButton();
                closeButton.IsTabStop = false;
                try
                {
                    headers.Add(header);
                    _headersByPage[i] = header;
                    if (i == selectedIndex) header.AddClass("tab-selected");
                    headers.Add(closeButton);
                    _closeButtonsByPage[i] = closeButton;
                }
                catch { if (header.Parent is null && !header.IsDisposed) header.Dispose(); throw; }

                var wrapper = CreatePageWrapper(i == selectedIndex);
                try
                {
                    Add(wrapper);
                    _wrappers[i] = wrapper;
                    wrapper.Add(pages[i]);
                }
                catch { if (wrapper.Parent is null && !wrapper.IsDisposed) wrapper.Dispose(); throw; }
            }
            _committedSelectedPage = selectedIndex < 0 ? null : pages[selectedIndex];
        }
        catch
        {
            // Public construction must leave caller-owned pages untouched on failure.
            foreach (var page in pages)
            {
                if (page.IsDisposed) continue;
                try
                {
                    if (page.Parent is UiElement parent && _wrappers?.Contains(parent) == true) parent.Remove(page);
                }
                catch { }
            }
            try { Dispose(); } catch { }
            throw;
        }
    }

    private Button CreateHeader(string title)
    {
        var header = new Button(title);
        header.SetFrameworkThemeFace(false);
        header.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        header.AddClass("tab-header");
        header.Click += (_, _) =>
        {
            if (TryGetOwnedHeaderIndex(header, out TabView owner, out int currentIndex) && owner.IsEnabled && header.IsEnabled)
                owner.SelectedIndex = currentIndex;
        };
        return header;
    }

    private Button CreateCloseButton()
    {
        var button = new Button("×") { IsTabStop = false };
        button.SetFrameworkThemeFace(false);
        button.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        button.AddClass("tab-close-button");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        button.Click += (_, _) =>
        {
            if (TryGetCloseButtonOwner(button, out TabView owner, out _)) owner.RequestPageClose(button);
        };
        return button;
    }

    private void RequestNewTab(Button button)
    {
        if (IsDisposed || !_showNewTabButton || !IsEnabled || !OwnsNewTabButton(button) || !button.IsEnabled) return;
        NewTabRequested?.Invoke(this, EventArgs.Empty);
    }

    internal bool OwnsNewTabButton(Button button) => !IsDisposed && !button.IsDisposed && _showNewTabButton &&
        ReferenceEquals(button, _newTabButton) && _headerStrip is { IsDisposed: false } strip &&
        ReferenceEquals(button.Parent, strip) && ReferenceEquals(strip.Parent, this) &&
        _headerViewport is { IsDisposed: false } viewport && ReferenceEquals(viewport.Parent, strip);

    private void RequestPageClose(Button button)
    {
        if (!TryGetClosePageIndex(button, out int index) || (uint)index >= (uint)_pages!.Length) return;
        UiElement page = _pages[index];
        var args = new TabPageCloseRequestedEventArgs(page, index);
        EventHandler<TabPageCloseRequestedEventArgs>? handler = PageCloseRequested;
        handler?.Invoke(this, args);
    }

    private static Button[] ComposeHeaderChildren(Button[] headers, Button[] closeButtons)
    {
        var children = new Button[headers.Length * 2];
        for (int i = 0; i < headers.Length; i++) { children[i * 2] = headers[i]; children[i * 2 + 1] = closeButtons[i]; }
        return children;
    }

    private static UiElement CreatePageWrapper(bool selected)
    {
        var wrapper = new UiElement();
        wrapper.AddClass("gubb-tab-page-container");
        wrapper.LocalStyle.Set(LayoutProperties.Display, selected ? LayoutDisplay.Block : LayoutDisplay.None);
        return wrapper;
    }

    private static void SetZeroEdges(UiElement element)
    {
        var style = element.LocalStyle;
        style.Set(LayoutProperties.MarginLeft, 0); style.Set(LayoutProperties.MarginTop, 0);
        style.Set(LayoutProperties.MarginRight, 0); style.Set(LayoutProperties.MarginBottom, 0);
        style.Set(LayoutProperties.PaddingLeft, 0); style.Set(LayoutProperties.PaddingTop, 0);
        style.Set(LayoutProperties.PaddingRight, 0); style.Set(LayoutProperties.PaddingBottom, 0);
        style.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0));
        style.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0));
        style.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
        style.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0));
    }

    private long ApplySelectedIndex(int value, HeaderRevealIntent intent)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("The selected page cannot change during a page mutation.");
        if (_pages!.Length == 0 && value == -1) return _selectionRequestIdentity;
        if ((uint)value >= (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(value));
        if (_selectedIndex == value)
        {
            if (intent != HeaderRevealIntent.RevealThenFocus) return _selectionRequestIdentity;
            long sameSelectionIdentity = _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
            HeaderSelectionRequest? sameSelectionRequest = _selectionCoordinator is { } boundCoordinator && _selectionRoot is { } boundRoot
                ? boundCoordinator.CaptureTabHeaderSelectionRequest(this, _headersByPage![value], value,
                    _selectionRevision, sameSelectionIdentity, intent, boundRoot)
                : null;
            _pendingHeaderReveal = sameSelectionRequest is null ? null : sameSelectionRequest with { Ready = true };
            return sameSelectionIdentity;
        }
        UiElement? oldPage = _committedSelectedPage;
        UiElement newPage = _pages[value];
        _selectedIndex = value;
        long revision = ++_selectionRevision;
        long identity = _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
        _pendingHeaderReveal = _selectionCoordinator is { } coordinator && _selectionRoot is { } root
            ? coordinator.CaptureTabHeaderSelectionRequest(this, _headersByPage![value], value, revision, identity, intent, root)
            : null;
        HeaderSelectionRequest? request = _pendingHeaderReveal;
        try
        {
            for (int i = 0; i < _wrappers!.Length; i++)
            {
                _wrappers[i].LocalStyle.Set(LayoutProperties.Display, i == value ? LayoutDisplay.Block : LayoutDisplay.None);
                if (!IsSelectionCurrent(value, revision)) return identity;
            }
            for (int i = 0; i < _headersByPage!.Length; i++)
            {
                bool selected = i == value;
                bool hasClass = _headersByPage[i].Classes.Contains("tab-selected", StringComparer.Ordinal);
                if (hasClass != selected)
                {
                    if (selected) _headersByPage[i].AddClass("tab-selected");
                    else _headersByPage[i].RemoveClass("tab-selected");
                    if (!IsSelectionCurrent(value, revision)) return identity;
                }
            }
            if (IsSelectionCurrent(value, revision) && request is not null &&
                _pendingHeaderReveal is { } current && current.Identity == identity)
                _pendingHeaderReveal = current with { Ready = true };
        }
        catch
        {
            if (_selectionRequestIdentity == identity) RetireHeaderSelectionRequest();
            throw;
        }
        if (IsSelectionCurrent(value, revision) &&
            (_pendingHeaderReveal is null || _pendingHeaderReveal.Identity == identity && _pendingHeaderReveal.Ready))
            CommitSelectionAndRaise(oldPage, newPage);
        return identity;
    }

    private void CommitSelectionAndRaise(UiElement? oldPage, UiElement? newPage)
    {
        _committedSelectedPage = newPage;
        RaiseSelectionChanged(oldPage, newPage);
    }

    private void RaiseSelectionChanged(UiElement? oldPage, UiElement? newPage)
    {
        if (ReferenceEquals(oldPage, newPage) || IsDisposed) return;
        _selectionChanged?.Invoke(this, new(oldPage, newPage));
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) RetireHeaderSelectionRequest();
    }

    internal override void OnDetaching()
    {
        RetireDockLinkForDetachment();
        RetireHeaderSelectionRequest();
    }

    protected override void DisposeCore()
    {
        RetireHeaderSelectionRequest();
        _selectionChanged = null;
        PageCloseRequested = null;
        NewTabRequested = null;
        if (_selectionBinding is { } binding) UnbindSelectionCoordinator(binding);
    }

    private static (string Title, UiElement Page)[] ValidatePages(IEnumerable<(string Title, UiElement Page)> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var items = pages.ToArray();
        if (items.Any(item => string.IsNullOrWhiteSpace(item.Title) || item.Page is null))
            throw new ArgumentException("Every tab needs a non-empty title and page.", nameof(pages));
        if (items.Select(item => item.Page).Distinct(ReferenceEqualityComparer.Instance).Count() != items.Length)
            throw new ArgumentException("A page can appear only once in a tab view.", nameof(pages));
        if (items.Any(item => item.Page is UiRoot || item.Page.IsDisposed || item.Page.Parent is not null || item.Page.OwnerThreadId is not null))
            throw new ArgumentException("Every page must be live and unattached.", nameof(pages));
        return items;
    }

    internal static string[] ParseCompiledPageTitles(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("TabView page titles must be a JSON array.");
            string[] titles = document.RootElement.EnumerateArray().Select(value =>
                value.ValueKind == JsonValueKind.String ? value.GetString()! : null!).ToArray();
            if (titles.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("TabView page titles must be non-empty strings.");
            return titles;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("TabView page titles are not valid JSON strings.", error);
        }
    }

    private void VerifyPending()
    {
        if (_loadingPhase != LoadingPhase.Pending) throw new InvalidOperationException("TabView compiled metadata can only be staged once before initialisation.");
    }
    private void EnsureReady()
    {
        if (_loadingPhase != LoadingPhase.Ready || _pages is null) throw new InvalidOperationException("The TabView is not initialised.");
    }
    private bool IsSelectionCurrent(int index, long revision) => !IsDisposed && _selectionRevision == revision &&
        _selectedIndex == index && (OwnerThreadId is null || OwnerThreadId == Environment.CurrentManagedThreadId);
}
