namespace Gubb.UiPilot;

/// <summary>Actual X11 input events observed after this action inserted a Linux input event.</summary>
internal sealed record GubbTestX11Input(string Status, long AfterSequence, uint InputCode,
    GubbTestX11Event? TargetMotion, IReadOnlyList<GubbTestX11Event> Events);

/// <summary>An input event reported by the X11 server, with both window-local and root coordinates.</summary>
internal sealed record GubbTestX11Event(long Sequence, string Kind, uint WindowId, uint? NativeCode,
    uint? InputCode, bool? Down, int? RootX, int? RootY, int? WindowX, int? WindowY);

/// <summary>The X11 window and display geometry and focus state observed for a Linux run.</summary>
internal sealed record GubbTestX11WindowInfo(uint WindowId, int WindowRootX, int WindowRootY,
    int WindowWidth, int WindowHeight, int DisplayWidth, int DisplayHeight,
    bool KeyboardFocused, bool PointerInside, long InputSequence);
