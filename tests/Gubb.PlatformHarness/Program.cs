using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Gubb.Hosting.Win32;

internal static class Program
{
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsVisible = 0x10000000;
    private const int GwlStyle = -16;
    private const uint WmClose = 0x0010;
    private const uint WmSettingChange = 0x001A;
    private const uint WmThemeChanged = 0x031A;
    private const uint WmSysColorChange = 0x0015;
    private const uint DwmwaUseImmersiveDarkMode = 20;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SwpAsyncWindowPos = 0x4000;

    private static readonly EnumWindowsCallback FindWindowCallback = FindWindowForProcess;
    private static uint _targetProcessId;
    private static nint _foundWindow;

    private static async Task<int> Main(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            PrintUsage();
            return 0;
        }

        if (args is ["--dashboard-scroll", _, _])
        {
            return await DashboardScrollDriver.RunAsync(args[1], args[2]);
        }

        if (args.Length != 1 || !args[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            PrintUsage();
            return 2;
        }

        string executable = Path.GetFullPath(args[0]);
        if (!File.Exists(executable))
        {
            Console.Error.WriteLine($"Playground executable not found: {executable}");
            return 2;
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            }
        };
        process.StartInfo.ArgumentList.Add("--renderer");
        process.StartInfo.ArgumentList.Add("gdi");

        nint window = 0;
        bool processStarted = false;
        try
        {
            LabelRenderingChecks.Run();
            LiveLabelChecks.Run();
            if (!process.Start())
            {
                throw new InvalidOperationException("Failed to start the playground executable.");
            }

            processStarted = true;
            _targetProcessId = (uint)process.Id;
            window = await WaitForWindowAsync(process, TimeSpan.FromSeconds(10));
            Console.WriteLine("Window created.");

            await CheckFrameThemeAsync(window);

            uint style = unchecked((uint)GetWindowLongPtr(window, GwlStyle).ToInt64());
            if ((style & WsOverlappedWindow) != WsOverlappedWindow || (style & WsVisible) == 0)
            {
                throw new InvalidOperationException($"Window style 0x{style:X8} is not visible WS_OVERLAPPEDWINDOW.");
            }

            Console.WriteLine("Window has the expected visible, bordered, resizable style.");
            await WaitForLogicalClientSizeAsync(window, 800, 500, TimeSpan.FromSeconds(5));
            Console.WriteLine("Initial client area is 800 by 500 logical pixels.");
            ForceRepaint(window);
            await WaitForBlackClientAsync(window, TimeSpan.FromSeconds(5));
            await WaitForWhiteLabelAsync(window, TimeSpan.FromSeconds(5));
            Console.WriteLine("Client area clears black and paints the white label.");

            ResizeWindow(window, 160, 100);
            await WaitForLogicalClientSizeAsync(window, 960, 600, TimeSpan.FromSeconds(5));
            ForceRepaint(window);
            await WaitForBlackClientAsync(window, TimeSpan.FromSeconds(5));
            await WaitForWhiteLabelAsync(window, TimeSpan.FromSeconds(5));
            Console.WriteLine("Resize and repaint preserve the label and black background.");

            if (!PostMessageW(window, WmClose, 0, 0))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "PostMessageW(WM_CLOSE) failed.");
            }

            if (!process.WaitForExit(5000))
            {
                throw new TimeoutException("Playground did not exit after WM_CLOSE.");
            }

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Playground exited with code {process.ExitCode} after WM_CLOSE.");
            }

            Console.WriteLine("Close exited cleanly.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            if (processStarted && !process.HasExited)
            {
                if (window != 0)
                {
                    PostMessageW(window, WmClose, 0, 0);
                }

                if (!process.WaitForExit(2000))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
        }
    }

    private static async Task<nint> WaitForWindowAsync(Process process, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            _foundWindow = 0;
            EnumWindows(FindWindowCallback, 0);
            if (_foundWindow != 0)
            {
                return _foundWindow;
            }

            if (process.HasExited)
            {
                throw new InvalidOperationException($"Playground exited early with code {process.ExitCode}.");
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("No visible playground window appeared within 10 seconds.");
    }

    private static bool FindWindowForProcess(nint window, nint parameter)
    {
        if (!IsWindowVisible(window))
        {
            return true;
        }

        GetWindowThreadProcessId(window, out uint processId);
        if (processId != _targetProcessId)
        {
            return true;
        }

        var title = new StringBuilder(256);
        GetWindowTextW(window, title, title.Capacity);
        if (title.ToString() == "Gubb Playground")
        {
            _foundWindow = window;
            return false;
        }

        return true;
    }

    private static async Task WaitForLogicalClientSizeAsync(nint window, int expectedWidth, int expectedHeight, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (GetClientRect(window, out Rect rect))
            {
                uint dpi = GetDpiForWindow(window);
                if (dpi == 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDpiForWindow failed.");
                }

                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                int logicalWidth = (width * 96 + (int)dpi / 2) / (int)dpi;
                int logicalHeight = (height * 96 + (int)dpi / 2) / (int)dpi;
                if (Math.Abs(logicalWidth - expectedWidth) <= 1 && Math.Abs(logicalHeight - expectedHeight) <= 1)
                {
                    return;
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Client size did not reach {expectedWidth} by {expectedHeight} logical pixels.");
    }

    private static void ResizeWindow(nint window, int logicalDeltaWidth, int logicalDeltaHeight)
    {
        if (!GetWindowRect(window, out Rect bounds))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetWindowRect failed.");
        }

        uint dpi = GetDpiForWindow(window);
        int widthDelta = (logicalDeltaWidth * (int)dpi + 48) / 96;
        int heightDelta = (logicalDeltaHeight * (int)dpi + 48) / 96;
        int width = bounds.Right - bounds.Left + widthDelta;
        int height = bounds.Bottom - bounds.Top + heightDelta;
        if (!SetWindowPos(window, 0, bounds.Left, bounds.Top, width, height, 0x0004 | 0x0010 | SwpAsyncWindowPos))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetWindowPos failed while resizing the sample.");
        }
    }

    private static void ForceRepaint(nint window)
    {
        if (!InvalidateRect(window, 0, true))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "InvalidateRect failed in harness.");
        }
    }

    private static async Task WaitForBlackClientAsync(nint window, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (ClientIsBlack(window))
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new InvalidOperationException("Client area contains a non-black pixel or GetPixel failed.");
    }

    private static async Task WaitForWhiteLabelAsync(nint window, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (ClientHasWhiteLabelPixels(window))
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("No white label pixels appeared in the expected top-left client-area region.");
    }

    private static bool ClientHasWhiteLabelPixels(nint window)
    {
        if (!GetClientRect(window, out Rect rect))
        {
            return false;
        }

        uint dpi = GetDpiForWindow(window);
        if (dpi == 0)
        {
            dpi = 96;
        }

        int inset = (24 * (int)dpi + 48) / 96;
        int labelBottom = Math.Min(rect.Bottom - inset, inset + (64 * (int)dpi + 48) / 96);
        nint deviceContext = GetDC(window);
        if (deviceContext == 0)
        {
            return false;
        }

        try
        {
            for (int y = inset; y < labelBottom; y++)
            {
                for (int x = inset; x < rect.Right - inset; x++)
                {
                    if (GetPixel(deviceContext, x, y) == 0x00FFFFFF)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        finally
        {
            ReleaseDC(window, deviceContext);
        }
    }

    private static async Task CheckFrameThemeAsync(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Console.WriteLine("SKIP: native frame theme checks require Windows 11 build 22000 or later.");
            return;
        }

        if (!TryGetFrameTheme(window, out int initialValue, out int hresult))
        {
            Console.WriteLine($"SKIP: DwmGetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE) is unavailable (HRESULT 0x{hresult:X8}).");
            return;
        }

        bool expectedDark = ReadDarkPreference() && TryGetHighContrast(out bool highContrast) && !highContrast;
        if (initialValue != (expectedDark ? 1 : 0))
        {
            throw new InvalidOperationException($"Initial native frame theme was {initialValue}, expected {(expectedDark ? 1 : 0)} from AppsUseLightTheme and high contrast.");
        }

        Console.WriteLine($"Initial native frame theme matches the current Windows preference ({(expectedDark ? "dark" : "light")}).");

        nint settingNamePointer = Marshal.StringToHGlobalUni("ImmersiveColorSet");
        try
        {
            await VerifyThemeRefreshAsync(window, expectedDark, "WM_SETTINGCHANGE", WmSettingChange, settingNamePointer);
        }
        finally
        {
            Marshal.FreeHGlobal(settingNamePointer);
        }

        await VerifyThemeRefreshAsync(window, expectedDark, "WM_THEMECHANGED", WmThemeChanged, 0);
        await VerifyThemeRefreshAsync(window, expectedDark, "WM_SYSCOLORCHANGE", WmSysColorChange, 0);
    }

    private static async Task VerifyThemeRefreshAsync(nint window, bool expectedDark, string name, uint message, nint parameter)
    {
        int oppositeValue = expectedDark ? 0 : 1;
        SetFrameTheme(window, oppositeValue);
        if (!TryGetFrameTheme(window, out int changedValue, out int readResult) || changedValue != oppositeValue)
        {
            throw new InvalidOperationException($"Harness could not set the child window's native frame attribute before {name} (HRESULT 0x{readResult:X8}).");
        }

        if (SendMessageTimeoutW(window, message, 0, parameter, SmtoAbortIfHung, 2000, out _) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"SendMessageTimeoutW({name}) failed.");
        }

        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (TryGetFrameTheme(window, out int actual, out _) && actual == (expectedDark ? 1 : 0))
            {
                Console.WriteLine($"{name} reapplied the native frame theme.");
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"{name} did not restore the native frame theme.");
    }

    private static bool TryGetFrameTheme(nint window, out int value, out int result)
    {
        value = 0;
        result = DwmGetWindowAttribute(window, DwmwaUseImmersiveDarkMode, out value, sizeof(int));
        return result >= 0;
    }

    private static void SetFrameTheme(nint window, int value)
    {
        int result = DwmSetWindowAttribute(window, DwmwaUseImmersiveDarkMode, in value, sizeof(int));
        if (result < 0)
        {
            throw new InvalidOperationException($"DwmSetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE) failed in harness: HRESULT 0x{result:X8}.");
        }
    }

    private static bool ReadDarkPreference()
    {
        const string subKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is null || key.GetValueKind("AppsUseLightTheme") != RegistryValueKind.DWord
                || key.GetValue("AppsUseLightTheme", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not int lightPreference
                || lightPreference is not (0 or 1))
            {
                return false;
            }

            return lightPreference == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool TryGetHighContrast(out bool enabled)
    {
        enabled = false;
        var settings = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        if (!SystemParametersInfoW(0x0042, settings.Size, ref settings, 0))
        {
            return false;
        }

        enabled = (settings.Flags & 1) != 0;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        internal uint Size;
        internal uint Flags;
        internal nint DefaultScheme;
    }

    private static bool ClientIsBlack(nint window)
    {
        if (!GetClientRect(window, out Rect rect))
        {
            return false;
        }

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width < 3 || height < 3)
        {
            return false;
        }

        nint deviceContext = GetDC(window);
        if (deviceContext == 0)
        {
            return false;
        }

        try
        {
            bool pixelsAreBlack = IsBlack(GetPixel(deviceContext, 1, 1))
                && IsBlack(GetPixel(deviceContext, width / 2, height / 2))
                && IsBlack(GetPixel(deviceContext, width - 2, height - 2));
            return pixelsAreBlack && !GetUpdateRect(window, 0, false);
        }
        finally
        {
            ReleaseDC(window, deviceContext);
        }
    }

    private static bool IsBlack(uint color) => color == 0;

    private static nint GetWindowLongPtr(nint window, int index)
    {
        Marshal.SetLastPInvokeError(0);
        nint value = IntPtr.Size == 8 ? GetWindowLongPtrW(window, index) : (nint)GetWindowLongW(window, index);
        if (value == 0 && Marshal.GetLastPInvokeError() != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetWindowLong failed.");
        }

        return value;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Gubb.PlatformHarness - exercises the Win32 playground process and window.");
        Console.WriteLine("Usage: Gubb.PlatformHarness <path-to-Gubb.Playground.Win32.exe>");
        Console.WriteLine("       Gubb.PlatformHarness --dashboard-scroll <dashboard.exe> <output-directory>");
        Console.WriteLine("       Gubb.PlatformHarness [--help]");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, ref HighContrast data, uint update);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint valueSize);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint valueSize);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint window, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUpdateRect(nint window, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern uint GetPixel(nint deviceContext, int x, int y);
}
