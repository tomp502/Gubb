using Gubb.Controls;
using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Hosting;

internal static class UiFrameDrawing
{
    internal static void DrawFrame(IControlDrawingContext drawing, UiGeometrySnapshot geometry, UiFrameSnapshot frame,
        bool clipTitleToCaption = false)
    {
        LogicalBounds surface = geometry.SurfaceBounds;
        double width = surface.Width, height = surface.Height;
        double border = frame.Maximised ? 0 : frame.Border;
        double titleHeight = frame.TitleHeight;
        float shade = frame.Active ? .22f : .13f;
        var surfaceColour = new RgbColor((byte)Math.Round(shade * 255), (byte)Math.Round(shade * 255), (byte)Math.Round(shade * 255));
        RgbColor titleColour = frame.Palette?.Title ?? RgbColor.White;
        FrameThemeTreatment treatment = frame.Palette?.Treatment ?? FrameThemeTreatment.Generic;
        bool groupedCaption = frame.CaptionLayout == CaptionLayout.Grouped;
        bool authoredXpFrame = frame.Palette is { SurfacePart: { ArtworkWinner: true, Artwork: "xp-blue" },
            CaptionBand: { ArtworkWinner: true, Artwork: "xp-blue" } };
        double authoredCommonFaceSize = authoredXpFrame
            ? CommonAuthoredFaceSize(frame, width, Math.Min(titleHeight, height),
                AuthoredCaptionClearance(frame.Palette, titleHeight, height, geometry.Public.Scale), 10)
            : 0;
        var glyph = new RgbColor(230, 230, 230);
        using (drawing.BeginControl(surface))
        {
            if (frame.Palette is { } framePalette)
            {
                if (authoredXpFrame && framePalette.Surface is { } authoredSurface)
                {
                    drawing.FillRectangle(new LogicalBounds(0, titleHeight, border, Math.Max(0, height - titleHeight - border)), authoredSurface);
                    drawing.FillRectangle(new LogicalBounds(width - border, titleHeight, border, Math.Max(0, height - titleHeight - border)), authoredSurface);
                    drawing.FillRectangle(new LogicalBounds(0, height - border, width, border), authoredSurface);
                }
                else if (!authoredXpFrame && framePalette.Surface is { } themedSurface)
                {
                    drawing.FillRectangle(new LogicalBounds(0, 0, width, titleHeight), themedSurface);
                    drawing.FillRectangle(new LogicalBounds(0, titleHeight, border, Math.Max(0, height - titleHeight - border)), themedSurface);
                    drawing.FillRectangle(new LogicalBounds(width - border, titleHeight, border, Math.Max(0, height - titleHeight - border)), themedSurface);
                    drawing.FillRectangle(new LogicalBounds(0, height - border, width, border), themedSurface);
                }
            }
            else
            {
                drawing.FillRectangle(new LogicalBounds(0, 0, width, titleHeight), surfaceColour);
                drawing.FillRectangle(new LogicalBounds(0, titleHeight, border, Math.Max(0, height - titleHeight - border)), surfaceColour);
                drawing.FillRectangle(new LogicalBounds(width - border, titleHeight, border, Math.Max(0, height - titleHeight - border)), surfaceColour);
                drawing.FillRectangle(new LogicalBounds(0, height - border, width, border), surfaceColour);
            }
            if (frame.Palette?.SurfacePart is { ImageWinner: true, FillGradient: { } surfaceGradient })
                DrawFrameSurfaceGradient(drawing, surfaceGradient, width, height, titleHeight, border,
                    includeCaption: !authoredXpFrame);
            if (!groupedCaption && !authoredXpFrame && treatment == FrameThemeTreatment.WindowsXpBlue)
                DrawOpaqueFrameBands(drawing, width, height, titleHeight, border, frame.Active, treatment,
                    frame.Palette?.Surface, frame.Palette?.Border);
            if (frame.Palette?.Border is { } themedBorder)
                DrawFrameBorder(drawing, themedBorder, width, height, titleHeight, border);
            if (authoredXpFrame && frame.Palette?.CaptionBand is { } captionBand)
                DrawAuthoredCaptionBand(drawing, captionBand, width, Math.Min(titleHeight, height),
                    Math.Min(Math.Min(titleHeight, height), frame.Palette?.Border?.Top?.Width ?? 0));
            else if (groupedCaption && frame.Palette?.CaptionBand is { } groupedBand)
                DrawAuthoredCaptionBand(drawing, groupedBand, width, Math.Min(titleHeight, height),
                    Math.Min(Math.Min(titleHeight, height), frame.Palette?.Border?.Top?.Width ?? 0));
            for (int button = 1; button <= 3; button++)
            {
                if (!UiFrameChromeLayout.IsButtonPresent(button, frame.CaptionPolicy)) continue;
                LogicalBounds buttonBounds = UiFrameChromeLayout.ButtonBounds(button, width, border,
                    titleHeight, frame.CaptionLayout);
                double x = buttonBounds.X;
                if (frame.CaptionLayout != CaptionLayout.Grouped && !authoredXpFrame)
                    buttonBounds = ClampFrameBounds(x, border, 32, Math.Max(0, titleHeight - border), width, height);
                bool highlight = frame.Kind == UiNativeTargetKind.Win32
                    ? frame.HoveredButton == button && (frame.PressedButton == 0 || frame.PressedButton == button)
                    : frame.HoveredButton == button;
                FrameThemeButtonPalette? themedButton = frame.Palette is { } palette
                    ? FrameButtonPalette(palette, button) : null;
                if (groupedCaption && themedButton is { } groupedButton)
                {
                    DrawGroupedFrameButton(drawing, buttonBounds, groupedButton, button, frame);
                    continue;
                }
                if (authoredXpFrame && themedButton is { ImageWinner: true, FrameArtworkWinner: true, FrameArtwork: "xp-blue" } authoredButton)
                {
                    continue;
                }
                RgbColor icon = themedButton?.Glyph ?? (button == 3 ? new RgbColor(242, 166, 166) : glyph);
                bool xpCloseProfile = button == 3 && themedButton is
                    { ImageWinner: true, CloseArtworkWinner: true, CloseArtwork: "xp-blue" };
                bool closeImageWinner = button == 3 && themedButton is { ImageWinner: true };
                if (xpCloseProfile) continue;
                if (closeImageWinner && themedButton is { } authoredClose)
                {
                    continue;
                }
                if (treatment == FrameThemeTreatment.WindowsXpBlue)
                {
                    LogicalBounds face = XpFrameButtonBounds(buttonBounds, width, height, button,
                        frame.CaptionPolicy == UiFrameCaptionPolicy.Standard);
                    if (face.Width >= 10 && face.Height >= 10)
                    {
                        if (themedButton?.Fill is { } xpFill)
                            DrawXpFrameButton(drawing, face, XpFrameFaceColour(xpFill, button),
                                frame.PressedButton == button && frame.HoveredButton == button);
                        DrawXpFrameGlyph(drawing, face, button, Blend(icon, new(255, 255, 255), .32), frame.Maximised);
                    }
                    continue;
                }
                if (themedButton?.Fill is { } themedFill)
                {
                    drawing.FillRectangle(buttonBounds, themedFill);
                }
                else if (highlight && frame.Palette is null)
                {
                    float buttonShade = frame.PressedButton == button ? .35f : frame.Kind == UiNativeTargetKind.Wayland ? .28f : .35f;
                    var fill = new RgbColor((byte)Math.Round(buttonShade * 255), (byte)Math.Round(buttonShade * 255), (byte)Math.Round(buttonShade * 255));
                    drawing.FillRectangle(new LogicalBounds(x, border, 32, Math.Max(0, titleHeight - border)), fill);
                }
                DrawGenericFrameGlyph(drawing, x, button, icon, frame.Maximised, width, height);
            }
            if (groupedCaption && frame.Palette is { } groupedPalette)
                DrawGroupedFrameEdges(drawing, width, height, border, titleHeight, frame, groupedPalette);
        }
        if (!groupedCaption && (authoredXpFrame || frame.Palette?.Close.ImageWinner == true) && frame.Palette is { } authoredPalette)
        {
            for (int button = 1; button <= 3; button++)
            {
                if (!UiFrameChromeLayout.IsButtonPresent(button, frame.CaptionPolicy)) continue;
                FrameThemeButtonPalette themedButton = FrameButtonPalette(authoredPalette, button);
                LogicalBounds buttonBounds = UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight, frame.CaptionLayout);
                if (!authoredXpFrame)
                    buttonBounds = ClampFrameBounds(buttonBounds.X, border, 32, Math.Max(0, titleHeight - border), width, height);

                if (authoredXpFrame && themedButton is { ImageWinner: true, FrameArtworkWinner: true, FrameArtwork: "xp-blue" })
                {
                    DrawAuthoredXpFrameButton(drawing, surface, themedButton, buttonBounds, button, width, height,
                        titleHeight, authoredCommonFaceSize, frame, geometry.Public.Scale, surface.X, surface.Y);
                    continue;
                }

                if (button != 3 || !themedButton.ImageWinner) continue;
                RgbColor icon = themedButton.Glyph;
                if (themedButton is { CloseArtworkWinner: true, CloseArtwork: "xp-blue" })
                {
                    LogicalBounds face = XpFrameButtonBounds(buttonBounds, width, height, button,
                        frame.CaptionPolicy == UiFrameCaptionPolicy.Standard);
                    if (face.Width >= 10 && face.Height >= 10)
                    {
                        using (drawing.BeginControl(surface, face))
                        {
                            DrawAuthoredFrameBox(drawing, face, themedButton);
                            DrawXpFrameGlyph(drawing, face, button, icon, frame.Maximised);
                        }
                        DrawAuthoredFrameEdges(drawing, surface, face, themedButton);
                    }
                    continue;
                }

                using (drawing.BeginControl(surface, buttonBounds))
                {
                    DrawAuthoredFrameBox(drawing, buttonBounds, themedButton);
                    DrawGenericFrameGlyph(drawing, buttonBounds.X, button, icon, frame.Maximised, width, height);
                }
                DrawAuthoredFrameEdges(drawing, surface, buttonBounds, themedButton);
            }
        }
        DecodedRasterImage? captionIcon = drawing.SupportsRasterImages ? frame.Icon : null;
        (LogicalBounds? iconBounds, LogicalBounds titleBounds) = UiFrameChromeLayout.CaptionLayout(captionIcon,
            width, height, frame.Border, titleHeight, frame.CaptionLayout, frame.CaptionPolicy);
        if (captionIcon is not null && iconBounds is { } iconArea)
        {
            LogicalBounds iconClip = new(border, 0, Math.Max(0, width - border * 2), Math.Max(0, titleHeight));
            using (drawing.BeginControl(iconArea, iconClip))
                drawing.DrawImage(captionIcon, new LogicalBounds(0, 0, iconArea.Width, iconArea.Height));
        }
        LogicalBounds titleClip = clipTitleToCaption
            ? new LogicalBounds(border, 0, Math.Max(0, width - border * 2), Math.Max(0, titleHeight))
            : titleBounds;
        using (drawing.BeginControl(titleBounds, titleClip))
                drawing.DrawText(frame.Title, null, 16, titleColour,
                new LogicalBounds(0, 0, titleBounds.Width, titleBounds.Height));
    }

    private static void DrawFrameBorder(IControlDrawingContext drawing, FrameThemeBorder border,
        double width, double height, double titleHeight, double frameBorder)
    {
        static void Draw(IControlDrawingContext target, FrameThemeEdge? edge, double x, double y,
            double w, double h, double limitWidth, double limitHeight)
        {
            if (edge is not { } value || w <= 0 || h <= 0) return;
            LogicalBounds bounds = ClampFrameBounds(x, y, w, h, limitWidth, limitHeight);
            if (bounds.Width > 0 && bounds.Height > 0) target.FillRectangle(bounds, value.Color);
        }

        double top = Math.Min(Math.Min(height, titleHeight), border.Top?.Width ?? 0);
        double bottomBand = Math.Min(Math.Max(0, height - titleHeight), frameBorder);
        double bottom = Math.Min(bottomBand, border.Bottom?.Width ?? 0);
        double sideTop = top;
        double sideHeight = Math.Max(0, height - sideTop - bottom);
        double left = Math.Min(width, Math.Min(frameBorder, border.Left?.Width ?? 0));
        double right = Math.Min(Math.Max(0, width - left), Math.Min(frameBorder, border.Right?.Width ?? 0));
        Draw(drawing, border.Top, 0, 0, width, top, width, height);
        Draw(drawing, border.Left, 0, sideTop, left, sideHeight, width, height);
        Draw(drawing, border.Right, width - right, sideTop, right, sideHeight, width, height);
        Draw(drawing, border.Bottom, 0, height - bottom, width, bottom, width, height);
    }

    private static FrameThemeButtonPalette FrameButtonPalette(FrameThemePalette palette, int button) => button switch
    {
        1 => palette.Minimise,
        2 => palette.Maximise,
        _ => palette.Close
    };

    private static void DrawAuthoredCaptionBand(IControlDrawingContext drawing, FrameThemePartPalette part,
        double width, double titleHeight, double outerTop)
    {
        FrameThemeEdge? top = part.Border?.Top;
        FrameThemeEdge? bottom = part.Border?.Bottom;
        double y = Math.Min(titleHeight, outerTop + (top?.Width ?? 0));
        double h = Math.Max(0, titleHeight - y - Math.Min(titleHeight, bottom?.Width ?? 0));
        if (h > 0 && (part.FillWinner || part.ImageWinner && part.FillGradient is not null))
        {
            var area = new LogicalBounds(0, y, width, h);
            RgbaColor? fill = part.FillWinner ? part.Fill : null;
            if (part.Radius > 0) drawing.DrawRoundedBox(area, part.Radius, fill, 0, null, null);
            else if (fill is { } solid) drawing.FillRectangle(area, solid);
        }
        if (part.ImageWinner && part.FillGradient is { } gradient && h > 0)
            GradientPainter.DrawVertical(drawing, gradient, 0, y, width, h, part.Radius);
        DrawAuthoredBandEdge(drawing, top, 0, y - (top?.Width ?? 0), width, top?.Width ?? 0, width, titleHeight);
        DrawAuthoredBandEdge(drawing, bottom, 0, titleHeight - (bottom?.Width ?? 0), width, bottom?.Width ?? 0, width, titleHeight);
    }

    private static void DrawFrameSurfaceGradient(IControlDrawingContext drawing, CssVerticalGradient gradient,
        double width, double height, double titleHeight, double border, bool includeCaption)
    {
        titleHeight = Math.Clamp(titleHeight, 0, height);
        border = Math.Clamp(border, 0, Math.Min(width, height));
        double lowerHeight = Math.Max(0, height - titleHeight - border);
        if (includeCaption)
            GradientPainter.DrawVertical(drawing, gradient, 0, 0, width, height, 0,
                clip: new LogicalBounds(0, 0, width, titleHeight));
        if (border <= 0) return;
        GradientPainter.DrawVertical(drawing, gradient, 0, 0, width, height, 0,
            clip: new LogicalBounds(0, titleHeight, border, lowerHeight));
        GradientPainter.DrawVertical(drawing, gradient, 0, 0, width, height, 0,
            clip: new LogicalBounds(width - border, titleHeight, border, lowerHeight));
        GradientPainter.DrawVertical(drawing, gradient, 0, 0, width, height, 0,
            clip: new LogicalBounds(0, height - border, width, border));
    }

    private static void DrawAuthoredBandEdge(IControlDrawingContext drawing, FrameThemeEdge? edge,
        double x, double y, double width, double height, double limitWidth, double limitHeight)
    {
        if (edge is not { } value || width <= 0 || height <= 0) return;
        LogicalBounds bounds = ClampFrameBounds(x, y, width, height, limitWidth, limitHeight);
        if (bounds.Width > 0 && bounds.Height > 0) drawing.FillRectangle(bounds, value.Color);
    }

    private static void DrawAuthoredXpFrameButton(IControlDrawingContext drawing, LogicalBounds surface,
        FrameThemeButtonPalette palette, LogicalBounds slot, int button, double width, double height,
        double titleHeight, double commonFaceSize, UiFrameSnapshot frame, double scale, double originX, double originY)
    {
        LogicalBounds available = AuthoredCaptionClearance(frame.Palette, titleHeight, height, scale);
        LogicalBounds clippedSlot = slot.Intersect(new LogicalBounds(0, available.Y, width, available.Height));
        if (clippedSlot.Width <= 0 || clippedSlot.Height <= 0) return;
        const double minimumFace = 10;
        double faceSize = commonFaceSize;
        if (faceSize < minimumFace) return;
        if (clippedSlot.Width - 2 < faceSize) return;

        double centreY = available.Y + available.Height / 2;
        double verticalFit = 2 * Math.Max(0, Math.Min(centreY - clippedSlot.Y, clippedSlot.Bottom - centreY));
        if (clippedSlot.Width - 2 < faceSize || verticalFit < faceSize) return;
        double groupAdjustment = frame.CaptionPolicy == UiFrameCaptionPolicy.Standard
            ? button switch { 1 => 2.5, 3 => -2.5, _ => 0 } : 0;
        double centreX = Math.Clamp(clippedSlot.X + clippedSlot.Width / 2 + groupAdjustment,
            clippedSlot.X + faceSize / 2, clippedSlot.Right - faceSize / 2);
        double leftCandidate = Math.Max(clippedSlot.X, centreX - faceSize / 2);
        double rightCandidate = Math.Min(clippedSlot.Right, centreX + faceSize / 2);
        double topCandidate = centreY - faceSize / 2;
        double bottomCandidate = centreY + faceSize / 2;
        double left = SnapInward(leftCandidate, originX, scale, inwardEnd: false);
        double right = SnapInward(rightCandidate, originX, scale, inwardEnd: true);
        double top = SnapInward(topCandidate, originY, scale, inwardEnd: false);
        double bottom = SnapInward(bottomCandidate, originY, scale, inwardEnd: true);
        if (right - left < minimumFace || bottom - top < minimumFace) return;
        var face = new LogicalBounds(left, top, right - left, bottom - top);

        // Caption buttons use flat scopes. Paint each face after the surrounding frame
        // scope and clip the rounded pen to its exact snapped bounds.
        using (drawing.BeginControl(surface, face))
        {
            DrawAuthoredFrameBox(drawing, face, palette);
            DrawAuthoredXpFrameGlyph(drawing, face, button, palette.Glyph, palette.FontSize,
                palette.GlyphWeight, frame.Maximised, scale, originX, originY);
        }
        DrawAuthoredFrameEdges(drawing, surface, face, palette);
    }

    private static double CommonAuthoredFaceSize(UiFrameSnapshot frame, double width, double titleHeight,
        LogicalBounds available, double minimumFace)
    {
        FrameThemePalette framePalette = frame.Palette ?? throw new InvalidOperationException("Authored frame buttons require a sampled palette.");
        double common = double.PositiveInfinity;
        for (int number = 1; number <= 3; number++)
        {
            if (!UiFrameChromeLayout.IsButtonPresent(number, frame.CaptionPolicy)) continue;
            FrameThemeButtonPalette buttonPalette = number switch
            {
                1 => framePalette.Minimise,
                2 => framePalette.Maximise,
                _ => framePalette.Close
            };
            if (!buttonPalette.ImageWinner || !buttonPalette.FrameArtworkWinner || buttonPalette.FrameArtwork != "xp-blue") continue;
            LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(number, width,
                frame.Maximised ? 0 : frame.Border, titleHeight, frame.CaptionLayout);
            LogicalBounds clipped = slot.Intersect(new LogicalBounds(0, available.Y, width, available.Height));
            double centreY = available.Y + available.Height / 2;
            double symmetricHeight = 2 * Math.Max(0, Math.Min(centreY - clipped.Y, clipped.Bottom - centreY));
            double candidate = Math.Min(buttonPalette.Width > 0 ? buttonPalette.Width : 28,
                Math.Min(Math.Max(0, clipped.Width - 2), Math.Min(buttonPalette.Height > 0 ? buttonPalette.Height : 28, symmetricHeight)));
            if (candidate >= minimumFace) common = Math.Min(common, candidate);
        }
        return double.IsPositiveInfinity(common) ? 0 : common;
    }

    private static LogicalBounds AuthoredCaptionClearance(FrameThemePalette? palette,
        double titleHeight, double surfaceHeight, double scale)
    {
        titleHeight = Math.Min(titleHeight, surfaceHeight);
        FrameThemePartPalette? caption = palette?.CaptionBand;
        double outerTop = Math.Min(titleHeight, palette?.Border?.Top?.Width ?? 0);
        FrameThemeEdge? topEdge = caption?.Border?.Top;
        FrameThemeEdge? bottomEdge = caption?.Border?.Bottom;
        // Keep the existing one-physical-pixel gap; the exact face clip below
        // contains any backend stroke rounding.
        double clearance = 1 / Math.Max(scale, .01);
        double top = Math.Min(titleHeight, outerTop + (topEdge?.Width ?? 0) + Math.Max(caption?.PaddingTop ?? 0, clearance));
        double bottom = Math.Max(top, titleHeight - (bottomEdge?.Width ?? 0) - Math.Max(caption?.PaddingBottom ?? 0, clearance));
        return new LogicalBounds(0, top, 0, Math.Max(0, bottom - top));
    }

    private static double SnapInward(double coordinate, double origin, double scale, bool inwardEnd)
    {
        scale = Math.Max(scale, .01);
        double physical = (origin + coordinate) * scale;
        double snapped = inwardEnd ? Math.Floor(physical + 1e-8) : Math.Ceiling(physical - 1e-8);
        return snapped / scale - origin;
    }

    private static void DrawAuthoredFrameGlyph(IControlDrawingContext drawing, LogicalBounds face, int button,
        RgbColor colour, double fontSize, FontWeight weight, bool maximised)
    {
        double unit = Math.Clamp(fontSize, 7, 16) / 12;
        double stroke = Math.Clamp(unit * (weight >= FontWeight.Bold ? 1.7 : 1.3), 1, 2.5);
        double size = Math.Min(10 * unit, Math.Min(face.Width, face.Height) - 2 * stroke);
        if (size <= 0) return;
        double x = face.X + (face.Width - size) / 2;
        double y = face.Y + (face.Height - size) / 2;
        if (button == 1)
            drawing.FillRectangle(new LogicalBounds(x, y + size - stroke, size, stroke), colour);
        else if (button == 2)
        {
            if (maximised)
            {
                double rear = size * .72;
                DrawFrameOutline(drawing, x + size - rear, y, rear, rear, colour, stroke);
                DrawFrameOutline(drawing, x, y + size - rear, rear, rear, colour, stroke);
            }
            else
            {
                DrawFrameOutline(drawing, x, y, size, size, colour, stroke);
                drawing.FillRectangle(new LogicalBounds(x + stroke, y + stroke, size - 2 * stroke, stroke), colour);
            }
        }
        else
        {
            int steps = Math.Max(7, (int)Math.Ceiling(size));
            for (int i = 0; i < steps; i++)
            {
                double offset = size * i / steps;
                drawing.FillRectangle(new LogicalBounds(x + offset, y + offset, stroke, stroke), colour);
                drawing.FillRectangle(new LogicalBounds(x + size - offset - stroke, y + offset, stroke, stroke), colour);
            }
        }
    }

    private static void DrawAuthoredXpFrameGlyph(IControlDrawingContext drawing, LogicalBounds face, int button,
        RgbColor colour, double fontSize, FontWeight weight, bool maximised, double scale,
        double originX, double originY)
    {
        scale = Math.Max(.01, scale);
        double weightScale = weight >= FontWeight.Bold ? 1 : .92;
        double size = Math.Min(10 * Math.Clamp(fontSize, 7, 16) / 12 * weightScale,
            Math.Min(face.Width, face.Height) - 2);
        if (size <= 0) return;

        double x = face.X + (face.Width - size) / 2;
        double y = face.Y + (face.Height - size) / 2;
        double strokePixels = 1;
        double stroke = Math.Max(1 / scale,
            Gubb.Contracts.Hosting.FramePixelEdge.Round(strokePixels, scale) / scale);
        double titleStroke = Math.Max(stroke,
            Gubb.Contracts.Hosting.FramePixelEdge.Round(1.5, scale) / scale);

        void Fill(double left, double top, double width, double height)
        {
            double snappedLeft = SnapGlyphEdge(left, originX, scale);
            double snappedTop = SnapGlyphEdge(top, originY, scale);
            double snappedRight = SnapGlyphEdge(left + width, originX, scale);
            double snappedBottom = SnapGlyphEdge(top + height, originY, scale);
            if (snappedRight > snappedLeft && snappedBottom > snappedTop)
                drawing.FillRectangle(new LogicalBounds(snappedLeft, snappedTop,
                    snappedRight - snappedLeft, snappedBottom - snappedTop), colour);
        }

        void Outline(double left, double top, double width, double height)
        {
            Fill(left, top, width, stroke);
            Fill(left, top, stroke, height);
            Fill(left + width - stroke, top, stroke, height);
            Fill(left, top + height - stroke, width, stroke);
        }

        if (button == 1)
        {
            double dashWidth = size * .84;
            Fill(x + (size - dashWidth) / 2, y + size - stroke * 1.7, dashWidth, stroke * 1.5);
        }
        else if (button == 2 && maximised)
        {
            double window = size * .62;
            double rearX = x + size - window;
            double frontX = x;
            double frontY = y + size - window;
            Fill(rearX, y, window, stroke);
            Fill(rearX, y, stroke, frontY - y);
            Fill(rearX + window - stroke, y, stroke, window);
            Fill(frontX + window, y + window - stroke, rearX + window - (frontX + window), stroke);
            Outline(frontX, frontY, window, window);
            Fill(frontX + stroke, frontY + stroke, window - stroke * 2, titleStroke);
        }
        else if (button == 2)
        {
            Outline(x, y, size, size);
            Fill(x + stroke, y + stroke, size - stroke * 2, titleStroke);
        }
        else
        {
            int steps = Math.Max(7, (int)Math.Round(size * scale));
            for (int step = 0; step <= steps; step++)
            {
                double offset = (size - stroke) * step / steps;
                Fill(x + offset, y + offset, stroke, stroke);
                Fill(x + size - stroke - offset, y + offset, stroke, stroke);
            }
        }
    }

    private static double SnapGlyphEdge(double coordinate, double origin, double scale) =>
        Gubb.Contracts.Hosting.FramePixelEdge.Round(origin + coordinate, scale) / scale - origin;

    private static void DrawOpaqueFrameBands(IControlDrawingContext drawing, double width, double height,
        double titleHeight, double border, bool active, FrameThemeTreatment treatment, RgbaColor? surface,
        FrameThemeBorder? replacedEdges)
    {
        if (width <= 0 || height <= 0 || titleHeight <= 0) return;
        RgbColor baseColour = surface is { } colour ? new(colour.R, colour.G, colour.B) :
            treatment == FrameThemeTreatment.WindowsXpBlue ? new(0, 84, 227) : new(59, 110, 165);
        RgbColor highlight = Blend(baseColour, new(255, 255, 255), active ? .42 : .26);
        RgbColor shade = Shade(baseColour, active ? .56 : .72);
        double topBand = Math.Min(2, titleHeight);
        double topStroke = Math.Min(topBand, replacedEdges?.Top?.Width ?? 0);
        if (topBand > topStroke)
            drawing.FillRectangle(ClampFrameBounds(0, topStroke, width, topBand - topStroke, width, height), highlight);
        double lowerBand = Math.Min(2, Math.Max(0, titleHeight - topBand));
        if (lowerBand > 0)
            drawing.FillRectangle(ClampFrameBounds(0, titleHeight - lowerBand, width, lowerBand, width, height), shade);
        double edge = Math.Min(1, Math.Min(border, Math.Min(width, height)));
        if (edge > 0 && replacedEdges?.Left is null)
            drawing.FillRectangle(ClampFrameBounds(0, titleHeight, edge, height - titleHeight, width, height), shade);
        if (edge > 0 && replacedEdges?.Right is null)
            drawing.FillRectangle(ClampFrameBounds(width - edge, titleHeight, edge, height - titleHeight, width, height), shade);
        if (edge > 0 && replacedEdges?.Bottom is null)
        {
            drawing.FillRectangle(ClampFrameBounds(0, height - edge, width, edge, width, height), shade);
        }
    }

    private static LogicalBounds XpFrameButtonBounds(LogicalBounds bounds, double width, double height,
        int button, bool standardGrouping)
    {
        double outerRim = bounds.Y <= 0 ? 4 : 2;
        double size = Math.Min(28, Math.Min(bounds.Width - 2, bounds.Height - outerRim));
        if (size < 10) return new(bounds.X, bounds.Y, 0, 0);
        double centredInset = (bounds.Height - size) / 2;
        double topInset = bounds.Y <= 0 ? Math.Max(2, centredInset) : Math.Max(.75, centredInset - .75);
        double groupAdjustment = standardGrouping ? button switch { 1 => 1.5, 3 => -1.5, _ => 0 } : 0;
        double x = bounds.X + (bounds.Width - size) / 2 + groupAdjustment;
        x = Math.Clamp(x, bounds.X + 1, bounds.Right - size - 1);
        return ClampFrameBounds(x, bounds.Y + topInset,
            size, size, width, height);
    }

    private static void DrawXpFrameButton(IControlDrawingContext drawing, LogicalBounds face, RgbaColor fill,
        bool pressed)
    {
        RgbColor baseColour = new(fill.R, fill.G, fill.B);
        if (pressed) baseColour = Shade(baseColour, .88);
        RgbColor upperRim = Blend(baseColour, new(255, 255, 255), pressed ? .24 : .62);
        RgbColor lowerRim = Shade(baseColour, pressed ? .72 : .65);
        RgbColor top = Blend(baseColour, new(255, 255, 255), pressed ? .03 : .25);
        RgbColor middle = Blend(baseColour, new(255, 255, 255), pressed ? .02 : .15);
        RgbColor bottom = Shade(baseColour, pressed ? .94 : .88);
        double radius = Math.Min(3.5, face.Width * .13);

        // One quiet rounded rim keeps the button distinct without forming a heavy inset box.
        var body = new RgbaColor(baseColour.R, baseColour.G, baseColour.B, fill.A);
        drawing.DrawRoundedBox(face, radius, body, 1, upperRim, lowerRim);

        // Close-value horizontal strips follow the rounded corners to form a soft opaque face taper.
        const int bands = 12;
        double innerTop = face.Y + 1;
        double innerHeight = Math.Max(0, face.Height - 2);
        double bandHeight = innerHeight / bands;
        for (int band = 0; band < bands; band++)
        {
            double y = innerTop + band * bandHeight;
            double centre = y + bandHeight / 2 - face.Y;
            double cornerDepth = Math.Min(centre, face.Height - centre);
            double radiusRemainder = radius - cornerDepth;
            double cornerInset = cornerDepth < radius
                ? radius - Math.Sqrt(Math.Max(0, radius * radius - radiusRemainder * radiusRemainder))
                : 0;
            double x = face.X + 1 + cornerInset;
            double bandWidth = Math.Max(0, face.Width - 2 - cornerInset * 2);
            double progress = (band + .5) / bands;
            RgbColor colour = progress < .5
                ? Blend(top, middle, progress * 2)
                : Blend(middle, bottom, (progress - .5) * 2);
            var translucentColour = new RgbaColor(colour.R, colour.G, colour.B, fill.A);
            var bandBounds = new LogicalBounds(x, y, bandWidth, bandHeight);
            if (fill.A == byte.MaxValue) drawing.FillRectangle(bandBounds, colour);
            else drawing.FillRectangle(bandBounds, translucentColour);
        }
    }

    private static void DrawAuthoredFrameBox(IControlDrawingContext drawing, LogicalBounds face,
        FrameThemeButtonPalette palette)
    {
        double radius = Math.Clamp(palette.Radius, 0, Math.Min(face.Width, face.Height) / 2);
        FrameThemeBorder? authoredBorder = palette.Border;
        FrameThemeEdge? top = authoredBorder?.Top;
        FrameThemeEdge? bottom = authoredBorder?.Bottom;
        FrameThemeEdge? left = authoredBorder?.Left;
        FrameThemeEdge? right = authoredBorder?.Right;
        double? edgeWidth = top?.Width ?? left?.Width ?? right?.Width ?? bottom?.Width;
        if (top is { } topEdge && topEdge.Width != edgeWidth ||
            right is { } rightEdge && rightEdge.Width != edgeWidth ||
            bottom is { } bottomEdge && bottomEdge.Width != edgeWidth ||
            left is { } leftEdge && leftEdge.Width != edgeWidth)
            throw new NotSupportedException("Authored Close borders require equal edge widths.");
        bool completeBorder = top is not null && right is not null && bottom is not null && left is not null;
        double border = completeBorder ? Math.Min(Math.Min(face.Width, face.Height), top!.Value.Width) : 0;
        RgbaColor? fill = palette.FillWinner ? palette.Fill : null;
        drawing.DrawRoundedBox(face, radius, palette.FillGradient is null ? fill : null,
            border, completeBorder ? top?.Color : null, completeBorder ? bottom?.Color : null);
        if (palette.FillGradient is { } gradient)
            GradientPainter.DrawVertical(drawing, gradient, face.X, face.Y, face.Width, face.Height, radius, border);
    }

    private static void DrawGroupedFrameButton(IControlDrawingContext drawing, LogicalBounds face,
        FrameThemeButtonPalette palette, int button, UiFrameSnapshot frame)
    {
        if (face.Width <= 0 || face.Height <= 0) return;
        double radius = Math.Clamp(palette.Radius, 0, Math.Min(face.Width, face.Height) / 2);
        RgbaColor? fill = palette.FillWinner ? palette.Fill : null;
        bool leftOuter = button == 1 || frame.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
        bool rightOuter = button == 3 || frame.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
        if (palette.FillGradient is { } gradient)
            GradientPainter.DrawVertical(drawing, gradient, face.X, face.Y, face.Width, face.Height, radius,
                roundedCorners: (leftOuter ? GradientPainter.RoundedCorners.BottomLeft : 0) |
                    (rightOuter ? GradientPainter.RoundedCorners.BottomRight : 0));
        else if (fill is { } solid)
            DrawGroupedSolid(drawing, face, radius, solid, leftOuter, rightOuter);

        DrawAuthoredFrameGlyph(drawing, face, button, palette.Glyph, palette.FontSize,
            palette.GlyphWeight, frame.Maximised);
    }

    private static void DrawGroupedFrameEdges(IControlDrawingContext drawing, double width, double height,
        double border, double titleHeight, UiFrameSnapshot frame, FrameThemePalette palette)
    {
        for (int button = 1; button <= 3; button++)
        {
            if (!UiFrameChromeLayout.IsButtonPresent(button, frame.CaptionPolicy)) continue;
            LogicalBounds face = UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight, frame.CaptionLayout);
            FrameThemeButtonPalette style = FrameButtonPalette(palette, button);
            double radius = Math.Clamp(style.Radius, 0, Math.Min(face.Width, face.Height) / 2);
            bool leftOuter = button == 1 || frame.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
            bool rightOuter = button == 3 || frame.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
            PaintGroupedHorizontalEdge(drawing, style.Border?.Top, face, top: true,
                radius, leftOuter, rightOuter, width, height);
            PaintGroupedHorizontalEdge(drawing, style.Border?.Bottom, face, top: false,
                radius, leftOuter, rightOuter, width, height);
        }

        // The right-hand slot owns each seam; its left edge falls back to the left slot's right edge.
        if (frame.CaptionPolicy == UiFrameCaptionPolicy.Standard)
        {
            LogicalBounds minimise = UiFrameChromeLayout.ButtonBounds(1, width, border, titleHeight, frame.CaptionLayout);
            LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, frame.CaptionLayout);
            LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, frame.CaptionLayout);
            PaintGroupedVerticalEdge(drawing, palette.Minimise.Border?.Left, minimise, left: true,
                palette.Minimise.Radius, width, height, taperBottom: true);
            PaintGroupedVerticalEdge(drawing, palette.Maximise.Border?.Left ?? palette.Minimise.Border?.Right,
                maximise, left: true, palette.Maximise.Radius, width, height);
            PaintGroupedVerticalEdge(drawing, palette.Close.Border?.Left ?? palette.Maximise.Border?.Right,
                close, left: true, palette.Close.Radius, width, height);
            PaintGroupedVerticalEdge(drawing, palette.Close.Border?.Right, close, left: false,
                palette.Close.Radius, width, height, taperBottom: true);
        }
        else
        {
            LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, frame.CaptionLayout);
            PaintGroupedVerticalEdge(drawing, palette.Close.Border?.Left, close, left: true,
                palette.Close.Radius, width, height, taperBottom: true);
            PaintGroupedVerticalEdge(drawing, palette.Close.Border?.Right, close, left: false,
                palette.Close.Radius, width, height, taperBottom: true);
        }
    }

    private static void DrawGroupedSolid(IControlDrawingContext drawing, LogicalBounds face, double radius,
        RgbaColor fill, bool roundLeft, bool roundRight)
    {
        if (radius <= 0)
        {
            drawing.FillRectangle(face, fill);
            return;
        }
        double bandHeight = Math.Min(1, face.Height);
        for (double top = 0; top < face.Height; top += bandHeight)
        {
            double height = Math.Min(bandHeight, face.Height - top);
            double centre = top + height / 2;
            double inset = GradientPainter.BottomCornerInset(radius, face.Height - centre);
            double leftInset = roundLeft ? inset : 0;
            double rightInset = roundRight ? inset : 0;
            drawing.FillRectangle(new LogicalBounds(face.X + leftInset, face.Y + top,
                Math.Max(0, face.Width - leftInset - rightInset), height), fill);
        }
    }

    private static void PaintGroupedHorizontalEdge(IControlDrawingContext drawing, FrameThemeEdge? edge,
        LogicalBounds face, bool top, double radius, bool roundLeft, bool roundRight, double width, double height)
    {
        if (edge is not { } value || value.Width <= 0) return;
        radius = Math.Clamp(radius, 0, Math.Min(face.Width, face.Height) / 2);
        double thickness = Math.Min(value.Width, face.Height);
        double y = top ? face.Y : face.Bottom - thickness;
        if (top)
        {
            LogicalBounds bounds = ClampFrameBounds(face.X, y, face.Width, thickness, width, height);
            if (bounds.Width > 0 && bounds.Height > 0) drawing.FillRectangle(bounds, value.Color);
            return;
        }
        double bandHeight = Math.Min(1, thickness);
        for (double offset = 0; offset < thickness; offset += bandHeight)
        {
            double heightAt = Math.Min(bandHeight, thickness - offset);
            double distance = face.Bottom - (y + offset + heightAt / 2);
            double inset = GradientPainter.BottomCornerInset(radius, distance);
            double left = roundLeft ? inset : 0;
            double right = roundRight ? inset : 0;
            LogicalBounds bounds = ClampFrameBounds(face.X + left, y + offset,
                Math.Max(0, face.Width - left - right), heightAt, width, height);
            if (bounds.Width > 0 && bounds.Height > 0) drawing.FillRectangle(bounds, value.Color);
        }
    }

    private static void PaintGroupedVerticalEdge(IControlDrawingContext drawing, FrameThemeEdge? edge,
        LogicalBounds face, bool left, double radius, double width, double height, bool taperBottom = false)
    {
        if (edge is not { } value || value.Width <= 0) return;
        radius = Math.Clamp(radius, 0, Math.Min(face.Width, face.Height) / 2);
        double thickness = Math.Min(value.Width, face.Width);
        double x = left ? face.X : face.Right - thickness;
        double straightHeight = taperBottom ? Math.Max(0, face.Height - radius) : face.Height;
        LogicalBounds straight = ClampFrameBounds(x, face.Y, thickness, straightHeight, width, height);
        if (straight.Width > 0 && straight.Height > 0) drawing.FillRectangle(straight, value.Color);
        if (!taperBottom || radius <= 0) return;
        double bandHeight = Math.Min(1, radius);
        for (double offset = 0; offset < radius; offset += bandHeight)
        {
            double heightAt = Math.Min(bandHeight, radius - offset);
            double distance = radius - (offset + heightAt / 2);
            double inset = GradientPainter.BottomCornerInset(radius, distance);
            double xAt = left ? face.X + inset : face.Right - inset - thickness;
            LogicalBounds corner = ClampFrameBounds(xAt, face.Bottom - radius + offset,
                thickness, heightAt, width, height);
            if (corner.Width > 0 && corner.Height > 0) drawing.FillRectangle(corner, value.Color);
        }
    }

    private static void DrawAuthoredFrameEdges(IControlDrawingContext drawing, LogicalBounds surface,
        LogicalBounds face, FrameThemeButtonPalette palette)
    {
        double radius = Math.Clamp(palette.Radius, 0, Math.Min(face.Width, face.Height) / 2);
        double maximumThickness = Math.Min(face.Width, face.Height);
        FrameThemeBorder? border = palette.Border;
        FrameThemeEdge? top = border?.Top;
        FrameThemeEdge? bottom = border?.Bottom;
        FrameThemeEdge? left = border?.Left;
        FrameThemeEdge? right = border?.Right;
        bool completeBorder = top is not null && right is not null && bottom is not null && left is not null;

        void DrawEdge(FrameThemeEdge? edge, LogicalBounds clip)
        {
            if (edge is not { } value || value.Width <= 0) return;
            double thickness = Math.Min(value.Width, maximumThickness);
            if (thickness <= 0) return;
            using (drawing.BeginControl(surface, clip))
                drawing.DrawRoundedBox(face, radius, null, thickness, value.Color, value.Color);
        }

        if (completeBorder)
        {
            if (radius >= maximumThickness / 2) return;
            double thickness = Math.Min(top!.Value.Width, maximumThickness);
            double sideTop = face.Y + radius;
            double sideHeight = Math.Max(0, face.Height - radius * 2);
            if (sideHeight <= 0) return;
            if (left!.Value.Color != top.Value.Color)
                DrawEdge(left, new LogicalBounds(face.X, sideTop, thickness, sideHeight));
            if (right!.Value.Color != top.Value.Color)
                DrawEdge(right, new LogicalBounds(face.Right - thickness, sideTop, thickness, sideHeight));
            return;
        }

        if (top is { } topEdge)
        {
            double thickness = Math.Min(topEdge.Width, maximumThickness);
            double extent = Math.Min(face.Height, radius + thickness);
            DrawEdge(topEdge, new LogicalBounds(face.X, face.Y, face.Width, extent));
        }
        if (bottom is { } bottomEdge)
        {
            double thickness = Math.Min(bottomEdge.Width, maximumThickness);
            double extent = Math.Min(face.Height, radius + thickness);
            DrawEdge(bottomEdge, new LogicalBounds(face.X, face.Bottom - extent, face.Width, extent));
        }
        if (left is { } leftEdge)
        {
            double thickness = Math.Min(leftEdge.Width, maximumThickness);
            DrawEdge(leftEdge, new LogicalBounds(face.X, face.Y, thickness, face.Height));
        }
        if (right is { } rightEdge)
        {
            double thickness = Math.Min(rightEdge.Width, maximumThickness);
            DrawEdge(rightEdge, new LogicalBounds(face.Right - thickness, face.Y, thickness, face.Height));
        }
    }

    private static void DrawGenericFrameGlyph(IControlDrawingContext drawing, double x, int button,
        RgbColor icon, bool maximised, double width, double height)
    {
        if (button == 1) drawing.FillRectangle(ClampFrameBounds(x + 10, 20, 12, 2, width, height), icon);
        else if (button == 2)
        {
            if (maximised)
            {
                drawing.FillRectangle(ClampFrameBounds(x + 13, 9, 11, 2, width, height), icon);
                drawing.FillRectangle(ClampFrameBounds(x + 22, 9, 2, 10, width, height), icon);
            }
            drawing.FillRectangle(ClampFrameBounds(x + 9, 12, 12, 2, width, height), icon);
            drawing.FillRectangle(ClampFrameBounds(x + 9, 12, 2, 11, width, height), icon);
            drawing.FillRectangle(ClampFrameBounds(x + 19, 12, 2, 11, width, height), icon);
            drawing.FillRectangle(ClampFrameBounds(x + 9, 21, 12, 2, width, height), icon);
        }
        else
        {
            for (int p = 0; p < 10; p++)
            {
                drawing.FillRectangle(ClampFrameBounds(x + 11 + p, 11 + p, 2, 2, width, height), icon);
                drawing.FillRectangle(ClampFrameBounds(x + 20 - p, 11 + p, 2, 2, width, height), icon);
            }
        }
    }

    private static void DrawXpFrameGlyph(IControlDrawingContext drawing, LogicalBounds face, int button,
        RgbColor glyph, bool maximised)
    {
        double scale = face.Width / 24;
        double glyphSize = 9 * scale;
        double x = face.X + (face.Width - glyphSize) / 2;
        double y = face.Y + (face.Height - glyphSize) / 2;
        if (button == 1)
        {
            drawing.FillRectangle(new LogicalBounds(x + scale, y + 6.5 * scale, glyphSize - 2 * scale, 1.5 * scale), glyph);
        }
        else if (button == 2 && maximised)
        {
            // Only draw the rear window edges that remain visible around the front window.
            drawing.FillRectangle(new LogicalBounds(x + 2 * scale, y, 6 * scale, scale), glyph);
            drawing.FillRectangle(new LogicalBounds(x + 7 * scale, y + scale, scale, 3 * scale), glyph);
            drawing.FillRectangle(new LogicalBounds(x + 6 * scale, y + 5 * scale, 2 * scale, scale), glyph);
            DrawFrameOutline(drawing, x, y + 3 * scale, 6 * scale, 6 * scale, glyph, scale);
        }
        else if (button == 2)
        {
            DrawFrameOutline(drawing, x, y, glyphSize, glyphSize, glyph, scale);
            drawing.FillRectangle(new LogicalBounds(x + scale, y + scale, glyphSize - 2 * scale, scale), glyph);
        }
        else
        {
            for (int p = 0; p < 8; p++)
            {
                drawing.FillRectangle(new LogicalBounds(x + p * scale, y + p * scale,
                    1.5 * scale, 1.5 * scale), glyph);
                drawing.FillRectangle(new LogicalBounds(x + (7 - p) * scale, y + p * scale,
                    1.5 * scale, 1.5 * scale), glyph);
            }
        }
    }

    private static RgbaColor XpFrameFaceColour(RgbaColor fill, int button)
    {
        if (button != 3) return fill;
        RgbColor warmClose = Blend(new(fill.R, fill.G, fill.B), new(255, 104, 48), .38);
        return new RgbaColor(warmClose.R, warmClose.G, warmClose.B, fill.A);
    }

    private static void DrawFrameOutline(IControlDrawingContext drawing, double x, double y, double outlineWidth,
        double outlineHeight, RgbColor colour, double stroke)
    {
        drawing.FillRectangle(new LogicalBounds(x, y, outlineWidth, stroke), colour);
        drawing.FillRectangle(new LogicalBounds(x, y, stroke, outlineHeight), colour);
        drawing.FillRectangle(new LogicalBounds(x + outlineWidth - stroke, y, stroke, outlineHeight), colour);
        drawing.FillRectangle(new LogicalBounds(x, y + outlineHeight - stroke, outlineWidth, stroke), colour);
    }

    private static RgbColor Shade(RgbColor colour, double factor) =>
        new((byte)Math.Clamp(Math.Round(colour.R * factor), 0, 255), (byte)Math.Clamp(Math.Round(colour.G * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(colour.B * factor), 0, 255));

    private static RgbColor Blend(RgbColor colour, RgbColor other, double amount) =>
        new((byte)Math.Clamp(Math.Round(colour.R + (other.R - colour.R) * amount), 0, 255),
            (byte)Math.Clamp(Math.Round(colour.G + (other.G - colour.G) * amount), 0, 255),
            (byte)Math.Clamp(Math.Round(colour.B + (other.B - colour.B) * amount), 0, 255));

    private static LogicalBounds ClampFrameBounds(double x, double y, double width, double height, double limitWidth, double limitHeight)
    {
        double left = Math.Clamp(x, 0, Math.Max(0, limitWidth));
        double top = Math.Clamp(y, 0, Math.Max(0, limitHeight));
        double right = Math.Clamp(x + Math.Max(0, width), left, Math.Max(0, limitWidth));
        double bottom = Math.Clamp(y + Math.Max(0, height), top, Math.Max(0, limitHeight));
        return new LogicalBounds(left, top, right - left, bottom - top);
    }

}
