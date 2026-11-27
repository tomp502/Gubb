using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class ListBoxAuthoredAcceptanceTests
{
    [Test]
    public void Authored_html_round_trips_and_loads_duplicate_empty_and_selected_rows()
    {
        const string html = "<div><ul id=\"choices\" data-gubb-listbox=\"true\" data-gubb-selected-index=\"2\"><li>Same</li><li></li><li>Same</li></ul></div>";

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html, "listbox.html"));
        CompiledNodeDefinition authored = compiled.Nodes.Single(node => node.Id == "choices");
        Assert.That(authored.Tag, Is.EqualTo("ul"));
        Assert.That(authored.Kind, Is.EqualTo("listbox"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        ListBox list = prepared.Instance.Find<ListBox>("choices")!;
        Assert.That(list.Tag, Is.EqualTo("ul"));
        Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "Same", "", "Same" }));
        Assert.That(list.SelectedItem, Is.SameAs(list.Items[2]));
    }

    [Test]
    public void Authored_near_limit_load_accepts_csharp_append_and_preserves_prior_snapshot()
    {
        string items = string.Concat(Enumerable.Range(0, 256).Select(index => $"<li>row {index}</li>"));
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<div><ul id=\"choices\" data-gubb-listbox=\"true\" data-gubb-selected-index=\"127\">{items}</ul></div>", "listbox-near-limit.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        ListBox list = prepared.Instance.Find<ListBox>("choices")!;
        Assert.That(list.Items, Has.Count.EqualTo(256));
        Assert.That(list.SelectedItem!.Text, Is.EqualTo("row 127"));
        var appended = new ListItem("tail");
        list.AddItem(appended);
        Assert.That(list.Items[^1], Is.SameAs(appended));
        IReadOnlyList<ListItem> snapshot = list.Items;
        list.AddItem(new ListItem("last"));
        Assert.That(snapshot, Has.Count.EqualTo(257));
        Assert.That(snapshot[^1], Is.SameAs(appended));
        Assert.That(list.Items, Has.Count.EqualTo(258));

        ListItem first = list.Items[0];
        Button firstRow = Descendants(list).OfType<Button>()
            .Single(button => button.Classes.Contains("listbox-item") && button.Caption == first.Text);
        UiText originalText = (UiText)firstRow.Children.Single();
        first.Text = "authored row renamed";
        Assert.That(firstRow.Caption, Is.EqualTo("authored row renamed"));
        Assert.That(firstRow.Children.Single(), Is.SameAs(originalText));
        Assert.That(originalText.Text, Is.EqualTo("authored row renamed"));
    }

    private static IEnumerable<UiNode> Descendants(UiNode node)
    {
        yield return node;
        foreach (UiNode child in node.Children)
            foreach (UiNode descendant in Descendants(child)) yield return descendant;
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
