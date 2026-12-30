using Gubb.Controls;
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
        root.AddChild(target);
        var registry = CompiledUiRegistry.CreateDefault();
        TransitionList parsedTransition = CssSelectedValueParser.ParseTransitionList("background-color 0.25s linear");
        object outline = Deferred(registry, "outline", "2px solid #123456");
        root.SetStyleSheets([new StyleSheet([new StyleRule(".target", outline)])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(parsedTransition.Single().Property, Is.EqualTo(TransitionProperty.BackgroundColor));
        Assert.That(parsedTransition.Single().DurationSeconds, Is.EqualTo(0.25));
        Assert.That(resolver.GetEffective(target, StyleProperties.Outline),
            Is.EqualTo(new OutlineStyle(2, new RgbaColor(18, 52, 86, 255))));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [TestCase("border-radius 1s linear,")]
    [TestCase(", border-radius 1s linear")]
    [TestCase("border-radius 1s linear,, background-color 1s ease")]
    public void Transition_list_rejects_empty_items(string value) =>
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ParseTransitionList(value));

    [Test]
    public void Transition_list_parses_millisecond_duration_and_ease_out()
    {
        TransitionEntry entry = CssSelectedValueParser.ParseTransitionList("background-color 80ms ease-out").Single();

        Assert.That(entry.Property, Is.EqualTo(TransitionProperty.BackgroundColor));
        Assert.That(entry.DurationSeconds, Is.EqualTo(0.08));
        Assert.That(entry.Easing, Is.EqualTo(TransitionEasing.EaseOut));
    }

    [Test]
    public void InvalidOutlineIsRejectedWhileNoneResolvesToNoOutline()
    {
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("outline", "1em solid red"));
        Assert.That(CssSelectedValueParser.Parse("outline", "none").Value, Is.EqualTo("none"));
    }

    [TestCase("rgba(12, 34, 56, 0)", 0)]
    [TestCase("rgba(12, 34, 56, 0.5)", 128)]
    [TestCase("#0c2238", 255)]
    public void Foreground_parser_preserves_zero_partial_and_opaque_alpha(string authored, byte alpha)
    {
        CompiledValue parsed = CssSelectedValueParser.Parse("color", authored);

        Assert.That(parsed.Value, Is.EqualTo(new RgbaColor(12, 34, 56, alpha)));
    }

    [Test]
    public void Compiled_foreground_and_border_alpha_survive_codec_and_currentcolor_resolution()
    {
        var declarations = new[]
        {
            new CompiledStyleValue("--accent", StyleKeyword.Value,
                CompiledValue.From("rgba(12, 34, 56, 0.5)"),
                DeclarationKind: CompiledStyleDeclarationKind.CustomProperty),
            new CompiledStyleValue("color", StyleKeyword.Value,
                CompiledValue.From("var(--accent)"),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand)
        };
        var description = new CompiledUiDescription([new CompiledNodeDefinition("element")],
        [
            new CompiledStyleRule(Selector.Parse(".parent"), declarations),
            new CompiledStyleRule(Selector.Parse(".child"),
            [
                new CompiledStyleValue("border-top-width", StyleKeyword.Value,
                    CompiledValue.From("3px"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-top-style", StyleKeyword.Value,
                    CompiledValue.From("solid"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-top-color", StyleKeyword.Value,
                    CompiledValue.From("currentColor"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-left-width", StyleKeyword.Value,
                    CompiledValue.From("2px"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-left-style", StyleKeyword.Value,
                    CompiledValue.From("solid"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-left-color", StyleKeyword.Value,
                    CompiledValue.From("var(--accent)"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand)
            ]),
            new CompiledStyleRule(Selector.Parse(".transparent"),
            [
                new CompiledStyleValue("border-top-width", StyleKeyword.Value,
                    CompiledValue.From("3px"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-top-style", StyleKeyword.Value,
                    CompiledValue.From("solid"), DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
                new CompiledStyleValue("border-top-color", StyleKeyword.Value,
                    CompiledValue.From("rgba(90, 80, 70, 0)"),
                    DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand)
            ])
        ]);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        StyleSheet sheet = CompiledUiLoader.LoadStyleSheet(decoded);
        var root = new UiRoot();
        UiElement parent = Element("parent");
        UiElement child = Element("child");
        UiElement transparent = Element("transparent");
        parent.AddChild(child);
        root.AddChild(parent);
        root.AddChild(transparent);
        root.SetStyleSheets([sheet]);
        new StyleResolver().Update(root);

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> inherited), Is.True);
        Assert.That(inherited.Value, Is.EqualTo(new RgbaColor(12, 34, 56, 128)));
        Assert.That(DrawingStyleCapture.CaptureBoxDecoration(child)!.Top,
            Is.EqualTo(new CapturedBorderEdge(3, new RgbaColor(12, 34, 56, 128))));
        Assert.That(DrawingStyleCapture.CaptureBoxDecoration(child)!.Left,
            Is.EqualTo(new CapturedBorderEdge(2, new RgbaColor(12, 34, 56, 128))));
        Assert.That(DrawingStyleCapture.CaptureBoxDecoration(transparent)!.Top,
            Is.EqualTo(new CapturedBorderEdge(3, new RgbaColor(90, 80, 70, 0))));
    }

    [Test]
    public void Box_shadow_compiles_round_trips_and_resolves_through_the_normal_cascade()
    {
        const string authored = "0 6px 18px rgba(0, 0, 0, 0.32)";
        CompiledValue value = CssSelectedValueParser.Parse("box-shadow", authored);
        var description = new CompiledUiDescription([new CompiledNodeDefinition("element")],
        [
            new CompiledStyleRule(Selector.Parse(".shadowed"),
            [
                new CompiledStyleValue("box-shadow", StyleKeyword.Value, value,
                    DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand)
            ])
        ]);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        StyleSheet sheet = CompiledUiLoader.LoadStyleSheet(decoded);
        var root = new UiRoot();
        UiElement target = Element("shadowed");
        root.AddChild(target);
        root.SetStyleSheets([sheet]);
        new StyleResolver().Update(root);

        Assert.That(DrawingStyleCapture.CaptureBoxDecoration(target)!.Shadow, Is.EqualTo(BoxShadowList.Parse(authored)));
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
public sealed class ContainerWidthStyleCoverageTests
{
    [Test]
    public void Grid_child_container_query_reports_that_the_grid_does_not_allocate_a_child_width()
    {
        var gridRoot = new UiRoot();
        var grid = new UiElement();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        var container = MakeContainer("pane");
        var gridChild = MakeTarget();
        grid.AddChild(container);
        container.AddChild(gridChild);
        gridRoot.AddChild(grid);
        AssertUnsupportedQuery(gridRoot, "parent layout does not expose");
    }

    [Test]
    public void Wrapping_flex_row_container_query_reports_its_unresolved_child_allocation()
    {
        var wrappingRoot = new UiRoot();
        var wrappingRow = new UiElement();
        wrappingRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        wrappingRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        wrappingRow.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        var container = MakeContainer("pane");
        var wrappingChild = MakeTarget();
        container.AddChild(wrappingChild);
        wrappingRow.AddChild(container);
        wrappingRoot.AddChild(wrappingRow);
        AssertUnsupportedQuery(wrappingRoot, "unresolved wrapping flex row");
    }

    [Test]
    public void Non_stretched_flex_column_container_query_reports_the_intrinsic_width_requirement()
    {
        var intrinsicColumnRoot = new UiRoot();
        var intrinsicColumn = new UiElement();
        intrinsicColumn.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        intrinsicColumn.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        intrinsicColumn.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        var container = MakeContainer("pane");
        var intrinsicColumnChild = MakeTarget();
        container.AddChild(intrinsicColumnChild);
        intrinsicColumn.AddChild(container);
        intrinsicColumnRoot.AddChild(intrinsicColumn);
        AssertUnsupportedQuery(intrinsicColumnRoot, "needs intrinsic width measurement");
    }

    [Test]
    public void Flex_column_container_query_reports_auto_margins_before_non_stretch()
    {
        var root = new UiRoot();
        var column = new UiElement();
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        UiElement container = MakeContainer("pane");
        container.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        container.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        container.AddChild(MakeTarget());
        column.AddChild(container);
        root.AddChild(column);
        root.SetStyleSheets([new StyleSheet([
            StyleRule.ForContainerWidth(".target", Selector.Parse(".target"), [
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(20, 40, 60, 255)))
            ], new ContainerWidthCondition(minWidth: 100))
        ])]);

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(
            () => new StyleResolver().Update(root, 640, 480))!;

        StringAssert.Contains("property 'margin'", error.Message);
        StringAssert.Contains("horizontal auto margins", error.Message);
    }

    [Test]
    public void Height_dependent_auto_width_container_query_reports_its_unavailable_height_allocation()
    {
        var heightDependentRoot = new UiRoot();
        var heightDependent = MakeContainer("pane");
        heightDependent.LocalStyle.Set(LayoutProperties.AspectRatio, 2d);
        heightDependent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        heightDependent.AddChild(MakeTarget());
        heightDependentRoot.AddChild(heightDependent);
        AssertUnsupportedQuery(heightDependentRoot, "depends on the element's allocated height");
    }

    [Test]
    public void File_browser_entries_band_container_query_reports_its_owner_specific_allocation()
    {
        var fileBrowserRoot = new UiRoot();
        var entriesBand = new FileBrowserEntriesBand(new ListBox());
        entriesBand.LocalStyle.Set(LayoutProperties.ContainerType, LayoutContainerType.InlineSize);
        entriesBand.Entries.AddClass("target");
        fileBrowserRoot.AddChild(entriesBand);
        AssertUnsupportedQuery(fileBrowserRoot, "outside ordinary block allocation");
    }

    private static void AssertUnsupportedQuery(UiRoot root, string expectedReason)
    {
        root.SetStyleSheets([new StyleSheet([
            StyleRule.ForContainerWidth(".target", Selector.Parse(".target"), [
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(20, 40, 60, 255)))
            ], new ContainerWidthCondition(minWidth: 100))
        ])]);

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(
            () => new StyleResolver().Update(root, 640, 480))!;
        StringAssert.Contains(expectedReason, error.Message);
    }

    [Test]
    public void Direct_style_update_requires_viewport_width_for_container_rules()
    {
        var resolver = new StyleResolver();
        Assert.Throws<ArgumentNullException>(() => resolver.Update(null!));

        var root = new UiRoot();
        var container = MakeContainer("pane");
        var target = MakeTarget();
        container.AddChild(target);
        root.AddChild(container);
        var baseColour = new RgbaColor(10, 20, 30, 255);
        var queryColour = new RgbaColor(20, 40, 60, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".target", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(baseColour))),
            StyleRule.ForContainerWidth(".target", Selector.Parse(".target"), [
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(queryColour))
            ], new ContainerWidthCondition(minWidth: 100))
        ])]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => resolver.Update(root))!;
        StringAssert.Contains("actual viewport width", error.Message);

        using (var coordinator = new ControlCoordinator(root, static () => { }))
        {
            coordinator.Update(new LogicalBounds(0, 0, 99, 100));
            Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(baseColour));

            coordinator.Update(new LogicalBounds(0, 0, 100, 100));
            Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(queryColour));
        }

        resolver.Update(root, 99);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(baseColour));

        resolver.Update(root, 100);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(queryColour));
    }

    [Test]
    public void NearestContainerWidthUsesPublishedOuterQueryAndCompletedWidthForHiddenReads()
    {
        var root = new UiRoot();
        var narrowOuter = MakeContainer("outer", 250);
        var wideOuter = MakeContainer("outer", 300);
        var narrowInner = MakeContainer("inner");
        var wideInner = MakeContainer("inner");
        var narrowTarget = MakeTarget();
        var wideTarget = MakeTarget();
        var hiddenRead = MakeTarget();
        narrowInner.AddChild(narrowTarget);
        wideInner.AddChild(wideTarget);
        wideTarget.AddChild(hiddenRead);
        narrowOuter.AddChild(narrowInner);
        wideOuter.AddChild(wideInner);
        root.AddChild(narrowOuter);
        root.AddChild(wideOuter);
        root.SetStyleSheets([new StyleSheet([
            Rule(".inner", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(150)))),
            Rule(".target", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(0, 0, 255, 255)))),
            StyleRule.ForContainerWidth(".inner", Selector.Parse(".inner"), [
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(200)))
            ], new ContainerWidthCondition(minWidth: 300)),
            StyleRule.ForContainerWidth(".target", Selector.Parse(".target"), [
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(255, 0, 0, 255)))
            ], new ContainerWidthCondition(minWidth: 200))
        ])]);

        var resolver = new StyleResolver();
        resolver.Update(root, 600, 200);
        Assert.That(resolver.GetEffective(narrowTarget, StyleProperties.Color), Is.EqualTo(new RgbaColor(0, 0, 255, 255)),
            "The 250px outer container must not replace the nearer 150px inner container when its condition fails.");
        Assert.That(resolver.GetEffective(wideTarget, StyleProperties.Color), Is.EqualTo(new RgbaColor(255, 0, 0, 255)),
            "The outer query changes the inner container to exactly 200px before its target is resolved.");

        LogicalBounds viewport = new(0, 0, 600, 200);
        root.PublishSharedLayout(BlockLayout.Calculate(root, viewport), viewport);
        root.ResolveAllStyles = false;
        wideTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        resolver.UpdateHosted(root, 600, 200, layoutViewportWidth: 600);
        Assert.That(hiddenRead.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out _), Is.False,
            "A newly hidden branch clears its previously stored descendant styles.");
        Assert.That(resolver.ResolveHiddenStyle(root, hiddenRead, StyleProperties.Color,
            new LogicalBounds(0, 0, 600, 200)).ValueUntyped, Is.EqualTo(new RgbaColor(255, 0, 0, 255)),
            "A hidden read uses the completed width of its visible nearest container.");

        wideOuter.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(250));
        resolver.UpdateHosted(root, 600, 200, layoutViewportWidth: 600);
        root.PublishSharedLayout(BlockLayout.Calculate(root, viewport), viewport);
        Assert.That(resolver.ResolveHiddenStyle(root, hiddenRead, StyleProperties.Color,
            new LogicalBounds(0, 0, 600, 200)).ValueUntyped, Is.EqualTo(new RgbaColor(0, 0, 255, 255)),
            "A local width change updates the outer rule and the visible inner container before a hidden read.");

        wideTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        resolver.UpdateHosted(root, 600, 200, layoutViewportWidth: 600);
        Assert.That(resolver.GetEffective(hiddenRead, StyleProperties.Color), Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
    }

    private static UiElement MakeContainer(string className, double? width = null)
    {
        var element = new UiElement();
        element.AddClass(className);
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width is double value)
            element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(value));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        element.LocalStyle.Set(LayoutProperties.ContainerType, LayoutContainerType.InlineSize);
        return element;
    }

    private static UiElement MakeTarget()
    {
        var element = new UiElement();
        element.AddClass("target");
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        return element;
    }

    private static StyleRule Rule(string selector, params object[] declarations) => new(selector, declarations);
}

[TestFixture]
public sealed class CssCustomPropertyCoverageTests
{
    [Test]
    public void Deferred_variables_resolve_in_shape_coordinates_opacity_and_layout_math()
    {
        var root = new UiRoot();
        var target = Element("target");
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([Rule(".target",
            Custom("--reveal", "0.4"),
            Deferred("clip-path", "shape(from calc(var(--reveal) * -1.75%) calc((10% + 20%) * 2), line to 100% 50%, line to 50% 100%, close)"),
            Deferred("opacity", "clamp(0, var(--reveal) * 1.5 - 0.23, 1)"),
            Deferred("left", "calc(30.2% + var(--reveal) * 32.8%)"),
            Deferred("top", "calc(6% + var(--reveal) * 1.7%)"),
            Deferred("width", "calc(35.8% + var(--reveal) * -1.8%)"),
            Deferred("height", "calc(8% + 10% * clamp(0, var(--reveal) * 4 - 3, 1))"))])]);

        var resolver = new StyleResolver();
        resolver.Update(root);

        ClipShape clip = resolver.GetEffective(target, StyleProperties.ClipPath);
        Assert.That(clip.Segments[0].X, Is.EqualTo(-0.007).Within(1e-9));
        Assert.That(clip.Segments[0].Y, Is.EqualTo(0.6));
        Assert.That(resolver.GetEffective(target, StyleProperties.Opacity), Is.EqualTo(0.37).Within(1e-9));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Left), Is.EqualTo(LayoutInset.Percentage(43.32)));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Top), Is.EqualTo(LayoutInset.Percentage(6.68)));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Percentage(35.08)));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Percentage(8)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void CustomPropertyInheritsThroughTreeAndSubstitutesIntoDeferredColour()
    {
        var root = new UiRoot();
        var parent = Element("parent");
        var child = Element("child");
        parent.AddChild(child); root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", Custom("--accent", "hwb(240 0% 0% / 50%)")),
            Rule(".child", Deferred("color", "var(--accent)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, StyleProperties.Color), Is.EqualTo(new RgbaColor(0, 0, 255, 128)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void MissingVariableUsesFallbackAndReportsNoDiagnostic()
    {
        var root = new UiRoot();
        var child = Element("target"); root.AddChild(child);
        root.SetStyleSheets([new StyleSheet([Rule(".target", Deferred("color", "var(--missing, #123456)"))])]);

        new StyleResolver().Update(root);

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Color, out var style), Is.True);
        Assert.That(style.Value, Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void InitialCustomPropertyIsInvalidAndUsesTheConsumerFallbackCleanly()
    {
        var root = new UiRoot();
        var target = Element("target");
        target.Id = "target";
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(170, 0, 1, 255)))),
            Rule("#target", InitialCustom("--reset"), Deferred("color", "var(--reset, #123456)"))
        ])]);

        new StyleResolver().Update(root);

        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        Assert.That(effective.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [TestCase("revert", "revert")]
    [TestCase("revert-layer", "revert-layer")]
    [TestCase("REVERT", "revert")]
    [TestCase("ReVeRt-LaYeR", "revert-layer")]
    [TestCase(@"r\65 vert", "revert")]
    public void UnsupportedCascadeResetAfterVariableSubstitutionReportsExactDiagnostic(string keyword, string canonicalKeyword)
    {
        var root = new UiRoot();
        root.LocalStyle.Set(StyleProperties.Color, new RgbaColor(18, 52, 86, 255));
        var target = Element("target");
        target.Id = "target";
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(1, 2, 3, 255)))),
            Rule("#target", Custom("--reset", keyword, "rule:1:0"), Deferred("color", "var(--reset)", "rule:1:1"))
        ])]);

        new StyleResolver().Update(root);

        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbaColor(18, 52, 86, 255)),
            "An unsupported winning reset must not restore the lower declaration.");
        Assert.That(effective.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, "#target", 1, 1, root)));
        StyleResolutionDiagnostic diagnostic = root.StyleDiagnostics.Single();
        Assert.That(diagnostic.Element, Is.SameAs(target));
        Assert.That(diagnostic.PropertyName, Is.EqualTo("color"));
        Assert.That(diagnostic.DeclarationIdentity, Is.EqualTo("rule:1:1"));
        Assert.That(diagnostic.Reason, Is.EqualTo($"The substituted CSS-wide keyword '{canonicalKeyword}' is unsupported."));
    }

    [Test]
    public void InvalidWinningVariableDoesNotResurrectLowerDeclaration()
    {
        var root = new UiRoot();
        var parent = Element("parent");
        var target = Element("target");
        target.Id = "target";
        parent.AddChild(target);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(18, 52, 86, 255)))),
            Rule(".target", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(170, 0, 1, 255)))),
            Rule("#target", Custom("--invalid", "14px", "rule:2:0"), Deferred("color", "var(--invalid)", "rule:2:1"))
        ])]);

        new StyleResolver().Update(root);

        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        Assert.That(effective.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(effective.Source.InheritedFrom, Is.SameAs(parent));
        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
        Assert.That(root.StyleDiagnostics[0].DeclarationIdentity, Is.EqualTo("rule:2:1"));
        Assert.That(root.StyleDiagnostics[0].Reason, Is.EqualTo(
            "Colours must use an opaque CSS named colour, #RGB, #RRGGBB, or bounded rgb()/hsl() syntax."));
    }

    [Test]
    public void VariableCycleCanUseAPropertyFallback()
    {
        var root = new UiRoot();
        var child = Element("target"); root.AddChild(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--a", "var(--b)"), Custom("--b", "var(--a)"), Deferred("color", "var(--a, red)"))
        ])]);

        var resolver = new StyleResolver();
        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, StyleProperties.Color), Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
    }

    [TestCase(32, true)]
    [TestCase(33, false)]
    public void Custom_property_reference_depth_has_a_32_level_boundary(int referenceCount, bool expectedValid)
    {
        var root = new UiRoot();
        var target = Element("target");
        root.AddChild(target);

        var declarations = new List<object>
        {
            Custom($"--v{referenceCount - 1}", "#123456")
        };
        for (int index = referenceCount - 2; index >= 0; index--)
            declarations.Add(Custom($"--v{index}", $"var(--v{index + 1})"));
        declarations.Add(Deferred("color", "var(--v0)"));
        root.SetStyleSheets([new StyleSheet([Rule(".target", declarations.ToArray())])]);

        new StyleResolver().Update(root);

        if (expectedValid)
        {
            Assert.That(root.StyleDiagnostics, Is.Empty);
            Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> style), Is.True);
            Assert.That(style.Value, Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        }
        else
        {
            Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
            Assert.That(root.StyleDiagnostics[0].Reason, Is.EqualTo("CSS variable reference depth exceeds 32."));
        }
    }

    [Test]
    public void Nested_fallbacks_at_128_levels_report_the_reference_depth_limit()
    {
        var root = new UiRoot();
        var target = Element("target");
        root.AddChild(target);

        string value = "#123456";
        for (int depth = 0; depth < 128; depth++)
            value = $"var(--missing-{depth}, {value})";
        root.SetStyleSheets([new StyleSheet([Rule(".target", Deferred("color", value))])]);

        new StyleResolver().Update(root);

        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
        Assert.That(root.StyleDiagnostics[0].Reason, Is.EqualTo("CSS variable reference depth exceeds 32."));
    }

    [Test]
    public void Authored_fallbacks_at_129_levels_are_rejected_by_the_declaration_parser()
    {
        string value = "#123456";
        for (int depth = 0; depth < 129; depth++)
            value = $"var(--missing-{depth}, {value})";

        Assert.That(() => Deferred("color", value), Throws.TypeOf<FormatException>());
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
        root.AddChild(variables);
        variables.AddChild(fromA);
        variables.AddChild(fromB);
        variables.AddChild(fromC);
        variables.AddChild(fromSelf);
        variables.AddChild(fromSafe);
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

        Assert.That(resolver.GetEffective(fromA, StyleProperties.Color), Is.EqualTo(new RgbaColor(170, 0, 1, 255)));
        Assert.That(resolver.GetEffective(fromB, StyleProperties.Color), Is.EqualTo(new RgbaColor(170, 0, 2, 255)));
        Assert.That(resolver.GetEffective(fromC, StyleProperties.Color), Is.EqualTo(new RgbaColor(170, 0, 3, 255)));
        Assert.That(resolver.GetEffective(fromSelf, StyleProperties.Color), Is.EqualTo(new RgbaColor(170, 0, 0, 255)));
        Assert.That(resolver.GetEffective(fromSafe, StyleProperties.Color), Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void InvalidSubstitutionAtComputedValueTimeFallsBackToInheritedValueAndDiagnostic()
    {
        var root = new UiRoot();
        var parent = Element("parent");
        var child = Element("child"); parent.AddChild(child); root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new RgbaColor(20, 40, 60, 255))), Custom("--bad", "14px")),
            Rule(".child", Deferred("color", "var(--bad)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, StyleProperties.Color), Is.EqualTo(new RgbaColor(20, 40, 60, 255)));
        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
        Assert.That(root.StyleDiagnostics[0].PropertyName, Is.EqualTo("color"));
    }

    [Test]
    public void DeferredGapShorthandSubstitutesBothTypedLonghands()
    {
        var root = new UiRoot();
        var child = Element("target"); root.AddChild(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--space", "3px 9px"), DeferredShorthand("gap", "var(--space)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(child, LayoutProperties.RowGap), Is.EqualTo(3));
        Assert.That(resolver.GetEffective(child, LayoutProperties.ColumnGap), Is.EqualTo(9));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReorderedStyleSheetsKeepGapShorthandPrecedence(bool hosted)
    {
        using var root = new UiRoot { ResolveAllStyles = !hosted };
        var target = Element("target");
        root.AddChild(target);
        var gapSheet = new StyleSheet([Rule(".target", DeferredShorthand("gap", "3px 9px"))]);
        var axisSheet = new StyleSheet([Rule(".target", Deferred("row-gap", "17px"), Deferred("column-gap", "19px"))]);
        var resolver = new StyleResolver();

        root.SetStyleSheets([gapSheet, axisSheet]);
        ResolveSheetOrder(resolver, root, hosted);
        AssertGaps(target, row: 17, column: 19);

        root.SetStyleSheets([axisSheet, gapSheet]);
        ResolveSheetOrder(resolver, root, hosted);
        AssertGaps(target, row: 3, column: 9);
    }

    [TestCase(320)]
    [TestCase(360)]
    public void Authored_variable_winners_resolve_again_while_unchanged_typed_values_reuse_their_snapshot(int initialWidth)
    {
        using var root = new UiRoot { ResolveAllStyles = false };
        var parent = Element("parent");
        var target = Element("target");
        parent.AddChild(target);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent:hover", Custom("--reveal", "5px"), Custom("--space", "5px 11px")),
            StyleRule.ForViewport(".target", [new ViewportRange(minWidth: 320)],
                new StyleDeclaration<double>(StyleProperties.Opacity, StyleValue<double>.From(0.6)),
                Deferred("color", "var(--missing, #123456)"),
                Deferred("width", "calc(10px + var(--reveal, 2px))"),
                DeferredShorthand("gap", "var(--space, 3px 9px)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.UpdateHosted(root, initialWidth, 200);

        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        Assert.That(resolver.GetEffective(target, LayoutProperties.RowGap), Is.EqualTo(3));
        Assert.That(resolver.GetEffective(target, LayoutProperties.ColumnGap), Is.EqualTo(9));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(12)));
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity, out IEffectiveStyle initialOpacity), Is.True);

        resolver.UpdateHosted(root, 320, 200);
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity, out IEffectiveStyle repeatedOpacity), Is.True);
        Assert.That(repeatedOpacity, Is.SameAs(initialOpacity), "An unchanged typed winner should reuse its effective-style snapshot.");

        parent.SetInteractionState(hovered: true);
        resolver.UpdateHosted(root, 320, 200, new HashSet<UiElement> { parent });

        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbaColor(18, 52, 86, 255)));
        Assert.That(resolver.GetEffective(target, LayoutProperties.RowGap), Is.EqualTo(5));
        Assert.That(resolver.GetEffective(target, LayoutProperties.ColumnGap), Is.EqualTo(11));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(15)));
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity, out IEffectiveStyle hoveredOpacity), Is.True);
        Assert.That(hoveredOpacity, Is.SameAs(initialOpacity), "A hover custom-property change must not invalidate unrelated typed winners.");
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Typed_snapshot_reuse_rematches_media_rules_on_entry_and_exit(bool hosted)
    {
        using var root = new UiRoot { ResolveAllStyles = !hosted };
        var parent = Element("parent");
        var target = Element("target");
        parent.AddChild(target);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", Custom("--space", "10px"),
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(32, 48, 64, 255)))),
            Rule(".target", new StyleDeclaration<double>(StyleProperties.Opacity, StyleValue<double>.From(0.6)),
                Deferred("width", "var(--space)")),
            StyleRule.ForViewport(".parent", [new ViewportRange(minWidth: 320)], Custom("--space", "20px")),
            StyleRule.ForViewport(".target", [new ViewportRange(minWidth: 320)],
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(80, 96, 112, 255))))
        ])]);
        var resolver = new StyleResolver();

        void Update(double width)
        {
            if (hosted) resolver.UpdateHosted(root, width, 200);
            else resolver.Update(root, width);
        }

        Update(319);
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity,
            out IEffectiveStyle initialOpacity), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> inherited), Is.True);
        Assert.That(inherited.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(10)));

        Update(320);
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity, out IEffectiveStyle enteredOpacity), Is.True);
        Assert.That(enteredOpacity, Is.SameAs(initialOpacity));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(20)));
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> enteredColor), Is.True);
        Assert.That(enteredColor.Value, Is.EqualTo(new RgbaColor(80, 96, 112, 255)));
        Assert.That(enteredColor.Source.Origin, Is.EqualTo(StyleOrigin.Author));

        Update(319);
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity, out IEffectiveStyle exitedOpacity), Is.True);
        Assert.That(exitedOpacity, Is.SameAs(initialOpacity));
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(10)));
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> exitedColor), Is.True);
        Assert.That(exitedColor, Is.EqualTo(inherited));
        Assert.That(exitedColor.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void InvalidDeferredShorthandDoesNotPartiallyApplyItsComponents()
    {
        var root = new UiRoot();
        var child = Element("target"); root.AddChild(child);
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
        var child = Element("target"); child.Id = "chosen"; root.AddChild(child);
        root.SetStyleSheets([new StyleSheet([
            Rule(".target", Custom("--accent", "red")),
            Rule("#chosen", Custom("--accent", "blue"), Deferred("color", "var(--accent)"))
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Color, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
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

    private static object Custom(string key, string value, string identity = "") => Make(key, value, CompiledStyleDeclarationKind.CustomProperty, identity);
    private static object InitialCustom(string key) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
        new CompiledStyleValue(key, StyleKeyword.Initial, default, DeclarationKind: CompiledStyleDeclarationKind.CustomProperty));
    private static object Deferred(string key, string value, string identity = "") => Make(key, value, CompiledStyleDeclarationKind.DeferredLonghand, identity);
    private static object DeferredShorthand(string key, string value) => Make(key, value, CompiledStyleDeclarationKind.DeferredShorthand);
    private static object Make(string key, string value, CompiledStyleDeclarationKind kind, string identity = "") =>
        CompiledUiRegistry.CreateDefault().MakeDeclaration(new CompiledStyleValue(key, StyleKeyword.Value,
            CompiledValue.From(value), DeclarationKind: kind), identity: identity);

    private static void ResolveSheetOrder(StyleResolver resolver, UiRoot root, bool hosted)
    {
        if (hosted)
            _ = resolver.UpdateHosted(root, 320, 200);
        else
            _ = resolver.Update(root, 320, 200);
    }

    private static void AssertGaps(UiElement element, double row, double column)
    {
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.RowGap, out EffectiveStyle<double> rowGap), Is.True);
        Assert.That(rowGap.Value, Is.EqualTo(row));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.ColumnGap, out EffectiveStyle<double> columnGap), Is.True);
        Assert.That(columnGap.Value, Is.EqualTo(column));
    }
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
        list.AddChild(ignored); list.AddChild(first); list.AddChild(other); list.AddChild(second); root.AddChild(list);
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
        list.AddChild(first); list.AddChild(middle); list.AddChild(last); root.AddChild(list);

        Assert.That(Selector.Parse(":nth-last-child(1 of .item)").TryMatch(last, out _), Is.True);
        Assert.That(Selector.Parse(":nth-last-child(2 of .item)").TryMatch(first, out _), Is.True);
    }

    [Test]
    public void NthChildOfListCanDriveRuntimeCascadeAgainstCompetingSpecificity()
    {
        var root = new UiRoot();
        var list = new UiElement();
        var first = Element("item"); var second = Element("item"); list.AddChild(first); list.AddChild(second); root.AddChild(list);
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
        Assert.Catch<FormatException>(() => Selector.Parse(selector));

    private static UiElement Element(string className)
    {
        var element = new UiElement();
        element.AddClass(className);
        if (className.Contains('-')) element.Id = className;
        return element;
    }
}

[TestFixture]
public sealed class StyleReuseParityCoverageTests
{
    private sealed record UnsupportedInitialValue(int Value);

    [Test]
    public void Hosted_leaf_local_background_assignment_masks_invalid_variable_diagnostic_until_cleared()
    {
        using var root = new UiRoot();
        var target = new UiElement();
        target.AddClass("target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".target",
            Deferred("background-color", "var(--missing)", CompiledStyleDeclarationKind.DeferredLonghand))])]);

        var viewport = new LogicalBounds(0, 0, 160, 100);
        using var coordinator = new ControlCoordinator(root, static () => { }, styleViewport: viewport);
        coordinator.Update(viewport);
        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));

        var localBackground = new RgbaColor(40, 80, 120, 255);
        target.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)localBackground);
        coordinator.Update(viewport);

        Assert.That(root.StyleDiagnostics, Is.Empty);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> masked), Is.True);
        Assert.That(masked.Value, Is.EqualTo(localBackground));
        Assert.That(masked.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        Assert.That(target.LocalStyle.Clear(StyleProperties.BackgroundColor), Is.True);
        coordinator.Update(viewport);
        Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(1));
    }

    [Test]
    public void Hosted_hidden_read_resolves_changed_custom_property_without_publishing_styles_or_layout()
    {
        using var root = new UiRoot();
        var parent = new UiElement();
        parent.AddClass("parent");
        var target = new UiElement();
        target.AddClass("target");
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        parent.AddChild(target);
        root.AddChild(parent);

        object Custom(string key, string value) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From(value),
                DeclarationKind: CompiledStyleDeclarationKind.CustomProperty));

        // Keep the parent variable in the ordinary authored cascade; changing sheets is the same
        // tree-level operation the shared host observes while the branch is omitted from layout.
        StyleSheet current = new([
            new StyleRule(".parent", Custom("--accent", "#203040")),
            new StyleRule(".target", Deferred("color", "var(--accent)", CompiledStyleDeclarationKind.DeferredLonghand))
        ]);
        root.SetStyleSheets([current]);

        var viewport = new LogicalBounds(0, 0, 160, 100);
        using var coordinator = new ControlCoordinator(root, static () => { }, styleViewport: viewport);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(target, out _), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> initial), Is.True);
        Assert.That(initial.Value, Is.EqualTo(new RgbaColor(32, 48, 64, 255)));

        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(target, out _), Is.False,
            "The shared layout commit omits descendants under display:none.");
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out _), Is.False,
            "The ordinary hidden-layout commit retires the descendant's stored style output.");

        StyleSheet changed = new([
            new StyleRule(".parent", Custom("--accent", "#506070")),
            new StyleRule(".target", Deferred("color", "var(--accent)", CompiledStyleDeclarationKind.DeferredLonghand))
        ]);
        root.SetStyleSheets([changed]);
        coordinator.Update(viewport);

        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> hidden), Is.True);
        Assert.That(hidden.Value, Is.EqualTo(new RgbaColor(80, 96, 112, 255)));
        Assert.That(hidden.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(hidden.Source.Selector, Is.EqualTo(".target"));
        Assert.That(root.TryGetLayoutBounds(target, out _), Is.False,
            "The hidden read must not publish layout for the omitted branch.");
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out _), Is.False,
            "The explicit hidden read does not publish its returned value into the element.");

        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(target, out LayoutBox revealed), Is.True);
        Assert.That(revealed.BorderBox.Width, Is.EqualTo(40));
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> published), Is.True);
        Assert.That(published.Value, Is.EqualTo(new RgbaColor(80, 96, 112, 255)));
        Assert.That(published.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(published.Source.Selector, Is.EqualTo(".target"));
    }

    [Test]
    public void First_hidden_update_clears_a_reused_label_through_an_unstyled_wrapper()
    {
        using var root = new UiRoot();
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var oldParent = new UiElement();
        oldParent.AddClass("old-parent");
        oldParent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        oldParent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        oldParent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var label = new Label { Text = "Reused label" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var viewport = new LogicalBounds(0, 0, 160, 100);
        var sheet = new StyleSheet([
            new StyleRule(".old-parent", Deferred("color", "#203040", CompiledStyleDeclarationKind.DeferredLonghand)),
            new StyleRule(".hidden-page",
                Deferred("display", "none", CompiledStyleDeclarationKind.DeferredLonghand),
                Deferred("color", "#506070", CompiledStyleDeclarationKind.DeferredLonghand))
        ]);
        root.SetStyleSheets([sheet]);
        oldParent.AddChild(label);
        root.AddChild(oldParent);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: static (_, _, fontSize, width, _, _) => new PreparedTextLayout(fontSize, width, fontSize, []),
            prepareInline: static (_, _, fontSize, width, _, _, _, _) => new PreparedInlineTextLayout(
                new PreparedTextLayout(fontSize, width, fontSize, []), new Dictionary<int, IReadOnlyList<LogicalBounds>>()),
            styleViewport: viewport);
        coordinator.Update(viewport);

        Assert.That(label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> oldStyle), Is.True);
        Assert.That(oldStyle.Value, Is.EqualTo(new RgbaColor(32, 48, 64, 255)));
        Assert.That(oldStyle.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: oldParent)));
        Assert.That(root.TryGetLayoutBounds(label, out LayoutBox oldBounds), Is.True);
        Assert.That(oldBounds.BorderBox.Width, Is.EqualTo(100));
        Assert.That(oldBounds.BorderBox.Height, Is.EqualTo(24));

        Assert.That(oldParent.RemoveChild(label), Is.True);
        var hiddenPage = new UiElement();
        hiddenPage.AddClass("hidden-page");
        hiddenPage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        hiddenPage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var freshWrapper = new UiElement();
        freshWrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        freshWrapper.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        freshWrapper.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        freshWrapper.AddChild(label);
        hiddenPage.AddChild(freshWrapper);
        root.AddChild(hiddenPage);

        Assert.That(freshWrapper.EffectivePropertyKeys, Is.Empty,
            "The wrapper has no resolved output before the hidden page's first update.");
        Assert.That(label.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out IEffectiveStyle attachedOldStyle), Is.True);
        Assert.That(attachedOldStyle.ValueUntyped, Is.EqualTo(new RgbaColor(32, 48, 64, 255)),
            "The reused label still has its red stored colour before the first hidden update.");
        Assert.That(attachedOldStyle.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: oldParent)));

        coordinator.Update(viewport);

        Assert.That(freshWrapper.EffectivePropertyKeys, Is.Empty,
            "The new wrapper has no stored style output and must not stop clearing below the hidden page.");
        Assert.That(label.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out _), Is.False,
            "The first hidden update clears the reused label's old stored colour.");
        Assert.That(label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> hidden), Is.True);
        Assert.That(hidden.Value, Is.EqualTo(new RgbaColor(80, 96, 112, 255)));
        Assert.That(hidden.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: freshWrapper)));
        Assert.That(hiddenPage.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> pageStyle), Is.True);
        Assert.That(pageStyle.Value, Is.EqualTo(new RgbaColor(80, 96, 112, 255)));
        Assert.That(pageStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(pageStyle.Source.Selector, Is.EqualTo(".hidden-page"));
        Assert.That(root.TryGetLayoutBounds(label, out _), Is.False,
            "Reading hidden style does not publish layout for the omitted page.");
        Assert.That(label.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out _), Is.False,
            "The hidden read returns the current cascade without storing its result.");

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".old-parent", Deferred("color", "#203040", CompiledStyleDeclarationKind.DeferredLonghand)),
            new StyleRule(".hidden-page",
                Deferred("display", "none", CompiledStyleDeclarationKind.DeferredLonghand),
                Deferred("color", "#708090", CompiledStyleDeclarationKind.DeferredLonghand))
        ])]);
        coordinator.Update(viewport);

        Assert.That(label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> changedWhileHidden), Is.True);
        Assert.That(changedWhileHidden.Value, Is.EqualTo(new RgbaColor(112, 128, 144, 255)));
        Assert.That(changedWhileHidden.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: freshWrapper)));
        Assert.That(hiddenPage.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> changedPageStyle), Is.True);
        Assert.That(changedPageStyle.Value, Is.EqualTo(new RgbaColor(112, 128, 144, 255)));
        Assert.That(changedPageStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(changedPageStyle.Source.Selector, Is.EqualTo(".hidden-page"));
        Assert.That(root.TryGetLayoutBounds(label, out _), Is.False);
        Assert.That(label.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out _), Is.False);

        hiddenPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutBounds(label, out LayoutBox revealedBounds), Is.True);
        Assert.That(revealedBounds.BorderBox.Width, Is.EqualTo(100));
        Assert.That(revealedBounds.BorderBox.Height, Is.EqualTo(24));
        Assert.That(label.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> revealed), Is.True);
        Assert.That(revealed.Value, Is.EqualTo(new RgbaColor(112, 128, 144, 255)));
        Assert.That(revealed.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: freshWrapper)));
    }

    [Test]
    public void Hosted_hidden_typed_reads_return_initial_nullable_and_inherited_text_without_layout()
    {
        using var root = new UiRoot();
        var page = new UiElement();
        page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var child = new UiElement();
        child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var text = new UiText("hidden");
        page.AddChild(parent);
        parent.AddChild(child);
        child.AddChild(text);
        root.AddChild(page);

        var undeclared = new StyleProperty<int>("test-hidden-default", 17, inherited: false, StyleEffect.None);
        var nullable = new StyleProperty<string?>("test-hidden-null", null, inherited: false, StyleEffect.None);
        var inherited = new StyleProperty<string>("test-hidden-inherited", "initial", inherited: true, StyleEffect.None);
        parent.LocalStyle.Set(inherited, "parent");
        var viewport = new LogicalBounds(0, 0, 120, 80);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: static (_, _, fontSize, width, _, _) => new PreparedTextLayout(fontSize, width, fontSize, []),
            prepareInline: static (_, _, fontSize, width, _, _, _, _) => new PreparedInlineTextLayout(
                new PreparedTextLayout(fontSize, width, fontSize, []), new Dictionary<int, IReadOnlyList<LogicalBounds>>()),
            styleViewport: viewport);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(child, out _), Is.False,
            "The page has never participated in layout before its first typed style reads.");
        Assert.That(child.TryGetEffectiveStyle(undeclared, out EffectiveStyle<int> defaultValue), Is.True);
        Assert.That(defaultValue, Is.EqualTo(new EffectiveStyle<int>(17, new StyleSource(StyleOrigin.Initial))));
        Assert.That(child.TryGetEffectiveStyle(nullable, out EffectiveStyle<string?> nullValue), Is.True);
        Assert.That(nullValue.Value, Is.Null);
        Assert.That(nullValue.Source, Is.EqualTo(new StyleSource(StyleOrigin.Initial)));
        Assert.That(text.TryGetEffectiveStyle(inherited, out EffectiveStyle<string> textValue), Is.True);
        Assert.That(textValue.Value, Is.EqualTo("parent"));
        Assert.That(textValue.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: child)));
        Assert.That(root.TryGetLayoutBounds(child, out _), Is.False);
    }

    [Test]
    public void TypedReuseRetainsSourceAndChangedCascadeInputsMatchFreshResolution()
    {
        var root = new UiRoot();
        var parent = new UiElement();
        var target = new UiElement();
        target.AddClass("target");
        parent.LocalStyle.Set(StyleProperties.Color, new RgbaColor(20, 40, 60, 255));
        parent.AddChild(target);
        root.AddChild(parent);
        var resolver = new StyleResolver();

        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> first), Is.True);
        Assert.That(first, Is.EqualTo(new EffectiveStyle<RgbaColor>(new RgbaColor(20, 40, 60, 255),
            new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent))));
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out var firstBoxed), Is.True);

        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> repeated), Is.True);
        Assert.That(repeated, Is.EqualTo(first));
        Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Color, out var repeatedBoxed), Is.True);
        Assert.That(repeatedBoxed, Is.SameAs(firstBoxed), "An unchanged typed cascade keeps its effective-style snapshot.");

        parent.LocalStyle.Set(StyleProperties.Color, new RgbaColor(30, 50, 70, 255));
        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> inherited), Is.True);
        Assert.That(inherited.Value, Is.EqualTo(new RgbaColor(30, 50, 70, 255)));
        Assert.That(inherited.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent)));
        AssertMatchesFreshResolver(root, target, inherited);

        var theme = new StyleSheet([new StyleRule(".target",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new RgbaColor(1, 2, 3, 255))))]);
        root.SetThemeStyleSheets([theme]);
        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> themed), Is.True);
        Assert.That(themed.Value, Is.EqualTo(new RgbaColor(1, 2, 3, 255)));
        Assert.That(themed.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        AssertMatchesFreshResolver(root, target, themed);

        root.SetStyleSheets([new StyleSheet([new StyleRule(".target",
            Deferred("--accent", "#405060", CompiledStyleDeclarationKind.CustomProperty),
            Deferred("color", "var(--accent)", CompiledStyleDeclarationKind.DeferredLonghand))])]);
        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> authored), Is.True);
        Assert.That(authored.Value, Is.EqualTo(new RgbaColor(64, 80, 96, 255)));
        Assert.That(authored.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        AssertMatchesFreshResolver(root, target, authored);

        root.SetStyleSheets([new StyleSheet([new StyleRule(".target",
            Deferred("--accent", "#506070", CompiledStyleDeclarationKind.CustomProperty),
            Deferred("color", "var(--accent)", CompiledStyleDeclarationKind.DeferredLonghand))])]);
        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> changed), Is.True);
        Assert.That(changed.Value, Is.EqualTo(new RgbaColor(80, 96, 112, 255)));
        Assert.That(changed.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        AssertMatchesFreshResolver(root, target, changed);
    }

    [Test]
    public void Hosted_hover_updates_inherited_text_and_inline_change_matches_fresh_resolution()
    {
        using var root = new UiRoot { ResolveAllStyles = false };
        var parent = new UiElement { Id = "parent" };
        var text = new UiText("caption");
        // UiText alone does not need the element-descendant reuse proof.
        var child = new UiElement();
        parent.AddChild(text);
        parent.AddChild(child);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#parent", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(10, 20, 30, 255)))),
            new StyleRule("#parent:hover", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(40, 50, 60, 255))))])]);

        var resolver = new StyleResolver();
        resolver.UpdateHosted(root, 320, 200);

        parent.SetInteractionState(hovered: true);
        resolver.UpdateHosted(root, 320, 200, new HashSet<UiElement> { parent });
        Assert.That(text.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> hoveredText), Is.True);
        Assert.That(hoveredText.Value, Is.EqualTo(new RgbaColor(40, 50, 60, 255)));
        Assert.That(hoveredText.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent)));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> hoveredChild), Is.True);
        Assert.That(hoveredChild.Value, Is.EqualTo(new RgbaColor(40, 50, 60, 255)));
        Assert.That(hoveredChild.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent)));

        parent.SetInteractionState(hovered: false);
        resolver.UpdateHosted(root, 320, 200, new HashSet<UiElement> { parent });
        Assert.That(text.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> restingText), Is.True);
        Assert.That(restingText.Value, Is.EqualTo(new RgbaColor(10, 20, 30, 255)));
        Assert.That(restingText.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent)));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> restingChild), Is.True);
        Assert.That(restingChild.Value, Is.EqualTo(new RgbaColor(10, 20, 30, 255)));
        Assert.That(restingChild.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent)));

        RgbaColor inlineColour = new(70, 80, 90, 255);
        parent.InlineStyle.Set(StyleProperties.Color, StyleValue<RgbaColor>.From(inlineColour));

        resolver.UpdateHosted(root, 320, 200);
        Assert.That(text.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> inlineText), Is.True);
        Assert.That(inlineText.Value, Is.EqualTo(inlineColour));

        var fresh = new StyleResolver();
        fresh.Update(root, 320, 200);
        Assert.That(text.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> freshText), Is.True);
        Assert.That(inlineText, Is.EqualTo(freshText));
    }

    [Test]
    public void Non_inherited_defaults_reuse_the_current_output_and_respect_local_edits()
    {
        using var root = new UiRoot();
        var target = new UiElement();
        root.AddChild(target);

        IEffectiveStyle ResolveOpacity(StyleResolver resolver)
        {
            resolver.Update(root, 320, 200);
            Assert.That(target.TryGetUnanimatedStyleBoxed(StyleProperties.Opacity, out var output), Is.True);
            return output;
        }

        var first = new StyleResolver();
        var second = new StyleResolver();
        var initial = ResolveOpacity(first);
        Assert.That(initial, Is.EqualTo(new EffectiveStyle<double>(1d, new StyleSource(StyleOrigin.Initial))));
        Assert.That(ResolveOpacity(first), Is.SameAs(initial));

        var refreshed = ResolveOpacity(second);
        Assert.That(refreshed, Is.Not.SameAs(initial));
        Assert.That(ResolveOpacity(first), Is.SameAs(refreshed));

        // The first resolver sees no declaration on either pass, but the second has changed the stored result.
        target.LocalStyle.Set(StyleProperties.Opacity, 0.4);
        var local = ResolveOpacity(second);
        Assert.That(local, Is.EqualTo(new EffectiveStyle<double>(0.4, new StyleSource(StyleOrigin.Local))));

        target.LocalStyle.Clear(StyleProperties.Opacity);
        Assert.That(ResolveOpacity(first), Is.EqualTo(initial));

        target.LocalStyle.Set(StyleProperties.Opacity, 0.7);
        Assert.That(ResolveOpacity(first), Is.EqualTo(new EffectiveStyle<double>(0.7, new StyleSource(StyleOrigin.Local))));

        target.LocalStyle.Clear(StyleProperties.Opacity);
        var restored = ResolveOpacity(first);
        Assert.That(restored, Is.EqualTo(initial));
        Assert.That(ResolveOpacity(first), Is.SameAs(restored));
    }

    [Test]
    public void Unmatched_unsupported_custom_initial_does_not_use_the_omitted_default_reuse_path()
    {
        using var root = new UiRoot();
        var target = new UiElement();
        root.AddChild(target);
        var property = new StyleProperty<UnsupportedInitialValue>("custom-unsupported",
            new UnsupportedInitialValue(1), inherited: false, StyleEffect.Paint);
        var declaration = new StyleDeclaration<UnsupportedInitialValue>(property,
            StyleValue<UnsupportedInitialValue>.From(new UnsupportedInitialValue(2)));
        root.SetStyleSheets([new StyleSheet([new StyleRule("#other", declaration)])]);

        var resolver = new StyleResolver();
        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle first), Is.True);
        Assert.That(first.Source, Is.EqualTo(new StyleSource(StyleOrigin.Initial)));

        resolver.Update(root, 320, 200);
        Assert.That(target.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle second), Is.True);
        Assert.That(second, Is.Not.SameAs(first));
    }

    [Test]
    public void Hosted_hover_display_reveals_inherited_text()
    {
        using var root = new UiRoot { ResolveAllStyles = false };
        var parent = new UiElement { Id = "parent" };
        var text = new UiText("caption");
        parent.AddChild(text);
        root.AddChild(parent);
        var colour = new RgbaColor(10, 20, 30, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#parent", new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                StyleValue<LayoutDisplay>.From(LayoutDisplay.Block))),
            new StyleRule("#parent:hover", new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                StyleValue<LayoutDisplay>.From(LayoutDisplay.None))),
            new StyleRule("#parent", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(colour)))])]);

        var resolver = new StyleResolver();
        resolver.UpdateHosted(root, 320, 200);

        parent.SetInteractionState(hovered: true);
        resolver.UpdateHosted(root, 320, 200, new HashSet<UiElement> { parent });
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> hoveredDisplay), Is.True);
        Assert.That(hoveredDisplay.Value, Is.EqualTo(LayoutDisplay.None));

        parent.SetInteractionState(hovered: false);
        resolver.UpdateHosted(root, 320, 200, new HashSet<UiElement> { parent });

        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> visibleDisplay), Is.True);
        Assert.That(visibleDisplay.Value, Is.EqualTo(LayoutDisplay.Block));
        Assert.That(text.Text, Is.EqualTo("caption"));
        Assert.That(text.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> inheritedText), Is.True);
        Assert.That(inheritedText.Value, Is.EqualTo(colour));
        Assert.That(inheritedText.Source, Is.EqualTo(new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent)));
    }

    [Test]
    public void Typography_values_reuse_default_and_explicit_values_without_reusing_changed_measurement_inputs()
    {
        var root = new UiRoot();
        root.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Multiplier(1.5));
        var inherited = new UiElement();
        inherited.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        inherited.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        inherited.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var explicitValues = new UiElement();
        explicitValues.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        explicitValues.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        explicitValues.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        explicitValues.LocalStyle.Set(StyleProperties.FontWeight, new FontWeight(625));
        explicitValues.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(18));
        var neighbour = new UiElement();
        neighbour.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        neighbour.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        neighbour.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(inherited);
        root.AddChild(explicitValues);
        root.AddChild(neighbour);
        var resolver = new StyleResolver();

        resolver.Update(root, 320, 200);
        Assert.That(inherited.TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> defaultWeight), Is.True);
        Assert.That(inherited.TryGetEffectiveStyle(StyleProperties.LineHeight, out EffectiveStyle<LineHeight> inheritedLineHeight), Is.True);
        Assert.That(explicitValues.TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> explicitWeight), Is.True);
        Assert.That(explicitValues.TryGetEffectiveStyle(StyleProperties.LineHeight, out EffectiveStyle<LineHeight> explicitLineHeight), Is.True);
        Assert.That(neighbour.TryGetUnanimatedStyleBoxed(StyleProperties.FontWeight, out IEffectiveStyle defaultNeighbourWeight), Is.True);
        Assert.That(neighbour.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle defaultNeighbourLineHeight), Is.True);
        Assert.That(inherited.TryGetUnanimatedStyleBoxed(StyleProperties.FontWeight, out IEffectiveStyle defaultWeightBox), Is.True);
        Assert.That(inherited.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle inheritedLineHeightBox), Is.True);
        Assert.That(explicitValues.TryGetUnanimatedStyleBoxed(StyleProperties.FontWeight, out IEffectiveStyle explicitWeightBox), Is.True);
        Assert.That(explicitValues.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle explicitLineHeightBox), Is.True);

        resolver.Update(root, 320, 200);

        Assert.That(inherited.TryGetUnanimatedStyleBoxed(StyleProperties.FontWeight, out IEffectiveStyle repeatedDefaultWeight), Is.True);
        Assert.That(inherited.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle repeatedInheritedLineHeight), Is.True);
        Assert.That(explicitValues.TryGetUnanimatedStyleBoxed(StyleProperties.FontWeight, out IEffectiveStyle repeatedExplicitWeight), Is.True);
        Assert.That(explicitValues.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle repeatedExplicitLineHeight), Is.True);
        Assert.That(neighbour.TryGetUnanimatedStyleBoxed(StyleProperties.FontWeight, out IEffectiveStyle repeatedNeighbourWeight), Is.True);
        Assert.That(neighbour.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle repeatedNeighbourLineHeight), Is.True);
        Assert.That(repeatedDefaultWeight, Is.SameAs(defaultWeightBox));
        Assert.That(repeatedInheritedLineHeight, Is.SameAs(inheritedLineHeightBox));
        Assert.That(repeatedExplicitWeight, Is.SameAs(explicitWeightBox));
        Assert.That(repeatedExplicitLineHeight, Is.SameAs(explicitLineHeightBox));
        Assert.That(repeatedNeighbourWeight, Is.SameAs(defaultNeighbourWeight));
        Assert.That(repeatedNeighbourLineHeight, Is.SameAs(defaultNeighbourLineHeight));
        Assert.That(explicitWeight.Value, Is.EqualTo(new FontWeight(625)));
        Assert.That(explicitLineHeight.Value, Is.EqualTo(LineHeight.Pixels(18)));
        Assert.That(defaultWeight.Value, Is.EqualTo(FontWeight.Normal));
        Assert.That(inheritedLineHeight.Value, Is.EqualTo(LineHeight.Multiplier(1.5)));

        inherited.LocalStyle.Set(StyleProperties.FontSize, 12d);
        resolver.Update(root, 320, 200);
        Assert.That(inherited.TryGetEffectiveStyle(StyleProperties.LineHeight, out inheritedLineHeight), Is.True);
        Assert.That(inheritedLineHeight.Value, Is.EqualTo(LineHeight.Multiplier(1.5)));
        Assert.That(inheritedLineHeight.Value.Resolve(12), Is.EqualTo(18));
        Assert.That(neighbour.TryGetUnanimatedStyleBoxed(StyleProperties.LineHeight, out IEffectiveStyle unchangedNeighbourLineHeight), Is.True);
        Assert.That(unchangedNeighbourLineHeight, Is.SameAs(defaultNeighbourLineHeight));
    }

    [Test]
    public void Changed_weight_and_inherited_line_height_reach_label_measurement()
    {
        var root = new UiRoot();
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Multiplier(1.5));
        var label = new Label { Text = "Measured label" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        root.AddChild(label);
        var prepared = new List<(double FontSize, FontWeight Weight, TextSpacing Spacing)>();
        var viewport = new LogicalBounds(0, 0, 200, 100);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: (text, _, fontSize, width, weight, spacing) =>
            {
                prepared.Add((fontSize, weight, spacing));
                return new PreparedTextLayout(fontSize, width, fontSize, []);
            },
            measureText: (text, _, fontSize, _, weight, _, _, spacing) =>
            {
                prepared.Add((fontSize, weight, spacing));
                return new TextContentMetrics(60, 60, spacing.LineHeight ?? fontSize);
            },
            styleViewport: viewport);
        coordinator.Update(viewport);
        prepared.Clear();

        label.LocalStyle.Set(StyleProperties.FontSize, 12d);
        label.LocalStyle.Set(StyleProperties.FontWeight, new FontWeight(650));
        coordinator.Update(viewport);

        Assert.That(prepared, Is.Not.Empty);
        Assert.That(prepared, Does.Contain((12d, new FontWeight(650), new TextSpacing(18))));
    }

    private static object Deferred(string key, string value, CompiledStyleDeclarationKind kind) =>
        CompiledUiRegistry.CreateDefault().MakeDeclaration(new CompiledStyleValue(key, StyleKeyword.Value,
            CompiledValue.From(value), DeclarationKind: kind));

    private static void AssertMatchesFreshResolver(UiRoot root, UiElement target, EffectiveStyle<RgbaColor> actual)
    {
        var fresh = new StyleResolver();
        fresh.Update(root, 320, 200);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> expected), Is.True);
        Assert.That(actual.Value, Is.EqualTo(expected.Value));
        Assert.That(actual.Source, Is.EqualTo(expected.Source));
    }
}

[TestFixture]
public sealed class LibraryCssVariableCoverageTests
{
    [Test]
    public void Component_custom_property_is_available_inside_its_scope_only()
    {
        using var root = new UiRoot();
        var component = new VariableProbe();
        component.AddClass("palette");
        component.SetComponentDefaults(new StyleSheet([
            new StyleRule(".palette", Custom("--probe-ink", "#405060"))
        ]));
        var unrelated = new VariableProbe();
        unrelated.AddClass("palette");
        root.AddChild(component);
        root.AddChild(unrelated);

        _ = new StyleResolver().Update(root);
        Assert.That(component.TryGetEffectiveStyle(VariableProbe.Ink, out EffectiveStyle<RgbColor> ink), Is.True);
        Assert.That(ink.Value, Is.EqualTo(new RgbColor(64, 80, 96)));
        Assert.That(unrelated.TryGetEffectiveStyle(VariableProbe.Ink, out EffectiveStyle<RgbColor> outsideInk), Is.True);
        Assert.That(outsideInk.Value, Is.EqualTo(VariableProbe.Ink.InitialValue));
    }

    [Test]
    public void Consuming_control_uses_inherited_and_local_variables_without_discovering_its_keys_on_neighbours()
    {
        using var root = new UiRoot();
        root.AddClass("palette");
        var first = new VariableProbe();
        first.AddClass("first");
        var second = new VariableProbe();
        second.AddClass("second");
        var sibling = new UiElement();
        var text = new UiText("unrelated");
        sibling.AddChild(text);
        root.AddChild(first);
        root.AddChild(second);
        root.AddChild(sibling);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".palette", new StyleDeclaration<double>(StyleProperties.FontSize,
                    StyleValue<double>.From(10)), Custom("--palette-ink", "#102030"),
                Custom("--probe-ink", "var(--palette-ink, #010203)"), Custom("--probe-size", "1rem")),
            new StyleRule(".first", Custom("--probe-ink", "#405060")),
            new StyleRule(".second", new StyleDeclaration<double>(StyleProperties.FontSize,
                StyleValue<double>.From(12)), Custom("--probe-size", "calc(4px + 1em + 1rem)"))
        ])]);

        var resolver = new StyleResolver();
        Assert.That(resolver.Update(root), Is.True);
        Assert.That(first.TryGetEffectiveStyle(VariableProbe.Ink, out EffectiveStyle<RgbColor> firstInk), Is.True);
        Assert.That(firstInk.Value, Is.EqualTo(new RgbColor(64, 80, 96)));
        Assert.That(second.TryGetEffectiveStyle(VariableProbe.Ink, out EffectiveStyle<RgbColor> secondInk), Is.True);
        Assert.That(secondInk.Value, Is.EqualTo(new RgbColor(16, 32, 48)));
        Assert.That(first.TryGetEffectiveStyle(VariableProbe.Size, out EffectiveStyle<double> firstSize), Is.True);
        Assert.That(firstSize.Value, Is.EqualTo(10), "The inherited rem uses the root font size.");
        Assert.That(second.TryGetEffectiveStyle(VariableProbe.Size, out EffectiveStyle<double> secondSize), Is.True);
        Assert.That(secondSize.Value, Is.EqualTo(26), "The expression uses the element's 12px font and the root's 10px font.");
        Assert.That(first.TryGetUnanimatedStyleBoxed(VariableProbe.Size, out _), Is.True);
        Assert.That(sibling.TryGetUnanimatedStyleBoxed(VariableProbe.Size, out _), Is.False);
        Assert.That(text.TryGetEffectiveStyleBoxed(VariableProbe.Size, out _), Is.False);

        first.LocalStyle.Set(VariableProbe.Ink, new RgbColor(70, 80, 90));
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".palette", new StyleDeclaration<double>(StyleProperties.FontSize,
                    StyleValue<double>.From(10)), Custom("--palette-ink", "#a0b0c0"),
                Custom("--probe-ink", "var(--palette-ink, #010203)"), Custom("--probe-size", "2rem")),
            new StyleRule(".second", new StyleDeclaration<double>(StyleProperties.FontSize,
                StyleValue<double>.From(12)), Custom("--probe-size", "calc(4px + 1em + 1rem)"))
        ])]);
        Assert.That(resolver.Update(root), Is.True, "A changed consumed size asks for layout.");
        Assert.That(first.TryGetEffectiveStyle(VariableProbe.Ink, out firstInk), Is.True);
        Assert.That(firstInk.Value, Is.EqualTo(new RgbColor(70, 80, 90)), "A typed local value wins over its CSS variable.");
        Assert.That(second.TryGetEffectiveStyle(VariableProbe.Size, out secondSize), Is.True);
        Assert.That(secondSize.Value, Is.EqualTo(26));
        first.LocalStyle.Clear(VariableProbe.Ink);
        Assert.That(resolver.Update(root), Is.False, "Only colour changes after the local value is removed.");
        Assert.That(first.TryGetEffectiveStyle(VariableProbe.Ink, out firstInk), Is.True);
        Assert.That(firstInk.Value, Is.EqualTo(new RgbColor(160, 176, 192)), "Clearing local style reveals the current inherited CSS value.");

        root.SetStyleSheets([new StyleSheet([new StyleRule(".palette",
            new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(10)))])]);
        Assert.That(resolver.Update(root), Is.True);
        Assert.That(first.TryGetEffectiveStyle(VariableProbe.Ink, out firstInk), Is.True);
        Assert.That(firstInk.Value, Is.EqualTo(VariableProbe.Ink.InitialValue));
        Assert.That(first.TryGetEffectiveStyle(VariableProbe.Size, out firstSize), Is.True);
        Assert.That(firstSize.Value, Is.EqualTo(VariableProbe.Size.InitialValue));
        Assert.That(sibling.TryGetUnanimatedStyleBoxed(VariableProbe.Size, out _), Is.False);
        Assert.That(text.TryGetEffectiveStyleBoxed(VariableProbe.Size, out _), Is.False);
    }

    [Test]
    public void Present_wrong_type_reports_the_consuming_variable_declaration_and_uses_the_initial_value()
    {
        using var root = new UiRoot();
        root.AddClass("palette");
        var target = new VariableProbe();
        target.Id = "probe";
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".palette", Custom("--probe-size", "#123456", "rule:0:0"))])]);

        new StyleResolver().Update(root);

        Assert.That(target.TryGetEffectiveStyle(VariableProbe.Size, out EffectiveStyle<double> size), Is.True);
        Assert.That(size.Value, Is.EqualTo(VariableProbe.Size.InitialValue));
        StyleResolutionDiagnostic diagnostic = root.StyleDiagnostics.Single();
        Assert.That(diagnostic.Element, Is.SameAs(target));
        Assert.That(diagnostic.PropertyName, Is.EqualTo("--probe-size"));
        Assert.That(diagnostic.DeclarationIdentity, Is.EqualTo("rule:0:0"));

        root.SetStyleSheets([new StyleSheet([new StyleRule(".palette", Custom("--probe-size", "auto", "rule:0:1"))])]);
        new StyleResolver().Update(root);
        diagnostic = root.StyleDiagnostics.Single();
        Assert.That(diagnostic.PropertyName, Is.EqualTo("--probe-size"));
        Assert.That(diagnostic.DeclarationIdentity, Is.EqualTo("rule:0:1"));
        Assert.That(diagnostic.Reason, Does.Not.Contain("padding-left"));
    }

    [Test]
    public void Hidden_read_uses_the_latest_inherited_variable_without_publishing_the_value()
    {
        using var root = new UiRoot();
        root.AddClass("palette");
        var wrapper = new UiElement();
        wrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var target = new VariableProbe();
        wrapper.AddChild(target);
        root.AddChild(wrapper);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".palette",
            Custom("--probe-ink", "#203040"), Custom("--probe-size", "24px"))])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        target.ClearStoredStyleOutput();
        root.SetStyleSheets([new StyleSheet([new StyleRule(".palette",
            Custom("--probe-ink", "#506070"), Custom("--probe-size", "2rem"))])]);

        EffectiveStyle<double> hidden = (EffectiveStyle<double>)resolver.ResolveHiddenStyle(root, target,
            VariableProbe.Size, new LogicalBounds(0, 0, 400, 200));

        Assert.That(hidden.Value, Is.EqualTo(StyleProperties.FontSize.InitialValue * 2));
        Assert.That(hidden.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(target.TryGetUnanimatedStyleBoxed(VariableProbe.Size, out _), Is.False);
    }

    [Test]
    public void Hidden_explicit_typed_inherit_uses_the_parent_consumers_current_variable_value()
    {
        using var root = new UiRoot();
        var parent = new VariableProbe();
        parent.AddClass("parent");
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var target = new VariableProbe();
        target.AddClass("inherit");
        parent.AddChild(target);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".parent", new StyleDeclaration<double>(StyleProperties.FontSize,
                StyleValue<double>.From(12)), Custom("--probe-size", "2em")),
            new StyleRule(".inherit", new StyleDeclaration<double>(VariableProbe.Size, StyleValue<double>.Inherit))
        ])]);

        var resolver = new StyleResolver();
        resolver.Update(root);
        target.ClearStoredStyleOutput();

        EffectiveStyle<double> hidden = (EffectiveStyle<double>)resolver.ResolveHiddenStyle(root, target,
            VariableProbe.Size, new LogicalBounds(0, 0, 400, 200));

        Assert.That(hidden.Value, Is.EqualTo(24));
        Assert.That(hidden.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(target.TryGetUnanimatedStyleBoxed(VariableProbe.Size, out _), Is.False);
    }

    private sealed class VariableProbe : UiElement
    {
        internal static readonly StyleProperty<RgbColor> Ink = new("--probe-ink", new RgbColor(1, 2, 3),
            inherited: false, StyleEffect.Paint);
        internal static readonly StyleProperty<double> Size = new("--probe-size", 5,
            inherited: false, StyleEffect.Layout, value => double.IsFinite(value) && value > 0);

        internal VariableProbe()
        {
            UseCssVariable(Ink);
            UseCssVariable(Size);
        }

        internal void SetComponentDefaults(StyleSheet sheet) => SetComponentStyleSheets([sheet]);
    }

    private static AuthoredCssDeclaration Custom(string key, string value, string identity = "") =>
        (AuthoredCssDeclaration)CompiledUiRegistry.CreateDefault().MakeDeclaration(new CompiledStyleValue(key,
            StyleKeyword.Value, CompiledValue.From(value), DeclarationKind: CompiledStyleDeclarationKind.CustomProperty), identity: identity);
}
