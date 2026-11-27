using System.Reflection;
using Gubb.Controls;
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

            DispatchComponentButton(shipping, "_submit");
            Assert.That(result.Text, Is.EqualTo("Shipping search: ORD-42"));
            DispatchComponentButton(orders, "_submit");
            Assert.That(result.Text, Is.EqualTo("Order search: INV-7"));
            DispatchComponentButton(shipping, "_previous");
            Assert.That(result.Text, Is.EqualTo("Previous shipping result"));
            DispatchComponentButton(orders, "_previous");
            Assert.That(result.Text, Is.EqualTo("Previous order result"));
            DispatchComponentButton(shipping, "_next");
            Assert.That(result.Text, Is.EqualTo("Next shipping result"));
            DispatchComponentButton(orders, "_next");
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

    private static void AssertPlaced(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayout(element, out LayoutBox box), Is.True, $"{element.Id} must receive initial layout.");
        Assert.That(box.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(box.BorderBox.Height, Is.GreaterThan(0));
    }

    private static string ReadQuery(UiElement component) =>
        (string)component.GetType().GetProperty("Query", BindingFlags.Instance | BindingFlags.Public)!.GetValue(component)!;

    private static void WriteQuery(UiElement component, string value) =>
        component.GetType().GetProperty("Query", BindingFlags.Instance | BindingFlags.Public)!.SetValue(component, value);

    private static void DispatchComponentButton(UiElement component, string fieldName)
    {
        Button button = (Button)component.GetType().GetField(fieldName, InstanceMembers)!.GetValue(component)!;
        button.GetType().GetMethod("DispatchClick", InstanceMembers)!.Invoke(button, null);
    }

    private static void DispatchCustomActivation(UiElement component)
    {
        Type activation = component.GetType().GetInterfaces().Single(type => type.Name == "IActivationControl");
        activation.GetMethod("DispatchActivation")!.Invoke(component, null);
    }
}
