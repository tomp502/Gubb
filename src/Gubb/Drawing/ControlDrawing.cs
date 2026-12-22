using Gubb.Controls;
using Gubb.Assets;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Drawing;

internal abstract record ControlDrawing
{
    internal virtual bool RequestsNextFrame => false;
    internal abstract void Draw(IControlDrawingContext context, double width, double height);
}

internal sealed record LabelDrawing(string Text, string? FontFamily, double FontSize, RgbColor Foreground,
    RgbaColor? BackgroundColor = null, object? FontFamilyRequestIdentity = null,
    TextAlignment Alignment = TextAlignment.Left, FontWeight Weight = FontWeight.Normal,
    CapturedIcon? Icon = null, double TextOffset = 0, double IconSlotHeight = 16) : ControlDrawing
{
    // Request identity tracks backend resolution, not the drawing's visual value.
    public bool Equals(LabelDrawing? other) => other is not null && Text == other.Text && FontFamily == other.FontFamily &&
        FontSize.Equals(other.FontSize) && Foreground == other.Foreground && BackgroundColor == other.BackgroundColor && Alignment == other.Alignment && Weight == other.Weight &&
        Equals(Icon, other.Icon) && TextOffset.Equals(other.TextOffset) && IconSlotHeight.Equals(other.IconSlotHeight);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Text); hash.Add(FontFamily); hash.Add(FontSize); hash.Add(Foreground);
        hash.Add(BackgroundColor); hash.Add(Alignment); hash.Add(Weight); hash.Add(Icon); hash.Add(TextOffset); hash.Add(IconSlotHeight);
        return hash.ToHashCode();
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LabelDrawingGeometry.DrawIcon(context, Icon, 0, (height - IconSlotHeight) / 2, IconSlotHeight);
        context.DrawText(Text, FontFamily, FontSize, Foreground, new LogicalBounds(TextOffset, 0, Math.Max(0, width - TextOffset), height),
            FontFamilyRequestIdentity, Alignment, Weight);
    }
}

internal sealed record PreparedLabelDrawing(PreparedTextLayout Layout, RgbColor Foreground, RgbaColor? BackgroundColor = null,
    TextAlignment Alignment = TextAlignment.Left, CapturedIcon? Icon = null, double TextOffset = 0, double IconSlotHeight = 16) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LabelDrawingGeometry.DrawIcon(context, Icon, 0, (height - IconSlotHeight) / 2, IconSlotHeight);
        context.DrawPreparedText(Layout, Foreground, new LogicalBounds(TextOffset, 0, Math.Max(0, width - TextOffset), height), Alignment);
    }
}

internal static class LabelDrawingGeometry
{
    internal static LogicalBounds FitIcon(CapturedIcon icon, LogicalBounds bounds)
    {
        double aspectRatio = icon.AspectRatio;
        double slotAspectRatio = bounds.Width / bounds.Height;
        double imageWidth = aspectRatio >= slotAspectRatio ? bounds.Width : bounds.Height * aspectRatio;
        double imageHeight = aspectRatio >= slotAspectRatio ? bounds.Width / aspectRatio : bounds.Height;
        return new LogicalBounds(bounds.X + (bounds.Width - imageWidth) / 2,
            bounds.Y + (bounds.Height - imageHeight) / 2, imageWidth, imageHeight);
    }

    internal static LogicalBounds FitIcon(CapturedIcon icon, double x, double y, double size) =>
        FitIcon(icon, new LogicalBounds(x, y, size, size));

    internal static void DrawIcon(IControlDrawingContext context, CapturedIcon? icon, double x, double y, double size)
    {
        if (icon is null || !context.SupportsRasterImages) return;
        context.DrawImage(icon.Value, FitIcon(icon.Value, x, y, size));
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

internal sealed record CustomControlDrawing(IReadOnlyList<CustomDrawingCommand> Commands,
    double OffsetX = 0, double OffsetY = 0) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        foreach (CustomDrawingCommand command in Commands)
        {
            switch (command)
            {
                case CustomFillRectangle fill:
                    context.FillRectangle(Translate(fill.Bounds), fill.Colour);
                    break;
                case CustomRoundedBox rounded:
                    DrawRoundedBox(context, rounded, Translate(rounded.Bounds));
                    break;
                case CustomDrawText text:
                    context.DrawPreparedText(text.Layout, text.Foreground, Translate(text.Bounds), text.Alignment);
                    break;
                case CustomDrawImage image:
                    if (context.SupportsRasterImages) context.DrawImage(image.Image, Translate(image.Bounds));
                    break;
                case CustomBaseContentMarker:
                    break;
                default:
                    throw new InvalidOperationException("The captured custom drawing command is unsupported.");
            }
        }

        LogicalBounds Translate(LogicalBounds bounds) => new(bounds.X + OffsetX, bounds.Y + OffsetY,
            bounds.Width, bounds.Height);
    }

    private static void DrawRoundedBox(IControlDrawingContext context, CustomRoundedBox rounded,
        LogicalBounds bounds)
    {
        RgbColor? bottomColour = rounded.BottomBorderColour ?? rounded.BorderColour;
        if (rounded.BorderWidth <= 0 || bottomColour == rounded.BorderColour)
        {
            context.DrawRoundedBox(bounds, rounded.Radius, rounded.Background, rounded.BorderWidth,
                rounded.BorderColour, bottomColour);
            return;
        }

        // The backend rounded-box operation cannot represent different edge colours.
        // Keep the lower edge's colour and curve consistent on both renderers.
        if (rounded.Background is not null)
            context.DrawRoundedBox(bounds, rounded.Radius, rounded.Background, 0, null, null);
        var mainEdge = new CapturedBorderEdge(rounded.BorderWidth, rounded.BorderColour);
        var bottomEdge = new CapturedBorderEdge(rounded.BorderWidth, bottomColour);
        var decoration = new CapturedBoxDecoration(null, mainEdge, mainEdge, mainEdge, bottomEdge,
            rounded.Radius);
        RoundedBoxPainter.DrawDecoration(context, bounds, decoration, context.PixelScale);
    }
}

internal sealed record SequentialControlDrawing(IReadOnlyList<ControlDrawing> Drawings) : ControlDrawing, IDisposable
{
    internal override bool RequestsNextFrame => Drawings.Any(drawing => drawing.RequestsNextFrame);

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        foreach (ControlDrawing drawing in Drawings) drawing.Draw(context, width, height);
    }

    public void Dispose()
    {
        var disposed = new HashSet<ControlDrawing>(ReferenceEqualityComparer.Instance);
        List<Exception>? errors = null;
        foreach (ControlDrawing drawing in Drawings)
        {
            if (drawing is not IDisposable resource || !disposed.Add(drawing)) continue;
            try { resource.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more drag drawing resources failed to release.", errors);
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

internal sealed record ImageDrawing(CapturedIcon? Source, ImageFit Fit = ImageFit.Contain) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (Source is not { } source || width <= 0 || height <= 0) return;
        double imageWidth = width;
        double imageHeight = height;
        if (Fit is ImageFit.Contain or ImageFit.Cover)
        {
            double boxAspectRatio = width / height;
            bool widerThanSource = boxAspectRatio > source.AspectRatio;
            bool adjustWidth = Fit == ImageFit.Contain ? widerThanSource : !widerThanSource;
            if (adjustWidth)
                imageWidth = height * source.AspectRatio;
            else
                imageHeight = width / source.AspectRatio;
        }

        context.DrawImage(source, new LogicalBounds((width - imageWidth) / 2, (height - imageHeight) / 2,
            imageWidth, imageHeight));
    }
}

internal readonly record struct ButtonLeadingArtwork(DecodedRasterImage? Image, CapturedIcon? FallbackImage,
    double IconLeading, double IconSize, double TextOffset);

internal sealed record ButtonDrawing(string Caption, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily = null, TextAlignment Alignment = TextAlignment.Left, bool? CheckState = null,
    FontWeight Weight = FontWeight.Normal,
    CapturedIcon? Icon = null, double? CaptionAdvance = null, bool IconSlotReserved = false,
    ChoiceArtworkState? ChoiceArtwork = null, double IconSlotWidth = 20, double IconSlotHeight = 16,
    ButtonLeadingArtwork? LeadingArtwork = null,
    CapturedIcon? ButtonArtworkImage = null, bool UsesButtonArtwork = false,
    (double Width, double Height)? ButtonArtworkExtent = null,
    bool HasMenuArtworkSlot = false, bool IsMenuSubmenu = false,
    CapturedIcon? MenuSubmenuArtwork = null, double? MenuDividerPosition = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LogicalBounds contentBounds = new(0, 0, width, height);
        LogicalBounds markerBounds = HasMenuArtworkSlot
            ? CheckMarkerGeometry.Bounds(new LogicalBounds(0, 0,
                MenuDividerPosition ?? IconSlotWidth, height))
            : CheckState.HasValue ? CheckMarkerGeometry.Bounds(contentBounds) : default;
        if (HasMenuArtworkSlot && ChoiceArtwork is { FarEdge: { } gutterColour } &&
            MenuDividerPosition is { } dividerPosition && dividerPosition > 0 && dividerPosition < width)
            context.FillRectangle(new LogicalBounds(dividerPosition, 0, 1, height), gutterColour);
        double offset = HasMenuArtworkSlot ? IconSlotWidth : CheckState.HasValue ? CheckMarkerGeometry.SlotWidth(width) : 0;
        if (HasMenuArtworkSlot)
        {
            if (CheckState == true && ChoiceArtwork is { HasMarkImage: true, MarkImage: { } menuCheck } &&
                context.SupportsRasterImages)
            {
                double extent = Math.Min(IconSlotHeight, Math.Min(markerBounds.Width, markerBounds.Height));
                if (extent > 0)
                {
                    double x = markerBounds.X + (markerBounds.Width - extent) / 2;
                    double y = markerBounds.Y + (markerBounds.Height - extent) / 2;
                    context.DrawImage(menuCheck, LabelDrawingGeometry.FitIcon(menuCheck, x, y, extent));
                }
            }
        }
        else if (CheckState is { } checkedValue)
        {
            var marker = new CheckBoxDrawing(checkedValue, false, false, Foreground,
                new RgbColor(80, 160, 220), null, ChoiceArtwork);
            marker.DrawAt(context, markerBounds);
        }
        double rowTextOffset = 0;
        if (LeadingArtwork is { } leadingArtwork)
        {
            double iconY = Math.Max(0, (height - leadingArtwork.IconSize) / 2);
            if (leadingArtwork.Image is { } rowImage && context.SupportsRasterImages)
                context.DrawImage(rowImage, new LogicalBounds(offset + leadingArtwork.IconLeading, iconY,
                    leadingArtwork.IconSize, leadingArtwork.IconSize));
            else if (leadingArtwork.FallbackImage is { } fallback && context.SupportsRasterImages)
                context.DrawImage(fallback, new LogicalBounds(offset + leadingArtwork.IconLeading, iconY,
                    leadingArtwork.IconSize, leadingArtwork.IconSize));
            rowTextOffset = leadingArtwork.TextOffset;
        }
        else if (IconSlotReserved)
        {
            double iconSize = IconSlotHeight;
            double iconGap = Math.Max(0, IconSlotWidth - iconSize);
            double captionAdvance = CaptionAdvance ?? (Alignment is TextAlignment.Left ? 0 :
                throw new InvalidOperationException("Button icon drawing requires a measured caption advance."));
            double groupWidth = IconSlotWidth + captionAdvance;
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
            DrawCaption(context, new LogicalBounds(captionX, 0, Math.Max(0, width - captionX), height),
                TextAlignment.Left, verticalCenter: true);
            return;
        }
        double menuTextGap = HasMenuArtworkSlot ? MenuDividerPosition.HasValue ? 6 : 3 : 0;
        double trailingArtworkWidth = IsMenuSubmenu ? 16 : 0;
        double captionLeft = offset + rowTextOffset + menuTextGap;
        LogicalBounds captionBounds = new(captionLeft, 0,
            Math.Max(0, width - captionLeft - trailingArtworkWidth), height);
        DrawCaption(context, captionBounds, Alignment, verticalCenter: LeadingArtwork is null);
        if (IsMenuSubmenu)
        {
            double extent = Math.Min(16, Math.Max(0, height));
            double x = Math.Max(0, width - extent);
            double y = (height - extent) / 2;
            if (MenuSubmenuArtwork is { } submenuArtwork && context.SupportsRasterImages)
                context.DrawImage(submenuArtwork, LabelDrawingGeometry.FitIcon(submenuArtwork, x, y, extent));
            else
                context.DrawText("›", FontFamily, FontSize, Foreground,
                    new LogicalBounds(x, y, extent, extent), alignment: TextAlignment.Center,
                    fontWeight: Weight, verticalCenter: true);
        }
    }

    private void DrawCaption(IControlDrawingContext context, LogicalBounds bounds, TextAlignment alignment,
        bool verticalCenter)
    {
        if (UsesButtonArtwork)
        {
            if (ButtonArtworkImage is { } artwork && context.SupportsRasterImages)
            {
                LogicalBounds target = bounds;
                if (ButtonArtworkExtent is { } extent)
                {
                    double width = Math.Min(Math.Max(0, extent.Width), Math.Max(0, bounds.Width));
                    double height = Math.Min(Math.Max(0, extent.Height), Math.Max(0, bounds.Height));
                    if (width == 0 || height == 0) return;
                    target = new LogicalBounds(bounds.X + (bounds.Width - width) / 2,
                        bounds.Y + (bounds.Height - height) / 2, width, height);
                }
                double imageWidth = target.Width;
                double imageHeight = target.Height;
                double aspectRatio = artwork.AspectRatio;
                if (imageWidth / imageHeight > aspectRatio) imageWidth = imageHeight * aspectRatio;
                else imageHeight = imageWidth / aspectRatio;
                context.DrawImage(artwork, new LogicalBounds(target.X + (target.Width - imageWidth) / 2,
                    target.Y + (target.Height - imageHeight) / 2, imageWidth, imageHeight));
            }
            return;
        }
        context.DrawText(Caption, FontFamily, FontSize, Foreground, bounds,
            alignment: alignment, fontWeight: Weight, verticalCenter: verticalCenter);
    }

}

internal sealed record ToggleButtonDrawing(string Caption, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily, TextAlignment Alignment, bool IsChecked, bool IsPressed, bool HasFocus, FontWeight Weight,
    RgbColor PressedMarkColor, RgbColor FocusMarkColor, RgbColor CheckedDarkMarkInk, RgbColor CheckedLightMarkInk, double CheckedMarkHeight,
    double PressedStripThickness = 2, double FocusInset = 1, double FocusEdge = 1) : ControlDrawing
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
        if (IsChecked && width > 0 && height > 0 && CheckedMarkHeight > 0)
        {
            // Explicit paired inks keep an authored checked marker visible over any background.
            double half = width / 2;
            context.FillRectangle(new LogicalBounds(0, 0, half, Math.Min(CheckedMarkHeight, height)), CheckedDarkMarkInk);
            context.FillRectangle(new LogicalBounds(half, 0, width - half, Math.Min(CheckedMarkHeight, height)), CheckedLightMarkInk);
        }
        if (IsPressed && width > 0 && height > 0 && PressedStripThickness > 0)
        {
            context.FillRectangle(new LogicalBounds(0, Math.Max(0, height - PressedStripThickness), width, Math.Min(PressedStripThickness, height)), PressedMarkColor);
        }
        if (Caption.Length != 0) context.DrawText(Caption, FontFamily, FontSize, Foreground, bounds,
            alignment: Alignment, fontWeight: Weight, verticalCenter: true);
        if (HasFocus && width > FocusInset * 2 && height > FocusInset * 2 && FocusEdge > 0)
        {
            context.FillRectangle(new LogicalBounds(FocusInset, FocusInset, width - FocusInset * 2, FocusEdge), FocusMarkColor);
            context.FillRectangle(new LogicalBounds(FocusInset, height - FocusInset - FocusEdge, width - FocusInset * 2, FocusEdge), FocusMarkColor);
            if (height > FocusInset * 2 + FocusEdge * 2)
            {
                context.FillRectangle(new LogicalBounds(FocusInset, FocusInset + FocusEdge, FocusEdge, height - FocusInset * 2 - FocusEdge * 2), FocusMarkColor);
                context.FillRectangle(new LogicalBounds(width - FocusInset - FocusEdge, FocusInset + FocusEdge, FocusEdge, height - FocusInset * 2 - FocusEdge * 2), FocusMarkColor);
            }
        }
    }
}

internal sealed record LinkLabelDrawing(string Text, RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily, bool IsPressed, bool HasFocus, TextAlignment Alignment, FontWeight Weight,
    double IdleUnderlineThickness, double PressedUnderlineThickness, RgbColor FocusMarkColor,
    double FocusInset = 1, double FocusEdge = 1) : ControlDrawing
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
            if (HasFocus && width > FocusInset * 2 && height > FocusInset * 2 && FocusEdge > 0)
            {
                context.FillRectangle(new LogicalBounds(FocusInset, FocusInset, width - FocusInset * 2, FocusEdge), FocusMarkColor);
                context.FillRectangle(new LogicalBounds(FocusInset, height - FocusInset - FocusEdge, width - FocusInset * 2, FocusEdge), FocusMarkColor);
                if (height > FocusInset * 2 + FocusEdge * 2)
                {
                    context.FillRectangle(new LogicalBounds(FocusInset, FocusInset + FocusEdge, FocusEdge, height - FocusInset * 2 - FocusEdge * 2), FocusMarkColor);
                    context.FillRectangle(new LogicalBounds(width - FocusInset - FocusEdge, FocusInset + FocusEdge, FocusEdge, height - FocusInset * 2 - FocusEdge * 2), FocusMarkColor);
                }
            }
        }
    }
}

internal sealed record DropDownListDrawing(string Caption, string? FontFamily, double FontSize, RgbColor Foreground,
    RgbaColor? BackgroundColor, bool IsPressed, FontWeight Weight = FontWeight.Normal,
    CapturedBoxDecoration? DirectBorder = null, double ArrowWidth = 28, double TextLeadingInset = 6,
    double TextTrailingReserve = 2) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (BackgroundColor is { } background) context.FillRectangle(bounds, background);
        if (DirectBorder is { } border) RoundedBoxPainter.DrawDecoration(context, bounds, border);
        double arrowWidth = Math.Min(ArrowWidth, width);
        var textBounds = new LogicalBounds(TextLeadingInset, 1,
            Math.Max(0, width - arrowWidth - TextLeadingInset - TextTrailingReserve), Math.Max(0, height - 2));
        if (Caption.Length != 0) context.DrawText(Caption, FontFamily, FontSize, Foreground, textBounds,
            fontWeight: Weight, verticalCenter: true);
        double centreX = width - arrowWidth / 2;
        double centreY = height / 2;
        double direction = IsPressed ? -1 : 1;
        for (int row = 0; row < 4; row++)
        {
            double rowWidth = 7 - row * 2;
            context.FillRectangle(new LogicalBounds(centreX - rowWidth / 2, centreY + direction * (row - 1.5), rowWidth, 1), Foreground);
        }
    }
}

internal sealed record CheckBoxDrawing(bool IsChecked, bool IsPressed, bool HasFocus, RgbColor Foreground,
    RgbColor FocusOutlineColor, RgbaColor? BackgroundColor, ChoiceArtworkState? ChoiceArtwork = null,
    double MarkerSize = 20, double MarkerInset = 2, double MarkerEdge = 1, double MarkExtent = 12,
    double FocusEdge = 1, bool IsIndeterminate = false, bool IsSwitch = false) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        DrawAt(context, new LogicalBounds(0, 0, width, height));

    internal void DrawAt(IControlDrawingContext context, LogicalBounds bounds)
    {
        if (IsSwitch)
        {
            DrawSwitch(context, bounds);
            return;
        }
        double side = Math.Min(MarkerSize, Math.Max(0, Math.Min(bounds.Width, bounds.Height)));
        if (side <= 0) return;
        double inset = Math.Min(MarkerInset, side / 4);
        var box = new LogicalBounds(bounds.X + inset, bounds.Y + inset, Math.Max(0, side - inset * 2), Math.Max(0, side - inset * 2));
        if (ChoiceArtwork is { CanDrawChoiceFace: true } art && art.Edge is { } choiceEdge &&
            (art.Face.HasValue || art.Mark.HasValue || art.MenuMark.HasValue))
        {
            if (art.PaintOwnerBackground && art.ExplicitBackground && BackgroundColor is { } authoredBackground)
                context.FillRectangle(box, authoredBackground);
            if (!art.ExplicitBackground && art.Face is { } face) context.FillRectangle(box, face);
            ChoiceMarkGeometry.DrawCheckBoxFrame(context, box, choiceEdge, art.FarEdge ?? choiceEdge, MarkerEdge);
            if (IsChecked && !IsIndeterminate && ChoiceArtwork is not { HasMarkImage: true })
            {
                RgbColor mark = art.ExplicitForeground ? Foreground : art.MenuMark ?? art.Mark ?? Foreground;
                double unit = Math.Min(box.Width, box.Height) / 12;
                if (unit > 0) ChoiceMarkGeometry.DrawTick(context, box, unit, mark);
            }
        }
        else
        {
        if (BackgroundColor is { } background) context.FillRectangle(box, background);
        double edge = Math.Min(MarkerEdge, Math.Min(box.Width, box.Height));
        if (edge > 0)
        {
            context.FillRectangle(new LogicalBounds(box.X, box.Y, box.Width, edge), Foreground);
            context.FillRectangle(new LogicalBounds(box.X, box.Bottom - edge, box.Width, edge), Foreground);
            context.FillRectangle(new LogicalBounds(box.X, box.Y + edge, edge, Math.Max(0, box.Height - edge * 2)), Foreground);
            context.FillRectangle(new LogicalBounds(box.Right - edge, box.Y + edge, edge, Math.Max(0, box.Height - edge * 2)), Foreground);
        }
        if (IsChecked && !IsIndeterminate && ChoiceArtwork is not { HasMarkImage: true } && box.Width > 4 && box.Height > 4)
        {
            double markExtent = Math.Min(MarkExtent, Math.Max(0, Math.Min(box.Width, box.Height) - 4));
            double unit = markExtent / 12;
            if (unit > 0)
            {
                double markX = box.X + (box.Width - markExtent) / 2;
                double markY = box.Y + (box.Height - markExtent) / 2;
                ChoiceMarkGeometry.DrawTick(context, new LogicalBounds(markX, markY, markExtent, markExtent), unit, Foreground);
            }
        }
        }
        if (!IsIndeterminate && IsChecked && ChoiceArtwork is { HasMarkImage: true, MarkImage: { } image } artwork)
        {
            double boxExtent = Math.Min(box.Width, box.Height);
            double extent = artwork.MarkUsesFaceSlot
                ? boxExtent
                : Math.Min(MarkExtent, Math.Max(0, boxExtent - 4));
            if (extent > 0)
            {
                LogicalBounds iconBounds = LabelDrawingGeometry.FitIcon(image,
                    box.X + (box.Width - extent) / 2, box.Y + (box.Height - extent) / 2, extent);
                context.DrawImage(image, iconBounds);
            }
        }
        bool mixedMarkSuppressed = ChoiceArtwork is { HasMarkImage: true, MarkImage: null };
        if (IsIndeterminate && !mixedMarkSuppressed && box.Width > 4 && box.Height > 4)
        {
            double markSize = Math.Min(MarkExtent * 0.8, Math.Max(0, Math.Min(box.Width, box.Height) - 4));
            if (markSize > 0)
            {
                RgbColor mark = ChoiceArtwork is { CanDrawChoiceFace: true, Mark: { } colour } mixedArtwork && !mixedArtwork.ExplicitForeground
                    ? colour : Foreground;
                context.FillRectangle(new LogicalBounds(box.X + (box.Width - markSize) / 2,
                    box.Y + (box.Height - markSize) / 2, markSize, markSize), mark);
            }
        }
        if (HasFocus)
        {
            double focusEdge = Math.Min(FocusEdge, side);
            context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, side, focusEdge), FocusOutlineColor);
            if (side > focusEdge) context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y + side - focusEdge, side, focusEdge), FocusOutlineColor);
            if (side > 2 * focusEdge)
            {
                context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y + focusEdge, focusEdge, side - 2 * focusEdge), FocusOutlineColor);
                if (side > focusEdge) context.FillRectangle(new LogicalBounds(bounds.X + side - focusEdge, bounds.Y + focusEdge, focusEdge, side - 2 * focusEdge), FocusOutlineColor);
            }
        }
    }

    private void DrawSwitch(IControlDrawingContext context, LogicalBounds bounds)
    {
        double height = Math.Min(bounds.Height, bounds.Width / 2);
        double width = height * 2;
        double scale = height / 20;
        double thumb = height * 0.7;
        double inset = height * 0.15;
        if (height <= 0 || thumb <= 0) return;
        double x = bounds.X + (bounds.Width - width) / 2;
        double y = bounds.Y + (bounds.Height - height) / 2;
        var track = new LogicalBounds(x, y, width, height);
        ChoiceArtworkState? art = ChoiceArtwork;
        bool canDrawThemeFace = art is { CanDrawChoiceFace: true };
        RgbColor edge = canDrawThemeFace ? art?.Edge ?? Foreground : Foreground;
        RgbaColor? background = art?.ExplicitBackground == true ? BackgroundColor : null;
        RgbColor? trackColour = canDrawThemeFace && art?.ExplicitBackground != true
            ? !IsIndeterminate && IsChecked ? art?.Mark ?? art?.Face : art?.Face
            : null;
        if (trackColour is { } trackFill)
            background = new RgbaColor(trackFill.R, trackFill.G, trackFill.B, byte.MaxValue);
        RgbColor thumbColour = canDrawThemeFace && art is { ExplicitForeground: false }
            ? art?.FarEdge ?? art?.Face ?? Foreground
            : Foreground;
        double edgeWidth = MarkerEdge * scale;
        context.DrawRoundedBox(track, height / 2,
            background, edgeWidth, edge, edge);
        double thumbX = IsIndeterminate
            ? x + (width - thumb) / 2
            : IsChecked ? x + width - inset - thumb : x + inset;
        var thumbBounds = new LogicalBounds(thumbX, y + inset, thumb, thumb);
        bool focusThumb = HasFocus && FocusEdge > 0;
        context.DrawRoundedBox(thumbBounds, thumb / 2,
            new RgbaColor(thumbColour.R, thumbColour.G, thumbColour.B, byte.MaxValue),
            focusThumb ? FocusEdge * scale : edgeWidth,
            focusThumb ? FocusOutlineColor : edge, focusThumb ? FocusOutlineColor : edge);
        if (IsIndeterminate)
        {
            double luminance = thumbColour.R * 0.2126 + thumbColour.G * 0.7152 + thumbColour.B * 0.0722;
            RgbColor dashColour = luminance >= 128
                ? new RgbColor(0, 0, 0)
                : new RgbColor(byte.MaxValue, byte.MaxValue, byte.MaxValue);
            double dashWidth = 6 * scale;
            double dashHeight = 2 * scale;
            context.DrawRoundedBox(new LogicalBounds(thumbBounds.X + (thumb - dashWidth) / 2,
                    thumbBounds.Y + (thumb - dashHeight) / 2, dashWidth, dashHeight),
                dashHeight / 2,
                new RgbaColor(dashColour.R, dashColour.G, dashColour.B, byte.MaxValue), 0, null, null);
        }
    }
}

internal sealed record RadioButtonDrawing(bool IsChecked, bool IsPressed, bool HasFocus, RgbColor Foreground,
    RgbaColor? BackgroundColor, ChoiceArtworkState? ChoiceArtwork = null,
    double MarkerSize = 20, double MarkerInset = 2, double MarkerEdge = 1, double MarkExtent = 10,
    double FocusInset = 0.5, double FocusEdge = 1, RgbColor? FocusFallback = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        double side = Math.Min(MarkerSize, Math.Max(0, Math.Min(width, height)));
        if (side <= 0) return;
        double inset = Math.Min(MarkerInset, side / 4);
        var marker = new LogicalBounds(inset, inset, Math.Max(0, side - inset * 2), Math.Max(0, side - inset * 2));
        if (marker.Width <= 0 || marker.Height <= 0) return;
        RgbColor edge = IsPressed ? new RgbColor((byte)(Foreground.R / 2), (byte)(Foreground.G / 2), (byte)(Foreground.B / 2)) : Foreground;
        if (ChoiceArtwork is { CanDrawChoiceFace: true } art && art.Edge is { } choiceEdge && art.Face is { } choiceFace)
        {
            context.DrawRoundedBox(marker, Math.Min(marker.Width, marker.Height) / 2,
                art.ExplicitBackground ? BackgroundColor : new RgbaColor(choiceFace.R, choiceFace.G, choiceFace.B, 255),
                MarkerEdge, choiceEdge, choiceEdge);
            edge = choiceEdge;
        }
        else context.DrawRoundedBox(marker, Math.Min(marker.Width, marker.Height) / 2, BackgroundColor, MarkerEdge, edge, edge);
        if (IsChecked && ChoiceArtwork is { HasMarkImage: true } imageArtwork)
        {
            if (imageArtwork.MarkImage is { } image)
            {
                double markerExtent = Math.Min(marker.Width, marker.Height);
                double extent = Math.Min(MarkExtent, markerExtent - 6);
                if (extent > 0)
                {
                    LogicalBounds iconBounds = LabelDrawingGeometry.FitIcon(image,
                        marker.X + (marker.Width - extent) / 2, marker.Y + (marker.Height - extent) / 2, extent);
                    context.DrawImage(image, iconBounds);
                }
            }
        }
        else if (IsChecked)
        {
            double dot = Math.Min(MarkExtent, Math.Min(marker.Width, marker.Height) - 6);
            if (dot > 0)
            {
                RgbColor check = ChoiceArtwork is { CanDrawChoiceFace: true, Mark: { } mark } checkedArtwork
                    ? checkedArtwork.ExplicitForeground ? Foreground : mark : edge;
                ChoiceMarkGeometry.DrawRadioDot(context, side, dot, check);
            }
        }
        if (HasFocus)
        {
            var focus = new LogicalBounds(marker.X + FocusInset, marker.Y + FocusInset,
                Math.Max(0, marker.Width - FocusInset * 2), Math.Max(0, marker.Height - FocusInset * 2));
            RgbColor focusEdge = FocusFallback ?? new RgbColor(80, 160, 220);
            context.DrawRoundedBox(focus, Math.Min(focus.Width, focus.Height) / 2, null, FocusEdge, focusEdge, focusEdge);
        }
    }
}

internal static class ChoiceMarkGeometry
{
    private static readonly (int X, int Y)[] Tick = [(1, 5), (2, 6), (3, 7), (4, 8), (5, 7), (6, 6), (7, 5), (8, 4), (9, 3), (10, 2)];

    internal static void DrawCheckBoxFrame(IControlDrawingContext context, LogicalBounds bounds, RgbColor edge, RgbColor lower, double edgeWidth = 1)
    {
        double unit = Math.Min(edgeWidth, Math.Min(bounds.Width, bounds.Height));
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
    CapturedBoxDecoration? CompiledFace = null,
    RgbColor? TrackTopEdgeColor = null, RgbColor? TrackBottomEdgeColor = null,
    double ThumbSize = 16, double TrackThickness = 4) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        double thumbSize = ThumbSize;
        double thumbX = SliderTrackGeometry.ThumbCentre(Value, Minimum, Maximum, width, thumbSize);
        DrawTrack(context, width, thumbSize, height, TrackThickness, TrackColor, TrackTopEdgeColor, TrackBottomEdgeColor);
        double thumbY = Math.Max(0, (height - Math.Min(thumbSize, height)) / 2);
        var thumb = new LogicalBounds(thumbX - thumbSize / 2, thumbY,
            Math.Min(thumbSize, Math.Max(0, width - (thumbX - thumbSize / 2))), Math.Min(thumbSize, height));
        DrawThumb(context, thumb, Foreground, CompiledFace);
    }

    internal static void DrawTrack(IControlDrawingContext context, double width, double thumbSize, double height, double thickness,
        RgbColor trackColour, RgbColor? topEdge, RgbColor? bottomEdge)
    {
        double trackWidth = Math.Max(0, width - thumbSize);
        if (trackWidth <= 0) return;
        var track = new LogicalBounds(thumbSize / 2, Math.Max(0, (height - thickness) / 2), trackWidth,
            Math.Min(thickness, height));
        context.FillRectangle(track, trackColour);
        if (track.Height > 1 && topEdge is { } top) context.FillRectangle(new LogicalBounds(track.X, track.Y, track.Width, 1), top);
        if (track.Height > 1 && bottomEdge is { } bottom) context.FillRectangle(new LogicalBounds(track.X, track.Bottom - 1, track.Width, 1), bottom);
    }

    internal static void DrawThumb(IControlDrawingContext context, LogicalBounds thumb, RgbColor foreground,
        CapturedBoxDecoration? face)
    {
        if (face is { } decoration)
        {
            if (decoration.BackgroundImage is null) context.FillRectangle(thumb, foreground);
            ControlFrame.DrawDecoration(context, thumb, decoration);
        }
        else context.FillRectangle(thumb, foreground);
    }
}

internal static class SliderTrackGeometry
{
    internal static double ThumbCentre(int value, int minimum, int maximum, double width, double thumbSize)
    {
        double travel = Math.Max(0, width - thumbSize);
        double normalized = maximum == minimum ? 0 : ((long)value - minimum) / (double)((long)maximum - minimum);
        return thumbSize / 2 + travel * normalized;
    }

    internal static int ValueFromPoint(double x, LogicalBounds bounds, double thumbSize,
        int minimum, int maximum, int unchanged)
    {
        if (minimum == maximum) return minimum;
        double travel = bounds.Width - thumbSize;
        if (!double.IsFinite(x) || !double.IsFinite(travel) || travel <= 0 || bounds.Height <= 0) return unchanged;
        double normalized = Math.Clamp((x - bounds.X - thumbSize / 2) / travel, 0, 1);
        long span = (long)maximum - minimum;
        long offset = (long)Math.Round(normalized * span, MidpointRounding.AwayFromZero);
        if (normalized <= 0) return minimum;
        if (normalized >= 1) return maximum;
        return (int)((long)minimum + offset);
    }
}

internal sealed record RangeSliderDrawing(int LowerValue, int UpperValue, int Minimum, int Maximum,
    int ActiveEnd, RgbColor Foreground, RgbColor TrackColor, RgbColor FocusColour,
    CapturedBoxDecoration? CompiledFace, RgbColor? TrackTopEdgeColor, RgbColor? TrackBottomEdgeColor,
    double ThumbSize, double TrackThickness, bool HasFocus) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        SliderDrawing.DrawTrack(context, width, ThumbSize, height, TrackThickness, TrackColor,
            TrackTopEdgeColor, TrackBottomEdgeColor);
        double lower = SliderTrackGeometry.ThumbCentre(LowerValue, Minimum, Maximum, width, ThumbSize);
        double upper = SliderTrackGeometry.ThumbCentre(UpperValue, Minimum, Maximum, width, ThumbSize);
        double thumbY = Math.Max(0, (height - Math.Min(ThumbSize, height)) / 2);
        RgbColor activeMark = FocusColour == Foreground ? TrackColor : FocusColour;
        var selection = new LogicalBounds(Math.Min(lower, upper), Math.Max(0, (height - TrackThickness) / 2),
            Math.Max(0, upper - lower), Math.Min(TrackThickness, height));
        context.FillRectangle(selection, Foreground);
        if (ActiveEnd == 0)
        {
            DrawEnd(context, upper, height, thumbY, width, false);
            DrawEnd(context, lower, height, thumbY, width, true);
        }
        else
        {
            DrawEnd(context, lower, height, thumbY, width, false);
            DrawEnd(context, upper, height, thumbY, width, true);
        }

        void DrawEnd(IControlDrawingContext target, double centre, double totalHeight, double top, double totalWidth, bool active)
        {
            var thumb = new LogicalBounds(centre - ThumbSize / 2, top,
                Math.Min(ThumbSize, Math.Max(0, totalWidth - (centre - ThumbSize / 2))), Math.Min(ThumbSize, totalHeight));
            SliderDrawing.DrawThumb(target, thumb, Foreground, CompiledFace);
            if (active && HasFocus && thumb.Width > 2 && thumb.Height > 2)
            {
                double markerX = centre;
                if (LowerValue == UpperValue)
                    markerX += (ActiveEnd == 0 ? -1 : 1) * Math.Min(3, thumb.Width / 4);
                target.FillRectangle(new LogicalBounds(markerX - 0.5, thumb.Y + 2, 1, Math.Max(0, thumb.Height - 4)), activeMark);
            }
        }
    }
}

internal sealed record TextEditorDrawing(string Text, int Anchor, int Caret, bool HasFocus, RgbColor Foreground,
    RgbaColor? BackgroundColor, RgbColor FrameColor, RgbColor SelectionBackgroundColor, double ScrollX, double ScrollY,
    TextEditorGeometry Geometry, string Placeholder, TextEditorGeometry? PlaceholderGeometry,
    TextEditorHighlightingSnapshot? HighlightingSnapshot = null, int CaretVisualLine = -1,
    bool ShowVerticalScrollBar = false, bool ShowHorizontalScrollBar = false,
    RgbColor? ScrollBarThumbColour = null, CapturedBoxDecoration? CompiledScrollBarFace = null,
    RgbColor? FarEdgeColor = null, ScrollBarPaintStyle? ScrollBarPaint = null,
    RoundedBoxContour? RoundedFrameContour = null,
    TextEditorScrollBarMetrics? ScrollBarMetrics = null,
    RgbColor? CaretColor = null, double CaretWidth = 0, RgbColor? PlaceholderForeground = null,
    RgbColor? SelectionForegroundColor = null, double FrameWidth = 0,
    RoundedBoxContour? RoundedContentClip = null) : ControlDrawing
{
    internal static LogicalBounds InnerBounds(LogicalBounds bounds, double frameWidth) =>
        new(bounds.X + frameWidth, bounds.Y + frameWidth,
            Math.Max(0, bounds.Width - frameWidth * 2), Math.Max(0, bounds.Height - frameWidth * 2));

    internal static TextEditorViewportLayout GetViewportLayout(LogicalBounds bounds, bool showVerticalScrollBar,
        bool showHorizontalScrollBar)
        => GetViewportLayout(bounds, showVerticalScrollBar, showHorizontalScrollBar,
            TextEditorScrollBarMetrics.CompiledDefaults, FrameworkStyleDefaults.TextEditorFrameWidthValue);

    internal static TextEditorViewportLayout GetViewportLayout(LogicalBounds bounds, bool showVerticalScrollBar,
        bool showHorizontalScrollBar, TextEditorScrollBarMetrics metrics)
        => GetViewportLayout(bounds, showVerticalScrollBar, showHorizontalScrollBar, metrics,
            FrameworkStyleDefaults.TextEditorFrameWidthValue);

    internal static TextEditorViewportLayout GetViewportLayout(LogicalBounds bounds, bool showVerticalScrollBar,
        bool showHorizontalScrollBar, TextEditorScrollBarMetrics metrics, double frameWidth)
    {
        LogicalBounds inner = InnerBounds(bounds, frameWidth);
        double verticalWidth = showVerticalScrollBar ? Math.Min(metrics.GutterWidth, inner.Width) : 0;
        double horizontalHeight = showHorizontalScrollBar ? Math.Min(metrics.GutterWidth, inner.Height) : 0;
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

    internal static LogicalBounds VerticalScrollBarTrackBounds(LogicalBounds bounds, bool enabled,
        bool horizontalEnabled, TextEditorScrollBarMetrics metrics, double frameWidth)
        => GetViewportLayout(bounds, enabled, horizontalEnabled, metrics, frameWidth).VerticalTrack;

    internal static LogicalBounds VerticalScrollBarTrackBounds(LogicalBounds bounds, bool enabled,
        bool horizontalEnabled, TextEditorScrollBarMetrics metrics)
        => GetViewportLayout(bounds, enabled, horizontalEnabled, metrics).VerticalTrack;

    internal static LogicalBounds HorizontalScrollBarTrackBounds(LogicalBounds bounds, bool enabled, bool verticalEnabled = false)
        => GetViewportLayout(bounds, verticalEnabled, enabled).HorizontalTrack;

    internal static LogicalBounds HorizontalScrollBarTrackBounds(LogicalBounds bounds, bool enabled,
        bool verticalEnabled, TextEditorScrollBarMetrics metrics, double frameWidth)
        => GetViewportLayout(bounds, verticalEnabled, enabled, metrics, frameWidth).HorizontalTrack;

    internal static LogicalBounds HorizontalScrollBarTrackBounds(LogicalBounds bounds, bool enabled,
        bool verticalEnabled, TextEditorScrollBarMetrics metrics)
        => GetViewportLayout(bounds, verticalEnabled, enabled, metrics).HorizontalTrack;

    internal static LogicalBounds SharedScrollBarCornerBounds(LogicalBounds bounds, bool showVertical, bool showHorizontal)
        => GetViewportLayout(bounds, showVertical, showHorizontal).Corner;

    internal static LogicalBounds SharedScrollBarCornerBounds(LogicalBounds bounds, bool showVertical,
        bool showHorizontal, TextEditorScrollBarMetrics metrics, double frameWidth)
        => GetViewportLayout(bounds, showVertical, showHorizontal, metrics, frameWidth).Corner;

    internal static LogicalBounds SharedScrollBarCornerBounds(LogicalBounds bounds, bool showVertical,
        bool showHorizontal, TextEditorScrollBarMetrics metrics)
        => GetViewportLayout(bounds, showVertical, showHorizontal, metrics).Corner;

    internal static LogicalBounds TextBounds(LogicalBounds bounds, bool showVerticalScrollBar = false, bool showHorizontalScrollBar = false)
        => GetViewportLayout(bounds, showVerticalScrollBar, showHorizontalScrollBar).Text;

    internal static LogicalBounds TextBounds(LogicalBounds bounds, bool showVerticalScrollBar,
        bool showHorizontalScrollBar, TextEditorScrollBarMetrics metrics)
        => GetViewportLayout(bounds, showVerticalScrollBar, showHorizontalScrollBar, metrics).Text;

    internal static LogicalBounds TextBounds(LogicalBounds bounds, bool showVerticalScrollBar,
        bool showHorizontalScrollBar, TextEditorScrollBarMetrics metrics, double frameWidth)
        => GetViewportLayout(bounds, showVerticalScrollBar, showHorizontalScrollBar, metrics, frameWidth).Text;

    internal static TextEditorScrollBarLayout GetVerticalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool horizontalEnabled, bool hasDocument, double extent)
        => GetVerticalScrollBarLayout(bounds, enabled, horizontalEnabled, hasDocument, extent,
            TextEditorScrollBarMetrics.CompiledDefaults);

    internal static TextEditorScrollBarLayout GetVerticalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool horizontalEnabled, bool hasDocument, double extent, TextEditorScrollBarMetrics metrics)
        => GetVerticalScrollBarLayout(bounds, enabled, horizontalEnabled, hasDocument, extent, metrics,
            FrameworkStyleDefaults.TextEditorFrameWidthValue);

    internal static TextEditorScrollBarLayout GetVerticalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool horizontalEnabled, bool hasDocument, double extent, TextEditorScrollBarMetrics metrics, double frameWidth)
    {
        TextEditorViewportLayout viewport = GetViewportLayout(bounds, enabled, horizontalEnabled, metrics, frameWidth);
        LogicalBounds track = viewport.VerticalTrack;
        double viewportLength = viewport.Text.Height;
        double range = hasDocument && double.IsFinite(extent) && double.IsFinite(viewportLength)
            ? Math.Max(0, extent - viewportLength) : 0;
        return new(track, hasDocument ? extent : 0, viewportLength, range,
            range > 0 && viewportLength > 0 && track.Width > 0 && track.Height > 0);
    }

    internal static TextEditorScrollBarLayout GetHorizontalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool verticalEnabled, bool hasDocument, double extent)
        => GetHorizontalScrollBarLayout(bounds, enabled, verticalEnabled, hasDocument, extent,
            TextEditorScrollBarMetrics.CompiledDefaults);

    internal static TextEditorScrollBarLayout GetHorizontalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool verticalEnabled, bool hasDocument, double extent, TextEditorScrollBarMetrics metrics)
        => GetHorizontalScrollBarLayout(bounds, enabled, verticalEnabled, hasDocument, extent, metrics,
            FrameworkStyleDefaults.TextEditorFrameWidthValue, FrameworkStyleDefaults.TextEditorCaretWidthValue);

    internal static TextEditorScrollBarLayout GetHorizontalScrollBarLayout(LogicalBounds bounds, bool enabled,
        bool verticalEnabled, bool hasDocument, double extent, TextEditorScrollBarMetrics metrics,
        double frameWidth, double caretWidth)
    {
        TextEditorViewportLayout viewport = GetViewportLayout(bounds, verticalEnabled, enabled, metrics, frameWidth);
        LogicalBounds track = viewport.HorizontalTrack;
        double viewportLength = Math.Max(0, viewport.Text.Width - caretWidth);
        double range = hasDocument && double.IsFinite(extent) && double.IsFinite(viewportLength)
            ? Math.Max(0, extent - viewportLength) : 0;
        return new(track, hasDocument ? extent : 0, viewportLength, range,
            range > 0 && viewportLength > 0 && track.Width > 0 && track.Height > 0);
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        var border = FrameColor;
        TextEditorScrollBarMetrics metrics = ScrollBarMetrics ?? TextEditorScrollBarMetrics.CompiledDefaults;
        double edge = Math.Min(FrameWidth, Math.Min(width, height));
        if (edge > 0 && RoundedFrameContour is { } roundedFrame)
            RoundedBoxPainter.DrawEditorFrame(context, roundedFrame, edge, FrameColor, FrameColor,
                FarEdgeColor ?? FrameColor, FarEdgeColor ?? FrameColor);
        else if (edge > 0 && FarEdgeColor is { } farEdgeColor)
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
        var textBounds = TextBounds(outerBounds, ShowVerticalScrollBar, ShowHorizontalScrollBar, metrics, FrameWidth);
        double documentCaretWidth = CaretWidth;
        if (HasFocus && CaretWidth > 0 &&
            (!Geometry.TryLocate(Caret, out _, out double caretX, out _, out _, CaretVisualLine) ||
             caretX < ScrollX || caretX > ScrollX + textBounds.Width))
            documentCaretWidth = 0;
        using (IDisposable? textClip = RoundedContentClip is { } rounded ? context.BeginRoundedClip(rounded) : null)
        {
            if (Text.Length == 0 && Placeholder.Length != 0 && PlaceholderGeometry is { } placeholderGeometry)
                context.DrawTextEditor(placeholderGeometry, Placeholder, 0, 0, 0, 0, PlaceholderForeground ?? Foreground, SelectionBackgroundColor,
                    textBounds, hasFocus: false, highlightingSnapshot: null, caretVisualLine: -1,
                    selectedForeground: SelectionForegroundColor,
                    caretColour: CaretColor ?? Foreground, caretWidth: CaretWidth);
            context.DrawTextEditor(Geometry, Text, Anchor, Caret, ScrollX, ScrollY, Foreground, SelectionBackgroundColor,
                textBounds, HasFocus, HighlightingSnapshot, CaretVisualLine, SelectionForegroundColor, CaretColor ?? Foreground, documentCaretWidth);
        }
        if (ShowVerticalScrollBar)
            DrawScrollBar(context, GetVerticalScrollBarLayout(outerBounds, enabled: true,
                horizontalEnabled: ShowHorizontalScrollBar,
                hasDocument: Text.Length != 0, extent: Geometry.ContentHeight, metrics, FrameWidth), ScrollBarOrientation.Vertical, ScrollY, metrics);
        if (ShowHorizontalScrollBar)
            DrawScrollBar(context, GetHorizontalScrollBarLayout(outerBounds, enabled: true,
                verticalEnabled: ShowVerticalScrollBar, hasDocument: Text.Length != 0, extent: Geometry.ContentWidth, metrics,
                FrameWidth, CaretWidth),
                ScrollBarOrientation.Horizontal, ScrollX, metrics);
    }

    private void DrawScrollBar(IControlDrawingContext context, TextEditorScrollBarLayout layout,
        ScrollBarOrientation orientation, double offset, TextEditorScrollBarMetrics metrics)
    {
        if (!layout.IsVisible) return;
        LogicalBounds track = layout.Track;
        if (ScrollBarPaint?.TrackColour is { } authoredTrackColour) context.FillRectangle(track, authoredTrackColour);
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, layout.Extent, layout.ViewportLength, offset,
            orientation, metrics.MinimumThumbLength);
        LogicalBounds separator = orientation == ScrollBarOrientation.Vertical
            ? new(track.X, track.Y, Math.Min(metrics.SeparatorWidth, track.Width), track.Height)
            : new(track.X, track.Y, track.Width, Math.Min(metrics.SeparatorWidth, track.Height));
        if (separator.Width > 0 && separator.Height > 0) context.FillRectangle(separator, FrameColor);
        if (thumb.Width <= 0 || thumb.Height <= 0) return;
        ScrollBarDrawing.DrawThumb(context, track, thumb, orientation, ScrollBarPaint,
            ScrollBarThumbColour ?? FrameworkStyleDefaults.Foreground, CompiledScrollBarFace);
    }
}

internal readonly record struct TextEditorViewportLayout(LogicalBounds Text, LogicalBounds VerticalTrack,
    LogicalBounds HorizontalTrack, LogicalBounds Corner);

internal readonly record struct TextEditorScrollBarLayout(LogicalBounds Track, double Extent,
    double ViewportLength, double Range, bool IsVisible);

internal readonly record struct PreviewOverlayAppearance(RgbColor SelectionColor, double SelectionThickness,
    RgbColor InsertionColor, double InsertionThickness, double InsertionArmLength, double InsertionBracketHeight,
    RgbColor DesignerContrastColor, double DesignerOutlineThickness, double DesignerInset, double DesignerLineInset);

internal readonly record struct PreviewInsertionMarker(LogicalBounds Bounds, LogicalBounds Clip);
internal enum PreviewInsertionAxis { Horizontal, Vertical }
internal enum PreviewInsertionPosition { Before, After, Append }
internal readonly record struct PreviewDesignerInsertionMarker(LogicalBounds ParentBounds,
    LogicalBounds InsertionLine, LogicalBounds Clip, PreviewInsertionAxis Axis);
internal readonly record struct PreviewSelectionOutline(LogicalBounds Bounds, LogicalBounds Clip);

internal sealed record PreviewDrawing(ControlFrame Frame, LogicalBounds Viewport, PreviewSelectionOutline? Selected,
    PreviewInsertionMarker? Insertion, PreviewDesignerInsertionMarker? DesignerInsertion,
    PreviewOverlayAppearance Appearance) : ControlDrawing, IDisposable, ICapturedDrawingFrame
{
    internal IDisposable? FrameLease { get; init; }

    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        context.DrawPreviewFrame(this, Viewport.Width, Viewport.Height);

    void ICapturedDrawingFrame.Draw(IControlDrawingContext context, LogicalBounds viewport)
    {
        Frame.Draw(context, viewport);
        if (Selected is { } selected)
        {
            using (context.BeginControl(viewport, selected.Clip))
                DrawOutline(context, selected.Bounds, Appearance.SelectionColor, Appearance.SelectionThickness);
        }
        if (Insertion is { } insertion)
        {
            using (context.BeginControl(viewport, insertion.Clip))
            {
                double edge = Appearance.InsertionThickness;
                double x = insertion.Bounds.X;
                double y = insertion.Bounds.Y;
                context.FillRectangle(new LogicalBounds(x, y, edge, Appearance.InsertionBracketHeight),
                    Appearance.InsertionColor);
                context.FillRectangle(new LogicalBounds(x, y, Appearance.InsertionArmLength, edge),
                    Appearance.InsertionColor);
                context.FillRectangle(new LogicalBounds(x, y + Appearance.InsertionBracketHeight - edge,
                    Appearance.InsertionArmLength, edge), Appearance.InsertionColor);
            }
        }
        if (DesignerInsertion is { } slot)
        {
            using (context.BeginControl(viewport, slot.Clip))
            {
                DrawOutline(context, slot.ParentBounds, Appearance.DesignerContrastColor,
                    Appearance.DesignerOutlineThickness);
                LogicalBounds innerBounds = new(slot.ParentBounds.X + Appearance.DesignerInset,
                    slot.ParentBounds.Y + Appearance.DesignerInset,
                    Math.Max(0, slot.ParentBounds.Width - Appearance.DesignerInset * 2),
                    Math.Max(0, slot.ParentBounds.Height - Appearance.DesignerInset * 2));
                DrawOutline(context, innerBounds, Appearance.InsertionColor, Appearance.InsertionThickness);
                context.FillRectangle(slot.InsertionLine, Appearance.DesignerContrastColor);
                LogicalBounds innerLine = slot.Axis == PreviewInsertionAxis.Horizontal
                    ? new LogicalBounds(slot.InsertionLine.X + Appearance.DesignerLineInset, slot.InsertionLine.Y,
                        Math.Max(0, slot.InsertionLine.Width - Appearance.DesignerLineInset * 2), slot.InsertionLine.Height)
                    : new LogicalBounds(slot.InsertionLine.X, slot.InsertionLine.Y + Appearance.DesignerLineInset,
                        slot.InsertionLine.Width, Math.Max(0, slot.InsertionLine.Height - Appearance.DesignerLineInset * 2));
                context.FillRectangle(innerLine, Appearance.InsertionColor);
            }
        }
    }

    private static void DrawOutline(IControlDrawingContext context, LogicalBounds bounds, RgbColor colour, double edge)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || edge <= 0) return;
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, bounds.Width, edge), colour);
        context.FillRectangle(new LogicalBounds(bounds.X, Math.Max(bounds.Y, bounds.Bottom - edge), bounds.Width, edge), colour);
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, edge, bounds.Height), colour);
        context.FillRectangle(new LogicalBounds(Math.Max(bounds.X, bounds.Right - edge), bounds.Y, edge, bounds.Height), colour);
    }

    public void Dispose()
    {
        if (FrameLease is { } frameLease) frameLease.Dispose();
        else Frame.Dispose();
    }
}

internal readonly record struct CapturedBorderEdge(double Width, RgbColor? Colour);
internal sealed record CapturedBoxDecoration(RgbaColor? Background, CapturedBorderEdge Left, CapturedBorderEdge Right,
    CapturedBorderEdge Top, CapturedBorderEdge Bottom, double Radius = 0, InsetBoxShadow? Shadow = null,
    CssVerticalGradient? BackgroundImage = null,
    GradientPainter.RoundedCorners RoundedCorners = GradientPainter.RoundedCorners.All,
    LogicalBounds? TopBorderOpening = null, bool AlignRoundedContourToPixels = false);
internal readonly record struct CapturedFocusOutline(LogicalBounds Bounds, OutlineStyle Outline,
    double Offset, double Radius, RgbColor? FarEdgeColour = null);
internal sealed record CapturedRoundedClip(RoundedBoxContour Value);
internal readonly record struct CapturedControl(ControlDrawing? Drawing, LogicalBounds Bounds, LogicalBounds ContentBounds,
    CapturedBoxDecoration? Decoration, bool ForceDrawWhenOffscreen, LogicalBounds Clip, UiNode? Origin = null,
    CapturedRoundedClip? RoundedClipReference = null)
{
    internal RoundedBoxContour? RoundedClip => RoundedClipReference?.Value;
}

internal readonly record struct CaretDamageCandidate(ControlCoordinator Owner, TextBox Control, long AttachmentVersion,
    int OldCaret, int NewCaret, long VisualSerial);

internal sealed class ControlFrame : ICapturedDrawingFrame
{
    private readonly IReadOnlyList<CapturedControl> _controls;
    private readonly IReadOnlyList<CapturedControl> _drawOrder;

    internal ControlFrame(CapturedControl[] controls, long visualSerial = 0, CaretDamageCandidate? caretDamage = null,
        bool hasActiveTransitions = false, bool requestsNextFrame = false)
        : this(controls, controls, visualSerial, caretDamage, hasActiveTransitions, requestsNextFrame) { }
    internal ControlFrame(CapturedControl[] controls, CapturedControl[] drawOrder, long visualSerial = 0,
        CaretDamageCandidate? caretDamage = null, bool hasActiveTransitions = false,
        bool requestsNextFrame = false)
        : this(Array.AsReadOnly(controls), ReferenceEquals(controls, drawOrder) ? null : Array.AsReadOnly(drawOrder),
            visualSerial, caretDamage, hasActiveTransitions, requestsNextFrame) { }

    private ControlFrame(IReadOnlyList<CapturedControl> controls, IReadOnlyList<CapturedControl>? drawOrder,
        long visualSerial, CaretDamageCandidate? caretDamage, bool hasActiveTransitions, bool requestsNextFrame)
    {
        _controls = controls;
        _drawOrder = drawOrder ?? controls;
        VisualSerial = visualSerial;
        CaretDamage = caretDamage;
        HasActiveTransitions = hasActiveTransitions;
        RequestsNextFrame = requestsNextFrame;
    }

    internal static ControlFrame FromOwnedLists(List<CapturedControl> controls, List<CapturedControl> drawOrder,
        long visualSerial, CaretDamageCandidate? caretDamage, bool hasActiveTransitions,
        bool requestsNextFrame = false)
    {
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(drawOrder);
        IReadOnlyList<CapturedControl> controlView = controls.AsReadOnly();
        IReadOnlyList<CapturedControl> drawOrderView = ReferenceEquals(controls, drawOrder)
            ? controlView : drawOrder.AsReadOnly();
        return new ControlFrame(controlView, drawOrderView, visualSerial, caretDamage, hasActiveTransitions,
            requestsNextFrame);
    }

    internal IReadOnlyList<CapturedControl> Controls => _controls;
    internal IReadOnlyList<CapturedControl> DrawOrder => _drawOrder;
    internal long VisualSerial { get; }
    internal CaretDamageCandidate? CaretDamage { get; }
    internal bool HasActiveTransitions { get; }
    internal bool RequestsNextFrame { get; }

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
                LogicalBounds decorationBounds = decoration.AlignRoundedContourToPixels && decoration.Radius > 0
                    ? context.AlignToPixels(control.Bounds)
                    : control.Bounds;
                if (decorationBounds.Width > 0 && decorationBounds.Height > 0)
                {
                    using (BeginScope(context, decorationBounds, control.Clip))
                        DrawDecoration(context, new LogicalBounds(0, 0, decorationBounds.Width, decorationBounds.Height),
                            decoration);
                }
            }
            if (control.Drawing is { } drawing)
            {
                var contentBounds = new LogicalBounds(control.Bounds.X + control.ContentBounds.X,
                    control.Bounds.Y + control.ContentBounds.Y, control.ContentBounds.Width, control.ContentBounds.Height);
                RoundedBoxContour? roundedClip = control.RoundedClip?.Translate(-control.ContentBounds.X, -control.ContentBounds.Y);
                using (BeginScope(context, contentBounds, control.Clip, roundedClip))
                    drawing.Draw(context, contentBounds.Width, contentBounds.Height);
            }
        }
        return replayCount;
    }

    void ICapturedDrawingFrame.Draw(IControlDrawingContext context, LogicalBounds viewport) => Draw(context, viewport);

    public void Dispose()
    {
        DisposeOwnedDrawings(_drawOrder);
    }

    internal static void DisposeOwnedDrawings(IEnumerable<CapturedControl> drawOrder)
    {
        HashSet<ControlDrawing>? disposed = null;
        List<Exception>? errors = null;
        foreach (CapturedControl control in drawOrder)
        {
            if (control.Drawing is not { } drawing || drawing is not IDisposable resource) continue;
            disposed ??= new HashSet<ControlDrawing>(ReferenceEqualityComparer.Instance);
            if (!disposed.Add(drawing)) continue;
            try { resource.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more drawing capture resources failed to release.", errors);
    }

    private static IDisposable BeginScope(IControlDrawingContext context, LogicalBounds bounds, LogicalBounds clip,
        RoundedBoxContour? roundedClip = null)
    {
        LogicalBounds effective = bounds.Intersect(clip);
        if (roundedClip is not null) return context.BeginControl(bounds, effective, roundedClip);
        return effective == bounds ? context.BeginControl(bounds) : context.BeginControl(bounds, effective);
    }

    internal static void DrawDecoration(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration)
    {
        double width = bounds.Width, height = bounds.Height;
        if (width <= 0 || height <= 0) return;
        if (decoration.TopBorderOpening is not null || decoration.Radius > 0 &&
            (decoration.RoundedCorners != GradientPainter.RoundedCorners.All ||
            (decoration.Left != decoration.Right || decoration.Left != decoration.Top ||
             decoration.Left != decoration.Bottom || decoration.Shadow is { Spread: > 0 })))
        {
            double? pixelScale = decoration.AlignRoundedContourToPixels && decoration.TopBorderOpening is null
                ? context.PixelScale : null;
            RoundedBoxPainter.DrawDecoration(context, bounds, decoration, pixelScale);
            return;
        }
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
