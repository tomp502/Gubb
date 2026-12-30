using System.Text;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CustomDrawingImageForegroundTests
{
    private static readonly RgbaColor FirstForeground = new(210, 35, 45, 255);
    private static readonly RgbaColor SecondForeground = new(25, 70, 220, 255);
    private static readonly RgbaColor TranslucentForeground = new(210, 35, 45, 128);
    private static readonly RgbaColor InitialControlColour = new(30, 180, 60, 255);
    private static readonly RgbaColor UpdatedControlColour = new(180, 35, 190, 255);
    private static readonly RgbColor FixedSvgColour = new(12, 160, 210);

    [Test]
    public void DrawImageCapturesPerCallForegroundAndTintWithoutChangingOtherDrawsOrFrames()
    {
        SvgImage svg = SvgImage.LoadSvg(Encoding.UTF8.GetBytes($"""
            <svg xmlns="http://www.w3.org/2000/svg" width="10" height="10" viewBox="0 0 10 10">
              <path d="M0 0h5v10H0z" fill="currentColor"/>
              <path d="M5 0h5v10H5z" fill="#{FixedSvgColour.R:X2}{FixedSvgColour.G:X2}{FixedSvgColour.B:X2}"/>
            </svg>
            """));
        var sourcePng = new DecodedRasterImage(2, 1,
            [10, 20, 30, 100, 40, 50, 60, 255]);
        RasterImage png = RasterImage.FromDecoded(sourcePng);
        using var root = new UiRoot();
        var control = new ImageDrawingControl(svg, png);
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(90));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        control.LocalStyle.Set(StyleProperties.Color, InitialControlColour);
        root.AddChild(control);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 90, 10);
        coordinator.Update(viewport);
        using ControlFrame firstFrame = coordinator.Capture();
        CustomDrawImage[] firstImages = Images(firstFrame, control);

        Assert.That(firstImages, Has.Length.EqualTo(9));
        AssertSvgColours(firstImages[0].Image, FirstForeground);
        AssertSvgColours(firstImages[1].Image, SecondForeground);
        AssertSvgColours(firstImages[2].Image, InitialControlColour);
        AssertPngPixels(firstImages[3].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(firstImages[4].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(firstImages[5].Image,
            [FirstForeground.R, FirstForeground.G, FirstForeground.B, 100,
             FirstForeground.R, FirstForeground.G, FirstForeground.B, 255]);
        AssertPngPixels(firstImages[6].Image,
            [TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 50,
             TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 128]);
        AssertSvgPixels(firstImages[7].Image, TranslucentForeground,
            new RgbaColor(FixedSvgColour.R, FixedSvgColour.G, FixedSvgColour.B, 255));
        AssertSvgPixels(firstImages[8].Image, TranslucentForeground, TranslucentForeground);
        Assert.That(sourcePng.RgbaPixels.ToArray(), Is.EqualTo([10, 20, 30, 100, 40, 50, 60, 255]),
            "Tinting must not mutate artwork that the next call or frame will use.");

        control.LocalStyle.Set(StyleProperties.Color, UpdatedControlColour);
        coordinator.Update(viewport);
        using ControlFrame secondFrame = coordinator.Capture();
        CustomDrawImage[] secondImages = Images(secondFrame, control);

        AssertSvgColours(secondImages[0].Image, FirstForeground);
        AssertSvgColours(secondImages[1].Image, SecondForeground);
        AssertSvgColours(secondImages[2].Image, UpdatedControlColour);
        AssertSvgPixels(secondImages[7].Image, TranslucentForeground,
            new RgbaColor(FixedSvgColour.R, FixedSvgColour.G, FixedSvgColour.B, 255));
        AssertSvgPixels(secondImages[8].Image, TranslucentForeground, TranslucentForeground);
        AssertSvgColours(firstImages[2].Image, InitialControlColour);
        AssertPngPixels(firstImages[3].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(secondImages[3].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(secondImages[5].Image,
            [FirstForeground.R, FirstForeground.G, FirstForeground.B, 100,
             FirstForeground.R, FirstForeground.G, FirstForeground.B, 255]);
        AssertPngPixels(secondImages[6].Image,
            [TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 50,
             TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 128]);
    }

    [Test]
    public void PolylineRasterizerBlendsBendsAndReversalsOnceAndKeepsRoundCaps()
    {
        var translucent = new RgbaColor(220, 40, 60, 128);
        StrokeTile[] bend = RasterizePolyline([(10, 10), (30, 10), (30, 30)], 0, 0, 1, 4,
            translucent, new LogicalBounds(0, 0, 40, 40));
        StrokeTile[] reversal = RasterizePolyline([(5, 12), (35, 12), (5, 12)], 0, 0, 1, 4,
            translucent, new LogicalBounds(0, 0, 40, 24));
        StrokeTile[] caps = RasterizePolyline([(10, 10), (20, 10)], 0, 0, 1, 4,
            new RgbaColor(30, 80, 190, 255), new LogicalBounds(0, 0, 30, 20));
        StrokeTile[] boundary = RasterizePolyline([(5, 10.0625), (25, 10.0625)], 0, 0, 1, 2,
            new RgbaColor(30, 80, 190, 255), new LogicalBounds(0, 0, 30, 20));

        Assert.That(AlphaAt(bend, 30, 10), Is.EqualTo(128));
        Assert.That(AlphaAt(reversal, 20, 12), Is.EqualTo(128));
        Assert.That(AlphaAt(caps, 8, 10), Is.GreaterThan(0));
        Assert.That(AlphaAt(caps, 7, 10), Is.Zero);
        Assert.That(AlphaAt(boundary, 10, 9), Is.EqualTo(255));
    }

    [Test]
    public void PolylineRasterizerClipsFractionalDiagonalAndAppliesOriginBeforeScale()
    {
        StrokeTile[] clipped = RasterizePolyline([(-20, 10), (120, 66)], 0, 0, 1, 2,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 100, 80));
        StrokeTile[] transformed = RasterizePolyline([(1, 1), (5, 5)], 2, 3, 2, 0.5,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 20, 20));
        StrokeTile[] fractionalScale = RasterizePolyline([(1.25, 1.25), (6.5, 6.5)], 0.25, -0.25, 1.5, 1,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 20, 20));
        StrokeTile[] thin = RasterizePolyline([(2, 15), (18, 15)], 0, 0, 1, 0.5,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 20, 20));
        StrokeTile[] thinHorizontal = RasterizePolyline([(2, 10), (18, 10)], 0, 0, 1, 0.1,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 20, 20));
        StrokeTile[] thinVertical = RasterizePolyline([(10, 2), (10, 18)], 0, 0, 1, 0.1,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 20, 20));
        StrokeTile[] invisible = RasterizePolyline([(40, 40), (50, 50)], 0, 0, 1, 2,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 12, 12));
        StrokeTile[] oneAndHalfScale = RasterizePolyline([(-20, 10), (120, 66)], 0, 0, 1.5, 2,
            new RgbaColor(20, 130, 210, 255), new LogicalBounds(0, 0, 150, 120));

        Assert.That(AlphaAt(clipped, 0, 18), Is.GreaterThan(0));
        Assert.That(AlphaAt(clipped, 99, 58), Is.GreaterThan(0));
        Assert.That(AlphaAt(clipped, 0, 10), Is.Zero);
        Assert.That(AlphaAt(clipped, 99, 66), Is.Zero);
        Assert.That(AlphaAt(oneAndHalfScale, 0, 27), Is.GreaterThan(0));
        Assert.That(AlphaAt(oneAndHalfScale, 149, 87), Is.GreaterThan(0));
        Assert.That(AlphaAt(oneAndHalfScale, 0, 15), Is.Zero);
        Assert.That(AlphaAt(oneAndHalfScale, 149, 99), Is.Zero);
        Assert.That(AlphaAt(transformed, 6, 8), Is.GreaterThan(0));
        Assert.That(AlphaAt(transformed, 4, 5), Is.Zero);
        Assert.That(AlphaAt(fractionalScale, 2, 1), Is.GreaterThan(0));
        Assert.That(AlphaAt(thin, 10, 14), Is.GreaterThan(0));
        Assert.That(AlphaAt(thinHorizontal, 10, 9) + AlphaAt(thinHorizontal, 10, 10), Is.InRange(24, 27));
        Assert.That(AlphaAt(thinVertical, 9, 10) + AlphaAt(thinVertical, 10, 10), Is.InRange(24, 27));
        Assert.That(invisible, Is.Empty);
    }

    [Test]
    public void PolylineRasterizerKeepsDiagonalCoverageAcrossTileBandBoundary()
    {
        StrokeTile[] diagonal = RasterizePolyline([(0, 0), (200, 200)], 0, 0, 1, 1,
            new RgbaColor(60, 110, 200, 255), new LogicalBounds(0, 0, 200, 200));

        byte beforeBoundary = AlphaAt(diagonal, 63, 63);
        byte afterBoundary = AlphaAt(diagonal, 64, 64);
        byte inBand = AlphaAt(diagonal, 100, 100);
        Assert.That(beforeBoundary, Is.GreaterThan(0));
        Assert.That(afterBoundary, Is.EqualTo(beforeBoundary));
        Assert.That(inBand, Is.EqualTo(beforeBoundary));
    }

    [Test]
    public void PolylineRasterizerKeepsPaintsIndependentAndBoundsSparseDiagonalTiles()
    {
        Polyline line = new([new LogicalPoint(10, 10), new LogicalPoint(10_010, 10_010)]);
        var clip = new LogicalBounds(0, 0, 1920, 1080);
        StrokeRun firstRun = CapturePolyline(line, 0, 0, 1, 1, new RgbaColor(210, 30, 40, 128), clip);
        StrokeTile[] second = RasterizePolyline(line, 0, 0, 1, 1,
            new RgbaColor(20, 60, 220, 128), clip);
        Polyline series = new([
            new LogicalPoint(0, 0), new LogicalPoint(180, 340), new LogicalPoint(420, 250),
            new LogicalPoint(690, 620), new LogicalPoint(1_150, 700)]);
        StrokeRun seriesRun = CapturePolyline(series, 14.25, 9.5, 1.5, 1.25,
            new RgbaColor(30, 150, 80, 180), clip);
        StrokeRun denseDashedSeriesRun = CapturePolyline(series, 14.25, 9.5, 1.5, 1.25,
            new RgbaColor(30, 150, 80, 180), clip, dashLength: 2, gapLength: 2);
        long fullBitmapBytes = (long)clip.Width * (long)clip.Height * 4;
        long solidSeriesPaintedBytes = CountPaintedBytes(seriesRun.Tiles);
        long denseDashedPaintedBytes = CountPaintedBytes(denseDashedSeriesRun.Tiles);

        TestContext.Progress.WriteLine(
            $"Sparse diagonal: {firstRun.Tiles.Length} images, {firstRun.SubmittedBytes} submitted RGBA bytes, " +
            $"{firstRun.AllocatedBytes} managed bytes allocated during Draw; full bitmap {fullBitmapBytes} bytes.");
        TestContext.Progress.WriteLine(
            $"Translated series: {seriesRun.Tiles.Length} images, {seriesRun.SubmittedBytes} submitted RGBA bytes, " +
            $"{seriesRun.AllocatedBytes} managed bytes allocated during Draw; full bitmap {fullBitmapBytes} bytes.");
        TestContext.Progress.WriteLine(
            $"Dense dashed translated series (2 on, 2 off): {denseDashedSeriesRun.Tiles.Length} images, " +
            $"{denseDashedSeriesRun.SubmittedBytes} submitted RGBA bytes, " +
            $"{denseDashedSeriesRun.AllocatedBytes} managed bytes allocated during Draw; " +
            $"{denseDashedPaintedBytes} painted RGBA bytes; full bitmap {fullBitmapBytes} bytes.");

        Assert.That(firstRun.SubmittedBytes, Is.LessThan(fullBitmapBytes));
        Assert.That(seriesRun.SubmittedBytes, Is.LessThan(fullBitmapBytes));
        Assert.That(denseDashedSeriesRun.SubmittedBytes, Is.LessThan(fullBitmapBytes));
        Assert.That(denseDashedPaintedBytes, Is.GreaterThan(0));
        Assert.That(denseDashedPaintedBytes, Is.LessThan(solidSeriesPaintedBytes),
            "The dash gaps should leave fewer painted pixels than the same solid series.");
        byte firstDiagonalAlpha = AlphaAt(firstRun.Tiles, 100, 100);
        Assert.That(firstDiagonalAlpha, Is.GreaterThan(0));
        Assert.That(firstDiagonalAlpha, Is.LessThanOrEqualTo(128));
        Assert.That(AlphaAt(second, 100, 100), Is.EqualTo(firstDiagonalAlpha));
        Assert.That(PixelAt(firstRun.Tiles, 100, 100).R, Is.EqualTo(210));
        Assert.That(PixelAt(firstRun.Tiles, 100, 100).G, Is.EqualTo(30));
        Assert.That(PixelAt(firstRun.Tiles, 100, 100).B, Is.EqualTo(40));
        Assert.That(PixelAt(second, 100, 100).R, Is.EqualTo(20));
        Assert.That(PixelAt(second, 100, 100).G, Is.EqualTo(60));
        Assert.That(PixelAt(second, 100, 100).B, Is.EqualTo(220));
    }

    [Test]
    public void PolylineRasterizerMapsFullAffineStrokeGeometry()
    {
        var transform = new DrawingTransform(-1.5, 0.4, 0.7, 2, 30, 8);
        StrokeTile[] transformed = RasterizePolyline([(2, 2), (12, 2)], 0, 0, 1, 2,
            new RgbaColor(70, 150, 230, 255), new LogicalBounds(0, 0, 50, 40), transform);
        LogicalPoint mappedMiddle = transform.Map(new LogicalPoint(7, 2));
        StrokeTile[] stretched = RasterizePolyline([(2, 2), (12, 2)], 0, 0, 1, 2,
            new RgbaColor(70, 150, 230, 255), new LogicalBounds(0, 0, 20, 12), DrawingTransform.Scale(1, 2));

        Assert.That(AlphaAt(transformed, (int)Math.Floor(mappedMiddle.X), (int)Math.Floor(mappedMiddle.Y)),
            Is.GreaterThan(0));
        Assert.That(AlphaAt(stretched, 7, 5), Is.GreaterThan(0),
            "The transformed stroke reaches beyond the unscaled half-width.");
    }

    [Test]
    public void PolylineRasterizerCarriesFlatDashesAcrossBendsAndCollinearPoints()
    {
        var colour = new RgbaColor(180, 60, 35, 255);
        StrokeTile[] bent = RasterizePolyline([(0, 0), (6, 0), (6, 18)], 0, 0, 1, 1,
            colour, new LogicalBounds(-2, -2, 12, 24), dashLength: 8, gapLength: 4);
        StrokeTile[] withCollinearPoint = RasterizePolyline([(0, 0), (3, 0), (6, 0), (6, 18)], 0, 0, 1, 1,
            colour, new LogicalBounds(-2, -2, 12, 24), dashLength: 8, gapLength: 4);
        StrokeTile[] collinearDashEnd = RasterizePolyline([(0, 0), (7, 0), (20, 0)], 0, 0, 1, 6,
            colour, new LogicalBounds(-2, -5, 24, 10), dashLength: 8, gapLength: 4);
        StrokeTile[] turnedDashEnd = RasterizePolyline([(0, 0), (7, 0), (7, 14)], 0, 0, 1, 6,
            colour, new LogicalBounds(-3, -5, 14, 20), dashLength: 8, gapLength: 4);
        StrokeTile[] shortBends = RasterizePolyline([(0, 0), (3, 0), (3, 2), (20, 2)], 0, 0, 1, 6,
            colour, new LogicalBounds(-3, -5, 26, 12), dashLength: 8, gapLength: 4);
        StrokeTile[] partialFinalDash = RasterizePolyline([(0, 0), (5, 0), (5, 0)], 0, 0, 1, 2,
            colour, new LogicalBounds(-2, -4, 12, 8), dashLength: 8, gapLength: 4);
        StrokeTile[] clippedDashes = RasterizePolyline([(-100, 0), (6, 0), (6, 18)], 0, 0, 1, 1,
            colour, new LogicalBounds(0, -2, 12, 24), dashLength: 8, gapLength: 4);
        StrokeTile[] fullDashes = RasterizePolyline([(-100, 0), (6, 0), (6, 18)], 0, 0, 1, 1,
            colour, new LogicalBounds(-110, -2, 130, 24), dashLength: 8, gapLength: 4);

        Assert.That(AlphaAt(bent, 4, 0), Is.GreaterThan(0));
        Assert.That(AlphaAt(bent, 6, 1), Is.GreaterThan(0));
        Assert.That(AlphaAt(bent, 6, 4), Is.Zero);
        Assert.That(AlphaAt(bent, 6, 8), Is.GreaterThan(0));
        for (int y = -2; y < 22; y++)
        for (int x = -2; x < 10; x++)
            Assert.That(AlphaAt(withCollinearPoint, x, y), Is.EqualTo(AlphaAt(bent, x, y)),
                $"Collinear insertion changed pixel ({x},{y}).");

        Assert.That(AlphaAt(partialFinalDash, 4, 0), Is.GreaterThan(0));
        Assert.That(AlphaAt(partialFinalDash, 5, 0), Is.Zero,
            "A truncated final dash must keep its flat end instead of gaining a round cap.");
        Assert.That(AlphaAt(collinearDashEnd, 7, 0), Is.GreaterThan(0));
        Assert.That(AlphaAt(collinearDashEnd, 9, 0), Is.Zero,
            "A dash ending after a collinear vertex keeps its flat end at x=8.");
        Assert.That(AlphaAt(turnedDashEnd, 8, 2), Is.Zero,
            "A dash ending at the bend does not round into the sector beyond its outgoing segment.");
        Assert.That(AlphaAt(shortBends, 5, -1), Is.GreaterThan(0),
            "Short dash pieces on both sides of the first bend fill its outside join sector.");
        Assert.That(AlphaAt(shortBends, 1, 4), Is.GreaterThan(0),
            "Short dash pieces on both sides of the second bend fill its outside join sector.");
        for (int y = -2; y < 22; y++)
        for (int x = 0; x < 12; x++)
            Assert.That(AlphaAt(clippedDashes, x, y), Is.EqualTo(AlphaAt(fullDashes, x, y)),
                $"Clipping restarted the dash phase at ({x},{y}).");
    }

    [Test]
    public void PolylineRasterizerKeepsDashBoundaryWhenClippedApproachRoundsToCurrentDistance()
    {
        var points = new (double X, double Y)[] { (-101, 6.2), (-101, 10.2), (99, 10.2) };
        var colour = new RgbaColor(180, 60, 35, 255);
        var visible = new LogicalBounds(0, 0, 50, 30);
        var full = new LogicalBounds(-110, 0, 160, 30);
        StrokeTile[] clipped = RasterizePolyline(points, 0, 0, 1, 2, colour, visible,
            dashLength: 8, gapLength: 4);
        StrokeTile[] fullRoute = RasterizePolyline(points, 0, 0, 1, 2, colour, full,
            dashLength: 8, gapLength: 4);

        Assert.That(AlphaAt(clipped, 1, 10), Is.Zero,
            "The clipped route preserves the gap phase after 105 path units to the visible edge.");
        Assert.That(AlphaAt(clipped, 5, 10), Is.GreaterThan(0),
            "The clipped route paints the dash following the gap at the expected phase.");
        Assert.That(AlphaAt(clipped, 12, 10), Is.Zero,
            "The clipped route reaches the next gap without restarting its dash phase.");

        for (int y = 0; y < 30; y++)
        for (int x = 0; x < 50; x++)
            Assert.That(AlphaAt(clipped, x, y), Is.EqualTo(AlphaAt(fullRoute, x, y)),
                $"Clipping changed dash coverage at ({x},{y}).");
    }

    [Test]
    public void PolylineRasterizerFillsCompoundContoursWithNonZeroWinding()
    {
        Polyline outer = new([
            new LogicalPoint(-5, 2), new LogicalPoint(15, 2), new LogicalPoint(15, 8),
            new LogicalPoint(8, 8), new LogicalPoint(8, 12), new LogicalPoint(15, 12),
            new LogicalPoint(15, 18), new LogicalPoint(-5, 18)
        ]);
        Polyline oppositeHole = new([
            new LogicalPoint(3, 7), new LogicalPoint(3, 13), new LogicalPoint(7, 13), new LogicalPoint(7, 7)
        ]);
        Polyline sameWindingHole = new([
            new LogicalPoint(3, 7), new LogicalPoint(7, 7), new LogicalPoint(7, 13), new LogicalPoint(3, 13)
        ]);
        var colour = new RgbaColor(30, 120, 190, 128);
        var clip = new LogicalBounds(0, 0, 10, 20);
        StrokeTile[] withHole = FillContours([outer, oppositeHole], 0, 0, 1, colour, clip);
        StrokeTile[] sameDirection = FillContours([outer, sameWindingHole], 0, 0, 1, colour, clip);
        Polyline[] reversed = [
            new Polyline(outer.Points.ToArray().Reverse().ToArray()),
            new Polyline(oppositeHole.Points.ToArray().Reverse().ToArray())
        ];
        StrokeTile[] reversedTogether = FillContours(reversed, 0, 0, 1, colour, clip);

        Assert.That(AlphaAt(withHole, 1, 5), Is.EqualTo(128));
        Assert.That(AlphaAt(withHole, 4, 10), Is.Zero);
        Assert.That(AlphaAt(withHole, 1, 17), Is.EqualTo(128));
        Assert.That(AlphaAt(withHole, 9, 10), Is.Zero, "The concave contour must retain its indentation.");
        Assert.That(AlphaAt(sameDirection, 4, 10), Is.EqualTo(128));
        Assert.That(AlphaAt(reversedTogether, 1, 5), Is.EqualTo(128));
        Assert.That(AlphaAt(reversedTogether, 4, 10), Is.Zero);
        Assert.That(AlphaAt(reversedTogether, 9, 10), Is.Zero,
            "Reversing the concave contour and its hole preserves the notch and non-zero winding.");
    }

    [Test]
    public void PolylineRasterizerFillsTwoHolesAcrossReflectedClippedScaleAndClosureForms()
    {
        Polyline outer = new([
            new LogicalPoint(-10, 2), new LogicalPoint(30, 2),
            new LogicalPoint(30, 14), new LogicalPoint(-10, 14)
        ]);
        Polyline firstHole = new([
            new LogicalPoint(0, 4), new LogicalPoint(0, 7),
            new LogicalPoint(6, 7), new LogicalPoint(6, 4)
        ]);
        Polyline secondHole = new([
            new LogicalPoint(-8, 9), new LogicalPoint(-8, 12),
            new LogicalPoint(-2, 12), new LogicalPoint(-2, 9)
        ]);
        Polyline[] openContours = [outer, firstHole, secondHole];
        Polyline[] closedContours = openContours.Select(CloseContour).ToArray();
        var reflection = new DrawingTransform(-1, 0, 0, 1, 10, 0);

        AssertTwoHoleFill(openContours, closedContours, reflection, scale: 1,
            originX: 1, originY: 2, clip: new LogicalBounds(0, 0, 20, 20),
            firstHolePoint: (8, 7), secondHolePoint: (16, 12), edgeY: 5);
        AssertTwoHoleFill(openContours, closedContours, reflection, scale: 1.5,
            originX: 1.25, originY: 2.25, clip: new LogicalBounds(0, 0, 30, 30),
            firstHolePoint: (12, 11), secondHolePoint: (24, 19), edgeY: 8);
    }

    [Test]
    public void PolylineRasterizerSkipsLongOffscreenDashApproachAndStartsEachRunAtItsOwnPhase()
    {
        Polyline longApproach = new([
            new LogicalPoint(-1_200_000, 5), new LogicalPoint(100, 5)
        ]);
        var clip = new LogicalBounds(0, 0, 36, 20);
        var colour = new RgbaColor(190, 55, 30, 170);

        StrokeTile[] firstRun = RasterizePolyline(longApproach, 2.25, 2, 1.5, 2,
            colour, clip, dashLength: 8, gapLength: 4);
        _ = RasterizePolyline([(10, 10), (70, 40)], 0, 0, 1.5, 2,
            new RgbaColor(20, 90, 160, 220), clip, dashLength: 3, gapLength: 5);
        StrokeTile[] secondRun = RasterizePolyline(longApproach, 2.25, 2, 1.5, 2,
            colour, clip, dashLength: 8, gapLength: 4);

        Assert.That(AlphaAt(firstRun, 1, 10), Is.Zero,
            "The clipped approach begins in the original gap, not a restarted dash.");
        Assert.That(AlphaAt(firstRun, 6, 10), Is.EqualTo(colour.A));
        Assert.That(AlphaAt(firstRun, 17, 10), Is.Zero);
        Assert.That(AlphaAt(firstRun, 25, 10), Is.EqualTo(colour.A));
        AssertAlphaMatches(firstRun, secondRun, clip);
    }

    private static void AssertTwoHoleFill(Polyline[] openContours, Polyline[] closedContours,
        DrawingTransform reflection, double scale, double originX, double originY, LogicalBounds clip,
        (int X, int Y) firstHolePoint, (int X, int Y) secondHolePoint, int edgeY)
    {
        var colour = new RgbaColor(35, 125, 205, 128);
        StrokeTile[] open = FillContours(openContours, originX, originY, scale, colour, clip, reflection);
        StrokeTile[] closed = FillContours(closedContours, originX, originY, scale, colour, clip, reflection);

        AssertAlphaMatches(open, closed, clip);
        Assert.That(AlphaAt(open, firstHolePoint.X, firstHolePoint.Y), Is.Zero,
            "The first opposite-winding contour remains transparent.");
        Assert.That(AlphaAt(open, secondHolePoint.X, secondHolePoint.Y), Is.Zero,
            "The second opposite-winding contour remains transparent.");
        Assert.That(AlphaAt(open, 0, edgeY), Is.EqualTo(colour.A),
            "The reflected outer contour reaches the left clipped edge.");
        Assert.That(AlphaAt(open, (int)clip.Width - 1, edgeY), Is.EqualTo(colour.A),
            "The reflected outer contour reaches the right clipped edge.");
        Assert.That(AlphaAt(open, -1, edgeY), Is.Zero);
        Assert.That(AlphaAt(open, (int)clip.Width, edgeY), Is.Zero);
    }

    private static Polyline CloseContour(Polyline contour) =>
        new(contour.Points.ToArray().Append(contour.Points[0]).ToArray());

    private static void AssertAlphaMatches(StrokeTile[] expected, StrokeTile[] actual, LogicalBounds clip)
    {
        for (int y = 0; y < clip.Height; y++)
        for (int x = 0; x < clip.Width; x++)
            Assert.That(AlphaAt(actual, x, y), Is.EqualTo(AlphaAt(expected, x, y)),
                $"Raster alpha differs at ({x},{y}).");
    }

    private static CustomDrawImage[] Images(ControlFrame frame, ImageDrawingControl control) =>
        ((CustomControlDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, control)).Drawing!)
            .Commands.ToArray().OfType<CustomDrawImage>().ToArray();

    private static void AssertSvgColours(CapturedIcon image, RgbaColor currentColour)
    {
        DecodedRasterImage pixels = image.Resolve(10, 10);
        AssertPixel(pixels, 2, 5, currentColour, 255);
        AssertPixel(pixels, 7, 5, new RgbaColor(FixedSvgColour.R, FixedSvgColour.G, FixedSvgColour.B, 255), 255);
    }

    private static void AssertSvgPixels(CapturedIcon image, RgbaColor currentColour, RgbaColor explicitColour)
    {
        DecodedRasterImage pixels = image.Resolve(10, 10);
        AssertPixelWithSvgRounding(pixels, 2, 5, currentColour, currentColour.A);
        AssertPixelWithSvgRounding(pixels, 7, 5, explicitColour, explicitColour.A);
    }

    private static void AssertPixelWithSvgRounding(DecodedRasterImage image, int x, int y,
        RgbaColor colour, byte alpha)
    {
        int offset = (y * image.Width + x) * 4;
        byte[] actual = image.RgbaPixels.Slice(offset, 4).ToArray();
        Assert.That(actual[0], Is.InRange(Math.Max(0, colour.R - 1), Math.Min(255, colour.R + 1)));
        Assert.That(actual[1], Is.InRange(Math.Max(0, colour.G - 1), Math.Min(255, colour.G + 1)));
        Assert.That(actual[2], Is.InRange(Math.Max(0, colour.B - 1), Math.Min(255, colour.B + 1)));
        Assert.That(actual[3], Is.EqualTo(alpha));
    }

    private static void AssertPngPixels(CapturedIcon image, byte[] expected)
    {
        DecodedRasterImage pixels = image.Resolve(2, 1);
        Assert.That(pixels.RgbaPixels.ToArray(), Is.EqualTo(expected));
    }

    private static void AssertPixel(DecodedRasterImage image, int x, int y, RgbaColor colour, byte alpha)
    {
        int offset = (y * image.Width + x) * 4;
        Assert.That(image.RgbaPixels.Slice(offset, 4).ToArray(),
            Is.EqualTo(new byte[] { colour.R, colour.G, colour.B, alpha }));
    }

    private static StrokeTile[] RasterizePolyline((double X, double Y)[] points, double originX, double originY,
        double scale, double width, RgbaColor colour, LogicalBounds clip, DrawingTransform? transform = null,
        double dashLength = 0, double gapLength = 0) =>
        RasterizePolyline(new Polyline(points.Select(point => new LogicalPoint(point.X, point.Y)).ToArray()),
            originX, originY, scale, width, colour, clip, transform, dashLength, gapLength);

    private static StrokeTile[] RasterizePolyline(Polyline line, double originX, double originY, double scale,
        double width, RgbaColor colour, LogicalBounds clip, DrawingTransform? transform = null,
        double dashLength = 0, double gapLength = 0)
    {
        var tiles = new List<StrokeTile>();
        PolylineRasterizer.Draw(line, originX, originY, scale, width, colour, clip,
            (image, left, top) => tiles.Add(new StrokeTile(image, left, top)), transform, dashLength, gapLength);
        return tiles.ToArray();
    }

    private static StrokeTile[] FillContours(IReadOnlyList<Polyline> contours, double originX, double originY,
        double scale, RgbaColor colour, LogicalBounds clip, DrawingTransform? transform = null)
    {
        var tiles = new List<StrokeTile>();
        PolylineRasterizer.Fill(contours, originX, originY, scale, colour, clip,
            (image, left, top) => tiles.Add(new StrokeTile(image, left, top)), transform);
        return tiles.ToArray();
    }

    private static StrokeRun CapturePolyline(Polyline line, double originX, double originY, double scale,
        double width, RgbaColor colour, LogicalBounds clip, double dashLength = 0, double gapLength = 0)
    {
        var tiles = new List<StrokeTile>();
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        PolylineRasterizer.Draw(line, originX, originY, scale, width, colour, clip,
            (image, left, top) => tiles.Add(new StrokeTile(image, left, top)), dashLength: dashLength,
            gapLength: gapLength);
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        StrokeTile[] captured = tiles.ToArray();
        long submittedBytes = captured.Sum(tile => (long)tile.Image.Width * tile.Image.Height * 4);
        return new StrokeRun(captured, submittedBytes, allocatedBytes);
    }

    private static long CountPaintedBytes(StrokeTile[] tiles)
    {
        long paintedPixels = 0;
        foreach (StrokeTile tile in tiles)
        {
            ReadOnlySpan<byte> pixels = tile.Image.RgbaPixels;
            for (int offset = 3; offset < pixels.Length; offset += 4)
                if (pixels[offset] > 0)
                    paintedPixels++;
        }

        return paintedPixels * 4;
    }

    private static byte AlphaAt(StrokeTile[] tiles, int x, int y) => PixelAt(tiles, x, y).A;

    private static (byte R, byte G, byte B, byte A) PixelAt(StrokeTile[] tiles, int x, int y)
    {
        foreach (StrokeTile tile in tiles)
        {
            int localX = x - tile.Left;
            int localY = y - tile.Top;
            if (localX < 0 || localY < 0 || localX >= tile.Image.Width || localY >= tile.Image.Height)
                continue;

            int offset = (localY * tile.Image.Width + localX) * 4;
            ReadOnlySpan<byte> pixels = tile.Image.RgbaPixels;
            return (pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
        }

        return default;
    }

    private readonly record struct StrokeTile(DecodedRasterImage Image, int Left, int Top);
    private readonly record struct StrokeRun(StrokeTile[] Tiles, long SubmittedBytes, long AllocatedBytes);

    private sealed class ImageDrawingControl(SvgImage svg, RasterImage png) : CustomControl
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(60, 60, 10);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            drawing.DrawImage(svg, new LogicalBounds(0, 0, 10, 10), tintWithCurrentColor: false,
                foreground: FirstForeground);
            drawing.DrawImage(svg, new LogicalBounds(10, 0, 10, 10), tintWithCurrentColor: false,
                foreground: SecondForeground);
            drawing.DrawImage(svg, new LogicalBounds(20, 0, 10, 10));
            drawing.DrawImage(png, new LogicalBounds(30, 0, 10, 10), tintWithCurrentColor: false);
            drawing.DrawImage(png, new LogicalBounds(40, 0, 10, 10), default);
            drawing.DrawImage(png, new LogicalBounds(50, 0, 10, 10), tintWithCurrentColor: true,
                foreground: FirstForeground);
            drawing.DrawImage(png, new LogicalBounds(60, 0, 10, 10), tintWithCurrentColor: true,
                foreground: TranslucentForeground);
            drawing.DrawImage(svg, new LogicalBounds(70, 0, 10, 10), tintWithCurrentColor: false,
                foreground: TranslucentForeground);
            drawing.DrawImage(svg, new LogicalBounds(80, 0, 10, 10), tintWithCurrentColor: true,
                foreground: TranslucentForeground);
        }
    }
}
