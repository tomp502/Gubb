using System.Runtime.InteropServices;
using System.Text;

namespace Gubb.Platform.X11;

internal static unsafe partial class Xcb
{
    internal const uint KeyPress = 1;
    internal const uint KeyRelease = 2;
    internal const uint ButtonPress = 4;
    internal const uint ButtonRelease = 8;
    internal const uint PointerMotion = 64;
    internal const uint EnterWindow = 16;
    internal const uint LeaveWindow = 32;
    internal const uint Exposure = 32768;
    internal const uint StructureNotify = 131072;
    internal const uint FocusChange = 2097152;

    internal static nint Connect(out int screenNumber)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("X11 hosting requires Linux.");

        nint connection = xcb_connect(0, out screenNumber);
        int error = connection == 0 ? -1 : xcb_connection_has_error(connection);
        if (error == 0) return connection;

        if (connection != 0) xcb_disconnect(connection);
        throw new InvalidOperationException($"Could not connect to X11 (XCB error {error}). Check DISPLAY and X server availability.");
    }

    internal static Screen GetScreen(nint connection, int screenNumber)
    {
        Iterator iterator = xcb_setup_roots_iterator(xcb_get_setup(connection));
        for (int index = 0; index < screenNumber && iterator.Remaining > 0; index++)
            xcb_screen_next(ref iterator);

        if (iterator.Remaining == 0 || iterator.Data == 0)
            throw new InvalidOperationException("X11 did not provide the requested screen.");
        return Marshal.PtrToStructure<Screen>(iterator.Data);
    }

    internal static uint CreateWindow(nint connection, Screen screen, ushort width, ushort height)
    {
        uint window = xcb_generate_id(connection);
        uint[] values = [screen.BlackPixel, KeyPress | KeyRelease | ButtonPress | ButtonRelease |
            EnterWindow | LeaveWindow | PointerMotion | Exposure | StructureNotify | FocusChange | (1u << 22)];
        fixed (uint* valuePointer = values)
        {
            uint sequence = xcb_create_window_checked(connection, screen.RootDepth, window, screen.Root,
                0, 0, width, height, 0, 1, screen.RootVisual, (1u << 1) | (1u << 11), valuePointer);
            Check(connection, sequence, "create window");
        }
        return window;
    }

    internal static uint CreateGraphicsContext(nint connection, uint window)
    {
        uint graphicsContext = xcb_generate_id(connection);
        Check(connection, xcb_create_gc_checked(connection, graphicsContext, window, 0, null), "create graphics context");
        return graphicsContext;
    }

    internal static uint InternAtom(nint connection, string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name);
        fixed (byte* namePointer = bytes)
        {
            Cookie cookie = xcb_intern_atom(connection, 0, checked((ushort)bytes.Length), namePointer);
            nint error = 0;
            nint reply = xcb_intern_atom_reply(connection, cookie, &error);
            if (error != 0) NativeMemory.Free((void*)error);
            if (reply == 0) throw new InvalidOperationException($"Could not intern X11 atom {name}.");

            uint atom = unchecked((uint)Marshal.ReadInt32(reply, 8));
            NativeMemory.Free((void*)reply);
            return atom;
        }
    }

    internal static void SetTitle(nint connection, uint window, uint titleAtom, uint utf8String, string title)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(title);
        fixed (byte* titlePointer = bytes)
        {
            uint sequence = xcb_change_property_checked(connection, 0, window, titleAtom, utf8String, 8,
                checked((uint)bytes.Length), titlePointer);
            Check(connection, sequence, "set window title");
        }
    }

    internal static void SetWindowClass(nint connection, uint window, uint wmClass, string instanceName, string className)
    {
        byte[] bytes = Encoding.UTF8.GetBytes($"{instanceName}\0{className}\0");
        fixed (byte* pointer = bytes)
        {
            Check(connection, xcb_change_property_checked(connection, 0, window, wmClass, 31, 8,
                checked((uint)bytes.Length), pointer), "set window class");
        }
    }

    internal static void SetWindowIcon(nint connection, uint window, uint netWmIcon, int width, int height,
        ReadOnlySpan<byte> rgbaPixels)
    {
        int pixelCount = checked(width * height);
        if (width <= 0 || height <= 0 || rgbaPixels.Length != checked(pixelCount * 4))
            throw new ArgumentException("The X11 window icon must contain one RGBA pixel per image pixel.", nameof(rgbaPixels));

        uint[] icon = new uint[checked(pixelCount + 2)];
        icon[0] = checked((uint)width);
        icon[1] = checked((uint)height);
        for (int index = 0; index < pixelCount; index++)
        {
            int offset = index * 4;
            icon[index + 2] = ((uint)rgbaPixels[offset + 3] << 24) | ((uint)rgbaPixels[offset] << 16) |
                ((uint)rgbaPixels[offset + 1] << 8) | rgbaPixels[offset + 2];
        }

        fixed (uint* pointer = icon)
        {
            Check(connection, xcb_change_property_checked(connection, 0, window, netWmIcon, 6, 32,
                checked((uint)icon.Length), pointer), "set window icon");
        }
    }

    internal static void SetDeleteProtocol(nint connection, uint window, uint property, uint atom)
    {
        uint[] values = [atom];
        fixed (uint* valuePointer = values)
        {
            uint sequence = xcb_change_property_checked(connection, 0, window, property, 4, 32, 1, valuePointer);
            Check(connection, sequence, "set close protocol");
        }
    }

    internal static void SetMinimumSize(nint connection, uint window, uint width, uint height)
    {
        uint[] hints = new uint[18];
        hints[0] = width != 0 || height != 0 ? 1u << 4 : 0;
        if (width == 0 && height == 0)
        {
            width = 1;
            height = 1;
        }
        else
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
        }
        hints[5] = width;
        hints[6] = height;
        uint property = InternAtom(connection, "WM_NORMAL_HINTS");
        uint type = InternAtom(connection, "WM_SIZE_HINTS");
        fixed (uint* pointer = hints)
        {
            Check(connection, xcb_change_property_checked(connection, 0, window, property, type, 32,
                checked((uint)hints.Length), pointer), "set minimum window size");
        }
    }

    internal static uint[] ReadProperty32(nint connection, uint window, uint property)
    {
        Cookie cookie = xcb_get_property(connection, 0, window, property, 0, 0, 1024);
        nint error = 0;
        nint reply = xcb_get_property_reply(connection, cookie, &error);
        if (error != 0) NativeMemory.Free((void*)error);
        if (reply == 0) return [];

        try
        {
            if (Marshal.ReadByte(reply, 1) != 32) return [];
            int valueCount = Marshal.ReadInt32(reply, 16);
            uint[] values = new uint[valueCount];
            for (int index = 0; index < valueCount; index++)
                values[index] = unchecked((uint)Marshal.ReadInt32(reply, 32 + index * sizeof(uint)));
            return values;
        }
        finally
        {
            NativeMemory.Free((void*)reply);
        }
    }
    internal static void SetTransientFor(nint connection, uint window, uint owner)
    {
        uint[] value = [owner];
        fixed (uint* pointer = value)
        {
            uint property = InternAtom(connection, "WM_TRANSIENT_FOR");
            Check(connection, xcb_change_property_checked(connection, 0, window, property, 33, 32, 1, pointer), "set owner window");
        }
    }

    internal static void SetDecorations(nint connection, uint window, bool enabled)
    {
        uint[] hints = [2, enabled ? 1u : 0u, 0, 0, 0];
        fixed (uint* pointer = hints)
        {
            uint atom = InternAtom(connection, "_MOTIF_WM_HINTS");
            Check(connection, xcb_change_property_checked(connection, 0, window, atom, atom, 32, 5, pointer), "set window decorations");
        }
    }

    internal static void SendClientMessage(nint connection, uint root, uint window, uint messageType,
        uint first, uint second, uint third, uint fourth, uint fifth)
    {
        byte[] message = new byte[32];
        message[0] = 33;
        message[1] = 32;
        fixed (byte* pointer = message)
        {
            Marshal.WriteInt32((nint)pointer, 4, unchecked((int)window));
            Marshal.WriteInt32((nint)pointer, 8, unchecked((int)messageType));
            Marshal.WriteInt32((nint)pointer, 12, unchecked((int)first));
            Marshal.WriteInt32((nint)pointer, 16, unchecked((int)second));
            Marshal.WriteInt32((nint)pointer, 20, unchecked((int)third));
            Marshal.WriteInt32((nint)pointer, 24, unchecked((int)fourth));
            Marshal.WriteInt32((nint)pointer, 28, unchecked((int)fifth));
            Check(connection, xcb_send_event_checked(connection, 0, root, (1u << 19) | (1u << 20), pointer), "send window-manager request");
        }
    }

    internal static PointerSnapshot QueryPointer(nint connection, uint window)
    {
        Cookie cookie = xcb_query_pointer(connection, window);
        nint error = 0;
        nint reply = xcb_query_pointer_reply(connection, cookie, &error);
        if (error != 0) NativeMemory.Free((void*)error);
        if (reply == 0) throw new InvalidOperationException("X11 could not report the current pointer position.");
        var result = new PointerSnapshot(Marshal.ReadByte(reply, 1) != 0,
            Marshal.ReadInt16(reply, 16), Marshal.ReadInt16(reply, 18),
            Marshal.ReadInt16(reply, 20), Marshal.ReadInt16(reply, 22));
        NativeMemory.Free((void*)reply);
        return result;
    }

    internal static void GrabPointer(nint connection, uint window)
    {
        const uint pointerEventMask = ButtonPress | ButtonRelease | EnterWindow | LeaveWindow | PointerMotion;
        Cookie cookie = xcb_grab_pointer(connection, 0, window, pointerEventMask, 1, 1, 0, 0, 0);
        nint error = 0;
        nint reply = xcb_grab_pointer_reply(connection, cookie, &error);
        if (error != 0) NativeMemory.Free((void*)error);
        if (reply == 0) throw new InvalidOperationException("X11 did not return a pointer grab result.");

        byte status = Marshal.ReadByte(reply, 1);
        NativeMemory.Free((void*)reply);
        if (status != 0) throw new InvalidOperationException($"X11 could not capture the pointer (grab status {status}).");
    }
    internal static void UngrabPointer(nint connection, uint time = 0) =>
        Check(connection, xcb_ungrab_pointer_checked(connection, time), "release pointer grab");

    internal static void Map(nint connection, uint window) =>
        Check(connection, xcb_map_window_checked(connection, window), "map window");

    internal static void Destroy(nint connection, uint window) =>
        Check(connection, xcb_destroy_window_checked(connection, window), "destroy window");

    internal static void Resize(nint connection, uint window, ushort width, ushort height)
    {
        uint[] values = [width, height];
        fixed (uint* valuePointer = values)
        {
            Check(connection, xcb_configure_window_checked(connection, window, 12, valuePointer), "resize window");
        }
    }

    internal static void FreeGraphicsContext(nint connection, uint graphicsContext) =>
        Check(connection, xcb_free_gc_checked(connection, graphicsContext), "release graphics context");

    internal static void Check(nint connection, uint sequence, string operation)
    {
        nint error = xcb_request_check(connection, new Cookie(sequence));
        if (error == 0) return;

        byte errorCode = Marshal.ReadByte(error, 1);
        NativeMemory.Free((void*)error);
        throw new InvalidOperationException($"X11 {operation} failed (protocol error {errorCode}).");
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Screen
    {
        internal uint Root, DefaultColormap, WhitePixel, BlackPixel, CurrentInputMasks;
        internal ushort WidthInPixels, HeightInPixels, WidthInMillimetres, HeightInMillimetres;
        internal ushort MinInstalledMaps, MaxInstalledMaps;
        internal uint RootVisual;
        internal byte BackingStores, SaveUnders, RootDepth, AllowedDepthsLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Iterator { internal nint Data; internal int Remaining, Index; }

    internal readonly record struct PointerSnapshot(bool SameScreen, int RootX, int RootY, int WindowX, int WindowY);

    [StructLayout(LayoutKind.Sequential)]
    private struct Cookie { internal uint Sequence; internal Cookie(uint sequence) => Sequence = sequence; }

    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_connect(nint name, out int screen);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] internal static extern void xcb_disconnect(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] internal static extern int xcb_connection_has_error(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] internal static extern int xcb_get_file_descriptor(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_get_setup(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Iterator xcb_setup_roots_iterator(nint setup);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern void xcb_screen_next(ref Iterator iterator);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] internal static extern nint xcb_poll_for_event(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] internal static extern int xcb_flush(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] internal static extern uint xcb_generate_id(nint connection);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_create_window_checked(nint c, byte depth, uint id, uint parent, short x, short y, ushort width, ushort height, ushort border, ushort kind, uint visual, uint mask, uint* values);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_create_gc_checked(nint c, uint gc, uint drawable, uint mask, uint* values);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_free_gc_checked(nint c, uint gc);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_put_image_checked(nint c, byte format, uint drawable, uint gc, ushort width, ushort height, short x, short y, byte pad, byte depth, uint length, byte* data);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_change_property_checked(nint c, byte mode, uint window, uint property, uint type, byte format, uint length, void* data);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_send_event_checked(nint c, byte propagate, uint destination, uint eventMask, byte* eventData);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Cookie xcb_grab_pointer(nint c, byte ownerEvents, uint grabWindow, uint eventMask, byte pointerMode, byte keyboardMode, uint confineTo, uint cursor, uint time);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_grab_pointer_reply(nint c, Cookie cookie, nint* error);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_ungrab_pointer_checked(nint c, uint time);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_map_window_checked(nint c, uint window);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_destroy_window_checked(nint c, uint window);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern uint xcb_configure_window_checked(nint c, uint window, ushort mask, uint* values);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_request_check(nint c, Cookie cookie);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Cookie xcb_intern_atom(nint c, byte onlyIfExists, ushort length, byte* name);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_intern_atom_reply(nint c, Cookie cookie, nint* error);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Cookie xcb_query_pointer(nint c, uint window);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern Cookie xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint longOffset, uint longLength);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_get_property_reply(nint c, Cookie cookie, nint* error);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_query_pointer_reply(nint c, Cookie cookie, nint* error);
}
