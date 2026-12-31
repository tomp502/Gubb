using Gubb.TextLayout;
using Gubb.Rendering.Text;
using Gubb.Drawing;

namespace Gubb.Rendering.Vulkan;

internal readonly record struct TextKey(string Text, int Size, string? FontFamily = null, Gubb.Styling.FontWeight Weight = default, bool Italic = false, TextSpacing Spacing = default)
{
    internal static TextKey From(VulkanText text) => new(text.Text, PhysicalSize(text.FontSize), text.FontFamily, text.Weight, text.Italic, text.Spacing);
    internal static TextKey From(VulkanEditableLine line) => new(line.Text, PhysicalSize(line.FontSize), line.FontFamily, line.Weight, Spacing: line.Spacing);

    private static int PhysicalSize(double size)
    {
        double size26 = Math.Round(size * 64d);
        if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue)
            throw new NotSupportedException("The physical font size is outside the proof's raster range.");
        return (int)size26;
    }
}

internal readonly record struct GlyphKey(int FaceId, uint Index, int Size, bool Italic = false);
internal sealed record AtlasGlyph(GlyphBitmap Bitmap, int X, int Y);

// Bitmap coverage and atlas placement stay together; shaped text runs live in the renderer.
internal sealed class TextAtlas
{
    internal Dictionary<GlyphKey, AtlasGlyph> Glyphs { get; } = [];
    internal int Width { get; }
    internal int Height { get; }
    internal int MaximumDimension { get; }
    internal ITextProvider? Provider { get; }
    internal ITextProvider? EditorProvider { get; }

    internal sealed class RequiredGlyphs
    {
        private readonly Dictionary<GlyphKey, GlyphBitmap> _bitmaps = [];
        private readonly TextAtlas? _previous;
        private readonly int _maximumDimension;
        private readonly ITextProvider? _provider;
        private readonly ITextProvider? _editorProvider;

        internal RequiredGlyphs(TextAtlas? previous, int maximumDimension, ITextProvider? provider,
            ITextProvider? editorProvider)
        {
            _previous = previous;
            _maximumDimension = maximumDimension;
            _provider = provider;
            _editorProvider = editorProvider;
        }

        internal void Add(GlyphKey key)
        {
            if (_bitmaps.ContainsKey(key)) return;
            if (_previous is not null && ReferenceEquals(_previous.Provider, _provider) &&
                ReferenceEquals(_previous.EditorProvider, _editorProvider) &&
                _previous.Glyphs.TryGetValue(key, out AtlasGlyph? glyph))
            {
                _bitmaps.Add(key, glyph.Bitmap);
                return;
            }

            ITextProvider? provider = HarfBuzzFreeTypeTextProvider.IsJetBrainsMonoFaceId(key.FaceId)
                ? _editorProvider
                : _provider;
            _bitmaps.Add(key, provider?.Rasterize(key.Index, key.Size, key.FaceId, key.Italic)
                ?? throw new NotSupportedException($"Text font face {key.FaceId} is unavailable."));
        }

        internal TextAtlas Build() => new(_bitmaps, _maximumDimension, _provider, _editorProvider);
    }

    private TextAtlas(Dictionary<GlyphKey, GlyphBitmap> bitmaps, int maximumDimension,
        ITextProvider? provider = null, ITextProvider? editorProvider = null)
    {
        if (maximumDimension < 1) throw new ArgumentOutOfRangeException(nameof(maximumDimension));
        MaximumDimension = maximumDimension;
        Provider = provider;
        EditorProvider = editorProvider;
        int widest = 1;
        long area = 1;
        foreach (GlyphBitmap bitmap in bitmaps.Values)
        {
            if (bitmap.Width == 0 || bitmap.Height == 0) continue;
            widest = Math.Max(widest, checked(bitmap.Width + 2));
            if (bitmap.Height + 2 > maximumDimension) throw new NotSupportedException("A glyph exceeds the device's atlas image limit.");
            area += (long)(bitmap.Width + 2) * (bitmap.Height + 2);
        }
        if (widest > maximumDimension) throw new NotSupportedException("A glyph exceeds the device's atlas image limit.");
        int width = Math.Min(maximumDimension, Math.Max(widest,
            (int)Math.Min(maximumDimension, Math.Ceiling(Math.Sqrt(area)))));

        KeyValuePair<GlyphKey, GlyphBitmap>[] heightSortedBitmaps = bitmaps.ToArray();
        Array.Sort(heightSortedBitmaps, static (left, right) =>
        {
            int heightOrder = right.Value.Height.CompareTo(left.Value.Height);
            return heightOrder != 0 ? heightOrder : right.Value.Width.CompareTo(left.Value.Width);
        });

        int height;
        while (true)
        {
            // Tall glyphs often pack better together, but sorting can split a row that used to fit.
            int originalHeight = Pack(bitmaps, width, placeGlyphs: false);
            int sortedHeight = Pack(heightSortedBitmaps, width, placeGlyphs: false);

            if (originalHeight <= maximumDimension && originalHeight <= sortedHeight)
            {
                height = Pack(bitmaps, width, placeGlyphs: true);
                break;
            }

            if (sortedHeight <= maximumDimension)
            {
                height = Pack(heightSortedBitmaps, width, placeGlyphs: true);
                break;
            }

            if (width == maximumDimension)
                throw new NotSupportedException("The frame's glyphs exceed the device's atlas image limit.");

            width = (int)Math.Min(maximumDimension, (long)width * 2);
        }

        Width = width;
        Height = height;
    }

    private int Pack(IEnumerable<KeyValuePair<GlyphKey, GlyphBitmap>> bitmaps, int width, bool placeGlyphs)
    {
        int x = 0;
        int y = 0;
        int rowHeight = 0;

        foreach (var (key, bitmap) in bitmaps)
        {
            if (bitmap.Width == 0 || bitmap.Height == 0)
            {
                if (placeGlyphs)
                    Glyphs.Add(key, new(bitmap, 0, 0));

                continue;
            }

            if (x + bitmap.Width + 2 > width)
            {
                x = 0;
                y = checked(y + rowHeight);
                rowHeight = 0;
            }

            if (placeGlyphs)
                Glyphs.Add(key, new(bitmap, x + 1, y + 1));

            x = checked(x + bitmap.Width + 2);
            rowHeight = Math.Max(rowHeight, bitmap.Height + 2);
        }

        return Math.Max(1, checked(y + rowHeight));
    }

    internal byte[] PackPixels()
    {
        byte[] pixels = new byte[checked(Width * Height)];
        foreach (var glyph in Glyphs.Values)
        {
            for (int row = 0; row < glyph.Bitmap.Height; row++)
                glyph.Bitmap.Coverage.AsSpan(row * glyph.Bitmap.Width, glyph.Bitmap.Width)
                    .CopyTo(pixels.AsSpan((glyph.Y + row) * Width + glyph.X, glyph.Bitmap.Width));
        }
        return pixels;
    }

}
