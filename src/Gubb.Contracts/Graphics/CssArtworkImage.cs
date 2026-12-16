using Gubb.Styling;

namespace Gubb.Assets;

internal sealed record CssArtworkImage(IconImage Image, bool TintWithCurrentColor)
{
    internal CapturedIcon Capture(RgbColor foreground) => Image.Capture(foreground, TintWithCurrentColor);
}
