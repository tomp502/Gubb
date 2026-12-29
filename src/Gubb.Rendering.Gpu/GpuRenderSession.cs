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

namespace Gubb.Rendering.Gpu;

internal sealed class GpuRenderSession : IUiRenderSession
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly string _rendererName;
    private readonly PortableTextPreparation _text;
    private readonly IGpuSurface _surface;
    private Dictionary<(uint Glyph, int Size, int Face, bool Italic), GlyphBitmap>? _glyphMasks;
    private bool _disposed;
    private UiRetirementResult? _retirement;

    internal GpuRenderSession(string rendererName, IGpuSurface surface)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rendererName);
        ArgumentNullException.ThrowIfNull(surface);
        _rendererName = rendererName;
        _surface = surface;

        try
        {
            _text = new PortableTextPreparation();
        }
        catch
        {
            _surface.Dispose();
            throw;
        }
    }

    bool IUiRenderSession.ReplacesWholeSurfaceIndependentlyOfPaintClip => true;
    public PlainTextPreparer PrepareText => _text.Prepare;
    public InlineTextPreparer PrepareInline => _text.PrepareInline;
    public TextEditorGeometryPreparer PrepareEditor => _text.PrepareEditor;
    public TextBoxGeometryPreparer PrepareTextBox => _text.PrepareTextBox;
    public TextContentMeasurer MeasureText => _text.MeasureText;
    public InlineTextMaxContentMeasurer MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
    public InlineTextIntrinsicMeasurer MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;
    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies() => _text.GetSupportedTextEditorFontFamilies();

    public bool TryPrepareTextEditorFontFamily(string singleFamilyRequest, double fontSize, FontWeight weight,
        bool needsBold, out string? canonicalFamily, out string? error)
    {
        return _text.TryPrepareTextEditorFontFamily(_rendererName, singleFamilyRequest, fontSize, weight,
            needsBold, out canonicalFamily, out error);
    }

    public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
        UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(frame);
        double scale = geometry.Public.Scale;
        if (!double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException($"{_rendererName} drawing requires a positive finite geometry scale.");
        int width = checked((int)geometry.PixelWidth);
        int height = checked((int)geometry.PixelHeight);
        if (width < 1 || height < 1) return true;

        _surface.Resize(width, height);
        GpuDrawingContext? frameDrawing = null;
        if (geometry.Frame is not null)
        {
            frameDrawing = new GpuDrawingContext(_surface, _text.TextProvider, scale, 0, 0,
                new LogicalBounds(0, 0, width / scale, height / scale), width, height);
        }

        var drawing = new GpuDrawingContext(_surface, _text.TextProvider, scale,
            geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.DrawingContentBounds, width, height);
        var glyphMasks = _glyphMasks ??= [];
        int glyphCountBeforeDraw = glyphMasks.Count;
        drawing.UseGlyphMasks(glyphMasks);
        if (frameDrawing is not null) drawing.ShareGlyphCacheWith(frameDrawing);
        GpuDrawingContext? footer = overlay is UiDiagnosticsOverlayFrame
            ? new GpuDrawingContext(_surface, _text.TextProvider, scale,
                geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.FullContentBounds, width, height)
            : null;
        if (footer is not null) drawing.ShareGlyphCacheWith(footer);
        _surface.BeginDraw();
        try
        {
            UiFrameDrawing.DrawImmediateFrame(frameDrawing, drawing, footer, frame, overlay, null, geometry);
        }
        catch (Exception replayFailure)
        {
            try { _surface.AbortDraw(replayFailure); }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("GPU frame replay and abort cleanup both failed.",
                    replayFailure, cleanupFailure);
            }
            throw;
        }
        finally
        {
            if (GlyphMaskRetention.ExceedsLimit(glyphMasks, glyphCountBeforeDraw))
                _glyphMasks = null;
        }

        _surface.EndDrawAndPresent();
        return true;
    }

    public Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token) =>
        _surface.CaptureSurfacePixelsAsync(token);

    public UiRetirementResult Retire()
    {
        if (_retirement is { } known) return known;
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException($"{_rendererName} rendering is owner-thread-only.");
        _disposed = true;
        _glyphMasks = null;
        Exception? failure = null;
        try { _text.Dispose(); }
        catch (Exception error) { failure = error; }
        UiRetirementState state = UiRetirementState.Retired;
        try { _surface.Dispose(); }
        catch (Exception error)
        {
            failure = failure is null ? error : new AggregateException(failure, error);
            if (_surface.RequiresWindowRetention)
                state = UiRetirementState.Retained;
        }

        _retirement = new(state, failure);
        return _retirement.Value;
    }

    public void Dispose()
    {
        bool alreadyRetired = _retirement.HasValue;
        UiRetirementResult result = Retire();
        if (!alreadyRetired && result.Error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(result.Error).Throw();
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException($"{_rendererName} rendering is owner-thread-only.");
    }
}
