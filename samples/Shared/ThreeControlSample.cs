using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Playground;

internal sealed class ThreeControlSample
{
    internal Button Button { get; }
    internal IReadOnlyList<ControlPlacement> Placements { get; }

    internal ThreeControlSample(bool demonstrateFonts = false)
    {
        var label = new Label
        {
            Text = "Hello from Gubb (click or Tab to the button, then Space)",
            FontSize = 22
        };
        var rectangle = new Rectangle { Colour = new RgbColor(40, 100, 180) };
        Button = new Button("Toggle label and colour");
        bool changed = false;
        Button.Click += (_, _) =>
        {
            if (demonstrateFonts)
            {
                int state = (_fontState + 1) % 4;
                _fontState = state;
                changed = state != 0;
                label.FontFamily = state switch { 1 => "Arial", 2 => string.Empty, 3 => "Gubb Missing Font 77", _ => null };
                label.FontSize = state is 1 or 2 or 3 ? 30 : 22;
                label.Text = state switch
                {
                    1 => "Arial, 30 px",
                    2 => "Empty family: system UI at 30 px",
                    3 => "Missing family: system UI at 30 px",
                    _ => "Default family, 22 px"
                };
            }
            else
            {
                changed = !changed;
                label.Text = changed ? "Button activated - activate again to reset" : "Hello from Gubb (click or press Space)";
            }
            rectangle.Colour = changed ? new RgbColor(220, 100, 40) : new RgbColor(40, 100, 180);
        };
        Placements = Array.AsReadOnly<ControlPlacement>(
        [
            new(label, new LogicalBounds(24, 24, 720, 40)),
            new(rectangle, new LogicalBounds(24, 88, 280, 100)),
            new(Button, new LogicalBounds(24, 216, 280, 48))
        ]);
    }

    private int _fontState;
}
