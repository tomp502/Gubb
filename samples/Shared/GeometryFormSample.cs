using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class GeometryFormSample
{
    private readonly Label report = new() { Foreground = RgbColor.White, FontSize = 16 };
    private readonly Button button = new("Clicks: 0");
    private int clicks;

    internal UiRoot Root { get; } = new();
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal GeometryFormSample()
    {
        button.Click += (_, _) => button.Caption = $"Clicks: {++clicks}";
        Root.AddChild(report);
        Root.AddChild(button);
        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double buttonWidth = Math.Min(180, viewport.Width);
        double buttonY = Math.Min(72, Math.Max(0, viewport.Height - 48));
        return Array.AsReadOnly<ControlPlacement>(
        [
            new(report, new LogicalBounds(12, 12, Math.Max(0, viewport.Width - 24), 32)),
            new(button, new LogicalBounds(Math.Max(12, viewport.Width - buttonWidth - 12), buttonY, buttonWidth, 40))
        ]);
    }

    internal void Observe(HostGeometrySnapshot geometry)
    {
        if (!geometry.IsKnown) return;
        report.Text = $"S {geometry.SurfaceBounds.Width:0.##}x{geometry.SurfaceBounds.Height:0.##} " +
            $"C {geometry.ContentBounds.Width:0.##}x{geometry.ContentBounds.Height:0.##} " +
            $"O {geometry.ContentOffsetX:0.##},{geometry.ContentOffsetY:0.##} " +
            $"@{geometry.Scale:0.####} Px {geometry.RequestedPixelWidth}x{geometry.RequestedPixelHeight} r{geometry.Revision}";
    }
}
