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
        var initialColour = new RgbColor(24, 48, 72);
        var changedColour = new RgbColor(72, 48, 24);
        root.LocalStyle.Set(StyleProperties.Color, initialColour);
        root.Add(grid);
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

    private static void RetainedRowMatchesFullResolve(bool positionSensitive)
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 20).Select(index => (IReadOnlyList<string>)[$"row {index}"]));
        root.Add(grid);
        string selector = positionSensitive ? "div > div:nth-child(5) input" : "input";
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(selector,
                new StyleDeclaration<RgbColor>(StyleProperties.Color,
                    StyleValue<RgbColor>.From(new RgbColor(24, 48, 72))),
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

    private static (EffectiveStyle<RgbColor> Colour, EffectiveStyle<FontWeight> Weight,
        EffectiveStyle<RgbaColor?> Background) Snapshot(UiElement element)
    {
        Assert.That(element.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour), Is.True);
        Assert.That(element.TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight), Is.True);
        Assert.That(element.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background), Is.True);
        return (colour, weight, background);
    }

    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize,
        double availableWidth, FontWeight weight = FontWeight.Normal)
    {
        double advance = fontSize * 0.55;
        PreparedGlyph[] glyphs = text.Select((character, index) => new PreparedGlyph(character, advance,
            0, 0, 0, SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize,
        bool wrap, FontWeight weight = FontWeight.Normal, object? fontFamilyRequestIdentity = null)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }
}
