using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.QuoteForm.Mvc;

internal sealed class QuoteView : IDisposable
{
    private readonly TextBox _quantity;
    private readonly CheckBox _giftWrap;
    private readonly Label _total;
    private readonly Label _validation;
    private readonly Button _reset;

    internal event EventHandler? DraftChanged;
    internal event EventHandler? GiftWrapChanged;
    internal event EventHandler? ResetRequested;

    internal QuoteView(TextBox quantity, CheckBox giftWrap, Label total, Label validation, Button reset)
    {
        _quantity = quantity;
        _giftWrap = giftWrap;
        _total = total;
        _validation = validation;
        _reset = reset;
        _quantity.TextChanged += OnDraftChanged;
        _giftWrap.CheckedChanged += OnGiftWrapChanged;
        _reset.Click += OnReset;
    }

    internal string QuantityDraft => _quantity.Text;
    internal bool AddGiftWrap => _giftWrap.IsChecked;

    internal void Show(QuoteResult result)
    {
        _total.Text = result.TotalText;
        _validation.Text = result.ValidationMessage;
    }

    internal void SetDraft(string quantity, bool addGiftWrap)
    {
        _quantity.Text = quantity;
        _giftWrap.IsChecked = addGiftWrap;
    }

    public void Dispose()
    {
        _quantity.TextChanged -= OnDraftChanged;
        _giftWrap.CheckedChanged -= OnGiftWrapChanged;
        _reset.Click -= OnReset;
    }

    private void OnDraftChanged(object? sender, EventArgs args) => DraftChanged?.Invoke(this, EventArgs.Empty);
    private void OnGiftWrapChanged(object? sender, CheckBoxCheckedChangedEventArgs args) => GiftWrapChanged?.Invoke(this, EventArgs.Empty);
    private void OnReset(object? sender, EventArgs args) => ResetRequested?.Invoke(this, EventArgs.Empty);
}

internal sealed class QuoteController : IDisposable
{
    private readonly QuoteView _view;
    private readonly QuoteOrder _model = new();

    internal QuoteController(QuoteView view)
    {
        _view = view;
        _view.DraftChanged += OnChanged;
        _view.GiftWrapChanged += OnChanged;
        _view.ResetRequested += OnReset;
        Update();
    }

    public void Dispose()
    {
        _view.DraftChanged -= OnChanged;
        _view.GiftWrapChanged -= OnChanged;
        _view.ResetRequested -= OnReset;
    }

    private void OnChanged(object? sender, EventArgs args)
    {
        Update();
    }

    private void OnReset(object? sender, EventArgs args)
    {
        _model.Reset();
        _view.SetDraft(_model.QuantityDraft, _model.AddGiftWrap);
        _view.Show(_model.Result);
    }

    private void Update()
    {
        _model.QuantityDraft = _view.QuantityDraft;
        _model.AddGiftWrap = _view.AddGiftWrap;
        _view.Show(_model.Result);
    }
}

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm() : base("Gubb.QuoteForm.Mvc.QuoteForm.gubb", new UiWindowOptions("Quote form — MVC", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        IReadOnlyList<UiInstance> scopes = Instance.FindAll<UiInstance>("quote-fields");
        if (scopes.Count != 1)
            throw new InvalidOperationException($"Expected exactly one quote-fields partial instance, found {scopes.Count}.");
        UiInstance fields = scopes[0];
        QuoteView view = Own(new QuoteView(
            fields.Find<TextBox>("quantity") ?? throw new InvalidOperationException("The quote quantity field is missing."),
            fields.Find<CheckBox>("gift-wrap") ?? throw new InvalidOperationException("The gift-wrap choice is missing."),
            fields.Find<Label>("total") ?? throw new InvalidOperationException("The quote total is missing."),
            fields.Find<Label>("validation") ?? throw new InvalidOperationException("The quote validation label is missing."),
            fields.Find<Button>("reset") ?? throw new InvalidOperationException("The quote Reset button is missing.")));
        Own(new QuoteController(view));
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
