using Gubb.Rendering.Vulkan;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Drawing;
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
        var atlas = CreateAtlas(keys, null, 8, provider);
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
    public void PackPixelsKeepsTightMixedHeightFitAndEmptyGlyphCoverage()
    {
        GlyphKey[] keys = [new(0, 10, 16), new(0, 11, 16), new(0, 12, 16), new(0, 13, 16), new(0, 14, 16)];
        var bitmaps = new Dictionary<uint, GlyphBitmap>
        {
            [10] = new(5, 4, 0, 0, Enumerable.Range(1, 20).Select(value => (byte)value).ToArray()),
            [11] = new(2, 2, 0, 0, [21, 22, 23, 24]),
            [12] = new(5, 3, 0, 0, [25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39]),
            [13] = new(2, 1, 0, 0, [40, 41]),
            [14] = new(0, 0, 0, 0, [])
        };
        var provider = new FixtureTextProvider { Bitmaps = bitmaps };
        var atlas = CreateAtlas(keys, null, 11, provider);
        byte[] pixels = atlas.PackPixels();

        Assert.Multiple(() =>
        {
            Assert.That((atlas.Width, atlas.Height), Is.EqualTo((11, 11)),
                "First-occurrence order fits at the device limit while height sorting would need 14 pixels.");
            Assert.That(atlas.Glyphs.Keys, Is.EquivalentTo(keys));
            Assert.That(atlas.Glyphs[keys[^1]].Bitmap, Is.SameAs(bitmaps[14]));
            foreach (GlyphKey key in keys)
                Assert.That(atlas.Glyphs[key].Bitmap.Coverage, Is.EqualTo(bitmaps[key.Index].Coverage));
            Assert.That(pixels[0], Is.Zero, "Uncovered pixels, including glyph padding, stay zero.");
        });
    }

    [Test]
    public void PackPixelsChoosesShorterHeightOrderForMixedGlyphHeights()
    {
        GlyphKey[] keys = [new(0, 10, 16), new(0, 11, 16), new(0, 12, 16), new(0, 13, 16)];
        var bitmaps = new Dictionary<uint, GlyphBitmap>
        {
            [10] = new(2, 6, 0, 0, Enumerable.Repeat((byte)10, 12).ToArray()),
            [11] = new(2, 1, 0, 0, [11, 11]),
            [12] = new(2, 6, 0, 0, Enumerable.Repeat((byte)12, 12).ToArray()),
            [13] = new(2, 1, 0, 0, [13, 13])
        };
        var provider = new FixtureTextProvider { Bitmaps = bitmaps };
        var atlas = CreateAtlas(keys, null, 16, provider);
        byte[] pixels = atlas.PackPixels();

        Assert.Multiple(() =>
        {
            Assert.That((atlas.Width, atlas.Height), Is.EqualTo((10, 11)),
                "Sorting groups the two tall glyphs and saves five atlas rows.");
            foreach (GlyphKey key in keys)
            {
                AtlasGlyph glyph = atlas.Glyphs[key];
                byte marker = (byte)key.Index;
                Assert.That(pixels[glyph.Y * atlas.Width + glyph.X], Is.EqualTo(marker));
                Assert.That(pixels[glyph.Y * atlas.Width + glyph.X - 1], Is.Zero,
                    "The left padding for each placed bitmap stays zero.");
            }
        });
    }

    [Test]
    public void RebuildReusesMatchingProviderGlyphsWithoutRasterisingAgain()
    {
        var provider = new FixtureTextProvider();
        GlyphKey[] keys = [new(0, 10, 16), new(0, 11, 16)];
        var initial = CreateAtlas(keys, null, 8, provider);
        var rebuilt = CreateAtlas(keys, initial, 8, provider);

        Assert.That(provider.RasterizeCalls, Is.EqualTo(2));
        Assert.That(rebuilt.PackPixels(), Is.EqualTo(initial.PackPixels()));
    }

    [Test]
    public void RebuildReusesMatchingKeysAndRasterisesNewKeysOrChangedProvider()
    {
        var provider = new FixtureTextProvider();
        GlyphKey firstKey = new(0, 10, 16);
        GlyphKey secondKey = new(0, 11, 16);
        var initial = CreateAtlas([firstKey, secondKey], null, 8, provider);
        GlyphBitmap reusedBitmap = initial.Glyphs[firstKey].Bitmap;

        GlyphKey newIndex = new(0, 12, 16);
        GlyphKey newSize = new(0, 11, 24);
        var extended = CreateAtlas([firstKey, secondKey, newIndex, newSize], initial, 8, provider);

        Assert.That(provider.RasterizeCalls, Is.EqualTo(4),
            "only the new glyph index and size are rasterised with the same provider");
        Assert.That(extended.Glyphs[firstKey].Bitmap, Is.SameAs(reusedBitmap));
        Assert.That(extended.Glyphs[newIndex].Bitmap, Is.Not.SameAs(initial.Glyphs[secondKey].Bitmap));
        Assert.That(extended.Glyphs[newSize].Bitmap, Is.Not.SameAs(initial.Glyphs[secondKey].Bitmap));

        var changedProvider = new FixtureTextProvider { Marker = 9 };
        var changed = CreateAtlas([firstKey, secondKey, newIndex, newSize], extended, 8, changedProvider);

        Assert.That(changedProvider.RasterizeCalls, Is.EqualTo(4),
            "a changed provider cannot reuse bitmaps from the previous provider");
        Assert.That(changed.Glyphs[firstKey].Bitmap, Is.Not.SameAs(reusedBitmap));
        Assert.That(changed.Glyphs[secondKey].Bitmap.Coverage, Is.EqualTo(new byte[] { 9 }));
    }

    [Test]
    public void PreparedCoverageChecksResidentDigitsAndRebuildsAllKeysAfterALateMiss()
    {
        var provider = new FixtureTextProvider();
        PreparedTextLayout layout = Layout(10, 10, 11);
        GlyphKey[] residentKeys = [new(0, 10, 16 * 64), new(0, 11, 16 * 64), new(0, 99, 16 * 64)];
        var atlas = CreateAtlas(residentKeys, null, 8, provider);

        var residentCheck = new VulkanPaintResources.PreparedGlyphRequirements(atlas);
        residentCheck.Visit(layout, 1);
        Assert.That(residentCheck.Missing, Is.False,
            "Repeated resident digits keep the current atlas; no prepared-key collection is needed.");

        PreparedTextLayout lateMiss = Layout(10, 11, 12);
        var lateCheck = new VulkanPaintResources.PreparedGlyphRequirements(atlas);
        lateCheck.Visit(lateMiss, 1);
        Assert.That(lateCheck.Missing, Is.True);
        var required = new TextAtlas.RequiredGlyphs(atlas, 8, provider, null);
        var rebuilding = new VulkanPaintResources.PreparedGlyphRequirements(null, required);
        rebuilding.Visit(lateMiss, 1);
        TextAtlas rebuilt = required.Build();

        var rebuiltCheck = new VulkanPaintResources.PreparedGlyphRequirements(rebuilt);
        rebuiltCheck.Visit(lateMiss, 1);
        Assert.That(rebuiltCheck.Missing, Is.False);
        Assert.That(rebuilt.Glyphs.Keys, Is.EquivalentTo([new GlyphKey(0, 10, 16 * 64), new GlyphKey(0, 11, 16 * 64),
            new GlyphKey(0, 12, 16 * 64)]));
        Assert.That(provider.RasterizeCalls, Is.EqualTo(4), "Three initial glyphs and only the late new key are rasterised.");

        static PreparedTextLayout Layout(params uint[] glyphIndices) => new(16, glyphIndices.Length * 8, 18,
        [new PreparedTextLine(14, glyphIndices.Select(index =>
            new PreparedGlyph(index, 8, 0, 0, 0, FaceId: 0, LogicalFontSize: 16)).ToArray())]);
    }

    [Test]
    public void InlineCoverageSkipsHiddenGlyphsButRechecksOwnersAndVisibleKeys()
    {
        PreparedTextLayout layout = new(16, 16, 18,
        [new PreparedTextLine(14,
        [
            new PreparedGlyph(10, 8, 0, 0, 0, OwnerSlot: 0, FaceId: 0, LogicalFontSize: 16),
            new PreparedGlyph(99, 8, 0, 0, 0, OwnerSlot: 1, FaceId: 0, LogicalFontSize: 16)
        ])]);
        var hidden = new VulkanPreparedInlineText(layout, 1,
            [new RgbaColor(0, 0, 0, 255), new RgbaColor(0, 0, 0, 255)], [false, true]);
        var provider = new FixtureTextProvider();
        var atlas = CreateAtlas([new GlyphKey(0, 99, 16 * 64)], null, 8, provider);
        var hiddenCheck = new VulkanPaintResources.PreparedGlyphRequirements(atlas);
        hiddenCheck.Visit(hidden.Layout, hidden.Scale, hidden);
        Assert.That(hiddenCheck.Missing, Is.False,
            "A hidden inline glyph advances during drawing but has no atlas lookup.");

        VulkanPreparedInlineText revealed = hidden with { VisibleOwners = [true, true] };
        var revealedCheck = new VulkanPaintResources.PreparedGlyphRequirements(atlas);
        revealedCheck.Visit(revealed.Layout, revealed.Scale, revealed);
        Assert.That(revealedCheck.Missing, Is.True);
        var required = new TextAtlas.RequiredGlyphs(atlas, 8, provider, null);
        var rebuilding = new VulkanPaintResources.PreparedGlyphRequirements(null, required);
        rebuilding.Visit(revealed.Layout, revealed.Scale, revealed);
        TextAtlas rebuilt = required.Build();
        Assert.That(rebuilt.Glyphs.Keys, Is.EquivalentTo([new GlyphKey(0, 10, 16 * 64), new GlyphKey(0, 99, 16 * 64)]));
        var revealedAfterRebuild = new VulkanPaintResources.PreparedGlyphRequirements(rebuilt);
        revealedAfterRebuild.Visit(revealed.Layout, revealed.Scale, revealed);
        Assert.That(revealedAfterRebuild.Missing, Is.False);

        VulkanPreparedInlineText invalidColourOwner = hidden with { Palette = Array.Empty<RgbaColor>() };
        Assert.Throws<InvalidOperationException>(() =>
        {
            var invalid = new VulkanPaintResources.PreparedGlyphRequirements(atlas);
            invalid.Visit(invalidColourOwner.Layout, invalidColourOwner.Scale, invalidColourOwner);
        });
        VulkanPreparedInlineText invalidVisibilityOwner = hidden with { VisibleOwners = Array.Empty<bool>() };
        Assert.Throws<InvalidOperationException>(() =>
        {
            var invalid = new VulkanPaintResources.PreparedGlyphRequirements(atlas);
            invalid.Visit(invalidVisibilityOwner.Layout, invalidVisibilityOwner.Scale, invalidVisibilityOwner);
        });
    }

    [Test]
    public void EditorCoverageKeepsEveryVisibleRangeKeyEvenWhenGlyphHasNoInk()
    {
        var provider = new FixtureTextProvider();
        var atlas = CreateAtlas([new GlyphKey(0, 99, 16 * 64)], null, 8, provider);
        var line = new TextEditorLineGeometry(0, 1, 1, 14, 8, [0, 1], [0, 8],
            [new PreparedGlyph(11, 8, 0, 0, 0, FaceId: 0, LogicalFontSize: 16, HasGlyph: false)]);
        var geometry = new TextEditorGeometry(16, 18, 14, [line]);
        var editor = new VulkanTextEditor(geometry, 0, 0, 0, 0, new RgbaColor(0, 0, 0, 255),
            new RgbColor(0, 0, 0), true, 1);
        var check = new VulkanPaintResources.PreparedGlyphRequirements(atlas);

        PixelBounds bounds = new(0, 0, 20, 20);
        check.Visit(editor, bounds, bounds);

        Assert.That(check.Missing, Is.True,
            "Editor drawing looks up each visible range key even when the glyph has no ink.");
    }

    [Test]
    public void AtlasRejectsGlyphBitmapThatCannotFitTheDeviceLimit()
    {
        var provider = new FixtureTextProvider { Oversized = true };
        Assert.Throws<NotSupportedException>(() => CreateAtlas([new GlyphKey(0, 12, 16)], null, 8, provider));
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateAtlas([], null, 0, provider));
    }

    private static TextAtlas CreateAtlas(IEnumerable<GlyphKey> keys, TextAtlas? previous, int maximumDimension,
        ITextProvider provider, ITextProvider? editorProvider = null)
    {
        var required = new TextAtlas.RequiredGlyphs(previous, maximumDimension, provider, editorProvider);
        foreach (GlyphKey key in keys) required.Add(key);
        return required.Build();
    }

    private sealed class FixtureTextProvider : ITextProvider
    {
        internal bool Oversized { get; init; }
        internal byte Marker { get; init; } = 5;
        internal IReadOnlyDictionary<uint, GlyphBitmap>? Bitmaps { get; init; }
        internal int RasterizeCalls { get; private set; }
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default) => Empty;
        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) => 0;
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Empty;
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = default) => Empty;
        public GlyphBitmap Rasterize(uint glyph, int size26Dot6, int faceId = 0, bool italic = false)
        {
            RasterizeCalls++;
            if (Bitmaps is not null && Bitmaps.TryGetValue(glyph, out GlyphBitmap? bitmap))
                return bitmap;

            return Oversized
                ? new GlyphBitmap(8, 1, 0, 0, new byte[8])
                : glyph == 10
                    ? new GlyphBitmap(2, 2, 0, 0, [1, 2, 3, 4])
                    : new GlyphBitmap(1, 1, 0, 0, [Marker]);
        }
        public void Dispose() { }
        private static ShapedText Empty => new(0, 0, 0, []);
    }
}
