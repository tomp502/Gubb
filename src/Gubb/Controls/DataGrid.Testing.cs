using Gubb.Layout;
using Gubb.Ui;
using System.Runtime.CompilerServices;

namespace Gubb.Controls;

public partial class DataGrid
{
    private static long _nextTestingIdentity;
    private sealed class AttachmentStamp { internal long Version; internal long Token; }
    private static readonly ConditionalWeakTable<Control, AttachmentStamp> TestingAttachmentStamps = new();
    private static long _nextTestingAttachment;
    private long _testingIdentity;
    internal const int MaximumTestingRows = 32_768;

    internal long TestingIdentity
    {
        get
        {
            VerifyOwnerThread();
            if (_testingIdentity != 0) return _testingIdentity;
            long identity = Interlocked.Increment(ref _nextTestingIdentity);
            if (identity <= 0) throw new InvalidOperationException("DataGrid testing identity space is exhausted.");
            return _testingIdentity = identity;
        }
    }

    internal IReadOnlyList<string> TestingHeaders
    {
        get { VerifyOwnerThread(); return _columns.Select(column => column.Header).ToArray(); }
    }

    internal long TestingRowGeneration { get { VerifyOwnerThread(); return _rowGeneration; } }
    internal long TestingGridAttachment { get { VerifyOwnerThread(); return AttachmentVersion; } }
    internal long TestingControlAttachment(Control control)
    {
        VerifyOwnerThread();
        AttachmentStamp stamp = TestingAttachmentStamps.GetValue(control, static _ => new AttachmentStamp());
        long version = control.AttachmentVersion;
        if (stamp.Version == version && stamp.Token != 0) return stamp.Token;
        long token = Interlocked.Increment(ref _nextTestingAttachment);
        if (token <= 0) throw new InvalidOperationException("DataGrid testing attachment space is exhausted.");
        stamp.Version = version;
        stamp.Token = token;
        return token;
    }
    internal UiElement TestingRowsViewport { get { VerifyOwnerThread(); return _rowsViewport; } }
    internal double TestingHorizontalOffset { get { VerifyOwnerThread(); return _horizontalViewport.ScrollOffsetX; } }
    internal double TestingVerticalOffset { get { VerifyOwnerThread(); return _rowsViewport.ScrollOffsetY; } }
    internal double TestingVerticalExtent { get { VerifyOwnerThread(); return _rowsViewport.Extent; } }
    internal bool TestingGridFocused { get { VerifyOwnerThread(); return IsFocused; } }
    internal bool TestingSelectedEditorFocused { get { VerifyOwnerThread(); return SelectedEditor?.IsFocused == true; } }
    internal bool TestingDraftEditorFocused { get { VerifyOwnerThread(); return _draftCell is { } d && d.Row.DraftEditor?.IsFocused == true; } }
    internal (int Row, int Column, long RowIdentity)? TestingDraftCell
    {
        get
        {
            VerifyOwnerThread();
            return _draftCell is { } draft
                ? (IndexOf(draft.Row), draft.Column, draft.Row.Identity)
                : null;
        }
    }
    internal string? TestingDraftText { get { VerifyOwnerThread(); return _draftText; } }
    internal int TestingColumnCount { get { VerifyOwnerThread(); return _columns.Count; } }
    internal int TestingMountedCellEditorCount
    {
        get
        {
            VerifyOwnerThread();
            return _realisedRows.Count(row => row.DraftEditor is { } editor && ReferenceEquals(editor.Parent, row.Element));
        }
    }
    internal int TestingCellDisplayCount
    {
        get { VerifyOwnerThread(); return _realisedRows.Sum(row => row.Displays.Length); }
    }
    internal int TestingRealisedRowCount { get { VerifyOwnerThread(); return _realisedRows.Count; } }
    internal int TestingRealisedCellControlCount
    {
        get { VerifyOwnerThread(); return _realisedRows.Sum(row => row.Element?.InternalChildren.Count(child => child is Control) ?? 0); }
    }

    internal bool TryGetTestingHeader(int column, out Label? label)
    {
        VerifyOwnerThread();
        if ((uint)column < (uint)_columns.Count && (uint)column < (uint)_header.InternalChildren.Count &&
            _header.InternalChildren[column] is Label found && !found.IsDisposed)
        { label = found; return true; }
        label = null;
        return false;
    }

    internal bool TryGetTestingCell(int row, int column, out Control? editor, out long rowIdentity)
    {
        VerifyOwnerThread();
        if ((uint)row < (uint)_rows.Count && (uint)column < (uint)_columns.Count)
        {
            RowState state = _rows[row];
            editor = CurrentCellControl(state, column);
            if (editor is { IsDisposed: true } || state.Element is not { IsDisposed: false } rowElement ||
                !ReferenceEquals(rowElement.Parent, _rowsContainer) || !ReferenceEquals(editor?.Parent, rowElement)) editor = null;
            rowIdentity = state.Identity;
            return true;
        }
        editor = null;
        rowIdentity = 0;
        return false;
    }

    internal bool TryGetTestingRowElement(int row, out UiElement? element, out long rowIdentity)
    {
        VerifyOwnerThread();
        if ((uint)row < (uint)_rows.Count && _rows[row].Element is { IsDisposed: false } rowElement &&
            ReferenceEquals(rowElement.Parent, _rowsContainer))
        { element = rowElement; rowIdentity = _rows[row].Identity; return true; }
        element = null;
        rowIdentity = 0;
        return false;
    }

    internal bool TryGetTestingRow(long identity, out int row)
    {
        VerifyOwnerThread();
        for (int index = 0; index < _rows.Count; index++)
        {
            if (_rows[index].Identity != identity) continue;
            row = index;
            return true;
        }
        row = -1;
        return false;
    }

    internal bool TryGetTestingCellByIdentity(long rowIdentity, int column, out int row, out Control? editor)
    {
        VerifyOwnerThread();
        if (TryGetTestingRow(rowIdentity, out row) && TryGetTestingCell(row, column, out editor, out long currentIdentity) &&
            currentIdentity == rowIdentity) return true;
        row = -1;
        editor = null;
        return false;
    }

    internal bool IsTestingCellReadOnly(int row, int column)
    {
        VerifyOwnerThread();
        ValidateCellIndex(row, column);
        return IsCellReadOnly(_rows[row], column);
    }

    internal bool TryFindUniqueTestingCell(string keyHeader, string exactValue, string destinationHeader,
        out string status, out int row, out long rowIdentity, out int column)
    {
        VerifyOwnerThread();
        row = column = -1;
        rowIdentity = 0;
        int keyColumn = -1, keyMatches = 0, destinationMatches = 0;
        for (int index = 0; index < _columns.Count; index++)
        {
            if (string.Equals(_columns[index].Header, keyHeader, StringComparison.Ordinal))
            { keyColumn = index; keyMatches++; }
            if (string.Equals(_columns[index].Header, destinationHeader, StringComparison.Ordinal))
            { column = index; destinationMatches++; }
        }
        if (keyMatches == 0 || destinationMatches == 0) { status = "missing"; return false; }
        if (keyMatches != 1 || destinationMatches != 1) { status = "ambiguous"; return false; }
        if (_rows.Count > MaximumTestingRows) { status = "overflow"; return false; }

        int matches = 0;
        for (int index = 0; index < _rows.Count; index++)
        {
            if (!string.Equals(_rows[index].Values[keyColumn], exactValue, StringComparison.Ordinal)) continue;
            row = index;
            rowIdentity = _rows[index].Identity;
            if (++matches > 1) { status = "ambiguous"; row = -1; rowIdentity = 0; return false; }
        }
        status = matches == 0 ? "missing" : "ok";
        return matches == 1;
    }
}
