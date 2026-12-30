using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Platform.Win32;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Gpu;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting.Win32;

/// <summary>Creates the Win32 UI context and exposes Win32-specific UI operations.</summary>
public static class Win32Hosting
{
    /// <summary>Creates the GDI renderer used for ordinary Win32 Gubb UI windows.</summary>
    /// <returns>A renderer that draws Gubb controls with GDI.</returns>
    /// <remarks>Ordinary Gubb UI supports Native, GubbDrawn and Frameless frames. GDI rejects UI previews, and direct GDI rendering requires the Native system frame.</remarks>
    public static UiRendering CreateGdiRendering() => new(new GdiRenderFactory());

    internal static UiRendering CreateSoftwareRendering() =>
        new(new CpuRenderFactory(static _ => new Win32CpuPresenter()));

    internal static UiRendering CreateDirect3D11Rendering() =>
        new(new GpuRenderFactory("Direct3D11", UiNativeTargetKind.Win32,
            static target => new Direct3D11Surface(target.Window, 1, 1)));

    internal static UiRendering CreateDirect3D12Rendering() =>
        new(new GpuRenderFactory("Direct3D12", UiNativeTargetKind.Win32,
            static target => new Direct3D12Surface(target.Window, 1, 1)));

    internal static UiRendering CreateOpenGLRendering() =>
        new(new GpuRenderFactory("OpenGL", UiNativeTargetKind.Win32,
            static target => new OpenGLSurface(new Win32OpenGLContext(target))));

    /// <summary>Projects a Gubb window and selected controls into Windows UI Automation.</summary>
    /// <param name="window">An open window owned by a Win32 context.</param>
    /// <param name="options">The control names, optional status label, and document-generation source.</param>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The window has no open Win32 native window, or the call is not made on its STA owner thread.</exception>
    public static void EnableAccessibility(UiWindow window, Win32AccessibilityOptions options)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Win32 UI Automation must be enabled from the window's STA owner thread.");
        window.GetOpenNativeWindow<Win32NativeWindow>().EnableAccessibility(window, options);
    }

    /// <summary>Shows the Win32 folder picker owned by an open Gubb window.</summary>
    /// <param name="owner">The open window that owns the picker.</param>
    /// <returns>The selected folder path, or null when the user cancels.</returns>
    /// <remarks>The picker is a native modal operation; Gubb suspends owner input until it returns.</remarks>
    public static string? PickFolder(UiWindow owner) => Win32FolderPicker.PickFolder(owner);

    /// <summary>Runs a synchronous native modal operation owned by this open Win32 window.</summary>
    /// <typeparam name="TResult">The application-owned result returned by the native operation.</typeparam>
    /// <param name="owner">The open Win32 window that owns the native modal operation.</param>
    /// <param name="show">Shows the native operation with the owner's borrowed HWND.</param>
    /// <param name="cancel">Cancels the active native operation when the owner is approved to close.</param>
    /// <returns>The value returned by <paramref name="show"/>.</returns>
    /// <remarks>Call on the owner's STA thread. The HWND is valid for use only while <paramref name="show"/> is running.</remarks>
    public static TResult RunOwnedModal<TResult>(UiWindow owner, Func<nint, TResult> show, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(cancel);

        Win32NativeWindow native = owner.GetOpenNativeWindow<Win32NativeWindow>();
        nint ownerHandle = native.Handle;
        if (ownerHandle == 0 || !NativeMethods.IsWindow(ownerHandle))
            throw new InvalidOperationException("The owner has no live Win32 window handle.");
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("A Win32 native modal operation requires the owner STA thread.");

        bool IsExactLiveOwner() => owner.NativeIsOpen &&
            ReferenceEquals(owner.GetOpenNativeWindow<Win32NativeWindow>(), native) &&
            native.Handle == ownerHandle && NativeMethods.IsWindow(ownerHandle);

        bool IsEnabled() => IsExactLiveOwner() && NativeMethods.IsWindowEnabled(ownerHandle);

        void SetEnabled(bool enabled)
        {
            if (IsExactLiveOwner()) NativeMethods.EnableWindow(ownerHandle, enabled);
        }

        return owner.RunOwnedNativeModal(() =>
        {
            if (!IsExactLiveOwner())
                throw new InvalidOperationException("The Win32 owner changed before the native modal operation started.");
            return show(ownerHandle);
        }, cancel, IsEnabled, SetEnabled);
    }

    internal static string? PickOpenFile(UiWindow owner, string? suggestedName,
        IReadOnlyList<Win32FileTypeFilter>? filters)
        => Win32FolderPicker.PickOpenFile(owner, suggestedName, filters);

    internal static string? PickSaveFile(UiWindow owner, string? suggestedName,
        IReadOnlyList<Win32FileTypeFilter>? filters)
        => Win32FolderPicker.PickSaveFile(owner, suggestedName, filters);

    /// <summary>Creates a Gubb context backed by the Win32 window and message-loop implementation.</summary>
    /// <param name="rendering">The renderer used for Gubb content.</param>
    /// <param name="options">Context-wide exit and theme settings. Wayland-specific settings are ignored by this host.</param>
    /// <returns>A context whose windows are created and serviced on the calling thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rendering"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException">The context options are invalid.</exception>
    /// <remarks>This does not require the calling thread to be STA unless a Win32 operation, such as UI Automation or an owned modal, requires it.</remarks>
    public static UiContext CreateContext(UiRendering rendering, UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(rendering);
        var fixedThemeSheets = UiContext.ValidateOptions(options);
        return UiContext.CreateWithNative(static () => new Win32NativeContext(), rendering, options, fixedThemeSheets);
    }

    internal static UiContext CreateNativeChildContext(UiRendering rendering, UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(rendering);
        var fixedThemeSheets = UiContext.ValidateOptions(options);
        return UiContext.CreateWithNative(static () => new Win32NativeContext(clipChildWindows: true), rendering, options, fixedThemeSheets);
    }
}

internal sealed class Win32FailedCleanupOwners
{
    private readonly HashSet<object> _windows = new(ReferenceEqualityComparer.Instance);
    private bool _wakeWindowUnresolved, _wakeClassUnresolved;

    internal bool HasUnresolvedOwners => _windows.Count != 0 || _wakeWindowUnresolved || _wakeClassUnresolved;
    internal int WindowCount => _windows.Count;
    internal bool ContainsWindow(object window) => _windows.Contains(window);
    internal void RegisterWindow(object window) => _windows.Add(window ?? throw new ArgumentNullException(nameof(window)));
    internal void ReleaseWindow(object window) => _windows.Remove(window);
    internal void SetWakeWindowUnresolved(bool unresolved) => _wakeWindowUnresolved = unresolved;
    internal void SetWakeClassUnresolved(bool unresolved) => _wakeClassUnresolved = unresolved;
    internal void RelinquishWakeWindow(bool classStillRegistered)
    {
        _wakeWindowUnresolved = false;
        _wakeClassUnresolved = classStillRegistered;
    }
}

internal sealed class Win32NativeContext : IUiNativeContext
{
    private const int ErrorClassDoesNotExist = 1411;
    private const uint WmNcDestroy = 0x0082;
    private static readonly object NativeCleanupRootGate = new();
    private static readonly HashSet<Win32NativeContext> NativeCleanupRoots = [];
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly NativeMethods.WindowProcedure _procedure;
    private readonly string _className = $"Gubb.Hosting.Win32.Context.{Guid.NewGuid():N}";
    private readonly object _wakeGate = new();
    private readonly List<Win32NativeWindow> _windows = [];
    private readonly Win32FailedCleanupOwners _failedCleanupOwners = new();
    private readonly Queue<Win32AccessibilitySession> _accessibilityRetirements = new();
    private readonly bool _clipChildWindows;
    private int _windowProcedureDepth;
    private nint _instance, _wakeWindow;
    private bool _classRegistered, _disposed, _retained, _disposeInProgress;
    internal Func<nint, bool> DestroyWindowOperation { get; set; } = NativeMethods.DestroyWindow;
    internal Func<nint, bool> IsWindowOperation { get; set; } = NativeMethods.IsWindow;
    internal Func<string, nint, bool> UnregisterClassOperation { get; set; } = NativeMethods.UnregisterClassW;
    private bool _systemAppearanceDirty;
    private bool _systemTextSettingsDirty;
    internal bool IsRetained => _retained;
    public bool HasPendingCleanup
    {
        get { lock (_wakeGate) return _failedCleanupOwners.HasUnresolvedOwners || _accessibilityRetirements.Count != 0; }
    }
    internal bool ClipChildWindows => _clipChildWindows;

    internal static bool IsNativeCloseShortcut(uint message, nuint wParam) =>
        (message is NativeMethods.WmSysKeyDown or NativeMethods.WmSysKeyUp) &&
        wParam == NativeMethods.VkF4 && NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;

    internal static bool IsNativeOutlineSystemShortcut(uint message, nuint wParam) =>
        IsNativeCloseShortcut(message, wParam) ||
        (message is NativeMethods.WmSysKeyDown or NativeMethods.WmSysKeyUp &&
         NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0 &&
         wParam is NativeMethods.VkTab or NativeMethods.VkEscape);

    internal Win32NativeContext(bool clipChildWindows = false)
    {
        _clipChildWindows = clipChildWindows;
        _procedure = WindowProcedure;
        // Force creation of this thread's message queue before accepting cross-thread wake requests.
        NativeMethods.PeekMessageW(out _, 0, 0, 0, 0);
        CreateWakeWindow();
    }

    private void CreateWakeWindow()
    {
        _instance = NativeMethods.GetModuleHandleW(null);
        if (_instance == 0) throw LastError("GetModuleHandleW failed.");
        nint cursor = NativeMethods.LoadCursorW(0, (nint)32512);
        if (cursor == 0) throw LastError("LoadCursorW(IDC_ARROW) failed.");
        var klass = new NativeMethods.WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClassEx>(),
            WindowProcedure = _procedure,
            Instance = _instance,
            Cursor = cursor,
            ClassName = _className
        };
        if (NativeMethods.RegisterClassExW(ref klass) == 0) throw LastError("RegisterClassExW failed for the hosting wake window.");
        _classRegistered = true;
        try
        {
            _wakeWindow = NativeMethods.CreateWindowExW(0, _className, string.Empty, 0, 0, 0, 0, 0,
                (nint)(-3), 0, _instance, 0);
        }
        catch (Exception createError)
        {
            if (UnregisterClassOrConfirmAbsent(UnregisterClassOperation, _className, _instance,
                    "UnregisterClassW failed after wake-window creation threw.", out Exception? cleanupError)) _classRegistered = false;
            else
            {
                _failedCleanupOwners.SetWakeClassUnresolved(true);
                UpdateCleanupRoot();
                throw new AggregateException("Creating the hosting wake window and unregistering its class both failed; the context retains its native resources.",
                    createError, cleanupError!);
            }
            throw;
        }
        if (_wakeWindow == 0)
        {
            Exception failure = LastError("CreateWindowExW failed for the hosting wake window.");
            if (!UnregisterClassOrConfirmAbsent(UnregisterClassOperation, _className, _instance,
                    "UnregisterClassW failed after wake-window creation failed.", out Exception? cleanupError))
            {
                _failedCleanupOwners.SetWakeClassUnresolved(true);
                UpdateCleanupRoot();
                failure = new AggregateException(failure, cleanupError!);
            }
            else _classRegistered = false;
            throw failure;
        }
    }

    public void Open(IUiNativeWindowClient window)
    {
        Verify();
        window.ValidateForOpen();
        window.ValidateNativeTarget(UiNativeTargetKind.Win32);
        var native = new Win32NativeWindow(this, window, _instance);
        bool handedToCommonWindow = false;
        try
        {
            native.Create();
            _windows.Add(native);
            handedToCommonWindow = true;
            window.Initialise(native);
            window.Show();
            window.ThrowIfCallbackFailed();
        }
        catch (Exception primary)
        {
            if (!handedToCommonWindow)
            {
                try { native.Dispose(); }
                catch (Exception cleanup)
                {
                    _windows.Add(native);
                    RegisterFailedWindowCleanup(native);
                    throw new AggregateException("Native window opening and cleanup both failed; the context retains its native resources for retry.", primary, cleanup);
                }
                _windows.Remove(native);
            }
            throw;
        }
    }

    internal void Remove(Win32NativeWindow window) => _windows.Remove(window);

    internal int PumpGameEvents(int maximumMessages, out bool quitRequested)
    {
        Verify();
        if (maximumMessages < 1) throw new ArgumentOutOfRangeException(nameof(maximumMessages));
        int processed = 0;
        quitRequested = false;
        while (processed < maximumMessages && NativeMethods.PeekMessageW(out NativeMethods.Message message, 0, 0, 0, NativeMethods.PmRemove))
        {
            if (message.Id == NativeMethods.WmQuit)
            {
                quitRequested = true;
                break;
            }
            Translate(ref message);
            NativeMethods.DispatchMessageW(ref message);
            foreach (Win32NativeWindow window in _windows.ToArray()) window.Client.ThrowIfCallbackFailed();
            DrainAccessibilityRetirements();
            processed++;
            if (_windows.Any(window => window.Client is Win32GameWindowClient client && client.CloseRequested)) break;
        }
        return processed;
    }

    internal nint GetOwnerHandle(UiWindow owner)
    {
        Win32NativeWindow? native = _windows.FirstOrDefault(candidate => ReferenceEquals(candidate.Client.OrdinaryWindow, owner));
        if (native is null || native.Handle == 0)
            throw new InvalidOperationException("The requested Win32 owner has no open native window in this context.");
        return native.Handle;
    }

    public bool Wake()
    {
        lock (_wakeGate) return !_disposed && _wakeWindow != 0 && NativeMethods.PostMessageW(_wakeWindow, Win32PostWake.Message, 0, 0);
    }
    public UiSystemAppearance ReadSystemAppearance() => ToSystemAppearance(WindowFrameTheme.ReadAppearance().State);
    public bool TryGetSystemAppearanceChange(out UiSystemAppearance appearance)
    {
        if (!_systemAppearanceDirty) { appearance = UiSystemAppearance.Unavailable; return false; }
        _systemAppearanceDirty = false;
        appearance = ReadSystemAppearance();
        return true;
    }
    public bool TryGetSystemTextSettingsChange()
    {
        if (!_systemTextSettingsDirty) return false;
        _systemTextSettingsDirty = false;
        return true;
    }
    internal void NotifySystemAppearanceChanged()
    {
        if (_systemAppearanceDirty) return;
        _systemAppearanceDirty = true;
        Wake();
    }
    internal void NotifySystemTextSettingsChanged()
    {
        if (_systemTextSettingsDirty) return;
        _systemTextSettingsDirty = true;
        Wake();
    }
    private static UiSystemAppearance ToSystemAppearance(WindowFrameTheme.Appearance appearance) => appearance switch
    {
        WindowFrameTheme.Appearance.Light => UiSystemAppearance.Light,
        WindowFrameTheme.Appearance.Dark => UiSystemAppearance.Dark,
        WindowFrameTheme.Appearance.NoPreference => UiSystemAppearance.NoPreference,
        _ => UiSystemAppearance.Unavailable
    };
    public void RetainUntilProcessExit()
    {
        foreach (Win32NativeWindow window in _windows) window.DisableAccessibilityForContextExit();
        if (_windowProcedureDepth == 0) DrainAccessibilityRetirements();
        _retained = true;
    }

    internal void EnterWindowProcedure() => _windowProcedureDepth++;
    internal void LeaveWindowProcedure() => _windowProcedureDepth--;

    public void Run(IUiNativeLoopClient context)
    {
        Verify();
        while (true)
        {
            Pump(0x04070000, 16, context); // Input gets a bounded turn before painting and posted callbacks.
            Pump(0x00200000, 8, context);
            Pump(0, 32, context);
            context.ThrowIfCallbackFailed();
            if (context.ExitRequestPending) context.ProcessExitRequest();
            if (context.ShouldExitNow) return;
            context.ProcessSystemAppearanceChange();
            context.ProcessSystemTextSettingsChange();
            context.ThrowIfCallbackFailed();
            if (context.ProcessContextPosts()) return;
            foreach (Win32NativeWindow window in _windows.ToArray()) window.RunPosted();
            DrainAccessibilityRetirements();
            context.ThrowIfCallbackFailed();
            if (context.ShouldExitNow) return;
            if (context.ExitRequestPending || context.HasPendingContextPosts || _windows.Any(window => window.HasPostedWork)) continue;
            int result = NativeMethods.GetMessageW(out NativeMethods.Message message, 0, 0, 0);
            if (result == -1) throw LastError("GetMessageW failed.");
            if (result == 0) throw new InvalidOperationException("The hosting thread received WM_QUIT outside its context lifecycle.");
            Dispatch(ref message, context);
            DrainAccessibilityRetirements();
        }
    }

    private void Pump(uint category, int limit, IUiNativeLoopClient context)
    {
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < limit; i++)
        {
            if (!NativeMethods.PeekMessageW(out NativeMethods.Message message, 0, 0, 0,
                    NativeMethods.PmRemove | category)) return;
            if (message.Id == NativeMethods.WmQuit) throw new InvalidOperationException("WM_QUIT was posted outside the hosting context lifecycle.");
            Dispatch(ref message, context);
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(8)) return;
        }
    }

    private void Dispatch(ref NativeMethods.Message message, IUiNativeLoopClient context)
    {
        context.ProcessSystemTextSettingsChange();
        context.ThrowIfCallbackFailed();
        Translate(ref message);
        NativeMethods.DispatchMessageW(ref message);
        context.ProcessSystemTextSettingsChange();
        context.ThrowIfCallbackFailed();
    }

    private void Translate(ref NativeMethods.Message message)
    {
        Win32NativeWindow? target = null;
        if (message.Id is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown)
        {
            foreach (Win32NativeWindow window in _windows)
            {
                if (window.Handle != message.Window) continue;
                target = window;
                break;
            }
            if (target?.OwnsOutlineResizeInput == true && !IsNativeOutlineSystemShortcut(message.Id, message.WParam)) return;
            if (target?.Client.OrdinaryWindow?.IsOwnerModalInputBlocked == true &&
                !IsNativeCloseShortcut(message.Id, message.WParam)) return;
            if (message.Id == NativeMethods.WmKeyDown && message.WParam == NativeMethods.VkEscape &&
                target?.Client.OrdinaryWindow?.ShouldSuppressMiddleClickAutoScrollEscapeTranslation == true) return;
            if (message.Id == NativeMethods.WmKeyDown && target?.Client.OrdinaryWindow is { } shortcutWindow &&
                target.TryGetControlShortcutSymbol(message.WParam, message.LParam, out char symbol) &&
                shortcutWindow.HasRegisteredControlShortcutSymbol(symbol)) return;
        }
        NativeMethods.TranslateMessage(ref message);
    }

    internal void QueueAccessibilityRetirement(Win32AccessibilitySession session)
    {
        lock (_wakeGate) _accessibilityRetirements.Enqueue(session);
        Wake();
    }

    internal void ScheduleAccessibilityRetirementRetry(Win32AccessibilitySession session)
    {
        lock (_wakeGate) _accessibilityRetirements.Enqueue(session);
        if (_wakeWindow != 0 && NativeMethods.SetTimer(_wakeWindow, 11, 50, 0) != 0) return;
        Wake();
    }

    private void DrainAccessibilityRetirements()
    {
        if (_windowProcedureDepth != 0) return;
        while (true)
        {
            Win32AccessibilitySession? session;
            lock (_wakeGate) session = _accessibilityRetirements.Count == 0 ? null : _accessibilityRetirements.Dequeue();
            if (session is null) return;
            if (!session.Retire()) return;
        }
    }

    private nint WindowProcedure(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (message == NativeMethods.WmDestroy) return 0;
        if (message == WmNcDestroy && _disposed && _wakeWindow == hwnd)
        {
            _wakeWindow = 0;
            _failedCleanupOwners.RelinquishWakeWindow(_classRegistered);
            UpdateCleanupRoot();
            return 0;
        }
        if (message == Win32PostWake.Message) return 0;
        if (message == NativeMethods.WmTimer && wParam == 11)
        {
            NativeMethods.KillTimer(hwnd, 11);
            return 0;
        }
        return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_retained) { if (_windowProcedureDepth == 0) DrainAccessibilityRetirements(); return; }
        VerifyOwnerThread();
        if (_disposeInProgress || _disposed && !HasPendingCleanup) return;
        _disposeInProgress = true;
        try { DisposeCore(); }
        finally { _disposeInProgress = false; }
    }

    private void DisposeCore()
    {
        lock (_wakeGate) _disposed = true;
        Exception? failure = null;
        foreach (Win32NativeWindow window in _windows.ToArray())
        {
            try { window.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        }
        DrainAccessibilityRetirements();
        lock (_wakeGate)
        {
            if (_wakeWindow == 0) _failedCleanupOwners.RelinquishWakeWindow(_classRegistered);
            if (_wakeWindow != 0)
            {
                if (DestroyOwnedWindow(ref _wakeWindow, DestroyWindowOperation, IsWindowOperation,
                        "DestroyWindow failed for the hosting wake window.") is { } destroyError)
                {
                    _failedCleanupOwners.SetWakeWindowUnresolved(true);
                    failure = Combine(failure, destroyError);
                }
                else _failedCleanupOwners.SetWakeWindowUnresolved(false);
            }
            if (_classRegistered && _wakeWindow == 0)
            {
                if (UnregisterClassOrConfirmAbsent(UnregisterClassOperation, _className, _instance,
                        "UnregisterClassW failed for the hosting wake window.", out Exception? unregisterError))
                {
                    _classRegistered = false;
                    _failedCleanupOwners.SetWakeClassUnresolved(false);
                }
                else
                {
                    _failedCleanupOwners.SetWakeClassUnresolved(true);
                    failure = Combine(failure, unregisterError!);
                }
            }
        }
        UpdateCleanupRoot();
        if (failure is not null) throw failure;
    }

    private void Verify()
    {
        VerifyOwnerThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void VerifyOwnerThread()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("The Win32 context is owner-thread-only.");
    }

    internal void UpdateCleanupRoot()
    {
        lock (NativeCleanupRootGate)
        {
            if (_failedCleanupOwners.HasUnresolvedOwners) NativeCleanupRoots.Add(this);
            else NativeCleanupRoots.Remove(this);
        }
    }

    internal void RegisterFailedWindowCleanup(Win32NativeWindow window)
    {
        _failedCleanupOwners.RegisterWindow(window);
        UpdateCleanupRoot();
    }

    internal void ReleaseFailedWindowCleanup(Win32NativeWindow window)
    {
        _failedCleanupOwners.ReleaseWindow(window);
        UpdateCleanupRoot();
    }

    internal static Win32Exception LastError(string message) => new(Marshal.GetLastPInvokeError(), message);
    private static Exception Combine(Exception? first, Exception next) => first is null ? next : new AggregateException(first, next);
    internal static Exception? DestroyOwnedWindow(ref nint handle, Func<nint, bool> destroy,
        Func<nint, bool> isWindow, string message)
    {
        if (handle == 0) return null;
        nint ownedHandle = handle;
        if (destroy(ownedHandle)) { handle = 0; return null; }
        int errorCode = Marshal.GetLastPInvokeError();
        if (!isWindow(ownedHandle)) { handle = 0; return null; }
        handle = ownedHandle;
        return new Win32Exception(errorCode, message);
    }
    internal static bool UnregisterClassOrConfirmAbsent(Func<string, nint, bool> unregister, string className,
        nint instance, string message, out Exception? failure)
    {
        if (unregister(className, instance)) { failure = null; return true; }
        int errorCode = Marshal.GetLastPInvokeError();
        if (errorCode == ErrorClassDoesNotExist) { failure = null; return true; }
        failure = new Win32Exception(errorCode, message);
        return false;
    }
}

internal sealed class Win32NativeWindow : IUiNativeWindow, IUiNativeClipboard, IUiNativeFileIconSource,
    IUiTestingKeyboardFactsWindow, IUiTestingWin32HeaderPointerRouteTraceWindow, IUiNativeFileDrop,
    IUiNativeFolderPicker, IDisposable
{
    private const uint WmHostWake = Win32PostWake.Message;
    private const uint WmRetryPaint = 0x8000 + 77;
    private const nuint RetryTimer = 7;
    private const nuint ContinuousTimer = 8;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwaBorderColor = 34;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const uint FramelessWindowStyle = 0x80000000; // WS_POPUP: a top-level window without caption or border bits.
    private readonly Win32NativeContext _context;
    private readonly IUiNativeWindowClient _window;
    private readonly nint _instance;
    private readonly string _className = $"Gubb.Hosting.Win32.Window.{Guid.NewGuid():N}";
    private readonly NativeMethods.WindowProcedure _procedure;
    private readonly WindowPostQueue _posts;
    private readonly Action<Action> _executePosted;
    private readonly Action _drainPosted;
    private readonly Win32NativeClipboard _clipboard;
    private readonly byte[] _shortcutKeyboardState = new byte[256];
    private readonly char[] _shortcutTranslationBuffer = new char[2];
    private Win32AccessibilitySession? _accessibility;
    private bool _accessibilityRefreshQueued;
    private nint _hwnd;
    private bool _classRegistered, _created, _shown, _destroyPending, _destroyInProgress, _disposed, _paintRetryPending;
    private bool _pickerAltDReleasePending;
    private uint _pickerAltDKeyIdentity;
    private uint? _menuBarF10KeyIdentity;
    private bool _paintActive, _paintPending;
    private bool _trackingMouse, _continuousDemand;
    private bool _trackingNonClient;
    private char? _pendingTextHighSurrogate;
    private Control? _pendingTextControl;
    private long _pendingTextAttachment, _pendingTextFocusRevision, _pendingTextInputRevision, _pendingTextTargetRevision;
    private ControlCoordinator.DisableRevisionStamp? _pendingTextDisableStamp;
    private bool _frameActive;
    private bool _nativeFrameGesture;
    private long _contentPointerMoveMessageSerial;
    private Win32ResizeOutline? _resizeOutline;
    private OutlineResizeGesture? _outlineResizeGesture;
    private NativeMethods.Point _outlineMinimumTrack, _outlineMaximumTrack;
    private bool _outlineTrackLimitsObserved, _outlineExpectedCaptureChange, _outlineResizeAdmissionPending, _outlineResizeAdmissionCancelled;
    private bool _endingMenuNativeOwnership, _menuPointerCapture, _contentPointerCapture;
    private bool _expectedContentReleaseCaptureChange;
    private bool _expectedCancelReleaseCaptureChange;
    private long _captureGeneration, _captureAcquisitionGeneration, _expectedCancelReleaseCaptureGeneration;
    private int _hoveredFrameButton, _pressedFrameButton;
    private long _pressedFrameLayoutGeneration;
    private int _callbackDepth;
    private uint _pixelWidth, _pixelHeight;
    private nint _pendingFrameRegion;
    private FrameWindowRegion? _appliedFrameRegion;
    private int? _appliedDwmCornerPreference;
    private bool _dwmCornerPreferenceUnsupported;
    private double _scale = 1;
    private double _contentOffsetX, _contentOffsetY;
    private Queue<TestingWin32HeaderPointerRouteEvent>? _testingPointerRouteEvents;
    private bool _testingPointerRouteTraceArmed;
    private long _testingPointerRouteSequence;
    private Func<double, double, bool>? _fileDropCanAccept;
    private Action<IReadOnlyList<string>, double, double>? _fileDropHandler;

    private readonly record struct FrameWindowRegion(int Left, int Top, int Right, int Bottom, int RadiusPixels);

    internal Win32NativeWindow(Win32NativeContext context, IUiNativeWindowClient window, nint instance)
    {
        _context = context; _window = window; _instance = instance; _procedure = WindowProcedure;
        _clipboard = new Win32NativeClipboard(() => _hwnd);
        _posts = new WindowPostQueue(_context.Wake, window.OrdinaryWindow is { } ordinary
            ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ordinary) : null);
        _executePosted = window.RunPosted;
        _drainPosted = () => _posts.RunBatch(_executePosted);
    }

    internal bool TryGetControlShortcutSymbol(nuint virtualKey, nint keyMessage, out char symbol)
    {
        symbol = default;
        if (NativeMethods.GetKeyState(NativeMethods.VkControl) >= 0 || NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0 ||
            NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0)
            return false;

        byte[] keyState = _shortcutKeyboardState;
        if (!NativeMethods.GetKeyboardState(keyState)) return false;
        keyState[NativeMethods.VkControl] = 0;
        keyState[0xA2] = 0; // Left Control
        keyState[0xA3] = 0; // Right Control
        long message = keyMessage;
        uint scanCode = (uint)((message >> 16) & 0xFF);
        if ((message & (1L << 24)) != 0) scanCode |= 0xE000;
        char[] translated = _shortcutTranslationBuffer;
        int length = NativeMethods.ToUnicodeEx((uint)virtualKey, scanCode, keyState, translated, translated.Length,
            flags: 4, keyboardLayout: NativeMethods.GetKeyboardLayout(0));
        if (length != 1 || translated[0] is not ('+' or '-' or '0')) return false;
        symbol = translated[0];
        return true;
    }

    public WindowPostQueue Posts => _posts;
    internal IUiNativeWindowClient Client => _window;
    internal nint Handle => _hwnd;
    internal bool IsMaximised => _hwnd != 0 && NativeMethods.IsZoomed(_hwnd);
    internal nint Instance => _instance;
    internal double Scale => _scale;
    internal bool IsChildDrawable => IsCanvasDrawable(_hwnd);
    internal bool IsInNativeCallback => _callbackDepth != 0;
    internal nint AccessibilityHandle => _hwnd;
    internal event Action? ChildGeometryChanged;

    TestingKeyboardFacts IUiTestingKeyboardFactsWindow.ReadTestingKeyboardFacts()
    {
        if (_hwnd == 0) throw new ObjectDisposedException(nameof(Win32NativeWindow));
        nint layout = NativeMethods.GetKeyboardLayout(0);
        if (layout == 0) throw new InvalidOperationException("The target UI thread has no current keyboard layout.");
        short capsLock = NativeMethods.GetKeyState(0x14);
        return new TestingKeyboardFacts(layout.ToInt64(), (capsLock & 1) != 0, capsLock < 0);
    }

    void IUiTestingWin32HeaderPointerRouteTraceWindow.ArmTestingHeaderPointerRouteTrace()
    {
        _testingPointerRouteEvents = new Queue<TestingWin32HeaderPointerRouteEvent>();
        _testingPointerRouteSequence = 0;
        _testingPointerRouteTraceArmed = true;
    }

    TestingWin32HeaderPointerRouteTrace IUiTestingWin32HeaderPointerRouteTraceWindow.ReadTestingHeaderPointerRouteTrace() =>
        new(_testingPointerRouteEvents?.OrderBy(entry => entry.Sequence).ToArray() ?? []);

    private TestingWin32HeaderPointerRouteTraceState CaptureTestingPointerRouteState()
    {
        UiWindow? ordinary = _window.OrdinaryWindow;
        var coordinatorState = ordinary?.Coordinator?.TestingPointerRouteState;
        if (coordinatorState is not { } state)
            return new TestingWin32HeaderPointerRouteTraceState(false, null, null, null, null, false, false, null, null);
        bool finitePointer = double.IsFinite(state.X) && double.IsFinite(state.Y);
        return new TestingWin32HeaderPointerRouteTraceState(state.HasHostViewport,
            Finite(state.Viewport.X), Finite(state.Viewport.Y), Finite(state.Viewport.Width), Finite(state.Viewport.Height),
            state.PointerInside, finitePointer, finitePointer ? state.X : null, finitePointer ? state.Y : null);
    }

    private void RecordTestingPointerRouteEvent(long sequence, long contentMoveSerial, int callbackDepth,
        string message, string route, int? rawX, int? rawY,
        double? contentX, double? contentY, string conversion, string? error,
        TestingWin32HeaderPointerRouteTraceState before)
    {
        if (!_testingPointerRouteTraceArmed || _testingPointerRouteEvents is not { } events) return;
        if (events.Count == TestingProtocol.MaximumWin32HeaderPointerRouteTraceEvents)
            events.Dequeue();
        events.Enqueue(new TestingWin32HeaderPointerRouteEvent(sequence, _hwnd.ToInt64(), contentMoveSerial,
            callbackDepth, _callbackDepth, message, route, rawX, rawY, Finite(contentX), Finite(contentY),
            conversion, error, before, CaptureTestingPointerRouteState()));
    }

    private static double? Finite(double? value) => value is double finite && double.IsFinite(finite) ? finite : null;

    ClipboardWriteResult IUiNativeClipboard.WriteClipboardText(string text) => _clipboard.WriteClipboardText(text);
    void IUiNativeClipboard.ReadClipboardText(Action<ClipboardReadResult> completed) => _clipboard.ReadClipboardText(completed);
    IUiNativeFileIconSession IUiNativeFileIconSource.CreateFileIconSession() => new Win32FileIconSession();

    void IUiNativeFileDrop.SetFileDropHandler(Func<double, double, bool>? canAccept,
        Action<IReadOnlyList<string>, double, double>? handler)
    {
        if (_window.OrdinaryWindow is null)
            throw new NotSupportedException("File drops are available only on ordinary windows.");
        if (handler is not null && (_hwnd == 0 || !_created || _destroyPending || _destroyInProgress))
            throw new ObjectDisposedException(nameof(Win32NativeWindow), "File drops require a live native window.");
        if (_hwnd == 0)
        {
            _fileDropCanAccept = null;
            _fileDropHandler = null;
            return;
        }
        if (handler is not null && _fileDropHandler is not null)
            throw new InvalidOperationException("This native window already has a file-drop handler.");
        NativeMethods.DragAcceptFiles(_hwnd, handler is not null);
        _fileDropCanAccept = canAccept;
        _fileDropHandler = handler;
    }

    internal LogicalBounds ToScreen(LogicalBounds bounds)
    {
        if (_hwnd == 0) throw new COMException("The UI Automation window is no longer available.", Win32AccessibilityConstants.UiaEElementNotAvailable);
        var origin = new Win32AccessibilityNativeMethods.Point();
        if (!Win32AccessibilityNativeMethods.ClientToScreen(_hwnd, ref origin))
            throw Win32NativeContext.LastError("ClientToScreen failed while querying UI Automation bounds.");
        double contentOffsetY = _window.OrdinaryWindow?.ContentSurfaceOffsetY(_contentOffsetY) ?? _contentOffsetY;
        double contentOffsetX = _window.OrdinaryWindow?.ContentSurfaceOffsetX(_contentOffsetX) ?? _contentOffsetX;
        return new(origin.X + (contentOffsetX + bounds.X) * _scale,
            origin.Y + (contentOffsetY + bounds.Y) * _scale,
            bounds.Width * _scale, bounds.Height * _scale);
    }

    internal (double X, double Y) ToContent(double screenX, double screenY)
    {
        if (_hwnd == 0) throw new COMException("The UI Automation window is no longer available.", Win32AccessibilityConstants.UiaEElementNotAvailable);
        var point = new NativeMethods.Point { X = checked((int)Math.Round(screenX)), Y = checked((int)Math.Round(screenY)) };
        if (!NativeMethods.ScreenToClient(_hwnd, ref point))
            throw Win32NativeContext.LastError("ScreenToClient failed while hit testing a UI Automation point.");
        double contentOffsetY = _window.OrdinaryWindow?.ContentSurfaceOffsetY(_contentOffsetY) ?? _contentOffsetY;
        double contentOffsetX = _window.OrdinaryWindow?.ContentSurfaceOffsetX(_contentOffsetX) ?? _contentOffsetX;
        return (point.X / _scale - contentOffsetX,
            point.Y / _scale - contentOffsetY);
    }

    internal void QueueAccessibilityRetirement(Win32AccessibilitySession session) => _context.QueueAccessibilityRetirement(session);
    internal void ScheduleAccessibilityRetirementRetry(Win32AccessibilitySession session) => _context.ScheduleAccessibilityRetirementRetry(session);
    internal void AccessibilityRetired(Win32AccessibilitySession session)
    {
        if (ReferenceEquals(_accessibility, session)) _accessibility = null;
    }

    internal void EnableAccessibility(UiWindow window, Win32AccessibilityOptions options)
    {
        if (!ReferenceEquals(_window.OrdinaryWindow, window))
            throw new InvalidOperationException("UI Automation is available only for an ordinary hosted window.");
        if (_accessibility is not null)
            throw new InvalidOperationException("UI Automation is already enabled for this window.");
        var session = new Win32AccessibilitySession(this, window, options);
        session.CaptureInitialSnapshot();
        _accessibility = session;
    }

    internal void DisableAccessibilityForContextExit() => _accessibility?.OnContextRetained(_hwnd);

    internal nint ReturnAccessibilityRoot(nint hwnd, nuint wParam, nint lParam) =>
        _accessibility is { IsAvailable: true } session
            ? session.ReturnRoot(hwnd, wParam, lParam)
            : NativeMethods.DefWindowProcW(hwnd, Win32AccessibilityConstants.WmGetObject, wParam, lParam);

    private void QueueAccessibilityRefresh()
    {
        if (_accessibility is not { IsAvailable: true } session || _accessibilityRefreshQueued) return;
        _accessibilityRefreshQueued = true;
        if (!_posts.TryPost(() =>
        {
            _accessibilityRefreshQueued = false;
            if (_accessibility is { IsAvailable: true } current) current.RefreshSnapshot();
        })) _accessibilityRefreshQueued = false;
    }

    internal void NotifyChildGeometryChanged() => ChildGeometryChanged?.Invoke();
    public void NotifyHostedChildGeometryChanged() => NotifyChildGeometryChanged();
    public void ValidateWindowMinimumContentSize(double? minimumWidth, double? minimumHeight)
    {
        if (_hwnd == 0 || minimumWidth is null && minimumHeight is null) return;
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = NativeMethods.GetDpiForSystem();
        if (dpi == 0) dpi = 96;
        NativeMethods.Rect bounds = ClientBounds(minimumWidth ?? 0, minimumHeight ?? 0, dpi,
            UsesDrawnFrame,
            windowStyle: CreationStyle, extendedStyle: CreationExtendedStyle, drawnTitleHeight: FrameTitleHeight);
        try
        {
            if (minimumWidth is not null && checked(bounds.Right - bounds.Left) <= 0)
                throw new ArgumentOutOfRangeException(nameof(minimumWidth), "The window minimum exceeds Win32 width limits at the current DPI.");
            if (minimumHeight is not null && checked(bounds.Bottom - bounds.Top) <= 0)
                throw new ArgumentOutOfRangeException(nameof(minimumHeight), "The window minimum exceeds Win32 height limits at the current DPI.");
        }
        catch (OverflowException)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumWidth), "The window minimum exceeds Win32 extent limits at the current DPI.");
        }
    }
    public void PrepareWindowMinimumContentSizeChange()
    {
        if (_hwnd != 0 && _window.OrdinaryWindow is { } ordinary && !UsesFramelessFrame &&
            !NativeMethods.IsZoomed(_hwnd) && !NativeMethods.IsIconic(_hwnd))
        {
            double? minimumWidth = ordinary.EffectiveMinimumContentWidth;
            double? minimumHeight = ordinary.EffectiveMinimumContentHeight;
            if (minimumWidth is not null || minimumHeight is not null)
            {
                uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
                if (dpi == 0) dpi = NativeMethods.GetDpiForSystem();
                if (dpi == 0) dpi = 96;
                NativeMethods.Rect required = ClientBounds(minimumWidth ?? 0, minimumHeight ?? 0, dpi,
                    UsesDrawnFrame,
                    windowStyle: CreationStyle, extendedStyle: CreationExtendedStyle, drawnTitleHeight: FrameTitleHeight);
                if (!NativeMethods.GetWindowRect(_hwnd, out NativeMethods.Rect current))
                    throw Win32NativeContext.LastError("GetWindowRect failed while enforcing window content minima.");
                int width = Math.Max(current.Right - current.Left,
                    minimumWidth is null ? 0 : required.Right - required.Left);
                int height = Math.Max(current.Bottom - current.Top,
                    minimumHeight is null ? 0 : required.Bottom - required.Top);
                if (width > current.Right - current.Left || height > current.Bottom - current.Top)
                    if (!NativeMethods.SetWindowPos(_hwnd, 0, 0, 0, width, height,
                            0x0002 | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
                        throw Win32NativeContext.LastError("SetWindowPos failed while enforcing window content minima.");
            }
        }
    }
    public UiNativeTarget Target => new(UiNativeTargetKind.Win32, _instance, _hwnd);
    bool IUiNativeWindow.IsTestingSurfaceVisible => _created && IsCanvasDrawable(_hwnd);

    public double ResolveFrameCornerRadius(double radius)
    {
        if (!CanUseDwmFrameCorners || !IsStandardDwmCornerRadius(radius)) return radius;
        return NativeMethods.IsZoomed(_hwnd) || NativeMethods.IsWindowArranged(_hwnd) ? 0 : radius;
    }

    public void ApplyFrameWindowRegion(UiGeometrySnapshot? geometry)
    {
        if (!_created || _hwnd == 0 || geometry is null) return;
        FrameWindowRegion? next = null;
        if (UsesDrawnFrame)
        {
            if (geometry.Frame is not { Kind: UiNativeTargetKind.Win32 } frame ||
                geometry.SurfaceBounds.Width <= 0 || geometry.SurfaceBounds.Height <= 0)
                return;
            if (!NativeMethods.GetClientRect(_hwnd, out NativeMethods.Rect client))
                throw Win32NativeContext.LastError("GetClientRect failed while applying the Gubb-drawn frame corners.");
            int clientWidth = client.Right - client.Left, clientHeight = client.Bottom - client.Top;
            if (clientWidth <= 0 || clientHeight <= 0) return;
            double radius = frame.CornerRadius;
            bool useDwmCorners = CanUseDwmFrameCorners && IsStandardDwmCornerRadius(radius) &&
                TryApplyDwmFrameCornerPreference(DwmCornerPreference(radius));
            if (!useDwmCorners)
            {
                if (!NativeMethods.GetWindowRect(_hwnd, out NativeMethods.Rect bounds))
                    throw Win32NativeContext.LastError("GetWindowRect failed while applying the Gubb-drawn frame corners.");
                var clientOrigin = new Win32AccessibilityNativeMethods.Point();
                if (!Win32AccessibilityNativeMethods.ClientToScreen(_hwnd, ref clientOrigin))
                    throw Win32NativeContext.LastError("ClientToScreen failed while applying the Gubb-drawn frame corners.");
                RoundedBoxContour contour = RoundedBoxContour.FromUniformRadius(geometry.SurfaceBounds, radius)
                    .NormaliseOverlaps();
                int radiusPixels = Math.Clamp(Gubb.Contracts.Hosting.FramePixelEdge.Round(
                    contour.TopLeft.Horizontal, geometry.Public.Scale), 0, Math.Min(clientWidth, clientHeight) / 2);
                int left = clientOrigin.X - bounds.Left, top = clientOrigin.Y - bounds.Top;
                next = new FrameWindowRegion(left, top, checked(left + clientWidth), checked(top + clientHeight), radiusPixels);
            }
        }
        if (_pendingFrameRegion != 0 && RetirePendingFrameRegion() is { } pendingError)
            throw pendingError;

        if (_appliedFrameRegion != next)
        {
            nint region = 0;
            if (next is { } shape)
            {
                int ellipse = checked(shape.RadiusPixels * 2);
                region = shape.RadiusPixels == 0
                    ? NativeMethods.CreateRectRgn(shape.Left, shape.Top, shape.Right, shape.Bottom)
                    // Rounded GDI regions omit the terminal edge pixel; include the far painted row and column.
                    : NativeMethods.CreateRoundRectRgn(shape.Left, shape.Top, checked(shape.Right + 1),
                        checked(shape.Bottom + 1), ellipse, ellipse);
                if (region == 0)
                    throw Win32NativeContext.LastError("Creating the Gubb-drawn window region failed.");
            }

            FrameWindowRegion? previous = _appliedFrameRegion;
            _appliedFrameRegion = next;
            if (NativeMethods.SetWindowRgn(_hwnd, region, true) == 0)
            {
                int errorCode = Marshal.GetLastPInvokeError();
                _appliedFrameRegion = previous;
                Exception failure = new Win32Exception(errorCode, "SetWindowRgn failed while applying the Gubb-drawn frame corners.");
                if (region != 0 && !NativeMethods.DeleteObject(region))
                {
                    int deleteError = Marshal.GetLastPInvokeError();
                    _pendingFrameRegion = region;
                    _context.RegisterFailedWindowCleanup(this);
                    failure = new AggregateException(failure,
                        new Win32Exception(deleteError, "DeleteObject failed while retiring a rejected Gubb-drawn window region."));
                }
                throw failure;
            }
        }

    }

    private bool CanUseDwmFrameCorners => _created && _hwnd != 0 && UsesDrawnFrame &&
        _window.OrdinaryWindow is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private static bool IsStandardDwmCornerRadius(double radius) => radius is 0 or 4 or 8;

    private static int DwmCornerPreference(double radius) => radius switch
    {
        0 => 1, // DWMWCP_DONOTROUND
        4 => 3, // DWMWCP_ROUNDSMALL
        8 => 2, // DWMWCP_ROUND
        _ => throw new ArgumentOutOfRangeException(nameof(radius))
    };

    private bool TryApplyDwmFrameCornerPreference(int preference)
    {
        if (_dwmCornerPreferenceUnsupported) return false;
        if (_appliedDwmCornerPreference == preference) return true;
        int result = NativeMethods.DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference,
            in preference, sizeof(int));
        if (result < 0)
        {
            _dwmCornerPreferenceUnsupported = true;
            _appliedDwmCornerPreference = null;
            Debug.WriteLine($"DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE) failed: HRESULT 0x{result:X8}; using the Win32 frame region.");
            return false;
        }

        int borderColour = DwmColorNone;
        result = NativeMethods.DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, in borderColour, sizeof(int));
        if (result < 0)
        {
            _dwmCornerPreferenceUnsupported = true;
            _appliedDwmCornerPreference = null;
            int reset = 0;
            int resetResult = NativeMethods.DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, in reset, sizeof(int));
            Debug.WriteLine($"DwmSetWindowAttribute(DWMWA_BORDER_COLOR) failed: HRESULT 0x{result:X8}; using the Win32 frame region.");
            if (resetResult < 0)
                Debug.WriteLine($"DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE) reset failed: HRESULT 0x{resetResult:X8}.");
            return false;
        }

        _appliedDwmCornerPreference = preference;
        return true;
    }

    private Exception? RetirePendingFrameRegion()
    {
        if (_pendingFrameRegion == 0) return null;
        if (NativeMethods.DeleteObject(_pendingFrameRegion))
        {
            _pendingFrameRegion = 0;
            return null;
        }
        return Win32NativeContext.LastError("DeleteObject failed while retrying Gubb-drawn window region cleanup.");
    }
    internal bool HasPostedWork => _posts.HasPending;
    private bool UsesDrawnFrame => _window.CreationOptions.Frame == UiFrameMode.GubbDrawn;
    private bool UsesFramelessFrame => _window.CreationOptions.Frame == UiFrameMode.Frameless;
    private double FrameTitleHeight => UiFrameChromeLayout.TitleHeight(_window.CreationOptions);
    private uint CreationExtendedStyle => _window.CreationOptions.ToolWindow ? NativeMethods.WsExToolWindow : 0;
    private bool CloseOnlyCaption => _window.CreationOptions.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
    public string DiagnosticFrameStatus
    {
        get
        {
            if (_hwnd == 0) return "pending";
            return UsesDrawnFrame ? "Gubb-drawn" : UsesFramelessFrame ? "frameless" : "native";
        }
    }
    public string DiagnosticResizeStatus => OutlineResizeEligible ? "outline" : "live";
    private bool OutlineResizeEligible => _window.CreationOptions.UseOutlineResize && _hwnd != 0 &&
        _window.OrdinaryWindow is not null && UsesDrawnFrame && _window is not Win32GameWindowClient &&
        (CreationStyle & 0x00040000u) != 0 && _outlineTrackLimitsObserved &&
        ((_outlineMaximumTrack.X == 0 || _outlineMaximumTrack.X > _outlineMinimumTrack.X) ||
         (_outlineMaximumTrack.Y == 0 || _outlineMaximumTrack.Y > _outlineMinimumTrack.Y));
    private CaptionLayout EffectiveCaptionLayout => _window.OrdinaryWindow?.EffectiveCaptionLayout ?? CaptionLayout.Ordinary;
    private uint CreationStyle
    {
        get
        {
            uint style = UsesFramelessFrame ? FramelessWindowStyle : NativeMethods.WsOverlappedWindow;
            if (CloseOnlyCaption) style &= ~(NativeMethods.WsMinimizeBox | NativeMethods.WsMaximizeBox);
            return style | (_context.ClipChildWindows ? 0x02000000u : 0u);
        }
    }

    internal void Create()
    {
        bool frameless = UsesFramelessFrame;
        string title = _window.CreationOptions.Title;
        uint style = CreationStyle;
        uint extendedStyle = CreationExtendedStyle;
        nint cursor = NativeMethods.LoadCursorW(0, (nint)32512);
        if (cursor == 0) throw Win32NativeContext.LastError("LoadCursorW(IDC_ARROW) failed.");
        var klass = new NativeMethods.WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClassEx>(),
            Style = NativeMethods.CsHRedraw | NativeMethods.CsVRedraw,
            WindowProcedure = _procedure,
            Instance = _instance,
            Cursor = cursor,
            ClassName = _className
        };
        if (NativeMethods.RegisterClassExW(ref klass) == 0) throw Win32NativeContext.LastError("RegisterClassExW failed for a hosted window.");
        _classRegistered = true;
        uint dpi = NativeMethods.GetDpiForSystem(); if (dpi == 0) dpi = 96;
        bool drawnFrame = UsesDrawnFrame;
        bool gameWindow = _window is Win32GameWindowClient;
        NativeMethods.Rect bounds = ClientBounds(_window.CreationOptions.Width, _window.CreationOptions.Height, dpi,
            drawnFrame: drawnFrame,
            windowStyle: style, extendedStyle: extendedStyle, drawnTitleHeight: FrameTitleHeight);
        nint owner = _window.CreationOptions.Owner is { } ownerWindow ? _context.GetOwnerHandle(ownerWindow) : 0;
        // CW_USEDEFAULT does not choose an initial position for pop-up windows; keep it visibly inset from the screen edge.
        int x = frameless ? 100 : unchecked((int)0x80000000);
        int y = frameless ? 100 : unchecked((int)0x80000000);
        _hwnd = NativeMethods.CreateWindowExW(extendedStyle, _className, title, style,
            x, y, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
            owner, 0, _instance, 0);
        if (_hwnd == 0) throw Win32NativeContext.LastError("CreateWindowExW failed for a hosted window.");
        uint actualDpi = NativeMethods.GetDpiForWindow(_hwnd); if (actualDpi == 0) actualDpi = dpi;
        if (actualDpi != dpi)
        {
            bounds = ClientBounds(_window.CreationOptions.Width, _window.CreationOptions.Height, actualDpi,
                drawnFrame: drawnFrame,
                windowStyle: style, extendedStyle: extendedStyle, drawnTitleHeight: FrameTitleHeight);
            if (!NativeMethods.SetWindowPos(_hwnd, 0, 0, 0, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
                    0x0002 | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
                throw Win32NativeContext.LastError("SetWindowPos failed while sizing the initial client area.");
        }
        _created = true;
        WindowFrameTheme.Apply(_hwnd);
        ReadClientSize();
    }

    private static NativeMethods.Rect ClientBounds(double width, double height, uint dpi, bool drawnFrame,
        uint windowStyle, uint extendedStyle, double drawnTitleHeight)
    {
        double scale = dpi / 96d;
        int pixelWidth, pixelHeight;
        if (drawnFrame)
        {
            (pixelWidth, pixelHeight) = DrawnFrameClientPixelSize(width, height, dpi, drawnTitleHeight);
        }
        else
        {
            double surfaceWidth = drawnFrame ? width + UiFrameChromeLayout.DrawnFrameBorder * 2 : width;
            double surfaceHeight = drawnFrame ? height + drawnTitleHeight + UiFrameChromeLayout.DrawnFrameBorder : height;
            double pxW = surfaceWidth * dpi / 96d, pxH = surfaceHeight * dpi / 96d;
            if (!double.IsFinite(pxW) || !double.IsFinite(pxH) || pxW > int.MaxValue || pxH > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(width), "Initial client dimensions exceed Win32 limits.");
            pixelWidth = checked((int)Math.Ceiling(pxW));
            pixelHeight = checked((int)Math.Ceiling(pxH));
        }
        var rect = new NativeMethods.Rect { Right = pixelWidth, Bottom = pixelHeight };
        if (!drawnFrame && windowStyle != FramelessWindowStyle &&
            !NativeMethods.AdjustWindowRectExForDpi(ref rect, windowStyle, false, extendedStyle, dpi))
            throw Win32NativeContext.LastError("AdjustWindowRectExForDpi failed for the initial client size.");
        return rect;
    }

    internal static (int Width, int Height) DrawnFrameClientPixelSize(double width, double height, uint dpi,
        double drawnTitleHeight)
    {
        double scale = dpi / 96d;
        int contentWidth = CeilingPixels(width, scale, nameof(width));
        int contentHeight = CeilingPixels(height, scale, nameof(height));
        FrameChromeMetrics chrome = CalculateFrameChromeMetrics(scale, drawnFrame: true, maximised: false,
            drawnTitleHeight);
        return (checked(contentWidth + chrome.BorderPixels * 2),
            checked(contentHeight + chrome.TitlePixels + chrome.BorderPixels));
    }

    private static int CeilingPixels(double logicalSize, double scale, string parameterName)
    {
        double pixels = logicalSize * scale;
        if (!double.IsFinite(pixels) || pixels > int.MaxValue)
            throw new ArgumentOutOfRangeException(parameterName, "Initial client dimensions exceed Win32 limits.");
        return checked((int)Math.Ceiling(pixels));
    }

    private void ReadClientSize()
    {
        if (_hwnd == 0 || !NativeMethods.GetClientRect(_hwnd, out NativeMethods.Rect rect))
            throw Win32NativeContext.LastError("GetClientRect failed for a hosted window.");
        _pixelWidth = (uint)Math.Max(0, rect.Right - rect.Left); _pixelHeight = (uint)Math.Max(0, rect.Bottom - rect.Top);
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd); _scale = (dpi == 0 ? 96u : dpi) / 96d;
    }

    public UiGeometrySnapshot? ReadGeometry()
    {
        if (_hwnd == 0 || NativeMethods.IsIconic(_hwnd)) { _window.ObserveNativeGeometry(null); return null; }
        ReadClientSize();
        return CalculateGeometry();
    }

    internal UiGeometrySnapshot? ReadGameGeometry()
    {
        if (_hwnd == 0 || NativeMethods.IsIconic(_hwnd)) { _window.ObserveNativeGeometry(null); return null; }
        ReadClientSize();
        if (_pixelWidth == 0 || _pixelHeight == 0) { _window.ObserveNativeGeometry(null); return null; }
        return CalculateGeometry();
    }

    internal bool HasDrawableSurface => IsDrawable(_hwnd);

    private UiGeometrySnapshot CalculateGeometry()
    {
        bool drawnFrame = UsesDrawnFrame;
        bool maximised = drawnFrame && NativeMethods.IsZoomed(_hwnd);
        FrameChromeMetrics chrome = CalculateFrameChromeMetrics(_scale, drawnFrame, maximised,
            FrameTitleHeight);
        int borderPixels = chrome.BorderPixels;
        int titlePixels = chrome.TitlePixels;
        double border = chrome.Border;
        double titleHeight = chrome.TitleHeight;
        uint contentX = Math.Min((uint)Math.Max(0, borderPixels), _pixelWidth);
        uint contentY = Math.Min((uint)Math.Max(0, titlePixels), _pixelHeight);
        uint contentRight = _pixelWidth - Math.Min((uint)Math.Max(0, borderPixels), _pixelWidth);
        uint contentBottom = _pixelHeight - Math.Min((uint)Math.Max(0, borderPixels), _pixelHeight);
        contentRight = Math.Max(contentX, contentRight);
        contentBottom = Math.Max(contentY, contentBottom);
        double offsetX = contentX / _scale;
        double offsetY = contentY / _scale;
        double contentWidth = (contentRight - contentX) / _scale;
        double contentHeight = (contentBottom - contentY) / _scale;
        _contentOffsetX = offsetX; _contentOffsetY = offsetY;
        UiFrameSnapshot? frame = drawnFrame
            ? new UiFrameSnapshot(UiNativeTargetKind.Win32, _window.Title, _frameActive, maximised,
                _hoveredFrameButton,
                _pressedFrameLayoutGeneration == (_window.OrdinaryWindow?.CaptionLayoutGeneration ?? 0) ? _pressedFrameButton : 0, border, titleHeight,
                CaptionPolicy: _window.CreationOptions.CaptionPolicy, CaptionLayout: EffectiveCaptionLayout)
            : null;
        var geometry = new UiGeometrySnapshot(new WindowGeometry(new LogicalBounds(0, 0, contentWidth, contentHeight), _scale),
            _pixelWidth, _pixelHeight, offsetX, offsetY, frame, contentRight - contentX, contentBottom - contentY);
        _window.ObserveNativeGeometry(geometry);
        return geometry;
    }

    public void SetTitle(string title)
    {
        if (_hwnd != 0 && !NativeMethods.SetWindowTextW(_hwnd, title))
            throw Win32NativeContext.LastError("SetWindowTextW failed.");
    }

    internal void RequestMaximised(bool value)
    {
        if (_hwnd == 0) throw new ObjectDisposedException(nameof(Win32NativeWindow));
        NativeMethods.ShowWindow(_hwnd, value ? NativeMethods.SwMaximize : NativeMethods.SwRestore);
    }

    public void Show()
    {
        if (_hwnd == 0) throw new ObjectDisposedException(nameof(Win32NativeWindow));
        _shown = true;
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SwShow);
        NotifyChildGeometryChanged();
        if (_window is not Win32GameWindowClient) _window.OnNativeDrawableChanged(IsCanvasDrawable(_hwnd));
        if (_window is not Win32GameWindowClient) NativeMethods.UpdateWindow(_hwnd);
    }

    public void HideForRetirement()
    {
        if (_hwnd == 0 || !_shown || !UsesDrawnFrame) return;
        _shown = false;
        NotifyChildGeometryChanged();
        _window.OnNativeDrawableChanged(false);
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SwHide);
    }

    public void NotifyAccessibilityChanged() => QueueAccessibilityRefresh();
    public void CaptionLayoutChanged(long generation)
    {
        if (_hwnd == 0 || !UsesDrawnFrame || !_created) return;
        int hovered = 0;
        if (NativeMethods.GetCursorPos(out NativeMethods.Point point) && NativeMethods.ScreenToClient(_hwnd, ref point))
        {
            nint packed = (nint)((((uint)(ushort)point.Y) << 16) | (ushort)point.X);
            hovered = FrameButtonAt(_hwnd, packed);
        }
        SetHoveredFrameButton(hovered);
        Invalidate();
    }

    public void Invalidate()
    {
        if (_window is Win32GameWindowClient) return;
        _paintPending = true;
        if (!_paintActive && IsDrawable(_hwnd) && !NativeMethods.InvalidateRect(_hwnd, 0, false))
            throw Win32NativeContext.LastError("InvalidateRect failed for a hosted window.");
    }

    public void SetContinuousRendering(bool enabled)
    {
        _continuousDemand = enabled;
        UpdateContinuousTimer();
    }

    public UiNativeInputFacts ReadInputFacts() => new(_hwnd != 0, _frameActive,
        _hwnd != 0 && NativeMethods.GetFocus() == _hwnd,
        FrameGestureActive || _nativeFrameGesture,
        FrameGestureActive || _nativeFrameGesture || (_hwnd != 0 && NativeMethods.GetCapture() == _hwnd && !_menuPointerCapture));
    public long? ContentPointerMoveMessageSerial => _contentPointerMoveMessageSerial;

    public void EndMenuNativeOwnership()
    {
        long acquisitionGeneration = _captureAcquisitionGeneration;
        if (_hwnd == 0 || NativeMethods.GetCapture() != _hwnd)
        {
            if (_captureAcquisitionGeneration == acquisitionGeneration) _menuPointerCapture = false;
            return;
        }
        bool wasEndingMenuNativeOwnership = _endingMenuNativeOwnership;
        bool released = false;
        _endingMenuNativeOwnership = true;
        try
        {
            if (!NativeMethods.ReleaseCapture()) throw Win32NativeContext.LastError("ReleaseCapture failed while ending context-menu pointer ownership.");
            released = true;
        }
        finally
        {
            _endingMenuNativeOwnership = wasEndingMenuNativeOwnership;
            if (_captureAcquisitionGeneration == acquisitionGeneration &&
                (released || NativeMethods.GetCapture() != _hwnd)) _menuPointerCapture = false;
        }
    }

    public void SetMenuPointerCapture(bool required)
    {
        if (_hwnd == 0) return;
        if (required)
        {
            SetWindowCapture(_hwnd);
            _menuPointerCapture = NativeMethods.GetCapture() == _hwnd;
            if (!_menuPointerCapture) throw new InvalidOperationException("SetCapture did not leave the Win32 window with context-menu pointer capture.");
        }
        else if (_menuPointerCapture) EndMenuNativeOwnership();
    }

    public void ReleaseContentPointerCapture()
    {
        if (!_contentPointerCapture) return;
        _contentPointerCapture = false;
        if (_hwnd == 0 || NativeMethods.GetCapture() != _hwnd || _menuPointerCapture || FrameGestureActive || _nativeFrameGesture) return;
        _expectedContentReleaseCaptureChange = true;
        try
        {
            if (!NativeMethods.ReleaseCapture()) throw Win32NativeContext.LastError("ReleaseCapture failed while ending ordinary content pointer capture.");
        }
        finally { _expectedContentReleaseCaptureChange = false; }
    }

    private void UpdateContinuousTimer()
    {
        if (_hwnd == 0) return;
        if (_continuousDemand && _shown && !NativeMethods.IsIconic(_hwnd))
        {
            if (NativeMethods.SetTimer(_hwnd, ContinuousTimer, 16, 0) == 0)
                throw Win32NativeContext.LastError("SetTimer failed while scheduling a hosted continuous frame.");
        }
        else NativeMethods.KillTimer(_hwnd, ContinuousTimer);
    }

    public ValueTask<UiFilePickerResult> PickFolderAsync(UiWindow owner, UiFilePickerOptions options,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
        if (cancellationToken.CanBeCanceled)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported,
                "The Win32 folder picker cannot be cancelled with a token while it is open."));

        UiWindow.NativeOwnerModalOperation? operation;
        try { operation = owner.TryBeginNativeOwnerModalOperation(null); }
        catch (Exception error)
        {
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
        }
        if (operation is null)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Busy));

        using (operation)
        {
            try
            {
                string? path = Win32FolderPicker.PickFolder(owner, options.StartingDirectory);
                if (path is null) return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));

                FilePickerCheckResult check = FilePickerSelection.CheckDirectory(path);
                UiFilePickerResult result = check.Status == UiFilePickerStatus.Selected
                    ? UiFilePickerResult.Selected(check.Path!, UiFilePickerMode.OpenFolder)
                    : UiFilePickerResult.Create(check.Status, check.Error);
                return ValueTask.FromResult(result);
            }
            catch (Exception error)
            {
                return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
            }
        }
    }

    public void Destroy()
    {
        if (_context.IsRetained) { _posts.Stop(); return; }
        _posts.Stop(); _destroyPending = true;
        if (_callbackDepth == 0) DestroyCore();
    }

    private void DestroyCore()
    {
        if (_context.IsRetained) return;
        if (_destroyInProgress) return;
        _destroyInProgress = true;
        Exception? failure = null;
        try
        {
            if (_resizeOutline is not null || _outlineResizeGesture is not null)
                ClearOutlineResize(_hwnd, releaseCapture: true);
            if (RetirePendingFrameRegion() is { } regionError)
                failure = regionError;
            if (_hwnd != 0)
            {
                nint hwnd = _hwnd;
                _fileDropCanAccept = null;
                _fileDropHandler = null;
                NativeMethods.DragAcceptFiles(hwnd, false);
                NativeMethods.KillTimer(hwnd, RetryTimer);
                NativeMethods.KillTimer(hwnd, ContinuousTimer);
                Exception? destroyError = Win32NativeContext.DestroyOwnedWindow(ref _hwnd, _context.DestroyWindowOperation,
                    _context.IsWindowOperation, "DestroyWindow failed for a hosted window.");
                if (destroyError is not null)
                    failure = failure is null ? destroyError : new AggregateException(failure, destroyError);
            }
            if (_classRegistered && _hwnd == 0)
            {
                if (Win32NativeContext.UnregisterClassOrConfirmAbsent(_context.UnregisterClassOperation, _className,
                        _instance, "UnregisterClassW failed for a hosted window.", out Exception? unregisterError))
                    _classRegistered = false;
                else failure = failure is null ? unregisterError! : new AggregateException(failure, unregisterError!);
            }
            if (_hwnd == 0 && !_classRegistered && _pendingFrameRegion == 0)
            {
                _context.Remove(this);
                _context.ReleaseFailedWindowCleanup(this);
            }
            else if (failure is not null) _context.RegisterFailedWindowCleanup(this);
        }
        catch
        {
            if (_hwnd != 0 || _classRegistered || _pendingFrameRegion != 0) _context.RegisterFailedWindowCleanup(this);
            throw;
        }
        finally { _destroyInProgress = false; }
        if (failure is not null) throw failure;
    }

    public void CaptureCallbackError(Exception error)
    {
        _continuousDemand = false;
        if (_hwnd != 0) NativeMethods.KillTimer(_hwnd, ContinuousTimer);
        _window.CaptureNativeFailure(error);
        _context.Wake();
    }

    internal void RunPosted() => _posts.AcknowledgeWake(_drainPosted);

    private nint WindowProcedure(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        _context.EnterWindowProcedure();
        try
        {
            try
            {
                if (_resizeOutline is { } outline &&
                    (outline.Handle == hwnd || (hwnd != _hwnd && outline.Handle == 0 && outline.IsCreating)))
                    return outline.HandleMessage(hwnd, message, wParam, lParam);
                if (_context.IsRetained)
                {
                    if (TryFinishRetainedFileDrop(message, wParam, NativeMethods.DragFinish))
                    {
                        return 0;
                    }
                    if (message == NativeMethods.WmPaint) { Paint(hwnd); return 0; }
                    if (message == NativeMethods.WmTimer)
                    {
                        NativeMethods.KillTimer(hwnd, wParam);
                        _paintRetryPending = false;
                    }
                    return 0;
                }
                using var lifetime = new UiNativeClientOperation(_window);
                _callbackDepth++;
                try { return HandleMessage(hwnd, message, wParam, lParam); }
                catch (Exception error)
                {
                    CaptureCallbackError(new InvalidOperationException($"Hosted window callback failed (message 0x{message:X}).", error));
                    return 0;
                }
                finally
                {
                    _callbackDepth--;
                    if (_callbackDepth == 0 && _destroyPending && !_destroyInProgress)
                    {
                        try { DestroyCore(); } catch (Exception error) { CaptureCallbackError(error); }
                    }
                }
            }
            catch (Exception error)
            {
                try { CaptureCallbackError(new InvalidOperationException($"Hosted window lifetime callback failed (message 0x{message:X}).", error)); }
                catch { }
                return 0;
            }
        }
        finally { _context.LeaveWindowProcedure(); }
    }

    private nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (_created && message is NativeMethods.WmNcLeftButtonDown or NativeMethods.WmNcLeftButtonDoubleClick or NativeMethods.WmNcLeftButtonUp)
            _window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
        if (_outlineResizeAdmissionPending && (message is NativeMethods.WmCancelMode or NativeMethods.WmKillFocus or
            NativeMethods.WmCaptureChanged or NativeMethods.WmClose or NativeMethods.WmDestroy or
            NativeMethods.WmDpiChanged or NativeMethods.WmSize or 0x0047 ||
            (message == NativeMethods.WmActivate && (wParam & 0xFFFF) == 0)))
            _outlineResizeAdmissionCancelled = true;
        if (_outlineExpectedCaptureChange && message == NativeMethods.WmCaptureChanged)
        {
            _outlineExpectedCaptureChange = false;
            return 0;
        }
        if (_outlineResizeGesture is not null)
        {
            if (message is NativeMethods.WmMouseMove or NativeMethods.WmNcMouseMove)
            {
                UpdateOutlineResize(hwnd);
                return 0;
            }
            if (message is NativeMethods.WmLeftButtonUp or NativeMethods.WmNcLeftButtonUp)
            {
                CompleteOutlineResize(hwnd);
                return 0;
            }
            if (message is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown && wParam == NativeMethods.VkEscape &&
                !Win32NativeContext.IsNativeOutlineSystemShortcut(message, wParam))
            {
                CancelOutlineResize(hwnd, releaseCapture: true);
                return 0;
            }
            if (message == NativeMethods.WmCaptureChanged)
                CancelOutlineResize(hwnd, releaseCapture: false);
            else if (message is NativeMethods.WmCancelMode or NativeMethods.WmKillFocus or NativeMethods.WmClose or NativeMethods.WmDestroy or
                NativeMethods.WmDpiChanged or NativeMethods.WmSize or 0x0047 ||
                (message == NativeMethods.WmActivate && (wParam & 0xFFFF) == 0))
                CancelOutlineResize(hwnd, releaseCapture: true);
        }
        if (IsOutlineResizeInputMessage(message) && OwnsOutlineResizeInput &&
            !Win32NativeContext.IsNativeOutlineSystemShortcut(message, wParam))
            return 0;
        bool ownerModalInputBlocked = _created && _window.OrdinaryWindow?.IsOwnerModalInputBlocked == true;
        bool completingFrameButton = UsesDrawnFrame && _pressedFrameButton != 0 &&
            (message is NativeMethods.WmMouseMove or NativeMethods.WmLeftButtonUp);
        bool nativeCloseShortcut = Win32NativeContext.IsNativeCloseShortcut(message, wParam);
        if (ownerModalInputBlocked && IsOwnerModalInputMessage(message) && !completingFrameButton && !nativeCloseShortcut)
        {
            DiscardPendingTextSurrogate();
            return 0;
        }
        if (_created && CloseOnlyCaption && message == NativeMethods.WmSysCommand && IsBlockedCaptionStateCommand(wParam))
            return 0;
        if (_created && message is NativeMethods.WmMouseActivate or NativeMethods.WmNcLeftButtonDown or NativeMethods.WmNcLeftButtonDoubleClick)
            _window.OrdinaryWindow?.NoteUserInput();
        if (_created && IsToolTipRetiringMessage(message)) _window.OrdinaryWindow?.RetireToolTipForInput();
        if (_created && !ownerModalInputBlocked &&
            message is NativeMethods.WmMouseLeave or NativeMethods.WmNcMouseMove)
            _window.OrdinaryWindow?.ObserveToolTipPointerLeave();
        if (message == NativeMethods.WmActivate && _created)
        {
            bool active = (wParam & 0xFFFF) != 0;
            if (!active)
            {
                _window.OrdinaryWindow?.CancelMiddleClickGesture();
                _window.OrdinaryWindow?.ClearMiddleClickAutoScrollEscapeKeyState();
            }
            if (!active) _window.OrdinaryWindow?.RetireToolTipForInput();
            if (_frameActive != active) _window.DirectFrameInput?.ActivationChanged(active);
            if (!active) _window.DirectFrameInput?.CancelInput();
            if (!UsesDrawnFrame)
            {
                _frameActive = active;
            }
        }
        if (UsesDrawnFrame && message == NativeMethods.WmNcLeftButtonDown &&
            TryStartOutlineResize(hwnd, unchecked((int)wParam)))
            return 0;
        if (_outlineResizeAdmissionPending && message == NativeMethods.WmNcLeftButtonDown && IsResizeHit(unchecked((int)wParam)))
            return 0;
        if (UsesDrawnFrame && HandleDrawnFrameMessage(hwnd, message, wParam, lParam, out nint frameResult))
            return frameResult;

        switch (message)
        {
            case NativeMethods.WmDropFiles:
                HandleFileDrop(hwnd, unchecked((nint)wParam));
                return 0;
            case NativeMethods.WmGetMinMaxInfo when _window.OrdinaryWindow is not null:
                nint minMaxResult = NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                SetMinimumTrackSize(hwnd, lParam);
                return minMaxResult;
            case Win32AccessibilityConstants.WmGetObject:
                if (unchecked((int)lParam) == Win32AccessibilityConstants.UiaRootObjectId)
                    return ReturnAccessibilityRoot(hwnd, wParam, lParam);
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmPaint:
                Paint(hwnd); return 0;
            case NativeMethods.WmEraseBkgnd:
                return 1;
            case NativeMethods.WmSettingChange:
                if (_created)
                {
                    WindowFrameTheme.Apply(hwnd);
                    _context.NotifySystemAppearanceChanged();
                    _context.NotifySystemTextSettingsChanged();
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmThemeChanged:
            case NativeMethods.WmSysColorChange:
                if (_created)
                {
                    WindowFrameTheme.Apply(hwnd);
                    _context.NotifySystemAppearanceChanged();
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmContextMenu:
                if (_created && lParam == -1)
                {
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;
                    if (!control && !alt && !super) _window.OrdinaryWindow?.TryOpenContextMenu(keyboard: true, 0, 0);
                    return 0;
                }
                if (_created && _window.OrdinaryWindow?.IsMenuInputBlocked == true) return 0;
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmTimer when wParam == RetryTimer:
                NativeMethods.KillTimer(hwnd, RetryTimer);
                _paintRetryPending = false;
                Invalidate(); return 0;
            case NativeMethods.WmTimer when wParam == ContinuousTimer:
                if (!_continuousDemand || !_shown || NativeMethods.IsIconic(hwnd))
                { NativeMethods.KillTimer(hwnd, ContinuousTimer); return 0; }
                Invalidate(); return 0;
            case NativeMethods.WmSize:
                if (_created) { _window.OnNativeDrawableChanged(IsCanvasDrawable(hwnd)); _window.OnGeometryChanged(); NotifyChildGeometryChanged(); Invalidate(); }
                return 0;
            case 0x0047: // WM_WINDOWPOSCHANGED runs after show/hide and size changes.
            {
                nint result = NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                if (_created) { _window.OnNativeDrawableChanged(IsCanvasDrawable(hwnd)); NotifyChildGeometryChanged(); NotifyAccessibilityChanged(); }
                return result;
            }
            case NativeMethods.WmEnterSizeMove:
                if (UsesDrawnFrame) { _nativeFrameGesture = true; CancelWindowInput(hwnd); }
                else if (_created) _window.DirectFrameInput?.CancelInput();
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmExitSizeMove:
                if (UsesDrawnFrame) { _nativeFrameGesture = false; CancelWindowInput(hwnd); }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmDpiChanged:
                if (lParam != 0)
                {
                    NativeMethods.Rect suggested = Marshal.PtrToStructure<NativeMethods.Rect>(lParam);
                    if (!NativeMethods.SetWindowPos(hwnd, 0, suggested.Left, suggested.Top,
                            suggested.Right - suggested.Left, suggested.Bottom - suggested.Top,
                            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
                        throw Win32NativeContext.LastError("SetWindowPos failed while applying WM_DPICHANGED bounds.");
                }
                if (_created) { _window.OnGeometryChanged(); NotifyChildGeometryChanged(); Invalidate(); }
                return 0;
            case NativeMethods.WmClose:
                if (_created) _window.OnCloseRequest();
                return 0;
            case NativeMethods.WmSetFocus:
                if (_created && _window.OrdinaryWindow?.IsOwnerModalInputBlocked != true)
                    _window.OrdinaryWindow?.HandleInput(c => c.SetKeyboardFocus(true));
                if (_created) _window.OrdinaryWindow?.RestoreOwnerModalFocusIfEligible();
                Invalidate(); return 0;
            case NativeMethods.WmKillFocus:
                _pickerAltDReleasePending = false;
                _pickerAltDKeyIdentity = 0;
                _menuBarF10KeyIdentity = null;
                if (_created) _window.OrdinaryWindow?.CancelMiddleClickGesture();
                if (_created) _window.OrdinaryWindow?.ClearMiddleClickAutoScrollEscapeKeyState();
                DiscardPendingTextSurrogate();
                if (_created) _window.OrdinaryWindow?.ClearPromptKeyReleaseDebtOnKeyboardFocusLoss();
                if (_created) _window.OrdinaryWindow?.ClearFormActionKeyDebts();
                if (_created) _window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
                if (_created) _window.DirectFrameInput?.CancelInput();
                if (_created) _window.OrdinaryWindow?.HandleInput(c => c.SetKeyboardFocus(false));
                return 0;
            case NativeMethods.WmLeftButtonDown:
            {
                if (_created) _window.OrdinaryWindow?.NoteUserInput();
                var p = _created ? Point(lParam) : default;
                bool shift = _created && NativeMethods.GetKeyState(NativeMethods.VkShift) < 0;
                bool control = _created && NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                bool alt = _created && NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                bool super = _created && (NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0);
                PointerClickInfo? clickInfo = null;
                if (_created)
                {
                    uint dpi = NativeMethods.GetDpiForWindow(hwnd);
                    if (dpi == 0) dpi = 96;
                    clickInfo = new PointerClickInfo(unchecked((uint)NativeMethods.GetMessageTime()),
                        NativeMethods.GetDoubleClickTime(),
                        Math.Max(0, NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCxDoubleClick, dpi)) / (2d * _scale),
                        Math.Max(0, NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCyDoubleClick, dpi)) / (2d * _scale));
                    if (_window.OrdinaryWindow is { } footerWindow && footerWindow.IsDiagnosticsFooterPoint(p.X, p.Y))
                    {
                        footerWindow.Coordinator?.InvalidateTextWordClickCandidate();
                        if (footerWindow.RouteMenuPointer(UiMenuPointerEvent.Press,
                            new MenuPointerButton(MenuPointerButtonKind.Left), p.X, p.Y)) return 0;
                        if (footerWindow.RoutePopupPointer(PopupPointerEvent.Press,
                            new MenuPointerButton(MenuPointerButtonKind.Left), p.X, p.Y,
                            shift: shift, control: control, alt: alt, super: super, clickInfo: clickInfo)) return 0;
                        return 0;
                    }
                    if (_window.OrdinaryWindow is { } bandWindow && bandWindow.IsStatusBarBandPoint(p.X, p.Y))
                    {
                        bandWindow.Coordinator?.InvalidateTextWordClickCandidate();
                        if (bandWindow.RouteMenuPointer(UiMenuPointerEvent.Press,
                            new MenuPointerButton(MenuPointerButtonKind.Left), p.X, p.Y)) return 0;
                        if (bandWindow.RoutePopupPointer(PopupPointerEvent.Press,
                            new MenuPointerButton(MenuPointerButtonKind.Left), p.X, p.Y,
                            shift: shift, control: control, alt: alt, super: super, clickInfo: clickInfo)) return 0;
                        return 0;
                    }
                }
                NativeMethods.SetFocus(hwnd);
                if (_created)
                {
                    if (_window.OrdinaryWindow is { } ordinary && ordinary.RouteOrdinaryPointerDown(p.X, p.Y,
                        new MenuPointerButton(MenuPointerButtonKind.Left), shift, control, alt, super, clickInfo)) return 0;
                    if (_window.DirectFrameInput is { } direct)
                    { direct.PointerPressed(p.X, p.Y); return 0; }
                    bool capture = false;
                    _window.HandleInput(c => capture = c.PointerPressed(p.X, p.Y, shift, control, alt, super, clickInfo));
                    if (capture && (_window.OrdinaryWindow is not { } ordinaryCaptureWindow ||
                        ordinaryCaptureWindow.Coordinator?.HasMouseInteraction == true))
                    {
                        SetWindowCapture(hwnd);
                        if (NativeMethods.GetCapture() != hwnd)
                            _window.HandleInput(c => c.CancelInput());
                        else _contentPointerCapture = true;
                    }
                }
                return 0;
            }
            case NativeMethods.WmMouseMove:
            {
                bool tracePointer = _testingPointerRouteTraceArmed;
                TestingWin32HeaderPointerRouteTraceState traceBefore = default!;
                long traceSequence = 0, traceMoveSerial = 0;
                int traceCallbackDepth = 0;
                int rawX = unchecked((short)(long)lParam), rawY = unchecked((short)((long)lParam >> 16));
                double? contentX = null, contentY = null;
                string conversion = "not-converted", route = "no-content-route";
                string? routeError = null;
                try
                {
                    if (_created && !FrameGestureActive)
                        unchecked { _contentPointerMoveMessageSerial++; }
                    if (tracePointer)
                    {
                        traceSequence = ++_testingPointerRouteSequence;
                        traceMoveSerial = _contentPointerMoveMessageSerial;
                        traceCallbackDepth = _callbackDepth;
                        traceBefore = CaptureTestingPointerRouteState();
                    }
                    if (!_trackingMouse)
                    {
                        var tracking = new NativeMethods.TrackMouseEventData
                        {
                            Size = (uint)Marshal.SizeOf<NativeMethods.TrackMouseEventData>(),
                            Flags = NativeMethods.TmeLeave,
                            Window = hwnd
                        };
                        if (!NativeMethods.TrackMouseEvent(ref tracking)) throw Win32NativeContext.LastError("TrackMouseEvent failed for a hosted window.");
                        _trackingMouse = true;
                    }
                    if (_created && !FrameGestureActive)
                    {
                        var p = Point(lParam, HasContentPointerCapture(hwnd));
                        contentX = double.IsFinite(p.X) ? p.X : null;
                        contentY = double.IsFinite(p.Y) ? p.Y : null;
                        conversion = double.IsFinite(p.X) && double.IsFinite(p.Y) ? "content" : "outside-drawn-content";
                        UiWindow? ordinary = _window.OrdinaryWindow;
                        if (ordinary?.IsStatusBarBandPoint(p.X, p.Y) == true && !HasContentPointerCapture(hwnd))
                        {
                            bool bandHandled = ordinary.RouteOrdinaryPointerMove(p.X, p.Y,
                                out bool bandPromptHandled, out bool bandMenuHandled);
                            if (bandPromptHandled) { route = "status-band-prompt-move"; return 0; }
                            ordinary.ObserveToolTipPointerLeave();
                            if (!bandHandled)
                            {
                                route = "status-band-coordinator-pointer-left";
                                _window.HandleInput(c => c.PointerLeft());
                            }
                            else route = bandMenuHandled ? "status-band-menu-move" : "status-band-dropdown-move";
                            return 0;
                        }
                        ordinary?.MiddleClickPointerMoved(p.X, p.Y);
                        bool promptHandled = false, menuHandled = false;
                        bool overlayHandled = ordinary is not null && ordinary.RouteOrdinaryPointerMove(p.X, p.Y,
                            out promptHandled, out menuHandled);
                        if (promptHandled) { route = "prompt-move"; return 0; }
                        if (!overlayHandled)
                        {
                            route = "coordinator-pointer-moved";
                            _window.HandleInput(c => c.PointerMoved(p.X, p.Y));
                            ordinary?.ObserveToolTipPointerMove(p.X, p.Y);
                        }
                        else
                        {
                            route = menuHandled ? "menu-move" : "dropdown-move";
                            ordinary?.RetireToolTipForInput();
                        }
                    }
                    else if (_created) { route = "frame-gesture-suppressed"; _window.OrdinaryWindow?.CancelMiddleClickGesture(); }
                    return 0;
                }
                catch (Exception error)
                {
                    routeError = error.GetType().Name;
                    route = $"error:{route}";
                    throw;
                }
                finally
                {
                    if (tracePointer) RecordTestingPointerRouteEvent(traceSequence, traceMoveSerial, traceCallbackDepth,
                        "WM_MOUSEMOVE", route, rawX, rawY, contentX, contentY, conversion, routeError, traceBefore);
                }
            }
            case NativeMethods.WmMouseLeave:
            {
                bool tracePointer = _testingPointerRouteTraceArmed;
                TestingWin32HeaderPointerRouteTraceState traceBefore = tracePointer ? CaptureTestingPointerRouteState() : default!;
                long traceSequence = tracePointer ? ++_testingPointerRouteSequence : 0;
                long traceMoveSerial = _contentPointerMoveMessageSerial;
                int traceCallbackDepth = _callbackDepth;
                string route = "client-leave-no-content-route";
                string? routeError = null;
                try
                {
                    _trackingMouse = false;
                    if (_created) _window.OrdinaryWindow?.CancelMiddleClickGesture();
                    if (_created && !ownerModalInputBlocked && !FrameGestureActive)
                    {
                        if (_window.OrdinaryWindow?.RoutePromptPointerLeave() == true) route = "prompt-leave";
                        else if (_window.OrdinaryWindow?.RouteMenuPointer(UiMenuPointerEvent.Leave, default, 0, 0) == true) route = "menu-leave";
                        else if (_window.OrdinaryWindow?.RoutePopupPointer(PopupPointerEvent.Leave, default, 0, 0) == true) route = "dropdown-leave";
                        else
                        {
                            route = "coordinator-pointer-left";
                            _window.HandleInput(c => c.PointerLeft());
                        }
                    }
                    return 0;
                }
                catch (Exception error)
                {
                    routeError = error.GetType().Name;
                    route = $"error:{route}";
                    throw;
                }
                finally
                {
                    if (tracePointer) RecordTestingPointerRouteEvent(traceSequence, traceMoveSerial, traceCallbackDepth,
                        "WM_MOUSELEAVE", route, null, null, null, null, "no-client-coordinates", routeError, traceBefore);
                }
            }
            case NativeMethods.WmLeftButtonUp:
            {
                // PointerReleased can synchronously re-enter the host and install a new
                // capture on this same HWND. Keep this completion tied to the ownership
                // epoch that existed before dispatch.
                nint captureHwndAtStart = _hwnd;
                nint nativeCaptureAtStart = NativeMethods.GetCapture();
                long captureGenerationAtStart = _captureGeneration;
                long captureAcquisitionAtStart = _captureAcquisitionGeneration;
                bool contentCaptureAtStart = _contentPointerCapture;
                bool releasedOrdinaryContent = false;
                bool releasedHostedPointer = false;
                if (_created && !FrameGestureActive)
                {
                    var p = Point(lParam, HasContentPointerCapture(hwnd));
                    UiWindow? ordinary = _window.OrdinaryWindow;
                    bool inStatusBand = ordinary?.IsStatusBarBandPoint(p.X, p.Y) == true;
                    bool shift = NativeMethods.GetKeyState(NativeMethods.VkShift) < 0;
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;
                    var leftButton = new MenuPointerButton(MenuPointerButtonKind.Left);
                    if (inStatusBand && ordinary is not null && captureHwndAtStart == hwnd &&
                        _captureGeneration == captureGenerationAtStart &&
                        _captureAcquisitionGeneration == captureAcquisitionAtStart &&
                        nativeCaptureAtStart == hwnd && NativeMethods.GetCapture() == hwnd && _menuPointerCapture)
                    {
                        ordinary.RouteCapturedPointerRelease(leftButton, p.X, p.Y, shift, control, alt, super);
                    }
                    else if (!inStatusBand || HasContentPointerCapture(hwnd))
                    {
                        bool overlayReleaseHandled = ordinary?.RouteOrdinaryPointerUp(p.X, p.Y, leftButton,
                            shift, control, alt, super) == true;
                        if (!overlayReleaseHandled)
                        {
                            ControlCoordinator? coordinator = ordinary?.Coordinator;
                            bool releasedPromptCapture = false;
                            ControlCoordinator.MenuInputState promptPressState = default;
                            if (contentCaptureAtStart && _contentPointerCapture && _created && captureHwndAtStart == hwnd &&
                                _hwnd == hwnd && ordinary is not null && coordinator is not null &&
                                ReferenceEquals(_window.OrdinaryWindow, ordinary) &&
                                ReferenceEquals(ordinary.Coordinator, coordinator) &&
                                nativeCaptureAtStart == hwnd && NativeMethods.GetCapture() == hwnd &&
                                _captureGeneration == captureGenerationAtStart &&
                                _captureAcquisitionGeneration == captureAcquisitionAtStart && !_menuPointerCapture &&
                                !FrameGestureActive && !_nativeFrameGesture && !coordinator.HasHostedPointerGesture)
                            {
                                promptPressState = coordinator.CaptureMenuInputState();
                                if (ordinary.IsCurrentPromptMousePress(coordinator, promptPressState))
                                {
                                    ReleaseContentPointerCapture();
                                    releasedPromptCapture = true;
                                }
                            }
                            bool currentPromptRelease = !releasedPromptCapture ||
                                _created && _hwnd == hwnd && ordinary is not null && coordinator is not null &&
                                ReferenceEquals(_window.OrdinaryWindow, ordinary) &&
                                ReferenceEquals(ordinary.Coordinator, coordinator) &&
                                _captureAcquisitionGeneration == captureAcquisitionAtStart &&
                                coordinator.IsMenuInputStateCurrent(promptPressState) &&
                                ordinary.IsCurrentPromptMousePress(coordinator, promptPressState) &&
                                !coordinator.HasHostedPointerGesture;
                            if (currentPromptRelease)
                            {
                                _window.HandleInput(c =>
                                {
                                    releasedHostedPointer = c.HasHostedPointerGesture;
                                    c.PointerReleased(p.X, p.Y, shift, control, alt, super);
                                });
                                releasedOrdinaryContent = _window.OrdinaryWindow is not null;
                            }
                        }
                    }
                }
                bool sameCaptureEpoch = _hwnd == captureHwndAtStart && captureHwndAtStart == hwnd &&
                    _captureGeneration == captureGenerationAtStart &&
                    _captureAcquisitionGeneration == captureAcquisitionAtStart;
                if (!releasedHostedPointer && sameCaptureEpoch && contentCaptureAtStart)
                    _contentPointerCapture = false;
                if (!releasedHostedPointer && sameCaptureEpoch && nativeCaptureAtStart == captureHwndAtStart &&
                    NativeMethods.GetCapture() == captureHwndAtStart &&
                    !_menuPointerCapture)
                {
                    _expectedContentReleaseCaptureChange = releasedOrdinaryContent;
                    try { NativeMethods.ReleaseCapture(); }
                    finally { _expectedContentReleaseCaptureChange = false; }
                }
                if (releasedOrdinaryContent) _window.OrdinaryWindow?.CompletePopupActivation(pointerReleaseCompleted: true);
                if (releasedOrdinaryContent) _window.OrdinaryWindow?.CompleteMenuBarInput();
                return 0;
            }
            case NativeMethods.WmRightButtonDown:
                if (_created) _window.OrdinaryWindow?.NoteUserInput();
                _window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
                if (_created && !FrameGestureActive)
                {
                    var p = Point(lParam);
                    UiWindow? ordinary = _window.OrdinaryWindow;
                    ordinary?.InvalidatePendingInputActivations();
                    if (ordinary?.RoutePromptPointerDown(p.X, p.Y, primary: false, button: MenuPointerButtonKind.Right) == true) return 0;
                    bool wasModal = ordinary?.IsMenuInputBlocked == true;
                    if (ordinary?.RouteMenuPointer(UiMenuPointerEvent.Press, new MenuPointerButton(MenuPointerButtonKind.Right), p.X, p.Y) == true) return 0;
                    if (ordinary?.RoutePopupPointer(PopupPointerEvent.Press, new MenuPointerButton(MenuPointerButtonKind.Right), p.X, p.Y) == true) return 0;
                    if (ordinary?.IsStatusBarBandPoint(p.X, p.Y) == true) return 0;
                    if (wasModal) return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmRightButtonUp:
                if (_created)
                {
                    var p = Point(lParam);
                    UiWindow? ordinary = _window.OrdinaryWindow;
                    if (ordinary?.RoutePromptPointerUp(p.X, p.Y, MenuPointerButtonKind.Right) == true) return 0;
                    bool wasModal = ordinary?.IsMenuInputBlocked == true;
                    if (ordinary?.RouteMenuPointer(UiMenuPointerEvent.Release, new MenuPointerButton(MenuPointerButtonKind.Right), p.X, p.Y) == true) return 0;
                    if (ordinary?.RoutePopupPointer(PopupPointerEvent.Release, new MenuPointerButton(MenuPointerButtonKind.Right), p.X, p.Y) == true) return 0;
                    if (!wasModal && !FrameGestureActive && ordinary?.TryOpenContextMenu(keyboard: false, p.X, p.Y) == true)
                    {
                        ordinary.RouteMenuPointer(UiMenuPointerEvent.Release, new MenuPointerButton(MenuPointerButtonKind.Right), p.X, p.Y);
                        return 0;
                    }
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmMiddleButtonDown:
            case NativeMethods.WmMiddleButtonDoubleClick:
                if (_created) _window.OrdinaryWindow?.NoteUserInput(preserveMiddleClick: true);
                _window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
                if (_created && _window.OrdinaryWindow is { } middleDown)
                {
                    var p = Point(lParam);
                    middleDown.InvalidatePendingInputActivations();
                    if (FrameGestureActive)
                    {
                        middleDown.CancelMiddleClickGesture();
                        return 0;
                    }
                    if (middleDown.RoutePromptPointerDown(p.X, p.Y, primary: false, button: MenuPointerButtonKind.Other))
                    {
                        middleDown.CancelMiddleClickGesture();
                        return 0;
                    }
                    if (middleDown.IsStatusBarBandPoint(p.X, p.Y)) return 0;
                    middleDown.MiddleClickPointerPressed(p.X, p.Y);
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmMiddleButtonUp:
                if (_created && _window.OrdinaryWindow is { } middleUp)
                {
                    if (middleUp.ConsumePromptPointerRelease(MenuPointerButtonKind.Other))
                    {
                        middleUp.CancelMiddleClickGesture();
                        return 0;
                    }
                    var p = Point(lParam);
                    if (FrameGestureActive) middleUp.CancelMiddleClickGesture();
                    else middleUp.MiddleClickPointerReleased(p.X, p.Y);
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmMouseWheel:
            case NativeMethods.WmMouseHWheel:
                _window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
                if (_created) _window.OrdinaryWindow?.NoteUserInput();
                if (_created)
                {
                    UiWindow? ordinary = _window.OrdinaryWindow;
                    NativeMethods.Point screen = new() { X = unchecked((short)(long)lParam), Y = unchecked((short)((long)lParam >> 16)) };
                    if (!NativeMethods.ScreenToClient(hwnd, ref screen)) throw Win32NativeContext.LastError("ScreenToClient failed for hosted mouse-wheel routing.");
                    var p = Point((nint)((screen.Y << 16) | (screen.X & 0xFFFF)));
                    double distance = unchecked((short)((long)wParam >> 16)) / 120d;
                    bool shift = NativeMethods.GetKeyState(NativeMethods.VkShift) < 0;
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;
                    if (ordinary?.RoutePromptWheel(p.X, p.Y, message == NativeMethods.WmMouseHWheel ? -distance : 0,
                        message == NativeMethods.WmMouseWheel ? distance : 0,
                        shift) == true) return 0;
                    double pixelDistance = distance * ScrollBar.WheelStep;
                    double horizontalPixels = message == NativeMethods.WmMouseHWheel ? pixelDistance : 0;
                    double verticalPixels = message == NativeMethods.WmMouseWheel ? -pixelDistance : 0;
                    double horizontalDelta = message == NativeMethods.WmMouseHWheel ? -distance : 0;
                    double verticalDelta = message == NativeMethods.WmMouseWheel ? distance : 0;
                    if (ordinary?.RouteMenuWheel(p.X, p.Y, horizontalPixels, verticalPixels,
                        shift) == true)
                        return 0;
                    if (ordinary?.RoutePopupWheel(p.X, p.Y, horizontalPixels, verticalPixels,
                        shift, control, alt, super,
                        new PopupWheelDelta(horizontalDelta, verticalDelta, PointerWheelDeltaUnit.Detents)) == true)
                        return 0;
                    if (ordinary?.IsStatusBarBandPoint(p.X, p.Y) == true) return 0;
                    if (ordinary?.IsMenuInputBlocked == true) return 0;
                    _window.HandleInput(c => c.PointerWheel(p.X, p.Y, message == NativeMethods.WmMouseHWheel ? -distance : 0,
                        message == NativeMethods.WmMouseWheel ? distance : 0, shift, control, alt, super,
                        nativeEligibility: () => ordinary!.IsPointerWheelInputCurrent(c)));
                    return 0;
                }
                return 0;
            case NativeMethods.WmCaptureChanged:
            {
                bool tracePointer = _testingPointerRouteTraceArmed;
                TestingWin32HeaderPointerRouteTraceState traceBefore = tracePointer ? CaptureTestingPointerRouteState() : default!;
                long traceSequence = tracePointer ? ++_testingPointerRouteSequence : 0;
                long traceMoveSerial = _contentPointerMoveMessageSerial;
                int traceCallbackDepth = _callbackDepth;
                string route = "capture-changed";
                try
                {
                if (_outlineResizeGesture is not null) CancelOutlineResize(hwnd, releaseCapture: false);
                if (_expectedCancelReleaseCaptureChange)
                {
                    route = "expected-cancel-release-capture-change";
                    _expectedCancelReleaseCaptureChange = false;
                    if (_captureGeneration == _expectedCancelReleaseCaptureGeneration)
                    {
                        _captureGeneration++;
                        _contentPointerCapture = false;
                        ResetFrameButtons();
                    }
                    return 0;
                }
                _captureGeneration++;
                if (_expectedContentReleaseCaptureChange)
                {
                    route = "expected-content-release-capture-change";
                    _expectedContentReleaseCaptureChange = false;
                    return 0;
                }
                _contentPointerCapture = false;
                DiscardPendingTextSurrogate();
                ResetFrameButtons();
                _window.DirectFrameInput?.CancelInput();
                if (_created && !_endingMenuNativeOwnership) _window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
                route = "cancel-input-after-capture-change";
                if (_created && !_endingMenuNativeOwnership) _window.HandleInput(c => c.CancelInput());
                return 0;
                }
                finally
                {
                    if (tracePointer) RecordTestingPointerRouteEvent(traceSequence, traceMoveSerial, traceCallbackDepth,
                        "WM_CAPTURECHANGED", route, null, null, null, null, "no-pointer-coordinates", null, traceBefore);
                }
            }
            case NativeMethods.WmSysKeyDown when _created && !FrameGestureActive &&
                _window.OrdinaryWindow is not null &&
                wParam == NativeMethods.VkF10:
                goto case NativeMethods.WmKeyDown;
            case NativeMethods.WmSysKeyDown:
                _window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
                if (_created) _window.OrdinaryWindow?.NoteUserInput();
                if (_created && _window.OrdinaryWindow?.IsPromptInputBlocked == true) return 0;
                if (_created && !FrameGestureActive && wParam == NativeMethods.VkDown &&
                    NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0 &&
                    NativeMethods.GetKeyState(NativeMethods.VkShift) >= 0 &&
                    NativeMethods.GetKeyState(NativeMethods.VkControl) >= 0 &&
                    NativeMethods.GetKeyState(NativeMethods.VkLWin) >= 0 &&
                    NativeMethods.GetKeyState(NativeMethods.VkRWin) >= 0 &&
                    _window.OrdinaryWindow is { IsModalInputBlocked: false } systemKeyWindow &&
                    systemKeyWindow.RoutePopupKey(PopupKey.Down,
                        (unchecked((long)lParam) & (1L << 30)) != 0, UiKeyModifiers.Alt,
                        offerFocusedNavigation: true)) return 0;
                if (_created && !FrameGestureActive && wParam is NativeMethods.VkLeft or NativeMethods.VkRight)
                {
                    bool repeat = (unchecked((long)lParam) & (1L << 30)) != 0;
                    bool shift = NativeMethods.GetKeyState(NativeMethods.VkShift) < 0;
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;
                    UiKeyModifiers modifiers = (shift ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
                        (control ? UiKeyModifiers.Control : UiKeyModifiers.None) |
                        (alt ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
                        (super ? UiKeyModifiers.Super : UiKeyModifiers.None);
                    if (_window.OrdinaryWindow?.PickerHistoryKeyPressed(repeat, modifiers, backward: wParam == NativeMethods.VkLeft) == true)
                        return 0;
                }
                if (_created && wParam == (nuint)'D')
                {
                    UiKeyModifiers modifiers = (NativeMethods.GetKeyState(NativeMethods.VkShift) < 0 ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
                        (NativeMethods.GetKeyState(NativeMethods.VkControl) < 0 ? UiKeyModifiers.Control : UiKeyModifiers.None) |
                        (NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0 ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
                        ((NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0) ? UiKeyModifiers.Super : UiKeyModifiers.None);
                    bool repeat = (unchecked((long)lParam) & (1L << 30)) != 0;
                    if (_window.OrdinaryWindow?.PickerEditShortcutPressed('D', modifiers, repeat) == true)
                    {
                        _pickerAltDReleasePending = true;
                        _pickerAltDKeyIdentity = KeyMessageIdentity(lParam);
                        return 0;
                    }
                }
                if (_created && !FrameGestureActive && _window is Win32GameWindowClient systemKeyClient &&
                    (unchecked((long)lParam) & (1L << 30)) == 0)
                {
                    systemKeyClient.QueueKeyPress(new Win32KeyPress((uint)wParam,
                        NativeMethods.GetKeyState(NativeMethods.VkShift) < 0,
                        NativeMethods.GetKeyState(NativeMethods.VkControl) < 0,
                        NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0));
                }
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmSysKeyUp when _created && wParam == NativeMethods.VkF10 &&
                _menuBarF10KeyIdentity is { } keyIdentity && KeyMessageIdentity(lParam) == keyIdentity:
                _menuBarF10KeyIdentity = null;
                return 0;
            case NativeMethods.WmSysKeyUp when _created && wParam == (nuint)'D' && _pickerAltDReleasePending &&
                KeyMessageIdentity(lParam) == _pickerAltDKeyIdentity:
                _pickerAltDReleasePending = false;
                _pickerAltDKeyIdentity = 0;
                return 0;
            case NativeMethods.WmSysKeyUp when _created && _window.OrdinaryWindow?.IsPromptInputBlocked == true:
                return 0;
            case NativeMethods.WmSysChar when _pickerAltDReleasePending && KeyMessageIdentity(lParam) == _pickerAltDKeyIdentity:
                return 0;
            case NativeMethods.WmKeyDown:
            {
                _window.OrdinaryWindow?.Coordinator?.InvalidateTextWordClickCandidate();
                bool repeat = (unchecked((long)lParam) & (1L << 30)) != 0;
                bool systemF10 = message == NativeMethods.WmSysKeyDown && wParam == NativeMethods.VkF10;
                UiWindow? keyWindow = _created ? _window.OrdinaryWindow : null;
                bool autoScrollEscape = wParam == NativeMethods.VkEscape &&
                    keyWindow?.TryConsumeMiddleClickAutoScrollEscapeKeyDown() == true;
                if (_created) keyWindow?.NoteUserInput();
                if (autoScrollEscape) return 0;
                if (_created && !FrameGestureActive)
                {
                    UiWindow? ordinary = _window.OrdinaryWindow;
                    bool shift = NativeMethods.GetKeyState(NativeMethods.VkShift) < 0;
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;

                    if (systemF10)
                    {
                        if (ordinary?.IsPromptInputBlocked == true) return 0;
                        if (repeat && _menuBarF10KeyIdentity == KeyMessageIdentity(lParam)) return 0;
                        if (!repeat) _menuBarF10KeyIdentity = null;
                        if (control || alt || super)
                            return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                    }

                    if (_window is Win32GameWindowClient gameClient && !repeat)
                        gameClient.QueueKeyPress(new Win32KeyPress((uint)wParam, shift, control, alt));
                    MenuKeyInput menuKey = wParam == NativeMethods.VkEscape ? MenuKeyInput.Escape :
                        wParam == NativeMethods.VkUp ? MenuKeyInput.Up : wParam == NativeMethods.VkDown ? MenuKeyInput.Down :
                        wParam == NativeMethods.VkLeft ? MenuKeyInput.Left : wParam == NativeMethods.VkRight ? MenuKeyInput.Right :
                        wParam == NativeMethods.VkReturn ? MenuKeyInput.Enter : wParam == NativeMethods.VkTab ? MenuKeyInput.Tab :
                        wParam == NativeMethods.VkSpace ? MenuKeyInput.Space : MenuKeyInput.Other;
                    PopupKey dropDownKey = wParam == NativeMethods.VkSpace ? PopupKey.Space :
                        wParam == NativeMethods.VkReturn ? PopupKey.Enter : wParam == NativeMethods.VkEscape ? PopupKey.Escape :
                        wParam == NativeMethods.VkUp ? PopupKey.Up : wParam == NativeMethods.VkDown ? PopupKey.Down :
                        wParam == NativeMethods.VkLeft ? PopupKey.Left : wParam == NativeMethods.VkRight ? PopupKey.Right :
                        wParam == NativeMethods.VkHome ? PopupKey.Home : wParam == NativeMethods.VkEnd ? PopupKey.End :
                        wParam == NativeMethods.VkBack ? PopupKey.Backspace : wParam == NativeMethods.VkDelete ? PopupKey.Delete :
                        wParam == NativeMethods.VkPrior ? PopupKey.PageUp : wParam == NativeMethods.VkNext ? PopupKey.PageDown :
                        wParam == NativeMethods.VkTab ? PopupKey.Tab : PopupKey.Other;
                    UiKeyModifiers dropDownModifiers = (shift ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
                        (control ? UiKeyModifiers.Control : UiKeyModifiers.None) | (alt ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
                        (super ? UiKeyModifiers.Super : UiKeyModifiers.None);
                    if (ordinary?.RoutePromptKey(menuKey, repeat, dropDownModifiers, characterFollows: true) == true) return 0;

                    if (wParam == NativeMethods.VkF10 && dropDownModifiers == UiKeyModifiers.None)
                    {
                        // A menu callback can move focus and clear the pending release.
                        if (systemF10) _menuBarF10KeyIdentity = KeyMessageIdentity(lParam);
                        if (ordinary?.HandleMenuBarAccess(repeat) == true) return 0;
                        if (systemF10) _menuBarF10KeyIdentity = null;
                    }

                    if (ordinary?.RouteMenuKey(menuKey, repeat, dropDownModifiers) == true) return 0;
                    if (ordinary?.HandleMenuBarModeKey(menuKey, repeat, dropDownModifiers) == true) return 0;
                    if (ordinary?.IsModalInputBlocked == true)
                    {
                        if (ordinary.RoutePopupKey(dropDownKey, repeat, dropDownModifiers,
                            ordinaryRoute: (coordinator, _, routeRepeat, routeShift, routeControl, routeAlt, routeSuper, stillCurrent) =>
                                RoutePopupCoordinatorKey(coordinator, wParam, routeRepeat, routeShift, routeControl,
                                    routeAlt, routeSuper, stillCurrent))) return 0;
                    }
                    if (ordinary is { CanRouteOrdinaryKeyInput: false }) return 0;
                    if (wParam == NativeMethods.VkReturn && ordinary?.HasEnterShortcutReleaseDebt == true) return 0;
                    EditorKey? focusedKey = wParam == NativeMethods.VkTab ? EditorKey.Tab :
                        wParam == NativeMethods.VkLeft ? EditorKey.Left : wParam == NativeMethods.VkRight ? EditorKey.Right :
                        wParam == NativeMethods.VkUp ? EditorKey.Up : wParam == NativeMethods.VkDown ? EditorKey.Down :
                        wParam == NativeMethods.VkHome ? EditorKey.Home : wParam == NativeMethods.VkEnd ? EditorKey.End :
                        wParam == NativeMethods.VkReturn ? EditorKey.Enter : wParam == NativeMethods.VkEscape ? EditorKey.Escape :
                        wParam == 0x71 ? EditorKey.F2 : null;
                    bool focusedKeyHandled = false;
                    bool priorityCommandHandled = false;
                    (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? focusedKeyOffer = null;
                    bool DeclinedFocusOfferIsCurrent()
                    {
                        if (focusedKeyOffer is not { } offer || ordinary?.Coordinator is not { } current ||
                            current.KeyboardFocusRevisionForOwner != offer.FocusRevision ||
                            !ReferenceEquals(current.FocusedControlForOwner, offer.Focus)) return false;
                        return offer.Focus is null || current.IsFocusedKeyOfferCurrent(offer.Focus, offer.Attachment, offer.FocusRevision);
                    }
                    if (ordinary is not null && focusedKey is EditorKey ownerKey)
                    {
                        _window.HandleInput(c =>
                        {
                            Control? focused = c.FocusedControlForOwner;
                            focusedKeyOffer = (ownerKey, focused, focused?.AttachmentVersion ?? 0,
                                c.KeyboardFocusRevisionForOwner);
                            focusedKeyHandled = c.HandleFocusedKey(ownerKey, repeat, shift, control, alt, super,
                                control || super, ownerOnly: true);
                            bool originalFocusCurrent = focused is null
                                ? c.FocusedControlForOwner is null && c.KeyboardFocusRevisionForOwner == focusedKeyOffer.Value.FocusRevision
                                : c.IsFocusedKeyOfferCurrent(focused, focusedKeyOffer.Value.Attachment, focusedKeyOffer.Value.FocusRevision);
                            if (!focusedKeyHandled && originalFocusCurrent && ownerKey is (EditorKey.Enter or EditorKey.Escape))
                                priorityCommandHandled = c.PriorityCommandKeyPressed(ownerKey, repeat, shift, control, alt, super);
                        });
                    }
                    if (focusedKeyHandled || priorityCommandHandled) return 0;
                    if (focusedKeyOffer is not null && !DeclinedFocusOfferIsCurrent()) return 0;
                    if (wParam == NativeMethods.VkF10 && dropDownModifiers == UiKeyModifiers.Shift)
                    {
                        if (systemF10) _menuBarF10KeyIdentity = KeyMessageIdentity(lParam);
                        if (!repeat) ordinary?.TryOpenContextMenu(keyboard: true, 0, 0);
                        return 0;
                    }
                    if (wParam == 0x5D && !control && !alt && !super)
                    { if (!repeat) ordinary?.TryOpenContextMenu(keyboard: true, 0, 0); return 0; }
                    if (wParam is >= 0x70 and <= 0x7B && ordinary is not null)
                    {
                        if (ordinary.DispatchFunctionKey((int)wParam - 0x6F, dropDownModifiers, repeat)) return 0;
                    }
                    if (wParam == NativeMethods.VkReturn && ordinary?.HasEnterShortcutReleaseDebt == true) return 0;
                    if (ordinary is not null && wParam is NativeMethods.VkReturn or NativeMethods.VkEscape or NativeMethods.VkBack)
                    {
                        int namedKey = wParam == NativeMethods.VkReturn ? 13 : wParam == NativeMethods.VkEscape ? 14 : 15;
                        if (ordinary.DispatchFunctionKey(namedKey, dropDownModifiers, repeat)) return 0;
                    }
                    if (ordinary is { IsModalInputBlocked: false } &&
                        ordinary.RoutePopupKey(dropDownKey, repeat, dropDownModifiers)) return 0;
                    if (ordinary is not null && wParam == (nuint)'L' &&
                        ordinary.PickerEditShortcutPressed('L', dropDownModifiers, repeat)) return 0;
                    if (ordinary is not null && control && !alt && !super &&
                        TryGetControlShortcutSymbol(wParam, lParam, out char controlSymbol) &&
                        ordinary.DispatchControlShortcut(controlSymbol,
                            UiKeyModifiers.Control | (shift ? UiKeyModifiers.Shift : UiKeyModifiers.None), repeat)) return 0;
                    if (ordinary is not null && wParam is >= 'A' and <= 'Z' &&
                        ordinary.DispatchControlShortcut((char)wParam, dropDownModifiers, repeat)) return 0;
                    if (wParam == NativeMethods.VkReturn && !shift && !control && !alt && !super &&
                        ordinary?.TryHandleDefaultButtonEnter(repeat, characterFollows: true) == true)
                        return 0;
                    if (wParam == NativeMethods.VkEscape && !shift && !control && !alt && !super)
                    {
                        if (!repeat)
                        {
                            bool handled = false;
                            _window.HandleInput(c => handled = c.OwnedPointerOperationEscapePressed());
                            if (handled) return 0;
                        }
                        if (ordinary?.TryHandleCancelButtonEscape(repeat) == true) return 0;
                        if (ordinary is { IsOwnerModalChild: true } && ordinary.CloseOwnerModalChildOnEscape(repeat, dropDownModifiers)) return 0;
                    }
                    HandleKey(wParam, focusedKeyOffer, repeat, shift, control, alt, super);
                }
                return systemF10 ? NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam) : 0;
            }
            case NativeMethods.WmCancelMode:
            {
                bool tracePointer = _testingPointerRouteTraceArmed;
                TestingWin32HeaderPointerRouteTraceState traceBefore = tracePointer ? CaptureTestingPointerRouteState() : default!;
                long traceSequence = tracePointer ? ++_testingPointerRouteSequence : 0;
                long traceMoveSerial = _contentPointerMoveMessageSerial;
                int traceCallbackDepth = _callbackDepth;
                _pickerAltDReleasePending = false;
                _pickerAltDKeyIdentity = 0;
                _menuBarF10KeyIdentity = null;
                ResetFrameButtons();
                try { CancelWindowInput(hwnd); }
                finally
                {
                    if (tracePointer) RecordTestingPointerRouteEvent(traceSequence, traceMoveSerial, traceCallbackDepth,
                        "WM_CANCELMODE", "cancel-window-input", null, null, null, null,
                        "no-pointer-coordinates", null, traceBefore);
                }
                return 0;
            }
            case NativeMethods.WmKeyUp when _created && wParam == (nuint)'D' && _pickerAltDReleasePending &&
                KeyMessageIdentity(lParam) == _pickerAltDKeyIdentity:
                _pickerAltDReleasePending = false;
                _pickerAltDKeyIdentity = 0;
                return 0;
            case NativeMethods.WmKeyUp when _created && wParam == NativeMethods.VkEscape &&
                _window.OrdinaryWindow?.ConsumeMiddleClickAutoScrollEscapeKeyUp() == true:
                return 0;
            case NativeMethods.WmKeyUp when _created && _window.OrdinaryWindow?.IsPromptInputBlocked == true:
                _window.OrdinaryWindow.ConsumePromptKeyRelease(wParam == NativeMethods.VkReturn ? MenuKeyInput.Enter :
                    wParam == NativeMethods.VkEscape ? MenuKeyInput.Escape : wParam == NativeMethods.VkSpace ? MenuKeyInput.Space : MenuKeyInput.Other);
                return 0;
            case NativeMethods.WmKeyUp when wParam == NativeMethods.VkSpace:
                if (_created && _window.OrdinaryWindow?.ConsumePromptKeyRelease(MenuKeyInput.Space) == true) return 0;
                if (_created && !FrameGestureActive)
                {
                    if (_window.OrdinaryWindow?.ConsumePopupKeyRelease(PopupKey.Space) == true) return 0;
                    if (_window.DirectFrameInput is { } direct) direct.SpaceReleased();
                    else
                    {
                        _window.HandleInput(c => c.SpaceReleased());
                        _window.OrdinaryWindow?.CompleteMenuBarInput();
                    }
                }
                return 0;
            case NativeMethods.WmKeyUp when wParam == NativeMethods.VkReturn:
                if (_created && _window.OrdinaryWindow?.ConsumePromptKeyRelease(MenuKeyInput.Enter) == true) return 0;
                if (_created && _window.OrdinaryWindow?.ConsumeMenuBarEnterRelease(characterFollows: true) == true)
                {
                    _window.OrdinaryWindow.CompleteMenuBarInput();
                    return 0;
                }
                if (_created && _window.OrdinaryWindow?.ConsumePopupKeyRelease(PopupKey.Enter) == true) return 0;
                if (_created && _window.OrdinaryWindow?.ConsumeFormActionKeyRelease(MenuKeyInput.Enter) == true) return 0;
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
            case NativeMethods.WmKeyUp when _created && wParam == NativeMethods.VkEscape &&
                _window.OrdinaryWindow?.ConsumePromptKeyRelease(MenuKeyInput.Escape) == true:
                return 0;
            case NativeMethods.WmKeyUp when _created && wParam == NativeMethods.VkEscape &&
                _window.OrdinaryWindow?.ConsumeFormActionKeyRelease(MenuKeyInput.Escape) == true:
                return 0;
            case NativeMethods.WmChar:
                if (_created && wParam <= 0xFFFF && _window.OrdinaryWindow?.ConsumeMiddleClickAutoScrollEscapeCharacter(unchecked((char)wParam)) == true) { DiscardPendingTextSurrogate(); return 0; }
                if (_created && wParam <= 0xFFFF && _window.OrdinaryWindow?.ConsumePromptCharacter(unchecked((char)wParam)) == true) { DiscardPendingTextSurrogate(); return 0; }
                if (_created && wParam <= 0xFFFF && _window.OrdinaryWindow?.ConsumeFormActionCharacter(unchecked((char)wParam)) == true) { DiscardPendingTextSurrogate(); return 0; }
                if (_created && wParam <= 0xFFFF && _window.OrdinaryWindow?.ShouldSuppressMenuBarCharacter(unchecked((char)wParam)) == true) { DiscardPendingTextSurrogate(); return 0; }
                if (_created && wParam <= 0xFFFF && _window.OrdinaryWindow?.ShouldSuppressPopupCharacter(unchecked((char)wParam)) == true) { DiscardPendingTextSurrogate(); return 0; }
                if (_created && !FrameGestureActive && wParam <= 0xFFFF &&
                    _window.OrdinaryWindow is { IsModalInputBlocked: true } popupWindow)
                {
                    char popupCharacter = unchecked((char)wParam);
                    bool repeat = (unchecked((long)lParam) & (1L << 30)) != 0;
                    bool shift = NativeMethods.GetKeyState(NativeMethods.VkShift) < 0;
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;
                    UiKeyModifiers modifiers = (shift ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
                        (control ? UiKeyModifiers.Control : UiKeyModifiers.None) |
                        (alt ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
                        (super ? UiKeyModifiers.Super : UiKeyModifiers.None);
                    bool popupConsumed = popupWindow.RoutePopupText(popupCharacter.ToString(), repeat, modifiers,
                        (coordinator, text, textRepeat, textControl, textAlt, textSuper, stillCurrent) =>
                        {
                            if (text.Length == 1)
                                HandleNativeTextCharacter(coordinator, text[0], textRepeat,
                                    textControl, textAlt, textSuper, stillCurrent);
                        });
                    if (popupConsumed || !popupWindow.CanContinueSuggestionsEditorInput) return 0;
                }
                if (_created && _window.OrdinaryWindow is { CanRouteOrdinaryKeyInput: false })
                { DiscardPendingTextSurrogate(); return 0; }
                if (_created && !FrameGestureActive && wParam <= 0xFFFF)
                {
                    char typed = unchecked((char)wParam);
                    bool repeat = (unchecked((long)lParam) & (1L << 30)) != 0;
                    bool control = NativeMethods.GetKeyState(NativeMethods.VkControl) < 0;
                    bool alt = NativeMethods.GetKeyState(NativeMethods.VkMenu) < 0;
                    bool super = NativeMethods.GetKeyState(NativeMethods.VkLWin) < 0 || NativeMethods.GetKeyState(NativeMethods.VkRWin) < 0;
                    UiWindow? shortcutWindow = _window.OrdinaryWindow;
                    if (typed is >= '!' and <= '~')
                    {
                        DiscardPendingTextSurrogate();
                        if (shortcutWindow?.DispatchCharacterShortcut(typed,
                            (NativeMethods.GetKeyState(NativeMethods.VkShift) < 0 ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
                            (control ? UiKeyModifiers.Control : UiKeyModifiers.None) | (alt ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
                            (super ? UiKeyModifiers.Super : UiKeyModifiers.None), repeat) == true) return 0;
                    }
                    _window.HandleInput(c => HandleNativeTextCharacter(c, typed, repeat, control, alt, super));
                }
                else DiscardPendingTextSurrogate();
                return 0;
            case NativeMethods.WmDestroy:
                _accessibility?.OnWindowDestroyed(hwnd);
                _hwnd = 0; return 0;
            default:
                return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
        }
    }

    private static bool IsToolTipRetiringMessage(uint message) => message is
        NativeMethods.WmLeftButtonDown or NativeMethods.WmLeftButtonUp or NativeMethods.WmRightButtonDown or
        NativeMethods.WmRightButtonUp or NativeMethods.WmMiddleButtonDown or NativeMethods.WmMiddleButtonUp or
        NativeMethods.WmMouseWheel or NativeMethods.WmMouseHWheel or
        NativeMethods.WmKeyDown or NativeMethods.WmKeyUp or NativeMethods.WmSysKeyDown or NativeMethods.WmSysKeyUp or
        NativeMethods.WmKillFocus or NativeMethods.WmCaptureChanged or NativeMethods.WmCancelMode or NativeMethods.WmEnterSizeMove or
        NativeMethods.WmNcLeftButtonDown or NativeMethods.WmNcLeftButtonUp or NativeMethods.WmNcLeftButtonDoubleClick or
        NativeMethods.WmNcRightButtonDown or NativeMethods.WmNcRightButtonUp or
        0x00A6 or 0x00A7 or 0x00A8 or 0x00A9 or 0x00AB or 0x00AC or 0x00AD or
        0x0203 or 0x0206 or NativeMethods.WmMiddleButtonDoubleClick or 0x020B or 0x020C or 0x020D;

    private static bool IsOwnerModalInputMessage(uint message) => message is
        NativeMethods.WmContextMenu or NativeMethods.WmLeftButtonDown or NativeMethods.WmMouseMove or
        NativeMethods.WmLeftButtonUp or NativeMethods.WmRightButtonDown or NativeMethods.WmRightButtonUp or
        NativeMethods.WmMiddleButtonDown or NativeMethods.WmMiddleButtonUp or NativeMethods.WmMiddleButtonDoubleClick or NativeMethods.WmMouseWheel or
        NativeMethods.WmMouseHWheel or NativeMethods.WmSysKeyDown or NativeMethods.WmSysKeyUp or
        NativeMethods.WmKeyDown or NativeMethods.WmKeyUp or NativeMethods.WmChar;

    private void DiscardPendingTextSurrogate()
    {
        _pendingTextHighSurrogate = null; _pendingTextControl = null;
        _pendingTextAttachment = _pendingTextFocusRevision = _pendingTextInputRevision = _pendingTextTargetRevision = 0;
        _pendingTextDisableStamp = null;
    }

    private static uint KeyMessageIdentity(nint lParam) => unchecked((uint)((long)lParam >> 16)) & 0x1FFu;

    private bool FrameGestureActive => UsesDrawnFrame && (_pressedFrameButton != 0 || _nativeFrameGesture);

    private bool HasContentPointerCapture(nint hwnd) => NativeMethods.GetCapture() == hwnd && !_menuPointerCapture &&
        !FrameGestureActive && _window.OrdinaryWindow is { State: UiWindowState.Open } ordinary &&
        ordinary.Coordinator?.HasMouseInteraction == true;

    private bool HandleDrawnFrameMessage(nint hwnd, uint message, nuint wParam, nint lParam, out nint result)
    {
        if (message == NativeMethods.WmNcLeftButtonDoubleClick && CloseOnlyCaption &&
            unchecked((int)wParam) == NativeMethods.HtCaption)
        {
            CancelWindowInput(hwnd);
            result = 0;
            return true;
        }
        switch (message)
        {
            case NativeMethods.WmNcCalcSize:
                if (lParam != 0) AdjustMaximizedClientArea(hwnd, lParam);
                result = 0;
                return true;
            case NativeMethods.WmNcPaint:
                result = 0;
                return true;
            case NativeMethods.WmNcActivate when !NativeMethods.IsIconic(hwnd):
                // Windows can still paint its caption during activation even when DefWindowProc receives -1.
                result = 1;
                return true;
            case NativeMethods.WmGetMinMaxInfo:
                SetMaximumBounds(hwnd, lParam);
                SetMinimumTrackSize(hwnd, lParam);
                if (lParam != 0)
                {
                    NativeMethods.MinMaxInfo limits = Marshal.PtrToStructure<NativeMethods.MinMaxInfo>(lParam);
                    _outlineMinimumTrack = limits.MinTrackSize;
                    _outlineMaximumTrack = limits.MaxTrackSize;
                    _outlineTrackLimitsObserved = true;
                }
                result = 0;
                return true;
            case NativeMethods.WmNcHitTest:
                result = DrawnFrameHitTest(hwnd, lParam);
                return true;
            case NativeMethods.WmNcMouseMove:
            {
                bool tracePointer = _testingPointerRouteTraceArmed;
                TestingWin32HeaderPointerRouteTraceState traceBefore = tracePointer ? CaptureTestingPointerRouteState() : default!;
                long traceSequence = tracePointer ? ++_testingPointerRouteSequence : 0;
                long traceMoveSerial = _contentPointerMoveMessageSerial;
                int traceCallbackDepth = _callbackDepth;
                int rawX = unchecked((short)(long)lParam), rawY = unchecked((short)((long)lParam >> 16));
                string route = "non-client-move";
                string? routeError = null;
                try
                {
                    bool mayRouteLeave = _created && _window.OrdinaryWindow?.IsOwnerModalInputBlocked != true;
                    if (mayRouteLeave && _window.OrdinaryWindow?.RoutePromptPointerLeave() == true)
                    {
                        route = "non-client-move-prompt-leave";
                    }
                    else if (mayRouteLeave)
                    {
                        route = "non-client-move-coordinator-pointer-left";
                        _window.HandleInput(controls => controls.PointerLeft());
                    }
                    else
                    {
                        route = "non-client-move-no-coordinator-route";
                    }
                    if (!_trackingNonClient)
                    {
                        var tracking = new NativeMethods.TrackMouseEventData
                        {
                            Size = (uint)Marshal.SizeOf<NativeMethods.TrackMouseEventData>(),
                            Flags = NativeMethods.TmeNonClient | NativeMethods.TmeLeave,
                            Window = hwnd
                        };
                        if (!NativeMethods.TrackMouseEvent(ref tracking))
                            throw Win32NativeContext.LastError("TrackMouseEvent failed for the Gubb-drawn frame.");
                        _trackingNonClient = true;
                    }
                    SetHoveredFrameButton(FrameButtonFromHit(unchecked((int)wParam)));
                    result = NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                    return true;
                }
                catch (Exception error)
                {
                    routeError = error.GetType().Name;
                    route = $"error:{route}";
                    throw;
                }
                finally
                {
                    if (tracePointer) RecordTestingPointerRouteEvent(traceSequence, traceMoveSerial, traceCallbackDepth,
                        "WM_NCMOUSEMOVE", route, rawX, rawY, null, null, "non-client-screen-coordinates", routeError, traceBefore);
                }
            }
            case NativeMethods.WmNcMouseLeave:
            {
                bool tracePointer = _testingPointerRouteTraceArmed;
                TestingWin32HeaderPointerRouteTraceState traceBefore = tracePointer ? CaptureTestingPointerRouteState() : default!;
                long traceSequence = tracePointer ? ++_testingPointerRouteSequence : 0;
                long traceMoveSerial = _contentPointerMoveMessageSerial;
                int traceCallbackDepth = _callbackDepth;
                string route = "non-client-leave-frame-hover";
                string? routeError = null;
                try
                {
                    _trackingNonClient = false;
                    SetHoveredFrameButton(0);
                    result = 0;
                    return true;
                }
                catch (Exception error)
                {
                    routeError = error.GetType().Name;
                    route = $"error:{route}";
                    throw;
                }
                finally
                {
                    if (tracePointer) RecordTestingPointerRouteEvent(traceSequence, traceMoveSerial, traceCallbackDepth,
                        "WM_NCMOUSELEAVE", route, null, null, null, null, "no-pointer-coordinates", routeError, traceBefore);
                }
            }
            case NativeMethods.WmNcLeftButtonDown:
            case NativeMethods.WmNcLeftButtonDoubleClick:
                CancelWindowInput(hwnd);
                int pressedButton = FrameButtonFromHit(unchecked((int)wParam));
                if (pressedButton != 0 && !UiFrameChromeLayout.IsButtonPresent(pressedButton, _window.CreationOptions.CaptionPolicy))
                {
                    result = 0;
                    return true;
                }
                if (pressedButton == 0)
                {
                    result = NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                    return true;
                }
                _pressedFrameButton = pressedButton;
                _hoveredFrameButton = pressedButton;
                _pressedFrameLayoutGeneration = _window.OrdinaryWindow?.CaptionLayoutGeneration ?? 0;
                SetWindowCapture(hwnd);
                if (NativeMethods.GetCapture() != hwnd)
                {
                    ResetFrameButtons();
                    throw new InvalidOperationException("SetCapture did not leave the Win32 window with mouse capture for its caption button.");
                }
                Invalidate();
                if (pressedButton == 2 && _frameActive && NativeMethods.GetForegroundWindow() == hwnd &&
                    _window.OrdinaryWindow is { } ordinary && ordinary.CaptionLayoutGeneration == _pressedFrameLayoutGeneration &&
                    NativeMethods.GetCapture() == hwnd)
                    ordinary.NotifyTestingCaptionButtonPressed(pressedButton, _pressedFrameLayoutGeneration);
                result = 0;
                return true;
            case NativeMethods.WmNcLeftButtonUp:
                ResetPressedFrameButton();
                result = NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                return true;
            case NativeMethods.WmMouseMove when _pressedFrameButton != 0:
                if (_created && _window.OrdinaryWindow?.IsOwnerModalInputBlocked != true &&
                    _window.OrdinaryWindow?.RoutePromptPointerLeave() != true)
                    _window.HandleInput(controls => controls.PointerLeft());
                SetHoveredFrameButton(FrameButtonAt(hwnd, lParam));
                result = 0;
                return true;
            case NativeMethods.WmLeftButtonUp when _pressedFrameButton != 0:
                CompleteFrameButton(hwnd, lParam);
                result = 0;
                return true;
            case NativeMethods.WmActivate:
                bool active = (wParam & 0xFFFF) != 0;
                if (_frameActive != active)
                {
                    _frameActive = active;
                    if (!active)
                    {
                        _pressedFrameButton = 0;
                        _hoveredFrameButton = 0;
                        CancelWindowInput(hwnd, cancelDirect: false);
                    }
                    Invalidate();
                }
                result = NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static int FrameButtonFromHit(int hit) => hit switch
    {
        NativeMethods.HtMinButton => 1,
        NativeMethods.HtMaxButton => 2,
        NativeMethods.HtClose => 3,
        _ => 0
    };

    private static bool IsBlockedCaptionStateCommand(nuint command)
    {
        nuint id = command & 0xFFF0u;
        return id is NativeMethods.ScMinimize or NativeMethods.ScMaximize or NativeMethods.ScRestore;
    }

    private void SetHoveredFrameButton(int button)
    {
        if (_hoveredFrameButton == button) return;
        _hoveredFrameButton = button;
        Invalidate();
    }

    private void ResetPressedFrameButton()
    {
        if (_pressedFrameButton == 0) return;
        _pressedFrameButton = 0;
        Invalidate();
    }

    private void ResetFrameButtons()
    {
        if (_pressedFrameButton == 0 && _hoveredFrameButton == 0) return;
        _pressedFrameButton = 0;
        _hoveredFrameButton = 0;
        Invalidate();
    }

    private void CancelWindowInput(nint hwnd, bool cancelDirect = true)
    {
        if (_created) _window.OrdinaryWindow?.CancelMiddleClickGesture();
        bool ownedCaptureAtStart = NativeMethods.GetCapture() == hwnd;
        long captureGenerationAtStart = _captureGeneration;
        long captureAcquisitionAtStart = _captureAcquisitionGeneration;
        DiscardPendingTextSurrogate();
        if (_created) _window.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
        if (_created && cancelDirect) _window.DirectFrameInput?.CancelInput();
        bool hostedPointerCancelled = false;
        bool successorOwnsCapture = _hwnd == hwnd &&
            _captureAcquisitionGeneration != captureAcquisitionAtStart && NativeMethods.GetCapture() == hwnd;
        if (_created && !successorOwnsCapture) _window.HandleInput(controls =>
        {
            hostedPointerCancelled = controls.HasHostedPointerGesture;
            controls.CancelInput();
        });
        if (!hostedPointerCancelled && _hwnd == hwnd && ownedCaptureAtStart && _captureGeneration == captureGenerationAtStart &&
            NativeMethods.GetCapture() == hwnd)
        {
            _contentPointerCapture = false;
            _expectedCancelReleaseCaptureGeneration = captureGenerationAtStart;
            _expectedCancelReleaseCaptureChange = true;
            try
            {
                if (!NativeMethods.ReleaseCapture())
                {
                    Exception failure = Win32NativeContext.LastError("ReleaseCapture failed while cancelling hosted Win32 input.");
                    if (_hwnd == hwnd && _captureGeneration == captureGenerationAtStart && NativeMethods.GetCapture() == hwnd)
                        throw failure;
                }
            }
            finally { _expectedCancelReleaseCaptureChange = false; }
        }
    }

    private void SetWindowCapture(nint hwnd)
    {
        _captureAcquisitionGeneration = ++_captureGeneration;
        if (NativeMethods.GetCapture() != hwnd) NativeMethods.SetCapture(hwnd);
    }

    private void CompleteFrameButton(nint hwnd, nint packed)
    {
        int pressed = _pressedFrameButton;
        int releasedOver = FrameButtonAt(hwnd, packed);
        _pressedFrameButton = 0;
        _hoveredFrameButton = 0;
        if (NativeMethods.GetCapture() == hwnd && !NativeMethods.ReleaseCapture())
            throw Win32NativeContext.LastError("ReleaseCapture failed after a Gubb-drawn caption button click.");
        _hoveredFrameButton = releasedOver;
        Invalidate();
        bool sameLayout = _pressedFrameLayoutGeneration == (_window.OrdinaryWindow?.CaptionLayoutGeneration ?? 0);
        if (pressed == 0 || pressed != releasedOver || !sameLayout ||
            !UiFrameChromeLayout.IsButtonPresent(pressed, _window.CreationOptions.CaptionPolicy)) return;

        nuint command = pressed switch
        {
            1 => NativeMethods.ScMinimize,
            2 => NativeMethods.IsZoomed(hwnd) ? NativeMethods.ScRestore : NativeMethods.ScMaximize,
            3 => NativeMethods.ScClose,
            _ => 0
        };
        if (command != 0) NativeMethods.DefWindowProcW(hwnd, NativeMethods.WmSysCommand, command, 0);
    }

    private int FrameButtonAt(nint hwnd, nint packed)
    {
        int x = unchecked((short)(long)packed), y = unchecked((short)((long)packed >> 16));
        FrameHitTestGeometry geometry = ReadFrameHitTestGeometry(hwnd);
        if (x < 0 || x >= geometry.PixelWidth || y < 0 || y >= geometry.PixelHeight) return 0;
        return UiFrameChromeLayout.HitButtonPixels(x, y, geometry.Scale,
            geometry.PixelWidth / geometry.Scale, geometry.Border, geometry.TitleHeight, EffectiveCaptionLayout,
            _window.CreationOptions.CaptionPolicy);
    }

    private nint DrawnFrameHitTest(nint hwnd, nint packed)
    {
        NativeMethods.Point point = new()
        {
            X = unchecked((short)(long)packed),
            Y = unchecked((short)((long)packed >> 16))
        };
        if (!NativeMethods.ScreenToClient(hwnd, ref point))
            throw Win32NativeContext.LastError("ScreenToClient failed during Gubb-drawn frame hit testing.");
        FrameHitTestGeometry geometry = ReadFrameHitTestGeometry(hwnd);
        double x = point.X / geometry.Scale, y = point.Y / geometry.Scale;
        double width = geometry.PixelWidth / geometry.Scale, height = geometry.PixelHeight / geometry.Scale;
        double logicalBorder = geometry.Border;
        if (!geometry.Maximised)
        {
            bool left = x < logicalBorder, right = x >= width - logicalBorder;
            bool top = y < logicalBorder, bottom = y >= height - logicalBorder;
            if (top && left) return NativeMethods.HtTopLeft;
            if (top && right) return NativeMethods.HtTopRight;
            if (bottom && left) return NativeMethods.HtBottomLeft;
            if (bottom && right) return NativeMethods.HtBottomRight;
            if (left) return NativeMethods.HtLeft;
            if (right) return NativeMethods.HtRight;
            if (top) return NativeMethods.HtTop;
            if (bottom) return NativeMethods.HtBottom;
        }
        CaptionLayout captionLayout = EffectiveCaptionLayout;
        UiFrameCaptionPolicy captionPolicy = _window.CreationOptions.CaptionPolicy;
        int button = UiFrameChromeLayout.HitButtonPixels(point.X, point.Y, geometry.Scale, width,
            logicalBorder, geometry.TitleHeight, captionLayout, captionPolicy);
        if (button == 1) return NativeMethods.HtMinButton;
        if (button == 2) return NativeMethods.HtMaxButton;
        if (button == 3) return NativeMethods.HtClose;
        if (UiFrameChromeLayout.IsGroupedTitleDragArea(x, y, width, logicalBorder, geometry.TitleHeight, captionLayout, captionPolicy))
            return NativeMethods.HtCaption;
        return y < geometry.TitleHeight ? NativeMethods.HtCaption : NativeMethods.HtClient;
    }

    private readonly record struct FrameHitTestGeometry(uint PixelWidth, uint PixelHeight, double Scale,
        bool Maximised, double Border, double TitleHeight);

    internal readonly record struct FrameChromeMetrics(int BorderPixels, int TitlePixels,
        double Border, double TitleHeight);

    internal static FrameChromeMetrics CalculateFrameChromeMetrics(double scale, bool drawnFrame, bool maximised,
        double drawnTitleHeight)
    {
        double border = drawnFrame && !maximised ? UiFrameChromeLayout.DrawnFrameBorder : 0;
        double titleHeight = drawnFrame ? drawnTitleHeight : 0;
        int borderPixels = Pixels(border, scale);
        int titlePixels = Pixels(titleHeight, scale);
        return new(borderPixels, titlePixels,
            borderPixels / scale, titlePixels / scale);
    }

    private FrameHitTestGeometry ReadFrameHitTestGeometry(nint hwnd)
    {
        if (!NativeMethods.GetClientRect(hwnd, out NativeMethods.Rect client))
            throw Win32NativeContext.LastError("GetClientRect failed during Gubb-drawn frame hit testing.");
        uint dpi = NativeMethods.GetDpiForWindow(hwnd);
        double scale = (dpi == 0 ? 96u : dpi) / 96d;
        uint pixelWidth = (uint)Math.Max(0, client.Right - client.Left);
        uint pixelHeight = (uint)Math.Max(0, client.Bottom - client.Top);
        bool maximised = NativeMethods.IsZoomed(hwnd);
        FrameChromeMetrics chrome = CalculateFrameChromeMetrics(scale, drawnFrame: true, maximised: maximised,
            FrameTitleHeight);
        return new(pixelWidth, pixelHeight, scale, maximised, chrome.Border, chrome.TitleHeight);
    }

    private bool TryStartOutlineResize(nint hwnd, int hit)
    {
        if (!OutlineResizeEligible || !_created || !_shown ||
            _window.OrdinaryWindow is not { State: UiWindowState.Open, IsOwnerModalInputBlocked: false } ||
            NativeMethods.IsZoomed(hwnd) || NativeMethods.IsIconic(hwnd) ||
            !IsResizeHit(hit) || FrameGestureActive || _nativeFrameGesture || _outlineResizeAdmissionPending ||
            NativeMethods.GetCapture() != 0)
            return false;
        if (!ValidTrackAxis(_outlineMinimumTrack.X, _outlineMaximumTrack.X) ||
            !ValidTrackAxis(_outlineMinimumTrack.Y, _outlineMaximumTrack.Y)) return false;
        if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.Rect bounds)) return false;
        if (!NativeMethods.GetCursorPos(out NativeMethods.Point cursor)) return false;
        long boundsWidth = (long)bounds.Right - bounds.Left, boundsHeight = (long)bounds.Bottom - bounds.Top;
        if (boundsWidth <= 0 || boundsHeight <= 0 || boundsWidth > int.MaxValue || boundsHeight > int.MaxValue) return false;
        NativeMethods.Rect initial = bounds;

        var outline = new Win32ResizeOutline(_className, _instance, hwnd, _procedure);
        _resizeOutline = outline;
        bool created = outline.TryCreate(initial);
        if (!created || !outline.Move(initial, out _))
        {
            ClearOutlineResize(hwnd, releaseCapture: false);
            return false;
        }

        long captureAcquisitionAtStart = _captureAcquisitionGeneration;
        long captureGenerationAtStart = _captureGeneration;
        _outlineResizeAdmissionCancelled = false;
        _outlineResizeAdmissionPending = true;
        try
        {
            CancelWindowInput(hwnd);
            if (!CanContinueOutlineResizeAdmission(hwnd, captureAcquisitionAtStart, captureGenerationAtStart) ||
                !DrainTranslatedCharacterMessages(hwnd, captureAcquisitionAtStart, captureGenerationAtStart) ||
                !CanContinueOutlineResizeAdmission(hwnd, captureAcquisitionAtStart, captureGenerationAtStart))
            {
                ClearOutlineResize(hwnd, releaseCapture: false);
                return true;
            }

            _outlineResizeGesture = new(hit, bounds, cursor, initial);
            NativeMethods.SetCapture(hwnd);
            if (NativeMethods.GetCapture() != hwnd || _outlineResizeGesture is null)
            {
                CancelOutlineResize(hwnd, releaseCapture: _outlineResizeGesture is not null && NativeMethods.GetCapture() == hwnd);
                return false;
            }
            return true;
        }
        finally
        {
            _outlineResizeAdmissionPending = false;
            _outlineResizeAdmissionCancelled = false;
        }
    }

    internal bool OwnsOutlineResizeInput => _outlineResizeGesture is not null || _outlineResizeAdmissionPending;

    private bool CanContinueOutlineResizeAdmission(nint hwnd, long captureAcquisitionAtStart, long captureGenerationAtStart) =>
        _hwnd == hwnd && NativeMethods.IsWindow(hwnd) &&
        _window.OrdinaryWindow is { State: UiWindowState.Open, IsOwnerModalInputBlocked: false } &&
        !_outlineResizeAdmissionCancelled &&
        _captureAcquisitionGeneration == captureAcquisitionAtStart && _captureGeneration == captureGenerationAtStart &&
        NativeMethods.GetCapture() == 0;

    private bool DrainTranslatedCharacterMessages(nint hwnd, long captureAcquisitionAtStart, long captureGenerationAtStart)
    {
        ReadOnlySpan<uint> characterMessages = [NativeMethods.WmChar, NativeMethods.WmDeadChar,
            NativeMethods.WmSysChar, NativeMethods.WmSysDeadChar, NativeMethods.WmUniChar];
        foreach (uint characterMessage in characterMessages)
        {
            while (true)
            {
                bool found = NativeMethods.PeekMessageW(out NativeMethods.Message queued, hwnd,
                    characterMessage, characterMessage, NativeMethods.PmRemove);
                if (found && queued.Id == NativeMethods.WmQuit)
                {
                    NativeMethods.PostQuitMessage(unchecked((int)queued.WParam));
                    return false;
                }
                if (!CanContinueOutlineResizeAdmission(hwnd, captureAcquisitionAtStart, captureGenerationAtStart)) return false;
                if (!found) break;
                if (queued.Window != hwnd) NativeMethods.DispatchMessageW(ref queued);
                if (!CanContinueOutlineResizeAdmission(hwnd, captureAcquisitionAtStart, captureGenerationAtStart)) return false;
            }
        }
        return true;
    }

    private static bool IsOutlineResizeInputMessage(uint message) =>
        message is NativeMethods.WmKeyDown or NativeMethods.WmKeyUp or NativeMethods.WmSysKeyDown or NativeMethods.WmSysKeyUp ||
        IsTranslatedCharacterMessage(message);

    private static bool IsTranslatedCharacterMessage(uint message) =>
        message is NativeMethods.WmChar or NativeMethods.WmDeadChar or NativeMethods.WmSysChar or
            NativeMethods.WmSysDeadChar or NativeMethods.WmUniChar;

    private void UpdateOutlineResize(nint hwnd)
    {
        OutlineResizeGesture? gesture = _outlineResizeGesture;
        if (gesture is null || NativeMethods.GetCapture() != hwnd) return;
        if (!NativeMethods.GetCursorPos(out NativeMethods.Point cursor))
        {
            Exception error = Win32NativeContext.LastError("GetCursorPos failed during outline resizing.");
            RetireFailedOutlineResize(hwnd, error);
            return;
        }
        if (!TryClampOutlineResize(gesture.Hit, gesture.Original, gesture.Candidate, gesture.StartCursor, cursor,
                out NativeMethods.Rect candidate))
        {
            CancelOutlineResize(hwnd, releaseCapture: true);
            return;
        }
        Win32ResizeOutline? outline = _resizeOutline;
        Exception? updateError = null;
        if (outline is null || !outline.Move(candidate, out updateError))
        {
            RetireFailedOutlineResize(hwnd, updateError ?? new InvalidOperationException("The resize outline could not be moved."));
            return;
        }
        gesture.Candidate = candidate;
    }

    private void CompleteOutlineResize(nint hwnd)
    {
        OutlineResizeGesture? gesture = _outlineResizeGesture;
        if (gesture is null) return;
        if (NativeMethods.GetCapture() != hwnd)
        {
            CancelOutlineResize(hwnd, releaseCapture: false);
            return;
        }
        if (!NativeMethods.GetCursorPos(out NativeMethods.Point cursor))
        {
            RetireFailedOutlineResize(hwnd, Win32NativeContext.LastError("GetCursorPos failed while completing outline resizing."));
            return;
        }
        if (!TryClampOutlineResize(gesture.Hit, gesture.Original, gesture.Candidate, gesture.StartCursor, cursor,
                out NativeMethods.Rect commitBounds))
        {
            CancelOutlineResize(hwnd, releaseCapture: true);
            return;
        }
        ClearOutlineResize(hwnd, releaseCapture: true);
        if (_hwnd != hwnd || !NativeMethods.IsWindow(hwnd) ||
            _window.OrdinaryWindow is not { State: UiWindowState.Open }) return;
        if (!NativeMethods.SetWindowPos(hwnd, 0, commitBounds.Left, commitBounds.Top,
                commitBounds.Right - commitBounds.Left, commitBounds.Bottom - commitBounds.Top,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
            throw Win32NativeContext.LastError("SetWindowPos failed while committing an outline resize.");
    }

    private void CancelOutlineResize(nint hwnd, bool releaseCapture) => ClearOutlineResize(hwnd, releaseCapture);

    private void RetireFailedOutlineResize(nint hwnd, Exception updateError)
    {
        try { ClearOutlineResize(hwnd, releaseCapture: NativeMethods.GetCapture() == hwnd); }
        catch (Exception cleanupError)
        {
            throw new AggregateException("Outline resizing failed and its helper or capture could not be retired.", updateError, cleanupError);
        }
    }

    private void ClearOutlineResize(nint hwnd, bool releaseCapture)
    {
        Win32ResizeOutline? outline = _resizeOutline;
        _outlineResizeGesture = null;
        Exception? error = null;
        try { outline?.Destroy(); }
        catch (Exception failure) { error = failure; }
        if (outline is null || outline.Handle == 0) _resizeOutline = null;
        if (releaseCapture && NativeMethods.GetCapture() == hwnd)
        {
            _outlineExpectedCaptureChange = true;
            try
            {
                if (!NativeMethods.ReleaseCapture())
                    error = error is null ? Win32NativeContext.LastError("ReleaseCapture failed while ending outline resizing.") :
                        new AggregateException(error, Win32NativeContext.LastError("ReleaseCapture failed while ending outline resizing."));
            }
            catch (Exception failure) { error = error is null ? failure : new AggregateException(error, failure); }
            finally { _outlineExpectedCaptureChange = false; }
        }
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private bool TryClampOutlineResize(int hit, NativeMethods.Rect original, NativeMethods.Rect prior,
        NativeMethods.Point start, NativeMethods.Point current, out NativeMethods.Rect result)
    {
        result = prior;
        long originalWidth = (long)original.Right - original.Left;
        long originalHeight = (long)original.Bottom - original.Top;
        if (originalWidth <= 0 || originalHeight <= 0) return false;
        long dx = (long)current.X - start.X, dy = (long)current.Y - start.Y;
        bool left = hit is NativeMethods.HtLeft or NativeMethods.HtTopLeft or NativeMethods.HtBottomLeft;
        bool right = hit is NativeMethods.HtRight or NativeMethods.HtTopRight or NativeMethods.HtBottomRight;
        bool top = hit is NativeMethods.HtTop or NativeMethods.HtTopLeft or NativeMethods.HtTopRight;
        bool bottom = hit is NativeMethods.HtBottom or NativeMethods.HtBottomLeft or NativeMethods.HtBottomRight;
        if (!TryResizeAxis(original.Left, original.Right, originalWidth, dx, left, right,
                _outlineMinimumTrack.X, _outlineMaximumTrack.X, out int newLeft, out int newRight) ||
            !TryResizeAxis(original.Top, original.Bottom, originalHeight, dy, top, bottom,
                _outlineMinimumTrack.Y, _outlineMaximumTrack.Y, out int newTop, out int newBottom))
            return false;
        result = new() { Left = newLeft, Top = newTop, Right = newRight, Bottom = newBottom };
        return true;
    }

    private static bool TryResizeAxis(int originalStart, int originalEnd, long originalSize, long delta,
        bool leading, bool trailing, int minimumTrack, int maximumTrack, out int start, out int end)
    {
        start = originalStart;
        end = originalEnd;
        if (!leading && !trailing) return true;
        long minimum = Math.Max(1, minimumTrack);
        long maximum = maximumTrack > 0 ? maximumTrack : int.MaxValue;
        long coordinateMaximum = leading ? (long)originalEnd - int.MinValue : (long)int.MaxValue - originalStart;
        maximum = Math.Min(Math.Min(maximum, int.MaxValue), coordinateMaximum);
        if (maximum < minimum) return false;
        long proposed = originalSize + (leading ? -delta : delta);
        long size = Math.Clamp(proposed, minimum, maximum);
        if (leading)
        {
            long position = (long)originalEnd - size;
            if (position < int.MinValue || position > int.MaxValue) return false;
            start = (int)position;
            end = originalEnd;
        }
        else
        {
            long position = (long)originalStart + size;
            if (position < int.MinValue || position > int.MaxValue) return false;
            start = originalStart;
            end = (int)position;
        }
        return true;
    }

    private static bool IsResizeHit(int hit) => hit is NativeMethods.HtLeft or NativeMethods.HtRight or NativeMethods.HtTop or
        NativeMethods.HtTopLeft or NativeMethods.HtTopRight or NativeMethods.HtBottom or NativeMethods.HtBottomLeft or NativeMethods.HtBottomRight;

    private static bool ValidTrackAxis(int minimum, int maximum) => minimum >= 0 && maximum >= 0 &&
        (maximum == 0 || maximum >= Math.Max(1, minimum));

    private sealed class OutlineResizeGesture(int hit, NativeMethods.Rect original, NativeMethods.Point startCursor,
        NativeMethods.Rect candidate)
    {
        internal int Hit { get; } = hit;
        internal NativeMethods.Rect Original { get; } = original;
        internal NativeMethods.Point StartCursor { get; } = startCursor;
        internal NativeMethods.Rect Candidate { get; set; } = candidate;
    }

    private int Pixels(double logicalSize) => Pixels(logicalSize, _scale);

    private static int Pixels(double logicalSize, double scale) => checked((int)Math.Round(logicalSize * scale, MidpointRounding.AwayFromZero));

    private void SetMinimumTrackSize(nint hwnd, nint packed)
    {
        UiWindow? ordinary = _window.OrdinaryWindow;
        if (ordinary is null || UsesFramelessFrame || packed == 0) return;
        double? minimumWidth = ordinary.EffectiveMinimumContentWidth;
        double? minimumHeight = ordinary.EffectiveMinimumContentHeight;
        if (minimumWidth is null && minimumHeight is null) return;

        uint dpi = NativeMethods.GetDpiForWindow(hwnd);
        if (dpi == 0)
        {
            dpi = NativeMethods.GetDpiForSystem();
            if (dpi == 0) dpi = 96;
        }
        bool drawnFrame = UsesDrawnFrame;
        NativeMethods.Rect bounds = ClientBounds(minimumWidth ?? 0, minimumHeight ?? 0, dpi,
            drawnFrame, windowStyle: CreationStyle, extendedStyle: CreationExtendedStyle,
            drawnTitleHeight: FrameTitleHeight);
        NativeMethods.MinMaxInfo data = Marshal.PtrToStructure<NativeMethods.MinMaxInfo>(packed);
        if (minimumWidth is not null)
        {
            int width = checked(bounds.Right - bounds.Left);
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(minimumWidth), "Minimum outer width is outside Win32 limits.");
            data.MinTrackSize.X = Math.Max(data.MinTrackSize.X, width);
        }
        if (minimumHeight is not null)
        {
            int height = checked(bounds.Bottom - bounds.Top);
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(minimumHeight), "Minimum outer height is outside Win32 limits.");
            data.MinTrackSize.Y = Math.Max(data.MinTrackSize.Y, height);
        }
        Marshal.StructureToPtr(data, packed, false);
    }

    private static void SetMaximumBounds(nint hwnd, nint packed)
    {
        if (packed == 0) return;
        nint monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (monitor == 0) throw Win32NativeContext.LastError("MonitorFromWindow failed while calculating the maximised Gubb-drawn frame area.");
        if (!NativeMethods.GetMonitorInfoW(monitor, ref info))
            throw Win32NativeContext.LastError("GetMonitorInfoW failed while calculating the maximised Gubb-drawn frame area.");
        NativeMethods.MinMaxInfo data = Marshal.PtrToStructure<NativeMethods.MinMaxInfo>(packed);
        data.MaxPosition.X = info.Work.Left - info.Monitor.Left;
        data.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
        data.MaxSize.X = info.Work.Right - info.Work.Left;
        data.MaxSize.Y = info.Work.Bottom - info.Work.Top;
        Marshal.StructureToPtr(data, packed, false);
    }

    private static void AdjustMaximizedClientArea(nint hwnd, nint packed)
    {
        if (packed == 0 || !NativeMethods.IsZoomed(hwnd)) return;
        NativeMethods.Rect proposed = Marshal.PtrToStructure<NativeMethods.Rect>(packed);
        nint monitor = NativeMethods.MonitorFromRect(ref proposed, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (monitor == 0) throw Win32NativeContext.LastError("MonitorFromRect failed while adjusting the maximised Gubb-drawn client area.");
        if (!NativeMethods.GetMonitorInfoW(monitor, ref info))
            throw Win32NativeContext.LastError("GetMonitorInfoW failed while adjusting the maximised Gubb-drawn client area.");
        proposed.Left = Math.Max(proposed.Left, info.Work.Left);
        proposed.Top = Math.Max(proposed.Top, info.Work.Top);
        proposed.Right = Math.Min(proposed.Right, info.Work.Right);
        proposed.Bottom = Math.Min(proposed.Bottom, info.Work.Bottom);
        if (proposed.Left < proposed.Right && proposed.Top < proposed.Bottom)
            Marshal.StructureToPtr(proposed, packed, false);
    }

    private void HandleNativeTextCharacter(ControlCoordinator coordinator, char typed, bool repeat,
        bool control, bool alt, bool super, Func<bool>? stillAdmissible = null)
    {
        bool IsCurrent() => stillAdmissible?.Invoke() ?? true;
        if (!IsCurrent())
        {
            DiscardPendingTextSurrogate();
            return;
        }

        if (coordinator.HasTextFocus)
        {
            bool editorFocus = coordinator.HasEditorFocus;
            if (!coordinator.AcceptsFocusedNativeTextModifiers(control, alt) || !IsCurrent())
            {
                DiscardPendingTextSurrogate();
                return;
            }

            var focus = coordinator.CaptureKeyboardFocus(
                includeTextEditorDisableStamp: editorFocus && char.IsHighSurrogate(typed));
            Control? target = focus.Control;
            if (!IsCurrent() || target is null || !target.TryGetTextInputRevision(out long targetRevision) ||
                focus.DisableStamp is { IsCurrent: false })
            {
                DiscardPendingTextSurrogate();
                return;
            }
            if ((editorFocus && target is not TextEditor) || (!editorFocus && target is not TextBox))
            {
                DiscardPendingTextSurrogate();
                return;
            }

            if (char.IsHighSurrogate(typed))
            {
                _pendingTextHighSurrogate = typed;
                _pendingTextControl = target;
                _pendingTextAttachment = focus.AttachmentVersion;
                _pendingTextFocusRevision = focus.FocusRevision;
                _pendingTextInputRevision = focus.InputRevision;
                _pendingTextTargetRevision = targetRevision;
                _pendingTextDisableStamp = focus.DisableStamp;
                return;
            }

            if (char.IsLowSurrogate(typed))
            {
                char? high = _pendingTextHighSurrogate;
                Control? owner = _pendingTextControl;
                long attachment = _pendingTextAttachment;
                long focusRevision = _pendingTextFocusRevision;
                long inputRevision = _pendingTextInputRevision;
                long savedTargetRevision = _pendingTextTargetRevision;
                ControlCoordinator.DisableRevisionStamp? disableStamp = _pendingTextDisableStamp;
                DiscardPendingTextSurrogate();
                bool sameTarget = high.HasValue && ReferenceEquals(owner, focus.Control) &&
                    attachment == focus.AttachmentVersion && focusRevision == focus.FocusRevision &&
                    inputRevision == focus.InputRevision && savedTargetRevision == targetRevision &&
                    disableStamp is not { IsCurrent: false } && IsCurrent();
                if (sameTarget)
                {
                    if (focus.Control is TextEditor expectedEditor)
                        coordinator.InputText(new string([high!.Value, typed]), expectedEditor, attachment,
                            focusRevision, inputRevision, savedTargetRevision, disableStamp);
                    else
                        coordinator.InputText(new string([high!.Value, typed]));
                }
                return;
            }

            DiscardPendingTextSurrogate();
            if (typed >= ' ' && !char.IsControl(typed) && typed is not ('\u2028' or '\u2029') && IsCurrent())
                coordinator.InputText(typed.ToString());
            return;
        }

        DiscardPendingTextSurrogate();
        if (!repeat && !control && !alt && !super && typed > ' ' && !char.IsControl(typed) &&
            typed is not ('\u2028' or '\u2029') && coordinator.HasTypeAheadFocus && IsCurrent())
            coordinator.TypeAheadText(typed.ToString());
    }

    private void HandleKey(nuint key,
        (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? focusedKeyOffer,
        bool repeat, bool shift, bool ctrl, bool alt, bool super)
    {
        if (key == NativeMethods.VkSpace && _window.DirectFrameInput is { } direct)
        {
            if (!repeat) direct.SpacePressed();
            return;
        }
        _window.HandleInput(c => RouteCoordinatorKey(c, key, focusedKeyOffer, repeat, shift, ctrl, alt, super,
            allowWindowActions: true, stillAdmissible: null));
    }

    private bool RoutePopupCoordinatorKey(ControlCoordinator coordinator, nuint key, bool repeat,
        bool shift, bool control, bool alt, bool super, Func<bool> stillCurrent)
    {
        EditorKey? ownerKey = key == NativeMethods.VkTab ? EditorKey.Tab :
            key == NativeMethods.VkLeft ? EditorKey.Left : key == NativeMethods.VkRight ? EditorKey.Right :
            key == NativeMethods.VkUp ? EditorKey.Up : key == NativeMethods.VkDown ? EditorKey.Down :
            key == NativeMethods.VkHome ? EditorKey.Home : key == NativeMethods.VkEnd ? EditorKey.End :
            key == NativeMethods.VkReturn ? EditorKey.Enter : key == NativeMethods.VkEscape ? EditorKey.Escape :
            key == 0x71 ? EditorKey.F2 : null;
        (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? focusOffer = null;
        if (ownerKey is EditorKey ownerAction)
        {
            Control? focused = coordinator.FocusedControlForOwner;
            long attachment = focused?.AttachmentVersion ?? 0;
            long focusRevision = coordinator.KeyboardFocusRevisionForOwner;
            focusOffer = (ownerAction, focused, attachment, focusRevision);
            bool handled = coordinator.HandleFocusedKey(ownerAction, repeat, shift, control, alt, super,
                control || super, ownerOnly: true);
            if (handled) return true;

            bool focusCurrent = focused is null
                ? coordinator.FocusedControlForOwner is null && coordinator.KeyboardFocusRevisionForOwner == focusRevision
                : coordinator.IsFocusedKeyOfferCurrent(focused, attachment, focusRevision);
            if (!stillCurrent() || !focusCurrent) return true;
            if (ownerAction is EditorKey.Enter or EditorKey.Escape)
            {
                if (coordinator.PriorityCommandKeyPressed(ownerAction, repeat, shift, control, alt, super))
                    return true;
                if (!stillCurrent() || !coordinator.IsFocusedKeyOfferCurrent(focused, attachment, focusRevision))
                    return true;
            }
        }

        return RouteCoordinatorKey(coordinator, key, focusOffer, repeat, shift, control, alt, super,
            allowWindowActions: false, stillAdmissible: stillCurrent);
    }

    private bool RouteCoordinatorKey(ControlCoordinator coordinator, nuint key,
        (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? focusedKeyOffer,
        bool repeat, bool shift, bool ctrl, bool alt, bool super,
        bool allowWindowActions, Func<bool>? stillAdmissible)
    {
        bool shortcut = ctrl && !alt;
        bool exactClipboardShortcut = ctrl && !shift && !alt && !super;
        UiWindow? ordinary = _window.OrdinaryWindow;

        if (key == NativeMethods.VkPrior || key == NativeMethods.VkNext)
        {
            EditorKey pageKey = key == NativeMethods.VkPrior ? EditorKey.PageUp : EditorKey.PageDown;
            if (coordinator.KeyboardNavigationKeyPressed(pageKey, repeat, shift, ctrl, alt, super)) return true;
        }

        if (key == NativeMethods.VkSpace)
        {
            coordinator.SpacePressed(repeat, ctrl, alt, super);
            return true;
        }

        if (key == NativeMethods.VkA && coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat,
            shift, ctrl, alt, super, ctrl || super, allowTextSelectAllFallback: shortcut)) return true;
        if (key == NativeMethods.VkTab && coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab,
            repeat, shift, ctrl, alt, super)) return true;
        if (allowWindowActions && shortcut && (key == NativeMethods.VkZ || key == NativeMethods.VkY) &&
            ordinary?.DispatchUndoRedo(key == NativeMethods.VkY || shift) == true) return true;

        EditorKey? focusedOwnerKey = key == NativeMethods.VkUp ? EditorKey.Up : key == NativeMethods.VkDown ? EditorKey.Down :
            key == NativeMethods.VkHome ? EditorKey.Home : key == NativeMethods.VkEnd ? EditorKey.End :
            key == NativeMethods.VkLeft ? EditorKey.Left : key == NativeMethods.VkRight ? EditorKey.Right :
            key == NativeMethods.VkBack ? EditorKey.Backspace : key == NativeMethods.VkDelete ? EditorKey.Delete :
            shortcut && key == NativeMethods.VkZ ? (shift ? EditorKey.Redo : EditorKey.Undo) :
            shortcut && key == NativeMethods.VkY ? EditorKey.Redo :
            key == NativeMethods.VkReturn ? EditorKey.Enter : key == NativeMethods.VkEscape ? EditorKey.Escape : null;
        NativeTextBoxSubmitIntent? submitIntent = focusedOwnerKey == EditorKey.Enter
            ? new NativeTextBoxSubmitIntent(repeat, shift, ctrl, alt, super, ctrl && alt) : null;
        if (focusedOwnerKey is EditorKey ownerKey)
        {
            bool defaultActionEligible = false;
            bool previouslyOffered = false;
            bool originalFocusCurrent = true;
            bool handled;
            if (focusedKeyOffer is { } offer && offer.Key == ownerKey)
            {
                previouslyOffered = true;
                if (ownerKey is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
                    EditorKey.Home or EditorKey.End or EditorKey.Enter)
                    handled = coordinator.HandlePreviouslyOfferedTextCommandFallback(offer.Focus, offer.Attachment,
                        offer.FocusRevision, ownerKey, shift, ctrl, submitIntent,
                        out defaultActionEligible, out originalFocusCurrent);
                else
                {
                    originalFocusCurrent = coordinator.IsFocusedKeyOfferCurrent(offer.Focus, offer.Attachment, offer.FocusRevision);
                    handled = false;
                }
            }
            else
                handled = coordinator.HandleFocusedKey(ownerKey, out defaultActionEligible,
                    repeat, shift, ctrl, alt, super, ctrl || super, submitIntent);

            if (allowWindowActions && defaultActionEligible)
                ordinary?.TryHandleDefaultButtonAfterTextEnter();
            if (handled) return true;
            if (previouslyOffered && !originalFocusCurrent) return true;
            if (allowWindowActions && previouslyOffered &&
                ownerKey is (EditorKey.Enter or EditorKey.Escape)) return true;
        }

        RangeControlKey? rangeKey = key == NativeMethods.VkLeft ? RangeControlKey.Left : key == NativeMethods.VkRight ? RangeControlKey.Right :
            key == NativeMethods.VkUp ? RangeControlKey.Up : key == NativeMethods.VkDown ? RangeControlKey.Down :
            key == NativeMethods.VkHome ? RangeControlKey.Home : key == NativeMethods.VkEnd ? RangeControlKey.End : null;
        if (rangeKey is RangeControlKey rangeAction &&
            coordinator.RouteFocusedRangeKey(rangeAction, repeat, shift, ctrl, alt, super)) return true;
        if (ordinary is not null && exactClipboardShortcut && key is (NativeMethods.VkC or NativeMethods.VkX or NativeMethods.VkV))
        {
            EditorKey clipboardKey = key == NativeMethods.VkC ? EditorKey.Copy :
                key == NativeMethods.VkX ? EditorKey.Cut : EditorKey.Paste;
            if (ordinary.HandleEditorClipboardKey(coordinator, clipboardKey, stillAdmissible: stillAdmissible)) return true;
        }
        return false;
    }

    private void HandleFileDrop(nint hwnd, nint drop)
    {
        Action<IReadOnlyList<string>, double, double>? handler =
            hwnd == _hwnd && _created && !_destroyPending ? _fileDropHandler : null;
        Func<double, double, bool>? canAccept = handler is null ? null : _fileDropCanAccept;
        IReadOnlyList<string>? paths = null;
        (double X, double Y) contentPoint = (double.NegativeInfinity, double.NegativeInfinity);
        try
        {
            if (drop == 0) return;
            bool isClientPoint = NativeMethods.DragQueryPoint(drop, out NativeMethods.Point point);
            if (handler is null || canAccept is null || !isClientPoint) return;
            contentPoint = Point(point.X, point.Y);
            if (!canAccept(contentPoint.X, contentPoint.Y) || !TryReadDroppedPaths(drop, out paths)) return;
        }
        finally
        {
            if (drop != 0) NativeMethods.DragFinish(drop);
        }

        if (paths is not null) handler?.Invoke(paths, contentPoint.X, contentPoint.Y);
    }

    private static bool TryReadDroppedPaths(nint drop, out IReadOnlyList<string>? snapshot)
    {
        snapshot = null;
        const uint allFiles = uint.MaxValue;
        uint count = NativeMethods.DragQueryFileW(drop, allFiles, null, 0);
        if (count == 0 || count > int.MaxValue) return false;
        var paths = new string[(int)count];
        for (uint index = 0; index < count; index++)
        {
            uint requiredLength = NativeMethods.DragQueryFileW(drop, index, null, 0);
            if (requiredLength == 0 || requiredLength >= int.MaxValue) return false;
            var buffer = new System.Text.StringBuilder(checked((int)requiredLength + 1));
            uint copiedLength = NativeMethods.DragQueryFileW(drop, index, buffer, checked(requiredLength + 1));
            if (copiedLength != requiredLength || buffer.Length != requiredLength) return false;
            string path = buffer.ToString();
            if (path.Length != requiredLength || string.IsNullOrEmpty(path)) return false;
            paths[index] = path;
        }
        snapshot = Array.AsReadOnly(paths);
        return true;
    }

    private (double X, double Y) Point(nint packed, bool allowOutsideDrawnContent = false)
    {
        int x = unchecked((short)(long)packed), y = unchecked((short)((long)packed >> 16));
        return Point(x, y, allowOutsideDrawnContent);
    }

    private (double X, double Y) Point(int x, int y, bool allowOutsideDrawnContent = false)
    {
        if (UsesDrawnFrame)
        {
            int border = Pixels(NativeMethods.IsZoomed(_hwnd) ? 0 : UiFrameChromeLayout.DrawnFrameBorder);
            int title = Pixels(FrameTitleHeight);
            if (!allowOutsideDrawnContent && (x < border || y < title || x >= _pixelWidth - border || y >= _pixelHeight - border))
                return (double.NegativeInfinity, double.NegativeInfinity);
            x -= border;
            y -= title;
        }
        (double contentX, double contentY) = (x / _scale, y / _scale);
        return _window.OrdinaryWindow?.MapSurfacePointToContent(contentX, contentY) ?? (contentX, contentY);
    }

    private void Paint(nint hwnd)
    {
        if (_paintActive)
        {
            _paintPending = true;
            return;
        }
        _paintActive = true;
        nint dc = NativeMethods.BeginPaint(hwnd, out NativeMethods.PaintStruct paint);
        if (dc == 0)
        {
            _paintActive = false;
            throw Win32NativeContext.LastError("BeginPaint failed for a hosted window.");
        }
        UiPaintOutcome outcome = UiPaintOutcome.Skipped;
        bool drawable = false;
        Exception? paintFailure = null;
        try
        {
            drawable = IsDrawable(hwnd);
            if (drawable)
            {
                _paintPending = false;
            }
            else
            {
                _paintPending = true;
            }
            if (!_context.IsRetained && drawable)
                outcome = _window.Paint(new UiNativePaintTarget(dc));
        }
        catch (Exception error) { paintFailure = error; }
        finally
        {
            try
            {
                if (!NativeMethods.EndPaint(hwnd, in paint))
                    throw Win32NativeContext.LastError("EndPaint failed for a hosted window.");
            }
            catch (Exception error)
            {
                paintFailure = paintFailure is null ? error : new AggregateException(paintFailure, error);
            }
            finally { _paintActive = false; }
        }
        if (paintFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(paintFailure).Throw();
        if (outcome == UiPaintOutcome.Retry) SchedulePaintRetry(hwnd);
        else if (_paintRetryPending)
        {
            NativeMethods.KillTimer(hwnd, RetryTimer);
            _paintRetryPending = false;
        }
        if (drawable && outcome != UiPaintOutcome.Retry && _paintPending && hwnd == _hwnd && _window.IsOpen && !_disposed &&
            IsDrawable(hwnd) && !NativeMethods.InvalidateRect(hwnd, 0, false))
            throw Win32NativeContext.LastError("InvalidateRect failed while replaying a deferred hosted paint.");
    }

    internal static bool TryFinishRetainedFileDrop(uint message, nuint wParam, Action<nint> finishDrop)
    {
        if (message != NativeMethods.WmDropFiles) return false;
        nint drop = unchecked((nint)wParam);
        if (drop != 0) finishDrop(drop);
        return true;
    }

    private bool IsDrawable(nint hwnd)
        => hwnd != 0 && hwnd == _hwnd && _shown && !NativeMethods.IsIconic(hwnd) &&
            NativeMethods.GetClientRect(hwnd, out NativeMethods.Rect client) &&
            client.Right > client.Left && client.Bottom > client.Top;

    private bool IsCanvasDrawable(nint hwnd) => IsDrawable(hwnd) && NativeMethods.IsWindowVisible(hwnd);

    private void SchedulePaintRetry(nint hwnd)
    {
        if (_paintRetryPending) return;
        _paintRetryPending = true;
        if (NativeMethods.SetTimer(hwnd, RetryTimer, 50, 0) == 0)
        {
            _paintRetryPending = false;
            throw Win32NativeContext.LastError("SetTimer failed while scheduling a bounded frame retry.");
        }
    }

    public void Dispose()
    {
        if (_context.IsRetained) { _posts.Stop(); return; }
        _disposed = true;
        _posts.Stop();
        if (_hwnd != 0 || _classRegistered || _pendingFrameRegion != 0)
        {
            _destroyPending = true;
            if (_callbackDepth != 0) _context.RegisterFailedWindowCleanup(this);
        }
        if (_callbackDepth == 0 && (_hwnd != 0 || _classRegistered || _pendingFrameRegion != 0)) DestroyCore();
        if (_hwnd == 0 && !_classRegistered && _pendingFrameRegion == 0) _context.Remove(this);
    }
}
