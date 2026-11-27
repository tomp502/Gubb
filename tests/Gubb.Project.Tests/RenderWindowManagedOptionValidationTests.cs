using Gubb.Hosting.Wayland;
using Gubb.Platform.Win32;
using Gubb.Platform.Wayland;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class RenderWindowManagedOptionValidationTests
{
    [Test]
    public void Win32RenderWindowRejectsInvalidOptionsBeforeNativeInitialisation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Win32RenderWindow.Create(new Win32RenderWindowOptions("test", 0, 100)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Win32RenderWindow.Create(new Win32RenderWindowOptions("test", 100, 100) { Frame = (Win32RenderWindowFrame)99 }));
    }

    [Test]
    public void WaylandRenderWindowRejectsInvalidDimensionsBeforePlatformChecks()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaylandRenderWindow.Create(new WaylandRenderWindowOptions("test", "org.example.test", 100, 0)));
    }

    [Test]
    public void WaylandGameWindowRejectsInvalidDimensionsBeforeConnecting()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaylandGameWindow.Create(new WaylandGameWindowOptions("test", "org.example.test", -1, 100,
                WaylandGameWindowFrameMode.GubbDrawn)));
    }
}
