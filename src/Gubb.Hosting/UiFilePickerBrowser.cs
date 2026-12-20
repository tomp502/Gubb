using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

internal sealed record FilePickerBrowserFilter(string Label, IReadOnlyList<string> Extensions);

internal interface IUiFilePickerRequest
{
    bool ValidationPending { get; }
    bool IsCurrent(UiFilePickerBrowser browser, UiWindow child);
    void Accept(UiFilePickerBrowser browser);
    void SelectionChanged(UiFilePickerBrowser browser);
}

/// <summary>Chooser adapter around the embeddable directory browser.</summary>
internal sealed class UiFilePickerBrowser : IDisposable
{
    internal sealed record ValidationSelection(string Directory, string[] FileNames, long Revision,
        UiFileBrowserSelectionSnapshot? MultipleSnapshot, string[]? ExpectedPaths,
        string? FolderPath = null, string? SelectedFolderPath = null);

    private const int HistoryLimit = 64;
    private readonly UiFilePickerMode _mode;
    private readonly bool _multipleSelection;
    private readonly string? _startDirectory;
    private readonly string? _rememberedStartDirectory;
    private readonly Action<string>? _onRememberedStartFailed;
    private readonly string? _suggestedFileName;
    private readonly IUiFilePickerRequest _request;
    private readonly UiRoot _root;
    private readonly PickerInputOwner _contentRoot;
    private readonly UiFileBrowser _browser;
    private readonly UiFilePickerPlaces _places;
    private readonly TextBox _nameQuery;
    private readonly TextBox _fileName;
    private readonly DropDownList _filter;
    private readonly Button _acceptButton;
    private readonly Button _cancelButton;
    private readonly Button _newFolderButton;
    private readonly UiElement _newFolderRow;
    private readonly TextBox _newFolderName;
    private readonly Button _createFolderButton;
    private readonly Button _cancelFolderButton;
    private readonly IReadOnlyList<FilePickerBrowserFilter> _filters;
    private readonly int _allFilesFilterIndex;
    private readonly Label _status;
    private readonly HashSet<string> _fileIconIdentities = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string?> _history = [];
    private readonly Dictionary<string, DecodedRasterImage?> _fileIconResults = new(StringComparer.OrdinalIgnoreCase);
    private UiWindow? _child;
    private Func<bool>? _compositionEnterHandler;
    private UiPostHandle? _ownerPosts;
    private CancellationTokenSource? _placesResolutionCancellation;
    private IUiNativeFileIconSession? _iconSession;
    private UiPostHandle? _iconPosts;
    private DecodedRasterImage? _folderIcon;
    private bool _folderIconReady;
    private bool _folderIconRequested;
    private int _iconCallbacksEnabled;
    private string? _selectedFileName;
    private string? _retainedRawFileName;
    private bool _fileNameCameFromSelection;
    private bool _initialSuggestionSelectionDone;
    private bool _settingFileName;
    private bool _disposed;
    private bool _browsingStopped;
    private bool _childRetired;
    private long _selectionRevision;
    private int _historyCursor = -1;
    private int? _pendingHistoryCursor;
    private long _folderCreationGeneration;
    private long _droppedFolderCreationGeneration;
    private bool _folderCreationPending;
    private bool _newFolderRowVisible;
    private CancellationTokenSource? _folderCreationCancellation;

    internal string? LastEligibleUserNavigation { get; private set; }

    internal UiFilePickerBrowser(UiFilePickerMode mode, string acceptCaption, string? startDirectory,
        string? rememberedStartDirectory, Action<string>? onRememberedStartFailed, string? suggestedFileName,
        IReadOnlyList<FilePickerBrowserFilter> filters, IUiFilePickerRequest request,
        bool multipleSelection = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(acceptCaption);
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        _mode = mode;
        _multipleSelection = multipleSelection;
        _startDirectory = startDirectory;
        _rememberedStartDirectory = rememberedStartDirectory;
        _onRememberedStartFailed = onRememberedStartFailed;
        _suggestedFileName = suggestedFileName;
        _request = request;
        FilePickerBrowserFilter[] supplied = filters.ToArray();
        int existingAllFiles = Array.FindIndex(supplied, filter => filter.Extensions.Count == 0);
        if (existingAllFiles >= 0)
        {
            _filters = Array.AsReadOnly(supplied);
            _allFilesFilterIndex = existingAllFiles;
        }
        else
        {
            var allFiles = new FilePickerBrowserFilter("All files", Array.Empty<string>());
            _filters = Array.AsReadOnly(supplied.Append(allFiles).ToArray());
            _allFilesFilterIndex = _filters.Count - 1;
        }

        _root = new UiRoot { Tag = "div" };
        _root.AddClass("gubb-file-picker-root");
        _root.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerRootWidth, FrameworkStyleDefaults.FilePickerRootHeight], discoverLayoutProperties: true);
        _contentRoot = new PickerInputOwner(this) { Tag = "div" };
        _contentRoot.AddClass("gubb-file-picker-content");
        _contentRoot.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerContentDisplay, FrameworkStyleDefaults.FilePickerContentDirection,
                FrameworkStyleDefaults.FilePickerContentGap, FrameworkStyleDefaults.FilePickerContentWidth,
                FrameworkStyleDefaults.FilePickerContentHeight, FrameworkStyleDefaults.FilePickerContentMinWidth,
                FrameworkStyleDefaults.FilePickerContentBoxSizing, FrameworkStyleDefaults.FilePickerContentPaddingLeft,
                FrameworkStyleDefaults.FilePickerContentPaddingRight, FrameworkStyleDefaults.FilePickerContentPaddingTop,
                FrameworkStyleDefaults.FilePickerContentPaddingBottom], discoverLayoutProperties: true);
        _root.AddChild(_contentRoot);

        _browser = UiFileBrowser.CreateOwnedBrowser(multipleSelection, directoriesOnly: mode == UiFilePickerMode.OpenFolder);
        _browser.AddClass("gubb-file-picker-browser-fit");
        _browser.InstallFrameworkStyleDefaults([FrameworkStyleDefaults.FilePickerBrowserFitMinHeight], discoverLayoutProperties: true);
        _browser.SelectionRevisionChanged += AdvanceSelectionRevision;
        _browser.LocationPublished += OnLocationPublished;
        _browser.NavigationFailed += OnNavigationFailed;
        _browser.HistoryBackRequested += NavigateBack;
        _browser.HistoryForwardRequested += NavigateForward;
        _browser.InitialNavigationFailed += OnInitialNavigationFailed;
        _browser.SelectionChangedInternal += OnBrowserSelectionChanged;
        _browser.FileActivating += OnBrowserFileActivating;
        _browser.FileActivationRequested += OnBrowserFileActivated;
        _browser.RowsChanged += RefreshRowIcons;
        _browser.RowsChanged += UpdateNewFolderAvailability;
        _browser.SelectionRevisionChanged += UpdateNewFolderAvailability;

        _places = new UiFilePickerPlaces();
        _places.PlaceSelected += path => _browser.NavigateUserInitiated(path);

        var searchRow = Row();
        searchRow.AddChild(new Label { Text = "Find by name" });
        _nameQuery = new TextBox { Placeholder = "Search this folder" };
        _nameQuery.AddClass("gubb-file-picker-edit");
        _nameQuery.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerEditFlexGrow, FrameworkStyleDefaults.FilePickerEditMinWidth], discoverLayoutProperties: true);
        _nameQuery.OwnerTextChanged += (_, _) => _browser.SetNameQuery(_nameQuery.Text);
        searchRow.AddChild(_nameQuery);

        var nameRow = Row();
        nameRow.AddChild(new Label { Text = "File name" });
        _fileName = new TextBox(_contentRoot) { Placeholder = "File name" };
        _fileName.AddClass("gubb-file-picker-edit");
        _fileName.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerEditFlexGrow, FrameworkStyleDefaults.FilePickerEditMinWidth], discoverLayoutProperties: true);
        _fileName.OwnerTextChanged += OnFileNameChanged;
        nameRow.AddChild(_fileName);
        nameRow.AddChild(new Label { Text = "File type" });
        _filter = new DropDownList(_filters.Select(filter => new DropDownOption(filter.Label, filter.Label)),
            selectedIndex: _allFilesFilterIndex);
        _filter.AddClass("gubb-file-picker-filter");
        _filter.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerFilterWidth, FrameworkStyleDefaults.FilePickerFilterMinWidth,
                FrameworkStyleDefaults.FilePickerFilterFlexShrink], discoverLayoutProperties: true);
        _filter.OwnerSelectionChanged += (_, _) => OnFilterChanged();
        nameRow.AddChild(_filter);

        _status = new Label { Text = "Choose a folder." };
        _status.AddClass("gubb-file-picker-status");
        _status.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerStatusDisplay, FrameworkStyleDefaults.FilePickerStatusMinHeight,
                FrameworkStyleDefaults.FilePickerStatusMaxHeight, FrameworkStyleDefaults.FilePickerStatusOverflowWrap],
            discoverLayoutProperties: true);
        _browser.StatusChanged += message => _status.Text = message;
        var actionRow = Row(FrameworkStyleDefaults.FilePickerActionsJustifyContent);
        actionRow.AddClass("gubb-file-picker-actions");
        _newFolderButton = new Button("New folder");
        _newFolderButton.OwnerClick += (_, _) => ShowNewFolderRow();
        _acceptButton = new Button(acceptCaption);
        _acceptButton.IsEnabled = false;
        _acceptButton.OwnerClick += (_, _) => AcceptCurrent();
        _cancelButton = new Button("Cancel");
        _cancelButton.OwnerClick += (_, _) => _child?.RequestClose();
        _newFolderRow = Row();
        _newFolderRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        _newFolderName = new TextBox(_contentRoot) { Placeholder = "Folder name" };
        _newFolderName.AddClass("gubb-file-picker-edit");
        _newFolderName.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerEditFlexGrow, FrameworkStyleDefaults.FilePickerEditMinWidth], discoverLayoutProperties: true);
        _createFolderButton = new Button("Create");
        _createFolderButton.OwnerClick += (_, _) => BeginCreateFolder();
        _cancelFolderButton = new Button("Cancel");
        _cancelFolderButton.OwnerClick += (_, _) => HideNewFolderRow();
        _newFolderRow.AddChild(new Label { Text = "New folder" });
        _newFolderRow.AddChild(_newFolderName);
        _newFolderRow.AddChild(_createFolderButton);
        _newFolderRow.AddChild(_cancelFolderButton);
        if (mode == UiFilePickerMode.SaveAs) actionRow.AddChild(_newFolderButton);
        actionRow.AddChild(_acceptButton);
        actionRow.AddChild(_cancelButton);

        _contentRoot.AddChild(_places.Element);
        _contentRoot.AddChild(searchRow);
        _contentRoot.AddChild(_browser);
        if (mode != UiFilePickerMode.OpenFolder)
            _contentRoot.AddChild(nameRow);
        _contentRoot.AddChild(_status);
        if (mode == UiFilePickerMode.SaveAs) _contentRoot.AddChild(_newFolderRow);
        _contentRoot.AddChild(actionRow);
        Content = UiContent.Automatic(_root);
    }

    internal UiContent Content { get; }
    internal string? DirectoryPath => _browser.DirectoryPath;
    internal string FileName => _fileNameCameFromSelection && _selectedFileName is not null
        ? _selectedFileName : _retainedRawFileName ?? _fileName.Text;
    internal long SelectionRevision => _selectionRevision;
    internal bool IsCurrentFor(UiWindow child) => !_disposed && !_browsingStopped &&
        ReferenceEquals(_child, child) && !_childRetired;
    internal UiFileBrowserSelectionSnapshot? CaptureMultipleSelectionSnapshot() =>
        _multipleSelection ? _browser.CaptureMultipleSelectionSnapshot() : null;
    internal bool IsCurrentMultipleSelectionSnapshot(UiFileBrowserSelectionSnapshot snapshot) =>
        _multipleSelection && _child is { } child && _request.IsCurrent(this, child) &&
        _browser.IsCurrentMultipleSelectionSnapshot(snapshot, child);
    internal ValidationSelection? CaptureSelectionForValidation()
    {
        if (_mode == UiFilePickerMode.OpenFolder)
        {
            if (_browser.NavigationPending)
            {
                ShowError("Wait for the current folder listing to finish.");
                return null;
            }

            string? currentDirectory = DirectoryPath;
            if (currentDirectory is null)
            {
                ShowError("Choose a folder.");
                return null;
            }

            UiFileBrowserEntry? selected = _browser.SelectedEntry;
            string folderPath = selected is { IsDirectory: true } ? selected.FullPath : currentDirectory;
            string? selectedFolderPath = selected is { IsDirectory: true } ? selected.FullPath : null;
            return new ValidationSelection(currentDirectory, [], SelectionRevision, null, null, folderPath, selectedFolderPath);
        }

        if (_multipleSelection)
        {
            UiFileBrowserSelectionSnapshot? snapshot = CaptureMultipleSelectionSnapshot();
            if (snapshot is null) return null;
            FilePickerDirectoryEntry[] candidates = snapshot.SelectedEntries.Where(entry => !entry.IsDirectory)
                .DistinctBy(entry => entry.FullPath, OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .ToArray();
            if (candidates.Length == 0)
            {
                ShowError("Select one or more files.");
                return null;
            }
            if (candidates.Length > 512)
            {
                ShowError("Select no more than 512 files at once.");
                return null;
            }
            return new ValidationSelection(snapshot.Directory, candidates.Select(entry => entry.Name).ToArray(),
                SelectionRevision, snapshot, candidates.Select(entry => entry.FullPath).ToArray());
        }

        string? directory = DirectoryPath;
        string fileName = FileName;
        if (directory is null || string.IsNullOrEmpty(fileName))
        {
            ShowError(directory is null ? "Choose a folder." : "Enter a file name.");
            return null;
        }
        return new ValidationSelection(directory, [fileName], SelectionRevision, null, null);
    }

    internal bool IsCurrentValidationSelection(ValidationSelection selection)
    {
        if (selection.FolderPath is { } folderPath)
        {
            if (_child is not { } currentChild || !_request.IsCurrent(this, currentChild) ||
                SelectionRevision != selection.Revision ||
                !string.Equals(DirectoryPath, selection.Directory, StringComparison.Ordinal) ||
                _browser.NavigationPending)
                return false;

            if (selection.SelectedFolderPath is { } selectedFolderPath)
                return _browser.SelectedEntry is { IsDirectory: true } selected &&
                    string.Equals(selected.FullPath, selectedFolderPath, StringComparison.Ordinal);

            return _browser.SelectedEntry is null &&
                string.Equals(folderPath, selection.Directory, StringComparison.Ordinal);
        }

        if (selection.MultipleSnapshot is { } snapshot) return IsCurrentMultipleSelectionSnapshot(snapshot);
        return _child is { } child && _request.IsCurrent(this, child) && SelectionRevision == selection.Revision &&
            string.Equals(DirectoryPath, selection.Directory, StringComparison.Ordinal) &&
            string.Equals(FileName, selection.FileNames[0], StringComparison.Ordinal);
    }
    internal TextBox FileNameControl => _fileName;
    internal TextBox LocationControl => _browser.Location;
    internal IEnumerable<Button> EnumerateTestingActionButtons()
    {
        foreach (Button button in _browser.EnumerateTestingActionButtons()) yield return button;
        if (_acceptButton.Parent is UiElement actionRow)
        {
            foreach (Button button in actionRow.Children.OfType<Button>()) yield return button;
        }
        if (_newFolderRow.Parent is not null)
        {
            foreach (Button button in _newFolderRow.Children.OfType<Button>()) yield return button;
        }
        foreach (Button button in _places.Element.Children.OfType<Button>()) yield return button;
    }
    internal TestingFileRowLookup ResolveTestingFileRow(string exactLabel, Func<Button, bool> isVisible) =>
        _browser.ResolveTestingFileRow(exactLabel, isVisible);

    internal void Attach(UiWindow child, IUiNativeFileIconSource? iconSource, UiPostHandle ownerPosts)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (_disposed) throw new ObjectDisposedException(nameof(UiFilePickerBrowser));
        if (_child is not null) throw new InvalidOperationException("The browser is already attached to a window.");
        _child = child;
        _ownerPosts = ownerPosts;
        child.AttachFilePickerBrowser(this);
        if (iconSource is not null)
        {
            _iconSession = iconSource.CreateFileIconSession();
            _iconPosts = child.Posts;
            Volatile.Write(ref _iconCallbacksEnabled, 1);
        }
        child.Closing += OnChildClosing;
        child.Closed += OnChildClosed;
        _compositionEnterHandler = () => OnEnter(child);
        _browser.BindCompositionEnterHandler(_compositionEnterHandler);
        string initial = _startDirectory ?? _rememberedStartDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool initialPathIsValid = !string.IsNullOrWhiteSpace(initial);
        _browser.Attach(child, initial, initialPathIsValid);
        UpdateNewFolderAvailability();
        _placesResolutionCancellation = new CancellationTokenSource();
        _ = ResolvePlacesAsync(child, child.Posts, _placesResolutionCancellation.Token);
        if (!initialPathIsValid) return;
        if (!string.IsNullOrEmpty(_suggestedFileName)) SetFileName(_suggestedFileName, fromSelection: false);
        Control initialFocus = _mode == UiFilePickerMode.OpenFolder ? _browser.Location : _fileName;
        if (_mode == UiFilePickerMode.OpenFolder)
        {
            child.ArmAuthoredAutofocus(initialFocus, initialFocus.AttachmentVersion);
            return;
        }

        if (child.TryFocus(initialFocus) && _mode == UiFilePickerMode.SaveAs && !_initialSuggestionSelectionDone)
        {
            _initialSuggestionSelectionDone = true;
            int stemLength = SuggestedStemLength(_fileName.Text);
            if (stemLength > 0) _fileName.Select(0, stemLength);
        }
    }

    private async Task ResolvePlacesAsync(UiWindow child, UiPostHandle posts, CancellationToken cancellationToken)
    {
        IReadOnlyList<FilePickerPlace> places;
        try
        {
            places = await Task.Run(() => UiFilePickerPlaces.Resolve(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        posts.TryPost(() =>
        {
            if (IsCurrentFor(child)) _places.SetPlaces(places);
        });
    }

    private void OnLocationPublished(string? path, bool userInitiated, bool historyTraversal)
    {
        _acceptButton.IsEnabled = path is not null;
        if ((userInitiated || historyTraversal) && path is not null) LastEligibleUserNavigation = path;
        if (historyTraversal && _pendingHistoryCursor is int target && target >= 0 && target < _history.Count &&
            SameLocation(_history[target], path))
        {
            _historyCursor = target;
            _pendingHistoryCursor = null;
        }
        else if (_history.Count == 0)
        {
            _history.Add(path);
            _historyCursor = 0;
        }
        else if (userInitiated && !SameLocation(_history[_historyCursor], path))
        {
            if (_historyCursor + 1 < _history.Count)
                _history.RemoveRange(_historyCursor + 1, _history.Count - _historyCursor - 1);
            _history.Add(path);
            _historyCursor = _history.Count - 1;
            if (_history.Count > HistoryLimit)
            {
                _history.RemoveAt(0);
                _historyCursor--;
            }
        }
        UpdateHistoryAvailability();
    }

    private static bool SameLocation(string? left, string? right) => left is null || right is null
        ? left is null && right is null
        : string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private void NavigateBack()
    {
        if (_historyCursor <= 0 || _browser.NavigationPending) return;
        int target = _historyCursor - 1;
        _pendingHistoryCursor = target;
        _browser.NavigateHistory(_history[target]);
    }

    private void NavigateForward()
    {
        if (_historyCursor < 0 || _historyCursor + 1 >= _history.Count || _browser.NavigationPending) return;
        int target = _historyCursor + 1;
        _pendingHistoryCursor = target;
        _browser.NavigateHistory(_history[target]);
    }

    internal bool DispatchHistoryShortcut(bool backward, UiKeyModifiers modifiers, bool repeat)
    {
        if (repeat || modifiers != UiKeyModifiers.Alt || _child is not { } child || !IsCurrentFor(child)) return false;
        bool wasPending = _browser.NavigationPending;
        if (backward) NavigateBack();
        else NavigateForward();
        return !wasPending && _browser.NavigationPending;
    }

    internal bool DispatchEditShortcut(char letter, UiKeyModifiers modifiers, bool repeat)
    {
        char key = char.ToUpperInvariant(letter);
        if (!(key == 'L' && modifiers == UiKeyModifiers.Control || key == 'D' && modifiers == UiKeyModifiers.Alt) ||
            _child is not { } child || !IsCurrentFor(child)) return false;
        if (repeat) return true;
        return FocusLocation(child);
    }

    private void UpdateHistoryAvailability() => _browser.SetHistoryAvailability(_historyCursor > 0,
        _historyCursor >= 0 && _historyCursor + 1 < _history.Count);

    private void OnNavigationFailed()
    {
        _pendingHistoryCursor = null;
        UpdateHistoryAvailability();
    }

    private void OnInitialNavigationFailed(string path)
    {
        if (_startDirectory is null && _rememberedStartDirectory is not null &&
            string.Equals(path, _rememberedStartDirectory, StringComparison.Ordinal))
            _onRememberedStartFailed?.Invoke(path);
    }

    internal void ShowError(string message, bool refresh = false)
    {
        if (_disposed || _browsingStopped) return;
        ArgumentNullException.ThrowIfNull(message);
        _browser.ShowError(message, refresh, message);
    }

    internal void Refresh() => _browser.Refresh();

    private void OnChildClosing(object? sender, EventArgs args)
    {
        _browser.ClearPendingActivation();
        StopBrowsing();
    }

    private void OnChildClosed(object? sender, EventArgs args)
    {
        _browser.ClearPendingActivation();
        _childRetired = true;
    }

    internal void StopBrowsing()
    {
        if (_browsingStopped) return;
        ClearDroppedFolderCreation();
        _browsingStopped = true;
        unchecked { _folderCreationGeneration++; }
        RetireFolderCreationCancellation();
        _placesResolutionCancellation?.Cancel();
        _placesResolutionCancellation?.Dispose();
        _placesResolutionCancellation = null;
        if (_child is { } child) child.DetachFilePickerBrowser(this);
        if (_compositionEnterHandler is { } enterHandler)
        {
            _browser.ClearCompositionEnterHandler(enterHandler);
            _compositionEnterHandler = null;
        }
        Interlocked.Exchange(ref _iconCallbacksEnabled, 0);
        _browser.StopBrowsing();
        _iconSession?.Dispose();
        _iconSession = null;
        _fileIconIdentities.Clear();
        _fileIconResults.Clear();
        _folderIcon = null;
    }

    public void Dispose()
    {
        StopBrowsing();
        if (_child is not null && !_childRetired) return;
        if (_child is not null)
        {
            _child.Closing -= OnChildClosing;
            _child.Closed -= OnChildClosed;
        }
        _disposed = true;
        _browser.DisposeBrowser();
        if (_child is null || _childRetired)
        {
            _child = null;
            if (!_root.IsDisposed) _root.Dispose();
        }
    }

    private void RefreshRowIcons()
    {
        if (_iconSession is null || _browsingStopped) return;
        bool folderRequested = false;
        HashSet<string> requestedFiles = new(StringComparer.OrdinalIgnoreCase);
        _browser.RefreshIcons(
            () =>
            {
                if (_folderIconReady) return _folderIcon;
                folderRequested = true;
                return null;
            },
            extension =>
            {
                string key = extension;
                if (_fileIconResults.TryGetValue(key, out DecodedRasterImage? cached)) return cached;
                if (!_fileIconIdentities.Contains(key) && _fileIconIdentities.Count + requestedFiles.Count < 64)
                    requestedFiles.Add(key);
                return null;
            });

        if (_browsingStopped || _iconSession is not { } session || _child is not { State: UiWindowState.Open } child ||
            !IsCurrentFor(child) || _iconPosts is not { } posts || Volatile.Read(ref _iconCallbacksEnabled) == 0) return;
        if (folderRequested && !_folderIconReady && !_folderIconRequested)
        {
            _folderIconRequested = true;
            session.RequestFolderIcon(image => PostIconResult(posts, child, session, null, image));
        }
        foreach (string extension in requestedFiles)
        {
            if (!_fileIconIdentities.Add(extension)) continue;
            session.RequestFileIcon(extension, image => PostIconResult(posts, child, session, extension, image));
        }
    }

    private void PostIconResult(UiPostHandle posts, UiWindow child, IUiNativeFileIconSession session, string? extension,
        DecodedRasterImage? image)
    {
        if (Volatile.Read(ref _iconCallbacksEnabled) == 0) return;
        posts.TryPost(() =>
        {
            if (_disposed || _browsingStopped || !ReferenceEquals(_child, child) || !ReferenceEquals(_iconSession, session)) return;
            if (extension is null)
            {
                _folderIcon = image;
                _folderIconReady = true;
                if (_browser.NavigationPending == false && image is not null)
                    _browser.ApplyFolderIcon(image);
            }
            else
            {
                _fileIconResults[extension] = image;
                if (!_browser.NavigationPending && image is not null)
                    _browser.ApplyFileIcon(extension, image);
            }
        });
    }

    private void OnBrowserSelectionChanged(FilePickerDirectoryEntry? entry)
    {
        if (entry is null || entry.IsDirectory)
        {
            if (_fileNameCameFromSelection)
            {
                _selectedFileName = null;
                _fileNameCameFromSelection = false;
                SetFileName(string.Empty, fromSelection: false);
            }
            return;
        }
        _selectedFileName = entry.Name;
        SetFileName(UiFileBrowser.SafeDisplayText(entry.Name), fromSelection: true);
    }

    private bool OnBrowserFileActivated(FilePickerDirectoryEntry entry, Func<bool> hasCurrentActivationFocus)
    {
        if (_mode == UiFilePickerMode.SaveAs) return true;
        if (!hasCurrentActivationFocus()) return false;
        AcceptCurrent();
        return true;
    }

    private void OnBrowserFileActivating(FilePickerDirectoryEntry entry)
    {
        _selectedFileName = entry.Name;
        SetFileName(UiFileBrowser.SafeDisplayText(entry.Name), fromSelection: true);
    }

    private void OnFileNameChanged(object? sender, EventArgs args)
    {
        if (_settingFileName) return;
        _browser.ClearPendingActivation();
        _selectedFileName = null;
        _retainedRawFileName = null;
        _fileNameCameFromSelection = false;
        AdvanceSelectionRevision();
    }

    private void OnFilterChanged()
    {
        int index = _filter.SelectedIndex;
        IReadOnlyList<string> extensions = index >= 0 && index < _filters.Count
            ? _filters[index].Extensions : Array.Empty<string>();
        _browser.SetFilterExtensions(extensions);
    }

    private void SetFileName(string value, bool fromSelection)
    {
        _retainedRawFileName = null;
        if (!fromSelection) _selectedFileName = null;
        _settingFileName = true;
        try { _fileName.Text = value; }
        finally { _settingFileName = false; }
        _fileNameCameFromSelection = fromSelection;
    }

    private void AcceptCurrent()
    {
        ClearDroppedFolderCreation();
        if (_disposed || _browsingStopped || _newFolderRowVisible || _folderCreationPending ||
            _browser.NavigationPending || _browser.DirectoryPath is null) return;
        if (!string.Equals(_browser.Location.Text, UiFileBrowser.SafeDisplayText(_browser.DirectoryPath), StringComparison.Ordinal))
        {
            _status.Text = "Choose Go to use that location, or Reset path to return to this folder.";
            return;
        }
        try { _request.Accept(this); }
        catch (Exception error) { _status.Text = error.Message; }
    }

    private bool OnEnter(UiWindow child)
    {
        _browser.ClearPendingActivation();
        if (_disposed || _browsingStopped || child.IsPickerActivationBlocked) return false;
        var focus = child.CapturePickerInputFocus();
        if (focus.Control is TextBox textBox && textBox.IsAttached && textBox.AttachmentVersion == focus.AttachmentVersion &&
            child.IsPickerFocusCurrent(textBox, focus.AttachmentVersion, focus.FocusRevision) &&
            ReferenceEquals(textBox, _fileName))
        {
            AcceptCurrent();
            return true;
        }
        if (focus.Control is TextBox folderBox && folderBox.IsAttached && folderBox.AttachmentVersion == focus.AttachmentVersion &&
            child.IsPickerFocusCurrent(folderBox, focus.AttachmentVersion, focus.FocusRevision) &&
            ReferenceEquals(folderBox, _newFolderName))
        {
            BeginCreateFolder();
            return true;
        }
        return _browser.HandleEnter(child);
    }

    private bool HandleOwnedEnter(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super)
    {
        if (key != EditorKey.Enter || repeat || shift || control || alt || super ||
            !ReferenceEquals(focusedPart, _fileName) && !ReferenceEquals(focusedPart, _newFolderName) ||
            _child is not { } child || !IsCurrentFor(child) || child.IsPickerActivationBlocked || child.HasEnterShortcutReleaseDebt) return false;
        var focus = child.CapturePickerInputFocus();
        if (!ReferenceEquals(focus.Control, focusedPart) || focusedPart.IsDisposed || !focusedPart.IsAttached ||
            focus.AttachmentVersion != focusedPart.AttachmentVersion ||
            !child.IsPickerFocusCurrent(focusedPart, focus.AttachmentVersion, focus.FocusRevision)) return false;
        using var operation = child.EnterNativeOperation();
        return OnEnter(child);
    }

    private sealed class PickerInputOwner(UiFilePickerBrowser browser) : UiElement
    {
        internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
            bool shift, bool control, bool alt, bool super, bool shortcut) =>
            browser.HandleOwnedEnter(root, focusedPart, key, repeat, shift, control, alt, super);
    }

    private bool FocusLocation(UiWindow child)
    {
        TextBox location = _browser.Location;
        if (!IsCurrentFor(child) || child.IsPickerActivationBlocked || !location.IsAttached || !child.TryFocus(location))
            return false;
        var focus = child.CapturePickerInputFocus();
        if (!ReferenceEquals(focus.Control, location) || focus.AttachmentVersion != location.AttachmentVersion ||
            !child.IsPickerFocusCurrent(location, focus.AttachmentVersion, focus.FocusRevision)) return false;
        location.Select(0, location.Text.Length);
        return true;
    }

    private static int SuggestedStemLength(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return 0;
        if (fileName[0] == '.') return fileName.Length;
        string extension = Path.GetExtension(fileName);
        int stemLength = fileName.Length - extension.Length;
        if (extension.Length == 0 || stemLength <= 0) return fileName.Length;
        int alignedLength = TextBoundary.SnapBoundary(fileName, stemLength);
        return alignedLength > 0 && alignedLength < fileName.Length ? alignedLength : fileName.Length;
    }

    private void ShowNewFolderRow()
    {
        ClearDroppedFolderCreation();
        if (_mode != UiFilePickerMode.SaveAs || _disposed || _browsingStopped || _folderCreationPending ||
            _browser.NavigationPending || string.IsNullOrWhiteSpace(_browser.DirectoryPath)) return;
        UiWindow? child = _child;
        AdvanceSelectionRevision();
        if (child is null || !IsCurrentFor(child)) return;
        _newFolderRowVisible = true;
        _newFolderRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        UpdateNewFolderAvailability();
        _newFolderName.Text = string.Empty;
        _status.Text = "Enter a folder name.";
        _ = child.TryFocus(_newFolderName);
    }

    private void HideNewFolderRow()
    {
        ClearDroppedFolderCreation();
        if (_folderCreationPending) return;
        _newFolderRowVisible = false;
        _newFolderRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        UpdateNewFolderAvailability();
        if (_child is { } child) _ = child.TryFocus(_fileName);
    }

    private void BeginCreateFolder()
    {
        ClearDroppedFolderCreation();
        UiWindow? child = _child;
        string? directory = _browser.DirectoryPath;
        if (_mode != UiFilePickerMode.SaveAs || _disposed || _browsingStopped || _folderCreationPending ||
            child is null || child.State != UiWindowState.Open || _browser.NavigationPending || string.IsNullOrWhiteSpace(directory))
            return;
        if (!_request.IsCurrent(this, child) || _request.ValidationPending) return;
        if (!string.Equals(_browser.Location.Text, UiFileBrowser.SafeDisplayText(directory), StringComparison.Ordinal))
        {
            _status.Text = "Choose Go to use that location, or Reset path to return to this folder.";
            return;
        }

        string name = _newFolderName.Text;
        if (string.IsNullOrWhiteSpace(name))
        {
            _status.Text = "Enter a folder name.";
            _ = child.TryFocus(_newFolderName);
            return;
        }
        string? nameError = FilePickerSelection.ValidateLeaf(name, rejectWindowsSeparator: true);
        if (nameError is not null)
        {
            _status.Text = nameError;
            _ = child.TryFocus(_newFolderName);
            return;
        }

        string fullPath;
        try { fullPath = Path.GetFullPath(Path.Combine(directory, name)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _status.Text = error.Message;
            _ = child.TryFocus(_newFolderName);
            return;
        }

        long revision = _selectionRevision;
        long generation = unchecked(++_folderCreationGeneration);
        var cancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = cancellation.Token;
        _folderCreationCancellation = cancellation;
        _folderCreationPending = true;
        _createFolderButton.IsEnabled = false;
        _acceptButton.IsEnabled = false;
        _newFolderButton.IsEnabled = false;
        _cancelFolderButton.IsEnabled = false;
        UpdateNewFolderAvailability();
        _ = CreateFolderAsync(child.Posts, _ownerPosts!, child, directory, fullPath, revision, generation,
            cancellationToken, cancellation);
    }

    private async Task CreateFolderAsync(UiPostHandle childPosts, UiPostHandle ownerPosts, UiWindow child,
        string directory, string fullPath, long revision, long generation, CancellationToken cancellationToken,
        CancellationTokenSource cancellation)
    {
        FilePickerDirectoryCreateResult? result = null;
        try
        {
            result = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return FilePickerDirectoryCreation.Create(fullPath);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { result = new(false, error.HResult, error.Message); }

        void Deliver()
        {
            if (generation != _folderCreationGeneration || !_folderCreationPending || _disposed || _browsingStopped ||
                !ReferenceEquals(_child, child) || !IsCurrentFor(child))
            {
                ReleaseFolderCreationCancellation(cancellation, cancel: true);
                return;
            }
            _folderCreationPending = false;
            ReleaseFolderCreationCancellation(cancellation);
            _createFolderButton.IsEnabled = true;
            _acceptButton.IsEnabled = true;
            _cancelFolderButton.IsEnabled = true;
            UpdateNewFolderAvailability();
            if (revision != _selectionRevision || _browser.NavigationPending ||
                !string.Equals(_browser.DirectoryPath, directory, StringComparison.Ordinal)) return;

            if (result is null) return;
            if (!result.Value.Created)
            {
                _status.Text = result.Value.ErrorDetail is null
                    ? $"The folder could not be created (error {result.Value.ErrorCode}): {result.Value.ErrorMessage}"
                    : $"The folder could not be created: {result.Value.ErrorMessage}";
                _ = child.TryFocus(_newFolderName);
                return;
            }

            string savedFileName = FileName;
            string displayedFileName = _fileName.Text;
            _newFolderRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _newFolderRowVisible = false;
            if (!_browser.NavigateUserInitiated(fullPath))
            {
                _status.Text = "The folder was created, but the browser could not open it.";
                _ = child.TryFocus(_fileName);
            }
            else
            {
                SetFileName(displayedFileName, fromSelection: false);
                _retainedRawFileName = savedFileName;
                _ = child.TryFocus(_fileName);
            }
        }

        if (!childPosts.TryPost(Deliver) && !ownerPosts.TryPost(Deliver))
        {
            Volatile.Write(ref _droppedFolderCreationGeneration, generation);
        }
    }

    private void UpdateNewFolderAvailability()
    {
        if (_mode != UiFilePickerMode.SaveAs || _disposed || _browsingStopped) return;
        bool current = _child is { State: UiWindowState.Open } child && _request.IsCurrent(this, child);
        _newFolderButton.IsEnabled = current && !_folderCreationPending && !_browser.NavigationPending &&
            !_newFolderRowVisible && !string.IsNullOrWhiteSpace(_browser.DirectoryPath);
    }

    private void AdvanceSelectionRevision()
    {
        ClearDroppedFolderCreation();
        unchecked { _selectionRevision++; }
        _folderCreationCancellation?.Cancel();
        _request.SelectionChanged(this);
    }

    private void ClearDroppedFolderCreation()
    {
        long generation = Interlocked.Exchange(ref _droppedFolderCreationGeneration, 0);
        if (generation == 0 || generation != _folderCreationGeneration || !_folderCreationPending) return;
        _folderCreationPending = false;
        CancellationTokenSource? cancellation = _folderCreationCancellation;
        if (cancellation is not null) ReleaseFolderCreationCancellation(cancellation, cancel: true);
        if (_disposed || _browsingStopped) return;
        _createFolderButton.IsEnabled = true;
        _acceptButton.IsEnabled = true;
        _cancelFolderButton.IsEnabled = true;
        UpdateNewFolderAvailability();
    }

    private void ReleaseFolderCreationCancellation(CancellationTokenSource cancellation, bool cancel = false)
    {
        if (!ReferenceEquals(_folderCreationCancellation, cancellation)) return;
        _folderCreationCancellation = null;
        if (cancel) cancellation.Cancel();
        cancellation.Dispose();
    }

    private void RetireFolderCreationCancellation()
    {
        CancellationTokenSource? cancellation = _folderCreationCancellation;
        if (cancellation is not null) ReleaseFolderCreationCancellation(cancellation, cancel: true);
    }

    private static UiElement Row(params IStyleDeclaration[] additionalDefaults)
    {
        var row = new UiElement { Tag = "div" };
        row.AddClass("gubb-file-picker-row");
        row.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerRowDisplay, FrameworkStyleDefaults.FilePickerRowDirection,
                FrameworkStyleDefaults.FilePickerRowFlexShrink, FrameworkStyleDefaults.FilePickerRowGap,
                FrameworkStyleDefaults.FilePickerRowAlignItems, .. additionalDefaults], discoverLayoutProperties: true);
        return row;
    }
}
