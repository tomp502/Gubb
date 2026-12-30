using Gubb.Hosting;
using Gubb.Junction;

UiForm form = args.Contains("--junction-csharp", StringComparer.Ordinal)
    ? new JunctionCSharpForm()
    : new JunctionForm();
GubbApplication.Run(form);
