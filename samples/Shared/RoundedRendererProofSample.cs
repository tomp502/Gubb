using System.Diagnostics;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class RoundedRendererProofSample
{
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
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(360)))),
            TextBoxRule("#rounded-selection", 24, true),
            TextBoxRule("#square-selection", 104, false)
        ])]);

        Surface.Id = "proof-surface";
        Root.AddChild(Surface);
        Root.AddChild(RoundedSelection);
        Root.AddChild(SquareSelection);
    }

    private static TextBox CreateSelectedTextBox(string id)
    {
        const string selectedSpaces = "                    ";
        var textBox = new TextBox { Id = id, Text = selectedSpaces };
        textBox.Select(0, selectedSpaces.Length);
        return textBox;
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

    internal sealed class ProofSurface : CustomControl
    {
        internal static readonly RgbColor Canvas = new(24, 24, 24);
        internal static readonly RgbColor Fill = new(32, 48, 64);
        internal static readonly RgbColor Outline = new(224, 56, 48);
        internal static readonly RgbColor Accent = new(40, 200, 96);
        internal static readonly RgbColor Contrast = new(40, 110, 230);
        internal static readonly RgbColor Motion = new(5, 122, 209);

        private static readonly LogicalBounds Normal = new(24, 24, 220, 140);
        private static readonly LogicalBounds BottomOnly = new(280, 24, 220, 140);
        private static readonly LogicalBounds ContrastBottom = new(24, 200, 220, 140);
        private static readonly LogicalBounds MotionArea = new(280, 200, 220, 70);
        private static readonly LogicalBounds UnfilledBottomOnly = new(280, 276, 220, 76);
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
