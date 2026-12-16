using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class FileBrowserEntriesBand : UiElement
{
    internal readonly record struct BoxFacts(double HorizontalEdges, double VerticalEdges,
        double MarginHorizontal, double MarginVertical, double MarginLeft, double MarginTop);

    internal readonly record struct Allocation(double EntriesContentWidth, double EntriesContentHeight,
        double EntriesX, double EntriesY, bool ScrollBarParticipates,
        double ScrollBarContentWidth, double ScrollBarContentHeight, double ScrollBarX, double ScrollBarY);

    internal ListBox Entries { get; }
    internal ScrollBar ScrollBar { get; }

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this)) contribution.Add(FrameworkStyleDefaults.FileBrowserEntriesBandMinHeight);
        else if (ReferenceEquals(element, ScrollBar)) contribution.Add(FrameworkStyleDefaults.FileBrowserEntriesScrollBarWidth);
        return false;
    }

    internal Allocation GetAllocation(double width, double height, BoxFacts entries, BoxFacts scrollBar, bool hasOverflow,
        double scrollBarContentWidth = 0, double scrollBarOuterWidth = 0)
    {
        double entriesOuterWidth = width;
        if (hasOverflow) entriesOuterWidth = Math.Max(0, width - Math.Min(scrollBarOuterWidth, width));
        double entriesContentWidth = Math.Max(0,
            entriesOuterWidth - entries.HorizontalEdges - entries.MarginHorizontal);
        double entriesContentHeight = Math.Max(0,
            height - entries.VerticalEdges - entries.MarginVertical);
        if (!hasOverflow)
            return new Allocation(entriesContentWidth, entriesContentHeight,
                entries.MarginLeft, entries.MarginTop, false, 0, 0, 0, 0);

        return new Allocation(entriesContentWidth, entriesContentHeight,
            entries.MarginLeft, entries.MarginTop, true,
            Math.Max(0, scrollBarContentWidth),
            Math.Max(0, height - scrollBar.VerticalEdges - scrollBar.MarginVertical),
            entriesOuterWidth + scrollBar.MarginLeft, scrollBar.MarginTop);
    }

    internal override bool TryArrangeLayoutChildren(double contentWidth, double? definiteContentHeight,
        BlockLayout.OwnedChildBuilder children, out double naturalHeight)
    {
        naturalHeight = 0;
        if (!definiteContentHeight.HasValue)
            throw BlockLayout.Error(this, "height", "The FileBrowser entries band requires its allocated row height.");

        double height = definiteContentHeight.Value;
        var entriesBox = children.GetBox(Entries);
        var entriesFacts = new BoxFacts(entriesBox.HorizontalEdges, entriesBox.VerticalEdges,
            entriesBox.MarginHorizontal, entriesBox.MarginVertical, entriesBox.MarginLeft, entriesBox.MarginTop);
        Allocation allocation = GetAllocation(contentWidth, height, entriesFacts, default, hasOverflow: false);
        BlockLayout.OwnedChildCandidate entriesCandidate = children.Build(Entries,
            allocation.EntriesContentWidth, allocation.EntriesContentHeight, ScrollBar.Viewport);
        if (entriesCandidate.HasVerticalAutoOverflow)
        {
            var barBox = children.GetBox(ScrollBar);
            var barFacts = new BoxFacts(barBox.HorizontalEdges, barBox.VerticalEdges,
                barBox.MarginHorizontal, barBox.MarginVertical, barBox.MarginLeft, barBox.MarginTop);
            var barWidth = children.ResolveCappedContentWidth(ScrollBar, contentWidth);
            allocation = GetAllocation(contentWidth, height, entriesFacts, barFacts, hasOverflow: true,
                scrollBarContentWidth: barWidth.ContentWidth, scrollBarOuterWidth: barWidth.OuterWidth);
            entriesCandidate = children.Build(Entries, allocation.EntriesContentWidth,
                allocation.EntriesContentHeight, ScrollBar.Viewport);
            BlockLayout.OwnedChildCandidate barCandidate = children.Build(ScrollBar,
                allocation.ScrollBarContentWidth, allocation.ScrollBarContentHeight, observedViewport: null);
            children.Append(entriesCandidate, allocation.EntriesX, allocation.EntriesY);
            children.Append(barCandidate, allocation.ScrollBarX, allocation.ScrollBarY);
        }
        else
        {
            children.Append(entriesCandidate, allocation.EntriesX, allocation.EntriesY);
        }

        naturalHeight = height;
        return true;
    }

    internal FileBrowserEntriesBand(ListBox entries)
    {
        Entries = entries ?? throw new ArgumentNullException(nameof(entries));
        ScrollBar = entries.CreateComposedVerticalScrollBar();
        if (!entries.OwnsViewport(ScrollBar.Viewport))
            throw new InvalidOperationException("The FileBrowser scrollbar must use its ListBox's owned viewport.");

        Tag = "div";
        AddClass("file-browser-entries-band");
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        ScrollBar.AddClass("file-browser-entries-scrollbar");

        entries.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        entries.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        entries.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        entries.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        entries.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        AddChild(entries);
        AddChild(ScrollBar);
    }

}
