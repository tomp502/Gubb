using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class RichTextEditorFormSample
{
    private const string InitialText = "Rich text remains ordinary editable text. Bold ranges follow UTF-16 grapheme boundaries, so selection, caret movement, copy, cut and paste continue to use the existing TextEditor routes. This first paragraph wraps across several visual rows.\n\nThis second paragraph contains the combining-grapheme example cafe\u0301. Capture a snapshot, change the formatting or edit the words, then reload it to restore the saved text and bold ranges. The ordinary TextBox below remains a separate plain-text sibling and the document extends beyond the editor viewport.";
    private static readonly int BoldStart = InitialText.IndexOf("ordinary editable text", StringComparison.Ordinal);
    private readonly TextEditor _editor = TextEditor.CreateRichTextProof();
    private readonly Label _status = new() { Text = "Select text and toggle Bold, or change the typing style at the caret." };
    private RichTextDocumentSnapshot? _snapshot;
    private UiWindow? _window;

    internal UiRoot Root { get; } = new();

    internal RichTextEditorFormSample()
    {
        var title = new Label { Text = "Rich text editor geometry" };
        var toolbar = new UiElement();
        var toggleBold = new Button("Toggle Bold");
        var capture = new Button("Capture snapshot");
        var reload = new Button("Reload snapshot");
        var plainLabel = new Label { Text = "Ordinary TextBox" };
        var plain = new TextBox { Text = "This sibling uses the ordinary plain-text editor path." };

        _editor.WordWrap = true;
        _editor.ShowVerticalScrollBar = true;
        _editor.LoadRichTextDocument(new RichTextDocumentSnapshot(InitialText,
            [(BoldStart, "ordinary editable text".Length)]));
        toggleBold.Click += (_, _) =>
        {
            _editor.ToggleRichTextBold();
            UpdateStatus();
            if (_window is not null) _ = _window.TryFocus(_editor);
        };
        capture.Click += (_, _) =>
        {
            _snapshot = _editor.CaptureRichTextDocument();
            UpdateStatus("Snapshot captured");
        };
        reload.Click += (_, _) =>
        {
            if (_snapshot is null) { UpdateStatus("Capture a snapshot first"); return; }
            _editor.LoadRichTextDocument(_snapshot);
            UpdateStatus("Snapshot reloaded");
        };

        Style(title, 30, 18);
        Style(toolbar, 36, 13);
        toolbar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        toolbar.AddChild(toggleBold);
        toolbar.AddChild(capture);
        toolbar.AddChild(reload);
        Style(toggleBold, 32, 13);
        Style(capture, 32, 13);
        Style(reload, 32, 13);
        Style(_editor, 110, 15);
        _editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(640));
        Style(plainLabel, 24, 13);
        Style(plain, 38, 14);
        Style(_status, 30, 12);

        Root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        Root.AddChild(title);
        Root.AddChild(toolbar);
        Root.AddChild(_editor);
        Root.AddChild(plainLabel);
        Root.AddChild(plain);
        Root.AddChild(_status);
    }

    private void UpdateStatus(string? prefix = null)
    {
        string runs = string.Join(", ", _editor.RichTextBoldRuns.Select(run => $"{run.Start}+{run.Length}"));
        _status.Text = $"{prefix ?? "Bold ranges"}: {(runs.Length == 0 ? "none" : runs)}";
    }

    internal void AttachWindow(UiWindow window) => _window = window ?? throw new ArgumentNullException(nameof(window));

    private static void Style(UiElement element, double height, double fontSize)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(StyleProperties.FontSize, fontSize);
    }
}
