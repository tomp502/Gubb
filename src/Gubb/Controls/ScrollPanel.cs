using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A fixed-height scroll viewport with permanently reserved scrollbar gutters.</summary>
/// <remarks>
/// Add application children to <see cref="Content"/> and scroll through <see cref="Viewport"/>.
/// The outer element's inherited scrolling methods address the outer element, which does not overflow.
/// The composed parts are framework-owned; do not remove, reparent, dispose or replace them.
/// Changing <see cref="ViewportHeight"/> resizes the viewport; styling the outer height does not.
/// </remarks>
public partial class ScrollPanel : UiElement
{
    internal override string TestingControlKind => "ScrollPanel";
    private readonly ScrollPanelGutterMetrics _defaultGutterMetrics;
    private readonly UiElement _content;
    private readonly UiElement _wrapper;
    private readonly ScrollViewport _viewport;
    private readonly ScrollBar _verticalScrollBar;
    private readonly ScrollBar? _horizontalScrollBar;
    private bool _usesAllocatedHeight;
    private double _viewportHeight;
    private int _heightRevision;

    /// <summary>Creates a scroll panel whose viewport height is the supplied logical-pixel value.</summary>
    /// <param name="viewportHeight">A finite, positive height in logical pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public ScrollPanel(double viewportHeight)
        : this(viewportHeight, horizontalScrollBar: false)
    {
    }

    /// <summary>Initialises a derived scroll panel from viewport data in a compiled control construction.</summary>
    /// <param name="construction">The construction supplied by the compiled-control factory.</param>
    protected ScrollPanel(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ScrollPanel>().ViewportHeight) { }

    /// <summary>Creates a scroll panel with an optional permanently reserved horizontal scrollbar gutter.</summary>
    /// <param name="viewportHeight">A finite, positive height in logical pixels.</param>
    /// <param name="horizontalScrollBar">Whether to compose a horizontal scrollbar below the viewport.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public ScrollPanel(double viewportHeight, bool horizontalScrollBar)
    {
        if (!double.IsFinite(viewportHeight) || viewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportHeight), "The viewport height must be finite and positive.");

        _defaultGutterMetrics = FrameworkStyleDefaults.CaptureScrollPanelGutterMetrics();
        _content = new UiElement { Tag = "div" };
        _wrapper = new UiElement { Tag = "div" };
        _viewport = new ScrollViewport { Tag = "div" };
        _viewportHeight = viewportHeight;
        _verticalScrollBar = new ScrollBar(_viewport);
        if (horizontalScrollBar) _horizontalScrollBar = new ScrollBar(_viewport, ScrollBarOrientation.Horizontal);

        Tag = "div";
        _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
        _viewport.LocalStyle.Set(LayoutProperties.OverflowX, horizontalScrollBar ? OverflowMode.Auto : OverflowMode.Visible);

        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));

        _viewport.AddChild(_content);
        _wrapper.AddChild(_viewport);
        if (_horizontalScrollBar is { } horizontalBarChild) _wrapper.AddChild(horizontalBarChild);
        AddChild(_wrapper);
        AddChild(_verticalScrollBar);
    }

    /// <summary>Gets the application content root. Add and remove application children through this element.</summary>
    public UiElement Content { get { VerifyOwnerThread(); return _content; } }

    /// <summary>Gets the scrolling viewport. Use its <see cref="ScrollViewport.ScrollTo(double)"/> or
    /// <see cref="ScrollViewport.ScrollBy(double)"/> methods to change the vertical offset.</summary>
    public ScrollViewport Viewport { get { VerifyOwnerThread(); return _viewport; } }

    /// <summary>Gets the framework-owned vertical scrollbar. Its style and enabled state control bar input.</summary>
    /// <remarks>Disabling the bar prevents scrollbar input; it does not prevent scrolling content by wheel input.</remarks>
    public ScrollBar VerticalScrollBar { get { VerifyOwnerThread(); return _verticalScrollBar; } }

    /// <summary>Gets the optional framework-owned horizontal scrollbar, or <see langword="null"/> in vertical mode.</summary>
    public ScrollBar? HorizontalScrollBar { get { VerifyOwnerThread(); return _horizontalScrollBar; } }

    /// <summary>Gets or sets the finite positive viewport height in logical pixels.</summary>
    /// <remarks>The two scrollbar gutters remain reserved when present. Completed layout clamps scroll offsets.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public double ViewportHeight
    {
        get { VerifyOwnerThread(); return _viewportHeight; }
        set
        {
            VerifyOwnerThread();
            if (!double.IsFinite(value) || value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "The viewport height must be finite and positive.");
            if (_viewportHeight == value) return;

            _viewportHeight = value;
            int revision = unchecked(++_heightRevision);
            _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(value));
            if (revision != _heightRevision) return;
            _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(value));
        }
    }

    private double GetOuterHeight(double viewportHeight) => CalculateOuterHeight(viewportHeight,
        _horizontalScrollBar is null ? 0 : GutterMetrics.HorizontalHeight);

    private static double CalculateOuterHeight(double viewportHeight, double horizontalGutterHeight)
    {
        double result = viewportHeight + horizontalGutterHeight;
        if (!double.IsFinite(result) || result < viewportHeight || horizontalGutterHeight > 0 && result == viewportHeight)
            throw new ArgumentOutOfRangeException(nameof(viewportHeight), "The viewport and horizontal gutter heights must have a finite sum.");
        return result;
    }

    internal ScrollPanelGutterMetrics GutterMetrics
    {
        get
        {
            double verticalWidth = ResolveOuterThickness(_verticalScrollBar, LayoutProperties.Width, _defaultGutterMetrics.VerticalWidth, horizontal: true);
            double horizontalHeight = _horizontalScrollBar is null ? _defaultGutterMetrics.HorizontalHeight :
                ResolveOuterThickness(_horizontalScrollBar, LayoutProperties.Height, _defaultGutterMetrics.HorizontalHeight, horizontal: false);
            return new ScrollPanelGutterMetrics(verticalWidth, horizontalHeight);
        }
    }

    internal override bool TryGetAllocatedLength(StyleProperty<LayoutLength> property, out LayoutLength value)
        => TryGetAllocatedLength(property, hasOwnedHeightAssignment: false, out value);

    internal override bool TryGetAllocatedLength(StyleProperty<LayoutLength> property, bool hasOwnedHeightAssignment, out LayoutLength value)
    {
        if (!ReferenceEquals(property, LayoutProperties.Height) && !ReferenceEquals(property, LayoutProperties.MinHeight))
        {
            value = default;
            return false;
        }
        if (LocalStyle.TryGet(property, out _))
        {
            value = default;
            return false;
        }
        if (_usesAllocatedHeight)
        {
            value = default;
            return false;
        }
        if (hasOwnedHeightAssignment && ReferenceEquals(property, LayoutProperties.MinHeight) &&
            Parent is RichTextView view && view.OwnsCurrentScrollComposition(this))
        {
            value = default;
            return false;
        }
        double outerHeight = CalculateOuterHeight(_viewportHeight,
            _horizontalScrollBar is null ? 0 : GutterMetrics.HorizontalHeight);
        value = LayoutLength.Pixels(outerHeight);
        return true;
    }

    internal void UseAllocatedHeight()
    {
        VerifyOwnerThread();
        if (Parent is null || Parent is RichTextView || _horizontalScrollBar is not null || !HasExactVerticalComposition())
            throw new InvalidOperationException("Allocated height requires an attached vertical ScrollPanel with its owned composition intact.");
        _usesAllocatedHeight = true;
    }

    internal override UiElement? GetLayoutChildHeightOwner(double? definiteContentHeight) =>
        _usesAllocatedHeight &&
        definiteContentHeight is double height && double.IsFinite(height) && height >= 0 &&
        HasExactVerticalComposition()
            ? this
            : null;

    internal override bool TryGetOwnedChildContentHeight(UiElement parent, UiElement child,
        double parentContentHeight, double childVerticalEdges, double childVerticalMargins, out double contentHeight)
    {
        contentHeight = 0;
        if (!double.IsFinite(parentContentHeight) || parentContentHeight < 0 ||
            !double.IsFinite(childVerticalEdges) || childVerticalEdges < 0 ||
            !double.IsFinite(childVerticalMargins))
            return false;

        bool ownedChild;
        if (Parent is RichTextView view)
        {
            if (!view.OwnsCurrentScrollComposition(this)) return false;
            ownedChild = ReferenceEquals(parent, view) && ReferenceEquals(child, this) ||
                ReferenceEquals(parent, this) && (OwnsWrapper(child) || OwnsVerticalBar(child)) ||
                OwnsWrapper(parent) && OwnsViewport(child);
        }
        else
        {
            if (!_usesAllocatedHeight || !HasExactVerticalComposition()) return false;
            ownedChild = ReferenceEquals(parent, this) && (OwnsWrapper(child) || OwnsVerticalBar(child)) ||
                OwnsWrapper(parent) && OwnsViewport(child);
        }
        if (!ownedChild) return false;

        contentHeight = Math.Max(0, parentContentHeight - childVerticalEdges - childVerticalMargins);
        return true;
    }

    private bool HasExactVerticalComposition()
    {
        UiElement wrapper = _wrapper;
        return !IsDisposed && !_content.IsDisposed && !_viewport.IsDisposed && !wrapper.IsDisposed &&
            !_verticalScrollBar.IsDisposed && _horizontalScrollBar is null && InternalChildren.Count == 2 &&
            ReferenceEquals(InternalChildren[0], wrapper) && ReferenceEquals(InternalChildren[1], _verticalScrollBar) &&
            ReferenceEquals(wrapper.Parent, this) && wrapper.InternalChildren.Count == 1 &&
            ReferenceEquals(wrapper.InternalChildren[0], _viewport) && ReferenceEquals(_viewport.Parent, wrapper) &&
            _viewport.InternalChildren.Count == 1 && ReferenceEquals(_viewport.InternalChildren[0], _content) &&
            ReferenceEquals(_content.Parent, _viewport) && ReferenceEquals(_verticalScrollBar.Parent, this) &&
            ReferenceEquals(_verticalScrollBar.Viewport, _viewport) &&
            _verticalScrollBar.Orientation == ScrollBarOrientation.Vertical;
    }

    private double ResolveOuterThickness(UiElement element, StyleProperty<LayoutLength> property, double fallback, bool horizontal)
    {
        UiRoot? root = FindContainingRoot();
        if (!element.TryGetEffectiveStyle(property, out _))
            return fallback;
        if (root is null)
            throw new InvalidOperationException($"The ScrollPanel {property.Name} cannot be resolved without its containing UiRoot.");

        double padding = horizontal
            ? EffectivePadding(element, LayoutProperties.PaddingLeft) + EffectivePadding(element, LayoutProperties.PaddingRight)
            : EffectivePadding(element, LayoutProperties.PaddingTop) + EffectivePadding(element, LayoutProperties.PaddingBottom);
        var borders = BlockLayout.BorderExtents(element);
        double edges = padding + (horizontal ? borders.Horizontal : borders.Vertical);
        double? resolved = BlockLayout.ResolveDefiniteContentLength(root, element, property, percentageBasis: null, edges: edges);
        if (!resolved.HasValue || !double.IsFinite(resolved.Value))
            throw new InvalidOperationException($"The ScrollPanel {property.Name} must resolve to a finite pixels, em or rem length.");

        StyleProperty<LayoutLength> minimumProperty = horizontal ? LayoutProperties.MinWidth : LayoutProperties.MinHeight;
        StyleProperty<LayoutLength> maximumProperty = horizontal ? LayoutProperties.MaxWidth : LayoutProperties.MaxHeight;
        double minimum = ResolveLimit(minimumProperty, fallbackValue: 0);
        double maximum = ResolveLimit(maximumProperty, fallbackValue: double.PositiveInfinity);
        double content = BlockLayout.ClampContentSize(resolved.Value, minimum, maximum);
        double outer = content + edges;
        if (!double.IsFinite(outer) || outer < 0)
            throw new InvalidOperationException($"The ScrollPanel {property.Name} produced an invalid outer gutter extent.");
        return outer;

        double ResolveLimit(StyleProperty<LayoutLength> limitProperty, double fallbackValue)
        {
            if (!element.TryGetEffectiveStyle(limitProperty, out EffectiveStyle<LayoutLength> limitStyle)) return fallbackValue;
            if (limitStyle.Value.IsAuto && ReferenceEquals(limitProperty, minimumProperty)) return fallbackValue;
            if (limitStyle.Value.Kind == LayoutLengthKind.None && ReferenceEquals(limitProperty, maximumProperty)) return fallbackValue;
            double? limit = BlockLayout.ResolveDefiniteContentLength(root, element, limitProperty, percentageBasis: null, edges: edges);
            if (!limit.HasValue || !double.IsFinite(limit.Value))
                throw new InvalidOperationException($"The ScrollPanel {limitProperty.Name} must resolve to a finite length.");
            return limit.Value;
        }

        static double EffectivePadding(UiElement styledElement, StyleProperty<double> paddingProperty)
        {
            if (!styledElement.TryGetEffectiveStyle(paddingProperty, out EffectiveStyle<double> paddingStyle)) return 0;
            if (!double.IsFinite(paddingStyle.Value) || paddingStyle.Value < 0)
                throw new InvalidOperationException($"The ScrollPanel {paddingProperty.Name} must be finite and nonnegative.");
            return paddingStyle.Value;
        }
    }

    private UiRoot? FindContainingRoot()
    {
        for (UiElement? current = this; current is not null; current = current.Parent)
            if (current is UiRoot root) return root;
        return null;
    }

    internal double CalculateOuterHeight(double viewportHeight) => GetOuterHeight(viewportHeight);
    internal bool OwnsWrapper(UiElement element) => ReferenceEquals(element, _wrapper);
    internal bool OwnsViewport(UiElement element) => ReferenceEquals(element, _viewport);
    internal bool OwnsContent(UiElement element) => ReferenceEquals(element, _content);
    internal bool OwnsVerticalBar(UiElement element) => ReferenceEquals(element, _verticalScrollBar);
    internal bool OwnsHorizontalBar(UiElement element) => ReferenceEquals(element, _horizontalScrollBar);
}
