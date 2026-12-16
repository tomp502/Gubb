using System.Text;
using System.Text.Json;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public partial class ListBox
{
    private readonly List<UiNode> _compiledInitialScaffold = [];
    private bool _compiledSeedApplied;
    private bool _compiledFailureCleanup;
    private ListItem[]? _compiledSeedItems;
    private Button[]? _compiledSeedRows;

    internal bool HasPristineCompiledScaffold()
    {
        return Id is null && Classes.Count == 0 && string.Equals(Tag, "list-box", StringComparison.Ordinal) &&
            HasOriginalEmptyScaffold();
    }

    private bool HasOriginalEmptyScaffold()
    {
        return !IsDisposed && !OwnerThreadId.HasValue && Parent is null &&
            _items.Count == 0 && _rows.Count == 0 && _selectedItems.Length == 0 && _selectedItem is null && _selectionMode == ListBoxSelectionMode.Single && !_checkBoxes && !_compiledSeedApplied && _isTabStop &&
            IsEnabled && HasBlockDisplay(this) && InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _viewport) &&
            ReferenceEquals(_viewport.Parent, this) && _viewport.InternalChildren.Count == 1 &&
            ReferenceEquals(_viewport.InternalChildren[0], _content) && ReferenceEquals(_content.Parent, _viewport) &&
            _content.InternalChildren.Count == 1 && ReferenceEquals(_content.InternalChildren[0], _emptyRow) &&
            ReferenceEquals(_emptyRow.Parent, _content) && _emptyRow.IsTabStop &&
            IsCompiledScaffoldIdentityValid();
    }

    internal void SetCompiledModel(string json)
    {
        VerifyListThread();
        if (_compiledSeedApplied || !string.Equals(Tag, "ul", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Id) || !HasOriginalEmptyScaffold())
            throw new InvalidOperationException("A compiled ListBox model can be applied once to a fresh ListBox.");
        ListBoxCompiledModel model = ListBoxCompiledModel.Parse(json);
        _compiledSeedApplied = true;
        foreach (string text in model.Items) AddItem(new ListItem(text));
        _compiledSeedItems = _items.ToArray();
        _compiledSeedRows = _compiledSeedItems.Select(item => _rows[item]).ToArray();
        if (model.SelectedIndex is int selectedIndex) SelectedItem = _items[selectedIndex];
    }

    internal bool CompiledModelMatches(string json, bool isEnabled = true, bool isTabStop = true)
    {
        if (!_compiledSeedApplied || IsDisposed || string.IsNullOrWhiteSpace(Id) ||
            !string.Equals(Tag, "ul", StringComparison.OrdinalIgnoreCase)) return false;
        ListBoxCompiledModel expected;
        try { expected = ListBoxCompiledModel.Parse(json); }
        catch (InvalidDataException) { return false; }
        if (_items.Count != expected.Items.Count || _rows.Count != expected.Items.Count ||
            _compiledSeedItems is not { } seedItems || _compiledSeedRows is not { } seedRows ||
            seedItems.Length != expected.Items.Count || seedRows.Length != expected.Items.Count ||
            _isTabStop != isTabStop || _selectionMode != ListBoxSelectionMode.Single || _selectedItems.Length > 1 || _checkBoxes ||
            IsEnabled != isEnabled || !IsCompiledScaffoldIdentityValid()) return false;
        Button candidate = _items.Count == 0 ? _emptyRow : _selectedItem is not null ? _rows.GetValueOrDefault(_selectedItem)! : _rows.GetValueOrDefault(_items[0])!;
        for (int i = 0; i < _items.Count; i++)
        {
            ListItem item = _items[i];
            if (!ReferenceEquals(item, seedItems[i]) || item.RawText != expected.Items[i] || item.RawIsChecked || !ReferenceEquals(item.RawListBox, this) ||
                !_rows.TryGetValue(item, out Button? row) || !ReferenceEquals(row, seedRows[i]) ||
                !IsValidItemRow(row, item.RawText, ReferenceEquals(item, _selectedItem), isTabStop && ReferenceEquals(row, candidate))) return false;
        }
        ListItem? expectedSelected = expected.SelectedIndex is int selectedIndex ? _items[selectedIndex] : null;
        if (!ReferenceEquals(_selectedItem, expectedSelected)) return false;
        if (_content.InternalChildren.Count != (_items.Count == 0 ? 1 : _items.Count) ||
            (_emptyRow.Parent is null) != (_items.Count != 0)) return false;
        if (_items.Count == 0)
            return ReferenceEquals(_content.InternalChildren[0], _emptyRow) &&
                _emptyRow.IsTabStop == isTabStop && IsPlainButton(_emptyRow, "Empty list");
        if (_emptyRow.IsTabStop) return false;
        for (int i = 0; i < _items.Count; i++)
            if (!_rows.TryGetValue(_items[i], out Button? row) || !ReferenceEquals(_content.InternalChildren[i], row)) return false;
        if (candidate.IsTabStop != isTabStop || !ReferenceEquals(candidate, TabCandidate)) return false;
        return true;
    }

    internal void ReleaseCompiledSeedIdentity()
    {
        _compiledSeedItems = null;
        _compiledSeedRows = null;
    }

    internal void CleanupFailedCompiledLoad()
    {
        _compiledFailureCleanup = true;
        if (IsDisposed) return;
        ClearPointerCapture();
        var rows = _rows.Values.Select(row => (Row: row, Parent: row.Parent, ParentLink: row.ParentLinkRevision,
            Attachment: row.AttachmentVersion, WasAttached: row.OwnerThreadId.HasValue)).ToArray();
        List<Exception>? cleanupErrors = null;
        foreach (UiNode child in InternalChildren.ToArray())
            if (!child.IsDisposed && !ReferenceEquals(child, _viewport) && ReferenceEquals(child.Parent, this))
                try { RemoveChild(child); } catch { }
        foreach (ListItem item in _items) item.RawListBox = null;
        _rows.Clear(); _items.Clear(); _selectedItem = null; _selectedItems = []; _selectionAnchor = null; _focusedItem = null; SetRevealRequest(null);
        _hasLogicalFocus = false; _logicalFocusedItem = null; _logicalFocusedControl = null;
        _compiledSeedItems = null; _compiledSeedRows = null;
        _selectionChanged = null; _itemCheckedChanged = null;
        try { CancelFocusIntent(); } catch (Exception error) { (cleanupErrors ??= []).Add(error); }
        foreach (var stamp in rows)
        {
            try
            {
                if (ReferenceEquals(stamp.Parent, _content))
                    RetireStagedRow(stamp.Row, _content, stamp.ParentLink, stamp.Attachment, stamp.WasAttached, cleanupErrors ??= []);
            }
            catch (Exception error) { (cleanupErrors ??= []).Add(error); }
        }
        for (int i = _compiledInitialScaffold.Count - 1; i >= 0; i--)
        {
            UiNode node = _compiledInitialScaffold[i];
            if (!node.IsDisposed && node.Parent is null)
                try { node.Dispose(); } catch (Exception error) { (cleanupErrors ??= []).Add(error); }
        }
        if (cleanupErrors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupErrors[0]).Throw();
        if (cleanupErrors is { Count: > 1 }) throw new AggregateException("Compiled ListBox rollback encountered multiple cleanup failures.", cleanupErrors);
    }

    private bool IsCompiledScaffoldAttachment(UiNode node)
    {
        for (UiNode? parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, this)) return true;
            if (!_compiledInitialScaffold.Contains(parent, ReferenceEqualityComparer.Instance)) return false;
        }
        return true;
    }

    private void CaptureInitialCompiledScaffold()
    {
        void Capture(UiNode node)
        {
            _compiledInitialScaffold.Add(node);
            foreach (UiNode child in node.InternalChildren) Capture(child);
        }
        Capture(_viewport);
    }

    private bool IsCompiledScaffoldIdentityValid()
    {
        if (_compiledInitialScaffold.Any(node => node.IsDisposed) ||
            InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _viewport) || !ReferenceEquals(_viewport.Parent, this) ||
            _viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content) || !ReferenceEquals(_content.Parent, _viewport) ||
            _viewport.Id is not null || _viewport.Tag is not null || !HasOnlyClass(_viewport, "listbox-viewport") ||
            _content.Id is not null || _content.Tag is not null || _content.Classes.Count != 0 ||
            _emptyRow.Id is not null || _emptyRow.Tag != "button" || !HasOnlyClass(_emptyRow, "listbox-empty") ||
            !_viewport.IsEnabled || !_content.IsEnabled || !_emptyRow.IsEnabled ||
            !HasLocalStyle(_viewport, (LayoutProperties.Display, LayoutDisplay.Block)) ||
            !HasLocalStyle(_content, (LayoutProperties.Display, LayoutDisplay.Block)) ||
            !HasLocalStyle(_emptyRow, (LayoutProperties.Display, LayoutDisplay.Block), (LayoutProperties.Width, LayoutLength.Auto)) ||
            !IsPlainButton(_emptyRow, "Empty list")) return false;
        return true;
    }

    private bool IsValidItemRow(Button row, string text, bool isSelected, bool isTabCandidate) =>
        !row.IsDisposed && ReferenceEquals(row.Parent, _content) && row.Tag == "button" &&
        row.Id is null && row.Classes.Count == (isSelected ? 2 : 1) && row.Classes.Contains("listbox-item", StringComparer.Ordinal) &&
        row.Classes.Contains("listbox-selected", StringComparer.Ordinal) == isSelected && row.IsEnabled &&
        row.IsTabStop == isTabCandidate &&
        HasLocalStyle(row, (LayoutProperties.Display, LayoutDisplay.Block), (LayoutProperties.Width, LayoutLength.Auto)) &&
        IsPlainButton(row, text);

    private static bool IsPlainButton(Button button, string text)
    {
        if (button.IsDisposed || button.Caption != text) return false;
        if (text.Length == 0) return button.InternalChildren.Count == 0;
        return button.InternalChildren.Count == 1 && button.InternalChildren[0] is UiText run && run.Text == text;
    }

    private static bool HasOnlyClass(UiElement element, string expected) =>
        element.Classes.Count == 1 && element.Classes.Contains(expected, StringComparer.Ordinal);

    private static bool HasBlockDisplay(UiElement element) =>
        element.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) && display == LayoutDisplay.Block;

    private static bool HasLocalStyle(UiElement element, params (IStyleProperty Property, object? Value)[] expected) =>
        element.LocalStyle.Entries.Count() == expected.Length && expected.All(pair =>
            element.LocalStyle.Entries.Any(entry => ReferenceEquals(entry.Key, pair.Property) && Equals(entry.Value, pair.Value)));
}

internal sealed class ListBoxCompiledModel
{
    internal IReadOnlyList<string> Items { get; }
    internal int? SelectedIndex { get; }

    private ListBoxCompiledModel(IReadOnlyList<string> items, int? selectedIndex) =>
        (Items, SelectedIndex) = (items, selectedIndex);

    internal static bool IsValidCompiledModel(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static bool IsValidText(string text)
    {
        try { _ = new ListItem(text); }
        catch (ArgumentException) { return false; }
        for (int i = 0; i < text.Length; i++)
        {
            int codePoint;
            if (char.IsHighSurrogate(text[i])) codePoint = char.ConvertToUtf32(text[i], text[++i]);
            else codePoint = text[i];
            if (codePoint is >= 0xFDD0 and <= 0xFDEF || (codePoint & 0xFFFF) is 0xFFFE or 0xFFFF) return false;
        }
        return true;
    }

    internal static ListBoxCompiledModel Parse(string json)
    {
        if (json is null) throw new InvalidDataException("The ListBox model must be a string.");
        try
        {
            if (!IsWellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("The ListBox model exceeds the String limit or contains invalid UTF-16.");
            using JsonDocument document = JsonDocument.Parse(json,
                new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 4 });
            JsonElement root = document.RootElement;
            RequireFields(root, "items", "selectedIndex");
            if (!root.TryGetProperty("items", out JsonElement itemsElement) || itemsElement.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("selectedIndex", out JsonElement selectedElement) ||
                selectedElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Number))
                throw new InvalidDataException("The ListBox model requires an item array and an integer-or-null selected index.");
            var items = new List<string>();
            foreach (JsonElement item in itemsElement.EnumerateArray())
            {
                if (items.Count == 256 || item.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("The ListBox model contains too many items or a non-string item.");
                string text = item.GetString()!;
                if (!IsValidText(text)) throw new InvalidDataException("The ListBox model contains invalid item text.");
                items.Add(text);
            }
            int? selectedIndex = null;
            if (selectedElement.ValueKind == JsonValueKind.Number)
            {
                if (!selectedElement.TryGetInt32(out int index) || index < 0 || index >= items.Count)
                    throw new InvalidDataException("The ListBox selected index is invalid or outside its item range.");
                selectedIndex = index;
            }
            return new(Array.AsReadOnly(items.ToArray()), selectedIndex);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("The ListBox model descriptor is invalid.", error); }
    }

    private static void RequireFields(JsonElement element, params string[] expected)
    {
        switch (CompiledModelJson.ValidateFixedFieldSet(element, expected))
        {
            case CompiledModelJson.FixedFieldSetValidation.Valid:
                return;
            case CompiledModelJson.FixedFieldSetValidation.NotObject:
                throw new InvalidDataException("The ListBox model must be an object.");
            case CompiledModelJson.FixedFieldSetValidation.Missing:
                throw new InvalidDataException("The ListBox model omits a required field.");
            default:
                throw new InvalidDataException("The ListBox model contains a duplicate or unknown field.");
        }
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) return false;
            }
            else if (char.IsLowSurrogate(value[i])) return false;
        }
        return true;
    }
}
