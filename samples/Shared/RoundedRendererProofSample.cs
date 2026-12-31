using System.Diagnostics;
using System.Text;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class RoundedRendererProofSample
{
    private static readonly IconImage OrientationImage = SvgImage.LoadSvg(Encoding.UTF8.GetBytes("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 8 4">
          <path fill="#e050a0" d="M0 0h4v4H0z" />
          <path fill="#28c860" d="M4 0h4v4H4z" />
        </svg>
        """));

    internal ProofBackdrop Backdrop { get; } = new();
    internal ProofSurface Surface { get; } = new();
    internal UiRoot Root { get; } = new();
    internal TextBox RoundedSelection { get; } = CreateSelectedTextBox("rounded-selection");
    internal TextBox SquareSelection { get; } = CreateSelectedTextBox("square-selection");

    internal RoundedRendererProofSample()
    {
        Root.SetStyleSheets([new StyleSheet([
            new StyleRule("#proof-surface",
                new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display, StyleValue<LayoutDisplay>.From(LayoutDisplay.Block)),
                new StyleDeclaration<PositionMode>(LayoutProperties.Position, StyleValue<PositionMode>.From(PositionMode.Absolute)),
                new StyleDeclaration<LayoutInset>(LayoutProperties.Left, StyleValue<LayoutInset>.From(LayoutInset.Pixels(0))),
                new StyleDeclaration<LayoutInset>(LayoutProperties.Top, StyleValue<LayoutInset>.From(LayoutInset.Pixels(0))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(560))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(360))),
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new RgbaColor(248, 248, 248, 255))),
                new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(16))),
            new StyleRule("#proof-backdrop",
                new StyleDeclaration<PositionMode>(LayoutProperties.Position, StyleValue<PositionMode>.From(PositionMode.Absolute)),
                new StyleDeclaration<LayoutInset>(LayoutProperties.Left, StyleValue<LayoutInset>.From(LayoutInset.Pixels(0))),
                new StyleDeclaration<LayoutInset>(LayoutProperties.Top, StyleValue<LayoutInset>.From(LayoutInset.Pixels(0))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(760))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(540)))),
            TextBoxRule("#rounded-selection", 24, true),
            TextBoxRule("#square-selection", 104, false)
        ])]);

        Backdrop.Id = "proof-backdrop";
        Surface.Id = "proof-surface";
        Root.AddChild(Backdrop);
        Root.AddChild(Surface);
        Root.AddChild(RoundedSelection);
        Root.AddChild(SquareSelection);
        Root.AddChild(CreateGradientSwatch("ellipse-gradient", 24,
            new CssGradient(CssGradientKind.Ellipse, .35, .6,
            [
                new(0, new RgbaColor(255, 255, 255, 255)),
                new(.15, new RgbaColor(255, 255, 255, 255)),
                new(.65, new RgbaColor(220, 50, 20, 255))
            ])));
        Root.AddChild(CreateGradientSwatch("linear-gradient", 280,
            CssGradient.Linear(45,
            [
                new(0, new RgbaColor(80, 160, 200, 255)),
                new(.25, new RgbaColor(70, 90, 60, 255)),
                new(.5, new RgbaColor(20, 40, 80, 255)),
                new(1, new RgbaColor(220, 180, 120, 255))
            ])));

        RgbaColor linearStart = new(240, 72, 36, 255);
        RgbaColor linearEnd = new(32, 128, 240, 255);
        CssGradient linearGradient = CssGradient.Linear(90,
        [
            new(0, linearStart),
            new(1, linearEnd)
        ]);
        // The repeated stop makes the matching reference decline GpuGradient and use CPU rasterisation.
        CssGradient linearReference = CssGradient.Linear(90,
        [
            new(0, linearStart),
            new(0, linearStart),
            new(1, linearEnd)
        ]);
        Root.AddChild(CreateGradientSwatch("gradient-fast-linear", 512, linearGradient,
            top: 376, width: 96, height: 56, radius: 14.25));
        Root.AddChild(CreateGradientSwatch("gradient-cpu-linear", 624, linearReference,
            top: 376, width: 96, height: 56, radius: 14.25));

        RgbaColor radialStart = new(250, 208, 52, 255);
        RgbaColor radialEnd = new(48, 64, 208, 255);
        CssGradient radialGradient = new(CssGradientKind.Ellipse, .5, .5,
        [
            new(0, radialStart),
            new(1, radialEnd)
        ]);
        // Keep the same fallback condition for the centred radial reference.
        CssGradient radialReference = new(CssGradientKind.Ellipse, .5, .5,
        [
            new(0, radialStart),
            new(0, radialStart),
            new(1, radialEnd)
        ]);
        Root.AddChild(CreateGradientSwatch("gradient-fast-radial", 512, radialGradient,
            top: 440, width: 96, height: 56, radius: 14.25));
        Root.AddChild(CreateGradientSwatch("gradient-cpu-radial", 624, radialReference,
            top: 440, width: 96, height: 56, radius: 14.25));
    }

    private static TextBox CreateSelectedTextBox(string id)
    {
        const string selectedSpaces = "                    ";
        var textBox = new TextBox { Id = id, Text = selectedSpaces };
        textBox.Select(0, selectedSpaces.Length);
        return textBox;
    }

    private static Label CreateGradientSwatch(string id, double left, CssGradient gradient,
        double top = 376, double width = 200, double height = 100, double radius = 0)
    {
        var swatch = new Label { Id = id };
        swatch.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        swatch.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        swatch.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(left));
        swatch.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(top));
        swatch.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        swatch.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        swatch.LocalStyle.Set(StyleProperties.BackgroundImage, gradient);
        if (radius != 0) swatch.LocalStyle.Set(StyleProperties.BorderRadius, radius);
        return swatch;
    }

    private static StyleRule TextBoxRule(string selector, double left, bool rounded) =>
        new(selector,
            new StyleDeclaration<PositionMode>(LayoutProperties.Position, StyleValue<PositionMode>.From(PositionMode.Absolute)),
            new StyleDeclaration<LayoutInset>(LayoutProperties.Left, StyleValue<LayoutInset>.From(LayoutInset.Pixels(left))),
            new StyleDeclaration<LayoutInset>(LayoutProperties.Top, StyleValue<LayoutInset>.From(LayoutInset.Pixels(168))),
            new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(60))),
            new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(12))),
            new StyleDeclaration<LayoutBoxSizing>(LayoutProperties.BoxSizing, StyleValue<LayoutBoxSizing>.From(LayoutBoxSizing.BorderBox)),
            new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(rounded ? 0.4 : 0)),
            new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(rounded ? 0.4 : 0)),
            new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(rounded ? 0.4 : 0)),
            new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(rounded ? 0.4 : 0)),
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
            new StyleDeclaration<double>(StyleProperties.BorderRadius, StyleValue<double>.From(rounded ? 2 : 0)),
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(24, 24, 24, 255))),
            new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                StyleValue<ControlAppearance>.From(ControlAppearance.None)),
            new StyleDeclaration<RgbColor>(StyleProperties.TextEditorSelectionBackgroundColor,
                StyleValue<RgbColor>.From(new RgbColor(248, 194, 32))),
            new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(14)));

    internal sealed class ProofBackdrop : CustomControl
    {
        internal static readonly RgbColor Colour = new(80, 16, 80);

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) => new(0, 0, 0);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            drawing.FillRectangle(new LogicalBounds(0, 0, input.ContentBounds.Width, input.ContentBounds.Height), Colour);
    }

    internal sealed class ProofSurface : CustomControl
    {
        internal static readonly RgbColor Canvas = new(24, 24, 24);
        internal static readonly RgbColor Fill = new(32, 48, 64);
        internal static readonly RgbColor Outline = new(224, 56, 48);
        internal static readonly RgbColor Accent = new(40, 200, 96);
        internal static readonly RgbColor Contrast = new(40, 110, 230);
        internal static readonly RgbColor Motion = new(5, 122, 209);
        internal static readonly RgbaColor RouteColour = new(224, 80, 160, 128);
        internal static readonly RgbaColor RouteHighlightColour = new(255, 210, 40, 255);
        internal static readonly RgbaColor ContourColour = new(40, 190, 220, 192);
        internal static readonly RgbaColor DashedColour = new(255, 150, 40, 255);
        internal static readonly RgbaColor TransformedFillColour = new(245, 70, 190, 255);
        internal static readonly RgbColor ImageFirstColour = new(224, 80, 160);
        internal static readonly RgbColor ImageSecondColour = new(40, 200, 96);

        private static readonly LogicalBounds Normal = new(24, 24, 220, 140);
        private static readonly LogicalBounds BottomOnly = new(280, 24, 220, 140);
        private static readonly LogicalBounds ContrastBottom = new(24, 200, 220, 140);
        private static readonly LogicalBounds MotionArea = new(280, 200, 220, 70);
        private static readonly LogicalBounds UnfilledBottomOnly = new(280, 276, 220, 76);
        private static readonly Polyline Route = new([
            new LogicalPoint(200, 174), new LogicalPoint(300, 174),
            new LogicalPoint(300, 190), new LogicalPoint(480, 190)
        ]);
        private static readonly Polyline Contour = new([
            new LogicalPoint(-18, -7), new LogicalPoint(18, -7),
            new LogicalPoint(18, 7), new LogicalPoint(-18, 7)
        ]);
        private static readonly Polyline ContourHole = new([
            new LogicalPoint(-7, -4), new LogicalPoint(-7, 4),
            new LogicalPoint(1, 4), new LogicalPoint(1, -4)
        ]);
        private static readonly Polyline[] Contours = [Contour, ContourHole];
        private static readonly Polyline Dashed = new([
            new LogicalPoint(380, 174), new LogicalPoint(480, 174)
        ]);
        private long _firstPaintTimestamp;

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) => new(0, 0, 0);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            drawing.FillRectangle(new LogicalBounds(0, 0, input.ContentBounds.Width, input.ContentBounds.Height), Canvas);
            drawing.DrawRoundedBox(Normal, 32, new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, Opaque(Outline), null);
            drawing.DrawRoundedBox(BottomOnly, 32, new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, null, Opaque(Accent));
            drawing.DrawRoundedBox(ContrastBottom, 32, new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10,
                Opaque(Outline), Opaque(Contrast));
            drawing.DrawRoundedBox(UnfilledBottomOnly, 38, null, 10, null, Opaque(Accent));
            drawing.DrawRoundedBox(new LogicalBounds(510, 80, 36, 36), 16,
                new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, Opaque(Outline), Opaque(Contrast));
            drawing.DrawRoundedBox(new LogicalBounds(510, 24, 36, 36), 6,
                new RgbaColor(204, 114, 54, 85), 0, null, null);
            drawing.DrawPolyline(Route, 4, RouteColour);
            drawing.DrawLine(new LogicalPoint(380, 190), new LogicalPoint(420, 190), 4, RouteHighlightColour);
            DrawingTransform contourTransform = DrawingTransform.Scale(-1, 1)
                .Then(DrawingTransform.Translation(338, 175));
            drawing.WithTransform(contourTransform, transformed =>
                transformed.FillPolygon(Contours, ContourColour));
            drawing.DrawDashedPolyline(Dashed, 6, DashedColour, 12, 8);

            DrawingTransform textRotation = DrawingTransform.Rotation(90, new LogicalPoint(534, 151));
            drawing.WithTransform(textRotation, transformed =>
                transformed.DrawText("GUB", new LogicalBounds(512, 142, 44, 18)));
            drawing.DrawText("UP", new LogicalBounds(512, 188, 44, 18));

            DrawingTransform imageRotation = DrawingTransform.Rotation(90, new LogicalPoint(534, 219));
            drawing.WithTransform(imageRotation, transformed =>
                transformed.DrawImage(OrientationImage, new LogicalBounds(518, 211, 32, 16)));

            DrawingTransform edgeRotation = DrawingTransform.Rotation(30, new LogicalPoint(560, 314));
            drawing.WithTransform(edgeRotation, transformed =>
                transformed.FillRectangle(new LogicalBounds(548, 302, 24, 24), TransformedFillColour));

            drawing.FillRectangle(MotionArea, Fill);
            if (_firstPaintTimestamp == 0) _firstPaintTimestamp = input.PaintTimestamp;
            double seconds = Stopwatch.GetElapsedTime(_firstPaintTimestamp, input.PaintTimestamp).TotalSeconds;
            double phase = seconds / 2 % 1;
            int travel = Math.Max(0, (int)MotionArea.Width - 20);
            drawing.FillRectangle(new LogicalBounds(MotionArea.X + phase * travel, MotionArea.Y + 26, 16, 18), Motion);
            drawing.RequestNextFrame();
        }

        private static RgbaColor Opaque(RgbColor colour) => new(colour.R, colour.G, colour.B, byte.MaxValue);
    }
}

internal sealed class FocusAlphaOutlineProofSample : IDisposable
{
    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal FocusAlphaOutlineProofSample()
    {
        const string source = """
            <style>
              #proof-canvas { position: relative; width: 560px; height: 360px; background-color: rgb(24, 24, 24); }
              #focus-alpha-textbox { display: block; position: absolute; box-sizing: border-box; left: 280px; top: 170px; width: 160px; height: 24px; }
              #focus-alpha-textbox:focus { outline: 3px solid rgba(210, 80, 30, 0.502); outline-offset: 2px; }
              #focus-alpha-next { display: block; position: absolute; box-sizing: border-box; left: 460px; top: 170px; width: 80px; height: 24px; }
            </style>
            <div id="proof-canvas"><input id="focus-alpha-textbox" type="text"><input id="focus-alpha-next" type="text"></div>
            """;

        _prepared = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile(source, "focus-alpha-outline.html"));
        Root.SetStyleSheets([_prepared.StyleSheet]);
        Root.AddChild(_prepared.Instance);
    }

    public void Dispose() => _prepared.Dispose();
}
