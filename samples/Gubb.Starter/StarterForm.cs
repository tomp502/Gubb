using Gubb.Controls;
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
        Label count = GetControl<Label>("count");
        Button increment = GetControl<Button>("increment");
        _count = 7;
        count.Text = $"Count: {_count}";
        increment.Click += (_, _) => count.Text = $"Count: {++_count}";
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
