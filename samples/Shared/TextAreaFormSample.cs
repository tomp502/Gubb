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
        TextAreaControls? controls = null;
        _prepared = CompiledUiLoader.Prepare("text-area.gubb", new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["read-notes"] = (_, _) =>
            {
                TextAreaControls form = controls
                    ?? throw new InvalidOperationException("The TextArea controls are not prepared.");
                TextEditor notes = form.Notes;
                CheckBox includeArchived = form.IncludeArchived;
                TextEditor archived = form.LockedNotes;
                TextBox recordId = form.RecordId;
                Label status = form.Status;
                string text = notes.Text;
                string archivedText = includeArchived.IsChecked ? $"; archived note: {archived.Text.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ")}" : string.Empty;
                status.Text = $"Record {recordId.Text}; read {text.Length} UTF-16 code units: {text.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ")}{archivedText}";
            }
        }, assembly: typeof(TextAreaFormSample).Assembly);
        controls = new TextAreaControls(_prepared.Instance);
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_prepared.Instance);
    }

    public void Dispose() => _prepared.Dispose();
}
