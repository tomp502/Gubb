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
        const string resourceName = "Gubb.Playground.ComboBoxForm.combo-box-form.gubb";
        using var stream = typeof(ComboBoxFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The compiled ComboBox sample resource '{resourceName}' is missing.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        _prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["selection-changed"] = (sender, args) =>
            {
                var combo = sender as ComboBox ?? throw new InvalidOperationException("Selection change requires its ComboBox sender.");
                var selection = args as ComboBoxValueChangedEventArgs ?? throw new InvalidOperationException("Selection change requires its typed arguments.");
                var scope = FindScope(combo);
                var output = scope.Find<Label>("combo-box-selection") ?? throw new InvalidOperationException("Selection output is missing.");
                output.Text = $"Text: \"{selection.NewText}\"; SelectedIndex: {selection.NewSelectedIndex}";
                var dependentCombo = scope.Find<ComboBox>("combo-box-dependent") ?? throw new InvalidOperationException("Dependent ComboBox is missing.");
                var dependent = scope.Find<DropDownList>("combo-box-dependent-route") ?? throw new InvalidOperationException("Dependent route list is missing.");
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
        }, registry);
        try
        {
            ComboBox primary = _prepared.Instance.Find<ComboBox>("combo-box-primary")
                ?? throw new InvalidOperationException("The primary ComboBox is missing.");
            TextBox primaryEditor = primary.Children.OfType<TextBox>().Single();
            primaryEditor.Id = "combo-box-primary-editor";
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

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("ComboBox is not inside a compiled instance.");
    }
}
