using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;

namespace Gubb.Ui;

internal enum PopupInvocation { Pointer, Keyboard }
internal enum PopupKey { Other, Space, Enter, Escape, Up, Down, Left, Right, Home, End, PageUp, PageDown, Backspace, Delete, Tab }
internal enum PopupPointerEvent { Move, Leave, Press, Release }
internal enum PopupRoute { ContinueContent, Consumed, Cancel, CancelContinueTab, CancelContinueNative, Commit }
internal readonly record struct PopupRouteResult(PopupRoute Route);
internal readonly record struct PopupWheelDelta(double Horizontal, double Vertical, PointerWheelDeltaUnit Unit);
internal enum PopupOpenResult { Opened, Busy, Unavailable, InvalidOwner, NoItems, InsufficientRoom }
internal readonly record struct PopupHostFacts(bool HostAlive, bool AcceptingInput, bool KeyboardFocused,
    bool NativeGestureActive, bool NativeInputBlocked, bool MainCoordinatorCurrent, long GeometryRevision);
internal sealed record PopupOperationContext(ControlCoordinator MainCoordinator, LogicalBounds ContentBounds,
    bool GeometryKnown, long GeometryRevision, Func<PopupHostFacts> ReadHostFacts, Action UpdateMainLayout,
    Action EndNativeOwnership, Action RequestRepaint, Action BeforeSelectionCommit);

internal interface IPopupSession : IDisposable
{
    UiElement Owner { get; }
    bool IsOpen { get; }
    bool IsModal { get; }
    bool HasConsumedReleases { get; }
    bool HasTrackedPointerPress { get; }
    ControlCoordinator? Controls { get; }
    LogicalBounds Bounds { get; }
    long GeometryRevision { get; }
    bool CanContinueContentInput(PopupOperationContext context);
    PopupOpenResult TryOpen(PopupOperationContext context);
    bool Observe(PopupOperationContext context);
    PopupRouteResult RouteKey(PopupOperationContext context, PopupKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, PopupCoordinatorKeyRoute? ordinaryRoute = null);
    PopupRouteResult RouteKeyRelease(PopupOperationContext context, PopupKey key);
    PopupRouteResult RouteText(PopupOperationContext? context, string text, bool repeat,
        bool control, bool alt, bool super, PopupCoordinatorTextRoute? ordinaryRoute = null);
    PopupRouteResult RoutePointer(PopupOperationContext context, PopupPointerEvent input,
        MenuPointerButton button, double x, double y, bool canContinueNativeInput,
        bool shift = false, bool control = false, bool alt = false, bool super = false,
        PointerClickInfo? clickInfo = null);
    PopupRouteResult RouteWheel(PopupOperationContext context, double x, double y, double dx, double dy,
        bool shift, bool control = false, bool alt = false, bool super = false,
        PopupWheelDelta? nativeDelta = null);
    bool ConsumeMatchingRelease(MenuPointerButton button);
    bool HasConsumedRelease(MenuPointerButton button);
    void CancelConsumedReleases();
    bool Dismiss(PopupOperationContext context, bool restoreFocus);
    bool CommitPending(PopupOperationContext context);
    ControlFrame? Capture(Func<bool> isCurrentSession);
}
