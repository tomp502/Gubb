using System.Runtime.InteropServices;

namespace Gubb.Platform.Wayland;

internal sealed class WaylandPostWake : IDisposable
{
    private int fd;
    internal int Descriptor => fd;

    internal WaylandPostWake()
    {
        fd = eventfd(0, 0x800 | 0x80000); // EFD_NONBLOCK | EFD_CLOEXEC
        if (fd < 0) throw new InvalidOperationException($"eventfd failed: errno {Marshal.GetLastPInvokeError()}.");
    }

    // The sample queue serialises writes with Stop; disposal follows Stop on the UI thread.
    internal bool TrySignal()
    {
        ulong value = 1;
        while (true)
        {
            nint written = write(fd, ref value, 8);
            if (written == 8) return true;
            int error = Marshal.GetLastPInvokeError();
            if (written < 0 && error == 4) continue;
            return written < 0 && error == 11; // EAGAIN already has a readable wake.
        }
    }

    internal void Drain()
    {
        while (true)
        {
            nint count = read(fd, out _, 8);
            if (count == 8) return;
            int error = Marshal.GetLastPInvokeError();
            if (count < 0 && error == 4) continue;
            if (count < 0 && error == 11) return;
            throw new InvalidOperationException($"read eventfd failed: errno {error}.");
        }
    }

    public void Dispose()
    {
        if (fd < 0) return;
        int closing = fd;
        fd = -1;
        // Linux releases the descriptor even on EINTR; retry could close a reused fd.
        if (close(closing) != 0)
            throw new InvalidOperationException($"close eventfd failed: errno {Marshal.GetLastPInvokeError()}.");
    }

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int eventfd(uint initialValue, int flags);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern nint write(int fd, ref ulong value, nuint count);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern nint read(int fd, out ulong value, nuint count);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern int close(int fd);
}
