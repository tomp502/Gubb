using Gubb.Layout;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A fixed-width column in a basic editable string grid.</summary>
public sealed record DataGridColumn(string Header, double Width);

/// <summary>Describes one cell text change.</summary>
public sealed class DataGridCellChangedEventArgs(int row, int column, string oldText, string newText) : EventArgs
{
    public int Row { get; } = row;
    public int Column { get; } = column;
    public string OldText { get; } = oldText;
    public string NewText { get; } = newText;
}

/// <summary>Allows a cell edit to be rejected synchronously.</summary>
public sealed class DataGridCellValidatingEventArgs(int row, int column, string oldText, string draftText) : EventArgs
{
    private string? _rejectionReason;
    public int Row { get; } = row;
    public int Column { get; } = column;
    public string OldText { get; } = oldText;
    public string DraftText { get; } = draftText;
    internal bool IsRejected => _rejectionReason is not null;
    internal string? RejectionReason => _rejectionReason;
    public void Reject(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _rejectionReason ??= message;
    }
}

/// <summary>A fixed-width string grid with one selected cell and an optional edit draft.</summary>
public sealed partial class DataGrid : UiElement
{
    internal readonly record struct RowStyleReuseCandidate(long Identity, UiElement Element, long Attachment,
        long ChildStructureRevision);
    private sealed record DraftFocusHandoff(TextBox Source, long FocusAttachment, long DetachedAttachment, long RowIdentity,
        int Column, long RowGeneration, long EditGeneration, CellDisplay Target, long TargetAttachment);

    private sealed class CellDisplay(DataGrid owner, RowState row, int column) : Control
    {
        private readonly DataGrid _owner = owner;
        private readonly RowState _row = row;
        private readonly int _column = column;
        internal RowState Row => _row;
        internal int Column => _column;
        internal string Text
        {
            get { VerifyOwnerThread(); return GetPlainTextContent(); }
            set
            {
                VerifyOwnerThread();
                if (string.Equals(GetPlainTextContent(), value, StringComparison.Ordinal)) return;
                SetPlainTextContent(value);
            }
        }
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            VerifyOwnerThread();
            RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> effective)
                ? effective.Value : FrameworkStyleDefaults.Foreground;
            RgbaColor? background = context.SeparateBlockDecoration ? null :
                TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill) ? fill.Value : null;
            TextAlignment alignment = TryGetEffective(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> align)
                ? align.Value : TextAlignment.Left;
            if (context.PreparedText is { } prepared) return new PreparedLabelDrawing(prepared, foreground, background, alignment);
            double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size)
                ? size.Value : FrameworkStyleDefaults.ControlFontSize.Value.Value;
            string? family = TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> font) ? font.Value : null;
            FontWeight weight = TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight)
                ? fontWeight.Value : FontWeight.Normal;
            return new LabelDrawing(Text, family, fontSize, foreground, background, family, alignment, weight);
        }

        internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
        {
            VerifyOwnerThread();
            string text = Text;
            double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size)
                ? size.Value : FrameworkStyleDefaults.ControlFontSize.Value.Value;
            string? family = TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> font) ? font.Value : null;
            FontWeight weight = TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight)
                ? fontWeight.Value : FontWeight.Normal;
            if (context.PrepareTextBox is { } prepareTextBox)
            {
                TextEditorGeometry geometry = prepareTextBox(text, family, fontSize, isPassword: false, weight);
                PreparedTextLayout literal = ToPreparedTextLayout(geometry, availableWidth);
                return new ContentMeasurement(geometry.ContentWidth, geometry.ContentWidth,
                    Math.Max(literal.Height, _owner._metrics.RowHeight), literal);
            }
            TextContentMeasurer measure = context.MeasureText
                ?? throw new NotSupportedException("DataGrid cell sizing requires a text measurement provider.");
            TextContentMetrics metrics = measure(text, family, fontSize, wrap: true, weight);
            PreparedTextLayout? prepared = PrepareLayoutContent(context, availableWidth);
            return new ContentMeasurement(metrics.MinContentWidth, metrics.MaxContentWidth,
                Math.Max(prepared?.Height ?? metrics.LineHeight, _owner._metrics.RowHeight), prepared);
        }

        internal override PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth)
        {
            VerifyOwnerThread();
            if (context.PrepareText is null && context.PrepareTextBox is null) return null;
            double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size)
                ? size.Value : FrameworkStyleDefaults.ControlFontSize.Value.Value;
            string? family = TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> font) ? font.Value : null;
            FontWeight weight = TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight)
                ? fontWeight.Value : FontWeight.Normal;
            if (context.PrepareTextBox is { } prepareTextBox)
                return ToPreparedTextLayout(prepareTextBox(Text, family, fontSize, isPassword: false, weight), availableWidth);
            string text = Text;
            return context.PrepareText!(text, family, fontSize, availableWidth, weight);
        }

        private static PreparedTextLayout ToPreparedTextLayout(TextEditorGeometry geometry, double availableWidth)
        {
            if (geometry.Lines.Count != 1)
                throw new InvalidOperationException("Single-line DataGrid text preparation returned an invalid line count.");
            TextEditorLineGeometry line = geometry.Lines[0];
            return new PreparedTextLayout(geometry.FontSize, availableWidth, geometry.LineHeight,
                [new PreparedTextLine(line.Baseline, line.Glyphs, geometry.LineHeight)]);
        }

        internal override void ValidateLayoutContent()
        {
            VerifyOwnerThread();
            if (InternalChildren.Any(child => child is not UiText))
                throw new NotSupportedException("DataGrid cell display controls can contain text runs only.");
        }
    }

    private sealed class RowState(string[] values, long identity)
    {
        internal readonly string[] Values = values;
        internal readonly long Identity = identity;
        internal int Index;
        internal readonly bool[] ReadOnly = new bool[values.Length];
        internal readonly long[] LockGenerations = new long[values.Length];
        internal UiElement? Element;
        internal CellDisplay[] Displays = [];
        internal TextBox? DraftEditor;
        internal int DraftColumn = -1;
    }

    private readonly IReadOnlyList<DataGridColumn> _columns;
    private readonly double _contentWidth;
    private UiElement _rowsContainer = null!;
    private readonly Dictionary<UiElement, RowState> _rowStatesByElement = new(ReferenceEqualityComparer.Instance);
    private UiElement _leadingRowsSpacer = null!;
    private UiElement _betweenRowsSpacer = null!;
    private UiElement _trailingRowsSpacer = null!;
    private double _leadingRowsSpacerHeight = double.NaN;
    private double _betweenRowsSpacerHeight = double.NaN;
    private double _trailingRowsSpacerHeight = double.NaN;
    private int _lastRealisedFirst = -1;
    private int _lastRealisedEnd = -1;
    private int _lastVisibleFirst = -1;
    private long _lastEffectiveTabRowIdentity;
    private int _lastEffectiveTabColumn = -1;
    private int _lastRealisedModelCount = -1;
    private long _lastRealisedRowGeneration = -1;
    private RowState? _lastPinnedRealisedRow;
    private List<RowState> _rows;
    private readonly HashSet<RowState> _realisedRows = [];
    private (RowState Row, int Column)? _selected;
    private (RowState Row, int Column)? _draftCell;
    private string? _draftText;
    private long _editGeneration;
    private long _rowGeneration;
    private long _nextRowIdentity;
    private DraftFocusHandoff? _draftFocusHandoff;
    private DraftFocusHandoff? _completedDraftFocusHandoff;
    private bool _pointerFocusHandoff;
    private bool _validating;
    private Label _validationLabel = null!;
    private EventHandler<DataGridCellChangedEventArgs>? _cellChanged;
    private EventHandler<DataGridCellValidatingEventArgs>? _cellValidating;
    private bool _commitOnCellClick;
    private readonly DataGridLayoutMetrics _metrics;

    public DataGrid(IEnumerable<DataGridColumn> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        _metrics = DataGridLayoutMetrics.Capture();
        _leadingRowsSpacer = CreateRowsSpacer();
        _betweenRowsSpacer = CreateRowsSpacer();
        _trailingRowsSpacer = CreateRowsSpacer();
        InitialiseLayoutParts();
        _columns = CopyColumns(columns, out double contentWidth);
        _contentWidth = contentWidth;
        _rows = CopyRows(rows, _columns.Count);
        _rowsContainer = BuildRows();
        RefreshTabStops();
        _validationLabel = new Label { IsTabStop = false, Text = string.Empty };
        _validationLabel.AddClass("datagrid-validation");
        _validationLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        _validationLabel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(0));
        _validationLabel.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        Tag = "div";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(600));
        InitialiseLayout(BuildHeader(), _rowsContainer);
        Add(_validationLabel);
    }

    public int RowCount
    {
        get { VerifyOwnerThread(); return _rows.Count; }
    }
    public (int Row, int Column)? SelectedCell
    {
        get { VerifyOwnerThread(); return _selected is { } selected ? (IndexOf(selected.Row), selected.Column) : null; }
    }
    internal UiElement RowsContainerForStyleResolution => _rowsContainer;
    internal ScrollViewport RowsViewportForStyleResolution => _rowsViewport;

    internal bool IsRowsRealisationNotification(UiNode origin, UiChangeKind kind, out UiElement? touchedRow)
    {
        VerifyOwnerThread();
        touchedRow = null;
        if (ReferenceEquals(origin, _rowsContainer)) return kind == UiChangeKind.Structure;
        if (kind is not (UiChangeKind.State or UiChangeKind.Paint)) return false;
        UiElement? row = null;
        for (UiElement? current = origin as UiElement ?? origin.Parent; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current.Parent, _rowsContainer)) { row = current; break; }
            if (ReferenceEquals(current, _rowsContainer)) break;
            if (ReferenceEquals(current, this)) return false;
        }
        if (row is null || !_rowStatesByElement.ContainsKey(row)) return false;
        touchedRow = row;
        return true;
    }
    public bool HasPendingEdit
    {
        get { VerifyOwnerThread(); return _draftCell is not null; }
    }
    internal double ValidationStatusHeight => string.IsNullOrEmpty(_validationLabel.Text) ? 0 : 22;
    internal long RowGeneration => _rowGeneration;
    public bool CommitOnCellClick
    {
        get { VerifyOwnerThread(); return _commitOnCellClick; }
        set { VerifyOwnerThread(); _commitOnCellClick = value; }
    }

    internal void VerifyCompiledModel(DataGridCompiledModel model)
    {
        if (_columns.Count != model.Columns.Length || _columns.Where((x, i) => x != model.Columns[i]).Any() ||
            _rows.Count != model.Rows.Length || _rows.Where((row, i) => !row.Values.SequenceEqual(model.Rows[i], StringComparer.Ordinal)).Any())
            throw new InvalidDataException("The DataGrid factory must supply the complete compiled tuple.");
    }

    public event EventHandler<DataGridCellChangedEventArgs>? CellChanged
    {
        add { VerifyOwnerThread(); _cellChanged += value; }
        remove { VerifyOwnerThread(); _cellChanged -= value; }
    }
    public event EventHandler<DataGridCellValidatingEventArgs>? CellValidating
    {
        add { VerifyOwnerThread(); _cellValidating += value; }
        remove { VerifyOwnerThread(); _cellValidating -= value; }
    }

    public string GetCellText(int row, int column)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        return _rows[row].Values[column];
    }
    internal long GetCellRowIdentity(int row)
    {
        VerifyOwnerThread();
        if ((uint)row >= (uint)_rows.Count) throw new ArgumentOutOfRangeException(nameof(row));
        return _rows[row].Identity;
    }
    public void SetCellText(int row, int column, string text)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        TextBox.Validate(text);
        RowState state = _rows[row];
        string old = state.Values[column];
        if (_draftCell is { } draft && ReferenceEquals(draft.Row, state) && draft.Column == column)
            CancelEditCore();
        if (string.Equals(old, text, StringComparison.Ordinal)) return;
        state.Values[column] = text;
        if ((uint)column < (uint)state.Displays.Length) state.Displays[column].Text = text;
        _cellChanged?.Invoke(this, new DataGridCellChangedEventArgs(row, column, old, text));
    }
    public void SetRows(IEnumerable<IReadOnlyList<string>> rows)
    {
        VerifyOwnerThread();
        List<RowState> replacement = CopyRows(rows, _columns.Count);
        _draftFocusHandoff = null;
        RemoveRowsSpacer(_leadingRowsSpacer);
        RemoveRowsSpacer(_betweenRowsSpacer);
        RemoveRowsSpacer(_trailingRowsSpacer);
        UiElement replacementContainer = BuildRows(), oldContainer = _rowsContainer;
        _rows = replacement;
        _realisedRows.Clear();
        _rowStatesByElement.Clear();
        _selected = _draftCell = null;
        _draftText = null;
        _editGeneration++;
        _rowsContainer = replacementContainer;
        _rowGeneration++;
        RefreshTabStops();
        ReplaceRows(oldContainer, replacementContainer);
        oldContainer.Dispose();
        SetValidationMessage(string.Empty);
        UpdateRealisedRows();
    }
    public void AddRow(IReadOnlyList<string> values)
    {
        VerifyOwnerThread();
        List<RowState> addition = CopyRows([values], _columns.Count);
        RowState state = addition[0]; state.Index = _rows.Count;
        _rows.Add(state);
        UpdateRealisedRows();
        for (int column = 0; column < _columns.Count; column++)
            ApplyCellState(state, column, _selected is null && _rows.Count == 1 && column == 0);
    }
    public void RemoveRow(int row)
    {
        VerifyOwnerThread();
        if ((uint)row >= (uint)_rows.Count) throw new ArgumentOutOfRangeException(nameof(row));
        RowState removed = _rows[row]; bool selectedRemoved = _selected is { } s && ReferenceEquals(s.Row, removed);
        if (_draftCell is { } d && ReferenceEquals(d.Row, removed)) CancelEditCore();
        if (_draftFocusHandoff is { } handoff && handoff.RowIdentity == removed.Identity) _draftFocusHandoff = null;
        _rows.RemoveAt(row);
        if (removed.Element is { } removedElement)
        {
            _rowsContainer.Remove(removedElement);
            _rowStatesByElement.Remove(removedElement);
            removedElement.Dispose();
            removed.Element = null;
            removed.Displays = [];
        }
        _realisedRows.Remove(removed);
        for (int index = row; index < _rows.Count; index++) _rows[index].Index = index;
        if (selectedRemoved)
            _selected = _rows.Count == 0 ? null : (_rows[Math.Min(row, _rows.Count - 1)], _selected!.Value.Column);
        RefreshTabStops();
        UpdateRealisedRows();
    }
    public void SetCellReadOnly(int row, int column, bool value)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        RowState state = _rows[row];
        if (state.ReadOnly[column] == value) return;
        state.ReadOnly[column] = value;
        state.LockGenerations[column]++;
        ApplyCellState(state, column, IsEffectiveTabCell(state, column));
        if (value && _draftCell is { } draft && ReferenceEquals(draft.Row, state) && draft.Column == column) CancelEditCore();
    }
    public bool IsCellReadOnly(int row, int column)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        return _rows[row].ReadOnly[column];
    }
    public bool TryCommitEdit()
    {
        VerifyOwnerThread();
        return TryCommitEditCore(null);
    }
    internal bool TryCommitEdit(Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(continuationCurrent);
        return TryCommitEditCore(continuationCurrent);
    }
    private bool TryCommitEditCore(Func<bool>? continuationCurrent)
    {
        if (_draftCell is not { } draft || _draftText is null) return true;
        if (_validating) return false;
        int row = IndexOf(draft.Row), column = draft.Column;
        if (row < 0 || draft.Row.ReadOnly[column]) { CancelEditCore(); return false; }
        string old = draft.Row.Values[column], value = _draftText; long generation = _editGeneration;
        var args = new DataGridCellValidatingEventArgs(row, column, old, value);
        EventHandler<DataGridCellValidatingEventArgs>? handler = _cellValidating;
        _validating = true;
        try { handler?.Invoke(this, args); }
        finally { _validating = false; }
        if (IsDisposed || continuationCurrent?.Invoke() == false || _editGeneration != generation || !ReferenceEquals(_draftCell?.Row, draft.Row) || _draftCell?.Column != column ||
            !string.Equals(_draftText, value, StringComparison.Ordinal)) return false;
        row = IndexOf(draft.Row);
        if (row < 0 || draft.Row.ReadOnly[column]) return false;
        if (args.IsRejected) { SetValidationMessage(args.RejectionReason ?? string.Empty); return false; }
        _draftCell = null; _draftText = null; _editGeneration++;
        if (!string.Equals(old, value, StringComparison.Ordinal))
        {
            draft.Row.Values[column] = value;
            if ((uint)column < (uint)draft.Row.Displays.Length) draft.Row.Displays[column].Text = value;
        }
        ReplaceDraftWithDisplay(draft.Row, column);
        SetValidationMessage(string.Empty);
        ApplyCellState(draft.Row, column, IsSelectedCell(draft.Row, column));
        long committedGeneration = _editGeneration;
        if (!string.Equals(old, value, StringComparison.Ordinal))
        {
            _cellChanged?.Invoke(this, new DataGridCellChangedEventArgs(row, column, old, value));
            if (IndexOf(draft.Row) < 0 || _editGeneration != committedGeneration || _draftCell is not null ||
                continuationCurrent?.Invoke() == false) return false;
        }
        return true;
    }
    public void CancelEdit()
    {
        VerifyOwnerThread();
        CancelEditCore();
    }

    internal bool OwnsEditor(Control control, out int row, out int column)
    {
        row = column = -1;
        RowState? state = null;
        if (control is CellDisplay display &&
            (uint)display.Column < (uint)_columns.Count &&
            (uint)display.Column < (uint)display.Row.Displays.Length &&
            ReferenceEquals(display.Row.Displays[display.Column], display))
        {
            state = display.Row;
            column = display.Column;
        }
        else if (_draftCell is { } draft && draft.Row.DraftColumn == draft.Column &&
            ReferenceEquals(draft.Row.DraftEditor, control))
        {
            state = draft.Row;
            column = draft.Column;
        }
        if (state is not null)
        {
            row = state.Index;
            if ((uint)row < (uint)_rows.Count && ReferenceEquals(_rows[row], state) &&
                ReferenceEquals(CurrentCellControl(state, column), control)) return true;
        }
        row = column = -1;
        return false;
    }
    internal long RowsChildStructureRevision => _rowsContainer.ChildStructureRevision;
    internal long EditGeneration => _editGeneration;
    internal string? PendingDraftText => _draftText;
    internal TextBox? GetFocusCellEditor(int row, int column) =>
        (uint)row < (uint)_rows.Count && (uint)column < (uint)_columns.Count &&
        IsDraftCell(_rows[row], column) ? _rows[row].DraftEditor : null;
    internal Control? GetFocusCellTarget(int row, int column) =>
        (uint)row < (uint)_rows.Count && (uint)column < (uint)_columns.Count ? CurrentCellControl(_rows[row], column) : null;
    internal bool PrepareSelectedCellForFocus()
    {
        if (_rows.Count == 0) return false;
        (RowState Row, int Column) selected = _selected ?? (_rows[0], 0);
        if (IsRowVisible(selected.Row.Index)) return CurrentCellControl(selected.Row, selected.Column) is not null;
        _rowsViewport.ScrollTo(selected.Row.Index * _metrics.RowHeight);
        UpdateRealisedRows();
        return CurrentCellControl(selected.Row, selected.Column) is not null && IsRowVisible(selected.Row.Index);
    }
    internal bool IsLogicalFocusTargetOffscreen()
    {
        if (_rows.Count == 0) return false;
        int row = _selected?.Row.Index ?? 0;
        return !IsRowVisible(row);
    }
    internal bool IsOffscreenSelectionFocusAnchor(Control control)
    {
        if (_rows.Count == 0) return false;
        (RowState Row, int Column) selected = _selected ?? (_rows[0], 0);
        return !IsRowVisible(selected.Row.Index) && selected.Row.Index >= 0 && selected.Row.Index < _rows.Count &&
            _rowsViewportHeight > 0 && IsEffectiveTabCellControl(control,
                _rows[Math.Clamp((int)Math.Floor(_rowsViewport.ScrollOffsetForLayout / _metrics.RowHeight), 0, _rows.Count - 1)], 0);
    }
    internal bool IsCurrentFocusCellControl(Control editor, int row, int column, long rowGeneration, long rowsChildStructureRevision)
    {
        if (IsDisposed || editor.IsDisposed || _rowGeneration != rowGeneration ||
            _rowsContainer.ChildStructureRevision != rowsChildStructureRevision ||
            (uint)row >= (uint)_rows.Count || (uint)column >= (uint)_columns.Count) return false;
        RowState state = _rows[row];
        return ReferenceEquals(CurrentCellControl(state, column), editor) && state.Element is { } rowElement &&
            ReferenceEquals(editor.Parent, rowElement) && ReferenceEquals(rowElement.Parent, _rowsContainer) && ReferenceEquals(_rowsContainer.Parent, _rowsViewport) &&
            ReferenceEquals(_rowsViewport.Parent, _scrollContent) && ReferenceEquals(_scrollContent.Parent, _horizontalViewport) &&
            ReferenceEquals(_horizontalViewport.Parent, _horizontalViewportFrame) &&
            ReferenceEquals(_horizontalViewportFrame.Parent, _viewportFrame) && ReferenceEquals(_viewportFrame.Parent, this);
    }
    internal bool EstablishFirstFocusCell(Control editor, long editorAttachment, long rowGeneration,
        long rowsChildStructureRevision, long editGeneration)
    {
        if (_editGeneration != editGeneration || editor.OwnerThreadId != OwnerThreadId || editor.AttachmentVersion != editorAttachment ||
            !IsCurrentFocusCellControl(editor, 0, 0, rowGeneration, rowsChildStructureRevision)) return false;
        if (ReferenceEquals(SelectedEditor, editor)) return true;
        if (_selected is not null || _draftCell is not null) return false;
        RowState row = _rows[0];
        _selected = (row, 0);
        bool IsFirstFocusSelectionCurrent() => _editGeneration == editGeneration && editor.OwnerThreadId == OwnerThreadId &&
            editor.AttachmentVersion == editorAttachment && _draftCell is null && IsSelectedCell(row, 0) &&
            IsCurrentFocusCellControl(editor, 0, 0, rowGeneration, rowsChildStructureRevision);
        ApplyCellState(row, 0, tabStop: true, continueCurrent: IsFirstFocusSelectionCurrent);
        return IsFirstFocusSelectionCurrent();
    }
    internal long GetCellLockGeneration(int row, int column) => _rows[row].LockGenerations[column];
    internal bool IsSelectedEditor(Control control) => _selected is { } selected && ReferenceEquals(CurrentCellControl(selected.Row, selected.Column), control);
    internal bool IsGridCellControl(Control control) => OwnsEditor(control, out _, out _);
    internal bool TryGetDraftFocusHandoff(Control source, out Control? target, out long focusAttachment)
    {
        target = null;
        focusAttachment = 0;
        DraftFocusHandoff? handoff = _draftFocusHandoff;
        if (handoff is null || !ReferenceEquals(handoff.Source, source) || source.AttachmentVersion != handoff.DetachedAttachment ||
            _rowGeneration != handoff.RowGeneration || _editGeneration != handoff.EditGeneration || IsDisposed ||
            (uint)handoff.Column >= (uint)_columns.Count || _draftCell is not null ||
            _selected is not { } selected || selected.Column != handoff.Column || selected.Row.Identity != handoff.RowIdentity ||
            IndexOf(selected.Row) < 0 || selected.Row.Element is not { } rowElement || !ReferenceEquals(rowElement.Parent, _rowsContainer) ||
            !ReferenceEquals(CurrentCellControl(selected.Row, handoff.Column), handoff.Target) || handoff.Target.IsDisposed ||
            handoff.Target.AttachmentVersion != handoff.TargetAttachment ||
            !ReferenceEquals(handoff.Target.Parent, rowElement)) return false;
        target = handoff.Target;
        focusAttachment = handoff.FocusAttachment;
        return true;
    }
    internal void CompleteDraftFocusHandoff(Control source, Control target)
    {
        if (_draftFocusHandoff is { } handoff && ReferenceEquals(handoff.Source, source) && ReferenceEquals(handoff.Target, target))
        {
            if (_pointerFocusHandoff) _completedDraftFocusHandoff = handoff;
            _pointerFocusHandoff = false;
            _draftFocusHandoff = null;
        }
    }
    internal bool ConsumeCompletedDraftFocusHandoff(Control source, Control target, long focusAttachment,
        long targetAttachment, long rowIdentity, int column, long rowGeneration, long editGeneration)
    {
        DraftFocusHandoff? handoff = _completedDraftFocusHandoff;
        _completedDraftFocusHandoff = null;
        return handoff is not null && ReferenceEquals(handoff.Source, source) && ReferenceEquals(handoff.Target, target) &&
            handoff.FocusAttachment == focusAttachment && handoff.DetachedAttachment == source.AttachmentVersion &&
            handoff.TargetAttachment == targetAttachment && handoff.RowIdentity == rowIdentity && handoff.Column == column &&
            handoff.RowGeneration == rowGeneration && handoff.EditGeneration == editGeneration &&
            _rowGeneration == rowGeneration && _editGeneration == editGeneration && IsSelectedEditor(target);
    }
    internal void ClearCompletedDraftFocusHandoff()
    {
        _completedDraftFocusHandoff = null;
        _pointerFocusHandoff = false;
    }
    internal bool IsGridContinuationCurrent(Control source, long rowIdentity, int column, long rowGeneration,
        long editGeneration, long lockGeneration, string? expectedDraftText)
    {
        if (IsDisposed || _rowGeneration != rowGeneration ||
            (uint)column >= (uint)_columns.Count || _selected is not { } selected || selected.Column != column ||
            selected.Row.Identity != rowIdentity || selected.Row.LockGenerations[column] != lockGeneration) return false;
        int row = IndexOf(selected.Row);
        if (row < 0 || selected.Row.Element is not { } rowElement || !ReferenceEquals(rowElement.Parent, _rowsContainer)) return false;
        if (_draftCell is { } draft)
            return !source.IsDisposed && ReferenceEquals(draft.Row, selected.Row) && draft.Column == column && _editGeneration == editGeneration &&
                ReferenceEquals(CurrentCellControl(selected.Row, column), source) &&
                string.Equals(_draftText, expectedDraftText, StringComparison.Ordinal);
        return _editGeneration == editGeneration + 1 && selected.Row.Displays.Length > column &&
            ReferenceEquals(CurrentCellControl(selected.Row, column), selected.Row.Displays[column]) &&
            string.Equals(selected.Row.Values[column], expectedDraftText, StringComparison.Ordinal);
    }
    internal bool IsExpectedDraftHandoff(Control previousTarget, long rowIdentity, int column, long editGeneration)
    {
        if (IsDisposed || (uint)column >= (uint)_columns.Count || _editGeneration != editGeneration + 1 ||
            _draftCell is not { } draft || draft.Column != column || draft.Row.Identity != rowIdentity ||
            _selected is not { } selected || !ReferenceEquals(selected.Row, draft.Row) || selected.Column != column ||
            previousTarget is not CellDisplay display || !ReferenceEquals(display.Row, draft.Row) || display.Column != column) return false;
        return ReferenceEquals(draft.Row.DraftEditor, CurrentCellControl(draft.Row, column)) &&
            draft.Row.Element is { } rowElement && ReferenceEquals(rowElement.Parent, _rowsContainer);
    }
    internal bool IsExpectedDraftHandoff(Control previousTarget, long rowIdentity, int column, long rowGeneration,
        long editGeneration, long lockGeneration, long gridAttachment, long disableRevision, long detachedSourceAttachment)
    {
        if (!IsExpectedDraftHandoff(previousTarget, rowIdentity, column, editGeneration) ||
            AttachmentVersion != gridAttachment || DisableRevision != disableRevision || _rowGeneration != rowGeneration ||
            previousTarget.AttachmentVersion != detachedSourceAttachment ||
            previousTarget is not CellDisplay display || display.Row.LockGenerations[column] != lockGeneration ||
            display.IsDisposed || display.Parent is not null ||
            !ReferenceEquals(display.Row.DraftEditor?.Parent, display.Row.Element)) return false;
        return true;
    }
    internal bool IsExpectedCommittedDraftHandoff(Control source, long rowIdentity, int column, long editGeneration,
        string? committedText, long focusAttachment)
    {
        DraftFocusHandoff? handoff = _draftFocusHandoff;
        return handoff is not null && ReferenceEquals(handoff.Source, source) &&
            source.AttachmentVersion == handoff.DetachedAttachment && handoff.RowIdentity == rowIdentity &&
            (uint)column < (uint)_columns.Count && handoff.Column == column && handoff.FocusAttachment == focusAttachment &&
            handoff.RowGeneration == _rowGeneration && handoff.EditGeneration == _editGeneration &&
            _editGeneration == editGeneration + 1 && _draftCell is null && _selected is { } selected &&
            selected.Row.Identity == rowIdentity && selected.Column == column && IndexOf(selected.Row) >= 0 &&
            ReferenceEquals(CurrentCellControl(selected.Row, column), handoff.Target) && !handoff.Target.IsDisposed &&
            handoff.Target.AttachmentVersion == handoff.TargetAttachment &&
            string.Equals(selected.Row.Values[column], committedText, StringComparison.Ordinal) &&
            selected.Row.Element is { } rowElement && ReferenceEquals(rowElement.Parent, _rowsContainer) &&
            ReferenceEquals(handoff.Target.Parent, rowElement);
    }
    internal bool IsExpectedCellClickTarget(Control target, long rowIdentity, int column, long rowGeneration,
        long targetAttachment) => _rowGeneration == rowGeneration && target.AttachmentVersion == targetAttachment &&
        OwnsEditor(target, out int row, out int targetColumn) && targetColumn == column &&
        _rows[row].Identity == rowIdentity && _rows[row].Element is { } rowElement &&
        ReferenceEquals(rowElement.Parent, _rowsContainer) && ReferenceEquals(target.Parent, rowElement);
    internal Control? SelectedEditor => _selected is { } selected ? CurrentCellControl(selected.Row, selected.Column) : null;
    internal bool SelectCell(int row, int column, bool beginEdit = false)
    {
        if ((uint)row >= (uint)_rows.Count || (uint)column >= (uint)_columns.Count) return false;
        RowState target = _rows[row];
        if (!beginEdit && _selected is { } selected && ReferenceEquals(selected.Row, target) && selected.Column == column &&
            _lastRealisedRowGeneration == _rowGeneration && _lastEffectiveTabRowIdentity == target.Identity &&
            _lastEffectiveTabColumn == column && IsRowVisible(row) &&
            _realisedRows.Contains(target) && target.Element is { } currentRow && ReferenceEquals(currentRow.Parent, _rowsContainer) &&
            CurrentCellControl(target, column) is { IsDisposed: false } currentCell &&
            currentCell.OwnerThreadId == OwnerThreadId && ReferenceEquals(currentCell.Parent, currentRow) &&
            currentCell.IsTabStop == IsEffectiveTabCell(target, column) && currentCell.HasClass("datagrid-cell-selected") &&
            currentCell.HasClass("datagrid-cell-draft") == IsDraftCell(target, column) &&
            (currentCell is not TextBox currentEditor || currentEditor.IsReadOnly == (target.ReadOnly[column] || !IsDraftCell(target, column))))
        {
            return true;
        }
        if (_selected is not { } current || !ReferenceEquals(current.Row, target) || current.Column != column)
            _draftFocusHandoff = null;
        (RowState Row, int Column)? previous = _selected ?? (_rows.Count > 0 ? (_rows[0], 0) : null);
        _selected = (target, column);
        if (previous is { } old) ApplyCellState(old.Row, old.Column, false);
        if (!IsRowVisible(row)) _rowsViewport.ScrollTo(row * _metrics.RowHeight);
        UpdateRealisedRows(refreshTabStops: false);
        RefreshTabStops();
        if (beginEdit && !target.ReadOnly[column]) BeginEdit(target, column);
        return true;
    }
    internal bool HandleGridKey(EditorKey key, bool shift, Func<bool> continuationCurrent)
    {
        if (_selected is not { } selected)
        {
            if (_rows.Count == 0) return false;
            SelectCell(0, 0);
            selected = _selected!.Value;
        }
        if (key == EditorKey.Escape && _draftCell is not null)
        {
            CancelEditCore();
            return true;
        }
        if (key == EditorKey.Enter)
        {
            if (_draftCell is not null)
            {
                TryCommitEdit(continuationCurrent);
                return true;
            }
            BeginEdit(selected.Row, selected.Column);
            return true;
        }
        if (key == EditorKey.F2)
        {
            if (_draftCell is null) BeginEdit(selected.Row, selected.Column);
            return true;
        }
        if (_draftCell is not null) return false;
        int row = IndexOf(selected.Row), column = selected.Column;
        switch (key)
        {
            case EditorKey.Left: column--; break;
            case EditorKey.Right: column++; break;
            case EditorKey.Up: row--; break;
            case EditorKey.Down: row++; break;
            default: return false;
        }
        if ((uint)row >= (uint)_rows.Count || (uint)column >= (uint)_columns.Count) return true;
        SelectCell(row, column); return true;
    }
    internal bool HandleGridTab(bool backwards, Func<bool> continuationCurrent)
    {
        if (_draftCell is null) return false;
        if (!TryCommitEdit(continuationCurrent)) return true;
        if (_selected is { } s)
        {
            int row = IndexOf(s.Row);
            int column = s.Column + (backwards ? -1 : 1);
            if (column < 0)
            {
                row--;
                column = _columns.Count - 1;
            }
            else if (column >= _columns.Count)
            {
                row++;
                column = 0;
            }
            if ((uint)row < (uint)_rows.Count)
            {
                SelectCell(row, column);
                return true;
            }
        }
        return false;
    }
    internal bool PointerSelect(Control targetEditor, bool edit, Func<bool> continuationCurrent)
    {
        ArgumentNullException.ThrowIfNull(targetEditor);
        if (!OwnsEditor(targetEditor, out int row, out int column)) return false;
        RowState targetRow = _rows[row];
        TextBox? sourceEditor = _draftCell is { } activeDraft ? activeDraft.Row.DraftEditor : null;
        long sourceFocusAttachment = sourceEditor?.AttachmentVersion ?? 0;
        long sourceRowGeneration = _rowGeneration;
        long sourceEditGeneration = _editGeneration;
        long targetAttachment = targetEditor.AttachmentVersion;
        CellDisplay targetDisplay = targetRow.Displays[column];
        if (_draftCell is not null && _commitOnCellClick && !TryCommitEdit(continuationCurrent)) return true;
        if (_draftCell is not null && !_commitOnCellClick) return true;
        if (!continuationCurrent()) return false;
        row = IndexOf(targetRow);
        if (row < 0 || (uint)column >= (uint)_columns.Count || targetRow.Element is not { } rowElement ||
            !ReferenceEquals(rowElement.Parent, _rowsContainer)) return false;
        SelectCell(row, column, edit);
        if (sourceEditor is not null && !ReferenceEquals(sourceEditor, targetEditor) && _draftCell is null &&
            _editGeneration == sourceEditGeneration + 1 && _rowGeneration == sourceRowGeneration &&
            sourceEditor.AttachmentVersion != sourceFocusAttachment && targetDisplay.AttachmentVersion == targetAttachment &&
            ReferenceEquals(CurrentCellControl(targetRow, column), targetDisplay))
        {
            _draftFocusHandoff = new DraftFocusHandoff(sourceEditor, sourceFocusAttachment, sourceEditor.AttachmentVersion,
                targetRow.Identity, column, _rowGeneration, _editGeneration, targetDisplay, targetAttachment);
            _pointerFocusHandoff = true;
        }
        return true;
    }

    private void BeginEdit(RowState row, int column)
    {
        if (row.ReadOnly[column]) return;
        _draftFocusHandoff = null;
        (RowState Row, int Column)? previous = _selected ?? (_rows.Count > 0 ? (_rows[0], 0) : null);
        _selected = (row, column); _draftCell = (row, column); _draftText = row.Values[column]; _editGeneration++;
        UpdateRealisedRows();
        SetValidationMessage(string.Empty);
        if (previous is { } old) ApplyCellState(old.Row, old.Column, false);
        ApplyCellState(row, column, true);
        BeginDraftAttachment(row, column, _draftText);
    }
    private void CancelEditCore()
    {
        if (_draftCell is not { } draft) return;
        _draftCell = null; _draftText = null; _editGeneration++;
        if (IndexOf(draft.Row) >= 0)
        {
            ApplyCellState(draft.Row, draft.Column, IsSelectedCell(draft.Row, draft.Column));
            ReplaceDraftWithDisplay(draft.Row, draft.Column);
        }
        SetValidationMessage(string.Empty);
    }
    private void RefreshTabStops()
    {
        foreach (RowState row in _realisedRows)
        for (int c = 0; c < row.Displays.Length; c++)
        {
            ApplyCellState(row, c, IsEffectiveTabCell(row, c));
        }
    }
    private bool IsDraftCell(RowState row, int column) => _draftCell is { } draft && ReferenceEquals(draft.Row, row) && draft.Column == column;
    private bool IsSelectedCell(RowState row, int column) => _selected is { } selected && ReferenceEquals(selected.Row, row) && selected.Column == column;
    private bool IsEffectiveTabCell(RowState row, int column) => _selected is { } selected
        ? ReferenceEquals(selected.Row, row) && selected.Column == column ||
            !IsRowVisible(selected.Row.Index) && column == 0 && IsFirstVisibleRow(row)
        : _rows.Count > 0 && column == 0 && (ReferenceEquals(_rows[0], row) || !IsRowVisible(0) && IsFirstVisibleRow(row));
    private bool IsEffectiveTabCellControl(Control control, RowState row, int column) =>
        column < row.Displays.Length && ReferenceEquals(CurrentCellControl(row, column), control) && IsEffectiveTabCell(row, column);
    private bool IsFirstVisibleRow(RowState row)
    {
        if (_rows.Count == 0 || _rowsViewportHeight <= 0) return false;
        int first = Math.Clamp((int)Math.Floor(_rowsViewport.ScrollOffsetForLayout / _metrics.RowHeight), 0, _rows.Count - 1);
        return row.Index == first;
    }
    private bool IsRowVisible(int row)
    {
        if ((uint)row >= (uint)_rows.Count || _rowsViewportHeight <= 0) return false;
        double offset = _rowsViewport.ScrollOffsetForLayout;
        double top = row * _metrics.RowHeight;
        return top + _metrics.RowHeight > offset && top < offset + _rowsViewportHeight;
    }
    private void ApplyCellState(RowState row, int column, bool tabStop, Func<bool>? continueCurrent = null)
    {
        Control? cell = CurrentCellControl(row, column); if (cell is null) return;
        bool editing = IsDraftCell(row, column);
        bool selected = IsSelectedCell(row, column);
        cell.IsTabStop = tabStop;
        if (continueCurrent?.Invoke() == false) return;
        if (cell is TextBox editor) editor.IsReadOnly = row.ReadOnly[column] || !editing;
        if (continueCurrent?.Invoke() == false) return;
        SetCellStateClass(cell, "datagrid-cell-selected", selected);
        if (continueCurrent?.Invoke() == false) return;
        SetCellStateClass(cell, "datagrid-cell-draft", editing);
    }

    private Control? CurrentCellControl(RowState row, int column) =>
        IsDraftCell(row, column) && row.DraftEditor is { IsDisposed: false } editor ? editor :
            (uint)column < (uint)row.Displays.Length ? row.Displays[column] : null;

    private void BeginDraftAttachment(RowState row, int column, string text)
    {
        if (row.Element is not { } rowElement || (uint)column >= (uint)row.Displays.Length) return;
        CellDisplay display = row.Displays[column];
        int index = IndexOfChild(rowElement, display);
        if (index < 0) return;
        rowElement.Remove(display);
        var editor = new TextBox { Text = text, IsTabStop = true, IsReadOnly = false, Tag = "input" };
        SetCellStyle(editor, _columns[column].Width, _metrics.RowHeight);
        editor.TextChanged += (_, _) => OnEditorChanged(row, column, editor);
        row.DraftEditor = editor;
        row.DraftColumn = column;
        rowElement.Insert(index, editor);
        SetCellStateClass(editor, "datagrid-cell-selected", IsSelectedCell(row, column));
        SetCellStateClass(editor, "datagrid-cell-draft", true);
    }

    private void ReplaceDraftWithDisplay(RowState row, int column)
    {
        TextBox? editor = row.DraftEditor;
        if (editor is null || row.DraftColumn != column) return;
        long focusAttachment = editor.AttachmentVersion;
        if (row.Element is not { } rowElement || (uint)column >= (uint)row.Displays.Length) return;
        int index = IndexOfChild(rowElement, editor);
        rowElement.Remove(editor);
        row.DraftEditor = null;
        row.DraftColumn = -1;
        if (index >= 0) rowElement.Insert(index, row.Displays[column]);
        editor.Dispose();
        _draftFocusHandoff = new DraftFocusHandoff(editor, focusAttachment, editor.AttachmentVersion, row.Identity, column,
            _rowGeneration, _editGeneration, row.Displays[column], row.Displays[column].AttachmentVersion);
        ApplyCellState(row, column, IsSelectedCell(row, column));
        UpdateRealisedRows();
    }
    private static void SetCellStateClass(UiElement cell, string className, bool enabled)
    {
        if (cell.HasClass(className) == enabled) return;
        if (enabled) cell.AddClass(className); else cell.RemoveClass(className);
    }
    private void SetValidationMessage(string message)
    {
        _validationLabel.Text = message;
        ReapplyAllocatedHeight();
    }
    private int IndexOf(RowState row) => (uint)row.Index < (uint)_rows.Count && ReferenceEquals(_rows[row.Index], row) ? row.Index : -1;
    private UiElement BuildHeader()
    {
        var header = CreateRow(_metrics.HeaderHeight);
        foreach (DataGridColumn column in _columns) { var label = new Label { Text = column.Header, IsTabStop = false }; SetCellStyle(label, column.Width, _metrics.HeaderHeight); header.Add(label); }
        return header;
    }
    private UiElement BuildRows()
    {
        var container = new UiElement { Tag = "div" };
        container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        container.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Auto);
        return container;
    }
    private UiElement BuildRow(RowState row)
    {
        UiElement element = CreateRow(_metrics.RowHeight); row.Element = element; row.Displays = new CellDisplay[_columns.Count];
        _rowStatesByElement.Add(element, row);
        for (int c = 0; c < _columns.Count; c++)
        {
            int column = c;
            var display = new CellDisplay(this, row, c) { IsTabStop = false, Tag = "input" };
            display.Text = row.Values[c];
            SetCellStyle(display, _columns[c].Width, _metrics.RowHeight);
            row.Displays[c] = display; element.Add(display);
            ApplyCellState(row, c, IsEffectiveTabCell(row, c));
        }
        return element;
    }
    internal bool PrepareRealisedRowsForLayout(Control? focusedControl, long focusedAttachment,
        bool captureStyleReuseCandidates, out IReadOnlyList<RowStyleReuseCandidate> styleReuseCandidates)
    {
        List<RowStyleReuseCandidate>? before = null;
        if (captureStyleReuseCandidates)
            foreach (RowState row in _realisedRows)
                if (CaptureRowStyleReuseCandidate(row) is { } candidate) (before ??= []).Add(candidate);
        bool hadDraftFocusHandoff = _draftFocusHandoff is not null;
        if (_draftFocusHandoff is { } handoff)
        {
            if (ReferenceEquals(focusedControl, handoff.Source) && focusedAttachment == handoff.FocusAttachment)
            {
                int row = IndexOf(handoff.Target.Row);
                if (row >= 0 && !IsRowVisible(row)) _rowsViewport.ScrollTo(row * _metrics.RowHeight);
            }
            else _draftFocusHandoff = null;
        }
        bool rowsUpdated = UpdateRealisedRows(_rowsViewport.ScrollOffsetForLayout);
        if (!rowsUpdated && before is { Count: > 0 }) styleReuseCandidates = before;
        else if (before is null || before.Count == 0) styleReuseCandidates = Array.Empty<RowStyleReuseCandidate>();
        else
        {
            List<RowStyleReuseCandidate>? current = null;
            foreach (RowStyleReuseCandidate candidate in before)
                if (IsCurrentRowStyleReuseCandidate(candidate)) (current ??= []).Add(candidate);
            styleReuseCandidates = current is null ? Array.Empty<RowStyleReuseCandidate>() : current;
        }
        return !hadDraftFocusHandoff && !rowsUpdated;
    }

    private RowStyleReuseCandidate? CaptureRowStyleReuseCandidate(RowState row)
    {
        if (row.Element is not { } element || row.DraftEditor is not null || !ReferenceEquals(element.Parent, _rowsContainer) ||
            element.OwnerThreadId is null || element.IsDisposed || element.HasDetachingSubtree() ||
            row.Displays.Length != _columns.Count || element.InternalChildren.Count != row.Displays.Length)
            return null;
        for (int index = 0; index < row.Displays.Length; index++)
        {
            CellDisplay display = row.Displays[index];
            if (!ReferenceEquals(element.InternalChildren[index], display)) return null;
            foreach (UiNode child in display.InternalChildren) if (child is not UiText) return null;
        }
        return new(row.Identity, element, element.AttachmentVersion, element.ChildStructureRevision);
    }

    private bool IsCurrentRowStyleReuseCandidate(RowStyleReuseCandidate candidate)
    {
        if (!_rowStatesByElement.TryGetValue(candidate.Element, out RowState? row) || row.Identity != candidate.Identity ||
            !ReferenceEquals(row.Element, candidate.Element) || !_realisedRows.Contains(row) ||
            !ReferenceEquals(candidate.Element.Parent, _rowsContainer) || candidate.Element.AttachmentVersion != candidate.Attachment ||
            candidate.Element.ChildStructureRevision != candidate.ChildStructureRevision ||
            candidate.Element.IsDisposed || candidate.Element.HasDetachingSubtree()) return false;
        return CaptureRowStyleReuseCandidate(row) is not null;
    }

    private bool UpdateRealisedRows(double? requestedOffset = null, bool refreshTabStops = true)
    {
        int count = _rows.Count;
        double extent = count * _metrics.RowHeight;
        double height = Math.Max(0, _rowsViewportHeight);
        double offset = requestedOffset ?? _rowsViewport.ScrollOffsetForLayout;
        if (!double.IsFinite(offset)) offset = 0;
        offset = Math.Clamp(offset, 0, Math.Max(0, extent - height));
        int visibleFirst = count == 0 || height <= 0 ? 0 : Math.Clamp((int)Math.Floor(offset / _metrics.RowHeight), 0, count - 1);
        int visibleEnd = count == 0 || height <= 0 ? 0 : Math.Clamp((int)Math.Ceiling((offset + height) / _metrics.RowHeight), visibleFirst + 1, count);
        (long tabRowIdentity, int tabColumn) = GetEffectiveTabEntry(count, height, offset, visibleFirst);
        int first = height <= 0 ? 0 : Math.Max(0, visibleFirst - 2);
        int end = height <= 0 ? 0 : Math.Min(count, visibleEnd + 2);
        RowState? pinnedRow = _draftCell is { } activeDraft && IndexOf(activeDraft.Row) >= 0 &&
            (activeDraft.Row.Index < first || activeDraft.Row.Index >= end) ? activeDraft.Row : null;
        if (pinnedRow is null && _draftFocusHandoff is { } handoff && IndexOf(handoff.Target.Row) >= 0 &&
            (handoff.Target.Row.Index < first || handoff.Target.Row.Index >= end))
            pinnedRow = handoff.Target.Row;
        int expectedCount = end - first + (pinnedRow is null ? 0 : 1);
        if (_lastRealisedFirst == first && _lastRealisedEnd == end && _lastVisibleFirst == visibleFirst &&
            _lastEffectiveTabRowIdentity == tabRowIdentity && _lastEffectiveTabColumn == tabColumn && _lastRealisedModelCount == count &&
            _lastRealisedRowGeneration == _rowGeneration && ReferenceEquals(_lastPinnedRealisedRow, pinnedRow) &&
            _realisedRows.Count == expectedCount) return false;
        List<RowState> wanted = [];
        for (int index = first; index < end; index++) wanted.Add(_rows[index]);
        if (pinnedRow is { } draftRow)
        {
            int insertion = wanted.FindIndex(row => row.Index > draftRow.Index);
            if (insertion < 0) wanted.Add(draftRow); else wanted.Insert(insertion, draftRow);
        }
        var wantedSet = new HashSet<RowState>(wanted);
        double leadingHeight = wanted.Count == 0 ? extent : wanted[0].Index * _metrics.RowHeight;
        int betweenIndex = -1;
        for (int index = 1; index < wanted.Count; index++)
            if (wanted[index].Index > wanted[index - 1].Index + 1) { betweenIndex = index; break; }
        double betweenHeight = betweenIndex < 0 ? 0 :
            (wanted[betweenIndex].Index - wanted[betweenIndex - 1].Index - 1) * _metrics.RowHeight;
        double trailingHeight = wanted.Count == 0 ? 0 : (count - wanted[^1].Index - 1) * _metrics.RowHeight;
        bool sameRows = _realisedRows.SetEquals(wantedSet);
        bool sameGaps = _leadingRowsSpacerHeight == leadingHeight && _betweenRowsSpacerHeight == betweenHeight &&
            _trailingRowsSpacerHeight == trailingHeight;
        if (sameRows && sameGaps)
        {
            bool effectiveEntryChanged = _lastEffectiveTabRowIdentity != tabRowIdentity || _lastEffectiveTabColumn != tabColumn;
            _lastRealisedFirst = first; _lastRealisedEnd = end; _lastVisibleFirst = visibleFirst; _lastRealisedModelCount = count;
            _lastEffectiveTabRowIdentity = tabRowIdentity; _lastEffectiveTabColumn = tabColumn;
            _lastRealisedRowGeneration = _rowGeneration; _lastPinnedRealisedRow = pinnedRow;
            if (refreshTabStops && effectiveEntryChanged) RefreshTabStops();
            return true;
        }

        RemoveRowsSpacer(_leadingRowsSpacer);
        RemoveRowsSpacer(_betweenRowsSpacer);
        RemoveRowsSpacer(_trailingRowsSpacer);
        foreach (RowState old in _realisedRows.ToArray())
        {
            if (wantedSet.Contains(old)) continue;
            if (old.Element is { } oldElement)
            {
                _rowsContainer.Remove(oldElement);
                _rowStatesByElement.Remove(oldElement);
                oldElement.Dispose();
            }
            old.Element = null;
            old.Displays = [];
            _realisedRows.Remove(old);
        }
        foreach (RowState row in wanted)
        {
            if (row.Element is null)
            {
                UiElement element = BuildRow(row);
                int insertAt = _rowsContainer.InternalChildren.Count;
                for (int childIndex = 0; childIndex < _rowsContainer.InternalChildren.Count; childIndex++)
                {
                    if (_rowsContainer.InternalChildren[childIndex] is UiElement existing &&
                        _rowStatesByElement.TryGetValue(existing, out RowState? existingRow) && existingRow.Index > row.Index)
                    { insertAt = childIndex; break; }
                }
                _rowsContainer.Insert(insertAt, element);
            }
            _realisedRows.Add(row);
        }
        _leadingRowsSpacerHeight = leadingHeight;
        _betweenRowsSpacerHeight = betweenHeight;
        _trailingRowsSpacerHeight = trailingHeight;
        SetRowsSpacerHeight(_leadingRowsSpacer, leadingHeight);
        SetRowsSpacerHeight(_betweenRowsSpacer, betweenHeight);
        SetRowsSpacerHeight(_trailingRowsSpacer, trailingHeight);
        if (wanted.Count > 0)
        {
            if (leadingHeight > 0) _rowsContainer.Insert(IndexOfChild(_rowsContainer, wanted[0].Element!), _leadingRowsSpacer);
            if (betweenHeight > 0) _rowsContainer.Insert(IndexOfChild(_rowsContainer, wanted[betweenIndex].Element!), _betweenRowsSpacer);
            if (trailingHeight > 0) _rowsContainer.Add(_trailingRowsSpacer);
        }
        else if (leadingHeight > 0) _rowsContainer.Add(_leadingRowsSpacer);
        _lastRealisedFirst = first; _lastRealisedEnd = end; _lastVisibleFirst = visibleFirst; _lastRealisedModelCount = count;
        _lastEffectiveTabRowIdentity = tabRowIdentity; _lastEffectiveTabColumn = tabColumn;
        if (refreshTabStops) RefreshTabStops();
        _lastRealisedRowGeneration = _rowGeneration; _lastPinnedRealisedRow = pinnedRow;
        return true;
    }

    private (long RowIdentity, int Column) GetEffectiveTabEntry(int count, double height, double offset, int visibleFirst)
    {
        if (count == 0 || height <= 0) return (0, -1);
        if (_selected is { } selected && IndexOf(selected.Row) >= 0 &&
            selected.Row.Index * _metrics.RowHeight + _metrics.RowHeight > offset && selected.Row.Index * _metrics.RowHeight < offset + height)
            return (selected.Row.Identity, selected.Column);
        return (_rows[visibleFirst].Identity, 0);
    }

    private static UiElement CreateRowsSpacer()
    {
        var spacer = new UiElement { Tag = "div" };
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        return spacer;
    }

    private void SetRowsSpacerHeight(UiElement spacer, double height)
    {
        SetLayoutValue(spacer, LayoutProperties.Height, LayoutLength.Pixels(height));
        SetLayoutValue(spacer, LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        SetLayoutValue(spacer, LayoutProperties.MaxHeight, LayoutLength.Pixels(height));
    }

    private void RemoveRowsSpacer(UiElement spacer)
    {
        if (ReferenceEquals(spacer.Parent, _rowsContainer)) _rowsContainer.Remove(spacer);
    }
    private void OnEditorChanged(RowState row, int column, TextBox editor)
    {
        if (IndexOf(row) < 0 || !ReferenceEquals(row.DraftEditor, editor) || row.Element is not { } rowElement ||
            !ReferenceEquals(editor.Parent, rowElement) || !ReferenceEquals(rowElement.Parent, _rowsContainer)) return;
        if (_draftCell is { } draft && ReferenceEquals(draft.Row, row) && draft.Column == column)
        {
            _draftText = editor.Text;
            _editGeneration++;
            SetValidationMessage(string.Empty);
            return;
        }
    }
    private UiElement CreateRow(double height)
    {
        var row = new UiElement { Tag = "div" };
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        row.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        row.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        return row;
    }
    private static int IndexOfChild(UiElement parent, UiNode child)
    {
        IReadOnlyList<UiNode> children = parent.InternalChildren;
        for (int index = 0; index < children.Count; index++)
            if (ReferenceEquals(children[index], child)) return index;
        return -1;
    }
    private void SetCellStyle(UiElement cell, double width, double height)
    {
        cell.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        cell.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(width));
        cell.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(width));
        cell.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        cell.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        cell.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
    }
    protected override void DisposeCore()
    {
        _editGeneration++; _draftCell = null; _draftText = null; _draftFocusHandoff = null;
        _cellChanged = null; _cellValidating = null;
    }
    internal override void OnDetaching()
    {
        CancelEditCore();
        _draftFocusHandoff = null;
        base.OnDetaching();
    }
    private void ValidateCellIndex(int row, int column)
    {
        if ((uint)row >= (uint)_rows.Count) throw new ArgumentOutOfRangeException(nameof(row));
        if ((uint)column >= (uint)_columns.Count) throw new ArgumentOutOfRangeException(nameof(column));
    }
    private static IReadOnlyList<DataGridColumn> CopyColumns(IEnumerable<DataGridColumn> columns, out double totalWidth)
    {
        ArgumentNullException.ThrowIfNull(columns);
        DataGridColumn[] copy = columns.ToArray();
        if (copy.Length == 0 || copy.Any(column => column is null || column.Header is null))
            throw new ArgumentException("At least one non-null column with a header is required.", nameof(columns));
        totalWidth = 0;
        foreach (DataGridColumn column in copy)
        {
            TextBox.Validate(column.Header);
            if (!double.IsFinite(column.Width) || column.Width <= 0 || !double.IsFinite(totalWidth + column.Width))
                throw new ArgumentException("Column widths and their sum must be positive and finite.", nameof(columns));
            totalWidth += column.Width;
        }
        return Array.AsReadOnly(copy);
    }
    private List<RowState> CopyRows(IEnumerable<IReadOnlyList<string>> rows, int columnCount)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var copy = new List<RowState>();
        foreach (IReadOnlyList<string> row in rows)
        {
            if (row is null || row.Count != columnCount)
                throw new ArgumentException("Each row must contain one cell per column.", nameof(rows));
            var cells = new string[columnCount];
            for (int column = 0; column < columnCount; column++)
            {
                string text = row[column];
                TextBox.Validate(text);
                cells[column] = text;
            }
            if (_nextRowIdentity == long.MaxValue) throw new InvalidOperationException("DataGrid row identity space is exhausted.");
            copy.Add(new RowState(cells, ++_nextRowIdentity) { Index = copy.Count });
        }
        return copy;
    }
}
