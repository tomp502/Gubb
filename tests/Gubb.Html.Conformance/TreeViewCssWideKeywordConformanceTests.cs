using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class TreeViewCssWideKeywordConformanceTests
{
    [Test]
    public void Tree_branch_colour_keywords_survive_codec_and_resolve_by_css_inheritance_rules()
    {
        const string source = "<style>#parent { -gubb-tree-view-branch-line-color: #123456; } #inherited { -gubb-tree-view-branch-line-color: inherit; } #initial { -gubb-tree-view-branch-line-color: initial; } #unset { -gubb-tree-view-branch-line-color: unset; }</style><div><div id=\"parent\"><div id=\"inherited\" data-gubb-treeview=\"true\"></div></div><div id=\"initial\" data-gubb-treeview=\"true\"></div><div id=\"unset\" data-gubb-treeview=\"true\"></div></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "tree-keywords.html");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(prepared.Instance.Find<UiElement>("inherited")!, StyleProperties.TreeViewBranchLineColor),
            Is.EqualTo(new RgbColor(0x12, 0x34, 0x56)));
        Assert.That(resolver.GetEffective(prepared.Instance.Find<UiElement>("initial")!, StyleProperties.TreeViewBranchLineColor), Is.Null);
        Assert.That(resolver.GetEffective(prepared.Instance.Find<UiElement>("unset")!, StyleProperties.TreeViewBranchLineColor), Is.Null);
    }
}
