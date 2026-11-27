using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Playground;

internal sealed class ResponsiveFormSample
{
    internal Label Echo { get; }

    internal TextBox TextBox { get; }
    internal Button ReadButton { get; }
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal ResponsiveFormSample(string? identity = null)
    {
        string prefix = identity is null ? "" : $"{identity}: ";
        TextBox = new TextBox { Text = $"{prefix}Type printable ASCII, then click Read" };
        ReadButton = new Button("Read Text");
        Echo = new Label
        {
            Text = $"{prefix}Click Read to copy the current Text value here.",
            FontSize = 18
        };
        ReadButton.Click += (_, _) => Echo.Text = TextBox.Text;
        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double textWidth = Math.Max(0, viewport.Width - 48 - 24 - 220);
        return Array.AsReadOnly<ControlPlacement>(
        [
            new(TextBox, new LogicalBounds(24, 24, textWidth, 52)),
            new(ReadButton, new LogicalBounds(48 + textWidth, 26, 220, 48)),
            new(Echo, new LogicalBounds(24, 100, Math.Max(0, viewport.Width - 48), 48))
        ]);
    }
}
