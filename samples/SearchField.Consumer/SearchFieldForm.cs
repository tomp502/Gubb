using Gubb.Compilation;
using Gubb.Controls;
using Gubb.CustomControls;
using Gubb.Hosting;
using Gubb.SearchField;

namespace Gubb.SearchField.Consumer;

internal sealed class SearchFieldForm : UiForm
{
    private readonly bool _showEditor;

    private static readonly IReadOnlyList<CompiledComponentRegistration> Components = Array.AsReadOnly(new[]
    {
        SearchField.ComponentRegistration,
        IndicatorButton.ComponentRegistration
    });

    internal SearchFieldForm()
        : this(showEditor: false) { }

    internal SearchFieldForm(bool showEditor)
        : base("Gubb.SearchField.Consumer.SearchFieldForm.gubb",
            new UiWindowOptions("SearchField component", 700, showEditor ? 520 : 380))
    {
        _showEditor = showEditor;
    }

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
        shipping.Submitted += (_, _) => result.Text = "Shipping search submitted.";
        orders.Submitted += (_, _) => result.Text = "Order search submitted.";
        shipping.Previous += (_, _) => result.Text = "Previous shipping result";
        shipping.Next += (_, _) => result.Text = "Next shipping result";
        orders.Previous += (_, _) => result.Text = "Previous order result";
        orders.Next += (_, _) => result.Text = "Next order result";
        indicator.Activated += (_, _) => indicatorState.Text = indicator.IsOn ? "Indicator is on" : "Indicator is off";

        if (_showEditor)
        {
            var editorPanel = new EditorPanel();
            editorPanel.Editor.Text = "First line\nSecond line";
            editorPanel.SaveButton.AfterClick += (_, _) =>
                result.Text = $"Editor contains {editorPanel.Editor.Text.Split('\n').Length} lines.";
            Instance.AddChild(editorPanel);
        }

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
