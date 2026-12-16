using Gubb.Styling;

namespace Gubb.Controls;

/// <summary>Reports the result of the simple single-line control measurement helper.</summary>
/// <param name="Width">The available logical width used for the measurement.</param>
/// <param name="Height">The estimated single-line logical height.</param>
public readonly record struct ControlMeasurement(double Width, double Height);

/// <summary>Provides a simple measurement for a control without measuring text glyphs.</summary>
public static class ControlMeasurementExtensions
{
    /// <summary>Returns the supplied width and an estimated single-line height for a control.</summary>
    /// <param name="control">The control whose effective logical font size is used.</param>
    /// <param name="availableWidth">The available logical width; it is returned unchanged as the measurement width.</param>
    /// <returns>A measurement with the supplied width and a height of 1.5 times the effective font size, plus 8 logical units for a <see cref="TextBox"/>.</returns>
    /// <remarks>The font size comes from the effective style, then local style, then the framework default. This helper does not measure glyph widths or perform block layout.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="control"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="availableWidth"/> is negative or not finite.</exception>
    public static ControlMeasurement Measure(this Control control, double availableWidth)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!double.IsFinite(availableWidth) || availableWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(availableWidth), "Available width must be finite and non-negative.");

        double fontSize;
        if (control.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> effective))
            fontSize = effective.Value;
        else if (control.LocalStyle.TryGet(StyleProperties.FontSize, out double local))
            fontSize = local;
        else
            fontSize = control.FrameworkFontSizeDeclaration.Value.Value;

        double height = fontSize * 1.5 + (control is TextBox ? 8 : 0);
        return new ControlMeasurement(availableWidth, height);
    }
}
