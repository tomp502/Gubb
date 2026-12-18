using Gubb.Assets;
using Gubb.Hosting;

namespace Gubb.Designer;

internal sealed class DesignerFileIconAttachment : IDisposable
{
    private const int ExtensionLimit = 64;

    private readonly UiPostHandle _posts;
    private readonly Dictionary<string, IconImage?> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Action<IconImage?>> _fileCallbacks = new(StringComparer.OrdinalIgnoreCase);
    private UiWindow? _window;
    private IUiNativeFileIconSession? _session;
    private bool _sessionCreationFailed;
    private Action<IconImage?>? _folderCallback;
    private bool _folderPending;
    private IconImage? _folder;
    private bool _folderReady;

    internal DesignerFileIconAttachment(UiWindow window)
    {
        window.VerifyFileIconAccess();
        _window = window;
        _posts = window.Posts;
        window.Closing += OnWindowClosing;
    }

    internal IconImage? GetFolder()
    {
        VerifyActiveWindow();
        return _folderReady ? _folder : null;
    }

    internal IconImage? GetFile(string extension)
    {
        VerifyActiveWindow();
        return _files.TryGetValue(extension, out IconImage? image) ? image : null;
    }

    internal void RequestFolder(Action<IconImage?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        UiWindow window = VerifyActiveWindow();
        if (_folderReady)
        {
            completed(_folder);
            return;
        }
        if (_folderPending)
        {
            _folderCallback = completed;
            return;
        }
        IUiNativeFileIconSession? session = EnsureSession(window);
        if (session is null)
        {
            _folderReady = true;
            completed(null);
            return;
        }

        _folderCallback = completed;
        _folderPending = true;
        try { window.RequestNativeFolderIcon(session, image => PostFolderResult(window, session, image)); }
        catch { CompleteFolder(window, session, image: null); }
    }

    internal void RequestFile(string extension, Action<IconImage?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        UiWindow window = VerifyActiveWindow();
        if (_files.TryGetValue(extension, out IconImage? cached))
        {
            completed(cached);
            return;
        }
        if (_pendingFiles.Contains(extension))
        {
            _fileCallbacks[extension] = completed;
            return;
        }
        if (_files.Count + _pendingFiles.Count >= ExtensionLimit)
        {
            completed(null);
            return;
        }
        IUiNativeFileIconSession? session = EnsureSession(window);
        if (session is null)
        {
            if (_files.Count < ExtensionLimit) _files[extension] = null;
            completed(null);
            return;
        }

        _fileCallbacks[extension] = completed;
        _pendingFiles.Add(extension);
        try { window.RequestNativeFileIcon(session, extension, image => PostFileResult(window, session, extension, image)); }
        catch { CompleteFile(window, session, extension, image: null); }
    }

    internal void ClearPendingCallbacks(bool documentChanged = false)
    {
        VerifyActiveWindow();
        _folderCallback = null;
        _fileCallbacks.Clear();
        if (!documentChanged || !_sessionCreationFailed) return;
        _sessionCreationFailed = false;
        _files.Clear();
        _folder = null;
        _folderReady = false;
    }

    public void Dispose()
    {
        UiWindow? window = _window;
        if (window is null) return;
        window.VerifyFileIconOwnerThread();
        _window = null;
        IUiNativeFileIconSession? retired = _session;
        _session = null;
        _folderCallback = null;
        _fileCallbacks.Clear();
        _pendingFiles.Clear();
        _folderPending = false;
        _files.Clear();
        _folder = null;
        _folderReady = false;
        window.Closing -= OnWindowClosing;
        retired?.Dispose();
    }

    private UiWindow VerifyActiveWindow()
    {
        UiWindow window = _window ?? throw new ObjectDisposedException(nameof(DesignerFileIconAttachment));
        window.VerifyFileIconAccess();
        return window;
    }

    private IUiNativeFileIconSession? EnsureSession(UiWindow window)
    {
        if (_session is { } current) return current;
        if (_sessionCreationFailed) return null;
        try
        {
            _session = window.CreateNativeFileIconSession();
            if (_session is null) _sessionCreationFailed = true;
            return _session;
        }
        catch
        {
            _sessionCreationFailed = true;
            return null;
        }
    }

    private void OnWindowClosing(object? sender, EventArgs args) => Dispose();

    private void PostFolderResult(UiWindow window, IUiNativeFileIconSession session, IconImage? image)
    {
        try { _posts.TryPost(() => CompleteFolder(window, session, image)); }
        catch { }
    }

    private void CompleteFolder(UiWindow window, IUiNativeFileIconSession session, IconImage? image)
    {
        if (!IsCurrent(window, session) || !_folderPending) return;
        _folderPending = false;
        _folder = image;
        _folderReady = true;
        Action<IconImage?>? callback = _folderCallback;
        _folderCallback = null;
        if (callback is not null && IsCurrent(window, session)) callback(_folder);
    }

    private void PostFileResult(UiWindow window, IUiNativeFileIconSession session, string extension,
        IconImage? image)
    {
        try { _posts.TryPost(() => CompleteFile(window, session, extension, image)); }
        catch { }
    }

    private void CompleteFile(UiWindow window, IUiNativeFileIconSession session, string extension,
        IconImage? image)
    {
        if (!IsCurrent(window, session) || !_pendingFiles.Remove(extension)) return;
        IconImage? wrapped = image;
        _files[extension] = wrapped;
        if (!_fileCallbacks.Remove(extension, out Action<IconImage?>? callback)) return;
        if (IsCurrent(window, session)) callback(wrapped);
    }

    private bool IsCurrent(UiWindow window, IUiNativeFileIconSession session) =>
        ReferenceEquals(_window, window) && ReferenceEquals(_session, session) &&
        window.IsCurrentNativeFileIconSession(session);

}
