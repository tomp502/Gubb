using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class SplitterControl : Control
{
    internal SplitterControl(SplitContainer owner)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        AddClass("gubb-splitter");
    }
    internal SplitContainer Owner { get; }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foregroundColour = FrameworkStyleDefaults.Foreground;
        if (TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> foreground)) foregroundColour = foreground.Value;
        RgbaColor colour = new(foregroundColour.R, foregroundColour.G, foregroundColour.B, 255);
        bool drawBody = true;
        if (TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) && background.Value is { } rgba)
        {
            colour = rgba;
            drawBody = !context.SeparateBlockDecoration || context.HasFocus;
        }
        if (context.HasFocus)
        {
            RgbColor focus = TryGetEffective(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> focusColour)
                ? focusColour.Value : StyleProperties.SliderFocusOutlineColor.InitialValue;
            colour = new RgbaColor(focus.R, focus.G, focus.B, 255);
        }
        return new SplitterDrawing(colour, Owner.Orientation, FrameworkStyleDefaults.SplitterLightMarkInkValue,
            FrameworkStyleDefaults.SplitterDarkMarkInkValue, drawBody);
    }
}

internal sealed record SplitterDrawing(RgbaColor Colour, SplitOrientation Orientation, RgbColor LightMarkInk, RgbColor DarkMarkInk,
    bool DrawBody = true) : ControlDrawing
{
    private const double MarkLength = 1;
    private const double MarkThickness = 2;
    private const double MarkGap = 1;
    private const double GroupLength = MarkLength * 3 + MarkGap * 2;

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (DrawBody) context.FillRectangle(new LogicalBounds(0, 0, width, height), Colour);

        bool verticalBar = Orientation == SplitOrientation.LeftRight;
        double longDimension = verticalBar ? height : width;
        double shortDimension = verticalBar ? width : height;
        if (longDimension < GroupLength || shortDimension < MarkThickness) return;

        int luminance = 299 * Colour.R + 587 * Colour.G + 114 * Colour.B;
        RgbColor ink = luminance >= 128_000 ? DarkMarkInk : LightMarkInk;
        double start = (longDimension - GroupLength) / 2;
        double cross = (shortDimension - MarkThickness) / 2;
        for (int mark = 0; mark < 3; mark++)
        {
            double along = start + mark * (MarkLength + MarkGap);
            LogicalBounds bounds = verticalBar
                ? new LogicalBounds(cross, along, MarkThickness, MarkLength)
                : new LogicalBounds(along, cross, MarkLength, MarkThickness);
            context.FillRectangle(bounds, ink);
        }
    }
}
