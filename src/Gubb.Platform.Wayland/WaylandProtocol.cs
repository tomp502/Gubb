using System.Runtime.InteropServices;

namespace Gubb.Platform.Wayland;

// Hand-pinned v1 xdg-shell / xdg-decoration wire declarations. Core descriptors
// come from libwayland itself. No generated bindings or native shim is involved.
internal static unsafe class WaylandProtocol
{
    internal const string Library = "libwayland-client.so.0";
    private static readonly nint LibraryHandle = NativeLibrary.Load(Library);
    internal static readonly nint Registry = Core("wl_registry");
    internal static readonly nint Compositor = Core("wl_compositor");
    internal static readonly nint Surface = Core("wl_surface");
    internal static readonly nint Seat = Core("wl_seat");
    internal static readonly nint Pointer = Core("wl_pointer");
    internal static readonly nint Keyboard = Core("wl_keyboard");
    internal static readonly nint DataDeviceManager = Core("wl_data_device_manager");
    internal static readonly nint DataDevice = Core("wl_data_device");
    internal static readonly nint DataSource = Core("wl_data_source");
    internal static readonly nint DataOffer = Core("wl_data_offer");
    internal static readonly nint Shm = Core("wl_shm");
    internal static readonly nint ShmPool = Core("wl_shm_pool");
    internal static readonly nint Buffer = Core("wl_buffer");
    internal static readonly nint Output = Core("wl_output");
    internal static readonly nint Callback = Core("wl_callback");
    internal static readonly nint Subcompositor = Core("wl_subcompositor");
    internal static readonly nint Subsurface = Core("wl_subsurface");
    internal static readonly nint Region = Core("wl_region");
    internal static readonly nint WmBase = Descriptor("xdg_wm_base");
    internal static readonly nint XdgSurface = Descriptor("xdg_surface");
    internal static readonly nint Toplevel = Descriptor("xdg_toplevel");
    internal static readonly nint DecorationManager = Descriptor("zxdg_decoration_manager_v1");
    internal static readonly nint Decoration = Descriptor("zxdg_toplevel_decoration_v1");
    internal static readonly nint XdgExporterV2 = Descriptor("zxdg_exporter_v2");
    internal static readonly nint XdgExportedV2 = Descriptor("zxdg_exported_v2");

    static WaylandProtocol()
    {
        Set(WmBase, [Msg("destroy", ""), Msg("create_positioner", "n"), Msg("get_xdg_surface", "no", XdgSurface, Surface), Msg("pong", "u")], [Msg("ping", "u")]);
        Set(XdgSurface, [Msg("destroy", ""), Msg("get_toplevel", "n", Toplevel), Msg("get_popup", "n?oo"), Msg("set_window_geometry", "iiii"), Msg("ack_configure", "u")], [Msg("configure", "u")]);
        Set(Toplevel, [Msg("destroy", ""), Msg("set_parent", "?o", Toplevel), Msg("set_title", "s"), Msg("set_app_id", "s"), Msg("show_window_menu", "ouii", Seat, 0, 0, 0), Msg("move", "ou", Seat, 0), Msg("resize", "ouu", Seat, 0, 0), Msg("set_max_size", "ii"), Msg("set_min_size", "ii"), Msg("set_maximized", ""), Msg("unset_maximized", ""), Msg("set_fullscreen", "?o", Output), Msg("unset_fullscreen", ""), Msg("set_minimized", "")], [Msg("configure", "iia"), Msg("close", "")]);
        Set(DecorationManager, [Msg("destroy", ""), Msg("get_toplevel_decoration", "no", Decoration, Toplevel)], []);
        Set(Decoration, [Msg("destroy", ""), Msg("set_mode", "u"), Msg("unset_mode", "")], [Msg("configure", "u")]);
        Set(XdgExporterV2, [Msg("destroy", ""), Msg("export_toplevel", "no", XdgExportedV2, Surface)], []);
        Set(XdgExportedV2, [Msg("destroy", "")], [Msg("handle", "s")]);
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    internal struct Arg
    {
        [FieldOffset(0)] internal nint Pointer;
        [FieldOffset(0)] internal uint Unsigned;
        [FieldOffset(0)] internal int Signed;
        internal static Arg P(nint value) => new() { Pointer = value };
        internal static Arg U(uint value) => new() { Unsigned = value };
        internal static Arg I(int value) => new() { Signed = value };
    }

    [StructLayout(LayoutKind.Sequential)] private struct Interface
    {
        internal nint Name; internal int Version; internal int MethodCount;
        internal nint Methods; internal int EventCount; internal nint Events;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Message
    {
        internal nint Name; internal nint Signature; internal nint Types;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Array
    {
        internal nuint Size; internal nuint Allocated; internal nint Data;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct PollFd
    {
        internal int Fd; internal short Events; internal short Revents;
    }

    private static nint Core(string name) => NativeLibrary.GetExport(LibraryHandle, name + "_interface");
    private static nint Descriptor(string name)
    {
        Interface* value = (Interface*)NativeMemory.AllocZeroed((nuint)sizeof(Interface));
        value->Name = Marshal.StringToCoTaskMemUTF8(name);
        value->Version = 1;
        return (nint)value;
    }
    private static Message Msg(string name, string signature, params nint[] types)
    {
        // libwayland indexes this by argument, including primitive arguments.
        int count = signature.Count(c => "iufsonah".Contains(c));
        nint* table = (nint*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, count) * sizeof(nint)));
        for (int i = 0; i < types.Length; i++) table[i] = types[i];
        return new() { Name = Marshal.StringToCoTaskMemUTF8(name), Signature = Marshal.StringToCoTaskMemUTF8(signature), Types = (nint)table };
    }
    private static nint Messages(Message[] messages)
    {
        Message* table = (Message*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, messages.Length) * sizeof(Message)));
        for (int i = 0; i < messages.Length; i++) table[i] = messages[i];
        return (nint)table;
    }
    private static void Set(nint descriptor, Message[] methods, Message[] events)
    {
        Interface* value = (Interface*)descriptor;
        value->MethodCount = methods.Length; value->Methods = Messages(methods);
        value->EventCount = events.Length; value->Events = Messages(events);
    }

    internal static nint Request(nint proxy, uint opcode, nint resultInterface = 0, uint version = 0, params ReadOnlySpan<Arg> args)
    {
        fixed (Arg* arguments = args)
            return wl_proxy_marshal_array_flags(proxy, opcode, resultInterface,
                version == 0 ? wl_proxy_get_version(proxy) : version, 0, args.IsEmpty ? null : arguments);
    }
    internal static void Destroy(ref nint proxy, bool protocolDestructor = true)
    {
        if (proxy == 0) return;
        if (protocolDestructor) wl_proxy_marshal_array_flags(proxy, 0, 0, wl_proxy_get_version(proxy), 1, null);
        else wl_proxy_destroy(proxy);
        proxy = 0;
    }
    internal static void Destroy(ref nint proxy, uint destructorOpcode)
    {
        if (proxy == 0) return;
        wl_proxy_marshal_array_flags(proxy, destructorOpcode, 0, wl_proxy_get_version(proxy), 1, null);
        proxy = 0;
    }
    internal static void Text(nint proxy, uint opcode, string value)
    {
        nint text = Marshal.StringToCoTaskMemUTF8(value);
        try { Request(proxy, opcode, args: [Arg.P(text)]); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    internal static Exception DisplayError(nint display, string operation)
    {
        int error = wl_display_get_error(display);
        uint protocolError = wl_display_get_protocol_error(display, out nint protocolInterface, out uint objectId);
        return new InvalidOperationException($"Failed to {operation}: display errno {error}, protocol {ProtocolName(protocolInterface)}, object {objectId}, protocol error {protocolError}.");
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern nint wl_display_connect(nint name);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void wl_display_disconnect(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int wl_display_dispatch_pending(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int wl_display_prepare_read(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int wl_display_read_events(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void wl_display_cancel_read(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, SetLastError = true)] internal static extern int wl_display_flush(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int wl_display_get_fd(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int wl_display_get_error(nint display);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern uint wl_display_get_protocol_error(nint display, out nint protocolInterface, out uint objectId);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint wl_proxy_marshal_array_flags(nint proxy, uint opcode, nint protocolInterface, uint version, uint flags, Arg* args);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern uint wl_proxy_get_version(nint proxy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern uint wl_proxy_get_id(nint proxy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void wl_proxy_destroy(nint proxy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int wl_proxy_add_listener(nint proxy, nint callbacks, nint data);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] internal static extern int poll(ref PollFd fds, nuint count, int timeout);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] internal static extern int poll([In, Out] PollFd[] fds, nuint count, int timeout);

    internal static string ProtocolName(nint protocolInterface) => protocolInterface == 0 ? "unknown" : Marshal.PtrToStringUTF8(((Interface*)protocolInterface)->Name) ?? "unknown";
}
