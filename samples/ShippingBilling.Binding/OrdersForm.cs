using Gubb.Hosting;
using Gubb.Shortcuts;
using Gubb.Ui;

namespace ShippingBilling.Binding;

internal sealed class OrdersForm(string? northPhoto, string? southPhoto)
    : UiForm("ShippingBilling.Binding.Orders.gubb", new UiWindowOptions("Orders", 960, 540))
{
    protected override void OnLoad(UiWindow window)
    {
        var controls = new OrdersControls(Instance);
        var model = new OrdersModel(northPhoto, southPhoto);
        var bindings = Own(OrdersView.Bind(Instance, model));

        controls.Save.Click += (_, _) =>
        {
            if (!bindings.TryCommitEdits(out var error))
            {
                model.Status = "Check quantity";
                window.TryFocus(error.Control);
                return;
            }

            model.Status = "Saved";
        };
        controls.Close.Click += (_, _) => window.RequestClose();

        Own(window.RegisterCancelButton(controls.Close));
        Own(Hotkeys.Register(window, new KeyChord(Hotkey.F6), model.MoveSecondOrderToFront));

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null)
            Own(testing);
    }
}
