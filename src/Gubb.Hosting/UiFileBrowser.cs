using System.Diagnostics;
using System.Text;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

/// <summary>A Gubb-drawn directory browser that can be inserted into a window's UI tree.</summary>
public sealed class UiFileBrowser : UiElement
{
    private const int DirectoryEntryLimit = 512;
    private readonly TextBox _location;
    private readonly ListBox _entries;
    private readonly Button _up;
    private readonly Button _go;
    private readonly Button _resetPath;
    private readonly Button _drives;
    private readonly Button _back;
    private readonly Button _forward;
    private readonly Button _openFolder;
    private readonly string? _initialDirectory;
    private readonly bool _automaticMount;
    private Button[] _testingButtons = [];
    private IReadOnlyList<string> _selectedExtensions = Array.Empty<string>();
    private string _selectedNameQuery = string.Empty;
    private readonly Dictionary<ListItem, FilePickerDirectoryEntry> _entryByRow = new(ReferenceEqualityComparer.Instance);
    private readonly List<FilePickerDirectoryEntry> _visibleEntries = [];
    private UiWindow? _child;
    private CancellationTokenSource? _navigationCancellation;
    private CancellationTokenSource? _criteriaRefreshCancellation;
    private NavigationIntent? _criteriaRefreshIntent;
    private long _navigationGeneration;
    private string? _currentDirectory;
    private string? _requestedDirectory;
    private NavigationIntent? _requestedNavigationIntent;
    private string? _pendingDirectory;
    private UiFileBrowserEntry? _selectedEntry;
    private string? _statusAfterRefresh;
    private bool _settingLocation;
    private bool _disposed;
    private bool _browsingStopped;
    private bool _embeddedMount;
    private long _mountGeneration;
    private long _testingListingRevision;
    private bool _suppressSelection;
    private bool _isDrivesLocation;
    private bool _canHistoryBack;
    private bool _canHistoryForward;
    private long _selectionRevision;
    private PickerClickCandidate? _clickCandidate;
    private EventHandler<UiFileBrowserSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<UiFileBrowserEntryEventArgs>? _fileActivated;

    private sealed record PickerClickCandidate(ListItem Item, Button Row, long RowAttachment,
        long ListRevision, long SelectionRevision, long FocusRevision, double X, double Y, long Ticks);
    private sealed record NavigationIntent(string Path, bool Initial, bool PreserveStatus,
        bool UserInitiated, bool HistoryTraversal, bool DriveAttempt);
    private readonly record struct PublicEventIdentity(long Mount, long Navigation, long Selection,
        long Listing, long ListRevision, ListItem? SelectedItem, UiFileBrowserEntry? SelectedEntry);

    internal event Action? SelectionRevisionChanged;
    internal event Action<string?, bool, bool>? LocationPublished;
    internal event Action? NavigationFailed;
    internal event Action? HistoryBackRequested;
    internal event Action? HistoryForwardRequested;
    internal event Action<string>? InitialNavigationFailed;
    internal event Action? RowsChanged;
    internal event Action<FilePickerDirectoryEntry?>? SelectionChangedInternal;
    internal event Action<FilePickerDirectoryEntry>? FileActivating;
    internal event Func<FilePickerDirectoryEntry, Func<bool>, bool>? FileActivationRequested;
    internal event Action<string>? StatusChanged;

    /// <summary>Creates a browser starting at the given absolute directory, or the user profile when omitted.</summary>
    public UiFileBrowser(string? initialDirectory = null) : this(NormaliseInitialDirectory(initialDirectory), automaticMount: true) { }

    internal static UiFileBrowser CreateOwnedBrowser() => new(null, automaticMount: false);

    private UiFileBrowser(string? initialDirectory, bool automaticMount)
    {
        _initialDirectory = initialDirectory;
        _automaticMount = automaticMount;
        AddClass("gubb-file-browser");

        var locationRow = Row();
        locationRow.Add(new Label { Text = "Location" });
        _back = new Button("Back") { IsEnabled = false };
        _forward = new Button("Forward") { IsEnabled = false };
        _back.LocalStyle.Set(LayoutProperties.Display, automaticMount ? LayoutDisplay.None : LayoutDisplay.Block);
        _forward.LocalStyle.Set(LayoutProperties.Display, automaticMount ? LayoutDisplay.None : LayoutDisplay.Block);
        _back.Click += (_, _) => HistoryBackRequested?.Invoke();
        _forward.Click += (_, _) => HistoryForwardRequested?.Invoke();
        _drives = new Button("Drives");
        _drives.LocalStyle.Set(LayoutProperties.Display, automaticMount || !OperatingSystem.IsWindows() ? LayoutDisplay.None : LayoutDisplay.Block);
        _drives.Click += (_, _) => NavigateDrives(userInitiated: true);
        var navigationRow = Row();
        navigationRow.Add(_back);
        navigationRow.Add(_forward);
        navigationRow.Add(_drives);
        _location = new TextBox { Placeholder = "Enter a full folder path" };
        _location.AddClass("gubb-file-browser-location");
        _location.TextChanged += OnLocationChanged;
        _up = new Button("Up");
        _up.Click += (_, _) => NavigateUp();
        _go = new Button("Go");
        _go.Click += (_, _) => GoToLocation();
        _resetPath = new Button("Reset path");
        _resetPath.Click += (_, _) => ResetPath();
        locationRow.Add(_location);
        locationRow.Add(_up);
        locationRow.Add(_go);
        locationRow.Add(_resetPath);

        _entries = new ListBox { SelectionMode = ListBoxSelectionMode.Single };
        _entries.UseFlexAssignedViewportHeight = true;
        _entries.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _entries.SelectionChanged += OnSelectionChanged;
        _entries.CompletedPointerClick = OnCompletedRowClick;
        var entriesBand = new FileBrowserEntriesBand(_entries);

        var folderRow = Row();
        folderRow.Add(new Label { Text = "Folder contents" });
        _openFolder = new Button("Open Folder") { IsEnabled = false };
        _openFolder.Click += (_, _) => OpenSelectedFolder();
        folderRow.Add(_openFolder);
        _testingButtons = [_back, _forward, _drives, _up, _go, _resetPath, _openFolder];

        Add(locationRow);
        if (!automaticMount) Add(navigationRow);
        Add(folderRow);
        if (_automaticMount)
        {
            var status = new Label { Text = "Choose a folder." };
            status.AddClass("gubb-file-browser-status");
            Add(status);
            StatusChanged += message => status.Text = message;
        }
        Add(entriesBand);
    }

    internal TextBox Location => _location;
    /// <summary>Gets the last directory successfully opened by this browser.</summary>
    public string? CurrentDirectory { get { VerifyOwnerThread(); return _currentDirectory; } }
    /// <summary>Gets the currently selected directory entry, if any.</summary>
    public UiFileBrowserEntry? SelectedEntry { get { VerifyOwnerThread(); return _selectedEntry; } }
    internal bool NavigationPending => _navigationCancellation is not null || _criteriaRefreshCancellation is not null;
    internal IEnumerable<(ListItem Row, FilePickerDirectoryEntry Entry)> CurrentRows =>
        _entryByRow.Select(pair => (pair.Key, pair.Value));
    internal IReadOnlyList<Button> TestingButtons => _testingButtons;
    internal bool HasFolderRows => _entryByRow.Values.Any(entry => entry.IsDirectory);

    /// <summary>Raised when the selected entry changes.</summary>
    public event EventHandler<UiFileBrowserSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }
    /// <summary>Raised when a file entry is activated.</summary>
    public event EventHandler<UiFileBrowserEntryEventArgs>? FileActivated
    {
        add { VerifyOwnerThread(); _fileActivated += value; }
        remove { VerifyOwnerThread(); _fileActivated -= value; }
    }

    /// <summary>Starts an absolute directory navigation.</summary>
    public void Navigate(string absolutePath)
    {
        VerifyOwnerThread();
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        if (!Path.IsPathFullyQualified(absolutePath))
            throw new ArgumentException("The directory path must be absolute.", nameof(absolutePath));
        string path = Path.GetFullPath(absolutePath);
        if (_child is null || _browsingStopped)
        {
            _pendingDirectory = path;
            SetLocation(DisplayText(path));
            return;
        }
        Navigate(path, initial: false);
    }

    /// <summary>Refreshes the current directory listing.</summary>
    public void Refresh()
    {
        VerifyOwnerThread();
        string path = _automaticMount
            ? _pendingDirectory ?? _currentDirectory ?? _initialDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : _currentDirectory ?? _location.Text;
        if (string.IsNullOrWhiteSpace(path)) return;
        if (_automaticMount && (_child is null || _browsingStopped))
        {
            _pendingDirectory = Path.GetFullPath(path);
            SetLocation(DisplayText(_pendingDirectory));
            return;
        }
        Navigate(path, initial: false);
    }

    internal string? DirectoryPath => _currentDirectory;
    internal bool NavigateUserInitiated(string absolutePath)
    {
        VerifyOwnerThread();
        if (_disposed || _browsingStopped || _child is null || _navigationCancellation is not null ||
            string.IsNullOrWhiteSpace(_currentDirectory) || string.IsNullOrWhiteSpace(absolutePath) ||
            !Path.IsPathFullyQualified(absolutePath)) return false;
        Navigate(Path.GetFullPath(absolutePath), initial: false, userInitiated: true);
        return true;
    }
    internal void SetRowIcon(ListItem row, DecodedRasterImage image, bool folder) =>
        _entries.SetRowDecoration(row, image, folder ? ListBoxRowDecorationKind.Folder : ListBoxRowDecorationKind.File);
    internal bool SetRowIconIfCurrent(ListItem row, DecodedRasterImage image, bool folder)
    {
        if (_disposed || _browsingStopped || !_entryByRow.ContainsKey(row) || !_entries.Owns(row)) return false;
        _entries.SetRowDecoration(row, image, folder ? ListBoxRowDecorationKind.Folder : ListBoxRowDecorationKind.File);
        return true;
    }

    internal void SetFilterExtensions(IReadOnlyList<string> extensions)
    {
        VerifyOwnerThread();
        _selectedExtensions = extensions.ToArray();
        ScheduleCriteriaRefresh();
    }

    internal void SetNameQuery(string query)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(query);
        if (string.Equals(_selectedNameQuery, query, StringComparison.Ordinal)) return;
        _selectedNameQuery = query;
        ScheduleCriteriaRefresh();
    }

    internal void SetHistoryAvailability(bool canBack, bool canForward)
    {
        _canHistoryBack = canBack;
        _canHistoryForward = canForward;
        RefreshHistoryButtons();
    }

    internal void NavigateHistory(string? directory)
    {
        if (directory is null) NavigateDrives(userInitiated: false, historyTraversal: true);
        else Navigate(directory, initial: false, userInitiated: false, historyTraversal: true);
    }

    internal void Attach(UiWindow child, string initial, bool initialPathIsValid)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (_disposed) throw new ObjectDisposedException(nameof(UiFileBrowser));
        if (_child is not null) throw new InvalidOperationException("The browser is already attached to a window.");
        _child = child;
        unchecked { _mountGeneration++; }
        _browsingStopped = false;
        _entries.CompletedPointerClick = OnCompletedRowClick;
        if (!initialPathIsValid)
        {
            StatusChanged?.Invoke("Could not determine a starting folder. Enter a full folder path.");
            return;
        }
        SetLocation(DisplayText(initial));
        Navigate(initial, initial: true);
    }

    internal void StopBrowsing()
    {
        if (_browsingStopped) return;
        _browsingStopped = true;
        unchecked { _mountGeneration++; }
        ClearClickCandidate();
        _entries.CompletedPointerClick = null;
        CancelCriteriaRefresh();
        CancelNavigation();
    }

    internal void DisposeBrowser()
    {
        StopBrowsing();
        _disposed = true;
        _child = null;
    }

    internal override void OnDetaching()
    {
        if (_embeddedMount && _child is { } child) child.RetireEmbeddedFileBrowser(this);
        base.OnDetaching();
    }

    internal override void OnAttached()
    {
        base.OnAttached();
        if (!_automaticMount) return;
        for (UiNode? current = this; current is not null; current = current.Parent)
        {
            if (current is not UiRoot root || !PreviewRootRegistry.TryGet(root, out var registration) ||
                !registration.IsHost || registration.Window is not { } window) continue;
            window.ReserveAutomaticFileBrowser(this);
            return;
        }
    }

    internal void StartEmbeddedMount(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ValidateCanStartEmbeddedMount();
        _child = window;
        _embeddedMount = true;
        _browsingStopped = false;
        _entries.CompletedPointerClick = OnCompletedRowClick;
        unchecked { _mountGeneration++; }
        string initial = _currentDirectory ?? _location.Text;
        if (!string.IsNullOrWhiteSpace(initial) && Path.IsPathFullyQualified(initial))
        {
            SetLocation(DisplayText(initial));
            Navigate(initial, initial: false);
        }
        else StatusChanged?.Invoke("Enter a full folder path.");
    }

    internal void ReserveEmbeddedMount(UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ValidateCanStartEmbeddedMount();
        _child = window;
        _embeddedMount = true;
        _browsingStopped = true;
        _entries.IsEnabled = false;
        unchecked { _mountGeneration++; }
    }

    internal void StartReservedEmbeddedMount(UiWindow window)
    {
        if (!_embeddedMount || !ReferenceEquals(_child, window) || _disposed) return;
        _browsingStopped = false;
        _entries.CompletedPointerClick = OnCompletedRowClick;
        string initial = _pendingDirectory ?? _currentDirectory ?? _initialDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(initial) && Path.IsPathFullyQualified(initial))
        {
            _pendingDirectory = null;
            SetLocation(DisplayText(initial));
            Navigate(initial, initial: true);
        }
        else StatusChanged?.Invoke("Enter a full folder path.");
    }

    internal void ValidateCanStartEmbeddedMount()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiFileBrowser));
        if (_child is not null) throw new InvalidOperationException("The browser is already attached to a window.");
    }

    internal void RetireEmbeddedMount(UiWindow window)
    {
        if (!_embeddedMount || !ReferenceEquals(_child, window)) return;
        _embeddedMount = false;
        _child = null;
        _selectedEntry = null;
        StopBrowsing();
    }

    private void GoToLocation() => Navigate(_location.Text, initial: false, userInitiated: true,
        driveAttempt: _isDrivesLocation && IsWindowsDriveRoot(_location.Text));

    private void ResetPath()
    {
        if (_child is not { } child) return;
        if (_currentDirectory is null)
        {
            if (!_isDrivesLocation) return;
            bool hasPendingDriveRefresh = _criteriaRefreshCancellation is not null || _navigationCancellation is not null;
            if (hasPendingDriveRefresh)
            {
                CancelCriteriaRefresh();
                CancelNavigation();
                NavigateDrives(userInitiated: false);
            }
            else SetLocation("Drives");
            return;
        }
        bool hasPendingRefresh = _criteriaRefreshCancellation is not null || _navigationCancellation is not null;
        if (hasPendingRefresh)
        {
            string current = _currentDirectory;
            CancelCriteriaRefresh();
            CancelNavigation();
            SetLocation(DisplayText(current));
            Navigate(current, initial: false);
            return;
        }
        long mount = _mountGeneration;
        CancelNavigation();
        long generation = _navigationGeneration;
        _entries.IsEnabled = true;
        SetLocation(DisplayText(_currentDirectory));
        AdvanceSelectionRevision();
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
        StatusChanged?.Invoke($"{_visibleEntries.Count} entries in the current folder.");
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
        RowsChanged?.Invoke();
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
        UpdateNavigationControls();
    }

    internal void ShowError(string message, bool refresh = false, string? statusAfterRefresh = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_disposed || _browsingStopped) return;
        if (refresh && _currentDirectory is not null)
        {
            _statusAfterRefresh = statusAfterRefresh ?? message;
            Navigate(_currentDirectory, initial: false, preserveStatus: true);
        }
        else StatusChanged?.Invoke(message);
    }

    internal bool HandleEnter(UiWindow child)
    {
        ClearClickCandidate();
        if (_disposed || _browsingStopped || child.IsPickerActivationBlocked) return false;
        var focus = child.CapturePickerInputFocus();
        if (focus.Control is TextBox textBox && textBox.IsAttached && textBox.AttachmentVersion == focus.AttachmentVersion &&
            ReferenceEquals(textBox, _location))
        {
            GoToLocation();
            return true;
        }
        if (focus.Control is Button row && ListBox.TryGetOwnedButton(row, out ListBox owner, out ListItem? item, out bool empty) &&
            ReferenceEquals(owner, _entries) && !empty && item is not null && row.AttachmentVersion == focus.AttachmentVersion &&
            child.IsPickerFocusCurrent(row, focus.AttachmentVersion, focus.FocusRevision))
            return ActivateRow(item, row);
        return false;
    }

    internal void OnPointerTargetObserved(Control? target, bool unmodified)
    {
        if (_clickCandidate is { } candidate && (!unmodified || !ReferenceEquals(candidate.Row, target))) ClearClickCandidate();
    }

    internal void OnPointerMoved(double x, double y)
    {
        if (_clickCandidate is { } candidate && (!double.IsFinite(x) || !double.IsFinite(y) ||
            Math.Abs(x - candidate.X) > 8 || Math.Abs(y - candidate.Y) > 8)) ClearClickCandidate();
    }

    internal void ClearPendingActivation() => ClearClickCandidate();

    private void Navigate(string path, bool initial, bool preserveStatus = false, bool userInitiated = false,
        bool historyTraversal = false, bool driveAttempt = false)
    {
        if (_disposed || _browsingStopped || _child is not { } child) return;
        CancelCriteriaRefresh();
        long mount = _mountGeneration;
        string? previousDirectory = _currentDirectory;
        ClearClickCandidate();
        CancelNavigation();
        _entries.IsEnabled = true;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            long invalidGeneration = _navigationGeneration;
            _statusAfterRefresh = null;
            UpdateNavigationControls();
            StatusChanged?.Invoke("Enter a full folder path.");
            if (!IsCurrentMount(mount, child) || invalidGeneration != _navigationGeneration) return;
            RowsChanged?.Invoke();
            return;
        }
        if (!preserveStatus) _statusAfterRefresh = null;
        var cancellation = new CancellationTokenSource();
        _navigationCancellation = cancellation;
        long generation = unchecked(++_navigationGeneration);
        string requestedPath = path;
        CancellationToken token = cancellation.Token;
        _requestedDirectory = requestedPath;
        _requestedNavigationIntent = new(requestedPath, initial, preserveStatus, userInitiated, historyTraversal, driveAttempt);
        if (!historyTraversal)
        {
            if (_automaticMount && _entries.SelectedItem is not null) _entries.SelectedItem = null;
            else PublishPublicSelection(null);
        }
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration ||
            !ReferenceEquals(_navigationCancellation, cancellation)) return;
        AdvanceSelectionRevision();
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration ||
            !ReferenceEquals(_navigationCancellation, cancellation)) return;
        _entries.IsEnabled = false;
        UpdateNavigationControls();
        StatusChanged?.Invoke(HasSearchCriteria ? "Searching folder…" : "Reading folder…");
        if (_navigationGeneration != generation || !ReferenceEquals(_navigationCancellation, cancellation) ||
            !IsCurrentMount(mount, child)) return;
        _ = ReadDirectoryAsync(child.Posts, requestedPath, drives: false, driveAttempt, generation, initial, userInitiated, historyTraversal,
            _selectedExtensions.ToArray(), _selectedNameQuery, previousDirectory, cancellation, token);
    }

    private void NavigateDrives(bool userInitiated, bool historyTraversal = false)
    {
        if (_automaticMount || !OperatingSystem.IsWindows() || _disposed || _browsingStopped || _child is not { } child) return;
        CancelCriteriaRefresh();
        long mount = _mountGeneration;
        string? previousDirectory = _currentDirectory;
        ClearClickCandidate();
        CancelNavigation();
        var cancellation = new CancellationTokenSource();
        _navigationCancellation = cancellation;
        long generation = unchecked(++_navigationGeneration);
        _requestedDirectory = null;
        _requestedNavigationIntent = null;
        if (!historyTraversal)
        {
            if (_automaticMount && _entries.SelectedItem is not null) _entries.SelectedItem = null;
            else PublishPublicSelection(null);
        }
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration ||
            !ReferenceEquals(_navigationCancellation, cancellation)) return;
        AdvanceSelectionRevision();
        _entries.IsEnabled = false;
        UpdateNavigationControls();
        StatusChanged?.Invoke("Reading available drives…");
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration ||
            !ReferenceEquals(_navigationCancellation, cancellation)) return;
        _ = ReadDirectoryAsync(child.Posts, null, drives: true, driveAttempt: false, generation, initial: false,
            userInitiated, historyTraversal, Array.Empty<string>(), string.Empty, previousDirectory, cancellation, cancellation.Token);
    }

    private async Task ReadDirectoryAsync(UiPostHandle posts, string? path, bool drives, bool driveAttempt, long generation,
        bool initial, bool userInitiated, bool historyTraversal, IReadOnlyList<string> extensions, string nameQuery,
        string? previousDirectory, CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            FilePickerDirectorySnapshot snapshot = await Task.Run(() => drives
                ? FilePickerDirectory.ReadWindowsDrives(token)
                : FilePickerDirectory.Read(path!, extensions, nameQuery, token), token).ConfigureAwait(false);
            posts.TryPost(() => CompleteNavigation(generation, cancellation, snapshot, null, drives, driveAttempt,
                extensions, nameQuery, initial, historyTraversal, userInitiated, previousDirectory));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            posts.TryPost(() => CompleteNavigation(generation, cancellation, null, error, drives, driveAttempt,
                extensions, nameQuery, initial, historyTraversal, userInitiated, previousDirectory));
        }
    }

    private void CompleteNavigation(long generation, CancellationTokenSource cancellation,
        FilePickerDirectorySnapshot? snapshot, Exception? error, bool drives, bool driveAttempt,
        IReadOnlyList<string> extensions, string nameQuery, bool initial, bool historyTraversal, bool userInitiated,
        string? previousDirectory)
    {
        if (_disposed || _browsingStopped || generation != _navigationGeneration || !ReferenceEquals(_navigationCancellation, cancellation) ||
            _child is null) return;
        UiWindow child = _child;
        long mount = _mountGeneration;
        _navigationCancellation = null;
        cancellation.Dispose();
        _entries.IsEnabled = true;
        if (snapshot is not null)
        {
            _isDrivesLocation = drives;
            _currentDirectory = drives ? null : snapshot.FullPath;
            SetLocation(drives ? "Drives" : DisplayText(snapshot.FullPath));
            bool hasCriteria = !drives && (extensions.Count != 0 || nameQuery.Length != 0);
            string listingStatus = drives
                ? snapshot.Entries.Count == 0 ? "No available drives." : $"{snapshot.Entries.Count} drives."
                : snapshot.IsTruncated
                    ? hasCriteria
                        ? $"Showing the first {DirectoryEntryLimit} matching entries. Refine the search or file type to see more."
                        : $"Showing the first {DirectoryEntryLimit} entries."
                    : snapshot.Entries.Count == 0
                        ? snapshot.HasEntries ? "No matching entries. Refine the search or file type." : "The folder is empty."
                        : $"{snapshot.Entries.Count} entries.";
            StatusChanged?.Invoke(_statusAfterRefresh ?? listingStatus);
            if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
            _statusAfterRefresh = null;
            _visibleEntries.Clear();
            _visibleEntries.AddRange(snapshot.Entries);
            RefreshRows();
            if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
            UpdateNavigationControls();
            if ((historyTraversal || userInitiated || initial || previousDirectory is null) &&
                (drives ? previousDirectory is not null || initial : !IsSameDirectory(previousDirectory, snapshot.FullPath)) &&
                IsCurrentMount(mount, child) && generation == _navigationGeneration &&
                (drives ? _currentDirectory is null : string.Equals(_currentDirectory, snapshot.FullPath, StringComparison.Ordinal)))
                LocationPublished?.Invoke(drives ? null : snapshot.FullPath, userInitiated, historyTraversal);
            return;
        }

        string message = error?.Message ?? "The folder could not be read.";
        if (initial)
        {
            if (_requestedDirectory is { } failedDirectory)
                InitialNavigationFailed?.Invoke(failedDirectory);
            if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home) && !string.Equals(home, _requestedDirectory, StringComparison.Ordinal))
            {
                StatusChanged?.Invoke($"Could not open the starting folder: {message} Trying your home folder.");
                if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
                Navigate(home, initial: false);
                return;
            }
        }
        if (driveAttempt)
        {
            _isDrivesLocation = true;
            _currentDirectory = null;
            SetLocation("Drives");
            StatusChanged?.Invoke($"Drive unavailable: {message}");
        }
        else if (drives)
        {
            StatusChanged?.Invoke($"Could not list available drives: {message}");
        }
        else if (_currentDirectory is not null && string.Equals(_currentDirectory, _requestedDirectory, StringComparison.Ordinal))
        {
            ClearRows(clearSelectionName: true);
            if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
            _visibleEntries.Clear();
            AdvanceSelectionRevision();
            if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
            StatusChanged?.Invoke(_statusAfterRefresh is { } priorError
                ? $"{priorError} Folder unavailable: {message}. Use Up or enter another folder."
                : $"Folder unavailable: {message}. Use Up or enter another folder.");
        }
        else StatusChanged?.Invoke(_statusAfterRefresh is { } priorError
            ? $"{priorError} Folder refresh failed: {message}"
            : $"Could not open folder: {message}");
        _statusAfterRefresh = null;
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
        RowsChanged?.Invoke();
        if (!IsCurrentMount(mount, child) || generation != _navigationGeneration) return;
        UpdateNavigationControls();
        NavigationFailed?.Invoke();
    }

    private static bool IsSameDirectory(string? left, string right) => left is not null &&
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private bool IsCurrentMount(long generation, UiWindow child) => !_disposed && !_browsingStopped &&
        generation == _mountGeneration && ReferenceEquals(_child, child);

    private void NavigateUp()
    {
        if (_isDrivesLocation) return;
        string? current = _currentDirectory;
        if (string.IsNullOrEmpty(current)) return;
        if (!_automaticMount && IsWindowsDriveRoot(current))
        {
            NavigateDrives(userInitiated: true);
            return;
        }
        string? parent;
        try { parent = Directory.GetParent(current)?.FullName; }
        catch { parent = null; }
        if (!string.IsNullOrEmpty(parent)) Navigate(parent, initial: false, userInitiated: true);
    }

    private void RefreshRows()
    {
        long mount = _mountGeneration;
        UiWindow? child = _child;
        long generation = _navigationGeneration;
        ClearClickCandidate();
        unchecked { _testingListingRevision++; }
        long listing = _testingListingRevision;
        bool IsCurrent() => !_disposed && !_browsingStopped && mount == _mountGeneration &&
            (child is null ? _child is null : ReferenceEquals(_child, child)) &&
            generation == _navigationGeneration && listing == _testingListingRevision && !_entries.IsDisposed;
        if (!IsCurrent()) return;

        FilePickerDirectoryEntry[] entries = _visibleEntries.ToArray();
        var rows = new List<ListItem>(entries.Length);
        var nextEntryByRow = new Dictionary<ListItem, FilePickerDirectoryEntry>(entries.Length, ReferenceEqualityComparer.Instance);
        var rowDecorations = new Dictionary<ListItem, ListBoxRowDecorationKind>(entries.Length, ReferenceEqualityComparer.Instance);
        long publishedSelectionRevision = -1;
        foreach (FilePickerDirectoryEntry entry in entries)
        {
            var row = new ListItem(DisplayText(entry.Name));
            rows.Add(row);
            nextEntryByRow.Add(row, entry);
            rowDecorations.Add(row, entry.IsDirectory ? ListBoxRowDecorationKind.Folder : ListBoxRowDecorationKind.File);
        }

        bool snapshotPublished;
        _suppressSelection = true;
        try
        {
            snapshotPublished = _entries.ApplyUnboundItemsSnapshot(rows, IsCurrent, rowDecorations, () =>
            {
                _entryByRow.Clear();
                foreach ((ListItem row, FilePickerDirectoryEntry entry) in nextEntryByRow)
                    _entryByRow.Add(row, entry);
                unchecked { _selectionRevision++; }
                publishedSelectionRevision = _selectionRevision;
            });
        }
        finally { _suppressSelection = false; }
        bool IsPublishedSelectionCurrent() => IsCurrent() && publishedSelectionRevision == _selectionRevision;
        if (!snapshotPublished || !IsPublishedSelectionCurrent()) return;
        UpdateOpenFolderState(null);
        if (!IsPublishedSelectionCurrent()) return;
        SelectionChangedInternal?.Invoke(null);
        if (!IsPublishedSelectionCurrent())
        {
            if (IsCurrent()) RowsChanged?.Invoke();
            return;
        }
        PublishPublicSelection(null);
        if (!IsPublishedSelectionCurrent())
        {
            if (IsCurrent()) RowsChanged?.Invoke();
            return;
        }
        SelectionRevisionChanged?.Invoke();
        if (!IsCurrent()) return;
        RowsChanged?.Invoke();
    }

    private void ClearRows(bool clearSelectionName)
    {
        unchecked { _testingListingRevision++; }
        _suppressSelection = true;
        try
        {
            _entries.ClearItems();
            _entryByRow.Clear();
        }
        finally { _suppressSelection = false; }
        UpdateOpenFolderState(null);
        if (clearSelectionName)
        {
            SelectionChangedInternal?.Invoke(null);
            PublishPublicSelection(null);
        }
    }

    private void OnSelectionChanged(object? sender, ListBoxSelectionChangedEventArgs args)
    {
        if (_suppressSelection) return;
        ListItem? selected = args.NewItem;
        UpdateOpenFolderState(selected);
        AdvanceSelectionRevision();
        FilePickerDirectoryEntry? entry = selected is not null && _entryByRow.TryGetValue(selected, out FilePickerDirectoryEntry? mapped)
            ? mapped : null;
        SelectionChangedInternal?.Invoke(entry);
        PublishPublicSelection(entry);
    }

    private void PublishPublicSelection(FilePickerDirectoryEntry? entry)
    {
        UiFileBrowserEntry? selected = entry is null ? null : ToPublicEntry(entry);
        if (Equals(_selectedEntry, selected)) return;
        _selectedEntry = selected;
        EventHandler<UiFileBrowserSelectionChangedEventArgs>? handlers = _selectionChanged;
        if (handlers is null) return;
        var args = new UiFileBrowserSelectionChangedEventArgs(selected);
        PublicEventIdentity identity = CapturePublicEventIdentity();
        foreach (EventHandler<UiFileBrowserSelectionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (!IsPublicEventIdentityCurrent(identity)) return;
            handler(this, args);
            if (!IsPublicEventIdentityCurrent(identity)) return;
        }
    }

    private PublicEventIdentity CapturePublicEventIdentity() => new(_mountGeneration, _navigationGeneration,
        _selectionRevision, _testingListingRevision, _entries.Revision, _entries.SelectedItem, _selectedEntry);

    private bool IsPublicEventIdentityCurrent(PublicEventIdentity identity) => !_disposed && !_browsingStopped &&
        identity.Mount == _mountGeneration && identity.Navigation == _navigationGeneration &&
        identity.Selection == _selectionRevision && identity.Listing == _testingListingRevision &&
        identity.ListRevision == _entries.Revision && ReferenceEquals(identity.SelectedItem, _entries.SelectedItem) &&
        Equals(identity.SelectedEntry, _selectedEntry);

    private void OnLocationChanged(object? sender, EventArgs args)
    {
        if (!_settingLocation) AdvanceSelectionRevision();
    }

    private void SetLocation(string value)
    {
        _settingLocation = true;
        try { _location.Text = value; }
        finally { _settingLocation = false; }
    }

    private void UpdateNavigationControls()
    {
        bool canGoUp = false;
        if (_currentDirectory is { } current)
        {
            try { canGoUp = !_automaticMount && IsWindowsDriveRoot(current) || Directory.GetParent(current) is not null; }
            catch { }
        }
        _up.IsEnabled = canGoUp && !NavigationPending;
        _drives.IsEnabled = OperatingSystem.IsWindows() && !NavigationPending;
        RefreshHistoryButtons();
        UpdateOpenFolderState(_entries.SelectedItem);
    }

    private static bool IsWindowsDriveRoot(string path) => OperatingSystem.IsWindows() && path.Length == 3 &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';

    private void RefreshHistoryButtons()
    {
        _back.IsEnabled = _canHistoryBack && !NavigationPending;
        _forward.IsEnabled = _canHistoryForward && !NavigationPending;
    }

    private void UpdateOpenFolderState(ListItem? selected)
    {
        _openFolder.IsEnabled = !NavigationPending && selected is not null &&
            _entryByRow.TryGetValue(selected, out FilePickerDirectoryEntry? entry) && entry.IsDirectory;
    }

    private void OpenSelectedFolder()
    {
        if (_entries.SelectedItem is { } row && _entryByRow.TryGetValue(row, out FilePickerDirectoryEntry? entry) && entry.IsDirectory)
            Navigate(entry.FullPath, initial: false, userInitiated: true, driveAttempt: _isDrivesLocation);
    }

    private void OnCompletedRowClick(ListBox owner, ListItem item, double x, double y)
    {
        PickerClickCandidate? prior = _clickCandidate;
        ClearClickCandidate();
        if (_disposed || _browsingStopped || !ReferenceEquals(owner, _entries) || _child is not { } child ||
            child.IsPickerActivationBlocked || !TryGetCurrentRow(item, out Button? row) || row is null ||
            !ReferenceEquals(_entries.SelectedItem, item)) return;
        var focus = child.CapturePickerInputFocus();
        if (!ReferenceEquals(focus.Control, row) || focus.AttachmentVersion != row.AttachmentVersion ||
            !child.IsPickerFocusCurrent(row, focus.AttachmentVersion, focus.FocusRevision, completingPrimaryPointerRelease: true)) return;
        long now = Stopwatch.GetTimestamp();
        if (prior is not null && ReferenceEquals(prior.Item, item) && ReferenceEquals(prior.Row, row) &&
            prior.RowAttachment == row.AttachmentVersion && prior.ListRevision == _entries.Revision &&
            prior.SelectionRevision == _selectionRevision && prior.FocusRevision == focus.FocusRevision &&
            Stopwatch.GetElapsedTime(prior.Ticks, now) <= TimeSpan.FromMilliseconds(500) &&
            Math.Abs(x - prior.X) <= 8 && Math.Abs(y - prior.Y) <= 8 &&
            child.IsPickerFocusCurrent(row, row.AttachmentVersion, prior.FocusRevision, completingPrimaryPointerRelease: true))
        {
            ActivateRow(item, row, completingPrimaryPointerRelease: true);
            return;
        }
        _clickCandidate = new(item, row, row.AttachmentVersion, _entries.Revision, _selectionRevision,
            focus.FocusRevision, x, y, now);
    }

    private bool TryGetCurrentRow(ListItem item, out Button? row, bool requireEnabled = true)
    {
        row = null;
        if (_entries.IsDisposed || requireEnabled && !_entries.IsEnabled || _entries.Parent is null || !_entryByRow.ContainsKey(item) ||
            !_entries.Owns(item) || _entries.Row(item) is not { } candidate || candidate.IsDisposed || !candidate.IsAttached ||
            requireEnabled && !candidate.IsEnabled) return false;
        if (!ListBox.TryGetOwnedButton(candidate, out ListBox owner, out ListItem? mapped, out bool empty) ||
            !ReferenceEquals(owner, _entries) || !ReferenceEquals(mapped, item) || empty) return false;
        row = candidate;
        return true;
    }

    internal TestingFileRowLookup ResolveTestingFileRow(string exactLabel, Func<Button, bool> isVisible)
    {
        ArgumentException.ThrowIfNullOrEmpty(exactLabel);
        ArgumentNullException.ThrowIfNull(isVisible);
        if (_disposed || _browsingStopped || NavigationPending || _entries.IsDisposed ||
            _entries.Parent is null)
            return new("not-ready");

        IReadOnlyList<ListItem> items = _entries.Items;
        ListItem? match = null;
        int matchIndex = -1;
        int matches = 0;
        for (int index = 0; index < items.Count; index++)
        {
            ListItem item = items[index];
            if (!_entryByRow.ContainsKey(item) || !string.Equals(item.Text, exactLabel, StringComparison.Ordinal)) continue;
            if (!TryGetCurrentRow(item, out Button? currentRow, requireEnabled: false) || currentRow is null) continue;
            if (!string.Equals(currentRow.Caption, item.Text, StringComparison.Ordinal))
                return new("error", Detail: "The visible file-row caption differs from its current list item.");
            if (!isVisible(currentRow)) continue;
            if (++matches > 1) return new("ambiguous");
            match = item;
            matchIndex = index;
        }
        if (match is null) return new("missing");
        if (!TryGetCurrentRow(match, out Button? row, requireEnabled: false) || row is null) return new("not-ready");

        string identity = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{_mountGeneration:X}:{_testingListingRevision:X}:{_entries.AttachmentVersion:X}:{row.AttachmentVersion:X}:{matchIndex:X}");
        return new("ok", row, ReferenceEquals(_entries.SelectedItem, match), identity);
    }

    private bool ActivateRow(ListItem item, Button row, bool completingPrimaryPointerRelease = false)
    {
        if (_disposed || _browsingStopped || !TryGetCurrentRow(item, out Button? currentRow) ||
            !ReferenceEquals(currentRow, row) || !_entryByRow.TryGetValue(item, out FilePickerDirectoryEntry? entry)) return false;
        if (entry.IsDirectory)
        {
            Navigate(entry.FullPath, initial: false, userInitiated: true, driveAttempt: _isDrivesLocation);
            return true;
        }
        if (_child is not { } child || child.IsPickerActivationBlocked) return false;
        long mount = _mountGeneration;
        long listing = _navigationGeneration;
        FileActivating?.Invoke(entry);
        if (!IsCurrentMount(mount, child) || listing != _navigationGeneration) return false;
        EventHandler<UiFileBrowserEntryEventArgs>? handlers = _fileActivated;
        bool hasPublicHandler = handlers is not null;
        if (handlers is not null)
        {
            PublicEventIdentity identity = CapturePublicEventIdentity();
            var args = new UiFileBrowserEntryEventArgs(ToPublicEntry(entry));
            foreach (EventHandler<UiFileBrowserEntryEventArgs> handler in handlers.GetInvocationList())
            {
                if (!IsCurrentMount(mount, child) || listing != _navigationGeneration || !IsPublicEventIdentityCurrent(identity))
                    break;
                handler(this, args);
                if (!IsCurrentMount(mount, child) || listing != _navigationGeneration || !IsPublicEventIdentityCurrent(identity))
                    break;
            }
            // Public activation is an input action even when a subscriber retires its source row.
            if (!IsCurrentMount(mount, child) || listing != _navigationGeneration || !IsPublicEventIdentityCurrent(identity))
                return true;
        }
        bool HasCurrentActivationFocus()
        {
            var focus = child.CapturePickerInputFocus();
            return ReferenceEquals(focus.Control, row) && child.IsPickerFocusCurrent(row, row.AttachmentVersion,
                focus.FocusRevision, completingPrimaryPointerRelease);
        }
        return FileActivationRequested?.Invoke(entry, HasCurrentActivationFocus) ?? hasPublicHandler;
    }

    private void CancelNavigation()
    {
        CancellationTokenSource? current = _navigationCancellation;
        _navigationCancellation = null;
        if (current is null) return;
        try { current.Cancel(); }
        finally { current.Dispose(); }
        unchecked { _navigationGeneration++; }
    }

    private bool HasSearchCriteria => _selectedExtensions.Count != 0 || _selectedNameQuery.Length != 0;

    private void ScheduleCriteriaRefresh()
    {
        NavigationIntent? intent = _criteriaRefreshIntent;
        CancelCriteriaRefresh(clearIntent: false);
        if (_disposed || _browsingStopped || _child is not { } child) return;
        if (intent is null)
        {
            bool wasNavigationPending = _navigationCancellation is not null;
            if (wasNavigationPending)
            {
                intent = _requestedNavigationIntent;
                if (intent is null) return;
            }
            else
            {
                if (_isDrivesLocation || _currentDirectory is null) return;
                intent = new NavigationIntent(_currentDirectory, Initial: false, PreserveStatus: false,
                    UserInitiated: false, HistoryTraversal: false, DriveAttempt: false);
            }
        }

        CancelNavigation();
        long mount = _mountGeneration;
        var cancellation = new CancellationTokenSource();
        _criteriaRefreshCancellation = cancellation;
        _criteriaRefreshIntent = intent;
        _entries.IsEnabled = false;
        UpdateNavigationControls();
        StatusChanged?.Invoke(HasSearchCriteria ? "Searching folder…" : "Reading folder…");
        _ = RefreshCriteriaAfterDelay(child.Posts, child, intent, mount, cancellation);
    }

    private async Task RefreshCriteriaAfterDelay(UiPostHandle posts, UiWindow child, NavigationIntent intent,
        long mount, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(140, cancellation.Token).ConfigureAwait(false);
            if (!posts.TryPost(() =>
                {
                    if (!ReferenceEquals(_criteriaRefreshCancellation, cancellation)) return;
                    if (cancellation.IsCancellationRequested || !IsCurrentMount(mount, child) ||
                        !ReferenceEquals(_criteriaRefreshIntent, intent))
                    {
                        CancelCriteriaRefresh();
                        return;
                    }
                    _criteriaRefreshCancellation = null;
                    _criteriaRefreshIntent = null;
                    cancellation.Dispose();
                    Navigate(intent.Path, intent.Initial, intent.PreserveStatus, intent.UserInitiated,
                        intent.HistoryTraversal, intent.DriveAttempt);
                }))
            {
                // The owner retires the browser and cancels this token when its post queue closes.
            }
        }
        catch (OperationCanceledException) { }
    }

    private void CancelCriteriaRefresh(bool clearIntent = true)
    {
        CancellationTokenSource? current = _criteriaRefreshCancellation;
        _criteriaRefreshCancellation = null;
        if (clearIntent) _criteriaRefreshIntent = null;
        if (current is null) return;
        try { current.Cancel(); }
        finally { current.Dispose(); }
    }

    private void AdvanceSelectionRevision()
    {
        ClearClickCandidate();
        unchecked { _selectionRevision++; }
        SelectionRevisionChanged?.Invoke();
    }

    private void ClearClickCandidate() => _clickCandidate = null;

    private static UiElement Row()
    {
        var row = new UiElement { Tag = "div" };
        row.AddClass("gubb-file-browser-row");
        return row;
    }

    private static string DisplayText(string value)
    {
        var output = new StringBuilder(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            if (char.IsHighSurrogate(current))
            {
                if (index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
                { output.Append(current).Append(value[++index]); continue; }
                output.Append('\uFFFD');
            }
            else if (char.IsLowSurrogate(current) || char.IsControl(current) || current is '\u2028' or '\u2029') output.Append('\uFFFD');
            else output.Append(current);
        }
        return output.Length == 0 ? "(empty name)" : output.ToString();
    }

    internal static string SafeDisplayText(string value) => DisplayText(value);

    private static UiFileBrowserEntry ToPublicEntry(FilePickerDirectoryEntry entry) =>
        new(entry.Name, entry.FullPath, entry.IsDirectory);

    private static string? NormaliseInitialDirectory(string? path)
    {
        if (path is null) return null;
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("The initial directory must be absolute.", nameof(path));
        return Path.GetFullPath(path);
    }
}

/// <summary>An immutable entry reported by <see cref="UiFileBrowser"/>.</summary>
public sealed record UiFileBrowserEntry(string Name, string FullPath, bool IsDirectory);

/// <summary>Provides the new selection for a <see cref="UiFileBrowser.SelectionChanged"/> event.</summary>
public sealed class UiFileBrowserSelectionChangedEventArgs(UiFileBrowserEntry? selectedEntry) : EventArgs
{
    public UiFileBrowserEntry? SelectedEntry { get; } = selectedEntry;
}

/// <summary>Provides the activated file for a <see cref="UiFileBrowser.FileActivated"/> event.</summary>
public sealed class UiFileBrowserEntryEventArgs(UiFileBrowserEntry entry) : EventArgs
{
    public UiFileBrowserEntry Entry { get; } = entry ?? throw new ArgumentNullException(nameof(entry));
}
