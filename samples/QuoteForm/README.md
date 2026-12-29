# Quote form examples

Five projects show the same quote calculation through event handling, an MVC-style controller, model binding and C# control construction. The HTML versions share fields in [QuoteFields.html](../Shared/QuoteForm/QuoteFields.html) and styling in [QuoteForm.css](../Shared/QuoteForm/QuoteForm.css). Quantity starts at 1, gift wrap is off, and Reset restores both. A quantity of 2 with gift wrap gives `Total: £23.00`. Invalid or unfinished input clears the total and displays a validation message.

[![Quote form with gift wrap selected and a £33 total](../../docs/assets/screenshots/63-quote-bound.png)](../../docs/assets/screenshots/63-quote-bound.png)

## Run from the repository root

Use the .NET 10 SDK on Windows or in a Linux Wayland session with Vulkan.
The source build needs `glslc` on `PATH` or via `VULKAN_SDK`. Choose
one command below. Direct and MVVM each offer HTML and XAML.

```sh
dotnet run --project samples/QuoteForm.Direct
dotnet run --project samples/QuoteForm.Direct -p:GubbSampleMarkup=xaml
dotnet run --project samples/QuoteForm.Mvc
dotnet run --project samples/QuoteForm.Mvvm
dotnet run --project samples/QuoteForm.Mvvm -p:GubbSampleMarkup=xaml
dotnet run --project samples/QuoteForm.CSharp
dotnet run --project samples/QuoteForm.Qt
```

The [Qt form guide](../QuoteForm.Qt/README.md) describes its Designer input.

## Where the calculation meets the form

| Project | Form and code | What the route demonstrates |
| --- | --- | --- |
| [Direct](../QuoteForm.Direct/Gubb.QuoteForm.Direct.csproj) | [HTML](../Shared/QuoteForm/QuoteForm.Direct.html), [XAML](../Shared/QuoteForm/QuoteForm.Direct.xaml), [Program.cs](../QuoteForm.Direct/Program.cs) | C# event handlers read the controls, call `QuotePricing.Calculate`, and update the total and validation labels. |
| [MVC](../QuoteForm.Mvc/Gubb.QuoteForm.Mvc.csproj) | [HTML](../Shared/QuoteForm/QuoteForm.Mvc.html), [Program.cs](../QuoteForm.Mvc/Program.cs) | `QuoteView` reports input changes to `QuoteController`, which updates a plain C# `QuoteOrder` and shows its result. This project has no XAML route. |
| [MVVM](../QuoteForm.Mvvm/Gubb.QuoteForm.Mvvm.csproj) | [HTML](../Shared/QuoteForm/QuoteForm.Mvvm.html), [XAML](../Shared/QuoteForm/QuoteForm.Mvvm.xaml), [bindings](../Shared/QuoteForm/QuoteFields.Mvvm.xaml), [Program.cs](../QuoteForm.Mvvm/Program.cs) | Generated `QuoteFormView` connects the inputs, calculated labels and Reset command to the model. |
| [C#](../QuoteForm.CSharp/Gubb.QuoteForm.CSharp.csproj) | [Program.cs](../QuoteForm.CSharp/Program.cs) | `CreateContent` builds the controls in C#. `QuoteViewModelBindings` supplies typed properties to `UiBinding`; the Reset button executes the model command. |
| [Qt form](../QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj) | [QuoteForm.Qt.ui](../Shared/QuoteForm/QuoteForm.Qt.ui), [Program.cs](../QuoteForm.Qt/Program.cs) | `Gubb.Qt.Compiler` converts the Designer form. It binds inputs, calculated labels and Reset to the same generated model properties and command as MVVM. Qt Designer is optional. |

All routes share [QuotePricing.cs](../Shared/QuoteForm/QuotePricing.cs). The MVVM, C# and Qt routes also use the generated notifications and Reset command on `QuoteViewModel` in [QuoteViewModel.cs](../Shared/QuoteForm/QuoteViewModel.cs). The C# route uses `QuoteViewModelBindings` for its typed source properties.
