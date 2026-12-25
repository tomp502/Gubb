# Shipping and billing bindings

Use the same address form twice and update one address independently.
Compare the generated bindings with the manual postcode field below them.

| HTML | XAML |
|---|---|
| [![Shipping and billing in HTML](../../docs/assets/screenshots/13-shipping-billing.png)](../../docs/assets/screenshots/13-shipping-billing.png) | [![Shipping and billing in XAML](../../docs/assets/screenshots/13-shipping-billing-xaml.png)](../../docs/assets/screenshots/13-shipping-billing-xaml.png) |

From the repository root with the .NET 10 SDK, choose HTML, XAML or
Qt Designer. The source build needs `glslc` via `VULKAN_SDK` or `PATH`.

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

[Form.html](Form.html) includes [Address.html](Address.html) for each
address and binds the summary to `OrderModel.Summary`. Compare
[Form.xaml](Form.xaml) and [Address.xaml](Address.xaml).

In [ShippingBillingForm.cs](ShippingBillingForm.cs), the generated
`FormBindings.AttachReplaceable` connects both addresses to the order.
Follow `TryReplacePartial_BillingAddress` to see how the form switches
one of them. The manual field uses `UiBinding.BindText` and
`UiBinding.BindOneWay` with the generated `AddressModelBindings.Postcode`
descriptor.
