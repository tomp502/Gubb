using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed partial class ScrollPanel
{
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

    internal bool HasCompiledScaffold(CompiledCapture capture, double height, bool requireFresh)
    {
        if (IsDisposed || OwnerThreadId.HasValue || requireFresh && Parent is not null || Tag != "div" ||
            requireFresh && (Id is not null || Classes.Count != 0 || InlineStyle.Declarations.Count != 0)) return false;
        UiElement content = capture.Content ?? throw new InvalidOperationException("ScrollPanel has no captured content root.");
        ScrollViewport viewport = capture.Viewport ?? throw new InvalidOperationException("ScrollPanel has no captured viewport.");
        ScrollBar verticalBar = capture.VerticalScrollBar ?? throw new InvalidOperationException("ScrollPanel has no captured vertical scrollbar.");
        UiElement wrapper = capture.Wrapper ?? throw new InvalidOperationException("ScrollPanel viewport has no captured wrapper.");
        ScrollBar? horizontalBar = capture.HorizontalScrollBar;
        ScrollPanelGutterMetrics metrics = capture.GutterMetrics;
        if (horizontalBar is not null || HorizontalScrollBar is not null || !double.IsFinite(height) || height <= 0 || !double.IsFinite(metrics.VerticalWidth) || metrics.VerticalWidth <= 0 ||
            !double.IsFinite(metrics.HorizontalHeight) || metrics.HorizontalHeight <= 0 || GutterMetrics != metrics) return false;
        double outerHeight;
        try { outerHeight = CalculateOuterHeight(height); }
        catch (ArgumentOutOfRangeException) { return false; }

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
            LocalStyle.Entries.Count() == 2 &&
            LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength rootHeight) && rootHeight == LayoutLength.Pixels(outerHeight) &&
            LocalStyle.TryGet(LayoutProperties.MinHeight, out LayoutLength rootMinHeight) && rootMinHeight == LayoutLength.Pixels(outerHeight) &&
            wrapper.LocalStyle.Entries.Count() == 1 && wrapper.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength wrapperHeight) && wrapperHeight == LayoutLength.Pixels(outerHeight) &&
            viewport.LocalStyle.Entries.Count() == 2 && viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength viewportHeight) && viewportHeight == LayoutLength.Pixels(height) &&
            viewport.LocalStyle.TryGet(LayoutProperties.OverflowX, out OverflowMode overflowX) && overflowX == OverflowMode.Visible &&
            content.LocalStyle.Entries.Count() == 0 &&
            verticalBar.LocalStyle.Entries.Count() == 3 &&
            verticalBar.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength barWidth) && barWidth == LayoutLength.Pixels(metrics.VerticalWidth) &&
            verticalBar.LocalStyle.TryGet(LayoutProperties.MinWidth, out LayoutLength barMinWidth) && barMinWidth == LayoutLength.Pixels(metrics.VerticalWidth) &&
            verticalBar.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength barHeight) && barHeight == LayoutLength.Pixels(height) &&
            (!requireFresh || Id is null && Classes.Count == 0 && InlineStyle.Declarations.Count == 0) &&
            wrapper.Id is null && viewport.Id is null && content.Id is null && verticalBar.Id is null &&
            wrapper.Classes.Count == 0 && viewport.Classes.Count == 0 && content.Classes.Count == 0 &&
            verticalBar.Classes.Count == 1 && verticalBar.Classes.Contains("gubb-scrollbar") &&
            wrapper.InlineStyle.Declarations.Count == 0 && viewport.InlineStyle.Declarations.Count == 0 && content.InlineStyle.Declarations.Count == 0 &&
            verticalBar.InlineStyle.Declarations.Count == 0 &&
            IsEnabled && wrapper.IsEnabled && viewport.IsEnabled && content.IsEnabled && verticalBar.IsEnabled;
    }

    internal void VerifyCompiledViewportHeight(double expected)
    {
        if (_horizontalScrollBar is not null)
            throw new InvalidDataException("Compiled ScrollPanel instances require the vertical-only scaffold.");
        double outerHeight;
        try { outerHeight = CalculateOuterHeight(expected); }
        catch (ArgumentOutOfRangeException error) { throw new InvalidDataException("The ScrollPanel fixed viewport and gutter heights are invalid.", error); }
        if (!double.IsFinite(expected) || expected <= 0 ||
            !LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength height) || height != LayoutLength.Pixels(outerHeight) ||
            !LocalStyle.TryGet(LayoutProperties.MinHeight, out LayoutLength minimumHeight) || minimumHeight != LayoutLength.Pixels(outerHeight) ||
            Viewport.Parent is not UiElement wrapper ||
            !wrapper.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength wrapperHeight) || wrapperHeight != LayoutLength.Pixels(outerHeight) ||
            !Viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength viewportHeight) || viewportHeight != LayoutLength.Pixels(expected) ||
            !VerticalScrollBar.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength barWidth) || barWidth != LayoutLength.Pixels(GutterMetrics.VerticalWidth) ||
            !VerticalScrollBar.LocalStyle.TryGet(LayoutProperties.MinWidth, out LayoutLength barMinWidth) || barMinWidth != LayoutLength.Pixels(GutterMetrics.VerticalWidth) ||
            !VerticalScrollBar.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength barHeight) || barHeight != LayoutLength.Pixels(expected))
            throw new InvalidDataException("The ScrollPanel fixed viewport height does not match the compiled value.");
    }
}
