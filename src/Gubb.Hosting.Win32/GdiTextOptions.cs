using Gubb.Styling;

namespace Gubb.Hosting.Win32;

internal sealed record GdiTextOptions(
    string Text,
    string? FontFamily,
    double FontSize,
    byte ForegroundR,
    byte ForegroundG,
    byte ForegroundB,
    TextAlignment Alignment = TextAlignment.Left,
    FontWeight FontWeight = FontWeight.Normal,
    bool VerticalCenter = false,
    bool Italic = false)
{
    internal GdiTextOptions Validate()
    {
        ArgumentNullException.ThrowIfNull(Text);
        if (Text.Contains('\0'))
        {
            throw new ArgumentException("Text cannot contain a NUL character.", nameof(Text));
        }

        if (!double.IsFinite(FontSize) || FontSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(FontSize), "Font size must be positive and finite.");
        }

        return this;
    }
}
