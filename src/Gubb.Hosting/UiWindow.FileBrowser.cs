using Gubb.Assets;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    internal void VerifyFileIconAccess()
    {
        VerifyOpen();
        VerifyOwnerThread();
    }

    internal void VerifyFileIconOwnerThread() => VerifyOwnerThread();

    internal IUiNativeFileIconSession? CreateNativeFileIconSession()
    {
        VerifyOpen();
        if (!_rendering.Factory.SupportsRasterImages) return null;
        return (_native as IUiNativeFileIconSource)?.CreateFileIconSession();
    }

    internal bool IsCurrentNativeFileIconSession(IUiNativeFileIconSession session)
    {
        VerifyOwnerThread();
        return session is not null && _state == UiWindowState.Open && !_context.IsRetained &&
            _rendering.Factory.SupportsRasterImages && _native is IUiNativeFileIconSource;
    }

    internal void RequestNativeFolderIcon(IUiNativeFileIconSession session, Action<IconImage?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        session.RequestFolderIcon(image => completed(WrapNativeFileIcon(image)));
    }

    internal void RequestNativeFileIcon(IUiNativeFileIconSession session, string extension,
        Action<IconImage?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        session.RequestFileIcon(extension, image => completed(WrapNativeFileIcon(image)));
    }

    private static IconImage? WrapNativeFileIcon(DecodedRasterImage? image)
    {
        if (image is null) return null;
        try { return RasterImage.FromDecoded(image); }
        catch (ArgumentException) { return null; }
        catch (InvalidDataException) { return null; }
        catch (OverflowException) { return null; }
    }

    private UiFileBrowserMount? _fileBrowserMount;
    private UiWindowFileBrowserIcons? _fileBrowserIcons;
    private UiFilePickerBrowser? _attachedFilePickerBrowser;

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
        if (_attachedFilePickerBrowser is not null || _coordinator is null)
            throw new InvalidOperationException("The window already has a picker input route.");

        var mount = new UiFileBrowserMount(this, browser);
        mount.MountManually();
        return mount;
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
        if (_attachedFilePickerBrowser is not null)
            throw new InvalidOperationException("The window already has a picker input route.");

        var mount = new UiFileBrowserMount(this, browser);
        mount.ReserveAutomatic();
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
            mount.Dispose();
    }

    internal void AttachFilePickerBrowser(UiFilePickerBrowser browser)
    {
        VerifyOwnerThread();
        if (_attachedFilePickerBrowser is not null)
            throw new InvalidOperationException("The window already has a picker input route.");
        _attachedFilePickerBrowser = browser;
    }

    internal void DetachFilePickerBrowser(UiFilePickerBrowser browser)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_attachedFilePickerBrowser, browser)) _attachedFilePickerBrowser = null;
    }

    private sealed class UiFileBrowserMount(UiWindow window, UiFileBrowser browser) : IDisposable
    {
        private UiWindow? _window = window;
        private UiFileBrowser? _browser = browser;
        internal bool IsStarted { get; private set; }
        internal UiFileBrowser? Browser => _browser;

        internal void MountManually()
        {
            UiWindow owner = _window ?? throw new ObjectDisposedException(nameof(UiFileBrowserMount));
            owner._fileBrowserMount = this;
            try
            {
                Start(owner);
                _browser!.StartEmbeddedMount(owner);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void ReserveAutomatic()
        {
            UiWindow owner = _window ?? throw new ObjectDisposedException(nameof(UiFileBrowserMount));
            owner._fileBrowserMount = this;
            try
            {
                _browser!.ReserveEmbeddedMount(owner);
                if (owner._coordinator is not null)
                {
                    UiPostHandle? posts = owner._posts;
                    if (posts is null || !posts.TryPost(StartReserved))
                        throw new InvalidOperationException("The window could not queue the file-browser start.");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void StartReserved()
        {
            UiWindow? owner = _window;
            UiFileBrowser? browser = _browser;
            if (owner is null || browser is null || !ReferenceEquals(owner._fileBrowserMount, this) ||
                owner._state != UiWindowState.Open || owner._context.IsRetained || owner._interactionsStopped ||
                owner._coordinator is null || !IsFileBrowserInRoot(browser, owner.Content.Root) ||
                !IsAttachedSubtree(browser, owner._ownerThread)) return;
            try
            {
                Start(owner);
                browser.StartReservedEmbeddedMount(owner);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Start(UiWindow owner)
        {
            owner.VerifyOwnerThread();
            if (!ReferenceEquals(owner._fileBrowserMount, this) || !ReferenceEquals(_window, owner) ||
                _browser is not { } browser || owner._coordinator is null || IsStarted ||
                !IsFileBrowserInRoot(browser, owner.Content.Root)) return;
            IsStarted = true;
            owner._fileBrowserIcons ??= new UiWindowFileBrowserIcons(owner);
            browser.RowsChanged += RefreshIcons;
            RefreshIcons();
        }

        internal void RefreshIcons() => _window?._fileBrowserIcons?.Refresh(this);

        private void Retire(UiWindow owner)
        {
            if (!ReferenceEquals(_window, owner) || !ReferenceEquals(owner._fileBrowserMount, this)) return;
            owner._fileBrowserIcons?.Retire(this);
            owner._fileBrowserMount = null;
            if (_browser is { } browser)
            {
                browser.RowsChanged -= RefreshIcons;
                browser.RetireEmbeddedMount(owner);
            }
            Clear();
        }

        public void Dispose()
        {
            UiWindow? owner = _window;
            if (owner is null) return;
            if (owner._ownerThread != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("File-browser mounts are owner-thread-only.");
            Retire(owner);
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
        private DecodedRasterImage? _folder;
        private bool _folderReady;
        private bool _folderPending;
        private bool _closed;

        internal UiWindowFileBrowserIcons(UiWindow window)
        {
            _window = window;
            _posts = window.Posts;
            if (window._rendering.Factory.SupportsRasterImages)
                _session = (window._native as IUiNativeFileIconSource)?.CreateFileIconSession();
        }

        internal void Refresh(UiFileBrowserMount mount)
        {
            if (_closed || !ReferenceEquals(_window._fileBrowserMount, mount) || mount.Browser is not { } browser)
                return;
            if (!IsFileBrowserInRoot(browser, _window.Content.Root)) return;
            browser.RefreshIcons(() => GetFolderIcon(mount), extension => GetFileIcon(mount, extension));
        }

        private DecodedRasterImage? GetFolderIcon(UiFileBrowserMount mount)
        {
            if (_folderReady) return _folder;
            RequestFolder(mount);
            return null;
        }

        private DecodedRasterImage? GetFileIcon(UiFileBrowserMount mount, string extension)
        {
            if (_files.TryGetValue(extension, out DecodedRasterImage? image)) return image;
            if (!_pending.Contains(extension) && _files.Count + _pending.Count < ExtensionLimit && _session is not null)
                RequestFile(mount, extension);
            return null;
        }

        private void RequestFolder(UiFileBrowserMount mount)
        {
            if (_folderReady || _folderPending || _session is null) return;
            _folderPending = true;
            _session.RequestFolderIcon(image => _posts.TryPost(() => CompleteFolder(mount, image)));
        }

        private void CompleteFolder(UiFileBrowserMount expectedMount, DecodedRasterImage? image)
        {
            if (!IsCurrentIconWork(expectedMount)) return;
            _folderPending = false;
            _folderReady = true;
            _folder = image;
            UiFileBrowser browser = expectedMount.Browser!;
            browser.ApplyFolderIcon(image);
        }

        private void RequestFile(UiFileBrowserMount mount, string extension)
        {
            _pending.Add(extension);
            _session!.RequestFileIcon(extension, image => _posts.TryPost(() => CompleteFile(mount, extension, image)));
        }

        private void CompleteFile(UiFileBrowserMount expectedMount, string extension, DecodedRasterImage? image)
        {
            if (!IsCurrentIconWork(expectedMount)) return;
            _pending.Remove(extension);
            _files[extension] = image;
            UiFileBrowser browser = expectedMount.Browser!;
            browser.ApplyFileIcon(extension, image);
        }

        internal void Retire(UiFileBrowserMount mount)
        {
            if (!ReferenceEquals(_window._fileBrowserMount, mount)) return;
            _pending.Clear();
            _folderPending = false;
        }

        private bool IsCurrentIconWork(UiFileBrowserMount mount) => !_closed &&
            ReferenceEquals(_window._fileBrowserMount, mount) && mount.Browser is { } browser &&
            IsFileBrowserInRoot(browser, _window.Content.Root);

        internal void WindowClosed()
        {
            if (_closed) return;
            _closed = true;
            _session?.Dispose();
            _files.Clear();
            _pending.Clear();
        }
    }
}
