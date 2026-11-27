using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Testing.Protocol;
using Gubb.Ui;
using System.Buffers;
using System.Globalization;
using System.Text;

namespace Gubb.Ui;

internal enum DropDownKey { Other, Space, Enter, Escape, Up, Down, Left, Right, Home, End, PageUp, PageDown, Delete, Tab }
internal enum DropDownPointerEvent { Move, Leave, Press, Release }
internal enum DropDownRoute { ContinueContent, Consumed, Cancel, CancelContinueTab, CancelContinueNative, Commit }
internal readonly record struct DropDownRouteResult(DropDownRoute Route, int Index = -1, long SessionVersion = 0);
internal enum DropDownOpenResult { Opened, Busy, Unavailable, InvalidOwner, NoItems, InsufficientRoom }
internal readonly record struct DropDownHostFacts(bool HostAlive, bool AcceptingInput, bool KeyboardFocused,
    bool NativeGestureActive, bool NativeInputBlocked, bool MainCoordinatorCurrent, long GeometryRevision);
internal sealed record DropDownOperationContext(ControlCoordinator MainCoordinator, LogicalBounds ContentBounds,
    bool GeometryKnown, long GeometryRevision, Func<DropDownHostFacts> ReadHostFacts, Action UpdateMainLayout,
    Action EndNativeOwnership, Action RequestRepaint, Action BeforeSelectionCommit);

/// <summary>Owns the private, in-content overlay for one DropDownList activation request.</summary>
internal sealed class DropDownListSession : IDisposable
{
    private static long _testingPopupGeneration;
    private const double OuterPadding = 4;
    private const double RowVerticalPadding = 6;
    private const double MinimumRowHeight = 24;
    private const double ScrollBarWidth = ScrollBar.ThumbWidth + 4;

    private UiElement? _owner;
    private DropDownOpenRequest? _request;
    private DropDownOpenRequest? _retiredRequest;
    private UiRoot? _root;
    private ControlCoordinator? _controls;
    private ScrollViewport? _viewport;
    private UiElement? _column;
    private ScrollBar? _scrollBar;
    private Button[] _rows = [];
    private int _tentativeIndex = -1;
    private int _pressedIndex = -1;
    private bool _opening;
    private bool _busy;
    private bool _cancelRequested;
    private bool _disposed;
    private long _sessionVersion;
    private long _testingPopupGenerationValue;
    private long _geometryRevision;
    private DropDownOperationContext? _operation;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private string[] _choiceCaptions = [];
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadLastInputAt;
    private long _typeAheadRevision;
    private long _tentativeRevision;
    private bool _suspendedMainFocus;
    private bool _mainFocusSuspensionSucceeded;
    private long _suspendedFocusRevision;
    private long _restoredFocusRevision;
    private readonly PlainTextPreparer? _prepareText;
    private readonly TextContentMeasurer? _measureText;
    private readonly Action _changed;

    internal LogicalBounds Bounds { get; private set; }
    internal ControlCoordinator? Controls => _controls;
    internal bool IsOpen => _controls is not null && !_busy;
    internal bool IsModal => _controls is not null || _busy;
    internal bool IsTransitioning => _busy;
    internal bool IsOpening => _busy && _opening;
    internal UiElement? Owner => _owner;
    internal DropDownOpenRequest? Request => _request ?? _retiredRequest;
    internal long GeometryRevision => _geometryRevision;
    internal long TestingPopupGeneration => _testingPopupGenerationValue;
    internal long AccessibilityVersion => _sessionVersion;
    internal bool TestingObservationLayoutReady => _controls is { HasCompletedObservationLayout: true };
    internal int TestingTentativeIndex => _tentativeIndex;
    internal bool HasTestingPointerOwner => _pressedIndex >= 0 || _controls?.HasInputOwner == true;
    internal bool ValidateTestingPopup(long ownerIdentity, long ownerAttachment, long popupGeneration) =>
        IsOpen && _operation is { } operation && IsCurrent(operation, checkFocus: false) &&
        _owner is ComboBox owner && _request is { } request && !owner.IsDisposed &&
        owner.TestingIdentity == ownerIdentity && owner.AttachmentVersion == ownerAttachment &&
        request.AttachmentVersion == ownerAttachment &&
        _testingPopupGenerationValue == popupGeneration;
    internal bool HasConsumedReleases => _consumedReleases.Count > 0;
    internal bool SupportsTypeAhead => _owner is ComboBox or DropDownList;

    internal bool TryGetTestingComboBoxRow(string exactLabel, out TestingComboBoxPopupRow? result)
    {
        result = null;
        if (_owner is not ComboBox owner || !IsOpen || _controls is not { HasCompletedObservationLayout: true } controls ||
            _request is not { } request || _operation is not { } operation || !IsCurrent(operation, checkFocus: false) ||
            owner.IsDisposed || owner.AttachmentVersion != request.AttachmentVersion ||
            _choiceCaptions.Length != _rows.Length) return false;
        int match = -1;
        for (int index = 0; index < _choiceCaptions.Length; index++)
        {
            if (!string.Equals(_choiceCaptions[index], exactLabel, StringComparison.Ordinal)) continue;
            if (match >= 0) return false;
            match = index;
        }
        if (match < 0 || !controls.TryGetDisplayPlacement(_rows[match], out LogicalBounds bounds, out LogicalBounds clip)) return false;
        LogicalBounds visible = bounds.Intersect(clip).Intersect(Bounds);
        if (visible.Width <= 0 || visible.Height <= 0 || visible != bounds) return false;
        double x = visible.X + visible.Width / 2;
        double y = visible.Y + visible.Height / 2;
        if (!controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _, completedLayoutOnly: true) ||
            !ReferenceEquals(hit, _rows[match])) return false;
        result = new TestingComboBoxPopupRow(match, exactLabel, _rows[match].AttachmentVersion,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, visible.X, visible.Y, visible.Width, visible.Height,
            clip.X, clip.Y, clip.Width, clip.Height, x, y);
        return true;
    }

    internal bool TryGetAccessibilityChoice(int index, out string caption, out LogicalBounds bounds,
        out LogicalBounds visible, out long rowAttachment, out long sessionVersion)
    {
        caption = string.Empty; bounds = visible = default; rowAttachment = sessionVersion = 0;
        if (!IsOpen || _controls is not { HasCompletedObservationLayout: true } controls ||
            _operation is not { } operation || !IsCurrent(operation, checkFocus: false) ||
            (uint)index >= (uint)_rows.Length || _rows.Length != _choiceCaptions.Length ||
            _rows[index].IsDisposed || _rows[index].IsDetaching ||
            !controls.TryGetDisplayPlacement(_rows[index], out bounds, out LogicalBounds clip)) return false;
        visible = bounds.Intersect(clip).Intersect(Bounds);
        if (visible.Width <= 0 || visible.Height <= 0 || visible != bounds) return false;
        double x = visible.X + visible.Width / 2, y = visible.Y + visible.Height / 2;
        if (!controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _, completedLayoutOnly: true) ||
            !ReferenceEquals(hit, _rows[index]) || !IsCurrent(operation, checkFocus: false)) return false;
        caption = _choiceCaptions[index];
        rowAttachment = _rows[index].AttachmentVersion;
        sessionVersion = _sessionVersion;
        return true;
    }

    internal bool ValidateTestingComboBoxRow(TestingComboBoxPopupActionTarget target, double x, double y,
        out TestingComboBoxPopupRow? current, out string? refusal)
    {
        current = null;
        refusal = null;
        if (_owner is not ComboBox owner || !IsOpen || _controls is not { HasCompletedObservationLayout: true } controls ||
            _request is not { } request || _operation is not { } operation || !IsCurrent(operation, checkFocus: false))
        { refusal = "popup-closed-or-transitioning"; return false; }
        if (owner.IsDisposed || owner.TestingIdentity != target.OwnerIdentity || owner.AttachmentVersion != target.OwnerAttachment ||
            request.AttachmentVersion != target.OwnerAttachment)
        { refusal = "owner-identity-mismatch"; return false; }
        if (_testingPopupGenerationValue != target.PopupGeneration)
        { refusal = "popup-generation-mismatch"; return false; }
        if ((uint)target.Index >= (uint)_rows.Length || !string.Equals(_choiceCaptions[target.Index], target.Label, StringComparison.Ordinal) ||
            _rows[target.Index].AttachmentVersion != target.RowAttachment ||
            !controls.TryGetDisplayPlacement(_rows[target.Index], out LogicalBounds bounds, out LogicalBounds clip))
        { refusal = "popup-row-geometry-mismatch"; return false; }
        LogicalBounds visible = bounds.Intersect(clip).Intersect(Bounds);
        if (visible.Width <= 0 || visible.Height <= 0 || visible != bounds ||
            bounds.X != target.Left || bounds.Y != target.Top || bounds.Width != target.Width || bounds.Height != target.Height ||
            visible.X != target.ClipLeft || visible.Y != target.ClipTop || visible.Width != target.ClipWidth || visible.Height != target.ClipHeight ||
            clip.X != target.AncestorClipLeft || clip.Y != target.AncestorClipTop ||
            clip.Width != target.AncestorClipWidth || clip.Height != target.AncestorClipHeight)
        { refusal = "popup-row-geometry-mismatch"; return false; }
        if (!visible.Contains(x, y) || !controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _, completedLayoutOnly: true) ||
            !ReferenceEquals(hit, _rows[target.Index]))
        { refusal = "popup-row-hit-mismatch"; return false; }
        current = new TestingComboBoxPopupRow(target.Index, target.Label, target.RowAttachment,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, visible.X, visible.Y, visible.Width, visible.Height,
            clip.X, clip.Y, clip.Width, clip.Height, x, y);
        return true;
    }

    internal DropDownListSession(DropDownOpenRequest request, PlainTextPreparer? prepareText,
        TextContentMeasurer? measureText, Action changed)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _owner = request.Owner;
        _prepareText = prepareText;
        _measureText = measureText;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    internal DropDownOpenResult TryOpen(DropDownOperationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        DropDownOpenRequest? request = _request;
        if (_disposed || _owner is null || _owner.IsDisposed || request is null) return DropDownOpenResult.Unavailable;
        if (_busy || _controls is not null || HasConsumedReleases) return DropDownOpenResult.Busy;

        _busy = _opening = true;
        _sessionVersion++;
        _testingPopupGenerationValue = Interlocked.Increment(ref _testingPopupGeneration);
        _cancelRequested = false;
        _request = request;
        _operation = context;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        try
        {
            if (!IsCurrent(context, checkFocus: true)) return DropDownOpenResult.Unavailable;
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
                facts.NativeGestureActive || facts.NativeInputBlocked) return DropDownOpenResult.Unavailable;
            if (ChoiceCount(_owner) == 0) return DropDownOpenResult.NoItems;

            context.UpdateMainLayout();
            if (!IsCurrent(context, checkFocus: true)) return DropDownOpenResult.InvalidOwner;
            if (!context.MainCoordinator.TryGetDropDownOwnerPlacement(_owner, out LogicalBounds ownerBounds, out LogicalBounds ownerClip))
                return DropDownOpenResult.InvalidOwner;
            if (!IsCurrent(context, checkFocus: true) || !MatchesAnchor(ownerBounds, ownerClip)) return DropDownOpenResult.InvalidOwner;

            if (!TryBuildOverlay(context, ownerBounds))
                return DropDownOpenResult.InsufficientRoom;
            if (!IsCurrent(context, checkFocus: true)) return DropDownOpenResult.Unavailable;

            _suspendedMainFocus = true;
            _suspendedFocusRevision = request.FocusRevision;
            bool suspended = request.TrySuspendMainKeyboardFocus();
            _suspendedFocusRevision = request.FocusRevision;
            _mainFocusSuspensionSucceeded = suspended;
            if (!suspended) return DropDownOpenResult.Unavailable;
            if (!IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
            if (_tentativeIndex >= 0 && !RevealAndFocus(_tentativeIndex)) return DropDownOpenResult.Unavailable;
            if (!IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
            context.RequestRepaint();
            if (!IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
            opened = true;
            _opening = _busy = false;
            return DropDownOpenResult.Opened;
        }
        finally
        {
            if (!opened)
            {
                try { RetireOverlay(); }
                finally
                {
                    try { RestoreMainFocus(context, restore: true); }
                    finally { ClearActiveState(); }
                }
            }
        }
    }

    internal bool Observe(DropDownOperationContext context)
    {
        if (_busy) return true;
        if (_controls is null) return false;
        _busy = true;
        _operation = context;
        bool keepOpen = false;
        try
        {
            context.UpdateMainLayout();
            keepOpen = IsCurrent(context, checkFocus: false) && UpdateOverlay(context.ContentBounds);
            return keepOpen;
        }
        finally
        {
            _busy = false;
            if (!keepOpen && _controls is not null) Dismiss(context, restoreFocus: false);
        }
    }

    internal DropDownRouteResult RouteKey(DropDownOperationContext context, DropDownKey key, bool repeat)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (key is DropDownKey.PageUp or DropDownKey.PageDown)
            return RoutePageKey(context, key, repeat);
        if (!repeat && key is DropDownKey.Space or DropDownKey.Enter or DropDownKey.Escape or DropDownKey.Tab or
            DropDownKey.Up or DropDownKey.Down or DropDownKey.Home or DropDownKey.End)
            ResetTypeAhead();
        if (!ObserveBeforeInput(context)) return new(DropDownRoute.Consumed);
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent)
            return new(DropDownRoute.Consumed);
        if (key == DropDownKey.Escape && !repeat) return new(DropDownRoute.Cancel);
        if (key == DropDownKey.Tab && !repeat) return new(DropDownRoute.CancelContinueTab);
        if (facts.NativeInputBlocked) return new(DropDownRoute.Consumed);
        if (repeat) return new(DropDownRoute.Consumed);
        switch (key)
        {
            case DropDownKey.Up: MoveTentative(-1); return new(DropDownRoute.Consumed);
            case DropDownKey.Down: MoveTentative(1); return new(DropDownRoute.Consumed);
            case DropDownKey.Home: SetTentative(0); return new(DropDownRoute.Consumed);
            case DropDownKey.End: SetTentative((_owner is null ? 0 : ChoiceCount(_owner)) - 1); return new(DropDownRoute.Consumed);
            case DropDownKey.Enter:
                return new(DropDownRoute.Commit, _tentativeIndex, _sessionVersion);
            default: return new(DropDownRoute.Consumed);
        }
    }

    private DropDownRouteResult RoutePageKey(DropDownOperationContext context, DropDownKey key, bool repeat)
    {
        if (repeat || !IsOpen || !SupportsTypeAhead) return new(DropDownRoute.Consumed);

        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        ControlCoordinator? controls = _controls;
        Button[] rows = _rows;
        string[] choices = _choiceCaptions;
        ScrollViewport? viewport = _viewport;
        UiElement? column = _column;
        UiRoot? root = _root;
        long sessionVersion = _sessionVersion;
        int anchorIndex = _tentativeIndex;
        long tentativeRevision = _tentativeRevision;
        if (owner is null || request is null || controls is null) return new(DropDownRoute.Consumed);

        ResetTypeAhead();
        long typeAheadRevision = _typeAheadRevision;
        string prefix = _typeAheadPrefix;
        long lastInputAt = _typeAheadLastInputAt;
        if (!context.MainCoordinator.TryAdvancePopupInputRevision()) return new(DropDownRoute.Consumed);
        if (!PageRoutePartsAlive(viewport, column, root)) return new(DropDownRoute.Consumed);
        UiElement? grid = viewport!.Parent;
        if (grid is null || grid.IsDisposed || grid.IsDetaching) return new(DropDownRoute.Consumed);

        bool observed = ObserveBeforeInput(context, () => PageRouteStateCurrent(controls, owner, request, rows, choices,
            viewport, column, root, grid,
            sessionVersion, anchorIndex, tentativeRevision, typeAheadRevision, prefix, lastInputAt));
        if (!PageRouteStateCurrent(controls, owner, request, rows, choices, viewport, column, root, grid,
                sessionVersion, anchorIndex, tentativeRevision,
                typeAheadRevision, prefix, lastInputAt) || !observed)
            return new(DropDownRoute.Consumed);

        DropDownHostFacts facts = context.ReadHostFacts();
        if (!PageRouteStateCurrent(controls, owner, request, rows, choices, viewport, column, root, grid,
                sessionVersion, anchorIndex, tentativeRevision,
                typeAheadRevision, prefix, lastInputAt) ||
            !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused || facts.NativeGestureActive ||
            facts.NativeInputBlocked || !facts.MainCoordinatorCurrent || facts.GeometryRevision != _geometryRevision)
            return new(DropDownRoute.Consumed);

        BlockLayoutResult? layout = controls.GetCurrentPopupLayout();
        if (layout is null || viewport is null || column is null || root is null ||
            anchorIndex < 0 || anchorIndex >= rows.Length ||
            choices.Length != rows.Length || !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
            !layout.TryGetClip(viewport, out LogicalBounds clip) ||
            !double.IsFinite(viewportBox.ContentBox.Height) || viewportBox.ContentBox.Height <= 0 ||
            !FiniteBounds(clip) || clip.Width <= 0 || clip.Height <= 0)
            return new(DropDownRoute.Consumed);

        if (!IsPageRowEligible(rows[anchorIndex], column, viewport, grid, root) ||
            !layout.TryGetDisplayBounds(rows[anchorIndex], out LayoutBox anchorBox) ||
            !FinitePositiveBounds(anchorBox.BorderBox)) return new(DropDownRoute.Consumed);
        double anchorY = anchorBox.BorderBox.Y + anchorBox.BorderBox.Height / 2;
        if (!double.IsFinite(anchorY)) return new(DropDownRoute.Consumed);

        double viewportHeight = viewportBox.ContentBox.Height;
        bool forward = key == DropDownKey.PageDown;
        double boundary = anchorY + (forward ? viewportHeight : -viewportHeight);
        if (!double.IsFinite(boundary)) return new(DropDownRoute.Consumed);
        int target = -1;
        double bestDistance = double.PositiveInfinity;
        int direction = forward ? 1 : -1;
        for (int i = anchorIndex + direction; (uint)i < (uint)rows.Length; i += direction)
        {
            if (!IsPageRowEligible(rows[i], column, viewport, grid, root) ||
                !layout.TryGetDisplayBounds(rows[i], out LayoutBox rowBox) || !FinitePositiveBounds(rowBox.BorderBox)) continue;
            double centre = rowBox.BorderBox.Y + rowBox.BorderBox.Height / 2;
            if (!double.IsFinite(centre)) continue;
            double distance = Math.Abs(centre - boundary);
            if (double.IsFinite(distance) && distance < bestDistance)
            {
                bestDistance = distance;
                target = i;
            }
        }
        if (target < 0 || !PageRouteStateCurrent(controls, owner, request, rows, choices, viewport, column, root, grid,
                sessionVersion, anchorIndex,
                tentativeRevision, typeAheadRevision, prefix, lastInputAt))
            return new(DropDownRoute.Consumed);

        SetTentative(target, resetTypeAhead: false);
        return new(DropDownRoute.Consumed);
    }

    private bool PageRouteStateCurrent(ControlCoordinator controls, UiElement owner, DropDownOpenRequest request,
        Button[] rows, string[] choices, ScrollViewport? viewport, UiElement? column, UiRoot? root, UiElement grid,
        long sessionVersion, int tentativeIndex, long tentativeRevision, long typeAheadRevision,
        string prefix, long lastInputAt) =>
        PageRoutePartsAlive(viewport, column, root) && !grid.IsDisposed && !grid.IsDetaching &&
        ReferenceEquals(_rows, rows) && ReferenceEquals(_choiceCaptions, choices) &&
        TextRouteStateCurrent(controls, owner, request, sessionVersion, tentativeIndex, tentativeRevision,
            typeAheadRevision, prefix, lastInputAt) && !_busy;

    private bool PageRoutePartsAlive(ScrollViewport? viewport, UiElement? column, UiRoot? root) =>
        viewport is not null && column is not null && root is not null &&
        ReferenceEquals(_viewport, viewport) && ReferenceEquals(_column, column) && ReferenceEquals(_root, root) &&
        !viewport.IsDisposed && !viewport.IsDetaching && !column.IsDisposed && !column.IsDetaching &&
        !root.IsDisposed && !root.IsDetaching;

    private static bool FiniteBounds(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) && bounds.Width >= 0 && bounds.Height >= 0;

    private static bool FinitePositiveBounds(LogicalBounds bounds) => FiniteBounds(bounds) && bounds.Width > 0 && bounds.Height > 0;

    private static bool IsPageRowEligible(Button row, UiElement column, ScrollViewport viewport, UiElement grid, UiRoot root)
    {
        if (row.IsDisposed || row.IsDetaching || !ReferenceEquals(row.Parent, column) ||
            column.IsDisposed || column.IsDetaching || !ReferenceEquals(column.Parent, viewport) ||
            viewport.IsDisposed || viewport.IsDetaching || !ReferenceEquals(viewport.Parent, grid) ||
            grid.IsDisposed || grid.IsDetaching || !ReferenceEquals(grid.Parent, root) || root.IsDisposed || root.IsDetaching)
            return false;
        for (UiElement? current = row; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || !current.IsEnabled ||
                EffectiveOrInitial(current, StyleProperties.Visibility) != VisibilityMode.Visible ||
                EffectiveOrInitial(current, LayoutProperties.Display) == LayoutDisplay.None) return false;
            if (ReferenceEquals(current, root)) return true;
        }
        return false;
    }

    private static T EffectiveOrInitial<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffective(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;

    internal bool RouteText(DropDownOperationContext context, string text)
    {
        if (_busy || !IsOpen || !SupportsTypeAhead) return false;
        if (string.IsNullOrEmpty(text) || text.Length > 128 || !IsWellFormedText(text) || text.Contains(' ') ||
            text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029'))
        {
            ResetTypeAhead();
            return false;
        }
        if (!context.MainCoordinator.TryAdvancePopupInputRevision()) return false;
        string[] captions = _choiceCaptions;
        int anchor = _tentativeIndex;
        UiElement owner = _owner!;
        DropDownOpenRequest? request = _request;
        long sessionVersion = _sessionVersion;
        long tentativeRevision = _tentativeRevision;
        string oldPrefix = _typeAheadPrefix;
        long oldLastInputAt = _typeAheadLastInputAt;
        long oldInputRevision = _typeAheadRevision;
        ControlCoordinator? controls = _controls;
        bool observed = ObserveBeforeInput(context);
        if (request is null || !TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                oldInputRevision, oldPrefix, oldLastInputAt)) return true;
        if (!observed) return true;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                oldInputRevision, oldPrefix, oldLastInputAt) ||
            !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused || facts.NativeGestureActive ||
            facts.NativeInputBlocked || !facts.MainCoordinatorCurrent || facts.GeometryRevision != _geometryRevision) return true;
        if (!TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                oldInputRevision, oldPrefix, oldLastInputAt)) return true;

        long now = Environment.TickCount64;
        string previous = now - oldLastInputAt >= 1000 ? string.Empty : oldPrefix;
        string next = previous.Length == 0 ? text : previous + text;
        if (next.Length > 128) next = text;
        if (IsSingleTextElement(previous) && IsSingleTextElement(text) &&
            string.Equals(previous, text, StringComparison.OrdinalIgnoreCase)) next = text;
        _typeAheadPrefix = next;
        _typeAheadLastInputAt = now;
        unchecked { _typeAheadRevision++; }
        long inputRevision = _typeAheadRevision;

        if (captions.Length == 0 || controls is null) return true;
        int start = anchor < 0 ? -1 : anchor;
        for (int offset = 1; offset <= captions.Length; offset++)
        {
            int index = (start + offset) % captions.Length;
            if (!captions[index].StartsWith(next, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                    inputRevision, next, now)) return true;
            SetTentative(index, resetTypeAhead: false);
            return true;
        }
        return true;
    }

    internal DropDownRouteResult RoutePointer(DropDownOperationContext context, DropDownPointerEvent input,
        MenuPointerButton button, double x, double y)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (input == DropDownPointerEvent.Release && ConsumeMatchingRelease(button)) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (input == DropDownPointerEvent.Press && !Bounds.Contains(x, y)) ResetTypeAhead();
        if (!ObserveBeforeInput(context)) return new(DropDownRoute.Consumed);
        if (input == DropDownPointerEvent.Move)
        {
            UpdateTentativeFromPointer(x, y);
            return new(DropDownRoute.Consumed);
        }
        if (input == DropDownPointerEvent.Leave)
        {
            _controls?.PointerLeft();
            return new(DropDownRoute.Consumed);
        }
        if (input == DropDownPointerEvent.Press)
        {
            if (!Bounds.Contains(x, y))
            {
                bool insideContent = context.ContentBounds.Contains(x, y);
                if (insideContent) RememberConsumedRelease(button);
                return new(insideContent ? DropDownRoute.Cancel : DropDownRoute.CancelContinueNative);
            }
            if (button.Kind == MenuPointerButtonKind.Left && _controls is { } controls)
            {
                controls.PointerPressed(x, y);
                if (!IsCurrent(context, checkFocus: false)) return new(DropDownRoute.Consumed);
                _pressedIndex = FindRowAt(x, y);
            }
            return new(DropDownRoute.Consumed);
        }

        if (button.Kind == MenuPointerButtonKind.Left && _controls is { } active && active.HasMouseInteraction)
        {
            int pressed = _pressedIndex;
            active.PointerReleased(x, y);
            _pressedIndex = -1;
            if (!IsCurrent(context, checkFocus: false)) return new(DropDownRoute.Consumed);
            int released = FindRowAt(x, y);
            if (pressed >= 0 && released == pressed && _rows[pressed].IsEnabled)
                return new(DropDownRoute.Commit, pressed, _sessionVersion);
        }
        return new(DropDownRoute.Consumed);
    }

    internal DropDownRouteResult RouteWheel(DropDownOperationContext context, double x, double y,
        double dx, double dy, bool shift)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(DropDownRoute.Consumed);
        if (!Bounds.Contains(x, y)) return new(DropDownRoute.Consumed);
        _controls?.PointerWheelDistance(x, y, dx, dy, shift);
        return new(DropDownRoute.Consumed);
    }

    internal ControlFrame? Capture(Func<bool> isCurrentSession)
    {
        ArgumentNullException.ThrowIfNull(isCurrentSession);
        if (_busy) return null;
        if (_controls is not { } controls || _operation is not { } context) return null;
        ControlFrame? frame = null;
        try
        {
            context.UpdateMainLayout();
            if (!isCurrentSession() || !IsCurrent(context, checkFocus: false) || !ReferenceEquals(_controls, controls) ||
                !UpdateOverlay(context.ContentBounds, continuation: null, retainFrame: true, out frame) ||
                !isCurrentSession() || !IsCurrent(context, checkFocus: false) || !ReferenceEquals(_controls, controls))
            {
                if (isCurrentSession() && ReferenceEquals(_controls, controls)) Dismiss(context, restoreFocus: false);
                return null;
            }
            ControlFrame? result = frame;
            frame = null;
            return result;
        }
        finally { frame?.Dispose(); }
    }

    internal bool Dismiss(DropDownOperationContext context, bool restoreFocus)
    {
        if (_busy)
        {
            _cancelRequested = true;
            return false;
        }
        if (_controls is null && _request is null) return false;
        ResetTypeAhead();
        _busy = true;
        _opening = false;
        try
        {
            context.EndNativeOwnership();
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            RestoreMainFocus(context, restoreFocus);
            if (IsHostAlive(context)) context.RequestRepaint();
        }
        finally
        {
            try { RetireOverlay(); }
            finally { ClearActiveState(); }
        }
        return true;
    }

    internal bool Commit(DropDownOperationContext context, int index, long expectedSessionVersion)
    {
        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (_busy || owner is null || request is null) return false;
        _busy = true;
        ResetTypeAhead();
        bool ownershipEndAttempted = false;
        bool selectionAttempted = false;
        void EndNativeOwnership()
        {
            if (ownershipEndAttempted) return;
            ownershipEndAttempted = true;
            context.EndNativeOwnership();
        }
        try
        {
            if (expectedSessionVersion != _sessionVersion || (uint)index >= (uint)ChoiceCount(owner)) return false;
            context.UpdateMainLayout();
            if (!IsCurrent(context, checkFocus: false)) return false;
            long ownerAttachment = request.AttachmentVersion;
            long selectionRevision = request.SelectionRevision;

            EndNativeOwnership();
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            if (!RestoreMainFocus(context, restore: true)) return false;
            if (!IsHostCurrent(context) || !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) ||
                owner.IsDisposed || owner.AttachmentVersion != ownerAttachment || context.MainCoordinator.DropDownOwnerRevision(owner) != selectionRevision ||
                !context.MainCoordinator.TryGetDropDownOwnerPlacement(owner, out _, out _) || !request.IsAnchorCurrent() ||
                !IsHostCurrent(context) || owner.IsDisposed || owner.AttachmentVersion != ownerAttachment ||
                context.MainCoordinator.DropDownOwnerRevision(owner) != selectionRevision) return false;
            var focusAfterRestore = context.MainCoordinator.CaptureKeyboardFocus();
            if (!context.MainCoordinator.TryGetDropDownOwnerPlacement(owner, out _, out _) || !request.IsAnchorCurrent() ||
                !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request)) return false;
            DropDownHostFacts finalFacts = context.ReadHostFacts();
            long finalFocusRevision = context.MainCoordinator.KeyboardFocusRevision;
            if (finalFocusRevision != _restoredFocusRevision || focusAfterRestore.FocusRevision != _restoredFocusRevision ||
                !ReferenceEquals(focusAfterRestore.Control, request.FocusTarget) || focusAfterRestore.AttachmentVersion != request.FocusAttachmentVersion ||
                !finalFacts.HostAlive || !finalFacts.AcceptingInput || !finalFacts.MainCoordinatorCurrent || !finalFacts.KeyboardFocused ||
                finalFacts.GeometryRevision != _geometryRevision || _disposed || _cancelRequested || request.IsCancelled ||
                !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) || owner.IsDisposed ||
                owner.AttachmentVersion != ownerAttachment || context.MainCoordinator.DropDownOwnerRevision(owner) != selectionRevision) return false;
            request.Cancelled = null;
            context.BeforeSelectionCommit();
            if (!request.IsAnchorCurrent() || !IsHostCurrent(context) || !ReferenceEquals(_owner, owner) ||
                !ReferenceEquals(_request, request) || owner.IsDisposed || owner.AttachmentVersion != ownerAttachment ||
                context.MainCoordinator.DropDownOwnerRevision(owner) != selectionRevision || _disposed || _cancelRequested || request.IsCancelled)
                return false;
            selectionAttempted = true;
            return owner switch
            {
                DropDownList list => list.TryCommitSelection(index, selectionRevision, ownerAttachment,
                    () => request.IsDisableRevisionCurrent),
                ComboBox combo => combo.TryCommitPickerSelection(index, selectionRevision, ownerAttachment),
                _ => false
            };
        }
        finally
        {
            if (selectionAttempted)
            {
                try { RetireOverlay(); }
                finally { ClearActiveState(); }
            }
            else
            {
                try { EndNativeOwnership(); }
                finally
                {
                    try { _controls?.CancelInputAndClearHover(); }
                    finally
                    {
                        try { RetireOverlay(); }
                        finally
                        {
                            try { RestoreMainFocus(context, restore: false); }
                            finally { ClearActiveState(); }
                        }
                    }
                }
            }
        }
    }

    internal void RememberConsumedRelease(MenuPointerButton button) => _consumedReleases.Add(button);
    internal bool ConsumeMatchingRelease(MenuPointerButton button) => _consumedReleases.Remove(button);
    internal bool HasTrackedPointerPress => _controls?.HasMouseInteraction == true;
    internal void CancelConsumedReleases() => _consumedReleases.Clear();
    internal DropDownOpenRequest? TakeRetiredRequest()
    {
        DropDownOpenRequest? request = _retiredRequest;
        _retiredRequest = null;
        return request;
    }

    private bool TryBuildOverlay(DropDownOperationContext context, LogicalBounds ownerBounds)
    {
        StyleSheet[]? ownerThemes = SnapshotOwnerThemeStyleSheets();
        if (ownerThemes is null || !OpeningIsCurrent(context)) return false;
        UiElement owner = _owner!;
        Control styleControl = _request!.FocusTarget;
        int count = ChoiceCount(owner);
        if (count == 0 || context.ContentBounds.Width <= 0 || context.ContentBounds.Height <= 0) return false;
        string? family = styleControl.TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> fontFamily) ? fontFamily.Value : null;
        double fontSize = styleControl.TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> effectiveFontSize)
            ? effectiveFontSize.Value : FrameworkStyleDefaults.FontSizeFor(styleControl);
        FontWeight fontWeight = styleControl.TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> effectiveFontWeight)
            ? effectiveFontWeight.Value : FontWeight.Normal;
        double[] rowHeights = new double[count];
        string[] captions = new string[count];
        double maxTextWidth = 0;
        double totalRows = 0;
        for (int i = 0; i < count; i++)
        {
            string text = captions[i] = ChoiceCaption(owner, i);
            double lineHeight;
            if (_measureText is null) lineHeight = fontSize * 1.5;
            else
            {
                TextContentMetrics metrics = _measureText(text.Length == 0 ? "0" : text, family, fontSize, false, fontWeight);
                lineHeight = metrics.LineHeight;
                maxTextWidth = Math.Max(maxTextWidth, metrics.MaxContentWidth);
            }
            double rowHeight = Math.Ceiling(Math.Max(MinimumRowHeight, lineHeight + RowVerticalPadding * 2));
            rowHeights[i] = rowHeight;
            totalRows += rowHeight;
        }

        double contentWidth = context.ContentBounds.Width;
        double width = _measureText is null
            ? Math.Max(ownerBounds.Width, 160)
            : Math.Max(ownerBounds.Width, maxTextWidth + 24 + ScrollBarWidth + OuterPadding * 2);
        width = Math.Min(contentWidth, width);
        double horizontalPadding = Math.Min(OuterPadding, Math.Max(0, (width - 1) / 2));
        double innerWidth = Math.Max(1, width - horizontalPadding * 2 - Math.Min(ScrollBarWidth,
            Math.Max(0, width - horizontalPadding * 2 - 1)));
        double scrollBarWidth = Math.Max(0, width - horizontalPadding * 2 - innerWidth);
        double availableBelow = Math.Max(0, context.ContentBounds.Bottom - Math.Max(ownerBounds.Bottom, ownerBounds.Y));
        double availableAbove = Math.Max(0, Math.Min(ownerBounds.Y, context.ContentBounds.Bottom) - context.ContentBounds.Y);
        double preferredHeight = totalRows + OuterPadding * 2;
        double below = Math.Min(preferredHeight, availableBelow);
        double above = Math.Min(preferredHeight, availableAbove);
        bool placeAbove = preferredHeight > below && above > below;
        double available = placeAbove ? availableAbove : availableBelow;
        double height = Math.Min(preferredHeight, available);
        double minRow = rowHeights.Min();
        if (height < minRow + OuterPadding * 2 || width <= 0) return false;
        double left = Math.Clamp(ownerBounds.X, context.ContentBounds.X, context.ContentBounds.Right - width);
        double top = placeAbove ? ownerBounds.Y - height : ownerBounds.Bottom;
        top = Math.Clamp(top, context.ContentBounds.Y, context.ContentBounds.Bottom - height);
        Bounds = new LogicalBounds(left, top, width, height);

        _root = new UiRoot();
        _root.AddClass("gubb-popup");
        _root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. ownerThemes]);
        _viewport = new ScrollViewport();
        _column = new UiElement();
        _scrollBar = new ScrollBar(_viewport);
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - OuterPadding * 2));
        _viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _scrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(scrollBarWidth));
        _scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - OuterPadding * 2));
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var grid = new UiElement();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        grid.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        grid.LocalStyle.Set(LayoutProperties.PaddingLeft, horizontalPadding);
        grid.LocalStyle.Set(LayoutProperties.PaddingRight, horizontalPadding);
        grid.LocalStyle.Set(LayoutProperties.PaddingTop, OuterPadding);
        grid.LocalStyle.Set(LayoutProperties.PaddingBottom, OuterPadding);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(
            GridTrack.Pixels(innerWidth), GridTrack.Pixels(scrollBarWidth)));
        _root.Add(grid);
        grid.Add(_viewport);
        grid.Add(_scrollBar);
        _rows = new Button[count];
        for (int i = 0; i < count; i++)
        {
            Button row = new(captions[i]);
            row.SetFrameworkThemeFace(false);
            row.AddClass("menu-item");
            row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(innerWidth));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(rowHeights[i]));
            row.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            row.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginBottom, 0d);
            row.LocalStyle.Set(LayoutProperties.PaddingTop, RowVerticalPadding);
            row.LocalStyle.Set(LayoutProperties.PaddingBottom, RowVerticalPadding);
            row.LocalStyle.Set(StyleProperties.FontFamily, family);
            row.LocalStyle.Set(StyleProperties.FontSize, fontSize);
            row.LocalStyle.Set(StyleProperties.FontWeight, fontWeight);
            row.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Left);
            _rows[i] = row;
            _column.Add(row);
        }
        _choiceCaptions = captions;
        _typeAheadPrefix = string.Empty;
        _typeAheadLastInputAt = 0;
        unchecked { _typeAheadRevision++; }
        _viewport.Add(_column);
        ControlCoordinator controls = new(_root, _changed, prepareText: _prepareText, measureText: _measureText);
        _controls = controls;
        controls.Update(Bounds);
        if (!OpeningIsCurrent(context)) return false;
        int selectedIndex = SelectedIndex(owner);
        _tentativeIndex = selectedIndex >= 0 ? selectedIndex : 0;
        _pressedIndex = -1;
        using (ControlFrame prepared = controls.Capture()) { }
        if (!OpeningIsCurrent(context)) return false;
        return _rows.Length != 0;
    }

    private StyleSheet[]? SnapshotOwnerThemeStyleSheets()
    {
        for (UiElement? current = _owner; current is not null; current = current.Parent)
            if (current is UiRoot root) return root.ThemeStyleSheets.ToArray();
        return null;
    }

    private bool UpdateOverlay(LogicalBounds content, Func<bool>? continuation = null)
        => UpdateOverlay(content, continuation, retainFrame: false, out _);

    private bool UpdateOverlay(LogicalBounds content, Func<bool>? continuation, bool retainFrame, out ControlFrame? frame)
    {
        frame = null;
        ControlCoordinator? controls = _controls;
        if (controls is null) return false;
        controls.Update(Bounds);
        if (continuation is not null && !continuation()) return false;
        if (!ReferenceEquals(_controls, controls) || _operation is not { } operation || !IsHostCurrent(operation)) return false;
        if (continuation is not null && !continuation()) return false;
        long contentRevision = controls.ContentRevision;
        ControlFrame? captured = controls.Capture();
        try
        {
            if (!retainFrame)
            {
                ControlFrame? prepared = captured;
                captured = null;
                prepared?.Dispose();
            }
            if (continuation is not null && !continuation()) return false;
            if (!ReferenceEquals(_controls, controls) || !IsHostCurrent(operation)) return false;
            if (continuation is not null && !continuation()) return false;
            if (!content.Contains(Bounds.X, Bounds.Y) || Bounds.Right > content.Right || Bounds.Bottom > content.Bottom) return false;
            if (retainFrame && controls.ContentRevision != contentRevision) return false;
            frame = captured;
            captured = null;
            return true;
        }
        finally { captured?.Dispose(); }
    }

    private bool ObserveBeforeInput(DropDownOperationContext context, Func<bool>? continuation = null)
    {
        context.UpdateMainLayout();
        if (continuation is not null && !continuation()) return false;
        if (!IsCurrent(context, checkFocus: false, continuation))
        {
            if (continuation is not null && !continuation()) return false;
            Dismiss(context, restoreFocus: false);
            return false;
        }
        if (!UpdateOverlay(context.ContentBounds, continuation))
        {
            if (continuation is not null && !continuation()) return false;
            Dismiss(context, restoreFocus: false);
            return false;
        }
        if (!IsCurrent(context, checkFocus: false, continuation))
        {
            if (continuation is not null && !continuation()) return false;
            Dismiss(context, restoreFocus: false);
            return false;
        }
        return true;
    }

    private bool IsCurrent(DropDownOperationContext context, bool checkFocus, Func<bool>? continuation = null)
    {
        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (_disposed || _cancelRequested || owner is null || request is null || request.IsCancelled) return false;
        if (!IsHostCurrent(context)) return false;
        if (continuation is not null && !continuation()) return false;
        if (owner.IsDisposed || owner.AttachmentVersion != request.AttachmentVersion ||
            context.MainCoordinator.DropDownOwnerRevision(owner) != request.SelectionRevision || owner is DropDownList { IsPressed: true }) return false;
        if (continuation is not null && !continuation()) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (continuation is not null && !continuation()) return false;
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
            facts.GeometryRevision != _geometryRevision) return false;
        var mainFocus = context.MainCoordinator.CaptureKeyboardFocus();
        if (continuation is not null && !continuation()) return false;
        if (mainFocus.FocusRevision != request.FocusRevision || !ReferenceEquals(mainFocus.Control, request.FocusTarget) ||
            mainFocus.AttachmentVersion != request.FocusAttachmentVersion) return false;
        if (checkFocus && request.Invocation == DropDownInvocation.Keyboard && !facts.KeyboardFocused) return false;
        if (!context.MainCoordinator.TryGetDropDownOwnerPlacement(owner, out LogicalBounds bounds, out LogicalBounds clip)) return false;
        if (continuation is not null && !continuation()) return false;
        if (!MatchesAnchor(bounds, clip) || !request.IsAnchorCurrent()) return false;
        if (continuation is not null && !continuation()) return false;
        if (!context.MainCoordinator.IsDropDownRequestCurrent(request)) return false;
        if (continuation is not null && !continuation()) return false;
        var finalFocus = context.MainCoordinator.CaptureKeyboardFocus();
        if (continuation is not null && !continuation()) return false;
        if (!context.MainCoordinator.IsDropDownRequestCurrent(request)) return false;
        if (continuation is not null && !continuation()) return false;
        facts = context.ReadHostFacts();
        if (continuation is not null && !continuation()) return false;
        long finalFocusRevision = context.MainCoordinator.KeyboardFocusRevision;
        return finalFocusRevision == request.FocusRevision && finalFocus.FocusRevision == finalFocusRevision &&
            ReferenceEquals(finalFocus.Control, request.FocusTarget) && finalFocus.AttachmentVersion == request.FocusAttachmentVersion &&
            facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent &&
            facts.GeometryRevision == _geometryRevision && !owner.IsDisposed &&
            owner.AttachmentVersion == request.AttachmentVersion && context.MainCoordinator.DropDownOwnerRevision(owner) == request.SelectionRevision;
    }

    private static int ChoiceCount(UiElement owner) => owner switch
    {
        DropDownList list => list.Options.Count,
        ComboBox combo => combo.Items.Count,
        _ => 0
    };

    private static string ChoiceCaption(UiElement owner, int index) => owner switch
    {
        DropDownList list => list.Options[index].Text,
        ComboBox combo => combo.Items[index],
        _ => throw new InvalidOperationException("The dropdown owner has no choices.")
    };

    private int SelectedIndex(UiElement owner) => owner switch
    {
        DropDownList list => list.SelectedIndex,
        ComboBox combo => combo.SelectedIndex,
        _ => -1
    };

    private bool MatchesAnchor(LogicalBounds bounds, LogicalBounds clip) =>
        _request is { } request && bounds == request.AnchorBounds && clip == request.AnchorClip;

    private bool IsHostCurrent(DropDownOperationContext context) => !_disposed && !_cancelRequested && IsHostAlive(context) &&
        context.ReadHostFacts().GeometryRevision == context.GeometryRevision;

    private bool IsHostAlive(DropDownOperationContext context)
    {
        DropDownHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent &&
            ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator);
    }

    private bool OpeningIsCurrent(DropDownOperationContext context) => _busy && _opening && !_cancelRequested &&
        ReferenceEquals(_operation, context) && IsCurrent(context, checkFocus: false);

    private void MoveTentative(int delta)
    {
        int count = _owner is null ? 0 : ChoiceCount(_owner);
        if (count == 0) return;
        int next = _tentativeIndex < 0 ? (delta > 0 ? 0 : count - 1) : Math.Clamp(_tentativeIndex + delta, 0, count - 1);
        SetTentative(next);
    }

    private bool SetTentative(int index, bool resetTypeAhead = true)
    {
        ControlCoordinator? controls = _controls;
        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        long sessionVersion = _sessionVersion;
        if (owner is null || request is null || controls is null || _rows.Length == 0) return false;
        index = Math.Clamp(index, 0, _rows.Length - 1);
        if (index == _tentativeIndex) return true;
        Button row = _rows[index];
        int previous = _tentativeIndex;
        if (resetTypeAhead) ResetTypeAhead();
        long typeAheadRevision = _typeAheadRevision;
        _tentativeIndex = index;
        unchecked { _tentativeRevision++; }
        long tentativeRevision = _tentativeRevision;
        if (!ApplyTentativeStyleIfCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        if (!ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        bool revealed = controls.RevealAndSetKeyboardTarget(row);
        if (!ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        bool placed = revealed && controls.TryGetDisplayPlacement(row, out _, out _);
        if (!ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        if (!placed)
        {
            if (ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision))
            {
                _tentativeIndex = previous;
                unchecked { _tentativeRevision++; }
                long rollbackRevision = _tentativeRevision;
                ApplyTentativeStyleIfCurrent(controls, owner, request, sessionVersion, previous, rollbackRevision, typeAheadRevision);
            }
            return false;
        }
        if (!ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        _operation?.RequestRepaint();
        if (!ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        return true;
    }

    private bool TextRouteStateCurrent(ControlCoordinator? controls, UiElement owner, DropDownOpenRequest request,
        long sessionVersion, int tentativeIndex, long tentativeRevision, long typeAheadRevision,
        string typeAheadPrefix, long typeAheadLastInputAt) =>
        IsOpen && (owner is ComboBox or DropDownList) && ReferenceEquals(_controls, controls) && ReferenceEquals(_owner, owner) && ReferenceEquals(_request, request) &&
        !owner.IsDisposed && owner.IsEnabled && owner.AttachmentVersion == request.AttachmentVersion && !request.IsCancelled &&
        !_disposed && !_cancelRequested &&
        _sessionVersion == sessionVersion && _tentativeIndex == tentativeIndex && _tentativeRevision == tentativeRevision &&
        _typeAheadRevision == typeAheadRevision && _typeAheadPrefix == typeAheadPrefix &&
        _typeAheadLastInputAt == typeAheadLastInputAt;

    private bool ControlsCurrent(ControlCoordinator controls, UiElement owner, DropDownOpenRequest request,
        long sessionVersion, int index, long tentativeRevision, long typeAheadRevision) =>
        ReferenceEquals(_controls, controls) && ReferenceEquals(_owner, owner) && ReferenceEquals(_request, request) &&
        !_busy && _sessionVersion == sessionVersion && _tentativeIndex == index && _tentativeRevision == tentativeRevision &&
        _typeAheadRevision == typeAheadRevision && !owner.IsDisposed && owner.AttachmentVersion == request.AttachmentVersion &&
        !request.IsCancelled && !_disposed && !_cancelRequested;

    private bool ApplyTentativeStyleIfCurrent(ControlCoordinator controls, UiElement owner, DropDownOpenRequest request,
        long sessionVersion, int index, long tentativeRevision, long typeAheadRevision, bool opening = false)
    {
        for (int i = 0; i < _rows.Length; i++)
        {
            if (!TentativeStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision, opening)) return false;
            Button row = _rows[i];
            bool selected = i == index;
            bool hasClass = row.Classes.Contains("menu-selected", StringComparer.Ordinal);
            if (selected != hasClass)
            {
                if (selected) row.AddClass("menu-selected");
                else row.RemoveClass("menu-selected");
            }
            if (!TentativeStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision, opening)) return false;
        }
        return true;
    }

    private bool OpeningStateCurrent(ControlCoordinator controls, UiElement owner, DropDownOpenRequest request,
        long sessionVersion, int index, long tentativeRevision, long typeAheadRevision) =>
        _busy && _opening && ReferenceEquals(_controls, controls) && ReferenceEquals(_owner, owner) && ReferenceEquals(_request, request) &&
        _sessionVersion == sessionVersion && _tentativeIndex == index && _tentativeRevision == tentativeRevision &&
        _typeAheadRevision == typeAheadRevision && !owner.IsDisposed && owner.AttachmentVersion == request.AttachmentVersion &&
        !request.IsCancelled && !_disposed && !_cancelRequested;

    private bool TentativeStateCurrent(ControlCoordinator controls, UiElement owner, DropDownOpenRequest request,
        long sessionVersion, int index, long tentativeRevision, long typeAheadRevision, bool opening) =>
        opening ? OpeningStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision) :
            ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision);

    private bool RevealAndFocus(int index)
    {
        if ((uint)index >= (uint)_rows.Length || _controls is null || _viewport is null) return false;
        Button row = _rows[index];
        ControlCoordinator controls = _controls;
        long sessionVersion = _sessionVersion;
        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        long tentativeRevision = _tentativeRevision;
        long typeAheadRevision = _typeAheadRevision;
        if (owner is null || request is null || !OpeningStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        if (!controls.RevealAndSetKeyboardTarget(row) || !OpeningStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        if (!ApplyTentativeStyleIfCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision, opening: true)) return false;
        if (!OpeningStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        bool placed = controls.TryGetDisplayPlacement(row, out _, out _);
        return OpeningStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision) && placed;
    }

    private static bool IsWellFormedText(string text)
    {
        ReadOnlySpan<char> remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out int consumed) != OperationStatus.Done) return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    private static bool IsSingleTextElement(string text) => text.Length != 0 && StringInfo.ParseCombiningCharacters(text).Length == 1;

    private void ResetTypeAhead()
    {
        _typeAheadPrefix = string.Empty;
        _typeAheadLastInputAt = 0;
        unchecked { _typeAheadRevision++; }
    }

    private void UpdateTentativeFromPointer(double x, double y)
    {
        ControlCoordinator? controls = _controls;
        ScrollBar? scrollBar = _scrollBar;
        if (controls is not null && scrollBar is not null && controls.HasMouseInteraction &&
            ReferenceEquals(controls.CaptureMenuInputState().ActiveControl, scrollBar))
        {
            controls.PointerMoved(x, y);
            return;
        }
        int index = FindRowAt(x, y);
        if (index >= 0) SetTentative(index);
        else _controls?.PointerMoved(x, y);
    }

    private int FindRowAt(double x, double y)
    {
        ControlCoordinator? controls = _controls;
        if (controls is null || !Bounds.Contains(x, y)) return -1;
        for (int i = 0; i < _rows.Length; i++)
            if (controls.TryGetDisplayPlacement(_rows[i], out LogicalBounds bounds, out LogicalBounds clip) &&
                bounds.Contains(x, y) && clip.Contains(x, y)) return i;
        return -1;
    }

    private bool RestoreMainFocus(DropDownOperationContext context, bool restore)
    {
        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (!_suspendedMainFocus) return IsHostCurrent(context);
        _suspendedMainFocus = false;
        DropDownHostFacts facts = context.ReadHostFacts();
        bool hostOwnsFocus = facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.KeyboardFocused &&
            ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator);
        if (!hostOwnsFocus) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        bool ownerTargetWasCurrent = restore && _mainFocusSuspensionSucceeded && owner is not null && request is not null &&
            !owner.IsDisposed && owner.AttachmentVersion == request.AttachmentVersion &&
            focus.FocusRevision == _suspendedFocusRevision && ReferenceEquals(focus.Control, request.FocusTarget) &&
            focus.AttachmentVersion == request.FocusAttachmentVersion;
        facts = context.ReadHostFacts();
        hostOwnsFocus = facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.KeyboardFocused &&
            ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator);
        if (!hostOwnsFocus) return false;
        context.MainCoordinator.SetKeyboardFocus(true);
        facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
            !ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator))
        {
            if (facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent &&
                ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator))
                context.MainCoordinator.SetKeyboardFocus(false, ControlCoordinator.NumericFocusDisposition.Preserve);
            return false;
        }
        if (!restore) return IsHostCurrent(context);
        if (!ownerTargetWasCurrent || owner is null || request is null || !request.IsAnchorCurrent()) return false;
        var restoredFocus = context.MainCoordinator.CaptureKeyboardFocus();
        if (!request.IsAnchorCurrent()) return false;
        facts = context.ReadHostFacts();
        long expectedRestoredFocusRevision = unchecked(_suspendedFocusRevision + 1);
        _restoredFocusRevision = context.MainCoordinator.KeyboardFocusRevision;
        return _restoredFocusRevision == expectedRestoredFocusRevision && restoredFocus.FocusRevision == _restoredFocusRevision &&
            ReferenceEquals(restoredFocus.Control, request.FocusTarget) && restoredFocus.AttachmentVersion == request.FocusAttachmentVersion &&
            facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.KeyboardFocused &&
            facts.GeometryRevision == _geometryRevision && owner.AttachmentVersion == request.AttachmentVersion &&
            !owner.IsDisposed;
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls;
        UiRoot? root = _root;
        _controls = null; _root = null; _viewport = null; _column = null; _scrollBar = null; _rows = [];
        _choiceCaptions = [];
        ResetTypeAhead();
        _tentativeIndex = _pressedIndex = -1;
        unchecked { _tentativeRevision++; }
        try { controls?.Dispose(); }
        finally { root?.Dispose(); }
    }

    private void ClearActiveState()
    {
        DropDownOpenRequest? request = _request;
        if (request is not null) request.Cancelled = null;
        _request = null;
        _retiredRequest = request;
        _operation = null;
        _geometryRevision = 0;
        _suspendedMainFocus = false;
        _mainFocusSuspensionSucceeded = false;
        _suspendedFocusRevision = 0;
        _restoredFocusRevision = 0;
        _busy = _opening = _cancelRequested = false;
    }

    internal void RequestCancelled()
    {
        DropDownOperationContext? operation = _operation;
        if (operation is null) { _cancelRequested = true; return; }
        Dismiss(operation, restoreFocus: false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancelRequested = true;
        if (_busy) return;
        _busy = true;
        CancelConsumedReleases();
        try { RetireOverlay(); }
        finally
        {
            try { ClearActiveState(); }
            finally { _retiredRequest = null; _owner = null; _busy = false; }
        }
    }
}
