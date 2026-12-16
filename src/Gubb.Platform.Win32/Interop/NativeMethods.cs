using System.Runtime.InteropServices;

namespace Gubb.Platform.Win32;

internal static partial class NativeMethods
{
    internal const uint CsVRedraw = 0x0001;
    internal const uint CsHRedraw = 0x0002;
    internal const uint WsOverlappedWindow = 0x00CF0000;
    internal const uint WsMaximizeBox = 0x00010000;
    internal const uint WsMinimizeBox = 0x00020000;
    internal const uint WsExToolWindow = 0x00000080;
    internal const uint WsExNoActivate = 0x08000000;
    internal const uint WsPopup = 0x80000000;
    internal const uint WsVisible = 0x10000000;
    internal const uint SwpNoActivate = 0x0010;
    internal const uint SwpNoZOrder = 0x0004;
    internal const uint SwpShowWindow = 0x0040;
    internal const int HtTransparent = -1;
    internal const int RgnDiff = 4;
    internal const int SwHide = 0;
    internal const int SwShow = 5;
    internal const int SwRestore = 9;
    internal const int SwMaximize = 3;
    internal const int MonitorDefaultToNearest = 2;
    internal const uint TmeLeave = 0x00000002;
    internal const uint TmeNonClient = 0x00000010;
    internal const int HtClient = 1, HtCaption = 2, HtMinButton = 8, HtMaxButton = 9, HtClose = 20;
    internal const int HtLeft = 10, HtRight = 11, HtTop = 12, HtTopLeft = 13, HtTopRight = 14,
        HtBottom = 15, HtBottomLeft = 16, HtBottomRight = 17;
    internal const int SmCxDoubleClick = 36;
    internal const int SmCyDoubleClick = 37;

    internal const uint WmSize = 0x0005;
    internal const uint WmClose = 0x0010;
    internal const uint WmDestroy = 0x0002;
    internal const uint WmPaint = 0x000F;
    internal const uint WmKeyDown = 0x0100;
    internal const uint WmKeyUp = 0x0101;
    internal const uint WmSysKeyDown = 0x0104;
    internal const uint WmSysKeyUp = 0x0105;
    internal const uint VkPrior = 0x21;
    internal const uint VkNext = 0x22;
    internal const uint WmContextMenu = 0x007B;
    internal const uint WmActivate = 0x0006;
    internal const uint WmKillFocus = 0x0008;
    internal const uint WmSetFocus = 0x0007;
    internal const uint WmMouseActivate = 0x0021;
    internal const uint WmChar = 0x0102;
    internal const uint WmDeadChar = 0x0103;
    internal const uint WmSysChar = 0x0106;
    internal const uint WmSysDeadChar = 0x0107;
    internal const uint WmUniChar = 0x0109;
    internal const uint WmMouseWheel = 0x020A;
    internal const uint WmMouseHWheel = 0x020E;
    internal const uint WmCancelMode = 0x001F;
    internal const uint WmMouseMove = 0x0200;
    internal const uint WmMouseLeave = 0x02A3;
    internal const uint WmLeftButtonDown = 0x0201;
    internal const uint WmLeftButtonUp = 0x0202;
    internal const uint WmDropFiles = 0x0233;
    internal const uint WmRightButtonDown = 0x0204;
    internal const uint WmRightButtonUp = 0x0205;
    internal const uint WmMiddleButtonDown = 0x0207;
    internal const uint WmMiddleButtonUp = 0x0208;
    internal const uint WmMiddleButtonDoubleClick = 0x0209;
    internal const uint WmCaptureChanged = 0x0215;
    internal const uint WmEraseBkgnd = 0x0014;
    internal const uint WmQuit = 0x0012;
    internal const uint WmDpiChanged = 0x02E0;
    internal const uint WmSysColorChange = 0x0015;
    internal const uint WmSettingChange = 0x001A;
    internal const uint WmThemeChanged = 0x031A;
    internal const uint WmTimer = 0x0113;
    internal const uint WmEnterSizeMove = 0x0231;
    internal const uint WmExitSizeMove = 0x0232;
    internal const uint WmNcCalcSize = 0x0083;
    internal const uint WmNcPaint = 0x0085;
    internal const uint WmNcActivate = 0x0086;
    internal const uint WmGetMinMaxInfo = 0x0024;
    internal const uint WmNcHitTest = 0x0084;
    internal const uint WmNcMouseMove = 0x00A0;
    internal const uint WmNcMouseLeave = 0x02A2;
    internal const uint WmNcLeftButtonDown = 0x00A1;
    internal const uint WmNcLeftButtonUp = 0x00A2;
    internal const uint WmNcLeftButtonDoubleClick = 0x00A3;
    internal const uint WmNcRightButtonDown = 0x00A4;
    internal const uint WmNcRightButtonUp = 0x00A5;
    internal const uint WmSysCommand = 0x0112;
    internal const nuint ScMinimize = 0xF020;
    internal const nuint ScMaximize = 0xF030;
    internal const nuint ScClose = 0xF060;
    internal const nuint ScRestore = 0xF120;
    internal const nuint VkSpace = 0x20;
    internal const nuint VkBack = 0x08;
    internal const nuint VkTab = 0x09;
    internal const nuint VkReturn = 0x0D;
    internal const nuint VkF10 = 0x79;
    internal const nuint VkF4 = 0x73;
    internal const nuint VkLeft = 0x25;
    internal const nuint VkUp = 0x26;
    internal const nuint VkRight = 0x27;
    internal const nuint VkDown = 0x28;
    internal const nuint VkHome = 0x24;
    internal const nuint VkEnd = 0x23;
    internal const nuint VkDelete = 0x2E;
    internal const nuint VkA = 0x41;
    internal const nuint VkC = 0x43;
    internal const nuint VkF = 0x46;
    internal const nuint VkS = 0x53;
    internal const nuint VkV = 0x56;
    internal const nuint VkX = 0x58;
    internal const nuint VkY = 0x59;
    internal const nuint VkZ = 0x5A;
    internal const nuint VkEscape = 0x1B;
    internal const nuint VkM = 0x4D;
    internal const uint PmRemove = 0x0001;
    internal const uint QsAllInput = 0x04FF;
    internal const uint MwmoInputAvailable = 0x0004;
    internal const uint WaitFailed = 0xFFFFFFFF;
    internal const int VkControl = 0x11;
    internal const int VkShift = 0x10;
    internal const int VkMenu = 0x12;
    internal const int VkLWin = 0x5B;
    internal const int VkRWin = 0x5C;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WindowClassEx
    {
        internal uint Size;
        internal uint Style;
        internal WindowProcedure WindowProcedure;
        internal int ClassExtra;
        internal int WindowExtra;
        internal nint Instance;
        internal nint Icon;
        internal nint Cursor;
        internal nint BackgroundBrush;
        internal string? MenuName;
        internal string ClassName;
        internal nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MinMaxInfo
    {
        internal Point Reserved;
        internal Point MaxSize;
        internal Point MaxPosition;
        internal Point MinTrackSize;
        internal Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        internal uint Size;
        internal Rect Monitor;
        internal Rect Work;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TrackMouseEventData
    {
        internal uint Size;
        internal uint Flags;
        internal nint Window;
        internal uint HoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Message
    {
        internal nint Window;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal Point Point;
        internal uint Private;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nuint SetTimer(nint window, nuint timerId, uint milliseconds, nint callback);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool KillTimer(nint window, nuint timerId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern ushort RegisterClassExW(ref WindowClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint LoadCursorW(nint instance, nint cursorName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterClassW(string className, nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowExW(uint extendedStyle, string className, string windowName,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enabled);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UpdateWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int GetMessageW(out Message message, nint window, uint minimum, uint maximum);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint milliseconds, uint wakeMask, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PeekMessageW(out Message message, nint window, uint minimum, uint maximum, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint DispatchMessageW(ref Message message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint DefWindowProcW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    internal static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowTextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowTextW(nint window, string text);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ScreenToClient(nint window, ref Point point);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint MonitorFromWindow(nint window, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint MonitorFromRect(ref Rect rect, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowArranged(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TrackMouseEvent(ref TrackMouseEventData data);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AdjustWindowRectExForDpi(ref Rect rect, uint style,
        [MarshalAs(UnmanagedType.Bool)] bool hasMenu, uint extendedStyle, uint dpi);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    internal static extern int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint valueSize);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern int GetMessageTime();

    [DllImport("user32.dll")]
    internal static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    internal static extern nint SetCapture(nint window);

    [DllImport("user32.dll")]
    internal static extern nint SetFocus(nint window);

    [DllImport("user32.dll")]
    internal static extern nint GetFocus();

    [DllImport("user32.dll")]
    internal static extern short GetKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetKeyboardState([Out] byte[] keyState);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int ToUnicodeEx(uint virtualKey, uint scanCode, [In] byte[] keyState,
        [Out] char[] buffer, int bufferLength, uint flags, nint keyboardLayout);

    [DllImport("user32.dll")]
    internal static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll")]
    internal static extern nint GetCapture();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ReleaseCapture();
}
