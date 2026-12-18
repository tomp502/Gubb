using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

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
    private readonly Button[] _insertButtons;
    private readonly TextBlock _status;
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
        var content = new StackPanel { Margin = new Thickness(12) };
        content.Children.Add(new TextBlock
        {
            Text = "Insert markup",
            Foreground = GubbDark.TextBrush,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        content.Children.Add(CreateSectionHeading("COMMON CONTROLS"));
        _insertButtons = new[]
        {
            CreateInsertButton("Label", "label"),
            CreateInsertButton("Button", "button"),
            CreateInsertButton("TextBox", "textbox")
        };
        foreach (Button button in _insertButtons)
        {
            content.Children.Add(button);
        }

        content.Children.Add(CreateSectionHeading("LAYOUT", topMargin: 10));
        Button containerButton = CreateInsertButton("Container", "container");
        content.Children.Add(containerButton);
        _insertButtons = new[] { _insertButtons[0], _insertButtons[1], _insertButtons[2], containerButton };

        _status = new TextBlock
        {
            Text = "Open an HTML form in Gubb Designer to insert markup.",
            Foreground = GubbDark.TextBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        };
        content.Children.Add(_status);
        Content = content;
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

    private Button CreateInsertButton(string name, string kind)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var button = new Button
        {
            Content = CreateToolboxRow(name),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(0, 1, 0, 1),
            ToolTip = $"Insert a Gubb {name} at the active form caret, or drag it onto the canvas"
        };
        GubbDark.ApplyButton(button);
        button.Click += (_, _) =>
        {
            if (_suppressClickAfterDrag)
            {
                _suppressClickAfterDrag = false;
                return;
            }
            InsertSnippet(kind);
        };
        button.PreviewMouseLeftButtonDown += (_, args) =>
        {
            _suppressClickAfterDrag = false;
            _dragStart = args.GetPosition(this);
            _dragStarted = false;
        };
        button.PreviewMouseMove += (_, args) =>
        {
            if (args.LeftButton != MouseButtonState.Pressed || _dragStarted || !CanDrag())
                return;
            Point point = args.GetPosition(this);
            if (Math.Abs(point.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _dragStarted = true;
            var data = new DataObject(DesignerMargin.ToolboxDataFormat, kind);
            DragDrop.DoDragDrop(button, data, DragDropEffects.Copy);
            _suppressClickAfterDrag = true;
        };
        return button;
    }

    private static TextBlock CreateSectionHeading(string title, double topMargin = 0)
    {
        return new TextBlock
        {
            Text = title,
            Foreground = GubbDark.FocusBrush,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, topMargin, 0, 5)
        };
    }

    private static Grid CreateToolboxRow(string name)
    {
        var row = new Grid { MinHeight = 20 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        FrameworkElement glyph = CreateGlyph(name);
        Grid.SetColumn(glyph, 0);
        row.Children.Add(glyph);
        var label = new TextBlock
        {
            Text = name,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0)
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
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
                Child = new Border
                {
                    Width = 1,
                    Height = 7,
                    Background = GubbDark.FocusBrush,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 0)
                }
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
        if (!TryGetActiveDesigner(out DesignerMargin margin, out string message))
        {
            _status.Text = message;
            SetButtonsEnabled(false);
            return;
        }

        if (margin.Mode == DesignerViewMode.Design)
        {
            _status.Text = "Drag a control onto the rendered form to place it.";
            SetButtonsEnabled(true);
            return;
        }

        _status.Text = margin.Mode == DesignerViewMode.Source
            ? "Active form is in Source view. Insertions go to its caret."
            : "Active form is in Split view. Insertions go to its caret.";
        SetButtonsEnabled(true);
    }

    private void OnToolboxActivity(object sender, RoutedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        RefreshStatus();
    }

    private void SetButtonsEnabled(bool enabled)
    {
        foreach (Button button in _insertButtons)
        {
            button.IsEnabled = enabled;
        }
    }

    private void InsertSnippet(string kind)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryGetActiveDesigner(out DesignerMargin margin, out string message))
        {
            _status.Text = message;
            SetButtonsEnabled(false);
            return;
        }

        _status.Text = "Preparing control markup…";
        margin.RequestGeneratedSnippet(kind, status => _status.Text = status);
    }

    private bool CanDrag()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return TryGetActiveDesigner(out DesignerMargin margin, out _) && margin.Mode != DesignerViewMode.Source;
    }

    private bool TryGetActiveDesigner(out DesignerMargin margin, out string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        margin = null!;
        message = "Open an HTML form in Gubb Designer to insert markup.";
        if (_monitorSelection is null || _editorAdapters is null ||
            _monitorSelection.GetCurrentElementValue((uint)VSConstants.VSSELELEMID.SEID_DocumentFrame, out object frameValue) < 0 ||
            frameValue is not IVsWindowFrame frame)
        {
            return false;
        }

        IVsTextView? nativeView;
        try
        {
            nativeView = VsShellUtilities.GetTextView(frame);
        }
        catch (COMException)
        {
            message = "The active document does not expose a Visual Studio text view.";
            return false;
        }

        if (nativeView is null)
        {
            message = "The active document does not expose a Visual Studio text view.";
            return false;
        }

        IWpfTextViewHost? host = _editorAdapters.GetWpfTextViewHost(nativeView);
        if (host is null)
        {
            message = "The active document has no WPF editor host.";
            return false;
        }

        if (host.GetTextViewMargin(GubbDesignerMarginProvider.MarginName) is not DesignerMargin activeMargin ||
            !activeMargin.IsActivated)
        {
            message = "Open the active HTML form with Open in Gubb Designer before inserting markup.";
            return false;
        }

        margin = activeMargin;
        message = string.Empty;
        return true;
    }
}
