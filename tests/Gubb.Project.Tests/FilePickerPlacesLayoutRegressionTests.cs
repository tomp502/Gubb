using System.Reflection;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class FilePickerPlacesLayoutRegressionTests
{
    [Test]
    public void EmptyPlacesStayHiddenAndUnplacedAfterTheInitialDefiniteLayout()
    {
        using var browser = CreateBrowser();
        UiRoot root = browser.Content.Root;
        UiElement content = (UiElement)root.Children[0];
        UiElement row = (UiElement)content.Children[0];
        TextContentMeasurer measure = static (text, _, size, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: measure, measureInlineIntrinsic: MeasureInlineIntrinsic);

        coordinator.Update(new LogicalBounds(0, 0, 760, 590));

        Assert.That(row, Is.SameAs(content.Children[0]));
        Assert.That(row.Children, Has.Count.EqualTo(1), "The label remains in the empty places row.");
        Assert.That(root.TryGetLayout(row, out _), Is.False,
            "A display:none places row must not consume layout space before places arrive.");

        UiFilePickerPlaces presenter = SetPlaces(browser, Array.Empty<FilePickerPlace>());
        Assert.That(presenter.Element, Is.SameAs(row));
        coordinator.Update(new LogicalBounds(0, 0, 760, 590));

        Assert.That(root.TryGetLayout(row, out _), Is.False,
            "An empty resolved places list must leave the row hidden and unplaced.");
    }

    [Test]
    public void PopulatedPlacesRemainTheFirstRowAndKeepTheirHeightAtDefiniteViewports()
    {
        using var browser = CreateBrowser();
        UiRoot root = browser.Content.Root;
        UiElement content = (UiElement)root.Children[0];
        UiElement row = (UiElement)content.Children[0];
        TextContentMeasurer measure = static (text, _, size, _, _, _) =>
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
        Assert.That(root.TryGetLayout(row, out LayoutBox firstLayout), Is.True);
        Assert.That(firstLayout.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(firstLayout.BorderBox.Height, Is.LessThanOrEqualTo(590));
        foreach (UiNode child in row.Children.Skip(1))
            Assert.That(root.TryGetLayout((UiElement)child, out LayoutBox buttonLayout) && buttonLayout.BorderBox.Width > 0,
                Is.True, "Every resolved place button needs a usable placement.");

        coordinator.Update(new LogicalBounds(0, 0, 760, 300));
        Assert.That(root.TryGetLayout(row, out LayoutBox shorterLayout), Is.True);
        Assert.That(shorterLayout.BorderBox.Height, Is.EqualTo(firstLayout.BorderBox.Height),
            "A definite-height chooser viewport must not shrink the non-flexing places row.");
    }

    private static PreparedInlineTextLayout MeasureInline(IReadOnlyList<InlineTextRun> runs, string? family,
        double size, double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight) =>
        new(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());

    private static InlineTextIntrinsicWidths MeasureInlineIntrinsic(IReadOnlyList<InlineTextRun> runs,
        string? family, double size, WhiteSpaceMode whiteSpace, FontWeight weight)
    {
        double maxContentWidth = runs.Where(run => run.Kind == InlineRunKind.Text)
            .Sum(run => run.Text.Length * size * 0.5);
        double minContentWidth = runs.Any(run => run.Kind == InlineRunKind.Text && run.Text.Length != 0)
            ? size * 0.5
            : 0;
        return new(minContentWidth, maxContentWidth);
    }

    private static UiFilePickerBrowser CreateBrowser() => new(
        UiFilePickerMode.SaveAs,
        "Save",
        startDirectory: null,
        rememberedStartDirectory: null,
        onRememberedStartFailed: null,
        suggestedFileName: null,
        filters: Array.Empty<FilePickerBrowserFilter>(),
        onAccept: static _ => { },
        isCurrentRequest: static (_, _) => true,
        saveValidationPending: static () => false);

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
