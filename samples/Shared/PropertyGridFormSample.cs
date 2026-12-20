using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class PropertyGridFormSample : IDisposable
{
    private const double ActionRowHeight = 40;
    private readonly UiRoot _root = new();
    private readonly PropertyGrid _grid;
    private readonly Label _eventReadout = new() { Text = "Resize the window to change the available grid height." };
    private readonly Button _applyValues = new("Apply application values");
    private readonly Button _replaceItems = new("Swap item set");
    private readonly Label _statusEditorReadout = new() { Text = "" };
    private readonly Label _releaseStatusEditorReadout = new() { Text = "" };
    private readonly Label _frameworkEditorReadout = new() { Text = "" };
    private readonly Label _frameworkReadOnlyReadout = new() { Text = "" };
    private readonly PropertyGridItem _status;
    private readonly PropertyGridItem _framework;
    private readonly PropertyGridItem _enabled;
    private readonly PropertyGridItem _mode;
    private readonly PropertyGridItem[] _initialItems;
    private readonly PropertyGridItem[] _alternateItems;
    private bool _alternateValues;
    private bool _alternateSelection;
    private readonly bool _testProof;
    private IDisposable? _testing;

    internal UiRoot Root => _root;

    internal PropertyGridFormSample(bool testProof = false)
    {
        _testProof = testProof;
        _status = new("status", "Status", "Prototype");
        _framework = new("framework", "Framework", "Gubb", isReadOnly: true);
        _enabled = PropertyGridItem.Boolean("enabled", "Enabled", "true");
        _mode = PropertyGridItem.Choice("mode", "Mode", "Standard", ["Standard", "Compact"]);
        _initialItems =
        [
            new("project", "Project", "Gubb"),
            new("owner", "Owner", "Contributor"),
            _enabled,
            _mode,
            _status,
            new("language", "Language", "C# / .NET"),
            new("platform", "Platform", "Win32"),
            new("preview", "Preview", "Native app"),
            new("release-status", "Status", "In progress"),
            new("renderer", "Renderer", "Gubb-drawn"),
            new("layout", "Layout", "Block + flex"),
            _framework,
            new("surface", "Surface", "Desktop"),
            new("version", "Version", "0.5")
        ];
        _alternateItems =
        [
            _framework,
            _enabled,
            _mode,
            new("release-status", "Status", "Ready"),
            _status,
            _initialItems[1],
            new("build", "Build", "Development")
        ];
        _grid = new PropertyGrid(_initialItems);
        if (_testProof)
        {
            _grid.Id = "property-grid";
            _grid.EnableTestingProof();
            _eventReadout.Id = "property-grid-event-readout";
            _statusEditorReadout.Id = "property-grid-status-editor-readout";
            _releaseStatusEditorReadout.Id = "property-grid-release-status-editor-readout";
            _frameworkEditorReadout.Id = "property-grid-framework-editor-readout";
            _frameworkReadOnlyReadout.Id = "property-grid-framework-readonly-readout";
            _applyValues.Id = "property-grid-apply-values";
            _replaceItems.Id = "property-grid-replace-items";
        }

        var heading = new Label { Text = "PropertyGrid", FontSize = 24 };
        var actions = new UiElement();
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Gap, 8d);
        _root.LocalStyle.Set(LayoutProperties.PaddingTop, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingRight, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingBottom, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingLeft, 16d);
        _root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(560));
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        SetFixedHeight(heading, 34);
        _eventReadout.FontSize = 14;
        SetFixedHeight(_eventReadout, 24);
        if (_testProof)
        {
            SetFixedHeight(_statusEditorReadout, 12);
            SetFixedHeight(_releaseStatusEditorReadout, 12);
            SetFixedHeight(_frameworkEditorReadout, 12);
            SetFixedHeight(_frameworkReadOnlyReadout, 12);
        }

        _grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _grid.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _grid.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _grid.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        double initialGridHeight = _testProof ? 360 : 96;
        _grid.SetAllocatedHeight(initialGridHeight);
        _grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(initialGridHeight));
        _grid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(initialGridHeight));

        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(ActionRowHeight));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(ActionRowHeight));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(ActionRowHeight));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        SetFixedHeight(_applyValues, 38);
        _applyValues.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        SetFixedHeight(_replaceItems, 38);
        _replaceItems.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(150));

        _grid.ValueChanged += (_, args) =>
            _eventReadout.Text = $"{args.Item.Name} ({args.Item.Key}): ‘{args.OldValue}’ → ‘{args.NewValue}’";
        _applyValues.Click += (_, _) =>
        {
            _alternateValues = !_alternateValues;
            _status.Value = _alternateValues ? "Review" : "Prototype";
            _framework.Value = _alternateValues ? "Gubb UI" : "Gubb";
            _enabled.Value = _alternateValues ? "false" : "true";
            _mode.Value = _alternateValues ? "Compact" : "Standard";
        };
        _replaceItems.Click += (_, _) =>
        {
            _alternateSelection = !_alternateSelection;
            _grid.ReplaceItems(_alternateSelection ? _alternateItems : _initialItems);
            if (_testProof) RefreshTestingEditorReadouts();
        };
        actions.AddChild(_applyValues);
        actions.AddChild(_replaceItems);
        _root.AddChild(heading);
        _root.AddChild(_grid);
        _root.AddChild(_eventReadout);
        if (_testProof)
        {
            _root.AddChild(_statusEditorReadout);
            _root.AddChild(_releaseStatusEditorReadout);
            _root.AddChild(_frameworkEditorReadout);
            _root.AddChild(_frameworkReadOnlyReadout);
            RefreshTestingEditorReadouts();
        }
        _root.AddChild(actions);
    }

    private static void SetFixedHeight(UiElement element, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
    }

    internal void AttachWindow(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _testing = GubbTestHost.ConnectIfRequested(window);
        void UpdateAllocatedHeight(object? sender, EventArgs args)
        {
            if (window.Geometry is not { } geometry) return;
            double fixedVerticalChrome = 34 + 24 + ActionRowHeight + (_testProof ? 48 : 0) + (_testProof ? 7 : 3) * 8 + 2 * 16;
            double height = Math.Max(32, geometry.ContentBounds.Height - fixedVerticalChrome);
            _grid.SetAllocatedHeight(height);
            _grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
            _grid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
            _eventReadout.Text = $"Available grid viewport: {height:0.#} px.";
        }

        window.GeometryChanged += UpdateAllocatedHeight;
        window.Closed += (_, _) => window.GeometryChanged -= UpdateAllocatedHeight;
        UpdateAllocatedHeight(window, EventArgs.Empty);
    }

    private void RefreshTestingEditorReadouts()
    {
        _statusEditorReadout.Text = _grid.TryGetTestingEditor("status", out TextBox? status)
            ? status!.Id ?? ""
            : "missing";
        _releaseStatusEditorReadout.Text = _grid.TryGetTestingEditor("release-status", out TextBox? releaseStatus)
            ? releaseStatus!.Id ?? ""
            : "missing";
        bool hasFramework = _grid.TryGetTestingEditor("framework", out TextBox? framework);
        _frameworkEditorReadout.Text = hasFramework ? framework!.Id ?? "" : "missing";
        _frameworkReadOnlyReadout.Text = hasFramework
            ? (framework!.IsReadOnly ? "read-only" : "editable")
            : "missing";
    }

    public void Dispose()
    {
        _testing?.Dispose();
        _root.Dispose();
    }
}
