using Gubb.Layout;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;
using System.Diagnostics;

namespace Gubb.Controls;

/// <summary>Defines a DataGrid column, its fixed width and its editor kind.</summary>
/// <param name="Header">The single-line header text.</param>
/// <param name="Width">The positive finite width in logical pixels.</param>
/// <remarks>The ordinary constructor creates a text column. Use <see cref="CheckBox(string, double)"/> or
/// <see cref="FixedChoice(string, double, IEnumerable{string})"/> for the other built-in editor kinds. The grid copies
/// these definitions; widths cannot be changed through this record.</remarks>
public sealed record DataGridColumn(string Header, double Width)
{
    internal DataGridColumnEditorKind EditorKind { get; init; }
    internal IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();

    internal int FindChoiceIndex(string value)
    {
        for (int index = 0; index < Choices.Count; index++)
            if (string.Equals(Choices[index], value, StringComparison.Ordinal)) return index;
        return -1;
    }

    internal bool AcceptsValue(string value) => EditorKind switch
    {
        DataGridColumnEditorKind.Text => true,
        DataGridColumnEditorKind.CheckBox => value is "true" or "false",
        DataGridColumnEditorKind.FixedChoice => FindChoiceIndex(value) >= 0,
        _ => false
    };

    /// <summary>Creates a column edited with a two-state checkbox.</summary>
    /// <param name="header">The single-line column header.</param>
    /// <param name="width">The positive finite width in logical pixels.</param>
    /// <remarks>Cell values are the exact strings <c>"true"</c> and <c>"false"</c>.</remarks>
    public static DataGridColumn CheckBox(string header, double width) =>
        new(header, width) { EditorKind = DataGridColumnEditorKind.CheckBox };

    /// <summary>Creates a column edited with a drop-down list of fixed string choices.</summary>
    /// <param name="header">The single-line column header.</param>
    /// <param name="width">The positive finite width in logical pixels.</param>
    /// <param name="choices">Non-empty, unique, single-line captions. Each cell value must match a caption exactly using ordinal comparison.</param>
    /// <exception cref="ArgumentNullException"><paramref name="choices"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The list is empty or contains an empty, duplicate or invalid caption.</exception>
    public static DataGridColumn FixedChoice(string header, double width, IEnumerable<string> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        string[] copy = choices.ToArray();
        if (copy.Length == 0)
            throw new ArgumentException("Fixed-choice columns require at least one caption.", nameof(choices));
        if (copy.Any(string.IsNullOrEmpty))
            throw new ArgumentException("Fixed-choice captions must be non-empty.", nameof(choices));
        if (copy.Distinct(StringComparer.Ordinal).Count() != copy.Length)
            throw new ArgumentException("Fixed-choice columns require non-empty, unique captions.", nameof(choices));
        foreach (string choice in copy) _ = new DropDownOption(choice, choice);
        return new DataGridColumn(header, width)
        {
            EditorKind = DataGridColumnEditorKind.FixedChoice,
            Choices = Array.AsReadOnly(copy)
        };
    }
}

internal enum DataGridColumnEditorKind { Text, CheckBox, FixedChoice }

/// <summary>Describes one cell text change.</summary>
/// <remarks>The row and column are zero-based indices at the time the change is committed.</remarks>
/// <param name="row">The changed row index.</param><param name="column">The changed column index.</param>
/// <param name="oldText">The cell value before the change.</param><param name="newText">The committed cell value.</param>
public sealed class DataGridCellChangedEventArgs(int row, int column, string oldText, string newText) : EventArgs
{
    /// <summary>Gets the changed row index.</summary>
    public int Row { get; } = row;
    /// <summary>Gets the changed column index.</summary>
    public int Column { get; } = column;
    /// <summary>Gets the value before the change.</summary>
    public string OldText { get; } = oldText;
    /// <summary>Gets the value committed by the change.</summary>
    public string NewText { get; } = newText;
}

/// <summary>Allows a cell edit to be rejected synchronously.</summary>
/// <remarks>Calling <see cref="Reject(string)"/> with the first non-blank message rejects the current commit; later calls do not replace that message.</remarks>
/// <param name="row">The edited row index.</param><param name="column">The edited column index.</param>
/// <param name="oldText">The cell value before editing.</param><param name="draftText">The proposed value being validated.</param>
public sealed class DataGridCellValidatingEventArgs(int row, int column, string oldText, string draftText) : EventArgs
{
    private string? _rejectionReason;
    /// <summary>Gets the edited row index.</summary>
    public int Row { get; } = row;
    /// <summary>Gets the edited column index.</summary>
    public int Column { get; } = column;
    /// <summary>Gets the cell value before editing began.</summary>
    public string OldText { get; } = oldText;
    /// <summary>Gets the current draft text being validated.</summary>
    public string DraftText { get; } = draftText;
    internal bool IsRejected => _rejectionReason is not null;
    internal string? RejectionReason => _rejectionReason;
    /// <summary>Rejects the current commit with a message.</summary>
    /// <param name="message">A non-blank validation message. Null, empty or whitespace-only values are ignored.</param>
    public void Reject(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _rejectionReason ??= message;
    }
}

/// <summary>An immutable snapshot of one keyed <see cref="DataGrid"/> row.</summary>
/// <remarks>The key is compared ordinally. The constructor copies and validates the text values, so later changes to the input sequence do not change this snapshot. The grid checks the value count against its columns when applying the row.</remarks>
public sealed class DataGridKeyedRow
{
    private readonly IReadOnlyList<string> _values;

    /// <summary>Copies and validates the key and cell values.</summary>
    /// <param name="key">A non-empty row key.</param>
    /// <param name="values">One single-line value per grid column.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">A cell value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The key is empty or a cell value is not valid single-line text.</exception>
    public DataGridKeyedRow(string key, IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(values);
        if (key.Length == 0) throw new ArgumentException("A DataGrid row key cannot be empty.", nameof(key));
        string[] copy = values.ToArray();
        foreach (string value in copy) TextBox.ValidateSingleLineText(value);
        Key = key;
        _values = Array.AsReadOnly(copy);
    }

    /// <summary>Gets the row key used to match this row during keyed refreshes.</summary>
    public string Key { get; }
    /// <summary>Gets the copied cell values in column order.</summary>
    public IReadOnlyList<string> Values => _values;
}

/// <summary>Describes the selected cell after a <see cref="DataGrid"/> selection change.</summary>
/// <remarks>The values are captured for this notification and do not change when rows later move or are removed.</remarks>
/// <param name="cell">The selected zero-based cell, or <see langword="null"/> when selection was cleared.</param>
/// <param name="rowKey">The selected row's key, or <see langword="null"/> for an unkeyed row or no selection.</param>
public sealed class DataGridSelectionChangedEventArgs((int Row, int Column)? cell, string? rowKey) : EventArgs
{
    /// <summary>Gets the selected zero-based cell, or null when selection was cleared.</summary>
    public (int Row, int Column)? Cell { get; } = cell;
    /// <summary>Gets the selected row key, or null for no selection or an unkeyed row.</summary>
    public string? RowKey { get; } = rowKey;
}

/// <summary>Displays fixed-width columns with one selected cell and at most one edit draft.</summary>
/// <remarks>After attachment, use the grid's public members on its owning UI thread. Input columns and rows are copied;
/// cell values are read through <see cref="GetCellText(int, int)"/>. Realised row controls are managed by the grid rather
/// than exposed as model objects. Text columns accept single-line strings, checkbox columns accept exactly
/// <c>true</c> or <c>false</c>, and fixed-choice columns accept one exact ordinal caption from their copied choice list.</remarks>
public partial class DataGrid : UiElement
{
    internal override string TestingControlKind => "DataGrid";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        bool stateAnswered = false;
        if (element is Control cell && OwnsEditor(cell, out _, out _) &&
            (cell.HasClass("datagrid-cell-selected") || cell.HasClass("datagrid-cell-draft")))
        {
            stateAnswered = true;
            bool draft = cell.HasClass("datagrid-cell-draft");
            contribution.AddState(new FrameworkStateDefaults(FrameworkStyleDefaults.TreeSelectedForeground,
                draft ? FrameworkStyleDefaults.DataGridDraftBackground : FrameworkStyleDefaults.TreeSelectedBackground));
        }
        if (ReferenceEquals(element, _validationLabel) && ReferenceEquals(element.Parent, this))
            contribution.Add(FrameworkStyleDefaults.DataGridValidationForeground);
        if (ReferenceEquals(element, this))
        {
            contribution.Add(FrameworkStyleDefaults.DataGridWidth);
            contribution.Add(FrameworkStyleDefaults.DataGridRowHeight);
            contribution.Add(FrameworkStyleDefaults.DataGridHeaderHeight);
            contribution.Add(FrameworkStyleDefaults.DataGridScrollBarThickness);
            contribution.Add(FrameworkStyleDefaults.DataGridBaselineRowsViewportHeight);
            contribution.Add(FrameworkStyleDefaults.DataGridValidationBandHeight);
        }
        if (element is CellDisplay display && _columns[display.Column].EditorKind == DataGridColumnEditorKind.CheckBox)
        {
            contribution.Discover(StyleProperties.ChoiceFaceColor);
            contribution.Discover(StyleProperties.ChoiceEdgeColor);
            contribution.Discover(StyleProperties.ChoiceFarEdgeColor);
            contribution.Discover(StyleProperties.ChoiceMarkColor);
            contribution.Discover(StyleProperties.ChoiceMarkImage);
            contribution.Discover(StyleProperties.MenuCheckColor);
            contribution.Discover(StyleProperties.ChoiceMarkerSize);
            contribution.Discover(StyleProperties.ChoiceMarkerInset);
            contribution.Discover(StyleProperties.ChoiceMarkerEdge);
            contribution.Discover(StyleProperties.CheckBoxMarkExtent);
            contribution.Discover(StyleProperties.CheckBoxFocusEdge);
            contribution.Discover(StyleProperties.CheckBoxFocusFallbackColor);
            contribution.Add(FrameworkStyleDefaults.CheckBoxCheckedMarkImage);
            contribution.Add(FrameworkStyleDefaults.ChoiceMarkerSize);
            contribution.Add(FrameworkStyleDefaults.ChoiceMarkerInset);
            contribution.Add(FrameworkStyleDefaults.ChoiceMarkerEdge);
            contribution.Add(FrameworkStyleDefaults.CheckBoxMarkExtent);
            contribution.Add(FrameworkStyleDefaults.CheckBoxFocusEdge);
            contribution.Add(FrameworkStyleDefaults.CheckBoxFocusFallbackColor);
        }
        return stateAnswered;
    }

    internal override UiElement? ResolvePublicHitOwner(Control hit) => OwnsInputPart(hit) ? this : null;

    /// <inheritdoc/>
    protected internal override bool OwnsPointerWheelPart(UiElement hit)
    {
        if (hit is Control control && OwnsInputPart(control)) return true;
        if (ReferenceEquals(hit, _header) || ReferenceEquals(hit, _validationLabel)) return true;
        if (hit is Label && ReferenceEquals(hit.Parent, _header)) return true;

        if (ReferenceEquals(hit, _horizontalViewport) || ReferenceEquals(hit, _rowsViewport) ||
            ReferenceEquals(hit, _scrollContent) || ReferenceEquals(hit, _viewportFrame) ||
            ReferenceEquals(hit, _horizontalViewportFrame) || ReferenceEquals(hit, _verticalColumn)) return true;

        if (ReferenceEquals(hit, _headerGutter) || ReferenceEquals(hit, _horizontalBarFrame) ||
            ReferenceEquals(hit, _horizontalBarGutter)) return true;

        if (ReferenceEquals(hit, _rowsContainer) || ReferenceEquals(hit, _leadingRowsSpacer) ||
            ReferenceEquals(hit, _betweenRowsSpacer) || ReferenceEquals(hit, _trailingRowsSpacer)) return true;

        return _rowStatesByElement.TryGetValue(hit, out RowState? row) &&
            ReferenceEquals(row.Element, hit) && ReferenceEquals(hit.Parent, _rowsContainer) && IndexOf(row) >= 0;
    }

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || IsDisposed || _activePointerPress is not null ||
            HasPendingEdit && IsSelectedEditor(target) || _draftCell is { } draft &&
                ReferenceEquals(draft.Row.DraftEditor, target) || !OwnsEditor(target, out int row, out int column) ||
            root.CurrentInputOwner != ControlCoordinator.InputOwner.None || !root.IsPointerOperationOwnerEligible(this, target) ||
            !root.TryCapturePointerOwnerGeometry(target, null, out ControlCoordinator.PointerOwnerGeometry geometry) ||
            geometry.Bounds != bounds || geometry.DrawingBounds != drawingBounds || geometry.Clip != clip) return null;
        RowState rowState = _rows[row];
        return new GridPointerAdmission(this, target, rowState, row, column, rowState.Identity, _rowGeneration,
            rowState.LockGenerations[column], target.AttachmentVersion, root.PrimaryPointerPressSequenceForOwner,
            x, y, hasHostViewport, hostViewport, root.InputRevision,
            root.KeyboardFocusRevision, root.InteractionGeneration,
            root.FocusedControl, root.FocusedControl?.AttachmentVersion ?? 0,
            root.HasKeyboardFocus);
    }

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is GridPointerAdmission capture &&
        ReferenceEquals(target, capture.Target) && ReferenceEquals(capture.Grid, this) &&
        IsCurrentGridPointerAdmission(capture, root);

    private bool IsCurrentGridPointerAdmission(GridPointerAdmission admission, ControlCoordinator root)
    {
        Control target = admission.Target;
        return ReferenceEquals(admission.Grid, this) && !IsDisposed && !target.IsDisposed &&
            target.AttachmentVersion == admission.Attachment && _rowGeneration == admission.RowGeneration &&
            (uint)admission.RowIndex < (uint)_rows.Count && ReferenceEquals(_rows[admission.RowIndex], admission.Row) &&
            admission.Row.Identity == admission.RowIdentity &&
            admission.Row.LockGenerations[admission.Column] == admission.LockGeneration &&
            IsExpectedCellClickTarget(target, admission.RowIdentity, admission.Column, admission.RowGeneration,
                admission.Attachment) && _activePointerPress is null &&
            !(HasPendingEdit && IsSelectedEditor(target)) &&
            !(_draftCell is { } draft && ReferenceEquals(draft.Row.DraftEditor, target)) &&
            root.CurrentInputOwner == ControlCoordinator.InputOwner.None && root.IsPointerOperationOwnerEligible(this, target) &&
            root.InputRevision == admission.InputRevision &&
            root.KeyboardFocusRevision == admission.FocusRevision &&
            root.InteractionGeneration == admission.InteractionGeneration &&
            ReferenceEquals(root.FocusedControl, admission.Focus) &&
            (admission.Focus is null || !admission.Focus.IsDisposed &&
                admission.Focus.AttachmentVersion == admission.FocusAttachment) &&
            root.HasKeyboardFocus == admission.KeyboardFocused;
    }

    internal override bool TryGetOwnedPointerOperationFocusTarget(Control target, object admission,
        ControlCoordinator root, out Control? focusTarget)
    {
        focusTarget = null;
        return false;
    }

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (admission is not GridPointerAdmission capture || !ReferenceEquals(capture.Target, target) ||
            !ReferenceEquals(capture.Grid, this) || x != capture.X || y != capture.Y ||
            hasHostViewport != capture.HasHostViewport || hostViewport != capture.HostViewport ||
            !IsCurrentGridPointerAdmission(capture, root)) return true;
        if (TryBeginGridPointerPress(root, target, x, y, capture.PressSequence, out GridPointerPress? press) &&
            press is not null) token = press;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, ControlCoordinator root)
    {
        if (admission is not GridPointerAdmission capture || token is not GridPointerPress press ||
            !ReferenceEquals(capture.Target, press.Target) || !ReferenceEquals(press.Grid, this) ||
            !ReferenceEquals(_activePointerPress, press) ||
            !root.IsCurrentPhysicalPointerCapture(this, press, press.Target, physicalCapture)) return false;
        press.CaptureRootAdmission(physicalCapture.DisableStamp, physicalCapture.OwnerDisableStamp,
            physicalCapture.FocusRevision, physicalCapture.InputRevision, physicalCapture.InteractionGeneration,
            IsSelectedGridCellFocused(root.FocusedControl as Control, root.HasKeyboardFocus));
        return IsCurrentGridPointerPress(press);
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token, ControlCoordinator root)
    {
        if (token is GridPointerPress press && ReferenceEquals(press.Grid, this)) RetireGridPointerPress(press);
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is GridPointerPress press && ReferenceEquals(press.Grid, this);

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true)
    {
        if (token is not GridPointerPress press || !ReferenceEquals(press.Grid, this) ||
            !IsCurrentGridPointerPress(press) ||
            !root.IsCurrentPhysicalPointerCapture(this, press, press.Target, press.Attachment, press.DisableStamp,
                press.OwnerDisableStamp, press.FocusRevision, press.InputRevision, press.InteractionGeneration)) return false;
        return !requireCurrentGeometry || root.TryCapturePointerOwnerGeometry(press.Target, null, out _);
    }

    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root) =>
        token is GridPointerPress press && ReferenceEquals(press.Grid, this) &&
        IsCurrentGridPointerPress(press) && root.SetActivePathGuarded(press.Target,
            () => IsOwnedPointerOperationCurrent(press, root, requireCurrentGeometry: false));

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is not GridPointerPress press || !ReferenceEquals(press.Grid, this) ||
            !IsOwnedPointerOperationCurrent(token, root, requireCurrentGeometry: false)) return false;
        MarkGridPointerMoved(press, x, y);
        return true;
    }

    internal override void ObserveInputPointerMove(double x, double y)
    {
        if (_gridClickCandidate is { } candidate && IsGridClickCandidateMoved(candidate.Candidate, x, y))
            ClearGridClickCandidate();
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not GridPointerPress press || !ReferenceEquals(press.Grid, this) ||
            !IsOwnedPointerOperationCurrent(token, root, requireCurrentGeometry: false)) return false;
        reservation = press;
        return true;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (token is GridPointerPress press && ReferenceEquals(reservation, press) && ReferenceEquals(press.Grid, this))
            CompleteGridPointerRelease(root, press, x, y);
        return true;
    }

    internal override bool AllowsDescendantTextPointerAutoScroll(Control part) => false;
    private readonly record struct RowStyleReuseCandidate(long Identity, UiElement Element, long Attachment,
        long ChildStructureRevision);
    private sealed record PendingRowStyleReuse(long GridAttachment, long RowGeneration, long KeyedMutationRevision,
        UiElement RowsContainer, long RowsAttachment, long RowsChildStructureRevision);
    private sealed class RowStylePreparationAttempt(PendingRowStyleReuse pending)
    {
        internal readonly PendingRowStyleReuse Pending = pending;
        internal readonly HashSet<UiElement> TouchedRows = new(ReferenceEqualityComparer.Instance);
        internal bool Valid = true;
    }
    private readonly record struct SelectionSnapshot(RowState? Row, int RowIndex, int Column, string? RowKey);
    private readonly record struct RealisedRowRange(int Count, long RowGeneration, double Extent,
        int VisibleFirst, int First, int End, long TabRowIdentity,
        int TabColumn, RowState? PinnedRow);
    private sealed record DraftFocusHandoff(Control Source, long FocusAttachment, long DetachedAttachment, long RowIdentity,
        int Column, long RowGeneration, long EditGeneration, CellDisplay Target, long TargetAttachment,
        string SubmittedText, string CommittedText)
    {
        internal ControlCoordinator.MenuInputState? RootFocusCompletion { get; set; }
    }
    private sealed record PendingDraftFocusPublication(object Receipt, long FocusRevision, long InputRevision,
        long InteractionGeneration);
    private sealed record PendingDraftFocusReceipt(CellDisplay Source, Control Target, RowState Row, int Column,
        long RowIdentity, long LockGeneration, long GridAttachment, long GridDisableRevision,
        long DetachedSourceAttachment, long TargetAttachment);
    private sealed record FocusRevealAdmission(long Attachment, long RowGeneration, long EditGeneration,
        (int Row, int Column)? SelectedCell, long RowIdentity, int Row, int Column);
    private sealed class FocusAdmission(DataGrid grid, Control editor, int row, int column,
        long editorAttachment, long rowGeneration, long rowsChildStructureRevision, long editGeneration,
        bool pendingEditAtAdmission, bool establishFirstCell)
    {
        internal DataGrid Grid { get; } = grid;
        internal Control Editor { get; } = editor;
        internal int Row { get; } = row;
        internal int Column { get; } = column;

        internal bool IsCurrent() => Editor.OwnerThreadId == Grid.OwnerThreadId && Editor.AttachmentVersion == editorAttachment &&
            Grid.EditGeneration == editGeneration && Grid.HasPendingEdit == pendingEditAtAdmission &&
            (!establishFirstCell || Grid.RowCount > 0 && Row == 0 && Column == 0 &&
                ReferenceEquals(Grid.GetFocusCellTarget(0, 0), Editor)) &&
            Grid.IsCurrentFocusCellControl(Editor, Row, Column, rowGeneration, rowsChildStructureRevision) &&
            (ReferenceEquals(Grid.SelectedEditor, Editor) || establishFirstCell && Grid.SelectedEditor is null);

        internal bool EstablishSelection() => !establishFirstCell ||
            Grid.EstablishFirstFocusCell(Editor, editorAttachment, rowGeneration, rowsChildStructureRevision, editGeneration);
    }

    private sealed class FocusRequestAdmission(DataGrid grid, Control? initiallySelectedEditor,
        Control? candidate, long rowGeneration, long rowsChildStructureRevision, long editGeneration,
        bool pendingEdit, FocusAdmission? focusAdmission)
    {
        internal DataGrid Grid { get; } = grid;
        internal Control? Candidate { get; } = candidate;
        internal FocusAdmission? FocusAdmission { get; } = focusAdmission;
        internal bool IsValid => Candidate is null || FocusAdmission is not null;
        internal bool IsCurrent() => Grid.RowGeneration == rowGeneration &&
            Grid.RowsChildStructureRevision == rowsChildStructureRevision && Grid.EditGeneration == editGeneration &&
            ReferenceEquals(Grid.SelectedEditor, initiallySelectedEditor) && Grid.HasPendingEdit == pendingEdit &&
            (FocusAdmission?.IsCurrent() ?? Candidate is null);
        internal bool EstablishSelection() => FocusAdmission?.EstablishSelection() ?? Candidate is null;
    }

    internal sealed record GridClickCandidate(Control Target, long RowIdentity, int Column,
        long RowGeneration, long LockGeneration, long Attachment, long Ticks, double X, double Y);
    internal sealed record GridClickCandidateCapture(GridClickCandidate Candidate,
        ControlCoordinator.DisableRevisionStamp DisableStamp,
        ControlCoordinator.DisableRevisionStamp OwnerDisableStamp, long InputRevision,
        long FocusRevision, long InteractionGeneration, long PressSequence, ControlCoordinator Coordinator);
    private sealed record GridPointerAdmission(DataGrid Grid, Control Target, RowState Row, int RowIndex, int Column,
        long RowIdentity, long RowGeneration, long LockGeneration, long Attachment, long PressSequence,
        double X, double Y, bool HasHostViewport,
        LogicalBounds HostViewport, long InputRevision, long FocusRevision, long InteractionGeneration,
        UiElement? Focus, long FocusAttachment, bool KeyboardFocused);
    internal sealed record GridPointerAction(GridPointerPress Press, bool WasPendingEdit, bool SameSelectedCell,
        long EditGeneration, long RowIdentity, string? DraftText, Control? PendingSource,
        long PendingSourceAttachment, long PendingSourceRowIdentity, int PendingSourceColumn,
        string? PendingSourceCommittedText, object? PendingHandoff)
    {
        internal object? OperationHandoff { get; set; }
    }
    internal sealed class GridPointerPress(DataGrid grid, Control target, int row, int column, long rowIdentity,
        long rowGeneration, long lockGeneration, long attachment, double x, double y,
        long pressSequence, GridClickCandidateCapture? previousClick)
    {
        internal DataGrid Grid { get; } = grid;
        internal Control Target { get; } = target;
        internal int Row { get; } = row;
        internal int Column { get; } = column;
        internal long RowIdentity { get; } = rowIdentity;
        internal long RowGeneration { get; } = rowGeneration;
        internal long LockGeneration { get; } = lockGeneration;
        internal long Attachment { get; } = attachment;
        internal double X { get; } = x;
        internal double Y { get; } = y;
        internal ControlCoordinator.DisableRevisionStamp? DisableStamp { get; private set; }
        internal ControlCoordinator.DisableRevisionStamp OwnerDisableStamp { get; private set; }
        internal long FocusRevision { get; private set; }
        internal long InputRevision { get; private set; }
        internal long InteractionGeneration { get; private set; }
        internal long PressSequence { get; } = pressSequence;
        internal bool HadGridFocus { get; private set; }
        internal GridClickCandidateCapture? PreviousClick { get; } = previousClick;
        internal bool Dragged { get; set; }
        internal void CaptureRootAdmission(ControlCoordinator.DisableRevisionStamp? disableStamp,
            ControlCoordinator.DisableRevisionStamp ownerDisableStamp, long focusRevision, long inputRevision,
            long interactionGeneration, bool hadGridFocus) =>
            (DisableStamp, OwnerDisableStamp, FocusRevision, InputRevision, InteractionGeneration, HadGridFocus) =
            (disableStamp, ownerDisableStamp, focusRevision, inputRevision, interactionGeneration, hadGridFocus);
    }
    internal sealed record ClipboardCellSnapshot(Control Editor, int Row, int Column, long RowIdentity,
        long Attachment, long RowGeneration, long RowsChildStructureRevision, long EditGeneration, string Text);

    private sealed class CellDisplay(DataGrid owner, RowState row, int column) : Control
    {
        private readonly DataGrid _owner = owner;
        private readonly RowState _row = row;
        private readonly int _column = column;
        internal override bool CanDrawFocusOutline => true;
        internal override bool? EnabledSelectorState => IsEnabledForSelector;
        internal override bool CheckedSelectorState => _owner._columns[_column].EditorKind == DataGridColumnEditorKind.CheckBox &&
            Text == "true";
        internal override bool IsCompositeFocusTarget => _owner.IsGridCellControl(this);
        internal override bool IsTabTraversalCandidate => _owner.IsGridCellControl(this);
        internal override UiElement? ResolveFocusedInputOwner() => _owner;
        internal override UiElement? ResolveTabTraversalGroupOwner() => _owner;
        internal RowState Row => _row;
        internal int Column => _column;
        internal string Text
        {
            get => GetPlainTextContent();
            set
            {
                bool checkedStateChanged = _owner._columns[_column].EditorKind == DataGridColumnEditorKind.CheckBox &&
                    (Text == "true") != (value == "true");
                SetPlainTextContent(value);
                if (checkedStateChanged) NotifyChanged(UiChangeKind.State);
            }
        }
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            VerifyOwnerThread();
            DataGridColumn definition = _owner._columns[_column];
            if (definition.EditorKind == DataGridColumnEditorKind.CheckBox)
                return DrawingStyleCapture.CaptureCheckBoxDrawing(this, Text == "true", false, IsFocusVisible,
                    context.SeparateBlockDecoration);

            RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effective)
                ? effective.Value : FrameworkStyleDefaults.Foreground;
            RgbaColor? background = context.SeparateBlockDecoration ? null :
                TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill) ? fill.Value : null;
            TextAlignment alignment = TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> align)
                ? align.Value : TextAlignment.Left;
            if (context.PreparedText is { } prepared) return new PreparedLabelDrawing(prepared, foreground, background, alignment);
            double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> size)
                ? size.Value : FrameworkStyleDefaults.ControlFontSize.Value.Value;
            string? family = TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> font) ? font.Value : null;
            FontWeight weight = TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight)
                ? fontWeight.Value : FontWeight.Normal;
            return new LabelDrawing(Text, family, fontSize, foreground, background, family, alignment, weight,
                Spacing: GetEffectiveTextSpacing(fontSize));
        }

        internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
        {
            VerifyOwnerThread();
            return mode == WhiteSpaceMode.Normal;
        }

        internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
        {
            VerifyOwnerThread();
            if (_owner._columns[_column].EditorKind == DataGridColumnEditorKind.CheckBox)
            {
                double markerSize = TryGetEffectiveStyle(StyleProperties.ChoiceMarkerSize, out EffectiveStyle<double> marker)
                    ? marker.Value : FrameworkStyleDefaults.ChoiceMarkerSizeValue;
                return new ContentMeasurement(markerSize, markerSize, markerSize);
            }
            string text = Text;
            double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> size)
                ? size.Value : FrameworkStyleDefaults.ControlFontSize.Value.Value;
            string? family = TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> font) ? font.Value : null;
            FontWeight weight = TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight)
                ? fontWeight.Value : FontWeight.Normal;
            TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
            if (context.PrepareTextBox is { } prepareTextBox)
            {
                TextEditorGeometry geometry = prepareTextBox(text, family, fontSize, isPassword: false, weight: weight, spacing: spacing);
                PreparedTextLayout literal = ToPreparedTextLayout(geometry, availableWidth, fixedContentHeight: null);
                return new ContentMeasurement(geometry.ContentWidth, geometry.ContentWidth,
                    Math.Max(literal.Height, _owner.LayoutMetrics.RowHeight), literal);
            }
            TextContentMeasurer measure = context.MeasureText
                ?? throw new NotSupportedException("DataGrid cell sizing requires a text measurement provider.");
            TextContentMetrics metrics = measure(text, family, fontSize, wrap: true, weight, spacing: spacing);
            PreparedTextLayout? prepared = PrepareLayoutContent(context, availableWidth, fixedContentHeight: null);
            return new ContentMeasurement(metrics.MinContentWidth, metrics.MaxContentWidth,
                Math.Max(prepared?.Height ?? metrics.LineHeight, _owner.LayoutMetrics.RowHeight), prepared);
        }

        internal override PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth,
            double? fixedContentHeight)
        {
            VerifyOwnerThread();
            if (_owner._columns[_column].EditorKind == DataGridColumnEditorKind.CheckBox) return null;
            if (context.PrepareText is null && context.PrepareTextBox is null) return null;
            double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> size)
                ? size.Value : FrameworkStyleDefaults.ControlFontSize.Value.Value;
            string? family = TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> font) ? font.Value : null;
            FontWeight weight = TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> fontWeight)
                ? fontWeight.Value : FontWeight.Normal;
            TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
            if (context.PrepareTextBox is { } prepareTextBox)
            {
                TextEditorGeometry geometry = prepareTextBox(Text, family, fontSize, isPassword: false,
                    weight: weight, spacing: spacing);
                return ToPreparedTextLayout(geometry, availableWidth, fixedContentHeight);
            }
            string text = Text;
            return context.PrepareText!(text, family, fontSize, availableWidth, weight, spacing);
        }

        private static PreparedTextLayout ToPreparedTextLayout(TextEditorGeometry geometry, double availableWidth,
            double? fixedContentHeight)
        {
            if (geometry.Lines.Count != 1)
                throw new InvalidOperationException("Single-line DataGrid text preparation returned an invalid line count.");
            TextEditorLineGeometry line = geometry.Lines[0];
            double verticalOffset = fixedContentHeight is double height
                ? ContentBaseline.TextBoxLinePlacement(height, 0, geometry.VisualLineHeight).VerticalOffset
                : 0;
            return new PreparedTextLayout(geometry.FontSize, availableWidth, geometry.LineHeight,
                [new PreparedTextLine(line.Baseline - verticalOffset, line.Glyphs, geometry.LineHeight)]);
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
        internal string? Key;
        internal int Index;
        internal readonly bool[] ReadOnly = new bool[values.Length];
        internal readonly long[] LockGenerations = new long[values.Length];
        internal object? BoundItem;
        internal UiElement? Element;
        internal CellDisplay[] Displays = [];
        internal Control? DraftEditor;
        internal int DraftColumn = -1;
    }

    private readonly record struct RowValueUpdate(RowState Row, string[] Values, string[] PreviousValues);

    private sealed record IdleTabTraversalCapture(Control? EffectiveCell);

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
    private sealed record PendingCellReveal(RowState Row, int Column);
    private PendingCellReveal? _pendingCellReveal;
    private List<RowState> _rows;
    private Dictionary<string, RowState> _rowsByKey = new(StringComparer.Ordinal);
    private bool _keyedRowsActive;
    private readonly HashSet<RowState> _realisedRows = [];
    private (RowState Row, int Column)? _selected;
    private (RowState Row, int Column)? _draftCell;
    private string? _draftText;
    private long _editGeneration;
    private long _rowGeneration;
    private long _keyedMutationRevision;
    private long _nextRowIdentity;
    private DraftFocusHandoff? _draftFocusHandoff;
    private PendingDraftFocusReceipt? _pendingDraftFocusReceipt;
    private PendingDraftFocusPublication? _pendingDraftFocusPublication;
    private GridPointerPress? _activePointerPress;
    private GridClickCandidateCapture? _gridClickCandidate;
    private GridClickCandidateCapture? _clickCandidateForPress;
    private long _clickCandidateForPressSequence;
    private DraftFocusHandoff? _completedDraftFocusHandoff;
    private bool _pointerFocusHandoff;
    private ControlCoordinator? _inputCoordinator;
    private long _inputCoordinatorAttachment;
    private bool _validating;
    private Label _validationLabel = null!;
    private EventHandler<DataGridCellChangedEventArgs>? _cellChanged;
    private EventHandler<DataGridCellValidatingEventArgs>? _cellValidating;
    private EventHandler<DataGridSelectionChangedEventArgs>? _selectionChanged;
    private bool _commitOnCellClick;

    internal override void BindInputCoordinator(ControlCoordinator root)
    {
        if (ReferenceEquals(_inputCoordinator, root) && _inputCoordinatorAttachment == AttachmentVersion) return;
        if (_inputCoordinator is not null)
            throw new InvalidOperationException("The DataGrid is already bound to another control coordinator.");
        _inputCoordinator = root;
        _inputCoordinatorAttachment = AttachmentVersion;
    }

    internal override void UnbindInputCoordinator(ControlCoordinator root, long attachmentVersion)
    {
        if (!ReferenceEquals(_inputCoordinator, root) || _inputCoordinatorAttachment != attachmentVersion) return;
        _inputCoordinator = null;
        _inputCoordinatorAttachment = 0;
        _draftFocusHandoff = null;
        _pendingDraftFocusPublication = null;
    }

    private void TrackPendingFocusRepair(object operation, Control source, long sourceAttachment)
    {
        if (_inputCoordinator is { } root && ReferenceEquals(root.FocusedControl, source) &&
            root.FocusedAttachmentVersion == sourceAttachment)
            root.CapturePendingFocusRepair(this, operation, source, sourceAttachment, supersedeCurrent: true);
    }
    private DataGridLayoutMetrics _metrics;
    private DataGridLayoutMetrics? _preparedLayoutMetrics;
    private DataGridLayoutMetrics LayoutMetrics => _preparedLayoutMetrics ?? _metrics;
    private bool _layoutMetricsAllocationCurrent = true;
    private bool _allocatedHeightExplicit;
    private PendingRowStyleReuse? _pendingRowStyleReuse;
    private RowStylePreparationAttempt? _activeRowStylePreparation;
    private IReadOnlyList<StyleResolver.StructuralReuseCandidate> _preparedRowStyleReuseCandidates =
        Array.Empty<StyleResolver.StructuralReuseCandidate>();
    private bool _preparedMetricStyleRegionRequired;
    private bool _preparedRowStyleReuseEligible;

    /// <summary>Creates a grid from column definitions and row values.</summary>
    /// <param name="columns">At least one column with a valid single-line header and positive finite width.</param>
    /// <param name="rows">Rows containing exactly one valid single-line value per column.</param>
    /// <exception cref="ArgumentNullException"><paramref name="columns"/> or <paramref name="rows"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">A cell value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A column or row is invalid, a row has the wrong number of cells, or widths are not positive finite values with a finite sum.</exception>
    public DataGrid(IEnumerable<DataGridColumn> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        _metrics = DataGridLayoutMetrics.Capture();
        _leadingRowsSpacer = CreateRowsSpacer();
        _betweenRowsSpacer = CreateRowsSpacer();
        _trailingRowsSpacer = CreateRowsSpacer();
        InitialiseLayoutParts();
        _columns = CopyColumns(columns, out double contentWidth);
        _contentWidth = contentWidth;
        _rows = CopyRows(rows, _columns);
        _rowsContainer = BuildRows();
        RefreshTabStops();
        _validationLabel = new Label { IsTabStop = false, Text = string.Empty };
        _validationLabel.AddClass("datagrid-validation");
        _validationLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        _validationLabel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(0));
        _validationLabel.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        Tag = "div";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        InitialiseLayout(BuildHeader(), _rowsContainer);
        AddChild(_validationLabel);
    }

    /// <summary>Initialises a derived grid from the complete model supplied by a compiled control factory.</summary>
    /// <param name="construction">The compiled grid's columns and rows.</param>
    /// <remarks>Use the public constructor for a grid created directly by application code.</remarks>
    protected DataGrid(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<DataGridCompiledModel>().Columns,
            construction.GetData<DataGridCompiledModel>().Rows.Select(row => (IReadOnlyList<string>)row)) { }

    /// <summary>Gets the number of rows in the grid.</summary>
    public int RowCount
    {
        get { VerifyOwnerThread(); return _rows.Count; }
    }
    /// <summary>Gets the selected zero-based row and column, or <see langword="null"/> when there is no selection.</summary>
    public (int Row, int Column)? SelectedCell
    {
        get { VerifyOwnerThread(); return _selected is { } selected ? (IndexOf(selected.Row), selected.Column) : null; }
    }
    /// <summary>Gets the selected row key, or <see langword="null"/> when there is no selection or the selected row is unkeyed.</summary>
    public string? SelectedRowKey
    {
        get { VerifyOwnerThread(); return _selected?.Row.Key; }
    }
    internal UiElement RowsContainerForStyleResolution => _rowsContainer;

    private bool IsRowsRealisationNotification(UiNode origin, UiChangeKind kind, out UiElement? touchedRow)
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

    internal override void ObserveLayoutPreparationChange(UiNode origin, UiChangeKind kind,
        bool classifiedReentry, bool rootAllowsPendingReuse)
    {
        if (_allocatedLayoutPreparationActive &&
            (classifiedReentry || !IsOwnedLayoutNode(origin)))
            _allocatedLayoutPreparationValid = false;

        if (_activeRowStylePreparation is { } active)
        {
            if (classifiedReentry || !IsRowsRealisationNotification(origin, kind, out UiElement? touchedRow))
                active.Valid = false;
            else if (touchedRow is not null)
                active.TouchedRows.Add(touchedRow);
            return;
        }

        _preparedRowStyleReuseEligible = false;
        _preparedRowStyleReuseCandidates = Array.Empty<StyleResolver.StructuralReuseCandidate>();
        _pendingRowStyleReuse = null;
        if (classifiedReentry || !rootAllowsPendingReuse || origin is not ScrollViewport viewport ||
            kind != UiChangeKind.Layout || !ReferenceEquals(viewport, _rowsViewport) || !CanCaptureRowStyleReuse())
            return;

        _pendingRowStyleReuse = CapturePendingRowStyleReuse();
    }

    private bool IsOwnedLayoutNode(UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, this)) return true;
        return false;
    }

    private bool CanCaptureRowStyleReuse() => !IsDisposed && !HasPendingEdit && _draftFocusHandoff is null && !HasDetachingNodeInSubtree() &&
        _rowsContainer is { IsDisposed: false, IsDetaching: false } &&
        _rowsViewport is { IsDisposed: false, IsDetaching: false } &&
        ReferenceEquals(_rowsContainer.Parent, _rowsViewport) &&
        _rowsContainer.OwnerThreadId == OwnerThreadId && _rowsViewport.OwnerThreadId == OwnerThreadId;

    private PendingRowStyleReuse CapturePendingRowStyleReuse() => new(AttachmentVersion, _rowGeneration,
        _keyedMutationRevision, _rowsContainer, _rowsContainer.AttachmentVersion, _rowsContainer.ChildStructureRevision);

    private bool IsPendingRowStyleReuseCurrent(PendingRowStyleReuse pending) => CanCaptureRowStyleReuse() &&
        AttachmentVersion == pending.GridAttachment && _rowGeneration == pending.RowGeneration &&
        _keyedMutationRevision == pending.KeyedMutationRevision && ReferenceEquals(_rowsContainer, pending.RowsContainer) &&
        _rowsContainer.AttachmentVersion == pending.RowsAttachment &&
        _rowsContainer.ChildStructureRevision == pending.RowsChildStructureRevision;

    private bool IsRowStylePreparationOwnerCurrent(PendingRowStyleReuse pending) => CanCaptureRowStyleReuse() &&
        AttachmentVersion == pending.GridAttachment && _rowGeneration == pending.RowGeneration &&
        _keyedMutationRevision == pending.KeyedMutationRevision && ReferenceEquals(_rowsContainer, pending.RowsContainer) &&
        _rowsContainer.AttachmentVersion == pending.RowsAttachment &&
        ReferenceEquals(_rowsContainer.Parent, _rowsViewport);
    /// <summary>Gets whether a cell has an uncommitted edit draft.</summary>
    public bool HasPendingEdit
    {
        get { VerifyOwnerThread(); return _draftCell is not null; }
    }
    internal double ValidationStatusHeight => string.IsNullOrEmpty(_validationLabel.Text) ? 0 : LayoutMetrics.ValidationBandHeight;
    internal long RowGeneration => _rowGeneration;
    /// <summary>Gets or sets whether clicking another cell attempts to commit the current draft first.</summary>
    /// <remarks>Defaults to false, which discards the draft and selects the clicked cell. If true, clicking another cell first attempts validation and commit; the click is still blocked when that attempt returns false. A validation handler can cancel the draft or make its cell read-only, so a failed attempt does not always leave a draft.</remarks>
    public bool CommitOnCellClick
    {
        get { VerifyOwnerThread(); return _commitOnCellClick; }
        set { VerifyOwnerThread(); _commitOnCellClick = value; }
    }

    internal void VerifyCompiledModel(DataGridCompiledModel model)
    {
        if (_columns.Count != model.Columns.Length || _columns.Where((column, index) =>
                column.Header != model.Columns[index].Header || column.Width != model.Columns[index].Width ||
                column.EditorKind != model.Columns[index].EditorKind ||
                !column.Choices.SequenceEqual(model.Columns[index].Choices, StringComparer.Ordinal)).Any() ||
            _rows.Count != model.Rows.Length || _rows.Where((row, i) => !row.Values.SequenceEqual(model.Rows[i], StringComparer.Ordinal)).Any())
            throw new InvalidDataException("The DataGrid factory must supply the complete compiled tuple.");
    }

    /// <summary>Raised synchronously after <see cref="SetCellText(int, int, string)"/> changes a value or a draft commits a different value.</summary>
    /// <remarks>For a bound edit the event reports the formatted text read back from the model. Assigning the existing display text does not raise this event. A keyed snapshot can refresh values without raising it.</remarks>
    public event EventHandler<DataGridCellChangedEventArgs>? CellChanged
    {
        add { VerifyOwnerThread(); _cellChanged += value; }
        remove { VerifyOwnerThread(); _cellChanged -= value; }
    }
    /// <summary>Raised synchronously before a draft is committed.</summary>
    /// <remarks>A handler can call <see cref="DataGridCellValidatingEventArgs.Reject(string)"/> to keep the draft and prevent the cell value changing.</remarks>
    public event EventHandler<DataGridCellValidatingEventArgs>? CellValidating
    {
        add { VerifyOwnerThread(); _cellValidating += value; }
        remove { VerifyOwnerThread(); _cellValidating -= value; }
    }

    /// <summary>Raised when the selected row identity, cell or current row index changes.</summary>
    /// <remarks>The event arguments capture the current cell and key; they remain unchanged if the rows later move.</remarks>
    public event EventHandler<DataGridSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="CellChanged"/>.</summary>
    /// <param name="args">The committed cell change.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnCellChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnCellChanged(DataGridCellChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _cellChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="CellValidating"/>.</summary>
    /// <param name="args">The cell draft that is about to be committed.</param>
    /// <remarks>Override to add validation; call <c>base.OnCellValidating(args)</c> to deliver the public event and allow handlers to reject the commit.</remarks>
    protected virtual void OnCellValidating(DataGridCellValidatingEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _cellValidating?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="SelectionChanged"/>.</summary>
    /// <param name="args">The selection after the change.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnSelectionChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnSelectionChanged(DataGridSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Selects a keyed cell without moving focus or scrolling the grid.</summary>
    /// <param name="rowKey">The row key, compared with ordinal string comparison.</param>
    /// <param name="column">The zero-based column index.</param>
    /// <returns>False when the key is missing, keyed mode is inactive, or a pending edit prevents the change.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rowKey"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="rowKey"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="column"/> is outside the column range.</exception>
    public bool TrySelectCell(string rowKey, int column)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(rowKey);
        if (rowKey.Length == 0) throw new ArgumentException("A DataGrid row key cannot be empty.", nameof(rowKey));
        if ((uint)column >= (uint)_columns.Count) throw new ArgumentOutOfRangeException(nameof(column));
        if (!_keyedRowsActive || !_rowsByKey.TryGetValue(rowKey, out RowState? row)) return false;
        return TrySelectRow(row, column);
    }

    private bool TrySelectRow(RowState row, int column)
    {
        if (_selected is { } current && ReferenceEquals(current.Row, row) && current.Column == column) return true;
        if (_draftCell is not null) return false;
        SelectionSnapshot previous = CaptureSelection();
        _keyedMutationRevision++;
        _selected = (row, column);
        long revision = _keyedMutationRevision;
        RefreshTabStops(revision);
        if (_keyedMutationRevision == revision) RaiseSelectionChangedIfNeeded(previous);
        return true;
    }

    /// <summary>Requests that a keyed cell be brought into this grid's viewports without changing selection or focus.</summary>
    /// <param name="rowKey">The non-empty key of the row to reveal, compared using ordinal equality.</param>
    /// <param name="column">The zero-based column index.</param>
    /// <returns><see langword="true"/> if the grid accepted the request for a subsequent layout.
    /// Returns <see langword="false"/> if the grid has no keyed rows or the key is absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rowKey"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="rowKey"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="column"/> is not a column index in this grid.</exception>
    public bool TryRevealCell(string rowKey, int column)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(rowKey);

        if (rowKey.Length == 0)
            throw new ArgumentException("A DataGrid row key cannot be empty.", nameof(rowKey));

        if ((uint)column >= (uint)_columns.Count)
            throw new ArgumentOutOfRangeException(nameof(column));

        if (!_keyedRowsActive || !_rowsByKey.TryGetValue(rowKey, out RowState? row))
            return false;

        _pendingCellReveal = new(row, column);
        NotifyChanged(UiChangeKind.Layout);
        return true;
    }

    internal override bool ParticipatesInPendingInputProcessing => true;

    internal override void RevealPendingInputTarget(ControlCoordinator root)
    {
        PendingCellReveal? request = _pendingCellReveal;
        if (request is null || IsDisposed || !_keyedRowsActive)
            return;

        int rowIndex = IndexOf(request.Row);
        if (rowIndex < 0)
        {
            if (ReferenceEquals(_pendingCellReveal, request))
                _pendingCellReveal = null;

            return;
        }

        if (!ControlCoordinator.IsVisible(this))
            return;

        if (!root.IsInputFocusOwnerEligible(this) ||
            !root.HasInputHostViewport ||
            (uint)request.Column >= (uint)_columns.Count)
        {
            return;
        }
        if (root.SettledBlockLayout is not { } layout) return;

        if (!root.TryGetCompletedInputScrollState(layout,
                _rowsViewport, out bool rowsAreViewport, out LayoutBox rowsBox,
                out _, out var rowsState) ||
            !rowsAreViewport)
        {
            return;
        }

        if (!root.TryGetCompletedInputScrollState(layout,
                _horizontalViewport, out bool horizontalIsViewport, out LayoutBox horizontalBox,
                out _, out var horizontalState) ||
            !horizontalIsViewport)
        {
            return;
        }

        if (rowsState.Height <= 0 || rowsState.Width <= 0 ||
            horizontalState.Height <= 0 || horizontalState.Width <= 0)
        {
            return;
        }

        if (!TryGetVisibleScrollRange(root, _rowsViewport, rowsBox.ContentBox, rowsState.OffsetY,
                vertical: true, out double visibleRowStart, out double visibleRowEnd) ||
            !TryGetVisibleScrollRange(root, _horizontalViewport, horizontalBox.ContentBox, horizontalState.OffsetX,
                vertical: false, out double visibleColumnStart, out double visibleColumnEnd))
        {
            return;
        }

        double rowTop = rowIndex * LayoutMetrics.RowHeight;
        double rowBottom = rowTop + LayoutMetrics.RowHeight;
        double nextRowOffset = RevealOffset(
            rowTop, rowBottom, rowsState.OffsetY, visibleRowStart, visibleRowEnd,
            rowsState.Height, rowsState.ExtentY);

        double columnLeft = 0;
        for (int column = 0; column < request.Column; column++)
            columnLeft += _columns[column].Width;

        double columnRight = columnLeft + _columns[request.Column].Width;
        double nextColumnOffset = RevealOffset(
            columnLeft, columnRight, horizontalState.OffsetX, visibleColumnStart, visibleColumnEnd,
            horizontalState.Width, horizontalState.ExtentX);

        if (nextRowOffset != rowsState.OffsetY)
        {
            _rowsViewport.ScrollTo(nextRowOffset);
            return;
        }

        if (nextColumnOffset != horizontalState.OffsetX)
        {
            _horizontalViewport.ScrollTo(nextColumnOffset, horizontalState.OffsetY);
            return;
        }

        if (ReferenceEquals(_pendingCellReveal, request))
            _pendingCellReveal = null;
    }

    private static bool TryGetVisibleScrollRange(ControlCoordinator root, UiElement viewport,
        LogicalBounds contentBounds, double currentOffset, bool vertical,
        out double visibleStart, out double visibleEnd)
    {
        visibleStart = visibleEnd = 0;
        if (!root.TryGetDisplayPlacement(viewport, out _, out LogicalBounds displayClip,
                completedLayoutOnly: true))
            return false;

        if (!root.TryGetSourceBoundsForOwner(viewport, displayClip, out LogicalBounds sourceClip))
            return false;

        LogicalBounds visibleContent = contentBounds.Intersect(sourceClip);
        if (visibleContent.Width <= 0 || visibleContent.Height <= 0)
            return false;

        double contentStart = vertical ? contentBounds.Y : contentBounds.X;
        double visibleContentStart = vertical ? visibleContent.Y : visibleContent.X;
        double visibleContentEnd = vertical ? visibleContent.Bottom : visibleContent.Right;
        double localStart = visibleContentStart - contentStart;
        double localEnd = visibleContentEnd - contentStart;
        if (!double.IsFinite(localStart) || !double.IsFinite(localEnd) || localEnd <= localStart)
            return false;

        visibleStart = currentOffset + localStart;
        visibleEnd = currentOffset + localEnd;
        return double.IsFinite(visibleStart) && double.IsFinite(visibleEnd);
    }

    private static double RevealOffset(
        double itemStart, double itemEnd, double currentOffset,
        double visibleStart, double visibleEnd, double viewportLength, double contentLength)
    {
        double maximumOffset = Math.Max(0, contentLength - viewportLength);
        double visibleLength = visibleEnd - visibleStart;
        double itemLength = itemEnd - itemStart;

        if (itemStart >= visibleStart && itemEnd <= visibleEnd)
            return currentOffset;

        double nextOffset;
        if (visibleLength < viewportLength && itemLength > visibleLength)
        {
            if (itemStart <= visibleStart && itemEnd >= visibleEnd)
                return currentOffset;

            if (itemStart >= visibleStart)
                nextOffset = currentOffset + itemStart - visibleStart;
            else
                nextOffset = currentOffset + itemEnd - visibleEnd;
        }
        else if (itemLength > viewportLength)
        {
            if (currentOffset < itemStart)
                nextOffset = itemStart;
            else if (currentOffset >= itemEnd)
                nextOffset = itemEnd - viewportLength;
            else
                nextOffset = currentOffset;
        }
        else if (itemStart < visibleStart)
        {
            nextOffset = currentOffset + itemStart - visibleStart;
        }
        else
        {
            nextOffset = currentOffset + itemEnd - visibleEnd;
        }

        return Math.Clamp(nextOffset, 0, maximumOffset);
    }

    /// <summary>Clears selection without moving focus or scrolling the grid.</summary>
    /// <returns>False when a pending edit prevents clearing selection.</returns>
    public bool TryClearSelection()
    {
        VerifyOwnerThread();
        if (_selected is null) return true;
        if (_draftCell is not null) return false;
        SelectionSnapshot previous = CaptureSelection();
        _keyedMutationRevision++;
        _selected = null;
        long selectionRevision = _keyedMutationRevision;
        RefreshTabStops(selectionRevision);
        if (_keyedMutationRevision == selectionRevision) RaiseSelectionChangedIfNeeded(previous);
        return true;
    }

    private SelectionSnapshot CaptureSelection()
    {
        if (_selected is not { } selected) return new(null, -1, -1, null);
        int row = IndexOf(selected.Row);
        return row < 0 ? new(null, -1, -1, null) :
            new(selected.Row, row, selected.Column, selected.Row.Key);
    }

    private bool RaiseSelectionChangedIfNeeded(SelectionSnapshot previous)
    {
        SelectionSnapshot current = CaptureSelection();
        if (ReferenceEquals(previous.Row, current.Row) && previous.RowIndex == current.RowIndex &&
            previous.Column == current.Column && StringComparer.Ordinal.Equals(previous.RowKey, current.RowKey)) return true;
        long revision = _keyedMutationRevision;
        var args = new DataGridSelectionChangedEventArgs(current.Row is null ? null : (current.RowIndex, current.Column), current.RowKey);
        OnSelectionChanged(args);
        return _keyedMutationRevision == revision;
    }

    /// <summary>Gets the committed value of a cell.</summary>
    /// <param name="row">The zero-based row index.</param><param name="column">The zero-based column index.</param>
    /// <exception cref="ArgumentOutOfRangeException">Either index is outside its current range.</exception>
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
    /// <summary>Sets an unbound cell's committed value directly.</summary>
    /// <remarks>If the assigned value differs from the committed value, any draft for that cell is cancelled first and <see cref="CellChanged"/> is raised. Assigning the committed value leaves a draft intact and raises no event.</remarks>
    /// <param name="row">The zero-based row index.</param><param name="column">The zero-based column index.</param>
    /// <param name="text">A valid single-line cell value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Either index is outside its current range.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> is not valid single-line text or is not accepted by the column's editor kind.</exception>
    /// <exception cref="InvalidOperationException">A row items binding owns the grid's rows.</exception>
    public void SetCellText(int row, int column, string text)
    {
        VerifyOwnerThread();
        ThrowIfRowsAreBound(nameof(SetCellText));
        ValidateCellIndex(row, column);
        ValidateCellValue(_columns[column], text, nameof(text));
        RowState state = _rows[row];
        string old = state.Values[column];
        if (string.Equals(old, text, StringComparison.Ordinal)) return;
        if (_draftCell is { } draft && ReferenceEquals(draft.Row, state) && draft.Column == column)
            CancelEditCore();
        _keyedMutationRevision++;
        state.Values[column] = text;
        if ((uint)column < (uint)state.Displays.Length) state.Displays[column].Text = text;
        OnCellChanged(new DataGridCellChangedEventArgs(row, column, old, text));
    }
    /// <summary>Replaces the unbound grid's rows with copied, unkeyed values.</summary>
    /// <remarks>This clears selection, cancels any draft and exits keyed mode. The replacement is validated before it is applied.</remarks>
    /// <param name="rows">Rows containing exactly one valid single-line value per column.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">A cell value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A row is null, has the wrong number of cells, or contains a value not accepted by its column.</exception>
    /// <exception cref="InvalidOperationException">A row items binding owns the grid's rows.</exception>
    public void SetRows(IEnumerable<IReadOnlyList<string>> rows)
    {
        VerifyOwnerThread();
        ThrowIfRowsAreBound(nameof(SetRows));
        SelectionSnapshot previousSelection = CaptureSelection();
        List<RowState> replacement = CopyRows(rows, _columns);
        _pendingDraftFocusReceipt = null;
        _draftFocusHandoff = null;
        RemoveRowsSpacer(_leadingRowsSpacer);
        RemoveRowsSpacer(_betweenRowsSpacer);
        RemoveRowsSpacer(_trailingRowsSpacer);
        UiElement replacementContainer = BuildRows(), oldContainer = _rowsContainer;
        _keyedMutationRevision++;
        _rows = replacement;
        _rowsByKey = new Dictionary<string, RowState>(StringComparer.Ordinal);
        _keyedRowsActive = false;
        _pendingCellReveal = null;
        _realisedRows.Clear();
        _rowStatesByElement.Clear();
        _selected = _draftCell = null;
        _draftText = null;
        _editGeneration++;
        _rowsContainer = replacementContainer;
        _rowGeneration++;
        long selectionRevision = _keyedMutationRevision;
        RefreshTabStops();
        ReplaceRows(oldContainer, replacementContainer);
        oldContainer.Dispose();
        SetValidationMessage(string.Empty);
        UpdateRealisedRows();
        if (_keyedMutationRevision == selectionRevision) RaiseSelectionChangedIfNeeded(previousSelection);
    }
    /// <summary>Appends a copied row to an unbound, unkeyed grid.</summary>
    /// <param name="values">Exactly one valid single-line value per column.</param>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">A cell value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The row has the wrong number of cells or contains a value not accepted by its column.</exception>
    /// <exception cref="InvalidOperationException">A row items binding owns the grid's rows, or the grid is in keyed mode.</exception>
    public void AddRow(IReadOnlyList<string> values)
    {
        VerifyOwnerThread();
        ThrowIfRowsAreBound(nameof(AddRow));
        if (_keyedRowsActive)
            throw new InvalidOperationException("Use AddRow(key, values) when the DataGrid is keyed.");
        List<RowState> addition = CopyRows([values], _columns);
        if (_keyedRowsActive)
            throw new InvalidOperationException("Use AddRow(key, values) when the DataGrid is keyed.");
        RowState state = addition[0]; state.Index = _rows.Count;
        _keyedMutationRevision++;
        _rows.Add(state);
        UpdateRealisedRows();
        for (int column = 0; column < _columns.Count; column++)
            ApplyCellState(state, column, _selected is null && _rows.Count == 1 && column == 0);
    }

    /// <summary>Adds a row to an unbound keyed grid, or enters keyed mode when the grid is empty.</summary>
    /// <param name="key">A non-empty key unique within the grid under ordinal comparison.</param>
    /// <param name="values">Exactly one valid single-line value per column.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">A cell value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The key is empty or already exists, or a row value is not accepted by its column.</exception>
    /// <exception cref="InvalidOperationException">A row items binding owns the grid's rows, or the grid is non-empty and unkeyed; apply a keyed snapshot before adding keyed rows.</exception>
    public void AddRow(string key, IReadOnlyList<string> values)
    {
        VerifyOwnerThread();
        ThrowIfRowsAreBound(nameof(AddRow));
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(values);
        if (key.Length == 0) throw new ArgumentException("A DataGrid row key cannot be empty.", nameof(key));
        if (!_keyedRowsActive && _rows.Count != 0)
            throw new InvalidOperationException("Apply a keyed snapshot before adding keyed rows to a non-empty DataGrid.");
        if (_rowsByKey.ContainsKey(key)) throw new ArgumentException("A DataGrid row key must be unique.", nameof(key));
        long mutationRevision = _keyedMutationRevision;
        long editGeneration = _editGeneration;
        long attachment = AttachmentVersion;
        UiElement rowsContainer = _rowsContainer;
        List<RowState> addition = CopyRows([values], _columns);
        if (IsDisposed || _keyedMutationRevision != mutationRevision || _editGeneration != editGeneration ||
            AttachmentVersion != attachment || !ReferenceEquals(_rowsContainer, rowsContainer))
            throw new InvalidOperationException("The DataGrid changed while keyed row values were being read.");
        if (!_keyedRowsActive && _rows.Count != 0)
            throw new InvalidOperationException("Apply a keyed snapshot before adding keyed rows to a non-empty DataGrid.");
        if (_rowsByKey.ContainsKey(key)) throw new ArgumentException("A DataGrid row key must be unique.", nameof(key));
        RowState state = addition[0];
        state.Key = key;
        state.Index = _rows.Count;
        _keyedMutationRevision++;
        _keyedRowsActive = true;
        _rowsByKey.Add(key, state);
        _rows.Add(state);
        UpdateRealisedRows();
        for (int column = 0; column < _columns.Count; column++)
            ApplyCellState(state, column, _selected is null && _rows.Count == 1 && column == 0);
    }

    /// <summary>Refreshes an unbound grid's rows by ordinal key, retaining surviving row and editor identities.</summary>
    /// <param name="snapshot">The incoming keyed rows. The grid copies and validates this sequence before applying it.</param>
    /// <returns><see langword="false"/> when the snapshot conflicts with a pending edit or the source becomes stale during enumeration; otherwise <see langword="true"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">A cell value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The snapshot contains null rows, duplicate keys, the wrong cell count, or a value not accepted by its column.</exception>
    /// <exception cref="InvalidOperationException">A row items binding owns the grid's rows.</exception>
    public bool TrySetKeyedRows(IEnumerable<DataGridKeyedRow> snapshot)
    {
        VerifyOwnerThread();
        ThrowIfRowsAreBound(nameof(TrySetKeyedRows));
        ArgumentNullException.ThrowIfNull(snapshot);

        long mutationRevision = _keyedMutationRevision;
        long editGeneration = _editGeneration;
        long attachment = AttachmentVersion;
        UiElement rowsContainer = _rowsContainer;

        List<DataGridKeyedRow> incoming = [];
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (DataGridKeyedRow? row in snapshot)
        {
            if (row is null) throw new ArgumentException("A keyed snapshot cannot contain a null row.", nameof(snapshot));
            if (!seenKeys.Add(row.Key)) throw new ArgumentException("A keyed snapshot cannot contain duplicate row keys.", nameof(snapshot));
            if (row.Values.Count != _columns.Count)
                throw new ArgumentException("Each keyed row must contain one cell per column.", nameof(snapshot));
            for (int column = 0; column < row.Values.Count; column++) ValidateCellValue(_columns[column], row.Values[column], nameof(snapshot));
            incoming.Add(row);
        }

        if (!IsKeyedSnapshotSourceCurrent(mutationRevision, editGeneration, attachment, rowsContainer)) return false;
        if (!_keyedRowsActive && _draftCell is not null) return false;
        if (_draftCell is { } draft)
        {
            DataGridKeyedRow? updatedDraftRow = incoming.FirstOrDefault(row => StringComparer.Ordinal.Equals(row.Key, draft.Row.Key));
            if (updatedDraftRow is null ||
                !StringComparer.Ordinal.Equals(updatedDraftRow.Values[draft.Column], draft.Row.Values[draft.Column])) return false;
        }

        bool enteringKeyedMode = !_keyedRowsActive;
        var nextByKey = new Dictionary<string, RowState>(incoming.Count, StringComparer.Ordinal);
        var nextRows = new List<RowState>(incoming.Count);
        var valueUpdates = new List<RowValueUpdate>();
        foreach (DataGridKeyedRow input in incoming)
        {
            RowState row;
            if (!enteringKeyedMode && _rowsByKey.TryGetValue(input.Key, out RowState? retained))
            {
                row = retained;
                string[] values = input.Values.ToArray();
                if (!row.Values.SequenceEqual(values, StringComparer.Ordinal))
                    valueUpdates.Add(new RowValueUpdate(row, values, (string[])row.Values.Clone()));
            }
            else
            {
                string[] values = input.Values.ToArray();
                if (_nextRowIdentity == long.MaxValue) throw new InvalidOperationException("DataGrid row identity space is exhausted.");
                row = new RowState(values, ++_nextRowIdentity) { Key = input.Key };
            }
            nextRows.Add(row);
            nextByKey.Add(input.Key, row);
        }

        if (!IsKeyedSnapshotSourceCurrent(mutationRevision, editGeneration, attachment, rowsContainer)) return false;
        bool sameOrderAndValues = !enteringKeyedMode && _rows.Count == nextRows.Count &&
            valueUpdates.Count == 0 && !_rows.Where((row, index) => !ReferenceEquals(row, nextRows[index])).Any();
        if (sameOrderAndValues) return true;

        SelectionSnapshot previousSelection = CaptureSelection();
        RowState? selectedRow = _selected?.Row;
        int selectedColumn = _selected?.Column ?? -1;
        selectedRow = !enteringKeyedMode && selectedRow is not null && nextRows.Contains(selectedRow) ? selectedRow : null;
        return PublishRows(nextRows, nextByKey, keyed: true, previousSelection, selectedRow,
            selectedColumn, valueUpdates, incrementRowGeneration: true, publishAssociations: null);
    }

    private bool PublishRows(List<RowState> nextRows, Dictionary<string, RowState> nextByKey, bool keyed,
        SelectionSnapshot previousSelection, RowState? selectedRow, int selectedColumn,
        IReadOnlyList<RowValueUpdate> valueUpdates, bool incrementRowGeneration, Action? publishAssociations)
    {
        _keyedMutationRevision++;
        if (incrementRowGeneration) _rowGeneration++;
        for (int index = 0; index < nextRows.Count; index++) nextRows[index].Index = index;
        foreach (RowValueUpdate update in valueUpdates)
            Array.Copy(update.Values, update.Row.Values, update.Values.Length);
        publishAssociations?.Invoke();
        _rows = nextRows;
        _rowsByKey = nextByKey;
        _keyedRowsActive = keyed;
        if (_pendingCellReveal is { } reveal && IndexOf(reveal.Row) < 0)
            _pendingCellReveal = null;
        _selected = selectedRow is not null && nextRows.Contains(selectedRow)
            ? (selectedRow, selectedColumn) : null;

        long publishedRevision = _keyedMutationRevision;
        List<Exception>? errors = null;
        try
        {
            foreach (RowValueUpdate update in valueUpdates)
            {
                for (int column = 0; column < update.Values.Length; column++)
                {
                    if (string.Equals(update.Values[column], update.PreviousValues[column], StringComparison.Ordinal) ||
                        IsDraftCell(update.Row, column)) continue;
                    if ((uint)column < (uint)update.Row.Displays.Length) update.Row.Displays[column].Text = update.Values[column];
                    if (_keyedMutationRevision != publishedRevision) break;
                }
                if (_keyedMutationRevision != publishedRevision) break;
            }
        }
        catch (Exception error) { (errors ??= []).Add(error); }

        if (_keyedMutationRevision == publishedRevision)
        {
            try { UpdateRealisedRows(expectedKeyedMutationRevision: publishedRevision); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (_keyedMutationRevision == publishedRevision)
        {
            try { RaiseSelectionChangedIfNeeded(previousSelection); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }

        ThrowBoundUpdateErrors(errors);
        return true;
    }

    private bool IsKeyedSnapshotSourceCurrent(long mutationRevision, long editGeneration, long attachment, UiElement rowsContainer) =>
        !IsDisposed && _keyedMutationRevision == mutationRevision && _editGeneration == editGeneration &&
        AttachmentVersion == attachment && ReferenceEquals(_rowsContainer, rowsContainer);

    /// <summary>Removes a row by its current zero-based index.</summary>
    /// <remarks>Removing the row cancels its draft. If the row was selected, keyed mode clears selection; unkeyed mode selects the row now at that index, or the preceding final row.</remarks>
    /// <param name="row">The row index to remove.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="row"/> is outside the current row range.</exception>
    /// <exception cref="InvalidOperationException">A row items binding owns the grid's rows.</exception>
    public void RemoveRow(int row)
    {
        VerifyOwnerThread();
        ThrowIfRowsAreBound(nameof(RemoveRow));
        if ((uint)row >= (uint)_rows.Count) throw new ArgumentOutOfRangeException(nameof(row));
        SelectionSnapshot previousSelection = CaptureSelection();
        RowState removed = _rows[row]; bool selectedRemoved = _selected is { } s && ReferenceEquals(s.Row, removed);
        _keyedMutationRevision++;
        if (_draftCell is { } d && ReferenceEquals(d.Row, removed)) CancelEditCore();
        if (_draftFocusHandoff is { } handoff && handoff.RowIdentity == removed.Identity) _draftFocusHandoff = null;
        _rows.RemoveAt(row);
        if (_pendingCellReveal is { } reveal && ReferenceEquals(reveal.Row, removed))
            _pendingCellReveal = null;
        if (_keyedRowsActive && removed.Key is { } key) _rowsByKey.Remove(key);
        if (removed.Element is { } removedElement)
        {
            _rowsContainer.RemoveChild(removedElement);
            _rowStatesByElement.Remove(removedElement);
            removedElement.Dispose();
            removed.Element = null;
            removed.Displays = [];
        }
        _realisedRows.Remove(removed);
        for (int index = row; index < _rows.Count; index++) _rows[index].Index = index;
        if (selectedRemoved && _keyedRowsActive)
            _selected = null;
        else if (selectedRemoved)
            _selected = _rows.Count == 0 ? null : (_rows[Math.Min(row, _rows.Count - 1)], _selected!.Value.Column);
        long selectionRevision = _keyedMutationRevision;
        RefreshTabStops();
        UpdateRealisedRows();
        if (_keyedMutationRevision == selectionRevision) RaiseSelectionChangedIfNeeded(previousSelection);
    }
    /// <summary>Sets whether a cell can be edited.</summary>
    /// <remarks>Making the active draft cell read-only cancels its draft. A read-only column in the active items binding also prevents editing.</remarks>
    /// <param name="row">The zero-based row index.</param><param name="column">The zero-based column index.</param>
    /// <param name="value"><see langword="true"/> to prevent editing; otherwise <see langword="false"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Either index is outside its current range.</exception>
    public void SetCellReadOnly(int row, int column, bool value)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        RowState state = _rows[row];
        if (state.ReadOnly[column] == value) return;
        _keyedMutationRevision++;
        state.ReadOnly[column] = value;
        state.LockGenerations[column]++;
        ApplyCellState(state, column, IsEffectiveTabCell(state, column));
        if (value && _draftCell is { } draft && ReferenceEquals(draft.Row, state) && draft.Column == column) CancelEditCore();
    }
    /// <summary>Gets whether a cell is read-only either locally or through its active items binding.</summary>
    /// <param name="row">The zero-based row index.</param><param name="column">The zero-based column index.</param>
    /// <exception cref="ArgumentOutOfRangeException">Either index is outside its current range.</exception>
    public bool IsCellReadOnly(int row, int column)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        return IsCellReadOnly(_rows[row], column);
    }
    private bool IsCellReadOnly(RowState row, int column) => row.ReadOnly[column] ||
        _itemsOwner is not null && !IsBoundColumnWritable(_itemsOwner, column);
    /// <summary>Validates and commits the current edit draft.</summary>
    /// <returns><see langword="true"/> if there is no draft or the commit remains current through notification. A rejection or interruption returns <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>Validation can reject the draft for correction. A handler can also change or cancel it, including by making the cell read-only.</para>
    /// <para>For a bound column the grid parses the draft and checks that the original item is still present and its underlying value is unchanged before writing. It then displays the formatted value read back from the model.</para>
    /// <para>A <see cref="CellChanged"/> handler can remove the row or start a new edit after the write. In that case the method returns <see langword="false"/> without rolling back the write.</para>
    /// </remarks>
    public bool TryCommitEdit()
    {
        VerifyOwnerThread();
        return TryCommitEditCore(null, out _);
    }
    internal bool TryCommitEdit(Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(continuationCurrent);
        return TryCommitEditCore(continuationCurrent, out _);
    }
    private bool TryCommitEditCore(Func<bool>? continuationCurrent, out DraftFocusHandoff? focusHandoff)
    {
        focusHandoff = null;
        if (_draftCell is not { } draft || _draftText is null) return true;
        if (_validating) return false;
        int row = IndexOf(draft.Row), column = draft.Column;
        if (row < 0 || IsCellReadOnly(draft.Row, column)) { CancelEditCore(); return false; }
        string old = draft.Row.Values[column];
        string value = _draftText;
        long generation = _editGeneration;
        bool valueChanged = !string.Equals(old, value, StringComparison.Ordinal);
        var args = new DataGridCellValidatingEventArgs(row, column, old, value);
        EventHandler<DataGridCellValidatingEventArgs>? handler = _cellValidating;
        _validating = true;
        try { DispatchEvent(args, OnCellValidating, () => handler?.Invoke(this, args)); }
        finally { _validating = false; }
        if (IsDisposed) return false;
        if (continuationCurrent?.Invoke() == false) return false;
        if (_editGeneration != generation || !ReferenceEquals(_draftCell?.Row, draft.Row) || _draftCell?.Column != column ||
            !string.Equals(_draftText, value, StringComparison.Ordinal)) return false;
        row = IndexOf(draft.Row);
        if (row < 0 || IsCellReadOnly(draft.Row, column)) return false;
        if (args.IsRejected)
        {
            SetValidationMessage(args.RejectionReason ?? string.Empty, draft.Row);
            return false;
        }
        string committedText = value;
        if (_itemsOwner is not null)
        {
            DataGridBoundEditResult result;
            _validating = true;
            try
            {
                result = TryCommitBoundEdit(draft.Row, column, value, () =>
                    !IsDisposed && _editGeneration == generation && ReferenceEquals(_draftCell?.Row, draft.Row) &&
                    _draftCell?.Column == column && string.Equals(_draftText, value, StringComparison.Ordinal) &&
                    continuationCurrent?.Invoke() != false);
            }
            finally { _validating = false; }
            if (!result.Accepted)
            {
                if (result.Error is not null) SetValidationMessage(result.Error, draft.Row);
                return false;
            }
            committedText = result.DisplayText;
            valueChanged = result.DisplayChanged;
        }
        _keyedMutationRevision++;
        _pendingDraftFocusReceipt = null;
        _draftCell = null; _draftText = null; _editGeneration++;
        if (valueChanged)
        {
            if (_itemsOwner is null)
            {
                draft.Row.Values[column] = committedText;
                if ((uint)column < (uint)draft.Row.Displays.Length) draft.Row.Displays[column].Text = committedText;
            }
        }
        ReplaceDraftWithDisplay(draft.Row, column, out focusHandoff, value, committedText);
        CancelBoundEdit(draft.Row, column);
        SetValidationMessage(string.Empty);
        ApplyCellState(draft.Row, column, IsSelectedCell(draft.Row, column));
        long committedGeneration = _editGeneration;
        if (valueChanged)
        {
            row = IndexOf(draft.Row);
            if (row >= 0) OnCellChanged(new DataGridCellChangedEventArgs(row, column, old, committedText));
        }
        AfterBoundEditEnded();
        if (valueChanged)
        {
            if (IndexOf(draft.Row) < 0 || _editGeneration != committedGeneration || _draftCell is not null ||
                continuationCurrent?.Invoke() == false) return false;
        }
        return true;
    }
    /// <summary>Discards the current edit draft and restores the committed cell value.</summary>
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
        IsDraftCell(_rows[row], column) ? _rows[row].DraftEditor as TextBox : null;
    internal Control? GetFocusCellTarget(int row, int column) =>
        (uint)row < (uint)_rows.Count && (uint)column < (uint)_columns.Count ? CurrentCellControl(_rows[row], column) : null;
    internal bool PrepareSelectedCellForFocus(Control? pinnedControl = null)
    {
        if (_rows.Count == 0) return false;
        (RowState Row, int Column) selected = _selected ?? (_rows[0], 0);
        if (IsRowVisible(selected.Row.Index, allowBeforeLayout: true))
            return CurrentCellControl(selected.Row, selected.Column) is not null;
        _rowsViewport.ScrollTo(selected.Row.Index * LayoutMetrics.RowHeight);
        UpdateRealisedRows(allowBeforeLayout: true, pinnedControl: pinnedControl);
        return CurrentCellControl(selected.Row, selected.Column) is not null &&
            IsRowVisible(selected.Row.Index, allowBeforeLayout: true);
    }
    internal bool IsLogicalFocusTargetOffscreen()
    {
        if (_rows.Count == 0) return false;
        int row = _selected?.Row.Index ?? 0;
        return !IsRowVisible(row);
    }

    internal bool TryPrepareLogicalFocusReveal(ControlCoordinator root, Func<bool> hostAuthority)
    {
        (int Row, int Column)? selectedCell = SelectedCell;
        int row = selectedCell?.Row ?? 0, column = selectedCell?.Column ?? 0;
        var admission = new FocusRevealAdmission(AttachmentVersion, _rowGeneration, _editGeneration,
            selectedCell, GetCellRowIdentity(row), row, column);
        bool IsCurrent() => !IsDisposed && AttachmentVersion == admission.Attachment &&
            _rowGeneration == admission.RowGeneration && _editGeneration == admission.EditGeneration &&
            SelectedCell == admission.SelectedCell && GetCellRowIdentity(admission.Row) == admission.RowIdentity;

        if (!IsCurrent() || !hostAuthority() || !IsCurrent() || !PrepareSelectedCellForFocus()) return false;
        if (!root.EnsureCurrentForInput()) return false;
        return IsCurrent() && hostAuthority() && IsCurrent() && GetFocusCellTarget(admission.Row, admission.Column) is not null;
    }
    internal override bool TryPrepareCompositeFocusRequest(ControlCoordinator root, Func<bool> hostAuthority,
        out bool requestCompleted)
    {
        bool CompleteFocus()
        {
            FocusRequestAdmission admission = CaptureFocusRequestAdmission();
            if (!admission.IsValid || admission.Candidate is not { } target || !admission.IsCurrent() ||
                !root.TryCompleteOwnerFocus(this, target, admission.IsCurrent, hostAuthority)) return false;
            return admission.EstablishSelection();
        }

        requestCompleted = IsLogicalFocusTargetOffscreen()
            ? TryPrepareLogicalFocusReveal(root, hostAuthority) && CompleteFocus()
            : CompleteFocus();
        return true;
    }
    internal override bool NeedsTabTraversalTargetPreparation(Control candidate)
    {
        if (_rows.Count == 0) return false;
        (RowState Row, int Column) selected = _selected ?? (_rows[0], 0);
        return !IsRowVisible(selected.Row.Index) && selected.Row.Index >= 0 && selected.Row.Index < _rows.Count &&
            _rowsViewportHeight > 0 && IsEffectiveTabCellControl(candidate,
                _rows[Math.Clamp((int)Math.Floor(_rowsViewport.ScrollOffsetForLayout / LayoutMetrics.RowHeight), 0, _rows.Count - 1)], 0);
    }

    internal override object? CaptureTabTraversalSnapshot(ControlCoordinator root, HashSet<Control> placed)
    {
        if (_draftCell is not null || _rows.Count == 0) return null;
        int row = _lastVisibleFirst;
        int column = 0;
        if (_selected is { } selected && IsRowVisible(selected.Row.Index))
        {
            row = selected.Row.Index;
            column = selected.Column;
        }
        Control? effectiveCell = null;
        if ((uint)row < (uint)_rows.Count && GetFocusCellTarget(row, column) is { } candidate &&
            placed.Contains(candidate) && root.IsCurrentUiElementForOwner(candidate) && root.IsEnabled(candidate) &&
            candidate.IsTabStop)
            effectiveCell = candidate;
        return new IdleTabTraversalCapture(effectiveCell);
    }

    internal override bool TryGetTabTraversalEntry(Control candidate, object snapshot, out TabTraversalEntry? entry)
    {
        entry = null;
        if (snapshot is not IdleTabTraversalCapture capture || _draftCell is not null ||
            !OwnsEditor(candidate, out _, out _)) return false;
        if (ReferenceEquals(candidate, capture.EffectiveCell)) entry = new(candidate, candidate);
        return true;
    }

    internal override Control CanonicalizeTabTraversalFocus(Control focused, object snapshot) =>
        snapshot is IdleTabTraversalCapture { EffectiveCell: { IsDisposed: false, IsTabStop: true } effectiveCell } &&
        _draftCell is null &&
        OwnsEditor(focused, out _, out _) ? effectiveCell : focused;

    internal override Control? PrepareTabTraversalTarget(ControlCoordinator root)
    {
        long rowGeneration = _rowGeneration, editGeneration = _editGeneration;
        (int Row, int Column)? selectedCell = SelectedCell;
        int row = selectedCell?.Row ?? 0, column = selectedCell?.Column ?? 0;
        long rowIdentity = GetCellRowIdentity(row);
        if (!root.IsEnabled(this) || !PrepareSelectedCellForFocus()) return null;
        root.EnsureCurrent();
        if (!root.IsEnabled(this) ||
            _rowGeneration != rowGeneration || _editGeneration != editGeneration || SelectedCell != selectedCell ||
            GetCellRowIdentity(row) != rowIdentity) return null;
        return GetFocusCellTarget(row, column);
    }

    private FocusAdmission CaptureFocusAdmission(Control editor, int row, int column, long editorAttachment,
        long rowGeneration, long rowsChildStructureRevision, long editGeneration, bool pendingEditAtAdmission,
        bool establishFirstCell) => new(this, editor, row, column, editorAttachment, rowGeneration,
            rowsChildStructureRevision, editGeneration, pendingEditAtAdmission, establishFirstCell);

    private FocusRequestAdmission CaptureFocusRequestAdmission()
    {
        Control? initiallySelectedEditor = SelectedEditor;
        Control? candidate = initiallySelectedEditor ?? GetFocusCellTarget(0, 0);
        long rowGeneration = _rowGeneration, rowsChildStructureRevision = RowsChildStructureRevision,
            editGeneration = _editGeneration;
        bool pendingEdit = HasPendingEdit;
        FocusAdmission? admission = null;
        if (candidate is not null && !candidate.IsDisposed && candidate.OwnerThreadId == OwnerThreadId &&
            OwnsEditor(candidate, out int row, out int column))
            admission = CaptureFocusAdmission(candidate, row, column, candidate.AttachmentVersion, rowGeneration,
                rowsChildStructureRevision, editGeneration, pendingEdit, initiallySelectedEditor is null);
        return new(this, initiallySelectedEditor, candidate, rowGeneration, rowsChildStructureRevision,
            editGeneration, pendingEdit, admission);
    }

    internal override long FocusModelRevision => RowGeneration;
    internal override bool IsFocusModelCurrent(long modelRevision, long lifecycleRevision) => RowGeneration == modelRevision;
    internal override bool IsCompositeFocusOwnerEnabled() => !IsDisposed && IsEnabled;

    internal override bool TryCaptureFocusTarget(Control target, out Func<bool>? ownerCurrent,
        out Func<Control, Control>? prepareTarget)
    {
        if (!OwnsEditor(target, out _, out _))
        { ownerCurrent = null; prepareTarget = null; return false; }
        ownerCurrent = CaptureDirectFocusAdmission(target);
        prepareTarget = PrepareDirectFocusTarget;
        return true;
    }

    private Func<bool> CaptureDirectFocusAdmission(Control target)
    {
        long attachment = AttachmentVersion, disableRevision = DisableRevision;
        return () => !IsDisposed && !target.IsDisposed && target.OwnerThreadId == OwnerThreadId &&
            AttachmentVersion == attachment && DisableRevision == disableRevision && IsEnabled &&
            OwnsEditor(target, out _, out _);
    }

    private Control PrepareDirectFocusTarget(Control target)
    {
        if (OwnsEditor(target, out int row, out int column))
        {
            if (HasPendingEdit && SelectedEditor is { } draftEditor) return draftEditor;
            SelectCell(row, column);
        }
        return target;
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
        SelectionSnapshot previousSelection = CaptureSelection();
        RowState row = _rows[0];
        _keyedMutationRevision++;
        _selected = (row, 0);
        long selectionRevision = _keyedMutationRevision;
        bool IsFirstFocusSelectionCurrent() => _keyedMutationRevision == selectionRevision &&
            _editGeneration == editGeneration && editor.OwnerThreadId == OwnerThreadId &&
            editor.AttachmentVersion == editorAttachment && _draftCell is null && IsSelectedCell(row, 0) &&
            IsCurrentFocusCellControl(editor, 0, 0, rowGeneration, rowsChildStructureRevision);
        ApplyCellState(row, 0, tabStop: true, continueCurrent: IsFirstFocusSelectionCurrent);
        if (!IsFirstFocusSelectionCurrent()) return false;
        return RaiseSelectionChangedIfNeeded(previousSelection);
    }

    internal bool TryCapturePendingDraftFocus(Control source, Control target, long sourceEditGeneration,
        out object receipt)
    {
        receipt = null!;
        if (source is not CellDisplay display || target.IsDisposed || target.OwnerThreadId != OwnerThreadId ||
            (uint)display.Column >= (uint)_columns.Count) return false;
        RowState row = display.Row;
        long rowIdentity = row.Identity, lockGeneration = row.LockGenerations[display.Column];
        long gridAttachment = AttachmentVersion, gridDisableRevision = DisableRevision;
        long detachedSourceAttachment = source.AttachmentVersion;
        if (!IsExpectedDraftHandoff(source, rowIdentity, display.Column, sourceEditGeneration,
                lockGeneration, gridAttachment, gridDisableRevision, detachedSourceAttachment) ||
            !ReferenceEquals(CurrentCellControl(row, display.Column), target) || !ReferenceEquals(SelectedEditor, target)) return false;
        var pending = new PendingDraftFocusReceipt(display, target, row, display.Column, rowIdentity, lockGeneration,
            gridAttachment, gridDisableRevision, detachedSourceAttachment, target.AttachmentVersion);
        _pendingDraftFocusReceipt = pending;
        receipt = pending;
        return true;
    }

    internal void HoldPendingDraftFocusPublication(object receipt, ControlCoordinator root)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(root);
        PendingDraftFocusPublication pending = new(receipt, root.KeyboardFocusRevision,
            root.InputRevision, root.InteractionGeneration);
        _pendingDraftFocusPublication = pending;
        if (root.FocusedControl is Control source)
            root.CapturePendingFocusRepair(this, pending, source, root.FocusedAttachmentVersion, supersedeCurrent: true);
    }

    internal override FocusReconciliationResult ReconcileFocus(FocusReconciliationStage stage,
        ControlCoordinator root, object operation, bool afterLayout)
    {
        if (operation is DraftFocusHandoff handoff)
        {
            if (!ReferenceEquals(_draftFocusHandoff, handoff) ||
                !TryGetDraftFocusHandoff(handoff.Source, out _, out _)) return FocusReconciliationResult.Superseded;
            if (stage == FocusReconciliationStage.ReconcileBeforeRetirement)
                return FocusReconciliationResult.PreserveExactFocus;
            if (stage == FocusReconciliationStage.PublishAfterPlacement &&
                root.TrySetFocusForPendingFocusRepair(this, handoff, handoff.Target,
                    out ControlCoordinator.MenuInputState completion))
                return CompleteDraftFocusHandoff(handoff.Source, handoff.Target, completion)
                    ? FocusReconciliationResult.Continue : FocusReconciliationResult.Superseded;
            if (stage == FocusReconciliationStage.PublishAfterPlacement)
                return FocusReconciliationResult.Superseded;
            return FocusReconciliationResult.Continue;
        }

        if (operation is not PendingDraftFocusPublication pendingOperation) return FocusReconciliationResult.Continue;
        if (!ReferenceEquals(_pendingDraftFocusPublication, pendingOperation))
            return FocusReconciliationResult.Superseded;
        if (stage == FocusReconciliationStage.ReconcileBeforeRetirement)
            return ReconcilePendingDraftFocus(root, afterLayout, publish: false, out _)
                ? FocusReconciliationResult.PreserveExactFocus : FocusReconciliationResult.Continue;
        if (stage == FocusReconciliationStage.PublishAfterPlacement &&
            !ReconcilePendingDraftFocus(root, afterLayout, publish: afterLayout, out bool superseded) && superseded)
            return FocusReconciliationResult.Superseded;
        return FocusReconciliationResult.Continue;
    }

    private bool ReconcilePendingDraftFocus(ControlCoordinator root, bool afterLayout, bool publish, out bool superseded)
    {
        superseded = false;
        bool preservePendingFocus = false;
        if (_pendingDraftFocusPublication is { } pending)
        {
            if (!TryGetPendingDraftFocusTarget(pending.Receipt, out Control? target) || target is null ||
                !root.IsCurrentDataGridPendingFocus(this, target, pending.FocusRevision, pending.InputRevision,
                    pending.InteractionGeneration))
                ClearPendingDraftFocusPublication(pending);
            else if (root.HasInputFocusPlacement(target))
            {
                if (publish)
                {
                    bool published = root.RefreshFocusStates(() =>
                        ReferenceEquals(_pendingDraftFocusPublication, pending) &&
                        TryGetPendingDraftFocusTarget(pending.Receipt, out Control? currentTarget) &&
                        ReferenceEquals(target, currentTarget) &&
                        root.IsCurrentDataGridPendingFocus(this, target, pending.FocusRevision, pending.InputRevision,
                            pending.InteractionGeneration) && root.HasInputFocusPlacement(target));
                    ClearPendingDraftFocusPublication(pending);
                    superseded = !published;
                }
                else if (!afterLayout) ClearPendingDraftFocusPublication(pending);
            }
            else if (afterLayout)
                ClearPendingDraftFocusPublication(pending);
            else
                preservePendingFocus = true;
        }
        return preservePendingFocus;
    }

    internal override bool IsFocusReconciliationOperationCurrent(object operation) => operation switch
    {
        DraftFocusHandoff handoff => ReferenceEquals(_draftFocusHandoff, handoff) &&
            TryGetDraftFocusHandoff(handoff.Source, out _, out _),
        PendingDraftFocusPublication pending => ReferenceEquals(_pendingDraftFocusPublication, pending) &&
            TryGetPendingDraftFocusTarget(pending.Receipt, out _),
        _ => false
    };

    internal override void ClearFocusReconciliationOperation(object operation)
    {
        if (operation is DraftFocusHandoff handoff) ClearCompletedDraftFocusHandoff(handoff);
        else if (operation is PendingDraftFocusPublication pending) ClearPendingDraftFocusPublication(pending);
    }

    private bool CompleteDraftFocusHandoff(Control source, Control target,
        ControlCoordinator.MenuInputState completedRootFocus)
    {
        if (_draftFocusHandoff is not { } handoff || !ReferenceEquals(handoff.Source, source) ||
            !ReferenceEquals(handoff.Target, target) || !TryGetDraftFocusHandoff(source,
                out Control? currentTarget, out long currentAttachment) || !ReferenceEquals(currentTarget, target) ||
            currentAttachment != handoff.FocusAttachment || !ReferenceEquals(completedRootFocus.Focus, target) ||
            completedRootFocus.FocusAttachment != target.AttachmentVersion || target.IsDisposed) return false;
        handoff.RootFocusCompletion = completedRootFocus;
        if (_pointerFocusHandoff) _completedDraftFocusHandoff = handoff;
        _pointerFocusHandoff = false;
        _draftFocusHandoff = null;
        return true;
    }

    private void ClearPendingDraftFocusPublication(PendingDraftFocusPublication expected)
    {
        ClearPendingDraftFocus(expected.Receipt);
        if (ReferenceEquals(_pendingDraftFocusPublication, expected))
            _pendingDraftFocusPublication = null;
    }

    internal bool TryGetPendingDraftFocusTarget(object receipt, out Control? target)
    {
        target = null;
        if (IsDisposed || _pendingDraftFocusReceipt is not { } pending || !ReferenceEquals(receipt, pending) ||
            pending.GridAttachment != AttachmentVersion || pending.GridDisableRevision != DisableRevision ||
            !_draftCell.HasValue ||
            !ReferenceEquals(_draftCell.Value.Row, pending.Row) || _draftCell.Value.Column != pending.Column ||
            _selected is not { } selected || !ReferenceEquals(selected.Row, pending.Row) || selected.Column != pending.Column ||
            pending.Row.Identity != pending.RowIdentity || (uint)pending.Column >= (uint)_columns.Count ||
            IndexOf(pending.Row) < 0 || pending.Row.Element is not { } rowElement || !ReferenceEquals(rowElement.Parent, _rowsContainer) ||
            pending.Row.LockGenerations[pending.Column] != pending.LockGeneration ||
            !ReferenceEquals(pending.Source.Row, pending.Row) || pending.Source.Column != pending.Column ||
            pending.Source.IsDisposed || pending.Source.AttachmentVersion != pending.DetachedSourceAttachment || pending.Source.Parent is not null ||
            pending.Target.IsDisposed || pending.Target.AttachmentVersion != pending.TargetAttachment ||
            !ReferenceEquals(pending.Row.DraftEditor, pending.Target) ||
            !ReferenceEquals(pending.Target.Parent, rowElement) ||
            !ReferenceEquals(CurrentCellControl(pending.Row, pending.Column), pending.Target) ||
            !ReferenceEquals(SelectedEditor, pending.Target)) return false;
        target = pending.Target;
        return true;
    }

    internal void ClearPendingDraftFocus(object receipt)
    {
        if (_pendingDraftFocusReceipt is { } pending && ReferenceEquals(receipt, pending))
            _pendingDraftFocusReceipt = null;
    }
    internal long GetCellLockGeneration(int row, int column) => _rows[row].LockGenerations[column];
    internal bool IsSelectedEditor(Control control) => _selected is { } selected && ReferenceEquals(CurrentCellControl(selected.Row, selected.Column), control);
    internal bool IsGridCellControl(Control control) => OwnsEditor(control, out _, out _);
    internal override bool OwnsInputPart(Control part) => IsGridCellControl(part) ||
        part is ScrollBar bar && OwnsScrollInputPart(bar);
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!OwnsInputPart(part)) return false;
        enabled = root.IsEnabled(this) && part.IsEnabled;
        return true;
    }
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        enabled = false;
        if (!IsNearestDataGridAncestor(part)) return false;
        bool owned = part is Control control && IsGridCellControl(control) ||
            part is ScrollBar bar && OwnsScrollInputPart(bar);
        if (!owned) return false;
        enabled = IsEnabled;
        return true;
    }
    private bool IsNearestDataGridAncestor(UiElement part)
    {
        for (UiNode? node = part.Parent; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node, this)) return true;
            if (node is DataGrid) return false;
        }
        return false;
    }
    internal override bool TryCollectPrivateTextDisableDependencies(Control part, ISet<UiElement> dependencies)
    {
        if (!IsGridCellControl(part)) return false;
        for (UiNode? node = part; node is not null; node = node.Parent)
            if (node is UiElement element) dependencies.Add(element);
        return true;
    }
    internal override bool BlocksPrivateTextRepeat(Control part, EditorKey? action) => true;
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (dependent is not Control control) return;
        for (UiNode? node = control.Parent; node is not null; node = node.Parent)
            if (node is DataGrid grid)
            {
                if (ReferenceEquals(grid, this) && grid.IsGridCellControl(control)) add(this);
                break;
            }
    }
    internal override bool TryCollectScrollBarDisableDependencies(ScrollBar bar, Action<UiElement> add)
    {
        if (!OwnsScrollInputPart(bar) || !OwnsScrollInputPart(bar.Viewport)) return false;
        add(this);
        return true;
    }
    internal override bool TryGetScrollInputEnabled(UiElement scrollPart, ControlCoordinator coordinator, out bool enabled)
    {
        bool owns = OwnsScrollInputPart(scrollPart);
        enabled = owns && coordinator.IsScrollOwnerEnabled(this);
        return owns;
    }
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

    internal bool ConsumeCompletedDraftFocusHandoff(object? expectedHandoff, Control source, Control target, long focusAttachment,
        long targetAttachment, long rowIdentity, int column, long rowGeneration, long editGeneration,
        out ControlCoordinator.MenuInputState completedRootFocus)
    {
        completedRootFocus = default;
        DraftFocusHandoff? handoff = _completedDraftFocusHandoff;
        if (handoff is null || !ReferenceEquals(handoff, expectedHandoff)) return false;
        _completedDraftFocusHandoff = null;
        if (handoff.RootFocusCompletion is not { } rootFocus) return false;
        completedRootFocus = rootFocus;
        return ReferenceEquals(handoff.Source, source) && ReferenceEquals(handoff.Target, target) &&
            handoff.FocusAttachment == focusAttachment && handoff.DetachedAttachment == source.AttachmentVersion &&
            handoff.TargetAttachment == targetAttachment && handoff.RowIdentity == rowIdentity && handoff.Column == column &&
            handoff.RowGeneration == rowGeneration && handoff.EditGeneration == editGeneration &&
            _rowGeneration == rowGeneration && _editGeneration == editGeneration && IsSelectedEditor(target);
    }
    internal void ClearCompletedDraftFocusHandoff(object? expectedHandoff)
    {
        if (expectedHandoff is null) return;
        if (_completedDraftFocusHandoff is { } completed && ReferenceEquals(completed, expectedHandoff))
            _completedDraftFocusHandoff = null;
        if (_draftFocusHandoff is { } pending && ReferenceEquals(pending, expectedHandoff))
        {
            _draftFocusHandoff = null;
            _pointerFocusHandoff = false;
        }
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
        DraftFocusHandoff? handoff = _draftFocusHandoff;
        return _editGeneration == editGeneration + 1 && selected.Row.Displays.Length > column &&
            ReferenceEquals(CurrentCellControl(selected.Row, column), selected.Row.Displays[column]) &&
            handoff is { } completed && completed.RowIdentity == rowIdentity && completed.Column == column &&
            string.Equals(completed.SubmittedText, expectedDraftText, StringComparison.Ordinal) &&
            string.Equals(selected.Row.Values[column], completed.CommittedText, StringComparison.Ordinal);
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
    internal bool IsExpectedDraftHandoff(Control previousTarget, long rowIdentity, int column,
        long editGeneration, long lockGeneration, long gridAttachment, long disableRevision, long detachedSourceAttachment)
    {
        if (!IsExpectedDraftHandoff(previousTarget, rowIdentity, column, editGeneration) ||
            AttachmentVersion != gridAttachment || DisableRevision != disableRevision ||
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
            string.Equals(handoff.SubmittedText, committedText, StringComparison.Ordinal) &&
            string.Equals(selected.Row.Values[column], handoff.CommittedText, StringComparison.Ordinal) &&
            selected.Row.Element is { } rowElement && ReferenceEquals(rowElement.Parent, _rowsContainer) &&
            ReferenceEquals(handoff.Target.Parent, rowElement);
    }
    internal bool IsExpectedCellClickTarget(Control target, long rowIdentity, int column, long rowGeneration,
        long targetAttachment) => _rowGeneration == rowGeneration && target.AttachmentVersion == targetAttachment &&
        OwnsEditor(target, out int row, out int targetColumn) && targetColumn == column &&
        _rows[row].Identity == rowIdentity && _rows[row].Element is { } rowElement &&
        ReferenceEquals(rowElement.Parent, _rowsContainer) && ReferenceEquals(target.Parent, rowElement);

    internal bool IsStartingCellDraftForKey(EditorKey key) => (key is EditorKey.Enter or EditorKey.F2) && !_draftCell.HasValue;
    internal bool IgnoreRepeatedGridKey(EditorKey key) => key is EditorKey.Enter or EditorKey.F2;
    internal bool AcceptsNativeKey(EditorKey key, bool shift, bool shortcutModifier, bool alt) =>
        !shortcutModifier && !alt && key is (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or
            EditorKey.Enter or EditorKey.Escape or EditorKey.F2);
    internal bool AcceptsNativeTab(bool shortcutModifier, bool alt, bool super) =>
        !shortcutModifier && !alt && !super;

    internal void PrepareGridClickCandidateForPrimaryPress(ControlCoordinator root, long pressSequence, long inputRevision,
        long focusRevision, long interactionGeneration)
    {
        GridClickCandidateCapture? candidate = _gridClickCandidate;
        _gridClickCandidate = null;
        _clickCandidateForPress = candidate is { } current && ReferenceEquals(current.Coordinator, root) &&
            current.InputRevision == inputRevision &&
            current.FocusRevision == focusRevision && current.InteractionGeneration == interactionGeneration
            ? current : null;
        _clickCandidateForPressSequence = pressSequence;
    }

    internal bool TryGetCurrentGridClickCandidateForPress(long pressSequence, Control target, int row, int column,
        long rowIdentity, long rowGeneration, long lockGeneration, long attachment, double x, double y,
        long currentInputRevision, long currentFocusRevision, long currentInteractionGeneration,
        ControlCoordinator root, out GridClickCandidateCapture? candidate)
    {
        candidate = _clickCandidateForPress;
        return _clickCandidateForPressSequence == pressSequence && candidate is { } current &&
            ReferenceEquals(current.Coordinator, root) && current.PressSequence + 1 == pressSequence &&
            currentInputRevision == unchecked(current.InputRevision + 1) &&
            currentFocusRevision == current.FocusRevision && currentInteractionGeneration == current.InteractionGeneration &&
            current.DisableStamp.IsCurrent && current.OwnerDisableStamp.IsCurrent &&
            root.IsPointerOperationOwnerEligible(this, target) &&
            IsCurrentGridClickCandidate(current.Candidate, target, row, column, rowIdentity, rowGeneration,
                lockGeneration, attachment, x, y);
    }

    internal bool IsSelectedGridCellFocused(Control? focusedControl, bool keyboardFocused)
    {
        return keyboardFocused && focusedControl is not null &&
            ReferenceEquals(focusedControl.ResolveFocusedInputOwner(), this) && IsSelectedEditor(focusedControl);
    }

    internal bool TryBeginGridPointerPress(ControlCoordinator root, Control target,
        double x, double y, long pressSequence, out GridPointerPress? press)
    {
        press = null;
        if (HasPendingEdit && IsSelectedEditor(target) || IsDisposed || _activePointerPress is not null || _draftCell is { } draft &&
            ReferenceEquals(draft.Row.DraftEditor, target) || !OwnsEditor(target, out int row, out int column)) return false;
        GridClickCandidateCapture? previousClick = null;
        if (!_draftCell.HasValue && !TryGetCurrentGridClickCandidateForPress(pressSequence, target, row, column, _rows[row].Identity,
                _rowGeneration, _rows[row].LockGenerations[column], target.AttachmentVersion, x, y,
                root.InputRevision, root.KeyboardFocusRevision, root.InteractionGeneration,
                root, out previousClick))
            previousClick = null;
        long rowIdentity = _rows[row].Identity, attachment = target.AttachmentVersion;
        var captured = new GridPointerPress(this, target, row, column, rowIdentity, _rowGeneration,
            _rows[row].LockGenerations[column], attachment, x, y, pressSequence, previousClick);
        _activePointerPress = captured;
        press = captured;
        return true;
    }

    internal bool IsCurrentGridPointerPress(GridPointerPress press) => ReferenceEquals(_activePointerPress, press) &&
        IsCurrentGridPointerAssignment(press);

    private bool IsCurrentGridPointerAssignment(GridPointerPress press)
    {
        Control target = press.Target;
        return !IsDisposed && !target.IsDisposed && _rowGeneration == press.RowGeneration && target.AttachmentVersion == press.Attachment &&
            OwnsEditor(target, out int row, out int column) && row == press.Row && column == press.Column &&
            _rows[row].Identity == press.RowIdentity && _rows[row].LockGenerations[column] == press.LockGeneration &&
            IsExpectedCellClickTarget(target, press.RowIdentity, press.Column, press.RowGeneration, press.Attachment);
    }

    private void MarkGridPointerMoved(GridPointerPress press, double x, double y)
    {
        if (!ReferenceEquals(_activePointerPress, press)) return;
        if (Math.Abs(x - press.X) <= 8 && Math.Abs(y - press.Y) <= 8) return;
        press.Dragged = true;
    }

    internal bool IsGridPointerReleaseClick(GridPointerPress press, double x, double y) =>
        !press.Dragged && Math.Abs(x - press.X) <= 8 && Math.Abs(y - press.Y) <= 8;

    internal void RetireGridPointerPress(GridPointerPress press)
    {
        if (ReferenceEquals(_activePointerPress, press)) _activePointerPress = null;
    }

    internal override bool OwnsPointerOperationLifecycleToken(object token) =>
        token is GridPointerPress press && ReferenceEquals(press.Grid, this);

    internal override bool CancelPointerOperationDuringPreparation(object token) =>
        OwnsPointerOperationLifecycleToken(token);

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root,
        bool reconciliation)
    {
        if (token is not GridPointerPress press || !ReferenceEquals(press.Grid, this)) return false;
        CancelGridPointerPress(root, press);
        return true;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (token is not GridPointerPress press || !ReferenceEquals(press.Grid, this)) return false;
        return IsCurrentGridPointerPress(press) &&
            root.IsCurrentPhysicalPointerCapture(this, press, press.Target, press.Attachment, press.DisableStamp,
                press.OwnerDisableStamp, press.FocusRevision, press.InputRevision, press.InteractionGeneration) &&
            root.HasPlacement(press.Target) &&
            (!afterLayout || root.IsPointerOperationTargetVisibleInCandidate(press.Target));
    }

    private static bool IsGridClickCandidateMoved(GridClickCandidate candidate, double x, double y) =>
        Math.Abs(x - candidate.X) > 8 || Math.Abs(y - candidate.Y) > 8;

    internal bool HasGridClickCandidate => _gridClickCandidate is not null;
    internal void ClearGridClickCandidate()
    {
        _gridClickCandidate = null;
        _clickCandidateForPress = null;
        _clickCandidateForPressSequence = 0;
    }

    internal bool IsCurrentGridClickCandidate(GridClickCandidate candidate, Control target,
        int row, int column, long rowIdentity, long rowGeneration, long lockGeneration, long attachment,
        double x, double y) =>
        ReferenceEquals(candidate.Target, target) && candidate.RowIdentity == rowIdentity && candidate.Column == column &&
        candidate.RowGeneration == rowGeneration && candidate.LockGeneration == lockGeneration && candidate.Attachment == attachment &&
        Stopwatch.GetElapsedTime(candidate.Ticks) <= TimeSpan.FromMilliseconds(500) &&
        Math.Abs(x - candidate.X) <= 8 && Math.Abs(y - candidate.Y) <= 8 && !IsDisposed && !target.IsDisposed &&
        _rowGeneration == rowGeneration && target.AttachmentVersion == attachment &&
        OwnsEditor(target, out int currentRow, out int currentColumn) && currentRow == row && currentColumn == column &&
        _rows[currentRow].Identity == rowIdentity && _rows[currentRow].LockGenerations[currentColumn] == lockGeneration &&
        IsExpectedCellClickTarget(target, rowIdentity, column, rowGeneration, attachment);

    internal bool IsCurrentGridClickCandidateCapture(GridClickCandidateCapture capture, Control target,
        int row, int column, long rowIdentity, long rowGeneration, long lockGeneration, long attachment,
        double x, double y, ControlCoordinator root) =>
        capture.DisableStamp.IsCurrent && capture.OwnerDisableStamp.IsCurrent &&
        root.IsPointerOperationOwnerEligible(this, target) &&
        IsCurrentGridClickCandidate(capture.Candidate, target, row, column, rowIdentity, rowGeneration,
            lockGeneration, attachment, x, y);

    internal bool TryCreateGridClickCandidate(GridPointerPress press, long ticks, double x, double y,
        ControlCoordinator.DisableRevisionStamp disableStamp,
        ControlCoordinator.DisableRevisionStamp ownerDisableStamp, long inputRevision,
        long focusRevision, long interactionGeneration, ControlCoordinator root)
    {
        _gridClickCandidate = null;
        if (press.Dragged || !IsCurrentGridPointerAssignment(press) || !ReferenceEquals(SelectedEditor, press.Target) ||
            IsCellReadOnly(press.Row, press.Column)) return false;
        GridClickCandidate candidate = new(press.Target, press.RowIdentity, press.Column, press.RowGeneration,
            press.LockGeneration, press.Attachment, ticks, x, y);
        _gridClickCandidate = new(candidate, disableStamp, ownerDisableStamp, inputRevision,
            focusRevision, interactionGeneration, press.PressSequence, root);
        return true;
    }

    internal GridPointerAction CaptureGridPointerAction(GridPointerPress press)
    {
        Control? pendingSource = _draftCell.HasValue ? SelectedEditor : null;
        long pendingSourceAttachment = pendingSource?.AttachmentVersion ?? 0;
        long pendingSourceRowIdentity = 0;
        int pendingSourceColumn = -1;
        string? pendingSourceCommittedText = null;
        if (pendingSource is not null && OwnsEditor(pendingSource, out int pendingRow, out int pendingColumn))
        {
            pendingSourceRowIdentity = _rows[pendingRow].Identity;
            pendingSourceColumn = pendingColumn;
            pendingSourceCommittedText = _rows[pendingRow].Values[pendingColumn];
        }
        else pendingSource = null;
        object? pendingHandoff = pendingSource is not null && _draftFocusHandoff is { } handoff &&
            ReferenceEquals(handoff.Source, pendingSource) ? handoff : null;
        var action = new GridPointerAction(press, _draftCell.HasValue, IsSelectedEditor(press.Target), _editGeneration,
            press.RowIdentity, PendingDraftText, pendingSource, pendingSourceAttachment,
            pendingSourceRowIdentity, pendingSourceColumn, pendingSourceCommittedText, pendingHandoff);
        action.OperationHandoff = pendingHandoff;
        return action;
    }

    internal void CompleteGridPointerRelease(ControlCoordinator root, GridPointerPress press, double x, double y)
    {
        root.EnsureCurrent();
        Control target = press.Target;
        if (!root.IsCurrentPhysicalPointerCapture(this, press, press.Target, press.Attachment,
                press.DisableStamp, press.OwnerDisableStamp, press.FocusRevision, press.InputRevision,
                press.InteractionGeneration) || !IsCurrentGridPointerPress(press) ||
            !root.IsPointerTargetHit(target, x, y) || !IsGridPointerReleaseClick(press, x, y))
        {
            CancelGridPointerPress(root, press);
            return;
        }

        // Retire the private receipt before native release can call back into the host.
        RetireGridPointerPress(press);
        ControlCoordinator.MenuInputState releasedState = root.ReleasePhysicalPointerCapture(this, press, target,
            press.PressSequence);
        if (!root.IsCurrentReleasedPhysicalPointer(this, target, press.Attachment, press.PressSequence,
                press.DisableStamp, press.OwnerDisableStamp, releasedState) ||
            !IsGridPointerReleaseClick(press, x, y) || !root.IsPointerTargetHit(target, x, y)) return;

        int row = press.Row, column = press.Column;
        bool hadGridFocus = press.HadGridFocus;
        ControlCoordinator.DisableRevisionStamp? disableStamp = press.DisableStamp;
        ControlCoordinator.DisableRevisionStamp ownerDisableStamp = press.OwnerDisableStamp;
        long attachment = press.Attachment, rowGeneration = press.RowGeneration, lockGeneration = press.LockGeneration;
        GridPointerAction action = CaptureGridPointerAction(press);
        bool sameClick = press.PreviousClick is { } previousClick &&
            IsCurrentGridClickCandidateCapture(previousClick, target, row, column, press.RowIdentity,
                rowGeneration, lockGeneration, attachment, x, y, root);
        long destinationAttachment = target.AttachmentVersion;
        ControlCoordinator.MenuInputState? focusCompletion = null;
        bool CurrentPointerTarget()
        {
            Control? current = GetFocusCellTarget(row, column);
            return current is not null && root.IsPointerTargetHit(current, x, y) &&
                IsCurrentGridPointerTarget(action, sameClick);
        }
        bool consumedCompletedFocusHandoff = false;
        bool ExpectedPointerFocusHandoff() => hadGridFocus && root.HasKeyboardFocus && root.FocusedControl is null &&
            (!action.WasPendingEdit || root.IsMenuInputStateCurrent(releasedState) ||
                IsExpectedCancelledDraftTransition(action) || IsExpectedCancelledDraftHandoff(action)) &&
            IsCurrentGridPointerFocusHandoff(action, sameClick);
        bool ExpectedDraftClickFocusRepair()
        {
            if (_commitOnCellClick
                    ? !hadGridFocus || !IsCurrentCommittedGridPointerFocusRepair(action)
                    : !consumedCompletedFocusHandoff && !IsExpectedCancelledDraftHandoff(action)) return false;
            if (!consumedCompletedFocusHandoff && action.PendingSource is { } pendingSource &&
                ConsumeCompletedDraftFocusHandoff(action.OperationHandoff, pendingSource, target,
                    action.PendingSourceAttachment, destinationAttachment, action.RowIdentity, column,
                    rowGeneration, action.EditGeneration + 1, out ControlCoordinator.MenuInputState completed))
            {
                focusCompletion = completed;
                consumedCompletedFocusHandoff = true;
            }
            return consumedCompletedFocusHandoff && focusCompletion is { } completedFocus &&
                root.IsMenuInputStateCurrent(completedFocus) && completedFocus.KeyboardFocused &&
                ReferenceEquals(completedFocus.Focus, target) &&
                completedFocus.FocusAttachment == destinationAttachment;
        }
        bool CurrentOwner() => !IsDisposed && ownerDisableStamp.IsCurrent &&
            IsEnabled && root.IsCurrentUiElementForOwner(this) && root.IsInRootForOwner(this);
        bool ContinuationCurrent() => CurrentOwner() &&
            (root.IsMenuInputStateCurrent(releasedState) ||
             ExpectedPointerFocusHandoff() || ExpectedDraftClickFocusRepair()) && CurrentPointerTarget();
        if (ShouldRestorePointerFocus(action, hadGridFocus))
        {
            if (SelectedEditor is { } restore && root.TrySetDataGridPointerFocus(restore))
                root.RevealFocusedControl(restore, restore.AttachmentVersion);
            return;
        }
        try
        {
            if (!PointerSelect(action, target, sameClick, ContinuationCurrent)) return;
            root.EnsureCurrent();
            if (!ContinuationCurrent() || IsPointerSelectionStillBlocked(action)) return;
            if (SelectedEditor is { } selectedEditor)
            {
                if (!root.TrySetDataGridPointerFocus(selectedEditor)) return;
                root.RevealFocusedControl(selectedEditor, selectedEditor.AttachmentVersion);
                if (ReferenceEquals(root.FocusedControl, selectedEditor))
                    root.EnsureCurrent();
            }
            Control? currentCellTarget = GetFocusCellTarget(row, column);
            if (!CurrentOwner() ||
                currentCellTarget is null || !root.HasKeyboardFocus ||
                !ReferenceEquals(root.FocusedControl, currentCellTarget) ||
                !root.IsCurrentUiElementForOwner(currentCellTarget, currentCellTarget.AttachmentVersion) ||
                !CurrentPointerTarget()) return;
            if (disableStamp is { IsCurrent: true } candidateDisableStamp &&
                root.PrimaryPointerPressSequenceForOwner == press.PressSequence &&
                root.CurrentInputOwner == ControlCoordinator.InputOwner.None &&
                !HasGridClickCandidate)
                TryCreateGridClickCandidate(press, Stopwatch.GetTimestamp(), x, y, candidateDisableStamp,
                    ownerDisableStamp, root.InputRevision, root.KeyboardFocusRevision, root.InteractionGeneration, root);
            root.NotifyInputOwnerChanged();
        }
        finally
        {
            ClearCompletedDraftFocusHandoff(action.OperationHandoff);
        }
    }

    internal void CancelGridPointerPress(ControlCoordinator root, GridPointerPress expected)
    {
        RetireGridPointerPress(expected);
        root.CancelPhysicalPointerCapture(this, expected, expected.Target, expected.Attachment, expected.PressSequence);
    }

    internal bool IsPointerSelectionStillBlocked(GridPointerAction action) =>
        action.WasPendingEdit && _draftCell.HasValue && !action.SameSelectedCell;

    internal bool ShouldRestorePointerFocus(GridPointerAction action, bool hadGridFocus) =>
        action.WasPendingEdit && !action.SameSelectedCell && !hadGridFocus && _commitOnCellClick;

    internal bool IsCurrentGridPointerTarget(GridPointerAction action, bool sameClick)
    {
        GridPointerPress press = action.Press;
        Control target = press.Target;
        if (IsExpectedCellClickTarget(target, action.RowIdentity, press.Column, press.RowGeneration, press.Attachment)) return true;
        Control? current = GetFocusCellTarget(press.Row, press.Column);
        if (current is null) return false;
        if (!action.WasPendingEdit && sameClick)
            return IsExpectedDraftHandoff(target, action.RowIdentity, press.Column, action.EditGeneration);
        if (action.WasPendingEdit && !_commitOnCellClick)
            return IsExpectedCancelledDraftHandoff(action);
        return action.WasPendingEdit && action.PendingSource is not null &&
            IsExpectedCommittedDraftHandoff(action.PendingSource, action.PendingSourceRowIdentity, action.PendingSourceColumn,
                action.EditGeneration, action.DraftText, action.PendingSourceAttachment) &&
            (action.SameSelectedCell || IsExpectedCellClickTarget(target, action.RowIdentity, press.Column,
                press.RowGeneration, press.Attachment));
    }

    internal bool IsCurrentGridPointerFocusHandoff(GridPointerAction action, bool sameClick)
    {
        GridPointerPress press = action.Press;
        return !action.WasPendingEdit && sameClick && action.SameSelectedCell &&
                IsExpectedDraftHandoff(press.Target, action.RowIdentity, press.Column, action.EditGeneration) ||
            IsExpectedCancelledDraftTransition(action) ||
            IsExpectedCancelledDraftHandoff(action) ||
            action.WasPendingEdit && action.PendingSource is not null &&
                IsExpectedCommittedDraftHandoff(action.PendingSource, action.PendingSourceRowIdentity, action.PendingSourceColumn,
                    action.EditGeneration, action.DraftText, action.PendingSourceAttachment);
    }

    private bool IsExpectedCancelledDraftHandoff(GridPointerAction action)
    {
        if (!action.WasPendingEdit || _commitOnCellClick || action.SameSelectedCell ||
            action.PendingSource is not { } source ||
            action.OperationHandoff is not DraftFocusHandoff handoff ||
            (!ReferenceEquals(_draftFocusHandoff, handoff) && !ReferenceEquals(_completedDraftFocusHandoff, handoff)) ||
            !ReferenceEquals(handoff.Source, source) ||
            handoff.FocusAttachment != action.PendingSourceAttachment ||
            handoff.DetachedAttachment != source.AttachmentVersion ||
            handoff.EditGeneration != _editGeneration || _editGeneration != action.EditGeneration + 1 ||
            handoff.RowGeneration != _rowGeneration || _rowGeneration != action.Press.RowGeneration ||
            handoff.RowIdentity != action.RowIdentity || handoff.Column != action.Press.Column ||
            _selected is not { } selected || selected.Row.Identity != action.RowIdentity ||
            selected.Column != action.Press.Column || (uint)selected.Column >= (uint)_columns.Count ||
            IndexOf(selected.Row) < 0 || selected.Row.Element is not { } rowElement ||
            !ReferenceEquals(rowElement.Parent, _rowsContainer)) return false;
        Control? target = CurrentCellControl(selected.Row, selected.Column);
        return target is not null && ReferenceEquals(target, handoff.Target) && !target.IsDisposed &&
            handoff.TargetAttachment == target.AttachmentVersion && ReferenceEquals(target.Parent, rowElement) &&
            IsExpectedCellClickTarget(target, action.RowIdentity, action.Press.Column,
                action.Press.RowGeneration, action.Press.Attachment);
    }

    private bool IsExpectedCancelledDraftTransition(GridPointerAction action)
    {
        if (!action.WasPendingEdit || _commitOnCellClick || action.SameSelectedCell ||
            action.PendingSource is not { } source || action.PendingSourceCommittedText is not { } committedText ||
            _editGeneration != action.EditGeneration + 1 || _draftCell is not null || _draftText is not null ||
            source.AttachmentVersion == action.PendingSourceAttachment ||
            _selected is not { } selected || selected.Row.Identity != action.PendingSourceRowIdentity ||
            selected.Column != action.PendingSourceColumn || (uint)selected.Column >= (uint)_columns.Count ||
            !string.Equals(selected.Row.Values[selected.Column], committedText, StringComparison.Ordinal)) return false;
        return IndexOf(selected.Row) >= 0 && selected.Row.Element is { } rowElement &&
            ReferenceEquals(rowElement.Parent, _rowsContainer) && selected.Row.Displays.Length > selected.Column &&
            ReferenceEquals(CurrentCellControl(selected.Row, selected.Column), selected.Row.Displays[selected.Column]) &&
            !selected.Row.Displays[selected.Column].IsDisposed;
    }

    internal bool IsCurrentCommittedGridPointerFocusRepair(GridPointerAction action) =>
        action.WasPendingEdit && _commitOnCellClick && IsSelectedEditor(action.Press.Target) &&
        IsExpectedCellClickTarget(action.Press.Target, action.RowIdentity, action.Press.Column,
            action.Press.RowGeneration, action.Press.Attachment);

    private void CapturePointerActionHandoff(GridPointerAction action)
    {
        if (action.PendingSource is { } source &&
            IsExpectedCommittedDraftHandoff(source, action.PendingSourceRowIdentity, action.PendingSourceColumn,
                action.EditGeneration, action.DraftText, action.PendingSourceAttachment) &&
            _draftFocusHandoff is { } handoff)
            action.OperationHandoff = handoff;
    }

    internal bool TryCaptureClipboardCellSnapshot(Control editor, out ClipboardCellSnapshot? snapshot)
    {
        snapshot = null;
        if (IsDisposed || editor.OwnerThreadId != OwnerThreadId || _draftCell is not null || !IsSelectedEditor(editor) ||
            !OwnsEditor(editor, out int row, out int column) ||
            _selected is not { } selected || !ReferenceEquals(selected.Row, _rows[row]) || selected.Column != column) return false;
        snapshot = new ClipboardCellSnapshot(editor, row, column, _rows[row].Identity, editor.AttachmentVersion,
            _rowGeneration, _rowsContainer.ChildStructureRevision, _editGeneration, _rows[row].Values[column]);
        return true;
    }

    internal bool IsCurrentClipboardCellSnapshot(ClipboardCellSnapshot snapshot) =>
        !IsDisposed && !snapshot.Editor.IsDisposed && snapshot.Editor.OwnerThreadId == OwnerThreadId &&
        !_draftCell.HasValue && snapshot.Editor.AttachmentVersion == snapshot.Attachment &&
        _rowGeneration == snapshot.RowGeneration && _rowsContainer.ChildStructureRevision == snapshot.RowsChildStructureRevision &&
        _editGeneration == snapshot.EditGeneration && IsCurrentFocusCellControl(snapshot.Editor, snapshot.Row, snapshot.Column,
            snapshot.RowGeneration, snapshot.RowsChildStructureRevision) && IsSelectedEditor(snapshot.Editor) &&
        OwnsEditor(snapshot.Editor, out int currentRow, out int currentColumn) && currentRow == snapshot.Row &&
        currentColumn == snapshot.Column && _rows[currentRow].Identity == snapshot.RowIdentity &&
        _selected is { } selected && ReferenceEquals(selected.Row, _rows[currentRow]) && selected.Column == currentColumn &&
        string.Equals(_rows[currentRow].Values[currentColumn], snapshot.Text, StringComparison.Ordinal);

    internal override bool HandleFocusedClipboardCommand(ControlCoordinator root, Control focusedPart, EditorKey key,
        Action<Action<string?, string?>>? readClipboard, Func<string, string?>? writeClipboard,
        Func<bool>? stillAdmissible)
    {
        if (key != EditorKey.Copy || !OwnsEditor(focusedPart, out _, out _)) return false;
        return HandleGridCopyKeyPressed(root, focusedPart, writeClipboard, stillAdmissible);
    }

    private bool HandleGridCopyKeyPressed(ControlCoordinator root, Control source,
        Func<string, string?>? writeClipboard, Func<bool>? stillAdmissible)
    {
        if (writeClipboard is null || !root.TryCaptureOwnedClipboardRootCurrent(this, source,
                out Func<bool> rootIsCurrent) ||
            !TryCaptureClipboardCellSnapshot(source, out ClipboardCellSnapshot? snapshot) || snapshot is null)
            return false;
        bool Current() => rootIsCurrent() && IsCurrentClipboardCellSnapshot(snapshot);
        if (stillAdmissible?.Invoke() == false || !Current()) return false;
        _ = writeClipboard(snapshot.Text);
        return true;
    }

    internal Control? SelectedEditor => _selected is { } selected ? CurrentCellControl(selected.Row, selected.Column) : null;

    private bool IsSelectedOwnedEditor(Control target) => !IsDisposed &&
        ReferenceEquals(SelectedEditor, target) && OwnsEditor(target, out _, out _);

    internal bool SelectCell(int row, int column, bool beginEdit = false, Control? pinnedControl = null,
        Func<bool>? continueAfterSelectionChanged = null)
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
            (currentCell is not TextBox currentEditor || currentEditor.IsReadOnly == (IsCellReadOnly(target, column) || !IsDraftCell(target, column))))
        {
            return true;
        }
        (RealisedRowRange Range, UiElement Row, long Attachment, UiElement Container,
            CellDisplay OldDisplay, CellDisplay NewDisplay, int OldColumn)? lateralAdmission = null;
        if (!beginEdit && _draftCell is null && _draftFocusHandoff is null && _layoutMetricsAllocationCurrent &&
            _selected is { } lateralSelection && ReferenceEquals(lateralSelection.Row, target) && lateralSelection.Column != column &&
            IsRowVisible(row))
        {
            RealisedRowRange range = CalculateRealisedRowRange(null, null);
            UiElement? rowElement = target.Element;
            CellDisplay? oldCell = CurrentCellControl(target, lateralSelection.Column) as CellDisplay;
            CellDisplay? newCell = CurrentCellControl(target, column) as CellDisplay;
            bool mountedRow = _realisedRows.Contains(target) && rowElement is { IsDisposed: false, IsDetaching: false } &&
                ReferenceEquals(rowElement.Parent, _rowsContainer);
            bool mountedCells = oldCell is { IsDisposed: false, IsDetaching: false } &&
                newCell is { IsDisposed: false, IsDetaching: false } &&
                ReferenceEquals(oldCell.Parent, rowElement) && ReferenceEquals(newCell.Parent, rowElement);
            if (mountedRow && mountedCells &&
                IsPublishedRealisedTopologyCurrent(range) && IsPublishedRealisedTabStateCurrent(range) &&
                _lastEffectiveTabRowIdentity == target.Identity && _lastEffectiveTabColumn == lateralSelection.Column &&
                oldCell!.IsTabStop && oldCell.HasClass("datagrid-cell-selected") &&
                !oldCell.HasClass("datagrid-cell-draft") &&
                !newCell!.IsTabStop && !newCell.HasClass("datagrid-cell-selected") &&
                !newCell.HasClass("datagrid-cell-draft"))
            {
                lateralAdmission = (range, rowElement!, rowElement!.AttachmentVersion, _rowsContainer,
                    oldCell!, newCell!, lateralSelection.Column);
            }
        }
        if (_selected is not { } current || !ReferenceEquals(current.Row, target) || current.Column != column)
            _draftFocusHandoff = null;
        SelectionSnapshot previousSelection = CaptureSelection();
        (RowState Row, int Column)? previous = _selected ?? (_rows.Count > 0 ? (_rows[0], 0) : null);
        _keyedMutationRevision++;
        _selected = (target, column);
        long selectionRevision = _keyedMutationRevision;
        bool IsSelectionCurrent() => _keyedMutationRevision == selectionRevision;
        if (previous is { } old) ApplyCellState(old.Row, old.Column, false, IsSelectionCurrent);
        if (!IsSelectionCurrent()) return false;
        bool lateralUpdated = false;
        if (lateralAdmission is { } lateral)
        {
            bool IsLateralPlacementCurrent() => IsSelectionCurrent() && _layoutMetricsAllocationCurrent &&
                IsRowVisible(row) && IsPublishedRealisedTopologyCurrent(lateral.Range) &&
                IsPublishedRealisedTabStateCurrent(lateral.Range) && _realisedRows.Contains(target) &&
                ReferenceEquals(target.Element, lateral.Row) && ReferenceEquals(_rowsContainer, lateral.Container) &&
                !lateral.Row.IsDisposed && !lateral.Row.IsDetaching &&
                lateral.Row.AttachmentVersion == lateral.Attachment && ReferenceEquals(lateral.Row.Parent, lateral.Container) &&
                ReferenceEquals(CurrentCellControl(target, lateral.OldColumn), lateral.OldDisplay) &&
                ReferenceEquals(CurrentCellControl(target, column), lateral.NewDisplay) &&
                ReferenceEquals(lateral.OldDisplay.Parent, lateral.Row) && ReferenceEquals(lateral.NewDisplay.Parent, lateral.Row) &&
                !lateral.OldDisplay.IsDisposed && !lateral.OldDisplay.IsDetaching &&
                !lateral.NewDisplay.IsDisposed && !lateral.NewDisplay.IsDetaching;
            if (IsLateralPlacementCurrent())
            {
                ApplyCellState(target, column, true, IsSelectionCurrent);
                if (!IsSelectionCurrent()) return false;
                if (IsLateralPlacementCurrent())
                {
                    _lastEffectiveTabRowIdentity = target.Identity;
                    _lastEffectiveTabColumn = column;
                    lateralUpdated = true;
                }
            }
        }
        if (!lateralUpdated)
        {
            if (!IsRowVisible(row)) _rowsViewport.ScrollTo(row * LayoutMetrics.RowHeight);
            if (!IsSelectionCurrent()) return false;
            UpdateRealisedRows(refreshTabStops: false, pinnedControl: pinnedControl, allowBeforeLayout: true);
            if (!IsSelectionCurrent()) return false;
            RefreshTabStops(selectionRevision);
            if (!IsSelectionCurrent()) return false;
        }
        long notificationRevision = selectionRevision;
        if (beginEdit && !IsCellReadOnly(target, column))
        {
            notificationRevision = unchecked(_keyedMutationRevision + 1);
            BeginEdit(target, column);
        }
        if (_keyedMutationRevision != notificationRevision) return false;
        long notificationEditGeneration = _editGeneration;
        if (RaiseSelectionChangedIfNeeded(previousSelection)) return true;
        return continueAfterSelectionChanged?.Invoke() == true && _editGeneration == notificationEditGeneration &&
            _draftCell is null && IsSelectedCell(target, column) && IndexOf(target) >= 0 &&
            target.Element is { } selectedRow && ReferenceEquals(selectedRow.Parent, _rowsContainer);
    }
    internal bool HandleGridKey(EditorKey key, bool shift, Func<bool> continuationCurrent)
        => HandleGridKey(key, shift, continuationCurrent, out _, pinnedControl: null);

    private bool HandleGridKey(EditorKey key, bool shift, Func<bool> continuationCurrent,
        out bool finishInput, Control? pinnedControl)
    {
        finishInput = true;
        if (_selected is not { } selected)
        {
            if (_draftCell is not null || key is not (EditorKey.Enter or EditorKey.F2 or EditorKey.Left or
                EditorKey.Right or EditorKey.Up or EditorKey.Down)) return false;
            if (_rows.Count == 0) return false;
            if (!SelectCell(0, 0, pinnedControl: pinnedControl,
                    continueAfterSelectionChanged: continuationCurrent)) { finishInput = false; return true; }
            if (_selected is not { } current) { finishInput = false; return true; }
            selected = current;
        }
        if (!continuationCurrent()) return true;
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
            BeginEdit(selected.Row, selected.Column, pinnedControl);
            return true;
        }
        if (key == EditorKey.F2)
        {
            if (_draftCell is null) BeginEdit(selected.Row, selected.Column, pinnedControl);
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
        if ((uint)row >= (uint)_rows.Count || (uint)column >= (uint)_columns.Count)
        { finishInput = false; return true; }
        if (!SelectCell(row, column, pinnedControl: pinnedControl,
                continueAfterSelectionChanged: continuationCurrent)) { finishInput = false; return true; }
        return true;
    }

    internal bool HandleGridKeyPressed(ControlCoordinator root, Control source, EditorKey key, bool shift,
        bool repeat, bool shortcutModifier, bool alt)
    {
        if (!OwnsEditor(source, out _, out _) || !AcceptsNativeKey(key, shift, shortcutModifier, alt)) return false;
        if (!root.TryCaptureOwnedInputAdmission(this, source, out ControlCoordinator.OwnedInputAdmission admission) ||
            !OwnsEditor(source, out int sourceRow, out int sourceColumn)) return true;

        bool selectedEditor = IsSelectedEditor(source);
        bool idleGrid = _draftCell is null;
        if (!selectedEditor && !idleGrid) return true;
        if (!selectedEditor && (key == EditorKey.Escape || _rows.Count == 0)) return false;
        if (!root.TryBeginOwnedInput(admission, out ControlCoordinator.DisableRevisionStamp gridDisableStamp,
                out ControlCoordinator.DisableRevisionStamp sourceDisableStamp, out Func<bool> rootIsCurrent)) return true;

        long sourceAttachment = source.AttachmentVersion;
        long rowIdentity = GetCellRowIdentity(sourceRow), rowGeneration = _rowGeneration,
            editGeneration = _editGeneration, lockGeneration = GetCellLockGeneration(sourceRow, sourceColumn);
        bool startsCellDraft = IsStartingCellDraftForKey(key);
        string? expectedDraftText = PendingDraftText;
        bool ContinuationCurrent() => rootIsCurrent() &&
            ((gridDisableStamp.IsCurrent && IsGridCellControl(source) && source.AttachmentVersion == sourceAttachment &&
                sourceDisableStamp.IsCurrent) ||
             !HasPendingEdit && IsGridContinuationCurrent(source, rowIdentity, sourceColumn, rowGeneration,
                editGeneration, lockGeneration, expectedDraftText));

        if (repeat && IgnoreRepeatedGridKey(key)) return true;
        Control? draftHandoffDisplay = null;
        if (!selectedEditor && _selected is { } selected && _draftCell is null &&
            key is EditorKey.Enter or EditorKey.F2)
        {
            if (IsCellReadOnly(selected.Row, selected.Column)) return false;
            if (!PrepareSelectedCellForFocus(source) || !ContinuationCurrent() ||
                !ReferenceEquals(_selected?.Row, selected.Row) || _selected?.Column != selected.Column ||
                _draftCell is not null || IsCellReadOnly(selected.Row, selected.Column)) return true;
            draftHandoffDisplay = CurrentCellControl(selected.Row, selected.Column);
            if (draftHandoffDisplay is null) return true;
        }

        bool handled = HandleGridKey(key, shift, ContinuationCurrent, out bool finishInput,
            !selectedEditor ? source : null);
        if (!handled || IsDisposed) return handled;
        if (!finishInput) return true;
        if (!rootIsCurrent() || !gridDisableStamp.IsCurrent || !root.IsEnabled(this)) return true;

        Control? target = SelectedEditor;
        if (target is not null && !ReferenceEquals(target, source))
        {
            bool deferredGridHandoff = TryGetDraftFocusHandoff(source, out Control? handoffTarget,
                out long handoffFocusAttachment) && ReferenceEquals(target, handoffTarget) &&
                handoffFocusAttachment == sourceAttachment;
            if (deferredGridHandoff)
            {
                if (key == EditorKey.Enter)
                {
                    if (root.EnsureCurrentForInput() && !IsDisposed)
                        root.NotifyInputOwnerChanged();
                }
                else
                    root.NotifyInputOwnerChanged();
                return true;
            }

            if (!IsSelectedOwnedEditor(target)) return true;
            bool arrowMove = key is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down;
            RowState destinationRow = _selected!.Value.Row;
            int destinationColumn = _selected.Value.Column;
            if (arrowMove)
            {
                if (!FocusAndRevealCell(root, target, destinationRow, destinationColumn, rootIsCurrent,
                        gridDisableStamp)) return true;
            }
            else
            {
                if (!root.TrySetFocusedControlFromOwner(target, rootIsCurrent,
                        () => IsSelectedOwnedEditor(target) && root.IsDataGridHandoffTargetEligible(this, target),
                        ControlCoordinator.NumericFocusDisposition.Preserve)) return true;
                if (startsCellDraft && HasPendingEdit &&
                    TryCapturePendingDraftFocus(draftHandoffDisplay ?? source, target, editGeneration, out object receipt))
                    HoldPendingDraftFocusPublication(receipt, root);
                root.RevealFocusedControl(target, target.AttachmentVersion);
            }
        }
        root.NotifyInputOwnerChanged();
        return true;
    }

    internal bool HandleGridTabPressed(ControlCoordinator root, Control source, bool backwards,
        bool shortcutModifier, bool alt, bool super)
    {
        if (!OwnsEditor(source, out _, out _) || !AcceptsNativeTab(shortcutModifier, alt, super)) return false;
        if (!root.TryCaptureOwnedInputAdmission(this, source, out ControlCoordinator.OwnedInputAdmission admission) ||
            !OwnsEditor(source, out int sourceRow, out int sourceColumn)) return true;
        if (!HasPendingEdit) return false;
        if (!IsSelectedEditor(source)) return true;
        if (!root.TryBeginOwnedInput(admission, out ControlCoordinator.DisableRevisionStamp gridDisableStamp,
                out ControlCoordinator.DisableRevisionStamp sourceDisableStamp, out Func<bool> rootIsCurrent)) return true;

        long sourceAttachment = source.AttachmentVersion;
        long rowIdentity = GetCellRowIdentity(sourceRow), rowGeneration = _rowGeneration,
            editGeneration = _editGeneration, lockGeneration = GetCellLockGeneration(sourceRow, sourceColumn);
        string? expectedDraftText = PendingDraftText;
        ControlCoordinator.MenuInputState sourceFocus = root.CaptureMenuInputState();
        DraftFocusHandoff? handoff = null;
        bool IsCommittedGridCurrent() => !HasPendingEdit &&
            IsGridContinuationCurrent(source, rowIdentity, sourceColumn, rowGeneration, editGeneration,
                lockGeneration, expectedDraftText);
        bool IsCompletedHandoffCurrent() => handoff?.RootFocusCompletion is { } completion &&
            root.IsMenuInputStateCurrent(completion) && root.IsFocusedWithoutInputOwner(handoff.Target) &&
            root.FocusedAttachmentVersion == handoff.Target.AttachmentVersion;
        bool ContinuationCurrent()
        {
            if (!gridDisableStamp.IsCurrent || !root.IsEnabled(this)) return false;
            if (HasPendingEdit)
                return root.IsMenuInputStateCurrent(sourceFocus) && rootIsCurrent() &&
                    IsGridCellControl(source) && source.AttachmentVersion == sourceAttachment && sourceDisableStamp.IsCurrent;
            return IsCommittedGridCurrent() &&
                (root.IsMenuInputStateCurrent(sourceFocus) || IsCompletedHandoffCurrent());
        }

        if (!TryCommitEditCore(ContinuationCurrent, out handoff) || handoff is null) return true;
        if (IsDisposed || !gridDisableStamp.IsCurrent || !root.IsEnabled(this) || !root.EnsureCurrentForInput()) return true;

        if (handoff.RootFocusCompletion is not { } completedFocus || !root.IsMenuInputStateCurrent(completedFocus))
            return true;
        if (!root.IsFocusedWithoutInputOwner(handoff.Target) ||
            root.FocusedAttachmentVersion != handoff.Target.AttachmentVersion || handoff.Target.IsDisposed ||
            handoff.Target.AttachmentVersion != handoff.TargetAttachment) return true;
        if (handoff.RowGeneration != _rowGeneration || handoff.EditGeneration != _editGeneration || HasPendingEdit ||
            IndexOf(handoff.Target.Row) < 0 || handoff.RowIdentity != handoff.Target.Row.Identity ||
            _selected?.Column != handoff.Column || !IsSelectedOwnedEditor(handoff.Target)) return true;

        RowState committedRow = _selected!.Value.Row;
        int row = IndexOf(committedRow);
        int column = _selected.Value.Column + (backwards ? -1 : 1);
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

        if ((uint)row >= (uint)_rows.Count)
        {
            root.FocusNext(backwards);
            return true;
        }

        RowState destinationRow = _rows[row];
        if (!SelectCell(row, column, continueAfterSelectionChanged: () =>
                root.IsMenuInputStateCurrent(completedFocus) && gridDisableStamp.IsCurrent)) return true;
        if (IsDisposed || !gridDisableStamp.IsCurrent || !root.IsEnabled(this) ||
            !root.IsMenuInputStateCurrent(completedFocus)) return true;
        if (!IsSelectedCell(destinationRow, column) || IndexOf(destinationRow) != row ||
            SelectedEditor is not { } destination || !ReferenceEquals(destination, CurrentCellControl(destinationRow, column)) ||
            !IsSelectedOwnedEditor(destination) ||
            !FocusAndRevealCell(root, destination, destinationRow, column,
                () => root.IsMenuInputStateCurrent(completedFocus), gridDisableStamp)) return true;
        root.NotifyInputOwnerChanged();
        return true;
    }

    private bool FocusAndRevealCell(ControlCoordinator root, Control target, RowState row, int column,
        Func<bool> sourceCurrent, ControlCoordinator.DisableRevisionStamp gridDisableStamp)
    {
        int rowIndex = IndexOf(row);
        long attachment = target.AttachmentVersion;
        if (rowIndex < 0) return false;
        bool TargetCurrent() => !IsDisposed && gridDisableStamp.IsCurrent && root.IsEnabled(this) &&
            rowIndex == IndexOf(row) && IsSelectedCell(row, column) &&
            ReferenceEquals(SelectedEditor, target) && target.AttachmentVersion == attachment && !target.IsDisposed &&
            root.IsDataGridHandoffTargetEligible(this, target);

        if (!TargetCurrent()) return false;
        ControlCoordinator.MenuInputState completedFocus;
        if (ReferenceEquals(root.FocusedControl, target))
            completedFocus = root.CaptureMenuInputState();
        else if (!root.TrySetFocusedControlFromOwner(target, sourceCurrent, TargetCurrent,
                     ControlCoordinator.NumericFocusDisposition.Preserve, out completedFocus)) return false;

        bool DestinationCurrent() => root.IsMenuInputStateCurrent(completedFocus) && TargetCurrent() &&
            ReferenceEquals(root.FocusedControl, target) && root.FocusedAttachmentVersion == attachment;
        if (!root.EnsureCurrentForInput() || !DestinationCurrent()) return false;
        root.RevealOwnedOperationTarget(target, attachment, DestinationCurrent);
        return DestinationCurrent();
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (!OwnsEditor(focusedPart, out _, out _)) return false;
        return key == EditorKey.Tab
            ? HandleGridTabPressed(root, focusedPart, shift, shortcut, alt, super)
            : HandleGridKeyPressed(root, focusedPart, key, shift, repeat, shortcut, alt);
    }

    internal override MovementRepeatTarget GetMovementRepeatTarget(Control focusedPart, EditorKey key) =>
        !HasPendingEdit && OwnsEditor(focusedPart, out _, out _) &&
        key is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down
            ? MovementRepeatTarget.Owner : MovementRepeatTarget.None;

    internal bool PointerSelect(GridPointerAction action, Control targetEditor, bool edit, Func<bool> continuationCurrent)
    {
        ArgumentNullException.ThrowIfNull(targetEditor);
        if (!OwnsEditor(targetEditor, out int row, out int column)) return false;
        RowState targetRow = _rows[row];
        Control? sourceEditor = _draftCell is { } activeDraft ? activeDraft.Row.DraftEditor : null;
        long sourceFocusAttachment = sourceEditor?.AttachmentVersion ?? 0;
        long sourceRowGeneration = _rowGeneration;
        long sourceEditGeneration = _editGeneration;
        long targetAttachment = targetEditor.AttachmentVersion;
        CellDisplay targetDisplay = targetRow.Displays[column];
        if (_draftCell is not null && _commitOnCellClick)
        {
            bool committed = TryCommitEdit(continuationCurrent);
            CapturePointerActionHandoff(action);
            if (!committed) return true;
        }
        else if (_draftCell is not null && !action.SameSelectedCell)
        {
            CancelEditCore();
        }
        if (!continuationCurrent()) return false;
        row = IndexOf(targetRow);
        if (row < 0 || (uint)column >= (uint)_columns.Count || targetRow.Element is not { } rowElement ||
            !ReferenceEquals(rowElement.Parent, _rowsContainer)) return false;
        if (!SelectCell(row, column, edit)) return false;
        if (sourceEditor is not null && !ReferenceEquals(sourceEditor, targetEditor) && _draftCell is null &&
            _editGeneration == sourceEditGeneration + 1 && _rowGeneration == sourceRowGeneration &&
            sourceEditor.AttachmentVersion != sourceFocusAttachment && targetDisplay.AttachmentVersion == targetAttachment &&
            ReferenceEquals(CurrentCellControl(targetRow, column), targetDisplay))
        {
            var handoff = new DraftFocusHandoff(sourceEditor, sourceFocusAttachment, sourceEditor.AttachmentVersion,
                targetRow.Identity, column, _rowGeneration, _editGeneration, targetDisplay, targetAttachment,
                targetRow.Values[column], targetRow.Values[column]);
            _draftFocusHandoff = handoff;
            TrackPendingFocusRepair(handoff, sourceEditor, sourceFocusAttachment);
            _pointerFocusHandoff = true;
            action.OperationHandoff = handoff;
        }
        return true;
    }

    private void BeginEdit(RowState row, int column, Control? pinnedControl = null)
    {
        if (IsCellReadOnly(row, column)) return;
        BeginBoundEdit(row, column);
        SelectionSnapshot previousSelection = CaptureSelection();
        _pendingDraftFocusReceipt = null;
        _draftFocusHandoff = null;
        (RowState Row, int Column)? previous = _selected ?? (_rows.Count > 0 ? (_rows[0], 0) : null);
        _keyedMutationRevision++;
        _selected = (row, column); _draftCell = (row, column); _draftText = row.Values[column]; _editGeneration++;
        long selectionRevision = _keyedMutationRevision;
        UpdateRealisedRows(pinnedControl: pinnedControl);
        SetValidationMessage(string.Empty);
        if (previous is { } old) ApplyCellState(old.Row, old.Column, false);
        ApplyCellState(row, column, true);
        BeginDraftAttachment(row, column, _draftText);
        if (_keyedMutationRevision == selectionRevision) RaiseSelectionChangedIfNeeded(previousSelection);
    }
    private void CancelEditCore()
    {
        _pendingDraftFocusReceipt = null;
        if (_draftCell is not { } draft) return;
        _draftCell = null; _draftText = null; _editGeneration++;
        CancelBoundEdit(draft.Row, draft.Column);
        if (IndexOf(draft.Row) >= 0)
        {
            ApplyCellState(draft.Row, draft.Column, IsSelectedCell(draft.Row, draft.Column));
            ReplaceDraftWithDisplay(draft.Row, draft.Column);
        }
        SetValidationMessage(string.Empty);
        AfterBoundEditEnded();
    }
    private void RefreshTabStops(long? expectedMutationRevision = null)
    {
        Func<bool>? continueCurrent = expectedMutationRevision is { } revision
            ? () => _keyedMutationRevision == revision : null;
        foreach (RowState row in _realisedRows.ToArray())
        for (int c = 0; c < row.Displays.Length; c++)
        {
            if (expectedMutationRevision is { } expected && _keyedMutationRevision != expected) return;
            ApplyCellState(row, c, IsEffectiveTabCell(row, c), continueCurrent);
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
        if (!_hasLayoutAllocation || _rows.Count == 0 || _rowsViewportHeight <= 0) return false;
        int first = Math.Clamp((int)Math.Floor(_rowsViewport.ScrollOffsetForLayout / LayoutMetrics.RowHeight), 0, _rows.Count - 1);
        return row.Index == first;
    }
    private bool IsRowVisible(int row, bool allowBeforeLayout = false)
    {
        if ((uint)row >= (uint)_rows.Count || !_hasLayoutAllocation && !allowBeforeLayout || _rowsViewportHeight <= 0) return false;
        double offset = _rowsViewport.ScrollOffsetForLayout;
        double top = row * LayoutMetrics.RowHeight;
        return top + LayoutMetrics.RowHeight > offset && top < offset + _rowsViewportHeight;
    }
    private void ApplyCellState(RowState row, int column, bool tabStop, Func<bool>? continueCurrent = null)
    {
        Control? cell = CurrentCellControl(row, column); if (cell is null) return;
        bool editing = IsDraftCell(row, column);
        bool selected = IsSelectedCell(row, column);
        cell.IsTabStop = tabStop;
        if (continueCurrent?.Invoke() == false) return;
        if (cell is TextBox editor) editor.IsReadOnly = IsCellReadOnly(row, column) || !editing;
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
        int index = rowElement.FindChildIndexByReferenceChecked(display);
        if (index < 0) return;
        rowElement.RemoveChild(display);
        Control editor = CreateDraftEditor(_columns[column], text);
        editor.AddClass("datagrid-cell");
        SetCellStyle(editor, _columns[column].Width, LayoutMetrics.RowHeight);
        switch (editor)
        {
            case TextBox textBox:
                textBox.OwnerTextChanged += (_, _) => OnEditorChanged(row, column, textBox);
                break;
            case CheckBox checkBox:
                checkBox.OwnerCheckedChanged += (_, args) => SetDraftValue(row, column, checkBox, args.IsChecked ? "true" : "false");
                break;
            case DropDownList dropDown:
                dropDown.OwnerSelectionChanged += (_, args) =>
                {
                    if (args.NewValue is { } value) SetDraftValue(row, column, dropDown, value);
                };
                break;
        }
        row.DraftEditor = editor;
        row.DraftColumn = column;
        rowElement.InsertChild(index, editor);
        SetCellStateClass(editor, "datagrid-cell-selected", IsSelectedCell(row, column));
        SetCellStateClass(editor, "datagrid-cell-draft", true);
    }

    private Control CreateDraftEditor(DataGridColumn column, string value) => column.EditorKind switch
    {
        DataGridColumnEditorKind.Text => new TextBox(this)
            { Text = value, IsTabStop = true, IsReadOnly = false, Tag = "input" },
        DataGridColumnEditorKind.CheckBox => new CheckBox(this)
            { IsChecked = value == "true", IsTabStop = true, Tag = "input" },
        DataGridColumnEditorKind.FixedChoice => new DropDownList(
            column.Choices.Select(static choice => new DropDownOption(choice, choice)),
            column.FindChoiceIndex(value), this)
            { IsTabStop = true, Tag = "input" },
        _ => throw new InvalidOperationException("The DataGrid column editor kind is not supported.")
    };

    private void ReplaceDraftWithDisplay(RowState row, int column) =>
        ReplaceDraftWithDisplay(row, column, out _);

    private void ReplaceDraftWithDisplay(RowState row, int column, out DraftFocusHandoff? focusHandoff,
        string? submittedText = null, string? committedText = null)
    {
        focusHandoff = null;
        Control? editor = row.DraftEditor;
        if (editor is null || row.DraftColumn != column) return;
        long focusAttachment = editor.AttachmentVersion;
        if (row.Element is not { } rowElement || (uint)column >= (uint)row.Displays.Length) return;
        int index = rowElement.FindChildIndexByReferenceChecked(editor);
        rowElement.RemoveChild(editor);
        row.DraftEditor = null;
        row.DraftColumn = -1;
        row.Displays[column].Text = row.Values[column];
        if (index >= 0) rowElement.InsertChild(index, row.Displays[column]);
        editor.Dispose();
        DraftFocusHandoff handoff = new(editor, focusAttachment, editor.AttachmentVersion, row.Identity, column,
            _rowGeneration, _editGeneration, row.Displays[column], row.Displays[column].AttachmentVersion,
            submittedText ?? row.Values[column], committedText ?? row.Values[column]);
        focusHandoff = handoff;
        _draftFocusHandoff = handoff;
        TrackPendingFocusRepair(handoff, editor, focusAttachment);
        ApplyCellState(row, column, IsSelectedCell(row, column));
        UpdateRealisedRows();
    }
    private static void SetCellStateClass(UiElement cell, string className, bool enabled)
    {
        if (cell.HasClass(className) == enabled) return;
        if (enabled) cell.AddClass(className); else cell.RemoveClass(className);
    }
    private void SetValidationMessage(string message, RowState? preserveDraftRow = null)
    {
        string previous = _validationLabel.Text;
        if (string.Equals(previous, message, StringComparison.Ordinal) && _layoutMetricsAllocationCurrent) return;
        double previousHeight = Math.Min(string.IsNullOrEmpty(previous) ? 0 : LayoutMetrics.ValidationBandHeight, _allocatedHeight);
        long preserveDraftGeneration = _editGeneration;
        _validationLabel.Text = message;
        double nextHeight = Math.Min(ValidationStatusHeight, _allocatedHeight);
        if (!_layoutMetricsAllocationCurrent || previousHeight != nextHeight)
        {
            RowState? currentDraftRow = preserveDraftRow is not null && _editGeneration == preserveDraftGeneration &&
                _draftCell is { } draft && ReferenceEquals(draft.Row, preserveDraftRow) ? preserveDraftRow : null;
            ApplyAllocatedHeight(_allocatedHeight, ValidationStatusHeight,
                preserveDraftRow: previousHeight == 0 && nextHeight > 0 ? currentDraftRow : null);
        }
    }
    private int IndexOf(RowState row) => (uint)row.Index < (uint)_rows.Count && ReferenceEquals(_rows[row.Index], row) ? row.Index : -1;
    private UiElement BuildHeader()
    {
        var header = CreateRow(LayoutMetrics.HeaderHeight);
        foreach (DataGridColumn column in _columns) { var label = new Label { Text = column.Header, IsTabStop = false }; SetCellStyle(label, column.Width, LayoutMetrics.HeaderHeight); header.AddChild(label); }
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
        UiElement element = CreateRow(LayoutMetrics.RowHeight); row.Element = element; row.Displays = new CellDisplay[_columns.Count];
        _rowStatesByElement.Add(element, row);
        for (int c = 0; c < _columns.Count; c++)
        {
            int column = c;
            var display = new CellDisplay(this, row, c) { IsTabStop = false, Tag = "input" };
            display.AddClass("datagrid-cell");
            if (_columns[c].EditorKind == DataGridColumnEditorKind.CheckBox) display.AddClass("gubb-choice");
            display.Text = row.Values[c];
            SetCellStyle(display, _columns[c].Width, LayoutMetrics.RowHeight);
            row.Displays[c] = display; element.AddChild(display);
            ApplyCellState(row, c, IsEffectiveTabCell(row, c));
        }
        return element;
    }
    private bool PrepareRealisedRowsForLayout(Control? focusedControl, long focusedAttachment,
        bool allowStyleReuse)
    {
        PendingRowStyleReuse? pending = _pendingRowStyleReuse;
        if (pending is not null && ReferenceEquals(_pendingRowStyleReuse, pending)) _pendingRowStyleReuse = null;

        List<RowStyleReuseCandidate>? before = null;
        RowStylePreparationAttempt? attempt = null;
        bool hadDraftFocusHandoff;
        bool rowsUpdated;
        try
        {
            hadDraftFocusHandoff = _draftFocusHandoff is not null;
            if (_draftFocusHandoff is { } handoff)
            {
                if (ReferenceEquals(focusedControl, handoff.Source) && focusedAttachment == handoff.FocusAttachment)
                {
                    int row = IndexOf(handoff.Target.Row);
                    if (row >= 0 && !IsRowVisible(row)) _rowsViewport.ScrollTo(row * LayoutMetrics.RowHeight);
                }
                else _draftFocusHandoff = null;
            }

            Control? pinnedControl = GetPinnedRealisedControl(focusedControl, focusedAttachment);

            RealisedRowRange range = CalculateRealisedRowRange(_rowsViewport.ScrollOffsetForLayout, pinnedControl);
            bool sameTopology = IsPublishedRealisedTopologyCurrent(range);
            bool sameTabFacts = IsPublishedRealisedTabStateCurrent(range);
            if (!hadDraftFocusHandoff && sameTopology && sameTabFacts)
            {
                _preparedRowStyleReuseCandidates = Array.Empty<StyleResolver.StructuralReuseCandidate>();
                _preparedRowStyleReuseEligible = false;
                rowsUpdated = false;
                return true;
            }

            bool captureStyleReuseCandidates = !hadDraftFocusHandoff && allowStyleReuse && pending is not null &&
                IsPendingRowStyleReuseCurrent(pending);
            if (captureStyleReuseCandidates)
            {
                attempt = new(pending!);
                _activeRowStylePreparation = attempt;
            }
            if (captureStyleReuseCandidates && !sameTopology)
                foreach (RowState row in _realisedRows)
                    if (CaptureRowStyleReuseCandidate(row) is { } candidate) (before ??= []).Add(candidate);

            rowsUpdated = UpdateRealisedRows(_rowsViewport.ScrollOffsetForLayout,
                pinnedControl: pinnedControl, precomputedRange: range,
                allowVisibleFirstTabUpdate: !hadDraftFocusHandoff);
        }
        finally
        {
            if (attempt is not null && ReferenceEquals(_activeRowStylePreparation, attempt))
                _activeRowStylePreparation = null;
        }

        if (attempt is not null && attempt.Valid && IsRowStylePreparationOwnerCurrent(attempt.Pending) &&
            attempt.Pending.RowGeneration == _rowGeneration)
        {
            List<StyleResolver.StructuralReuseCandidate>? current = null;
            if (before is not null)
                foreach (RowStyleReuseCandidate candidate in before)
                    if (!attempt.TouchedRows.Contains(candidate.Element) && IsCurrentRowStyleReuseCandidate(candidate))
                        (current ??= []).Add(new(candidate.Element, candidate.Attachment, candidate.ChildStructureRevision));
            _preparedRowStyleReuseCandidates = current is null
                ? Array.Empty<StyleResolver.StructuralReuseCandidate>() : current;
            _preparedRowStyleReuseEligible = true;
        }
        else
        {
            _preparedRowStyleReuseCandidates = Array.Empty<StyleResolver.StructuralReuseCandidate>();
            _preparedRowStyleReuseEligible = false;
        }
        return !hadDraftFocusHandoff && !rowsUpdated;
    }

    private Control? GetPinnedRealisedControl(Control? focusedControl, long focusedAttachment)
    {
        Control? pinnedControl = _preparedLayoutMetrics.HasValue ? focusedControl : null;
        if (focusedControl is CellDisplay { IsDisposed: false } focusedDisplay &&
            focusedDisplay.AttachmentVersion == focusedAttachment &&
            OwnsEditor(focusedDisplay, out int focusedRow, out _) &&
            (uint)focusedRow < (uint)_rows.Count &&
            (_pendingCellReveal is not null || ReferenceEquals(_lastPinnedRealisedRow, _rows[focusedRow])))
        {
            pinnedControl = focusedDisplay;
        }

        return pinnedControl;
    }

    internal override bool CanReuseSettledScrollLayout(Control? focusedControl, long focusedAttachment)
    {
        if (!_hasLayoutAllocation || _pendingCellReveal is not null || _draftFocusHandoff is not null ||
            !_layoutMetricsAllocationCurrent)
            return false;

        RealisedRowRange range = CalculateRealisedRowRange(_rowsViewport.ScrollOffsetForLayout,
            GetPinnedRealisedControl(focusedControl, focusedAttachment));
        return IsPublishedRealisedTopologyCurrent(range) && IsPublishedRealisedTabStateCurrent(range);
    }

    private RowStyleReuseCandidate? CaptureRowStyleReuseCandidate(RowState row)
    {
        if (row.Element is not { } element || row.DraftEditor is not null || !ReferenceEquals(element.Parent, _rowsContainer) ||
            element.OwnerThreadId is null || element.IsDisposed || element.HasDetachingNodeInSubtree() ||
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

    private RealisedRowRange CalculateRealisedRowRange(double? requestedOffset, Control? pinnedControl,
        bool allowBeforeLayout = false)
    {
        int count = _rows.Count;
        double extent = count * LayoutMetrics.RowHeight;
        double height = !_hasLayoutAllocation && !allowBeforeLayout ? 0 : Math.Max(0, _rowsViewportHeight);
        double offset = requestedOffset ?? _rowsViewport.ScrollOffsetForLayout;
        if (!double.IsFinite(offset)) offset = 0;
        offset = Math.Clamp(offset, 0, Math.Max(0, extent - height));
        int visibleFirst = count == 0 || height <= 0 ? 0 :
            Math.Clamp((int)Math.Floor(offset / LayoutMetrics.RowHeight), 0, count - 1);
        int visibleEnd = count == 0 || height <= 0 ? 0 :
            Math.Clamp((int)Math.Ceiling((offset + height) / LayoutMetrics.RowHeight), visibleFirst + 1, count);
        (long tabRowIdentity, int tabColumn) = GetEffectiveTabEntry(count, height, offset, visibleFirst);
        int first = height <= 0 ? 0 : Math.Max(0, visibleFirst - 2);
        int end = height <= 0 ? 0 : Math.Min(count, visibleEnd + 2);
        RowState? pinnedRow = _draftCell is { } activeDraft && IndexOf(activeDraft.Row) >= 0 &&
            (activeDraft.Row.Index < first || activeDraft.Row.Index >= end) ? activeDraft.Row : null;
        if (pinnedRow is null && _draftFocusHandoff is { } handoff && IndexOf(handoff.Target.Row) >= 0 &&
            (handoff.Target.Row.Index < first || handoff.Target.Row.Index >= end))
            pinnedRow = handoff.Target.Row;
        if (pinnedRow is null && pinnedControl is not null && OwnsEditor(pinnedControl, out int focusedRow, out _) &&
            (uint)focusedRow < (uint)_rows.Count && (_rows[focusedRow].Index < first || _rows[focusedRow].Index >= end))
            pinnedRow = _rows[focusedRow];
        return new(count, _rowGeneration, extent, visibleFirst, first, end, tabRowIdentity, tabColumn, pinnedRow);
    }

    private bool IsPublishedRealisedTopologyCurrent(RealisedRowRange range) =>
        _lastRealisedFirst == range.First && _lastRealisedEnd == range.End &&
        _lastRealisedModelCount == range.Count && _lastRealisedRowGeneration == range.RowGeneration &&
        ReferenceEquals(_lastPinnedRealisedRow, range.PinnedRow) &&
        _realisedRows.Count == range.End - range.First + (range.PinnedRow is null ? 0 : 1);

    private bool IsPublishedRealisedTabStateCurrent(RealisedRowRange range) =>
        _lastVisibleFirst == range.VisibleFirst && _lastEffectiveTabRowIdentity == range.TabRowIdentity &&
        _lastEffectiveTabColumn == range.TabColumn;

    private bool IsCurrentRowStyleReuseCandidate(RowStyleReuseCandidate candidate)
    {
        if (!_rowStatesByElement.TryGetValue(candidate.Element, out RowState? row) || row.Identity != candidate.Identity ||
            !ReferenceEquals(row.Element, candidate.Element) || !_realisedRows.Contains(row) ||
            (uint)row.Index >= (uint)_rows.Count || !ReferenceEquals(_rows[row.Index], row) ||
            !ReferenceEquals(candidate.Element.Parent, _rowsContainer) || candidate.Element.AttachmentVersion != candidate.Attachment ||
            candidate.Element.ChildStructureRevision != candidate.ChildStructureRevision ||
            candidate.Element.IsDisposed || candidate.Element.HasDetachingNodeInSubtree()) return false;
        return CaptureRowStyleReuseCandidate(row) is not null;
    }

    private bool UpdateRealisedRows(double? requestedOffset = null, bool refreshTabStops = true,
        long? expectedKeyedMutationRevision = null, Control? pinnedControl = null,
        RealisedRowRange? precomputedRange = null, bool allowVisibleFirstTabUpdate = false,
        bool allowBeforeLayout = false)
    {
        long expectedEditGeneration = _editGeneration;
        long expectedRowGeneration = _rowGeneration;
        long expectedAttachment = AttachmentVersion;
        UiElement expectedRowsContainer = _rowsContainer;
        bool IsCurrentKeyedUpdate() => expectedKeyedMutationRevision is null ||
            (!IsDisposed && _keyedMutationRevision == expectedKeyedMutationRevision && _editGeneration == expectedEditGeneration &&
                _rowGeneration == expectedRowGeneration && AttachmentVersion == expectedAttachment &&
                ReferenceEquals(_rowsContainer, expectedRowsContainer));

        RealisedRowRange range = precomputedRange ?? CalculateRealisedRowRange(requestedOffset, pinnedControl,
            allowBeforeLayout);
        int count = range.Count;
        double extent = range.Extent;
        int visibleFirst = range.VisibleFirst;
        int first = range.First;
        int end = range.End;
        long tabRowIdentity = range.TabRowIdentity;
        int tabColumn = range.TabColumn;
        RowState? pinnedRow = range.PinnedRow;
        if (IsPublishedRealisedTopologyCurrent(range))
        {
            if (IsPublishedRealisedTabStateCurrent(range)) return false;
            if (precomputedRange.HasValue && allowVisibleFirstTabUpdate && refreshTabStops && _draftFocusHandoff is null)
            {
                int oldVisibleFirst = _lastVisibleFirst;
                long oldTabRowIdentity = _lastEffectiveTabRowIdentity;
                int oldTabColumn = _lastEffectiveTabColumn;
                long mutationRevision = _keyedMutationRevision;
                long rowsContainerAttachment = expectedRowsContainer.AttachmentVersion;
                RowState? oldRow = (uint)oldVisibleFirst < (uint)_rows.Count ? _rows[oldVisibleFirst] : null;
                RowState? newRow = (uint)visibleFirst < (uint)_rows.Count ? _rows[visibleFirst] : null;
                (RowState Row, UiElement Element, Control Cell, long Identity, long RowAttachment, long CellAttachment)? Capture(RowState? row)
                {
                    if (row is null || row.Index != (ReferenceEquals(row, oldRow) ? oldVisibleFirst : visibleFirst) ||
                        !_realisedRows.Contains(row) || row.Element is not { } element ||
                        !ReferenceEquals(element.Parent, expectedRowsContainer) || element.IsDisposed || element.IsDetaching ||
                        element.OwnerThreadId != OwnerThreadId ||
                        row.Displays.Length == 0 || CurrentCellControl(row, 0) is not { } cell || cell.IsDisposed || cell.IsDetaching ||
                        !ReferenceEquals(cell.Parent, element) || cell.OwnerThreadId != OwnerThreadId) return null;
                    return (row, element, cell, row.Identity, element.AttachmentVersion, cell.AttachmentVersion);
                }

                var oldCell = Capture(oldRow);
                var newCell = ReferenceEquals(oldRow, newRow) ? oldCell : Capture(newRow);
                bool IsCurrentVisibleFirstCell((RowState Row, UiElement Element, Control Cell, long Identity,
                    long RowAttachment, long CellAttachment)? snapshot)
                {
                    if (!IsCurrentKeyedUpdate() || IsDisposed || _keyedMutationRevision != mutationRevision ||
                        _editGeneration != expectedEditGeneration || _rowGeneration != range.RowGeneration ||
                        AttachmentVersion != expectedAttachment || !ReferenceEquals(_rowsContainer, expectedRowsContainer) ||
                        _draftFocusHandoff is not null ||
                        expectedRowsContainer.AttachmentVersion != rowsContainerAttachment ||
                        !IsPublishedRealisedTopologyCurrent(range) ||
                        _lastVisibleFirst != oldVisibleFirst || _lastEffectiveTabRowIdentity != oldTabRowIdentity ||
                        _lastEffectiveTabColumn != oldTabColumn) return false;
                    if (snapshot is not { } item) return true;
                    int index = ReferenceEquals(item.Row, oldRow) ? oldVisibleFirst : visibleFirst;
                    return (uint)index < (uint)_rows.Count && ReferenceEquals(_rows[index], item.Row) &&
                        item.Row.Identity == item.Identity && item.Row.Index == index && _realisedRows.Contains(item.Row) &&
                        ReferenceEquals(item.Row.Element, item.Element) && !item.Element.IsDisposed && !item.Element.IsDetaching &&
                        item.Element.OwnerThreadId == OwnerThreadId && item.Element.AttachmentVersion == item.RowAttachment &&
                        ReferenceEquals(item.Element.Parent, expectedRowsContainer) &&
                        ReferenceEquals(CurrentCellControl(item.Row, 0), item.Cell) && !item.Cell.IsDisposed &&
                        item.Cell.IsAttached && !item.Cell.IsDetaching &&
                        item.Cell.AttachmentVersion == item.CellAttachment && item.Cell.OwnerThreadId == OwnerThreadId &&
                        ReferenceEquals(item.Cell.Parent, item.Element);
                }

                bool IsCurrentVisibleFirstUpdate() => IsCurrentVisibleFirstCell(oldCell) && IsCurrentVisibleFirstCell(newCell);
                if (oldCell is not null && newCell is not null && IsCurrentVisibleFirstUpdate())
                {
                    ApplyCellState(oldCell.Value.Row, 0, IsEffectiveTabCell(oldCell.Value.Row, 0), IsCurrentVisibleFirstUpdate);
                    if (!IsCurrentVisibleFirstUpdate()) return true;
                    if (!ReferenceEquals(oldCell.Value.Cell, newCell.Value.Cell))
                    {
                        ApplyCellState(newCell.Value.Row, 0, IsEffectiveTabCell(newCell.Value.Row, 0), IsCurrentVisibleFirstUpdate);
                        if (!IsCurrentVisibleFirstUpdate()) return true;
                    }
                    _lastRealisedFirst = first; _lastRealisedEnd = end; _lastVisibleFirst = visibleFirst; _lastRealisedModelCount = count;
                    _lastEffectiveTabRowIdentity = tabRowIdentity; _lastEffectiveTabColumn = tabColumn;
                    _lastRealisedRowGeneration = range.RowGeneration; _lastPinnedRealisedRow = pinnedRow;
                    return true;
                }
            }
        }
        List<RowState> wanted = [];
        for (int index = first; index < end; index++) wanted.Add(_rows[index]);
        if (pinnedRow is { } draftRow)
        {
            int insertion = wanted.FindIndex(row => row.Index > draftRow.Index);
            if (insertion < 0) wanted.Add(draftRow); else wanted.Insert(insertion, draftRow);
        }
        var wantedSet = new HashSet<RowState>(wanted);
        double leadingHeight = wanted.Count == 0 ? extent : wanted[0].Index * LayoutMetrics.RowHeight;
        int betweenIndex = -1;
        for (int index = 1; index < wanted.Count; index++)
            if (wanted[index].Index > wanted[index - 1].Index + 1) { betweenIndex = index; break; }
        double betweenHeight = betweenIndex < 0 ? 0 :
            (wanted[betweenIndex].Index - wanted[betweenIndex - 1].Index - 1) * LayoutMetrics.RowHeight;
        double trailingHeight = wanted.Count == 0 ? 0 : (count - wanted[^1].Index - 1) * LayoutMetrics.RowHeight;
        bool sameRows = _realisedRows.SetEquals(wantedSet);
        bool sameGaps = _leadingRowsSpacerHeight == leadingHeight && _betweenRowsSpacerHeight == betweenHeight &&
            _trailingRowsSpacerHeight == trailingHeight;
        List<UiNode> desiredChildrenForSameRows = sameRows && sameGaps
            ? BuildRealisedChildOrder(wanted, leadingHeight, betweenIndex, betweenHeight, trailingHeight) : [];
        bool sameChildMembers = desiredChildrenForSameRows.Count == _rowsContainer.InternalChildren.Count &&
            new HashSet<UiNode>(desiredChildrenForSameRows, ReferenceEqualityComparer.Instance)
                .SetEquals(_rowsContainer.InternalChildren);
        if (sameRows && sameGaps && sameChildMembers)
        {
            bool effectiveEntryChanged = _lastEffectiveTabRowIdentity != tabRowIdentity || _lastEffectiveTabColumn != tabColumn;
            List<UiNode> desiredChildren = desiredChildrenForSameRows;

            bool orderChanged = desiredChildren.Count != _rowsContainer.InternalChildren.Count ||
                desiredChildren.Where((child, index) => index >= _rowsContainer.InternalChildren.Count ||
                    !ReferenceEquals(child, _rowsContainer.InternalChildren[index])).Any();
            UiElement rowsContainer = _rowsContainer;
            if (refreshTabStops && effectiveEntryChanged) RefreshTabStops();
            if (!IsCurrentKeyedUpdate() || !ReferenceEquals(_rowsContainer, rowsContainer)) return true;
            if (orderChanged) rowsContainer.CommitChildPermutation(desiredChildren);
            if (!IsCurrentKeyedUpdate() || !ReferenceEquals(_rowsContainer, rowsContainer)) return true;
            _lastRealisedFirst = first; _lastRealisedEnd = end; _lastVisibleFirst = visibleFirst; _lastRealisedModelCount = count;
            _lastEffectiveTabRowIdentity = tabRowIdentity; _lastEffectiveTabColumn = tabColumn;
            _lastRealisedRowGeneration = _rowGeneration; _lastPinnedRealisedRow = pinnedRow;
            return true;
        }

        RemoveRowsSpacer(_leadingRowsSpacer);
        if (!IsCurrentKeyedUpdate()) return true;
        RemoveRowsSpacer(_betweenRowsSpacer);
        if (!IsCurrentKeyedUpdate()) return true;
        RemoveRowsSpacer(_trailingRowsSpacer);
        if (!IsCurrentKeyedUpdate()) return true;
        List<Exception>? retirementErrors = null;
        bool stillOwnedObsoleteRow = false;
        foreach (RowState old in _realisedRows.ToArray())
        {
            if (wantedSet.Contains(old)) continue;
            if (old.Element is { } oldElement)
            {
                if (oldElement.IsDetaching)
                {
                    ThrowRealisedRetirementErrors(retirementErrors);
                    return true;
                }
                if (RetireObsoleteRealisedRow(old, oldElement, _rowsContainer, retirementErrors ??= []))
                {
                    stillOwnedObsoleteRow = true;
                    if (!IsCurrentKeyedUpdate())
                    {
                        ThrowRealisedRetirementErrors(retirementErrors);
                        return true;
                    }
                    continue;
                }
            }
            else _realisedRows.Remove(old);
            if (!IsCurrentKeyedUpdate())
            {
                ThrowRealisedRetirementErrors(retirementErrors);
                return true;
            }
        }
        if (stillOwnedObsoleteRow)
        {
            if (retirementErrors is not { Count: > 0 })
                (retirementErrors ??= []).Add(new InvalidOperationException("A DataGrid row scheduled for retirement remains attached to its rows container."));
            ThrowRealisedRetirementErrors(retirementErrors);
        }
        if (retirementErrors is { Count: > 0 }) ThrowRealisedRetirementErrors(retirementErrors);
        foreach (RowState row in wanted)
        {
            if (row.Element is null)
            {
                UiElement element = BuildRow(row);
                _realisedRows.Add(row);
                int insertAt = _rowsContainer.InternalChildren.Count;
                for (int childIndex = 0; childIndex < _rowsContainer.InternalChildren.Count; childIndex++)
                {
                    if (_rowsContainer.InternalChildren[childIndex] is UiElement existing &&
                        _rowStatesByElement.TryGetValue(existing, out RowState? existingRow) && existingRow.Index > row.Index)
                    { insertAt = childIndex; break; }
                }
                _rowsContainer.InsertChild(insertAt, element);
                if (!IsCurrentKeyedUpdate()) return true;
            }
            else _realisedRows.Add(row);
        }
        _leadingRowsSpacerHeight = leadingHeight;
        _betweenRowsSpacerHeight = betweenHeight;
        _trailingRowsSpacerHeight = trailingHeight;
        SetRowsSpacerHeight(_leadingRowsSpacer, leadingHeight);
        if (!IsCurrentKeyedUpdate()) return true;
        SetRowsSpacerHeight(_betweenRowsSpacer, betweenHeight);
        if (!IsCurrentKeyedUpdate()) return true;
        SetRowsSpacerHeight(_trailingRowsSpacer, trailingHeight);
        if (!IsCurrentKeyedUpdate()) return true;
        if (wanted.Count > 0)
        {
            if (leadingHeight > 0) _rowsContainer.InsertChild(
                _rowsContainer.FindChildIndexByReferenceChecked(wanted[0].Element!), _leadingRowsSpacer);
            if (!IsCurrentKeyedUpdate()) return true;
            if (betweenHeight > 0) _rowsContainer.InsertChild(
                _rowsContainer.FindChildIndexByReferenceChecked(wanted[betweenIndex].Element!), _betweenRowsSpacer);
            if (!IsCurrentKeyedUpdate()) return true;
            if (trailingHeight > 0) _rowsContainer.AddChild(_trailingRowsSpacer);
            if (!IsCurrentKeyedUpdate()) return true;
        }
        else if (leadingHeight > 0)
        {
            _rowsContainer.AddChild(_leadingRowsSpacer);
            if (!IsCurrentKeyedUpdate()) return true;
        }

        List<UiNode> finalChildren = BuildRealisedChildOrder(wanted, leadingHeight, betweenIndex, betweenHeight, trailingHeight);
        _rowsContainer.CommitChildPermutation(finalChildren);
        if (!IsCurrentKeyedUpdate()) return true;
        if (refreshTabStops) RefreshTabStops();
        if (!IsCurrentKeyedUpdate()) return true;
        _lastRealisedFirst = first; _lastRealisedEnd = end; _lastVisibleFirst = visibleFirst; _lastRealisedModelCount = count;
        _lastEffectiveTabRowIdentity = tabRowIdentity; _lastEffectiveTabColumn = tabColumn;
        _lastRealisedRowGeneration = _rowGeneration; _lastPinnedRealisedRow = pinnedRow;
        return true;
    }

    private List<UiNode> BuildRealisedChildOrder(IReadOnlyList<RowState> wanted, double leadingHeight,
        int betweenIndex, double betweenHeight, double trailingHeight)
    {
        List<UiNode> children = [];
        if (wanted.Count == 0)
        {
            if (leadingHeight > 0) children.Add(_leadingRowsSpacer);
            return children;
        }

        for (int index = 0; index < wanted.Count; index++)
        {
            if (index == 0 && leadingHeight > 0) children.Add(_leadingRowsSpacer);
            if (index == betweenIndex && betweenHeight > 0) children.Add(_betweenRowsSpacer);
            children.Add(wanted[index].Element!);
        }
        if (trailingHeight > 0) children.Add(_trailingRowsSpacer);
        return children;
    }

    private bool RetireObsoleteRealisedRow(RowState row, UiElement element, UiElement rowsContainer, List<Exception> errors)
    {
        bool rowStillMapsElement = ReferenceEquals(row.Element, element) &&
            _rowStatesByElement.TryGetValue(element, out RowState? mappedRow) && ReferenceEquals(mappedRow, row);
        if (!rowStillMapsElement || !ReferenceEquals(element.Parent, rowsContainer))
        {
            if (ReferenceEquals(row.Element, element))
            {
                if (_rowStatesByElement.TryGetValue(element, out RowState? mapped) && ReferenceEquals(mapped, row))
                    _rowStatesByElement.Remove(element);
                row.Element = null;
                row.Displays = [];
            }
            _realisedRows.Remove(row);
            return ReferenceEquals(element.Parent, rowsContainer);
        }

        long parentLink = element.ParentLinkRevision;
        long attachment = element.AttachmentVersion;
        bool wasAttached = element.OwnerThreadId.HasValue;
        Exception? removalError = null;
        bool removed = false;
        try { removed = rowsContainer.RemoveChild(element); }
        catch (Exception error) { removalError = error; errors.Add(error); }

        long detachedParentLink = unchecked(parentLink + 1);
        long detachedAttachment = wasAttached ? unchecked(attachment + 1) : attachment;
        bool isExactDetachedRow = ReferenceEquals(element.Parent, null) && element.ParentLinkRevision == detachedParentLink &&
            element.AttachmentVersion == detachedAttachment && !element.OwnerThreadId.HasValue;
        bool rowStillOwnsElement = ReferenceEquals(row.Element, element) &&
            _rowStatesByElement.TryGetValue(element, out mappedRow) && ReferenceEquals(mappedRow, row);
        if (isExactDetachedRow)
        {
            if (_rowStatesByElement.TryGetValue(element, out mappedRow) && ReferenceEquals(mappedRow, row))
                _rowStatesByElement.Remove(element);
            if (ReferenceEquals(row.Element, element))
            {
                row.Element = null;
                row.Displays = [];
                _realisedRows.Remove(row);
            }
            if (!element.IsDisposed)
            {
                try { element.Dispose(); }
                catch (Exception error) { errors.Add(error); }
            }
            return false;
        }

        if (!rowStillOwnsElement)
        {
            if (ReferenceEquals(row.Element, element))
            {
                row.Element = null;
                row.Displays = [];
                _realisedRows.Remove(row);
            }
            return ReferenceEquals(element.Parent, rowsContainer);
        }

        if (!ReferenceEquals(element.Parent, rowsContainer) || element.ParentLinkRevision != parentLink ||
            element.AttachmentVersion != attachment || element.IsDisposed)
        {
            _rowStatesByElement.Remove(element);
            if (ReferenceEquals(row.Element, element))
            {
                row.Element = null;
                row.Displays = [];
                _realisedRows.Remove(row);
            }
            return false;
        }

        if (removalError is null && !removed)
            errors.Add(new InvalidOperationException("The exact obsolete DataGrid row remained attached after removal."));
        return true;
    }

    private static void ThrowRealisedRetirementErrors(List<Exception>? errors)
    {
        if (errors is not { Count: > 0 }) return;
        if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        throw new AggregateException("DataGrid realised-row retirement encountered multiple failures.", errors);
    }

    private (long RowIdentity, int Column) GetEffectiveTabEntry(int count, double height, double offset, int visibleFirst)
    {
        if (count == 0 || height <= 0) return (0, -1);
        if (_selected is { } selected && IndexOf(selected.Row) >= 0 &&
            selected.Row.Index * LayoutMetrics.RowHeight + LayoutMetrics.RowHeight > offset && selected.Row.Index * LayoutMetrics.RowHeight < offset + height)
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
        if (ReferenceEquals(spacer.Parent, _rowsContainer)) _rowsContainer.RemoveChild(spacer);
    }
    private void OnEditorChanged(RowState row, int column, TextBox editor)
    {
        SetDraftValue(row, column, editor, editor.Text);
    }

    private void SetDraftValue(RowState row, int column, Control editor, string value)
    {
        if (IndexOf(row) < 0) return;
        if (!ReferenceEquals(row.DraftEditor, editor) || row.Element is not { } rowElement) return;
        if (!ReferenceEquals(editor.Parent, rowElement) || !ReferenceEquals(rowElement.Parent, _rowsContainer)) return;
        if (_draftCell is not { } draft || !ReferenceEquals(draft.Row, row) || draft.Column != column) return;
        if (string.Equals(_draftText, value, StringComparison.Ordinal)) return;
        _draftText = value;
        _editGeneration++;
        SetValidationMessage(string.Empty);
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
    private void SetCellStyle(UiElement cell, double width, double height)
    {
        cell.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        cell.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(width));
        cell.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(width));
        cell.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        cell.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        cell.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
    }
    internal override void ReleaseOwnedResources()
    {
        _pendingCellReveal = null;
        DisconnectBoundItems();
        ControlCoordinator? inputCoordinator = _inputCoordinator;
        long inputCoordinatorAttachment = _inputCoordinatorAttachment;
        if (inputCoordinator is not null)
            UnbindInputCoordinator(inputCoordinator, inputCoordinatorAttachment);

        ClearGridClickCandidate();
        _pendingDraftFocusReceipt = null;
        _activePointerPress = null;
        _editGeneration++; _draftCell = null; _draftText = null; _draftFocusHandoff = null;
        _cellChanged = null; _cellValidating = null; _selectionChanged = null;
    }
    internal override void OnDetaching()
    {
        _pendingCellReveal = null;
        DisconnectBoundItems();
        ControlCoordinator? inputCoordinator = _inputCoordinator;
        long inputCoordinatorAttachment = _inputCoordinatorAttachment;
        if (inputCoordinator is not null)
            UnbindInputCoordinator(inputCoordinator, inputCoordinatorAttachment);

        ClearGridClickCandidate();
        _pendingDraftFocusReceipt = null;
        _activePointerPress = null;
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
            TextBox.ValidateSingleLineText(column.Header);
            ValidateColumn(column);
            if (!double.IsFinite(column.Width) || column.Width <= 0 || !double.IsFinite(totalWidth + column.Width))
                throw new ArgumentException("Column widths and their sum must be positive and finite.", nameof(columns));
            totalWidth += column.Width;
        }
        return Array.AsReadOnly(copy);
    }
    private List<RowState> CopyRows(IEnumerable<IReadOnlyList<string>> rows, IReadOnlyList<DataGridColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var copy = new List<RowState>();
        foreach (IReadOnlyList<string> row in rows)
        {
            if (row is null || row.Count != columns.Count)
                throw new ArgumentException("Each row must contain one cell per column.", nameof(rows));
            var cells = new string[columns.Count];
            for (int column = 0; column < columns.Count; column++)
            {
                string text = row[column];
                ValidateCellValue(columns[column], text, nameof(rows));
                cells[column] = text;
            }
            if (_nextRowIdentity == long.MaxValue) throw new InvalidOperationException("DataGrid row identity space is exhausted.");
            copy.Add(new RowState(cells, ++_nextRowIdentity) { Index = copy.Count });
        }
        return copy;
    }

    private static void ValidateColumn(DataGridColumn column)
    {
        switch (column.EditorKind)
        {
            case DataGridColumnEditorKind.Text when column.Choices.Count == 0:
            case DataGridColumnEditorKind.CheckBox when column.Choices.Count == 0:
                return;
            case DataGridColumnEditorKind.FixedChoice when column.Choices.Count > 0:
                return;
            default:
                throw new ArgumentException("A DataGrid column has invalid editor metadata.", nameof(column));
        }
    }

    internal void ValidateBoundCellValue(int column, string value) =>
        ValidateCellValue(_columns[column], value, "value");

    private static void ValidateCellValue(DataGridColumn column, string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        TextBox.ValidateSingleLineText(value);
        if (!column.AcceptsValue(value))
            throw new ArgumentException($"The value is not valid for the '{column.Header}' DataGrid column.", parameterName);
    }
}
