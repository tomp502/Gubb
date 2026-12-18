using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

internal readonly record struct PopupInsets(double Left, double Top, double Right, double Bottom)
{
    internal double Horizontal => Left + Right;
    internal double Vertical => Top + Bottom;

    internal static bool TryRead(UiElement element, out PopupInsets insets)
    {
        insets = default;
        if (!TryRead(element, LayoutProperties.PaddingLeft, out double left) ||
            !TryRead(element, LayoutProperties.PaddingTop, out double top) ||
            !TryRead(element, LayoutProperties.PaddingRight, out double right) ||
            !TryRead(element, LayoutProperties.PaddingBottom, out double bottom)) return false;
        insets = new(left, top, right, bottom);
        return true;
    }

    internal PopupInsets FitWidth(double available)
    {
        double total = Horizontal;
        if (total <= available || total == 0) return this;
        double scale = available / total;
        return this with { Left = Left * scale, Right = Right * scale };
    }

    private static bool TryRead(UiElement element, StyleProperty<double> property, out double value)
    {
        value = 0;
        return element.TryGetEffectiveStyle(property, out EffectiveStyle<double> style) &&
            (value = style.Value) >= 0 && double.IsFinite(value);
    }
}
