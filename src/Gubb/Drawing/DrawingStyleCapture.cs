using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Drawing;

internal static class DrawingStyleCapture
{
    internal static void RejectUnsupportedGradient(UiElement element, string role)
    {
        if (!element.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) ||
            image.Value is null) return;
        string source = image.Source.Selector is { Length: > 0 } selector
            ? $"winning selector '{selector}'" : $"winning origin '{image.Source.Origin}'";
        throw new NotSupportedException($"CSS background-image is unsupported for a {role} ({source}).");
    }

    internal static CapturedBoxDecoration? CaptureBoxDecoration(UiElement element, bool suppressThemeFace = false)
    {
        RgbaColor? background = GetEffective(element, StyleProperties.BackgroundColor);
        CssVerticalGradient? backgroundImage = GetEffective(element, StyleProperties.BackgroundImage);
        if (element.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) &&
            image.Source.Origin == StyleOrigin.Theme &&
            ((IsGeneratedTabChromeButton(element) &&
              element.TryGetEffective(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> tabAppearance) &&
              tabAppearance.Value == ControlAppearance.None &&
              tabAppearance.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition) ||
             (suppressThemeFace && ShouldSuppressCompiledButtonThemeImage(element))))
        {
            backgroundImage = null;
        }
        RgbColor foreground = GetEffective(element, StyleProperties.Color);
        CapturedBorderEdge left = CaptureEdge(LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftStyle,
            LayoutProperties.BorderLeftColor);
        CapturedBorderEdge right = CaptureEdge(LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle,
            LayoutProperties.BorderRightColor);
        CapturedBorderEdge top = CaptureEdge(LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopStyle,
            LayoutProperties.BorderTopColor);
        CapturedBorderEdge bottom = CaptureEdge(LayoutProperties.BorderBottomWidth, LayoutProperties.BorderBottomStyle,
            LayoutProperties.BorderBottomColor);
        double radius = GetEffective(element, StyleProperties.BorderRadius);
        InsetBoxShadow? shadow = GetEffective(element, StyleProperties.BoxShadow);
        if (radius > 0 && shadow is { Spread: > 0 })
            throw new NotSupportedException("A non-zero inset box-shadow with a positive border-radius is unsupported.");
        bool hasBorder = left.Width > 0 || right.Width > 0 || top.Width > 0 || bottom.Width > 0;
        if (radius > 0 && hasBorder && (left != right || left != top || left.Width != bottom.Width))
            throw new NotSupportedException("A positive border-radius requires equal solid border widths, matching top and side colours, or no border; the bottom colour may differ.");
        if (background is null && backgroundImage is null && !hasBorder && shadow is not { Spread: > 0 })
            return null;
        return new CapturedBoxDecoration(background, left, right, top, bottom, radius, shadow, backgroundImage);

        CapturedBorderEdge CaptureEdge(StyleProperty<LayoutLength> widthProperty,
            StyleProperty<LayoutBorderStyle> styleProperty, StyleProperty<RgbColor?> colourProperty)
        {
            if (GetEffective(element, styleProperty) != LayoutBorderStyle.Solid)
                return new CapturedBorderEdge(0, null);
            LayoutLength width = GetEffective(element, widthProperty);
            if (width.Kind != LayoutLengthKind.Pixels)
                throw new InvalidOperationException($"Resolved '{widthProperty.Name}' must be an explicit pixel width for a solid border.");
            RgbColor colour = GetEffective(element, colourProperty) ?? foreground;
            return new CapturedBorderEdge(width.Value, colour);
        }
    }

    internal static bool IsCompiledRangeFace(UiElement element) => element is Slider or ScrollBar &&
        element.TryGetEffective(StyleProperties.CompiledRangeFace, out EffectiveStyle<bool> face) && face.Value;

    internal static CapturedBoxDecoration? CaptureCompiledRangeFace(UiElement element)
    {
        if (!IsCompiledRangeFace(element)) return null;
        CssVerticalGradient? image = null;
        if (element.TryGetEffective(StyleProperties.RangeThumbImage, out EffectiveStyle<CssVerticalGradient?> effective))
        {
            bool themed = effective.Source.Origin == StyleOrigin.Theme;
            bool suppress = themed && SuppressCompiledThemeThumb(element);
            if (!suppress) image = effective.Value;
        }
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: image);
    }

    internal static CapturedBoxDecoration? CaptureTextEditorScrollBarFace(UiElement element)
    {
        if (!element.TryGetEffective(StyleProperties.TextEditorScrollBarFace, out EffectiveStyle<bool> role) || !role.Value)
            return null;
        CssVerticalGradient? image = null;
        if (element.TryGetEffective(StyleProperties.TextEditorScrollBarThumbImage, out EffectiveStyle<CssVerticalGradient?> effective))
        {
            bool themed = effective.Source.Origin == StyleOrigin.Theme;
            bool suppress = themed && SuppressCompiledThemeThumb(element);
            if (!suppress) image = effective.Value;
        }
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: image);
    }

    private static bool SuppressCompiledThemeThumb(UiElement element) =>
        (IsAuthored(element, StyleProperties.Appearance) &&
            element.TryGetEffective(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None) ||
        IsAuthored(element, StyleProperties.Color) || IsAuthored(element, StyleProperties.BorderRadius) ||
        HasAuthoredBorder(element);

    internal static (RgbColor? Top, RgbColor? Bottom) CaptureCompiledSliderTrackEdges(UiElement element,
        CapturedBoxDecoration? compiledFace)
    {
        if (element is not Slider || compiledFace?.BackgroundImage is null ||
            !IsThemeStyle(element, StyleProperties.SliderTrackColor) || IsAuthored(element, StyleProperties.SliderTrackColor))
            return (null, null);
        RgbColor? top = element.TryGetEffective(StyleProperties.SliderTrackTopEdgeColor, out EffectiveStyle<RgbColor> topStyle) &&
            topStyle.Source.Origin == StyleOrigin.Theme ? topStyle.Value : null;
        RgbColor? bottom = element.TryGetEffective(StyleProperties.SliderTrackBottomEdgeColor, out EffectiveStyle<RgbColor> bottomStyle) &&
            bottomStyle.Source.Origin == StyleOrigin.Theme ? bottomStyle.Value : null;
        return (top, bottom);
    }

    internal static bool IsAuthored<T>(UiElement element, StyleProperty<T> property)
    {
        if (!element.TryGetEffective(property, out EffectiveStyle<T> effective)) return false;
        StyleSource source = effective.Source;
        UiElement? owner = source.InheritedFrom;
        while (source.Origin == StyleOrigin.Inherited && owner is not null)
        {
            if (!owner.TryGetEffective(property, out EffectiveStyle<T> inherited)) return false;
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

    private static bool IsThemeStyle<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffective(property, out EffectiveStyle<T> effective) && effective.Source.Origin == StyleOrigin.Theme;

    internal static ChoiceArtworkState? CaptureChoiceArtwork(UiElement element)
    {
        if (element is not (CheckBox or RadioButton or Button { CheckState: not null }) &&
            element is not ListViewRow { Owner.CheckBoxes: true }) return null;
        RgbColor? face = element.TryGetEffective(StyleProperties.ChoiceFaceColor, out EffectiveStyle<RgbColor?> faceStyle)
            ? faceStyle.Value : null;
        RgbColor? edge = element.TryGetEffective(StyleProperties.ChoiceEdgeColor, out EffectiveStyle<RgbColor?> edgeStyle)
            ? edgeStyle.Value : null;
        RgbColor? farEdge = element.TryGetEffective(StyleProperties.ChoiceFarEdgeColor, out EffectiveStyle<RgbColor?> farEdgeStyle)
            ? farEdgeStyle.Value : null;
        RgbColor? mark = element.TryGetEffective(StyleProperties.ChoiceMarkColor, out EffectiveStyle<RgbColor?> markStyle)
            ? markStyle.Value : null;
        RgbColor? menuMark = element.TryGetEffective(StyleProperties.MenuCheckColor, out EffectiveStyle<RgbColor?> menuStyle)
            ? menuStyle.Value : null;
        if (face is null && edge is null && farEdge is null && mark is null && menuMark is null) return null;

        bool explicitBorder = HasAuthoredBorder(element);
        bool appearanceNone = element.TryGetEffective(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None && IsAuthored(element, StyleProperties.Appearance);
        return new ChoiceArtworkState(face, edge, farEdge, mark, menuMark,
            element is CheckBox or RadioButton,
            IsAuthored(element, StyleProperties.BackgroundColor), IsAuthored(element, StyleProperties.Color), explicitBorder,
            IsAuthored(element, StyleProperties.BorderRadius), appearanceNone);
    }

    private static bool IsGeneratedTabChromeButton(UiElement element) => element is Button &&
        ((element.Parent?.HasClass("gubb-tab-header-row") == true &&
          (element.HasClass("tab-header") || element.HasClass("tab-close-button"))) ||
         (element.Parent?.HasClass("gubb-tab-header-strip") == true && element.HasClass("gubb-tab-overflow-button")));

    internal static bool UsesCompiledButtonFace(UiElement element) =>
        element.TryGetEffective(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> face) && face.Value;

    private static bool ShouldSuppressCompiledButtonThemeImage(UiElement element)
    {
        if (element.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) &&
            background.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition)
            return true;
        return element.TryGetEffective(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None &&
            appearance.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition;
    }

    private static T GetEffective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffective(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;
}
