using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.QuoteForm.Mvvm;

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm() : base("Gubb.QuoteForm.Mvvm.QuoteForm.gubb", new UiWindowOptions("Quote form — MVVM", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        var viewModel = new QuoteViewModel();
        Own(QuoteFormView.Bind(Instance, viewModel));
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
