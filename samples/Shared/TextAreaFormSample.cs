using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class TextAreaFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal TextAreaFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        const string resourceName = "Gubb.Playground.TextArea.text-area.gubb";
        using var stream = typeof(TextAreaFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The textarea sample resource '{resourceName}' is missing.");
        var description = CompiledUiCodec.Read(stream, registry);
        _prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["read-notes"] = (sender, _) =>
            {
                var button = sender as UiElement ?? throw new InvalidOperationException("Read requires its sender.");
                var scope = FindScope(button);
                var notes = scope.Find<TextEditor>("notes") ?? throw new InvalidOperationException("Notes editor is missing from this scope.");
                var includeArchived = scope.Find<CheckBox>("include-archived") ?? throw new InvalidOperationException("Include archived note checkbox is missing from this scope.");
                var archived = scope.Find<TextEditor>("locked-notes") ?? throw new InvalidOperationException("Archived note is missing from this scope.");
                var recordId = scope.Find<TextBox>("record-id") ?? throw new InvalidOperationException("Record ID field is missing from this scope.");
                var status = scope.Find<Label>("status") ?? throw new InvalidOperationException("Status label is missing from this scope.");
                string text = notes.Text;
                string archivedText = includeArchived.IsChecked ? $"; archived note: {archived.Text.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ")}" : string.Empty;
                status.Text = $"Record {recordId.Text}; read {text.Length} UTF-16 code units: {text.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ")}{archivedText}";
            }
        }, registry);
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_prepared.Instance);
    }

    public void Dispose() => _prepared.Dispose();

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("Button is not inside a compiled instance.");
    }
}
