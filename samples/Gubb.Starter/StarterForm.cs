using Gubb.Hosting;

namespace Gubb.Starter;

internal sealed class StarterForm : UiForm
{
    private int _count;

    internal StarterForm()
        : base("GubbStarter.Form.gubb", new UiWindowOptions("Gubb starter", 360, 180))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var controls = new StarterControls(Instance);
        _count = 7;
        controls.Count.Text = $"Count: {_count}";
        controls.Increment.Click += (_, _) => controls.Count.Text = $"Count: {++_count}";
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
