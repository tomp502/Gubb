using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class FileBrowserEntriesBand : UiElement
{
    internal ListBox Entries { get; }
    internal ScrollBar ScrollBar { get; }

    internal FileBrowserEntriesBand(ListBox entries)
    {
        Entries = entries ?? throw new ArgumentNullException(nameof(entries));
        ScrollBar = entries.CreateComposedVerticalScrollBar();
        if (!entries.OwnsViewport(ScrollBar.Viewport))
            throw new InvalidOperationException("The FileBrowser scrollbar must use its ListBox's owned viewport.");

        Tag = "div";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(96));

        entries.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        entries.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        entries.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        entries.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        entries.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        Add(entries);
        Add(ScrollBar);
    }
}
