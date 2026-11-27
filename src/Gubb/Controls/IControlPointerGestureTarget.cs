namespace Gubb.Controls;

internal interface IControlPointerGestureTarget
{
    bool RequiresEnabledControl => false;
    bool HasPointerPressedHandler { get; }
    void RaisePointerPressed(double x, double y);
    void RaisePointerMoved(double x, double y);
    void RaisePointerReleased(double x, double y);
    void RaisePointerCancelled();
}
