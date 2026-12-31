# Shipping and billing in Qt Designer

[Form.ui](../Shared/ShippingBilling/Form.ui) includes
[Address.ui](../Shared/ShippingBilling/Address.ui) twice. Each instance
uses `gubbBindModel` to pick a different address on the same order.

[![Qt Shipping and Billing form](../../docs/assets/screenshots/82-shipping-billing-qt.png)](../../docs/assets/screenshots/82-shipping-billing-qt.png)

Follow the [shared launch instructions and build prerequisites](../ShippingBilling.Binding/README.md)
and choose **Replace shipping address**. Shipping changes to `BN1 1AA`
and Billing stays at `EH1 1YZ`. Compare **Replace billing address**
with **Replace order**.

The source build uses `Gubb.Qt.Compiler` to generate `FormBindings`.
[Program.cs](Program.cs) connects the form to the [shared models](../ShippingBilling.Binding/ShippingBillingModels.cs).
See `AttachAddressReplacement` for the two individual replacements.
Change the billing replacement postcode there, then rebuild and use
**Replace billing address** to see the new postcode in the Billing block.
