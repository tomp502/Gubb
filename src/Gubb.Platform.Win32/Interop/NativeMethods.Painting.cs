using System.Runtime.InteropServices;

namespace Gubb.Platform.Win32;

internal static partial class NativeMethods
{
    internal const int BlackBrush = 4;
    internal const int HollowBrush = 5;
    internal const int NullPen = 8;
    internal const int PsSolid = 0;
    internal const int Transparent = 1;
    internal const uint SrcCopy = 0x00CC0020;
    internal const uint DibRgbColors = 0;
    internal const int RgnAnd = 1;

    internal const uint SpiGetNonClientMetrics = 0x0029;
    internal const uint DtTop = 0x00000000;
    internal const uint DtLeft = 0x00000000;
    internal const uint DtVCenter = 0x00000004;
    internal const uint DtSingleLine = 0x00000020;
    internal const uint DtNoPrefix = 0x00000800;
    internal const uint DtCalcRect = 0x00000400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct LogFont
    {
        internal int Height;
        internal int Width;
        internal int Escapement;
        internal int Orientation;
        internal int Weight;
        internal byte Italic;
        internal byte Underline;
        internal byte StrikeOut;
        internal byte CharacterSet;
        internal byte OutPrecision;
        internal byte ClipPrecision;
        internal byte Quality;
        internal byte PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string FaceName;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate int EnumFontFamExProc(ref LogFont logFont, nint textMetric, uint fontType, nint parameter);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NonClientMetrics
    {
        internal uint Size;
        internal int BorderWidth;
        internal int ScrollWidth;
        internal int ScrollHeight;
        internal int CaptionWidth;
        internal int CaptionHeight;
        internal LogFont CaptionFont;
        internal int SmallCaptionWidth;
        internal int SmallCaptionHeight;
        internal LogFont SmallCaptionFont;
        internal int MenuWidth;
        internal int MenuHeight;
        internal LogFont MenuFont;
        internal LogFont StatusFont;
        internal LogFont MessageFont;
        internal int PaddedBorderWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaintStruct
    {
        internal nint DeviceContext;
        [MarshalAs(UnmanagedType.Bool)] internal bool Erase;
        internal Rect Paint;
        [MarshalAs(UnmanagedType.Bool)] internal bool Restore;
        [MarshalAs(UnmanagedType.Bool)] internal bool IncrementalUpdate;
        internal uint Reserved0;
        internal uint Reserved1;
        internal uint Reserved2;
        internal uint Reserved3;
        internal uint Reserved4;
        internal uint Reserved5;
        internal uint Reserved6;
        internal uint Reserved7;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BlendFunction
    {
        internal byte Operation;
        internal byte Flags;
        internal byte SourceConstantAlpha;
        internal byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapInfoHeader
    {
        internal uint Size;
        internal int Width;
        internal int Height;
        internal ushort Planes;
        internal ushort BitCount;
        internal uint Compression;
        internal uint SizeImage;
        internal int XPelsPerMeter;
        internal int YPelsPerMeter;
        internal uint ClrUsed;
        internal uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Colors; }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint BeginPaint(nint window, out PaintStruct paint);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateCompatibleDC(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteDC(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern uint SetDIBitsToDevice(nint deviceContext, int xDestination, int yDestination,
        uint destinationWidth, uint destinationHeight, int xSource, int ySource, uint startScan,
        uint scanLines, nint bits, in BitmapInfo bitmapInfo, uint usage);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SystemParametersInfoW(uint action, uint parameter, ref NonClientMetrics metrics, uint update);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoForDpi", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SystemParametersInfoForDpi(uint action, uint parameter, ref NonClientMetrics metrics, uint update, uint dpi);

    [DllImport("user32.dll", EntryPoint = "DrawTextW", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int DrawTextW(nint deviceContext, string text, int count, ref Rect rect, uint format);

    [DllImport("gdi32.dll", EntryPoint = "CreateFontIndirectW", SetLastError = true)]
    internal static extern nint CreateFontIndirectW(ref LogFont font);

    [DllImport("gdi32.dll", EntryPoint = "EnumFontFamiliesExW", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int EnumFontFamiliesExW(nint deviceContext, ref LogFont logFont,
        EnumFontFamExProc callback, nint parameter, uint flags);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint SelectObject(nint deviceContext, nint obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern uint SetTextColor(nint deviceContext, uint color);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int SetBkMode(nint deviceContext, int mode);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EndPaint(nint window, in PaintStruct paint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool InvalidateRect(nint window, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint GetStockObject(int objectIndex);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int FillRect(nint deviceContext, in Rect rect, nint brush);

    [DllImport("gdi32.dll")]
    internal static extern int SaveDC(nint deviceContext);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RestoreDC(nint deviceContext, int savedState);

    [DllImport("gdi32.dll")]
    internal static extern int IntersectClipRect(nint deviceContext, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int GetClipBox(nint deviceContext, out Rect bounds);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetViewportOrgEx(nint deviceContext, int x, int y, nint previousPoint);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int ExtSelectClipRgn(nint deviceContext, nint region, int mode);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateSolidBrush(uint colour);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreatePen(int style, int width, uint colour);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RoundRect(nint deviceContext, int left, int top, int right, int bottom,
        int ellipseWidth, int ellipseHeight);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int CombineRgn(nint destination, nint source1, nint source2, int mode);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FillRgn(nint deviceContext, nint region, nint brush);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GdiFlush();

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern nint CreateDIBSection(nint deviceContext, in BitmapInfo bitmapInfo, uint usage,
        out nint bits, nint section, uint offset);

    [DllImport("msimg32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AlphaBlend(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, BlendFunction blendFunction);
}
