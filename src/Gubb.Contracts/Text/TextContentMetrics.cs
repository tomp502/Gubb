using Gubb.Styling;

namespace Gubb.Layout;

internal readonly record struct TextBaselineMetrics(double Top, double Centered, double LineHeight);

internal readonly record struct TextContentMetrics(double MinContentWidth, double MaxContentWidth, double LineHeight,
    TextBaselineMetrics? Baseline = null);
internal delegate TextContentMetrics TextContentMeasurer(string text, string? fontFamily, double fontSize, bool wrap,
    FontWeight weight = FontWeight.Normal, object? fontFamilyRequestIdentity = null, bool includeBaseline = false);
