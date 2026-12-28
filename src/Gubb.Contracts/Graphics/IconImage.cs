using Gubb.Styling;

namespace Gubb.Assets;

/// <summary>An immutable image source used for control artwork.</summary>
/// <remarks>
/// Use <c>RasterImage</c> or <c>SvgImage</c> in Gubb.Assets to load the artwork.
/// SVG is rasterised on demand. Even a validated image can exceed the work limits
/// at a particular drawing size and raise <see cref="System.IO.InvalidDataException"/> during painting.
/// </remarks>
public abstract class IconImage
{
    internal IconImage() { }

    internal abstract double AspectRatio { get; }
    internal abstract DecodedRasterImage Resolve(int pixelWidth, int pixelHeight,
        RgbaColor foreground, bool tintWithCurrentColor);

    internal virtual CapturedIcon Capture(RgbaColor foreground, bool tintWithCurrentColor = false) =>
        new(this, foreground, tintWithCurrentColor);
}

internal readonly record struct CapturedIcon(IconImage Source, RgbaColor Foreground,
    bool TintWithCurrentColor = false)
{
    internal double AspectRatio => Source.AspectRatio;

    internal DecodedRasterImage Resolve(int pixelWidth, int pixelHeight) =>
        Source.Resolve(pixelWidth, pixelHeight, Foreground, TintWithCurrentColor);
}
