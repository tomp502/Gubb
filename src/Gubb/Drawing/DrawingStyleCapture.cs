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

    internal static CapturedBoxDecoration? CaptureBoxDecoration(UiElement element, bool suppressThemeFace = false)
    {
        RgbaColor? background = GetEffective(element, StyleProperties.BackgroundColor);
        CssVerticalGradient? backgroundImage = GetEffective(element, StyleProperties.BackgroundImage);
        if (element.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) &&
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
        double radius = GetEffective(element, StyleProperties.BorderRadius);
        bool selectedHeader = false, selectedCloseButton = false, selectedHasCloseButton = false;
        if (element is Button header && TabView.TryGetOwnedHeaderIndex(header, out TabView headerOwner, out int headerIndex))
        {
            selectedHeader = headerOwner.SelectedIndex == headerIndex;
            selectedHasCloseButton = headerOwner.HasVisibleCloseButtonForPage(headerIndex);
        }
        else if (element is Button closeButton && TabView.TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out int closeIndex))
        {
            selectedCloseButton = closeOwner.SelectedIndex == closeIndex;
            if (selectedCloseButton && !closeButton.IsHovered && !closeButton.IsActive && !closeButton.IsFocused &&
                closeOwner.TryGetSelectedHeaderParts(out _, out Button? focusedHeader, out Button? selectedClose) &&
                focusedHeader is { IsFocused: true } && ReferenceEquals(selectedClose, closeButton))
            {
                RgbColor headerForeground = GetEffective(focusedHeader, StyleProperties.Color);
                CapturedBorderEdge headerTop = CaptureEdge(focusedHeader, headerForeground,
                    LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopColor);
                CapturedBorderEdge headerRight = CaptureEdge(focusedHeader, headerForeground,
                    LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
                if (!IsAuthored(closeButton, LayoutProperties.BorderTopColor))
                    top = top with { Width = Math.Max(top.Width, headerTop.Width), Colour = headerTop.Colour };
                if (!IsAuthored(closeButton, LayoutProperties.BorderRightColor))
                    right = right with { Width = Math.Max(right.Width, headerRight.Width), Colour = headerRight.Colour };
            }
        }

        if (selectedHeader)
        {
            bottom = bottom with { Width = 0, Colour = null };
            if (selectedHasCloseButton) right = right with { Width = 0, Colour = null };
        }
        else if (selectedCloseButton)
        {
            bottom = bottom with { Width = 0, Colour = null };
            left = left with { Width = 0, Colour = null };
        }

        if (TabView.TryGetOwnedPageWrapper(element, out _) &&
            (!element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> pageRadius) ||
             pageRadius.Source.Origin == StyleOrigin.Initial))
            radius = FrameworkStyleDefaults.TabChromeBorderRadius.Value.Value;
        GradientPainter.RoundedCorners roundedCorners = GradientPainter.RoundedCorners.All;
        if (radius > 0 && element is Button tabButton)
        {
            if (TabView.TryGetOwnedHeaderIndex(tabButton, out TabView owner, out int pageIndex))
                roundedCorners = owner.HasVisibleCloseButtonForPage(pageIndex)
                    ? GradientPainter.RoundedCorners.TopLeft
                    : GradientPainter.RoundedCorners.TopLeft | GradientPainter.RoundedCorners.TopRight;
            else if (TabView.TryGetCloseButtonOwner(tabButton, out _, out _))
                roundedCorners = GradientPainter.RoundedCorners.TopRight;
        }
        bool tabHeaderContour = element is Button tabContourButton &&
            (TabView.TryGetOwnedHeaderIndex(tabContourButton, out _, out _) ||
             TabView.TryGetCloseButtonOwner(tabContourButton, out _, out _));
        InsetBoxShadow? shadow = GetEffective(element, StyleProperties.BoxShadow);
        bool hasBorder = left.Width > 0 || right.Width > 0 || top.Width > 0 || bottom.Width > 0;
        if (background is null && backgroundImage is null && !hasBorder && shadow is not { Spread: > 0 })
            return null;
        return new CapturedBoxDecoration(background, left, right, top, bottom, radius, shadow, backgroundImage,
            roundedCorners, TabHeaderContour: tabHeaderContour);

    }

    internal static DrawingSurfaceCapture CaptureDrawingSurface(UiElement element,
        LogicalBounds borderBounds, LogicalBounds contentBounds) => new(CaptureBoxDecoration(element),
            CaptureEditorContentClip(element, borderBounds), CaptureEditorContentContour(element, borderBounds, contentBounds));

    internal static RoundedBoxContour? CaptureEditorContentClip(UiElement element, LogicalBounds borderBounds)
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
        return RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, borderBounds.Width, borderBounds.Height), radius)
            .Inset(left.Width, top.Width, right.Width, bottom.Width);
    }

    internal static RoundedBoxContour? CaptureEditorContentContour(UiElement element,
        LogicalBounds borderBounds, LogicalBounds contentBounds)
    {
        double radius = GetEffective(element, StyleProperties.BorderRadius);
        if (radius <= 0) return null;
        RoundedBoxContour border = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(0, 0, borderBounds.Width, borderBounds.Height), radius);
        RoundedBoxContour content = border.Inset(contentBounds.X, contentBounds.Y,
            borderBounds.Width - contentBounds.Right, borderBounds.Height - contentBounds.Bottom);
        return content.Translate(-contentBounds.X, -contentBounds.Y);
    }

    internal static RoundedBoxContour? CaptureEditorTextClip(RoundedBoxContour? contentContour,
        double privateFrameWidth) => contentContour is { } contour
            ? contour.Inset(privateFrameWidth, privateFrameWidth, privateFrameWidth, privateFrameWidth)
            : null;

    private static CapturedBorderEdge CaptureEdge(UiElement element, RgbColor foreground,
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

    internal static CapturedBoxDecoration? CaptureCompiledRangeFace(UiElement element)
    {
        if (!element.TryGetEffectiveStyle(StyleProperties.CompiledRangeFace, out EffectiveStyle<bool> face) || !face.Value)
            return null;
        CssVerticalGradient? image = null;
        if (element.TryGetEffectiveStyle(StyleProperties.RangeThumbImage, out EffectiveStyle<CssVerticalGradient?> effective))
        {
            bool themed = effective.Source.Origin == StyleOrigin.Theme;
            bool suppress = themed && SuppressSuppliedRangeDecoration(element);
            if (!suppress) image = effective.Value;
        }
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: image);
    }

    internal static CapturedBoxDecoration? CaptureTextEditorScrollBarFace(UiElement element)
    {
        if (!element.TryGetEffectiveStyle(StyleProperties.TextEditorScrollBarFace, out EffectiveStyle<bool> role) || !role.Value)
            return null;
        CssVerticalGradient? image = null;
        if (element.TryGetEffectiveStyle(StyleProperties.TextEditorScrollBarThumbImage, out EffectiveStyle<CssVerticalGradient?> effective))
        {
            bool themed = effective.Source.Origin == StyleOrigin.Theme;
            bool suppress = themed && SuppressSuppliedRangeDecoration(element);
            if (!suppress) image = effective.Value;
        }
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
        bool radioMarkUsesFaceSlot = false)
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
        bool canDrawFace = !HasAuthoredBorder(element) && !IsAuthored(element, StyleProperties.BorderRadius) &&
            !(element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> faceAppearance) &&
              faceAppearance.Value == ControlAppearance.None && IsAuthored(element, StyleProperties.Appearance));
        bool markUsesFaceSlot = canDrawFace && edge.HasValue &&
            (radioMarkUsesFaceSlot ? face.HasValue : face.HasValue || mark.HasValue || menuMark.HasValue);
        if (hasMarkImage && markImageStyle.Value is { } sourceImage)
        {
            RgbColor tint = explicitForeground ? GetEffective(element, StyleProperties.Color) :
                markUsesFaceSlot && radioMarkUsesFaceSlot ? mark ?? edge ?? GetEffective(element, StyleProperties.Color) :
                markUsesFaceSlot ? menuMark ?? mark ?? GetEffective(element, StyleProperties.Color) : GetEffective(element, StyleProperties.Color);
            markImage = sourceImage.Capture(tint, markImageStyle.Source.Origin == StyleOrigin.Framework);
        }
        if (face is null && edge is null && farEdge is null && mark is null && menuMark is null && !hasMarkImage) return null;

        bool explicitBorder = HasAuthoredBorder(element);
        bool appearanceNone = element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None && IsAuthored(element, StyleProperties.Appearance);
        return new ChoiceArtworkState(face, edge, farEdge, mark, menuMark,
            explicitChoiceGeometry, markUsesFaceSlot,
            IsAuthored(element, StyleProperties.BackgroundColor), explicitForeground, explicitBorder,
            IsAuthored(element, StyleProperties.BorderRadius), appearanceNone, markImage, hasMarkImage);
    }

    internal static bool UsesCompiledButtonFace(UiElement element) =>
        element.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> face) && face.Value;

    private static bool ShouldSuppressCompiledButtonThemeImage(UiElement element)
    {
        if (element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) &&
            background.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition)
            return true;
        return element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None &&
            appearance.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition;
    }

    private static T GetEffective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;
}
