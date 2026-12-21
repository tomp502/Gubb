# Calculator from a Qt Widgets Designer form

Open [calculator.ui](../Calculator/calculator.ui) in Qt Widgets Designer to
edit the form. The application uses the Gubb controls, state, handlers,
keyboard shortcuts and F6 theme cycle shared with the HTML Calculator.
Qt is only needed to use Designer.

From the repository root, build the source project with

    dotnet build samples/Calculator.Qt/Gubb.Calculator.Qt.csproj -c Release

The project builds Gubb.Qt.Compiler as a tool, registers it for .ui and
embeds Gubb.Calculator.Qt.calculator.gubb. Gubb.Build also compiles the
HTML instrument overlay. Run the Calculator with its default Qt-authored
form or choose the existing C# construction route with --ui csharp.

The form owns the four-column grid, expansion, margins, spacing, spans and
Tab order. Generated CSS uses :where() selectors with zero specificity.
Gubb.Build appends calculator-appearance.css. HTML and XAML instead import
that same appearance from calculator.css, which supplies their grid rules.
Click keys come from gubbClick, independently of the object names used to
find controls. See the [accepted subset](../../tools/Gubb.Qt.Compiler/README.md).

## Package example

Use a local feed containing matching versions of Gubb.Qt.Compiler and the
platform package. Copy Gubb.Calculator.Qt.csproj and QtProgram.cs into an
empty application directory. From the sibling Calculator directory copy
Program.cs, CalculatorState.cs, app.manifest, calculator-icon.png,
calculator.ui, calculator-appearance.css, calculator-instrument.html and
calculator-instrument.css beside them. Select the version explicitly.
For example, with the feed in the project-local NuGet configuration, run

    dotnet publish -c Release -r win-x64 --self-contained false -p:GubbPackageVersion=<version>

The compiler package supplies the tool under tools/net10.0. Its props file
sets GubbQtCompilerPath. The project explicitly registers that path as
trusted build code. Neither the tool nor its parser is referenced by the
running application.

To build the compiler against the portable SDK package, pass
-p:GubbCompilerSdkVersion=<sdk-version> when packing tools/Gubb.Qt.Compiler.
Omit the property to use source project references. The package route
uses the same public model, CSS operation and codec.

## Manual checks

Open a copy of the form in Designer, save it and rebuild. Check the display
and equals spans, Tab order, a mouse click followed by keyboard arithmetic
and the F6 appearance cycle in the running application. The headless checks
compare rendered control data and layout. They cannot establish how a
particular Designer version rewrites the file or verify native input.
