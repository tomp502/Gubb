using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Controls;

internal readonly record struct ControlDrawingCaptureContext(PreparedTextLayout? PreparedText = null, bool HasFocus = false,
    bool SeparateBlockDecoration = false,
    TextContentMeasurer? MeasureText = null,
    LogicalBounds ContentBounds = default,
    RoundedBoxContour? RoundedEditorContour = null,
    RoundedBoxContour? RoundedEditorTextClip = null,
    TextBoxGeometryPreparer? PrepareTextBox = null,
    long? PresentationTimestamp = null);

internal readonly record struct ChoiceArtworkState(RgbColor? Face, RgbColor? Edge, RgbColor? FarEdge, RgbColor? Mark, RgbColor? MenuMark,
    bool PaintOwnerBackground, bool MarkUsesFaceSlot, bool ExplicitBackground, bool ExplicitForeground, bool ExplicitBorder, bool ExplicitRadius, bool AppearanceNone,
    CapturedIcon? MarkImage, bool HasMarkImage, double MarkerRadius = 0)
{
    internal bool CanDrawChoiceFace => !ExplicitBorder && !ExplicitRadius && !AppearanceNone;
}

internal readonly record struct DrawingSurfaceCapture(RoundedBoxContour? ContentClip,
    RoundedBoxContour? ContentContour,
    RoundedBoxContour? EditorTextClip = null);
