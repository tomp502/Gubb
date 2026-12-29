using System.ComponentModel;
using Gubb.Assets;

namespace Gubb.Controls;

public static partial class UiBinding
{
    /// <summary>Loads previews for a generated one-way image path binding on the current UI context.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IDisposable BindImagePathOwned<TSource>(Image target, TSource source, string propertyName,
        Func<TSource, string?> getPath, Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        target.VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        var context = SynchronizationContext.Current;
        if (context is null || context.GetType() == typeof(SynchronizationContext))
        {
            var error = new InvalidOperationException(
                "A photo path requires a UI synchronisation context. Bind a decoded RasterImage for a detached view.");
            reporter?.Rethrow(error, UiBindingFaultDirection.Setup);
            throw error;
        }

        var binding = new ImagePathBinding(context, ownerCurrent, reporter);
        return Start(binding, () =>
        {
            binding.Retirement = target.RegisterBeforeDisposeCallback(binding.Dispose);
            binding.Subscription = BindOneWayOwned(target, source, propertyName, getPath,
                binding.SetPath, ownerCurrent, onFault);
        });
    }

    private sealed class ImagePathBinding : IDisposable
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private SynchronizationContext? _context;
        private Func<bool>? _ownerCurrent;
        private UiBindingFaultReporter? _reporter;
        private PreviewRequest? _current;
        internal IDisposable? Subscription;
        internal IDisposable? Retirement;

        internal ImagePathBinding(SynchronizationContext context, Func<bool> ownerCurrent, UiBindingFaultReporter? reporter)
        {
            _context = context;
            _ownerCurrent = ownerCurrent;
            _reporter = reporter;
        }

        internal void SetPath(Image image, string? path)
        {
            if (_context is not { } context) return;
            if (_current is not null && _current.Path == path) return;

            _current?.Cancel();
            PreviewRequest? request = string.IsNullOrEmpty(path) ? null : new PreviewRequest(path);
            _current = request;
            image.Source = null;
            if (request is null || !ReferenceEquals(request, _current)) return;

            request.Start(context, (preview, error) =>
            {
                VerifyThread();
                if (!ReferenceEquals(request, _current) || image.IsDisposed) return;
                if (_ownerCurrent?.Invoke() != true) return;
                if (error is not null)
                    _reporter?.Report(error, UiBindingFaultDirection.ModelToTarget);
                else
                    image.Source = preview;
            });
        }

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _thread)
                throw new InvalidOperationException("Access an image binding on its creating UI thread.");
        }

        public void Dispose()
        {
            VerifyThread();
            _context = null;
            _ownerCurrent = null;
            _reporter = null;
            _current?.Cancel();
            _current = null;
            Retirement?.Dispose();
            Retirement = null;
            IDisposable? subscription = Subscription;
            Subscription = null;
            subscription?.Dispose();
        }
    }

    private sealed class PreviewRequest(string path)
    {
        private readonly CancellationTokenSource _cancellation = new();
        private Action<RasterImage?, Exception?>? _deliver;

        internal string Path { get; } = path;

        internal void Cancel()
        {
            // A stopped window can discard a post. Release the editor and its model here.
            _deliver = null;
            _cancellation.Cancel();
            _cancellation.Dispose();
        }

        internal void Start(SynchronizationContext context, Action<RasterImage?, Exception?> deliver)
        {
            _deliver = deliver;
            _ = LoadAsync(context, _cancellation.Token);
        }

        private async Task LoadAsync(SynchronizationContext context, CancellationToken cancellation)
        {
            RasterImage? preview = null;
            Exception? failure = null;
            try
            {
                bool networkPath = Path.StartsWith(@"\\", StringComparison.Ordinal) || Path.StartsWith("//", StringComparison.Ordinal);
                bool absoluteUri = !System.IO.Path.IsPathFullyQualified(Path) && Uri.TryCreate(Path, UriKind.Absolute, out _);
                if (networkPath || absoluteUri)
                    throw new ArgumentException("An image preview needs a local file name.");

                string file = System.IO.Path.GetFullPath(Path, AppContext.BaseDirectory);
                preview = await RasterImage.LoadPreviewAsync(file, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                failure = error;
            }

            if (cancellation.IsCancellationRequested)
                return;

            try
            {
                context.Post(_ =>
                {
                    var apply = _deliver;
                    _deliver = null;
                    apply?.Invoke(preview, failure);
                }, null);
            }
            catch (Exception error)
            {
                // The UI queue could not wake its owner. A worker cannot report to application code.
                System.Diagnostics.Trace.TraceError("Could not deliver the image preview: {0}", error);
            }
        }
    }
}
