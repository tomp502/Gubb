namespace Gubb.Styling;

internal enum TextEditorHighlightRoleColourKind : byte
{
    PaletteDefault,
    CurrentColor,
    Fixed
}

internal readonly record struct TextEditorHighlightRoleColour(
    TextEditorHighlightRoleColourKind Kind, RgbColor Colour)
{
    internal static TextEditorHighlightRoleColour PaletteDefault { get; } = new(TextEditorHighlightRoleColourKind.PaletteDefault, default);
    internal static TextEditorHighlightRoleColour CurrentColor { get; } = new(TextEditorHighlightRoleColourKind.CurrentColor, default);
    internal static TextEditorHighlightRoleColour Fixed(RgbColor colour) => new(TextEditorHighlightRoleColourKind.Fixed, colour);
}
