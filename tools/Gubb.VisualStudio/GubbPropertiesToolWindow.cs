using System;
using System.Linq;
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
    private sealed record SharedValueDraft(string Property, string Path, string Selector,
        int RuleIndex, int DeclarationIndex, string Value);

    private sealed record PropertiesDraft(System.Collections.Generic.Dictionary<string, string> Values,
        string? EventName, string? HandlerKey, string? MethodName,
        System.Collections.Generic.List<SharedValueDraft> SharedValues);

    private readonly TextBlock _selection = new();
    private readonly TextBlock _size = new();
    private readonly TextBlock _status = new();
    private readonly StackPanel _origins = new();
    private readonly ComboBox _eventSelector = new();
    private readonly TextBox _handlerKey = new();
    private readonly TextBox _methodName = new();
    private readonly TextBlock _eventStatus = new();
    private readonly Button _regenerateControls = new() { Content = "Regenerate controls" };
    private readonly Button _createHandler = new() { Content = "Create handler" };
    private readonly Button _bindHandler = new() { Content = "Bind handler" };
    private readonly Button _goToHandler = new() { Content = "Go to handler" };
    private CanvasControlProperties? _currentProperties;
    private bool _updatingEventFields;
    private readonly System.Collections.Generic.Dictionary<string, TextBox> _sharedValueFields = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Generic.Dictionary<string, string> _loadedSharedValues = new(StringComparer.OrdinalIgnoreCase);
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
    private PropertiesDraft? _pendingRefreshDraft;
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
        content.Children.Add(SectionHeading("CSS CASCADE", 14));
        content.Children.Add(_origins);
        content.Children.Add(SectionHeading("C# CODE BEHIND", 14));
        _eventSelector.DisplayMemberPath = nameof(CanvasAuthoredEvent.EventName);
        _eventSelector.Background = GubbDark.ButtonBrush;
        _eventSelector.Foreground = GubbDark.TextBrush;
        _eventSelector.BorderBrush = GubbDark.EdgeBrush;
        _eventSelector.SelectionChanged += OnEventChanged;
        content.Children.Add(_eventSelector);
        AddField(content, "Handler key", _handlerKey);
        AddField(content, "C# method", _methodName);
        content.Children.Add(StyleText(_eventStatus, 12, FontWeights.Normal));
        _regenerateControls.Click += (_, _) => RunCodeBehindAction("regenerate-controls");
        _createHandler.Click += (_, _) => RunCodeBehindAction("create-handler");
        _bindHandler.Click += (_, _) => RunCodeBehindAction("bind-handler");
        _goToHandler.Click += (_, _) => RunCodeBehindAction("go-to-handler");
        content.Children.Add(StyledButton(_regenerateControls));
        content.Children.Add(StyledButton(_createHandler));
        content.Children.Add(StyledButton(_bindHandler));
        content.Children.Add(StyledButton(_goToHandler));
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
            _pendingRefreshDraft = null;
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
        PropertiesDraft? preservedDraft = null;
        if (_frameId != frameId || _nodeIndex != nodeIndex)
        {
            bool draftWasDiscarded = HasDraftChanges();
            bool sameSelection = nodeIndex is not null && nodeIndex == _nodeIndex &&
                surface.CurrentSelectionWasPreservedAcrossRefresh;
            if (sameSelection)
            {
                if (_hasValues && draftWasDiscarded)
                    _pendingRefreshDraft = CaptureDraft();
                preservedDraft = _pendingRefreshDraft;
            }
            else
            {
                _pendingRefreshDraft = null;
            }

            _hasValues = false;
            _requestInFlight = false;
            _readVersion++;
            SetFieldsEnabled(false);
            SetReason(draftWasDiscarded && !sameSelection
                ? "Selection changed. The unapplied draft was discarded."
                : string.Empty);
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
            if (preservedDraft is not null)
            {
                RestoreDraft(preservedDraft);
                if (ReferenceEquals(_pendingRefreshDraft, preservedDraft))
                    _pendingRefreshDraft = null;
            }
        });
    }

    private PropertiesDraft CaptureDraft()
    {
        var values = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        CaptureValue("id", _id, _loadedId);
        CaptureValue("classes", _classes, _loadedClasses);
        CaptureValue("width", _width, _loadedWidth);
        CaptureValue("height", _height, _loadedHeight);
        CaptureValue("text", _text, _loadedText);
        CaptureValue("colour", _colour, _loadedColour);

        string? eventName = (_eventSelector.SelectedItem as CanvasAuthoredEvent)?.EventName;
        string? handlerKey = HasCodeDraftChanges() ? _handlerKey.Text : null;
        string? methodName = HasCodeDraftChanges() ? _methodName.Text : null;
        var sharedValues = new System.Collections.Generic.List<SharedValueDraft>();
        foreach (var item in _sharedValueFields)
        {
            if (string.Equals(item.Value.Text, _loadedSharedValues[item.Key], StringComparison.Ordinal))
                continue;

            CanvasPropertyOrigin? origin = _currentProperties?.Origins.FirstOrDefault(candidate =>
                string.Equals(candidate.Property, item.Key, StringComparison.OrdinalIgnoreCase));
            if (origin is not null)
                sharedValues.Add(new SharedValueDraft(item.Key, origin.Path, origin.Selector,
                    origin.RuleIndex, origin.DeclarationIndex, item.Value.Text));
        }

        return new PropertiesDraft(values, eventName, handlerKey, methodName, sharedValues);

        void CaptureValue(string name, TextBox field, string loadedValue)
        {
            if (!string.Equals(field.Text, loadedValue, StringComparison.Ordinal))
                values.Add(name, field.Text);
        }
    }

    private void RestoreDraft(PropertiesDraft draft)
    {
        bool draftWasDropped = false;
        CanvasControlProperties properties = _currentProperties!;
        foreach (var item in draft.Values)
        {
            bool supported = item.Key switch
            {
                "id" or "classes" or "width" or "height" => properties.CanEditIdentitySize,
                "text" => properties.Text is not null,
                "colour" => properties.CanEditColour,
                _ => false
            };
            if (supported)
                Field(item.Key).Text = item.Value;
            else
                draftWasDropped = true;
        }

        bool eventStillExists = draft.EventName is not null && properties.Events.Any(item =>
            string.Equals(item.EventName, draft.EventName, StringComparison.Ordinal));
        if (draft.HandlerKey is not null || draft.MethodName is not null)
        {
            if (eventStillExists)
            {
                _eventSelector.SelectedItem = properties.Events.First(item =>
                    string.Equals(item.EventName, draft.EventName, StringComparison.Ordinal));
                if (draft.HandlerKey is not null) _handlerKey.Text = draft.HandlerKey;
                if (draft.MethodName is not null) _methodName.Text = draft.MethodName;
            }
            else
            {
                draftWasDropped = true;
            }
        }

        foreach (SharedValueDraft sharedDraft in draft.SharedValues)
        {
            CanvasPropertyOrigin? origin = properties.Origins.FirstOrDefault(candidate =>
                string.Equals(candidate.Property, sharedDraft.Property, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.Path, sharedDraft.Path, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.Selector, sharedDraft.Selector, StringComparison.Ordinal) &&
                candidate.RuleIndex == sharedDraft.RuleIndex &&
                candidate.DeclarationIndex == sharedDraft.DeclarationIndex && candidate.Editable);
            if (origin is not null && _sharedValueFields.TryGetValue(sharedDraft.Property, out TextBox? field))
                field.Text = sharedDraft.Value;
            else
                draftWasDropped = true;
        }

        if (draftWasDropped)
            SetReason("A draft was discarded because its source or editable CSS declaration changed.");

        TextBox Field(string name) => name switch
        {
            "id" => _id,
            "classes" => _classes,
            "width" => _width,
            "height" => _height,
            "text" => _text,
            "colour" => _colour,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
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
        ThreadHelper.ThrowIfNotOnUIThread();
        _currentProperties = properties;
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
        _updatingEventFields = true;
        _eventSelector.ItemsSource = properties.Events;
        _eventSelector.SelectedIndex = properties.Events.Count > 0 ? 0 : -1;
        _updatingEventFields = false;
        UpdateEventFields();
        _origins.Children.Clear();
        _sharedValueFields.Clear();
        _loadedSharedValues.Clear();
        foreach (string property in new[] { "width", "height", "color" })
        {
            CanvasPropertyOrigin? origin = properties.Origins.Find(item =>
                string.Equals(item.Property, property, StringComparison.OrdinalIgnoreCase));
            if (origin is null)
                continue;

            AddOrigin(property, origin);
        }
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
        SetCodeActionsEnabled(true);
        SetReason(restriction);
    }

    private void OnEventChanged(object sender, SelectionChangedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_updatingEventFields)
            return;

        if (HasCodeDraftChanges() &&
            MessageBox.Show("Changing the event selection will discard the unapplied handler key or method name. Continue?",
                "Discard code-behind draft", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _updatingEventFields = true;
            _eventSelector.SelectedItem = _eventSelector.Items
                .Cast<CanvasAuthoredEvent>()
                .FirstOrDefault(item => item.EventName == _loadedEventName);
            _updatingEventFields = false;
            return;
        }

        UpdateEventFields();
    }

    private void UpdateEventFields()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_eventSelector.SelectedItem is not CanvasAuthoredEvent selected)
        {
            _handlerKey.Text = string.Empty;
            _methodName.Text = string.Empty;
            _eventStatus.Text = "This control has no authored event available.";
            _handlerKey.IsEnabled = false;
            _methodName.IsEnabled = false;
            SetCodeActionsEnabled(false);
            return;
        }

        string defaultKey = MakeHandlerKey(_currentProperties?.Id ?? string.Empty, selected.EventName);
        _handlerKey.Text = selected.HandlerKey.Length > 0 ? selected.HandlerKey : defaultKey;
        _methodName.Text = MakeMethodName(_currentProperties?.Id ?? string.Empty, selected.EventName);
        _loadedEventName = selected.EventName;
        _loadedHandlerKey = _handlerKey.Text;
        _loadedMethodName = _methodName.Text;
        bool canEdit = selected.IsSupported && _currentProperties is not null;
        _handlerKey.IsEnabled = canEdit;
        _methodName.IsEnabled = canEdit;
        _eventStatus.Text = selected.IsSupported
            ? selected.HandlerKey.Length > 0
                ? $"Uses handler key '{selected.HandlerKey}'."
                : "No handler key is bound yet."
            : selected.UnsupportedReason;
        SetCodeActionsEnabled(_currentProperties is not null);
    }

    private void SetCodeActionsEnabled(bool enabled)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        bool hasProperties = enabled && _currentProperties is not null;
        bool eventIsSupported = hasProperties && _eventSelector.SelectedItem is CanvasAuthoredEvent { IsSupported: true };
        _regenerateControls.IsEnabled = hasProperties;
        _createHandler.IsEnabled = eventIsSupported;
        _bindHandler.IsEnabled = eventIsSupported;
        _goToHandler.IsEnabled = eventIsSupported &&
            _eventSelector.SelectedItem is CanvasAuthoredEvent { HandlerKey.Length: > 0 };
    }

    private void RunCodeBehindAction(string action)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_surface is null || _nodeIndex is not int nodeIndex || _currentProperties is null)
            return;

        CanvasAuthoredEvent? selectedEvent = _eventSelector.SelectedItem as CanvasAuthoredEvent;
        if (action != "regenerate-controls" && selectedEvent is null)
            return;
        if (selectedEvent is { IsSupported: false })
        {
            SetReason(selectedEvent.UnsupportedReason);
            return;
        }

        DesignerSurface targetSurface = _surface;
        long frameId = _frameId;
        CanvasControlProperties properties = _currentProperties;
        string eventName = selectedEvent?.EventName ?? string.Empty;
        string handlerKey = action == "go-to-handler" && selectedEvent is { HandlerKey.Length: > 0 }
            ? selectedEvent.HandlerKey
            : _handlerKey.Text.Trim();
        string methodName = _methodName.Text.Trim();
        if (!IsCurrentTarget(targetSurface, frameId, nodeIndex))
        {
            SetReason("The active form or selection changed. No code-behind action was started.");
            return;
        }

        SetCodeActionsEnabled(false);
        targetSurface.ExecuteCodeBehindAction(frameId, nodeIndex, properties, action,
            eventName, handlerKey, methodName,
            () => IsCurrentTarget(targetSurface, frameId, nodeIndex),
            (success, message) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (!IsCurrentTarget(targetSurface, frameId, nodeIndex))
                    return;
                SetReason(message);
                SetCodeActionsEnabled(true);
                if (success && (action == "bind-handler" || action == "create-handler") && selectedEvent is not null)
                {
                    if (action == "bind-handler" || action == "create-handler")
                        selectedEvent.HandlerKey = handlerKey;
                    _loadedHandlerKey = _handlerKey.Text;
                    _loadedMethodName = _methodName.Text;
                }
            });
    }

    private static string MakeHandlerKey(string controlId, string eventName)
    {
        string key = $"{controlId}_{eventName}";
        var result = new System.Text.StringBuilder(key.Length + 1);
        foreach (char character in key)
            result.Append(char.IsLetterOrDigit(character) || character == '_' ? character : '_');
        if (result.Length == 0 || char.IsDigit(result[0]))
            result.Insert(0, '_');
        return result.ToString();
    }

    private static string MakeMethodName(string controlId, string eventName)
    {
        string[] parts = $"{controlId} {eventName}".Split(new[] { ' ', '-', '_', '.', ':' },
            StringSplitOptions.RemoveEmptyEntries);
        return "On" + string.Concat(parts.Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
    }

    private void AddOrigin(string property, CanvasPropertyOrigin origin)
    {
        var detail = new TextBlock
        {
            Text = $"{property}: {origin.Origin}",
            Foreground = GubbDark.TextBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        };
        string source = origin.Path.Length == 0
            ? origin.Selector
            : $"{origin.Path} · {origin.Selector} · line {origin.Line}, column {origin.Column}";
        detail.Text += source.Length == 0 ? string.Empty : $"\n{source}";
        if (origin.Value.Length > 0)
            detail.Text += $"\nValue: {origin.Value}";
        if (origin.Reason.Length > 0)
            detail.Text += origin.Important ? $"\nWarning: {origin.Reason}" : $"\n{origin.Reason}";
        _origins.Children.Add(detail);

        TextBox? sharedValue = null;
        if (origin.Editable)
        {
            sharedValue = new TextBox { Text = origin.Value };
            AddField(_origins, $"Shared {property} value", sharedValue);
            _sharedValueFields[property] = sharedValue;
            _loadedSharedValues[property] = origin.Value;
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var navigate = StyledButton(new Button { Content = "Go to CSS declaration", Padding = new Thickness(7, 3, 7, 3) });
        navigate.IsEnabled = origin.Path.Length > 0 && origin.Line > 0;
        navigate.Click += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            NavigateToCss(origin);
        };
        actions.Children.Add(navigate);

        var edit = StyledButton(new Button { Content = "Edit shared rule", Padding = new Thickness(7, 3, 7, 3) });
        edit.IsEnabled = origin.Editable;
        edit.Click += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ApplySharedRule(property, origin, sharedValue!, edit);
        };
        actions.Children.Add(edit);
        _origins.Children.Add(actions);
    }

    private void NavigateToCss(CanvasPropertyOrigin origin)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string failure = string.Empty;
        if (_pane is null || !_pane.NavigateToCssDeclaration(origin.Path, origin.Line, origin.Column, out failure))
        {
            SetReason(failure.Length == 0 ? "Could not open the CSS declaration." : failure);
            return;
        }

        SetReason($"Opened {origin.Path} at line {origin.Line}, column {origin.Column}.");
    }

    private void ApplySharedRule(string property, CanvasPropertyOrigin origin, TextBox valueField, Button button)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_pane is null || _surface is null || _nodeIndex is not int nodeIndex)
            return;

        GubbDesignerDocumentPane targetPane = _pane;
        DesignerSurface targetSurface = _surface;
        long frameId = _frameId;
        string value = valueField.Text;
        if (!IsCurrentTarget(targetSurface, frameId, nodeIndex))
        {
            SetReason("The active form or selection changed. No CSS edit was started.");
            return;
        }

        if (MessageBox.Show(
                $"This edits the shared CSS rule '{origin.Selector}' in '{origin.Path}'. Every control matching that selector may change. Continue?",
                "Edit shared CSS rule", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (!ReferenceEquals(_pane, targetPane) || !ReferenceEquals(_surface, targetSurface) ||
            !IsCurrentTarget(targetSurface, frameId, nodeIndex) ||
            !string.Equals(valueField.Text, value, StringComparison.Ordinal))
        {
            SetReason("The active form, selection or CSS value changed while confirming. No CSS edit was started.");
            return;
        }

        button.IsEnabled = false;
        bool started = targetPane.ApplySharedCssEdit(frameId, nodeIndex,
            new CanvasSharedCssEdit
            {
                Property = property,
                Value = value,
                Path = origin.Path,
                RuleIndex = origin.RuleIndex,
                DeclarationIndex = origin.DeclarationIndex
            },
            () => IsCurrentTarget(targetSurface, frameId, nodeIndex),
            (success, message) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                SetReason(message);
                if (success && IsCurrentTarget(targetSurface, frameId, nodeIndex))
                {
                    _hasValues = false;
                    RefreshTarget();
                }
                else if (IsCurrentTarget(targetSurface, frameId, nodeIndex))
                {
                    button.IsEnabled = true;
                }
            });
        if (!started)
            button.IsEnabled = true;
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
                SetAvailableApplyButtonsEnabled();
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
        if (!_hasValues)
            return false;

        bool sharedCssChanged = _sharedValueFields.Any(item =>
            !string.Equals(item.Value.Text, _loadedSharedValues[item.Key], StringComparison.Ordinal));
        return sharedCssChanged ||
            HasCodeDraftChanges() ||
            (!string.Equals(_id.Text, _loadedId, StringComparison.Ordinal) ||
             !string.Equals(_classes.Text, _loadedClasses, StringComparison.Ordinal) ||
             !string.Equals(_width.Text, _loadedWidth, StringComparison.Ordinal) ||
             !string.Equals(_height.Text, _loadedHeight, StringComparison.Ordinal) ||
             !string.Equals(_text.Text, _loadedText, StringComparison.Ordinal) ||
             !string.Equals(_colour.Text, _loadedColour, StringComparison.Ordinal));
    }

    private bool HasCodeDraftChanges() =>
        !string.Equals(_handlerKey.Text, _loadedHandlerKey, StringComparison.Ordinal) ||
        !string.Equals(_methodName.Text, _loadedMethodName, StringComparison.Ordinal);

    private string _loadedId = string.Empty;
    private string _loadedClasses = string.Empty;
    private string _loadedWidth = string.Empty;
    private string _loadedHeight = string.Empty;
    private string _loadedText = string.Empty;
    private string _loadedColour = string.Empty;
    private string _loadedEventName = string.Empty;
    private string _loadedHandlerKey = string.Empty;
    private string _loadedMethodName = string.Empty;
    private void SetFieldsEnabled(bool enabled)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _id.IsEnabled = enabled;
        _classes.IsEnabled = enabled;
        _width.IsEnabled = enabled;
        _height.IsEnabled = enabled;
        _text.IsEnabled = enabled;
        _colour.IsEnabled = enabled;
        _identityApply.IsEnabled = enabled;
        _textApply.IsEnabled = enabled;
        _colourApply.IsEnabled = enabled;
        _eventSelector.IsEnabled = enabled;
        _handlerKey.IsEnabled = enabled;
        _methodName.IsEnabled = enabled;
        SetCodeActionsEnabled(enabled);
    }

    private void ClearFieldValues()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _id.Text = string.Empty;
        _classes.Text = string.Empty;
        _width.Text = string.Empty;
        _height.Text = string.Empty;
        _text.Text = string.Empty;
        _colour.Text = string.Empty;
        _updatingEventFields = true;
        _eventSelector.ItemsSource = null;
        _eventSelector.SelectedIndex = -1;
        _handlerKey.Text = string.Empty;
        _methodName.Text = string.Empty;
        _eventStatus.Text = string.Empty;
        _updatingEventFields = false;
        _currentProperties = null;
        SetCodeActionsEnabled(false);
        _origins.Children.Clear();
        _sharedValueFields.Clear();
        _loadedSharedValues.Clear();
        _hasValues = false;
        _loadedEventName = string.Empty;
        _loadedHandlerKey = string.Empty;
        _loadedMethodName = string.Empty;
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
