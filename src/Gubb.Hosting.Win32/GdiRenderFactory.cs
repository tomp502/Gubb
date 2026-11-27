using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;

namespace Gubb.Hosting.Win32;

internal sealed class GdiRenderFactory : IUiRenderFactory
{
    public string DiagnosticsName => "GDI";
    public bool SupportsRasterImages => true;

    public void ValidatePreview(UiNativeTargetKind kind) =>
        throw new NotSupportedException("GDI rendering does not support UI previews.");

    public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) =>
        throw new NotSupportedException("GDI rendering does not support UI previews.");

    public IUiPreviewRenderSession CreatePreviewSession() =>
        throw new NotSupportedException("GDI rendering does not support UI previews.");

    public void Validate(UiNativeTargetKind kind, UiFrameMode frame)
    {
        if (kind != UiNativeTargetKind.Win32)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "GDI rendering requires a Win32 native target.");
        if (frame != UiFrameMode.Native)
            throw new NotSupportedException("GDI direct and non-ordinary rendering requires Native system-frame mode.");
    }

    public void ValidateOrdinaryFrame(UiNativeTargetKind kind, UiFrameMode frame)
    {
        if (kind != UiNativeTargetKind.Win32)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "GDI rendering requires a Win32 native target.");
        if (frame is not (UiFrameMode.Native or UiFrameMode.GubbDrawn or UiFrameMode.Frameless))
            throw new ArgumentOutOfRangeException(nameof(frame), frame, "Unknown GDI window-frame mode.");
    }

    public void ValidateToolWindow(UiNativeTargetKind kind) =>
        throw new NotSupportedException("GDI rendering does not support Gubb tool windows.");

    public IUiContentBinding PrepareContent(UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        GdiPaintCanvasControl? canvas = null;
        void Visit(UiNode node)
        {
            if (node is GdiPaintCanvasControl paintCanvas)
            {
                if (canvas is not null) throw new NotSupportedException("A GDI window can contain only one Paint canvas.");
                canvas = paintCanvas;
            }
            else if (node is Control control && control is IUiWindowBoundControl)
                throw new NotSupportedException("The GDI renderer does not support this window-bound control.");
            foreach (UiNode child in node.InternalChildren) Visit(child);
        }
        Visit(root);
        if (canvas is null) return EmptyContentBinding.Instance;
        return canvas.Reserve();
    }

    public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding)
    {
        Validate(target.Kind, UiFrameMode.Native);
        if (target.Window == 0)
            throw new ArgumentException("GDI rendering requires a valid Win32 window target.", nameof(target));

        return new GdiRenderSession(target.Window);
    }

    public IUiDirectRenderSession CreateDirect(UiNativeTarget target)
    {
        Validate(target.Kind, UiFrameMode.Native);
        if (target.Window == 0)
            throw new ArgumentException("GDI rendering requires a valid Win32 window target.", nameof(target));
        return new GdiRenderSession(target.Window);
    }
}

internal sealed class GdiRenderSession : IUiRenderSession, IUiDirectRenderSession, IVulkanCanvasSession
{
    private readonly nint _window;
    private readonly GdiFontFamilyResolver _fontFamilies;
    private readonly GdiTextShapingProvider _textProvider;
    private readonly TextPreparation _text;
    private readonly GdiDrawingContext.CaptionRasterCache _captionRasterCache = new();
    private readonly List<GdiDrawingContext.GdiAlphaSurface> _pendingAlphaSurfaces = [];
    private Exception? _alphaRetirementError;
    private bool _disposed;
    private nint _bufferDc;
    private nint _bufferBitmap;
    private nint _originalBitmap;
    private int _bufferWidth, _bufferHeight;
    private UiRetirementResult? _retirement;
    private TextBoxCaretFrame? _lastCaretFrame;
    internal int LastDamageReplayCount { get; private set; }
    internal long LastDamagePixelArea { get; private set; }

    internal GdiRenderSession(nint window)
    {
        _window = window;
        _fontFamilies = new GdiFontFamilyResolver();
        _textProvider = CreateTextProvider(window, _fontFamilies);
        _text = new TextPreparation(_textProvider);
    }

    public PlainTextPreparer? PrepareText => PreparePlainText;
    public bool TextGeometryDependsOnScale => true;
    public InlineTextPreparer? PrepareInline => PrepareInlineText;
    public TextEditorGeometryPreparer? PrepareEditor => PrepareEditorText;
    public TextBoxGeometryPreparer? PrepareTextBox => PrepareTextBoxText;
    public TextContentMeasurer? MeasureText => MeasurePlainText;
    public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => MeasureInlineMaxContentText;
    public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => MeasureInlineIntrinsicText;

    private PreparedTextLayout PreparePlainText(string text, string? fontFamily, double fontSize, double availableWidth, FontWeight weight)
    {
        RefreshTextDpi();
        return _text.Prepare(text, fontFamily, fontSize, availableWidth, weight);
    }

    private PreparedInlineTextLayout PrepareInlineText(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight)
    {
        RefreshTextDpi();
        return _text.PrepareInline(runs, fontFamily, fontSize, availableWidth, alignment, whiteSpace, weight);
    }

    private TextEditorGeometry PrepareEditorText(string text, double fontSize, double availableWidth, bool wrap, FontWeight weight,
        IReadOnlyList<(int Start, int Length)>? boldRuns)
    {
        RefreshTextDpi();
        return _text.PrepareEditor(text, fontSize, availableWidth, wrap, weight, boldRuns);
    }

    private TextEditorGeometry PrepareTextBoxText(string text, string? fontFamily, double fontSize, bool isPassword, FontWeight weight)
    {
        RefreshTextDpi();
        return _text.PrepareTextBox(text, fontFamily, fontSize, isPassword, weight);
    }

    private double MeasureInlineMaxContentText(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize, FontWeight weight)
    {
        RefreshTextDpi();
        return _text.MeasureInlineMaxContent(runs, fontFamily, fontSize, weight);
    }

    private InlineTextIntrinsicWidths MeasureInlineIntrinsicText(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, WhiteSpaceMode whiteSpace, FontWeight weight)
    {
        RefreshTextDpi();
        return _text.MeasureInlineIntrinsic(runs, fontFamily, fontSize, whiteSpace, weight);
    }

    public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        => DrawCore(frame, overlay, null, geometry, paintTarget);

    public bool Draw(IUiDirectDrawing content, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        => DrawCore(null, null, content, geometry, paintTarget);

    // GDI has no renderer worker to suspend; its binding gates frame delivery while the window is hidden.
    public void SuspendCanvas() { }

    private TextContentMetrics MeasurePlainText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight, object? fontFamilyRequestIdentity)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint dpi = RefreshTextDpi();
        if (wrap)
        {
            object? previousIdentity = _textProvider.ExchangeFamilyRequestIdentity(fontFamilyRequestIdentity);
            try { return _text.MeasureText(text, fontFamily, fontSize, wrap: true, weight: weight); }
            finally { _textProvider.ExchangeFamilyRequestIdentity(previousIdentity); }
        }

        // Keep native stock-font single-line metrics for the non-wrapping path.
        return GdiTextPainter.MeasureOnDeviceContext(_textProvider.MeasurementDeviceContext, text, fontFamily,
            fontSize, weight, dpi, _fontFamilies, fontFamilyRequestIdentity);
    }

    private uint RefreshTextDpi()
    {
        uint dpi = NativeMethods.GetDpiForWindow(_window);
        if (dpi == 0) dpi = 96;
        _textProvider.SetDpi(dpi);
        return dpi;
    }

    private bool DrawCore(ICapturedDrawingFrame? frame, ICapturedDrawingFrame? overlay, IUiDirectDrawing? direct, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((frame is null) == (direct is null) || (direct is not null && overlay is not null)) throw new ArgumentException("Exactly one drawing source is required.");
        ArgumentNullException.ThrowIfNull(geometry);
        nint deviceContext = paintTarget?.DeviceContext ?? 0;
        if (deviceContext == 0)
            throw new InvalidOperationException("Win32 GDI drawing requires the HDC borrowed from the active WM_PAINT call.");

        WindowGeometry observed = geometry.Public;
        double scale = observed.Scale;
        if (!double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException("GDI drawing requires a positive finite geometry scale.");

        int width = checked((int)geometry.PixelWidth);
        int height = checked((int)geometry.PixelHeight);
        if (width == 0 || height == 0) { _lastCaretFrame = null; return true; }
        uint dpi = checked((uint)Math.Clamp(Math.Round(scale * 96d, MidpointRounding.AwayFromZero), 1d, uint.MaxValue));
        TextBoxCaretFrame? previousCaretFrame = _lastCaretFrame;
        _lastCaretFrame = null;
        EnsureBuffer(deviceContext, width, height);
        LastDamageReplayCount = 0;
        LastDamagePixelArea = (long)width * height;
        TextBoxCaretFrame? nextCaretFrame = TryCaptureCaretFrame(frame, overlay, direct, geometry, width, height, dpi);
        NativeMethods.Rect? damage = TryGetCaretDamage(previousCaretFrame, nextCaretFrame);
        if (damage is { } partialDamage &&
            partialDamage.Right > partialDamage.Left && partialDamage.Bottom > partialDamage.Top &&
            (long)(partialDamage.Right - partialDamage.Left) * (partialDamage.Bottom - partialDamage.Top) <=
                Math.Max(1L, (long)width * height / 16))
        {
            LastDamageReplayCount = DrawCaretDamage((ControlFrame)frame!, geometry, partialDamage, width, height, dpi);
            LastDamagePixelArea = (long)(partialDamage.Right - partialDamage.Left) * (partialDamage.Bottom - partialDamage.Top);
            if (!NativeMethods.BitBlt(deviceContext, 0, 0, width, height, _bufferDc, 0, 0, NativeMethods.SrcCopy))
            {
                _lastCaretFrame = null;
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while presenting a buffered GDI frame.");
            }
            _lastCaretFrame = nextCaretFrame;
            return true;
        }
        var client = new NativeMethods.Rect { Right = width, Bottom = height };
        int saved = NativeMethods.SaveDC(_bufferDc);
        if (saved == 0) throw new InvalidOperationException("SaveDC failed before drawing a buffered GDI frame.");
        Exception? drawingFailure = null;
        try
        {
            nint blackBrush = NativeMethods.GetStockObject(NativeMethods.BlackBrush);
            if (blackBrush == 0 || NativeMethods.FillRect(_bufferDc, in client, blackBrush) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed while clearing a hosted GDI frame.");

            _textProvider.SetDpi(dpi);
            if (geometry.Frame is { } chrome)
            {
                using var surfaceDrawing = new GdiDrawingContext(_bufferDc, dpi, client, _fontFamilies, this, _textProvider,
                    viewport: geometry.SurfaceBounds, captionRasterCache: _captionRasterCache);
                UiFrameDrawing.DrawFrame(surfaceDrawing, geometry, chrome);
            }

            using (var contentDrawing = new GdiDrawingContext(_bufferDc, dpi, client, _fontFamilies, this, _textProvider,
                geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.DrawingContentBounds))
            {
                if (frame is not null) frame.Draw(contentDrawing, geometry.DrawingContentBounds);
                else direct!.Draw(contentDrawing, geometry.DrawingContentBounds);
                if (overlay is UiDiagnosticsOverlayFrame diagnosticsOverlay)
                    diagnosticsOverlay.DrawContent(contentDrawing, geometry.DrawingContentBounds);
                else overlay?.Draw(contentDrawing, geometry.DrawingContentBounds);
            }

            if (overlay is UiDiagnosticsOverlayFrame diagnosticsFooter)
            {
                using var footerDrawing = new GdiDrawingContext(_bufferDc, dpi, client, _fontFamilies, this, _textProvider,
                    geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.FullContentBounds);
                diagnosticsFooter.DrawFooter(footerDrawing, geometry.DiagnosticsContentBounds, geometry.FullContentBounds);
            }
        }
        catch (Exception error) { drawingFailure = error; }
        finally
        {
            if (!NativeMethods.RestoreDC(_bufferDc, saved))
                drawingFailure = Combine(drawingFailure,
                    new InvalidOperationException("RestoreDC failed after drawing a buffered GDI frame."));
        }
        drawingFailure = Combine(drawingFailure, TakeAlphaReleaseError());
        if (drawingFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(drawingFailure).Throw();

        // Present only a complete frame; the borrowed paint DC keeps the OS update-region clip.
        if (!NativeMethods.BitBlt(deviceContext, 0, 0, width, height, _bufferDc, 0, 0, NativeMethods.SrcCopy))
        {
            _lastCaretFrame = null;
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while presenting a buffered GDI frame.");
        }
        _lastCaretFrame = nextCaretFrame;
        return true;
    }

    private TextBoxCaretFrame? TryCaptureCaretFrame(ICapturedDrawingFrame? frame, ICapturedDrawingFrame? overlay,
        IUiDirectDrawing? direct, UiGeometrySnapshot geometry, int width, int height, uint dpi)
    {
        if (frame is not ControlFrame controls || overlay is not null || direct is not null || controls.HasActiveTransitions ||
            geometry.Frame is not null || geometry.DiagnosticsFooter is not null || geometry.StatusBarHeight != 0 ||
            geometry.StatusBarWidth != 0 || geometry.ContentOffsetX != 0 || geometry.ContentOffsetY != 0)
            return null;
        CapturedControl control = default;
        TextBox? source = null;
        TextBoxDrawing? drawing = null;
        int focusedTextBoxCount = 0;
        foreach (CapturedControl captured in controls.Controls)
        {
            if (captured.Origin is not TextBox candidateBox || captured.Drawing is not TextBoxDrawing candidateDrawing || !candidateDrawing.HasFocus)
                continue;
            control = captured;
            source = candidateBox;
            drawing = candidateDrawing;
            focusedTextBoxCount++;
        }
        if (focusedTextBoxCount != 1 || source is null || drawing is null ||
            drawing.Text.Length == 0 ||
            drawing.Anchor != drawing.Caret || drawing.Geometry is not { Lines.Count: 1 } textGeometry ||
            !double.IsFinite(geometry.Public.Scale) || geometry.Public.Scale <= 0)
            return null;

        CaretDamageCandidate? candidate = controls.CaretDamage;
        if (candidate is { } requested &&
            (requested.VisualSerial != controls.VisualSerial || !ReferenceEquals(requested.Control, source) ||
             requested.AttachmentVersion != source.AttachmentVersion || requested.NewCaret != drawing.Caret ||
             requested.OldCaret == requested.NewCaret || source.IsDisposed || !source.IsAttached ||
             source.Caret != requested.NewCaret)) return null;

        return new TextBoxCaretFrame(width, height, dpi, controls.VisualSerial, source, source.AttachmentVersion, candidate,
            drawing.Text, drawing.Placeholder, drawing.HasFocus, drawing.Foreground,
            drawing.FontSize, drawing.BackgroundColor, drawing.FontFamily, drawing.FontWeight, drawing.DrawFrame,
            drawing.ScrollX, textGeometry, drawing.Alignment, control.Bounds, control.ContentBounds, control.Clip,
            drawing.Caret, textGeometry.TryLocate(drawing.Caret, out _, out double caretX, out _, out _) ? caretX : double.NaN);
    }

    private static NativeMethods.Rect? TryGetCaretDamage(TextBoxCaretFrame? previous, TextBoxCaretFrame? current)
    {
        if (previous is not { } old || current is not { } next || next.Candidate is not { } candidate ||
            next.VisualSerial != unchecked(old.VisualSerial + 1) || candidate.VisualSerial != next.VisualSerial ||
            !ReferenceEquals(old.Control, next.Control) || candidate.Control != next.Control ||
            old.AttachmentVersion != next.AttachmentVersion || candidate.AttachmentVersion != next.AttachmentVersion ||
            candidate.OldCaret != old.Caret || candidate.NewCaret != next.Caret || old.Caret == next.Caret ||
            old.Dpi != next.Dpi ||
            old.Width != next.Width || old.Height != next.Height || old.Text != next.Text || old.Placeholder != next.Placeholder ||
            old.HasFocus != next.HasFocus || old.Foreground != next.Foreground || old.FontSize != next.FontSize ||
            old.BackgroundColor != next.BackgroundColor || old.FontFamily != next.FontFamily || old.FontWeight != next.FontWeight ||
            old.DrawFrame != next.DrawFrame || old.ScrollX != next.ScrollX || !ReferenceEquals(old.Geometry, next.Geometry) ||
            old.Alignment != next.Alignment || old.Bounds != next.Bounds || old.ContentBounds != next.ContentBounds ||
            old.Clip != next.Clip || !double.IsFinite(old.CaretX) || !double.IsFinite(next.CaretX) || next.Dpi == 0)
            return null;

        double effectiveScale = next.Dpi / 96d;
        LogicalBounds oldCaret = GetCaretInk(old, effectiveScale), newCaret = GetCaretInk(next, effectiveScale);
        double left = Math.Min(oldCaret.X, newCaret.X), top = Math.Min(oldCaret.Y, newCaret.Y);
        double right = Math.Max(oldCaret.Right, newCaret.Right), bottom = Math.Max(oldCaret.Bottom, newCaret.Bottom);
        LogicalBounds union = new LogicalBounds(left, top, right - left, bottom - top)
            .Intersect(new LogicalBounds(next.Bounds.X + next.ContentBounds.X, next.Bounds.Y + next.ContentBounds.Y,
                next.ContentBounds.Width, next.ContentBounds.Height)).Intersect(next.Clip);
        if (!double.IsFinite(union.X) || union.Width <= 0 || union.Height <= 0) return null;
        return new NativeMethods.Rect
        {
            Left = Math.Clamp(OutwardPixelEdge(union.X, effectiveScale, lower: true), 0, next.Width),
            Top = Math.Clamp(OutwardPixelEdge(union.Y, effectiveScale, lower: true), 0, next.Height),
            Right = Math.Clamp(OutwardPixelEdge(union.Right, effectiveScale, lower: false), 0, next.Width),
            Bottom = Math.Clamp(OutwardPixelEdge(union.Bottom, effectiveScale, lower: false), 0, next.Height)
        };
    }

    private static LogicalBounds GetCaretInk(TextBoxCaretFrame frame, double scale)
    {
        double width = frame.ContentBounds.Width, height = frame.ContentBounds.Height;
        double inset = frame.DrawFrame ? Math.Min(4, width / 2) : 0;
        double edge = frame.DrawFrame ? Math.Min(1, Math.Min(width, height)) : 0;
        var content = new LogicalBounds(inset, edge, Math.Max(0, width - 2 * inset), Math.Max(0, height - 2 * edge));
        double offset = TextBoxDrawing.GetTextOriginOffset(frame.Geometry.ContentWidth, content.Width, frame.Alignment);
        double caretWidth = Math.Min(1d / scale, content.Width);
        double localX = Math.Clamp(frame.CaretX - (frame.ScrollX - offset), 0, Math.Max(0, content.Width - caretWidth));
        return new LogicalBounds(frame.Bounds.X + frame.ContentBounds.X + content.X + localX,
            frame.Bounds.Y + frame.ContentBounds.Y + content.Y,
            caretWidth, Math.Min(frame.Geometry.LineHeight, content.Height));
    }

    private int DrawCaretDamage(ControlFrame frame, UiGeometrySnapshot geometry, NativeMethods.Rect damage,
        int width, int height, uint dpi)
    {
        int saved = NativeMethods.SaveDC(_bufferDc);
        if (saved == 0) throw new InvalidOperationException("SaveDC failed before replaying GDI caret damage.");
        int replayCount = 0;
        Exception? drawingFailure = null;
        try
        {
            if (NativeMethods.IntersectClipRect(_bufferDc, damage.Left, damage.Top, damage.Right, damage.Bottom) == 0)
                throw new InvalidOperationException("IntersectClipRect failed before replaying GDI caret damage.");
            nint blackBrush = NativeMethods.GetStockObject(NativeMethods.BlackBrush);
            if (blackBrush == 0 || NativeMethods.FillRect(_bufferDc, in damage, blackBrush) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed while clearing GDI caret damage.");
            var client = new NativeMethods.Rect { Right = width, Bottom = height };
            _textProvider.SetDpi(dpi);
            using var contentDrawing = new GdiDrawingContext(_bufferDc, dpi, client, _fontFamilies, this, _textProvider,
                geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.DrawingContentBounds);
            double toLogical = 96d / dpi;
            var damageBounds = new LogicalBounds(damage.Left * toLogical, damage.Top * toLogical,
                (damage.Right - damage.Left) * toLogical, (damage.Bottom - damage.Top) * toLogical);
            replayCount = frame.DrawClipped(contentDrawing, geometry.DrawingContentBounds, 0, 0, damageBounds);
        }
        catch (Exception error) { drawingFailure = error; }
        finally
        {
            if (!NativeMethods.RestoreDC(_bufferDc, saved))
                drawingFailure = Combine(drawingFailure,
                    new InvalidOperationException("RestoreDC failed after replaying GDI caret damage."));
        }
        drawingFailure = Combine(drawingFailure, TakeAlphaReleaseError());
        if (drawingFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(drawingFailure).Throw();
        return replayCount;
    }

    private static int OutwardPixelEdge(double logical, double scale, bool lower)
    {
        double pixels = logical * scale;
        if (!double.IsFinite(pixels)) return pixels < 0 ? int.MinValue : int.MaxValue;
        double rounded = lower ? Math.Floor(pixels) : Math.Ceiling(pixels);
        return checked((int)Math.Clamp(rounded, int.MinValue, int.MaxValue));
    }

    private sealed record TextBoxCaretFrame(int Width, int Height, uint Dpi, long VisualSerial, TextBox Control,
        long AttachmentVersion, CaretDamageCandidate? Candidate, string Text, string Placeholder, bool HasFocus,
        RgbColor Foreground, double FontSize, RgbaColor? BackgroundColor, string? FontFamily, FontWeight FontWeight,
        bool DrawFrame, double ScrollX, TextEditorGeometry Geometry, TextAlignment Alignment, LogicalBounds Bounds,
        LogicalBounds ContentBounds, LogicalBounds Clip, int Caret, double CaretX);

    private void EnsureBuffer(nint paintDc, int width, int height)
    {
        if (_bufferWidth == width && _bufferHeight == height) return;
        if (ReleaseBuffer() is { } releaseError) throw releaseError;
        try
        {
            _bufferDc = NativeMethods.CreateCompatibleDC(paintDc);
            if (_bufferDc == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed for a GDI frame buffer.");
            // A fresh memory DC has a monochrome bitmap; use the real paint DC for colour compatibility.
            _bufferBitmap = NativeMethods.CreateCompatibleBitmap(paintDc, width, height);
            if (_bufferBitmap == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleBitmap failed for a GDI frame buffer.");
            nint original = NativeMethods.SelectObject(_bufferDc, _bufferBitmap);
            if (original == 0 || original == (nint)(-1))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed for a GDI frame buffer.");
            _originalBitmap = original;
            _bufferWidth = width;
            _bufferHeight = height;
        }
        catch (Exception error)
        {
            if (ReleaseBuffer() is { } cleanupError) throw new AggregateException(error, cleanupError);
            throw;
        }
    }

    private Exception? ReleaseBuffer()
    {
        Exception? failure = null;
        void RecordFailure(string message)
        {
            var error = new Win32Exception(Marshal.GetLastPInvokeError(), message);
            failure = failure is null ? error : new AggregateException(failure, error);
        }

        _bufferWidth = _bufferHeight = 0;
        if (_bufferDc != 0 && _originalBitmap != 0)
        {
            nint previous = NativeMethods.SelectObject(_bufferDc, _originalBitmap);
            if (previous == 0 || previous == (nint)(-1))
                RecordFailure("SelectObject failed while restoring the GDI frame buffer's original bitmap.");
            else _originalBitmap = 0;
        }
        if (_bufferDc != 0)
        {
            // Deleting the DC also releases any saved selections left by a failed drawing scope.
            if (!NativeMethods.DeleteDC(_bufferDc)) RecordFailure("DeleteDC failed for a GDI frame buffer.");
            else { _bufferDc = 0; _originalBitmap = 0; }
        }
        if (_bufferBitmap != 0 && _bufferDc == 0)
        {
            if (!NativeMethods.DeleteObject(_bufferBitmap)) RecordFailure("DeleteObject failed for a GDI frame buffer bitmap.");
            else _bufferBitmap = 0;
        }
        return failure;
    }

    internal void RetainAlphaSurface(GdiDrawingContext.GdiAlphaSurface surface, Exception? failure = null)
    {
        if (!surface.IsReleased && !_pendingAlphaSurfaces.Contains(surface)) _pendingAlphaSurfaces.Add(surface);
        if (failure is not null)
            _alphaRetirementError = _alphaRetirementError is null ? failure : new AggregateException(_alphaRetirementError, failure);
    }

    internal Exception? TakeAlphaReleaseError()
    {
        Exception? error = _alphaRetirementError;
        _alphaRetirementError = null;
        return error;
    }

    private static Exception? Combine(Exception? first, Exception? second) => second is null
        ? first
        : first is null ? second : new AggregateException(first, second);

    private Exception? RetireAlphaSurfaces()
    {
        Exception? failure = null;
        for (int index = _pendingAlphaSurfaces.Count - 1; index >= 0; index--)
        {
            GdiDrawingContext.GdiAlphaSurface surface = _pendingAlphaSurfaces[index];
            try { surface.Dispose(); }
            catch (Exception error)
            {
                failure = failure is null ? error : new AggregateException(failure, error);
            }
            if (surface.IsReleased) _pendingAlphaSurfaces.RemoveAt(index);
        }
        return failure;
    }

    public UiRetirementResult Retire()
    {
        if (_retirement is { } known && known.State == UiRetirementState.Retired) return known;
        _disposed = true;
        Exception? error = ReleaseBuffer();
        if (_alphaRetirementError is { } alphaRetirementError)
        {
            error = error is null ? alphaRetirementError : new AggregateException(error, alphaRetirementError);
            _alphaRetirementError = null;
        }
        try { _captionRasterCache.Dispose(); }
        catch (Exception disposeError)
        {
            error = error is null ? disposeError : new AggregateException(error, disposeError);
        }
        if (RetireAlphaSurfaces() is { } alphaError)
            error = error is null ? alphaError : new AggregateException(error, alphaError);
        bool retryingTextRetirement = _retirement?.State == UiRetirementState.Retained;
        try
        {
            if (retryingTextRetirement) _textProvider.Dispose();
            else _text.Dispose();
        }
        catch (Exception disposeError)
        {
            error = error is null ? disposeError : new AggregateException(error, disposeError);
        }
        bool textProviderRetired = _textProvider.IsReleased;
        _retirement = new(_bufferDc == 0 && _bufferBitmap == 0 && _captionRasterCache.IsReleased && _pendingAlphaSurfaces.Count == 0 &&
            textProviderRetired ? UiRetirementState.Retired : UiRetirementState.Retained, error);
        return _retirement.Value;
    }

    private static GdiTextShapingProvider CreateTextProvider(nint window, GdiFontFamilyResolver families)
    {
        nint dc = NativeMethods.GetDC(window);
        if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC failed while creating native text shaping.");
        GdiTextShapingProvider? provider = null;
        Exception? creationError = null;
        try { provider = new GdiTextShapingProvider(dc, families); }
        catch (Exception error) { creationError = error; }
        int releaseResult = NativeMethods.ReleaseDC(window, dc);
        Win32Exception? releaseError = releaseResult == 0
            ? new Win32Exception(Marshal.GetLastPInvokeError(), "ReleaseDC failed after creating native text shaping.")
            : null;
        if (releaseError is not null)
        {
            Exception? cleanupError = null;
            try { provider?.Dispose(); }
            catch (Exception error) { cleanupError = error; }
            var errors = new List<Exception>();
            if (creationError is not null) errors.Add(creationError);
            errors.Add(releaseError);
            if (cleanupError is not null) errors.Add(cleanupError);
            throw new AggregateException("Creating native text shaping left a reference DC or provider resource unreleased.", errors);
        }
        if (creationError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(creationError).Throw();
        return provider!;
    }

    public void Dispose()
    {
        bool alreadyRetired = _retirement.HasValue;
        UiRetirementResult result = Retire();
        if (!alreadyRetired && result.Error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(result.Error).Throw();
    }
}

internal sealed class EmptyContentBinding : IUiContentBinding
{
    internal static readonly EmptyContentBinding Instance = new();
    public Control? ContinuousControl => null;
    public void ValidateAttachment(Control control) => throw new InvalidOperationException("This renderer does not support window-bound controls.");
    public void ReleaseReservation() { }
}
