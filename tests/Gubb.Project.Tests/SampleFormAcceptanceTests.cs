using System.Reflection;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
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

            quantity.Text = "2";
            giftWrap.IsChecked = true;
            Assert.That(total.Text, Is.EqualTo("Total: £23.00"));
            Assert.That(validation.Text, Is.Empty);

            quantity.Text = "0";
            Assert.That(total.Text, Is.Empty);
            Assert.That(validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));
            quantity.Text = "99x";
            Assert.That(validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));

            string? totalDuringQuantityReset = null;
            void ObserveResetTotal(object? sender, EventArgs args) => totalDuringQuantityReset = total.Text;
            quantity.TextChanged += ObserveResetTotal;
            reset.DispatchClick();
            quantity.TextChanged -= ObserveResetTotal;
            Assert.That(quantity.Text, Is.EqualTo("1"));
            Assert.That(giftWrap.IsChecked, Is.False);
            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));
            Assert.That(validation.Text, Is.Empty);

            if (sampleNamespace == "Gubb.QuoteForm.Mvc")
            {
                Assert.That(totalDuringQuantityReset, Is.Empty,
                    "MVC must leave the old result visible until both Reset fields have been applied.");
                window.RequestClose();
                Assert.That(EventHandlerCount(reset, "_click"), Is.Zero,
                    "MVC form close must detach its actual Reset button handler.");
            }
        });
    }

    [Test]
    public void Quote_csharp_sample_builds_controls_binds_the_view_model_and_resets()
    {
        Assembly assembly = Assembly.Load("Gubb.QuoteForm.CSharp");
        UiForm form = CreateForm(assembly, "Gubb.QuoteForm.CSharp.QuoteForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance fields = window.Content.Root.Children.OfType<UiInstance>().Single();
            TextBox quantity = fields.Find<TextBox>("quantity")!;
            CheckBox giftWrap = fields.Find<CheckBox>("gift-wrap")!;
            Label total = fields.Find<Label>("total")!;
            Label validation = fields.Find<Label>("validation")!;
            Button reset = fields.Find<Button>("reset")!;

            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));

            quantity.Text = "2";
            giftWrap.IsChecked = true;
            Assert.That(total.Text, Is.EqualTo("Total: £23.00"));

            quantity.Text = "abc";
            Assert.That(total.Text, Is.Empty);
            Assert.That(validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));

            reset.DispatchClick();
            Assert.That(quantity.Text, Is.EqualTo("1"));
            Assert.That(giftWrap.IsChecked, Is.False);
            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));
            Assert.That(validation.Text, Is.Empty);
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

    [TestCase("Xaml", 140d, "CounterForm.Xaml.gubb")]
    [TestCase("Mixed", 150d, "CounterForm.Mixed.gubb")]
    public void Counter_xaml_and_mixed_forms_load_bind_and_increment(string authoring, double expectedButtonWidth,
        string expectedResourceName)
    {
        Assembly assembly = Assembly.Load("Gubb.Counter.Win32");
        Type type = assembly.GetType("Gubb.Counter.CounterForm", throwOnError: true)!;
        Type authoringType = assembly.GetType("Gubb.Counter.CounterAuthoring", throwOnError: true)!;
        object authoringValue = Enum.Parse(authoringType, authoring);
        var form = (UiForm)Activator.CreateInstance(type, InstanceMembers, binder: null,
            args: [null, authoringValue], culture: null)!;
        string selectedResourceName = (string)typeof(UiForm).GetField("_resourceName", InstanceMembers)!.GetValue(form)!;
        Assert.That(selectedResourceName, Is.EqualTo(expectedResourceName));

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            Label count = root.Find<Label>("count")!;
            Button increment = root.Find<Button>("increment")!;

            Assert.That(count.Text, Is.EqualTo("Count: 7"));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(increment.TryGetEffectiveStyle(LayoutProperties.Width, out var width), Is.True);
            Assert.That(width.Value, Is.EqualTo(LayoutLength.Pixels(expectedButtonWidth)),
                $"The {authoring} resource must contribute its own button width.");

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
