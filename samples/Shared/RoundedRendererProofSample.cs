using System.Diagnostics;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;
using Gubb.Styling;

namespace Gubb.Playground.Shared;

internal sealed class RoundedRendererProofSample
{
    internal ProofSurface Surface { get; } = new();
    internal UiRoot Root { get; } = new();

    internal RoundedRendererProofSample() => Root.AddChild(Surface);

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport) =>
        [new ControlPlacement(Surface, new LogicalBounds(0, 0, Math.Min(560, viewport.Width), Math.Min(360, viewport.Height)))];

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
            drawing.DrawRoundedBox(Normal, 32, new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, Outline, null);
            drawing.DrawRoundedBox(BottomOnly, 32, new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, null, Accent);
            drawing.DrawRoundedBox(ContrastBottom, 32, new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, Outline, Contrast);
            drawing.DrawRoundedBox(UnfilledBottomOnly, 38, null, 10, null, Accent);
            drawing.DrawRoundedBox(new LogicalBounds(510, 80, 36, 36), 16,
                new RgbaColor(Fill.R, Fill.G, Fill.B, 255), 10, Outline, Contrast);
            drawing.DrawRoundedBox(new LogicalBounds(510, 24, 36, 36), 6, new RgbaColor(204, 114, 54, 85), 0, null, null);

            drawing.FillRectangle(MotionArea, Fill);
            if (_firstPaintTimestamp == 0) _firstPaintTimestamp = input.PaintTimestamp;
            double seconds = Stopwatch.GetElapsedTime(_firstPaintTimestamp, input.PaintTimestamp).TotalSeconds;
            double phase = seconds / 2 % 1;
            int travel = Math.Max(0, (int)MotionArea.Width - 20);
            drawing.FillRectangle(new LogicalBounds(MotionArea.X + phase * travel, MotionArea.Y + 26, 16, 18), Motion);
            drawing.RequestNextFrame();
        }
    }
}
