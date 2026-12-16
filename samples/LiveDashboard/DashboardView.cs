using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting.Vulkan;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.LiveDashboard;

internal sealed class DashboardView : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly PriceTable _table = new();
    private readonly TextBox _typing;
    private readonly Label _status;
    private readonly MotionMarker _marker = new();
    private readonly Button _benchmarkPanel;
    private Action? _benchmarkRequested;
    private Action? _timingMonitorRequested;
    private Action? _sourcePauseRequested;
    private Action<bool>? _flashesToggled;
    private int _motionRevision;
    private int _flashRevision;
    private bool _flashesEnabled = true;

    internal DashboardView(bool showTimingMonitorControls = false)
    {
        PreparedUi? prepared = null;
        try
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Gubb.LiveDashboard.dashboard.gubb")
                ?? throw new InvalidOperationException("The embedded Live Dashboard UI resource is missing.");
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
            {
                ["open-benchmark-panel"] = (_, _) => _benchmarkRequested?.Invoke(),
                ["open-timing-monitor"] = (_, _) => _timingMonitorRequested?.Invoke(),
                ["pause-source-ui"] = (_, _) => _sourcePauseRequested?.Invoke()
            };
            prepared = CompiledUiLoader.PrepareForRoot(_root, description, handlers);
            _prepared = prepared;
            _root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
            _root.SetStyleSheets([prepared.StyleSheet]);
            _root.AddChild(prepared.Instance);

            UiInstance ui = prepared.Instance;
            _typing = ui.Find<TextBox>("typing")
                ?? throw new InvalidOperationException("The authored dashboard typing check is missing.");
            _status = ui.Find<Label>("status")
                ?? throw new InvalidOperationException("The authored dashboard status label is missing.");
            _benchmarkPanel = ui.Find<Button>("benchmark-panel")
                ?? throw new InvalidOperationException("The authored dashboard benchmark button is missing.");
            _ = ui.Find<Button>("timing-monitor")
                ?? throw new InvalidOperationException("The authored dashboard timing monitor button is missing.");
            _ = ui.Find<Button>("debug-pause")
                ?? throw new InvalidOperationException("The authored dashboard debug pause button is missing.");

            UiElement debugRow = ui.Find<UiElement>("debug-row")
                ?? throw new InvalidOperationException("The authored dashboard debug row is missing.");
            debugRow.LocalStyle.Set(LayoutProperties.Display, showTimingMonitorControls ? LayoutDisplay.Flex : LayoutDisplay.None);

            UiElement markerSlot = ui.Find<UiElement>("motion-marker-slot")
                ?? throw new InvalidOperationException("The authored dashboard motion marker slot is missing.");
            _marker.Control.Id = "motion-marker";
            ReplaceSlot(markerSlot, _marker.Control);

            UiElement tableSlot = ui.Find<UiElement>("price-table-slot")
                ?? throw new InvalidOperationException("The authored dashboard price table slot is missing.");
            _table.Root.Id = "price-table";
            ReplaceSlot(tableSlot, _table.Root);
        }
        catch
        {
            try { _root.Dispose(); }
            finally
            {
                try { prepared?.Dispose(); }
                finally
                {
                    _marker.Control.Dispose();
                    _table.Root.Dispose();
                }
            }
            throw;
        }
    }

    internal UiRoot Root => _root;
    internal event Action? BenchmarkRequested { add => _benchmarkRequested += value; remove => _benchmarkRequested -= value; }
    internal event Action? TimingMonitorRequested { add => _timingMonitorRequested += value; remove => _timingMonitorRequested -= value; }
    internal event Action? SourcePauseRequested { add => _sourcePauseRequested += value; remove => _sourcePauseRequested -= value; }
    internal bool MotionEnabled => _marker.Enabled;
    internal int MotionRevision => _motionRevision;
    internal bool FlashesEnabled => _flashesEnabled;
    internal int FlashRevision => _flashRevision;
    internal event Action<bool>? FlashesToggled { add => _flashesToggled += value; remove => _flashesToggled -= value; }

    internal void SetRows(IReadOnlyList<IReadOnlyList<string>> rows) => _table.SetRows(rows);
    internal void SetPrice(int row, int column, string text) => _table.SetPrice(row, column, text);
    internal void SetPriceFlash(int row, int column, RgbaColor? tint) => _table.SetPriceFlash(row, column, tint);
    internal void MeasureViewportHeight()
    {
        if (_root.TryGetLayoutBounds(_table.BodySlot, out LayoutBox bodyBox))
            _table.SetViewportHeight(bodyBox.ContentBox.Height);
    }
    internal void SetStatus(string text) => _status.Text = text;
    internal void SetBenchmarkPanelOpen(bool isOpen) =>
        _benchmarkPanel.Caption = isOpen ? "Benchmark Control Panel · open" : "Benchmark Control Panel";

    internal void SetMotionEnabled(bool enabled)
    {
        if (_marker.Enabled == enabled) return;
        _marker.Enabled = enabled;
        _motionRevision++;
    }

    internal void SetFlashesEnabled(bool enabled)
    {
        if (_flashesEnabled == enabled) return;
        _flashesEnabled = enabled;
        _flashRevision++;
        _flashesToggled?.Invoke(enabled);
    }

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

    public void Dispose()
    {
        try { _root.Dispose(); }
        finally { _prepared.Dispose(); }
    }
}
