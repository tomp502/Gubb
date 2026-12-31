# Shipping and billing bindings

Use the same address form twice and update one address independently.
Compare the generated bindings with the manual postcode field below them.

| HTML | XAML |
|---|---|
| [![Shipping and billing in HTML](../../docs/assets/screenshots/13-shipping-billing.png)](../../docs/assets/screenshots/13-shipping-billing.png) | [![Shipping and billing in XAML](../../docs/assets/screenshots/13-shipping-billing-xaml.png)](../../docs/assets/screenshots/13-shipping-billing-xaml.png) |

From the repository root with the .NET 10 SDK, choose HTML, XAML or
Qt Designer. Vulkan runs need a working driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/ShippingBilling.Binding
dotnet run --project samples/ShippingBilling.Binding -p:GubbSampleMarkup=xaml
dotnet run --project samples/ShippingBilling.Qt
```

The HTML and XAML sample uses GDI on Windows. The Qt sample and all three
forms on Linux Wayland use Vulkan.

In HTML or XAML, choose **Set billing from C#**. Billing changes to
`EH2 2YZ` and Shipping stays at `SW1A 2AA`. Choose **Replace order model**
to change both to `BN1 1AA` and `EH3 3YZ`. The [Qt form](../ShippingBilling.Qt/README.md)
also lets you replace Shipping on its own.

[Program.cs](Program.cs) selects the address form or the repeated order
form. Change the replacement postcode `EH2 2YZ` in
`ShippingBillingForm.cs` to `EH4 4YZ`. Rebuild and choose **Set billing
from C#**. The new postcode appears in Billing and Shipping stays put.

[Form.html](Form.html) includes [Address.html](Address.html) for each
address and binds the summary to `OrderModel.Summary`. Compare
[Form.xaml](Form.xaml) and [Address.xaml](Address.xaml).

In [ShippingBillingForm.cs](ShippingBillingForm.cs), the generated
`FormView.BindReplaceable` connects both addresses to the order.
Follow `TryReplacePartial_BillingAddress` to see how the form switches
one of them. The manual field uses `UiBinding.BindText` and
`UiBinding.BindOneWay` with the generated `AddressModelBindings.Postcode`
descriptor.

## Repeated orders

Run the original address binding example with the commands above. Add `--orders`
to run the separate editable order form. Build the XAML variant by setting
`GubbSampleMarkup` to `xaml`. Both builds need a matching SDK.

```sh
dotnet run --project samples/ShippingBilling.Binding -- --orders
dotnet run --project samples/ShippingBilling.Binding -p:GubbSampleMarkup=xaml -- --orders
```

Each order contains a repeated line card. Change Tea from quantity 2 to 4 to
see the line amount change from £10.00 to £18.00 and the 10% discount appear.
The North and South cards begin side by side and wrap at a narrow window width.
F6 moves South before North. Save commits the active quantity editor and reports
`Check quantity` if its value is outside 1–99. Replace orders creates two fresh
orders and reports `Replaced`.

[Orders.html](Orders.html) and [Orders.xaml](Orders.xaml) are the form roots.
[Order.html](Order.html) and [Order.xaml](Order.xaml) define each order card.
[Line.html](Line.html) and [Line.xaml](Line.xaml) define repeated editable lines.
Each form supplies its own CSS. Pass two local JPEG or PNG file paths after
`--orders` to show a product photo on each order. Without paths the photo
boxes stay empty. Save checks the current edits in memory. Closing the
sample discards the orders.
