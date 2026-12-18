using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Buffers;
using System.Globalization;
using System.Text;

namespace Gubb.Ui;

internal enum DropDownKey { Other, Space, Enter, Escape, Up, Down, Left, Right, Home, End, PageUp, PageDown, Backspace, Delete, Tab }
internal enum DropDownPointerEvent { Move, Leave, Press, Release }
internal enum DropDownRoute { ContinueContent, Consumed, Cancel, CancelContinueTab, CancelContinueNative, Commit }
internal readonly record struct DropDownRouteResult(DropDownRoute Route);
internal enum DropDownOpenResult { Opened, Busy, Unavailable, InvalidOwner, NoItems, InsufficientRoom }
internal interface IDropDownPopupSession : IDisposable
{
    UiElement Owner { get; }
    bool IsOpen { get; }
    bool IsModal { get; }
    bool HasConsumedReleases { get; }
    bool HasTrackedPointerPress { get; }
    ControlCoordinator? Controls { get; }
    LogicalBounds Bounds { get; }
    long GeometryRevision { get; }
    bool CanContinueContentInput(DropDownOperationContext context);
    DropDownOpenResult TryOpen(DropDownOperationContext context);
    bool Observe(DropDownOperationContext context);
    DropDownRouteResult RouteKey(DropDownOperationContext context, DropDownKey key, bool repeat,
        bool shift, bool control, bool alt, bool super);
    DropDownRouteResult RouteKeyRelease(DropDownOperationContext context, DropDownKey key);
    DropDownRouteResult RouteText(DropDownOperationContext? context, string text, bool repeat,
        bool control, bool alt, bool super);
    DropDownRouteResult RoutePointer(DropDownOperationContext context, DropDownPointerEvent input,
        MenuPointerButton button, double x, double y, bool canContinueNativeInput);
    DropDownRouteResult RouteWheel(DropDownOperationContext context, double x, double y, double dx, double dy, bool shift);
    bool ConsumeMatchingRelease(MenuPointerButton button);
    bool HasConsumedRelease(MenuPointerButton button);
    void CancelConsumedReleases();
    bool Dismiss(DropDownOperationContext context, bool restoreFocus);
    bool CommitPending(DropDownOperationContext context);
    ControlFrame? Capture(Func<bool> isCurrentSession);
}
internal readonly record struct DropDownHostFacts(bool HostAlive, bool AcceptingInput, bool KeyboardFocused,
    bool NativeGestureActive, bool NativeInputBlocked, bool MainCoordinatorCurrent, long GeometryRevision);
internal sealed record DropDownOperationContext(ControlCoordinator MainCoordinator, LogicalBounds ContentBounds,
    bool GeometryKnown, long GeometryRevision, Func<DropDownHostFacts> ReadHostFacts, Action UpdateMainLayout,
    Action EndNativeOwnership, Action RequestRepaint, Action BeforeSelectionCommit);

/// <summary>Owns the private, in-content overlay for one DropDownList activation request.</summary>
internal sealed class DropDownListSession : IDropDownPopupSession
{
    private sealed record TestingRowReceipt(DropDownListSession Owner, long SessionVersion, long OwnerIdentity, long OwnerAttachment,
        long PopupGeneration, int Index, string Label, ControlCoordinator Controls, Button Row,
        long RowAttachment, LogicalBounds Bounds, LogicalBounds Clip, LogicalBounds Visible,
        LogicalBounds PopupBounds);

    private static long _testingPopupGeneration;
    private readonly record struct PopupMetrics(PopupInsets PanePadding, double ScrollbarWidth,
        double PaneBorderHorizontal, double PaneBorderVertical, double MinimumRowHeight, double ExplicitRowHeight, double PaddingLeft, double PaddingRight,
        double PaddingTop, double PaddingBottom, string? FontFamily, double FontSize, FontWeight FontWeight)
    {
        internal static bool TryCapture(LogicalBounds viewport, IReadOnlyList<StyleSheet> themes,
            IReadOnlyList<StyleSheet> authors, out PopupMetrics metrics)
        {
            metrics = default;
            if (viewport.Width <= 0 || viewport.Height <= 0 || !double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height))
                return false;
            var root = new UiRoot();
            try
            {
                root.AddClass("gubb-popup");
                root.AddClass("gubb-dropdown-popup");
                if (themes.Count > 0) root.AddClass("gubb-popup-themed");
                root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. themes]);
                root.SetStyleSheets(authors);
                var pane = new UiElement();
                pane.AddClass("gubb-dropdown-pane");
                root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
                pane.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
                var viewportNode = new ScrollViewport();
                viewportNode.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                viewportNode.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
                var column = new UiElement();
                column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                var row = new Button("");
                row.SetFrameworkThemeFace(false);
                row.AddClass("menu-item");
                row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                row.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
                row.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
                row.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
                row.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
                row.LocalStyle.Set(LayoutProperties.MarginBottom, 0d);
                column.AddChild(row);
                var scrollbar = new ScrollBar(viewportNode);
                scrollbar.AddClass("gubb-popup-scrollbar");
                pane.AddChild(viewportNode);
                pane.AddChild(scrollbar);
                viewportNode.AddChild(column);
                root.AddChild(pane);
                _ = new StyleResolver().Update(root, viewport.Width, viewport.Height);

                if (HasMetricDiagnostic(root, pane, "padding", "padding-top", "padding-right", "padding-bottom", "padding-left") ||
                    HasMetricDiagnostic(root, scrollbar, "width") ||
                    HasMetricDiagnostic(root, row, "min-height", "height", "padding", "padding-top", "padding-right",
                        "padding-bottom", "padding-left", "font", "font-family", "font-size", "font-weight") ||
                    !PopupInsets.TryRead(pane, out PopupInsets panePadding) ||
                    HasMetricDiagnostic(root, pane, "border", "border-width", "border-left-width", "border-right-width", "border-top-width", "border-bottom-width") ||
                    !TryPixels(scrollbar, LayoutProperties.Width, out double scrollbarWidth, allowZero: true) ||
                    !TryPixelsOrAuto(row, LayoutProperties.MinHeight, out double minimumRowHeight) ||
                    !TryNonNegative(row, LayoutProperties.PaddingLeft, out double paddingLeft) ||
                    !TryNonNegative(row, LayoutProperties.PaddingRight, out double paddingRight) ||
                    !TryNonNegative(row, LayoutProperties.PaddingTop, out double paddingTop) ||
                    !TryNonNegative(row, LayoutProperties.PaddingBottom, out double paddingBottom) ||
                    !row.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> height) ||
                    !row.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> fontSize) ||
                    !row.TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight) ||
                    !row.TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> fontFamily) ||
                    !double.IsFinite(fontSize.Value) || fontSize.Value <= 0) return false;
                double explicitRowHeight;
                if (height.Value.Kind == LayoutLengthKind.Auto) explicitRowHeight = 0;
                else if (height.Value.Kind == LayoutLengthKind.Pixels) explicitRowHeight = height.Value.Value;
                else return false;
                if (!double.IsFinite(explicitRowHeight) || explicitRowHeight < 0) return false;
                (double paneBorderHorizontal, double paneBorderVertical) = BlockLayout.BorderExtents(pane);
                if (!double.IsFinite(paneBorderHorizontal) || !double.IsFinite(paneBorderVertical)) return false;
                metrics = new(panePadding, scrollbarWidth, paneBorderHorizontal, paneBorderVertical,
                    minimumRowHeight, explicitRowHeight, paddingLeft,
                    paddingRight, paddingTop, paddingBottom, fontFamily.Value, fontSize.Value, fontWeight.Value);
                return true;
            }
            finally { root.Dispose(); }
        }

        private static bool TryPixels(UiElement element, StyleProperty<LayoutLength> property, out double value, bool allowZero = false)
        {
            value = 0;
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> style)) return false;
            LayoutLength length = style.Value;
            value = length.Value;
            return length.Kind == LayoutLengthKind.Pixels && double.IsFinite(value) && (allowZero ? value >= 0 : value > 0);
        }

        private static bool TryPixelsOrAuto(UiElement element, StyleProperty<LayoutLength> property, out double value)
        {
            value = 0;
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> style)) return false;
            LayoutLength length = style.Value;
            if (length.Kind == LayoutLengthKind.Auto) return true;
            value = length.Value;
            return length.Kind == LayoutLengthKind.Pixels && double.IsFinite(value) && value >= 0;
        }

        private static bool TryNonNegative(UiElement element, StyleProperty<double> property, out double value)
        {
            value = 0;
            return element.TryGetEffectiveStyle(property, out EffectiveStyle<double> style) &&
                (value = style.Value) >= 0 && double.IsFinite(value);
        }

        private static bool HasMetricDiagnostic(UiRoot root, UiElement element, params string[] properties) =>
            root.StyleDiagnosticsTruncated || root.StyleDiagnostics.Any(diagnostic =>
                ReferenceEquals(diagnostic.Element, element) && properties.Contains(diagnostic.PropertyName, StringComparer.Ordinal));
    }

    private UiElement? _owner;
    private DropDownOpenRequest? _request;
    private UiRoot? _root;
    private ControlCoordinator? _controls;
    private ScrollViewport? _viewport;
    private UiElement? _column;
    private ScrollBar? _scrollBar;
    private Button[] _rows = [];
    private int[] _choiceIndices = [];
    private int _tentativeIndex = -1;
    private int _pressedIndex = -1;
    private (int Index, long Version)? _pendingCommit;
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

    public LogicalBounds Bounds { get; private set; }
    public ControlCoordinator? Controls => _controls;
    public bool IsOpen => _controls is not null && !_busy;
    public bool IsModal => _controls is not null || _busy;
    internal bool IsSuggestions => _request?.IsSuggestions == true;

    public bool CanContinueContentInput(DropDownOperationContext context)
    {
        if (!IsModal || _request is not { IsSuggestions: true } request || _owner is null || _busy) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.AcceptingInput && facts.KeyboardFocused && !facts.NativeGestureActive &&
            !facts.NativeInputBlocked && facts.MainCoordinatorCurrent && IsCurrent(context, checkFocus: true);
    }
    internal bool IsTransitioning => _busy;
    internal bool IsOpening => _busy && _opening;
    public UiElement Owner => _owner ?? throw new ObjectDisposedException(nameof(DropDownListSession));
    public long GeometryRevision => _geometryRevision;
    internal long TestingPopupGeneration => _testingPopupGenerationValue;
    internal long AccessibilityVersion => _sessionVersion;
    internal bool TestingObservationLayoutReady => _controls is { HasCompletedObservationLayout: true };
    internal int TestingTentativeIndex => (uint)_tentativeIndex < (uint)_choiceIndices.Length ? _choiceIndices[_tentativeIndex] : -1;
    internal bool HasTestingPointerOwner => _pressedIndex >= 0 || _controls?.HasInputOwner == true;
    internal bool ValidateTestingPopup(long ownerIdentity, long ownerAttachment, long popupGeneration) =>
        IsOpen && _operation is { } operation && IsCurrent(operation, checkFocus: false) &&
        _owner is ComboBox owner && _request is { } request && !owner.IsDisposed &&
        owner.TestingIdentity == ownerIdentity && owner.AttachmentVersion == ownerAttachment &&
        request.AttachmentVersion == ownerAttachment &&
        _testingPopupGenerationValue == popupGeneration;
    public bool HasConsumedReleases => _consumedReleases.Count > 0;

    internal bool TryGetTestingSnapshot(out PopupComboTestingSnapshot? snapshot)
    {
        snapshot = null;
        if (_owner is not ComboBox owner || !IsOpen || _controls is not { HasCompletedObservationLayout: true } controls ||
            _request is not { } request || _operation is not { } operation || !IsCurrent(operation, checkFocus: false) ||
            owner.IsDisposed || owner.AttachmentVersion != request.AttachmentVersion ||
            _choiceCaptions.Length != _rows.Length || _choiceIndices.Length != _rows.Length) return false;
        long sessionVersion = _sessionVersion;
        long ownerIdentity = owner.TestingIdentity;
        long ownerAttachment = owner.AttachmentVersion;
        long popupGeneration = _testingPopupGenerationValue;
        int tentativeIndex = _tentativeIndex;
        PopupComboTestingRow[] rows = EnumerateTestingRows(controls, owner).ToArray();
        if (!IsCurrent(operation, checkFocus: false) || !IsOpen || !ReferenceEquals(_operation, operation) ||
            !ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion ||
            !ReferenceEquals(_owner, owner) || owner.IsDisposed || owner.TestingIdentity != ownerIdentity ||
            owner.AttachmentVersion != ownerAttachment || _testingPopupGenerationValue != popupGeneration ||
            _tentativeIndex != tentativeIndex || _request?.AttachmentVersion != ownerAttachment) return false;
        int sourceTentativeIndex = (uint)tentativeIndex < (uint)_choiceIndices.Length ? _choiceIndices[tentativeIndex] : -1;
        snapshot = new(ownerIdentity, ownerAttachment, popupGeneration, sourceTentativeIndex, Array.AsReadOnly(rows));
        return true;
    }

    private IEnumerable<PopupComboTestingRow> EnumerateTestingRows(ControlCoordinator controls, ComboBox owner)
    {
        for (int index = 0; index < _rows.Length; index++)
        {
            Button row = _rows[index];
            bool hasPlacement = controls.TryGetDisplayPlacement(row, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true);
            LogicalBounds visible = hasPlacement ? bounds.Intersect(clip).Intersect(Bounds) : default;
            object? receipt = hasPlacement
                ? new TestingRowReceipt(this, _sessionVersion, owner.TestingIdentity, owner.AttachmentVersion,
                    _testingPopupGenerationValue, index, _choiceCaptions[index], controls, row,
                    row.AttachmentVersion, bounds, clip, visible, Bounds)
                : null;
            yield return new(_choiceIndices[index], _choiceCaptions[index], row.AttachmentVersion, hasPlacement,
                bounds, clip, visible, Bounds, receipt);
        }
    }

    internal bool OwnsTestingComboBoxHit(object? opaqueReceipt, double x, double y)
    {
        if (opaqueReceipt is not TestingRowReceipt receipt || !IsTestingReceiptCurrent(receipt) ||
            !receipt.Visible.Contains(x, y)) return false;
        return receipt.Controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _,
            completedLayoutOnly: true) && ReferenceEquals(hit, receipt.Row) && IsTestingReceiptCurrent(receipt);
    }

    internal bool TryGetAccessibilityChoice(int index, out string caption, out LogicalBounds bounds,
        out LogicalBounds visible, out int displayedRowIndex, out long rowAttachment, out long sessionVersion)
    {
        caption = string.Empty; bounds = visible = default; displayedRowIndex = -1; rowAttachment = sessionVersion = 0;
        int rowIndex = Array.IndexOf(_choiceIndices, index);
        if (!IsOpen || _controls is not { HasCompletedObservationLayout: true } controls ||
            _operation is not { } operation || !IsCurrent(operation, checkFocus: false) ||
            rowIndex < 0 || _rows.Length != _choiceCaptions.Length || _rows.Length != _choiceIndices.Length ||
            _rows[rowIndex].IsDisposed || _rows[rowIndex].IsDetaching ||
            !controls.TryGetDisplayPlacement(_rows[rowIndex], out bounds, out LogicalBounds clip)) return false;
        visible = bounds.Intersect(clip).Intersect(Bounds);
        if (visible.Width <= 0 || visible.Height <= 0 || visible != bounds) return false;
        double x = visible.X + visible.Width / 2, y = visible.Y + visible.Height / 2;
        if (!controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _, completedLayoutOnly: true) ||
            !ReferenceEquals(hit, _rows[rowIndex]) || !IsCurrent(operation, checkFocus: false)) return false;
        caption = _choiceCaptions[rowIndex];
        displayedRowIndex = rowIndex;
        rowAttachment = _rows[rowIndex].AttachmentVersion;
        sessionVersion = _sessionVersion;
        return true;
    }

    internal bool TryGetAccessibilityCommit(UiElement owner, int index, long expectedRowAttachment,
        long expectedPopupGeneration, long expectedSessionVersion, out int displayedRowIndex)
    {
        displayedRowIndex = -1;
        if (!ReferenceEquals(_owner, owner) || !IsOpen || _testingPopupGenerationValue != expectedPopupGeneration ||
            _sessionVersion != expectedSessionVersion || !owner.IsEnabled || owner.IsDisposed || owner.HasDetachingNodeInSubtree() ||
            !TryGetAccessibilityChoice(index, out _, out _, out _, out int rowIndex, out long rowAttachment, out _) ||
            rowAttachment != expectedRowAttachment || (uint)index >= (uint)owner.DropDownChoiceCount) return false;
        displayedRowIndex = rowIndex;
        return true;
    }

    internal bool TryGetTestingComboBoxRow(PopupComboTestingTarget target,
        out PopupComboTestingRow? current, out PopupTestingFailure failure)
    {
        current = null;
        failure = PopupTestingFailure.None;
        if (_owner is not ComboBox owner || !IsOpen || _controls is not { HasCompletedObservationLayout: true } controls ||
            _request is not { } request || _operation is not { } operation || !IsCurrent(operation, checkFocus: false))
        { failure = PopupTestingFailure.PopupClosed; return false; }
        if (owner.IsDisposed || owner.TestingIdentity != target.OwnerIdentity || owner.AttachmentVersion != target.OwnerAttachment ||
            request.AttachmentVersion != target.OwnerAttachment)
        { failure = PopupTestingFailure.OwnerChanged; return false; }
        if (_testingPopupGenerationValue != target.PopupGeneration)
        { failure = PopupTestingFailure.PopupGenerationChanged; return false; }
        int rowIndex = Array.IndexOf(_choiceIndices, target.Index);
        if (rowIndex < 0 || _rows[rowIndex].AttachmentVersion != target.RowAttachment ||
            !controls.TryGetDisplayPlacement(_rows[rowIndex], out LogicalBounds bounds, out LogicalBounds clip))
        { failure = PopupTestingFailure.GeometryChanged; return false; }
        LogicalBounds visible = bounds.Intersect(clip).Intersect(Bounds);
        current = new(target.Index, _choiceCaptions[rowIndex], target.RowAttachment, true, bounds, clip, visible, Bounds,
            new TestingRowReceipt(this, _sessionVersion, owner.TestingIdentity, owner.AttachmentVersion,
                _testingPopupGenerationValue, rowIndex, _choiceCaptions[rowIndex], controls, _rows[rowIndex],
                target.RowAttachment, bounds, clip, visible, Bounds));
        return true;
    }

    internal PopupComboTestingHitFacts ObserveTestingComboBoxHit(object? opaqueReceipt, double x, double y)
    {
        if (opaqueReceipt is not TestingRowReceipt receipt || !IsTestingReceiptCurrent(receipt))
            return new(false, false);
        bool hitOwned = receipt.Visible.Contains(x, y) &&
            receipt.Controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _,
                completedLayoutOnly: true) && ReferenceEquals(hit, receipt.Row);
        bool current = IsTestingReceiptCurrent(receipt);
        return new(current, hitOwned && current);
    }

    private bool IsTestingReceiptCurrent(TestingRowReceipt receipt)
    {
        if (!ReferenceEquals(receipt.Owner, this) || !IsOpen || _owner is not ComboBox owner || _request is not { } request ||
            _operation is not { } operation || !IsCurrent(operation, checkFocus: false) ||
            receipt.SessionVersion != _sessionVersion || receipt.OwnerIdentity != owner.TestingIdentity ||
            receipt.OwnerAttachment != owner.AttachmentVersion || receipt.OwnerAttachment != request.AttachmentVersion ||
            receipt.PopupGeneration != _testingPopupGenerationValue || (uint)receipt.Index >= (uint)_rows.Length ||
            !ReferenceEquals(receipt.Controls, _controls) || !ReferenceEquals(receipt.Row, _rows[receipt.Index]) ||
            !string.Equals(receipt.Label, _choiceCaptions[receipt.Index], StringComparison.Ordinal) ||
            receipt.RowAttachment != receipt.Row.AttachmentVersion || receipt.Row.IsDisposed || receipt.Row.IsDetaching ||
            receipt.PopupBounds != Bounds) return false;
        return receipt.Controls.TryGetDisplayPlacement(receipt.Row, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true) && bounds == receipt.Bounds && clip == receipt.Clip &&
            bounds.Intersect(clip).Intersect(Bounds) == receipt.Visible;
    }

    internal DropDownListSession(DropDownOpenRequest request, PlainTextPreparer? prepareText,
        TextContentMeasurer? measureText, Action changed)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        request.Cancelled = RequestCancelled;
        _owner = request.Owner;
        _prepareText = prepareText;
        _measureText = measureText;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public DropDownOpenResult TryOpen(DropDownOperationContext context)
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
        _choiceIndices = request.SourceIndices ?? Enumerable.Range(0, _owner.DropDownChoiceCount).ToArray();
        bool opened = false;
        try
        {
            if (!IsOpeningAdmissionCurrent(context, request, out DropDownHostFacts facts)) return DropDownOpenResult.Unavailable;
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
                facts.NativeGestureActive || facts.NativeInputBlocked) return DropDownOpenResult.Unavailable;
            if (ChoiceCount(_owner) == 0) return DropDownOpenResult.NoItems;

            context.UpdateMainLayout();
            if (!IsCurrent(context, true, out LogicalBounds ownerBounds, out _))
                return DropDownOpenResult.InvalidOwner;

            if (!TryBuildOverlay(context, ownerBounds))
                return DropDownOpenResult.InsufficientRoom;
            if (!SettleMainLayoutAfterExternalWork(context, _owner, request) ||
                !IsCurrent(context, checkFocus: true)) return DropDownOpenResult.Unavailable;

            if (!request.IsSuggestions)
            {
                _suspendedMainFocus = true;
                _suspendedFocusRevision = request.FocusRevision;
                bool suspended = request.TrySuspendMainKeyboardFocus();
                _suspendedFocusRevision = request.FocusRevision;
                _mainFocusSuspensionSucceeded = suspended;
                if (!suspended) return DropDownOpenResult.Unavailable;
                if (!SettleMainLayoutAfterExternalWork(context, _owner, request)) return DropDownOpenResult.Unavailable;
            }
            if (!IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
            if (_tentativeIndex >= 0 && !RevealAndFocus(_tentativeIndex)) return DropDownOpenResult.Unavailable;
            if (!SettleMainLayoutAfterExternalWork(context, _owner, request)) return DropDownOpenResult.Unavailable;
            if (!IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
            context.RequestRepaint();
            if (!SettleMainLayoutAfterExternalWork(context, _owner, request)) return DropDownOpenResult.Unavailable;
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

    public bool Observe(DropDownOperationContext context)
    {
        if (_busy) return true;
        if (_controls is null) return false;
        _busy = true;
        _operation = context;
        bool keepOpen = false;
        try
        {
            context.UpdateMainLayout();
            if (IsCurrent(context, checkFocus: false) && UpdateOverlay(context.ContentBounds))
                keepOpen = SettleMainLayoutAfterExternalWork(context, _owner, _request) &&
                    IsCurrent(context, checkFocus: false);
            return keepOpen;
        }
        finally
        {
            _busy = false;
            if (!keepOpen && _controls is not null) Dismiss(context, restoreFocus: false);
        }
    }

    public DropDownRouteResult RouteKey(DropDownOperationContext context, DropDownKey key, bool repeat,
        bool shift = false, bool control = false, bool alt = false, bool super = false)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (key is DropDownKey.PageUp or DropDownKey.PageDown)
            return RoutePageKey(context, key, repeat, shift, control, alt, super);
        if (!repeat && key is DropDownKey.Space or DropDownKey.Enter or DropDownKey.Escape or DropDownKey.Tab or
            DropDownKey.Up or DropDownKey.Down or DropDownKey.Home or DropDownKey.End)
            ResetTypeAhead();
        if (!ObserveBeforeInput(context)) return new(DropDownRoute.Consumed);
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent)
            return new(DropDownRoute.Consumed);
        if (_request?.IsSuggestions == true && key == DropDownKey.Down && !repeat && alt && !shift && !control && !super)
            return facts.NativeInputBlocked ? new(DropDownRoute.Consumed) : new(DropDownRoute.CancelContinueNative);
        if (_request?.IsSuggestions == true && key is not (DropDownKey.Up or DropDownKey.Down or DropDownKey.Home or
            DropDownKey.End or DropDownKey.PageUp or DropDownKey.PageDown or DropDownKey.Enter or DropDownKey.Escape or DropDownKey.Tab))
            return facts.NativeInputBlocked ? new(DropDownRoute.Consumed) : new(DropDownRoute.ContinueContent);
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
                SetPendingCommit(_tentativeIndex);
                return new(DropDownRoute.Commit);
            default: return new(DropDownRoute.Consumed);
        }
    }

    public DropDownRouteResult RouteKeyRelease(DropDownOperationContext context, DropDownKey key) =>
        new(DropDownRoute.ContinueContent);

    private DropDownRouteResult RoutePageKey(DropDownOperationContext context, DropDownKey key, bool repeat,
        bool shift, bool control, bool alt, bool super)
    {
        if (repeat || shift || control || alt || super || !IsOpen || _owner?.SupportsDropDownTypeAhead != true)
            return new(DropDownRoute.Consumed);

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
        if (!context.MainCoordinator.TryAdvanceInputRevision()) return new(DropDownRoute.Consumed);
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

        BlockLayoutResult? layout = controls.GetCompletedBlockLayout();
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
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;

    public DropDownRouteResult RouteText(DropDownOperationContext? context, string text, bool repeat,
        bool control, bool alt, bool super)
    {
        if (_owner?.SupportsDropDownTypeAhead != true || !IsModal)
            return new(DropDownRoute.ContinueContent);
        if (_busy || !IsOpen) return new(DropDownRoute.Consumed);
        if (_request?.IsSuggestions == true)
        {
            if (context is null || !ObserveBeforeInput(context) || _request?.IsSuggestions != true)
                return new(DropDownRoute.Consumed);
            DropDownHostFacts suggestionFacts = context.ReadHostFacts();
            return suggestionFacts.HostAlive && suggestionFacts.AcceptingInput && suggestionFacts.KeyboardFocused &&
                !suggestionFacts.NativeGestureActive && !suggestionFacts.NativeInputBlocked && suggestionFacts.MainCoordinatorCurrent
                ? new(DropDownRoute.ContinueContent) : new(DropDownRoute.Consumed);
        }
        if (repeat || control || alt || super || context is null)
            return new(DropDownRoute.Consumed);
        if (string.IsNullOrEmpty(text) || text.Length > 128 || !IsWellFormedText(text) || text.Contains(' ') ||
            text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029'))
        {
            ResetTypeAhead();
            return new(DropDownRoute.Consumed);
        }
        if (!context.MainCoordinator.TryAdvanceInputRevision()) return new(DropDownRoute.Consumed);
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
                oldInputRevision, oldPrefix, oldLastInputAt)) return new(DropDownRoute.Consumed);
        if (!observed) return new(DropDownRoute.Consumed);
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                oldInputRevision, oldPrefix, oldLastInputAt) ||
            !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused || facts.NativeGestureActive ||
                facts.NativeInputBlocked || !facts.MainCoordinatorCurrent || facts.GeometryRevision != _geometryRevision)
            return new(DropDownRoute.Consumed);
        if (!TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                oldInputRevision, oldPrefix, oldLastInputAt)) return new(DropDownRoute.Consumed);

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

        if (captions.Length == 0 || controls is null) return new(DropDownRoute.Consumed);
        int start = anchor < 0 ? -1 : anchor;
        for (int offset = 1; offset <= captions.Length; offset++)
        {
            int index = (start + offset) % captions.Length;
            if (!captions[index].StartsWith(next, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TextRouteStateCurrent(controls, owner, request, sessionVersion, anchor, tentativeRevision,
                    inputRevision, next, now)) return new(DropDownRoute.Consumed);
            SetTentative(index, resetTypeAhead: false);
            return new(DropDownRoute.Consumed);
        }
        return new(DropDownRoute.Consumed);
    }

    public DropDownRouteResult RoutePointer(DropDownOperationContext context, DropDownPointerEvent input,
        MenuPointerButton button, double x, double y, bool canContinueNativeInput = false)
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
                if (canContinueNativeInput && _request?.IsSuggestions == true && button.Kind == MenuPointerButtonKind.Left &&
                    _owner is ComboBox combo && context.MainCoordinator.TryGetActualHitPlacement(x, y,
                        out Control? hit, out _, out _, out _, completedLayoutOnly: true) &&
                    combo.IsFullListArrowHit(hit) && IsCurrent(context, checkFocus: false))
                    return new(DropDownRoute.CancelContinueNative);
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
            {
                SetPendingCommit(pressed);
                return new(DropDownRoute.Commit);
            }
        }
        return new(DropDownRoute.Consumed);
    }

    public DropDownRouteResult RouteWheel(DropDownOperationContext context, double x, double y,
        double dx, double dy, bool shift)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(DropDownRoute.Consumed);
        if (!Bounds.Contains(x, y)) return new(DropDownRoute.Consumed);
        _controls?.PointerWheelDistance(x, y, dx, dy, shift, offerPublic: false);
        return new(DropDownRoute.Consumed);
    }

    public ControlFrame? Capture(Func<bool> isCurrentSession)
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
                !SettleMainLayoutAfterExternalWork(context, _owner, _request, continuation: isCurrentSession) ||
                !IsCurrent(context, checkFocus: false) || !ReferenceEquals(_controls, controls))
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

    public bool Dismiss(DropDownOperationContext context, bool restoreFocus)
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
            context.BeforeSelectionCommit();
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
            int sourceIndex = _choiceIndices[index];
            context.UpdateMainLayout();
            if (!IsCurrent(context, checkFocus: false)) return false;
            long ownerAttachment = request.AttachmentVersion;
            long selectionRevision = request.SelectionRevision;

            EndNativeOwnership();
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            if (!RestoreMainFocus(context, restore: true)) return false;
            long expectedFocusRevision = request.IsSuggestions ? request.FocusRevision : _restoredFocusRevision;
            if (!IsCurrent(context, false, expectedFocusRevision)) return false;
            context.BeforeSelectionCommit();
            if (!SettleMainLayoutAfterExternalWork(context, owner, request, expectedFocusRevision,
                    requireKeyboardFocus: true) || !IsCurrent(context, false, expectedFocusRevision) ||
                owner.IsDisposed || owner.AttachmentVersion != ownerAttachment ||
                context.MainCoordinator.DropDownOwnerRevision(owner) != selectionRevision)
                return false;
            selectionAttempted = true;
            return owner.TryCommitDropDownSelection(sourceIndex, selectionRevision, ownerAttachment,
                () => request.IsDisableRevisionCurrent);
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

    public bool CommitPending(DropDownOperationContext context)
    {
        if (_pendingCommit is not { } pending) return false;
        _pendingCommit = null;
        return Commit(context, pending.Index, pending.Version);
    }

    private void SetPendingCommit(int index) => _pendingCommit = (index, _sessionVersion);

    internal void RememberConsumedRelease(MenuPointerButton button) => _consumedReleases.Add(button);
    public bool HasConsumedRelease(MenuPointerButton button) => _consumedReleases.Contains(button);
    public bool ConsumeMatchingRelease(MenuPointerButton button) => _consumedReleases.Remove(button);
    public bool HasTrackedPointerPress => _controls?.HasMouseInteraction == true;
    public void CancelConsumedReleases() => _consumedReleases.Clear();
    private bool TryBuildOverlay(DropDownOperationContext context, LogicalBounds ownerBounds)
    {
        StyleSheet[]? ownerThemes = SnapshotOwnerThemeStyleSheets();
        StyleSheet[]? ownerAuthors = SnapshotOwnerStyleSheets();
        if (ownerThemes is null || ownerAuthors is null || !OpeningIsCurrent(context)) return false;
        DropDownOpenRequest? request = _request;
        if (request is null) return false;
        UiElement owner = _owner!;
        int count = ChoiceCount(owner);
        if (count == 0 || context.ContentBounds.Width <= 0 || context.ContentBounds.Height <= 0) return false;
        if (!PopupMetrics.TryCapture(context.ContentBounds, ownerThemes, ownerAuthors, out PopupMetrics popup)) return false;
        string? family = popup.FontFamily;
        double fontSize = popup.FontSize;
        FontWeight fontWeight = popup.FontWeight;
        string[] captions = new string[count];
        double maxTextWidth = 0;
        double maxLineHeight = _measureText is null ? fontSize * 1.5 : 0;
        for (int i = 0; i < count; i++)
        {
            string text = captions[i] = ChoiceCaption(owner, i);
            if (_measureText is not null)
            {
                TextContentMetrics textMetrics = _measureText(text.Length == 0 ? "0" : text, family, fontSize, false, fontWeight);
                maxLineHeight = Math.Max(maxLineHeight, textMetrics.LineHeight);
                maxTextWidth = Math.Max(maxTextWidth, textMetrics.MaxContentWidth);
            }
        }
        double rowHeight = Math.Ceiling(Math.Max(Math.Max(popup.MinimumRowHeight, popup.ExplicitRowHeight),
            maxLineHeight + popup.PaddingTop + popup.PaddingBottom));
        if (!double.IsFinite(rowHeight) || rowHeight <= 0) return false;
        double totalRows = rowHeight * count;

        double contentWidth = context.ContentBounds.Width;
        double width = _measureText is null
            ? Math.Max(ownerBounds.Width, 160)
            : Math.Max(ownerBounds.Width, maxTextWidth + popup.PaddingLeft + popup.PaddingRight +
                popup.ScrollbarWidth + popup.PanePadding.Horizontal + popup.PaneBorderHorizontal);
        width = Math.Min(contentWidth, width);
        double paneContentWidth = Math.Max(0, width - popup.PaneBorderHorizontal);
        double minimumViewportWidth = Math.Min(1, paneContentWidth);
        PopupInsets panePadding = popup.PanePadding.FitWidth(Math.Max(0, paneContentWidth - minimumViewportWidth));
        double innerWidth = Math.Max(minimumViewportWidth, paneContentWidth - panePadding.Horizontal - Math.Min(popup.ScrollbarWidth,
            Math.Max(0, paneContentWidth - panePadding.Horizontal - minimumViewportWidth)));
        double scrollBarWidth = Math.Max(0, paneContentWidth - panePadding.Horizontal - innerWidth);
        double availableBelow = Math.Max(0, context.ContentBounds.Bottom - Math.Max(ownerBounds.Bottom, ownerBounds.Y));
        double availableAbove = Math.Max(0, Math.Min(ownerBounds.Y, context.ContentBounds.Bottom) - context.ContentBounds.Y);
        double preferredHeight = totalRows + popup.PanePadding.Vertical + popup.PaneBorderVertical;
        double below = Math.Min(preferredHeight, availableBelow);
        double above = Math.Min(preferredHeight, availableAbove);
        bool placeAbove = preferredHeight > below && above > below;
        double available = placeAbove ? availableAbove : availableBelow;
        double height = Math.Min(preferredHeight, available);
        if (height < rowHeight + popup.PanePadding.Vertical + popup.PaneBorderVertical || width <= popup.PaneBorderHorizontal) return false;
        double left = Math.Clamp(ownerBounds.X, context.ContentBounds.X, context.ContentBounds.Right - width);
        double top = placeAbove ? ownerBounds.Y - height : ownerBounds.Bottom;
        top = Math.Clamp(top, context.ContentBounds.Y, context.ContentBounds.Bottom - height);
        Bounds = new LogicalBounds(left, top, width, height);

        _root = new UiRoot();
        _root.AddClass("gubb-popup");
        _root.AddClass("gubb-dropdown-popup");
        if (ownerThemes.Length > 0) _root.AddClass("gubb-popup-themed");
        _root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. ownerThemes]);
        _root.SetStyleSheets(ownerAuthors);
        _viewport = new ScrollViewport();
        _column = new UiElement();
        _scrollBar = new ScrollBar(_viewport);
        _scrollBar.AddClass("gubb-popup-scrollbar");
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - popup.PanePadding.Vertical - popup.PaneBorderVertical));
        _viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _scrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(scrollBarWidth));
        _scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - popup.PanePadding.Vertical - popup.PaneBorderVertical));
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var grid = new UiElement();
        grid.AddClass("gubb-dropdown-pane");
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        grid.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        grid.LocalStyle.Set(LayoutProperties.PaddingLeft, panePadding.Left);
        grid.LocalStyle.Set(LayoutProperties.PaddingRight, panePadding.Right);
        grid.LocalStyle.Set(LayoutProperties.PaddingTop, panePadding.Top);
        grid.LocalStyle.Set(LayoutProperties.PaddingBottom, panePadding.Bottom);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(
            GridTrack.Pixels(innerWidth), GridTrack.Pixels(scrollBarWidth)));
        _root.AddChild(grid);
        grid.AddChild(_viewport);
        grid.AddChild(_scrollBar);
        _rows = new Button[count];
        for (int i = 0; i < count; i++)
        {
            Button row = new(captions[i]);
            row.SetFrameworkThemeFace(false);
            row.AddClass("menu-item");
            row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(innerWidth));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(rowHeight));
            row.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            row.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginBottom, 0d);
            row.LocalStyle.Set(LayoutProperties.PaddingTop, popup.PaddingTop);
            row.LocalStyle.Set(LayoutProperties.PaddingBottom, popup.PaddingBottom);
            row.LocalStyle.Set(LayoutProperties.PaddingLeft, popup.PaddingLeft);
            row.LocalStyle.Set(LayoutProperties.PaddingRight, popup.PaddingRight);
            row.LocalStyle.Set(StyleProperties.FontFamily, family);
            row.LocalStyle.Set(StyleProperties.FontSize, fontSize);
            row.LocalStyle.Set(StyleProperties.FontWeight, fontWeight);
            _rows[i] = row;
            _column.AddChild(row);
        }
        _choiceCaptions = captions;
        _typeAheadPrefix = string.Empty;
        _typeAheadLastInputAt = 0;
        unchecked { _typeAheadRevision++; }
        _viewport.AddChild(_column);
        ControlCoordinator controls = new(_root, _changed, prepareText: _prepareText, measureText: _measureText,
            styleViewport: context.ContentBounds);
        _controls = controls;
        controls.Update(Bounds);
        if (!SettleMainLayoutAfterExternalWork(context, owner, request) || !OpeningIsCurrent(context)) return false;
        int selectedIndex = request.IsSuggestions ? 0 : Array.IndexOf(_choiceIndices, SelectedIndex(owner));
        _tentativeIndex = selectedIndex >= 0 ? selectedIndex : 0;
        _pressedIndex = -1;
        _pendingCommit = null;
        using (ControlFrame prepared = controls.Capture()) { }
        if (!SettleMainLayoutAfterExternalWork(context, owner, request) || !OpeningIsCurrent(context)) return false;
        return _rows.Length != 0;
    }

    private StyleSheet[]? SnapshotOwnerThemeStyleSheets()
    {
        for (UiElement? current = _owner; current is not null; current = current.Parent)
            if (current is UiRoot root) return root.ThemeStyleSheets.ToArray();
        return null;
    }

    private StyleSheet[]? SnapshotOwnerStyleSheets()
    {
        for (UiElement? current = _owner; current is not null; current = current.Parent)
            if (current is UiRoot root) return root.StyleSheets.ToArray();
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
        if (!SettleMainLayoutAfterExternalWork(context, _owner, _request, continuation: continuation))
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

    private bool IsOpeningAdmissionCurrent(DropDownOperationContext context, DropDownOpenRequest request,
        out DropDownHostFacts facts)
    {
        facts = default;
        if (_disposed || _cancelRequested || !ReferenceEquals(_request, request) || !ReferenceEquals(_owner, request.Owner) ||
            !ReferenceEquals(_operation, context) || !ReferenceEquals(context.MainCoordinator, request.Coordinator)) return false;
        facts = context.ReadHostFacts();
        return !_disposed && !_cancelRequested && ReferenceEquals(_request, request) && ReferenceEquals(_owner, request.Owner) &&
            ReferenceEquals(_operation, context) &&
            facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.GeometryRevision == _geometryRevision &&
            context.MainCoordinator.IsDropDownRequestAdmissionCurrent(request);
    }

    private bool SettleMainLayoutAfterExternalWork(DropDownOperationContext context, UiElement? owner,
        DropDownOpenRequest? request, long? expectedFocusRevision = null, bool requireKeyboardFocus = false,
        Func<bool>? continuation = null)
    {
        ControlCoordinator coordinator = context.MainCoordinator;
        bool SessionCurrent() => !_disposed && !_cancelRequested && owner is not null && request is not null &&
            ReferenceEquals(_owner, owner) && ReferenceEquals(_request, request) &&
            ReferenceEquals(request.Owner, owner) && ReferenceEquals(request.Coordinator, coordinator) &&
            ReferenceEquals(_operation?.MainCoordinator, coordinator) && !owner.IsDisposed &&
            owner.AttachmentVersion == request.AttachmentVersion &&
            coordinator.DropDownOwnerRevision(owner) == request.SelectionRevision;

        if (!SessionCurrent() || continuation is not null && !continuation()) return false;
        if (!coordinator.HasCompletedObservationLayout &&
            (!coordinator.EnsureCurrentForInput() || !coordinator.HasCompletedObservationLayout)) return false;
        if (!SessionCurrent()) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (continuation is not null && !continuation()) return false;
        return SessionCurrent() && facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent &&
            facts.GeometryRevision == _geometryRevision && (!requireKeyboardFocus || facts.KeyboardFocused) &&
            coordinator.HasCompletedObservationLayout &&
            coordinator.IsDropDownRequestAdmissionCurrent(request!, expectedFocusRevision);
    }

    private bool IsCurrent(DropDownOperationContext context, bool checkFocus, Func<bool>? continuation = null) =>
        IsCurrent(context, checkFocus, out _, out _, expectedFocusRevision: null, continuation: continuation);

    private bool IsCurrent(DropDownOperationContext context, bool checkFocus, long expectedFocusRevision) =>
        IsCurrent(context, checkFocus, out _, out _, expectedFocusRevision, continuation: null);

    private bool IsCurrent(DropDownOperationContext context, bool checkFocus,
        out LogicalBounds ownerBounds, out LogicalBounds ownerClip, long? expectedFocusRevision = null,
        Func<bool>? continuation = null)
    {
        ownerBounds = ownerClip = default;
        UiElement? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (_disposed || _cancelRequested || owner is null || request is null || request.IsCancelled ||
            !ReferenceEquals(owner, request.Owner) || !ReferenceEquals(context.MainCoordinator, request.Coordinator) ||
            !ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator)) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (continuation is not null && !continuation()) return false;
        if (_disposed || _cancelRequested || !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) ||
            !ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator) || request.IsCancelled || owner.IsDisposed ||
            owner.AttachmentVersion != request.AttachmentVersion || owner.IsDropDownPointerPressActive) return false;
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
            facts.GeometryRevision != _geometryRevision) return false;
        if (checkFocus && request.Invocation == DropDownInvocation.Keyboard && !facts.KeyboardFocused) return false;
        return context.MainCoordinator.IsDropDownRequestCurrentCompleted(request, out ownerBounds, out ownerClip,
            expectedFocusRevision);
    }

    private int ChoiceCount(UiElement owner) => ReferenceEquals(owner, _owner) ? _choiceIndices.Length : owner.DropDownChoiceCount;

    private string ChoiceCaption(UiElement owner, int index) => owner.GetDropDownChoiceCaption(_choiceIndices[index]);

    private int SelectedIndex(UiElement owner) => owner.DropDownSelectedIndex;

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
        if (request.IsSuggestions)
        {
            controls.EnsureCurrentForOwner();
            if (!ControlsCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
        }
        bool revealed = request.IsSuggestions
            ? controls.BringControlIntoView(row, () => ControlsCurrent(controls, owner, request, sessionVersion,
                index, tentativeRevision, typeAheadRevision))
            : controls.RevealAndSetKeyboardTarget(row);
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
        IsOpen && owner.SupportsDropDownTypeAhead && ReferenceEquals(_controls, controls) && ReferenceEquals(_owner, owner) && ReferenceEquals(_request, request) &&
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
        bool revealed = request.IsSuggestions
            ? controls.BringControlIntoView(row, () => OpeningStateCurrent(controls, owner, request, sessionVersion,
                index, tentativeRevision, typeAheadRevision))
            : controls.RevealAndSetKeyboardTarget(row);
        if (!revealed || !OpeningStateCurrent(controls, owner, request, sessionVersion, index, tentativeRevision, typeAheadRevision)) return false;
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
        if (!restore)
        {
            ControlCoordinator coordinator = context.MainCoordinator;
            if (!coordinator.HasCompletedObservationLayout &&
                (!coordinator.EnsureCurrentForInput() || !coordinator.HasCompletedObservationLayout)) return false;
            return IsHostCurrent(context);
        }
        if (!ownerTargetWasCurrent || owner is null || request is null) return false;
        long expectedRestoredFocusRevision = unchecked(_suspendedFocusRevision + 1);
        if (!SettleMainLayoutAfterExternalWork(context, owner, request, expectedRestoredFocusRevision,
                requireKeyboardFocus: true) ||
            !context.MainCoordinator.IsDropDownRequestCurrentCompleted(request, out _, out _, expectedRestoredFocusRevision))
            return false;
        _restoredFocusRevision = context.MainCoordinator.KeyboardFocusRevision;
        return _restoredFocusRevision == expectedRestoredFocusRevision && owner.AttachmentVersion == request.AttachmentVersion &&
            !owner.IsDisposed;
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls;
        UiRoot? root = _root;
        _controls = null; _root = null; _viewport = null; _column = null; _scrollBar = null; _rows = [];
        _choiceCaptions = [];
        _choiceIndices = [];
        ResetTypeAhead();
        _tentativeIndex = _pressedIndex = -1;
        _pendingCommit = null;
        unchecked { _tentativeRevision++; }
        try { controls?.Dispose(); }
        finally { root?.Dispose(); }
    }

    private void ClearActiveState()
    {
        DropDownOpenRequest? request = _request;
        if (request is not null) request.Cancelled = null;
        _request = null;
        _operation = null;
        _geometryRevision = 0;
        _suspendedMainFocus = false;
        _mainFocusSuspensionSucceeded = false;
        _suspendedFocusRevision = 0;
        _restoredFocusRevision = 0;
        _busy = _opening = _cancelRequested = false;
        request?.Dispose();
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
            finally { _owner = null; _busy = false; }
        }
    }
}
