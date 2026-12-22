using Gubb.Hosting;

UiForm form = args.Contains("--component-layout-csharp", StringComparer.Ordinal)
    ? new Gubb.SearchField.Consumer.ComponentLayoutCSharpForm()
    : args.Contains("--component-layout", StringComparer.Ordinal)
        ? new Gubb.SearchField.Consumer.ComponentLayoutForm()
        : new Gubb.SearchField.Consumer.SearchFieldForm(
            args.Contains("--viewport-editor", StringComparer.Ordinal));
GubbApplication.Run(form);
