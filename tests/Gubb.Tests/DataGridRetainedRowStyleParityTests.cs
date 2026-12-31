using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DataGridRetainedRowStyleParityTests
{
    [Test]
    public void RetainedRowsKeepTheSameEffectiveValuesAndSourcesAsAFullResolve()
        => RetainedRowMatchesFullResolve(positionSensitive: false);

    [Test]
    public void PositionSensitiveRowSelectorRecomputesForTheNewFirstRealisedRow()
        => RetainedRowMatchesFullResolve(positionSensitive: true);

    [Test]
    public void InheritedColourChangeBeforeTheNextScrollMatchesFullResolveForTheRetainedCell()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 20).Select(index => (IReadOnlyList<string>)[$"row {index}"]));
        var initialColour = new RgbaColor(24, 48, 72, 255);
        var changedColour = new RgbaColor(72, 48, 24, 255);
        root.LocalStyle.Set(StyleProperties.Color, initialColour);
        root.AddChild(grid);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("input", new StyleDeclaration<FontWeight>(StyleProperties.FontWeight,
                StyleValue<FontWeight>.From(FontWeight.Bold)))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 320);
        coordinator.Update(viewport);
        grid.TestingRowsViewport.ScrollTo(96);
        coordinator.Update(viewport);

        const int targetRow = 4;
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? originalCell, out long originalIdentity), Is.True);
        Assert.That(originalCell, Is.Not.Null);
        var originalStyle = Snapshot((UiElement)originalCell!);
        Assert.That(originalStyle.Colour.Value, Is.EqualTo(initialColour));
        Assert.That(originalStyle.Colour.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(originalStyle.Colour.Source.InheritedFrom, Is.Not.Null);

        root.LocalStyle.Set(StyleProperties.Color, changedColour);
        grid.TestingRowsViewport.ScrollTo(120);
        coordinator.Update(viewport);

        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? afterScrollCell, out long afterScrollIdentity), Is.True);
        Assert.That(afterScrollCell, Is.SameAs(originalCell));
        Assert.That(afterScrollIdentity, Is.EqualTo(originalIdentity));
        var retainedStyle = Snapshot((UiElement)afterScrollCell!);
        Assert.That(retainedStyle.Colour.Value, Is.EqualTo(changedColour));
        Assert.That(retainedStyle.Colour.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(retainedStyle.Colour.Source.InheritedFrom, Is.Not.Null);

        _ = new StyleResolver().Update(root, viewport.Width, viewport.Height);
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? afterFullResolveCell, out long afterFullResolveIdentity), Is.True);
        Assert.That(afterFullResolveCell, Is.SameAs(originalCell));
        Assert.That(afterFullResolveIdentity, Is.EqualTo(originalIdentity));
        Assert.That(Snapshot((UiElement)afterFullResolveCell!), Is.EqualTo(retainedStyle),
            "inherited value or provenance differs from a forced full resolve after the same row remains realised");
    }

    [Test]
    public void FocusedRetainedRowKeepsAuthoredFocusColourAcrossAlignedScroll()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 20).Select(index => (IReadOnlyList<string>)[$"row {index}"]));
        var focusColour = new RgbaColor(18, 92, 164, 255);
        root.AddChild(grid);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("input:focus", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(focusColour)))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 320);
        coordinator.Update(viewport);
        grid.TestingRowsViewport.ScrollTo(96);
        coordinator.Update(viewport);

        const int targetRow = 5;
        Assert.That(grid.TryGetTestingRowElement(targetRow, out UiElement? originalRow, out _), Is.True);
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? originalCell, out long originalIdentity), Is.True);
        Assert.That(grid.SelectCell(targetRow, 0), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(originalCell!), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((targetRow, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(originalCell));
        coordinator.Update(viewport);

        Assert.That(originalCell!.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> focusedStyle), Is.True);
        Assert.That(focusedStyle.Value, Is.EqualTo(focusColour));
        Assert.That(focusedStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(focusedStyle.Source.Selector, Is.EqualTo("input:focus"));
        long attachment = originalCell.AttachmentVersion;
        AssertRowVisibleAt(96);

        grid.TestingRowsViewport.ScrollTo(120);
        coordinator.Update(viewport);
        AssertRowVisibleAt(120);

        Assert.That(grid.SelectedCell, Is.EqualTo((targetRow, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(originalCell));
        Assert.That(grid.TryGetTestingRowElement(targetRow, out UiElement? retainedRow, out _), Is.True);
        Assert.That(retainedRow, Is.SameAs(originalRow));
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? retainedCell, out long retainedIdentity), Is.True);
        Assert.That(retainedCell, Is.SameAs(originalCell));
        Assert.That(retainedIdentity, Is.EqualTo(originalIdentity));
        Assert.That(retainedCell!.AttachmentVersion, Is.EqualTo(attachment));
        Assert.That(retainedCell.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> retainedStyle), Is.True);
        Assert.That(retainedStyle.Value, Is.EqualTo(focusColour));
        Assert.That(retainedStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(retainedStyle.Source.Selector, Is.EqualTo("input:focus"));

        _ = new StyleResolver().Update(root, viewport.Width, viewport.Height);

        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? afterFullResolve, out long afterFullResolveIdentity), Is.True);
        Assert.That(afterFullResolve, Is.SameAs(originalCell));
        Assert.That(afterFullResolveIdentity, Is.EqualTo(originalIdentity));
        Assert.That(afterFullResolve!.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> fullResolveStyle), Is.True);
        Assert.That(fullResolveStyle, Is.EqualTo(retainedStyle),
            "retained focus styling must match a forced full resolve after the aligned scroll");

        void AssertRowVisibleAt(double expectedOffset)
        {
            Assert.That(grid.TestingVerticalOffset, Is.EqualTo(expectedOffset).Within(0.01));
            Assert.That(root.TryGetLayoutBounds(grid.TestingRowsViewport, out LayoutBox rowsBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(originalRow!, out LayoutBox rowBox), Is.True);
            Assert.That(rowBox.BorderBox.Intersects(rowsBox.ContentBox), Is.True,
                "the focused retained row must remain within the rows viewport at each measured offset");
        }
    }

    [Test]
    public void FocusedCellCanBeRetiredByScrollingAndRevealedWithCurrentFocusAndInput()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 30).Select(index => (IReadOnlyList<string>)[$"row {index}"]));
        var focusColour = new RgbaColor(18, 92, 164, 255);
        root.AddChild(grid);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("input:focus", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(focusColour)))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 320);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);

        const int selectedRow = 5;
        Assert.That(grid.SelectCell(selectedRow, 0), Is.True);
        Assert.That(grid.TryGetTestingCell(selectedRow, 0, out Control? initialCell, out _), Is.True);
        Assert.That(initialCell, Is.Not.Null);
        Control originalCell = grid.GetFocusCellTarget(selectedRow, 0)!;
        Assert.That(originalCell, Is.SameAs(initialCell));
        Assert.That(coordinator.SetKeyboardTarget(originalCell), Is.True);
        coordinator.Update(viewport);

        grid.TestingRowsViewport.ScrollTo(20 * 32d);
        coordinator.Update(viewport);

        Assert.That(grid.SelectedCell, Is.EqualTo((selectedRow, 0)));
        Assert.That(grid.TryGetTestingRowElement(selectedRow, out _, out _), Is.False);
        Assert.That(originalCell.IsDisposed, Is.True);

        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
        coordinator.Update(viewport);

        Control revealedCell = grid.GetFocusCellTarget(selectedRow, 0)!;
        Assert.That(revealedCell, Is.Not.SameAs(originalCell));
        Assert.That(revealedCell.IsDisposed, Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(revealedCell));
        Assert.That(revealedCell.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> focusedStyle), Is.True);
        Assert.That(focusedStyle.Value, Is.EqualTo(focusColour));
        Assert.That(focusedStyle.Source.Selector, Is.EqualTo("input:focus"));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((selectedRow + 1, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(selectedRow + 1, 0)));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        TextBox editor = grid.GetFocusCellEditor(selectedRow + 1, 0)!;
        coordinator.InputText("draft");

        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("row 6draft"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("row 6draft"));
        Assert.That(grid.GetCellText(selectedRow + 1, 0), Is.EqualTo("row 6"));
        Assert.That(originalCell.IsDisposed, Is.True);
    }

    [Test]
    public void PreparationStyleChangesArePublishedForBothChangedGridOwners()
    {
        using var root = new UiRoot();
        var firstGrid = MakeGrid();
        var secondGrid = MakeGrid();
        root.AddChild(firstGrid);
        root.AddChild(secondGrid);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 320);
        coordinator.Update(viewport);
        firstGrid.LocalStyle.Set(StyleProperties.DataGridRowHeight, LayoutLength.Pixels(24));
        secondGrid.LocalStyle.Set(StyleProperties.DataGridRowHeight, LayoutLength.Pixels(40));

        coordinator.Update(viewport);

        AssertRowHeight(firstGrid, 24);
        AssertRowHeight(secondGrid, 40);

        static DataGrid MakeGrid()
        {
            var grid = new DataGrid([new DataGridColumn("Value", 120)], [["row"]]);
            grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            grid.SetAllocatedHeight(80);
            return grid;
        }

        void AssertRowHeight(DataGrid grid, double expectedHeight)
        {
            Assert.That(grid.TryGetEffectiveStyle(StyleProperties.DataGridRowHeight,
                out EffectiveStyle<LayoutLength> rowHeightStyle), Is.True);
            Assert.That(rowHeightStyle.Value, Is.EqualTo(LayoutLength.Pixels(expectedHeight)));
            Assert.That(grid.TryGetTestingRowElement(0, out UiElement? row, out _), Is.True);
            Assert.That(root.TryGetLayoutBounds(row!, out LayoutBox rowLayout), Is.True);
            Assert.That(rowLayout.BorderBox.Height, Is.EqualTo(expectedHeight).Within(0.01));
        }
    }

    [Test]
    public void DatagridCellClassStylesDisplaysAndDraftEditorsAcrossReuse()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([
            new DataGridColumn("Name", 120),
            DataGridColumn.CheckBox("Enabled", 80),
            DataGridColumn.FixedChoice("State", 120, ["New", "Ready"])
        ], []);
        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("row", ["Ada", "true", "Ready"])]), Is.True);
        var authoredColour = new RgbaColor(24, 48, 72, 255);
        root.AddChild(grid);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".datagrid-cell",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(authoredColour)))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 240);
        coordinator.Update(viewport);

        UiElement header = (UiElement)grid.Children[0];
        Assert.That(header.Children.OfType<UiElement>().All(child => !child.HasClass("datagrid-cell")), Is.True);
        Assert.That(grid.TryGetTestingRowElement(0, out _, out _), Is.True);

        for (int column = 0; column < 3; column++)
        {
            Assert.That(grid.TryGetTestingCell(0, column, out Control? display, out _), Is.True);
            Assert.That(display!.HasClass("datagrid-cell"), Is.True);
            AssertAuthorCellColour(display);

            Assert.That(grid.SelectCell(0, column, beginEdit: true), Is.True);
            Control? editor = grid.GetFocusCellTarget(0, column);
            coordinator.Update(viewport);
            Assert.That(editor, Is.Not.Null);
            Assert.That(editor!.HasClass("datagrid-cell"), Is.True);
            Assert.That(editor.HasClass("datagrid-cell-selected"), Is.True);
            Assert.That(editor.HasClass("datagrid-cell-draft"), Is.True);
            AssertAuthorCellColour(editor);

            grid.CancelEdit();
            Assert.That(grid.TryGetTestingCell(0, column, out Control? restoredDisplay, out _), Is.True);
            Assert.That(restoredDisplay, Is.SameAs(display));
            Assert.That(restoredDisplay!.HasClass("datagrid-cell"), Is.True);
            Assert.That(restoredDisplay.HasClass("datagrid-cell-selected"), Is.True);
            Assert.That(restoredDisplay.HasClass("datagrid-cell-draft"), Is.False);
            AssertAuthorCellColour(restoredDisplay);
        }

        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("row", ["Grace", "false", "New"])]), Is.True);
        coordinator.Update(viewport);
        for (int column = 0; column < 3; column++)
        {
            Assert.That(grid.TryGetTestingCell(0, column, out Control? reusedDisplay, out _), Is.True);
            Assert.That(reusedDisplay!.HasClass("datagrid-cell"), Is.True);
            AssertAuthorCellColour(reusedDisplay);
        }

        void AssertAuthorCellColour(UiElement cell)
        {
            Assert.That(cell.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour), Is.True);
            Assert.That(colour.Value, Is.EqualTo(authoredColour));
            Assert.That(colour.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(colour.Source.Selector, Is.EqualTo(".datagrid-cell"));
        }
    }

    [Test]
    public void Keyed_reorder_retains_rows_in_model_order_and_recomputes_position_sensitive_style()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.TrySetKeyedRows([
            new DataGridKeyedRow("first", ["one"]),
            new DataGridKeyedRow("moving", ["two"]),
            new DataGridKeyedRow("last", ["three"])
        ]);
        var secondColour = new RgbaColor(190, 30, 40, 255);
        var thirdColour = new RgbaColor(30, 50, 190, 255);
        root.AddChild(grid);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("div > div:nth-child(2) input",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(secondColour))),
            new StyleRule("div > div:nth-child(3) input",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(thirdColour)))
        ])]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 320);
        coordinator.Update(viewport);

        Assert.That(grid.TryGetTestingRowElement(0, out UiElement? firstRow, out _), Is.True);
        Assert.That(grid.TryGetTestingRowElement(1, out UiElement? movingRow, out _), Is.True);
        Assert.That(grid.TryGetTestingRowElement(2, out UiElement? lastRow, out _), Is.True);
        Assert.That(grid.TryGetTestingCell(1, 0, out Control? movingCell, out long movingIdentity), Is.True);
        Assert.That(Snapshot((UiElement)movingCell!).Colour.Value, Is.EqualTo(secondColour));

        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("last", ["three"]),
            new DataGridKeyedRow("first", ["one"]),
            new DataGridKeyedRow("moving", ["two"])
        ]), Is.True);
        coordinator.Update(viewport);

        Assert.That(grid.RowsContainerForStyleResolution.Children,
            Is.EqualTo(new UiNode[] { lastRow!, firstRow!, movingRow! }));
        Assert.That(grid.TryGetTestingRowElement(2, out UiElement? retainedMovingRow, out _), Is.True);
        Assert.That(retainedMovingRow, Is.SameAs(movingRow));
        Assert.That(grid.TryGetTestingCell(2, 0, out Control? retainedMovingCell, out long retainedIdentity), Is.True);
        Assert.That(retainedMovingCell, Is.SameAs(movingCell));
        Assert.That(retainedIdentity, Is.EqualTo(movingIdentity));
        var retainedStyle = Snapshot((UiElement)retainedMovingCell!);
        Assert.That(retainedStyle.Colour.Value, Is.EqualTo(thirdColour));
        Assert.That(retainedStyle.Colour.Source.Origin, Is.EqualTo(StyleOrigin.Author));

        _ = new StyleResolver().Update(root, viewport.Width, viewport.Height);
        Assert.That(grid.TryGetTestingCell(2, 0, out Control? afterFullResolve, out long afterFullResolveIdentity), Is.True);
        Assert.That(afterFullResolve, Is.SameAs(movingCell));
        Assert.That(afterFullResolveIdentity, Is.EqualTo(movingIdentity));
        Assert.That(Snapshot((UiElement)afterFullResolve!), Is.EqualTo(retainedStyle),
            "the retained row's position-sensitive style must match a full resolve after reordering");
    }

    private static void RetainedRowMatchesFullResolve(bool positionSensitive)
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 20).Select(index => (IReadOnlyList<string>)[$"row {index}"]));
        root.AddChild(grid);
        string selector = positionSensitive ? "div > div:nth-child(5) input" : "input";
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(selector,
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(24, 48, 72, 255))),
                new StyleDeclaration<FontWeight>(StyleProperties.FontWeight,
                    StyleValue<FontWeight>.From(FontWeight.Bold)))
        ])]);
        root.SetThemeStyleSheets([new StyleSheet([
            new StyleRule("input", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(220, 230, 240, 255))))
        ], ThemeAppearance.Light)]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 600, 320));
        int targetRow = positionSensitive ? 4 : 1;
        Assert.That(grid.TryGetTestingRowElement(targetRow, out UiElement? row, out _), Is.True);
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? cell, out long rowIdentity), Is.True);
        Assert.That(cell, Is.Not.Null);
        Assert.That(Snapshot((UiElement)cell!).Colour.Source.Origin, Is.EqualTo(StyleOrigin.Author));

        grid.TestingRowsViewport.ScrollTo(positionSensitive ? 160 : 96);
        coordinator.Update(new LogicalBounds(0, 0, 600, 320));
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? retainedCell, out long retainedIdentity), Is.True);
        Assert.That(retainedCell, Is.SameAs(cell));
        Assert.That(retainedIdentity, Is.EqualTo(rowIdentity));
        var region = Snapshot((UiElement)retainedCell!);
        Assert.That(region.Background.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        if (positionSensitive)
        {
            Assert.That(region.Colour.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
            Assert.That(region.Colour.Source.InheritedFrom, Is.Not.Null);
        }
        else
            Assert.That(region.Colour.Source.Origin, Is.EqualTo(StyleOrigin.Author));

        _ = new StyleResolver().Update(root, 600, 320);
        Assert.That(grid.TryGetTestingCell(targetRow, 0, out Control? afterFullResolve, out long afterFullResolveIdentity), Is.True);
        Assert.That(afterFullResolve, Is.SameAs(cell));
        Assert.That(afterFullResolveIdentity, Is.EqualTo(rowIdentity));
        Assert.That(Snapshot((UiElement)afterFullResolve!), Is.EqualTo(region),
            "retained result differs from a forced full resolve");
    }

    private static (EffectiveStyle<RgbaColor> Colour, EffectiveStyle<FontWeight> Weight,
        EffectiveStyle<RgbaColor?> Background) Snapshot(UiElement element)
    {
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour), Is.True);
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight), Is.True);
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background), Is.True);
        return (colour, weight, background);
    }

    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize,
        double availableWidth, FontWeight weight = default, TextSpacing spacing = default)
    {
        double advance = fontSize * 0.55;
        PreparedGlyph[] glyphs = text.Select((character, index) => new PreparedGlyph(character, advance,
            0, 0, 0, SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize,
        bool wrap, FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }
}
