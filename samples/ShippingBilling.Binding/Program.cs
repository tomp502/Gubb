using Gubb.Hosting;
using ShippingBilling.Binding;

#if WINDOWS
using Gubb.Hosting.Win32;
#endif

UiForm form = args is ["--orders", ..]
    ? new OrdersForm(args.ElementAtOrDefault(1), args.ElementAtOrDefault(2))
    : new ShippingBillingForm();

#if WINDOWS
GubbApplication.Run(form, Win32Hosting.CreateGdiRendering());
#else
GubbApplication.Run(form);
#endif
