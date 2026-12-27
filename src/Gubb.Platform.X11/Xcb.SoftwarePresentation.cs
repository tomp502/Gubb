using System.Runtime.InteropServices;

namespace Gubb.Platform.X11;

internal static unsafe partial class Xcb
{
    internal readonly record struct SoftwareImageFormat(byte Depth, byte BitsPerPixel, byte ScanlinePad);

    internal static SoftwareImageFormat GetSoftwareImageFormat(nint connection, int screenNumber,
        uint expectedRootVisual)
    {
        nint setup = xcb_get_setup(connection);
        Iterator roots = xcb_setup_roots_iterator(setup);
        for (int index = 0; index < screenNumber && roots.Remaining > 0; index++)
            xcb_screen_next(ref roots);

        if (roots.Remaining == 0 || roots.Data == 0)
            throw new InvalidOperationException("X11 did not provide the selected screen for software presentation.");

        Screen screen = Marshal.PtrToStructure<Screen>(roots.Data);
        if (screen.RootVisual != expectedRootVisual)
            throw new InvalidOperationException("The software target visual does not match its X11 root screen.");

        uint redMask = 0;
        uint greenMask = 0;
        uint blueMask = 0;
        Iterator depths = xcb_screen_allowed_depths_iterator(roots.Data);
        while (depths.Remaining > 0 && depths.Data != 0)
        {
            DepthInfo depth = Marshal.PtrToStructure<DepthInfo>(depths.Data);
            if (depth.Depth == screen.RootDepth)
            {
                Iterator visuals = xcb_depth_visuals_iterator(depths.Data);
                while (visuals.Remaining > 0 && visuals.Data != 0)
                {
                    VisualType visual = Marshal.PtrToStructure<VisualType>(visuals.Data);
                    if (visual.VisualId == screen.RootVisual)
                    {
                        redMask = visual.RedMask;
                        greenMask = visual.GreenMask;
                        blueMask = visual.BlueMask;
                        break;
                    }
                    xcb_visualtype_next(ref visuals);
                }
                break;
            }
            xcb_depth_next(ref depths);
        }

        byte bitsPerPixel = 0;
        byte scanlinePad = 0;
        Iterator formats = xcb_setup_pixmap_formats_iterator(setup);
        while (formats.Remaining > 0 && formats.Data != 0)
        {
            PixmapFormat format = Marshal.PtrToStructure<PixmapFormat>(formats.Data);
            if (format.Depth == screen.RootDepth)
            {
                bitsPerPixel = format.BitsPerPixel;
                scanlinePad = format.ScanlinePad;
                break;
            }
            xcb_format_next(ref formats);
        }

        byte imageByteOrder = Marshal.ReadByte(setup, 30);
        if (redMask != 0x00ff0000 || greenMask != 0x0000ff00 || blueMask != 0x000000ff ||
            bitsPerPixel != 32 || scanlinePad != 32 || imageByteOrder != 0)
        {
            throw new PlatformNotSupportedException(
                "X11 software presentation requires a little-endian 32-bit root visual with BGRA-compatible channel masks.");
        }

        return new SoftwareImageFormat(screen.RootDepth, bitsPerPixel, scanlinePad);
    }

    internal static void Present(nint connection, uint window, uint graphicsContext,
        SoftwareImageFormat format, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (width <= 0 || width > ushort.MaxValue || height <= 0 || height > short.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "X11 image dimensions exceed supported request coordinates.");

        int bytesPerPixel = format.BitsPerPixel / 8;
        int rowBytes = checked(width * bytesPerPixel);
        if (pixels.Length != checked(rowBytes * height))
            throw new ArgumentException("The software frame length does not match the X11 image dimensions.", nameof(pixels));

        ulong maximumRequestBytes = checked((ulong)xcb_get_maximum_request_length(connection) * 4);
        const ulong requestHeaderBytes = 32;
        if (maximumRequestBytes <= requestHeaderBytes)
            throw new InvalidOperationException("The X11 server maximum request length is too small for image data.");

        ulong maximumPayloadBytes = maximumRequestBytes - requestHeaderBytes;
        int rowsPerRequest = checked((int)Math.Min((ulong)height, maximumPayloadBytes / (uint)rowBytes));
        if (rowsPerRequest < 1)
            throw new InvalidOperationException("One software image row exceeds the X11 server maximum request length.");

        fixed (byte* pixelsPointer = pixels)
        {
            for (int firstRow = 0; firstRow < height; firstRow += rowsPerRequest)
            {
                int rowCount = Math.Min(rowsPerRequest, height - firstRow);
                uint dataBytes = checked((uint)(rowBytes * rowCount));
                uint sequence = xcb_put_image_checked(connection, 2, window, graphicsContext,
                    checked((ushort)width), checked((ushort)rowCount), 0, checked((short)firstRow), 0,
                    format.Depth, dataBytes, pixelsPointer + checked(firstRow * rowBytes));
                Check(connection, sequence, "present software frame");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DepthInfo
    {
        internal byte Depth;
        internal byte Pad;
        internal ushort VisualsLength;
        internal uint Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VisualType
    {
        internal uint VisualId;
        internal byte Class;
        internal byte BitsPerRgb;
        internal ushort ColormapEntries;
        internal uint RedMask;
        internal uint GreenMask;
        internal uint BlueMask;
        internal uint Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixmapFormat
    {
        internal byte Depth;
        internal byte BitsPerPixel;
        internal byte ScanlinePad;
        internal uint Padding;
    }

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern Iterator xcb_screen_allowed_depths_iterator(nint screen);

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void xcb_depth_next(ref Iterator iterator);

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern Iterator xcb_depth_visuals_iterator(nint depth);

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void xcb_visualtype_next(ref Iterator iterator);

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern Iterator xcb_setup_pixmap_formats_iterator(nint setup);

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void xcb_format_next(ref Iterator iterator);

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint xcb_get_maximum_request_length(nint connection);
}
