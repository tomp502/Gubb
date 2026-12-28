using Gubb.Layout;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TableColumnAndRowSpanCoverageTests
{
    [Test]
    public void Fitting_label_text_before_first_table_column_background_keeps_table_validation()
    {
        var root = new UiRoot();
        UiElement table = Table(200);
        root.AddChild(table);

        UiElement group = Role(LayoutDisplay.TableColumnGroup);
        UiElement column = Role(LayoutDisplay.TableColumn);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        group.AddChild(column);
        table.AddChild(group);

        UiElement row = Role(LayoutDisplay.TableRow);
        row.AddChild(Cell(10));
        table.AddChild(row);

        var label = new Label { Text = "short" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(label);

        PlainTextPreparer prepareText = (text, _, fontSize, width, _, _) =>
            new PreparedTextLayout(fontSize, width, 14,
                [new PreparedTextLine(10, [new PreparedGlyph(1, 4, 0, 0, 0)], 14)]);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText);
        var viewport = new LogicalBounds(0, 0, 240, 80);
        coordinator.Update(viewport);

        label.Text = "fits";
        column.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(40, 80, 120, 255));
        NotSupportedException error = Assert.Catch<NotSupportedException>(() => coordinator.Update(viewport))!;

        Assert.That(error.Message, Does.Contain("background-color"));
        Assert.That(error.Message, Does.Contain("Table structures do not support backgrounds"));
    }

    [Test]
    public void Fixed_table_grows_explicit_column_tracks_by_their_hint_ratio_and_publishes_group_extents()
    {
        var root = new UiRoot();
        UiElement table = Table(200);
        root.AddChild(table);

        UiElement group = Role(LayoutDisplay.TableColumnGroup);
        UiElement firstColumn = Role(LayoutDisplay.TableColumn);
        firstColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        UiElement secondColumn = Role(LayoutDisplay.TableColumn);
        secondColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
        group.AddChild(firstColumn);
        group.AddChild(secondColumn);
        table.AddChild(group);

        UiElement firstCell = Cell(10);
        UiElement secondCell = Cell(10);
        UiElement row = Role(LayoutDisplay.TableRow);
        row.AddChild(firstCell);
        row.AddChild(secondCell);
        table.AddChild(row);

        BlockLayoutResult result = Layout(root, 200, 100);

        Assert.That(Box(result, firstColumn).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 60, 10)));
        Assert.That(Box(result, secondColumn).BorderBox, Is.EqualTo(new LogicalBounds(60, 0, 140, 10)));
        Assert.That(Box(result, firstCell).BorderBox.Width, Is.EqualTo(60));
        Assert.That(Box(result, secondCell).BorderBox, Is.EqualTo(new LogicalBounds(60, 0, 140, 10)));
        Assert.That(Box(result, group).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 200, 10)));
    }

    [Test]
    public void Scrolled_table_column_keeps_logical_bounds_and_projects_displayed_bounds_through_table_clip()
    {
        var root = new UiRoot();
        var viewport = Role(LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        root.AddChild(viewport);

        UiElement content = Role(LayoutDisplay.Block);
        UiElement table = Table(100);
        content.AddChild(table);
        viewport.AddChild(content);
        UiElement column = Role(LayoutDisplay.TableColumn);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        UiElement group = Role(LayoutDisplay.TableColumnGroup);
        group.AddChild(column);
        table.AddChild(group);
        for (int index = 0; index < 2; index++)
        {
            UiElement row = Role(LayoutDisplay.TableRow);
            row.AddChild(Cell(20));
            table.AddChild(row);
        }

        BlockLayoutResult initial = Layout(root, 100, 30);
        Assert.That(initial.TryGetScrollState(viewport, out var initialScroll), Is.True);
        Assert.That(initialScroll.ExtentY, Is.EqualTo(40));
        initial.CommitScrollState();
        viewport.ScrollTo(10);

        BlockLayoutResult scrolled = Layout(root, 100, 30);

        Assert.That(Box(scrolled, column).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 40)));
        Assert.That(scrolled.TryGetDisplayBounds(column, out LayoutBox display), Is.True);
        Assert.That(display.BorderBox, Is.EqualTo(new LogicalBounds(0, -10, 100, 40)));
        Assert.That(scrolled.TryGetClip(column, out LogicalBounds clip), Is.True);
        Assert.That(clip, Is.EqualTo(new LogicalBounds(0, 0, 100, 30)));
    }

    [Test]
    public void Two_row_span_distributes_height_deficit_proportionally_to_existing_row_minima()
    {
        var root = new UiRoot();
        UiElement table = Table(120);
        root.AddChild(table);

        UiElement spanningCell = Cell(90);
        spanningCell.TableRowSpan = 2;
        UiElement firstRowCompanion = Cell(10);
        UiElement firstRow = Role(LayoutDisplay.TableRow);
        firstRow.AddChild(spanningCell);
        firstRow.AddChild(firstRowCompanion);

        UiElement secondRowCell = Cell(20);
        UiElement secondRow = Role(LayoutDisplay.TableRow);
        secondRow.AddChild(secondRowCell);
        table.AddChild(firstRow);
        table.AddChild(secondRow);

        BlockLayoutResult result = Layout(root, 120, 120);

        Assert.That(Box(result, firstRow).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(result, secondRow).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, spanningCell).BorderBox.Height, Is.EqualTo(90));
        Assert.That(Box(result, firstRowCompanion).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(result, secondRowCell).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, secondRow).BorderBox.Y, Is.EqualTo(30));
    }

    private static UiElement Table(double width)
    {
        var table = Role(LayoutDisplay.Table);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        table.LocalStyle.Set(LayoutProperties.TableLayout, TableLayoutMode.Fixed);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(0, 0));
        return table;
    }

    private static UiElement Role(LayoutDisplay display)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, display);
        if (display != LayoutDisplay.Table) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        return element;
    }

    private static UiElement Cell(double minimumHeight)
    {
        UiElement cell = Role(LayoutDisplay.TableCell);
        cell.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Top);
        cell.LocalStyle.Set(LayoutProperties.PaddingTop, minimumHeight);
        return cell;
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, double height)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, height));
    }

    private static LayoutBox Box(BlockLayoutResult result, UiElement element)
    {
        Assert.That(result.TryGetBounds(element, out LayoutBox box), Is.True);
        return box;
    }
}
