using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class StatusBarHostingLayoutTests
{
    [Test]
    public void HostingLayoutSwitchesAxesAndRestoresApplicationStyles()
    {
        var fixedPanel = new StatusBarPanel("Fixed", 40);
        var stretchPanel = new StatusBarPanel("Stretch");
        using var status = new StatusBar([fixedPanel, stretchPanel]);
        status.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(35));
        status.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(3));
        Label fixedLabel = status.InternalChildren.OfType<Label>().First();
        Label stretchLabel = status.InternalChildren.OfType<Label>().Last();

        status.SetHostingLayout(vertical: true, borderTop: false, borderBottom: true, borderLeft: false, borderRight: true);

        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Direction, out FlexDirection verticalDirection), Is.True);
        Assert.That(verticalDirection, Is.EqualTo(FlexDirection.Column));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength verticalWidth), Is.True);
        Assert.That(verticalWidth, Is.EqualTo(LayoutLength.Percentage(100)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength verticalHeight), Is.True);
        Assert.That(verticalHeight, Is.EqualTo(LayoutLength.Auto));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.BorderBottomWidth, out LayoutLength bottom), Is.True);
        Assert.That(bottom, Is.EqualTo(LayoutLength.Pixels(1)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.BorderRightWidth, out LayoutLength right), Is.True);
        Assert.That(right, Is.EqualTo(LayoutLength.Pixels(1)));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength verticalBasis), Is.True);
        Assert.That(verticalBasis, Is.EqualTo(LayoutLength.Auto));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double verticalGrow), Is.True);
        Assert.That(verticalGrow, Is.EqualTo(0));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double verticalShrink), Is.True);
        Assert.That(verticalShrink, Is.EqualTo(0));

        status.SetHostingLayout(vertical: false, borderTop: true, borderBottom: false, borderLeft: true, borderRight: false);

        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Direction, out FlexDirection horizontalDirection), Is.True);
        Assert.That(horizontalDirection, Is.EqualTo(FlexDirection.Row));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength horizontalHeight), Is.True);
        Assert.That(horizontalHeight, Is.EqualTo(LayoutLength.Percentage(100)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.BorderTopWidth, out LayoutLength top), Is.True);
        Assert.That(top, Is.EqualTo(LayoutLength.Pixels(1)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.BorderLeftWidth, out LayoutLength left), Is.True);
        Assert.That(left, Is.EqualTo(LayoutLength.Pixels(1)));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength horizontalBasis), Is.True);
        Assert.That(horizontalBasis, Is.EqualTo(LayoutLength.Pixels(0)));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double horizontalGrow), Is.True);
        Assert.That(horizontalGrow, Is.EqualTo(1));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double horizontalShrink), Is.True);
        Assert.That(horizontalShrink, Is.EqualTo(1));
        Assert.That(fixedLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength fixedBasis), Is.True);
        Assert.That(fixedBasis, Is.EqualTo(LayoutLength.Pixels(40)));

        status.RestoreHostStyle();

        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength restoredWidth), Is.True);
        Assert.That(restoredWidth, Is.EqualTo(LayoutLength.Pixels(320)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength restoredHeight), Is.True);
        Assert.That(restoredHeight, Is.EqualTo(LayoutLength.Pixels(35)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.BorderLeftWidth, out LayoutLength restoredLeft), Is.True);
        Assert.That(restoredLeft, Is.EqualTo(LayoutLength.Pixels(3)));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double restoredGrow), Is.True);
        Assert.That(restoredGrow, Is.EqualTo(1));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength restoredBasis), Is.True);
        Assert.That(restoredBasis, Is.EqualTo(LayoutLength.Pixels(0)));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double restoredShrink), Is.True);
        Assert.That(restoredShrink, Is.EqualTo(1));
    }
}
