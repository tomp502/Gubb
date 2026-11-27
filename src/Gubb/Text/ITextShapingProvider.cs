using Gubb.Styling;

namespace Gubb.TextLayout;

internal readonly record struct ShapedGlyph(uint Index, float XAdvance, float YAdvance, float XOffset, float YOffset,
    int Cluster = 0, int FaceId = 0);

internal sealed record ShapedText(float Ascender, float Descender, float LineGap, ShapedGlyph[] Glyphs);

// Font selection and shaping are shared by renderers; rasterisation stays renderer-specific.
internal interface ITextShapingProvider : IDisposable
{
    ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal);
    int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal);
    ShapedText ShapeResolved(string text, int size26Dot6, int faceId);
    ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = FontWeight.Normal);
}
