using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Gubb.Html;

internal static class FilePathIdentity
{
    internal static bool PathsAliasAny(string path, IEnumerable<string> candidates) =>
        candidates.Any(candidate => PathsAlias(path, candidate));

    internal static bool PathsAlias(string left, string right)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string fullLeft = Path.GetFullPath(left);
        string fullRight = Path.GetFullPath(right);
        if (string.Equals(fullLeft, fullRight, comparison)) return true;
        try
        {
            if (OperatingSystem.IsWindows())
                return File.Exists(fullLeft) && File.Exists(fullRight) && WindowsPathIdentity.SameFile(fullLeft, fullRight) ||
                    string.Equals(WindowsPathIdentity.Resolve(fullLeft), WindowsPathIdentity.Resolve(fullRight), comparison);
            return string.Equals(ResolveLinks(fullLeft), ResolveLinks(fullRight), comparison);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Could not safely compare output and input paths.", error);
        }
    }

    internal static string ResolvePhysicalPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? WindowsPathIdentity.Resolve(fullPath) : ResolveLinks(fullPath);
    }

    private static string ResolveLinks(string path)
    {
        string current = Path.GetPathRoot(path) ?? throw new IOException("Path has no root.");
        foreach (string segment in Path.GetRelativePath(current, path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && info.LinkTarget is not null)
                current = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? throw new IOException("Could not resolve a symbolic link.");
        }
        return Path.GetFullPath(current);
    }

    private static class WindowsPathIdentity
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(IntPtr handle, StringBuilder path, uint length, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(IntPtr handle, out ByHandleFileInformation info);

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, VolumeSerial;
            public uint SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        internal static string Resolve(string path)
        {
            string existing = path;
            var suffix = new Stack<string>();
            while (!File.Exists(existing) && !Directory.Exists(existing))
            {
                string? name = Path.GetFileName(existing);
                if (string.IsNullOrEmpty(name)) throw new IOException("No existing parent path to resolve.");
                suffix.Push(name);
                existing = Path.GetDirectoryName(existing) ?? throw new IOException("No existing parent path to resolve.");
            }
            using var handle = CreateFileW(existing, 0, 1 | 2 | 4, IntPtr.Zero, 3,
                Directory.Exists(existing) ? 0x02000000u : 0u, IntPtr.Zero);
            if (handle.IsInvalid)
                throw new IOException("Could not open a path for final-path resolution.", new Win32Exception(Marshal.GetLastWin32Error()));
            var buffer = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandleW(handle.DangerousGetHandle(), buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity)
                throw new IOException("Could not resolve the final Windows path.", new Win32Exception(Marshal.GetLastWin32Error()));
            string resolved = buffer.ToString();
            while (suffix.Count > 0) resolved = Path.Combine(resolved, suffix.Pop());
            return Path.GetFullPath(resolved);
        }

        internal static bool SameFile(string left, string right)
        {
            using var a = File.OpenHandle(left, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var b = File.OpenHandle(right, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(a.DangerousGetHandle(), out var ai) ||
                !GetFileInformationByHandle(b.DangerousGetHandle(), out var bi))
                throw new IOException("Could not inspect Windows file identities.", new Win32Exception(Marshal.GetLastWin32Error()));
            return ai.VolumeSerial == bi.VolumeSerial && ai.IndexHigh == bi.IndexHigh && ai.IndexLow == bi.IndexLow;
        }
    }
}
