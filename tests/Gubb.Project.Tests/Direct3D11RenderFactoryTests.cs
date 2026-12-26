using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Wayland;
using Gubb.Hosting.Win32;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class Direct3D11RenderFactoryTests
{
    [TestCase("Direct3D11")]
    [TestCase("Direct3D12")]
    public void HostingSelectsGpuFactoryForOrdinaryWin32Frames(string rendererName)
    {
        IUiRenderFactory factory = CreateFactory(rendererName);

        Assert.That(factory.DiagnosticsName, Is.EqualTo(rendererName));
        Assert.DoesNotThrow(() => factory.ValidateOrdinaryFrame(UiNativeTargetKind.Win32, UiFrameMode.Native));
        Assert.DoesNotThrow(() => factory.ValidateOrdinaryFrame(UiNativeTargetKind.Win32, UiFrameMode.GubbDrawn));
        Assert.DoesNotThrow(() => factory.ValidateOrdinaryFrame(UiNativeTargetKind.Win32, UiFrameMode.Frameless));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.ValidateOrdinaryFrame(
            UiNativeTargetKind.Wayland, UiFrameMode.Native));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.ValidateOrdinaryFrame(
            UiNativeTargetKind.Win32, (UiFrameMode)99));
    }

    [TestCase("Direct3D11")]
    [TestCase("Direct3D12")]
    public void HostedGpuRendererRejectsPreviewAndDirectDrawing(string rendererName)
    {
        IUiRenderFactory factory = CreateFactory(rendererName);

        Assert.Throws<NotSupportedException>(() => factory.ValidatePreview(UiNativeTargetKind.Win32));
        Assert.Throws<NotSupportedException>(() => factory.CreatePreviewSession());
        Assert.Throws<NotSupportedException>(() => factory.Validate(UiNativeTargetKind.Win32, UiFrameMode.Native));
        Assert.Throws<NotSupportedException>(() => factory.CreateDirect(default));
    }

    [TestCase("Direct3D11")]
    [TestCase("Direct3D12")]
    public void HostedGpuRendererRejectsWindowBoundControlsDuringPreparation(string rendererName)
    {
        IUiRenderFactory factory = CreateFactory(rendererName);
        var root = new UiRoot();
        root.AddChild(new VulkanCanvasControl(static _ => { }, static _ => { }, static _ => { }));

        NotSupportedException error = Assert.Throws<NotSupportedException>(() => factory.PrepareContent(root))!;
        Assert.That(error.Message, Does.Contain(rendererName));
    }

    private static IUiRenderFactory CreateFactory(string rendererName) => rendererName switch
    {
        "Direct3D11" => Win32Hosting.CreateDirect3D11Rendering().Factory,
        "Direct3D12" => Win32Hosting.CreateDirect3D12Rendering().Factory,
        _ => throw new ArgumentOutOfRangeException(nameof(rendererName))
    };

}

[TestFixture]
public sealed class OpenGLRenderFactoryTests
{
    [TestCase((int)UiNativeTargetKind.Win32)]
    [TestCase((int)UiNativeTargetKind.Wayland)]
    public void RendererAcceptsOrdinaryFramesForItsConfiguredTarget(int kindValue)
    {
        UiNativeTargetKind kind = (UiNativeTargetKind)kindValue;
        IUiRenderFactory factory = kind switch
        {
            UiNativeTargetKind.Win32 => Win32Hosting.CreateOpenGLRendering().Factory,
            UiNativeTargetKind.Wayland => WaylandHosting.CreateOpenGLRendering().Factory,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        Assert.That(factory.DiagnosticsName, Is.EqualTo("OpenGL"));
        Assert.DoesNotThrow(() => factory.ValidateOrdinaryFrame(kind, UiFrameMode.Native));
        Assert.DoesNotThrow(() => factory.ValidateOrdinaryFrame(kind, UiFrameMode.GubbDrawn));
        Assert.DoesNotThrow(() => factory.ValidateOrdinaryFrame(kind, UiFrameMode.Frameless));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.ValidateOrdinaryFrame(
            kind == UiNativeTargetKind.Win32 ? UiNativeTargetKind.Wayland : UiNativeTargetKind.Win32,
            UiFrameMode.Native));
    }

    [Test]
    public void RendererRejectsPreviewAndDirectDrawing()
    {
        IUiRenderFactory factory = Win32Hosting.CreateOpenGLRendering().Factory;

        Assert.Throws<NotSupportedException>(() => factory.ValidatePreview(UiNativeTargetKind.Win32));
        Assert.Throws<NotSupportedException>(() => factory.CreatePreviewSession());
        Assert.Throws<NotSupportedException>(() => factory.Validate(UiNativeTargetKind.Win32, UiFrameMode.Native));
        Assert.Throws<NotSupportedException>(() => factory.CreateDirect(default));
    }
}
