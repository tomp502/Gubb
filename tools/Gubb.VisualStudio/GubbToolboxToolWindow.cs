using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Gubb.Designer;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;

namespace Gubb.VisualStudio;

[Guid("f9b42626-a4c2-49c9-9b2a-54baf7684870")]
public sealed class GubbToolboxToolWindow : ToolWindowPane
{
    private readonly GubbToolboxControl _control = new();

    public GubbToolboxToolWindow() : base(null)
    {
        Caption = "Gubb Toolbox";
        Content = _control;
    }

    public void Configure(IVsMonitorSelection? monitorSelection, IVsEditorAdaptersFactoryService? editorAdapters)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _control.Configure(monitorSelection, editorAdapters);
    }
}

internal sealed class GubbToolboxControl : UserControl
{
    private readonly StackPanel _groups = new();
    private readonly TextBox _search;
    private readonly TextBlock _status;
    private readonly Dictionary<string, Button> _entryButtons = new(StringComparer.Ordinal);
    private IVsMonitorSelection? _monitorSelection;
    private IVsEditorAdaptersFactoryService? _editorAdapters;
    private Point _dragStart;
    private bool _dragStarted;
    private bool _suppressClickAfterDrag;

    public GubbToolboxControl()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Background = GubbDark.SurfaceBrush;
        Foreground = GubbDark.TextBrush;

        var content = new DockPanel { LastChildFill = true, Margin = new Thickness(10) };
        var header = new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text = "Gubb controls",
            Foreground = GubbDark.TextBrush,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 2, 8)
        });
        header.Children.Add(new TextBlock
        {
            Text = "Search controls",
            Foreground = GubbDark.TextBrush,
            FontSize = 11,
            Margin = new Thickness(2, 0, 2, 3)
        });

        _search = new TextBox
        {
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(6, 4, 6, 4),
            ToolTip = "Filter controls by name or category",
            Background = GubbDark.ButtonBrush,
            Foreground = GubbDark.TextBrush,
            BorderBrush = GubbDark.EdgeBrush
        };
        AutomationProperties.SetName(_search, "Search Gubb controls");
        _search.TextChanged += (_, _) => RebuildGroups();
        header.Children.Add(_search);
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        _status = new TextBlock
        {
            Text = "Open an HTML form in Gubb Designer to insert markup.",
            Foreground = GubbDark.TextBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 2, 0)
        };
        DockPanel.SetDock(_status, Dock.Bottom);
        content.Children.Add(_status);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _groups
        };
        content.Children.Add(scroll);
        Content = content;
        RebuildGroups();
        MouseEnter += OnToolboxActivity;
        GotKeyboardFocus += OnToolboxActivity;
        Loaded += OnToolboxActivity;
    }

    public void Configure(IVsMonitorSelection? monitorSelection, IVsEditorAdaptersFactoryService? editorAdapters)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _monitorSelection = monitorSelection;
        _editorAdapters = editorAdapters;
        RefreshStatus();
    }

    private void RebuildGroups()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string filter = _search.Text.Trim();
        _groups.Children.Clear();
        _entryButtons.Clear();

        foreach (string groupKey in DesignerToolboxCatalogue.GroupKeys)
        {
            List<DesignerToolboxEntry> entries = DesignerToolboxCatalogue.Entries
                .Where(entry => entry.GroupKey == groupKey && MatchesFilter(entry, filter))
                .ToList();
            if (entries.Count == 0)
                continue;

            DesignerToolboxEntry firstEntry = entries[0];
            _groups.Children.Add(CreateSectionHeading(firstEntry.GroupCaption));
            foreach (DesignerToolboxEntry entry in entries)
                _groups.Children.Add(CreateEntryButton(entry));
        }

        if (_groups.Children.Count == 0)
        {
            _groups.Children.Add(new TextBlock
            {
                Text = "No matching controls.",
                Foreground = GubbDark.TextBrush,
                Opacity = 0.65,
                Margin = new Thickness(4, 8, 4, 8)
            });
        }

        RefreshStatus();
    }

    private static bool MatchesFilter(DesignerToolboxEntry entry, string filter)
    {
        return filter.Length == 0 ||
            entry.Caption.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            entry.GroupCaption.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private Button CreateEntryButton(DesignerToolboxEntry entry)
    {
        var button = new Button
        {
            Content = CreateToolboxRow(entry.Caption, entry.VisualStudioUnavailableReason),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 1, 0, 1),
            ToolTip = entry.VisualStudioUnavailableReason ??
                $"Insert a Gubb {entry.Caption} at the active form caret, or drag it onto the canvas",
            IsEnabled = entry.VisualStudioUnavailableReason is null
        };
        GubbDark.ApplyButton(button);
        _entryButtons[entry.Kind] = button;
        button.Click += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_suppressClickAfterDrag)
            {
                _suppressClickAfterDrag = false;
                return;
            }
            if (entry.VisualStudioUnavailableReason is not null)
                return;
            InsertSnippet(entry.Kind);
        };
        button.PreviewMouseLeftButtonDown += (_, args) =>
        {
            _suppressClickAfterDrag = false;
            _dragStart = args.GetPosition(this);
            _dragStarted = false;
        };
        button.PreviewMouseMove += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.LeftButton != MouseButtonState.Pressed || _dragStarted || !CanDrag(entry))
                return;

            Point point = args.GetPosition(this);
            bool crossedDragThreshold =
                Math.Abs(point.X - _dragStart.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(point.Y - _dragStart.Y) >= SystemParameters.MinimumVerticalDragDistance;
            if (!crossedDragThreshold)
                return;

            _dragStarted = true;
            var data = new DataObject(DesignerSurface.ToolboxDataFormat, entry.Kind);
            DragDrop.DoDragDrop(button, data, DragDropEffects.Copy);
            _suppressClickAfterDrag = true;
        };
        return button;
    }

    private static TextBlock CreateSectionHeading(string title)
    {
        return new TextBlock
        {
            Text = title.ToUpperInvariant(),
            Foreground = GubbDark.FocusBrush,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(4, 10, 0, 4)
        };
    }

    private static Grid CreateToolboxRow(string caption, string? unavailableReason)
    {
        var row = new Grid { MinHeight = 20 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        FrameworkElement glyph = CreateGlyph(caption);
        Grid.SetColumn(glyph, 0);
        row.Children.Add(glyph);

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center });
        if (unavailableReason is not null)
        {
            labels.Children.Add(new TextBlock
            {
                Text = unavailableReason,
                Foreground = GubbDark.TextBrush,
                Opacity = 0.75,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap
            });
        }
        Grid.SetColumn(labels, 1);
        row.Children.Add(labels);
        return row;
    }

    private static FrameworkElement CreateGlyph(string name)
    {
        if (name == "Label")
        {
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 4, 2) };
            lines.Children.Add(new Border { Height = 2, Width = 14, Background = GubbDark.TextBrush, Margin = new Thickness(0, 1, 0, 2), HorizontalAlignment = HorizontalAlignment.Left });
            lines.Children.Add(new Border { Height = 2, Width = 9, Background = GubbDark.EdgeBrush, HorizontalAlignment = HorizontalAlignment.Left });
            return lines;
        }

        if (name == "Button")
        {
            return new Border
            {
                Width = 17,
                Height = 13,
                CornerRadius = new CornerRadius(2),
                BorderBrush = GubbDark.EdgeBrush,
                BorderThickness = new Thickness(1),
                Background = GubbDark.ButtonFaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border { Width = 7, Height = 2, Background = GubbDark.TextBrush }
            };
        }

        if (name == "TextBox")
        {
            return new Border
            {
                Width = 17,
                Height = 13,
                BorderBrush = GubbDark.EdgeBrush,
                BorderThickness = new Thickness(1),
                Background = GubbDark.SurfaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border { Width = 1, Height = 7, Background = GubbDark.FocusBrush,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 0) }
            };
        }

        return new Border
        {
            Width = 17,
            Height = 15,
            BorderBrush = GubbDark.EdgeBrush,
            BorderThickness = new Thickness(1),
            Background = GubbDark.SurfaceBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Border
            {
                Width = 8,
                Height = 6,
                BorderBrush = GubbDark.FocusBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(3, 3, 0, 0)
            }
        };
    }

    private void RefreshStatus()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryGetActiveDesigner(out DesignerSurface surface, out string message))
        {
            _status.Text = message;
            SetEntriesEnabled(false);
            return;
        }

        if (surface.Mode == DesignerViewMode.Design)
            _status.Text = "Drag an available control onto the rendered form to place it.";
        else if (surface.Mode == DesignerViewMode.Source)
            _status.Text = "Active form is in Source view. Click an available control to insert at its caret.";
        else
            _status.Text = "Active form is in Split view. Click an available control to insert at its caret, or drag it onto the canvas.";

        SetEntriesEnabled(true);
    }

    private void OnToolboxActivity(object sender, RoutedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        RefreshStatus();
    }

    private void SetEntriesEnabled(bool hasDesigner)
    {
        foreach (DesignerToolboxEntry entry in DesignerToolboxCatalogue.Entries)
        {
            if (!_entryButtons.TryGetValue(entry.Kind, out Button? button))
                continue;
            button.IsEnabled = hasDesigner && entry.VisualStudioUnavailableReason is null;
        }
    }

    private bool CanDrag(DesignerToolboxEntry entry)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return entry.VisualStudioUnavailableReason is null &&
            TryGetActiveDesigner(out DesignerSurface surface, out _) &&
            surface.Mode != DesignerViewMode.Source;
    }

    private void InsertSnippet(string kind)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryGetActiveDesigner(out DesignerSurface surface, out string message, selectHtmlSource: true))
        {
            _status.Text = message;
            SetEntriesEnabled(false);
            return;
        }

        _status.Text = "Preparing control markup…";
        surface.RequestGeneratedSnippet(kind, status => _status.Text = status);
    }

    private bool TryGetActiveDesigner(out DesignerSurface surface, out string message, bool selectHtmlSource = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        surface = null!;
        message = "Open an HTML form in Gubb Designer to insert markup.";
        if (_monitorSelection is null || _editorAdapters is null)
            return false;

        if (_monitorSelection.GetCurrentElementValue((uint)VSConstants.VSSELELEMID.SEID_DocumentFrame, out object frameValue) < 0 ||
            frameValue is not IVsWindowFrame frame)
            return false;

        if (frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out object paneValue) < 0 ||
            paneValue is not GubbDesignerDocumentPane pane ||
            pane.Surface is not DesignerSurface activeSurface || !activeSurface.IsActivated)
        {
            message = "Open the active HTML form with Open in Gubb Designer before inserting markup.";
            return false;
        }

        if (selectHtmlSource)
            pane.SetHtmlSourceSelected();
        surface = activeSurface;
        message = string.Empty;
        return true;
    }
}
