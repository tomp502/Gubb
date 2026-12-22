using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Drawing;

internal static class DrawingStyleCapture
{
    internal static void RejectUnsupportedGradient(UiElement element, string role)
    {
        if (!element.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) ||
            image.Value is null) return;
        string source = image.Source.Selector is { Length: > 0 } selector
            ? $"winning selector '{selector}'" : $"winning origin '{image.Source.Origin}'";
        throw new NotSupportedException($"CSS background-image is unsupported for a {role} ({source}).");
    }

    internal static CapturedBoxDecoration? CaptureBoxDecoration(UiElement element, bool suppressThemeFace = false,
        BlockLayoutResult? layoutSnapshot = null, LogicalBounds? borderBounds = null)
    {
        RgbaColor? background = GetEffective(element, StyleProperties.BackgroundColor);
        bool hasBackgroundImage = element.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssVerticalGradient?> image);
        CssVerticalGradient? backgroundImage = hasBackgroundImage
            ? image.Value : StyleProperties.BackgroundImage.InitialValue;
        if (hasBackgroundImage &&
            image.Source.Origin == StyleOrigin.Theme &&
            ((element.HasGeneratedTabChromeArtwork &&
              element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> tabAppearance) &&
              tabAppearance.Value == ControlAppearance.None &&
              tabAppearance.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition) ||
             (suppressThemeFace && ShouldSuppressCompiledButtonThemeImage(element))))
        {
            backgroundImage = null;
        }
        RgbColor foreground = GetEffective(element, StyleProperties.Color);
        CapturedBorderEdge left = CaptureEdge(element, foreground, LayoutProperties.BorderLeftWidth,
            LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftColor);
        CapturedBorderEdge right = CaptureEdge(element, foreground, LayoutProperties.BorderRightWidth,
            LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
        CapturedBorderEdge top = CaptureEdge(element, foreground, LayoutProperties.BorderTopWidth,
            LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopColor);
        CapturedBorderEdge bottom = CaptureEdge(element, foreground, LayoutProperties.BorderBottomWidth,
            LayoutProperties.BorderBottomStyle, LayoutProperties.BorderBottomColor);
        InsetBoxShadow? shadow = GetEffective(element, StyleProperties.BoxShadow);
        bool hasBorder = left.Width > 0 || right.Width > 0 || top.Width > 0 || bottom.Width > 0;
        if (element is not Button && background is null && backgroundImage is null && !hasBorder && shadow is not { Spread: > 0 })
            return null;
        CapturedBoxDecoration decoration = new CapturedBoxDecoration(background, left, right, top, bottom,
            GetEffective(element, StyleProperties.BorderRadius), shadow, backgroundImage);
        if (element.Parent is UiElement parent)
            decoration = parent.AdjustChildBoxDecoration(element, decoration, layoutSnapshot, borderBounds);
        hasBorder = decoration.Left.Width > 0 || decoration.Right.Width > 0 ||
            decoration.Top.Width > 0 || decoration.Bottom.Width > 0;
        return decoration.Background is null && decoration.BackgroundImage is null && !hasBorder && decoration.Shadow is not { Spread: > 0 }
            ? null : decoration;

    }

    internal static DrawingSurfaceCapture CaptureDrawingSurface(UiElement element, in LayoutBox layoutBox)
    {
        double radius = GetEffective(element, StyleProperties.BorderRadius);
        if (radius <= 0) return new DrawingSurfaceCapture(null, null);

        LogicalBounds borderBounds = layoutBox.BorderBox;
        LogicalBounds paddingBounds = layoutBox.PaddingBox;
        LogicalBounds contentBounds = layoutBox.ContentBox;
        RoundedBoxContour border = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(0, 0, borderBounds.Width, borderBounds.Height), radius);
        RoundedBoxContour contentClip = border.Inset(
            paddingBounds.X - borderBounds.X, paddingBounds.Y - borderBounds.Y,
            Math.Max(0, borderBounds.Right - paddingBounds.Right),
            Math.Max(0, borderBounds.Bottom - paddingBounds.Bottom));
        RoundedBoxContour contentContour = border.Inset(
            contentBounds.X - borderBounds.X, contentBounds.Y - borderBounds.Y,
            Math.Max(0, borderBounds.Right - contentBounds.Right),
            Math.Max(0, borderBounds.Bottom - contentBounds.Bottom));
        contentContour = contentContour.Translate(-(contentBounds.X - borderBounds.X),
            -(contentBounds.Y - borderBounds.Y));
        return new DrawingSurfaceCapture(contentClip, contentContour);
    }

    internal static RoundedBoxContour? CaptureEditorDragClip(UiElement element, LogicalBounds borderBounds)
    {
        double radius = GetEffective(element, StyleProperties.BorderRadius);
        if (radius <= 0) return null;
        RgbColor foreground = GetEffective(element, StyleProperties.Color);
        CapturedBorderEdge left = CaptureEdge(element, foreground, LayoutProperties.BorderLeftWidth,
            LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftColor);
        CapturedBorderEdge right = CaptureEdge(element, foreground, LayoutProperties.BorderRightWidth,
            LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
        CapturedBorderEdge top = CaptureEdge(element, foreground, LayoutProperties.BorderTopWidth,
            LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopColor);
        CapturedBorderEdge bottom = CaptureEdge(element, foreground, LayoutProperties.BorderBottomWidth,
            LayoutProperties.BorderBottomStyle, LayoutProperties.BorderBottomColor);
        return RoundedBoxContour.FromUniformRadius(
                new LogicalBounds(0, 0, borderBounds.Width, borderBounds.Height), radius)
            .Inset(left.Width, top.Width, right.Width, bottom.Width);
    }

    internal static RoundedBoxContour? CaptureEditorTextClip(RoundedBoxContour? contentContour,
        double privateFrameWidth) => contentContour is { } contour
            ? contour.Inset(privateFrameWidth, privateFrameWidth, privateFrameWidth, privateFrameWidth)
            : null;

    internal static CapturedBorderEdge CaptureEdge(UiElement element, RgbColor foreground,
        StyleProperty<LayoutLength> widthProperty, StyleProperty<LayoutBorderStyle> styleProperty,
        StyleProperty<RgbColor?> colourProperty)
    {
        if (GetEffective(element, styleProperty) != LayoutBorderStyle.Solid)
            return new CapturedBorderEdge(0, null);
        LayoutLength width = GetEffective(element, widthProperty);
        if (width.Kind != LayoutLengthKind.Pixels)
            throw new InvalidOperationException($"Resolved '{widthProperty.Name}' must be an explicit pixel width for a solid border.");
        RgbColor colour = GetEffective(element, colourProperty) ?? foreground;
        return new CapturedBorderEdge(width.Value, colour);
    }

    internal static CapturedBoxDecoration? CaptureRangeThumbImage(UiElement element,
        StyleProperty<CssVerticalGradient?> property)
    {
        if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<CssVerticalGradient?> effective) ||
            effective.Value is not { } image ||
            effective.Source.Origin == StyleOrigin.Theme && SuppressSuppliedRangeDecoration(element))
            return null;
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: image);
    }

    private static bool SuppressSuppliedRangeDecoration(UiElement element) =>
        IsAuthored(element, StyleProperties.Appearance) &&
        element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
        appearance.Value == ControlAppearance.None;

    internal static (RgbColor? Top, RgbColor? Bottom) CaptureCompiledSliderTrackEdges(UiElement element)
    {
        bool suppressThemeEdges = SuppressSuppliedRangeDecoration(element);
        return (CaptureEdge(StyleProperties.SliderTrackTopEdgeColor), CaptureEdge(StyleProperties.SliderTrackBottomEdgeColor));

        RgbColor? CaptureEdge(StyleProperty<RgbColor> property)
        {
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<RgbColor> edge)) return null;
            if (IsAuthored(element, property)) return edge.Value;
            return !suppressThemeEdges && edge.Source.Origin == StyleOrigin.Theme ? edge.Value : null;
        }
    }

    internal static bool IsAuthored<T>(UiElement element, StyleProperty<T> property)
    {
        if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective)) return false;
        StyleSource source = effective.Source;
        UiElement? owner = source.InheritedFrom;
        while (source.Origin == StyleOrigin.Inherited && owner is not null)
        {
            if (!owner.TryGetEffectiveStyle(property, out EffectiveStyle<T> inherited)) return false;
            source = inherited.Source;
            owner = source.InheritedFrom;
        }
        return source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition;
    }

    internal static bool HasAuthoredBorder(UiElement element) =>
        IsAuthored(element, LayoutProperties.BorderLeftWidth) || IsAuthored(element, LayoutProperties.BorderRightWidth) ||
        IsAuthored(element, LayoutProperties.BorderTopWidth) || IsAuthored(element, LayoutProperties.BorderBottomWidth) ||
        IsAuthored(element, LayoutProperties.BorderLeftStyle) || IsAuthored(element, LayoutProperties.BorderRightStyle) ||
        IsAuthored(element, LayoutProperties.BorderTopStyle) || IsAuthored(element, LayoutProperties.BorderBottomStyle) ||
        IsAuthored(element, LayoutProperties.BorderLeftColor) || IsAuthored(element, LayoutProperties.BorderRightColor) ||
        IsAuthored(element, LayoutProperties.BorderTopColor) || IsAuthored(element, LayoutProperties.BorderBottomColor);

    internal static ChoiceArtworkState? CaptureChoiceArtwork(UiElement element, bool explicitChoiceGeometry,
        bool radioMarkUsesFaceSlot = false, bool markImageUsesForeground = false)
    {
        RgbColor? face = element.TryGetEffectiveStyle(StyleProperties.ChoiceFaceColor, out EffectiveStyle<RgbColor?> faceStyle)
            ? faceStyle.Value : null;
        RgbColor? edge = element.TryGetEffectiveStyle(StyleProperties.ChoiceEdgeColor, out EffectiveStyle<RgbColor?> edgeStyle)
            ? edgeStyle.Value : null;
        RgbColor? farEdge = element.TryGetEffectiveStyle(StyleProperties.ChoiceFarEdgeColor, out EffectiveStyle<RgbColor?> farEdgeStyle)
            ? farEdgeStyle.Value : null;
        RgbColor? mark = element.TryGetEffectiveStyle(StyleProperties.ChoiceMarkColor, out EffectiveStyle<RgbColor?> markStyle)
            ? markStyle.Value : null;
        RgbColor? menuMark = element.TryGetEffectiveStyle(StyleProperties.MenuCheckColor, out EffectiveStyle<RgbColor?> menuStyle)
            ? menuStyle.Value : null;
        bool hasMarkImage = element.TryGetEffectiveStyle(StyleProperties.ChoiceMarkImage,
            out EffectiveStyle<IconImage?> markImageStyle) &&
            markImageStyle.Source.Origin != StyleOrigin.Initial;
        CapturedIcon? markImage = null;
        bool explicitForeground = IsAuthored(element, StyleProperties.Color);
        bool explicitBorder = HasAuthoredBorder(element);
        bool explicitRadius = IsAuthored(element, StyleProperties.BorderRadius);
        bool appearanceNone = element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None && IsAuthored(element, StyleProperties.Appearance);
        bool canDrawFace = !explicitBorder && !explicitRadius && !appearanceNone;
        bool markUsesFaceSlot = canDrawFace && edge.HasValue &&
            (radioMarkUsesFaceSlot ? face.HasValue : face.HasValue || mark.HasValue || menuMark.HasValue);
        if (hasMarkImage && markImageStyle.Value is { } sourceImage)
        {
            RgbColor tint = explicitForeground || markImageUsesForeground ? GetEffective(element, StyleProperties.Color) :
                markUsesFaceSlot && radioMarkUsesFaceSlot ? mark ?? edge ?? GetEffective(element, StyleProperties.Color) :
                markUsesFaceSlot ? menuMark ?? mark ?? GetEffective(element, StyleProperties.Color) : GetEffective(element, StyleProperties.Color);
            markImage = sourceImage.Capture(tint, markImageStyle.Source.Origin == StyleOrigin.Framework);
        }
        if (face is null && edge is null && farEdge is null && mark is null && menuMark is null && !hasMarkImage) return null;

        bool explicitBackground = HasPresentedBackground(element);
        return new ChoiceArtworkState(face, edge, farEdge, mark, menuMark,
            explicitChoiceGeometry, markUsesFaceSlot,
            explicitBackground, explicitForeground, explicitBorder, explicitRadius, appearanceNone, markImage, hasMarkImage);
    }

    internal static bool UsesCompiledButtonFace(UiElement element) =>
        element.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> face) && face.Value;

    private static bool ShouldSuppressCompiledButtonThemeImage(UiElement element)
    {
        if (HasPresentedBackground(element))
            return true;
        return element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None &&
            IsDirectlyPresented(appearance.Source.Origin);
    }

    private static bool HasPresentedBackground(UiElement element)
    {
        if (element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> presented) &&
            IsDirectlyPresented(presented.Source.Origin)) return true;
        return element.TryGetUnanimatedStyleBoxed(StyleProperties.BackgroundColor, out IEffectiveStyle stored) &&
            stored is EffectiveStyle<RgbaColor?> background && background.AuthoredColourReset;
    }

    internal static bool HasAuthoredColourReset(UiElement element, IStyleProperty property) =>
        element.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle stored) && stored switch
        {
            EffectiveStyle<RgbaColor?> background => background.AuthoredColourReset,
            EffectiveStyle<RgbColor?> nullableColour => nullableColour.AuthoredColourReset,
            EffectiveStyle<RgbColor> colour => colour.AuthoredColourReset,
            _ => false
        };

    private static bool IsDirectlyPresented(StyleOrigin origin) =>
        origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition;

    internal static T GetEffective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;
}
