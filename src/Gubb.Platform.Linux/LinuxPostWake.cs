using System.Runtime.InteropServices;

namespace Gubb.Platform.Linux;

internal sealed class LinuxPostWake : IDisposable
{
    private const int EventFdNonBlocking = 0x800;
    private const int EventFdCloseOnExec = 0x80000;
    private readonly object gate = new();
    private readonly int descriptor;
    private bool disposed;

    internal LinuxPostWake()
    {
        descriptor = eventfd(0, EventFdNonBlocking | EventFdCloseOnExec);
        if (descriptor < 0) throw new InvalidOperationException($"Could not create a Linux post wake eventfd (errno {Marshal.GetLastPInvokeError()}).");
    }

    internal int Descriptor => descriptor;

    internal bool TrySignal()
    {
        lock (gate)
        {
            if (disposed) return false;
            ulong value = 1;
            while (true)
            {
                nint result = write(descriptor, ref value, sizeof(ulong));
                if (result == sizeof(ulong)) return true;
                int error = Marshal.GetLastPInvokeError();
                if (result < 0 && error == 4) continue;
                return result < 0 && error == 11;
            }
        }
    }

    internal void Drain()
    {
        lock (gate)
        {
            if (disposed) return;
            while (true)
            {
                nint result = read(descriptor, out _, sizeof(ulong));
                if (result == sizeof(ulong)) return;
                int error = Marshal.GetLastPInvokeError();
                if (result < 0 && error == 4) continue;
                if (result < 0 && error == 11) return;
                throw new InvalidOperationException($"read Linux post wake eventfd failed: errno {error}.");
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            if (close(descriptor) != 0)
                throw new InvalidOperationException($"close Linux post wake eventfd failed: errno {Marshal.GetLastPInvokeError()}.");
        }
    }

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int eventfd(uint initialValue, int flags);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern nint write(int fd, ref ulong value, nuint count);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern nint read(int fd, out ulong value, nuint count);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int close(int fd);
}
