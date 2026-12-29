using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class FilePickerPlacesLayoutRegressionTests
{
    [Test]
    public void EmptyAuthoredListBoxLaysOutThenReflowsAfterStockRowsAreAdded()
    {
        const string html = "<style>#surface { display: block; width: 240px; height: 160px; box-sizing: border-box; } #choices { display: block; width: 200px; height: 120px; box-sizing: border-box; }</style><div id=\"surface\"><gubb-list-box id=\"choices\"></gubb-list-box></div>";
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, HtmlUiCompiler.Compile(html, "empty-authored-listbox-layout.html"));
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);
        CompiledNodeDefinition authored = decoded.Nodes.Single(node => node.Id == "choices");
        Assert.That(authored.Tag, Is.EqualTo("gubb-list-box"));
        Assert.That(authored.Kind, Is.EqualTo("listbox"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        ListBox list = prepared.Instance.Find<ListBox>("choices")!;
        var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        TextContentMeasurer measureText = static (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: measureText, measureInlineIntrinsic: MeasureInlineIntrinsic);
        var viewport = new LogicalBounds(0, 0, 240, 160);

        Assert.That(list.Tag, Is.EqualTo("gubb-list-box"));
        Assert.That(list.Items, Is.Empty);
        coordinator.Update(viewport);
        using ControlFrame initialFrame = coordinator.Capture();
        Assert.That(root.TryGetLayoutBounds(list, out LayoutBox emptyBox), Is.True,
            "An initially empty authored ListBox must participate in ordinary root layout and frame capture.");
        Assert.That(emptyBox.BorderBox.Width, Is.EqualTo(200));
        Assert.That(emptyBox.BorderBox.Height, Is.EqualTo(120));

        ListItem first = new("First");
        ListItem selected = new("Selected");
        list.AddItem(first);
        list.AddItem(selected);
        list.SelectedItem = selected;

        coordinator.Update(viewport);
        using ControlFrame populatedFrame = coordinator.Capture();
        Assert.That(list.Tag, Is.EqualTo("gubb-list-box"));
        Assert.That(list.Items, Is.EqualTo(new[] { first, selected }));
        Assert.That(list.SelectedItem, Is.SameAs(selected));
        Assert.That(root.TryGetLayoutBounds(list, out LayoutBox populatedBox), Is.True);
        Assert.That(populatedBox.BorderBox, Is.EqualTo(emptyBox.BorderBox));
        Button firstRow = Descendants(list).OfType<Button>()
            .Single(button => button.Classes.Contains("listbox-item") && button.Caption == first.Text);
        Button selectedRow = Descendants(list).OfType<Button>()
            .Single(button => button.Classes.Contains("listbox-item") && button.Caption == selected.Text);
        Assert.That(root.TryGetLayoutBounds(firstRow, out LayoutBox firstRowBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(selectedRow, out LayoutBox selectedRowBox), Is.True);
        Assert.That(firstRowBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(firstRowBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(selectedRowBox.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(selectedRowBox.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(selectedRowBox.BorderBox.Y, Is.GreaterThan(firstRowBox.BorderBox.Y));
    }

    [Test]
    public void EmptyPlacesStayHiddenAndUnplacedAfterTheInitialDefiniteLayout()
    {
        using var browser = CreateBrowser();
        UiRoot root = browser.Content.Root;
        UiElement content = (UiElement)root.Children[0];
        UiElement row = (UiElement)content.Children[0];
        TextContentMeasurer measure = static (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: measure, measureInlineIntrinsic: MeasureInlineIntrinsic);

        coordinator.Update(new LogicalBounds(0, 0, 760, 590));

        Assert.That(row, Is.SameAs(content.Children[0]));
        Assert.That(row.Children, Has.Count.EqualTo(1), "The label remains in the empty places row.");
        Assert.That(root.TryGetLayoutBounds(row, out _), Is.False,
            "A display:none places row must not consume layout space before places arrive.");

        UiFilePickerPlaces presenter = SetPlaces(browser, Array.Empty<FilePickerPlace>());
        Assert.That(presenter.Element, Is.SameAs(row));
        coordinator.Update(new LogicalBounds(0, 0, 760, 590));

        Assert.That(root.TryGetLayoutBounds(row, out _), Is.False,
            "An empty resolved places list must leave the row hidden and unplaced.");
    }

    [Test]
    public void PopulatedPlacesRemainTheFirstRowAndKeepTheirHeightAtDefiniteViewports()
    {
        using var browser = CreateBrowser();
        UiRoot root = browser.Content.Root;
        UiElement content = (UiElement)root.Children[0];
        UiElement row = (UiElement)content.Children[0];
        TextContentMeasurer measure = static (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: measure, measureInlineIntrinsic: MeasureInlineIntrinsic);
        coordinator.Update(new LogicalBounds(0, 0, 760, 590));

        UiFilePickerPlaces presenter = SetPlaces(browser,
        [
            new FilePickerPlace("Home", @"C:\Users\Test"),
            new FilePickerPlace("Documents", @"C:\Users\Test\Documents"),
            new FilePickerPlace("Downloads", @"C:\Users\Test\Downloads")
        ]);
        coordinator.Update(new LogicalBounds(0, 0, 760, 590));

        Assert.That(presenter.Element, Is.SameAs(row));
        Assert.That(content.Children[0], Is.SameAs(presenter.Element));
        Assert.That(row.Children, Has.Count.EqualTo(4));
        Assert.That(root.TryGetLayoutBounds(row, out LayoutBox firstLayout), Is.True);
        Assert.That(firstLayout.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(firstLayout.BorderBox.Height, Is.LessThanOrEqualTo(590));
        foreach (UiNode child in row.Children.Skip(1))
            Assert.That(root.TryGetLayoutBounds((UiElement)child, out LayoutBox buttonLayout) && buttonLayout.BorderBox.Width > 0,
                Is.True, "Every resolved place button needs a usable placement.");

        coordinator.Update(new LogicalBounds(0, 0, 760, 300));
        Assert.That(root.TryGetLayoutBounds(row, out LayoutBox shorterLayout), Is.True);
        Assert.That(shorterLayout.BorderBox.Height, Is.EqualTo(firstLayout.BorderBox.Height),
            "A definite-height chooser viewport must not shrink the non-flexing places row.");
    }

    private static PreparedInlineTextLayout MeasureInline(IReadOnlyList<InlineTextRun> runs, string? family,
        double size, double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight, TextSpacing spacing) =>
        new(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());

    private static InlineTextIntrinsicWidths MeasureInlineIntrinsic(IReadOnlyList<InlineTextRun> runs,
        string? family, double size, WhiteSpaceMode whiteSpace, FontWeight weight, TextSpacing spacing)
    {
        double maxContentWidth = runs.Where(run => run.Kind == InlineRunKind.Text)
            .Sum(run => run.Text.Length * size * 0.5);
        double minContentWidth = runs.Any(run => run.Kind == InlineRunKind.Text && run.Text.Length != 0)
            ? size * 0.5
            : 0;
        return new(minContentWidth, maxContentWidth);
    }

    private static IEnumerable<UiNode> Descendants(UiNode node)
    {
        yield return node;
        foreach (UiNode child in node.Children)
            foreach (UiNode descendant in Descendants(child)) yield return descendant;
    }

    private static UiFilePickerBrowser CreateBrowser() => new(
        UiFilePickerMode.SaveAs,
        "Save",
        startDirectory: null,
        rememberedStartDirectory: null,
        onRememberedStartFailed: null,
        suggestedFileName: null,
        filters: Array.Empty<FilePickerBrowserFilter>(),
        request: new PassivePickerRequest());

    private sealed class PassivePickerRequest : IUiFilePickerRequest
    {
        public bool ValidationPending => false;
        public bool IsCurrent(UiFilePickerBrowser browser, UiWindow child) => true;
        public void Accept(UiFilePickerBrowser browser) { }
        public void SelectionChanged(UiFilePickerBrowser browser) { }
    }

    private static UiFilePickerPlaces SetPlaces(UiFilePickerBrowser browser, IReadOnlyList<FilePickerPlace> places)
    {
        FieldInfo field = typeof(UiFilePickerBrowser).GetField("_places", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new AssertionException("UiFilePickerBrowser no longer contains its places presenter.");
        var presenter = (UiFilePickerPlaces)(field.GetValue(browser)
            ?? throw new AssertionException("The picker places presenter was not created."));
        presenter.SetPlaces(places);
        return presenter;
    }
}
