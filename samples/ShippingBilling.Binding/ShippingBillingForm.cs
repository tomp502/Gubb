using System.ComponentModel;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace ShippingBilling.Binding;

internal sealed class AddressModel(string postcode) : INotifyPropertyChanged
{
    private string _postcode = postcode;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Postcode
    {
        get => _postcode;
        set { if (_postcode == value) return; _postcode = value; Notify(); }
    }

    private void Notify([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed class OrderModel : INotifyPropertyChanged, IDisposable
{
    internal OrderModel(AddressModel shippingAddress, AddressModel billingAddress)
    {
        ShippingAddress = shippingAddress;
        BillingAddress = billingAddress;
        ShippingAddress.PropertyChanged += OnAddressChanged;
        BillingAddress.PropertyChanged += OnAddressChanged;
    }

    public AddressModel ShippingAddress { get; private set; }
    public AddressModel BillingAddress { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Summary => $"Shipping: {ShippingAddress.Postcode}    Billing: {BillingAddress.Postcode}";

    internal void ReplaceBillingAddress(AddressModel replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        BillingAddress.PropertyChanged -= OnAddressChanged;
        BillingAddress = replacement;
        BillingAddress.PropertyChanged += OnAddressChanged;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
    }

    public void Dispose()
    {
        ShippingAddress.PropertyChanged -= OnAddressChanged;
        BillingAddress.PropertyChanged -= OnAddressChanged;
    }

    private void OnAddressChanged(object? sender, PropertyChangedEventArgs args) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
}

internal sealed class ShippingBillingForm : UiForm
{
    private OrderModel? _order;
    private AddressModel? _manualAddress;
#if GUBB_SOURCE_SAMPLE
    private FormBindings.ReplacementAttachment? _replacementBindings;
#endif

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

#if GUBB_SOURCE_SAMPLE
        _replacementBindings = Own(FormBindings.AttachReplaceable(Instance, order));
#else
        Own(FormBindings.Attach(Instance, order));
#endif
        BindManualPostcode(_manualAddress);

        Button updateBilling = GetControl<Button>("update-billing");
        EventHandler updateBillingHandler = (_, _) =>
        {
#if GUBB_SOURCE_SAMPLE
            var replacement = new AddressModel("EH2 2YZ");
            if (_replacementBindings!.TryReplacePartial_BillingAddress(replacement))
                _order!.ReplaceBillingAddress(replacement);
#else
            _order!.BillingAddress.Postcode = "EH2 2YZ";
#endif
        };
        Own(() => updateBilling.Click -= updateBillingHandler);
        updateBilling.Click += updateBillingHandler;

        Button close = GetControl<Button>("close");
        EventHandler closeHandler = (_, _) => window.RequestClose();
        Own(() => close.Click -= closeHandler);
        close.Click += closeHandler;
#if GUBB_SOURCE_SAMPLE
        Own(window.RegisterDefaultButton(updateBilling));
        Own(window.RegisterCancelButton(close));
#endif
        Button replaceOrder = GetControl<Button>("replace-order");
#if GUBB_SOURCE_SAMPLE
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
#else
        replaceOrder.IsEnabled = false;
#endif

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private void BindManualPostcode(AddressModel model) =>
        Own(UiBinding.BindText(GetControl<TextBox>("manual-postcode"), model,
            nameof(AddressModel.Postcode), address => address.Postcode, (address, value) => address.Postcode = value));
}
