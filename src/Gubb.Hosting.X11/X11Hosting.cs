using System.Runtime.InteropServices;
using Gubb.Hosting;
using Gubb.Platform.X11;
using Gubb.Platform.Linux;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Gpu;

namespace Gubb.Hosting.X11;

internal static class X11Hosting
{
    internal static UiRendering CreateSoftwareRendering() =>
        new(new CpuRenderFactory(static target => new X11CpuPresenter(target), UiNativeTargetKind.X11));

    internal static UiRendering CreateOpenGLRendering() =>
        new(new GpuRenderFactory("OpenGL", UiNativeTargetKind.X11,
            static target => new OpenGLSurface(new X11OpenGLContext(target))));

    internal static UiContext CreateContext(UiRendering rendering, UiContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(rendering);
        var fixedThemeSheets = UiContext.ValidateOptions(options);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("X11 hosting requires Linux.");
        return UiContext.CreateWithNative(() => new X11NativeContext(), rendering, options, fixedThemeSheets);
    }
}

internal sealed unsafe class X11NativeContext : IUiNativeContext
{
    private const short PollErrorEvents = 8 | 16 | 32;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly nint connection;
    private readonly Xcb.Screen screen;
    private readonly int screenNumber;
    private readonly uint wmProtocols, wmDeleteWindow, wmChangeState, netWmMoveresize;
    private readonly LinuxPostWake wake;
    private readonly X11Keymap keymap;
    private readonly X11ClipboardTransport clipboard;
    private readonly List<X11NativeWindow> windows = [];
    private bool disposed;
    private bool retained;

    internal X11NativeContext()
    {
        connection = Xcb.Connect(out int screenNumber);
        this.screenNumber = screenNumber;
        LinuxPostWake? createdWake = null;
        X11Keymap? createdKeymap = null;
        X11ClipboardTransport? createdClipboard = null;
        try
        {
            createdWake = new LinuxPostWake();
            screen = Xcb.GetScreen(connection, screenNumber);
            wmProtocols = Xcb.InternAtom(connection, "WM_PROTOCOLS");
            wmDeleteWindow = Xcb.InternAtom(connection, "WM_DELETE_WINDOW");
            wmChangeState = Xcb.InternAtom(connection, "WM_CHANGE_STATE");
            netWmMoveresize = Xcb.InternAtom(connection, "_NET_WM_MOVERESIZE");
            createdKeymap = new X11Keymap(connection);
            createdClipboard = new X11ClipboardTransport(connection, screen);
            wake = createdWake;
            keymap = createdKeymap;
            clipboard = createdClipboard;
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            try { createdClipboard?.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            try { createdKeymap?.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            try { createdWake?.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            Xcb.xcb_disconnect(connection);
            if (failures.Count > 1) throw new AggregateException("X11 context creation and cleanup both failed.", failures);
            throw;
        }
    }

    internal nint Connection => connection;
    internal Xcb.Screen Screen => screen;
    internal int ScreenNumber => screenNumber;
    internal uint WmProtocols => wmProtocols;
    internal uint WmDeleteWindow => wmDeleteWindow;
    internal uint WmChangeState => wmChangeState;
    internal uint NetWmMoveresize => netWmMoveresize;
    internal X11Keymap Keymap => keymap;
    internal X11ClipboardTransport Clipboard => clipboard;

    internal void RemoveWindow(X11NativeWindow window) => windows.Remove(window);

    internal X11NativeWindow? FindWindow(UiWindow ordinaryWindow) =>
        windows.FirstOrDefault(window => ReferenceEquals(window.Client.OrdinaryWindow, ordinaryWindow));

    public bool Wake() => !disposed && wake.TrySignal();

    public void Open(IUiNativeWindowClient client)
    {
        VerifyAccess();
        client.ValidateForOpen();
        client.ValidateNativeTarget(UiNativeTargetKind.X11);
        var window = new X11NativeWindow(this, client);
        try
        {
            window.Create();
            windows.Add(window);
        }
        catch (Exception primary)
        {
            try { window.Destroy(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("X11 window creation and cleanup both failed.", primary, cleanup);
            }
            throw;
        }

        client.Initialise(window);
        client.Show();
        client.ThrowIfCallbackFailed();
    }

    public void Run(IUiNativeLoopClient client)
    {
        VerifyAccess();
        while (true)
        {
            DispatchEvents();
            clipboard.Tick();
            if (client.ExitRequestPending) client.ProcessExitRequest();
            if (client.ShouldExitNow) return;
            client.ThrowIfCallbackFailed();
            if (client.ProcessContextPosts()) return;

            foreach (X11NativeWindow window in windows.ToArray())
            {
                window.RunPosted();
                if (window.Paint() == UiPaintOutcome.Submitted) client.ThrowIfCallbackFailed();
                window.Client.ThrowIfCallbackFailed();
            }

            if (Xcb.xcb_flush(connection) < 0)
            {
                ThrowIfConnectionFailed();
                throw new InvalidOperationException("Could not flush X11 requests.");
            }
            if (DispatchEvents()) continue;
            int timeout = client.ExitRequestPending || client.HasPendingContextPosts
                ? 0
                : GetPollTimeout(clipboard.PollTimeoutMilliseconds);
            PollEvents(timeout);
            wake.Drain();
            foreach (X11NativeWindow window in windows.ToArray()) window.AcknowledgePostWake();
        }
    }

    private bool DispatchEvents()
    {
        bool dispatched = false;
        while (true)
        {
            nint eventPointer = Xcb.xcb_poll_for_event(connection);
            if (eventPointer == 0)
            {
                ThrowIfConnectionFailed();
                return dispatched;
            }
            dispatched = true;
            try
            {
                byte response = (byte)(Marshal.ReadByte(eventPointer) & 0x7f);
                if (response == 0) throw new InvalidOperationException("The X11 server returned a protocol error event.");
                if (response == keymap.EventBase)
                {
                    byte xkbSubtype = Marshal.ReadByte(eventPointer, 1);
                    keymap.ProcessXkbEvent(xkbSubtype, eventPointer);
                    continue;
                }
                if (clipboard.ProcessEvent(response, eventPointer)) continue;
                int windowOffset = response switch { 2 or 3 or 4 or 5 or 6 or 7 or 8 => 12, 9 or 10 or 12 or 28 or 33 => 4, 18 or 19 or 22 => 8, _ => 4 };
                uint eventWindow = unchecked((uint)Marshal.ReadInt32(eventPointer, windowOffset));
                X11NativeWindow? window = windows.FirstOrDefault(candidate => candidate.WindowId == eventWindow);
                if (window is null) continue;
                window.ProcessEvent(response, eventPointer);
            }
            finally
            {
                NativeMemory.Free((void*)eventPointer);
            }
        }
    }

    private void PollEvents(int timeoutMilliseconds)
    {
        PollDescriptor[] descriptors =
        [
            new() { FileDescriptor = Xcb.xcb_get_file_descriptor(connection), Events = 1 },
            new() { FileDescriptor = wake.Descriptor, Events = 1 }
        ];
        int result = poll(descriptors, (nuint)descriptors.Length, timeoutMilliseconds);
        if (result < 0 && Marshal.GetLastPInvokeError() == 4) return;

        if (result < 0)
            throw new InvalidOperationException($"Polling the X11 connection failed (errno {Marshal.GetLastPInvokeError()}).");

        if ((descriptors[0].ReturnedEvents & PollErrorEvents) != 0)
        {
            ThrowIfConnectionFailed();
            throw new InvalidOperationException($"Polling the X11 connection failed (events {descriptors[0].ReturnedEvents}).");
        }

        if ((descriptors[1].ReturnedEvents & PollErrorEvents) != 0)
            throw new InvalidOperationException($"Polling the X11 wake descriptor failed (events {descriptors[1].ReturnedEvents}).");
    }

    private int GetPollTimeout(int clipboardTimeoutMilliseconds)
    {
        int timeout = clipboardTimeoutMilliseconds;
        long now = Environment.TickCount64;
        foreach (X11NativeWindow window in windows)
        {
            int candidate = window.Timeout(now);
            if (candidate >= 0 && (timeout < 0 || candidate < timeout)) timeout = candidate;
        }
        return timeout;
    }

    private void ThrowIfConnectionFailed()
    {
        int error = Xcb.xcb_connection_has_error(connection);
        if (error != 0) throw new InvalidOperationException($"The X11 connection failed (XCB error {error}).");
    }

    public void RetainUntilProcessExit() => retained = true;

    public void Dispose()
    {
        if (disposed) return;
        VerifyAccess();
        if (retained) return;
        disposed = true;
        List<Exception>? failures = null;
        foreach (X11NativeWindow window in windows.ToArray())
        {
            try { window.Destroy(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        windows.Clear();
        try { clipboard.Dispose(); }
        catch (Exception error) { (failures ??= []).Add(error); }
        try { keymap.Dispose(); }
        catch (Exception error) { (failures ??= []).Add(error); }
        try { wake.Dispose(); }
        catch (Exception error) { (failures ??= []).Add(error); }
        Xcb.xcb_disconnect(connection);
        if (failures is not null) throw new AggregateException("X11 context cleanup failed.", failures);
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("X11 context operations must run on the creating thread.");
    }

    [StructLayout(LayoutKind.Sequential)] private struct PollDescriptor { internal int FileDescriptor; internal short Events, ReturnedEvents; }
    [DllImport("libc", SetLastError = true)] private static extern int poll([In, Out] PollDescriptor[] descriptors, nuint count, int timeoutMilliseconds);
}
