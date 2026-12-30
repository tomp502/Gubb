using Gubb.Controls;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DrawingTransformCaptureTests
{
    [Test]
    public void DrawingTransformMapsSkewReflectionAndPivotRotationInDoublePrecision()
    {
        var transform = new DrawingTransform(-2, 3, 0.5, 4, 12, -7);
        LogicalPoint mapped = transform.Map(new LogicalPoint(4, 5));

        Assert.That(mapped.X, Is.EqualTo(6.5).Within(1e-12));
        Assert.That(mapped.Y, Is.EqualTo(25).Within(1e-12));
        Assert.That(transform.TryInverse(out DrawingTransform inverse), Is.True);
        LogicalPoint restored = inverse.Map(mapped);
        Assert.That(restored.X, Is.EqualTo(4).Within(1e-12));
        Assert.That(restored.Y, Is.EqualTo(5).Within(1e-12));

        var translatedThenScaled = DrawingTransform.Translation(10, 20).Then(DrawingTransform.Scale(-2, 3));
        LogicalPoint ordered = translatedThenScaled.Map(new LogicalPoint(1, 2));
        Assert.That(ordered, Is.EqualTo(new LogicalPoint(-22, 66)));

        var centre = new LogicalPoint(4, 5);
        LogicalPoint rotated = DrawingTransform.Rotation(90, centre).Map(new LogicalPoint(6, 5));
        Assert.That(rotated.X, Is.EqualTo(4).Within(1e-12));
        Assert.That(rotated.Y, Is.EqualTo(7).Within(1e-12));

        var zoomed = DrawingTransform.Scale(8, 8);
        double nearbyWorldX = 100_000_000;
        double fractionalWorldX = 100_000_000.125;
        Assert.That(zoomed.Map(new LogicalPoint(fractionalWorldX, 0)).X -
            zoomed.Map(new LogicalPoint(nearbyWorldX, 0)).X, Is.EqualTo(1).Within(1e-9));

        Assert.That(DrawingTransform.Scale(0, 1).TryInverse(out _), Is.False);
        Assert.That(() => new DrawingTransform(1, 0, 0, 1, double.NaN, 0),
            Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void TransformCaptureKeepsNestedScopesAndBaseMarkersAndRestoresAfterFailure()
    {
        var builder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        var enclosing = DrawingTransform.Translation(10, 20);
        var local = DrawingTransform.Scale(-2, 3);

        Assert.That(() => builder.WithTransform(DrawingTransform.Scale(0, 1), _ => Assert.Fail()),
            Throws.TypeOf<ArgumentException>());
        Assert.That(() => builder.WithTransform(enclosing, drawing =>
        {
            drawing.DrawLine(new LogicalPoint(1, 2), new LogicalPoint(3, 4), 2, new RgbaColor(1, 2, 3, 255));
            drawing.DrawBaseContent();
            drawing.WithTransform(local, nested =>
                nested.DrawRoundedBox(new LogicalBounds(2, 3, 4, 5), 1, null, 0, null, null));
            drawing.DrawLine(new LogicalPoint(5, 6), new LogicalPoint(7, 8), 2, new RgbaColor(4, 5, 6, 255));
            throw new InvalidOperationException("The application stopped this scope.");
        }), Throws.TypeOf<InvalidOperationException>());

        builder.DrawLine(new LogicalPoint(9, 10), new LogicalPoint(11, 12), 2, new RgbaColor(7, 8, 9, 255));
        ReadOnlyMemory<CustomDrawingCommand> commands = builder.Freeze();

        Assert.That(commands.Span[0], Is.TypeOf<CustomDrawTransformed>());
        var firstGroup = (CustomDrawTransformed)commands.Span[0];
        Assert.That(firstGroup.Transform, Is.EqualTo(enclosing));
        Assert.That(firstGroup.Commands.ToArray().Single(), Is.TypeOf<CustomDrawPolyline>());

        Assert.That(commands.Span[1], Is.TypeOf<CustomBaseContentMarker>(),
            "A base-content marker must remain visible to the content splitter outside every transform group.");

        Assert.That(commands.Span[2], Is.TypeOf<CustomDrawTransformed>());
        var secondGroup = (CustomDrawTransformed)commands.Span[2];
        Assert.That(secondGroup.Transform, Is.EqualTo(enclosing));
        Assert.That(secondGroup.Commands.Span[0], Is.TypeOf<CustomDrawTransformed>());
        var nestedGroup = (CustomDrawTransformed)secondGroup.Commands.Span[0];
        Assert.That(nestedGroup.Transform, Is.EqualTo(local));
        Assert.That(nestedGroup.Commands.ToArray().Single(), Is.TypeOf<CustomRoundedBox>());
        Assert.That(secondGroup.Commands.Span[1], Is.TypeOf<CustomDrawPolyline>());

        Assert.That(commands.Span[3], Is.TypeOf<CustomDrawPolyline>(),
            "Commands recorded after the callback failure retain no abandoned transform.");
        int baseMarkers = 0;
        ReadOnlyMemory<CustomDrawingCommand> remaining = commands;
        while (!remaining.IsEmpty)
            if (CustomContentDrawingCommands.TakeNext(ref remaining) is null)
                baseMarkers++;

        Assert.That(baseMarkers, Is.EqualTo(1));
    }

    [Test]
    public void FilledContoursSnapshotTheirCollectionAndDashedStrokeKeepsItsPatternLengths()
    {
        var outside = new Polyline([
            new LogicalPoint(0, 0), new LogicalPoint(20, 0), new LogicalPoint(20, 20), new LogicalPoint(0, 20)
        ]);
        var hole = new Polyline([
            new LogicalPoint(5, 5), new LogicalPoint(5, 15), new LogicalPoint(15, 15), new LogicalPoint(15, 5)
        ]);
        var ignored = new Polyline([new LogicalPoint(1, 1), new LogicalPoint(1, 1)]);
        Polyline[] source = [outside, hole, ignored];
        var builder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);

        builder.FillPolygon(source, new RgbaColor(30, 40, 50, 128));
        source[0] = new Polyline([new LogicalPoint(30, 30), new LogicalPoint(40, 30), new LogicalPoint(40, 40)]);
        var route = new Polyline([new LogicalPoint(0, 0), new LogicalPoint(6, 0), new LogicalPoint(6, 18)]);
        builder.DrawDashedPolyline(route, 2, new RgbaColor(60, 70, 80, 255), 8, 4);

        ReadOnlyMemory<CustomDrawingCommand> commands = builder.Freeze();
        var polygon = (CustomDrawPolygon)commands.Span[0];
        Assert.That(polygon.Contours, Has.Count.EqualTo(2));
        Assert.That(polygon.Contours[0], Is.SameAs(outside));
        Assert.That(polygon.Contours[1], Is.SameAs(hole));

        var dashed = (CustomDrawPolyline)commands.Span[1];
        Assert.That(dashed.Line, Is.SameAs(route));
        Assert.That(dashed.Width, Is.EqualTo(2));
        Assert.That(dashed.DashLength, Is.EqualTo(8));
        Assert.That(dashed.GapLength, Is.EqualTo(4));
        Assert.That(() => new CustomDrawingBuilder(Environment.CurrentManagedThreadId)
                .DrawDashedPolyline(route, 2, new RgbaColor(60, 70, 80, 255), 8, 0),
            Throws.TypeOf<ArgumentOutOfRangeException>());
    }
}
