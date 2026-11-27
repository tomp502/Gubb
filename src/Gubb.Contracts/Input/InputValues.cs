namespace Gubb.Hosting
{

internal enum UiKeyModifiers { None = 0, Shift = 1, Control = 2, Alt = 4, Super = 8 }
internal enum UiMenuPointerEvent { Move, Leave, Press, Release }
internal readonly record struct UiNativeInputFacts(bool HostAlive, bool Active, bool KeyboardFocused,
    bool NativeGestureActive, bool NativeInputBlocked);

}

namespace Gubb.Ui
{
internal enum MenuKeyInput { Other, Space, Escape, Up, Down, Left, Right, Enter, Tab }
internal enum MenuPointerButtonKind { Left, Right, Other }
internal readonly record struct MenuPointerButton(MenuPointerButtonKind Kind, uint Identity = 0);
}

namespace Gubb.Controls
{
internal enum EditorKey { Left, Right, Up, Down, PageUp, PageDown, Home, End, Backspace, Delete, Enter, Escape, F2, Tab, SelectAll, Copy, Cut, Paste, Undo, Redo }
}
