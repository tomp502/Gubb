using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Wayland;
using Gubb.Platform.Wayland;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class WaylandGameWindowClientContractTests
{
    [Test]
    public void AcceptedConfigureKeepsFrameIdentityUntilGeometryOrConfigureChanges()
    {
        var client = Client(WaylandGameWindowFrameMode.GubbDrawn);
        UiGeometrySnapshot geometry = Geometry(160, 90, 1.25, 2.4, 1.6);
        client.ObserveNativeGeometry(geometry);
        client.ConfigureAccepted(7, 1, true);

        GameWindowFrame first = client.ReadFrame(geometry, 7);
        Assert.That(client.ReadFrame(geometry, 7), Is.SameAs(first));
        Assert.That(first.SurfaceExtent, Is.EqualTo(new GameWindowPixelExtent(160, 90)));
        Assert.That(first.ContentPixelBounds, Is.EqualTo(new GameWindowPixelBounds(3, 2, 100, 50)));

        client.ConfigureAccepted(8, 1, true);
        GameWindowFrame afterConfigure = client.ReadFrame(geometry, 8);
        Assert.That(afterConfigure, Is.Not.SameAs(first));
        Assert.That(client.ReadFrame(geometry, 8), Is.SameAs(afterConfigure));

        UiGeometrySnapshot resized = Geometry(200, 100, 1.25, 3, 2);
        client.ObserveNativeGeometry(resized);
        Assert.That(client.ReadFrame(resized, 8), Is.Not.SameAs(afterConfigure));
    }

    [Test]
    public void ConfigureModeMismatchIsStickyAndPreventsRecovery()
    {
        var client = Client(WaylandGameWindowFrameMode.Native);
        client.ConfigureAccepted(1, 1, true);
        Assert.Throws<NotSupportedException>(client.ThrowIfCallbackFailed);

        client.ConfigureAccepted(2, 2, true);
        Assert.Throws<NotSupportedException>(client.ThrowIfCallbackFailed);
    }

    [Test]
    public void KeyQueueDropsOldestAfterSixtyFourPresses()
    {
        var client = Client(WaylandGameWindowFrameMode.Frameless);
        for (uint key = 0; key < 65; key++) client.QueueKeyPress(new WaylandKeyPress(key, false, false, false));

        for (uint expected = 1; expected <= 64; expected++)
        {
            Assert.That(client.TryReadKeyPress(out WaylandKeyPress press), Is.True);
            Assert.That(press.Keysym, Is.EqualTo(expected));
        }
        Assert.That(client.TryReadKeyPress(out _), Is.False);
    }

    private static WaylandGameWindowClient Client(WaylandGameWindowFrameMode mode) =>
        new(new WaylandGameWindowOptions("test", "org.example.test", 160, 90, mode), UiFrameMode.GubbDrawn);

    private static UiGeometrySnapshot Geometry(uint pixelWidth, uint pixelHeight, double scale, double offsetX, double offsetY) =>
        new(new WindowGeometry(new LogicalBounds(0, 0, 80, 40), scale), pixelWidth, pixelHeight,
            offsetX, offsetY, ContentPixelWidth: 100, ContentPixelHeight: 50);
}
