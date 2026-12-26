using Gubb.Controls;
using Gubb.Assets;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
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

internal abstract record VulkanDrawOperation(PixelBounds Bounds, PixelBounds Clip)
{
    internal VulkanRoundedClip? RoundedClipReference { get; init; }
    internal RoundedBoxContour? RoundedClip => RoundedClipReference?.Value;
    internal IReadOnlyList<LogicalBounds>? RoundedClipBands => RoundedClipReference?.Bands;
}
internal sealed record VulkanRoundedClip(RoundedBoxContour? Value, IReadOnlyList<LogicalBounds>? Bands = null);
internal sealed record VulkanFill(PixelBounds Bounds, PixelBounds Clip, float R, float G, float B, float A = 1)
    : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanImageDraw(PixelBounds Bounds, PixelBounds Clip, DecodedRasterImage Source)
    : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanRoundedBox(PixelBounds Bounds, PixelBounds Clip, float Radius,
    RgbaColor? Background, float BorderWidth, RgbColor? BorderColour, RgbColor? BottomBorderColour) : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanText(PixelBounds Bounds, PixelBounds Clip, string Text, float FontSize, RgbColor Colour,
    string? FontFamily = null, TextAlignment Alignment = TextAlignment.Left, FontWeight Weight = FontWeight.Normal,
    bool VerticalCenter = false, bool Italic = false)
    : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanPreparedText(PixelBounds Bounds, PixelBounds Clip, PreparedTextLayout Layout,
    float Scale, RgbColor Colour, TextAlignment Alignment = TextAlignment.Left) : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanPreparedInlineText(PixelBounds Bounds, PixelBounds Clip, PreparedTextLayout Layout,
    float Scale, IReadOnlyList<RgbColor> Palette, IReadOnlyList<bool> VisibleOwners) : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanEditableLine(PixelBounds Bounds, PixelBounds Clip, string Text, float FontSize,
    RgbColor Colour, bool ShowCaret, string? FontFamily = null, FontWeight Weight = FontWeight.Normal,
    RgbColor? CaretColour = null, float CaretWidth = 1)
    : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanTextEditor(PixelBounds Bounds, PixelBounds Clip, TextEditorGeometry Geometry,
    int Anchor, int Caret, double ScrollX, double ScrollY, RgbColor Colour, RgbColor SelectionBackground, bool ShowCaret,
    float Scale, TextEditorHighlightingSnapshot? HighlightingSnapshot = null, int CaretVisualLine = -1,
    RgbColor? SelectedForeground = null, RgbColor? CaretColour = null, float CaretWidth = 1)
    : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanHostedCallback(PixelBounds Bounds, PixelBounds Clip, HostedVulkanRegistration Registration, double Scale)
    : VulkanDrawOperation(Bounds, Clip);
internal sealed record VulkanCanvasCallback(PixelBounds Bounds, PixelBounds Clip, VulkanCanvasRegistration Registration)
    : VulkanDrawOperation(Bounds, Clip);

// A paint-local adapter. Recorded values outlive the context; native state never enters it.
internal sealed class VulkanDrawingContext : IControlDrawingContext, IDisposable
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly float _scale;
    private readonly double _publicScale;
    private readonly double _offsetX, _offsetY;
    private readonly PixelBounds _viewport;
    private readonly List<VulkanDrawOperation> _operations = [];
    private readonly IReadOnlyList<VulkanDrawOperation> _readOnlyOperations;
    private LogicalBounds _origin;
    private VulkanRoundedClip? _roundedClip;
    private PixelBounds _clip;
    private bool _insideControl, _disposed;

    internal VulkanDrawingContext(double scale, double offsetX, double offsetY, LogicalBounds viewport, PixelBounds? parentClip = null)
    {
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetX));
        _scale = (float)scale; _publicScale = scale; _offsetX = offsetX; _offsetY = offsetY;
        _viewport = parentClip is { } clip ? PixelBounds.Intersect(ToPixels(viewport), clip) : ToPixels(viewport);
        _readOnlyOperations = _operations.AsReadOnly();
    }

    internal IReadOnlyList<VulkanDrawOperation> Operations => _readOnlyOperations;
    public bool SupportsRasterImages => true;
    public double? PixelScale => _publicScale;

    public LogicalBounds AlignToPixels(LogicalBounds bounds) =>
        DrawingPixelEdge.Align(bounds, _offsetX, _offsetY, _publicScale);

    public IDisposable BeginControl(LogicalBounds bounds)
        => BeginControl(bounds, bounds);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip)
        => BeginControl(bounds, clip, null);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("This proof has one flat drawing scope per control.");
        _insideControl = true;
        _origin = bounds;
        _clip = PixelBounds.Intersect(_viewport, PixelBounds.Intersect(ToPixels(bounds), ToPixels(clip)));
        _roundedClip = roundedClip is { } contour
            ? new VulkanRoundedClip(ToPixelContour(contour, bounds))
            : null;
        return new Scope(this);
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
            _operations.Add(new VulkanFill(area, _clip, colour.R / 255f, colour.G / 255f, colour.B / 255f, colour.A / 255f)
                { RoundedClipReference = _roundedClip });
    }

    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(source);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!area.IsEmpty && !clip.IsEmpty)
            _operations.Add(new VulkanImageDraw(area, clip, source) { RoundedClipReference = _roundedClip });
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
                _operations.Add(new VulkanImageDraw(area, clip, source.Resolve(Math.Max(1, (int)width), Math.Max(1, (int)height)))
                    { RoundedClipReference = _roundedClip });
        }
    }

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyDrawing();
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds visible = PixelBounds.Intersect(area, _clip);
        if (!area.IsEmpty && !_clip.IsEmpty && !visible.IsEmpty)
            _operations.Add(new VulkanRoundedBox(area, _clip, (float)(radius * _scale), background,
                (float)(borderWidth * _scale), borderColour, bottomBorderColour) { RoundedClipReference = _roundedClip });
    }

    public void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
        bool verticalCenter = false)
        => DrawTextCore(text, fontFamily, fontSize, foreground, bounds, alignment, fontWeight, verticalCenter, italic: false);

    public void DrawItalicText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
        bool verticalCenter = false)
        => DrawTextCore(text, fontFamily, fontSize, foreground, bounds, alignment, fontWeight, verticalCenter, italic: true);

    private void DrawTextCore(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        TextAlignment alignment, FontWeight fontWeight, bool verticalCenter, bool italic)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        int newline = text.IndexOfAny(['\r', '\n']);
        if (newline >= 0) text = text[..newline];
        if (text.Length != 0 && !clip.IsEmpty)
            _operations.Add(new VulkanText(area, clip, text, checked((float)(fontSize * _scale)), foreground, fontFamily,
                alignment, fontWeight, verticalCenter, italic) { RoundedClipReference = _roundedClip });
    }

    public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds, TextAlignment alignment = TextAlignment.Left)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (layout.Lines.Count != 0 && !clip.IsEmpty)
            _operations.Add(new VulkanPreparedText(area, clip, layout, _scale, foreground, alignment) { RoundedClipReference = _roundedClip });
    }

    public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(visibleOwners);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (layout.Lines.Count != 0 && !clip.IsEmpty)
            _operations.Add(new VulkanPreparedInlineText(area, clip, layout, _scale, Array.AsReadOnly(palette.ToArray()),
                Array.AsReadOnly(visibleOwners.ToArray())) { RoundedClipReference = _roundedClip });
    }

    public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds,
        bool showCaret, string? fontFamily, FontWeight fontWeight, RgbColor caretColour, double caretWidth)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(character => character is < '\u0020' or > '\u007e'))
            throw new ArgumentException("Editable text lines support printable ASCII characters U+0020 through U+007E.", nameof(text));
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!clip.IsEmpty)
            _operations.Add(new VulkanEditableLine(area, clip, text, checked((float)(fontSize * _scale)), foreground,
                showCaret, fontFamily, fontWeight, caretColour,
                checked((float)(Math.Min(caretWidth, Math.Max(0, bounds.Width)) * _scale))) { RoundedClipReference = _roundedClip });
    }

    public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbColor caretColour, double caretWidth)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(geometry); ArgumentNullException.ThrowIfNull(text);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!clip.IsEmpty)
            _operations.Add(new VulkanTextEditor(area, clip, geometry, anchor, caret, scrollX, scrollY, foreground, selectionBackground,
                hasFocus, _scale, highlightingSnapshot, caretVisualLine, selectedForeground, caretColour,
                checked((float)(Math.Min(caretWidth, Math.Max(0, bounds.Width)) * _scale))) { RoundedClipReference = _roundedClip });
    }

    internal void AddRectangles(ReadOnlySpan<VulkanRectangle> rectangles)
    {
        VerifyAccess();
        foreach (var rectangle in rectangles)
        {
            var area = new PixelBounds(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
            if (!area.IsEmpty) _operations.Add(new VulkanFill(area, area, rectangle.R, rectangle.G, rectangle.B, rectangle.A)
                { RoundedClipReference = _roundedClip });
        }
    }

    internal void AddHostedCallback(HostedVulkanRegistration registration)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(registration);
        if (!_clip.IsEmpty) _operations.Add(new VulkanHostedCallback(ToPixels(_origin), _clip, registration, _publicScale)
            { RoundedClipReference = _roundedClip });
    }

    internal void AddCanvas(VulkanCanvasRegistration registration)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(registration);
        _operations.Add(new VulkanCanvasCallback(ToPixels(_origin), _clip, registration) { RoundedClipReference = _roundedClip });
    }

    internal void Append(VulkanDrawingContext other)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other)) throw new ArgumentException("Cannot append a drawing context to itself.", nameof(other));
        _operations.AddRange(other._operations);
    }

    public void DrawPreviewFrame(ICapturedDrawingFrame frame, double width, double height)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(frame);
        var viewport = new LogicalBounds(0, 0, width, height);
        using var nested = new VulkanDrawingContext(_publicScale, _offsetX + _origin.X, _offsetY + _origin.Y,
            viewport, _clip);
        frame.Draw(nested, viewport);
        Append(nested);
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
