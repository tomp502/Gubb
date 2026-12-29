using System.Runtime.InteropServices;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class X11GubbTestSession
{
    private const int PointerMotionMask = 1 << 6;
    private const int ButtonPressMask = 1 << 2;
    private const int ButtonReleaseMask = 1 << 3;
    private const nuint OverrideRedirectMask = 1 << 9;
    private const int MotionNotify = 6;
    private const int ButtonPress = 4;
    private const int ButtonRelease = 5;
    private const uint PointerButtonMask = 0x1F00;
    private const uint LinuxLeftButton = 0x110;
    private const uint X11LeftButton = 1;
    private const int PeerWidth = 96;
    private const int PeerHeight = 64;

    internal Task CheckIndependentClickAsync(CancellationToken token) =>
        StartActionAsync(new GubbTestStep("click an independent X11 peer window", null),
            CheckIndependentClickCoreAsync, token);

    private Task CheckIndependentClickCoreAsync(ActionAttempt attempt, CancellationToken token) =>
        CheckIndependentPeerCoreAsync(attempt, token, clickPeer: true);

    private Task MovePointerToIndependentPeerCoreAsync(ActionAttempt attempt, CancellationToken token) =>
        CheckIndependentPeerCoreAsync(attempt, token, clickPeer: false);

    private async Task CheckIndependentPeerCoreAsync(ActionAttempt attempt, CancellationToken token, bool clickPeer)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("An independent X11 peer requires Linux.");
        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("The independent X11 peer currently requires 64-bit Linux.");
        if (nativeWindowId is not uint expectedWindowId || x11WindowInfo is not { } expectedInfo)
            throw new InvalidOperationException("The authenticated X11 application window is not ready.");
        if (input.IsPointerButtonDown || input.IsMiddleButtonDown)
            throw new InvalidOperationException("The independent X11 click requires a released pointer.");

        TestingObservation before = await ObserveX11Async(new TestingRequest(), attempt, token)
            .ConfigureAwait(false);
        if (before is not
            {
                Status: "ok",
                Window: { Host: "X11", KeyboardFocused: true } window,
                X11: { KeyboardFocused: true, Geometry: { } geometry,
                    PointerRootX: int pointerRootX, PointerRootY: int pointerRootY } x11
            } || x11.WindowId != expectedWindowId || window.Id != windowId ||
            geometry.WindowRootX != expectedInfo.WindowRootX || geometry.WindowRootY != expectedInfo.WindowRootY ||
            geometry.WindowWidth != expectedInfo.WindowWidth || geometry.WindowHeight != expectedInfo.WindowHeight ||
            geometry.DisplayWidth != expectedInfo.DisplayWidth || geometry.DisplayHeight != expectedInfo.DisplayHeight)
            throw new InvalidOperationException("The authenticated X11 window or pointer geometry changed before the peer check.");

        (int peerX, int peerY) = ChoosePeerOrigin(geometry, pointerRootX, pointerRootY);
        int peerRootX = peerX + PeerWidth / 2;
        int peerRootY = peerY + PeerHeight / 2;
        (int inputX, int inputY) = ToInputCoordinates(peerRootX, peerRootY,
            geometry.DisplayWidth, geometry.DisplayHeight);
        Update(attempt, step => step with
        {
            Phase = "map independent override-redirect X11 peer",
            ScreenHitX = peerRootX,
            ScreenHitY = peerRootY
        });

        nint display = XOpenDisplay(0);
        if (display == 0)
            throw new InvalidOperationException("UiPilot could not open the active X11 display for the independent peer.");

        nuint peerWindow = 0;
        try
        {
            int displayWidth = XDisplayWidth(display, XDefaultScreen(display));
            int displayHeight = XDisplayHeight(display, XDefaultScreen(display));
            if (displayWidth != geometry.DisplayWidth || displayHeight != geometry.DisplayHeight)
                throw new InvalidOperationException("The independent X11 connection does not match the authenticated display geometry.");

            nuint root = XDefaultRootWindow(display);
            if (XGetGeometry(display, expectedWindowId, out nuint applicationRoot, out _, out _,
                    out uint applicationWidth, out uint applicationHeight, out _, out _) == 0 ||
                applicationRoot != root || applicationWidth != geometry.WindowWidth ||
                applicationHeight != geometry.WindowHeight)
                throw new InvalidOperationException("The independent X11 connection cannot verify the authenticated application window.");

            peerWindow = XCreateSimpleWindow(display, root, peerX, peerY, PeerWidth, PeerHeight, 0, 0, 0);
            if (peerWindow == 0)
                throw new InvalidOperationException("X11 did not create the independent peer window.");

            var attributes = default(XSetWindowAttributes);
            attributes.OverrideRedirect = 1;
            if (XChangeWindowAttributes(display, peerWindow, OverrideRedirectMask, ref attributes) == 0)
                throw new InvalidOperationException("X11 could not make the peer independent of window-manager focus handling.");
            if (XSelectInput(display, peerWindow, PointerMotionMask | ButtonPressMask | ButtonReleaseMask) == 0)
                throw new InvalidOperationException("X11 could not select peer pointer events.");
            if (XMapRaised(display, peerWindow) == 0)
                throw new InvalidOperationException("X11 could not map the independent peer window.");
            XSync(display, 0);

            TestingObservation mapped = await ObserveX11Async(new TestingRequest(), attempt, token)
                .ConfigureAwait(false);
            if (mapped is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true } mappedWindow,
                    X11: { KeyboardFocused: true, Geometry: { } mappedGeometry } mappedX11
                } || mappedWindow.Id != windowId || mappedX11.WindowId != expectedWindowId ||
                mappedGeometry != geometry)
                throw new InvalidOperationException("Mapping the X11 peer changed the authenticated application window or its keyboard focus.");

            if (XQueryPointer(display, root, out _, out _, out _, out _, out _, out _,
                    out uint pointerMask) == 0 || (pointerMask & PointerButtonMask) != 0)
                throw new InvalidOperationException("A physical pointer button is held; the peer check will not move or join that drag.");

            DrainPeerEvents(display);
            Update(attempt, step => step with
            {
                Phase = "move the authenticated pointer to the independent X11 peer",
                X11Input = new GubbTestX11Input("peer-motion-pending", 0,
                    LinuxLeftButton, null, Array.Empty<GubbTestX11Event>())
            });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                input.Move(inputX, inputY);
            }

            long eventSequence = 0;
            XEvent motionEvent = await WaitForPeerEventAsync(display, peerWindow, MotionNotify,
                peerRootX, peerRootY, token).ConfigureAwait(false);
            if (!IsPointerOverPeer(display, root, peerWindow, peerRootX, peerRootY))
                throw new InvalidOperationException("The X11 peer received no matching pointer motion; no click was sent.");

            TestingObservation beforeClick = await ObserveX11Async(new TestingRequest(), attempt, token)
                .ConfigureAwait(false);
            if (beforeClick is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true } currentWindow,
                    X11: { KeyboardFocused: true, Geometry: { } currentGeometry } currentX11
                } || currentWindow.Id != windowId || currentX11.WindowId != expectedWindowId ||
                currentGeometry != geometry || !IsPointerOverPeer(display, root, peerWindow, peerRootX, peerRootY))
                throw new InvalidOperationException("The authenticated application or exact peer pointer target changed; no click was sent.");

            var observedEvents = new List<GubbTestX11Event>();
            var motion = new GubbTestX11Event(++eventSequence, "pointer-motion", checked((uint)peerWindow),
                MotionNotify, null, null, motionEvent.RootX, motionEvent.RootY, motionEvent.X, motionEvent.Y);
            Update(attempt, step => step with
            {
                X11Input = new GubbTestX11Input("peer-motion-confirmed", 0,
                    LinuxLeftButton, motion, observedEvents.ToArray()),
                Phase = clickPeer ? "click the confirmed independent X11 peer" : "leave the pointer over the independent X11 peer"
            });

            if (!clickPeer)
            {
                if (input.IsPointerButtonDown || input.IsMiddleButtonDown ||
                    !IsPointerOverPeer(display, root, peerWindow, peerRootX, peerRootY))
                    throw new InvalidOperationException("The independent X11 peer move ended with a pointer button held or a different pointer target.");

                Update(attempt, step => step with { Phase = "complete" });
                return;
            }

            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (!IsPointerOverPeer(display, root, peerWindow, peerRootX, peerRootY))
                    throw new InvalidOperationException("The owned X11 peer is no longer under the pointer; no click was sent.");
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }

            int receivedPresses = 0;
            int receivedReleases = 0;
            while (receivedPresses == 0 || receivedReleases == 0)
            {
                token.ThrowIfCancellationRequested();
                while (XPending(display) > 0)
                {
                    XNextEvent(display, out XEvent nativeEvent);
                    if (nativeEvent.Window != peerWindow)
                        continue;
                    if (nativeEvent.Type == ButtonPress)
                    {
                        if (receivedPresses != 0 || receivedReleases != 0)
                            throw new InvalidOperationException("The independent X11 peer received a left-button press out of order.");
                        VerifyPeerButtonEvent(nativeEvent, peerRootX, peerRootY);
                        receivedPresses++;
                        observedEvents.Add(new GubbTestX11Event(++eventSequence, "pointer-button",
                            checked((uint)peerWindow), nativeEvent.Detail, LinuxLeftButton, true,
                            nativeEvent.RootX, nativeEvent.RootY, nativeEvent.X, nativeEvent.Y));
                        UpdatePeerButtonReceipt(attempt, motion, observedEvents);
                    }
                    else if (nativeEvent.Type == ButtonRelease)
                    {
                        if (receivedPresses != 1 || receivedReleases != 0)
                            throw new InvalidOperationException("The independent X11 peer received a left-button release out of order.");
                        VerifyPeerButtonEvent(nativeEvent, peerRootX, peerRootY);
                        receivedReleases++;
                        observedEvents.Add(new GubbTestX11Event(++eventSequence, "pointer-button",
                            checked((uint)peerWindow), nativeEvent.Detail, LinuxLeftButton, false,
                            nativeEvent.RootX, nativeEvent.RootY, nativeEvent.X, nativeEvent.Y));
                        UpdatePeerButtonReceipt(attempt, motion, observedEvents);
                    }
                }
                if (receivedPresses > 1 || receivedReleases > 1 || receivedReleases > receivedPresses)
                    throw new InvalidOperationException("The independent X11 peer received an invalid left-button event sequence.");
                if (receivedPresses == 0 || receivedReleases == 0)
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }

            if (!IsPointerOverPeer(display, root, peerWindow, peerRootX, peerRootY))
                throw new InvalidOperationException("The pointer left the owned X11 peer before its click receipt was complete.");

            TestingObservation afterClick = await ObserveX11Async(new TestingRequest(), attempt, token)
                .ConfigureAwait(false);
            if (afterClick is not
                {
                    Status: "ok",
                    Window: { Host: "X11", KeyboardFocused: true } finalWindow,
                    X11: { KeyboardFocused: true, Geometry: { } finalGeometry } finalX11
                } || finalWindow.Id != windowId || finalX11.WindowId != expectedWindowId || finalGeometry != geometry)
                throw new InvalidOperationException("The peer click changed or obscured the authenticated application window.");

            Update(attempt, step => step with
            {
                X11Input = new GubbTestX11Input("confirmed", 0, LinuxLeftButton,
                    motion, observedEvents.ToArray()),
                Phase = "complete"
            });
        }
        finally
        {
            try
            {
                if (input.IsPointerButtonDown)
                {
                    lock (InputGate)
                    {
                        input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                    }
                }
            }
            finally
            {
                try
                {
                    if (peerWindow != 0)
                    {
                        XDestroyWindow(display, peerWindow);
                        XSync(display, 0);
                    }
                }
                finally
                {
                    XCloseDisplay(display);
                }
            }
        }
    }

    private static (int X, int Y) ChoosePeerOrigin(TestingX11Geometry geometry, int pointerX, int pointerY)
    {
        var candidates = new (int X, int Y)[]
        {
            (geometry.WindowRootX + geometry.WindowWidth + 8,
                geometry.WindowRootY + (geometry.WindowHeight - PeerHeight) / 2),
            (geometry.WindowRootX - PeerWidth - 8,
                geometry.WindowRootY + (geometry.WindowHeight - PeerHeight) / 2),
            (geometry.WindowRootX + (geometry.WindowWidth - PeerWidth) / 2,
                geometry.WindowRootY + geometry.WindowHeight + 8),
            (geometry.WindowRootX + (geometry.WindowWidth - PeerWidth) / 2,
                geometry.WindowRootY - PeerHeight - 8)
        };

        foreach ((int x, int y) in candidates)
        {
            if (x < 0 || y < 0 || x + PeerWidth > geometry.DisplayWidth ||
                y + PeerHeight > geometry.DisplayHeight)
                continue;
            if (x < geometry.WindowRootX + geometry.WindowWidth &&
                x + PeerWidth > geometry.WindowRootX &&
                y < geometry.WindowRootY + geometry.WindowHeight &&
                y + PeerHeight > geometry.WindowRootY)
                continue;
            if (pointerX == x + PeerWidth / 2 && pointerY == y + PeerHeight / 2)
                continue;
            return (x, y);
        }

        throw new InvalidOperationException("The X11 display has no safe peer position outside the authenticated application window.");
    }

    private static bool IsPointerOverPeer(nint display, nuint root, nuint peerWindow, int expectedX, int expectedY)
    {
        if (XQueryPointer(display, root, out nuint returnedRoot, out nuint child, out int rootX, out int rootY,
                out _, out _, out uint pointerMask) == 0)
            return false;
        return returnedRoot == root && child == peerWindow && rootX == expectedX && rootY == expectedY &&
            (pointerMask & PointerButtonMask) == 0;
    }

    private static void VerifyPeerButtonEvent(XEvent nativeEvent, int expectedRootX, int expectedRootY)
    {
        if (nativeEvent.Detail != X11LeftButton || nativeEvent.RootX != expectedRootX ||
            nativeEvent.RootY != expectedRootY || nativeEvent.X != PeerWidth / 2 ||
            nativeEvent.Y != PeerHeight / 2)
            throw new InvalidOperationException("The independent X11 peer did not receive the expected left-button position.");
    }

    private static async Task<XEvent> WaitForPeerEventAsync(nint display, nuint peerWindow, int eventType,
        int expectedRootX, int expectedRootY, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            while (XPending(display) > 0)
            {
                XNextEvent(display, out XEvent nativeEvent);
                if (nativeEvent.Type == eventType && nativeEvent.Window == peerWindow)
                {
                    if (nativeEvent.RootX != expectedRootX || nativeEvent.RootY != expectedRootY ||
                        nativeEvent.X != PeerWidth / 2 || nativeEvent.Y != PeerHeight / 2)
                        throw new InvalidOperationException("The independent X11 peer received pointer motion at a different position.");
                    return nativeEvent;
                }
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static void DrainPeerEvents(nint display)
    {
        while (XPending(display) > 0)
            XNextEvent(display, out _);
    }

    private void UpdatePeerButtonReceipt(ActionAttempt attempt,
        GubbTestX11Event motion, IReadOnlyList<GubbTestX11Event> events) =>
        Update(attempt, step => step with
        {
            X11Input = new GubbTestX11Input("peer-button-events-pending", 0,
                LinuxLeftButton, motion, events.ToArray())
        });

    [StructLayout(LayoutKind.Explicit, Size = 112)]
    private struct XSetWindowAttributes
    {
        [FieldOffset(88)]
        internal int OverrideRedirect;
    }

    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct XEvent
    {
        [FieldOffset(0)]
        internal int Type;

        [FieldOffset(32)]
        internal nuint Window;

        [FieldOffset(64)]
        internal int X;

        [FieldOffset(68)]
        internal int Y;

        [FieldOffset(72)]
        internal int RootX;

        [FieldOffset(76)]
        internal int RootY;

        [FieldOffset(84)]
        internal uint Detail;
    }

    [DllImport("libX11.so.6", EntryPoint = "XOpenDisplay")]
    private static extern nint XOpenDisplay(nint displayName);

    [DllImport("libX11.so.6", EntryPoint = "XDefaultScreen")]
    private static extern int XDefaultScreen(nint display);

    [DllImport("libX11.so.6", EntryPoint = "XDefaultRootWindow")]
    private static extern nuint XDefaultRootWindow(nint display);

    [DllImport("libX11.so.6", EntryPoint = "XDisplayWidth")]
    private static extern int XDisplayWidth(nint display, int screenNumber);

    [DllImport("libX11.so.6", EntryPoint = "XDisplayHeight")]
    private static extern int XDisplayHeight(nint display, int screenNumber);

    [DllImport("libX11.so.6", EntryPoint = "XCreateSimpleWindow")]
    private static extern nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y,
        uint width, uint height, uint borderWidth, nuint border, nuint background);

    [DllImport("libX11.so.6", EntryPoint = "XGetGeometry")]
    private static extern int XGetGeometry(nint display, nuint drawable, out nuint rootReturn,
        out int x, out int y, out uint width, out uint height, out uint borderWidth, out uint depth);

    [DllImport("libX11.so.6", EntryPoint = "XChangeWindowAttributes")]
    private static extern int XChangeWindowAttributes(nint display, nuint window, nuint valueMask,
        ref XSetWindowAttributes attributes);

    [DllImport("libX11.so.6", EntryPoint = "XSelectInput")]
    private static extern int XSelectInput(nint display, nuint window, nint eventMask);

    [DllImport("libX11.so.6", EntryPoint = "XMapRaised")]
    private static extern int XMapRaised(nint display, nuint window);

    [DllImport("libX11.so.6", EntryPoint = "XQueryPointer")]
    private static extern int XQueryPointer(nint display, nuint window, out nuint rootReturn,
        out nuint childReturn, out int rootX, out int rootY, out int windowX, out int windowY,
        out uint maskReturn);

    [DllImport("libX11.so.6", EntryPoint = "XPending")]
    private static extern int XPending(nint display);

    [DllImport("libX11.so.6", EntryPoint = "XNextEvent")]
    private static extern int XNextEvent(nint display, out XEvent eventReturn);

    [DllImport("libX11.so.6", EntryPoint = "XSync")]
    private static extern int XSync(nint display, int discard);

    [DllImport("libX11.so.6", EntryPoint = "XDestroyWindow")]
    private static extern int XDestroyWindow(nint display, nuint window);

    [DllImport("libX11.so.6", EntryPoint = "XCloseDisplay")]
    private static extern int XCloseDisplay(nint display);
}
