extern alias JobsDeskQt;

using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.JobsDesk;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class JobsDeskRetainedViewContractTests
{
    [Test]
    public void CommittedSelectedQuantityUsesEnabledThemeColoursAndRejectsOutOfRangeDraft()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteLine line = drafts[0].Lines[0];
        StyleSheet[] themes =
        [
            SuppliedThemes.GubbLight,
            SuppliedThemes.GubbDark,
            SuppliedThemes.WindowsXpBlue,
            SuppliedThemes.Windows7
        ];

        ShippingBillingBindingAcceptanceTests.RunActualForm(new JobsDeskView(drafts), window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");
            using var surface = new GdiTextProofSurface("Arial", 14, FontWeight.Normal, 96, 160, 32);
            var resolver = new GdiFontFamilyResolver();
            var provider = new GdiTextShapingProvider(surface.DeviceContext, resolver);
            using var preparation = new TextPreparation(provider);
            using var renderer = new GdiRenderSession(0);

            foreach (StyleSheet theme in themes)
            {
                window.Content.Root.SetThemeStyleSheets([theme]);

                Assert.That(grid.SelectCell(0, 0), Is.True);
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                var ordinaryDrawing = (LabelDrawing)grid.GetFocusCellTarget(0, 1)!.CaptureDrawing();
                Assert.That(window.Content.Root.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                    out EffectiveStyle<RgbaColor?> rowBackground), Is.True);
                RgbaColor rowFill = ordinaryDrawing.BackgroundColor ?? rowBackground.Value ??
                    throw new AssertionException($"{theme.ThemeAppearance} has no row surface colour.");
                AssertReadable(ordinaryDrawing, rowFill, surface, resolver, provider, preparation, renderer,
                    $"{theme.ThemeAppearance} ordinary cell");

                Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
                TextBox editor = grid.GetFocusCellEditor(0, 1)!;
                editor.Text = "7";
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                var editingDrawing = (TextBoxDrawing)editor.CaptureDrawing();
                AssertReadable(editingDrawing, editingDrawing.BackgroundColor ?? rowFill, surface, resolver, provider,
                    preparation, renderer, $"{theme.ThemeAppearance} editing cell");
                Assert.That(grid.TryCommitEdit(), Is.True);
                Assert.That(line.Quantity, Is.EqualTo(7));
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)),
                    "The captured drawing must belong to the selected cell, not ordinary cell text.");

                grid.IsEnabled = false;
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                var disabledDrawing = (LabelDrawing)grid.GetFocusCellTarget(0, 1)!.CaptureDrawing();
                AssertReadable(disabledDrawing, disabledDrawing.BackgroundColor ?? rowFill, surface, resolver,
                    provider, preparation, renderer, $"{theme.ThemeAppearance} disabled cell");
                grid.IsEnabled = true;
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

                var drawing = (LabelDrawing)grid.GetFocusCellTarget(0, 1)!.CaptureDrawing();
                RgbaColor background = drawing.BackgroundColor
                    ?? throw new AssertionException($"{theme.ThemeAppearance} left the selected cell without a fill.");
                AssertReadable(drawing, background, surface, resolver, provider, preparation, renderer,
                    $"{theme.ThemeAppearance} selected cell");
                Assert.Multiple(() =>
                {
                    Assert.That(drawing.Text, Is.EqualTo("7"));
                    Assert.That(line.Amount, Is.EqualTo(87.50m));
                    Assert.That(total.Text, Is.EqualTo("£127.45"));
                });
            }

            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            TextBox rejectedEditor = grid.GetFocusCellEditor(0, 1)!;
            rejectedEditor.Text = "77777";
            Assert.That(grid.TryCommitEdit(), Is.False);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            var rejectedDrawing = (TextBoxDrawing)rejectedEditor.CaptureDrawing();
            Assert.Multiple(() =>
            {
                Assert.That(grid.HasPendingEdit, Is.True);
                Assert.That(line.Quantity, Is.EqualTo(7));
                Assert.That(grid.GetCellText(0, 1), Is.EqualTo("7"));
                Assert.That(grid.GetFocusCellEditor(0, 1), Is.SameAs(rejectedEditor));
                Assert.That(rejectedDrawing.Text, Is.EqualTo("77777"));
            });
        }, prepareTextGeometry: true);

        static uint ToPixel(RgbColor colour) =>
            (uint)(colour.R << 16 | colour.G << 8 | colour.B);

        static void AssertReadable(ControlDrawing drawing, RgbaColor background, GdiTextProofSurface surface,
            GdiFontFamilyResolver resolver, GdiTextShapingProvider provider, TextPreparation preparation,
            GdiRenderSession renderer, string state)
        {
            (RgbaColor foreground, string text) = drawing switch
            {
                LabelDrawing label => (label.Foreground, label.Text),
                TextBoxDrawing textBox => (textBox.Foreground, textBox.Text),
                _ => throw new AssertionException($"{state} returned an unexpected drawing type.")
            };
            RgbColor fillColour = new(background.R, background.G, background.B);
            uint fillPixel = ToPixel(fillColour);
            surface.FillPixels(0, 0, surface.Width, surface.Height, fillPixel);
            ControlDrawing renderDrawing = drawing is TextBoxDrawing textBoxDrawing
                ? textBoxDrawing with
                {
                    Geometry = preparation.PrepareTextBox(textBoxDrawing.Text, textBoxDrawing.FontFamily,
                        textBoxDrawing.FontSize, isPassword: false, textBoxDrawing.FontWeight,
                        textBoxDrawing.Spacing)
                }
                : drawing;
            using (var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
                resolver, renderer, provider, textPreparation: preparation))
            using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
            {
                renderDrawing.Draw(context, surface.Width, surface.Height);
            }

            uint[] pixels = surface.ReadPixels();
            int inkColumns = Enumerable.Range(4, Math.Max(0, surface.Width - 8))
                .Count(x => Enumerable.Range(4, Math.Max(0, surface.Height - 8))
                    .Any(y => (pixels[y * surface.Width + x] & 0x00FFFFFF) != fillPixel));
            Assert.Multiple(() =>
            {
                Assert.That(text, Is.Not.Empty, $"{state} must contain visible text.");
                Assert.That(foreground, Is.Not.EqualTo(background), $"{state} foreground must differ from its fill.");
                Assert.That(inkColumns, Is.GreaterThanOrEqualTo(2),
                    $"{state} must draw glyph ink across multiple inner columns.");
            });
        }
    }

    [Test]
    public void AuthoredViewPopulatesGridTotalsAndCalculatedAmountLocks()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");
            AssertQuoteColumns(grid);
            Assert.Multiple(() =>
            {
                Assert.That(grid.RowCount, Is.EqualTo(drafts[0].Lines.Count));
                Assert.That(grid.RowCount, Is.EqualTo(9));
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Call-out"));
                Assert.That(grid.GetCellText(0, 2), Is.EqualTo("12.5"));
                Assert.That(grid.GetCellText(0, 3), Is.EqualTo(QuoteDraft.FormatAmount(drafts[0].Lines[0].Amount)));
                Assert.That(grid.GetCellText(8, 0), Is.EqualTo("Frame clips"));
                Assert.That(grid.GetCellText(8, 1), Is.EqualTo("3"));
                Assert.That(grid.GetCellText(8, 2), Is.EqualTo("0.55"));
                Assert.That(grid.GetCellText(8, 3), Is.EqualTo("£1.65"));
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
    public void BoundGridAcceptsUserEditsAndIgnoresDirectCellTextWrites()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteLine line = drafts[0].Lines[0];
        decimal initialTotal = drafts[0].Total;

        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");

            Assert.Throws<InvalidOperationException>(() => grid.SetCellText(0, 1, "0"));
            Assert.Throws<InvalidOperationException>(() => grid.SetCellText(0, 2, "12.345"));
            Assert.Multiple(() =>
            {
                Assert.That(line.Quantity, Is.EqualTo(2));
                Assert.That(line.UnitPrice, Is.EqualTo(12.50m));
                Assert.That(drafts[0].Total, Is.EqualTo(initialTotal));
                Assert.That(total.Text, Is.EqualTo(QuoteDraft.FormatAmount(initialTotal)));
            });

            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            grid.GetFocusCellEditor(0, 1)!.Text = "3.000";
            Assert.That(grid.TryCommitEdit(), Is.True);
            Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
            grid.GetFocusCellEditor(0, 2)!.Text = "10.250";
            Assert.That(grid.TryCommitEdit(), Is.True);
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
        drafts[0].ReplaceLines(
        [
            new QuoteLine("Call-out", 2, 12.50m),
            new QuoteLine("Parts", 5, 7.99m)
        ]);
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

    [Test]
    public void CustomerChangeKeepsRejectedEditAndPreservesEachCustomerDraftAfterCorrection()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteDraft firstDraft = drafts[0];
        QuoteDraft secondDraft = drafts[1];

        Run(drafts, window =>
        {
            DropDownList customer = Find<DropDownList>(window.Content.Root, "customer");
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Label total = Find<Label>(window.Content.Root, "quote-total");

            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            TextBox quantityEditor = grid.GetFocusCellEditor(0, 1)!;
            quantityEditor.Text = "77777";

            customer.SelectedIndex = 1;

            Assert.Multiple(() =>
            {
                Assert.That(customer.SelectedIndex, Is.Zero);
                Assert.That(grid.RowCount, Is.EqualTo(firstDraft.Lines.Count));
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Call-out"));
                Assert.That(grid.TestingDraftText, Is.EqualTo("77777"));
                Assert.That(grid.HasPendingEdit, Is.True);
                Assert.That(firstDraft.Lines[0].Quantity, Is.EqualTo(2));
                Assert.That(firstDraft.Total, Is.EqualTo(64.95m));
                Assert.That(secondDraft.Lines[0].Quantity, Is.EqualTo(1));
                Assert.That(total.Text, Is.EqualTo("£64.95"));
            });

            quantityEditor.Text = "3";
            customer.SelectedIndex = 1;

            Assert.Multiple(() =>
            {
                Assert.That(customer.SelectedIndex, Is.EqualTo(1));
                Assert.That(grid.HasPendingEdit, Is.False);
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Site visit"));
                Assert.That(secondDraft.Total, Is.EqualTo(62m));
                Assert.That(total.Text, Is.EqualTo("£62.00"));
            });

            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            grid.GetFocusCellEditor(0, 1)!.Text = "2";
            Assert.That(grid.TryCommitEdit(), Is.True);
            Assert.That(secondDraft.Lines[0].Quantity, Is.EqualTo(2));
            Assert.That(secondDraft.Total, Is.EqualTo(107m));

            customer.SelectedIndex = 0;
            Assert.Multiple(() =>
            {
                Assert.That(grid.GetCellText(0, 1), Is.EqualTo("3"));
                Assert.That(firstDraft.Total, Is.EqualTo(77.45m));
                Assert.That(total.Text, Is.EqualTo("£77.45"));
            });

            customer.SelectedIndex = 1;
            Assert.Multiple(() =>
            {
                Assert.That(grid.GetCellText(0, 1), Is.EqualTo("2"));
                Assert.That(secondDraft.Total, Is.EqualTo(107m));
                Assert.That(total.Text, Is.EqualTo("£107.00"));
            });
        });
    }

    [Test]
    public void AddLineDisablesAtCapacityAndReenablesAfterRemovingALine()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteDraft draft = drafts[0];
        draft.ReplaceLines(Enumerable.Range(0, QuoteDraft.MaximumLineCount)
            .Select(index => new QuoteLine($"Line {index}", 1, 1m)));

        Run(drafts, window =>
        {
            DataGrid grid = Find<DataGrid>(window.Content.Root, "line-grid");
            Button addLine = Find<Button>(window.Content.Root, "add-line");
            Button removeLine = Find<Button>(window.Content.Root, "remove-line");

            Assert.That(grid.RowCount, Is.EqualTo(QuoteDraft.MaximumLineCount));
            Assert.That(addLine.IsEnabled, Is.False);
            Assert.That(grid.SelectCell(grid.RowCount - 1, 0), Is.True);
            removeLine.DispatchClick();

            Assert.That(grid.RowCount, Is.EqualTo(QuoteDraft.MaximumLineCount - 1));
            Assert.That(addLine.IsEnabled, Is.True);
            addLine.DispatchClick();

            Assert.That(grid.RowCount, Is.EqualTo(QuoteDraft.MaximumLineCount));
            Assert.That(addLine.IsEnabled, Is.False);
        });
    }

    [Test]
    public void QuoteFileRoundTripsEditableValuesAndRejectsUnknownShapeOrInvalidPrice()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-jobsdesk-");
        try
        {
            string path = Path.Combine(directory.FullName, "quote.json");
            var file = new JobsDeskView.QuoteFile("customer-001",
            [new JobsDeskView.QuoteFileLine("Call-out", 3, 10.25m)]);

            JobsDeskView.WriteAtomically(path, file);
            JobsDeskView.QuoteFile loaded = JobsDeskView.ReadQuote(path);

            Assert.Multiple(() =>
            {
                Assert.That(loaded.CustomerId, Is.EqualTo("customer-001"));
                Assert.That(loaded.Lines, Is.EqualTo(file.Lines));
                Assert.That(File.ReadAllText(path), Does.Not.Contain("Amount"));
            });

        byte[] original = File.ReadAllBytes(path);
        var replacement = new JobsDeskView.QuoteFile("customer-001",
        [new JobsDeskView.QuoteFileLine("Call-out", 4, 10.25m)]);
        Assert.Catch(() => JobsDeskView.WriteAtomically(path, replacement));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
        JobsDeskView.WriteAtomically(path, replacement, overwriteConfirmed: true);
        Assert.That(JobsDeskView.ReadQuote(path).Lines, Is.EqualTo(replacement.Lines));

            File.WriteAllText(path, "{\"customerId\":\"customer-001\",\"lines\":[],\"unexpected\":true}");
            Assert.Throws<InvalidDataException>(() => JobsDeskView.ReadQuote(path));
            File.WriteAllText(path, "{\"customerId\":\"customer-001\",\"lines\":[{\"description\":\"x\",\"quantity\":1,\"unitPrice\":12.345}]}");
            Assert.Throws<InvalidDataException>(() => JobsDeskView.ReadQuote(path));
            File.WriteAllText(path, "{\"customerId\":\"customer-001\",\"lines\":[{\"description\":\"x\",\"quantity\":1.01,\"unitPrice\":12.50}]}");
            Assert.Throws<InvalidDataException>(() => JobsDeskView.ReadQuote(path));
            File.WriteAllText(path, "{\"customerId\":\"customer-001\",\"lines\":[{\"description\":\"bad\\nline\",\"quantity\":1,\"unitPrice\":12.50}]}");
            Assert.Throws<InvalidDataException>(() => JobsDeskView.ReadQuote(path));
        }
        finally { Directory.Delete(directory.FullName, recursive: true); }
    }

    [Test]
    public void FailedAtomicQuoteReplacementPreservesOriginalFileAndCleansTemporaryFile()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-jobsdesk-");
        try
        {
            string path = Path.Combine(directory.FullName, "quote.json");
            byte[] original = System.Text.Encoding.UTF8.GetBytes("original quote");
            File.WriteAllBytes(path, original);
            var replacement = new JobsDeskView.QuoteFile("customer-001", []);

            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Exception? failure = Assert.Catch(() => JobsDeskView.WriteAtomically(path, replacement));
                Assert.That(failure, Is.TypeOf<IOException>().Or.TypeOf<UnauthorizedAccessException>());
            }

            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            Assert.That(Directory.GetFiles(directory.FullName, ".quote.json.*.tmp"), Is.Empty);
        }
        finally { Directory.Delete(directory.FullName, recursive: true); }
    }

    [Test]
    public void OpeningAnotherCustomerReplacesOnlyItsDraftAndPublishesTheNewGridSourceOnce()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteLine oldInactiveLine = drafts[1].Lines[0];
        var model = new JobsDeskModel(drafts, static () => true, static () => { }, static () => { });
        model.SelectedLine = drafts[0].Lines[0];
        int retiredDraftTotalChanges = 0;
        drafts[1].PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(QuoteDraft.Total)) retiredDraftTotalChanges++;
        };
        int lineSourceChanges = 0;
        int totalChanges = 0;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(JobsDeskModel.Lines)) lineSourceChanges++;
            if (args.PropertyName == nameof(JobsDeskModel.TotalText)) totalChanges++;
        };
        QuoteLine openedLine = new("Replacement", 2, 10m);

        model.ShowDraft(drafts[1], [openedLine]);

        Assert.Multiple(() =>
        {
            Assert.That(model.CustomerId, Is.EqualTo("customer-002"));
            Assert.That(model.SelectedLine, Is.Null);
            Assert.That(model.Lines, Is.EqualTo(new[] { openedLine }));
            Assert.That(model.TotalText, Is.EqualTo("£20.00"));
            Assert.That(drafts[0].Lines.Count, Is.EqualTo(9));
            Assert.That(drafts[0].Lines[^1].Description, Is.EqualTo("Frame clips"));
            Assert.That(lineSourceChanges, Is.EqualTo(1));
            Assert.That(totalChanges, Is.EqualTo(1));
        });

        decimal total = drafts[1].Total;
        int totalChangesAfterReplacement = retiredDraftTotalChanges;
        oldInactiveLine.Quantity = 9;
        Assert.Multiple(() =>
        {
            Assert.That(drafts[1].Total, Is.EqualTo(total));
            Assert.That(retiredDraftTotalChanges, Is.EqualTo(totalChangesAfterReplacement),
                "An item retired by replacing its collection no longer raises draft dependants.");
        });
    }

    [Test]
    public void ReplacingTheCurrentCustomerPublishesItsGridSourceAndCapacityOnce()
    {
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        var model = new JobsDeskModel(drafts, static () => true, static () => { }, static () => { });
        int lineSourceChanges = 0;
        int capacityChanges = 0;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(JobsDeskModel.Lines)) lineSourceChanges++;
            if (args.PropertyName == nameof(JobsDeskModel.CanAddLine)) capacityChanges++;
        };
        QuoteLine[] replacement = Enumerable.Range(0, QuoteDraft.MaximumLineCount)
            .Select(index => new QuoteLine($"Replacement {index}", 1, 1m)).ToArray();

        model.ShowDraft(drafts[0], replacement);

        Assert.Multiple(() =>
        {
            Assert.That(model.Lines, Is.EqualTo(replacement));
            Assert.That(model.Lines.Count, Is.EqualTo(QuoteDraft.MaximumLineCount));
            Assert.That(model.CanAddLine, Is.False);
            Assert.That(lineSourceChanges, Is.EqualTo(1));
            Assert.That(capacityChanges, Is.EqualTo(1));
        });
    }

    private static void AssertQuoteColumns(DataGrid grid)
    {
        string[] expectedHeaders = ["Description", "Qty", "Unit price", "Amount"];
        double[] expectedWidths = [304, 82, 150, 214];
        Assert.That(grid.TestingHeaders, Is.EqualTo(expectedHeaders));
        for (int column = 0; column < expectedHeaders.Length; column++)
        {
            Assert.That(grid.TryGetTestingHeader(column, out Label? header), Is.True);
            Assert.That(header!.IsTabStop, Is.False);
            Assert.That(header.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> width), Is.True);
            Assert.That(width.Value, Is.EqualTo(LayoutLength.Pixels(expectedWidths[column])));
        }
    }

    [Test]
    public void Qt_quote_uses_the_compiled_grid_and_picker_and_preserves_the_other_customers_draft()
    {
        var drafts = JobsDeskQt::Gubb.JobsDesk.QuoteDraft.CreateSamples();
        var view = new JobsDeskQt::Gubb.JobsDesk.JobsDeskView(drafts);
        DataGrid? closedGrid = null;
        ShippingBillingBindingAcceptanceTests.RunActualForm(view, window =>
        {
            var root = window.Content.Root;
            var customer = Find<DropDownList>(root, "customer");
            var grid = Find<DataGrid>(root, "line_grid");
            var total = Find<Label>(root, "quote_total");
            var remove = Find<Button>(root, "remove_line");
            var empty = Find<Label>(root, "empty_state");
            closedGrid = grid;
            AssertQuoteColumns(grid);
            Assert.That(grid.RowCount, Is.EqualTo(9));
            Assert.That(empty.HasBindingVisibilityHide, Is.True);

            Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
            Assert.That(remove.IsEnabled, Is.True);
            var price = grid.GetFocusCellEditor(0, 2)!;
            price.Text = "12.345";
            Assert.That(grid.TryCommitEdit(), Is.False);
            Assert.That(grid.TestingDraftText, Is.EqualTo("12.345"));
            Assert.That(drafts[0].Lines[0].UnitPrice, Is.EqualTo(12.50m));
            Assert.That(total.Text, Is.EqualTo("£64.95"));

            price.Text = "12.50";
            Assert.That(grid.TryCommitEdit(), Is.True);
            SetQuantity("7");
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£87.50"));
            Assert.That(total.Text, Is.EqualTo("£127.45"));

            customer.SelectedIndex = 2;
            Assert.That(customer.SelectedValue, Is.EqualTo(drafts[2].Customer.Id));
            Assert.That(remove.IsEnabled, Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Survey"));
            SetQuantity("2");
            Assert.That(total.Text, Is.EqualTo("£64.00"));
            remove.DispatchClick();
            Assert.That(grid.HasBindingVisibilityHide, Is.True);
            Assert.That(empty.HasBindingVisibilityHide, Is.False);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(empty, out var bounds), Is.True);
            Assert.That(bounds.BorderBox.Height, Is.GreaterThan(0));
            Find<Button>(root, "add_line").DispatchClick();
            Assert.That(grid.HasBindingVisibilityHide, Is.False);
            Assert.That(grid.RowCount, Is.EqualTo(1));

            customer.SelectedIndex = 0;
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("7"));
            Assert.That(total.Text, Is.EqualTo("£127.45"));

            void SetQuantity(string value)
            {
                Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
                grid.GetFocusCellEditor(0, 1)!.Text = value;
                Assert.That(grid.TryCommitEdit(), Is.True);
            }
        });
        Assert.That(closedGrid!.IsDisposed, Is.True);
        drafts[0].AddLine();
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
