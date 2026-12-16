using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class RichTextViewFormSample
{
    private static readonly RgbColor Blue = new(105, 190, 255);
    private static readonly RgbColor Gold = new(255, 195, 95);
    private readonly RichTextView _view;
    private readonly Label _status;
    private bool _alternate;
    private bool _narrow;

    internal UiRoot Root { get; } = new();

    internal RichTextViewFormSample()
    {
        var title = new Label { Text = "Read-only rich text view" };
        _view = new RichTextView(FirstRuns());
        var replace = new Button("Replace paragraph");
        var width = new Button("Toggle paragraph width");
        _status = new Label { Text = "One paragraph · scroll vertically · toggle width to change wrapping" };
        Style(title, 34, 20);
        Style(_view, 200, 16);
        Style(replace, 38, 14);
        Style(width, 38, 14);
        Style(_status, 30, 12);
        replace.Click += (_, _) =>
        {
            _alternate = !_alternate;
            _view.SetRuns(_alternate ? SecondRuns() : FirstRuns());
            _status.Text = $"Replaced paragraph with {_view.Runs.Count} copied runs";
        };
        width.Click += (_, _) =>
        {
            _narrow = !_narrow;
            _view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_narrow ? 320 : 480));
            _status.Text = $"Paragraph width: {(_narrow ? 320 : 480)} logical pixels · toggle width to change wrapping";
        };
        Root.AddChild(title);
        Root.AddChild(_view);
        Root.AddChild(replace);
        Root.AddChild(width);
        Root.AddChild(_status);
    }

    private static RichTextRun[] FirstRuns() =>
    [
        new("RichTextView presents ", Blue, 18),
        new("one formatted paragraph in a vertical scroll viewport. "),
        new("This run inherits ", Gold),
        new("the surrounding font size and foreground unless a run supplies an override. "),
        new("Toggle the view width between 480 and 320 logical pixels to see the paragraph wrap differently. ", null, 14),
        new("Longer content continues below the viewport so wheel input and the scrollbar can move through the same paragraph. "),
        new("It displays text without editing, selection or clipboard support. ", Blue),
        new("The paragraph is deliberately long enough to overflow the 200 pixel viewport at the default width. "),
        new("Replace paragraph swaps this complete run snapshot for another one. The content remains one paragraph even when a sentence crosses a run boundary, and the inline spans keep their own optional colour and font size. This sample uses ordinary spaces and Western text so the visible line breaks are easy to compare at both widths. Scrolling moves the viewport over the existing content; it does not edit or split the paragraph. Use the width button to return to the original 480 pixel layout after inspecting the narrower view. The second paragraph has the same overall shape but different wording and style positions, so replacement also shows that each run snapshot can describe a different arrangement.")
    ];

    private static RichTextRun[] SecondRuns() =>
    [
        new("Replacement paragraph: ", Gold, 18),
        new("SetRuns copies its input before replacing the displayed content. "),
        new("These differently styled runs still form one wrapping paragraph. ", Blue),
        new("The default style comes from the surrounding view, and only the values specified on a run override it. "),
        new("Scroll through this longer passage to reach the remaining text. "),
        new("This view is a read-only text presentation; it has no text selection, copy command or document model. ", null, 14),
        new("Use the width button to inspect line wrapping, then replace the paragraph again. Both widths keep the same viewport height, so this passage continues below the visible area and can be read by scrolling. Its spans remain inline parts of one paragraph rather than separate rows. The blue text changes foreground, the gold heading changes both foreground and size, and the final run inherits from the view. No input field is involved: these values describe displayed text supplied by the application. Replacing this run set preserves the view and viewport composition while new lines are laid out for the new content. Toggle back to 480 logical pixels to compare the wider wrapping, then scroll to the end of the paragraph. The retained view still represents the supplied text as one continuous reading passage, with the run order visible in the sequence of words. Its fixed viewport leaves enough text below the fold to use either the wheel or the existing vertical scrollbar.")
    ];

    private static void Style(UiElement element, double height, double fontSize)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(StyleProperties.FontSize, fontSize);
    }
}
