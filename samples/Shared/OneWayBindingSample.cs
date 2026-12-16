using System.ComponentModel;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class OneWayBindingSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly NameModel _first = new("Ada Lovelace");
    private readonly NameModel _second = new("Grace Hopper");
    private readonly Label _value = new() { FontSize = 22 };
    private readonly Label _status = new();
    private readonly Button _change = new("Change current name");
    private readonly Button _replace = new("Replace A / B");
    private readonly Button _mutateInactive = new("Change inactive model");
    private readonly Button _directWrite = new("Write Label.Text directly");
    private readonly Button _notifyNull = new("Notify all (null)");
    private readonly Button _notifyEmpty = new("Notify all (empty)");
    private readonly Button _notifyOther = new("Notify other property");
    private readonly Button _assignEqual = new("Assign equal Name");
    private readonly UiBindingAttachment<NameModel> _binding;
    private NameModel _current;
    private bool _firstIsCurrent = true;
    private int _textWrites;
    private int _changeNumber;

    internal UiRoot Root => _root;
    internal IDisposable BindingLifetime => _binding;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal OneWayBindingSample()
    {
        _current = _first;
        _root.AddChild(_value);
        _root.AddChild(_status);
        foreach (var button in new[] { _change, _replace, _mutateInactive, _directWrite,
                     _notifyNull, _notifyEmpty, _notifyOther, _assignEqual })
            _root.AddChild(button);

        _binding = UiBinding.BindOneWayAttachment(_value, _current, nameof(NameModel.Name),
            model => model.Name,
            (target, value) => { _textWrites++; target.Text = value; });
        try
        {
            _change.Click += (_, _) =>
            {
                _changeNumber++;
                _current.Name = $"{(_firstIsCurrent ? "Ada" : "Grace")} change {_changeNumber}";
                ShowCurrent("Changed the active model.");
            };
            _replace.Click += (_, _) =>
            {
                bool nextIsFirst = !_firstIsCurrent;
                NameModel next = nextIsFirst ? _first : _second;
                if (!_binding.TryReplaceSource(next))
                    throw new InvalidOperationException("The active name binding could not be replaced.");
                _firstIsCurrent = nextIsFirst;
                _current = next;
                ShowCurrent("Replaced the active model; the new value was applied immediately.");
            };
            _mutateInactive.Click += (_, _) =>
            {
                var inactive = _firstIsCurrent ? _second : _first;
                inactive.Name += " (inactive update)";
                ShowCurrent("Changed the inactive model; the Label should stay unchanged.");
            };
            _directWrite.Click += (_, _) =>
            {
                _value.Text = "Direct Label.Text write";
                ShowCurrent("Wrote Label.Text; the next matching notification restores the model value.");
            };
            _notifyNull.Click += (_, _) => { _current.Notify(null); ShowCurrent("Sent a null all-properties notification."); };
            _notifyEmpty.Click += (_, _) => { _current.Notify(string.Empty); ShowCurrent("Sent an empty all-properties notification."); };
            _notifyOther.Click += (_, _) => { _current.Notify(nameof(NameModel.Other)); ShowCurrent("Sent an unrelated property notification."); };
            _assignEqual.Click += (_, _) => { _current.Name = _current.Name; ShowCurrent("Assigned the existing Name; the model raised no event."); };

            InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 430));
            ShowCurrent("Initial value came from the current model.");
        }
        catch (Exception setupError)
        {
            try { Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Binding sample setup and cleanup both failed.", setupError, cleanupError); }
            throw;
        }
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double left = 24, width = Math.Max(1, viewport.Width - 48);
        double buttonWidth = Math.Max(1, (width - 12) / 2);
        var placements = new List<ControlPlacement>
        {
            new(_value, new LogicalBounds(left, 22, width, 34)),
            new(_status, new LogicalBounds(left, 64, width, 40))
        };
        Button[] buttons = [_change, _replace, _mutateInactive, _directWrite,
            _notifyNull, _notifyEmpty, _notifyOther, _assignEqual];
        for (int i = 0; i < buttons.Length; i++)
        {
            int row = i / 2, column = i % 2;
            placements.Add(new(buttons[i], new LogicalBounds(left + column * (buttonWidth + 12),
                120 + row * 46, buttonWidth, 38)));
        }
        return Array.AsReadOnly(placements.ToArray());
    }

    internal void ReportAfterRun()
    {
        int writesBefore = _textWrites;
        _first.Name += " (after Run)";
        _second.Name += " (after Run)";
        Console.WriteLine(_textWrites == writesBefore
            ? "After Run, both retained models changed with no Label setter delivery."
            : "After Run, a retained model still delivered to the Label.");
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

    private void ShowCurrent(string action) =>
        _status.Text = $"Current: {(_firstIsCurrent ? "A" : "B")} — expected value: {_current.Name}. {action}";

    private sealed class NameModel(string name) : INotifyPropertyChanged
    {
        private string _name = name;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name
        {
            get => _name;
            set
            {
                if (StringComparer.Ordinal.Equals(_name, value)) return;
                _name = value;
                Notify(nameof(Name));
            }
        }

        internal const string Other = "Other";
        internal void Notify(string? propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
