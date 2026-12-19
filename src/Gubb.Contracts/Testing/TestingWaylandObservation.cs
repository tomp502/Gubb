namespace Gubb.UiPilot.Protocol;

internal sealed record TestingWaylandObservation(string Marker, string RequestedTitle, long TitleRevision,
    uint SurfaceId, TestingWaylandGeometry Geometry, bool PointerEntered, bool KeyboardEntered,
    long InputSequence, TestingWaylandInputBatch? Input, TestingWaylandKeyboardState? Keyboard = null)
{
    public TestingWaylandFrameChrome? FrameChrome { get; init; }
}

// Wayland has no HWND or Win32 non-client hit code. These values describe the current Gubb-drawn
// frame and the hit selected by the Wayland host for the actual surface-local pointer position.
internal sealed record TestingWaylandFrameChrome(bool Maximised, int CaptionPolicy, int CaptionLayout,
    long LayoutRevision, double SurfaceWidth, double SurfaceHeight, double Border, double TitleHeight,
    double? PointerX, double? PointerY, int FrameButton, TestingWaylandFrameButtonBounds[] Buttons,
    uint ResizeEdge, bool IsTitleArea, int PressedButton, bool PressedLayoutCurrent, bool ResizeGestureActive);

internal readonly record struct TestingWaylandFrameButtonBounds(int Button, double Left, double Top,
    double Width, double Height);

internal sealed record TestingWaylandKeyboardState(bool Shift, bool Control, bool Alt, bool Super,
    bool LevelThree, bool CapsLock, bool NumLock, bool ScrollLock, TestingWaylandKeyMapping[] Keys)
{
    public bool SafeAltF4 { get; init; }
}

internal readonly record struct TestingWaylandKeyMapping(uint Code, uint Keysym, string Text,
    uint ShiftedKeysym, string ShiftedText);

// Content describes the actual native area; Viewport locates the app clip inside it. Values are surface-local logical units.
internal readonly record struct TestingWaylandGeometry(long ConfigureGeneration, int SurfaceWidth, int SurfaceHeight,
    int BufferScale, double ContentX, double ContentY, double ContentWidth, double ContentHeight,
    double? ViewportWidth, double? ViewportHeight, double ViewportX = 0, double ViewportY = 0);

internal sealed record TestingWaylandInputBatch(string Status, long OldestRetainedSequence, TestingWaylandInputReceipt[] Receipts);

// FixedX/Y are raw wl_fixed units. Code is a key/button code or the numeric wl_pointer.axis value.
internal readonly record struct TestingWaylandInputReceipt(long Sequence, string Kind, uint SurfaceId, long TitleRevision,
    uint? Serial, uint? Time, uint? Code, bool? Down, int? FixedX, int? FixedY,
    double? ContentX, double? ContentY, bool? InsideNativeContent, bool? InsideViewport, TestingWaylandGeometry Geometry,
    int? Value = null);
