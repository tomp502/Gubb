using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class CssBlurFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal CssBlurFormSample()
    {
        const string resourceName = "Gubb.Playground.CssBlur.css-blur.html";
        using var stream = typeof(CssBlurFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The CSS blur sample resource '{resourceName}' is missing.");
        using var reader = new StreamReader(stream);
        CompiledUiDescription description = HtmlUiCompiler.Compile(reader.ReadToEnd(), "css-blur.html");
        string activeMode = "Backdrop";
        bool atEdge = false;
        bool largePanel = false;
        UiElement? panel = null;
        Label? status = null;

        void UpdateStatus() => status!.Text =
            $"{activeMode} | {(atEdge ? "edge" : "centre")} | {(largePanel ? "large" : "compact")}";

        void SetMode(string? modeClass)
        {
            panel!.RemoveClass("control-mode");
            panel.RemoveClass("backdrop-mode");
            if (modeClass is not null) panel.AddClass(modeClass);
        }

        _prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["control-blur"] = (_, _) =>
            {
                activeMode = "Control";
                SetMode("control-mode");
                UpdateStatus();
            },
            ["backdrop-blur"] = (_, _) =>
            {
                activeMode = "Backdrop";
                SetMode("backdrop-mode");
                UpdateStatus();
            },
            ["blur-off"] = (_, _) =>
            {
                activeMode = "Off";
                SetMode(null);
                UpdateStatus();
            },
            ["move-edge"] = (sender, _) =>
            {
                atEdge = !atEdge;
                if (atEdge) panel!.AddClass("edge-position");
                else panel!.RemoveClass("edge-position");
                if (sender is Button button) button.Caption = atEdge ? "Restore" : "Move edge";
                UpdateStatus();
            },
            ["resize-panel"] = (sender, _) =>
            {
                largePanel = !largePanel;
                if (largePanel) panel!.AddClass("large-panel");
                else panel!.RemoveClass("large-panel");
                if (sender is Button button) button.Caption = largePanel ? "Shrink" : "Resize";
                UpdateStatus();
            }
        });

        panel = _prepared.Instance.Find<UiElement>("blur-panel")
            ?? throw new InvalidOperationException("The CSS blur panel is missing.");
        status = _prepared.Instance.Find<Label>("blur-status")
            ?? throw new InvalidOperationException("The CSS blur status label is missing.");
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_prepared.Instance);
        UpdateStatus();
    }

    public void Dispose() => _prepared.Dispose();
}
