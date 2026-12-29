using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ComboBoxFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal ComboBoxFormSample()
    {
        ComboBoxFormControls? controls = null;
        _prepared = CompiledUiLoader.Prepare("combo-box-form.gubb", new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["selection-changed"] = (_, args) =>
            {
                var selection = args as ComboBoxValueChangedEventArgs ?? throw new InvalidOperationException("Selection change requires its typed arguments.");
                ComboBoxFormControls form = controls
                    ?? throw new InvalidOperationException("The ComboBox controls are not prepared.");
                Label output = form.ComboBoxSelection;
                output.Text = $"Text: \"{selection.NewText}\"; SelectedIndex: {selection.NewSelectedIndex}";
                ComboBox dependentCombo = form.ComboBoxDependent;
                DropDownList dependent = form.ComboBoxDependentRoute;
                if (selection.NewSelectedIndex < 0)
                {
                    if (!dependentCombo.ReplaceItems(["Choose a source first"], selectedIndex: -1)) return;
                    dependentCombo.Text = string.Empty;
                    if (!dependent.ReplaceOptions([new DropDownOption("Choose a source first", string.Empty)], selectedIndex: 0)) return;
                    return;
                }
                string prefix = selection.NewSelectedIndex % 2 == 0 ? "North" : "South";
                dependentCombo.ReplaceItems([$"{prefix} depot", $"{prefix} terminal"], selectedIndex: 0);
                dependent.ReplaceOptions(
                    [new DropDownOption($"{prefix} route A", $"{prefix}-A"), new DropDownOption($"{prefix} route B", $"{prefix}-B")],
                    selectedIndex: 0);
            }
        }, assembly: typeof(ComboBoxFormSample).Assembly);
        try
        {
            controls = new ComboBoxFormControls(_prepared.Instance);
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);
        }
        catch
        {
            _prepared.Dispose();
            throw;
        }
    }

    public void Dispose() => _prepared.Dispose();

}
