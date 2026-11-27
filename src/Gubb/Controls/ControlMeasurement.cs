using Gubb.Styling;

namespace Gubb.Controls;

/// <summary>A simple single-line size using the available width and current logical font size.</summary>
public readonly record struct ControlMeasurement(double Width, double Height);

public static class ControlMeasurementExtensions
{
    /// <summary>Returns the supplied width and a single-line height; text glyph widths are not measured.</summary>
    public static ControlMeasurement Measure(this Control control, double availableWidth)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!double.IsFinite(availableWidth) || availableWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(availableWidth), "Available width must be finite and non-negative.");

        double fontSize;
        if (control.TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> effective))
            fontSize = effective.Value;
        else if (control.LocalStyle.TryGet(StyleProperties.FontSize, out double local))
            fontSize = local;
        else
            fontSize = FrameworkStyleDefaults.FontSizeFor(control);

        double height = fontSize * 1.5 + (control is TextBox ? 8 : 0);
        return new ControlMeasurement(availableWidth, height);
    }
}
