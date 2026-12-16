using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Gubb.Contracts.Hosting;
using Gubb.UiPilot.Protocol;
using Gubb.Hosting;

namespace Gubb.UiPilot;

internal static partial class Win32TestDesktop
{
    private const int LeftButton = 0x01;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseHorizontalWheel = 0x1000;
    private const ushort VirtualKeyEscape = 0x1B;
    private const int WheelDelta = 120;
    private const uint KeyboardUp = 0x0002;
    private const uint KeyboardScanCode = 0x0008;
    private const uint KeyboardUnicode = 0x0004;
    private const uint KeyboardExtended = 0x0001;
    private const uint CloseMessage = 0x0010;
    private const uint CancelModeMessage = 0x001F;
    private const uint NonClientHitTestMessage = 0x0084;
    private const int HitRight = 11;
    internal const int HitMinButton = 8;
    internal const int HitMaxButton = 9;
    internal const int HitClose = 20;
    private const int HitCaption = 2;
    private const int HitClient = 1;
    private const int MonitorDefaultToNearest = 2;
    private const int MonitorDefaultToPrimary = 1;
    private const uint MonitorInfoPrimary = 1;
    private const uint SetWindowPosNoSize = 0x0001;
    private const uint SetWindowPosNoZOrder = 0x0004;
    private const uint SetWindowPosNoActivate = 0x0010;
    private const uint SetWindowPosNoOwnerZOrder = 0x0200;
    private const uint SetWindowPosAsyncWindowPos = 0x4000;
    private const uint SendMessageAbortIfHung = 0x0002;
    private static readonly int InputSize = Marshal.SizeOf<Input>();
    private static readonly int[] HeldInputChecks = [LeftButton, 0x02, 0x04, 0x05, 0x06, 0x10, 0x11, 0x12, 0x5B, 0x5C];

    internal static async Task<FileStream> AcquireAsync(CancellationToken token)
    {
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out uint session))
            throw LastError("Cannot identify the Windows session");
        string station = GetObjectName(GetProcessWindowStation());
        string desktop = GetObjectName(GetThreadDesktop(GetCurrentThreadId()));
        string identity = string.Create(CultureInfo.InvariantCulture, $"{session}/{station}/{desktop}");
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gubb", "Testing");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, key + ".lock");

        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Leaving the file in place makes the open handle the lease, even after process death.
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
    }

    internal static uint VerifyWindow(nint window, uint processId)
    {
        uint thread = GetWindowThreadProcessId(window, out uint actualProcess);
        if (thread == 0 || actualProcess != processId || GetAncestor(window, 2) != window)
            throw new InvalidOperationException($"Window {FormatHandle(window)} does not belong to child PID {processId} as a top-level window (actual PID {actualProcess}).");
        return thread;
    }

    internal static string KeyboardLayout(nint window, uint processId) =>
        FormatHandle(GetKeyboardLayout(VerifyWindow(window, processId)));

    internal static nint KeyboardLayoutHandle(nint window, uint processId)
    {
        nint layout = GetKeyboardLayout(VerifyWindow(window, processId));
        if (layout == 0) throw new InvalidOperationException("The target window thread has no current keyboard layout.");
        return layout;
    }

    internal static nint QualifyCtrlFKeyboardLayout(nint window, uint processId)
    {
        nint layout = KeyboardLayoutHandle(window, processId);
        short mapped = VkKeyScanExW('f', layout);
        uint scanCode = MapVirtualKeyExW(0x46, 4, layout);
        uint controlScanCode = MapVirtualKeyExW(0xA2, 4, layout);
        if (mapped != 0x0046 || scanCode != 0x21 || controlScanCode != 0x1D)
            throw new NotSupportedException("The target Windows keyboard layout does not map unmodified Latin f to the expected Ctrl+F key/scancode.");
        return layout;
    }

    internal static nint QualifyLowercaseABKeyboardLayout(nint window, uint processId)
    {
        nint layout = KeyboardLayoutHandle(window, processId);
        if (VkKeyScanExW('a', layout) != 0x0041 || MapVirtualKeyExW(0x41, 4, layout) != 0x1E ||
            VkKeyScanExW('b', layout) != 0x0042 || MapVirtualKeyExW(0x42, 4, layout) != 0x30)
            throw new NotSupportedException("The target Windows keyboard layout does not map unmodified Latin a/b to the expected physical scancodes.");
        return layout;
    }

    internal static nint QualifyTextAreaEditKeyboardLayout(nint window, uint processId)
    {
        nint layout = KeyboardLayoutHandle(window, processId);
        if (!HasTextAreaEditKeyboardMapping(layout))
            throw new NotSupportedException("The target Windows keyboard layout does not map TextArea Shift+Home, lowercase x and Ctrl+Z to the qualified physical keys.");
        return layout;
    }

    internal static void PressTextAreaEditChord(nint window, uint processId, nint expectedLayout,
        GubbTestChord chord, Action<int, int> recordInsertion)
    {
        VerifyKeyboardTarget(window, processId);
        if (chord is not (GubbTestChord.ShiftHome or GubbTestChord.ControlZ))
            throw new ArgumentOutOfRangeException(nameof(chord));
        if (KeyboardLayoutHandle(window, processId) != expectedLayout || !HasTextAreaEditKeyboardMapping(expectedLayout))
            throw new InvalidOperationException("The target keyboard layout changed or no longer qualifies for the TextArea edit keys.");

        ushort modifier = chord == GubbTestChord.ShiftHome ? (ushort)0xA0 : (ushort)0xA2;
        ushort key = chord == GubbTestChord.ShiftHome ? (ushort)0x24 : (ushort)0x5A;
        ushort modifierScan = chord == GubbTestChord.ShiftHome ? (ushort)0x2A : (ushort)0x1D;
        ushort keyScan = chord == GubbTestChord.ShiftHome ? (ushort)0x47 : (ushort)0x2C;
        if (GetAsyncKeyState(key) < 0)
            throw new InvalidOperationException($"Virtual key 0x{key:X2} is already held down.");
        if (GetAsyncKeyState(modifier) < 0)
            throw new InvalidOperationException($"Virtual key 0x{modifier:X2} is already held down.");
        uint extended = key == 0x24 ? KeyboardExtended : 0;
        InsertKeyboardSequence(
        [
            KeyboardScan(modifierScan, 0),
            KeyboardScan(keyScan, extended),
            KeyboardScan(keyScan, extended | KeyboardUp),
            KeyboardScan(modifierScan, KeyboardUp)
        ], recordInsertion);
    }

    internal static void PressTextAreaReplacementX(nint window, uint processId, nint expectedLayout,
        Action<int, int> recordInsertion)
    {
        VerifyKeyboardTarget(window, processId);
        if (KeyboardLayoutHandle(window, processId) != expectedLayout || !HasTextAreaEditKeyboardMapping(expectedLayout))
            throw new InvalidOperationException("The target keyboard layout changed or no longer qualifies for the TextArea replacement key.");
        if (GetAsyncKeyState(0x58) < 0)
            throw new InvalidOperationException("Virtual key 0x58 is already held down.");
        InsertPair(KeyboardScan(0x2D, 0), KeyboardScan(0x2D, KeyboardUp), recordInsertion);
    }

    private static bool HasTextAreaEditKeyboardMapping(nint layout) =>
        VkKeyScanExW('x', layout) == 0x0058 && MapVirtualKeyExW(0x58, 4, layout) == 0x2D &&
        VkKeyScanExW('z', layout) == 0x005A && MapVirtualKeyExW(0x5A, 4, layout) == 0x2C &&
        MapVirtualKeyExW(0x24, 4, layout) == 0xE047 &&
        MapVirtualKeyExW(0xA0, 4, layout) == 0x2A && MapVirtualKeyExW(0xA2, 4, layout) == 0x1D;

    internal static void PressLowercaseAB(nint window, uint processId, nint expectedLayout, Action<int, int> recordInsertion)
    {
        VerifyKeyboardTarget(window, processId);
        if (KeyboardLayoutHandle(window, processId) != expectedLayout ||
            VkKeyScanExW('a', expectedLayout) != 0x0041 || MapVirtualKeyExW(0x41, 4, expectedLayout) != 0x1E ||
            VkKeyScanExW('b', expectedLayout) != 0x0042 || MapVirtualKeyExW(0x42, 4, expectedLayout) != 0x30)
            throw new InvalidOperationException("The target Windows layout changed or no longer qualifies for the physical a/b scancodes.");
        if (GetAsyncKeyState(0x41) < 0 || GetAsyncKeyState(0x42) < 0)
            throw new InvalidOperationException("A physical a/b key is already held down.");
        InsertKeyboardSequence(
        [
            KeyboardScan(0x1E, 0), KeyboardScan(0x1E, KeyboardUp),
            KeyboardScan(0x30, 0), KeyboardScan(0x30, KeyboardUp)
        ], recordInsertion);
    }

    internal static ushort[] MapLatinKeys(string text, nint layout)
    {
        if (layout == 0) throw new ArgumentException("A current target keyboard layout is required.", nameof(layout));
        var keys = new ushort[text.Length];
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character is not (>= 'a' and <= 'z') and not ' ')
                throw new ArgumentException("Only lowercase ASCII letters and spaces are supported.", nameof(text));
            short mapped = VkKeyScanExW(character, layout);
            if (mapped == -1) throw new NotSupportedException($"The target keyboard layout cannot map '{character}' to a key.");
            ushort value = unchecked((ushort)mapped);
            ushort virtualKey = (ushort)(value & 0xFF);
            byte modifiers = (byte)(value >> 8);
            bool ordinaryKey = character == ' ' ? virtualKey == 0x20 : virtualKey is >= 0x41 and <= 0x5A;
            if (!ordinaryKey || modifiers != 0)
                throw new NotSupportedException($"The target keyboard layout requires a modified or non-letter key for '{character}'.");
            keys[index] = virtualKey;
        }
        return keys;
    }

    internal static void TypeMappedLatinKeys(nint window, uint processId, nint expectedLayout,
        ReadOnlySpan<ushort> virtualKeys, Action<int, int> recordInsertion)
    {
        if (virtualKeys.IsEmpty || virtualKeys.Length > 32)
            throw new ArgumentOutOfRangeException(nameof(virtualKeys), "A Latin key batch must contain between 1 and 32 keys.");
        VerifyKeyboardTarget(window, processId);
        if (KeyboardLayoutHandle(window, processId) != expectedLayout)
            throw new InvalidOperationException("The target keyboard layout changed before Latin key insertion.");

        var inputs = new Input[virtualKeys.Length * 2];
        for (int index = 0; index < virtualKeys.Length; index++)
        {
            ushort key = virtualKeys[index];
            if (key is not (>= 0x41 and <= 0x5A) and not 0x20)
                throw new ArgumentOutOfRangeException(nameof(virtualKeys), "Only ordinary letter and space virtual keys are supported.");
            if (GetAsyncKeyState(key) < 0)
                throw new InvalidOperationException($"Virtual key 0x{key:X2} is already held down.");
            inputs[index * 2] = Keyboard(key, 0);
            inputs[index * 2 + 1] = Keyboard(key, KeyboardUp);
        }
        InsertKeyboardSequence(inputs, recordInsertion);
    }

    internal static bool TryActivate(nint window, uint processId, nint ownerWindow = 0)
    {
        VerifyInputWindow(window, processId, ownerWindow);
        if (GetForegroundWindow() != window)
            SetForegroundWindow(window);
        return IsForeground(window, processId, ownerWindow);
    }

    internal static bool IsForeground(nint window, uint processId, nint ownerWindow = 0)
    {
        VerifyInputWindow(window, processId, ownerWindow);
        return GetForegroundWindow() == window;
    }

    internal static bool TryClickCaptionToActivate(nint window, uint processId, TestingWindow observation,
        Action beforePointerInput, Action<int, int> recordInsertion)
    {
        ArgumentNullException.ThrowIfNull(beforePointerInput);
        ArgumentNullException.ThrowIfNull(recordInsertion);
        using var dpi = new PhysicalCoordinates();
        if (GetForegroundWindow() == window) return false;
        VerifyInputWindow(window, processId);

        WindowGeometry initial = ReadWindowGeometry(window, processId);
        if (!GetClientRect(window, out Rect client) || client.Left != 0 || client.Top != 0 ||
            client.Right != observation.PixelWidth || client.Bottom != observation.PixelHeight ||
            initial.ClientWidth != observation.PixelWidth || initial.ClientHeight != observation.PixelHeight ||
            initial.Dpi == 0 || observation.Scale != initial.Dpi / 96d)
            throw new InvalidOperationException("The title-bar observation does not match the exact HWND client extent and DPI.");

        if (HasCaptionActivationGesture(window, processId))
            throw new InvalidOperationException("The target or foreground thread has capture, a menu or an active native gesture.");
        VerifyUnheldInput();
        PixelPoint point = GetCaptionActivationPoint(window, observation, initial, client);
        if (WindowFromPoint(point) != window)
            throw new InvalidOperationException("The selected title-bar point is covered or does not hit the exact child HWND.");
        if (SendNonClientHitTest(window, point) != HitCaption)
            throw new InvalidOperationException("The selected title-bar point is not an HTCAPTION target.");
        if (GetForegroundWindow() == window) return false;
        if (HasCaptionActivationGesture(window, processId))
            throw new InvalidOperationException("A native gesture began during the title-bar hit test.");
        VerifyUnheldInput();
        VerifyHitWindow(window, processId, point);

        beforePointerInput();
        if (!SetCursorPos(point.X, point.Y)) throw LastError("Cannot move to the exact child title-bar point");
        if (!GetCursorPos(out PixelPoint cursor) || cursor != point || WindowFromPoint(point) != window)
            throw new InvalidOperationException("The moved pointer no longer hits the exact child title bar.");
        VerifyInputWindow(window, processId);
        if (ReadWindowGeometry(window, processId) != initial)
            throw new InvalidOperationException("The exact child window geometry changed while moving to its title bar.");
        if (HasCaptionActivationGesture(window, processId))
            throw new InvalidOperationException("A native gesture began while moving to the child title bar.");
        VerifyUnheldInput();
        if (SendNonClientHitTest(window, point) != HitCaption)
            throw new InvalidOperationException("The exact title-bar point no longer answers HTCAPTION after pointer movement.");

        if (GetForegroundWindow() == window) return false;
        VerifyInputWindow(window, processId);
        if (ReadWindowGeometry(window, processId) != initial)
            throw new InvalidOperationException("The exact child window geometry changed during the title-bar hit test.");
        if (HasCaptionActivationGesture(window, processId))
            throw new InvalidOperationException("A native gesture began during the final title-bar hit test.");
        if (GetForegroundWindow() == window) return false;
        VerifyUnheldInput();
        if (!GetCursorPos(out cursor) || cursor != point || WindowFromPoint(point) != window)
            throw new InvalidOperationException("The title-bar point stopped hitting the exact child HWND before activation.");
        beforePointerInput();
        InsertPair(Mouse(MouseLeftDown), Mouse(MouseLeftUp), recordInsertion);
        return true;
    }

    internal static bool IsCaptionActivationComplete(nint window, uint processId)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyInputWindow(window, processId);
        if (GetForegroundWindow() != window) return false;

        uint targetThread = VerifyWindow(window, processId);
        var state = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(targetThread, ref state))
            throw LastError("Cannot verify title-bar activation cleanup");
        if (state.MenuOwner != 0 || state.MoveSize != 0 && state.MoveSize != window ||
            state.Capture != 0 && state.Capture != window || (state.Flags & 0x1C) != 0 ||
            (state.Flags & 0x02) != 0 && state.MoveSize != window)
            throw new InvalidOperationException("A different owner, menu or unrecognised native gesture remains after title-bar activation.");
        return state.Capture == 0 && state.MoveSize == 0 && (state.Flags & 0x1E) == 0;
    }

    private static PixelPoint GetCaptionActivationPoint(nint window, TestingWindow observation,
        WindowGeometry geometry, Rect client)
    {
        if (observation.Frame == "Gubb-drawn")
        {
            if (!double.IsFinite(observation.ContentY) || observation.ContentY <= 0 ||
                !double.IsFinite(observation.Scale) || observation.Scale <= 0)
                throw new InvalidOperationException("The Gubb-drawn frame has no positive finite title-bar inset.");
            double inset = observation.ContentY * observation.Scale / 2d;
            if (!double.IsFinite(inset) || inset <= 0 || inset >= client.Bottom)
                throw new InvalidOperationException("The Gubb-drawn title-bar point does not fit inside the client height.");
            int y = checked((int)Math.Round(inset, MidpointRounding.AwayFromZero));
            if (y <= 0 || y >= client.Bottom)
                throw new InvalidOperationException("The Gubb-drawn title-bar point does not fit inside the client height.");
            var clientPoint = new PixelPoint(client.Right / 2, y);
            PixelPoint screenPoint = clientPoint;
            if (!ClientToScreen(window, ref screenPoint)) throw LastError("Cannot map the Gubb-drawn title-bar point to screen pixels");
            return screenPoint;
        }

        if (observation.Frame != "native")
            throw new InvalidOperationException($"Frame '{observation.Frame}' has no supported initial title-bar point.");
        var clientOrigin = new PixelPoint(0, 0);
        if (!ClientToScreen(window, ref clientOrigin)) throw LastError("Cannot map the native client origin to screen pixels");
        int titleHeight = clientOrigin.Y - geometry.Top;
        if (titleHeight <= 0)
            throw new InvalidOperationException("The native frame has no positive title-bar span above its client area.");
        return new PixelPoint(checked(clientOrigin.X + client.Right / 2),
            checked(geometry.Top + titleHeight / 2));
    }

    private static bool HasCaptionActivationGesture(nint window, uint processId)
    {
        uint targetThread = VerifyWindow(window, processId);
        nint foreground = GetForegroundWindow();
        uint foregroundThread = foreground == 0 ? 0 : GetWindowThreadProcessId(foreground, out _);
        if (foregroundThread == 0)
            throw new InvalidOperationException("There is no current foreground thread for the title-bar activation check.");

        static bool HasGesture(uint thread, string description)
        {
            var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (!GetGUIThreadInfo(thread, ref information)) throw LastError($"Cannot inspect the {description} input state");
            return information.Capture != 0 || information.MenuOwner != 0 || information.MoveSize != 0 ||
                (information.Flags & 0x1E) != 0;
        }

        bool targetHasGesture = HasGesture(targetThread, "target");
        bool foregroundHasGesture = HasGesture(foregroundThread, "foreground");
        return targetHasGesture || foregroundHasGesture;
    }

    internal static ClickPoint GetClickPoint(TestingWindow observation, uint processId, double x, double y,
        nint ownerWindow = 0)
    {
        using var dpi = new PhysicalCoordinates();
        nint window = (nint)observation.Handle;
        VerifyInputWindow(window, processId, ownerWindow);
        uint nativeDpi = GetDpiForWindow(window);
        if (nativeDpi == 0 || observation.Scale != nativeDpi / 96d)
            throw new InvalidOperationException($"DPI differs between observation (scale {observation.Scale}) and Win32 (DPI {nativeDpi}).");
        if (!GetClientRect(window, out Rect client)) throw LastError("Cannot read the native client area");
        if (client.Left != 0 || client.Top != 0 || client.Right != observation.PixelWidth || client.Bottom != observation.PixelHeight)
            throw new InvalidOperationException($"Native client area changed from {observation.PixelWidth}×{observation.PixelHeight} to {client.Right}×{client.Bottom} pixels.");

        int clientX = checked((int)Math.Round((x + observation.ContentX) * observation.Scale));
        int clientY = checked((int)Math.Round((y + observation.ContentY) * observation.Scale));
        double insetX = Math.Round(observation.ContentX * observation.Scale);
        double insetY = Math.Round(observation.ContentY * observation.Scale);
        double logicalX = (clientX - insetX) / observation.Scale;
        double logicalY = (clientY - insetY) / observation.Scale;
        if (clientX < 0 || clientX >= client.Right || clientY < 0 || clientY >= client.Bottom ||
            logicalX < 0 || logicalX >= observation.ContentWidth || logicalY < 0 || logicalY >= observation.ContentHeight)
            throw new InvalidOperationException("The selected logical hit point does not map inside the native content area.");
        PixelPoint screen = new(clientX, clientY);
        if (!ClientToScreen(window, ref screen)) throw LastError("Cannot map the client hit point to screen pixels");
        return new ClickPoint(screen, new PixelPoint(clientX, clientY), logicalX, logicalY);
    }

    internal static PointerEvidence ReadPointerEvidence(nint window, uint processId, TestingWindow observation)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyWindow(window, processId);
        if (!GetCursorPos(out PixelPoint screen)) throw LastError("Cannot read the screen pointer");
        PixelPoint client = screen;
        if (!ScreenToClient(window, ref client)) throw LastError("Cannot map the screen pointer to native client pixels");
        if (!GetClientRect(window, out Rect clientBounds)) throw LastError("Cannot read the native client area");
        uint nativeDpi = GetDpiForWindow(window);
        double scale = observation.Scale;
        double insetX = Math.Round(observation.ContentX * scale);
        double insetY = Math.Round(observation.ContentY * scale);
        return new PointerEvidence(screen, client,
            (client.X - insetX) / scale, (client.Y - insetY) / scale,
            WindowFromPoint(screen), GetForegroundWindow(), nativeDpi,
            clientBounds.Right - clientBounds.Left, clientBounds.Bottom - clientBounds.Top);
    }

    internal static void MovePointer(nint window, uint processId, PixelPoint point, nint ownerWindow = 0,
        Action? beforeMove = null)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId, ownerWindow);
        VerifyGuiThread(window, requireKeyboardFocus: false);
        VerifyUnheldInput();
        VerifyHitWindow(window, processId, point, ownerWindow);
        beforeMove?.Invoke();
        if (!SetCursorPos(point.X, point.Y)) throw LastError("Cannot move the pointer to the client hit point");
    }

    internal static void Click(nint window, uint processId, PixelPoint point, Action<int, int> recordInsertion,
        nint ownerWindow = 0)
    {
        using var dpi = new PhysicalCoordinates();
        if (ownerWindow != 0) VerifyKeyboardTarget(window, processId, ownerWindow);
        VerifyPointerAtInPhysicalCoordinates(window, processId, point, ownerWindow);
        InsertPair(Mouse(MouseLeftDown), Mouse(MouseLeftUp), recordInsertion);
    }

    internal static void DoubleClick(nint window, uint processId, PixelPoint point, Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyGuiThread(window, requireKeyboardFocus: false);
        VerifyUnheldInput();
        VerifyPointerAtInPhysicalCoordinates(window, processId, point);
        Input[] inputs = [Mouse(MouseLeftDown), Mouse(MouseLeftUp), Mouse(MouseLeftDown), Mouse(MouseLeftUp)];
        uint inserted = SendInput((uint)inputs.Length, inputs, InputSize);
        int error = Marshal.GetLastPInvokeError();
        recordInsertion(inputs.Length, (int)inserted);
        if (inserted == inputs.Length) return;
        string release = string.Empty;
        if (inserted is 1 or 3)
        {
            uint released = SendInput(1, [Mouse(MouseLeftUp)], InputSize);
            int releaseError = Marshal.GetLastPInvokeError();
            recordInsertion(1, (int)released);
            release = released == 1 ? " Released the left button inserted by this run." :
                $" Releasing that button failed (Win32 error {releaseError}).";
        }
        throw new InvalidOperationException($"SendInput inserted {inserted} of 4 double-click events (Win32 error {error}).{release}");
    }

    internal static bool HasWindowCapture(nint window)
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot measure native TextEditor selection capture");
        return information.Capture == window;
    }

    internal static bool HasNativeCapture()
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot measure native selection capture cleanup");
        return information.Capture != 0;
    }

    internal static bool IsLeftButtonHeld() => GetAsyncKeyState(LeftButton) < 0;

    internal static nint ReadNativeCaptureWindow()
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot read the current native capture owner");
        return information.Capture;
    }

    internal static bool HasForegroundKeyboardFocus(nint window, uint processId)
    {
        _ = VerifyWindow(window, processId);
        if (!IsWindowVisible(window) || IsIconic(window) || !IsWindowEnabled(window)) return false;
        if (GetForegroundWindow() != window) return false;
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot read the surviving owner's keyboard focus");
        return information.Active == window && information.Focus == window && information.Capture == 0 &&
            (information.Flags & 0x1E) == 0;
    }

    internal static void MiddleClick(nint window, uint processId, PixelPoint point, Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyGuiThread(window, requireKeyboardFocus: true);
        VerifyUnheldInput();
        VerifyPointerAtInPhysicalCoordinates(window, processId, point);
        InsertPair(Mouse(MouseMiddleDown), Mouse(MouseMiddleUp), recordInsertion);
    }

    internal static void SendLeftButtonDown(nint window, uint processId, PixelPoint point,
        Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyGuiThread(window, requireKeyboardFocus: false);
        VerifyUnheldInput();
        VerifyPointerAtInPhysicalCoordinates(window, processId, point);
        uint inserted = SendInput(1, [Mouse(MouseLeftDown)], InputSize);
        int error = Marshal.GetLastPInvokeError();
        recordInsertion(1, (int)inserted);
        if (inserted != 1)
            throw new InvalidOperationException($"SendInput inserted {inserted} of 1 mouse-down event (Win32 error {error}).");
    }

    internal static void MoveCapturedPointer(nint window, uint processId, PixelPoint point, CancellationToken token)
    {
        using var dpi = new PhysicalCoordinates();
        token.ThrowIfCancellationRequested();
        VerifyForeground(window, processId);
        VerifyWindowCapture(window);
        VerifyHitWindow(window, processId, point);
        if (!SetCursorPos(point.X, point.Y)) throw LastError("Cannot move the captured TextEditor scrollbar pointer");
        VerifyWindowCapture(window);
    }

    internal static void PressEscapeDuringCapturedLeftDrag(nint window, uint processId,
        Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyWindow(window, processId);
        VerifyWindowCapture(window);
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information) || information.Active != window || information.Focus != window)
            throw new InvalidOperationException("The exact foreground window no longer owns keyboard focus for TabView drag cancellation.");
        if (GetAsyncKeyState(LeftButton) >= 0 || GetAsyncKeyState(VirtualKeyEscape) < 0)
            throw new InvalidOperationException("The owned left drag or Escape key state changed before cancellation.");
        foreach (int key in HeldInputChecks.Skip(1))
            if (GetAsyncKeyState(key) < 0)
                throw new InvalidOperationException($"Another input (virtual key 0x{key:X2}) is held during TabView drag cancellation.");
        InsertPair(Keyboard(VirtualKeyEscape, 0), Keyboard(VirtualKeyEscape, KeyboardUp), recordInsertion);
    }

    internal static void CancelCapturedWindowInput(nint window, uint processId)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyWindow(window, processId);
        VerifyWindowCapture(window);
        if (SendMessageTimeoutW(window, CancelModeMessage, 0, 0, SendMessageAbortIfHung,
                1000, out _) == 0)
            throw LastError("The captured TabView window did not process bounded WM_CANCELMODE cleanup");
        VerifyWindow(window, processId);
    }

    internal static void MoveOwnedPointerForRelease(nint window, uint processId, PixelPoint point)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyWindow(window, processId);
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information) || information.Active != window || information.Capture != 0)
            throw new InvalidOperationException("The exact window has not retired the cancelled TabView drag capture.");
        if (GetAsyncKeyState(LeftButton) >= 0)
            throw new InvalidOperationException("The test driver no longer owns a held left button to release.");
        VerifyHitWindow(window, processId, point);
        if (!SetCursorPos(point.X, point.Y)) throw LastError("Cannot return the owned pointer to the source TabView header for release");
    }

    internal static void ReleaseOwnedLeftButton(nint window, uint processId, PixelPoint expectedPoint,
        Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyWindow(window, processId);
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information) || information.Active != window || information.Capture != 0 ||
            GetAsyncKeyState(LeftButton) >= 0 || !GetCursorPos(out PixelPoint cursor) || cursor != expectedPoint ||
            WindowFromPoint(expectedPoint) != window)
            throw new InvalidOperationException("The exact foreground window has not retired capture or the driver no longer owns the left-button release.");
        SendLeftButtonUp(recordInsertion);
    }

    internal static WindowGeometry ReadWindowGeometry(nint window, uint processId)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyWindow(window, processId);
        if (!GetWindowRect(window, out Rect outer)) throw LastError("Cannot read the native window rectangle");
        if (!GetClientRect(window, out Rect client)) throw LastError("Cannot read the native client rectangle");
        uint windowDpi = GetDpiForWindow(window);
        if (windowDpi == 0 || outer.Right <= outer.Left || outer.Bottom <= outer.Top ||
            client.Right <= client.Left || client.Bottom <= client.Top)
            throw new InvalidOperationException("The exact child window has invalid outer or client geometry.");
        return new WindowGeometry(outer.Left, outer.Top, outer.Right, outer.Bottom,
            client.Right - client.Left, client.Bottom - client.Top, windowDpi);
    }

    internal static WindowGeometry PlaceInPrimaryLeftThird(nint window, uint processId, WindowGeometry initial)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyInputWindow(window, processId);
        if (IsZoomed(window))
            throw new InvalidOperationException("The child window is maximised and cannot be placed without changing its state.");
        if (ReadWindowGeometry(window, processId) != initial)
            throw new InvalidOperationException("The exact child window geometry changed before initial placement.");

        nint monitor = MonitorFromPoint(new PixelPoint(0, 0), MonitorDefaultToPrimary);
        var information = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref information))
            throw LastError("Cannot read the primary monitor work area");
        if ((information.Flags & MonitorInfoPrimary) == 0)
            throw new InvalidOperationException("Windows did not identify the selected monitor as primary.");

        long workWidth = (long)information.Work.Right - information.Work.Left;
        long workHeight = (long)information.Work.Bottom - information.Work.Top;
        int thirdWidth = checked((int)(workWidth / 3));
        int outerWidth = initial.Right - initial.Left;
        int outerHeight = initial.Bottom - initial.Top;
        if (workWidth <= 0 || workHeight <= 0 || thirdWidth <= 0 || outerWidth <= 0 || outerHeight <= 0)
            throw new InvalidOperationException("The primary monitor or child window has invalid physical dimensions.");
        if (outerWidth > thirdWidth || outerHeight > workHeight)
            throw new InvalidOperationException($"The child window outer size {outerWidth}×{outerHeight} does not fit the primary monitor's left-third work area {thirdWidth}×{workHeight}.");

        int left = checked(information.Work.Left + (thirdWidth - outerWidth) / 2);
        int top = checked((int)((long)information.Work.Top + (workHeight - outerHeight) / 2));
        const uint flags = SetWindowPosNoSize | SetWindowPosNoZOrder | SetWindowPosNoActivate |
            SetWindowPosNoOwnerZOrder | SetWindowPosAsyncWindowPos;
        if (!SetWindowPos(window, 0, left, top, 0, 0, flags))
            throw LastError("Cannot move the child window into the primary monitor's left third");
        return initial with { Left = left, Top = top, Right = checked(left + outerWidth), Bottom = checked(top + outerHeight) };
    }

    internal static PixelPoint VerifyRightResizeHit(nint window, uint processId, PixelPoint point)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyGuiThread(window, requireKeyboardFocus: false);
        VerifyUnheldInput();
        if (!GetCursorPos(out PixelPoint cursor) || cursor != point || WindowFromPoint(point) != window)
            throw new InvalidOperationException("The resize point no longer hits the exact foreground child window.");
        VerifyWindow(window, processId);
        nint packed = unchecked((nint)(int)((uint)(ushort)point.X | ((uint)(ushort)point.Y << 16)));
        if (SendMessageTimeoutW(window, NonClientHitTestMessage, 0, packed, SendMessageAbortIfHung,
                150, out nint hit) == 0)
            throw LastError("The exact window did not answer the bounded right-edge hit test");
        if (hit != (nint)HitRight)
            throw new InvalidOperationException("The selected native point is not the right-edge resize grip.");
        return point;
    }

    internal static CaptionButtonTarget GetCaptionButtonEdgeTarget(TestingWindow observation, uint processId,
        TestingWin32CaptionButtonState caption)
    {
        using var dpi = new PhysicalCoordinates();
        nint window = (nint)observation.Handle;
        VerifyWindow(window, processId);
        uint nativeDpi = GetDpiForWindow(window);
        if (nativeDpi == 0 || observation.Scale != nativeDpi / 96d || caption.Scale != observation.Scale ||
            !GetClientRect(window, out Rect client) || client.Left != 0 || client.Top != 0 ||
            client.Right != observation.PixelWidth || client.Bottom != observation.PixelHeight ||
            Math.Abs(caption.SurfaceWidth * caption.Scale - observation.PixelWidth) > 0.001 ||
            Math.Abs(caption.SurfaceHeight * caption.Scale - observation.PixelHeight) > 0.001)
            throw new InvalidOperationException("The caption layout no longer matches the exact HWND client extent and DPI.");

        int clientX = checked(FramePixelEdge.Round(caption.Left + caption.Width, caption.Scale) - 1);
        int clientY = FramePixelEdge.Round(caption.Top + caption.Height / 2, caption.Scale);
        int left = FramePixelEdge.Round(caption.Left, caption.Scale);
        int top = FramePixelEdge.Round(caption.Top, caption.Scale);
        int right = FramePixelEdge.Round(caption.Left + caption.Width, caption.Scale);
        int bottom = FramePixelEdge.Round(caption.Top + caption.Height, caption.Scale);
        if (clientX < left || clientX >= right || clientY < top || clientY >= bottom ||
            clientX < 0 || clientX >= client.Right || clientY < 0 || clientY >= client.Bottom)
            throw new InvalidOperationException("The caption button's exact right-edge pixel is outside its projected rectangle.");
        PixelPoint clientPoint = new(clientX, clientY);
        PixelPoint screenPoint = clientPoint;
        if (!ClientToScreen(window, ref screenPoint)) throw LastError("Cannot map the caption edge hit to screen pixels");
        return new CaptionButtonTarget(clientPoint, screenPoint, nativeDpi, client.Right, client.Bottom);
    }

    internal static CaptionButtonTarget GetXpMaximiseInteriorTarget(TestingWindow observation,
        uint processId, TestingWin32CaptionButtonState xpMaximise)
    {
        using var dpi = new PhysicalCoordinates();
        nint window = checked((nint)observation.Handle);
        VerifyWindow(window, processId);
        uint nativeDpi = GetDpiForWindow(window);
        if (nativeDpi == 0 || observation.Scale != nativeDpi / 96d || xpMaximise.Scale != observation.Scale ||
            !GetClientRect(window, out Rect client) || client.Left != 0 || client.Top != 0 ||
            client.Right != observation.PixelWidth || client.Bottom != observation.PixelHeight ||
            Math.Abs(xpMaximise.SurfaceWidth * xpMaximise.Scale - observation.PixelWidth) > 0.001 ||
            Math.Abs(xpMaximise.SurfaceHeight * xpMaximise.Scale - observation.PixelHeight) > 0.001)
            throw new InvalidOperationException("The XP Blue caption layout no longer matches the exact HWND client extent and DPI.");

        CaptionBoundaryPoint point = DeriveXpMaximiseInteriorPoint(xpMaximise);
        PixelPoint screen = new(point.ClientX, point.ClientY);
        if (!ClientToScreen(window, ref screen)) throw LastError("Cannot map the shared caption pixel to screen coordinates");
        return new CaptionButtonTarget(new PixelPoint(point.ClientX, point.ClientY), screen,
            nativeDpi, client.Right, client.Bottom);
    }

    internal static CaptionBoundaryPoint DeriveXpMaximiseInteriorPoint(TestingWin32CaptionButtonState xpMaximise)
    {
        if (xpMaximise.Button != 2 || xpMaximise.ThemeTreatment != (int)FrameThemeTreatment.WindowsXpBlue ||
            xpMaximise.CaptionLayout != CaptionLayout.Ordinary || xpMaximise.Maximised ||
            !double.IsFinite(xpMaximise.Scale) || xpMaximise.Scale <= 0 ||
            !double.IsFinite(xpMaximise.SurfaceWidth) || xpMaximise.SurfaceWidth <= 0 ||
            !double.IsFinite(xpMaximise.SurfaceHeight) || xpMaximise.SurfaceHeight <= 0 ||
            !double.IsFinite(xpMaximise.Left) || !double.IsFinite(xpMaximise.Top) ||
            !double.IsFinite(xpMaximise.Width) || xpMaximise.Width <= 0 ||
            !double.IsFinite(xpMaximise.Height) || xpMaximise.Height <= 0)
            throw new InvalidOperationException("The held target requires valid unmaximised XP Blue Maximise geometry.");
        int left = FramePixelEdge.Round(xpMaximise.Left, xpMaximise.Scale);
        int top = FramePixelEdge.Round(xpMaximise.Top, xpMaximise.Scale);
        int right = FramePixelEdge.Round(xpMaximise.Left + xpMaximise.Width, xpMaximise.Scale);
        int bottom = FramePixelEdge.Round(xpMaximise.Top + xpMaximise.Height, xpMaximise.Scale);
        if (right - left < 2 || bottom - top < 2)
            throw new InvalidOperationException("The exact XP Blue Maximise slot is too small for an interior test point.");
        int clientX = left + (right - left) / 4;
        int clientY = top + (bottom - top) / 4;
        if (clientX < 0 || clientX >= FramePixelEdge.Round(xpMaximise.SurfaceWidth, xpMaximise.Scale) ||
            clientY < 0 || clientY >= FramePixelEdge.Round(xpMaximise.SurfaceHeight, xpMaximise.Scale))
            throw new InvalidOperationException("The exact XP Blue Maximise interior point lies outside the committed surface.");
        return new CaptionBoundaryPoint("xp-maximise-interior", clientX, clientY, HitMaxButton);
    }

    internal static IReadOnlyList<CaptionBoundaryTarget> GetGroupedCaptionBoundaryTargets(TestingWindow observation,
        uint processId, TestingWin32CaptionButtonState minimise, TestingWin32CaptionButtonState maximise,
        TestingWin32CaptionButtonState close)
    {
        using var dpi = new PhysicalCoordinates();
        nint window = checked((nint)observation.Handle);
        VerifyWindow(window, processId);
        uint nativeDpi = GetDpiForWindow(window);
        if (nativeDpi == 0 || observation.Scale != nativeDpi / 96d ||
            !GetClientRect(window, out Rect client) || client.Left != 0 || client.Top != 0 ||
            client.Right != observation.PixelWidth || client.Bottom != observation.PixelHeight)
            throw new InvalidOperationException("The grouped caption observation no longer matches the exact HWND client extent and DPI.");

        CaptionBoundaryPoint[] points = DeriveGroupedCaptionBoundaryPoints(minimise, maximise, close,
            client.Right, client.Bottom);
        var result = new CaptionBoundaryTarget[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            PixelPoint clientPoint = new(points[i].ClientX, points[i].ClientY);
            PixelPoint screenPoint = clientPoint;
            if (!ClientToScreen(window, ref screenPoint)) throw LastError("Cannot map the grouped caption boundary to screen pixels");
            result[i] = new(points[i], screenPoint, nativeDpi, client.Right, client.Bottom);
        }
        return result;
    }

    internal static CaptionBoundaryPoint[] DeriveGroupedCaptionBoundaryPoints(
        TestingWin32CaptionButtonState minimise, TestingWin32CaptionButtonState maximise,
        TestingWin32CaptionButtonState close, int clientWidth, int clientHeight)
    {
        if (minimise.Button != 1 || maximise.Button != 2 || close.Button != 3 ||
            minimise.CaptionLayout != Gubb.Hosting.CaptionLayout.Grouped ||
            maximise.CaptionLayout != Gubb.Hosting.CaptionLayout.Grouped ||
            close.CaptionLayout != Gubb.Hosting.CaptionLayout.Grouped ||
            minimise.Maximised || maximise.Maximised || close.Maximised ||
            minimise.ExpectedHitCode != HitMinButton || maximise.ExpectedHitCode != HitMaxButton ||
            close.ExpectedHitCode != HitClose ||
            !SameGroupedCaptionGeometry(minimise, maximise) || !SameGroupedCaptionGeometry(minimise, close))
            throw new InvalidOperationException("Boundary points require one unmaximised committed grouped caption layout for all three buttons.");

        double scale = minimise.Scale;
        if (!double.IsFinite(scale) || scale <= 0 || !double.IsFinite(minimise.Border) || minimise.Border <= 0 ||
            !double.IsFinite(minimise.SurfaceWidth) || !double.IsFinite(minimise.SurfaceHeight) ||
            !double.IsFinite(minimise.TitleHeight) || !double.IsFinite(minimise.Left) ||
            !double.IsFinite(minimise.Top) || !double.IsFinite(minimise.Width) || !double.IsFinite(minimise.Height) ||
            !double.IsFinite(maximise.Left) || !double.IsFinite(maximise.Top) ||
            !double.IsFinite(maximise.Width) || !double.IsFinite(maximise.Height) ||
            !double.IsFinite(close.Left) || !double.IsFinite(close.Top) ||
            !double.IsFinite(close.Width) || !double.IsFinite(close.Height) ||
            Math.Abs(minimise.SurfaceWidth * scale - clientWidth) > 1 ||
            Math.Abs(minimise.SurfaceHeight * scale - clientHeight) > 1)
            throw new InvalidOperationException("The committed grouped caption geometry has invalid physical dimensions or scale.");
        if (Math.Abs(minimise.Left + minimise.Width - maximise.Left) > .001 ||
            Math.Abs(maximise.Left + maximise.Width - close.Left) > .001 ||
            minimise.Left <= minimise.Border || close.Left + close.Width >= minimise.SurfaceWidth - minimise.Border)
            throw new InvalidOperationException("The committed grouped caption buttons do not form the expected adjacent slots.");

        static int Before(double logical, double scale) => checked(FramePixelEdge.Round(logical, scale) - 1);
        static int AtOrAfter(double logical, double scale) => FramePixelEdge.Round(logical, scale);
        static int Centre(double logical, double scale) => FramePixelEdge.Round(logical, scale);
        double buttonY = minimise.Top + minimise.Height / 2;
        int seamY = Centre(buttonY, scale);
        int safeTitleX = Before(minimise.Left, scale);
        int resizeY = Centre((minimise.TitleHeight + minimise.SurfaceHeight) / 2, scale);
        double resizeEdge = minimise.SurfaceWidth - minimise.Border;
        int beforeResizeX = Before(resizeEdge, scale);
        int resizeX = AtOrAfter(resizeEdge, scale);
        CaptionBoundaryPoint[] points =
        [
            new("minimise-maximise-left", Before(minimise.Left + minimise.Width, scale), seamY, HitMinButton),
            new("minimise-maximise-right", AtOrAfter(maximise.Left, scale), seamY, HitMaxButton),
            new("maximise-close-left", Before(maximise.Left + maximise.Width, scale), seamY, HitMaxButton),
            new("maximise-close-right", AtOrAfter(close.Left, scale), seamY, HitClose),
            new("safe-title-left-of-buttons", safeTitleX, seamY, HitCaption),
            new("client-side-of-right-resize", beforeResizeX, resizeY, HitClient),
            new("right-resize-edge", resizeX, resizeY, HitRight)
        ];
        if (points.Any(point => point.ClientX < 0 || point.ClientX >= clientWidth ||
            point.ClientY < 0 || point.ClientY >= clientHeight ||
            point.ClientX is < short.MinValue or > short.MaxValue || point.ClientY is < short.MinValue or > short.MaxValue))
            throw new InvalidOperationException("A derived grouped caption boundary lies outside the exact client extent.");
        return points;
    }

    private static bool SameGroupedCaptionGeometry(TestingWin32CaptionButtonState first,
        TestingWin32CaptionButtonState second) => first.LayoutRevision == second.LayoutRevision &&
        first.Scale == second.Scale && first.SurfaceWidth == second.SurfaceWidth &&
        first.SurfaceHeight == second.SurfaceHeight && first.Border == second.Border &&
        first.TitleHeight == second.TitleHeight && first.Maximised == second.Maximised &&
        Math.Abs(first.Top - second.Top) < .001 && Math.Abs(first.Height - second.Height) < .001;

    internal static int VerifyCaptionRegionHit(nint window, uint processId, PixelPoint screenPoint,
        int expectedHitCode)
    {
        if (expectedHitCode is not (HitMinButton or HitMaxButton or HitClose or HitCaption or HitClient or HitRight))
            throw new ArgumentOutOfRangeException(nameof(expectedHitCode));
        return VerifyWindowHitCode(window, processId, screenPoint, expectedHitCode, leftButtonHeld: false);
    }

    internal static bool IsWindowIconic(nint window, uint processId)
    {
        VerifyWindow(window, processId);
        return IsIconic(window);
    }

    internal static int VerifyCaptionButtonHit(nint window, uint processId, PixelPoint screenPoint,
        int expectedHitCode)
    {
        if (expectedHitCode is not (HitMinButton or HitMaxButton or HitClose))
            throw new ArgumentOutOfRangeException(nameof(expectedHitCode));
        return VerifyWindowHitCode(window, processId, screenPoint, expectedHitCode, leftButtonHeld: false);
    }

    internal static int VerifyCapturedCaptionButtonHit(nint window, uint processId, PixelPoint screenPoint,
        int expectedHitCode)
    {
        if (expectedHitCode is not (HitMinButton or HitMaxButton or HitClose))
            throw new ArgumentOutOfRangeException(nameof(expectedHitCode));
        return VerifyWindowHitCode(window, processId, screenPoint, expectedHitCode, leftButtonHeld: true);
    }

    internal static int ReadCapturedCaptionHitCode(nint window, uint processId, PixelPoint screenPoint) =>
        ReadWindowHitCode(window, processId, screenPoint, leftButtonHeld: true);

    internal static int VerifyCaptionClientHit(nint window, uint processId, PixelPoint screenPoint,
        bool leftButtonHeld)
    {
        return VerifyWindowHitCode(window, processId, screenPoint, HitClient, leftButtonHeld, requireCapture: true);
    }

    internal static int VerifyOwnedReleaseCaptionClientHit(nint window, uint processId, PixelPoint screenPoint) =>
        VerifyWindowHitCode(window, processId, screenPoint, HitClient, leftButtonHeld: true, requireCapture: false);

    private static int VerifyWindowHitCode(nint window, uint processId, PixelPoint screenPoint,
        int expectedHitCode, bool leftButtonHeld, bool requireCapture = true)
    {
        int actual = ReadWindowHitCode(window, processId, screenPoint, leftButtonHeld, requireCapture);
        if (actual != expectedHitCode)
            throw new InvalidOperationException($"WM_NCHITTEST returned {actual}, expected {expectedHitCode} for the exact window hit.");
        return actual;
    }

    private static int ReadWindowHitCode(nint window, uint processId, PixelPoint screenPoint,
        bool leftButtonHeld, bool requireCapture = true)
    {
        using var dpi = new PhysicalCoordinates();
        if (screenPoint.X is < short.MinValue or > short.MaxValue ||
            screenPoint.Y is < short.MinValue or > short.MaxValue)
            throw new InvalidOperationException("The exact caption hit point cannot be represented by WM_NCHITTEST coordinates.");
        VerifyForeground(window, processId);
        if (leftButtonHeld)
        {
            if (requireCapture)
            {
                VerifyWindowCapture(window);
                VerifyActiveWindowCapture(window);
            }
            else
            {
                var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
                if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot inspect exact caption release state");
                if (information.Active != window || information.Capture != 0)
                    throw new InvalidOperationException("The exact active HWND has not retired caption capture.");
            }
            if (GetAsyncKeyState(LeftButton) >= 0)
                throw new InvalidOperationException("The owned left button is no longer held during the caption drag.");
            foreach (int code in HeldInputChecks.Skip(1))
                if (GetAsyncKeyState(code) < 0)
                    throw new InvalidOperationException($"Another input (virtual key 0x{code:X2}) is held during the caption drag.");
        }
        else
        {
            VerifyGuiThread(window, requireKeyboardFocus: false);
            VerifyUnheldInput();
        }
        if (WindowFromPoint(screenPoint) != window)
            throw new InvalidOperationException("The projected caption edge point no longer lies on the exact foreground HWND.");
        VerifyWindow(window, processId);
        return SendNonClientHitTest(window, screenPoint);
    }

    internal static void SendCapturedLeftButtonUp(nint window, uint processId, PixelPoint point,
        Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        VerifyWindowCapture(window);
        VerifyActiveWindowCapture(window);
        VerifyPointerPositionAndHit(window, processId, point);
        if (GetAsyncKeyState(LeftButton) >= 0)
            throw new InvalidOperationException("The driver no longer owns the captured left button to release.");
        foreach (int code in HeldInputChecks.Skip(1))
            if (GetAsyncKeyState(code) < 0)
                throw new InvalidOperationException($"Another input (virtual key 0x{code:X2}) is held during caption release.");
        SendLeftButtonUp(recordInsertion);
    }

    internal static CaptionButtonTarget GetCaptionClientTarget(TestingWindow observation, uint processId,
        TestingWin32CaptionButtonState caption)
    {
        using var dpi = new PhysicalCoordinates();
        nint window = (nint)observation.Handle;
        VerifyWindow(window, processId);
        uint nativeDpi = GetDpiForWindow(window);
        if (nativeDpi == 0 || observation.Scale != nativeDpi / 96d || caption.Scale != observation.Scale ||
            !GetClientRect(window, out Rect client) || client.Left != 0 || client.Top != 0 ||
            client.Right != observation.PixelWidth || client.Bottom != observation.PixelHeight ||
            Math.Abs(caption.SurfaceWidth * caption.Scale - observation.PixelWidth) > 0.001 ||
            Math.Abs(caption.SurfaceHeight * caption.Scale - observation.PixelHeight) > 0.001)
            throw new InvalidOperationException("The caption layout no longer matches the exact HWND client extent and DPI.");

        int clientX = client.Right / 2;
        int clientY = checked((int)Math.Ceiling((caption.Border + caption.TitleHeight + 2) * caption.Scale));
        if (clientX < 0 || clientX >= client.Right || clientY < 0 || clientY >= client.Bottom)
            throw new InvalidOperationException("The exact non-button client hit does not fit below the caption title.");
        PixelPoint clientPoint = new(clientX, clientY);
        PixelPoint screenPoint = clientPoint;
        if (!ClientToScreen(window, ref screenPoint)) throw LastError("Cannot map the non-button caption cancellation hit to screen pixels");
        return new CaptionButtonTarget(clientPoint, screenPoint, nativeDpi, client.Right, client.Bottom);
    }

    private static void VerifyActiveWindowCapture(nint window)
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot inspect exact caption capture");
        if (information.Active != window || information.Capture != window)
            throw new InvalidOperationException("The exact active HWND no longer owns caption capture.");
    }

    private static void VerifyPointerPositionAndHit(nint window, uint processId, PixelPoint point)
    {
        if (!GetCursorPos(out PixelPoint cursor) || cursor != point || WindowFromPoint(point) != window)
            throw new InvalidOperationException("The caption release point no longer hits the exact foreground HWND.");
        VerifyWindow(window, processId);
    }

    internal static void RequireNativeSizingLoop(nint window, uint processId)
    {
        NativeSizingState state = ReadNativeSizingState(window, processId);
        if (state.MoveSizeWindow != window || !state.MoveSizeActive)
            throw new InvalidOperationException("Win32 has not bound its native sizing loop to the exact child window.");
    }

    internal static void RequireNativeCaptionMoveLoop(nint window, uint processId)
    {
        NativeSizingState state = ReadNativeSizingState(window, processId);
        if (!OwnsNativeSizingLoop(window, state))
            throw new InvalidOperationException("Win32 has not bound its native move loop and capture to the exact child window.");
    }

    internal static bool OwnsNativeSizingLoop(nint window, NativeSizingState state) =>
        window != 0 && state.MoveSizeWindow == window && state.MoveSizeActive &&
        (state.Capture == 0 || state.Capture == window);

    internal static NativeSizingState ReadNativeSizingState(nint window, uint processId)
    {
        uint targetThread = VerifyWindow(window, processId);
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(targetThread, ref information)) throw LastError("Cannot inspect the native window sizing loop");
        return new NativeSizingState(information.MoveSize, (information.Flags & 0x02) != 0, information.Capture);
    }

    internal static void MoveNativeSizingPointer(nint window, uint processId, PixelPoint point)
    {
        using var dpi = new PhysicalCoordinates();
        RequireNativeSizingLoop(window, processId);
        if (!SetCursorPos(point.X, point.Y)) throw LastError("Cannot move the exact native sizing pointer");
        if (!GetCursorPos(out PixelPoint cursor) || cursor != point)
            throw new InvalidOperationException($"The native sizing pointer stopped at {cursor}, expected physical screen point {point}.");
        RequireNativeSizingLoop(window, processId);
    }

    internal static void MoveNativeSizingPointer(nint window, uint processId, PixelPoint point, Action afterMove)
    {
        ArgumentNullException.ThrowIfNull(afterMove);
        using var dpi = new PhysicalCoordinates();
        RequireNativeCaptionMoveLoop(window, processId);
        if (!SetCursorPos(point.X, point.Y)) throw LastError("Cannot move the exact native sizing pointer");
        afterMove();
        RequireNativeCaptionMoveLoop(window, processId);
    }

    internal static nint VerifyCaptionMoveWorkArea(nint window, uint processId,
        WindowGeometry initial, PixelPoint start, PixelPoint destination, int deltaX, int deltaY)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyWindow(window, processId);
        if (ReadWindowGeometry(window, processId) != initial)
            throw new InvalidOperationException("The exact HWND geometry changed before caption-move work-area admission.");
        nint monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        var information = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref information))
            throw LastError("Cannot read the exact window monitor work area for caption movement");
        Rect work = information.Work;
        int expectedLeft = checked(initial.Left + deltaX);
        int expectedTop = checked(initial.Top + deltaY);
        int expectedRight = checked(initial.Right + deltaX);
        int expectedBottom = checked(initial.Bottom + deltaY);
        static bool Inside(Rect bounds, PixelPoint point) => point.X >= bounds.Left && point.X < bounds.Right &&
            point.Y >= bounds.Top && point.Y < bounds.Bottom;
        if (work.Right <= work.Left || work.Bottom <= work.Top || !Inside(work, start) || !Inside(work, destination) ||
            expectedLeft < work.Left || expectedTop < work.Top || expectedRight > work.Right || expectedBottom > work.Bottom)
            throw new InvalidOperationException("The fixed caption drag or translated outer HWND would leave its current monitor work area.");
        return monitor;
    }

    internal static bool IsWindowOnMonitor(nint window, uint processId, nint expectedMonitor)
    {
        VerifyWindow(window, processId);
        return expectedMonitor != 0 && MonitorFromWindow(window, MonitorDefaultToNearest) == expectedMonitor;
    }

    internal static void ReleaseNativeSizingLeftButton(nint window, uint processId, PixelPoint point,
        Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyForeground(window, processId);
        NativeSizingState state = ReadNativeSizingState(window, processId);
        if (state.MoveSizeWindow == window && state.MoveSizeActive)
            RequireNativeCaptionMoveLoop(window, processId);
        else if (state.MoveSizeWindow == 0 && !state.MoveSizeActive && state.Capture == 0)
        {
            ReleaseOwnedLeftButton(window, processId, point, recordInsertion);
            return;
        }
        else
            throw new InvalidOperationException("The native caption move is owned by a different or unrecognised Win32 state.");
        if (state.Capture != 0 && state.Capture != window)
            throw new InvalidOperationException("A different HWND owns capture during the native caption move.");
        if (GetAsyncKeyState(LeftButton) >= 0 || !GetCursorPos(out PixelPoint cursor) || cursor != point ||
            WindowFromPoint(point) != window)
            throw new InvalidOperationException("The exact foreground HWND no longer owns the held caption-move pointer.");
        foreach (int code in HeldInputChecks.Skip(1))
            if (GetAsyncKeyState(code) < 0)
                throw new InvalidOperationException($"Another input (virtual key 0x{code:X2}) is held during the native caption move.");
        SendLeftButtonUp(recordInsertion);
    }

    internal static void SendLeftButtonUp(Action<int, int> recordInsertion)
    {
        using var dpi = new PhysicalCoordinates();
        uint inserted = SendInput(1, [Mouse(MouseLeftUp)], InputSize);
        int error = Marshal.GetLastPInvokeError();
        recordInsertion(1, (int)inserted);
        if (inserted != 1)
            throw new InvalidOperationException($"SendInput inserted {inserted} of 1 mouse-up event (Win32 error {error}).");
    }

    internal static void VerifyWindowCapture(nint window)
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot measure native scrollbar drag capture");
        if (information.Capture != window)
            throw new InvalidOperationException("The TextEditor no longer owns native capture during scrollbar thumb movement.");
    }

    internal static void VerifyNoNativeCapture()
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot verify native capture cleanup");
        if (information.Capture != 0)
            throw new InvalidOperationException("Native pointer capture remains after TextEditor scrollbar cleanup.");
    }

    internal static void VerifyUnheldInputState() => VerifyUnheldInput();

    internal static void Wheel(nint window, uint processId, PixelPoint point, bool horizontal, int detents,
        Action<int, int> recordInsertion, nint ownerWindow = 0)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyPointerAtInPhysicalCoordinates(window, processId, point, ownerWindow);
        uint flags = horizontal ? MouseHorizontalWheel : MouseWheel;
        uint data = unchecked((uint)(detents * WheelDelta));
        uint inserted = SendInput(1, [Mouse(flags, data)], InputSize);
        int error = Marshal.GetLastPInvokeError();
        recordInsertion(1, (int)inserted);
        if (inserted != 1)
            throw new InvalidOperationException($"SendInput inserted {inserted} of 1 wheel event (Win32 error {error}).");
    }

    internal static void Press(nint window, uint processId, ushort key, Action<int, int> recordInsertion,
        nint ownerWindow = 0)
    {
        VerifyForeground(window, processId, ownerWindow);
        VerifyGuiThread(window, requireKeyboardFocus: true);
        VerifyUnheldInput();
        if (GetAsyncKeyState(key) < 0)
            throw new InvalidOperationException($"Virtual key 0x{key:X2} is already held down.");
        uint extended = IsExtendedKey(key) ? KeyboardExtended : 0;
        InsertPair(Keyboard(key, extended), Keyboard(key, extended | KeyboardUp), recordInsertion);
    }

    internal static void TypeTextBatch(nint window, uint processId, string text, int offset, int count,
        Action<int, int> recordInsertion, nint ownerWindow = 0)
    {
        VerifyKeyboardTarget(window, processId, ownerWindow);
        var inputs = new Input[count * 2];
        for (int index = 0; index < count; index++)
        {
            ushort character = text[offset + index];
            inputs[index * 2] = KeyboardUnicodeInput(character, KeyboardUnicode);
            inputs[index * 2 + 1] = KeyboardUnicodeInput(character, KeyboardUnicode | KeyboardUp);
        }
        InsertKeyboardSequence(inputs, recordInsertion);
    }

    internal static void PressChord(nint window, uint processId, GubbTestChord chord,
        Action<int, int> recordInsertion, nint ownerWindow = 0)
    {
        VerifyKeyboardTarget(window, processId, ownerWindow);
        ushort modifier = chord is GubbTestChord.ShiftEnter or GubbTestChord.ShiftTab or
            GubbTestChord.ShiftF3 or GubbTestChord.ShiftF8 or GubbTestChord.ShiftHome or GubbTestChord.ShiftEnd
            ? (ushort)0x10 : (ushort)0x11;
        ushort key = chord switch
        {
            GubbTestChord.ControlF => 0x46,
            GubbTestChord.ControlS => 0x53,
            GubbTestChord.ControlC => 0x43,
            GubbTestChord.ControlX => 0x58,
            GubbTestChord.ControlV => 0x56,
            GubbTestChord.ControlZ => 0x5A,
            GubbTestChord.ControlY => 0x59,
            GubbTestChord.ShiftEnter => 0x0D,
            GubbTestChord.ShiftTab => 0x09,
            GubbTestChord.ControlA => 0x41,
            GubbTestChord.ShiftF3 => 0x72,
            GubbTestChord.ShiftHome => 0x24,
            GubbTestChord.ShiftEnd => 0x23,
            GubbTestChord.ShiftF8 => 0x77,
            _ => throw new ArgumentOutOfRangeException(nameof(chord))
        };
        if (GetAsyncKeyState(key) < 0)
            throw new InvalidOperationException($"Virtual key 0x{key:X2} is already held down.");
        uint extended = IsExtendedKey(key) ? KeyboardExtended : 0;
        InsertKeyboardSequence(
        [
            Keyboard(modifier, 0),
            Keyboard(key, extended),
            Keyboard(key, extended | KeyboardUp),
            Keyboard(modifier, KeyboardUp)
        ], recordInsertion);
    }

    internal static void PressCtrlF(nint window, uint processId, nint expectedLayout, Action<int, int> recordInsertion)
    {
        VerifyKeyboardTarget(window, processId);
        if (KeyboardLayoutHandle(window, processId) != expectedLayout)
            throw new InvalidOperationException("The target Windows keyboard layout changed before Ctrl+F insertion.");
        if (VkKeyScanExW('f', expectedLayout) != 0x0046 || MapVirtualKeyExW(0x46, 4, expectedLayout) != 0x21 ||
            MapVirtualKeyExW(0xA2, 4, expectedLayout) != 0x1D)
            throw new InvalidOperationException("The target Windows layout no longer qualifies for the Ctrl+F key/scancode mapping.");
        InsertKeyboardSequence(
        [
            Keyboard(0xA2, 0),
            Keyboard(0x46, 0),
            Keyboard(0x46, KeyboardUp),
            Keyboard(0xA2, KeyboardUp)
        ], recordInsertion);
    }

    internal static void VerifyKeyboardTarget(nint window, uint processId, nint ownerWindow = 0)
    {
        VerifyForeground(window, processId, ownerWindow);
        VerifyGuiThread(window, requireKeyboardFocus: true);
        VerifyUnheldInput();
    }

    internal static nint FindCloseWindow(uint processId)
    {
        nint result = 0;
        bool ambiguous = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner != processId || !IsWindowVisible(window) || GetWindow(window, 4) != 0) return true;
            if (result == 0)
            {
                result = window;
                return true;
            }
            ambiguous = true;
            return false;
        }, 0);
        return ambiguous ? 0 : result;
    }

    internal static WindowClient? FindVisibleWindowByTitle(string exactTitle)
        => FindVisibleWindowByTitles([exactTitle]);

    internal static WindowClient? FindVisibleWindowByTitles(IReadOnlyCollection<string> exactTitles)
    {
        if (exactTitles.Count == 0 || exactTitles.Any(string.IsNullOrEmpty) || exactTitles.Distinct(StringComparer.Ordinal).Count() != exactTitles.Count)
            throw new ArgumentException("At least one distinct exact window title is required.", nameof(exactTitles));
        var matches = new List<(nint Handle, string Title)>();
        var caption = new StringBuilder(exactTitles.Max(title => title.Length) + 2);
        bool enumerated = EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            int length = GetWindowTextW(window, caption, caption.Capacity);
            if (length == 0 || !exactTitles.Contains(caption.ToString(), StringComparer.Ordinal)) return true;
            matches.Add((window, caption.ToString()));
            return true;
        }, 0);
        if (!enumerated) throw LastError("Cannot enumerate top-level windows for the WSLg launch marker");
        string? title = SelectUniqueExactWindowTitle(matches.Select(match => match.Title), exactTitles);
        if (title is null) return null;
        nint match = matches.Single(candidate => candidate.Title == title).Handle;

        using var dpi = new PhysicalCoordinates();
        uint thread = GetWindowThreadProcessId(match, out uint processId);
        VerifyInputWindow(match, processId);
        uint windowDpi = GetDpiForWindow(match);
        if (windowDpi == 0 || thread == 0)
            throw new InvalidOperationException("The WSLg projection does not report a live window thread and DPI.");
        if (!GetClientRect(match, out Rect client)) throw LastError("Cannot read the WSLg projection client area");
        if (client.Left != 0 || client.Top != 0 || client.Right <= 0 || client.Bottom <= 0)
            throw new InvalidOperationException("The WSLg projection does not report a positive client extent.");
        PixelPoint origin = default;
        if (!ClientToScreen(match, ref origin)) throw LastError("Cannot map the WSLg projection client origin to screen pixels");
        return new WindowClient(match, processId, thread, windowDpi, origin, client.Right, client.Bottom);
    }

    internal static string? SelectUniqueExactWindowTitle(IEnumerable<string> observedTitles, IReadOnlyCollection<string> exactTitles)
    {
        string[] matches = observedTitles.Where(title => exactTitles.Contains(title, StringComparer.Ordinal)).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException("Multiple visible top-level windows have an exact WSLg projection title.");
        return matches.SingleOrDefault();
    }

    internal static PixelPoint ReadPointerPosition()
    {
        using var dpi = new PhysicalCoordinates();
        if (!GetCursorPos(out PixelPoint cursor)) throw LastError("Cannot read the screen pointer");
        return cursor;
    }

    internal static void VerifyPointerAt(nint window, uint processId, PixelPoint point)
    {
        using var dpi = new PhysicalCoordinates();
        VerifyPointerAtInPhysicalCoordinates(window, processId, point);
    }

    internal static void VerifyCapturedPointerAt(nint window, uint processId, PixelPoint point)
    {
        using var dpi = new PhysicalCoordinates();
        _ = VerifyWindow(window, processId);
        if (!IsWindowVisible(window))
            throw new InvalidOperationException($"Captured pointer endpoint HWND {FormatHandle(window)} is not visible.");
        if (IsIconic(window))
            throw new InvalidOperationException($"Captured pointer endpoint HWND {FormatHandle(window)} is minimised.");
        if (!IsWindowEnabled(window))
            throw new InvalidOperationException($"Captured pointer endpoint HWND {FormatHandle(window)} is disabled.");

        nint foreground = GetForegroundWindow();
        if (foreground != window)
            throw new InvalidOperationException($"Captured pointer endpoint foreground HWND {FormatHandle(foreground)} differs from expected HWND {FormatHandle(window)}.");

        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot inspect captured TextEditor pointer endpoint state");
        if (information.Active != window)
            throw new InvalidOperationException($"Captured pointer endpoint active HWND {FormatHandle(information.Active)} differs from expected HWND {FormatHandle(window)}.");
        if (information.Capture != window)
            throw new InvalidOperationException($"Captured pointer endpoint capture HWND {FormatHandle(information.Capture)} differs from expected HWND {FormatHandle(window)}.");
        if ((information.Flags & 0x02) != 0)
            throw new InvalidOperationException($"A native move/size gesture is active during the captured TextEditor pointer endpoint check (flags=0x{information.Flags:X}).");
        if ((information.Flags & 0x1C) != 0)
            throw new InvalidOperationException(
                $"A native menu mode is active during the captured TextEditor pointer endpoint check (flags=0x{information.Flags:X}).");
        if (information.MenuOwner != 0)
            throw new InvalidOperationException(
                $"Native menu owner HWND {FormatHandle(information.MenuOwner)} is active during the captured TextEditor pointer endpoint check.");

        if (GetAsyncKeyState(LeftButton) >= 0)
            throw new InvalidOperationException("The driver-owned Left button is no longer held during the captured TextEditor pointer endpoint check.");
        foreach (int key in HeldInputChecks.Skip(1))
            if (GetAsyncKeyState(key) < 0)
                throw new InvalidOperationException($"Unexpected input virtual key 0x{key:X2} is held during the captured TextEditor pointer endpoint check.");

        if (!GetCursorPos(out PixelPoint cursor)) throw LastError("Cannot read the captured TextEditor endpoint pointer");
        if (cursor != point)
            throw new InvalidOperationException($"Captured pointer endpoint is at {cursor}, expected physical screen point {point}.");
        nint hit = WindowFromPoint(cursor);
        if (hit != window)
            throw new InvalidOperationException($"Captured pointer endpoint hits HWND {FormatHandle(hit)}, expected HWND {FormatHandle(window)}.");
    }

    private static void VerifyPointerAtInPhysicalCoordinates(nint window, uint processId, PixelPoint point,
        nint ownerWindow = 0)
    {
        VerifyForeground(window, processId, ownerWindow);
        VerifyGuiThread(window, requireKeyboardFocus: false);
        VerifyUnheldInput();
        if (!GetCursorPos(out PixelPoint cursor)) throw LastError("Cannot read the screen pointer");
        if (cursor != point)
            throw new InvalidOperationException($"Pointer moved from the verified screen hit point {point} to {cursor}.");
        VerifyHitWindow(window, processId, cursor, ownerWindow);
    }

    internal static void RequestClose(nint window, uint processId)
    {
        VerifyWindow(window, processId);
        if (!PostMessageW(window, CloseMessage, 0, 0)) throw LastError("Cannot post WM_CLOSE to the child window");
    }

    private static void VerifyInputWindow(nint window, uint processId, nint ownerWindow = 0)
    {
        VerifyWindow(window, processId);
        if (ownerWindow != 0) VerifyOwnedChildWindow(window, ownerWindow, processId);
        if (!IsWindowVisible(window) || IsIconic(window) || !IsWindowEnabled(window))
            throw new InvalidOperationException("The child window is hidden, minimised or disabled.");
    }

    internal static void VerifyForeground(nint window, uint processId, nint ownerWindow = 0)
    {
        VerifyInputWindow(window, processId, ownerWindow);
        nint foreground = GetForegroundWindow();
        if (foreground != window)
            throw new InvalidOperationException($"Foreground HWND {FormatHandle(foreground)} differs from child HWND {FormatHandle(window)}. Input stopped.");
    }

    private static void VerifyGuiThread(nint window, bool requireKeyboardFocus)
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref information)) throw LastError("Cannot read foreground input state");
        if (information.Active != window || information.Capture != 0 || (information.Flags & 0x1E) != 0 ||
            (requireKeyboardFocus && information.Focus != window))
            throw new InvalidOperationException("Foreground input state changed, lacks focus, or has an active native gesture.");
    }

    private static int SendNonClientHitTest(nint window, PixelPoint screenPoint)
    {
        if (screenPoint.X is < short.MinValue or > short.MaxValue ||
            screenPoint.Y is < short.MinValue or > short.MaxValue)
            throw new InvalidOperationException("The exact non-client hit point cannot be represented by WM_NCHITTEST coordinates.");
        nint packed = unchecked((nint)(int)((uint)(ushort)screenPoint.X | ((uint)(ushort)screenPoint.Y << 16)));
        if (SendMessageTimeoutW(window, NonClientHitTestMessage, 0, packed, SendMessageAbortIfHung,
                150, out nint hit) == 0)
            throw LastError("The exact Gubb-drawn caption edge did not answer the bounded non-client hit test");
        return checked((int)hit);
    }

    private static void VerifyHitWindow(nint window, uint processId, PixelPoint point, nint ownerWindow = 0)
    {
        nint hit = WindowFromPoint(point);
        if (hit != window)
            throw new InvalidOperationException($"Screen point {point} hits HWND {FormatHandle(hit)} instead of child HWND {FormatHandle(window)}.");
        VerifyInputWindow(hit, processId, ownerWindow);
    }

    internal static void VerifyOwnedChildWindow(nint childWindow, nint ownerWindow, uint processId)
    {
        _ = VerifyOwnedChildWindow(childWindow, ownerWindow, processId, null, null);
    }

    internal static (uint ChildThreadId, uint OwnerThreadId) VerifyOwnedChildWindow(nint childWindow, nint ownerWindow,
        uint processId, uint? expectedChildThreadId, uint? expectedOwnerThreadId)
    {
        uint ownerThread = VerifyWindow(ownerWindow, processId);
        uint childThread = VerifyWindow(childWindow, processId);
        if (childWindow == ownerWindow || GetWindow(childWindow, 4) != ownerWindow)
            throw new InvalidOperationException($"Child HWND {FormatHandle(childWindow)} is not directly owned by expected owner HWND {FormatHandle(ownerWindow)}.");
        if (expectedChildThreadId.HasValue && childThread != expectedChildThreadId.Value ||
            expectedOwnerThreadId.HasValue && ownerThread != expectedOwnerThreadId.Value)
            throw new InvalidOperationException("The native child or owner UI thread changed after dialog selection.");
        return (childThread, ownerThread);
    }

    internal static (bool ChildEnabled, bool OwnerEnabled, uint ChildThreadId, uint OwnerThreadId)
        ReadOwnedChildEnabledState(nint childWindow, nint ownerWindow, uint processId,
            uint expectedChildThreadId, uint expectedOwnerThreadId)
    {
        (uint childThread, uint ownerThread) = VerifyOwnedChildWindow(childWindow, ownerWindow, processId,
            expectedChildThreadId, expectedOwnerThreadId);
        return (IsWindowEnabled(childWindow), IsWindowEnabled(ownerWindow), childThread, ownerThread);
    }

    private static void VerifyUnheldInput()
    {
        foreach (int code in HeldInputChecks)
            if (GetAsyncKeyState(code) < 0)
                throw new InvalidOperationException($"A modifier or mouse button (virtual key 0x{code:X2}) is held down.");
    }

    private static void InsertPair(Input down, Input up, Action<int, int> recordInsertion)
    {
        uint inserted = SendInput(2, [down, up], InputSize);
        int error = Marshal.GetLastPInvokeError();
        recordInsertion(2, (int)inserted);
        if (inserted == 2) return;
        string release = string.Empty;
        if (inserted == 1)
        {
            uint released = SendInput(1, [up], InputSize);
            int releaseError = Marshal.GetLastPInvokeError();
            recordInsertion(1, (int)released);
            release = released == 1 ? " Released the input inserted by this run." : $" Releasing that input failed (Win32 error {releaseError}).";
        }
        throw new InvalidOperationException($"SendInput inserted {inserted} of 2 events (Win32 error {error}).{release}");
    }

    private static void InsertKeyboardSequence(Input[] inputs, Action<int, int> recordInsertion)
    {
        if (inputs.Length == 0) return;
        uint inserted = SendInput((uint)inputs.Length, inputs, InputSize);
        int error = Marshal.GetLastPInvokeError();
        recordInsertion(inputs.Length, (int)inserted);
        if (inserted == inputs.Length) return;

        // SendInput can insert only a prefix; release only synthetic key-downs in that prefix.
        var held = new List<SyntheticKey>();
        for (int index = 0; index < inserted; index++)
        {
            KeyboardInput input = inputs[index].Union.Keyboard;
            SyntheticKey key = SyntheticKey.From(input);
            if ((input.Flags & KeyboardUp) == 0) held.Add(key);
            else
            {
                int heldIndex = held.FindLastIndex(current => current == key);
                if (heldIndex >= 0) held.RemoveAt(heldIndex);
            }
        }

        string releaseResult = string.Empty;
        if (held.Count != 0)
        {
            Input[] releases = held.AsEnumerable().Reverse().Select(CreateRelease).ToArray();
            uint released = SendInput((uint)releases.Length, releases, InputSize);
            int releaseError = Marshal.GetLastPInvokeError();
            recordInsertion(releases.Length, (int)released);
            releaseResult = released == releases.Length
                ? $" Released {released} synthetic key event(s) inserted by this batch."
                : $" Release sent {released} of {releases.Length} synthetic key event(s) (Win32 error {releaseError}).";
        }
        throw new InvalidOperationException($"SendInput inserted {inserted} of {inputs.Length} keyboard events (Win32 error {error}).{releaseResult}");
    }

    private static Input CreateRelease(SyntheticKey key) => key.Unicode
        ? KeyboardUnicodeInput(key.ScanCode, KeyboardUnicode | KeyboardUp)
        : key.ScanCodeInput ? KeyboardScan(key.ScanCode, key.Extended | KeyboardUp) : Keyboard(key.VirtualKey, key.Extended | KeyboardUp);

    private static Input Mouse(uint flags, uint data = 0) => new()
    {
        Union = new InputUnion { Mouse = new MouseInput { MouseData = data, Flags = flags } }
    };

    private static Input Keyboard(ushort key, uint flags) => new()
    {
        Type = 1,
        Union = new InputUnion { Keyboard = new KeyboardInput { Key = key, Flags = flags } }
    };

    private static Input KeyboardUnicodeInput(ushort character, uint flags) => new()
    {
        Type = 1,
        Union = new InputUnion { Keyboard = new KeyboardInput { ScanCode = character, Flags = flags } }
    };

    private static Input KeyboardScan(ushort scanCode, uint flags) => new()
    {
        Type = 1,
        Union = new InputUnion { Keyboard = new KeyboardInput { ScanCode = scanCode, Flags = KeyboardScanCode | flags } }
    };

    private static bool IsExtendedKey(ushort key) => key is 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28;

    private readonly record struct SyntheticKey(ushort VirtualKey, ushort ScanCode, bool Unicode, bool ScanCodeInput,
        uint Extended)
    {
        internal static SyntheticKey From(KeyboardInput input) => new(input.Key, input.ScanCode,
            (input.Flags & KeyboardUnicode) != 0, (input.Flags & KeyboardScanCode) != 0,
            input.Flags & KeyboardExtended);
    }

    private static string GetObjectName(nint handle)
    {
        var buffer = new StringBuilder(512);
        if (handle == 0 || !GetUserObjectInformationW(handle, 2, buffer, (uint)(buffer.Capacity * sizeof(char)), out _))
            throw LastError("Cannot identify the input window station or desktop");
        return buffer.ToString();
    }

    private static string FormatHandle(nint handle) => $"0x{(nuint)handle:X}";

    private static Win32Exception LastError(string operation) => new(Marshal.GetLastPInvokeError(), operation);

    internal readonly record struct ClickPoint(PixelPoint Screen, PixelPoint Client, double LogicalX, double LogicalY);

    internal readonly record struct CaptionButtonTarget(PixelPoint Client, PixelPoint Screen,
        uint Dpi, int ClientWidth, int ClientHeight);
    internal readonly record struct CaptionBoundaryPoint(string Name, int ClientX, int ClientY, int ExpectedHitCode);
    internal readonly record struct CaptionBoundaryTarget(CaptionBoundaryPoint Point, PixelPoint Screen,
        uint Dpi, int ClientWidth, int ClientHeight);

    internal readonly record struct WindowClient(nint Handle, uint ProcessId, uint ThreadId, uint Dpi, PixelPoint Origin,
        int Width, int Height);

    internal readonly record struct WindowGeometry(int Left, int Top, int Right, int Bottom,
        int ClientWidth, int ClientHeight, uint Dpi);

    internal readonly record struct NativeSizingState(nint MoveSizeWindow, bool MoveSizeActive, nint Capture);

    internal readonly record struct PointerEvidence(PixelPoint Screen, PixelPoint Client,
        double LogicalX, double LogicalY, nint HitWindow, nint ForegroundWindow, uint Dpi,
        int ClientWidth, int ClientHeight);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct PixelPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal Rect Monitor;
        internal Rect Work;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal Rect CaretBounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputUnion Union; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] internal MouseInput Mouse;
        [FieldOffset(0)] internal KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint MouseData, Flags, Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort Key, ScanCode;
        internal uint Flags, Time;
        internal nuint ExtraInfo;
    }

    // Set and restore the calling thread's context within one synchronous native operation.
    private readonly struct PhysicalCoordinates : IDisposable
    {
        private readonly nint _old = SetThreadDpiAwarenessContext(-4);

        public PhysicalCoordinates()
        {
            if (_old == 0) throw LastError("Cannot use per-monitor DPI coordinates");
        }

        public void Dispose() => SetThreadDpiAwarenessContext(_old);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowsCallback(nint window, nint argument);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetProcessWindowStation();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder text, uint length, out uint requiredLength);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint MapVirtualKeyExW(uint code, uint mapType, nint keyboardLayout);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern short VkKeyScanExW(char character, nint keyboardLayout);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint argument);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint timeoutMilliseconds, out nint result);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref PixelPoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint window, ref PixelPoint point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PixelPoint point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo information);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PixelPoint point);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, int flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(PixelPoint point, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo information);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, [In] Input[] inputs, int inputSize);
}
