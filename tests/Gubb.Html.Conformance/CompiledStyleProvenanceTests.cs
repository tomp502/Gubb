using Gubb.Compilation;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CompiledStyleProvenanceTests
{
    private const string Form = """
        <link rel="stylesheet" href="../styles/shared.css">
        <div>
          <div id="target" style="min-height: var(--missing-inline)"></div>
        </div>
        """;

    private const string LinkedCss = """
        #target {
          height: 20px;
          width: var(--missing-rule);
        }
        """;

    [TestCase(true)]
    [TestCase(false)]
    public void Appended_form_css_keeps_rule_indices_and_uses_the_ordinary_cascade(bool mapped)
    {
        var form = new CompiledUiDescription([new CompiledNodeDefinition("element", "target", "div")],
            sourceMap: mapped ? new CompiledSourceMap([]) : null);
        var defaults = GubbCssCompiler.Append(form, "div { height: 10px; }", "defaults.css");
        var compiled = GubbCssCompiler.Append(defaults, "div {\n height: 20px;\n}", "app.css");

        Assert.That(defaults.Rules, Has.Count.EqualTo(1));
        Assert.That(compiled.Rules, Has.Count.EqualTo(2));
        if (mapped)
        {
            var locations = compiled.SourceMap!.Locations;
            Assert.That(locations.Single(location => location.Kind == CompiledSourceRecordKind.Rule &&
                location.OwnerIndex == 0).File, Is.EqualTo("defaults.css"));
            Assert.That(locations.Single(location => location.Kind == CompiledSourceRecordKind.Rule &&
                location.OwnerIndex == 1).File, Is.EqualTo("app.css"));
            Assert.That(locations.Single(location => location.Kind == CompiledSourceRecordKind.RuleDeclaration &&
                location.OwnerIndex == 1), Is.EqualTo(new CompiledSourceLocation(
                    CompiledSourceRecordKind.RuleDeclaration, 1, 0, "app.css", 2, 2)));
        }
        else
        {
            Assert.That(compiled.SourceMap, Is.Null);
        }

        using var root = new UiRoot();
        var target = new UiElement { Tag = "div" };
        root.AddChild(target);
        root.SetStyleSheets([CompiledUiLoader.LoadStyleSheet(compiled)]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        Assert.That(resolver.GetEffective(target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(20)));
    }

    public enum DeclarationLocations { Duplicate, Absent, Unmapped }

    [TestCase(DeclarationLocations.Duplicate, false)]
    [TestCase(DeclarationLocations.Duplicate, true)]
    [TestCase(DeclarationLocations.Absent, false)]
    [TestCase(DeclarationLocations.Absent, true)]
    [TestCase(DeclarationLocations.Unmapped, false)]
    [TestCase(DeclarationLocations.Unmapped, true)]
    public void Compiled_declaration_diagnostics_retain_provenance(DeclarationLocations source, bool styleSheetOnly)
    {
        DirectoryInfo project = Directory.CreateTempSubdirectory("gubb-provenance-");
        try
        {
            string htmlPath = Path.Combine(project.CreateSubdirectory("forms").FullName, "form.html");
            string cssPath = Path.Combine(project.CreateSubdirectory("styles").FullName, "shared.css");
            File.WriteAllText(htmlPath, Form);
            File.WriteAllText(cssPath, LinkedCss);

            CompiledUiDescription compiled = CompileProjectForm(htmlPath, project.FullName);
            var locations = compiled.SourceMap!.Locations;
            CompiledSourceLocation rule = locations.Single(location =>
                location.Kind == CompiledSourceRecordKind.RuleDeclaration && location.ItemIndex == 1);
            CompiledSourceLocation inline = locations.Single(location => location.Kind == CompiledSourceRecordKind.InlineDeclaration);
            CompiledSourceMap? sourceMap = source switch
            {
                DeclarationLocations.Duplicate => new([.. locations,
                    rule with { File = "later.css", Line = 9, Column = 8 },
                    inline with { File = "later.html", Line = 7, Column = 6 }]),
                DeclarationLocations.Unmapped => new(locations.Where(location => location != rule && location != inline).ToArray()),
                _ => null
            };
            var description = new CompiledUiDescription(compiled.Nodes, compiled.Rules, compiled.RootNodeIndex, sourceMap);
            using var stream = new MemoryStream();
            CompiledUiCodec.Write(stream, description);
            stream.Position = 0;
            CompiledUiDescription decoded = CompiledUiCodec.Read(stream);

            using var root = new UiRoot();
            using PreparedUi? prepared = styleSheetOnly ? null : CompiledUiLoader.Prepare(decoded);
            UiElement target;
            if (prepared is null)
            {
                target = new UiElement { Id = "target", Tag = "div" };
                root.AddChild(target);
                root.SetStyleSheets([CompiledUiLoader.LoadStyleSheet(decoded)]);
            }
            else
            {
                root.AddChild(prepared.Instance);
                root.SetStyleSheets([prepared.StyleSheet]);
                target = prepared.Instance.Find<UiElement>("target")!;
            }

            var resolver = new StyleResolver();
            resolver.Update(root);

            bool mapped = source == DeclarationLocations.Duplicate;
            (string? File, int? Line, int? Column) unmapped = (null, null, null);
            Assert.That(resolver.GetEffective(target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(20)));
            Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(styleSheetOnly ? 1 : 2));
            AssertDiagnostic(root, target, "width", "rule:0:1", "--missing-rule", mapped ? (cssPath, 3, 3) : unmapped);
            if (!styleSheetOnly)
                AssertDiagnostic(root, target, "min-height", "inline:1:0", "--missing-inline", mapped ? (htmlPath, 3, 27) : unmapped);
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }

    [Test]
    public void CssWideResetsKeepTheirCascadeSourceAcrossCompileCodecLoadAndResolve()
    {
        const string source = """
            <style>
            #parent { color: #123456; padding: 12px; --reset: var(--missing, initial); }
            #direct { color: initial; padding: initial; }
            #fallback { color: var(--missing, initial); padding: var(--missing, INHERIT); }
            #variable { color: var(--reset); padding: var(--reset); }
            #inherit { color: inherit; padding: inherit; }
            #unset { color: unset; padding: unset; }
            #escaped { color: inh\65 rit; padding: un\73 et; }
            #inline { color: #abcdef; padding: 12px; }
            </style>
            <div id="form"><div id="parent">
              <div id="direct"></div><div id="fallback"></div><div id="variable"></div>
              <div id="inherit"></div><div id="unset"></div><div id="escaped"></div>
              <div id="inline" style="color: initial; padding: initial"></div>
            </div>
            </div>
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "reset.html");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        AssertReset("direct", new RgbaColor(0, 0, 0, 255),
            new StyleSource(StyleOrigin.Author, "#direct", 1, 0), 0,
            new StyleSource(StyleOrigin.Author, "#direct", 1), [1, 2, 3, 4]);
        AssertReset("fallback", new RgbaColor(0, 0, 0, 255),
            new StyleSource(StyleOrigin.Author, "#fallback", 2, 0), 12,
            new StyleSource(StyleOrigin.Inherited, "#fallback", 2, InheritedFrom: parent), [1, 1, 1, 1]);
        AssertReset("variable", new RgbaColor(0, 0, 0, 255),
            new StyleSource(StyleOrigin.Author, "#variable", 3, 0), 0,
            new StyleSource(StyleOrigin.Author, "#variable", 3), [1, 1, 1, 1]);
        AssertReset("inherit", new RgbaColor(18, 52, 86, 255),
            new StyleSource(StyleOrigin.Inherited, "#inherit", 4, 0, parent), 12,
            new StyleSource(StyleOrigin.Inherited, "#inherit", 4, InheritedFrom: parent), [1, 2, 3, 4]);
        AssertReset("unset", new RgbaColor(18, 52, 86, 255),
            new StyleSource(StyleOrigin.Inherited, "#unset", 5, 0, parent), 0,
            new StyleSource(StyleOrigin.Initial));
        AssertReset("escaped", new RgbaColor(18, 52, 86, 255),
            new StyleSource(StyleOrigin.Inherited, "#escaped", 6, 0, parent), 0,
            new StyleSource(StyleOrigin.Initial));

        UiElement inline = prepared.Instance.Find<UiElement>("inline")!;
        AssertColour(inline, new RgbaColor(0, 0, 0, 255), new StyleSource(StyleOrigin.Inline, RuleOrder: int.MaxValue, DeclarationOrder: 0));
        AssertPadding(inline, 0, new StyleSource(StyleOrigin.Inline, RuleOrder: int.MaxValue), [1, 2, 3, 4]);
        inline.LocalStyle.Set(StyleProperties.Color, new RgbaColor(9, 8, 7, 255));
        resolver.Update(root);
        AssertColour(inline, new RgbaColor(9, 8, 7, 255), new StyleSource(StyleOrigin.Local));
        Assert.That(inline.LocalStyle.Clear(StyleProperties.Color), Is.True);
        resolver.Update(root);
        AssertColour(inline, new RgbaColor(0, 0, 0, 255), new StyleSource(StyleOrigin.Inline, RuleOrder: int.MaxValue, DeclarationOrder: 0));

        const string noParentSource = "<style>#no-parent { color: inherit; padding: inherit; }</style><div id=\"no-parent\"></div>";
        CompiledUiDescription noParentCompiled = HtmlUiCompiler.Compile(noParentSource, "no-parent.html");
        using var noParentStream = new MemoryStream();
        CompiledUiCodec.Write(noParentStream, noParentCompiled);
        noParentStream.Position = 0;
        using PreparedUi noParentPrepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(noParentStream));
        using var noParentRoot = new UiRoot { Id = "no-parent" };
        noParentRoot.SetThemeStyleSheets([new StyleSheet([new StyleRule("#no-parent",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new RgbaColor(9, 8, 7, 255))),
            new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(12)),
            new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(12)),
            new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(12)),
            new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(12)))])]);
        noParentRoot.SetStyleSheets([noParentPrepared.StyleSheet]);
        new StyleResolver().Update(noParentRoot);
        Assert.That(noParentRoot.Parent, Is.Null);
        AssertColour(noParentRoot, new RgbaColor(0, 0, 0, 255), new StyleSource(StyleOrigin.Initial));
        AssertPadding(noParentRoot, 0, new StyleSource(StyleOrigin.Initial));

        void AssertReset(string id, RgbaColor colour, StyleSource colourSource, double padding,
            StyleSource paddingSource, int[]? paddingDeclarationOrders = null)
        {
            UiElement element = prepared.Instance.Find<UiElement>(id)!;
            AssertColour(element, colour, colourSource);
            AssertPadding(element, padding, paddingSource, paddingDeclarationOrders);
        }

        static void AssertColour(UiElement element, RgbaColor expected, StyleSource expectedSource)
        {
            Assert.That(element.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effective), Is.True);
            Assert.That(effective.Value, Is.EqualTo(expected));
            Assert.That(effective.Source, Is.EqualTo(expectedSource));
        }

        static void AssertPadding(UiElement element, double expected, StyleSource expectedSource,
            int[]? declarationOrders = null)
        {
            StyleProperty<double>[] properties = [LayoutProperties.PaddingTop, LayoutProperties.PaddingRight,
                LayoutProperties.PaddingBottom, LayoutProperties.PaddingLeft];
            for (int index = 0; index < properties.Length; index++)
            {
                StyleProperty<double> property = properties[index];
                Assert.That(element.TryGetEffectiveStyle(property, out EffectiveStyle<double> effective), Is.True);
                Assert.That(effective.Value, Is.EqualTo(expected));
                StyleSource source = declarationOrders is null
                    ? expectedSource
                    : expectedSource with { DeclarationOrder = declarationOrders[index] };
                Assert.That(effective.Source, Is.EqualTo(source));
            }
        }
    }

    private static CompiledUiDescription CompileProjectForm(string htmlPath, string projectRoot)
    {
        // This is the internal project-root entry point used by Gubb.Build.
        return HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath,
            includeSourceMap: true, projectRoot: projectRoot).Description;
    }

    private static void AssertDiagnostic(UiRoot root, UiElement target, string property, string identity, string variable,
        (string? File, int? Line, int? Column) location)
    {
        StyleResolutionDiagnostic diagnostic = root.StyleDiagnostics.Single(item => item.PropertyName == property);
        Assert.That(diagnostic.Element, Is.SameAs(target));
        Assert.That(diagnostic.DeclarationIdentity, Is.EqualTo(identity));
        Assert.That(diagnostic.Reason, Is.EqualTo($"Custom property '{variable}' is missing."));
        Assert.That((diagnostic.File, diagnostic.Line, diagnostic.Column), Is.EqualTo(location));
    }
}
