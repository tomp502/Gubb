using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.CustomControls;

[GubbComponent("example.indicator-button")]
[GubbMarkupName("html", "example-indicator-button")]
public sealed class IndicatorButton : CustomControl
{
    private static readonly IReadOnlyList<StyleSheet> StyleSheets = LoadStyleSheets();
    private bool _isOn;
    private long _isOnRevision;

    private event Action? IsOnChanged;

    public IndicatorButton()
    {
        Tag = "button";
        AddClass("indicator-button");
        Activated += (_, _) => IsOn = !IsOn;
    }

    [GubbBindable(nameof(IsOnProperty))]
    public bool IsOn
    {
        get { VerifyOwnerThreadAccess(); return _isOn; }
        set
        {
            VerifyOwnerThreadAccess();
            if (_isOn == value) return;
            _isOn = value;
            _isOnRevision++;
            InvalidatePaint();
            IsOnChanged?.Invoke();
        }
    }

    public static UiBindingProperty<IndicatorButton, bool> IsOnProperty { get; } = new(
        nameof(IsOn), control => control.IsOn, (control, value) => control.IsOn = value,
        control => control._isOnRevision, (control, changed) => control.SubscribeIsOn(changed));

    public static IReadOnlyList<StyleSheet> DefaultStyleSheets => StyleSheets;
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.indicator-button", static () => new IndicatorButton(), DefaultStyleSheets);

    protected override void DescribeInspection(ControlInspection inspection)
    {
        base.DescribeInspection(inspection);
        inspection.Add(IsOnProperty);
    }

    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
        new(20, 20, 20);

    private Action SubscribeIsOn(Action changed)
    {
        IsOnChanged += changed;
        return () => IsOnChanged -= changed;
    }

    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        double side = Math.Min(14, Math.Min(input.ContentBounds.Width, input.ContentBounds.Height));
        if (side <= 0) return;
        double x = (input.ContentBounds.Width - side) / 2;
        double y = (input.ContentBounds.Height - side) / 2;
        var bounds = new LogicalBounds(x, y, side, side);
        if (_isOn)
            drawing.DrawRoundedBox(bounds, side / 2, new RgbaColor(input.Styles.Color.R, input.Styles.Color.G,
                input.Styles.Color.B, byte.MaxValue), 1, input.Styles.Color, input.Styles.Color);
        else
            drawing.DrawRoundedBox(bounds, side / 2, null, 2, input.Styles.Color, input.Styles.Color);
    }

    private static IReadOnlyList<StyleSheet> LoadStyleSheets()
    {
        using Stream stream = typeof(IndicatorButton).Assembly.GetManifestResourceStream("Gubb.CustomControls.IndicatorButton.gubb")
            ?? throw new InvalidOperationException("The compiled IndicatorButton asset was not embedded.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        return Array.AsReadOnly(new[] { CompiledUiLoader.LoadStyleSheet(description, registry) });
    }
}
