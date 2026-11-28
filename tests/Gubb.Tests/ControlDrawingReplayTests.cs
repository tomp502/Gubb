using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ControlDrawingReplayTests
{
    private static readonly RgbColor Ink = new(12, 34, 56);
    private static readonly RgbColor Track = new(70, 80, 90);

    [Test]
    public void CheckBoxDrawingKeepsMarkerWithinSmallBoundsAndAddsTickWhenChecked()
    {
        var uncheckedContext = new RecordingContext();
        new CheckBoxDrawing(false, false, false, Ink, RgbColor.White, null).Draw(uncheckedContext, 12, 10);
        Assert.That(uncheckedContext.Fills, Has.Count.EqualTo(4));
        Assert.That(uncheckedContext.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 && fill.Bounds.Right <= 10 && fill.Bounds.Bottom <= 10), Is.True);

        var checkedContext = new RecordingContext();
        new CheckBoxDrawing(true, false, false, Ink, RgbColor.White, null).Draw(checkedContext, 24, 24);
        Assert.That(checkedContext.Fills.Count, Is.GreaterThan(4));
        Assert.That(checkedContext.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 && fill.Bounds.Right <= 20 && fill.Bounds.Bottom <= 20), Is.True);
    }

    [Test]
    public void RadioDrawingUsesInsetCircleAndCheckedDot()
    {
        var context = new RecordingContext();
        new RadioButtonDrawing(true, false, false, Ink, null).Draw(context, 30, 26);

        Assert.That(context.Rounded, Has.Count.EqualTo(2));
        Assert.That(context.Rounded[0].Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)));
        Assert.That(context.Rounded[0].Radius, Is.EqualTo(8));
        Assert.That(context.Rounded[1].Bounds.Width, Is.EqualTo(10));
        Assert.That(context.Rounded[1].Bounds.Height, Is.EqualTo(10));
    }

    [Test]
    public void CheckedToggleDrawsTwoMarkerStripesBeforeCaption()
    {
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 80, 24);
        new ControlFrame([
            new CapturedControl(new ToggleButtonDrawing("Mode", Ink, 12, null, null, TextAlignment.Left,
                IsChecked: true, IsPressed: false, HasFocus: false), bounds, bounds, null, false, bounds)
        ]).Draw(context, bounds);

        Assert.That(context.Fills.Take(2).Select(fill => fill.Bounds), Is.EqualTo([
            new LogicalBounds(0, 0, 40, 3), new LogicalBounds(40, 0, 40, 3)]));
        Assert.That(context.Fills[0].Colour, Is.EqualTo(new RgbColor(28, 28, 28)));
        Assert.That(context.Fills[1].Colour, Is.EqualTo(new RgbColor(238, 238, 238)));
        Assert.That(context.Texts.Single().Text, Is.EqualTo("Mode"));
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [TestCase(0, 0)]
    [TestCase(100, 84)]
    public void SliderPlacesThumbAtTheRequestedEndpoint(int value, double expectedX)
    {
        var context = new RecordingContext();
        new SliderDrawing(value, 0, 100, Ink, Track, RgbColor.White, false).Draw(context, 100, 24);

        Assert.That(context.Fills.Single(fill => fill.Colour == Track).Bounds, Is.EqualTo(new LogicalBounds(8, 10, 84, 4)));
        Assert.That(context.Fills.Single(fill => fill.Colour == Ink).Bounds, Is.EqualTo(new LogicalBounds(expectedX, 4, 16, 16)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SuppliedThemeThumbsDrawInsideTheirActiveControlScope(bool windows7)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        var root = new UiRoot();
        root.SetThemeStyleSheets([theme]);
        var slider = new Slider();
        var scrollBar = new ScrollBar(new ScrollViewport());
        var editor = new TextEditor { Text = "overflow", ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        root.Add(slider);
        root.Add(scrollBar);
        root.Add(editor);
        Assert.That(new StyleResolver().Update(root), Is.True);

        CapturedBoxDecoration sliderFace = CompiledFace(slider, StyleProperties.RangeThumbImage);
        CapturedBoxDecoration scrollBarFace = CompiledFace(scrollBar, StyleProperties.RangeThumbImage);
        CapturedBoxDecoration editorFace = CompiledFace(editor, StyleProperties.TextEditorScrollBarThumbImage);
        var longLine = new TextEditorLineGeometry(0, 8, 8, 14, 320, [0, 8], [0, 320], []);
        var tallGeometry = new TextEditorGeometry(14, 18, 8,
            Enumerable.Repeat(longLine, 10).ToArray());
        var editorDrawing = new TextEditorDrawing("overflow", 0, 0, false, Ink, null, Ink, Track, 0, 0,
            tallGeometry, string.Empty, null, ShowVerticalScrollBar: true, ShowHorizontalScrollBar: true,
            CompiledScrollBarFace: editorFace);
        var frame = new ControlFrame([
            Captured(new SliderDrawing(50, 0, 100, Ink, Track, RgbColor.White, false, sliderFace), 100, 24),
            Captured(new ScrollBarDrawing(null, Ink, 240, 80, 40, ScrollBarOrientation.Vertical, scrollBarFace), 12, 80),
            Captured(editorDrawing, 96, 64)
        ]);
        var context = new RecordingContext(rejectNestedScopes: true, allowTextEditor: true);

        frame.Draw(context, new LogicalBounds(0, 0, 120, 180));

        Assert.That(context.Scopes, Has.Count.EqualTo(3), "Each drawing and its compiled thumb art must share one flat control scope.");
        LogicalBounds sliderThumb = new(42, 4, 16, 16);
        LogicalBounds scrollBarThumb = ScrollBar.ThumbBounds(new LogicalBounds(0, 0, 12, 80), 240, 80, 40,
            ScrollBarOrientation.Vertical);
        TextEditorViewportLayout editorLayout = TextEditorDrawing.GetViewportLayout(new LogicalBounds(0, 0, 96, 64), true, true);
        LogicalBounds editorVerticalThumb = ScrollBar.ThumbBounds(editorLayout.VerticalTrack, 180, editorLayout.Text.Height, 0,
            ScrollBarOrientation.Vertical);
        LogicalBounds editorHorizontalThumb = ScrollBar.ThumbBounds(editorLayout.HorizontalTrack, 320,
            editorLayout.Text.Width - 1, 0, ScrollBarOrientation.Horizontal);
        AssertGradientPaintInScope(context, 0, sliderFace.BackgroundImage!, sliderThumb);
        AssertGradientPaintInScope(context, 1, scrollBarFace.BackgroundImage!, scrollBarThumb);
        AssertGradientPaintInScope(context, 2, editorFace.BackgroundImage!, editorVerticalThumb);
        AssertGradientPaintInScope(context, 2, editorFace.BackgroundImage!, editorHorizontalThumb);
        Assert.That(context.Fills.All(fill => fill.Bounds.Width > 0 && fill.Bounds.Height > 0), Is.True);
        Assert.That(context.ScopedFills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= fill.ScopeBounds.Width && fill.Bounds.Bottom <= fill.ScopeBounds.Height), Is.True,
            "Part fills must stay within the original control drawing bounds.");
        Assert.That(context.Scopes.All(scope => scope.Clip == scope.Bounds), Is.True,
            "The un-clipped control scopes retain their original bounds.");

        var clippedSlider = Captured(new SliderDrawing(50, 0, 100, Ink, Track, RgbColor.White, false, sliderFace), 100, 24) with
        {
            Bounds = new LogicalBounds(10, 20, 100, 24),
            Clip = new LogicalBounds(55, 25, 4, 8)
        };
        var clipped = new RecordingContext(rejectNestedScopes: true);
        new ControlFrame([clippedSlider]).Draw(clipped, new LogicalBounds(0, 0, 120, 60),
            offsetX: 0, offsetY: 0, clipBounds: new LogicalBounds(55, 25, 4, 8));
        Assert.That(clipped.Scopes.Single(), Is.EqualTo((new LogicalBounds(10, 20, 100, 24), new LogicalBounds(55, 25, 4, 8))));
        AssertGradientPaintInScope(clipped, 0, sliderFace.BackgroundImage!, sliderThumb);
        Assert.That(clipped.ScopedFills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= fill.ScopeBounds.Width && fill.Bounds.Bottom <= fill.ScopeBounds.Height), Is.True,
            "The recorder sees raw local thumb geometry within its original control bounds; the drawing backend applies the forwarded clip.");

        var fallback = new RecordingContext(rejectNestedScopes: true);
        new ControlFrame([Captured(new SliderDrawing(50, 0, 100, Ink, Track, RgbColor.White, false), 100, 24)])
            .Draw(fallback, new LogicalBounds(0, 0, 100, 24));
        Assert.That(fallback.Fills.Any(fill => fill.Colour == Ink && fill.Bounds == new LogicalBounds(42, 4, 16, 16)), Is.True,
            "A slider without a compiled face keeps its solid thumb fallback.");

        var empty = new RecordingContext(rejectNestedScopes: true);
        new ControlFrame([Captured(new SliderDrawing(50, 0, 100, Ink, Track, RgbColor.White, false, sliderFace), 0, 0)])
            .Draw(empty, new LogicalBounds(0, 0, 1, 1));
        Assert.That(empty.Fills, Is.Empty, "An empty part must not add a duplicate or extra fill.");
    }

    private static CapturedBoxDecoration CompiledFace(UiElement element, StyleProperty<CssVerticalGradient?> property)
    {
        Assert.That(element.TryGetEffective(property, out EffectiveStyle<CssVerticalGradient?> effective), Is.True);
        Assert.That(effective.Value, Is.Not.Null);
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: effective.Value);
    }

    private static void AssertGradientPaintInScope(RecordingContext context, int scopeIndex,
        CssVerticalGradient gradient, LogicalBounds partBounds)
    {
        RgbColor[] stopColours = gradient.Stops.Select(stop => stop.Colour).Distinct().ToArray();
        Assert.That(context.ScopedFills.Any(fill => fill.ScopeIndex == scopeIndex &&
            stopColours.Contains(fill.Colour) && fill.Bounds.X >= partBounds.X && fill.Bounds.Y >= partBounds.Y &&
            fill.Bounds.Right <= partBounds.Right && fill.Bounds.Bottom <= partBounds.Bottom), Is.True,
            $"Control scope {scopeIndex} must paint a compiled gradient colour inside thumb bounds {partBounds}.");
    }

    private static CapturedControl Captured(ControlDrawing drawing, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        return new CapturedControl(drawing, bounds, bounds, null, false, bounds);
    }

    [Test]
    public void ButtonIconSlotReservesCaptionSpaceEvenWithoutRasterSupport()
    {
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 100, 28);
        new ControlFrame([
            new CapturedControl(new ButtonDrawing("Open", Ink, 12, null, Alignment: TextAlignment.Right,
                Icon: new DecodedRasterImage(1, 1, [1, 2, 3, 255]), CaptionAdvance: 24, IconSlotReserved: true),
                bounds, bounds, null, false, bounds)
        ]).Draw(context, bounds);

        Assert.That(context.Images, Is.Empty);
        Assert.That(context.Texts.Single().Bounds.X, Is.EqualTo(76));
        Assert.That(context.Texts.Single().Bounds.Width, Is.EqualTo(24));
        Assert.That(context.Texts.Single().Alignment, Is.EqualTo(TextAlignment.Left));
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [Test]
    public void LabelIconIsAspectFitAndCaptionStartsAfterReservedSlot()
    {
        var context = new RecordingContext { SupportsRasterImages = true };
        var image = new DecodedRasterImage(4, 1, [1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255]);
        new LabelDrawing("Title", null, 12, Ink, Icon: image, TextOffset: 20).Draw(context, 100, 32);

        Assert.That(context.Images.Single().Source, Is.SameAs(image));
        Assert.That(context.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(0, 14, 16, 4)));
        Assert.That(context.Texts.Single().Bounds, Is.EqualTo(new LogicalBounds(20, 0, 80, 32)));
        Assert.That(context.Texts.Single().VerticalCenter, Is.False);
    }

    [Test]
    public void CompiledButtonFaceDrawsGradientBeforeCaption()
    {
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 40, 20);
        var gradient = new CssVerticalGradient([
            new(0, RgbColor.White), new(.5, new RgbColor(244, 244, 244)), new(1, new RgbColor(230, 232, 234))]);
        var decoration = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: gradient);
        var control = new CapturedControl(new ButtonDrawing("Run", Ink, 12, null), bounds, bounds,
            decoration, false, bounds);
        new ControlFrame([control]).Draw(context, bounds);

        Assert.That(context.Fills, Has.Count.EqualTo(20));
        Assert.That(context.Fills.All(fill => fill.Bounds.X == 0 && fill.Bounds.Width == 40 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Bottom <= 20 && fill.Bounds.Height == 1), Is.True);
        Assert.That(context.Fills.Sum(fill => fill.Bounds.Height), Is.EqualTo(20).Within(0.0001));
        for (int band = 0; band < context.Fills.Count; band++)
        {
            Assert.That(context.Fills[band].Bounds.Y, Is.EqualTo(band));
            if (band > 0)
                Assert.That(context.Fills[band].Bounds.Y, Is.EqualTo(context.Fills[band - 1].Bounds.Bottom).Within(0.0001));
        }
        RgbColor[] colours = context.Fills.Select(fill => fill.Colour).ToArray();
        Assert.That(colours[0], Is.EqualTo(new RgbColor(254, 254, 254)));
        Assert.That(colours[9], Is.EqualTo(new RgbColor(245, 245, 245)));
        Assert.That(colours[10], Is.EqualTo(new RgbColor(243, 243, 244)));
        Assert.That(colours[^1], Is.EqualTo(new RgbColor(231, 233, 235)));
        Assert.That(colours.Zip(colours.Skip(1), (a, b) => a.R >= b.R).All(value => value), Is.True);
        Assert.That(colours.Zip(colours.Skip(1), (a, b) => a.G >= b.G).All(value => value), Is.True);
        Assert.That(colours.Zip(colours.Skip(1), (a, b) => a.B >= b.B).All(value => value), Is.True);
        Assert.That(colours.All(colour => colour.R is >= 230 and <= 255 && colour.G is >= 232 and <= 255 &&
            colour.B is >= 234 and <= 255), Is.True);
        Assert.That(colours.Distinct().Count(), Is.GreaterThan(1));
        int caption = context.Operations.FindIndex(operation => operation.Kind == "Text" && operation.Text == "Run");
        Assert.That(caption, Is.EqualTo(context.Fills.Count));
        Assert.That(context.Operations, Has.Count.EqualTo(context.Fills.Count + 1));
        Assert.That(context.Operations.Take(caption).All(operation => operation.Kind == "Fill"), Is.True);
        Assert.That(context.Operations[^1], Is.EqualTo(("Text", "Run")));
        Assert.That(context.Texts.Single().Text, Is.EqualTo("Run"));
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [Test]
    public void SolidButtonDecorationKeepsExplicitBackgroundAndBorder()
    {
        var background = new RgbaColor(9, 19, 29, 255);
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 40, 20);
        var border = new CapturedBorderEdge(1, new RgbColor(100, 110, 120));
        var decoration = new CapturedBoxDecoration(background, border, border, border, border);
        var control = new CapturedControl(new ButtonDrawing("Plain", Ink, 12, null), bounds, bounds,
            decoration, false, bounds);
        new ControlFrame([control]).Draw(context, bounds);

        Assert.That(context.Fills, Has.Count.EqualTo(5));
        Assert.That(context.Fills[0], Is.EqualTo((new LogicalBounds(0, 0, 40, 20), new RgbColor(9, 19, 29))));
        Assert.That(context.Fills.Skip(1).All(fill => fill.Colour == new RgbColor(100, 110, 120)), Is.True);
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [Test]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void TabChromeUsesCompiledFacesAndHonoursGradientNoneAndAppearanceOverrides(bool windows7, bool copyTheme)
    {
        var root = new UiRoot();
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        var tabs = new TabView([("Selected", new UiElement()), ("Other", new UiElement())]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.Add(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 320, 180);
        coordinator.Update(viewport);
        Button selectedHeader = tabs.TestingHeader(0), selectedClose = tabs.TestingCloseButton(0);
        Button otherHeader = tabs.TestingHeader(1);

        Assert.That(otherHeader.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> stockImage), Is.True);
        Assert.That(stockImage.Value, Is.Not.Null);
        Assert.That(stockImage.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(selectedHeader.TryGetEffective(LayoutProperties.BorderRightColor, out EffectiveStyle<RgbColor?> titleJoin), Is.True);
        Assert.That(selectedClose.TryGetEffective(LayoutProperties.BorderLeftColor, out EffectiveStyle<RgbColor?> closeJoin), Is.True);
        Assert.That(titleJoin.Value, Is.EqualTo(closeJoin.Value));
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds originalBounds, out _), Is.True);

        RgbColor customFace = new(192, 24, 48);
        var customImage = new CssVerticalGradient([new(0, customFace), new(1, customFace)]);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssVerticalGradient?>.From(customImage)))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds customBounds, out _), Is.True);
        Assert.That(customBounds, Is.EqualTo(originalBounds));
        using (ControlFrame customFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            customFrame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == customFace), Is.True);
            Assert.That(context.InlinePrepared, Is.Not.Empty);
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssVerticalGradient?>.From(null)))])]);
        coordinator.Update(viewport);
        Assert.That(otherHeader.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> flatImage), Is.True);
        Assert.That(flatImage.Value, Is.Null);
        Assert.That(flatImage.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds flatBounds, out _), Is.True);
        Assert.That(flatBounds, Is.EqualTo(originalBounds));
        (LogicalBounds Bounds, RgbColor Colour)[] flatFills;
        using (ControlFrame flatFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            flatFrame.Draw(context, viewport);
            RgbColor genericBevel = windows7 ? new(123, 158, 189) : new(113, 111, 100);
            Assert.That(context.Fills.Any(fill => fill.Colour == genericBevel), Is.False);
            flatFills = context.Fills.ToArray();
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                StyleValue<ControlAppearance>.From(ControlAppearance.None)))])]);
        coordinator.Update(viewport);
        Assert.That(otherHeader.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> appearanceImage), Is.True);
        Assert.That(appearanceImage.Value, Is.EqualTo(stockImage.Value));
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds appearanceBounds, out _), Is.True);
        Assert.That(appearanceBounds, Is.EqualTo(originalBounds));
        using (ControlFrame appearanceFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            appearanceFrame.Draw(context, viewport);
            Assert.That(context.Fills, Is.EqualTo(flatFills));
        }

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".gubb-tab-header-row > .tab-header",
                new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                    StyleValue<CssVerticalGradient?>.From(customImage))),
            new StyleRule(".gubb-tab-header-row > .tab-header",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                    StyleValue<ControlAppearance>.From(ControlAppearance.None)))
        ])]);
        coordinator.Update(viewport);
        using (ControlFrame explicitImageFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            explicitImageFrame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == customFace), Is.True);
        }
    }

    [Test]
    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, true)]
    [TestCase(true, false, true)]
    [TestCase(true, true, true)]
    public void OrdinaryButtonCompiledFaceWorksForCopiedThemeAndLegacyPlacement(bool windows7, bool copyTheme, bool legacyPlacement)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        var root = new UiRoot();
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        var button = new Button("Run");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.Add(button);
        var viewport = new LogicalBounds(0, 0, 120, 40);
        using var coordinator = legacyPlacement
            ? new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(10, 6, 100, 28))], null,
                static () => { }, root)
            : new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(viewport);

        Assert.That(button.TryGetEffective(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> skin), Is.True);
        Assert.That(skin.Value, Is.True);
        Assert.That(button.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> stock), Is.True);
        Assert.That(stock.Value, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds originalBounds, out _), Is.True);

        var customColour = new RgbColor(192, 24, 48);
        var customImage = new CssVerticalGradient([new(0, customColour), new(1, customColour)]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssVerticalGradient?>.From(customImage)))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds customBounds, out _), Is.True);
        Assert.That(customBounds, Is.EqualTo(originalBounds));
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == customColour), Is.True);
        }

        var appFill = new RgbaColor(29, 79, 145, 255);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(appFill)))])]);
        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Rounded.Any(fill => fill.Background == appFill), Is.True);
            Assert.That(context.Fills.Any(fill => fill.Colour == (windows7 ? new RgbColor(213, 219, 225) : new RgbColor(214, 226, 243))), Is.False,
                "An authored background colour retains its previous precedence over supplied theme art.");
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssVerticalGradient?>.From(null)))])]);
        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            RgbColor oldBevel = windows7 ? new(213, 219, 225) : new(214, 226, 243);
            Assert.That(context.Fills.Any(fill => fill.Colour == oldBevel), Is.False);
        }
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds flatBounds, out _), Is.True);
        Assert.That(flatBounds, Is.EqualTo(originalBounds));

        root.SetStyleSheets([new StyleSheet([
            new StyleRule("button.gubb-button-face",
                new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                    StyleValue<CssVerticalGradient?>.From(customImage))),
            new StyleRule("button.gubb-button-face",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                    StyleValue<ControlAppearance>.From(ControlAppearance.None)))
        ])]);
        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == customColour), Is.True);
        }

        root.SetThemeStyleSheets([SuppliedThemes.Gubb]);
        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        bool compiledFaceAfterReset = button.TryGetEffective(StyleProperties.CompiledButtonFace, out skin) && skin.Value;
        Assert.That(compiledFaceAfterReset, Is.False);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ToggleButtonCompiledFaceUsesPrivateRoleWithoutChangingAuthoredClasses(bool windows7, bool copyTheme)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        var root = new UiRoot();
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        var toggle = new ToggleButton("Mode");
        toggle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        toggle.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        toggle.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        Assert.That(toggle.Classes, Is.Empty);
        root.Add(toggle);

        LogicalBounds viewport = new(0, 0, 120, 40);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(viewport);

        Assert.That(toggle.Classes, Is.Empty, "The compiled face role must not be exposed as an authored class.");
        Assert.That(toggle.TryGetEffective(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> skin), Is.True);
        Assert.That(skin.Value, Is.True);
        Assert.That(toggle.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image), Is.True);
        Assert.That(image.Value, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(toggle, out LogicalBounds bounds, out _), Is.True);

        var customColour = new RgbColor(192, 24, 48);
        var customImage = new CssVerticalGradient([new(0, customColour), new(1, customColour)]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<CssVerticalGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssVerticalGradient?>.From(customImage)))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(toggle, out LogicalBounds customBounds, out _), Is.True);
        Assert.That(customBounds, Is.EqualTo(bounds));

        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();
        frame.Draw(context, viewport);
        Assert.That(context.Fills.Any(fill => fill.Colour == customColour), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OtherSuppliedThemesKeepLegacyButtonDrawing(bool winForms)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([winForms ? SuppliedThemes.WinFormsLight : SuppliedThemes.Gubb]);
        var button = new Button("Run");
        root.Add(button);
        using var coordinator = new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(10, 6, 100, 28))],
            null, static () => { }, root);
        coordinator.Update(new LogicalBounds(0, 0, 120, 40));

        bool compiledFace = button.TryGetEffective(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> skin) && skin.Value;
        Assert.That(compiledFace, Is.False);
        using ControlFrame frame = coordinator.Capture();
        CapturedControl captured = frame.Controls.Single(item => ReferenceEquals(item.Origin, button));
        Assert.That(captured.Drawing, Is.TypeOf<ButtonDrawing>());
        Assert.That(captured.Decoration, Is.Null);
    }

    [Test]
    public void FrameReplayPreservesDrawOrderAndIntersectsTranslatedClip()
    {
        var red = new RgbColor(200, 0, 0);
        var blue = new RgbColor(0, 0, 200);
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(red), new LogicalBounds(0, 0, 12, 12), new LogicalBounds(0, 0, 12, 12), null, false, new LogicalBounds(0, 0, 12, 12)),
            new CapturedControl(new RectangleDrawing(blue), new LogicalBounds(20, 0, 8, 8), new LogicalBounds(0, 0, 8, 8), null, false, new LogicalBounds(20, 0, 8, 8))
        ]);
        var context = new RecordingContext();

        frame.Draw(context, new LogicalBounds(0, 0, 40, 20), offsetX: 5, offsetY: 3, clipBounds: new LogicalBounds(8, 0, 22, 20));

        Assert.That(context.Scopes.Select(scope => scope.Bounds), Is.EqualTo([
            new LogicalBounds(5, 3, 12, 12), new LogicalBounds(25, 3, 8, 8)]));
        Assert.That(context.Scopes.Select(scope => scope.Clip), Is.EqualTo([
            new LogicalBounds(8, 3, 9, 12), new LogicalBounds(25, 3, 5, 8)]));
        Assert.That(context.Fills.Select(fill => fill.Colour), Is.EqualTo([red, blue]));
    }

    [Test]
    public void FrameDecorationPrecedesControlContentWithinSeparateScopes()
    {
        var background = new RgbaColor(10, 20, 30, 255);
        var edge = new RgbColor(1, 2, 3);
        var content = new RgbColor(4, 5, 6);
        var decoration = new CapturedBoxDecoration(background, new(1, edge), new(0, null), new(1, edge), new(0, null));
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(content), new LogicalBounds(4, 5, 20, 10), new LogicalBounds(0, 0, 20, 10), decoration, false, new LogicalBounds(4, 5, 20, 10))
        ]);
        var context = new RecordingContext();

        frame.Draw(context, new LogicalBounds(0, 0, 40, 30));

        Assert.That(context.Scopes.Select(scope => scope.Bounds), Is.EqualTo([
            new LogicalBounds(4, 5, 20, 10), new LogicalBounds(4, 5, 20, 10)]));
        Assert.That(context.Fills.Select(fill => fill.Colour), Is.EqualTo([
            new RgbColor(10, 20, 30), edge, edge, content]));
    }

    [Test]
    public void RoundedOutlineFallsBackToRoundedBoxesWhenSpecialisedContextIsAbsent()
    {
        var context = new RecordingContext();
        new RoundedOutlineDrawing(10, 8, 8, 6, 3, 4, 2, 1, 2, false, Ink).Draw(context, 20, 16);

        Assert.That(context.Rounded.Single().Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 12)));
        Assert.That(context.Rounded.Single().BorderWidth, Is.EqualTo(2));
        Assert.That(context.Rounded.Single().BorderColour, Is.EqualTo(Ink));
    }

    [Test]
    public void BarChartKeepsZeroLabelUsesFixedScaleAndCapturedSeriesSnapshot()
    {
        var chart = new BarChart(10);
        chart.SetBars([
            new BarChartBar("Zero", 0),
            new BarChartBar("Half", 5),
            new BarChartBar("Full", 10)
        ]);
        ControlDrawing oldCapture = chart.CaptureDrawing();
        chart.SetBars([new BarChartBar("Replacement", 2)]);
        ControlDrawing newCapture = chart.CaptureDrawing();
        var oldContext = new RecordingContext();
        var newContext = new RecordingContext();

        oldCapture.Draw(oldContext, 300, 200);
        newCapture.Draw(newContext, 300, 200);

        RgbColor series = new(37, 99, 235);
        var bars = oldContext.Fills.Where(fill => fill.Colour == series).Select(fill => fill.Bounds).ToArray();
        Assert.That(oldContext.Texts.Select(text => text.Text), Is.EqualTo(["0", "Zero", "5", "Half", "10", "Full"]));
        Assert.That(bars, Has.Length.EqualTo(2));
        Assert.That(bars[0].Bottom, Is.EqualTo(bars[1].Bottom));
        Assert.That(bars[0].Height, Is.EqualTo(bars[1].Height / 2).Within(0.001));
        Assert.That(newContext.Texts.Select(text => text.Text), Is.EqualTo(["2", "Replacement"]));
        Assert.That(newContext.Fills.Count(fill => fill.Colour == series), Is.EqualTo(1));

        var authoredChart = new BarChart(10);
        authoredChart.SetBars([new BarChartBar("Authored", 5)]);
        var authoredColour = new RgbColor(19, 201, 111);
        authoredChart.LocalStyle.Set(StyleProperties.Color, authoredColour);
        var root = new UiRoot();
        root.Add(authoredChart);
        Assert.That(new StyleResolver().Update(root), Is.True);
        var authoredContext = new RecordingContext();
        authoredChart.CaptureDrawing().Draw(authoredContext, 300, 200);

        Assert.That(authoredContext.Fills.Count(fill => fill.Colour == authoredColour), Is.EqualTo(1));
    }

    [Test]
    public void BarChartRejectsSupersededOuterEnumerationWithoutReplacingInnerBars()
    {
        var chart = new BarChart(10);
        var winner = new BarChartBar("Winner", 7);
        IEnumerable<BarChartBar> Outer()
        {
            yield return new BarChartBar("Before re-entry", 2);
            chart.SetBars([winner]);
            yield return new BarChartBar("Stale outer", 9);
        }

        Assert.That(() => chart.SetBars(Outer()), Throws.TypeOf<InvalidOperationException>());

        Assert.That(chart.Bars, Is.EqualTo(new[] { winner }));
    }

    private sealed class RecordingContext : IControlDrawingContext
    {
        private readonly bool _rejectNestedScopes;
        private readonly bool _allowTextEditor;
        private int _scopeDepth;
        private int _currentScopeIndex;
        internal RecordingContext(bool rejectNestedScopes = false, bool allowTextEditor = false)
        {
            _rejectNestedScopes = rejectNestedScopes;
            _allowTextEditor = allowTextEditor;
        }
        internal List<(LogicalBounds Bounds, RgbColor Colour)> Fills { get; } = [];
        internal List<(LogicalBounds Bounds, LogicalBounds ScopeBounds, RgbColor Colour, int ScopeIndex)> ScopedFills { get; } = [];
        internal List<(string Text, LogicalBounds Bounds, TextAlignment Alignment, bool VerticalCenter)> Texts { get; } = [];
        internal List<(DecodedRasterImage Source, LogicalBounds Bounds)> Images { get; } = [];
        internal List<(LogicalBounds Bounds, double Radius, RgbaColor? Background, double BorderWidth, RgbColor? BorderColour)> Rounded { get; } = [];
        internal List<(LogicalBounds Bounds, LogicalBounds Clip)> Scopes { get; } = [];
        internal List<(string Kind, string? Text)> Operations { get; } = [];
        internal List<(PreparedTextLayout Layout, IReadOnlyList<RgbColor> Palette, IReadOnlyList<bool> VisibleOwners, LogicalBounds Bounds)> InlinePrepared { get; } = [];
        public bool SupportsRasterImages { get; init; }

        public IDisposable BeginControl(LogicalBounds bounds)
        {
            EnterScope(bounds);
            Scopes.Add((bounds, bounds));
            return new Scope(this);
        }
        public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip)
        {
            EnterScope(bounds);
            Scopes.Add((bounds, clip));
            return new Scope(this);
        }
        private void EnterScope(LogicalBounds bounds)
        {
            if (_rejectNestedScopes && _scopeDepth != 0)
                throw new InvalidOperationException("A compiled part opened a nested control drawing scope.");
            _scopeDepth++;
            _currentScopeBounds = bounds;
            _currentScopeIndex = Scopes.Count;
        }
        private void ExitScope() => _scopeDepth--;
        private LogicalBounds _currentScopeBounds;
        public void FillRectangle(LogicalBounds bounds, RgbColor colour)
        {
            Operations.Add(("Fill", null));
            Fills.Add((bounds, colour));
            if (_scopeDepth > 0) ScopedFills.Add((bounds, _currentScopeBounds, colour, _currentScopeIndex));
        }
        public void DrawImage(DecodedRasterImage source, LogicalBounds bounds) => Images.Add((source, bounds));
        public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
            RgbColor? borderColour, RgbColor? bottomBorderColour) => Rounded.Add((bounds, radius, background, borderWidth, borderColour));
        public void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
            bool verticalCenter = false)
        {
            Operations.Add(("Text", text));
            Texts.Add((text, bounds, alignment, verticalCenter));
        }
        public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds,
            TextAlignment alignment = TextAlignment.Left) => throw new NotSupportedException("Unexpected prepared text in this replay.");
        public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbColor> palette,
            IReadOnlyList<bool> visibleOwners, LogicalBounds bounds)
        {
            Operations.Add(("InlinePreparedText", null));
            InlinePrepared.Add((layout, palette.ToArray(), visibleOwners.ToArray(), bounds));
        }
        public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds, bool showCaret,
            string? fontFamily = null, FontWeight fontWeight = FontWeight.Normal) => throw new NotSupportedException("Unexpected editable text in this replay.");
        public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
            RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
            TextEditorHighlightingSnapshot? highlightingSnapshot = null, int caretVisualLine = -1)
        {
            if (!_allowTextEditor) throw new NotSupportedException("Unexpected TextEditor drawing in this replay.");
        }

        private sealed class Scope(RecordingContext owner) : IDisposable
        {
            public void Dispose() => owner.ExitScope();
        }
    }

    private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);

    private static PreparedInlineTextLayout MeasureInline(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight) =>
        new(new PreparedTextLayout(fontSize, availableWidth, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());
}
