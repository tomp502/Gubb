using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gubb.Platform.Win32;

internal static class WindowFrameTheme
{
    internal enum Appearance { Light, Dark, NoPreference, Unavailable }
    internal readonly record struct AppearanceReport(Appearance State, string Reason)
    {
        internal bool? IsDark => State == Appearance.Dark ? true : State == Appearance.Light ? false : null;
    }
    private const uint DwmwaUseImmersiveDarkMode = 20;
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HighContrastOn = 0x00000001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    internal static void Apply(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return;
        }

        bool dark = ReadAppearance().IsDark == true && TryGetHighContrastEnabled(out bool highContrast) && !highContrast;
        int nativeBoolean = dark ? 1 : 0;
        int result = NativeMethods.DwmSetWindowAttribute(window, DwmwaUseImmersiveDarkMode,
            in nativeBoolean, sizeof(int));
        if (result < 0)
        {
            Debug.WriteLine($"DwmSetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE) failed: HRESULT 0x{result:X8}.");
            return;
        }

        if (!NativeMethods.SetWindowPos(window, 0, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged))
        {
            Debug.WriteLine($"SetWindowPos(SWP_FRAMECHANGED) failed while applying the native frame theme: {Marshal.GetLastPInvokeError()}.");
        }
    }

    internal static AppearanceReport ReadAppearance()
    {
        const string subKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        const string valueName = "AppsUseLightTheme";

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is null) return new(Appearance.Unavailable, "Personalize registry key is missing");
            if (!key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase))
                return new(Appearance.Unavailable, "AppsUseLightTheme registry value is missing");
            if (key.GetValueKind(valueName) != RegistryValueKind.DWord
                || key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not int lightPreference
                || lightPreference is not (0 or 1))
            {
                return new(Appearance.Unavailable, "AppsUseLightTheme is malformed; expected DWORD 0 or 1");
            }
            return new(lightPreference == 0 ? Appearance.Dark : Appearance.Light, "AppsUseLightTheme");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Debug.WriteLine($"Could not read AppsUseLightTheme; using the native light frame. {exception.Message}");
            return new(Appearance.Unavailable, exception.Message);
        }
    }

    private static bool TryGetHighContrastEnabled(out bool enabled)
    {
        enabled = false;
        var settings = new HighContrast
        {
            Size = (uint)Marshal.SizeOf<HighContrast>()
        };

        if (!SystemParametersInfoW(SpiGetHighContrast, settings.Size, ref settings, 0))
        {
            Debug.WriteLine($"SystemParametersInfoW(SPI_GETHIGHCONTRAST) failed: {Marshal.GetLastPInvokeError()}.");
            return false;
        }

        enabled = (settings.Flags & HighContrastOn) != 0;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        internal uint Size;
        internal uint Flags;
        internal nint DefaultScheme;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, ref HighContrast data, uint update);
}
