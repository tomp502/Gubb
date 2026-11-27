using System.Collections.ObjectModel;
using System.Text.Json;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>An editable text field with replaceable choice snapshots.</summary>
public sealed partial class ComboBox : UiElement
{
    private ReadOnlyCollection<string> _items;
    private readonly TextBox _editor;
    private readonly Button _arrow;
    private readonly UiText _arrowTextNode;
    private readonly long _initialEditorInputRevision;
    private int _selectedIndex = -1;
    private bool _isTabStop = true, _partsReleased;
    private long _operationSerial, _valueRevision, _enabledSerial, _tabStopSerial;
    private long _itemsRevision;
    private Action? _cancelPicker;
    private EventHandler<ComboBoxValueChangedEventArgs>? _valueChanged;

    public ComboBox(IEnumerable<string> items, string text = "")
    {
        ArgumentNullException.ThrowIfNull(items);
        ValidateText(text, nameof(text));
        string[] copy = items.ToArray();
        foreach (string? item in copy)
        {
            if (item is null) throw new ArgumentException("Items cannot contain null captions.", nameof(items));
            ValidateText(item, nameof(items));
        }
        _items = Array.AsReadOnly(copy);
        Tag = "combobox";
        _editor = new TextBox();
        StepperPartConfiguration.ConfigureEditor(_editor);
        _arrow = new Button("▾") { IsTabStop = false };
        _arrow.SetFrameworkThemeFace(false);
        _arrowTextNode = (UiText)_arrow.InternalChildren.Single();
        _arrow.AddClass("stepper-button");
        _editor.Text = text;
        Add(_editor); Add(_arrow);
        _initialEditorInputRevision = _editor.InputRevision;
    }

    public IReadOnlyList<string> Items { get { VerifyOwnerThread(); return _items; } }
    internal long AccessibilityItemsRevision { get { VerifyOwnerThread(); return _itemsRevision; } }
    public bool ReplaceItems(IEnumerable<string> items, int selectedIndex)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(items);
        string[] copy = items.ToArray();
        foreach (string? item in copy)
        {
            if (item is null) throw new ArgumentException("Items cannot contain null captions.", nameof(items));
            ValidateText(item, nameof(items));
        }
        VerifyOwnerThread();
        EnsurePartsAvailable();
        if (selectedIndex < -1 || selectedIndex >= copy.Length) throw new ArgumentOutOfRangeException(nameof(selectedIndex));

        string oldText = _editor.Text;
        int oldIndex = _selectedIndex;
        long valueRevision = _valueRevision;
        long attachment = AttachmentVersion, editorAttachment = _editor.AttachmentVersion;
        long inputRevision = _editor.InputRevision;
        long operation = unchecked(++_operationSerial);
        Action? cancel = _cancelPicker;
        _cancelPicker = null;
        cancel?.Invoke();
        if (IsDisposed || _editor.IsDisposed || operation != _operationSerial || valueRevision != _valueRevision ||
            attachment != AttachmentVersion || editorAttachment != _editor.AttachmentVersion || inputRevision != _editor.InputRevision ||
            _cancelPicker is not null || !PartsAlive || HasDetachingSubtree() ||
            !string.Equals(oldText, _editor.Text, StringComparison.Ordinal) || oldIndex != _selectedIndex)
            return false;

        string nextText = selectedIndex < 0 ? oldText : copy[selectedIndex];
        bool tupleChanged = oldIndex != selectedIndex || !string.Equals(oldText, nextText, StringComparison.Ordinal);
        _items = Array.AsReadOnly(copy);
        unchecked { _itemsRevision++; }
        if (!tupleChanged)
        {
            unchecked { _valueRevision++; }
            NotifyChanged(UiChangeKind.State | UiChangeKind.Layout);
            return true;
        }
        var transition = new ComboTransition(this, _editor, operation, attachment, editorAttachment, inputRevision,
            valueRevision, nextText, selectedIndex, new ComboBoxValueChangedEventArgs(oldText, nextText, oldIndex, selectedIndex),
            pickerAlreadyCancelled: true);
        if (!string.Equals(nextText, oldText, StringComparison.Ordinal)) _editor.SetTextFromComboBox(nextText, transition);
        else { Commit(transition); CompleteTupleOnly(transition); }
        return true;
    }
    public string Text
    {
        get { VerifyOwnerThread(); EnsurePartsAvailable(); return _editor.Text; }
        set { VerifyOwnerThread(); EnsurePartsAvailable(); ValidateText(value, nameof(value)); _editor.Text = value; }
    }
    public int SelectedIndex
    {
        get { VerifyOwnerThread(); return _selectedIndex; }
        set
        {
            VerifyOwnerThread(); EnsurePartsAvailable();
            if (value < -1 || value >= _items.Count) throw new ArgumentOutOfRangeException(nameof(value));
            string nextText = value < 0 ? _editor.Text : _items[value];
            ComboTransition? transition = Reserve(_editor, nextText, value);
            if (transition is null) return;
            if (!string.Equals(nextText, _editor.Text, StringComparison.Ordinal)) _editor.SetTextFromComboBox(nextText, transition);
            else { Commit(transition); CompleteTupleOnly(transition); }
        }
    }
    public bool IsTabStop
    {
        get { VerifyOwnerThread(); return _isTabStop; }
        set { VerifyOwnerThread(); EnsurePartsAvailable(); if (_isTabStop == value) return; _isTabStop = value; unchecked { _tabStopSerial++; } _editor.IsTabStop = value; NotifyChanged(UiChangeKind.State); }
    }
    public event EventHandler<ComboBoxValueChangedEventArgs> ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    internal TextBox Editor => _editor;
    internal Button Arrow => _arrow;
    internal bool OwnsPart(Control control) => ReferenceEquals(control, _editor) || ReferenceEquals(control, _arrow);
    internal bool IsEditor(TextBox editor) => ReferenceEquals(_editor, editor);
    internal static bool IsValidCompiledSourceModel(string json)
    {
        try { _ = ParseCompiledSourceModel(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static (string[] Items, string Text) ParseCompiledSourceModel(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ComboBox model must be a JSON object.");
            string[]? items = null;
            string? text = null;
            bool itemsSeen = false, textSeen = false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("ComboBox model fields cannot be repeated.");
                switch (property.Name)
                {
                    case "items":
                        itemsSeen = true;
                        if (property.Value.ValueKind != JsonValueKind.Array) throw new InvalidDataException("ComboBox items must be an array.");
                        var result = new List<string>();
                        foreach (JsonElement item in property.Value.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } raw) throw new InvalidDataException("ComboBox items must be strings.");
                            if (result.Count == 256) throw new InvalidDataException("A compiled ComboBox cannot contain more than 256 items.");
                            result.Add(raw);
                        }
                        items = result.ToArray();
                        break;
                    case "text":
                        textSeen = true;
                        if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { } initialText)
                            throw new InvalidDataException("ComboBox text must be a string.");
                        text = initialText;
                        break;
                    default: throw new InvalidDataException("ComboBox model contains an unsupported field.");
                }
            }
            if (!itemsSeen || !textSeen || items is null || text is null) throw new InvalidDataException("ComboBox model requires items and text.");
            string[] captions = items.Select(CollapseHtmlWhitespaceForCompiled).ToArray();
            try
            {
                foreach (string caption in captions) ValidateText(caption, "items");
                ValidateText(text, "text");
            }
            catch (ArgumentException error) { throw new InvalidDataException("ComboBox model contains invalid single-line text.", error); }
            return (items, text);
        }
        catch (JsonException error) { throw new InvalidDataException("ComboBox model is invalid JSON.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("ComboBox model contains a value of the wrong kind.", error); }
    }

    internal void VerifyCompiledSourceModel(string json)
    {
        VerifyOwnerThread();
        var model = ParseCompiledSourceModel(json);
        if (!model.Items.Select(CollapseHtmlWhitespaceForCompiled).SequenceEqual(_items, StringComparer.Ordinal) ||
            !string.Equals(model.Text, _editor.Text, StringComparison.Ordinal) || _selectedIndex != -1)
            throw new InvalidOperationException("The registered ComboBox factory must preserve the compiled items, exact text, and unselected state.");
    }

    internal bool HasPristineCompiledScaffold()
    {
        VerifyOwnerThread();
        return !IsDisposed && !OwnerThreadId.HasValue && Parent is null && Tag == "combobox" && Id is null && Classes.Count == 0 &&
            HasOriginalParts && HasDefaultCompiledState;
    }

    internal bool HasDefaultCompiledState => !IsDisposed && !_editor.IsDisposed && _selectedIndex == -1 && _isTabStop && _operationSerial == 0 && _valueRevision == 0 &&
        _enabledSerial == 0 && _tabStopSerial == 0 && !_partsReleased && _cancelPicker is null && _valueChanged is null &&
        IsEnabled && _editor.InputRevision == _initialEditorInputRevision;

    internal bool HasOriginalParts => !IsDisposed && !_editor.IsDisposed && !_arrow.IsDisposed &&
        _editor.Parent == this && _arrow.Parent == this && InternalChildren.Count == 2 &&
        ReferenceEquals(InternalChildren[0], _editor) && ReferenceEquals(InternalChildren[1], _arrow) &&
        _editor.Tag == "input" && _editor.Id is null && _editor.Classes.Count == 1 && _editor.Classes.Contains("stepper-editor", StringComparer.Ordinal) && _editor.IsEnabled && _editor.IsTabStop &&
        !_editor.IsReadOnly && !_editor.IsPassword && _editor.MaxLength is null && _editor.SizeInCharacters == 20 && _editor.Placeholder.Length == 0 &&
        _editor.InternalChildren.Count == 0 && _arrow.Tag == "button" && _arrow.Id is null && _arrow.Classes.Count == 1 && _arrow.Classes.Contains("stepper-button", StringComparer.Ordinal) &&
        _arrow.Caption == "▾" && _arrow.IsEnabled && !_arrow.IsTabStop && !_arrow.IsPressed && _arrow.InternalChildren.Count == 1 &&
        !_arrowTextNode.IsDisposed && ReferenceEquals(_arrow.InternalChildren[0], _arrowTextNode) && _arrowTextNode.Text == "▾" && ScaffoldStylesIntact();

    private bool ScaffoldStylesIntact() =>
        !LocalStyle.TryGet(LayoutProperties.Display, out _) && !LocalStyle.TryGet(LayoutProperties.Direction, out _) &&
        !_editor.LocalStyle.TryGet(LayoutProperties.FlexGrow, out _) &&
        !_editor.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _) &&
        !_editor.LocalStyle.TryGet(LayoutProperties.MinWidth, out _) &&
        !_editor.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) && !_editor.LocalStyle.TryGet(LayoutProperties.Width, out _) && !_editor.LocalStyle.TryGet(LayoutProperties.Height, out _) &&
        !_arrow.LocalStyle.TryGet(LayoutProperties.Width, out _) && !_arrow.LocalStyle.TryGet(LayoutProperties.MinWidth, out _) &&
        !_arrow.LocalStyle.TryGet(LayoutProperties.FlexGrow, out _) && !_arrow.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _) &&
        !_arrow.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) && !_arrow.LocalStyle.TryGet(LayoutProperties.Height, out _);

    internal void CleanupFailedCompiledLoad()
    {
        if (IsDisposed) return;
        VerifyOwnerThread();
        try { if (!IsDisposed) DetachForeignChildren(this, _editor, _arrow); } catch { }
        try { if (!_editor.IsDisposed && HasKnownOwner(_editor.Parent)) DetachForeignChildren(_editor); } catch { }
        try { if (!_arrow.IsDisposed && HasKnownOwner(_arrow.Parent)) DetachForeignChildren(_arrow, _arrowTextNode); } catch { }
        try { if (!_arrowTextNode.IsDisposed && _arrowTextNode.Parent is null) _arrowTextNode.Dispose(); } catch { }

        bool HasKnownOwner(UiNode? parent) => parent is null || ReferenceEquals(parent, this) || ReferenceEquals(parent, _editor) || ReferenceEquals(parent, _arrow);

        static void DetachForeignChildren(UiElement owner, params UiNode[] retained)
        {
            var keep = new HashSet<UiNode>(retained, ReferenceEqualityComparer.Instance);
            foreach (UiNode child in owner.InternalChildren.ToArray())
                if (!keep.Contains(child)) owner.Remove(child);
        }
    }

    internal void DetachFromForeignParent(ISet<UiNode> ownedNodes)
    {
        VerifyOwnerThread();
        if (Parent is UiElement parent && !ownedNodes.Contains(parent)) parent.Remove(this);
    }

    internal static string CollapseHtmlWhitespaceForCompiled(string value)
    {
        var result = new System.Text.StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char character in value)
        {
            if (character is ' ' or '\t' or '\r' or '\n' or '\f') { pendingSpace = result.Length != 0; continue; }
            if (pendingSpace) result.Append(' ');
            result.Append(character);
            pendingSpace = false;
        }
        return result.ToString();
    }
    internal long ValueRevision { get { VerifyOwnerThread(); return _valueRevision; } }
    internal bool PartsAlive => !_partsReleased && !IsDisposed && !_editor.IsDisposed && !_arrow.IsDisposed &&
        _editor.Parent == this && _arrow.Parent == this && InternalChildren.Count == 2 &&
        ReferenceEquals(InternalChildren[0], _editor) && ReferenceEquals(InternalChildren[1], _arrow);
    internal IDisposable RegisterPickerCancellation(Action cancel)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(cancel);
        Action? previous = _cancelPicker;
        if (previous is not null)
        {
            _cancelPicker = null;
            previous();
        }
        if (IsDisposed) throw new ObjectDisposedException(nameof(ComboBox));
        VerifyOwnerThread();
        if (_cancelPicker is not null) throw new InvalidOperationException("A ComboBox picker cancellation is already registered.");
        _cancelPicker = cancel;
        return new PickerCancellationLease(this, cancel);
    }

    private void UnregisterPickerCancellation(Action cancel)
    {
        if (IsDisposed) return;
        VerifyOwnerThread();
        if (ReferenceEquals(_cancelPicker, cancel)) _cancelPicker = null;
    }

    internal ComboTransition? ReserveEditorText(TextBox editor, string nextText)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(editor, _editor) || IsDisposed || !ReferenceEquals(editor.Parent, this)) return null;
        EnsurePartsAvailable();
        ValidateText(nextText, nameof(nextText));
        return Reserve(editor, nextText, -1);
    }

    internal ComboTransition? Reserve(TextBox editor, string nextText, int nextIndex)
    {
        VerifyOwnerThread();
        if (!PartsAlive || !ReferenceEquals(editor, _editor) || !ReferenceEquals(editor.Parent, this)) return null;
        if (_selectedIndex == nextIndex && string.Equals(_editor.Text, nextText, StringComparison.Ordinal)) return null;
        long serial = unchecked(++_operationSerial);
        var args = new ComboBoxValueChangedEventArgs(_editor.Text, nextText, _selectedIndex, nextIndex);
        return new ComboTransition(this, editor, serial, AttachmentVersion, editor.AttachmentVersion,
            editor.InputRevision, _valueRevision, nextText, nextIndex, args);
    }

    internal bool Commit(ComboTransition transition)
    {
        if (!IsReservedCurrent(transition, checkInputRevision: false) ||
            _editor.InputRevision != transition.EditorInputRevision &&
            _editor.InputRevision != unchecked(transition.EditorInputRevision + 1) ||
            !string.Equals(_editor.Text, transition.NewText, StringComparison.Ordinal)) return false;
        _selectedIndex = transition.NewIndex;
        unchecked { _valueRevision++; }
        transition.CommittedRevision = _valueRevision;
        return true;
    }

    private bool IsTransitionIdentityCurrent(ComboTransition transition)
    {
        if (IsDisposed || transition.Editor.IsDisposed) return false;
        VerifyOwnerThread();
        return ReferenceEquals(transition.Owner, this) && transition.Serial == _operationSerial &&
            ReferenceEquals(transition.Editor, _editor) && ReferenceEquals(_editor.Parent, this) &&
            AttachmentVersion == transition.OwnerAttachment && _editor.AttachmentVersion == transition.EditorAttachment;
    }

    internal bool IsReservedCurrent(ComboTransition transition, bool checkInputRevision) =>
        IsTransitionIdentityCurrent(transition) && (!checkInputRevision || _editor.InputRevision == transition.EditorInputRevision) &&
        _valueRevision == transition.OldValueRevision;

    internal bool IsCommittedCurrent(ComboTransition transition) => IsTransitionIdentityCurrent(transition) &&
        _valueRevision == transition.CommittedRevision && _selectedIndex == transition.NewIndex &&
        _editor.InputRevision == (string.Equals(transition.Args.OldText, transition.NewText, StringComparison.Ordinal)
            ? transition.EditorInputRevision : unchecked(transition.EditorInputRevision + 1)) &&
        string.Equals(_editor.Text, transition.NewText, StringComparison.Ordinal);

    internal void CancelStalePicker(ComboTransition transition)
    {
        if (!IsCommittedCurrent(transition)) return;
        Action? oldPickerCancellation = _cancelPicker;
        _cancelPicker = null;
        oldPickerCancellation?.Invoke();
    }

    internal void PublishValueChanged(ComboTransition transition)
    {
        if (IsCommittedCurrent(transition)) _valueChanged?.Invoke(this, transition.Args);
    }

    internal void CompleteTupleOnly(ComboTransition transition)
    {
        if (!transition.PickerAlreadyCancelled) CancelStalePicker(transition);
        if (!IsCommittedCurrent(transition)) return;
        NotifyChanged(UiChangeKind.State | UiChangeKind.Layout);
        if (IsCommittedCurrent(transition)) PublishValueChanged(transition);
    }

    internal void CommitEditorMutation(ComboTransition transition)
    {
        if (!Commit(transition)) throw new InvalidOperationException("The ComboBox editor mutation reservation is no longer current.");
        if (!transition.PickerAlreadyCancelled) CancelStalePicker(transition);
    }

    internal void CompleteEditorMutation(ComboTransition transition) => PublishValueChanged(transition);

    internal bool TryCommitPickerSelection(int index, long expectedValueRevision, long expectedAttachmentVersion)
    {
        VerifyOwnerThread();
        if ((uint)index >= (uint)_items.Count || IsDisposed || !OwnerThreadId.HasValue || AttachmentVersion != expectedAttachmentVersion ||
            _valueRevision != expectedValueRevision || !PartsAlive || !ReferenceEquals(_editor.Parent, this)) return false;
        string nextText = _items[index];
        ComboTransition? transition = Reserve(_editor, nextText, index);
        if (transition is null) return true;
        if (!string.Equals(nextText, _editor.Text, StringComparison.Ordinal)) _editor.SetTextFromComboBox(nextText, transition);
        else { Commit(transition); CompleteTupleOnly(transition); }
        return true;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        long serial = unchecked(++_enabledSerial);
        long ownerAttachment = AttachmentVersion, editorAttachment = _editor.AttachmentVersion, arrowAttachment = _arrow.AttachmentVersion;
        bool IsCurrent() => serial == _enabledSerial && PartsAlive &&
            ReferenceEquals(_editor.Parent, this) && ReferenceEquals(_arrow.Parent, this) &&
            AttachmentVersion == ownerAttachment && _editor.AttachmentVersion == editorAttachment && _arrow.AttachmentVersion == arrowAttachment;
        if (!IsCurrent()) return;
        if (!current)
        {
            Action? oldPickerCancellation = _cancelPicker;
            _cancelPicker = null;
            oldPickerCancellation?.Invoke();
            if (!IsCurrent()) return;
        }
        _editor.IsEnabled = current;
        if (!IsCurrent()) return;
        _arrow.IsEnabled = current;
    }
    internal override void OnDetaching()
    {
        Action? oldPickerCancellation = _cancelPicker;
        _cancelPicker = null;
        oldPickerCancellation?.Invoke();
        base.OnDetaching();
    }

    internal void ValidateParts()
    {
        if (!PartsAlive) throw new InvalidOperationException("ComboBox requires its original private editor and arrow parts.");
    }

    private void EnsurePartsAvailable()
    {
        if (!PartsAlive) throw new InvalidOperationException("The ComboBox no longer owns its private editor and arrow parts.");
    }

    protected override void DisposeCore()
    {
        _valueChanged = null; _cancelPicker = null; _partsReleased = true;
        UiElement.ReleaseOwnedPart(this, _editor); UiElement.ReleaseOwnedPart(this, _arrow); base.DisposeCore();
    }

    private static void ValidateText(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        DropDownOption.ValidateUtf16(value, parameterName);
        if (value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("ComboBox text and captions must be single-line and contain no control characters.", parameterName);
    }
    private sealed class PickerCancellationLease(ComboBox owner, Action cancel) : IDisposable
    {
        private ComboBox? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.UnregisterPickerCancellation(cancel);
    }

    internal sealed class ComboTransition(ComboBox owner, TextBox editor, long serial, long ownerAttachment,
        long editorAttachment, long editorInputRevision, long oldValueRevision, string newText, int newIndex,
        ComboBoxValueChangedEventArgs args, bool pickerAlreadyCancelled = false)
    {
        internal ComboBox Owner { get; } = owner;
        internal TextBox Editor { get; } = editor;
        internal long Serial { get; } = serial;
        internal long OwnerAttachment { get; } = ownerAttachment;
        internal long EditorAttachment { get; } = editorAttachment;
        internal long EditorInputRevision { get; } = editorInputRevision;
        internal long OldValueRevision { get; } = oldValueRevision;
        internal string NewText { get; } = newText;
        internal int NewIndex { get; } = newIndex;
        internal ComboBoxValueChangedEventArgs Args { get; } = args;
        internal bool PickerAlreadyCancelled { get; } = pickerAlreadyCancelled;
        internal long CommittedRevision { get; set; }
    }
}

public sealed class ComboBoxValueChangedEventArgs : EventArgs
{
    internal ComboBoxValueChangedEventArgs(string oldText, string newText, int oldSelectedIndex, int newSelectedIndex)
    {
        OldText = oldText;
        NewText = newText;
        OldSelectedIndex = oldSelectedIndex;
        NewSelectedIndex = newSelectedIndex;
    }

    public string OldText { get; }
    public string NewText { get; }
    public int OldSelectedIndex { get; }
    public int NewSelectedIndex { get; }
}
