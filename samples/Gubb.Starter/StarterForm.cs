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
        // Instance is the loaded form root. StarterControls looks up its controls by ID.
        var controls = new StarterControls(Instance);
        _count = 7;
        controls.Count.Text = $"Count: {_count}";
        controls.Increment.Click += (_, _) =>
        {
            _count++;
            controls.Count.Text = $"Count: {_count}";
        };

        // UiPilot is optional. Own disposes the connection when this form's content is released.
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
