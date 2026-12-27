using System.Runtime.ExceptionServices;
using Gubb.Hosting;
using Gubb.Platform.Wayland;

namespace Gubb.Hosting.Wayland;

/// <summary>Selects a requested decoration mode for a direct-rendering Wayland toplevel.</summary>
/// <remarks>Wayland clients request decoration modes; the compositor reports the effective mode later.</remarks>
public enum WaylandGameWindowFrameMode
{
    /// <summary>Requests compositor-provided server-side decorations.</summary>
    Native,
    /// <summary>Requests client-side decoration so the application can draw its own frame.</summary>
    GubbDrawn,
    /// <summary>Requests client-side decoration without Gubb frame artwork.</summary>
    Frameless
}

/// <summary>Initial title, application ID, size and requested frame for a direct-rendering Wayland window.</summary>
/// <param name="Title">The initial toplevel title.</param>
/// <param name="AppId">The Wayland application ID.</param>
/// <param name="Width">The requested initial width in logical pixels.</param>
/// <param name="Height">The requested initial height in logical pixels.</param>
/// <param name="Frame">The requested frame mode; the compositor may reject it.</param>
public sealed record WaylandGameWindowOptions(string Title, string AppId, int Width, int Height,
    WaylandGameWindowFrameMode Frame);

/// <summary>An app-owned Wayland toplevel for applications that render their own surface.</summary>
public sealed class WaylandGameWindow : IDisposable
{
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly WaylandNativeContext context;
    private readonly WaylandGameWindowClient client;
    private WaylandNativeWindow? native;
    private bool disposed;

    private WaylandGameWindow(WaylandNativeContext context, WaylandGameWindowClient client)
    {
        this.context = context;
        this.client = client;
    }

    /// <summary>Creates a Wayland context and opens an app-owned toplevel for direct rendering.</summary>
    /// <param name="options">The title, application ID, initial logical size and requested frame mode.</param>
    /// <returns>An owner-thread-bound wrapper after the initial configure and requested decoration mode are ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/>, its title, or its application ID is null.</exception>
    /// <exception cref="ArgumentException">A title or application ID is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is not positive or the frame mode is invalid.</exception>
    /// <exception cref="PlatformNotSupportedException">The process is not running on Linux.</exception>
    /// <exception cref="NotSupportedException">The requested native frame is unavailable or the compositor reports an incompatible decoration mode.</exception>
    /// <exception cref="TimeoutException">The compositor does not configure the window and requested decoration mode within ten seconds.</exception>
    /// <exception cref="AggregateException">Opening the window fails and disposing its context also fails.</exception>
    /// <remarks>The call waits for up to ten seconds for the compositor's initial configure and a compatible decoration mode. The wrapper owns the context and native window. Later configure events can change presentation readiness, which <see cref="CanPresent"/> reports.</remarks>
    public static WaylandGameWindow Create(WaylandGameWindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AppId);
        if (options.Width <= 0) throw new ArgumentOutOfRangeException(nameof(options.Width), "Width must be positive.");
        if (options.Height <= 0) throw new ArgumentOutOfRangeException(nameof(options.Height), "Height must be positive.");
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Wayland game hosting requires Linux and a Wayland compositor.");
        var uiFrame = options.Frame switch
        {
            WaylandGameWindowFrameMode.Native => UiFrameMode.Native,
            WaylandGameWindowFrameMode.GubbDrawn => UiFrameMode.GubbDrawn,
            WaylandGameWindowFrameMode.Frameless => UiFrameMode.Frameless,
            _ => throw new ArgumentOutOfRangeException(nameof(options.Frame))
        };
        return OwnedWindowOpening.CreateAndOpen(
            static () => new WaylandNativeContext(),
            context =>
            {
                try { WaylandGameWindowTraceSource.Log.Requested(options.Frame.ToString()); }
                catch { }
                if (options.Frame == WaylandGameWindowFrameMode.Native && context.DecorationManager == 0)
                    throw new NotSupportedException("Wayland frame mode Native is unavailable because the compositor does not advertise xdg-decoration.");
                var client = new WaylandGameWindowClient(options, uiFrame);
                var window = new WaylandGameWindow(context, client);
                window.native = context.OpenGame(client);
                return window;
            },
            static context => context.Dispose(),
            "Opening the Wayland game window and disposing its context both failed.");
    }

    /// <summary>Borrowed Wayland display and surface handles. Destroy graphics surfaces before disposing this window.</summary>
    public WaylandWindowHandles Handles { get { Verify(); return native is null ? default : new(context.Display, native.Surface); } }

    /// <summary>Gets whether the current configured geometry and frame mode permit presenting a frame.</summary>
    public bool CanPresent { get { Verify(); return !client.CloseRequested && native?.CanPresent == true && client.Ready; } }
    /// <summary>Gets the maximised state most recently reported by the compositor.</summary>
    public bool IsMaximised { get { Verify(); return native?.IsMaximised == true; } }

    /// <summary>Dispatches Wayland events on the creating thread, waiting up to the supplied time.</summary>
    /// <param name="waitMs">Maximum wait in milliseconds; -1 waits without a timeout and 0 polls.</param>
    /// <returns>false when the window has received a close request.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="waitMs"/> is less than -1.</exception>
    /// <exception cref="InvalidOperationException">A frame is prepared but has not been completed, or a native callback failed.</exception>
    public bool PumpEvents(int waitMs)
    {
        Verify();
        if (waitMs < -1) throw new ArgumentOutOfRangeException(nameof(waitMs));
        if (client.HasPreparedFrame)
            throw new InvalidOperationException("Complete the prepared Wayland game frame before pumping events.");
        if (client.CloseRequested) return false;
        context.PumpGameEvents(native?.BoundGameWait(waitMs) ?? waitMs);
        client.ThrowIfCallbackFailed();
        return !client.CloseRequested;
    }

    /// <summary>Reads coherent content geometry. A new frame object is issued for every accepted xdg configure.</summary>
    public GameWindowFrame? ReadFrame()
    {
        Verify();
        UiGeometrySnapshot? geometry = native?.ReadGeometry();
        return geometry is null || native is null || !client.Ready || client.CloseRequested ? null : client.ReadFrame(geometry, native.ConfigureGeneration);
    }

    /// <summary>Arms one frame callback for this current geometry snapshot. Returns false for a stale or unavailable frame.</summary>
    /// <param name="frame">The frame previously returned by <see cref="ReadFrame"/>.</param>
    /// <returns>true when the exact current frame is prepared for presentation.</returns>
    public bool PrepareFrame(GameWindowFrame frame)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(frame);
        if (native is null || client.CloseRequested || !client.Ready || !native.CanPresent || client.HasPreparedFrame) return false;
        return native.PrepareGameFrame(frame);
    }

    /// <summary>Completes preparation for this frame after the renderer's presentation attempt.</summary>
    /// <param name="frame">The frame previously accepted by <see cref="PrepareFrame"/>.</param>
    /// <param name="presentQueued">true when the renderer queued presentation; false when it abandoned the prepared frame.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The frame was not prepared or the window is not configured.</exception>
    public void CompleteFrame(GameWindowFrame frame, bool presentQueued)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(frame);
        if (native is null) throw new InvalidOperationException("The Wayland game window is not configured.");
        native.CompleteGameFrame(frame, presentQueued);
        if (presentQueued) client.PublishPresentQueuedReceipt(frame);
    }

    /// <summary>Reads the next queued non-repeat key press.</summary>
    /// <param name="keyPress">Receives the key symbol and modifier state, or the default value when no key press is queued.</param>
    /// <returns>true when a key press was available.</returns>
    public bool TryReadKeyPress(out WaylandKeyPress keyPress)
    {
        Verify();
        return client.TryReadKeyPress(out keyPress);
    }

    /// <summary>Requests that the compositor maximise or restore the toplevel.</summary>
    /// <param name="value">true to request maximised state; false to request restoration.</param>
    /// <remarks>The compositor reports the resulting state in a later configure.</remarks>
    public void RequestMaximised(bool value)
    {
        Verify();
        native?.RequestMaximised(value);
    }

    /// <summary>Stops this window's event loop.</summary>
    /// <remarks>The native resources remain owned until <see cref="Dispose"/>.</remarks>
    public void RequestClose()
    {
        Verify();
        native?.RequestClose();
    }

    /// <summary>Closes the Wayland window and releases its context on the creating thread.</summary>
    /// <remarks>This calls <see cref="IDisposable.Dispose"/> on the owned context on the creating thread. Cleanup exceptions propagate to the caller.</remarks>
    /// <exception cref="InvalidOperationException">The call is not made on the creating thread.</exception>
    public void Dispose()
    {
        if (disposed) return;
        Verify();
        disposed = true;
        context.Dispose();
        native = null;
    }

    private void Verify()
    {
        if (ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("A Wayland game window is owner-thread-only.");
        ObjectDisposedException.ThrowIf(disposed, this);
    }
}

internal sealed class WaylandGameWindowClient : IUiNativeWindowClient, IUiDirectFrameInput
{
    private const int MaximumPendingKeyPresses = 64;
    private readonly WaylandGameWindowOptions options;
    private readonly WaylandGameWindowFrameMode requestedFrame;
    private readonly Queue<WaylandKeyPress> keyPresses = new();
    private ExceptionDispatchInfo? failure;
    private ExceptionDispatchInfo? terminalDecorationFailure;
    private UiNativeGeometryObservation? lastGeometry;
    private long geometryRevision;
    private long configureGeneration;
    private long issuedGeometryRevision = -1;
    private long issuedConfigureGeneration = -1;
    private GameWindowFrame? issuedFrame;
    private UiGeometrySnapshot? issuedGeometrySnapshot;
    private GameWindowFrame? preparedFrame;
    private bool decorationProtocolAvailable;
    private uint? configuredDecorationMode;
    private bool configured;
    private bool decorationReady;
    private (long Revision, long Configure)? lastPresentQueuedReceipt;

    internal WaylandGameWindowClient(WaylandGameWindowOptions options, UiFrameMode frame)
    {
        this.options = options;
        requestedFrame = options.Frame;
        CreationOptions = new UiWindowOptions(options.Title, options.Width, options.Height, Frame: frame);
        Title = options.Title;
    }

    internal WaylandNativeWindow? Native { get; private set; }
    internal string AppId => options.AppId;
    internal bool CloseRequested { get; private set; }
    internal bool HasPreparedFrame => preparedFrame is not null;
    internal bool Ready => configured && decorationReady && terminalDecorationFailure is null && !CloseRequested && Native?.IsDestroyed == false;
    public UiWindowOptions CreationOptions { get; }
    public string Title { get; }
    public bool IsOpen => Native is not null;
    public UiWindow? OrdinaryWindow => null;
    public IUiDirectFrameInput? DirectFrameInput => this;

    public void ValidateNativeTarget(UiNativeTargetKind kind)
    {
        if (kind != UiNativeTargetKind.Wayland) throw new NotSupportedException("WaylandGameWindow requires a Wayland native target.");
    }

    public void Initialise(IUiNativeWindow native) => Native = native as WaylandNativeWindow ??
        throw new InvalidOperationException("WaylandGameWindow requires the Wayland native window implementation.");
    public void Show() { }
    public UiPaintOutcome Paint(UiNativePaintTarget? target = null) =>
        IsOpen && !CloseRequested ? UiPaintOutcome.Skipped : UiPaintOutcome.Terminal;
    public void OnGeometryChanged() { }
    public void OnCloseRequest() => CloseRequested = true;
    public void BeginNativeOperation() { }
    public void EndNativeOperation() { }
    public void RunPosted(Action action) => action();
    public void CaptureNativeFailure(Exception error) => failure ??= ExceptionDispatchInfo.Capture(error);
    public void ThrowIfCallbackFailed()
    {
        terminalDecorationFailure?.Throw();
        failure?.Throw();
    }

    public void ObserveNativeGeometry(UiGeometrySnapshot? geometry)
    {
        if (geometry is null) return;
        var next = new UiNativeGeometryObservation(true, geometry.SurfaceBounds, geometry.Public.ContentBounds,
            geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.Public.Scale,
            geometry.PixelWidth, geometry.PixelHeight, geometryRevision);
        if (lastGeometry is { } previous && (previous with { Revision = 0 }) == (next with { Revision = 0 })) return;
        geometryRevision++;
        lastGeometry = next with { Revision = geometryRevision };
    }

    internal GameWindowFrame ReadFrame(UiGeometrySnapshot geometry, long generation)
    {
        if (issuedFrame is null || issuedGeometryRevision != geometryRevision || issuedConfigureGeneration != generation ||
            !Equals(issuedGeometrySnapshot, geometry))
        {
            issuedGeometryRevision = geometryRevision;
            issuedConfigureGeneration = generation;
            issuedFrame = new GameWindowFrame(geometry, geometryRevision);
            issuedGeometrySnapshot = geometry;
        }
        return issuedFrame;
    }

    internal bool IsCurrent(GameWindowFrame frame, long generation, UiGeometrySnapshot currentGeometry) => Ready &&
        ReferenceEquals(frame, issuedFrame) && frame.GeometryRevision == geometryRevision &&
        generation == issuedConfigureGeneration && Equals(currentGeometry, issuedGeometrySnapshot);
    internal bool IsPrepared(GameWindowFrame frame) => ReferenceEquals(preparedFrame, frame);
    internal void SetPrepared(GameWindowFrame? frame) => preparedFrame = frame;

    internal void ConfigureAccepted(long generation, uint? mode, bool protocolAvailable)
    {
        configureGeneration = generation;
        configured = true;
        decorationProtocolAvailable = protocolAvailable;
        configuredDecorationMode = mode;
        try
        {
            if (mode is not null || !protocolAvailable) ValidateMode(mode, protocolAvailable);
            UpdateReady();
        }
        catch (NotSupportedException error)
        {
            terminalDecorationFailure ??= ExceptionDispatchInfo.Capture(error);
            decorationReady = false;
        }
        issuedFrame = null;
        issuedGeometrySnapshot = null;
        issuedGeometryRevision = -1;
        issuedConfigureGeneration = -1;
        string configuredMode = !protocolAvailable ? "unadvertised" : mode switch { 1 => "ClientSide", 2 => "ServerSide", _ => "pending" };
        string effective = mode switch
        {
            2 => "Native",
            1 when requestedFrame == WaylandGameWindowFrameMode.Frameless => "Frameless",
            1 => "GubbDrawn",
            _ when !protocolAvailable && requestedFrame == WaylandGameWindowFrameMode.Frameless => "Frameless (zero Gubb chrome)",
            _ when !protocolAvailable => "GubbDrawn",
            _ => "pending"
        };
        try
        {
            WaylandGameWindowTraceSource.Log.Configured(protocolAvailable, configuredMode, effective, generation,
                terminalDecorationFailure is null);
        }
        catch { }
    }

    private void ValidateMode(uint? mode, bool protocolAvailable)
    {
        if (!protocolAvailable)
        {
            if (requestedFrame == WaylandGameWindowFrameMode.Native)
                throw DecorationFailure(requestedFrame, mode, protocolAvailable);
            return;
        }
        if (mode is null) return;
        bool compatible = requestedFrame switch
        {
            WaylandGameWindowFrameMode.Native => mode == 2,
            WaylandGameWindowFrameMode.GubbDrawn or WaylandGameWindowFrameMode.Frameless => mode == 1,
            _ => false
        };
        if (!compatible) throw DecorationFailure(requestedFrame, mode, protocolAvailable);
    }

    internal Exception DecorationFailure(WaylandGameWindowFrameMode requested, uint? mode, bool protocolAvailable)
    {
        string reason = !protocolAvailable
            ? "the compositor does not advertise xdg-decoration"
            : mode is null
                ? "the compositor has not reported an xdg-decoration mode"
                : $"the compositor selected {(mode == 2 ? "server-side" : "client-side")} decorations";
        return new NotSupportedException($"Wayland frame mode {requested} is unavailable because {reason}.");
    }

    private void UpdateReady() => decorationReady = terminalDecorationFailure is null &&
        (requestedFrame == WaylandGameWindowFrameMode.Native
            ? decorationProtocolAvailable && configuredDecorationMode == 2
            : !decorationProtocolAvailable || configuredDecorationMode == 1);

    internal void PublishPresentQueuedReceipt(GameWindowFrame frame)
    {
        var receipt = (Revision: frame.GeometryRevision, Configure: configureGeneration);
        if (lastPresentQueuedReceipt == receipt) return;
        try { WaylandGameWindowTraceSource.Log.PresentQueued(receipt.Revision, receipt.Configure); }
        catch { }
        lastPresentQueuedReceipt = receipt;
    }

    internal void QueueKeyPress(WaylandKeyPress keyPress)
    {
        if (keyPresses.Count == MaximumPendingKeyPresses) keyPresses.Dequeue();
        keyPresses.Enqueue(keyPress);
    }

    internal bool TryReadKeyPress(out WaylandKeyPress keyPress)
    {
        if (keyPresses.TryDequeue(out keyPress)) return true;
        keyPress = default;
        return false;
    }

    public void PointerPressed(double contentX, double contentY) { }
    public void ActivationChanged(bool active) { }
    public void SpacePressed() { }
    public void SpaceReleased() { }
    public void CancelInput() { }
}
