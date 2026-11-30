using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Controls;

public enum ScrollBarOrientation { Vertical, Horizontal }

/// <summary>A themed scrollbar for one internal scroll viewport.</summary>
public sealed class ScrollBar : Control
{
    internal const double ThumbWidth = 8;
    internal const double MinimumThumbLength = 24;
    internal const double WheelStep = 48;
    private readonly ScrollViewport _viewport;
    private readonly ScrollBarOrientation _orientation;

    public ScrollBar(ScrollViewport viewport) : this(viewport, ScrollBarOrientation.Vertical) { }

    public ScrollBar(ScrollViewport viewport, ScrollBarOrientation orientation)
    {
        _viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
        if (!Enum.IsDefined(orientation)) throw new ArgumentOutOfRangeException(nameof(orientation));
        _orientation = orientation;
        AddClass("gubb-scrollbar");
    }

    internal ScrollViewport Viewport { get { VerifyOwnerThread(); ValidateViewport(); return _viewport; } }
    internal ScrollBarOrientation Orientation => _orientation;
    internal double Extent => _orientation == ScrollBarOrientation.Vertical ? _viewport.CommittedScrollExtent : _viewport.CommittedScrollExtentX;
    internal double ViewportLength => _orientation == ScrollBarOrientation.Vertical ? _viewport.CommittedScrollViewportHeight : _viewport.CommittedScrollViewportWidth;
    internal bool HasScrollableRange => HasPositiveScrollRange(Extent, ViewportLength);
    internal double Offset => _orientation == ScrollBarOrientation.Vertical ? _viewport.ScrollOffsetY : _viewport.ScrollOffsetX;
    internal void SetScrollOffset(double value) { if (_orientation == ScrollBarOrientation.Vertical) _viewport.ScrollTo(value); else _viewport.ScrollTo(value, _viewport.ScrollOffsetForLayout); }
    internal void MoveScrollOffset(double value) { if (_orientation == ScrollBarOrientation.Vertical) _viewport.ScrollBy(value); else _viewport.ScrollBy(value, 0); }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread(); ValidateViewport();
        RgbaColor? track = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) ? background.Value : null;
        RgbColor thumb = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour) ? colour.Value : FrameworkStyleDefaults.Foreground;
        var paint = new ScrollBarPaintStyle(
            TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> width) ? width.Value : null,
            TryGetEffective(StyleProperties.ScrollBarThumbRadius, out EffectiveStyle<double?> radius) ? radius.Value : null,
            TryGetEffective(StyleProperties.ScrollBarThumbColor, out EffectiveStyle<RgbColor?> thumbColour) ? thumbColour.Value : null,
            TryGetEffective(StyleProperties.ScrollBarTrackColor, out EffectiveStyle<RgbaColor?> trackColour) ? trackColour.Value : null);
        return new ScrollBarDrawing(track, thumb, Extent, ViewportLength, Offset, _orientation, context.CompiledFace, paint);
    }

    private void ValidateViewport()
    {
        if (_viewport.IsDisposed) throw new ObjectDisposedException(nameof(ScrollViewport));
        if (OwnerThreadId is not int ownerThreadId) return;
        if (_viewport.OwnerThreadId != ownerThreadId) throw new InvalidOperationException("A scrollbar and its viewport must belong to the same attached UI tree.");
        UiElement TreeRoot(UiElement element) { while (element.Parent is { } parent) element = parent; return element; }
        if (!ReferenceEquals(TreeRoot(this), TreeRoot(_viewport))) throw new InvalidOperationException("A scrollbar and its viewport must belong to the same attached UI tree.");
    }

    internal static LogicalBounds ThumbBounds(LogicalBounds track, double extent, double viewportLength, double offset, ScrollBarOrientation orientation)
    {
        double trackLength = orientation == ScrollBarOrientation.Vertical ? track.Height : track.Width;
        if (!double.IsFinite(track.Width) || !double.IsFinite(track.Height) || track.Width <= 0 || track.Height <= 0 ||
            !double.IsFinite(extent) || !double.IsFinite(viewportLength) || !double.IsFinite(offset) || extent < 0 || viewportLength <= 0) return default;
        double range = Math.Max(0, extent - viewportLength);
        double thumbLength = range == 0 ? trackLength : Math.Min(trackLength, Math.Max(MinimumThumbLength, trackLength * viewportLength / extent));
        double travel = trackLength - thumbLength;
        double start = (orientation == ScrollBarOrientation.Vertical ? track.Y : track.X) +
            (range > 0 && travel > 0 ? travel * Math.Clamp(offset / range, 0, 1) : 0);
        if (orientation == ScrollBarOrientation.Vertical)
            return new LogicalBounds(track.X + (track.Width - Math.Min(ThumbWidth, track.Width)) / 2, start, Math.Min(ThumbWidth, track.Width), thumbLength);
        return new LogicalBounds(start, track.Y + (track.Height - Math.Min(ThumbWidth, track.Height)) / 2, thumbLength, Math.Min(ThumbWidth, track.Height));
    }

    internal static bool HasPositiveScrollRange(double extent, double viewportLength) =>
        double.IsFinite(extent) && double.IsFinite(viewportLength) && viewportLength > 0 && extent > viewportLength;
}

internal sealed record ScrollBarDrawing(RgbaColor? TrackColour, RgbColor ThumbColour, double Extent,
    double ViewportLength, double Offset, ScrollBarOrientation Orientation,
    CapturedBoxDecoration? CompiledFace = null, ScrollBarPaintStyle? PaintStyle = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (width <= 0 || height <= 0 || !ScrollBar.HasPositiveScrollRange(Extent, ViewportLength)) return;
        var track = new LogicalBounds(0, 0, width, height);
        if (PaintStyle?.TrackColour is { } authoredTrackColour) context.FillRectangle(track, authoredTrackColour);
        else if (TrackColour is { } trackColour) context.FillRectangle(track, trackColour);
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, Extent, ViewportLength, Offset, Orientation);
        if (thumb.Width > 0 && thumb.Height > 0)
            DrawThumb(context, track, thumb, Orientation, PaintStyle, ThumbColour, CompiledFace);
    }

    internal static LogicalBounds PaintBounds(LogicalBounds track, LogicalBounds thumb,
        ScrollBarOrientation orientation, double? requestedWidth)
    {
        if (requestedWidth is not double width) return thumb;
        if (orientation == ScrollBarOrientation.Vertical)
        {
            width = Math.Min(width, track.Width);
            return new LogicalBounds(track.X + (track.Width - width) / 2, thumb.Y, width, thumb.Height);
        }
        width = Math.Min(width, track.Height);
        return new LogicalBounds(thumb.X, track.Y + (track.Height - width) / 2, thumb.Width, width);
    }

    internal static void DrawThumb(IControlDrawingContext context, LogicalBounds track, LogicalBounds thumb,
        ScrollBarOrientation orientation, ScrollBarPaintStyle? paintStyle, RgbColor fallbackColour,
        CapturedBoxDecoration? compiledFace)
    {
        thumb = PaintBounds(track, thumb, orientation, paintStyle?.ThumbWidth);
        if (thumb.Width <= 0 || thumb.Height <= 0) return;
        RgbColor colour = paintStyle?.ThumbColour ?? fallbackColour;
        double? radius = paintStyle?.ThumbRadius;
        if (compiledFace is { } face)
        {
            if (paintStyle?.ThumbColour is { } authoredColour)
                face = face with { Background = new RgbaColor(authoredColour.R, authoredColour.G, authoredColour.B, byte.MaxValue) };
            else if (radius is > 0)
            {
                if (face.BackgroundImage is null && face.Background is null)
                    face = face with { Background = new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue) };
            }
            else if (face.BackgroundImage is null) context.FillRectangle(thumb, colour);
            if (radius is double explicitRadius) face = face with { Radius = ClampRadius(explicitRadius, thumb) };
            ControlFrame.DrawDecoration(context, thumb, face);
        }
        else if (radius is double roundedRadius && roundedRadius > 0)
            context.DrawRoundedBox(thumb, ClampRadius(roundedRadius, thumb),
                new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue), 0, null, null);
        else context.FillRectangle(thumb, colour);
    }

    private static double ClampRadius(double radius, LogicalBounds thumb) =>
        Math.Min(radius, Math.Min(thumb.Width, thumb.Height) / 2);
}

internal sealed record ScrollBarPaintStyle(double? ThumbWidth = null, double? ThumbRadius = null,
    RgbColor? ThumbColour = null, RgbaColor? TrackColour = null);
