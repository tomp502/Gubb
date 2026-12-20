using System.ComponentModel;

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
