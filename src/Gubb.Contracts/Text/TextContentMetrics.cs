using Gubb.Styling;

namespace Gubb.Layout;

internal readonly record struct TextContentMetrics(double MinContentWidth, double MaxContentWidth, double LineHeight);
internal delegate TextContentMetrics TextContentMeasurer(string text, string? fontFamily, double fontSize, bool wrap,
    FontWeight weight = FontWeight.Normal, object? fontFamilyRequestIdentity = null);
