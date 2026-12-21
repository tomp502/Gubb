using System.Globalization;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A three-channel RGB colour picker with an editable hexadecimal value.</summary>
/// <remarks>The picker owns its channel rows, sliders, labels and swatch. Treat its inherited
/// children as implementation details: do not add, remove, reorder, reparent or dispose them. Each channel
/// ranges from 0 to 255; the selected colour is also available as an <see cref="RgbColor"/> value. Hex text is a
/// temporary draft until valid text is committed with Enter or focus leaves the editor. Escape restores the
/// selected colour. Invalid or incomplete text is restored on focus departure.</remarks>
public class ColourPicker : UiElement
{
    internal override string TestingControlKind => "ColourPicker";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerDisplay);
            contribution.Add(FrameworkStyleDefaults.ColourPickerDirection);
            contribution.AddProperty(FrameworkStyleDefaults.ColourPickerGap);
            contribution.Add(FrameworkStyleDefaults.ColourPickerWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerMinWidth);
        }
        else if (OwnsStyleRow(element))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowDisplay);
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowDirection);
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowAlignItems);
            contribution.AddProperty(FrameworkStyleDefaults.ColourPickerRowGap);
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowMinWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowHeight);
            contribution.Add(FrameworkStyleDefaults.ColourPickerRowMinHeight);
        }
        else if (element is Slider slider && OwnsStyleSlider(slider))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerSliderDisplay);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSliderFlexGrow);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSliderFlexShrink);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSliderFlexBasis);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSliderMinWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSliderHeight);
        }
        else if (element is Label label && TryGetStyleLabelRole(label, out bool isName))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelDisplay);
            contribution.Add(isName ? FrameworkStyleDefaults.ColourPickerNameWidth : FrameworkStyleDefaults.ColourPickerValueWidth);
            contribution.Add(isName ? FrameworkStyleDefaults.ColourPickerNameMinWidth : FrameworkStyleDefaults.ColourPickerValueMinWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelHeight);
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelFlexGrow);
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelFlexShrink);
        }
        else if (element is Label hexLabelPart && OwnsStyleHexLabel(hexLabelPart))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelDisplay);
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelHeight);
        }
        else if (element is TextBox editor && OwnsStyleHexEditor(editor))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerLabelDisplay);
            contribution.Add(FrameworkStyleDefaults.ColourPickerHexEditorHeight);
        }
        else if (element is Rectangle swatch && OwnsStyleSwatch(swatch))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchDisplay);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchMinWidth);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchHeight);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchMinHeight);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchFlexGrow);
            contribution.Add(FrameworkStyleDefaults.ColourPickerSwatchFlexShrink);
        }
        return false;
    }

    private readonly UiElement _redRow;
    private readonly UiElement _greenRow;
    private readonly UiElement _blueRow;
    private readonly Label _redName;
    private readonly Label _greenName;
    private readonly Label _blueName;
    private readonly Slider _redSlider;
    private readonly Slider _greenSlider;
    private readonly Slider _blueSlider;
    private readonly Label _redValue;
    private readonly Label _greenValue;
    private readonly Label _blueValue;
    private readonly Rectangle _swatch;
    private readonly Label _hexLabel;
    private readonly TextBox _hexEditor;
    private EventHandler<ColourPickerSelectedColourChangedEventArgs>? _selectedColourChanged;
    private RgbColor _selectedColour;
    private long _revision;
    private int _synchronisationDepth;
    private bool _partsReleased;

    /// <summary>Creates a picker with the supplied RGB channel values.</summary>
    /// <param name="initialColour">Initial red, green and blue values, each in the range 0–255.</param>
    public ColourPicker(RgbColor initialColour)
    {
        Tag = "div";

        (_redRow, _redName, _redSlider, _redValue) = CreateChannel("R");
        (_greenRow, _greenName, _greenSlider, _greenValue) = CreateChannel("G");
        (_blueRow, _blueName, _blueSlider, _blueValue) = CreateChannel("B");
        _swatch = new Rectangle();
        _swatch.AddClass("colour-picker-swatch");
        _hexEditor = new TextBox();
        _hexEditor.AddClass("colour-picker-hex-editor");
        _hexLabel = new Label { Text = "Hex colour (#RRGGBB)", Target = _hexEditor, IsTabStop = false };
        _hexLabel.AddClass("colour-picker-hex-label");

        base.AddChild(_redRow);
        base.AddChild(_greenRow);
        base.AddChild(_blueRow);
        base.AddChild(_swatch);
        base.AddChild(_hexLabel);
        base.AddChild(_hexEditor);

        _selectedColour = initialColour;
        _redSlider.SetRange(0, byte.MaxValue);
        _greenSlider.SetRange(0, byte.MaxValue);
        _blueSlider.SetRange(0, byte.MaxValue);
        _redSlider.SmallChange = _greenSlider.SmallChange = _blueSlider.SmallChange = 1;
        _redSlider.LargeChange = _greenSlider.LargeChange = _blueSlider.LargeChange = 16;
        SetPartValues(initialColour, expectedRevision: null);

        _redSlider.OwnerValueChanged += OnChannelValueChanged;
        _greenSlider.OwnerValueChanged += OnChannelValueChanged;
        _blueSlider.OwnerValueChanged += OnChannelValueChanged;
        RegisterBeforeDisposeCallback(ReleaseParts);
    }

    /// <summary>Gets or sets the current RGB colour.</summary>
    /// <remarks>Setting a different colour updates all three channel sliders and the canonical hexadecimal text, then raises <see cref="SelectedColourChanged"/>.</remarks>
    public RgbColor SelectedColour
    {
        get { VerifyPartsAvailable(); return _selectedColour; }
        set
        {
            VerifyPartsAvailable();
            if (_selectedColour == value)
            {
                RestoreHexDraft();
                return;
            }

            RgbColor oldColour = _selectedColour;
            EventHandler<ColourPickerSelectedColourChangedEventArgs>? handler = _selectedColourChanged;
            ColourPickerSelectedColourChangedEventArgs args = new(oldColour, value);
            _selectedColour = value;
            long revision = unchecked(++_revision);
            SetPartValues(value, revision);
            if (!IsCurrentRevision(revision) || !IsPartsCurrent(revision)) return;
            DispatchEvent(args, OnSelectedColourChanged, () => handler?.Invoke(this, args));
        }
    }

    /// <summary>Occurs when the effective RGB colour changes through a slider or the <see cref="SelectedColour"/> property.</summary>
    public event EventHandler<ColourPickerSelectedColourChangedEventArgs>? SelectedColourChanged
    {
        add { VerifyPartsAvailable(); _selectedColourChanged += value; }
        remove { VerifyPartsAvailable(); _selectedColourChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectedColourChanged"/> after the channel values have been updated.</summary>
    /// <param name="args">The previous and new RGB colours.</param>
    protected virtual void OnSelectedColourChanged(ColourPickerSelectedColourChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectedColourChanged?.Invoke(this, args);
    }

    internal Slider TestingRedChannel
    {
        get
        {
            VerifyPartsAvailable();
            return _redSlider;
        }
    }

    internal override bool OwnsInputPart(Control part) =>
        !_partsReleased && !IsDisposed && ReferenceEquals(part, _hexEditor) &&
        !_hexEditor.IsDisposed && ReferenceEquals(_hexEditor.Parent, this);

    internal override bool HandleOwnedPartFocusLeaving(Control part, ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget)
    {
        if (!ReferenceEquals(part, _hexEditor) || !OwnsInputPart(part)) return false;
        if (ReferenceEquals(nextFocusTarget, _hexEditor) || disposition == ControlCoordinator.NumericFocusDisposition.Preserve)
            return true;
        if (disposition == ControlCoordinator.NumericFocusDisposition.Cancel || !CommitHexDraft())
            RestoreHexDraft();
        return true;
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (!ReferenceEquals(focusedPart, _hexEditor) || !OwnsInputPart(focusedPart) ||
            repeat || shift || control || alt || super || shortcut) return false;
        if (key == EditorKey.Enter)
        {
            CommitHexDraft();
            return true;
        }
        if (key == EditorKey.Escape)
        {
            RestoreHexDraft();
            return true;
        }
        return false;
    }

    internal bool OwnsStylePart(UiElement part) =>
        ReferenceEquals(part, _redRow) || ReferenceEquals(part, _greenRow) || ReferenceEquals(part, _blueRow) ||
        ReferenceEquals(part, _redName) || ReferenceEquals(part, _greenName) || ReferenceEquals(part, _blueName) ||
        ReferenceEquals(part, _redSlider) || ReferenceEquals(part, _greenSlider) || ReferenceEquals(part, _blueSlider) ||
        ReferenceEquals(part, _redValue) || ReferenceEquals(part, _greenValue) || ReferenceEquals(part, _blueValue) ||
        ReferenceEquals(part, _swatch) || ReferenceEquals(part, _hexLabel) || ReferenceEquals(part, _hexEditor);

    internal bool OwnsStyleRow(UiElement part) => part.HasClass("colour-picker-row") && ReferenceEquals(part.Parent, this) && OwnsStylePart(part);

    internal bool OwnsStyleSlider(Slider part) => part.HasClass("colour-picker-slider") &&
        IsStyleRow(part.Parent) && OwnsStylePart(part);

    internal bool TryGetStyleLabelRole(Label part, out bool isName)
    {
        isName = part.HasClass("colour-picker-name");
        return IsStyleRow(part.Parent) && (isName || part.HasClass("colour-picker-value")) && OwnsStylePart(part);
    }

    internal bool OwnsStyleSwatch(Rectangle part) => ReferenceEquals(part, _swatch) && part.HasClass("colour-picker-swatch") &&
        ReferenceEquals(part.Parent, this) && OwnsStylePart(part);

    internal bool OwnsStyleHexLabel(Label part) => ReferenceEquals(part, _hexLabel) &&
        part.HasClass("colour-picker-hex-label") && ReferenceEquals(part.Parent, this) && OwnsStylePart(part);

    internal bool OwnsStyleHexEditor(TextBox part) => ReferenceEquals(part, _hexEditor) &&
        part.HasClass("colour-picker-hex-editor") && ReferenceEquals(part.Parent, this) && OwnsStylePart(part);

    private bool IsStyleRow(UiNode? row) => row is UiElement element && element.HasClass("colour-picker-row") &&
        ReferenceEquals(element.Parent, this);

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (IsCurrentHexEditor() && _hexEditor.IsEnabled != current)
            _hexEditor.IsEnabled = current;
        if (CanSetSliderEnabled(_redSlider, _redRow, current) && _redSlider.IsEnabled != current)
            _redSlider.IsEnabled = current;
        if (CanSetSliderEnabled(_greenSlider, _greenRow, current) && _greenSlider.IsEnabled != current)
            _greenSlider.IsEnabled = current;
        if (CanSetSliderEnabled(_blueSlider, _blueRow, current) && _blueSlider.IsEnabled != current)
            _blueSlider.IsEnabled = current;
        base.OnEnabledChanged(previous, current);
    }

    private (UiElement Row, Label Name, Slider Slider, Label Value) CreateChannel(string name)
    {
        var row = new UiElement();
        row.AddClass("colour-picker-row");

        var label = new Label { Text = name, Target = null, IsTabStop = false };
        label.AddClass("colour-picker-name");
        var slider = new PickerChannelSlider(this);
        slider.AddClass("colour-picker-slider");
        var value = new Label { Text = "0", Target = null, IsTabStop = false };
        value.AddClass("colour-picker-value");

        row.AddChild(label);
        row.AddChild(slider);
        row.AddChild(value);
        return (row, label, slider, value);
    }

    private sealed class PickerChannelSlider(ColourPicker picker) : Slider
    {
        internal override bool IsPointerGestureAdmissionCurrent(long revision) => picker.IsCurrentChannelSlider(this);
    }

    private void OnChannelValueChanged(object? sender, SliderValueChangedEventArgs args)
    {
        if (_partsReleased || _synchronisationDepth != 0 || IsDisposed) return;
        RgbColor current = _selectedColour;
        RgbColor next = ReferenceEquals(sender, _redSlider) ? current with { R = (byte)args.Value } :
            ReferenceEquals(sender, _greenSlider) ? current with { G = (byte)args.Value } :
            ReferenceEquals(sender, _blueSlider) ? current with { B = (byte)args.Value } : current;
        if (next != current) SelectedColour = next;
    }

    private bool IsCurrentChannelSlider(Slider slider) =>
        !_partsReleased && !IsDisposed &&
        (ReferenceEquals(slider, _redSlider) || ReferenceEquals(slider, _greenSlider) || ReferenceEquals(slider, _blueSlider)) &&
        IsPartsCurrent(expectedRevision: null);

    private bool CommitHexDraft()
    {
        string candidate = _hexEditor.Text.Trim();
        if (!RgbHexParser.TryParse(candidate, out RgbColor colour)) return false;
        SelectedColour = colour;
        return true;
    }

    private void RestoreHexDraft()
    {
        if (!IsPartsCurrent(expectedRevision: null)) return;
        string canonical = FormatColour(_selectedColour);
        if (_hexEditor.Text == canonical) return;
        _hexEditor.Text = canonical;
    }

    private static string FormatColour(RgbColor colour) =>
        string.Create(CultureInfo.InvariantCulture, $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}");

    private void SetPartValues(RgbColor colour, long? expectedRevision)
    {
        if (!IsPartsCurrent(expectedRevision)) return;
        _synchronisationDepth++;
        try
        {
            _redSlider.Value = colour.R;
            if (!IsPartsCurrent(expectedRevision)) return;
            _redValue.Text = colour.R.ToString(CultureInfo.InvariantCulture);
            if (!IsPartsCurrent(expectedRevision)) return;
            _greenSlider.Value = colour.G;
            if (!IsPartsCurrent(expectedRevision)) return;
            _greenValue.Text = colour.G.ToString(CultureInfo.InvariantCulture);
            if (!IsPartsCurrent(expectedRevision)) return;
            _blueSlider.Value = colour.B;
            if (!IsPartsCurrent(expectedRevision)) return;
            _blueValue.Text = colour.B.ToString(CultureInfo.InvariantCulture);
            if (!IsPartsCurrent(expectedRevision)) return;
            _swatch.Colour = colour;
            if (!IsPartsCurrent(expectedRevision)) return;
            _hexEditor.Text = FormatColour(colour);
            if (!IsPartsCurrent(expectedRevision)) return;
        }
        finally { _synchronisationDepth--; }
    }

    private bool IsCurrentRevision(long revision) => !_partsReleased && !IsDisposed && _revision == revision;

    private bool CanSetSliderEnabled(Slider slider, UiElement row, bool enabled) =>
        !IsDisposed && IsEnabled == enabled && IsPartsCurrent(expectedRevision: null) && !slider.IsDisposed &&
        ReferenceEquals(slider.Parent, row);

    private bool IsCurrentHexEditor() =>
        !IsDisposed && IsPartsCurrent(expectedRevision: null) && ReferenceEquals(_hexEditor.Parent, this);

    private bool IsPartsCurrent(long? expectedRevision)
    {
        if (_partsReleased || IsDisposed || expectedRevision is { } revision && _revision != revision ||
            _redRow.IsDisposed || _greenRow.IsDisposed || _blueRow.IsDisposed || _redSlider.IsDisposed ||
            _greenSlider.IsDisposed || _blueSlider.IsDisposed || _redName.IsDisposed || _greenName.IsDisposed ||
            _blueName.IsDisposed || _redValue.IsDisposed || _greenValue.IsDisposed || _blueValue.IsDisposed || _swatch.IsDisposed ||
            _hexLabel.IsDisposed || _hexEditor.IsDisposed) return false;
        return ReferenceEquals(_redRow.Parent, this) && ReferenceEquals(_greenRow.Parent, this) &&
            ReferenceEquals(_blueRow.Parent, this) && ReferenceEquals(_swatch.Parent, this) &&
            ReferenceEquals(_hexLabel.Parent, this) && ReferenceEquals(_hexEditor.Parent, this) &&
            ReferenceEquals(_hexLabel.Target, _hexEditor) &&
            ReferenceEquals(_redName.Parent, _redRow) && ReferenceEquals(_redSlider.Parent, _redRow) && ReferenceEquals(_redValue.Parent, _redRow) &&
            ReferenceEquals(_greenName.Parent, _greenRow) && ReferenceEquals(_greenSlider.Parent, _greenRow) && ReferenceEquals(_greenValue.Parent, _greenRow) &&
            ReferenceEquals(_blueName.Parent, _blueRow) && ReferenceEquals(_blueSlider.Parent, _blueRow) && ReferenceEquals(_blueValue.Parent, _blueRow);
    }

    private void VerifyPartsAvailable()
    {
        VerifyOwnerThread();
        if (!IsPartsCurrent(expectedRevision: null)) throw new ObjectDisposedException(nameof(ColourPicker));
    }

    private void ReleaseParts()
    {
        _partsReleased = true;
        _selectedColourChanged = null;
        int currentThread = Environment.CurrentManagedThreadId;
        if (!_redSlider.IsDisposed && (_redSlider.OwnerThreadId is not int redThread || redThread == currentThread))
            _redSlider.OwnerValueChanged -= OnChannelValueChanged;
        if (!_greenSlider.IsDisposed && (_greenSlider.OwnerThreadId is not int greenThread || greenThread == currentThread))
            _greenSlider.OwnerValueChanged -= OnChannelValueChanged;
        if (!_blueSlider.IsDisposed && (_blueSlider.OwnerThreadId is not int blueThread || blueThread == currentThread))
            _blueSlider.OwnerValueChanged -= OnChannelValueChanged;
    }

}

/// <summary>Describes an effective colour change in a <see cref="ColourPicker"/>.</summary>
public sealed class ColourPickerSelectedColourChangedEventArgs(RgbColor oldColour, RgbColor newColour) : EventArgs
{
    /// <summary>Gets the colour before the change.</summary>
    public RgbColor OldColour { get; } = oldColour;
    /// <summary>Gets the colour after the change.</summary>
    public RgbColor NewColour { get; } = newColour;
}
