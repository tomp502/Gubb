using Gubb.Hosting;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class LinuxDesktopSelectionTests
{
    [Test]
    public void SelectsWaylandWhenOnlyWaylandEndpointIsPresent()
    {
        Assert.That(GubbApplication.ResolveLinuxBackend(null, null, "wayland-0", null, null),
            Is.EqualTo(GubbApplication.LinuxBackend.Wayland));
    }

    [Test]
    public void SelectsX11WhenOnlyDisplayEndpointIsPresent()
    {
        Assert.That(GubbApplication.ResolveLinuxBackend(null, null, null, ":0", null),
            Is.EqualTo(GubbApplication.LinuxBackend.X11));
    }

    [TestCase("4", null)]
    [TestCase(null, "wayland-1")]
    public void WaylandEndpointTakesPrecedenceOverDisplayWithoutASessionType(string? socket, string? display)
    {
        Assert.That(GubbApplication.ResolveLinuxBackend(null, socket, display, ":0", null),
            Is.EqualTo(GubbApplication.LinuxBackend.Wayland));
    }

    [Test]
    public void DefaultWaylandSocketIsOnlyUsedWhenNoDisplayIsSpecified()
    {
        DirectoryInfo runtime = Directory.CreateTempSubdirectory();
        try
        {
            // Selection checks for the path. Connecting to a compositor belongs to the desktop cases.
            File.WriteAllBytes(Path.Combine(runtime.FullName, "wayland-0"), []);
            Assert.That(GubbApplication.ResolveLinuxBackend(null, null, null, ":0", runtime.FullName),
                Is.EqualTo(GubbApplication.LinuxBackend.X11));
            Assert.That(GubbApplication.ResolveLinuxBackend(null, null, null, null, runtime.FullName),
                Is.EqualTo(GubbApplication.LinuxBackend.Wayland));
        }
        finally
        {
            runtime.Delete(recursive: true);
        }
    }

    [Test]
    public void ExplicitSessionTypeSelectsItsOwnEndpointWhenBothArePresent()
    {
        Assert.That(GubbApplication.ResolveLinuxBackend("x11", null, "wayland-0", ":0", null),
            Is.EqualTo(GubbApplication.LinuxBackend.X11));
        Assert.That(GubbApplication.ResolveLinuxBackend("wayland", null, "wayland-0", ":0", null),
            Is.EqualTo(GubbApplication.LinuxBackend.Wayland));
    }

    [Test]
    public void ExplicitSessionTypeDoesNotFallBackToTheOtherDisplayEndpoint()
    {
        Assert.That(GubbApplication.ResolveLinuxBackend("x11", null, "wayland-0", null, null),
            Is.EqualTo(GubbApplication.LinuxBackend.X11));
        Assert.That(GubbApplication.ResolveLinuxBackend("wayland", null, null, ":0", null),
            Is.EqualTo(GubbApplication.LinuxBackend.Wayland));
    }

    [Test]
    public void ThrowsWhenNoSessionOrDisplayEndpointIsAvailable()
    {
        Assert.Throws<InvalidOperationException>(() =>
            GubbApplication.ResolveLinuxBackend(null, null, null, null, null));
    }

    [TestCase(Renderer.Software, typeof(NotSupportedException))]
    [TestCase(Renderer.OpenGL, typeof(ArgumentOutOfRangeException))]
    public void OrdinaryWindowRenderingIsBoundToTheSelectedHost(Renderer renderer, Type mismatchError)
    {
        UiRendering x11 = GubbApplication.CreateLinuxRendering(renderer, GubbApplication.LinuxBackend.X11);
        UiRendering wayland = GubbApplication.CreateLinuxRendering(renderer, GubbApplication.LinuxBackend.Wayland);

        Assert.That(x11.Factory.DiagnosticsName, Is.EqualTo(renderer.ToString()));
        Assert.That(wayland.Factory.DiagnosticsName, Is.EqualTo(renderer.ToString()));
        x11.Factory.ValidateOrdinaryFrame(UiNativeTargetKind.X11, UiFrameMode.GubbDrawn);
        wayland.Factory.ValidateOrdinaryFrame(UiNativeTargetKind.Wayland, UiFrameMode.GubbDrawn);

        Assert.Throws(mismatchError, () =>
            wayland.Factory.ValidateOrdinaryFrame(UiNativeTargetKind.X11, UiFrameMode.GubbDrawn));
        Assert.Throws(mismatchError, () =>
            x11.Factory.ValidateOrdinaryFrame(UiNativeTargetKind.Wayland, UiFrameMode.GubbDrawn));
    }
}
