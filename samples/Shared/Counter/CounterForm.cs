using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Counter;

internal sealed class CounterForm : UiForm
{
    private int _count;

    internal CounterForm(UiFrameMode? frame = null)
        : base("Gubb.Counter.CounterForm.gubb", Options(frame))
    {
    }

    private static UiWindowOptions Options(UiFrameMode? frame) =>
        new("Counter", 360, 180, Frame: frame ?? UiFrameMode.GubbDrawn);

    protected override void OnLoad(UiWindow window)
    {
        Label count = GetControl<Label>("count");
        Button increment = GetControl<Button>("increment");
        _count = 7;
        count.Text = $"Count: {_count}";
        increment.Click += (_, _) => count.Text = $"Count: {++_count}";
        _ = GubbTestHost.ConnectIfRequested(window);
    }
}
