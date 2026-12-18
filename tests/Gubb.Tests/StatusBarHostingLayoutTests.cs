using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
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
        var styleRoot = new UiRoot();
        styleRoot.AddChild(status);
        status.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(35));
        status.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(3));
        Label fixedLabel = status.InternalChildren.OfType<Label>().First();
        Label stretchLabel = status.InternalChildren.OfType<Label>().Last();

        status.SetHostingLayout(vertical: true, borderTop: false, borderBottom: true, borderLeft: false, borderRight: true);
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-bottom"));
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-right"));
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-left"));
        Assert.That(new StyleResolver().Update(styleRoot), Is.True);

        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Direction, out FlexDirection verticalDirection), Is.True);
        Assert.That(verticalDirection, Is.EqualTo(FlexDirection.Column));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength verticalWidth), Is.True);
        Assert.That(verticalWidth, Is.EqualTo(LayoutLength.Percentage(100)));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength verticalHeight), Is.True);
        Assert.That(verticalHeight, Is.EqualTo(LayoutLength.Auto));
        AssertResolvedBorder(status, LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(1));
        AssertResolvedBorder(status, LayoutProperties.BorderRightWidth, LayoutLength.Pixels(1));
        AssertResolvedBorder(status, LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(3));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength verticalBasis), Is.True);
        Assert.That(verticalBasis, Is.EqualTo(LayoutLength.Auto));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double verticalGrow), Is.True);
        Assert.That(verticalGrow, Is.EqualTo(0));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double verticalShrink), Is.True);
        Assert.That(verticalShrink, Is.EqualTo(0));

        status.SetHostingLayout(vertical: false, borderTop: true, borderBottom: false, borderLeft: true, borderRight: false);
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-top"));
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-left"));
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-bottom"));
        Assert.That(new StyleResolver().Update(styleRoot), Is.True);

        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Direction, out FlexDirection horizontalDirection), Is.True);
        Assert.That(horizontalDirection, Is.EqualTo(FlexDirection.Row));
        Assert.That(status.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength horizontalHeight), Is.True);
        Assert.That(horizontalHeight, Is.EqualTo(LayoutLength.Percentage(100)));
        AssertResolvedBorder(status, LayoutProperties.BorderTopWidth, LayoutLength.Pixels(1));
        AssertResolvedBorder(status, LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(3));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength horizontalBasis), Is.True);
        Assert.That(horizontalBasis, Is.EqualTo(LayoutLength.Pixels(0)));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double horizontalGrow), Is.True);
        Assert.That(horizontalGrow, Is.EqualTo(1));
        Assert.That(stretchLabel.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double horizontalShrink), Is.True);
        Assert.That(horizontalShrink, Is.EqualTo(1));
        Assert.That(fixedLabel.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength fixedBasis), Is.True);
        Assert.That(fixedBasis, Is.EqualTo(LayoutLength.Pixels(40)));

        status.RestoreHostStyle();
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-top"));
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-left"));
        Assert.That(new StyleResolver().Update(styleRoot), Is.True);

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
        Assert.That(styleRoot.RemoveChild(status), Is.True);
    }

    [Test]
    public void HostingLayoutChangesOnlyTheEdgeClassesItAdded()
    {
        using var status = new StatusBar([new StatusBarPanel("Ready")]);
        var root = new UiRoot();
        root.AddChild(status);
        status.AddClass("gubb-status-bar-border-top");
        status.AddClass("app-before-hosting");
        status.AddClass("app-removed-while-hosted");

        status.SetHostingLayout(vertical: false, borderTop: false, borderBottom: true, borderLeft: false, borderRight: false);
        status.AddClass("app-added-while-hosted");
        status.RemoveClass("app-removed-while-hosted");

        status.SetHostingLayout(vertical: false, borderTop: true, borderBottom: false, borderLeft: false, borderRight: false);
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-top"),
            "A class that was already present belongs to the application, even when it matches a host class.");
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-bottom"),
            "Changing edge removes the old host contribution.");
        Assert.That(status.Classes, Does.Contain("app-before-hosting"));
        Assert.That(status.Classes, Does.Contain("app-added-while-hosted"));
        Assert.That(status.Classes, Does.Not.Contain("app-removed-while-hosted"),
            "Restoring the host layout does not restore an obsolete class snapshot.");

        status.RestoreHostStyle();
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-top"));
        Assert.That(status.Classes, Does.Contain("app-added-while-hosted"));
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-bottom"));
        Assert.That(root.RemoveChild(status), Is.True);

        root.AddChild(status);
        status.SetHostingLayout(vertical: true, borderTop: false, borderBottom: false, borderLeft: true, borderRight: false);
        status.RestoreHostStyle();
        Assert.That(status.Classes, Does.Contain("gubb-status-bar-border-top"),
            "Reusing the detached bar preserves application classes across another host placement.");
        Assert.That(status.Classes, Does.Not.Contain("gubb-status-bar-border-left"));
        Assert.That(status.Classes, Does.Contain("app-added-while-hosted"));
        Assert.That(root.RemoveChild(status), Is.True);
    }

    private static void AssertResolvedBorder(StatusBar status, StyleProperty<LayoutLength> property,
        LayoutLength expected)
    {
        Assert.That(status.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(expected));
        if (expected == LayoutLength.Pixels(1))
            Assert.That(effective.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
    }

}
