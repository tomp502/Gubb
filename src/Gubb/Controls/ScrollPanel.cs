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
public sealed partial class ScrollPanel : UiElement
{
    private readonly ScrollPanelGutterMetrics _gutterMetrics;
    private readonly UiElement _content;
    private readonly UiElement _wrapper;
    private readonly ScrollViewport _viewport;
    private readonly ScrollBar _verticalScrollBar;
    private readonly ScrollBar? _horizontalScrollBar;
    private double _viewportHeight;
    private int _heightRevision;

    /// <summary>Creates a scroll panel whose viewport height is the supplied logical-pixel value.</summary>
    /// <param name="viewportHeight">A finite, positive height in logical pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public ScrollPanel(double viewportHeight)
        : this(viewportHeight, horizontalScrollBar: false)
    {
    }

    /// <summary>Creates a scroll panel with an optional permanently reserved horizontal scrollbar gutter.</summary>
    /// <param name="viewportHeight">A finite, positive height in logical pixels.</param>
    /// <param name="horizontalScrollBar">Whether to compose a horizontal scrollbar below the viewport.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public ScrollPanel(double viewportHeight, bool horizontalScrollBar)
    {
        if (!double.IsFinite(viewportHeight) || viewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportHeight), "The viewport height must be finite and positive.");

        _gutterMetrics = FrameworkStyleDefaults.CaptureScrollPanelGutterMetrics();
        double outerHeight = CalculateOuterHeight(viewportHeight, horizontalScrollBar ? _gutterMetrics.HorizontalHeight : 0);

        _content = new UiElement { Tag = "div" };
        _wrapper = new UiElement { Tag = "div" };
        _viewport = new ScrollViewport { Tag = "div" };
        _viewportHeight = viewportHeight;
        _verticalScrollBar = new ScrollBar(_viewport);
        if (horizontalScrollBar) _horizontalScrollBar = new ScrollBar(_viewport, ScrollBarOrientation.Horizontal);

        Tag = "div";
        LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(outerHeight));
        LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(outerHeight));

        _wrapper.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));

        _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
        _viewport.LocalStyle.Set(LayoutProperties.OverflowX, horizontalScrollBar ? OverflowMode.Auto : OverflowMode.Visible);

        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_gutterMetrics.VerticalWidth));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(_gutterMetrics.VerticalWidth));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));

        if (_horizontalScrollBar is { } horizontalBar)
        {
            _wrapper.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(outerHeight));
            horizontalBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(_gutterMetrics.HorizontalHeight));
            horizontalBar.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(_gutterMetrics.HorizontalHeight));
        }

        _viewport.Add(_content);
        _wrapper.Add(_viewport);
        if (_horizontalScrollBar is { } horizontalBarChild) _wrapper.Add(horizontalBarChild);
        Add(_wrapper);
        Add(_verticalScrollBar);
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

            double outerHeight = GetOuterHeight(value);
            _viewportHeight = value;
            int revision = unchecked(++_heightRevision);
            LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(outerHeight));
            if (revision != _heightRevision) return;
            LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(outerHeight));
            if (revision != _heightRevision) return;
            _wrapper.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(outerHeight));
            if (revision != _heightRevision) return;
            _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(value));
            if (revision != _heightRevision) return;
            _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(value));
        }
    }

    private double GetOuterHeight(double viewportHeight) => CalculateOuterHeight(viewportHeight,
        _horizontalScrollBar is null ? 0 : _gutterMetrics.HorizontalHeight);

    private static double CalculateOuterHeight(double viewportHeight, double horizontalGutterHeight)
    {
        double result = viewportHeight + horizontalGutterHeight;
        if (!double.IsFinite(result) || result < viewportHeight || horizontalGutterHeight > 0 && result == viewportHeight)
            throw new ArgumentOutOfRangeException(nameof(viewportHeight), "The viewport and horizontal gutter heights must have a finite sum.");
        return result;
    }

    internal ScrollPanelGutterMetrics GutterMetrics => _gutterMetrics;
    internal double CalculateOuterHeight(double viewportHeight) => GetOuterHeight(viewportHeight);
    internal bool OwnsWrapper(UiElement element) => ReferenceEquals(element, _wrapper);
    internal bool OwnsViewport(UiElement element) => ReferenceEquals(element, _viewport);
    internal bool OwnsContent(UiElement element) => ReferenceEquals(element, _content);
    internal bool OwnsVerticalBar(UiElement element) => ReferenceEquals(element, _verticalScrollBar);
    internal bool OwnsHorizontalBar(UiElement element) => ReferenceEquals(element, _horizontalScrollBar);
}
