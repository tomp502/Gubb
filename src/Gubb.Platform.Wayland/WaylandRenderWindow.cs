using System.Runtime.InteropServices;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Platform.Wayland;

/// <summary>Initial title, application ID and logical client size for a <see cref="WaylandRenderWindow"/>.</summary>
/// <param name="Title">The initial toplevel title.</param>
/// <param name="AppId">The Wayland application ID.</param>
/// <param name="Width">The requested client width in logical pixels.</param>
/// <param name="Height">The requested client height in logical pixels.</param>
public sealed record WaylandRenderWindowOptions(string Title, string AppId, int Width, int Height);

/// <summary>Borrowed Wayland display and surface handles owned by a <see cref="WaylandRenderWindow"/>.</summary>
/// <param name="Display">The connected Wayland display.</param>
/// <param name="Surface">The window's <c>wl_surface</c>.</param>
public readonly record struct WaylandWindowHandles(nint Display, nint Surface);

/// <summary>A non-repeat key press and the modifier keys held when it was received.</summary>
/// <param name="Keysym">The XKB keysym for the key.</param>
/// <param name="Shift">Whether Shift was held.</param>
/// <param name="Control">Whether Control was held.</param>
/// <param name="Alt">Whether Alt was held.</param>
public readonly record struct WaylandKeyPress(uint Keysym, bool Shift, bool Control, bool Alt);

/// <summary>Owns a Wayland xdg-toplevel and its native event loop.</summary>
public sealed unsafe class WaylandRenderWindow : IDisposable
{
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly WaylandListenerTable listenerTable = new();
    private readonly Dictionary<uint, OutputState> outputs = [];
    private readonly HashSet<nint> enteredOutputs = [];
    private readonly HashSet<uint> heldKeys = [];
    private readonly WaylandKeymap keymap = new();
    private nint display, registry, compositor, wm, surface, shellSurface, toplevel, seat, keyboard, shm, pointer;
    private WaylandCursor? cursor;
    private nint frameCallback, frameListener;
    private uint compositorName, wmName, seatName, shmName, pointerEnterSerial;
    private int logicalWidth, logicalHeight, savedWidth, savedHeight, scale = 1, pendingWidth, pendingHeight;
    private bool configured, running = true, keyboardFocused, pointerInside, maximized, pendingMaximized, frameSubmitted, disposed;
    private bool disposeRequested, pumping;
    private Exception? callbackError;
    private Action<WaylandKeyPress>? keyPressed;

    /// <summary>Gets the borrowed display and surface handles while this window is open.</summary>
    public WaylandWindowHandles Handles { get { EnsureOwnerState(); return new(display, surface); } }
    /// <summary>Gets the configured client width in physical pixels.</summary>
    public uint PixelWidth { get { EnsureOwnerState(); return checked((uint)(logicalWidth * scale)); } }
    /// <summary>Gets the configured client height in physical pixels.</summary>
    public uint PixelHeight { get { EnsureOwnerState(); return checked((uint)(logicalHeight * scale)); } }
    /// <summary>Gets the scale selected from the outputs currently containing the surface.</summary>
    public double Scale { get { EnsureOwnerState(); return scale; } }
    /// <summary>Gets the maximised state most recently reported by the compositor.</summary>
    public bool IsMaximised { get { EnsureOwnerState(); return maximized; } }
    /// <summary>Gets whether the window is configured and has no frame presentation in flight.</summary>
    public bool CanPresent { get { EnsureOwnerState(); return running && configured && !frameSubmitted && PixelWidth > 0 && PixelHeight > 0; } }
    /// <summary>Raised on the creating thread for non-repeat key presses while this surface has keyboard focus.</summary>
    /// <remarks>Callback failures are reported by <see cref="PumpEvents"/>.</remarks>
    public event Action<WaylandKeyPress>? KeyPressed
    {
        add { EnsureOwnerState(); keyPressed += value; }
        remove { EnsureOwnerState(); keyPressed -= value; }
    }

    private readonly string title, appId;
    private WaylandRenderWindow(WaylandRenderWindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Title);
        ArgumentNullException.ThrowIfNull(options.AppId);
        if (options.Title.Contains('\0')) throw new ArgumentException("Window title cannot contain a null character.", nameof(options));
        if (options.AppId.Contains('\0')) throw new ArgumentException("App ID cannot contain a null character.", nameof(options));
        if (options.Width <= 0) throw new ArgumentOutOfRangeException(nameof(options.Width));
        if (options.Height <= 0) throw new ArgumentOutOfRangeException(nameof(options.Height));
        logicalWidth = savedWidth = options.Width; logicalHeight = savedHeight = options.Height;
        title = options.Title; appId = options.AppId;
    }
    /// <summary>Connects to Wayland, creates a toplevel, and waits for its initial configure.</summary>
    /// <param name="options">The title, app ID and requested logical client size.</param>
    /// <returns>The window wrapper bound to the creating thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/>, its title, or its app ID is null.</exception>
    /// <exception cref="ArgumentException">A title or app ID contains a null character.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A client size is not positive.</exception>
    /// <exception cref="PlatformNotSupportedException">The process is not running on Linux.</exception>
    /// <exception cref="InvalidOperationException">The Wayland connection fails or the window closes during initial configuration.</exception>
    /// <exception cref="NotSupportedException">A required Wayland global is unavailable.</exception>
    /// <exception cref="TimeoutException">The compositor does not configure the toplevel within ten seconds.</exception>
    /// <exception cref="AggregateException">Creation and cleanup both fail.</exception>
    /// <remarks>The wrapper owns the display connection and window. Its handles are borrowed; destroy renderer resources that use them before disposing the wrapper.</remarks>
    public static WaylandRenderWindow Create(WaylandRenderWindowOptions options)
    {
        var result = new WaylandRenderWindow(options);
        try { result.Initialize(); return result; }
        catch (Exception creationError)
        {
            try { result.Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Wayland window creation and cleanup both failed.", creationError, cleanupError); }
            throw;
        }
    }

    private void Initialize()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The Wayland native host requires Linux and a Wayland compositor.");
        display = wl_display_connect(0);
        if (display == 0) throw new InvalidOperationException("wl_display_connect failed. Check WAYLAND_DISPLAY, XDG_RUNTIME_DIR and compositor availability.");

        registry = Request(display, 1, Registry, 1, Arg.P(0));
        Listen(registry, new RegistryGlobal(Global), new RegistryRemove(GlobalRemoved));
        Roundtrip("discover Wayland globals");
        if (compositor == 0 || wm == 0)
            throw new NotSupportedException("This host requires wl_compositor version 4 or later and xdg_wm_base.");
        Roundtrip("receive Wayland output and seat capabilities");
        cursor = new WaylandCursor(compositor, shm);

        surface = Request(compositor, 0, WaylandProtocol.Surface, 4, Arg.P(0));
        Listen(surface, new SurfaceOutput(SurfaceEntered), new SurfaceOutput(SurfaceLeft));
        shellSurface = Request(wm, 2, XdgSurface, 1, Arg.P(0), Arg.P(surface));
        Listen(shellSurface, new SerialEvent(SurfaceConfigured));
        toplevel = Request(shellSurface, 1, Toplevel, 1, Arg.P(0));
        Listen(toplevel, new ToplevelConfigure(ToplevelConfigured), new EmptyEvent((_, _) => Safe(() => running = false)));
        Text(toplevel, 2, title);
        Text(toplevel, 3, appId);
        // xdg-shell requires a bufferless commit before it sends the initial configure.
        Request(surface, 6);
        long deadline = Environment.TickCount64 + 10000;
        while (running && !configured)
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("The compositor did not configure the xdg toplevel within 10 seconds.");
            PumpEvents((int)Math.Clamp(deadline - Environment.TickCount64, 0, 100));
        }
        ThrowCallbackError();
        if (!running) throw new InvalidOperationException("The Wayland window closed before its initial configure.");
    }

    /// <summary>Requests one Wayland frame callback when the current window can present.</summary>
    /// <remarks>At most one callback is pending. No request is made when a prior frame remains submitted.</remarks>
    public void PrepareFrame()
    {
        EnsureOwnerState();
        if (!CanPresent || frameCallback != 0) return;
        frameCallback = Request(surface, 3, Callback, 1, Arg.P(0));
        if (frameListener == 0) frameListener = Listen(frameCallback, new UintEvent(FrameDone));
        else if (wl_proxy_add_listener(frameCallback, frameListener, 0) != 0)
            throw new InvalidOperationException("wl_callback listener registration failed.");
    }

    /// <summary>Marks the prepared frame as submitted to the renderer's presentation queue.</summary>
    /// <exception cref="InvalidOperationException">No frame callback has been prepared.</exception>
    public void FramePresented()
    {
        EnsureOwnerState();
        if (frameCallback == 0) throw new InvalidOperationException("No Wayland frame callback was prepared.");
        frameSubmitted = true;
    }

    /// <summary>Dispatches Wayland events on the creating thread, waiting up to the supplied time.</summary>
    /// <param name="waitMs">Maximum wait in milliseconds; -1 waits without a timeout and 0 polls.</param>
    /// <returns>false after a close request or when the display loop stops.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="waitMs"/> is less than -1.</exception>
    /// <exception cref="InvalidOperationException">The call is reentrant or a Wayland callback failed.</exception>
    public bool PumpEvents(int waitMs)
    {
        EnsureOwnerState();
        if (waitMs < -1) throw new ArgumentOutOfRangeException(nameof(waitMs));
        ThrowCallbackError();
        if (disposeRequested || !running) return false;
        if (pumping) throw new InvalidOperationException("WaylandRenderWindow.PumpEvents cannot be called reentrantly.");
        pumping = true;
        try
        {
            int dispatched = wl_display_dispatch_pending(display);
            Check(dispatched, "dispatch pending Wayland events");
            ThrowCallbackError();
            if (disposeRequested || !running) return false;
            if (dispatched == 0)
            {
                WaitEvents(waitMs);
                if (disposeRequested || !running) return false;
                Check(wl_display_dispatch_pending(display), "dispatch Wayland events");
                ThrowCallbackError();
            }
            return running && !disposeRequested;
        }
        finally
        {
            pumping = false;
            if (disposeRequested) CompleteDispose();
        }
    }

    private void Roundtrip(string operation)
    {
        bool done = false;
        nint sync = Request(display, 0, Callback, 1, Arg.P(0));
        Listen(sync, new UintEvent((_, _, _) => done = true));
        long deadline = Environment.TickCount64 + 10000;
        try
        {
            while (!done)
            {
                if (Environment.TickCount64 >= deadline) throw new TimeoutException($"Timed out trying to {operation}.");
                PumpEvents((int)Math.Clamp(deadline - Environment.TickCount64, 0, 100));
                if (!running) throw new InvalidOperationException("The Wayland window closed during initialization.");
            }
        }
        finally { Destroy(ref sync, false); }
    }

    private void Global(nint data, nint proxy, uint name, nint interfaceName, uint version) => Safe(() =>
    {
        string? kind = Marshal.PtrToStringUTF8(interfaceName);
        nint Bind(nint descriptor, uint selectedVersion) => Request(registry, 0, descriptor, selectedVersion,
            Arg.U(name), Arg.P(interfaceName), Arg.U(selectedVersion), Arg.P(0));
        switch (kind)
        {
            case "wl_compositor" when compositor == 0 && version >= 4:
                compositor = Bind(Compositor, 4); compositorName = name; break;
            case "xdg_wm_base" when wm == 0:
                wm = Bind(WmBase, 1); wmName = name;
                Listen(wm, new SerialEvent((_, _, serial) => Safe(() => Request(wm, 3, args: [Arg.U(serial)]))));
                break;
            case "wl_seat" when seat == 0:
                seat = Bind(Seat, 1); seatName = name;
                Listen(seat, new UintEvent(SeatCapabilities)); break;
            case "wl_shm" when shm == 0:
                shm = Bind(Shm, 1); shmName = name;
                Listen(shm, new UintEvent((_, _, _) => { })); break;
            case "wl_output":
                var output = new OutputState { Proxy = Bind(Output, Math.Min(version, 2)) };
                outputs.Add(name, output);
                Listen(output.Proxy,
                    new OutputGeometry((_, _, _, _, _, _, _, _, _, _) => { }),
                    new OutputMode((_, _, _, _, _, _) => { }),
                    new EmptyEvent((_, _) => { }),
                    new IntEvent((_, _, value) => Safe(() => { output.Scale = Math.Max(1, value); UpdateScale(); })),
                    new StringEvent((_, _, _) => { }));
                break;
        }
    });

    private void GlobalRemoved(nint data, nint proxy, uint name) => Safe(() =>
    {
        if (name == compositorName || name == wmName) throw new InvalidOperationException("The compositor removed a required Wayland global.");
        if (name == seatName)
        {
            Destroy(ref pointer, false); pointerInside = false; pointerEnterSerial = 0; cursor?.Clear(0, 0);
            Destroy(ref keyboard, false); Destroy(ref seat, false);
            keymap.Dispose(); heldKeys.Clear(); keyboardFocused = false;
        }
        if (name == shmName) throw new InvalidOperationException("The compositor removed wl_shm required by the Wayland cursor.");
        if (outputs.Remove(name, out var output))
        {
            enteredOutputs.Remove(output.Proxy); nint value = output.Proxy; Destroy(ref value, false); UpdateScale();
        }
    });

    private void SeatCapabilities(nint data, nint proxy, uint capabilities) => Safe(() =>
    {
        if ((capabilities & 1) != 0 && pointer == 0)
        {
            pointer = Request(seat, 0, Pointer, 1, Arg.P(0));
            Listen(pointer, new PointerEnter(PointerEntered), new PointerLeave(PointerLeft),
                new PointerMotion((_, _, _, _, _) => { }), new PointerButton((_, _, _, _, _, _) => { }),
                new PointerAxis((_, _, _, _, _) => { }));
        }
        else if ((capabilities & 1) == 0 && pointer != 0)
        {
            Destroy(ref pointer, false); pointerInside = false; pointerEnterSerial = 0; cursor?.Clear(0, 0);
        }
        if ((capabilities & 2) != 0 && keyboard == 0)
        {
            keyboard = Request(seat, 1, Keyboard, 1, Arg.P(0));
            Listen(keyboard, new KeyboardKeymap(KeyboardMap), new KeyboardEnter(KeyboardEntered),
                new PointerLeave(KeyboardLeft), new KeyboardKey(KeyboardKeyChanged), new KeyboardModifiers(KeyboardModifiersChanged));
        }
        else if ((capabilities & 2) == 0 && keyboard != 0)
        {
            Destroy(ref keyboard, false); heldKeys.Clear(); keyboardFocused = false; keymap.Dispose();
        }
    });

    private void PointerEntered(nint data, nint proxy, uint serial, nint target, int x, int y) => Safe(() =>
    {
        pointerInside = target == surface;
        pointerEnterSerial = pointerInside ? serial : 0;
        if (pointerInside) UpdateCursor();
        else cursor?.Clear(0, 0);
    });
    private void PointerLeft(nint data, nint proxy, uint serial, nint target) => Safe(() =>
    {
        pointerInside = false; pointerEnterSerial = 0;
        cursor?.Clear(0, 0);
    });
    private void UpdateCursor()
    {
        if (pointerInside && pointer != 0 && pointerEnterSerial != 0)
            cursor?.Set(pointer, pointerEnterSerial, "left_ptr", scale);
    }

    private void KeyboardMap(nint data, nint proxy, uint format, int fd, uint size) => Safe(() =>
    {
        heldKeys.Clear(); keymap.Replace(format, fd, size);
    });
    private void KeyboardEntered(nint data, nint proxy, uint serial, nint target, nint keys) => Safe(() =>
    {
        keyboardFocused = target == surface; heldKeys.Clear();
        var array = (WaylandProtocol.Array*)keys;
        for (nuint offset = 0; offset + 4 <= array->Size; offset += 4) heldKeys.Add(*(uint*)((byte*)array->Data + offset));
    });
    private void KeyboardLeft(nint data, nint proxy, uint serial, nint target) => Safe(() => { keyboardFocused = false; heldKeys.Clear(); });
    private void KeyboardModifiersChanged(nint data, nint proxy, uint serial, uint depressed, uint latched, uint locked, uint group) =>
        Safe(() => keymap.Modifiers(depressed, latched, locked, group));
    private void KeyboardKeyChanged(nint data, nint proxy, uint serial, uint time, uint key, uint state) => Safe(() =>
    {
        if (state == 0) { heldKeys.Remove(key); return; }
        if (state != 1 || !heldKeys.Add(key) || !keyboardFocused) return;
        uint keysym = keymap.KeysymForKey(key);
        var value = new WaylandKeyPress(keysym, keymap.HasShiftModifier, keymap.HasControlModifier, keymap.HasAltModifier);
        if (keyPressed is not { } handlers) return;
        foreach (Action<WaylandKeyPress> handler in handlers.GetInvocationList())
        {
            handler(value);
            if (disposeRequested || !running) break;
        }
    });

    /// <summary>Stops the event loop without releasing native resources.</summary>
    /// <remarks>Call <see cref="Dispose"/> to destroy the surface and disconnect the display.</remarks>
    public void RequestClose()
    {
        EnsureOwnerState();
        running = false;
    }

    /// <summary>Sends a maximise or restore request to the compositor.</summary>
    /// <param name="maximised">true to request maximised state; false to request restoration.</param>
    /// <remarks>The compositor reports the resulting state in a later configure.</remarks>
    public void RequestMaximised(bool maximised)
    {
        EnsureOwnerState();
        Request(toplevel, maximised ? 9u : 10u);
    }

    private void ToplevelConfigured(nint data, nint proxy, int width, int height, nint states) => Safe(() =>
    {
        pendingWidth = width; pendingHeight = height;
        pendingMaximized = false;
        var array = (WaylandProtocol.Array*)states;
        for (nuint offset = 0; offset + 4 <= array->Size; offset += 4)
            if (*(uint*)((byte*)array->Data + offset) == 1) pendingMaximized = true;
    });
    private void SurfaceConfigured(nint data, nint proxy, uint serial) => Safe(() =>
    {
        Request(shellSurface, 4, args: [Arg.U(serial)]);
        if (!configured && pendingMaximized)
        {
            savedWidth = logicalWidth;
            savedHeight = logicalHeight;
        }
        else if (!configured && pendingWidth > 0 && pendingHeight > 0)
        {
            savedWidth = pendingWidth;
            savedHeight = pendingHeight;
        }
        else if (configured && !maximized && pendingMaximized)
        {
            savedWidth = logicalWidth;
            savedHeight = logicalHeight;
        }
        else if (configured && maximized && !pendingMaximized)
        {
            logicalWidth = savedWidth;
            logicalHeight = savedHeight;
        }
        if (pendingWidth > 0) logicalWidth = pendingWidth;
        if (pendingHeight > 0) logicalHeight = pendingHeight;
        Request(shellSurface, 3, args: [Arg.I(0), Arg.I(0), Arg.I(logicalWidth), Arg.I(logicalHeight)]);
        maximized = pendingMaximized;
        configured = true;
        ReportSurfaceSize();
    });
    private void SurfaceEntered(nint data, nint proxy, nint output) => Safe(() => { enteredOutputs.Add(output); UpdateScale(); });
    private void SurfaceLeft(nint data, nint proxy, nint output) => Safe(() => { enteredOutputs.Remove(output); UpdateScale(); });
    private void UpdateScale()
    {
        int next = outputs.Values.Where(o => enteredOutputs.Contains(o.Proxy)).Select(o => o.Scale).DefaultIfEmpty(1).Max();
        if (next == scale || surface == 0) return;
        scale = next;
        Request(surface, 8, args: [Arg.I(scale)]);
        UpdateCursor();
        if (configured) ReportSurfaceSize();
    }
    private void ReportSurfaceSize() => Console.WriteLine($"Wayland app surface: {PixelWidth}x{PixelHeight} physical px ({logicalWidth}x{logicalHeight} logical px, scale {scale}).");
    private void FrameDone(nint data, nint proxy, uint time) => Safe(() =>
    {
        nint callback = frameCallback; frameCallback = 0; frameSubmitted = false;
        Destroy(ref callback, false);
    });

    private void WaitEvents(int timeout)
    {
        while (wl_display_prepare_read(display) != 0)
        {
            int dispatched = wl_display_dispatch_pending(display);
            Check(dispatched, "dispatch before poll");
            ThrowCallbackError();
            if (!running || disposeRequested) return;
            if (dispatched > 0) return;
        }
        WaylandPreparedRead.Poll(display, timeout);
    }

    private void Check(int result, string operation)
    {
        if (result < 0) throw WaylandProtocol.DisplayError(display, operation);
    }
    private void Safe(Action action)
    {
        if (disposeRequested || disposed || !running) return;
        try { action(); }
        catch (Exception error) { callbackError ??= error; running = false; }
    }
    private void ThrowCallbackError()
    {
        if (callbackError != null)
            throw new InvalidOperationException("Wayland event callback failed.", callbackError);
    }
    private void EnsureOwnerState()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Wayland window operations must run on the creating thread.");
        ObjectDisposedException.ThrowIf(disposed || disposeRequested, this);
    }
    private nint Listen(nint proxy, params Delegate[] handlers)
        => listenerTable.Listen(proxy, handlers);

    /// <summary>Destroys the window's Wayland objects and disconnects its display.</summary>
    /// <remarks>If called while dispatching events, destruction is deferred until event pumping returns.</remarks>
    /// <exception cref="InvalidOperationException">The call is not made on the creating thread.</exception>
    public void Dispose()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Wayland window disposal must run on the creating thread.");
        if (disposed || disposeRequested) return;
        disposeRequested = true;
        running = false;
        if (pumping) return;
        CompleteDispose();
    }

    private void CompleteDispose()
    {
        if (disposed) return;
        disposed = true;
        Destroy(ref frameCallback, false);
        if (pointerInside) cursor?.Clear(pointer, pointerEnterSerial);
        cursor?.Dispose();
        cursor = null;
        Destroy(ref toplevel);
        Destroy(ref shellSurface);
        Destroy(ref surface);
        Destroy(ref pointer, false);
        Destroy(ref keyboard, false);
        Destroy(ref seat, false);
        Destroy(ref shm, false);
        keymap.Dispose();
        foreach (var output in outputs.Values)
        {
            nint value = output.Proxy;
            Destroy(ref value, false);
        }
        Destroy(ref wm);
        Destroy(ref compositor, false);
        Destroy(ref registry, false);
        if (display != 0)
        {
            wl_display_flush(display);
            wl_display_disconnect(display);
            display = 0;
        }
        listenerTable.Dispose();
    }

    private sealed class OutputState { internal nint Proxy; internal int Scale = 1; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RegistryGlobal(nint data, nint registry, uint name, nint protocol, uint version);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RegistryRemove(nint data, nint registry, uint name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SerialEvent(nint data, nint proxy, uint serial);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UintEvent(nint data, nint proxy, uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void IntEvent(nint data, nint proxy, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EmptyEvent(nint data, nint proxy);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StringEvent(nint data, nint proxy, nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SurfaceOutput(nint data, nint proxy, nint output);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ToplevelConfigure(nint data, nint proxy, int width, int height, nint states);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void OutputGeometry(nint data, nint proxy, int x, int y, int width, int height, int subpixel, nint make, nint model, int transform);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void OutputMode(nint data, nint proxy, uint flags, int width, int height, int refresh);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerLeave(nint data, nint proxy, uint serial, nint surface);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerEnter(nint data, nint proxy, uint serial, nint surface, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerMotion(nint data, nint proxy, uint time, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerButton(nint data, nint proxy, uint serial, uint time, uint button, uint state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PointerAxis(nint data, nint proxy, uint time, uint axis, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardKeymap(nint data, nint proxy, uint format, int fd, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardEnter(nint data, nint proxy, uint serial, nint surface, nint keys);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardKey(nint data, nint proxy, uint serial, uint time, uint key, uint state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyboardModifiers(nint data, nint proxy, uint serial, uint depressed, uint latched, uint locked, uint group);
}
