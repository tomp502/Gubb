using Gubb.Controls;
using Gubb.Hosting;
using Gubb.QuoteForm.Mvvm;
using Gubb.Ui;

namespace Gubb.QuoteForm.CSharp;

[GubbBindingsFor(typeof(QuoteViewModel))]
internal static partial class QuoteViewModelBindings { }

internal sealed class QuoteForm : UiForm
{
    internal QuoteForm()
        : base(new UiWindowOptions("Quote form — C#", 420, 360), CreateContent)
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var viewModel = new QuoteViewModel();

        TextBox quantity = GetControl<TextBox>("quantity");
        CheckBox giftWrap = GetControl<CheckBox>("gift-wrap");
        Label total = GetControl<Label>("total");
        Label validation = GetControl<Label>("validation");
        Button reset = GetControl<Button>("reset");

        Own(UiBinding.BindText(quantity, viewModel, QuoteViewModelBindings.QuantityDraft));
        Own(UiBinding.BindChecked(giftWrap, viewModel, QuoteViewModelBindings.AddGiftWrap));
        Own(UiBinding.BindOneWay(total, viewModel, QuoteViewModelBindings.TotalText,
            static (target, value) => target.Text = value));
        Own(UiBinding.BindOneWay(validation, viewModel, QuoteViewModelBindings.ValidationMessage,
            static (target, value) => target.Text = value));

        reset.Command = viewModel.ResetCommand;

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null)
            Own(testing);
    }

    private static UiInstance CreateContent()
    {
        var fields = new UiInstance { Id = "quote-fields", Tag = "div" };
        var title = new Label { Id = "title", Text = "Quote" };
        var quantityLabel = new Label { Id = "quantity-label", Text = "Quantity" };
        var quantity = new TextBox { Id = "quantity" };
        var giftWrap = new CheckBox { Id = "gift-wrap" };
        var giftWrapLabel = new Label { Id = "gift-wrap-label", Text = "Add gift wrap (£3)" };
        var total = new Label { Id = "total" };
        var validation = new Label { Id = "validation" };
        var reset = new Button("Reset") { Id = "reset" };

        quantityLabel.Target = quantity;
        giftWrapLabel.Target = giftWrap;
        foreach (Control control in new Control[]
        {
            title, quantityLabel, quantity, giftWrap, giftWrapLabel, total, validation, reset
        })
        {
            fields.AddChild(control);
        }

        return fields;
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new QuoteForm());
}
