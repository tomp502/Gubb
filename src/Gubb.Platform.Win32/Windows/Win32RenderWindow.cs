using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Gubb.Platform.Win32;

/// <summary>Selects whether the operating system draws the Win32 non-client frame.</summary>
public enum Win32RenderWindowFrame
{
    /// <summary>Uses the standard Win32 top-level window frame.</summary>
    Native,
    /// <summary>Creates a popup-style window without the standard Win32 frame.</summary>
    Frameless
}

/// <summary>Initial title, client size and frame choice for a <see cref="Win32RenderWindow"/>.</summary>
/// <param name="Title">The window title.</param>
/// <param name="Width">The requested client width in logical pixels.</param>
/// <param name="Height">The requested client height in logical pixels.</param>
public sealed record Win32RenderWindowOptions(string Title, int Width, int Height)
{
    /// <summary>Gets the frame style. Defaults to <see cref="Win32RenderWindowFrame.Native"/>.</summary>
    public Win32RenderWindowFrame Frame { get; init; } = Win32RenderWindowFrame.Native;
}

/// <summary>Borrowed Win32 module and window handles owned by a <see cref="Win32RenderWindow"/>.</summary>
/// <param name="Instance">The module instance used to create the window.</param>
/// <param name="Window">The top-level HWND.</param>
public readonly record struct Win32WindowHandles(nint Instance, nint Window);

/// <summary>A non-repeat key press and the modifier keys held when it was received.</summary>
/// <param name="VirtualKey">The Win32 virtual-key code.</param>
/// <param name="Shift">Whether Shift was held.</param>
/// <param name="Control">Whether Control was held.</param>
/// <param name="Alt">Whether Alt was held.</param>
public readonly record struct Win32KeyPress(uint VirtualKey, bool Shift, bool Control, bool Alt);

/// <summary>Owns a Win32 top-level window and lends its handles to an application renderer.</summary>
public sealed class Win32RenderWindow : IDisposable
{
    // PeekMessage dispatches every HWND owned by the thread, not only this instance's window.
    [ThreadStatic] private static int activeNativeCallbackDepth;
    [ThreadStatic] private static HashSet<Win32RenderWindow>? deferredDisposals;

    private readonly string className = $"Gubb.RenderWindow.{Guid.NewGuid():N}";
    private readonly NativeMethods.WindowProcedure procedure;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private nint instance, window;
    private bool registered, closing, disposed, maximised;
    private bool disposeRequested, pumping;
    private int callbackDepth;
    private Exception? callbackError;
    private Action<Win32KeyPress>? keyPressed;

    private Win32RenderWindow() => procedure = WindowProcedure;

    /// <summary>Creates and shows a Win32 top-level window for an application-owned renderer.</summary>
    /// <param name="options">The window title, initial client size and frame style.</param>
    /// <returns>The window wrapper bound to the creating thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException">The title contains a null character.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A client size is not positive or the frame value is invalid.</exception>
    /// <exception cref="Win32Exception">A Win32 window or class operation fails.</exception>
    /// <exception cref="AggregateException">Creation and cleanup both fail.</exception>
    /// <remarks>The wrapper owns the window and lends its handles. It does not create a Gubb renderer or provide a drawing context.</remarks>
    public static Win32RenderWindow Create(Win32RenderWindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Title);
        if (options.Title.Contains('\0')) throw new ArgumentException("Window title cannot contain a null character.", nameof(options));
        if (options.Width <= 0) throw new ArgumentOutOfRangeException(nameof(options.Width));
        if (options.Height <= 0) throw new ArgumentOutOfRangeException(nameof(options.Height));
        if (options.Frame is not (Win32RenderWindowFrame.Native or Win32RenderWindowFrame.Frameless))
            throw new ArgumentOutOfRangeException(nameof(options.Frame));
        var result = new Win32RenderWindow();
        try { result.Initialize(options); result.ThrowCallbackError(); return result; }
        catch (Exception creationError)
        {
            try { result.Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Win32 render window creation and cleanup both failed.", creationError, cleanupError); }
            throw;
        }
    }

    /// <summary>Gets the borrowed module and HWND handles while this window is open.</summary>
    public Win32WindowHandles Handles { get { CheckOwner(); return new(instance, window); } }
    /// <summary>Gets the current client width in physical pixels.</summary>
    public uint PixelWidth { get { CheckOwner(); return ClientSize().Width; } }
    /// <summary>Gets the current client height in physical pixels.</summary>
    public uint PixelHeight { get { CheckOwner(); return ClientSize().Height; } }
    /// <summary>Gets the current DPI scale relative to 96 DPI, or 1 when the system reports no DPI.</summary>
    public double Scale
    {
        get
        {
            CheckOwner();
            if (window == 0) return 1;
            uint dpi = NativeMethods.GetDpiForWindow(window);
            return dpi == 0 ? 1 : dpi / 96d;
        }
    }
    /// <summary>Gets whether the window is open, not minimised, and has a non-empty client area.</summary>
    public bool IsDrawable
    {
        get
        {
            CheckOwner();
            if (closing || disposeRequested || window == 0 || NativeMethods.IsIconic(window)) return false;
            var size = ClientSize();
            return size.Width > 0 && size.Height > 0;
        }
    }
    /// <summary>Gets the maximised state last observed from a window-size message.</summary>
    public bool IsMaximised { get { CheckOwner(); return maximised; } }
    /// <summary>Raised for a non-repeat key-down message on the creating thread.</summary>
    /// <remarks>Each subscriber receives the virtual-key code and modifier state read for that event. Callback failures are reported by <see cref="PumpEvents"/>.</remarks>
    public event Action<Win32KeyPress>? KeyPressed
    {
        add { CheckOwner(); keyPressed += value; }
        remove { CheckOwner(); keyPressed -= value; }
    }

    private void Initialize(Win32RenderWindowOptions options)
    {
        instance = NativeMethods.GetModuleHandleW(null);
        if (instance == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetModuleHandleW failed.");
        var wc = new NativeMethods.WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClassEx>(),
            WindowProcedure = procedure,
            Instance = instance,
            ClassName = className
        };
        if (NativeMethods.RegisterClassExW(ref wc) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "RegisterClassExW failed.");
        registered = true;
        uint dpi = NativeMethods.GetDpiForSystem(); if (dpi == 0) dpi = 96;
        int clientWidth = ToPixelSize(options.Width, dpi);
        int clientHeight = ToPixelSize(options.Height, dpi);
        var bounds = new NativeMethods.Rect { Right = clientWidth, Bottom = clientHeight };
        uint style = options.Frame == Win32RenderWindowFrame.Native
            ? NativeMethods.WsOverlappedWindow
            : NativeMethods.WsPopup;
        if (options.Frame == Win32RenderWindowFrame.Native &&
            !NativeMethods.AdjustWindowRectExForDpi(ref bounds, style, false, 0, dpi))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "AdjustWindowRectExForDpi failed.");
        int outerWidth = checked(bounds.Right - bounds.Left);
        int outerHeight = checked(bounds.Bottom - bounds.Top);
        window = NativeMethods.CreateWindowExW(0, className, options.Title,
            style | NativeMethods.WsVisible, 100, 100,
            outerWidth, outerHeight, 0, 0, instance, 0);
        if (window == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateWindowExW failed.");
        WindowFrameTheme.Apply(window);
        NativeMethods.ShowWindow(window, NativeMethods.SwShow);
    }

    private nint WindowProcedure(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        callbackDepth++;
        activeNativeCallbackDepth++;
        try
        {
            switch (message)
            {
                case NativeMethods.WmClose:
                case NativeMethods.WmDestroy:
                    closing = true;
                    return 0;
                case NativeMethods.WmSize: maximised = NativeMethods.IsZoomed(hwnd); break;
                case NativeMethods.WmPaint:
                    nint dc = NativeMethods.BeginPaint(hwnd, out NativeMethods.PaintStruct paint);
                    if (dc == 0)
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "BeginPaint failed.");
                    if (!NativeMethods.EndPaint(hwnd, in paint))
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "EndPaint failed.");
                    return 0;
                case NativeMethods.WmEraseBkgnd:
                    return 1;
                case NativeMethods.WmSettingChange:
                case NativeMethods.WmThemeChanged:
                case NativeMethods.WmSysColorChange:
                    WindowFrameTheme.Apply(hwnd);
                    break;
                case NativeMethods.WmDpiChanged:
                    if (lParam != 0)
                    {
                        var suggested = Marshal.PtrToStructure<NativeMethods.Rect>(lParam);
                        int width = checked(suggested.Right - suggested.Left);
                        int height = checked(suggested.Bottom - suggested.Top);
                        if (!NativeMethods.SetWindowPos(hwnd, 0, suggested.Left, suggested.Top, width, height,
                                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
                            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetWindowPos failed during DPI change.");
                    }
                    return 0;
                case NativeMethods.WmKeyDown:
                case NativeMethods.WmSysKeyDown:
                    if ((unchecked((long)lParam) & (1L << 30)) == 0)
                        RaiseKeyPress((uint)wParam);
                    break;
            }
            if (disposeRequested) return 0;
            return NativeMethods.DefWindowProcW(hwnd, message, wParam, lParam);
        }
        catch (Exception e) { callbackError ??= e; closing = true; return 0; }
        finally
        {
            callbackDepth--;
            activeNativeCallbackDepth--;
        }
    }
    private static bool Down(int key) => (NativeMethods.GetKeyState(key) & 0x8000) != 0;
    private void RaiseKeyPress(uint virtualKey)
    {
        if (closing || disposeRequested || disposed) return;
        if (keyPressed is not { } handlers) return;
        var value = new Win32KeyPress(virtualKey, Down(NativeMethods.VkShift),
            Down(NativeMethods.VkControl), Down(NativeMethods.VkMenu));
        foreach (Action<Win32KeyPress> handler in handlers.GetInvocationList())
        {
            handler(value);
            if (closing || disposeRequested) break;
        }
    }

    /// <summary>Waits for and dispatches messages owned by the creating thread.</summary>
    /// <param name="timeoutMilliseconds">Maximum wait in milliseconds; -1 waits without a timeout and 0 polls.</param>
    /// <returns>false after this window requests close or the thread receives WM_QUIT.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeoutMilliseconds"/> is less than -1.</exception>
    /// <exception cref="InvalidOperationException">The call is reentrant or a window callback failed.</exception>
    /// <remarks>Win32 dispatches messages for all HWNDs owned by the thread, not only this window. Call on the creating thread.</remarks>
    public bool PumpEvents(int timeoutMilliseconds)
    {
        CheckOwnerThread();
        if (timeoutMilliseconds < -1) throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
        if (pumping) throw new InvalidOperationException("Win32RenderWindow.PumpEvents cannot be called reentrantly.");
        pumping = true;
        Exception? pumpError = null;
        try
        {
            ThrowCallbackError();
            DrainDeferredDisposals(reportCallbackErrors: true);
            ObjectDisposedException.ThrowIf(disposed || disposeRequested, this);
            if (closing) return false;
            uint timeout = timeoutMilliseconds < 0 ? uint.MaxValue : (uint)timeoutMilliseconds;
            uint result = NativeMethods.MsgWaitForMultipleObjectsEx(0, 0, timeout,
                NativeMethods.QsAllInput, NativeMethods.MwmoInputAvailable);
            if (result == NativeMethods.WaitFailed)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "MsgWaitForMultipleObjectsEx failed.");
            while (NativeMethods.PeekMessageW(out var msg, 0, 0, 0, NativeMethods.PmRemove))
            {
                if (msg.Id == NativeMethods.WmQuit)
                {
                    closing = true;
                    break;
                }
                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessageW(ref msg);
                ThrowCallbackError();
                DrainDeferredDisposals(reportCallbackErrors: true);
                if (closing || disposeRequested) break;
            }
            ThrowCallbackError();
            return !closing && !disposeRequested;
        }
        catch (Exception error)
        {
            pumpError = error;
            throw;
        }
        finally
        {
            pumping = false;
            try { DrainDeferredDisposals(reportCallbackErrors: false); }
            catch (Exception cleanupError)
            {
                if (pumpError is not null)
                    throw new AggregateException("Win32 event pumping and deferred window cleanup both failed.", pumpError, cleanupError);
                throw;
            }
        }
    }
    /// <summary>Marks this window as closing so the next event-pump result is false.</summary>
    /// <remarks>Destroy the native window separately by calling <see cref="Dispose"/>.</remarks>
    public void RequestClose()
    {
        CheckOwner();
        closing = true;
    }

    /// <summary>Asks Win32 to maximise or restore the window.</summary>
    /// <param name="value">true to maximise; false to restore.</param>
    public void RequestMaximised(bool value)
    {
        CheckOwner();
        NativeMethods.ShowWindow(window, value ? NativeMethods.SwMaximize : NativeMethods.SwRestore);
    }
    private (uint Width, uint Height) ClientSize()
    {
        if (window == 0) return (0, 0);
        if (!NativeMethods.GetClientRect(window, out var rect))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClientRect failed.");
        int width = checked(rect.Right - rect.Left);
        int height = checked(rect.Bottom - rect.Top);
        return ((uint)Math.Max(0, width), (uint)Math.Max(0, height));
    }
    private static int ToPixelSize(int logicalSize, uint dpi)
    {
        decimal pixels = decimal.Ceiling((decimal)logicalSize * dpi / 96m);
        return checked((int)pixels);
    }
    private void CheckOwner()
    {
        CheckOwnerThread();
        DrainDeferredDisposals(reportCallbackErrors: false);
        ObjectDisposedException.ThrowIf(disposed || disposeRequested, this);
    }

    private void CheckOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Win32RenderWindow operations must run on the creating thread.");
    }
    private void ThrowCallbackError()
    {
        if (callbackError is not null)
            throw new InvalidOperationException("A Win32 render window callback failed.", callbackError);
    }
    /// <summary>Destroys the window and unregisters its window class on the creating thread.</summary>
    /// <remarks>If called from a native callback or while pumping messages, cleanup is deferred until that callback or pump returns. A cleanup failure can be retried by calling <see cref="Dispose"/> again.</remarks>
    /// <exception cref="InvalidOperationException">The call is not made on the creating thread.</exception>
    /// <exception cref="Win32Exception">Window or class cleanup fails.</exception>
    /// <exception cref="AggregateException">Several deferred window cleanups fail.</exception>
    public void Dispose()
    {
        CheckOwnerThread();
        DrainDeferredDisposals(reportCallbackErrors: false);
        if (disposed)
        {
            DrainDeferredDisposals(reportCallbackErrors: false);
            return;
        }
        if (disposeRequested)
        {
            DrainDeferredDisposals(reportCallbackErrors: false);
            return;
        }
        disposeRequested = true;
        closing = true;
        if (callbackDepth == 0 && !pumping && activeNativeCallbackDepth == 0) CompleteDispose();
        else (deferredDisposals ??= []).Add(this);
    }

    private static void DrainDeferredDisposals(bool reportCallbackErrors)
    {
        if (activeNativeCallbackDepth != 0 || deferredDisposals is not { Count: > 0 } pending)
            return;

        List<Exception>? failures = null;
        foreach (Win32RenderWindow window in pending.ToArray())
        {
            pending.Remove(window);
            Exception? callbackFailure = reportCallbackErrors && window.callbackError is { } callbackError
                ? new InvalidOperationException("A deferred Win32 render window callback failed.", callbackError)
                : null;
            try
            {
                window.CompleteDispose();
                if (callbackFailure is not null) (failures ??= []).Add(callbackFailure);
            }
            catch (Exception cleanupError)
            {
                (failures ??= []).Add(callbackFailure is null
                    ? cleanupError
                    : new AggregateException("A deferred callback and native window cleanup both failed.", callbackFailure, cleanupError));
            }
        }

        if (failures is { Count: 1 }) throw failures[0];
        if (failures is { Count: > 1 })
            throw new AggregateException("Several deferred Win32 render windows failed to close.", failures);
    }

    private void CompleteDispose()
    {
        if (disposed) return;
        try
        {
            if (window != 0)
            {
                if (!NativeMethods.DestroyWindow(window))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "DestroyWindow failed.");
                window = 0;
            }
            if (registered)
            {
                if (!NativeMethods.UnregisterClassW(className, instance))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "UnregisterClassW failed.");
                registered = false;
            }
            disposed = true;
        }
        catch
        {
            disposeRequested = false;
            throw;
        }
    }
}
