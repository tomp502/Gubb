using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Gubb.Designer.CanvasProtocol;

namespace Gubb.VisualStudio;

[Guid("2d14a867-a690-43ac-9326-1db3a1b8a592")]
public sealed class GubbDocumentTreeToolWindow : ToolWindowPane
{
    private readonly GubbDocumentTreeControl _control = new();

    public GubbDocumentTreeToolWindow() : base(null)
    {
        Caption = "Gubb Document tree";
        Content = _control;
    }

    protected override void OnClose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _control.DisposeSelectionEvents();
        base.OnClose();
    }

    public void Configure(IVsMonitorSelection? monitorSelection)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _control.Configure(monitorSelection);
    }
}

internal sealed class GubbDocumentTreeControl : UserControl, IVsSelectionEvents
{
    private readonly TreeView _tree = new();
    private readonly Style _treeItemStyle = CreateTreeItemStyle();
    private readonly TextBlock _status = new();
    private readonly HashSet<string> _expandedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<int, TreeViewItem> _itemsByNode = new();
    private IVsMonitorSelection? _monitorSelection;
    private uint _selectionCookie;
    private GubbDesignerDocumentPane? _pane;
    private DesignerSurface? _surface;
    private long _frameId;
    private bool _rebuilding;
    private bool _treeInputPending;
    private bool _contextMenuSelectionPending;

    public GubbDocumentTreeControl()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Background = GubbDark.SurfaceBrush;
        Foreground = GubbDark.TextBrush;
        _tree.Background = GubbDark.SurfaceBrush;
        _tree.Foreground = GubbDark.TextBrush;
        _tree.BorderThickness = new Thickness(0);
        _tree.Resources[SystemColors.HighlightBrushKey] = GubbDark.FocusBrush;
        _tree.Resources[SystemColors.HighlightTextBrushKey] = GubbDark.SurfaceBrush;
        _tree.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = GubbDark.ButtonFaceBrush;
        _tree.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = GubbDark.TextBrush;
        _tree.ItemContainerStyle = _treeItemStyle;
        _tree.SelectedItemChanged += OnTreeSelectionChanged;
        _tree.PreviewKeyDown += OnTreePreviewKeyDown;
        _tree.PreviewMouseLeftButtonDown += OnTreePreviewMouseLeftButtonDown;
        _status.Margin = new Thickness(8);
        _status.TextWrapping = TextWrapping.Wrap;

        var content = new DockPanel();
        DockPanel.SetDock(_status, Dock.Bottom);
        content.Children.Add(_status);
        content.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _tree
        });
        Content = content;
        Loaded += (_, _) => { AttachSelectionEvents(); RefreshTarget(); };
        Unloaded += (_, _) => DisposeSelectionEvents();
    }

    public void Configure(IVsMonitorSelection? monitorSelection)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        DisposeSelectionEvents();
        _monitorSelection = monitorSelection;
        AttachSelectionEvents();
        RefreshTarget();
    }

    public void DisposeSelectionEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_monitorSelection is not null && _selectionCookie != 0)
            _monitorSelection.UnadviseSelectionEvents(_selectionCookie);
        _selectionCookie = 0;
        DetachSurface();
    }

    public int OnSelectionChanged(IVsHierarchy oldHierarchy, uint oldItemId, IVsMultiItemSelect oldSelection,
        ISelectionContainer oldSelectionContainer, IVsHierarchy newHierarchy, uint newItemId,
        IVsMultiItemSelect newSelection, ISelectionContainer newSelectionContainer)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        RefreshTarget();
        return VSConstants.S_OK;
    }

    public int OnElementValueChanged(uint elementId, object oldValue, object newValue)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (elementId == (uint)VSConstants.VSSELELEMID.SEID_DocumentFrame)
            RefreshTarget();
        return VSConstants.S_OK;
    }

    public int OnCmdUIContextChanged(uint cookie, int active) => VSConstants.S_OK;

    private void AttachSelectionEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_monitorSelection is not null && _selectionCookie == 0 && IsLoaded)
            _monitorSelection.AdviseSelectionEvents(this, out _selectionCookie);
    }

    private void RefreshTarget()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        GubbDesignerDocumentPane? pane = GetActivePane();
        DesignerSurface? surface = pane?.Surface;
        if (!ReferenceEquals(_pane, pane) || !ReferenceEquals(_surface, surface))
        {
            DetachSurface();
            _expandedKeys.Clear();
            _pane = pane;
            _surface = surface;
            if (_surface is not null)
            {
                _surface.FrameSourceControlsChanged += OnFrameSourceControlsChanged;
                _surface.SelectedNodeChanged += OnSelectedNodeChanged;
            }
            ClearTree();
        }

        if (surface is null || !surface.IsActivated)
        {
            ClearTree();
            _status.Text = "Open a form in Gubb Designer to show its authored elements.";
            return;
        }

        _status.Text = "Source-mapped authored elements are shown. Generated and partial nodes are omitted.";
        if (surface.CurrentFrameId != _frameId)
            Rebuild(surface.CurrentFrameId, surface.CurrentFrameSourceControls, surface.CurrentSelectedNodeIndex);
    }

    private GubbDesignerDocumentPane? GetActivePane()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_monitorSelection is null ||
            _monitorSelection.GetCurrentElementValue((uint)VSConstants.VSSELELEMID.SEID_DocumentFrame, out object frameValue) < 0 ||
            frameValue is not IVsWindowFrame frame ||
            frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out object paneValue) < 0)
            return null;
        return paneValue as GubbDesignerDocumentPane;
    }

    private void OnFrameSourceControlsChanged(long frameId, IReadOnlyList<CanvasSourceControl> controls, int? selectedNodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!ReferenceEquals(_surface, GetActivePane()?.Surface))
            return;
        Rebuild(frameId, controls, selectedNodeIndex);
    }

    private void OnSelectedNodeChanged(long frameId, int? nodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (frameId != _frameId)
            return;
        SelectNode(nodeIndex);
    }

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_rebuilding || !_treeInputPending || (!_tree.IsKeyboardFocusWithin && !_contextMenuSelectionPending))
            return;
        _treeInputPending = false;

        if (args.NewValue is not TreeViewItem { Tag: CanvasSourceControl control })
            return;

        if (control.NodeIndex < 0 || _surface is null || _frameId == 0)
            return;

        if (!ReferenceEquals(_surface, GetActivePane()?.Surface))
            return;

        if (_surface.CurrentFrameId == _frameId && _surface.CurrentSelectedNodeIndex == control.NodeIndex)
            return;

        if (!_surface.SelectSourceNodeFromOutline(_frameId, control.NodeIndex))
            _status.Text = "The form changed. Wait for its outline to refresh, then select the element again.";
        else
            _status.Text = "Source-mapped authored elements are shown. Generated and partial nodes are omitted.";
    }

    private void Rebuild(long frameId, IReadOnlyList<CanvasSourceControl> controls, int? selectedNodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        CaptureExpansion();
        _treeInputPending = false;
        _rebuilding = true;
        try
        {
            _tree.Items.Clear();
            _itemsByNode.Clear();
            _frameId = frameId;
            var items = controls.ToDictionary(control => control.NodeIndex, control => new TreeViewItem
            {
                Header = control.Caption,
                Tag = control,
                IsExpanded = _expandedKeys.Contains(control.ExpansionKey),
                Style = _treeItemStyle
            });

            foreach (CanvasSourceControl control in controls)
                items[control.NodeIndex].ContextMenu = CreateStructureContextMenu(control);

            foreach (CanvasSourceControl control in controls)
            {
                TreeViewItem item = items[control.NodeIndex];
                _itemsByNode.Add(control.NodeIndex, item);
                if (control.ParentNodeIndex is int parentIndex && items.TryGetValue(parentIndex, out TreeViewItem? parent))
                    parent.Items.Add(item);
                else
                    _tree.Items.Add(item);
            }
            SelectNode(selectedNodeIndex);
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private ContextMenu CreateStructureContextMenu(CanvasSourceControl control)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var menu = new ContextMenu();
        MenuItem delete = CreateStructureMenuItem("Delete", "delete", control);
        MenuItem duplicate = CreateStructureMenuItem("Duplicate", "duplicate", control);
        menu.Items.Add(delete);
        menu.Items.Add(duplicate);
        menu.Opened += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            TreeViewItem? item = ItemsControl.ContainerFromElement(_tree, menu.PlacementTarget as DependencyObject) as TreeViewItem;
            if (item is not null)
            {
                _treeInputPending = true;
                _contextMenuSelectionPending = true;
                try
                {
                    item.IsSelected = true;
                }
                finally
                {
                    _contextMenuSelectionPending = false;
                }
            }
            bool canEdit = _surface is { IsActivated: true } && _frameId != 0 &&
                _surface.CurrentFrameId == _frameId && _surface.CurrentSelectedNodeIndex == control.NodeIndex;
            delete.IsEnabled = canEdit;
            duplicate.IsEnabled = canEdit;
            delete.ToolTip = duplicate.ToolTip = canEdit ? null : "Select a current source-mapped element first.";
        };
        return menu;
    }

    private MenuItem CreateStructureMenuItem(string title, string kind, CanvasSourceControl control)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var item = new MenuItem { Header = title };
        item.Click += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            RequestStructureEdit(kind, control.NodeIndex);
        };
        return item;
    }

    private void OnTreePreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (args.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            _treeInputPending = true;

        if (_surface is null || _frameId == 0 ||
            _surface.CurrentFrameId != _frameId ||
            _surface.CurrentSelectedNodeIndex is not int nodeIndex)
            return;

        if (args.Key == System.Windows.Input.Key.Delete &&
            System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
        {
            RequestStructureEdit("delete", nodeIndex);
            args.Handled = true;
            return;
        }

        if (args.Key == System.Windows.Input.Key.D &&
            System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            RequestStructureEdit("duplicate", nodeIndex);
            args.Handled = true;
        }
    }

    private void OnTreePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (ItemsControl.ContainerFromElement(_tree, args.OriginalSource as DependencyObject) is TreeViewItem)
            _treeInputPending = true;
    }

    private static Style CreateTreeItemStyle()
    {
        var style = new Style(typeof(TreeViewItem));
        style.Setters.Add(new Setter(Control.ForegroundProperty, GubbDark.TextBrush));
        style.Setters.Add(new Setter(Control.BackgroundProperty, GubbDark.SurfaceBrush));

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, GubbDark.ButtonBrush));
        style.Triggers.Add(hover);

        var selected = new Trigger { Property = TreeViewItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, GubbDark.FocusBrush));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, GubbDark.SurfaceBrush));
        style.Triggers.Add(selected);

        var inactiveSelection = new MultiTrigger();
        inactiveSelection.Conditions.Add(new Condition(TreeViewItem.IsSelectedProperty, true));
        inactiveSelection.Conditions.Add(new Condition(Selector.IsSelectionActiveProperty, false));
        inactiveSelection.Setters.Add(new Setter(Control.BackgroundProperty, GubbDark.ButtonFaceBrush));
        inactiveSelection.Setters.Add(new Setter(Control.ForegroundProperty, GubbDark.TextBrush));
        style.Triggers.Add(inactiveSelection);
        return style;
    }

    private void RequestStructureEdit(string kind, int nodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_surface is null || _frameId == 0)
            return;

        long frameId = _frameId;
        _surface.RequestStructureEditFromOutline(kind, frameId, nodeIndex, message =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (frameId == _frameId)
                _status.Text = message;
        });
    }

    private void CaptureExpansion()
    {
        foreach (TreeViewItem root in _tree.Items.OfType<TreeViewItem>())
            Capture(root);

        void Capture(TreeViewItem item)
        {
            if (item.Tag is CanvasSourceControl control)
            {
                if (item.IsExpanded)
                    _expandedKeys.Add(control.ExpansionKey);
                else
                    _expandedKeys.Remove(control.ExpansionKey);
            }
            foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
                Capture(child);
        }
    }

    private void SelectNode(int? nodeIndex)
    {
        TreeViewItem? target = nodeIndex is int index && _itemsByNode.TryGetValue(index, out TreeViewItem? item)
            ? item
            : null;
        bool wasRebuilding = _rebuilding;
        _rebuilding = true;
        try
        {
            if (target is null)
            {
                if (_tree.SelectedItem is TreeViewItem oldSelection)
                    oldSelection.IsSelected = false;
                return;
            }

            ItemsControl? ancestor = ItemsControl.ItemsControlFromItemContainer(target);
            while (ancestor is TreeViewItem parent)
            {
                parent.IsExpanded = true;
                ancestor = ItemsControl.ItemsControlFromItemContainer(parent);
            }
            bool alreadySelected = ReferenceEquals(_tree.SelectedItem, target);
            target.IsSelected = true;
            if (!alreadySelected)
                target.BringIntoView();
        }
        finally
        {
            _rebuilding = wasRebuilding;
        }
    }

    private void ClearTree()
    {
        _rebuilding = true;
        try { _tree.Items.Clear(); _itemsByNode.Clear(); _frameId = 0; }
        finally { _rebuilding = false; }
    }

    private void DetachSurface()
    {
        if (_surface is not null)
        {
            _surface.FrameSourceControlsChanged -= OnFrameSourceControlsChanged;
            _surface.SelectedNodeChanged -= OnSelectedNodeChanged;
        }
        _surface = null;
        _pane = null;
    }
}
