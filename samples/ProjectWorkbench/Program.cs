using System.Globalization;
using System.Reflection;
using System.Text;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Hosting.Vulkan;
using Gubb.Layout;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.ProjectWorkbench;

internal static class Program
{
    private const string TestFixtureRootOption = "--test-fixture-root";
    private const string NativeFolderPickerOption = "--native-folder-picker";

    [STAThread]
    private static int Main(string[] args)
    {
        string? testFixtureRoot = null;
        bool nativeFolderPicker = false;
        for (int index = 0; index < args.Length; index++)
        {
            if (args[index] == NativeFolderPickerOption)
            {
                nativeFolderPicker = true;
                continue;
            }

            if (args[index] == TestFixtureRootOption && testFixtureRoot is null &&
                index + 1 < args.Length && Path.IsPathFullyQualified(args[index + 1]))
            {
                testFixtureRoot = Path.GetFullPath(args[++index]);
                continue;
            }

            Console.Error.WriteLine($"Usage: Gubb.ProjectWorkbench.exe [{TestFixtureRootOption} <absolute-directory>] [{NativeFolderPickerOption}]");
            return 2;
        }

        ProjectWorkbenchView? view = null;
        UiContext? context = null;
        EventHandler<System.ComponentModel.CancelEventArgs>? closeRequested = null;
        UiWindow? window = null;
        WorkbenchSettings? settings = null;
        int exitCode = 1;
        bool contextDisposed = true;
        try
        {
            settings = WorkbenchSettings.Load(isolated: testFixtureRoot is not null);
            WorkbenchPreferences preferences = settings.Preferences;
            SampleProject? project = null;
            string? fixtureFailure = null;
            if (testFixtureRoot is not null)
            {
                project = SampleProject.OpenOrCreate(testFixtureRoot);
            }
            else
            {
                try { project = SampleProject.OpenOrCreate(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    fixtureFailure = $"Could not provision sample fixture: {error.Message} Resolve local data directory access, then restart Project Workbench.";
                }
            }
            view = new ProjectWorkbenchView(project, fixtureFailure, preferences, testFixtureRoot, nativeFolderPicker);
#if WINDOWS
            context = Win32Hosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#else
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
            window = context.OpenWindow(UiContent.Automatic(view.Root),
                new UiWindowOptions("Project Workbench", 1000, 680, Frame: UiFrameMode.GubbDrawn)
                {
                    MinimumContentWidth = 520,
                    MinimumContentHeight = 320
                });
            using IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
            view.AttachWindow(window);
#if WINDOWS
            Win32Hosting.EnableAccessibility(window, view.AccessibilityOptions);
#endif
            closeRequested = (_, args) => view.OnCloseRequested(args);
            window.CloseRequested += closeRequested;
            context.Run();
            settings.Save(view.GetPreferences());
            exitCode = 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
        }
        finally
        {
            if (window is not null && closeRequested is not null)
                window.CloseRequested -= closeRequested;
            if (context is not null)
            {
                contextDisposed = false;
                try { context.Dispose(); contextDisposed = true; }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
            // The context borrows the root; release it only after the host disposes cleanly.
            if (contextDisposed)
            {
                try { view?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
        }
        return exitCode;
    }
}

internal sealed class ProjectWorkbenchView : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly SampleProject? _sampleProject;
    private readonly string? _testFixtureRoot;
    private readonly bool _nativeFolderPicker;
    private readonly SplitContainer _split;
    private readonly TreeView _tree;
    private readonly TextEditor _editor;
    private readonly Label _fixture;
    private readonly Label _active;
    private readonly Label _status;
    private readonly Button _save;
    private readonly Button _revert;
    private readonly Button _openFolder;
    private readonly Button _openSample;
    private readonly Button _cancelScan;
    private readonly Button _findNext;
    private readonly Button _findPrevious;
    private readonly Button _findClose;
    private readonly UiElement _toolbar;
    private readonly UiElement _findBar;
    private readonly TextBox _findQuery;
    private readonly Dictionary<TreeNode, string> _filePaths = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, TreeNode> _nodesByPath = new(StringComparer.Ordinal);
    private ActiveDocument? _baseline;
    private ReadOnlyProjectFolderSnapshot? _folderSnapshot;
    private UiWindow? _window;
    private UiPostHandle? _posts;
    private IDisposable? _saveShortcut;
    private IDisposable? _findShortcut;
    private IDisposable? _findNextShortcut;
    private IDisposable? _findPreviousShortcut;
    private FolderLoadRequest? _folderLoad;
    private long _folderRequestId;
    private bool _openBusy;
    private bool _restoringSelection;
    private bool _updatingDocument;
    private bool _resettingFind;
    private bool _findOpen;
    private long _documentGeneration;
    private long _draftRevision;
    private PromptReceipt? _pendingPrompt;
    private PromptReceipt? _closePermit;
    private string? _closePermitAction;
    private string _lastSampleFile;

    internal ProjectWorkbenchView(SampleProject? project, string? fixtureFailure, WorkbenchPreferences preferences,
        string? testFixtureRoot = null, bool nativeFolderPicker = false)
    {
        _sampleProject = project;
        _testFixtureRoot = testFixtureRoot;
        _nativeFolderPicker = nativeFolderPicker;
        _lastSampleFile = preferences.SampleFile;
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Gubb.ProjectWorkbench.workbench.gubb")
            ?? throw new InvalidOperationException("The embedded compiled Project Workbench UI resource is missing.");
        CompiledUiDescription description = CompiledUiCodec.Read(stream);
        _prepared = CompiledUiLoader.PrepareForRoot(_root, description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["open-folder"] = (_, _) => OpenFolder(),
            ["open-sample"] = (_, _) => OpenSample(),
            ["cancel-scan"] = (_, _) => CancelScan(),
            ["save"] = (_, _) => Save(),
            ["revert"] = (_, _) => Revert(),
            ["find-next"] = (_, _) => FindNext(),
            ["find-previous"] = (_, _) => FindPrevious(),
            ["find-close"] = (_, _) => CloseFind(returnFocus: true)
        });
        try
        {
            _root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
            _root.SetStyleSheets([_prepared.StyleSheet]);
            _root.AddChild(_prepared.Instance);
            UiInstance ui = _prepared.Instance;
            _tree = ui.Find<TreeView>("tree")
                ?? throw new InvalidOperationException("The authored TreeView is missing.");
            _editor = ui.Find<TextEditor>("editor")
                ?? throw new InvalidOperationException("The authored text editor is missing.");
            _fixture = ui.Find<Label>("fixture")
                ?? throw new InvalidOperationException("The authored fixture label is missing.");
            _active = ui.Find<Label>("active")
                ?? throw new InvalidOperationException("The authored active path label is missing.");
            _status = ui.Find<Label>("status")
                ?? throw new InvalidOperationException("The authored status label is missing.");
            _split = ui.Find<SplitContainer>("split")
                ?? throw new InvalidOperationException("The authored SplitContainer is missing.");
            _save = ui.Find<Button>("save") ?? throw new InvalidOperationException("The authored Save button is missing.");
            _revert = ui.Find<Button>("revert") ?? throw new InvalidOperationException("The authored Revert button is missing.");
            _openFolder = ui.Find<Button>("open-folder") ?? throw new InvalidOperationException("The authored Open Folder button is missing.");
            _openSample = ui.Find<Button>("open-sample") ?? throw new InvalidOperationException("The authored Open Sample button is missing.");
            _cancelScan = ui.Find<Button>("cancel-scan") ?? throw new InvalidOperationException("The authored Cancel Scan button is missing.");
            _findNext = ui.Find<Button>("find-next") ?? throw new InvalidOperationException("The authored Find Next button is missing.");
            _findPrevious = ui.Find<Button>("find-previous") ?? throw new InvalidOperationException("The authored Find Previous button is missing.");
            _findClose = ui.Find<Button>("find-close") ?? throw new InvalidOperationException("The authored Find Close button is missing.");
            _toolbar = ui.Find<UiElement>("toolbar") ?? throw new InvalidOperationException("The authored toolbar is missing.");
            _findBar = ui.Find<UiElement>("find-bar") ?? throw new InvalidOperationException("The authored Find bar is missing.");
            _findQuery = ui.Find<TextBox>("find-query") ?? throw new InvalidOperationException("The authored Find field is missing.");

            _fixture.Text = project is null ? "Project: sample unavailable" : $"Project: sample · {project.RootPath}";
            _split.PreferredFirstSize = preferences.ExplorerWidth;
            _editor.IsReadOnly = true;
            _tree.SelectionChanged += TreeSelectionChanged;
            _editor.TextChanged += (_, _) =>
            {
                if (_updatingDocument) return;
                unchecked { _draftRevision++; }
                RefreshDocumentState();
            };
            _editor.OperationFailed += (_, args) => SetStatus($"Edit failed: {args.Message}");
            _findQuery.TextChanged += (_, _) => { if (!_resettingFind) FindFromSelection(); };
            RefreshDocumentState();
            if (_sampleProject is null)
            {
                SetStatus(fixtureFailure ?? "The sample fixture is unavailable. Resolve local data directory access, then restart Project Workbench.");
                return;
            }
            PopulateTree(_sampleProject.RelativeFiles);
            _active.Text = "Active: (none)";
            string initialPath = ValidateSampleFile(_lastSampleFile);
            _tree.SelectedNode = _nodesByPath[initialPath];
        }
        catch
        {
            try { _root.Dispose(); }
            finally { _prepared.Dispose(); }
            throw;
        }
    }

    internal UiRoot Root => _root;

    internal WorkbenchPreferences GetPreferences() => new(_split.PreferredFirstSize, _lastSampleFile);

    private string ValidateSampleFile(string? relativePath) =>
        _sampleProject is not null && relativePath is not null &&
        _sampleProject.RelativeFiles.Contains(relativePath, StringComparer.Ordinal)
            ? relativePath : "notes.txt";

#if WINDOWS
    internal Win32AccessibilityOptions AccessibilityOptions => new()
    {
        Names = new Dictionary<UiElement, string>(ReferenceEqualityComparer.Instance)
        {
            [_toolbar] = "Project actions",
            [_openFolder] = "Open Folder",
            [_openSample] = "Open Sample",
            [_cancelScan] = "Cancel Scan",
            [_save] = "Save",
            [_revert] = "Revert",
            [_findBar] = "Find actions",
            [_findNext] = "Next",
            [_findPrevious] = "Previous",
            [_findClose] = "Close",
            [_findQuery] = "Find",
            [_tree] = "Project files",
            [_editor] = "Document",
            [_active] = "Active document"
        },
        Status = _status,
        DocumentGeneration = () => _documentGeneration
    };
#endif

    internal void AttachWindow(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        _posts = window.Posts;
        _saveShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.S, KeyModifiers.Control), () =>
        {
            if (_save.IsEnabled) Save();
        });
        _findShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.F, KeyModifiers.Control), OpenFind);
        _findNextShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.F3, KeyModifiers.None), FindNextShortcut);
        _findPreviousShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.F3, KeyModifiers.Shift), FindPreviousShortcut);
        window.GeometryChanged += (_, _) => UpdateTreeViewportHeight();
        UpdateTreeViewportHeight();
        window.Closed += (_, _) => CancelFolderLoad();
    }

    private void UpdateTreeViewportHeight()
    {
        if (!_root.TryGetLayoutBounds(_tree, out LayoutBox box)) return;
        LayoutLength height = LayoutLength.Pixels(box.ContentBox.Height);
        if (_tree.ViewportStyle.TryGet(LayoutProperties.Height, out LayoutLength current) && current == height) return;
        _tree.ViewportStyle.Set(LayoutProperties.Height, height);
    }

    private void OpenFolder()
    {
        if (_openBusy || _root.IsDisposed) return;
        if (IsDirty)
        {
            SetStatus("Cannot open a project folder: save or revert the current sample changes first.");
            return;
        }
        if (_window is not { State: UiWindowState.Open } window)
        {
            SetStatus("The project window is not available.");
            return;
        }

        var request = new FolderLoadRequest(++_folderRequestId);
        _folderLoad = request;
        _openBusy = true;
        _openFolder.IsEnabled = false;
        RefreshProjectActions();
        _ = SelectFolderAsync(request, window);
    }

    private async Task SelectFolderAsync(FolderLoadRequest request, UiWindow window)
    {
        UiFilePickerResult result;
        try
        {
#if WINDOWS
            CancellationToken pickerCancellation = _nativeFolderPicker ? CancellationToken.None : request.Token;
#else
            CancellationToken pickerCancellation = request.Token;
#endif
            result = await window.PickFileAsync(new UiFilePickerOptions(
                UiFilePickerMode.OpenFolder,
                provider: _nativeFolderPicker ? UiFilePickerProvider.Native : UiFilePickerProvider.Gubb,
                startingDirectory: _testFixtureRoot), pickerCancellation).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            bool delivered = await TryDeliverFolderActionAsync(request,
                () => CompleteFolderSelection(request, window, null, error)).ConfigureAwait(false);
            if (!delivered) request.Dispose();
            return;
        }

        bool selectionDelivered = await TryDeliverFolderActionAsync(request,
            () => CompleteFolderSelection(request, window, result, null)).ConfigureAwait(false);
        if (!selectionDelivered) request.Dispose();
    }

    private async Task<bool> TryDeliverFolderActionAsync(FolderLoadRequest request, Action deliver)
    {
        while (!request.IsRetired)
        {
            try
            {
                UiPostHandle? posts = _posts;
                if (posts is null) return false;
                if (posts.TryPost(deliver)) return true;
            }
            catch (Exception)
            {
                // Retry failed wakes until the operation is retired or its window closes.
            }

            try { await Task.Delay(TimeSpan.FromMilliseconds(50), request.DeliveryToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
        }

        return false;
    }

    private void CompleteFolderSelection(FolderLoadRequest request, UiWindow window,
        UiFilePickerResult? result, Exception? failure)
    {
        if (!ReferenceEquals(_folderLoad, request))
        {
            request.Dispose();
            return;
        }

        if (!ReferenceEquals(_window, window) || !IsLiveWindow())
        {
            FinishFolderSelection(request);
            return;
        }
        if (IsDirty)
        {
            FinishFolderSelection(request);
            SetStatus("Cannot open that folder: the current document changed while the picker was open. Save or revert first.");
            return;
        }
        if (failure is not null)
        {
            FinishFolderSelection(request);
            SetStatus($"Folder picker failed: {failure.Message}");
            return;
        }

        if (result is not { Status: UiFilePickerStatus.Selected, Path: { } folderPath })
        {
            FinishFolderSelection(request);
            SetStatus(result?.Status switch
            {
                UiFilePickerStatus.Cancelled => "Folder selection cancelled.",
                UiFilePickerStatus.Busy => "Folder selection unavailable: the window is busy.",
                UiFilePickerStatus.Unsupported => $"Folder selection unavailable: {result?.Detail ?? "folder selection is unsupported."}",
                _ => $"Folder picker failed: {result?.Detail ?? "no further detail was provided."}"
            });
            return;
        }

        _cancelScan.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _cancelScan.IsEnabled = true;
        SetStatus($"Listing {folderPath}…");
        request.StartScan();
        _ = LoadFolderAsync(request, folderPath);
    }

    private void FinishFolderSelection(FolderLoadRequest request)
    {
        if (ReferenceEquals(_folderLoad, request)) _folderLoad = null;
        request.Retire();
        request.Dispose();
        FinishFolderOpen();
    }

    private async Task LoadFolderAsync(FolderLoadRequest request, string folderPath)
    {
        ReadOnlyProjectFolderSnapshot? snapshot = null;
        Exception? failure = null;
        bool cancelled = false;
        try
        {
            CancellationToken cancellationToken = request.Token;
            snapshot = await Task.Run(
                () => ReadOnlyProjectFolder.Open(folderPath, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception error)
        {
            failure = error;
        }

        try
        {
            await TryDeliverFolderActionAsync(request,
                () => CompleteFolderLoad(request, snapshot, failure, cancelled)).ConfigureAwait(false);
        }
        finally { request.Dispose(); }
    }

    private void CompleteFolderLoad(FolderLoadRequest request, ReadOnlyProjectFolderSnapshot? snapshot, Exception? failure, bool cancelled)
    {
        if (!ReferenceEquals(_folderLoad, request) || request.Id != _folderRequestId) return;
        cancelled |= request.IsCancellationRequested;
        _folderLoad = null;
        FinishFolderOpen();
        if (!IsLiveWindow() || _root.IsDisposed) return;
        HideCancelScan();
        if (cancelled)
        {
            SetStatus("Folder listing cancelled.");
            return;
        }
        if (IsDirty)
        {
            SetStatus("The folder listing was discarded because the current document became modified.");
            return;
        }
        if (failure is not null)
        {
            SetStatus($"Could not list the selected folder: {failure.Message} The current project remains open.");
            return;
        }
        if (snapshot is null)
        {
            SetStatus("Folder listing returned no result. The current project remains open.");
            return;
        }

        CloseFind(returnFocus: false);
        unchecked { _documentGeneration++; }
        _folderSnapshot = snapshot;
        _baseline = null;
        _restoringSelection = true;
        try
        {
            _tree.ClearNodes();
            _filePaths.Clear();
            _nodesByPath.Clear();
            _updatingDocument = true;
            try { _editor.ResetDocument(string.Empty); }
            finally { _updatingDocument = false; }
            _editor.IsReadOnly = true;
            PopulateTree(snapshot.Entries.Where(entry => entry.Kind == ProjectFolderEntryKind.TextFile)
                .Select(entry => entry.RelativePath));
            _active.Text = "Active: (none)";
            _fixture.Text = $"Project: {snapshot.RootPath} · read-only{(snapshot.IsPartial ? " · partial listing" : string.Empty)}";
            RefreshDocumentState();
        }
        finally
        {
            _restoringSelection = false;
        }
        SetStatus(snapshot.IsPartial
            ? $"Opened {snapshot.RootPath} read-only. Listing is partial because some entries could not be read or limits were reached."
            : $"Opened {snapshot.RootPath} read-only.");
    }

    private bool IsLiveWindow() => !_root.IsDisposed && _window is { State: UiWindowState.Open };

    private void FinishFolderOpen()
    {
        _openBusy = false;
        if (!_root.IsDisposed && _window is { State: UiWindowState.Open })
            _openFolder.IsEnabled = true;
        RefreshProjectActions();
    }

    private void RefreshProjectActions()
    {
        if (_root.IsDisposed) return;
        bool enabled = _folderSnapshot is not null && _sampleProject is not null && !_openBusy && _folderLoad is null;
        bool wasEnabled = _openSample.IsEnabled;
        if (wasEnabled && !enabled && !_openBusy && _folderLoad is null && _openSample.IsFocused &&
            IsLiveWindow() && _window is { State: UiWindowState.Open } window)
            window.TryFocus(_editor);
        _openSample.IsEnabled = enabled;
    }

    private void HideCancelScan()
    {
        if (!IsLiveWindow() || _root.IsDisposed) return;
        bool hadFocus = _cancelScan.IsFocused;
        if (hadFocus && _window is { State: UiWindowState.Open } window)
            window.TryFocus(_openFolder);
        _cancelScan.IsEnabled = false;
        _cancelScan.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
    }

    private void CancelScan()
    {
        FolderLoadRequest? request = _folderLoad;
        if (request is null || request.IsCancellationRequested) return;
        bool hadFocus = _cancelScan.IsFocused;
        request.Cancel();
        _cancelScan.IsEnabled = false;
        if (hadFocus && IsLiveWindow() && _window is { State: UiWindowState.Open } window)
            window.TryFocus(_editor);
        SetStatus("Cancelling folder listing…");
    }

    private void OpenSample()
    {
        if (_folderSnapshot is null || _sampleProject is null || _openBusy || _folderLoad is not null) return;
        if (IsDirty)
        {
            SetStatus("Cannot reopen the sample: save or revert the current sample changes first.");
            return;
        }

        string sampleFile = ValidateSampleFile(_lastSampleFile);
        SampleDocument notes;
        try
        {
            notes = _sampleProject.Read(sampleFile);
            if (!string.Equals(notes.RelativePath, sampleFile, StringComparison.Ordinal))
                throw new InvalidDataException($"The fixture returned '{notes.RelativePath}' when '{sampleFile}' was requested.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            SetStatus($"Could not reopen the sample: {error.Message} The current project remains open.");
            return;
        }

        CloseFind(returnFocus: false);
        unchecked { _documentGeneration++; }
        _folderSnapshot = null;
        _baseline = new ActiveDocument(notes.RelativePath, notes.Text, notes);
        _restoringSelection = true;
        try
        {
            _tree.ClearNodes();
            _filePaths.Clear();
            _nodesByPath.Clear();
            PopulateTree(_sampleProject.RelativeFiles);
            _tree.SelectedNode = _nodesByPath[notes.RelativePath];
            _editor.IsReadOnly = false;
            _updatingDocument = true;
            try { _editor.ResetDocument(notes.Text); }
            finally { _updatingDocument = false; }
            _fixture.Text = $"Project: sample · {_sampleProject.RootPath}";
            RefreshDocumentState();
        }
        finally { _restoringSelection = false; }
        _lastSampleFile = notes.RelativePath;
        SetStatus($"Opened {notes.RelativePath}.");
    }

    private void CancelFolderLoad()
    {
        ++_folderRequestId;
        FolderLoadRequest? request = _folderLoad;
        _folderLoad = null;
        if (request is not null)
        {
            request.Retire();
            if (!request.IsScanning) request.Dispose();
        }
        _openBusy = false;
    }

    internal void OnCloseRequested(System.ComponentModel.CancelEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (_closePermit is { Intent: PromptIntent.Close } permit && IsCurrentReceipt(permit) &&
            (_closePermitAction == "discard" || _closePermitAction == "save" && !IsDirty))
        {
            _closePermit = null;
            _closePermitAction = null;
            _pendingPrompt = null;
            CancelFolderLoad();
            return;
        }
        _closePermit = null;
        _closePermitAction = null;
        if (IsDirty)
        {
            args.Cancel = true;
            if (_pendingPrompt is { Intent: PromptIntent.Close }) return;
            if (_pendingPrompt is not null)
            {
                SetStatus("Finish the current unsaved-changes prompt before closing.");
                return;
            }
            PromptReceipt receipt = CreateReceipt(PromptIntent.Close);
            _pendingPrompt = receipt;
            QueuePrompt(receipt, null);
            return;
        }
        CancelFolderLoad();
    }

    private PromptReceipt CreateReceipt(PromptIntent intent, TreeNode? targetNode = null, string? targetPath = null) => new(
        intent, _baseline, _draftRevision, _documentGeneration, _window,
        _folderSnapshot, targetNode, targetPath);

    private bool IsCurrentReceipt(PromptReceipt receipt) =>
        ReferenceEquals(_pendingPrompt, receipt) && IsLiveWindow() &&
        ReferenceEquals(_window, receipt.Window) && ReferenceEquals(_baseline, receipt.Baseline) &&
        _draftRevision == receipt.DraftRevision && _documentGeneration == receipt.DocumentGeneration &&
        ReferenceEquals(_folderSnapshot, receipt.FolderSnapshot) &&
        (receipt.Intent != PromptIntent.FileSelection ||
            receipt.TargetNode is { } targetNode && receipt.TargetPath is { } targetPath &&
            _filePaths.TryGetValue(targetNode, out string? mappedPath) &&
            string.Equals(mappedPath, targetPath, StringComparison.Ordinal) &&
            _nodesByPath.TryGetValue(targetPath, out TreeNode? mappedNode) &&
            ReferenceEquals(mappedNode, targetNode) && ReferenceEquals(_tree.SelectedNode, GetActiveNode()));

    private void QueuePrompt(PromptReceipt receipt, string? message)
    {
        UiPostHandle? posts = _posts;
        bool queued = false;
        try { queued = posts?.TryPost(() => StartPrompt(receipt, message)) == true; }
        catch (Exception) { }
        if (!queued)
        {
            if (ReferenceEquals(_pendingPrompt, receipt)) _pendingPrompt = null;
            if (ReferenceEquals(_closePermit, receipt))
            {
                _closePermit = null;
                _closePermitAction = null;
            }
            SetStatus(PromptFallbackStatus(receipt));
        }
    }

    private void StartPrompt(PromptReceipt receipt, string? message)
    {
        if (!IsCurrentReceipt(receipt))
        {
            if (ReferenceEquals(_pendingPrompt, receipt)) _pendingPrompt = null;
            if (ReferenceEquals(_closePermit, receipt)) { _closePermit = null; _closePermitAction = null; }
            return;
        }
        IReadOnlyList<UiPromptAction> actions =
        [new("save", "Save"), new("discard", "Discard"), new("cancel", "Cancel")];
        string promptMessage = message is null
            ? "This document has unsaved changes."
            : $"{message}\n\nChoose Save to retry, Discard to continue without saving, or Cancel to keep editing.";
        UiPromptStartResult result = receipt.Window!.TryShowPrompt(
            new UiPromptOptions(promptMessage, actions, "cancel"),
            action => OnPromptCompleted(receipt, action));
        if (result == UiPromptStartResult.Started) return;
        if (ReferenceEquals(_pendingPrompt, receipt)) _pendingPrompt = null;
        _closePermit = null;
        _closePermitAction = null;
        SetStatus(PromptFallbackStatus(receipt));
    }

    private static string PromptFallbackStatus(PromptReceipt receipt) => receipt.Intent switch
    {
        PromptIntent.Close => "Unsaved changes. Save or Revert before closing.",
        PromptIntent.FileSelection => $"Cannot open {receipt.TargetPath}: save or revert the current changes first.",
        _ => "Unsaved changes."
    };

    private void OnPromptCompleted(PromptReceipt receipt, string action)
    {
        if (!IsCurrentReceipt(receipt))
        {
            if (ReferenceEquals(_pendingPrompt, receipt)) _pendingPrompt = null;
            if (ReferenceEquals(_closePermit, receipt)) { _closePermit = null; _closePermitAction = null; }
            return;
        }
        if (action == "cancel")
        {
            _pendingPrompt = null;
            SetStatus(receipt.Intent == PromptIntent.Close
                ? "Close cancelled. Changes remain in the editor."
                : "File selection cancelled. Changes remain in the editor.");
            return;
        }
        if (action == "save")
        {
            if (!TrySaveDraft(out string failure))
            {
                QueuePrompt(receipt, failure);
                return;
            }
            receipt.Baseline = _baseline;
        }
        else if (action != "discard")
        {
            _pendingPrompt = null;
            return;
        }

        if (receipt.Intent == PromptIntent.FileSelection)
        {
            CompleteDirtyFileSelection(receipt);
            return;
        }

        receipt.DraftRevision = _draftRevision;
        _closePermit = receipt;
        _closePermitAction = action;
        try { receipt.Window!.RequestClose(); }
        finally
        {
            if (ReferenceEquals(_closePermit, receipt))
            {
                _closePermit = null;
                _closePermitAction = null;
            }
            if (ReferenceEquals(_pendingPrompt, receipt)) _pendingPrompt = null;
        }
    }

    private bool IsDirty => _baseline is { SampleDocument: not null } baseline &&
        !string.Equals(_editor.Text, baseline.Text, StringComparison.Ordinal);

    private void PopulateTree(IEnumerable<string> relativeFiles)
    {
        var folders = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
        foreach (string relativePath in relativeFiles)
        {
            string[] parts = relativePath.Split('/');
            TreeNode? parent = null;
            string accumulated = string.Empty;
            for (int index = 0; index < parts.Length - 1; index++)
            {
                accumulated = accumulated.Length == 0 ? parts[index] : $"{accumulated}/{parts[index]}";
                if (!folders.TryGetValue(accumulated, out TreeNode? folder))
                {
                    folder = new TreeNode(SafeTreeText(parts[index])) { IsExpanded = true };
                    folders.Add(accumulated, folder);
                    if (parent is null) _tree.AddNode(folder); else parent.AddNode(folder);
                }
                parent = folder;
            }
            var file = new TreeNode(SafeTreeText(parts[^1]));
            _filePaths.Add(file, relativePath);
            _nodesByPath.Add(relativePath, file);
            if (parent is null) _tree.AddNode(file); else parent.AddNode(file);
        }
    }

    private void TreeSelectionChanged(object? sender, TreeViewSelectionChangedEventArgs args)
    {
        if (_restoringSelection) return;
        if (args.NewNode is null)
        {
            if (IsDirty)
            {
                RestoreActiveSelection();
                SetStatus("Cannot change selection: save or revert the current changes first.");
            }
            return;
        }
        if (!_filePaths.TryGetValue(args.NewNode, out string? relativePath))
        {
            if (IsDirty)
            {
                RestoreActiveSelection();
                SetStatus($"Cannot select folder '{args.NewNode.Text}': save or revert the current changes first.");
            }
            else SetStatus($"Folder: {args.NewNode.Text}. Choose a file to open it.");
            return;
        }
        if (IsDirty)
        {
            RestoreActiveSelection();
            if (_pendingPrompt is not null) return;
            PromptReceipt receipt = CreateReceipt(PromptIntent.FileSelection, args.NewNode, relativePath);
            _pendingPrompt = receipt;
            QueuePrompt(receipt, null);
            return;
        }
        TryRead(relativePath);
    }

    private void TryRead(string relativePath)
    {
        if (!TryPrepareRead(relativePath, _folderSnapshot, _sampleProject, out ActiveDocument? document,
                out string? sampleFile, out Exception? failure))
        {
            RestoreActiveSelection();
            SetStatus($"Could not read {relativePath}: {failure!.Message} Select the file again to retry.");
            return;
        }
        CommitPreparedFile(document!, sampleFile, null);
    }

    private bool TryPrepareRead(
        string relativePath,
        ReadOnlyProjectFolderSnapshot? folderSnapshot,
        SampleProject? sampleProject,
        out ActiveDocument? document,
        out string? sampleFile,
        out Exception? failure)
    {
        document = null;
        sampleFile = null;
        failure = null;
        try
        {
            if (folderSnapshot is not null)
                document = new ActiveDocument(relativePath, ReadOnlyProjectFolder.ReadTextFile(folderSnapshot, relativePath), null);
            else
            {
                SampleDocument sample = (sampleProject ?? throw new InvalidOperationException("The sample fixture is unavailable.")).Read(relativePath);
                if (!string.Equals(sample.RelativePath, relativePath, StringComparison.Ordinal))
                    throw new InvalidDataException($"The fixture returned '{sample.RelativePath}' when '{relativePath}' was requested.");
                document = new ActiveDocument(sample.RelativePath, sample.Text, sample);
                sampleFile = ValidateSampleFile(sample.RelativePath);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            failure = error;
            return false;
        }
    }

    private void CompleteDirtyFileSelection(PromptReceipt receipt)
    {
        string targetPath = receipt.TargetPath!;
        if (!TryPrepareRead(targetPath, receipt.FolderSnapshot, _sampleProject,
                out ActiveDocument? document, out string? sampleFile, out Exception? failure))
        {
            if (!IsCurrentReceipt(receipt))
            {
                ClearReceipt(receipt);
                return;
            }
            _pendingPrompt = null;
            SetStatus($"Could not read {targetPath}: {failure!.Message} Select the file again to retry.");
            return;
        }
        if (!IsCurrentReceipt(receipt))
        {
            ClearReceipt(receipt);
            return;
        }
        _pendingPrompt = null;
        CommitPreparedFile(document!, sampleFile, receipt.TargetNode);
    }

    private void ClearReceipt(PromptReceipt receipt)
    {
        if (ReferenceEquals(_pendingPrompt, receipt)) _pendingPrompt = null;
        if (ReferenceEquals(_closePermit, receipt))
        {
            _closePermit = null;
            _closePermitAction = null;
        }
    }

    private void CommitPreparedFile(ActiveDocument document, string? sampleFile, TreeNode? selectedNode)
    {
        bool documentChanged = _baseline is null ||
            !string.Equals(_baseline.RelativePath, document.RelativePath, StringComparison.Ordinal) ||
            !string.Equals(_baseline.Text, document.Text, StringComparison.Ordinal) ||
            (_baseline.SampleDocument is null) != (document.SampleDocument is null);
        if (documentChanged) unchecked { _documentGeneration++; }
        CloseFind(returnFocus: false);
        _baseline = document;
        if (selectedNode is not null)
        {
            _restoringSelection = true;
            try { _tree.SelectedNode = selectedNode; }
            finally { _restoringSelection = false; }
        }
        _editor.IsReadOnly = document.SampleDocument is null;
        _updatingDocument = true;
        try
        {
            if (documentChanged) _editor.ResetDocument(document.Text);
            else _editor.Text = document.Text;
        }
        finally { _updatingDocument = false; }
        RefreshDocumentState();
        if (sampleFile is not null) _lastSampleFile = document.RelativePath;
        SetStatus($"Opened {document.RelativePath}{(document.SampleDocument is null ? " read-only" : string.Empty)}{(_folderSnapshot?.IsPartial == true ? " · partial listing" : string.Empty)}.");
    }

    private void Save()
    {
        ActiveDocument? activeDocument = _baseline;
        if (activeDocument?.SampleDocument is not { } document)
        {
            SetStatus("Save is available only for the disposable sample fixture.");
            return;
        }
        if (TrySaveDraft(out string failure)) SetStatus($"Saved {document.RelativePath}.");
        else SetStatus(failure);
    }

    private bool TrySaveDraft(out string failure)
    {
        failure = string.Empty;
        ActiveDocument? activeDocument = _baseline;
        if (activeDocument?.SampleDocument is not { } document)
        {
            failure = "Save is available only for the disposable sample fixture.";
            return false;
        }
        string text = _editor.Text;
        try
        {
            (_sampleProject ?? throw new InvalidOperationException("The sample fixture is unavailable.")).Save(document, text);
            SampleDocument saved = document with { Text = text };
            _baseline = activeDocument with { Text = text, SampleDocument = saved };
            RefreshDocumentState();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            failure = $"Could not save {document.RelativePath}: {error.Message} Changes remain in the editor.";
            SetStatus(failure);
            return false;
        }
    }

    private void Revert()
    {
        if (_baseline is not { SampleDocument: not null } document)
        {
            SetStatus("Revert is available only for the disposable sample fixture.");
            return;
        }
        _updatingDocument = true;
        try { _editor.Text = document.Text; }
        finally { _updatingDocument = false; }
        RefreshDocumentState();
        SetStatus($"Reverted to the loaded snapshot of {document.RelativePath}.");
    }

    private void OpenFind()
    {
        if (_baseline is null)
        {
            SetStatus("Find is available after opening a file.");
            return;
        }
        if (!_findOpen)
        {
            _resettingFind = true;
            try { _findQuery.Text = string.Empty; }
            finally { _resettingFind = false; }
            SetStatus("Enter text to find.");
        }
        _findOpen = true;
        SetFindBarVisible(true);
        if (_window is { State: UiWindowState.Open } window) window.TryFocus(_findQuery);
    }

    private void CloseFind(bool returnFocus)
    {
        if (returnFocus && _window is { State: UiWindowState.Open } window) window.TryFocus(_editor);
        _resettingFind = true;
        try { _findQuery.Text = string.Empty; }
        finally { _resettingFind = false; }
        _findOpen = false;
        SetFindBarVisible(false);
    }

    private void SetFindBarVisible(bool visible) =>
        _findBar.LocalStyle.Set(LayoutProperties.Display, visible ? LayoutDisplay.Flex : LayoutDisplay.None);

    private void FindFromSelection() => Find(_editor.SelectionStart);

    private void FindNext()
    {
        int start = _editor.SelectionStart + _editor.SelectionLength;
        Find(start);
    }

    private void FindNextShortcut()
    {
        if (!_findOpen) OpenFind();
        else FindNext();
    }

    private void FindPreviousShortcut()
    {
        if (!_findOpen) OpenFind();
        else FindPrevious();
    }

    private void FindPrevious()
    {
        string query = _findQuery.Text;
        if (query.Length == 0)
        {
            SetStatus("Enter text to find.");
            return;
        }

        string text = _editor.Text;
        int selectionStart = Math.Clamp(_editor.SelectionStart, 0, text.Length);
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int? match = SearchRangeBackward(text, query, 0, selectionStart, boundaries);
        if (match is null && selectionStart < text.Length)
            match = SearchRangeBackward(text, query, 0, text.Length, boundaries);
        if (match is not int found)
        {
            SetStatus($"No match for ‘{query}’.");
            return;
        }
        _editor.Select(found, query.Length);
        SetStatus($"Found ‘{query}’.");
    }

    private void Find(int start)
    {
        string query = _findQuery.Text;
        if (query.Length == 0)
        {
            SetStatus("Enter text to find.");
            return;
        }

        string text = _editor.Text;
        start = Math.Clamp(start, 0, text.Length);
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int? match = SearchRange(text, query, start, text.Length, boundaries);
        if (match is null && start > 0)
            match = SearchRange(text, query, 0, start, boundaries);
        if (match is not int found)
        {
            SetStatus($"No match for ‘{query}’.");
            return;
        }
        _editor.Select(found, query.Length);
        SetStatus($"Found ‘{query}’.");
    }

    private static int? SearchRange(string text, string query, int start, int endExclusive, int[] boundaries)
    {
        int candidate = start;
        while (candidate < endExclusive)
        {
            int found = text.IndexOf(query, candidate, StringComparison.OrdinalIgnoreCase);
            if (found < 0 || found >= endExclusive) return null;
            int end = found + query.Length;
            if (IsTextElementBoundary(boundaries, found, text.Length) && IsTextElementBoundary(boundaries, end, text.Length))
                return found;

            int next = Array.BinarySearch(boundaries, found);
            next = next >= 0 ? next + 1 : ~next;
            if (next >= boundaries.Length) return null;
            candidate = boundaries[next];
        }
        return null;
    }

    private static int? SearchRangeBackward(string text, string query, int start, int endExclusive, int[] boundaries)
    {
        int searchEnd = Math.Clamp(endExclusive, start, text.Length);
        while (searchEnd - start >= query.Length)
        {
            int relative = text.AsSpan(start, searchEnd - start)
                .LastIndexOf(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (relative < 0) return null;
            int found = start + relative;
            int end = found + query.Length;
            if (IsTextElementBoundary(boundaries, found, text.Length) && IsTextElementBoundary(boundaries, end, text.Length))
                return found;

            int boundary = Array.BinarySearch(boundaries, found);
            int earlierIndex = boundary >= 0 ? boundary - 1 : ~boundary - 1;
            if (earlierIndex < 0) return null;
            searchEnd = Math.Min(endExclusive, boundaries[earlierIndex] + query.Length);
        }
        return null;
    }

    private static bool IsTextElementBoundary(int[] boundaries, int offset, int textLength) =>
        offset == textLength || Array.BinarySearch(boundaries, offset) >= 0;

    private void RestoreActiveSelection()
    {
        TreeNode? node = GetActiveNode();
        _restoringSelection = true;
        try { _tree.SelectedNode = node; }
        finally { _restoringSelection = false; }
    }

    private TreeNode? GetActiveNode() =>
        _baseline is { } baseline && _nodesByPath.TryGetValue(baseline.RelativePath, out TreeNode? activeNode)
            ? activeNode : null;

    private void RefreshDocumentState()
    {
        bool dirty = IsDirty;
        bool sampleDocument = _baseline?.SampleDocument is not null;
        _save.IsEnabled = dirty && sampleDocument;
        _revert.IsEnabled = dirty && sampleDocument;
        string state = dirty ? " • modified" : _baseline is null ? string.Empty :
            _baseline.SampleDocument is null ? " • read-only" : " • saved snapshot";
        _active.Text = $"Active: {_baseline?.RelativePath ?? "(none)"}{state}";
        RefreshProjectActions();
    }

    private void SetStatus(string text) => _status.Text = text;

    private enum PromptIntent { Close, FileSelection }

    private sealed class PromptReceipt(
        PromptIntent intent,
        ActiveDocument? baseline,
        long draftRevision,
        long documentGeneration,
        UiWindow? window,
        ReadOnlyProjectFolderSnapshot? folderSnapshot,
        TreeNode? targetNode,
        string? targetPath)
    {
        internal PromptIntent Intent { get; } = intent;
        internal ActiveDocument? Baseline { get; set; } = baseline;
        internal long DraftRevision { get; set; } = draftRevision;
        internal long DocumentGeneration { get; } = documentGeneration;
        internal UiWindow? Window { get; } = window;
        internal ReadOnlyProjectFolderSnapshot? FolderSnapshot { get; } = folderSnapshot;
        internal TreeNode? TargetNode { get; } = targetNode;
        internal string? TargetPath { get; } = targetPath;
    }

    private static string SafeTreeText(string value)
    {
        var safe = new StringBuilder(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
                {
                    safe.Append(character).Append(value[++index]);
                }
                else safe.Append('\uFFFD');
            }
            else if (char.IsLowSurrogate(character) || char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                bool isLineSeparator = character is '\u2028' or '\u2029';
                safe.Append(char.IsControl(character) || isLineSeparator ? ' ' : '\uFFFD');
            }
            else safe.Append(character);
        }
        return safe.ToString();
    }

    public void Dispose()
    {
        _findPreviousShortcut?.Dispose();
        _findNextShortcut?.Dispose();
        _findShortcut?.Dispose();
        _saveShortcut?.Dispose();
        CancelFolderLoad();
        try { _root.Dispose(); }
        finally { _prepared.Dispose(); }
    }

    private sealed record ActiveDocument(string RelativePath, string Text, SampleDocument? SampleDocument);

    private sealed class FolderLoadRequest : IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly CancellationToken _token;
        private readonly CancellationTokenSource _deliveryStop = new();
        private readonly CancellationToken _deliveryToken;
        private bool _disposed;
        private bool _retired;
        private bool _cancelled;
        private bool _scanning;
        internal FolderLoadRequest(long id)
        {
            Id = id;
            _token = _cancellation.Token;
            _deliveryToken = _deliveryStop.Token;
        }
        internal long Id { get; }
        internal CancellationToken Token => _token;
        internal CancellationToken DeliveryToken => _deliveryToken;
        internal bool IsRetired { get { lock (_gate) return _retired; } }
        internal bool IsCancellationRequested { get { lock (_gate) return _cancelled; } }
        internal bool IsScanning { get { lock (_gate) return _scanning; } }
        internal void StartScan()
        {
            lock (_gate) _scanning = true;
        }
        internal void Cancel()
        {
            lock (_gate)
            {
                if (_cancelled) return;
                _cancelled = true;
                if (!_disposed) _cancellation.Cancel();
            }
        }
        internal void Retire()
        {
            lock (_gate)
            {
                _retired = true;
                if (!_cancelled)
                {
                    _cancelled = true;
                    if (!_disposed) _cancellation.Cancel();
                }
                if (!_disposed) _deliveryStop.Cancel();
            }
        }
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _cancellation.Dispose();
                _deliveryStop.Dispose();
            }
        }
    }
}
