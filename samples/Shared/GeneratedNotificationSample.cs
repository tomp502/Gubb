using System.Threading;
using System.Threading.Tasks;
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
    private Label? _result;
    private readonly Button _change = new("Change generated property");
    private readonly Button _assignEqual = new("Assign the same value");
    private readonly Button _setNull = new("Set null");
    private readonly Button _reenter = new("Trigger nested change");
    private Button? _save;
    private Button? _finish;
    private readonly IDisposable _binding;
    private readonly bool _testProof;
    private int _changeNumber;
    private int _reenterNumber;
    private bool _reenterNext;

    internal UiRoot Root => _root;
    internal IDisposable BindingLifetime => _binding;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal GeneratedNotificationSample(bool testProof = false)
    {
        _testProof = testProof;
        _value.Id = "notify-name";
        _change.Id = "notify-change";
        _model.PropertyChanged += (_, args) =>
        {
            Console.WriteLine($"PropertyChanged: {args.PropertyName}");
            if (_result is not null)
                _result.Text = _model.ProofText;
            if (args.PropertyName == nameof(GeneratedNameModel.FirstName) && _reenterNext)
            {
                _reenterNext = false;
                _model.Trigger = !_model.Trigger;
            }
        };
        _root.AddChild(_value);
        _root.AddChild(_status);
        _root.AddChild(_change);
        _root.AddChild(_assignEqual);
        _root.AddChild(_setNull);
        _root.AddChild(_reenter);
        _binding = UiBinding.BindOneWay(_value, _model, nameof(GeneratedNameModel.FullName),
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
            if (_testProof)
            {
                _result = new Label { Id = "notify-result", Text = _model.ProofText };
                _root.AddChild(_result);
                _save = new Button("Save") { Id = "notify-save", Command = _model.SaveCommand };
                _finish = new Button("Finish") { Id = "notify-finish" };
                _root.AddChild(_save);
                _root.AddChild(_finish);
                _finish.Click += (_, _) => _model.FinishSave();
            }
            InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 220));
            if (!_testProof)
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
        var placements = new List<ControlPlacement>
        {
            new ControlPlacement(_value, new LogicalBounds(24, 22, width, 34)),
            new ControlPlacement(_status, new LogicalBounds(24, 64, width, 42)),
            new ControlPlacement(_change, new LogicalBounds(24, 118, buttonWidth, 38)),
            new ControlPlacement(_assignEqual, new LogicalBounds(34 + buttonWidth, 118, buttonWidth, 38)),
            new ControlPlacement(_setNull, new LogicalBounds(44 + 2 * buttonWidth, 118, buttonWidth, 38)),
            new ControlPlacement(_reenter, new LogicalBounds(24, 166, buttonWidth, 38))
        };
        if (_testProof)
        {
            placements.Add(new ControlPlacement(_result!, new LogicalBounds(24, 210, width, 24)));
            placements.Add(new ControlPlacement(_save!, new LogicalBounds(34 + buttonWidth, 166, buttonWidth, 38)));
            placements.Add(new ControlPlacement(_finish!, new LogicalBounds(44 + 2 * buttonWidth, 166, buttonWidth, 38)));
        }
        return Array.AsReadOnly(placements.ToArray());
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
    internal partial string SavedText { get; set; } = "Ada Lovelace";

    [Notify]
    internal partial int SaveCount { get; set; }

    internal bool IsDirty => FullName != SavedText;

    internal string ProofText => $"{(IsSaveRunning ? "Saving" : "Idle")} | {SaveCount} | {SavedText} | {(IsDirty ? "dirty" : "clean")}";

    [Command]
    internal async Task Save()
    {
        string textAtStart = FullName;
        int threadAtStart = Environment.CurrentManagedThreadId;
        SaveCount++;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingSave = completion;
        await completion.Task;

        if (Environment.CurrentManagedThreadId != threadAtStart)
            throw new InvalidOperationException("The generated Save command did not resume on its UI thread.");

        SavedText = textAtStart;
        _pendingSave = null;
    }

    private TaskCompletionSource? _pendingSave;

    internal void FinishSave()
    {
        TaskCompletionSource? completion = _pendingSave;
        if (completion is null)
            return;

        ThreadPool.QueueUserWorkItem(static state => ((TaskCompletionSource)state!).TrySetResult(), completion);
    }

    [Notify]
    internal partial bool Trigger { get; set; }
}
