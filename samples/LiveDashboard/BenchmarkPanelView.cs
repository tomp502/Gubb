using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.LiveDashboard;

internal sealed class BenchmarkPanelView : IDisposable
{
    private static readonly DashboardCase[] Presets =
    [
        DashboardCase.FirstRun,
        DashboardCase.Rate24,
        DashboardCase.Rate96,
        DashboardCase.Rate384,
        DashboardCase.Burst
    ];
    private static readonly BenchmarkUpdateMode[] UpdateModes =
    [
        BenchmarkUpdateMode.PostPerUpdate,
        BenchmarkUpdateMode.BoundedInbox
    ];

    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly DropDownList _workload;
    private readonly DropDownList _updateMode;
    private readonly CheckBox _motion;
    private readonly CheckBox _flashes;
    private readonly Button _start;
    private readonly Label _status;
    private readonly TextEditor _receipt;
    private readonly DashboardCase _fallbackScenario;
    private readonly BenchmarkUpdateMode _fallbackUpdateMode;
    private Action<DashboardCase, bool, bool, BenchmarkUpdateMode>? _startRequested;

    internal BenchmarkPanelView(DashboardCase scenario, bool motion, bool flashes, BenchmarkUpdateMode updateMode)
    {
        _fallbackScenario = scenario;
        _fallbackUpdateMode = updateMode;
        PreparedUi? prepared = null;
        DropDownList? workload = null;
        DropDownList? modeControl = null;
        try
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Gubb.LiveDashboard.benchmark-panel.gubb")
                ?? throw new InvalidOperationException("The embedded benchmark panel UI resource is missing.");
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
            {
                ["start-benchmark"] = (_, _) => _startRequested?.Invoke(Scenario, MotionEnabled, FlashesEnabled, UpdateMode)
            };
            prepared = CompiledUiLoader.PrepareForRoot(_root, description, handlers);
            _prepared = prepared;
            _root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
            _root.SetStyleSheets([prepared.StyleSheet]);
            _root.AddChild(prepared.Instance);

            UiInstance ui = prepared.Instance;
            workload = new DropDownList(Presets.Select(value => new DropDownOption(ScenarioCaption(value), value.ToString())),
                Math.Max(0, Array.IndexOf(Presets, scenario))) { Id = "workload" };
            modeControl = new DropDownList(UpdateModes.Select(value => new DropDownOption(UpdateModeCaption(value), value.ToString())),
                Math.Max(0, Array.IndexOf(UpdateModes, updateMode))) { Id = "update-mode" };
            UiElement workloadSlot = ui.Find<UiElement>("workload-slot")
                ?? throw new InvalidOperationException("The authored workload selector slot is missing.");
            UiElement updateModeSlot = ui.Find<UiElement>("update-mode-slot")
                ?? throw new InvalidOperationException("The authored update mode selector slot is missing.");
            ReplaceSlot(workloadSlot, workload);
            ReplaceSlot(updateModeSlot, modeControl);

            _workload = workload;
            _updateMode = modeControl;
            _motion = ui.Find<CheckBox>("motion")
                ?? throw new InvalidOperationException("The authored motion checkbox is missing.");
            _flashes = ui.Find<CheckBox>("flashes")
                ?? throw new InvalidOperationException("The authored price flashes checkbox is missing.");
            _start = ui.Find<Button>("start")
                ?? throw new InvalidOperationException("The authored benchmark start button is missing.");
            _status = ui.Find<Label>("status")
                ?? throw new InvalidOperationException("The authored benchmark status label is missing.");
            _receipt = ui.Find<TextEditor>("receipt")
                ?? throw new InvalidOperationException("The authored benchmark receipt editor is missing.");
            Label panelHeading = ui.Find<Label>("panel-heading")
                ?? throw new InvalidOperationException("The authored benchmark panel heading is missing.");
            Label workloadLabel = ui.Find<Label>("workload-label")
                ?? throw new InvalidOperationException("The authored workload label is missing.");
            Label updateModeLabel = ui.Find<Label>("update-mode-label")
                ?? throw new InvalidOperationException("The authored update mode label is missing.");
            Label motionLabel = ui.Find<Label>("motion-label")
                ?? throw new InvalidOperationException("The authored motion label is missing.");
            Label flashesLabel = ui.Find<Label>("flashes-label")
                ?? throw new InvalidOperationException("The authored price flashes label is missing.");
            Label receiptHeading = ui.Find<Label>("receipt-heading")
                ?? throw new InvalidOperationException("The authored receipt heading is missing.");

            panelHeading.IsTabStop = false;
            workloadLabel.IsTabStop = false;
            updateModeLabel.IsTabStop = false;
            motionLabel.IsTabStop = false;
            flashesLabel.IsTabStop = false;
            receiptHeading.IsTabStop = false;
            workloadLabel.Target = _workload;
            updateModeLabel.Target = _updateMode;
            _motion.IsChecked = motion;
            _flashes.IsChecked = flashes;
            _receipt.IsReadOnly = true;
            _receipt.Placeholder = "No benchmark receipt yet.";
        }
        catch
        {
            try { _root.Dispose(); }
            finally
            {
                try { prepared?.Dispose(); }
                finally
                {
                    if (workload is not null && !workload.IsDisposed) workload.Dispose();
                    if (modeControl is not null && !modeControl.IsDisposed) modeControl.Dispose();
                }
            }
            throw;
        }
    }

    internal UiRoot Root => _root;
    internal event Action<DashboardCase, bool, bool, BenchmarkUpdateMode>? StartRequested { add => _startRequested += value; remove => _startRequested -= value; }
    internal DashboardCase Scenario => _workload.SelectedIndex >= 0 ? Presets[_workload.SelectedIndex] : _fallbackScenario;
    internal BenchmarkUpdateMode UpdateMode => _updateMode.SelectedIndex >= 0 ? UpdateModes[_updateMode.SelectedIndex] : _fallbackUpdateMode;
    internal bool MotionEnabled => _motion.IsChecked;
    internal bool FlashesEnabled => _flashes.IsChecked;

    internal void SetRunning(bool running, string status)
    {
        _workload.IsEnabled = !running;
        _updateMode.IsEnabled = !running;
        _motion.IsEnabled = !running;
        _flashes.IsEnabled = !running;
        _start.IsEnabled = !running;
        _status.Text = status;
    }

    internal void SetSummary(string summary) => _receipt.Text = summary;

    private static void ReplaceSlot(UiElement slot, UiElement replacement)
    {
        UiElement parent = slot.Parent ?? throw new InvalidOperationException("An authored insertion point has no parent.");
        int index = -1;
        IReadOnlyList<UiNode> children = parent.Children;
        for (int i = 0; i < children.Count; i++)
            if (ReferenceEquals(children[i], slot)) { index = i; break; }
        if (index < 0) throw new InvalidOperationException("An authored insertion point is not in its parent.");
        parent.InsertChild(index, replacement);
        slot.Dispose();
    }

    private static string ScenarioCaption(DashboardCase scenario) => scenario switch
    {
        DashboardCase.FirstRun => "24 rows · 8 arrivals/s",
        DashboardCase.Rate24 => "64 rows · 24 arrivals/s",
        DashboardCase.Rate96 => "64 rows · 96 arrivals/s",
        DashboardCase.Rate384 => "64 rows · 384 arrivals/s",
        DashboardCase.Burst => "64 rows · 24/s + burst",
        _ => throw new ArgumentOutOfRangeException(nameof(scenario))
    };

    private static string UpdateModeCaption(BenchmarkUpdateMode mode) => mode switch
    {
        BenchmarkUpdateMode.PostPerUpdate => "One post per update",
        BenchmarkUpdateMode.BoundedInbox => "Bounded inbox (batch)",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public void Dispose()
    {
        try { _root.Dispose(); }
        finally { _prepared.Dispose(); }
    }
}
