using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Platform.Win32;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class Win32GameWindowClientContractTests
{
    [Test]
    public void GeometryRevisionChangesOnlyWhenObservedGeometryChanges()
    {
        var client = new Win32GameWindowClient("test", 100, 80);
        client.ObserveNativeGeometry(null);
        Assert.That(client.GeometryRevision, Is.Zero);

        UiGeometrySnapshot first = Geometry(100, 80, 1);
        client.ObserveNativeGeometry(first);
        long initialRevision = client.GeometryRevision;
        client.ObserveNativeGeometry(first with { });

        Assert.That(initialRevision, Is.EqualTo(1));
        Assert.That(client.GeometryRevision, Is.EqualTo(initialRevision));
        client.ObserveNativeGeometry(Geometry(120, 80, 1));
        Assert.That(client.GeometryRevision, Is.EqualTo(initialRevision + 1));
    }

    [Test]
    public void KeyPressQueueKeepsNewestSixtyFourInFifoOrder()
    {
        var client = new Win32GameWindowClient("test", 100, 80);
        for (uint key = 0; key < 65; key++) client.QueueKeyPress(new Win32KeyPress(key, false, false, false));

        Assert.That(client.TryReadKeyPress(out Win32KeyPress first), Is.True);
        Assert.That(first.VirtualKey, Is.EqualTo(1));
        for (uint expected = 2; expected < 65; expected++)
        {
            Assert.That(client.TryReadKeyPress(out Win32KeyPress next), Is.True);
            Assert.That(next.VirtualKey, Is.EqualTo(expected));
        }
        Assert.That(client.TryReadKeyPress(out _), Is.False);
    }

    private static UiGeometrySnapshot Geometry(uint pixelWidth, uint pixelHeight, double scale) =>
        new(new WindowGeometry(new LogicalBounds(0, 0, pixelWidth / scale, pixelHeight / scale), scale), pixelWidth, pixelHeight);
}
