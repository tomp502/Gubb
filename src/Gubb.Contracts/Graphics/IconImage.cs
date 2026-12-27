using Gubb.Styling;

namespace Gubb.Assets;

/// <summary>An immutable image source used for control artwork.</summary>
/// <remarks>PNG and supported static SVG sources are created by the corresponding types in Gubb.Assets.</remarks>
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
