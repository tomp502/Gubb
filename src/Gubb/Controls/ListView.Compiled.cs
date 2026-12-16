using System.Text;
using System.Text.Json;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed record ListViewCompiledColumn(string Caption, double Width);
internal sealed record ListViewCompiledModel(ListViewCompiledColumn[] Columns, string[][] Rows, int? SelectedIndex)
{
    internal static ListViewCompiledModel Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024) throw new InvalidDataException("ListView model exceeds the compiled String byte limit.");
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            RequireObjectKeys(root, "columns", "rows", "selectedIndex");
            JsonElement columnsElement = root.GetProperty("columns");
            if (columnsElement.ValueKind != JsonValueKind.Array || columnsElement.GetArrayLength() is < 1 or > 32)
                throw new InvalidDataException("A ListView model requires 1–32 columns.");
            var columns = new ListViewCompiledColumn[columnsElement.GetArrayLength()];
            double sum = 0;
            int columnIndex = 0;
            foreach (JsonElement column in columnsElement.EnumerateArray())
            {
                RequireObjectKeys(column, "caption", "width");
                if (column.GetProperty("caption").ValueKind != JsonValueKind.String ||
                    column.GetProperty("width").ValueKind != JsonValueKind.Number ||
                    !column.GetProperty("width").TryGetDouble(out double width) || !double.IsFinite(width) || width <= 0)
                    throw new InvalidDataException("Each ListView column requires a string caption and a positive finite width.");
                string caption = column.GetProperty("caption").GetString()!;
                ListViewItem.ValidateCellText(caption, "caption");
                sum += width;
                if (!double.IsFinite(sum)) throw new InvalidDataException("The ListView column width sum must be finite.");
                columns[columnIndex++] = new(caption, width);
            }
            JsonElement rowsElement = root.GetProperty("rows");
            if (rowsElement.ValueKind != JsonValueKind.Array || rowsElement.GetArrayLength() > 256)
                throw new InvalidDataException("A ListView model allows at most 256 rows.");
            var rows = new string[rowsElement.GetArrayLength()][];
            int rowIndex = 0;
            foreach (JsonElement row in rowsElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != columns.Length)
                    throw new InvalidDataException("Each ListView row must contain exactly one cell per column.");
                string[] cells = new string[columns.Length];
                int cellIndex = 0;
                foreach (JsonElement cell in row.EnumerateArray())
                {
                    if (cell.ValueKind != JsonValueKind.String) throw new InvalidDataException("ListView cells must be strings.");
                    cells[cellIndex] = ListViewItem.ValidateCellText(cell.GetString()!, "cells");
                    cellIndex++;
                }
                rows[rowIndex++] = cells;
            }
            JsonElement selectedElement = root.GetProperty("selectedIndex");
            int? selectedIndex = null;
            if (selectedElement.ValueKind != JsonValueKind.Null)
            {
                if (selectedElement.ValueKind != JsonValueKind.Number || !selectedElement.TryGetInt32(out int selected) ||
                    selected < 0 || selected >= rows.Length)
                    throw new InvalidDataException("ListView selectedIndex must be null or identify an existing row.");
                selectedIndex = selected;
            }
            if (rows.Length == 0 && selectedIndex is not null)
                throw new InvalidDataException("An empty ListView model requires selectedIndex null.");
            return new(columns, rows, selectedIndex);
        }
        catch (JsonException error) { throw new InvalidDataException("The ListView model is not valid JSON.", error); }
        catch (ArgumentException error) { throw new InvalidDataException("The ListView model contains invalid single-line text or dimensions.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("The ListView model contains a value of the wrong JSON type.", error); }
    }

    internal string ToCanonicalJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("columns"); writer.WriteStartArray();
            foreach (var column in Columns)
            {
                writer.WriteStartObject(); writer.WriteString("caption", column.Caption); writer.WriteNumber("width", column.Width); writer.WriteEndObject();
            }
            writer.WriteEndArray(); writer.WritePropertyName("rows"); writer.WriteStartArray();
            foreach (string[] row in Rows)
            {
                writer.WriteStartArray(); foreach (string cell in row) writer.WriteStringValue(cell); writer.WriteEndArray();
            }
            writer.WriteEndArray();
            if (SelectedIndex is int selected) writer.WriteNumber("selectedIndex", selected); else writer.WriteNull("selectedIndex");
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; } catch (InvalidDataException) { return false; }
    }

    private static void RequireObjectKeys(JsonElement value, params string[] expected)
    {
        switch (CompiledModelJson.ValidateFixedFieldSet(value, expected))
        {
            case CompiledModelJson.FixedFieldSetValidation.Valid:
                return;
            case CompiledModelJson.FixedFieldSetValidation.NotObject:
                throw new InvalidDataException("A ListView model record must be an object.");
            case CompiledModelJson.FixedFieldSetValidation.Missing:
                throw new InvalidDataException("A ListView model object is missing a required key.");
            default:
                throw new InvalidDataException("A ListView model object has an unknown or duplicate key.");
        }
    }
}

public partial class ListView
{
    internal sealed record CompiledCapture(ListView View, UiElement Viewport, ScrollBar HorizontalBar, UiElement Content, ListViewRow Header,
        ListViewRow EmptyRow, ListViewItem[] Items, ListViewRow[] Rows, string[][] Cells, ListViewColumn[] Columns,
        ListViewItem? SelectedItem, ListViewItem[] SelectedItems, ListViewSelectionMode SelectionMode, int? ExpectedParentIndex);

    internal static ListView CreateCompiled(ListViewCompiledModel model)
    {
        var view = new ListView(model.Columns.Select(column => new ListViewColumn(column.Caption, column.Width)));
        foreach (string[] cells in model.Rows) view.AddItem(new ListViewItem(cells));
        if (model.SelectedIndex is int selected) view.SelectedItem = view._items[selected];
        return view;
    }

    internal CompiledCapture CaptureCompiledState(int? expectedParentIndex)
    {
        VerifyListViewThread();
        ListViewItem[] items = _items.ToArray();
        return new(this, _viewport, _horizontalScrollBar, _content, _header, _emptyRow, items,
            items.Select(item => _rows.GetValueOrDefault(item) ?? throw new InvalidDataException("A ListView item has no generated row.")).ToArray(),
            items.Select(item => item.CopyCells()).ToArray(), _columns.ToArray(), _selectedItem, (ListViewItem[])_selectedItems.Clone(), _selectionMode, expectedParentIndex);
    }

    internal bool HasCompiledDefaultOuter()
    {
        bool HasOnly(params (IStyleProperty Property, object? Value)[] expected) =>
            LocalStyle.Entries.Count() == expected.Length && expected.All(pair => LocalStyle.Entries.Any(entry =>
                ReferenceEquals(entry.Key, pair.Property) && Equals(entry.Value, pair.Value)));
        return !IsDisposed && !OwnerThreadId.HasValue && Tag == "list-view" && Id is null && Classes.Count == 0 && InlineStyle.Declarations.Count == 0 && IsEnabled && IsTabStop &&
            !CheckBoxes && _selectionMode == ListViewSelectionMode.Single && _selectedItems.Length <= 1 &&
            ReferenceEquals(_selectedItem, _selectedItems.FirstOrDefault()) && (_selectedItems.Length == 0 || Owns(_selectedItems[0])) &&
            _items.All(item => !item.RawIsChecked) &&
            InternalChildren.Count == 2 && ReferenceEquals(InternalChildren[0], _viewport) && ReferenceEquals(InternalChildren[1], _horizontalScrollBar) &&
            HasOnly((LayoutProperties.Display, LayoutDisplay.Block), (LayoutProperties.Width, LayoutLength.Percentage(100)),
                (LayoutProperties.MinWidth, LayoutLength.Pixels(0)));
    }

    internal void VerifyCompiledModel(string json)
    {
        ListViewCompiledModel model = ListViewCompiledModel.Parse(json);
        ListViewItem[] expectedSelection = model.SelectedIndex is int selected && selected < _items.Count ? [_items[selected]] : [];
        if (CheckBoxes || _items.Any(item => item.RawIsChecked) || _columns.Count != model.Columns.Length || _items.Count != model.Rows.Length ||
            model.Columns.Where((column, index) => _columns[index].Caption != column.Caption || _columns[index].Width != column.Width).Any() ||
            model.Rows.Where((row, index) => !_items[index].CopyCells().SequenceEqual(row, StringComparer.Ordinal)).Any() ||
            _selectionMode != ListViewSelectionMode.Single || !_selectedItems.SequenceEqual(expectedSelection, ReferenceEqualityComparer.Instance))
            throw new InvalidDataException("The ListView model setter must describe the already constructed ListView tuple.");
    }

    internal bool CompiledTupleMatches(CompiledCapture capture, ListViewCompiledModel model) =>
        CompiledTupleMatches(capture, model, isEnabled: true, isTabStop: true);

    private bool CompiledTupleMatches(CompiledCapture capture, ListViewCompiledModel model, bool isEnabled, bool isTabStop)
    {
        if (IsDisposed || OwnerThreadId.HasValue || IsEnabled != isEnabled || IsTabStop != isTabStop || CheckBoxes || _selectionMode != ListViewSelectionMode.Single || _selectedItems.Length > 1 || _items.Any(item => item.RawIsChecked) || !ReferenceEquals(capture.View, this) ||
            _viewport.IsDisposed || _horizontalScrollBar.IsDisposed || _content.IsDisposed || _header.IsDisposed || _emptyRow.IsDisposed ||
            _viewport.OwnerThreadId.HasValue || _horizontalScrollBar.OwnerThreadId.HasValue || _content.OwnerThreadId.HasValue || _header.OwnerThreadId.HasValue || _emptyRow.OwnerThreadId.HasValue ||
            capture.Rows.Any(row => row.IsDisposed || row.OwnerThreadId.HasValue) ||
            !ReferenceEquals(_viewport, capture.Viewport) || !ReferenceEquals(_horizontalScrollBar, capture.HorizontalBar) || !ReferenceEquals(_content, capture.Content) ||
            !ReferenceEquals(_header, capture.Header) || !ReferenceEquals(_emptyRow, capture.EmptyRow) ||
            !_columns.SequenceEqual(capture.Columns, ReferenceEqualityComparer.Instance) ||
            !_items.SequenceEqual(capture.Items, ReferenceEqualityComparer.Instance) ||
            !ReferenceEquals(_selectedItem, capture.SelectedItem) || !_selectedItems.SequenceEqual(capture.SelectedItems, ReferenceEqualityComparer.Instance) || capture.SelectionMode != ListViewSelectionMode.Single || _selectionMode != ListViewSelectionMode.Single || _items.Count != model.Rows.Length ||
            model.Columns.Length != _columns.Count ||
            model.SelectedIndex != (capture.SelectedItem is null ? null : Array.FindIndex(capture.Items, item => ReferenceEquals(item, capture.SelectedItem)))) return false;
        if (InternalChildren.Count != 2 || !ReferenceEquals(InternalChildren[0], _viewport) || !ReferenceEquals(InternalChildren[1], _horizontalScrollBar) ||
            !HasLocalStyle(this, (LayoutProperties.Display, LayoutDisplay.Block), (LayoutProperties.Width, LayoutLength.Percentage(100)),
                (LayoutProperties.MinWidth, LayoutLength.Pixels(0))) ||
            !ReferenceEquals(_viewport.Parent, this) || !ReferenceEquals(_horizontalScrollBar.Parent, this) || !ReferenceEquals(_content.Parent, _viewport) ||
            _horizontalScrollBar.IsTabStop ||
            !ReferenceEquals(_header.Parent, _content) || _content.InternalChildren.Count == 0 ||
            !ReferenceEquals(_content.InternalChildren[0], _header) ||
            _viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content)) return false;
        for (int i = 0; i < _columns.Count; i++)
            if (_columns[i].Caption != model.Columns[i].Caption || _columns[i].Width != model.Columns[i].Width) return false;
        var expectedContent = new List<UiNode> { _header };
        expectedContent.AddRange(capture.Rows);
        if (capture.Items.Length == 0) expectedContent.Add(_emptyRow);
        if (!_content.InternalChildren.SequenceEqual(expectedContent, ReferenceEqualityComparer.Instance)) return false;
        for (int i = 0; i < capture.Items.Length; i++)
        {
            ListViewItem item = capture.Items[i]; ListViewRow row = capture.Rows[i];
            if (item.RawListView != this || !_rows.TryGetValue(item, out ListViewRow? currentRow) || !ReferenceEquals(currentRow, row) ||
                !ReferenceEquals(row.Owner, this) || !ReferenceEquals(row.Item, item) || !ReferenceEquals(row.Parent, _content) ||
                !item.CopyCells().SequenceEqual(model.Rows[i], StringComparer.Ordinal) || !capture.Cells[i].SequenceEqual(model.Rows[i], StringComparer.Ordinal)) return false;
        }
        return CompiledScaffoldMatches(_viewport, _horizontalScrollBar, _content, _header, _emptyRow, capture.Rows, capture.Items.Length == 0, _columnWidths.Total,
            model.SelectedIndex ?? (capture.Rows.Length == 0 ? null : 0), isEnabled, isTabStop);
    }

    internal bool CompiledStateMatches(CompiledCapture capture, ListViewCompiledModel model, string? authoredId,
        IReadOnlyList<string> authoredClasses, IReadOnlyList<object> authoredInlineStyles,
        int? expectedParentIndex, UiElement? expectedParent, bool isEnabled, bool isTabStop)
    {
        if (IsDisposed || OwnerThreadId.HasValue || !ReferenceEquals(this, capture.View) ||
            !ReferenceEquals(Parent, expectedParent) || capture.ExpectedParentIndex != expectedParentIndex ||
            Tag != "div" || Id != authoredId || !Classes.SequenceEqual(authoredClasses, StringComparer.Ordinal) ||
            !InlineStyle.Declarations.SequenceEqual(authoredInlineStyles, ReferenceEqualityComparer.Instance) ||
            !CompiledTupleMatches(capture, model, isEnabled, isTabStop))
            return false;
        return true;
    }

    internal void CleanupFailedCompiledLoad(CompiledCapture? capture)
    {
        RetireActiveColumnResize();
        _rowInputCapture = null; _resizeCapture = null; _headerClickCapture = null;
        List<ListViewRow> rows = [];
        if (capture is not null) rows.AddRange(capture.Rows);
        rows.AddRange(_rows.Values);
        List<UiElement> parts = [this, _viewport, _horizontalScrollBar, _content, _header, _emptyRow];
        parts.AddRange(rows);
        UiElement[] distinctParts = parts.Distinct<UiElement>(ReferenceEqualityComparer.Instance).ToArray();
        var ownedParts = new HashSet<UiNode>(distinctParts, ReferenceEqualityComparer.Instance);
        var preserved = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
        foreach (UiElement part in distinctParts.Skip(1))
        {
            if (part.IsDisposed) continue;
            UiElement? parent;
            try { parent = part.Parent; } catch { continue; }
            if (parent is not null && !ownedParts.Contains(parent)) PreserveSubtree(part);
        }
        foreach (UiElement parent in distinctParts)
        {
            if (parent.IsDisposed || preserved.Contains(parent)) continue;
            UiNode[] children;
            try { children = parent.InternalChildren.ToArray(); } catch { continue; }
            foreach (UiNode child in children)
            {
                bool expected = ReferenceEquals(parent, this) ? ReferenceEquals(child, _viewport) || ReferenceEquals(child, _horizontalScrollBar) :
                    ReferenceEquals(parent, _viewport) ? ReferenceEquals(child, _content) :
                    ReferenceEquals(parent, _content) ? ReferenceEquals(child, _header) || ReferenceEquals(child, _emptyRow) || rows.Any(row => ReferenceEquals(row, child)) : false;
                if (!expected) try { if (ReferenceEquals(child.Parent, parent)) parent.RemoveChild(child); } catch { }
            }
        }
        IEnumerable<ListViewItem> trackedItems = capture is null ? _items.ToArray() :
            capture.Items.Concat(_items).Distinct<ListViewItem>(ReferenceEqualityComparer.Instance);
        foreach (ListViewItem item in trackedItems)
            if (ReferenceEquals(item.RawListView, this)) item.RawListView = null;
        _hasLogicalFocus = false; _logicalFocusedItem = null; _logicalFocusedControl = null;
        if (!IsDisposed)
        {
            _items.Clear(); _rows.Clear(); _selectedItem = null; _selectedItems = []; _selectionAnchor = null;
            _focusedItem = null; _revealItem = null;
        }
        foreach (UiElement part in distinctParts.Skip(1))
            if (!preserved.Contains(part) && !part.IsDisposed && part.Parent is null) try { part.Dispose(); } catch { }

        void PreserveSubtree(UiNode node)
        {
            if (!preserved.Add(node) || node.IsDisposed) return;
            UiNode[] children;
            try { children = node.InternalChildren.ToArray(); } catch { return; }
            foreach (UiNode child in children) PreserveSubtree(child);
        }
    }

    private static bool CompiledScaffoldMatches(UiElement viewport, ScrollBar horizontalBar, UiElement content, ListViewRow header,
        ListViewRow emptyRow, IReadOnlyList<ListViewRow> rows, bool empty, double totalWidth, int? candidateIndex, bool isEnabled, bool isTabStop)
    {
        static (IStyleProperty, object?) Entry<T>(StyleProperty<T> property, T value) => (property, value);
        (IStyleProperty, object?)[] viewportStyle = [Entry(LayoutProperties.Display, LayoutDisplay.Block), Entry(LayoutProperties.Width, LayoutLength.Auto)];
        (IStyleProperty, object?)[] contentStyle = [Entry(LayoutProperties.Display, LayoutDisplay.Block), Entry(LayoutProperties.Width, LayoutLength.Pixels(totalWidth))];
        (IStyleProperty, object?)[] barStyle = [Entry(LayoutProperties.Display, LayoutDisplay.Block), Entry(LayoutProperties.Width, LayoutLength.Percentage(100))];
        (IStyleProperty, object?)[] rowStyle = [Entry(LayoutProperties.Display, LayoutDisplay.Block), Entry(LayoutProperties.Width, LayoutLength.Percentage(100)), Entry(LayoutProperties.MinWidth, LayoutLength.Pixels(0))];
        // The detached empty row retains its constructor tab-stop flag until it becomes the active placeholder.
        return viewport.IsEnabled && content.IsEnabled && horizontalBar.IsEnabled == isEnabled && header.IsEnabled == isEnabled &&
            emptyRow.IsEnabled == isEnabled && rows.All(row => row.IsEnabled == isEnabled) &&
            horizontalBar.Orientation == ScrollBarOrientation.Horizontal && ReferenceEquals(horizontalBar.Viewport, viewport) && !horizontalBar.IsTabStop &&
            horizontalBar.Tag is null && horizontalBar.Id is null && horizontalBar.Classes.SequenceEqual(["gubb-scrollbar"]) && horizontalBar.InternalChildren.Count == 0 && horizontalBar.InlineStyle.Declarations.Count == 0 &&
            HasLocalStyle(horizontalBar, barStyle) &&
            viewport.Tag is null && viewport.Id is null && viewport.Classes.SequenceEqual(["listview-viewport"]) && viewport.InlineStyle.Declarations.Count == 0 &&
            content.Tag is null && content.Id is null && content.Classes.Count == 0 && content.InlineStyle.Declarations.Count == 0 &&
            header.Tag is null && header.Id is null && header.Classes.SequenceEqual(["listview-row", "listview-header"]) && !header.IsTabStop && header.InternalChildren.Count == 0 && header.InlineStyle.Declarations.Count == 0 &&
            emptyRow.Tag is null && emptyRow.Id is null && emptyRow.Classes.SequenceEqual(["listview-row", "listview-empty"]) && emptyRow.IsTabStop == (!empty || isTabStop) && emptyRow.InternalChildren.Count == 0 && emptyRow.InlineStyle.Declarations.Count == 0 &&
            HasLocalStyle(viewport, viewportStyle) && HasLocalStyle(content, contentStyle) && HasLocalStyle(header, rowStyle) && HasLocalStyle(emptyRow, rowStyle) &&
            rows.Select((row, index) =>
            {
                string[] classes = row.Item is not null && row.Owner.IsSelected(row.Item) ? ["listview-row", "listview-item", "listview-selected"] : ["listview-row", "listview-item"];
                return row.Tag is null && row.Id is null && row.Classes.SequenceEqual(classes, StringComparer.Ordinal) &&
                    row.IsTabStop == (isTabStop && index == candidateIndex) && row.InternalChildren.Count == 0 &&
                    row.InlineStyle.Declarations.Count == 0 && HasLocalStyle(row, rowStyle);
            }).All(valid => valid) &&
            (empty ? ReferenceEquals(emptyRow.Parent, content) : emptyRow.Parent is null);
    }

    private static bool HasLocalStyle(UiElement node, params (IStyleProperty Property, object? Value)[] expected) =>
        node.LocalStyle.Entries.Count() == expected.Length && expected.All(pair => node.LocalStyle.Entries.Any(entry =>
            ReferenceEquals(entry.Key, pair.Property) && Equals(entry.Value, pair.Value)));
}
