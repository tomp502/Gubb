using Gubb.Compilation;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using Gubb.Layout;

namespace Gubb.Hosting;

internal sealed class FrameThemeSampler : IDisposable
{
    private readonly record struct SampleInputs(UiNativeTargetKind Host, bool Active, int Hovered, int Pressed,
        double ContentWidth, double ContentHeight, CaptionLayout? CaptionLayout);
    private sealed record CachedSample(SampleInputs Inputs, StyleSheet[] Themes, FrameThemePalette Palette);

    private static readonly StyleSheet Win32Fallback = LoadFallback("Gubb.Hosting.FrameFallback.Win32.gubb");
    private static readonly StyleSheet WaylandFallback = LoadFallback("Gubb.Hosting.FrameFallback.Wayland.gubb");

    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private readonly UiRoot _root = new();
    private readonly UiElement _titleBand = new();
    private readonly UiElement _title = new();
    private readonly UiElement[] _buttons = [new(), new(), new()];
    private readonly StyleResolver _resolver = new();
    private CachedSample? _cachedSample;
    private FrameCaptionLayoutResolver? _captionLayoutResolver;
    private bool _disposed;

    internal FrameThemeSampler()
    {
        _root.AddClass("gubb-frame");
        _title.AddClass("gubb-frame-title"); _root.Add(_title);
        _titleBand.AddClass("gubb-frame-title-band"); _root.Add(_titleBand);
        for (int i = 0; i < _buttons.Length; i++)
        {
            _buttons[i].AddClass("gubb-frame-button");
            if (i == 0) _buttons[i].AddClass("gubb-frame-minimise");
            else if (i == 1) _buttons[i].AddClass("gubb-frame-maximise");
            else _buttons[i].AddClass("gubb-frame-close");
            _root.Add(_buttons[i]);
        }
    }

    internal FrameThemePalette Sample(IReadOnlyList<StyleSheet> themes, UiNativeTargetKind host, bool active, int hovered, int pressed,
        double contentWidth, double contentHeight, CaptionLayout? captionLayout = null)
    {
        VerifyOwnerThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(themes);
        CaptionLayout resolvedCaptionLayout;
        if (captionLayout is { } explicitCaptionLayout)
            resolvedCaptionLayout = explicitCaptionLayout;
        else
        {
            _captionLayoutResolver ??= new FrameCaptionLayoutResolver();
            resolvedCaptionLayout = _captionLayoutResolver.Resolve(themes);
        }
        var inputs = new SampleInputs(host, active, hovered, pressed, contentWidth, contentHeight, resolvedCaptionLayout);
        CachedSample? installed = _cachedSample is { } cached && cached.Inputs.Host == host && SameThemes(themes, cached.Themes)
            ? cached : null;
        if (installed is not null && installed.Inputs == inputs) return installed.Palette;

        // A miss can replace the sampler root's sheets, including with custom declarations.
        _cachedSample = null;
        bool allSupplied = true;
        FrameThemeTreatment treatment = installed?.Palette.Treatment ?? ResolveTreatment(SuppliedThemes.ResolveIdentity(themes, out allSupplied));
        _root.SetClasses(active ? ["gubb-frame"] : ["gubb-frame", "gubb-frame-inactive"]);
        for (int i = 0; i < _buttons.Length; i++)
        {
            int number = i + 1;
            _buttons[i].SetState(hovered: number == hovered && (host == UiNativeTargetKind.Wayland || pressed == 0 || pressed == hovered),
                active: number == pressed && number == hovered);
        }
        if (installed is null)
        {
            StyleSheet fallback = host == UiNativeTargetKind.Win32 ? Win32Fallback : WaylandFallback;
            _root.SetThemeStyleSheets([fallback, .. themes]);
        }
        _resolver.Update(_root, contentWidth, contentHeight);
        FrameThemePartPalette surfacePart = ReadPart(_root);
        FrameThemePartPalette captionBand = ReadPart(_titleBand);
        RejectUnsupportedGradient(_root, surfacePart, "frame surface");
        RejectUnsupportedGradient(_title, ReadPart(_title), "frame title text");
        RejectUnsupportedGradient(_titleBand, captionBand, "caption band", resolvedCaptionLayout == CaptionLayout.Grouped);
        for (int i = 0; i < 2; i++)
        {
            if (_buttons[i].TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) &&
                image.Value is not null && resolvedCaptionLayout != CaptionLayout.Grouped && !HasFrameArtwork(_buttons[i]))
                throw UnsupportedGradient(_buttons[i], "non-Close frame button");
            if (_buttons[i].TryGetEffective(StyleProperties.CaptionCloseArtwork, out EffectiveStyle<string?> artwork) &&
                artwork.Source.Origin != StyleOrigin.Initial)
                throw new NotSupportedException("Caption close artwork profiles are supported only on the semantic Close button.");
        }
        var palette = new FrameThemePalette(_resolver.GetEffective(_root, StyleProperties.BackgroundColor),
            _resolver.GetEffective(_title, StyleProperties.Color), ReadButton(_buttons[0]), ReadButton(_buttons[1]), ReadButton(_buttons[2]),
            treatment, ReadBorder(_root), surfacePart, captionBand, resolvedCaptionLayout);
        if (allSupplied) _cachedSample = new(inputs, installed?.Themes ?? themes.ToArray(), palette);
        return palette;
    }

    private static bool SameThemes(IReadOnlyList<StyleSheet> themes, StyleSheet[] cached)
    {
        if (themes.Count != cached.Length) return false;
        for (int i = 0; i < cached.Length; i++)
            if (!ReferenceEquals(themes[i], cached[i])) return false;
        return true;
    }

    private static bool HasFrameArtwork(UiElement element) =>
        element.TryGetEffective(StyleProperties.CaptionFrameArtwork, out EffectiveStyle<string?> artwork) &&
        artwork.Source.Origin != StyleOrigin.Initial && artwork.Value == "xp-blue";

    private static void RejectUnsupportedGradient(UiElement element, FrameThemePartPalette part, string role,
        bool allowGrouped = false)
    {
        if (!element.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) ||
            image.Value is null || allowGrouped || part.ArtworkWinner && part.Artwork == "xp-blue") return;
        throw UnsupportedGradient(element, role);
    }

    private static NotSupportedException UnsupportedGradient(UiElement element, string role)
    {
        element.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image);
        string source = image.Source.Selector is { Length: > 0 } selector
            ? $"winning selector '{selector}'" : $"winning origin '{image.Source.Origin}'";
        return new NotSupportedException($"CSS background-image is unsupported for the {role} ({source}) unless -gubb-caption-frame-artwork: xp-blue is compiled for that part.");
    }

    internal static FrameThemeTreatment ResolveTreatment(IReadOnlyList<StyleSheet> themes) =>
        ResolveTreatment(SuppliedThemes.ResolveIdentity(themes));

    private static FrameThemeTreatment ResolveTreatment(SuppliedThemeKind kind) =>
        kind switch
        {
            SuppliedThemeKind.WindowsXpBlue => FrameThemeTreatment.WindowsXpBlue,
            SuppliedThemeKind.Windows7 => FrameThemeTreatment.Windows7,
            _ => FrameThemeTreatment.Generic
        };

    public void Dispose()
    {
        VerifyOwnerThread();
        if (_disposed) return;
        _root.Dispose();
        _captionLayoutResolver?.Dispose();
        _disposed = true;
    }
    private void VerifyOwnerThread()
    {
        if (_ownerThreadId != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The frame theme sampler can only be used from its creating thread.");
    }
    private static FrameThemeButtonPalette ReadButton(UiElement button)
    {
        bool close = button.HasClass("gubb-frame-close");
        bool hasFill = button.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fillStyle);
        bool fillWinner = hasFill &&
            fillStyle.Source.Origin != StyleOrigin.Initial;
        EffectiveStyle<CssVerticalGradient?> imageStyle = default;
        bool hasImage = button.TryGetEffective(StyleProperties.BackgroundImage, out imageStyle);
        bool imageWinner = hasImage && imageStyle.Source.Origin != StyleOrigin.Initial;
        EffectiveStyle<string?> artworkStyle = default;
        bool hasArtwork = close && button.TryGetEffective(StyleProperties.CaptionCloseArtwork, out artworkStyle);
        bool artworkWinner = hasArtwork && artworkStyle.Source.Origin != StyleOrigin.Initial;
        double radius = button.TryGetEffective(StyleProperties.BorderRadius, out EffectiveStyle<double> radiusStyle) ? radiusStyle.Value : 0;
        bool hasFrameArtwork = button.TryGetEffective(StyleProperties.CaptionFrameArtwork, out EffectiveStyle<string?> frameArtworkStyle);
        bool frameArtworkWinner = hasFrameArtwork && frameArtworkStyle.Source.Origin != StyleOrigin.Initial;
        double width = Pixels(button, LayoutProperties.Width);
        double height = Pixels(button, LayoutProperties.Height);
        double fontSize = button.TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> fontSizeStyle)
            ? fontSizeStyle.Value : StyleProperties.FontSize.InitialValue;
        FontWeight glyphWeight = button.TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weightStyle)
            ? weightStyle.Value : StyleProperties.FontWeight.InitialValue;
        return new(
            button.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> glyph) ? glyph.Value : StyleProperties.Color.InitialValue,
            hasFill ? fillStyle.Value : StyleProperties.BackgroundColor.InitialValue,
            imageWinner ? imageStyle.Value : null, fillWinner, imageWinner,
            artworkWinner ? artworkStyle.Value : null, artworkWinner, radius,
            ReadBorder(button), frameArtworkWinner ? frameArtworkStyle.Value : null, frameArtworkWinner,
            width, height, fontSize, glyphWeight);
    }

    private static double Pixels(UiElement element, StyleProperty<LayoutLength> property) =>
        element.TryGetEffective(property, out EffectiveStyle<LayoutLength> value) && value.Value.Kind == LayoutLengthKind.Pixels
            ? value.Value.Value : 0;

    private static double Pixels(UiElement element, StyleProperty<double> property) =>
        element.TryGetEffective(property, out EffectiveStyle<double> value) ? value.Value : 0;

    private static FrameThemePartPalette ReadPart(UiElement element)
    {
        bool hasArtwork = element.TryGetEffective(StyleProperties.CaptionFrameArtwork, out EffectiveStyle<string?> artwork);
        bool artworkWinner = hasArtwork && artwork.Source.Origin != StyleOrigin.Initial;
        bool hasFill = element.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill);
        bool fillWinner = hasFill && fill.Source.Origin != StyleOrigin.Initial;
        bool hasImage = element.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image);
        bool imageWinner = hasImage && image.Source.Origin != StyleOrigin.Initial;
        return new(artworkWinner ? artwork.Value : null, artworkWinner,
            hasFill ? fill.Value : StyleProperties.BackgroundColor.InitialValue, fillWinner,
            imageWinner ? image.Value : null, imageWinner,
            element.TryGetEffective(StyleProperties.BorderRadius, out EffectiveStyle<double> radius) ? radius.Value : 0,
            ReadBorder(element), Pixels(element, LayoutProperties.PaddingTop), Pixels(element, LayoutProperties.PaddingBottom));
    }

    private static FrameThemeBorder? ReadBorder(UiElement element)
    {
        FrameThemeEdge? Read(StyleProperty<LayoutBorderStyle> styleProperty,
            StyleProperty<LayoutLength> widthProperty, StyleProperty<RgbColor?> colourProperty)
        {
            if (!element.TryGetEffective(styleProperty, out EffectiveStyle<LayoutBorderStyle> style) ||
                style.Value != LayoutBorderStyle.Solid ||
                !element.TryGetEffective(widthProperty, out EffectiveStyle<LayoutLength> width) ||
                width.Value.Kind != LayoutLengthKind.Pixels || width.Value.Value <= 0 ||
                !element.TryGetEffective(colourProperty, out EffectiveStyle<RgbColor?> colour) || colour.Value is not { } value)
                return null;
            return new(value, width.Value.Value);
        }

        FrameThemeBorder border = new(
            Read(LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopColor),
            Read(LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightColor),
            Read(LayoutProperties.BorderBottomStyle, LayoutProperties.BorderBottomWidth, LayoutProperties.BorderBottomColor),
            Read(LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftColor));
        return border.Top is null && border.Right is null && border.Bottom is null && border.Left is null ? null : border;
    }

    private static StyleSheet LoadFallback(string resourceName)
    {
        using Stream stream = typeof(FrameThemeSampler).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The frame fallback resource '{resourceName}' is missing.");
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }
}
