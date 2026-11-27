using Gubb.Assets;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private UiFileBrowserMount? _fileBrowserMount;
    private UiWindowFileBrowserIcons? _fileBrowserIcons;

    internal IDisposable MountFileBrowser(UiFileBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        VerifyOpen();
        if (_context.IsRetained || _interactionsStopped) throw new InvalidOperationException("The window is not accepting browser mounts.");
        if (_fileBrowserMount is not null) throw new InvalidOperationException("The window already has a mounted file browser.");
        browser.ValidateCanStartEmbeddedMount();
        UiRoot root = Content.Root;
        if (!IsFileBrowserInRoot(browser, root))
            throw new InvalidOperationException("The file browser must belong to the window's current content root.");
        if (_pickerEnterHandler is not null || _pickerHistoryHandler is not null || _coordinator is not { } coordinator ||
            coordinator.PickerPointerTargetObserved is not null || coordinator.PickerPointerMoved is not null ||
            coordinator.PickerActivationInvalidated is not null)
            throw new InvalidOperationException("The window already has a picker input route.");

        var mount = new UiFileBrowserMount(this, browser, coordinator);
        _fileBrowserMount = mount;
        try
        {
            StartFileBrowserMount(mount);
            browser.StartEmbeddedMount(this);
            return mount;
        }
        catch
        {
            mount.Dispose();
            throw;
        }
    }

    internal void ReserveAutomaticFileBrowser(UiFileBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        VerifyOwnerThread();
        if (_state != UiWindowState.Open || _context.IsRetained || _interactionsStopped)
            throw new InvalidOperationException("The window is not accepting file-browser mounts.");
        if (_fileBrowserMount is not null)
            throw new InvalidOperationException("The window already has a mounted file browser.");
        browser.ValidateCanStartEmbeddedMount();
        if (_pickerEnterHandler is not null || _pickerHistoryHandler is not null || _coordinator is { } coordinator &&
            (coordinator.PickerPointerTargetObserved is not null || coordinator.PickerPointerMoved is not null ||
             coordinator.PickerActivationInvalidated is not null))
            throw new InvalidOperationException("The window already has a picker input route.");

        var mount = new UiFileBrowserMount(this, browser, coordinator: null);
        _fileBrowserMount = mount;
        try
        {
            browser.ReserveEmbeddedMount(this);
            if (_coordinator is not null)
            {
                UiPostHandle? posts = _posts;
                if (posts is null || !posts.TryPost(() => StartReservedFileBrowserMount(mount)))
                    throw new InvalidOperationException("The window could not queue the file-browser start.");
            }
        }
        catch
        {
            RetireFileBrowserMount(mount);
            throw;
        }
    }

    private void StartReservedFileBrowserMount(UiFileBrowserMount mount)
    {
        if (!ReferenceEquals(_fileBrowserMount, mount) || mount.Browser is not { } browser ||
            _state != UiWindowState.Open || _context.IsRetained || _interactionsStopped ||
            _coordinator is null || !IsFileBrowserInRoot(browser, Content.Root) || !IsAttachedSubtree(browser, _ownerThread)) return;
        try
        {
            StartFileBrowserMount(mount);
            browser.StartReservedEmbeddedMount(this);
        }
        catch
        {
            RetireFileBrowserMount(mount);
            throw;
        }
    }

    private void StartFileBrowserMount(UiFileBrowserMount mount)
    {
        if (!ReferenceEquals(_fileBrowserMount, mount) || mount.Browser is not { } browser ||
            _coordinator is not { } coordinator || mount.IsStarted) return;
        if (mount.Coordinator is null) mount.BindCoordinator(coordinator);
        else if (!ReferenceEquals(mount.Coordinator, coordinator)) return;
        mount.MarkStarted();
        _pickerEnterHandler = mount.Enter;
        coordinator.PickerPointerTargetObserved = mount.PointerTarget;
        coordinator.PickerPointerMoved = mount.PointerMoved;
        coordinator.PickerActivationInvalidated = mount.Invalidate;
        _fileBrowserIcons ??= new UiWindowFileBrowserIcons(this);
        browser.RowsChanged += mount.RefreshIcons;
        mount.RefreshIcons();
    }

    private static bool IsAttachedSubtree(UiNode node, int ownerThread)
    {
        if (node.OwnerThreadId != ownerThread) return false;
        foreach (UiNode child in node.InternalChildren)
            if (ReferenceEquals(child.Parent, node) && !IsAttachedSubtree(child, ownerThread)) return false;
        return true;
    }

    private static bool IsFileBrowserInRoot(UiFileBrowser browser, UiRoot root)
    {
        for (UiNode? current = browser; current is not null; current = current.Parent)
            if (ReferenceEquals(current, root)) return true;
        return false;
    }

    internal void RetireEmbeddedFileBrowser(UiFileBrowser browser)
    {
        if (_fileBrowserMount is { } mount && ReferenceEquals(mount.Browser, browser))
            RetireFileBrowserMount(mount);
    }

    private void RetireFileBrowserMount(UiFileBrowserMount mount)
    {
        if (!ReferenceEquals(_fileBrowserMount, mount)) return;
        _fileBrowserMount = null;
        UiFileBrowser? browser = mount.Browser;
        _fileBrowserIcons?.Retire(mount);
        if (browser is not null)
        {
            browser.RowsChanged -= mount.RefreshIcons;
            browser.RetireEmbeddedMount(this);
        }
        if (_pickerEnterHandler == mount.Enter) _pickerEnterHandler = null;
        if (mount.Coordinator is { } mountCoordinator && ReferenceEquals(_coordinator, mountCoordinator))
        {
            if (mountCoordinator.PickerPointerTargetObserved == mount.PointerTarget)
                mountCoordinator.PickerPointerTargetObserved = null;
            if (mountCoordinator.PickerPointerMoved == mount.PointerMoved)
                mountCoordinator.PickerPointerMoved = null;
            if (mountCoordinator.PickerActivationInvalidated == mount.Invalidate)
                mountCoordinator.PickerActivationInvalidated = null;
        }
        mount.Clear();
    }

    private sealed class UiFileBrowserMount(UiWindow window, UiFileBrowser browser, ControlCoordinator? coordinator) : IDisposable
    {
        private UiWindow? _window = window;
        private UiFileBrowser? _browser = browser;
        internal bool IsStarted { get; private set; }
        internal ControlCoordinator? Coordinator { get; private set; } = coordinator;
        internal UiFileBrowser? Browser => _browser;

        internal void BindCoordinator(ControlCoordinator coordinator)
        {
            if (Coordinator is not null && !ReferenceEquals(Coordinator, coordinator))
                throw new InvalidOperationException("The file-browser mount belongs to a different coordinator.");
            Coordinator = coordinator;
        }

        internal void MarkStarted() => IsStarted = true;

        internal bool Enter()
        {
            UiWindow? owner = _window;
            UiFileBrowser? current = _browser;
            ControlCoordinator? coordinator = Coordinator;
            if (owner is null || current is null || !ReferenceEquals(owner._fileBrowserMount, this) ||
                owner._ownerThread != Environment.CurrentManagedThreadId || owner.IsPickerActivationBlocked ||
                coordinator is null || !ReferenceEquals(owner._coordinator, coordinator) || !IsFileBrowserInRoot(current, owner.Content.Root)) return false;
            UiNativeInputFacts facts = owner._native?.ReadInputFacts() ?? default;
            if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked)
                return false;
            using var operation = owner.EnterOperation();
            return current.HandleEnter(owner);
        }

        internal void PointerTarget(Control? target, bool unmodified) => _browser?.OnPointerTargetObserved(target, unmodified);
        internal void PointerMoved(double x, double y) => _browser?.OnPointerMoved(x, y);
        internal void Invalidate() => _browser?.ClearPendingActivation();
        internal void RefreshIcons() => _window?._fileBrowserIcons?.Refresh(this);

        public void Dispose()
        {
            UiWindow? owner = _window;
            if (owner is null) return;
            if (owner._ownerThread != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("File-browser mounts are owner-thread-only.");
            owner.RetireFileBrowserMount(this);
        }

        internal void Clear() { _window = null; _browser = null; }
    }

    private sealed class UiWindowFileBrowserIcons
    {
        private const int ExtensionLimit = 64;
        private readonly UiWindow _window;
        private readonly UiPostHandle _posts;
        private readonly IUiNativeFileIconSession? _session;
        private readonly Dictionary<string, DecodedRasterImage?> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ListItem>> _interestedRows = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<ListItem> _folderRows = [];
        private UiFileBrowserMount? _interestMount;
        private DecodedRasterImage? _folder;
        private bool _folderReady;
        private bool _folderPending;
        private bool _stopped;
        private bool _closed;
        private long _generation;

        internal UiWindowFileBrowserIcons(UiWindow window)
        {
            _window = window;
            _posts = window.Posts;
            if (window._rendering.Factory.SupportsRasterImages)
                _session = (window._native as IUiNativeFileIconSource)?.CreateFileIconSession();
            window.Closing += OnClosing;
        }

        internal void Refresh(UiFileBrowserMount mount)
        {
            if (_closed || _stopped || !ReferenceEquals(_window._fileBrowserMount, mount) || mount.Browser is not { } browser)
                return;
            if (!IsFileBrowserInRoot(browser, _window.Content.Root)) return;
            _interestedRows.Clear();
            _folderRows.Clear();
            _interestMount = mount;
            foreach ((ListItem row, FilePickerDirectoryEntry entry) in browser.CurrentRows)
            {
                if (entry.IsDirectory)
                {
                    _folderRows.Add(row);
                    if (_folderReady && _folder is not null) browser.SetRowIcon(row, _folder, folder: true);
                    else RequestFolder(mount);
                    continue;
                }
                string extension = Path.GetExtension(entry.Name);
                if (extension.Length == 0 || _files.ContainsKey(extension))
                {
                    if (_files.TryGetValue(extension, out DecodedRasterImage? image) && image is not null)
                        browser.SetRowIcon(row, image, folder: false);
                    continue;
                }
                if (!_interestedRows.TryGetValue(extension, out List<ListItem>? rows))
                    _interestedRows.Add(extension, rows = []);
                rows.Add(row);
                if (_pending.Contains(extension)) continue;
                if (_files.Count + _pending.Count >= ExtensionLimit || _session is null) continue;
                RequestFile(mount, extension);
            }
        }

        private void RequestFolder(UiFileBrowserMount mount)
        {
            if (_folderReady || _folderPending || _session is null) return;
            _folderPending = true;
            long generation = _generation;
            _session.RequestFolderIcon(image => _posts.TryPost(() => CompleteFolder(mount, generation, image)));
        }

        private void CompleteFolder(UiFileBrowserMount expectedMount, long generation, DecodedRasterImage? image)
        {
            if (!IsCurrentIconWork(expectedMount, generation)) return;
            _folderPending = false;
            _folderReady = true;
            _folder = image;
            UiFileBrowserMount? mount = _window._fileBrowserMount;
            if (_stopped || mount is null || !ReferenceEquals(mount, _interestMount) ||
                mount.Browser is not { } browser || !IsFileBrowserInRoot(browser, _window.Content.Root)) return;
            foreach (ListItem row in _folderRows)
                if (image is not null) browser.SetRowIconIfCurrent(row, image, folder: true);
        }

        private void RequestFile(UiFileBrowserMount mount, string extension)
        {
            _pending.Add(extension);
            long generation = _generation;
            _session!.RequestFileIcon(extension, image => _posts.TryPost(() => CompleteFile(mount, generation, extension, image)));
        }

        private void CompleteFile(UiFileBrowserMount expectedMount, long generation, string extension, DecodedRasterImage? image)
        {
            if (!IsCurrentIconWork(expectedMount, generation)) return;
            _pending.Remove(extension);
            _files[extension] = image;
            UiFileBrowserMount? mount = _window._fileBrowserMount;
            if (_stopped || mount is null || !ReferenceEquals(mount, _interestMount) ||
                mount.Browser is not { } browser || !IsFileBrowserInRoot(browser, _window.Content.Root) ||
                !_interestedRows.TryGetValue(extension, out List<ListItem>? rows)) return;
            foreach (ListItem row in rows)
                if (image is not null) browser.SetRowIconIfCurrent(row, image, folder: false);
            rows.Clear();
        }

        private void OnClosing(object? sender, EventArgs args) => _stopped = true;

        internal void Retire(UiFileBrowserMount mount)
        {
            if (!ReferenceEquals(_interestMount, mount)) return;
            unchecked { _generation++; }
            _interestMount = null;
            _interestedRows.Clear();
            _folderRows.Clear();
            _pending.Clear();
            _folderPending = false;
        }

        private bool IsCurrentIconWork(UiFileBrowserMount mount, long generation) => !_closed && !_stopped &&
            generation == _generation && ReferenceEquals(_window._fileBrowserMount, mount) &&
            ReferenceEquals(_interestMount, mount) && mount.Browser is { } browser && IsFileBrowserInRoot(browser, _window.Content.Root);

        internal void WindowClosed()
        {
            if (_closed) return;
            _closed = true;
            _session?.Dispose();
            _files.Clear();
            _pending.Clear();
            _interestedRows.Clear();
            _folderRows.Clear();
            _interestMount = null;
        }
    }
}
