using Gubb.Controls;
using Gubb.Drawing;
using Gubb.FrameworkOperations;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Tests;

internal static class FrameworkGridScrollBenchmark
{
    private const int RowCount = 100_000;
    private const int SelectedRow = 4;
    private const int SelectedColumn = 1;
    private const double InitialOffset = 96;
    private const double ScrolledOffset = 128;
    private static readonly LogicalBounds Viewport = new(0, 0, 600, 320);

    internal static IReadOnlyList<FrameworkWorkloadOperation> RunGridScrollWorkload(int count, int warmup, int repeats)
    {
        DataGrid grid = CreateGrid();
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(Viewport);
        if (!grid.SelectCell(SelectedRow, SelectedColumn))
            throw new InvalidOperationException("Could not select the remembered DataGrid cell.");
        Control target = grid.GetFocusCellTarget(SelectedRow, SelectedColumn) ??
            throw new InvalidOperationException("The selected DataGrid cell has no focus target.");
        coordinator.SetKeyboardFocus(true);
        if (!coordinator.SetKeyboardTarget(target))
            throw new InvalidOperationException("Could not focus the selected DataGrid cell.");
        double lastInitialOffset = double.NaN;
        double lastScrolledOffset = double.NaN;
        int lastRealisedRows = 0;

        void Setup(bool focused)
        {
            coordinator.SetKeyboardFocus(focused);
            grid.TestingRowsViewport.ScrollTo(InitialOffset);
            coordinator.Update(Viewport);
            lastInitialOffset = grid.TestingVerticalOffset;
        }

        void Apply()
        {
            grid.TestingRowsViewport.ScrollTo(ScrolledOffset);
            coordinator.Update(Viewport);
        }

        void Verify(bool focused)
        {
            lastScrolledOffset = grid.TestingVerticalOffset;
            lastRealisedRows = grid.TestingRealisedRowCount;
            if (coordinator.IsKeyboardFocused != focused || lastInitialOffset != InitialOffset || lastScrolledOffset != ScrolledOffset)
            {
                throw new InvalidOperationException($"DataGrid keyboard-focused={coordinator.IsKeyboardFocused} (expected {focused}) " +
                    $"with scroll offsets {lastInitialOffset} then {lastScrolledOffset}.");
            }
            if (grid.SelectedCell != (SelectedRow, SelectedColumn) || grid.HasPendingEdit)
                throw new InvalidOperationException("DataGrid selection changed or entered edit mode while scrolling.");
            if (lastRealisedRows is < 1 or > 16)
                throw new InvalidOperationException($"DataGrid realised {lastRealisedRows} rows for a 320-pixel viewport.");
            if (!grid.TryGetTestingRowElement(SelectedRow, out _, out _))
                throw new InvalidOperationException("The remembered selected row was not realised after scrolling.");
            if (!ReferenceEquals(grid.GetFocusCellTarget(SelectedRow, SelectedColumn), target))
                throw new InvalidOperationException("Scrolling replaced the selected cell.");
            if (target.IsFocused != focused)
                throw new InvalidOperationException($"The selected cell should have IsFocused={focused} after scrolling.");
            if (!ReferenceEquals(coordinator.TestingFocusedControl, target))
                throw new InvalidOperationException("DataGrid did not keep the same remembered keyboard target after scrolling.");
        }

        foreach (bool focused in new[] { true, false })
        {
            for (int index = 0; index < warmup; index++)
            {
                Setup(focused);
                Apply();
                Verify(focused);
            }
        }

        var focusedBatches = new List<BatchResult>(repeats);
        var unfocusedBatches = new List<BatchResult>(repeats);
        for (int repeat = 0; repeat < repeats; repeat++)
        {
            bool focusedFirst = repeat % 2 == 0;
            MeasureCondition(focusedFirst, repeat);
            MeasureCondition(!focusedFirst, repeat);
        }

        return
        [
            new FrameworkWorkloadOperation("grid-scroll-focused",
                "Scroll a 100,000-row, two-column DataGrid by one row and update its coordinator at 600 by 320 with keyboard focus active.", focusedBatches),
            new FrameworkWorkloadOperation("grid-scroll-unfocused",
                "Scroll the same 100,000-row, two-column DataGrid by one row and update its coordinator at 600 by 320 with keyboard focus inactive.", unfocusedBatches)
        ];

        void MeasureCondition(bool focused, int repeat)
        {
            IReadOnlyList<BatchResult> batch = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, 0, 1,
                setup: _ => Setup(focused),
                apply: _ => Apply(),
                verify: _ => Verify(focused),
                result: () => $"offset={lastScrolledOffset:0};selected={SelectedRow},{SelectedColumn};realisedRows={lastRealisedRows};focused={focused}");
            BatchResult numberedBatch = batch.Single() with { Repeat = repeat + 1 };
            (focused ? focusedBatches : unfocusedBatches).Add(numberedBatch);
        }
    }

    private static DataGrid CreateGrid()
    {
        var rows = Enumerable.Range(0, RowCount)
            .Select(row => (IReadOnlyList<string>)[ $"row-{row}", $"value-{row}" ]);
        return new DataGrid([new DataGridColumn("Name", 120), new DataGridColumn("Value", 120)], rows);
    }

    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize,
        double availableWidth, FontWeight weight = default, TextSpacing spacing = default)
    {
        double advance = fontSize * 0.55;
        PreparedGlyph[] glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false,
        TextSpacing spacing = default)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }
}
