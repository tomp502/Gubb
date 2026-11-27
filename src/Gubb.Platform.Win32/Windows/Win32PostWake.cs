namespace Gubb.Platform.Win32;

internal static class Win32PostWake
{
    internal const uint Message = 0x8000 + 76;

    // The sample queue serialises this call with accepted close and HWND teardown.
    internal static bool TrySignal(nint window) => NativeMethods.PostMessageW(window, Message, 0, 0);
}
