using System.ComponentModel;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.QuoteForm.Mvvm;

internal sealed class QuoteViewModel : INotifyPropertyChanged
{
    private string _quantityDraft = "1";
    private bool _addGiftWrap;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string QuantityDraft
    {
        get => _quantityDraft;
        set
        {
            if (StringComparer.Ordinal.Equals(_quantityDraft, value)) return;
            _quantityDraft = value;
            Changed(nameof(QuantityDraft));
            Changed(nameof(Result));
            Changed(nameof(TotalText));
            Changed(nameof(ValidationMessage));
        }
    }

    public bool AddGiftWrap
    {
        get => _addGiftWrap;
        set
        {
            if (_addGiftWrap == value) return;
            _addGiftWrap = value;
            Changed(nameof(AddGiftWrap));
            Changed(nameof(Result));
            Changed(nameof(TotalText));
            Changed(nameof(ValidationMessage));
        }
    }

    public QuoteResult Result => QuotePricing.Calculate(QuantityDraft, AddGiftWrap);
    public string TotalText => Result.TotalText;
    public string ValidationMessage => Result.ValidationMessage;
    public QuoteViewModel Self => this;

    internal void Reset()
    {
        QuantityDraft = "1";
        AddGiftWrap = false;
    }

    private void Changed(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm() : base("Gubb.QuoteForm.Mvvm.QuoteForm.gubb", new UiWindowOptions("Quote form — MVVM", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        var viewModel = new QuoteViewModel();
        IReadOnlyList<UiInstance> scopes = Instance.FindAll<UiInstance>("quote-fields");
        if (scopes.Count != 1)
            throw new InvalidOperationException($"Expected exactly one quote-fields partial instance, found {scopes.Count}.");
        UiInstance fields = scopes[0];
        Button reset = fields.Find<Button>("reset") ?? throw new InvalidOperationException("The quote Reset button is missing.");
        EventHandler resetHandler = (_, _) => viewModel.Reset();
        Own(() => reset.Click -= resetHandler);
        reset.Click += resetHandler;
        Own(QuoteFormBindings.Attach(Instance, viewModel));
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
