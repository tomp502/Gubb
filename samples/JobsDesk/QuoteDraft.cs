using System.Globalization;

namespace Gubb.JobsDesk;

internal sealed class QuoteDraft
{
    private readonly List<QuoteLine> _lines;

    internal QuoteCustomer Customer { get; }
    internal IReadOnlyList<QuoteLine> Lines => _lines;
    internal decimal Total => _lines.Sum(line => line.Amount);

    private QuoteDraft(QuoteCustomer customer, IEnumerable<QuoteLine> lines)
    {
        Customer = customer;
        _lines = [.. lines];
    }

    internal static IReadOnlyList<QuoteDraft> CreateSamples() => Array.AsReadOnly(new[]
    {
        new QuoteDraft(new QuoteCustomer("customer-001", "Alder & Finch"),
        [
            new QuoteLine("Call-out", 2, 12.50m),
            new QuoteLine("Parts", 5, 7.99m)
        ]),
        new QuoteDraft(new QuoteCustomer("customer-002", "Northstar Studio"),
        [
            new QuoteLine("Site visit", 1, 45m),
            new QuoteLine("Materials", 2, 8.50m)
        ]),
        new QuoteDraft(new QuoteCustomer("customer-003", "Morrow & Co"),
        [
            new QuoteLine("Survey", 1, 32m)
        ])
    });

    internal QuoteLine AddLine()
    {
        var line = new QuoteLine(string.Empty, 1, 0m);
        _lines.Add(line);
        return line;
    }

    internal void RemoveLine(QuoteLine line) => _lines.Remove(line);

    internal static string FormatAmount(decimal amount) => amount.ToString("C2", CultureInfo.GetCultureInfo("en-GB"));
}

internal sealed class QuoteCustomer(string id, string name)
{
    internal string Id { get; } = id;
    internal string Name { get; } = name;
}

internal sealed class QuoteLine(string description, int quantity, decimal unitPrice)
{
    internal string Description { get; set; } = description;
    internal int Quantity { get; set; } = quantity;
    internal decimal UnitPrice { get; set; } = unitPrice;
    internal decimal Amount => Quantity * UnitPrice;
}
