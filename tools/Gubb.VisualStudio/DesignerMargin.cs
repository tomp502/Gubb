using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;

namespace Gubb.VisualStudio;

internal enum DesignerViewMode
{
    Design,
    Split,
    Source
}

internal sealed class DesignerMargin : IWpfTextViewMargin
{
    private const double InitialSplitHeight = 250;
    private const double MinimumSplitHeight = 130;
    private const double MinimumSourceHeight = 150;
    private const double SourceStripHeight = 42;
    private readonly IWpfTextView _view;
    private readonly IWpfTextViewHost _host;
    private readonly IEditorOperations _editorOperations;
    private readonly Grid _root;
    private Grid? _canvas;
    private Thumb? _resizeThumb;
    private RadioButton[] _modeButtons = Array.Empty<RadioButton>();
    private bool _disposed;
    private bool _activated;
    private bool _hasInputOverride;
    private bool _previousInputOptionWasLocal;
    private bool _previousInputOption;
    private double _splitHeight = InitialSplitHeight;
    private DesignerViewMode _mode = DesignerViewMode.Split;

    public DesignerMargin(IWpfTextViewHost host, IEditorOperations editorOperations)
    {
        _host = host;
        _view = host.TextView;
        _editorOperations = editorOperations;
        _root = new Grid
        {
            Height = 0,
            Visibility = Visibility.Collapsed,
            Background = GubbDark.SurfaceBrush,
            ClipToBounds = true
        };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _view.Closed += OnViewClosed;
        _host.HostControl.SizeChanged += OnHostSizeChanged;
    }

    public FrameworkElement VisualElement => _root;
    public double MarginSize => _root.ActualHeight;
    public bool Enabled => !_disposed;
    public bool IsActivated => _activated && !_disposed;
    public DesignerViewMode Mode => _mode;

    public ITextViewMargin GetTextViewMargin(string marginName)
    {
        return string.Equals(marginName, GubbDesignerMarginProvider.MarginName, StringComparison.Ordinal)
            ? this
            : null!;
    }

    public void ShowDesigner()
    {
        if (_disposed)
        {
            return;
        }

        if (_canvas is null)
        {
            BuildContent();
        }

        _activated = true;
        _root.Visibility = Visibility.Visible;
        ApplyMode();
        if (_mode == DesignerViewMode.Design)
        {
            _canvas?.Focus();
        }
    }

    public void SetMode(DesignerViewMode mode)
    {
        if (_disposed || _mode == mode)
        {
            return;
        }

        if (mode == DesignerViewMode.Design)
        {
            SaveAndProhibitTextInput();
        }
        else if (_mode == DesignerViewMode.Design)
        {
            RestoreTextInputOption();
        }

        _mode = mode;
        ApplyMode();
        if (mode == DesignerViewMode.Design)
        {
            _canvas?.Focus();
        }
    }

    public bool TryInsert(string snippet, out string message)
    {
        if (!_activated || _disposed || _view.IsClosed)
        {
            message = "Open an HTML form in Gubb Designer before inserting markup.";
            return false;
        }

        if (_mode == DesignerViewMode.Design)
        {
            message = "Switch to Split or Source view before inserting markup.";
            return false;
        }

        if (!_editorOperations.InsertText(snippet))
        {
            message = "The active Visual Studio editor did not accept the insertion.";
            return false;
        }
        _view.VisualElement.Focus();
        message = "Markup inserted into the active form.";
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        RestoreTextInputOption();
        _disposed = true;
        _view.Closed -= OnViewClosed;
        _host.HostControl.SizeChanged -= OnHostSizeChanged;
        if (_resizeThumb is not null)
        {
            _resizeThumb.DragDelta -= ResizeDesigner;
            _resizeThumb.KeyDown -= ResizeDesignerByKeyboard;
        }
    }

    private void BuildContent()
    {
        var strip = new DockPanel
        {
            Height = SourceStripHeight,
            Margin = new Thickness(8, 3, 8, 3),
            LastChildFill = true
        };
        var title = new TextBlock
        {
            Text = "Gubb Designer",
            Foreground = GubbDark.TextBrush,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 16, 0)
        };
        DockPanel.SetDock(title, Dock.Left);
        strip.Children.Add(title);

        var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _modeButtons = new[]
        {
            CreateModeButton("Design", DesignerViewMode.Design),
            CreateModeButton("Split", DesignerViewMode.Split),
            CreateModeButton("Source", DesignerViewMode.Source)
        };
        foreach (RadioButton button in _modeButtons)
        {
            modes.Children.Add(button);
        }
        strip.Children.Add(modes);
        Grid.SetRow(strip, 0);
        _root.Children.Add(strip);

        _canvas = new Grid
        {
            Background = GubbDark.SurfaceBrush,
            Focusable = true,
            ToolTip = "Gubb Designer blank canvas"
        };
        var canvasBorder = new Border
        {
            Margin = new Thickness(8, 0, 8, 8),
            BorderBrush = GubbDark.EdgeBrush,
            BorderThickness = new Thickness(1),
            Background = GubbDark.SurfaceBrush,
            Child = new TextBlock
            {
                Text = "Empty canvas",
                Foreground = GubbDark.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        _canvas.Children.Add(canvasBorder);
        Grid.SetRow(_canvas, 1);
        _root.Children.Add(_canvas);

        _resizeThumb = new Thumb
        {
            Height = 6,
            Cursor = System.Windows.Input.Cursors.SizeNS,
            Background = GubbDark.SplitterBrush,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Focusable = true,
            ToolTip = "Resize designer and source"
        };
        GubbDark.ApplyResizeThumb(_resizeThumb);
        AutomationProperties.SetName(_resizeThumb, "Resize designer and source");
        _resizeThumb.DragDelta += ResizeDesigner;
        _resizeThumb.KeyDown += ResizeDesignerByKeyboard;
        Grid.SetRow(_resizeThumb, 2);
        _root.Children.Add(_resizeThumb);
    }

    private RadioButton CreateModeButton(string label, DesignerViewMode mode)
    {
        var button = new RadioButton
        {
            Content = label,
            IsChecked = _mode == mode,
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 4, 0),
            Focusable = true,
            ToolTip = $"Show the {label.ToLowerInvariant()} view"
        };
        GubbDark.ApplyRadioButton(button, _mode == mode);
        button.Checked += (_, _) => SetMode(mode);
        return button;
    }

    private void ApplyMode()
    {
        foreach (RadioButton button in _modeButtons)
        {
            bool selected = (button.Content as string) switch
            {
                "Design" => _mode == DesignerViewMode.Design,
                "Split" => _mode == DesignerViewMode.Split,
                "Source" => _mode == DesignerViewMode.Source,
                _ => false
            };
            button.IsChecked = selected;
            GubbDark.ApplyRadioButton(button, selected);
        }

        if (_canvas is null || _resizeThumb is null || !_activated)
        {
            return;
        }

        _canvas.Visibility = _mode == DesignerViewMode.Source ? Visibility.Collapsed : Visibility.Visible;
        _resizeThumb.Visibility = _mode == DesignerViewMode.Split ? Visibility.Visible : Visibility.Collapsed;
        _resizeThumb.IsEnabled = _mode == DesignerViewMode.Split;
        if (_mode == DesignerViewMode.Source)
        {
            _root.Height = SourceStripHeight + 6;
        }
        else if (_mode == DesignerViewMode.Split)
        {
            _root.Height = ClampSplitHeight(_splitHeight);
        }
        else
        {
            ExpandDesignSurface();
        }
    }

    private void ExpandDesignSurface()
    {
        double availableHeight = _host.HostControl.ActualHeight;
        if (availableHeight > 0)
        {
            _root.Height = availableHeight;
        }
    }

    private void SaveAndProhibitTextInput()
    {
        if (_hasInputOverride)
        {
            return;
        }

        IEditorOptions options = _view.Options;
        EditorOptionKey<bool> option = DefaultTextViewOptions.ViewProhibitUserInputId;
        _previousInputOptionWasLocal = options.IsOptionDefined(option, localScopeOnly: true);
        _previousInputOption = options.GetOptionValue(option);
        options.SetOptionValue(option, true);
        _hasInputOverride = true;
    }

    private void RestoreTextInputOption()
    {
        if (!_hasInputOverride)
        {
            return;
        }

        EditorOptionKey<bool> option = DefaultTextViewOptions.ViewProhibitUserInputId;
        if (_previousInputOptionWasLocal)
        {
            _view.Options.SetOptionValue(option, _previousInputOption);
        }
        else
        {
            _view.Options.ClearOptionValue(option);
        }
        _hasInputOverride = false;
    }

    private double ClampSplitHeight(double requestedHeight)
    {
        double availableHeight = _host.HostControl.ActualHeight;
        if (availableHeight <= MinimumSourceHeight)
        {
            return Math.Max(0, availableHeight * 0.5);
        }

        double maximumHeight = availableHeight - MinimumSourceHeight;
        double minimumHeight = Math.Min(MinimumSplitHeight, maximumHeight);
        return Math.Max(minimumHeight, Math.Min(maximumHeight, requestedHeight));
    }

    private void ResizeDesigner(object? sender, DragDeltaEventArgs args)
    {
        _splitHeight = ClampSplitHeight(_root.ActualHeight + args.VerticalChange);
        _root.Height = _splitHeight;
    }

    private void ResizeDesignerByKeyboard(object sender, KeyEventArgs args)
    {
        double delta = args.Key switch
        {
            Key.Up => -8,
            Key.Down => 8,
            _ => 0
        };
        if (delta == 0)
        {
            return;
        }

        _splitHeight = ClampSplitHeight(_root.ActualHeight + delta);
        _root.Height = _splitHeight;
        args.Handled = true;
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_activated || _canvas is null)
        {
            return;
        }

        if (_mode == DesignerViewMode.Design)
        {
            ExpandDesignSurface();
        }
        else if (_mode == DesignerViewMode.Split)
        {
            _root.Height = ClampSplitHeight(_splitHeight);
        }
    }

    private void OnViewClosed(object? sender, EventArgs args) => Dispose();
}
