using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A scroll viewport with permanently reserved scrollbar gutters.</summary>
/// <remarks>
/// Add application children to <see cref="Content"/> and scroll through <see cref="Viewport"/>.
/// The outer element's inherited scrolling methods address the outer element, which does not overflow.
/// The composed parts are framework-owned; do not remove, reparent, dispose or replace them.
/// The default vertical panel uses its layout-assigned height. A numeric constructor or <see cref="ViewportHeight"/>
/// assignment requests a fixed viewport height; styling the outer height alone does not change that request.
/// </remarks>
public partial class ScrollPanel : UiElement
{
    internal override string TestingControlKind => "ScrollPanel";
    private readonly ScrollPanelGutterMetrics _defaultGutterMetrics;
    private readonly UiElement _content;
    private readonly ScrollPanelWrapper _wrapper;
    private readonly ScrollViewport _viewport;
    private readonly ScrollBar _verticalScrollBar;
    private readonly ScrollBar? _horizontalScrollBar;
    private double? _fixedViewportHeight;
    private int _heightRevision;

    /// <summary>Creates a vertical scroll panel whose viewport uses the height assigned by its layout.</summary>
    /// <remarks>The containing layout must assign a finite definite height. Use a numeric constructor for a fixed viewport.</remarks>
    public ScrollPanel() : this(null, horizontalScrollBar: false) { }

    /// <summary>Creates a scroll panel whose viewport uses the height assigned by its layout.</summary>
    /// <param name="horizontalScrollBar">Whether to compose a horizontal scrollbar below the viewport.</param>
    public ScrollPanel(bool horizontalScrollBar) : this(null, horizontalScrollBar) { }

    /// <summary>Creates a scroll panel whose viewport height is the supplied logical-pixel value.</summary>
    /// <param name="viewportHeight">A finite, positive height in logical pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public ScrollPanel(double viewportHeight)
        : this((double?)viewportHeight, horizontalScrollBar: false)
    {
    }

    /// <summary>Initialises a derived scroll panel from viewport data in a compiled control construction.</summary>
    /// <param name="construction">The construction supplied by the compiled-control factory.</param>
    protected ScrollPanel(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ScrollPanel>()) { }

    private ScrollPanel(Gubb.Compilation.CompiledControlConstructionData.ScrollPanel data)
        : this(data.ViewportHeight, data.HorizontalScrollBar) { }

    /// <summary>Creates a scroll panel with an optional permanently reserved horizontal scrollbar gutter.</summary>
    /// <param name="viewportHeight">A finite, positive height in logical pixels.</param>
    /// <param name="horizontalScrollBar">Whether to compose a horizontal scrollbar below the viewport.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public ScrollPanel(double viewportHeight, bool horizontalScrollBar)
        : this((double?)viewportHeight, horizontalScrollBar)
    {
    }

    private ScrollPanel(double? viewportHeight, bool horizontalScrollBar)
    {
        if (viewportHeight is double fixedHeight && (!double.IsFinite(fixedHeight) || fixedHeight <= 0))
            throw new ArgumentOutOfRangeException(nameof(viewportHeight), "The viewport height must be finite and positive.");

        _defaultGutterMetrics = FrameworkStyleDefaults.CaptureScrollPanelGutterMetrics();
        _content = new UiElement { Tag = "div" };
        _wrapper = new ScrollPanelWrapper { Tag = "div" };
        _viewport = new ScrollViewport { Tag = "div" };
        _fixedViewportHeight = viewportHeight;
        _verticalScrollBar = new ScrollBar(_viewport);
        if (horizontalScrollBar) _horizontalScrollBar = new ScrollBar(_viewport, ScrollBarOrientation.Horizontal);

        Tag = "div";
        _viewport.LocalStyle.Set(LayoutProperties.Height, viewportHeight is double height
            ? LayoutLength.Pixels(height)
            : LayoutLength.Percentage(100));
        _viewport.LocalStyle.Set(LayoutProperties.OverflowX, horizontalScrollBar ? OverflowMode.Auto : OverflowMode.Visible);

        if (viewportHeight is double barHeight)
            _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(barHeight));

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

    /// <summary>Gets the committed viewport height or sets a finite positive fixed height in logical pixels.</summary>
    /// <remarks>The parameterless constructor reports zero before its first completed layout. Assignment selects fixed sizing.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public double ViewportHeight
    {
        get { VerifyOwnerThread(); return _fixedViewportHeight ?? _viewport.ViewportHeight; }
        set
        {
            VerifyOwnerThread();
            if (!double.IsFinite(value) || value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "The viewport height must be finite and positive.");
            if (_fixedViewportHeight == value) return;

            _fixedViewportHeight = value;
            int revision = unchecked(++_heightRevision);
            _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(value));
            if (revision != _heightRevision) return;
            _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(value));
        }
    }

    private double GetOuterHeight(double viewportHeight) => CalculateOuterHeight(viewportHeight, GetHorizontalGutterHeight());

    private double GetHorizontalGutterHeight()
    {
        if (_horizontalScrollBar is not { } bar) return 0;

        double barHeight = ResolveOuterThickness(bar, LayoutProperties.Height,
            _defaultGutterMetrics.HorizontalHeight, horizontal: false);
        double marginBeforeBar = Math.Max(GetMargin(_viewport, LayoutProperties.MarginBottom),
            GetMargin(bar, LayoutProperties.MarginTop));
        return GetMargin(_viewport, LayoutProperties.MarginTop) + marginBeforeBar + barHeight +
            GetMargin(bar, LayoutProperties.MarginBottom);
    }

    private static double GetMargin(UiElement element, StyleProperty<double> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<double> style) ? style.Value : 0;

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
        if (_fixedViewportHeight is not double viewportHeight)
        {
            value = default;
            return false;
        }
        if (hasOwnedHeightAssignment && ReferenceEquals(property, LayoutProperties.MinHeight) && HasExactVerticalComposition())
        {
            value = default;
            return false;
        }
        double outerHeight = CalculateOuterHeight(viewportHeight, GetHorizontalGutterHeight());
        value = LayoutLength.Pixels(outerHeight);
        return true;
    }

    internal override UiElement? GetLayoutChildHeightOwner(double? definiteContentHeight) =>
        _fixedViewportHeight is null &&
        definiteContentHeight is double height && double.IsFinite(height) && height >= 0 &&
        HasExactComposition()
            ? this
            : null;

    internal bool AllowsAllocatedViewportHeight(UiElement wrapper, UiElement child) =>
        _fixedViewportHeight is null && OwnsWrapper(wrapper) && OwnsViewport(child) &&
        HasExactComposition() &&
        _viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength height) &&
        height == LayoutLength.Percentage(100);

    internal override double? GetAllocatedChildParentContentHeight(UiElement parent, UiElement child,
        double availableParentContentHeight)
    {
        if (_fixedViewportHeight is not null || !HasExactComposition())
            return null;

        if (ReferenceEquals(parent, this) && OwnsWrapper(child))
            return availableParentContentHeight;

        if (ReferenceEquals(parent, this) && OwnsVerticalBar(child))
            return Math.Max(0, availableParentContentHeight - GetHorizontalGutterHeight());

        if (OwnsWrapper(parent) && OwnsViewport(child))
        {
            if (_horizontalScrollBar is null)
                return availableParentContentHeight;

            double viewportMargins = GetMargin(_viewport, LayoutProperties.MarginTop) +
                GetMargin(_viewport, LayoutProperties.MarginBottom);
            // The layout path subtracts viewport margins after this height, so reserve only the rest of the gutter.
            double remainingGutter = GetHorizontalGutterHeight() - viewportMargins;
            return Math.Max(0, availableParentContentHeight - remainingGutter);
        }

        return null;
    }

    internal override LogicalBounds ClipOwnedLayoutChildren(LogicalBounds contentBounds, LogicalBounds inheritedClip)
    {
        if (_fixedViewportHeight is null && _horizontalScrollBar is not null)
            return inheritedClip.Intersect(contentBounds);

        return inheritedClip;
    }

    internal bool OwnsVerticalChildPair(UiElement parent, UiElement child)
    {
        if (!HasExactVerticalComposition()) return false;

        bool panelOwnsChild = ReferenceEquals(parent, this) && (OwnsWrapper(child) || OwnsVerticalBar(child));
        bool wrapperOwnsViewport = OwnsWrapper(parent) && OwnsViewport(child);
        return panelOwnsChild || wrapperOwnsViewport;
    }

    internal bool HasExactVerticalComposition()
        => _horizontalScrollBar is null && HasExactComposition();

    private bool HasExactComposition()
    {
        UiElement wrapper = _wrapper;
        ScrollBar? horizontalBar = _horizontalScrollBar;
        int expectedWrapperChildren = horizontalBar is null ? 1 : 2;
        if (IsDisposed || wrapper.IsDisposed || _verticalScrollBar.IsDisposed || InternalChildren.Count != 2)
            return false;

        if (!ReferenceEquals(InternalChildren[0], wrapper) || !ReferenceEquals(InternalChildren[1], _verticalScrollBar) ||
            !ReferenceEquals(wrapper.Parent, this) || wrapper.InternalChildren.Count != expectedWrapperChildren)
            return false;

        if (_viewport.IsDisposed || _content.IsDisposed ||
            !ReferenceEquals(wrapper.InternalChildren[0], _viewport) || !ReferenceEquals(_viewport.Parent, wrapper) ||
            _viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content) ||
            !ReferenceEquals(_content.Parent, _viewport))
            return false;

        if (!ReferenceEquals(_verticalScrollBar.Parent, this) ||
            !ReferenceEquals(_verticalScrollBar.Viewport, _viewport) ||
            _verticalScrollBar.Orientation != ScrollBarOrientation.Vertical)
            return false;

        if (horizontalBar is not null && (horizontalBar.IsDisposed ||
            !ReferenceEquals(wrapper.InternalChildren[1], horizontalBar) ||
            !ReferenceEquals(horizontalBar.Parent, wrapper) || !ReferenceEquals(horizontalBar.Viewport, _viewport) ||
            horizontalBar.Orientation != ScrollBarOrientation.Horizontal))
            return false;

        return true;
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

    private sealed class ScrollPanelWrapper : UiElement
    {
        internal override bool AllowsAllocatedViewportHeight(UiElement child) =>
            Parent is ScrollPanel panel && panel.AllowsAllocatedViewportHeight(this, child);
    }
}
