using Gubb.Controls;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ContractGeometryBoundaryTests
{
    [Test]
    public void ContainsUsesHalfOpenEdgesAndRejectsDegenerateBounds()
    {
        var bounds = new LogicalBounds(-2, 3, 4, 5);
        Assert.Multiple(() =>
        {
            Assert.That(bounds.Contains(-2, 3), Is.True);
            Assert.That(bounds.Contains(1.999, 7.999), Is.True);
            Assert.That(bounds.Contains(2, 4), Is.False);
            Assert.That(bounds.Contains(0, 8), Is.False);
            Assert.That(new LogicalBounds(1, 1, 0, 10).Contains(1, 2), Is.False);
        });
    }

    [Test]
    public void IntersectsRequiresPositiveAreaAndTreatsTouchingEdgesAsSeparate()
    {
        var left = new LogicalBounds(0, 0, 10, 10);
        Assert.Multiple(() =>
        {
            Assert.That(left.Intersects(new LogicalBounds(10, 0, 1, 1)), Is.False);
            Assert.That(left.Intersects(new LogicalBounds(9.999, 9.999, 1, 1)), Is.True);
            Assert.That(left.Intersects(new LogicalBounds(3, 3, 0, 2)), Is.False);
            Assert.That(new LogicalBounds(5, 5, 0, 0).Intersects(new LogicalBounds(0, 0, 10, 10)), Is.False);
        });
    }

    [TestCase(double.NaN, 0, 1, 1)]
    [TestCase(0, double.PositiveInfinity, 1, 1)]
    [TestCase(0, 0, double.NegativeInfinity, 1)]
    [TestCase(double.MaxValue, 0, double.MaxValue, 1)]
    public void ConstructorRejectsNonFiniteCoordinatesExtentsAndEdges(double x, double y, double width, double height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LogicalBounds(x, y, width, height));
    }
}
