using Gubb.Hosting;
using Gubb.Platform.X11;
using Gubb.Rendering.Cpu;

namespace Gubb.Hosting.X11;

internal sealed class X11CpuPresenter : ICpuPresenter
{
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly UiNativeTarget target;
    private readonly uint graphicsContext;
    private readonly Xcb.SoftwareImageFormat imageFormat;
    private byte[] pixels = [];
    private int width;
    private int height;
    private bool disposed;

    internal X11CpuPresenter(UiNativeTarget target)
    {
        if (target.Kind != UiNativeTargetKind.X11 || target.Connection == 0 || target.Window == 0)
            throw new ArgumentException("Software X11 rendering requires a connected XCB window target.", nameof(target));
        this.target = target;
        imageFormat = Xcb.GetSoftwareImageFormat(target.Connection, target.NativeScreen, target.NativeVisual);
        graphicsContext = Xcb.CreateGraphicsContext(target.Connection, unchecked((uint)target.Window));
    }

    public bool TryAcquire(int requestedWidth, int requestedHeight, UiNativePaintTarget? paintTarget, out Memory<byte> memory)
    {
        VerifyAccess();
        if (requestedWidth <= 0 || requestedHeight <= 0) throw new ArgumentOutOfRangeException(nameof(requestedWidth));
        if (requestedWidth != width || requestedHeight != height)
        {
            width = requestedWidth;
            height = requestedHeight;
            pixels = new byte[checked(width * height * 4)];
        }
        memory = pixels;
        return true;
    }

    public void Present(int width, int height, UiNativePaintTarget? paintTarget)
    {
        VerifyAccess();
        if (width != this.width || height != this.height)
            throw new InvalidOperationException("The acquired X11 pixel buffer does not match the frame size.");
        Xcb.Present(target.Connection, unchecked((uint)target.Window), graphicsContext, imageFormat, width, height, pixels);
    }

    public void Dispose()
    {
        VerifyAccess();
        disposed = true;
        pixels = [];
        Xcb.FreeGraphicsContext(target.Connection, graphicsContext);
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("The X11 software presenter is owner-thread-only.");
    }
}
