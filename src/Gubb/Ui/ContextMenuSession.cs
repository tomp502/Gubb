using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Compilation;
using Gubb.Ui;
using Gubb.Testing.Protocol;

namespace Gubb.Ui;

internal sealed record MenuAction(string Label, bool Enabled, Action? Invoke, MenuAction[]? Children = null,
    bool IsChecked = false, bool IsSeparator = false)
{
    internal bool IsSubmenu => Children is not null;
}

internal enum MenuRoute { ContinueContent, Consumed, SubmenuOpened, Dismissed, DismissedContinueNative, Invoke, PreviousHeader, NextHeader }
internal readonly record struct MenuRouteResult(MenuRoute Route, Action? Action = null, long SessionVersion = 0);
internal enum MenuInvocation { Pointer, Keyboard }
internal enum TestingMenuActionValidation { Refused, AwaitingPointer, Admitted }
internal enum MenuOpenResult { Opened, Busy, Unavailable, InvalidTarget, NoItems, InsufficientRoom }
internal readonly record struct MenuHostFacts(bool HostAlive, bool AcceptingInput, bool KeyboardFocused,
    bool NativeGestureActive, bool NativeInputBlocked, bool MainCoordinatorCurrent, long GeometryRevision);
internal sealed record MenuOperationContext(ControlCoordinator MainCoordinator, LogicalBounds ContentBounds,
    bool GeometryKnown, long GeometryRevision, MenuInvocation Invocation, double PointerX, double PointerY,
    Func<MenuHostFacts> ReadHostFacts, Action UpdateMainLayout, Action EndNativeOwnership, Action ReleasePointerCapture,
    Action RequestRepaint, Func<bool>? ValidateOpeningActivation = null, long OperationSerial = 0,
    Func<ControlCoordinator.MenuSuspension, bool>? ValidateOpeningSuspension = null,
    Func<ControlCoordinator.MenuSuspension, ControlCoordinator.MenuHeaderReconcileRetirement>? RetireInvalidMenuTarget = null);

internal sealed class ContextMenuSession : IDisposable
{
    private readonly record struct MenuMetrics(double RowStride, double ButtonFaceHeight, double PanePadding,
        double PreferredPaneWidth, double ScrollbarGutterExtra)
    {
        internal static bool TryCapture(out MenuMetrics metrics)
        {
            metrics = default;
            if (!TryPixels(FrameworkStyleDefaults.ContextMenuRowStride, out double rowStride) ||
                !TryPixels(FrameworkStyleDefaults.ContextMenuButtonFaceHeight, out double buttonFaceHeight) ||
                !TryPositiveNumber(FrameworkStyleDefaults.ContextMenuPanePadding, out double panePadding) ||
                !TryPixels(FrameworkStyleDefaults.ContextMenuPreferredPaneWidth, out double preferredPaneWidth) ||
                !TryPixels(FrameworkStyleDefaults.ContextMenuScrollbarGutterExtra, out double scrollbarGutterExtra) ||
                buttonFaceHeight > rowStride || panePadding * 2 >= preferredPaneWidth ||
                !double.IsFinite(rowStride + panePadding * 2)) return false;
            metrics = new(rowStride, buttonFaceHeight, panePadding, preferredPaneWidth, scrollbarGutterExtra);
            return true;
        }

        private static bool TryPixels(StyleDeclaration<LayoutLength> declaration, out double value)
        {
            LayoutLength length = declaration.Value.Value;
            value = length.Value;
            return declaration.Value.Keyword == StyleKeyword.Value && length.Kind == LayoutLengthKind.Pixels &&
                double.IsFinite(value) && value > 0;
        }

        private static bool TryPositiveNumber(StyleDeclaration<double> declaration, out double value)
        {
            value = declaration.Value.Value;
            return declaration.Value.Keyword == StyleKeyword.Value && double.IsFinite(value) && value > 0;
        }
    }

    private sealed class MenuSeparatorControl : Control
    {
        internal MenuSeparatorControl() => IsTabStop = false;

        internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth) => new(0, 0, 0);

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> color)
                ? color.Value : FrameworkStyleDefaults.Foreground;
            return new MenuSeparatorDrawing(foreground);
        }
    }

    private sealed record MenuSeparatorDrawing(RgbColor Foreground) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height) =>
            context.FillRectangle(new LogicalBounds(8, Math.Max(0, (height - 1) / 2), Math.Max(0, width - 16), 1), Foreground);
    }

    private MenuAction[] _actions = [];
    private readonly Func<(Control? Control, long AttachmentVersion), MenuAction[]> _actionSupplier;
    private readonly Func<IReadOnlyList<StyleSheet>?> _themeSupplier;
    private readonly Action _changed;
    private readonly PlainTextPreparer? _prepareText;
    private readonly TextContentMeasurer? _measureText;
    private readonly Control _target;
    private readonly bool _menuBarHeader;
    private readonly long _targetRegistrationId;
    private UiRoot? _root;
    private ControlCoordinator? _controls;
    private ScrollViewport? _viewport;
    private UiElement? _column;
    private ScrollBar? _scrollBar;
    private Control[] _buttons = [];
    private UiRoot? _childRoot;
    private ControlCoordinator? _childControls;
    private long _childGeneration;
    private int _childOpenerIndex = -1;
    private ScrollViewport? _childViewport;
    private UiElement? _childColumn;
    private ScrollBar? _childScrollBar;
    private Control[] _childButtons = [];
    private MenuAction[] _childActions = [];
    private LogicalBounds _childBounds;
    private int _childSelected = -1;
    private int _childPendingPointerAction = -1;
    private ControlCoordinator? _pressedPane;
    private MenuPointerButton? _pressedButton;
    private int _selected = -1;
    private long _selectionRevision;
    private int _pendingPointerAction = -1;
    private IReadOnlyList<StyleSheet> _themeSnapshot;
    private MenuMetrics? _menuMetrics;
    private bool _busy;
    private bool _opening;
    private bool _openingActivationCompleted;
    private bool _openingPointerFocusCaptured;
    private bool _cancelRequested;
    private bool _disposed;
    private ControlCoordinator? _mainCoordinator;
    private MenuOperationContext? _operation;
    private ControlCoordinator.MenuSuspension? _suspension;
    internal ControlCoordinator.MenuInputState LastDismissedState { get; private set; }
    private long _targetAttachment;
    private long _sessionVersion;
    private long _geometryRevision;
    private long _openingFocusRevision;
    private long _openingInputRevision;
    private long _openingInteractionGeneration;
    private LogicalBounds _targetBoundsSnapshot;
    private LogicalBounds _targetClipSnapshot;
    private (Control? Control, long AttachmentVersion) _savedFocus;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private ControlCoordinator? _lastPointerCoordinator;
    private static ReadOnlySpan<double> TestingMenuHitFractions => [0.5, 0.25, 0.75];

    internal LogicalBounds Bounds { get; private set; }
    internal ControlCoordinator? Controls => _controls;
    internal bool IsOpen => _controls is not null && !_busy;
    internal bool HasOpenSubmenu => _childControls is not null;
    internal bool IsTestingSnapshotReady => IsOpen && _controls?.HasCompletedObservationLayout == true &&
        (_childControls is null || _childControls.HasCompletedObservationLayout);
    internal bool IsModal => _controls is not null || _busy;
    internal bool IsTransitioning => _busy;
    internal bool IsEnabledSubmenuSelected => !_busy && _childControls is null && _controls is not null &&
        (uint)_selected < (uint)_actions.Length && _actions[_selected].Enabled && _actions[_selected].IsSubmenu;
    internal bool IsOpening => _busy && _opening;
    internal Control Target => _target;
    internal long TargetRegistrationId => _targetRegistrationId;
    internal long TargetAttachment => _targetAttachment;
    internal long GeometryRevision => _geometryRevision;
    internal long SessionVersion => _sessionVersion;
    internal (Control? Control, long AttachmentVersion) SavedFocus => _savedFocus;
    internal long OperationSerial => _suspension?.OperationSerial ?? 0;
    internal ControlCoordinator.MenuSuspension? Suspension => _suspension;
    internal (double X, double Y)? TestingObservedPointer
    {
        get
        {
            ControlCoordinator? controls = _lastPointerCoordinator;
            if (controls is null || (!ReferenceEquals(controls, _controls) && !ReferenceEquals(controls, _childControls))) return null;
            return controls.ObservedPointer;
        }
    }
    internal ControlCoordinator? TestingObservedPointerCoordinator => _lastPointerCoordinator;
    internal bool IsTargetPlacementCurrent(ControlCoordinator coordinator) =>
        coordinator.TryGetDisplayPlacement(_target, out LogicalBounds bounds, out LogicalBounds clip) &&
        bounds == _targetBoundsSnapshot && clip == _targetClipSnapshot;

    internal TestingMenuSnapshot? SnapshotForTesting(string? headerId, bool includePaneIdentity = false)
    {
        if (_disposed || _busy || !IsOpen || _controls is not { } controls) return null;
        var positioned = new List<(double Top, double Left, TestingMenuRow Row)>(
            (int)Math.Min(64L, (long)_actions.Length + _childActions.Length));
        int totalLabelLength = 0;
        if (!AppendRows(positioned, controls, _buttons, _actions, Bounds, 0, _selected, _sessionVersion, -1,
            includePaneIdentity, ref totalLabelLength)) return null;
        bool hasChild = _childControls is not null;
        if (hasChild)
        {
            if (_childControls is not { } childControls) return null;
            if (!AppendRows(positioned, childControls, _childButtons, _childActions, _childBounds, 1, _childSelected,
                _childGeneration, _childOpenerIndex, includePaneIdentity, ref totalLabelLength)) return null;
        }
        positioned.Sort(static (left, right) =>
        {
            int level = left.Row.Level.CompareTo(right.Row.Level);
            if (level != 0) return level;
            int top = left.Top.CompareTo(right.Top);
            if (top != 0) return top;
            int x = left.Left.CompareTo(right.Left);
            return x != 0 ? x : left.Row.Index.CompareTo(right.Row.Index);
        });
        TestingMenuRow[] rows = positioned.Select(item => item.Row).ToArray();
        var snapshot = new TestingMenuSnapshot(headerId, _sessionVersion, OperationSerial, hasChild, Array.AsReadOnly(rows));
        return includePaneIdentity ? snapshot with
        {
            ChildGeneration = _childGeneration,
            ChildOpenerIndex = hasChild ? _childOpenerIndex : null
        } : snapshot;
    }

    private static bool AppendRows(List<(double Top, double Left, TestingMenuRow Row)> rows, ControlCoordinator controls, Control[] buttons,
        MenuAction[] actions, LogicalBounds pane, int level, int selected, long paneGeneration, int paneOpenerIndex,
        bool includePaneIdentity, ref int totalLabelLength)
    {
        int count = Math.Min(buttons.Length, actions.Length);
        for (int i = 0; i < count; i++)
        {
            if (!controls.TryGetDisplayPlacement(buttons[i], out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false)) continue;
            LogicalBounds visible = bounds.Intersect(clip).Intersect(pane);
            if (visible.Width <= 0 || visible.Height <= 0) continue;
            MenuAction action = actions[i];
            if (action.Label is null || rows.Count >= 256 || action.Label.Length > 512 ||
                totalLabelLength > 2500 - action.Label.Length) return false;
            totalLabelLength += action.Label.Length;
            string kind = action.IsSeparator ? "separator" : action.IsSubmenu ? "submenu" : "action";
            var row = new TestingMenuRow(i, level, action.Label, kind, action.Enabled, action.IsChecked, i == selected);
            if (includePaneIdentity)
                row = row with { PaneGeneration = paneGeneration, PaneOpenerIndex = paneOpenerIndex };
            rows.Add((visible.Y, visible.X, row));
        }
        return true;
    }

    internal bool TryGetTestingMenuActionPlacement(TestingMenuActionTarget target,
        out TestingMenuRowPlacement? placement, out string? detail)
    {
        placement = null;
        detail = null;
        if (!IsTestingMenuActionPathCurrent(target, out ControlCoordinator? controls, out Control? row,
            out MenuAction? action, out LogicalBounds pane, out detail)) return false;
        if (!controls!.TryGetDisplayPlacement(row!, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true, requireEnabled: false))
        {
            detail = "The requested row has no committed display placement.";
            return false;
        }
        LogicalBounds visible = bounds.Intersect(clip).Intersect(pane);
        bool hasGeometry = double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) &&
            double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0 &&
            double.IsFinite(clip.X) && double.IsFinite(clip.Y) && double.IsFinite(clip.Width) && double.IsFinite(clip.Height);
        bool isVisible = hasGeometry && visible.Width > 0 && visible.Height > 0;
        (double X, double Y)? hitPoint = null;
        if (action!.Enabled && !action.IsSeparator && isVisible)
            hitPoint = FindTestingHit(controls, row!, visible, target.Level == 0 && _childControls is not null ? _childBounds : null);
        placement = new TestingMenuRowPlacement(hasGeometry, isVisible, isVisible && bounds == visible,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, clip.X, clip.Y, clip.Width, clip.Height,
            hitPoint?.X, hitPoint?.Y);
        if (hitPoint is null)
        {
            detail = "The row has no hit point owned by its active popup coordinator.";
            return false;
        }
        return true;
    }

    internal TestingMenuActionValidation ValidateTestingMenuAction(TestingMenuActionTarget target, TestingMenuRowPlacement expectedPlacement,
        double x, double y, out string? detail)
    {
        detail = null;
        if (!TryGetTestingMenuActionPlacement(target, out TestingMenuRowPlacement? current, out detail) ||
            current != expectedPlacement || !current!.FullyVisible || !double.IsFinite(x) || !double.IsFinite(y))
        {
            detail ??= "The row geometry changed, is clipped or has no hittable point.";
            return TestingMenuActionValidation.Refused;
        }
        if (target.Level == 0 && _childControls is not null && _childBounds.Contains(x, y))
        {
            detail = "The child pane occludes the selected root row at the requested point.";
            return TestingMenuActionValidation.Refused;
        }
        if (!IsTestingMenuActionPathCurrent(target, out ControlCoordinator? controls, out Control? row,
            out _, out _, out detail)) return TestingMenuActionValidation.Refused;
        if (!controls!.TryGetActualHitPlacement(x, y, out Control? hit, out LogicalBounds hitBounds,
            out LogicalBounds hitClip, out _, completedLayoutOnly: true) || !ReferenceEquals(hit, row) ||
            hitBounds.X != current.Left || hitBounds.Y != current.Top || hitBounds.Width != current.Width ||
            hitBounds.Height != current.Height || hitClip.X != current.ClipLeft || hitClip.Y != current.ClipTop ||
            hitClip.Width != current.ClipWidth || hitClip.Height != current.ClipHeight)
        {
            detail = "Another row or overlay owns the actual menu hit point.";
            return TestingMenuActionValidation.Refused;
        }
        if (_operation is not { } operation || !IsHostCurrent(operation))
        {
            detail = "The registered menu route is no longer stable.";
            return TestingMenuActionValidation.Refused;
        }
        ControlCoordinator expectedCoordinator = target.Level == 0 ? _controls! : _childControls!;
        (double X, double Y)? observed = TestingObservedPointer;
        if (observed is { } pointer && pointer.X == x && pointer.Y == y &&
            !ReferenceEquals(TestingObservedPointerCoordinator, expectedCoordinator))
        {
            detail = "The requested point is currently owned by a different popup pane.";
            return TestingMenuActionValidation.Refused;
        }
        if (observed is not { } exact || exact.X != x || exact.Y != y ||
            !ReferenceEquals(TestingObservedPointerCoordinator, expectedCoordinator))
        {
            detail = "The expected popup coordinator has not yet observed the pointer at the requested row.";
            return TestingMenuActionValidation.AwaitingPointer;
        }
        return TestingMenuActionValidation.Admitted;
    }

    private bool IsTestingMenuActionPathCurrent(TestingMenuActionTarget target, out ControlCoordinator? controls,
        out Control? row, out MenuAction? action, out LogicalBounds pane, out string? detail)
    {
        controls = null;
        row = null;
        action = null;
        pane = default;
        detail = null;
        if (_disposed || _busy || !IsOpen || !IsTestingSnapshotReady || !_menuBarHeader ||
            target.SessionVersion != _sessionVersion || target.OperationSerial != OperationSerial ||
            target.RegistrationId != _targetRegistrationId || target.Attachment != _targetAttachment)
        {
            detail = "The registered menu or operation changed.";
            return false;
        }
        Control[] buttons;
        MenuAction[] actions;
        long generation;
        int opener;
        if (target.Level == 0)
        {
            controls = _controls;
            buttons = _buttons;
            actions = _actions;
            pane = Bounds;
            generation = _sessionVersion;
            opener = -1;
        }
        else if (target.Level == 1)
        {
            controls = _childControls;
            buttons = _childButtons;
            actions = _childActions;
            pane = _childBounds;
            generation = _childGeneration;
            opener = _childOpenerIndex;
        }
        else
        {
            detail = "The requested menu pane level is unsupported.";
            return false;
        }
        bool hasChild = _childControls is not null;
        if (target.ChildGeneration != _childGeneration || target.ChildOpenerIndex != (hasChild ? _childOpenerIndex : null) ||
            target.HasOpenSubmenu != hasChild || target.PaneGeneration != generation || target.PaneOpenerIndex != opener ||
            controls is null || (uint)target.Index >= (uint)Math.Min(buttons.Length, actions.Length))
        {
            detail = "The ordered menu pane path changed.";
            return false;
        }
        action = actions[target.Index];
        if (!action.Enabled || action.IsSeparator || action.Label is null ||
            !string.Equals(action.Label, target.Label, StringComparison.Ordinal) ||
            !string.Equals(action.IsSeparator ? "separator" : action.IsSubmenu ? "submenu" : "action", target.Kind, StringComparison.Ordinal) ||
            action.IsSubmenu && (target.Level != 0 || action.Children is not { Length: > 0 }))
        {
            detail = "The requested row is missing, disabled, a separator or no longer matches its exact label and kind.";
            return false;
        }
        row = buttons[target.Index];
        if (_operation is not { } operation || !IsHostCurrent(operation) ||
            !ReferenceEquals(controls, target.Level == 0 ? _controls : _childControls))
        {
            detail = "The registered menu route is no longer stable.";
            return false;
        }
        return true;
    }

    private static (double X, double Y)? FindTestingHit(ControlCoordinator controls, Control target,
        LogicalBounds visible, LogicalBounds? occluder)
    {
        foreach (double fy in TestingMenuHitFractions)
        foreach (double fx in TestingMenuHitFractions)
        {
            double x = visible.X + visible.Width * fx;
            double y = visible.Y + visible.Height * fy;
            if (occluder?.Contains(x, y) == true) continue;
            if (controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _, completedLayoutOnly: true) &&
                ReferenceEquals(hit, target)) return (x, y);
        }
        return null;
    }

    internal void SetSavedFocus(Control? control, long attachmentVersion)
    {
        if (_disposed || _busy || _controls is null) return;
        _savedFocus = (control, attachmentVersion);
    }

    internal MenuOpenResult TryOpen(MenuOperationContext context)
    {
        if (_disposed) return MenuOpenResult.Unavailable;
        if (_busy || _controls is not null || _consumedReleases.Count > 0) return MenuOpenResult.Busy;
        if (!MenuMetrics.TryCapture(out MenuMetrics metrics)) return MenuOpenResult.InsufficientRoom;
        _menuMetrics = metrics;
        _busy = true;
        _opening = true;
        _openingActivationCompleted = false;
        _sessionVersion++;
        _cancelRequested = false;
        _operation = context;
        _mainCoordinator = context.MainCoordinator;
        long openingAttachment = _target.AttachmentVersion;
        _targetAttachment = openingAttachment;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        bool ActivationIsCurrent() => context.ValidateOpeningActivation?.Invoke() ?? true;
        bool ActivationAndPointerFocusAreCurrent() => ActivationIsCurrent() && IsOpeningPointerFocusCurrent(context);
        try
        {
            var savedFocus = context.Invocation == MenuInvocation.Pointer
                ? context.MainCoordinator.CaptureKeyboardFocus()
                : default;
            if (context.Invocation == MenuInvocation.Pointer)
            {
                _openingFocusRevision = savedFocus.FocusRevision;
                _openingInputRevision = savedFocus.InputRevision;
                _openingInteractionGeneration = context.MainCoordinator.InteractionGeneration;
                _openingPointerFocusCaptured = true;
                _savedFocus = (savedFocus.Control, savedFocus.AttachmentVersion);
            }
            if (!context.GeometryKnown || context.ContentBounds.Width <= 0 || context.ContentBounds.Height <= 0 ||
                !IsCurrent(context, requireFocus: false, requireTargetPlacement: false) || !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            MenuHostFacts facts = context.ReadHostFacts();
            if (facts.NativeGestureActive || facts.NativeInputBlocked) return MenuOpenResult.Unavailable;

            context.UpdateMainLayout();
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: false) || !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            if (context.MainCoordinator.HasInputInteraction || context.ReadHostFacts().NativeInputBlocked)
                return MenuOpenResult.Unavailable;
            if (_target.IsDisposed || _target.AttachmentVersion != openingAttachment ||
                _menuBarHeader && (_target is not Button header || !context.MainCoordinator.IsMenuBarHeaderEligible(header)))
                return MenuOpenResult.InvalidTarget;
            bool hasPlacement = context.MainCoordinator.TryGetDisplayPlacement(_target, out LogicalBounds targetBounds, out LogicalBounds targetClip);
            if (!IsOpeningPointerFocusCurrent(context)) return MenuOpenResult.Unavailable;
            if (!hasPlacement) return MenuOpenResult.InvalidTarget;
            _targetBoundsSnapshot = targetBounds;
            _targetClipSnapshot = targetClip;

            if (context.Invocation == MenuInvocation.Keyboard)
            {
                savedFocus = context.MainCoordinator.CaptureKeyboardFocus();
                _openingFocusRevision = savedFocus.FocusRevision;
                _openingInputRevision = savedFocus.InputRevision;
                _openingInteractionGeneration = context.MainCoordinator.InteractionGeneration;
            }
            _savedFocus = (savedFocus.Control, savedFocus.AttachmentVersion);
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: false)) return MenuOpenResult.Unavailable;
            facts = context.ReadHostFacts();
            double x, y;
            if (context.Invocation == MenuInvocation.Keyboard)
            {
                if (!facts.KeyboardFocused || !ReferenceEquals(savedFocus.Control, _target)) return MenuOpenResult.InvalidTarget;
                x = Math.Max(targetBounds.X, targetClip.X);
                y = Math.Min(targetBounds.Bottom, targetClip.Bottom);
            }
            else
            {
                x = context.PointerX;
                y = context.PointerY;
                if (!double.IsFinite(x) || !double.IsFinite(y) || !context.ContentBounds.Contains(x, y) ||
                    !targetBounds.Contains(x, y) || !targetClip.Contains(x, y)) return MenuOpenResult.InvalidTarget;
            }

            _actions = _actionSupplier(_savedFocus);
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) || !ActivationAndPointerFocusAreCurrent())
                return MenuOpenResult.Unavailable;
            _themeSnapshot = _themeSupplier()?.ToArray() ?? [];
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) || !ActivationAndPointerFocusAreCurrent())
                return MenuOpenResult.Unavailable;
            if (_actions.Length == 0) return MenuOpenResult.NoItems;
            if (!Open(context.ContentBounds, x, y)) return MenuOpenResult.InsufficientRoom;
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) ||
                !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;

            ControlCoordinator.MenuInputState expected = context.MainCoordinator.CaptureMenuInputState();
            if (expected.OperationSerial != context.OperationSerial || !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            _suspension = new ControlCoordinator.MenuSuspension(context.MainCoordinator, expected, context.OperationSerial);
            if (_target is Button targetButton)
            {
                if (context.RetireInvalidMenuTarget is not { } retireInvalidTarget ||
                    !context.MainCoordinator.AssociateMenuSuspension(_suspension, targetButton, _targetRegistrationId,
                        retireInvalidTarget)) return MenuOpenResult.Unavailable;
            }
            if (!ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            ControlCoordinator.MenuInputCompletion suspensionResult = context.MainCoordinator.TrySuspendMenuInput(
                expected, _suspension, preserveNumericDraft: true,
                registeredHeader: _menuBarHeader ? (Button)_target : null,
                registrationId: _menuBarHeader ? _targetRegistrationId : 0);
            if (suspensionResult != ControlCoordinator.MenuInputCompletion.Completed ||
                !context.MainCoordinator.IsMenuInputStateCurrent(_suspension.LastOwnedState) ||
                context.ValidateOpeningSuspension?.Invoke(_suspension) == false) return MenuOpenResult.Unavailable;
            _openingActivationCompleted = true;
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: true)) return MenuOpenResult.Unavailable;
            context.RequestRepaint();
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: true) ||
                !context.MainCoordinator.IsMenuInputStateCurrent(_suspension.LastOwnedState) ||
                context.ValidateOpeningSuspension?.Invoke(_suspension) == false) return MenuOpenResult.Unavailable;
            opened = true;
            _busy = false;
            _opening = false;
            return MenuOpenResult.Opened;
        }
        finally
        {
            if (!opened)
            {
                try { RetireOverlay(); }
                finally
                {
                    try
                    {
                        if (!_cancelRequested && _suspension is { WasSuspended: true } receipt && IsCoordinatorCurrent(context))
                            context.MainCoordinator.TryResumeMenuInput(receipt, context.ReadHostFacts().KeyboardFocused, _savedFocus.Control,
                                _savedFocus.AttachmentVersion, out _);
                    }
                    finally
                    {
                        ClearActiveState();
                    }
                }
            }
        }
    }

    internal bool Observe(MenuOperationContext context, Func<bool>? continuation = null)
    {
        if (_busy) return true;
        ControlCoordinator? overlayControls = _controls;
        if (overlayControls is null) return false;
        long sessionVersion = _sessionVersion;
        bool OwnsOverlay() => ReferenceEquals(_controls, overlayControls) && _sessionVersion == sessionVersion;
        _busy = true;
        _operation = context;
        bool keepOpen = false;
        bool Continue() => continuation?.Invoke() ?? true;
        try
        {
            context.UpdateMainLayout();
            if (!OwnsOverlay()) return true;
            if (!Continue()) { keepOpen = true; return true; }
            bool valid = context.GeometryKnown && context.GeometryRevision == _geometryRevision &&
                IsCurrent(context, requireFocus: false, requireTargetPlacement: true);
            if (!OwnsOverlay()) return true;
            if (!Continue()) { keepOpen = true; return true; }
            keepOpen = valid && UpdateOpenOverlay(context.ContentBounds, overlayControls, sessionVersion,
                () => OwnsOverlay() && Continue());
            if (!OwnsOverlay()) return true;
            if (!Continue()) { keepOpen = true; return true; }
            return keepOpen;
        }
        finally
        {
            if (OwnsOverlay())
            {
                _busy = false;
                if (!keepOpen && ReferenceEquals(_controls, overlayControls) && _sessionVersion == sessionVersion)
                    Dismiss(context, restoreSavedControl: true, expectedSessionVersion: sessionVersion);
            }
        }
    }

    internal bool Dismiss(MenuOperationContext context, bool restoreSavedControl, Action? finalAction = null,
        long expectedSessionVersion = 0)
    {
        if (expectedSessionVersion != 0 && expectedSessionVersion != _sessionVersion) return false;
        if (_busy)
        {
            _cancelRequested = true;
            return false;
        }
        if (_controls is null) return false;
        _busy = true;
        _opening = false;
        ControlCoordinator? main = _mainCoordinator;
        ControlCoordinator? overlayControls = _controls;
        Control? target = _target;
        long attachment = _targetAttachment;
        long revision = _geometryRevision;
        (Control? Control, long AttachmentVersion) savedFocus = _savedFocus;
        bool invokeAction = false;
        bool completed = false;
        LastDismissedState = default;
        ControlCoordinator.MenuSuspension? suspension = _suspension;
        _pendingPointerAction = -1;
        _selected = -1;
        try
        {
            context.EndNativeOwnership();
            if (suspension is null || !ReferenceEquals(suspension.Coordinator, main) ||
                !main!.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            if (_busy && IsHostCurrent(context) && ReferenceEquals(_controls, overlayControls))
            {
                overlayControls?.CancelInputAndClearHover();
                _childControls?.CancelInputAndClearHover();
            }
            if (!main.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            RetireOverlay();
            if (!main.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            if (IsHostAlive(context)) context.UpdateMainLayout();
            if (!main.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            MenuHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.MainCoordinatorCurrent || !ReferenceEquals(main, context.MainCoordinator)) return false;
            Control? restoreTarget = restoreSavedControl ? savedFocus.Control : null;
            long restoreAttachment = restoreSavedControl ? savedFocus.AttachmentVersion : 0;
            ControlCoordinator.MenuInputCompletion focusResult = main.TryResumeMenuInput(suspension,
                facts.KeyboardFocused, restoreTarget, restoreAttachment, out ControlCoordinator.MenuInputState completedState);
            completed = focusResult is ControlCoordinator.MenuInputCompletion.Completed or
                ControlCoordinator.MenuInputCompletion.CompletedWithoutTarget;
            if (!completed || !main.IsMenuInputStateCurrent(completedState)) return false;
            LastDismissedState = completedState;
            context.RequestRepaint();
            if (!main.IsMenuInputStateCurrent(completedState)) return false;

            if (finalAction is not null && main is not null && target is not null &&
                context.GeometryKnown && context.GeometryRevision == revision && IsHostCurrent(context))
            {
                facts = context.ReadHostFacts();
                invokeAction = facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent &&
                    facts.GeometryRevision == revision && ReferenceEquals(context.MainCoordinator, main) &&
                    !target.IsDisposed && target.AttachmentVersion == attachment &&
                    main.TryGetDisplayPlacement(target, out _, out _) &&
                    !target.IsDisposed && target.AttachmentVersion == attachment &&
                    ReferenceEquals(_target, target) && ReferenceEquals(main, _mainCoordinator) &&
                    ReferenceEquals(context.MainCoordinator, main) && IsHostCurrent(context) &&
                    context.ReadHostFacts() is { HostAlive: true, AcceptingInput: true, MainCoordinatorCurrent: true } afterPlacement &&
                    afterPlacement.GeometryRevision == revision;
            }
            if (invokeAction)
            {
                context.ReleasePointerCapture();
                invokeAction = main!.IsMenuInputStateCurrent(completedState) && IsHostCurrent(context) &&
                    context.ReadHostFacts().AcceptingInput;
            }
        }
        finally
        {
            try { RetireOverlay(); }
            finally { ClearActiveState(); }
        }

        if (invokeAction && finalAction is not null)
        {
            finalAction();
            return true;
        }
        _suspension = null;
        return completed;
    }

    internal ControlCoordinator.MenuInputCompletion RetireForHeaderReconciliation(
        ControlCoordinator.MenuSuspension receipt, MenuOperationContext context, Func<bool>? ownershipCurrent = null)
    {
        ControlCoordinator? main = _mainCoordinator;
        if (main is null || !ReferenceEquals(context.MainCoordinator, main) || !ReferenceEquals(_suspension, receipt) ||
            !receipt.WasSuspended || !ReferenceEquals(receipt.Coordinator, main) ||
            !main.IsMenuInputStateCurrent(receipt.LastOwnedState))
            return ControlCoordinator.MenuInputCompletion.Superseded;

        bool opening = _opening;
        ControlCoordinator? overlayControls = _controls;
        UiRoot? overlayRoot = _root;
        ControlCoordinator? overlayChildControls = _childControls;
        UiRoot? overlayChildRoot = _childRoot;
        _cancelRequested = true;
        _sessionVersion++;
        long retirementVersion = _sessionVersion;
        _opening = false;
        _openingActivationCompleted = true;
        ReleaseMenuSnapshot();
        _selected = -1;
        _pendingPointerAction = -1;
        _consumedReleases.Clear();
        if (!opening)
        {
            _suspension = null;
            _operation = null;
            _mainCoordinator = null;
            _savedFocus = default;
            _targetAttachment = 0;
        }
        _busy = true;
        ControlCoordinator.MenuInputCompletion completion = ControlCoordinator.MenuInputCompletion.Superseded;
        Exception? failure = null;
        try
        {
            context.EndNativeOwnership();
            if (!main.IsMenuInputStateCurrent(receipt.LastOwnedState) || ownershipCurrent?.Invoke() == false)
                completion = ControlCoordinator.MenuInputCompletion.Superseded;
            else
            {
                context.ReleasePointerCapture();
                if (main.IsMenuInputStateCurrent(receipt.LastOwnedState) && ownershipCurrent?.Invoke() != false)
                    completion = ControlCoordinator.MenuInputCompletion.Completed;
            }
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            try { RetireOverlay(overlayControls, overlayRoot, overlayChildControls, overlayChildRoot); }
            catch (Exception cleanupException)
            {
                failure = failure is null ? cleanupException : new AggregateException(failure, cleanupException);
            }
            if (_sessionVersion == retirementVersion && ReferenceEquals(_controls, null) && ReferenceEquals(_root, null) &&
                ReferenceEquals(_childControls, null) && ReferenceEquals(_childRoot, null))
            {
                if (!opening) ClearOwnership();
                _busy = false;
                _opening = false;
                _cancelRequested = true;
            }
        }
        if (failure is null && completion == ControlCoordinator.MenuInputCompletion.Completed &&
            (!main.IsMenuInputStateCurrent(receipt.LastOwnedState) || ownershipCurrent?.Invoke() == false))
            completion = ControlCoordinator.MenuInputCompletion.Superseded;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return completion;
    }

    private bool IsHostAlive(MenuOperationContext context)
    {
        MenuHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && ReferenceEquals(context.MainCoordinator, _mainCoordinator);
    }

    private bool IsCoordinatorCurrent(MenuOperationContext context)
    {
        MenuHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.MainCoordinatorCurrent && ReferenceEquals(context.MainCoordinator, _mainCoordinator);
    }

    private bool IsHostCurrent(MenuOperationContext context) => !_disposed && !_cancelRequested && IsHostAlive(context) &&
        context.ReadHostFacts().GeometryRevision == context.GeometryRevision;

    private bool IsCurrent(MenuOperationContext context, bool requireFocus, bool requireTargetPlacement)
    {
        if (!IsHostCurrent(context) || _target.IsDisposed ||
            _menuBarHeader && (_target is not Button header || !context.MainCoordinator.IsMenuBarHeaderEligible(header)) ||
            _target.AttachmentVersion != _targetAttachment || !IsOpeningPointerFocusCurrent(context)) return false;
        if ((_opening && !_openingActivationCompleted && context.ValidateOpeningActivation is not null &&
            !context.ValidateOpeningActivation()) || !IsOpeningPointerFocusCurrent(context)) return false;
        MenuHostFacts facts = context.ReadHostFacts();
        if (_opening && (facts.NativeGestureActive || facts.NativeInputBlocked)) return false;
        if (requireFocus && !facts.KeyboardFocused) return false;
        if (requireFocus && !IsOpeningFocusCurrent(context)) return false;
        if (!IsHostCurrent(context) || _target.IsDisposed || _target.AttachmentVersion != _targetAttachment) return false;
        if (requireTargetPlacement)
        {
            if (!context.MainCoordinator.TryGetDisplayPlacement(_target, out LogicalBounds bounds, out LogicalBounds clip) ||
                !IsOpeningPointerFocusCurrent(context)) return false;
            if (_menuBarHeader && (bounds != _targetBoundsSnapshot || clip != _targetClipSnapshot)) return false;
        }
        if (!IsHostCurrent(context) || _target.IsDisposed || _target.AttachmentVersion != _targetAttachment) return false;
        facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
            facts.GeometryRevision != context.GeometryRevision) return false;
        return IsOpeningPointerFocusCurrent(context) && (!requireFocus || (facts.KeyboardFocused && IsOpeningFocusCurrent(context) &&
            IsHostCurrent(context) && !_target.IsDisposed && _target.AttachmentVersion == _targetAttachment));
    }

    private bool IsOpeningPointerFocusCurrent(MenuOperationContext context)
    {
        if (!_openingPointerFocusCaptured || _openingActivationCompleted) return true;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        return ReferenceEquals(focus.Control, _savedFocus.Control) && focus.AttachmentVersion == _savedFocus.AttachmentVersion &&
            focus.FocusRevision == _openingFocusRevision;
    }

    private bool IsOpeningFocusCurrent(MenuOperationContext context)
    {
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        return ReferenceEquals(focus.Control, _target) && focus.AttachmentVersion == _targetAttachment &&
            focus.FocusRevision == _openingFocusRevision && focus.InputRevision == _openingInputRevision &&
            context.MainCoordinator.InteractionGeneration == _openingInteractionGeneration;
    }

    internal void RememberConsumedRelease(MenuPointerButton button) => _consumedReleases.Add(button);
    internal bool ConsumeMatchingRelease(MenuPointerButton button)
    {
        bool consumed = _consumedReleases.Remove(button);
        if (consumed && _pressedButton == button) { _pressedButton = null; _pressedPane = null; }
        return consumed;
    }
    internal bool HasConsumedRelease(MenuPointerButton button) => _consumedReleases.Contains(button);
    internal bool HasConsumedReleases => _consumedReleases.Count > 0;
    internal bool HasTrackedPointerPress => _pressedPane is not null && _pressedButton is { Kind: MenuPointerButtonKind.Left };
    internal void CancelConsumedReleases() => _consumedReleases.Clear();
    internal void CancelActions()
    {
        _actions = [];
        _childActions = [];
        _pendingPointerAction = -1;
        _childPendingPointerAction = -1;
        _consumedReleases.Clear();
    }

    private void ClearOwnership()
    {
        if (_suspension is { } receipt) receipt.Coordinator.ClearMenuSuspension(receipt);
        _targetAttachment = 0;
        _geometryRevision = 0;
        _openingFocusRevision = 0;
        _openingInputRevision = 0;
        _openingInteractionGeneration = 0;
        _openingPointerFocusCaptured = false;
        _targetBoundsSnapshot = default;
        _targetClipSnapshot = default;
        _savedFocus = default;
        _mainCoordinator = null;
        _operation = null;
        _suspension = null;
    }

    private void ClearActiveState()
    {
        ReleaseMenuSnapshot();
        ClearOwnership();
        _busy = false;
        _opening = false;
        _openingActivationCompleted = false;
        _cancelRequested = false;
    }

    private void ReleaseMenuSnapshot()
    {
        _actions = [];
        _childActions = [];
        _themeSnapshot = [];
        _pendingPointerAction = -1;
        _childPendingPointerAction = -1;
    }

    internal ContextMenuSession(Control target, Func<(Control? Control, long AttachmentVersion), MenuAction[]> actionSupplier,
        Func<IReadOnlyList<StyleSheet>?> themeSupplier, Action changed, PlainTextPreparer? prepareText = null,
        TextContentMeasurer? measureText = null, bool menuBarHeader = false,
        long targetRegistrationId = 0)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _menuBarHeader = menuBarHeader;
        _targetRegistrationId = targetRegistrationId;
        _actionSupplier = actionSupplier ?? throw new ArgumentNullException(nameof(actionSupplier));
        _themeSupplier = themeSupplier ?? throw new ArgumentNullException(nameof(themeSupplier));
        _changed = changed;
        _prepareText = prepareText;
        _measureText = measureText;
        _themeSnapshot = [];
    }

    private bool Open(LogicalBounds content, double x, double y)
    {
        if (_actions.Length == 0) return false;
        MenuMetrics metrics = _menuMetrics!.Value;
        if (!TryCalculatePaneSize(content, _actions.Length, metrics, out double width, out double height)) return false;
        double left = Math.Clamp(x, content.X, content.Right - width);
        double top = Math.Clamp(y, content.Y, content.Bottom - height);
        Bounds = new LogicalBounds(left, top, width, height);
        _root = new UiRoot();
        _root.AddClass("gubb-popup");
        if (_themeSnapshot.Count > 0) _root.AddClass("gubb-popup-themed");
        _root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. _themeSnapshot]);
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var pane = AddPane(_root, width, height, _actions.Length, metrics);
        _viewport = pane.Viewport;
        _column = pane.Column;
        _scrollBar = pane.ScrollBar;
        _buttons = new Control[_actions.Length];
        AddPaneRows(_column, _buttons, _actions, pane.InnerWidth, metrics, showSubmenuChevron: true,
            button => _pendingPointerAction = Array.IndexOf(_buttons, button));
        ControlCoordinator controls = new(_root, _changed, prepareText: _prepareText, measureText: _measureText);
        _controls = controls;
        controls.Update(Bounds);
        if (!ReferenceEquals(_controls, controls) || !OpeningIsCurrent()) return false;
        _selected = Array.FindIndex(_actions, item => item.Enabled);
        unchecked { _selectionRevision++; }
        if (_selected >= 0) controls.RevealAndSetKeyboardTarget(_buttons[_selected]);
        if (!ReferenceEquals(_controls, controls) || !OpeningIsCurrent()) return false;
        ApplySelectionStyle();
        if (!ReferenceEquals(_controls, controls) || !OpeningIsCurrent()) return false;
        controls.SetKeyboardFocus(true);
        return ReferenceEquals(_controls, controls) && OpeningIsCurrent();
    }

    private static bool TryCalculatePaneSize(LogicalBounds content, int actionCount, MenuMetrics metrics, out double width, out double height)
    {
        width = Math.Min(metrics.PreferredPaneWidth, content.Width);
        height = Math.Min(actionCount * metrics.RowStride + metrics.PanePadding * 2, content.Height);
        return !(width <= 0 || height < metrics.RowStride + metrics.PanePadding * 2);
    }

    private static void AddPaneRows(UiElement column, Control[] rows, MenuAction[] actions, double innerWidth, MenuMetrics metrics,
        bool showSubmenuChevron, Action<Button> onClick)
    {
        for (int i = 0; i < actions.Length; i++)
        {
            MenuAction action = actions[i];
            Control row = action.IsSeparator ? new MenuSeparatorControl() : new Button(
                showSubmenuChevron && action.IsSubmenu ? $"{action.Label}  ›" : action.Label);
            if (row is Button button)
            {
                button.SetFrameworkThemeFace(false);
                button.IsEnabled = action.Enabled;
                button.CheckState = action.IsChecked ? true : null;
                button.Click += (_, _) => onClick(button);
            }
            row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(innerWidth));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(action.IsSeparator ? metrics.RowStride : metrics.ButtonFaceHeight));
            row.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            row.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginBottom, action.IsSeparator ? 0d : metrics.RowStride - metrics.ButtonFaceHeight);
            row.LocalStyle.Set(LayoutProperties.PaddingLeft, Math.Min(metrics.PanePadding, innerWidth / 2));
            row.LocalStyle.Set(LayoutProperties.PaddingRight, Math.Min(metrics.PanePadding, innerWidth / 2));
            row.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
            row.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            row.AddClass(action.IsSeparator ? "menu-separator" : "menu-item");
            rows[i] = row;
            column.Add(row);
        }
    }

    private static (ScrollViewport Viewport, UiElement Column, ScrollBar? ScrollBar, double InnerWidth) AddPane(
        UiRoot root, double width, double height, int actionCount, MenuMetrics metrics)
    {
        bool overflows = actionCount * metrics.RowStride > height - metrics.PanePadding * 2;
        (double horizontalPadding, double innerWidth, double scrollbarWidth) = CalculatePaneWidths(width, overflows, metrics);
        var viewport = new ScrollViewport();
        var column = new UiElement();
        ScrollBar? scrollBar = overflows && scrollbarWidth > 0 ? new ScrollBar(viewport) : null;
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - metrics.PanePadding * 2));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (scrollBar is not null)
        {
            scrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(scrollbarWidth));
            scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - metrics.PanePadding * 2));
        }
        var grid = new UiElement();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        grid.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        grid.LocalStyle.Set(LayoutProperties.PaddingLeft, horizontalPadding);
        grid.LocalStyle.Set(LayoutProperties.PaddingRight, horizontalPadding);
        grid.LocalStyle.Set(LayoutProperties.PaddingTop, metrics.PanePadding);
        grid.LocalStyle.Set(LayoutProperties.PaddingBottom, metrics.PanePadding);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, scrollBar is null
            ? new GridTrackList(GridTrack.Pixels(innerWidth))
            : new GridTrackList(GridTrack.Pixels(innerWidth), GridTrack.Pixels(scrollbarWidth)));
        root.Add(grid);
        grid.Add(viewport);
        if (scrollBar is not null) grid.Add(scrollBar);
        viewport.Add(column);
        return (viewport, column, scrollBar, innerWidth);
    }

    private static (double HorizontalPadding, double InnerWidth, double ScrollbarWidth) CalculatePaneWidths(double width, bool reserveScrollbar, MenuMetrics metrics)
    {
        double minimumViewportWidth = Math.Min(1, width);
        double horizontalPadding = Math.Min(metrics.PanePadding, Math.Max(0, (width - minimumViewportWidth) / 2));
        if (!reserveScrollbar) return (horizontalPadding, Math.Max(minimumViewportWidth, width - horizontalPadding * 2), 0);
        double preferredScrollbarWidth = ScrollBar.ThumbWidth + metrics.ScrollbarGutterExtra;
        double innerWidth = Math.Max(minimumViewportWidth, width - horizontalPadding * 2 - Math.Min(preferredScrollbarWidth,
            Math.Max(0, width - horizontalPadding * 2 - minimumViewportWidth)));
        double scrollbarWidth = Math.Max(0, width - horizontalPadding * 2 - innerWidth);
        return (horizontalPadding, innerWidth, scrollbarWidth);
    }

    private bool OpenSubmenu(int index, MenuHostFacts facts)
    {
        if (_busy || !IsOpen || _childControls is not null || (uint)index >= (uint)_actions.Length ||
            !_actions[index].Enabled || _actions[index].Children is not { Length: > 0 } children ||
            _controls is not { } parentControls || _operation is not { } operation ||
            !parentControls.TryGetDisplayPlacement(_buttons[index], out LogicalBounds row, out LogicalBounds clip)) return false;
        long version = _sessionVersion;
        MenuMetrics metrics = _menuMetrics!.Value;
        MenuAction[] rootItems = _actions;
        Control[] rootButtons = _buttons;
        int priorSelected = _selected;
        long selectionRevision = _selectionRevision;
        if (!ReferenceEquals(_operation, operation) || !IsHostCurrent(operation) || !facts.HostAlive ||
            !facts.AcceptingInput || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked ||
            !ReferenceEquals(_controls, parentControls) || !ReferenceEquals(_actions, rootItems) ||
            !ReferenceEquals(_buttons, rootButtons) || _selected != priorSelected || _selectionRevision != selectionRevision) return false;
        double visibleTop = Math.Max(row.Y, clip.Y), visibleBottom = Math.Min(row.Bottom, clip.Bottom);
        double visibleLeft = Math.Max(row.X, clip.X), visibleRight = Math.Min(row.Right, clip.Right);
        if (visibleBottom <= visibleTop || visibleRight <= visibleLeft) return false;
        LogicalBounds content = operation.ContentBounds;
        if (!TryCalculatePaneSize(content, children.Length, metrics, out double width, out double height)) return false;
        double left = Bounds.Right + width <= content.Right ? Bounds.Right : Bounds.X - width;
        left = Math.Clamp(left, content.X, content.Right - width);
        double top = Math.Clamp(visibleTop, content.Y, content.Bottom - height);

        UiRoot? createdRoot = null;
        ControlCoordinator? createdControls = null;
        bool published = false;
        bool opened = false;
        _busy = true;
        try
        {
            var root = createdRoot = new UiRoot();
            root.AddClass("gubb-popup");
            if (_themeSnapshot.Count > 0) root.AddClass("gubb-popup-themed");
            root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. _themeSnapshot]);
            root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            var pane = AddPane(root, width, height, children.Length, metrics);
            ScrollViewport viewport = pane.Viewport;
            UiElement column = pane.Column;
            ScrollBar? scrollBar = pane.ScrollBar;
            Control[] buttons = new Control[children.Length];
            AddPaneRows(column, buttons, children, pane.InnerWidth, metrics, showSubmenuChevron: false,
                button => _childPendingPointerAction = Array.IndexOf(_childButtons, button));
            var controls = createdControls = new ControlCoordinator(root, _changed, prepareText: _prepareText, measureText: _measureText);
            _childRoot = root; _childControls = controls; _childViewport = viewport; _childColumn = column;
            _childScrollBar = scrollBar; _childButtons = buttons; _childActions = children; _childBounds = new(left, top, width, height);
            published = true;
            _childSelected = Array.FindIndex(children, item => item.Enabled);
            unchecked { _selectionRevision++; }
            controls.Update(_childBounds);
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            if (_childSelected >= 0 && !controls.RevealAndSetKeyboardTarget(buttons[_childSelected])) return false;
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            ApplyChildSelectionStyle();
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            controls.SetKeyboardFocus(true);
            opened = ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation);
            if (opened)
            {
                if (_childGeneration == long.MaxValue) { opened = false; return false; }
                _childGeneration++;
                _childOpenerIndex = index;
            }
            return opened;
        }
        finally
        {
            bool ownsTransition = _sessionVersion == version && ReferenceEquals(_controls, parentControls) &&
                ReferenceEquals(_operation, operation);
            if (ownsTransition)
            {
                try
                {
                    if (!opened)
                    {
                        if (published && createdRoot is not null)
                            RetireChildPane(createdRoot, createdControls);
                        else
                            DisposePane(createdControls, createdRoot);
                    }
                }
                finally
                {
                    if (_sessionVersion == version && ReferenceEquals(_controls, parentControls) &&
                        ReferenceEquals(_operation, operation) && _busy)
                    {
                        bool cancel = _cancelRequested || _disposed;
                        _busy = false;
                        if (cancel)
                            Dismiss(operation, restoreSavedControl: !_disposed, expectedSessionVersion: version);
                    }
                }
            }
        }
    }

    private bool ChildOpeningCurrent(long version, UiRoot root, ControlCoordinator controls, ControlCoordinator parentControls,
        MenuAction[] rootItems, Control[] rootButtons, int opener, int priorSelected, MenuOperationContext operation) =>
        _sessionVersion == version && ReferenceEquals(_childRoot, root) && ReferenceEquals(_childControls, controls) &&
        ReferenceEquals(_controls, parentControls) && ReferenceEquals(_actions, rootItems) && ReferenceEquals(_buttons, rootButtons) &&
        _selected == priorSelected && _busy && !_cancelRequested && !_disposed &&
        ReferenceEquals(_operation, operation) && _actions[opener].Enabled && IsHostCurrent(operation);

    private bool OpeningIsCurrent() => _busy && _opening && !_cancelRequested && _operation is { } operation && IsCurrent(operation, false, false);

    private bool UpdateOpenOverlay(LogicalBounds content, ControlCoordinator controls, long sessionVersion,
        Func<bool> stillOwnsOverlay)
    {
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        MenuOperationContext? operation = _operation;
        double priorScroll = _viewport?.ScrollOffsetForLayout ?? 0;
        controls.Update(Bounds);
        if (_viewport is not null && priorScroll != _viewport.ScrollOffsetForLayout) CloseSubmenu(restoreParentFocus: false);
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        if (_childControls is { } childControls)
        {
            childControls.Update(_childBounds);
            if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_childControls, childControls) ||
                _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        }
        if (operation is null) return false;
        bool hostCurrent = IsHostCurrent(operation);
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay() || !hostCurrent) return false;
        using (controls.Capture()) { }
        if (_childControls is { } capturedChild)
        {
            using (capturedChild.Capture()) { }
            if (!ReferenceEquals(_childControls, capturedChild) || !stillOwnsOverlay()) return false;
        }
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        hostCurrent = IsHostCurrent(operation);
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay() || !hostCurrent) return false;
        if (!content.Contains(Bounds.X, Bounds.Y) || Bounds.Right > content.Right || Bounds.Bottom > content.Bottom)
            return false;
        return true;
    }

    internal bool Contains(double x, double y) => IsOpen &&
        (_childControls is not null && _childBounds.Contains(x, y) || Bounds.Contains(x, y));

    internal MenuRouteResult RouteKey(MenuKeyInput key, bool repeat, MenuHostFacts facts)
    {
        if (_busy) return new(MenuRoute.Consumed);
        if (!IsOpen) return new(MenuRoute.ContinueContent);
        if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent)
            return new(MenuRoute.Consumed);
        if (_childControls is not null && !repeat && key is (MenuKeyInput.Left or MenuKeyInput.Escape))
        {
            CloseSubmenu(restoreParentFocus: true);
            return new(MenuRoute.Consumed);
        }
        if (key == MenuKeyInput.Escape && !repeat) return new(MenuRoute.Dismissed);
        if (key == MenuKeyInput.Tab && !repeat && _menuBarHeader)
            return new(MenuRoute.DismissedContinueNative);
        if (facts.NativeInputBlocked) return new(MenuRoute.Consumed);
        ControlCoordinator? controls = _childControls ?? _controls;
        if (controls?.HasInputInteraction == true) return new(MenuRoute.Consumed);
        if (repeat) return new(MenuRoute.Consumed);
        switch (key)
        {
            case MenuKeyInput.Up:
            case MenuKeyInput.Down:
                if (_childControls is not null) MoveChildSelection(key == MenuKeyInput.Down, facts);
                else MoveSelection(key == MenuKeyInput.Down, facts);
                return new(MenuRoute.Consumed);
            case MenuKeyInput.Left:
                return _menuBarHeader && _childControls is null ? new(MenuRoute.PreviousHeader) : new(MenuRoute.Consumed);
            case MenuKeyInput.Right:
                if (_childControls is null && OpenSubmenu(_selected, facts)) return new(MenuRoute.SubmenuOpened);
                if (_menuBarHeader && _childControls is null && !((uint)_selected < (uint)_actions.Length && _actions[_selected].IsSubmenu))
                    return new(MenuRoute.NextHeader);
                return new(MenuRoute.Consumed);
            case MenuKeyInput.Enter:
                if (_childControls is null && (uint)_selected < (uint)_actions.Length && _actions[_selected].IsSubmenu)
                    return OpenSubmenu(_selected, facts) ? new(MenuRoute.SubmenuOpened) : new(MenuRoute.Consumed);
                if (_childControls is not null)
                {
                    Action? childAction = TakeChildKeyboardActivation();
                    return childAction is null ? new(MenuRoute.Consumed) : new(MenuRoute.Invoke, childAction, _sessionVersion);
                }
                Action? action = TakeKeyboardActivation();
                return action is null ? new(MenuRoute.Consumed) : new(MenuRoute.Invoke, action, _sessionVersion);
            default:
                return new(MenuRoute.Consumed);
        }
    }

    private bool MoveChildSelection(bool down, MenuHostFacts facts)
    {
        if (_busy || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked ||
            !facts.MainCoordinatorCurrent || _childControls is not { } controls || _childSelected < 0) return true;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int prior = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        MenuOperationContext? operation = _operation;
        int candidate = _childSelected;
        for (int i = 0; i < actions.Length; i++)
        {
            candidate = Math.Clamp(candidate + (down ? 1 : -1), 0, actions.Length - 1);
            if (actions[candidate].Enabled)
            {
                if (operation is null || !controls.RevealAndSetKeyboardTarget(buttons[candidate])) return true;
                if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
                    !ReferenceEquals(_childActions, actions) || _sessionVersion != version || _childSelected != prior ||
                    _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation) || !IsHostCurrent(operation)) return true;
                _childSelected = candidate;
                unchecked { _selectionRevision++; }
                long selectedRevision = _selectionRevision;
                ApplyChildSelectionStyle();
                if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
                    !ReferenceEquals(_childActions, actions) || _sessionVersion != version || _childSelected != candidate ||
                    _selectionRevision != selectedRevision || !ReferenceEquals(_operation, operation) || !IsHostCurrent(operation)) return true;
                break;
            }
            if (candidate == 0 || candidate == actions.Length - 1) break;
        }
        return true;
    }

    private Action? TakeChildKeyboardActivation()
    {
        if (_busy || _childControls is not { } controls || (uint)_childSelected >= (uint)_childActions.Length ||
            !_childActions[_childSelected].Enabled || _childActions[_childSelected].Invoke is not { } action ||
            _operation is not { } operation) return null;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int selected = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        Control button = buttons[selected];
        bool SnapshotCurrent() => ReferenceEquals(_childControls, controls) && ReferenceEquals(_childButtons, buttons) &&
            ReferenceEquals(_childActions, actions) && _childSelected == selected && _sessionVersion == version &&
            _selectionRevision == selectionRevision && ReferenceEquals(_operation, operation) && !_busy;
        if (!controls.RevealAndSetKeyboardTarget(button) || !SnapshotCurrent()) return null;
        bool hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent()) return null;
        MenuHostFacts facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        Control? focused = controls.CaptureKeyboardFocus().Control;
        facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent() || !ReferenceEquals(focused, button)) return null;
        return action;
    }

    internal MenuRouteResult RoutePointerPress(MenuOperationContext context, MenuPointerButton button, double x, double y)
    {
        if (_busy) return new(MenuRoute.Consumed);
        if (!IsOpen) return new(MenuRoute.ContinueContent);
        MenuHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent) return new(MenuRoute.Consumed);
        ControlCoordinator? controls = _childControls is not null && _childBounds.Contains(x, y) ? _childControls : _controls;
        if (Contains(x, y))
        {
            if (button.Kind == MenuPointerButtonKind.Left)
            {
                long version = _sessionVersion;
                bool separator = IsSeparatorAt(x, y, controls);
                bool hostCurrent = IsHostCurrent(context);
                bool paneCurrent = ReferenceEquals(controls, _controls) || ReferenceEquals(controls, _childControls);
                if (!hostCurrent || !paneCurrent || version != _sessionVersion || !IsOpen)
                    return new(MenuRoute.Consumed);
                if (separator) return new(MenuRoute.Consumed);
            }
            if (button.Kind == MenuPointerButtonKind.Left && controls is not null)
            {
                _pressedPane = controls;
                _pressedButton = button;
                if (ReferenceEquals(controls, _controls))
                {
                    CloseSubmenu(restoreParentFocus: false);
                    _pendingPointerAction = -1;
                }
                else _childPendingPointerAction = -1;
                double priorParentScroll = ReferenceEquals(controls, _controls) ? _viewport?.ScrollOffsetForLayout ?? 0 : 0;
                controls.PointerPressed(x, y);
                if ((!ReferenceEquals(_controls, controls) && !ReferenceEquals(_childControls, controls)) || !IsOpen || !IsHostCurrent(context)) return new(MenuRoute.Consumed);
                if (ReferenceEquals(controls, _controls))
                {
                    if (_viewport is not null && priorParentScroll != _viewport.ScrollOffsetForLayout)
                        CloseSubmenu(restoreParentFocus: false);
                    SyncSelectionFromFocus();
                }
                else SyncChildSelectionFromFocus(controls);
            }
            return new(MenuRoute.Consumed);
        }
        bool insideContent = context.ContentBounds.Contains(x, y);
        if (insideContent) _consumedReleases.Add(button);
        return new(insideContent ? MenuRoute.Dismissed : MenuRoute.DismissedContinueNative);
    }

    private bool IsSeparatorAt(double x, double y, ControlCoordinator? controls)
    {
        if (controls is null) return false;
        Control[] buttons = ReferenceEquals(controls, _childControls) ? _childButtons : _buttons;
        MenuAction[] actions = ReferenceEquals(controls, _childControls) ? _childActions : _actions;
        for (int i = 0; i < actions.Length; i++)
            if (actions[i].IsSeparator && controls.TryGetDisplayPlacement(buttons[i], out LogicalBounds bounds, out LogicalBounds clip) &&
                bounds.Contains(x, y) && clip.Contains(x, y)) return true;
        return false;
    }

    internal MenuRouteResult RoutePointerRelease(MenuOperationContext context, MenuPointerButton button, double x, double y)
    {
        if (_busy) return new(MenuRoute.Consumed);
        if (!IsOpen) return new(MenuRoute.ContinueContent);
        MenuHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent) return new(MenuRoute.Consumed);
        bool ownsRelease = _pressedButton == button && _pressedPane is not null;
        ControlCoordinator? controls = ownsRelease ? _pressedPane : null;
        if (!ownsRelease) return new(MenuRoute.Consumed);
        if (button.Kind == MenuPointerButtonKind.Left && controls?.HasMouseInteraction == true)
        {
            double priorParentScroll = ReferenceEquals(controls, _controls) ? _viewport?.ScrollOffsetForLayout ?? 0 : 0;
            controls.PointerReleased(x, y);
            if ((!ReferenceEquals(_controls, controls) && !ReferenceEquals(_childControls, controls)) || !IsOpen || !IsHostCurrent(context)) return new(MenuRoute.Consumed);
            if (ReferenceEquals(controls, _controls) && _viewport is not null && priorParentScroll != _viewport.ScrollOffsetForLayout)
                CloseSubmenu(restoreParentFocus: false);
            if (ReferenceEquals(_pressedPane, controls) && _pressedButton == button)
            { _pressedPane = null; _pressedButton = null; }
            Action? action = ReferenceEquals(controls, _childControls) ? TakeChildPointerActivation() : TakePointerActivation();
            if (action is not null) return new(MenuRoute.Invoke, action, _sessionVersion);
            int submenu = ReferenceEquals(controls, _controls) ? TakePointerSubmenu() : -1;
            if (submenu >= 0 && OpenSubmenu(submenu, facts))
                return new(MenuRoute.SubmenuOpened);
        }
        if (ownsRelease && ReferenceEquals(_pressedPane, controls) && _pressedButton == button)
        { _pressedPane = null; _pressedButton = null; }
        return new(MenuRoute.Consumed);
    }

    private bool MoveSelection(bool down, MenuHostFacts facts)
    {
        if (_busy || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked || !facts.MainCoordinatorCurrent) return true;
        ControlCoordinator? controls = _controls;
        if (controls is null || _selected < 0) return true;
        int candidate = _selected;
        for (int i = 0; i < _actions.Length; i++)
        {
            candidate = Math.Clamp(candidate + (down ? 1 : -1), 0, _actions.Length - 1);
            if (_actions[candidate].Enabled)
            {
                Control[] buttons = _buttons;
                MenuAction[] actions = _actions;
                long version = _sessionVersion;
                int priorSelection = _selected;
                long selectionRevision = _selectionRevision;
                MenuOperationContext? operation = _operation;
                double priorScroll = _viewport?.ScrollOffsetForLayout ?? 0;
                if (operation is null || !controls.RevealAndSetKeyboardTarget(buttons[candidate])) return true;
                if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != priorSelection ||
                    _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return true;
                if (_viewport is not null && priorScroll != _viewport.ScrollOffsetForLayout)
                    CloseSubmenu(restoreParentFocus: false);
                bool hostCurrent = IsHostCurrent(operation);
                if (!hostCurrent || !ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != priorSelection ||
                    _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return true;
                _selected = candidate;
                unchecked { _selectionRevision++; }
                long selectedRevision = _selectionRevision;
                ApplySelectionStyle();
                if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != candidate ||
                    _selectionRevision != selectedRevision || !ReferenceEquals(_operation, operation)) return true;
                hostCurrent = IsHostCurrent(operation);
                if (!hostCurrent || !ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != candidate ||
                    _selectionRevision != selectedRevision || !ReferenceEquals(_operation, operation)) return true;
                break;
            }
            if (candidate == 0 || candidate == _actions.Length - 1) break;
        }
        return true;
    }

    private void SyncSelectionFromFocus()
    {
        if (_busy) return;
        ControlCoordinator? controls = _controls;
        if (controls is null) return;
        Control? focused = controls.CaptureKeyboardFocus().Control;
        if (!ReferenceEquals(_controls, controls) || _operation is not { } operation || !IsHostCurrent(operation)) return;
        int index = Array.FindIndex(_buttons, button => ReferenceEquals(button, focused));
        if (index >= 0 && _actions[index].Enabled && index != _selected)
        { _selected = index; unchecked { _selectionRevision++; } ApplySelectionStyle(); }
    }

    private void SyncChildSelectionFromFocus(ControlCoordinator controls)
    {
        if (_busy || !ReferenceEquals(_childControls, controls) || _operation is not { } operation) return;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int priorSelected = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        Control? focused = controls.CaptureKeyboardFocus().Control;
        if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
            !ReferenceEquals(_childActions, actions) || _childSelected != priorSelected ||
            _sessionVersion != version || _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return;
        int index = Array.FindIndex(buttons, button => ReferenceEquals(button, focused));
        if (index < 0 || !actions[index].Enabled || index == priorSelected) return;
        if (!IsHostCurrent(operation) || !ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
            !ReferenceEquals(_childActions, actions) || _childSelected != priorSelected ||
            _sessionVersion != version || _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return;
        _childSelected = index;
        unchecked { _selectionRevision++; }
        ApplyChildSelectionStyle();
    }

    internal void PointerMoved(double x, double y)
    {
        if (_busy) return;
        ControlCoordinator? controls = _pressedPane?.HasMouseInteraction == true ? _pressedPane :
            _childControls is not null && _childBounds.Contains(x, y) ? _childControls : _controls;
        _lastPointerCoordinator = controls;
        if (controls is null) return;
        if (_operation is not { } operation || !IsHostCurrent(operation)) return;
        if (ReferenceEquals(controls, _childControls))
        {
            controls.PointerMoved(x, y);
            SyncChildSelectionFromFocus(controls);
            return;
        }
        double beforeScroll = _viewport?.ScrollOffsetForLayout ?? 0;
        Control[] buttons = _buttons;
        controls.PointerMoved(x, y);
        if (_viewport is not null && beforeScroll != _viewport.ScrollOffsetForLayout) { CloseSubmenu(restoreParentFocus: false); return; }
        if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !IsHostCurrent(operation) || controls.HasMouseInteraction) return;

        for (int i = 0; i < buttons.Length; i++)
        {
            Control button = buttons[i];
            if (!_actions[i].Enabled || !controls.TryGetDisplayPlacement(button, out LogicalBounds bounds, out LogicalBounds clip)) continue;
            if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !IsHostCurrent(operation)) return;
            if (!bounds.Contains(x, y) || !clip.Contains(x, y)) continue;
            if (i == _selected) return;

            MenuAction[] actions = _actions;
            long version = _sessionVersion;
            long selectionRevision = _selectionRevision;
            int priorSelection = _selected;
            Control? focused = controls.CaptureKeyboardFocus().Control;
            bool focusChanged = !ReferenceEquals(focused, button);
            if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                _sessionVersion != version || _selectionRevision != selectionRevision || _selected != priorSelection ||
                !ReferenceEquals(_operation, operation)) return;
            bool hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || _controls != controls || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                _sessionVersion != version || _selectionRevision != selectionRevision || _selected != priorSelection ||
                !ReferenceEquals(_operation, operation)) return;
            bool targeted = controls.SetKeyboardTarget(button);
            if (!targeted || _controls != controls || !ReferenceEquals(_buttons, buttons) ||
                !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selectionRevision != selectionRevision ||
                _selected != priorSelection || !ReferenceEquals(_operation, operation)) return;
            hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || _controls != controls || !ReferenceEquals(_buttons, buttons) ||
                !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selectionRevision != selectionRevision ||
                _selected != priorSelection || !ReferenceEquals(_operation, operation)) return;
            _selected = i;
            unchecked { _selectionRevision++; }
            if (_childControls is not null) CloseSubmenu(restoreParentFocus: false);
            long postStyleSelectionRevision = _selectionRevision;
            long postStyleVersion = _sessionVersion;
            MenuAction[] currentActions = _actions;
            ApplySelectionStyle();
            if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, currentActions) ||
                _sessionVersion != postStyleVersion || _selectionRevision != postStyleSelectionRevision ||
                _selected != i || !ReferenceEquals(_operation, operation)) return;
            hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || _controls != controls || !ReferenceEquals(_buttons, buttons) ||
                !ReferenceEquals(_actions, currentActions) || _sessionVersion != postStyleVersion ||
                _selectionRevision != postStyleSelectionRevision || _selected != i || !ReferenceEquals(_operation, operation)) return;
            if (!focusChanged) _changed();
            return;
        }
    }

    internal bool RouteWheel(MenuOperationContext context, double x, double y, double dx, double dy, bool shift)
    {
        if (_busy) return true;
        if (!IsOpen) return false;
        long version = _sessionVersion;
        ControlCoordinator? controls = _controls;
        Control[] buttons = _buttons;
        MenuAction[] actions = _actions;
        unchecked { _selectionRevision++; }
        long wheelRevision = _selectionRevision;
        bool WheelContinuation() => ReferenceEquals(_controls, controls) && ReferenceEquals(_buttons, buttons) &&
            _sessionVersion == version && _selectionRevision == wheelRevision;
        if (controls is null) return true;
        MenuHostFacts facts = context.ReadHostFacts();
        if (!WheelContinuation() || !facts.HostAlive || !facts.AcceptingInput || facts.NativeInputBlocked || facts.NativeGestureActive) return true;
        bool hostCurrent = IsHostCurrent(context);
        if (!WheelContinuation() || !hostCurrent || !Observe(context, WheelContinuation) || !WheelContinuation() ||
            version != _sessionVersion || _selectionRevision != wheelRevision || !ReferenceEquals(_controls, controls) ||
            !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions)) return true;
        ControlCoordinator? pane = _childControls is not null && _childBounds.Contains(x, y) ? _childControls : controls;
        if (!(ReferenceEquals(pane, controls) ? Bounds : _childBounds).Contains(x, y)) return true;
        _pendingPointerAction = -1;
        facts = context.ReadHostFacts();
        if (!WheelContinuation() || !ReferenceEquals(_actions, actions) || !facts.HostAlive || !facts.AcceptingInput ||
            facts.NativeInputBlocked || facts.NativeGestureActive) return true;
        hostCurrent = IsHostCurrent(context);
        if (!WheelContinuation() || !ReferenceEquals(_actions, actions) || !hostCurrent) return true;
        pane.CancelInputAndClearHover();
        if (!WheelContinuation() || !ReferenceEquals(_actions, actions)) return true;
        hostCurrent = IsHostCurrent(context);
        if (!hostCurrent || !WheelContinuation() || !ReferenceEquals(_actions, actions)) return true;
        _pendingPointerAction = -1;
        double priorScroll = ReferenceEquals(pane, controls) ? _viewport?.ScrollOffsetForLayout ?? 0 : _childViewport?.ScrollOffsetForLayout ?? 0;
        pane.PointerWheelDistance(x, y, dx, dy, shift);
        double nextScroll = ReferenceEquals(pane, controls) ? _viewport?.ScrollOffsetForLayout ?? priorScroll : _childViewport?.ScrollOffsetForLayout ?? priorScroll;
        if (priorScroll != nextScroll && ReferenceEquals(pane, controls)) CloseSubmenu(restoreParentFocus: false);
        return true;
    }

    internal Action? TakePointerActivation()
    {
        if (_busy) return null;
        int index = _pendingPointerAction;
        if ((uint)index >= (uint)_actions.Length || !_actions[index].Enabled || _actions[index].IsSubmenu) return null;
        _pendingPointerAction = -1;
        return _actions[index].Invoke;
    }

    private int TakePointerSubmenu()
    {
        if (_busy) return -1;
        int index = _pendingPointerAction;
        _pendingPointerAction = -1;
        return (uint)index < (uint)_actions.Length && _actions[index].Enabled && _actions[index].IsSubmenu ? index : -1;
    }

    private Action? TakeChildPointerActivation()
    {
        if (_busy) return null;
        int index = _childPendingPointerAction;
        _childPendingPointerAction = -1;
        return (uint)index < (uint)_childActions.Length && _childActions[index].Enabled ? _childActions[index].Invoke : null;
    }

    private void ApplyChildSelectionStyle()
    {
        ControlCoordinator? controls = _childControls;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int selected = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        MenuOperationContext? operation = _operation;
        if (controls is null || operation is null) return;
        for (int i = 0; i < buttons.Length; i++)
        {
            bool hasClass = buttons[i].Classes.Contains("menu-selected", StringComparer.Ordinal);
            if (i == selected && !hasClass) buttons[i].AddClass("menu-selected");
            else if (i != selected && hasClass) buttons[i].RemoveClass("menu-selected");
            if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
                !ReferenceEquals(_childActions, actions) || _sessionVersion != version || _childSelected != selected ||
                _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return;
            bool hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || !ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) || !ReferenceEquals(_childActions, actions) ||
                _sessionVersion != version || _childSelected != selected || _selectionRevision != selectionRevision ||
                !ReferenceEquals(_operation, operation)) return;
        }
    }

    private void CloseSubmenu(bool restoreParentFocus)
    {
        ControlCoordinator? childControls = _childControls;
        UiRoot? childRoot = _childRoot;
        if (childControls is null && childRoot is null) return;
        if (ReferenceEquals(_pressedPane, childControls) && _pressedButton is { Kind: MenuPointerButtonKind.Left } pressed)
            _consumedReleases.Add(pressed);
        RetireChildPane(childRoot, childControls);
        if (restoreParentFocus && _selected >= 0 && _controls is { } parent && (uint)_selected < (uint)_buttons.Length)
        {
            Control[] buttons = _buttons;
            int selected = _selected;
            long version = _sessionVersion;
            if (parent.RevealAndSetKeyboardTarget(buttons[selected]) && ReferenceEquals(_controls, parent) &&
                ReferenceEquals(_buttons, buttons) && _selected == selected && _sessionVersion == version)
                parent.SetKeyboardFocus(true);
        }
        _changed();
    }

    private void RetireChildPane(UiRoot? root, ControlCoordinator? controls)
    {
        if (!ReferenceEquals(_childRoot, root) || !ReferenceEquals(_childControls, controls)) return;
        _childControls = null; _childRoot = null; _childViewport = null; _childColumn = null; _childScrollBar = null;
        _childButtons = []; _childActions = []; _childSelected = -1; _childPendingPointerAction = -1; _childOpenerIndex = -1;
        if (ReferenceEquals(_lastPointerCoordinator, controls)) _lastPointerCoordinator = null;
        _pendingPointerAction = -1; _childBounds = default;
        if (ReferenceEquals(_pressedPane, controls)) { _pressedPane = null; _pressedButton = null; }
        try { controls?.CancelInputAndClearHover(); }
        finally { DisposePane(controls, root); }
    }

    private static void DisposePane(ControlCoordinator? controls, UiRoot? root)
    {
        try { controls?.Dispose(); }
        finally { root?.Dispose(); }
    }

    internal Action? TakeKeyboardActivation()
    {
        if (_busy) return null;
        if ((uint)_selected >= (uint)_actions.Length || !_actions[_selected].Enabled) return null;
        ControlCoordinator? controls = _controls;
        Control[] buttons = _buttons;
        MenuAction[] actions = _actions;
        int selected = _selected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        MenuAction selectedAction = actions[selected];
        MenuOperationContext? operation = _operation;
        if (controls is null || operation is null || !controls.RevealAndSetKeyboardTarget(buttons[selected])) return null;
        bool SnapshotCurrent() => ReferenceEquals(_controls, controls) && ReferenceEquals(_buttons, buttons) &&
            ReferenceEquals(_actions, actions) && _selected == selected && _sessionVersion == version &&
            _selectionRevision == selectionRevision && ReferenceEquals(_operation, operation) && !_busy;
        if (!SnapshotCurrent()) return null;
        bool hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent()) return null;
        MenuHostFacts facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        Control? focused = controls.CaptureKeyboardFocus().Control;
        facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent() || !ReferenceEquals(focused, buttons[selected])) return null;
        return selectedAction.Invoke;
    }

    internal ControlFrame? Capture()
    {
        if (_busy && !_opening) return null;
        ControlCoordinator? parent = _controls;
        ControlCoordinator? child = _childControls;
        if (parent is null) return null;
        long version = _sessionVersion;
        ControlFrame? parentFrame = parent.Capture();
        if (parentFrame is null || !ReferenceEquals(_controls, parent) || !ReferenceEquals(_childControls, child) || _sessionVersion != version)
        { parentFrame?.Dispose(); return null; }
        if (child is null) return parentFrame;
        ControlFrame? childFrame;
        try { childFrame = child.Capture(); }
        catch { parentFrame.Dispose(); throw; }
        if (childFrame is null || !ReferenceEquals(_controls, parent) || !ReferenceEquals(_childControls, child) || _sessionVersion != version)
        {
            try { childFrame?.Dispose(); }
            finally { parentFrame.Dispose(); }
            return null;
        }
        try { return ControlFrame.CombineOwned(parentFrame, childFrame); }
        catch
        {
            try { childFrame.Dispose(); }
            finally { parentFrame.Dispose(); }
            throw;
        }
    }

    private void ApplySelectionStyle()
    {
        Control[] buttons = _buttons;
        MenuAction[] actions = _actions;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        int selectedIndex = _selected;
        MenuOperationContext? operation = _operation;
        if (operation is null) return;
        for (int i = 0; i < buttons.Length; i++)
        {
            bool selected = i == selectedIndex;
            bool hasClass = buttons[i].Classes.Contains("menu-selected", StringComparer.Ordinal);
            if (selected != hasClass)
            {
                if (selected) buttons[i].AddClass("menu-selected");
                else buttons[i].RemoveClass("menu-selected");
                if (!ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                    _sessionVersion != version || _selectionRevision != selectionRevision || _selected != selectedIndex ||
                    !ReferenceEquals(_operation, operation)) return;
                bool hostCurrent = IsHostCurrent(operation);
                if (!hostCurrent || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                    _sessionVersion != version || _selectionRevision != selectionRevision || _selected != selectedIndex ||
                    !ReferenceEquals(_operation, operation)) return;
            }
        }
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls;
        UiRoot? root = _root;
        ControlCoordinator? childControls = _childControls;
        UiRoot? childRoot = _childRoot;
        DetachOverlayState();
        DisposePanes(controls, root, childControls, childRoot);
    }

    private void RetireOverlay(ControlCoordinator? controls, UiRoot? root,
        ControlCoordinator? childControls, UiRoot? childRoot)
    {
        if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_root, root) ||
            !ReferenceEquals(_childControls, childControls) || !ReferenceEquals(_childRoot, childRoot)) return;
        DetachOverlayState();
        DisposePanes(controls, root, childControls, childRoot);
    }

    private void DetachOverlayState()
    {
        _controls = null; _root = null; _viewport = null; _column = null; _scrollBar = null;
        _buttons = []; _selected = -1; _pendingPointerAction = -1;
        _childControls = null; _childRoot = null; _childViewport = null; _childColumn = null; _childScrollBar = null;
        _childButtons = []; _childActions = []; _childSelected = -1; _childPendingPointerAction = -1;
        _pressedPane = null; _pressedButton = null; _childBounds = default;
    }

    private static void DisposePanes(ControlCoordinator? controls, UiRoot? root, ControlCoordinator? childControls, UiRoot? childRoot)
    {
        try { childControls?.Dispose(); }
        finally
        {
            try { childRoot?.Dispose(); }
            finally
            {
                try { controls?.Dispose(); }
                finally { root?.Dispose(); }
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _cancelRequested = true;
        CancelActions();
        if (_busy) return;
        _busy = true;
        try { RetireOverlay(); }
        finally
        {
            ClearOwnership();
            ReleaseMenuSnapshot();
            _opening = false;
            _busy = false;
            CancelConsumedReleases();
        }
    }
}

internal static class MenuFallbackTheme
{
    private static readonly Lazy<StyleSheet> Cached = new(Load);
    internal static StyleSheet Sheet => Cached.Value;

    private static StyleSheet Load()
    {
        const string resourceName = "Gubb.Themes.ContextMenuFallback.gubb";
        using var stream = typeof(MenuFallbackTheme).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The context-menu fallback resource '{resourceName}' is missing.");
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }
}
