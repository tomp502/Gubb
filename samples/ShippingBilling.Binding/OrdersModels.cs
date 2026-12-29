using System.Collections.ObjectModel;
using System.Globalization;
using Gubb.Notifications;

namespace ShippingBilling.Binding;

[NotifyChanges]
internal sealed partial class OrderLine(string? photoPath)
{
    private const decimal UnitPrice = 5m;

    public string Product => "Tea";
    public string? PhotoPath { get; } = photoPath;

    [Notify]
    public partial int Quantity { get; set; } = 2;

    [DependsOn(nameof(Quantity))]
    public bool HasDiscount => Quantity >= 4;

    [DependsOn(nameof(Quantity), nameof(HasDiscount))]
    public decimal Amount => Quantity * UnitPrice * (HasDiscount ? 0.9m : 1m);

    [DependsOn(nameof(Amount))]
    public string AmountText => FormatMoney(Amount);

    internal static string FormatMoney(decimal amount) =>
        amount.ToString("C2", CultureInfo.GetCultureInfo("en-GB"));
}

[NotifyChanges]
internal sealed partial class Order(string name, bool isLate, string? photoPath)
{
    public string Name { get; } = name;
    public bool IsLate { get; } = isLate;
    public ObservableCollection<OrderLine> Lines { get; } = [new OrderLine(photoPath)];

    [DependsOnItems(nameof(Lines), nameof(OrderLine.Amount))]
    public decimal Total => Lines.Sum(line => line.Amount);

    [DependsOnItems(nameof(Lines), nameof(OrderLine.HasDiscount))]
    public bool HasDiscount => Lines.Any(line => line.HasDiscount);

    [DependsOn(nameof(Total))]
    public string TotalText => OrderLine.FormatMoney(Total);

    [Command]
    private void Remove(OrderLine line) => Lines.Remove(line);
}

[NotifyChanges]
internal sealed partial class OrdersModel(string? northPhoto, string? southPhoto)
{
    [Notify]
    public partial ObservableCollection<Order> Orders { get; private set; } = CreateOrders(northPhoto, southPhoto);

    [Notify]
    public partial string Status { get; set; } = "Ready";

    [Command]
    private void Replace()
    {
        Orders = CreateOrders(northPhoto, southPhoto);
        Status = "Replaced";
    }

    internal void MoveSecondOrderToFront()
    {
        if (Orders.Count > 1)
            Orders.Move(1, 0);
    }

    private static ObservableCollection<Order> CreateOrders(string? north, string? south) =>
        [new Order("North", false, north), new Order("South", true, south)];
}
