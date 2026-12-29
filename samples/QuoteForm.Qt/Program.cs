using Gubb.Hosting;
using Gubb.QuoteForm.Mvvm;
using Gubb.Ui;

namespace Gubb.QuoteForm.Qt;

internal sealed class QuoteForm : UiForm
{
    private readonly QuoteViewModel viewModel = new();

    internal QuoteForm() : base("Gubb.QuoteForm.Qt.QuoteForm.gubb", new UiWindowOptions("Quote form — Qt", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        Own(QuoteFormView.Bind(Instance, viewModel));
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
