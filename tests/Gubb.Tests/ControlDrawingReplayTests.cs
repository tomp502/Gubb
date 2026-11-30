using Gubb.Assets;
using Gubb.Compilation;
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

    [Test]
    public void XpSliderAndCheckedCheckBoxCaptureTypedAndDeferredInitialResetsWithoutChangingStockArt()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var stockSlider = CreateSlider("stock-slider");
        var typedSlider = CreateSlider("typed-slider");
        var variableSlider = CreateSlider("variable-slider");
        var stockCheckBox = CreateCheckBox("stock-checkbox");
        var typedCheckBox = CreateCheckBox("typed-checkbox");
        var variableCheckBox = CreateCheckBox("variable-checkbox");
        foreach (UiElement control in new UiElement[] { stockSlider, typedSlider, variableSlider, stockCheckBox, typedCheckBox, variableCheckBox })
            root.Add(control);

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".typed-slider", new StyleDeclaration<RgbColor>(StyleProperties.Color, StyleValue<RgbColor>.Initial)),
            new StyleRule(".variable-slider", Deferred("color", "var(--missing, initial)")),
            new StyleRule(".typed-checkbox", new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceMarkColor, StyleValue<RgbColor?>.Initial)),
            new StyleRule(".variable-checkbox", Deferred("-gubb-choice-mark-color", "var(--missing, initial)"))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 160, 200);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();

        var stockSliderDrawing = (SliderDrawing)DrawingFor(stockSlider);
        var typedSliderDrawing = (SliderDrawing)DrawingFor(typedSlider);
        var variableSliderDrawing = (SliderDrawing)DrawingFor(variableSlider);
        Assert.That(stockSliderDrawing.CompiledFace?.BackgroundImage, Is.Not.Null,
            "The ordinary XP slider keeps its compiled thumb art when it has no reset declaration.");
        Assert.That(stockSliderDrawing.TrackColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(typedSliderDrawing.Foreground, Is.EqualTo(StyleProperties.Color.InitialValue));
        Assert.That(typedSliderDrawing.Foreground, Is.Not.EqualTo(stockSliderDrawing.Foreground));
        Assert.That(typedSliderDrawing.CompiledFace?.BackgroundImage, Is.Null,
            "An authored initial colour suppresses the XP thumb artwork just like any authored foreground.");
        Assert.That(variableSliderDrawing.Foreground, Is.EqualTo(typedSliderDrawing.Foreground));
        Assert.That(variableSliderDrawing.TrackColor, Is.EqualTo(typedSliderDrawing.TrackColor));
        Assert.That(variableSliderDrawing.CompiledFace, Is.EqualTo(typedSliderDrawing.CompiledFace));
        Assert.That(typedSliderDrawing.TrackTopEdgeColor, Is.Null);
        Assert.That(variableSliderDrawing.TrackTopEdgeColor, Is.Null);
        var stockSliderInk = Draw(stockSliderDrawing, 100, 24);
        var typedSliderInk = Draw(typedSliderDrawing, 100, 24);
        var variableSliderInk = Draw(variableSliderDrawing, 100, 24);
        Assert.That(typedSliderInk.Fills, Is.EqualTo(variableSliderInk.Fills));
        Assert.That(stockSliderInk.Fills.Any(fill => fill.Colour == stockSliderDrawing.TrackColor), Is.True);
        Assert.That(typedSliderInk.Fills.Any(fill => fill.Colour == typedSliderDrawing.TrackColor), Is.True);
        Assert.That(stockSliderInk.Fills.Any(fill => fill.Colour == new RgbColor(236, 233, 216)), Is.True,
            "The no-reset capture still paints the stock XP thumb gradient.");
        Assert.That(typedSliderInk.Fills.Any(fill => fill.Colour == typedSliderDrawing.Foreground), Is.True,
            "The reset capture paints its thumb with the resolved initial foreground.");

        var stockCheckDrawing = (CheckBoxDrawing)DrawingFor(stockCheckBox);
        var typedCheckDrawing = (CheckBoxDrawing)DrawingFor(typedCheckBox);
        var variableCheckDrawing = (CheckBoxDrawing)DrawingFor(variableCheckBox);
        Assert.That(stockCheckDrawing.IsChecked, Is.True);
        Assert.That(stockCheckDrawing.ChoiceArtwork?.Mark, Is.EqualTo(new RgbColor(28, 75, 143)),
            "The ordinary checked XP checkbox keeps its themed mark colour without a reset declaration.");
        Assert.That(typedCheckDrawing.IsChecked, Is.True);
        Assert.That(typedCheckDrawing.ChoiceArtwork?.Mark, Is.Null);
        Assert.That(variableCheckDrawing.ChoiceArtwork?.Mark, Is.Null);
        Assert.That(variableCheckDrawing.ChoiceArtwork, Is.EqualTo(typedCheckDrawing.ChoiceArtwork));
        Assert.That(typedCheckDrawing.ChoiceArtwork?.ExplicitForeground, Is.False);
        Assert.That(variableCheckDrawing.ChoiceArtwork?.ExplicitForeground, Is.False);
        Assert.That(variableCheckDrawing.Foreground, Is.EqualTo(typedCheckDrawing.Foreground));
        var stockCheckInk = Draw(stockCheckDrawing, 24, 24);
        var typedCheckInk = Draw(typedCheckDrawing, 24, 24);
        var variableCheckInk = Draw(variableCheckDrawing, 24, 24);
        Assert.That(typedCheckInk.Fills, Is.EqualTo(variableCheckInk.Fills));
        Assert.That(stockCheckInk.Fills.Any(fill => fill.Colour == new RgbColor(28, 75, 143)), Is.True);
        Assert.That(typedCheckInk.Fills.Any(fill => fill.Colour == typedCheckDrawing.Foreground), Is.True,
            "With the mark reset to its initial null value, the checked tick uses the captured foreground ink.");
        Assert.That(typedCheckInk.Fills.Any(fill => fill.Colour == new RgbColor(28, 75, 143)), Is.False);

        CapturedControl FindCaptured(UiElement control) => frame.Controls.Single(item => ReferenceEquals(item.Origin, control));
        ControlDrawing DrawingFor(UiElement control) => FindCaptured(control).Drawing!;

        static Slider CreateSlider(string className)
        {
            var slider = new Slider();
            slider.AddClass(className);
            slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            return slider;
        }

        static CheckBox CreateCheckBox(string className)
        {
            var checkBox = new CheckBox { IsChecked = true };
            checkBox.AddClass(className);
            checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            return checkBox;
        }

        static RecordingContext Draw(ControlDrawing drawing, double width, double height)
        {
            var context = new RecordingContext();
            drawing.Draw(context, width, height);
            return context;
        }

        static object Deferred(string key, string value) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From(value),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand));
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
        Assert.That(clipped.BeginControlCalls, Is.EqualTo([(new LogicalBounds(10, 20, 100, 24), true)]));
        LogicalBounds[] thumbGradientBands = clipped.ScopedFills.Where(fill => fill.ScopeIndex == 0 &&
                fill.Bounds.X >= sliderThumb.X && fill.Bounds.Right <= sliderThumb.Right &&
                fill.Bounds.Y >= sliderThumb.Y && fill.Bounds.Bottom <= sliderThumb.Bottom)
            .Select(fill => fill.Bounds).ToArray();
        Assert.That(thumbGradientBands.Min(fill => fill.Y), Is.EqualTo(sliderThumb.Y));
        Assert.That(thumbGradientBands.Max(fill => fill.Bottom), Is.EqualTo(sliderThumb.Bottom));
        Assert.That(thumbGradientBands.Sum(fill => fill.Height), Is.EqualTo(sliderThumb.Height).Within(0.0001),
            "The clip belongs to the drawing scope; rounded gradient bands still cover the full thumb from its original local origin.");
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

    [Test]
    public void ScrollBarDrawingOmitsThumbWhenItsContentFitsTheViewport()
    {
        var context = new RecordingContext();
        new ScrollBarDrawing(null, Ink, Extent: 100, ViewportLength: 100, Offset: 0,
            Orientation: ScrollBarOrientation.Vertical).Draw(context, 12, 80);

        Assert.That(context.Fills, Is.Empty);
        Assert.That(context.RgbaFills, Is.Empty);
        Assert.That(context.Rounded, Is.Empty);

        var overflowing = new RecordingContext();
        new ScrollBarDrawing(null, Ink, Extent: 120, ViewportLength: 100, Offset: 0,
            Orientation: ScrollBarOrientation.Vertical).Draw(overflowing, 12, 80);
        Assert.That(overflowing.Fills.Count + overflowing.RgbaFills.Count + overflowing.Rounded.Count, Is.GreaterThan(0),
            "A positive scroll range retains a visible thumb.");
    }

    [Test]
    public void GubbQuietRailStylesTextEditorThumbAcrossHoverActiveAndDisabledStates()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var editor = new TextEditor { Text = "overflow", ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        root.Add(editor);
        var resolver = new StyleResolver();

        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 6, colour: new RgbColor(113, 132, 157));

        editor.SetState(hovered: true);
        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 10, colour: new RgbColor(80, 107, 141));

        editor.SetState(active: true);
        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 10, colour: new RgbColor(56, 87, 121));

        editor.SetState(enabled: false);
        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 6, colour: new RgbColor(183, 190, 200));
    }

    private static void AssertEditorThumb(TextEditor editor, double width, RgbColor colour)
    {
        Assert.That(editor.TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> actualWidth), Is.True);
        Assert.That(actualWidth.Value, Is.EqualTo(width));
        Assert.That(actualWidth.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(editor.TryGetEffective(StyleProperties.ScrollBarThumbColor, out EffectiveStyle<RgbColor?> actualColour), Is.True);
        Assert.That(actualColour.Value, Is.EqualTo(colour));
        Assert.That(actualColour.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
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
        Assert.That(context.BeginControlCalls.Select(call => call.HasExplicitClip), Is.EqualTo([true, true]));
        Assert.That(context.Fills.Select(fill => fill.Colour), Is.EqualTo([red, blue]));
    }

    [Test]
    public void FrameReplayUsesUnclippedScopeWhenEffectiveClipEqualsBounds()
    {
        LogicalBounds bounds = new(4, 6, 20, 12);
        var context = new RecordingContext();
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(Ink), bounds,
                new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, bounds)
        ]);

        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 40, 30), 0, 0, bounds);

        Assert.That(replayed, Is.EqualTo(1));
        Assert.That(context.BeginControlCalls, Is.EqualTo([(bounds, false)]));
        Assert.That(context.Scopes, Is.EqualTo([(bounds, bounds)]));
    }

    [Test]
    public void FrameReplayKeepsRasterDestinationUnderPartialClip()
    {
        LogicalBounds bounds = new(10, 20, 40, 32);
        LogicalBounds clip = new(14, 34, 4, 2);
        var image = new DecodedRasterImage(4, 1,
            [1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255]);
        var context = new RecordingContext { SupportsRasterImages = true };
        var frame = new ControlFrame([
            new CapturedControl(new LabelDrawing("Image", null, 12, Ink, Icon: image), bounds,
                new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, bounds)
        ]);

        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 100, 80), 0, 0, clip);

        Assert.That(replayed, Is.EqualTo(1));
        Assert.That(context.Scopes, Is.EqualTo([(bounds, clip)]));
        Assert.That(context.BeginControlCalls, Is.EqualTo([(bounds, true)]));
        Assert.That(context.Images.Single().Source, Is.SameAs(image));
        Assert.That(context.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(0, 14, 16, 4)),
            "The partial clip must not move or crop the drawing's full aspect-fit raster destination.");
    }

    [Test]
    public void FrameReplayRejectsBoundsAndClipThatAreSeparatelyVisibleButHaveNoCommonDamage()
    {
        var label = new Label { Text = "No common damage", Foreground = Ink };
        var bounds = new LogicalBounds(0, 0, 10, 10);
        var clip = new LogicalBounds(12, 0, 10, 10);
        var viewport = new LogicalBounds(5, 0, 15, 10);
        Assert.That(bounds.Intersects(viewport), Is.True);
        Assert.That(clip.Intersects(viewport), Is.True);

        using var coordinator = new ControlCoordinator([new ControlPlacement(label, bounds, clip)], null, static () => { });
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();

        int replayed = frame.DrawClipped(context, viewport, 0, 0, null);

        Assert.That(replayed, Is.Zero);
        Assert.That(context.Texts, Is.Empty);
        Assert.That(context.Fills, Is.Empty);
        Assert.That(context.BeginControlCalls, Is.Empty);
    }

    [TestCase(10, 2, 10, 6)]
    [TestCase(2, 10, 6, 10)]
    [TestCase(11, 2, 6, 6)]
    [TestCase(2, 11, 6, 6)]
    public void FrameReplayRejectsTouchingOrOneAxisDisjointClips(double clipX, double clipY, double clipWidth, double clipHeight)
    {
        var label = new Label { Text = "No drawable area", Foreground = Ink };
        var bounds = new LogicalBounds(0, 0, 10, 10);
        var clip = new LogicalBounds(clipX, clipY, clipWidth, clipHeight);
        var viewport = new LogicalBounds(-10, -10, 40, 40);
        using var coordinator = new ControlCoordinator([new ControlPlacement(label, bounds, clip)], null, static () => { });
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();

        int replayed = frame.DrawClipped(context, viewport, 0, 0, null);

        Assert.That(replayed, Is.Zero);
        Assert.That(context.Texts, Is.Empty);
        Assert.That(context.Fills, Is.Empty);
        Assert.That(context.BeginControlCalls, Is.Empty);
    }

    [Test]
    public void FrameReplayStillDrawsCapturedControlsWhenForceDrawBypassesEmptyDamage()
    {
        var label = new Label { Text = "Forced", Foreground = Ink, ForceDrawWhenOffscreen = true };
        var bounds = new LogicalBounds(40, 50, 30, 12);
        using var coordinator = new ControlCoordinator([new ControlPlacement(label, bounds)], null, static () => { });
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();

        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 10, 10), 0, 0,
            new LogicalBounds(0, 0, 5, 5));

        Assert.That(replayed, Is.EqualTo(1));
        Assert.That(context.Texts.Select(text => text.Text), Is.EqualTo(["Forced"]));
    }

    [Test]
    public void BlockChartAndDropDownReplayTranslucentBackgroundOnceWithTheirContent()
    {
        var background = new RgbaColor(38, 72, 106, 128);
        var chart = new BarChart(10);
        chart.SetBars([new BarChartBar("Series", 7)]);
        SetBlockAppearance(chart, background);
        var choices = new DropDownList([new DropDownOption("Choice", "choice")], selectedIndex: 0);
        SetBlockAppearance(choices, background);
        var root = new UiRoot();
        root.Add(chart);
        root.Add(choices);
        var viewport = new LogicalBounds(0, 0, 240, 220);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();

        var chartCapture = frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, chart));
        var choiceCapture = frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, choices));
        Assert.That(((BarChartDrawing)chartCapture.Drawing!).Background, Is.Null);
        Assert.That(((DropDownListDrawing)choiceCapture.Drawing!).BackgroundColor, Is.Null);
        var context = new RecordingContext();
        frame.Draw(context, viewport);

        Assert.That(context.Rounded.Count(item => item.Background == background), Is.EqualTo(2));
        Assert.That(context.Fills.Count(item => item.Colour == new RgbColor(background.R, background.G, background.B)), Is.Zero,
            "The shared block decoration owns each translucent face; content must not paint it again.");
        Assert.That(context.Texts.Select(item => item.Text), Does.Contain("Series"));
        Assert.That(context.Texts.Select(item => item.Text), Does.Contain("Choice"));
        BarChartDrawing chartDrawing = (BarChartDrawing)chartCapture.Drawing!;
        DropDownListDrawing choiceDrawing = (DropDownListDrawing)choiceCapture.Drawing!;
        LogicalBounds chartScope = new(chartCapture.Bounds.X + chartCapture.ContentBounds.X,
            chartCapture.Bounds.Y + chartCapture.ContentBounds.Y, chartCapture.ContentBounds.Width, chartCapture.ContentBounds.Height);
        LogicalBounds choiceScope = new(choiceCapture.Bounds.X + choiceCapture.ContentBounds.X,
            choiceCapture.Bounds.Y + choiceCapture.ContentBounds.Y, choiceCapture.ContentBounds.Width, choiceCapture.ContentBounds.Height);
        Assert.That(context.ScopedFills.Count(fill => fill.ScopeBounds == chartScope &&
            fill.Colour == chartDrawing.SeriesColour && fill.Bounds.Width > 0 && fill.Bounds.Height > 0), Is.EqualTo(1),
            "The chart content scope must retain the captured bar series as well as its axis and label.");
        var dropdownArrow = context.ScopedFills.Where(fill => fill.ScopeBounds == choiceScope &&
                fill.Colour == choiceDrawing.Foreground && fill.Bounds.X >= choiceCapture.ContentBounds.Width - 18 &&
                fill.Bounds.Y > 0 && fill.Bounds.Height == 1)
            .Select(fill => fill.Bounds).ToArray();
        Assert.That(dropdownArrow, Has.Length.EqualTo(4), "The dropdown content scope must retain all four arrow rows.");
        Assert.That(dropdownArrow.Select(fill => fill.Y), Is.EqualTo(
            Enumerable.Range(0, 4).Select(row => choiceCapture.ContentBounds.Height / 2d + (row - 1.5))));

        var legacyChart = (BarChartDrawing)chart.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: false));
        var legacyChoice = (DropDownListDrawing)choices.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: false));
        Assert.That(legacyChart.Background, Is.EqualTo(background));
        Assert.That(legacyChoice.BackgroundColor, Is.EqualTo(background));
        var legacyChartContext = new RecordingContext();
        legacyChart.Draw(legacyChartContext, chartCapture.ContentBounds.Width, chartCapture.ContentBounds.Height);
        var legacyChoiceContext = new RecordingContext();
        legacyChoice.Draw(legacyChoiceContext, choiceCapture.ContentBounds.Width, choiceCapture.ContentBounds.Height);

        Assert.That(legacyChartContext.RgbaFills, Is.EqualTo([(
            new LogicalBounds(0, 0, chartCapture.ContentBounds.Width, chartCapture.ContentBounds.Height), background)]));
        Assert.That(legacyChoiceContext.RgbaFills, Is.EqualTo([(
            new LogicalBounds(0, 0, choiceCapture.ContentBounds.Width, choiceCapture.ContentBounds.Height), background)]));
        Assert.That(legacyChartContext.Texts.Select(text => text.Text), Does.Contain("Series"));
        Assert.That(legacyChartContext.Fills.Count(fill => fill.Colour == legacyChart.SeriesColour &&
            fill.Bounds.Width > 0 && fill.Bounds.Height > 0), Is.EqualTo(1));
        Assert.That(legacyChoiceContext.Texts.Select(text => text.Text), Does.Contain("Choice"));
        Assert.That(legacyChoiceContext.Fills.Count(fill => fill.Colour == legacyChoice.Foreground &&
            fill.Bounds.X >= choiceCapture.ContentBounds.Width - 18 && fill.Bounds.Y > 0 && fill.Bounds.Height == 1),
            Is.EqualTo(4), "The legacy dropdown capture must retain each arrow row as well as its background and caption.");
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
        internal List<(LogicalBounds Bounds, RgbaColor Colour)> RgbaFills { get; } = [];
        internal List<(LogicalBounds Bounds, LogicalBounds ScopeBounds, RgbColor Colour, int ScopeIndex)> ScopedFills { get; } = [];
        internal List<(string Text, LogicalBounds Bounds, TextAlignment Alignment, bool VerticalCenter)> Texts { get; } = [];
        internal List<(DecodedRasterImage Source, LogicalBounds Bounds)> Images { get; } = [];
        internal List<(LogicalBounds Bounds, double Radius, RgbaColor? Background, double BorderWidth, RgbColor? BorderColour)> Rounded { get; } = [];
        internal List<(LogicalBounds Bounds, LogicalBounds Clip)> Scopes { get; } = [];
        internal List<(LogicalBounds Bounds, bool HasExplicitClip)> BeginControlCalls { get; } = [];
        internal List<(string Kind, string? Text)> Operations { get; } = [];
        internal List<(PreparedTextLayout Layout, IReadOnlyList<RgbColor> Palette, IReadOnlyList<bool> VisibleOwners, LogicalBounds Bounds)> InlinePrepared { get; } = [];
        public bool SupportsRasterImages { get; init; }

        public IDisposable BeginControl(LogicalBounds bounds)
        {
            EnterScope(bounds);
            Scopes.Add((bounds, bounds));
            BeginControlCalls.Add((bounds, false));
            return new Scope(this);
        }
        public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip)
        {
            EnterScope(bounds);
            Scopes.Add((bounds, clip));
            BeginControlCalls.Add((bounds, true));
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
        public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
        {
            RgbaFills.Add((bounds, colour));
            if (colour.A != 0) FillRectangle(bounds, new RgbColor(colour.R, colour.G, colour.B));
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

    private static void SetBlockAppearance(Control control, RgbaColor background)
    {
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        control.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
        control.LocalStyle.Set(StyleProperties.BorderRadius, 4d);
    }
}
