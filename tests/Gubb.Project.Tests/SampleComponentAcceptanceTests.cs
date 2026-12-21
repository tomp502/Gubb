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

    private sealed class SupersededButton : Button
    {
        public SupersededButton() : base(string.Empty) { }
    }
}
