using Gubb.Hosting;
using ShippingBilling.Binding;

#if WINDOWS
using Gubb.Hosting.Win32;

GubbApplication.Run(new ShippingBillingForm(), Win32Hosting.CreateGdiRendering());
#else
GubbApplication.Run(new ShippingBillingForm());
#endif
