using System.Runtime.InteropServices;
using Gubb.UiPilot;
using SkiaSharp;

internal static class WindowScreenshotCase
{
    internal static async Task<GubbTestReceipt> RunAsync(string executable, string outputPath,
        string[] childArguments, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(executable) || executable.Contains('\0'))
            throw new ArgumentException("--app requires a non-empty executable path.", nameof(executable));
        outputPath = ValidateOutputPath(outputPath);

        GubbTestScreenshot? screenshot = null;
        var options = new GubbTestOptions { Arguments = childArguments };
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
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
            window.Host == "Wayland" && window.Handle != 0 ||
            window.Host is not ("Win32" or "Wayland") ||
            screenshot.Width <= 0 || screenshot.Height <= 0 || screenshot.Pixels is null ||
            receipt.Steps.Any(step => step.AttemptedInputEvents != 0 || step.InsertedInputEvents != 0))
            throw new InvalidDataException("The screenshot run did not finish with the authenticated window, zero input and clean normal close.");
    }

    private static byte[] EncodePng(GubbTestScreenshot screenshot)
    {
        int rowBytes = checked(screenshot.Width * 4);
        int expectedLength = checked(rowBytes * screenshot.Height);
        if (screenshot.Pixels.Length != expectedLength)
            throw new InvalidDataException("The captured BGRA pixel buffer does not match its dimensions.");

        SKAlphaType alpha = screenshot.PremultipliedAlpha ? SKAlphaType.Premul : SKAlphaType.Opaque;
        var info = new SKImageInfo(screenshot.Width, screenshot.Height, SKColorType.Bgra8888, alpha);
        using var bitmap = new SKBitmap(info);
        IntPtr destination = bitmap.GetPixels();
        if (destination == IntPtr.Zero || bitmap.RowBytes < rowBytes)
            throw new InvalidDataException("Skia could not provide storage for the captured window pixels.");
        for (int y = 0; y < screenshot.Height; y++)
            Marshal.Copy(screenshot.Pixels, y * rowBytes, IntPtr.Add(destination, y * bitmap.RowBytes), rowBytes);

        using SKImage image = SKImage.FromBitmap(bitmap) ?? throw new InvalidDataException("Skia could not create an image from the captured window.");
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("Skia could not encode the window screenshot as PNG.");
        return encoded.ToArray();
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
