using Gubb.Controls;
using Gubb.Notifications;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class GeneratedNotificationSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly GeneratedNameModel _model = new();
    private readonly Label _value = new() { FontSize = 22 };
    private readonly Label _status = new();
    private readonly Button _change = new("Change generated property");
    private readonly Button _assignEqual = new("Assign the same value");
    private readonly Button _setNull = new("Set null");
    private readonly Button _reenter = new("Trigger nested change");
    private readonly SampleLabelBinding<GeneratedNameModel> _binding;
    private int _changeNumber;
    private int _reenterNumber;
    private bool _reenterNext;

    internal UiRoot Root => _root;
    internal IDisposable BindingLifetime => _binding;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal GeneratedNotificationSample()
    {
        _model.PropertyChanged += (_, args) =>
        {
            Console.WriteLine($"PropertyChanged: {args.PropertyName}");
            if (args.PropertyName == nameof(GeneratedNameModel.FirstName) && _reenterNext)
            {
                _reenterNext = false;
                _model.Trigger = !_model.Trigger;
            }
        };
        _root.Add(_value);
        _root.Add(_status);
        _root.Add(_change);
        _root.Add(_assignEqual);
        _root.Add(_setNull);
        _root.Add(_reenter);
        _binding = new SampleLabelBinding<GeneratedNameModel>(_value, _model, nameof(GeneratedNameModel.FullName),
            model => model.FullName ?? string.Empty,
            (target, value) => target.Text = value);
        try
        {
            _change.Click += (_, _) =>
            {
                _changeNumber++;
                if (_changeNumber % 2 == 0) _model.FirstName = $"Ada {_changeNumber}";
                else _model.LastName = $"Lovelace {_changeNumber}";
                _status.Text = "The generated setter changed the model and raised PropertyChanged.";
            };
            _assignEqual.Click += (_, _) =>
            {
                _model.FirstName = _model.FirstName;
                _status.Text = "The generated equality guard skipped assignment and notification.";
            };
            _setNull.Click += (_, _) =>
            {
                _model.FirstName = null;
                _status.Text = $"FirstName is null; FullName is now '{_model.FullName}'.";
            };
            _reenter.Click += (_, _) =>
            {
                _reenterNext = true;
                _model.FirstName = $"Re-entered {_reenterNumber++}";
                _status.Text = "FirstName changed Trigger re-entrantly; inspect the trace for outer FullName notifications.";
            };
            InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 220));
            _status.Text = $"Initial transfer: {_value.Text}; summary: {_model.Summary}.";
        }
        catch (Exception setupError)
        {
            try { Dispose(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException("Notification sample setup and cleanup both failed.", setupError, cleanupError);
            }
            throw;
        }
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double width = Math.Max(1, viewport.Width - 48);
        double buttonWidth = Math.Max(1, (width - 20) / 3);
        return Array.AsReadOnly(new[]
        {
            new ControlPlacement(_value, new LogicalBounds(24, 22, width, 34)),
            new ControlPlacement(_status, new LogicalBounds(24, 64, width, 42)),
            new ControlPlacement(_change, new LogicalBounds(24, 118, buttonWidth, 38)),
            new ControlPlacement(_assignEqual, new LogicalBounds(34 + buttonWidth, 118, buttonWidth, 38)),
            new ControlPlacement(_setNull, new LogicalBounds(44 + 2 * buttonWidth, 118, buttonWidth, 38)),
            new ControlPlacement(_reenter, new LogicalBounds(24, 166, buttonWidth, 38))
        });
    }

    public void Dispose()
    {
        Exception? error = null;
        try { _binding.Dispose(); }
        catch (Exception failure) { error = failure; }
        try { _root.Dispose(); }
        catch (Exception failure) { error = error is null ? failure : new AggregateException(error, failure); }
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

}

[NotifyChanges]
internal partial class GeneratedNameModel
{
    [Notify]
    internal partial string? FirstName { get; set; } = "Ada";

    [Notify]
    internal partial string? LastName { get; set; } = "Lovelace";

    [DependsOn(nameof(FirstName), nameof(LastName))]
    internal string FullName => $"{FirstName} {LastName}".Trim();

    [DependsOn(nameof(FirstName), nameof(FullName))]
    internal string Summary => $"Person: {FullName}; first: {FirstName}";

    [DependsOn(nameof(FirstName))]
    internal string Constant => "unchanged result";

    [Notify]
    internal partial bool Trigger { get; set; }
}
