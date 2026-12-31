# Quote form examples

Start with Direct and MVVM to see the same edit handled by C# events and by generated bindings. Both HTML forms include [QuoteFields.html](../Shared/QuoteForm/QuoteFields.html) and share [QuoteForm.css](../Shared/QuoteForm/QuoteForm.css).

The two include sites are side by side:

```html
<!-- QuoteForm.Direct.html -->
<div id="quote-fields" gubb-include="QuoteFields.html"></div>

<!-- QuoteForm.Mvvm.html -->
<div id="quote-fields" gubb-include="QuoteFields.html" gubb-bind-model="Self"></div>
```

`QuoteFields.html` declares the field and result bindings, including
`ResetCommand`. Direct includes those bindings as markup but uses ordinary C#
events and does not attach them. MVVM supplies `Self` as the included form's
model and calls `QuoteFormView.Bind` to attach the generated bindings.

[![Quote form with gift wrap selected and a £33 total](../../docs/assets/screenshots/63-quote-bound.png)](../../docs/assets/screenshots/63-quote-bound.png)

## Run from the repository root

Use the .NET 10 SDK and a working Vulkan driver on Windows or in a Linux
Wayland session. See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/QuoteForm.Direct
dotnet run --project samples/QuoteForm.Mvvm
```

## Follow the same edit in Direct and MVVM

In each app, replace the quantity with `2` and select **Add gift wrap**.
The total changes to `Total: £23.00`. Clear the quantity. The total clears
and the form asks for a whole quantity from 1 to 99. Click **Reset** to
restore 1, gift wrap off and `Total: £10.00`.

- **Direct.** Start at `OnLoad` in [Program.cs](../QuoteForm.Direct/Program.cs).
  From the loaded form's `Instance`, it finds the `quote-fields` partial
  and looks up the controls inside it by ID. `TextChanged` and
  `CheckedChanged` call `Refresh`, which reads both inputs, calls
  `QuotePricing.Calculate` and writes the total and validation labels.
  Reset sets the controls directly, so their change events do the refresh.
- **MVVM.** Start at `OnLoad` in [Program.cs](../QuoteForm.Mvvm/Program.cs).
  `gubb-bind-model="Self"` passes the same `QuoteViewModel` to the included
  fields. The build generates `QuoteFormView.Bind` to attach the bindings
  to the loaded `Instance`, and `Own` detaches them when the form closes.
  `bind-value="QuantityDraft"` copies each edit to the model as text, so
  it can hold an empty or invalid draft. `[Notify]` and `[DependsOn]` in
  [QuoteViewModel.cs](../Shared/QuoteForm/QuoteViewModel.cs) tell the
  generator which changes must refresh `Result`, `TotalText` and
  `ValidationMessage`. The `bind-text` attributes put those values on
  screen. `[Command]` generates `ResetCommand` from `Reset`, so the bound
  button calls it and both inputs update from the model.

Direct keeps the path in one handler. MVVM lets a change made by Reset
or by the user follow the same notification path, at the cost of markup
bindings and a model with declared dependencies. The optional UiPilot
connection follows the application setup in both entry points.

Try changing `10m` to `12m` in
[QuotePricing.cs](../Shared/QuoteForm/QuotePricing.cs). Run both projects
again. Enter quantity 2 and select gift wrap. Both should now show
`Total: £27.00`.

## Compare the other routes

```sh
dotnet run --project samples/QuoteForm.Direct -p:GubbSampleMarkup=xaml
dotnet run --project samples/QuoteForm.Mvvm -p:GubbSampleMarkup=xaml
dotnet run --project samples/QuoteForm.Mvc
dotnet run --project samples/QuoteForm.CSharp
dotnet run --project samples/QuoteForm.Qt
```

The [Qt form guide](../QuoteForm.Qt/README.md) describes its Designer input.

| Project | Form and code | What the route demonstrates |
| --- | --- | --- |
| [Direct](../QuoteForm.Direct/Gubb.QuoteForm.Direct.csproj) | [HTML](../Shared/QuoteForm/QuoteForm.Direct.html), [XAML](../Shared/QuoteForm/QuoteForm.Direct.xaml), [Program.cs](../QuoteForm.Direct/Program.cs) | C# event handlers read the controls, call `QuotePricing.Calculate`, and update the total and validation labels. |
| [MVC](../QuoteForm.Mvc/Gubb.QuoteForm.Mvc.csproj) | [HTML](../Shared/QuoteForm/QuoteForm.Mvc.html), [Program.cs](../QuoteForm.Mvc/Program.cs) | `QuoteView` reports input changes to `QuoteController`, which updates a plain C# `QuoteOrder` and shows its result. This project has no XAML route. |
| [MVVM](../QuoteForm.Mvvm/Gubb.QuoteForm.Mvvm.csproj) | [HTML](../Shared/QuoteForm/QuoteForm.Mvvm.html), [XAML](../Shared/QuoteForm/QuoteForm.Mvvm.xaml), [bindings](../Shared/QuoteForm/QuoteFields.Mvvm.xaml), [Program.cs](../QuoteForm.Mvvm/Program.cs) | Generated `QuoteFormView` connects the inputs, calculated labels and Reset command to the model. |
| [C#](../QuoteForm.CSharp/Gubb.QuoteForm.CSharp.csproj) | [Program.cs](../QuoteForm.CSharp/Program.cs) | `CreateContent` builds the controls in C#. `QuoteViewModelBindings` supplies typed properties to `UiBinding`; the Reset button executes the model command. |
| [Qt form](../QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj) | [QuoteForm.Qt.ui](../Shared/QuoteForm/QuoteForm.Qt.ui), [Program.cs](../QuoteForm.Qt/Program.cs) | `Gubb.Qt.Compiler` converts the Designer form. It binds inputs, calculated labels and Reset to the same generated model properties and command as MVVM. Qt Designer is optional. |

All routes share [QuotePricing.cs](../Shared/QuoteForm/QuotePricing.cs). The MVVM, C# and Qt routes also use the generated notifications and Reset command on `QuoteViewModel` in [QuoteViewModel.cs](../Shared/QuoteForm/QuoteViewModel.cs). The C# route uses `QuoteViewModelBindings` for its typed source properties.
