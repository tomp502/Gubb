using System.ComponentModel;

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

    internal void ReplaceShippingAddress(AddressModel replacement) => ReplaceAddress(replacement, shipping: true);

    internal void ReplaceBillingAddress(AddressModel replacement) => ReplaceAddress(replacement, shipping: false);

    public void Dispose()
    {
        ShippingAddress.PropertyChanged -= OnAddressChanged;
        BillingAddress.PropertyChanged -= OnAddressChanged;
    }

    private void ReplaceAddress(AddressModel replacement, bool shipping)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        AddressModel previous = shipping ? ShippingAddress : BillingAddress;
        previous.PropertyChanged -= OnAddressChanged;
        if (shipping) ShippingAddress = replacement;
        else BillingAddress = replacement;
        replacement.PropertyChanged += OnAddressChanged;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
    }

    private void OnAddressChanged(object? sender, PropertyChangedEventArgs args) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
}
