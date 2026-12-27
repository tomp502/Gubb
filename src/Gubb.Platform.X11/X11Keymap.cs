using System.Runtime.InteropServices;
using System.Text;

namespace Gubb.Platform.X11;

internal readonly record struct X11KeyMapping(uint InputCode, uint NativeCode, uint Keysym,
    string Text, uint ShiftedKeysym, string ShiftedText);

internal sealed unsafe class X11Keymap : IDisposable
{
    private readonly nint context;
    private nint keymap;
    private nint state;
    private readonly nint composeTable;
    private readonly nint composeState;
    private readonly int deviceId;
    private readonly nint connection;
    internal byte EventBase { get; }

    internal X11Keymap(nint connection)
    {
        this.connection = connection;
        try
        {
            if (xkb_x11_setup_xkb_extension(connection, 1, 0, 0, out _, out _, out byte eventBase, out _) == 0)
                throw new NotSupportedException("The X server does not provide the XKB extension required for X11 keyboard input.");
            EventBase = eventBase;
            deviceId = xkb_x11_get_core_keyboard_device_id(connection);
            if (deviceId < 0) throw new NotSupportedException("XKB did not provide an active core keyboard device for this X11 connection.");
            context = xkb_context_new(0);
            if (context == 0) throw new InvalidOperationException("xkb_context_new failed.");
            keymap = xkb_x11_keymap_new_from_device(context, connection, deviceId, 0);
            if (keymap == 0) throw new NotSupportedException("XKB could not read the active X11 keyboard map.");
            state = xkb_x11_state_new_from_device(keymap, connection, deviceId);
            if (state == 0) throw new InvalidOperationException("XKB could not create state for the active X11 keyboard.");
            XcbCookie cookie = xcb_xkb_select_events_checked(connection, checked((ushort)deviceId), 7, 0, 7, 0xff, 0xff, 0);
            nint requestError = xcb_request_check(connection, cookie);
            if (requestError != 0)
            {
                byte errorCode = Marshal.ReadByte(requestError, 1);
                NativeMemory.Free((void*)requestError);
                throw new NotSupportedException($"XKB could not subscribe to active keyboard map changes on this X11 connection (protocol error {errorCode}).");
            }
            string locale = Environment.GetEnvironmentVariable("LC_ALL") ?? Environment.GetEnvironmentVariable("LC_CTYPE") ??
                Environment.GetEnvironmentVariable("LANG") ?? "C";
            composeTable = xkb_compose_table_new_from_locale(context, locale, 0);
            if (composeTable != 0) composeState = xkb_compose_state_new(composeTable, 0);
            if (composeTable != 0 && composeState == 0)
                throw new InvalidOperationException($"xkb_compose_state_new failed for locale {locale}.");
        }
        catch (DllNotFoundException error)
        {
            Dispose();
            throw new PlatformNotSupportedException("X11 keyboard input requires libxkbcommon-x11.so.0, libxkbcommon.so.0 and libxcb-xkb.so.1 (install libxkbcommon-x11-0 and libxcb-xkb1).", error);
        }
        catch { Dispose(); throw; }
    }

    internal bool Shift => ModifierActive("Shift");
    internal bool Control => ModifierActive("Control");
    internal bool Alt => ModifierActive("Mod1");
    internal bool Super => ModifierActive("Mod4");
    internal bool LevelThree => ModifierActive("ISO_Level3_Shift");
    internal bool CapsLock => ModifierActive("Lock");
    internal bool NumLock => ModifierActive("Mod2");
    internal bool ScrollLock => ModifierActive("ScrollLock");

    internal X11KeyResult UpdateKey(byte nativeCode, bool down)
    {
        uint keycode = nativeCode;
        uint keysym = xkb_state_key_get_one_sym(state, keycode);
        string? text = null;
        if (down && keysym != 0 && composeState != 0)
        {
            _ = xkb_compose_state_feed(composeState, keysym);
            int status = xkb_compose_state_get_status(composeState);
            if (status == 1) return new(keysym, null);
            if (status == 2) text = ReadComposeText();
            else if (status == 3) xkb_compose_state_reset(composeState);
        }

        text ??= down ? ReadKeyText(keycode) : null;
        return new(keysym, text);
    }

    internal void ProcessXkbEvent(byte subtype, nint eventData)
    {
        if (subtype is 0 or 1)
        {
            Refresh();
        }
        else if (subtype == 2)
        {
            ApplyStateNotify(eventData);
        }
    }

    private void ApplyStateNotify(nint eventData)
    {
        uint depressedModifiers = Marshal.ReadByte(eventData, 10);
        uint latchedModifiers = Marshal.ReadByte(eventData, 11);
        uint lockedModifiers = Marshal.ReadByte(eventData, 12);
        uint depressedLayout = unchecked((uint)Marshal.ReadInt16(eventData, 14));
        uint latchedLayout = unchecked((uint)Marshal.ReadInt16(eventData, 16));
        uint lockedLayout = Marshal.ReadByte(eventData, 18);
        xkb_state_update_mask(state, depressedModifiers, latchedModifiers, lockedModifiers,
            depressedLayout, latchedLayout, lockedLayout);
    }
    internal void RefreshState()
    {
        nint nextState = xkb_x11_state_new_from_device(keymap, connection, deviceId);
        if (nextState == 0)
            throw new InvalidOperationException("XKB could not refresh the active X11 keyboard state.");

        xkb_state_unref(state);
        state = nextState;
        if (composeState != 0) xkb_compose_state_reset(composeState);
    }

    private void Refresh()
    {
        nint nextKeymap = xkb_x11_keymap_new_from_device(context, connection, deviceId, 0);
        if (nextKeymap == 0) throw new InvalidOperationException("XKB could not refresh the active X11 keyboard map.");
        nint nextState = xkb_x11_state_new_from_device(nextKeymap, connection, deviceId);
        if (nextState == 0)
        {
            xkb_keymap_unref(nextKeymap);
            throw new InvalidOperationException("XKB could not refresh the active X11 keyboard state.");
        }
        xkb_state_unref(state);
        xkb_keymap_unref(keymap);
        keymap = nextKeymap;
        state = nextState;
        if (composeState != 0) xkb_compose_state_reset(composeState);
    }

    internal X11KeyMapping[] ReadMappings()
    {
        uint minimum = xkb_keymap_min_keycode(keymap);
        uint maximum = xkb_keymap_max_keycode(keymap);
        var mappings = new List<X11KeyMapping>(checked((int)(maximum - minimum + 1)));
        for (uint keycode = minimum; keycode <= maximum; keycode++)
        {
            if (keycode > byte.MaxValue) continue;
            uint layout = xkb_state_key_get_layout(state, keycode);
            uint plain = ReadLevelKeysym(keycode, layout, 0);
            uint shifted = ReadLevelKeysym(keycode, layout, 1);
            mappings.Add(new(keycode - 8, keycode, plain, ReadKeysymText(plain), shifted, ReadKeysymText(shifted)));
        }
        return [.. mappings];
    }

    private bool ModifierActive(string name) => xkb_state_mod_name_is_active(state, name, 1 << 3) > 0;

    private string? ReadKeyText(uint keycode)
    {
        byte* buffer = stackalloc byte[32];
        int length = xkb_state_key_get_utf8(state, keycode, buffer, 32);
        return length <= 0 ? null : Marshal.PtrToStringUTF8((nint)buffer, Math.Min(length, 32));
    }

    private string? ReadComposeText()
    {
        byte* buffer = stackalloc byte[64];
        int length = xkb_compose_state_get_utf8(composeState, buffer, 64);
        string? text = length <= 0 ? null : Marshal.PtrToStringUTF8((nint)buffer, Math.Min(length, 64));
        xkb_compose_state_reset(composeState);
        return text;
    }

    private uint ReadLevelKeysym(uint keycode, uint layout, uint level)
    {
        nint symbols = 0;
        int count = xkb_keymap_key_get_syms_by_level(keymap, keycode, layout, level, &symbols);
        return count <= 0 ? 0 : unchecked((uint)Marshal.ReadInt32(symbols));
    }

    private static string ReadKeysymText(uint keysym)
    {
        if (keysym is >= 0x20 and <= 0x7e or >= 0xa0 and <= 0xff) return char.ConvertFromUtf32((int)keysym);
        if ((keysym & 0xff000000) == 0x01000000)
        {
            int codepoint = checked((int)(keysym & 0x00ffffff));
            return Rune.IsValid(codepoint) ? new Rune(codepoint).ToString() : string.Empty;
        }
        return string.Empty;
    }

    public void Dispose()
    {
        if (composeState != 0) xkb_compose_state_unref(composeState);
        if (composeTable != 0) xkb_compose_table_unref(composeTable);
        if (state != 0) xkb_state_unref(state);
        if (keymap != 0) xkb_keymap_unref(keymap);
        if (context != 0) xkb_context_unref(context);
    }

    [DllImport("libxkbcommon-x11.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_x11_setup_xkb_extension(nint connection, ushort major, ushort minor, uint flags, out ushort majorOut, out ushort minorOut, out byte eventBase, out byte errorBase);
    [DllImport("libxkbcommon-x11.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_x11_get_core_keyboard_device_id(nint connection);
    [DllImport("libxkbcommon-x11.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_x11_keymap_new_from_device(nint context, nint connection, int deviceId, uint flags);
    [DllImport("libxkbcommon-x11.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_x11_state_new_from_device(nint keymap, nint connection, int deviceId);
    [StructLayout(LayoutKind.Sequential)] private readonly struct XcbCookie { internal readonly uint Sequence; internal XcbCookie(uint sequence) => Sequence = sequence; }
    [DllImport("libxcb-xkb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern XcbCookie xcb_xkb_select_events_checked(nint connection, ushort deviceSpec, ushort affectWhich, ushort clear, ushort selectAll, ushort affectMap, ushort map, nint details);
    [DllImport("libxcb.so.1", CallingConvention = CallingConvention.Cdecl)] private static extern nint xcb_request_check(nint connection, XcbCookie cookie);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_context_new(uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_context_unref(nint context);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_keymap_unref(nint keymap);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_state_unref(nint state);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_keymap_min_keycode(nint keymap);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_keymap_max_keycode(nint keymap);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_keymap_key_get_syms_by_level(nint keymap, uint keycode, uint layout, uint level, nint* symbols);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_key_get_layout(nint state, uint keycode);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_key_get_one_sym(nint state, uint keycode);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_update_mask(nint state, uint depressedModifiers, uint latchedModifiers, uint lockedModifiers, uint depressedLayout, uint latchedLayout, uint lockedLayout);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_state_key_get_utf8(nint state, uint keycode, byte* buffer, nuint size);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private static extern int xkb_state_mod_name_is_active(nint state, string name, uint type);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_compose_table_unref(nint table);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private static extern nint xkb_compose_table_new_from_locale(nint context, string locale, uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_compose_state_new(nint table, uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_compose_state_unref(nint state);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_compose_state_feed(nint state, uint keysym);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_compose_state_get_status(nint state);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_compose_state_get_utf8(nint state, byte* buffer, nuint size);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_compose_state_reset(nint state);
}

internal readonly record struct X11KeyResult(uint Keysym, string? Text);
