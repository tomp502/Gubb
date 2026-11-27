using System.Globalization;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A three-channel RGB colour picker.</summary>
/// <remarks>The picker owns its channel rows, sliders, labels and swatch. Treat its inherited
/// children as implementation details: do not add, remove, reorder, reparent or dispose them.</remarks>
public sealed class ColourPicker : UiElement
{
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
    private EventHandler<ColourPickerSelectedColourChangedEventArgs>? _selectedColourChanged;
    private RgbColor _selectedColour;
    private long _revision;
    private int _synchronisationDepth;
    private bool _partsReleased;

    public ColourPicker(RgbColor initialColour)
    {
        Tag = "div";

        (_redRow, _redName, _redSlider, _redValue) = CreateChannel("R");
        (_greenRow, _greenName, _greenSlider, _greenValue) = CreateChannel("G");
        (_blueRow, _blueName, _blueSlider, _blueValue) = CreateChannel("B");
        _swatch = new Rectangle();
        _swatch.AddClass("colour-picker-swatch");

        base.Add(_redRow);
        base.Add(_greenRow);
        base.Add(_blueRow);
        base.Add(_swatch);

        _selectedColour = initialColour;
        _redSlider.SetRange(0, byte.MaxValue);
        _greenSlider.SetRange(0, byte.MaxValue);
        _blueSlider.SetRange(0, byte.MaxValue);
        _redSlider.SmallChange = _greenSlider.SmallChange = _blueSlider.SmallChange = 1;
        _redSlider.LargeChange = _greenSlider.LargeChange = _blueSlider.LargeChange = 16;
        SetPartValues(initialColour, expectedRevision: null);

        _redSlider.ValueChanged += OnChannelValueChanged;
        _greenSlider.ValueChanged += OnChannelValueChanged;
        _blueSlider.ValueChanged += OnChannelValueChanged;
        RegisterBeforeDispose(ReleaseParts);
    }

    public RgbColor SelectedColour
    {
        get { VerifyPartsAvailable(); return _selectedColour; }
        set
        {
            VerifyPartsAvailable();
            if (_selectedColour == value) return;

            RgbColor oldColour = _selectedColour;
            EventHandler<ColourPickerSelectedColourChangedEventArgs>? handler = _selectedColourChanged;
            ColourPickerSelectedColourChangedEventArgs args = new(oldColour, value);
            _selectedColour = value;
            long revision = unchecked(++_revision);
            try { handler?.Invoke(this, args); }
            finally
            {
                if (IsCurrentRevision(revision)) SetPartValues(value, revision);
            }
        }
    }

    public event EventHandler<ColourPickerSelectedColourChangedEventArgs>? SelectedColourChanged
    {
        add { VerifyPartsAvailable(); _selectedColourChanged += value; }
        remove { VerifyPartsAvailable(); _selectedColourChanged -= value; }
    }

    internal Slider TestingRedChannel
    {
        get
        {
            VerifyPartsAvailable();
            return _redSlider;
        }
    }

    internal bool OwnsStylePart(UiElement part) =>
        ReferenceEquals(part, _redRow) || ReferenceEquals(part, _greenRow) || ReferenceEquals(part, _blueRow) ||
        ReferenceEquals(part, _redName) || ReferenceEquals(part, _greenName) || ReferenceEquals(part, _blueName) ||
        ReferenceEquals(part, _redSlider) || ReferenceEquals(part, _greenSlider) || ReferenceEquals(part, _blueSlider) ||
        ReferenceEquals(part, _redValue) || ReferenceEquals(part, _greenValue) || ReferenceEquals(part, _blueValue) ||
        ReferenceEquals(part, _swatch);

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (CanSetSliderEnabled(_redSlider, _redRow, current) && _redSlider.IsEnabled != current)
            _redSlider.IsEnabled = current;
        if (CanSetSliderEnabled(_greenSlider, _greenRow, current) && _greenSlider.IsEnabled != current)
            _greenSlider.IsEnabled = current;
        if (CanSetSliderEnabled(_blueSlider, _blueRow, current) && _blueSlider.IsEnabled != current)
            _blueSlider.IsEnabled = current;
        base.OnEnabledChanged(previous, current);
    }

    private static (UiElement Row, Label Name, Slider Slider, Label Value) CreateChannel(string name)
    {
        var row = new UiElement();
        row.AddClass("colour-picker-row");

        var label = new Label { Text = name, Target = null, IsTabStop = false };
        label.AddClass("colour-picker-name");
        var slider = new Slider();
        slider.AddClass("colour-picker-slider");
        var value = new Label { Text = "0", Target = null, IsTabStop = false };
        value.AddClass("colour-picker-value");

        row.Add(label);
        row.Add(slider);
        row.Add(value);
        return (row, label, slider, value);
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
        }
        finally { _synchronisationDepth--; }
    }

    private bool IsCurrentRevision(long revision) => !_partsReleased && !IsDisposed && _revision == revision;

    private bool CanSetSliderEnabled(Slider slider, UiElement row, bool enabled) =>
        !IsDisposed && IsEnabled == enabled && IsPartsCurrent(expectedRevision: null) && !slider.IsDisposed &&
        ReferenceEquals(slider.Parent, row);

    private bool IsPartsCurrent(long? expectedRevision)
    {
        if (_partsReleased || IsDisposed || expectedRevision is { } revision && _revision != revision ||
            _redRow.IsDisposed || _greenRow.IsDisposed || _blueRow.IsDisposed || _redSlider.IsDisposed ||
            _greenSlider.IsDisposed || _blueSlider.IsDisposed || _redName.IsDisposed || _greenName.IsDisposed ||
            _blueName.IsDisposed || _redValue.IsDisposed || _greenValue.IsDisposed || _blueValue.IsDisposed || _swatch.IsDisposed) return false;
        return ReferenceEquals(_redRow.Parent, this) && ReferenceEquals(_greenRow.Parent, this) &&
            ReferenceEquals(_blueRow.Parent, this) && ReferenceEquals(_swatch.Parent, this) &&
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
        if (_partsReleased) return;
        _partsReleased = true;
        _selectedColourChanged = null;
        int currentThread = Environment.CurrentManagedThreadId;
        if (!_redSlider.IsDisposed && (_redSlider.OwnerThreadId is not int redThread || redThread == currentThread))
            _redSlider.ValueChanged -= OnChannelValueChanged;
        if (!_greenSlider.IsDisposed && (_greenSlider.OwnerThreadId is not int greenThread || greenThread == currentThread))
            _greenSlider.ValueChanged -= OnChannelValueChanged;
        if (!_blueSlider.IsDisposed && (_blueSlider.OwnerThreadId is not int blueThread || blueThread == currentThread))
            _blueSlider.ValueChanged -= OnChannelValueChanged;
    }

    protected override void DisposeCore()
    {
        ReleaseParts();
        base.DisposeCore();
    }
}

public sealed class ColourPickerSelectedColourChangedEventArgs(RgbColor oldColour, RgbColor newColour) : EventArgs
{
    public RgbColor OldColour { get; } = oldColour;
    public RgbColor NewColour { get; } = newColour;
}
