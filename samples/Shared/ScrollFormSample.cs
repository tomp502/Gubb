using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ScrollFormSample
{
    private readonly UiElement _content = new();
    private readonly UiElement _lastParagraph = Paragraph("The final section contains enough text to demonstrate how a content change recalculates the scroll range. Shortening this paragraph keeps the same controls and paragraph attached while removing most of its wrapped lines. Restore it to bring the full range back.");
    private readonly ScrollViewport _viewport = new();
    private readonly ScrollBar _horizontalScrollBar;
    private readonly UiElement _scrollRow = new();
    private readonly UiElement _scrollWrapper = new();
    private readonly UiElement _status = Paragraph("Wheel over the column. Tab to either scrollbar; use arrows, Page Up/Down or Home/End.");
    private readonly ScrollBar _scrollBar;
    private UiText[] _bodyText = [];
    private bool _shortened, _collapsed;

    internal UiRoot Root { get; } = new();

    internal ScrollFormSample()
    {
        _scrollBar = new ScrollBar(_viewport);
        _horizontalScrollBar = new ScrollBar(_viewport, ScrollBarOrientation.Horizontal);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(14));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        _scrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(14));
        _scrollBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(14));
        _scrollBar.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        var heading = new Label { Text = "Scroll viewport proof" };
        var reset = CreateResetLinkLabel();
        var resize = new Button("Shorten / restore content");
        var collapse = new Button("Zero height / restore viewport");
        var field = new TextBox { Text = "Field near the bottom" };

        Style(heading, 32, 20);
        Style(reset, 38, 15);
        reset.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
        Style(resize, 38, 15);
        Style(collapse, 38, 15);
        Style(field, 40, 15);
        Style(_status, null, 13);
        _scrollRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _scrollRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        _scrollRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        _scrollRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(240));
        _scrollWrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _scrollWrapper.LocalStyle.Set(LayoutProperties.FlexGrow, 1);
        _scrollWrapper.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _scrollWrapper.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _scrollWrapper.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        _viewport.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.None);
        _viewport.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.None);
        _viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(820));
        _content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Auto);
        _content.LocalStyle.Set(LayoutProperties.PaddingLeft, 12);
        _content.LocalStyle.Set(LayoutProperties.PaddingRight, 12);
        _content.LocalStyle.Set(LayoutProperties.PaddingTop, 8);
        _content.LocalStyle.Set(LayoutProperties.PaddingBottom, 8);

        var first = Paragraph("A vertical viewport keeps a tall column usable in a short window. Its content wraps at the available width and retains its normal layout coordinates while scrolling.");
        var second = Paragraph("Buttons, text paragraphs and fields remain ordinary controls. Scrolling changes their display position and clip; it does not detach them or replace their state.");
        var third = Paragraph("Resize the window to reflow these paragraphs. The scroll offset is clamped when the viewport or content range becomes smaller.");
        var fourth = Paragraph("The controls keep their object identity and event subscriptions as the offset changes. Wheel input over blank space within the viewport still scrolls the column.");
        var insideButton = new Button("Button inside the column");
        _bodyText = new[] { first, second, third, fourth, _lastParagraph }
            .Select(paragraph => paragraph.Children.OfType<UiText>().Single()).ToArray();
        Style(first, null, 15);
        Style(second, null, 15);
        Style(third, null, 15);
        Style(fourth, null, 15);
        Style(_lastParagraph, null, 15);
        Style(insideButton, 38, 15);
        _content.AddChild(first); _content.AddChild(insideButton); _content.AddChild(second); _content.AddChild(third); _content.AddChild(fourth); _content.AddChild(_lastParagraph); _content.AddChild(field);
        _viewport.AddChild(_content);
        _scrollWrapper.AddChild(_viewport);
        _scrollRow.AddChild(_scrollWrapper);
        _scrollRow.AddChild(_scrollBar);

        resize.Click += (_, _) =>
        {
            _shortened = !_shortened;
            string[] longText =
            [
                "A vertical viewport keeps a tall column usable in a short window. Its content wraps at the available width and retains its normal layout coordinates while scrolling.",
                "Buttons, text paragraphs and fields remain ordinary controls. Scrolling changes their display position and clip; it does not detach them or replace their state.",
                "Resize the window to reflow these paragraphs. The scroll offset is clamped when the viewport or content range becomes smaller.",
                "The controls keep their object identity and event subscriptions as the offset changes. Wheel input over blank space within the viewport still scrolls the column.",
                "The final section demonstrates content changes and scroll range recalculation. Shortening these paragraphs preserves every control and paragraph while removing wrapped lines. Restore them to bring back the full range."
            ];
            string[] shortText = ["First paragraph.", "Second paragraph.", "Third paragraph.", "Fourth paragraph.", "Final paragraph."];
            for (int i = 0; i < _bodyText.Length; i++) _bodyText[i].Text = _shortened ? shortText[i] : longText[i];
        };
        collapse.Click += (_, _) =>
        {
            _collapsed = !_collapsed;
            double height = _collapsed ? 0 : 240;
            _scrollRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
            _scrollRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
            _scrollWrapper.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
            _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
            _scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        };
        insideButton.Click += (_, _) => _status.Children.OfType<UiText>().Single().Text = "The clipped column button remains attached and interactive.";

        Root.AddChild(heading);
        try { Root.AddChild(reset); }
        catch
        {
            if (!reset.IsDisposed && reset.Parent is null) reset.Dispose();
            throw;
        }
        Root.AddChild(resize);
        Root.AddChild(collapse);
        Root.AddChild(_status);
        Root.AddChild(_scrollRow);
        Root.AddChild(_horizontalScrollBar);
    }

    private static UiElement Paragraph(string text)
    {
        var paragraph = new UiElement();
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.AddChild(new UiText(text));
        return paragraph;
    }

    private LinkLabel CreateResetLinkLabel()
    {
        const string resourceName = "Gubb.Playground.ScrollReset.scroll-reset.gubb";
        using Stream stream = typeof(ScrollFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' is missing.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        PreparedUi prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["reset-to-top"] = (_, _) => _viewport.ScrollBy(-_viewport.Offset)
        }, registry);
        LinkLabel? reset = null;
        try
        {
            reset = prepared.Instance.Find<LinkLabel>("reset-top")
                ?? throw new InvalidDataException("The compiled scroll reset LinkLabel is missing.");
            if (!prepared.Instance.RemoveChild(reset))
                throw new InvalidOperationException("The compiled scroll reset LinkLabel could not be detached.");
            prepared.Dispose();
            return reset;
        }
        catch
        {
            if (reset is not null && !reset.IsDisposed && reset.Parent is null)
                reset.Dispose();
            if (!prepared.Instance.IsDisposed)
                prepared.Dispose();
            throw;
        }
    }

    private static void Style(UiElement element, double? height, double fontSize)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (height is double fixedHeight) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(fixedHeight));
        element.LocalStyle.Set(StyleProperties.FontSize, fontSize);
    }
}
