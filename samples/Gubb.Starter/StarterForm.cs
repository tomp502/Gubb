using Gubb.Hosting;

namespace Gubb.Starter;

internal sealed class StarterForm : UiForm
{
    private int _count;

    internal StarterForm()
        : base("Form.gubb", new UiWindowOptions("Gubb starter", 360, 180))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        // Resolve the generated control properties against this loaded form.
        var controls = new StarterControls(Instance);
        _count = 7;
        controls.Count.Text = $"Count: {_count}";
        controls.Increment.Click += (_, _) =>
        {
            _count++;
            controls.Count.Text = $"Count: {_count}";
        };

        // UiPilot connects only when requested and closes with the form.
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
