using Gubb.Compilation;
using Gubb.Controls;
using Gubb.CustomControls;
using Gubb.Hosting;
using Gubb.SearchField;

namespace Gubb.SearchField.Consumer;

internal sealed class SearchFieldForm : UiForm
{
    private static readonly IReadOnlyList<CompiledComponentRegistration> Components = Array.AsReadOnly(new[]
    {
        new CompiledComponentRegistration("example.search-field", static () => new SearchField(), SearchField.DefaultStyleSheets),
        new CompiledComponentRegistration("example.indicator-button", static () => new IndicatorButton(), IndicatorButton.DefaultStyleSheets)
    });

    internal SearchFieldForm()
        : base("Gubb.SearchField.Consumer.SearchFieldForm.gubb", new UiWindowOptions("SearchField component", 700, 380)) { }

    protected override IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() => Components;

    protected override void OnLoad(UiWindow window)
    {
        SearchField shipping = GetControl<SearchField>("shipping-search");
        SearchField orders = GetControl<SearchField>("orders-search");
        Label result = GetControl<Label>("result");
        IndicatorButton indicator = GetControl<IndicatorButton>("indicator");
        Label indicatorState = GetControl<Label>("indicator-state");
        shipping.Query = "Contoso delivery";
        orders.Query = "Open orders";
        shipping.Submitted += (_, _) => result.Text = $"Shipping search: {shipping.Query}";
        orders.Submitted += (_, _) => result.Text = $"Order search: {orders.Query}";
        shipping.Previous += (_, _) => result.Text = "Previous shipping result";
        shipping.Next += (_, _) => result.Text = "Next shipping result";
        orders.Previous += (_, _) => result.Text = "Previous order result";
        orders.Next += (_, _) => result.Text = "Next order result";
        indicator.Activated += (_, _) => indicatorState.Text = indicator.IsOn ? "Indicator is on" : "Indicator is off";
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
