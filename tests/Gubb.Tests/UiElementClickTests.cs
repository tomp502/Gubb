using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class UiElementClickTests
{
    private sealed class DirectActionElement : UiElement
    {
        public bool HasOwnAction
        {
            get => IsClickable;
            set => IsClickable = value;
        }

        public int OnClickCalls { get; private set; }
        public Action<long>? PressEnding { get; set; }

        internal override void OnInputPressEnding(long identity)
        {
            PressEnding?.Invoke(identity);
            base.OnInputPressEnding(identity);
        }

        protected override void OnClick(EventArgs args)
        {
            OnClickCalls++;
            base.OnClick(args);
        }
    }

    private sealed class ReleaseWithoutBaseElement : UiElement
    {
        internal override void ReleaseOwnedResources() { }

        public void RaiseClickForTest() => base.OnClick(EventArgs.Empty);
    }

    [Test]
    public void ClickSubscriptionAndStoredActionShareEligibilityWithoutLosingEitherChoice()
    {
        using var card = new DirectActionElement();
        int firstCalls = 0;
        int secondCalls = 0;
        EventHandler first = (_, _) => firstCalls++;
        EventHandler second = (_, _) => secondCalls++;

        Assert.That(card.IsClickable, Is.False);
        Assert.That(card.ResolvePressTarget(), Is.Null);

        card.Click += first;
        card.Click += second;
        Assert.That(card.IsClickable, Is.True);
        Assert.That(card.ResolvePressTarget(), Is.SameAs(card));

        card.Click -= first;
        card.ActivateInputPress(1, null);
        Assert.Multiple(() =>
        {
            Assert.That(firstCalls, Is.Zero);
            Assert.That(secondCalls, Is.EqualTo(1));
            Assert.That(card.OnClickCalls, Is.EqualTo(1));
        });

        card.HasOwnAction = true;
        card.HasOwnAction = false;
        Assert.That(card.IsClickable, Is.True, "A live subscriber keeps the action available while its stored choice is false.");
        card.Click -= second;
        Assert.That(card.IsClickable, Is.False, "Removing the final subscriber reveals the stored false choice.");

        card.Click += second;
        card.HasOwnAction = true;
        card.Click -= second;
        Assert.That(card.IsClickable, Is.True, "The stored true choice remains after the final subscriber is removed.");
    }

    [Test]
    public void TabStopLivesOnUiElementAndFixedControlsUseTheirOwnedEditor()
    {
        using var root = new UiRoot();
        using var element = new UiElement();
        using var combo = new ComboBox(["One"]);
        using var numeric = new NumericUpDown();
        using var split = new SplitButton();
        using var listBox = new ListBox();
        using var listView = new ListView([new ListViewColumn("Name", 100)]);
        using var tree = new TreeView();
        root.AddChild(combo);
        int editorStateChanges = 0;
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, fontFamily, fontSize, wrap, weight, fontFamilyRequestIdentity,
                includeBaseline, spacing) => new Gubb.Layout.TextContentMetrics(text.Length * fontSize * 0.55,
                text.Length * fontSize * 0.55, fontSize * 1.2),
            classifiedChanged: (node, kind) =>
            {
                if (ReferenceEquals(node, combo.Editor) && kind == UiChangeKind.State)
                    editorStateChanges++;
            });
        coordinator.Update(new LogicalBounds(0, 0, 180, 80));

        Assert.That(element.IsTabStop, Is.True);
        Assert.That(combo.IsTabStop, Is.True);
        Assert.That(numeric.IsTabStop, Is.True);
        Assert.That(split.IsTabStop, Is.True);
        Assert.That(listBox.IsTabStop, Is.True);
        Assert.That(listView.IsTabStop, Is.True);
        Assert.That(tree.IsTabStop, Is.True);

        ((UiElement)combo).IsTabStop = false;
        ((UiElement)numeric).IsTabStop = false;
        ((UiElement)split).IsTabStop = false;
        ((UiElement)listBox).IsTabStop = false;
        ((UiElement)listView).IsTabStop = false;
        ((UiElement)tree).IsTabStop = false;
        Assert.That(editorStateChanges, Is.EqualTo(1));
        combo.IsTabStop = false;
        Assert.That(editorStateChanges, Is.EqualTo(1), "A repeated fixed-owner preference is silent.");

        Assert.Multiple(() =>
        {
            Assert.That(combo.IsTabStop, Is.False);
            Assert.That(combo.Editor.IsTabStop, Is.False);
            Assert.That(numeric.IsTabStop, Is.False);
            Assert.That(numeric.Editor.IsTabStop, Is.False);
            Assert.That(split.IsTabStop, Is.False);
            Assert.That(split.PrimaryButton.IsTabStop, Is.False);
            Assert.That(listBox.IsTabStop, Is.False);
            Assert.That(listView.IsTabStop, Is.False);
            Assert.That(tree.IsTabStop, Is.False);
        });

        combo.IsTabStop = true;
        Assert.That(editorStateChanges, Is.EqualTo(2));
        numeric.IsTabStop = true;
        split.IsTabStop = true;
        listBox.IsTabStop = true;
        listView.IsTabStop = true;
        tree.IsTabStop = true;

        Assert.Multiple(() =>
        {
            Assert.That(combo.Editor.IsTabStop, Is.True);
            Assert.That(numeric.Editor.IsTabStop, Is.True);
            Assert.That(split.PrimaryButton.IsTabStop, Is.True);
            Assert.That(listBox.IsTabStop, Is.True);
            Assert.That(listView.IsTabStop, Is.True);
            Assert.That(tree.IsTabStop, Is.True);
        });
    }

    [Test]
    public void LosingClickabilityRetiresOnlyThePressThatWasActiveBeforeReenrolment()
    {
        using var card = new DirectActionElement();
        EventHandler handler = (_, _) => { };
        card.Click += handler;
        card.BeginInputPress(4);
        card.SetInputPressAppearance(true);
        card.PressEnding = identity =>
        {
            Assert.That(identity, Is.EqualTo(4));
            card.HasOwnAction = true;
            card.BeginInputPress(5);
            card.SetInputPressAppearance(true);
        };

        card.Click -= handler;

        Assert.Multiple(() =>
        {
            Assert.That(card.IsInputPressActive(5), Is.True);
            Assert.That(card.IsInputPressPressed, Is.True, "Retiring the old press must not clear its successor's pressed state.");
            Assert.That(card.IsClickable, Is.True);
        });
    }

    [Test]
    public void ButtonAndChoiceKeepTheirInputOwnerAndPublishInheritedClickOnce()
    {
        using var button = new Button("Save");
        using var checkBox = new CheckBox();
        int buttonCalls = 0;
        int checkBoxCalls = 0;
        EventHandler removedChoiceListener = (_, _) => { };
        button.Click += (_, _) => buttonCalls++;
        checkBox.Click += removedChoiceListener;
        checkBox.BeginInputPress(9);
        checkBox.Click -= removedChoiceListener;
        Assert.That(checkBox.IsInputPressActive(9), Is.True,
            "Removing the final subscriber cannot retire the intrinsic choice press.");
        checkBox.Click += (_, _) => checkBoxCalls++;

        Assert.That(button.IsClickable, Is.True);
        Assert.That(button.ResolvePressTarget(), Is.SameAs(button));
        Assert.That(checkBox.ResolvePressTarget(), Is.SameAs(checkBox));

        button.DispatchClick();
        checkBox.ActivateInputPress(9, null);

        Assert.Multiple(() =>
        {
            Assert.That(buttonCalls, Is.EqualTo(1));
            Assert.That(checkBoxCalls, Is.EqualTo(1));
            Assert.That(checkBox.IsChecked, Is.True);
            Assert.That(checkBox.IsInputPressActive(9), Is.True, "Removing a subscriber cannot retire an intrinsic choice press.");
        });
    }

    [Test]
    public void LinkLabelAndSplitButtonPublishThroughTheirExistingOwnersOnly()
    {
        using var link = new LinkLabel("Help");
        using var split = new SplitButton();
        int linkCalls = 0;
        int splitCalls = 0;
        link.Click += (_, _) => linkCalls++;
        split.Click += (_, _) => splitCalls++;

        link.DispatchClick();
        split.PrimaryButton.DispatchClick();
        split.ArrowButton.DispatchClick();

        Assert.Multiple(() =>
        {
            Assert.That(linkCalls, Is.EqualTo(1));
            Assert.That(splitCalls, Is.EqualTo(1), "Only the primary button forwards the inherited click.");
        });
    }

    [Test]
    public void ImageAndUnassociatedLabelCanOwnActionsWithoutMakingAnEditorAGenericPress()
    {
        using var image = new Image();
        using var label = new Label();
        using var associatedTarget = new Button("Open");
        using var associatedLabel = new Label { Target = associatedTarget };
        using var editor = new TextBox();
        EventHandler handler = (_, _) => { };
        image.Click += handler;
        label.Click += handler;
        associatedLabel.Click += handler;
        editor.Click += handler;

        Assert.Multiple(() =>
        {
            Assert.That(image.ResolvePressTarget(), Is.SameAs(image));
            Assert.That(label.ResolvePressTarget(), Is.SameAs(label));
            Assert.That(associatedLabel.IsPrimaryActionHitTarget, Is.True);
            Assert.That(associatedLabel.ResolvePressTarget(), Is.Null, "The associated label keeps its target route.");
            Assert.That(editor.IsClickable, Is.True, "The subscription is stored for the editor's later gesture-specific click path.");
            Assert.That(editor.ResolvePressTarget(), Is.Null, "A Click subscription does not turn TextBox into a generic press owner.");
        });
    }

    [Test]
    public void Clickable_artwork_does_not_activate_when_release_is_over_an_edit_button()
    {
        using var root = new UiRoot();
        var image = new Image();
        image.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        image.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        image.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        image.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        image.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        image.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        int imageClicks = 0;
        image.Click += (_, _) => imageClicks++;

        var edit = new Button("Edit");
        edit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        edit.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        edit.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(70));
        edit.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        edit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        edit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        edit.LocalStyle.Set(LayoutProperties.ZIndex, 1);
        int editClicks = 0;
        edit.Click += (_, _) => editClicks++;

        var label = new Label { Text = "Contact" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        label.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        label.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(50));
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        int labelClicks = 0;
        label.Click += (_, _) => labelClicks++;
        var labelEdit = new Button("Edit");
        labelEdit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        labelEdit.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        labelEdit.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(70));
        labelEdit.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(50));
        labelEdit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        labelEdit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        labelEdit.LocalStyle.Set(LayoutProperties.ZIndex, 1);
        int labelEditClicks = 0;
        labelEdit.Click += (_, _) => labelEditClicks++;

        root.AddChild(image);
        root.AddChild(edit);
        root.AddChild(label);
        root.AddChild(labelEdit);
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, fontFamily, fontSize, wrap, weight, identity, _, _) =>
                new TextContentMetrics(text.Length * fontSize * 0.55, text.Length * fontSize * 0.55, fontSize * 1.2));
        var viewport = new LogicalBounds(0, 0, 140, 100);
        coordinator.Update(viewport);

        Assert.That(coordinator.PointerPressed(30, 20), Is.True);
        coordinator.PointerReleased(80, 20);
        Assert.That((imageClicks, editClicks), Is.EqualTo((0, 0)),
            "Releasing over the overlapping Edit does not activate the image that owned the press.");

        Assert.That(coordinator.PointerPressed(30, 20), Is.True);
        coordinator.PointerReleased(30, 20);
        Assert.That((imageClicks, editClicks), Is.EqualTo((1, 0)),
            "The exposed part of the image still accepts a fresh click.");

        Assert.That(coordinator.PointerPressed(30, 60), Is.True);
        coordinator.PointerReleased(80, 60);
        Assert.That((labelClicks, labelEditClicks), Is.EqualTo((0, 0)),
            "Releasing over the overlapping Edit does not activate the label that owned the press.");

        Assert.That(coordinator.PointerPressed(30, 60), Is.True);
        coordinator.PointerReleased(30, 60);
        Assert.That((labelClicks, labelEditClicks), Is.EqualTo((1, 0)),
            "The exposed part of the label still accepts a fresh click.");
    }

    [Test]
    public void PassiveListBoxRejectsClickableContentAtAdmissionAndSubscription()
    {
        using var preEnabled = new DirectActionElement { HasOwnAction = true };
        using var firstList = new ListBox();
        firstList.SetItemTemplate(_ =>
        {
            var instance = new UiInstance();
            instance.AddChild(preEnabled);
            return instance;
        });
        Assert.Throws<NotSupportedException>(() => firstList.AddItem(new ListItem("wired")));

        using var lateEnabled = new DirectActionElement();
        using var secondList = new ListBox();
        secondList.SetItemTemplate(_ =>
        {
            var instance = new UiInstance();
            instance.AddChild(lateEnabled);
            return instance;
        });
        secondList.AddItem(new ListItem("passive"));

        Assert.Throws<NotSupportedException>(() => lateEnabled.HasOwnAction = true);
        Assert.Throws<NotSupportedException>(() => lateEnabled.Click += (_, _) => { });
        Assert.That(lateEnabled.IsClickable, Is.False, "The rejected handler was not retained.");
        Assert.That(lateEnabled.ResolvePressTarget(), Is.Null);
    }

    [Test]
    public void UiNodeClearsClickSubscribersWhenDerivedResourceHookOmitsBase()
    {
        var element = new ReleaseWithoutBaseElement();
        int clickCalls = 0;
        element.Click += (_, _) => clickCalls++;
        element.RaiseClickForTest();
        Assert.That(clickCalls, Is.EqualTo(1));

        element.Dispose();

        element.RaiseClickForTest();
        Assert.That(clickCalls, Is.EqualTo(1), "UiNode disposal clears the handler even when the derived resource hook skips base.");
    }
}
