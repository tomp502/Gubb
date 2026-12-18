using Gubb.Compilation;
using Gubb.Assets;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using Gubb.Layout;

namespace Gubb.Hosting;

internal sealed class FrameThemeSampler : IDisposable
{
    private readonly record struct SampleInputs(UiNativeTargetKind Host, bool Active, bool Maximised, int Hovered, int Pressed,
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
        _title.AddClass("gubb-frame-title"); _root.AddChild(_title);
        _titleBand.AddClass("gubb-frame-title-band"); _root.AddChild(_titleBand);
        for (int i = 0; i < _buttons.Length; i++)
        {
            _buttons[i].AddClass("gubb-frame-button");
            if (i == 0) _buttons[i].AddClass("gubb-frame-minimise");
            else if (i == 1) _buttons[i].AddClass("gubb-frame-maximise");
            else _buttons[i].AddClass("gubb-frame-close");
            _root.AddChild(_buttons[i]);
        }
    }

    internal FrameThemePalette Sample(IReadOnlyList<StyleSheet> themes, UiNativeTargetKind host, bool active, int hovered, int pressed,
        double contentWidth, double contentHeight, CaptionLayout? captionLayout = null, bool maximised = false)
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
        var inputs = new SampleInputs(host, active, maximised, hovered, pressed, contentWidth, contentHeight, resolvedCaptionLayout);
        CachedSample? installed = _cachedSample is { } cached && cached.Inputs.Host == host && SameThemes(themes, cached.Themes)
            ? cached : null;
        if (installed is not null && installed.Inputs == inputs) return installed.Palette;

        // A miss can replace the sampler root's sheets, including with custom declarations.
        _cachedSample = null;
        SuppliedThemeKind identity = SuppliedThemes.ResolveIdentity(themes, out bool allSupplied);
        // Kept for the authenticated native caption-button proof protocol only.
        // Drawing decisions come from the resolved frame styles below.
        FrameThemeTreatment treatment = ResolveTreatment(identity);
        _root.SetClasses((active, maximised) switch
        {
            (true, true) => ["gubb-frame", "gubb-frame-maximised"],
            (true, false) => ["gubb-frame"],
            (false, true) => ["gubb-frame", "gubb-frame-inactive", "gubb-frame-maximised"],
            _ => ["gubb-frame", "gubb-frame-inactive"]
        });
        for (int i = 0; i < _buttons.Length; i++)
        {
            int number = i + 1;
            _buttons[i].SetInteractionState(hovered: number == hovered && (host == UiNativeTargetKind.Wayland || pressed == 0 || pressed == hovered),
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
        RejectUnsupportedGradient(_title, "frame title text");
        var palette = new FrameThemePalette(_resolver.GetEffective(_root, StyleProperties.BackgroundColor),
            _resolver.GetEffective(_title, StyleProperties.Color), ReadButton(_buttons[0]), ReadButton(_buttons[1]), ReadButton(_buttons[2]),
            treatment, ReadBorder(_root), surfacePart, captionBand, resolvedCaptionLayout,
            Effective(_title, StyleProperties.FontFamily), Effective(_title, StyleProperties.FontSize),
            Effective(_title, StyleProperties.FontWeight));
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

    private static void RejectUnsupportedGradient(UiElement element, string role)
    {
        if (!element.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) ||
            image.Value is null) return;
        throw UnsupportedGradient(element, role);
    }

    private static NotSupportedException UnsupportedGradient(UiElement element, string role)
    {
        element.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image);
        string source = image.Source.Selector is { Length: > 0 } selector
            ? $"winning selector '{selector}'" : $"winning origin '{image.Source.Origin}'";
        return new NotSupportedException($"CSS background-image is not supported for {role} ({source}).");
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
        bool hasFill = button.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fillStyle);
        bool fillWinner = hasFill &&
            fillStyle.Source.Origin != StyleOrigin.Initial;
        EffectiveStyle<CssVerticalGradient?> imageStyle = default;
        bool hasImage = button.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out imageStyle);
        bool imageWinner = hasImage && imageStyle.Source.Origin != StyleOrigin.Initial;
        EffectiveStyle<string?> artworkStyle = default;
        bool hasArtwork = close && button.TryGetEffectiveStyle(StyleProperties.CaptionCloseArtwork, out artworkStyle);
        bool artworkWinner = hasArtwork && artworkStyle.Source.Origin != StyleOrigin.Initial;
        double radius = button.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> radiusStyle) ? radiusStyle.Value : 0;
        bool hasFrameArtwork = button.TryGetEffectiveStyle(StyleProperties.CaptionFrameArtwork, out EffectiveStyle<string?> frameArtworkStyle);
        bool frameArtworkWinner = hasFrameArtwork && frameArtworkStyle.Source.Origin != StyleOrigin.Initial;
        double width = Pixels(button, LayoutProperties.Width);
        double height = Pixels(button, LayoutProperties.Height);
        double fontSize = button.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> fontSizeStyle)
            ? fontSizeStyle.Value : StyleProperties.FontSize.InitialValue;
        FontWeight glyphWeight = button.TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weightStyle)
            ? weightStyle.Value : StyleProperties.FontWeight.InitialValue;
        RgbColor glyphColour = button.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> glyphStyle)
            ? glyphStyle.Value : StyleProperties.Color.InitialValue;
        button.TryGetEffectiveStyle(StyleProperties.CaptionArtworkImage,
            out EffectiveStyle<CssArtworkImage?> glyphImageStyle);
        // FrameFallback supplies the ordinary image winner. A CSS reset can
        // resolve to the initial null value, which still suppresses glyph fallback.
        bool glyphImageWinner = true;
        CapturedIcon? glyphImage = glyphImageStyle.Value?.Capture(glyphColour);
        return new(
            glyphColour,
            hasFill ? fillStyle.Value : StyleProperties.BackgroundColor.InitialValue,
            imageWinner ? imageStyle.Value : null, fillWinner, imageWinner,
            artworkWinner ? artworkStyle.Value : null, artworkWinner, radius,
            ReadBorder(button), frameArtworkWinner ? frameArtworkStyle.Value : null, frameArtworkWinner,
            width, height, fontSize, glyphWeight, glyphImage, glyphImageWinner);
    }

    private static double Pixels(UiElement element, StyleProperty<LayoutLength> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> value) && value.Value.Kind == LayoutLengthKind.Pixels
            ? value.Value.Value : 0;

    private static double Pixels(UiElement element, StyleProperty<double> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<double> value) ? value.Value : 0;

    private static T Effective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;

    private static FrameThemePartPalette ReadPart(UiElement element)
    {
        bool hasArtwork = element.TryGetEffectiveStyle(StyleProperties.CaptionFrameArtwork, out EffectiveStyle<string?> artwork);
        bool artworkWinner = hasArtwork && artwork.Source.Origin != StyleOrigin.Initial;
        bool hasFill = element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill);
        bool fillWinner = hasFill && fill.Source.Origin != StyleOrigin.Initial;
        bool hasImage = element.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image);
        bool imageWinner = hasImage && image.Source.Origin != StyleOrigin.Initial;
        return new(artworkWinner ? artwork.Value : null, artworkWinner,
            hasFill ? fill.Value : StyleProperties.BackgroundColor.InitialValue, fillWinner,
            imageWinner ? image.Value : null, imageWinner,
            element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> radius) ? radius.Value : 0,
            ReadBorder(element), Pixels(element, LayoutProperties.PaddingTop), Pixels(element, LayoutProperties.PaddingBottom));
    }

    private static FrameThemeBorder? ReadBorder(UiElement element)
    {
        FrameThemeEdge? Read(StyleProperty<LayoutBorderStyle> styleProperty,
            StyleProperty<LayoutLength> widthProperty, StyleProperty<RgbColor?> colourProperty)
        {
            if (!element.TryGetEffectiveStyle(styleProperty, out EffectiveStyle<LayoutBorderStyle> style) ||
                style.Value != LayoutBorderStyle.Solid ||
                !element.TryGetEffectiveStyle(widthProperty, out EffectiveStyle<LayoutLength> width) ||
                width.Value.Kind != LayoutLengthKind.Pixels || !double.IsFinite(width.Value.Value) || width.Value.Value <= 0 ||
                !element.TryGetEffectiveStyle(colourProperty, out EffectiveStyle<RgbColor?> colour))
                return null;
            return new(colour.Value ?? Effective(element, StyleProperties.Color), width.Value.Value);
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
