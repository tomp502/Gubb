using Gubb.Controls;

namespace Gubb.Drawing;

internal readonly record struct BlurGroup(
    LogicalBounds Bounds,
    LogicalBounds Clip,
    RoundedBoxContour Panel,
    double FilterX,
    double FilterY,
    double BackdropX,
    double BackdropY,
    double Opacity,
    bool HasBackdropDescendant = false,
    LogicalBounds? SourceBounds = null,
    LogicalBounds? BackdropClip = null);
