using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class SplitterControl : Control
{
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.DiscoverLayoutProperties();
        contribution.Discover(StyleProperties.SplitterGripInk);
        contribution.Discover(StyleProperties.BackgroundColor);
        contribution.Discover(StyleProperties.SplitterGripVisible);
        contribution.Discover(StyleProperties.SplitterGripMarkLength);
        contribution.Discover(StyleProperties.SplitterGripMarkThickness);
        contribution.Discover(StyleProperties.SplitterGripMarkGap);
        contribution.Add(FrameworkStyleDefaults.SplitterDividerThickness);
        contribution.Add(FrameworkStyleDefaults.SplitterMinimumWidth);
        contribution.Add(FrameworkStyleDefaults.SplitterMinimumHeight);
        contribution.Add(FrameworkStyleDefaults.SplitterGripInk);
        contribution.Add(FrameworkStyleDefaults.SplitterDividerBackground);
        contribution.Add(FrameworkStyleDefaults.SplitterGripVisible);
        contribution.Add(FrameworkStyleDefaults.SplitterGripMarkLength);
        contribution.Add(FrameworkStyleDefaults.SplitterGripMarkThickness);
        contribution.Add(FrameworkStyleDefaults.SplitterGripMarkGap);
        return false;
    }

    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool IsTabTraversalStop => Owner.IsTabStopForDivider;
    internal SplitterControl(SplitContainer owner)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        AddClass("gubb-splitter");
    }
    internal SplitContainer Owner { get; }

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (!ReferenceEquals(this, dependent)) return;
        if (context == DisableRevisionDependencyContext.Direct) { add(Owner); return; }
        base.CollectDisableDependencies(dependent, context, add);
    }

    internal bool AcceptsKeyboardResize(EditorKey key, bool shift, bool control, bool alt) =>
        key is (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End) &&
        !shift && !control && !alt;

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut) =>
        ReferenceEquals(focusedPart, this) && ReferenceEquals(Owner.Divider, this) &&
        Owner.HandleFocusedKey(root, focusedPart, key, shift, control, alt);

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foregroundColour = FrameworkStyleDefaults.Foreground;
        if (TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> foreground)) foregroundColour = foreground.Value;
        RgbaColor colour = new(foregroundColour.R, foregroundColour.G, foregroundColour.B, 255);
        bool drawBody = true;
        if (TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) && background.Value is { } rgba)
        {
            colour = rgba;
            drawBody = !context.SeparateBlockDecoration || context.HasFocus;
        }
        if (context.HasFocus)
        {
            RgbColor focus = TryGetEffectiveStyle(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> focusColour)
                ? focusColour.Value : StyleProperties.SliderFocusOutlineColor.InitialValue;
            colour = new RgbaColor(focus.R, focus.G, focus.B, 255);
        }
        RgbColor gripInk = TryGetEffectiveStyle(StyleProperties.SplitterGripInk, out EffectiveStyle<RgbColor> effectiveGripInk)
            ? effectiveGripInk.Value : FrameworkStyleDefaults.SplitterGripInk.Value.Value;
        bool gripVisible = TryGetEffectiveStyle(StyleProperties.SplitterGripVisible, out EffectiveStyle<bool> effectiveGripVisible)
            ? effectiveGripVisible.Value : FrameworkStyleDefaults.SplitterGripVisibleValue;
        double markLength = TryGetEffectiveStyle(StyleProperties.SplitterGripMarkLength, out EffectiveStyle<double> effectiveMarkLength)
            ? effectiveMarkLength.Value : FrameworkStyleDefaults.SplitterGripMarkLengthValue;
        double markThickness = TryGetEffectiveStyle(StyleProperties.SplitterGripMarkThickness, out EffectiveStyle<double> effectiveMarkThickness)
            ? effectiveMarkThickness.Value : FrameworkStyleDefaults.SplitterGripMarkThicknessValue;
        double markGap = TryGetEffectiveStyle(StyleProperties.SplitterGripMarkGap, out EffectiveStyle<double> effectiveMarkGap)
            ? effectiveMarkGap.Value : FrameworkStyleDefaults.SplitterGripMarkGapValue;
        return new SplitterDrawing(colour, Owner.Orientation, gripInk, gripVisible, markLength, markThickness, markGap, drawBody);
    }
}

internal sealed record SplitterDrawing(RgbaColor Colour, SplitOrientation Orientation, RgbColor GripInk,
    bool GripVisible, double MarkLength, double MarkThickness, double MarkGap, bool DrawBody = true) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (DrawBody) context.FillRectangle(new LogicalBounds(0, 0, width, height), Colour);
        if (!GripVisible) return;

        bool verticalBar = Orientation == SplitOrientation.LeftRight;
        double longDimension = verticalBar ? height : width;
        double shortDimension = verticalBar ? width : height;
        double groupLength = MarkLength * 3 + MarkGap * 2;
        if (longDimension < groupLength || shortDimension < MarkThickness) return;

        double start = (longDimension - groupLength) / 2;
        double cross = (shortDimension - MarkThickness) / 2;
        for (int mark = 0; mark < 3; mark++)
        {
            double along = start + mark * (MarkLength + MarkGap);
            LogicalBounds bounds = verticalBar
                ? new LogicalBounds(cross, along, MarkThickness, MarkLength)
                : new LogicalBounds(along, cross, MarkLength, MarkThickness);
            context.FillRectangle(bounds, GripInk);
        }
    }
}
