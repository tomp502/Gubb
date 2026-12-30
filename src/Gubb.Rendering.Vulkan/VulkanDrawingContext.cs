using Gubb.Controls;
using Gubb.Assets;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal readonly record struct PixelBounds(float X, float Y, float Width, float Height)
{
    internal bool IsEmpty => Width <= 0 || Height <= 0;
    internal static PixelBounds Intersect(PixelBounds a, PixelBounds b)
    {
        float x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
        return new(x, y, Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - x),
            Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - y));
    }
}

internal enum VulkanDrawKind
{
    Fill,
    PreparedText,
    Payload
}

internal readonly record struct VulkanDrawOperation
{
    private VulkanDrawOperation(PixelBounds bounds, PixelBounds clip,
        VulkanRoundedClip? roundedClipReference, VulkanReplayTransform? replayTransform)
    {
        Bounds = bounds;
        Clip = clip;
        RoundedClipReference = roundedClipReference;
        ReplayTransform = replayTransform;
    }

    internal VulkanDrawKind Kind => Payload is not null
        ? VulkanDrawKind.Payload
        : PreparedLayout is not null ? VulkanDrawKind.PreparedText : VulkanDrawKind.Fill;
    internal PixelBounds Bounds { get; }
    internal PixelBounds Clip { get; }
    internal RgbaColor Colour { get; private init; }
    internal PreparedTextLayout? PreparedLayout { get; private init; }
    internal float Scale { get; private init; }
    internal TextAlignment Alignment { get; private init; }
    internal VulkanDrawPayload? Payload { get; private init; }
    internal VulkanReplayTransform? ReplayTransform { get; private init; }
    internal VulkanRoundedClip? RoundedClipReference { get; private init; }
    internal DisplayTransform DisplayTransform =>
        ReplayTransform?.DisplayTransform ?? Gubb.Controls.DisplayTransform.Identity;
    internal PixelBounds? ProjectedClip => ReplayTransform?.ProjectedClip;
    internal RoundedBoxContour? RoundedClip => RoundedClipReference?.Value;
    internal IReadOnlyList<LogicalBounds>? RoundedClipBands => RoundedClipReference?.Bands;

    internal static VulkanDrawOperation Fill(PixelBounds bounds, PixelBounds clip, RgbaColor colour,
        VulkanRoundedClip? roundedClipReference = null, VulkanReplayTransform? replayTransform = null) =>
        new(bounds, clip, roundedClipReference, replayTransform) { Colour = colour };

    internal static VulkanDrawOperation PreparedText(PixelBounds bounds, PixelBounds clip, PreparedTextLayout layout,
        float scale, RgbaColor colour, TextAlignment alignment = TextAlignment.Left,
        VulkanRoundedClip? roundedClipReference = null, VulkanReplayTransform? replayTransform = null) =>
        new(bounds, clip, roundedClipReference, replayTransform)
        {
            PreparedLayout = layout,
            Scale = scale,
            Colour = colour,
            Alignment = alignment
        };

    internal static VulkanDrawOperation WithPayload(PixelBounds bounds, PixelBounds clip, VulkanDrawPayload payload,
        VulkanRoundedClip? roundedClipReference = null, VulkanReplayTransform? replayTransform = null) =>
        new(bounds, clip, roundedClipReference, replayTransform)
        {
            Payload = payload ?? throw new ArgumentNullException(nameof(payload))
        };
}

internal abstract record VulkanDrawPayload;
internal sealed record VulkanReplayTransform(DisplayTransform DisplayTransform, PixelBounds? ProjectedClip);
internal sealed record VulkanRoundedClip(RoundedBoxContour? Value, IReadOnlyList<LogicalBounds>? Bands = null);
internal sealed record VulkanImageDraw(DecodedRasterImage Source) : VulkanDrawPayload;
internal sealed record VulkanGradientDraw(GpuGradient Paint) : VulkanDrawPayload;
internal sealed record VulkanRoundedBox(float Radius, RgbaColor? Background, float BorderWidth,
    RgbColor? BorderColour, RgbColor? BottomBorderColour) : VulkanDrawPayload;
internal sealed record VulkanText(string Text, float FontSize, RgbaColor Colour,
    string? FontFamily = null, TextAlignment Alignment = TextAlignment.Left, FontWeight Weight = default,
    bool VerticalCenter = false, bool Italic = false, TextSpacing Spacing = default) : VulkanDrawPayload;
internal sealed record VulkanPreparedInlineText(PreparedTextLayout Layout,
    float Scale, IReadOnlyList<RgbaColor> Palette, IReadOnlyList<bool> VisibleOwners) : VulkanDrawPayload;
internal sealed record VulkanEditableLine(string Text, float FontSize,
    RgbaColor Colour, bool ShowCaret, string? FontFamily = null, FontWeight Weight = default,
    RgbaColor? CaretColour = null, float CaretWidth = 1, TextSpacing Spacing = default) : VulkanDrawPayload;
internal sealed record VulkanTextEditor(TextEditorGeometry Geometry,
    int Anchor, int Caret, double ScrollX, double ScrollY, RgbaColor Colour, RgbColor SelectionBackground, bool ShowCaret,
    float Scale, TextEditorHighlightingSnapshot? HighlightingSnapshot = null, int CaretVisualLine = -1,
    RgbColor? SelectedForeground = null, RgbaColor? CaretColour = null, float CaretWidth = 1) : VulkanDrawPayload;
internal sealed record VulkanHostedCallback(HostedVulkanRegistration Registration, double Scale) : VulkanDrawPayload;
internal sealed record VulkanCanvasCallback(VulkanCanvasRegistration Registration) : VulkanDrawPayload;
internal sealed record VulkanOpacityGroupBegin(float Opacity, ShapeContour? ShapeContour = null) : VulkanDrawPayload;
internal sealed record VulkanOpacityGroupEnd : VulkanDrawPayload;
internal sealed record VulkanBlurGroupBegin(BlurGroup Group, RoundedBoxContour Panel,
    float FilterX, float FilterY, float BackdropX, float BackdropY, float Opacity,
    PixelBounds? SourceBounds = null, PixelBounds? BackdropClip = null) : VulkanDrawPayload;
internal sealed record VulkanBlurGroupEnd : VulkanDrawPayload;

// A paint-local adapter. Recorded values outlive the context; native state never enters it.
internal sealed class VulkanDrawingContext : IControlDrawingContext, IDisposable
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly float _scale;
    private readonly double _publicScale;
    private readonly double _offsetX, _offsetY;
    private readonly ITextProvider? _textProvider;
    private double _transformOffsetX, _transformOffsetY;
    private PixelBounds _viewport;
    private LogicalBounds _logicalViewport;
    private readonly List<VulkanDrawOperation> _operations;
    private IReadOnlyList<VulkanDrawOperation>? _readOnlyOperations;
    private LogicalBounds _origin;
    private VulkanRoundedClip? _roundedClip;
    private DisplayTransform _displayTransform = DisplayTransform.Identity;
    private VulkanReplayTransform? _replayTransform;
    private PixelBounds _clip;
    private bool _insideControl, _disposed;
    private Scope? _controlScope;

    internal VulkanDrawingContext(double scale, double offsetX, double offsetY, LogicalBounds viewport, PixelBounds? parentClip = null)
        : this(scale, offsetX, offsetY, viewport, parentClip, [], null)
    {
    }

    internal VulkanDrawingContext(double scale, double offsetX, double offsetY, LogicalBounds viewport,
        PixelBounds? parentClip, List<VulkanDrawOperation> operations, ITextProvider? textProvider = null)
    {
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetX));
        _scale = (float)scale; _publicScale = scale; _offsetX = offsetX; _offsetY = offsetY;
        _textProvider = textProvider;
        _transformOffsetX = offsetX;
        _transformOffsetY = offsetY;
        _logicalViewport = viewport;
        _viewport = parentClip is { } clip ? PixelBounds.Intersect(ToPixels(viewport), clip) : ToPixels(viewport);
        _operations = operations;
    }

    internal IReadOnlyList<VulkanDrawOperation> Operations => _readOnlyOperations ??= _operations.AsReadOnly();

    internal bool Matches(double scale, double offsetX, double offsetY, LogicalBounds viewport)
    {
        VerifyAccess();
        return _publicScale == scale && _offsetX == offsetX && _offsetY == offsetY &&
            _logicalViewport == viewport;
    }

    internal VulkanDrawingContext CreateSibling(double offsetX, double offsetY, LogicalBounds viewport,
        PixelBounds? parentClip = null)
    {
        VerifyAccess();
        return new VulkanDrawingContext(_publicScale, offsetX, offsetY, viewport, parentClip, _operations,
            _textProvider);
    }
    public bool SupportsRasterImages => true;
    public bool SupportsAntialiasedRoundedBoxes => true;
    public double? PixelScale => _publicScale;

    public LogicalBounds AlignToPixels(LogicalBounds bounds) =>
        DrawingPixelEdge.Align(bounds, _offsetX, _offsetY, _publicScale);

    public LogicalBounds GetVisiblePixelBounds(LogicalBounds bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        PixelBounds pixels = PixelBounds.Intersect(ToLocalPixels(bounds), _clip);
        if (pixels.IsEmpty) return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        return new LogicalBounds(pixels.X / _publicScale - _offsetX - _origin.X,
            pixels.Y / _publicScale - _offsetY - _origin.Y,
            pixels.Width / _publicScale, pixels.Height / _publicScale);
    }

    public IDisposable BeginControl(LogicalBounds bounds)
        => BeginControl(bounds, bounds);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip)
        => BeginControl(bounds, clip, null);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("This proof has one flat drawing scope per control.");
        PixelBounds controlClip = PixelBounds.Intersect(_viewport,
            PixelBounds.Intersect(ToPixels(bounds), ToPixels(clip)));
        VulkanRoundedClip? controlRoundedClip = roundedClip is { } contour
            ? new VulkanRoundedClip(ToPixelContour(contour, bounds))
            : null;
        Scope scope = _controlScope ??= new Scope(this);

        _origin = bounds;
        _clip = controlClip;
        _roundedClip = controlRoundedClip;
        _insideControl = true;
        return scope;
    }

    public IDisposable BeginRoundedClip(RoundedBoxContour roundedClip)
    {
        VerifyDrawing();
        VulkanRoundedClip? previous = _roundedClip;
        var combined = RoundedClipIntersection.Combine(previous?.Value, previous?.Bands,
            ToPixelContour(roundedClip, _origin),
            new LogicalBounds(_clip.X, _clip.Y, _clip.Width, _clip.Height));
        _roundedClip = new VulkanRoundedClip(combined.Contour, combined.Bands);
        return new NestedRoundedClipScope(this, previous);
    }

    public void FillRectangle(LogicalBounds bounds, RgbColor colour) =>
        FillRectangle(bounds, new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue));

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        VerifyDrawing();
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds visible = PixelBounds.Intersect(area, _clip);
        if (!area.IsEmpty && !_clip.IsEmpty && !visible.IsEmpty)
            _operations.Add(VulkanDrawOperation.Fill(area, _clip, colour, _roundedClip, _replayTransform));
    }

    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(source);
        PixelBounds area = ToLocalPixels(bounds);
        DrawImageAtPixels(source, area);
    }

    public void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(path);
        var clip = new LogicalBounds(_clip.X, _clip.Y, _clip.Width, _clip.Height);
        path.Rasterize(_offsetX + _origin.X + offsetX, _offsetY + _origin.Y + offsetY,
            _publicScale, clip,
            (image, left, top) =>
            {
                var area = new PixelBounds(left, top, image.Width, image.Height);
                DrawImageAtPixels(image, area);
            }, transform);
    }

    private void DrawImageAtPixels(DecodedRasterImage source, PixelBounds area)
    {
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!area.IsEmpty && !clip.IsEmpty)
            RecordPayload(area, clip, new VulkanImageDraw(source));
    }

    public bool TryDrawGradient(LogicalBounds visibleBounds, CssGradient gradient, in GradientGeometry geometry,
        RoundedBoxContour? roundedContour = null)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(gradient);

        if (_replayTransform is { } replay && !replay.DisplayTransform.IsIdentity) return false;
        if (!GpuGradient.TryCreate(visibleBounds, gradient, in geometry, _publicScale, out GpuGradient paint,
                roundedContour, _roundedClip?.Value is not null || _roundedClip?.Bands is not null))
            return false;

        PixelBounds area = ToLocalPixels(visibleBounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (area.IsEmpty || clip.IsEmpty) return true;

        RecordPayload(area, clip, new VulkanGradientDraw(paint));
        return true;
    }

    public void DrawImage(CapturedIcon source, LogicalBounds bounds)
    {
        VerifyDrawing();
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!area.IsEmpty && !clip.IsEmpty)
        {
            double width = Math.Ceiling(area.Width), height = Math.Ceiling(area.Height);
            if (width <= int.MaxValue && height <= int.MaxValue)
                RecordPayload(area, clip,
                    new VulkanImageDraw(source.Resolve(Math.Max(1, (int)width), Math.Max(1, (int)height))));
        }
    }

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyDrawing();
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds visible = PixelBounds.Intersect(area, _clip);
        if (!area.IsEmpty && !_clip.IsEmpty && !visible.IsEmpty)
            RecordPayload(area, _clip,
                new VulkanRoundedBox((float)(radius * _scale), background, (float)(borderWidth * _scale),
                    borderColour, bottomBorderColour));
    }

    public void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
        bool verticalCenter = false, TextSpacing spacing = default)
        => DrawTextCore(text, fontFamily, fontSize, foreground, bounds, alignment, fontWeight, verticalCenter, spacing, italic: false);

    public void DrawItalicText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
        bool verticalCenter = false, TextSpacing spacing = default)
        => DrawTextCore(text, fontFamily, fontSize, foreground, bounds, alignment, fontWeight, verticalCenter, spacing, italic: true);

    private void DrawTextCore(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        TextAlignment alignment, FontWeight fontWeight, bool verticalCenter, TextSpacing spacing, bool italic)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        int newline = text.IndexOfAny(['\r', '\n']);
        if (newline >= 0) text = text[..newline];
        if (text.Length != 0 && !clip.IsEmpty)
        {
            TextSpacing physicalSpacing = new(spacing.LineHeight is { } lineHeight ? lineHeight * _scale : null,
                spacing.LetterSpacing * _scale);
            RecordPayload(area, clip,
                new VulkanText(text, checked((float)(fontSize * _scale)), foreground, fontFamily,
                    alignment, fontWeight, verticalCenter, italic, physicalSpacing));
        }
    }

    public void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds, TextAlignment alignment = TextAlignment.Left)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (layout.Lines.Count != 0 && !clip.IsEmpty)
            _operations.Add(VulkanDrawOperation.PreparedText(area, clip, layout, _scale, foreground, alignment,
                _roundedClip, _replayTransform));
    }

    public DecodedRasterImage RenderPreparedTextMask(PreparedTextLayout layout, LogicalBounds bounds,
        LogicalBounds visibleBounds, TextAlignment alignment, double rasterScale)
    {
        VerifyDrawing();
        ITextProvider provider = _textProvider ??
            throw new NotSupportedException("This Vulkan recording context has no text provider for transformed text.");
        return GlyphDrawingContext.CreatePreparedTextMask(provider, layout, bounds, visibleBounds,
            alignment, rasterScale);
    }

    public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbaColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(visibleOwners);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (layout.Lines.Count != 0 && !clip.IsEmpty)
            RecordPayload(area, clip, new VulkanPreparedInlineText(layout, _scale, palette, visibleOwners));
    }

    public void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        bool showCaret, string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth,
        TextSpacing spacing = default)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(character => character is < '\u0020' or > '\u007e'))
            throw new ArgumentException("Editable text lines support printable ASCII characters U+0020 through U+007E.", nameof(text));
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!clip.IsEmpty)
        {
            TextSpacing physicalSpacing = new(spacing.LineHeight is { } lineHeight ? lineHeight * _scale : null,
                spacing.LetterSpacing * _scale);
            RecordPayload(area, clip,
                new VulkanEditableLine(text, checked((float)(fontSize * _scale)), foreground,
                    showCaret, fontFamily, fontWeight, caretColour,
                    checked((float)(Math.Min(caretWidth, Math.Max(0, bounds.Width)) * _scale)), physicalSpacing));
        }
    }

    public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbaColor caretColour, double caretWidth)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(geometry); ArgumentNullException.ThrowIfNull(text);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!clip.IsEmpty)
            RecordPayload(area, clip,
                new VulkanTextEditor(geometry, anchor, caret, scrollX, scrollY, foreground, selectionBackground,
                    hasFocus, _scale, highlightingSnapshot, caretVisualLine, selectedForeground, caretColour,
                    checked((float)(Math.Min(caretWidth, Math.Max(0, bounds.Width)) * _scale))));
    }

    internal void AddHostedCallback(HostedVulkanRegistration registration)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(registration);
        if (_displayTransform.ScaleX < 0 || _displayTransform.ScaleY < 0)
            throw new NotSupportedException("Hosted Vulkan controls cannot be reflected by a display transform.");
        if (!_clip.IsEmpty)
            RecordPayload(ToPixels(_origin), _clip, new VulkanHostedCallback(registration, _publicScale));
    }

    internal void AddCanvas(VulkanCanvasRegistration registration)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(registration);
        RecordPayload(ToPixels(_origin), _clip, new VulkanCanvasCallback(registration));
    }

    public void DrawOpacityGroup(LogicalBounds bounds, double opacity, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Opacity groups must wrap controls outside a control drawing scope.");
        if (!double.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity));
        if (bounds.Width <= 0 || bounds.Height <= 0 || opacity == 0)
            return;
        if (opacity == 1)
        {
            replay();
            return;
        }

        DrawGroup(bounds, (float)opacity, null, replay);
    }

    public void DrawClippedGroup(LogicalBounds bounds, ShapeContour contour, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(contour);
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Clipped groups must wrap controls outside a control drawing scope.");

        DrawGroup(bounds, 1, contour, replay);
    }

    private void DrawGroup(LogicalBounds bounds, float opacity, ShapeContour? contour, Action replay)
    {
        PixelBounds area = PixelBounds.Intersect(ToPixels(bounds), _viewport);
        if (area.IsEmpty) return;

        ShapeContour? pixelContour = contour?.Map(_publicScale, _publicScale,
            _offsetX * _publicScale, _offsetY * _publicScale);
        var marker = new VulkanOpacityGroupBegin(opacity, pixelContour);
        _operations.Add(VulkanDrawOperation.WithPayload(area, area, marker, replayTransform: _replayTransform));
        try
        {
            replay();
        }
        finally
        {
            _operations.Add(VulkanDrawOperation.WithPayload(area, area, new VulkanOpacityGroupEnd(),
                replayTransform: _replayTransform));
        }
    }

    public void DrawBlurGroup(BlurGroup group, Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Blur groups must wrap controls outside a control drawing scope.");
        if (!double.IsFinite(group.Opacity) || group.Opacity < 0 || group.Opacity > 1 ||
            !double.IsFinite(group.FilterX) || group.FilterX < 0 ||
            !double.IsFinite(group.FilterY) || group.FilterY < 0 ||
            !double.IsFinite(group.BackdropX) || group.BackdropX < 0 ||
            !double.IsFinite(group.BackdropY) || group.BackdropY < 0)
            throw new ArgumentOutOfRangeException(nameof(group));
        if (group.Bounds.Width <= 0 || group.Bounds.Height <= 0 || group.Opacity == 0)
            return;
        if (group.Opacity == 1 && group.FilterX == 0 && group.FilterY == 0 &&
            group.BackdropX == 0 && group.BackdropY == 0)
        {
            replay(this);
            return;
        }

        LogicalBounds visibleBounds = group.Bounds.Intersect(group.Clip).Intersect(_logicalViewport);
        LogicalBounds visibleClip = group.Clip.Intersect(_logicalViewport);
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0 ||
            visibleClip.Width <= 0 || visibleClip.Height <= 0)
            return;
        PixelBounds area = PixelBounds.Intersect(ToPixels(visibleBounds), _viewport);
        PixelBounds clip = ToPixels(visibleClip);
        if (area.IsEmpty)
            return;
        RoundedBoxContour panel = ToPixelContour(group.Panel, default);
        PixelBounds? sourceBounds = group.SourceBounds is { } requestedSourceBounds
            ? ToPixels(requestedSourceBounds)
            : null;
        PixelBounds? backdropClip = group.BackdropClip is { } requestedBackdropClip
            ? ToPixels(requestedBackdropClip)
            : null;
        var marker = new VulkanBlurGroupBegin(group, panel,
            ToShaderSigma(group.FilterX), ToShaderSigma(group.FilterY),
            ToShaderSigma(group.BackdropX), ToShaderSigma(group.BackdropY),
            checked((float)group.Opacity), sourceBounds, backdropClip);
        PixelBounds previousViewport = _viewport;
        LogicalBounds previousLogicalViewport = _logicalViewport;
        _operations.Add(VulkanDrawOperation.WithPayload(area, clip, marker, replayTransform: _replayTransform));
        try
        {
            _viewport = sourceBounds is { } requestedViewport
                ? Union(requestedViewport, area)
                : area;
            _logicalViewport = new LogicalBounds(_viewport.X / _publicScale - _offsetX,
                _viewport.Y / _publicScale - _offsetY,
                _viewport.Width / _publicScale, _viewport.Height / _publicScale);
            replay(this);
        }
        finally
        {
            _viewport = previousViewport;
            _logicalViewport = previousLogicalViewport;
            _operations.Add(VulkanDrawOperation.WithPayload(area, clip, new VulkanBlurGroupEnd(),
                replayTransform: _replayTransform));
        }
    }

    private float ToShaderSigma(double sigma)
    {
        double pixelSigma = sigma * _publicScale;
        if (!double.IsFinite(pixelSigma) || pixelSigma > 1.0e20)
            return 1.0e20f;
        return (float)pixelSigma;
    }

    private static PixelBounds Union(PixelBounds first, PixelBounds second)
    {
        float left = Math.Min(first.X, second.X);
        float top = Math.Min(first.Y, second.Y);
        float right = Math.Max(first.X + first.Width, second.X + second.Width);
        float bottom = Math.Max(first.Y + first.Height, second.Y + second.Height);
        return new(left, top, right - left, bottom - top);
    }

    public void DrawTransformed(LogicalBounds sourceInk, DisplayTransform transform, LogicalBounds hostClip,
        Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Transformed replay must wrap controls outside a control drawing scope.");
        if (!double.IsFinite(transform.ScaleX) || !double.IsFinite(transform.ScaleY) ||
            !double.IsFinite(transform.TranslateX) || !double.IsFinite(transform.TranslateY))
            throw new ArgumentOutOfRangeException(nameof(transform));
        if (transform.ScaleX == 0 || transform.ScaleY == 0 || sourceInk.Width <= 0 || sourceInk.Height <= 0)
            return;
        if (transform.IsIdentity)
        {
            replay(this);
            return;
        }

        LogicalBounds clippedHost = hostClip.Intersect(_logicalViewport);
        LogicalBounds sourceClip = transform.InverseMap(clippedHost);
        PixelBounds clipPixels = ToPixelsOutwards(sourceClip);
        PixelBounds sourceHostPixels = PixelBounds.Intersect(ToPixels(clippedHost), _viewport);
        PixelBounds projectedHostClip = PixelTransform.IsIdentity
            ? sourceHostPixels
            : VulkanPaintResources.MapPixelBounds(sourceHostPixels, PixelTransform);
        if (_replayTransform?.ProjectedClip is { } parentProjectedClip)
            projectedHostClip = PixelBounds.Intersect(projectedHostClip, parentProjectedClip);
        DisplayTransform displayTransform = _displayTransform.Compose(transform);
        using var nested = new VulkanDrawingContext(_publicScale, _offsetX + _origin.X, _offsetY + _origin.Y,
            sourceInk, clipPixels, _operations, _textProvider)
        {
            _transformOffsetX = this._transformOffsetX,
            _transformOffsetY = this._transformOffsetY,
            _displayTransform = displayTransform
        };
        nested.SetReplayTransform(projectedHostClip);
        int operationStart = _operations.Count;
        try
        {
            replay(nested);
        }
        catch
        {
            _operations.RemoveRange(operationStart, _operations.Count - operationStart);
            throw;
        }
    }

    public void DrawPreviewFrame(ICapturedDrawingFrame frame, double width, double height)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(frame);
        var viewport = new LogicalBounds(0, 0, width, height);
        DisplayTransform displayTransform = new(_displayTransform.ScaleX, _displayTransform.ScaleY,
            _displayTransform.TranslateX + (_displayTransform.ScaleX - 1) * _origin.X,
            _displayTransform.TranslateY + (_displayTransform.ScaleY - 1) * _origin.Y);
        using var nested = new VulkanDrawingContext(_publicScale, _offsetX + _origin.X, _offsetY + _origin.Y,
            viewport, _clip, _operations, _textProvider)
        {
            _displayTransform = displayTransform
        };
        nested.SetReplayTransform(_replayTransform?.ProjectedClip);
        int operationStart = _operations.Count;
        try
        {
            frame.Draw(nested, viewport);
        }
        catch
        {
            _operations.RemoveRange(operationStart, _operations.Count - operationStart);
            throw;
        }
    }

    private PixelBounds ToLocalPixels(LogicalBounds bounds) => ToPixels(new LogicalBounds(
        _origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height));

    private RoundedBoxContour ToPixelContour(RoundedBoxContour contour, LogicalBounds scopeBounds)
    {
        PixelBounds bounds = ToPixels(new LogicalBounds(scopeBounds.X + contour.Bounds.X,
            scopeBounds.Y + contour.Bounds.Y, contour.Bounds.Width, contour.Bounds.Height));
        return DrawingPixelEdge.ToPixelContour(contour,
            new LogicalBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height), _publicScale);
    }

    private PixelBounds ToPixels(LogicalBounds bounds)
    {
        float left = Edge(_offsetX + bounds.X), top = Edge(_offsetY + bounds.Y);
        return new(left, top, Edge(_offsetX + bounds.X + bounds.Width) - left,
            Edge(_offsetY + bounds.Y + bounds.Height) - top);
    }

    private PixelBounds ToPixelsOutwards(LogicalBounds bounds)
    {
        LogicalBounds pixels = DrawingPixelEdge.ToPixelBoundsOutwards(bounds, _offsetX, _offsetY, _publicScale);
        return new((float)pixels.X, (float)pixels.Y, (float)pixels.Width, (float)pixels.Height);
    }

    private DisplayTransform PixelTransform => _replayTransform?.DisplayTransform ?? DisplayTransform.Identity;

    private void SetReplayTransform(PixelBounds? projectedClip)
    {
        if (_displayTransform.IsIdentity && projectedClip is null)
        {
            _replayTransform = null;
            return;
        }

        _replayTransform = new VulkanReplayTransform(ToPixelTransform(_displayTransform), projectedClip);
    }

    private DisplayTransform ToPixelTransform(DisplayTransform displayTransform)
    {
        double offsetX = _transformOffsetX * _publicScale;
        double offsetY = _transformOffsetY * _publicScale;
        return new DisplayTransform(displayTransform.ScaleX, displayTransform.ScaleY,
            offsetX * (1 - displayTransform.ScaleX) + displayTransform.TranslateX * _publicScale,
            offsetY * (1 - displayTransform.ScaleY) + displayTransform.TranslateY * _publicScale);
    }

    private void RecordPayload(PixelBounds bounds, PixelBounds clip, VulkanDrawPayload payload)
    {
        _operations.Add(VulkanDrawOperation.WithPayload(bounds, clip, payload, _roundedClip, _replayTransform));
    }

    private float Edge(double value) => (float)DrawingPixelEdge.Round(value, _publicScale);

    private void VerifyAccess()
    {
        if (_disposed || Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("The drawing context is only usable during its UI-thread paint call.");
    }
    private void VerifyDrawing()
    {
        VerifyAccess();
        if (!_insideControl) throw new InvalidOperationException("Drawing requires an active control scope.");
    }
    public void Dispose() { VerifyAccess(); _disposed = true; }
    private sealed class Scope(VulkanDrawingContext owner) : IDisposable
    {
        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._insideControl = false;
            owner._origin = default;
            owner._roundedClip = null;
        }
    }
    private sealed class NestedRoundedClipScope(VulkanDrawingContext owner, VulkanRoundedClip? previous) : IDisposable
    {
        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._roundedClip = previous;
        }
    }
}
