using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class CssTransitionsFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal CssTransitionsFormSample()
    {
        const string resourceName = "Gubb.Playground.CssTransitions.css-transitions.html";
        using var stream = typeof(CssTransitionsFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The CSS transitions sample resource '{resourceName}' is missing.");
        using var reader = new StreamReader(stream);
        CompiledUiDescription description = HtmlUiCompiler.Compile(reader.ReadToEnd(), "css-transitions.html");
        bool saved = false;
        _prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["toggle-save"] = (sender, _) =>
            {
                if (sender is not Button button) throw new InvalidOperationException("The save action requires its Button sender.");
                UiInstance scope = FindScope(button);
                Label status = scope.Find<Label>("save-status") ?? throw new InvalidOperationException("The save status label is missing.");
                saved = !saved;
                if (saved)
                {
                    status.AddClass("saved");
                    status.Text = "Saved";
                    button.Caption = "Reset save status";
                }
                else
                {
                    status.RemoveClass("saved");
                    status.Text = "Ready";
                    button.Caption = "Play save status";
                }
            }
        });
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_prepared.Instance);
    }

    public void Dispose() => _prepared.Dispose();

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("The save action is not inside a compiled UI instance.");
    }
}
