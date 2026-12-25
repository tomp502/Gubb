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
        : base("ShippingBilling.Binding.Form.gubb", new UiWindowOptions("Shipping and billing", 640, 420))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var controls = new ShippingBillingControls(Instance);
        var shipping = new AddressModel("SW1A 2AA");
        var billing = new AddressModel("EH1 1YZ");
        var manualAddress = new AddressModel("AB1 2CD");
        _manualAddress = manualAddress;
        var order = new OrderModel(shipping, billing);
        _order = order;
        Own(() => _order?.Dispose());

        _replacementBindings = Own(FormBindings.AttachReplaceable(Instance, order));
        Own(UiBinding.BindText(controls.ManualPostcode, manualAddress,
            AddressModelBindings.Postcode));
        Own(UiBinding.BindOneWay(controls.ManualValue, manualAddress,
            AddressModelBindings.Postcode, (label, value) => label.Text = AddressModel.FormatPostcode(value)));

        Button updateBilling = controls.UpdateBilling;
        EventHandler updateBillingHandler = (_, _) =>
        {
            var replacement = new AddressModel("EH2 2YZ");
            if (_replacementBindings!.TryReplacePartial_BillingAddress(replacement))
                _order!.ReplaceBillingAddress(replacement);
        };
        updateBilling.Click += updateBillingHandler;

        Button close = controls.Close;
        EventHandler closeHandler = (_, _) => window.RequestClose();
        close.Click += closeHandler;
        Own(window.RegisterDefaultButton(updateBilling));
        Own(window.RegisterCancelButton(close));
        Button replaceOrder = controls.ReplaceOrder;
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
        replaceOrder.Click += replaceOrderHandler;

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

[GubbBindingsFor(typeof(AddressModel))]
internal static partial class AddressModelBindings { }
