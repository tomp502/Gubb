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

internal abstract record VulkanDrawOperation(PixelBounds Bounds, PixelBounds Clip);
internal sealed record VulkanFill(PixelBounds Area, PixelBounds Clipping, float R, float G, float B, float A = 1)
    : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanImageDraw(PixelBounds Area, PixelBounds Clipping, DecodedRasterImage Source)
    : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanRoundedBox(PixelBounds Area, PixelBounds Clipping, float Radius,
    RgbaColor? Background, float BorderWidth, RgbColor? BorderColour, RgbColor? BottomBorderColour) : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanText(PixelBounds Area, PixelBounds Clipping, string Text, float FontSize, RgbColor Colour,
    string? FontFamily = null, TextAlignment Alignment = TextAlignment.Left, FontWeight Weight = FontWeight.Normal,
    bool VerticalCenter = false)
    : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanPreparedText(PixelBounds Area, PixelBounds Clipping, PreparedTextLayout Layout,
    float Scale, RgbColor Colour, TextAlignment Alignment = TextAlignment.Left) : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanPreparedInlineText(PixelBounds Area, PixelBounds Clipping, PreparedTextLayout Layout,
    float Scale, IReadOnlyList<RgbColor> Palette, IReadOnlyList<bool> VisibleOwners) : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanEditableLine(PixelBounds Area, PixelBounds Clipping, string Text, float FontSize,
    RgbColor Colour, bool ShowCaret, string? FontFamily = null, FontWeight Weight = FontWeight.Normal)
    : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanTextEditor(PixelBounds Area, PixelBounds Clipping, TextEditorGeometry Geometry,
    int Anchor, int Caret, double ScrollX, double ScrollY, RgbColor Colour, RgbColor SelectionBackground, bool ShowCaret,
    float Scale, TextEditorHighlightingSnapshot? HighlightingSnapshot = null, int CaretVisualLine = -1)
    : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanHostedCallback(PixelBounds Area, PixelBounds Clipping, HostedVulkanRegistration Registration, double Scale)
    : VulkanDrawOperation(Area, Clipping);
internal sealed record VulkanCanvasCallback(PixelBounds Area, PixelBounds Clipping, VulkanCanvasRegistration Registration)
    : VulkanDrawOperation(Area, Clipping);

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

    public IDisposable BeginControl(LogicalBounds bounds)
        => BeginControl(bounds, bounds);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("This proof has one flat drawing scope per control.");
        _insideControl = true;
        _origin = bounds;
        _clip = PixelBounds.Intersect(_viewport, PixelBounds.Intersect(ToPixels(bounds), ToPixels(clip)));
        return new Scope(this);
    }

    public void FillRectangle(LogicalBounds bounds, RgbColor colour) =>
        FillRectangle(bounds, new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue));

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        VerifyDrawing();
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds visible = PixelBounds.Intersect(area, _clip);
        if (!area.IsEmpty && !_clip.IsEmpty && !visible.IsEmpty)
            _operations.Add(new VulkanFill(area, _clip, colour.R / 255f, colour.G / 255f, colour.B / 255f, colour.A / 255f));
    }

    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(source);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!area.IsEmpty && !clip.IsEmpty)
            _operations.Add(new VulkanImageDraw(area, clip, source));
    }

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyDrawing();
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds visible = PixelBounds.Intersect(area, _clip);
        if (!area.IsEmpty && !_clip.IsEmpty && !visible.IsEmpty)
            _operations.Add(new VulkanRoundedBox(area, _clip, (float)(radius * _scale), background,
                (float)(borderWidth * _scale), borderColour, bottomBorderColour));
    }

    public void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
        bool verticalCenter = false)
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
                alignment, fontWeight, verticalCenter));
    }

    public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds, TextAlignment alignment = TextAlignment.Left)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (layout.Lines.Count != 0 && !clip.IsEmpty)
            _operations.Add(new VulkanPreparedText(area, clip, layout, _scale, foreground, alignment));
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
                Array.AsReadOnly(visibleOwners.ToArray())));
    }

    public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds, bool showCaret, string? fontFamily = null, FontWeight fontWeight = FontWeight.Normal)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(character => character is < '\u0020' or > '\u007e'))
            throw new ArgumentException("Editable text lines support printable ASCII characters U+0020 through U+007E.", nameof(text));
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!clip.IsEmpty)
            _operations.Add(new VulkanEditableLine(area, clip, text, checked((float)(fontSize * _scale)), foreground, showCaret, fontFamily, fontWeight));
    }

    public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot = null, int caretVisualLine = -1)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(geometry); ArgumentNullException.ThrowIfNull(text);
        PixelBounds area = ToLocalPixels(bounds);
        PixelBounds clip = PixelBounds.Intersect(_clip, area);
        if (!clip.IsEmpty)
            _operations.Add(new VulkanTextEditor(area, clip, geometry, anchor, caret, scrollX, scrollY, foreground, selectionBackground,
                hasFocus, _scale, highlightingSnapshot, caretVisualLine));
    }

    internal void AddRectangles(ReadOnlySpan<VulkanRectangle> rectangles)
    {
        VerifyAccess();
        foreach (var rectangle in rectangles)
        {
            var area = new PixelBounds(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
            if (!area.IsEmpty) _operations.Add(new VulkanFill(area, area, rectangle.R, rectangle.G, rectangle.B, rectangle.A));
        }
    }

    internal void AddHostedCallback(HostedVulkanRegistration registration)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(registration);
        if (!_clip.IsEmpty) _operations.Add(new VulkanHostedCallback(ToPixels(_origin), _clip, registration, _publicScale));
    }

    internal void AddCanvas(VulkanCanvasRegistration registration)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(registration);
        _operations.Add(new VulkanCanvasCallback(ToPixels(_origin), _clip, registration));
    }

    internal void Append(VulkanDrawingContext other)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other)) throw new ArgumentException("Cannot append a drawing context to itself.", nameof(other));
        _operations.AddRange(other._operations);
    }

    public void DrawPreviewFrame(ICapturedDrawingFrame frame, double width, double height,
        PreviewSelectionOutline? selected, PreviewInsertionMarker? insertion,
        PreviewDesignerInsertionMarker? designerInsertion = null)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(frame);
        var viewport = new LogicalBounds(0, 0, width, height);
        using var nested = new VulkanDrawingContext(_publicScale, _offsetX + _origin.X, _offsetY + _origin.Y,
            viewport, _clip);
        frame.Draw(nested, viewport);
        if (selected is { } bounds)
        {
            using (nested.BeginControl(viewport, bounds.Clip))
            {
                var outline = new RgbColor(255, 210, 60);
                const double edge = 2;
                LogicalBounds outlineBounds = bounds.Bounds;
                nested.FillRectangle(new LogicalBounds(outlineBounds.X, outlineBounds.Y, outlineBounds.Width, edge), outline);
                nested.FillRectangle(new LogicalBounds(outlineBounds.X, Math.Max(outlineBounds.Y, outlineBounds.Bottom - edge), outlineBounds.Width, edge), outline);
                nested.FillRectangle(new LogicalBounds(outlineBounds.X, outlineBounds.Y, edge, outlineBounds.Height), outline);
                nested.FillRectangle(new LogicalBounds(Math.Max(outlineBounds.X, outlineBounds.Right - edge), outlineBounds.Y, edge, outlineBounds.Height), outline);
            }
        }
        if (insertion is { } marker)
        {
            using (nested.BeginControl(viewport, marker.Clip))
            {
                var colour = new RgbColor(35, 220, 235);
                const double edge = 2;
                const double arm = 12;
                const double bracketHeight = 18;
                double x = marker.Bounds.X;
                double y = marker.Bounds.Y;
                nested.FillRectangle(new LogicalBounds(x, y, edge, bracketHeight), colour);
                nested.FillRectangle(new LogicalBounds(x, y, arm, edge), colour);
                nested.FillRectangle(new LogicalBounds(x, y + bracketHeight - edge, arm, edge), colour);
            }
        }
        if (designerInsertion is { } slot)
        {
            using (nested.BeginControl(viewport, slot.Clip))
            {
                var outline = new RgbColor(35, 220, 235);
                var contrast = new RgbColor(18, 24, 32);
                DrawOutline(slot.ParentBounds, contrast, 4);
                DrawOutline(new LogicalBounds(slot.ParentBounds.X + 4, slot.ParentBounds.Y + 4,
                    Math.Max(0, slot.ParentBounds.Width - 8), Math.Max(0, slot.ParentBounds.Height - 8)), outline, 2);
                nested.FillRectangle(slot.InsertionLine, contrast);
                LogicalBounds innerLine = slot.Axis == PreviewInsertionAxis.Horizontal
                    ? new LogicalBounds(slot.InsertionLine.X + 2, slot.InsertionLine.Y,
                        Math.Max(0, slot.InsertionLine.Width - 4), slot.InsertionLine.Height)
                    : new LogicalBounds(slot.InsertionLine.X, slot.InsertionLine.Y + 2,
                        slot.InsertionLine.Width, Math.Max(0, slot.InsertionLine.Height - 4));
                nested.FillRectangle(innerLine, outline);
            }
        }
        Append(nested);

        void DrawOutline(LogicalBounds bounds, RgbColor colour, double edge)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            nested.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, bounds.Width, edge), colour);
            nested.FillRectangle(new LogicalBounds(bounds.X, Math.Max(bounds.Y, bounds.Bottom - edge), bounds.Width, edge), colour);
            nested.FillRectangle(new LogicalBounds(bounds.X, bounds.Y, edge, bounds.Height), colour);
            nested.FillRectangle(new LogicalBounds(Math.Max(bounds.X, bounds.Right - edge), bounds.Y, edge, bounds.Height), colour);
        }
    }

    private PixelBounds ToLocalPixels(LogicalBounds bounds) => ToPixels(new LogicalBounds(
        _origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height));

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
        public void Dispose() { owner.VerifyDrawing(); owner._insideControl = false; owner._origin = default; }
    }
}
