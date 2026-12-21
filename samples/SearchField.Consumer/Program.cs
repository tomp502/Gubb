using Gubb.Hosting;

GubbApplication.Run(new Gubb.SearchField.Consumer.SearchFieldForm(
    args.Contains("--viewport-editor", StringComparer.Ordinal)));
