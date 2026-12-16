using System.Runtime.InteropServices;

namespace Gubb.Platform.Wayland;

internal static unsafe class WaylandClipboardPipe
{
    private const int EIntr = 4;
    private const int EAgain = 11;
    private const int EPipe = 32;
    private const int SigPipe = 13;
    private const int SigBlock = 0;
    private const int SigSetMask = 2;
    private const int FGetFl = 3;
    private const int FSetFl = 4;
    private const int ONonBlock = 0x800;

    [StructLayout(LayoutKind.Sequential, Size = 128)]
    private struct SignalSet
    {
        internal fixed ulong Words[16];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        internal long Seconds;
        internal long Nanoseconds;
    }

    internal static (int Read, int Write) Create()
    {
        return Create(Acquire, SetNonBlocking, Close);
    }

    internal static (int Read, int Write) Create(Func<(int Read, int Write)> acquire, Action<int> setNonBlocking, Action<int> close)
    {
        (int read, int write) = acquire();
        try
        {
            setNonBlocking(read);
            return (read, write);
        }
        catch (Exception setupError)
        {
            List<Exception>? failures = null;
            try { close(read); }
            catch (Exception error) { failures = new List<Exception>(3) { setupError, error }; }
            try { close(write); }
            catch (Exception error)
            {
                if (failures is null) failures = new List<Exception>(3) { setupError, error };
                else failures.Add(error);
            }
            if (failures is null) throw;
            throw new AggregateException("Wayland clipboard pipe setup and descriptor cleanup both failed.", failures);
        }
    }

    private static (int Read, int Write) Acquire()
    {
        int* descriptors = stackalloc int[2];
        if (pipe2(descriptors, 0x80000) != 0)
            throw new InvalidOperationException($"pipe2 for Wayland clipboard failed: errno {Marshal.GetLastPInvokeError()}.");
        return (descriptors[0], descriptors[1]);
    }

    internal static void SetNonBlocking(int descriptor)
    {
        int flags = fcntl(descriptor, FGetFl, 0);
        if (flags < 0 || fcntl(descriptor, FSetFl, flags | ONonBlock) < 0)
            throw new InvalidOperationException($"fcntl for Wayland clipboard pipe failed: errno {Marshal.GetLastPInvokeError()}.");
    }

    internal static nint Read(int descriptor, Span<byte> destination)
    {
        fixed (byte* buffer = destination)
            return read(descriptor, buffer, (nuint)destination.Length);
    }

    // A pipe write can raise thread-directed SIGPIPE. Block it only on this
    // owner thread, drain only a signal caused by this EPIPE, then restore the
    // thread's exact previous mask without changing process signal policy.
    internal static nint WriteWithoutSigPipe(int descriptor, ReadOnlySpan<byte> source, out int error)
    {
        SignalSet blocked = default, oldMask = default, pending = default;
        if (sigemptyset(ref blocked) != 0 || sigaddset(ref blocked, SigPipe) != 0)
        {
            error = Marshal.GetLastPInvokeError();
            return -1;
        }

        int maskError = pthread_sigmask(SigBlock, ref blocked, out oldMask);
        if (maskError != 0)
        {
            error = maskError;
            return -1;
        }

        int operationError = 0;
        nint written = -1;
        try
        {
            bool wasPending = false;
            if (sigpending(out pending) == 0)
            {
                int member = sigismember(ref pending, SigPipe);
                if (member < 0)
                    operationError = Marshal.GetLastPInvokeError();
                else wasPending = member == 1;
            }
            else operationError = Marshal.GetLastPInvokeError();

            if (operationError == 0)
            {
                fixed (byte* buffer = source)
                    written = write(descriptor, buffer, (nuint)source.Length);
                if (written < 0) operationError = Marshal.GetLastPInvokeError();
            }
            if (operationError == EPipe && !wasPending)
            {
                Timespec zero = default;
                while (true)
                {
                    int signal = sigtimedwait(ref blocked, 0, ref zero);
                    if (signal == SigPipe) break;
                    int waitError = Marshal.GetLastPInvokeError();
                    if (signal < 0 && waitError == EIntr) continue;
                    if (signal < 0 && waitError == EAgain) break;
                    if (signal < 0) operationError = waitError;
                    break;
                }
            }
        }
        finally
        {
            maskError = pthread_sigmask(SigSetMask, ref oldMask, out _);
        }

        error = maskError != 0 ? maskError : operationError;
        if (maskError != 0 || operationError != 0) return -1;
        return written;
    }

    internal static void Close(int descriptor)
    {
        if (descriptor < 0) return;
        if (close(descriptor) != 0)
            throw new InvalidOperationException($"close Wayland clipboard pipe failed: errno {Marshal.GetLastPInvokeError()}.");
    }

    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int pipe2(int* descriptors, int flags);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int fcntl(int descriptor, int command, int value);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern nint read(int descriptor, byte* buffer, nuint count);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern nint write(int descriptor, byte* buffer, nuint count);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int close(int descriptor);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int sigemptyset(ref SignalSet set);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int sigaddset(ref SignalSet set, int signal);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int sigpending(out SignalSet set);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int sigismember(ref SignalSet set, int signal);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int pthread_sigmask(int how, ref SignalSet set, out SignalSet oldSet);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern int sigtimedwait(ref SignalSet set, nint info, ref Timespec timeout);
}
