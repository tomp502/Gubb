using Gubb.Controls;
using Gubb.Assets;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Drawing;

internal abstract record ControlDrawing
{
    internal abstract void Draw(IControlDrawingContext context, double width, double height);
}

internal sealed record LabelDrawing(string Text, string? FontFamily, double FontSize, RgbColor Foreground,
    RgbaColor? BackgroundColor = null, object? FontFamilyRequestIdentity = null,
    TextAlignment Alignment = TextAlignment.Left, FontWeight Weight = FontWeight.Normal,
    DecodedRasterImage? Icon = null, double TextOffset = 0) : ControlDrawing
{
    // Request identity tracks backend resolution, not the drawing's visual value.
    public bool Equals(LabelDrawing? other) => other is not null && Text == other.Text && FontFamily == other.FontFamily &&
        FontSize.Equals(other.FontSize) && Foreground == other.Foreground && BackgroundColor == other.BackgroundColor && Alignment == other.Alignment && Weight == other.Weight &&
        Equals(Icon, other.Icon) && TextOffset.Equals(other.TextOffset);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Text); hash.Add(FontFamily); hash.Add(FontSize); hash.Add(Foreground);
        hash.Add(BackgroundColor); hash.Add(Alignment); hash.Add(Weight); hash.Add(Icon); hash.Add(TextOffset);
        return hash.ToHashCode();
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LabelDrawingGeometry.DrawIcon(context, Icon, 0, (height - Button.IconSlotHeight) / 2, Button.IconSlotHeight);
        context.DrawText(Text, FontFamily, FontSize, Foreground, new LogicalBounds(TextOffset, 0, Math.Max(0, width - TextOffset), height),
            FontFamilyRequestIdentity, Alignment, Weight);
    }
}

internal sealed record PreparedLabelDrawing(PreparedTextLayout Layout, RgbColor Foreground, RgbaColor? BackgroundColor = null,
    TextAlignment Alignment = TextAlignment.Left, DecodedRasterImage? Icon = null, double TextOffset = 0) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LabelDrawingGeometry.DrawIcon(context, Icon, 0, (height - Button.IconSlotHeight) / 2, Button.IconSlotHeight);
        context.DrawPreparedText(Layout, Foreground, new LogicalBounds(TextOffset, 0, Math.Max(0, width - TextOffset), height), Alignment);
    }
}

internal static class LabelDrawingGeometry
{
    internal static LogicalBounds FitIcon(DecodedRasterImage icon, double x, double y, double size)
    {
        double scale = Math.Min(size / icon.Width, size / icon.Height);
        double imageWidth = icon.Width * scale, imageHeight = icon.Height * scale;
        return new LogicalBounds(x + (size - imageWidth) / 2, y + (size - imageHeight) / 2, imageWidth, imageHeight);
    }

    internal static void DrawIcon(IControlDrawingContext context, DecodedRasterImage? icon, double x, double y, double size)
    {
        if (icon is null || !context.SupportsRasterImages) return;
        context.DrawImage(icon, FitIcon(icon, x, y, size));
    }
}

internal sealed record PreparedInlineDrawing(PreparedInlineTextLayout Layout, IReadOnlyList<RgbColor> Palette,
    IReadOnlyList<RgbaColor?> Backgrounds, IReadOnlyList<bool> VisibleOwners) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        for (int owner = 1; owner < Backgrounds.Count; owner++)
        {
            if ((uint)owner >= (uint)VisibleOwners.Count || !VisibleOwners[owner]) continue;
            if (Backgrounds[owner] is not { } colour || !Layout.Backgrounds.TryGetValue(owner, out var boxes)) continue;
            foreach (LogicalBounds box in boxes) context.FillRectangle(box, colour);
        }
        context.DrawInlinePreparedText(Layout.Text, Palette, VisibleOwners, new LogicalBounds(0, 0, width, height));
    }
}

internal sealed record RectangleDrawing(RgbColor Colour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        context.FillRectangle(new LogicalBounds(0, 0, width, height), Colour);
}

internal sealed record CustomControlDrawing(IReadOnlyList<CustomDrawingCommand> Commands) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        foreach (CustomDrawingCommand command in Commands)
        {
            switch (command)
            {
                case CustomFillRectangle fill:
                    context.FillRectangle(fill.Bounds, fill.Colour);
                    break;
                case CustomRoundedBox rounded:
                    context.DrawRoundedBox(rounded.Bounds, rounded.Radius, rounded.Background,
                        rounded.BorderWidth, rounded.BorderColour, rounded.BottomBorderColour);
                    break;
                default:
                    throw new InvalidOperationException("The captured custom drawing command is unsupported.");
            }
        }
    }
}

internal sealed record RoundedOutlineDrawing(double CentreX, double CentreY,
    double OuterHalfWidth, double OuterHalfHeight, double OuterRadius,
    double InnerHalfWidth, double InnerHalfHeight, double InnerRadius, double StrokeWidth,
    bool OuterContainsBounds, RgbColor Colour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (context is IRoundedOutlineDrawingContext rounded)
        {
            rounded.DrawRoundedOutline(bounds, CentreX, CentreY, OuterHalfWidth, OuterHalfHeight, OuterRadius,
                InnerHalfWidth, InnerHalfHeight, InnerRadius, OuterContainsBounds, Colour);
            return;
        }
        if (!OuterContainsBounds)
        {
            if (!TryRoundedBounds(CentreX, CentreY, OuterHalfWidth, OuterHalfHeight, out var outer)) return;
            context.DrawRoundedBox(outer, OuterRadius, null, StrokeWidth, Colour, Colour);
            return;
        }
        if (InnerHalfWidth <= 0 || InnerHalfHeight <= 0)
        {
            context.FillRectangle(bounds, Colour);
            return;
        }
        if (CentreX + InnerHalfWidth <= 0 || CentreY + InnerHalfHeight <= 0 ||
            CentreX - InnerHalfWidth >= width || CentreY - InnerHalfHeight >= height)
        {
            context.FillRectangle(bounds, Colour);
            return;
        }

        double requiredStroke = Math.Max(Math.Abs(CentreX), Math.Abs(width - CentreX)) +
            Math.Max(Math.Abs(CentreY), Math.Abs(height - CentreY)) + 1;
        double normalizedHalfWidth = InnerHalfWidth + requiredStroke;
        double normalizedHalfHeight = InnerHalfHeight + requiredStroke;
        double normalizedRadius = InnerRadius + requiredStroke;
        if (!double.IsFinite(requiredStroke) || !double.IsFinite(normalizedHalfWidth) ||
            !double.IsFinite(normalizedHalfHeight) || !double.IsFinite(normalizedRadius) ||
            !TryRoundedBounds(CentreX, CentreY, normalizedHalfWidth, normalizedHalfHeight, out var normalized)) return;
        context.DrawRoundedBox(normalized, normalizedRadius, null, requiredStroke, Colour, Colour);

        static bool TryRoundedBounds(double x, double y, double halfWidth, double halfHeight, out LogicalBounds result)
        {
            double left = x - halfWidth, top = y - halfHeight;
            double width = halfWidth * 2, height = halfHeight * 2;
            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height))
            {
                result = default;
                return false;
            }
            double right = left + width, bottom = top + height;
            if (!double.IsFinite(right) || !double.IsFinite(bottom) ||
                left < int.MinValue || top < int.MinValue || right > int.MaxValue || bottom > int.MaxValue)
            {
                result = default;
                return false;
            }
            try { result = new LogicalBounds(left, top, width, height); return true; }
            catch (ArgumentOutOfRangeException) { result = default; return false; }
        }
    }
}

internal sealed record TreeViewBranchGuidesDrawing(IReadOnlyList<LogicalBounds> Cores,
    IReadOnlyList<LogicalBounds> Halos, RgbColor CoreColour, RgbColor? HaloColour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (HaloColour is { } halo)
            foreach (LogicalBounds bounds in Halos) context.FillRectangle(bounds, halo);
        foreach (LogicalBounds bounds in Cores) context.FillRectangle(bounds, CoreColour);
    }
}

internal sealed record ImageDrawing(RasterImage? Source) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (Source is null || width <= 0 || height <= 0) return;
        double scale = Math.Min(width / Source.Width, height / Source.Height);
        double fittedWidth = Source.Width * scale;
        double fittedHeight = Source.Height * scale;
        context.DrawImage(Source.Decoded, new LogicalBounds((width - fittedWidth) / 2, (height - fittedHeight) / 2,
            fittedWidth, fittedHeight));
    }
}

internal sealed record ButtonDrawing(string Caption, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily = null, TextAlignment Alignment = TextAlignment.Left, bool? CheckState = null,
    bool IsTreeDisclosure = false,
    bool IsComboBoxDisclosure = false, FontWeight Weight = FontWeight.Normal,
    DecodedRasterImage? RowImage = null, ListBoxRowDecorationKind? RowDecoration = null,
    DecodedRasterImage? Icon = null, double? CaptionAdvance = null, bool IconSlotReserved = false,
    ChoiceArtworkState? ChoiceArtwork = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LogicalBounds contentBounds = new(0, 0, width, height);
        LogicalBounds markerBounds = CheckState.HasValue
            ? CheckMarkerGeometry.Bounds(contentBounds)
            : default;
        double offset = CheckState.HasValue ? CheckMarkerGeometry.SlotWidth(width) : 0;
        if (CheckState is { } checkedValue)
            new CheckBoxDrawing(checkedValue, false, false, Foreground, new RgbColor(80, 160, 220), null, ChoiceArtwork)
                .Draw(context, markerBounds.Width, markerBounds.Height);
        if (IsTreeDisclosure)
        {
            if (Caption == "▾") DrawTreeDisclosure(context, width, height, expanded: true, Foreground);
            else if (Caption == "▸") DrawTreeDisclosure(context, width, height, expanded: false, Foreground);
            return;
        }
        if (IsComboBoxDisclosure)
        {
            DrawDisclosure(context, width, height, expanded: true, Foreground);
            return;
        }
        double rowTextOffset = 0;
        if (RowDecoration is { } decoration)
        {
            const double iconSize = 16;
            double iconX = offset + 7;
            double iconY = Math.Max(0, (height - iconSize) / 2);
            if (RowImage is { } image && context.SupportsRasterImages)
                context.DrawImage(image, new LogicalBounds(iconX, iconY, iconSize, iconSize));
            else
                DrawListRowFallback(context, decoration, iconX, iconY);
            rowTextOffset = 28;
        }
        else if (IconSlotReserved)
        {
            const double iconSize = Button.IconSlotHeight;
            const double iconGap = Button.IconSlotWidth - iconSize;
            double captionAdvance = CaptionAdvance ?? (Alignment is TextAlignment.Left ? 0 :
                throw new InvalidOperationException("Button icon drawing requires a measured caption advance."));
            double groupWidth = Button.IconSlotWidth + captionAdvance;
            double contentWidth = Math.Max(0, width - offset);
            double groupOffset = Alignment switch
            {
                TextAlignment.Center => (contentWidth - groupWidth) / 2,
                TextAlignment.Right => contentWidth - groupWidth,
                _ => 0
            };
            if (CheckState.HasValue) groupOffset = Math.Max(0, groupOffset);
            double iconX = offset + groupOffset;
            double iconY = (height - iconSize) / 2;
            LabelDrawingGeometry.DrawIcon(context, Icon, iconX, iconY, iconSize);
            double captionX = iconX + iconSize + iconGap;
            context.DrawText(Caption, FontFamily, FontSize, Foreground,
                new LogicalBounds(captionX, 0, Math.Max(0, width - captionX), height),
                alignment: TextAlignment.Left, fontWeight: Weight, verticalCenter: true);
            return;
        }
        context.DrawText(Caption, FontFamily, FontSize, Foreground,
            new LogicalBounds(offset + rowTextOffset, 0, Math.Max(0, width - offset - rowTextOffset), height),
            alignment: Alignment, fontWeight: Weight, verticalCenter: RowDecoration is null);
    }

    private static void DrawListRowFallback(IControlDrawingContext context, ListBoxRowDecorationKind kind, double x, double y)
    {
        foreach (ListBoxRowDecorationImages.Shape shape in ListBoxRowDecorationImages.GetShapes(kind))
            context.FillRectangle(new LogicalBounds(x + shape.X, y + shape.Y, shape.Width, shape.Height), shape.Colour);
    }

    private static void DrawTreeDisclosure(IControlDrawingContext context, double width, double height,
        bool expanded, RgbColor foreground) =>
        DrawDisclosure(context, width, height, expanded, foreground);

    private static void DrawDisclosure(IControlDrawingContext context, double width, double height, bool expanded,
        RgbColor foreground)
    {
        double glyphWidth = expanded ? 8 : 4;
        double glyphHeight = expanded ? 4 : 8;
        double left = Math.Max(0, (width - glyphWidth) / 2);
        double top = Math.Max(0, (height - glyphHeight) / 2);
        for (int step = 0; step < 4; step++)
        {
            if (expanded)
            {
                double leftX = left + step;
                double rightX = left + 6 - step;
                if (step == 3)
                    context.FillRectangle(new LogicalBounds(leftX, top + step, 2, 1), foreground);
                else
                {
                    context.FillRectangle(new LogicalBounds(leftX, top + step, 2, 1), foreground);
                    context.FillRectangle(new LogicalBounds(rightX, top + step, 2, 1), foreground);
                }
            }
            else
            {
                double upperY = top + step;
                double lowerY = top + 6 - step;
                if (step == 3)
                    context.FillRectangle(new LogicalBounds(left + step, upperY, 1, 2), foreground);
                else
                {
                    context.FillRectangle(new LogicalBounds(left + step, upperY, 1, 2), foreground);
                    context.FillRectangle(new LogicalBounds(left + step, lowerY, 1, 2), foreground);
                }
            }
        }
    }
}

internal sealed record ToggleButtonDrawing(string Caption, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily, TextAlignment Alignment, bool IsChecked, bool IsPressed, bool HasFocus, FontWeight Weight,
    RgbColor PressedMarkColor, RgbColor FocusMarkColor, RgbColor CheckedDarkMarkInk, RgbColor CheckedLightMarkInk, double CheckedMarkHeight) : ControlDrawing
{
    internal ToggleButtonDrawing(string caption, RgbColor foreground, double fontSize, RgbaColor? backgroundColor,
        string? fontFamily, TextAlignment alignment, bool IsChecked, bool IsPressed, bool HasFocus,
        FontWeight Weight = FontWeight.Normal, RgbColor PressedMarkColor = default, RgbColor FocusMarkColor = default)
        : this(caption, foreground, fontSize, backgroundColor, fontFamily, alignment, IsChecked, IsPressed, HasFocus, Weight,
            PressedMarkColor, FocusMarkColor, FrameworkStyleDefaults.ToggleCheckedDarkMarkInkValue,
            FrameworkStyleDefaults.ToggleCheckedLightMarkInkValue, FrameworkStyleDefaults.ToggleCheckedMarkHeightPixels) { }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (BackgroundColor is { } background) context.FillRectangle(bounds, background);
        if (IsChecked)
        {
            // Paired compiled ink keeps the checked marker visible against arbitrary explicit backgrounds.
            double half = width / 2;
            context.FillRectangle(new LogicalBounds(0, 0, half, Math.Min(CheckedMarkHeight, height)), CheckedDarkMarkInk);
            context.FillRectangle(new LogicalBounds(half, 0, width - half, Math.Min(CheckedMarkHeight, height)), CheckedLightMarkInk);
        }
        if (IsPressed && width > 0 && height > 0)
        {
            context.FillRectangle(new LogicalBounds(0, Math.Max(0, height - 2), width, Math.Min(2, height)), PressedMarkColor);
        }
        if (Caption.Length != 0) context.DrawText(Caption, FontFamily, FontSize, Foreground, bounds,
            alignment: Alignment, fontWeight: Weight, verticalCenter: true);
        if (HasFocus && width > 2 && height > 2)
        {
            context.FillRectangle(new LogicalBounds(1, 1, width - 2, 1), FocusMarkColor);
            context.FillRectangle(new LogicalBounds(1, height - 2, width - 2, 1), FocusMarkColor);
            if (height > 4)
            {
                context.FillRectangle(new LogicalBounds(1, 2, 1, height - 4), FocusMarkColor);
                context.FillRectangle(new LogicalBounds(width - 2, 2, 1, height - 4), FocusMarkColor);
            }
        }
    }
}

internal sealed record LinkLabelDrawing(string Text, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily, bool IsPressed, bool HasFocus, TextAlignment Alignment, FontWeight Weight,
    double IdleUnderlineThickness, double PressedUnderlineThickness, RgbColor FocusMarkColor) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (BackgroundColor is { } background) context.FillRectangle(bounds, background);
        context.DrawText(Text, FontFamily, FontSize, Foreground, bounds, alignment: Alignment, fontWeight: Weight);
        if (width > 0 && height > 0)
        {
            double edge = IsPressed ? PressedUnderlineThickness : IdleUnderlineThickness;
            context.FillRectangle(new LogicalBounds(0, Math.Max(0, height - edge), width, Math.Min(edge, height)), Foreground);
            if (HasFocus && width > 2 && height > 2)
            {
                context.FillRectangle(new LogicalBounds(1, 1, width - 2, 1), FocusMarkColor);
                context.FillRectangle(new LogicalBounds(1, height - 2, width - 2, 1), FocusMarkColor);
                if (height > 4)
                {
                    context.FillRectangle(new LogicalBounds(1, 2, 1, height - 4), FocusMarkColor);
                    context.FillRectangle(new LogicalBounds(width - 2, 2, 1, height - 4), FocusMarkColor);
                }
            }
        }
    }
}

internal sealed record DropDownListDrawing(string Caption, string? FontFamily, double FontSize, RgbColor Foreground,
    RgbaColor? BackgroundColor, bool IsPressed, bool HasFocus, FontWeight Weight = FontWeight.Normal, RgbColor? FrameColour = null,
    RgbColor NormalFrameColor = default, RgbColor PressedFrameColor = default, RgbColor FocusFrameColor = default) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (BackgroundColor is { } background) context.FillRectangle(bounds, background);
        RgbColor frame = FrameColour ?? (IsPressed ? PressedFrameColor : NormalFrameColor);
        PaintFrame(context, bounds, frame);
        double arrowWidth = Math.Min(28, width);
        var textBounds = new LogicalBounds(6, 1, Math.Max(0, width - arrowWidth - 8), Math.Max(0, height - 2));
        if (Caption.Length != 0) context.DrawText(Caption, FontFamily, FontSize, Foreground, textBounds, fontWeight: Weight);
        double centreX = width - arrowWidth / 2;
        double centreY = height / 2;
        double direction = IsPressed ? -1 : 1;
        for (int row = 0; row < 4; row++)
        {
            double rowWidth = 7 - row * 2;
            context.FillRectangle(new LogicalBounds(centreX - rowWidth / 2, centreY + direction * (row - 1.5), rowWidth, 1), Foreground);
        }
        if (HasFocus) PaintFrame(context, bounds, FrameColour ?? FocusFrameColor);
    }

    private static void PaintFrame(IControlDrawingContext context, LogicalBounds bounds, RgbColor colour)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        context.FillRectangle(new LogicalBounds(0, 0, bounds.Width, 1), colour);
        if (bounds.Height > 1) context.FillRectangle(new LogicalBounds(0, bounds.Height - 1, bounds.Width, 1), colour);
        if (bounds.Height > 2) context.FillRectangle(new LogicalBounds(0, 1, 1, bounds.Height - 2), colour);
        if (bounds.Width > 1 && bounds.Height > 2) context.FillRectangle(new LogicalBounds(bounds.Width - 1, 1, 1, bounds.Height - 2), colour);
    }
}

internal sealed record CheckBoxDrawing(bool IsChecked, bool IsPressed, bool HasFocus, RgbColor Foreground,
    RgbColor FocusOutlineColor, RgbaColor? BackgroundColor, ChoiceArtworkState? ChoiceArtwork = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        DrawAt(context, new LogicalBounds(0, 0, width, height));

    internal void DrawAt(IControlDrawingContext context, LogicalBounds bounds)
    {
        double side = Math.Min(20, Math.Max(0, Math.Min(bounds.Width, bounds.Height)));
        if (side <= 0) return;
        double inset = Math.Min(2, side / 4);
        var box = new LogicalBounds(bounds.X + inset, bounds.Y + inset, Math.Max(0, side - inset * 2), Math.Max(0, side - inset * 2));
        if (ChoiceArtwork is { CanDrawChoiceFace: true } art && art.Edge is { } choiceEdge &&
            (art.Face.HasValue || art.Mark.HasValue || art.MenuMark.HasValue))
        {
            if (art.PaintOwnerBackground && art.ExplicitBackground && BackgroundColor is { } authoredBackground)
                context.FillRectangle(box, authoredBackground);
            if (!art.ExplicitBackground && art.Face is { } face) context.FillRectangle(box, face);
            ChoiceMarkGeometry.DrawCheckBoxFrame(context, box, choiceEdge, art.FarEdge ?? choiceEdge);
            if (IsChecked)
            {
                RgbColor mark = art.ExplicitForeground ? Foreground : art.MenuMark ?? art.Mark ?? Foreground;
                double unit = Math.Min(box.Width, box.Height) / 12;
                if (unit > 0) ChoiceMarkGeometry.DrawTick(context, box, unit, mark);
            }
        }
        else
        {
        if (BackgroundColor is { } background) context.FillRectangle(box, background);
        double edge = Math.Min(1, Math.Min(box.Width, box.Height));
        if (edge > 0)
        {
            context.FillRectangle(new LogicalBounds(box.X, box.Y, box.Width, edge), Foreground);
            context.FillRectangle(new LogicalBounds(box.X, box.Bottom - edge, box.Width, edge), Foreground);
            context.FillRectangle(new LogicalBounds(box.X, box.Y + edge, edge, Math.Max(0, box.Height - edge * 2)), Foreground);
            context.FillRectangle(new LogicalBounds(box.Right - edge, box.Y + edge, edge, Math.Max(0, box.Height - edge * 2)), Foreground);
        }
        if (IsPressed && box.Width > 2 && box.Height > 2)
            context.FillRectangle(new LogicalBounds(box.X + 1, box.Y + 1, box.Width - 2, box.Height - 2),
                new RgbColor((byte)(Foreground.R / 2), (byte)(Foreground.G / 2), (byte)(Foreground.B / 2)));
        if (IsChecked && box.Width > 4 && box.Height > 4)
        {
            double markExtent = Math.Min(12, Math.Max(0, Math.Min(box.Width, box.Height) - 4));
            double unit = markExtent / 12;
            if (unit > 0)
            {
                double markX = box.X + (box.Width - markExtent) / 2;
                double markY = box.Y + (box.Height - markExtent) / 2;
                ChoiceMarkGeometry.DrawTick(context, new LogicalBounds(markX, markY, markExtent, markExtent), unit, Foreground);
            }
        }
        }
        if (HasFocus)
        {
            double focusEdge = Math.Min(1, side);
            context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, side, focusEdge), FocusOutlineColor);
            if (side > focusEdge) context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y + side - focusEdge, side, focusEdge), FocusOutlineColor);
            if (side > 2 * focusEdge)
            {
                context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y + focusEdge, focusEdge, side - 2 * focusEdge), FocusOutlineColor);
                if (side > focusEdge) context.FillRectangle(new LogicalBounds(bounds.X + side - focusEdge, bounds.Y + focusEdge, focusEdge, side - 2 * focusEdge), FocusOutlineColor);
            }
        }
    }
}

internal sealed record RadioButtonDrawing(bool IsChecked, bool IsPressed, bool HasFocus, RgbColor Foreground,
    RgbaColor? BackgroundColor, RgbColor? FocusOutline = null, ChoiceArtworkState? ChoiceArtwork = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        double side = Math.Min(20, Math.Max(0, Math.Min(width, height)));
        if (side <= 0) return;
        double inset = Math.Min(2, side / 4);
        var marker = new LogicalBounds(inset, inset, Math.Max(0, side - inset * 2), Math.Max(0, side - inset * 2));
        if (marker.Width <= 0 || marker.Height <= 0) return;
        RgbColor edge = IsPressed ? new RgbColor((byte)(Foreground.R / 2), (byte)(Foreground.G / 2), (byte)(Foreground.B / 2)) : Foreground;
        if (ChoiceArtwork is { CanDrawChoiceFace: true } art && art.Edge is { } choiceEdge && art.Face is { } choiceFace)
        {
            context.DrawRoundedBox(marker, Math.Min(marker.Width, marker.Height) / 2,
                art.ExplicitBackground ? BackgroundColor : new RgbaColor(choiceFace.R, choiceFace.G, choiceFace.B, 255),
                1, choiceEdge, choiceEdge);
            edge = choiceEdge;
        }
        else context.DrawRoundedBox(marker, Math.Min(marker.Width, marker.Height) / 2, BackgroundColor, 1, edge, edge);
        if (IsChecked)
        {
            double dot = Math.Min(10, Math.Min(marker.Width, marker.Height) - 6);
            if (dot > 0)
            {
                RgbColor check = ChoiceArtwork is { CanDrawChoiceFace: true, Mark: { } mark } checkedArtwork
                    ? checkedArtwork.ExplicitForeground ? Foreground : mark : edge;
                ChoiceMarkGeometry.DrawRadioDot(context, side, dot, check);
            }
        }
        if (HasFocus)
        {
            double focusInset = 0.5;
            var focus = new LogicalBounds(focusInset, focusInset, Math.Max(0, side - focusInset * 2), Math.Max(0, side - focusInset * 2));
            RgbColor focusEdge = FocusOutline ?? new(80, 160, 220);
            context.DrawRoundedBox(focus, side / 2, null, 1, focusEdge, focusEdge);
        }
    }
}

internal static class ChoiceMarkGeometry
{
    private static readonly (int X, int Y)[] Tick = [(1, 5), (2, 6), (3, 7), (4, 8), (5, 7), (6, 6), (7, 5), (8, 4), (9, 3), (10, 2)];

    internal static void DrawCheckBoxFrame(IControlDrawingContext context, LogicalBounds bounds, RgbColor edge, RgbColor lower)
    {
        double unit = Math.Min(1, Math.Min(bounds.Width, bounds.Height));
        if (unit <= 0) return;
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, bounds.Width, unit), edge);
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, unit, bounds.Height), edge);
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Bottom - unit, bounds.Width, unit), lower);
        context.FillRectangle(new LogicalBounds(bounds.Right - unit, bounds.Y, unit, bounds.Height), lower);
    }

    internal static void DrawTick(IControlDrawingContext context, LogicalBounds bounds, double unit, RgbColor colour)
    {
        foreach (var (x, y) in Tick)
            context.FillRectangle(new LogicalBounds(bounds.X + x * unit, bounds.Y + y * unit,
                2 * unit, 2 * unit), colour);
    }

    internal static void DrawRadioDot(IControlDrawingContext context, double side, double dot, RgbColor colour)
    {
        double x = (side - dot) / 2, y = (side - dot) / 2;
        context.DrawRoundedBox(new LogicalBounds(x, y, dot, dot), dot / 2,
            new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue), 0, null, null);
    }
}

internal sealed record SliderDrawing(int Value, int Minimum, int Maximum, RgbColor Foreground, RgbColor TrackColor,
    RgbColor FocusOutlineColor, bool HasFocus, CapturedBoxDecoration? CompiledFace = null,
    RgbColor? TrackTopEdgeColor = null, RgbColor? TrackBottomEdgeColor = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        const double thumbSize = Slider.ThumbSize;
        double travel = Math.Max(0, width - thumbSize);
        double normalized = Maximum == Minimum ? 0 : ((long)Value - Minimum) / (double)((long)Maximum - Minimum);
        double thumbX = thumbSize / 2 + travel * normalized;
        double trackY = Math.Max(0, (height - 4) / 2);
        double trackWidth = Math.Max(0, width - thumbSize);
        if (trackWidth > 0)
        {
            var track = new LogicalBounds(thumbSize / 2, trackY, trackWidth, Math.Min(4, height));
            context.FillRectangle(track, TrackColor);
            if (track.Height > 1 && TrackTopEdgeColor is { } topEdge)
                context.FillRectangle(new LogicalBounds(track.X, track.Y, track.Width, 1), topEdge);
            if (track.Height > 1 && TrackBottomEdgeColor is { } bottomEdge)
                context.FillRectangle(new LogicalBounds(track.X, track.Bottom - 1, track.Width, 1), bottomEdge);
        }
        double thumbY = Math.Max(0, (height - Math.Min(thumbSize, height)) / 2);
        var thumb = new LogicalBounds(thumbX - thumbSize / 2, thumbY,
            Math.Min(thumbSize, Math.Max(0, width - (thumbX - thumbSize / 2))), Math.Min(thumbSize, height));
        if (CompiledFace is { } face)
        {
            if (face.BackgroundImage is null) context.FillRectangle(thumb, Foreground);
            ControlFrame.DrawDecoration(context, thumb, face);
        }
        else context.FillRectangle(thumb, Foreground);
        if (HasFocus)
        {
            context.FillRectangle(new LogicalBounds(0, 0, width, 1), FocusOutlineColor);
            if (height > 1) context.FillRectangle(new LogicalBounds(0, height - 1, width, 1), FocusOutlineColor);
            if (height > 2) { context.FillRectangle(new LogicalBounds(0, 1, 1, height - 2), FocusOutlineColor); if (width > 1) context.FillRectangle(new LogicalBounds(width - 1, 1, 1, height - 2), FocusOutlineColor); }
        }
    }
}

internal sealed record TextEditorDrawing(string Text, int Anchor, int Caret, bool HasFocus, RgbColor Foreground,
    RgbaColor? BackgroundColor, RgbColor FrameColor, RgbColor SelectionBackgroundColor, double ScrollX, double ScrollY,
    TextEditorGeometry Geometry, string Placeholder, TextEditorGeometry? PlaceholderGeometry,
    TextEditorHighlightingSnapshot? HighlightingSnapshot = null, int CaretVisualLine = -1,
    bool ShowVerticalScrollBar = false, bool ShowHorizontalScrollBar = false,
    RgbaColor? ScrollBarTrackColour = null,
    RgbColor? ScrollBarThumbColour = null, CapturedBoxDecoration? CompiledScrollBarFace = null,
    RgbColor? FarEdgeColor = null, ScrollBarPaintStyle? ScrollBarPaint = null) : ControlDrawing
{
    internal const double FrameInsets = 2;
    private const double ScrollBarGutter = ScrollBar.ThumbWidth + 6;

    internal static LogicalBounds InnerBounds(LogicalBounds bounds) =>
        new(bounds.X + 1, bounds.Y + 1, Math.Max(0, bounds.Width - FrameInsets), Math.Max(0, bounds.Height - FrameInsets));

    internal static TextEditorViewportLayout GetViewportLayout(LogicalBounds bounds, bool showVerticalScrollBar,
        bool showHorizontalScrollBar)
    {
        LogicalBounds inner = InnerBounds(bounds);
        double verticalWidth = showVerticalScrollBar ? Math.Min(ScrollBarGutter, inner.Width) : 0;
        double horizontalHeight = showHorizontalScrollBar ? Math.Min(ScrollBarGutter, inner.Height) : 0;
        LogicalBounds text = new(inner.X, inner.Y, Math.Max(0, inner.Width - verticalWidth),
            Math.Max(0, inner.Height - horizontalHeight));
        LogicalBounds verticalTrack = showVerticalScrollBar
            ? new(inner.Right - verticalWidth, inner.Y, verticalWidth, text.Height) : default;
        LogicalBounds horizontalTrack = showHorizontalScrollBar
            ? new(inner.X, inner.Bottom - horizontalHeight, text.Width, horizontalHeight) : default;
        LogicalBounds corner = showVerticalScrollBar && showHorizontalScrollBar
            ? new(inner.Right - verticalWidth, inner.Bottom - horizontalHeight, verticalWidth, horizontalHeight) : default;
        return new(text, verticalTrack, horizontalTrack, corner);
    }

    internal static LogicalBounds VerticalScrollBarTrackBounds(LogicalBounds bounds, bool enabled, bool horizontalEnabled = false)
        => GetViewportLayout(bounds, enabled, horizontalEnabled).VerticalTrack;

    internal static LogicalBounds HorizontalScrollBarTrackBounds(LogicalBounds bounds, bool enabled, bool verticalEnabled = false)
        => GetViewportLayout(bounds, verticalEnabled, enabled).HorizontalTrack;

    internal static LogicalBounds SharedScrollBarCornerBounds(LogicalBounds bounds, bool showVertical, bool showHorizontal)
        => GetViewportLayout(bounds, showVertical, showHorizontal).Corner;

    internal static LogicalBounds TextBounds(LogicalBounds bounds, bool showVerticalScrollBar = false, bool showHorizontalScrollBar = false)
        => GetViewportLayout(bounds, showVerticalScrollBar, showHorizontalScrollBar).Text;

    internal static TextEditorScrollBarLayout GetVerticalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool horizontalEnabled, bool hasDocument, double extent)
    {
        TextEditorViewportLayout viewport = GetViewportLayout(bounds, enabled, horizontalEnabled);
        LogicalBounds track = viewport.VerticalTrack;
        double viewportLength = viewport.Text.Height;
        double range = hasDocument && double.IsFinite(extent) && double.IsFinite(viewportLength)
            ? Math.Max(0, extent - viewportLength) : 0;
        return new(track, hasDocument ? extent : 0, viewportLength, range,
            range > 0 && viewportLength > 0 && track.Width > 0 && track.Height > 0);
    }

    internal static TextEditorScrollBarLayout GetHorizontalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool verticalEnabled, bool hasDocument, double extent)
    {
        TextEditorViewportLayout viewport = GetViewportLayout(bounds, verticalEnabled, enabled);
        LogicalBounds track = viewport.HorizontalTrack;
        double viewportLength = Math.Max(0, viewport.Text.Width - 1);
        double range = hasDocument && double.IsFinite(extent) && double.IsFinite(viewportLength)
            ? Math.Max(0, extent - viewportLength) : 0;
        return new(track, hasDocument ? extent : 0, viewportLength, range,
            range > 0 && viewportLength > 0 && track.Width > 0 && track.Height > 0);
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        var border = FrameColor;
        double edge = Math.Min(1, Math.Min(width, height));
        if (edge > 0 && FarEdgeColor is { } farEdgeColor)
        {
            context.FillRectangle(new LogicalBounds(0, 0, width, edge), border);
            context.FillRectangle(new LogicalBounds(0, edge, edge, Math.Max(0, height - edge * 2)), border);
            context.FillRectangle(new LogicalBounds(0, Math.Max(0, height - edge), width, edge), farEdgeColor);
            context.FillRectangle(new LogicalBounds(Math.Max(0, width - edge), edge, edge, Math.Max(0, height - edge * 2)), farEdgeColor);
        }
        else if (edge > 0)
        {
            context.FillRectangle(new LogicalBounds(0, 0, width, edge), border);
            if (height > edge) context.FillRectangle(new LogicalBounds(0, height - edge, width, edge), border);
            if (width > edge && height > 2 * edge)
            {
                context.FillRectangle(new LogicalBounds(0, edge, edge, height - 2 * edge), border);
                context.FillRectangle(new LogicalBounds(width - edge, edge, edge, height - 2 * edge), border);
            }
        }
        var outerBounds = new LogicalBounds(0, 0, width, height);
        var textBounds = TextBounds(outerBounds, ShowVerticalScrollBar, ShowHorizontalScrollBar);
        if (Text.Length == 0 && Placeholder.Length != 0 && PlaceholderGeometry is { } placeholderGeometry)
            context.DrawTextEditor(placeholderGeometry, Placeholder, 0, 0, 0, 0, Foreground, SelectionBackgroundColor,
                textBounds, hasFocus: false);
        context.DrawTextEditor(Geometry, Text, Anchor, Caret, ScrollX, ScrollY, Foreground, SelectionBackgroundColor,
            textBounds, HasFocus, HighlightingSnapshot, CaretVisualLine);
        if (ShowVerticalScrollBar)
            DrawScrollBar(context, GetVerticalScrollBarLayout(outerBounds, enabled: true,
                horizontalEnabled: ShowHorizontalScrollBar,
                hasDocument: Text.Length != 0, extent: Geometry.ContentHeight), ScrollBarOrientation.Vertical, ScrollY);
        if (ShowHorizontalScrollBar)
            DrawScrollBar(context, GetHorizontalScrollBarLayout(outerBounds, enabled: true,
                verticalEnabled: ShowVerticalScrollBar, hasDocument: Text.Length != 0, extent: Geometry.ContentWidth),
                ScrollBarOrientation.Horizontal, ScrollX);
    }

    private void DrawScrollBar(IControlDrawingContext context, TextEditorScrollBarLayout layout,
        ScrollBarOrientation orientation, double offset)
    {
        if (!layout.IsVisible) return;
        LogicalBounds track = layout.Track;
        if (ScrollBarPaint?.TrackColour is { } authoredTrackColour) context.FillRectangle(track, authoredTrackColour);
        else if (ScrollBarTrackColour is { } trackColour) context.FillRectangle(track, trackColour);
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, layout.Extent, layout.ViewportLength, offset, orientation);
        LogicalBounds separator = orientation == ScrollBarOrientation.Vertical
            ? new(track.X, track.Y, 1, track.Height)
            : new(track.X, track.Y, track.Width, 1);
        context.FillRectangle(separator, FrameColor);
        if (thumb.Width <= 0 || thumb.Height <= 0) return;
        ScrollBarDrawing.DrawThumb(context, track, thumb, orientation, ScrollBarPaint,
            ScrollBarThumbColour ?? FrameworkStyleDefaults.Foreground, CompiledScrollBarFace);
    }
}

internal readonly record struct TextEditorViewportLayout(LogicalBounds Text, LogicalBounds VerticalTrack,
    LogicalBounds HorizontalTrack, LogicalBounds Corner);

internal readonly record struct TextEditorScrollBarLayout(LogicalBounds Track, double Extent,
    double ViewportLength, double Range, bool IsVisible);

internal sealed record PreviewDrawing(ControlFrame Frame, LogicalBounds Viewport, PreviewSelectionOutline? Selected,
    PreviewInsertionMarker? Insertion, PreviewDesignerInsertionMarker? DesignerInsertion, IDisposable Lease) : ControlDrawing, IDisposable
{
    internal IDisposable? FrameLease { get; init; }

    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        context.DrawPreviewFrame(Frame, Viewport.Width, Viewport.Height, Selected, Insertion, DesignerInsertion);

    public void Dispose()
    {
        Exception? failure = null;
        try
        {
            if (FrameLease is { } frameLease) frameLease.Dispose();
            else Frame.Dispose();
        }
        catch (Exception error) { failure = error; }
        try { Lease.Dispose(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

internal readonly record struct CapturedBorderEdge(double Width, RgbColor? Colour);
internal sealed record CapturedBoxDecoration(RgbaColor? Background, CapturedBorderEdge Left, CapturedBorderEdge Right,
    CapturedBorderEdge Top, CapturedBorderEdge Bottom, double Radius = 0, InsetBoxShadow? Shadow = null,
    CssVerticalGradient? BackgroundImage = null);
internal readonly record struct CapturedControl(ControlDrawing? Drawing, LogicalBounds Bounds, LogicalBounds ContentBounds,
    CapturedBoxDecoration? Decoration, bool ForceDrawWhenOffscreen, LogicalBounds Clip, UiNode? Origin = null);

internal readonly record struct CaretDamageCandidate(TextBox Control, long AttachmentVersion, int OldCaret,
    int NewCaret, long VisualSerial);

internal sealed class ControlFrame : ICapturedDrawingFrame
{
    private readonly IReadOnlyList<CapturedControl> _controls;
    private readonly IReadOnlyList<CapturedControl> _drawOrder;

    internal ControlFrame(CapturedControl[] controls, long visualSerial = 0, CaretDamageCandidate? caretDamage = null,
        bool hasActiveTransitions = false)
        : this(controls, controls, visualSerial, caretDamage, hasActiveTransitions) { }
    internal ControlFrame(CapturedControl[] controls, CapturedControl[] drawOrder, long visualSerial = 0,
        CaretDamageCandidate? caretDamage = null, bool hasActiveTransitions = false)
    {
        _controls = Array.AsReadOnly(controls);
        _drawOrder = Array.AsReadOnly(drawOrder);
        VisualSerial = visualSerial;
        CaretDamage = caretDamage;
        HasActiveTransitions = hasActiveTransitions;
    }

    internal IReadOnlyList<CapturedControl> Controls => _controls;
    internal IReadOnlyList<CapturedControl> DrawOrder => _drawOrder;
    internal long VisualSerial { get; }
    internal CaretDamageCandidate? CaretDamage { get; }
    internal bool HasActiveTransitions { get; }

    internal bool CanReuseForPreview()
    {
        foreach (CapturedControl control in _controls)
            if (control.Origin is { } origin && !IsStockPreviewOrigin(origin)) return false;
        foreach (CapturedControl control in _drawOrder)
        {
            if (control.Origin is { } origin && !IsStockPreviewOrigin(origin)) return false;
            if (control.Drawing is { } drawing && !IsImmutablePreviewDrawing(drawing)) return false;
        }
        return true;
    }

    private static bool IsStockPreviewOrigin(UiNode origin)
    {
        Type type = origin.GetType();
        return type == typeof(Label) || type == typeof(Rectangle) || type == typeof(Button) ||
            type == typeof(ToggleButton) || type == typeof(LinkLabel) || type == typeof(DropDownList) ||
            type == typeof(CheckBox) || type == typeof(RadioButton) || type == typeof(Slider) ||
            type == typeof(TextBox) || type == typeof(TextEditor) || type == typeof(ProgressBar) ||
            type == typeof(Image) || type == typeof(TreeView);
    }

    private static bool IsImmutablePreviewDrawing(ControlDrawing drawing) => drawing switch
    {
        LabelDrawing label => label.Icon is null || label.Icon is DecodedRasterImage,
        PreparedLabelDrawing label => label.Layout is not null && (label.Icon is null || label.Icon is DecodedRasterImage),
        PreparedInlineDrawing inline => inline.Layout is not null &&
            inline.Palette is System.Collections.ObjectModel.ReadOnlyCollection<RgbColor> &&
            inline.Backgrounds is System.Collections.ObjectModel.ReadOnlyCollection<RgbaColor?> &&
            inline.VisibleOwners is System.Collections.ObjectModel.ReadOnlyCollection<bool>,
        RectangleDrawing => true,
        RoundedOutlineDrawing => true,
        TreeViewBranchGuidesDrawing guides => guides.Cores is LogicalBounds[] && guides.Halos is LogicalBounds[],
        ImageDrawing image => image.Source is null || image.Source.Decoded is DecodedRasterImage,
        ButtonDrawing button => (button.RowImage is null || button.RowImage is DecodedRasterImage) &&
            (button.Icon is null || button.Icon is DecodedRasterImage),
        ToggleButtonDrawing => true,
        LinkLabelDrawing => true,
        DropDownListDrawing => true,
        CheckBoxDrawing => true,
        RadioButtonDrawing => true,
        SliderDrawing => true,
        ProgressBarDrawing => true,
        TextBoxDrawing textBox => textBox.Geometry is null || textBox.Geometry is TextEditorGeometry,
        TextEditorDrawing editor => editor.Geometry is not null &&
            (editor.PlaceholderGeometry is null || editor.PlaceholderGeometry is TextEditorGeometry) &&
            (editor.HighlightingSnapshot is null || editor.HighlightingSnapshot is TextEditorHighlightingSnapshot),
        _ => false
    };

    internal static ControlFrame CombineOwned(ControlFrame first, ControlFrame second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return new ControlFrame(first._controls.Concat(second._controls).ToArray(),
            first._drawOrder.Concat(second._drawOrder).ToArray());
    }

    internal IEnumerable<CapturedControl> ForDrawing(LogicalBounds viewport)
    {
        foreach (var control in _drawOrder)
            if (control.ForceDrawWhenOffscreen || control.Clip.Intersects(viewport) && control.Bounds.Intersects(viewport))
                yield return control;
    }

    internal void Draw(IControlDrawingContext context, LogicalBounds viewport)
        => Draw(context, viewport, 0, 0, null);

    internal void Draw(IControlDrawingContext context, LogicalBounds viewport, double offsetX, double offsetY,
        LogicalBounds? clipBounds)
        => DrawClipped(context, viewport, offsetX, offsetY, clipBounds);

    internal int DrawClipped(IControlDrawingContext context, LogicalBounds viewport, double offsetX, double offsetY,
        LogicalBounds? clipBounds)
    {
        ArgumentNullException.ThrowIfNull(context);
        int replayCount = 0;
        foreach (CapturedControl original in _drawOrder)
        {
            CapturedControl control = original;
            if (offsetX != 0 || offsetY != 0)
                control = control with
                {
                    Bounds = new(control.Bounds.X + offsetX, control.Bounds.Y + offsetY, control.Bounds.Width, control.Bounds.Height),
                    Clip = new(control.Clip.X + offsetX, control.Clip.Y + offsetY, control.Clip.Width, control.Clip.Height)
                };
            if (clipBounds is { } clip) control = control with { Clip = control.Clip.Intersect(clip) };
            if (!control.ForceDrawWhenOffscreen && !control.Bounds.Intersect(control.Clip).Intersects(viewport)) continue;
            if (control.Decoration is null && control.Drawing is null) continue;
            replayCount++;
            if (control.Decoration is { } decoration)
            {
                using (BeginScope(context, control.Bounds, control.Clip))
                    DrawDecoration(context, new LogicalBounds(0, 0, control.Bounds.Width, control.Bounds.Height),
                        decoration);
            }
            if (control.Drawing is { } drawing)
            {
                var contentBounds = new LogicalBounds(control.Bounds.X + control.ContentBounds.X,
                    control.Bounds.Y + control.ContentBounds.Y, control.ContentBounds.Width, control.ContentBounds.Height);
                using (BeginScope(context, contentBounds, control.Clip))
                    drawing.Draw(context, contentBounds.Width, contentBounds.Height);
            }
        }
        return replayCount;
    }

    void ICapturedDrawingFrame.Draw(IControlDrawingContext context, LogicalBounds viewport) => Draw(context, viewport);

    public void Dispose()
    {
        var disposed = new HashSet<ControlDrawing>(ReferenceEqualityComparer.Instance);
        List<Exception>? errors = null;
        foreach (CapturedControl control in _drawOrder)
        {
            if (control.Drawing is not IDisposable resource || !disposed.Add(control.Drawing)) continue;
            try { resource.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more drawing capture resources failed to release.", errors);
    }

    private static IDisposable BeginScope(IControlDrawingContext context, LogicalBounds bounds, LogicalBounds clip)
    {
        LogicalBounds effective = bounds.Intersect(clip);
        return effective == bounds ? context.BeginControl(bounds) : context.BeginControl(bounds, effective);
    }

    internal static void DrawDecoration(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration)
    {
        double width = bounds.Width, height = bounds.Height;
        if (width <= 0 || height <= 0) return;
        if (decoration.Radius > 0)
        {
            context.DrawRoundedBox(bounds, decoration.Radius,
                decoration.BackgroundImage is null ? decoration.Background : null,
                decoration.Left.Width, decoration.Left.Colour, decoration.Bottom.Colour);
            if (decoration.BackgroundImage is not null)
                GradientPainter.DrawVertical(context, decoration.BackgroundImage,
                    bounds.X + decoration.Left.Width, bounds.Y + decoration.Top.Width,
                    Math.Max(0, width - decoration.Left.Width - decoration.Right.Width),
                    Math.Max(0, height - decoration.Top.Width - decoration.Bottom.Width),
                    decoration.Radius - Math.Max(Math.Max(decoration.Left.Width, decoration.Right.Width),
                        Math.Max(decoration.Top.Width, decoration.Bottom.Width)));
            return;
        }
        if (decoration.BackgroundImage is not null)
            GradientPainter.DrawVertical(context, decoration.BackgroundImage,
                bounds.X + decoration.Left.Width, bounds.Y + decoration.Top.Width,
                Math.Max(0, width - decoration.Left.Width - decoration.Right.Width),
                Math.Max(0, height - decoration.Top.Width - decoration.Bottom.Width), 0);
        else if (decoration.Background is { } background)
            context.FillRectangle(bounds, background);

        double top = Math.Min(height, decoration.Top.Width);
        double bottom = Math.Min(Math.Max(0, height - top), decoration.Bottom.Width);
        double left = Math.Min(width, decoration.Left.Width);
        double right = Math.Min(Math.Max(0, width - left), decoration.Right.Width);
        if (top > 0 && decoration.Top.Colour is { } topColour)
            context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, width, top), topColour);
        if (bottom > 0 && decoration.Bottom.Colour is { } bottomColour)
            context.FillRectangle(new LogicalBounds(bounds.X, bounds.Bottom - bottom, width, bottom), bottomColour);
        double middleHeight = Math.Max(0, height - top - bottom);
        if (left > 0 && middleHeight > 0 && decoration.Left.Colour is { } leftColour)
            context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y + top, left, middleHeight), leftColour);
        if (right > 0 && middleHeight > 0 && decoration.Right.Colour is { } rightColour)
            context.FillRectangle(new LogicalBounds(bounds.Right - right, bounds.Y + top, right, middleHeight), rightColour);

        // An inset shadow starts at the padding edge and paints above the background, below content.
        double innerWidth = Math.Max(0, width - left - right);
        if (decoration.Shadow is not { Spread: > 0 } shadow || innerWidth == 0 || middleHeight == 0) return;
        double shadowTop = Math.Min(middleHeight, shadow.Spread);
        double shadowBottom = Math.Min(middleHeight - shadowTop, shadow.Spread);
        double shadowLeft = Math.Min(innerWidth, shadow.Spread);
        double shadowRight = Math.Min(innerWidth - shadowLeft, shadow.Spread);
        context.FillRectangle(new LogicalBounds(bounds.X + left, bounds.Y + top, innerWidth, shadowTop), shadow.Colour);
        if (shadowBottom > 0)
            context.FillRectangle(new LogicalBounds(bounds.X + left, bounds.Bottom - bottom - shadowBottom, innerWidth, shadowBottom), shadow.Colour);
        double shadowMiddleHeight = middleHeight - shadowTop - shadowBottom;
        if (shadowMiddleHeight > 0)
        {
            context.FillRectangle(new LogicalBounds(bounds.X + left, bounds.Y + top + shadowTop, shadowLeft, shadowMiddleHeight), shadow.Colour);
            if (shadowRight > 0)
                context.FillRectangle(new LogicalBounds(bounds.Right - right - shadowRight, bounds.Y + top + shadowTop, shadowRight, shadowMiddleHeight), shadow.Colour);
        }
    }

}
