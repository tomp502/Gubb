using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Describes a text-editor operation that could not be completed.</summary>
/// <param name="message">The diagnostic explaining why the operation was not completed.</param>
public sealed class TextEditorOperationFailedEventArgs(string message) : EventArgs
{
    /// <summary>Gets the diagnostic message for the refused or failed operation.</summary>
    public string Message { get; } = message ?? throw new ArgumentNullException(nameof(message));
}

internal readonly record struct TextEditorScrollBarMetrics(double MinimumThumbLength, double GutterWidth, double SeparatorWidth)
{
    internal static TextEditorScrollBarMetrics CompiledDefaults => new(
        FrameworkStyleDefaults.ScrollBarMinimumThumbLength.Value.Value,
        FrameworkStyleDefaults.TextEditorScrollBarGutterWidth.Value.Value,
        FrameworkStyleDefaults.TextEditorScrollBarSeparatorWidth.Value.Value);
}

/// <summary>A multiline text editor with selection, scrolling, optional wrapping, undo history and syntax highlighting.</summary>
/// <remarks>The parameterless constructor creates a private undo history. Pass a shared <see cref="UndoHistory"/> to coordinate history with other editors, or <see langword="null"/> to disable it. Text offsets are UTF-16 code-unit offsets aligned to text-element boundaries for selection operations.</remarks>
public class TextEditor : Control
{
    internal override string TestingControlKind => "TextEditor";
    private sealed record TextCommandAdmission(long InputRevision, int Anchor, int Caret, string Text,
        long AttachmentVersion);

    internal override UiElement? ResolveInputFocusTarget() => this;
    internal readonly record struct ScrollBarGeometry(ScrollBarOrientation Orientation, LogicalBounds Bounds,
        LogicalBounds Clip, LogicalBounds Track, LogicalBounds HitTrack, double Extent, double ViewportLength,
        double Range, TextEditorScrollBarMetrics Metrics, long ScrollBarRevision, long AttachmentVersion)
    {
        internal double TrackLength => Orientation == ScrollBarOrientation.Vertical ? Track.Height : Track.Width;
    }
    internal readonly record struct ScrollBarCapture(long Identity, ScrollBarGeometry Geometry,
        ControlCoordinator.DisableRevisionStamp? DisableStamp, Control? FocusedControl, long FocusedAttachment,
        long EditorAttachment, long FocusRevision, bool KeyboardFocused, long InteractionGeneration,
        bool HasHostViewport, LogicalBounds HostViewport);
    internal readonly record struct ScrollBarRelease(ScrollBarCapture Capture, bool Publish, double Offset)
    {
        internal ScrollBarGeometry Geometry => Capture.Geometry;
    }
    private sealed record ScrollBarPointerAdmission(ScrollBarOrientation Orientation, ScrollBarGeometry Geometry,
        ControlCoordinator.PointerOwnerGeometry OwnerGeometry, ControlCoordinator.DisableRevisionStamp DisableStamp,
        Control? FocusedControl, long FocusedAttachment, long EditorAttachment, long FocusRevision, long InputRevision,
        long InteractionGeneration, bool KeyboardFocused, bool HasHostViewport, LogicalBounds HostViewport,
        bool ConsumeOnly);
    private sealed class ScrollBarPointerOperation(ScrollBarPointerAdmission admission)
    {
        internal ScrollBarPointerAdmission Admission { get; } = admission;
        internal ScrollBarCapture Capture { get; set; }
        internal ControlCoordinator.PhysicalPointerCaptureState PhysicalCapture { get; set; }
        internal bool HasPhysicalCapture { get; set; }
        internal bool Dragging { get; set; }
        internal double PageOffset { get; set; }
    }
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool ReadWriteSelectorState => IsEnabled && !IsReadOnly;
    internal override bool IsReadOnlyTextOwner => IsReadOnly;
    internal override bool PlaceholderShownSelectorState => IsPlaceholderShown;
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Add(FrameworkStyleDefaults.ScrollBarMinimumThumbLength);
        contribution.Add(FrameworkStyleDefaults.TextEditorScrollBarGutterWidth);
        contribution.Add(FrameworkStyleDefaults.TextEditorScrollBarSeparatorWidth);
        contribution.Add(FrameworkStyleDefaults.TextEditorFontFamily);
        return false;
    }
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() =>
        base.GetFrameworkStateDefaults() is { First: not null } inputFallback
            ? inputFallback : new FrameworkStateDefaults(FrameworkStyleDefaults.TextEditorBackground);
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
    private TextEditorHighlightingRoleSnapshot? _highlightingRoles;
    private TextEditorHighlighting.CssLexicalCache? _highlightingCssCache;
    private IReadOnlyDictionary<string, RgbaColor>? _highlightingRoleColours;
    private bool _highlightingRoleUsesEditorForeground;
    private string? _highlightingDiagnostic;
    private bool _geometryDirty = true;
    private double? _geometryFontSize;
    private long _accessibilityRevision;
    private long _inputRevision;
    private long _textRevision;
    private double _lastWidth = -1, _lastHeight = -1;
    private EventHandler? _textChanged;
    private EventHandler<TextSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<TextEditorOperationFailedEventArgs>? _operationFailed;
    private sealed record WordClickPress(long Identity, long Attachment, PointerClickInfo ClickInfo,
        double X, double Y, double LastX, double LastY, bool IsSecondClick);
    private long _selectionGestureSequence, _selectionGestureIdentity, _selectionGestureGeneration, _selectionGestureAttachment;
    private sealed record PointerGesture(long Identity, long Attachment, InputPressRootStamp RootStamp,
        long ControlInputRevision, int ReleaseAnchor, int ReleaseCaret,
        int ReleasePreviousAnchor, int ReleasePreviousCaret,
        TextSelectionChangedEventArgs? BeginSelectionChange = null);
    private sealed record ScrollBarGesture(ScrollBarCapture Capture, bool Dragging, double GrabOffset)
    {
        internal long Identity => Capture.Identity;
        internal ScrollBarGeometry Geometry => Capture.Geometry;
    }
    private long _scrollBarGestureSequence;
    private ScrollBarGesture? _scrollBarGesture;
    private ScrollBarRelease? _pendingScrollBarRelease;
    private ScrollBarPointerOperation? _scrollBarPointerOperation;
    private PointerGesture? _pointerGesture, _pendingPointerRelease;
    private PointerWordClickCandidate? _wordClickCandidate;
    private WordClickPress? _wordClickPress;

    /// <summary>Creates an editor with its own undo history.</summary>
    public TextEditor() : this(null)
    {
        _undoHistory = new UndoHistory(this);
    }

    /// <summary>Creates an editor with the supplied undo history.</summary>
    /// <param name="undoHistory">The history shared with this editor, or <see langword="null"/> to disable undo and redo.</param>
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
        get { VerifyOwnerThread(); return _richBoldRuns; }
    }
    internal IReadOnlyList<(int Start, int Length)>? StyledBoldRunsForLayout =>
        IsRichTextMode && _richBoldRuns.Count != 0 ? _richBoldRuns : null;
    internal bool HasStyledBoldRuns => StyledBoldRunsForLayout is { Count: > 0 };

    internal RichTextDocumentSnapshot CaptureRichTextDocument()
    {
        VerifyOwnerThread();
        EnsureRichTextMode();
        return RichTextDocumentSnapshot.FromImmutableRuns(_text, _richBoldRuns);
    }

    internal void LoadRichTextDocument(RichTextDocumentSnapshot snapshot)
    {
        VerifyOwnerThread();
        EnsureRichTextMode();
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateText(snapshot.Text, nameof(snapshot));
        IReadOnlyList<(int Start, int Length)> runs = ValidateRichTextRuns(snapshot.Text, snapshot.BoldRuns);
        int oldAnchor = _anchor, oldCaret = _caret;
        bool textChanged = !string.Equals(_text, snapshot.Text, StringComparison.Ordinal);
        bool wasPlaceholderShown = IsPlaceholderShown;
        _richHistory!.Clear();
        if (textChanged)
        {
            _text = snapshot.Text;
            unchecked { _textRevision++; }
            InvalidateWordClickState();
        }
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
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
        if (textChanged) RefreshHighlightingSnapshot();
        if (textChanged)
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            OnTextChanged(EventArgs.Empty);
        }
        else NotifyChanged(UiChangeKind.Paint);
        PublishSelectionChanged(selectionChange);
    }

    internal void ToggleRichTextBold()
    {
        VerifyOwnerThread();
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
    internal override void ValidateForAttachment(int ownerThreadId) => ValidateHistoryOwnerThread(ownerThreadId);

    /// <summary>Gets or sets whether user input is prevented from editing the text.</summary>
    /// <remarks>This setting does not block programmatic assignments to <see cref="Text"/>, <see cref="ResetDocument(string)"/> or <see cref="ReplaceSelection(string)"/>.</remarks>
    public bool IsReadOnly
    {
        get { VerifyOwnerThread(); return _isReadOnly; }
        set
        {
            VerifyOwnerThread();
            if (_isReadOnly == value) return;
            _isReadOnly = value;
            unchecked { _inputRevision++; }
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets the maximum text length accepted from user input.</summary>
    /// <value>The limit in UTF-16 code units, counting each CRLF pair as one, or <see langword="null"/> for no limit.</value>
    /// <remarks>The limit constrains user edits; programmatic text replacement is not truncated by it.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than zero.</exception>
    public int? MaxLength
    {
        get { VerifyOwnerThread(); return _maxLength; }
        set
        {
            VerifyOwnerThread();
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_maxLength == value) return;
            _maxLength = value;
            unchecked { _inputRevision++; }
            ResetGrouping();
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets whether text wraps to additional visual rows at the text viewport width.</summary>
    /// <remarks>Enabling wrapping resets horizontal scroll to zero and invalidates prepared text geometry.</remarks>
    public bool WordWrap
    {
        get { VerifyOwnerThread(); return _wordWrap; }
        set
        {
            VerifyOwnerThread();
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

    /// <summary>Gets or replaces the complete document text.</summary>
    /// <remarks>When the value changes, assignment clears the entire supplied undo history and resets the anchor and caret and both scroll offsets to zero. An unchanged assignment is a no-op. This programmatic operation is not restricted by <see cref="IsReadOnly"/> or <see cref="MaxLength"/>; use <see cref="ResetDocument(string)"/> to clear history and reset state even when the text is unchanged.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The text contains a value that the editor does not accept.</exception>
    public string Text
    {
        get { VerifyOwnerThread(); return _text; }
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
    public int SelectionStart { get { VerifyOwnerThread(); return Math.Min(_anchor, _caret); } }

    /// <summary>Gets the number of UTF-16 code units in the current selection.</summary>
    public int SelectionLength { get { VerifyOwnerThread(); return Math.Abs(_caret - _anchor); } }

    /// <summary>Gets the grapheme-aligned UTF-16 anchor of the current selection.</summary>
    public int SelectionAnchor { get { VerifyOwnerThread(); return _anchor; } }

    /// <summary>Gets the grapheme-aligned UTF-16 active caret of the current selection.</summary>
    public int CaretIndex { get { VerifyOwnerThread(); return _caret; } }

    /// <summary>Selects a range whose endpoints are text-element boundaries.</summary>
    /// <param name="start">The UTF-16 offset of the selection's lower endpoint.</param>
    /// <param name="length">The number of UTF-16 code units in the selected range.</param>
    /// <exception cref="ArgumentOutOfRangeException">The range is outside the document.</exception>
    /// <exception cref="ArgumentException">Either endpoint is not a text-element boundary.</exception>
    public void Select(int start, int length)
    {
        VerifyOwnerThread();
        if (start < 0 || length < 0 || start > _text.Length || length > _text.Length - start)
            throw new ArgumentOutOfRangeException(start < 0 || start > _text.Length ? nameof(start) : nameof(length));
        int end = start + length;
        if (!TextBoundary.AreTextElementBoundaries(_text, start, end))
            throw new ArgumentException("Selection endpoints must be text-element boundaries.");
        SetSelection(start, end, publishSelection: true);
    }

    private TextSelectionChangedEventArgs? SetSelection(int anchor, int caret, bool publishSelection,
        int? notificationOldAnchor = null, int? notificationOldCaret = null)
    {
        int previousAnchor = _anchor, previousCaret = _caret;
        _anchor = anchor; _caret = caret; _caretVisualLine = -1; _preferredCaretX = null;
        TextSelectionChangedEventArgs? selectionChange = CreateSelectionChanged(
            notificationOldAnchor ?? previousAnchor, notificationOldCaret ?? previousCaret, _anchor, _caret);
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        ResetGrouping(); _ensureCaretVisible = true;
        NotifyChanged(UiChangeKind.Paint);
        if (publishSelection) PublishSelectionChanged(selectionChange);
        return selectionChange;
    }

    /// <summary>Replaces the selection programmatically, regardless of read-only and maximum-length settings.</summary>
    /// <param name="text">The replacement text.</param>
    /// <remarks>This programmatic replacement is atomic and is not restricted by <see cref="IsReadOnly"/> or <see cref="MaxLength"/>. If the replacement cannot be recorded within the attached history's limits, the text stays unchanged and <see cref="OperationFailed"/> is raised.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The replacement contains malformed UTF-16.</exception>
    public void ReplaceSelection(string text)
    {
        VerifyOwnerThread();
        ValidateText(text, nameof(text));
        int start = Math.Min(_anchor, _caret), end = Math.Max(_anchor, _caret);
        ReplaceRange(start, end, text, EditKind.Atomic, enforceMaxLength: false, textAlreadyValidated: true);
    }

    /// <summary>Gets or sets the syntax-highlighting definition applied to the document.</summary>
    /// <remarks>A definition that cannot be applied leaves the text usable without that highlighting and reports the reason through <see cref="HighlightingDiagnostic"/>.</remarks>
    public TextEditorHighlighting? Highlighting
    {
        get { VerifyOwnerThread(); return _highlighting; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_highlighting, value) && _highlightingDiagnostic is null) return;
            if (value?.FollowsTheme == true)
                _themePalette = FindThemePalette() ?? value.InitialPalette;
            TextEditorHighlighting? effective = value?.ForPalette(_themePalette);
            TextEditorHighlightingRoleSnapshot? roles = null;
            TextEditorHighlightingPassBudget? materializationBudget = null;
            TextEditorHighlighting.CssLexicalCache? lexicalCache = null;
            TextEditorHighlightingSnapshot? snapshot = effective?.CreateSnapshotForEditor(_text, _textRevision,
                priorCache: null, previousText: null, previousRevision: 0, singleDelta: null,
                group: null, undo: false, captureRoles: value?.FollowsTheme == true,
                out roles, out materializationBudget, out lexicalCache);
            _highlighting = value;
            _effectiveHighlighting = effective;
            _highlightingRoles = roles;
            _highlightingCssCache = null;
            _highlightingRoleColours = null;
            _highlightingSnapshot = snapshot;
            _highlightingDiagnostic = snapshot?.Diagnostic;
            if (roles is not null) RecolourFollowingThemeHighlighting(materializationBudget);
            _highlightingCssCache = _highlightingDiagnostic is null ? lexicalCache : null;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    /// <summary>Gets the current highlighting fallback diagnostic, if the definition could not be applied.</summary>
    public string? HighlightingDiagnostic
    {
        get { VerifyOwnerThread(); return _highlightingDiagnostic; }
    }

    /// <summary>Raised after the document text changes.</summary>
    /// <remarks>Selection, scrolling, placeholder and style changes do not raise this event.</remarks>
    public event EventHandler? TextChanged
    {
        add { VerifyOwnerThread(); _textChanged += value; }
        remove { VerifyOwnerThread(); _textChanged -= value; }
    }

    /// <summary>Raised after the current anchor or active caret changes.</summary>
    public event EventHandler<TextSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="TextChanged"/> after a document change.</summary>
    /// <param name="args">The event arguments for this notification.</param>
    /// <remarks>Override to observe or extend text-change notification. Call <c>base.OnTextChanged(args)</c> to notify registered handlers.</remarks>
    protected virtual void OnTextChanged(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _textChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the anchor or active caret changes.</summary>
    /// <param name="args">The immutable old and new anchor/caret values.</param>
    /// <remarks>Override to observe or extend selection notification. Call <c>base.OnSelectionChanged(args)</c> to notify registered handlers.</remarks>
    protected virtual void OnSelectionChanged(TextSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _selectionChanged?.Invoke(this, args);
    }

    private TextSelectionChangedEventArgs? CaptureSelectionChanged(int oldAnchor, int oldCaret) =>
        oldAnchor == _anchor && oldCaret == _caret ? null : new(oldAnchor, oldCaret, _anchor, _caret);

    private static TextSelectionChangedEventArgs? CreateSelectionChanged(int oldAnchor, int oldCaret, int newAnchor, int newCaret) =>
        oldAnchor == newAnchor && oldCaret == newCaret ? null : new(oldAnchor, oldCaret, newAnchor, newCaret);

    internal void PublishSelectionChanged(TextSelectionChangedEventArgs? args)
    {
        if (args is not null) OnSelectionChanged(args);
    }

    /// <summary>Raises <see cref="OperationFailed"/> for an operation the editor could not complete.</summary>
    /// <param name="args">The operation diagnostic.</param>
    /// <remarks>Override to observe or extend failure notification. Call <c>base.OnOperationFailed(args)</c> to notify registered handlers.</remarks>
    protected virtual void OnOperationFailed(TextEditorOperationFailedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _operationFailed?.Invoke(this, args);
    }

    internal long TextPublicationRevision => _textRevision;
    /// <summary>Raised when an editor operation cannot be completed, for example when an undo state exceeds history limits.</summary>
    public event EventHandler<TextEditorOperationFailedEventArgs>? OperationFailed
    {
        add { VerifyOwnerThread(); _operationFailed += value; }
        remove { VerifyOwnerThread(); _operationFailed -= value; }
    }
    internal int Anchor => _anchor;
    internal int Caret => _caret;
    internal long TextRevision => _accessibilityRevision;
    internal long InputRevision => _inputRevision;
    internal override bool TryGetTextInputRevision(out long revision) { revision = _inputRevision; return true; }
    internal override bool AcceptsNativeTextModifiers(bool control, bool alt) => !(control && !alt);
    internal override bool AcceptsTextRepeat(string? text, EditorKey? action) =>
        (text is null) != (action is null) &&
        (action is null || action is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
            EditorKey.Home or EditorKey.End or EditorKey.Backspace or EditorKey.Delete) &&
        (!IsReadOnly || text is null && action is not (EditorKey.Backspace or EditorKey.Delete));
    internal override bool AcceptsKeymapText(bool shortcut, bool levelThree, bool alt, bool super,
        out bool usesLevelThree)
    {
        usesLevelThree = levelThree;
        return !shortcut || levelThree && !alt && !super;
    }
    internal override bool ApplyTextRepeat(string? text, EditorKey? action, bool shift,
        out TextSelectionChangedEventArgs? selectionChange)
    {
        selectionChange = null;
        if (text is not null) return InputCommittedText(text);
        if (action is not EditorKey key) return false;
        int oldAnchor = _anchor, oldCaret = _caret;
        bool handled = HandleKey(key, shift, false, deferSelectionPublication: true);
        if (handled && key is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
            EditorKey.Home or EditorKey.End)
            selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
        return handled;
    }
    internal override void PublishTextSelectionChange(TextSelectionChangedEventArgs? selectionChange) =>
        PublishSelectionChanged(selectionChange);
    internal override bool HandlesDocumentPageNavigation => true;
    internal override bool HandleDocumentPageNavigation(ControlCoordinator coordinator, EditorKey key,
        bool shift, bool control, bool alt, bool super) =>
        (key is EditorKey.PageUp or EditorKey.PageDown) && !control && !alt && !super &&
        coordinator.EditorPageNavigationKeyPressed(this, key, shift);
    internal long AccessibilityRevision => _accessibilityRevision;
    internal double VerticalScroll => _verticalScroll;
    internal TextEditorGeometry? AccessibilityGeometry => _geometry;
    internal int AccessibilityCaretVisualLine => _caretVisualLine;
    internal double AccessibilityHorizontalScroll => _horizontalScroll;
    internal double AccessibilityVerticalScroll => _verticalScroll;
    internal long ScrollBarLayoutRevision => _scrollBarLayoutRevision;
    internal override bool CanExecuteClipboardCommand(EditorKey key) => key switch
    {
        EditorKey.Copy => SelectionLength > 0,
        EditorKey.Cut => !IsReadOnly && SelectionLength > 0,
        EditorKey.Paste => !IsReadOnly,
        _ => false
    };
    internal bool HorizontalScrollBarGutterEnabled => _showHorizontalScrollBar && !_wordWrap;
    internal ThemeAppearance TestingThemeAppearance => FindThemeAppearance();
    internal string TestingHighlightingProfile => _highlighting is null ? "off" :
        _effectiveHighlighting?.IsBuiltIn == true ? "built-in" : "custom";
    internal TextEditorHighlightingPalette? TestingHighlightingPalette =>
        _effectiveHighlighting?.IsBuiltIn == true ? _effectiveHighlighting.BuiltInPalette : null;
    internal bool TryGetTestingHighlightingForeground(int utf16Index, out RgbaColor foreground)
    {
        if (_highlightingSnapshot is { } snapshot && snapshot.TryGetForeground(utf16Index, out foreground)) return true;
        foreground = default;
        return false;
    }
    /// <summary>Gets or sets whether this editor reserves a themed vertical scrollbar gutter and shows the bar when its document overflows.</summary>
    /// <remarks>The default is <see langword="false"/>. When enabled, the gutter remains reserved for short documents so wrapping does not change when content starts to overflow.</remarks>
    public bool ShowVerticalScrollBar
    {
        get { VerifyOwnerThread(); return _showVerticalScrollBar; }
        set
        {
            VerifyOwnerThread();
            if (_showVerticalScrollBar == value) return;
            _showVerticalScrollBar = value;
            unchecked { _scrollBarLayoutRevision++; }
            if (_wordWrap)
            {
                _geometryDirty = true;
                _geometryWidth = -1;
                _placeholderGeometry = null;
                _placeholderGeometryFontSize = -1;
            }
            _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.State);
        }
    }
    /// <summary>Gets or sets whether this editor reserves and shows a horizontal scrollbar for overflowing unwrapped text.</summary>
    /// <remarks>The default is <see langword="false"/>. When enabled, the gutter remains reserved while unwrapped; Word Wrap hides the bar and returns that space to the text viewport.</remarks>
    public bool ShowHorizontalScrollBar
    {
        get { VerifyOwnerThread(); return _showHorizontalScrollBar; }
        set
        {
            VerifyOwnerThread();
            if (_showHorizontalScrollBar == value) return;
            bool gutterWasEnabled = HorizontalScrollBarGutterEnabled;
            _showHorizontalScrollBar = value;
            if (gutterWasEnabled == HorizontalScrollBarGutterEnabled) return;
            unchecked { _scrollBarLayoutRevision++; }
            _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.State);
        }
    }
    internal double FrameWidth => TryGetEffectiveStyle(StyleProperties.TextEditorFrameWidth, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.TextEditorFrameWidthValue;
    internal double CaretWidth => TryGetEffectiveStyle(StyleProperties.TextEditorCaretWidth, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.TextEditorCaretWidthValue;
    internal LogicalBounds GetTextBounds(LogicalBounds bounds) =>
        GetTextBounds(bounds, CaptureScrollBarMetrics());
    internal LogicalBounds GetTextBounds(LogicalBounds bounds, TextEditorScrollBarMetrics metrics) =>
        TextEditorDrawing.TextBounds(bounds, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled, metrics, FrameWidth);
    internal LogicalBounds GetVerticalScrollBarTrackBounds(LogicalBounds bounds) =>
        TextEditorDrawing.VerticalScrollBarTrackBounds(bounds, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled, CaptureScrollBarMetrics(), FrameWidth);
    internal LogicalBounds GetHorizontalScrollBarTrackBounds(LogicalBounds bounds) =>
        TextEditorDrawing.HorizontalScrollBarTrackBounds(bounds, HorizontalScrollBarGutterEnabled, _showVerticalScrollBar, CaptureScrollBarMetrics(), FrameWidth);
    internal LogicalBounds GetSharedScrollBarCornerBounds(LogicalBounds bounds) =>
        TextEditorDrawing.SharedScrollBarCornerBounds(bounds, _showVerticalScrollBar, HorizontalScrollBarGutterEnabled, CaptureScrollBarMetrics(), FrameWidth);

    private TextEditorScrollBarMetrics CaptureScrollBarMetrics() => new(
        TryGetEffectiveStyle(StyleProperties.ScrollBarMinimumThumbLength, out EffectiveStyle<double> minimumThumbLength)
            ? minimumThumbLength.Value : FrameworkStyleDefaults.ScrollBarMinimumThumbLength.Value.Value,
        TryGetEffectiveStyle(StyleProperties.TextEditorScrollBarGutterWidth, out EffectiveStyle<double> gutterWidth)
            ? gutterWidth.Value : FrameworkStyleDefaults.TextEditorScrollBarGutterWidth.Value.Value,
        TryGetEffectiveStyle(StyleProperties.TextEditorScrollBarSeparatorWidth, out EffectiveStyle<double> separatorWidth)
            ? separatorWidth.Value : FrameworkStyleDefaults.TextEditorScrollBarSeparatorWidth.Value.Value);
    internal TextEditorScrollBarMetrics ScrollBarMetrics => CaptureScrollBarMetrics();
    internal bool TryGetScrollBarPointerTarget(LogicalBounds bounds, double x, double y,
        out bool corner, out ScrollBarOrientation orientation)
    {
        corner = false;
        orientation = default;
        if (_showVerticalScrollBar && HorizontalScrollBarGutterEnabled && GetSharedScrollBarCornerBounds(bounds).Contains(x, y))
        { corner = true; return true; }
        if (HorizontalScrollBarGutterEnabled && GetHorizontalScrollBarTrackBounds(bounds).Contains(x, y))
        { orientation = ScrollBarOrientation.Horizontal; return true; }
        if (_showVerticalScrollBar && GetVerticalScrollBarTrackBounds(bounds).Contains(x, y))
        { orientation = ScrollBarOrientation.Vertical; return true; }
        return false;
    }

    internal bool HasScrollBars { get { VerifyOwnerThread(); return _showVerticalScrollBar || _showHorizontalScrollBar; } }

    internal bool TryGetScrollBarGeometry(ScrollBarOrientation orientation, LogicalBounds bounds, LogicalBounds clip,
        out ScrollBarGeometry geometry)
    {
        VerifyOwnerThread();
        geometry = default;
        if (orientation == ScrollBarOrientation.Vertical && !_showVerticalScrollBar ||
            orientation == ScrollBarOrientation.Horizontal && !HorizontalScrollBarGutterEnabled) return false;
        bool hasDocument = _text.Length != 0;
        TextEditorScrollBarMetrics metrics = CaptureScrollBarMetrics();
        TextEditorScrollBarLayout layout = orientation == ScrollBarOrientation.Vertical
            ? TextEditorDrawing.GetVerticalScrollBarLayout(bounds, enabled: true,
                horizontalEnabled: HorizontalScrollBarGutterEnabled, hasDocument,
                extent: _geometry?.ContentHeight ?? 0, metrics, FrameWidth)
            : TextEditorDrawing.GetHorizontalScrollBarLayout(bounds, enabled: true,
                verticalEnabled: _showVerticalScrollBar, hasDocument,
                extent: _geometry?.ContentWidth ?? 0, metrics, FrameWidth, CaretWidth);
        LogicalBounds track = layout.Track;
        LogicalBounds hitTrack = IntersectScrollBounds(track, clip);
        double extent = layout.Extent, viewport = layout.ViewportLength;
        if (!layout.IsVisible || !HasPositiveScrollBounds(track) ||
            !double.IsFinite(extent) || !double.IsFinite(viewport) || viewport <= 0) return false;
        geometry = new(orientation, bounds, clip, track, hitTrack, extent, viewport, layout.Range, metrics,
            _scrollBarLayoutRevision, AttachmentVersion);
        return true;
    }

    internal override UiElement? ResolvePublicHitOwner(Control hit) => ReferenceEquals(hit, this) ? this : null;

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (!root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY)) return null;
        if (!ReferenceEquals(target, this) || !HasScrollBars ||
            !root.TryPreparePointerOwnerGeometry(this, candidate: null,
                out ControlCoordinator.PointerOwnerGeometry ownerGeometry) ||
            !TryGetScrollBarPointerTarget(ownerGeometry.DrawingBounds, sourceX, sourceY, out bool corner,
                out ScrollBarOrientation orientation)) return null;

        if (corner)
            return CaptureScrollBarPointerAdmission(default, ownerGeometry, root, hasHostViewport,
                hostViewport, consumeOnly: true);
        if (!TryGetPointerScrollBarClip(ownerGeometry.Clip, hasHostViewport, hostViewport, root,
                candidate: null, out LogicalBounds effectiveClip)) return null;
        if (!TryGetScrollBarGeometry(orientation, ownerGeometry.DrawingBounds, effectiveClip,
                out ScrollBarGeometry geometry) || !geometry.HitTrack.Contains(sourceX, sourceY))
            return CaptureScrollBarPointerAdmission(default, ownerGeometry, root, hasHostViewport,
                hostViewport, consumeOnly: true);
        return CaptureScrollBarPointerAdmission(geometry, ownerGeometry, root, hasHostViewport,
            hostViewport, consumeOnly: false);
    }

    private ScrollBarPointerAdmission CaptureScrollBarPointerAdmission(ScrollBarGeometry geometry,
        ControlCoordinator.PointerOwnerGeometry ownerGeometry, ControlCoordinator root,
        bool hasHostViewport, LogicalBounds hostViewport, bool consumeOnly)
    {
        Control? focused = root.FocusedControlForOwner;
        return new(consumeOnly ? default : geometry.Orientation, geometry, ownerGeometry,
            root.CaptureDisableRevisionStampForOwner(this), focused, focused?.AttachmentVersion ?? 0,
            AttachmentVersion, root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner,
            root.InteractionGenerationForOwner, root.IsKeyboardFocusedForOwner,
            hasHostViewport, hostViewport, consumeOnly);
    }

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is ScrollBarPointerAdmission captured &&
        ReferenceEquals(target, this) && IsCurrentScrollBarAdmission(captured, root);

    private bool IsCurrentScrollBarAdmission(ScrollBarPointerAdmission admission, ControlCoordinator root)
    {
        if (IsDisposed || !IsAttached || !IsEnabled || root.IsDisposedForOwner || root.HasInputOwner ||
            AttachmentVersion != admission.EditorAttachment || !admission.DisableStamp.IsCurrent ||
            root.InputRevisionForOwner != admission.InputRevision ||
            root.KeyboardFocusRevisionForOwner != admission.FocusRevision ||
            root.InteractionGenerationForOwner != admission.InteractionGeneration ||
            !ReferenceEquals(root.FocusedControlForOwner, admission.FocusedControl) ||
            (admission.FocusedControl is { } focused &&
                (focused.IsDisposed || focused.AttachmentVersion != admission.FocusedAttachment)) ||
            root.IsKeyboardFocusedForOwner != admission.KeyboardFocused ||
            !root.IsInputViewportCurrent(admission.HasHostViewport, admission.HostViewport) ||
            !root.IsInputFocusOwnerEligible(this) ||
            !root.IsVisibleForInputForOwner(this) ||
            !root.TryGetPointerOwnerContentGeometry(this, candidate: null,
                out ControlCoordinator.PointerOwnerGeometry currentGeometry) || currentGeometry != admission.OwnerGeometry)
            return false;
        return true;
    }

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (!root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY)) return false;
        if (admission is not ScrollBarPointerAdmission captured || !ReferenceEquals(target, this) ||
            !IsCurrentScrollBarAdmission(captured, root)) return false;
        if (captured.ConsumeOnly) return true;
        if (NeedsGeometry || AccessibilityGeometry is null ||
            !TryGetPointerScrollBarGeometry(captured.Orientation, captured.OwnerGeometry, captured.HasHostViewport,
                captured.HostViewport, root, candidate: null, out ScrollBarGeometry geometry) || geometry != captured.Geometry ||
            !TryGetScrollBarPointerTarget(geometry.Bounds, sourceX, sourceY, out bool corner, out ScrollBarOrientation orientation) ||
            corner || orientation != captured.Orientation || !geometry.HitTrack.Contains(sourceX, sourceY)) return false;

        if (!BeginScrollBarGesture(geometry, sourceX, sourceY, captured.DisableStamp, captured.FocusedControl,
                captured.FocusedAttachment, captured.FocusRevision, captured.KeyboardFocused,
                captured.InteractionGeneration, captured.HasHostViewport, captured.HostViewport,
                out long identity, out bool dragging, out double pageOffset)) return false;
        if (!TryGetScrollBarCapture(identity, out ScrollBarCapture capture)) return false;
        var operation = new ScrollBarPointerOperation(captured) { Capture = capture };
        _scrollBarPointerOperation = operation;
        operation.PageOffset = pageOffset;
        operation.Dragging = dragging;
        token = operation;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, ControlCoordinator root)
    {
        if (admission is not ScrollBarPointerAdmission captured || token is not ScrollBarPointerOperation operation ||
            !ReferenceEquals(operation.Admission, captured) || !ReferenceEquals(_scrollBarPointerOperation, operation)) return false;
        operation.PhysicalCapture = physicalCapture;
        operation.HasPhysicalCapture = true;
        if (!IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true)) return false;
        bool Current() => IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true);
        if (!root.SetActivePathGuarded(this, Current)) return false;
        if (!operation.Dragging)
        {
            bool changed = ApplyScrollBarGestureOffset(operation.Capture.Identity, operation.PageOffset);
            if (changed && Current()) root.NotifyInputOwnerChanged();
            else if (!Current()) return false;
        }
        return Current();
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token,
        ControlCoordinator root)
    {
        if (token is ScrollBarPointerOperation operation && ReferenceEquals(_scrollBarPointerOperation, operation))
        {
            RetireScrollBarGesture(operation.Capture);
            _scrollBarPointerOperation = null;
        }
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is ScrollBarPointerOperation operation && ReferenceEquals(_scrollBarPointerOperation, operation);

    internal override bool OwnsPointerOperationLifecycleToken(object token) => OwnsPointerOperationToken(token);

    internal override bool CancelPointerOperationDuringPreparation(object token) => OwnsPointerOperationToken(token);

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => token is ScrollBarPointerOperation operation &&
        ReferenceEquals(_scrollBarPointerOperation, operation) &&
        IsCurrentScrollBarPointerOperation(operation, root, requireCurrentGeometry);

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is not ScrollBarPointerOperation operation || !ReferenceEquals(_scrollBarPointerOperation, operation)) return true;
        if (!root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY))
        {
            CancelOwnedPointerOperation(operation, root, reconciliation: true);
            return true;
        }
        root.EnsureCurrentForOwner();
        if (!IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, operation, this, operation.PhysicalCapture,
                out ControlCoordinator.PhysicalPointerCaptureState nextCapture))
        {
            CancelOwnedPointerOperation(operation, root, reconciliation: true);
            return true;
        }
        operation.PhysicalCapture = nextCapture;
        if (!IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true))
        {
            CancelOwnedPointerOperation(operation, root, reconciliation: true);
            return true;
        }
        bool changed = UpdateScrollBarGesture(operation.Capture.Identity, sourceX, sourceY);
        if (!IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true))
        {
            CancelOwnedPointerOperation(operation, root, reconciliation: true);
            return true;
        }
        if (changed) root.NotifyInputOwnerChanged();
        if (!IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true))
            CancelOwnedPointerOperation(operation, root, reconciliation: true);
        return true;
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not ScrollBarPointerOperation operation || !ReferenceEquals(_scrollBarPointerOperation, operation)) return false;
        reservation = operation;
        return true;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (token is not ScrollBarPointerOperation operation || !ReferenceEquals(reservation, operation) ||
            !ReferenceEquals(_scrollBarPointerOperation, operation)) return true;
        if (root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY))
            CompleteScrollBarPointerRelease(operation, sourceX, sourceY, root);
        else
            CancelOwnedPointerOperation(operation, root, reconciliation: true);
        return true;
    }

    private void CompleteScrollBarPointerRelease(ScrollBarPointerOperation operation, double x, double y,
        ControlCoordinator root)
    {
        bool physicalRetired = false;
        Exception? primaryFailure = null;
        try
        {
            root.EnsureCurrentForOwner();
            if (!IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true) ||
                !PrepareScrollBarGestureRelease(operation.Capture.Identity, x, y, out ScrollBarRelease release))
            {
                CancelOwnedPointerOperation(operation, root, reconciliation: true);
                return;
            }
            if (!root.TryRetirePhysicalPointerCapture(this, operation, this, operation.PhysicalCapture,
                    out ControlCoordinator.MenuInputState retiredState)) return;
            physicalRetired = true;
            bool CleanupCurrent() => operation.HasPhysicalCapture &&
                root.IsRetiredPhysicalPointerGrantCurrent(operation.PhysicalCapture, retiredState);
            if (!root.SetActivePathGuarded(null, CleanupCurrent) ||
                !root.ReleaseRetiredContentPointerCapture(retiredState) || !CleanupCurrent()) return;

            root.EnsureCurrentForOwner();
            if (!IsRetiredScrollBarPointerOperationCurrent(operation, retiredState, root) ||
                !TryGetPointerScrollBarGeometry(release.Geometry.Orientation, candidate: null,
                    hasHostViewport: operation.Admission.HasHostViewport,
                    hostViewport: operation.Admission.HostViewport, root,
                    out ScrollBarGeometry completedGeometry) || completedGeometry != release.Geometry ||
                !PublishScrollBarGestureRelease(release, completedGeometry)) return;
            if (release.Publish && IsRetiredScrollBarPointerOperationCurrent(operation, retiredState, root) &&
                TryGetPointerScrollBarGeometry(release.Geometry.Orientation, candidate: null,
                    hasHostViewport: operation.Admission.HasHostViewport,
                    hostViewport: operation.Admission.HostViewport, root,
                    out completedGeometry) && completedGeometry == release.Geometry)
                root.NotifyInputOwnerChanged();
        }
        catch (Exception error)
        {
            primaryFailure = error;
            throw;
        }
        finally
        {
            Exception? cleanupFailure = null;
            try { RetireScrollBarGesture(operation.Capture); }
            catch (Exception error) { cleanupFailure = error; }
            if (ReferenceEquals(_scrollBarPointerOperation, operation))
                _scrollBarPointerOperation = null;

            ControlCoordinator.MenuInputState retiredState = default;
            bool retiredInCleanup = false;
            if (!physicalRetired && operation.HasPhysicalCapture)
            {
                try
                {
                    retiredInCleanup = root.TryRetirePhysicalPointerCapture(this, operation, this,
                        operation.PhysicalCapture, out retiredState);
                }
                catch (Exception error)
                {
                    cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error);
                }
                if (retiredInCleanup)
                {
                    physicalRetired = true;
                    bool CleanupCurrent() => root.IsRetiredPhysicalPointerGrantCurrent(operation.PhysicalCapture, retiredState);
                    bool pathCleared = false;
                    try { pathCleared = root.SetActivePathGuarded(null, CleanupCurrent); }
                    catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
                    if (pathCleared)
                    {
                        try { root.ReleaseRetiredContentPointerCapture(retiredState); }
                        catch (Exception error) { cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error); }
                    }
                }
            }
            if (primaryFailure is null && cleanupFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
    }

    private bool IsRetiredScrollBarPointerOperationCurrent(ScrollBarPointerOperation operation,
        ControlCoordinator.MenuInputState retiredState, ControlCoordinator root)
    {
        ScrollBarCapture capture = operation.Capture;
        return ReferenceEquals(_scrollBarPointerOperation, operation) &&
            root.IsRetiredPhysicalPointerGrantCurrent(operation.PhysicalCapture, retiredState) &&
            root.KeyboardFocusRevisionForOwner == capture.FocusRevision &&
            ReferenceEquals(root.FocusedControlForOwner, capture.FocusedControl) &&
            (capture.FocusedControl is not { } focused || !focused.IsDisposed &&
                focused.AttachmentVersion == capture.FocusedAttachment) &&
            root.IsKeyboardFocusedForOwner == capture.KeyboardFocused && capture.DisableStamp is { IsCurrent: true } &&
            root.IsInputViewportCurrent(capture.HasHostViewport, capture.HostViewport) &&
            !IsDisposed && IsAttached && AttachmentVersion == capture.EditorAttachment && IsEnabled &&
            root.IsInputFocusOwnerEligible(this) && root.IsVisibleForInputForOwner(this);
    }

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root, bool reconciliation)
    {
        if (token is not ScrollBarPointerOperation operation || !ReferenceEquals(_scrollBarPointerOperation, operation)) return false;
        RetireScrollBarGesture(operation.Capture);
        if (ReferenceEquals(_scrollBarPointerOperation, operation)) _scrollBarPointerOperation = null;
        if (!operation.HasPhysicalCapture ||
            !root.TryRetirePhysicalPointerCapture(this, operation, this, operation.PhysicalCapture,
                out ControlCoordinator.MenuInputState retiredState)) return true;
        bool CleanupCurrent() => root.IsRetiredPhysicalPointerGrantCurrent(operation.PhysicalCapture, retiredState);
        if (!root.SetActivePathGuarded(null, CleanupCurrent)) return true;
        root.ReleaseRetiredContentPointerCapture(retiredState);
        return true;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (token is not ScrollBarPointerOperation operation || !ReferenceEquals(_scrollBarPointerOperation, operation) ||
            !IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: false)) return false;
        return !validatePointerOwnerGeometry ||
            TryGetPointerScrollBarGeometry(operation.Capture.Geometry.Orientation, candidate,
                operation.Admission.HasHostViewport, operation.Admission.HostViewport, root,
                out ScrollBarGeometry geometry) && geometry == operation.Capture.Geometry &&
            IsCurrentScrollBarGesture(operation.Capture.Identity, operation.Capture.Geometry);
    }

    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root) =>
        token is ScrollBarPointerOperation operation && ReferenceEquals(_scrollBarPointerOperation, operation) &&
        root.SetActivePathGuarded(this, () => IsCurrentScrollBarPointerOperation(operation, root,
            requireGeometry: false));

    private bool TryGetPointerScrollBarGeometry(ScrollBarOrientation orientation,
        ControlCoordinator.PointerOwnerGeometry ownerGeometry, bool hasHostViewport, LogicalBounds hostViewport,
        ControlCoordinator root, BlockLayoutResult? candidate, out ScrollBarGeometry geometry)
    {
        geometry = default;
        return TryGetPointerScrollBarClip(ownerGeometry.Clip, hasHostViewport, hostViewport, root,
                candidate, out LogicalBounds clip) &&
            TryGetScrollBarGeometry(orientation, ownerGeometry.DrawingBounds, clip, out geometry);
    }

    private bool TryGetPointerScrollBarClip(LogicalBounds ownerClip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root, BlockLayoutResult? candidate,
        out LogicalBounds sourceClip)
    {
        LogicalBounds hostClip = hasHostViewport
            ? IntersectScrollBounds(ownerClip, hostViewport) : ownerClip;
        return root.TryGetSourceBoundsForOwner(this, hostClip, out sourceClip, candidate);
    }

    private bool TryGetPointerScrollBarGeometry(ScrollBarOrientation orientation, BlockLayoutResult? candidate,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out ScrollBarGeometry geometry)
    {
        geometry = default;
        return root.TryGetPointerOwnerContentGeometry(this, candidate,
                out ControlCoordinator.PointerOwnerGeometry ownerGeometry) &&
            TryGetPointerScrollBarGeometry(orientation, ownerGeometry, hasHostViewport, hostViewport,
                root, candidate, out geometry);
    }

    private bool IsCurrentScrollBarPointerOperation(ScrollBarPointerOperation operation,
        ControlCoordinator root, bool requireGeometry)
    {
        ScrollBarCapture capture = operation.Capture;
        if (!ReferenceEquals(_scrollBarPointerOperation, operation) || !operation.HasPhysicalCapture ||
            IsDisposed || !IsAttached || !IsEnabled || NeedsGeometry ||
            AttachmentVersion != capture.EditorAttachment || !root.IsCurrentPhysicalPointerCapture(this,
                operation, this, operation.PhysicalCapture) || capture.DisableStamp is not { IsCurrent: true } ||
            !root.IsInputFocusOwnerEligible(this) || !root.IsInputFocusTargetEligible(this) ||
            !root.IsVisibleForInputForOwner(this) ||
            root.KeyboardFocusRevisionForOwner != capture.FocusRevision ||
            root.InteractionGenerationForOwner != capture.InteractionGeneration ||
            !ReferenceEquals(root.FocusedControlForOwner, capture.FocusedControl) ||
            (capture.FocusedControl is { } focused && (focused.IsDisposed ||
                focused.AttachmentVersion != capture.FocusedAttachment)) ||
            root.IsKeyboardFocusedForOwner != capture.KeyboardFocused ||
            capture.HasHostViewport != operation.Admission.HasHostViewport ||
            capture.HostViewport != operation.Admission.HostViewport ||
            !root.IsInputViewportCurrent(capture.HasHostViewport, capture.HostViewport) ||
            !TryGetScrollBarCapture(capture.Identity, out ScrollBarCapture current) || current != capture)
            return false;
        return !requireGeometry ||
            TryGetPointerScrollBarGeometry(capture.Geometry.Orientation, candidate: null,
                operation.Admission.HasHostViewport, operation.Admission.HostViewport, root,
                out ScrollBarGeometry geometry) && geometry == capture.Geometry &&
            IsCurrentScrollBarGesture(capture.Identity, capture.Geometry);
    }

    internal bool TryGetScrollBarGesture(ControlCoordinator root, object token,
        out long identity, out ScrollBarOrientation orientation, out bool dragging)
    {
        if (token is ScrollBarPointerOperation operation && ReferenceEquals(_scrollBarPointerOperation, operation) &&
            IsCurrentScrollBarPointerOperation(operation, root, requireGeometry: true) &&
            TryGetScrollBarGesture(operation.Capture.Identity, out ScrollBarGeometry geometry, out dragging, out _))
        {
            identity = operation.Capture.Identity;
            orientation = geometry.Orientation;
            return true;
        }
        identity = 0;
        orientation = default;
        dragging = false;
        return false;
    }

    internal bool BeginScrollBarGesture(ScrollBarGeometry geometry, double x, double y,
        ControlCoordinator.DisableRevisionStamp? disableStamp, Control? focusedControl, long focusedAttachment,
        long focusRevision, bool keyboardFocused, long interactionGeneration, bool hasHostViewport,
        LogicalBounds hostViewport, out long identity, out bool dragging, out double pageOffset)
    {
        VerifyOwnerThread();
        identity = 0;
        dragging = false;
        pageOffset = 0;
        if (_scrollBarGesture is not null || !IsScrollBarGeometryCurrent(geometry) ||
            !TryGetScrollBarGestureStart(geometry, x, y, out dragging, out double grabOffset, out pageOffset)) return false;
        _pendingScrollBarRelease = null;
        identity = _scrollBarGestureSequence = unchecked(_scrollBarGestureSequence + 1);
        var capture = new ScrollBarCapture(identity, geometry, disableStamp, focusedControl, focusedAttachment,
            AttachmentVersion, focusRevision, keyboardFocused, unchecked(interactionGeneration + 1), hasHostViewport, hostViewport);
        _scrollBarGesture = new(capture, dragging, grabOffset);
        return true;
    }

    private bool TryGetScrollBarGestureStart(ScrollBarGeometry geometry, double x, double y,
        out bool dragging, out double grabOffset, out double pageOffset)
    {
        double pointer = geometry.Orientation == ScrollBarOrientation.Vertical ? y : x;
        double offset = GetScrollBarOffset(geometry.Orientation);
        LogicalBounds thumb = ScrollBar.ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength,
            offset, geometry.Orientation, geometry.Metrics.MinimumThumbLength);
        double thumbStart = geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Y : thumb.X;
        double thumbEnd = geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Bottom : thumb.Right;
        double travel = geometry.TrackLength - (geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width);
        dragging = false;
        grabOffset = 0;
        pageOffset = 0;
        if (geometry.Range <= 0 || travel <= 0 || !double.IsFinite(pointer)) return false;
        dragging = pointer >= thumbStart && pointer <= thumbEnd;
        grabOffset = dragging ? pointer - thumbStart : 0;
        pageOffset = dragging ? offset : offset + (pointer < thumbStart ? -geometry.ViewportLength : geometry.ViewportLength);
        return true;
    }

    internal bool TryGetScrollBarGesture(long identity, out ScrollBarGeometry geometry,
        out bool dragging, out double grabOffset)
    {
        VerifyOwnerThread();
        if (_scrollBarGesture is { } gesture && gesture.Identity == identity)
        {
            geometry = gesture.Geometry;
            dragging = gesture.Dragging;
            grabOffset = gesture.GrabOffset;
            return true;
        }
        geometry = default;
        dragging = false;
        grabOffset = 0;
        return false;
    }

    internal bool TryGetScrollBarCapture(long identity, out ScrollBarCapture capture)
    {
        VerifyOwnerThread();
        if (_scrollBarGesture is { } gesture && gesture.Identity == identity)
        { capture = gesture.Capture; return true; }
        capture = default;
        return false;
    }

    internal bool IsCurrentScrollBarGesture(long identity, ScrollBarGeometry geometry)
    {
        VerifyOwnerThread();
        return _scrollBarGesture is { } gesture && gesture.Identity == identity && gesture.Geometry == geometry &&
            IsScrollBarGeometryCurrent(geometry) && geometry.Range > 0 &&
            geometry.TrackLength > ThumbLength(geometry, GetScrollBarOffset(geometry.Orientation));
    }

    internal bool ApplyScrollBarGestureOffset(long identity, double offset)
    {
        VerifyOwnerThread();
        if (_scrollBarGesture is not { } gesture || gesture.Identity != identity) return false;
        double before = GetScrollBarOffset(gesture.Geometry.Orientation);
        if (offset == before) return false;
        SetScrollBarOffset(gesture.Geometry.Orientation, offset);
        return true;
    }

    internal bool UpdateScrollBarGesture(long identity, double x, double y)
    {
        VerifyOwnerThread();
        if (_scrollBarGesture is not { } gesture || gesture.Identity != identity || !gesture.Dragging ||
            !IsScrollBarGeometryCurrent(gesture.Geometry)) return false;
        double pointer = gesture.Geometry.Orientation == ScrollBarOrientation.Vertical ? y : x;
        if (!TryMapScrollBarPointer(gesture.Geometry, pointer, gesture.GrabOffset, out double offset)) return false;
        return ApplyScrollBarGestureOffset(identity, offset);
    }

    internal bool PrepareScrollBarGestureRelease(long identity, double x, double y,
        out ScrollBarRelease release)
    {
        VerifyOwnerThread();
        release = default;
        if (_scrollBarGesture is not { } gesture || gesture.Identity != identity) return false;
        double pointer = gesture.Geometry.Orientation == ScrollBarOrientation.Vertical ? y : x;
        double finalOffset = 0;
        bool publish = gesture.Dragging && IsScrollBarGeometryCurrent(gesture.Geometry) &&
            TryMapScrollBarPointer(gesture.Geometry, pointer, gesture.GrabOffset, out finalOffset);
        _scrollBarGesture = null;
        release = new(gesture.Capture, publish, publish ? finalOffset : 0);
        _pendingScrollBarRelease = release;
        return true;
    }

    internal void RetireScrollBarGesture(ScrollBarCapture capture)
    {
        if (_scrollBarGesture is { } gesture && gesture.Capture == capture) _scrollBarGesture = null;
        if (_pendingScrollBarRelease is { } release && release.Capture == capture) _pendingScrollBarRelease = null;
    }

    internal bool PublishScrollBarGestureRelease(ScrollBarRelease release,
        ScrollBarGeometry currentGeometry)
    {
        VerifyOwnerThread();
        if (_pendingScrollBarRelease != release || !release.Publish || release.Geometry != currentGeometry ||
            !IsScrollBarGeometryCurrent(currentGeometry) ||
            release.Offset == GetScrollBarOffset(currentGeometry.Orientation)) return false;
        SetScrollBarOffset(currentGeometry.Orientation, release.Offset);
        return true;
    }

    private bool IsScrollBarGeometryCurrent(ScrollBarGeometry geometry) =>
        !IsDisposed && AttachmentVersion == geometry.AttachmentVersion && _scrollBarLayoutRevision == geometry.ScrollBarRevision &&
        TryGetScrollBarGeometry(geometry.Orientation, geometry.Bounds, geometry.Clip, out ScrollBarGeometry current) &&
        current == geometry;

    private double GetScrollBarOffset(ScrollBarOrientation orientation) =>
        orientation == ScrollBarOrientation.Vertical ? _verticalScroll : _horizontalScroll;

    private void SetScrollBarOffset(ScrollBarOrientation orientation, double value)
    {
        if (orientation == ScrollBarOrientation.Vertical) SetVerticalScrollOffset(value);
        else SetHorizontalScrollOffset(value);
    }

    private static double ThumbLength(ScrollBarGeometry geometry, double offset)
    {
        LogicalBounds thumb = ScrollBar.ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength,
            offset, geometry.Orientation, geometry.Metrics.MinimumThumbLength);
        return geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
    }

    private static bool TryMapScrollBarPointer(ScrollBarGeometry geometry, double pointer,
        double grabOffset, out double offset)
    {
        offset = 0;
        double range = Math.Max(0, geometry.Extent - geometry.ViewportLength);
        LogicalBounds thumb = ScrollBar.ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength,
            0, geometry.Orientation, geometry.Metrics.MinimumThumbLength);
        double trackStart = geometry.Orientation == ScrollBarOrientation.Vertical ? geometry.Track.Y : geometry.Track.X;
        double trackLength = geometry.TrackLength;
        double thumbLength = geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
        double travel = trackLength - thumbLength;
        if (!double.IsFinite(pointer) || !double.IsFinite(grabOffset) || range <= 0 || travel <= 0) return false;
        double start = Math.Clamp(pointer - grabOffset, trackStart, trackStart + trackLength - thumbLength);
        offset = Math.Clamp((start - trackStart) / travel * range, 0, range);
        return true;
    }

    private static LogicalBounds IntersectScrollBounds(LogicalBounds a, LogicalBounds b)
    {
        double left = Math.Max(a.X, b.X), top = Math.Max(a.Y, b.Y);
        double right = Math.Min(a.Right, b.Right), bottom = Math.Min(a.Bottom, b.Bottom);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static bool HasPositiveScrollBounds(LogicalBounds bounds) =>
        double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) &&
        double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0;
    internal double TextViewportWidth(LogicalBounds bounds) => TextViewportWidth(bounds, CaptureScrollBarMetrics());
    internal double TextViewportWidth(LogicalBounds bounds, TextEditorScrollBarMetrics metrics) => Math.Max(0, GetTextBounds(bounds, metrics).Width - CaretWidth);
    internal double TextViewportHeight(LogicalBounds bounds) => TextViewportHeight(bounds, CaptureScrollBarMetrics());
    internal double TextViewportHeight(LogicalBounds bounds, TextEditorScrollBarMetrics metrics) => Math.Max(0, GetTextBounds(bounds, metrics).Height);
    internal void MarkGeometryDirty()
    {
        _geometryDirty = true;
        _geometry = null;
        _placeholderGeometry = null;
        _horizontalScroll = 0;
    }
    internal void ScrollAccessibilityRange(int start, int preferredVisualLine, bool alignBottom)
    {
        VerifyOwnerThread();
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
        VerifyOwnerThread();
        if (start < 0 || length < 0 || start > _text.Length || length > _text.Length - start)
            throw new ArgumentOutOfRangeException(start < 0 || start > _text.Length ? nameof(start) : nameof(length));
        int end = start + length;
        if (!TextBoundary.AreTextElementBoundaries(_text, start, end))
            throw new ArgumentException("Selection endpoints must be text-element boundaries.");
        int previousAnchor = _anchor, previousCaret = _caret;
        _anchor = start; _caret = end;
        _caretVisualLine = LocateVisualLine(end, preferredVisualLine);
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(previousAnchor, previousCaret);
        AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
        ResetGrouping(); _preferredCaretX = null; _ensureCaretVisible = true;
        NotifyChanged(UiChangeKind.Paint);
        PublishSelectionChanged(selectionChange);
    }
    internal bool NeedsGeometry => _geometryDirty;
    internal double FontSize => TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> value)
        ? value.Value : FrameworkFontSizeDeclaration.Value.Value;
    internal string? FontFamily => TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> value)
        ? value.Value : null;
    internal FontWeight FontWeight => TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> value) ? value.Value : FontWeight.Normal;
    private FontWeight _geometryWeight = FontWeight.Normal, _placeholderGeometryWeight = FontWeight.Normal;
    private TextSpacing _geometrySpacing, _placeholderGeometrySpacing;
    private string? _geometryFontFamily, _placeholderGeometryFontFamily;
    internal bool NeedsGeometryFor(double fontSize, double availableWidth, FontWeight weight = default) =>
        NeedsGeometryFor(fontSize, availableWidth, weight, FontFamily, GetEffectiveTextSpacing(fontSize));
    private bool NeedsGeometryFor(double fontSize, double availableWidth, FontWeight weight, string? fontFamily, TextSpacing spacing) => _geometryDirty || _geometry is null || _geometry.FontSize != fontSize || _geometryWeight != weight || _geometryFontFamily != fontFamily || _geometrySpacing != spacing ||
        _geometryAttachmentVersion != AttachmentVersion || (_wordWrap && _geometryWidth != availableWidth);

    internal void PrepareGeometry(LogicalBounds bounds, TextEditorGeometryPreparer? prepare)
    {
        VerifyOwnerThread();
        if (prepare is null) return;
        double fontSize = FontSize;
        double availableWidth = TextViewportWidth(bounds);
        FontWeight weight = FontWeight;
        string? fontFamily = FontFamily;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        long attachment = AttachmentVersion;
        long inputRevision = _inputRevision;
        string text = Text;
        if (WordWrap && availableWidth <= 0)
        {
            MarkGeometryDirty();
            return;
        }
        if (NeedsGeometryFor(fontSize, availableWidth, weight, fontFamily, spacing))
        {
            TextEditorGeometry geometry = prepare(text, fontSize, availableWidth, WordWrap, weight,
                StyledBoldRunsForLayout, fontFamily, spacing);
            if (IsDisposed || AttachmentVersion != attachment || _inputRevision != inputRevision || _text != text ||
                FontSize != fontSize || FontWeight != weight || FontFamily != fontFamily ||
                GetEffectiveTextSpacing(FontSize) != spacing)
                return;
            SetGeometry(geometry, bounds, availableWidth, weight, fontFamily, spacing);
        }
        else UpdateGeometryBounds(bounds);
        if (NeedsPlaceholderGeometryFor(fontSize, availableWidth, WordWrap, weight, fontFamily, spacing))
        {
            string placeholder = Placeholder;
            TextEditorGeometry geometry = prepare(placeholder, fontSize, availableWidth, WordWrap, weight,
                fontFamily: fontFamily, spacing: spacing);
            if (IsDisposed || AttachmentVersion != attachment || _inputRevision != inputRevision || _text != text ||
                _placeholder != placeholder || FontSize != fontSize || FontWeight != weight || FontFamily != fontFamily ||
                GetEffectiveTextSpacing(FontSize) != spacing)
                return;
            SetPlaceholderGeometry(geometry, fontSize, availableWidth, WordWrap, weight, fontFamily, spacing);
        }
    }

    /// <summary>Gets the prepared visual rows intersecting the editor's current text viewport.</summary>
    /// <param name="input">The current custom drawing input, whose content bounds define the viewport.</param>
    /// <returns>A read-only snapshot of the current prepared text geometry and visible rows.</returns>
    /// <remarks>Use the getter with the paint input for which the subclass is drawing. It reads Gubb's existing prepared geometry: rows carry hard logical-line indices and UTF-16 source ranges, including hard-break ownership. Wrapped rows share a logical-line index; empty and trailing lines are represented when they intersect the viewport. Row tops and baselines include vertical scrolling, while horizontal scroll is reported separately. The returned snapshot is copied and remains readable if retained, but does not update after later layout or scroll changes.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    protected TextEditorViewport GetViewport(CustomControlPaintInput input)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(input);

        LogicalBounds textBounds = GetTextBounds(input.ContentBounds);
        TextEditorGeometry geometry = _geometry ?? TextEditorGeometry.Empty;
        double lineHeight = geometry.LineHeight;
        double visualLineHeight = geometry.VisualLineHeight;
        double viewportHeight = TextViewportHeight(input.ContentBounds);
        double verticalScroll = _verticalScroll;
        double horizontalScroll = _horizontalScroll;
        int logicalLineCount = geometry.Lines.Count == 0
            ? 0
            : geometry.Lines[^1].LogicalLineIndex + 1;
        var visibleRows = new List<TextEditorViewportRow>();

        if (geometry.Lines.Count != 0 && double.IsFinite(lineHeight) && lineHeight >= 0 &&
            double.IsFinite(viewportHeight) && viewportHeight > 0)
        {
            (int first, int end) = geometry.GetVisibleRows(verticalScroll, verticalScroll + viewportHeight);
            for (int index = first; index < end; index++)
            {
                TextEditorLineGeometry line = geometry.Lines[index];
                double visualTop = index * lineHeight;
                double top = textBounds.Y + visualTop - verticalScroll;
                bool firstVisualRow = index == 0 ||
                    geometry.Lines[index - 1].LogicalLineIndex != line.LogicalLineIndex;
                visibleRows.Add(new TextEditorViewportRow(line.LogicalLineIndex, firstVisualRow,
                    line.Start, line.End, line.BreakEnd, top, top + line.Baseline, visualLineHeight));
            }
        }

        return new TextEditorViewport(textBounds, horizontalScroll, verticalScroll, logicalLineCount, visibleRows);
    }

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode == WhiteSpaceMode.Normal;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        if (context.IsIntrinsicWidthRequest)
            throw new NotSupportedException($"Control '{GetType().Name}' does not provide intrinsic content measurements.");
        TextEditorGeometryPreparer prepare = context.PrepareEditor ?? throw new FlexRowLayoutException(
            $"Natural TextEditor height measurement is unsupported because no editor geometry provider is available. Element '{Id ?? Tag ?? GetType().Name}', property 'height'.",
            this, "height");
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : StyleProperties.FontSize.InitialValue;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        FontWeight weight = TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> effectiveWeight)
            ? effectiveWeight.Value : StyleProperties.FontWeight.InitialValue;
        string? fontFamily = FontFamily;
        TextEditorGeometry geometry = prepare(string.Empty, fontSize, 0, false, weight, fontFamily: fontFamily, spacing: spacing);
        double height = geometry.VisualLineHeight + geometry.LineHeight + FrameWidth * 2;
        if (!double.IsFinite(height)) throw new InvalidOperationException("Layout produced a non-finite value.");
        return new ContentMeasurement(0, 0, height);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) =>
        CaptureDrawingCore(context, captureScrollBarArtwork: true);

    private ControlDrawing CaptureDrawingCore(ControlDrawingCaptureContext context, bool captureScrollBarArtwork)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> color)
            ? color.Value : FrameworkStyleDefaults.Foreground;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg)
            ? bg.Value : FrameworkStyleDefaults.TextEditorBackground.Value.Value;
        StyleProperty<RgbColor> frameProperty = context.HasFocus
            ? StyleProperties.TextEditorFocusFrameColor : StyleProperties.TextEditorFrameColor;
        RgbColor frame = Effective(frameProperty);
        bool hasFarEdge = TryGetEffectiveStyle(StyleProperties.TextEditorFarEdgeColor, out EffectiveStyle<RgbColor?> farEdgeStyle) &&
            farEdgeStyle.Value is not null;
        bool authoredFarEdge = hasFarEdge && DrawingStyleCapture.IsAuthored(this, StyleProperties.TextEditorFarEdgeColor);
        bool authoredPrimary = hasFarEdge && DrawingStyleCapture.IsAuthored(this, frameProperty);
        bool authoredBorder = hasFarEdge && DrawingStyleCapture.HasAuthoredBorder(this);
        RgbColor? farEdge = hasFarEdge && (!(authoredPrimary || authoredBorder) || authoredFarEdge)
            ? farEdgeStyle.Value : null;
        RgbColor selection = Effective(StyleProperties.TextEditorSelectionBackgroundColor);
        RgbaColor? caretColor = TryGetEffectiveStyle(StyleProperties.TextEditorCaretColor, out EffectiveStyle<RgbColor?> effectiveCaret)
            ? effectiveCaret.Value is { } explicitCaret
                ? new RgbaColor(explicitCaret.R, explicitCaret.G, explicitCaret.B, byte.MaxValue) : foreground
            : foreground;
        RgbaColor? placeholderColor = TryGetEffectiveStyle(StyleProperties.TextEditorPlaceholderColor, out EffectiveStyle<RgbColor?> effectivePlaceholder)
            ? effectivePlaceholder.Value is { } explicitPlaceholder
                ? new RgbaColor(explicitPlaceholder.R, explicitPlaceholder.G, explicitPlaceholder.B, byte.MaxValue) : foreground
            : foreground;
        RgbColor? selectionColor = TryGetEffectiveStyle(StyleProperties.TextEditorSelectionColor, out EffectiveStyle<RgbColor?> effectiveSelection)
            ? effectiveSelection.Value : FrameworkStyleDefaults.TextEditorSelectionColorValue;
        var scrollBarPaint = new ScrollBarPaintStyle(
            TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> thumbWidth) ? thumbWidth.Value : null,
            TryGetEffectiveStyle(StyleProperties.ScrollBarThumbRadius, out EffectiveStyle<double?> thumbRadius) ? thumbRadius.Value : null,
            TryGetEffectiveStyle(StyleProperties.ScrollBarThumbColor, out EffectiveStyle<RgbColor?> thumbColour) ? thumbColour.Value : null,
            TryGetEffectiveStyle(StyleProperties.ScrollBarTrackColor, out EffectiveStyle<RgbaColor?> trackColour) ? trackColour.Value : null);
        return new TextEditorDrawing(_text, _anchor, _caret, context.HasFocus, foreground,
            context.SeparateBlockDecoration ? null : background, frame, selection,
            _horizontalScroll, _verticalScroll, _geometry ?? TextEditorGeometry.Empty,
            _text.Length == 0 ? _placeholder : string.Empty, _placeholderGeometry, _highlightingSnapshot, _caretVisualLine,
            _showVerticalScrollBar, HorizontalScrollBarGutterEnabled, foreground,
            captureScrollBarArtwork && (_showVerticalScrollBar || HorizontalScrollBarGutterEnabled)
                ? DrawingStyleCapture.CaptureRangeThumbImage(this, StyleProperties.TextEditorScrollBarThumbImage) : null,
            farEdge, scrollBarPaint, context.RoundedEditorContour,
            CaptureScrollBarMetrics(), caretColor, CaretWidth, placeholderColor, selectionColor, FrameWidth,
            context.RoundedEditorTextClip);
    }

    internal override DrawingSurfaceCapture? CaptureDrawingSurface(in LayoutBox layoutBox)
    {
        DrawingSurfaceCapture capture = DrawingStyleCapture.CaptureDrawingSurface(this, layoutBox);
        return capture with { EditorTextClip = DrawingStyleCapture.CaptureEditorTextClip(
            capture.ContentContour, FrameWidth) };
    }

    internal override (ControlDrawing Drawing, CapturedBoxDecoration? Decoration, RoundedBoxContour? RoundedClip)
        CaptureDragRepresentation(LogicalBounds bounds, TextContentMeasurer? measureText)
    {
        RoundedBoxContour? roundedClip = DrawingStyleCapture.CaptureEditorDragClip(this, bounds);
        RoundedBoxContour? textClip = DrawingStyleCapture.CaptureEditorTextClip(roundedClip, FrameWidth);
        var context = new ControlDrawingCaptureContext(MeasureText: measureText,
            RoundedEditorContour: roundedClip, RoundedEditorTextClip: textClip);
        return (CaptureDrawingCore(context, captureScrollBarArtwork: false), DrawingStyleCapture.CaptureBoxDecoration(this), roundedClip);
    }

    private RgbColor Effective(StyleProperty<RgbColor> property) => TryGetEffectiveStyle(property, out EffectiveStyle<RgbColor> value) ? value.Value : property.InitialValue;

    private double _horizontalScroll, _verticalScroll;
    private TextEditorGeometry? _geometry;
    private TextEditorGeometry? _placeholderGeometry;
    private long _geometryAttachmentVersion = -1, _placeholderGeometryAttachmentVersion = -1;
    private double _placeholderGeometryFontSize = -1;
    private double _placeholderGeometryWidth = -1;
    private bool _placeholderGeometryWordWrap;

    /// <summary>Gets or sets display-only text shown while <see cref="Text"/> is empty.</summary>
    /// <remarks>The placeholder is drawn using the editor's prepared text geometry and does not become document text.</remarks>
    public string Placeholder
    {
        get { VerifyOwnerThread(); return _placeholder; }
        set
        {
            VerifyOwnerThread(); ValidateText(value, nameof(value));
            if (string.Equals(_placeholder, value, StringComparison.Ordinal)) return;
            bool wasPlaceholderShown = IsPlaceholderShown;
            _placeholder = value;
            _placeholderGeometry = null;
            _placeholderGeometryFontSize = -1;
            NotifyPlaceholderAwareChange(UiChangeKind.Paint, wasPlaceholderShown);
        }
    }

    internal bool NeedsPlaceholderGeometryFor(double fontSize, double availableWidth, bool wrap, FontWeight weight = default) =>
        NeedsPlaceholderGeometryFor(fontSize, availableWidth, wrap, weight, FontFamily, GetEffectiveTextSpacing(fontSize));
    private bool NeedsPlaceholderGeometryFor(double fontSize, double availableWidth, bool wrap, FontWeight weight, string? fontFamily, TextSpacing spacing) =>
        _text.Length == 0 && _placeholder.Length != 0 && (_placeholderGeometry is null || _placeholderGeometryFontSize != fontSize ||
            _placeholderGeometryAttachmentVersion != AttachmentVersion || _placeholderGeometryWeight != weight || _placeholderGeometryFontFamily != fontFamily ||
            _placeholderGeometrySpacing != spacing || _placeholderGeometryWordWrap != wrap || wrap && _placeholderGeometryWidth != availableWidth);

    internal void SetPlaceholderGeometry(TextEditorGeometry geometry, double fontSize, double availableWidth, bool wrap,
        FontWeight weight = default, string? fontFamily = null, TextSpacing spacing = default)
    {
        VerifyOwnerThread();
        _placeholderGeometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
        _placeholderGeometryFontSize = fontSize;
        _placeholderGeometryWeight = weight;
        _placeholderGeometryFontFamily = fontFamily;
        _placeholderGeometrySpacing = spacing;
        _placeholderGeometryWidth = availableWidth;
        _placeholderGeometryWordWrap = wrap;
        _placeholderGeometryAttachmentVersion = AttachmentVersion;
    }

    internal void SetGeometry(TextEditorGeometry geometry, LogicalBounds bounds, double availableWidth,
        FontWeight weight = default, string? fontFamily = null, TextSpacing spacing = default)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(geometry);
        if (_geometryFontSize != geometry.FontSize || _geometryWeight != weight || _geometryFontFamily != fontFamily || _geometrySpacing != spacing ||
            _geometryAttachmentVersion != AttachmentVersion)
        {
            _ensureCaretVisible = true;
            if (_geometryFontFamily != fontFamily) _preferredCaretX = null;
        }
        _geometry = geometry;
        _geometryWeight = weight;
        _geometryFontFamily = fontFamily;
        _geometrySpacing = spacing;
        _geometryWidth = availableWidth;
        _geometryFontSize = geometry.FontSize;
        _geometryAttachmentVersion = AttachmentVersion;
        _geometryDirty = false;
        if (_caretVisualLine >= 0) _caretVisualLine = LocateVisualLine(_caret, _caretVisualLine);
        UpdateGeometryBounds(bounds);
    }

    internal void InvalidateTextGeometry()
    {
        _geometryDirty = true;
        _geometry = null;
        _placeholderGeometry = null;
        _placeholderGeometryFontSize = -1;
        _placeholderGeometryFontFamily = null;
        _placeholderGeometrySpacing = default;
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
        VerifyOwnerThread();
        double hitX = x - bounds.X - FrameWidth;
        if (_showVerticalScrollBar || HorizontalScrollBarGutterEnabled) hitX = Math.Min(hitX, TextViewportWidth(bounds));
        double hitY = y - bounds.Y - FrameWidth + _verticalScroll;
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
        VerifyOwnerThread();
        bool canSkipChange = !_ensureCaretVisible && !_geometryDirty && _geometry is not null;
        int previousAnchor = _anchor, previousCaret = _caret;
        int previousVisualLine = _caretVisualLine;
        double previousHorizontalScroll = _horizontalScroll, previousVerticalScroll = _verticalScroll;
        TextEditorGeometry? previousGeometry = _geometry;
        double hitX = x - bounds.X - FrameWidth;
        double hitY = y - bounds.Y - FrameWidth + _verticalScroll;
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
        double hitX = x - bounds.X - FrameWidth + _horizontalScroll;
        double hitY = y - bounds.Y - FrameWidth + _verticalScroll;
        if (!double.IsFinite(hitY) || hitY < 0 || hitY >= geometry.ContentHeight) return false;
        if (_showVerticalScrollBar || HorizontalScrollBarGutterEnabled) hitX = Math.Min(hitX, TextViewportWidth(bounds) + _horizontalScroll);
        double viewportHeight = TextViewportHeight(bounds);
        if (HorizontalScrollBarGutterEnabled && viewportHeight > 0)
            hitY = Math.Min(hitY, Math.BitDecrement(_verticalScroll + viewportHeight));
        int lineIndex = GetHitLineIndex(hitY, geometry);
        if (lineIndex < 0) return false;
        if ((uint)lineIndex >= (uint)geometry.Lines.Count) return false;
        TextEditorLineGeometry line = geometry.Lines[lineIndex];
        int cell = CellAt(line.Positions, hitX);
        if (cell < 0 || cell + 1 >= line.Boundaries.Count || line.Boundaries[cell] >= line.End) return false;
        (start, length) = TextBoundary.WordRangeAt(_text, line.Boundaries[cell]);
        return length > 0;
    }

    internal bool HasWordClickCandidate => _wordClickCandidate is not null;
    internal override bool HasPointerWordClickCandidate => HasWordClickCandidate;
    internal override bool HasPointerWordClickPress(long identity) => _wordClickPress?.Identity == identity;
    internal override void ClearWordClickHistory() => InvalidateWordClickState();
    internal override PointerWordClickCandidate? TakePointerWordClickCandidate()
    {
        VerifyOwnerThread();
        PointerWordClickCandidate? candidate = _wordClickCandidate;
        _wordClickCandidate = null;
        return candidate;
    }
    internal override bool CompletePointerInteractionRelease(long identity, double x, double y,
        LogicalBounds? currentWordBounds, Func<bool> completionCurrent)
    {
        PointerGesture? pending = _pendingPointerRelease?.Identity == identity ? _pendingPointerRelease : null;
        if (!CompletePointerGesture(identity, completionCurrent))
        {
            CancelWordClickPress(identity);
            return false;
        }
        TextSelectionChangedEventArgs? selectionChange = pending is null ? null : CreateSelectionChanged(
            pending.ReleasePreviousAnchor, pending.ReleasePreviousCaret, pending.ReleaseAnchor, pending.ReleaseCaret);
        TextSelectionChangedEventArgs? wordSelectionChange = CompleteWordClickPress(identity, x, y,
            currentWordBounds, completionCurrent,
            pending?.ReleasePreviousAnchor ?? _anchor, pending?.ReleasePreviousCaret ?? _caret);
        PublishSelectionChanged(wordSelectionChange ?? selectionChange);
        return true;
    }
    internal override bool RefreshAfterPointerInteractionRelease => true;

    private void BeginWordClickPress(long identity, LogicalBounds bounds, double x, double y,
        bool extend, PointerClickInfo? clickInfo, bool wordClickSecondClick)
    {
        VerifyOwnerThread();
        PointerDown(x, y, bounds, extend);
        _wordClickPress = clickInfo is { } pressClick
            ? new(identity, AttachmentVersion, pressClick, x, y, x, y, wordClickSecondClick)
            : null;
    }

    internal override bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp)
    {
        VerifyOwnerThread();
        return _pointerGesture is { } gesture && gesture.Identity == identity && gesture.RootStamp == rootStamp &&
            IsCurrentPointerGesture(gesture);
    }

    internal override Control? ResolvePointerGestureTarget() => this;
    internal override void BeginPointerSelectionGesture(long identity)
    {
        VerifyOwnerThread();
        _selectionGestureSequence = _selectionGestureSequence == long.MaxValue ? 1 : _selectionGestureSequence + 1;
        _selectionGestureIdentity = identity;
        _selectionGestureGeneration = _selectionGestureSequence;
        _selectionGestureAttachment = AttachmentVersion;
    }
    internal override void ClearPointerSelectionGesture(long identity)
    {
        if (IsDisposed) return;
        VerifyOwnerThread();
        if (_selectionGestureIdentity != identity) return;
        _selectionGestureIdentity = 0;
        _selectionGestureGeneration = 0;
        _selectionGestureAttachment = 0;
    }
    internal bool TryGetPointerSelectionGestureGeneration(out long generation)
    {
        VerifyOwnerThread();
        generation = _selectionGestureAttachment == AttachmentVersion ? _selectionGestureGeneration : 0;
        return generation > 0;
    }
    internal override long PointerInteractionRevision => _inputRevision;
    internal override bool IsPointerGestureAdmissionCurrent(long revision) => true;
    internal override bool CanUseTextPointerAutoScroll()
    {
        for (UiNode? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor is UiElement element && !element.AllowsDescendantTextPointerAutoScroll(this)) return false;
        return true;
    }
    internal override object? PointerGeometryIdentity => _geometry;
    internal override double PointerHorizontalScroll => _horizontalScroll;
    internal override double PointerVerticalScroll => _verticalScroll;
    internal override bool IsPointerWithinContent(double x, double y, LogicalBounds bounds)
    {
        LogicalBounds text = GetTextBounds(bounds);
        return new LogicalBounds(text.X, text.Y, TextViewportWidth(bounds), TextViewportHeight(bounds)).Contains(x, y);
    }
    internal override PointerClickInfo? PreparePointerClickInfo(PointerClickInfo? clickInfo, double x, double y,
        LogicalBounds bounds, LogicalBounds clip, bool unmodified) =>
        clickInfo is not null && unmodified && clip.Contains(x, y) &&
        IsPointerWithinContent(x, y, bounds) ? clickInfo : null;

    internal override void PreparePointerGeometry(LogicalBounds bounds, TextBoxGeometryPreparer? prepareTextBox,
        TextEditorGeometryPreparer? prepareEditor, Func<bool> rootCurrent) => PrepareGeometry(bounds, prepareEditor);

    internal override bool BeginPointerInteraction(long identity,
        InputPressRootStamp rootStamp, double x, double y, LogicalBounds bounds,
        Func<bool> rootAdmission, Func<bool> gestureCurrent, Action publishActivePath,
        Func<LogicalBounds> resolveCurrentBounds,
        PointerClickInfo? clickInfo = null, bool extendSelection = false, LogicalBounds? clip = null,
        bool wordClickSecondClick = false)
    {
        VerifyOwnerThread();
        if (!rootAdmission()) return false;
        BeginPointerSelectionGesture(identity);
        if (!BeginTextPointerGesture(identity, rootStamp, x, y, bounds,
            gestureCurrent, clickInfo, extendSelection, clip, wordClickSecondClick))
        {
            ClearPointerSelectionGesture(identity);
            return false;
        }
        TextSelectionChangedEventArgs? selectionChange = _pointerGesture is { Identity: var activeIdentity } active && activeIdentity == identity
            ? active.BeginSelectionChange : null;
        publishActivePath();
        PublishSelectionChanged(selectionChange);
        return gestureCurrent();
    }

    private bool BeginTextPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds bounds, Func<bool> continuationCurrent, PointerClickInfo? clickInfo,
        bool extendSelection, LogicalBounds? clip, bool wordClickSecondClick)
    {
        VerifyOwnerThread();
        if (_pendingPointerRelease is { } abandoned && abandoned.Identity != identity)
        {
            _pendingPointerRelease = null;
            if (_wordClickPress?.Identity == abandoned.Identity) _wordClickPress = null;
        }
        if (_pointerGesture is not null || _pendingPointerRelease is not null || IsDisposed || !IsAttached ||
            !double.IsFinite(x) || !double.IsFinite(y)) return false;
        int beforeAnchor = _anchor, beforeCaret = _caret;
        BeginWordClickPress(identity, bounds, x, y, extendSelection, clickInfo, wordClickSecondClick);
        PointerGesture gesture = new(identity, AttachmentVersion, rootStamp, _inputRevision,
            _anchor, _caret, beforeAnchor, beforeCaret,
            CaptureSelectionChanged(beforeAnchor, beforeCaret));
        _pointerGesture = gesture;
        if (continuationCurrent() && IsCurrentPointerGesture(gesture)) return true;
        if (ReferenceEquals(_pointerGesture, gesture)) _pointerGesture = null;
        if (_wordClickPress?.Identity == identity) _wordClickPress = null;
        return false;
    }

    internal override bool TryAdvancePointerGestureRevisions(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not { } gesture || gesture.Identity != identity || gesture.RootStamp != previousRootStamp ||
            !IsCurrentPointerGesture(gesture)) return false;
        _pointerGesture = gesture with { RootStamp = currentRootStamp };
        return true;
    }

    internal override bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not { } gesture || gesture.Identity != identity || gesture.RootStamp != currentRootStamp ||
            !IsCurrentPointerGesture(gesture)) return false;
        int previousAnchor = _anchor, previousCaret = _caret;
        bool changed = PointerMove(x, y, bounds);
        UpdateWordClickPress(identity, x, y, previousAnchor != _anchor || previousCaret != _caret);
        _pointerGesture = gesture with { ControlInputRevision = _inputRevision };
        PublishSelectionChanged(CaptureSelectionChanged(previousAnchor, previousCaret));
        if (!continuationCurrent())
        {
            CancelPointerGesture(identity);
            return false;
        }
        return changed;
    }

    internal override bool PreparePointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not { } gesture || gesture.Identity != identity || gesture.RootStamp != currentRootStamp ||
            !IsCurrentPointerGesture(gesture)) return false;
        int previousAnchor = _anchor, previousCaret = _caret;
        PointerMove(x, y, bounds);
        UpdateWordClickPress(identity, x, y, previousAnchor != _anchor || previousCaret != _caret);
        gesture = gesture with
        {
            ControlInputRevision = _inputRevision,
            ReleaseAnchor = _anchor,
            ReleaseCaret = _caret,
            ReleasePreviousAnchor = previousAnchor,
            ReleasePreviousCaret = previousCaret
        };
        _pendingPointerRelease = gesture;
        _pointerGesture = null;
        return true;
    }

    internal override bool CompletePointerGesture(long identity, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        if (_pendingPointerRelease is not { } pending || pending.Identity != identity) return false;
        if (!continuationCurrent() || !ReferenceEquals(_pendingPointerRelease, pending))
        {
            if (ReferenceEquals(_pendingPointerRelease, pending)) _pendingPointerRelease = null;
            return false;
        }
        _pendingPointerRelease = null;
        return true;
    }

    internal override void CancelPointerGesture(long identity)
    {
        VerifyOwnerThread();
        ClearPointerSelectionGesture(identity);
        if (_pointerGesture?.Identity == identity) _pointerGesture = null;
        if (_pendingPointerRelease?.Identity == identity) _pendingPointerRelease = null;
        CancelWordClickPress(identity);
    }

    private bool IsCurrentPointerGesture(PointerGesture gesture) => !IsDisposed && IsAttached &&
        AttachmentVersion == gesture.Attachment;

    internal bool UpdateWordClickPress(long identity, double x, double y, bool selectionChanged)
    {
        VerifyOwnerThread();
        if (_wordClickPress is not { } press || press.Identity != identity) return false;
        bool moved = x != press.LastX || y != press.LastY;
        bool recognised = Math.Abs(x - press.X) <= press.ClickInfo.RadiusX &&
            Math.Abs(y - press.Y) <= press.ClickInfo.RadiusY && !(moved && selectionChanged);
        _wordClickPress = recognised ? press with { LastX = x, LastY = y } : null;
        return recognised;
    }

    private TextSelectionChangedEventArgs? CompleteWordClickPress(long identity, double x, double y,
        LogicalBounds? currentWordBounds, Func<bool> completionCurrent, int oldAnchor, int oldCaret)
    {
        VerifyOwnerThread();
        if (_wordClickPress is not { } press || press.Identity != identity) return null;
        _wordClickPress = null;
        if (currentWordBounds is not { } bounds || IsDisposed || !IsAttached ||
            AttachmentVersion != press.Attachment ||
            Math.Abs(x - press.X) > press.ClickInfo.RadiusX || Math.Abs(y - press.Y) > press.ClickInfo.RadiusY ||
            !completionCurrent()) return null;
        if (press.IsSecondClick)
        {
            if (TryGetWordRangeAtPointer(x, y, bounds, out int wordStart, out int wordLength))
                return SetSelection(wordStart, wordStart + wordLength, publishSelection: false,
                    notificationOldAnchor: oldAnchor, notificationOldCaret: oldCaret);
            return null;
        }
        if (completionCurrent()) _wordClickCandidate = new(press.Attachment, press.ClickInfo, press.X, press.Y);
        return null;
    }

    internal void InvalidateWordClickState()
    {
        VerifyOwnerThread();
        _wordClickCandidate = null;
        _wordClickPress = null;
    }

    internal void CancelWordClickPress(long identity)
    {
        VerifyOwnerThread();
        if (_wordClickPress?.Identity == identity) _wordClickPress = null;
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

    internal bool Wheel(double horizontal, double vertical, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        double lineHeight = _geometry?.LineHeight ?? 18;
        return ScrollByWheelDistance(-horizontal * 24, -vertical * lineHeight * 3, bounds);
    }

    internal bool WheelDistance(double horizontalDistance, double verticalDistance, LogicalBounds bounds) =>
        ScrollByWheelDistance(horizontalDistance, verticalDistance, bounds);

    internal bool HandlePointerWheel(double x, double y, double horizontal, double vertical, bool shift,
        LogicalBounds bounds, Action prepareGeometry)
    {
        VerifyOwnerThread();
        if (GetSharedScrollBarCornerBounds(bounds).Contains(x, y)) return false;
        if (shift && horizontal == 0) { horizontal = vertical; vertical = 0; }
        if (!double.IsFinite(horizontal) || !double.IsFinite(vertical) || horizontal == 0 && vertical == 0) return false;
        prepareGeometry();
        return Wheel(horizontal, vertical, bounds);
    }

    internal override bool HandlePointerWheel(ControlCoordinator root, double x, double y, double horizontal,
        double vertical, bool shift)
    {
        if (root.IsInputEnabled(this))
        {
            LogicalBounds bounds = root.GetContentBounds(this);
            if (HandlePointerWheel(x, y, horizontal, vertical, shift, bounds,
                    () => root.PrepareInputPointerGeometry(this, bounds)))
            {
                root.NotifyInputOwnerChanged();
                return true;
            }
        }
        return false;
    }

    internal bool HandlePointerWheelDistance(double x, double y, double horizontalDistance,
        double verticalDistance, bool shift, LogicalBounds bounds, Action prepareGeometry)
    {
        VerifyOwnerThread();
        if (shift && horizontalDistance == 0) { horizontalDistance = verticalDistance; verticalDistance = 0; }
        if (!double.IsFinite(horizontalDistance) || !double.IsFinite(verticalDistance) ||
            horizontalDistance == 0 && verticalDistance == 0 || GetSharedScrollBarCornerBounds(bounds).Contains(x, y)) return false;
        prepareGeometry();
        return WheelDistance(horizontalDistance, verticalDistance, bounds);
    }

    internal override bool HandlePointerWheelDistance(ControlCoordinator root, double x, double y,
        double horizontalDistance, double verticalDistance, bool shift)
    {
        if (root.IsInputEnabled(this))
        {
            LogicalBounds bounds = root.GetContentBounds(this);
            if (HandlePointerWheelDistance(x, y, horizontalDistance, verticalDistance, shift, bounds,
                    () => root.PrepareInputPointerGeometry(this, bounds)))
            {
                root.NotifyInputOwnerChanged();
                return true;
            }
        }
        return false;
    }

    internal override bool TryCaptureTextAutoScroll(LogicalBounds bounds, out TextAutoScrollReceipt receipt,
        out LogicalBounds textViewport, out bool hasScrollRange)
    {
        VerifyOwnerThread();
        receipt = default;
        textViewport = default;
        hasScrollRange = false;
        if (_text.Length == 0) return false;
        TextEditorGeometry geometry = _geometry ?? TextEditorGeometry.Empty;
        textViewport = GetTextBounds(bounds);
        double maximumX = _wordWrap ? 0 : Math.Max(0, geometry.ContentWidth - TextViewportWidth(bounds));
        double maximumY = Math.Max(0, geometry.ContentHeight - TextViewportHeight(bounds));
        hasScrollRange = maximumX > 0 || maximumY > 0;
        receipt = new(geometry, _inputRevision, _anchor, _caret);
        return true;
    }

    internal override bool TryCalculateTextAutoScrollMotion(TextAutoScrollReceipt receipt, LogicalBounds bounds,
        double displacementX, double displacementY, out TextAutoScrollMotion motion)
    {
        VerifyOwnerThread();
        motion = default;
        TextEditorGeometry geometry = _geometry ?? TextEditorGeometry.Empty;
        if (_text.Length == 0 || !ReferenceEquals(receipt.Geometry, geometry) ||
            receipt.InputRevision != _inputRevision || receipt.Anchor != _anchor || receipt.Caret != _caret) return false;
        if (!TryCaptureTextAutoScroll(bounds, out _, out LogicalBounds textViewport, out _)) return false;
        double speedX = _wordWrap ? 0 : TextAutoScrollMath.Speed(displacementX);
        double speedY = TextAutoScrollMath.Speed(displacementY);
        double maximumX = _wordWrap ? 0 : Math.Max(0, geometry.ContentWidth - TextViewportWidth(bounds));
        double maximumY = Math.Max(0, geometry.ContentHeight - TextViewportHeight(bounds));
        bool canMove = TextAutoScrollMath.CanScroll(_horizontalScroll, maximumX, speedX) ||
            TextAutoScrollMath.CanScroll(_verticalScroll, maximumY, speedY);
        motion = new(textViewport, speedX, speedY, canMove);
        return true;
    }

    internal override bool ApplyTextAutoScroll(TextAutoScrollReceipt receipt, LogicalBounds bounds,
        TextAutoScrollMotion motion, double elapsedSeconds)
    {
        VerifyOwnerThread();
        TextEditorGeometry geometry = _geometry ?? TextEditorGeometry.Empty;
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0 || !ReferenceEquals(receipt.Geometry, geometry) ||
            receipt.InputRevision != _inputRevision || receipt.Anchor != _anchor || receipt.Caret != _caret) return false;
        WheelDistance(motion.SpeedX * elapsedSeconds, motion.SpeedY * elapsedSeconds, bounds);
        return true;
    }

    internal override CapturedControl? CaptureTextAutoScrollMarker(double anchorX, double anchorY)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
            ? colour.Value : StyleProperties.Color.InitialValue;
        RgbColor accent = TryGetEffectiveStyle(StyleProperties.TextEditorSelectionBackgroundColor,
            out EffectiveStyle<RgbColor> selection) ? selection.Value : StyleProperties.TextEditorSelectionBackgroundColor.InitialValue;
        return TextAutoScrollMath.CaptureMarker(anchorX, anchorY, foreground, accent);
    }

    internal void SetVerticalScrollOffset(double value)
    {
        VerifyOwnerThread();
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
        VerifyOwnerThread();
        if (!double.IsFinite(value) || _wordWrap) return;
        double next = Math.Clamp(value, 0, Math.Max(0, (_geometry?.ContentWidth ?? 0) -
            TextViewportWidth(new LogicalBounds(0, 0, _lastWidth, _lastHeight))));
        if (next == _horizontalScroll) return;
        _horizontalScroll = next;
        _ensureCaretVisible = false;
        NotifyChanged(UiChangeKind.Paint);
    }

    private bool ScrollByWheelDistance(double horizontalDistance, double verticalDistance, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(horizontalDistance) || !double.IsFinite(verticalDistance) ||
            horizontalDistance == 0 && verticalDistance == 0) return false;
        double horizontalScroll = _wordWrap ? 0 : Math.Clamp(_horizontalScroll + horizontalDistance, 0,
            Math.Max(0, (_geometry?.ContentWidth ?? 0) - TextViewportWidth(bounds)));
        double verticalScroll = Math.Clamp(_verticalScroll + verticalDistance, 0,
            Math.Max(0, (_geometry?.ContentHeight ?? 0) - TextViewportHeight(bounds)));
        if (horizontalScroll == _horizontalScroll && verticalScroll == _verticalScroll) return false;
        _horizontalScroll = horizontalScroll;
        _verticalScroll = verticalScroll;
        _ensureCaretVisible = false;
        return true;
    }

    internal bool HandleKey(EditorKey key, bool shift, bool control, Func<string?>? readClipboard = null,
        Action<string>? writeClipboard = null, bool deferSelectionPublication = false)
    {
        VerifyOwnerThread();
        switch (key)
        {
            case EditorKey.Left: MoveSelection(() => { if (control) MoveWord(-1, shift); else MoveHorizontal(-1, shift, false); }, !deferSelectionPublication); return true;
            case EditorKey.Right: MoveSelection(() => { if (control) MoveWord(1, shift); else MoveHorizontal(1, shift, false); }, !deferSelectionPublication); return true;
            case EditorKey.Up: MoveSelection(() => MoveVertical(-1, shift), !deferSelectionPublication); return true;
            case EditorKey.Down: MoveSelection(() => MoveVertical(1, shift), !deferSelectionPublication); return true;
            case EditorKey.PageUp: MoveSelection(() => MovePage(-1, shift), !deferSelectionPublication); return true;
            case EditorKey.PageDown: MoveSelection(() => MovePage(1, shift), !deferSelectionPublication); return true;
            case EditorKey.Home: MoveSelection(() => MoveLineEdge(false, shift, control), !deferSelectionPublication); return true;
            case EditorKey.End: MoveSelection(() => MoveLineEdge(true, shift, control), !deferSelectionPublication); return true;
            case EditorKey.Backspace: if (!_isReadOnly) { if (control) DeleteWord(backward: true); else Delete(backward: true); } return true;
            case EditorKey.Delete: if (!_isReadOnly) { if (control) DeleteWord(backward: false); else Delete(backward: false); } return true;
            case EditorKey.Enter: if (!_isReadOnly) ReplaceUserSelection(NewLineStyle(), EditKind.Atomic); return true;
            case EditorKey.SelectAll:
            {
                int previousAnchor = _anchor, previousCaret = _caret;
                _anchor = 0; _caret = _text.Length; _preferredCaretX = null;
                TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(previousAnchor, previousCaret);
                AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
                ResetGrouping(); _ensureCaretVisible = true;
                if (!deferSelectionPublication) PublishSelectionChanged(selectionChange);
                return true;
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

    private TextCommandAdmission CaptureTextCommandAdmission() =>
        new(_inputRevision, _anchor, _caret, _text, AttachmentVersion);

    private bool IsCurrentTextCommandAdmission(object? admission) =>
        admission is TextCommandAdmission captured && !IsDisposed && AttachmentVersion == captured.AttachmentVersion &&
        _inputRevision == captured.InputRevision && _anchor == captured.Anchor && _caret == captured.Caret &&
        string.Equals(_text, captured.Text, StringComparison.Ordinal);

    internal override bool HandleTextKeyCommand(ControlCoordinator coordinator, EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard, Action<string>? writeClipboard, NativeTextBoxSubmitIntent? submitIntent,
        bool allowSelectAllFallback, TextCommandRoute route)
    {
        if (key == EditorKey.SelectAll && !allowSelectAllFallback ||
            route == TextCommandRoute.FocusedFallback &&
                key is (EditorKey.PageUp or EditorKey.PageDown or EditorKey.Tab or EditorKey.Copy or EditorKey.Cut or EditorKey.Paste) ||
            key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or
                EditorKey.End or EditorKey.PageUp or EditorKey.PageDown or EditorKey.SelectAll or EditorKey.Backspace or
                EditorKey.Delete or EditorKey.Enter or EditorKey.Tab or EditorKey.Copy or EditorKey.Cut or
                EditorKey.Paste or EditorKey.Undo or EditorKey.Redo)) return false;
        TextCommandAdmission admission = CaptureTextCommandAdmission();
        if (!coordinator.TryCaptureTextCommandAdmission(this, key, false, null, null,
                out ControlCoordinator.TextCommandRootAdmission rootAdmission) ||
            !coordinator.IsTextCommandAdmissionCurrent(rootAdmission, rootAdmission.InputRevision, null) ||
            !IsCurrentTextCommandAdmission(admission) ||
            !coordinator.TryReserveTextCommand(rootAdmission, out long reservedInputRevision)) return false;

        bool Current() => coordinator.IsTextCommandAdmissionCurrent(rootAdmission, reservedInputRevision, null) &&
            IsCurrentTextCommandAdmission(admission);
        if (!Current()) return false;
        coordinator.PrepareTextCommandGeometry(this, Current);
        if (!Current()) return false;
        int oldAnchor = _anchor, oldCaret = _caret;
        bool selectionOnly = key is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
            EditorKey.Home or EditorKey.End or EditorKey.PageUp or EditorKey.PageDown or EditorKey.SelectAll;
        bool handled = HandleKey(key, shift, control, readClipboard, writeClipboard, deferSelectionPublication: true);
        TextSelectionChangedEventArgs? selectionChange = selectionOnly
            ? CaptureSelectionChanged(oldAnchor, oldCaret) : null;
        if (handled)
        {
            coordinator.PublishTextCommandChanged(rootAdmission, reservedInputRevision);
            PublishSelectionChanged(selectionChange);
        }
        return handled;
    }

    internal override bool HandleTextClipboardCommand(ControlCoordinator coordinator, EditorKey key,
        Action<Action<string?, string?>>? readClipboard, Func<string, string?>? writeClipboard,
        Control? expectedEditor, Func<bool>? stillAdmissible, Action? afterAcceptedEdit)
    {
        if (key is not (EditorKey.Copy or EditorKey.Cut or EditorKey.Paste)) return false;
        TextCommandAdmission admission = CaptureTextCommandAdmission();
        if (!coordinator.TryCaptureTextCommandAdmission(this, key, true, expectedEditor, stillAdmissible,
                out ControlCoordinator.TextCommandRootAdmission rootAdmission) ||
            !coordinator.IsTextCommandAdmissionCurrent(rootAdmission, rootAdmission.InputRevision, stillAdmissible) ||
            !IsCurrentTextCommandAdmission(admission) ||
            !coordinator.TryReserveTextCommand(rootAdmission, out long reservedInputRevision)) return false;

        bool Current() => coordinator.IsTextCommandAdmissionCurrent(rootAdmission, reservedInputRevision, stillAdmissible) &&
            IsCurrentTextCommandAdmission(admission);
        if (!Current()) return false;
        coordinator.PrepareTextCommandGeometry(this, Current);
        if (!Current()) return false;
        Action<Action<string?, string?, Action<bool>>>? admittedRead = coordinator.CreateTextClipboardRead(
            rootAdmission, reservedInputRevision, readClipboard, stillAdmissible);
        ClipboardKeyPressed(key, admittedRead, writeClipboard, Current, afterAcceptedEdit: null);
        if (key != EditorKey.Paste) coordinator.PublishTextCommandChanged(rootAdmission, reservedInputRevision);
        return true;
    }

    internal override bool ApplyCommittedTextInput(string text, Func<bool> ordinaryInputIsCurrent,
        Func<bool> fixedInputTargetIsCurrent, Func<bool>? nativeEditorInputIsCurrent, Action changed)
    {
        if (!(nativeEditorInputIsCurrent ?? fixedInputTargetIsCurrent)()) return false;
        VerifyOwnerThread();
        if (_isReadOnly) return false;
        try { ValidateText(text, nameof(text)); }
        catch (ArgumentException error) { Fail(error.Message); return false; }
        if (text.Length == 0 || text.Any(c => c is '\r' or '\n' or '\t' or < ' ')) return false;
        ReplaceUserSelection(text, EditKind.Typing);
        changed();
        return true;
    }

    internal bool InputCommittedText(string text) => ApplyCommittedTextInput(text, static () => true, static () => true, null, static () => { });

    internal TextSelectionChangedEventArgs? ApplyHistory(EditGroup group, bool undo)
    {
        VerifyOwnerThread();
        int oldAnchor = _anchor, oldCaret = _caret;
        string previousText = _text;
        long previousRevision = _textRevision;
        bool wasPlaceholderShown = IsPlaceholderShown;
        string nextText = group.ApplyToText(_text, undo);
        bool textChanged = !string.Equals(previousText, nextText, StringComparison.Ordinal);
        if (textChanged) _text = nextText;
        if (undo) { _anchor = group.BeforeAnchor; _caret = group.BeforeCaret; }
        else { _anchor = group.AfterAnchor; _caret = group.AfterCaret; }
        if (textChanged)
        {
            unchecked { _textRevision++; }
            InvalidateWordClickState();
        }
        _caretVisualLine = -1;
        unchecked { _accessibilityRevision++; }
        unchecked { _inputRevision++; }
        ResetGrouping(); _preferredCaretX = null; _ensureCaretVisible = true; _geometryDirty = true;
        if (textChanged) RefreshHighlightingSnapshot(previousText, previousRevision,
            singleDelta: null, group: group, undo: undo);
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
        NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown); OnTextChanged(EventArgs.Empty);
        return selectionChange;
    }

    internal void UpdateThemeAppearance(ThemeAppearance appearance)
    {
        if (appearance != ThemeAppearance.Unspecified && _highlighting?.FollowsTheme == true)
        {
            TextEditorHighlightingPalette palette = appearance == ThemeAppearance.Dark
                ? TextEditorHighlightingPalette.Dark : TextEditorHighlightingPalette.Light;
            if (_themePalette != palette)
            {
                _themePalette = palette;
                _effectiveHighlighting = _highlighting.ForPalette(palette);
            }
        }
        RecolourFollowingThemeHighlighting();
    }

    internal override void OnThemeAppearanceResolved(ThemeAppearance appearance) => UpdateThemeAppearance(appearance);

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
        _scrollBarGesture = null;
        ClearWordClickState();
        ResetGrouping();
    }

    internal void FocusChanged() { ResetGrouping(); _preferredCaretX = null; }
    internal override void NotifyFocusChanged() => FocusChanged();

    internal override void ReleaseOwnedResources()
    {
        _scrollBarGesture = null;
        ClearWordClickState();
        Exception? failure = null;
        if (_undoHistory is { } history && history.IsOwnedBy(this))
        {
            try { history.Clear(); } catch (Exception error) { failure = error; }
        }
        try { _richHistory?.Clear(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        finally { _highlightingCssCache = null; _textChanged = null; _selectionChanged = null; _operationFailed = null; }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void ClearWordClickState()
    {
        _wordClickCandidate = null;
        _wordClickPress = null;
        _pointerGesture = _pendingPointerRelease = null;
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

    internal override void ClipboardKeyPressed(EditorKey key,
        Action<Action<string?, string?, Action<bool>>>? readClipboard,
        Func<string, string?>? writeClipboard, Func<bool> stillCurrent, Action? afterAcceptedEdit)
    {
        VerifyOwnerThread();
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
            readClipboard((value, failure, reportCompletion) =>
            {
                try
                {
                    VerifyOwnerThread();
                    if (!CurrentPaste() || !stillCurrent() || !CurrentPaste()) { reportCompletion(false); return; }
                    if (failure is not null) { Fail(failure); reportCompletion(true); return; }
                    if (value is null) { reportCompletion(true); return; }
                    try { ValidateText(value, nameof(value)); }
                    catch (ArgumentException error) { Fail(error.Message); reportCompletion(true); return; }
                    ReplaceRange(Math.Min(pasteAnchor, pasteCaret), Math.Max(pasteAnchor, pasteCaret), value, EditKind.Atomic);
                    reportCompletion(true);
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
        int oldAnchor = _anchor, oldCaret = _caret;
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
                int equalCaret = TextBoundary.SnapBoundary(_text, start + inserted.Length);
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
            _anchor = _caret = TextBoundary.SnapBoundary(_text, start + inserted.Length);
            AdvanceInputRevisionIfSelectionChanged(previousAnchor, previousCaret);
            _preferredCaretX = null; ResetGrouping(); _ensureCaretVisible = true;
            TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
            NotifyChanged(UiChangeKind.Paint);
            PublishSelectionChanged(selectionChange);
            return;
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
        int nextCaret = TextBoundary.SnapBoundary(next, start + inserted.Length);
        RichTextEditorState? richAfter = IsRichTextMode
            ? new RichTextEditorState(RichTextDocumentSnapshot.FromImmutableRuns(next, nextBoldRuns), nextCaret, nextCaret,
                _richTypingBold, _richTypingBoldOverride)
            : null;
        if (richBefore is not null && richAfter is not null && !CanRecordRichState(richBefore, richAfter))
        { Fail("This edit is too large to retain in the rich-text history."); return; }
        bool wasPlaceholderShown = IsPlaceholderShown;
        string previousText = _text;
        long previousRevision = _textRevision;
        var delta = new TextEditDelta(start, removed, inserted, beforeAnchor, beforeCaret, nextCaret, nextCaret);
        _text = next; _anchor = _caret = nextCaret; _caretVisualLine = -1; _preferredCaretX = null; _geometryDirty = true;
        unchecked { _textRevision++; }
        InvalidateWordClickState();
        if (IsRichTextMode) _richBoldRuns = nextBoldRuns;
        unchecked { _accessibilityRevision++; }
        unchecked { _inputRevision++; }
        RefreshHighlightingSnapshot(previousText, previousRevision, singleDelta: delta, group: null, undo: false);
        _undoHistory?.RecordSilently(this, delta, group);
        if (richBefore is not null && richAfter is not null) RecordRichState(richBefore, richAfter);
        UpdateGrouping(kind);
        _ensureCaretVisible = true;
        TextSelectionChangedEventArgs? changedSelection = CaptureSelectionChanged(oldAnchor, oldCaret);
        if (_undoHistory is { } history)
            PublishCommittedHistoryChange(history, history.MutationGeneration, wasPlaceholderShown,
                contentChanged: true);
        else
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            OnTextChanged(EventArgs.Empty);
        }
        PublishSelectionChanged(changedSelection);
    }

    private bool IsPlaceholderShown => _text.Length == 0 && _placeholder.Length != 0;

    private void SetDocumentText(string text, string parameterName, bool resetIfUnchanged)
    {
        VerifyOwnerThread();
        ValidateText(text, parameterName);
        int oldAnchor = _anchor, oldCaret = _caret;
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
            InvalidateWordClickState();
            _geometryDirty = true;
            RefreshHighlightingSnapshot();
        }
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);

        if (_undoHistory is { } history && historyChanged)
        {
            PublishCommittedHistoryChange(history, history.MutationGeneration, wasPlaceholderShown,
                contentChanged: textChanged);
        }
        else if (textChanged)
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            OnTextChanged(EventArgs.Empty);
        }
        else NotifyChanged(UiChangeKind.Paint);
        PublishSelectionChanged(selectionChange);
    }

    private void RefreshHighlightingSnapshot(string? previousText = null, long previousRevision = 0,
        TextEditDelta? singleDelta = null, EditGroup? group = null, bool undo = false)
    {
        TextEditorHighlightingRoleSnapshot? roles = null;
        TextEditorHighlightingPassBudget? materializationBudget = null;
        TextEditorHighlighting.CssLexicalCache? lexicalCache = null;
        TextEditorHighlighting.CssLexicalCache? priorCache = previousText is not null &&
            _effectiveHighlighting?.SupportsCssEditReuse == true &&
            _highlightingCssCache is { } cache && cache.Revision == previousRevision &&
            ReferenceEquals(cache.Source, previousText) ? cache : null;
        TextEditorHighlightingSnapshot? snapshot = _effectiveHighlighting?.CreateSnapshotForEditor(_text,
            _textRevision, priorCache, previousText, previousRevision, singleDelta, group, undo,
            captureRoles: _highlighting?.FollowsTheme == true, out roles, out materializationBudget,
            out lexicalCache);
        _highlightingCssCache = null;
        _highlightingRoles = roles;
        _highlightingRoleColours = null;
        _highlightingSnapshot = snapshot;
        _highlightingDiagnostic = snapshot?.Diagnostic;
        if (roles is not null) RecolourFollowingThemeHighlighting(materializationBudget);
        _highlightingCssCache = _highlightingDiagnostic is null ? lexicalCache : null;
    }

    private void RecolourFollowingThemeHighlighting(TextEditorHighlightingPassBudget? initialBudget = null)
    {
        if (_highlighting?.FollowsTheme != true || _effectiveHighlighting is null || _highlightingRoles is null)
            return;

        TextEditorHighlightingPassBudget? budget = initialBudget ?? _effectiveHighlighting.CreateRoleMaterializationBudget();
        IReadOnlyDictionary<string, RgbaColor> stockColours = _effectiveHighlighting.GetBuiltInRoleColours();
        var colours = new Dictionary<string, RgbaColor>(stockColours, StringComparer.Ordinal);
        RgbaColor editorForeground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effectiveForeground)
            ? effectiveForeground.Value : FrameworkStyleDefaults.Foreground;
        foreach (string role in stockColours.Keys)
        {
            StyleProperty<TextEditorHighlightRoleColour> property = HighlightRoleProperty(role);
            if (!TryGetEffectiveStyle(property, out EffectiveStyle<TextEditorHighlightRoleColour> effective)) continue;
            switch (effective.Value.Kind)
            {
                case TextEditorHighlightRoleColourKind.PaletteDefault:
                    break;
                case TextEditorHighlightRoleColourKind.CurrentColor:
                    colours[role] = editorForeground;
                    break;
                case TextEditorHighlightRoleColourKind.Fixed:
                    RgbColor fixedColour = effective.Value.Colour;
                    colours[role] = new RgbaColor(fixedColour.R, fixedColour.G, fixedColour.B, byte.MaxValue);
                    break;
                default:
                    throw new InvalidDataException($"The text editor highlighting role '{role}' has an invalid colour kind.");
            }
        }

        bool useEditorForeground = _effectiveHighlighting.UseEditorForegroundForSelectedSpans;
        // A fresh built-in snapshot already uses these stock role colours and selection behaviour.
        if (initialBudget is not null &&
            _effectiveHighlighting.BuiltInLanguage == TextEditorLanguage.Html &&
            _highlightingSnapshot is { Diagnostic: null } captured &&
            captured.UseEditorForegroundForSelectedSpans == useEditorForeground &&
            SameRoleColours(stockColours, colours))
        {
            _highlightingRoleColours = colours;
            _highlightingRoleUsesEditorForeground = useEditorForeground;
            return;
        }
        if (_highlightingRoleColours is not null &&
            _highlightingRoleUsesEditorForeground == useEditorForeground &&
            SameRoleColours(_highlightingRoleColours, colours))
            return;

        if (budget is not null && !budget.TryCharge(_effectiveHighlighting.BuiltInRoleColourCount * 3))
        {
            _highlightingSnapshot = TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            _highlightingDiagnostic = budget.FailureDiagnostic;
            _highlightingRoles = null;
            _highlightingRoleColours = null;
            _highlightingCssCache = null;
            return;
        }
        _highlightingRoleColours = colours;
        _highlightingRoleUsesEditorForeground = useEditorForeground;
        _highlightingSnapshot = _effectiveHighlighting.MaterializeRoleSnapshot(
            _highlightingRoles, colours, useEditorForeground, budget);
        _highlightingDiagnostic = _highlightingSnapshot.Diagnostic;
        if (_highlightingDiagnostic is not null)
        {
            _highlightingRoles = null;
            _highlightingRoleColours = null;
            _highlightingCssCache = null;
        }
    }

    private static StyleProperty<TextEditorHighlightRoleColour> HighlightRoleProperty(string role) => role switch
    {
        "comment" => StyleProperties.TextEditorHighlightCommentColor,
        "string" => StyleProperties.TextEditorHighlightStringColor,
        "keyword" => StyleProperties.TextEditorHighlightKeywordColor,
        "number" => StyleProperties.TextEditorHighlightNumberColor,
        "tag" => StyleProperties.TextEditorHighlightTagColor,
        "entity" => StyleProperties.TextEditorHighlightEntityColor,
        "property" => StyleProperties.TextEditorHighlightPropertyColor,
        "length" => StyleProperties.TextEditorHighlightLengthColor,
        "punctuation" => StyleProperties.TextEditorHighlightPunctuationColor,
        "attribute" => StyleProperties.TextEditorHighlightAttributeColor,
        "value" => StyleProperties.TextEditorHighlightValueColor,
        _ => throw new InvalidDataException($"Unknown built-in highlighting role '{role}'.")
    };

    private static bool SameRoleColours(IReadOnlyDictionary<string, RgbaColor> left,
        IReadOnlyDictionary<string, RgbaColor> right)
    {
        if (left.Count != right.Count) return false;
        foreach ((string role, RgbaColor colour) in left)
            if (!right.TryGetValue(role, out RgbaColor other) || colour != other) return false;
        return true;
    }

    private bool CanAcceptReplacement(int start, int end, string inserted)
    {
        if (!IsRichTextMode)
            return _undoHistory is null || _undoHistory.CanAccept(_text[start..end], inserted);
        string nextText = _text.Remove(start, end - start).Insert(start, inserted);
        IReadOnlyList<(int Start, int Length)> nextRuns = ReplaceBoldRange(_richBoldRuns, start, end, inserted, _richTypingBold, nextText);
        var before = CaptureRichTextState();
        int nextCaret = TextBoundary.SnapBoundary(nextText, start + inserted.Length);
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
        int oldAnchor = _anchor, oldCaret = _caret;
        bool wasPlaceholderShown = IsPlaceholderShown;
        bool textChanged = !string.Equals(_text, state.Document.Text, StringComparison.Ordinal);
        if (textChanged)
        {
            _text = state.Document.Text;
            unchecked { _textRevision++; }
            InvalidateWordClickState();
        }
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
        if (textChanged) RefreshHighlightingSnapshot();
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
        if (textChanged)
        {
            NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
            OnTextChanged(EventArgs.Empty);
        }
        else NotifyChanged(UiChangeKind.Paint);
        PublishSelectionChanged(selectionChange);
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
            return IsBoldAt(runs, TextBoundary.PreviousBoundary(text, position));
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
            if (contentChanged) OnTextChanged(EventArgs.Empty);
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
        (int start, int end) = TextBoundary.DeleteRange(_text, _anchor, _caret, backward, byWord: false);
        if (start == end) return;
        ReplaceRange(start, end, string.Empty, backward ? EditKind.Backspace : EditKind.Delete);
    }

    private void DeleteWord(bool backward)
    {
        (int start, int end) = TextBoundary.DeleteRange(_text, _anchor, _caret, backward, byWord: true);
        if (start != end) ReplaceRange(start, end, string.Empty, EditKind.Atomic);
    }

    private void MoveSelection(Action move, bool publishSelection = true)
    {
        int oldAnchor = _anchor, oldCaret = _caret;
        move();
        if (publishSelection) PublishSelectionChanged(CaptureSelectionChanged(oldAnchor, oldCaret));
    }

    private void MoveHorizontal(int direction, bool shift, bool _)
    {
        int previousAnchor = _anchor, previousCaret = _caret;
        if (!shift && _anchor != _caret) _caret = direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret);
        else _caret = direction < 0 ? TextBoundary.PreviousBoundary(_text, _caret) : TextBoundary.NextBoundary(_text, _caret);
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
            : TextBoundary.WordBoundary(_text, _caret, direction);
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

    private (int Position, int VisualLine) HitLocation(double x, double y)
    {
        if (_geometry is null || _geometry.Lines.Count == 0) return (0, 0);
        int line = GetHitLineIndex(y, _geometry);
        return (_geometry.HitTest(line, x), line);
    }

    private static int GetHitLineIndex(double y, TextEditorGeometry geometry)
    {
        if (geometry.Lines.Count == 0) return -1;
        if (!double.IsFinite(y)) return y > 0 ? geometry.Lines.Count - 1 : 0;
        if (geometry.LineHeight <= 0) return y < 0 ? 0 : geometry.Lines.Count - 1;
        if (y <= 0) return 0;

        double row = y / geometry.LineHeight;
        if (row >= geometry.Lines.Count - 1) return geometry.Lines.Count - 1;
        return (int)Math.Floor(row);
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
    private void Fail(string message) => OnOperationFailed(new TextEditorOperationFailedEventArgs(message));
    private enum EditKind { None, Atomic, Typing, Backspace, Delete }
}
