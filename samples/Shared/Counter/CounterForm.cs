using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Counter;

internal sealed class CounterForm : UiForm
{
    private int _count;

    internal CounterForm(UiFrameMode? frame = null)
        : this(frame, CounterAuthoring.Html)
    {
    }

    internal CounterForm(UiFrameMode? frame, CounterAuthoring authoring)
        : base(ResourceName(authoring), Options(frame))
    {
    }

    private static string ResourceName(CounterAuthoring authoring) => authoring switch
    {
        CounterAuthoring.Html => "Gubb.Counter.CounterForm.gubb",
        CounterAuthoring.Xaml => "Gubb.Counter.CounterForm.Xaml.gubb",
        CounterAuthoring.Mixed => "Gubb.Counter.CounterForm.Mixed.gubb",
        _ => throw new ArgumentOutOfRangeException(nameof(authoring))
    };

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

internal enum CounterAuthoring
{
    Html,
    Xaml,
    Mixed
}
