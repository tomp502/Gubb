using System.Runtime.InteropServices;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Platform.Wayland;

// Cursor buffers belong to their theme. Keep every loaded theme alive until the
// private surface and display are torn down, since the compositor may still use
// a buffer after a cursor change or output-scale transition.
internal sealed unsafe class WaylandCursor : IDisposable
{
    private const string CursorLibrary = "libwayland-cursor.so.0";
    private readonly List<(nint Theme, int Scale)> themes = [];
    private readonly nint shm;
    private nint surface;
    private string? currentName;
    private int currentScale;
    private uint currentSerial;
    private bool disposed;

    internal WaylandCursor(nint compositor, nint shm)
    {
        this.shm = shm;
        if (shm == 0) throw new InvalidOperationException("The compositor did not provide wl_shm required for Wayland cursor images.");
        surface = Request(compositor, 0, Surface, 4, Arg.P(0));
        if (surface == 0) throw new InvalidOperationException("Could not create the private Wayland cursor surface.");
    }

    internal void Set(nint pointer, uint enterSerial, string name, int scale)
    {
        if (pointer == 0 || disposed) return;
        if (name == currentName && scale == currentScale && enterSerial == currentSerial) return;
        int themeSize = checked(24 * scale);
        nint theme = GetTheme(scale, themeSize);
        nint cursor = wl_cursor_theme_get_cursor(theme, name);
        if (cursor == 0) throw new InvalidOperationException($"The active cursor theme has no '{name}' cursor; directional frame cursor feedback is unavailable.");
        var cursorInfo = (Cursor*)cursor;
        if (cursorInfo->ImageCount == 0 || cursorInfo->Images == 0)
            throw new InvalidOperationException($"The active cursor theme has no images for '{name}'.");
        nint image = *(nint*)cursorInfo->Images;
        nint buffer = wl_cursor_image_get_buffer(image);
        if (buffer == 0) throw new InvalidOperationException($"Could not create the Wayland buffer for the '{name}' cursor.");
        var cursorImage = (CursorImage*)image;
        if (cursorImage->Width % scale != 0 || cursorImage->Height % scale != 0)
            throw new NotSupportedException($"The '{name}' cursor image is {cursorImage->Width}x{cursorImage->Height}px at scale {scale}; Wayland requires dimensions divisible by the surface scale.");
        Request(pointer, 0, args:
        [
            Arg.U(enterSerial), Arg.P(surface),
            Arg.I((int)(cursorImage->HotspotX / scale)), Arg.I((int)(cursorImage->HotspotY / scale))
        ]);
        Request(surface, 8, args: [Arg.I(scale)]); // wl_surface.set_buffer_scale
        Request(surface, 1, args: [Arg.P(buffer), Arg.I(0), Arg.I(0)]);
        Request(surface, 2, args: [Arg.I(0), Arg.I(0), Arg.I((int)(cursorImage->Width / scale)), Arg.I((int)(cursorImage->Height / scale))]);
        Request(surface, 6); // wl_surface.commit
        currentName = name;
        currentScale = scale;
        currentSerial = enterSerial;
    }

    internal void Clear(nint pointer, uint enterSerial)
    {
        if (pointer != 0)
            Request(pointer, 0, args: [Arg.U(enterSerial), Arg.P(0), Arg.I(0), Arg.I(0)]);
        currentName = null;
        currentScale = 0;
        currentSerial = 0;
    }

    private nint GetTheme(int scale, int themeSize)
    {
        foreach (var entry in themes)
            if (entry.Scale == scale) return entry.Theme;
        nint theme;
        try { theme = wl_cursor_theme_load(0, themeSize, shm); }
        catch (DllNotFoundException error)
        {
            throw new NotSupportedException($"{CursorLibrary} is required for Wayland frame cursor feedback.", error);
        }
        if (theme == 0)
            throw new InvalidOperationException($"Could not load a Wayland cursor theme at {themeSize}px; frame resize cursors are unavailable.");
        themes.Add((theme, scale));
        return theme;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Destroy(ref surface);
        foreach (var entry in themes) wl_cursor_theme_destroy(entry.Theme);
        themes.Clear();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Cursor
    {
        internal uint ImageCount;
        internal nint Images, Name;
    }
    [StructLayout(LayoutKind.Sequential)] private struct CursorImage
    {
        internal uint Width, Height, HotspotX, HotspotY, Delay;
    }

    [DllImport(CursorLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint wl_cursor_theme_load(nint name, int size, nint shm);
    [DllImport(CursorLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern void wl_cursor_theme_destroy(nint theme);
    [DllImport(CursorLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint wl_cursor_theme_get_cursor(nint theme, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(CursorLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint wl_cursor_image_get_buffer(nint image);
}
