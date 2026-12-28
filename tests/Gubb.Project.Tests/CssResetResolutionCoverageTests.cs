using System.Text;
using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
internal sealed class CssResetResolutionCoverageTests
{
    private sealed record ResetCase(string Property, string ParentValue, string PreviousValue, object ExpectedParentValue);

    private static readonly RgbColor ParentColour = new(0x12, 0x34, 0x56);

    private static readonly ResetCase[] Cases =
    [
        new("object-fit", "cover", "contain", ImageFit.Cover),
        new("text-overflow", "clip", "ellipsis", TextOverflowMode.Clip),
        new("-gubb-text-editor-far-edge-color", "#123456", "#654321", ParentColour),
        new("-gubb-file-chooser-row-far-edge-color", "#123456", "#654321", ParentColour),
        new("-gubb-text-box-placeholder-italic", "true", "false", true),
        new("-gubb-button-face", "true", "false", true),
        new("-gubb-preview-selection-color", "#123456", "#654321", ParentColour),
        new("-gubb-preview-selection-thickness", "17", "11", 17d),
        new("-gubb-preview-insertion-color", "#123456", "#654321", ParentColour),
        new("-gubb-preview-insertion-thickness", "17", "11", 17d),
        new("-gubb-preview-insertion-arm-length", "17", "11", 17d),
        new("-gubb-preview-insertion-bracket-height", "17", "11", 17d),
        new("-gubb-preview-designer-contrast-color", "#123456", "#654321", ParentColour),
        new("-gubb-preview-designer-outline-thickness", "17", "11", 17d),
        new("-gubb-preview-designer-inset", "17", "11", 17d),
        new("-gubb-preview-designer-line-inset", "17", "11", 17d)
    ];

    [Test]
    public void Css_wide_resets_resolve_for_all_newly_admitted_properties_after_codec_and_load()
    {
        string[] keywords = ["initial", "inherit", "unset"];
        var source = new StringBuilder("<style>\n#parent {\n");
        foreach (ResetCase item in Cases)
            source.Append("  ").Append(item.Property).Append(": ").Append(item.ParentValue).Append(";\n");
        source.Append("}\n");
        for (int propertyIndex = 0; propertyIndex < Cases.Length; propertyIndex++)
        {
            ResetCase item = Cases[propertyIndex];
            for (int keywordIndex = 0; keywordIndex < keywords.Length; keywordIndex++)
            {
                string id = $"reset-{propertyIndex}-{keywordIndex}";
                source.Append('#').Append(id).Append(" { ").Append(item.Property).Append(": ")
                    .Append(item.PreviousValue).Append("; ").Append(item.Property).Append(": ")
                    .Append(keywords[keywordIndex]).Append("; }\n");
            }
        }
        source.Append("#important { text-overflow: initial; text-overflow: ellipsis !important; }\n")
            .Append("#inline { -gubb-text-box-placeholder-italic: true; }\n")
            .Append("</style><div id=\"parent\">");
        for (int propertyIndex = 0; propertyIndex < Cases.Length; propertyIndex++)
            for (int keywordIndex = 0; keywordIndex < keywords.Length; keywordIndex++)
                source.Append("<div id=\"reset-").Append(propertyIndex).Append('-').Append(keywordIndex).Append("\"></div>");
        source.Append("<div id=\"important\"></div><div id=\"inline\" style=\"-gubb-text-box-placeholder-italic: initial\"></div></div>");

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source.ToString(), "all-resets.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);

        foreach (ResetCase item in Cases)
        {
            CompiledStyleValue[] declarations = decoded.Rules.SelectMany(rule => rule.Declarations)
                .Where(declaration => declaration.Key == item.Property).ToArray();
            Assert.That(declarations.Select(value => value.Keyword), Does.Contain(StyleKeyword.Initial), item.Property);
            Assert.That(declarations.Select(value => value.Keyword), Does.Contain(StyleKeyword.Inherit), item.Property);
            Assert.That(declarations.Select(value => value.Keyword), Does.Contain(StyleKeyword.Unset), item.Property);
            Assert.That(declarations.All(value => value.DeclarationKind == CompiledStyleDeclarationKind.Typed), Is.True, item.Property);
        }

        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;

        foreach (ResetCase item in Cases)
        {
            CompiledUiRegistry.StyleDefinition definition = registry.Styles[item.Property];
            Assert.That(parent.TryGetUnanimatedStyleBoxed(definition.Property, out IEffectiveStyle parentEffective), Is.True, item.Property);
            Assert.That(parentEffective.ValueUntyped, Is.EqualTo(item.ExpectedParentValue), item.Property);

            int propertyIndex = Array.IndexOf(Cases, item);
            for (int keywordIndex = 0; keywordIndex < keywords.Length; keywordIndex++)
            {
                string keyword = keywords[keywordIndex];
                UiElement target = prepared.Instance.Find<UiElement>($"reset-{propertyIndex}-{keywordIndex}")!;
                Assert.That(target.TryGetUnanimatedStyleBoxed(definition.Property, out IEffectiveStyle effective), Is.True,
                    $"{item.Property} {keyword} must publish an effective value.");
                bool inherits = keyword == "inherit" || keyword == "unset" && definition.Property.Inherited;
                object? expected = keyword == "initial" || !inherits
                    ? definition.Property.InitialBoxed
                    : item.ExpectedParentValue;
                Assert.That(effective.ValueUntyped, Is.EqualTo(expected), $"{item.Property} {keyword}");
                StyleOrigin expectedOrigin = keyword == "initial" ? StyleOrigin.Author :
                    inherits ? StyleOrigin.Inherited : StyleOrigin.Initial;
                Assert.That(effective.Source.Origin, Is.EqualTo(expectedOrigin), $"{item.Property} {keyword} source");
                if (inherits)
                    Assert.That(effective.Source.InheritedFrom, Is.SameAs(parent), $"{item.Property} {keyword} parent source");
            }
        }

        UiElement important = prepared.Instance.Find<UiElement>("important")!;
        Assert.That(important.TryGetEffectiveStyle(StyleProperties.TextOverflow, out EffectiveStyle<TextOverflowMode> overflow), Is.True);
        Assert.That(overflow.Value, Is.EqualTo(TextOverflowMode.Ellipsis));
        Assert.That(decoded.Rules.SelectMany(rule => rule.Declarations)
            .Single(declaration => declaration.Key == "text-overflow" && declaration.Important).Value.Value, Is.EqualTo("ellipsis"));

        UiElement inline = prepared.Instance.Find<UiElement>("inline")!;
        Assert.That(inline.TryGetEffectiveStyle(StyleProperties.TextBoxPlaceholderItalic, out EffectiveStyle<bool> italic), Is.True);
        Assert.That(italic.Value, Is.False, "The inline reset must win over the stylesheet's true value.");
        Assert.That(italic.Source.Origin, Is.EqualTo(StyleOrigin.Inline));

        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { -gubb-preview-selection-color: var(--selection); }</style><div id=\"target\"></div>",
            "unsupported-variable.html"));
    }
}
