using System.Buffers.Binary;
using System.IO.Compression;
using Gubb.UiPilot;

internal static class WindowScreenshotCase
{
    internal static async Task<GubbTestReceipt> RunAsync(string executable, string outputPath,
        string[] childArguments, CancellationToken token, bool activate = false)
    {
        if (string.IsNullOrWhiteSpace(executable) || executable.Contains('\0'))
            throw new ArgumentException("--app requires a non-empty executable path.", nameof(executable));
        outputPath = ValidateOutputPath(outputPath);

        GubbTestScreenshot? screenshot = null;
        var options = new GubbTestOptions { Arguments = childArguments };
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            if (activate)
                await app.MainWindow.ActivateMainWindowForScreenshotAsync(caseToken);
            screenshot = await app.MainWindow.CaptureScreenshotAsync(caseToken);
        }, options, token);

        token.ThrowIfCancellationRequested();
        if (screenshot is null)
            throw new InvalidDataException("The authenticated main window did not return screenshot pixels.");
        ValidateReceipt(receipt, screenshot);
        if (receipt.Window?.Host == "Wayland")
            ValidateWaylandSurfaceCorners(screenshot);
        PublishScreenshot(outputPath, screenshot, token);
        return receipt;
    }

    internal static void PublishScreenshot(string outputPath, GubbTestScreenshot screenshot,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(screenshot);
        if (screenshot.Width <= 0 || screenshot.Height <= 0 || screenshot.Pixels is null)
            throw new InvalidDataException("The authenticated window did not return usable screenshot pixels.");
        token.ThrowIfCancellationRequested();

        byte[] png = EncodePng(screenshot);
        token.ThrowIfCancellationRequested();
        Publish(outputPath, png, token);
    }

    internal static string ValidateOutputPath(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath) || outputPath.Contains('\0'))
            throw new ArgumentException("--output requires a non-empty PNG path.", nameof(outputPath));

        outputPath = Path.GetFullPath(outputPath);
        if (!string.Equals(Path.GetExtension(outputPath), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--output must name a .png file.", nameof(outputPath));
        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (outputDirectory is null || !Directory.Exists(outputDirectory))
            throw new DirectoryNotFoundException("The --output parent directory must already exist.");
        if (File.Exists(outputPath) || Directory.Exists(outputPath))
            throw new IOException($"The --output path already exists: {outputPath}");

        return outputPath;
    }

    private static void ValidateWaylandSurfaceCorners(GubbTestScreenshot screenshot)
    {
        int topLeftAlpha = screenshot.Pixels[3];
        int centreOffset = checked(((screenshot.Height / 2) * screenshot.Width + screenshot.Width / 2) * 4);
        int centreAlpha = screenshot.Pixels[centreOffset + 3];
        int expectedCornerAlpha = screenshot.RoundedFrameCorners ? 0 : 255;
        if (topLeftAlpha != expectedCornerAlpha || centreAlpha != 255)
            throw new InvalidDataException($"The Wayland surface alpha was {topLeftAlpha} at the outside corner and {centreAlpha} in the interior; expected {expectedCornerAlpha} and 255 (rounded={screenshot.RoundedFrameCorners}).");
    }

    private static void ValidateReceipt(GubbTestReceipt receipt, GubbTestScreenshot screenshot)
    {
        GubbTestWindowInfo? window = receipt.Window;
        if (receipt.Outcome != "passed" || receipt.Phase != "complete" || receipt.ChildExitCode != 0 ||
            !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0 ||
            receipt.ChildProcessId is not > 0 || window is null ||
            window.Host == "Win32" && window.Handle == 0 ||
            (window.Host is "Wayland" or "X11") && window.Handle != 0 ||
            window.Host is not ("Win32" or "Wayland" or "X11") ||
            window.PixelWidth != screenshot.Width || window.PixelHeight != screenshot.Height ||
            window.Host == "X11" && !HasMatchingX11Window(receipt, screenshot) ||
            window.Host != "X11" && receipt.X11Window is not null ||
            screenshot.Width <= 0 || screenshot.Height <= 0 || screenshot.Pixels is null ||
            receipt.Steps.Any(step => step.AttemptedInputEvents != 0 || step.InsertedInputEvents != 0))
            throw new InvalidDataException("The screenshot run did not finish with the authenticated window, zero input and clean normal close.");
    }

    private static bool HasMatchingX11Window(GubbTestReceipt receipt, GubbTestScreenshot screenshot)
    {
        GubbTestX11WindowInfo? x11 = receipt.X11Window;
        return x11 is { WindowId: > 0 } &&
            x11.WindowWidth == screenshot.Width && x11.WindowHeight == screenshot.Height &&
            x11.DisplayWidth > 0 && x11.DisplayHeight > 0 &&
            x11.WindowRootX >= 0 && x11.WindowRootY >= 0 &&
            (long)x11.WindowRootX + x11.WindowWidth <= x11.DisplayWidth &&
            (long)x11.WindowRootY + x11.WindowHeight <= x11.DisplayHeight;
    }

    private static byte[] EncodePng(GubbTestScreenshot screenshot)
    {
        int rowBytes = checked(screenshot.Width * 4);
        int expectedLength = checked(rowBytes * screenshot.Height);
        if (screenshot.Pixels.Length != expectedLength)
            throw new InvalidDataException("The captured BGRA pixel buffer does not match its dimensions.");

        using var compressedRows = new MemoryStream();
        using (var zlib = new ZLibStream(compressedRows, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[checked(rowBytes + 1)];
            for (int y = 0; y < screenshot.Height; y++)
            {
                row[0] = 0;
                int sourceOffset = checked(y * rowBytes);
                for (int x = 0; x < screenshot.Width; x++)
                {
                    int source = sourceOffset + x * 4;
                    int destination = 1 + x * 4;
                    byte alpha = screenshot.PremultipliedAlpha ? screenshot.Pixels[source + 3] : byte.MaxValue;
                    row[destination] = Unpremultiply(screenshot.Pixels[source + 2], alpha);
                    row[destination + 1] = Unpremultiply(screenshot.Pixels[source + 1], alpha);
                    row[destination + 2] = Unpremultiply(screenshot.Pixels[source], alpha);
                    row[destination + 3] = alpha;
                }

                zlib.Write(row);
            }
        }

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)screenshot.Width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)screenshot.Height);
        header[8] = 8;
        header[9] = 6;
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressedRows.GetBuffer().AsSpan(0, checked((int)compressedRows.Length)));
        WriteChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }

    private static byte Unpremultiply(byte colour, byte alpha)
    {
        if (alpha == 0)
            return 0;
        if (alpha == byte.MaxValue)
            return colour;

        int straight = (colour * byte.MaxValue + alpha / 2) / alpha;
        return (byte)Math.Min(straight, byte.MaxValue);
    }

    private static void WriteChunk(Stream destination, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> integer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(integer, checked((uint)data.Length));
        destination.Write(integer);
        destination.Write(type);
        destination.Write(data);

        uint crc = uint.MaxValue;
        foreach (byte value in type)
            crc = UpdateCrc(crc, value);
        foreach (byte value in data)
            crc = UpdateCrc(crc, value);

        BinaryPrimitives.WriteUInt32BigEndian(integer, ~crc);
        destination.Write(integer);
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++)
            crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320;
        return crc;
    }

    private static void Publish(string outputPath, byte[] png, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(outputPath)!;
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        bool ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(png);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputPath, overwrite: false);
            ownsTemporary = false;
        }
        catch (Exception error)
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception cleanupError) { error.Data["Gubb.UiPilot.Runner.TemporaryFileCleanup"] = cleanupError.Message; }
            }
            throw;
        }
    }
}
