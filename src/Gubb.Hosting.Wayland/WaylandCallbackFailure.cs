using Gubb.Hosting;

namespace Gubb.Hosting.Wayland;

internal static class WaylandCallbackFailure
{
    internal static void CaptureSafeCallbackError(IUiNativeWindowClient window, Exception error)
    {
        if (window.OrdinaryWindow is null)
        {
            window.CaptureNativeFailure(error);
            return;
        }
        if (IsCurrentOrdinaryFailure(window, error)) return;
        Exception contextual = error is WaylandNativeContext.WaylandWindowCallbackException
            ? error
            : new WaylandNativeContext.WaylandWindowCallbackException(error);
        window.CaptureNativeFailure(contextual);
    }

    internal static void ThrowIfCallbackFailed(IUiNativeWindowClient window, Exception? directStickyError)
    {
        if (window is WaylandGameWindowClient game) game.ThrowIfCallbackFailed();
        if (window.OrdinaryWindow is not null)
        {
            window.ThrowIfCallbackFailed();
            return;
        }
        if (directStickyError is not null)
            throw new InvalidOperationException("Wayland window callback failed.", directStickyError);
    }

    private static bool IsCurrentOrdinaryFailure(IUiNativeWindowClient window, Exception error)
    {
        try { window.ThrowIfCallbackFailed(); }
        catch (Exception current) { return ReferenceEquals(current, error); }
        return false;
    }
}
