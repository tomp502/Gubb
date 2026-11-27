using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Describes a single-line TextBox submit request.</summary>
public sealed class TextBoxSubmittedEventArgs(bool shift) : EventArgs
{
    /// <summary>Gets whether Shift was held for the Return press.</summary>
    public bool Shift { get; } = shift;
}

internal readonly record struct NativeTextBoxSubmitIntent(
    bool IsRepeat, bool Shift, bool Control, bool Alt, bool Super, bool LevelThree);

/// <summary>A single-line text field.</summary>
public sealed class TextBox : Control
{
    private string _text = string.Empty;
    private string? _passwordMask;
    private string _placeholder = string.Empty;
    private bool _isReadOnly;
    private bool _isPassword;
    private int? _maxLength;
    private int _sizeInCharacters = 20;
    private int _anchor, _caret;
    private int? _caretDamageOldCaret;
    private int _dragAnchor;
    private double _horizontalScroll;
    private TextEditorGeometry? _geometry;
    private bool _geometryDirty = true, _ensureCaretVisible = true;
    private long _geometryAttachmentVersion = -1;
    private double _lastWidth = -1, _lastHeight = -1;
    private string? _geometryFontFamily;
    private FontWeight _geometryFontWeight;
    private bool _geometryPassword;
    private long _inputRevision;
    private long _textRevision;
    private UndoHistory? _history;
    private EventHandler? _textChanged;
    private EventHandler<TextBoxOperationFailedEventArgs>? _operationFailed;
    private EventHandler<TextBoxSubmittedEventArgs>? _submitted;

    public TextBox() => Tag = "input";

    /// <summary>Gets or sets display-only text shown while <see cref="Text"/> is empty.</summary>
    public string Placeholder
    {
        get { VerifyOwnerThread(); return _placeholder; }
        set
        {
            VerifyOwnerThread();
            Validate(value);
            if (string.Equals(_placeholder, value, StringComparison.Ordinal)) return;
            bool wasPlaceholderShown = IsPlaceholderShown;
            _placeholder = value;
            NotifyPlaceholderAwareChange(UiChangeKind.Paint, wasPlaceholderShown);
        }
    }

    /// <summary>Gets or sets whether user input is prevented from editing the text.</summary>
    public bool IsReadOnly
    {
        get { VerifyOwnerThread(); return _isReadOnly; }
        set
        {
            VerifyOwnerThread();
            if (_isReadOnly == value) return;
            _isReadOnly = value;
            _inputRevision++;
            BreakGrouping();
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets display masking; this does not change <see cref="Text"/>.</summary>
    public bool IsPassword
    {
        get { VerifyOwnerThread(); return _isPassword; }
        set
        {
            VerifyOwnerThread();
            if (_isPassword == value) return;
            _isPassword = value;
            _passwordMask = null;
            _inputRevision++;
            BreakGrouping();
            _geometryDirty = _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    /// <summary>Gets or sets the maximum input length; null permits unlimited user input.</summary>
    public int? MaxLength
    {
        get { VerifyOwnerThread(); return _maxLength; }
        set
        {
            VerifyOwnerThread();
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_maxLength == value) return;
            _maxLength = value;
            _inputRevision++;
            BreakGrouping();
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets the intrinsic width hint in current glyph metrics; this does not limit input length.</summary>
    public int SizeInCharacters
    {
        get { VerifyOwnerThread(); return _sizeInCharacters; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_sizeInCharacters == value) return;
            _sizeInCharacters = value;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    public string Text
    {
        get { VerifyOwnerThread(); return _text; }
        set
        {
            VerifyOwnerThread();
            Validate(value);
            if (string.Equals(_text, value, StringComparison.Ordinal)) return;
            SetTextCore(value, Parent is ComboBox owner && owner.IsEditor(this)
                ? owner.ReserveEditorText(this, value) : null);
        }
    }

    /// <summary>Gets the start of the selected UTF-16 range, or the caret position when no text is selected.</summary>
    public int SelectionStart { get { VerifyOwnerThread(); return Math.Min(_anchor, _caret); } }

    /// <summary>Gets the length of the selected UTF-16 range.</summary>
    public int SelectionLength { get { VerifyOwnerThread(); return Math.Abs(_caret - _anchor); } }

    /// <summary>Selects a grapheme-aligned UTF-16 range.</summary>
    public void Select(int start, int length)
    {
        VerifyOwnerThread();
        if (start < 0 || length < 0 || start > _text.Length || length > _text.Length - start)
            throw new ArgumentOutOfRangeException(start < 0 || start > _text.Length ? nameof(start) : nameof(length));
        int end = start + length;
        if (!TextEditor.AreTextElementBoundaries(_text, start, end))
            throw new ArgumentException("Selection endpoints must be text element boundaries.");
        _anchor = start; _caret = end; _dragAnchor = start;
        _inputRevision++; BreakGrouping(); _ensureCaretVisible = true;
        NotifyChanged(UiChangeKind.Paint);
    }

    internal void NotifyCaretMoved(int oldCaret)
    {
        _caretDamageOldCaret = oldCaret;
        try { NotifyChanged(UiChangeKind.Caret); }
        finally { _caretDamageOldCaret = null; }
    }

    /// <summary>Replaces the current selection with application supplied text.</summary>
    public void ReplaceSelection(string text)
    {
        VerifyOwnerThread();
        ReplaceRange(Math.Min(_anchor, _caret), Math.Max(_anchor, _caret), text, EditKind.Atomic, applicationEdit: true);
    }

    public event EventHandler? TextChanged { add { VerifyOwnerThread(); _textChanged += value; } remove { VerifyOwnerThread(); _textChanged -= value; } }
    public event EventHandler<TextBoxOperationFailedEventArgs>? OperationFailed { add { VerifyOwnerThread(); _operationFailed += value; } remove { VerifyOwnerThread(); _operationFailed -= value; } }
    /// <summary>Raised synchronously for the first Return press with no modifiers or Shift alone, after window, popup and composite handlers. Win32 main and keypad Return submit; Wayland keypad Return keeps its existing route.</summary>
    public event EventHandler<TextBoxSubmittedEventArgs>? Submitted { add { VerifyOwnerThread(); _submitted += value; } remove { VerifyOwnerThread(); _submitted -= value; } }

    internal bool RaiseSubmitted(bool shift)
    {
        VerifyOwnerThread();
        EventHandler<TextBoxSubmittedEventArgs>? handler = _submitted;
        if (handler is null) return false;
        handler(this, new TextBoxSubmittedEventArgs(shift));
        return true;
    }

    internal int Anchor => _anchor;
    internal int Caret => _caret;
    internal int? CaretDamageOldCaret => _caretDamageOldCaret;
    internal long InputRevision => _inputRevision;
    internal long TextRevision => _textRevision;
    internal void ClipboardKeyPressed(EditorKey key, Action<Action<string?, string?>>? readClipboard,
        Func<string, string?>? writeClipboard, Func<bool> stillCurrent)
    {
        VerifyOwnerThread();
        if (key == EditorKey.Copy || key == EditorKey.Cut)
        {
            if (_isPassword || _anchor == _caret || key == EditorKey.Cut && _isReadOnly) return;
            int anchor = _anchor, caret = _caret;
            string text = _text;
            long attachment = AttachmentVersion, inputRevision = _inputRevision;
            string selected = text[Math.Min(anchor, caret)..Math.Max(anchor, caret)];
            if (key == EditorKey.Cut)
            {
                UndoHistory history = _history ?? new UndoHistory(this);
                if (!history.CanAccept(selected, string.Empty))
                { Fail("This edit is too large to retain in the text history."); return; }
            }
            if (writeClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
            string? failure;
            try { failure = writeClipboard(selected); }
            catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
            if (failure is not null) { Fail(failure); return; }
            bool Current() => !IsDisposed && IsAttached && AttachmentVersion == attachment && _text == text &&
                _anchor == anchor && _caret == caret && _inputRevision == inputRevision;
            if (key == EditorKey.Cut && Current() && stillCurrent() && Current())
                ReplaceRange(Math.Min(anchor, caret), Math.Max(anchor, caret), string.Empty, EditKind.Atomic);
            return;
        }
        if (key != EditorKey.Paste || _isReadOnly) return;
        if (readClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
        int pasteAnchor = _anchor, pasteCaret = _caret;
        string pasteText = _text;
        long pasteAttachment = AttachmentVersion, pasteRevision = _inputRevision;
        Exception? completionException = null;
        bool CurrentPaste() => !IsDisposed && IsAttached && AttachmentVersion == pasteAttachment &&
            _text == pasteText && _anchor == pasteAnchor && _caret == pasteCaret && _inputRevision == pasteRevision && !_isReadOnly;
        try
        {
            readClipboard((value, failure) =>
            {
                try
                {
                    VerifyOwnerThread();
                    if (!CurrentPaste() || !stillCurrent() || !CurrentPaste()) return;
                    if (failure is not null) { Fail(failure); return; }
                    if (value is null) return;
                    bool hasContent = value.Length != 0;
                    value = value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
                    if (hasContent && value.Length == 0) return;
                    try { Validate(value); } catch (ArgumentException error) { Fail(error.Message); return; }
                    ReplaceRange(Math.Min(pasteAnchor, pasteCaret), Math.Max(pasteAnchor, pasteCaret), value,
                        EditKind.Atomic, preflightHistory: true);
                }
                catch (Exception error) { completionException = error; throw; }
            });
        }
        catch (Exception error)
        {
            if (ReferenceEquals(error, completionException)) throw;
            if (CurrentPaste() && stillCurrent()) Fail($"Clipboard operation failed: {error.Message}");
        }
    }
    internal void AdvanceInputRevisionAndBreakGrouping()
    {
        VerifyOwnerThread();
        _inputRevision++;
        BreakGrouping();
    }
    internal double HorizontalScroll => _horizontalScroll;
    internal object? TextGeometryIdentity => _geometry;
    internal object TextLayoutIdentity => (Alignment, DrawFrame, _isPassword);
    internal LogicalBounds GetVisibleTextRowBounds(LogicalBounds bounds)
    {
        if (_geometry is not { Lines.Count: > 0 } geometry) return default;
        double edge = DrawFrame ? Math.Min(1, Math.Min(bounds.Width, bounds.Height)) : 0;
        double inset = TextInsetFor(bounds.Width);
        double drawableHeight = Math.Max(0, bounds.Height - 2 * edge);
        return new LogicalBounds(bounds.X + inset, bounds.Y + edge,
            Math.Max(0, bounds.Width - 2 * inset), Math.Min(geometry.LineHeight, drawableHeight));
    }

    internal bool TryGetWordRangeAtPointer(double x, double y, LogicalBounds bounds, out int start, out int length)
    {
        start = length = 0;
        if (_isPassword || _geometry is not { Lines.Count: > 0 } geometry || string.IsNullOrEmpty(_text)) return false;
        if (!GetVisibleTextRowBounds(bounds).Contains(x, y)) return false;
        double inset = TextInsetFor(bounds.Width);
        double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
        double hitX = x - bounds.X - inset - TextOriginOffset(visibleWidth) + _horizontalScroll;
        TextEditorLineGeometry line = geometry.Lines[0];
        for (int cell = 0; cell + 1 < line.Positions.Count; cell++)
        {
            double left = Math.Min(line.Positions[cell], line.Positions[cell + 1]);
            double right = Math.Max(line.Positions[cell], line.Positions[cell + 1]);
            if (hitX < left || hitX >= right || line.Boundaries[cell] >= _text.Length) continue;
            (start, length) = TextEditor.WordRangeAt(_text, line.Boundaries[cell]);
            return length > 0;
        }
        return false;
    }
    internal TextAlignment Alignment => TryGetEffective(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> alignment)
        ? alignment.Value : TextAlignment.Left;
    internal bool NeedsGeometryFor(double fontSize) => NeedsGeometryFor(fontSize, EffectiveFontFamily, _isPassword, EffectiveFontWeight);
    internal bool NeedsGeometryFor(double fontSize, string? family, bool password, FontWeight weight = FontWeight.Normal) => _geometryDirty || _geometry is null ||
        _geometryAttachmentVersion != AttachmentVersion || _geometry.FontSize != fontSize || _geometryFontFamily != family || _geometryPassword != password || _geometryFontWeight != weight;
    internal TextEditorGeometry Geometry => _geometry ?? TextEditorGeometry.Empty;
    internal string DisplayText => _isPassword
        ? _passwordMask ??= new string('*', System.Globalization.StringInfo.ParseCombiningCharacters(_text).Length)
        : _text;
    internal bool DrawFrame => !TryGetEffective(StyleProperties.Appearance, out var appearance) || appearance.Value != ControlAppearance.None;
    internal double TextInsetFor(double width) => DrawFrame ? Math.Min(4, Math.Max(0, width) / 2) : 0;
    internal double AutoScrollMaximumHorizontalOffset(LogicalBounds bounds)
    {
        VerifyOwnerThread();
        double inset = TextInsetFor(bounds.Width);
        double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
        return MaximumHorizontalScrollOffset(Geometry.ContentWidth, visibleWidth);
    }

    internal bool AutoScrollHorizontalBy(double distance, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(distance) || distance == 0) return false;
        double next = Math.Clamp(_horizontalScroll + distance, 0, AutoScrollMaximumHorizontalOffset(bounds));
        _ensureCaretVisible = false;
        if (next == _horizontalScroll) return false;
        _horizontalScroll = next;
        return true;
    }
    internal double FontSize => TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.FontSizeFor(this);
    internal string? FontFamily => EffectiveFontFamily;
    internal FontWeight FontWeight => EffectiveFontWeight;

    internal void SetGeometry(TextEditorGeometry geometry, LogicalBounds bounds, string? family = null, bool password = false, FontWeight weight = FontWeight.Normal)
    {
        VerifyOwnerThread();
        if (_geometry is null || _geometryAttachmentVersion != AttachmentVersion || _geometry.FontSize != geometry.FontSize || _geometryFontFamily != family || _geometryPassword != password || _geometryFontWeight != weight)
            _ensureCaretVisible = true;
        _geometry = geometry; _geometryDirty = false;
        _geometryAttachmentVersion = AttachmentVersion;
        _geometryFontFamily = family; _geometryPassword = password; _geometryFontWeight = weight;
        double inset = TextInsetFor(bounds.Width);
        double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
        if (_lastWidth != visibleWidth || _lastHeight != bounds.Height) _ensureCaretVisible = true;
        _lastWidth = visibleWidth; _lastHeight = bounds.Height;
        double caretWidth = Math.Min(1, visibleWidth);
        if (_ensureCaretVisible && geometry.TryLocate(_caret, out _, out double caretX, out _, out _))
        {
            if (caretX < _horizontalScroll) _horizontalScroll = caretX;
            else if (caretX + caretWidth > _horizontalScroll + visibleWidth) _horizontalScroll = caretX + caretWidth - visibleWidth;
        }
        _horizontalScroll = Math.Clamp(_horizontalScroll, 0, MaximumHorizontalScrollOffset(geometry.ContentWidth, visibleWidth));
        _ensureCaretVisible = false;
    }

    private static double MaximumHorizontalScrollOffset(double contentWidth, double visibleWidth) =>
        Math.Max(0, contentWidth + Math.Min(1, visibleWidth) - visibleWidth);

    internal void InvalidateTextGeometryForScaleChange()
    {
        _geometry = null;
        _geometryDirty = _ensureCaretVisible = true;
        _geometryAttachmentVersion = -1;
    }

    private double TextOriginOffset(double visibleWidth)
        => TextBoxDrawing.GetTextOriginOffset(_geometry?.ContentWidth ?? 0, visibleWidth, Alignment);

    internal void PointerDown(double x, LogicalBounds bounds, bool extend)
    {
        int position = HitPosition(x - bounds.X - TextInsetFor(bounds.Width) - TextOriginOffset(Math.Max(0, bounds.Width - 2 * TextInsetFor(bounds.Width))) + _horizontalScroll);
        if (!extend) _anchor = position;
        _caret = position; _dragAnchor = _anchor; _inputRevision++; _ensureCaretVisible = true; BreakGrouping();
    }
    internal bool PointerMove(double x, LogicalBounds bounds)
    {
        bool canSkipChange = !_ensureCaretVisible && !_geometryDirty && _geometry is not null;
        int previousAnchor = _anchor, previousCaret = _caret;
        double previousScroll = _horizontalScroll;
        object? previousGeometry = _geometry;
        _caret = HitPosition(x - bounds.X - TextInsetFor(bounds.Width) - TextOriginOffset(Math.Max(0, bounds.Width - 2 * TextInsetFor(bounds.Width))) + _horizontalScroll);
        _anchor = _dragAnchor;
        _inputRevision++;
        _ensureCaretVisible = true;
        if (canSkipChange && previousAnchor == _anchor && previousCaret == _caret &&
            ReferenceEquals(previousGeometry, _geometry) && previousScroll == _horizontalScroll && !CaretRevealMovesScroll(bounds))
        {
            return false;
        }
        return true;
    }

    private bool CaretRevealMovesScroll(LogicalBounds bounds)
    {
        if (_geometry is not { } geometry || !geometry.TryLocate(_caret, out _, out double caretX, out _, out _)) return true;
        double visibleWidth = Math.Max(0, bounds.Width - TextInsetFor(bounds.Width) * 2);
        double caretWidth = Math.Min(1, visibleWidth);
        double scroll = _horizontalScroll;
        if (caretX < scroll) scroll = caretX;
        else if (caretX + caretWidth > scroll + visibleWidth) scroll = caretX + caretWidth - visibleWidth;
        scroll = Math.Clamp(scroll, 0, MaximumHorizontalScrollOffset(geometry.ContentWidth, visibleWidth));
        return scroll != _horizontalScroll;
    }
    internal void PointerUp() { }

    internal bool HandleKey(EditorKey key, bool shift, bool control, Func<string?>? readClipboard = null,
        Action<string>? writeClipboard = null, Func<bool>? stillCurrent = null)
    {
        VerifyOwnerThread();
        switch (key)
        {
            case EditorKey.Left: if (control) MoveWord(-1, shift); else Move(-1, shift); return true;
            case EditorKey.Right: if (control) MoveWord(1, shift); else Move(1, shift); return true;
            case EditorKey.Home: MoveTo(0, shift); return true;
            case EditorKey.End: MoveTo(_text.Length, shift); return true;
            case EditorKey.SelectAll: _anchor = 0; _caret = _text.Length; _dragAnchor = _anchor; _inputRevision++; BreakGrouping(); _ensureCaretVisible = true; return true;
            case EditorKey.Backspace: if (!_isReadOnly) { if (control) DeleteWord(true); else Delete(true); } return true;
            case EditorKey.Delete: if (!_isReadOnly) { if (control) DeleteWord(false); else Delete(false); } return true;
            case EditorKey.Enter: case EditorKey.Tab: return true;
            case EditorKey.Copy: Clipboard(writeClipboard, false, stillCurrent); return true;
            case EditorKey.Cut: if (!_isReadOnly) Clipboard(writeClipboard, true, stillCurrent); return true;
            case EditorKey.Paste: if (!_isReadOnly) Paste(readClipboard, stillCurrent); return true;
            case EditorKey.Undo: if (!_isReadOnly) { bool comboOwnedUndo = Parent is ComboBox undoOwner && undoOwner.IsEditor(this); if (comboOwnedUndo) BreakGrouping(); _history?.UndoForKeyboard(); if (!comboOwnedUndo) BreakGrouping(); } return true;
            case EditorKey.Redo: if (!_isReadOnly) { bool comboOwnedRedo = Parent is ComboBox redoOwner && redoOwner.IsEditor(this); if (comboOwnedRedo) BreakGrouping(); _history?.RedoForKeyboard(); if (!comboOwnedRedo) BreakGrouping(); } return true;
            default: return false;
        }
    }

    internal bool InputCommittedText(string text)
    {
        if (_isReadOnly) return false;
        try { Validate(text); } catch (ArgumentException error) { Fail(error.Message); return false; }
        if (text.Length == 0) return false;
        return Replace(text, EditKind.Typing);
    }

    internal void ApplyHistory(EditGroup group, bool undo)
    {
        VerifyOwnerThread(); bool wasPlaceholderShown = IsPlaceholderShown;
        ComboBox? comboOwner = Parent is ComboBox historyOwner && historyOwner.IsEditor(this) ? historyOwner : null;
        ComboBox.ComboTransition? comboTransition = null;
        string historyText = group.ApplyToText(_text, undo);
        if (comboOwner is not null)
        {
            comboTransition = comboOwner.ReserveEditorText(this, historyText);
        }
        if (group.Deltas.Count != 0) AssignText(historyText, group.Deltas.Count);
        if (undo)
        {
            _anchor = group.BeforeAnchor; _caret = group.BeforeCaret;
        }
        else
        {
            _anchor = group.AfterAnchor; _caret = group.AfterCaret;
        }
        _inputRevision++;
        _dragAnchor = _anchor;
        BreakGrouping(); _geometryDirty = _ensureCaretVisible = true;
        if (comboTransition is not null) comboOwner!.CommitEditorMutation(comboTransition);
        bool ComboCurrent() => comboTransition is null || comboOwner!.IsCommittedCurrent(comboTransition);
        if (!ComboCurrent()) return;
        NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
        if (!ComboCurrent()) return;
        _textChanged?.Invoke(this, EventArgs.Empty);
        if (comboTransition is not null && ComboCurrent()) comboOwner!.CompleteEditorMutation(comboTransition);
    }

    internal void SetTextFromComboBox(string value, ComboBox.ComboTransition transition)
    {
        VerifyOwnerThread();
        Validate(value);
        if (!ReferenceEquals(Parent, transition.Owner) || !transition.Owner.IsEditor(this))
            throw new InvalidOperationException("The ComboBox no longer owns this editor.");
        SetTextCore(value, transition);
    }

    private void SetTextCore(string value, ComboBox.ComboTransition? transition)
    {
        if (string.Equals(_text, value, StringComparison.Ordinal)) return;
        bool wasPlaceholderShown = IsPlaceholderShown;
        AssignText(value);
        _anchor = _caret = value.Length;
        _dragAnchor = value.Length;
        _inputRevision++;
        UndoHistory? history = _history;
        bool historyChanged = history?.ClearSilently() == true;
        BreakGrouping();
        _geometryDirty = _ensureCaretVisible = true;
        _horizontalScroll = 0;
        ComboBox? owner = transition?.Owner;
        if (transition is not null) owner!.CommitEditorMutation(transition);
        bool Current() => transition is null || owner!.IsCommittedCurrent(transition);
        if (!Current()) return;
        if (historyChanged) { history!.PublishChanged(); if (!Current()) return; }
        NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
        if (!Current()) return;
        _textChanged?.Invoke(this, EventArgs.Empty);
        if (transition is not null && Current()) owner!.CompleteEditorMutation(transition);
    }

    private void AssignText(string value, int revisionIncrement = 1)
    {
        _text = value;
        _textRevision += revisionIncrement;
        _passwordMask = null;
    }

    private string? EffectiveFontFamily => TryGetEffective(StyleProperties.FontFamily, out var family) ? family.Value : null;
    private FontWeight EffectiveFontWeight => TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("TextBox intrinsic sizing requires a text measurement provider.");
        TextContentMetrics metrics = measure("0", EffectiveFontFamily, fontSize, wrap: false, EffectiveFontWeight);
        bool drawFrame = !TryGetEffective(StyleProperties.Appearance, out var appearance) || appearance.Value != ControlAppearance.None;
        double width = metrics.MaxContentWidth * _sizeInCharacters + (drawFrame ? 8 : 0);
        double height = metrics.LineHeight + (drawFrame ? 2 : 0);
        if (!double.IsFinite(width) || !double.IsFinite(height))
            throw new NotSupportedException("TextBox intrinsic dimensions exceed the supported logical range.");
        return new ContentMeasurement(width, width, height);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> color) ? color.Value : FrameworkStyleDefaults.Foreground;
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font) ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : FrameworkStyleDefaults.BackgroundFor(this);
        RgbColor selectionBackground = TryGetEffective(StyleProperties.TextEditorSelectionBackgroundColor,
            out EffectiveStyle<RgbColor> effectiveSelectionBackground)
            ? effectiveSelectionBackground.Value : FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue;
        string displayedText = DisplayText;
        return new TextBoxDrawing(displayedText, _placeholder, context.HasFocus, foreground, fontSize, background, selectionBackground, EffectiveFontFamily, EffectiveFontWeight,
            !TryGetEffective(StyleProperties.Appearance, out var appearance) || appearance.Value != ControlAppearance.None,
            _anchor, _caret, _horizontalScroll, _geometry ?? TextEditorGeometry.Empty, Alignment);
    }

    internal void Append(string text) => InputCommittedText(text);

    internal void Backspace() => HandleKey(EditorKey.Backspace, false, false);

    internal void FocusChanged() => BreakGrouping();

    internal void OnRemovedFromTree() { _history?.Clear(); _history = null; BreakGrouping(); }

    internal override void OnDetaching() { _history?.Clear(); _history = null; BreakGrouping(); }

    protected override void DisposeCore()
    {
        _passwordMask = null;
        _history?.Clear(); _history = null; _textChanged = null; _operationFailed = null; _submitted = null;
    }

    private int HitPosition(double x) => _geometry is null || _geometry.Lines.Count == 0 ? 0 : _geometry.HitTest(0, x);
    private void Move(int direction, bool shift)
    {
        if (!shift && _anchor != _caret) _caret = direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret);
        else _caret = direction < 0 ? TextEditor.PreviousBoundary(_text, _caret) : TextEditor.NextBoundary(_text, _caret);
        if (!shift) _anchor = _caret;
        _dragAnchor = _anchor;
        _inputRevision++;
        BreakGrouping(); _ensureCaretVisible = true;
    }
    private void MoveWord(int direction, bool shift)
    {
        int target = !shift && _anchor != _caret
            ? (direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret))
            : TextEditor.WordBoundary(_text, _caret, direction);
        MoveTo(target, shift);
    }
    private void MoveTo(int position, bool shift) { _caret = position; if (!shift) _anchor = position; _dragAnchor = _anchor; _inputRevision++; BreakGrouping(); _ensureCaretVisible = true; }
    private void Delete(bool backward)
    {
        (int start, int end) = TextEditor.DeleteRange(_text, _anchor, _caret, backward, byWord: false);
        if (start != end) ReplaceRange(start, end, string.Empty, backward ? EditKind.Backspace : EditKind.Delete);
    }
    private void DeleteWord(bool backward)
    {
        (int start, int end) = TextEditor.DeleteRange(_text, _anchor, _caret, backward, byWord: true);
        if (start != end) ReplaceRange(start, end, string.Empty, EditKind.Atomic);
    }
    private bool Replace(string inserted, EditKind kind) => ReplaceRange(Math.Min(_anchor, _caret), Math.Max(_anchor, _caret), inserted, kind);
    private bool ReplaceRange(int start, int end, string inserted, EditKind kind, bool applicationEdit = false, bool preflightHistory = false)
    {
        VerifyOwnerThread();
        if (!applicationEdit && _isReadOnly) return false;
        Validate(inserted);
        string removed = _text[start..end];
        if (_anchor != _caret) kind = EditKind.Atomic;
        if (removed.Length == 0 && inserted.Length == 0 && !applicationEdit) return false;
        if (!applicationEdit && _maxLength is int maxLength)
        {
            int ceiling = Math.Max(maxLength, _text.Length);
            int capacity = Math.Max(0, ceiling - (_text.Length - removed.Length));
            int accepted = 0;
            foreach (var element in TextElements(inserted)) { if (accepted + element.Length > capacity) break; accepted += element.Length; }
            if (accepted == 0 && inserted.Length != 0) return false;
            inserted = inserted[..accepted];
        }
        if (string.Equals(removed, inserted, StringComparison.Ordinal))
        {
            _anchor = _caret = TextEditor.SnapBoundary(_text, start + inserted.Length); _inputRevision++; BreakGrouping(); _ensureCaretVisible = true;
            _dragAnchor = _anchor;
            NotifyChanged(UiChangeKind.Paint); return false;
        }
        bool canGroup = !applicationEdit && CanGroup(kind, start, end);
        UndoHistory? admittedHistory = null;
        if (applicationEdit || preflightHistory)
        {
            admittedHistory = _history ?? new UndoHistory(this);
            if (!admittedHistory.CanAccept(removed, inserted))
            { Fail("This edit is too large to retain in the text history."); return false; }
        }
        bool wasPlaceholderShown = IsPlaceholderShown;
        string next = _text.Remove(start, end - start).Insert(start, inserted);
        ComboBox? comboOwner = Parent is ComboBox editOwner && editOwner.IsEditor(this) ? editOwner : null;
        ComboBox.ComboTransition? comboTransition = comboOwner?.ReserveEditorText(this, next);
        int beforeAnchor = _anchor, beforeCaret = _caret;
        int nextCaret = TextEditor.SnapBoundary(next, start + inserted.Length);
        var delta = new TextEditDelta(start, removed, inserted, beforeAnchor, beforeCaret, nextCaret, nextCaret);
        UndoHistory history = _history ??= admittedHistory ?? new UndoHistory(this);
        history.RecordSilently(this, delta, canGroup);
        AssignText(next);
        _anchor = _caret = nextCaret; _dragAnchor = nextCaret; _inputRevision++; _geometryDirty = _ensureCaretVisible = true;
        _lastEdit = kind; _lastEditAt = Environment.TickCount64; _groupCaret = _caret;
        if (comboTransition is not null) comboOwner!.CommitEditorMutation(comboTransition);
        bool ComboCurrent() => comboTransition is null || comboOwner!.IsCommittedCurrent(comboTransition);
        if (!ComboCurrent()) return true;
        history.PublishChanged();
        if (!ComboCurrent()) return true;
        NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
        if (!ComboCurrent()) return true;
        _textChanged?.Invoke(this, EventArgs.Empty);
        if (comboTransition is not null && ComboCurrent()) comboOwner!.CompleteEditorMutation(comboTransition);
        return true;
    }

    private void Clipboard(Action<string>? write, bool cut, Func<bool>? stillCurrent)
    {
        if (_isPassword || _anchor == _caret) return;
        if (write is null) { Fail("Clipboard access is not available in this window."); return; }
        int a = _anchor, c = _caret; string text = _text; long attachment = AttachmentVersion, inputRevision = _inputRevision;
        string selected = text[Math.Min(a,c)..Math.Max(a,c)];
        if (cut)
        {
            UndoHistory history = _history ?? new UndoHistory(this);
            if (!history.CanAccept(selected, string.Empty))
            { Fail("This edit is too large to retain in the text history."); return; }
        }
        try { write(selected); } catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
        bool Current() => !IsDisposed && AttachmentVersion == attachment && _text == text && _anchor == a && _caret == c &&
            _inputRevision == inputRevision && IsAttached;
        if (cut && Current() && (stillCurrent?.Invoke() ?? true) && Current())
            ReplaceRange(Math.Min(a,c), Math.Max(a,c), string.Empty, EditKind.Atomic);
    }

    private void Paste(Func<string?>? read, Func<bool>? stillCurrent)
    {
        if (read is null) { Fail("Clipboard access is not available in this window."); return; }
        int a = _anchor, c = _caret; string text = _text; long attachment = AttachmentVersion, inputRevision = _inputRevision;
        string? value;
        try { value = read(); } catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
        bool Current() => !IsDisposed && IsAttached && AttachmentVersion == attachment && _text == text && _anchor == a && _caret == c &&
            _inputRevision == inputRevision;
        if (value is null || value.Length == 0 || !Current() || !(stillCurrent?.Invoke() ?? true) || !Current()) return;
        value = value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
        try { Validate(value); } catch (ArgumentException error) { Fail(error.Message); return; }
        if (value.Length != 0) Replace(value, EditKind.Atomic);
    }

    private bool CanGroup(EditKind kind, int start, int end) => kind != EditKind.Atomic && _anchor == _caret &&
        Environment.TickCount64 - _lastEditAt <= 1000 && _lastEdit == kind && _groupCaret == (kind == EditKind.Backspace ? end : start);
    private long _lastEditAt; private int _groupCaret; private EditKind _lastEdit;
    private void BreakGrouping() { _lastEdit = EditKind.None; _lastEditAt = 0; }
    private void Fail(string message) => _operationFailed?.Invoke(this, new TextBoxOperationFailedEventArgs(message));
    private static IEnumerable<string> TextElements(string value)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(value);
        while (e.MoveNext()) yield return e.GetTextElement();
    }
    private enum EditKind { None, Atomic, Typing, Backspace, Delete }

    private bool IsPlaceholderShown => _text.Length == 0 && _placeholder.Length != 0;

    private void NotifyPlaceholderAwareChange(UiChangeKind kind, bool wasPlaceholderShown)
    {
        if (wasPlaceholderShown != IsPlaceholderShown) kind |= UiChangeKind.Style;
        NotifyChanged(kind);
    }

    internal static void Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c)) { if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) throw new ArgumentException("Text must contain well-formed UTF-16.", nameof(value)); }
            else if (char.IsLowSurrogate(c)) throw new ArgumentException("Text must contain well-formed UTF-16.", nameof(value));
            else if (char.IsControl(c) || c is '\u2028' or '\u2029') throw new ArgumentException("TextBox does not accept control characters or Unicode line separators.", nameof(value));
        }
    }
}

public sealed class TextBoxOperationFailedEventArgs(string message) : EventArgs
{
    public string Message { get; } = message ?? throw new ArgumentNullException(nameof(message));
}

internal sealed record TextBoxDrawing(string Text, string Placeholder, bool HasFocus, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    RgbColor SelectionBackgroundColor, string? FontFamily = null, FontWeight FontWeight = FontWeight.Normal, bool DrawFrame = true, int Anchor = 0, int Caret = 0, double ScrollX = 0, TextEditorGeometry? Geometry = null,
    TextAlignment Alignment = TextAlignment.Left) : ControlDrawing
{
    internal TextBoxDrawing(string Text, string Placeholder, bool HasFocus, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor)
        : this(Text, Placeholder, HasFocus, Foreground, FontSize, BackgroundColor,
            FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue) { }

    private static readonly RgbColor Border = new(112, 112, 112);
    private static readonly RgbColor FocusBorder = new(208, 208, 208);

    internal static double GetTextOriginOffset(double textWidth, double contentWidth, TextAlignment alignment)
    {
        if (textWidth > contentWidth) return 0;
        double spare = Math.Max(0, contentWidth - textWidth - Math.Min(1, contentWidth));
        return alignment switch
        {
            TextAlignment.Center => spare / 2,
            TextAlignment.Right => spare,
            _ => 0
        };
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        var border = HasFocus ? FocusBorder : Border;
        double edge = DrawFrame ? Math.Min(1, Math.Min(width, height)) : 0;
        if (edge > 0)
        {
            context.FillRectangle(new LogicalBounds(0, 0, width, edge), border);
            if (height > edge) context.FillRectangle(new LogicalBounds(0, height - edge, width, edge), border);
            if (width > edge && height > 2 * edge)
            {
                context.FillRectangle(new LogicalBounds(0, edge, edge, height - 2 * edge), border);
                context.FillRectangle(new LogicalBounds(width - edge, edge, edge, height - 2 * edge), border);
            }
        }

        double inset = DrawFrame ? Math.Min(4, width / 2) : 0;
        double contentWidth = Math.Max(0, width - 2 * inset);
        double contentHeight = Math.Max(0, height - 2 * edge);
        var contentBounds = new LogicalBounds(inset, edge, contentWidth, contentHeight);
        if (Text.Length == 0 && Placeholder.Length != 0)
            context.DrawText(Placeholder, FontFamily, FontSize, Foreground, contentBounds, alignment: Alignment, fontWeight: FontWeight);
        double offset = GetTextOriginOffset(Geometry?.ContentWidth ?? 0, contentWidth, Alignment);
        if (Geometry is { } geometry) context.DrawTextEditor(geometry, Text, Anchor, Caret, ScrollX - offset, 0, Foreground,
            SelectionBackgroundColor, contentBounds, HasFocus);
        else context.DrawEditableTextLine(Text, FontSize, Foreground, contentBounds, HasFocus, FontFamily, FontWeight);
    }
}
