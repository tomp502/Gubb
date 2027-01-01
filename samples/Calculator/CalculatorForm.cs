using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Calculator;

internal static class CalculatorForm
{
    internal static UiInstance Create(IReadOnlyDictionary<string, EventHandler> handlers)
    {
        var calculator = new UiInstance { Tag = "div" };
        try
        {
            calculator.AddClass("calculator");

            var display = new Label { Id = "display", Text = "0" };
            display.AddClass("display");
            calculator.AddChild(display);

            (string Id, string Caption)[] buttons =
            [
                ("clear", "C"), ("backspace", "Del"), ("sign", "+/-"), ("divide", "÷"),
                ("digit7", "7"), ("digit8", "8"), ("digit9", "9"), ("multiply", "×"),
                ("digit4", "4"), ("digit5", "5"), ("digit6", "6"), ("subtract", "-"),
                ("digit1", "1"), ("digit2", "2"), ("digit3", "3"), ("add", "+"),
                ("digit0", "0"), ("decimal", "."), ("equals", "=")
            ];
            // Each ID is a handler key. For example, digit8 uses the same handler as on-click="digit8" in HTML.
            foreach ((string id, string caption) in buttons)
            {
                var button = new Button(caption) { Id = id };
                button.Click += handlers[id];
                calculator.AddChild(button);
            }

            return calculator;
        }
        catch
        {
            calculator.Dispose();
            throw;
        }
    }
}
