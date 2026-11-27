using Gubb.Hosting.Win32;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class Win32FrameSizingTests
{
    [TestCase(108u, 400d, 100d, 460, 154, 5, 36)]
    [TestCase(132u, 100d, 128d, 150, 226, 6, 44)]
    public void Drawn_frame_minimums_ceil_content_and_add_separately_rounded_chrome(
        uint dpi, double minimumWidth, double minimumHeight, int expectedWidth, int expectedHeight,
        int expectedBorderPixels, int expectedTitlePixels)
    {
        double scale = dpi / 96d;
        Win32NativeWindow.FrameChromeMetrics chrome = Win32NativeWindow.CalculateFrameChromeMetrics(
            scale, drawnFrame: true, maximised: false, drawnTitleHeight: 32);

        Assert.That(chrome.BorderPixels, Is.EqualTo(expectedBorderPixels));
        Assert.That(chrome.TitlePixels, Is.EqualTo(expectedTitlePixels));
        Assert.That(chrome.Border * scale, Is.EqualTo(expectedBorderPixels).Within(1e-12));
        Assert.That(chrome.TitleHeight * scale, Is.EqualTo(expectedTitlePixels).Within(1e-12));

        (int width, int height) = Win32NativeWindow.DrawnFrameClientPixelSize(
            minimumWidth, minimumHeight, dpi, drawnTitleHeight: 32);
        Assert.That(width, Is.EqualTo(expectedWidth));
        Assert.That(height, Is.EqualTo(expectedHeight));
    }

    [Test]
    public void Drawn_frame_maximised_and_non_drawn_metrics_keep_zero_border()
    {
        foreach (uint dpi in new uint[] { 108, 132 })
        {
            double scale = dpi / 96d;
            Win32NativeWindow.FrameChromeMetrics maximised = Win32NativeWindow.CalculateFrameChromeMetrics(
                scale, drawnFrame: true, maximised: true, drawnTitleHeight: 32);
            Win32NativeWindow.FrameChromeMetrics native = Win32NativeWindow.CalculateFrameChromeMetrics(
                scale, drawnFrame: false, maximised: false, drawnTitleHeight: 32);

            Assert.That(maximised.BorderPixels, Is.Zero);
            Assert.That(maximised.Border, Is.Zero);
            Assert.That(maximised.TitlePixels, Is.EqualTo(checked((int)Math.Round(32 * scale,
                MidpointRounding.AwayFromZero))));
            Assert.That(native.BorderPixels, Is.Zero);
            Assert.That(native.TitlePixels, Is.Zero);
        }
    }
}
