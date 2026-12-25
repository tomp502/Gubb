using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using System.Runtime.ExceptionServices;

namespace Gubb.Ui;

internal delegate bool PopupCoordinatorKeyRoute(ControlCoordinator coordinator, PopupKey key, bool repeat,
    bool shift, bool control, bool alt, bool super, Func<bool> stillCurrent);
internal delegate void PopupCoordinatorTextRoute(ControlCoordinator coordinator, string text, bool repeat,
    bool control, bool alt, bool super, Func<bool> stillCurrent);

/// <summary>Lets the application dismiss one popup or commit a selection from its content.</summary>
public sealed class AnchoredPopup
{
    private readonly AnchoredPopupSession _session;
    internal AnchoredPopup(AnchoredPopupSession session) => _session = session;

    /// <summary>Gets whether this popup is still the active popup.</summary>
    public bool IsOpen => _session.IsOpen;

    /// <summary>Dismisses this popup and returns keyboard focus to its anchor when that anchor is still eligible.</summary>
    /// <exception cref="InvalidOperationException">The caller is on a different thread from the popup owner.</exception>
    public void Dismiss() => _session.RequestDismiss();

    /// <summary>Requests that the popup close and apply a selection after the current content callback returns.</summary>
    /// <param name="applySelection">Runs after the popup closes if focus was restored and the owner is still current.</param>
    /// <remarks>A closed or cancelled popup ignores the request. While a selection is pending, further requests are ignored.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="applySelection"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The caller is on a different thread from the popup owner.</exception>
    public void Commit(Action applySelection)
    {
        ArgumentNullException.ThrowIfNull(applySelection);
        _session.RequestCommit(applySelection);
    }
}

internal sealed class AnchoredPopupSession : IPopupSession
{
    private Func<AnchoredPopup, UiElement>? _createContent;
    private PopupCoordinatorFactory? _createCoordinator;
    private Action? _changed;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private PopupOpenRequest? _request;
    private UiRoot? _root;
    private UiElement? _content;
    private ControlCoordinator? _controls;
    private PopupOperationContext? _operation;
    private Action? _pendingCommit;
    private Action<AnchoredPopupSession>? _dismissFromHost, _commitFromHost;
    private Func<AnchoredPopupSession, bool>? _isCurrentInHost;
    private bool _busy, _opening, _cancelRequested, _disposed;
    private bool _mainFocusSuspended, _suspendedFocusSucceeded;
    private long _suspendedFocusRevision, _geometryRevision;

    internal AnchoredPopupSession(PopupOpenRequest request, Func<AnchoredPopup, UiElement> createContent,
        PlainTextPreparer? prepareText, TextContentMeasurer? measureText, Action changed)
        : this(request, createContent,
            (root, changedAction, styleViewport) => new ControlCoordinator(root, changedAction,
                prepareText: prepareText, measureText: measureText, styleViewport: styleViewport), changed)
    {
    }

    internal AnchoredPopupSession(PopupOpenRequest request, Func<AnchoredPopup, UiElement> createContent,
        PopupCoordinatorFactory createCoordinator, Action changed)
    {
        _request = request;
        _createContent = createContent;
        _createCoordinator = createCoordinator;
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
    internal bool IsAnchorAttachedForTesting => !_disposed && !_cancelRequested &&
        _request is { IsLifetimeCurrent: true } request && !request.Owner.IsDetaching;
    internal bool IsAnchorCurrentForTesting => !_disposed && !_cancelRequested && _request?.IsAnchorCurrent() == true;
    public bool CanContinueContentInput(PopupOperationContext context) => false;

    public PopupOpenResult TryOpen(PopupOperationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        PopupOpenRequest? request = _request;
        if (_disposed || request is null || !request.IsPublicPopup) return PopupOpenResult.Unavailable;
        if (_busy || _controls is not null || HasConsumedReleases) return PopupOpenResult.Busy;
        _busy = _opening = true;
        _operation = context;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        try
        {
            if (!IsCurrent(context, checkFocus: true)) return PopupOpenResult.Unavailable;
            OverlayHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || facts.NativeGestureActive || facts.NativeInputBlocked)
                return PopupOpenResult.Unavailable;
            context.UpdateMainLayout();
            if (!IsCurrent(context, checkFocus: true) ||
                !context.MainCoordinator.TryGetPopupOwnerPlacement(request.Owner, out LogicalBounds anchor, out LogicalBounds clip,
                    completedLayoutOnly: true) || anchor != request.AnchorBounds || clip != request.AnchorClip)
                return PopupOpenResult.InvalidOwner;
            if (!TryBuildOverlay(context, anchor, out bool insufficientRoom))
                return insufficientRoom ? PopupOpenResult.InsufficientRoom : PopupOpenResult.InvalidOwner;

            _mainFocusSuspended = true;
            _suspendedFocusSucceeded = request.TrySuspendMainKeyboardFocus();
            _suspendedFocusRevision = request.FocusRevision;
            if (!_suspendedFocusSucceeded || !IsCurrent(context, checkFocus: false)) return PopupOpenResult.Unavailable;
            ControlCoordinator? controls = _controls;
            if (controls is null) return PopupOpenResult.Unavailable;
            controls.SetKeyboardFocus(true);
            controls.FocusNext(backwards: false);
            if (!ReferenceEquals(_controls, controls) || !IsCurrent(context, checkFocus: false)) return PopupOpenResult.Unavailable;
            context.RequestRepaint();
            if (!IsCurrent(context, checkFocus: false)) return PopupOpenResult.Unavailable;
            opened = true;
            _opening = _busy = false;
            return PopupOpenResult.Opened;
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

    public bool Observe(PopupOperationContext context)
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
        PopupOperationContext? context = _operation;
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

    public PopupRouteResult RouteKey(PopupOperationContext context, PopupKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, PopupCoordinatorKeyRoute? ordinaryRoute = null)
    {
        if (_busy) return new(PopupRoute.Consumed);
        if (!IsOpen) return new(PopupRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? PopupRoute.Cancel : PopupRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
            OverlayHostFacts facts = context.ReadHostFacts();
            if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent || facts.NativeInputBlocked)
                return new(PopupRoute.Consumed);
            if (key == PopupKey.Escape && !repeat) return new(PopupRoute.Cancel);
            if (repeat && key is not (PopupKey.Backspace or PopupKey.Delete or PopupKey.Up or PopupKey.Down or
                PopupKey.Left or PopupKey.Right or PopupKey.Home or PopupKey.End or PopupKey.PageUp or PopupKey.PageDown))
                return new(PopupRoute.Consumed);
            ControlCoordinator controls = _controls!;
            Control? focused = controls.FocusedControlForOwner;
            bool StillCurrent() => IsOpen && ReferenceEquals(_controls, controls) &&
                IsCurrent(context, checkFocus: false);
            bool CanContinueTab() => StillCurrent() && _pendingCommit is null && !_cancelRequested;
            bool handled = false;
            if (ordinaryRoute is null)
            {
                if (key == PopupKey.Space)
                {
                    controls.SpacePressed(repeat);
                    handled = true;
                }
                else if (key == PopupKey.Tab)
                {
                    long focusRevision = controls.KeyboardFocusRevisionForOwner;
                    long focusAttachment = focused?.AttachmentVersion ?? 0;
                    handled = controls.HandleFocusedKey(EditorKey.Tab, repeat, shift, control, alt, super,
                        shortcut: control || alt || super, ownerOnly: true);
                    if (handled) return PendingRoute();

                    if (!CanContinueTab()) return PendingRoute();

                    bool focusCurrent = focused is null
                        ? controls.FocusedControlForOwner is null && controls.KeyboardFocusRevisionForOwner == focusRevision
                        : controls.IsFocusedKeyOfferCurrent(focused, focusAttachment, focusRevision);
                    if (!focusCurrent) return PendingRoute();

                    controls.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false, shift, control, alt, super);
                    return PendingRoute();
                }
                else if (TryMapKey(key, out EditorKey editorKey))
                    handled = controls.HandleFocusedKey(editorKey, repeat, shift, control, alt, super,
                        shortcut: control || alt || super);
            }

            else
            {
                handled = ordinaryRoute(controls, key, repeat, shift, control, alt, super,
                    key == PopupKey.Tab ? CanContinueTab : StillCurrent);
                PopupRouteResult pending = PendingRoute();
                if (pending.Route != PopupRoute.Consumed) return pending;
                if (!StillCurrent()) return new(PopupRoute.Consumed);
            }

            if (!handled && key == PopupKey.Enter && !repeat && !shift && !control && !alt && !super &&
                focused is Button button && button.IsOrdinaryFormActionCandidate &&
                ReferenceEquals(controls.FocusedControlForOwner, button) &&
                controls.IsFocusedControlForOwner(button) && IsOpen && ReferenceEquals(_controls, controls) &&
                IsCurrent(context, checkFocus: false))
                controls.TryInvoke(button, lastAdmission: () => button.IsOrdinaryFormActionCandidate &&
                    IsOpen && ReferenceEquals(_controls, controls) &&
                    ReferenceEquals(controls.FocusedControlForOwner, button) && controls.IsFocusedControlForOwner(button) &&
                    IsCurrent(context, checkFocus: false));
            return PendingRoute();
        }
        finally { EndBusy(); }
    }

    public PopupRouteResult RouteKeyRelease(PopupOperationContext context, PopupKey key)
    {
        if (key != PopupKey.Space) return new(PopupRoute.ContinueContent);
        if (_controls is null || !ObserveBeforeInput(context)) return new(_cancelRequested ? PopupRoute.Cancel : PopupRoute.Consumed);
        _busy = true;
        _operation = context;
        try { _controls.SpaceReleased(); return PendingRoute(); }
        finally { EndBusy(); }
    }

    internal PopupRouteResult RepeatTextInput(PopupOperationContext context, Control target,
        long attachment, long focusRevision, long interactionGeneration, string? text, EditorKey? key,
        bool shift, Func<bool> nativeEligibility, ControlCoordinator.DisableRevisionStamp? disableStamp,
        out bool accepted)
    {
        accepted = false;
        if (_busy || !IsOpen || !ObserveBeforeInput(context)) return new(_cancelRequested ? PopupRoute.Cancel : PopupRoute.Consumed);
        ControlCoordinator? controls = _controls;
        if (controls is null || !ReferenceEquals(controls.FocusedControlForOwner, target)) return new(PopupRoute.Consumed);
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

    public PopupRouteResult RouteText(PopupOperationContext? context, string text, bool repeat,
        bool control, bool alt, bool super, PopupCoordinatorTextRoute? ordinaryRoute = null)
    {
        ControlCoordinator? controls = _controls;
        if (controls is null || context is null) return new(PopupRoute.ContinueContent);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? PopupRoute.Cancel : PopupRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
            bool StillCurrent() => IsOpen && ReferenceEquals(_controls, controls) && IsCurrent(context, false);
            if (ordinaryRoute is null) controls.InputText(text);
            else ordinaryRoute(controls, text, repeat, control, alt, super, StillCurrent);
            return PendingRoute();
        }
        finally { EndBusy(); }
    }

    public PopupRouteResult RoutePointer(PopupOperationContext context, PopupPointerEvent input,
        MenuPointerButton button, double x, double y, bool canContinueNativeInput,
        bool shift = false, bool control = false, bool alt = false, bool super = false,
        PointerClickInfo? clickInfo = null)
    {
        if (!_busy && input == PopupPointerEvent.Release && ConsumeMatchingRelease(button))
            return new(PopupRoute.Consumed);
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? PopupRoute.Cancel : PopupRoute.Consumed);
        ControlCoordinator? controls = _controls;
        if (controls is null) return new(PopupRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
        if (input == PopupPointerEvent.Move) { controls.PointerMoved(x, y); return PendingRoute(); }
        if (input == PopupPointerEvent.Leave) { controls.PointerLeft(); return PendingRoute(); }
        if (input == PopupPointerEvent.Press)
        {
            if (!Bounds.Contains(x, y))
            {
                bool inside = context.ContentBounds.Contains(x, y);
                if (inside) _consumedReleases.Add(button);
                return new(inside ? PopupRoute.Cancel : PopupRoute.CancelContinueNative);
            }
            if (button.Kind == MenuPointerButtonKind.Left)
                controls.PointerPressed(x, y, shift, control, alt, super, clickInfo);
            return PendingRoute();
        }
        if (input == PopupPointerEvent.Release && button.Kind == MenuPointerButtonKind.Left)
        {
            controls.PointerReleased(x, y, shift, control, alt, super);
            return PendingRoute();
        }
        return new(PopupRoute.Consumed);
        }
        finally { EndBusy(); }
    }

    public PopupRouteResult RouteWheel(PopupOperationContext context, double x, double y,
        double dx, double dy, bool shift, bool control = false, bool alt = false, bool super = false,
        PopupWheelDelta? nativeDelta = null)
    {
        if (!ObserveBeforeInput(context)) return new(_cancelRequested ? PopupRoute.Cancel : PopupRoute.Consumed);
        ControlCoordinator? controls = _controls;
        if (controls is null) return new(PopupRoute.Consumed);
        _busy = true;
        _operation = context;
        try
        {
            bool StillCurrent() => IsOpen && ReferenceEquals(_controls, controls) && IsCurrent(context, false);
            if (nativeDelta is { Unit: PointerWheelDeltaUnit.Detents } detents)
                controls.PointerWheel(x, y, detents.Horizontal, detents.Vertical, shift, control, alt, super,
                    nativeEligibility: StillCurrent);
            else
                controls.PointerWheelDistance(x, y, dx, dy, shift, control, alt, super,
                    nativeEligibility: StillCurrent);
            return PendingRoute();
        }
        finally { EndBusy(); }
    }

    public bool ConsumeMatchingRelease(MenuPointerButton button) => _consumedReleases.Remove(button);
    public bool HasConsumedRelease(MenuPointerButton button) => _consumedReleases.Contains(button);
    public void CancelConsumedReleases() => _consumedReleases.Clear();

    public bool Dismiss(PopupOperationContext context, bool restoreFocus)
    {
        if (_busy) { _cancelRequested = true; return false; }
        if (_controls is null && _request is null) return false;
        _busy = true;
        ExceptionDispatchInfo? failure = null;
        try
        {
            CaptureFailure(context.BeforeSelectionCommit, ref failure);
            CaptureFailure(context.EndNativeOwnership, ref failure);
            CaptureFailure(() => _controls?.CancelInputAndClearHover(), ref failure);
            CaptureFailure(RetireOverlay, ref failure);

            CaptureFailure(() => { RestoreMainFocus(context, restoreFocus); }, ref failure);
            CaptureFailure(context.RequestRepaint, ref failure);
        }
        finally
        {
            try { ClearActiveState(); }
            catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
            finally { _busy = false; }
        }
        failure?.Throw();
        return true;
    }

    public bool CommitPending(PopupOperationContext context)
    {
        Action? applySelection = _pendingCommit;
        if (applySelection is null) return false;
        _pendingCommit = null;
        if (_busy || !IsCurrent(context, false)) return false;
        _busy = true;
        ExceptionDispatchInfo? failure = null;
        try
        {
            CaptureFailure(context.BeforeSelectionCommit, ref failure);
            CaptureFailure(context.EndNativeOwnership, ref failure);
            CaptureFailure(() => _controls?.CancelInputAndClearHover(), ref failure);
            CaptureFailure(RetireOverlay, ref failure);

            bool focusRestored = false;
            CaptureFailure(() => focusRestored = RestoreMainFocus(context, restore: true), ref failure);
            bool ownerCurrent = false;
            if (failure is null && focusRestored)
                CaptureFailure(() => ownerCurrent = IsOwnerCurrentAfterRetirement(context), ref failure);
            if (failure is null && focusRestored && ownerCurrent)
                CaptureFailure(applySelection, ref failure);
        }
        catch (Exception exception)
        {
            failure ??= ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            CaptureFailure(() => _changed?.Invoke(), ref failure);
            try { ClearActiveState(); }
            catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
            finally { _busy = false; }
        }
        failure?.Throw();
        return true;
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
        if (_busy)
        {
            _controls.TryAdvanceInputRevision();
            _cancelRequested = true;
            return;
        }
        if (_dismissFromHost is { } dismiss) dismiss(this);
        else Dismiss(context, restoreFocus: true);
    }

    internal void RequestCommit(Action applySelection)
    {
        VerifyOwnerThread();
        if (_disposed || _controls is null || _cancelRequested || _pendingCommit is not null) return;
        _pendingCommit = applySelection;
        if (_busy)
        {
            _controls.TryAdvanceInputRevision();
            return;
        }
        if (_commitFromHost is { } commit) commit(this);
    }

    private bool TryBuildOverlay(PopupOperationContext context, LogicalBounds anchor, out bool insufficientRoom)
    {
        insufficientRoom = false;
        PopupOpenRequest? request = _request;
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
        PopupCoordinatorFactory createCoordinator = _createCoordinator ??
            throw new ObjectDisposedException(nameof(AnchoredPopupSession));
        _createCoordinator = null;
        ControlCoordinator controls = _controls = createCoordinator(root, _changed!, context.ContentBounds);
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

    private bool UpdateOverlay(PopupOperationContext context, out ControlFrame? frame, out long contentRevision)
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

    private bool ObserveBeforeInput(PopupOperationContext context)
    {
        context.UpdateMainLayout();
        if (!IsCurrent(context, false) || !UpdateLayout(context) || !IsCurrent(context, false))
        { _cancelRequested = true; return false; }
        return !_cancelRequested;
    }

    private bool UpdateLayout(PopupOperationContext context)
    {
        ControlCoordinator? controls = _controls;
        if (controls is null) return false;
        controls.Update(Bounds);
        return ReferenceEquals(_controls, controls) && controls.HasCompletedObservationLayout &&
            IsHostCurrent(context) && Bounds.X >= context.ContentBounds.X && Bounds.Y >= context.ContentBounds.Y &&
            Bounds.Right <= context.ContentBounds.Right && Bounds.Bottom <= context.ContentBounds.Bottom;
    }

    private PopupRouteResult PendingRoute() => _pendingCommit is not null
        ? new(PopupRoute.Commit) : _cancelRequested ? new(PopupRoute.Cancel) : new(PopupRoute.Consumed);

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

    private bool IsCurrent(PopupOperationContext context, bool checkFocus)
    {
        PopupOpenRequest? request = _request;
        if (_disposed || _cancelRequested || request is null || request.IsCancelled || _isCurrentInHost?.Invoke(this) != true ||
            !ReferenceEquals(context.MainCoordinator, request.Coordinator) || !request.IsAnchorCurrent()) return false;
        OverlayHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
            facts.GeometryRevision != _geometryRevision) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        if (focus.FocusRevision != request.FocusRevision || !ReferenceEquals(focus.Control, request.FocusTarget) ||
            focus.AttachmentVersion != request.FocusAttachmentVersion) return false;
        return !checkFocus || request.Invocation != PopupInvocation.Keyboard || facts.KeyboardFocused;
    }

    private bool IsOwnerCurrentAfterRetirement(PopupOperationContext context)
    {
        PopupOpenRequest? request = _request;
        OverlayHostFacts facts = context.ReadHostFacts();
        if (request is null || request.IsCancelled || request.Owner.IsDisposed || !request.Owner.IsEnabled ||
            request.Owner.AttachmentVersion != request.AttachmentVersion || !request.IsAnchorCurrent() ||
            !facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        return focus.FocusRevision == request.Coordinator.KeyboardFocusRevision &&
            ReferenceEquals(focus.Control, request.FocusTarget) && focus.AttachmentVersion == request.FocusAttachmentVersion;
    }

    private bool IsHostCurrent(PopupOperationContext context)
    {
        if (_disposed || _cancelRequested || _isCurrentInHost?.Invoke(this) != true) return false;
        OverlayHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && facts.GeometryRevision == _geometryRevision;
    }

    private bool RestoreMainFocus(PopupOperationContext context, bool restore)
    {
        PopupOpenRequest? request = _request;
        if (!_mainFocusSuspended || request is null) return IsHostCurrent(context);
        _mainFocusSuspended = false;
        OverlayHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !facts.KeyboardFocused ||
            !ReferenceEquals(context.MainCoordinator, _operation?.MainCoordinator)) return false;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        bool targetCurrent = restore && _suspendedFocusSucceeded && !request.Owner.IsDisposed &&
            request.Owner.AttachmentVersion == request.AttachmentVersion &&
            focus.FocusRevision == _suspendedFocusRevision && ReferenceEquals(focus.Control, request.FocusTarget) &&
            focus.AttachmentVersion == request.FocusAttachmentVersion;
        if (!request.Coordinator.TryRestorePopupKeyboardFocus(request, out long restoredFocusRevision)) return false;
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
            finally { if (content is { IsDisposed: false } && content.Parent is null) content.Dispose(); }
        }
    }

    private static void CaptureFailure(Action action, ref ExceptionDispatchInfo? failure)
    {
        try { action(); }
        catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
    }

    private void ClearActiveState()
    {
        PopupOpenRequest? request = _request;
        if (_mainFocusSuspended && request is not null) request.Coordinator.RetirePopupKeyboardFocusSuspension(request);
        if (request is not null) request.Cancelled = null;
        _request = null;
        _operation = null;
        _pendingCommit = null;
        ReleaseReferences();
        _mainFocusSuspended = _suspendedFocusSucceeded = false;
        _suspendedFocusRevision = _geometryRevision = 0;
        _opening = _cancelRequested = false;
        request?.Dispose();
        if (_disposed)
        {
            _consumedReleases.Clear();
            _busy = false;
        }
    }

    private void ReleaseReferences()
    {
        _createContent = null;
        _createCoordinator = null;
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

    private static bool TryMapKey(PopupKey key, out EditorKey editorKey)
    {
        EditorKey? mapped = key switch
        {
            PopupKey.Up => EditorKey.Up, PopupKey.Down => EditorKey.Down,
            PopupKey.Left => EditorKey.Left, PopupKey.Right => EditorKey.Right,
            PopupKey.Home => EditorKey.Home, PopupKey.End => EditorKey.End,
            PopupKey.PageUp => EditorKey.PageUp, PopupKey.PageDown => EditorKey.PageDown,
            PopupKey.Enter => EditorKey.Enter, PopupKey.Backspace => EditorKey.Backspace,
            PopupKey.Delete => EditorKey.Delete, _ => null
        };
        editorKey = mapped.GetValueOrDefault();
        return mapped.HasValue;
    }

    private static bool Finite(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height);
}
