using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Starter.TwoForm;

internal sealed class StatusForm : UiForm
{
    private readonly OwnerCloseAttempts? _ownerCloseAttempts;
    private readonly int _ownerCloseGeneration;
    private readonly Action? _ownerVetoedClose;
    private readonly bool _failOnLoad;
    private bool _hasVetoedOwnerClose;

    internal StatusForm(UiWindow? owner = null, OwnerCloseAttempts? ownerCloseAttempts = null,
        Action? ownerVetoedClose = null, bool failOnLoad = false)
        : base("GubbStarter.TwoForm.Status.gubb", new UiWindowOptions("Status form", 420, 260, owner))
    {
        _ownerCloseAttempts = ownerCloseAttempts;
        _ownerCloseGeneration = ownerCloseAttempts?.Generation ?? 0;
        _ownerVetoedClose = ownerVetoedClose;
        _failOnLoad = failOnLoad;
    }

    protected override void OnLoad(UiWindow window)
    {
        if (_failOnLoad) throw new StatusStartupFailureException("the sample requested a failure from Status.OnLoad");

        var controls = new StatusControls(Instance);
        Label status = controls.Status;
        status.Text = "OnLoad ran before the first frame.";
        controls.Action.Click += (_, _) => status.Text = "Status action ran.";

        if (_ownerCloseAttempts is null) return;
        window.CloseRequested += (_, args) =>
        {
            if (_ownerCloseAttempts.Generation == _ownerCloseGeneration) return;
            if (_hasVetoedOwnerClose) return;
            _hasVetoedOwnerClose = true;
            _ownerVetoedClose?.Invoke();
            status.Text = "First owner-close was vetoed. Close the owner again to retry.";
            args.Cancel = true;
        };
    }
}

internal sealed class StatusStartupFailureException(string message) : Exception(message) { }
