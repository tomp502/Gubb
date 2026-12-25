using System.Diagnostics;
using System.Text;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

/// <summary>A Gubb-drawn directory browser that can be inserted into a window's UI tree.</summary>
/// <remarks>Name queries use ordinal-ignore-case literal substring matching on files and directories. Suffixes apply only to files.
/// Each published listing contains at most 512 accepted entries; filtering can require inspecting more filesystem entries.</remarks>
public class UiFileBrowser : UiElement
{
    internal override string TestingControlKind => "UiFileBrowser";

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
    private readonly List<UiElement> _layoutRows = [];
    private Label? _status;
    private readonly string? _initialDirectory;
    private readonly bool _automaticMount;
    private readonly bool _multipleSelection;
    private readonly bool _directoriesOnly;
    private Func<bool>? _compositionEnterHandler;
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
    private string[] _criteriaSelectionPaths = [];
    private PickerClickCandidate? _clickCandidate;
    private EventHandler<UiFileBrowserSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<UiFileBrowserEntryEventArgs>? _fileActivated;

    private sealed record PickerClickCandidate(ListItem Item, Button Row, long RowAttachment,
        long ListRevision, long SelectionRevision, long FocusRevision, double X, double Y, long Ticks);
    private sealed record NavigationIntent(string Path, bool Initial, bool PreserveStatus,
        bool UserInitiated, bool HistoryTraversal, bool DriveAttempt, bool PreserveSelection = false);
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

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.FileBrowserDisplay);
            contribution.Add(FrameworkStyleDefaults.FileBrowserDirection);
            contribution.AddProperty(FrameworkStyleDefaults.FileBrowserGap);
            contribution.Add(FrameworkStyleDefaults.FileBrowserFlexGrow);
            contribution.Add(FrameworkStyleDefaults.FileBrowserFlexShrink);
            contribution.Add(FrameworkStyleDefaults.FileBrowserFlexBasis);
        }
        else if (OwnsLayoutRow(element))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.FileBrowserRowDisplay);
            contribution.Add(FrameworkStyleDefaults.FileBrowserRowDirection);
            contribution.Add(FrameworkStyleDefaults.FileBrowserRowFlexShrink);
            contribution.AddProperty(FrameworkStyleDefaults.FileBrowserRowGap);
            contribution.Add(FrameworkStyleDefaults.FileBrowserRowAlignItems);
        }
        else if (ReferenceEquals(element, _location) && element.Parent is UiElement row && OwnsLayoutRow(row))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.FileBrowserLocationFlexGrow);
            contribution.Add(FrameworkStyleDefaults.FileBrowserLocationMinWidth);
        }
        else if (ReferenceEquals(element, _status) && ReferenceEquals(element.Parent, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.FileBrowserStatusDisplay);
            contribution.Add(FrameworkStyleDefaults.FileBrowserStatusMinHeight);
            contribution.Add(FrameworkStyleDefaults.FileBrowserStatusMaxHeight);
            contribution.Add(FrameworkStyleDefaults.FileBrowserStatusOverflowWrap);
        }
        else if (ReferenceEquals(element, _up) || ReferenceEquals(element, _go))
        {
            contribution.Discover(StyleProperties.ButtonArtworkImage);
            contribution.Discover(StyleProperties.IconSlotWidth);
            contribution.Discover(StyleProperties.IconSlotHeight);
            contribution.Add(ReferenceEquals(element, _up)
                ? FrameworkStyleDefaults.FileBrowserUpArtwork
                : FrameworkStyleDefaults.FileBrowserGoArtwork);
            contribution.Add(FrameworkStyleDefaults.TabArtworkSlotWidth);
            contribution.Add(FrameworkStyleDefaults.TabArtworkSlotHeight);
        }
        return false;
    }

    /// <summary>Creates a browser starting at the supplied absolute directory, or the current user's profile when omitted.</summary>
    /// <param name="initialDirectory">An optional absolute path. When omitted, navigation starts at the current user's profile directory.</param>
    /// <exception cref="ArgumentException">The supplied path is blank or not absolute.</exception>
    public UiFileBrowser(string? initialDirectory = null) : this(NormaliseInitialDirectory(initialDirectory), automaticMount: true) { }

    internal static UiFileBrowser CreateOwnedBrowser(bool multipleSelection = false, bool directoriesOnly = false) =>
        new(null, automaticMount: false, multipleSelection, directoriesOnly);

    private UiFileBrowser(string? initialDirectory, bool automaticMount, bool multipleSelection = false,
        bool directoriesOnly = false)
    {
        _initialDirectory = initialDirectory;
        _automaticMount = automaticMount;
        _multipleSelection = multipleSelection;
        _directoriesOnly = directoriesOnly;
        AddClass("gubb-file-browser");

        var locationRow = CreateRow();
        locationRow.AddChild(new Label { Text = "Location" });
        _back = new Button("Back") { IsEnabled = false };
        _forward = new Button("Forward") { IsEnabled = false };
        _back.LocalStyle.Set(LayoutProperties.Display, automaticMount ? LayoutDisplay.None : LayoutDisplay.Block);
        _forward.LocalStyle.Set(LayoutProperties.Display, automaticMount ? LayoutDisplay.None : LayoutDisplay.Block);
        _back.OwnerClick += (_, _) => HistoryBackRequested?.Invoke();
        _forward.OwnerClick += (_, _) => HistoryForwardRequested?.Invoke();
        _drives = new Button("Drives");
        _drives.LocalStyle.Set(LayoutProperties.Display, automaticMount || !OperatingSystem.IsWindows() ? LayoutDisplay.None : LayoutDisplay.Block);
        _drives.OwnerClick += (_, _) => NavigateDrives(userInitiated: true);
        var navigationRow = CreateRow();
        navigationRow.AddChild(_back);
        navigationRow.AddChild(_forward);
        navigationRow.AddChild(_drives);
        _location = new TextBox(this) { Placeholder = "Enter a full folder path" };
        _location.AddClass("gubb-file-browser-location");
        _location.OwnerTextChanged += OnLocationChanged;
        _up = new Button("Up");
        _up.UseButtonArtworkSlot = true;
        _up.AddClass(Button.ButtonArtworkRoleClassName);
        _up.OwnerClick += (_, _) => NavigateUp();
        _go = new Button("Go");
        _go.UseButtonArtworkSlot = true;
        _go.AddClass(Button.ButtonArtworkRoleClassName);
        _go.OwnerClick += (_, _) => GoToLocation();
        _resetPath = new Button("Reset path");
        _resetPath.OwnerClick += (_, _) => ResetPath();
        locationRow.AddChild(_location);
        locationRow.AddChild(_up);
        locationRow.AddChild(_go);
        locationRow.AddChild(_resetPath);

        _entries = new ListBox { SelectionMode = multipleSelection ? ListBoxSelectionMode.Extended : ListBoxSelectionMode.Single };
        _entries.EnterActivationRequested = DispatchEnter;
        _entries.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        _entries.OwnerSelectionChanged += OnSelectionChanged;
        _entries.CompletedPointerClick = OnCompletedRowClick;
        var entriesBand = new FileBrowserEntriesBand(_entries);

        var folderRow = CreateRow();
        folderRow.AddChild(new Label { Text = "Folder contents" });
        _openFolder = new Button("Open Folder") { IsEnabled = false };
        _openFolder.OwnerClick += (_, _) => OpenSelectedFolder();
        folderRow.AddChild(_openFolder);

        AddChild(locationRow);
        if (!automaticMount) AddChild(navigationRow);
        AddChild(folderRow);
        if (_automaticMount)
        {
            _status = new Label { Text = "Choose a folder." };
            _status.AddClass("gubb-file-browser-status");
            AddChild(_status);
            StatusChanged += message => _status.Text = message;
        }
        AddChild(entriesBand);
    }

    internal TextBox Location => _location;
    /// <summary>Gets the last directory successfully opened by this browser.</summary>
    /// <remarks>Read on the UI owner thread. It is null until a directory has opened successfully.</remarks>
    public string? CurrentDirectory { get { VerifyOwnerThread(); return _currentDirectory; } }
    /// <summary>Gets the currently selected file or directory entry, if any.</summary>
    /// <remarks>Read on the UI owner thread. A new navigation can clear the selection.</remarks>
    public UiFileBrowserEntry? SelectedEntry { get { VerifyOwnerThread(); return _selectedEntry; } }
    internal bool NavigationPending => _navigationCancellation is not null || _criteriaRefreshCancellation is not null;
    internal IEnumerable<(ListItem Row, FilePickerDirectoryEntry Entry)> CurrentRows =>
        _entryByRow.Select(pair => (pair.Key, pair.Value));
    internal IEnumerable<Button> EnumerateTestingActionButtons()
    {
        foreach (Button button in EnumerateRowButtons(_back)) yield return button;
        foreach (Button button in EnumerateRowButtons(_up)) yield return button;
        foreach (Button button in EnumerateRowButtons(_openFolder)) yield return button;

        static IEnumerable<Button> EnumerateRowButtons(Control anchor)
        {
            if (anchor.Parent is not UiElement row) yield break;
            foreach (Button button in row.Children.OfType<Button>()) yield return button;
        }
    }
    internal bool HasFolderRows => _entryByRow.Values.Any(entry => entry.IsDirectory);

    /// <summary>Raised on the UI owner thread when the selected entry changes or is cleared.</summary>
    public event EventHandler<UiFileBrowserSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Delivers a selection change after the selected entry changes.</summary>
    /// <param name="args">The new selected entry, or <see langword="null"/> when selection was cleared.</param>
    /// <remarks>Call the base method to retain delivery through the public <see cref="SelectionChanged"/> event.</remarks>
    protected virtual void OnSelectionChanged(UiFileBrowserSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Raised on the UI owner thread after a file or directory activation gesture completes.</summary>
    public event EventHandler<UiFileBrowserEntryEventArgs>? FileActivated
    {
        add { VerifyOwnerThread(); _fileActivated += value; }
        remove { VerifyOwnerThread(); _fileActivated -= value; }
    }

    /// <summary>Invokes the file activation handlers for a completed activation gesture.</summary>
    /// <param name="args">The entry that was activated.</param>
    /// <returns><see langword="true"/> when a file-activation handler is subscribed.</returns>
    /// <remarks>Call the base method to retain delivery through the public <see cref="FileActivated"/> event and its handled result.</remarks>
    protected virtual bool OnFileActivated(UiFileBrowserEntryEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (TryDeliverEvent(args)) return _fileActivated is not null;
        bool hasSubscriber = _fileActivated is not null;
        _fileActivated?.Invoke(this, args);
        return hasSubscriber;
    }

    /// <summary>Starts navigation to an absolute directory path.</summary>
    /// <param name="absolutePath">The absolute path to open. When no browsing child is available, it replaces the pending location.</param>
    /// <exception cref="ArgumentNullException"><paramref name="absolutePath"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="absolutePath"/> is blank or not absolute.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the UI owner thread.</exception>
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

    /// <summary>Refreshes the current or pending directory listing.</summary>
    /// <remarks>When no browsing child is available, the path selected for refresh is retained as the pending location.</remarks>
    /// <exception cref="InvalidOperationException">The call is not on the UI owner thread.</exception>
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
    internal UiFileBrowserSelectionSnapshot? CaptureMultipleSelectionSnapshot()
    {
        VerifyOwnerThread();
        if (!_multipleSelection || _disposed || _browsingStopped || NavigationPending ||
            _child is not { State: UiWindowState.Open } child || _currentDirectory is null ||
            _entries.IsDisposed || _entries.SelectionMode != ListBoxSelectionMode.Extended)
            return null;

        ListItem[] selectedRows = _entries.SelectedItems.ToArray();
        var selectedEntries = new FilePickerDirectoryEntry[selectedRows.Length];
        var rowAttachments = new long[selectedRows.Length];
        for (int index = 0; index < selectedRows.Length; index++)
        {
            ListItem row = selectedRows[index];
            if (!_entryByRow.TryGetValue(row, out FilePickerDirectoryEntry? entry) || !_entries.Owns(row)) return null;
            selectedEntries[index] = entry;
            rowAttachments[index] = _entries.Row(row)?.AttachmentVersion ?? -1;
        }
        return new UiFileBrowserSelectionSnapshot(_currentDirectory, child, _mountGeneration, _navigationGeneration,
            _selectionRevision, _testingListingRevision, _entries.Revision, _entries.AttachmentVersion,
            selectedRows, selectedEntries, rowAttachments);
    }

    internal bool IsCurrentMultipleSelectionSnapshot(UiFileBrowserSelectionSnapshot snapshot, UiWindow child)
    {
        VerifyOwnerThread();
        if (!_multipleSelection || _disposed || _browsingStopped || NavigationPending ||
            !ReferenceEquals(_child, child) || !ReferenceEquals(snapshot.Child, child) ||
            _currentDirectory is null || !IsSameDirectory(snapshot.Directory, _currentDirectory) ||
            snapshot.MountGeneration != _mountGeneration || snapshot.NavigationGeneration != _navigationGeneration ||
            snapshot.SelectionRevision != _selectionRevision || snapshot.ListingRevision != _testingListingRevision ||
            snapshot.ListRevision != _entries.Revision || snapshot.ListAttachment != _entries.AttachmentVersion ||
            !_entries.SelectedItems.SequenceEqual(snapshot.SelectedRows, ReferenceEqualityComparer.Instance))
            return false;

        for (int index = 0; index < snapshot.SelectedRows.Length; index++)
        {
            ListItem row = snapshot.SelectedRows[index];
            if (!_entries.Owns(row) || !_entryByRow.TryGetValue(row, out FilePickerDirectoryEntry? entry) ||
                !ReferenceEquals(entry, snapshot.SelectedEntries[index]) ||
                _entries.Row(row)?.AttachmentVersion != snapshot.RowAttachments[index]) return false;
        }
        return true;
    }

    internal bool NavigateUserInitiated(string absolutePath)
    {
        VerifyOwnerThread();
        if (_disposed || _browsingStopped || _child is null || _navigationCancellation is not null ||
            string.IsNullOrWhiteSpace(absolutePath) || !Path.IsPathFullyQualified(absolutePath)) return false;
        Navigate(Path.GetFullPath(absolutePath), initial: false, userInitiated: true);
        return true;
    }
    internal bool SetRowIconIfCurrent(ListItem row, DecodedRasterImage image, bool folder)
    {
        if (_disposed || _browsingStopped || !_entryByRow.ContainsKey(row)) return false;
        return _entries.TrySetRowDecorationIfCurrent(row, image,
            folder ? ListBoxRowDecorationKind.Folder : ListBoxRowDecorationKind.File);
    }

    internal void RefreshIcons(Func<DecodedRasterImage?> getFolderIcon,
        Func<string, DecodedRasterImage?> getFileIcon)
    {
        ArgumentNullException.ThrowIfNull(getFolderIcon);
        ArgumentNullException.ThrowIfNull(getFileIcon);
        if (_disposed || _browsingStopped) return;

        bool folderQueried = false;
        DecodedRasterImage? folderImage = null;
        foreach ((ListItem row, FilePickerDirectoryEntry entry) in _entryByRow)
        {
            if (entry.IsDirectory)
            {
                if (!folderQueried)
                {
                    folderImage = getFolderIcon();
                    folderQueried = true;
                }
                if (folderImage is not null) SetRowIconIfCurrent(row, folderImage, folder: true);
                continue;
            }

            string? extension = NormaliseFileExtension(Path.GetExtension(entry.Name));
            if (extension is null) continue;
            DecodedRasterImage? image = getFileIcon(extension);
            if (image is not null) SetRowIconIfCurrent(row, image, folder: false);
        }
    }

    internal static string? NormaliseFileExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension) || extension.Length is < 2 or > 64 || extension[0] != '.') return null;
        for (int i = 1; i < extension.Length; i++)
        {
            char c = extension[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-')) return null;
        }
        return extension.ToLowerInvariant();
    }

    internal void ApplyFolderIcon(DecodedRasterImage? image)
    {
        if (image is null || _disposed || _browsingStopped) return;
        foreach ((ListItem row, FilePickerDirectoryEntry entry) in _entryByRow)
            if (entry.IsDirectory) SetRowIconIfCurrent(row, image, folder: true);
    }

    internal void ApplyFileIcon(string extension, DecodedRasterImage? image)
    {
        ArgumentException.ThrowIfNullOrEmpty(extension);
        if (image is null || _disposed || _browsingStopped) return;
        foreach ((ListItem row, FilePickerDirectoryEntry entry) in _entryByRow)
            if (!entry.IsDirectory && string.Equals(Path.GetExtension(entry.Name), extension, StringComparison.OrdinalIgnoreCase))
                SetRowIconIfCurrent(row, image, folder: false);
    }

    /// <summary>Sets literal dotted suffixes used to filter files in this browser. An empty list clears the suffix filter.</summary>
    /// <param name="extensions">The suffixes to accept, such as <c>.cs</c> or <c>.tar.gz</c>. Text after the initial dot is literal; wildcard characters are not interpreted.</param>
    /// <remarks>Literal suffix filtering applies only to files, compares case-insensitively and combines with the current name query. Wildcards are not interpreted.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="extensions"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An entry is empty, does not start with a dot, or contains a path separator, control character or line separator.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the UI owner thread.</exception>
    public void SetFilterExtensions(IReadOnlyList<string> extensions)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(extensions);
        string[] copy = extensions.ToArray();
        if (copy.Any(extension => !UiFilePickerFilter.IsValidExtension(extension)))
            throw new ArgumentException("Extensions must start with a dot and contain no path separators, control characters or line separators; use an empty list to clear the filter.", nameof(extensions));
        _selectedExtensions = copy;
        ScheduleCriteriaRefresh();
    }

    /// <summary>Sets a literal, case-insensitive substring filter for file and directory names. An empty string clears it.</summary>
    /// <param name="query">The name substring to find.</param>
    /// <remarks>The query is not trimmed or interpreted as a glob, and combines with the current suffix filter.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the UI owner thread.</exception>
    public void SetNameQuery(string query)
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

    internal override void ObserveInputPointerTarget(Control? target, bool unmodified)
    {
        if (_clickCandidate is { } candidate && (!unmodified || !ReferenceEquals(candidate.Row, target))) ClearClickCandidate();
    }

    internal override void ObserveInputPointerMove(double x, double y)
    {
        if (_clickCandidate is { } candidate && (!double.IsFinite(x) || !double.IsFinite(y) ||
            Math.Abs(x - candidate.X) > 8 || Math.Abs(y - candidate.Y) > 8)) ClearClickCandidate();
    }

    internal override void InvalidatePendingInputActivation() => ClearClickCandidate();

    internal void ClearPendingActivation() => ClearClickCandidate();

    internal void BindCompositionEnterHandler(Func<bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (_compositionEnterHandler is not null && !ReferenceEquals(_compositionEnterHandler, handler))
            throw new InvalidOperationException("The browser already has an activation composition.");
        _compositionEnterHandler = handler;
    }

    internal void ClearCompositionEnterHandler(Func<bool> handler)
    {
        if (ReferenceEquals(_compositionEnterHandler, handler)) _compositionEnterHandler = null;
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (!ReferenceEquals(focusedPart, _location) || key != EditorKey.Enter || repeat || shift || control || alt || super)
            return false;
        return DispatchEnter();
    }

    private bool DispatchEnter()
    {
        UiWindow? child = _child;
        if (child is null || _disposed || _browsingStopped || child.IsPickerActivationBlocked || child.HasEnterShortcutReleaseDebt) return false;
        var focus = child.CapturePickerInputFocus();
        if (focus.Control is not { } control || !child.IsPickerFocusCurrent(control, focus.AttachmentVersion, focus.FocusRevision))
            return false;
        using var operation = child.EnterNativeOperation();
        return _compositionEnterHandler?.Invoke() ?? HandleEnter(child);
    }

    private void Navigate(string path, bool initial, bool preserveStatus = false, bool userInitiated = false,
        bool historyTraversal = false, bool driveAttempt = false, bool preserveSelection = false)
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
        if (_multipleSelection)
        {
            bool sameDirectoryRefresh = preserveSelection && _currentDirectory is not null &&
                IsSameDirectory(_currentDirectory, requestedPath);
            if (!sameDirectoryRefresh) _criteriaSelectionPaths = [];
            else if (_criteriaSelectionPaths.Length == 0) _criteriaSelectionPaths = CaptureSelectedPaths();
            _entries.SetSelectedItems(Array.Empty<ListItem>());
        }
        else if (!historyTraversal)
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
        if (_multipleSelection)
        {
            _criteriaSelectionPaths = [];
            _entries.SetSelectedItems(Array.Empty<ListItem>());
        }
        else if (!historyTraversal)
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
        FilePickerDirectorySnapshot? snapshot;
        Exception? error = null;
        try
        {
            snapshot = await Task.Run(() => drives
                ? FilePickerDirectory.ReadWindowsDrives(token)
                : FilePickerDirectory.Read(path!, extensions, nameQuery, token, _directoriesOnly), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception readError)
        {
            snapshot = null;
            error = readError;
        }

        Action complete = () => CompleteNavigation(generation, cancellation, snapshot, error, drives, driveAttempt,
            extensions, nameQuery, initial, historyTraversal, userInitiated, previousDirectory);
        try
        {
            await DeliverPostActionAsync(posts, complete, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    private static async Task DeliverPostActionAsync(UiPostHandle posts, Action action, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (posts.TryPost(action)) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50), token).ConfigureAwait(false);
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
                        ? _directoriesOnly ? "No folders match the search."
                            : snapshot.HasEntries ? "No matching entries. Refine the search or file type." : "The folder is empty."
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

        _criteriaSelectionPaths = [];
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

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private string[] CaptureSelectedPaths() => _entries.SelectedItems
        .Where(_entryByRow.ContainsKey)
        .Select(row => _entryByRow[row].FullPath)
        .ToArray();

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

        if (_multipleSelection && _criteriaSelectionPaths.Length != 0)
        {
            var selectedPaths = new HashSet<string>(_criteriaSelectionPaths, PathComparer);
            ListItem[] retained = rows.Where(row => nextEntryByRow.TryGetValue(row, out FilePickerDirectoryEntry? entry) &&
                selectedPaths.Contains(entry.FullPath)).ToArray();
            _criteriaSelectionPaths = [];
            if (retained.Length != 0)
            {
                _entries.SetSelectedItems(retained);
                if (!IsCurrent()) return;
                UpdateOpenFolderState(_entries.SelectedItem);
                RowsChanged?.Invoke();
                return;
            }
        }
        else _criteriaSelectionPaths = [];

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
        var args = new UiFileBrowserSelectionChangedEventArgs(selected);
        PublicEventIdentity identity = CapturePublicEventIdentity();
        if (!IsPublicEventIdentityCurrent(identity)) return;
        void Deliver(UiFileBrowserSelectionChangedEventArgs eventArgs)
        {
            if (handlers is not null)
                foreach (EventHandler<UiFileBrowserSelectionChangedEventArgs> handler in handlers.GetInvocationList())
                {
                    if (!IsPublicEventIdentityCurrent(identity)) return;
                    handler(this, eventArgs);
                    if (!IsPublicEventIdentityCurrent(identity)) return;
                }
        }
        DispatchEvent(args, OnSelectionChanged, () => Deliver(args));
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
            !(_multipleSelection ? _entries.SelectedItems.Contains(item, ReferenceEqualityComparer.Instance) :
                ReferenceEquals(_entries.SelectedItem, item))) return;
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
            !_entries.TryGetCurrentRow(item, out Button candidate) || !candidate.IsAttached ||
            requireEnabled && !candidate.IsEnabled) return false;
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
            if (!string.Equals(item.Text, exactLabel, StringComparison.Ordinal)) continue;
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
        return new("ok", row, _multipleSelection
            ? _entries.SelectedItems.Contains(match, ReferenceEqualityComparer.Instance)
            : ReferenceEquals(_entries.SelectedItem, match), identity);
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
        bool hasPublicHandler = false;
        var args = new UiFileBrowserEntryEventArgs(ToPublicEntry(entry));
        PublicEventIdentity identity = CapturePublicEventIdentity();
        if (!IsCurrentMount(mount, child) || listing != _navigationGeneration || !IsPublicEventIdentityCurrent(identity)) return false;
        void Deliver(UiFileBrowserEntryEventArgs eventArgs)
        {
            if (handlers is not null)
                foreach (EventHandler<UiFileBrowserEntryEventArgs> handler in handlers.GetInvocationList())
                {
                    if (!IsCurrentMount(mount, child) || listing != _navigationGeneration || !IsPublicEventIdentityCurrent(identity))
                        break;
                    handler(this, eventArgs);
                    if (!IsCurrentMount(mount, child) || listing != _navigationGeneration || !IsPublicEventIdentityCurrent(identity))
                        break;
                }
        }
        if (handlers is null) hasPublicHandler = OnFileActivated(args);
        else DispatchEvent(args, eventArgs => hasPublicHandler = OnFileActivated(eventArgs), () => Deliver(args));
        if (handlers is not null)
        {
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
        if (_multipleSelection) intent = intent with { PreserveSelection = true };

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
        CancellationToken token = cancellation.Token;
        try
        {
            await Task.Delay(140, token).ConfigureAwait(false);
            Action refresh = () =>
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
                    intent.HistoryTraversal, intent.DriveAttempt, intent.PreserveSelection);
            };
            await DeliverPostActionAsync(posts, refresh, token).ConfigureAwait(false);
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

    private UiElement CreateRow()
    {
        var row = new UiElement { Tag = "div" };
        row.AddClass("gubb-file-browser-row");
        _layoutRows.Add(row);
        return row;
    }

    private bool OwnsLayoutRow(UiElement element) => ReferenceEquals(element.Parent, this) &&
        _layoutRows.Any(row => ReferenceEquals(row, element));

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

/// <summary>An immutable file or directory entry reported by <see cref="UiFileBrowser"/>.</summary>
/// <param name="Name">The entry name within its parent directory.</param>
/// <param name="FullPath">The entry's absolute path.</param>
/// <param name="IsDirectory">Whether the entry represents a directory.</param>
public sealed record UiFileBrowserEntry(string Name, string FullPath, bool IsDirectory);

/// <summary>Provides the new selection for a <see cref="UiFileBrowser.SelectionChanged"/> event.</summary>
/// <param name="selectedEntry">The newly selected entry, or null when selection was cleared.</param>
public sealed class UiFileBrowserSelectionChangedEventArgs(UiFileBrowserEntry? selectedEntry) : EventArgs
{
    /// <summary>Gets the newly selected entry, or <see langword="null"/> when selection was cleared.</summary>
    public UiFileBrowserEntry? SelectedEntry { get; } = selectedEntry;
}

/// <summary>Provides the activated file for a <see cref="UiFileBrowser.FileActivated"/> event.</summary>
/// <param name="entry">The file or directory whose activation gesture completed.</param>
public sealed class UiFileBrowserEntryEventArgs(UiFileBrowserEntry entry) : EventArgs
{
    /// <summary>Gets the file or directory activated by the user.</summary>
    public UiFileBrowserEntry Entry { get; } = entry ?? throw new ArgumentNullException(nameof(entry));
}

internal sealed record UiFileBrowserSelectionSnapshot(
    string Directory,
    UiWindow Child,
    long MountGeneration,
    long NavigationGeneration,
    long SelectionRevision,
    long ListingRevision,
    long ListRevision,
    long ListAttachment,
    ListItem[] SelectedRows,
    FilePickerDirectoryEntry[] SelectedEntries,
    long[] RowAttachments);
