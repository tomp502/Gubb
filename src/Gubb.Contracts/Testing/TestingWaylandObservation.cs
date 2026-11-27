namespace Gubb.Testing.Protocol;

internal sealed record TestingWaylandObservation(string Marker, string RequestedTitle, long TitleRevision,
    uint SurfaceId, TestingWaylandGeometry Geometry, bool PointerEntered, bool KeyboardEntered,
    long InputSequence, TestingWaylandInputBatch? Input)
{
    public TestingWaylandCtrlFKeymap? CtrlFKeymap { get; init; }
    public TestingWaylandLatinABKeymap? LatinABKeymap { get; init; }
    public TestingWaylandTextAreaEditKeymap? TextAreaEditKeymap { get; init; }
}

// Private test evidence for the one WSLg Ctrl+F proof. Values come from the compositor's xkb keymap.
internal readonly record struct TestingWaylandCtrlFKeymap(uint ControlCode, uint ControlKeysym,
    uint FCode, uint FKeysym, bool ModifiersClear);

// Private test evidence for the WSLg TextArea proof. Codes are Linux input codes; keysyms come from compositor xkb state.
internal readonly record struct TestingWaylandLatinABKeymap(uint ACode, uint AKeysym, uint BCode, uint BKeysym,
    bool ModifiersClear);

// Private test evidence for one focused TextArea selection, replacement and undo sequence.
internal readonly record struct TestingWaylandTextAreaEditKeymap(uint ShiftCode, uint ShiftKeysym,
    uint HomeCode, uint HomeKeysym, uint XCode, uint XKeysym, uint ControlCode, uint ControlKeysym,
    uint ZCode, uint ZKeysym, bool ModifiersClear);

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
