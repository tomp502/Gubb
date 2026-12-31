using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.QuoteForm.Direct;

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm() : base("QuoteForm.gubb", new UiWindowOptions("Quote form — Direct", 420, 340)) { }

    protected override void OnLoad(UiWindow window)
    {
        // The include has its own scope for the field IDs.
        IReadOnlyList<UiInstance> scopes = Instance.FindAll<UiInstance>("quote-fields");
        if (scopes.Count != 1)
            throw new InvalidOperationException($"Expected exactly one quote-fields instance, found {scopes.Count}.");
        UiInstance fields = scopes[0];

        T FindField<T>(string id, string description) where T : UiElement =>
            fields.Find<T>(id) ?? throw new InvalidOperationException($"The {description} is missing.");

        TextBox quantity = FindField<TextBox>("quantity", "quote quantity field");
        CheckBox giftWrap = FindField<CheckBox>("gift-wrap", "gift-wrap choice");
        Label total = FindField<Label>("total", "quote total");
        Label validation = FindField<Label>("validation", "quote validation label");
        Button reset = FindField<Button>("reset", "quote Reset button");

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
