using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Gubb.UiPilot;

internal static partial class Win32TestDesktop
{
    private const int MaximumScreenshotBytes = 64 * 1024 * 1024;
    private const int MonitorDefaultToNull = 0;
    private const int WindowPrevious = 3;
    private const int WindowCloakedAttribute = 14;
    private const int WindowExtendedFrameBoundsAttribute = 9;
    private const uint DibRgbColors = 0;
    private const uint BitmapRgb = 0;
    private const uint SourceCopy = 0x00CC0020;
    private const uint CaptureLayeredWindows = 0x40000000;
    private static readonly nint GdiError = new(-1);

    internal static GubbTestScreenshot CaptureScreenshot(nint window, uint processId,
        int expectedClientWidth, int expectedClientHeight, double expectedScale)
    {
        using var dpi = new PhysicalCoordinates();
        CaptureTargetState allocationState = ReadCaptureTargetState(window, processId,
            expectedClientWidth, expectedClientHeight, expectedScale);
        long frameWidth = (long)allocationState.Frame.Right - allocationState.Frame.Left;
        long frameHeight = (long)allocationState.Frame.Bottom - allocationState.Frame.Top;
        ValidatePixelDimensions(frameWidth, frameHeight);
        int width = checked((int)frameWidth);
        int height = checked((int)frameHeight);
        int clientLeft = checked(allocationState.ClientOrigin.X - allocationState.Frame.Left);
        int clientTop = checked(allocationState.ClientOrigin.Y - allocationState.Frame.Top);

        nint desktop = GetDC(0);
        if (desktop == 0) throw LastError("Cannot acquire the composed desktop surface for screenshot capture");
        nint memory = 0;
        nint bitmap = 0;
        nint previous = 0;
        nint bits = 0;
        bool selected = false;
        Exception? captureError = null;
        byte[]? pixels = null;
        try
        {
            memory = CreateCompatibleDC(desktop);
            if (memory == 0) throw LastError("Cannot create the screenshot memory DC");

            var information = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BitmapRgb,
                    SizeImage = checked((uint)((long)width * height * 4))
                }
            };
            bitmap = CreateDIBSection(desktop, ref information, DibRgbColors, out bits, 0, 0);
            if (bitmap == 0 || bits == 0) throw LastError("Cannot create the top-down screenshot DIB");
            previous = SelectObject(memory, bitmap);
            if (previous == 0 || previous == GdiError) throw LastError("Cannot select the screenshot DIB into its memory DC");
            selected = true;

            CaptureTargetState before = ReadCaptureTargetState(window, processId,
                expectedClientWidth, expectedClientHeight, expectedScale);
            if (before != allocationState)
                throw new InvalidOperationException("The exact foreground window geometry changed before screenshot capture.");
            VerifyUncoveredFrame(window, before.Frame);
            VerifyForeground(window, processId);

            if (!BitBlt(memory, 0, 0, width, height, desktop, before.Frame.Left, before.Frame.Top,
                    SourceCopy | CaptureLayeredWindows))
                throw LastError("Cannot copy the composed desktop pixels for screenshot capture");
            if (!GdiFlush()) throw LastError("Cannot flush the composed screenshot pixels");

            CaptureTargetState after = ReadCaptureTargetState(window, processId,
                expectedClientWidth, expectedClientHeight, expectedScale);
            if (before != after)
                throw new InvalidOperationException("The exact foreground window, frame bounds, DPI or monitor changed during screenshot capture.");
            VerifyUncoveredFrame(window, after.Frame);
            VerifyForeground(window, processId);

            pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        }
        catch (Exception error)
        {
            captureError = error;
        }

        var cleanupErrors = new List<Exception>();
        bool restored = !selected;
        if (selected)
        {
            nint result = SelectObject(memory, previous);
            restored = result != 0 && result != GdiError;
            if (!restored) cleanupErrors.Add(LastError("Cannot restore the screenshot memory DC's previous bitmap"));
        }

        if (!restored && memory != 0)
        {
            if (!DeleteDC(memory)) cleanupErrors.Add(LastError("Cannot delete the screenshot memory DC"));
            else
            {
                memory = 0;
                if (bitmap != 0)
                {
                    if (!DeleteObject(bitmap)) cleanupErrors.Add(LastError("Cannot delete the screenshot DIB"));
                    else bitmap = 0;
                }
            }
        }
        else
        {
            if (bitmap != 0)
            {
                if (!DeleteObject(bitmap)) cleanupErrors.Add(LastError("Cannot delete the screenshot DIB"));
                else bitmap = 0;
            }
            if (memory != 0)
            {
                if (!DeleteDC(memory)) cleanupErrors.Add(LastError("Cannot delete the screenshot memory DC"));
                else memory = 0;
            }
        }
        if (ReleaseDC(0, desktop) == 0) cleanupErrors.Add(LastError("Cannot release the composed desktop surface"));

        ThrowCaptureOrCleanupErrors(captureError, cleanupErrors);
        if (pixels is null)
            throw new InvalidOperationException("Screenshot capture produced no stable pixel buffer.");
        return new GubbTestScreenshot(width, height, pixels, ClientLeft: clientLeft, ClientTop: clientTop);
    }

    private static CaptureTargetState ReadCaptureTargetState(nint window, uint processId,
        int expectedClientWidth, int expectedClientHeight, double expectedScale)
    {
        VerifyForeground(window, processId);
        WindowGeometry geometry = ReadWindowGeometry(window, processId);
        if (geometry.ClientWidth != expectedClientWidth || geometry.ClientHeight != expectedClientHeight ||
            geometry.Dpi / 96d != expectedScale)
            throw new InvalidOperationException("The current HWND client pixels or DPI do not match the completed host geometry.");

        int cloakResult = DwmGetWindowAttribute(window, WindowCloakedAttribute, out int cloaked, sizeof(int));
        if (cloakResult < 0) throw DwmFailure("Cannot determine whether the screenshot window is cloaked", cloakResult);
        if (cloaked != 0)
            throw new InvalidOperationException("Screenshot capture requires a non-cloaked foreground HWND.");
        int frameResult = DwmGetWindowAttribute(window, WindowExtendedFrameBoundsAttribute, out Rect frame,
            Marshal.SizeOf<Rect>());
        if (frameResult < 0) throw DwmFailure("Cannot read the exact visible DWM frame bounds", frameResult);
        ValidatePixelDimensions((long)frame.Right - frame.Left, (long)frame.Bottom - frame.Top);

        nint monitor = MonitorFromWindow(window, MonitorDefaultToNull);
        var monitorInfo = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref monitorInfo))
            throw LastError("Cannot read the exact monitor containing the screenshot window");
        if (frame.Left < monitorInfo.Monitor.Left || frame.Top < monitorInfo.Monitor.Top ||
            frame.Right > monitorInfo.Monitor.Right || frame.Bottom > monitorInfo.Monitor.Bottom)
            throw new InvalidOperationException("The complete visible DWM frame must fit on one physical monitor.");

        var clientOrigin = new PixelPoint(0, 0);
        if (!ClientToScreen(window, ref clientOrigin))
            throw LastError("Cannot read the exact HWND client origin");
        if (GetForegroundWindow() != window)
            throw new InvalidOperationException("Foreground ownership changed while admitting the screenshot frame.");
        return new CaptureTargetState(geometry, clientOrigin, frame, monitor, monitorInfo.Monitor);
    }

    private static void ValidatePixelDimensions(long width, long height)
    {
        const long maximumBytes = MaximumScreenshotBytes;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue ||
            width > maximumBytes / 4 || height > maximumBytes / 4 || width > maximumBytes / 4 / height)
            throw new InvalidOperationException("The visible DWM frame bounds are empty or exceed the 64 MiB screenshot limit.");
    }

    private static void VerifyUncoveredFrame(nint target, Rect frame)
    {
        var seen = new HashSet<nint> { target };
        nint top = GetTopWindow(0);
        nint current = target;
        for (int count = 0; count < 512; count++)
        {
            current = GetWindow(current, WindowPrevious);
            if (current == 0)
            {
                if (top == target && GetTopWindow(0) == top) return;
                throw new InvalidOperationException("The screenshot Z-order walk ended before the actual top window.");
            }
            if (!seen.Add(current))
                throw new InvalidOperationException("The screenshot Z-order changed while checking for covering windows.");

            if (IsWindowVisible(current) && !IsIconic(current))
            {
                int cloakResult = DwmGetWindowAttribute(current, WindowCloakedAttribute, out int cloaked, sizeof(int));
                if (cloakResult >= 0 && cloaked != 0)
                {
                    // A cloaked window contributes no visible pixels.
                }
                else
                {
                    Rect bounds;
                    int boundsResult = DwmGetWindowAttribute(current, WindowExtendedFrameBoundsAttribute, out bounds,
                        Marshal.SizeOf<Rect>());
                    if (boundsResult < 0 && !GetWindowRect(current, out bounds))
                        throw new InvalidOperationException("A higher Z-order window has unknown bounds; screenshot capture was refused.");
                    if (Intersects(frame, bounds))
                        throw new InvalidOperationException("A visible higher Z-order window intersects the screenshot frame.");
                }
            }

            nint next = GetWindow(current, WindowPrevious);
            if (next == 0)
            {
                if (current != top || GetTopWindow(0) != top)
                    throw new InvalidOperationException("The screenshot Z-order changed during the coverage check.");
                return;
            }
        }
        throw new InvalidOperationException("The screenshot Z-order exceeded its 512-window safety bound.");
    }

    private static bool Intersects(Rect first, Rect second) =>
        first.Left < second.Right && first.Right > second.Left &&
        first.Top < second.Bottom && first.Bottom > second.Top;

    private static InvalidOperationException DwmFailure(string operation, int result) =>
        new($"{operation} (DWM HRESULT 0x{result:X8}).");

    private static void ThrowCaptureOrCleanupErrors(Exception? captureError, List<Exception> cleanupErrors)
    {
        if (captureError is not null)
        {
            if (cleanupErrors.Count == 0) ExceptionDispatchInfo.Capture(captureError).Throw();
            cleanupErrors.Insert(0, captureError);
            throw new AggregateException("Screenshot capture failed and native resources also reported cleanup errors.", cleanupErrors);
        }
        if (cleanupErrors.Count == 1) ExceptionDispatchInfo.Capture(cleanupErrors[0]).Throw();
        if (cleanupErrors.Count > 1)
            throw new AggregateException("Screenshot capture native resources reported cleanup errors.", cleanupErrors);
    }

    private sealed record CaptureTargetState(WindowGeometry Geometry, PixelPoint ClientOrigin, Rect Frame,
        nint Monitor, Rect MonitorBounds);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal BitmapInfoHeader Header;
        internal uint Colour;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, SizeImage;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColoursUsed, ColoursImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetTopWindow(nint window);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfo information, uint usage,
        out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint dc, nint value);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint value);
}
