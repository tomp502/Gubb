using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.QuoteForm.Direct;

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm() : base("Gubb.QuoteForm.Direct.QuoteForm.gubb", new UiWindowOptions("Quote form — Direct", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        IReadOnlyList<UiInstance> scopes = Instance.FindAll<UiInstance>("quote-fields");
        if (scopes.Count != 1)
            throw new InvalidOperationException($"Expected exactly one quote-fields partial instance, found {scopes.Count}.");
        UiInstance fields = scopes[0];
        TextBox quantity = fields.Find<TextBox>("quantity") ?? throw new InvalidOperationException("The quote quantity field is missing.");
        CheckBox giftWrap = fields.Find<CheckBox>("gift-wrap") ?? throw new InvalidOperationException("The gift-wrap choice is missing.");
        Label total = fields.Find<Label>("total") ?? throw new InvalidOperationException("The quote total is missing.");
        Label validation = fields.Find<Label>("validation") ?? throw new InvalidOperationException("The quote validation label is missing.");
        Button reset = fields.Find<Button>("reset") ?? throw new InvalidOperationException("The quote Reset button is missing.");

        void Refresh()
        {
            QuoteResult result = QuotePricing.Calculate(quantity.Text, giftWrap.IsChecked);
            total.Text = result.TotalText;
            validation.Text = result.ValidationMessage;
        }

        quantity.TextChanged += (_, _) => Refresh();
        giftWrap.CheckedChanged += (_, _) => Refresh();
        reset.Click += (_, _) =>
        {
            quantity.Text = "1";
            giftWrap.IsChecked = false;
            Refresh();
        };
        Refresh();
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
