using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;
using ShippingBilling.Binding;

namespace ShippingBilling.Qt;

internal sealed class ShippingBillingForm : UiForm
{
    private OrderModel? _order;
    private FormBindings.ReplacementAttachment? _replacementBindings;

    internal ShippingBillingForm()
        : base("ShippingBilling.Qt.Form.gubb", new UiWindowOptions("Shipping and billing", 760, 420))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var order = new OrderModel(new AddressModel("SW1A 2AA"), new AddressModel("EH1 1YZ"));
        _order = order;
        Own(() => _order?.Dispose());
        _replacementBindings = Own(FormBindings.AttachReplaceable(Instance, order));

        var manualAddress = new AddressModel("AB1 2CD");
        Own(UiBinding.BindText(GetControl<TextBox>("manualPostcode"), manualAddress,
            nameof(AddressModel.Postcode), model => model.Postcode, (model, value) => model.Postcode = value));

        AttachAddressReplacement("updateShipping", shipping: true);
        AttachAddressReplacement("updateBilling", shipping: false);
        AttachOrderReplacement();

        Button close = GetControl<Button>("close");
        EventHandler closeHandler = (_, _) => window.RequestClose();
        Own(() => close.Click -= closeHandler);
        close.Click += closeHandler;
        Own(window.RegisterCancelButton(close));

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private void AttachAddressReplacement(string controlName, bool shipping)
    {
        Button button = GetControl<Button>(controlName);
        EventHandler handler = (_, _) =>
        {
            var replacement = new AddressModel(shipping ? "BN1 1AA" : "EH2 2YZ");
            bool replaced = shipping
                ? _replacementBindings!.TryReplacePartial_ShippingAddress(replacement)
                : _replacementBindings!.TryReplacePartial_BillingAddress(replacement);

            if (!replaced) return;
            if (shipping) _order!.ReplaceShippingAddress(replacement);
            else _order!.ReplaceBillingAddress(replacement);
        };
        Own(() => button.Click -= handler);
        button.Click += handler;
    }

    private void AttachOrderReplacement()
    {
        Button button = GetControl<Button>("replaceOrder");
        EventHandler handler = (_, _) =>
        {
            var replacement = new OrderModel(new AddressModel("BN1 1AA"), new AddressModel("EH3 3YZ"));
            bool replaced;
            try
            {
                replaced = _replacementBindings!.TryReplaceModel(replacement);
            }
            catch
            {
                replacement.Dispose();
                throw;
            }

            if (!replaced)
            {
                replacement.Dispose();
                return;
            }

            OrderModel previous = _order!;
            _order = replacement;
            previous.Dispose();
        };
        Own(() => button.Click -= handler);
        button.Click += handler;
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new ShippingBillingForm());
}
