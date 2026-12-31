using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Starter.TwoForm;

internal sealed class CounterForm : UiForm
{
    private int _count;
    private readonly OwnerCloseAttempts _ownerCloseAttempts = new();

    internal CounterForm()
        : base("CounterForm.gubb", new UiWindowOptions("Counter form", 680, 500))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        var controls = new CounterControls(Instance);
        Label count = controls.Count;
        Button increment = controls.Increment;
        Label message = controls.Message;
        Button openOwned = controls.OpenOwned;
        Button openIndependent = controls.OpenIndependent;
        Button openFailing = controls.OpenFailing;

        increment.Click += (_, _) =>
        {
            _count++;
            count.Text = $"Count: {_count}";
        };

        openOwned.Click += (_, _) =>
        {
            window.OpenForm(new StatusForm(window, _ownerCloseAttempts,
                () => message.Text = "Status vetoed the first close. Close Counter again to retry."));
            message.Text = "Opened owned Status.";
        };
        openIndependent.Click += (_, _) =>
        {
            window.OpenForm(new StatusForm());
            message.Text = "Opened independent Status.";
        };
        openFailing.Click += (_, _) =>
        {
            try
            {
                window.OpenForm(new StatusForm(window, failOnLoad: true));
            }
            catch (StatusStartupFailureException)
            {
                message.Text = "Caught deliberate OnLoad failure. Other actions remain available.";
            }
        };
        window.CloseRequested += (_, _) => _ownerCloseAttempts.MarkAttempt();
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}

internal sealed class OwnerCloseAttempts
{
    internal int Generation { get; private set; }
    internal void MarkAttempt() => Generation++;
}
