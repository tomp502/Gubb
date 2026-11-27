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
    public DropDownOption(string text, string value)
    {
        ArgumentNullException.ThrowIfNull(text);
        ValidateUtf16(text, nameof(text));
        if (text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("An option caption must be single-line and contain no control characters.", nameof(text));
        ArgumentNullException.ThrowIfNull(value);
        ValidateUtf16(value, nameof(value));
        Text = text;
        Value = value;
    }

    public string Text { get; }
    public string Value { get; }

    internal static void ValidateUtf16(string value, string parameterName)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i]))
                    throw new ArgumentException("The string must contain well-formed UTF-16.", parameterName);
            }
            else if (char.IsLowSurrogate(value[i]))
                throw new ArgumentException("The string must contain well-formed UTF-16.", parameterName);
        }
    }
}

public sealed class DropDownListSelectionChangedEventArgs : EventArgs
{
    internal DropDownListSelectionChangedEventArgs(int oldIndex, string? oldValue, int newIndex, string? newValue)
    {
        OldIndex = oldIndex;
        OldValue = oldValue;
        NewIndex = newIndex;
        NewValue = newValue;
    }

    public int OldIndex { get; }
    public string? OldValue { get; }
    public int NewIndex { get; }
    public string? NewValue { get; }
}

/// <summary>A closed, single-selection list control.</summary>
public sealed class DropDownList : Control
{
    private ReadOnlyCollection<DropDownOption> _options;
    private int _selectedIndex;
    private long _selectionRevision;
    private long _optionsRevision;
    private long _operationRevision;
    private bool _isPressed;
    private Action? _interactionCancellation;
    private long _interactionRegistration;
    private EventHandler<DropDownListSelectionChangedEventArgs>? _selectionChanged;
    private bool _pendingCompiledLoad;
    private bool _compiledOptionsSet;
    private CompiledOption[]? _compiledOptions;
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadLastInput;
    private long _typeAheadSerial;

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
        SetEffectiveUntyped(StyleProperties.Color, new EffectiveStyle<RgbColor>(FrameworkStyleDefaults.Foreground, new StyleSource(StyleOrigin.Framework)));
        SetEffectiveUntyped(StyleProperties.FontSize, new EffectiveStyle<double>(FrameworkStyleDefaults.ControlFontSize.Value.Value, new StyleSource(StyleOrigin.Framework)));
    }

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
                if (!IsWellFormedUtf16(text) || value is not null && !IsWellFormedUtf16(value)) throw new InvalidDataException("Option metadata contains malformed UTF-16.");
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

    private static bool IsWellFormedUtf16(string value)
    {
        try { DropDownOption.ValidateUtf16(value, nameof(value)); return true; }
        catch (ArgumentException) { return false; }
    }

    public IReadOnlyList<DropDownOption> Options { get { VerifyOwnerThread(); return _options; } }
    internal long AccessibilityOptionsRevision { get { VerifyOwnerThread(); return _optionsRevision; } }
    public bool ReplaceOptions(IEnumerable<DropDownOption> options, int selectedIndex)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(options);
        DropDownOption[] copy = options.ToArray();
        if (copy.Any(option => option is null)) throw new ArgumentException("Options cannot contain null.", nameof(options));
        VerifyOwnerThread();
        ValidateIndex(selectedIndex, copy.Length);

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
            IsAttached != attachedBeforeCancellation || _interactionCancellation is not null || HasDetachingSubtree() ||
            !ReferenceEquals(oldOptions, _options) || oldIndex != _selectedIndex ||
            !string.Equals(oldValue, _selectedIndex < 0 ? null : _options[_selectedIndex].Value, StringComparison.Ordinal))
            return false;

        string? newValue = selectedIndex < 0 ? null : copy[selectedIndex].Value;
        bool tupleChanged = oldIndex != selectedIndex || !string.Equals(oldValue, newValue, StringComparison.Ordinal);
        _options = Array.AsReadOnly(copy);
        unchecked { _optionsRevision++; }
        _selectedIndex = selectedIndex;
        unchecked { _selectionRevision++; }
        if (tupleChanged)
        {
            var args = new DropDownListSelectionChangedEventArgs(oldIndex, oldValue, selectedIndex, newValue);
            EventHandler<DropDownListSelectionChangedEventArgs>? handler = _selectionChanged;
            PublishSelection(args, handler);
        }
        else NotifyChanged(UiChangeKind.State | UiChangeKind.Layout);
        return true;
    }
    public int SelectedIndex
    {
        get { VerifyOwnerThread(); return _selectedIndex; }
        set => _ = SetSelectedIndex(value);
    }
    public string? SelectedValue
    {
        get { VerifyOwnerThread(); return _selectedIndex < 0 ? null : _options[_selectedIndex].Value; }
    }
    public event EventHandler<DropDownListSelectionChangedEventArgs> SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    internal long SelectionRevision { get { VerifyOwnerThread(); return _selectionRevision; } }
    internal bool HasOpenInteraction => _interactionCancellation is not null;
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
        if (!IsWellFormedUtf16(text) || text.Length > 128 || text.Contains(' ') ||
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
        VerifyOwnerThread();
        ValidateIndex(value, _options.Count);
        long operation = unchecked(++_operationRevision);
        bool attachedBeforeCancellation = IsAttached;
        long attachmentBeforeCancellation = AttachmentVersion;
        CancelInteraction(resetTypeAhead: !preserveInitialTypeAhead);
        if (IsDisposed || operation != _operationRevision || IsAttached != attachedBeforeCancellation ||
            AttachmentVersion != attachmentBeforeCancellation || HasDetachingSubtree() ||
            disableRevisionCurrent?.Invoke() == false) return false;
        if (_selectedIndex == value) return true;
        int oldIndex = _selectedIndex;
        string? oldValue = oldIndex < 0 ? null : _options[oldIndex].Value;
        string? newValue = value < 0 ? null : _options[value].Value;
        _selectedIndex = value;
        unchecked { _selectionRevision++; }
        var args = new DropDownListSelectionChangedEventArgs(oldIndex, oldValue, value, newValue);
        EventHandler<DropDownListSelectionChangedEventArgs>? handler = _selectionChanged;
        PublishSelection(args, handler);
        return true;
    }

    private void PublishSelection(DropDownListSelectionChangedEventArgs args,
        EventHandler<DropDownListSelectionChangedEventArgs>? handler)
    {
        Exception? invalidationError = null;
        try { NotifyChanged(UiChangeKind.State | UiChangeKind.Layout); }
        catch (Exception error) { invalidationError = error; }
        Exception? handlerError = null;
        try { handler?.Invoke(this, args); }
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
        Exception? cancellationError = null;
        try { CancelInteraction(); }
        catch (Exception error) { cancellationError = error; }
        finally { _isPressed = false; }
        try { base.OnDetaching(); }
        catch (Exception error)
        {
            if (cancellationError is not null) throw new AggregateException("DropDownList detachment and cancellation both failed.", cancellationError, error);
            throw;
        }
        if (cancellationError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancellationError).Throw();
    }

    protected override void DisposeCore()
    {
        try { CancelInteraction(); }
        finally
        {
            _isPressed = false;
            _selectionChanged = null;
            base.DisposeCore();
        }
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double font = EffectiveFontSize;
        double min = 0, max = 0, height = Math.Ceiling(font * 1.5 + 12);
        if (_selectedIndex >= 0 && context.MeasureText is { } measure)
        {
            TextContentMetrics metrics = measure(_options[_selectedIndex].Text, ActiveFontFamily, font, wrap: false, ActiveFontWeight);
            min = metrics.MinContentWidth;
            max = metrics.MaxContentWidth;
            height = Math.Max(height, metrics.LineHeight + 12);
        }
        return new ContentMeasurement(min + 32, max + 32, Math.Max(24, height));
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        double font = EffectiveFontSize;
        string? family = ActiveFontFamily;
        FontWeight weight = ActiveFontWeight;
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg)
            ? bg.Value : FrameworkStyleDefaults.BackgroundFor(this);
        if (context.SeparateBlockDecoration) background = null;
        RgbColor? frameColour = TryGetEffective(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> outline) &&
            outline.Source.Origin != StyleOrigin.Initial ? outline.Value : null;
        return new DropDownListDrawing(_selectedIndex < 0 ? string.Empty : _options[_selectedIndex].Text,
            family, font, foreground, background, _isPressed, IsFocused, weight, frameColour,
            FrameworkStyleDefaults.DropDownListFrameColor.Value.Value,
            FrameworkStyleDefaults.DropDownListPressedFrameColor.Value.Value, FrameworkStyleDefaults.FocusMarkColor);
    }

    private string? ActiveFontFamily => TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null;
    private FontWeight ActiveFontWeight => TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;
    private double EffectiveFontSize => TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size)
        ? size.Value : FrameworkStyleDefaults.FontSizeFor(this);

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
