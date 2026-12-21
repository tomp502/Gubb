using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Hosting.Win32;
using Gubb.Platform.Win32;

internal sealed class ClientPixelSnapshot
{
    private readonly uint[] _colorRefs;

    private ClientPixelSnapshot(int width, int height, uint dpi, uint[] colorRefs)
    {
        Width = width;
        Height = height;
        Dpi = dpi == 0 ? 96 : dpi;
        _colorRefs = colorRefs;
    }

    internal int Width { get; }
    internal int Height { get; }
    internal uint Dpi { get; }

    internal uint ColorRefAt(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "The pixel is outside the captured client area.");
        }

        return _colorRefs[y * Width + x];
    }

    internal static ClientPixelSnapshot Capture(nint window)
    {
        if (!NativeMethods.GetClientRect(window, out NativeMethods.Rect client))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClientRect failed while capturing the HWND client.");
        }

        int width = client.Right - client.Left;
        int height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("The HWND has no drawable client pixels.");
        }

        using var surface = new Win32ShellIcon.DibSurface(width, height, 0);
        if (!surface.IsValid)
        {
            throw new InvalidOperationException("A DIB surface could not be created while capturing the HWND client.");
        }

        nint dc = NativeMethods.GetDC(window);
        if (dc == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC failed while capturing the HWND client.");
        }

        try
        {
            if (!NativeMethods.BitBlt(surface.Dc, 0, 0, width, height, dc, 0, 0, NativeMethods.SrcCopy))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while capturing the HWND client.");
            }

            if (!NativeMethods.GdiFlush())
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed after capturing the HWND client.");
            }

            ReadOnlySpan<uint> rgbPixels = MemoryMarshal.Cast<byte, uint>(surface.Pixels);
            uint[] colorRefs = new uint[rgbPixels.Length];
            for (int pixel = 0; pixel < rgbPixels.Length; pixel++)
            {
                uint rgb = rgbPixels[pixel] & 0x00FFFFFF;
                // DIB pixels are 0x00RRGGBB; COLORREF uses 0x00BBGGRR.
                colorRefs[pixel] = ((rgb & 0x000000FF) << 16) |
                    (rgb & 0x0000FF00) |
                    ((rgb & 0x00FF0000) >> 16);
            }

            return new ClientPixelSnapshot(width, height, NativeMethods.GetDpiForWindow(window), colorRefs);
        }
        finally
        {
            if (NativeMethods.ReleaseDC(window, dc) != 1)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ReleaseDC failed after capturing the HWND client.");
            }
        }
    }
}
