using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Hosting;
using Gubb.Platform.Win32;
using Gubb.Rendering.Cpu;

namespace Gubb.Hosting.Win32;

internal sealed class Win32CpuPresenter : ICpuPresenter
{
    private byte[] _pixels = [];
    private int _width;
    private int _height;

    public bool TryAcquire(int width, int height, UiNativePaintTarget? paintTarget, out Memory<byte> pixels)
    {
        pixels = Memory<byte>.Empty;
        if (paintTarget is not { DeviceContext: not 0 }) return false;
        if (_width != width || _height != height)
        {
            _pixels = new byte[checked(checked(width * 4) * height)];
            _width = width;
            _height = height;
        }

        pixels = _pixels;
        return true;
    }

    public unsafe void Present(int width, int height, UiNativePaintTarget? paintTarget)
    {
        if (paintTarget is not { DeviceContext: not 0 } target)
            throw new InvalidOperationException("Win32 software presentation requires a borrowed paint device context.");

        NativeMethods.BitmapInfo info = new()
        {
            Header = new NativeMethods.BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
                SizeImage = checked((uint)(width * height * 4))
            }
        };

        fixed (byte* pixels = _pixels)
        {
            uint copied = NativeMethods.SetDIBitsToDevice(target.DeviceContext, 0, 0,
                (uint)width, (uint)height, 0, 0, 0, (uint)height, (nint)pixels, in info,
                NativeMethods.DibRgbColors);
            if (copied == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetDIBitsToDevice failed while presenting a software frame.");
        }
    }

    public void Dispose()
    {
        _pixels = [];
        _width = _height = 0;
    }
}
