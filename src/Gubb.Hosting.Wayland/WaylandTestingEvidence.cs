using Gubb.UiPilot.Protocol;
using Gubb.Platform.Wayland;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Hosting.Wayland;

internal sealed partial class WaylandNativeContext
{
    private WaylandNativeWindow? testingWindow;

    internal void AttachTestingWindow(WaylandNativeWindow window) => testingWindow = window;
}

internal sealed unsafe partial class WaylandNativeWindow : IUiTestingWaylandWindow
{
    private WaylandTestingEvidence? testingEvidence;

    internal WaylandTestingEvidence? ActiveTestingEvidence =>
        !destroyed && window.IsOpen && testingEvidence is { IsActive: true } ? testingEvidence : null;
    uint? IUiTestingWaylandWindow.TestingSurfaceId => !destroyed ? testingEvidence?.SurfaceId : null;
    long IUiTestingWaylandWindow.TestingInputSequence => !destroyed ? testingEvidence?.InputSequence ?? 0 : 0;
    (double X, double Y)? IUiTestingWaylandWindow.TestingPointerContentPosition =>
        !destroyed && PointerHitsContent ? (ContentX, ContentY) : null;
    TestingWaylandInputBatch? IUiTestingWaylandWindow.ReadRecentTestingInputReceipts() =>
        !destroyed ? testingEvidence?.ReadRecentInputReceipts() : null;

    void IUiTestingWaylandWindow.StartTestingObservation(string marker, CancellationToken token)
    {
        if (destroyed || surface == 0 || toplevel == 0 || window.OrdinaryWindow is null)
            throw new InvalidOperationException("Wayland testing requires a live ordinary toplevel.");

        uint surfaceId = wl_proxy_get_id(surface);
        SetTitle(marker);
        testingEvidence = new WaylandTestingEvidence(this, surfaceId, marker, token);
        context.AttachTestingWindow(this);
    }

    internal void StartOwnedTestingObservation(string title, CancellationToken token)
    {
        if (destroyed || surface == 0 || toplevel == 0 || window.CreationOptions.Owner is null)
            throw new InvalidOperationException("Owned Wayland testing requires a live child toplevel.");

        uint surfaceId = wl_proxy_get_id(surface);
        if (surfaceId == 0)
            throw new InvalidOperationException("The owned Wayland surface has no protocol identity.");

        testingEvidence = new WaylandTestingEvidence(this, surfaceId, title, token);
    }

    TestingWaylandObservation? IUiTestingWaylandWindow.ObserveTestingWayland(long? afterInputSequence, bool includeKeyboard) =>
        ActiveTestingEvidence?.Observe(afterInputSequence, includeKeyboard);

    internal TestingWaylandGeometry ReadTestingGeometry()
    {
        UiGeometrySnapshot? cached = window.OrdinaryWindow?.CachedTestingGeometry;
        double viewportX = window.OrdinaryWindow?.StatusBarLeftInset ?? 0;
        double viewportY = window.OrdinaryWindow?.StatusBarTopInset ?? 0;
        bool clipCurrent = cached is not null && cached.Public.Scale == scale &&
            cached.PixelWidth == (long)width * scale && cached.PixelHeight == (long)height * scale &&
            cached.ContentOffsetX == contentArea.X + (window.OrdinaryWindow?.StatusBarLeftInset ?? 0) &&
            cached.ContentOffsetY == contentArea.Y + viewportY;
        return new(configureGeneration, width, height, scale, contentArea.X, contentArea.Y, contentArea.Width,
            contentArea.Height, clipCurrent ? cached!.Public.ContentBounds.Width : null,
            clipCurrent ? cached!.Public.ContentBounds.Height : null, ViewportX: viewportX, ViewportY: viewportY);
    }
}

internal sealed class WaylandTestingEvidence(WaylandNativeWindow window, uint surfaceId, string marker,
    CancellationToken token)
{
    private const int Capacity = 64;
    private readonly TestingWaylandInputReceipt[] receipts = new TestingWaylandInputReceipt[Capacity];
    private long sequence, titleRevision;
    private string? changedTitle;
    private bool pointerEntered, keyboardEntered;
    private int fixedX, fixedY;

    internal bool IsActive => !token.IsCancellationRequested;
    internal CancellationToken Token => token;
    internal uint SurfaceId => surfaceId;
    internal long InputSequence => sequence;
    internal TestingWaylandInputBatch ReadRecentInputReceipts() => ReadAfter(Math.Max(0, sequence - Capacity));

    internal void TitleChanged(string title)
    {
        if (string.Equals(title, changedTitle ?? marker, StringComparison.Ordinal)) return;
        changedTitle = title;
        titleRevision++;
    }

    internal void PointerEnter(nint surface, uint serial, int x, int y)
    {
        pointerEntered = window.Surface == surface;
        if (!pointerEntered) return;
        fixedX = x;
        fixedY = y;
        Record("pointer-enter", serial: serial, x: x, y: y);
    }

    internal void PointerLeave(nint surface, uint serial)
    {
        if (window.Surface != surface) return;
        LosePointer();
        Record("pointer-leave", serial: serial);
    }

    internal void LosePointer() => pointerEntered = false;

    internal void PointerMotion(WaylandNativeWindow? target, uint time, int x, int y)
    {
        if (!pointerEntered || !ReferenceEquals(window, target)) return;
        fixedX = x;
        fixedY = y;
        Record("pointer-motion", time: time, x: x, y: y);
    }

    internal void PointerButton(WaylandNativeWindow target, uint serial, uint time, uint button, uint state)
    {
        if (!pointerEntered || !ReferenceEquals(window, target) || state > 1) return;
        // The button event carries the position of the preceding enter or motion implicitly.
        Record("pointer-button", serial, time, button, state == 1, fixedX, fixedY);
    }

    internal void PointerAxis(WaylandNativeWindow? target, uint time, uint axis, int value)
    {
        if (!pointerEntered || !ReferenceEquals(window, target)) return;
        Record("pointer-axis", time: time, code: axis, x: fixedX, y: fixedY, value: value);
    }

    internal void KeyboardEnter(nint surface, uint serial)
    {
        keyboardEntered = window.Surface == surface;
        if (keyboardEntered) Record("keyboard-enter", serial: serial);
    }

    internal void KeyboardLeave(nint surface, uint serial)
    {
        if (window.Surface != surface) return;
        LoseKeyboard();
        Record("keyboard-leave", serial: serial);
    }

    internal void LoseKeyboard() => keyboardEntered = false;

    internal void KeyboardKey(WaylandNativeWindow target, uint serial, uint time, uint key, uint state)
    {
        if (!keyboardEntered || !ReferenceEquals(window, target) || state > 1) return;
        Record("keyboard-key", serial, time, key, state == 1);
    }

    internal TestingWaylandObservation Observe(long? afterInputSequence, bool includeKeyboard)
    {
        return new TestingWaylandObservation(marker, changedTitle ?? marker, titleRevision,
            surfaceId, window.ReadTestingGeometry(), pointerEntered, keyboardEntered, sequence,
            afterInputSequence is { } after ? ReadAfter(after) : null,
            includeKeyboard ? ReadKeyboard(window.Context.Keymap) : null)
        {
            FrameChrome = window.ReadTestingFrameChrome(pointerEntered ? fixedX / 256d : null,
                pointerEntered ? fixedY / 256d : null)
        };
    }

    private static TestingWaylandKeyboardState ReadKeyboard(WaylandKeymap keymap)
    {
        var keys = keymap.TestingMappings()
            .Select(mapping => new TestingWaylandKeyMapping(mapping.Code, mapping.Keysym, mapping.Text,
                mapping.ShiftedKeysym, mapping.ShiftedText))
            .ToArray();
        return new TestingWaylandKeyboardState(keymap.HasShiftModifier, keymap.HasControlModifier,
            keymap.HasAltModifier, keymap.HasSuperModifier, keymap.HasLevelThreeModifier,
            keymap.CapsLockLocked, keymap.NumLockLocked, keymap.ScrollLockLocked, keys);
    }

    private TestingWaylandInputBatch ReadAfter(long after)
    {
        long oldest = Math.Max(1, sequence - Capacity + 1);
        if (after > sequence) return new("stale", oldest, []);
        if (after < oldest - 1) return new("overflow", oldest, []);
        if (after == sequence) return new("ok", oldest, []);

        var result = new TestingWaylandInputReceipt[(int)(sequence - after)];
        for (int i = 0; i < result.Length; i++)
            result[i] = receipts[(after + i) % Capacity];
        return new("ok", oldest, result);
    }

    private void Record(string kind, uint? serial = null, uint? time = null, uint? code = null,
        bool? down = null, int? x = null, int? y = null, int? value = null)
    {
        TestingWaylandGeometry geometry = window.ReadTestingGeometry();
        double? contentX = x is int fixedX ? fixedX / 256d - geometry.ContentX : null;
        double? contentY = y is int fixedY ? fixedY / 256d - geometry.ContentY : null;
        bool? insideContent = contentX is double cx && contentY is double cy
            ? cx >= 0 && cx < geometry.ContentWidth && cy >= 0 && cy < geometry.ContentHeight
            : null;
        bool? insideViewport = insideContent == true && contentX is double viewportContentX &&
            contentY is double viewportContentY && geometry.ViewportWidth is double viewportWidth &&
            geometry.ViewportHeight is double viewportHeight
            ? viewportContentX >= geometry.ViewportX && viewportContentY >= geometry.ViewportY &&
                viewportContentX < geometry.ViewportX + viewportWidth && viewportContentY < geometry.ViewportY + viewportHeight
            : null;
        var receipt = new TestingWaylandInputReceipt(++sequence, kind, surfaceId, titleRevision, serial, time,
            code, down, x, y, contentX, contentY, insideContent, insideViewport, geometry, value);
        receipts[(sequence - 1) % Capacity] = receipt;
    }
}
