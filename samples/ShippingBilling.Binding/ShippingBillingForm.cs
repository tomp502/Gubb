using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace ShippingBilling.Binding;

internal sealed class ShippingBillingForm : UiForm
{
    private OrderModel? _order;
    private AddressModel? _manualAddress;
    private FormBindings.ReplacementAttachment? _replacementBindings;

    internal ShippingBillingForm()
        : base("ShippingBilling.Binding.Form.gubb", new UiWindowOptions("Shipping and billing", 640, 600))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var shipping = new AddressModel("SW1A 2AA");
        var billing = new AddressModel("EH1 1YZ");
        _manualAddress = new AddressModel("AB1 2CD");
        var order = new OrderModel(shipping, billing);
        _order = order;
        Own(() => _order?.Dispose());

        _replacementBindings = Own(FormBindings.AttachReplaceable(Instance, order));
        BindManualPostcode(_manualAddress);

        Button updateBilling = GetControl<Button>("update-billing");
        EventHandler updateBillingHandler = (_, _) =>
        {
            var replacement = new AddressModel("EH2 2YZ");
            if (_replacementBindings!.TryReplacePartial_BillingAddress(replacement))
                _order!.ReplaceBillingAddress(replacement);
        };
        Own(() => updateBilling.Click -= updateBillingHandler);
        updateBilling.Click += updateBillingHandler;

        Button close = GetControl<Button>("close");
        EventHandler closeHandler = (_, _) => window.RequestClose();
        Own(() => close.Click -= closeHandler);
        close.Click += closeHandler;
        Own(window.RegisterDefaultButton(updateBilling));
        Own(window.RegisterCancelButton(close));
        Button replaceOrder = GetControl<Button>("replace-order");
        EventHandler replaceOrderHandler = (_, _) =>
        {
            var replacement = new OrderModel(new AddressModel("BN1 1AA"), new AddressModel("EH3 3YZ"));
            bool replaced;
            try { replaced = _replacementBindings!.TryReplaceModel(replacement); }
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
        Own(() => replaceOrder.Click -= replaceOrderHandler);
        replaceOrder.Click += replaceOrderHandler;

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private void BindManualPostcode(AddressModel model) =>
        Own(UiBinding.BindText(GetControl<TextBox>("manual-postcode"), model,
            nameof(AddressModel.Postcode), address => address.Postcode, (address, value) => address.Postcode = value));
}
