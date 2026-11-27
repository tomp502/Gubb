using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Hosting.Win32;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal static class LabelRenderingChecks
{
    private const int BlackBrush = 4;
    private const int BitmapWidth = 360;
    private const int BitmapHeight = 100;
    private const uint White = 0x00FFFFFF;

    internal static void Run()
    {
        PixelBounds defaultBounds = Render(new GdiTextOptions("A&B", null, 22, 255, 255, 255), out uint[] defaultPixels);
        PixelBounds plainTextBounds = Render(new GdiTextOptions("AB", null, 22, 255, 255, 255), out _);
        if (defaultBounds.IsEmpty || !defaultPixels.Contains(White) || defaultBounds.Width <= plainTextBounds.Width)
        {
            throw new InvalidOperationException("The default label did not render visible white glyphs with a literal ampersand.");
        }

        PixelBounds coloredBounds = Render(new GdiTextOptions("Color", "Arial", 22, 18, 212, 86), out uint[] coloredPixels);
        if (coloredBounds.IsEmpty || !coloredPixels.Contains(0x0056D412u))
        {
            throw new InvalidOperationException("The configured label color or explicit font family was not applied.");
        }

        PixelBounds small = Render(new GdiTextOptions("Size", null, 12, 255, 255, 255), out _);
        PixelBounds large = Render(new GdiTextOptions("Size", null, 36, 255, 255, 255), out _);
        if (small.IsEmpty || large.Height <= small.Height)
        {
            throw new InvalidOperationException("Increasing the configured label size did not increase its rendered height.");
        }

        PixelBounds clipped = Render(new GdiTextOptions(new string('W', 80), null, 22, 255, 255, 255), out _, 110, 60);
        if (clipped.IsEmpty || clipped.Right >= 110 - 24)
        {
            throw new InvalidOperationException("Label glyphs escaped the client-area clipping bounds.");
        }

        Console.WriteLine("Offscreen label checks passed for literal text, white and configured color, font size, family request, and clipping.");
    }

    private static PixelBounds Render(GdiTextOptions options, out uint[] pixels, int width = BitmapWidth, int height = BitmapHeight)
    {
        nint screenContext = GetDC(0);
        if (screenContext == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC failed in label checks.");
        }

        nint deviceContext = CreateCompatibleDC(screenContext);
        if (deviceContext == 0)
        {
            ReleaseDC(0, screenContext);
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed in label checks.");
        }

        nint bitmap = 0;
        nint previousBitmap = 0;
        try
        {
            bitmap = CreateCompatibleBitmap(screenContext, width, height);
            if (bitmap == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleBitmap failed in label checks.");
            }

            previousBitmap = SelectObject(deviceContext, bitmap);
            if (previousBitmap == 0 || previousBitmap == -1)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed in label checks.");
            }

            var client = new NativeMethods.Rect { Right = width, Bottom = height };
            nint blackBrush = GetStockObject(BlackBrush);
            if (blackBrush == 0 || FillRect(deviceContext, in client, blackBrush) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not clear the label-check bitmap.");
            }

            var textBounds = new NativeMethods.Rect { Left = 24, Top = 24, Right = width - 24, Bottom = height - 24 };
            GdiTextPainter.Draw(deviceContext, in textBounds, 96, options, new GdiFontFamilyResolver(), null);
            GdiFlush();

            pixels = new uint[width * height];
            PixelBounds bounds = PixelBounds.Empty;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    uint color = GetPixel(deviceContext, x, y);
                    if (color == uint.MaxValue)
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetPixel failed in label checks.");
                    }
                    pixels[y * width + x] = color;
                    if (color != 0)
                    {
                        bounds = bounds.Include(x, y);
                    }
                }
            }

            return bounds;
        }
        finally
        {
            if (previousBitmap != 0 && previousBitmap != -1)
            {
                SelectObject(deviceContext, previousBitmap);
            }

            if (bitmap != 0 && !DeleteObject(bitmap))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed in label checks.");
            }

            DeleteDC(deviceContext);
            ReleaseDC(0, screenContext);
        }
    }

    internal readonly record struct PixelBounds(int Left, int Top, int Right, int Bottom)
    {
        internal static PixelBounds Empty => new(0, 0, -1, -1);
        internal bool IsEmpty => Right < Left || Bottom < Top;
        internal int Height => IsEmpty ? 0 : Bottom - Top + 1;
        internal int Width => IsEmpty ? 0 : Right - Left + 1;

        internal PixelBounds Include(int x, int y) => IsEmpty
            ? new PixelBounds(x, y, x, y)
            : new PixelBounds(Math.Min(Left, x), Math.Min(Top, y), Math.Max(Right, x), Math.Max(Bottom, y));
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint deviceContext, nint obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint GetStockObject(int objectIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int FillRect(nint deviceContext, in NativeMethods.Rect rect, nint brush);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern uint GetPixel(nint deviceContext, int x, int y);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint deviceContext);
}
