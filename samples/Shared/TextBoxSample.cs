using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Playground;

internal sealed class TextBoxSample
{
    internal TextBox TextBox { get; }
    internal TextBox CenteredTextBox { get; }
    internal TextBox RightAlignedTextBox { get; }
    internal Button ReadButton { get; }
    internal Button SelectButton { get; }
    internal Button ReplaceButton { get; }
    internal IReadOnlyList<ControlPlacement> Placements { get; }

    internal TextBoxSample()
    {
        TextBox = new TextBox { Text = "Latin words, punctuation, and spaces" };
        CenteredTextBox = new TextBox { Text = "Centre aligned" };
        CenteredTextBox.InlineStyle.Set(StyleProperties.TextAlign, StyleValue<TextAlignment>.From(TextAlignment.Center));
        RightAlignedTextBox = new TextBox { Text = "Right aligned" };
        RightAlignedTextBox.InlineStyle.Set(StyleProperties.TextAlign, StyleValue<TextAlignment>.From(TextAlignment.Right));
        ReadButton = new Button("Read Text");
        SelectButton = new Button("Select first word");
        ReplaceButton = new Button("Replace selection");
        var echo = new Label
        {
            Text = "Ctrl+arrows and deletion; Shift selects. Ctrl+Home/End goes to either end.",
            FontSize = 18
        };
        var selection = new Label
        {
            Text = $"Selection: {TextBox.SelectionStart} + {TextBox.SelectionLength}",
            FontSize = 18
        };
        ReadButton.Click += (_, _) =>
        {
            echo.Text = TextBox.Text;
            selection.Text = $"Selection: {TextBox.SelectionStart} + {TextBox.SelectionLength}";
        };
        SelectButton.Click += (_, _) =>
        {
            string text = TextBox.Text;
            int end = text.Length;
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (!element.Contains(' ')) continue;
                end = elements.ElementIndex;
                break;
            }
            TextBox.Select(0, end);
            selection.Text = $"Selection: {TextBox.SelectionStart} + {TextBox.SelectionLength}";
        };
        ReplaceButton.Click += (_, _) =>
        {
            TextBox.ReplaceSelection("Gubb");
            selection.Text = $"Selection: {TextBox.SelectionStart} + {TextBox.SelectionLength}";
        };
        TextBox.TextChanged += (_, _) => selection.Text = $"Selection: {TextBox.SelectionStart} + {TextBox.SelectionLength}";
        TextBox.OperationFailed += (_, args) => echo.Text = args.Message;
        Placements = Array.AsReadOnly<ControlPlacement>(
        [
            new(TextBox, new LogicalBounds(24, 24, 600, 52)),
            new(CenteredTextBox, new LogicalBounds(24, 88, 600, 52)),
            new(RightAlignedTextBox, new LogicalBounds(24, 152, 600, 52)),
            new(ReadButton, new LogicalBounds(24, 224, 220, 48)),
            new(SelectButton, new LogicalBounds(256, 224, 220, 48)),
            new(ReplaceButton, new LogicalBounds(488, 224, 220, 48)),
            new(selection, new LogicalBounds(24, 280, 360, 40)),
            new(echo, new LogicalBounds(24, 328, 720, 48))
        ]);
    }
}
