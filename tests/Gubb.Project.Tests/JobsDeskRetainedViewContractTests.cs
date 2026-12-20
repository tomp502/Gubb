using Gubb.Controls;
using Gubb.Hosting;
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
        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");
            Assert.Multiple(() =>
            {
                Assert.That(grid.RowCount, Is.EqualTo(drafts[0].Lines.Count));
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Call-out"));
                Assert.That(grid.GetCellText(0, 2), Is.EqualTo("12.5"));
                Assert.That(grid.GetCellText(0, 3), Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Lines[0].Amount)));
                Assert.That(grid.IsCellReadOnly(0, 3), Is.True);
                Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Total)));
            });
        });
    }

    [Test]
    public void InvalidQuantityStaysPendingThenValidEditUpdatesDraftAmountAndTotal()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        decimal before = drafts[0].Total;
        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");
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
        });
    }

    [Test]
    public void DirectGridWritesUseTheSameQuantityAndPriceRulesAsEditedValues()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteLine line = drafts[0].Lines[0];
        decimal initialTotal = drafts[0].Total;

        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");

            grid.SetCellText(0, 1, "0");
            grid.SetCellText(0, 2, "12.345");
            Assert.Multiple(() =>
            {
                Assert.That(line.Quantity, Is.EqualTo(2));
                Assert.That(line.UnitPrice, Is.EqualTo(12.50m));
                Assert.That(drafts[0].Total, Is.EqualTo(initialTotal));
                Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(initialTotal)));
            });

            grid.SetCellText(0, 1, "3.000");
            grid.SetCellText(0, 2, "10.250");
            Assert.Multiple(() =>
            {
                Assert.That(line.Quantity, Is.EqualTo(3));
                Assert.That(line.UnitPrice, Is.EqualTo(10.25m));
                Assert.That(drafts[0].Total, Is.EqualTo(70.70m));
                Assert.That(total.Text, Is.EqualTo("£70.70"));
            });
        });
    }

    [Test]
    public void PriceValidationAndCompiledAddRemoveActionsKeepModelGridAndTotalInStep()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteDraft draft = drafts[0];
        QuoteLine firstLine = draft.Lines[0];
        QuoteLine secondLine = draft.Lines[1];
        int priceValidations = 0;
        int priceChanges = 0;
        DataGridCellChangedEventArgs? priceChange = null;

        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");
            Button addLine = Find<Button>(window.Content.Root, "add-line");
            Button removeLine = Find<Button>(window.Content.Root, "remove-line");
            grid.CellValidating += (_, args) =>
            {
                if (args.Row == 0 && args.Column == 2) priceValidations++;
            };
            grid.CellChanged += (_, args) =>
            {
                if (args.Row != 0 || args.Column != 2) return;
                priceChanges++;
                priceChange = args;
            };

            Assert.That(grid.RowCount, Is.EqualTo(2));
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("2"));
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("12.5"));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£25.00"));
            Assert.That(total.Text, Is.EqualTo("£64.95"));

            Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
            TextBox priceEditor = grid.GetFocusCellEditor(0, 2)!;
            priceEditor.Text = "12.345";
            Assert.That(grid.TryCommitEdit(), Is.False);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.TestingDraftText, Is.EqualTo("12.345"));
            Assert.That(firstLine.UnitPrice, Is.EqualTo(12.50m));
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("12.5"));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£25.00"));
            Assert.That(total.Text, Is.EqualTo("£64.95"));
            Assert.That(draft.Total, Is.EqualTo(64.95m));
            Assert.That(priceValidations, Is.EqualTo(1));
            Assert.That(priceChanges, Is.Zero);

            addLine.DispatchClick();
            Assert.That(grid.RowCount, Is.EqualTo(2));
            Assert.That(draft.Lines.Count, Is.EqualTo(2));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.TestingDraftText, Is.EqualTo("12.345"));
            Assert.That(firstLine.UnitPrice, Is.EqualTo(12.50m));
            Assert.That(total.Text, Is.EqualTo("£64.95"));
            Assert.That(priceValidations, Is.EqualTo(2));
            Assert.That(priceChanges, Is.Zero);

            priceEditor.Text = "10.25";
            Assert.That(grid.TryCommitEdit(), Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(firstLine.UnitPrice, Is.EqualTo(10.25m));
            Assert.That(firstLine.Quantity, Is.EqualTo(2));
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("10.25"));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£20.50"));
            Assert.That(total.Text, Is.EqualTo("£60.45"));
            Assert.That(draft.Total, Is.EqualTo(60.45m));
            Assert.That(priceValidations, Is.EqualTo(3));
            Assert.That(priceChanges, Is.EqualTo(1));
            Assert.That(priceChange, Is.Not.Null);
            Assert.That((priceChange!.Row, priceChange.Column, priceChange.OldText, priceChange.NewText),
                Is.EqualTo((0, 2, "12.5", "10.25")));
            Assert.That(grid.IsCellReadOnly(0, 3), Is.True);

            addLine.DispatchClick();
            Assert.That(draft.Lines.Count, Is.EqualTo(3));
            Assert.That(grid.RowCount, Is.EqualTo(3));
            Assert.That(ReferenceEquals(draft.Lines[0], firstLine), Is.True);
            Assert.That(ReferenceEquals(draft.Lines[1], secondLine), Is.True);
            Assert.That(draft.Lines[2].Description, Is.Empty);
            Assert.That(draft.Lines[2].Quantity, Is.EqualTo(1));
            Assert.That(draft.Lines[2].UnitPrice, Is.Zero);
            Assert.That(grid.GetCellText(2, 0), Is.Empty);
            Assert.That(grid.GetCellText(2, 1), Is.EqualTo("1"));
            Assert.That(grid.GetCellText(2, 2), Is.EqualTo("0"));
            Assert.That(grid.GetCellText(2, 3), Is.EqualTo("£0.00"));
            Assert.That(grid.IsCellReadOnly(2, 3), Is.True);
            Assert.That(total.Text, Is.EqualTo("£60.45"));
            Assert.That(draft.Total, Is.EqualTo(60.45m));

            EventHandler<DataGridCellChangedEventArgs> changeSelectionDuringCommit = (_, args) =>
            {
                if (args.Row == 0 && args.Column == 1) Assert.That(grid.SelectCell(2, 0), Is.True);
            };
            grid.CellChanged += changeSelectionDuringCommit;
            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            grid.GetFocusCellEditor(0, 1)!.Text = "4";
            removeLine.DispatchClick();
            grid.CellChanged -= changeSelectionDuringCommit;
            Assert.That(draft.Lines.Count, Is.EqualTo(2));
            Assert.That(grid.RowCount, Is.EqualTo(2));
            Assert.That(ReferenceEquals(draft.Lines[0], firstLine), Is.True);
            Assert.That(ReferenceEquals(draft.Lines[1], secondLine), Is.True);
            Assert.That(firstLine.Description, Is.EqualTo("Call-out"));
            Assert.That(firstLine.Quantity, Is.EqualTo(4));
            Assert.That(firstLine.UnitPrice, Is.EqualTo(10.25m));
            Assert.That(secondLine.Description, Is.EqualTo("Parts"));
            Assert.That(secondLine.Quantity, Is.EqualTo(5));
            Assert.That(secondLine.UnitPrice, Is.EqualTo(7.99m));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£41.00"));
            Assert.That(grid.GetCellText(1, 3), Is.EqualTo("£39.95"));
            Assert.That(grid.IsCellReadOnly(0, 3), Is.True);
            Assert.That(grid.IsCellReadOnly(1, 3), Is.True);
            Assert.That(total.Text, Is.EqualTo("£80.95"));
            Assert.That(draft.Total, Is.EqualTo(80.95m));
        });
    }

    [Test]
    public void CustomerSelectionSwitchesTheExistingGridAndSummaryToTheChosenDraft()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        Run(drafts, window =>
        {
            DropDownList customer = Find<DropDownList>(window.Content.Root, "customer");
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");
            Button addLine = Find<Button>(window.Content.Root, "add-line");
            Button removeLine = Find<Button>(window.Content.Root, "remove-line");

            Assert.That(removeLine.IsEnabled, Is.False, "Remove starts disabled without a selected line.");
            Assert.That(grid.SelectCell(0, 0), Is.True);
            Assert.That(removeLine.IsEnabled, Is.True);
            customer.SelectedIndex = 1;

            Assert.Multiple(() =>
            {
                Assert.That(customer.SelectedValue, Is.EqualTo(drafts[1].Customer.Id));
                Assert.That(grid.RowCount, Is.EqualTo(drafts[1].Lines.Count));
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Site visit"));
                Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(drafts[1].Total)));
                Assert.That(removeLine.IsEnabled, Is.False, "Changing the customer clears the old grid selection.");
            });

            addLine.DispatchClick();
            Assert.That(removeLine.IsEnabled, Is.False, "Adding a row does not invent a grid selection.");
            while (grid.RowCount > 0)
            {
                if (grid.SelectedCell is null) Assert.That(grid.SelectCell(0, 0), Is.True);
                Assert.That(removeLine.IsEnabled, Is.True);
                int previousRowCount = grid.RowCount;
                removeLine.DispatchClick();
                Assert.That(grid.RowCount, Is.EqualTo(previousRowCount - 1), "Each Remove click must delete one selected line.");
            }

            Assert.That(removeLine.IsEnabled, Is.False, "Removing the final line disables Remove.");
        });
    }

    private static void Run(IReadOnlyList<QuoteDraft> drafts, Action<UiWindow> exercise) =>
        ShippingBillingBindingAcceptanceTests.RunActualForm(new JobsDeskView(drafts), exercise);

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
