using Gubb.Notifications;

namespace Gubb.QuoteForm.Mvvm;

[NotifyChanges]
internal sealed partial class QuoteViewModel
{
    [Notify]
    public partial string QuantityDraft { get; set; } = "1";

    [Notify]
    public partial bool AddGiftWrap { get; set; }

    [DependsOn(nameof(QuantityDraft), nameof(AddGiftWrap))]
    public QuoteResult Result => QuotePricing.Calculate(QuantityDraft, AddGiftWrap);

    [DependsOn(nameof(Result))]
    public string TotalText => Result.TotalText;

    [DependsOn(nameof(Result))]
    public string ValidationMessage => Result.ValidationMessage;

    public QuoteViewModel Self => this;

    [Command]
    private void Reset()
    {
        QuantityDraft = "1";
        AddGiftWrap = false;
    }
}

[GubbBindingsFor(typeof(QuoteViewModel))]
internal static partial class QuoteViewModelBindings { }
