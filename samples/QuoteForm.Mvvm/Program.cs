using Gubb.Hosting;

namespace Gubb.QuoteForm.Mvvm;

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm() : base("QuoteForm.gubb", new UiWindowOptions("Quote form — MVVM", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        var viewModel = new QuoteViewModel();
        // The generated binding observes this model until the form closes.
        Own(QuoteFormView.Bind(Instance, viewModel));

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
