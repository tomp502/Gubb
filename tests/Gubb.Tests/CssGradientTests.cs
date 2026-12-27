using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CssGradientTests
{
    [Test]
    public void GeometryConstructionEqualityAndCanonicalRoundTripPreserveGradientValues()
    {
        CssGradientStop[] stops = [new(0, new RgbaColor(1, 2, 3, 255)), new(1, new RgbaColor(4, 5, 6, 128))];
        var vertical = new CssGradient(stops);
        var zeroDegrees = CssGradient.Linear(0, stops);
        var negativeFullTurn = CssGradient.Linear(-360, stops);
        var angled = CssGradient.Linear(45, stops);
        var diagonal = new CssGradient(CssGradientKind.ToTopRight, stops);
        var radial = new CssGradient(CssGradientKind.Circle, .25, .75, stops);

        Assert.That(vertical.Kind, Is.EqualTo(CssGradientKind.Linear));
        Assert.That(vertical.AngleDegrees, Is.EqualTo(180));
        Assert.That(vertical.ToString(), Is.EqualTo("010203ff@0|04050680@1"));
        Assert.That(zeroDegrees.AngleDegrees, Is.EqualTo(0));
        Assert.That(negativeFullTurn.AngleDegrees, Is.EqualTo(0));
        Assert.That(zeroDegrees, Is.EqualTo(negativeFullTurn));
        Assert.That(zeroDegrees.GetHashCode(), Is.EqualTo(negativeFullTurn.GetHashCode()));
        Assert.That(angled.ToString(), Is.EqualTo("linear:45;010203ff@0|04050680@1"));
        Assert.That(diagonal.ToString(), Is.EqualTo("top-right;010203ff@0|04050680@1"));
        Assert.That(radial.ToString(), Is.EqualTo("circle:0.25,0.75;010203ff@0|04050680@1"));

        foreach (CssGradient gradient in new[] { vertical, zeroDegrees, angled, diagonal, radial })
            Assert.That(CssGradient.ParseCanonical(gradient.ToString()), Is.EqualTo(gradient));

        Assert.That(angled, Is.Not.EqualTo(CssGradient.Linear(46, stops)));
        Assert.That(radial, Is.Not.EqualTo(new CssGradient(CssGradientKind.Circle, .5, .75, stops)));
    }
}
