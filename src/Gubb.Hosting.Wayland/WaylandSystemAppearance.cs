using System.Runtime.InteropServices;
using Gubb.Hosting;

namespace Gubb.Hosting.Wayland;

/// <summary>Reads the optional desktop colour preference from the user's Settings portal.</summary>
internal sealed class WaylandSystemAppearance : IDisposable
{
    private const string BusName = "org.freedesktop.portal.Desktop";
    private const string ObjectPath = "/org/freedesktop/portal/desktop";
    private const string InterfaceName = "org.freedesktop.portal.Settings";
    private const string Namespace = "org.freedesktop.appearance";
    private const string Key = "color-scheme";
    private const ulong NoTimeout = ulong.MaxValue;

    private readonly nint bus;
    private readonly MessageHandler signalHandler;
    private nint slot;
    private UiSystemAppearance current = UiSystemAppearance.Unavailable;
    private UiSystemAppearance? pending;
    private bool disposed;

    private WaylandSystemAppearance(nint bus)
    {
        this.bus = bus;
        signalHandler = HandleSettingChanged;
    }

    internal static WaylandSystemAppearance? TryCreate()
    {
        nint bus = 0;
        WaylandSystemAppearance? result = null;
        try
        {
            Check(sd_bus_open_user(out bus), "connect to the user message bus");
            result = new WaylandSystemAppearance(bus);
            bus = 0;
            string match = $"type='signal',sender='{BusName}',path='{ObjectPath}',interface='{InterfaceName}',member='SettingChanged'";
            Check(sd_bus_add_match(result.bus, out result.slot, match, result.signalHandler, 0), "subscribe to desktop appearance changes");
            UiSystemAppearance initial = result.ReadInitialValue();
            if (result.pending is null) result.current = initial;
            return result;
        }
        catch
        {
            result?.Dispose();
            if (bus != 0) sd_bus_unref(bus);
            return null;
        }
    }

    internal UiSystemAppearance Read() => current;

    internal bool TryTakeChange(out UiSystemAppearance appearance)
    {
        if (pending is { } next)
        {
            pending = null;
            appearance = next;
            return true;
        }

        appearance = UiSystemAppearance.Unavailable;
        return false;
    }

    internal int Descriptor => checked((int)Check(sd_bus_get_fd(bus), "get the user message bus descriptor"));
    internal short Events => checked((short)Check(sd_bus_get_events(bus), "get user message bus events"));

    internal int TimeoutMilliseconds
    {
        get
        {
            try
            {
                int result = sd_bus_get_timeout(bus, out ulong deadlineUsec);
                if (result < 0 || deadlineUsec == NoTimeout) return -1;

                ulong nowUsec = MonotonicMicroseconds();
                if (deadlineUsec <= nowUsec) return 0;
                ulong remainingUsec = deadlineUsec - nowUsec;
                ulong milliseconds = remainingUsec / 1000 + (remainingUsec % 1000 == 0 ? 0UL : 1UL);
                return (int)Math.Min(milliseconds, int.MaxValue);
            }
            catch { return -1; }
        }
    }

    /// <summary>Processes bus traffic until libsystemd reports that the connection is idle.</summary>
    internal void ProcessPending()
    {
        if (disposed) return;
        while (true)
        {
            int result = sd_bus_process(bus, 0);
            if (result < 0) throw new InvalidOperationException($"Processing the desktop appearance message bus failed with {result}.");
            if (result == 0) return;
        }
    }

    private UiSystemAppearance ReadInitialValue()
    {
        nint request = 0;
        nint reply = 0;
        try
        {
            Check(sd_bus_message_new_method_call(bus, out request, BusName, ObjectPath, InterfaceName, "ReadAll"), "create the Settings.ReadAll request");
            Check(sd_bus_message_open_container(request, (byte)'a', "s"), "open the Settings.ReadAll namespace list");
            AppendString(request, Namespace);
            Check(sd_bus_message_close_container(request), "close the Settings.ReadAll namespace list");
            Check(sd_bus_call(bus, request, 2_000_000, 0, out reply), "read the desktop colour preference");
            return ReadColourScheme(reply);
        }
        catch
        {
            return UiSystemAppearance.Unavailable;
        }
        finally
        {
            if (reply != 0) sd_bus_message_unref(reply);
            if (request != 0) sd_bus_message_unref(request);
        }
    }

    private static UiSystemAppearance ReadColourScheme(nint message)
    {
        if (sd_bus_message_enter_container(message, (byte)'a', "{sa{sv}}") <= 0) return UiSystemAppearance.Unavailable;
        UiSystemAppearance appearance = UiSystemAppearance.Unavailable;
        while (true)
        {
            int enteredNamespace = sd_bus_message_enter_container(message, (byte)'e', "sa{sv}");
            if (enteredNamespace == 0) break;
            if (enteredNamespace < 0) return UiSystemAppearance.Unavailable;

            string? section = ReadString(message);
            if (section is null) return UiSystemAppearance.Unavailable;
            bool isAppearance = string.Equals(section, Namespace, StringComparison.Ordinal);
            if (sd_bus_message_enter_container(message, (byte)'a', "{sv}") <= 0) return UiSystemAppearance.Unavailable;
            while (true)
            {
                int enteredSetting = sd_bus_message_enter_container(message, (byte)'e', "sv");
                if (enteredSetting == 0) break;
                if (enteredSetting < 0) return UiSystemAppearance.Unavailable;

                string? key = ReadString(message);
                if (key is null) return UiSystemAppearance.Unavailable;
                if (isAppearance && string.Equals(key, Key, StringComparison.Ordinal))
                {
                    appearance = ReadVariantScheme(message);
                }
                else if (sd_bus_message_skip(message, "v") < 0)
                {
                    return UiSystemAppearance.Unavailable;
                }

                if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
            }

            if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
            if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
        }

        if (sd_bus_message_exit_container(message) < 0) return UiSystemAppearance.Unavailable;
        return appearance;
    }

    private static UiSystemAppearance ReadVariantScheme(nint message)
    {
        if (sd_bus_message_enter_container(message, (byte)'v', "u") <= 0) return UiSystemAppearance.Unavailable;
        uint value = 0;
        int read = sd_bus_message_read_basic(message, (byte)'u', out value);
        if (sd_bus_message_exit_container(message) < 0 || read <= 0) return UiSystemAppearance.Unavailable;
        return Map(value);
    }

    internal static UiSystemAppearance Map(uint value) => value switch
    {
        1 => UiSystemAppearance.Dark,
        2 => UiSystemAppearance.Light,
        _ => UiSystemAppearance.NoPreference
    };

    private int HandleSettingChanged(nint message, nint userdata, nint error)
    {
        try
        {
            if (!string.Equals(ReadString(message), Namespace, StringComparison.Ordinal)) return 0;
            if (!string.Equals(ReadString(message), Key, StringComparison.Ordinal)) return 0;
            UiSystemAppearance next = ReadVariantScheme(message);
            current = next;
            pending = next;
            return 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string? ReadString(nint message)
    {
        nint value = 0;
        int result = sd_bus_message_read_basic(message, (byte)'s', out value);
        return result > 0 && value != 0 ? Marshal.PtrToStringUTF8(value) : null;
    }

    private static void AppendString(nint message, string value)
    {
        nint text = Marshal.StringToCoTaskMemUTF8(value);
        try { Check(sd_bus_message_append_basic(message, (byte)'s', text), "append a Settings.ReadAll namespace"); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    private static ulong MonotonicMicroseconds()
    {
        if (clock_gettime(1, out Timespec time) != 0)
            throw new InvalidOperationException("Reading the monotonic clock for the desktop message bus failed.");
        return checked((ulong)time.Seconds * 1_000_000 + (ulong)time.Nanoseconds / 1000);
    }

    private static long Check(int result, string operation)
    {
        if (result < 0) throw new InvalidOperationException($"Could not {operation}: {result}.");
        return result;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (slot != 0) sd_bus_slot_unref(slot);
        sd_bus_unref(bus);
        GC.KeepAlive(signalHandler);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        internal long Seconds;
        internal long Nanoseconds;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MessageHandler(nint message, nint userdata, nint error);

    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_open_user(out nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_unref(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_slot_unref(nint slot);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_add_match(nint bus, out nint slot, [MarshalAs(UnmanagedType.LPUTF8Str)] string match, MessageHandler handler, nint userdata);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_process(nint bus, nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_fd(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_events(nint bus);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_get_timeout(nint bus, out ulong timeoutUsec);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_new_method_call(nint bus, out nint message, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string interfaceName, [MarshalAs(UnmanagedType.LPUTF8Str)] string member);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_open_container(nint message, byte type, [MarshalAs(UnmanagedType.LPUTF8Str)] string contents);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_close_container(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_append_basic(nint message, byte type, nint value);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_call(nint bus, nint message, ulong timeoutUsec, nint error, out nint reply);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint sd_bus_message_unref(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_enter_container(nint message, byte type, [MarshalAs(UnmanagedType.LPUTF8Str)] string? contents);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_exit_container(nint message);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_read_basic(nint message, byte type, out nint value);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_read_basic(nint message, byte type, out uint value);
    [DllImport("libsystemd.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int sd_bus_message_skip(nint message, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)] private static extern int clock_gettime(int clock, out Timespec time);
}
