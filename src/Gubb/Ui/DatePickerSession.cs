using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

internal enum DatePickerRoute { ContinueContent, Consumed, Cancel, CancelContinueTab, CancelContinueNative, Commit }
internal readonly record struct DatePickerRouteResult(DatePickerRoute Route, DateOnly Date = default, long SessionVersion = 0);

/// <summary>Owns the private, in-content calendar overlay for one DatePicker request.</summary>
internal sealed class DatePickerSession : IDisposable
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
    private DropDownOpenRequest? _request;
    private DropDownOpenRequest? _retiredRequest;
    private UiRoot? _root;
    private Calendar? _calendar;
    private ControlCoordinator? _controls;
    private DropDownOperationContext? _operation;
    private readonly PlainTextPreparer? _prepareText;
    private readonly TextContentMeasurer? _measureText;
    private readonly Action _changed;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private DateOnly? _pendingActivation;
    private bool _busy, _opening, _cancelRequested, _disposed;
    private bool _suspendedMainFocus, _mainFocusSuspensionSucceeded;
    private long _suspendedFocusRevision, _restoredFocusRevision, _geometryRevision, _sessionVersion;
    private long _testingPopupGenerationValue;

    internal bool IsModal => _busy || _controls is not null;
    internal bool IsOpen => !_busy && _controls is not null;
    internal bool HasConsumedReleases => _consumedReleases.Count != 0;
    internal DropDownOpenRequest? Request => _request ?? _retiredRequest;
    internal LogicalBounds Bounds { get; private set; }
    internal ControlCoordinator? Controls => _controls;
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
        DropDownOpenRequest? request = _request;
        Calendar? calendar = TestingCalendar;
        if (owner is null || request is null || calendar is null || _controls is not { } controls ||
            !calendar.TryGetVisibleDay(date, out Button? day) || day is not { IsEnabled: true, IsDisposed: false } ||
            !day.IsAttached || !calendar.IsPartAvailable(day)) return false;
        if (_operation is not { } currentOperation || !IsCurrent(currentOperation, checkFocus: false) ||
            owner.IsDisposed || owner.TestingIdentity != ownerIdentity || owner.AttachmentVersion != ownerAttachment ||
            request.AttachmentVersion != ownerAttachment || _testingPopupGenerationValue != popupGeneration ||
            !calendar.IsOwnerEligible || calendar.MappingRevision != mappingRevision ||
            calendar.DisplayMonth != new DateOnly(displayMonth.Year, displayMonth.Month, 1) ||
            !controls.TryGetDisplayPlacement(day, out bounds, out LogicalBounds clip, completedLayoutOnly: true)) return false;
        visible = bounds.Intersect(clip).Intersect(Bounds);
        if (visible.Width <= 0 || visible.Height <= 0) return false;
        if (x is null && y is null) return true;
        if (x is not { } hitX || y is not { } hitY || !visible.Contains(hitX, hitY) ||
            !controls.TryGetActualHitPlacement(hitX, hitY, out Control? actual, out _, out _, out _, completedLayoutOnly: true)) return false;
        hit = ReferenceEquals(actual, day);
        return hit;
    }

    internal DatePickerSession(DropDownOpenRequest request, PlainTextPreparer? prepareText,
        TextContentMeasurer? measureText, Action changed)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _owner = request.Owner as DatePicker ?? throw new ArgumentException("The request must belong to a DatePicker.", nameof(request));
        _prepareText = prepareText;
        _measureText = measureText;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    internal DropDownOpenResult TryOpen(DropDownOperationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        DropDownOpenRequest? request = _request;
        DatePicker? owner = _owner;
        if (_disposed || request is null || owner is null || owner.IsDisposed || !owner.PartsAlive) return DropDownOpenResult.Unavailable;
        if (_busy || _controls is not null || HasConsumedReleases) return DropDownOpenResult.Busy;
        _busy = _opening = true;
        _sessionVersion++;
        _testingPopupGenerationValue = 0;
        _cancelRequested = false;
        _operation = context;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        try
        {
            if (!IsCurrent(context, true)) return DropDownOpenResult.Unavailable;
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || facts.NativeGestureActive || facts.NativeInputBlocked)
                return DropDownOpenResult.Unavailable;
            context.UpdateMainLayout();
            if (!IsCurrent(context, true)) return DropDownOpenResult.InvalidOwner;
            if (!context.MainCoordinator.TryGetDropDownOwnerPlacement(owner, out LogicalBounds anchor, out LogicalBounds clip) ||
                !IsCurrent(context, true) || anchor != request.AnchorBounds || clip != request.AnchorClip) return DropDownOpenResult.InvalidOwner;
            if (!TryBuildOverlay(context, anchor)) return DropDownOpenResult.InsufficientRoom;

            _suspendedMainFocus = true;
            bool suspended = request.TrySuspendMainKeyboardFocus();
            _suspendedFocusRevision = request.FocusRevision;
            _mainFocusSuspensionSucceeded = suspended;
            if (!suspended || !IsCurrent(context, false)) return DropDownOpenResult.Unavailable;
            if (!FocusCandidate() || !IsCurrent(context, false)) return DropDownOpenResult.Unavailable;
            ControlCoordinator? controls = _controls;
            if (controls is null) return DropDownOpenResult.Unavailable;
            controls.SetKeyboardFocus(true);
            if (!ReferenceEquals(_controls, controls) || !IsCurrent(context, false)) return DropDownOpenResult.Unavailable;
            context.RequestRepaint();
            if (!IsCurrent(context, false)) return DropDownOpenResult.Unavailable;
            opened = true;
            _opening = _busy = false;
            return DropDownOpenResult.Opened;
        }
        finally
        {
            if (!opened)
            {
                if (_request is { } failedRequest) failedRequest.Cancelled = null;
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

    internal bool Observe(DropDownOperationContext context)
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

    internal ControlFrame? Capture()
    {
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
                    capturedControls = _controls;
                    if (capturedControls is null || !ObserveBeforeCapture(context, capturedControls, out frame, out contentRevision)) return false;
                    return true;
                }, false);
                if (!captured) return null;
                if (ReferenceEquals(_controls, capturedControls) && capturedControls!.ContentRevision == contentRevision)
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

    internal DatePickerRouteResult RouteKey(DropDownOperationContext context, DropDownKey key, bool repeat,
        bool shift, bool control, bool alt, bool super)
    {
        return RunGuarded(context, () =>
        {
            if (_disposed || _controls is null) return new(DatePickerRoute.ContinueContent);
            if (!ObserveBeforeInput(context)) return new(DatePickerRoute.Consumed);
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent || facts.NativeInputBlocked)
                return new(DatePickerRoute.Consumed);
            if (key == DropDownKey.Escape && !repeat) return new(DatePickerRoute.Cancel);
            if (key == DropDownKey.Tab && !repeat) return new(DatePickerRoute.CancelContinueTab);
            if (repeat || shift || control || alt || super) return new(DatePickerRoute.Consumed);
            if (key == DropDownKey.Space)
            {
                _controls?.SpacePressed(false);
                return new(DatePickerRoute.Consumed);
            }
            if (key is DropDownKey.Left or DropDownKey.Right or DropDownKey.Up or DropDownKey.Down or DropDownKey.Home or DropDownKey.End)
            {
                EditorKey editorKey = key switch
                {
                    DropDownKey.Left => EditorKey.Left, DropDownKey.Right => EditorKey.Right,
                    DropDownKey.Up => EditorKey.Up, DropDownKey.Down => EditorKey.Down,
                    DropDownKey.Home => EditorKey.Home, _ => EditorKey.End
                };
                if (_controls is { } controls && controls.FocusedControl is { } focused && _calendar is { } calendar)
                    calendar.HandleFocusedKey(controls, focused, editorKey, repeat: false, shift: false, control: false,
                        alt: false, super: false, shortcut: false);
                return new(DatePickerRoute.Consumed);
            }
            if (key == DropDownKey.Enter)
            {
                if (_controls is { } controls && controls.FocusedControl is { } focused && _calendar is { } calendar)
                    calendar.HandleFocusedKey(controls, focused, EditorKey.Enter, repeat: false, shift: false, control: false,
                        alt: false, super: false, shortcut: false);
                return TakePendingCommit();
            }
            return new(DatePickerRoute.Consumed);
        }, new(DatePickerRoute.Consumed));
    }

    internal DatePickerRouteResult RouteSpaceRelease(DropDownOperationContext context)
    {
        return RunGuarded(context, () =>
        {
            if (_disposed || _controls is null || !ObserveBeforeInput(context)) return new(DatePickerRoute.Consumed);
            _controls?.SpaceReleased();
            return TakePendingCommit();
        }, new(DatePickerRoute.Consumed));
    }

    internal DatePickerRouteResult RoutePointer(DropDownOperationContext context, DropDownPointerEvent input,
        MenuPointerButton button, double x, double y)
    {
        if (!_busy && input == DropDownPointerEvent.Release && ConsumeMatchingRelease(button)) return new(DatePickerRoute.Consumed);
        return RunGuarded(context, () =>
        {
            if (_disposed || _controls is null) return new(DatePickerRoute.ContinueContent);
            if (!ObserveBeforeInput(context)) return new(DatePickerRoute.Consumed);
            ControlCoordinator? controls = _controls;
            if (controls is null) return new(DatePickerRoute.Consumed);
            if (input == DropDownPointerEvent.Move) { controls.PointerMoved(x, y); return new(DatePickerRoute.Consumed); }
            if (input == DropDownPointerEvent.Leave) { controls.PointerLeft(); return new(DatePickerRoute.Consumed); }
            if (input == DropDownPointerEvent.Press)
            {
                if (!Bounds.Contains(x, y))
                {
                    bool inside = context.ContentBounds.Contains(x, y);
                    if (inside) _consumedReleases.Add(button);
                    return new(inside ? DatePickerRoute.Cancel : DatePickerRoute.CancelContinueNative);
                }
                if (button.Kind == MenuPointerButtonKind.Left) controls.PointerPressed(x, y);
                return new(DatePickerRoute.Consumed);
            }
            if (input == DropDownPointerEvent.Release && button.Kind == MenuPointerButtonKind.Left)
            {
                controls.PointerReleased(x, y);
                return TakePendingCommit();
            }
            return new(DatePickerRoute.Consumed);
        }, new(DatePickerRoute.Consumed));
    }

    internal DatePickerRouteResult RouteWheel(DropDownOperationContext context, double x, double y, double dx, double dy, bool shift)
    {
        return RunGuarded<DatePickerRouteResult>(context, () =>
        {
            if (_disposed || _controls is null) return new(DatePickerRoute.ContinueContent);
            if (!ObserveBeforeInput(context)) return new(DatePickerRoute.Consumed);
            return new(DatePickerRoute.Consumed);
        }, new(DatePickerRoute.Consumed));
    }

    internal void RequestCancelled()
    {
        _cancelRequested = true;
        if (_busy) return;
        if (_operation is { } operation) Dismiss(operation, false);
    }

    internal void Dismiss(DropDownOperationContext context, bool restoreFocus)
    {
        if (_busy) { _cancelRequested = true; return; }
        if (_controls is null && _request is null) return;
        if (_request is { } request) request.Cancelled = null;
        _busy = true;
        try
        {
            context.BeforeSelectionCommit();
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            RestoreMainFocus(context, restoreFocus);
            if (IsHostAlive(context)) context.RequestRepaint();
        }
        finally { RetireOverlay(); ClearActiveState(); if (_disposed) FinalizeDisposed(); }
    }

    internal void Commit(DropDownOperationContext context, DateOnly date, long version)
    {
        DatePicker? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (_busy || owner is null || request is null || version != _sessionVersion) return;
        request.Cancelled = null;
        _busy = true;
        bool selectionAttempted = false;
        try
        {
            context.BeforeSelectionCommit();
            if (_cancelRequested || request.IsCancelled || owner.IsDisposed || !owner.PartsAlive || owner.AttachmentVersion != request.AttachmentVersion) return;
            context.UpdateMainLayout();
            if (!IsCurrent(context, false)) return;
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            if (!RestoreMainFocus(context, true)) return;
            long attachment = request.AttachmentVersion, revision = request.SelectionRevision;
            if (!IsHostCurrent(context) || !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) ||
                owner.IsDisposed || !owner.PartsAlive || owner.AttachmentVersion != attachment ||
                context.MainCoordinator.DropDownOwnerRevision(owner) != revision || !request.IsAnchorCurrent()) return;
            var focus = context.MainCoordinator.CaptureKeyboardFocus();
            if (!request.IsAnchorCurrent()) return;
            DropDownHostFacts facts = context.ReadHostFacts();
            if (_restoredFocusRevision != context.MainCoordinator.KeyboardFocusRevision || focus.FocusRevision != _restoredFocusRevision ||
                !ReferenceEquals(focus.Control, request.FocusTarget) || focus.AttachmentVersion != request.FocusAttachmentVersion ||
                !facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
                facts.GeometryRevision != _geometryRevision || !ReferenceEquals(_request, request) || owner.IsDisposed || !owner.PartsAlive ||
                owner.AttachmentVersion != attachment || context.MainCoordinator.DropDownOwnerRevision(owner) != revision || _cancelRequested || request.IsCancelled) return;
            request.Cancelled = null;
            if (!request.IsAnchorCurrent() || !IsHostCurrent(context) || !ReferenceEquals(_owner, owner) || !ReferenceEquals(_request, request) ||
                owner.IsDisposed || !owner.PartsAlive || owner.AttachmentVersion != attachment ||
                context.MainCoordinator.DropDownOwnerRevision(owner) != revision || _cancelRequested || request.IsCancelled) return;
            request.Dispose();
            selectionAttempted = true;
            owner.TryCommit(date, revision);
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

    internal bool ConsumeMatchingRelease(MenuPointerButton button) => _consumedReleases.Remove(button);
    internal bool HasTrackedPointerPress => _controls?.HasMouseInteraction == true;
    internal void CancelConsumedReleases() => _consumedReleases.Clear();
    internal DropDownOpenRequest? TakeRetiredRequest() { DropDownOpenRequest? request = _retiredRequest; _retiredRequest = null; return request; }

    private bool TryBuildOverlay(DropDownOperationContext context, LogicalBounds anchor)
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

    private bool UpdateOverlay(DropDownOperationContext context, ControlCoordinator? controls, bool retainFrame,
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

    private bool ObserveBeforeInput(DropDownOperationContext context)
    {
        context.UpdateMainLayout();
        if (!IsCurrent(context, false) || !UpdateOverlay(context, _controls, retainFrame: false, out _, out _) || !IsCurrent(context, false))
        {
            _cancelRequested = true;
            return false;
        }
        return !_cancelRequested;
    }

    private bool ObserveBeforeCapture(DropDownOperationContext context, ControlCoordinator controls,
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

    private DatePickerRouteResult TakePendingCommit()
    {
        if (_pendingActivation is not { } date) return new(DatePickerRoute.Consumed);
        _pendingActivation = null;
        return new(DatePickerRoute.Commit, date, _sessionVersion);
    }

    private T RunGuarded<T>(DropDownOperationContext context, Func<T> operation, T fallback)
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
        RetireOverlay();
        DropDownOpenRequest? request = _request ?? _retiredRequest;
        _request = _retiredRequest = null;
        _operation = null;
        request?.Dispose();
        _owner = null;
        _busy = false;
    }

    private bool IsCurrent(DropDownOperationContext context, bool checkFocus)
    {
        DatePicker? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (_disposed || _cancelRequested || owner is null || request is null || owner.IsDisposed || !owner.PartsAlive || !owner.IsEnabled ||
            !ReferenceEquals(context.MainCoordinator, request.Coordinator) || request.IsCancelled || !request.IsAnchorCurrent() ||
            context.MainCoordinator.DropDownOwnerRevision(owner) != request.SelectionRevision || owner.AttachmentVersion != request.AttachmentVersion) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || facts.GeometryRevision != _geometryRevision) return false;
        if (checkFocus && request.Invocation == DropDownInvocation.Keyboard && !facts.KeyboardFocused) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        if (focus.FocusRevision != request.FocusRevision || !ReferenceEquals(focus.Control, request.FocusTarget) ||
            focus.AttachmentVersion != request.FocusAttachmentVersion) return false;
        return !_cancelRequested && ReferenceEquals(_request, request) && request.IsAnchorCurrent();
    }

    private bool OpeningIsCurrent(DropDownOperationContext context) => _busy && _opening && !_cancelRequested && IsCurrent(context, false);
    private bool IsHostAlive(DropDownOperationContext context) { DropDownHostFacts f = context.ReadHostFacts(); return f.HostAlive && f.AcceptingInput && f.MainCoordinatorCurrent; }
    private bool IsHostCurrent(DropDownOperationContext context) => !_disposed && !_cancelRequested && IsHostAlive(context) && context.ReadHostFacts().GeometryRevision == _geometryRevision;

    private bool RestoreMainFocus(DropDownOperationContext context, bool restore)
    {
        DatePicker? owner = _owner;
        DropDownOpenRequest? request = _request;
        if (!_suspendedMainFocus) return IsHostCurrent(context);
        _suspendedMainFocus = false;
        try
        {
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
                request is null || !ReferenceEquals(request.Coordinator, context.MainCoordinator) ||
                _operation is not { } operation || !ReferenceEquals(operation.MainCoordinator, context.MainCoordinator)) return false;
            var focus = context.MainCoordinator.CaptureKeyboardFocus();
            bool ownsSavedFocus = _mainFocusSuspensionSucceeded && owner is not null && !owner.IsDisposed &&
                owner.AttachmentVersion == request.AttachmentVersion && focus.FocusRevision == _suspendedFocusRevision &&
                ReferenceEquals(focus.Control, request.FocusTarget) && focus.AttachmentVersion == request.FocusAttachmentVersion;
            if (!ReferenceEquals(_request, request) || !context.MainCoordinator.TryRestoreDropDownKeyboardFocus(request, out long restoredFocusRevision))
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
            if (request is not null) request.Coordinator.RetireDropDownKeyboardFocusSuspension(request);
        }
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls; UiRoot? root = _root;
        if (_calendar is { } calendar) calendar.DayActivated = null;
        _controls = null; _root = null; _calendar = null; _pendingActivation = null;
        try { controls?.Dispose(); } finally { root?.Dispose(); }
    }

    private void ClearActiveState()
    {
        DropDownOpenRequest? request = _request;
        if (_suspendedMainFocus && request is not null)
            request.Coordinator.RetireDropDownKeyboardFocusSuspension(request);
        if (request is not null) request.Cancelled = null;
        _request = null; _retiredRequest = request; _operation = null; _geometryRevision = 0;
        _suspendedMainFocus = _mainFocusSuspensionSucceeded = false;
        _suspendedFocusRevision = _restoredFocusRevision = 0;
        _busy = _opening = _cancelRequested = false;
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
