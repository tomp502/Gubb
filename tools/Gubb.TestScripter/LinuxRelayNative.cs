using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class LinuxRelayNative
{
    // These Linux syscall numbers are shared by x64 and arm64.
    private const int PidFdOpenCall = 434;
    private const int PidFdSendSignalCall = 424;
    private const int NoSuchProcess = 3;
    private const int SocketLevel = 1;
    private const int PeerCredentialsOption = 17;

    internal static void ProbeProcessHandle()
    {
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("The relay needs Linux x64 or arm64 pidfd support.");
        using SafeFileHandle self = OpenProcessHandle(Environment.ProcessId);
        if (!Signal(self, 0)) throw new PlatformNotSupportedException("The relay cannot verify Linux pidfd support.");
    }

    internal static SafeFileHandle? RetainChild(Process child)
    {
        if (child.HasExited) return null;
        SafeFileHandle handle;
        try { handle = OpenProcessHandle(child.Id); }
        catch (PlatformNotSupportedException) when (child.HasExited) { return null; }

        // A PID could have been reused before pidfd_open only if Process already reaped its child.
        if (!child.HasExited) return handle;
        handle.Dispose();
        return null;
    }

    internal static bool Signal(SafeFileHandle handle, int signal)
    {
        if (PidFdSendSignal(PidFdSendSignalCall, handle, signal, 0, 0) == 0) return true;
        int error = Marshal.GetLastPInvokeError();
        if (error == NoSuchProcess) return false;
        throw new PlatformNotSupportedException($"Linux pidfd_send_signal failed (errno {error}).");
    }

    internal static void VerifyPipePeer(SafePipeHandle pipe, int childId)
    {
        uint size = (uint)Marshal.SizeOf<PeerCredentials>();
        if (GetSocketOption(pipe, SocketLevel, PeerCredentialsOption, out PeerCredentials peer, ref size) != 0)
            throw new PlatformNotSupportedException($"Linux cannot verify the observation pipe peer (SO_PEERCRED errno {Marshal.GetLastPInvokeError()}).");
        if (size != Marshal.SizeOf<PeerCredentials>() || peer.ProcessId <= 0)
            throw new InvalidOperationException("Linux returned incomplete observation pipe credentials.");
        if (peer.ProcessId != childId || peer.UserId != GetEffectiveUserId())
            throw new UnauthorizedAccessException("The observation pipe peer does not match the launched Linux child and user.");
    }

    private static SafeFileHandle OpenProcessHandle(int processId)
    {
        nint descriptor = PidFdOpen(PidFdOpenCall, processId, 0);
        if (descriptor < 0)
            throw new PlatformNotSupportedException($"Linux pidfd_open failed (errno {Marshal.GetLastPInvokeError()}).");
        return new SafeFileHandle(descriptor, ownsHandle: true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PeerCredentials { internal int ProcessId; internal uint UserId, GroupId; }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint PidFdOpen(nint number, int processId, uint flags);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint PidFdSendSignal(nint number, SafeFileHandle handle, int signal, nint info, uint flags);

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int GetSocketOption(SafePipeHandle socket, int level, int name, out PeerCredentials value, ref uint size);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
