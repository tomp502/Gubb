using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CssColourAndDeclarationCoverageTests
{
    [TestCase("hsl(120 100% 50%)", 0, 255, 0, 255)]
    [TestCase("hsl(-240deg 100% 50%)", 0, 255, 0, 255)]
    [TestCase("hsl(0.333333333turn 100% 50%)", 0, 255, 0, 255)]
    public void HslColoursNormalizeHueAndResolveChannels(string authored, byte r, byte g, byte b, byte a)
    {
        var colour = ParseBackground(authored);
        Assert.That(colour, Is.EqualTo(new RgbaColor(r, g, b, a)));
    }

    [TestCase("hwb(0 0% 0%)", 255, 0, 0)]
    [TestCase("hwb(120 0% 0%)", 0, 255, 0)]
    public void HwbColoursApplyWhitenessAndBlackness(string authored, byte r, byte g, byte b)
    {
        Assert.That(ParseBackground(authored), Is.EqualTo(new RgbaColor(r, g, b, 255)));
    }

    [Test]
    public void HwbWhitenessAndBlacknessAtOrAboveOneProduceTheirWeightedGrey()
    {
        Assert.That(ParseBackground("hwb(20 50% 50%)"), Is.EqualTo(new RgbaColor(128, 128, 128, 255)));
        Assert.That(ParseBackground("hwb(20 90% 30%)"), Is.EqualTo(new RgbaColor(191, 191, 191, 255)));
    }

    [TestCase("hsl(0 100% 50% / 0.5)", 128)]
    [TestCase("hsl(0 100% 50% / 2)", 255)]
    [TestCase("hsl(0 100% 50% / -1)", 0)]
    [TestCase("hwb(0 0% 0% / 50%)", 128)]
    public void HslAndHwbAlphaQuantizeAndClamp(string authored, byte expectedAlpha)
    {
        Assert.That(ParseBackground(authored).A, Is.EqualTo(expectedAlpha));
    }

    [TestCase("hsl(0 101% 50%)")]
    [TestCase("hsl(0 50% -1%)")]
    [TestCase("hwb(0 101% 0%)")]
    [TestCase("hwb(0 0% 101%)")]
    [TestCase("hwb(0, 0%, 0%)")]
    [TestCase("hsl(0 100% 50% / )")]
    public void HslAndHwbRejectOutOfRangeChannelsAndMalformedSyntax(string authored) =>
        Assert.Throws<FormatException>(() => ParseBackground(authored));

    [TestCase("f\\6fo, serif", "\"foo\",serif")]
    [TestCase("'caf\\e9', sans-serif", "'café', sans-serif")]
    [TestCase("Fancy   Sans,  monospace", "Fancy   Sans,  monospace")]
    public void FontFamilyDecodesEscapesAndNormalizesNames(string authored, string expected)
    {
        var parsed = CssSelectedValueParser.Parse("font-family", authored);
        Assert.That(parsed.Value, Is.EqualTo(expected));
    }

    [TestCase("foo\\\nbar")]
    [TestCase("'unterminated")]
    public void FontFamilyRejectsUnsupportedKeywordsAndMalformedEscapes(string authored) =>
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("font-family", authored));

    [Test]
    public void DeferredTransitionAndOutlineDeclarationsResolveTypedValues()
    {
        var root = new UiRoot();
        var target = Element("target");
        root.Add(target);
        var registry = CompiledUiRegistry.CreateDefault();
        BorderRadiusTransition parsedTransition = CssSelectedValueParser.ParseBorderRadiusTransition("background-color 0.25s linear");
        object outline = Deferred(registry, "outline", "2px solid #123456");
        root.SetStyleSheets([new StyleSheet([new StyleRule(".target", outline)])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(parsedTransition.TransitionsBackgroundColor, Is.True);
        Assert.That(parsedTransition.DurationSeconds, Is.EqualTo(0.25));
        Assert.That(resolver.GetEffective(target, StyleProperties.Outline), Is.EqualTo(new OutlineStyle(2, new RgbColor(18, 52, 86))));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void InvalidOutlineIsRejectedWhileNoneResolvesToNoOutline()
    {
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("outline", "1em solid red"));
        Assert.That(CssSelectedValueParser.Parse("outline", "none").Value, Is.EqualTo("none"));
    }

    private static RgbaColor ParseBackground(string value) => (RgbaColor)CssSelectedValueParser.Parse("background-color", value).Value!;

    private static AuthoredCssDeclaration Deferred(CompiledUiRegistry registry, string key, string value) =>
        (AuthoredCssDeclaration)registry.MakeDeclaration(new CompiledStyleValue(key, StyleKeyword.Value,
            CompiledValue.From(value), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand));

    private static UiElement Element(string className)
    {
        var element = new UiElement();
        element.AddClass(className);
        return element;
    }
}

[TestFixture]
public sealed class CssCustomPropertyCoverageTests
{
    [Test]
    public void CustomPropertyInheritsThroughTreeAndSubstitutesIntoDeferredColour()
    {
        var root = new UiRoot();
        var parent = Element("parent");
        var child = Element("child");
        parent.Add(child); root.Add(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", Custom("--accent", "hwb(240 0% 0%)")),
            Rule(".child", Deferred("color", "var(--accent)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, StyleProperties.Color), Is.EqualTo(new RgbColor(0, 0, 255)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void MissingVariableUsesFallbackAndReportsNoDiagnostic()
    {
        var root = new UiRoot();
        var child = Element("target"); root.Add(child);
        root.SetStyleSheets([new StyleSheet([Rule(".target", Deferred("color", "var(--missing, #123456)"))])]);

        new StyleResolver().Update(root);

        Assert.That(child.TryGetEffective(StyleProperties.Color, out var style), Is.True);
        Assert.That(style.Value, Is.EqualTo(new RgbColor(18, 52, 86)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void VariableCycleCanUseAPropertyFallback()
    {
        var root = new UiRoot();
        var child = Element("target"); root.Add(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--a", "var(--b)"), Custom("--b", "var(--a)"), Deferred("color", "var(--a, red)"))
        ])]);

        var resolver = new StyleResolver();
        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, StyleProperties.Color), Is.EqualTo(new RgbColor(255, 0, 0)));
    }

    [Test]
    public void BranchingCustomPropertyCycleInvalidatesEveryParticipantAndKeepsSiblingFallbacks()
    {
        var root = new UiRoot();
        root.AddClass("outer");
        var variables = Element("variables");
        var fromA = Element("from-a");
        var fromB = Element("from-b");
        var fromC = Element("from-c");
        var fromSelf = Element("from-self");
        var fromSafe = Element("from-safe");
        root.Add(variables);
        variables.Add(fromA);
        variables.Add(fromB);
        variables.Add(fromC);
        variables.Add(fromSelf);
        variables.Add(fromSafe);
        root.SetStyleSheets([new StyleSheet([
            Rule(".outer", Custom("--outside", "#123456")),
            Rule(".variables",
                Custom("--a", "var(--b) var(--c)"),
                Custom("--b", "var(--a)"),
                Custom("--c", "var(--b)"),
                Custom("--self", "var(--self)"),
                Custom("--safe", "var(--outside, #654321)")),
            Rule(".from-a", Deferred("color", "var(--a, #aa0001)")),
            Rule(".from-b", Deferred("color", "var(--b, #aa0002)")),
            Rule(".from-c", Deferred("color", "var(--c, #aa0003)")),
            Rule(".from-self", Deferred("color", "var(--self, #aa0000)")),
            Rule(".from-safe", Deferred("color", "var(--safe, #aa0004)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(fromA, StyleProperties.Color), Is.EqualTo(new RgbColor(170, 0, 1)));
        Assert.That(resolver.GetEffective(fromB, StyleProperties.Color), Is.EqualTo(new RgbColor(170, 0, 2)));
        Assert.That(resolver.GetEffective(fromC, StyleProperties.Color), Is.EqualTo(new RgbColor(170, 0, 3)));
        Assert.That(resolver.GetEffective(fromSelf, StyleProperties.Color), Is.EqualTo(new RgbColor(170, 0, 0)));
        Assert.That(resolver.GetEffective(fromSafe, StyleProperties.Color), Is.EqualTo(new RgbColor(18, 52, 86)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void InvalidSubstitutionAtComputedValueTimeFallsBackToInheritedValueAndDiagnostic()
    {
        var root = new UiRoot();
        var parent = Element("parent");
        var child = Element("child"); parent.Add(child); root.Add(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", new StyleDeclaration<RgbColor>(StyleProperties.Color, StyleValue<RgbColor>.From(new RgbColor(20, 40, 60))), Custom("--bad", "14px")),
            Rule(".child", Deferred("color", "var(--bad)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, StyleProperties.Color), Is.EqualTo(new RgbColor(20, 40, 60)));
        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
        Assert.That(root.StyleDiagnostics[0].PropertyName, Is.EqualTo("color"));
    }

    [Test]
    public void DeferredGapShorthandSubstitutesBothTypedLonghands()
    {
        var root = new UiRoot();
        var child = Element("target"); root.Add(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--space", "3px 9px"), DeferredShorthand("gap", "var(--space)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, LayoutProperties.RowGap), Is.EqualTo(3));
        Assert.That(resolver.GetEffective(child, LayoutProperties.ColumnGap), Is.EqualTo(9));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void InvalidDeferredShorthandDoesNotPartiallyApplyItsComponents()
    {
        var root = new UiRoot();
        var child = Element("target"); root.Add(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--space", "3px nonsense"), DeferredShorthand("gap", "var(--space)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, LayoutProperties.RowGap), Is.Zero);
        Assert.That(resolver.GetEffective(child, LayoutProperties.ColumnGap), Is.Zero);
        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
    }

    [Test]
    public void MoreSpecificCustomPropertyWinsAndCarriesItsCascadeSource()
    {
        var root = new UiRoot();
        var child = Element("target"); child.Id = "chosen"; root.Add(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--accent", "red")),
            Rule("#chosen", Custom("--accent", "blue"), Deferred("color", "var(--accent)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(child.TryGetEffective(StyleProperties.Color, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbColor(0, 0, 255)));
        Assert.That(effective.Source.Selector, Is.EqualTo("#chosen"));
        Assert.That(effective.Source.Origin, Is.EqualTo(StyleOrigin.Author));
    }

    private static UiElement Element(string className)
    {
        var element = new UiElement();
        element.AddClass(className);
        return element;
    }

    private static StyleRule Rule(string selector, params object[] declarations) => new(selector, declarations);

    private static object Custom(string key, string value) => Make(key, value, CompiledStyleDeclarationKind.CustomProperty);
    private static object Deferred(string key, string value) => Make(key, value, CompiledStyleDeclarationKind.DeferredLonghand);
    private static object DeferredShorthand(string key, string value) => Make(key, value, CompiledStyleDeclarationKind.DeferredShorthand);
    private static object Make(string key, string value, CompiledStyleDeclarationKind kind) =>
        CompiledUiRegistry.CreateDefault().MakeDeclaration(new CompiledStyleValue(key, StyleKeyword.Value,
            CompiledValue.From(value), DeclarationKind: kind));
}

[TestFixture]
public sealed class CssExtendedSelectorCoverageTests
{
    [TestCase("[id]", true)]
    [TestCase("[id^=panel]", true)]
    [TestCase("[id$=item]", true)]
    [TestCase("[id*=nel-it]", true)]
    [TestCase("[id|=panel]", true)]
    [TestCase("[id~=panel]", false)]
    public void IdAttributeOperatorsMatchOnlyTheirSpecifiedTextRule(string selectorText, bool expected)
    {
        var target = Element("panel-item");
        Assert.That(Selector.Parse(selectorText).TryMatch(target, out _), Is.EqualTo(expected));
    }

    [Test]
    public void ClassIncludesAttributeSelectorIsAsciiCaseInsensitiveOnlyWithFlag()
    {
        var target = Element("selected");
        Assert.That(Selector.Parse("[class~=SELECTED]").TryMatch(target, out _), Is.False);
        Assert.That(Selector.Parse("[class~=SELECTED i]").TryMatch(target, out _), Is.True);
    }

    [Test]
    public void IdAndClassAttributeSelectorsUseTheirExpectedSpecificity()
    {
        Assert.That(Selector.Parse("[id^=panel]").Specificity, Is.EqualTo(new Specificity(0, 1, 0)));
        Assert.That(Selector.Parse("[class~=selected]").Specificity, Is.EqualTo(new Specificity(0, 1, 0)));
    }

    [Test]
    public void NthChildOfListCountsOnlyMatchingSiblingsAndKeepsFilterSpecificity()
    {
        var root = new UiRoot();
        var list = new UiElement();
        var ignored = Element("ignored");
        var first = Element("item");
        var other = Element("other");
        var second = Element("item");
        list.Add(ignored); list.Add(first); list.Add(other); list.Add(second); root.Add(list);
        var selector = Selector.Parse(".item:nth-child(3 of .item, .other)");

        Assert.That(selector.TryMatch(second, out var specificity), Is.True);
        Assert.That(specificity, Is.EqualTo(new Specificity(0, 3, 0)));
        Assert.That(selector.TryMatch(first, out _), Is.False);
    }

    [Test]
    public void NthLastChildOfListUsesFilteredReversePosition()
    {
        var root = new UiRoot();
        var list = new UiElement();
        var first = Element("item"); var middle = Element("ignored"); var last = Element("item");
        list.Add(first); list.Add(middle); list.Add(last); root.Add(list);

        Assert.That(Selector.Parse(":nth-last-child(1 of .item)").TryMatch(last, out _), Is.True);
        Assert.That(Selector.Parse(":nth-last-child(2 of .item)").TryMatch(first, out _), Is.True);
    }

    [Test]
    public void NthChildOfListCanDriveRuntimeCascadeAgainstCompetingSpecificity()
    {
        var root = new UiRoot();
        var list = new UiElement();
        var first = Element("item"); var second = Element("item"); list.Add(first); list.Add(second); root.Add(list);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".item", new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(10)))),
            new StyleRule(":nth-child(2 of .item)", new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(25))))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(second, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(25)));
        Assert.That(resolver.GetEffective(first, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(10)));
    }

    [TestCase(":nth-child(2 of .item,)")]
    [TestCase(":nth-child(2 of :unsupported)")]
    public void NthChildOfListRejectsInvalidFilterAlternatives(string selector) =>
        Assert.Catch<Exception>(() => Selector.Parse(selector));

    private static UiElement Element(string className)
    {
        var element = new UiElement();
        element.AddClass(className);
        if (className.Contains('-')) element.Id = className;
        return element;
    }
}
