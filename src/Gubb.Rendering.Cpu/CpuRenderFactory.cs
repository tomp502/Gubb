using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using Gubb.UiPilot.Protocol;

namespace Gubb.Rendering.Cpu;

internal sealed class CpuRenderFactory : IUiRenderFactory
{
    private readonly Func<UiNativeTarget, ICpuPresenter> _createPresenter;
    private readonly UiNativeTargetKind? _nativeTargetKind;

    internal CpuRenderFactory(Func<UiNativeTarget, ICpuPresenter> createPresenter,
        UiNativeTargetKind? nativeTargetKind = null)
    {
        _createPresenter = createPresenter ?? throw new ArgumentNullException(nameof(createPresenter));
        _nativeTargetKind = nativeTargetKind;
    }

    public string DiagnosticsName => "Software";
    public bool SupportsRasterImages => true;

    public void ValidatePreview(UiNativeTargetKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported preview target.");
    }

    public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind)
    {
        if (parentFactory is not CpuRenderFactory)
            throw new NotSupportedException("Software previews require a software-rendered parent window.");
        ValidatePreview(kind);
    }

    public IUiPreviewRenderSession CreatePreviewSession() => new CpuPreviewRenderSession();

    public void Validate(UiNativeTargetKind kind, UiFrameMode frame)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported native target.");
        if (!Enum.IsDefined(frame)) throw new ArgumentOutOfRangeException(nameof(frame), frame, "Unknown window frame mode.");
        if (_nativeTargetKind is { } expectedTargetKind && kind != expectedTargetKind)
            throw new NotSupportedException($"This software renderer requires a {expectedTargetKind} native target.");
    }

    public IUiContentBinding PrepareContent(UiRoot root)
    {
        return EmptyUiContentBinding.Prepare(root, DiagnosticsName);
    }

    public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding)
    {
        return CreateSession(target);
    }

    public IUiDirectRenderSession CreateDirect(UiNativeTarget target)
    {
        return CreateSession(target);
    }

    private CpuRenderSession CreateSession(UiNativeTarget target)
    {
        Validate(target.Kind, UiFrameMode.Native);
        if (target.Window == 0) throw new ArgumentException("Software rendering requires a valid native window target.", nameof(target));
        return new CpuRenderSession(_createPresenter(target));
    }
}

internal sealed class CpuPreviewRenderSession : IUiPreviewRenderSession
{
    private readonly PortableTextPreparation _text = new();

    public PlainTextPreparer PrepareText => _text.Prepare;
    public InlineTextPreparer PrepareInline => _text.PrepareInline;
    public TextEditorGeometryPreparer PrepareEditor => _text.PrepareEditor;
    public TextBoxGeometryPreparer PrepareTextBox => _text.PrepareTextBox;
    public TextContentMeasurer MeasureText => _text.MeasureText;
    public InlineTextMaxContentMeasurer MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
    public InlineTextIntrinsicMeasurer MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;

    public void Dispose() => _text.Dispose();
}

internal interface ICpuPresenter : IDisposable
{
    bool SupportsTransparentFrameCorners => false;
    bool TryAcquire(int width, int height, UiNativePaintTarget? paintTarget, out Memory<byte> pixels);
    void Present(int width, int height, UiNativePaintTarget? paintTarget);
}

internal sealed class CpuRenderSession : IUiRenderSession, IUiDirectRenderSession
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly PortableTextPreparation _text;
    private readonly ICpuPresenter _presenter;
    private bool _disposed;
    private Dictionary<(uint Glyph, int Size, int Face, bool Italic), GlyphBitmap>? _glyphMasks;
    private SurfaceCapture? _surfaceCapture;

    private sealed class SurfaceCapture
    {
        internal TaskCompletionSource<TestingSurfacePixels> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenRegistration Cancellation { get; set; }
    }

    internal CpuRenderSession(ICpuPresenter presenter)
    {
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        try
        {
            _text = new PortableTextPreparation();
        }
        catch (Exception setupError)
        {
            try { _presenter.Dispose(); }
            catch (Exception disposeError) { throw new AggregateException(setupError, disposeError); }
            throw;
        }
    }

    bool IUiRenderSession.ReplacesWholeSurfaceIndependentlyOfPaintClip => false;
    bool IUiRenderSession.SupportsTransparentFrameCorners => _presenter.SupportsTransparentFrameCorners;
    public PlainTextPreparer PrepareText => _text.Prepare;
    public InlineTextPreparer PrepareInline => _text.PrepareInline;
    public TextEditorGeometryPreparer PrepareEditor => _text.PrepareEditor;
    public TextBoxGeometryPreparer PrepareTextBox => _text.PrepareTextBox;
    public TextContentMeasurer MeasureText => _text.MeasureText;
    public InlineTextMaxContentMeasurer MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
    public InlineTextIntrinsicMeasurer MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;
    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies() => _text.GetSupportedTextEditorFontFamilies();

    public Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token)
    {
        VerifyAccess();
        token.ThrowIfCancellationRequested();
        var capture = new SurfaceCapture();
        if (Interlocked.CompareExchange(ref _surfaceCapture, capture, null) is not null)
            throw new InvalidOperationException("A software surface screenshot is already pending.");

        if (token.CanBeCanceled)
            capture.Cancellation = token.Register(() =>
            {
                Interlocked.CompareExchange(ref _surfaceCapture, null, capture);
                capture.Completion.TrySetCanceled(token);
            });
        return capture.Completion.Task;
    }

    public bool TryPrepareTextEditorFontFamily(string singleFamilyRequest, double fontSize, FontWeight weight,
        bool needsBold, out string? canonicalFamily, out string? error)
    {
        return _text.TryPrepareTextEditorFontFamily("The software renderer", singleFamilyRequest, fontSize,
            weight, needsBold, out canonicalFamily, out error);
    }

    public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
        UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(frame);
        return DrawCore(frame, overlay, null, geometry, paintTarget);
    }

    public bool Draw(IUiDirectDrawing content, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(content);
        return DrawCore(null, null, content, geometry, paintTarget);
    }

    private bool DrawCore(ICapturedDrawingFrame? frame, ICapturedDrawingFrame? overlay,
        IUiDirectDrawing? direct, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
    {
        double scale = geometry.Public.Scale;
        if (!double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException("Software drawing requires a positive finite geometry scale.");
        int width = checked((int)geometry.PixelWidth);
        int height = checked((int)geometry.PixelHeight);
        if (width < 1 || height < 1) return true;
        int glyphCountBeforeDraw = _glyphMasks?.Count ?? 0;
        SurfaceCapture? capture = Volatile.Read(ref _surfaceCapture);
        try
        {
            if (!_presenter.TryAcquire(width, height, paintTarget, out Memory<byte> pixels)) return false;
            MemoryMarshal.Cast<byte, uint>(pixels.Span).Fill(0xff000000);

            bool needsSurfaceDrawing = geometry.Frame is not null ||
                _presenter.SupportsTransparentFrameCorners && geometry.FrameCornerContour is not null;
            CpuDrawingContext? drawing = needsSurfaceDrawing
                ? new CpuDrawingContext(pixels, width, height, checked(width * 4), _text.TextProvider, scale,
                    parentClip: new LogicalBounds(0, 0, width, height))
                : null;
            var contentClip = DrawingPixelEdge.ToPixelBounds(geometry.DrawingContentBounds, geometry.ContentOffsetX,
                geometry.ContentOffsetY, scale);
            var content = new CpuDrawingContext(pixels, width, height, checked(width * 4), _text.TextProvider, scale,
                geometry.ContentOffsetX, geometry.ContentOffsetY, contentClip);
            content.UseGlyphMasks(_glyphMasks ??= []);
            if (drawing is not null) content.ShareGlyphCacheWith(drawing);
            CpuDrawingContext? footer = overlay is UiDiagnosticsOverlayFrame
                ? new CpuDrawingContext(pixels, width, height, checked(width * 4), _text.TextProvider, scale,
                    geometry.ContentOffsetX, geometry.ContentOffsetY,
                    DrawingPixelEdge.ToPixelBounds(geometry.FullContentBounds, geometry.ContentOffsetX,
                        geometry.ContentOffsetY, scale))
                : null;
            if (footer is not null) content.ShareGlyphCacheWith(footer);
            UiFrameDrawing.DrawImmediateFrame(drawing, content, footer, frame, overlay, direct, geometry);
            if (drawing is not null && _presenter.SupportsTransparentFrameCorners &&
                geometry.FrameCornerContour is { } contour)
                drawing.ApplySurfaceContour(contour);

            TestingSurfacePixels? capturedPixels = null;
            Exception? captureError = null;
            if (capture is { Completion.Task.IsCompleted: false })
            {
                try
                {
                    capturedPixels = CopySurfacePixels(pixels, width, height, geometry.FrameCornerContour);
                }
                catch (Exception error)
                {
                    captureError = error;
                }
            }

            _presenter.Present(width, height, paintTarget);
            if (capture is not null)
                CompleteSurfaceCapture(capture, capturedPixels, captureError);
            return true;
        }
        catch (Exception error)
        {
            if (capture is not null)
                CompleteSurfaceCapture(capture, null, error);
            throw;
        }
        finally
        {
            if (_glyphMasks is { } masks && GlyphMaskRetention.ExceedsLimit(masks, glyphCountBeforeDraw))
                _glyphMasks = null;
        }
    }

    private TestingSurfacePixels CopySurfacePixels(Memory<byte> pixels, int width, int height,
        RoundedBoxContour? frameCornerContour)
    {
        int byteLength = checked(width * height * 4);
        if (byteLength > TestingProtocol.MaximumSurfaceScreenshotBytes)
            throw new InvalidOperationException("The software surface exceeds the 64 MiB screenshot limit.");

        byte[] bytes = pixels.Span[..byteLength].ToArray();
        bool roundedFrameCorners = _presenter.SupportsTransparentFrameCorners &&
            frameCornerContour is { IsRounded: true };
        return new TestingSurfacePixels(width, height, "bgra8-premultiplied", bytes, roundedFrameCorners);
    }

    private void CompleteSurfaceCapture(SurfaceCapture capture, TestingSurfacePixels? pixels, Exception? error = null)
    {
        Interlocked.CompareExchange(ref _surfaceCapture, null, capture);
        capture.Cancellation.Dispose();
        if (error is not null)
            capture.Completion.TrySetException(error);
        else if (pixels is not null)
            capture.Completion.TrySetResult(pixels);
    }

    public UiRetirementResult Retire()
    {
        if (_disposed) return new(UiRetirementState.Retired);
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The software renderer is owner-thread-only.");
        _disposed = true;
        _glyphMasks = null;
        Exception? failure = null;
        if (Volatile.Read(ref _surfaceCapture) is { } capture)
            CompleteSurfaceCapture(capture, null,
                new ObjectDisposedException(nameof(CpuRenderSession), "The software surface closed before its screenshot frame completed."));
        try { _text.Dispose(); }
        catch (Exception error) { failure = error; }
        try { _presenter.Dispose(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        return new(UiRetirementState.Retired, failure);
    }

    public void Dispose()
    {
        UiRetirementResult result = Retire();
        if (result.Error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(result.Error).Throw();
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The software renderer is owner-thread-only.");
    }
}
