using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Platform.X11;
using System.Collections.Generic;
using Gubb.UiPilot.Protocol;
using Gubb.Shortcuts;
using Gubb.Ui;
namespace Gubb.Hosting.X11;

internal sealed class X11NativeWindow : IUiNativeWindow, IUiNativeClipboard, IUiTestingX11Window
{
    // A change of grab can generate a crossing without the pointer moving.
    private const byte NotifyGrab = 1;
    private const byte NotifyUngrab = 2;
    private const uint EscapeKeysym = 0xff1b;
    private const uint BackTabKeysym = 0xfe20;
    private const uint F10Keysym = 0xffc7;
    private const uint MenuKeysym = 0xff67;
    private readonly X11NativeContext _context;
    private readonly IUiNativeWindowClient _client;
    private readonly WindowPostQueue _posts;
    private uint _window, _titleAtom, _utf8String, _wmClass, _netWmIcon;
    private uint _netWmState, _netWmMaximisedVertical, _netWmMaximisedHorizontal, _wmState;
    private (int Width, int Height)? _minimumSizeHints;
    private int _width, _height;
    private bool _mapped, _destroyed, _dirty = true, _active;
    private bool _continuousRendering;
    private long _nextPaintAt;
    private readonly bool _clientFrame;
    private bool _maximised, _minimised, _pointerInside, _contentGesture;
    private bool _routedContentPress;
    private double _pointerX, _pointerY;
    private int _pressedButton;
    private long _pressedLayoutGeneration;
    private int _rootX, _rootY;
    private double _pressRootX, _pressRootY;
    private bool _frameGesture;
    private bool _spaceToText;
    private string? _testingMarker;
    private string _nativeTitle;
    private CancellationToken _testingToken;
    private long _titleRevision;
    private readonly List<TestingX11InputReceipt> _receipts = [];
    private readonly HashSet<byte> _heldKeys = [];
    private uint _inputSequence;

    internal X11NativeWindow(X11NativeContext context, IUiNativeWindowClient client)
    {
        _context = context;
        _client = client;
        _nativeTitle = client.Title;
        _clientFrame = client.CreationOptions.Frame == UiFrameMode.GubbDrawn;
        int border = _clientFrame ? UiFrameChromeLayout.DrawnFrameBorder : 0;
        int titleHeight = _clientFrame ? checked((int)UiFrameChromeLayout.TitleHeight(client.CreationOptions)) : 0;
        _width = checked((int)Math.Ceiling(client.CreationOptions.Width)) + border * 2;
        _height = checked((int)Math.Ceiling(client.CreationOptions.Height)) + titleHeight + border;
        _posts = new WindowPostQueue(context.Wake);
    }

    internal uint WindowId => _window;
    internal IUiNativeWindowClient Client => _client;
    public WindowPostQueue Posts => _posts;
    public UiNativeTarget Target => new(UiNativeTargetKind.X11, _context.Connection, (nint)_window,
        NativeVisual: _context.Screen.RootVisual, NativeScreen: _context.ScreenNumber);
    public string DiagnosticPlatform => "X11";
    public string DiagnosticFrameStatus => _client.CreationOptions.Frame switch
    {
        UiFrameMode.Native => "Native",
        UiFrameMode.GubbDrawn => "Gubb-drawn",
        UiFrameMode.Frameless => "Frameless",
        _ => _client.CreationOptions.Frame.ToString()
    };
    public string DiagnosticResizeStatus => "live";
    public bool SupportsRoundedFrameCorners => false;
    public double ResolveFrameCornerRadius(double radius) => 0;
    public UiNativeInputFacts ReadInputFacts() => new(!_destroyed && _window != 0, _active, _active,
        _frameGesture, _frameGesture || _contentGesture);
    ClipboardWriteResult IUiNativeClipboard.WriteClipboardText(string text) => _context.Clipboard.WriteClipboardText(text);
    void IUiNativeClipboard.ReadClipboardText(Action<ClipboardReadResult> completed) => _context.Clipboard.ReadClipboardText(completed);
    void IUiNativeClipboard.CancelClipboardRead(Action<ClipboardReadResult> completed) => _context.Clipboard.CancelClipboardRead(completed);

    internal void Create()
    {
        _window = Xcb.CreateWindow(_context.Connection, _context.Screen, checked((ushort)_width), checked((ushort)_height));
        _titleAtom = Xcb.InternAtom(_context.Connection, "_NET_WM_NAME");
        _utf8String = Xcb.InternAtom(_context.Connection, "UTF8_STRING");
        _wmClass = Xcb.InternAtom(_context.Connection, "WM_CLASS");
        _netWmIcon = Xcb.InternAtom(_context.Connection, "_NET_WM_ICON");
        _netWmState = Xcb.InternAtom(_context.Connection, "_NET_WM_STATE");
        _netWmMaximisedVertical = Xcb.InternAtom(_context.Connection, "_NET_WM_STATE_MAXIMIZED_VERT");
        _netWmMaximisedHorizontal = Xcb.InternAtom(_context.Connection, "_NET_WM_STATE_MAXIMIZED_HORZ");
        _wmState = Xcb.InternAtom(_context.Connection, "WM_STATE");
        Xcb.SetTitle(_context.Connection, _window, _titleAtom, _utf8String, _client.Title);
        Xcb.SetWindowClass(_context.Connection, _window, _wmClass, "gubb", "Gubb");
        if (_client.CreationOptions.DecodedIcon is { } icon)
            Xcb.SetWindowIcon(_context.Connection, _window, _netWmIcon, icon.Width, icon.Height, icon.RgbaPixels);
        Xcb.SetDeleteProtocol(_context.Connection, _window, _context.WmProtocols, _context.WmDeleteWindow);
        if (_client.CreationOptions.Frame != UiFrameMode.Native) Xcb.SetDecorations(_context.Connection, _window, false);
        if (_client.CreationOptions.Owner is { } owner && _context.FindWindow(owner) is { } ownerWindow)
            Xcb.SetTransientFor(_context.Connection, _window, ownerWindow.WindowId);
        UpdateMinimumSizeHints();
    }

    public UiGeometrySnapshot? ReadGeometry()
    {
        if (_destroyed || _width <= 0 || _height <= 0) return null;
        int border = FrameBorder;
        int titleHeight = FrameTitleHeight;
        int contentWidth = Math.Max(0, _width - border * 2);
        int contentHeight = Math.Max(0, _height - titleHeight - border);
        UiFrameSnapshot? frame = _clientFrame
            ? new(UiNativeTargetKind.X11, _client.Title, _active, _maximised, FrameButton,
                _pressedButton, border, titleHeight, CaptionPolicy: _client.CreationOptions.CaptionPolicy,
                CaptionLayout: _client.OrdinaryWindow?.EffectiveCaptionLayout ?? CaptionLayout.Ordinary)
            : null;
        var geometry = new UiGeometrySnapshot(new WindowGeometry(new(0, 0, contentWidth, contentHeight), 1),
            (uint)_width, (uint)_height, border, titleHeight, frame, (uint)contentWidth, (uint)contentHeight);
        _client.ObserveNativeGeometry(geometry);
        return geometry;
    }

    public void SetTitle(string title)
    {
        if (_window == 0 || _destroyed) return;
        if (string.Equals(_nativeTitle, title, StringComparison.Ordinal)) return;
        Xcb.SetTitle(_context.Connection, _window, _titleAtom, _utf8String, title);
        _nativeTitle = title;
        _titleRevision++;
    }
    public void Show()
    {
        if (_window == 0 || _destroyed) throw new ObjectDisposedException(nameof(X11NativeWindow));
        if (_mapped) return;
        Xcb.Map(_context.Connection, _window);
        _mapped = true;
    }
    public void Invalidate()
    {
        _dirty = true;
        _nextPaintAt = 0;
    }
    public void CaptionLayoutChanged(long generation)
    {
        _pressedButton = 0;
        _frameGesture = false;
        _dirty = true;
    }
    public void SetContinuousRendering(bool enabled)
    {
        _continuousRendering = enabled;
        if (enabled)
        {
            _dirty = true;
            _nextPaintAt = Environment.TickCount64;
        }
        else _nextPaintAt = 0;
        _context.Wake();
    }
    public void SetMenuPointerCapture(bool required)
    {
        if (required)
        {
            Xcb.GrabPointer(_context.Connection, _window);
        }
        else
        {
            Xcb.UngrabPointer(_context.Connection);
        }
    }

    public void EndMenuNativeOwnership() => SetMenuPointerCapture(false);

    public void ReleaseContentPointerCapture() => Xcb.UngrabPointer(_context.Connection);
    public void CaptureCallbackError(Exception error) => _client.CaptureNativeFailure(error);
    public void PrepareWindowMinimumContentSizeChange() => UpdateMinimumSizeHints();
    internal void RunPosted() => _posts.RunBatch(_client.RunPosted);
    internal void AcknowledgePostWake() => _posts.AcknowledgeWake(static () => { });

    internal UiPaintOutcome Paint()
    {
        long now = Environment.TickCount64;
        if (_destroyed || !_mapped || !_dirty || _width <= 0 || _height <= 0 ||
            now < _nextPaintAt) return UiPaintOutcome.Skipped;
        _dirty = false;
        UiPaintOutcome outcome = _client.Paint();
        if (_continuousRendering && outcome != UiPaintOutcome.Terminal)
        {
            _dirty = true;
            _nextPaintAt = Environment.TickCount64 + 16;
        }
        else if (outcome == UiPaintOutcome.Retry)
        {
            _dirty = true;
            _nextPaintAt = Environment.TickCount64 + 16;
        }
        return outcome;
    }

    internal int Timeout(long now)
    {
        if (_destroyed || !_mapped || !_dirty) return -1;
        return Math.Clamp((int)(_nextPaintAt - now), 0, 16);
    }

    public void Destroy()
    {
        if (_destroyed) return;
        _posts.Stop();
        if (_window != 0)
        {
            // DestroyWindow releases this window's grab. Ungrabbing here could cancel a sibling's capture.
            Xcb.Destroy(_context.Connection, _window);
            _window = 0;
        }
        _destroyed = true;
        _context.RemoveWindow(this);
    }

    internal void ProcessEvent(byte response, nint data)
    {
        switch (response)
        {
            case 2: HandleKey((byte)Marshal.ReadByte(data, 1), true, unchecked((uint)Marshal.ReadInt32(data, 4))); break;
            case 3: HandleKey((byte)Marshal.ReadByte(data, 1), false, unchecked((uint)Marshal.ReadInt32(data, 4))); break;
            case 4: HandleButtonPress(data); break;
            case 5: HandleButtonRelease(data); break;
            case 6: HandlePointerMove(data); break;
            case 7:
            case 8:
                HandlePointerCrossing(data, entered: response == 7);
                break;
            case 9: SetFocus(true); break;
            case 10: SetFocus(false); break;
            case 12: _dirty = true; break;
            case 18: HandleUnmapped(); break;
            case 19: HandleMapped(); break;
            case 28: HandlePropertyChanged(data); break;
            case 22: HandleConfigure(data); break;
            case 33: HandleClientMessage(data); break;
        }
    }

    public void StartTestingObservation(string marker, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(marker);
        _testingMarker = marker;
        _testingToken = token;
        SetTitle(marker);
        _titleRevision = 0;
        _receipts.Clear();
        _inputSequence = 0;
    }

    public TestingX11Observation? ObserveTestingX11(long? afterInputSequence, bool includeKeyboard)
    {
        if (_testingMarker is not { } marker || _testingToken.IsCancellationRequested || _destroyed || _window == 0) return null;
        Xcb.PointerSnapshot pointer = Xcb.QueryPointer(_context.Connection, _window);
        if (pointer.SameScreen)
        {
            _rootX = pointer.RootX - pointer.WindowX;
            _rootY = pointer.RootY - pointer.WindowY;
        }
        bool pointerInside = pointer.SameScreen && pointer.WindowX >= 0 && pointer.WindowY >= 0 &&
            pointer.WindowX < _width && pointer.WindowY < _height;
        TestingX11InputBatch? input = CreateInputBatch(afterInputSequence);
        var result = new TestingX11Observation(marker, _nativeTitle, _titleRevision, _window,
            new TestingX11Geometry(_rootX, _rootY, _width, _height, _context.Screen.WidthInPixels,
                _context.Screen.HeightInPixels), pointerInside, _active, _inputSequence, input,
            includeKeyboard ? ReadKeyboardState() : null);
        TestingX11FrameChrome? frameChrome = null;
        if (_clientFrame)
        {
            CaptionLayout captionLayout = EffectiveCaptionLayout;
            double border = FrameBorder;
            double titleHeight = FrameTitleHeight;
            TestingX11FrameButtonBounds[] buttons = new[] { 1, 2, 3 }
                .Where(button => UiFrameChromeLayout.IsButtonPresent(button, _client.CreationOptions.CaptionPolicy))
                .Select(button =>
                {
                    LogicalBounds bounds = UiFrameChromeLayout.ButtonBounds(button, _width, border,
                        titleHeight, captionLayout);
                    return new TestingX11FrameButtonBounds(button, bounds.X, bounds.Y, bounds.Width, bounds.Height);
                })
                .ToArray();
            frameChrome = new TestingX11FrameChrome(_maximised, (int)_client.CreationOptions.CaptionPolicy,
                (int)captionLayout, _client.OrdinaryWindow?.CaptionLayoutGeneration ?? 0, _width, _height,
                border, titleHeight, pointer.SameScreen ? pointer.WindowX : null,
                pointer.SameScreen ? pointer.WindowY : null, FrameButton, buttons, _pressedButton);
        }

        return result with
        {
            PointerRootX = pointer.SameScreen ? pointer.RootX : null,
            PointerRootY = pointer.SameScreen ? pointer.RootY : null,
            FrameChrome = frameChrome
        };
    }

    private TestingX11InputBatch? CreateInputBatch(long? afterInputSequence)
    {
        if (afterInputSequence is not long after) return null;
        long oldest = _receipts.Count == 0 ? _inputSequence + 1 : _receipts[0].Sequence;
        string status = after < oldest - 1 ? "stale" : after > _inputSequence ? "invalid" : "ok";
        TestingX11InputReceipt[] receipts = status == "ok"
            ? _receipts.Where(receipt => receipt.Sequence > after).ToArray()
            : [];
        return new TestingX11InputBatch(status, oldest, receipts);
    }

    private TestingX11KeyboardState ReadKeyboardState() => new(_context.Keymap.Shift,
        _context.Keymap.Control, _context.Keymap.Alt, _context.Keymap.Super, _context.Keymap.LevelThree,
        _context.Keymap.CapsLock, _context.Keymap.NumLock, _context.Keymap.ScrollLock,
        _context.Keymap.ReadMappings().Select(mapping => new TestingX11KeyMapping(mapping.InputCode,
            mapping.NativeCode, mapping.Keysym, mapping.Text, mapping.ShiftedKeysym, mapping.ShiftedText)).ToArray());

    private void AddReceipt(string kind, uint? time, uint? nativeCode, uint? inputCode, bool? down,
        int? rootX = null, int? rootY = null, int? windowX = null, int? windowY = null)
    {
        if (_testingMarker is null) return;
        _inputSequence++;
        _receipts.Add(new TestingX11InputReceipt(_inputSequence, kind, _window, _titleRevision,
            time, nativeCode, inputCode, down, rootX, rootY, windowX, windowY));
        if (_receipts.Count > 512) _receipts.RemoveAt(0);
    }

    private void HandlePropertyChanged(nint data)
    {
        uint atom = unchecked((uint)Marshal.ReadInt32(data, 8));
        if (atom == _netWmState)
        {
            uint[] states = Xcb.ReadProperty32(_context.Connection, _window, _netWmState);
            bool maximised = states.Contains(_netWmMaximisedVertical) &&
                states.Contains(_netWmMaximisedHorizontal);
            if (_maximised == maximised) return;

            _maximised = maximised;
            _dirty = true;
            _client.OnGeometryChanged();
            _client.OnNativeDrawableChanged(true);
            UpdateMinimumSizeHints();
            return;
        }

        if (atom != _wmState) return;
        uint[] windowState = Xcb.ReadProperty32(_context.Connection, _window, _wmState);
        bool minimised = windowState.Length != 0 && windowState[0] == 3;
        if (_minimised == minimised) return;

        _minimised = minimised;
        if (minimised)
        {
            _mapped = false;
            SetFocus(false);
        }
        else
        {
            _mapped = true;
            _dirty = true;
            _client.OnGeometryChanged();
            _client.OnNativeDrawableChanged(true);
        }
    }

    private void HandleMapped()
    {
        _mapped = true;
        _minimised = false;
        _dirty = true;
        _client.OnGeometryChanged();
        _client.OnNativeDrawableChanged(true);
    }

    private void HandleUnmapped()
    {
        _mapped = false;
        SetFocus(false);
    }

    private void UpdateMinimumSizeHints()
    {
        if (_window == 0 || _destroyed) return;
        UiWindow? ordinary = _client.OrdinaryWindow;
        int frameWidth = _clientFrame ? UiFrameChromeLayout.DrawnFrameBorder * 2 : 0;
        int frameHeight = _clientFrame
            ? checked((int)UiFrameChromeLayout.TitleHeight(_client.CreationOptions) + UiFrameChromeLayout.DrawnFrameBorder)
            : 0;
        int minimumWidth = ordinary?.EffectiveMinimumContentWidth is double width
            ? checked((int)Math.Ceiling(width) + frameWidth) : 0;
        int minimumHeight = ordinary?.EffectiveMinimumContentHeight is double height
            ? checked((int)Math.Ceiling(height) + frameHeight) : 0;
        var requested = (Width: minimumWidth, Height: minimumHeight);
        if (_minimumSizeHints == requested) return;

        Xcb.SetMinimumSize(_context.Connection, _window, checked((uint)minimumWidth), checked((uint)minimumHeight));
        _minimumSizeHints = requested;
    }

    public void ValidateWindowMinimumContentSize(double? minimumWidth, double? minimumHeight)
    {
        int frameWidth = _clientFrame ? UiFrameChromeLayout.DrawnFrameBorder * 2 : 0;
        int frameHeight = _clientFrame
            ? checked((int)UiFrameChromeLayout.TitleHeight(_client.CreationOptions) + UiFrameChromeLayout.DrawnFrameBorder)
            : 0;
        Validate(minimumWidth, frameWidth, nameof(UiWindowOptions.MinimumContentWidth));
        Validate(minimumHeight, frameHeight, nameof(UiWindowOptions.MinimumContentHeight));

        static void Validate(double? minimum, int frame, string name)
        {
            if (minimum is not double value) return;
            if (Math.Ceiling(value) + frame > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(name, value,
                    "The X11 minimum window extent cannot exceed the 16-bit window size limit.");
        }
    }
    private void HandleConfigure(nint data)
    {
        _rootX = Marshal.ReadInt16(data, 16);
        _rootY = Marshal.ReadInt16(data, 18);
        int width = Marshal.ReadInt16(data, 20);
        int height = Marshal.ReadInt16(data, 22);
        if (width <= 0 || height <= 0 || (width == _width && height == _height)) return;
        _width = width;
        _height = height;
        _dirty = true;
        _client.OnGeometryChanged();
        _client.OnNativeDrawableChanged(true);
    }

    private void HandleClientMessage(nint data)
    {
        uint messageType = unchecked((uint)Marshal.ReadInt32(data, 8));
        uint atom = unchecked((uint)Marshal.ReadInt32(data, 12));
        if (messageType == _context.WmProtocols && atom == _context.WmDeleteWindow)
            _client.OnCloseRequest();
    }

    private void HandleKey(byte keycode, bool down, uint time)
    {
        X11KeyResult result = _context.Keymap.UpdateKey(keycode, down);
        AddReceipt("keyboard-key", time, keycode, keycode >= 8 ? (uint)(keycode - 8) : 0, down);
        if (_client.OrdinaryWindow is not { } window || window.IsOwnerModalInputBlocked) return;
        if (!down)
        {
            _heldKeys.Remove(keycode);
            EditorKey? releasedEditorKey = KeysymToEditorKey(result.Keysym);
            bool releasedSpace = result.Keysym == 0x20;
            MenuKeyInput menuKey = ToMenuKey(releasedEditorKey, releasedSpace);
            if (window.ConsumePromptKeyRelease(menuKey)) return;
            if (menuKey == MenuKeyInput.Enter && window.ConsumeMenuBarEnterRelease(characterFollows: false))
            {
                window.CompleteMenuBarInput();
                return;
            }
            PopupKey? releasedPopupKey = ToPopupKey(releasedEditorKey, releasedSpace);
            if (releasedPopupKey == PopupKey.Enter && window.ConsumePopupKeyRelease(PopupKey.Enter)) return;
            if (releasedPopupKey == PopupKey.Space && window.ConsumePopupKeyRelease(PopupKey.Space))
            {
                _spaceToText = false;
                return;
            }
            if (menuKey is (MenuKeyInput.Enter or MenuKeyInput.Escape) &&
                window.ConsumeFormActionKeyRelease(menuKey))
                return;
            if (releasedSpace && !_spaceToText)
            {
                _client.HandleInput(coordinator => coordinator.SpaceReleased());
                window.CompleteMenuBarInput();
            }
            if (releasedSpace) _spaceToText = false;
            return;
        }
        bool repeat = !_heldKeys.Add(keycode);

        bool shift = _context.Keymap.Shift || result.Keysym == BackTabKeysym;
        bool control = _context.Keymap.Control;
        bool alt = _context.Keymap.Alt;
        bool super = _context.Keymap.Super;
        bool levelThree = _context.Keymap.LevelThree;
        UiKeyModifiers modifiers = (shift ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
            (control ? UiKeyModifiers.Control : UiKeyModifiers.None) |
            (alt ? UiKeyModifiers.Alt : UiKeyModifiers.None) |
            (super ? UiKeyModifiers.Super : UiKeyModifiers.None);

        EditorKey? editorKey = KeysymToEditorKey(result.Keysym);
        bool isSpace = result.Keysym == 0x20;
        MenuKeyInput menuInput = ToMenuKey(editorKey, isSpace);
        if (window.RoutePromptKey(menuInput, repeat, modifiers, characterFollows: false)) return;
        if (result.Keysym == F10Keysym && !shift && !control && !alt && !super && window.HandleMenuBarAccess(repeat)) return;
        if (window.RouteMenuKey(menuInput, repeat, modifiers)) return;
        if (window.HandleMenuBarModeKey(menuInput, repeat, modifiers)) return;

        PopupKey? popupKey = ToPopupKey(editorKey, isSpace);
        if (window.IsModalInputBlocked)
        {
            EditorKey? popupEditorShortcut = control && !alt && !super && !levelThree
                ? ControlEditorShortcut(result.Keysym, shift)
                : null;
            if (isSpace || popupEditorShortcut is not null)
            {
                if (window.RoutePopupKey(popupKey ?? PopupKey.Other, repeat, modifiers,
                    ordinaryRoute: (coordinator, key, keyRepeat, keyShift, keyControl, keyAlt, keySuper, stillCurrent) =>
                        RoutePopupEditorKey(window, coordinator, key, popupEditorShortcut, keyRepeat,
                            keyShift, keyControl, keyAlt, keySuper, stillCurrent))) return;
            }
            else if (popupKey is null && result.Text is { Length: > 0 } modalText &&
                !modalText.Any(char.IsControl) && !control && !alt && !super)
            {
                if (window.RoutePopupText(modalText, repeat, modifiers)) return;
            }
            else if (window.RoutePopupKey(popupKey ?? PopupKey.Other, repeat, modifiers)) return;
        }
        if (!window.CanRouteOrdinaryKeyInput) return;

        bool contextKey = result.Keysym == MenuKeysym || (result.Keysym == F10Keysym && shift);
        bool contextModifiers = !control && !alt && !super && !levelThree;
        if (contextKey && contextModifiers)
        {
            if (!repeat) window.TryOpenContextMenu(keyboard: true, 0, 0);
            return;
        }

        (EditorKey Key, Control? Focus, long Attachment, long FocusRevision)? focusedKeyOffer = null;
        bool focusedKeyHandled = false;
        if (editorKey is EditorKey ownerKey && ownerKey is EditorKey.Tab or EditorKey.Left or EditorKey.Right or
            EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End or EditorKey.Enter or EditorKey.Escape or
            EditorKey.F2)
        {
            _client.HandleInput(coordinator =>
            {
                Control? focused = coordinator.FocusedControlForOwner;
                focusedKeyOffer = (ownerKey, focused, focused?.AttachmentVersion ?? 0,
                    coordinator.KeyboardFocusRevisionForOwner);
                focusedKeyHandled = coordinator.HandleFocusedKey(ownerKey, repeat, shift, control, alt, super,
                    control || super, ownerOnly: true);
            });
            if (focusedKeyHandled) return;
        }
        if (focusedKeyOffer is { } offer && !IsFocusedKeyOfferCurrent(window, offer)) return;

        if (focusedKeyOffer is { Key: EditorKey.Enter or EditorKey.Escape } priorityOffer)
        {
            bool priorityCommandHandled = false;
            _client.HandleInput(coordinator => priorityCommandHandled = coordinator.PriorityCommandKeyPressed(
                priorityOffer.Key, repeat, shift, control, alt, super));
            if (priorityCommandHandled || !IsFocusedKeyOfferCurrent(window, priorityOffer)) return;
        }

        if (isSpace)
        {
            if (!window.IsModalInputBlocked && popupKey is PopupKey spacePopupKey &&
                window.RoutePopupKey(spacePopupKey, repeat, modifiers)) return;
            _client.HandleInput(coordinator =>
            {
                if (coordinator.HasTextFocus)
                {
                    _spaceToText = true;
                    coordinator.InputText(" ");
                }
                else
                {
                    _spaceToText = false;
                    coordinator.SpacePressed(repeat, control, alt, super);
                }
            });
            return;
        }

        if (control && !alt && !super && !levelThree &&
            ControlEditorShortcut(result.Keysym, shift) is EditorKey editorShortcut)
        {
            bool editorShortcutHandled = false;
            _client.HandleInput(coordinator => editorShortcutHandled = RouteEditorShortcut(window,
                coordinator, editorShortcut, repeat, shift, stillAdmissible: null));
            if (editorShortcutHandled) return;
        }

        if (HotkeyForKeysym(result.Keysym) is int hotkey &&
            window.DispatchFunctionKey(hotkey, modifiers, repeat))
            return;

        if (control && ControlShortcutCharacter(result.Keysym) is char shortcut &&
            window.DispatchControlShortcut(shortcut, modifiers, repeat))
            return;

        if (!window.IsModalInputBlocked && popupKey is PopupKey ordinaryPopupKey &&
            window.RoutePopupKey(ordinaryPopupKey, repeat, modifiers)) return;

        if (modifiers == UiKeyModifiers.None && !levelThree)
        {
            if (editorKey == EditorKey.Enter && window.TryHandleDefaultButtonEnter(repeat, characterFollows: false)) return;
            if (editorKey == EditorKey.Escape && window.TryHandleCancelButtonEscape(repeat)) return;
        }

        if (result.Text is { Length: > 0 } text && !text.Any(char.IsControl) && !control && !alt && !super)
        {
            if (text.Length == 1 && window.DispatchCharacterShortcut(text[0], modifiers, repeat))
                return;
            _client.HandleInput(coordinator => coordinator.InputText(text));
            return;
        }

        if (editorKey is { } key)
        {
            if (focusedKeyOffer is { Key: EditorKey.Tab } currentOffer &&
                !IsFocusedKeyOfferCurrent(window, currentOffer)) return;

            bool originalFocusCurrent = true;
            _client.HandleInput(coordinator =>
            {
                if (focusedKeyOffer is { } offer && offer.Key == key)
                {
                    if (key == EditorKey.Tab)
                    {
                        coordinator.KeyboardNavigationKeyPressed(key, repeat, shift, control, alt, super);
                        return;
                    }

                    if (key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
                        EditorKey.Home or EditorKey.End or EditorKey.Enter)) return;
                    NativeTextBoxSubmitIntent? submitIntent = key == EditorKey.Enter
                        ? new NativeTextBoxSubmitIntent(repeat, shift, control, alt, super, levelThree)
                        : null;
                    bool textCommandHandled;
                    bool defaultActionEligible;
                    focusedKeyHandled = coordinator.HandlePreviouslyOfferedTextCommandFallback(offer.Focus,
                        offer.Attachment, offer.FocusRevision, key, shift, control, submitIntent,
                        out _, out textCommandHandled, out defaultActionEligible, out originalFocusCurrent);
                    if (focusedKeyHandled && key == EditorKey.Enter && textCommandHandled && originalFocusCurrent)
                        window.TryHandleDefaultButtonAfterTextEnter(defaultActionEligible);
                }
                else if (key is EditorKey.PageUp or EditorKey.PageDown)
                    coordinator.KeyboardNavigationKeyPressed(key, repeat, shift, control, alt, super);
                else
                {
                    focusedKeyHandled = coordinator.HandleFocusedKey(key, repeat, shift, control, alt, super,
                        shortcut: control || super);
                    if (!focusedKeyHandled)
                        coordinator.KeyboardNavigationKeyPressed(key, repeat, shift, control, alt, super);
                }
            });
        }
    }

    private static bool IsFocusedKeyOfferCurrent(UiWindow window,
        (EditorKey Key, Control? Focus, long Attachment, long FocusRevision) offer)
    {
        if (window.Coordinator is not { } coordinator ||
            coordinator.KeyboardFocusRevisionForOwner != offer.FocusRevision ||
            !ReferenceEquals(coordinator.FocusedControlForOwner, offer.Focus)) return false;
        return offer.Focus is null || coordinator.IsFocusedKeyOfferCurrent(offer.Focus, offer.Attachment, offer.FocusRevision);
    }

    private void HandlePointerMove(nint data)
    {
        int x = Marshal.ReadInt16(data, 24);
        int y = Marshal.ReadInt16(data, 26);
        _rootX = Marshal.ReadInt16(data, 20) - x;
        _rootY = Marshal.ReadInt16(data, 22) - y;
        _pointerX = x;
        _pointerY = y;
        _pointerInside = true;
        _dirty = true;
        AddReceipt("pointer-motion", unchecked((uint)Marshal.ReadInt32(data, 4)), null, null, null,
            Marshal.ReadInt16(data, 20), Marshal.ReadInt16(data, 22), x, y);
        if (_frameGesture) return;
        if (IsContentPoint(x, y) || _contentGesture)
        {
            (double contentX, double contentY) = ContentPoint(x, y);
            UiWindow? ordinary = _client.OrdinaryWindow;
            if (ordinary is not null && ordinary.RouteOrdinaryPointerMove(contentX, contentY, out _, out _)) return;
            _client.HandleInput(coordinator => coordinator.PointerMoved(contentX, contentY));
        }
    }

    private void HandlePointerCrossing(nint data, bool entered)
    {
        byte mode = Marshal.ReadByte(data, 30);
        if (mode is NotifyGrab or NotifyUngrab) return;

        _pointerInside = entered;
        if (entered) return;

        _dirty = true;
        UiWindow? ordinaryWindow = _client.OrdinaryWindow;
        ordinaryWindow?.ObserveToolTipPointerLeave();
        if (_frameGesture) return;
        if (ordinaryWindow is { IsOwnerModalInputBlocked: false })
        {
            if (ordinaryWindow.RoutePromptPointerLeave()) return;
            if (ordinaryWindow.RouteMenuPointer(UiMenuPointerEvent.Leave, default, 0, 0)) return;
            if (ordinaryWindow.RoutePopupPointer(PopupPointerEvent.Leave, default, 0, 0)) return;
        }
        if (_contentGesture || ordinaryWindow is { IsOwnerModalInputBlocked: false })
            _client.HandleInput(coordinator => coordinator.PointerLeft());
    }

    private void HandleButtonPress(nint data)
    {
        byte button = unchecked((byte)Marshal.ReadByte(data, 1));
        int x = Marshal.ReadInt16(data, 24);
        int y = Marshal.ReadInt16(data, 26);
        uint time = unchecked((uint)Marshal.ReadInt32(data, 4));
        if (button is 4 or 5)
        {
            AddReceipt("pointer-wheel", time, button, null, true,
                Marshal.ReadInt16(data, 20), Marshal.ReadInt16(data, 22), x, y);
            UiWindow? wheelWindow = _client.OrdinaryWindow;
            wheelWindow?.NoteUserInput();
            wheelWindow?.RetireToolTipForInput();
            if (wheelWindow?.IsOwnerModalInputBlocked == true) return;

            double distance = button == 4 ? -120 : 120;
            bool shift = _context.Keymap.Shift;
            bool control = _context.Keymap.Control;
            bool alt = _context.Keymap.Alt;
            bool super = _context.Keymap.Super;
            (double contentX, double contentY) = ContentPoint(x, y);
            if (wheelWindow?.RoutePromptWheel(contentX, contentY, 0, distance,
                shift, distance: true) == true) return;
            if (wheelWindow?.RouteMenuWheel(contentX, contentY, 0, distance, shift) == true) return;
            if (wheelWindow?.RoutePopupWheel(contentX, contentY, 0, distance,
                shift, control, alt, super) == true) return;
            if (wheelWindow?.IsMenuInputBlocked == true) return;
            if (_frameGesture || _contentGesture || _pressedButton != 0) return;
            if (!IsContentPoint(x, y) || wheelWindow?.IsStatusBarBandPoint(contentX, contentY) == true) return;

            _client.HandleInput(coordinator => coordinator.PointerWheelDistance(contentX, contentY, 0,
                distance, shift, control, alt, super,
                nativeEligibility: () => wheelWindow?.IsPointerWheelInputCurrent(coordinator) ?? true));
            return;
        }
        AddReceipt("pointer-button", time, button, LinuxButtonCode(button), true,
            Marshal.ReadInt16(data, 20), Marshal.ReadInt16(data, 22), x, y);
        _pointerX = x;
        _pointerY = y;
        _pointerInside = true;
        _pressRootX = Marshal.ReadInt16(data, 20);
        _pressRootY = Marshal.ReadInt16(data, 22);
        UiWindow? ordinaryWindow = _client.OrdinaryWindow;
        if (button == 3)
        {
            ordinaryWindow?.NoteUserInput();
            ordinaryWindow?.RetireToolTipForInput();
            if (ordinaryWindow?.IsOwnerModalInputBlocked == true) return;
            (double contentX, double contentY) = ContentPoint(x, y);
            if (ordinaryWindow?.RoutePromptPointerDown(contentX, contentY, primary: false,
                button: MenuPointerButtonKind.Right) == true) return;
            if (ordinaryWindow?.RouteMenuPointer(UiMenuPointerEvent.Press,
                new MenuPointerButton(MenuPointerButtonKind.Right), contentX, contentY) != true)
                ordinaryWindow?.RoutePopupPointer(PopupPointerEvent.Press,
                    new MenuPointerButton(MenuPointerButtonKind.Right), contentX, contentY,
                    shift: _context.Keymap.Shift, control: _context.Keymap.Control,
                    alt: _context.Keymap.Alt, super: _context.Keymap.Super);
            return;
        }
        if (button == 2)
        {
            ordinaryWindow?.NoteUserInput(preserveMiddleClick: true);
            ordinaryWindow?.RetireToolTipForInput();
            if (ordinaryWindow?.IsOwnerModalInputBlocked == true)
            {
                ordinaryWindow.CancelMiddleClickGesture();
                return;
            }
            if (IsContentPoint(x, y) && ordinaryWindow is not null)
            {
                (double contentX, double contentY) = ContentPoint(x, y);
                ordinaryWindow.MiddleClickPointerPressed(contentX, contentY);
            }
            else ordinaryWindow?.CancelMiddleClickGesture();
            return;
        }
        if (button != 1) return;
        ordinaryWindow?.NoteUserInput();
        ordinaryWindow?.RetireToolTipForInput();
        ordinaryWindow?.InvalidatePendingInputActivations();
        if (_client.OrdinaryWindow?.IsOwnerModalInputBlocked == true) return;
        if (_clientFrame)
        {
            if (button == 1 && ResizeEdge(x, y) is int edge && edge >= 0)
            {
                RequestMoveResize(_pressRootX, _pressRootY, edge, unchecked((uint)Marshal.ReadInt32(data, 4)));
                return;
            }
            if (button == 1 && FrameButton is int frameButton && frameButton != 0)
            {
                _pressedButton = frameButton;
                _pressedLayoutGeneration = _client.OrdinaryWindow?.CaptionLayoutGeneration ?? 0;
                _frameGesture = true;
                _dirty = true;
                return;
            }
            if (button == 1 && IsTitleArea(x, y))
            {
                RequestMoveResize(_pressRootX, _pressRootY, 8, time);
                return;
            }
        }
        if (button == 1 && IsContentPoint(x, y))
        {
            bool shift = _context.Keymap.Shift;
            bool control = _context.Keymap.Control;
            bool alt = _context.Keymap.Alt;
            bool super = _context.Keymap.Super;
            var clickInfo = new PointerClickInfo(time, 500, 8, 8);
            var menuButton = new MenuPointerButton(MenuPointerButtonKind.Left);
            (double contentX, double contentY) = ContentPoint(x, y);
            _contentGesture = true;
            _routedContentPress = ordinaryWindow?.RouteOrdinaryPointerDown(contentX, contentY, menuButton,
                shift, control, alt, super, clickInfo) == true;
            if (_routedContentPress) return;
            if (ordinaryWindow?.IsStatusBarBandPoint(contentX, contentY) == true)
            {
                _contentGesture = false;
                return;
            }
            _client.HandleInput(coordinator => coordinator.PointerPressed(contentX, contentY,
                shift, control, alt, super, clickInfo));
        }
    }

    private void HandleButtonRelease(nint data)
    {
        byte button = unchecked((byte)Marshal.ReadByte(data, 1));
        if (button is 4 or 5) return;
        int x = Marshal.ReadInt16(data, 24);
        int y = Marshal.ReadInt16(data, 26);
        AddReceipt("pointer-button", unchecked((uint)Marshal.ReadInt32(data, 4)), button,
            LinuxButtonCode(button), false, Marshal.ReadInt16(data, 20), Marshal.ReadInt16(data, 22), x, y);
        _pointerX = x;
        _pointerY = y;
        UiWindow? ordinaryWindow = _client.OrdinaryWindow;
        if (button == 3)
        {
            if (ordinaryWindow?.IsOwnerModalInputBlocked == true) return;
            (double contentX, double contentY) = ContentPoint(x, y);
            if (ordinaryWindow?.RoutePromptPointerUp(contentX, contentY, MenuPointerButtonKind.Right) == true) return;
            bool wasModal = ordinaryWindow?.IsMenuInputBlocked == true;
            if (ordinaryWindow?.RouteMenuPointer(UiMenuPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), contentX, contentY) == true) return;
            if (ordinaryWindow?.RoutePopupPointer(PopupPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), contentX, contentY) == true) return;
            if (!wasModal && IsContentPoint(x, y) && !_frameGesture && _pressedButton == 0 &&
                ordinaryWindow?.TryOpenContextMenu(keyboard: false, contentX, contentY) == true)
                ordinaryWindow.RouteMenuPointer(UiMenuPointerEvent.Release,
                    new MenuPointerButton(MenuPointerButtonKind.Right), contentX, contentY);
            return;
        }
        if (button == 2)
        {
            if (ordinaryWindow?.IsOwnerModalInputBlocked != true && ordinaryWindow is not null)
            {
                (double contentX, double contentY) = ContentPoint(x, y);
                ordinaryWindow.MiddleClickPointerReleased(contentX, contentY);
            }
            return;
        }
        if (button != 1) return;
        if (_pressedButton != 0)
        {
            int pressedButton = _pressedButton;
            bool activate = FrameButton == pressedButton &&
                _pressedLayoutGeneration == (_client.OrdinaryWindow?.CaptionLayoutGeneration ?? 0);
            _pressedButton = 0;
            _frameGesture = false;
            _dirty = true;
            if (activate) ActivateFrameButton(pressedButton);
            return;
        }
        if (_contentGesture)
        {
            _contentGesture = false;
            bool routedContentPress = _routedContentPress;
            _routedContentPress = false;
            if (ordinaryWindow?.IsOwnerModalInputBlocked == true) return;
            (double contentX, double contentY) = ContentPoint(x, y);
            bool routedRelease = ordinaryWindow?.RouteOrdinaryPointerUp(contentX, contentY,
                new MenuPointerButton(MenuPointerButtonKind.Left), _context.Keymap.Shift,
                _context.Keymap.Control, _context.Keymap.Alt, _context.Keymap.Super) == true;
            if (routedContentPress || routedRelease) return;

            _client.HandleInput(coordinator => coordinator.PointerReleased(contentX, contentY,
                _context.Keymap.Shift, _context.Keymap.Control, _context.Keymap.Alt, _context.Keymap.Super));
            ordinaryWindow?.CompletePopupActivation(pointerReleaseCompleted: true);
            ordinaryWindow?.CompleteMenuBarInput();
        }
    }

    private int FrameBorder => _clientFrame && !_maximised ? UiFrameChromeLayout.DrawnFrameBorder : 0;
    private int FrameTitleHeight => _clientFrame ? checked((int)UiFrameChromeLayout.TitleHeight(_client.CreationOptions)) : 0;
    private CaptionLayout EffectiveCaptionLayout => _client.OrdinaryWindow?.EffectiveCaptionLayout ?? CaptionLayout.Ordinary;
    private int FrameButton => !_pointerInside || !_clientFrame ? 0 :
        UiFrameChromeLayout.HitButton(_pointerX, _pointerY, _width, FrameBorder, FrameTitleHeight,
            EffectiveCaptionLayout, _client.CreationOptions.CaptionPolicy);

    private bool IsTitleArea(double x, double y) =>
        UiFrameChromeLayout.IsTitleArea(x, y, _width, FrameBorder, FrameTitleHeight,
            EffectiveCaptionLayout, _client.CreationOptions.CaptionPolicy);

    private bool IsContentPoint(double x, double y) =>
        x >= FrameBorder && x < _width - FrameBorder &&
        y >= FrameTitleHeight && y < _height - FrameBorder;

    private (double X, double Y) ContentPoint(double x, double y)
    {
        x -= FrameBorder;
        y -= FrameTitleHeight;
        return _client.OrdinaryWindow?.MapSurfacePointToContent(x, y) ?? (x, y);
    }

    private int ResizeEdge(double x, double y)
    {
        int border = FrameBorder;
        if (border == 0 || x < 0 || y < 0 || x >= _width || y >= _height) return -1;
        bool left = x < border;
        bool right = x >= _width - border;
        bool top = y < border;
        bool bottom = y >= _height - border;
        if (top && left) return 0;
        if (top && right) return 2;
        if (bottom && right) return 4;
        if (bottom && left) return 6;
        if (top) return 1;
        if (right) return 3;
        if (bottom) return 5;
        if (left) return 7;
        return -1;
    }

    private void RequestMoveResize(double rootX, double rootY, int direction, uint time)
    {
        Xcb.UngrabPointer(_context.Connection, time);
        Xcb.SendClientMessage(_context.Connection, _context.Screen.Root, _window, _context.NetWmMoveresize,
            unchecked((uint)(int)rootX), unchecked((uint)(int)rootY), checked((uint)direction), 1, 1);
    }

    private void ActivateFrameButton(int button)
    {
        if (!UiFrameChromeLayout.IsButtonPresent(button, _client.CreationOptions.CaptionPolicy)) return;
        if (button == 1)
        {
            Xcb.SendClientMessage(_context.Connection, _context.Screen.Root, _window, _context.WmChangeState, 3, 0, 0, 0, 0);
        }
        else if (button == 2)
        {
            RequestMaximised(!_maximised);
        }
        else if (button == 3)
        {
            _client.OnCloseRequest();
        }
    }

    private static uint? LinuxButtonCode(byte button) => button switch
    {
        1 => 0x110,
        2 => 0x112,
        3 => 0x111,
        _ => null
    };

    private void RequestMaximised(bool maximised)
    {
        Xcb.SendClientMessage(_context.Connection, _context.Screen.Root, _window, _netWmState,
            maximised ? 1u : 0u, _netWmMaximisedVertical, _netWmMaximisedHorizontal, 1, 0);
        _dirty = true;
    }

    private void SetFocus(bool focused)
    {
        if (_active == focused) return;
        _active = focused;
        if (!focused)
        {
            _heldKeys.Clear();
            _spaceToText = false;
            _client.OrdinaryWindow?.ClearPromptKeyReleaseDebtOnKeyboardFocusLoss();
            _client.OrdinaryWindow?.ClearFormActionKeyDebts();
            _contentGesture = false;
            _routedContentPress = false;
            _frameGesture = false;
            _pressedButton = 0;
            _client.OrdinaryWindow?.CancelMiddleClickGesture();
            _client.OrdinaryWindow?.CancelMenuInput(restoreFocus: false);
            _client.DirectFrameInput?.CancelInput();
            _context.Keymap.RefreshState();
        }
        _client.DirectFrameInput?.ActivationChanged(focused);
        if (_client.OrdinaryWindow?.IsOwnerModalInputBlocked != true)
            _client.HandleInput(coordinator => coordinator.SetKeyboardFocus(focused));
        if (focused) _client.OrdinaryWindow?.RestoreOwnerModalFocusIfEligible();
        _dirty = true;
    }

    private static bool RoutePopupEditorKey(UiWindow window, ControlCoordinator coordinator, PopupKey key,
        EditorKey? editorShortcut, bool repeat, bool shift, bool control, bool alt, bool super,
        Func<bool> stillCurrent)
    {
        if (!stillCurrent()) return true;

        if (key == PopupKey.Space)
        {
            if (coordinator.HasTextFocus)
                coordinator.InputText(" ");
            else
                coordinator.SpacePressed(repeat, control, alt, super);
            return true;
        }

        if (editorShortcut is EditorKey shortcutKey)
            return RouteEditorShortcut(window, coordinator, shortcutKey, repeat, shift, stillCurrent);

        return false;
    }

    private static bool RouteEditorShortcut(UiWindow window, ControlCoordinator coordinator, EditorKey key,
        bool repeat, bool shift, Func<bool>? stillAdmissible)
    {
        if (key is EditorKey.Copy or EditorKey.Cut or EditorKey.Paste)
        {
            if (!coordinator.HasTextFocus) return false;
            return window.HandleEditorClipboardKey(coordinator, key, stillAdmissible: stillAdmissible);
        }

        if (stillAdmissible?.Invoke() == false) return true;
        return coordinator.HandleFocusedKey(key, repeat, shift, control: true, alt: false,
            super: false, shortcut: true,
            allowTextSelectAllFallback: key == EditorKey.SelectAll && coordinator.HasTextFocus);
    }

    private static EditorKey? ControlEditorShortcut(uint keysym, bool shift)
    {
        if (ControlShortcutCharacter(keysym) is not char shortcut) return null;

        return char.ToLowerInvariant(shortcut) switch
        {
            'a' => EditorKey.SelectAll,
            'c' => EditorKey.Copy,
            'x' => EditorKey.Cut,
            'v' => EditorKey.Paste,
            'z' => shift ? EditorKey.Redo : EditorKey.Undo,
            'y' => EditorKey.Redo,
            _ => null
        };
    }

    private static EditorKey? KeysymToEditorKey(uint keysym) => keysym switch
    {
        EscapeKeysym => EditorKey.Escape,
        0xff08 => EditorKey.Backspace,
        0xffff => EditorKey.Delete,
        0xff09 or BackTabKeysym => EditorKey.Tab,
        0xff0d => EditorKey.Enter,
        0xff52 => EditorKey.Up,
        0xff51 => EditorKey.Left,
        0xff53 => EditorKey.Right,
        0xff54 => EditorKey.Down,
        0xff50 => EditorKey.Home,
        0xff57 => EditorKey.End,
        0xff55 => EditorKey.PageUp,
        0xff56 => EditorKey.PageDown,
        0xffbf => EditorKey.F2,
        _ => null
    };

    private static MenuKeyInput ToMenuKey(EditorKey? key, bool isSpace) => isSpace ? MenuKeyInput.Space : key switch
    {
        EditorKey.Escape => MenuKeyInput.Escape,
        EditorKey.Tab => MenuKeyInput.Tab,
        EditorKey.Enter => MenuKeyInput.Enter,
        EditorKey.Up => MenuKeyInput.Up,
        EditorKey.Left => MenuKeyInput.Left,
        EditorKey.Right => MenuKeyInput.Right,
        EditorKey.Down => MenuKeyInput.Down,
        _ => MenuKeyInput.Other
    };

    private static PopupKey? ToPopupKey(EditorKey? key, bool isSpace) => isSpace ? PopupKey.Space : key switch
    {
        EditorKey.Enter => PopupKey.Enter,
        EditorKey.Escape => PopupKey.Escape,
        EditorKey.Up => PopupKey.Up,
        EditorKey.Down => PopupKey.Down,
        EditorKey.Left => PopupKey.Left,
        EditorKey.Right => PopupKey.Right,
        EditorKey.Home => PopupKey.Home,
        EditorKey.End => PopupKey.End,
        EditorKey.Backspace => PopupKey.Backspace,
        EditorKey.Delete => PopupKey.Delete,
        EditorKey.PageUp => PopupKey.PageUp,
        EditorKey.PageDown => PopupKey.PageDown,
        EditorKey.Tab => PopupKey.Tab,
        _ => null
    };

    private static int? HotkeyForKeysym(uint keysym) => keysym switch
    {
        0xff0d => (int)Hotkey.Enter,
        EscapeKeysym => (int)Hotkey.Escape,
        0xff08 => (int)Hotkey.Backspace,
        >= 0xffbe and <= 0xffc9 => checked((int)(keysym - 0xffbd)),
        _ => null
    };

    private static char? ControlShortcutCharacter(uint keysym) => keysym switch
    {
        >= 'A' and <= 'Z' => (char)keysym,
        >= 'a' and <= 'z' => (char)keysym,
        '+' => '+',
        '-' => '-',
        '0' => '0',
        _ => null
    };
}
