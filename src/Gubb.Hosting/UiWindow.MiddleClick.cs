using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private const double MiddleClickGestureTolerance = 8;
    private MiddleClickGesture? _middleClickGesture;
    private long _middleClickGeneration;

    private sealed class MiddleClickGesture(UiElement element, Control hitControl, long elementAttachment,
        long hitAttachment, ControlCoordinator.DisableRevisionStamp disableStamp, double x, double y, long generation)
    {
        internal UiElement Element { get; } = element;
        internal Control HitControl { get; } = hitControl;
        internal long ElementAttachment { get; } = elementAttachment;
        internal long HitAttachment { get; } = hitAttachment;
        internal ControlCoordinator.DisableRevisionStamp DisableStamp { get; } = disableStamp;
        internal double X { get; } = x;
        internal double Y { get; } = y;
        internal long Generation { get; } = generation;
        internal bool Dispatching { get; set; }
    }

    private bool IsMiddleClickInputBlocked
    {
        get
        {
            if (_state != UiWindowState.Open || _context.IsRetained || _interactionsStopped || _geometry is null ||
                _coordinator is not { HasInputOwner: false } || IsOwnerModalInputBlocked || IsPromptInputBlocked || IsMenuInputBlocked ||
                IsDropDownInputBlocked || IsDatePickerInputBlocked || _menuKeyDebt is not null || _menuBarMode ||
                _pendingMenuBarOpen is not null || _menuSession?.HasConsumedReleases == true ||
                _menuBarSession?.HasConsumedReleases == true || _dropDownSession?.HasConsumedReleases == true) return true;
            UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
            return !facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked;
        }
    }

    internal void MiddleClickPointerPressed(double x, double y)
    {
        VerifyOwnerThread();
        if (_middleClickTextAutoScroll is not null)
        {
            CancelMiddleClickGesture();
            return;
        }
        CancelMiddleClickGesture();
        if (IsMiddleClickInputBlocked || !double.IsFinite(x) || !double.IsFinite(y) || _coordinator is not { } coordinator ||
            !coordinator.TryGetMiddleClickTarget(x, y, out UiElement? element, out Control? hitControl,
                out long elementAttachment, out long hitAttachment, out ControlCoordinator.DisableRevisionStamp disableStamp) ||
            element is null || hitControl is null) return;
        _middleClickGesture = new(element, hitControl, elementAttachment, hitAttachment, disableStamp, x, y,
            unchecked(++_middleClickGeneration));
    }

    internal void MiddleClickPointerMoved(double x, double y)
    {
        VerifyOwnerThread();
        if (_middleClickTextAutoScroll is not null)
        {
            UpdateMiddleClickTextAutoScroll(x, y);
            return;
        }
        if (_middleClickGesture is not { } gesture) return;
        if (IsMiddleClickInputBlocked || !WithinMiddleClickTolerance(gesture, x, y) ||
            _coordinator is not { } coordinator || !coordinator.IsMiddleClickTargetCurrent(gesture.Element,
                gesture.ElementAttachment, gesture.HitControl, gesture.HitAttachment, gesture.DisableStamp, x, y))
            CancelMiddleClickGesture();
    }

    internal void MiddleClickPointerReleased(double x, double y)
    {
        VerifyOwnerThread();
        if (_middleClickGesture is not { Dispatching: false } gesture) return;
        if (IsMiddleClickInputBlocked || !WithinMiddleClickTolerance(gesture, x, y) ||
            _coordinator is not { } coordinator || !coordinator.IsMiddleClickTargetCurrent(gesture.Element,
                gesture.ElementAttachment, gesture.HitControl, gesture.HitAttachment, gesture.DisableStamp, x, y))
        {
            CancelMiddleClickGesture();
            return;
        }

        var args = new UiMiddleClickEventArgs(gesture.Element, gesture.X, gesture.Y)
        {
            GestureGeneration = gesture.Generation,
            ElementAttachmentVersion = gesture.ElementAttachment
        };
        gesture.Dispatching = true;
        try
        {
            bool invoked = Invoke(_middleClick, args);
            if (invoked && !args.Handled && gesture.HitControl is TextBox or TextEditor &&
                ReferenceEquals(gesture.HitControl, args.Element) && IsCurrentMiddleClickGesture(args, args.Element))
                TryBeginMiddleClickTextAutoScroll(gesture.HitControl, args.X, args.Y);
        }
        finally
        {
            if (ReferenceEquals(_middleClickGesture, gesture)) _middleClickGesture = null;
        }
    }

    internal bool IsCurrentMiddleClickGesture(UiMiddleClickEventArgs args, UiElement expectedElement)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(expectedElement);
        return !IsMiddleClickInputBlocked && _middleClickGesture is { } gesture &&
            gesture.Generation == args.GestureGeneration && ReferenceEquals(gesture.Element, expectedElement) &&
            ReferenceEquals(args.Element, expectedElement) && gesture.ElementAttachment == args.ElementAttachmentVersion &&
            expectedElement.AttachmentVersion == args.ElementAttachmentVersion &&
            _coordinator is { } coordinator && coordinator.IsMiddleClickTargetCurrent(gesture.Element,
                gesture.ElementAttachment, gesture.HitControl, gesture.HitAttachment, gesture.DisableStamp, gesture.X, gesture.Y);
    }

    internal void CancelMiddleClickGesture()
    {
        _middleClickGesture = null;
        CancelMiddleClickTextAutoScroll();
    }

    private void CancelMiddleClickGestureIfBlocked()
    {
        if (_middleClickGesture is not null && IsMiddleClickInputBlocked) CancelMiddleClickGesture();
    }

    private static bool WithinMiddleClickTolerance(MiddleClickGesture gesture, double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        double dx = x - gesture.X, dy = y - gesture.Y;
        return dx * dx + dy * dy <= MiddleClickGestureTolerance * MiddleClickGestureTolerance;
    }
}
