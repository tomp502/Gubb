using Gubb.Layout;
using Gubb.Controls;
using Gubb.Assets;

namespace Gubb.Hosting;

internal interface IUiNativeClipboard
{
    ClipboardWriteResult WriteClipboardText(string text);
    void ReadClipboardText(Action<ClipboardReadResult> completed);
    void CancelClipboardRead(Action<ClipboardReadResult> completed) { }
}

internal interface IUiNativeFileIconSource
{
    IUiNativeFileIconSession CreateFileIconSession();
}

internal interface IUiNativeFileIconSession : IDisposable
{
    void RequestFolderIcon(Action<DecodedRasterImage?> completed);
    void RequestFileIcon(string? extension, Action<DecodedRasterImage?> completed);
}

internal interface IUiNativeFolderPicker
{
    ValueTask<UiFilePickerResult> PickFolderAsync(UiWindow owner, UiFilePickerOptions options,
        CancellationToken cancellationToken);
}

internal interface IUiNativeFileDrop
{
    void SetFileDropHandler(Func<double, double, bool>? canAccept, Action<IReadOnlyList<string>, double, double>? handler);
}

internal interface IUiNativeLoopClient
{
    bool ExitRequestPending { get; }
    bool ShouldExitNow { get; }
    bool HasPendingContextPosts => false;
    void ProcessExitRequest();
    void ProcessSystemAppearanceChange() { }
    void ProcessSystemTextSettingsChange() { }
    void ThrowIfCallbackFailed();
    bool ProcessContextPosts() => false;
}

internal interface IUiNativeWindowClient
{
    UiWindowOptions CreationOptions { get; }
    string Title { get; }
    bool IsOpen { get; }
    UiWindow? OrdinaryWindow { get; }
    IUiDirectFrameInput? DirectFrameInput { get; }
    void ValidateNativeTarget(UiNativeTargetKind kind);
    void Initialise(IUiNativeWindow native);
    void Show();
    UiPaintOutcome Paint(UiNativePaintTarget? target = null);
    void OnGeometryChanged();
    void OnNativeDrawableChanged(bool drawable) { }
    void OnCloseRequest();
    // These bracket window callbacks. A direct client must keep native context and listener resources alive until Run returns.
    void BeginNativeOperation();
    void EndNativeOperation();
    void RunPosted(Action action);
    void CaptureNativeFailure(Exception error);
    void ThrowIfCallbackFailed();
    void ObserveNativeGeometry(UiGeometrySnapshot? geometry);
}

internal interface IUiDirectFrameInput
{
    void PointerPressed(double contentX, double contentY);
    void ActivationChanged(bool active);
    void SpacePressed();
    void SpaceReleased();
    void CancelInput();
}

internal static class UiNativeWindowClientInput
{
    internal static void ValidateForOpen(this IUiNativeWindowClient client)
    {
        if ((client.OrdinaryWindow is null) == (client.DirectFrameInput is null))
            throw new InvalidOperationException("A native client must provide exactly one ordinary window or direct frame input.");
        if (client.OrdinaryWindow is null && client.CreationOptions.Owner is not null)
            throw new ArgumentException("A direct-frame native client cannot have an owner.", nameof(client));
    }

    internal static void HandleInput(this IUiNativeWindowClient client, Action<Gubb.Controls.ControlCoordinator> action)
    {
        if (client.OrdinaryWindow is { } ordinary) ordinary.HandleInput(action);
    }
}

internal readonly struct UiNativeClientOperation : IDisposable
{
    private readonly IUiNativeWindowClient _client;
    internal UiNativeClientOperation(IUiNativeWindowClient client)
    {
        _client = client;
        client.BeginNativeOperation();
    }
    public void Dispose() => _client.EndNativeOperation();
}

internal sealed class UiContextNativeLoopClient(UiContext context) : IUiNativeLoopClient
{
    public bool ExitRequestPending => context.ExitRequestPending;
    public bool ShouldExitNow => context.ShouldExitNow;
    public bool HasPendingContextPosts => context.HasPendingContextPosts;
    public bool ProcessContextPosts()
    {
        context.RunContextPosts();
        context.ThrowIfCallbackFailed();
        if (context.ExitRequestPending)
        {
            context.ProcessExitRequest();
            context.ThrowIfCallbackFailed();
        }
        return context.ShouldExitNow;
    }
    public void ProcessExitRequest() => context.ProcessExitRequest();
    public void ProcessSystemAppearanceChange() => context.ProcessSystemAppearanceChange();
    public void ProcessSystemTextSettingsChange() => context.ProcessSystemTextSettingsChange();
    public void ThrowIfCallbackFailed() => context.ThrowIfCallbackFailed();
}

internal sealed class UiWindowNativeClient(UiWindow window) : IUiNativeWindowClient
{
    private UiNativeGeometryObservation? _lastKnown;
    private long _revision;
    private readonly Action<UiWindow>? _onInitialised;
    public UiWindowOptions CreationOptions => window.CreationOptions;
    public string Title => window.NativeTitle;
    public bool IsOpen => window.NativeIsOpen;
    public UiWindow? OrdinaryWindow => window;
    public IUiDirectFrameInput? DirectFrameInput => null;
    public void ValidateNativeTarget(UiNativeTargetKind kind) => window.ValidateNativeTarget(kind);
    public void Initialise(IUiNativeWindow native)
    {
        window.Initialise(native);
        _onInitialised?.Invoke(window);
    }
    public void Show() => window.Show();
    public UiPaintOutcome Paint(UiNativePaintTarget? target = null) => window.PaintWithOutcome(target);
    public void OnGeometryChanged() => window.OnGeometryChanged();
    public void OnNativeDrawableChanged(bool drawable) => window.OnNativeDrawableChanged(drawable);
    public void OnCloseRequest() => window.OnCloseRequest();
    public void BeginNativeOperation() => window.BeginNativeOperation();
    public void EndNativeOperation() => window.EndNativeOperation();
    public void RunPosted(Action action) => window.RunPosted(action);
    public void CaptureNativeFailure(Exception error) => window.CaptureNativeFailure(error);
    public void ThrowIfCallbackFailed() => window.ThrowIfCallbackFailed();
    public void ObserveNativeGeometry(UiGeometrySnapshot? geometry)
    {
        if (_observer is null || geometry is null || !IsOpen) return;
        var next = new UiNativeGeometryObservation(true, geometry.SurfaceBounds,
            geometry.Public.ContentBounds, geometry.ContentOffsetX, geometry.ContentOffsetY,
            geometry.Public.Scale, geometry.PixelWidth, geometry.PixelHeight, _revision);
        if (_lastKnown is { } previous && (previous with { Revision = 0 }) == (next with { Revision = 0 })) return;
        next = next with { Revision = ++_revision };
        _lastKnown = next;
        try { _observer?.Invoke(next); }
        catch (Exception error) { window.CaptureNativeFailure(error); }
    }
    private readonly Action<UiNativeGeometryObservation>? _observer;
    internal UiWindowNativeClient(UiWindow window, Action<UiNativeGeometryObservation>? observer = null,
        Action<UiWindow>? onInitialised = null) : this(window)
    {
        _observer = observer;
        _onInitialised = onInitialised;
    }
}
