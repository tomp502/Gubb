using Gubb.Hosting.Wayland;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class WaylandAppIdValidationTests
{
    [Test]
    public void MissingAppIdUsesTheDefault()
    {
        Assert.That(WaylandHosting.ResolveAppId(null), Is.EqualTo("org.gubb"));
    }

    [Test]
    public void ExplicitUnicodeAppIdIsPreservedExactly()
    {
        const string appId = "org.gubb.应用-λ-😀";

        Assert.That(WaylandHosting.ResolveAppId(appId), Is.EqualTo(appId));
    }

    [Test]
    public void BlankNulAndMalformedUtf16IdsNameTheOptionParameter()
    {
        foreach (string appId in new[] { "", " \t", "org.gubb\0test", "org.gubb\uD800", "\uDC00org.gubb" })
        {
            ArgumentException error = Assert.Throws<ArgumentException>(() => WaylandHosting.ResolveAppId(appId))!;
            Assert.That(error.ParamName, Is.EqualTo("WaylandAppId"), $"Input: {appId}");
        }
    }
}
