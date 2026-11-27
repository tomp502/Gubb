using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Controls;

internal readonly record struct ControlDrawingCaptureContext(PreparedTextLayout? PreparedText = null, bool HasFocus = false,
    bool SeparateBlockDecoration = false,
    TextContentMeasurer? MeasureText = null, CapturedBoxDecoration? CompiledFace = null,
    CapturedBoxDecoration? CompiledScrollBarFace = null,
    RgbColor? SliderTrackTopEdgeColor = null, RgbColor? SliderTrackBottomEdgeColor = null,
    ChoiceArtworkState? ChoiceArtwork = null, LogicalBounds ContentBounds = default);

internal readonly record struct ChoiceArtworkState(RgbColor? Face, RgbColor? Edge, RgbColor? FarEdge, RgbColor? Mark, RgbColor? MenuMark,
    bool PaintOwnerBackground, bool ExplicitBackground, bool ExplicitForeground, bool ExplicitBorder, bool ExplicitRadius, bool AppearanceNone)
{
    internal bool CanDrawChoiceFace => !ExplicitBorder && !ExplicitRadius && !AppearanceNone;
}
