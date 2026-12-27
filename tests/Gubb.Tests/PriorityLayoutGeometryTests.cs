using Gubb.Drawing;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PriorityLayoutGeometryTests
{
    [Test]
    public void ViewportRuleSwitchesDisplayAtInclusiveThresholdAndClearsStaleGeometry()
    {
        var root = new UiRoot();
        var target = new UiElement();
        target.AddClass("target");
        root.AddChild(target);
        root.SetStyleSheets([
            new StyleSheet([
                new StyleRule(".target", new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display, StyleValue<LayoutDisplay>.From(LayoutDisplay.None))),
                StyleRule.ForViewport(".target", [new ViewportRange(minWidth: 100)],
                    new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display, StyleValue<LayoutDisplay>.From(LayoutDisplay.Block))),
                new StyleRule(".target", new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(40))),
                    new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(20))))
            ])
        ]);
        var resolver = new StyleResolver();

        Assert.That(resolver.Update(root, 99, 80), Is.True);
        Assert.That(resolver.GetEffective(target, LayoutProperties.Display), Is.EqualTo(LayoutDisplay.None));
        var hidden = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 99, 80));
        Assert.That(hidden.TryGetBounds(target, out _), Is.False);

        Assert.That(resolver.Update(root, 100, 80), Is.True);
        Assert.That(resolver.GetEffective(target, LayoutProperties.Display), Is.EqualTo(LayoutDisplay.Block));
        var shown = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 80));
        Assert.That(shown.TryGetBounds(target, out var shownBox), Is.True);
        Assert.That(shownBox.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 40, 20)));

        Assert.That(resolver.Update(root, 99, 80), Is.True);
        var hiddenAgain = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 99, 80));
        Assert.That(hiddenAgain.TryGetBounds(target, out _), Is.False);
    }

    [Test]
    public void DefiniteFlexRowAllocatesRemainingWidthToGrowingItem()
    {
        var root = new UiRoot();
        var container = new UiElement();
        container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        container.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        container.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        container.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var growing = new UiElement();
        growing.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        growing.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        growing.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        growing.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        var fixedItem = new UiElement();
        fixedItem.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixedItem.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        container.AddChild(growing);
        container.AddChild(fixedItem);
        root.AddChild(container);

        new StyleResolver().Update(root);
        InlineTextPreparer measureEmptyInline = (_, _, fontSize, width, _, _, _, _) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        var layout = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 200, 40), null, measureEmptyInline);

        Assert.That(layout.TryGetBounds(growing, out var growingBox), Is.True);
        Assert.That(growingBox.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 140, 40)));
        Assert.That(layout.TryGetBounds(fixedItem, out var fixedBox), Is.True);
        Assert.That(fixedBox.BorderBox, Is.EqualTo(new LogicalBounds(140, 0, 60, 40)));
    }
}
