namespace Gubb.UiPilot.Protocol;

internal sealed record TestingX11Observation(string Marker, string RequestedTitle, long TitleRevision,
    uint WindowId, TestingX11Geometry Geometry, bool PointerInside, bool KeyboardFocused,
    long InputSequence, TestingX11InputBatch? Input, TestingX11KeyboardState? Keyboard = null)
{
    public int? PointerRootX { get; init; }
    public int? PointerRootY { get; init; }
    public TestingX11FrameChrome? FrameChrome { get; init; }
}

internal sealed record TestingX11FrameChrome(bool Maximised, int CaptionPolicy, int CaptionLayout,
    long LayoutRevision, double SurfaceWidth, double SurfaceHeight, double Border, double TitleHeight,
    double? PointerX, double? PointerY, int FrameButton, TestingX11FrameButtonBounds[] Buttons,
    int PressedButton);

internal readonly record struct TestingX11FrameButtonBounds(int Button, double Left, double Top,
    double Width, double Height);

internal readonly record struct TestingX11Geometry(int WindowRootX, int WindowRootY, int WindowWidth,
    int WindowHeight, int DisplayWidth, int DisplayHeight);

internal sealed record TestingX11InputBatch(string Status, long OldestRetainedSequence,
    TestingX11InputReceipt[] Receipts);

internal readonly record struct TestingX11InputReceipt(long Sequence, string Kind, uint WindowId,
    long TitleRevision, uint? Time, uint? NativeCode, uint? InputCode, bool? Down,
    int? RootX, int? RootY, int? WindowX, int? WindowY);

internal sealed record TestingX11KeyboardState(bool Shift, bool Control, bool Alt, bool Super,
    bool LevelThree, bool CapsLock, bool NumLock, bool ScrollLock, TestingX11KeyMapping[] Keys);

internal readonly record struct TestingX11KeyMapping(uint InputCode, uint NativeCode, uint Keysym,
    string Text, uint ShiftedKeysym, string ShiftedText);
