using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal sealed class Win32ResizeOutline
{
    private const int Border = 3;
    private readonly string _className;
    private readonly nint _instance;
    private readonly nint _owner;
    private readonly NativeMethods.WindowProcedure _procedure;
    private nint _window;
    private int _regionWidth, _regionHeight;

    internal Win32ResizeOutline(string className, nint instance, nint owner, NativeMethods.WindowProcedure procedure)
    {
        _className = className;
        _instance = instance;
        _owner = owner;
        _procedure = procedure;
    }

    internal nint Handle => _window;
    internal bool IsCreating { get; private set; }

    internal bool TryCreate(NativeMethods.Rect bounds)
    {
        long wideWidth = (long)bounds.Right - bounds.Left, wideHeight = (long)bounds.Bottom - bounds.Top;
        if (wideWidth <= 0 || wideHeight <= 0 || wideWidth > int.MaxValue || wideHeight > int.MaxValue) return false;
        int width = (int)wideWidth, height = (int)wideHeight;
        IsCreating = true;
        try
        {
            _window = NativeMethods.CreateWindowExW(NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow,
                _className, string.Empty, NativeMethods.WsPopup, bounds.Left, bounds.Top, width, height,
                _owner, 0, _instance, 0);
        }
        finally { IsCreating = false; }
        if (_window == 0) return false;

        if (!SetRingRegion(width, height, out _)) { Destroy(); return false; }
        return true;
    }

    internal bool Move(NativeMethods.Rect bounds, out Exception? failure)
    {
        failure = null;
        if (_window == 0) return false;
        long width = (long)bounds.Right - bounds.Left, height = (long)bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue) return false;
        if ((int)width != _regionWidth || (int)height != _regionHeight)
            if (!SetRingRegion((int)width, (int)height, out failure)) return false;
        if (NativeMethods.SetWindowPos(_window, 0, bounds.Left, bounds.Top, (int)width, (int)height,
                NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow | NativeMethods.SwpNoZOrder)) return true;
        failure = new Win32Exception(Marshal.GetLastPInvokeError(), "SetWindowPos failed while moving the resize outline.");
        return false;
    }

    internal nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (message == NativeMethods.WmEraseBkgnd) return 1;
        if (message == NativeMethods.WmNcHitTest) return NativeMethods.HtTransparent;
        if (message != NativeMethods.WmPaint) return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);

        nint dc = NativeMethods.BeginPaint(hwnd, out NativeMethods.PaintStruct paint);
        if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "BeginPaint failed for the resize outline.");
        nint brush = 0;
        Exception? paintError = null;
        try
        {
            brush = NativeMethods.CreateSolidBrush(0x00D77820);
            if (brush == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateSolidBrush failed for the resize outline.");
            if (!NativeMethods.GetClientRect(hwnd, out NativeMethods.Rect client) || NativeMethods.FillRect(dc, in client, brush) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed for the resize outline.");
        }
        catch (Exception error) { paintError = error; }
        finally
        {
            if (brush != 0 && !NativeMethods.DeleteObject(brush))
                paintError = paintError is null ? new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the resize outline brush.") :
                    new AggregateException(paintError, new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the resize outline brush."));
            if (!NativeMethods.EndPaint(hwnd, in paint))
                paintError = paintError is null ? new Win32Exception(Marshal.GetLastPInvokeError(), "EndPaint failed for the resize outline.") :
                    new AggregateException(paintError, new Win32Exception(Marshal.GetLastPInvokeError(), "EndPaint failed for the resize outline."));
        }
        if (paintError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(paintError).Throw();
        return 0;
    }

    internal void Destroy()
    {
        nint window = _window;
        if (window != 0 && !NativeMethods.DestroyWindow(window))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "DestroyWindow failed for the resize outline.");
        _window = 0;
    }

    private bool SetRingRegion(int width, int height, out Exception? failure)
    {
        failure = null;
        nint outer = NativeMethods.CreateRectRgn(0, 0, width, height);
        if (outer == 0)
        {
            failure = new Win32Exception(Marshal.GetLastPInvokeError(), "CreateRectRgn failed for the resize outline.");
            return false;
        }
        nint inner = 0;
        try
        {
            inner = NativeMethods.CreateRectRgn(Border, Border, Math.Max(Border, width - Border), Math.Max(Border, height - Border));
            if (inner == 0)
            {
                failure = new Win32Exception(Marshal.GetLastPInvokeError(), "CreateRectRgn failed for the resize outline interior.");
                return false;
            }
            if (NativeMethods.CombineRgn(outer, outer, inner, NativeMethods.RgnDiff) == 0)
            {
                failure = new Win32Exception(Marshal.GetLastPInvokeError(), "CombineRgn failed for the resize outline.");
                return false;
            }
            if (NativeMethods.SetWindowRgn(_window, outer, false) == 0)
            {
                failure = new Win32Exception(Marshal.GetLastPInvokeError(), "SetWindowRgn failed for the resize outline.");
                return false;
            }
            outer = 0; // SetWindowRgn owns the region only on success.
            _regionWidth = width;
            _regionHeight = height;
            return true;
        }
        finally
        {
            if (inner != 0) NativeMethods.DeleteObject(inner);
            if (outer != 0) NativeMethods.DeleteObject(outer);
        }
    }
}
