using Gubb.Notifications;

namespace ShippingBilling.Binding;

[NotifyChanges]
internal sealed partial class AddressModel(string postcode)
{
    internal const int MaximumLabelTextLength = 4096;

    [Notify]
    public partial string Postcode { get; set; } = postcode;

    internal static string FormatPostcode(string postcode, int maximumLabelTextLength = MaximumLabelTextLength)
    {
        if (postcode.Length <= maximumLabelTextLength)
            return postcode;

        int prefixLength = maximumLabelTextLength - 1;
        if (prefixLength > 0 && char.IsHighSurrogate(postcode[prefixLength - 1]))
            prefixLength--;

        return postcode[..prefixLength] + "…";
    }
}

[NotifyChanges]
internal sealed partial class OrderModel
{
    private const string ShippingPrefix = "Shipping: ";
    private const string BillingPrefix = "    Billing: ";

    internal OrderModel(AddressModel shippingAddress, AddressModel billingAddress)
    {
        ShippingAddress = shippingAddress;
        BillingAddress = billingAddress;
    }

    [Notify]
    public partial AddressModel ShippingAddress { get; private set; }
    [Notify]
    public partial AddressModel BillingAddress { get; private set; }

    [DependsOnChild(nameof(ShippingAddress), nameof(AddressModel.Postcode))]
    [DependsOnChild(nameof(BillingAddress), nameof(AddressModel.Postcode))]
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

    internal void ReplaceShippingAddress(AddressModel replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ShippingAddress = replacement;
    }

    internal void ReplaceBillingAddress(AddressModel replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        BillingAddress = replacement;
    }
}
