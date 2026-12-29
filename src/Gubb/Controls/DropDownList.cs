using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>An immutable choice displayed by a <see cref="DropDownList"/>.</summary>
public sealed class DropDownOption
{
    /// <summary>Creates an option with a single-line caption and an application-defined value.</summary>
    /// <param name="text">Caption shown in the list. It must be valid, well-formed single-line UTF-16.</param>
    /// <param name="value">Value returned for this option. It must be non-null and well-formed UTF-16.</param>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains a line break or control character, or either string contains malformed UTF-16.</exception>
    public DropDownOption(string text, string value)
    {
        ArgumentNullException.ThrowIfNull(text);
        Gubb.Utf16Text.Validate(text, nameof(text));
        if (text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("An option caption must be single-line and contain no control characters.", nameof(text));
        ArgumentNullException.ThrowIfNull(value);
        Gubb.Utf16Text.Validate(value, nameof(value));
        Text = text;
        Value = value;
    }

    /// <summary>Gets the single-line caption shown to the user.</summary>
    public string Text { get; }
    /// <summary>Gets the application-defined value associated with the option.</summary>
    public string Value { get; }

}

/// <summary>Describes an effective DropDownList selection change.</summary>
public sealed class DropDownListSelectionChangedEventArgs : EventArgs
{
    internal DropDownListSelectionChangedEventArgs(int oldIndex, string? oldValue, int newIndex, string? newValue)
    {
        OldIndex = oldIndex;
        OldValue = oldValue;
        NewIndex = newIndex;
        NewValue = newValue;
    }

    /// <summary>Gets the previous option index, or -1 when nothing was selected.</summary>
    public int OldIndex { get; }
    /// <summary>Gets the previous option value, or null when nothing was selected.</summary>
    public string? OldValue { get; }
    /// <summary>Gets the new option index, or -1 when nothing is selected.</summary>
    public int NewIndex { get; }
    /// <summary>Gets the new option value, or null when nothing is selected.</summary>
    public string? NewValue { get; }
}

/// <summary>A single-selection control that opens a list of <see cref="DropDownOption"/> values.</summary>
/// <remarks>The options are copied into a read-only snapshot. The selected index is -1 when there is no selection.
/// Keyboard type-ahead searches option captions; it does not change the option values.</remarks>
public class DropDownList : Control
{
    internal override string TestingControlKind => "DropDownList";
    internal override bool CanDrawFocusOutline => true;
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.DropDownArrowWidth);
        contribution.Discover(StyleProperties.DropDownTextLeadingInset);
        contribution.Discover(StyleProperties.DropDownTextTrailingReserve);
        contribution.Add(FrameworkStyleDefaults.DropDownArrowWidth);
        contribution.Add(FrameworkStyleDefaults.DropDownTextLeadingInset);
        contribution.Add(FrameworkStyleDefaults.DropDownTextTrailingReserve);
        return false;
    }

    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override UiElement? ResolveLogicalFocusOwner() => this;
    internal override UiElement? ResolveFocusedInputOwner() => _focusedInputOwner;
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() =>
        base.GetFrameworkStateDefaults() is { First: not null } inputFallback
            ? inputFallback : new FrameworkStateDefaults(FrameworkStyleDefaults.DropDownListBackground);
    private ReadOnlyCollection<DropDownOption> _options;
    private object? _itemsBinding;
    private int _selectedIndex;
    private long _selectionRevision;
    private long _optionsRevision;
    private long _operationRevision;
    private bool _isPressed;
    private Action? _interactionCancellation;
    private long _interactionRegistration;
    private EventHandler<DropDownListSelectionChangedEventArgs>? _selectionChanged;
    internal event EventHandler<DropDownListSelectionChangedEventArgs>? OwnerSelectionChanged;
    private readonly UiElement? _focusedInputOwner;
    private bool _pendingCompiledLoad;
    private bool _compiledOptionsSet;
    private CompiledOption[]? _compiledOptions;
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadLastInput;
    private long _typeAheadSerial;
    private PointerPress? _pointerPress;

    private sealed class PointerAdmission(long inputRevision, long focusRevision,
        long interactionGeneration, long attachmentVersion,
        long selectionRevision)
    {
        internal long InputRevision { get; } = inputRevision;
        internal long FocusRevision { get; } = focusRevision;
        internal long InteractionGeneration { get; } = interactionGeneration;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal long SelectionRevision { get; } = selectionRevision;
        internal bool FocusEstablished { get; set; }
        internal long PostFocusInputRevision { get; set; }
        internal long PostFocusRevision { get; set; }
        internal long PostFocusInteractionGeneration { get; set; }
    }
    private sealed class PointerPress(PointerAdmission admission)
    {
        internal PointerAdmission Admission { get; } = admission;
        internal ControlCoordinator.PhysicalPointerCaptureState Capture { get; set; }
        internal long Identity { get; set; }
    }
    private sealed record PointerRelease(PointerPress Press, double X, double Y);

    /// <summary>Creates a list from the supplied options and initial selection.</summary>
    /// <param name="options">Options copied into the control. The collection and its entries must not be null.</param>
    /// <param name="selectedIndex">Initial option index, or -1 for no selection.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> contains a null entry.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="selectedIndex"/> is outside -1 through the last option.</exception>
    public DropDownList(IEnumerable<DropDownOption> options, int selectedIndex = -1)
        : this(options, selectedIndex, pendingCompiledLoad: false) { }

    private DropDownList(IEnumerable<DropDownOption> options, int selectedIndex, bool pendingCompiledLoad)
    {
        ArgumentNullException.ThrowIfNull(options);
        DropDownOption[] copy = options.ToArray();
        if (copy.Any(option => option is null)) throw new ArgumentException("Options cannot contain null.", nameof(options));
        _options = Array.AsReadOnly(copy);
        ValidateIndex(selectedIndex, copy.Length);
        _selectedIndex = selectedIndex;
        _pendingCompiledLoad = pendingCompiledLoad;
        Tag = "select";
        SetEffectiveStyleUntyped(StyleProperties.Color, new EffectiveStyle<RgbaColor>(FrameworkStyleDefaults.Foreground, new StyleSource(StyleOrigin.Framework)));
        SetEffectiveStyleUntyped(StyleProperties.FontSize, new EffectiveStyle<double>(FrameworkFontSizeDeclaration.Value.Value, new StyleSource(StyleOrigin.Framework)));
    }

    internal DropDownList(IEnumerable<DropDownOption> options, int selectedIndex, UiElement focusedInputOwner)
        : this(options, selectedIndex, pendingCompiledLoad: false) =>
        _focusedInputOwner = focusedInputOwner ?? throw new ArgumentNullException(nameof(focusedInputOwner));

    /// <summary>Initialises a derived list for the compiled loader to populate with its option data.</summary>
    /// <param name="construction">Compiled construction context supplied by the UI loader.</param>
    protected DropDownList(Gubb.Compilation.CompiledControlConstruction construction)
        : this(Array.Empty<DropDownOption>(), -1, pendingCompiledLoad: true) { }

    internal static DropDownList CreateForCompiledLoading() => new(Array.Empty<DropDownOption>(), -1, pendingCompiledLoad: true);
    internal bool IsPendingCompiledLoad => _pendingCompiledLoad && !_compiledOptionsSet;

    internal void SetCompiledOptions(string json)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(json);
        if (!IsPendingCompiledLoad) throw new InvalidOperationException("Compiled DropDownList options can only be set once on a pending control.");
        CompiledOption[] records = ParseCompiledOptions(json);
        DropDownOption[] options = records.Select(record => new DropDownOption(CollapseHtmlWhitespace(record.Text),
            record.ValueWasPresent ? record.Value! : CollapseHtmlWhitespace(record.Text))).ToArray();
        int selected = Array.FindIndex(records, record => record.Selected);
        if (selected < 0 && options.Length != 0) selected = 0;
        _compiledOptions = records;
        _compiledOptionsSet = true;
        _pendingCompiledLoad = false;
        _selectedIndex = selected;
        _selectionRevision = 0;
        _options = Array.AsReadOnly(options);
    }

    internal bool StagedMetadataMatches(string json)
    {
        VerifyOwnerThread();
        if (!_compiledOptionsSet || _compiledOptions is null || InternalChildren.Count != 0) return false;
        try
        {
            CompiledOption[] candidate = ParseCompiledOptions(json);
            int expectedSelectedIndex = Array.FindIndex(candidate, record => record.Selected);
            if (expectedSelectedIndex < 0 && candidate.Length != 0) expectedSelectedIndex = 0;
            return candidate.SequenceEqual(_compiledOptions) && _selectedIndex == expectedSelectedIndex;
        }
        catch (InvalidDataException) { return false; }
    }

    private readonly record struct CompiledOption(string Text, string? Value, bool ValueWasPresent, bool Selected);

    internal static bool IsValidCompiledOptions(string json)
    {
        try { _ = ParseCompiledOptions(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    private static CompiledOption[] ParseCompiledOptions(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("DropDownList options must be a JSON array.");
            var records = new List<CompiledOption>();
            int selectedCount = 0;
            foreach (JsonElement entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Each option must be a JSON object.");
                string? text = null; string? value = null; bool valuePresent = false; bool selected = false;
                bool textPresent = false, valueFieldPresent = false, selectedPresent = false;
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in entry.EnumerateObject())
                {
                    if (!names.Add(property.Name)) throw new InvalidDataException("Option metadata cannot contain duplicate fields.");
                    switch (property.Name)
                    {
                        case "text":
                            if (property.Value.ValueKind != JsonValueKind.String) throw new InvalidDataException("Option text must be a string.");
                            text = property.Value.GetString(); textPresent = true; break;
                        case "value":
                            valueFieldPresent = true;
                            valuePresent = property.Value.ValueKind == JsonValueKind.String;
                            if (valuePresent) value = property.Value.GetString()!;
                            else if (property.Value.ValueKind != JsonValueKind.Null) throw new InvalidDataException("Option value must be a string or null.");
                            break;
                        case "selected":
                            if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException("Option selected must be Boolean.");
                            selected = property.Value.GetBoolean(); selectedPresent = true; break;
                        default: throw new InvalidDataException("Option metadata contains an unsupported field.");
                    }
                }
                if (!textPresent || !valueFieldPresent || !selectedPresent || text is null) throw new InvalidDataException("Option metadata is missing a required field.");
                if (!Gubb.Utf16Text.IsWellFormed(text) || value is not null && !Gubb.Utf16Text.IsWellFormed(value)) throw new InvalidDataException("Option metadata contains malformed UTF-16.");
                string optionValue = valuePresent ? value! : CollapseHtmlWhitespace(text);
                _ = new DropDownOption(CollapseHtmlWhitespace(text), optionValue);
                if (selected && ++selectedCount > 1) throw new InvalidDataException("Only one option may be initially selected.");
                records.Add(new CompiledOption(text, value, valuePresent, selected));
            }
            return records.ToArray();
        }
        catch (JsonException error) { throw new InvalidDataException("DropDownList option metadata is invalid JSON.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("DropDownList option metadata contains a value of the wrong kind.", error); }
        catch (ArgumentException error) { throw new InvalidDataException("DropDownList option metadata contains an invalid caption or string.", error); }
    }

    private static string CollapseHtmlWhitespace(string text)
    {
        var output = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char character in text)
        {
            if (character is ' ' or '\t' or '\r' or '\n' or '\f') { pendingSpace = output.Length != 0; continue; }
            if (pendingSpace) output.Append(' ');
            output.Append(character);
            pendingSpace = false;
        }
        return output.ToString();
    }

    /// <summary>Gets the current read-only option snapshot.</summary>
    /// <remarks>The returned snapshot is replaced when <see cref="ReplaceOptions"/> succeeds.</remarks>
    public IReadOnlyList<DropDownOption> Options { get { VerifyOwnerThread(); return _options; } }
    internal long AccessibilityOptionsRevision { get { VerifyOwnerThread(); return _optionsRevision; } }
    /// <summary>Replaces the option snapshot and selects the supplied index.</summary>
    /// <param name="options">Options copied into the replacement snapshot.</param>
    /// <param name="selectedIndex">Selected option index, or -1 for no selection.</param>
    /// <returns><see langword="true"/> if the replacement was applied. If cancelling the current interaction invalidates this request, the method returns <see langword="false"/> without overwriting changes made by the callback.</returns>
    /// <remarks>While an items binding is active, change the bound source to update the options.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> contains a null entry.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="selectedIndex"/> is outside -1 through the last option.</exception>
    /// <exception cref="InvalidOperationException">An items binding currently owns the options.</exception>
    public bool ReplaceOptions(IEnumerable<DropDownOption> options, int selectedIndex)
    {
        VerifyOwnerThread();
        if (_itemsBinding is not null)
            throw new InvalidOperationException("DropDownList options are owned by the active items binding.");
        ArgumentNullException.ThrowIfNull(options);
        DropDownOption[] copy = options.ToArray();
        if (copy.Any(option => option is null)) throw new ArgumentException("Options cannot contain null.", nameof(options));
        VerifyOwnerThread();
        ValidateIndex(selectedIndex, copy.Length);

        return ReplaceOptionsCore(copy, selectedIndex, binding: null, publishItems: null);
    }

    internal void ReserveItemsBinding(object binding)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(binding);
        if (_itemsBinding is not null) throw new InvalidOperationException("A DropDownList can have only one active items binding.");
        _itemsBinding = binding;
    }

    internal bool IsItemsBindingCurrent(object binding)
    {
        VerifyOwnerThread();
        return ReferenceEquals(_itemsBinding, binding);
    }

    internal void ReleaseItemsBinding(object binding)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_itemsBinding, binding)) _itemsBinding = null;
    }

    internal bool ReplaceBoundOptions(object binding, DropDownOption[] options,
        int selectedIndex, Func<(bool Accepted, bool MappingChanged)> publishItems)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(publishItems);
        if (!ReferenceEquals(_itemsBinding, binding)) return false;
        if (options.Any(option => option is null)) throw new ArgumentException("Options cannot contain null.", nameof(options));
        ValidateIndex(selectedIndex, options.Length);
        return ReplaceOptionsCore(options, selectedIndex, binding, publishItems);
    }

    private bool ReplaceOptionsCore(DropDownOption[] copy, int selectedIndex, object? binding,
        Func<(bool Accepted, bool MappingChanged)>? publishItems)
    {
        if (_itemsBinding is not null && !ReferenceEquals(_itemsBinding, binding))
            throw new InvalidOperationException("DropDownList options are owned by the active items binding.");

        ReadOnlyCollection<DropDownOption> oldOptions = _options;
        int oldIndex = _selectedIndex;
        string? oldValue = oldIndex < 0 ? null : oldOptions[oldIndex].Value;
        long attachment = AttachmentVersion;
        bool attachedBeforeCancellation = IsAttached;
        long operation = unchecked(++_operationRevision);
        ResetTypeAhead();
        Action? cancel = _interactionCancellation;
        _interactionCancellation = null;
        cancel?.Invoke();
        if (IsDisposed || operation != _operationRevision || attachment != AttachmentVersion ||
            IsAttached != attachedBeforeCancellation || _interactionCancellation is not null || HasDetachingNodeInSubtree() ||
            !ReferenceEquals(oldOptions, _options) || oldIndex != _selectedIndex ||
            !string.Equals(oldValue, _selectedIndex < 0 ? null : _options[_selectedIndex].Value, StringComparison.Ordinal))
            return false;
        if (!ReferenceEquals(_itemsBinding, binding)) return false;

        string? newValue = selectedIndex < 0 ? null : copy[selectedIndex].Value;
        bool tupleChanged = oldIndex != selectedIndex || !string.Equals(oldValue, newValue, StringComparison.Ordinal);
        bool itemMappingChanged = false;
        if (publishItems is not null)
        {
            var publication = publishItems();
            if (!publication.Accepted) return false;
            itemMappingChanged = publication.MappingChanged;
        }
        _options = Array.AsReadOnly(copy);
        unchecked { _optionsRevision++; }
        _selectedIndex = selectedIndex;
        unchecked { _selectionRevision++; }
        if (tupleChanged)
        {
            var args = new DropDownListSelectionChangedEventArgs(oldIndex, oldValue, selectedIndex, newValue);
            EventHandler<DropDownListSelectionChangedEventArgs>? handler = _selectionChanged;
            EventHandler<DropDownListSelectionChangedEventArgs>? ownerHandler = OwnerSelectionChanged;
            PublishSelection(args, handler, ownerHandler);
        }
        else
        {
            EventHandler<DropDownListSelectionChangedEventArgs>? ownerHandler = OwnerSelectionChanged;
            if (itemMappingChanged)
            {
                var args = new DropDownListSelectionChangedEventArgs(oldIndex, oldValue, selectedIndex, newValue);
                PublishSelection(args, handler: null, ownerHandler: ownerHandler, publishPublic: false);
            }
            else NotifyChanged(UiChangeKind.State | UiChangeKind.Layout);
        }
        return true;
    }
    /// <summary>Gets or sets the selected option index; -1 means no option is selected.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned index is outside -1 through the last option.</exception>
    public int SelectedIndex
    {
        get { VerifyOwnerThread(); return _selectedIndex; }
        set
        {
            VerifyOwnerThread();
            ValidateIndex(value, _options.Count);
            if (_selectedIndex == value) return;
            _ = SetSelectedIndex(value);
        }
    }
    /// <summary>Gets the selected option's value, or null when no option is selected.</summary>
    public string? SelectedValue
    {
        get { VerifyOwnerThread(); return _selectedIndex < 0 ? null : _options[_selectedIndex].Value; }
    }
    /// <summary>Occurs when the selected index or its value changes.</summary>
    /// <remarks>Changing options without changing either selected index or selected value does not raise this event.</remarks>
    public event EventHandler<DropDownListSelectionChangedEventArgs> SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the new selection is published.</summary>
    /// <param name="args">The previous and new indices and values.</param>
    protected virtual void OnSelectionChanged(DropDownListSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    internal long SelectionRevision { get { VerifyOwnerThread(); return _selectionRevision; } }
    internal override long PopupOpenRevision => _selectionRevision;
    internal override bool IsLogicalFocusOwnerEnabled(bool isCurrentRootMember) =>
        isCurrentRootMember && !IsDisposed && IsEnabled;
    internal override bool OwnsPopupKeyboardTarget(Control focused) => ReferenceEquals(focused, this);
    internal override bool HandleClosedPopupKey(Control focused, ControlCoordinator coordinator, PopupKey key,
        bool repeat, bool shift, bool control, bool alt, bool super, out bool activationRequested)
    {
        activationRequested = false;
        if (!OwnsPopupKeyboardTarget(focused) || shift || control || alt || super) return false;
        if (key is PopupKey.Space or PopupKey.Enter)
        {
            if (repeat)
            {
                bool Current() => coordinator.IsKeyboardFocusedForOwner &&
                    ReferenceEquals(coordinator.FocusedControlForOwner, focused) &&
                    coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) &&
                    OwnsPopupKeyboardTarget(focused);
                coordinator.EnsureCurrentForOwner();
                if (!Current()) return false;
                activationRequested = true;
                return true;
            }
            bool handled = TryCreatePopupOpenRequest(focused, coordinator, out PopupOpenRequest? request);
            if (!handled) return false;
            if (request is not null) coordinator.QueueKeyboardPopupRequest(request);
            activationRequested = true;
            return true;
        }
        if (!repeat && key is (PopupKey.Down or PopupKey.Up))
        {
            bool Current() => coordinator.IsKeyboardFocusedForOwner &&
                ReferenceEquals(coordinator.FocusedControlForOwner, focused) &&
                coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) &&
                OwnsPopupKeyboardTarget(focused);
            if (!Current()) return false;
            ResetOwnedTypeAhead();
            coordinator.EnsureCurrentForOwner();
            if (!Current() || !coordinator.InputOwnerIsNone) return false;
            MoveSelection(forward: key == PopupKey.Down);
            return true;
        }
        return false;
    }
    internal override bool TryCreatePopupOpenRequest(Control focused, ControlCoordinator coordinator,
        out PopupOpenRequest? request)
    {
        request = null;
        if (!OwnsPopupKeyboardTarget(focused)) return false;
        bool Current() => coordinator.IsKeyboardFocusedForOwner &&
            ReferenceEquals(coordinator.FocusedControlForOwner, focused) &&
            coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) &&
            OwnsPopupKeyboardTarget(focused);
        coordinator.EnsureCurrentForOwner();
        if (!Current()) return false;
        ResetOwnedTypeAhead();
        coordinator.EnsureCurrentForOwner();
        if (!Current()) return false;
        if (!coordinator.InputOwnerIsNone || coordinator.SemanticInvocationIsActive) return true;
        return TryCreateDropDownActivationRequest(focused, coordinator, repeat: false,
            coordinator.KeyboardFocusRevision, coordinator.InteractionGeneration, out request);
    }
    internal override bool RequiresPreRefreshClosedTypeAhead => true;
    internal override bool IsCurrentPopupOpenRequest(PopupOpenRequest request) =>
        ReferenceEquals(request.Owner, this) && ReferenceEquals(request.FocusTarget, this) &&
        request.OwnerRevision == _selectionRevision && _interactionCancellation is not null;
    internal override IPopupSession CreatePopupSession(PopupOpenRequest request,
        PlainTextPreparer? prepareText, TextContentMeasurer? measureText, Action changed) =>
        new DropDownListSession(request, prepareText, measureText, changed);
    internal override bool SupportsDropDownTypeAhead => true;
    internal override bool IsDropDownPointerPressActive => IsPressed;
    internal override int DropDownChoiceCount => _options.Count;
    internal override string GetDropDownChoiceCaption(int index) => _options[index].Text;
    internal override int DropDownSelectedIndex => _selectedIndex;
    internal override bool TryCommitDropDownSelection(int index, long expectedRevision, long expectedAttachment,
        Func<bool> disableRevisionCurrent) => TryCommitSelection(index, expectedRevision, expectedAttachment, disableRevisionCurrent);
    internal override IDisposable RegisterPopupOpenCancellation(Action cancel) => RegisterInteractionCancellation(cancel);
    private bool TryCreateDropDownActivationRequest(Control focused, ControlCoordinator coordinator,
        bool repeat, long focusRevision, long interactionGeneration, out PopupOpenRequest? request)
    {
        request = null;
        if (!OwnsPopupKeyboardTarget(focused)) return false;
        if (repeat || !coordinator.TryGetPopupOwnerPlacement(this, out LogicalBounds bounds, out LogicalBounds clip)) return true;
        long attachment = AttachmentVersion, selectionRevision = _selectionRevision;
        PopupOpenRequest candidate = new(this, this, coordinator, PopupInvocation.Keyboard, bounds, clip, focusRevision);
        bool transferred = false;
        try
        {
            if (candidate.AttachmentVersion == attachment && candidate.OwnerRevision == selectionRevision &&
                coordinator.KeyboardFocusRevision == focusRevision && coordinator.InteractionGeneration == interactionGeneration &&
                candidate.IsAnchorCurrent())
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
    internal override UiElement? ResolvePublicHitOwner(Control hit) => ReferenceEquals(hit, this) ? this : null;
    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (!ReferenceEquals(target, this) || !double.IsFinite(x) || !double.IsFinite(y) || IsDisposed ||
            !IsAttached || !IsEnabled || _pointerPress is not null) return null;
        return new PointerAdmission(root.InputRevision, root.KeyboardFocusRevision,
            root.InteractionGeneration, AttachmentVersion, _selectionRevision);
    }
    internal override bool TryGetOwnedPointerOperationFocusTarget(Control target, object admission,
        ControlCoordinator root, out Control? focusTarget)
    {
        focusTarget = null;
        if (admission is not PointerAdmission captured || !ReferenceEquals(target, this) ||
            !IsCurrentAdmission(captured, root)) return false;
        focusTarget = this;
        return true;
    }
    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is PointerAdmission captured && ReferenceEquals(target, this) &&
        IsCurrentAdmission(captured, root);
    internal override bool IsOwnedPointerOperationAdmissionCurrentAfterFocus(Control target, object admission,
        ControlCoordinator root)
    {
        if (admission is not PointerAdmission captured || !ReferenceEquals(target, this) ||
            !IsCurrentTargetState(captured) || root.HasInputOwner ||
            !root.IsCurrentKeyboardTargetForOwner(this, captured.AttachmentVersion)) return false;
        captured.PostFocusInputRevision = root.InputRevision;
        captured.PostFocusRevision = root.KeyboardFocusRevision;
        captured.PostFocusInteractionGeneration = root.InteractionGeneration;
        captured.FocusEstablished = true;
        return IsCurrentAdmission(captured, root);
    }
    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (admission is not PointerAdmission captured || !ReferenceEquals(target, this) ||
            _pointerPress is not null || !IsCurrentAdmission(captured, root)) return false;
        PointerPress press = new(captured);
        _pointerPress = press;
        token = press;
        return ReferenceEquals(_pointerPress, press) && IsCurrentPrivatePress(press);
    }
    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, ControlCoordinator root)
    {
        if (admission is not PointerAdmission captured || token is not PointerPress press ||
            !ReferenceEquals(press.Admission, captured) || !ReferenceEquals(_pointerPress, press) ||
            !root.IsCurrentPhysicalPointerCapture(this, token, this, physicalCapture)) return false;
        press.Capture = physicalCapture;
        press.Identity = physicalCapture.InteractionGeneration;
        bool Current() => IsCurrentPointerPress(press, root);
        if (!root.SetActivePathGuarded(this, Current)) return false;
        SetPressed(true);
        return Current();
    }
    internal override void AbandonOwnedPointerOperationBegin(object admission, object token, ControlCoordinator root)
    {
        if (token is PointerPress press && ReferenceEquals(_pointerPress, press)) RetirePointerPress(press);
    }
    internal override bool OwnsPointerOperationToken(object token) =>
        token is PointerPress press && ReferenceEquals(_pointerPress, press);
    internal override bool OwnsPointerOperationLifecycleToken(object token) => OwnsPointerOperationToken(token);
    internal override bool CancelPointerOperationDuringPreparation(object token) => OwnsPointerOperationToken(token);
    internal override bool CancelPointerOperationForCompetingInput(object token) => OwnsPointerOperationToken(token);
    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => token is PointerPress press && IsCurrentPointerPress(press, root);
    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root) =>
        token is PointerPress press && IsCurrentPointerPress(press, root) &&
        root.SetActivePathGuarded(this, () => IsCurrentPointerPress(press, root));
    internal override bool LeaveOwnedPointerOperation(object token, ControlCoordinator root)
    {
        if (token is not PointerPress press || !IsCurrentPointerPress(press, root)) return false;
        root.SetPointer(double.NegativeInfinity, double.NegativeInfinity);
        bool Current() => IsCurrentPointerPress(press, root);
        if (!root.SetHoverAtGuarded(double.NegativeInfinity, double.NegativeInfinity, Current)) return false;
        if (_isPressed) SetPressed(false);
        return Current();
    }
    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is not PointerPress press || !IsCurrentPointerPress(press, root) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, this, press.Capture,
                out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return false;
        press.Capture = nextCapture;
        bool Current() => IsCurrentPointerPress(press, root);
        try { root.EnsureCurrentForOwner(); }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return false; }
        if (!Current()) return false;
        root.SetPointer(x, y);
        if (!root.SetHoverAtGuarded(x, y, Current)) return false;
        try { root.EnsureCurrentForOwner(); }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return false; }
        if (!Current()) return false;
        SetPressed(root.IsPlacementHitForOwner(this, x, y) && IsEnabled);
        return Current();
    }
    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not PointerPress press || !IsCurrentPointerPress(press, root)) return false;
        reservation = new PointerRelease(press, x, y);
        return true;
    }
    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (token is not PointerPress press || reservation is not PointerRelease release ||
            !ReferenceEquals(release.Press, press) || !ReferenceEquals(_pointerPress, press)) return true;
        PopupOpenRequest? request = null;
        bool transferred = false;
        bool physicalRetired = false;
        ControlCoordinator.MenuInputState retiredState = default;
        try
        {
            if (!IsCurrentPointerPress(press, root) ||
                !root.TryAdvancePhysicalPointerCaptureInputRevision(this, press, this, press.Capture,
                    out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return true;
            press.Capture = nextCapture;
            bool Current() => IsCurrentPointerPress(press, root);
            root.SetPointer(release.X, release.Y);
            if (!root.SetHoverAtGuarded(release.X, release.Y, Current)) return true;
            try { root.EnsureCurrentForOwner(); }
            catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return true; }
            if (!Current()) return true;

            if (root.IsPlacementHitForOwner(this, release.X, release.Y) &&
                root.IsCurrentKeyboardTargetForOwner(this, press.Admission.AttachmentVersion) &&
                root.TryGetPopupOwnerPlacement(this, out LogicalBounds anchor, out LogicalBounds clip) && Current())
            {
                PopupOpenRequest candidate = new(this, this, root, PopupInvocation.Pointer, anchor, clip,
                    press.Capture.FocusRevision);
                request = candidate;
                if (candidate.OwnerRevision != press.Admission.SelectionRevision ||
                    !candidate.IsAnchorCurrent() || !root.IsPopupRequestCurrent(candidate) || !Current())
                {
                    request = null;
                    try { candidate.Cancel(); }
                    finally { candidate.Dispose(); }
                }
            }

            if (!root.TryRetirePhysicalPointerCapture(this, press, this, press.Capture, out retiredState)) return true;
            physicalRetired = true;
            RetirePointerPress(press);
            bool CleanupCurrent() => physicalRetired &&
                root.IsRetiredPhysicalPointerGrantCurrent(press.Capture, retiredState) &&
                _pointerPress is null && !IsDisposed && IsAttached &&
                AttachmentVersion == press.Admission.AttachmentVersion;
            if (CleanupCurrent() && root.SetActivePathGuarded(null, CleanupCurrent))
                _ = root.ReleaseRetiredContentPointerCapture(retiredState);

            ControlCoordinator.MenuInputState afterCleanup = root.CaptureMenuInputState();
            bool PressClearCurrent() => _pointerPress is null && !IsDisposed && IsAttached &&
                AttachmentVersion == press.Admission.AttachmentVersion &&
                afterCleanup.InputOwnerValue == (int)ControlCoordinator.InputOwner.None &&
                afterCleanup.ActiveControl is null && afterCleanup.ActiveAttachment == 0;
            if (PressClearCurrent() && !HasDetachingNodeInSubtree() && _isPressed) SetPressed(false);
            bool PublishCurrent() => physicalRetired && root.IsRetiredPhysicalPointerGrantCurrent(
                press.Capture, retiredState) && _pointerPress is null && !IsDisposed && IsAttached &&
                AttachmentVersion == press.Admission.AttachmentVersion && _selectionRevision == press.Admission.SelectionRevision;
            if (request is not null && PublishCurrent() && root.IsPopupRequestCurrent(request) &&
                PublishCurrent() && !request.IsCancelled)
                root.QueueValidatedPopupRequest(request, ref transferred);
            return true;
        }
        finally
        {
            try
            {
                if (!physicalRetired && ReferenceEquals(_pointerPress, press))
                    CancelOwnedPointerOperation(press, root, reconciliation: true);
            }
            finally
            {
                if (request is not null && !transferred)
                {
                    try { request.Cancel(); }
                    finally { request.Dispose(); }
                }
            }
        }
    }
    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root, bool reconciliation)
    {
        if (token is not PointerPress press || !ReferenceEquals(_pointerPress, press)) return false;
        RetirePointerPress(press);
        ControlCoordinator.MenuInputState retiredState = root.CancelPhysicalPointerCapture(this, press, this,
            press.Admission.AttachmentVersion, press.Capture.PressSequence);
        bool CleanupCurrent() => root.IsMenuInputStateCurrent(retiredState) &&
            retiredState.InputOwnerValue == (int)ControlCoordinator.InputOwner.None &&
            retiredState.ActiveControl is null && retiredState.ActiveAttachment == 0 && _pointerPress is null &&
            !IsDisposed && IsAttached && AttachmentVersion == press.Admission.AttachmentVersion;
        if (CleanupCurrent()) root.SetActivePathGuarded(null, CleanupCurrent);
        ControlCoordinator.MenuInputState afterCleanup = root.CaptureMenuInputState();
        bool PressClearCurrent() => _pointerPress is null && !IsDisposed && IsAttached &&
            AttachmentVersion == press.Admission.AttachmentVersion &&
            afterCleanup.InputOwnerValue == (int)ControlCoordinator.InputOwner.None &&
            afterCleanup.ActiveControl is null && afterCleanup.ActiveAttachment == 0;
        if (PressClearCurrent() && !HasDetachingNodeInSubtree() && _isPressed) SetPressed(false);
        return true;
    }
    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root) =>
        token is PointerPress press && IsCurrentPointerPress(press, root) &&
        (!afterLayout || root.IsPointerOperationTargetVisibleInCandidate(this));
    private bool IsCurrentAdmission(PointerAdmission admission, ControlCoordinator root) =>
        IsCurrentTargetState(admission) && !root.HasInputOwner &&
        root.InputRevision == (admission.FocusEstablished ? admission.PostFocusInputRevision : admission.InputRevision) &&
        root.KeyboardFocusRevision == (admission.FocusEstablished ? admission.PostFocusRevision : admission.FocusRevision) &&
        root.InteractionGeneration == (admission.FocusEstablished
            ? admission.PostFocusInteractionGeneration : admission.InteractionGeneration) &&
        (!admission.FocusEstablished || root.IsCurrentKeyboardTargetForOwner(this, admission.AttachmentVersion));
    private bool IsCurrentTargetState(PointerAdmission admission) =>
        !IsDisposed && IsAttached && !HasDetachingNodeInSubtree() && IsEnabled &&
        AttachmentVersion == admission.AttachmentVersion && _selectionRevision == admission.SelectionRevision;
    private bool IsCurrentPrivatePress(PointerPress press) => ReferenceEquals(_pointerPress, press) &&
        !IsDisposed && IsAttached && !HasDetachingNodeInSubtree() && IsEnabled &&
        AttachmentVersion == press.Admission.AttachmentVersion && _selectionRevision == press.Admission.SelectionRevision;
    private bool IsCurrentPointerPress(PointerPress press, ControlCoordinator root) =>
        IsCurrentPrivatePress(press) && press.Identity != 0 &&
        root.IsCurrentPhysicalPointerCapture(this, press, this, press.Capture) &&
        root.IsCurrentKeyboardTargetForOwner(this, press.Admission.AttachmentVersion);
    internal override bool IsTypeAheadFocusCandidate(Control focused, bool rootEligible) =>
        ReferenceEquals(focused, this) && rootEligible && !_isPressed && !HasOpenInteraction;
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = ReferenceEquals(part, this) && IsEnabledForSelector;
        return ReferenceEquals(part, this);
    }
    internal override void RouteClosedTypeAheadText(Control focused, string text, Func<bool> refreshRoot, Func<bool> rootCurrent)
    {
        if (!ReferenceEquals(focused, this) || text.Length == 0) return;
        ReadOnlyCollection<DropDownOption> options = _options;
        long attachment = AttachmentVersion, selectionRevision = _selectionRevision;
        int selectedIndex = _selectedIndex;
        var attempt = PrepareTypeAhead(text);
        long prefixSerial = attempt.Serial;
        if (!refreshRoot()) return;
        bool Current() => rootCurrent() && !IsDisposed && IsAttached && AttachmentVersion == attachment &&
            ReferenceEquals(_options, options) && _selectionRevision == selectionRevision && _selectedIndex == selectedIndex &&
            _typeAheadSerial == prefixSerial;
        if (!Current() || attempt.Match < 0 || attempt.Match == selectedIndex) return;
        _ = TryCommitTypeAheadSelection(attempt.Match, selectionRevision, attachment, Current);
    }
    internal override void ResetOwnedTypeAhead() => ResetTypeAhead();
    private void RetirePointerPress(PointerPress? expected)
    {
        if (expected is not null && ReferenceEquals(_pointerPress, expected))
            _pointerPress = null;
    }
    internal bool HasOpenInteraction => _interactionCancellation is not null;

    internal void MoveSelection(bool forward)
    {
        if (_options.Count == 0) return;
        int next = _selectedIndex < 0 ? 0 : Math.Clamp(_selectedIndex + (forward ? 1 : -1), 0, _options.Count - 1);
        if (next >= 0) SelectedIndex = next;
    }
    internal long TypeAheadSerial => _typeAheadSerial;
    internal void ResetTypeAhead()
    {
        _typeAheadPrefix = string.Empty;
        _typeAheadLastInput = 0;
        unchecked { _typeAheadSerial++; }
    }
    internal (long Serial, int Match) PrepareTypeAhead(string text)
    {
        string prefix = _typeAheadPrefix;
        long now = Stopwatch.GetTimestamp();
        if (_typeAheadLastInput == 0 || Stopwatch.GetElapsedTime(_typeAheadLastInput, now) >= TimeSpan.FromSeconds(1)) prefix = string.Empty;
        if (!Gubb.Utf16Text.IsWellFormed(text) || text.Length > 128 || text.Contains(' ') ||
            text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
        { ResetTypeAhead(); return (_typeAheadSerial, -1); }
        string next = prefix.Length + text.Length <= 128 ? prefix + text : text;
        if (StringInfo.ParseCombiningCharacters(prefix).Length == 1 && StringInfo.ParseCombiningCharacters(text).Length == 1 &&
            string.Equals(prefix, text, StringComparison.OrdinalIgnoreCase)) next = text;
        int match = -1;
        if (_options.Count != 0)
        {
            int start = _selectedIndex < 0 ? 0 : (_selectedIndex + 1) % _options.Count;
            for (int offset = 0; offset < _options.Count; offset++)
            {
                int index = (start + offset) % _options.Count;
                if (_options[index].Text.StartsWith(next, StringComparison.OrdinalIgnoreCase)) { match = index; break; }
            }
        }
        _typeAheadPrefix = next;
        _typeAheadLastInput = now;
        unchecked { _typeAheadSerial++; }
        return (_typeAheadSerial, match);
    }
    internal bool IsPressed { get { VerifyOwnerThread(); return _isPressed; } }
    internal void SetPressed(bool value)
    {
        VerifyOwnerThread();
        if (_isPressed == value) return;
        _isPressed = value;
        NotifyChanged(UiChangeKind.Paint);
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) CancelInteraction();
    }

    internal IDisposable RegisterInteractionCancellation(Action cancel)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(cancel);
        CancelInteraction();
        if (_interactionCancellation is not null)
            throw new InvalidOperationException("A DropDownList interaction cancellation is already registered.");
        long registration = unchecked(++_interactionRegistration);
        _interactionCancellation = cancel;
        return new CancellationLease(this, registration);
    }

    internal bool TryCommitSelection(int index, long expectedSelectionRevision, long expectedAttachmentVersion,
        Func<bool> disableRevisionCurrent)
        => TryCommitSelection(index, expectedSelectionRevision, expectedAttachmentVersion, disableRevisionCurrent, preserveInitialTypeAhead: false);

    internal bool TryCommitTypeAheadSelection(int index, long expectedSelectionRevision, long expectedAttachmentVersion,
        Func<bool> disableRevisionCurrent) =>
        TryCommitSelection(index, expectedSelectionRevision, expectedAttachmentVersion, disableRevisionCurrent, preserveInitialTypeAhead: true);

    private bool TryCommitSelection(int index, long expectedSelectionRevision, long expectedAttachmentVersion,
        Func<bool> disableRevisionCurrent, bool preserveInitialTypeAhead)
    {
        VerifyOwnerThread();
        ValidateIndex(index, _options.Count);
        ArgumentNullException.ThrowIfNull(disableRevisionCurrent);
        if (IsDisposed || !IsAttached || AttachmentVersion != expectedAttachmentVersion || _selectionRevision != expectedSelectionRevision) return false;
        return SetSelectedIndex(index, disableRevisionCurrent, preserveInitialTypeAhead);
    }

    private bool SetSelectedIndex(int value, Func<bool>? disableRevisionCurrent = null, bool preserveInitialTypeAhead = false)
    {
        long operation = unchecked(++_operationRevision);
        bool attachedBeforeCancellation = IsAttached;
        long attachmentBeforeCancellation = AttachmentVersion;
        CancelInteraction(resetTypeAhead: !preserveInitialTypeAhead);
        if (IsDisposed || operation != _operationRevision || IsAttached != attachedBeforeCancellation ||
            AttachmentVersion != attachmentBeforeCancellation || HasDetachingNodeInSubtree() ||
            disableRevisionCurrent?.Invoke() == false) return false;
        if (_selectedIndex == value) return true;
        int oldIndex = _selectedIndex;
        string? oldValue = oldIndex < 0 ? null : _options[oldIndex].Value;
        string? newValue = value < 0 ? null : _options[value].Value;
        _selectedIndex = value;
        unchecked { _selectionRevision++; }
        var args = new DropDownListSelectionChangedEventArgs(oldIndex, oldValue, value, newValue);
        EventHandler<DropDownListSelectionChangedEventArgs>? handler = _selectionChanged;
        EventHandler<DropDownListSelectionChangedEventArgs>? ownerHandler = OwnerSelectionChanged;
        PublishSelection(args, handler, ownerHandler);
        return true;
    }

    private void PublishSelection(DropDownListSelectionChangedEventArgs args,
        EventHandler<DropDownListSelectionChangedEventArgs>? handler,
        EventHandler<DropDownListSelectionChangedEventArgs>? ownerHandler, bool publishPublic = true)
    {
        Exception? invalidationError = null;
        try { NotifyChanged(UiChangeKind.State | UiChangeKind.Layout); }
        catch (Exception error) { invalidationError = error; }
        Exception? handlerError = null;
        try
        {
            ownerHandler?.Invoke(this, args);
            if (publishPublic) DispatchEvent(args, OnSelectionChanged, () => handler?.Invoke(this, args));
        }
        catch (Exception error) { handlerError = error; }
        if (invalidationError is not null && handlerError is not null)
            throw new AggregateException("Selection invalidation and notification both failed.", invalidationError, handlerError);
        if (invalidationError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(invalidationError).Throw();
        if (handlerError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(handlerError).Throw();
    }

    private void CancelInteraction(bool resetTypeAhead = true)
    {
        if (resetTypeAhead) ResetTypeAhead();
        Action? cancel = _interactionCancellation;
        _interactionCancellation = null;
        if (cancel is null) return;
        cancel();
    }

    private void Unregister(long registration)
    {
        VerifyOwnerThread();
        if (_interactionRegistration == registration) _interactionCancellation = null;
    }

    internal override void OnDetaching()
    {
        PointerPress? pointerPress = _pointerPress;
        Exception? cancellationError = null;
        try { CancelInteraction(); }
        catch (Exception error) { cancellationError = error; }
        finally
        {
            RetirePointerPress(pointerPress);
            _isPressed = false;
        }
        try { base.OnDetaching(); }
        catch (Exception error)
        {
            if (cancellationError is not null) throw new AggregateException("DropDownList detachment and cancellation both failed.", cancellationError, error);
            throw;
        }
        if (cancellationError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancellationError).Throw();
    }

    internal override void ReleaseOwnedResources()
    {
        PointerPress? pointerPress = _pointerPress;
        try { CancelInteraction(); }
        finally
        {
            RetirePointerPress(pointerPress);
            _isPressed = false;
            OwnerSelectionChanged = null;
            _selectionChanged = null;
            base.ReleaseOwnedResources();
        }
    }

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode is WhiteSpaceMode.Normal or WhiteSpaceMode.NoWrap;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double font = EffectiveFontSize;
        TextSpacing spacing = GetEffectiveTextSpacing(font);
        double reserve = (TryGetEffectiveStyle(StyleProperties.DropDownArrowWidth, out EffectiveStyle<double> arrow)
            ? arrow.Value : FrameworkStyleDefaults.DropDownArrowWidthValue) +
            (TryGetEffectiveStyle(StyleProperties.DropDownTextLeadingInset, out EffectiveStyle<double> leading)
                ? leading.Value : FrameworkStyleDefaults.DropDownTextLeadingInsetValue) +
            (TryGetEffectiveStyle(StyleProperties.DropDownTextTrailingReserve, out EffectiveStyle<double> trailing)
                ? trailing.Value : FrameworkStyleDefaults.DropDownTextTrailingReserveValue);
        double min = 0, max = 0, height = Math.Ceiling(font * 1.5 + 12);
        if (_selectedIndex >= 0 && context.MeasureText is { } measure)
        {
            TextContentMetrics metrics = measure(_options[_selectedIndex].Text, ActiveFontFamily, font, wrap: false, ActiveFontWeight,
                spacing: spacing);
            min = metrics.MinContentWidth;
            max = metrics.MaxContentWidth;
            height = Math.Max(height, metrics.LineHeight + 12);
        }
        return new ContentMeasurement(min + reserve, max + reserve, Math.Max(24, height));
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        double font = EffectiveFontSize;
        TextSpacing spacing = GetEffectiveTextSpacing(font);
        string? family = ActiveFontFamily;
        FontWeight weight = ActiveFontWeight;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg)
            ? bg.Value : GetUnresolvedFrameworkBackground();
        if (context.SeparateBlockDecoration) background = null;
        CapturedBoxDecoration? directBorder = null;
        if (!context.SeparateBlockDecoration)
        {
            CapturedBoxDecoration? decoration = DrawingStyleCapture.CaptureBoxDecoration(this);
            BorderRadii radii = decoration?.Radii ?? DrawingStyleCapture.GetBorderRadii(this);
            bool hasBorderGeometry = HasResolvedBorderGeometry(this);
            if (hasBorderGeometry)
            {
                if (decoration is { } border)
                {
                    CapturedBoxDecoration direct = border with { Background = null, BackgroundImage = null, Shadow = null };
                    directBorder = direct.Left.Width > 0 || direct.Right.Width > 0 || direct.Top.Width > 0 || direct.Bottom.Width > 0
                        ? direct : null;
                }
            }
            else
            {
                directBorder = new CapturedBoxDecoration(null,
                    new(1, EffectiveBorderColour(LayoutProperties.BorderLeftColor, foreground)),
                    new(1, EffectiveBorderColour(LayoutProperties.BorderRightColor, foreground)),
                    new(1, EffectiveBorderColour(LayoutProperties.BorderTopColor, foreground)),
                    new(1, EffectiveBorderColour(LayoutProperties.BorderBottomColor, foreground)), radii);
            }
            if (IsFocused && TryGetEffectiveStyle(StyleProperties.Outline, out EffectiveStyle<OutlineStyle?> outline))
            {
                if (outline.Value is { Width: > 0 } focus)
                {
                    RgbaColor focusColour = focus.Colour ?? foreground;
                    directBorder = new CapturedBoxDecoration(null,
                        new(focus.Width, focusColour), new(focus.Width, focusColour),
                        new(focus.Width, focusColour), new(focus.Width, focusColour), radii);
                }
                else if (IsFocusVisible && outline.Value is null && outline.Source.Origin == StyleOrigin.Initial)
                {
                    RgbaColor focusColour = FrameworkStyleDefaults.FocusMarkColorFor(this);
                    directBorder = new CapturedBoxDecoration(null,
                        new(1, focusColour), new(1, focusColour), new(1, focusColour), new(1, focusColour), radii);
                }
            }
            else if (IsFocusVisible)
            {
                RgbaColor focusColour = FrameworkStyleDefaults.FocusMarkColorFor(this);
                directBorder = new CapturedBoxDecoration(null,
                    new(1, focusColour), new(1, focusColour), new(1, focusColour), new(1, focusColour), radii);
            }
        }
        return new DropDownListDrawing(_selectedIndex < 0 ? string.Empty : _options[_selectedIndex].Text,
            family, font, foreground, background, _isPressed, weight, directBorder,
            ArrowWidth: TryGetEffectiveStyle(StyleProperties.DropDownArrowWidth, out EffectiveStyle<double> arrowWidth) ? arrowWidth.Value : FrameworkStyleDefaults.DropDownArrowWidthValue,
            TextLeadingInset: TryGetEffectiveStyle(StyleProperties.DropDownTextLeadingInset, out EffectiveStyle<double> leadingInset) ? leadingInset.Value : FrameworkStyleDefaults.DropDownTextLeadingInsetValue,
            TextTrailingReserve: TryGetEffectiveStyle(StyleProperties.DropDownTextTrailingReserve, out EffectiveStyle<double> trailingReserve) ? trailingReserve.Value : FrameworkStyleDefaults.DropDownTextTrailingReserveValue,
            Spacing: spacing);
    }

    private RgbaColor EffectiveBorderColour(StyleProperty<RgbaColor?> property, RgbaColor foreground) =>
        TryGetEffectiveStyle(property, out EffectiveStyle<RgbaColor?> colour) ? colour.Value ?? foreground : foreground;

    private static bool HasResolvedBorderGeometry(UiElement element)
    {
        static bool HasDeclaration<T>(UiElement target, StyleProperty<T> property) =>
            target.TryGetEffectiveStyle(property, out EffectiveStyle<T> value) && value.Source.Origin != StyleOrigin.Initial;

        return HasDeclaration(element, LayoutProperties.BorderLeftWidth) ||
            HasDeclaration(element, LayoutProperties.BorderRightWidth) ||
            HasDeclaration(element, LayoutProperties.BorderTopWidth) ||
            HasDeclaration(element, LayoutProperties.BorderBottomWidth) ||
            HasDeclaration(element, LayoutProperties.BorderLeftStyle) ||
            HasDeclaration(element, LayoutProperties.BorderRightStyle) ||
            HasDeclaration(element, LayoutProperties.BorderTopStyle) ||
            HasDeclaration(element, LayoutProperties.BorderBottomStyle);
    }

    private string? ActiveFontFamily => TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null;
    private FontWeight ActiveFontWeight => TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;
    private double EffectiveFontSize => TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> size)
        ? size.Value : FrameworkFontSizeDeclaration.Value.Value;

    private static void ValidateIndex(int index, int count)
    {
        if (index < -1 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
    }

    private sealed class CancellationLease(DropDownList owner, long registration) : IDisposable
    {
        private DropDownList? _owner = owner;
        public void Dispose()
        {
            DropDownList? owner = Interlocked.Exchange(ref _owner, null);
            if (owner is not null && !owner.IsDisposed) owner.Unregister(registration);
        }
    }
}
