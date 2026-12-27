using Gubb.Styling;

namespace Gubb.Assets;

internal sealed record CssArtworkImage(IconImage Image, bool TintWithCurrentColor)
{
    internal CapturedIcon Capture(RgbaColor foreground) => Image.Capture(foreground, TintWithCurrentColor);
}
