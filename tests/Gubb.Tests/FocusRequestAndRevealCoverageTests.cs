using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class FocusRequestAndRevealCoverageTests
{
    [Test]
    public void Composite_listbox_focus_request_targets_an_owned_row()
    {
        var root = new UiRoot();
        var list = new ListBox();
        var first = new ListItem("First target");
        var selected = new ListItem("Selected target");
        list.AddItem(first);
        list.AddItem(selected);
        list.SelectedItem = selected;
        root.Add(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 280));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryRequestFocus((UiElement)list, static () => true), Is.True);
        Assert.That(coordinator.HasTypeAheadFocus, Is.True);
        Assert.That(list.SelectedItem, Is.SameAs(selected));
    }

    [Test]
    public void Composite_focus_request_stops_when_host_authority_is_revoked()
    {
        var root = new UiRoot();
        int sourceClicks = 0;
        var source = new Button("Current focus");
        source.Click += (_, _) => sourceClicks++;
        UiElement column = FlexColumn(260, 280);
        var list = new ListBox();
        list.AddItem(new ListItem("Requested item"));
        column.Add(source);
        column.Add(list);
        root.Add(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 280));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(source), Is.True);
        int authorityChecks = 0;

        bool accepted = coordinator.TryRequestFocus((UiElement)list, () => ++authorityChecks == 1);
        Assert.That(accepted, Is.False);
        Assert.That(authorityChecks, Is.GreaterThanOrEqualTo(2));
        Assert.That(coordinator.HasTypeAheadFocus, Is.False);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(sourceClicks, Is.EqualTo(1));
    }

    [Test]
    public void Composite_focus_request_rejects_disabled_detached_and_foreign_owners()
    {
        var root = new UiRoot();
        var disabled = new ListBox { IsEnabled = false };
        root.Add(disabled);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 280));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryRequestFocus((UiElement)disabled, static () => true), Is.False);
        Assert.That(coordinator.TryRequestFocus((UiElement)new ListBox(), static () => true), Is.False);

        var foreignRoot = new UiRoot();
        var foreign = new ListBox();
        foreignRoot.Add(foreign);
        Assert.That(coordinator.TryRequestFocus((UiElement)foreign, static () => true), Is.False);
        Assert.That(coordinator.HasTypeAheadFocus, Is.False);
    }

    [Test]
    public void Ordinary_focus_request_accepts_reconciliation_that_retires_hidden_textbox_focus()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor("old");
        var target = BlockEditor();
        oldAncestor.Add(oldEditor);
        column.Add(oldAncestor);
        column.Add(target);
        root.Add(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        oldAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        Assert.That(coordinator.TryRequestFocus(target, static () => true), Is.True);
        coordinator.InputText("target");
        Assert.That(target.Text, Is.EqualTo("target"));
        Assert.That(oldEditor.Text, Is.EqualTo("old"));
    }

    [Test]
    public void Ordinary_focus_request_accepts_exact_selected_tab_header_repair_without_layout_update()
    {
        var root = new UiRoot();
        UiElement firstPage = Block(width: 260, height: 140);
        var oldEditor = BlockEditor("old");
        firstPage.Add(oldEditor);
        UiElement secondPage = Block(width: 260, height: 140);
        var target = BlockEditor();
        secondPage.Add(target);
        var tabs = new TabView([("A", firstPage), ("B", secondPage)]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.Add(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        tabs.SelectedIndex = 1;

        Assert.That(coordinator.TryRequestFocus(target, static () => true), Is.True);
        coordinator.InputText("target");
        Assert.That(target.Text, Is.EqualTo("target"));
        Assert.That(oldEditor.Text, Is.EqualTo("old"));
    }

    [Test]
    public void Ordinary_focus_request_does_not_use_hidden_focus_retirement_to_admit_hidden_target()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor();
        var hiddenTarget = BlockEditor();
        oldAncestor.Add(oldEditor);
        column.Add(oldAncestor);
        column.Add(hiddenTarget);
        root.Add(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        Assert.That(coordinator.TryRequestFocus(hiddenTarget, static () => true), Is.False);
        Assert.That(coordinator.HasTextBoxFocus, Is.False);
    }

    [Test]
    public void Ordinary_focus_request_does_not_use_hidden_focus_retirement_after_host_authority_is_revoked()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor();
        var target = BlockEditor();
        oldAncestor.Add(oldEditor);
        column.Add(oldAncestor);
        column.Add(target);
        root.Add(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);
        oldAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        int authorityChecks = 0;
        Assert.That(coordinator.TryRequestFocus(target, () => ++authorityChecks == 1), Is.False);
        Assert.That(authorityChecks, Is.GreaterThanOrEqualTo(2));
        Assert.That(coordinator.HasTextBoxFocus, Is.False);
    }

    [Test]
    public void Ordinary_focus_request_preserves_newer_focus_set_by_host_authority_callback()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor("old");
        var requested = BlockEditor();
        var replacement = BlockEditor();
        oldAncestor.Add(oldEditor);
        column.Add(oldAncestor);
        column.Add(requested);
        column.Add(replacement);
        root.Add(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);
        oldAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        bool accepted = coordinator.TryRequestFocus(requested, () =>
        {
            Assert.That(coordinator.SetKeyboardTarget(replacement), Is.True);
            return true;
        });

        Assert.That(accepted, Is.False);
        coordinator.InputText("replacement");
        Assert.That(replacement.Text, Is.EqualTo("replacement"));
        Assert.That(requested.Text, Is.Empty);
    }

    [Test]
    public void Tab_focus_reveals_target_through_inner_then_outer_auto_pane()
    {
        var root = new UiRoot();
        UiElement page = Block(width: 260);
        UiElement sourceRow = Block(width: 260, height: 30);
        sourceRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        sourceRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        var source = new Button("Start");
        source.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        source.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        sourceRow.Add(source);
        page.Add(sourceRow);

        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement outerContent = Block();
        outerContent.Add(Block(height: 100));

        UiElement inner = Block(height: 50);
        inner.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement innerContent = Block();
        innerContent.Add(Block(height: 120));
        var target = new TextBox();
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        target.IsTabStop = true;
        innerContent.Add(target);
        inner.Add(innerContent);
        outerContent.Add(inner);
        outer.Add(outerContent);
        page.Add(outer);
        root.Add(page);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 260, 200);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(source), Is.True);

        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.HasTextBoxFocus, Is.True);
        Assert.That(inner.ScrollOffsetY, Is.GreaterThan(0));
        Assert.That(outer.ScrollOffsetY, Is.GreaterThan(0));
        Assert.That(root.TryGetDisplayBounds(target, out LayoutBox targetBounds), Is.True);
        Assert.That(root.TryGetDisplayBounds(inner, out LayoutBox innerBounds), Is.True);
        Assert.That(root.TryGetDisplayBounds(outer, out LayoutBox outerBounds), Is.True);
        Assert.That(targetBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(innerBounds.ContentBox.Y));
        Assert.That(targetBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(innerBounds.ContentBox.Bottom));
        Assert.That(targetBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(outerBounds.ContentBox.Y));
        Assert.That(targetBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(outerBounds.ContentBox.Bottom));
    }

    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    private static UiElement FlexColumn(double width, double height)
    {
        UiElement column = Block(width, height);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        return column;
    }

    private static TextBox BlockEditor(string text = "")
    {
        var editor = new TextBox { Text = text };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return editor;
    }

    private static TextContentMetrics MeasureText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = FontWeight.Normal, object? fontFamilyRequestIdentity = null)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }
}
