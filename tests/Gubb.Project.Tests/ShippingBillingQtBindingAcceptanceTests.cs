using System.ComponentModel;
using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class ShippingBillingQtBindingAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Test]
    public void Qt_form_binds_both_address_instances_and_replaces_each_owner()
    {
        Assembly assembly = Assembly.Load("Gubb.ShippingBilling.Qt");
        using Stream stream = assembly.GetManifestResourceStream("ShippingBilling.Qt.Form.gubb")!;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream));
        UiInstance form = prepared.Instance;
        using var root = new UiRoot();
        root.AddChild(form);
        root.SetStyleSheets([prepared.StyleSheet]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(40, 40, size * 1.2));
        coordinator.Update(new LogicalBounds(0, 0, 760, 420));
        UiInstance shipping = form.FindAll<UiInstance>("shipping").Single();
        UiInstance billing = form.FindAll<UiInstance>("billing").Single();
        TextBox shippingBox = shipping.Find<TextBox>("postcode")!;
        TextBox billingBox = billing.Find<TextBox>("postcode")!;
        Assert.That(root.TryGetLayoutBounds(shippingBox, out var shippingBounds), Is.True);
        Assert.That(root.TryGetLayoutBounds(billingBox, out var billingBounds), Is.True);
        Assert.That(shippingBounds.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(shippingBounds.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(shippingBounds.BorderBox.X, Is.GreaterThanOrEqualTo(0));
        Assert.That(shippingBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(0));
        Assert.That(shippingBounds.BorderBox.Right, Is.LessThanOrEqualTo(760));
        Assert.That(shippingBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(420));
        Assert.That(billingBounds.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(billingBounds.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(billingBounds.BorderBox.X, Is.GreaterThanOrEqualTo(0));
        Assert.That(billingBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(0));
        Assert.That(billingBounds.BorderBox.Right, Is.LessThanOrEqualTo(760));
        Assert.That(billingBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(420));
        Assert.That(shippingBounds.BorderBox.Right, Is.LessThanOrEqualTo(billingBounds.BorderBox.X));
        Label summary = form.Find<Label>("summary")!;

        Type modelType = assembly.GetType("ShippingBilling.Binding.OrderModel", true)!;
        Type addressType = modelType.Assembly.GetType("ShippingBilling.Binding.AddressModel", true)!;
        object shippingModel = Activator.CreateInstance(addressType, InstanceMembers, null, ["SW1A 2AA"], null)!;
        object billingModel = Activator.CreateInstance(addressType, InstanceMembers, null, ["EH1 1YZ"], null)!;
        object order = Activator.CreateInstance(modelType, InstanceMembers, null, [shippingModel, billingModel], null)!;
        Type bindingsType = assembly.GetType("ShippingBilling.Qt.FormView", true)!;
        MethodInfo attach = bindingsType.GetMethod("BindReplaceable", BindingFlags.Static | BindingFlags.NonPublic,
            null, [typeof(UiInstance), modelType], null)!;
        IDisposable attachment = (IDisposable)attach.Invoke(null, [form, order])!;
        try
        {
            Assert.That(shippingBox.Text, Is.EqualTo("SW1A 2AA"));
            Assert.That(billingBox.Text, Is.EqualTo("EH1 1YZ"));
            shippingBox.Text = "SW1A 3AA";
            billingBox.Text = "EH1 2YZ";
            Assert.That(Get(shippingModel, "Postcode"), Is.EqualTo("SW1A 3AA"));
            Assert.That(Get(billingModel, "Postcode"), Is.EqualTo("EH1 2YZ"));
            Assert.That(summary.Text, Does.Contain("SW1A 3AA").And.Contain("EH1 2YZ"));

            object oldShipping = shippingModel;
            object nextShipping = Activator.CreateInstance(addressType, InstanceMembers, null, ["BN1 1AA"], null)!;
            Assert.That(InvokeBool(attachment, "TryReplacePartial_ShippingAddress", nextShipping), Is.True);
            modelType.GetMethod("ReplaceShippingAddress", InstanceMembers)!.Invoke(order, [nextShipping]);
            Set(oldShipping, "Postcode", "retired shipping");
            Assert.That(shippingBox.Text, Is.EqualTo("BN1 1AA"));
            Set(nextShipping, "Postcode", "BN1 2AA");
            Assert.That(shippingBox.Text, Is.EqualTo("BN1 2AA"));
            Assert.That(billingBox.Text, Is.EqualTo("EH1 2YZ"));
            Assert.That(summary.Text, Does.Contain("BN1 2AA"));
            Set(oldShipping, "Postcode", "stale owner update");
            Assert.That(summary.Text, Does.Not.Contain("stale owner update"));

            object nextBilling = Activator.CreateInstance(addressType, InstanceMembers, null, ["EH2 2YZ"], null)!;
            Set(nextBilling, "Postcode", Get(billingModel, "Postcode"));
            Assert.That(InvokeBool(attachment, "TryReplacePartial_BillingAddress", nextBilling), Is.True);
            modelType.GetMethod("ReplaceBillingAddress", InstanceMembers)!.Invoke(order, [nextBilling]);
            Set(billingModel, "Postcode", "retired billing");
            Set(nextBilling, "Postcode", "EH2 3YZ");
            Assert.That(billingBox.Text, Is.EqualTo("EH2 3YZ"));
            Assert.That(summary.Text, Does.Contain("EH2 3YZ").And.Not.Contain("retired billing"));

            object nextOrder = Activator.CreateInstance(modelType, InstanceMembers,
                null, [Activator.CreateInstance(addressType, InstanceMembers, null, ["PO1 1AA"], null)!,
                    Activator.CreateInstance(addressType, InstanceMembers, null, ["PO2 2BB"], null)!], null)!;
            Assert.That(InvokeBool(attachment, "TryReplaceModel", nextOrder), Is.True);
            order = nextOrder;
            Assert.That(shippingBox.Text, Is.EqualTo("PO1 1AA"));
            Assert.That(billingBox.Text, Is.EqualTo("PO2 2BB"));
            Assert.That(summary.Text, Does.Contain("PO1 1AA").And.Contain("PO2 2BB"));

            attachment.Dispose();
            attachment = (IDisposable)attach.Invoke(null, [form, order])!;
            int summaryChanges = 0;
            PropertyChangedEventHandler summaryListener = (_, args) =>
            {
                if (args.PropertyName == "Summary") summaryChanges++;
            };
            ((INotifyPropertyChanged)order).PropertyChanged += summaryListener;
            try
            {
                object currentShipping = Get(order, "ShippingAddress")!;
                Set(currentShipping, "Postcode", "PO1 2AA");
                Assert.That(shippingBox.Text, Is.EqualTo("PO1 2AA"));
                Assert.That(summary.Text, Does.Contain("PO1 2AA"));
                Assert.That(summaryChanges, Is.EqualTo(1),
                    "Reattaching the custom form binding must not retain duplicate model listeners.");
            }
            finally
            {
                ((INotifyPropertyChanged)order).PropertyChanged -= summaryListener;
            }
        }
        finally
        {
            attachment.Dispose();
        }
    }

    [Test]
    public void Qt_shipping_draft_survives_other_updates_and_blocks_replacement_until_cancelled()
    {
        Assembly assembly = Assembly.Load("Gubb.ShippingBilling.Qt");
        using Stream stream = assembly.GetManifestResourceStream("ShippingBilling.Qt.Form.gubb")!;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream));
        UiInstance form = prepared.Instance;
        Type modelType = assembly.GetType("ShippingBilling.Binding.OrderModel", true)!;
        Type addressType = assembly.GetType("ShippingBilling.Binding.AddressModel", true)!;
        object shipping = Activator.CreateInstance(addressType, InstanceMembers, null, ["SW1A 2AA"], null)!;
        object billing = Activator.CreateInstance(addressType, InstanceMembers, null, ["EH1 1YZ"], null)!;
        object order = Activator.CreateInstance(modelType, InstanceMembers, null, [shipping, billing], null)!;
        Type bindingsType = assembly.GetType("ShippingBilling.Qt.FormView", true)!;
        Type optionsType = bindingsType.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        object options = Activator.CreateInstance(optionsType, nonPublic: true)!;
        var rejectUnfinished = new UiTextDraftPolicy(parseAndValidate: static value => value == "unfinished"
            ? UiTextDraftResult.Reject("Finish the shipping postcode first.")
            : UiTextDraftResult.Accept(value));
        optionsType.GetProperty("Draft_shipping_postcode", InstanceMembers)!.SetValue(options, rejectUnfinished);
        MethodInfo attach = bindingsType.GetMethod("BindReplaceable", BindingFlags.Static | BindingFlags.NonPublic,
            null, [typeof(UiInstance), modelType, optionsType], null)!;
        IDisposable attachment = (IDisposable)attach.Invoke(null, [form, order, options])!;
        try
        {
            UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
            TextBox shippingBox = shippingScope.Find<TextBox>("postcode")!;
            TextBox billingBox = form.FindAll<UiInstance>("billing").Single().Find<TextBox>("postcode")!;
            shippingBox.Text = "unfinished";
            object draft = attachment.GetType().GetProperty("Draft_shipping_postcode", InstanceMembers)!.GetValue(attachment)!;
            Assert.That(draft.GetType().GetProperty("IsDirty")!.GetValue(draft), Is.True);

            billingBox.Text = "EH1 2YZ";
            Assert.That(Get(shipping, "Postcode"), Is.EqualTo("SW1A 2AA"));
            Assert.That(Get(billing, "Postcode"), Is.EqualTo("EH1 2YZ"));
            Assert.That(shippingBox.Text, Is.EqualTo("unfinished"));
            Assert.That(draft.GetType().GetMethod("TryCommit")!.Invoke(draft, null), Is.False);
            Assert.That(draft.GetType().GetProperty("ValidationError")!.GetValue(draft),
                Is.EqualTo("Finish the shipping postcode first."));

            object replacementShipping = Activator.CreateInstance(addressType, InstanceMembers, null, ["BN1 1AA"], null)!;
            object replacementBilling = Activator.CreateInstance(addressType, InstanceMembers, null, ["EH2 2YZ"], null)!;
            Assert.That(InvokeBool(attachment, "TryReplacePartial_BillingAddress", replacementBilling), Is.True);
            modelType.GetMethod("ReplaceBillingAddress", InstanceMembers)!.Invoke(order, [replacementBilling]);
            Assert.That(InvokeBool(attachment, "TryReplacePartial_ShippingAddress", replacementShipping), Is.False);
            Set(shipping, "Postcode", "SW1A 4AA");
            Assert.That(Get(shipping, "Postcode"), Is.EqualTo("SW1A 4AA"));
            Assert.That(form.Find<Label>("summary")!.Text, Does.Contain("SW1A 4AA"),
                "A refused partial replacement leaves the original shipping dependency active.");
            object replacementOrder = Activator.CreateInstance(modelType, InstanceMembers,
                null, [Activator.CreateInstance(addressType, InstanceMembers, null, ["PO1 1AA"], null)!,
                    Activator.CreateInstance(addressType, InstanceMembers, null, ["PO2 2BB"], null)!], null)!;
            Assert.That(InvokeBool(attachment, "TryReplaceModel", replacementOrder), Is.False);
            Assert.That(draft.GetType().GetProperty("IsDirty")!.GetValue(draft), Is.True);

            draft.GetType().GetMethod("Cancel")!.Invoke(draft, null);
            Assert.That(InvokeBool(attachment, "TryReplacePartial_ShippingAddress", replacementShipping), Is.True);
            Assert.That(shippingBox.Text, Is.EqualTo("BN1 1AA"));
        }
        finally
        {
            attachment.Dispose();
        }
    }

    private static object? Get(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target);
    private static void Set(object target, string name, object? value) => target.GetType().GetProperty(name)!.SetValue(target, value);
    private static bool InvokeBool(object target, string name, object model) =>
        (bool)target.GetType().GetMethod(name, InstanceMembers)!.Invoke(target, [model])!;
}
