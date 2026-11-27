using Gubb.Controls;
using Gubb.JobsDesk;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class JobsDeskRetainedViewContractTests
{
    [Test]
    public void AuthoredViewPopulatesGridTotalsAndCalculatedAmountLocks()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        using var view = new JobsDeskView(drafts);
        DataGrid grid = Find<DataGrid>(view.Root, "line-grid");
        Label total = Find<Label>(view.Root, "quote-total");

        Assert.Multiple(() =>
        {
            Assert.That(grid.RowCount, Is.EqualTo(drafts[0].Lines.Count));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Call-out"));
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("12.5"));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Lines[0].Amount)));
            Assert.That(grid.IsCellReadOnly(0, 3), Is.True);
            Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Total)));
        });
    }

    [Test]
    public void InvalidQuantityStaysPendingThenValidEditUpdatesDraftAmountAndTotal()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        using var view = new JobsDeskView(drafts);
        DataGrid grid = Find<DataGrid>(view.Root, "line-grid");
        Label total = Find<Label>(view.Root, "quote-total");
        decimal before = drafts[0].Total;

        Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(0, 1)!.Text = "0";
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(drafts[0].Lines[0].Quantity, Is.EqualTo(2));
        Assert.That(drafts[0].Total, Is.EqualTo(before));

        grid.GetFocusCellEditor(0, 1)!.Text = "3";
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(drafts[0].Lines[0].Quantity, Is.EqualTo(3));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Call-out"));
        Assert.That(grid.GetCellText(0, 3), Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Lines[0].Amount)));
        Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Total)));
        Assert.That(drafts[0].Total, Is.EqualTo(before + 12.50m));
    }

    [Test]
    public void CustomerSelectionSwitchesTheExistingGridAndSummaryToTheChosenDraft()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        using var view = new JobsDeskView(drafts);
        DropDownList customer = Find<DropDownList>(view.Root, "customer");
        DataGrid grid = Find<DataGrid>(view.Root, "line-grid");
        Label total = Find<Label>(view.Root, "quote-total");
        customer.SelectedIndex = 1;

        Assert.Multiple(() =>
        {
            Assert.That(customer.SelectedValue, Is.EqualTo(drafts[1].Customer.Id));
            Assert.That(grid.RowCount, Is.EqualTo(drafts[1].Lines.Count));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Site visit"));
            Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(drafts[1].Total)));
        });
    }

    private static T Find<T>(UiNode node, string id) where T : UiElement
    {
        if (node is T element && element.Id == id) return element;
        foreach (UiNode child in node.Children)
            if (FindOrNull<T>(child, id) is { } found) return found;
        throw new AssertionException($"Could not find {typeof(T).Name} with id '{id}'.");
    }

    private static T? FindOrNull<T>(UiNode node, string id) where T : UiElement
    {
        if (node is T element && element.Id == id) return element;
        foreach (UiNode child in node.Children)
            if (FindOrNull<T>(child, id) is { } found) return found;
        return null;
    }
}
