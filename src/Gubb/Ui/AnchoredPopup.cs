using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

/// <summary>Controls dismissal and selection commitment for one application supplied popup.</summary>
public sealed class AnchoredPopup
{
    private readonly AnchoredPopupSession _session;
    internal AnchoredPopup(AnchoredPopupSession session) => _session = session;

    /// <summary>Gets whether this popup is still the active popup.</summary>
    public bool IsOpen => _session.IsOpen;

    /// <summary>Dismisses this popup and returns keyboard focus to its anchor when that anchor is still eligible.</summary>
    public void Dismiss() => _session.RequestDismiss();

    /// <summary>Closes this popup, then applies the captured selection after the current content callback has returned.</summary>
    /// <param name="applySelection">Applies the selection chosen by the popup.</param>
    public void Commit(Action applySelection)
    {
        ArgumentNullException.ThrowIfNull(applySelection);
        _session.RequestCommit(applySelection);
    }
}

internal sealed class AnchoredPopupSession : IDropDownPopupSession
{
    private Func<AnchoredPopup, UiElement>? _createContent;
    private PlainTextPreparer? _prepareText;
    private TextContentMeasurer? _measureText;
    private Action? _changed;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private DropDownOpenRequest? _request;
    private UiRoot? _root;
    private UiElement? _content;
    private ControlCoordinator? _controls;
    private DropDownOperationContext? _operation;
    private Action? _pendingCommit;
    private Action<AnchoredPopupSession>? _dismissFromHost, _commitFromHost;
    private Func<AnchoredPopupSession, bool>? _isCurrentInHost;
    private bool _busy, _opening, _cancelRequested, _disposed;
    private bool _mainFocusSuspended, _suspendedFocusSucceeded;
    private long _suspendedFocusRevision, _geometryRevision;

    internal AnchoredPopupSession(DropDownOpenRequest request, Func<AnchoredPopup, UiElement> createContent,
        PlainTextPreparer? prepareText, TextContentMeasurer? measureText, Action changed)
    {
        _request = request;
        _createContent = createContent;
        _prepareText = prepareText;
        _measureText = measureText;
        _changed = changed;
    }

    internal void BindHost(Func<AnchoredPopupSession, bool> isCurrent, Action<AnchoredPopupSession> dismiss,
        Action<AnchoredPopupSession> commit)
    {
        _isCurrentInHost = isCurrent;
        _dismissFromHost = dismiss;
        _commitFromHost = commit;
    }

    public UiElement Owner => _request?.Owner ?? throw new ObjectDisposedException(nameof(AnchoredPopup));
    public bool IsOpen => !_disposed && !_cancelRequested && !_opening && _controls is not null;
    public bool IsModal => _busy || _controls is not null;
    public bool HasConsumedReleases => _consumedReleases.Count != 0;
    public bool HasTrackedPointerPress => _controls?.HasMouseInteraction == true;
    public ControlCoordinator? Controls => _controls;
    public LogicalBounds Bounds { get; private set; }
    public long GeometryRevision => _geometryRevision;
    public bool CanContinueContentInput(DropDownOperationContext context) => false;

    public DropDownOpenResult TryOpen(DropDownOperationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        DropDownOpenRequest? request = _request;
        if (_disposed || request is null || !request.IsPublicPopup) return DropDownOpenResult.Unavailable;
        if (_busy || _controls is not null || HasConsumedReleases) return DropDownOpenResult.Busy;
        _busy = _opening = true;
        _operation = context;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        try
        {
            if (!IsCurrent(context, checkFocus: true)) return DropDownOpenResult.Unavailable;
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || facts.NativeGestureActive || facts.NativeInputBlocked)
                return DropDownOpenResult.Unavailable;
            context.UpdateMainLayout();
            if (!IsCurrent(context, checkFocus: true) ||
                !context.MainCoordinator.TryGetDropDownOwnerPlacement(request.Owner, out LogicalBounds anchor, out LogicalBounds clip,
                    completedLayoutOnly: true) || anchor != request.AnchorBounds || clip != request.AnchorClip)
                return DropDownOpenResult.InvalidOwner;
            if (!TryBuildOverlay(context, anchor, out bool insufficientRoom))
                return insufficientRoom ? DropDownOpenResult.InsufficientRoom : DropDownOpenResult.InvalidOwner;

            _mainFocusSuspended = true;
            _suspendedFocusSucceeded = request.TrySuspendMainKeyboardFocus();
            _suspendedFocusRevision = request.FocusRevision;
            if (!_suspendedFocusSucceeded || !IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
            ControlCoordinator? controls = _controls;
            if (controls is null) return DropDownOpenResult.Unavailable;
            controls.SetKeyboardFocus(true);
            controls.FocusNext(backwards: false);
            if (!ReferenceEquals(_controls, controls) || !IsCurrent(context, checkFocus: false)) return DropDownOpenResult.Unavailable;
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
                try { context.BeforeSelectionCommit(); }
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

    public bool Observe(DropDownOperationContext context)
    {
        if (_busy) return true;
        if (_controls is null) return false;
        _busy = true;
        _operation = context;
        bool keep = false;
        try
        {
            keep = IsCurrent(context, false) && UpdateLayout(context);
            return keep;
        }
        finally
        {
            _busy = false;
            if (!keep && _controls is not null) Dismiss(context, restoreFocus: false);
        }
    }

    public ControlFrame? Capture(Func<bool> isCurrentSession)
    {
        ArgumentNullException.ThrowIfNull(isCurrentSession);
        DropDownOperationContext? context = _operation;
        if (context is null || _controls is null) return null;
        ControlCoordinator controls = _controls;
        ControlFrame? frame = null;
        try
        {
            if (!isCurrentSession() || !IsCurrent(context, false) || !UpdateOverlay(context,
                    out frame, out long contentRevision) || !isCurrentSession() || !ReferenceEquals(_controls, controls) ||
                controls.ContentRevision != contentRevision)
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

    public DropDownRouteResult RouteKey(DropDownOperationContext context, DropDownKey key, bool repeat,
        bool shift, bool control, bool alt, bool super)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent || facts.NativeInputBlocked)
                return new(DropDownRoute.Consumed);
            if (key == DropDownKey.Escape && !repeat) return new(DropDownRoute.Cancel);
            if (key == DropDownKey.Tab && !repeat)
            {
                _controls!.FocusNext(shift);
                return PendingRoute();
            }
            if (repeat && key is not (DropDownKey.Backspace or DropDownKey.Delete or DropDownKey.Up or DropDownKey.Down or
                DropDownKey.Left or DropDownKey.Right or DropDownKey.Home or DropDownKey.End or DropDownKey.PageUp or DropDownKey.PageDown))
                return new(DropDownRoute.Consumed);
            ControlCoordinator controls = _controls!;
            Control? focused = controls.FocusedControlForOwner;
            if (key == DropDownKey.Space) controls.SpacePressed(repeat);
            else if (TryMapKey(key, out EditorKey editorKey))
            {
                bool handled = controls.HandleFocusedKey(editorKey, repeat, shift, control, alt, super,
                    shortcut: control || alt || super);
                if (!handled && key == DropDownKey.Enter && !repeat && !shift && !control && !alt && !super &&
                    focused is Button button && button.IsOrdinaryFormActionCandidate &&
                    ReferenceEquals(controls.FocusedControlForOwner, button) &&
                    controls.IsFocusedControlForOwner(button) && IsOpen && ReferenceEquals(_controls, controls) &&
                    IsCurrent(context, checkFocus: false))
                    controls.TryInvoke(button, lastAdmission: () => button.IsOrdinaryFormActionCandidate &&
                        IsOpen && ReferenceEquals(_controls, controls) &&
                        ReferenceEquals(controls.FocusedControlForOwner, button) && controls.IsFocusedControlForOwner(button) &&
                        IsCurrent(context, checkFocus: false));
            }
            return PendingRoute();
        }
        finally { EndBusy(); }
    }

    public DropDownRouteResult RouteKeyRelease(DropDownOperationContext context, DropDownKey key)
    {
        if (key != DropDownKey.Space) return new(DropDownRoute.ContinueContent);
        if (_controls is null || !ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try { _controls.SpaceReleased(); return PendingRoute(); }
        finally { EndBusy(); }
    }

    internal DropDownRouteResult RouteEditorKey(DropDownOperationContext context, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super,
        Func<ControlCoordinator, EditorKey, Func<bool>, bool>? clipboardCommand)
    {
        if (_busy) return new(DropDownRoute.Consumed);
        if (!IsOpen) return new(DropDownRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
            DropDownHostFacts facts = context.ReadHostFacts();
            if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent || facts.NativeInputBlocked)
                return new(DropDownRoute.Consumed);
            if (key is not (EditorKey.SelectAll or EditorKey.Undo or EditorKey.Redo or EditorKey.Copy or EditorKey.Cut or EditorKey.Paste))
                return new(DropDownRoute.Consumed);
            if (key is EditorKey.Copy or EditorKey.Cut or EditorKey.Paste)
            {
                ControlCoordinator controls = _controls!;
                bool ClipboardTargetCurrent()
                {
                    DropDownHostFacts current = context.ReadHostFacts();
                    return IsOpen && ReferenceEquals(_controls, controls) && IsCurrent(context, false) &&
                        current.KeyboardFocused && !current.NativeGestureActive && !current.NativeInputBlocked;
                }
                clipboardCommand?.Invoke(controls, key, ClipboardTargetCurrent);
            }
            else
                _controls!.HandleFocusedKey(key, repeat, shift, control, alt, super,
                    shortcut: control || alt || super, allowTextSelectAllFallback: key == EditorKey.SelectAll);
            return PendingRoute();
        }
        finally { EndBusy(); }
    }

    internal DropDownRouteResult RepeatTextInput(DropDownOperationContext context, Control target,
        long attachment, long focusRevision, long interactionGeneration, string? text, EditorKey? key,
        bool shift, Func<bool> nativeEligibility, ControlCoordinator.DisableRevisionStamp? disableStamp,
        out bool accepted)
    {
        accepted = false;
        if (_busy || !IsOpen || !ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        ControlCoordinator? controls = _controls;
        if (controls is null || !ReferenceEquals(controls.FocusedControlForOwner, target)) return new(DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
            accepted = controls.RepeatTextInput(target, attachment, focusRevision, interactionGeneration,
                text, key, shift, () => nativeEligibility() && IsOpen && ReferenceEquals(_controls, controls) && IsCurrent(context, false),
                disableStamp);
            return PendingRoute();
        }
        finally { EndBusy(); }
    }

    public DropDownRouteResult RouteText(DropDownOperationContext? context, string text, bool repeat,
        bool control, bool alt, bool super)
    {
        if (_controls is null || context is null) return new(DropDownRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try { _controls.InputText(text); return PendingRoute(); }
        finally { EndBusy(); }
    }

    public DropDownRouteResult RoutePointer(DropDownOperationContext context, DropDownPointerEvent input,
        MenuPointerButton button, double x, double y, bool canContinueNativeInput)
    {
        if (!_busy && input == DropDownPointerEvent.Release && ConsumeMatchingRelease(button))
            return new(DropDownRoute.Consumed);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        ControlCoordinator? controls = _controls;
        if (controls is null) return new(DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
        if (input == DropDownPointerEvent.Move) { controls.PointerMoved(x, y); return PendingRoute(); }
        if (input == DropDownPointerEvent.Leave) { controls.PointerLeft(); return PendingRoute(); }
        if (input == DropDownPointerEvent.Press)
        {
            if (!Bounds.Contains(x, y))
            {
                bool inside = context.ContentBounds.Contains(x, y);
                if (inside) _consumedReleases.Add(button);
                return new(inside ? DropDownRoute.Cancel : DropDownRoute.CancelContinueNative);
            }
            if (button.Kind == MenuPointerButtonKind.Left) controls.PointerPressed(x, y);
            return PendingRoute();
        }
        if (input == DropDownPointerEvent.Release && button.Kind == MenuPointerButtonKind.Left)
        {
            controls.PointerReleased(x, y);
            return PendingRoute();
        }
        return new(DropDownRoute.Consumed);
        }
        finally { EndBusy(); }
    }

    public DropDownRouteResult RouteWheel(DropDownOperationContext context, double x, double y,
        double dx, double dy, bool shift)
    {
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? DropDownRoute.Cancel : DropDownRoute.Consumed);
        _busy = true;
        _operation = context;
        try { _controls?.PointerWheel(x, y, dx, dy, shift); return PendingRoute(); }
        finally { EndBusy(); }
    }

    public bool ConsumeMatchingRelease(MenuPointerButton button) => _consumedReleases.Remove(button);
    public bool HasConsumedRelease(MenuPointerButton button) => _consumedReleases.Contains(button);
    public void CancelConsumedReleases() => _consumedReleases.Clear();

    public bool Dismiss(DropDownOperationContext context, bool restoreFocus)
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
            context.RequestRepaint();
        }
        finally
        {
            try { RetireOverlay(); }
            finally { _busy = false; ClearActiveState(); }
        }
        return true;
    }

    public bool CommitPending(DropDownOperationContext context)
    {
        Action? applySelection = _pendingCommit;
        if (applySelection is null) return false;
        _pendingCommit = null;
        if (_busy || !IsCurrent(context, false)) return false;
        _busy = true;
        bool apply = false;
        try
        {
            context.BeforeSelectionCommit();
            context.EndNativeOwnership();
            _controls?.CancelInputAndClearHover();
            RetireOverlay();
            if (!RestoreMainFocus(context, restore: true) || !IsOwnerCurrentAfterRetirement(context)) return true;
            apply = true;
            applySelection();
            return true;
        }
        finally
        {
            if (!apply) RetireOverlay();
            try { _changed?.Invoke(); }
            finally { ClearActiveState(); _busy = false; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancelRequested = true;
        if (_busy) return;
        _busy = true;
        try
        {
            if (_operation is { } context) context.BeforeSelectionCommit();
            RetireOverlay();
        }
        finally { _busy = false; ClearActiveState(); }
    }

    internal void RequestDismiss()
    {
        VerifyOwnerThread();
        if (_disposed || _controls is null || _operation is not { } context) return;
        if (_busy) { _cancelRequested = true; return; }
        if (_dismissFromHost is { } dismiss) dismiss(this);
        else Dismiss(context, restoreFocus: true);
    }

    internal void RequestCommit(Action applySelection)
    {
        VerifyOwnerThread();
        if (_disposed || _controls is null || _cancelRequested || _pendingCommit is not null) return;
        _pendingCommit = applySelection;
        if (!_busy && _commitFromHost is { } commit) commit(this);
    }

    private bool TryBuildOverlay(DropDownOperationContext context, LogicalBounds anchor, out bool insufficientRoom)
    {
        insufficientRoom = false;
        DropDownOpenRequest? request = _request;
        UiRoot? ownerRoot = FindOwnerRoot(request?.Owner);
        if (request is null || ownerRoot is null || !IsCurrent(context, true) ||
            !Finite(context.ContentBounds) || context.ContentBounds.Width <= 0 || context.ContentBounds.Height <= 0)
            return false;
        double width = request.PopupWidth, height = request.PopupHeight;
        if (width > context.ContentBounds.Width || height > context.ContentBounds.Height)
        {
            insufficientRoom = true;
            return false;
        }
        double x = Math.Clamp(anchor.X, context.ContentBounds.X, context.ContentBounds.Right - width);
        double below = context.ContentBounds.Bottom - anchor.Bottom;
        double above = anchor.Y - context.ContentBounds.Y;
        double? y = below >= height ? anchor.Bottom : above >= height ? anchor.Y - height : null;
        if (y is null) { insufficientRoom = true; return false; }
        Bounds = new(x, y.Value, width, height);
        if (!Finite(Bounds) || !context.ContentBounds.Contains(Bounds.X, Bounds.Y) ||
            Bounds.Right > context.ContentBounds.Right || Bounds.Bottom > context.ContentBounds.Bottom)
        { insufficientRoom = true; return false; }

        UiRoot root = _root = new UiRoot();
        root.AddClass("gubb-popup");
        root.AddClass("gubb-public-popup");
        StyleSheet[] themes = ownerRoot.ThemeStyleSheets.ToArray();
        StyleSheet[] authors = ownerRoot.StyleSheets.ToArray();
        if (themes.Length > 0) root.AddClass("gubb-popup-themed");
        root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. themes]);
        root.SetStyleSheets(authors);
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));

        var handle = new AnchoredPopup(this);
        UiElement content = (_createContent ?? throw new ObjectDisposedException(nameof(AnchoredPopupSession)))(handle)
            ?? throw new InvalidOperationException("The popup content factory returned null.");
        _createContent = null;
        if (!IsFreshDetachedSubtree(content)) return false;
        _content = content;
        if (!IsCurrent(context, true)) return false;
        root.AddChild(content);
        if (!ReferenceEquals(content.Parent, root) || !IsCurrent(context, true)) return false;
        ControlCoordinator controls = _controls = new(root, _changed!, prepareText: _prepareText,
            measureText: _measureText, styleViewport: context.ContentBounds);
        controls.Update(Bounds);
        if (!IsCurrent(context, true)) return false;
        return controls.HasCompletedObservationLayout && IsCurrent(context, true);
    }

    private static bool IsFreshDetachedSubtree(UiElement content)
    {
        if (content is UiRoot || content.Parent is not null) return false;
        foreach (UiElement element in UiNode.EnumerateAllElements(content).OfType<UiElement>())
            if (element.IsDisposed || element.IsDetaching || element.OwnerThreadId.HasValue) return false;
        return true;
    }

    private static UiRoot? FindOwnerRoot(UiElement? owner)
    {
        for (UiElement? current = owner; current is not null; current = current.Parent)
            if (current is UiRoot root) return root;
        return null;
    }

    private bool UpdateOverlay(DropDownOperationContext context, out ControlFrame? frame, out long contentRevision)
    {
        frame = null;
        contentRevision = 0;
        ControlCoordinator? controls = _controls;
        if (controls is null) return false;
        controls.Update(Bounds);
        if (!ReferenceEquals(_controls, controls) || !IsHostCurrent(context)) return false;
        contentRevision = controls.ContentRevision;
        ControlFrame? captured = controls.Capture();
        try
        {
            if (!ReferenceEquals(_controls, controls) || !IsHostCurrent(context) ||
                Bounds.X < context.ContentBounds.X || Bounds.Y < context.ContentBounds.Y ||
                Bounds.Right > context.ContentBounds.Right || Bounds.Bottom > context.ContentBounds.Bottom) return false;
            frame = captured;
            captured = null;
            return true;
        }
        finally { captured?.Dispose(); }
    }

    private bool ObserveBeforeInput(DropDownOperationContext context)
    {
        context.UpdateMainLayout();
        if (!IsCurrent(context, false) || !UpdateLayout(context) || !IsCurrent(context, false))
        { _cancelRequested = true; return false; }
        return !_cancelRequested;
    }

    private bool UpdateLayout(DropDownOperationContext context)
    {
        ControlCoordinator? controls = _controls;
        if (controls is null) return false;
        controls.Update(Bounds);
        return ReferenceEquals(_controls, controls) && controls.HasCompletedObservationLayout &&
            IsHostCurrent(context) && Bounds.X >= context.ContentBounds.X && Bounds.Y >= context.ContentBounds.Y &&
            Bounds.Right <= context.ContentBounds.Right && Bounds.Bottom <= context.ContentBounds.Bottom;
    }

    private DropDownRouteResult PendingRoute() => _pendingCommit is not null
        ? new(DropDownRoute.Commit) : _cancelRequested ? new(DropDownRoute.Cancel) : new(DropDownRoute.Consumed);

    private void EndBusy()
    {
        _busy = false;
        if (_disposed)
        {
            try { RetireOverlay(); }
            finally { ClearActiveState(); }
            return;
        }
        if (!_cancelRequested || _operation is not { } context) return;
        if (_dismissFromHost is { } dismiss) dismiss(this);
        else Dismiss(context, restoreFocus: false);
    }

    private bool IsCurrent(DropDownOperationContext context, bool checkFocus)
    {
        DropDownOpenRequest? request = _request;
        if (_disposed || _cancelRequested || request is null || request.IsCancelled || _isCurrentInHost?.Invoke(this) != true ||
            !ReferenceEquals(context.MainCoordinator, request.Coordinator) || !request.IsAnchorCurrent()) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
            facts.GeometryRevision != _geometryRevision) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        if (focus.FocusRevision != request.FocusRevision || !ReferenceEquals(focus.Control, request.FocusTarget) ||
            focus.AttachmentVersion != request.FocusAttachmentVersion) return false;
        return !checkFocus || request.Invocation != DropDownInvocation.Keyboard || facts.KeyboardFocused;
    }

    private bool IsOwnerCurrentAfterRetirement(DropDownOperationContext context)
    {
        DropDownOpenRequest? request = _request;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (request is null || request.IsCancelled || request.Owner.IsDisposed || !request.Owner.IsEnabled ||
            request.Owner.AttachmentVersion != request.AttachmentVersion || !request.IsAnchorCurrent() ||
            !facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        return focus.FocusRevision == request.Coordinator.KeyboardFocusRevision &&
            ReferenceEquals(focus.Control, request.FocusTarget) && focus.AttachmentVersion == request.FocusAttachmentVersion;
    }

    private bool IsHostCurrent(DropDownOperationContext context)
    {
        if (_disposed || _cancelRequested || _isCurrentInHost?.Invoke(this) != true) return false;
        DropDownHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.GeometryRevision == _geometryRevision;
    }

    private bool RestoreMainFocus(DropDownOperationContext context, bool restore)
    {
        DropDownOpenRequest? request = _request;
        if (!_mainFocusSuspended || request is null) return IsHostCurrent(context);
        _mainFocusSuspended = false;
        DropDownHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
            !ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator)) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        bool targetCurrent = restore && _suspendedFocusSucceeded && !request.Owner.IsDisposed &&
            request.Owner.AttachmentVersion == request.AttachmentVersion &&
            focus.FocusRevision == _suspendedFocusRevision && ReferenceEquals(focus.Control, request.FocusTarget) &&
            focus.AttachmentVersion == request.FocusAttachmentVersion;
        if (!request.Coordinator.TryRestoreDropDownKeyboardFocus(request, out long restoredFocusRevision)) return false;
        _suspendedFocusRevision = restoredFocusRevision;
        if (!restore) return true;
        facts = context.ReadHostFacts();
        focus = context.MainCoordinator.CaptureKeyboardFocus();
        return targetCurrent && request.IsAnchorCurrent() && facts.HostAlive && facts.AcceptingInput &&
            facts.MainCoordinatorCurrent && facts.KeyboardFocused &&
            focus.FocusRevision == restoredFocusRevision && ReferenceEquals(focus.Control, request.FocusTarget) &&
            focus.AttachmentVersion == request.FocusAttachmentVersion;
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls;
        UiRoot? root = _root;
        UiElement? content = _content;
        _controls = null;
        _root = null;
        _content = null;
        try { controls?.Dispose(); }
        finally
        {
            try { root?.Dispose(); }
            finally { if (content is { Parent: null, IsDisposed: false }) content.Dispose(); }
        }
    }

    private void ClearActiveState()
    {
        DropDownOpenRequest? request = _request;
        if (_mainFocusSuspended && request is not null) request.Coordinator.RetireDropDownKeyboardFocusSuspension(request);
        if (request is not null) request.Cancelled = null;
        _request = null;
        _operation = null;
        _pendingCommit = null;
        ReleaseReferences();
        _mainFocusSuspended = _suspendedFocusSucceeded = false;
        _suspendedFocusRevision = _geometryRevision = 0;
        _opening = _cancelRequested = false;
        request?.Dispose();
        if (_disposed) FinalizeDisposed();
    }

    private void FinalizeDisposed()
    {
        _consumedReleases.Clear();
        _request?.Dispose();
        _request = null;
        _operation = null;
        _pendingCommit = null;
        ReleaseReferences();
        _busy = false;
    }

    private void ReleaseReferences()
    {
        _createContent = null;
        _prepareText = null;
        _measureText = null;
        _changed = null;
        _dismissFromHost = null;
        _commitFromHost = null;
        _isCurrentInHost = null;
    }

    private void VerifyOwnerThread()
    {
        int? ownerThread = _request?.Owner.OwnerThreadId;
        if (ownerThread is not null && ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Anchored popup operations are owner-thread-only.");
    }

    private static bool TryMapKey(DropDownKey key, out EditorKey editorKey)
    {
        EditorKey? mapped = key switch
        {
            DropDownKey.Up => EditorKey.Up, DropDownKey.Down => EditorKey.Down,
            DropDownKey.Left => EditorKey.Left, DropDownKey.Right => EditorKey.Right,
            DropDownKey.Home => EditorKey.Home, DropDownKey.End => EditorKey.End,
            DropDownKey.PageUp => EditorKey.PageUp, DropDownKey.PageDown => EditorKey.PageDown,
            DropDownKey.Enter => EditorKey.Enter, DropDownKey.Backspace => EditorKey.Backspace,
            DropDownKey.Delete => EditorKey.Delete, _ => null
        };
        editorKey = mapped.GetValueOrDefault();
        return mapped.HasValue;
    }

    private static bool Finite(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height);
}
