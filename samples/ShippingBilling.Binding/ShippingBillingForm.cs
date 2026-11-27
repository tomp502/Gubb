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

    public AddressModel ShippingAddress { get; }
    public AddressModel BillingAddress { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Summary => $"Shipping: {ShippingAddress.Postcode}    Billing: {BillingAddress.Postcode}";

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

    internal ShippingBillingForm()
        : base("ShippingBilling.Binding.Form.gubb", new UiWindowOptions("Shipping and billing", 640, 600))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var shipping = new AddressModel("SW1A 2AA");
        var billing = new AddressModel("EH1 1YZ");
        _manualAddress = new AddressModel("AB1 2CD");
        var order = Own(new OrderModel(shipping, billing));
        _order = order;

        Own(FormBindings.Attach(Instance, order));
        BindManualPostcode(_manualAddress);

        Button updateBilling = GetControl<Button>("update-billing");
        EventHandler updateBillingHandler = (_, _) => billing.Postcode = "EH2 2YZ";
        Own(() => updateBilling.Click -= updateBillingHandler);
        updateBilling.Click += updateBillingHandler;
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    private void BindManualPostcode(AddressModel model) =>
        Own(UiBinding.BindText(GetControl<TextBox>("manual-postcode"), model,
            nameof(AddressModel.Postcode), address => address.Postcode, (address, value) => address.Postcode = value));
}
