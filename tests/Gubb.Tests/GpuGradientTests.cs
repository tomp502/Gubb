using System.Numerics;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class GpuGradientTests
{
    [Test]
    public void GradientPainterOffersVisibleUnroundedBoundsAndFallsBackOnceWhenDeclined()
    {
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(1, new RgbaColor(255, 255, 255, 255))
        ]);
        var visible = new LogicalBounds(12, 22, 8, 6);

        var accepted = new ControlDrawingReplayTests.RecordingContext(pixelScale: 1)
        {
            VisiblePixelBounds = visible,
            AcceptGradients = true
        };
        GradientPainter.Draw(accepted, gradient, 10, 20, 20, 10, 0);

        Assert.That(accepted.GradientAttempts, Has.Count.EqualTo(1));
        Assert.That(accepted.GradientAttempts[0].VisibleBounds, Is.EqualTo(visible));
        Assert.That(accepted.Images, Is.Empty);

        var declined = new ControlDrawingReplayTests.RecordingContext(pixelScale: 1)
        {
            VisiblePixelBounds = visible
        };
        GradientPainter.Draw(declined, gradient, 10, 20, 20, 10, 0);

        Assert.That(declined.GradientAttempts, Has.Count.EqualTo(1));
        Assert.That(declined.Images, Is.Not.Empty);

        var rounded = new ControlDrawingReplayTests.RecordingContext(pixelScale: 1) { AcceptGradients = true };
        GradientPainter.Draw(rounded, gradient, 10, 20, 20, 10, 4);
        Assert.That(rounded.GradientAttempts, Has.Count.EqualTo(1));
        Assert.That(rounded.GradientAttempts[0].RoundedContour?.IsRounded, Is.True);
        Assert.That(rounded.Images, Is.Empty);

        var bands = new ControlDrawingReplayTests.RecordingContext(pixelScale: 1) { AcceptGradients = true };
        GradientPainter.Draw(bands, CssGradient.Linear(180,
        [
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(1, new RgbaColor(255, 255, 255, 255))
        ]), 0, 0, 12, 8, 0);
        Assert.That(bands.GradientAttempts, Is.Empty);
        Assert.That(bands.Fills, Is.Not.Empty);
    }

    [Test]
    public void GpuGradientPacksClippedLinearGeometryAndMatchesCpuPositionAtFractionalPixels()
    {
        LogicalBounds anchor = new(10.25, 20.5, 100, 60);
        LogicalBounds visible = new(20.5, 25.75, 40, 30);
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(.125, new RgbaColor(1, 2, 3, 255)),
            new(.5, new RgbaColor(100, 110, 120, 255)),
            new(.875, new RgbaColor(250, 240, 230, 255))
        ]);
        GradientGeometry geometry = new(gradient, anchor);

        Assert.That(GpuGradient.TryCreate(visible, gradient, in geometry, 1.5, out GpuGradient packed), Is.True);
        Assert.That(packed.IsRadial, Is.False);
        Assert.That(packed.StopCount, Is.EqualTo(3));
        Assert.That(packed.Colours.X, Is.EqualTo(66051f));
        Assert.That(packed.Colours.Y, Is.EqualTo(100 * 65536f + 110 * 256f + 120));
        Assert.That(packed.Offsets.X, Is.EqualTo(.125f));
        Assert.That(packed.Offsets.Y, Is.EqualTo(.5f));
        Assert.That(packed.Geometry.X, Is.EqualTo((float)((geometry.CentreX - visible.X) * 1.5)).Within(0.00001));
        Assert.That(packed.Geometry.Y, Is.EqualTo((float)((geometry.CentreY - visible.Y) * 1.5)).Within(0.00001));
        Assert.That(packed.Geometry.Z, Is.EqualTo(1f / 150).Within(0.0000001));
        Assert.That(packed.Geometry.W, Is.Zero);

        double logicalX = 51.125;
        double logicalY = 39.375;
        double shaderPosition = .5 +
            ((logicalX - visible.X) * 1.5 - packed.Geometry.X) * packed.Geometry.Z +
            ((logicalY - visible.Y) * 1.5 - packed.Geometry.Y) * packed.Geometry.W;
        Assert.That(shaderPosition, Is.EqualTo(geometry.Position(logicalX, logicalY)).Within(0.00001));
    }

    [Test]
    public void GpuGradientPacksRadialGeometryAndDeclinesTranslucentStops()
    {
        LogicalBounds bounds = new(0, 0, 100, 50);
        CssGradient radial = new(CssGradientKind.Ellipse, .25, .75,
        [
            new(0, new RgbaColor(10, 20, 30, 255)),
            new(.5, new RgbaColor(40, 50, 60, 255)),
            new(1, new RgbaColor(70, 80, 90, 255))
        ]);
        GradientGeometry radialGeometry = new(radial, bounds);
        Assert.That(GpuGradient.TryCreate(bounds, radial, in radialGeometry, 2, out GpuGradient packed), Is.True);
        Assert.That(packed.IsRadial, Is.True);
        Assert.That(packed.Geometry.X, Is.EqualTo(50).Within(0.00001));
        Assert.That(packed.Geometry.Y, Is.EqualTo(75).Within(0.00001));
        Assert.That(packed.Geometry.Z, Is.EqualTo((float)(1 / (radialGeometry.RadiusX * 2))).Within(0.000001));

        CssGradient alpha = CssGradient.Linear(45,
        [
            new(0, new RgbaColor(1, 2, 3, 128)),
            new(1, new RgbaColor(4, 5, 6, 255))
        ]);
        GradientGeometry alphaGeometry = new(alpha, bounds);
        Assert.That(GpuGradient.TryCreate(bounds, alpha, in alphaGeometry, 1, out _), Is.False);
    }

    [Test]
    public void GpuGradientPacksOnlyUniformCircularRoundedContours()
    {
        LogicalBounds visible = new(3.25, 4.5, 20, 15);
        RoundedBoxContour contour = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(5.5, 6.75, 12, 8), 2.25);
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(1, new RgbaColor(255, 255, 255, 255))
        ]);
        GradientGeometry geometry = new(gradient, contour.Bounds);

        Assert.That(GpuGradient.TryCreate(visible, gradient, in geometry, 1.5,
            out GpuGradient packed, contour), Is.True);
        Assert.That(packed.IsRounded, Is.True);
        Assert.That(packed.RoundedBounds, Is.EqualTo(new Vector4(3.375f, 3.375f, 18, 12)));
        Assert.That(packed.RoundedRadius, Is.EqualTo(3.375f));
        Assert.That(GpuGradient.TryCreate(visible, gradient, in geometry, 1.5,
            out _, contour, hasCompetingRoundedClip: true), Is.False);

        RoundedBoxContour asymmetric = contour with
        {
            BottomRight = new RoundedCornerRadii(2, 2)
        };
        Assert.That(GpuGradient.TryCreate(visible, gradient, in geometry, 1.5,
            out _, asymmetric), Is.False);

        CssGradient radial = new(CssGradientKind.Ellipse,
        [
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(1, new RgbaColor(255, 255, 255, 255))
        ]);
        GradientGeometry radialGeometry = new(radial, contour.Bounds);
        Assert.That(GpuGradient.TryCreate(visible, radial, in radialGeometry, 1.5,
            out GpuGradient radialPacked, contour), Is.True);
        Assert.That(radialPacked.IsRadial, Is.True);
        Assert.That(radialPacked.IsRounded, Is.True);
    }
}
