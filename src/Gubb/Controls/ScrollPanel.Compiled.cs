using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public partial class ScrollPanel
{
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ScrollPanelRootDisplay);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelRootDirection);
        }
        else if (OwnsWrapper(element))
        {
            contribution.Add(FrameworkStyleDefaults.ScrollPanelWrapperDisplay);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelWrapperFlexGrow);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelWrapperFlexBasis);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelWrapperMinWidth);
        }
        else if (OwnsViewport(element) && ReferenceEquals(element.Parent, _wrapper))
        {
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportDisplay);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportMinWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportMinHeight);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportMaxWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportMaxHeight);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportPaddingTop);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportPaddingRight);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportPaddingLeft);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportBorderRadius);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelViewportOverflowY);
        }
        else if (OwnsContent(element) && element.Parent is ScrollViewport viewport &&
            ReferenceEquals(viewport.Parent, _wrapper) && ReferenceEquals(_wrapper.Parent, this))
        {
            contribution.Add(FrameworkStyleDefaults.ScrollPanelContentDisplay);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelContentWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelContentHeight);
        }
        else if (element is ScrollBar verticalBar && OwnsVerticalBar(element) &&
            ReferenceEquals(element.Parent, this) && verticalBar.Orientation == ScrollBarOrientation.Vertical)
        {
            contribution.Add(FrameworkStyleDefaults.ScrollPanelVerticalGutterWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelVerticalBarMinWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelVerticalBarFlexShrink);
        }
        else if (element is ScrollBar horizontalBar && OwnsHorizontalBar(element) &&
            ReferenceEquals(element.Parent, _wrapper) && horizontalBar.Orientation == ScrollBarOrientation.Horizontal)
        {
            contribution.Add(FrameworkStyleDefaults.ScrollPanelHorizontalBarDisplay);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelHorizontalBarWidth);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelHorizontalGutterHeight);
            contribution.Add(FrameworkStyleDefaults.ScrollPanelHorizontalBarFlexShrink);
        }
        return false;
    }

    internal struct CompiledCapture
    {
        internal UiElement? Content { get; private set; }
        internal ScrollViewport? Viewport { get; private set; }
        internal ScrollBar? VerticalScrollBar { get; private set; }
        internal ScrollBar? HorizontalScrollBar { get; private set; }
        internal UiElement? Wrapper { get; private set; }
        internal ScrollPanelGutterMetrics GutterMetrics { get; private set; }

        internal void Capture(ScrollPanel panel)
        {
            // Preserve the references already read if a later getter throws.
            Content = panel.Content;
            Viewport = panel.Viewport;
            VerticalScrollBar = panel.VerticalScrollBar;
            HorizontalScrollBar = panel.HorizontalScrollBar;
            Wrapper = Viewport.Parent;
            GutterMetrics = panel.GutterMetrics;
        }
    }

    internal bool HasCompiledScaffold(CompiledCapture capture, double? height, bool requireFresh)
    {
        if (IsDisposed || OwnerThreadId.HasValue || requireFresh && Parent is not null || Tag != "div" ||
            requireFresh && (Id is not null || InlineStyle.Declarations.Count != 0)) return false;
        UiElement content = capture.Content ?? throw new InvalidOperationException("ScrollPanel has no captured content root.");
        ScrollViewport viewport = capture.Viewport ?? throw new InvalidOperationException("ScrollPanel has no captured viewport.");
        ScrollBar verticalBar = capture.VerticalScrollBar ?? throw new InvalidOperationException("ScrollPanel has no captured vertical scrollbar.");
        UiElement wrapper = capture.Wrapper ?? throw new InvalidOperationException("ScrollPanel viewport has no captured wrapper.");
        ScrollBar? horizontalBar = capture.HorizontalScrollBar;
        ScrollPanelGutterMetrics metrics = capture.GutterMetrics;
        if (horizontalBar is not null || HorizontalScrollBar is not null ||
            height is double fixedHeight && (!double.IsFinite(fixedHeight) || fixedHeight <= 0) ||
            !double.IsFinite(metrics.VerticalWidth) || metrics.VerticalWidth <= 0 ||
            !double.IsFinite(metrics.HorizontalHeight) || metrics.HorizontalHeight <= 0 || GutterMetrics != metrics) return false;
        bool sizingMatches;
        if (height is double expectedHeight)
        {
            double outerHeight;
            try { outerHeight = CalculateOuterHeight(expectedHeight); }
            catch (ArgumentOutOfRangeException) { return false; }
            LayoutLength expectedOuterHeight = LayoutLength.Pixels(outerHeight);
            sizingMatches = ViewportHeight == expectedHeight &&
                TryGetAllocatedLength(LayoutProperties.Height, out LayoutLength allocatedHeight) && allocatedHeight == expectedOuterHeight &&
                TryGetAllocatedLength(LayoutProperties.MinHeight, out LayoutLength allocatedMinHeight) && allocatedMinHeight == expectedOuterHeight &&
                viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength viewportHeight) && viewportHeight == LayoutLength.Pixels(expectedHeight) &&
                verticalBar.LocalStyle.Entries.Count() == 1 &&
                verticalBar.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength barHeight) && barHeight == LayoutLength.Pixels(expectedHeight);
        }
        else
        {
            sizingMatches = IsAllocatedHeight &&
                LocalStyle.Entries.Count() == 0 &&
                verticalBar.LocalStyle.Entries.Count() == 0;
        }

        var children = InternalChildren;
        return ReferenceEquals(Content, content) && ReferenceEquals(Viewport, viewport) && ReferenceEquals(VerticalScrollBar, verticalBar) &&
            ReferenceEquals(HorizontalScrollBar, horizontalBar) && children.Count == 2 && ReferenceEquals(children[0], wrapper) && ReferenceEquals(children[1], verticalBar) &&
            ReferenceEquals(wrapper.Parent, this) && wrapper.InternalChildren.Count == 1 && ReferenceEquals(wrapper.InternalChildren[0], viewport) &&
            ReferenceEquals(verticalBar.Parent, this) && verticalBar.InternalChildren.Count == 0 && ReferenceEquals(verticalBar.Viewport, viewport) &&
            verticalBar.Orientation == ScrollBarOrientation.Vertical && ReferenceEquals(viewport.Parent, wrapper) && viewport.InternalChildren.Count == 1 &&
            ReferenceEquals(viewport.InternalChildren[0], content) && ReferenceEquals(content.Parent, viewport) &&
            (!requireFresh || content.InternalChildren.Count == 0) &&
            !content.IsDisposed && !viewport.IsDisposed && !wrapper.IsDisposed && !verticalBar.IsDisposed &&
            !content.OwnerThreadId.HasValue && !viewport.OwnerThreadId.HasValue && !wrapper.OwnerThreadId.HasValue && !verticalBar.OwnerThreadId.HasValue &&
            Tag == "div" && wrapper.Tag == "div" && viewport.Tag == "div" && content.Tag == "div" && verticalBar.Tag is null &&
            LocalStyle.Entries.Count() == 0 &&
            wrapper.LocalStyle.Entries.Count() == 0 &&
            sizingMatches &&
            viewport.LocalStyle.Entries.Count() == 2 &&
            viewport.LocalStyle.TryGet(LayoutProperties.OverflowX, out OverflowMode overflowX) && overflowX == OverflowMode.Visible &&
            content.LocalStyle.Entries.Count() == 0 &&
            (!requireFresh || Id is null && InlineStyle.Declarations.Count == 0) &&
            wrapper.Id is null && viewport.Id is null && content.Id is null && verticalBar.Id is null &&
            wrapper.Classes.Count == 0 && viewport.Classes.Count == 0 && content.Classes.Count == 0 &&
            verticalBar.Classes.Count == 1 && verticalBar.Classes.Contains("gubb-scrollbar") &&
            wrapper.InlineStyle.Declarations.Count == 0 && viewport.InlineStyle.Declarations.Count == 0 && content.InlineStyle.Declarations.Count == 0 &&
            verticalBar.InlineStyle.Declarations.Count == 0 &&
            IsEnabled && wrapper.IsEnabled && viewport.IsEnabled && content.IsEnabled && verticalBar.IsEnabled;
    }

    internal bool IsAllocatedHeight => _fixedViewportHeight is null &&
        _viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength height) && height == LayoutLength.Percentage(100);

    internal void VerifyCompiledViewportHeight(double expected)
    {
        if (_horizontalScrollBar is not null)
            throw new InvalidDataException("Compiled ScrollPanel instances require the vertical-only scaffold.");
        double outerHeight;
        try { outerHeight = CalculateOuterHeight(expected); }
        catch (ArgumentOutOfRangeException error) { throw new InvalidDataException("The ScrollPanel fixed viewport and gutter heights are invalid.", error); }
        LayoutLength expectedOuterHeight = LayoutLength.Pixels(outerHeight);
        bool sizingMatches = double.IsFinite(expected) && expected > 0 && ViewportHeight == expected &&
            TryGetAllocatedLength(LayoutProperties.Height, out LayoutLength allocatedHeight) && allocatedHeight == expectedOuterHeight &&
            TryGetAllocatedLength(LayoutProperties.MinHeight, out LayoutLength allocatedMinHeight) && allocatedMinHeight == expectedOuterHeight &&
            Viewport.LocalStyle.Entries.Count() == 2 &&
            Viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength viewportHeight) && viewportHeight == LayoutLength.Pixels(expected) &&
            VerticalScrollBar.LocalStyle.Entries.Count() == 1 &&
            VerticalScrollBar.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength barHeight) && barHeight == LayoutLength.Pixels(expected);
        if (!sizingMatches || LocalStyle.Entries.Count() != 0 ||
            Viewport.Parent is not UiElement wrapper || wrapper.LocalStyle.Entries.Count() != 0)
            throw new InvalidDataException("The ScrollPanel viewport sizing does not match the compiled value.");
    }
}
