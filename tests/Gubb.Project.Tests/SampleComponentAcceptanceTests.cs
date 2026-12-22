using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class SampleComponentAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Test]
    public void Component_layout_html_form_keeps_populated_controls_inside_the_responsive_grid()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.ComponentLayoutForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        AssertPopulatedComponentForm(form);
    }

    [Test]
    public void Component_layout_csharp_form_uses_the_same_styles_and_live_controls()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.ComponentLayoutCSharpForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        AssertPopulatedComponentForm(form);
    }

    [Test]
    public void SearchField_consumer_hosts_two_independent_components_and_indicator_through_close()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.SearchFieldForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiRoot content = window.Content.Root;
            UiInstance root = content.Children.OfType<UiInstance>().Single();
            UiElement shipping = root.FindAll<UiElement>("shipping-search").Single();
            UiElement orders = root.FindAll<UiElement>("orders-search").Single();
            UiElement indicator = root.FindAll<UiElement>("indicator").Single();
            Label result = root.Find<Label>("result")!;
            Label indicatorState = root.Find<Label>("indicator-state")!;

            AssertPlaced(content, shipping);
            AssertPlaced(content, orders);
            AssertPlaced(content, indicator);

            Assert.That(ReadQuery(shipping), Is.EqualTo("Contoso delivery"));
            Assert.That(ReadQuery(orders), Is.EqualTo("Open orders"));
            Assert.That(indicatorState.Text, Is.EqualTo("Indicator is off"));

            WriteQuery(shipping, "ORD-42");
            WriteQuery(orders, "INV-7");
            Assert.That(ReadQuery(shipping), Is.EqualTo("ORD-42"));
            Assert.That(ReadQuery(orders), Is.EqualTo("INV-7"));

            DispatchComponentButton(shipping, "submit");
            Assert.That(result.Text, Is.EqualTo("Shipping search submitted."));
            DispatchComponentButton(orders, "submit");
            Assert.That(result.Text, Is.EqualTo("Order search submitted."));
            DispatchComponentButton(shipping, "previous");
            Assert.That(result.Text, Is.EqualTo("Previous shipping result"));
            DispatchComponentButton(orders, "previous");
            Assert.That(result.Text, Is.EqualTo("Previous order result"));
            DispatchComponentButton(shipping, "next");
            Assert.That(result.Text, Is.EqualTo("Next shipping result"));
            DispatchComponentButton(orders, "next");
            Assert.That(result.Text, Is.EqualTo("Next order result"));

            DispatchCustomActivation(indicator);
            Assert.That(indicatorState.Text, Is.EqualTo("Indicator is on"));
            DispatchCustomActivation(indicator);
            Assert.That(indicatorState.Text, Is.EqualTo("Indicator is off"));

            window.RequestClose();
            Assert.That(shipping.IsDisposed, Is.True);
            Assert.That(orders.IsDisposed, Is.True);
            Assert.That(indicator.IsDisposed, Is.True);
            Assert.That(result.IsDisposed, Is.True);
        });
    }

    [Test]
    public void SearchField_viewport_editor_opens_inside_its_panel_with_the_save_button_visible()
    {
        Assembly assembly = Assembly.Load("Gubb.SearchField.Consumer");
        Type formType = assembly.GetType("Gubb.SearchField.Consumer.SearchFieldForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [true], culture: null)!;

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            window.Paint();
            UiRoot content = window.Content.Root;
            UiInstance root = content.Children.OfType<UiInstance>().Single();
            UiElement panel = root.Children.OfType<UiElement>().Single(element => element.Tag == "section");
            TextEditor editor = UiNode.EnumerateAllElements(panel).OfType<TextEditor>().Single();
            Button save = UiNode.EnumerateAllElements(panel).OfType<Button>().Single();

            AssertPlaced(content, editor);
            AssertPlaced(content, save);
            Assert.That(editor.IsDisposed, Is.False);
            Assert.That(save.IsDisposed, Is.False);
            Assert.That(window.Coordinator!.TryGetDisplayBounds(editor, out LogicalBounds editorBounds), Is.True);
            Assert.That(window.Coordinator.TryGetDisplayBounds(panel, out LogicalBounds panelBounds), Is.True);
            Assert.That(editorBounds.Width, Is.GreaterThan(0));
            Assert.That(editorBounds.Height, Is.GreaterThan(0));
            Assert.That(window.Coordinator.TryGetDisplayBounds(save, out LogicalBounds saveBounds), Is.True);
            Assert.That(saveBounds.Height, Is.GreaterThan(0));
            Assert.That(editorBounds.X, Is.GreaterThanOrEqualTo(panelBounds.X));
            Assert.That(editorBounds.Right, Is.LessThanOrEqualTo(panelBounds.Right));
            Assert.That(editorBounds.Y, Is.GreaterThanOrEqualTo(panelBounds.Y));
            Assert.That(saveBounds.Right, Is.LessThanOrEqualTo(panelBounds.Right));
            Assert.That(saveBounds.Bottom, Is.LessThanOrEqualTo(panelBounds.Bottom));
            Assert.That(editorBounds.Bottom, Is.LessThanOrEqualTo(saveBounds.Y + 0.01));

            window.RequestClose();
            Assert.That(editor.IsDisposed, Is.True);
            Assert.That(save.IsDisposed, Is.True);
        }, prepareTextGeometry: true);
    }

    [Test]
    public void IndicatorButtonUsesNormalEnterActivationAndDoesNotRestoreSupersededFocus()
    {
        Assembly assembly = Assembly.Load("Gubb.CustomControls");
        Type indicatorType = assembly.GetType("Gubb.CustomControls.IndicatorButton", throwOnError: true)!;
        var indicator = (CustomControl)Activator.CreateInstance(indicatorType)!;
        var peer = new Button("peer") { IsTabStop = true };
        Place(indicator, 0, 0, 40, 32);
        Place(peer, 50, 0, 60, 32);
        var root = new UiRoot();
        root.AddChild(indicator);
        root.AddChild(peer);
        var coordinator = new ControlCoordinator(root, static () => { });
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 140, 48));
            Assert.That(coordinator.SetKeyboardTarget(indicator), Is.True);
            int activations = 0;
            indicator.Activated += (_, _) => activations++;
            PropertyInfo isOnProperty = indicatorType.GetProperty("IsOn", BindingFlags.Instance | BindingFlags.Public)!;

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That((bool)isOnProperty.GetValue(indicator)!, Is.True);
            Assert.That(activations, Is.EqualTo(1));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: true, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That((bool)isOnProperty.GetValue(indicator)!, Is.True);
            Assert.That(activations, Is.EqualTo(1));

            foreach (var modifiers in new[]
            {
                (Shift: true, Control: false, Alt: false, Super: false),
                (Shift: false, Control: true, Alt: false, Super: false),
                (Shift: false, Control: false, Alt: true, Super: false),
                (Shift: false, Control: false, Alt: false, Super: true)
            })
            {
                Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false,
                    shift: modifiers.Shift, control: modifiers.Control, alt: modifiers.Alt,
                    super: modifiers.Super, shortcut: false), Is.False);
                Assert.That((bool)isOnProperty.GetValue(indicator)!, Is.True);
                Assert.That(activations, Is.EqualTo(1));
            }

            int focusChangingActivations = 0;
            indicator.Activated += (_, _) =>
            {
                focusChangingActivations++;
                Assert.That(coordinator.SetKeyboardTarget(peer), Is.True);
            };
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That((bool)isOnProperty.GetValue(indicator)!, Is.False);
            Assert.That(activations, Is.EqualTo(2));
            Assert.That(focusChangingActivations, Is.EqualTo(1));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(peer));

            indicator.IsEnabled = false;
            Assert.That(coordinator.SetKeyboardTarget(indicator), Is.False);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.False);
            Assert.That((bool)isOnProperty.GetValue(indicator)!, Is.False);
            Assert.That(activations, Is.EqualTo(2));

            indicator.IsEnabled = true;
            Assert.That(root.RemoveChild(indicator), Is.True);
            Assert.That(coordinator.SetKeyboardTarget(indicator), Is.False);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
                control: false, alt: false, super: false, shortcut: false), Is.False);
            Assert.That((bool)isOnProperty.GetValue(indicator)!, Is.False);
            Assert.That(activations, Is.EqualTo(2));
        }
    }

    [Test]
    public void External_derived_button_and_editor_factories_keep_authored_kind_metadata_and_events()
    {
        Assembly assembly = Assembly.Load("Gubb.CustomControls");
        Type factoriesType = assembly.GetType("Gubb.CustomControls.ControlExtensionFactories", throwOnError: true)!;
        MethodInfo register = factoriesType.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)!;
        var registry = CompiledUiRegistry.CreateDefault();
        Assert.That(register.Invoke(null, [registry]), Is.SameAs(registry));
        int supersededFactoryCalls = 0;
        registry.UseControlFactory<SupersededButton>("button", _ =>
        {
            supersededFactoryCalls++;
            return new SupersededButton();
        });
        Assert.That(register.Invoke(null, [registry]), Is.SameAs(registry),
            "Register assigns its button factory after the temporary replacement.");

        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form",
                content: [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("button", id: "save", tag: "button", classes: ["primary"],
                content: [CompiledContent.TextRun("Save")], events: [new("Click", "save-click")]),
            new CompiledNodeDefinition("button", id: "cancel", tag: "button",
                content: [CompiledContent.TextRun("Cancel")]),
            new CompiledNodeDefinition("textarea", id: "notes", tag: "textarea",
                properties: [new("text", CompiledValue.From("draft")), new("word-wrap", CompiledValue.From(true))])
        ]);
        var eventOrder = new List<string>();
        using PreparedUi prepared = CompiledUiLoader.Prepare(description,
            new Dictionary<string, EventHandler>
            {
                ["save-click"] = (_, _) => eventOrder.Add("authored-click")
            }, registry);
        Assert.That(supersededFactoryCalls, Is.Zero,
            "The later button registration replaces the earlier factory for every matching node.");

        Button save = prepared.Instance.Find<Button>("save")!;
        Button cancel = prepared.Instance.Find<Button>("cancel")!;
        TextEditor editor = prepared.Instance.Find<TextEditor>("notes")!;
        Assert.That(save.GetType().FullName, Is.EqualTo("Gubb.CustomControls.NotifyingButton"));
        Assert.That(cancel.GetType(), Is.EqualTo(save.GetType()));
        Assert.That(cancel, Is.Not.SameAs(save), "Each authored node receives a fresh derived control.");
        Assert.That(save.TestingControlKind, Is.EqualTo("Button"),
            "Typed automation retains the registered stock kind for a derived Button.");
        Assert.That(editor.GetType().FullName, Is.EqualTo("Gubb.CustomControls.ViewportLabelEditor"));
        Assert.That(editor.TestingControlKind, Is.EqualTo("TextEditor"));
        Assert.That((save.Id, save.Tag, save.Classes.Single(), save.Caption, save.IsEnabled, save.IsTabStop),
            Is.EqualTo(("save", "button", "primary", "Save", true, true)));
        Assert.That((editor.Id, editor.Tag, editor.Text, editor.WordWrap),
            Is.EqualTo(("notes", "textarea", "draft", true)));

        EventInfo afterClick = save.GetType().GetEvent("AfterClick", BindingFlags.Instance | BindingFlags.Public)!;
        EventHandler derivedNotification = (_, _) => eventOrder.Add("derived-after");
        afterClick.AddEventHandler(save, derivedNotification);
        save.DispatchClick();
        Assert.That(eventOrder, Is.EqualTo(["authored-click", "derived-after"]));
    }

    private static void Place(Control control, double x, double y, double width, double height)
    {
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        control.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(x));
        control.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(y));
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private static void AssertPlaced(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox box), Is.True, $"{element.Id} must receive initial layout.");
        Assert.That(box.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(box.BorderBox.Height, Is.GreaterThan(0));
    }

    private static string ReadQuery(UiElement component) =>
        (string)component.GetType().GetProperty("Query", BindingFlags.Instance | BindingFlags.Public)!.GetValue(component)!;

    private static void WriteQuery(UiElement component, string value) =>
        component.GetType().GetProperty("Query", BindingFlags.Instance | BindingFlags.Public)!.SetValue(component, value);

    private static void DispatchComponentButton(UiElement component, string id)
    {
        UiInstance contents = component.Children.OfType<UiInstance>().Single();
        Button button = contents.Find<Button>(id) ?? throw new AssertionException($"SearchField is missing button '{id}'.");
        button.DispatchClick();
    }

    private static void DispatchCustomActivation(UiElement component)
    {
        ((CustomControl)component).DispatchActivated();
    }

    private static void AssertPopulatedComponentForm(UiForm form)
    {
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiRoot root = window.Content.Root;
            UiElement header = Find("header");
            UiElement heading = Find("heading");
            UiElement headerNote = Find("header-note");
            UiElement grid = Find("sample-grid");
            UiElement left = Find("settings");
            UiElement right = Find("details");
            UiElement indicator = Find("indicator");
            UiElement tagEditor = Find("tag-editor");
            UiElement status = Find("status");
            ComboBox combo = Find("team") as ComboBox ?? throw new AssertionException("The team control is not an editable ComboBox.");

            AssertBounds(header);
            AssertBounds(heading);
            AssertBounds(headerNote);
            AssertBounds(grid);
            AssertBounds(left);
            AssertBounds(right);
            AssertBounds(indicator);
            AssertBounds(tagEditor);
            Assert.That(root.TryGetLayoutBounds(header, out LayoutBox wideHeader), Is.True);
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox gridBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(heading, out LayoutBox headingBox), Is.True);
            Assert.That(gridBox.BorderBox.Y, Is.GreaterThanOrEqualTo(headingBox.BorderBox.Bottom));
            Assert.That(root.TryGetLayoutBounds(left, out LayoutBox wideLeft), Is.True);
            Assert.That(root.TryGetLayoutBounds(right, out LayoutBox wideRight), Is.True);
            Assert.That(wideLeft.BorderBox.Width, Is.EqualTo(190).Within(1));
            Assert.That(wideRight.BorderBox.X, Is.GreaterThan(wideLeft.BorderBox.X));
            Assert.That(wideRight.BorderBox.Y, Is.EqualTo(wideLeft.BorderBox.Y).Within(1));
            Assert.That(root.TryGetLayoutBounds(heading, out LayoutBox wideHeading), Is.True);
            Assert.That(root.TryGetLayoutBounds(headerNote, out LayoutBox wideHeaderNote), Is.True);
            Assert.That(wideHeaderNote.BorderBox.X, Is.GreaterThan(wideHeading.BorderBox.X));
            Assert.That(wideHeaderNote.BorderBox.Y, Is.LessThan(wideHeading.BorderBox.Bottom));
            Assert.That(wideHeaderNote.BorderBox.Bottom, Is.GreaterThan(wideHeading.BorderBox.Y));
            Assert.That(combo.Text, Is.EqualTo("Design"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(-1), "The editable draft does not imply a selected suggestion.");
            Assert.That(UiNode.EnumerateAllElements(combo).OfType<TextBox>(), Is.Not.Empty);
            Assert.That(UiNode.EnumerateAllElements(combo).OfType<Button>(), Is.Not.Empty);

            PropertyInfo isOn = indicator.GetType().GetProperty("IsOn", BindingFlags.Instance | BindingFlags.Public)!;
            object model = form.GetType().BaseType!.GetProperty("Model", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(form)!;
            PropertyInfo modelIsOn = model.GetType().GetProperty("IsOn", BindingFlags.Instance | BindingFlags.Public)!;
            Assert.That((bool)isOn.GetValue(indicator)!, Is.True);
            modelIsOn.SetValue(model, false);
            Assert.That((bool)isOn.GetValue(indicator)!, Is.False);

            Assert.That(root.TryGetLayoutBounds(indicator, out LayoutBox indicatorBounds), Is.True);
            double indicatorX = indicatorBounds.BorderBox.X + indicatorBounds.BorderBox.Width / 2;
            double indicatorY = indicatorBounds.BorderBox.Y + indicatorBounds.BorderBox.Height / 2;
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            window.HandleInput(coordinator => coordinator.PointerMoved(indicatorX, indicatorY));
            bool pointerPressAdmitted = false;
            window.HandleInput(coordinator => pointerPressAdmitted = coordinator.PointerPressed(indicatorX, indicatorY));
            window.HandleInput(coordinator => coordinator.PointerReleased(indicatorX, indicatorY));
            Assert.That(pointerPressAdmitted, Is.True, "The hosted IndicatorButton did not admit the real pointer press.");
            Assert.That((bool)isOn.GetValue(indicator)!, Is.True,
                "The hosted IndicatorButton did not toggle on after its pointer release.");
            Assert.That((bool)modelIsOn.GetValue(model)!, Is.True);

            TextBox entry = UiNode.EnumerateAllElements(tagEditor).OfType<TextBox>().Single();
            Button add = UiNode.EnumerateAllElements(tagEditor).OfType<Button>()
                .Single(button => button.Id == "add-tag");
            PropertyInfo tagsProperty = tagEditor.GetType().GetProperty("Tags", BindingFlags.Instance | BindingFlags.Public)!;
            Assert.That((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research"]));

            combo.SelectedIndex = 1;
            object native = GetTestNativeWindow(window);
            Type nativeType = native.GetType();
            nativeType.GetMethod("Resize", BindingFlags.Instance | BindingFlags.Public)!.Invoke(native, [470d, 500d]);
            window.OnGeometryChanged();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Assert.That(root.TryGetLayoutBounds(header, out LayoutBox narrowHeader), Is.True);
            Assert.That(root.TryGetLayoutBounds(heading, out LayoutBox narrowHeading), Is.True);
            Assert.That(root.TryGetLayoutBounds(headerNote, out LayoutBox narrowHeaderNote), Is.True);
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox narrowGrid), Is.True);
            Assert.That(root.TryGetLayoutBounds(left, out LayoutBox narrowLeft), Is.True);
            Assert.That(root.TryGetLayoutBounds(right, out LayoutBox narrowRight), Is.True);
            Assert.That(narrowHeader.BorderBox.Height, Is.GreaterThan(wideHeader.BorderBox.Height));
            Assert.That(narrowHeaderNote.BorderBox.Y, Is.GreaterThan(narrowHeading.BorderBox.Y));
            Assert.That(narrowGrid.BorderBox.Y, Is.GreaterThanOrEqualTo(narrowHeading.BorderBox.Bottom));
            Assert.That(narrowRight.BorderBox.X, Is.EqualTo(narrowLeft.BorderBox.X).Within(1));
            Assert.That(narrowRight.BorderBox.Y, Is.GreaterThan(narrowLeft.BorderBox.Y));
            Assert.That(combo.Text, Is.EqualTo("Delivery"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(1));

            entry.Text = "Casey";
            add.DispatchClick();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research", "Casey"]));
            UiElement[] groups = UiNode.EnumerateAllElements(tagEditor)
                .Where(element => element.Classes.Contains("tag-editor-tag", StringComparer.Ordinal)).ToArray();
            Assert.That(groups, Has.Length.EqualTo(4));
            foreach (UiElement group in groups)
            {
                AssertBounds(group);
                Label caption = UiNode.EnumerateAllElements(group).OfType<Label>().Single();
                Button remove = UiNode.EnumerateAllElements(group).OfType<Button>().Single();
                AssertBounds(caption);
                AssertBounds(remove);
                Assert.That(root.TryGetLayoutBounds(group, out LayoutBox groupBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(caption, out LayoutBox captionBox), Is.True);
                Assert.That(root.TryGetLayoutBounds(remove, out LayoutBox removeBox), Is.True);
                Assert.That(removeBox.BorderBox.Y, Is.EqualTo(groupBox.BorderBox.Y).Within(1));
                Assert.That(captionBox.BorderBox.X, Is.GreaterThanOrEqualTo(groupBox.BorderBox.X));
                Assert.That(captionBox.BorderBox.Y, Is.GreaterThanOrEqualTo(groupBox.BorderBox.Y));
                Assert.That(captionBox.BorderBox.Bottom, Is.LessThanOrEqualTo(groupBox.BorderBox.Bottom));
                Assert.That(captionBox.BorderBox.Right, Is.LessThanOrEqualTo(removeBox.BorderBox.X));
                Assert.That(removeBox.BorderBox.Right, Is.LessThanOrEqualTo(groupBox.BorderBox.Right + 0.01));
                Assert.That(groupBox.BorderBox.Width,
                    Is.EqualTo(captionBox.BorderBox.Width + 4 + removeBox.BorderBox.Width).Within(0.01));
            }
            Assert.That(root.TryGetLayoutBounds(groups[0], out LayoutBox firstGroupBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(groups[^1], out LayoutBox lastGroup), Is.True);
            Assert.That(root.TryGetLayoutBounds(groups[1], out LayoutBox secondGroupBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(groups[2], out LayoutBox thirdGroupBounds), Is.True);
            Assert.That(firstGroupBounds.BorderBox.Width, Is.Not.EqualTo(secondGroupBounds.BorderBox.Width));
            Assert.That(secondGroupBounds.BorderBox.Width, Is.Not.EqualTo(thirdGroupBounds.BorderBox.Width));
            Assert.That(secondGroupBounds.BorderBox.Y, Is.EqualTo(firstGroupBounds.BorderBox.Y).Within(1));
            Assert.That(thirdGroupBounds.BorderBox.Y, Is.EqualTo(firstGroupBounds.BorderBox.Y).Within(1));
            Assert.That(firstGroupBounds.BorderBox.Right, Is.LessThanOrEqualTo(secondGroupBounds.BorderBox.X));
            Assert.That(secondGroupBounds.BorderBox.Right, Is.LessThanOrEqualTo(thirdGroupBounds.BorderBox.X));
            Assert.That(lastGroup.BorderBox.Y, Is.GreaterThan(firstGroupBounds.BorderBox.Y),
                "The first three naturally sized groups fit on one line; Casey starts the next.");
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithTags), Is.True);
            UiElement fourthCaption = UiNode.EnumerateAllElements(groups[^1]).OfType<Label>().Single();
            Assert.That(root.TryGetLayoutBounds(fourthCaption, out LayoutBox fourthCaptionBounds), Is.True);
            double captionX = fourthCaptionBounds.BorderBox.X + fourthCaptionBounds.BorderBox.Width / 2;
            double captionY = fourthCaptionBounds.BorderBox.Y + fourthCaptionBounds.BorderBox.Height / 2;
            window.HandleInput(coordinator => coordinator.PointerMoved(captionX, captionY));
            window.HandleInput(coordinator => coordinator.PointerPressed(captionX, captionY));
            window.HandleInput(coordinator => coordinator.PointerReleased(captionX, captionY));
            Assert.That((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research", "Casey"]));
            UiNode.EnumerateAllElements(groups[^1]).OfType<Button>().Single().DispatchClick();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!,
                Is.EqualTo(["Avery from the platform team", "Morgan from design systems", "Riley from customer research"]));
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusAfterCasey), Is.True);
            Assert.That(statusAfterCasey.BorderBox.Y, Is.LessThan(statusWithTags.BorderBox.Y));

            while (((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!).Count != 0)
            {
                UiElement firstGroup = UiNode.EnumerateAllElements(tagEditor)
                    .First(element => element.Classes.Contains("tag-editor-tag", StringComparer.Ordinal));
                UiNode.EnumerateAllElements(firstGroup).OfType<Button>().Single().DispatchClick();
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            }
            Assert.That((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!, Is.Empty);
            AssertBounds(entry);
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithoutTags), Is.True);
            Assert.That(statusWithoutTags.BorderBox.Y, Is.LessThan(statusWithTags.BorderBox.Y));

            entry.Text = "Taylor";
            add.DispatchClick();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That((IReadOnlyList<string>)tagsProperty.GetValue(tagEditor)!, Is.EqualTo(["Taylor"]));
            Assert.That(root.TryGetLayoutBounds(status, out LayoutBox statusWithOneTag), Is.True);
            Assert.That(statusWithOneTag.BorderBox.Y, Is.GreaterThan(statusWithoutTags.BorderBox.Y));

            combo.Text = "Design draft";
            nativeType.GetMethod("Resize", BindingFlags.Instance | BindingFlags.Public)!.Invoke(native, [840d, 560d]);
            window.OnGeometryChanged();
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(root.TryGetLayoutBounds(left, out LayoutBox restoredLeft), Is.True);
            Assert.That(root.TryGetLayoutBounds(right, out LayoutBox restoredRight), Is.True);
            Assert.That(restoredRight.BorderBox.X, Is.GreaterThan(restoredLeft.BorderBox.X));
            Assert.That(restoredRight.BorderBox.Y, Is.EqualTo(restoredLeft.BorderBox.Y).Within(1));
            Assert.That(combo.Text, Is.EqualTo("Design draft"));
            Assert.That(combo.SelectedIndex, Is.EqualTo(-1));

            window.RequestClose();
            Assert.That(tagEditor.IsDisposed, Is.True);
            Assert.That(indicator.IsDisposed, Is.True);
            Assert.That(combo.IsDisposed, Is.True);

            UiElement Find(string id) => UiNode.EnumerateAllElements(root).Single(element => element.Id == id);
            void AssertBounds(UiElement element)
            {
                Assert.That(root.TryGetLayoutBounds(element, out LayoutBox bounds), Is.True, $"{element.Id} must have first layout.");
                Assert.That(bounds.BorderBox.Width, Is.GreaterThan(0));
                Assert.That(bounds.BorderBox.Height, Is.GreaterThan(0));
            }
        });
    }

    private static object GetTestNativeWindow(UiWindow window)
    {
        Type nativeType = typeof(ShippingBillingBindingAcceptanceTests).GetNestedType("TestNativeWindow", BindingFlags.NonPublic)
            ?? throw new AssertionException("The existing hosted form fixture has no test native window.");
        MethodInfo getNative = typeof(UiWindow).GetMethod("GetOpenNativeWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
            .MakeGenericMethod(nativeType);
        return getNative.Invoke(window, null)!;
    }

    private sealed class SupersededButton : Button
    {
        public SupersededButton() : base(string.Empty) { }
    }
}
