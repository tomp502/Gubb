using System.Runtime.InteropServices;

namespace Gubb.Platform.Wayland;

// Character input comes from the compositor keymap and its modifier state.
internal sealed class WaylandKeymap : IDisposable
{
    private nint context, keymap, state, composeTable, composeState;
    private string? composeLocale;
    private uint modifierGroup;
    private bool hasModifierGroup;

    internal void Replace(uint format, int fd, uint size)
    {
        nint memory = new(-1);
        try
        {
            if (format != 1 || size == 0) throw new NotSupportedException($"Unsupported Wayland keymap format {format}, size {size}.");
            memory = mmap(0, size, 1, 2, fd, 0);
            if (memory == new nint(-1)) throw new InvalidOperationException($"Mapping Wayland keymap failed: errno {Marshal.GetLastPInvokeError()}.");
            if (Marshal.ReadByte(memory, checked((int)size - 1)) != 0) throw new InvalidOperationException("Wayland keymap lacks its required null terminator.");
            if (context == 0) context = xkb_context_new(0);
            if (context == 0) throw new InvalidOperationException("xkb_context_new failed.");
            nint nextKeymap = xkb_keymap_new_from_string(context, memory, 1, 0);
            if (nextKeymap == 0) throw new InvalidOperationException("xkb_keymap_new_from_string rejected the compositor keymap.");
            nint nextState = xkb_state_new(nextKeymap);
            if (nextState == 0) { xkb_keymap_unref(nextKeymap); throw new InvalidOperationException("xkb_state_new failed."); }
            nint nextComposeTable = 0, nextComposeState = 0;
            string nextLocale = CurrentComposeLocale();
            try
            {
                nextComposeTable = xkb_compose_table_new_from_locale(context, nextLocale, 0);
                // Some valid locales, including the C locale, have no compose table.
                if (nextComposeTable != 0)
                {
                    nextComposeState = xkb_compose_state_new(nextComposeTable, 0);
                    if (nextComposeState == 0) throw new InvalidOperationException("xkb_compose_state_new failed.");
                }
            }
            catch
            {
                if (nextComposeState != 0) xkb_compose_state_unref(nextComposeState);
                if (nextComposeTable != 0) xkb_compose_table_unref(nextComposeTable);
                xkb_state_unref(nextState);
                xkb_keymap_unref(nextKeymap);
                throw;
            }
            if (state != 0) xkb_state_unref(state);
            if (keymap != 0) xkb_keymap_unref(keymap);
            state = nextState; keymap = nextKeymap;
            if (composeState != 0) xkb_compose_state_unref(composeState);
            if (composeTable != 0) xkb_compose_table_unref(composeTable);
            composeTable = nextComposeTable; composeState = nextComposeState; composeLocale = nextLocale;
            hasModifierGroup = false;
        }
        finally
        {
            if (memory != new nint(-1)) munmap(memory, size);
            close(fd);
        }
    }

    internal static void Discard(int fd) => close(fd);

    internal bool IsSpace(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0x20;
    internal bool IsRepeatable(uint evdevKey) => keymap != 0 && xkb_keymap_key_repeats(keymap, checked(evdevKey + 8)) != 0;
    internal uint KeysymForKey(uint evdevKey) => state == 0 ? 0 : xkb_state_key_get_one_sym(state, checked(evdevKey + 8));
    internal (uint Code, uint Keysym, string Text, uint ShiftedKeysym, string ShiftedText)[] TestingMappings()
    {
        if (keymap == 0 || state == 0) return [];

        nint shiftedState = xkb_state_new(keymap);
        if (shiftedState == 0)
            throw new InvalidOperationException("xkb_state_new failed while observing shifted testing keys.");

        try
        {
            uint lockedModifiers = xkb_state_serialize_mods(state, 1u << 2);
            uint layout = xkb_state_serialize_layout(state, 1u << 7);
            uint shiftIndex = xkb_keymap_mod_get_index(keymap, "Shift");
            uint shiftMask = shiftIndex < 32 ? 1u << checked((int)shiftIndex) : 0;
            xkb_state_update_mask(shiftedState, shiftMask, 0, lockedModifiers, 0, 0, layout);

            var mappings = new (uint Code, uint Keysym, string Text, uint ShiftedKeysym, string ShiftedText)[127];
            for (uint code = 1; code <= mappings.Length; code++)
                mappings[code - 1] = (code, KeysymForKey(code), TextForKey(code),
                    xkb_state_key_get_one_sym(shiftedState, checked(code + 8)), TextForStateKey(shiftedState, code));
            return mappings;
        }
        finally
        {
            xkb_state_unref(shiftedState);
        }
    }

    private static unsafe string TextForStateKey(nint keyState, uint evdevKey)
    {
        const int capacity = 16;
        byte* buffer = stackalloc byte[capacity];
        buffer[0] = 0;
        int length = xkb_state_key_get_utf8(keyState, checked(evdevKey + 8), (nint)buffer, capacity);
        return length > 0 && length < capacity ? Marshal.PtrToStringUTF8((nint)buffer) ?? string.Empty : string.Empty;
    }
    internal bool IsF6(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFFC3;
    internal bool IsF10(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFFC7;
    internal bool IsMenuKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF67;
    internal int FunctionNumber(uint evdevKey)
    {
        uint symbol = KeysymForKey(evdevKey);
        return symbol is >= 0xFFBE and <= 0xFFC9 ? checked((int)(symbol - 0xFFBD)) : 0;
    }
    internal bool IsBackspace(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF08;
    internal bool IsDelete(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFFFF;
    internal bool IsHome(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF50;
    internal bool IsEnd(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF57;
    internal bool IsEscape(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF1B;
    internal bool IsReturn(uint evdevKey)
    {
        if (state == 0)
            return false;

        uint symbol = xkb_state_key_get_one_sym(state, checked(evdevKey + 8));
        return symbol is 0xFF0D or 0xFF8D;
    }
    internal bool IsTab(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0xFF09 or 0xFE20;
    internal bool IsBackTab(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFE20;
    internal bool IsLeft(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF51;
    internal bool IsUp(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF52;
    internal bool IsRight(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF53;
    internal bool IsDown(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) == 0xFF54;
    internal bool IsUndoKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0x007A or 0x005A;
    internal bool IsRedoKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0x0079 or 0x0059;
    internal bool IsSelectAllKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0x0061 or 0x0041;
    internal bool IsCopyKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0x0063 or 0x0043;
    internal bool IsCutKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0x0078 or 0x0058;
    internal bool IsPasteKey(uint evdevKey) => state != 0 && xkb_state_key_get_one_sym(state, checked(evdevKey + 8)) is 0x0076 or 0x0056;
    internal bool HasShiftModifier => state != 0 && xkb_state_mod_name_is_active(state, "Shift", 1u << 3) > 0;
    internal unsafe string TextForKey(uint evdevKey)
    {
        if (state == 0) return string.Empty;
        const int capacity = 16;
        byte* buffer = stackalloc byte[capacity];
        buffer[0] = 0;
        int length = xkb_state_key_get_utf8(state, checked(evdevKey + 8), (nint)buffer, capacity);
        return length > 0 && length < capacity ? Marshal.PtrToStringUTF8((nint)buffer) ?? string.Empty : length >= capacity ? "\uFFFD" : string.Empty;
    }
    internal bool HasPendingCompose => composeState != 0 && xkb_compose_state_get_status(composeState) == 1;
    internal void ResetCompose()
    {
        if (composeState != 0) xkb_compose_state_reset(composeState);
    }
    internal void EnsureComposeLocaleCurrent()
    {
        if (context != 0) RefreshComposeLocale();
    }
    internal unsafe string TextForInputKey(uint evdevKey)
    {
        if (state == 0) return TextForKey(evdevKey);
        RefreshComposeLocale();
        if (composeState == 0) return TextForKey(evdevKey);
        uint symbol = xkb_state_key_get_one_sym(state, checked(evdevKey + 8));
        int feed = xkb_compose_state_feed(composeState, symbol);
        if (feed == 0) return HasPendingCompose ? string.Empty : TextForKey(evdevKey);
        switch (xkb_compose_state_get_status(composeState))
        {
            case 1: // composing
                return string.Empty;
            case 2: // composed
            {
                const int capacity = 256;
                byte* buffer = stackalloc byte[capacity];
                int length = xkb_compose_state_get_utf8(composeState, (nint)buffer, capacity);
                string committed = length > 0 && length < capacity
                    ? Marshal.PtrToStringUTF8((nint)buffer) ?? string.Empty
                    : length >= capacity ? "\uFFFD" : string.Empty;
                ResetCompose();
                return committed;
            }
            case 3: // cancelled; consume the cancelling key.
                ResetCompose();
                return string.Empty;
            default:
                return TextForKey(evdevKey);
        }
    }
    internal bool HasShortcutModifier => state != 0 &&
        (xkb_state_mod_name_is_active(state, "Control", 1u << 3) > 0 ||
         xkb_state_mod_name_is_active(state, "Mod1", 1u << 3) > 0 ||
         xkb_state_mod_name_is_active(state, "Mod4", 1u << 3) > 0);
    internal bool HasControlModifier => state != 0 && xkb_state_mod_name_is_active(state, "Control", 1u << 3) > 0;
    internal bool HasAltModifier => state != 0 && xkb_state_mod_name_is_active(state, "Mod1", 1u << 3) > 0;
    internal bool HasSuperModifier => state != 0 && xkb_state_mod_name_is_active(state, "Mod4", 1u << 3) > 0;
    internal bool HasLevelThreeModifier => state != 0 &&
        (xkb_state_mod_name_is_active(state, "LevelThree", 1u << 3) > 0 ||
         xkb_state_mod_name_is_active(state, "Mod5", 1u << 3) > 0);
    internal bool SafeAltF4
    {
        get
        {
            if (keymap == 0 || state == 0 || HasShiftModifier || HasControlModifier ||
                HasAltModifier || HasSuperModifier || HasLevelThreeModifier)
                return false;

            nint simulatedState = xkb_state_new(keymap);
            if (simulatedState == 0) return false;

            try
            {
                uint lockedModifiers = xkb_state_serialize_mods(state, 1u << 2);
                uint layout = xkb_state_serialize_layout(state, 1u << 7);
                xkb_state_update_mask(simulatedState, 0, 0, lockedModifiers, 0, 0, layout);
                xkb_state_update_key(simulatedState, 56 + 8, 1);

                bool altActive = xkb_state_mod_name_is_active(simulatedState, "Mod1", 1u << 3) > 0;
                bool noOtherModifier = xkb_state_mod_name_is_active(simulatedState, "Shift", 1u << 3) == 0 &&
                    xkb_state_mod_name_is_active(simulatedState, "Control", 1u << 3) == 0 &&
                    xkb_state_mod_name_is_active(simulatedState, "Mod4", 1u << 3) == 0 &&
                    xkb_state_mod_name_is_active(simulatedState, "LevelThree", 1u << 3) == 0 &&
                    xkb_state_mod_name_is_active(simulatedState, "Mod5", 1u << 3) == 0;
                return altActive && noOtherModifier &&
                    xkb_state_key_get_one_sym(simulatedState, 62 + 8) == 0xFFC1;
            }
            finally
            {
                xkb_state_unref(simulatedState);
            }
        }
    }
    internal bool CapsLockLocked => state != 0 && xkb_state_mod_name_is_active(state, "Lock", 1u << 2) > 0;
    internal bool NumLockLocked => state != 0 && xkb_state_mod_name_is_active(state, "NumLock", 1u << 2) > 0;
    internal bool ScrollLockLocked => state != 0 && xkb_state_mod_name_is_active(state, "ScrollLock", 1u << 2) > 0;
    internal void Modifiers(uint depressed, uint latched, uint locked, uint group)
    {
        if (state == 0) return;
        if (hasModifierGroup && modifierGroup != group) ResetCompose();
        modifierGroup = group;
        hasModifierGroup = true;
        xkb_state_update_mask(state, depressed, latched, locked, 0, 0, group);
    }
    public void Dispose()
    {
        if (composeState != 0) { xkb_compose_state_unref(composeState); composeState = 0; }
        if (composeTable != 0) { xkb_compose_table_unref(composeTable); composeTable = 0; }
        if (state != 0) { xkb_state_unref(state); state = 0; }
        if (keymap != 0) { xkb_keymap_unref(keymap); keymap = 0; }
        if (context != 0) { xkb_context_unref(context); context = 0; }
        composeLocale = null;
        hasModifierGroup = false;
    }

    private void RefreshComposeLocale()
    {
        string locale = CurrentComposeLocale();
        if (string.Equals(locale, composeLocale, StringComparison.Ordinal)) return;
        nint nextTable = xkb_compose_table_new_from_locale(context, locale, 0);
        nint nextState = 0;
        if (nextTable != 0)
        {
            nextState = xkb_compose_state_new(nextTable, 0);
            if (nextState == 0)
            {
                xkb_compose_table_unref(nextTable);
                throw new InvalidOperationException("xkb_compose_state_new failed while replacing the compose locale.");
            }
        }
        if (composeState != 0) xkb_compose_state_unref(composeState);
        if (composeTable != 0) xkb_compose_table_unref(composeTable);
        composeState = nextState;
        composeTable = nextTable;
        composeLocale = locale;
    }

    private static string CurrentComposeLocale() => FirstLocale("LC_ALL") ?? FirstLocale("LC_CTYPE") ?? FirstLocale("LANG") ?? "C";
    private static string? FirstLocale(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_context_new(uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_context_unref(nint context);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_keymap_new_from_string(nint context, nint text, uint format, uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_keymap_unref(nint keymap);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_keymap_key_repeats(nint keymap, uint key);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_state_new(nint keymap);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_state_unref(nint state);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_key_get_one_sym(nint state, uint key);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_state_key_get_utf8(nint state, uint key, nint buffer, nuint size);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private static extern int xkb_state_mod_name_is_active(nint state, string name, uint type);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_update_mask(nint state, uint depressed, uint latched, uint locked, uint depressedLayout, uint latchedLayout, uint lockedLayout);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_update_key(nint state, uint key, uint direction);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_serialize_mods(nint state, uint type);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern uint xkb_state_serialize_layout(nint state, uint type);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private static extern uint xkb_keymap_mod_get_index(nint keymap, string name);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private static extern nint xkb_compose_table_new_from_locale(nint context, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale, uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_compose_table_unref(nint table);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern nint xkb_compose_state_new(nint table, uint flags);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_compose_state_unref(nint state);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_compose_state_feed(nint state, uint keysym);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_compose_state_get_status(nint state);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int xkb_compose_state_get_utf8(nint state, nint buffer, nuint size);
    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern void xkb_compose_state_reset(nint state);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl, SetLastError = true)] private static extern nint mmap(nint address, nuint length, int protection, int flags, int fd, nint offset);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)] private static extern int munmap(nint address, nuint length);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)] private static extern int close(int fd);
}
