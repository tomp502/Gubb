using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class FontWeightTests
{
    [Test]
    public void DefaultIsNormalAndValuesUseCanonicalCssStrings()
    {
        Assert.That(default(FontWeight), Is.EqualTo(new FontWeight(400)));
        Assert.That(default(FontWeight).Value, Is.EqualTo(400));
        Assert.That(FontWeight.Normal.ToString(), Is.EqualTo("normal"));
        Assert.That(FontWeight.Bold.ToString(), Is.EqualTo("bold"));
        Assert.That(FontWeight.Medium.ToString(), Is.EqualTo("500"));
        Assert.That(new FontWeight(625.25).ToString(), Is.EqualTo("625.25"));
    }

    [TestCase(0)]
    [TestCase(1000.1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    public void ConstructorRejectsValuesOutsideTheCssRange(double value)
    {
        Assert.That(() => new FontWeight(value), Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void MatchUsesCssOrderBelow400AndAbove500()
    {
        Assert.That(new FontWeight(250).Match([new(400), new(300), new(200)]), Is.EqualTo(new FontWeight(200)));
        Assert.That(new FontWeight(650).Match([new(600), new(400), new(700)]), Is.EqualTo(new FontWeight(700)));
        Assert.That(new FontWeight(800).Match([new(700), new(600), new(400)]), Is.EqualTo(new FontWeight(700)));
    }

    [Test]
    public void MatchUsesSpecialOrderFrom400Through500()
    {
        Assert.That(new FontWeight(450).Match([new(600), new(350), new(500), new(420)]), Is.EqualTo(new FontWeight(500)));
        Assert.That(new FontWeight(450).Match([new(600), new(350), new(400)]), Is.EqualTo(new FontWeight(400)));
        Assert.That(new FontWeight(450).Match([new(600), new(350)]), Is.EqualTo(new FontWeight(350)));
    }

    [Test]
    public void MatchPrefersAnExactValueAndRequiresAnAvailableValue()
    {
        FontWeight requested = new(600);
        Assert.That(requested.Match([new(700), requested, new(500)]), Is.EqualTo(requested));
        Assert.That(() => requested.Match([]), Throws.ArgumentException);
    }
}
