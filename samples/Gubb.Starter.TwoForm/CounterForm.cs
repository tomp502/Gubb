using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Starter.TwoForm;

internal sealed class CounterForm : UiForm
{
    private int _count;
    private readonly OwnerCloseAttempts _ownerCloseAttempts = new();

    internal CounterForm()
        : base("GubbStarter.TwoForm.Counter.gubb", new UiWindowOptions("Counter form", 680, 500))
    {
    }

    protected override void OnLoad(UiWindow window)
    {
        Label count = GetControl<Label>("count");
        Button increment = GetControl<Button>("increment");
        Label message = GetControl<Label>("message");
        Button openOwned = GetControl<Button>("open-owned");
        Button openIndependent = GetControl<Button>("open-independent");
        Button openFailing = GetControl<Button>("open-failing");
        increment.Click += (_, _) => count.Text = $"Count: {++_count}";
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
