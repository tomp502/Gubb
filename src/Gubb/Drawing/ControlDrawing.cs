using Gubb.Controls;
using Gubb.Assets;
using Gubb.Contracts.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Drawing;

internal abstract record ControlDrawing
{
    internal virtual bool RequestsNextFrame => false;
    internal abstract void Draw(IControlDrawingContext context, double width, double height);

    internal static RgbaColor ToOpaque(RgbColor colour) =>
        new(colour.R, colour.G, colour.B, byte.MaxValue);

    internal static void DrawRoundedBox(IControlDrawingContext context, LogicalBounds bounds, double radius,
        RgbaColor? background, double borderWidth, RgbaColor? borderColour, RgbaColor? bottomBorderColour)
    {
        RgbaColor? bottom = bottomBorderColour ?? borderColour;
        bool opaqueBorder = (borderColour is null or { A: byte.MaxValue }) &&
            (bottom is null or { A: byte.MaxValue });
        if (borderWidth <= 0 || opaqueBorder && bottom == borderColour)
        {
            context.DrawRoundedBox(bounds, radius, background, borderWidth,
                borderColour is { A: byte.MaxValue } border ? new RgbColor(border.R, border.G, border.B) : null,
                bottom is { A: byte.MaxValue } bottomValue ? new RgbColor(bottomValue.R, bottomValue.G, bottomValue.B) : null);
            return;
        }

        if (background is { } face)
            context.DrawRoundedBox(bounds, radius, face, 0, null, null);
        var main = new CapturedBorderEdge(borderWidth, borderColour);
        var lower = new CapturedBorderEdge(borderWidth, bottom);
        var decoration = new CapturedBoxDecoration(null, main, main, main, lower, radius);
        RoundedBoxPainter.DrawDecoration(context, bounds, decoration, context.PixelScale);
    }
}

internal sealed record LabelDrawing(string Text, string? FontFamily, double FontSize, RgbaColor Foreground,
    RgbaColor? BackgroundColor = null, object? FontFamilyRequestIdentity = null,
    TextAlignment Alignment = TextAlignment.Left, FontWeight Weight = default,
    CapturedIcon? Icon = null, double TextOffset = 0, double IconSlotHeight = 16, TextSpacing Spacing = default) : ControlDrawing
{
    // Request identity tracks backend resolution, not the drawing's visual value.
    public bool Equals(LabelDrawing? other) => other is not null && Text == other.Text && FontFamily == other.FontFamily &&
        FontSize.Equals(other.FontSize) && Foreground == other.Foreground && BackgroundColor == other.BackgroundColor && Alignment == other.Alignment && Weight == other.Weight && Spacing == other.Spacing &&
        Equals(Icon, other.Icon) && TextOffset.Equals(other.TextOffset) && IconSlotHeight.Equals(other.IconSlotHeight);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Text); hash.Add(FontFamily); hash.Add(FontSize); hash.Add(Foreground);
        hash.Add(BackgroundColor); hash.Add(Alignment); hash.Add(Weight); hash.Add(Spacing); hash.Add(Icon); hash.Add(TextOffset); hash.Add(IconSlotHeight);
        return hash.ToHashCode();
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LabelDrawingGeometry.DrawIcon(context, Icon, 0, (height - IconSlotHeight) / 2, IconSlotHeight);
        context.DrawText(Text, FontFamily, FontSize, Foreground, new LogicalBounds(TextOffset, 0, Math.Max(0, width - TextOffset), height),
            FontFamilyRequestIdentity, Alignment, Weight, spacing: Spacing);
    }
}

internal sealed record PreparedLabelDrawing(PreparedTextLayout Layout, RgbaColor Foreground, RgbaColor? BackgroundColor = null,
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

internal sealed record PreparedInlineDrawing(PreparedInlineTextLayout Layout, IReadOnlyList<RgbaColor> Palette,
    IReadOnlyList<RgbaColor?> Backgrounds, IReadOnlyList<bool> VisibleOwners) : ControlDrawing
{
    // ControlCoordinator owns fresh snapshots and keeps them unchanged for delayed renderer replay.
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

internal sealed record RectangleDrawing(RgbaColor Colour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        context.FillRectangle(new LogicalBounds(0, 0, width, height), Colour);
}

internal sealed record CustomControlDrawing(ReadOnlyMemory<CustomDrawingCommand> Commands,
    double OffsetX = 0, double OffsetY = 0) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
        => DrawCommands(context, Commands, null, OffsetX, OffsetY);

    private static void DrawCommands(IControlDrawingContext context, ReadOnlyMemory<CustomDrawingCommand> commands,
        DrawingTransform? transform, double offsetX, double offsetY)
    {
        foreach (CustomDrawingCommand command in commands.Span)
        {
            if (command is CustomDrawTransformed group)
            {
                DrawingTransform combinedTransform = transform is { } enclosing
                    ? group.Transform.Then(enclosing)
                    : group.Transform;
                if (IsTranslationOnly(combinedTransform))
                {
                    DrawCommands(context, group.Commands, null, offsetX + combinedTransform.OffsetX,
                        offsetY + combinedTransform.OffsetY);
                }
                else
                {
                    DrawCommands(context, group.Commands, combinedTransform, offsetX, offsetY);
                }

                continue;
            }

            if (command is CustomBaseContentMarker) continue;

            if (command is IRasterPath path)
            {
                context.DrawPath(path, offsetX, offsetY, transform);
                continue;
            }

            if (transform is { } activeTransform)
            {
                TransformedCustomDrawing.Draw(context, command, activeTransform, offsetX, offsetY);
                continue;
            }

            switch (command)
            {
                case CustomFillRectangle fill:
                    context.FillRectangle(Translate(fill.Bounds, offsetX, offsetY), fill.Colour);
                    break;
                case CustomRoundedBox rounded:
                    DrawRoundedBox(context, rounded, Translate(rounded.Bounds, offsetX, offsetY));
                    break;
                case CustomDrawText text:
                    context.DrawPreparedText(text.Layout, text.Foreground,
                        Translate(text.Bounds, offsetX, offsetY), text.Alignment);
                    break;
                case CustomDrawImage image:
                    if (context.SupportsRasterImages)
                        context.DrawImage(image.Image, Translate(image.Bounds, offsetX, offsetY));
                    break;
                default:
                    throw new InvalidOperationException("The captured custom drawing command is unsupported.");
            }
        }
    }

    private static bool IsTranslationOnly(DrawingTransform transform) =>
        transform.M11 == 1 && transform.M12 == 0 && transform.M21 == 0 && transform.M22 == 1;

    private static LogicalBounds Translate(LogicalBounds bounds, double offsetX, double offsetY) =>
        new(bounds.X + offsetX, bounds.Y + offsetY, bounds.Width, bounds.Height);

    private static void DrawRoundedBox(IControlDrawingContext context, CustomRoundedBox rounded,
        LogicalBounds bounds)
    {
        ControlDrawing.DrawRoundedBox(context, bounds, rounded.Radius, rounded.Background,
            rounded.BorderWidth, rounded.BorderColour, rounded.BottomBorderColour);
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
    bool OuterContainsBounds, RgbaColor Colour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (Colour.A == byte.MaxValue && context is IRoundedOutlineDrawingContext rounded)
        {
            rounded.DrawRoundedOutline(bounds, CentreX, CentreY, OuterHalfWidth, OuterHalfHeight, OuterRadius,
                InnerHalfWidth, InnerHalfHeight, InnerRadius, OuterContainsBounds,
                new RgbColor(Colour.R, Colour.G, Colour.B));
            return;
        }
        if (OuterContainsBounds)
        {
            if (InnerHalfWidth <= 0 || InnerHalfHeight <= 0 ||
                CentreX + InnerHalfWidth <= 0 || CentreY + InnerHalfHeight <= 0 ||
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
                !double.IsFinite(normalizedHalfHeight) || !double.IsFinite(normalizedRadius)) return;

            if (Colour.A != byte.MaxValue)
            {
                if (!TryRoundedBounds(CentreX, CentreY, InnerHalfWidth, InnerHalfHeight, out var innerBounds)) return;
                RoundedBoxContour inner = RoundedBoxContour.FromUniformRadius(innerBounds, InnerRadius);
                RoundedBoxContour outer = TryRoundedBounds(CentreX, CentreY, normalizedHalfWidth,
                    normalizedHalfHeight, out var normalizedBounds)
                    ? RoundedBoxContour.FromUniformRadius(normalizedBounds, normalizedRadius)
                    : RoundedBoxContour.FromUniformRadius(bounds, 0);
                RoundedBoxPainter.DrawOutline(context, outer, inner, bounds, Colour, context.PixelScale);
                return;
            }

            if (!TryRoundedBounds(CentreX, CentreY, normalizedHalfWidth, normalizedHalfHeight, out var normalized)) return;
            context.DrawRoundedBox(normalized, normalizedRadius, null, requiredStroke,
                new RgbColor(Colour.R, Colour.G, Colour.B), new RgbColor(Colour.R, Colour.G, Colour.B));
            return;
        }

        if (Colour.A == byte.MaxValue)
        {
            if (!TryRoundedBounds(CentreX, CentreY, OuterHalfWidth, OuterHalfHeight, out var outerBounds)) return;
            context.DrawRoundedBox(outerBounds, OuterRadius, null, StrokeWidth,
                new RgbColor(Colour.R, Colour.G, Colour.B), new RgbColor(Colour.R, Colour.G, Colour.B));
            return;
        }

        if (Colour.A != byte.MaxValue)
        {
            RoundedBoxContour inner = default;
            if (!TryRoundedBounds(CentreX, CentreY, OuterHalfWidth, OuterHalfHeight, out var outerBounds)) return;
            RoundedBoxContour outer = RoundedBoxContour.FromUniformRadius(outerBounds, OuterRadius);
            if (InnerHalfWidth > 0 && InnerHalfHeight > 0)
            {
                if (!TryRoundedBounds(CentreX, CentreY, InnerHalfWidth, InnerHalfHeight, out var innerBounds)) return;
                inner = RoundedBoxContour.FromUniformRadius(innerBounds, InnerRadius);
            }
            RoundedBoxPainter.DrawOutline(context, outer, inner, bounds, Colour, context.PixelScale);
            return;
        }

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

internal sealed record ContourOutlineDrawing(RoundedBoxContour Outer, RoundedBoxContour Inner,
    RgbaColor Colour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height) =>
        RoundedBoxPainter.DrawOutline(context, Outer, Inner,
            new LogicalBounds(0, 0, width, height), Colour, context.PixelScale);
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

internal sealed record ButtonDrawing(string Caption, RgbaColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily = null, TextAlignment Alignment = TextAlignment.Left, bool? CheckState = null,
    FontWeight Weight = default, bool IconSlotReserved = false, double IconSlotWidth = 20,
    double IconSlotHeight = 16, bool UsesButtonArtwork = false, TextSpacing Spacing = default,
    bool SuppressCaptionText = false, ButtonDrawingFeatures? Features = null) : ControlDrawing
{
    internal CapturedIcon? Icon => Features?.Icon;
    internal double? CaptionAdvance => Features?.CaptionAdvance;
    internal ChoiceArtworkState? ChoiceArtwork => Features?.ChoiceArtwork;
    internal ButtonLeadingArtwork? LeadingArtwork => Features?.LeadingArtwork;
    internal CapturedIcon? ButtonArtworkImage => Features?.ButtonArtworkImage;
    internal (double Width, double Height)? ButtonArtworkExtent => Features?.ButtonArtworkExtent;

    internal double GetCaptionTextOffset(double width) =>
        GetCaptionTextOffset(width, CheckState.HasValue, LeadingArtwork, IconSlotReserved,
            Alignment, CaptionAdvance, IconSlotWidth);

    internal static double GetCaptionTextOffset(double width, bool hasCheckState,
        ButtonLeadingArtwork? leadingArtwork, bool iconSlotReserved, TextAlignment alignment,
        double? captionAdvance, double iconSlotWidth)
    {
        double offset = hasCheckState ? CheckMarkerGeometry.SlotWidth(width) : 0;
        if (leadingArtwork is { } artwork) return offset + artwork.TextOffset;
        if (!iconSlotReserved) return offset;

        double advance = captionAdvance ?? (alignment == TextAlignment.Left ? 0 :
            throw new InvalidOperationException("Button icon drawing requires a measured caption advance."));
        double availableWidth = Math.Max(0, width - offset);
        double groupOffset = alignment switch
        {
            TextAlignment.Center => (availableWidth - iconSlotWidth - advance) / 2,
            TextAlignment.Right => availableWidth - iconSlotWidth - advance,
            _ => 0
        };
        if (hasCheckState) groupOffset = Math.Max(0, groupOffset);
        return offset + groupOffset + iconSlotWidth;
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        LogicalBounds contentBounds = new(0, 0, width, height);
        LogicalBounds markerBounds = CheckState.HasValue ? CheckMarkerGeometry.Bounds(contentBounds) : default;
        double offset = CheckState.HasValue ? CheckMarkerGeometry.SlotWidth(width) : 0;
        if (CheckState is { } checkedValue)
        {
            var marker = new CheckBoxDrawing(checkedValue, false, false, Foreground,
                new RgbaColor(80, 160, 220, byte.MaxValue), null, ChoiceArtwork);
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
            double iconX = GetCaptionTextOffset(width) - IconSlotWidth;
            double iconY = (height - iconSize) / 2;
            LabelDrawingGeometry.DrawIcon(context, Icon, iconX, iconY, iconSize);
            double captionX = iconX + iconSize + iconGap;
            DrawCaption(context, new LogicalBounds(captionX, 0, Math.Max(0, width - captionX), height),
                TextAlignment.Left, verticalCenter: true);
            return;
        }
        double captionLeft = offset + rowTextOffset;
        LogicalBounds captionBounds = new(captionLeft, 0, Math.Max(0, width - captionLeft), height);
        DrawCaption(context, captionBounds, Alignment, verticalCenter: LeadingArtwork is null);
    }

    internal void DrawCaption(IControlDrawingContext context, LogicalBounds bounds, TextAlignment alignment,
        bool verticalCenter)
    {
        if (SuppressCaptionText && !UsesButtonArtwork) return;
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
            alignment: alignment, fontWeight: Weight, verticalCenter: verticalCenter, spacing: Spacing);
    }

}

internal sealed record ButtonDrawingFeatures(CapturedIcon? Icon = null, double? CaptionAdvance = null,
    ChoiceArtworkState? ChoiceArtwork = null, ButtonLeadingArtwork? LeadingArtwork = null,
    CapturedIcon? ButtonArtworkImage = null, (double Width, double Height)? ButtonArtworkExtent = null)
{
    internal static ButtonDrawingFeatures? Create(CapturedIcon? icon, double? captionAdvance,
        ChoiceArtworkState? choiceArtwork, ButtonLeadingArtwork? leadingArtwork,
        CapturedIcon? buttonArtworkImage, (double Width, double Height)? buttonArtworkExtent)
    {
        bool hasIconSlotContent = icon is not null || captionAdvance.HasValue;
        bool hasRowArtwork = choiceArtwork.HasValue || leadingArtwork.HasValue;
        bool hasButtonArtwork = buttonArtworkImage is not null || buttonArtworkExtent.HasValue;

        if (!hasIconSlotContent && !hasRowArtwork && !hasButtonArtwork)
            return null;

        return new ButtonDrawingFeatures(icon, captionAdvance, choiceArtwork, leadingArtwork,
            buttonArtworkImage, buttonArtworkExtent);
    }
}

internal sealed record ToggleButtonDrawing(string Caption, RgbaColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily, TextAlignment Alignment, bool IsChecked, bool IsPressed, bool HasFocus, FontWeight Weight,
    RgbaColor PressedMarkColor, RgbaColor FocusMarkColor, RgbColor CheckedDarkMarkInk, RgbColor CheckedLightMarkInk, double CheckedMarkHeight,
    double PressedStripThickness = 2, double FocusInset = 1, double FocusEdge = 1, TextSpacing Spacing = default) : ControlDrawing
{
    internal ToggleButtonDrawing(string caption, RgbaColor foreground, double fontSize, RgbaColor? backgroundColor,
        string? fontFamily, TextAlignment alignment, bool IsChecked, bool IsPressed, bool HasFocus,
        FontWeight Weight = default, RgbaColor PressedMarkColor = default, RgbaColor FocusMarkColor = default)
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
            alignment: Alignment, fontWeight: Weight, verticalCenter: true, spacing: Spacing);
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

internal sealed record LinkLabelDrawing(string Text, RgbaColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    string? FontFamily, bool IsPressed, bool HasFocus, TextAlignment Alignment, FontWeight Weight,
    double IdleUnderlineThickness, double PressedUnderlineThickness, RgbaColor FocusMarkColor,
    double FocusInset = 1, double FocusEdge = 1, TextSpacing Spacing = default,
    CapturedIcon? Icon = null, double TextOffset = 0, double IconSlotHeight = 16) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (BackgroundColor is { } background) context.FillRectangle(bounds, background);
        LabelDrawingGeometry.DrawIcon(context, Icon, 0, (height - IconSlotHeight) / 2, IconSlotHeight);
        context.DrawText(Text, FontFamily, FontSize, Foreground,
            new LogicalBounds(TextOffset, 0, Math.Max(0, width - TextOffset), height),
            alignment: Alignment, fontWeight: Weight, verticalCenter: Icon is not null, spacing: Spacing);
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

internal sealed record DropDownListDrawing(string Caption, string? FontFamily, double FontSize, RgbaColor Foreground,
    RgbaColor? BackgroundColor, bool IsPressed, FontWeight Weight = default,
    CapturedBoxDecoration? DirectBorder = null, double ArrowWidth = 28, double TextLeadingInset = 6,
    double TextTrailingReserve = 2, TextSpacing Spacing = default) : ControlDrawing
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
            fontWeight: Weight, verticalCenter: true, spacing: Spacing);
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

internal sealed record CheckBoxDrawing(bool IsChecked, bool IsPressed, bool HasFocus, RgbaColor Foreground,
    RgbaColor FocusOutlineColor, RgbaColor? BackgroundColor, ChoiceArtworkState? ChoiceArtwork = null,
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
            RgbaColor? fill = art.ExplicitBackground && art.PaintOwnerBackground ? BackgroundColor : null;
            if (!art.ExplicitBackground && art.Face is { } face)
                fill = ToOpaque(face);
            RgbColor farEdge = art.FarEdge ?? choiceEdge;
            if (art.MarkerRadius > 0)
            {
                var near = new CapturedBorderEdge(MarkerEdge, ToOpaque(choiceEdge));
                var far = new CapturedBorderEdge(MarkerEdge, ToOpaque(farEdge));
                var decoration = new CapturedBoxDecoration(fill, near, far, near, far, art.MarkerRadius);
                RoundedBoxPainter.DrawDecoration(context, box, decoration, context.PixelScale);
            }
            else
            {
                if (fill is { } faceFill) context.FillRectangle(box, faceFill);
                ChoiceMarkGeometry.DrawCheckBoxFrame(context, box, choiceEdge, farEdge, MarkerEdge);
            }
            if (IsChecked && !IsIndeterminate && ChoiceArtwork is not { HasMarkImage: true })
            {
                RgbaColor mark = art.ExplicitForeground ? Foreground :
                    art.MenuMark is { } menuMark ? ToOpaque(menuMark) : art.Mark is { } authoredMark ? ToOpaque(authoredMark) : Foreground;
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
                RgbaColor mark = ChoiceArtwork is { CanDrawChoiceFace: true, Mark: { } colour } mixedArtwork && !mixedArtwork.ExplicitForeground
                    ? ToOpaque(colour) : Foreground;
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
        RgbaColor edge = canDrawThemeFace && art?.Edge is { } authoredEdge ? ToOpaque(authoredEdge) : Foreground;
        RgbaColor? background = art?.ExplicitBackground == true ? BackgroundColor : null;
        RgbColor? trackColour = canDrawThemeFace && art?.ExplicitBackground != true
            ? !IsIndeterminate && IsChecked ? art?.Mark ?? art?.Face : art?.Face
            : null;
        if (trackColour is { } trackFill)
            background = new RgbaColor(trackFill.R, trackFill.G, trackFill.B, byte.MaxValue);
        RgbaColor thumbColour = canDrawThemeFace && art is { ExplicitForeground: false }
            ? art?.FarEdge is { } authoredFarEdge ? ToOpaque(authoredFarEdge) :
                art?.Face is { } authoredFace ? ToOpaque(authoredFace) : Foreground
            : Foreground;
        double edgeWidth = MarkerEdge * scale;
        DrawRoundedBox(context, track, height / 2, background, edgeWidth, edge, edge);
        double thumbX = IsIndeterminate
            ? x + (width - thumb) / 2
            : IsChecked ? x + width - inset - thumb : x + inset;
        var thumbBounds = new LogicalBounds(thumbX, y + inset, thumb, thumb);
        bool focusThumb = HasFocus && FocusEdge > 0;
        DrawRoundedBox(context, thumbBounds, thumb / 2,
            thumbColour,
            focusThumb ? FocusEdge * scale : edgeWidth,
            focusThumb ? FocusOutlineColor : edge, focusThumb ? FocusOutlineColor : edge);
        if (IsIndeterminate)
        {
            double luminance = thumbColour.R * 0.2126 + thumbColour.G * 0.7152 + thumbColour.B * 0.0722;
            RgbaColor dashColour = luminance >= 128
                ? new RgbaColor(0, 0, 0, byte.MaxValue)
                : new RgbaColor(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
            double dashWidth = 6 * scale;
            double dashHeight = 2 * scale;
            context.DrawRoundedBox(new LogicalBounds(thumbBounds.X + (thumb - dashWidth) / 2,
                    thumbBounds.Y + (thumb - dashHeight) / 2, dashWidth, dashHeight),
                dashHeight / 2,
                new RgbaColor(dashColour.R, dashColour.G, dashColour.B, byte.MaxValue), 0, null, null);
        }
    }
}

internal sealed record RadioButtonDrawing(bool IsChecked, bool IsPressed, bool HasFocus, RgbaColor Foreground,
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
        RgbaColor edge = IsPressed
            ? new RgbaColor((byte)(Foreground.R / 2), (byte)(Foreground.G / 2), (byte)(Foreground.B / 2), Foreground.A)
            : Foreground;
        if (ChoiceArtwork is { CanDrawChoiceFace: true } art && art.Edge is { } choiceEdge && art.Face is { } choiceFace)
        {
            context.DrawRoundedBox(marker, Math.Min(marker.Width, marker.Height) / 2,
                art.ExplicitBackground ? BackgroundColor : new RgbaColor(choiceFace.R, choiceFace.G, choiceFace.B, 255),
                MarkerEdge, choiceEdge, choiceEdge);
            edge = ToOpaque(choiceEdge);
        }
        else DrawRoundedBox(context, marker, Math.Min(marker.Width, marker.Height) / 2, BackgroundColor, MarkerEdge, edge, edge);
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
                RgbaColor check = ChoiceArtwork is { CanDrawChoiceFace: true, Mark: { } mark } checkedArtwork
                    ? checkedArtwork.ExplicitForeground ? Foreground : ToOpaque(mark) : edge;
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
    internal static void DrawCheckBoxFrame(IControlDrawingContext context, LogicalBounds bounds, RgbColor edge, RgbColor lower, double edgeWidth = 1)
    {
        double unit = Math.Min(edgeWidth, Math.Min(bounds.Width, bounds.Height));
        if (unit <= 0) return;
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, bounds.Width, unit), edge);
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, unit, bounds.Height), edge);
        context.FillRectangle(new LogicalBounds(bounds.X, bounds.Bottom - unit, bounds.Width, unit), lower);
        context.FillRectangle(new LogicalBounds(bounds.Right - unit, bounds.Y, unit, bounds.Height), lower);
    }

    internal static void DrawTick(IControlDrawingContext context, LogicalBounds bounds, double unit, RgbaColor colour)
    {
        ReadOnlySpan<(int Row, int Left, int Right)> spans =
        [
            (2, 10, 12),
            (3, 9, 12),
            (4, 8, 11),
            (5, 1, 3), (5, 7, 10),
            (6, 1, 4), (6, 6, 9),
            (7, 2, 8),
            (8, 3, 7),
            (9, 4, 6)
        ];
        foreach ((int row, int left, int right) in spans)
            context.FillRectangle(new LogicalBounds(bounds.X + left * unit, bounds.Y + row * unit,
                (right - left) * unit, unit), colour);
    }

    internal static void DrawRadioDot(IControlDrawingContext context, double side, double dot, RgbaColor colour)
    {
        double x = (side - dot) / 2, y = (side - dot) / 2;
        context.DrawRoundedBox(new LogicalBounds(x, y, dot, dot), dot / 2,
            colour, 0, null, null);
    }
}

internal sealed record SliderDrawing(int Value, int Minimum, int Maximum, RgbaColor Foreground, RgbColor TrackColor,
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

    internal static void DrawThumb(IControlDrawingContext context, LogicalBounds thumb, RgbaColor foreground,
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
    internal static LogicalBounds ThumbBounds(LogicalBounds contentBounds, int value,
        int minimum, int maximum, double thumbSize)
    {
        double centre = contentBounds.X + ThumbCentre(value, minimum, maximum, contentBounds.Width, thumbSize);
        double top = contentBounds.Y + Math.Max(0, (contentBounds.Height - thumbSize) / 2);
        return new LogicalBounds(centre - thumbSize / 2, top, thumbSize,
            Math.Min(thumbSize, contentBounds.Height));
    }

    internal static bool ContainsPoint(LogicalBounds bounds, double x, double y) =>
        x >= bounds.X && x <= bounds.Right && y >= bounds.Y && y <= bounds.Bottom;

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
    int ActiveEnd, RgbaColor Foreground, RgbColor TrackColor, RgbColor FocusColour,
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
        RgbColor activeMark = Foreground.A == byte.MaxValue && Foreground.R == TrackColor.R &&
            Foreground.G == TrackColor.G && Foreground.B == TrackColor.B ? TrackColor : FocusColour;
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

internal sealed record TextEditorDrawing(string Text, int Anchor, int Caret, bool HasFocus, RgbaColor Foreground,
    RgbaColor? BackgroundColor, RgbColor FrameColor, RgbColor SelectionBackgroundColor, double ScrollX, double ScrollY,
    TextEditorGeometry Geometry, string Placeholder, TextEditorGeometry? PlaceholderGeometry,
    TextEditorHighlightingSnapshot? HighlightingSnapshot = null, int CaretVisualLine = -1,
    bool ShowVerticalScrollBar = false, bool ShowHorizontalScrollBar = false,
    RgbaColor? ScrollBarThumbColour = null, CapturedBoxDecoration? CompiledScrollBarFace = null,
    RgbColor? FarEdgeColor = null, ScrollBarPaintStyle? ScrollBarPaint = null,
    RoundedBoxContour? RoundedFrameContour = null,
    TextEditorScrollBarMetrics? ScrollBarMetrics = null,
    RgbaColor? CaretColor = null, double CaretWidth = 0, RgbaColor? PlaceholderForeground = null,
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
            RoundedBoxPainter.DrawEditorFrame(context, roundedFrame, edge, ToOpaque(FrameColor), ToOpaque(FrameColor),
                ToOpaque(FarEdgeColor ?? FrameColor), ToOpaque(FarEdgeColor ?? FrameColor));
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
        RgbaColor thumbColour = ScrollBarThumbColour ?? FrameworkStyleDefaults.Foreground;
        ScrollBarDrawing.DrawThumb(context, track, thumb, orientation, ScrollBarPaint, thumbColour, CompiledScrollBarFace);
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

internal readonly record struct CapturedBorderEdge(double Width, RgbaColor? Colour);
internal sealed record CapturedBoxDecoration(RgbaColor? Background, CapturedBorderEdge Left, CapturedBorderEdge Right,
    CapturedBorderEdge Top, CapturedBorderEdge Bottom, BorderRadii Radii, BoxShadowList? Shadow = null,
    CssGradient? BackgroundImage = null,
    GradientPainter.RoundedCorners RoundedCorners = GradientPainter.RoundedCorners.All,
    LogicalBounds? TopBorderOpening = null, bool AlignRoundedContourToPixels = false)
{
    internal CapturedBoxDecoration(RgbaColor? Background, CapturedBorderEdge Left, CapturedBorderEdge Right,
        CapturedBorderEdge Top, CapturedBorderEdge Bottom, double Radius = 0, BoxShadowList? Shadow = null,
        CssGradient? BackgroundImage = null,
        GradientPainter.RoundedCorners RoundedCorners = GradientPainter.RoundedCorners.All,
        LogicalBounds? TopBorderOpening = null, bool AlignRoundedContourToPixels = false)
        : this(Background, Left, Right, Top, Bottom, new BorderRadii(Radius), Shadow, BackgroundImage,
            RoundedCorners, TopBorderOpening, AlignRoundedContourToPixels)
    {
    }

    internal double Radius => Radii.IsUniform ? Radii.TopLeft : 0;
    internal bool HasRoundedCorners => Radii.IsRounded;
}
internal readonly record struct CapturedFocusOutline(LogicalBounds Bounds, OutlineStyle Outline,
    double Offset, BorderRadii Radii, RgbaColor? FarEdgeColour = null);
internal sealed record CapturedRoundedClip(RoundedBoxContour Value);
internal readonly record struct CapturedControl(ControlDrawing? Drawing, LogicalBounds Bounds, LogicalBounds ContentBounds,
    CapturedBoxDecoration? Decoration, bool ForceDrawWhenOffscreen, LogicalBounds Clip, UiNode? Origin = null,
    CapturedRoundedClip? RoundedClipReference = null, IReadOnlyList<CapturedOpacityGroup>? OpacityGroups = null,
    DisplayTransform? Transform = null)
{
    internal RoundedBoxContour? RoundedClip => RoundedClipReference?.Value;
}

internal readonly record struct CapturedOpacityGroup(UiElement Owner, double Opacity,
    double FilterX = 0, double FilterY = 0, double BackdropX = 0, double BackdropY = 0,
    RoundedBoxContour Panel = default, LogicalBounds? Clip = null, ShapeContour? Shape = null)
{
    internal bool HasFilterSampling => FilterX > 0 || FilterY > 0;
    internal bool HasBackdropSampling => BackdropX > 0 || BackdropY > 0;
    internal bool HasBlurSampling => HasFilterSampling || HasBackdropSampling;
    internal bool RequiresIsolation => Opacity < 1 || HasBlurSampling || Shape is not null;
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

    internal static ControlFrame FromOwnedLists(List<CapturedControl>? controls, List<CapturedControl> drawOrder,
        long visualSerial, CaretDamageCandidate? caretDamage, bool hasActiveTransitions,
        bool requestsNextFrame = false, PresentationDrawOrderStorage? storage = null)
    {
        ArgumentNullException.ThrowIfNull(drawOrder);
        IReadOnlyList<CapturedControl> controlView = controls is null
            ? Array.Empty<CapturedControl>()
            : controls.AsReadOnly();
        IReadOnlyList<CapturedControl> drawOrderView = storage is null
            ? drawOrder.AsReadOnly()
            : new CapturedControlDrawOrderView(drawOrder, storage);
        return new ControlFrame(controlView, drawOrderView, visualSerial, caretDamage, hasActiveTransitions,
            requestsNextFrame);
    }

    internal IReadOnlyList<CapturedControl> Controls => _controls;
    internal IReadOnlyList<CapturedControl> DrawOrder => _drawOrder;
    internal long VisualSerial { get; }
    internal CaretDamageCandidate? CaretDamage { get; }
    internal bool HasActiveTransitions { get; }
    internal bool RequestsNextFrame { get; }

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
            type == typeof(ListBox.DecoratedRowButton) || type == typeof(ToggleButton) ||
            type == typeof(LinkLabel) || type == typeof(DropDownList) || type == typeof(CheckBox) ||
            type == typeof(RadioButton) || type == typeof(Slider) || type == typeof(RangeSlider) ||
            type == typeof(TextBox) || type == typeof(TextEditor) || type == typeof(ProgressBar) ||
            type == typeof(Image) || type == typeof(TreeView);
    }

    private static bool IsImmutablePreviewDrawing(ControlDrawing drawing) => drawing switch
    {
        LabelDrawing label => label.Icon is null || IsImmutableCapturedIcon(label.Icon.Value),
        PreparedLabelDrawing label => label.Icon is null || IsImmutableCapturedIcon(label.Icon.Value),
        PreparedInlineDrawing inline =>
            inline.Palette is System.Collections.ObjectModel.ReadOnlyCollection<RgbaColor> &&
            inline.Backgrounds is System.Collections.ObjectModel.ReadOnlyCollection<RgbaColor?> &&
            inline.VisibleOwners is System.Collections.ObjectModel.ReadOnlyCollection<bool>,
        RectangleDrawing => true,
        RoundedOutlineDrawing => true,
        ContourOutlineDrawing => true,
        TreeViewBranchGuidesDrawing guides => guides.Cores is LogicalBounds[] && guides.Halos is LogicalBounds[],
        ImageDrawing image => image.Source is null || IsImmutableCapturedIcon(image.Source.Value),
        ButtonDrawing button => (button.Icon is null || IsImmutableCapturedIcon(button.Icon.Value)) &&
            (button.LeadingArtwork is not { } leadingArtwork ||
                (leadingArtwork.Image is null || leadingArtwork.Image is DecodedRasterImage) &&
                (leadingArtwork.FallbackImage is null || IsImmutableCapturedIcon(leadingArtwork.FallbackImage.Value))) &&
            (button.ButtonArtworkImage is null || IsImmutableCapturedIcon(button.ButtonArtworkImage.Value)) &&
            (button.ChoiceArtwork?.MarkImage is null || IsImmutableCapturedIcon(button.ChoiceArtwork.Value.MarkImage.Value)),
        ToggleButtonDrawing or LinkLabelDrawing or DropDownListDrawing or CheckBoxDrawing or RadioButtonDrawing or
            SliderDrawing or RangeSliderDrawing or ProgressBarDrawing or TextBoxDrawing or TextEditorDrawing => true,
        _ => false
    };

    private static bool IsImmutableCapturedIcon(CapturedIcon icon) => icon.Source is RasterImage or SvgImage;

    internal static ControlFrame CombineOwned(ControlFrame first, ControlFrame second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return new ControlFrame(first._controls.Concat(second._controls).ToArray(),
            first._drawOrder.Concat(second._drawOrder).ToArray());
    }

    private static LogicalBounds UnionBounds(LogicalBounds first, LogicalBounds second)
    {
        double left = Math.Min(first.X, second.X);
        double top = Math.Min(first.Y, second.Y);
        double right = Math.Max(first.Right, second.Right);
        double bottom = Math.Max(first.Bottom, second.Bottom);
        return new(left, top, right - left, bottom - top);
    }

    private static LogicalBounds ExpandWithinViewport(LogicalBounds bounds, double x, double y,
        LogicalBounds visible)
    {
        double left = Math.Max(visible.X, bounds.X - x);
        double top = Math.Max(visible.Y, bounds.Y - y);
        double right = Math.Min(visible.Right, bounds.Right + x);
        double bottom = Math.Min(visible.Bottom, bounds.Bottom + y);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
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
        LogicalBounds rootViewport = clipBounds is { } damage ? viewport.Intersect(damage) : viewport;
        ReplayRange(0, _drawOrder.Count, 0, context, rootViewport);
        return replayCount;

        void ReplayRange(int start, int end, int groupDepth, IControlDrawingContext drawingContext,
            LogicalBounds paintViewport)
        {
            int index = start;
            while (index < end)
            {
                CapturedControl original = _drawOrder[index];
                IReadOnlyList<CapturedOpacityGroup> groups = original.OpacityGroups ?? Array.Empty<CapturedOpacityGroup>();
                CapturedOpacityGroup? group = groups.Count > groupDepth
                    ? groups[groupDepth]
                    : null;
                if (group is { } opacityGroup)
                {
                    int groupEnd = index + 1;
                    LogicalBounds bounds = default;
                    bool hasBounds = AddOpacityInkBounds(original, groupDepth, paintViewport, ref bounds);
                    bool forceDrawWhenClipped = original.ForceDrawWhenOffscreen;
                    while (groupEnd < end && HasGroup(_drawOrder[groupEnd], groupDepth, opacityGroup.Owner))
                    {
                        CapturedControl member = _drawOrder[groupEnd];
                        hasBounds |= AddOpacityInkBounds(member, groupDepth, paintViewport, ref bounds);
                        forceDrawWhenClipped |= member.ForceDrawWhenOffscreen;
                        groupEnd++;
                    }
                    if (!hasBounds && forceDrawWhenClipped)
                    {
                        for (int memberIndex = index; memberIndex < groupEnd; memberIndex++)
                            ReplayControl(_drawOrder[memberIndex], drawingContext, paintViewport);
                        index = groupEnd;
                        continue;
                    }
                    if (opacityGroup.Shape is { } shape)
                    {
                        int replayStart = index;
                        if (hasBounds)
                            drawingContext.DrawClippedGroup(bounds, shape.Map(1, 1, offsetX, offsetY),
                                () => ReplayRange(replayStart, groupEnd, groupDepth + 1, drawingContext, paintViewport));
                        index = groupEnd;
                        continue;
                    }
                    bool hasBackdropDescendant = HasBackdropGroup(index, groupEnd, groupDepth);
                    bool needsBlurGroup = opacityGroup.HasBlurSampling ||
                        opacityGroup.Opacity < 1 && hasBackdropDescendant;
                    if (opacityGroup.Opacity <= 0)
                    {
                        index = groupEnd;
                        continue;
                    }
                    if (needsBlurGroup && hasBounds &&
                        bounds.Width > 0 && bounds.Height > 0)
                    {
                        int replayStart = index;
                        int replayEnd = groupEnd;
                        LogicalBounds groupClip = opacityGroup.Clip is { } capturedClip
                            ? ShiftBounds(capturedClip) : paintViewport;
                        groupClip = groupClip.Intersect(paintViewport);
                        if (groupClip.Width <= 0 || groupClip.Height <= 0)
                        {
                            index = groupEnd;
                            continue;
                        }
                        bounds = bounds.Intersect(groupClip);
                        if (bounds.Width <= 0 || bounds.Height <= 0)
                        {
                            index = groupEnd;
                            continue;
                        }
                        RoundedBoxContour panel = opacityGroup.Panel;
                        if (offsetX != 0 || offsetY != 0)
                            panel = panel.Translate(offsetX, offsetY);
                        LogicalBounds sourceBounds = bounds;
                        if (opacityGroup.HasFilterSampling)
                        {
                            LogicalBounds filterSource = LogicalBoundsMath.ExpandFinite(bounds, opacityGroup.FilterX * 3,
                                opacityGroup.FilterY * 3);
                            if (opacityGroup.Clip is { } actualClip)
                                filterSource = filterSource.Intersect(ShiftBounds(actualClip));
                            LogicalBounds actualInk = default;
                            for (int memberIndex = index; memberIndex < groupEnd; memberIndex++)
                                AddOpacityInkBounds(_drawOrder[memberIndex], groupDepth + 1,
                                    filterSource, ref actualInk);
                            if (actualInk.Width > 0 && actualInk.Height > 0)
                                filterSource = filterSource.Intersect(actualInk);
                            else
                                filterSource = default;
                            sourceBounds = filterSource.Width > 0 && filterSource.Height > 0
                                ? UnionBounds(bounds, filterSource)
                                : bounds;
                        }
                        if (opacityGroup.HasFilterSampling && opacityGroup.HasBackdropSampling)
                        {
                            var backdropGroup = new BlurGroup(bounds, groupClip, panel,
                                0, 0, opacityGroup.BackdropX, opacityGroup.BackdropY,
                                opacityGroup.Opacity, hasBackdropDescendant,
                                BackdropClip: viewport);
                            var foregroundGroup = new BlurGroup(bounds, groupClip, panel,
                                opacityGroup.FilterX, opacityGroup.FilterY, 0, 0, 1,
                                SourceBounds: sourceBounds);
                            drawingContext.DrawBlurGroup(backdropGroup, backdropContext =>
                                backdropContext.DrawBlurGroup(foregroundGroup, replayContext =>
                                    ReplayRange(replayStart, replayEnd, groupDepth + 1, replayContext,
                                        sourceBounds)));
                        }
                        else
                        {
                            var blurGroup = new BlurGroup(bounds, groupClip, panel,
                                opacityGroup.FilterX, opacityGroup.FilterY,
                                opacityGroup.BackdropX, opacityGroup.BackdropY,
                                opacityGroup.Opacity, hasBackdropDescendant,
                                opacityGroup.HasFilterSampling ? sourceBounds : null,
                                opacityGroup.HasBackdropSampling ? viewport : null);
                            LogicalBounds replayViewport = opacityGroup.HasFilterSampling ? sourceBounds : bounds;
                            drawingContext.DrawBlurGroup(blurGroup,
                                replayContext => ReplayRange(replayStart, replayEnd, groupDepth + 1, replayContext,
                                    replayViewport));
                        }
                    }
                    else if (opacityGroup.Opacity > 0 && opacityGroup.Opacity < 1 && hasBounds &&
                        bounds.Width > 0 && bounds.Height > 0)
                    {
                        int replayStart = index;
                        int replayEnd = groupEnd;
                        drawingContext.DrawOpacityGroup(bounds, opacityGroup.Opacity,
                            () => ReplayRange(replayStart, replayEnd, groupDepth + 1, drawingContext, paintViewport));
                    }
                    else
                    {
                        ReplayRange(index, groupEnd, groupDepth + 1, drawingContext, paintViewport);
                    }
                    index = groupEnd;
                    continue;
                }

                ReplayControl(original, drawingContext, paintViewport);
                index++;
            }
        }

        bool HasGroup(CapturedControl control, int depth, UiElement owner)
        {
            IReadOnlyList<CapturedOpacityGroup> groups = control.OpacityGroups ?? Array.Empty<CapturedOpacityGroup>();
            return groups.Count > depth && ReferenceEquals(groups[depth].Owner, owner);
        }

        bool HasBackdropGroup(int start, int end, int currentDepth)
        {
            for (int memberIndex = start; memberIndex < end; memberIndex++)
            {
                IReadOnlyList<CapturedOpacityGroup> groups = _drawOrder[memberIndex].OpacityGroups ??
                    Array.Empty<CapturedOpacityGroup>();
                for (int depth = currentDepth + 1; depth < groups.Count; depth++)
                    if (groups[depth].HasBackdropSampling)
                        return true;
            }

            return false;
        }

        bool AddOpacityInkBounds(CapturedControl original, int groupDepth, LogicalBounds paintViewport,
            ref LogicalBounds bounds)
        {
            CapturedControl control = ShiftAndClip(original);
            DisplayTransform transform = control.Transform ?? DisplayTransform.Identity;
            LogicalBounds sourceInk = BoxShadowPainter.InkBounds(control.Bounds, control.Decoration)
                .Intersect(control.Clip);
            LogicalBounds ink = transform.Map(sourceInk);
            IReadOnlyList<CapturedOpacityGroup> groups = original.OpacityGroups ?? Array.Empty<CapturedOpacityGroup>();
            for (int depth = groupDepth; depth < groups.Count; depth++)
            {
                if (groups[depth].BackdropX <= 0 && groups[depth].BackdropY <= 0) continue;
                LogicalBounds panel = ShiftBounds(groups[depth].Panel.Bounds);
                if (panel.Width > 0 && panel.Height > 0)
                    ink = ink.Width <= 0 || ink.Height <= 0 ? panel : UnionBounds(ink, panel);
            }
            for (int depth = groups.Count - 1; depth >= groupDepth; depth--)
                ink = ExpandWithinViewport(ink, groups[depth].FilterX * 3,
                    groups[depth].FilterY * 3, paintViewport);
            ink = ink.Intersect(paintViewport);
            if (ink.Width <= 0 || ink.Height <= 0) return false;
            bounds = bounds.Width <= 0 || bounds.Height <= 0 ? ink : UnionBounds(bounds, ink);
            return true;
        }

        LogicalBounds ShiftBounds(LogicalBounds bounds) => new(bounds.X + offsetX, bounds.Y + offsetY,
            bounds.Width, bounds.Height);

        CapturedControl ShiftAndClip(CapturedControl original)
        {
            if (original.Transform is { } transform)
            {
                if (offsetX != 0 || offsetY != 0)
                    transform = transform with
                    {
                        TranslateX = transform.TranslateX + offsetX,
                        TranslateY = transform.TranslateY + offsetY
                    };
                return original with { Transform = transform };
            }

            CapturedControl control = original;
            if (offsetX != 0 || offsetY != 0)
                control = control with
                {
                    Bounds = new(control.Bounds.X + offsetX, control.Bounds.Y + offsetY, control.Bounds.Width, control.Bounds.Height),
                    Clip = new(control.Clip.X + offsetX, control.Clip.Y + offsetY, control.Clip.Width, control.Clip.Height)
                };
            return control;
        }

        void ReplayControl(CapturedControl original, IControlDrawingContext drawingContext,
            LogicalBounds paintViewport)
        {
            CapturedControl control = ShiftAndClip(original);
            bool filterInputVisible = HasVisibleFilterSupport(original);
            if (control.Transform is { } transform)
            {
                if (!transform.IsInvertible) return;
                LogicalBounds hostClip = transform.Map(control.Clip);
                hostClip = hostClip.Intersect(paintViewport);
                LogicalBounds sourceInk = BoxShadowPainter.InkBounds(control.Bounds, control.Decoration);
                LogicalBounds hostInk = transform.Map(sourceInk);
                if (!control.ForceDrawWhenOffscreen && !hostInk.Intersect(hostClip).Intersects(paintViewport) &&
                    !filterInputVisible) return;
                if (control.Decoration is null && control.Drawing is null) return;

                replayCount++;
                ReplayTransformed(control, transform, hostClip, sourceInk, filterInputVisible, paintViewport,
                    drawingContext);
                return;
            }

            if (clipBounds is not null)
                control = control with { Clip = control.Clip.Intersect(paintViewport) };
            ReplayDirect(control, paintViewport, drawingContext, counted: false,
                keepFilterInput: filterInputVisible);
        }

        void ReplayTransformed(CapturedControl control, DisplayTransform transform, LogicalBounds hostClip,
            LogicalBounds sourceInk, bool keepFilterInput, LogicalBounds paintViewport,
            IControlDrawingContext drawingContext)
        {
            drawingContext.DrawTransformed(sourceInk, transform, hostClip, transformedContext =>
            {
                LogicalBounds sourceClip = transform.InverseMap(hostClip);
                sourceClip = ExpandToPixelCoverage(transformedContext, sourceClip);
                LogicalBounds sourceViewport = ExpandToPixelCoverage(transformedContext,
                    transform.InverseMap(paintViewport));
                ReplayDirect(control with { Clip = sourceClip, Transform = null }, sourceViewport,
                    transformedContext, counted: true, keepFilterInput: keepFilterInput);
            });
        }

        void ReplayDirect(CapturedControl control, LogicalBounds drawViewport,
            IControlDrawingContext drawingContext, bool counted, bool keepFilterInput = false)
        {
            LogicalBounds inkBounds = BoxShadowPainter.InkBounds(control.Bounds, control.Decoration);
            if (!control.ForceDrawWhenOffscreen && !keepFilterInput &&
                !inkBounds.Intersect(control.Clip).Intersects(drawViewport)) return;
            if (control.Decoration is null && control.Drawing is null) return;
            if (!counted) replayCount++;
            if (control.Decoration is { } decoration)
            {
                LogicalBounds decorationBounds = decoration.AlignRoundedContourToPixels && decoration.HasRoundedCorners
                    ? drawingContext.AlignToPixels(control.Bounds)
                    : control.Bounds;
                if (decorationBounds.Width > 0 && decorationBounds.Height > 0)
                {
                    if (decoration.Shadow is { } shadows && shadows.Any(shadow => !shadow.Inset))
                        DrawShadow(drawingContext, decorationBounds, decoration, control.Clip, drawViewport, inset: false);
                    using (BeginScope(drawingContext, decorationBounds, control.Clip))
                        DrawDecoration(drawingContext, new LogicalBounds(0, 0, decorationBounds.Width, decorationBounds.Height),
                            decoration);
                    if (decoration.Shadow is { } insetShadows && insetShadows.Any(shadow => shadow.Inset) &&
                        !BoxShadowPainter.TryGetSingleHardInset(insetShadows, out _))
                        DrawShadow(drawingContext, decorationBounds, decoration, control.Clip, drawViewport, inset: true);
                }
            }
            if (control.Drawing is { } drawing)
            {
                var contentBounds = new LogicalBounds(control.Bounds.X + control.ContentBounds.X,
                    control.Bounds.Y + control.ContentBounds.Y, control.ContentBounds.Width, control.ContentBounds.Height);
                RoundedBoxContour? roundedClip = control.RoundedClip?.Translate(-control.ContentBounds.X, -control.ContentBounds.Y);
                using (BeginScope(drawingContext, contentBounds, control.Clip, roundedClip))
                    drawing.Draw(drawingContext, contentBounds.Width, contentBounds.Height);
            }
        }

        static LogicalBounds ExpandToPixelCoverage(IControlDrawingContext context, LogicalBounds bounds)
        {
            if (context.PixelScale is not { } scale || !double.IsFinite(scale) || scale <= 0 ||
                bounds.Width <= 0 || bounds.Height <= 0)
                return bounds;

            LogicalBounds pixelOrigin = context.AlignToPixels(new LogicalBounds(0, 0, 0, 0));
            LogicalBounds pixels = DrawingPixelEdge.ToPixelBoundsOutwards(bounds,
                -pixelOrigin.X, -pixelOrigin.Y, scale);
            return new LogicalBounds(pixelOrigin.X + pixels.X / scale, pixelOrigin.Y + pixels.Y / scale,
                pixels.Width / scale, pixels.Height / scale);
        }

        bool HasVisibleFilterSupport(CapturedControl original)
        {
            IReadOnlyList<CapturedOpacityGroup> groups = original.OpacityGroups ?? Array.Empty<CapturedOpacityGroup>();
            bool hasFilter = false;
            for (int depth = 0; depth < groups.Count; depth++)
                hasFilter |= groups[depth].HasFilterSampling;
            if (!hasFilter) return false;

            CapturedControl control = ShiftAndClip(original);
            DisplayTransform transform = control.Transform ?? DisplayTransform.Identity;
            LogicalBounds ink = transform.Map(BoxShadowPainter.InkBounds(control.Bounds, control.Decoration)
                .Intersect(control.Clip));
            for (int depth = groups.Count - 1; depth >= 0; depth--)
                ink = ExpandWithinViewport(ink, groups[depth].FilterX * 3,
                    groups[depth].FilterY * 3, rootViewport);
            return ink.Intersects(rootViewport);
        }
    }

    void ICapturedDrawingFrame.Draw(IControlDrawingContext context, LogicalBounds viewport) => Draw(context, viewport);

    public void Dispose()
    {
        if (_drawOrder is CapturedControlDrawOrderView ownedDrawOrder)
        {
            ownedDrawOrder.Dispose();
            return;
        }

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

    private static void DrawShadow(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration, LogicalBounds controlClip, LogicalBounds viewport, bool inset)
    {
        LogicalBounds clip = controlClip.Intersect(viewport);
        LogicalBounds shadowScope = BoxShadowPainter.InkBounds(bounds, decoration.Shadow, inset).Intersect(clip);
        if (shadowScope.Width <= 0 || shadowScope.Height <= 0) return;
        using (BeginScope(context, shadowScope, clip))
            BoxShadowPainter.Draw(context, bounds, decoration, clip, inset, shadowScope.X, shadowScope.Y);
    }

    internal static void DrawDecoration(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration)
    {
        double width = bounds.Width, height = bounds.Height;
        if (width <= 0 || height <= 0) return;
        if (decoration.TopBorderOpening is not null || decoration.HasRoundedCorners &&
            (decoration.RoundedCorners != GradientPainter.RoundedCorners.All ||
             HasTranslucentBorder(decoration) ||
            (decoration.Left != decoration.Right || decoration.Left != decoration.Top ||
             decoration.Left != decoration.Bottom || BoxShadowPainter.TryGetSingleHardInset(decoration.Shadow, out _))))
        {
            double? pixelScale = decoration.TopBorderOpening is null &&
                (decoration.AlignRoundedContourToPixels || !decoration.Radii.IsUniform)
                ? context.PixelScale : null;
            RoundedBoxPainter.DrawDecoration(context, bounds, decoration, pixelScale);
            return;
        }
        if (decoration.HasRoundedCorners)
        {
            if (!decoration.Radii.IsUniform || decoration.RoundedCorners != GradientPainter.RoundedCorners.All)
            {
                RoundedBoxPainter.DrawDecoration(context, bounds, decoration, context.PixelScale);
                return;
            }

            double radius = decoration.Radii.TopLeft;
            context.DrawRoundedBox(bounds, radius,
                decoration.Background,
                decoration.Left.Width, ToOpaque(decoration.Left.Colour), ToOpaque(decoration.Bottom.Colour));
            if (decoration.BackgroundImage is not null)
                GradientPainter.Draw(context, decoration.BackgroundImage,
                    bounds.X + decoration.Left.Width, bounds.Y + decoration.Top.Width,
                    Math.Max(0, width - decoration.Left.Width - decoration.Right.Width),
                    Math.Max(0, height - decoration.Top.Width - decoration.Bottom.Width),
                    radius - Math.Max(Math.Max(decoration.Left.Width, decoration.Right.Width),
                        Math.Max(decoration.Top.Width, decoration.Bottom.Width)));
            return;
        }
        if (decoration.Background is { } squareBackground)
            context.FillRectangle(bounds, squareBackground);
        if (decoration.BackgroundImage is not null)
            GradientPainter.Draw(context, decoration.BackgroundImage,
                bounds.X + decoration.Left.Width, bounds.Y + decoration.Top.Width,
                Math.Max(0, width - decoration.Left.Width - decoration.Right.Width),
                Math.Max(0, height - decoration.Top.Width - decoration.Bottom.Width), 0);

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
        if (!BoxShadowPainter.TryGetSingleHardInset(decoration.Shadow, out BoxShadow shadow) ||
            innerWidth == 0 || middleHeight == 0) return;
        double shadowTop = Math.Min(middleHeight, shadow.Spread);
        double shadowBottom = Math.Min(middleHeight - shadowTop, shadow.Spread);
        double shadowLeft = Math.Min(innerWidth, shadow.Spread);
        double shadowRight = Math.Min(innerWidth - shadowLeft, shadow.Spread);
        RgbColor shadowColour = new(shadow.Colour.R, shadow.Colour.G, shadow.Colour.B);
        context.FillRectangle(new LogicalBounds(bounds.X + left, bounds.Y + top, innerWidth, shadowTop), shadowColour);
        if (shadowBottom > 0)
            context.FillRectangle(new LogicalBounds(bounds.X + left, bounds.Bottom - bottom - shadowBottom, innerWidth, shadowBottom), shadowColour);
        double shadowMiddleHeight = middleHeight - shadowTop - shadowBottom;
        if (shadowMiddleHeight > 0)
        {
            context.FillRectangle(new LogicalBounds(bounds.X + left, bounds.Y + top + shadowTop, shadowLeft, shadowMiddleHeight), shadowColour);
            if (shadowRight > 0)
                context.FillRectangle(new LogicalBounds(bounds.Right - right - shadowRight, bounds.Y + top + shadowTop, shadowRight, shadowMiddleHeight), shadowColour);
        }
    }

    private static bool HasTranslucentBorder(CapturedBoxDecoration decoration) =>
        decoration.Left.Colour is { A: < byte.MaxValue } || decoration.Right.Colour is { A: < byte.MaxValue } ||
        decoration.Top.Colour is { A: < byte.MaxValue } || decoration.Bottom.Colour is { A: < byte.MaxValue };

    private static RgbColor? ToOpaque(RgbaColor? colour) => colour is { A: byte.MaxValue } opaque
        ? new RgbColor(opaque.R, opaque.G, opaque.B) : null;

}

internal sealed class PresentationDrawOrderStorage
{
    private List<CapturedControl>? _spare;
    private bool _disposed;

    internal List<CapturedControl> Take()
    {
        List<CapturedControl>? drawOrder = _spare;
        _spare = null;
        return drawOrder ?? new List<CapturedControl>();
    }

    internal void Return(List<CapturedControl> drawOrder)
    {
        int count = drawOrder.Count;
        // Keep capacity across small boundary changes so a 256/257 entry view does not regrow every frame.
        bool droppedAfterShrink = drawOrder.Capacity > 4 && count <= drawOrder.Capacity / 4;
        drawOrder.Clear();
        if (_disposed || count == 0 || droppedAfterShrink) return;
        if (_spare is null) _spare = drawOrder;
    }

    internal void Dispose()
    {
        _disposed = true;
        _spare = null;
    }
}

internal sealed class CapturedControlDrawOrderView(List<CapturedControl> drawOrder,
    PresentationDrawOrderStorage storage) : IReadOnlyList<CapturedControl>, IDisposable
{
    private List<CapturedControl>? _drawOrder = drawOrder;

    public int Count => _drawOrder?.Count ?? 0;
    public CapturedControl this[int index] => (_drawOrder ?? throw new ArgumentOutOfRangeException(nameof(index)))[index];

    public IEnumerator<CapturedControl> GetEnumerator() =>
        _drawOrder is { } currentDrawOrder
            ? currentDrawOrder.GetEnumerator()
            : ((IEnumerable<CapturedControl>)Array.Empty<CapturedControl>()).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public void Dispose()
    {
        List<CapturedControl>? currentDrawOrder = _drawOrder;
        _drawOrder = null;
        if (currentDrawOrder is null) return;

        try
        {
            ControlFrame.DisposeOwnedDrawings(currentDrawOrder);
        }
        finally
        {
            storage.Return(currentDrawOrder);
        }
    }
}
