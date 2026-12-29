using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.CustomControls;

[GubbComponent("example.indicator-button")]
[GubbMarkupName("html", "example-indicator-button")]
public sealed partial class IndicatorButton : CustomControl
{
    private static readonly Lazy<IReadOnlyList<StyleSheet>> StyleSheets =
        new(() => ComponentLibraryStyleSheets.Load(nameof(IndicatorButton)));
    private bool _isOn;

    private event Action? IsOnChanged;

    public IndicatorButton()
    {
        SetComponentStyleSheets(StyleSheets.Value);
        Tag = "button";
        AddClass("indicator-button");
        Activated += (_, _) => IsOn = !IsOn;
    }

    [GubbBindable(TwoWay = true)]
    public bool IsOn
    {
        get { VerifyOwnerThreadAccess(); return _isOn; }
        set
        {
            VerifyOwnerThreadAccess();
            if (_isOn == value) return;
            _isOn = value;
            InvalidatePaint();
            IsOnChanged?.Invoke();
        }
    }

    public static IReadOnlyList<StyleSheet> DefaultStyleSheets => StyleSheets.Value;
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.indicator-button", static () => new IndicatorButton());

    protected override void DescribeInspection(ControlInspection inspection)
    {
        base.DescribeInspection(inspection);
        inspection.Add(IsOnProperty);
    }

    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
        new(20, 20, 20);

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

}
