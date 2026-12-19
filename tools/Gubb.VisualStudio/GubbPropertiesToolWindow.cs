using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Gubb.Designer.CanvasProtocol;

namespace Gubb.VisualStudio;

[Guid("2a384d91-0494-4769-a46c-2f55e7aa885d")]
public sealed class GubbPropertiesToolWindow : ToolWindowPane
{
    private readonly GubbPropertiesControl _control = new();

    public GubbPropertiesToolWindow() : base(null)
    {
        Caption = "Gubb Properties";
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

internal sealed class GubbPropertiesControl : UserControl, IVsSelectionEvents
{
    private readonly TextBlock _selection = new();
    private readonly TextBlock _size = new();
    private readonly TextBlock _status = new();
    private readonly TextBox _id = new();
    private readonly TextBox _classes = new();
    private readonly TextBox _width = new();
    private readonly TextBox _height = new();
    private readonly TextBox _text = new();
    private readonly TextBox _colour = new();
    private readonly Button _identityApply = new() { Content = "Apply" };
    private readonly Button _textApply = new() { Content = "Apply" };
    private readonly Button _colourApply = new() { Content = "Apply" };
    private IVsMonitorSelection? _monitorSelection;
    private uint _selectionCookie;
    private GubbDesignerDocumentPane? _pane;
    private DesignerSurface? _surface;
    private long _frameId;
    private int? _nodeIndex;
    private bool _hasValues;
    private bool _requestInFlight;
    private long _readVersion;
    private bool _canEditIdentitySize;
    private bool _canEditText;
    private bool _canEditColour;

    public GubbPropertiesControl()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Background = GubbDark.SurfaceBrush;
        Foreground = GubbDark.TextBrush;

        var content = new StackPanel { Margin = new Thickness(12) };
        content.Children.Add(new TextBlock
        {
            Text = "Gubb control",
            Foreground = GubbDark.FocusBrush,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 5)
        });
        content.Children.Add(StyleText(_selection, 15, FontWeights.SemiBold));
        content.Children.Add(StyleText(_size, 12, FontWeights.Normal));

        content.Children.Add(SectionHeading("IDENTITY AND SIZE", 14));
        AddField(content, "ID", _id);
        AddField(content, "Classes", _classes);
        AddField(content, "Width", _width);
        AddField(content, "Height", _height);
        _identityApply.Click += ApplyIdentityAndSize;
        content.Children.Add(StyledButton(_identityApply));

        content.Children.Add(SectionHeading("TEXT", 12));
        AddField(content, "Text or caption", _text);
        _textApply.Click += ApplyText;
        content.Children.Add(StyledButton(_textApply));

        content.Children.Add(SectionHeading("COLOUR", 12));
        AddField(content, "Inline colour", _colour);
        _colour.ToolTip = "Enter a CSS colour, or leave blank to clear the inline value.";
        _colourApply.Click += ApplyColour;
        content.Children.Add(StyledButton(_colourApply));
        content.Children.Add(StyleText(_status, 12, FontWeights.Normal));
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };

        Loaded += (_, _) =>
        {
            AttachSelectionEvents();
            RefreshTarget();
        };
        Unloaded += (_, _) => DisposeSelectionEvents();
        MouseEnter += (_, _) => RefreshTarget();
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
        _readVersion++;
        _requestInFlight = false;
        DetachSurface();
    }

    private void AttachSelectionEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_monitorSelection is not null && _selectionCookie == 0 && IsLoaded)
            _monitorSelection.AdviseSelectionEvents(this, out _selectionCookie);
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

    private static TextBlock StyleText(TextBlock block, double size, FontWeight weight)
    {
        block.Foreground = GubbDark.TextBrush;
        block.FontSize = size;
        block.FontWeight = weight;
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, 2, 0, 2);
        return block;
    }

    private static TextBlock SectionHeading(string title, double topMargin) => new()
    {
        Text = title,
        Foreground = GubbDark.FocusBrush,
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(2, topMargin, 0, 5)
    };

    private static void AddField(Panel content, string label, TextBox field)
    {
        content.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = GubbDark.TextBrush,
            Margin = new Thickness(0, 4, 0, 2)
        });
        field.Background = GubbDark.ButtonBrush;
        field.Foreground = GubbDark.TextBrush;
        field.BorderBrush = GubbDark.EdgeBrush;
        field.Padding = new Thickness(5, 3, 5, 3);
        content.Children.Add(field);
    }

    private static Button StyledButton(Button button)
    {
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.Margin = new Thickness(0, 5, 0, 0);
        GubbDark.ApplyButton(button);
        return button;
    }

    private void RefreshTarget()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        GubbDesignerDocumentPane? pane = GetActivePane();
        DesignerSurface? surface = pane?.Surface;
        if (!ReferenceEquals(_pane, pane) || !ReferenceEquals(_surface, surface))
        {
            DetachSurface();
            _pane = pane;
            _surface = surface;
            if (_surface is not null)
                _surface.SelectedNodeChanged += OnSelectedNodeChanged;
            _hasValues = false;
            _requestInFlight = false;
            _readVersion++;
            ClearFieldValues();
        }

        if (surface is null || !surface.IsActivated)
        {
            _frameId = 0;
            _nodeIndex = null;
            _selection.Text = "No active Gubb Designer form";
            _size.Text = string.Empty;
            SetFieldsEnabled(false);
            ClearFieldValues();
            SetReason("Open an HTML form in Gubb Designer and select a control.");
            return;
        }

        long frameId = surface.CurrentSelectionFrameId;
        int? nodeIndex = surface.CurrentSelectedNodeIndex;
        if (_frameId != frameId || _nodeIndex != nodeIndex)
        {
            bool draftWasDiscarded = HasDraftChanges();
            _hasValues = false;
            _requestInFlight = false;
            _readVersion++;
            SetFieldsEnabled(false);
            SetReason(draftWasDiscarded ? "Selection changed. The unapplied draft was discarded." : string.Empty);
            _frameId = frameId;
            _nodeIndex = nodeIndex;
        }

        if (nodeIndex is not int selectedNode)
        {
            _selection.Text = "No control selected";
            _size.Text = string.Empty;
            SetFieldsEnabled(false);
            ClearFieldValues();
            SetReason("Select a control on the rendered form to edit its properties.");
            return;
        }

        if (_hasValues || _requestInFlight)
            return;

        _requestInFlight = true;
        long readVersion = ++_readVersion;
        DesignerSurface activeSurface = surface;
        activeSurface.RequestProperties(frameId, selectedNode, result =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!IsLoaded)
                return;
            if (readVersion != _readVersion)
            {
                RefreshTarget();
                return;
            }
            _requestInFlight = false;
            if (!IsCurrentTarget(activeSurface, frameId, selectedNode))
            {
                RefreshTarget();
                return;
            }
            if (result is null)
            {
                _selection.Text = "Properties unavailable";
                SetReason("The form changed. Wait for the preview to refresh, then select the control again.");
                return;
            }

            ShowProperties(result);
        });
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

    private void ShowProperties(CanvasControlProperties properties)
    {
        _selection.Text = properties.ControlType;
        _size.Text = properties.HasMeasuredPlacement
            ? $"Measured {properties.MeasuredWidth:0.#} × {properties.MeasuredHeight:0.#} DIP"
            : "Measured geometry unavailable for this element";
        _id.Text = properties.Id;
        _classes.Text = properties.Classes;
        _width.Text = properties.Width;
        _height.Text = properties.Height;
        _text.Text = properties.Text ?? string.Empty;
        _colour.Text = properties.Colour;
        _loadedId = properties.Id;
        _loadedClasses = properties.Classes;
        _loadedWidth = properties.Width;
        _loadedHeight = properties.Height;
        _loadedText = properties.Text ?? string.Empty;
        _loadedColour = properties.Colour;
        _id.IsEnabled = properties.CanEditIdentitySize;
        _classes.IsEnabled = properties.CanEditIdentitySize;
        _width.IsEnabled = properties.CanEditIdentitySize;
        _height.IsEnabled = properties.CanEditIdentitySize;
        _text.IsEnabled = properties.Text is not null;
        _colour.IsEnabled = properties.CanEditColour;
        _identityApply.IsEnabled = properties.CanEditIdentitySize;
        _textApply.IsEnabled = properties.Text is not null;
        _colourApply.IsEnabled = properties.CanEditColour;
        _canEditIdentitySize = properties.CanEditIdentitySize;
        _canEditText = properties.Text is not null;
        _canEditColour = properties.CanEditColour;
        string restriction = properties.EditRestriction;
        _id.ToolTip = _classes.ToolTip = _width.ToolTip = _height.ToolTip =
            properties.CanEditIdentitySize ? null : restriction;
        _text.ToolTip = properties.Text is null ? restriction : null;
        _colour.ToolTip = properties.CanEditColour ? "Enter a CSS colour, or leave blank to clear the inline value." : restriction;
        _hasValues = true;
        SetReason(restriction);
    }

    private void ApplyIdentityAndSize(object sender, RoutedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_surface is null || _nodeIndex is not int selectedNode)
            return;

        DesignerSurface targetSurface = _surface;
        long targetFrameId = _frameId;
        string id = _id.Text;
        string classes = _classes.Text;
        string width = _width.Text;
        string height = _height.Text;
        bool confirmIdChange = !string.IsNullOrEmpty(_loadedId) &&
            !string.Equals(id, _loadedId, StringComparison.Ordinal);
        if (confirmIdChange && MessageBox.Show(
                "Changing this ID does not update CSS selectors or references elsewhere in the form. Those references will keep the old ID. Continue?",
                "Rename Gubb control ID", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (!IsCurrentTarget(targetSurface, targetFrameId, selectedNode))
        {
            SetReason("The active form or selection changed. No properties were applied.");
            return;
        }

        SubmitEdit(new CanvasPropertyEdit
        {
            Group = "identity-size",
            Id = id,
            Classes = classes,
            Width = width,
            Height = height,
            ConfirmIdChange = confirmIdChange
        }, targetSurface, targetFrameId, selectedNode);
    }

    private void ApplyText(object sender, RoutedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_surface is not DesignerSurface surface || _nodeIndex is not int nodeIndex)
            return;
        SubmitEdit(new CanvasPropertyEdit { Group = "text", Text = _text.Text }, surface, _frameId, nodeIndex);
    }

    private void ApplyColour(object sender, RoutedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_surface is not DesignerSurface surface || _nodeIndex is not int nodeIndex)
            return;
        SubmitEdit(new CanvasPropertyEdit { Group = "colour", Colour = _colour.Text }, surface, _frameId, nodeIndex);
    }

    private void SubmitEdit(CanvasPropertyEdit edit, DesignerSurface surface, long frameId, int nodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!IsCurrentTarget(surface, frameId, nodeIndex))
        {
            SetReason("Selection changed. Select the edited control again before applying these values.");
            return;
        }

        SetApplyEnabled(false);
        surface.ApplyPropertyEdit(frameId, nodeIndex, edit,
            () => IsCurrentTarget(surface, frameId, nodeIndex), (success, message) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SetReason(message);
            if (success && IsCurrentTarget(surface, frameId, nodeIndex))
            {
                RecordAppliedValues(edit);
            }
            else
            {
                if (IsCurrentTarget(surface, frameId, nodeIndex))
                    SetAvailableApplyButtonsEnabled();
            }
        });
    }

    private bool IsCurrentTarget(DesignerSurface surface, long frameId, int nodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        GubbDesignerDocumentPane? activePane = GetActivePane();
        return ReferenceEquals(_surface, surface) &&
            ReferenceEquals(activePane, _pane) &&
            ReferenceEquals(_pane?.Surface, surface) &&
            surface.CurrentSelectionFrameId == frameId &&
            surface.CurrentSelectedNodeIndex == nodeIndex &&
            surface.IsActivated;
    }

    private void RecordAppliedValues(CanvasPropertyEdit edit)
    {
        switch (edit.Group)
        {
            case "identity-size":
                _loadedId = edit.Id;
                _loadedClasses = edit.Classes;
                _loadedWidth = edit.Width;
                _loadedHeight = edit.Height;
                break;
            case "text":
                _loadedText = edit.Text;
                break;
            case "colour":
                _loadedColour = edit.Colour;
                break;
        }
    }

    private bool HasDraftChanges()
    {
        return _hasValues &&
            (!string.Equals(_id.Text, _loadedId, StringComparison.Ordinal) ||
             !string.Equals(_classes.Text, _loadedClasses, StringComparison.Ordinal) ||
             !string.Equals(_width.Text, _loadedWidth, StringComparison.Ordinal) ||
             !string.Equals(_height.Text, _loadedHeight, StringComparison.Ordinal) ||
             !string.Equals(_text.Text, _loadedText, StringComparison.Ordinal) ||
             !string.Equals(_colour.Text, _loadedColour, StringComparison.Ordinal));
    }

    private string _loadedId = string.Empty;
    private string _loadedClasses = string.Empty;
    private string _loadedWidth = string.Empty;
    private string _loadedHeight = string.Empty;
    private string _loadedText = string.Empty;
    private string _loadedColour = string.Empty;
    private void SetFieldsEnabled(bool enabled)
    {
        _id.IsEnabled = enabled;
        _classes.IsEnabled = enabled;
        _width.IsEnabled = enabled;
        _height.IsEnabled = enabled;
        _text.IsEnabled = enabled;
        _colour.IsEnabled = enabled;
        _identityApply.IsEnabled = enabled;
        _textApply.IsEnabled = enabled;
        _colourApply.IsEnabled = enabled;
    }

    private void ClearFieldValues()
    {
        _id.Text = string.Empty;
        _classes.Text = string.Empty;
        _width.Text = string.Empty;
        _height.Text = string.Empty;
        _text.Text = string.Empty;
        _colour.Text = string.Empty;
        _hasValues = false;
    }

    private void SetApplyEnabled(bool enabled)
    {
        _identityApply.IsEnabled = enabled;
        _textApply.IsEnabled = enabled;
        _colourApply.IsEnabled = enabled;
    }

    private void SetAvailableApplyButtonsEnabled()
    {
        _identityApply.IsEnabled = _canEditIdentitySize;
        _textApply.IsEnabled = _canEditText;
        _colourApply.IsEnabled = _canEditColour;
    }

    private void SetReason(string reason)
    {
        _status.Text = reason;
        _status.Visibility = string.IsNullOrWhiteSpace(reason) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSelectedNodeChanged(long frameId, int? nodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        RefreshTarget();
    }

    private void DetachSurface()
    {
        if (_surface is not null)
            _surface.SelectedNodeChanged -= OnSelectedNodeChanged;
        _surface = null;
    }
}
