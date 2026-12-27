using System.Runtime.ExceptionServices;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

/// <summary>An app-owned Win32 window with a Gubb-drawn frame for applications that render their own content.</summary>
public sealed class Win32GameWindow : IDisposable
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly Win32NativeContext _context;
    private readonly Win32GameWindowClient _client;
    private Win32NativeWindow? _native;
    private bool _disposed;

    private Win32GameWindow(Win32NativeContext context, Win32GameWindowClient client)
    {
        _context = context;
        _client = client;
    }

    /// <summary>Creates and shows an app-owned Gubb-drawn Win32 window for direct rendering.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="width">The initial client width in logical units.</param>
    /// <param name="height">The initial client height in logical units.</param>
    /// <returns>The owner-thread-bound window wrapper.</returns>
    /// <exception cref="ArgumentException"><paramref name="title"/> is null, empty, or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is not positive and finite.</exception>
    /// <exception cref="AggregateException">Opening the window fails and disposing its context also fails.</exception>
    /// <remarks>The wrapper owns its native context and window. Create graphics resources from the borrowed handles and destroy those resources before disposing the wrapper. The ordinary GDI UI route does not imply GDI support for this direct-render window.</remarks>
    public static Win32GameWindow Create(string title, double width, double height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive and finite.");
        if (!double.IsFinite(height) || height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive and finite.");
        return OwnedWindowOpening.CreateAndOpen(
            () =>
            {
                var context = new Win32NativeContext();
                var client = new Win32GameWindowClient(title, width, height);
                var window = new Win32GameWindow(context, client);
                return (Context: context, Client: client, Window: window);
            },
            state =>
            {
                state.Context.Open(state.Client);
                state.Window._native = state.Client.Native;
                return state.Window;
            },
            state => state.Context.Dispose(),
            "Opening the Win32 game window and disposing its context both failed.");
    }

    /// <summary>The borrowed Win32 module handle used to create this window.</summary>
    public nint HInstance { get { Verify(); return _native?.Instance ?? 0; } }

    /// <summary>The borrowed HWND. The caller must destroy any graphics surface before disposing this window.</summary>
    public nint Hwnd { get { Verify(); return _native?.Handle ?? 0; } }

    /// <summary>Gets whether the native window is maximised.</summary>
    public bool IsMaximised { get { Verify(); return _native?.IsMaximised == true; } }
    /// <summary>Gets whether the native message loop has received a close request.</summary>
    public bool CloseRequested { get { Verify(); return _client.CloseRequested; } }

    /// <summary>Gets whether the native window currently has a drawable client surface.</summary>
    /// <remarks>This reports surface availability, not whether a renderer has a frame ready to present.</remarks>
    public bool IsDrawable { get { Verify(); return _native?.HasDrawableSurface == true; } }

    /// <summary>Requests the window enter or leave the maximised state.</summary>
    public void RequestMaximised(bool value)
    {
        Verify();
        _native?.RequestMaximised(value);
    }

    /// <summary>Dispatches up to <paramref name="maximumMessages"/> queued Win32 messages; returns false after a close request or WM_QUIT.</summary>
    /// <param name="maximumMessages">Maximum number of messages to dispatch in this call; must be at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumMessages"/> is less than 1.</exception>
    public bool PumpEvents(int maximumMessages = 64)
    {
        Verify();
        if (_client.CloseRequested) return false;
        _context.PumpGameEvents(maximumMessages, out bool quitRequested);
        if (quitRequested) _client.OnCloseRequest();
        _client.ThrowIfCallbackFailed();
        return !CloseRequested;
    }

    /// <summary>Reads coherent frame and content geometry, or null while minimised or otherwise not drawable.</summary>
    public GameWindowFrame? ReadFrame()
    {
        Verify();
        UiGeometrySnapshot? geometry = _native?.ReadGameGeometry();
        return geometry is null ? null : new GameWindowFrame(geometry, _client.GeometryRevision);
    }

    /// <summary>Reads a queued non-repeat key press. The queue keeps at most 64 presses and drops the oldest when full.</summary>
    /// <param name="keyPress">Receives the next key press, or the default value when the queue is empty.</param>
    /// <returns>true when a key press was available.</returns>
    public bool TryReadKeyPress(out Win32KeyPress keyPress)
    {
        Verify();
        return _client.TryReadKeyPress(out keyPress);
    }

    /// <summary>Closes the native window and disposes its context on the creating thread.</summary>
    /// <remarks>If native cleanup remains pending, a later call retries it. Dispose graphics resources created from <see cref="Hwnd"/> first.</remarks>
    /// <exception cref="InvalidOperationException">The call is not made on the creating thread.</exception>
    /// <exception cref="AggregateException">More than one native cleanup operation fails.</exception>
    public void Dispose()
    {
        if (_disposed)
        {
            if (!_context.HasPendingCleanup) return;
            VerifyOwnerThread();
            _context.Dispose();
            return;
        }
        VerifyOwnerThread();
        _disposed = true;
        _native = null;
        _context.Dispose();
    }

    private void Verify()
    {
        VerifyOwnerThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void VerifyOwnerThread()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("A Win32 game window is owner-thread-only.");
    }
}

internal sealed class Win32GameWindowClient : IUiNativeWindowClient, IUiDirectFrameInput
{
    private ExceptionDispatchInfo? _failure;
    private UiNativeGeometryObservation? _lastGeometry;
    private readonly Queue<Win32KeyPress> _keyPresses = new();
    private long _geometryRevision;
    private const int MaximumPendingKeyPresses = 64;

    internal Win32GameWindowClient(string title, double width, double height)
    {
        CreationOptions = new UiWindowOptions(title, width, height, Frame: UiFrameMode.GubbDrawn);
        Title = title;
    }

    internal Win32NativeWindow? Native { get; private set; }
    internal bool CloseRequested { get; private set; }
    internal long GeometryRevision => _geometryRevision;
    public UiWindowOptions CreationOptions { get; }
    public string Title { get; }
    public bool IsOpen => Native is not null;
    public UiWindow? OrdinaryWindow => null;
    public IUiDirectFrameInput? DirectFrameInput => this;

    public void ValidateNativeTarget(UiNativeTargetKind kind)
    {
        if (kind != UiNativeTargetKind.Win32) throw new NotSupportedException("Win32GameWindow requires a Win32 native target.");
    }

    public void Initialise(IUiNativeWindow native) => Native = native as Win32NativeWindow ??
        throw new InvalidOperationException("Win32GameWindow requires the Win32 native window implementation.");
    public void Show() => Native?.Show();
    public UiPaintOutcome Paint(UiNativePaintTarget? target = null) =>
        IsOpen && !CloseRequested ? UiPaintOutcome.Skipped : UiPaintOutcome.Terminal;
    public void OnGeometryChanged() { }
    public void OnCloseRequest() => CloseRequested = true;
    public void BeginNativeOperation() { }
    public void EndNativeOperation() { }
    public void RunPosted(Action action) => action();
    public void CaptureNativeFailure(Exception error) => _failure ??= ExceptionDispatchInfo.Capture(error);
    public void ThrowIfCallbackFailed() => _failure?.Throw();

    public void ObserveNativeGeometry(UiGeometrySnapshot? geometry)
    {
        if (geometry is null) return;
        var next = new UiNativeGeometryObservation(true, geometry.SurfaceBounds, geometry.Public.ContentBounds,
            geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.Public.Scale,
            geometry.PixelWidth, geometry.PixelHeight, _geometryRevision);
        if (_lastGeometry is { } previous && (previous with { Revision = 0 }) == (next with { Revision = 0 })) return;
        _geometryRevision++;
        _lastGeometry = next with { Revision = _geometryRevision };
    }

    public void PointerPressed(double contentX, double contentY) { }
    public void ActivationChanged(bool active) { }
    public void SpacePressed() { }
    public void SpaceReleased() { }
    public void CancelInput() { }
    internal void QueueKeyPress(Win32KeyPress keyPress)
    {
        if (_keyPresses.Count == MaximumPendingKeyPresses) _keyPresses.Dequeue();
        _keyPresses.Enqueue(keyPress);
    }

    internal bool TryReadKeyPress(out Win32KeyPress keyPress)
    {
        if (_keyPresses.TryDequeue(out keyPress)) return true;
        keyPress = default;
        return false;
    }
}
