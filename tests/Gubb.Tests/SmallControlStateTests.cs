using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class SmallControlStateTests
{
    [Test]
    public void ToggleButtonPublishesOnlyEffectiveAssignmentsAndCanBeSetWhileDisabled()
    {
        var toggle = new ToggleButton("Mode");
        var changes = new List<bool>();
        toggle.CheckedChanged += (_, args) =>
        {
            Assert.That(toggle.IsChecked, Is.EqualTo(args.IsChecked));
            changes.Add(args.IsChecked);
        };
        toggle.IsEnabled = false;

        toggle.IsChecked = false;
        toggle.IsChecked = true;
        toggle.IsChecked = true;
        toggle.IsChecked = false;

        Assert.That(toggle.IsEnabled, Is.False);
        Assert.That(toggle.IsChecked, Is.False);
        Assert.That(changes, Is.EqualTo([true, false]));
    }

    [Test]
    public void ToggleButtonReentrantChangeKeepsNewestCheckedStateAndEventSnapshots()
    {
        var toggle = new ToggleButton();
        var changes = new List<bool>();
        toggle.CheckedChanged += (_, args) =>
        {
            changes.Add(args.IsChecked);
            if (args.IsChecked) toggle.IsChecked = false;
        };

        toggle.IsChecked = true;

        Assert.That(toggle.IsChecked, Is.False);
        Assert.That(changes, Is.EqualTo([true, false]));
    }

    [Test]
    public void RadioGroupsSelectIndependentlyAndPublishOldNewMembersOnce()
    {
        var root = new UiRoot();
        using var firstGroup = new RadioButtonGroup(root);
        using var secondGroup = new RadioButtonGroup(root);
        var firstA = new RadioButton(firstGroup);
        var firstB = new RadioButton(firstGroup);
        var second = new RadioButton(secondGroup);
        root.AddChild(firstA); root.AddChild(firstB); root.AddChild(second);
        var changes = new List<(RadioButton? Old, RadioButton? New)>();
        firstGroup.SelectionChanged += (_, args) => changes.Add((args.OldButton, args.NewButton));

        firstGroup.SelectedButton = firstA;
        firstGroup.SelectedButton = firstA;
        secondGroup.SelectedButton = second;
        firstGroup.SelectedButton = firstB;

        Assert.That(firstA.IsChecked, Is.False);
        Assert.That(firstB.IsChecked, Is.True);
        Assert.That(second.IsChecked, Is.True);
        Assert.That(changes, Is.EqualTo(new (RadioButton? Old, RadioButton? New)[] { (null, firstA), (firstA, firstB) }));
    }

    [Test]
    public void DisabledRadioCannotBeSelectedFromInputButRemainsProgrammaticallySelectable()
    {
        var root = new UiRoot();
        using var group = new RadioButtonGroup(root);
        var enabled = new RadioButton(group);
        var disabled = new RadioButton(group) { IsEnabled = false };
        root.AddChild(enabled); root.AddChild(disabled);
        group.SelectedButton = enabled;

        disabled.SelectFromInput();
        Assert.That(group.SelectedButton, Is.SameAs(enabled));
        group.SelectedButton = disabled;

        Assert.That(disabled.IsChecked, Is.True);
        Assert.That(group.SelectedButton, Is.SameAs(disabled));
    }

    [Test]
    public void DisposingSelectedRadioClearsGroupSelectionAndNotifiesOnce()
    {
        var root = new UiRoot();
        using var group = new RadioButtonGroup(root);
        var button = new RadioButton(group);
        root.AddChild(button);
        var changes = new List<(RadioButton? Old, RadioButton? New)>();
        group.SelectionChanged += (_, args) => changes.Add((args.OldButton, args.NewButton));
        group.SelectedButton = button;

        button.Dispose();

        Assert.That(group.SelectedButton, Is.Null);
        Assert.That(changes, Is.EqualTo(new (RadioButton? Old, RadioButton? New)[] { (null, button), (button, null) }));
    }

    [Test]
    public void ExpanderCollapseRetainsContentAndUpdatesHeaderBeforeEvent()
    {
        var expander = new Expander("Details");
        var content = new Label { Text = "retained" };
        expander.Content.AddChild(content);
        var body = (UiElement)expander.InternalChildren[1];
        ExpanderExpandedChangedEventArgs? change = null;
        expander.ExpandedChanged += (_, args) =>
        {
            Assert.That(expander.IsExpanded, Is.EqualTo(args.NewValue));
            Assert.That(expander.HeaderButton.Caption, Is.EqualTo("Details"));
            AssertExpanderMarker(expander, expanded: false);
            Assert.That(body.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display), Is.True);
            Assert.That(display, Is.EqualTo(LayoutDisplay.None));
            change = args;
        };

        expander.IsExpanded = false;

        Assert.That(change!.OldValue, Is.True);
        Assert.That(change.NewValue, Is.False);
        Assert.That(content.Parent, Is.SameAs(expander.Content));
        Assert.That(content.Text, Is.EqualTo("retained"));
    }

    [Test]
    public void ExpanderNoOpAndCaptionUpdatesDoNotRaiseExpansionEvent()
    {
        var expander = new Expander("Section");
        int changes = 0;
        expander.ExpandedChanged += (_, _) => changes++;

        expander.IsExpanded = true;
        expander.Caption = "Section";
        expander.Caption = "Renamed";

        Assert.That(changes, Is.Zero);
        Assert.That(expander.HeaderButton.Caption, Is.EqualTo("Renamed"));
        AssertExpanderMarker(expander, expanded: true);
    }

    [Test]
    public void ExpanderReentrantExpansionLeavesHeaderAndBodyAtNewestState()
    {
        var expander = new Expander("Nested");
        var changes = new List<(bool Old, bool New)>();
        expander.ExpandedChanged += (_, args) =>
        {
            changes.Add((args.OldValue, args.NewValue));
            if (!args.NewValue) expander.IsExpanded = true;
        };

        expander.IsExpanded = false;

        Assert.That(expander.IsExpanded, Is.True);
        Assert.That(expander.HeaderButton.Caption, Is.EqualTo("Nested"));
        AssertExpanderMarker(expander, expanded: true);
        Assert.That(changes, Is.EqualTo([(true, false), (false, true)]));
    }

    private static void AssertExpanderMarker(Expander expander, bool expanded)
    {
        var header = expander.InternalChildren[0];
        var marker = (UiElement)header.InternalChildren[1];
        Assert.That(marker.HasClass(expanded ? "expander-marker-expanded" : "expander-marker-collapsed"), Is.True);
        Assert.That(marker.HasClass(expanded ? "expander-marker-collapsed" : "expander-marker-expanded"), Is.False);
        Assert.That(marker, Is.Not.InstanceOf<Control>());
    }

    [Test]
    public void SliderRangeClampPublishesCommittedValueOnceAndRejectsReversedRangeAtomically()
    {
        var slider = new Slider { Value = 75 };
        var changes = new List<int>();
        slider.ValueChanged += (_, args) =>
        {
            Assert.That(slider.Minimum, Is.EqualTo(10));
            Assert.That(slider.Maximum, Is.EqualTo(50));
            Assert.That(slider.Value, Is.EqualTo(args.Value));
            changes.Add(args.Value);
        };
        slider.SetRange(10, 50);

        Assert.That(slider.Value, Is.EqualTo(50));
        Assert.That(changes, Is.EqualTo([50]));
        Assert.That(() => slider.SetRange(51, 50), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(slider.Minimum, Is.EqualTo(10));
        Assert.That(slider.Maximum, Is.EqualTo(50));
        Assert.That(changes, Has.Count.EqualTo(1));
    }

    [Test]
    public void ProgressBarClampsAssignmentsToItsDocumentedRange()
    {
        var progress = new ProgressBar { Value = -50 };
        Assert.That(progress.Value, Is.Zero);
        progress.Value = 25;
        Assert.That(progress.Value, Is.EqualTo(25));
        progress.Value = 150;

        Assert.That(progress.Value, Is.EqualTo(100));
    }

    [Test]
    public void DomainUpDownSetItemsCommitsDuplicateIndexAndEventSnapshotTogether()
    {
        var domain = new DomainUpDown(["same", "same", "old"], 2);
        IReadOnlyList<string> previous = domain.Items;
        DomainUpDownSelectionChangedEventArgs? change = null;
        domain.SelectionChanged += (_, args) =>
        {
            Assert.That(domain.Items, Is.EqualTo(["same", "new", "new"]));
            Assert.That(domain.SelectedIndex, Is.EqualTo(2));
            Assert.That(domain.SelectedItem, Is.EqualTo("new"));
            change = args;
        };

        domain.SetItems(["same", "new", "new"], 2);

        Assert.That(previous, Is.EqualTo(["same", "same", "old"]));
        Assert.That(change!.OldIndex, Is.EqualTo(2));
        Assert.That(change.OldItem, Is.EqualTo("old"));
        Assert.That(change.NewIndex, Is.EqualTo(2));
        Assert.That(change.NewItem, Is.EqualTo("new"));
    }

    [Test]
    public void DomainUpDownCollectionOnlyReplacementIsSilentAndInvalidInputKeepsSnapshot()
    {
        var domain = new DomainUpDown(["duplicate", "duplicate"], 0);
        IReadOnlyList<string> previous = domain.Items;
        int changes = 0;
        domain.SelectionChanged += (_, _) => changes++;

        domain.SetItems(["duplicate", "duplicate", "extra"], 0);
        IReadOnlyList<string> replaced = domain.Items;
        Assert.That(() => domain.SetItems(["valid", null!], 0), Throws.TypeOf<ArgumentException>());
        Assert.That(() => domain.SetItems(["valid"], 1), Throws.TypeOf<ArgumentOutOfRangeException>());

        Assert.That(domain.Items, Is.SameAs(replaced));
        Assert.That(previous, Is.EqualTo(["duplicate", "duplicate"]));
        Assert.That(domain.SelectedIndex, Is.Zero);
        Assert.That(domain.SelectedItem, Is.EqualTo("duplicate"));
        Assert.That(changes, Is.Zero);
    }
}
