using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
internal sealed class SpacingValueResolutionTests
{
    [Test]
    public void Em_rem_auto_and_negative_margin_resolve_after_compiled_form_round_trip()
    {
        const string source = """
            <style>
              :root { font-size: 20px; }
              #parent { font-size: 10px; margin: -2em 1rem; padding: 1em; padding-left: calc(1em - 2px - 1em + 6px); gap: 2rem; }
              #variable { --space: 1.5em; padding-left: var(--space); }
              #automatic { margin-left: auto; margin-right: 0; }
            </style>
            <div id="parent"><div id="variable"></div><div id="automatic"></div></div>
            """;
        CompiledUiDescription authored = HtmlUiCompiler.Compile(source, "spacing-values.html");
        using var bytes = new MemoryStream();
        CompiledUiCodec.Write(bytes, authored);
        bytes.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(bytes);
        Assert.That(decoded.Rules.SelectMany(rule => rule.Declarations)
            .Any(declaration => declaration.DeclarationKind == CompiledStyleDeclarationKind.TypedSpacing), Is.True);

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement variable = prepared.Instance.Find<UiElement>("variable")!;
        UiElement automatic = prepared.Instance.Find<UiElement>("automatic")!;
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.MarginTop, out EffectiveStyle<double> top), Is.True);
        Assert.That(top.Value, Is.EqualTo(-20));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.MarginRight, out EffectiveStyle<double> right), Is.True);
        Assert.That(right.Value, Is.EqualTo(20));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.PaddingTop, out EffectiveStyle<double> padding), Is.True);
        Assert.That(padding.Value, Is.EqualTo(10));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> foldedPadding), Is.True);
        Assert.That(foldedPadding.Value, Is.EqualTo(4));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.Gap, out EffectiveStyle<double> gap), Is.True);
        Assert.That(gap.Value, Is.EqualTo(40));
        Assert.That(variable.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> variablePadding), Is.True);
        Assert.That(variablePadding.Value, Is.EqualTo(15));
        Assert.That(automatic.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);
        Assert.That(automatic.IsMarginAuto(LayoutProperties.MarginRight), Is.False);
    }

    [Test]
    public void Font_changes_and_parent_auto_to_zero_are_reflected_by_the_next_style_pass()
    {
        const string source = """
            <div id="form"><div id="parent"><div id="child"></div></div></div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "spacing-invalidation.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.LocalStyle.Set(StyleProperties.FontSize, 20);
        StyleSheet sheet = MakeSheet();
        root.SetStyleSheets([sheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement child = prepared.Instance.Find<UiElement>("child")!;
        Assert.That(parent.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);
        Assert.That(child.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> firstPadding), Is.True);
        Assert.That(firstPadding.Value, Is.EqualTo(12));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> firstRootPadding), Is.True);
        Assert.That(firstRootPadding.Value, Is.EqualTo(22));

        parent.LocalStyle.Set(StyleProperties.FontSize, 20);
        resolver.Update(root);
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> resizedPadding), Is.True);
        Assert.That(resizedPadding.Value, Is.EqualTo(22));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> unchangedRootPadding), Is.True);
        Assert.That(unchangedRootPadding.Value, Is.EqualTo(22));
        Assert.That(child.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);

        root.LocalStyle.Set(StyleProperties.FontSize, 30);
        resolver.Update(root);
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> parentFontPadding), Is.True);
        Assert.That(parentFontPadding.Value, Is.EqualTo(22));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> rootFontPadding), Is.True);
        Assert.That(rootFontPadding.Value, Is.EqualTo(32));
        parent.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Pixels(0));
        resolver.Update(root);
        Assert.That(parent.IsMarginAuto(LayoutProperties.MarginLeft), Is.False);
        Assert.That(child.IsMarginAuto(LayoutProperties.MarginLeft), Is.False);

        Assert.That(resolver.Update(root), Is.False, "An equal spacing and font update does not invalidate layout.");
        var freshResolver = new StyleResolver();
        freshResolver.Update(root);
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> freshlyResolved), Is.True);
        Assert.That(freshlyResolved.Value, Is.EqualTo(parentFontPadding.Value));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingRight, out EffectiveStyle<double> freshlyResolvedRoot), Is.True);
        Assert.That(freshlyResolvedRoot.Value, Is.EqualTo(rootFontPadding.Value));

        static StyleSheet MakeSheet() => new([
            new StyleRule("#parent",
                new SpacingDeclaration(LayoutProperties.MarginLeft, LayoutLength.Auto),
                new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(10))),
            new StyleRule("#child",
                new StyleDeclaration<double>(LayoutProperties.MarginLeft, StyleValue<double>.Inherit),
                new SpacingDeclaration(LayoutProperties.PaddingLeft, LayoutLength.Calc(pixels: 2, em: 1)),
                new SpacingDeclaration(LayoutProperties.PaddingRight, LayoutLength.Calc(pixels: 2, rem: 1)))
        ]);
    }

    [Test]
    public void Compiled_em_and_rem_spacing_moves_wrapped_action_hits_and_recovers()
    {
        const string source = """
            <style>
              :root { font-size: 20px; }
              #actions {
                display: flex;
                flex-wrap: wrap;
                width: 130px;
                box-sizing: content-box;
                padding: 1em;
                column-gap: 1em;
                row-gap: 1rem;
                font-size: 10px;
              }
              #leading, #trailing {
                width: 60px;
                height: 24px;
                flex-shrink: 0;
                display: block;
              }
              #trailing { margin-left: auto; }
            </style>
            <div id="actions"><button id="leading">Back</button><button id="trailing">Next</button></div>
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "spacing-actions.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        UiElement actions = prepared.Instance.Find<UiElement>("actions")!;
        var leading = prepared.Instance.Find<Button>("leading")!;
        var trailing = prepared.Instance.Find<Button>("trailing")!;
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(40, 40, size * 1.2));
        var viewport = new LogicalBounds(0, 0, 220, 140);
        coordinator.Update(viewport);

        Assert.That(coordinator.TryGetDisplayPlacement(leading, out LogicalBounds initialLeading, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(trailing, out LogicalBounds initialTrailing, out _), Is.True);
        Assert.That((initialLeading.X, initialLeading.Y, initialTrailing.X, initialTrailing.Y),
            Is.EqualTo((10d, 10d, 80d, 10d)));
        AssertHitIs(coordinator, trailing, initialTrailing.X + 30, initialTrailing.Y + 12);

        actions.LocalStyle.Set(StyleProperties.FontSize, 11d);
        coordinator.Update(viewport);

        Assert.That(coordinator.TryGetDisplayPlacement(leading, out LogicalBounds wrappedLeading, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(trailing, out LogicalBounds wrappedTrailing, out _), Is.True);
        Assert.That((wrappedLeading.X, wrappedLeading.Y, wrappedTrailing.X, wrappedTrailing.Y),
            Is.EqualTo((11d, 11d, 81d, 55d)));
        _ = coordinator.TryGetActualElementHitPlacement(initialTrailing.X + 30, initialTrailing.Y + 12,
            out UiElement? oldHit, out _, out _, out _, completedLayoutOnly: true);
        Assert.That(oldHit, Is.Not.SameAs(trailing));
        AssertHitIs(coordinator, trailing, wrappedTrailing.X + 30, wrappedTrailing.Y + 12);

        root.LocalStyle.Set(StyleProperties.FontSize, 30d);
        coordinator.Update(viewport);

        Assert.That(coordinator.TryGetDisplayPlacement(leading, out LogicalBounds rootChangedLeading, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(trailing, out LogicalBounds rootChangedTrailing, out _), Is.True);
        Assert.That((rootChangedLeading.X, rootChangedLeading.Y), Is.EqualTo((wrappedLeading.X, wrappedLeading.Y)));
        Assert.That((rootChangedTrailing.X, rootChangedTrailing.Y), Is.EqualTo((wrappedTrailing.X, 65d)));
        _ = coordinator.TryGetActualElementHitPlacement(wrappedTrailing.X + 30, wrappedTrailing.Y + 4,
            out UiElement? movedOldHit, out _, out _, out _, completedLayoutOnly: true);
        Assert.That(movedOldHit, Is.Not.SameAs(trailing));
        AssertHitIs(coordinator, trailing, rootChangedTrailing.X + 30, rootChangedTrailing.Y + 12);

        root.LocalStyle.Clear(StyleProperties.FontSize);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(trailing, out LogicalBounds rootRecoveredTrailing, out _), Is.True);
        Assert.That(rootRecoveredTrailing, Is.EqualTo(wrappedTrailing));

        actions.LocalStyle.Clear(StyleProperties.FontSize);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(leading, out LogicalBounds recoveredLeading, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(trailing, out LogicalBounds recoveredTrailing, out _), Is.True);
        Assert.That((recoveredLeading.X, recoveredLeading.Y, recoveredTrailing.X, recoveredTrailing.Y),
            Is.EqualTo((initialLeading.X, initialLeading.Y, initialTrailing.X, initialTrailing.Y)));
        AssertHitIs(coordinator, trailing, recoveredTrailing.X + 30, recoveredTrailing.Y + 12);
    }

    [Test]
    public void Grid_resize_recalculates_variable_width_and_ratio_button_hits()
    {
        const string source = """
            <style>
              #grid {
                display: grid;
                grid-template-columns: minmax(0, 1fr);
                width: 220px;
                height: 80px;
              }
              #action {
                display: block;
                width: calc(100% - var(--inset));
                height: auto;
                --inset: 20px;
                aspect-ratio: 4 / 1;
                justify-self: start;
                align-self: flex-start;
              }
            </style>
            <div id="grid"><button id="action">Open</button></div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "grid-ratio-hit.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        UiElement grid = prepared.Instance.Find<UiElement>("grid")!;
        Button action = prepared.Instance.Find<Button>("action")!;
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(32, 32, size * 1.2));
        var viewport = new LogicalBounds(0, 0, 300, 120);
        coordinator.Update(viewport);

        using ControlFrame initialFrame = coordinator.Capture();
        CapturedControl initialDrawing = initialFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, action));
        Assert.That((initialDrawing.Bounds.X, initialDrawing.Bounds.Y,
            initialDrawing.Bounds.Width, initialDrawing.Bounds.Height), Is.EqualTo((0d, 0d, 200d, 50d)));
        AssertHitIs(coordinator, action, 100, 40);

        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        coordinator.Update(viewport);

        using ControlFrame resizedFrame = coordinator.Capture();
        CapturedControl resizedDrawing = resizedFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, action));
        Assert.That((resizedDrawing.Bounds.X, resizedDrawing.Bounds.Y,
            resizedDrawing.Bounds.Width, resizedDrawing.Bounds.Height), Is.EqualTo((0d, 0d, 120d, 30d)));
        _ = coordinator.TryGetActualElementHitPlacement(100, 40, out UiElement? staleHit,
            out _, out _, out _, completedLayoutOnly: true);
        Assert.That(staleHit, Is.Not.SameAs(action));
        AssertHitIs(coordinator, action, 100, 15);
    }

    [Test]
    public void Inline_and_local_spacing_keep_the_registered_property_and_validate_units()
    {
        var inline = new InlineStyle();
        inline.SetSpacing(LayoutProperties.MarginLeft, LayoutLengthKind.Em, -1.5);
        Assert.That(inline.Declarations.Single(), Is.TypeOf<SpacingDeclaration>());
        Assert.That(((SpacingDeclaration)inline.Declarations.Single()).Property, Is.SameAs(LayoutProperties.MarginLeft));

        var element = new UiElement();
        element.LocalStyle.SetSpacing(LayoutProperties.PaddingLeft, LayoutLength.Rem(1.25));
        Assert.That(element.LocalStyle.TryGetSpacing(LayoutProperties.PaddingLeft, out LayoutLength local), Is.True);
        Assert.That(local, Is.EqualTo(LayoutLength.Rem(1.25)));
        Assert.Throws<ArgumentOutOfRangeException>(() => element.LocalStyle.SetSpacing(LayoutProperties.Gap, LayoutLength.Spacing(LayoutLengthKind.Em, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => inline.SetSpacing(LayoutProperties.PaddingLeft, LayoutLength.Auto));
    }

    [Test]
    public void Numeric_inline_custom_property_updates_inherited_variable_geometry()
    {
        const string source = """
            <style>
              #parent { --reveal: 8; }
              #child { padding-left: calc(var(--reveal) * 1px); }
            </style>
            <div id="parent"><div id="child"></div></div>
            """;
        using PreparedUi prepared = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile(source));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement child = prepared.Instance.Find<UiElement>("child")!;
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> initialPadding), Is.True);
        Assert.That(initialPadding.Value, Is.EqualTo(8));

        parent.InlineStyle.SetCustomProperty("--reveal", 24);
        resolver.Update(root);

        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> updatedPadding), Is.True);
        Assert.That(updatedPadding.Value, Is.EqualTo(24));

        parent.InlineStyle.SetCustomProperty("--reveal", 0.75);
        resolver.Update(root);

        Assert.That(parent.InlineStyle.AuthoredCssDeclarations, Has.Count.EqualTo(1));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out updatedPadding), Is.True);
        Assert.That(updatedPadding.Value, Is.EqualTo(0.75));
        Assert.That(root.StyleDiagnostics, Is.Empty);
        Assert.Throws<ArgumentException>(() => parent.InlineStyle.SetCustomProperty("reveal", 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => parent.InlineStyle.SetCustomProperty("--reveal", double.NaN));
    }

    [Test]
    public void Typed_spacing_keeps_its_narrow_compiled_kind_and_signed_margin_value()
    {
        CompiledUiDescription basis = HtmlUiCompiler.Compile("<div id=\"target\"></div>", "typed-spacing.html");
        var declaration = new CompiledStyleValue("margin-left", StyleKeyword.Value,
            CompiledValue.From(LayoutLength.Spacing(LayoutLengthKind.Em, -1.5)),
            DeclarationKind: CompiledStyleDeclarationKind.TypedSpacing);
        var source = new CompiledUiDescription(basis.Nodes,
            [new CompiledStyleRule(Selector.Parse("#target"), [declaration,
                new CompiledStyleValue("padding-left", StyleKeyword.Value, CompiledValue.From(7d))])],
            basis.RootNodeIndex, basis.SourceMap);
        using var bytes = new MemoryStream();
        CompiledUiCodec.Write(bytes, source);
        bytes.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(bytes);

        CompiledStyleValue[] actual = decoded.Rules.Single().Declarations.ToArray();
        Assert.That(actual[0].DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.TypedSpacing));
        Assert.That(actual[0].Value.Value, Is.EqualTo(LayoutLength.Spacing(LayoutLengthKind.Em, -1.5)));
        Assert.That(actual[1].DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.Typed));
        Assert.That(actual[1].Value, Is.EqualTo(CompiledValue.From(7d)));
    }

    private static void AssertHitIs(ControlCoordinator coordinator, Button expected, double x, double y)
    {
        Assert.That(coordinator.TryGetActualElementHitPlacement(x, y, out UiElement? hit,
            out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(hit, Is.SameAs(expected));
    }
}
