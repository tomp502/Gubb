using Gubb.Controls;
using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Hosting;

internal static class UiFrameDrawing
{
    internal static void DrawContentAndOverlay(IControlDrawingContext drawing, ICapturedDrawingFrame? frame,
        ICapturedDrawingFrame? overlay, IUiDirectDrawing? direct, LogicalBounds viewport)
    {
        if (frame is not null) frame.Draw(drawing, viewport);
        else direct!.Draw(drawing, viewport);

        if (overlay is UiDiagnosticsOverlayFrame diagnosticsOverlay)
            diagnosticsOverlay.DrawContent(drawing, viewport);
        else overlay?.Draw(drawing, viewport);
    }

    internal static void DrawImmediateFrame(IControlDrawingContext? surfaceDrawing,
        IControlDrawingContext contentDrawing, IControlDrawingContext? footerDrawing,
        ICapturedDrawingFrame? frame, ICapturedDrawingFrame? overlay, IUiDirectDrawing? direct,
        UiGeometrySnapshot geometry)
    {
        if (surfaceDrawing is not null && geometry.Frame is { } chrome)
            DrawFrame(surfaceDrawing, geometry, chrome, deferBorder: true);

        DrawContentAndOverlay(contentDrawing, frame, overlay, direct, geometry.DrawingContentBounds);

        if (footerDrawing is not null && overlay is UiDiagnosticsOverlayFrame diagnosticsFooter)
            diagnosticsFooter.DrawFooter(footerDrawing, geometry.DiagnosticsContentBounds, geometry.FullContentBounds);

        if (surfaceDrawing is not null && geometry.Frame is { } finalFrame)
            DrawFinalFrameBorder(surfaceDrawing, geometry, finalFrame);
    }

    internal static void DrawFrame(IControlDrawingContext drawing, UiGeometrySnapshot geometry, UiFrameSnapshot frame,
        bool clipTitleToCaption = false, bool deferBorder = false)
    {
        LogicalBounds surface = geometry.SurfaceBounds;
        double width = surface.Width, height = surface.Height;
        double border = frame.Maximised ? 0 : frame.Border;
        double titleHeight = frame.TitleHeight;
        float shade = frame.Active ? .22f : .13f;
        var surfaceColour = new RgbColor((byte)Math.Round(shade * 255), (byte)Math.Round(shade * 255), (byte)Math.Round(shade * 255));
        RgbaColor titleColour = frame.Palette?.Title ?? new RgbaColor(255, 255, 255, 255);
        bool groupedCaption = frame.CaptionLayout == CaptionLayout.Grouped;
        bool authoredXpFrame = frame.Palette is { SurfacePart: { ArtworkWinner: true, Artwork: "xp-blue" },
            CaptionBand: { ArtworkWinner: true, Artwork: "xp-blue" } };
        bool hasAuthoredButtonBox = frame.Palette is { } buttonPalette &&
            (HasAuthoredButtonBox(buttonPalette.Minimise) || HasAuthoredButtonBox(buttonPalette.Maximise) ||
             HasAuthoredButtonBox(buttonPalette.Close));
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
            if (frame.Palette?.CaptionBand is { } captionBand)
                DrawAuthoredCaptionBand(drawing, captionBand, width, Math.Min(titleHeight, height),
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
                RgbaColor icon = themedButton?.Glyph ?? (button == 3
                    ? new RgbaColor(242, 166, 166, 255) : new RgbaColor(glyph.R, glyph.G, glyph.B, 255));
                bool xpCloseProfile = button == 3 && themedButton is
                    { ImageWinner: true, CloseArtworkWinner: true, CloseArtwork: "xp-blue" };
                if (xpCloseProfile) continue;
                if (themedButton is { ImageWinner: true }) continue;
                if (!groupedCaption && !authoredXpFrame && themedButton is { } ordinaryButton &&
                    HasAuthoredButtonBox(ordinaryButton)) continue;
                if (themedButton?.Fill is { } themedFill)
                {
                    drawing.FillRectangle(buttonBounds, themedFill);
                }
                if (themedButton is { ImageWinner: true, FillGradient: { } gradient })
                    GradientPainter.Draw(drawing, gradient, buttonBounds.X, buttonBounds.Y,
                        buttonBounds.Width, buttonBounds.Height, themedButton.Value.Radius);
                else if (highlight && frame.Palette is null)
                {
                    float buttonShade = frame.PressedButton == button ? .35f : frame.Kind == UiNativeTargetKind.Wayland ? .28f : .35f;
                    var fill = new RgbColor((byte)Math.Round(buttonShade * 255), (byte)Math.Round(buttonShade * 255), (byte)Math.Round(buttonShade * 255));
                    drawing.FillRectangle(new LogicalBounds(x, border, 32, Math.Max(0, titleHeight - border)), fill);
                }
                if (!TryDrawGenericFrameImage(drawing, x, titleHeight, themedButton))
                    DrawGenericFrameGlyph(drawing, x, button, icon, frame.Maximised, width, height, titleHeight);
            }
            if (groupedCaption && frame.Palette is { } groupedPalette)
                DrawGroupedFrameEdges(drawing, width, height, border, titleHeight, frame, groupedPalette);
        }
        if (!groupedCaption && (authoredXpFrame || hasAuthoredButtonBox) && frame.Palette is { } authoredPalette)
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

                if (!HasAuthoredButtonBox(themedButton)) continue;
                RgbaColor icon = themedButton.Glyph;
                if (themedButton is { CloseArtworkWinner: true, CloseArtwork: "xp-blue" })
                {
                    LogicalBounds face = XpFrameButtonBounds(buttonBounds, width, height, button,
                        frame.CaptionPolicy == UiFrameCaptionPolicy.Standard);
                    if (face.Width >= 10 && face.Height >= 10)
                    {
                        using (drawing.BeginControl(surface, face))
                        {
                            DrawAuthoredFrameBox(drawing, face, themedButton, !HasDistinctCompleteBorder(themedButton));
                            if (!TryDrawCaptionImage(drawing, face, themedButton, xpProfile: true))
                                DrawXpFrameGlyph(drawing, face, button, icon, frame.Maximised);
                        }
                        DrawAuthoredFrameEdges(drawing, surface, face, themedButton);
                    }
                    continue;
                }

                using (drawing.BeginControl(surface, buttonBounds))
                {
                    DrawAuthoredFrameBox(drawing, buttonBounds, themedButton, !HasDistinctCompleteBorder(themedButton));
                    if (!TryDrawGenericFrameImage(drawing, buttonBounds.X, titleHeight, themedButton))
                        DrawGenericFrameGlyph(drawing, buttonBounds.X, button, icon, frame.Maximised, width, height,
                            titleHeight);
                }
                DrawAuthoredFrameEdges(drawing, surface, buttonBounds, themedButton);
            }
        }
        CapturedIcon? captionIcon = drawing.SupportsRasterImages
            ? frame.Icon?.Capture(titleColour)
            : null;
        (LogicalBounds? iconBounds, LogicalBounds titleBounds) = UiFrameChromeLayout.CaptionLayout(captionIcon,
            width, height, frame.Border, titleHeight, frame.CaptionLayout, frame.CaptionPolicy);
        if (captionIcon is not null && iconBounds is { } iconArea)
        {
            LogicalBounds iconClip = new(border, 0, Math.Max(0, width - border * 2), Math.Max(0, titleHeight));
            using (drawing.BeginControl(iconArea, iconClip))
                drawing.DrawImage(captionIcon.Value, new LogicalBounds(0, 0, iconArea.Width, iconArea.Height));
        }
        LogicalBounds titleClip = clipTitleToCaption
            ? new LogicalBounds(border, 0, Math.Max(0, width - border * 2), Math.Max(0, titleHeight))
            : titleBounds;
        string? titleFontFamily = frame.Palette?.TitleFontFamily;
        double titleFontSize = frame.Palette?.TitleFontSize ?? 16;
        FontWeight titleFontWeight = frame.Palette?.TitleFontWeight ?? FontWeight.Normal;
        using (drawing.BeginControl(titleBounds, titleClip))
            drawing.DrawText(frame.Title, titleFontFamily, titleFontSize, titleColour,
                new LogicalBounds(0, 0, titleBounds.Width, titleBounds.Height), fontWeight: titleFontWeight,
                spacing: frame.Palette?.TitleSpacing ?? default);
        if (!deferBorder) DrawFinalFrameBorder(drawing, geometry, frame);
    }

    internal static void DrawFinalFrameBorder(IControlDrawingContext drawing, UiGeometrySnapshot geometry,
        UiFrameSnapshot frame)
    {
        if (frame.Palette?.Border is not { } themedBorder) return;
        LogicalBounds surface = geometry.SurfaceBounds;
        double width = surface.Width, height = surface.Height;
        double frameBorder = frame.Maximised ? 0 : frame.Border;
        double titleHeight = frame.TitleHeight;
        using (drawing.BeginControl(surface))
        {
            if (frame.CornerRadius > 0)
            {
                static CapturedBorderEdge Edge(FrameThemeEdge? edge, double width) =>
                    new(width, edge?.Color);

                double top = Math.Min(Math.Min(height, titleHeight), themedBorder.Top?.Width ?? 0);
                double bottomBand = Math.Min(Math.Max(0, height - titleHeight), frameBorder);
                double bottom = Math.Min(bottomBand, themedBorder.Bottom?.Width ?? 0);
                double left = Math.Min(width, Math.Min(frameBorder, themedBorder.Left?.Width ?? 0));
                double right = Math.Min(Math.Max(0, width - left), Math.Min(frameBorder, themedBorder.Right?.Width ?? 0));
                var decoration = new CapturedBoxDecoration(null,
                    Edge(themedBorder.Left, left), Edge(themedBorder.Right, right),
                    Edge(themedBorder.Top, top), Edge(themedBorder.Bottom, bottom), frame.CornerRadius);
                RoundedBoxPainter.DrawFrameBorder(drawing, new LogicalBounds(0, 0, width, height),
                    decoration, geometry.Public.Scale);
            }
            else DrawFrameBorder(drawing, themedBorder, width, height, titleHeight, frameBorder);
        }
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

    private static bool HasAuthoredButtonBox(FrameThemeButtonPalette palette) =>
        palette.ImageWinner || palette.FillWinner || palette.Radius > 0 || palette.Border is not null;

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
            GradientPainter.Draw(drawing, gradient, 0, y, width, h, part.Radius);
        DrawAuthoredBandEdge(drawing, top, 0, y - (top?.Width ?? 0), width, top?.Width ?? 0, width, titleHeight);
        DrawAuthoredBandEdge(drawing, bottom, 0, titleHeight - (bottom?.Width ?? 0), width, bottom?.Width ?? 0, width, titleHeight);
    }

    private static void DrawFrameSurfaceGradient(IControlDrawingContext drawing, CssGradient gradient,
        double width, double height, double titleHeight, double border, bool includeCaption)
    {
        titleHeight = Math.Clamp(titleHeight, 0, height);
        border = Math.Clamp(border, 0, Math.Min(width, height));
        double lowerHeight = Math.Max(0, height - titleHeight - border);
        if (includeCaption)
            GradientPainter.Draw(drawing, gradient, 0, 0, width, height, 0,
                clip: new LogicalBounds(0, 0, width, titleHeight));
        if (border <= 0) return;
        GradientPainter.Draw(drawing, gradient, 0, 0, width, height, 0,
            clip: new LogicalBounds(0, titleHeight, border, lowerHeight));
        GradientPainter.Draw(drawing, gradient, 0, 0, width, height, 0,
            clip: new LogicalBounds(width - border, titleHeight, border, lowerHeight));
        GradientPainter.Draw(drawing, gradient, 0, 0, width, height, 0,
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
            DrawAuthoredFrameBox(drawing, face, palette, !HasDistinctCompleteBorder(palette));
            if (!TryDrawCaptionImage(drawing, face, palette, xpProfile: true))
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
            if (!buttonPalette.FrameArtworkWinner || buttonPalette.FrameArtwork != "xp-blue") continue;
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
        RgbaColor colour, double fontSize, FontWeight weight, bool maximised)
    {
        double unit = Math.Clamp(fontSize, 7, 16) / 12;
        double stroke = Math.Clamp(unit * (weight.Value >= 700 ? 1.7 : 1.3), 1, 2.5);
        double size = Math.Min((button == 3 ? 12 : 10) * unit, Math.Min(face.Width, face.Height) - 2 * stroke);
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
        RgbaColor colour, double fontSize, FontWeight weight, bool maximised, double scale,
        double originX, double originY)
    {
        scale = Math.Max(.01, scale);
        double weightScale = weight.Value >= 700 ? 1 : .92;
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

    private static bool HasDistinctCompleteBorder(FrameThemeButtonPalette palette) =>
        palette.Border is { Top: { } top, Right: { } right, Bottom: { } bottom, Left: { } left } &&
        (top.Color != right.Color || top.Color != bottom.Color || top.Color != left.Color);

    private static void DrawAuthoredFrameBox(IControlDrawingContext drawing, LogicalBounds face,
        FrameThemeButtonPalette palette, bool drawBorder = true)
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
        double borderInset = completeBorder ? Math.Min(Math.Min(face.Width, face.Height), top!.Value.Width) : 0;
        double border = drawBorder ? borderInset : 0;
        RgbaColor? fill = palette.FillWinner ? palette.Fill : null;
        ControlDrawing.DrawRoundedBox(drawing, face, radius, fill,
            border, completeBorder ? top?.Color : null, completeBorder ? bottom?.Color : null);
        if (palette.FillGradient is { } gradient)
            GradientPainter.Draw(drawing, gradient, face.X, face.Y, face.Width, face.Height, radius, borderInset);
    }

    private static void DrawGroupedFrameButton(IControlDrawingContext drawing, LogicalBounds face,
        FrameThemeButtonPalette palette, int button, UiFrameSnapshot frame)
    {
        if (face.Width <= 0 || face.Height <= 0) return;
        double radius = Math.Clamp(palette.Radius, 0, Math.Min(face.Width, face.Height) / 2);
        RgbaColor? fill = palette.FillWinner ? palette.Fill : null;
        bool leftOuter = button == 1 || frame.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
        bool rightOuter = button == 3 || frame.CaptionPolicy == UiFrameCaptionPolicy.CloseOnly;
        if (fill is { } underpaint)
            DrawGroupedSolid(drawing, face, radius, underpaint, leftOuter, rightOuter);
        if (palette.FillGradient is { } gradient)
            GradientPainter.Draw(drawing, gradient, face.X, face.Y, face.Width, face.Height, radius,
                roundedCorners: (leftOuter ? GradientPainter.RoundedCorners.BottomLeft : 0) |
                    (rightOuter ? GradientPainter.RoundedCorners.BottomRight : 0));

        if (!TryDrawCaptionImage(drawing, face, palette, xpProfile: false))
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

            FrameThemeEdge? left = style.Border?.Left;
            if (left is null && !leftOuter && button > 1)
                left = FrameButtonPalette(palette, button - 1).Border?.Right;
            FrameThemeEdge? right = rightOuter ? style.Border?.Right : null;
            FrameThemeEdge? top = style.Border?.Top;
            FrameThemeEdge? bottom = style.Border?.Bottom;

            if (HasTranslucentEdges(left, right, top, bottom))
            {
                var decoration = new CapturedBoxDecoration(null,
                    CaptureFrameEdge(left), CaptureFrameEdge(right),
                    CaptureFrameEdge(top), CaptureFrameEdge(bottom), radius,
                    RoundedCorners: (leftOuter ? GradientPainter.RoundedCorners.BottomLeft : 0) |
                        (rightOuter ? GradientPainter.RoundedCorners.BottomRight : 0));
                RoundedBoxPainter.DrawDecoration(drawing, face, decoration);
                continue;
            }

            PaintGroupedHorizontalEdge(drawing, top, face, top: true,
                radius, leftOuter, rightOuter, width, height);
            PaintGroupedHorizontalEdge(drawing, bottom, face, top: false,
                radius, leftOuter, rightOuter, width, height);
            PaintGroupedVerticalEdge(drawing, left, face, left: true,
                radius, width, height, taperBottom: leftOuter);
            PaintGroupedVerticalEdge(drawing, right, face, left: false,
                radius, width, height, taperBottom: rightOuter);
        }
    }

    private static bool HasTranslucentEdges(FrameThemeEdge? left, FrameThemeEdge? right,
        FrameThemeEdge? top, FrameThemeEdge? bottom) =>
        left is { Color.A: < byte.MaxValue } || right is { Color.A: < byte.MaxValue } ||
        top is { Color.A: < byte.MaxValue } || bottom is { Color.A: < byte.MaxValue };

    private static CapturedBorderEdge CaptureFrameEdge(FrameThemeEdge? edge) =>
        edge is { } value ? new CapturedBorderEdge(value.Width, value.Color) : default;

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
        void DrawEdge(FrameThemeEdge? edge, LogicalBounds clip)
        {
            if (edge is not { } value || value.Width <= 0) return;
            double thickness = Math.Min(value.Width, maximumThickness);
            if (thickness <= 0) return;
            using (drawing.BeginControl(surface, clip))
                ControlDrawing.DrawRoundedBox(drawing, face, radius, null, thickness, value.Color, value.Color);
        }

        if (top is { } topValue && right is { } rightValue &&
            bottom is { } bottomValue && left is { } leftValue)
        {
            if (topValue.Color != rightValue.Color || topValue.Color != bottomValue.Color || topValue.Color != leftValue.Color)
            {
                if (topValue.Width != rightValue.Width || topValue.Width != bottomValue.Width || topValue.Width != leftValue.Width)
                    throw new NotSupportedException("Authored Close borders require equal edge widths.");
                var decoration = new CapturedBoxDecoration(null,
                    new(leftValue.Width, leftValue.Color), new(rightValue.Width, rightValue.Color),
                    new(topValue.Width, topValue.Color), new(bottomValue.Width, bottomValue.Color), radius);
                using (drawing.BeginControl(surface, face))
                    RoundedBoxPainter.DrawDecoration(drawing, face, decoration);
            }
            return;
        }

        if (HasTranslucentEdges(left, right, top, bottom))
        {
            var decoration = new CapturedBoxDecoration(null,
                CaptureFrameEdge(left), CaptureFrameEdge(right),
                CaptureFrameEdge(top), CaptureFrameEdge(bottom), radius);
            using (drawing.BeginControl(surface, face))
                RoundedBoxPainter.DrawDecoration(drawing, face, decoration);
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
        RgbaColor icon, bool maximised, double width, double height, double titleHeight)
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
            double closeY = titleHeight / 2 - 6;
            for (int p = 0; p < 12; p++)
            {
                drawing.FillRectangle(ClampFrameBounds(x + 10 + p, closeY + p, 2, 2, width, height), icon);
                drawing.FillRectangle(ClampFrameBounds(x + 21 - p, closeY + p, 2, 2, width, height), icon);
            }
        }
    }

    private static bool TryDrawGenericFrameImage(IControlDrawingContext drawing, double x, double titleHeight,
        FrameThemeButtonPalette? palette)
    {
        if (palette is not { GlyphImageWinner: true } winner) return false;
        if (winner.GlyphImage is null) return true;

        drawing.DrawImage(winner.GlyphImage.Value, new LogicalBounds(x + 8, (titleHeight - 16) / 2, 16, 16));
        return true;
    }

    private static bool TryDrawCaptionImage(IControlDrawingContext drawing, LogicalBounds face,
        FrameThemeButtonPalette palette, bool xpProfile)
    {
        if (!palette.GlyphImageWinner) return false;
        if (palette.GlyphImage is null) return true;

        double unit = Math.Clamp(palette.FontSize, 7, 16) / 12;
        double visibleSize = xpProfile
            ? Math.Min(10 * unit * (palette.GlyphWeight.Value >= 700 ? 1 : .92), Math.Min(face.Width, face.Height) - 2)
            : Math.Min(10 * unit, Math.Min(face.Width, face.Height) -
                2 * Math.Clamp(unit * (palette.GlyphWeight.Value >= 700 ? 1.7 : 1.3), 1, 2.5));
        if (visibleSize <= 0) return true;

        double imageSize = Math.Min(visibleSize * 1.6, Math.Min(face.Width, face.Height));
        drawing.DrawImage(palette.GlyphImage.Value, new LogicalBounds(face.X + (face.Width - imageSize) / 2,
            face.Y + (face.Height - imageSize) / 2, imageSize, imageSize));
        return true;
    }

    private static void DrawXpFrameGlyph(IControlDrawingContext drawing, LogicalBounds face, int button,
        RgbaColor glyph, bool maximised)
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

    private static void DrawFrameOutline(IControlDrawingContext drawing, double x, double y, double outlineWidth,
        double outlineHeight, RgbaColor colour, double stroke)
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
