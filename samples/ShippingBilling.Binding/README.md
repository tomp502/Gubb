# Shipping and billing bindings

This sample compiles one editable HTML form and reuses `Address.html` for shipping and billing. The Shipping and Billing sections are separately labelled. Their postcode bindings and the summary binding are declared in HTML; a third postcode is clearly labelled as the manual C# comparison.

`Address.html` declares a two-way value binding. `Form.html` includes the partial twice against distinct order properties and binds the summary one way:

```html
<!-- Address.html -->
<div data-gubb-model="ShippingBilling.Binding.AddressModel">
  <input id="postcode" type="text" data-gubb-bind-value="Postcode" data-gubb-bind-mode="two-way">
</div>

<!-- Form.html -->
<div id="shipping" data-gubb-include="Address.html" data-gubb-bind-model="ShippingAddress"></div>
<div id="billing" data-gubb-include="Address.html" data-gubb-bind-model="BillingAddress"></div>
<label id="summary" class="summary" data-gubb-bind-text="Summary">Address summary appears here.</label>
```

The form creates the two address models and one owning order model in C#, then attaches the generated helper once with `FormBindings.AttachReplaceable(Instance, order)`. “Set billing from C#” replaces only the billing partial, while “Replace order model” replaces the root and both partials. The manual postcode field remains an independent C# binding. Both source and package builds use these same actions and register the Enter and Escape button roles.

The separate Manual C# binding comparison has no HTML binding declaration. `BindManualPostcode` connects its field with `UiBinding.BindText` and registers the returned subscription with `Own`, so the form retires it during cleanup.

“Set billing from C#” is the form's default action: press Enter while focus is outside an ordinary button or text editor to replace the billing address. The Close button is the cancel action for Escape.

## Build from the source checkout

Install the .NET 10 SDK, Visual Studio with the .NET desktop development workload, and the Vulkan SDK with `glslc` available through `VULKAN_SDK` or `PATH`. The ordinary source build references the existing Gubb projects and compiles `Form.html` during the build; it does not need a local Gubb package feed. Windows runs with GDI, while Wayland uses its existing default Vulkan route.

Open `Gubb.slnx`, set `ShippingBilling.Binding` as the startup project, select the `Project` launch profile and press F5. To build from this directory, run:

```powershell
dotnet build ShippingBilling.Binding.csproj -p:GubbBindingPlatform=Win32
dotnet build ShippingBilling.Binding.csproj -p:GubbBindingPlatform=Wayland
```

The Windows project reference brings in Vulkan shader compilation, so the Vulkan SDK and `glslc` are required even though the sample selects GDI at runtime. Wayland requires a Wayland session to run. Run Wayland from a local Wayland session with the native Linux runner; this sample change did not verify runtime behaviour.

## Build a package-only copy

To build a copy outside the checkout, set `GubbUsePackages=true`. This selects the package-owned `GubbForm` integration and removes the source project references and shared target import. Configure a feed containing the matched Gubb 0.8.1 Windows or Wayland package and its `Gubb.Build` compiler. The project pins that exact package version by default; change the pin only when using another matched kit. Package references are exact so the framework and form compiler stay together.

For example, from this directory:

```powershell
dotnet build ShippingBilling.Binding.csproj -p:GubbUsePackages=true -p:GubbBindingPlatform=Win32
```

The same `GubbUsePackages=true` switch with `GubbBindingPlatform=Wayland` selects the Wayland package route.

The generated binding helper is named by `BindingClass` on the active `GubbStarterForm` or `GubbForm` item in the project file. It is emitted beside the compiled form under the active `obj` directory and compiled into the application. Remove `BindingClass` when the root `data-gubb-model` and generated declarations are removed. HTML binding and C# errors point to their source lines; MSBuild preflight errors name the form, binding class or output path involved.

For a package-only consumer, copy this directory outside the checkout. It contains the project, form HTML and CSS, partial, and C# sources; the package supplies the form compiler. The source-checkout route remains the default.
