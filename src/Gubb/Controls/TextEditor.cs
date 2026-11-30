using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed class TextEditorOperationFailedEventArgs(string message) : EventArgs
{
    public string Message { get; } = message ?? throw new ArgumentNullException(nameof(message));
}

/// <summary>A multiline plain-text editor with a private undo history by default. Pass a shared history to coordinate undo, or <see langword="null"/> to disable undo.</summary>
public sealed class TextEditor : Control
{
    private string _text = string.Empty;
    private string _placeholder = string.Empty;
    private readonly UndoHistory? _undoHistory;
    private bool _richTypingBold;
    private bool _richTypingBoldOverride;
    private IReadOnlyList<(int Start, int Length)> _richBoldRuns = Array.Empty<(int, int)>();
    private RichTextHistory? _richHistory;
    private int _anchor, _caret;
    private int _caretVisualLine = -1;
    private long _lastEditAt;
    private int _groupCaret;
    private EditKind _lastEdit;
    private bool _ensureCaretVisible = true;
    private double? _preferredCaretX;
    private bool _isReadOnly, _wordWrap;
    private bool _showVerticalScrollBar;
    private bool _showHorizontalScrollBar;
    private long _scrollBarLayoutRevision;
    private double _geometryWidth = -1;
    private int? _maxLength;
    private TextEditorHighlighting? _highlighting;
    private TextEditorHighlighting? _effectiveHighlighting;
    private TextEditorHighlightingPalette _themePalette = TextEditorHighlightingPalette.Light;
    private TextEditorHighlightingSnapshot? _highlightingSnapshot;
    private string? _highlightingDiagnostic;
    private bool _geometryDirty = true;
    private double? _geometryFontSize;
    private long _accessibilityRevision;
    private long _inputRevision;
    private long _textRevision;
    private double _lastWidth = -1, _lastHeight = -1;
    private EventHandler? _textChanged;
    private EventHandler<TextEditorOperationFailedEventArgs>? _operationFailed;

    /// <summary>Creates a multiline editor with a fresh private undo history.</summary>
    public TextEditor() : this(null)
    {
        _undoHistory = new UndoHistory(this);
    }

    /// <summary>Creates a multiline editor using the supplied undo history, or without undo when <paramref name="undoHistory"/> is <see langword="null"/>.</summary>
    public TextEditor(UndoHistory? undoHistory)
    {
        _undoHistory = undoHistory;
        Tag = "textarea";
    }

    internal static TextEditor CreateRichTextProof()
    {
        var editor = new TextEditor(null)
        {
            _richHistory = new RichTextHistory()
        };
        return editor;
    }

    internal IReadOnlyList<(int Start, int Length)> RichTextBoldRuns
    {
        get { VerifyUsable(); return _richBoldRuns; }
    }
    internal IReadOnlyList<(int Start, int Length)>? StyledBoldRunsForLayout =>
        IsRichTextMode && _richBoldRuns.Count != 0 ? _richBoldRuns : null;

    internal RichTextDocumentSnapshot CaptureRichTextDocument()
    {
        VerifyUsable();
        EnsureRichTextMode();
        return RichTextDocumentSnapshot.FromImmutableRuns(_text, _richBoldRuns);
    }

    internal void LoadRichTextDocument(RichTextDocumentSnapshot snapshot)
    {
        VerifyUsable();
        EnsureRichTextMode();
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateText(snapshot.Text, nameof(snapshot));
        IReadOnlyList<(int Start, int Length)> runs = ValidateRichTextRuns(snapshot.Text, snapshot.BoldRuns);
        bool textChanged = !string.Equals(_text, snapshot.Text, StringComparison.Ordinal);
        bool wasPlaceholderShown = IsPlaceholderShown;
        _richHistory!.Clear();
        _text = snapshot.Text;
        if (textChanged) unchecked { _textRevision++; }
        _richBoldRuns = runs;
        _richTypingBoldOverride = false;
        _richTypingBold = InheritedBoldAt(0);
        _anchor = _caret = 0;
        _caretVisualLine = -1;
        _preferredCaretX = null;
        _horizontalScroll = _verticalScroll = 0;
        _ensureCaretVisible = true;
        _geometryDirty = true;
        ResetGrouping();
        unchecked { _accessibilityRevision++; _inputRevision++; }
        RefreshHighlightingSnapshot();
        if (textChanged)
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            _textChanged?.Invoke(this, EventArgs.Empty);
        }
        else NotifyChanged(UiChangeKind.Paint);
    }

    internal void ToggleRichTextBold()
    {
        VerifyUsable();
        EnsureRichTextMode();
        if (_isReadOnly) return;
        RichTextEditorState before = CaptureRichTextState();
        int start = Math.Min(_anchor, _caret), end = Math.Max(_anchor, _caret);
        IReadOnlyList<(int Start, int Length)> nextRuns = _richBoldRuns;
        bool nextTypingBold = _richTypingBold;
        bool nextTypingBoldOverride = _richTypingBoldOverride;
        if (start == end)
        {
            nextTypingBold = !EffectiveTypingBold;
            nextTypingBoldOverride = true;
        }
        else
        {
            bool fullyBold = CoversRange(_richBoldRuns, start, end);
            nextRuns = fullyBold
                ? SubtractBoldRange(_text, _richBoldRuns, start, end)
                : NormaliseBoldRuns(_text, _richBoldRuns.Append((start, end - start)));
        }
        var after = new RichTextEditorState(RichTextDocumentSnapshot.FromImmutableRuns(_text, nextRuns), _anchor, _caret,
            nextTypingBold, nextTypingBoldOverride);
        if (!CanRecordRichState(before, after))
        { Fail("This format change is too large to retain in the rich-text history."); return; }
        _richBoldRuns = nextRuns;
        _richTypingBold = nextTypingBold;
        _richTypingBoldOverride = nextTypingBoldOverride;
        RecordRichState(before, after);
        _geometryDirty = true;
        _ensureCaretVisible = true;
        unchecked { _inputRevision++; _accessibilityRevision++; }
        ResetGrouping();
        NotifyChanged(UiChangeKind.Paint);
    }

    internal void ValidateHistoryOwnerThread(int ownerThreadId) => _undoHistory?.ValidateProspectiveOwnerThread(ownerThreadId);

    /// <summary>Gets or sets whether user input is prevented from editing the text.</summary>
    public bool IsReadOnly
    {
        get { VerifyUsable(); return _isReadOnly; }
        set
        {
            VerifyUsable();
            if (_isReadOnly == value) return;
            _isReadOnly = value;
            unchecked { _inputRevision++; }
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets the maximum number of UTF-16 code units accepted from user input, with each CRLF pair counted as one; null permits unlimited input.</summary>
    public int? MaxLength
    {
        get { VerifyUsable(); return _maxLength; }
        set
        {
            VerifyUsable();
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_maxLength == value) return;
            _maxLength = value;
            unchecked { _inputRevision++; }
            ResetGrouping();
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets whether the editor wraps visual rows at its text viewport width.</summary>
    public bool WordWrap
    {
        get { VerifyUsable(); return _wordWrap; }
        set
        {
            VerifyUsable();
            if (_wordWrap == value) return;
            _wordWrap = value;
            unchecked { _scrollBarLayoutRevision++; }
            _geometryDirty = true;
            _geometryWidth = -1;
            _placeholderGeometry = null;
            _placeholderGeometryFontSize = -1;
            _horizontalScroll = 0;
            _preferredCaretX = null;
            _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.State);
        }
    }

    public string Text
    {
        get { VerifyUsable(); return _text; }
        set => SetDocumentText(value, nameof(value), resetIfUnchanged: false);
    }

    /// <summary>Loads a document and resets undo, redo, typing grouping, selection, caret and scroll, even when the text is unchanged.</summary>
    /// <remarks>
    /// This clears the entire supplied history if the editor shares one. It uses the same text and owner-thread rules as
    /// <see cref="Text"/> and applies regardless of <see cref="IsReadOnly"/> and <see cref="MaxLength"/>.
    /// <see cref="TextChanged"/> is raised only when the text changes.
    /// </remarks>
    public void ResetDocument(string text) => SetDocumentText(text, nameof(text), resetIfUnchanged: true);

    /// <summary>Gets the lower UTF-16 offset of the current selection.</summary>
    public int SelectionStart { get { VerifyUsable(); return Math.Min(_anchor, _caret); } }

    /// <summary>Gets the number of UTF-16 code units in the current selection.</summary>
    public int SelectionLength { get { VerifyUsable(); return Math.Abs(_caret - _anchor); } }

    /// <summary>Selects a range whose endpoints are text-element boundaries.</summary>
    public void Select(int start, int length)
    {
        VerifyUsable();
        if (start < 0 || length < 0 || start > _text.Length || length > _text.Length - start)
            throw new ArgumentOutOfRangeException(start < 0 || start > _text.Length ? nameof(start) : nameof(length));
        int end = start + length;
        if (!AreTextElementBoundaries(_text, start, end))
            throw new ArgumentException("Selection endpoints must be text-element boundaries.");
        int previousAnchor = _anchor, previousCaret = _caret;
        _anchor = start; _caret = end; _caretVisualLine = -1; _preferredCaretX = null;
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        ResetGrouping(); _ensureCaretVisible = true;
        NotifyChanged(UiChangeKind.Paint);
    }

    /// <summary>Replaces the selection programmatically, regardless of read-only and maximum-length settings.</summary>
    public void ReplaceSelection(string text)
    {
        VerifyUsable();
        ValidateText(text, nameof(text));
        int start = Math.Min(_anchor, _caret), end = Math.Max(_anchor, _caret);
        ReplaceRange(start, end, text, EditKind.Atomic, enforceMaxLength: false, textAlreadyValidated: true);
    }

    /// <summary>Gets or sets the syntax highlighting definition used to colour editor text.</summary>
    public TextEditorHighlighting? Highlighting
    {
        get { VerifyUsable(); return _highlighting; }
        set
        {
            VerifyUsable();
            if (ReferenceEquals(_highlighting, value) && _highlightingDiagnostic is null) return;
            if (value?.FollowsTheme == true)
                _themePalette = FindThemePalette() ?? value.InitialPalette;
            TextEditorHighlighting? effective = value?.ForPalette(_themePalette);
            TextEditorHighlightingSnapshot? snapshot = effective?.CreateSnapshot(_text);
            _highlighting = value;
            _effectiveHighlighting = effective;
            _highlightingSnapshot = snapshot;
            _highlightingDiagnostic = snapshot?.Diagnostic;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    /// <summary>Gets the current highlighting fallback diagnostic, if the definition could not be applied.</summary>
    public string? HighlightingDiagnostic
    {
        get { VerifyUsable(); return _highlightingDiagnostic; }
    }

    public event EventHandler? TextChanged
    {
        add { VerifyOwnerThread(); _textChanged += value; }
        remove { VerifyOwnerThread(); _textChanged -= value; }
    }

    internal long TextPublicationRevision => _textRevision;
    public event EventHandler<TextEditorOperationFailedEventArgs>? OperationFailed
    {
        add { VerifyOwnerThread(); _operationFailed += value; }
        remove { VerifyOwnerThread(); _operationFailed -= value; }
    }
    internal int Anchor => _anchor;
    internal int Caret => _caret;
    internal long TextRevision => _accessibilityRevision;
    internal long InputRevision => _inputRevision;
    internal long AccessibilityRevision => _accessibilityRevision;
    internal double HorizontalScroll => _horizontalScroll;
    internal double VerticalScroll => _verticalScroll;
    internal object? TextGeometryIdentity => _geometry;
    internal object TextLayoutIdentity => (_wordWrap, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled);
    internal TextEditorGeometry? AccessibilityGeometry => _geometry;
    internal int AccessibilityCaretVisualLine => _caretVisualLine;
    internal double AccessibilityHorizontalScroll => _horizontalScroll;
    internal double AccessibilityVerticalScroll => _verticalScroll;
    internal long ScrollBarLayoutRevision => _scrollBarLayoutRevision;
    internal bool HorizontalScrollBarGutterEnabled => _showHorizontalScrollBar && !_wordWrap;
    internal ThemeAppearance TestingThemeAppearance => FindThemeAppearance();
    internal string TestingHighlightingProfile => _highlighting is null ? "off" :
        _effectiveHighlighting?.IsBuiltIn == true ? "built-in" : "custom";
    internal TextEditorHighlightingPalette? TestingHighlightingPalette =>
        _effectiveHighlighting?.IsBuiltIn == true ? _effectiveHighlighting.BuiltInPalette : null;
    internal bool TryGetTestingHighlightingForeground(int utf16Index, out RgbColor foreground)
    {
        if (_highlightingSnapshot is { } snapshot && snapshot.TryGetForeground(utf16Index, out foreground)) return true;
        foreground = default;
        return false;
    }
    /// <summary>Gets or sets whether this editor reserves a themed vertical scrollbar gutter and shows the bar when its document overflows.</summary>
    /// <remarks>The default is <see langword="false"/>. When enabled, the gutter remains reserved for short documents so wrapping does not change when content starts to overflow.</remarks>
    public bool ShowVerticalScrollBar
    {
        get { VerifyUsable(); return _showVerticalScrollBar; }
        set
        {
            VerifyUsable();
            if (_showVerticalScrollBar == value) return;
            _showVerticalScrollBar = value;
            unchecked { _scrollBarLayoutRevision++; }
            _geometryDirty = true;
            _geometryWidth = -1;
            _placeholderGeometry = null;
            _placeholderGeometryFontSize = -1;
            _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.State);
        }
    }
    /// <summary>Gets or sets whether this editor reserves and shows a horizontal scrollbar for overflowing unwrapped text.</summary>
    /// <remarks>The default is <see langword="false"/>. When enabled, the gutter remains reserved while unwrapped; Word Wrap hides the bar and returns that space to the text viewport.</remarks>
    public bool ShowHorizontalScrollBar
    {
        get { VerifyUsable(); return _showHorizontalScrollBar; }
        set
        {
            VerifyUsable();
            if (_showHorizontalScrollBar == value) return;
            bool gutterWasEnabled = HorizontalScrollBarGutterEnabled;
            _showHorizontalScrollBar = value;
            if (gutterWasEnabled == HorizontalScrollBarGutterEnabled) return;
            unchecked { _scrollBarLayoutRevision++; }
            _geometryDirty = true;
            _geometryWidth = -1;
            _placeholderGeometry = null;
            _placeholderGeometryFontSize = -1;
            _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.State);
        }
    }
    internal LogicalBounds GetTextBounds(LogicalBounds bounds) =>
        TextEditorDrawing.TextBounds(bounds, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled);
    internal LogicalBounds GetVerticalScrollBarTrackBounds(LogicalBounds bounds) =>
        TextEditorDrawing.VerticalScrollBarTrackBounds(bounds, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled);
    internal LogicalBounds GetHorizontalScrollBarTrackBounds(LogicalBounds bounds) =>
        TextEditorDrawing.HorizontalScrollBarTrackBounds(bounds, HorizontalScrollBarGutterEnabled, _showVerticalScrollBar);
    internal LogicalBounds GetSharedScrollBarCornerBounds(LogicalBounds bounds) =>
        TextEditorDrawing.SharedScrollBarCornerBounds(bounds, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled);
    internal double TextViewportWidth(LogicalBounds bounds) => Math.Max(0, GetTextBounds(bounds).Width - 1);
    internal double TextViewportHeight(LogicalBounds bounds) => Math.Max(0, GetTextBounds(bounds).Height);
    internal void MarkGeometryDirty()
    {
        _geometryDirty = true;
        _geometry = null;
        _placeholderGeometry = null;
        _horizontalScroll = 0;
    }
    internal void ScrollAccessibilityRange(int start, int preferredVisualLine, bool alignBottom)
    {
        VerifyUsable();
        if (_geometry is null || !_geometry.TryLocate(start, out _, out double x, out double y, out double lineHeight, preferredVisualLine)) return;
        double viewportHeight = TextViewportHeight(new LogicalBounds(0, 0, _lastWidth, _lastHeight));
        if (alignBottom) y += lineHeight - viewportHeight;
        _verticalScroll = Math.Clamp(y, 0, Math.Max(0, _geometry.ContentHeight - viewportHeight));
        _horizontalScroll = _wordWrap ? 0 : Math.Clamp(x, 0, Math.Max(0, _geometry.ContentWidth - TextViewportWidth(new LogicalBounds(0, 0, _lastWidth, _lastHeight))));
        _ensureCaretVisible = false;
        NotifyChanged(UiChangeKind.Paint);
    }
    internal void SelectAccessibilityRange(int start, int length, int preferredVisualLine)
    {
        VerifyUsable();
        if (start < 0 || length < 0 || start > _text.Length || length > _text.Length - start)
            throw new ArgumentOutOfRangeException(start < 0 || start > _text.Length ? nameof(start) : nameof(length));
        int end = start + length;
        if (!AreTextElementBoundaries(_text, start, end))
            throw new ArgumentException("Selection endpoints must be text-element boundaries.");
        int previousAnchor = _anchor, previousCaret = _caret;
        _anchor = start; _caret = end;
        _caretVisualLine = LocateVisualLine(end, preferredVisualLine);
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        ResetGrouping(); _preferredCaretX = null; _ensureCaretVisible = true;
        NotifyChanged(UiChangeKind.Paint);
    }
    internal bool NeedsGeometry => _geometryDirty;
    internal double FontSize => TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.FontSizeFor(this);
    internal FontWeight FontWeight => TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> value) ? value.Value : FontWeight.Normal;
    private FontWeight _geometryWeight = FontWeight.Normal, _placeholderGeometryWeight = FontWeight.Normal;
    internal bool NeedsGeometryFor(double fontSize, double availableWidth, FontWeight weight = FontWeight.Normal) => _geometryDirty || _geometry is null || _geometry.FontSize != fontSize || _geometryWeight != weight ||
        _geometryAttachmentVersion != AttachmentVersion || (_wordWrap && _geometryWidth != availableWidth);

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyUsable();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> color)
            ? color.Value : FrameworkStyleDefaults.Foreground;
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg)
            ? bg.Value : FrameworkStyleDefaults.TextEditorBackground.Value.Value;
        StyleProperty<RgbColor> frameProperty = context.HasFocus
            ? StyleProperties.TextEditorFocusFrameColor : StyleProperties.TextEditorFrameColor;
        RgbColor frame = Effective(frameProperty);
        bool hasFarEdge = TryGetEffective(StyleProperties.TextEditorFarEdgeColor, out EffectiveStyle<RgbColor?> farEdgeStyle) &&
            farEdgeStyle.Value is not null;
        bool authoredFarEdge = hasFarEdge && DrawingStyleCapture.IsAuthored(this, StyleProperties.TextEditorFarEdgeColor);
        bool authoredPrimary = hasFarEdge && DrawingStyleCapture.IsAuthored(this, frameProperty);
        bool authoredBorder = hasFarEdge && DrawingStyleCapture.HasAuthoredBorder(this);
        RgbColor? farEdge = hasFarEdge && (!(authoredPrimary || authoredBorder) || authoredFarEdge)
            ? farEdgeStyle.Value : null;
        RgbColor selection = Effective(StyleProperties.TextEditorSelectionBackgroundColor);
        var scrollBarPaint = new ScrollBarPaintStyle(
            TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> thumbWidth) ? thumbWidth.Value : null,
            TryGetEffective(StyleProperties.ScrollBarThumbRadius, out EffectiveStyle<double?> thumbRadius) ? thumbRadius.Value : null,
            TryGetEffective(StyleProperties.ScrollBarThumbColor, out EffectiveStyle<RgbColor?> thumbColour) ? thumbColour.Value : null,
            TryGetEffective(StyleProperties.ScrollBarTrackColor, out EffectiveStyle<RgbaColor?> trackColour) ? trackColour.Value : null);
        return new TextEditorDrawing(_text, _anchor, _caret, context.HasFocus, foreground, background, frame, selection,
            _horizontalScroll, _verticalScroll, _geometry ?? TextEditorGeometry.Empty,
            _text.Length == 0 ? _placeholder : string.Empty, _placeholderGeometry, _highlightingSnapshot, _caretVisualLine,
            _showVerticalScrollBar, HorizontalScrollBarGutterEnabled, background, foreground,
            context.CompiledScrollBarFace, farEdge, scrollBarPaint);
    }

    private RgbColor Effective(StyleProperty<RgbColor> property) => TryGetEffective(property, out EffectiveStyle<RgbColor> value) ? value.Value : property.InitialValue;

    private double _horizontalScroll, _verticalScroll;
    private TextEditorGeometry? _geometry;
    private TextEditorGeometry? _placeholderGeometry;
    private long _geometryAttachmentVersion = -1, _placeholderGeometryAttachmentVersion = -1;
    private double _placeholderGeometryFontSize = -1;
    private double _placeholderGeometryWidth = -1;
    private bool _placeholderGeometryWordWrap;

    /// <summary>Gets or sets display-only text shown while <see cref="Text"/> is empty.</summary>
    public string Placeholder
    {
        get { VerifyUsable(); return _placeholder; }
        set
        {
            VerifyUsable(); ValidateText(value, nameof(value));
            if (string.Equals(_placeholder, value, StringComparison.Ordinal)) return;
            bool wasPlaceholderShown = IsPlaceholderShown;
            _placeholder = value;
            _placeholderGeometry = null;
            _placeholderGeometryFontSize = -1;
            NotifyPlaceholderAwareChange(UiChangeKind.Paint, wasPlaceholderShown);
        }
    }

    internal bool NeedsPlaceholderGeometryFor(double fontSize, double availableWidth, bool wrap, FontWeight weight = FontWeight.Normal) =>
        _text.Length == 0 && _placeholder.Length != 0 && (_placeholderGeometry is null || _placeholderGeometryFontSize != fontSize ||
            _placeholderGeometryAttachmentVersion != AttachmentVersion || _placeholderGeometryWeight != weight || _placeholderGeometryWordWrap != wrap || wrap && _placeholderGeometryWidth != availableWidth);

    internal void SetPlaceholderGeometry(TextEditorGeometry geometry, double fontSize, double availableWidth, bool wrap, FontWeight weight = FontWeight.Normal)
    {
        VerifyUsable();
        _placeholderGeometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
        _placeholderGeometryFontSize = fontSize;
        _placeholderGeometryWeight = weight;
        _placeholderGeometryWidth = availableWidth;
        _placeholderGeometryWordWrap = wrap;
        _placeholderGeometryAttachmentVersion = AttachmentVersion;
    }

    internal void SetGeometry(TextEditorGeometry geometry, LogicalBounds bounds, double availableWidth, FontWeight weight = FontWeight.Normal)
    {
        VerifyUsable();
        ArgumentNullException.ThrowIfNull(geometry);
        if (_geometryFontSize != geometry.FontSize || _geometryWeight != weight || _geometryAttachmentVersion != AttachmentVersion)
            _ensureCaretVisible = true;
        _geometry = geometry;
        _geometryWeight = weight;
        _geometryWidth = availableWidth;
        _geometryFontSize = geometry.FontSize;
        _geometryAttachmentVersion = AttachmentVersion;
        _geometryDirty = false;
        if (_caretVisualLine >= 0) _caretVisualLine = LocateVisualLine(_caret, _caretVisualLine);
        UpdateGeometryBounds(bounds);
    }

    internal void InvalidateTextGeometryForScaleChange()
    {
        _geometryDirty = true;
        _geometry = null;
        _placeholderGeometry = null;
        _placeholderGeometryFontSize = -1;
        _placeholderGeometryWidth = -1;
        _geometryAttachmentVersion = -1;
        _placeholderGeometryAttachmentVersion = -1;
        _ensureCaretVisible = true;
    }

    internal void UpdateGeometryBounds(LogicalBounds bounds)
    {
        if (_geometry is null) return;
        TextEditorGeometry geometry = _geometry;
        double visibleWidth = TextViewportWidth(bounds);
        double visibleHeight = TextViewportHeight(bounds);
        _lastWidth = bounds.Width; _lastHeight = bounds.Height;
        double x = _horizontalScroll, y = _verticalScroll;
        if (_ensureCaretVisible && visibleWidth > 0 && visibleHeight > 0 &&
            geometry.TryLocate(_caret, out _, out double caretX, out double caretY, out double lineHeight, _caretVisualLine))
        {
            if (caretX < x) x = caretX;
            else if (caretX > x + visibleWidth) x = caretX - visibleWidth;
            if (caretY < y) y = caretY;
            else if (caretY + lineHeight > y + visibleHeight) y = caretY + lineHeight - visibleHeight;
        }
        _horizontalScroll = _wordWrap ? 0 : Math.Clamp(x, 0, Math.Max(0, geometry.ContentWidth - visibleWidth));
        _verticalScroll = Math.Clamp(y, 0, Math.Max(0, geometry.ContentHeight - visibleHeight));
        if (visibleWidth > 0 && visibleHeight > 0) _ensureCaretVisible = false;
    }

    internal void PointerDown(double x, double y, LogicalBounds bounds, bool extend)
    {
        VerifyUsable();
        double hitX = x - bounds.X - 1;
        if (_showVerticalScrollBar || HorizontalScrollBarGutterEnabled) hitX = Math.Min(hitX, TextViewportWidth(bounds));
        double hitY = y - bounds.Y - 1 + _verticalScroll;
        double viewportHeight = TextViewportHeight(bounds);
        if (HorizontalScrollBarGutterEnabled && viewportHeight > 0)
            hitY = Math.Min(hitY, Math.BitDecrement(_verticalScroll + viewportHeight));
        (int position, int visualLine) = HitLocation(hitX + _horizontalScroll, hitY);
        int previousAnchor = _anchor, previousCaret = _caret;
        if (extend) _caret = position;
        else _anchor = _caret = position;
        _caretVisualLine = visualLine;
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        _preferredCaretX = null; _ensureCaretVisible = true; ResetGrouping();
    }

    internal bool PointerMove(double x, double y, LogicalBounds bounds)
    {
        VerifyUsable();
        bool canSkipChange = !_ensureCaretVisible && !_geometryDirty && _geometry is not null;
        int previousAnchor = _anchor, previousCaret = _caret;
        int previousVisualLine = _caretVisualLine;
        double previousHorizontalScroll = _horizontalScroll, previousVerticalScroll = _verticalScroll;
        TextEditorGeometry? previousGeometry = _geometry;
        double hitX = x - bounds.X - 1;
        if (_showVerticalScrollBar || HorizontalScrollBarGutterEnabled) hitX = Math.Min(hitX, TextViewportWidth(bounds));
        double hitY = y - bounds.Y - 1 + _verticalScroll;
        double viewportHeight = TextViewportHeight(bounds);
        if (HorizontalScrollBarGutterEnabled && viewportHeight > 0)
            hitY = Math.Min(hitY, Math.BitDecrement(_verticalScroll + viewportHeight));
        (_caret, _caretVisualLine) = HitLocation(hitX + _horizontalScroll, hitY);
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        _preferredCaretX = null; _ensureCaretVisible = true;
        if (canSkipChange && previousAnchor == _anchor && previousCaret == _caret && previousVisualLine == _caretVisualLine &&
            ReferenceEquals(previousGeometry, _geometry) && previousHorizontalScroll == _horizontalScroll &&
            previousVerticalScroll == _verticalScroll && !CaretRevealMovesScroll(bounds))
        {
            return false;
        }
        return true;
    }

    private bool CaretRevealMovesScroll(LogicalBounds bounds)
    {
        if (_geometry is not { } geometry) return true;
        double visibleWidth = TextViewportWidth(bounds), visibleHeight = TextViewportHeight(bounds);
        if (visibleWidth <= 0 || visibleHeight <= 0 ||
            !geometry.TryLocate(_caret, out _, out double caretX, out double caretY, out double lineHeight, _caretVisualLine)) return true;
        double horizontal = _horizontalScroll, vertical = _verticalScroll;
        if (caretX < horizontal) horizontal = caretX;
        else if (caretX > horizontal + visibleWidth) horizontal = caretX - visibleWidth;
        if (caretY < vertical) vertical = caretY;
        else if (caretY + lineHeight > vertical + visibleHeight) vertical = caretY + lineHeight - visibleHeight;
        horizontal = _wordWrap ? 0 : Math.Clamp(horizontal, 0, Math.Max(0, geometry.ContentWidth - visibleWidth));
        vertical = Math.Clamp(vertical, 0, Math.Max(0, geometry.ContentHeight - visibleHeight));
        return horizontal != _horizontalScroll || vertical != _verticalScroll;
    }

    internal bool TryGetWordRangeAtPointer(double x, double y, LogicalBounds bounds, out int start, out int length)
    {
        start = length = 0;
        if (_geometry is not { Lines.Count: > 0 } geometry || string.IsNullOrEmpty(_text)) return false;
        double hitX = x - bounds.X - 1 + _horizontalScroll;
        double hitY = y - bounds.Y - 1 + _verticalScroll;
        if (_showVerticalScrollBar || HorizontalScrollBarGutterEnabled) hitX = Math.Min(hitX, TextViewportWidth(bounds) + _horizontalScroll);
        double viewportHeight = TextViewportHeight(bounds);
        if (HorizontalScrollBarGutterEnabled && viewportHeight > 0)
            hitY = Math.Min(hitY, Math.BitDecrement(_verticalScroll + viewportHeight));
        int lineIndex = (int)Math.Floor(hitY / Math.Max(1, geometry.LineHeight));
        if ((uint)lineIndex >= (uint)geometry.Lines.Count) return false;
        TextEditorLineGeometry line = geometry.Lines[lineIndex];
        int cell = CellAt(line.Positions, hitX);
        if (cell < 0 || cell + 1 >= line.Boundaries.Count || line.Boundaries[cell] >= line.End) return false;
        (start, length) = WordRangeAt(_text, line.Boundaries[cell]);
        return length > 0;
    }

    private static int CellAt(IReadOnlyList<double> positions, double x)
    {
        for (int i = 0; i + 1 < positions.Count; i++)
        {
            double left = Math.Min(positions[i], positions[i + 1]);
            double right = Math.Max(positions[i], positions[i + 1]);
            if (x >= left && x < right) return i;
        }
        return -1;
    }

    internal void Wheel(double horizontal, double vertical, LogicalBounds bounds)
    {
        VerifyUsable();
        double lineHeight = _geometry?.LineHeight ?? 18;
        ScrollByWheelDistance(-horizontal * 24, -vertical * lineHeight * 3, bounds);
    }

    internal void WheelDistance(double horizontalDistance, double verticalDistance, LogicalBounds bounds) =>
        ScrollByWheelDistance(horizontalDistance, verticalDistance, bounds);

    internal void SetVerticalScrollOffset(double value)
    {
        VerifyUsable();
        if (!double.IsFinite(value)) return;
        double next = Math.Clamp(value, 0, Math.Max(0, (_geometry?.ContentHeight ?? 0) -
            TextViewportHeight(new LogicalBounds(0, 0, _lastWidth, _lastHeight))));
        if (next == _verticalScroll) return;
        _verticalScroll = next;
        _ensureCaretVisible = false;
        NotifyChanged(UiChangeKind.Paint);
    }

    internal void SetHorizontalScrollOffset(double value)
    {
        VerifyUsable();
        if (!double.IsFinite(value) || _wordWrap) return;
        double next = Math.Clamp(value, 0, Math.Max(0, (_geometry?.ContentWidth ?? 0) -
            TextViewportWidth(new LogicalBounds(0, 0, _lastWidth, _lastHeight))));
        if (next == _horizontalScroll) return;
        _horizontalScroll = next;
        _ensureCaretVisible = false;
        NotifyChanged(UiChangeKind.Paint);
    }

    private void ScrollByWheelDistance(double horizontalDistance, double verticalDistance, LogicalBounds bounds)
    {
        VerifyUsable();
        if (!double.IsFinite(horizontalDistance) || !double.IsFinite(verticalDistance) ||
            horizontalDistance == 0 && verticalDistance == 0) return;
        _horizontalScroll = _wordWrap ? 0 : Math.Clamp(_horizontalScroll + horizontalDistance, 0,
            Math.Max(0, (_geometry?.ContentWidth ?? 0) - TextViewportWidth(bounds)));
        _verticalScroll = Math.Clamp(_verticalScroll + verticalDistance, 0,
            Math.Max(0, (_geometry?.ContentHeight ?? 0) - TextViewportHeight(bounds)));
        _ensureCaretVisible = false;
    }

    internal bool HandleKey(EditorKey key, bool shift, bool control, Func<string?>? readClipboard = null, Action<string>? writeClipboard = null)
    {
        VerifyUsable();
        switch (key)
        {
            case EditorKey.Left: if (control) MoveWord(-1, shift); else MoveHorizontal(-1, shift, false); return true;
            case EditorKey.Right: if (control) MoveWord(1, shift); else MoveHorizontal(1, shift, false); return true;
            case EditorKey.Up: MoveVertical(-1, shift); return true;
            case EditorKey.Down: MoveVertical(1, shift); return true;
            case EditorKey.PageUp: MovePage(-1, shift); return true;
            case EditorKey.PageDown: MovePage(1, shift); return true;
            case EditorKey.Home: MoveLineEdge(false, shift, control); return true;
            case EditorKey.End: MoveLineEdge(true, shift, control); return true;
            case EditorKey.Backspace: if (!_isReadOnly) { if (control) DeleteWord(backward: true); else Delete(backward: true); } return true;
            case EditorKey.Delete: if (!_isReadOnly) { if (control) DeleteWord(backward: false); else Delete(backward: false); } return true;
            case EditorKey.Enter: if (!_isReadOnly) ReplaceUserSelection(NewLineStyle(), EditKind.Atomic); return true;
            case EditorKey.SelectAll:
            {
                int previousAnchor = _anchor, previousCaret = _caret;
                _anchor = 0; _caret = _text.Length; _preferredCaretX = null;
                AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
                ResetGrouping(); _ensureCaretVisible = true; return true;
            }
            case EditorKey.Copy: ClipboardCopy(writeClipboard, cut: false); return true;
            case EditorKey.Cut: if (!_isReadOnly) ClipboardCopy(writeClipboard, cut: true); return true;
            case EditorKey.Paste: if (!_isReadOnly) ClipboardPaste(readClipboard); return true;
            case EditorKey.Undo:
                if (!_isReadOnly)
                {
                    if (IsRichTextMode && _richHistory!.TryUndo(out RichTextEditorState undoState)) ApplyRichHistoryState(undoState);
                    else _undoHistory?.UndoForKeyboard();
                    ResetGrouping();
                }
                return true;
            case EditorKey.Redo:
                if (!_isReadOnly)
                {
                    if (IsRichTextMode && _richHistory!.TryRedo(out RichTextEditorState redoState)) ApplyRichHistoryState(redoState);
                    else _undoHistory?.RedoForKeyboard();
                    ResetGrouping();
                }
                return true;
            default: return false;
        }
    }

    internal bool InputCommittedText(string text)
    {
        VerifyUsable();
        if (_isReadOnly) return false;
        try { ValidateText(text, nameof(text)); }
        catch (ArgumentException error) { Fail(error.Message); return false; }
        if (text.Length == 0 || text.Any(c => c is '\r' or '\n' or '\t' or < ' ')) return false;
        ReplaceUserSelection(text, EditKind.Typing);
        return true;
    }

    internal void ApplyHistory(EditGroup group, bool undo)
    {
        VerifyUsable();
        string previousText = _text;
        bool wasPlaceholderShown = IsPlaceholderShown;
        _text = group.ApplyToText(_text, undo);
        if (undo) { _anchor = group.BeforeAnchor; _caret = group.BeforeCaret; }
        else { _anchor = group.AfterAnchor; _caret = group.AfterCaret; }
        if (!string.Equals(previousText, _text, StringComparison.Ordinal)) unchecked { _textRevision++; }
        _caretVisualLine = -1;
        unchecked { _accessibilityRevision++; }
        unchecked { _inputRevision++; }
        ResetGrouping(); _preferredCaretX = null; _ensureCaretVisible = true; _geometryDirty = true;
        RefreshHighlightingSnapshot();
        NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown); _textChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void OnRemovedFromTree()
    {
        _undoHistory?.Clear(); ResetGrouping();
        _richHistory?.Clear();
    }

    internal void UpdateThemeAppearance(ThemeAppearance appearance)
    {
        if (appearance == ThemeAppearance.Unspecified || _highlighting?.FollowsTheme != true) return;
        TextEditorHighlightingPalette palette = appearance == ThemeAppearance.Dark
            ? TextEditorHighlightingPalette.Dark : TextEditorHighlightingPalette.Light;
        if (_themePalette == palette) return;
        _themePalette = palette;
        _effectiveHighlighting = _highlighting.ForPalette(palette);
        RefreshHighlightingSnapshot();
    }

    private TextEditorHighlightingPalette? FindThemePalette()
    {
        return FindThemeAppearance() switch
        {
            ThemeAppearance.Light => TextEditorHighlightingPalette.Light,
            ThemeAppearance.Dark => TextEditorHighlightingPalette.Dark,
            _ => null
        };
    }

    private ThemeAppearance FindThemeAppearance()
    {
        UiElement? current = this;
        while (current is not null && current is not UiRoot) current = current.Parent;
        if (current is not UiRoot root || root.ThemeStyleSheets.Count == 0) return ThemeAppearance.Unspecified;
        return root.ThemeStyleSheets[^1].ThemeAppearance;
    }

    internal override void OnDetaching()
    {
        Exception? failure = null;
        try { _undoHistory?.Clear(); } catch (Exception error) { failure = error; }
        try { _richHistory?.Clear(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        try { ResetGrouping(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal void FocusChanged() { ResetGrouping(); _preferredCaretX = null; }

    protected override void DisposeCore()
    {
        Exception? failure = null;
        try { _undoHistory?.Clear(); } catch (Exception error) { failure = error; }
        try { _richHistory?.Clear(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        finally { _textChanged = null; _operationFailed = null; }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void ClipboardCopy(Action<string>? writeClipboard, bool cut)
    {
        if (_anchor == _caret) return;
        if (writeClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
        string selected = _text[Math.Min(_anchor, _caret)..Math.Max(_anchor, _caret)];
        if (cut && !CanAcceptReplacement(Math.Min(_anchor, _caret), Math.Max(_anchor, _caret), string.Empty))
        { Fail("This edit is too large to retain in the text history."); return; }
        try { writeClipboard(selected); }
        catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
        if (cut) ReplaceUserSelection(string.Empty, EditKind.Atomic);
    }

    internal void ClipboardKeyPressed(EditorKey key, Action<Action<string?, string?>>? readClipboard,
        Func<string, string?>? writeClipboard, Func<bool> stillCurrent)
    {
        VerifyUsable();
        if (key is EditorKey.Copy or EditorKey.Cut)
        {
            if (_anchor == _caret || key == EditorKey.Cut && _isReadOnly) return;
            int anchor = _anchor, caret = _caret;
            string text = _text;
            long attachment = AttachmentVersion, inputRevision = _inputRevision;
            string selected = text[Math.Min(anchor, caret)..Math.Max(anchor, caret)];
            if (key == EditorKey.Cut && !CanAcceptReplacement(Math.Min(anchor, caret), Math.Max(anchor, caret), string.Empty))
            { Fail("This edit is too large to retain in the text history."); return; }
            if (writeClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
            string? failure;
            try { failure = writeClipboard(selected); }
            catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
            if (failure is not null) { Fail(failure); return; }
            bool Current() => !IsDisposed && IsAttached && AttachmentVersion == attachment && _text == text &&
                _anchor == anchor && _caret == caret && _inputRevision == inputRevision && !_isReadOnly;
            if (key == EditorKey.Cut && Current() && stillCurrent() && Current())
                ReplaceUserSelection(string.Empty, EditKind.Atomic);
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
                    VerifyUsable();
                    if (!CurrentPaste() || !stillCurrent() || !CurrentPaste()) return;
                    if (failure is not null) { Fail(failure); return; }
                    if (value is null) return;
                    try { ValidateText(value, nameof(value)); }
                    catch (ArgumentException error) { Fail(error.Message); return; }
                    ReplaceRange(Math.Min(pasteAnchor, pasteCaret), Math.Max(pasteAnchor, pasteCaret), value, EditKind.Atomic);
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

    private void ClipboardPaste(Func<string?>? readClipboard)
    {
        if (readClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
        string? value;
        try { value = readClipboard(); }
        catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
        if (value is null) return;
        try { ValidateText(value, nameof(value)); }
        catch (ArgumentException error) { Fail(error.Message); return; }
        ReplaceUserSelection(value, EditKind.Atomic);
    }

    private void ReplaceUserSelection(string inserted, EditKind kind)
    {
        int start = Math.Min(_anchor, _caret), end = Math.Max(_anchor, _caret);
        ReplaceRange(start, end, inserted, kind);
    }

    private void ReplaceRange(int start, int end, string inserted, EditKind kind, bool enforceMaxLength = true,
        bool textAlreadyValidated = false)
    {
        if (_anchor != _caret) kind = EditKind.Atomic;
        string removed = _text[start..end];
        if (removed.Length == 0 && inserted.Length == 0) return;
        if (!textAlreadyValidated) ValidateText(inserted, nameof(inserted));
        if (enforceMaxLength && _maxLength is int maxLength && inserted.Length != 0)
        {
            int acceptedLength = FittingInsertionLength(_text, start, end, inserted, Math.Max(maxLength, NormalisedLength(_text)));
            if (acceptedLength == 0) return;
            inserted = inserted[..acceptedLength];
        }
        if (string.Equals(removed, inserted, StringComparison.Ordinal))
        {
            IReadOnlyList<(int Start, int Length)> equalNextBoldRuns = IsRichTextMode
                ? ReplaceBoldRange(_richBoldRuns, start, end, inserted, _richTypingBold, _text)
                : _richBoldRuns;
            bool formattingChanged = IsRichTextMode && !SameRuns(_richBoldRuns, equalNextBoldRuns);
            if (formattingChanged)
            {
                RichTextEditorState before = CaptureRichTextState();
                int equalCaret = SnapBoundary(_text, start + inserted.Length);
                var after = new RichTextEditorState(RichTextDocumentSnapshot.FromImmutableRuns(_text, equalNextBoldRuns), equalCaret, equalCaret,
                    _richTypingBold, _richTypingBoldOverride);
                if (!CanRecordRichState(before, after))
                { Fail("This edit is too large to retain in the rich-text history."); return; }
                _richBoldRuns = equalNextBoldRuns;
                RecordRichState(before, after);
                _geometryDirty = true;
                unchecked { _accessibilityRevision++; _inputRevision++; }
            }
            int previousAnchor = _anchor, previousCaret = _caret;
            _anchor = _caret = SnapBoundary(_text, start + inserted.Length);
            AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
            _preferredCaretX = null; ResetGrouping(); _ensureCaretVisible = true; NotifyChanged(UiChangeKind.Paint); return;
        }
        bool group = CanGroup(kind, start, end);
        if (_undoHistory is not null && !_undoHistory.CanAccept(removed, inserted))
        { Fail("This edit is too large to retain in the text history."); return; }
        int beforeAnchor = _anchor, beforeCaret = _caret;
        string next = _text.Remove(start, end - start).Insert(start, inserted);
        IReadOnlyList<(int Start, int Length)> nextBoldRuns = IsRichTextMode
            ? ReplaceBoldRange(_richBoldRuns, start, end, inserted, _richTypingBold, next)
            : _richBoldRuns;
        RichTextEditorState? richBefore = IsRichTextMode ? CaptureRichTextState() : null;
        int nextCaret = SnapBoundary(next, start + inserted.Length);
        RichTextEditorState? richAfter = IsRichTextMode
            ? new RichTextEditorState(RichTextDocumentSnapshot.FromImmutableRuns(next, nextBoldRuns), nextCaret, nextCaret,
                _richTypingBold, _richTypingBoldOverride)
            : null;
        if (richBefore is not null && richAfter is not null && !CanRecordRichState(richBefore, richAfter))
        { Fail("This edit is too large to retain in the rich-text history."); return; }
        bool wasPlaceholderShown = IsPlaceholderShown;
        var delta = new TextEditDelta(start, removed, inserted, beforeAnchor, beforeCaret, nextCaret, nextCaret);
        _text = next; _anchor = _caret = nextCaret; _caretVisualLine = -1; _preferredCaretX = null; _geometryDirty = true;
        unchecked { _textRevision++; }
        if (IsRichTextMode) _richBoldRuns = nextBoldRuns;
        unchecked { _accessibilityRevision++; }
        unchecked { _inputRevision++; }
        RefreshHighlightingSnapshot();
        _undoHistory?.RecordSilently(this, delta, group);
        if (richBefore is not null && richAfter is not null) RecordRichState(richBefore, richAfter);
        UpdateGrouping(kind);
        _ensureCaretVisible = true;
        if (_undoHistory is { } history)
            PublishCommittedHistoryChange(history, history.MutationGeneration, wasPlaceholderShown,
                contentChanged: true);
        else
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            _textChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool IsPlaceholderShown => _text.Length == 0 && _placeholder.Length != 0;

    private void SetDocumentText(string text, string parameterName, bool resetIfUnchanged)
    {
        VerifyUsable();
        ValidateText(text, parameterName);
        bool textChanged = !string.Equals(_text, text, StringComparison.Ordinal);
        if (!textChanged && !resetIfUnchanged) return;

        bool wasPlaceholderShown = IsPlaceholderShown;
        bool historyChanged = _undoHistory?.ClearSilently() == true;
        if (IsRichTextMode)
        {
            _richHistory!.Clear();
            _richBoldRuns = Array.Empty<(int, int)>();
            _richTypingBold = false;
            _richTypingBoldOverride = false;
            _geometryDirty = true;
        }
        _anchor = _caret = 0; _caretVisualLine = -1;
        ResetGrouping();
        _preferredCaretX = null;
        _horizontalScroll = _verticalScroll = 0;
        _ensureCaretVisible = true;
        unchecked { _accessibilityRevision++; _inputRevision++; }

        if (textChanged)
        {
            _text = text;
            unchecked { _textRevision++; }
            _geometryDirty = true;
            RefreshHighlightingSnapshot();
        }

        if (_undoHistory is { } history && historyChanged)
        {
            PublishCommittedHistoryChange(history, history.MutationGeneration, wasPlaceholderShown,
                contentChanged: textChanged);
        }
        else if (textChanged)
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            _textChanged?.Invoke(this, EventArgs.Empty);
        }
        else NotifyChanged(UiChangeKind.Paint);
    }

    private void RefreshHighlightingSnapshot()
    {
        TextEditorHighlightingSnapshot? snapshot = _effectiveHighlighting?.CreateSnapshot(_text);
        _highlightingSnapshot = snapshot;
        _highlightingDiagnostic = snapshot?.Diagnostic;
    }

    private bool CanAcceptReplacement(int start, int end, string inserted)
    {
        if (!IsRichTextMode)
            return _undoHistory is null || _undoHistory.CanAccept(_text[start..end], inserted);
        string nextText = _text.Remove(start, end - start).Insert(start, inserted);
        IReadOnlyList<(int Start, int Length)> nextRuns = ReplaceBoldRange(_richBoldRuns, start, end, inserted, _richTypingBold, nextText);
        var before = CaptureRichTextState();
        int nextCaret = SnapBoundary(nextText, start + inserted.Length);
        var after = new RichTextEditorState(RichTextDocumentSnapshot.FromImmutableRuns(nextText, nextRuns), nextCaret, nextCaret,
            _richTypingBold, _richTypingBoldOverride);
        return CanRecordRichState(before, after);
    }

    private RichTextEditorState CaptureRichTextState() =>
        new(RichTextDocumentSnapshot.FromImmutableRuns(_text, _richBoldRuns), _anchor, _caret,
            _richTypingBold, _richTypingBoldOverride);

    private bool CanRecordRichState(RichTextEditorState before, RichTextEditorState after) =>
        _richHistory?.CanRecord(before, after) == true;

    private void RecordRichState(RichTextEditorState before, RichTextEditorState after) =>
        _richHistory!.Record(before, after);

    private void ApplyRichHistoryState(RichTextEditorState state)
    {
        bool wasPlaceholderShown = IsPlaceholderShown;
        bool textChanged = !string.Equals(_text, state.Document.Text, StringComparison.Ordinal);
        _text = state.Document.Text;
        if (textChanged) unchecked { _textRevision++; }
        _richBoldRuns = state.Document.BoldRuns;
        _anchor = state.Anchor;
        _caret = state.Caret;
        _richTypingBold = state.TypingBold;
        _richTypingBoldOverride = state.TypingBoldOverride;
        _caretVisualLine = -1;
        _preferredCaretX = null;
        _ensureCaretVisible = true;
        _geometryDirty = true;
        unchecked { _inputRevision++; _accessibilityRevision++; }
        RefreshHighlightingSnapshot();
        if (textChanged)
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            _textChanged?.Invoke(this, EventArgs.Empty);
        }
        else NotifyChanged(UiChangeKind.Paint);
    }

    private void EnsureRichTextMode()
    {
        if (!IsRichTextMode) throw new InvalidOperationException("This editor is not in private rich-text mode.");
    }

    private bool IsRichTextMode => _richHistory is not null;
    private bool EffectiveTypingBold => _richTypingBoldOverride ? _richTypingBold : InheritedBoldAt(_caret);

    private bool InheritedBoldAt(int position) => InheritedBoldAt(_text, _richBoldRuns, position);

    private static bool InheritedBoldAt(string text, IReadOnlyList<(int Start, int Length)> runs, int position)
    {
        position = Math.Clamp(position, 0, text.Length);
        if (position > 0 && text[position - 1] is not ('\r' or '\n'))
            return IsBoldAt(runs, PreviousBoundary(text, position));
        if (position < text.Length && text[position] is not ('\r' or '\n'))
            return IsBoldAt(runs, position);
        return false;
    }

    private static bool IsBoldAt(IReadOnlyList<(int Start, int Length)> runs, int position)
    {
        foreach ((int start, int length) in runs)
        {
            if (position < start) return false;
            if (position < start + length) return true;
        }
        return false;
    }

    private static IReadOnlyList<(int Start, int Length)> ReplaceBoldRange(
        IReadOnlyList<(int Start, int Length)> oldRuns, int start, int end,
        string inserted, bool insertedBold, string newText)
    {
        if (oldRuns.Count == 0 && !insertedBold) return oldRuns;
        int delta = inserted.Length - (end - start);
        var ranges = new List<(int Start, int Length)>(oldRuns.Count + 1);
        foreach ((int runStart, int length) in oldRuns)
        {
            int runEnd = runStart + length;
            if (runStart < start)
            {
                int beforeEnd = Math.Min(runEnd, start);
                if (beforeEnd > runStart) ranges.Add((runStart, beforeEnd - runStart));
            }
            if (runEnd > end)
            {
                int afterStart = Math.Max(runStart, end) + delta;
                int afterEnd = runEnd + delta;
                if (afterEnd > afterStart) ranges.Add((afterStart, afterEnd - afterStart));
            }
        }
        if (insertedBold && inserted.Length != 0) ranges.Add((start, inserted.Length));
        IReadOnlyList<(int Start, int Length)> result = NormaliseBoldRuns(newText, ranges);
        return SameRuns(oldRuns, result) ? oldRuns : result;
    }

    private static IReadOnlyList<(int Start, int Length)> SubtractBoldRange(
        string text, IReadOnlyList<(int Start, int Length)> source, int start, int end)
    {
        var ranges = new List<(int Start, int Length)>(source.Count + 1);
        foreach ((int runStart, int length) in source)
        {
            int runEnd = runStart + length;
            if (runStart < start) ranges.Add((runStart, Math.Min(runEnd, start) - runStart));
            if (runEnd > end) ranges.Add((Math.Max(runStart, end), runEnd - Math.Max(runStart, end)));
        }
        return NormaliseBoldRuns(text, ranges);
    }

    private static bool CoversRange(IReadOnlyList<(int Start, int Length)> runs, int start, int end)
    {
        int covered = start;
        foreach ((int runStart, int length) in runs)
        {
            int runEnd = runStart + length;
            if (runEnd <= covered) continue;
            if (runStart > covered) return false;
            covered = Math.Min(end, runEnd);
            if (covered == end) return true;
        }
        return false;
    }

    private static bool SameRuns(IReadOnlyList<(int Start, int Length)> left, IReadOnlyList<(int Start, int Length)> right) =>
        left.Count == right.Count && left.SequenceEqual(right);

    private static IReadOnlyList<(int Start, int Length)> NormaliseBoldRuns(
        string text, IEnumerable<(int Start, int Length)> source)
    {
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        var expanded = new List<(int Start, int End)>();
        foreach ((int start, int length) in source)
        {
            if (length <= 0) continue;
            int rawStart = Math.Clamp(start, 0, text.Length);
            int rawEnd = (int)Math.Clamp((long)start + length, rawStart, text.Length);
            int runStart = SnapBoundaryDown(boundaries, rawStart);
            int runEnd = SnapBoundaryUp(text.Length, boundaries, rawEnd);
            if (runEnd > runStart) expanded.Add((runStart, runEnd));
        }
        expanded.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        var merged = new List<(int Start, int Length)>(expanded.Count);
        foreach ((int start, int end) in expanded)
        {
            if (merged.Count != 0 && start <= merged[^1].Start + merged[^1].Length)
            {
                (int previousStart, int previousLength) = merged[^1];
                merged[^1] = (previousStart, Math.Max(previousStart + previousLength, end) - previousStart);
            }
            else merged.Add((start, end - start));
        }
        return Array.AsReadOnly(merged.ToArray());
    }

    private static IReadOnlyList<(int Start, int Length)> ValidateRichTextRuns(
        string text, IReadOnlyList<(int Start, int Length)> runs)
    {
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int previousEnd = -1;
        foreach ((int start, int length) in runs)
        {
            long endLong = (long)start + length;
            if (start < 0 || length <= 0 || endLong > text.Length || start <= previousEnd ||
                SnapBoundaryDown(boundaries, start) != start || SnapBoundaryUp(text.Length, boundaries, (int)endLong) != endLong)
                throw new ArgumentException("Bold ranges must be sorted, coalesced text-element ranges within the document.", nameof(runs));
            previousEnd = (int)endLong;
        }
        return Array.AsReadOnly(runs.ToArray());
    }

    private static int SnapBoundaryDown(int[] boundaries, int position)
    {
        int index = Array.BinarySearch(boundaries, position);
        if (index >= 0) return position;
        index = ~index - 1;
        return index < 0 ? 0 : boundaries[index];
    }

    private static int SnapBoundaryUp(int textLength, int[] boundaries, int position)
    {
        int index = Array.BinarySearch(boundaries, position);
        if (index >= 0 || position == textLength) return position;
        index = ~index;
        return index >= boundaries.Length ? textLength : boundaries[index];
    }

    private void NotifyPlaceholderAwareChange(UiChangeKind kind, bool wasPlaceholderShown)
    {
        if (wasPlaceholderShown != IsPlaceholderShown) kind |= UiChangeKind.Style;
        NotifyChanged(kind);
    }

    private void PublishCommittedHistoryChange(UndoHistory history, long generation, bool wasPlaceholderShown,
        bool contentChanged)
    {
        ExceptionDispatchInfo? firstFailure = null;
        try
        {
            if (contentChanged) NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            else NotifyChanged(UiChangeKind.Paint);
            if (contentChanged) _textChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error) { firstFailure = ExceptionDispatchInfo.Capture(error); }
        if (history.MutationGeneration == generation)
        {
            try { history.PublishChanged(); }
            catch (Exception error) { firstFailure ??= ExceptionDispatchInfo.Capture(error); }
        }
        firstFailure?.Throw();
    }

    private static int FittingInsertionLength(string text, int start, int end, string inserted, int ceiling)
    {
        int prefixLength = start;
        int suffixLength = text.Length - end;
        int prefixNormalisedLength = prefixLength - CountCrLf(text, 0, prefixLength);
        int suffixNormalisedLength = suffixLength - CountCrLf(text, end, suffixLength);
        int insertedCrLf = 0, previousInsertedLength = 0, acceptedLength = 0;
        char prefixLast = start == 0 ? '\0' : text[start - 1];
        char suffixFirst = end == text.Length ? '\0' : text[end];
        var elements = StringInfo.GetTextElementEnumerator(inserted);
        while (elements.MoveNext())
        {
            int insertedLength = elements.ElementIndex + elements.GetTextElement().Length;
            for (int i = previousInsertedLength; i < insertedLength; i++)
                if (inserted[i] == '\n' && i > 0 && inserted[i - 1] == '\r') insertedCrLf++;
            previousInsertedLength = insertedLength;

            bool joinsLeftCrLf = prefixLast == '\r' && inserted[0] == '\n';
            bool joinsRightCrLf = inserted[insertedLength - 1] == '\r' && suffixFirst == '\n';
            int resultingLength = prefixNormalisedLength + suffixNormalisedLength + insertedLength - insertedCrLf
                - (joinsLeftCrLf ? 1 : 0) - (joinsRightCrLf ? 1 : 0);
            if (resultingLength > ceiling) break;
            acceptedLength = insertedLength;
        }
        return acceptedLength;
    }

    private static int NormalisedLength(string text) => text.Length - CountCrLf(text, 0, text.Length);

    private static int CountCrLf(string text, int start, int length)
    {
        int count = 0, end = start + length;
        for (int i = start + 1; i < end; i++)
            if (text[i - 1] == '\r' && text[i] == '\n') count++;
        return count;
    }

    private bool CanGroup(EditKind kind, int start, int end)
    {
        if (_undoHistory is null || kind == EditKind.Atomic) return false;
        long now = Environment.TickCount64;
        if (_anchor != _caret || now - _lastEditAt > 1000 || _lastEdit != kind) return false;
        if (kind == EditKind.Typing) return _groupCaret == start && start == end;
        if (kind == EditKind.Backspace) return _groupCaret == end && end > start;
        if (kind == EditKind.Delete) return _groupCaret == start && end > start;
        return false;
    }

    private void UpdateGrouping(EditKind kind)
    {
        _lastEditAt = Environment.TickCount64;
        _lastEdit = kind; _groupCaret = _caret;
    }

    private void Delete(bool backward)
    {
        (int start, int end) = DeleteRange(_text, _anchor, _caret, backward, byWord: false);
        if (start == end) return;
        ReplaceRange(start, end, string.Empty, backward ? EditKind.Backspace : EditKind.Delete);
    }

    private void DeleteWord(bool backward)
    {
        (int start, int end) = DeleteRange(_text, _anchor, _caret, backward, byWord: true);
        if (start != end) ReplaceRange(start, end, string.Empty, EditKind.Atomic);
    }

    private void MoveHorizontal(int direction, bool shift, bool _)
    {
        int previousAnchor = _anchor, previousCaret = _caret;
        if (!shift && _anchor != _caret) _caret = direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret);
        else _caret = direction < 0 ? PreviousBoundary(_text, _caret) : NextBoundary(_text, _caret);
        if (!shift) _anchor = _caret;
        _caretVisualLine = LocateVisualLine(_caret, direction < 0 ? _caretVisualLine - 1 : _caretVisualLine + 1);
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        _preferredCaretX = null; ResetGrouping(); _ensureCaretVisible = true;
    }

    private void MoveWord(int direction, bool shift)
    {
        int previousAnchor = _anchor, previousCaret = _caret;
        int target = !shift && _anchor != _caret
            ? (direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret))
            : WordBoundary(_text, _caret, direction);
        _caret = target; if (!shift) _anchor = target;
        _caretVisualLine = LocateVisualLine(target, _caretVisualLine);
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        _preferredCaretX = null; ResetGrouping(); _ensureCaretVisible = true;
    }

    private void MoveVertical(int direction, bool shift)
    {
        if (_geometry is null || !_geometry.TryLocate(_caret, out int line, out double x, out _, out _, _caretVisualLine))
        { MoveLineEdge(direction < 0, shift, false); return; }
        int previousAnchor = _anchor, previousCaret = _caret;
        x = _preferredCaretX ??= x;
        int target = Math.Clamp(line + direction, 0, _geometry.Lines.Count - 1);
        _caret = _geometry.HitTest(target, x); _caretVisualLine = target;
        if (!shift) _anchor = _caret;
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        ResetGrouping(); _ensureCaretVisible = true;
    }

    private void MovePage(int direction, bool shift)
    {
        if (_geometry is not { } geometry || _geometryDirty || geometry.Lines.Count == 0 ||
            !double.IsFinite(geometry.LineHeight) || geometry.LineHeight <= 0 ||
            !double.IsFinite(_lastHeight) || _lastHeight <= 2 ||
            !double.IsFinite(_lastWidth) || TextViewportWidth(new LogicalBounds(0, 0, _lastWidth, _lastHeight)) <= 0 ||
            !geometry.TryLocate(_caret, out int line, out double x, out _, out _, _caretVisualLine)) return;
        int previousAnchor = _anchor, previousCaret = _caret;
        _preferredCaretX ??= x;
        double viewport = TextViewportHeight(new LogicalBounds(0, 0, _lastWidth, _lastHeight));
        if (!double.IsFinite(viewport) || viewport <= 0) return;
        double visibleLines = Math.Floor(viewport / geometry.LineHeight);
        int lineCount = visibleLines >= geometry.Lines.Count ? geometry.Lines.Count : Math.Max(1, (int)visibleLines);
        int target = Math.Clamp(line + direction * lineCount, 0, geometry.Lines.Count - 1);
        _caret = geometry.HitTest(target, _preferredCaretX.Value); _caretVisualLine = target;
        if (!shift) _anchor = _caret;
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        ResetGrouping(); _ensureCaretVisible = true;
    }

    private void MoveLineEdge(bool end, bool shift, bool document)
    {
        int previousAnchor = _anchor, previousCaret = _caret;
        if (document) { _caret = end ? _text.Length : 0; _caretVisualLine = LocateVisualLine(_caret, end ? int.MaxValue : 0); }
        else if (_wordWrap && _geometry is { Lines.Count: > 0 } geometry && geometry.TryLocate(_caret, out int visualLine, out _, out _, out _, _caretVisualLine))
        { _caretVisualLine = visualLine; _caret = end ? geometry.Lines[visualLine].End : geometry.Lines[visualLine].Start; }
        else { _caret = end ? LineEnd(_caret) : LineStart(_caret); _caretVisualLine = LocateVisualLine(_caret, end ? int.MaxValue : 0); }
        if (!shift) _anchor = _caret;
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        _preferredCaretX = null; ResetGrouping(); _ensureCaretVisible = true;
    }

    internal static int WordBoundary(string text, int position, int direction)
    {
        int cursor = Math.Clamp(position, 0, text.Length);
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int boundaryIndex = Array.BinarySearch(boundaries, cursor);
        if (boundaryIndex < 0) boundaryIndex = ~boundaryIndex;
        if (direction > 0)
        {
            if (boundaryIndex >= boundaries.Length) return text.Length;
            if (WordClass(text, boundaries, boundaryIndex) == 0)
            {
                while (boundaryIndex < boundaries.Length && WordClass(text, boundaries, boundaryIndex) == 0) boundaryIndex++;
                return boundaryIndex == boundaries.Length ? text.Length : boundaries[boundaryIndex];
            }
            int wordClass = WordClass(text, boundaries, boundaryIndex);
            while (boundaryIndex < boundaries.Length && WordClass(text, boundaries, boundaryIndex) == wordClass) boundaryIndex++;
            while (boundaryIndex < boundaries.Length && WordClass(text, boundaries, boundaryIndex) == 0) boundaryIndex++;
            return boundaryIndex == boundaries.Length ? text.Length : boundaries[boundaryIndex];
        }
        if (boundaryIndex <= 0) return 0;
        int previousIndex = boundaryIndex - 1;
        while (previousIndex >= 0 && WordClass(text, boundaries, previousIndex) == 0) previousIndex--;
        if (previousIndex >= 0)
        {
            int wordClass = WordClass(text, boundaries, previousIndex);
            while (previousIndex >= 0 && WordClass(text, boundaries, previousIndex) == wordClass) previousIndex--;
        }
        return previousIndex < 0 ? 0 : boundaries[previousIndex + 1];
    }

    internal static (int Start, int Length) WordRangeAt(string text, int position)
    {
        int logicalStart = Math.Clamp(position, 0, text.Length);
        while (logicalStart > 0 && text[logicalStart - 1] is not ('\r' or '\n')) logicalStart--;
        int logicalEnd = Math.Clamp(position, 0, text.Length);
        while (logicalEnd < text.Length && text[logicalEnd] is not ('\r' or '\n')) logicalEnd++;
        string logicalLine = text[logicalStart..logicalEnd];
        int[] boundaries = StringInfo.ParseCombiningCharacters(logicalLine);
        if (boundaries.Length == 0) return (0, 0);
        int localPosition = Math.Clamp(position - logicalStart, 0, logicalLine.Length);
        int index = Array.BinarySearch(boundaries, localPosition);
        if (index < 0) index = Math.Clamp(~index - 1, 0, boundaries.Length - 1);
        int wordClass = WordClass(logicalLine, boundaries, index);
        if (wordClass == 0) return (position, 0);
        if (wordClass != 1)
        {
            int punctuationEnd = index + 1 == boundaries.Length ? logicalLine.Length : boundaries[index + 1];
            int punctuationStart = logicalStart + boundaries[index];
            return (punctuationStart, punctuationEnd + logicalStart - punctuationStart);
        }
        int start = index, end = index + 1;
        while (start > 0 && WordClass(logicalLine, boundaries, start - 1) == wordClass) start--;
        while (end < boundaries.Length && WordClass(logicalLine, boundaries, end) == wordClass) end++;
        int rangeStart = logicalStart + boundaries[start];
        int rangeEnd = logicalStart + (end == boundaries.Length ? logicalLine.Length : boundaries[end]);
        return (rangeStart, rangeEnd - rangeStart);
    }

    private static int WordClass(string text, int[] boundaries, int index)
    {
        int start = boundaries[index];
        int end = index + 1 == boundaries.Length ? text.Length : boundaries[index + 1];
        System.Buffers.OperationStatus status = Rune.DecodeFromUtf16(text.AsSpan(start, end - start), out Rune rune, out _);
        if (status != System.Buffers.OperationStatus.Done) return 2;
        if (Rune.IsWhiteSpace(rune)) return 0;
        return rune.Value == '_' || Rune.IsLetterOrDigit(rune) ? 1 : 2;
    }

    private (int Position, int VisualLine) HitLocation(double x, double y)
    {
        if (_geometry is null || _geometry.Lines.Count == 0) return (0, 0);
        int line = Math.Clamp((int)Math.Floor(y / Math.Max(1, _geometry.LineHeight)), 0, _geometry.Lines.Count - 1);
        return (_geometry.HitTest(line, x), line);
    }

    private int LocateVisualLine(int position, int preferred)
    {
        if (_geometry is null || !_geometry.TryLocate(position, out int line, out _, out _, out _, preferred)) return -1;
        return line;
    }

    private int LineStart(int position)
    {
        int start = Math.Clamp(position, 0, _text.Length);
        while (start > 0 && _text[start - 1] is not ('\r' or '\n')) start--;
        return start;
    }

    private int LineEnd(int position)
    {
        int end = Math.Clamp(position, 0, _text.Length);
        while (end < _text.Length && _text[end] is not ('\r' or '\n')) end++;
        return end;
    }

    private string NewLineStyle()
    {
        int crlf = _text.IndexOf("\r\n", StringComparison.Ordinal), lf = _text.IndexOf('\n'), cr = _text.IndexOf('\r');
        int first = new[] { crlf, lf, cr }.Where(index => index >= 0).DefaultIfEmpty(-1).Min();
        if (first < 0) return "\n";
        return first == crlf ? "\r\n" : _text[first] == '\r' ? "\r" : "\n";
    }

    private static IEnumerable<string> TextElements(string value)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(value);
        while (enumerator.MoveNext()) yield return enumerator.GetTextElement();
    }

    internal static int NextBoundary(string text, int position) => position >= text.Length ? text.Length : position + StringInfo.GetNextTextElementLength(text, position);

    internal static bool AreTextElementBoundaries(string text, int first, int second)
    {
        if (first < 0 || second < first || second > text.Length) return false;
        if (first == 0 && second == text.Length) return true;

        int boundary = 0;
        while (boundary < first)
        {
            boundary = NextBoundary(text, boundary);
            if (boundary > first) return false;
        }
        if (boundary == second || second == text.Length) return true;
        while (boundary < second)
        {
            boundary = NextBoundary(text, boundary);
            if (boundary > second) return false;
        }
        return boundary == second;
    }

    internal static (int Start, int End) DeleteRange(string text, int anchor, int caret, bool backward, bool byWord)
    {
        int start = Math.Min(anchor, caret), end = Math.Max(anchor, caret);
        if (start != end) return (start, end);
        int target = byWord
            ? WordBoundary(text, caret, backward ? -1 : 1)
            : backward ? PreviousBoundary(text, caret) : NextBoundary(text, caret);
        return (Math.Min(target, caret), Math.Max(target, caret));
    }

    internal static int SnapBoundary(string text, int position)
    {
        position = Math.Clamp(position, 0, text.Length);
        int start = 0;
        while (start < text.Length)
        {
            int end = NextBoundary(text, start);
            if (position <= end) return position == start ? start : end;
            start = end;
        }
        return text.Length;
    }
    internal static int PreviousBoundary(string text, int position)
    {
        // Segment the truncated prefix to preserve the result at interior UTF-16 positions.
        ReadOnlySpan<char> prefix = text.AsSpan(0, Math.Clamp(position, 0, text.Length));
        int previous = 0;
        for (int offset = 0; offset < prefix.Length;)
        {
            previous = offset;
            offset += StringInfo.GetNextTextElementLength(prefix[offset..]);
        }
        return previous;
    }

    private static void ValidateText(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i]))
                    throw new ArgumentException("Text must contain well-formed UTF-16.", parameterName);
            }
            else if (char.IsLowSurrogate(c)) throw new ArgumentException("Text must contain well-formed UTF-16.", parameterName);
        }
    }

    private void ResetGrouping() { _lastEdit = EditKind.None; _lastEditAt = 0; }
    private void AdvanceInputRevisionIfSelectionChanged(int anchor, int caret)
    {
        if (anchor == _anchor && caret == _caret) return;
        unchecked { _inputRevision++; }
        if (IsRichTextMode)
        {
            _richTypingBoldOverride = false;
            _richTypingBold = InheritedBoldAt(_caret);
        }
    }
    private void Fail(string message) => _operationFailed?.Invoke(this, new TextEditorOperationFailedEventArgs(message));
    private void VerifyUsable() => VerifyOwnerThread();
    private enum EditKind { None, Atomic, Typing, Backspace, Delete }
}
