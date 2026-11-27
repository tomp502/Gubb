using System.Reflection;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class SampleFormAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [TestCase("Gubb.QuoteForm.Direct")]
    [TestCase("Gubb.QuoteForm.Mvc")]
    public void Quote_sample_loads_calculates_validates_resets_and_closes(string sampleNamespace)
    {
        Assembly assembly = Assembly.Load(sampleNamespace);
        UiForm form = CreateForm(assembly, sampleNamespace + ".QuoteForm");
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance fields = window.Content.Root.Children.OfType<UiInstance>().Single()
                .FindAll<UiInstance>("quote-fields").Single();
            TextBox quantity = fields.Find<TextBox>("quantity")!;
            CheckBox giftWrap = fields.Find<CheckBox>("gift-wrap")!;
            Label total = fields.Find<Label>("total")!;
            Label validation = fields.Find<Label>("validation")!;
            Button reset = fields.Find<Button>("reset")!;

            Assert.That(quantity.Text, Is.EqualTo("1"));
            Assert.That(giftWrap.IsChecked, Is.False);
            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));
            Assert.That(validation.Text, Is.Empty);

            quantity.Text = "3";
            giftWrap.IsChecked = true;
            Assert.That(total.Text, Is.EqualTo("Total: £33.00"));
            Assert.That(validation.Text, Is.Empty);

            quantity.Text = "0";
            Assert.That(total.Text, Is.Empty);
            Assert.That(validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));
            quantity.Text = "99x";
            Assert.That(validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));

            reset.DispatchClick();
            Assert.That(quantity.Text, Is.EqualTo("1"));
            Assert.That(giftWrap.IsChecked, Is.False);
            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));
            Assert.That(validation.Text, Is.Empty);

            if (sampleNamespace == "Gubb.QuoteForm.Mvc")
            {
                window.RequestClose();
                Assert.That(EventHandlerCount(reset, "_click"), Is.Zero,
                    "MVC form close must detach its actual Reset button handler.");
            }
        });
    }

    [Test]
    public void Counter_sample_loads_and_increment_updates_the_actual_form()
    {
        Type type = Assembly.Load("Gubb.Counter.Win32").GetType("Gubb.Counter.CounterForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(type, InstanceMembers, binder: null, args: [null], culture: null)!;
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            Label count = root.Find<Label>("count")!;
            Button increment = root.Find<Button>("increment")!;

            Assert.That(count.Text, Is.EqualTo("Count: 7"));
            increment.DispatchClick();
            Assert.That(count.Text, Is.EqualTo("Count: 8"));
            increment.DispatchClick();
            Assert.That(count.Text, Is.EqualTo("Count: 9"));
        });
    }

    private static UiForm CreateForm(Assembly assembly, string typeName) =>
        (UiForm)Activator.CreateInstance(assembly.GetType(typeName, throwOnError: true)!,
            InstanceMembers, binder: null, args: [], culture: null)!;

    private static int EventHandlerCount(object instance, string eventName)
    {
        FieldInfo? field = instance.GetType().GetField(eventName, InstanceMembers);
        return (field?.GetValue(instance) as Delegate)?.GetInvocationList().Length ?? 0;
    }
}
