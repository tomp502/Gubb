using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Gubb.Hosting;

internal readonly record struct FilePickerDirectoryCreateResult(bool Created, int ErrorCode, string? ErrorDetail = null)
{
    internal string ErrorMessage => ErrorDetail ?? new Win32Exception(ErrorCode).Message;
}

internal static class FilePickerDirectoryCreation
{
    internal static FilePickerDirectoryCreateResult Create(string fullPath)
    {
        if (OperatingSystem.IsWindows())
        {
            if (CreateDirectoryW(fullPath, 0)) return new(true, 0);
            return new(false, Marshal.GetLastPInvokeError());
        }
        if (OperatingSystem.IsLinux())
        {
            if (mkdir(fullPath, 0x1FF) == 0) return new(true, 0);
            return new(false, Marshal.GetLastPInvokeError());
        }
        throw new PlatformNotSupportedException("Creating a folder is not supported on this platform.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, nint securityAttributes);

    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mkdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
