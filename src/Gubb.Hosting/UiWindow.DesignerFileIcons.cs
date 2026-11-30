using Gubb.Assets;
using Gubb.Controls;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private DesignerFileIconAttachment? _designerFileIcons;

    internal DesignerFileIconAttachment AttachDesignerFileIcons()
    {
        VerifyOpen();
        return _designerFileIcons ??= new DesignerFileIconAttachment(this);
    }

    internal sealed class DesignerFileIconAttachment : IDisposable
    {
        private const int ExtensionLimit = 64;
        private static readonly RasterImage FileFallback = RasterImage.FromDecoded(
            ListBoxRowDecorationImages.Get(ListBoxRowDecorationKind.File));
        private static readonly RasterImage FolderFallback = RasterImage.FromDecoded(
            ListBoxRowDecorationImages.Get(ListBoxRowDecorationKind.Folder));

        private readonly UiPostHandle _posts;
        private readonly IUiNativeWindow? _nativeWindow;
        private readonly IUiNativeFileIconSource? _iconSource;
        private IUiNativeFileIconSession? _session;
        private bool _sessionCreationFailed;
        private readonly Dictionary<string, RasterImage?> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Action<RasterImage>>> _fileCallbacks = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Action<RasterImage>> _folderCallbacks = [];
        private UiWindow? _window;
        private long? _pendingFolderGeneration;
        private long _generation = 1;
        private RasterImage? _folder;
        private bool _folderReady;

        internal DesignerFileIconAttachment(UiWindow window)
        {
            _window = window;
            _posts = window.Posts;
            _nativeWindow = window._native;
            if (window._rendering.Factory.SupportsRasterImages)
                _iconSource = _nativeWindow as IUiNativeFileIconSource;
            window.Closing += OnWindowClosing;
        }

        internal RasterImage GetFolder()
        {
            VerifyActiveWindow();
            return _folderReady ? _folder ?? FolderFallback : FolderFallback;
        }

        internal RasterImage GetFile(string? extension)
        {
            VerifyActiveWindow();
            return NormalizeExtension(extension) is { } key &&
                _files.TryGetValue(key, out RasterImage? image) && image is not null ? image : FileFallback;
        }

        internal void RequestFolder(Action<RasterImage> completed)
        {
            ArgumentNullException.ThrowIfNull(completed);
            UiWindow window = VerifyActiveWindow();
            if (_folderReady)
            {
                completed(_folder ?? FolderFallback);
                return;
            }
            if (_pendingFolderGeneration.HasValue)
            {
                _folderCallbacks.Add(completed);
                return;
            }
            IUiNativeFileIconSession? session = EnsureSession(window);
            if (session is null)
            {
                _folderReady = true;
                completed(FolderFallback);
                return;
            }

            long generation = _generation;
            _folderCallbacks.Add(completed);
            StartFolderRequest(window, session, generation);
        }

        internal void RequestFile(string? extension, Action<RasterImage> completed)
        {
            ArgumentNullException.ThrowIfNull(completed);
            UiWindow window = VerifyActiveWindow();
            string? key = NormalizeExtension(extension);
            if (key is null)
            {
                completed(FileFallback);
                return;
            }
            if (_files.TryGetValue(key, out RasterImage? cached))
            {
                completed(cached ?? FileFallback);
                return;
            }
            if (_pendingFiles.ContainsKey(key))
            {
                if (!_fileCallbacks.TryGetValue(key, out List<Action<RasterImage>>? callbacks))
                    _fileCallbacks.Add(key, callbacks = []);
                callbacks.Add(completed);
                return;
            }
            if (_files.Count + _pendingFiles.Count >= ExtensionLimit)
            {
                completed(FileFallback);
                return;
            }
            IUiNativeFileIconSession? session = EnsureSession(window);
            if (session is null)
            {
                if (_files.Count < ExtensionLimit) _files[key] = null;
                completed(FileFallback);
                return;
            }

            long generation = _generation;
            _fileCallbacks.Add(key, [completed]);
            StartFileRequest(window, session, generation, key);
        }

        internal void ResetForDocument()
        {
            VerifyActiveWindow();
            unchecked { _generation++; }
            _folderCallbacks.Clear();
            _fileCallbacks.Clear();
            _pendingFiles.Clear();
            _pendingFolderGeneration = null;
            IUiNativeFileIconSession? retired = _session;
            _session = null;
            _sessionCreationFailed = false;
            retired?.Dispose();
        }

        public void Dispose()
        {
            UiWindow? window = _window;
            if (window is null) return;
            window.VerifyOwnerThread();
            _window = null;
            unchecked { _generation++; }
            IUiNativeFileIconSession? retired = _session;
            _session = null;
            _folderCallbacks.Clear();
            _fileCallbacks.Clear();
            _pendingFiles.Clear();
            _pendingFolderGeneration = null;
            _files.Clear();
            _folder = null;
            _folderReady = false;
            window.Closing -= OnWindowClosing;
            if (ReferenceEquals(window._designerFileIcons, this)) window._designerFileIcons = null;
            retired?.Dispose();
        }

        private UiWindow VerifyActiveWindow()
        {
            UiWindow window = _window ?? throw new ObjectDisposedException(nameof(DesignerFileIconAttachment));
            window.VerifyOpen();
            return window;
        }

        private IUiNativeFileIconSession? EnsureSession(UiWindow window)
        {
            if (_session is { } current) return current;
            if (_sessionCreationFailed || _iconSource is null ||
                !ReferenceEquals(window._native, _nativeWindow) || window._state != UiWindowState.Open) return null;
            try { return _session = _iconSource.CreateFileIconSession(); }
            catch
            {
                _sessionCreationFailed = true;
                return null;
            }
        }

        private void OnWindowClosing(object? sender, EventArgs args) => Dispose();

        private void PostFolderResult(UiWindow window, IUiNativeFileIconSession session, long generation,
            DecodedRasterImage? image)
        {
            try { _posts.TryPost(() => CompleteFolder(window, session, generation, image)); }
            catch { }
        }

        private void StartFolderRequest(UiWindow window, IUiNativeFileIconSession session, long generation)
        {
            _pendingFolderGeneration = generation;
            try { session.RequestFolderIcon(image => PostFolderResult(window, session, generation, image)); }
            catch { CompleteFolder(window, session, generation, image: null); }
        }

        private void CompleteFolder(UiWindow window, IUiNativeFileIconSession session, long generation,
            DecodedRasterImage? image)
        {
            if (!IsCurrent(window, session, generation) || _pendingFolderGeneration != generation) return;
            _pendingFolderGeneration = null;
            _folder = Wrap(image);
            _folderReady = true;
            Action<RasterImage>[] callbacks = _folderCallbacks.ToArray();
            _folderCallbacks.Clear();
            Invoke(callbacks, _folder ?? FolderFallback, window, session, generation);
        }

        private void PostFileResult(UiWindow window, IUiNativeFileIconSession session, long generation,
            string extension, DecodedRasterImage? image)
        {
            try { _posts.TryPost(() => CompleteFile(window, session, generation, extension, image)); }
            catch { }
        }

        private void CompleteFile(UiWindow window, IUiNativeFileIconSession session, long generation,
            string extension, DecodedRasterImage? image)
        {
            if (!IsCurrent(window, session, generation) ||
                !_pendingFiles.TryGetValue(extension, out long pendingGeneration) || pendingGeneration != generation) return;
            _pendingFiles.Remove(extension);
            RasterImage? wrapped = Wrap(image);
            _files[extension] = wrapped;
            if (!_fileCallbacks.Remove(extension, out List<Action<RasterImage>>? callbacks)) return;
            Invoke(callbacks, wrapped ?? FileFallback, window, session, generation);
        }

        private void StartFileRequest(UiWindow window, IUiNativeFileIconSession session, long generation,
            string extension)
        {
            _pendingFiles[extension] = generation;
            try { session.RequestFileIcon(extension, image => PostFileResult(window, session, generation, extension, image)); }
            catch { CompleteFile(window, session, generation, extension, image: null); }
        }

        private bool IsCurrent(UiWindow window, IUiNativeFileIconSession session, long generation) =>
            _window is not null && ReferenceEquals(_window, window) &&
            ReferenceEquals(window._designerFileIcons, this) && window._state == UiWindowState.Open &&
            ReferenceEquals(window._native, _nativeWindow) && ReferenceEquals(_session, session) &&
            generation == _generation;

        private static RasterImage? Wrap(DecodedRasterImage? image)
        {
            if (image is null) return null;
            try { return RasterImage.FromDecoded(image); }
            catch (ArgumentException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (OverflowException) { return null; }
        }

        private static string? NormalizeExtension(string? extension)
        {
            if (string.IsNullOrWhiteSpace(extension)) return null;
            string value = extension.Trim();
            if (value.Length is < 2 or > 64 || value[0] != '.') return null;
            for (int i = 1; i < value.Length; i++)
            {
                char c = value[i];
                if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-')) return null;
            }
            return value.ToLowerInvariant();
        }

        private void Invoke(IEnumerable<Action<RasterImage>> callbacks, RasterImage image, UiWindow window,
            IUiNativeFileIconSession session, long generation)
        {
            foreach (Action<RasterImage> callback in callbacks)
            {
                if (!IsCurrent(window, session, generation)) return;
                callback(image);
            }
        }
    }
}
