using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

/// <summary>Owns the private, in-content calendar overlay for one DatePicker request.</summary>
internal sealed class DatePickerSession : IPopupSession
{
    private static long _testingPopupGeneration;
    private readonly record struct PopupMetrics(double Width, double Height)
    {
        internal static bool TryCapture(LogicalBounds viewport, IReadOnlyList<StyleSheet> themes,
            IReadOnlyList<StyleSheet> authors, out PopupMetrics metrics)
        {
            metrics = default;
            var root = new UiRoot();
            try
            {
                root.AddClass("gubb-popup");
                root.AddClass("gubb-date-picker-popup");
                if (themes.Count > 0) root.AddClass("gubb-popup-themed");
                root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. themes]);
                root.SetStyleSheets(authors);
                root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                root.AddChild(new Calendar(DateOnly.MinValue));
                _ = new StyleResolver().Update(root, viewport.Width, viewport.Height);
                if (HasMetricDiagnostic(root, "width", "height") ||
                    !TryPixels(root, LayoutProperties.Width, out double width) ||
                    !TryPixels(root, LayoutProperties.Height, out double height)) return false;
                metrics = new(width, height);
                return true;
            }
            finally { root.Dispose(); }
        }

        private static bool TryPixels(UiElement element, StyleProperty<LayoutLength> property, out double value)
        {
            value = 0;
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> style)) return false;
            LayoutLength length = style.Value;
            value = length.Value;
            return length.Kind == LayoutLengthKind.Pixels && double.IsFinite(value) && value > 0;
        }

        private static bool HasMetricDiagnostic(UiRoot root, params string[] properties) =>
            root.StyleDiagnosticsTruncated || root.StyleDiagnostics.Any(diagnostic =>
                ReferenceEquals(diagnostic.Element, root) && properties.Contains(diagnostic.PropertyName, StringComparer.Ordinal));
    }

    private DatePicker? _owner;
    private PopupOpenRequest? _request;
    private UiRoot? _root;
    private Calendar? _calendar;
    private ControlCoordinator? _controls;
    private PopupOperationContext? _operation;
    private readonly PlainTextPreparer? _prepareText;
    private readonly TextContentMeasurer? _measureText;
    private readonly Action _changed;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private DateOnly? _pendingActivation;
    private (DateOnly Date, long Version)? _pendingCommit;
    private bool _busy, _opening, _cancelRequested, _disposed;
    private bool _suspendedMainFocus, _mainFocusSuspensionSucceeded;
    private long _suspendedFocusRevision, _restoredFocusRevision, _geometryRevision, _sessionVersion;
    private long _testingPopupGenerationValue;

    public bool IsModal => _busy || _controls is not null;
    public bool IsOpen => !_busy && _controls is not null;
    public bool HasConsumedReleases => _consumedReleases.Count != 0;
    public bool HasTrackedPointerPress => _controls?.HasMouseInteraction == true;
    public LogicalBounds Bounds { get; private set; }
    public ControlCoordinator? Controls => _controls;
    public long GeometryRevision => _geometryRevision;
    public bool CanContinueContentInput(PopupOperationContext context) => false;
    UiElement IPopupSession.Owner => _owner ?? throw new ObjectDisposedException(nameof(DatePickerSession));
    internal long TestingPopupGeneration
    {
        get
        {
            if (_testingPopupGenerationValue != 0) return _testingPopupGenerationValue;
            if (!IsOpen) return 0;
            long generation = Interlocked.Increment(ref _testingPopupGeneration);
            if (generation <= 0) throw new InvalidOperationException("DatePicker popup testing identity space is exhausted.");
            return _testingPopupGenerationValue = generation;
        }
    }
    internal DatePicker? TestingOwner => _owner;
    internal Calendar? TestingCalendar => IsOpen && _controls is { HasCompletedObservationLayout: true } ? _calendar : null;
    internal (double X, double Y)? TestingPointer => _controls?.ObservedPointer;

    internal bool ValidateTestingDateLocator(long ownerIdentity, long ownerAttachment, long popupGeneration,
        long mappingRevision, DateOnly displayMonth, DateOnly date, double? x, double? y,
        out LogicalBounds bounds, out LogicalBounds visible, out bool hit)
    {
        bounds = default;
        visible = default;
        hit = false;
        DatePicker? owner = _owner;
        PopupOpenRequest? request = _request;
        Calendar? calendar = TestingCalendar;
        if (owner is null || request is null || calendar is null || _controls is not { } controls) return false;
        if (_operation is not { } currentOperation || !IsCurrent(currentOperation, checkFocus: false) ||
            owner.IsDisposed || owner.TestingIdentity != ownerIdentity || owner.AttachmentVersion != ownerAttachment ||
            request.AttachmentVersion != ownerAttachment || _testingPopupGenerationValue != popupGeneration ||
            calendar.MappingRevision != mappingRevision ||
            calendar.DisplayMonth != new DateOnly(displayMonth.Year, displayMonth.Month, 1)) return false;
        return calendar.TryGetVisibleDayPlacement(date, controls, Bounds, x, y, out _, out bounds, out visible, out hit);
    }

    internal DatePickerSession(PopupOpenRequest request, PlainTextPreparer? prepareText,
        TextContentMeasurer? measureText, Action changed)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        request.Cancelled = RequestCancelled;
        _owner = request.Owner as DatePicker ?? throw new ArgumentException("The request must belong to a DatePicker.", nameof(request));
        _prepareText = prepareText;
        _measureText = measureText;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public PopupOpenResult TryOpen(PopupOperationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        PopupOpenRequest? request = _request;
        DatePicker? owner = _owner;
        if (_disposed || request is null || owner is null || owner.IsDisposed || !owner.PartsAlive) return PopupOpenResult.Unavailable;
        if (_busy || _controls is not null || HasConsumedReleases) return PopupOpenResult.Busy;
        _busy = _opening = true;
        _sessionVersion++;
        _testingPopupGenerationValue = 0;
        _cancelRequested = false;
        _operation = context;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        try
        {
            if (!IsCurrent(context, true)) return PopupOpenResult.Unavailable;
            OverlayHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || facts.NativeGestureActive || facts.NativeInputBlocked)
                return PopupOpenResult.Unavailable;
            context.UpdateMainLayout();
            if (!IsCurrent(context, true)) return PopupOpenResult.InvalidOwner;
            if (!context.MainCoordinator.TryGetPopupOwnerPlacement(owner, out LogicalBounds anchor, out LogicalBounds clip) ||
                !IsCurrent(context, true) || anchor != request.AnchorBounds || clip != request.AnchorClip) return PopupOpenResult.InvalidOwner;
            if (!TryBuildOverlay(context, anchor)) return PopupOpenResult.InsufficientRoom;

            _suspendedMainFocus = true;
            bool suspended = request.TrySuspendMainKeyboardFocus();
            _suspendedFocusRevision = request.FocusRevision;
            _mainFocusSuspensionSucceeded = suspended;
            if (!suspended || !IsCurrent(context, false)) return PopupOpenResult.Unavailable;
            if (!FocusCandidate() || !IsCurrent(context, false)) return PopupOpenResult.Unavailable;
            ControlCoordinator? controls = _controls;
            if (controls is null) return PopupOpenResult.Unavailable;
            controls.SetKeyboardFocus(true);
            if (!ReferenceEquals(_controls, controls) || !IsCurrent(context, false)) return PopupOpenResult.Unavailable;
            context.RequestRepaint();
            if (!IsCurrent(context, false)) return PopupOpenResult.Unavailable;
            opened = true;
            _opening = _busy = false;
            return PopupOpenResult.Opened;
        }
        finally
        {
            if (!opened)
            {
                try { context.BeforeSelectionCommit(); }
                catch
                {
                    try { RetireOverlay(); }
                    finally { ClearActiveState(); if (_disposed) FinalizeDisposed(); }
                    throw;
                }
                try { RetireOverlay(); }
                finally
                {
                    try { RestoreMainFocus(context, true); }
                    finally { ClearActiveState(); if (_disposed) FinalizeDisposed(); }
                }
            }
        }
    }

    public bool Observe(PopupOperationContext context)
    {
        if (_busy) return true;
        if (_controls is null) return false;
        _busy = true;
        _operation = context;
        bool keep = false;
        try
        {
            context.UpdateMainLayout();
            keep = IsCurrent(context, false) && UpdateOverlay(context, _controls, retainFrame: false, out _, out _);
            return keep;
        }
        finally
        {
            _busy = false;
            if (!keep && _controls is not null) Dismiss(context, false);
            if (_disposed) FinalizeDisposed();
        }
    }

    public ControlFrame? Capture(Func<bool> isCurrentSession)
    {
        ArgumentNullException.ThrowIfNull(isCurrentSession);
        if (_operation is not { } context) return null;
        ControlFrame? frame = null;
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ControlCoordinator? capturedControls = null;
                long contentRevision = 0;
                bool captured = RunGuarded(context, () =>
                {
                    if (!isCurrentSession()) return false;
                    capturedControls = _controls;
                    if (capturedControls is null || !ObserveBeforeCapture(context, capturedControls, out frame, out contentRevision)) return false;
                    return true;
                }, false);
                if (!captured) return null;
                if (isCurrentSession() && ReferenceEquals(_controls, capturedControls) && capturedControls!.ContentRevision == contentRevision)
                {
                    ControlFrame? result = frame;
                    frame = null;
                    return result;
                }
                frame?.Dispose(); frame = null;
                if (attempt != 0 || capturedControls is null || !ReferenceEquals(_controls, capturedControls) || !IsCurrent(context, false)) return null;
            }
            return null;
        }
        finally { frame?.Dispose(); }
    }

    public PopupRouteResult RouteKey(PopupOperationContext context, PopupKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, PopupCoordinatorKeyRoute? ordinaryRoute = null)
    {
        return RunGuarded(context, () =>
        {
            if (_disposed || _controls is null) return new(PopupRoute.ContinueContent);
            if (!ObserveBeforeInput(context)) return new(PopupRoute.Consumed);
            OverlayHostFacts facts = context.ReadHostFacts();
            if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent || facts.NativeInputBlocked)
                return new(PopupRoute.Consumed);
            _controls?.SetShowFocusCues(show: true);
            if (_disposed || _controls is null) return new(PopupRoute.Consumed);
            if (key == PopupKey.Escape && !repeat)
            {
                if (!shift && !control && !alt && !super && _calendar is { } calendar && calendar.TryGoBack())
                    return new(PopupRoute.Consumed);
                return new(PopupRoute.Cancel);
            }
            if (key == PopupKey.Tab && !repeat) return new(PopupRoute.CancelContinueTab);
            if (repeat || shift || control || alt || super) return new(PopupRoute.Consumed);
            if (key == PopupKey.Space)
            {
                _controls?.SpacePressed(false);
                return new(PopupRoute.Consumed);
            }
            if (key is PopupKey.Left or PopupKey.Right or PopupKey.Up or PopupKey.Down or PopupKey.Home or PopupKey.End)
            {
                EditorKey editorKey = key switch
                {
                    PopupKey.Left => EditorKey.Left, PopupKey.Right => EditorKey.Right,
                    PopupKey.Up => EditorKey.Up, PopupKey.Down => EditorKey.Down,
                    PopupKey.Home => EditorKey.Home, _ => EditorKey.End
                };
                if (_controls is { } controls && controls.FocusedControl is Button focused && _calendar is { } calendar)
                    calendar.HandleFocusedKey(controls, focused, editorKey, repeat: false, shift: false, control: false,
                        alt: false, super: false, shortcut: false);
                return new(PopupRoute.Consumed);
            }
            if (key == PopupKey.Enter)
            {
                if (_controls is { } controls && controls.FocusedControl is Button focused && _calendar is { } calendar)
                    calendar.HandleFocusedKey(controls, focused, EditorKey.Enter, repeat: false, shift: false, control: false,
                        alt: false, super: false, shortcut: false);
                return TakePendingCommit();
            }
            return new(PopupRoute.Consumed);
        }, new(PopupRoute.Consumed));
    }

    public PopupRouteResult RouteKeyRelease(PopupOperationContext context, PopupKey key)
    {
        if (key != PopupKey.Space) return new(PopupRoute.ContinueContent);
        return RunGuarded(context, () =>
        {
            if (_disposed || _controls is null || !ObserveBeforeInput(context)) return new(PopupRoute.Consumed);
            _controls?.SpaceReleased();
            return TakePendingCommit();
        }, new(PopupRoute.Consumed));
    }

    public PopupRouteResult RoutePointer(PopupOperationContext context, PopupPointerEvent input,
        MenuPointerButton button, double x, double y, bool canContinueNativeInput = false,
        bool shift = false, bool control = false, bool alt = false, bool super = false,
        PointerClickInfo? clickInfo = null)
    {
        if (!_busy && input == PopupPointerEvent.Release && ConsumeMatchingRelease(button)) return new(PopupRoute.Consumed);
        return RunGuarded(context, () =>
        {
            if (_disposed || _controls is null) return new(PopupRoute.ContinueContent);
            if (!ObserveBeforeInput(context)) return new(PopupRoute.Consumed);
            ControlCoordinator? controls = _controls;
            if (controls is null) return new(PopupRoute.Consumed);
            if (input == PopupPointerEvent.Move) { controls.PointerMoved(x, y); return new(PopupRoute.Consumed); }
            if (input == PopupPointerEvent.Leave) { controls.PointerLeft(); return new(PopupRoute.Consumed); }
            if (input == PopupPointerEvent.Press)
            {
                if (!Bounds.Contains(x, y))
                {
                    bool inside = context.ContentBounds.Contains(x, y);
                    if (inside) _consumedReleases.Add(button);
                    return new(inside ? PopupRoute.Cancel : PopupRoute.CancelContinueNative);
                }
                if (button.Kind == MenuPointerButtonKind.Left) controls.PointerPressed(x, y);
                return new(PopupRoute.Consumed);
            }
            if (input == PopupPointerEvent.Release && button.Kind == MenuPointerButtonKind.Left)
            {
                controls.PointerReleased(x, y);
                return TakePendingCommit();
            }
            return new(PopupRoute.Consumed);
        }, new(PopupRoute.Consumed));
    }

    public PopupRouteResult RouteWheel(PopupOperationContext context, double x, double y, double dx, double dy,
        bool shift, bool control = false, bool alt = false, bool super = false,
        PopupWheelDelta? nativeDelta = null)
    {
        return RunGuarded<PopupRouteResult>(context, () =>
        {
            if (_disposed || _controls is null) return new(PopupRoute.ContinueContent);
            if (!ObserveBeforeInput(context)) return new(PopupRoute.Consumed);
            return new(PopupRoute.Consumed);
        }, new(PopupRoute.Consumed));
    }

    internal void RequestCancelled()
    {
        _cancelRequested = true;
        if (_busy) return;
        if (_operation is { } operation) Dismiss(operation, false);
    }

    public bool Dismiss(PopupOperationContext context, bool restoreFocus)
    {
        if (_busy) { _cancelRequested = true; return false; }
        if (_controls is null && _request is null) return false;
        _busy = true;
        try
        {
            context.BeforeSelectionCommit();
            context.EndNativeOwnership();
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            RestoreMainFocus(context, restoreFocus);
            if (IsHostAlive(context)) context.RequestRepaint();
        }
        finally { RetireOverlay(); ClearActiveState(); if (_disposed) FinalizeDisposed(); }
        return true;
    }

    public PopupRouteResult RouteText(PopupOperationContext? context, string text, bool repeat,
        bool control, bool alt, bool super, PopupCoordinatorTextRoute? ordinaryRoute = null) =>
        new(_controls is null ? PopupRoute.ContinueContent : PopupRoute.Consumed);

    private void Commit(PopupOperationContext context, DateOnly date, long version)
    {
        DatePicker? owner = _owner;
        PopupOpenRequest? request = _request;
        if (_busy || owner is null || request is null || version != _sessionVersion) return;
        _busy = true;
        bool selectionAttempted = false;
        try
        {
            context.BeforeSelectionCommit();
            context.EndNativeOwnership();
            if (_cancelRequested || request.IsCancelled || owner.IsDisposed || !owner.PartsAlive || owner.AttachmentVersion != request.AttachmentVersion) return;
            context.UpdateMainLayout();
            if (!IsCurrent(context, false)) return;
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            if (!RestoreMainFocus(context, true)) return;
            long attachment = request.AttachmentVersion, revision = request.OwnerRevision;
            if (!IsHostCurrent(context) || !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) ||
                owner.IsDisposed || !owner.PartsAlive || owner.AttachmentVersion != attachment ||
                context.MainCoordinator.PopupOwnerRevision(owner) != revision || !request.IsAnchorCurrent()) return;
            var focus = context.MainCoordinator.CaptureKeyboardFocus();
            if (!request.IsAnchorCurrent()) return;
            OverlayHostFacts facts = context.ReadHostFacts();
            if (_restoredFocusRevision != context.MainCoordinator.KeyboardFocusRevision || focus.FocusRevision != _restoredFocusRevision ||
                !ReferenceEquals(focus.Control, request.FocusTarget) || focus.AttachmentVersion != request.FocusAttachmentVersion ||
                !facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
                facts.GeometryRevision != _geometryRevision || !ReferenceEquals(_request, request) || owner.IsDisposed || !owner.PartsAlive ||
                owner.AttachmentVersion != attachment || context.MainCoordinator.PopupOwnerRevision(owner) != revision || _cancelRequested || request.IsCancelled) return;
            request.Cancelled = null;
            if (!request.IsAnchorCurrent() || !IsHostCurrent(context) || !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) ||
                owner.IsDisposed || !owner.PartsAlive || owner.AttachmentVersion != attachment ||
                context.MainCoordinator.PopupOwnerRevision(owner) != revision || _cancelRequested || request.IsCancelled) return;
            request.Dispose();
            selectionAttempted = true;
            owner.Commit(date, revision);
        }
        finally
        {
            if (selectionAttempted)
            {
                try { RetireOverlay(); } finally { ClearActiveState(); if (_disposed) FinalizeDisposed(); }
            }
            else
                try { _controls?.CancelInputAndClearHover(); }
                finally { try { RetireOverlay(); } finally { try { RestoreMainFocus(context, false); } finally { ClearActiveState(); if (_disposed) FinalizeDisposed(); } } }
        }
    }

    public bool CommitPending(PopupOperationContext context)
    {
        if (_pendingCommit is not { } pending) return false;
        _pendingCommit = null;
        Commit(context, pending.Date, pending.Version);
        return true;
    }

    public bool ConsumeMatchingRelease(MenuPointerButton button) => _consumedReleases.Remove(button);
    public bool HasConsumedRelease(MenuPointerButton button) => _consumedReleases.Contains(button);
    public void CancelConsumedReleases() => _consumedReleases.Clear();

    private bool TryBuildOverlay(PopupOperationContext context, LogicalBounds anchor)
    {
        StyleSheet[]? ownerThemes = SnapshotOwnerThemeStyleSheets();
        StyleSheet[]? ownerAuthors = SnapshotOwnerStyleSheets();
        if (ownerThemes is null || ownerAuthors is null || !OpeningIsCurrent(context) ||
            context.ContentBounds.Width <= 0 || !Finite(context.ContentBounds) ||
            !PopupMetrics.TryCapture(context.ContentBounds, ownerThemes, ownerAuthors, out PopupMetrics popup)) return false;
        double width = Math.Min(popup.Width, context.ContentBounds.Width);
        if (!double.IsFinite(width) || width <= 0) return false;
        double height = popup.Height;
        if (context.ContentBounds.Height < height) return false;
        double x = Math.Clamp(anchor.X, context.ContentBounds.X, context.ContentBounds.Right - width);
        double below = context.ContentBounds.Bottom - anchor.Bottom;
        double above = anchor.Y - context.ContentBounds.Y;
        double y = below >= height ? anchor.Bottom : above >= height ? anchor.Y - height :
            Math.Clamp(anchor.Bottom, context.ContentBounds.Y, context.ContentBounds.Bottom - height);
        Bounds = new LogicalBounds(x, y, width, height);
        if (!Finite(Bounds) || Bounds.Width <= 0 || Bounds.Height < height) return false;

        UiRoot root = _root = new UiRoot();
        root.AddClass("gubb-popup");
        root.AddClass("gubb-date-picker-popup");
        if (ownerThemes.Length > 0) root.AddClass("gubb-popup-themed");
        root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. ownerThemes]);
        root.SetStyleSheets(ownerAuthors);
        Calendar calendar = _calendar = new(_owner!.OpeningDate);
        calendar.SetRange(_owner.MinimumDate, _owner.MaximumDate);
        calendar.SelectedDate = _owner.OpeningDate;
        calendar.SelectedDate = _owner.SelectedDate;
        calendar.DayActivated = date => _pendingActivation = date;
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        root.AddChild(calendar);
        ControlCoordinator controls = _controls = new(root, _changed, prepareText: _prepareText, measureText: _measureText,
            styleViewport: context.ContentBounds);
        controls.Update(Bounds);
        if (!OpeningIsCurrent(context)) return false;
        using (ControlFrame frame = controls.Capture()) { }
        return OpeningIsCurrent(context);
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

    private bool FocusCandidate()
    {
        Calendar? calendar = _calendar;
        ControlCoordinator? controls = _controls;
        if (calendar is null || controls is null || !calendar.TryGetCandidateDay(out Button? day) || day is null) return false;
        return controls.RevealAndSetKeyboardTarget(day);
    }

    private bool UpdateOverlay(PopupOperationContext context, ControlCoordinator? controls, bool retainFrame,
        out ControlFrame? frame, out long contentRevision)
    {
        frame = null;
        contentRevision = 0;
        if (controls is null) return false;
        controls.Update(Bounds);
        if (!ReferenceEquals(_controls, controls) || !IsHostCurrent(context)) return false;
        if (retainFrame) contentRevision = controls.ContentRevision;
        ControlFrame? captured = controls.Capture();
        try
        {
            if (!retainFrame)
            {
                ControlFrame toDispose = captured;
                captured = null;
                toDispose.Dispose();
            }
            if (!ReferenceEquals(_controls, controls) || !IsHostCurrent(context) ||
                !(context.ContentBounds.Contains(Bounds.X, Bounds.Y) && Bounds.Right <= context.ContentBounds.Right &&
                    Bounds.Bottom <= context.ContentBounds.Bottom)) return false;
            if (retainFrame)
            {
                frame = captured;
                captured = null;
            }
            return true;
        }
        finally { captured?.Dispose(); }
    }

    private bool ObserveBeforeInput(PopupOperationContext context)
    {
        context.UpdateMainLayout();
        if (!IsCurrent(context, false) || !UpdateOverlay(context, _controls, retainFrame: false, out _, out _) || !IsCurrent(context, false))
        {
            _cancelRequested = true;
            return false;
        }
        return !_cancelRequested;
    }

    private bool ObserveBeforeCapture(PopupOperationContext context, ControlCoordinator controls,
        out ControlFrame? frame, out long contentRevision)
    {
        frame = null;
        contentRevision = 0;
        context.UpdateMainLayout();
        if (!IsCurrent(context, false) || !ReferenceEquals(_controls, controls) ||
            !UpdateOverlay(context, controls, retainFrame: true, out frame, out contentRevision) ||
            !IsCurrent(context, false) || !ReferenceEquals(_controls, controls))
        {
            frame?.Dispose(); frame = null;
            _cancelRequested = true;
            return false;
        }
        return !_cancelRequested;
    }

    private PopupRouteResult TakePendingCommit()
    {
        if (_pendingActivation is not { } date) return new(PopupRoute.Consumed);
        _pendingActivation = null;
        _pendingCommit = (date, _sessionVersion);
        return new(PopupRoute.Commit);
    }

    private T RunGuarded<T>(PopupOperationContext context, Func<T> operation, T fallback)
    {
        if (_busy) return fallback;
        _busy = true;
        _operation = context;
        T result = fallback;
        try
        {
            result = operation();
            bool current = _controls is null || IsCurrent(context, false);
            if (_cancelRequested || !current)
            {
                if (result is IDisposable disposable) disposable.Dispose();
                result = fallback;
                _cancelRequested = true;
            }
            return result;
        }
        finally
        {
            _busy = false;
            if (_cancelRequested) Dismiss(context, false);
            if (_disposed) FinalizeDisposed();
        }
    }

    private void FinalizeDisposed()
    {
        CancelConsumedReleases();
        PopupOpenRequest? request = _request;
        _request = null;
        _operation = null;
        _owner = null;
        _busy = false;
        try { RetireOverlay(); }
        finally { request?.Dispose(); }
    }

    private bool IsCurrent(PopupOperationContext context, bool checkFocus)
    {
        DatePicker? owner = _owner;
        PopupOpenRequest? request = _request;
        if (_disposed || _cancelRequested || owner is null || request is null || owner.IsDisposed || !owner.PartsAlive || !owner.IsEnabled ||
            !ReferenceEquals(context.MainCoordinator, request.Coordinator) || request.IsCancelled || !request.IsAnchorCurrent() ||
            context.MainCoordinator.PopupOwnerRevision(owner) != request.OwnerRevision || owner.AttachmentVersion != request.AttachmentVersion) return false;
        OverlayHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || facts.GeometryRevision != _geometryRevision) return false;
        if (checkFocus && request.Invocation == PopupInvocation.Keyboard && !facts.KeyboardFocused) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        if (focus.FocusRevision != request.FocusRevision || !ReferenceEquals(focus.Control, request.FocusTarget) ||
            focus.AttachmentVersion != request.FocusAttachmentVersion) return false;
        return !_cancelRequested && ReferenceEquals(_request, request) && request.IsAnchorCurrent();
    }

    private bool OpeningIsCurrent(PopupOperationContext context) => _busy && _opening && !_cancelRequested && IsCurrent(context, false);
    private bool IsHostAlive(PopupOperationContext context) { OverlayHostFacts f = context.ReadHostFacts(); return f.HostAlive && f.AcceptingInput && f.MainCoordinatorCurrent; }
    private bool IsHostCurrent(PopupOperationContext context) => !_disposed && !_cancelRequested && IsHostAlive(context) && context.ReadHostFacts().GeometryRevision == _geometryRevision;

    private bool RestoreMainFocus(PopupOperationContext context, bool restore)
    {
        DatePicker? owner = _owner;
        PopupOpenRequest? request = _request;
        if (!_suspendedMainFocus) return IsHostCurrent(context);
        _suspendedMainFocus = false;
        try
        {
            OverlayHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
                request is null || !ReferenceEquals(request.Coordinator, context.MainCoordinator) ||
                _operation is not { } operation || !ReferenceEquals(operation.MainCoordinator, context.MainCoordinator)) return false;
            var focus = context.MainCoordinator.CaptureKeyboardFocus();
            bool ownsSavedFocus = _mainFocusSuspensionSucceeded && owner is not null && !owner.IsDisposed &&
                owner.AttachmentVersion == request.AttachmentVersion && focus.FocusRevision == _suspendedFocusRevision &&
                ReferenceEquals(focus.Control, request.FocusTarget) && focus.AttachmentVersion == request.FocusAttachmentVersion;
            if (!ReferenceEquals(_request, request) || !context.MainCoordinator.TryRestorePopupKeyboardFocus(request, out long restoredFocusRevision))
                return false;
            facts = context.ReadHostFacts();
            _restoredFocusRevision = restoredFocusRevision;
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
                !ReferenceEquals(_request, request)) return false;
            if (!restore) return false;
            if (!ownsSavedFocus || owner is null || !request.IsAnchorCurrent()) return false;
            focus = context.MainCoordinator.CaptureKeyboardFocus();
            facts = context.ReadHostFacts();
            return _restoredFocusRevision == unchecked(_suspendedFocusRevision + 1) && focus.FocusRevision == _restoredFocusRevision &&
                ReferenceEquals(focus.Control, request.FocusTarget) && focus.AttachmentVersion == request.FocusAttachmentVersion &&
                facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.KeyboardFocused &&
                facts.GeometryRevision == _geometryRevision && owner.AttachmentVersion == request.AttachmentVersion && !owner.IsDisposed;
        }
        finally
        {
            if (request is not null) request.Coordinator.RetirePopupKeyboardFocusSuspension(request);
        }
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls; UiRoot? root = _root;
        if (_calendar is { } calendar) calendar.DayActivated = null;
        _controls = null; _root = null; _calendar = null; _pendingActivation = null; _pendingCommit = null;
        try { controls?.Dispose(); } finally { root?.Dispose(); }
    }

    private void ClearActiveState()
    {
        PopupOpenRequest? request = _request;
        if (_suspendedMainFocus && request is not null)
            request.Coordinator.RetirePopupKeyboardFocusSuspension(request);
        if (request is not null) request.Cancelled = null;
        _request = null; _operation = null; _geometryRevision = 0;
        _suspendedMainFocus = _mainFocusSuspensionSucceeded = false;
        _suspendedFocusRevision = _restoredFocusRevision = 0;
        _busy = _opening = _cancelRequested = false;
        request?.Dispose();
    }

    private static bool Finite(LogicalBounds b) => double.IsFinite(b.X) && double.IsFinite(b.Y) && double.IsFinite(b.Width) && double.IsFinite(b.Height);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _cancelRequested = true;
        if (_busy) return;
        _busy = true;
        try
        {
            if (_operation is { } context) context.BeforeSelectionCommit();
            RetireOverlay();
            ClearActiveState();
        }
        finally { FinalizeDisposed(); }
    }
}
