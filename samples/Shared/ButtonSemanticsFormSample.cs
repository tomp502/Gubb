using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ButtonSemanticsFormSample
{
    private readonly Button _target = new("Activate target") { Id = "button-semantics-target" };
    private readonly Label _count = new() { Id = "button-semantics-click-count", Text = "Clicks: 0" };
    private readonly Label _description = new() { Id = "button-semantics-description", Text = "Description: not inspected" };
    private readonly Button _inspect = new("Inspect") { Id = "button-semantics-inspect" };
    private readonly Button _override = new("Override name") { Id = "button-semantics-override-name" };
    private readonly Button _clear = new("Clear name") { Id = "button-semantics-clear-name" };
    private readonly Button _caption = new("Change caption") { Id = "button-semantics-change-caption" };
    private readonly Button _enabled = new("Toggle enabled") { Id = "button-semantics-toggle-enabled" };
    private readonly Button _invoke = new("Invoke") { Id = "button-semantics-invoke" };
    private UiWindow? _window;
    private int _clicks;
    private bool _alternateCaption;

    internal UiRoot Root { get; } = new();
    internal Button Target => _target;
    internal IReadOnlyList<ControlPlacement> Placements { get; }

    internal ButtonSemanticsFormSample(bool inspectionProof = false)
    {
        _description.FontSize = 14;
        List<ControlPlacement> placements = CreatePlacements().ToList();
        foreach (ControlPlacement placement in placements)
        {
            if (placement.Control is Button button)
            {
                // Manual placements do not use shared gradient drawing.
                button.LocalStyle.Set(StyleProperties.BackgroundImage, null);
            }

            Root.AddChild(placement.Control);
        }

        if (inspectionProof)
        {
            (UiInstance first, IReadOnlyList<ControlPlacement> firstPlacements) =
                CreateAddressEditor("address-editor-first", "Cambridge", 275);
            (UiInstance second, IReadOnlyList<ControlPlacement> secondPlacements) =
                CreateAddressEditor("address-editor-second", "Oxford", 390);
            Root.AddChild(first);
            Root.AddChild(second);
            placements.AddRange(firstPlacements);
            placements.AddRange(secondPlacements);
        }
        _target.Click += (_, _) => { _clicks++; _count.Text = $"Clicks: {_clicks}"; };
        _inspect.Click += (_, _) => Inspect();
        _override.Click += (_, _) => { _target.SetSemanticNameOverride("Application supplied name"); Inspect(); };
        _clear.Click += (_, _) => { _target.SetSemanticNameOverride(null); Inspect(); };
        _caption.Click += (_, _) => { _alternateCaption = !_alternateCaption; _target.Caption = _alternateCaption ? "Alternate target" : "Activate target"; Inspect(); };
        _enabled.Click += (_, _) => { _target.IsEnabled = !_target.IsEnabled; Inspect(); };
        _invoke.Click += (_, _) => { bool accepted = InvokeTarget(); _description.Text = accepted ? "Invoke accepted." : "Invoke refused."; };
        Placements = Array.AsReadOnly(placements.ToArray());
    }

    private IReadOnlyList<ControlPlacement> CreatePlacements() => Array.AsReadOnly(new ControlPlacement[]
        {
            new(_target, new LogicalBounds(24, 48, 240, 40)),
            new(_count, new LogicalBounds(280, 48, 220, 32)),
            new(_description, new LogicalBounds(24, 100, 700, 44)),
            new(_inspect, new LogicalBounds(24, 164, 112, 36)),
            new(_override, new LogicalBounds(144, 164, 152, 36)),
            new(_clear, new LogicalBounds(304, 164, 112, 36)),
            new(_caption, new LogicalBounds(424, 164, 152, 36)),
            new(_enabled, new LogicalBounds(584, 164, 144, 36)),
            new(_invoke, new LogicalBounds(508, 48, 112, 36)),
        });

    private static (UiInstance Instance, IReadOnlyList<ControlPlacement> Placements) CreateAddressEditor(
        string id, string town, double top)
    {
        var instance = new UiInstance { Id = id };
        var streetLabel = new Label { Text = "Street" };
        var streetField = new TextBox { Text = "1 Example Road" };
        var townLabel = new Label { Text = "Town" };
        var townField = new TextBox { Text = town };
        instance.AddChild(streetLabel);
        instance.AddChild(streetField);
        instance.AddChild(townLabel);
        instance.AddChild(townField);
        return (instance, Array.AsReadOnly(new[]
        {
            new ControlPlacement(streetLabel, new LogicalBounds(24, top, 80, 32)),
            new ControlPlacement(streetField, new LogicalBounds(110, top, 220, 32)),
            new ControlPlacement(townLabel, new LogicalBounds(24, top + 40, 80, 32)),
            new ControlPlacement(townField, new LogicalBounds(110, top + 40, 220, 32)),
        }));
    }

    internal void Attach(UiWindow window) => _window = window;
    internal void Detach() => _window = null;

    internal void CancelFirstClose(object? sender, System.ComponentModel.CancelEventArgs args)
    {
        if (_window is null) return;
        _window.CloseRequested -= CancelFirstClose;
        args.Cancel = true;
        _description.Text = "Close cancelled";
    }

    internal bool InvokeTarget()
    {
        bool accepted = _window?.TryInvoke(_target) == true;
        if (!accepted) _description.Text = "Invoke refused: disabled, held input, re-entry, or unavailable target.";
        else _description.Text = "Invoke accepted.";
        return accepted;
    }

    private void Inspect()
    {
        ButtonDescription value = default;
        bool available = _window?.TryDescribe(_target, out value) == true;
        if (!available)
        {
            _description.Text = "Description unavailable.";
            return;
        }
        _description.Text = $"Role={value.Role}; Name=[{value.Name}]; Enabled={value.IsEnabled}; CanInvoke={value.CanInvoke}";
    }
}
