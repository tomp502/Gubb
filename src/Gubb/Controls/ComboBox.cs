using System.Collections.ObjectModel;
using System.Text.Json;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>An editable text field with an optional prefix-suggestion popup.</summary>
/// <remarks>Items are copied on construction and replacement. The editor and disclosure button are owned parts of
/// this control. When suggestions are enabled, typing an exact item caption selects that item as part of the same
/// edit. An unambiguous case-insensitive match is also selected. Other text remains unselected. Prefix suggestions
/// appear when enabled, the editor is focused, no item is selected, and at least one caption matches the current
/// prefix. An empty prefix matches every item.</remarks>
public partial class ComboBox : UiElement
{
    internal override string TestingControlKind => "ComboBox";

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.StepperDisplay);
            contribution.Add(FrameworkStyleDefaults.StepperDirection);
        }
        else if (element is TextBox editor && editor.HasClass("stepper-editor") && ReferenceEquals(editor.Parent, this) && IsEditor(editor))
            StepperPartConfiguration.AddEditorStyles(contribution);
        else if (element is Button arrow && arrow.HasClass("stepper-button") && ReferenceEquals(arrow.Parent, this) && OwnsPart(arrow))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Discover(StyleProperties.ButtonArtworkImage);
            contribution.Discover(StyleProperties.IconSlotWidth);
            contribution.Discover(StyleProperties.IconSlotHeight);
            contribution.Add(FrameworkStyleDefaults.ComboBoxDisclosureArtwork);
            StepperPartConfiguration.AddButtonStyles(contribution);
            contribution.Add(FrameworkStyleDefaults.ComboBoxDisclosureSlotWidth);
            contribution.Add(FrameworkStyleDefaults.ComboBoxDisclosureSlotHeight);
        }
        return false;
    }

    private sealed record TextInputAdmission(long OwnerAttachment, long ValueRevision);
    private sealed record PendingSuggestions(long Serial, long OwnerAttachment, long EditorAttachment,
        long ValueRevision, long EditorInputRevision, long ItemsRevision, string Text);
    internal override bool AllowsDescendantTextPointerAutoScroll(Control part) =>
        part is not TextBox textBox || !ReferenceEquals(textBox.Parent, this) || !IsEditor(textBox);
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    private ReadOnlyCollection<string> _items;
    private readonly TextBox _editor;
    private readonly TextBox.EditOwnerParticipant _editorEditOwner;
    private readonly Button _arrow;
    private readonly UiText _arrowTextNode;
    private readonly long _initialEditorInputRevision;
    private readonly bool _initialSuggestionsEnabled;
    private int _selectedIndex = -1;
    private bool _isTabStop = true, _partsReleased, _suggestionsEnabled;
    private long _operationSerial, _valueRevision, _enabledSerial, _tabStopSerial;
    private long _itemsRevision;
    private long _suggestionsSettingsRevision;
    private Action? _cancelPicker;
    private PendingSuggestions? _pendingSuggestions;
    private EventHandler<ComboBoxValueChangedEventArgs>? _valueChanged;
    private ArrowPress? _activeArrowPress, _retiredArrowPress;

    /// <summary>Creates an editable field with the supplied items and initial text. Suggestions start disabled.</summary>
    /// <param name="items">Captions copied into the control; null entries and invalid single-line text are rejected.</param>
    /// <param name="text">Initial text, which need not match an item.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    /// <exception cref="ArgumentException">An item or <paramref name="text"/> contains invalid single-line text.</exception>
    public ComboBox(IEnumerable<string> items, string text = "") : this(items, text, suggestionsEnabled: false) { }

    /// <summary>Initialises a derived control from the compiled ComboBox data supplied by the UI loader.</summary>
    /// <param name="construction">Compiled construction data containing items, initial text and suggestion setting.</param>
    protected ComboBox(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ComboBox>().Items,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ComboBox>().Text,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ComboBox>().SuggestionsEnabled) { }

    /// <summary>Creates an editable field with the supplied items, initial text and suggestion setting.</summary>
    /// <param name="items">Captions copied into the control; null entries and invalid single-line text are rejected.</param>
    /// <param name="text">Initial text, which need not match an item.</param>
    /// <param name="suggestionsEnabled">Whether typing with no selected item can show matching captions in a case-insensitive prefix list.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    /// <exception cref="ArgumentException">An item or <paramref name="text"/> contains invalid single-line text.</exception>
    public ComboBox(IEnumerable<string> items, string text, bool suggestionsEnabled)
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
        _suggestionsEnabled = suggestionsEnabled;
        _initialSuggestionsEnabled = suggestionsEnabled;
        Tag = "combobox";
        _editor = new TextBox();
        StepperPartConfiguration.ConfigureEditor(_editor);
        _arrow = new Button("▾") { IsTabStop = false, UseButtonArtworkSlot = true };
        _arrow.CollectionOwner = this;
        _arrow.SetFrameworkThemeFace(false);
        _arrowTextNode = (UiText)_arrow.InternalChildren.Single();
        _arrow.AddClass("stepper-button");
        _arrow.AddClass(Button.ButtonArtworkRoleClassName);
        _editor.Text = text;
        AddChild(_editor); AddChild(_arrow);
        _initialEditorInputRevision = _editor.InputRevision;
        _editorEditOwner = new TextBox.EditOwnerParticipant(_editor, ReserveEditorText, ReplayEditorHistory,
            IsCurrentEditorOwner);
        _editor.InstallEditOwner(_editorEditOwner);
        RegisterBeforeDisposeCallback(ClearEditorEditOwner);
    }

    /// <summary>Gets the read-only item snapshot currently used by this control.</summary>
    /// <remarks>Each snapshot is copied from the input supplied to the constructor or <see cref="ReplaceItems"/>.</remarks>
    public IReadOnlyList<string> Items { get { VerifyOwnerThread(); return _items; } }
    internal long AccessibilityItemsRevision { get { VerifyOwnerThread(); return _itemsRevision; } }
    /// <summary>Replaces the item snapshot and sets the selected index, or keeps the current text when the index is -1.</summary>
    /// <param name="items">New captions, copied before the current suggestion popup is cancelled.</param>
    /// <param name="selectedIndex">An item index, or -1 to leave the current text unchanged and select no item.</param>
    /// <returns><see langword="true"/> when the replacement is applied; <see langword="false"/> if cancellation or a reentrant change made it stale.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    /// <exception cref="ArgumentException">An item is null or contains invalid single-line text.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="selectedIndex"/> is outside -1 through the last item.</exception>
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
        _pendingSuggestions = null;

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
            _cancelPicker is not null || !PartsAlive || HasDetachingNodeInSubtree() ||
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
        var transition = new ComboTransition(this, _editorEditOwner, _editor, operation, attachment, editorAttachment, inputRevision,
            valueRevision, nextText, selectedIndex, new ComboBoxValueChangedEventArgs(oldText, nextText, oldIndex, selectedIndex),
            pickerAlreadyCancelled: true);
        if (!string.Equals(nextText, oldText, StringComparison.Ordinal)) _editor.SetTextFromOwner(nextText, transition);
        else { Commit(transition); CompleteTupleOnly(transition); }
        return true;
    }
    /// <summary>Gets or sets the editor text. Programmatic assignment does not select an item, and the text may differ from every item.</summary>
    /// <exception cref="ArgumentException">The assigned value is not valid single-line text.</exception>
    public string Text
    {
        get { VerifyOwnerThread(); EnsurePartsAvailable(); return _editor.Text; }
        set
        {
            VerifyOwnerThread(); EnsurePartsAvailable(); ValidateText(value, nameof(value));
            if (string.Equals(_editor.Text, value, StringComparison.Ordinal)) return;
            ComboTransition? transition = Reserve(_editor, value, -1);
            if (transition is not null) _editor.SetTextFromOwner(value, transition);
        }
    }
    /// <summary>Gets or sets the selected item index; -1 means that no item is selected.</summary>
    /// <remarks>Setting an item index also sets <see cref="Text"/> to that item's caption. Setting -1 keeps the text.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The assigned index is outside -1 through the last item.</exception>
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
            if (!string.Equals(nextText, _editor.Text, StringComparison.Ordinal)) _editor.SetTextFromOwner(nextText, transition);
            else { Commit(transition); CompleteTupleOnly(transition); }
        }
    }
    /// <summary>Gets or sets whether typing with no selected item can show matching captions in a suggestion list.</summary>
    /// <remarks>Suggestions use ordinal, case-insensitive prefix comparison and the list retains original item indices.
    /// Exact ordinal caption matches take precedence. If identical captions are duplicated, the current matching
    /// selection is kept or the first match is used. Without an exact match, edited text selects an item only when one
    /// caption matches case-insensitively. Ambiguous or unmatched text stays unselected. Empty text matches every item,
    /// while text with no prefix matches opens no popup. Choosing a suggestion commits that item's original index.</remarks>
    public bool SuggestionsEnabled
    {
        get { VerifyOwnerThread(); return _suggestionsEnabled; }
        set
        {
            VerifyOwnerThread(); EnsurePartsAvailable();
            if (_suggestionsEnabled == value) return;
            _suggestionsEnabled = value;
            _pendingSuggestions = null;
            long settingsRevision = unchecked(++_suggestionsSettingsRevision);
            long ownerAttachment = AttachmentVersion, editorAttachment = _editor.AttachmentVersion;
            if (!value)
            {
                Action? cancel = _cancelPicker;
                _cancelPicker = null;
                cancel?.Invoke();
            }
            if (IsDisposed || settingsRevision != _suggestionsSettingsRevision || value != _suggestionsEnabled ||
                AttachmentVersion != ownerAttachment || _editor.IsDisposed || _editor.AttachmentVersion != editorAttachment ||
                !ReferenceEquals(_editor.Parent, this)) return;
            NotifyChanged(UiChangeKind.State);
        }
    }
    /// <summary>Gets or sets whether the editor participates in keyboard tab navigation.</summary>
    public bool IsTabStop
    {
        get { VerifyOwnerThread(); return _isTabStop; }
        set { VerifyOwnerThread(); EnsurePartsAvailable(); if (_isTabStop == value) return; _isTabStop = value; unchecked { _tabStopSerial++; } _editor.IsTabStop = value; NotifyChanged(UiChangeKind.State); }
    }
    /// <summary>Occurs after text or selected-item state changes through typing or the control's public setters.</summary>
    /// <remarks>Changing only the item snapshot does not raise this event when the text and selected index stay the same.</remarks>
    public event EventHandler<ComboBoxValueChangedEventArgs> ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    /// <summary>Raises <see cref="ValueChanged"/> for a committed text or selection change.</summary>
    /// <param name="args">The old and new text and selected indices.</param>
    protected virtual void OnValueChanged(ComboBoxValueChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _valueChanged?.Invoke(this, args);
    }

    internal TextBox Editor => _editor;
    internal Button Arrow => _arrow;
    internal bool OwnsPart(Control control) => ReferenceEquals(control, _editor) || ReferenceEquals(control, _arrow);
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control))
        {
            enabled = IsEnabled;
            return true;
        }
        enabled = false;
        return false;
    }
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (dependent is Control control && ReferenceEquals(control.Parent, this) &&
            (ReferenceEquals(control, _editor) || ReferenceEquals(control, _arrow)))
        {
            add(this);
            add(_editor);
        }
    }
    internal bool IsEditor(TextBox editor) => ReferenceEquals(_editor, editor);
    internal static bool IsValidCompiledSourceModel(string json)
    {
        try { _ = ParseCompiledSourceModel(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static (string[] Items, string Text, bool SuggestionsEnabled) ParseCompiledSourceModel(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ComboBox model must be a JSON object.");
            string[]? items = null;
            string? text = null;
            bool suggestionsEnabled = false;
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
                    case "suggestionsEnabled":
                        if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            throw new InvalidDataException("ComboBox suggestionsEnabled must be Boolean.");
                        suggestionsEnabled = property.Value.GetBoolean();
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
            return (items, text, suggestionsEnabled);
        }
        catch (JsonException error) { throw new InvalidDataException("ComboBox model is invalid JSON.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("ComboBox model contains a value of the wrong kind.", error); }
    }

    internal void VerifyCompiledSourceModel(string json)
    {
        VerifyOwnerThread();
        var model = ParseCompiledSourceModel(json);
        if (!model.Items.Select(CollapseHtmlWhitespaceForCompiled).SequenceEqual(_items, StringComparer.Ordinal) ||
            !string.Equals(model.Text, _editor.Text, StringComparison.Ordinal) || _selectedIndex != -1 ||
            _suggestionsEnabled != model.SuggestionsEnabled)
            throw new InvalidOperationException("The registered ComboBox factory must preserve the compiled items, exact text, suggestions setting, and unselected state.");
    }

    internal bool HasPristineCompiledScaffold()
    {
        VerifyOwnerThread();
        return !IsDisposed && !OwnerThreadId.HasValue && Parent is null && Tag == "combobox" && Id is null && Classes.Count == 0 &&
            HasOriginalParts && HasDefaultCompiledState;
    }

    internal bool HasDefaultCompiledState => !IsDisposed && !_editor.IsDisposed && _selectedIndex == -1 && _isTabStop && _operationSerial == 0 && _valueRevision == 0 &&
        _enabledSerial == 0 && _tabStopSerial == 0 && _suggestionsSettingsRevision == 0 &&
        _suggestionsEnabled == _initialSuggestionsEnabled && !_partsReleased && _cancelPicker is null && _valueChanged is null &&
        IsEnabled && _editor.InputRevision == _initialEditorInputRevision;

    internal bool HasOriginalParts => !IsDisposed && !_editor.IsDisposed && !_arrow.IsDisposed &&
        _editor.Parent == this && _arrow.Parent == this && InternalChildren.Count == 2 &&
        ReferenceEquals(InternalChildren[0], _editor) && ReferenceEquals(InternalChildren[1], _arrow) &&
        _editor.Tag == "input" && _editor.Id is null && _editor.Classes.Count == 1 && _editor.Classes.Contains("stepper-editor", StringComparer.Ordinal) && _editor.IsEnabled && _editor.IsTabStop &&
        !_editor.IsReadOnly && !_editor.IsPassword && _editor.MaxLength is null && _editor.SizeInCharacters == 20 && _editor.Placeholder.Length == 0 &&
        _editor.InternalChildren.Count == 0 && _arrow.Tag == "button" && _arrow.Id is null && _arrow.Classes.Count == 2 &&
        _arrow.Classes.Contains("stepper-button", StringComparer.Ordinal) &&
        _arrow.Classes.Contains(Button.ButtonArtworkRoleClassName, StringComparer.Ordinal) &&
        _arrow.UseButtonArtworkSlot && _arrow.Caption == "▾" && _arrow.IsEnabled && !_arrow.IsTabStop &&
        !_arrow.IsPressed && _arrow.InternalChildren.Count == 1 &&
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
                if (!keep.Contains(child)) owner.RemoveChild(child);
        }
    }

    internal void DetachFromForeignParent(ISet<UiNode> ownedNodes)
    {
        VerifyOwnerThread();
        if (Parent is UiElement parent && !ownedNodes.Contains(parent)) parent.RemoveChild(this);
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
    internal override long DropDownOpenRevision => _valueRevision;
    internal override bool OwnsDropDownKeyboardTarget(Control focused) => focused is TextBox editor && IsEditor(editor);
    internal override bool HandleClosedDropDownKey(Control focused, ControlCoordinator coordinator, DropDownKey key,
        bool repeat, bool shift, bool control, bool alt, bool super, out bool activationRequested)
    {
        activationRequested = false;
        if (!OwnsDropDownKeyboardTarget(focused) || repeat || key != DropDownKey.Down ||
            shift || control || super) return false;
        bool handled = TryCreateDropDownOpenRequest(focused, coordinator, out DropDownOpenRequest? request);
        if (!handled) return false;
        if (request is not null) coordinator.QueueKeyboardDropDownRequest(request);
        activationRequested = true;
        return true;
    }
    internal override bool TryCreateDropDownOpenRequest(Control focused, ControlCoordinator coordinator,
        out DropDownOpenRequest? request)
    {
        request = null;
        if (!OwnsDropDownKeyboardTarget(focused)) return false;
        coordinator.EnsureCurrentForOwner();
        if (!coordinator.IsKeyboardFocusedForOwner || !ReferenceEquals(coordinator.FocusedControlForOwner, focused) ||
            !coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) ||
            !OwnsDropDownKeyboardTarget(focused)) return false;
        if (!coordinator.InputOwnerIsNone || coordinator.SemanticInvocationIsActive) return true;
        return TryCreateComboArrowRequest(focused, coordinator, repeat: false,
            coordinator.KeyboardFocusRevision, coordinator.InteractionGeneration, out request);
    }
    internal override bool IsCurrentDropDownOpenRequest(DropDownOpenRequest request) =>
        ReferenceEquals(request.Owner, this) && ReferenceEquals(request.FocusTarget, _editor) && PartsAlive &&
        ReferenceEquals(_editor.Parent, this) && request.SelectionRevision == _valueRevision &&
        (!request.IsSuggestions || SuggestionsRequestIsCurrent(request));
    internal override bool SupportsDropDownTypeAhead => true;
    internal override int DropDownChoiceCount => Items.Count;
    internal override string GetDropDownChoiceCaption(int index) => Items[index];
    internal override int DropDownSelectedIndex => SelectedIndex;
    internal override bool TryCommitDropDownSelection(int index, long expectedRevision, long expectedAttachment,
        Func<bool> disableRevisionCurrent) => TryCommitPickerSelection(index, expectedRevision, expectedAttachment);
    internal override bool IsCurrentLabelAssociationTarget(Control target) =>
        !IsDisposed && OwnerThreadId == target.OwnerThreadId && IsEnabled && PartsAlive &&
        target is TextBox editor && IsEditor(editor);
    internal override Control? ResolveLabelAssociationFocusTarget() => PartsAlive ? _editor : null;
    internal override IDisposable RegisterDropDownOpenCancellation(Action cancel) => RegisterPickerCancellation(cancel);
    private bool TryCreateComboArrowRequest(Control focused, ControlCoordinator coordinator,
        bool repeat, long focusRevision, long interactionGeneration, out DropDownOpenRequest? request)
    {
        request = null;
        if (!OwnsDropDownKeyboardTarget(focused)) return false;
        if (repeat) return true;
        ArrowOpenIntent? intent = CaptureArrowOpenIntent();
        if (intent is null ||
            !coordinator.TryGetDropDownOwnerPlacement(this, out LogicalBounds bounds, out LogicalBounds clip)) return true;
        long startingFocusRevision = focusRevision;
        DropDownOpenRequest candidate = new(this, _editor, coordinator, DropDownInvocation.Keyboard, bounds, clip, startingFocusRevision);
        bool transferred = false;
        try
        {
            if (candidate.SelectionRevision == intent.ValueRevision && IsCurrentArrowOpenIntent(intent) &&
                coordinator.KeyboardFocusRevision == startingFocusRevision &&
                coordinator.InteractionGeneration == interactionGeneration && candidate.IsAnchorCurrent())
            {
                request = candidate;
                transferred = true;
            }
            return true;
        }
        finally
        {
            if (!transferred)
            {
                try { candidate.Cancel(); }
                finally { candidate.Dispose(); }
            }
        }
    }
    internal bool CanSetAccessibilityValue(long expectedValueRevision) =>
        !_editor.IsReadOnly && !_editor.IsPassword && _valueRevision == expectedValueRevision;
    internal ArrowPress? ActiveArrowPress => _activeArrowPress;
    internal ArrowPress? ActiveOrRetiredArrowPress => _activeArrowPress ?? _retiredArrowPress;
    internal override long FocusModelRevision => ValueRevision;
    internal override bool IsFocusModelCurrent(long modelRevision, long lifecycleRevision) => ValueRevision == modelRevision;
    internal override bool IsCompositeFocusOwnerEnabled() =>
        !IsDisposed && IsEnabled && PartsAlive && Editor.OwnerThreadId == OwnerThreadId && Arrow.OwnerThreadId == OwnerThreadId;
    internal override bool OwnsInputPart(Control part) => !IsDisposed && !_partsReleased && PartsAlive &&
        ReferenceEquals(part.Parent, this) && OwnsPart(part) &&
        (part is not Button button || ReferenceEquals(button.CollectionOwner, this));
    internal override object? CapturePrivateTextClipboardState(Control part) =>
        ReferenceEquals(part, _editor) && OwnsInputPart(part)
            ? new TextInputAdmission(AttachmentVersion, _valueRevision) : null;
    internal override bool IsPrivateTextClipboardStateCurrent(Control part, object? admission) =>
        admission is TextInputAdmission captured && ReferenceEquals(part, _editor) && OwnsInputPart(part) &&
        AttachmentVersion == captured.OwnerAttachment && _valueRevision == captured.ValueRevision;
    internal override bool BlocksPrivateTextRepeat(Control part) =>
        part is TextBox editor && ReferenceEquals(editor.Parent, this) && IsEditor(editor);
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = IsEnabled && !IsDisposed && PartsAlive && OwnsPart(part) && root.IsInRootForOwner(this);
        return true;
    }
    internal override bool TryChooseFocusPart(Control? current, Func<Control, Func<bool>, bool> choose)
    {
        TextBox editor = Editor;
        bool PartsCurrent() => OwnerThreadId == editor.OwnerThreadId && OwnerThreadId == Arrow.OwnerThreadId && PartsAlive;
        return PartsCurrent() && choose(editor, () => PartsCurrent() && OwnsPart(editor) && ReferenceEquals(editor.Parent, this));
    }
    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) =>
        OwnsInputPart(button) && ReferenceEquals(button, _arrow) ? _editor : button;
    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start) =>
        start.Pointer && OwnsInputPart(button) && ReferenceEquals(button, _arrow) ? BeginArrowPress(button) : null;
    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        ReferenceEquals(button, _arrow) && receipt is ArrowPress press && ReferenceEquals(press.Arrow, button) &&
        IsCurrentArrowPress(press) ? press : null;
    internal override DropDownOpenRequest? PrepareOwnedButtonDropDownOpen(Button button, long identity, object receipt,
        ControlCoordinator coordinator, LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision) =>
        ReferenceEquals(button, _arrow) && receipt is ArrowPress press && ReferenceEquals(press.Arrow, button) &&
        IsCurrentArrowPress(press) && ReferenceEquals(_activeArrowPress, press)
            ? new DropDownOpenRequest(this, _editor, coordinator, DropDownInvocation.Pointer, anchorBounds, anchorClip, focusRevision)
            : null;
    internal override bool ReleaseOwnedButtonBeforePathCleanup(Button button, long identity, object receipt,
        ControlCoordinator root, ControlCoordinator.OwnedControlInputRetirement retirement)
    {
        if (!ReferenceEquals(button, _arrow) || receipt is not ArrowPress press || !ReferenceEquals(press.Arrow, button) ||
            !IsArrowPressCleanupCurrent(press) || !root.IsRetiredOwnedControlInputCurrent(retirement) ||
            !ReferenceEquals(retirement.Target, button) || retirement.TargetAttachment != button.AttachmentVersion) return false;
        button.Release(activate: false);
        return true;
    }
    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        ReferenceEquals(button, _arrow) && receipt is ArrowPress press && ReferenceEquals(press.Arrow, button) && IsCurrentArrowPress(press);
    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is ArrowPress press && ReferenceEquals(press.Arrow, button) && IsArrowPressCleanupCurrent(press))
            RetireArrowPress(press);
    }
    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        if (releaseSnapshot is ArrowPress press && ReferenceEquals(press.Arrow, button) && IsArrowPressCleanupCurrent(press))
            RetireArrowPress(press);
    }
    internal ArrowPress? BeginArrowPress(Button arrow)
    {
        if (!OwnsInputPart(arrow) || !ReferenceEquals(arrow, _arrow)) return null;
        _retiredArrowPress = null;
        return _activeArrowPress = new(this, arrow, AttachmentVersion, arrow.AttachmentVersion, _valueRevision);
    }
    internal bool IsCurrentArrowPress(ArrowPress press) => ReferenceEquals(press.Owner, this) && !press.Retired &&
        (ReferenceEquals(_activeArrowPress, press) || ReferenceEquals(_retiredArrowPress, press)) &&
        !IsDisposed && !_partsReleased && PartsAlive && AttachmentVersion == press.OwnerAttachment &&
        press.Arrow.AttachmentVersion == press.ArrowAttachment && _valueRevision == press.ValueRevision &&
        ReferenceEquals(press.Arrow, _arrow) && OwnsInputPart(press.Arrow);
    internal bool IsArrowPressCleanupCurrent(ArrowPress press) => ReferenceEquals(press.Owner, this) &&
        (ReferenceEquals(_activeArrowPress, press) || ReferenceEquals(_retiredArrowPress, press)) &&
        !IsDisposed && !press.Arrow.IsDisposed &&
        AttachmentVersion == press.OwnerAttachment && press.Arrow.AttachmentVersion == press.ArrowAttachment &&
        ReferenceEquals(press.Arrow, _arrow);
    internal void RetireArrowPress(ArrowPress press)
    {
        if (ReferenceEquals(_activeArrowPress, press))
        {
            _activeArrowPress = null;
            _retiredArrowPress = press;
        }
        press.Retired = true;
    }
    internal void EndArrowPress()
    {
        if (_activeArrowPress is { } press)
        {
            _activeArrowPress = null;
            _retiredArrowPress = press;
        }
    }

    internal ArrowOpenIntent? CaptureArrowOpenIntent() => OwnsInputPart(_arrow)
        ? new ArrowOpenIntent(this, AttachmentVersion, _arrow.AttachmentVersion, _valueRevision)
        : null;
    internal bool IsCurrentArrowOpenIntent(ArrowOpenIntent intent) => ReferenceEquals(intent.Owner, this) &&
        !IsDisposed && PartsAlive && AttachmentVersion == intent.OwnerAttachment &&
        _arrow.AttachmentVersion == intent.ArrowAttachment && _valueRevision == intent.ValueRevision;

    internal sealed class ArrowPress(ComboBox owner, Button arrow, long ownerAttachment, long arrowAttachment, long valueRevision)
    {
        internal ComboBox Owner { get; } = owner;
        internal Button Arrow { get; } = arrow;
        internal long OwnerAttachment { get; } = ownerAttachment;
        internal long ArrowAttachment { get; } = arrowAttachment;
        internal long ValueRevision { get; } = valueRevision;
        internal bool Retired { get; set; }
    }
    internal sealed class ArrowOpenIntent(ComboBox owner, long ownerAttachment, long arrowAttachment, long valueRevision)
    {
        internal ComboBox Owner { get; } = owner;
        internal long OwnerAttachment { get; } = ownerAttachment;
        internal long ArrowAttachment { get; } = arrowAttachment;
        internal long ValueRevision { get; } = valueRevision;
    }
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

    private ComboTransition? ReserveEditorText(string nextText)
    {
        VerifyOwnerThread();
        if (!IsCurrentEditorOwner()) return null;
        EnsurePartsAvailable();
        ValidateText(nextText, nameof(nextText));
        return Reserve(_editor, nextText, FindTypedItem(nextText));
    }

    private int FindTypedItem(string text)
    {
        if (!_suggestionsEnabled) return -1;

        int exactMatch = -1;
        int foldedMatch = -1;
        for (int index = 0; index < _items.Count; index++)
        {
            if (string.Equals(_items[index], text, StringComparison.Ordinal))
            {
                // Prefer the currently selected instance when captions are duplicated.
                if (_selectedIndex == index) return index;
                if (exactMatch < 0) exactMatch = index;
            }
            else if (string.Equals(_items[index], text, StringComparison.OrdinalIgnoreCase))
            {
                if (foldedMatch >= 0) foldedMatch = -2;
                else if (foldedMatch != -2) foldedMatch = index;
            }
        }

        return exactMatch >= 0 ? exactMatch : foldedMatch >= 0 ? foldedMatch : -1;
    }

    internal ComboTransition? Reserve(TextBox editor, string nextText, int nextIndex)
    {
        VerifyOwnerThread();
        if (!PartsAlive || !ReferenceEquals(editor, _editor) || !ReferenceEquals(editor.Parent, this)) return null;
        if (_selectedIndex == nextIndex && string.Equals(_editor.Text, nextText, StringComparison.Ordinal)) return null;
        long serial = unchecked(++_operationSerial);
        var args = new ComboBoxValueChangedEventArgs(_editor.Text, nextText, _selectedIndex, nextIndex);
        return new ComboTransition(this, _editorEditOwner, editor, serial, AttachmentVersion, editor.AttachmentVersion,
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
        if (!IsCommittedCurrent(transition)) return;
        OnValueChanged(transition.Args);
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

    internal void CompleteEditorMutation(ComboTransition transition)
    {
        _pendingSuggestions = null;
        PublishValueChanged(transition);
        if (_suggestionsEnabled && transition.NewIndex == -1 &&
            !string.Equals(transition.Args.OldText, transition.NewText, StringComparison.Ordinal) &&
            IsCommittedCurrent(transition))
            _pendingSuggestions = new(transition.Serial, AttachmentVersion, _editor.AttachmentVersion,
                transition.CommittedRevision, _editor.InputRevision, _itemsRevision, _editor.Text);
    }

    internal override bool CompleteDropDownRequest(Control focused, ControlCoordinator coordinator, long expectedFocusRevision,
        out DropDownOpenRequest? request)
    {
        request = null;
        PendingSuggestions? pending = _pendingSuggestions;
        if (pending is null) return false;
        _pendingSuggestions = null;
        if (!_suggestionsEnabled || !ReferenceEquals(focused, _editor) || !PartsAlive || IsDisposed || !IsEnabled ||
            !ReferenceEquals(_editor.Parent, this) || !coordinator.IsKeyboardFocusedForOwner ||
            !ReferenceEquals(coordinator.FocusedControlForOwner, focused) ||
            coordinator.KeyboardFocusRevision != expectedFocusRevision ||
            pending.Serial != _operationSerial || pending.OwnerAttachment != AttachmentVersion ||
            pending.EditorAttachment != _editor.AttachmentVersion || pending.ValueRevision != _valueRevision ||
            pending.EditorInputRevision != _editor.InputRevision || pending.ItemsRevision != _itemsRevision ||
            !string.Equals(pending.Text, _editor.Text, StringComparison.Ordinal)) return true;
        if (!coordinator.TryGetDropDownOwnerPlacement(this, out LogicalBounds bounds, out LogicalBounds clip)) return true;

        int[] matches = Enumerable.Range(0, _items.Count)
            .Where(index => _items[index].StartsWith(pending.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0) return true;
        var candidate = new DropDownOpenRequest(this, _editor, coordinator, DropDownInvocation.Keyboard,
            bounds, clip, expectedFocusRevision, matches, pending.EditorInputRevision, pending.ItemsRevision, pending.Text);
        if (!IsCurrentDropDownOpenRequest(candidate) || !candidate.IsAnchorCurrent())
        {
            candidate.Cancel();
            candidate.Dispose();
            return true;
        }
        request = candidate;
        return true;
    }

    private bool SuggestionsRequestIsCurrent(DropDownOpenRequest request)
    {
        if (!_suggestionsEnabled || request.SourceIndices is not { Length: > 0 } indices ||
            request.EditorInputRevision != _editor.InputRevision || request.ItemsRevision != _itemsRevision ||
            !string.Equals(request.EditorText, _editor.Text, StringComparison.Ordinal)) return false;
        return true;
    }

    private bool IsCurrentEditorOwner() => !IsDisposed && IsEditor(_editor) && ReferenceEquals(_editor.Parent, this);

    private void ReplayEditorHistory(Action replay)
    {
        _editor.BreakUndoGrouping();
        replay();
    }

    private void ClearEditorEditOwner()
    {
        if (!_editor.IsDisposed) _editor.ClearEditOwner(_editorEditOwner);
    }

    internal bool TryCommitPickerSelection(int index, long expectedValueRevision, long expectedAttachmentVersion)
    {
        VerifyOwnerThread();
        if ((uint)index >= (uint)_items.Count || IsDisposed || !OwnerThreadId.HasValue || AttachmentVersion != expectedAttachmentVersion ||
            _valueRevision != expectedValueRevision || !PartsAlive || !ReferenceEquals(_editor.Parent, this)) return false;
        string nextText = _items[index];
        ComboTransition? transition = Reserve(_editor, nextText, index);
        if (transition is null) return true;
        if (!string.Equals(nextText, _editor.Text, StringComparison.Ordinal)) _editor.SetTextFromOwner(nextText, transition);
        else { Commit(transition); CompleteTupleOnly(transition); }
        return true;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current && _activeArrowPress is { } activePress) RetireArrowPress(activePress);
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
        _pendingSuggestions = null;
        if (_activeArrowPress is { } activePress) RetireArrowPress(activePress);
        Action? oldPickerCancellation = _cancelPicker;
        _cancelPicker = null;
        oldPickerCancellation?.Invoke();
        base.OnDetaching();
    }

    internal override void ValidateAdmittedLayout()
    {
        if (!PartsAlive) throw new InvalidOperationException("ComboBox requires its original private editor and arrow parts.");
    }

    private void EnsurePartsAvailable()
    {
        if (!PartsAlive) throw new InvalidOperationException("The ComboBox no longer owns its private editor and arrow parts.");
    }

    internal override void ReleaseOwnedResources()
    {
        _pendingSuggestions = null;
        if (_activeArrowPress is { } activePress) RetireArrowPress(activePress);
        _valueChanged = null; _cancelPicker = null; _partsReleased = true;
        if (ReferenceEquals(_arrow.CollectionOwner, this)) _arrow.CollectionOwner = null;
        UiElement.DisposeOwnedPart(this, _editor); UiElement.DisposeOwnedPart(this, _arrow); base.ReleaseOwnedResources();
    }

    private static void ValidateText(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        Gubb.Utf16Text.Validate(value, parameterName);
        if (value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("ComboBox text and captions must be single-line and contain no control characters.", parameterName);
    }
    private sealed class PickerCancellationLease(ComboBox owner, Action cancel) : IDisposable
    {
        private ComboBox? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.UnregisterPickerCancellation(cancel);
    }

    internal sealed class ComboTransition(ComboBox owner, TextBox.EditOwnerParticipant participant, TextBox editor,
        long serial, long ownerAttachment, long editorAttachment, long editorInputRevision, long oldValueRevision,
        string newText, int newIndex, ComboBoxValueChangedEventArgs args, bool pickerAlreadyCancelled = false)
        : TextBox.EditTransition(participant, editor)
    {
        internal ComboBox Owner { get; } = owner;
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
        internal override void Commit() => Owner.CommitEditorMutation(this);
        internal override bool IsCurrent() => Owner.IsCommittedCurrent(this);
        internal override void Complete() => Owner.CompleteEditorMutation(this);
    }
}

/// <summary>Describes a committed ComboBox text and selection change.</summary>
public sealed class ComboBoxValueChangedEventArgs : EventArgs
{
    internal ComboBoxValueChangedEventArgs(string oldText, string newText, int oldSelectedIndex, int newSelectedIndex)
    {
        OldText = oldText;
        NewText = newText;
        OldSelectedIndex = oldSelectedIndex;
        NewSelectedIndex = newSelectedIndex;
    }

    /// <summary>Gets the text before the change.</summary>
    public string OldText { get; }
    /// <summary>Gets the text after the change.</summary>
    public string NewText { get; }
    /// <summary>Gets the selected item index before the change, or -1 when none was selected.</summary>
    public int OldSelectedIndex { get; }
    /// <summary>Gets the selected item index after the change, or -1 when none is selected.</summary>
    public int NewSelectedIndex { get; }
}
