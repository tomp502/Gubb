using System.Reflection;
using Gubb.Assets;
using Gubb.UiPilot;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
internal sealed class WindowScreenshotPngTests
{
    [Test]
    public void PublishScreenshot_writes_top_down_rgba_and_unpremultiplies_transparent_pixels()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "capture.png");
        byte[] bgra =
        [
            0, 0, 128, 128,   0, 255, 0, 255,   255, 0, 0, 255,
            17, 31, 99, 0,    30, 20, 10, 64,   100, 0, 200, 200
        ];

        WindowScreenshotCasePublish(path, new GubbTestScreenshot(3, 2, bgra, PremultipliedAlpha: true),
            CancellationToken.None);

        using var stream = File.OpenRead(path);
        RasterImage image = RasterImage.LoadPng(stream);
        Assert.That((image.Width, image.Height), Is.EqualTo((3, 2)));
        Assert.That(image.Decoded.RgbaPixels.ToArray(), Is.EqualTo(new byte[]
        {
            255, 0, 0, 128,     0, 255, 0, 255,
            0, 0, 255, 255,     0, 0, 0, 0,
            40, 80, 120, 64,    255, 0, 128, 200
        }));
    }

    [Test]
    public void PublishScreenshot_forces_opaque_alpha_for_opaque_capture()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "opaque.png");

        WindowScreenshotCasePublish(path, new GubbTestScreenshot(1, 1, [3, 2, 1, 0]), CancellationToken.None);

        using var stream = File.OpenRead(path);
        RasterImage image = RasterImage.LoadPng(stream);
        Assert.That(image.Decoded.RgbaPixels.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 255 }));
    }

    [Test]
    public void Publish_cancellation_after_staging_leaves_no_output_or_temporary_file()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "cancelled.png");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Action<string, byte[], CancellationToken> publish = ScreenshotCase
            .GetMethod("Publish", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Action<string, byte[], CancellationToken>>();

        Assert.Throws<OperationCanceledException>(() => publish(path, [1, 2, 3], cancellation.Token));

        Assert.That(Directory.GetFiles(directory.Path), Is.Empty);
    }

    private static Type ScreenshotCase
    {
        get
        {
            Assembly runner = Assembly.Load("Gubb.UiPilot.Runner");
            return runner.GetType("WindowScreenshotCase", throwOnError: true)!;
        }
    }

    private static void WindowScreenshotCasePublish(string path, GubbTestScreenshot screenshot,
        CancellationToken token)
    {
        Action<string, GubbTestScreenshot, CancellationToken> publish = ScreenshotCase
            .GetMethod("PublishScreenshot", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Action<string, GubbTestScreenshot, CancellationToken>>();
        publish(path, screenshot, token);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-screenshot-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
