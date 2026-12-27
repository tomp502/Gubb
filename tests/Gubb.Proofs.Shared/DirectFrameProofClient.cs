using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Proofs.Shared;

internal sealed class DirectFrameProofClient(IUiRenderFactory factory, UiFrameMode frame, UiNativeTargetKind kind, Action retainContext) :
    IUiNativeWindowClient, IUiNativeLoopClient, IUiDirectFrameInput, IUiDirectDrawing
{
    private IUiNativeWindow? native;
    private IUiDirectRenderSession? session;
    private int operations;
    private bool closePending, retained, active = true, clicked, spaceDown;
    internal bool IsRetained => retained;
    private Exception? failure;
    private readonly RgbColor colour = new(40, 100, 180);
    public UiWindowOptions CreationOptions { get; } = new("Gubb direct frame proof", 640, 420, Frame: frame);
    public string Title => CreationOptions.Title;
    public bool IsOpen => native is not null && !closePending && !retained;
    public UiWindow? OrdinaryWindow => null;
    public IUiDirectFrameInput? DirectFrameInput => this;
    public bool ExitRequestPending => closePending;
    public bool ShouldExitNow => closePending;
    public void ProcessExitRequest() => Close();
    public void ThrowIfCallbackFailed() { if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); }
    public void ValidateNativeTarget(UiNativeTargetKind kind) => factory.Validate(kind, frame);
    public void Initialise(IUiNativeWindow value)
    {
        native = value;
        try { session = factory.CreateDirect(value.Target); }
        catch (Exception error)
        {
            if (error is IUiRetainedFailure retainedFailure)
            {
                retained = true;
                CaptureNativeFailure(retainedFailure.Failure);
                retainContext();
            }
            throw;
        }
        _ = value.ReadGeometry();
    }
    public void Show() => native!.Show();
    public UiPaintOutcome Paint(UiNativePaintTarget? target = null)
    {
        if (!IsOpen || session is null) return UiPaintOutcome.Terminal;
        UiGeometrySnapshot? geometry = native!.ReadGeometry();
        if (!IsOpen) return UiPaintOutcome.Terminal;
        if (geometry is null || geometry.PixelWidth == 0 || geometry.PixelHeight == 0 ||
            geometry.Public.ContentBounds.Width <= 0 || geometry.Public.ContentBounds.Height <= 0)
            return UiPaintOutcome.Skipped;
        bool drawn = session.Draw(this, geometry, target);
        if (!IsOpen) return UiPaintOutcome.Terminal;
        return drawn ? UiPaintOutcome.Submitted : UiPaintOutcome.Retry;
    }
    public void Draw(IControlDrawingContext drawing, LogicalBounds viewport)
    {
        var bounds = new LogicalBounds(24, 24, 280, 100);
        using (drawing.BeginControl(bounds))
            drawing.FillRectangle(new LogicalBounds(0, 0, 280, 100), clicked ? new RgbColor(220, 100, 40) : colour);
    }
    public void OnGeometryChanged() => native?.Invalidate();
    public void OnCloseRequest() => Close();
    public void BeginNativeOperation() => operations++;
    public void EndNativeOperation() { if (--operations == 0 && closePending) Retire(); }
    public void RunPosted(Action action) => action();
    public void CaptureNativeFailure(Exception error) => failure = failure is null ? error : new AggregateException(failure, error);
    public void ObserveNativeGeometry(UiGeometrySnapshot? geometry) { }
    public void PointerPressed(double x, double y) { if (x >= 24 && x < 304 && y >= 24 && y < 124) { clicked = !clicked; native?.Invalidate(); } }
    public void ActivationChanged(bool value) { active = value; if (!value) CancelInput(); }
    public void SpacePressed() { if (kind == UiNativeTargetKind.Win32 && active) spaceDown = true; }
    public void SpaceReleased() { if (kind == UiNativeTargetKind.Win32 && active && spaceDown) { clicked = !clicked; native?.Invalidate(); } spaceDown = false; }
    public void CancelInput() => spaceDown = false;
    public void Close() { if (closePending || retained) return; closePending = true; native?.SetContinuousRendering(false); if (operations == 0) Retire(); }
    private void Retire()
    {
        if (retained || session is null || operations != 0) return;
        UiRetirementResult result;
        try { result = session.Retire(); }
        catch (Exception error)
        {
            retained = true;
            CaptureNativeFailure(error);
            retainContext();
            return;
        }
        if (result.State == UiRetirementState.Retained) { retained = true; CaptureNativeFailure(result.Error ?? new InvalidOperationException("Direct frame resources were retained.")); retainContext(); return; }
        if (result.Error is not null) CaptureNativeFailure(result.Error);
        IUiDirectRenderSession retiring = session;
        session = null;
        IUiNativeWindow? retiringNative = native;
        native = null;
        try { retiringNative?.Destroy(); }
        catch (Exception error) { CaptureNativeFailure(error); }
        try { retiring.Dispose(); }
        catch (Exception error) { CaptureNativeFailure(error); }
    }
}
