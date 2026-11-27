using Gubb.Hosting.Win32;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GdiTextOptionsValidationTests
{
    [Test]
    public void ValidatePreservesValidTextAndStyleValues()
    {
        var options = new GdiTextOptions("line", "Segoe UI", 14, 1, 2, 3, TextAlignment.Right, FontWeight.Bold);
        Assert.That(options.Validate(), Is.SameAs(options));
    }

    [Test]
    public void ValidateRejectsNullAndEmbeddedNullText()
    {
        Assert.Throws<ArgumentNullException>(() => new GdiTextOptions(null!, null, 12, 0, 0, 0).Validate());
        Assert.Throws<ArgumentException>(() => new GdiTextOptions("left\0right", null, 12, 0, 0, 0).Validate());
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    public void ValidateRejectsNonPositiveOrNonFiniteFontSizes(double size)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GdiTextOptions("text", null, size, 0, 0, 0).Validate());
    }
}
