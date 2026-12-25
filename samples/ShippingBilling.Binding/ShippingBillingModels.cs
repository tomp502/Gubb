using System.ComponentModel;

namespace ShippingBilling.Binding;

internal sealed class AddressModel(string postcode) : INotifyPropertyChanged
{
    internal const int MaximumLabelTextLength = 4096;

    private string _postcode = postcode;

    internal static string FormatPostcode(string postcode, int maximumLabelTextLength = MaximumLabelTextLength)
    {
        if (postcode.Length <= maximumLabelTextLength)
            return postcode;

        int prefixLength = maximumLabelTextLength - 1;
        if (prefixLength > 0 && char.IsHighSurrogate(postcode[prefixLength - 1]))
            prefixLength--;

        return postcode[..prefixLength] + "…";
    }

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
    private const string ShippingPrefix = "Shipping: ";
    private const string BillingPrefix = "    Billing: ";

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

    public string Summary => FormatAddressSummary(ShippingAddress.Postcode, BillingAddress.Postcode);

    private static string FormatAddressSummary(string shippingPostcode, string billingPostcode)
    {
        int availableLength = AddressModel.MaximumLabelTextLength - ShippingPrefix.Length - BillingPrefix.Length;

        int shippingBudget = Math.Max(availableLength / 2, availableLength - billingPostcode.Length);
        int shippingLength = Math.Min(shippingPostcode.Length, shippingBudget);
        int billingLength = availableLength - shippingLength;

        string shippingDisplay = AddressModel.FormatPostcode(shippingPostcode, shippingLength);
        string billingDisplay = AddressModel.FormatPostcode(billingPostcode, billingLength);
        return $"{ShippingPrefix}{shippingDisplay}{BillingPrefix}{billingDisplay}";
    }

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
