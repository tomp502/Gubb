using System.Runtime.InteropServices;
using System.ComponentModel;
using Gubb.Assets;

namespace Gubb.Hosting.Win32;

internal static class Win32ShellIcon
{
    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgfiSmallIcon = 0x00000001;
    private const uint ShgfiUseFileAttributes = 0x00000010;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint DiNormal = 0x0003;
    private const uint DibRgbColors = 0;
    private const uint BiRgb = 0;
    private const int IconSize = 32;
    private static readonly object PendingSurfacesGate = new();
    private static readonly List<DibSurface> PendingSurfaces = [];

    internal static DecodedRasterImage? GetFolderIcon()
        => GetIcon("gubb-folder", FileAttributeDirectory);

    internal static DecodedRasterImage? GetFileIcon(string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        return GetIcon("gubb-file" + extension, FileAttributeNormal);
    }

    private static DecodedRasterImage? GetIcon(string syntheticName, uint attributes)
    {
        if (RetryPendingSurfaces() is { } releaseError)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(releaseError).Throw();
        SHFILEINFO info = default;
        nint result = SHGetFileInfoW(syntheticName, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);
        if (info.Icon == 0) return null;
        try { return result == 0 ? null : ConvertIcon(info.Icon); }
        finally { DestroyIcon(info.Icon); }
    }

    private static DecodedRasterImage? ConvertIcon(nint icon)
    {
        DibSurface? black = null, white = null;
        Exception? primary = null;
        try
        {
            black = new DibSurface(IconSize, IconSize, 0);
            white = new DibSurface(IconSize, IconSize, 255);
            if (!black.IsValid || !white.IsValid) return null;
            if (!DrawIconEx(black.Dc, 0, 0, icon, IconSize, IconSize, 0, 0, DiNormal) ||
                !DrawIconEx(white.Dc, 0, 0, icon, IconSize, IconSize, 0, 0, DiNormal)) return null;
            if (!GdiFlush()) return null;

            ReadOnlySpan<byte> blackPixels = black.Pixels;
            ReadOnlySpan<byte> whitePixels = white.Pixels;
            byte[] rgba = new byte[IconSize * IconSize * 4];
            for (int pixel = 0; pixel < IconSize * IconSize; pixel++)
            {
                int offset = pixel * 4;
                if (whitePixels[offset] < blackPixels[offset] || whitePixels[offset + 1] < blackPixels[offset + 1] ||
                    whitePixels[offset + 2] < blackPixels[offset + 2]) return null;
                int alphaB = 255 - (whitePixels[offset] - blackPixels[offset]);
                int alphaG = 255 - (whitePixels[offset + 1] - blackPixels[offset + 1]);
                int alphaR = 255 - (whitePixels[offset + 2] - blackPixels[offset + 2]);
                if (Math.Max(alphaB, Math.Max(alphaG, alphaR)) - Math.Min(alphaB, Math.Min(alphaG, alphaR)) > 1) return null;
                int alpha = (alphaB + alphaG + alphaR + 1) / 3;
                rgba[offset] = Unpremultiply(blackPixels[offset + 2], alpha);
                rgba[offset + 1] = Unpremultiply(blackPixels[offset + 1], alpha);
                rgba[offset + 2] = Unpremultiply(blackPixels[offset], alpha);
                rgba[offset + 3] = (byte)alpha;
            }
            return new DecodedRasterImage(IconSize, IconSize, rgba);
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            Exception? cleanup = null;
            try { white?.Dispose(); }
            catch (Exception error) { cleanup = error; }
            try { black?.Dispose(); }
            catch (Exception error) { cleanup = Combine(cleanup, error); }
            if (cleanup is not null)
            {
                Exception combined = primary is null
                    ? cleanup
                    : new AggregateException("Shell icon conversion and GDI cleanup both failed.", primary, cleanup);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(combined).Throw();
            }
        }
    }

    private static Exception Combine(Exception? first, Exception second) => first is null
        ? second
        : new AggregateException(first, second);

    private static byte Unpremultiply(byte component, int alpha)
    {
        if (alpha == 0) return 0;
        return (byte)Math.Min(255, (component * 255 + alpha / 2) / alpha);
    }

    internal sealed class DibSurface : IDisposable
    {
        private nint _oldBitmap, _bits;
        private readonly int _byteCount;
        private readonly Func<nint, nint, nint> _cleanupSelectObject;
        private readonly Func<nint, bool> _cleanupDeleteDc;
        private readonly Func<nint, bool> _cleanupDeleteObject;
        private bool _bitmapSelected;
        internal DibSurface(int width, int height, byte fill,
            Func<nint, nint, nint>? cleanupSelectObject = null,
            Func<nint, bool>? cleanupDeleteDc = null,
            Func<nint, bool>? cleanupDeleteObject = null)
        {
            _cleanupSelectObject = cleanupSelectObject ?? SelectObject;
            _cleanupDeleteDc = cleanupDeleteDc ?? DeleteDC;
            _cleanupDeleteObject = cleanupDeleteObject ?? DeleteObject;
            _byteCount = checked(width * height * 4);
            Dc = CreateCompatibleDC(0);
            if (Dc == 0) return;
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = width,
                    Height = -height, Planes = 1, BitCount = 32, Compression = BiRgb,
                    SizeImage = (uint)_byteCount
                }
            };
            Handle = CreateDIBSection(Dc, ref info, DibRgbColors, out _bits, 0, 0);
            if (Handle == 0 || _bits == 0) return;
            _oldBitmap = SelectObject(Dc, Handle);
            if (_oldBitmap == 0 || _oldBitmap == new nint(-1)) return;
            _bitmapSelected = true;
            unsafe { new Span<byte>((void*)_bits, _byteCount).Fill(fill); }
        }

        internal nint Dc { get; private set; }
        internal nint Handle { get; private set; }
        internal bool IsValid => Dc != 0 && Handle != 0 && _bits != 0 && _bitmapSelected;
        internal bool IsReleased => Dc == 0 && Handle == 0;
        internal unsafe ReadOnlySpan<byte> Pixels => new((void*)_bits, _byteCount);

        public void Dispose()
        {
            Exception? failure;
            lock (PendingSurfacesGate)
            {
                failure = ReleaseHandles();
                if (!IsReleased && !PendingSurfaces.Contains(this)) PendingSurfaces.Add(this);
            }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        internal Exception? ReleaseHandles()
        {
            List<Exception>? failures = null;
            void RecordFailure(string message) => (failures ??= []).Add(new Win32Exception(Marshal.GetLastPInvokeError(), message));

            if (Dc != 0 && _bitmapSelected)
            {
                nint previous = _cleanupSelectObject(Dc, _oldBitmap);
                if (previous == 0 || previous == new nint(-1))
                    RecordFailure("SelectObject failed while restoring the original bitmap of a shell icon surface.");
                else
                {
                    _bitmapSelected = false;
                    _oldBitmap = 0;
                }
            }
            if (Dc != 0)
            {
                if (!_cleanupDeleteDc(Dc)) RecordFailure("DeleteDC failed for a shell icon surface.");
                else
                {
                    Dc = 0;
                    _bitmapSelected = false;
                    _oldBitmap = 0;
                }
            }
            if (Handle != 0 && Dc == 0)
            {
                if (!_cleanupDeleteObject(Handle)) RecordFailure("DeleteObject failed for a shell icon bitmap.");
                else
                {
                    Handle = 0;
                    _bits = 0;
                }
            }
            return failures switch
            {
                { Count: 1 } => failures[0],
                { Count: > 1 } => new AggregateException("Releasing a shell icon surface failed.", failures),
                _ => null
            };
        }
    }

    internal static Exception? RetryPendingSurfaces()
    {
        lock (PendingSurfacesGate)
        {
            List<Exception>? failures = null;
            for (int i = PendingSurfaces.Count - 1; i >= 0; i--)
            {
                DibSurface surface = PendingSurfaces[i];
                Exception? error = surface.ReleaseHandles();
                if (surface.IsReleased) PendingSurfaces.RemoveAt(i);
                if (error is not null) (failures ??= []).Add(error);
            }
            return failures switch
            {
                { Count: 1 } => failures[0],
                { Count: > 1 } => new AggregateException("Retrying shell icon surface cleanup failed.", failures),
                _ => null
            };
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        internal nint Icon;
        internal int IconIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string? DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string? TypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Colors; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal uint Size;
        internal int Width;
        internal int Height;
        internal ushort Planes;
        internal ushort BitCount;
        internal uint Compression;
        internal uint SizeImage;
        internal int XPelsPerMeter;
        internal int YPelsPerMeter;
        internal uint ClrUsed;
        internal uint ClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SHGetFileInfoW(string path, uint attributes, ref SHFILEINFO info,
        uint infoSize, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DrawIconEx(nint dc, int x, int y,
        nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern nint CreateDIBSection(nint dc,
        ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
}
