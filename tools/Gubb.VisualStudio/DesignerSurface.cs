using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;
using Gubb.Designer;
using Gubb.Designer.CanvasProtocol;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;

namespace Gubb.VisualStudio;

internal enum DesignerViewMode { Design, Split, Source }

internal sealed class DesignerSurface : IDisposable, IVsUpdateSolutionEvents
{
    private const double InitialSplitHeight = 250;
    private const double MinimumSplitHeight = 130;
    private const double DefaultPreviewWidth = 640;
    private const double DefaultPreviewHeight = 480;
    private const double SourceStripHeight = 42;
    internal const string ToolboxDataFormat = "Gubb.VisualStudio.ControlKind";
    private readonly IWpfTextView _view;
    private readonly FrameworkElement _sourceWorkspace;
    private readonly Grid _body;
    private bool _htmlSourceSelected = true;
    private readonly ITextBuffer _buffer;
    private readonly ITextUndoHistoryRegistry _undoHistories;
    private readonly CSharpCodeBehindService _codeBehind;
    private readonly IVsHierarchy _hierarchy;
    private readonly uint _itemId;
    private string _formPath;
    private string _projectRoot;
    private DesignerProject? _project;
    private int _projectRequest;
    private IVsSolutionBuildManager? _buildManager;
    private uint _buildCookie;
    private bool _readingProject;
    private CanvasCssDocumentCapture? _cssCapture;
    private string[] _resolvedCssPaths = Array.Empty<string>();
    private string _lastCssBufferStamp = string.Empty;
    private string _lastCssDiskStamp = string.Empty;
    private string _displayedCssBufferStamp = string.Empty;
    private string _displayedCssDiskStamp = string.Empty;
    private double _displayedWidth;
    private double _displayedHeight;
    private double _displayedScale;
    private readonly DispatcherTimer _refreshTimer;
    private readonly CanvasWorkerClient _worker = new();
    private readonly Grid _root;
    private Grid? _canvas;
    private Grid? _viewport;
    private Image? _preview;
    private TextBlock? _status;
    private Rectangle? _dropLine;
    private Rectangle? _selectedControlOutline;
    private Thumb? _resizeRightThumb;
    private Thumb? _resizeBottomThumb;
    private Thumb? _resizeCornerThumb;
    private TextBlock? _resizeFeedback;
    private Border? _dropContainer;
    private Thumb? _resizeThumb;
    private RadioButton[] _modeButtons = Array.Empty<RadioButton>();
    private ITextSnapshot? _lastRequestedSnapshot;
    private ITextSnapshot? _displayedSnapshot;
    private long _requestId;
    private long _latestRenderRequestId;
    private ITrackingPoint? _propertySelectionPin;
    private long _displayedFrameId;
    private IReadOnlyList<CanvasSourceControl> _displayedSourceControls = Array.Empty<CanvasSourceControl>();
    private int? _selectedNodeIndex;
    private long _selectedNodeFrameId;
    private long _selectionGeneration;
    private bool _disposed;
    private bool _applyingPropertyEdit;
    private bool _activated;
    private bool _hasInputOverride;
    private bool _previousInputOptionWasLocal;
    private bool _previousInputOption;
    private Point? _structureDragStart;
    private Point _structureDragPoint;
    private int? _structureDragNodeIndex;
    private long _structureDragFrameId;
    private ITextSnapshot? _structureDragSnapshot;
    private bool _structureDragStarted;
    private CanvasDropHint? _structureDropHint;
    private long _structureDragGeneration;
    private bool _structureProbeInFlight;
    private double _resizeChangeWidth;
    private double _resizeChangeHeight;
    private long _resizeFrameId;
    private int? _resizeNodeIndex;
    private ITextSnapshot? _resizeSnapshot;
    private double _splitHeight = InitialSplitHeight;
    private DesignerViewMode _mode = DesignerViewMode.Split;

    public DesignerSurface(
        IWpfTextView htmlView,
        ITextBuffer buffer,
        string formPath,
        ITextUndoHistoryRegistry undoHistories,
        CSharpCodeBehindService codeBehind,
        IVsHierarchy hierarchy,
        uint itemId,
        FrameworkElement sourceWorkspace)
    {
        _view = htmlView ?? throw new ArgumentNullException(nameof(htmlView));
        _buffer = buffer;
        _undoHistories = undoHistories;
        _codeBehind = codeBehind;
        _hierarchy = hierarchy;
        _itemId = itemId;
        _sourceWorkspace = sourceWorkspace ?? throw new ArgumentNullException(nameof(sourceWorkspace));
        _formPath = string.IsNullOrWhiteSpace(formPath) ? string.Empty : Path.GetFullPath(formPath);
        _projectRoot = string.Empty;
        _root = new Grid { Visibility = Visibility.Collapsed, Background = GubbDark.SurfaceBrush, ClipToBounds = true };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _body = new Grid();
        _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(InitialSplitHeight) });
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_body, 1);
        _root.Children.Add(_body);
        _refreshTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Background, RefreshTick, _root.Dispatcher);
        _view.Closed += OnViewClosed;
        _view.Caret.PositionChanged += OnCaretPositionChanged;
        _body.SizeChanged += OnBodySizeChanged;
    }

    public FrameworkElement VisualElement => _root;
    public bool IsActivated => _activated && !_disposed;
    public DesignerViewMode Mode => _mode;
    public long CurrentSelectionFrameId => _selectedNodeFrameId;
    public int? CurrentSelectedNodeIndex => _selectedNodeIndex;
    public bool CurrentSelectionWasPreservedAcrossRefresh { get; private set; }
    public long CurrentFrameId => _displayedFrameId;
    public IReadOnlyList<CanvasSourceControl> CurrentFrameSourceControls => _displayedSourceControls;
    public event Action<IReadOnlyList<string>, bool>? CssPathsChanged;
    public event Action<long, int?>? SelectedNodeChanged;
    public event Action<long, IReadOnlyList<CanvasSourceControl>, int?>? FrameSourceControlsChanged;
    public event Action? HtmlSourceSelectionRequested;

    public void RequestProperties(long frameId, int nodeIndex, Action<CanvasControlProperties?> completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryCreatePropertyRequest("properties", frameId, nodeIndex, out CanvasRequest? request,
                out ITextSnapshot? snapshot, out string cssBufferStamp, out string cssDiskStamp, out _))
        {
            completed(null);
            return;
        }

        _ = ReadPropertiesAsync(request!, snapshot!, frameId, nodeIndex, cssBufferStamp, cssDiskStamp, completed);
    }

    public void ExecuteCodeBehindAction(long frameId, int nodeIndex, string action, string eventName,
        string handlerKey, string methodName,
        Func<bool> targetIsActive, Action<bool, string> completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string operation = action switch
        {
            "create-handler" or "bind-handler" => "set-event",
            "go-to-handler" => "properties",
            _ => "code-behind"
        };
        if (!TryCreatePropertyRequest(operation, frameId, nodeIndex, out CanvasRequest? request,
                out ITextSnapshot? snapshot, out string cssBufferStamp, out string cssDiskStamp, out string failure))
        {
            completed(false, failure);
            return;
        }

        if (operation == "set-event")
            request!.EventEdit = new CanvasEventEdit { EventName = eventName, HandlerKey = handlerKey };

        _ = ExecuteCodeBehindActionAsync(request!, snapshot!, frameId, nodeIndex, cssBufferStamp,
            cssDiskStamp, action, handlerKey, methodName, targetIsActive, completed);
    }

    private async System.Threading.Tasks.Task ExecuteCodeBehindActionAsync(CanvasRequest request,
        ITextSnapshot snapshot, long frameId, int nodeIndex, string cssBufferStamp, string cssDiskStamp,
        string action, string handlerKey, string methodName,
        Func<bool> targetIsActive, Action<bool, string> completed)
    {
        CanvasCodeModel? codeModel = null;
        CanvasSourceReplacement? replacement = null;
        if (action != "go-to-handler")
        {
            CanvasResponse? response;
            try
            {
                response = await _worker.SendAsync(request).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                completed(false, action == "regenerate-controls"
                    ? $"Could not read the form code model: {error.Message}"
                    : $"Could not prepare the event binding: {error.Message}");
                return;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool requestIsCurrent = IsCurrentPropertyRequest(
                request, snapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp);
            if (!requestIsCurrent || !targetIsActive())
            {
                completed(false, action == "regenerate-controls"
                    ? "The form or selected control changed. No code-behind edit was started."
                    : "The form or selected control changed. No source was changed.");
                return;
            }

            bool responseIsCurrent = response is { Success: true, CodeModel: not null } &&
                response.RequestId == request.RequestId && response.FrameId == frameId;
            if (!responseIsCurrent)
            {
                completed(false, response?.Error is { Length: > 0 } error
                    ? error
                    : "The canvas worker did not return a current code model.");
                return;
            }

            codeModel = response!.CodeModel;
            if (request.Operation == "set-event")
            {
                if (response.Replacement is null || response.SelectedNodeIndex != nodeIndex)
                {
                    completed(false, response.Error.Length > 0
                        ? response.Error
                        : "The canvas worker did not return the requested event binding.");
                    return;
                }

                replacement = response.Replacement;
            }
        }
        else if (!IsCurrentPropertyRequest(request, snapshot, frameId, nodeIndex,
                     cssBufferStamp, cssDiskStamp) || !targetIsActive())
        {
            completed(false, "The form or selected control changed. No source was changed.");
            return;
        }

        bool StillCurrent()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return IsCurrentPropertyRequest(request, snapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp) &&
                targetIsActive();
        }

        _ = _codeBehind.ExecuteAsync(_hierarchy, _itemId, _formPath, action, codeModel,
            handlerKey, methodName, _buffer, snapshot, replacement, StillCurrent, completed);
    }

    public void ApplyPropertyEdit(long frameId, int nodeIndex, CanvasPropertyEdit propertyEdit,
        Func<bool> targetIsActive, Action<bool, string> completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryCreatePropertyRequest("set-property", frameId, nodeIndex, out CanvasRequest? request,
                out ITextSnapshot? snapshot, out string cssBufferStamp, out string cssDiskStamp, out string failure))
        {
            completed(false, failure);
            return;
        }

        request!.PropertyEdit = propertyEdit;
        _ = ApplyPropertyEditAsync(request, snapshot!, frameId, nodeIndex, cssBufferStamp, cssDiskStamp,
            targetIsActive, completed);
    }

    public void ApplySharedCssPropertyEdit(long frameId, int nodeIndex, CanvasSharedCssEdit cssEdit,
        ITextBuffer cssBuffer, Func<bool> targetIsActive, Action<bool, string> completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryCreatePropertyRequest("set-css-property", frameId, nodeIndex, out CanvasRequest? request,
                out ITextSnapshot? sourceSnapshot, out string cssBufferStamp, out string cssDiskStamp, out string failure,
                allowNewlyOpenedCssBuffer: true))
        {
            completed(false, failure);
            return;
        }

        string targetPath = Path.GetFullPath(cssEdit.Path);
        CanvasCssDraft? capturedTarget = request!.CssDrafts.FirstOrDefault(draft =>
            string.Equals(Path.GetFullPath(draft.Path), targetPath, StringComparison.OrdinalIgnoreCase));
        ITextSnapshot targetSnapshot = cssBuffer.CurrentSnapshot;
        if (capturedTarget is null || !string.Equals(capturedTarget.Text, targetSnapshot.GetText(), StringComparison.Ordinal))
        {
            completed(false, "The CSS editor buffer changed before the edit started. Refresh the preview and try again.");
            return;
        }

        request.SharedCssEdit = cssEdit;
        _sharedCssEditInFlight = true;
        _ = ApplySharedCssPropertyEditAsync(request, sourceSnapshot!, targetSnapshot, targetPath, cssBuffer,
            frameId, nodeIndex, cssBufferStamp, cssDiskStamp, targetIsActive, completed);
    }

    private async System.Threading.Tasks.Task ApplySharedCssPropertyEditAsync(CanvasRequest request,
        ITextSnapshot sourceSnapshot, ITextSnapshot targetSnapshot, string targetPath, ITextBuffer cssBuffer,
        long frameId, int nodeIndex, string cssBufferStamp, string cssDiskStamp,
        Func<bool> targetIsActive, Action<bool, string> completed)
    {
        CanvasResponse? response = null;
        try
        {
            response = await _worker.SendAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            CompleteSharedCssEdit();
            completed(false, $"Could not update the shared CSS declaration: {ex.Message}");
            return;
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!IsCurrentPropertyRequest(request, sourceSnapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp,
                allowNewlyOpenedCssBuffer: true))
        {
            CompleteSharedCssEdit();
            completed(false, "The form or CSS changed before the edit could be applied. No source was changed.");
            return;
        }

        if (!ReferenceEquals(targetSnapshot, cssBuffer.CurrentSnapshot))
        {
            CompleteSharedCssEdit();
            completed(false, "The target CSS buffer changed before the edit could be applied. No source was changed.");
            return;
        }

        if (response is not { Success: true, CssReplacement: not null } ||
            response.RequestId != request.RequestId || response.FrameId != frameId ||
            response.SelectedNodeIndex != nodeIndex)
        {
            CompleteSharedCssEdit();
            completed(false, response?.Error is { Length: > 0 } error
                ? error
                : "The canvas worker did not return the requested CSS edit. No source was changed.");
            return;
        }

        if (!targetIsActive())
        {
            CompleteSharedCssEdit();
            completed(false, "The active form or selected control changed. No source was changed.");
            return;
        }

        CanvasCssReplacement replacement = response.CssReplacement;
        if (!string.Equals(Path.GetFullPath(replacement.Path), targetPath, StringComparison.OrdinalIgnoreCase))
        {
            CompleteSharedCssEdit();
            completed(false, "The canvas worker returned a CSS path other than the opened target. No source was changed.");
            return;
        }

        if (replacement.Offset < 0 || replacement.Length < 0 ||
            replacement.Offset > targetSnapshot.Length || replacement.Length > targetSnapshot.Length - replacement.Offset)
        {
            CompleteSharedCssEdit();
            completed(false, "The canvas worker returned an invalid CSS path or range. No source was changed.");
            return;
        }

        if (!_undoHistories.TryGetHistory(cssBuffer, out ITextUndoHistory history))
        {
            CompleteSharedCssEdit();
            completed(false, "Visual Studio did not provide undo history for this CSS file, so no source was changed.");
            return;
        }

        try
        {
            if (!targetIsActive() || !ReferenceEquals(targetSnapshot, cssBuffer.CurrentSnapshot))
            {
                CompleteSharedCssEdit();
                completed(false, "The active form or CSS editor changed. No source was changed.");
                return;
            }

            using ITextUndoTransaction transaction = history.CreateTransaction("Edit shared Gubb CSS property");
            using ITextEdit edit = cssBuffer.CreateEdit();
            if (!edit.Replace(replacement.Offset, replacement.Length, replacement.Text))
            {
                transaction.Cancel();
                CompleteSharedCssEdit();
                completed(false, "Visual Studio did not accept the CSS edit.");
                return;
            }

            ITextSnapshot? applied = edit.Apply();
            if (applied is null || edit.Canceled)
            {
                transaction.Cancel();
                CompleteSharedCssEdit();
                completed(false, "Visual Studio did not accept the CSS edit.");
                return;
            }

            transaction.Complete();
            CompleteSharedCssEdit();
            completed(true, "Shared CSS declaration updated. The selector may affect other matching controls. Use Visual Studio Undo or Save.");
        }
        catch (Exception ex)
        {
            CompleteSharedCssEdit();
            completed(false, $"Could not apply the CSS edit: {ex.Message}");
        }
    }

    private void CompleteSharedCssEdit()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _sharedCssEditInFlight = false;
        if (_activated && !_disposed && !_view.IsClosed)
        {
            _refreshTimer.Stop();
            _refreshTimer.Start();
        }
    }

    private bool TryCreatePropertyRequest(string operation, long frameId, int nodeIndex,
        out CanvasRequest? request, out ITextSnapshot? snapshot, out string cssBufferStamp,
        out string cssDiskStamp, out string failure, bool allowNewlyOpenedCssBuffer = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        request = null;
        snapshot = null;
        cssBufferStamp = string.Empty;
        cssDiskStamp = string.Empty;
        failure = "The form changed. Wait for the preview to refresh, then try again.";

        if (_disposed || !_activated || _view.IsClosed || _viewport is null || _cssCapture is null ||
            _displayedSnapshot is not ITextSnapshot displayed ||
            !ReferenceEquals(displayed, _buffer.CurrentSnapshot) || frameId != _displayedFrameId ||
            _selectedNodeFrameId != frameId || _selectedNodeIndex != nodeIndex)
            return false;

        double width = _viewport.ActualWidth;
        double height = _viewport.ActualHeight;
        double scale = VisualTreeHelper.GetDpi(_viewport).DpiScaleX;
        if (_mode != DesignerViewMode.Source &&
            (Math.Abs(width - _displayedWidth) > 1 || Math.Abs(height - _displayedHeight) > 1 ||
             Math.Abs(scale - _displayedScale) > 0.001))
            return false;

        List<CanvasCssDraft> cssDrafts;
        try
        {
            if (operation == "properties")
            {
                _cssCapture.CaptureStamp(out cssBufferStamp, _resolvedCssPaths);
                cssDrafts = new List<CanvasCssDraft>();
            }
            else
            {
                cssDrafts = _cssCapture.Capture(out cssBufferStamp, _resolvedCssPaths);
            }
        }
        catch (Exception ex)
        {
            failure = $"Could not read open CSS documents: {ex.Message}";
            return false;
        }

        cssDiskStamp = GetResolvedCssDiskStamp();
        bool cssBufferChanged = !string.Equals(cssBufferStamp, _displayedCssBufferStamp, StringComparison.Ordinal);
        bool cssDiskChanged = !string.Equals(cssDiskStamp, _displayedCssDiskStamp, StringComparison.Ordinal);
        if (cssDiskChanged || (cssBufferChanged && !allowNewlyOpenedCssBuffer))
            return false;

        snapshot = displayed;
        request = new CanvasRequest
        {
            RequestId = ++_requestId,
            Operation = operation,
            FormPath = operation == "properties" ? string.Empty : _formPath,
            Project = _project,
            ProjectRoot = operation == "properties" ? string.Empty : _projectRoot,
            Html = operation == "properties" ? string.Empty : displayed.GetText(),
            CssDrafts = operation == "properties" ? new List<CanvasCssDraft>() : cssDrafts,
            Width = operation == "properties" ? 0 : _displayedWidth,
            Height = operation == "properties" ? 0 : _displayedHeight,
            Scale = operation == "properties" ? 0 : _displayedScale,
            FrameId = frameId,
            NodeIndex = nodeIndex
        };
        failure = string.Empty;
        return true;
    }

    private async System.Threading.Tasks.Task ReadPropertiesAsync(CanvasRequest request, ITextSnapshot snapshot,
        long frameId, int nodeIndex, string cssBufferStamp, string cssDiskStamp,
        Action<CanvasControlProperties?> completed)
    {
        CanvasResponse? response = null;
        try
        {
            response = await _worker.SendAsync(request).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!IsCurrentPropertyRequest(request, snapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp))
        {
            completed(null);
            return;
        }

        completed(response is { Success: true, Properties: not null } &&
            response.RequestId == request.RequestId && response.FrameId == frameId &&
            response.Properties.NodeIndex == nodeIndex && response.SelectedNodeIndex == nodeIndex
                ? response.Properties
                : null);
    }

    private async System.Threading.Tasks.Task ApplyPropertyEditAsync(CanvasRequest request, ITextSnapshot snapshot,
        long frameId, int nodeIndex, string cssBufferStamp, string cssDiskStamp,
        Func<bool> targetIsActive, Action<bool, string> completed)
    {
        CanvasResponse? response = null;
        try
        {
            response = await _worker.SendAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            completed(false, $"Could not update the selected control: {ex.Message}");
            return;
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!IsCurrentPropertyRequest(request, snapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp) ||
            response is not { Success: true } || response.RequestId != request.RequestId ||
            response.FrameId != frameId || response.SelectedNodeIndex != nodeIndex || !targetIsActive())
        {
            completed(false, response?.Error is { Length: > 0 } error
                ? error
                : "The form or its CSS changed before the edit could be applied. No source was changed.");
            return;
        }

        if (response.Replacement is null)
        {
            completed(true, "Properties are unchanged.");
            return;
        }

        if (response.Replacement.Offset < 0 || response.Replacement.Length < 0 ||
            response.Replacement.Offset > snapshot.Length ||
            response.Replacement.Length > snapshot.Length - response.Replacement.Offset)
        {
            completed(false, "The canvas worker returned an invalid source range. No source was changed.");
            return;
        }

        if (!_undoHistories.TryGetHistory(_buffer, out ITextUndoHistory history))
        {
            completed(false, "Visual Studio did not provide undo history for this form, so no source was changed.");
            return;
        }

        try
        {
            if (!targetIsActive())
            {
                completed(false, "The active form or selected control changed. No source was changed.");
                return;
            }

            CanvasSourceControl? selectedControl = _displayedSourceControls.FirstOrDefault(control => control.NodeIndex == nodeIndex);
            ITrackingPoint? propertySelectionPin = selectedControl is null
                ? null
                : snapshot.CreateTrackingPoint(selectedControl.StartOffset, PointTrackingMode.Negative);
            using ITextUndoTransaction transaction = history.CreateTransaction("Edit Gubb control properties");
            using ITextEdit edit = _buffer.CreateEdit();
            if (!edit.Replace(response.Replacement.Offset, response.Replacement.Length, response.Replacement.Text))
            {
                transaction.Cancel();
                completed(false, "Visual Studio did not accept the property edit.");
                return;
            }

            _applyingPropertyEdit = true;
            ITextSnapshot? applied;
            try
            {
                applied = edit.Apply();
            }
            finally
            {
                _applyingPropertyEdit = false;
            }
            if (applied is null || edit.Canceled)
            {
                transaction.Cancel();
                completed(false, "Visual Studio did not accept the property edit.");
                return;
            }

            transaction.Complete();
            _propertySelectionPin = propertySelectionPin;
            _lastRequestedSnapshot = null;
            _displayedSnapshot = null;
            _refreshTimer.Stop();
            _refreshTimer.Start();
            completed(true, "Property edit applied. Use Visual Studio Undo or Save.");
        }
        catch (Exception ex)
        {
            completed(false, $"Could not apply the property edit: {ex.Message}");
        }
    }

    private bool IsCurrentPropertyRequest(CanvasRequest request, ITextSnapshot snapshot, long frameId,
        int nodeIndex, string cssBufferStamp, string cssDiskStamp, bool allowNewlyOpenedCssBuffer = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed || !_activated || _view.IsClosed || !ReferenceEquals(request.Project, _project) ||
            _viewport is null || !ReferenceEquals(snapshot, _buffer.CurrentSnapshot) ||
            !ReferenceEquals(snapshot, _displayedSnapshot) || request.FrameId != _displayedFrameId ||
            _selectedNodeFrameId != frameId || _selectedNodeIndex != nodeIndex ||
            (_mode != DesignerViewMode.Source &&
             (Math.Abs(_viewport.ActualWidth - _displayedWidth) > 1 ||
              Math.Abs(_viewport.ActualHeight - _displayedHeight) > 1 ||
              Math.Abs(VisualTreeHelper.GetDpi(_viewport).DpiScaleX - _displayedScale) > 0.001)))
            return false;

        try
        {
            string currentCssBufferStamp = CaptureCurrentCssBufferStamp();
            string currentCssDiskStamp = GetResolvedCssDiskStamp();
            bool requestMatchesDisplayedCss = allowNewlyOpenedCssBuffer ||
                string.Equals(cssBufferStamp, _displayedCssBufferStamp, StringComparison.Ordinal);
            return requestMatchesDisplayedCss &&
                string.Equals(cssDiskStamp, _displayedCssDiskStamp, StringComparison.Ordinal) &&
                string.Equals(currentCssBufferStamp, cssBufferStamp, StringComparison.Ordinal) &&
                string.Equals(currentCssDiskStamp, cssDiskStamp, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void SetHtmlSourceSelected(bool selected) => _htmlSourceSelected = selected;

    public void ConfigureSource(
        string formPath,
        string projectRoot,
        IVsRunningDocumentTable? runningDocuments,
        IVsRunningDocumentTable4? runningDocuments4,
        IVsEditorAdaptersFactoryService? adapters,
        ITextDocumentFactoryService? documents)
    {
        if (_disposed) return;
        InvalidateDropHint();
        ClearSelectedControl();
        _formPath = Path.GetFullPath(formPath);
        _projectRoot = Path.GetFullPath(projectRoot);
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_buildManager is null && Package.GetGlobalService(typeof(SVsSolutionBuildManager)) is IVsSolutionBuildManager manager &&
            ErrorHandler.Succeeded(manager.AdviseUpdateSolutionEvents(this, out _buildCookie)))
            _buildManager = manager;
        _ = ReadProjectAsync();
        bool canCaptureOpenCss = runningDocuments is not null &&
            runningDocuments4 is not null &&
            adapters is not null &&
            documents is not null;
        _cssCapture = canCaptureOpenCss
            ? new CanvasCssDocumentCapture(
                runningDocuments!,
                runningDocuments4!,
                adapters!,
                documents!,
                _projectRoot)
            : null;
        _lastRequestedSnapshot = null;
        _displayedSnapshot = null;
    }

    private async System.Threading.Tasks.Task ReadProjectAsync()
    {
        int request = ++_projectRequest;
        _readingProject = true;
        _project = null;
        _displayedSnapshot = null;
        _view.Properties.RemoveProperty(typeof(GubbHtmlSuggestions));
        try
        {
            DesignerProject project = await _codeBehind.ReadProjectAsync(_hierarchy, _itemId, _formPath);
            if (_disposed || _view.IsClosed || request != _projectRequest) return;
            project.RequireForm(_formPath);
            _project = project;

            var suggestions = await System.Threading.Tasks.Task.Run(() => GubbHtmlSuggestions.Read(project, _formPath));
            if (_disposed || _view.IsClosed || request != _projectRequest) return;
            if (suggestions is not null)
                _view.Properties.AddProperty(typeof(GubbHtmlSuggestions), suggestions);
        }
        catch (Exception error)
        {
            if (!_disposed && request == _projectRequest) SetStatus(error.Message);
        }
        finally
        {
            if (request == _projectRequest)
            {
                _readingProject = false;
                _lastRequestedSnapshot = null;
            }
        }
    }

    int IVsUpdateSolutionEvents.OnActiveProjectCfgChange(IVsHierarchy hierarchy)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!_disposed && (hierarchy is null || ReferenceEquals(hierarchy, _hierarchy)))
            _ = ReadProjectAsync();
        return VSConstants.S_OK;
    }

    int IVsUpdateSolutionEvents.UpdateSolution_Done(int succeeded, int modified, int cancelled)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!_disposed && succeeded != 0 && cancelled == 0) _ = ReadProjectAsync();
        return VSConstants.S_OK;
    }

    int IVsUpdateSolutionEvents.UpdateSolution_Begin(ref int cancel) => VSConstants.S_OK;
    int IVsUpdateSolutionEvents.UpdateSolution_StartUpdate(ref int cancel) => VSConstants.S_OK;
    int IVsUpdateSolutionEvents.UpdateSolution_Cancel() => VSConstants.S_OK;

    public void ShowDesigner()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed)
            return;

        if (_canvas is null) BuildContent();
        _activated = true;
        _root.Visibility = Visibility.Visible;
        ApplyMode();
        _refreshTimer.Start();
        if (_mode == DesignerViewMode.Design) _canvas?.Focus();
    }

    public void SetMode(DesignerViewMode mode)
    {
        if (_disposed || _mode == mode)
            return;

        CancelStructureDrag("The designer view changed. The move was cancelled.");
        CancelControlResize();
        InvalidateDropHint();
        _selectionGeneration++;
        ClearSelectedControl();
        if (mode == DesignerViewMode.Design) SaveAndProhibitTextInput();
        else if (_mode == DesignerViewMode.Design) RestoreTextInputOption();
        _mode = mode;
        _lastRequestedSnapshot = null;
        _displayedSnapshot = null;
        if (_activated) _refreshTimer.Start();
        ApplyMode();
        if (mode == DesignerViewMode.Design) _canvas?.Focus();
    }

    public void RequestGeneratedSnippet(string kind, Action<string> reportStatus)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!DesignerToolboxCatalogue.CanInsertInVisualStudio(kind))
        {
            reportStatus("This control is unavailable in the Visual Studio toolbox.");
            return;
        }
        _ = InsertGeneratedSnippetAsync(kind, reportStatus);
    }

    private async System.Threading.Tasks.Task InsertGeneratedSnippetAsync(string kind, Action<string> reportStatus)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!_activated || _disposed || _view.IsClosed)
        {
            reportStatus("Open an HTML form in Gubb Designer before inserting markup.");
            return;
        }

        if (!_htmlSourceSelected)
        {
            reportStatus("Select the HTML source tab before inserting control markup.");
            return;
        }

        if (_mode == DesignerViewMode.Design)
        {
            reportStatus("Drag the control onto the rendered form in Design view, or switch to Split or Source to insert at the caret.");
            return;
        }

        if (_readingProject || _renderInFlight || _dropInFlight)
        {
            reportStatus("Wait for the current canvas operation to finish, then try again.");
            return;
        }

        if (_cssCapture is null)
        {
            reportStatus("Visual Studio did not provide running document services to capture open CSS edits.");
            return;
        }

        try
        {
        ITextSnapshot snapshot = _buffer.CurrentSnapshot;
        SnapshotPoint caretPoint = _view.Caret.Position.BufferPosition;
        if (!ReferenceEquals(caretPoint.Snapshot.TextBuffer, _buffer))
        {
            reportStatus("Visual Studio's active caret is not mapped to the form source buffer; no markup was inserted.");
            return;
        }
        int caret = caretPoint.TranslateTo(snapshot, PointTrackingMode.Positive).Position;
        if (caret < 0 || caret > snapshot.Length)
        {
            reportStatus("The active caret is outside the current form buffer.");
            return;
        }
        string cssBufferStamp = CaptureCurrentCssBufferStamp();
        string cssDiskStamp = GetResolvedCssDiskStamp();
        List<CanvasCssDraft> cssDrafts = _cssCapture.Capture(out _, _resolvedCssPaths);
        long requestId = ++_requestId;
        DesignerViewMode mode = _mode;
        var request = new CanvasRequest
        {
            RequestId = requestId,
            Operation = "snippet",
            FormPath = _formPath,
            Project = _project,
            ProjectRoot = _projectRoot,
            Html = snapshot.GetText(),
            CssDrafts = cssDrafts,
            ControlKind = kind,
            InsertionOffset = caret
        };
        reportStatus("Preparing control markup…");
        _dropInFlight = true;
            CanvasResponse response = await _worker.SendAsync(request);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool requestIsNoLongerApplicable = _disposed || !ReferenceEquals(request.Project, _project) ||
                _view.IsClosed ||
                mode != _mode ||
                !_htmlSourceSelected ||
                !ReferenceEquals(snapshot, _buffer.CurrentSnapshot);
            if (requestIsNoLongerApplicable)
            {
                reportStatus("The form or its CSS changed before markup was ready. Try again.");
                return;
            }

            bool openCssChanged = !string.Equals(
                cssBufferStamp,
                CaptureCurrentCssBufferStamp(),
                StringComparison.Ordinal);
            if (openCssChanged)
            {
                reportStatus("The form or its CSS changed before markup was ready. Try again.");
                return;
            }

            bool diskCssChanged = !string.Equals(
                cssDiskStamp,
                GetResolvedCssDiskStamp(),
                StringComparison.Ordinal);
            if (diskCssChanged)
            {
                reportStatus("The form or its CSS changed before markup was ready. Try again.");
                return;
            }
            bool responseIsInvalid = !response.Success ||
                response.RequestId != request.RequestId ||
                response.InsertionOffset != request.InsertionOffset ||
                string.IsNullOrEmpty(response.InsertionMarkup);
            if (responseIsInvalid)
            {
                reportStatus(response.Error.Length > 0 ? response.Error : "Gubb could not prepare valid control markup.");
                return;
            }
            ApplyMarkup(snapshot, caret, response.InsertionMarkup, reportStatus);
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!_disposed) reportStatus($"Could not prepare control markup: {ex.Message}");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _dropInFlight = false;
            if (!_disposed && !_view.IsClosed) RefreshTick(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThreadHelper.ThrowIfNotOnUIThread();
        _buildManager?.UnadviseUpdateSolutionEvents(_buildCookie);
        _view.Properties.RemoveProperty(typeof(GubbHtmlSuggestions));
        FinishStructureDrag();
        CancelControlResize();
        InvalidateDropHint();
        _refreshTimer.Stop();
        RestoreTextInputOption();
        _view.Closed -= OnViewClosed;
        _view.Caret.PositionChanged -= OnCaretPositionChanged;
        if (_viewport is not null) { _viewport.DragLeave -= OnCanvasDragLeave; _viewport.SizeChanged -= OnViewportSizeChanged; }
        if (_viewport is not null)
        {
            _viewport.MouseMove -= OnCanvasMouseMove;
            _viewport.MouseLeftButtonUp -= OnCanvasMouseLeftButtonUp;
            _viewport.LostMouseCapture -= OnCanvasLostMouseCapture;
        }
        if (_canvas is not null) _canvas.PreviewKeyDown -= OnCanvasPreviewKeyDown;
        _body.SizeChanged -= OnBodySizeChanged;
        _worker.Dispose();
        if (_resizeThumb is not null) { _resizeThumb.DragDelta -= ResizeDesigner; _resizeThumb.KeyDown -= ResizeDesignerByKeyboard; }
        if (_resizeRightThumb is not null) DetachControlResizeThumb(_resizeRightThumb);
        if (_resizeBottomThumb is not null) DetachControlResizeThumb(_resizeBottomThumb);
        if (_resizeCornerThumb is not null) DetachControlResizeThumb(_resizeCornerThumb);
    }

    private void BuildContent()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var strip = new DockPanel { Height = SourceStripHeight, Margin = new Thickness(8, 3, 8, 3), LastChildFill = true };
        var title = new TextBlock { Text = "Gubb Designer", Foreground = GubbDark.TextBrush, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 16, 0) };
        DockPanel.SetDock(title, Dock.Left); strip.Children.Add(title);
        var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _modeButtons = new[] { CreateModeButton("Design", DesignerViewMode.Design), CreateModeButton("Split", DesignerViewMode.Split), CreateModeButton("Source", DesignerViewMode.Source) };
        foreach (RadioButton button in _modeButtons) modes.Children.Add(button);
        strip.Children.Add(modes); Grid.SetRow(strip, 0); _root.Children.Add(strip);

        _canvas = new Grid { Background = GubbDark.SurfaceBrush, Focusable = true, AllowDrop = true, ToolTip = "Gubb Designer rendered form" };
        _viewport = new Grid { Background = GubbDark.SurfaceBrush, ClipToBounds = true, AllowDrop = true };
        _preview = new Image { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
        _viewport.Children.Add(_preview);
        var accent = new SolidColorBrush(Color.FromRgb(38, 198, 218));
        _selectedControlOutline = new Rectangle { Stroke = accent, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _viewport.Children.Add(_selectedControlOutline);
        _resizeRightThumb = CreateControlResizeThumb(Cursors.SizeWE, "Resize control width", ResizeAxis.Width);
        _resizeBottomThumb = CreateControlResizeThumb(Cursors.SizeNS, "Resize control height", ResizeAxis.Height);
        _resizeCornerThumb = CreateControlResizeThumb(Cursors.SizeNWSE, "Resize control width and height", ResizeAxis.Both);
        _viewport.Children.Add(_resizeRightThumb);
        _viewport.Children.Add(_resizeBottomThumb);
        _viewport.Children.Add(_resizeCornerThumb);
        _resizeFeedback = new TextBlock
        {
            Foreground = GubbDark.TextBrush,
            Background = new SolidColorBrush(Color.FromArgb(220, 24, 27, 32)),
            Padding = new Thickness(4, 2, 4, 2),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _viewport.Children.Add(_resizeFeedback);
        _dropLine = new Rectangle { Fill = accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _dropContainer = new Border { BorderBrush = accent, BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(20, 38, 198, 218)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _viewport.Children.Add(_dropContainer);
        _viewport.Children.Add(_dropLine);
        _status = new TextBlock { Text = "Waiting for canvas viewport layout…", Foreground = GubbDark.TextBrush, Background = GubbDark.SurfaceBrush, Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        var surface = new Grid();
        var border = new Border { Margin = new Thickness(8, 0, 8, 8), BorderBrush = GubbDark.EdgeBrush, BorderThickness = new Thickness(1), Background = GubbDark.SurfaceBrush, ClipToBounds = true, Child = _viewport };
        surface.Children.Add(border);
        surface.Children.Add(_status);
        _canvas.Children.Add(surface);
        _viewport.DragOver += OnCanvasDragOver;
        _viewport.DragLeave += OnCanvasDragLeave;
        _viewport.SizeChanged += OnViewportSizeChanged;
        _viewport.MouseLeftButtonDown += OnCanvasMouseLeftButtonDown;
        _viewport.MouseMove += OnCanvasMouseMove;
        _viewport.MouseLeftButtonUp += OnCanvasMouseLeftButtonUp;
        _viewport.LostMouseCapture += OnCanvasLostMouseCapture;
        _canvas.PreviewKeyDown += OnCanvasPreviewKeyDown;
        _canvas.ContextMenu = CreateStructureContextMenu();
        _viewport.Drop += OnCanvasDrop;
        Grid.SetRow(_canvas, 0); _body.Children.Add(_canvas);
        Grid.SetRow(_sourceWorkspace, 2); _body.Children.Add(_sourceWorkspace);

        _resizeThumb = new Thumb { Height = 6, Cursor = Cursors.SizeNS, Background = GubbDark.SplitterBrush, HorizontalAlignment = HorizontalAlignment.Stretch, Focusable = true, ToolTip = "Resize designer and source" };
        GubbDark.ApplyResizeThumb(_resizeThumb); AutomationProperties.SetName(_resizeThumb, "Resize designer and source");
        _resizeThumb.DragDelta += ResizeDesigner; _resizeThumb.KeyDown += ResizeDesignerByKeyboard; Grid.SetRow(_resizeThumb, 1); _body.Children.Add(_resizeThumb);
    }

    private RadioButton CreateModeButton(string label, DesignerViewMode mode)
    {
        var button = new RadioButton { Content = label, IsChecked = _mode == mode, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 4, 0), Focusable = true, ToolTip = $"Show the {label.ToLowerInvariant()} view" };
        GubbDark.ApplyRadioButton(button, _mode == mode); button.Checked += (_, _) => SetMode(mode); return button;
    }

    private enum ResizeAxis { Width, Height, Both }

    private Thumb CreateControlResizeThumb(Cursor cursor, string name, ResizeAxis axis)
    {
        var thumb = new Thumb
        {
            Width = 9,
            Height = 9,
            Cursor = cursor,
            Background = GubbDark.FocusBrush,
            BorderBrush = GubbDark.SurfaceBrush,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Tag = axis,
            ToolTip = name,
            Focusable = true
        };
        AutomationProperties.SetName(thumb, name);
        thumb.DragStarted += OnControlResizeStarted;
        thumb.DragDelta += OnControlResizeDelta;
        thumb.DragCompleted += OnControlResizeCompleted;
        return thumb;
    }

    private void DetachControlResizeThumb(Thumb thumb)
    {
        thumb.DragStarted -= OnControlResizeStarted;
        thumb.DragDelta -= OnControlResizeDelta;
        thumb.DragCompleted -= OnControlResizeCompleted;
    }

    private ContextMenu CreateStructureContextMenu()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var menu = new ContextMenu();
        MenuItem delete = CreateStructureMenuItem("Delete", "delete");
        MenuItem duplicate = CreateStructureMenuItem("Duplicate", "duplicate");
        menu.Items.Add(delete);
        menu.Items.Add(duplicate);
        menu.Opened += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool operationIsIdle = !_dropInFlight && !_renderInFlight && !_structureProbeInFlight &&
                !_sharedCssEditInFlight;
            bool hasCurrentSource = _displayedSnapshot is ITextSnapshot snapshot &&
                ReferenceEquals(snapshot, _buffer.CurrentSnapshot) &&
                _selectedNodeFrameId == _displayedFrameId;
            bool canEdit = operationIsIdle && _selectedNodeIndex.HasValue && hasCurrentSource;
            delete.IsEnabled = canEdit;
            duplicate.IsEnabled = canEdit;
            delete.ToolTip = duplicate.ToolTip = canEdit ? null : "Select a current source-mapped control first.";
        };
        return menu;
    }

    private MenuItem CreateStructureMenuItem(string title, string kind)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var item = new MenuItem { Header = title, Tag = kind };
        item.Click += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_selectedNodeIndex is int nodeIndex)
                RequestStructureEdit(kind, nodeIndex, _displayedFrameId, 0, 0, 0, 0, null);
        };
        return item;
    }

    private void OnCanvasPreviewKeyDown(object sender, KeyEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (args.Key == Key.Escape && _structureDragStart is not null)
        {
            CancelStructureDrag("Move cancelled.");
            args.Handled = true;
            return;
        }

        if (_selectedNodeIndex is not int nodeIndex || _selectedNodeFrameId != _displayedFrameId)
            return;

        if (args.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            RequestStructureEdit("delete", nodeIndex, _displayedFrameId, 0, 0, 0, 0, null);
            args.Handled = true;
            return;
        }

        if (args.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
        {
            RequestStructureEdit("duplicate", nodeIndex, _displayedFrameId, 0, 0, 0, 0, null);
            args.Handled = true;
        }
    }

    private void OnControlResizeStarted(object sender, DragStartedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_sharedCssEditInFlight)
        {
            CancelControlResize();
            SetStatus("Wait for the shared CSS edit to finish before resizing this control.");
            return;
        }

        if (_selectedNodeIndex is not int nodeIndex)
        {
            CancelControlResize();
            return;
        }

        bool frameIsCurrent = IsDisplayedFrameCurrent();
        CanvasSourceControl? selectedControl = _displayedSourceControls
            .FirstOrDefault(control => control.NodeIndex == nodeIndex);
        if (!frameIsCurrent || selectedControl is null || !selectedControl.HasPlacement)
        {
            CancelControlResize();
            SetStatus("This control has no visible placement to resize.");
            return;
        }

        _resizeFrameId = _displayedFrameId;
        _resizeNodeIndex = nodeIndex;
        _resizeSnapshot = _displayedSnapshot;
        _resizeChangeWidth = 0;
        _resizeChangeHeight = 0;
    }

    private void OnControlResizeDelta(object sender, DragDeltaEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_resizeNodeIndex is not int nodeIndex)
        {
            CancelControlResize();
            return;
        }

        bool frameChanged = _resizeFrameId != _displayedFrameId;
        bool sourceChanged = _resizeSnapshot is null || !ReferenceEquals(_resizeSnapshot, _buffer.CurrentSnapshot);
        if (frameChanged || sourceChanged)
        {
            CancelControlResize();
            return;
        }

        ResizeAxis axis = (ResizeAxis)((Thumb)sender).Tag;
        if (axis is ResizeAxis.Width or ResizeAxis.Both)
            _resizeChangeWidth += args.HorizontalChange;
        if (axis is ResizeAxis.Height or ResizeAxis.Both)
            _resizeChangeHeight += args.VerticalChange;

        CanvasSourceControl? control = _displayedSourceControls.FirstOrDefault(item => item.NodeIndex == nodeIndex);
        if (control is null || !control.HasPlacement)
        {
            CancelControlResize();
            return;
        }

        ShowResizedSelection(control, _resizeChangeWidth, _resizeChangeHeight);
    }

    private void OnControlResizeCompleted(object sender, DragCompletedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (args.Canceled || _resizeNodeIndex is not int nodeIndex)
        {
            CancelControlResize();
            return;
        }

        bool frameChanged = _resizeFrameId != _displayedFrameId;
        bool sourceChanged = _resizeSnapshot is null || !ReferenceEquals(_resizeSnapshot, _buffer.CurrentSnapshot);
        if (frameChanged || sourceChanged)
        {
            CancelControlResize();
            return;
        }

        double width = _resizeChangeWidth;
        double height = _resizeChangeHeight;
        long frameId = _resizeFrameId;
        CancelControlResize();
        if (width == 0 && height == 0)
            return;

        RequestStructureEdit("resize", nodeIndex, frameId, 0, 0, width, height, null);
    }

    private void ShowResizedSelection(CanvasSourceControl control, double changeWidth, double changeHeight)
    {
        double width = Math.Max(1, control.Width + changeWidth);
        double height = Math.Max(1, control.Height + changeHeight);
        if (_selectedControlOutline is not null)
        {
            _selectedControlOutline.Width = width;
            _selectedControlOutline.Height = height;
        }
        if (_resizeFeedback is null)
            return;

        _resizeFeedback.Text = $"{width:0.#} × {height:0.#} DIP";
        _resizeFeedback.Margin = new Thickness(control.X, Math.Max(0, control.Y - 26), 0, 0);
        _resizeFeedback.Visibility = Visibility.Visible;
    }

    private void CancelControlResize()
    {
        _resizeNodeIndex = null;
        _resizeSnapshot = null;
        _resizeChangeWidth = 0;
        _resizeChangeHeight = 0;
        if (_resizeFeedback is not null)
            _resizeFeedback.Visibility = Visibility.Collapsed;
        if (_selectedNodeIndex is int nodeIndex)
        {
            CanvasSourceControl? control = _displayedSourceControls.FirstOrDefault(item => item.NodeIndex == nodeIndex);
            ShowSelectedControl(control);
        }
    }

    private void RefreshTick(object? sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_readingProject || !_activated || _disposed || _view.IsClosed)
            return;

        if (_canvas is null || _viewport is null || _preview is null)
            return;

        if (string.IsNullOrEmpty(_formPath) || string.IsNullOrEmpty(_projectRoot))
            return;

        if (_renderInFlight || _dropInFlight || _probeInFlight || _sharedCssEditInFlight)
            return;

        if (_cssCapture is null)
        {
            SetStatus("Visual Studio did not provide the running document services needed to read open CSS edits.");
            return;
        }
        ITextSnapshot snapshot = _buffer.CurrentSnapshot;
        List<CanvasCssDraft> cssDrafts;
        string cssBufferStamp = string.Empty;
        try { cssDrafts = _cssCapture.Capture(out cssBufferStamp, _resolvedCssPaths); }
        catch (Exception ex) { cssBufferStamp = string.Empty; SetStatus($"Could not read open CSS documents: {ex.Message}"); return; }
        string cssDiskStamp = GetResolvedCssDiskStamp();
        bool cssChanged = !string.Equals(cssBufferStamp, _lastCssBufferStamp, StringComparison.Ordinal) || !string.Equals(cssDiskStamp, _lastCssDiskStamp, StringComparison.Ordinal);
        bool sourceMode = _mode == DesignerViewMode.Source;
        double viewportWidth = sourceMode
            ? (_lastWidth >= 2 ? _lastWidth : DefaultPreviewWidth)
            : _viewport.ActualWidth;
        double viewportHeight = sourceMode
            ? (_lastHeight >= 2 ? _lastHeight : DefaultPreviewHeight)
            : _viewport.ActualHeight;
        double dpiScale = VisualTreeHelper.GetDpi(_viewport).DpiScaleX;
        bool viewportHasUsableSize = viewportWidth >= 2 && viewportHeight >= 2;
        if (!sourceMode && !viewportHasUsableSize)
        {
            InvalidateDropHint();
            SetStatus("Waiting for canvas viewport layout…");
            return;
        }
        bool formIsUnchanged = ReferenceEquals(snapshot, _lastRequestedSnapshot);
        bool viewportIsUnchanged = Math.Abs(viewportWidth - _lastWidth) < 0.5 &&
            Math.Abs(viewportHeight - _lastHeight) < 0.5 &&
            Math.Abs(dpiScale - _lastScale) < 0.001;
        if (formIsUnchanged && !cssChanged && viewportIsUnchanged)
            return;

        bool preserveSelection = formIsUnchanged && !cssChanged && !viewportIsUnchanged;
        long selectionGeneration = _selectionGeneration;

        if (_structureDragSnapshot is not null && !ReferenceEquals(_structureDragSnapshot, snapshot))
            CancelStructureDrag("The form changed during the move. The move was cancelled.");
        else if (_structureDragSnapshot is not null && cssChanged)
            CancelStructureDrag("The form's CSS changed during the move. The move was cancelled.");
        if (_resizeSnapshot is not null &&
            (!ReferenceEquals(_resizeSnapshot, snapshot) || cssChanged))
            CancelControlResize();

        _lastRequestedSnapshot = snapshot;
        _lastWidth = viewportWidth;
        _lastHeight = viewportHeight;
        _lastScale = dpiScale;
        _lastCssBufferStamp = cssBufferStamp;
        _lastCssDiskStamp = cssDiskStamp;
        if (!preserveSelection)
        {
            ClearSelectedControl();
        }
        InvalidateDropHint();
        CurrentSelectionWasPreservedAcrossRefresh = false;
        string html = snapshot.GetText();
        long requestId = ++_requestId;
        var request = new CanvasRequest
        {
            RequestId = requestId,
            Operation = "render",
            FormPath = _formPath,
            Project = _project,
            ProjectRoot = _projectRoot,
            Html = html,
            CssDrafts = cssDrafts,
            Width = viewportWidth,
            Height = viewportHeight,
            Scale = dpiScale
        };
        _latestRenderRequestId = requestId;
        _renderInFlight = true;
        SetStatus("Rendering current form…");
        _ = RenderAsync(request, snapshot, _mode, _lastWidth, _lastHeight, cssBufferStamp, cssDiskStamp, dpiScale,
            preserveSelection, selectionGeneration);
    }

    private double _lastWidth;
    private double _lastHeight;
    private double _lastScale;
    private bool _renderInFlight;
    private bool _dropInFlight;
    private bool _probeInFlight;
    private bool _sharedCssEditInFlight;
    private Point? _latestProbePoint;
    private Point? _lastProbePoint;
    private string _latestProbeKind = string.Empty;
    private long _dropGeneration;
    private long _probeGeneration;

    private async System.Threading.Tasks.Task RenderAsync(CanvasRequest request, ITextSnapshot snapshot, DesignerViewMode mode, double width, double height, string cssBufferStamp, string cssDiskStamp, double scale, bool preserveSelection, long selectionGeneration)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        try
        {
            CanvasResponse response = await _worker.SendAsync(request).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_disposed || !_activated || _view.IsClosed)
                return;

            if (_readingProject || !ReferenceEquals(request.Project, _project)) return;
            if (request.RequestId != _latestRenderRequestId || response.RequestId != request.RequestId)
                return;

            if (mode != _mode || !ReferenceEquals(snapshot, _buffer.CurrentSnapshot))
                return;

            if (mode != DesignerViewMode.Source)
            {
                bool canvasSizeChanged = Math.Abs(width - (_viewport?.ActualWidth ?? 0)) > 1 ||
                    Math.Abs(height - (_viewport?.ActualHeight ?? 0)) > 1;
                if (canvasSizeChanged)
                    return;
            }

            string[] discoveredCssPaths = response.CssPaths.ToArray();
            bool sameSourceAsDisplayed = ReferenceEquals(snapshot, _displayedSnapshot);
            _resolvedCssPaths = !response.Success && sameSourceAsDisplayed
                ? _resolvedCssPaths.Concat(discoveredCssPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : discoveredCssPaths;
            CssPathsChanged?.Invoke(discoveredCssPaths, response.Success);
            if (!response.Success) { InvalidateDropHint(); SetStatus(response.Error); return; }

            _ = _cssCapture!.Capture(out string currentCssBufferStamp, _resolvedCssPaths);
            string currentCssDiskStamp = GetResolvedCssDiskStamp();
            if (!string.Equals(currentCssBufferStamp, cssBufferStamp, StringComparison.Ordinal) ||
                !string.Equals(currentCssDiskStamp, cssDiskStamp, StringComparison.Ordinal))
                return;
            if (response.FrameId != request.RequestId || response.PixelWidth <= 0 || response.PixelHeight <= 0) { SetStatus("The canvas worker returned an invalid frame."); return; }
            CanvasSourceControl? previousSelection = preserveSelection && selectionGeneration == _selectionGeneration &&
                _selectedNodeIndex is int selectedNodeIndex
                    ? _displayedSourceControls.FirstOrDefault(control => control.NodeIndex == selectedNodeIndex)
                    : null;
            byte[] pixels = Convert.FromBase64String(response.PixelsBase64);
            int stride = checked(response.PixelWidth * 4);
            if (pixels.Length != checked(stride * response.PixelHeight)) { SetStatus("The canvas worker returned an incomplete image."); return; }
            BitmapSource image = BitmapSource.Create(response.PixelWidth, response.PixelHeight, 96 * request.Scale, 96 * request.Scale, PixelFormats.Bgr32, null, pixels, stride);
            image.Freeze(); _preview!.Source = image;
            _displayedSnapshot = snapshot; _displayedFrameId = response.FrameId;
            _displayedSourceControls = response.SourceControls ?? new List<CanvasSourceControl>();
            _displayedCssBufferStamp = cssBufferStamp; _displayedCssDiskStamp = cssDiskStamp;
            _displayedWidth = width; _displayedHeight = height; _displayedScale = scale;
            if (previousSelection is not null)
            {
                CanvasSourceControl? refreshedSelection = _displayedSourceControls.FirstOrDefault(control =>
                    control.StartOffset == previousSelection.StartOffset && control.EndOffset == previousSelection.EndOffset);
                if (refreshedSelection is not null)
                {
                    CurrentSelectionWasPreservedAcrossRefresh = true;
                    SetSelectedNode(refreshedSelection.NodeIndex);
                    ShowSelectedControl(refreshedSelection);
                }
                else
                {
                    ClearSelectedControl();
                    UpdateCaretSelection();
                }
            }
            else
            {
                UpdateCaretSelection();
            }
            if (_propertySelectionPin is not null)
            {
                SnapshotPoint pin = _propertySelectionPin.GetPoint(snapshot);
                CanvasSourceControl? pinnedControl = _displayedSourceControls.FirstOrDefault(control => control.StartOffset == pin.Position);
                _propertySelectionPin = null;
                if (pinnedControl is not null)
                {
                    SetSelectedNode(pinnedControl.NodeIndex);
                    ShowSelectedControl(pinnedControl);
                }
            }
            FrameSourceControlsChanged?.Invoke(_displayedFrameId, _displayedSourceControls, _selectedNodeIndex);
            SetStatus("Rendered from the current Visual Studio buffer.");
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!_disposed && request.RequestId == _latestRenderRequestId && !_view.IsClosed) SetStatus($"Canvas preview unavailable: {ex.Message}");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _renderInFlight = false;
            if (!_disposed && !_view.IsClosed)
                RefreshTick(this, EventArgs.Empty);
        }
    }

    private void OnCanvasDragOver(object sender, DragEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string? kind = args.Data.GetDataPresent(ToolboxDataFormat) ? args.Data.GetData(ToolboxDataFormat) as string : null;
        bool allowed = DesignerToolboxCatalogue.CanInsertInVisualStudio(kind) &&
            _displayedSnapshot is not null &&
            ReferenceEquals(_displayedSnapshot, _buffer.CurrentSnapshot) &&
            _mode != DesignerViewMode.Source &&
            !_renderInFlight &&
            !_dropInFlight;
        args.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None; args.Handled = true;
        if (!allowed) { _latestProbePoint = null; HideDropHint(); return; }
        Point point = args.GetPosition(_viewport!);
        if (_latestProbePoint != point) HideDropHint();
        _latestProbePoint = point;
        _latestProbeKind = kind!;
        if (!_probeInFlight && (!_lastProbePoint.HasValue || _lastProbePoint.Value != point)) StartProbe(point, kind!);
    }

    private void OnCanvasDragLeave(object sender, DragEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        InvalidateDropHint();
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        CancelStructureDrag("The canvas changed size. The move was cancelled.");
        CancelControlResize();
        InvalidateDropHint();
    }

    private void OnCaretPositionChanged(object? sender, CaretPositionChangedEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!_applyingPropertyEdit)
            _propertySelectionPin = null;
        _selectionGeneration++;
        UpdateCaretSelection();
    }

    private void UpdateCaretSelection()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_displayedSnapshot is not ITextSnapshot snapshot ||
            !ReferenceEquals(snapshot, _buffer.CurrentSnapshot) ||
            _displayedFrameId == 0)
        {
            ClearSelectedControl();
            return;
        }

        SnapshotPoint caret = _view.Caret.Position.BufferPosition;
        if (!ReferenceEquals(caret.Snapshot.TextBuffer, _buffer))
        {
            SnapshotPoint? mappedPoint = _view.BufferGraph.MapDownToBuffer(
                caret,
                PointTrackingMode.Positive,
                _buffer,
                PositionAffinity.Successor);
            if (mappedPoint is not SnapshotPoint point)
            {
                ClearSelectedControl();
                return;
            }
            caret = point;
        }

        int position = caret.TranslateTo(snapshot, PointTrackingMode.Positive).Position;
        CanvasSourceControl? selected = _displayedSourceControls
            .Where(control => control.StartOffset <= position && position < control.EndOffset)
            .OrderBy(control => control.EndOffset - control.StartOffset)
            .FirstOrDefault();
        SetSelectedNode(selected?.NodeIndex);
        ShowSelectedControl(selected);
    }

    private void SetSelectedNode(int? nodeIndex)
    {
        if (_selectedNodeIndex == nodeIndex)
        {
            bool frameChanged = _selectedNodeFrameId != _displayedFrameId;
            _selectedNodeFrameId = _displayedFrameId;
            if (nodeIndex is null || !frameChanged)
                return;
        }

        _selectedNodeIndex = nodeIndex;
        _selectedNodeFrameId = _displayedFrameId;
        SelectedNodeChanged?.Invoke(_displayedFrameId, nodeIndex);
    }

    public bool SelectSourceNodeFromOutline(long frameId, int nodeIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!IsDisplayedFrameCurrent() || frameId != _displayedFrameId ||
            _displayedSnapshot is not ITextSnapshot snapshot)
            return false;

        CanvasSourceControl? control = _displayedSourceControls.FirstOrDefault(item => item.NodeIndex == nodeIndex);
        if (control is null || control.StartOffset < 0 || control.StartOffset >= control.EndOffset ||
            control.EndOffset > snapshot.Length)
            return false;

        _selectionGeneration++;
        if (!NavigateToSource(control, snapshot, focusSource: false))
            return false;
        SetSelectedNode(nodeIndex);
        ShowSelectedControl(control);
        return true;
    }

    public void RequestStructureEditFromOutline(string kind, long frameId, int nodeIndex, Action<string>? reportStatus = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        RequestStructureEdit(kind, nodeIndex, frameId, 0, 0, 0, 0,
            reportStatus is null ? null : (_, message) => reportStatus(message));
    }

    private void ShowSelectedControl(CanvasSourceControl? control)
    {
        ShowSelectedControl(control, control?.Width ?? 0, control?.Height ?? 0);
    }

    private void ShowSelectedControl(CanvasSourceControl? control, double width, double height)
    {
        if (_selectedControlOutline is null || control is null || !control.HasPlacement ||
            control.Width <= 0 || control.Height <= 0 ||
            double.IsNaN(control.X) || double.IsInfinity(control.X) ||
            double.IsNaN(control.Y) || double.IsInfinity(control.Y) ||
            double.IsNaN(width) || double.IsInfinity(width) ||
            double.IsNaN(height) || double.IsInfinity(height))
        {
            if (_selectedControlOutline is not null)
                _selectedControlOutline.Visibility = Visibility.Collapsed;
            HideResizeHandles();
            return;
        }

        _selectedControlOutline.Width = width;
        _selectedControlOutline.Height = height;
        _selectedControlOutline.Margin = new Thickness(control.X, control.Y, 0, 0);
        _selectedControlOutline.Visibility = Visibility.Visible;
        PositionResizeThumb(_resizeRightThumb, control.X + width - 4.5, control.Y + height / 2 - 4.5);
        PositionResizeThumb(_resizeBottomThumb, control.X + width / 2 - 4.5, control.Y + height - 4.5);
        PositionResizeThumb(_resizeCornerThumb, control.X + width - 4.5, control.Y + height - 4.5);
        bool showHandles = _resizeNodeIndex is null;
        SetResizeHandleVisibility(showHandles ? Visibility.Visible : Visibility.Collapsed);
    }

    private static void PositionResizeThumb(Thumb? thumb, double x, double y)
    {
        if (thumb is null)
            return;
        thumb.HorizontalAlignment = HorizontalAlignment.Left;
        thumb.VerticalAlignment = VerticalAlignment.Top;
        thumb.Margin = new Thickness(x, y, 0, 0);
    }

    private void SetResizeHandleVisibility(Visibility visibility)
    {
        if (_resizeRightThumb is not null) _resizeRightThumb.Visibility = visibility;
        if (_resizeBottomThumb is not null) _resizeBottomThumb.Visibility = visibility;
        if (_resizeCornerThumb is not null) _resizeCornerThumb.Visibility = visibility;
    }

    private void HideResizeHandles() => SetResizeHandleVisibility(Visibility.Collapsed);

    private void ClearSelectedControl()
    {
        SetSelectedNode(null);
        ShowSelectedControl(null);
        if (_resizeFeedback is not null)
            _resizeFeedback.Visibility = Visibility.Collapsed;
    }

    private void OnCanvasMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _propertySelectionPin = null;
        if (_mode == DesignerViewMode.Source || _renderInFlight || _dropInFlight || _viewport is null)
            return;

        if (!IsDisplayedFrameCurrent())
        {
            ClearSelectedControl();
            return;
        }

        Point point = args.GetPosition(_viewport);
        CanvasSourceControl? selectedControl = _selectedNodeIndex is int selectedNodeIndex
            ? _displayedSourceControls.FirstOrDefault(control => control.NodeIndex == selectedNodeIndex)
            : null;
        bool pointIsOnSelectedControl = selectedControl is { HasPlacement: true } &&
            point.X >= selectedControl.X && point.X <= selectedControl.X + selectedControl.Width &&
            point.Y >= selectedControl.Y && point.Y <= selectedControl.Y + selectedControl.Height;
        if (pointIsOnSelectedControl && _selectedNodeIndex is int selectedIndex)
        {
            _structureDragStart = point;
            _structureDragPoint = point;
            _structureDragNodeIndex = selectedIndex;
            _structureDragFrameId = _displayedFrameId;
            _structureDragSnapshot = _displayedSnapshot;
            _structureDragStarted = false;
            _structureDragGeneration++;
            if (!Mouse.Capture(_viewport, CaptureMode.Element))
            {
                FinishStructureDrag();
                SetStatus("Visual Studio could not capture the canvas pointer, so the move was cancelled.");
                args.Handled = true;
                return;
            }
            _canvas?.Focus();
            args.Handled = true;
            return;
        }

        RequestCanvasSelection(point);
        args.Handled = true;
        _canvas?.Focus();
    }

    private void RequestCanvasSelection(Point point)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_mode == DesignerViewMode.Source || _renderInFlight || _dropInFlight ||
            _viewport is null || _displayedSnapshot is not ITextSnapshot snapshot)
        {
            ClearSelectedControl();
            return;
        }

        bool frameIsCurrent;
        try
        {
            frameIsCurrent = IsDisplayedFrameCurrent();
        }
        catch (Exception ex)
        {
            ClearSelectedControl();
            SetStatus($"Could not check the current canvas frame: {ex.Message}");
            return;
        }

        if (!frameIsCurrent)
        {
            ClearSelectedControl();
            SetStatus("The form changed. Wait for the preview to refresh, then select a control again.");
            return;
        }

        long generation = ++_selectionGeneration;
        ClearSelectedControl();
        long frameId = _displayedFrameId;
        string cssBufferStamp = _displayedCssBufferStamp;
        string cssDiskStamp = _displayedCssDiskStamp;
        double width = _displayedWidth;
        double height = _displayedHeight;
        double scale = _displayedScale;
        var request = new CanvasRequest
        {
            RequestId = ++_requestId,
            Operation = "select",
            FrameId = frameId,
            DropX = point.X,
            DropY = point.Y
        };
        _ = SelectCanvasPointAsync(request, snapshot, frameId, generation, cssBufferStamp, cssDiskStamp,
            width, height, scale);
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_structureDragStart is not Point start || _viewport is null || args.LeftButton != MouseButtonState.Pressed)
            return;

        Point point = args.GetPosition(_viewport);
        bool pointerMoved = point != _structureDragPoint;
        if (pointerMoved)
        {
            _structureDragGeneration++;
            _structureDropHint = null;
            HideDropHint();
        }
        _structureDragPoint = point;
        if (!_structureDragStarted)
        {
            bool passedDragThreshold = Math.Abs(point.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(point.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;
            if (!passedDragThreshold)
                return;

            _structureDragStarted = true;
            _selectionGeneration++;
            InvalidateDropHint();
            _canvas?.Focus();
        }

        if (!_structureProbeInFlight && _structureDropHint is null && _structureDragNodeIndex is not null)
            StartMoveProbe();
    }

    private void OnCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_structureDragStart is null)
            return;

        Point point = _viewport is null ? _structureDragPoint : args.GetPosition(_viewport);
        bool shouldMove = _structureDragStarted && _structureDropHint is not null &&
            point == _structureDragPoint;
        bool dragWasStarted = _structureDragStarted;
        int? nodeIndex = _structureDragNodeIndex;
        long frameId = _structureDragFrameId;
        FinishStructureDrag();
        if (!dragWasStarted)
        {
            RequestCanvasSelection(point);
            _canvas?.Focus();
            args.Handled = true;
            return;
        }

        if (!shouldMove || nodeIndex is not int selectedNode)
        {
            SetStatus("Move cancelled. Wait for a valid insertion preview over a supported container.");
            args.Handled = true;
            return;
        }

        RequestStructureEdit("move", selectedNode, frameId, point.X, point.Y, 0, 0, null);
        args.Handled = true;
    }

    private void OnCanvasLostMouseCapture(object sender, MouseEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_structureDragStart is not null)
            CancelStructureDrag("Move cancelled.");
    }

    private void FinishStructureDrag()
    {
        _structureDragStart = null;
        _structureDragNodeIndex = null;
        _structureDragSnapshot = null;
        _structureDragStarted = false;
        _structureDragGeneration++;
        _structureDropHint = null;
        HideDropHint();
        if (Mouse.Captured == _viewport)
            Mouse.Capture(null);
    }

    private void CancelStructureDrag(string message)
    {
        if (_structureDragStart is null)
            return;

        bool dragWasStarted = _structureDragStarted;
        FinishStructureDrag();
        if (dragWasStarted && !_disposed)
            SetStatus(message);
    }

    private void StartMoveProbe()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_sharedCssEditInFlight)
        {
            CancelStructureDrag("Wait for the shared CSS edit to finish before moving this control.");
            return;
        }

        if (_viewport is null || _structureDragNodeIndex is not int nodeIndex ||
            _structureDragSnapshot is not ITextSnapshot snapshot)
            return;

        if (_cssCapture is null)
        {
            CancelStructureDrag("Visual Studio could not read the form's open CSS documents. The move was cancelled.");
            return;
        }

        bool frameIsCurrent;
        try
        {
            frameIsCurrent = IsDisplayedFrameCurrent();
        }
        catch (Exception ex)
        {
            CancelStructureDrag("Could not check the current canvas frame. The move was cancelled.");
            SetStatus($"Could not check the current canvas frame: {ex.Message}");
            return;
        }

        if (!frameIsCurrent)
        {
            CancelStructureDrag("The canvas frame changed during the move. The move was cancelled.");
            return;
        }

        string cssBufferStamp = _displayedCssBufferStamp;
        if (!ReferenceEquals(snapshot, _buffer.CurrentSnapshot))
        {
            CancelStructureDrag("The form or its CSS changed during the move. The move was cancelled.");
            return;
        }

        Point probePoint = _structureDragPoint;
        long dragGeneration = _structureDragGeneration;
        long frameId = _structureDragFrameId;
        double scale = _displayedScale;
        var request = new CanvasRequest
        {
            RequestId = ++_requestId,
            Operation = "move-probe",
            FrameId = frameId,
            NodeIndex = nodeIndex,
            DropX = probePoint.X,
            DropY = probePoint.Y
        };
        _structureProbeInFlight = true;
        _ = MoveProbeAsync(request, snapshot, frameId, nodeIndex, dragGeneration, probePoint,
            cssBufferStamp, scale);
    }

    private async System.Threading.Tasks.Task MoveProbeAsync(CanvasRequest request, ITextSnapshot snapshot,
        long frameId, int nodeIndex, long dragGeneration, Point point, string cssBufferStamp, double scale)
    {
        try
        {
            CanvasResponse response = await _worker.SendAsync(request).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool dragIsActive = _structureDragStart is not null && _structureDragStarted;
            bool requestIsCurrent = dragGeneration == _structureDragGeneration &&
                ReferenceEquals(snapshot, _buffer.CurrentSnapshot) && frameId == _displayedFrameId &&
                _structureDragFrameId == frameId && _structureDragNodeIndex == nodeIndex &&
                _structureDragPoint == point;
            bool geometryIsCurrent = _viewport is not null &&
                GeometryMatches(_displayedWidth, _displayedHeight, scale);
            bool sourceStyleIsCurrent = string.Equals(CaptureCurrentCssBufferStamp(), cssBufferStamp, StringComparison.Ordinal) &&
                string.Equals(GetResolvedCssDiskStamp(), _displayedCssDiskStamp, StringComparison.Ordinal);
            bool dragIsCurrent = !_disposed && !_view.IsClosed && dragIsActive && requestIsCurrent &&
                geometryIsCurrent && sourceStyleIsCurrent;
            if (!dragIsCurrent || request.RequestId != response.RequestId)
                return;

            if (!response.Success)
            {
                _structureDropHint = null;
                HideDropHint();
                SetStatus(string.IsNullOrWhiteSpace(response.Error)
                    ? "This control cannot be moved to that location."
                    : response.Error);
                return;
            }

            if (response.FrameId != frameId)
                return;

            if (response.DropHint is null || response.InsertionOffset is not int offset ||
                offset < 0 || offset > snapshot.Length)
            {
                _structureDropHint = null;
                HideDropHint();
                SetStatus("Move to a supported container with an unambiguous insertion point.");
                return;
            }

            _structureDropHint = response.DropHint;
            ShowDropHint(response.DropHint);
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!_disposed && dragGeneration == _structureDragGeneration)
                SetStatus($"Could not preview the move: {ex.Message}");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _structureProbeInFlight = false;
            bool dragContinuedWhileProbeWasRunning = dragGeneration != _structureDragGeneration;
            if (dragContinuedWhileProbeWasRunning &&
                _structureDragStart is not null && _structureDragStarted && !_disposed)
                StartMoveProbe();
        }
    }

    private void RequestStructureEdit(string kind, int nodeIndex, long frameId, double dropX, double dropY,
        double changeWidth, double changeHeight, Action<bool, string>? completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_dropInFlight || _renderInFlight || _structureProbeInFlight || _sharedCssEditInFlight)
        {
            string busy = "Wait for the current canvas operation to finish, then try again.";
            SetStatus(busy);
            completed?.Invoke(false, busy);
            return;
        }

        bool selectionIsCurrent = frameId == _displayedFrameId &&
            _selectedNodeFrameId == frameId && _selectedNodeIndex == nodeIndex;
        if (!selectionIsCurrent)
        {
            string stale = "The form changed. Wait for the preview to refresh, then try again.";
            SetStatus(stale);
            completed?.Invoke(false, stale);
            return;
        }

        ApplyStructureEdit(kind, frameId, nodeIndex, dropX, dropY, changeWidth, changeHeight, completed);
    }

    private void ApplyStructureEdit(string kind, long frameId, int nodeIndex, double dropX, double dropY,
        double changeWidth, double changeHeight, Action<bool, string>? completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TryCreatePropertyRequest("structure", frameId, nodeIndex, out CanvasRequest? request,
                out ITextSnapshot? snapshot, out string cssBufferStamp, out string cssDiskStamp, out string failure))
        {
            CompleteStructureEditFailure(failure, completed);
            return;
        }

        request!.DropX = dropX;
        request.DropY = dropY;
        request.StructureEdit = new CanvasStructureEdit
        {
            Kind = kind,
            ChangeWidth = changeWidth,
            ChangeHeight = changeHeight
        };
        _dropInFlight = true;
        SetStatus(kind switch
        {
            "delete" => "Deleting control…",
            "duplicate" => "Duplicating control…",
            "move" => "Moving control…",
            "resize" => "Applying control size…",
            _ => "Editing control…"
        });
        _ = ApplyStructureEditAsync(request, snapshot!, frameId, nodeIndex, cssBufferStamp, cssDiskStamp, completed);
    }

    private void CompleteStructureEditFailure(string message, Action<bool, string>? completed)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _dropInFlight = false;
        SetStatus(message);
        completed?.Invoke(false, message);
        if (!_disposed && !_view.IsClosed)
            RefreshTick(this, EventArgs.Empty);
    }

    private async System.Threading.Tasks.Task ApplyStructureEditAsync(CanvasRequest request, ITextSnapshot snapshot,
        long frameId, int nodeIndex, string cssBufferStamp, string cssDiskStamp,
        Action<bool, string>? completed)
    {
        try
        {
            CanvasResponse response = await _worker.SendAsync(request).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool requestIsCurrent = IsCurrentPropertyRequest(
                request, snapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp);
            bool responseMatches = response.RequestId == request.RequestId && response.FrameId == frameId;
            if (!requestIsCurrent || !responseMatches || !response.Success)
            {
                string failure = response.Error.Length > 0
                    ? response.Error
                    : "The form changed before the edit could be applied. No source was changed.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            bool confirmedUnchangedMove = request.StructureEdit?.Kind == "move" && response.NoChange &&
                response.Replacement is null && response.SelectionOffset is null;
            if (response.NoChange && !confirmedUnchangedMove)
            {
                const string failure = "The canvas worker returned an invalid no-change result.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            if (confirmedUnchangedMove)
            {
                string message = "The control is already in that position. No source was changed.";
                SetStatus(message);
                completed?.Invoke(true, message);
                return;
            }

            if (response.Replacement is null || response.SelectionOffset is not int selectionOffset)
            {
                string failure = "The canvas worker did not return an editable source result.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            CanvasSourceReplacement replacement = response.Replacement;
            if (replacement.Offset < 0 || replacement.Length < 0 ||
                replacement.Offset > snapshot.Length || replacement.Length > snapshot.Length - replacement.Offset)
            {
                string failure = "The canvas worker returned an invalid source range. No source was changed.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            if (!_undoHistories.TryGetHistory(_buffer, out ITextUndoHistory history))
            {
                string failure = "Visual Studio did not provide undo history for this form, so no source was changed.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            if (!IsCurrentPropertyRequest(request, snapshot, frameId, nodeIndex, cssBufferStamp, cssDiskStamp))
            {
                string failure = "The form or selection changed before the edit could be applied. No source was changed.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            using ITextUndoTransaction transaction = history.CreateTransaction("Edit Gubb control structure");
            using ITextEdit edit = _buffer.CreateEdit();
            if (!edit.Replace(replacement.Offset, replacement.Length, replacement.Text))
            {
                transaction.Cancel();
                string failure = "Visual Studio did not accept the structure edit.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            ITextSnapshot? applied = edit.Apply();
            if (applied is null || edit.Canceled || selectionOffset < 0 || selectionOffset > applied.Length)
            {
                transaction.Cancel();
                string failure = "Visual Studio did not accept the structure edit.";
                SetStatus(failure);
                completed?.Invoke(false, failure);
                return;
            }

            ITrackingPoint selectionPin = applied.CreateTrackingPoint(selectionOffset, PointTrackingMode.Negative);
            transaction.Complete();
            _propertySelectionPin = selectionPin;
            _lastRequestedSnapshot = null;
            _displayedSnapshot = null;
            _refreshTimer.Stop();
            _refreshTimer.Start();
            string success = $"Control {request.StructureEdit!.Kind} applied. Use Visual Studio Undo or Save.";
            SetStatus(success);
            completed?.Invoke(true, success);
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            string failure = $"Could not apply the structure edit: {ex.Message}";
            SetStatus(failure);
            completed?.Invoke(false, failure);
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _dropInFlight = false;
            if (!_disposed && !_view.IsClosed)
                RefreshTick(this, EventArgs.Empty);
        }
    }

    private async System.Threading.Tasks.Task SelectCanvasPointAsync(CanvasRequest request, ITextSnapshot snapshot,
        long frameId, long generation, string cssBufferStamp, string cssDiskStamp, double width, double height, double scale)
    {
        try
        {
            CanvasResponse response = await _worker.SendAsync(request).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool selectionWasSuperseded = generation != _selectionGeneration;
            bool responseDoesNotMatch = request.RequestId != response.RequestId || !response.Success || response.FrameId != frameId;
            bool sourceChanged = !ReferenceEquals(snapshot, _buffer.CurrentSnapshot);
            bool frameChanged = frameId != _displayedFrameId ||
                !string.Equals(CaptureCurrentCssBufferStamp(), cssBufferStamp, StringComparison.Ordinal) ||
                !string.Equals(GetResolvedCssDiskStamp(), cssDiskStamp, StringComparison.Ordinal) ||
                !GeometryMatches(width, height, scale);
            bool selectionIsStale = _disposed || _view.IsClosed || selectionWasSuperseded ||
                responseDoesNotMatch || sourceChanged || frameChanged;
            if (selectionIsStale)
                return;

            int? nodeIndex = response.SelectedNodeIndex;
            CanvasSourceControl? control = nodeIndex is int index
                ? _displayedSourceControls.FirstOrDefault(item => item.NodeIndex == index)
                : null;
            if (nodeIndex.HasValue && control is null)
                return;

            if (control is null)
            {
                SetSelectedNode(null);
                ShowSelectedControl(null);
                return;
            }
            if (!NavigateToSource(control, snapshot, focusSource: false))
                return;
            SetSelectedNode(nodeIndex);
            ShowSelectedControl(control);
        }
        catch (Exception ex)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!_disposed && generation == _selectionGeneration)
                SetStatus($"Could not select the canvas control: {ex.Message}");
        }
    }

    private bool NavigateToSource(CanvasSourceControl control, ITextSnapshot snapshot, bool focusSource)
    {
        if (control.StartOffset < 0 || control.StartOffset >= control.EndOffset || control.EndOffset > snapshot.Length)
            return false;

        SnapshotPoint sourcePoint = new SnapshotPoint(snapshot, control.StartOffset);
        SnapshotPoint? viewPoint = _view.BufferGraph.MapUpToBuffer(
            sourcePoint, PointTrackingMode.Positive, PositionAffinity.Successor, _view.TextBuffer);
        if (viewPoint is null)
            return false;

        if (_mode != DesignerViewMode.Design && !_htmlSourceSelected)
            HtmlSourceSelectionRequested?.Invoke();
        _view.Selection.Clear();
        _view.Caret.MoveTo(viewPoint.Value);
        if (_mode != DesignerViewMode.Design && _sourceWorkspace.IsVisible)
        {
            _view.ViewScroller.EnsureSpanVisible(new SnapshotSpan(viewPoint.Value, 0), EnsureSpanVisibleOptions.MinimumScroll);
            if (focusSource)
                _view.VisualElement.Focus();
        }
        return true;
    }

    private bool IsDisplayedFrameCurrent()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_viewport is null || _displayedSnapshot is not ITextSnapshot snapshot ||
            !ReferenceEquals(snapshot, _buffer.CurrentSnapshot) ||
            _mode != DesignerViewMode.Source && !_viewport.IsVisible)
            return false;

        return (_mode == DesignerViewMode.Source || GeometryMatches(_displayedWidth, _displayedHeight, _displayedScale)) &&
            string.Equals(CaptureCurrentCssBufferStamp(), _displayedCssBufferStamp, StringComparison.Ordinal) &&
            string.Equals(GetResolvedCssDiskStamp(), _displayedCssDiskStamp, StringComparison.Ordinal);
    }

    private bool GeometryMatches(double width, double height, double scale)
    {
        return _viewport is not null &&
            Math.Abs(_viewport.ActualWidth - width) <= 1 &&
            Math.Abs(_viewport.ActualHeight - height) <= 1 &&
            Math.Abs(VisualTreeHelper.GetDpi(_viewport).DpiScaleX - scale) <= 0.001;
    }

    private void InvalidateDropHint()
    {
        _dropGeneration++;
        _probeGeneration++;
        _latestProbePoint = null;
        _lastProbePoint = null;
        HideDropHint();
    }

    private void StartProbe(Point point, string kind)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_probeInFlight || _viewport is null || _cssCapture is null || _displayedSnapshot is not ITextSnapshot snapshot) return;
        try
        {
            string cssBufferStamp = CaptureCurrentCssBufferStamp();
            double scale = VisualTreeHelper.GetDpi(_viewport).DpiScaleX;
            if (!ReferenceEquals(snapshot, _buffer.CurrentSnapshot) ||
                !string.Equals(cssBufferStamp, _displayedCssBufferStamp, StringComparison.Ordinal) ||
                Math.Abs(_viewport.ActualWidth - _displayedWidth) > 1 || Math.Abs(_viewport.ActualHeight - _displayedHeight) > 1 ||
                Math.Abs(scale - _displayedScale) > 0.001) { HideDropHint(); return; }
            long generation = _dropGeneration;
            long probeId = ++_probeGeneration;
            long frameId = _displayedFrameId;
            var request = new CanvasRequest { RequestId = ++_requestId, Operation = "probe",
                FrameId = frameId, DropX = point.X, DropY = point.Y, ControlKind = kind };
            _probeInFlight = true;
            _lastProbePoint = point;
            _ = ProbeAsync(request, snapshot, frameId, generation, probeId, point, cssBufferStamp, scale);
        }
        catch { HideDropHint(); }
    }

    private async System.Threading.Tasks.Task ProbeAsync(CanvasRequest request, ITextSnapshot snapshot, long frameId,
        long generation, long probeId, Point point, string cssBufferStamp, double scale)
    {
        try
        {
            CanvasResponse response = await _worker.SendAsync(request).ConfigureAwait(false);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_disposed || _view.IsClosed || probeId != _probeGeneration || generation != _dropGeneration ||
                request.RequestId != response.RequestId || _viewport is null || !_viewport.IsVisible || _mode == DesignerViewMode.Source ||
                !ReferenceEquals(snapshot, _buffer.CurrentSnapshot) || frameId != _displayedFrameId ||
                !string.Equals(CaptureCurrentCssBufferStamp(), cssBufferStamp, StringComparison.Ordinal) ||
                Math.Abs(_viewport.ActualWidth - _displayedWidth) > 1 || Math.Abs(_viewport.ActualHeight - _displayedHeight) > 1 ||
                Math.Abs(VisualTreeHelper.GetDpi(_viewport).DpiScaleX - scale) > 0.001 || _dropInFlight ||
                _latestProbePoint != point || !response.Success || response.FrameId != frameId || response.DropHint is null)
            { HideDropHint(); return; }
            ShowDropHint(response.DropHint);
        }
        catch { await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(); HideDropHint(); }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _probeInFlight = false;
            if (!_disposed && !_dropInFlight && _latestProbePoint is Point latest && _latestProbeKind.Length != 0 &&
                (!_lastProbePoint.HasValue || _lastProbePoint.Value != latest)) StartProbe(latest, _latestProbeKind);
            else if (!_disposed && !_dropInFlight && !_view.IsClosed) RefreshTick(this, EventArgs.Empty);
        }
    }

    private void ShowDropHint(CanvasDropHint hint)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_dropLine is null || _dropContainer is null || hint.Width <= 0 || hint.Height <= 0 ||
                double.IsNaN(hint.X) || double.IsInfinity(hint.X) || double.IsNaN(hint.Y) || double.IsInfinity(hint.Y) ||
                double.IsNaN(hint.Width) || double.IsInfinity(hint.Width) || double.IsNaN(hint.Height) || double.IsInfinity(hint.Height) ||
            hint.Kind is not ("line" or "container")) { HideDropHint(); return; }
        _dropLine.Visibility = hint.Kind == "line" ? Visibility.Visible : Visibility.Collapsed;
        _dropContainer.Visibility = hint.Kind == "container" ? Visibility.Visible : Visibility.Collapsed;
        FrameworkElement shape = hint.Kind == "line" ? _dropLine : _dropContainer;
        shape.Width = hint.Width; shape.Height = hint.Height; shape.Margin = new Thickness(hint.X, hint.Y, 0, 0);
    }

    private void HideDropHint()
    {
        if (_dropLine is not null) _dropLine.Visibility = Visibility.Collapsed;
        if (_dropContainer is not null) _dropContainer.Visibility = Visibility.Collapsed;
    }

    private void OnCanvasDrop(object sender, DragEventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        InvalidateDropHint();
        if (_dropInFlight || _renderInFlight) { SetStatus("Wait for the current canvas operation to finish before placing another control."); return; }
        if (!args.Data.GetDataPresent(ToolboxDataFormat) ||
            args.Data.GetData(ToolboxDataFormat) is not string kind ||
            !DesignerToolboxCatalogue.CanInsertInVisualStudio(kind) ||
            _displayedSnapshot is not ITextSnapshot snapshot ||
            !ReferenceEquals(snapshot, _buffer.CurrentSnapshot))
            return;
        args.Handled = true;
        ITextSnapshot captured = _buffer.CurrentSnapshot;
        long frameId = _displayedFrameId;
        if (_viewport is null || _preview is null) return;
        Point point = args.GetPosition(_viewport);
        try
        {
            string cssBufferStamp = CaptureCurrentCssBufferStamp();
            string cssDiskStamp = GetResolvedCssDiskStamp();
            double scale = VisualTreeHelper.GetDpi(_viewport).DpiScaleX;
            if (!string.Equals(cssBufferStamp, _displayedCssBufferStamp, StringComparison.Ordinal) || !string.Equals(cssDiskStamp, _displayedCssDiskStamp, StringComparison.Ordinal) || Math.Abs(_viewport.ActualWidth - _displayedWidth) > 1 || Math.Abs(_viewport.ActualHeight - _displayedHeight) > 1 || Math.Abs(scale - _displayedScale) > 0.001)
            { _displayedSnapshot = null; _lastRequestedSnapshot = null; SetStatus("The form or its CSS changed. Wait for the preview to refresh, then place the control."); return; }
            long requestId = ++_requestId;
            _lastRequestedSnapshot = null;
            var request = new CanvasRequest { RequestId = requestId, Operation = "drop", FormPath = _formPath, Project = _project, ProjectRoot = _projectRoot, Html = captured.GetText(), CssDrafts = _cssCapture!.Capture(out _, _resolvedCssPaths), Width = _viewport.ActualWidth, Height = _viewport.ActualHeight, Scale = scale, FrameId = frameId, DropX = point.X, DropY = point.Y, ControlKind = kind };
            _dropInFlight = true;
            SetStatus("Placing control…");
            _ = PlaceDropAsync(request, captured, frameId);
        }
        catch (Exception ex) { SetStatus($"Could not read the form's CSS edits: {ex.Message}"); }
    }

    private async System.Threading.Tasks.Task PlaceDropAsync(CanvasRequest request, ITextSnapshot captured, long frameId)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        try
        {
            CanvasResponse response = await _worker.SendAsync(request);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_disposed || _view.IsClosed) return;
            if (!response.Success || response.RequestId != request.RequestId ||
                !ReferenceEquals(request.Project, _project) || !ReferenceEquals(captured, _displayedSnapshot) ||
                response.FrameId != frameId || frameId != _displayedFrameId || !IsDisplayedFrameCurrent() ||
                response.InsertionOffset is not int offset || offset < 0 || offset > captured.Length)
            {
                SetStatus(response.Error.Length > 0 ? response.Error : "The form changed before the control could be placed. Render again and retry.");
                _lastRequestedSnapshot = null;
                return;
            }
            ApplyMarkup(captured, offset, response.InsertionMarkup, SetStatus);
        }
        catch (Exception ex) { await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(); if (!_disposed) SetStatus($"Could not place control: {ex.Message}"); }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _dropInFlight = false;
            if (!_disposed && !_view.IsClosed) RefreshTick(this, EventArgs.Empty);
        }
    }

    private void SetStatus(string text)
    {
        if (_status is null) return;
        _status.Text = text;
        _status.Visibility = text.StartsWith("Rendered from the current", StringComparison.Ordinal) ||
            text.StartsWith("Control markup inserted.", StringComparison.Ordinal)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
    private void ApplyMarkup(ITextSnapshot captured, int offset, string markup, Action<string> reportStatus)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!ReferenceEquals(captured, _buffer.CurrentSnapshot) || offset < 0 || offset > captured.Length)
        { reportStatus("The form changed before the control could be inserted. Try again."); return; }
        if (string.IsNullOrEmpty(markup) || _buffer.IsReadOnly(offset))
        { reportStatus("The form buffer is read-only at the requested insertion point; no markup was inserted."); return; }
        if (!_undoHistories.TryGetHistory(_buffer, out ITextUndoHistory history))
        { reportStatus("Visual Studio did not provide undo history for this form, so no markup was inserted."); return; }

        using ITextUndoTransaction transaction = history.CreateTransaction("Place Gubb control");
        using ITextEdit edit = _buffer.CreateEdit();
        if (!edit.Insert(offset, markup))
        {
            transaction.Cancel();
            reportStatus("Visual Studio did not accept the control insertion.");
            return;
        }
        ITextSnapshot? applied = edit.Apply();
        if (applied is null || edit.Canceled)
        {
            transaction.Cancel();
            reportStatus("Visual Studio did not accept the control insertion.");
            return;
        }
        transaction.Complete();
        reportStatus("Control markup inserted. Use Visual Studio Undo or Save.");
        _lastRequestedSnapshot = null;
        if (_mode != DesignerViewMode.Design) _view.VisualElement.Focus();
        if (_mode != DesignerViewMode.Source)
        {
            _refreshTimer.Stop();
            _refreshTimer.Start();
        }
    }

    private string GetResolvedCssDiskStamp()
    {
        var stamps = new System.Collections.Generic.List<string>(_resolvedCssPaths.Length);
        foreach (string path in _resolvedCssPaths)
        {
            try { stamps.Add(path + "@" + File.GetLastWriteTimeUtc(path).Ticks); }
            catch (Exception) { stamps.Add(path + "@missing"); }
        }
        stamps.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join("\n", stamps);
    }
    private string CaptureCurrentCssBufferStamp()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_cssCapture is null) return "unavailable";
        _cssCapture.CaptureStamp(out string stamp, _resolvedCssPaths);
        return stamp;
    }
    private void ApplyMode()
    {
        foreach (RadioButton button in _modeButtons)
        {
            bool selected = (button.Content as string) switch { "Design" => _mode == DesignerViewMode.Design, "Split" => _mode == DesignerViewMode.Split, "Source" => _mode == DesignerViewMode.Source, _ => false };
            button.IsChecked = selected; GubbDark.ApplyRadioButton(button, selected);
        }
        if (_canvas is null || _resizeThumb is null || !_activated)
            return;

        bool showCanvas = _mode != DesignerViewMode.Source;
        bool showSource = _mode != DesignerViewMode.Design;
        bool showResizeThumb = _mode == DesignerViewMode.Split;
        _canvas.Visibility = showCanvas ? Visibility.Visible : Visibility.Collapsed;
        _sourceWorkspace.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;
        _resizeThumb.Visibility = showResizeThumb ? Visibility.Visible : Visibility.Collapsed;
        _resizeThumb.IsEnabled = showResizeThumb;

        GridLength canvasRowHeight = _mode switch
        {
            DesignerViewMode.Design => new GridLength(1, GridUnitType.Star),
            DesignerViewMode.Split => new GridLength(ClampSplitHeight(_splitHeight)),
            _ => new GridLength(0)
        };
        GridLength sourceRowHeight = _mode == DesignerViewMode.Design
            ? new GridLength(0)
            : new GridLength(1, GridUnitType.Star);
        _body.RowDefinitions[0].Height = canvasRowHeight;
        _body.RowDefinitions[2].Height = sourceRowHeight;
    }
    private void SaveAndProhibitTextInput()
    {
        if (_hasInputOverride) return;
        IEditorOptions options = _view.Options; EditorOptionKey<bool> option = DefaultTextViewOptions.ViewProhibitUserInputId;
        _previousInputOptionWasLocal = options.IsOptionDefined(option, localScopeOnly: true); _previousInputOption = options.GetOptionValue(option); options.SetOptionValue(option, true); _hasInputOverride = true;
    }
    private void RestoreTextInputOption()
    {
        if (!_hasInputOverride) return;
        EditorOptionKey<bool> option = DefaultTextViewOptions.ViewProhibitUserInputId;
        if (_previousInputOptionWasLocal) _view.Options.SetOptionValue(option, _previousInputOption); else _view.Options.ClearOptionValue(option);
        _hasInputOverride = false;
    }
    private double ClampSplitHeight(double requestedHeight)
    {
        double availableHeight = _body.ActualHeight;
        if (availableHeight <= MinimumSplitHeight * 2)
            return Math.Max(0, availableHeight * 0.5);

        double maximumHeight = availableHeight - MinimumSplitHeight;
        return Math.Max(MinimumSplitHeight, Math.Min(maximumHeight, requestedHeight));
    }
    private void ResizeDesigner(object? sender, DragDeltaEventArgs args)
    {
        InvalidateDropHint();
        double requestedHeight = _body.RowDefinitions[0].ActualHeight + args.VerticalChange;
        _splitHeight = ClampSplitHeight(requestedHeight);
        _body.RowDefinitions[0].Height = new GridLength(_splitHeight);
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
            return;

        InvalidateDropHint();
        double requestedHeight = _body.RowDefinitions[0].ActualHeight + delta;
        _splitHeight = ClampSplitHeight(requestedHeight);
        _body.RowDefinitions[0].Height = new GridLength(_splitHeight);
        args.Handled = true;
    }
    private void OnBodySizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_activated || _canvas is null)
            return;

        InvalidateDropHint();
        if (_mode == DesignerViewMode.Split)
        {
            _splitHeight = ClampSplitHeight(_splitHeight);
            _body.RowDefinitions[0].Height = new GridLength(_splitHeight);
        }
        _lastRequestedSnapshot = null;
    }

    private void OnViewClosed(object? sender, EventArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Dispose();
    }
}
