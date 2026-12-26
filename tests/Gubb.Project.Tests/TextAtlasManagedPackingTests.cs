using Gubb.Rendering.Vulkan;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.TextLayout;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class TextAtlasManagedPackingTests
{
    [Test]
    public void PackPixelsPlacesCoverageAndLeavesPaddingZeroed()
    {
        var provider = new FixtureTextProvider();
        GlyphKey[] keys = [new(0, 10, 16), new(0, 11, 16)];
        var atlas = new TextAtlas(keys, null, 8, provider);
        byte[] pixels = atlas.PackPixels();

        Assert.Multiple(() =>
        {
            Assert.That((atlas.Width, atlas.Height), Is.EqualTo((6, 7)));
            Assert.That(pixels, Has.Length.EqualTo(42));
            Assert.That(pixels[1 * atlas.Width + 1], Is.EqualTo(1));
            Assert.That(pixels[1 * atlas.Width + 2], Is.EqualTo(2));
            Assert.That(pixels[2 * atlas.Width + 1], Is.EqualTo(3));
            Assert.That(pixels[2 * atlas.Width + 2], Is.EqualTo(4));
            Assert.That(pixels[5 * atlas.Width + 1], Is.EqualTo(5));
            Assert.That(pixels[0], Is.Zero);
        });
    }

    [Test]
    public void RebuildReusesMatchingProviderGlyphsWithoutRasterisingAgain()
    {
        var provider = new FixtureTextProvider();
        GlyphKey[] keys = [new(0, 10, 16), new(0, 11, 16)];
        var initial = new TextAtlas(keys, null, 8, provider);
        var rebuilt = new TextAtlas(keys, initial, 8, provider);

        Assert.That(provider.RasterizeCalls, Is.EqualTo(2));
        Assert.That(rebuilt.PackPixels(), Is.EqualTo(initial.PackPixels()));
    }

    [Test]
    public void AtlasRejectsGlyphBitmapThatCannotFitTheDeviceLimit()
    {
        var provider = new FixtureTextProvider { Oversized = true };
        Assert.Throws<NotSupportedException>(() => new TextAtlas([new GlyphKey(0, 12, 16)], null, 8, provider));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextAtlas([], null, 0, provider));
    }

    private sealed class FixtureTextProvider : ITextProvider
    {
        internal bool Oversized { get; init; }
        internal int RasterizeCalls { get; private set; }
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal) => Empty;
        public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal) => 0;
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Empty;
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = FontWeight.Normal) => Empty;
        public GlyphBitmap Rasterize(uint glyph, int size26Dot6, int faceId = 0, bool italic = false)
        {
            RasterizeCalls++;
            return Oversized
                ? new GlyphBitmap(8, 1, 0, 0, new byte[8])
                : glyph == 10
                    ? new GlyphBitmap(2, 2, 0, 0, [1, 2, 3, 4])
                    : new GlyphBitmap(1, 1, 0, 0, [5]);
        }
        public void Dispose() { }
        private static ShapedText Empty => new(0, 0, 0, []);
    }
}
