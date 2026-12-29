using Gubb.Controls;
using Gubb.Layout;
using Gubb.Notifications;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class SliderFormSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly Slider _slider = new() { Id = "slider-input", SmallChange = 5, LargeChange = 25 };
    private readonly Label _value = new() { Id = "slider-readout" };
    private readonly Button _defaultRange = new("Default 0..100") { Id = "slider-default-range" };
    private readonly Button _narrowRange = new("Narrow range") { Id = "slider-narrow-range" };
    private readonly Button _equalBounds = new("Equal bounds") { Id = "slider-equal-bounds" };
    private readonly Button _toggleEnabled = new("Disable slider") { Id = "slider-toggle-enabled" };
    private readonly SliderSampleModel _model = new();
    private readonly IDisposable _valueBinding, _labelBinding;
    private bool _enabled = true;

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal SliderFormSample()
    {
        _slider.SetRange(-50, 150);
        _root.AddChild(_slider); _root.AddChild(_value); _root.AddChild(_defaultRange); _root.AddChild(_narrowRange);
        _root.AddChild(_equalBounds); _root.AddChild(_toggleEnabled);
        _valueBinding = UiBinding.BindTwoWay(_slider, UiBindingProperties.SliderValue, _model,
            SliderSampleModelBindings.Value);
        _labelBinding = UiBinding.BindOneWay(_value, _model, SliderSampleModelBindings.Description,
            (label, text) => label.Text = text);
        _defaultRange.Click += (_, _) => { _slider.SetRange(0, 100); _model.Value = 50; };
        _narrowRange.Click += (_, _) => _slider.SetRange(-10, 30);
        _equalBounds.Click += (_, _) => _slider.SetRange(7, 7);
        _toggleEnabled.Click += (_, _) =>
        {
            _enabled = !_enabled;
            _slider.IsEnabled = _enabled;
            _toggleEnabled.Caption = _enabled ? "Disable slider" : "Enable slider";
        };
        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 132));
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double x = 24, width = Math.Max(0, viewport.Width - 48);
        double buttonGap = 8;
        double buttonWidth = Math.Max(0, (width - buttonGap * 3) / 4);
        return Array.AsReadOnly(new[]
        {
            new ControlPlacement(_slider, new LogicalBounds(x, 42, width, 28)),
            new ControlPlacement(_value, new LogicalBounds(x, 12, width, 24)),
            new ControlPlacement(_defaultRange, new LogicalBounds(x, 88, buttonWidth, 36)),
            new ControlPlacement(_narrowRange, new LogicalBounds(x + buttonWidth + buttonGap, 88, buttonWidth, 36)),
            new ControlPlacement(_equalBounds, new LogicalBounds(x + (buttonWidth + buttonGap) * 2, 88, buttonWidth, 36)),
            new ControlPlacement(_toggleEnabled, new LogicalBounds(x + (buttonWidth + buttonGap) * 3, 88, buttonWidth, 36))
        });
    }

    public void Dispose()
    {
        _labelBinding.Dispose();
        _valueBinding.Dispose();
        _root.Dispose();
    }
}

[GubbBindingsFor(typeof(SliderSampleModel))]
internal static partial class SliderSampleModelBindings { }

[NotifyChanges]
internal sealed partial class SliderSampleModel
{
    [Notify]
    internal partial int Value { get; set; } = 50;

    [DependsOn(nameof(Value))]
    internal string Description => $"Value: {Value}";
}
