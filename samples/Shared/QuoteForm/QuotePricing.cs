using System.Globalization;

namespace Gubb.QuoteForm;

internal static class QuotePricing
{
    private static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("en-GB");

    internal static QuoteResult Calculate(string quantityDraft, bool addGiftWrap)
    {
        if (!int.TryParse(quantityDraft, NumberStyles.None, CultureInfo.InvariantCulture, out int quantity) ||
            quantity is < 1 or > 99)
            return new QuoteResult(string.Empty, "Enter a whole quantity from 1 to 99.");

        decimal total = quantity * 10m + (addGiftWrap ? 3m : 0m);
        return new QuoteResult($"Total: {total.ToString("C2", DisplayCulture)}", string.Empty);
    }
}

internal readonly record struct QuoteResult(string TotalText, string ValidationMessage);

internal sealed class QuoteOrder
{
    internal string QuantityDraft { get; set; } = "1";
    internal bool AddGiftWrap { get; set; }
    internal QuoteResult Result => QuotePricing.Calculate(QuantityDraft, AddGiftWrap);

    internal void Reset()
    {
        QuantityDraft = "1";
        AddGiftWrap = false;
    }
}
