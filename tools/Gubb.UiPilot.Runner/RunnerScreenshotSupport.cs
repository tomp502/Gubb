using Gubb.UiPilot;
using System.Diagnostics;

internal static class RunnerScreenshotSupport
{
    internal static async Task<(GubbTestWindowGeometry Geometry, GubbTestScreenshot Screenshot)> CaptureStableAsync(
        GubbTestWindow window, CancellationToken token)
    {
        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The authenticated window content offset was not available.");
        var captured = await CaptureCurrentClientAsync(window, token);
        GubbTestWindowGeometry geometry = captured.Geometry;
        if (content.Id != geometry.Id || content.Handle != geometry.Handle || content.Host != geometry.Host ||
            content.Renderer != geometry.Renderer || content.Frame != geometry.Frame || content.Scale != geometry.Scale ||
            content.ContentWidth != geometry.ContentWidth || content.ContentHeight != geometry.ContentHeight ||
            content.PixelWidth != geometry.PixelWidth || content.PixelHeight != geometry.PixelHeight)
            throw new InvalidOperationException("The authenticated screenshot content offset belongs to a different window geometry.");

        return captured;
    }

    internal static async Task<(GubbTestWindowGeometry Geometry, GubbTestScreenshot Screenshot)> CaptureCurrentClientAsync(
        GubbTestWindow window, CancellationToken token)
    {
        GubbTestWindowGeometry before = await window.ReadGeometryAsync(token);
        GubbTestScreenshot screenshot = await window.CaptureScreenshotAsync(token);
        GubbTestWindowGeometry after = await window.ReadGeometryAsync(token);

        if (!SameClientGeometry(before, after))
            throw new InvalidOperationException("The authenticated window geometry changed during screenshot capture.");

        screenshot = CropVerifiedNativeWin32Client(before, screenshot);
        if (screenshot.Width != before.PixelWidth || screenshot.Height != before.PixelHeight ||
            screenshot.Pixels.Length != checked(screenshot.Width * screenshot.Height * 4))
            throw new InvalidDataException("The authenticated screenshot did not match the current client pixel geometry.");
        if (!double.IsFinite(before.Scale) || before.Scale <= 0)
            throw new InvalidDataException("The authenticated window reported an invalid logical-to-pixel scale.");

        return (before, screenshot);
    }

    private static GubbTestScreenshot CropVerifiedNativeWin32Client(GubbTestWindowGeometry geometry,
        GubbTestScreenshot screenshot)
    {
        if (screenshot.Width == geometry.PixelWidth && screenshot.Height == geometry.PixelHeight)
            return screenshot;
        if (geometry.Host != "Win32" || !string.Equals(geometry.Frame, "Native", StringComparison.OrdinalIgnoreCase) ||
            screenshot.Width < geometry.PixelWidth || screenshot.Height < geometry.PixelHeight)
            return screenshot;
        if (screenshot.Pixels.Length != checked(screenshot.Width * screenshot.Height * 4) ||
            screenshot.ClientLeft < 0 || screenshot.ClientTop < 0 ||
            screenshot.ClientLeft > screenshot.Width - geometry.PixelWidth ||
            screenshot.ClientTop > screenshot.Height - geometry.PixelHeight)
            throw new InvalidDataException("The verified Win32 client rectangle fell outside its captured native frame.");

        int rowBytes = checked(geometry.PixelWidth * 4);
        byte[] clientPixels = new byte[checked(rowBytes * geometry.PixelHeight)];
        for (int y = 0; y < geometry.PixelHeight; y++)
        {
            int sourceOffset = checked(((screenshot.ClientTop + y) * screenshot.Width + screenshot.ClientLeft) * 4);
            Buffer.BlockCopy(screenshot.Pixels, sourceOffset, clientPixels, checked(y * rowBytes), rowBytes);
        }

        return new GubbTestScreenshot(geometry.PixelWidth, geometry.PixelHeight, clientPixels,
            screenshot.PremultipliedAlpha, screenshot.RoundedFrameCorners);
    }

    internal static async Task<(GubbTestWindowGeometry Geometry, GubbTestScreenshot Screenshot)> CaptureUntilAsync(
        GubbTestWindow window, GubbTestWindowGeometry expectedGeometry,
        Func<GubbTestWindowGeometry, GubbTestScreenshot, bool> isReady, string operation,
        CancellationToken token)
    {
        TimeSpan limit = TimeSpan.FromSeconds(1);
        long started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < limit)
        {
            token.ThrowIfCancellationRequested();
            var captured = await CaptureStableAsync(window, token);
            if (!SameClientGeometry(expectedGeometry, captured.Geometry))
                throw new InvalidOperationException($"The authenticated client geometry changed while waiting for {operation} pixels.");
            if (isReady(captured.Geometry, captured.Screenshot))
                return captured;

            await Task.Delay(TimeSpan.FromMilliseconds(25), token);
        }

        throw new TimeoutException($"The {operation} pixels did not appear within {limit.TotalMilliseconds:0} ms.");
    }

    internal static bool SameClientGeometry(GubbTestWindowGeometry expected, GubbTestWindowGeometry actual) =>
        expected.Id == actual.Id && expected.Handle == actual.Handle && expected.ProcessId == actual.ProcessId &&
        expected.Host == actual.Host && expected.Renderer == actual.Renderer && expected.Frame == actual.Frame &&
        expected.Scale == actual.Scale && expected.ContentWidth == actual.ContentWidth &&
        expected.ContentHeight == actual.ContentHeight && expected.PixelWidth == actual.PixelWidth &&
        expected.PixelHeight == actual.PixelHeight;

    internal static PixelPatch CapturePatch(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo content, double left, double top, double width, double height)
    {
        // Element bounds use content coordinates; input projects them with (coordinate + ContentX/Y) * Scale.
        int pixelLeft = checked((int)Math.Floor((left + content.ContentX) * geometry.Scale));
        int pixelTop = checked((int)Math.Floor((top + content.ContentY) * geometry.Scale));
        int pixelRight = checked((int)Math.Ceiling((left + width + content.ContentX) * geometry.Scale));
        int pixelBottom = checked((int)Math.Ceiling((top + height + content.ContentY) * geometry.Scale));
        if (pixelLeft < 0 || pixelTop < 0 || pixelRight > screenshot.Width || pixelBottom > screenshot.Height ||
            pixelRight <= pixelLeft || pixelBottom <= pixelTop)
            throw new InvalidDataException("The requested content patch falls outside the authenticated client screenshot.");

        var pixels = new Rgb[pixelRight - pixelLeft, pixelBottom - pixelTop];
        for (int y = pixelTop; y < pixelBottom; y++)
        for (int x = pixelLeft; x < pixelRight; x++)
        {
            int offset = checked((y * screenshot.Width + x) * 4);
            // Win32 supplies ordinary client RGB with an undefined DIB alpha byte; Wayland is premultiplied RGBA.
            if (screenshot.PremultipliedAlpha && screenshot.Pixels[offset + 3] != byte.MaxValue)
                throw new InvalidDataException("The requested screenshot patch includes a non-opaque pixel.");

            pixels[x - pixelLeft, y - pixelTop] = new Rgb(
                screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
        }

        return new PixelPatch(pixels);
    }

    internal sealed class PixelPatch(Rgb[,] pixels)
    {
        private readonly Rgb[,] _pixels = pixels;

        internal int Width => _pixels.GetLength(0);
        internal int Height => _pixels.GetLength(1);
        internal bool IsSolidColour(Rgb expected)
        {
            const int maximumDistanceSquared = 48;
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                if (_pixels[x, y].DistanceSquared(expected) > maximumDistanceSquared)
                    return false;
            }

            return true;
        }

        internal bool TryFindColourBounds(Rgb expected, out int left, out int right)
        {
            left = Width;
            right = -1;
            for (int x = 0; x < Width; x++)
            {
                int matchingPixels = 0;
                for (int y = 0; y < Height; y++)
                    if (_pixels[x, y].DistanceSquared(expected) <= 48) matchingPixels++;

                if (matchingPixels < 2) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }

            return right >= left;
        }

        internal int CountPixels(Func<Rgb, bool> matches)
        {
            ArgumentNullException.ThrowIfNull(matches);
            int count = 0;
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (matches(_pixels[x, y])) count++;

            return count;
        }

        internal bool ContainsVerticalRun(Func<Rgb, bool> matches, int minimumHeight)
        {
            ArgumentNullException.ThrowIfNull(matches);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumHeight);
            for (int x = 0; x < Width; x++)
            {
                int currentHeight = 0;
                for (int y = 0; y < Height; y++)
                {
                    currentHeight = matches(_pixels[x, y]) ? currentHeight + 1 : 0;
                    if (currentHeight >= minimumHeight) return true;
                }
            }

            return false;
        }

        internal int CountChangedPixels(PixelPatch other)
        {
            RequireSameSize(other);
            int changed = 0;
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (_pixels[x, y] != other._pixels[x, y]) changed++;
            return changed;
        }

        internal int CountContrastingPixelsWithinChangedColour(PixelPatch other, Rgb background,
            int inset, out int contrastingColumns, out int contrastingRows)
        {
            RequireSameSize(other);

            int left = Width;
            int top = Height;
            int right = -1;
            int bottom = -1;
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                if (_pixels[x, y] != background || _pixels[x, y] == other._pixels[x, y])
                    continue;

                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }

            left += inset;
            top += inset;
            right -= inset;
            bottom -= inset;

            int contrasting = 0;
            HashSet<int> columns = [];
            HashSet<int> rows = [];
            for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                Rgb pixel = _pixels[x, y];
                if (pixel != other._pixels[x, y] && pixel.DistanceSquared(background) >= 900)
                {
                    contrasting++;
                    columns.Add(x);
                    rows.Add(y);
                }
            }

            contrastingColumns = columns.Count;
            contrastingRows = rows.Count;
            return contrasting;
        }

        internal (Rgb Colour, int Count) MostCommonChangedColour(PixelPatch other)
        {
            RequireSameSize(other);
            Dictionary<Rgb, int> counts = [];
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                Rgb pixel = _pixels[x, y];
                if (pixel != other._pixels[x, y])
                    counts[pixel] = counts.GetValueOrDefault(pixel) + 1;
            }

            if (counts.Count == 0)
                return (default, 0);

            KeyValuePair<Rgb, int> mostCommon = counts.MaxBy(pair => pair.Value);
            return (mostCommon.Key, mostCommon.Value);
        }

        private void RequireSameSize(PixelPatch other)
        {
            if (Width != other.Width || Height != other.Height)
                throw new InvalidOperationException("The compared screenshot patches do not have matching dimensions.");
        }
    }

    internal readonly record struct Rgb(byte Red, byte Green, byte Blue)
    {
        internal int DistanceSquared(Rgb other)
        {
            int red = Red - other.Red;
            int green = Green - other.Green;
            int blue = Blue - other.Blue;
            return red * red + green * green + blue * blue;
        }
    }
}
