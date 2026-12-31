using Gubb.Assets;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Drawing;

internal static class DrawingStyleCapture
{
    internal static bool HasDrawingGroup(UiElement root) =>
        root.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> opacity) && opacity.Value < 1 ||
        root.TryGetEffectiveStyle(StyleProperties.FilterBlur, out EffectiveStyle<double?> filter) && filter.Value is not null ||
        root.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur, out EffectiveStyle<double?> backdrop) && backdrop.Value is not null;

    internal static bool ApplyPaintEntry(List<CapturedControl> drawOrder,
        List<CapturedControl>? controls, int firstDrawOrderIndex, int firstControlIndex,
        DisplayTransform transform, IReadOnlyList<CapturedOpacityGroup> opacityGroups)
    {
        if (transform.IsIdentity && opacityGroups.Count == 0) return false;

        DisplayTransform? capturedTransform = transform.IsIdentity ? null : transform;
        for (int index = firstDrawOrderIndex; index < drawOrder.Count; index++)
            drawOrder[index] = drawOrder[index] with { Transform = capturedTransform, OpacityGroups = opacityGroups };

        if (capturedTransform is not null && controls is not null)
        {
            for (int index = firstControlIndex; index < controls.Count; index++)
                controls[index] = controls[index] with { Transform = capturedTransform };
        }

        return opacityGroups.Any(group => group.HasBlurSampling);
    }

    internal static CapturedControl CaptureSurface(UiElement root, LogicalBounds bounds,
        IReadOnlyList<CapturedOpacityGroup> opacityGroups) =>
        new(null, bounds, bounds,
            new CapturedBoxDecoration(GetEffective(root, StyleProperties.BackgroundColor),
                new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
                BackgroundImage: GetEffective(root, StyleProperties.BackgroundImage)),
            false, bounds, OpacityGroups: opacityGroups);

    internal static (LayoutPaintEntry Entry, DisplayTransform Transform,
        IReadOnlyList<CapturedOpacityGroup> OpacityGroups) PreparePaintEntry(
        BlockLayoutResult layout, LayoutPaintEntry entry, bool hasHostViewport,
        LogicalBounds viewport, bool rootHasDrawingGroup, bool hasActiveTransforms,
        IReadOnlyList<CapturedOpacityGroup> previousOpacityGroups)
    {
        DisplayTransform transform = hasActiveTransforms
            ? layout.GetDisplayTransform(entry.Owner)
            : DisplayTransform.Identity;
        IReadOnlyList<CapturedOpacityGroup> groups = layout.HasDrawingGroupContexts || rootHasDrawingGroup
            ? CaptureOpacityGroups(entry.Owner, layout,
                hasHostViewport ? viewport : null, hasHostViewport ? viewport : null,
                previousOpacityGroups)
            : Array.Empty<CapturedOpacityGroup>();

        double supportX = FilterSupport(groups, horizontal: true);
        double supportY = FilterSupport(groups, horizontal: false);
        bool hasFilterSupport = supportX > 0 || supportY > 0;
        if (!hasActiveTransforms && !hasFilterSupport) return (entry, transform, groups);

        LayoutPaintEntry projected = hasFilterSupport
            ? layout.ProjectFilterPaintEntry(entry, hasHostViewport ? viewport : entry.Clip, supportX, supportY)
            : layout.ProjectEntry(entry, transform);
        if (ReferenceEquals(projected, entry)) return (entry, transform, groups);

        LogicalBounds clip = projected.Clip;
        LogicalBounds ancestorClip = projected.AncestorClip;
        if (hasHostViewport && !hasFilterSupport)
        {
            clip = clip.Intersect(viewport);
            ancestorClip = ancestorClip.Intersect(viewport);
        }
        LogicalBounds sourceClip = transform.IsInvertible ? transform.InverseMap(clip) : default;
        LogicalBounds sourceAncestorClip = transform.IsInvertible
            ? transform.InverseMap(ancestorClip) : default;
        return (entry with { Clip = sourceClip, AncestorClip = sourceAncestorClip }, transform, groups);
    }

    internal static IReadOnlyList<CapturedOpacityGroup> CaptureOpacityGroups(UiElement owner,
        BlockLayoutResult? layout = null, LogicalBounds? fallbackBounds = null,
        LogicalBounds? fallbackClip = null,
        IReadOnlyList<CapturedOpacityGroup>? previousGroups = null)
    {
        List<CapturedOpacityGroup>? groups = null;
        for (UiElement? current = owner; current is not null; current = current.Parent as UiElement)
        {
            double opacity = current.TryGetEffectiveStyle(StyleProperties.Opacity,
                out EffectiveStyle<double> opacityStyle) ? opacityStyle.Value : 1;
            double? filter = current.TryGetEffectiveStyle(StyleProperties.FilterBlur,
                out EffectiveStyle<double?> filterStyle) ? filterStyle.Value : null;
            double? backdrop = current.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur,
                out EffectiveStyle<double?> backdropStyle) ? backdropStyle.Value : null;
            ShapeContour? shape = layout?.GetShapeContour(current);
            if (opacity >= 1 && filter is null && backdrop is null && shape is null) continue;

            // Captured groups are outermost-first, so the last owner is the nearest shared ancestor.
            if (groups is null && previousGroups is { Count: > 0 } &&
                ReferenceEquals(current, previousGroups[^1].Owner))
                return previousGroups;

            DisplayTransform transform = layout?.GetDisplayTransform(current) ?? DisplayTransform.Identity;
            bool hasFallbackGeometry = current is UiRoot || layout is null && ReferenceEquals(current, owner);
            RoundedBoxContour panel = default;
            LogicalBounds? clip = null;
            if (layout is not null && layout.TryGetDisplayBounds(current, out LayoutBox displayBox))
            {
                RoundedBoxContour sourcePanel = RoundedBoxContour.FromRadii(displayBox.BorderBox,
                    GetBorderRadii(current));
                panel = sourcePanel.Map(transform);
                if (filter is not null && layout.TryGetProjectedFilterClip(current, out LogicalBounds filterClip))
                    clip = filterClip;
                else if (filter is null && layout.TryGetProjectedAncestorClip(current, out LogicalBounds projectedClip))
                    clip = projectedClip;
            }
            else if (fallbackBounds is { } bounds && hasFallbackGeometry)
                panel = RoundedBoxContour.FromRadii(bounds, GetBorderRadii(current));

            if (clip is null && filter is null && fallbackClip is { } defaultClip && hasFallbackGeometry)
                clip = defaultClip;
            groups ??= [];
            if (opacity < 1 || filter is not null || backdrop is not null)
                groups.Add(new CapturedOpacityGroup(current, opacity,
                    ScaleBlur(filter, Math.Abs(transform.ScaleX)), ScaleBlur(filter, Math.Abs(transform.ScaleY)),
                    ScaleBlur(backdrop, Math.Abs(transform.ScaleX)), ScaleBlur(backdrop, Math.Abs(transform.ScaleY)),
                    panel, clip));

            // The list is reversed below. Clip the whole filtered result, including descendants.
            if (shape is not null) groups.Add(new CapturedOpacityGroup(current, 1, Shape: shape));
        }
        if (groups is null) return Array.Empty<CapturedOpacityGroup>();
        groups.Reverse();
        return groups;
    }

    private static double ScaleBlur(double? blur, double scale)
    {
        if (blur is not { } sigma || sigma <= 0 || scale <= 0) return 0;
        double maximum = double.MaxValue / 3;
        if (!double.IsFinite(scale) || sigma > maximum / scale) return maximum;
        return sigma * scale;
    }

    private static double FilterSupport(IReadOnlyList<CapturedOpacityGroup> groups, bool horizontal)
    {
        double support = 0;
        for (int index = 0; index < groups.Count; index++)
        {
            CapturedOpacityGroup group = groups[index];
            double amount = horizontal ? group.FilterX : group.FilterY;
            double next = support + amount * 3;
            support = double.IsFinite(next) ? next : double.MaxValue;
        }
        return support;
    }

    internal static void CaptureInline(List<CapturedControl> destination, PreparedInlineParagraph inline,
        LogicalBounds bounds, LogicalBounds clip, LogicalBounds? contentBounds, bool presentationCapture)
    {
        BlockLayout.ValidateInlineOwnerPaintStyles(inline.Owners, skip: 1);
        if (presentationCapture &&
            (!bounds.Intersects(clip) || contentBounds is { } content && !content.Intersects(clip))) return;
        LogicalBounds localContent = contentBounds is { } box
            ? new LogicalBounds(box.X - bounds.X, box.Y - bounds.Y, box.Width, box.Height)
            : new LogicalBounds(0, 0, bounds.Width, bounds.Height);
        destination.Add(new CapturedControl(CapturePreparedInlineContent(inline), bounds,
            localContent, null, false, clip));
    }

    internal static void CaptureMarker(List<CapturedControl> destination, PreparedListMarker marker,
        LogicalBounds clip, bool presentationCapture)
    {
        if (GetEffective(marker.Owner, StyleProperties.Visibility) != VisibilityMode.Visible) return;
        if (presentationCapture && !marker.Bounds.Intersects(clip)) return;
        RgbaColor colour = GetEffective(marker.Owner, StyleProperties.Color);
        destination.Add(new CapturedControl(new PreparedLabelDrawing(marker.Text, colour), marker.Bounds,
            new LogicalBounds(0, 0, marker.Bounds.Width, marker.Bounds.Height), null, false, clip));
    }

    internal static PreparedInlineDrawing CapturePreparedInlineContent(PreparedInlineParagraph inline)
    {
        RgbaColor[] palette = inline.Owners.Select(owner => GetEffective(owner, StyleProperties.Color)).ToArray();
        RgbaColor?[] backgrounds = inline.Owners.Select(owner => GetEffective(owner, StyleProperties.BackgroundColor)).ToArray();
        bool[] visibleOwners = inline.Owners.Select(owner =>
            GetEffective(owner, StyleProperties.Visibility) == VisibilityMode.Visible).ToArray();
        return new PreparedInlineDrawing(inline.Text, Array.AsReadOnly(palette),
            Array.AsReadOnly(backgrounds), Array.AsReadOnly(visibleOwners));
    }

    internal static void CaptureDecoration(List<CapturedControl> destination, UiElement element,
        LayoutPaintEntry entry, bool visible, bool presentationCapture, BlockLayoutResult layout,
        UiElement root, LogicalBounds? popupContentBounds)
    {
        if (!visible)
            return;

        BoxShadowList? shadow = GetEffective(element, StyleProperties.BoxShadow);
        bool faceIntersects = true;
        if (presentationCapture)
        {
            faceIntersects = shadow is { } capturedShadow
                ? BoxShadowPainter.InkBounds(entry.Bounds, capturedShadow).Intersects(entry.AncestorClip)
                : entry.Bounds.Intersects(entry.Clip);
        }

        RgbaColor? simpleFill = null;
        CapturedBoxDecoration? decoration = null;
        if (faceIntersects)
            decoration = CaptureBoxDecoration(element, UsesCompiledButtonFace(element), layout, entry.Bounds,
                shadow, allowSimpleFill: true, out simpleFill);

        if (simpleFill is { } fill)
            destination.Add(new CapturedControl(new RectangleDrawing(fill), entry.Bounds,
                new LogicalBounds(0, 0, entry.Bounds.Width, entry.Bounds.Height), null, false, entry.AncestorClip));
        else if (decoration is not null)
        {
            LogicalBounds clip = PopupDecorationClip(element, entry, decoration, layout, root, popupContentBounds);
            destination.Add(new CapturedControl(null, entry.Bounds, default, decoration, false, clip));
        }
        else if (HasBlur(element))
            destination.Add(new CapturedControl(null, entry.Bounds, default, null, false, entry.AncestorClip));

        if (!element.CanDrawFocusOutline ||
            !element.TryGetEffectiveStyle(StyleProperties.Outline, out EffectiveStyle<OutlineStyle?> outlineStyle) ||
            element.ResolveFocusOutline(outlineStyle.Value, outlineStyle.Source) is not { Width: > 0 } outline) return;
        if (outline.Colour is null)
            outline = outline with { Colour = GetEffective(element, StyleProperties.Color) };
        double offset = GetEffective(element, StyleProperties.OutlineOffset);
        if (offset < 0) return;
        CaptureOutline(destination, outline, offset, GetBorderRadii(element), entry.Bounds, entry.AncestorClip);

        static bool HasBlur(UiElement element) =>
            element.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur,
                out EffectiveStyle<double?> backdrop) && backdrop.Value is > 0 ||
            element.TryGetEffectiveStyle(StyleProperties.FilterBlur,
                out EffectiveStyle<double?> filter) && filter.Value is > 0;
    }

    private static LogicalBounds PopupDecorationClip(UiElement element, LayoutPaintEntry entry,
        CapturedBoxDecoration decoration, BlockLayoutResult layout, UiElement root,
        LogicalBounds? popupContentBounds)
    {
        LogicalBounds clip = entry.AncestorClip;
        if (popupContentBounds is not { } content || !ReferenceEquals(element.Parent, root)) return clip;
        if (decoration.Shadow is not { } shadows || !shadows.Any(static layer => !layer.Inset)) return clip;

        // The shadow and the pane face share a clip. Keep shifted or oversized faces inside the list.
        DisplayTransform transform = layout.GetDisplayTransform(element);
        LogicalBounds face = entry.Bounds;
        if (!transform.IsInvertible || !clip.Contains(face.X, face.Y) ||
            face.Right > clip.Right || face.Bottom > clip.Bottom)
            return clip;

        // Only the fitted popup viewport can grow. CSS overflow clips still apply.
        if (layout.TryGetProjectedFilterClip(element, out LogicalBounds ancestorClip))
            content = content.Intersect(ancestorClip);
        return transform.InverseMap(content);
    }

    internal static void CaptureFocusOutline(List<CapturedControl> destination,
        CapturedFocusOutline? outline, LogicalBounds clip)
    {
        if (outline is not { } captured) return;
        CaptureOutline(destination, captured.Outline, captured.Offset, captured.Radii,
            captured.Bounds, clip, captured.FarEdgeColour);
    }

    internal static void CaptureOutline(List<CapturedControl> destination, OutlineStyle outline,
        double offset, BorderRadii radii, LogicalBounds bounds, LogicalBounds clip,
        RgbaColor? farEdgeColour = null)
    {
        if (radii.IsRounded)
            CaptureRoundedOutline(destination, outline, offset, radii, bounds, clip);
        else
            CaptureRectangularOutline(destination, outline, offset, bounds, clip, farEdgeColour);
    }

    private static void CaptureRoundedOutline(List<CapturedControl> destination,
        OutlineStyle outline, double offset, BorderRadii radii, LogicalBounds bounds, LogicalBounds clip)
    {
        if (clip.Width <= 0 || clip.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;
        if (!radii.IsUniform)
        {
            CaptureMixedRoundedOutline(destination, outline, offset, radii, bounds, clip);
            return;
        }

        double radius = radii.TopLeft;
        double halfWidth = bounds.Width / 2;
        double halfHeight = bounds.Height / 2;
        double centreX = bounds.X + halfWidth;
        double centreY = bounds.Y + halfHeight;
        double baseRadius = Math.Clamp(radius, 0, Math.Min(halfWidth, halfHeight));
        double innerHalfWidth = Math.Max(0, SaturatingAdd(halfWidth, offset));
        double innerHalfHeight = Math.Max(0, SaturatingAdd(halfHeight, offset));
        double outerHalfWidth = SaturatingAdd(innerHalfWidth, outline.Width);
        double outerHalfHeight = SaturatingAdd(innerHalfHeight, outline.Width);
        double innerRadius = Math.Clamp(SaturatingAdd(baseRadius, offset), 0,
            Math.Min(innerHalfWidth, innerHalfHeight));
        double outerRadius = Math.Clamp(SaturatingAdd(SaturatingAdd(baseRadius, offset), outline.Width), 0,
            Math.Min(outerHalfWidth, outerHalfHeight));
        if (baseRadius <= 0 || outerRadius <= 0)
        {
            CaptureRectangularOutline(destination, outline, offset, bounds, clip);
            return;
        }

        double left = Math.Max(clip.X, SaturatingSubtract(centreX, outerHalfWidth));
        double top = Math.Max(clip.Y, SaturatingSubtract(centreY, outerHalfHeight));
        double right = Math.Min(clip.Right, SaturatingAdd(centreX, outerHalfWidth));
        double bottom = Math.Min(clip.Bottom, SaturatingAdd(centreY, outerHalfHeight));
        if (right <= left || bottom <= top) return;

        var envelope = new LogicalBounds(left, top, right - left, bottom - top);
        if (!double.IsFinite(centreX - envelope.X) || !double.IsFinite(centreY - envelope.Y)) return;
        bool outerContains = RoundedContainsRectangle(envelope, centreX, centreY,
            outerHalfWidth, outerHalfHeight, outerRadius);
        bool innerContains = innerHalfWidth > 0 && innerHalfHeight > 0 &&
            RoundedContainsRectangle(envelope, centreX, centreY, innerHalfWidth, innerHalfHeight, innerRadius);
        if (innerContains) return;

        var drawing = new RoundedOutlineDrawing(centreX - envelope.X, centreY - envelope.Y,
            outerHalfWidth, outerHalfHeight, outerRadius, innerHalfWidth, innerHalfHeight, innerRadius,
            outline.Width, outerContains, outline.Colour!.Value);
        destination.Add(new CapturedControl(drawing, envelope,
            new LogicalBounds(0, 0, envelope.Width, envelope.Height), null, false, clip));
    }

    private static void CaptureMixedRoundedOutline(List<CapturedControl> destination,
        OutlineStyle outline, double offset, BorderRadii radii, LogicalBounds bounds, LogicalBounds clip)
    {
        double xOffset = Math.Max(offset, -bounds.Width / 2d);
        double yOffset = Math.Max(offset, -bounds.Height / 2d);
        double innerWidth = Math.Max(0, SaturatingAdd(bounds.Width, xOffset * 2));
        double innerHeight = Math.Max(0, SaturatingAdd(bounds.Height, yOffset * 2));
        double innerX = SaturatingSubtract(bounds.X, xOffset);
        double innerY = SaturatingSubtract(bounds.Y, yOffset);
        double outerWidth = SaturatingAdd(innerWidth, outline.Width * 2);
        double outerHeight = SaturatingAdd(innerHeight, outline.Width * 2);
        double outerX = SaturatingSubtract(innerX, outline.Width);
        double outerY = SaturatingSubtract(innerY, outline.Width);
        if (!double.IsFinite(innerX) || !double.IsFinite(innerY) ||
            !double.IsFinite(innerWidth) || !double.IsFinite(innerHeight) ||
            !double.IsFinite(outerX) || !double.IsFinite(outerY) ||
            !double.IsFinite(outerWidth) || !double.IsFinite(outerHeight)) return;

        var innerBounds = new LogicalBounds(innerX, innerY, innerWidth, innerHeight);
        var outerBounds = new LogicalBounds(outerX, outerY, outerWidth, outerHeight);
        RoundedBoxContour baseContour = RoundedBoxContour.FromRadii(bounds, radii);
        BorderRadii innerRadii = OffsetRadii(baseContour, offset);
        BorderRadii outerRadii = OffsetRadii(baseContour, SaturatingAdd(offset, outline.Width));
        RoundedBoxContour inner = RoundedBoxContour.FromRadii(innerBounds, innerRadii);
        RoundedBoxContour outer = RoundedBoxContour.FromRadii(outerBounds, outerRadii);
        LogicalBounds envelope = outerBounds.Intersect(clip);
        if (envelope.Width <= 0 || envelope.Height <= 0) return;

        outer = outer.Translate(-envelope.X, -envelope.Y);
        inner = inner.Translate(-envelope.X, -envelope.Y);
        var drawing = new ContourOutlineDrawing(outer, inner, outline.Colour!.Value);
        destination.Add(new CapturedControl(drawing, envelope,
            new LogicalBounds(0, 0, envelope.Width, envelope.Height), null, false, clip));
    }

    private static void CaptureRectangularOutline(List<CapturedControl> destination,
        OutlineStyle outline, double offset, LogicalBounds bounds, LogicalBounds clip,
        RgbaColor? farEdgeColour = null)
    {
        if (clip.Width == 0 || clip.Height == 0) return;
        double xOffset = Math.Max(offset, -bounds.Width / 2d);
        double yOffset = Math.Max(offset, -bounds.Height / 2d);
        double innerLeft = bounds.X - xOffset;
        double innerRight = bounds.Right + xOffset;
        double innerTop = bounds.Y - yOffset;
        double innerBottom = bounds.Bottom + yOffset;
        double outerLeft = innerLeft <= clip.X ? clip.X : Math.Max(clip.X, innerLeft - outline.Width);
        double outerRight = innerRight >= clip.Right ? clip.Right : Math.Min(clip.Right, innerRight + outline.Width);
        double outerTop = innerTop <= clip.Y ? clip.Y : Math.Max(clip.Y, innerTop - outline.Width);
        double outerBottom = innerBottom >= clip.Bottom ? clip.Bottom : Math.Min(clip.Bottom, innerBottom + outline.Width);
        if (outerRight <= outerLeft || outerBottom <= outerTop) return;

        innerLeft = Math.Clamp(innerLeft, outerLeft, outerRight);
        innerRight = Math.Clamp(innerRight, outerLeft, outerRight);
        innerTop = Math.Clamp(innerTop, outerTop, outerBottom);
        innerBottom = Math.Clamp(innerBottom, outerTop, outerBottom);
        var drawing = new RectangleDrawing(outline.Colour!.Value);
        CaptureStrip(destination, drawing, outerLeft, outerTop, outerRight, innerTop);
        ControlDrawing bottomDrawing = farEdgeColour is { } colour
            ? new RectangleDrawing(colour) : drawing;
        CaptureStrip(destination, bottomDrawing, outerLeft, innerBottom, outerRight, outerBottom);
        CaptureStrip(destination, drawing, outerLeft, innerTop, innerLeft, innerBottom);
        CaptureStrip(destination, drawing, innerRight, innerTop, outerRight, innerBottom);
    }

    private static void CaptureStrip(List<CapturedControl> destination, ControlDrawing drawing,
        double left, double top, double right, double bottom)
    {
        if (right <= left || bottom <= top) return;
        var strip = new LogicalBounds(left, top, right - left, bottom - top);
        destination.Add(new CapturedControl(drawing, strip,
            new LogicalBounds(0, 0, strip.Width, strip.Height), null, false, strip));
    }

    private static BorderRadii OffsetRadii(RoundedBoxContour contour, double offset) => new(
        OffsetRadius(contour.TopLeft.Horizontal, offset),
        OffsetRadius(contour.TopRight.Horizontal, offset),
        OffsetRadius(contour.BottomRight.Horizontal, offset),
        OffsetRadius(contour.BottomLeft.Horizontal, offset));

    private static double OffsetRadius(double radius, double offset) => radius == 0
        ? 0
        : Math.Max(0, SaturatingAdd(radius, offset));

    private static double SaturatingAdd(double left, double right)
    {
        double value = left + right;
        return double.IsFinite(value) ? value : right >= 0 ? double.MaxValue : -double.MaxValue;
    }

    private static double SaturatingSubtract(double left, double right)
    {
        double value = left - right;
        return double.IsFinite(value) ? value : right >= 0 ? -double.MaxValue : double.MaxValue;
    }

    private static bool RoundedContainsRectangle(LogicalBounds rect, double centreX, double centreY,
        double halfWidth, double halfHeight, double radius)
    {
        const double clearance = 1;
        if (halfWidth <= 0 || halfHeight <= 0) return false;
        return Contains(rect.X, rect.Y) && Contains(rect.Right, rect.Y) &&
            Contains(rect.X, rect.Bottom) && Contains(rect.Right, rect.Bottom);

        bool Contains(double x, double y)
        {
            double dx = Math.Abs(x - centreX);
            double dy = Math.Abs(y - centreY);
            if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
            if (dx > halfWidth || dy > halfHeight) return false;
            double cornerX = dx - halfWidth + radius;
            double cornerY = dy - halfHeight + radius;
            if (!double.IsFinite(cornerX) || !double.IsFinite(cornerY)) return false;
            double outsideX = Math.Max(0, cornerX);
            double outsideY = Math.Max(0, cornerY);
            double scale = Math.Max(outsideX, outsideY);
            double distance = scale == 0 ? 0 : scale * Math.Sqrt(
                (outsideX / scale) * (outsideX / scale) + (outsideY / scale) * (outsideY / scale));
            distance += Math.Min(Math.Max(cornerX, cornerY), 0) - radius;
            return double.IsFinite(distance) && distance <= -clearance;
        }
    }

    internal static ControlDrawing CaptureExtensionDrawingSequence(CustomContentDrawingCapture extension,
        Func<ControlDrawing?>? captureBase)
    {
        ControlDrawing? firstDrawing = null;
        List<ControlDrawing>? drawings = null;

        void AddDrawing(ControlDrawing drawing)
        {
            if (firstDrawing is null)
            {
                firstDrawing = drawing;
                return;
            }

            if (drawings is null)
            {
                drawings = [firstDrawing, drawing];
                return;
            }

            drawings.Add(drawing);
        }

        ControlDrawing? stock = null;
        bool stockCaptured = false;
        try
        {
            ReadOnlyMemory<CustomDrawingCommand> remaining = extension.Commands;
            while (!remaining.IsEmpty)
            {
                if (CustomContentDrawingCommands.TakeNext(ref remaining) is { } commands)
                {
                    AddDrawing(new CustomControlDrawing(commands, extension.Padding.Left, extension.Padding.Top));
                    continue;
                }

                if (!stockCaptured)
                {
                    stock = captureBase?.Invoke();
                    stockCaptured = true;
                }

                if (stock is not null) AddDrawing(stock);
            }

            return drawings is not null
                ? new SequentialControlDrawing(Array.AsReadOnly(drawings.ToArray()))
                : firstDrawing ?? new CustomControlDrawing(ReadOnlyMemory<CustomDrawingCommand>.Empty,
                    extension.Padding.Left, extension.Padding.Top);
        }
        catch (Exception captureError)
        {
            List<Exception>? cleanupErrors = null;
            if (stockCaptured && stock is IDisposable disposable)
            {
                try { disposable.Dispose(); }
                catch (Exception error) { cleanupErrors = [error]; }
            }

            if (cleanupErrors is { Count: > 0 })
                throw new AggregateException("Custom drawing capture and resource cleanup both failed.",
                    [captureError, .. cleanupErrors]);
            throw;
        }
    }

    internal static ControlDrawing? CaptureExtensionBlockDrawing(List<CapturedControl> drawOrder,
        BlockLayoutResult layout, LayoutPaintEntry entry, LayoutBox box,
        CustomContentDrawingCapture extension, ControlDrawingCaptureContext? stockContext,
        CapturedRoundedClip? roundedClipReference)
    {
        UiElement element = entry.Element!;
        Control? control = element as Control;
        LogicalBounds contentBounds = new(box.ContentBox.X - box.BorderBox.X,
            box.ContentBox.Y - box.BorderBox.Y, box.ContentBox.Width, box.ContentBox.Height);
        LogicalBounds? paddedContent = null;
        CapturedControl? guide = null;
        ControlDrawing? stockDrawing = null;
        bool baseCaptured = false;
        int firstDrawOrderIndex = drawOrder.Count;
        ReadOnlyMemory<CustomDrawingCommand> remaining = extension.Commands;

        while (!remaining.IsEmpty)
        {
            if (CustomContentDrawingCommands.TakeNext(ref remaining) is { } commands)
            {
                paddedContent ??= new LogicalBounds(
                    contentBounds.X - extension.Padding.Left,
                    contentBounds.Y - extension.Padding.Top,
                    contentBounds.Width + extension.Padding.Left + extension.Padding.Right,
                    contentBounds.Height + extension.Padding.Top + extension.Padding.Bottom);
                var drawing = new CustomControlDrawing(commands, extension.Padding.Left, extension.Padding.Top);
                drawOrder.Add(new CapturedControl(drawing, box.BorderBox, paddedContent.Value, null,
                    control?.CaptureForceDrawWhenOffscreen ?? false, entry.Clip, element, roundedClipReference));
                continue;
            }

            bool firstBaseMarker = !baseCaptured;
            if (firstBaseMarker)
            {
                if (element.CaptureCompletedLayoutDrawing(layout, box.ContentBox,
                        out LogicalBounds guideClip) is { } completedDrawing)
                {
                    guide = new CapturedControl(completedDrawing, box.BorderBox, contentBounds,
                        null, false, guideClip, element);
                }
                baseCaptured = true;
            }

            if (guide is { } completedGuide)
                drawOrder.Add(completedGuide);

            if (firstBaseMarker)
            {
                if (stockContext is { } context && control is not null)
                    stockDrawing = control.CaptureDrawing(context);
                else if (control is null &&
                    layout.PreparedInline.TryGetValue(element, out PreparedInlineParagraph? inline))
                {
                    BlockLayout.ValidateInlineOwnerPaintStyles(inline.Owners, skip: 1);
                    stockDrawing = CapturePreparedInlineContent(inline);
                }
            }

            if (stockDrawing is not null)
                drawOrder.Add(new CapturedControl(stockDrawing, box.BorderBox, contentBounds, null,
                    control?.CaptureForceDrawWhenOffscreen ?? false, entry.Clip, element, roundedClipReference));
        }

        if (drawOrder.Count == firstDrawOrderIndex)
            drawOrder.Add(new CapturedControl(null, box.BorderBox, contentBounds, null,
                false, entry.Clip, element));

        return stockDrawing;
    }

    internal static CheckBoxDrawing CaptureCheckBoxDrawing(UiElement element, bool isChecked, bool isPressed,
        bool hasFocus, bool separateBlockDecoration, bool isIndeterminate = false, bool isSwitch = false)
    {
        RgbaColor foreground = GetEffective(element, StyleProperties.Color, FrameworkStyleDefaults.Foreground);
        RgbColor focusOutline = GetEffective(element, StyleProperties.CheckBoxFocusFallbackColor,
            FrameworkStyleDefaults.CheckBoxFocusFallbackColorValue);
        RgbaColor? background = separateBlockDecoration ? null :
            GetEffective(element, StyleProperties.BackgroundColor, (RgbaColor?)null);
        return new CheckBoxDrawing(isChecked, isPressed, hasFocus, foreground, ControlDrawing.ToOpaque(focusOutline),
            background, CaptureChoiceArtwork(element, explicitChoiceGeometry: true),
            GetEffective(element, StyleProperties.ChoiceMarkerSize, FrameworkStyleDefaults.ChoiceMarkerSizeValue),
            GetEffective(element, StyleProperties.ChoiceMarkerInset, FrameworkStyleDefaults.ChoiceMarkerInsetValue),
            GetEffective(element, StyleProperties.ChoiceMarkerEdge, FrameworkStyleDefaults.ChoiceMarkerEdgeValue),
            GetEffective(element, StyleProperties.CheckBoxMarkExtent, FrameworkStyleDefaults.CheckBoxMarkExtentValue),
            GetEffective(element, StyleProperties.CheckBoxFocusEdge, FrameworkStyleDefaults.CheckBoxFocusEdgeValue),
            isIndeterminate, isSwitch);
    }

    internal static void RejectUnsupportedGradient(UiElement element, string role)
    {
        if (!element.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> image) ||
            image.Value is null) return;
        string source = image.Source.Selector is { Length: > 0 } selector
            ? $"winning selector '{selector}'" : $"winning origin '{image.Source.Origin}'";
        throw new NotSupportedException($"CSS background-image is unsupported for a {role} ({source}).");
    }

    internal static CapturedBoxDecoration? CaptureBoxDecoration(UiElement element, bool suppressThemeFace = false)
    {
        // A combined draw already uses its drawing slot for content.
        BoxShadowList? shadow = GetEffective(element, StyleProperties.BoxShadow);
        return CaptureBoxDecoration(element, suppressThemeFace, layoutSnapshot: null, borderBounds: null, shadow,
            allowSimpleFill: false, out _);
    }

    private static CapturedBoxDecoration? CaptureBoxDecoration(UiElement element, bool suppressThemeFace,
        BlockLayoutResult? layoutSnapshot, LogicalBounds? borderBounds, BoxShadowList? shadow,
        bool allowSimpleFill, out RgbaColor? simpleFill)
    {
        simpleFill = null;
        RgbaColor? background = GetEffective(element, StyleProperties.BackgroundColor);
        bool hasBackgroundImage = element.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssGradient?> image);
        CssGradient? backgroundImage = hasBackgroundImage
            ? image.Value : StyleProperties.BackgroundImage.InitialValue;
        if (hasBackgroundImage &&
            image.Source.Origin == StyleOrigin.Theme &&
            ((element.HasGeneratedTabChromeArtwork &&
              element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> tabAppearance) &&
              tabAppearance.Value == ControlAppearance.None &&
              tabAppearance.Source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition) ||
             (suppressThemeFace && ShouldSuppressCompiledButtonThemeImage(element))))
        {
            backgroundImage = null;
        }

        RgbaColor? foreground = null;
        CapturedBorderEdge left = CaptureEdge(element, ref foreground, LayoutProperties.BorderLeftWidth,
            LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftColor);
        CapturedBorderEdge right = CaptureEdge(element, ref foreground, LayoutProperties.BorderRightWidth,
            LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
        CapturedBorderEdge top = CaptureEdge(element, ref foreground, LayoutProperties.BorderTopWidth,
            LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopColor);
        CapturedBorderEdge bottom = CaptureEdge(element, ref foreground, LayoutProperties.BorderBottomWidth,
            LayoutProperties.BorderBottomStyle, LayoutProperties.BorderBottomColor);
        bool hasBorder = left.Width > 0 || right.Width > 0 || top.Width > 0 || bottom.Width > 0;
        bool hasOtherPaint = hasBorder || backgroundImage is not null || shadow is not null;
        if (background is null && !hasOtherPaint)
            return null;

        BorderRadii radii = GetBorderRadii(element);
        if (allowSimpleFill && !hasOtherPaint && !radii.IsRounded)
        {
            simpleFill = background;
            return null;
        }

        CapturedBoxDecoration decoration = new CapturedBoxDecoration(background, left, right, top, bottom,
            radii, shadow, backgroundImage);
        if (element.Parent is not UiElement parent)
            return decoration;

        // Joining a selected tab to its page can remove the last painted edge.
        decoration = parent.AdjustChildBoxDecoration(element, decoration, layoutSnapshot, borderBounds);
        hasBorder = decoration.Left.Width > 0 || decoration.Right.Width > 0 ||
            decoration.Top.Width > 0 || decoration.Bottom.Width > 0;
        return decoration.Background is null && decoration.BackgroundImage is null && !hasBorder && decoration.Shadow is null
            ? null : decoration;
    }

    internal static DrawingSurfaceCapture CaptureDrawingSurface(UiElement element, in LayoutBox layoutBox)
    {
        BorderRadii radii = GetBorderRadii(element);
        if (!radii.IsRounded) return new DrawingSurfaceCapture(null, null);

        LogicalBounds borderBounds = layoutBox.BorderBox;
        LogicalBounds paddingBounds = layoutBox.PaddingBox;
        LogicalBounds contentBounds = layoutBox.ContentBox;
        RoundedBoxContour border = RoundedBoxContour.FromRadii(
            new LogicalBounds(0, 0, borderBounds.Width, borderBounds.Height), radii);
        RoundedBoxContour contentClip = border.Inset(
            paddingBounds.X - borderBounds.X, paddingBounds.Y - borderBounds.Y,
            Math.Max(0, borderBounds.Right - paddingBounds.Right),
            Math.Max(0, borderBounds.Bottom - paddingBounds.Bottom));
        RoundedBoxContour contentContour = border.Inset(
            contentBounds.X - borderBounds.X, contentBounds.Y - borderBounds.Y,
            Math.Max(0, borderBounds.Right - contentBounds.Right),
            Math.Max(0, borderBounds.Bottom - contentBounds.Bottom));
        contentContour = contentContour.Translate(-(contentBounds.X - borderBounds.X),
            -(contentBounds.Y - borderBounds.Y));
        return new DrawingSurfaceCapture(contentClip, contentContour);
    }

    internal static RoundedBoxContour? CaptureEditorDragClip(UiElement element, LogicalBounds borderBounds)
    {
        BorderRadii radii = GetBorderRadii(element);
        if (!radii.IsRounded) return null;
        RgbaColor foreground = GetEffective(element, StyleProperties.Color);
        CapturedBorderEdge left = CaptureEdge(element, foreground, LayoutProperties.BorderLeftWidth,
            LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftColor);
        CapturedBorderEdge right = CaptureEdge(element, foreground, LayoutProperties.BorderRightWidth,
            LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
        CapturedBorderEdge top = CaptureEdge(element, foreground, LayoutProperties.BorderTopWidth,
            LayoutProperties.BorderTopStyle, LayoutProperties.BorderTopColor);
        CapturedBorderEdge bottom = CaptureEdge(element, foreground, LayoutProperties.BorderBottomWidth,
            LayoutProperties.BorderBottomStyle, LayoutProperties.BorderBottomColor);
        return RoundedBoxContour.FromRadii(
                new LogicalBounds(0, 0, borderBounds.Width, borderBounds.Height), radii)
            .Inset(left.Width, top.Width, right.Width, bottom.Width);
    }

    internal static BorderRadii GetBorderRadii(UiElement element, BorderRadii fallback = default) => new(
        GetEffective(element, StyleProperties.BorderTopLeftRadius, fallback.TopLeft),
        GetEffective(element, StyleProperties.BorderTopRightRadius, fallback.TopRight),
        GetEffective(element, StyleProperties.BorderBottomRightRadius, fallback.BottomRight),
        GetEffective(element, StyleProperties.BorderBottomLeftRadius, fallback.BottomLeft));

    internal static RoundedBoxContour? CaptureEditorTextClip(RoundedBoxContour? contentContour,
        double privateFrameWidth) => contentContour is { } contour
            ? contour.Inset(privateFrameWidth, privateFrameWidth, privateFrameWidth, privateFrameWidth)
            : null;

    internal static CapturedBorderEdge CaptureEdge(UiElement element, RgbaColor foreground,
        StyleProperty<LayoutLength> widthProperty, StyleProperty<LayoutBorderStyle> styleProperty,
        StyleProperty<RgbaColor?> colourProperty)
    {
        RgbaColor? resolvedForeground = foreground;
        return CaptureEdge(element, ref resolvedForeground, widthProperty, styleProperty, colourProperty);
    }

    private static CapturedBorderEdge CaptureEdge(UiElement element, ref RgbaColor? foreground,
        StyleProperty<LayoutLength> widthProperty, StyleProperty<LayoutBorderStyle> styleProperty,
        StyleProperty<RgbaColor?> colourProperty)
    {
        if (GetEffective(element, styleProperty) != LayoutBorderStyle.Solid)
            return new CapturedBorderEdge(0, null);

        LayoutLength width = GetEffective(element, widthProperty);
        if (width.Kind != LayoutLengthKind.Pixels)
            throw new InvalidOperationException($"Resolved '{widthProperty.Name}' must be an explicit pixel width for a solid border.");

        RgbaColor? colour = GetEffective(element, colourProperty);
        if (colour is null)
        {
            foreground ??= GetEffective(element, StyleProperties.Color);
            colour = foreground;
        }

        return new CapturedBorderEdge(width.Value, colour);
    }

    internal static CapturedBoxDecoration? CaptureRangeThumbImage(UiElement element,
        StyleProperty<CssGradient?> property)
    {
        if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<CssGradient?> effective) ||
            effective.Value is not { } image ||
            effective.Source.Origin == StyleOrigin.Theme && SuppressSuppliedRangeDecoration(element))
            return null;
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: image);
    }

    private static bool SuppressSuppliedRangeDecoration(UiElement element) =>
        IsAuthored(element, StyleProperties.Appearance) &&
        element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
        appearance.Value == ControlAppearance.None;

    internal static (RgbColor? Top, RgbColor? Bottom) CaptureCompiledSliderTrackEdges(UiElement element)
    {
        bool suppressThemeEdges = SuppressSuppliedRangeDecoration(element);
        return (CaptureEdge(StyleProperties.SliderTrackTopEdgeColor), CaptureEdge(StyleProperties.SliderTrackBottomEdgeColor));

        RgbColor? CaptureEdge(StyleProperty<RgbColor> property)
        {
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<RgbColor> edge)) return null;
            if (IsAuthored(element, property)) return edge.Value;
            return !suppressThemeEdges && edge.Source.Origin == StyleOrigin.Theme ? edge.Value : null;
        }
    }

    internal static bool IsAuthored<T>(UiElement element, StyleProperty<T> property)
    {
        if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective)) return false;
        StyleSource source = effective.Source;
        UiElement? owner = source.InheritedFrom;
        while (source.Origin == StyleOrigin.Inherited && owner is not null)
        {
            if (!owner.TryGetEffectiveStyle(property, out EffectiveStyle<T> inherited)) return false;
            source = inherited.Source;
            owner = source.InheritedFrom;
        }
        return source.Origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition;
    }

    internal static bool HasAuthoredBorder(UiElement element) =>
        IsAuthored(element, LayoutProperties.BorderLeftWidth) || IsAuthored(element, LayoutProperties.BorderRightWidth) ||
        IsAuthored(element, LayoutProperties.BorderTopWidth) || IsAuthored(element, LayoutProperties.BorderBottomWidth) ||
        IsAuthored(element, LayoutProperties.BorderLeftStyle) || IsAuthored(element, LayoutProperties.BorderRightStyle) ||
        IsAuthored(element, LayoutProperties.BorderTopStyle) || IsAuthored(element, LayoutProperties.BorderBottomStyle) ||
        IsAuthored(element, LayoutProperties.BorderLeftColor) || IsAuthored(element, LayoutProperties.BorderRightColor) ||
        IsAuthored(element, LayoutProperties.BorderTopColor) || IsAuthored(element, LayoutProperties.BorderBottomColor);

    internal static ChoiceArtworkState? CaptureChoiceArtwork(UiElement element, bool explicitChoiceGeometry,
        bool radioMarkUsesFaceSlot = false, bool markImageUsesForeground = false)
    {
        RgbColor? face = element.TryGetEffectiveStyle(StyleProperties.ChoiceFaceColor, out EffectiveStyle<RgbColor?> faceStyle)
            ? faceStyle.Value : null;
        RgbColor? edge = element.TryGetEffectiveStyle(StyleProperties.ChoiceEdgeColor, out EffectiveStyle<RgbColor?> edgeStyle)
            ? edgeStyle.Value : null;
        RgbColor? farEdge = element.TryGetEffectiveStyle(StyleProperties.ChoiceFarEdgeColor, out EffectiveStyle<RgbColor?> farEdgeStyle)
            ? farEdgeStyle.Value : null;
        RgbColor? mark = element.TryGetEffectiveStyle(StyleProperties.ChoiceMarkColor, out EffectiveStyle<RgbColor?> markStyle)
            ? markStyle.Value : null;
        RgbColor? menuMark = element.TryGetEffectiveStyle(StyleProperties.MenuCheckColor, out EffectiveStyle<RgbColor?> menuStyle)
            ? menuStyle.Value : null;
        bool hasMarkImage = element.TryGetEffectiveStyle(StyleProperties.ChoiceMarkImage,
            out EffectiveStyle<IconImage?> markImageStyle) &&
            markImageStyle.Source.Origin != StyleOrigin.Initial;
        CapturedIcon? markImage = null;
        bool explicitForeground = IsAuthored(element, StyleProperties.Color);
        bool explicitBorder = HasAuthoredBorder(element);
        bool explicitRadius = IsAuthored(element, StyleProperties.BorderRadius) ||
            StyleProperties.BorderRadiusCorners.Any(property => IsAuthored(element, property));
        bool appearanceNone = element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None && IsAuthored(element, StyleProperties.Appearance);
        bool canDrawFace = !explicitBorder && !explicitRadius && !appearanceNone;
        bool markUsesFaceSlot = canDrawFace && edge.HasValue &&
            (radioMarkUsesFaceSlot ? face.HasValue : face.HasValue || mark.HasValue || menuMark.HasValue);
        if (hasMarkImage && markImageStyle.Value is { } sourceImage)
        {
            RgbaColor foreground = GetEffective(element, StyleProperties.Color);
            RgbColor? explicitTint = markUsesFaceSlot && radioMarkUsesFaceSlot
                ? mark ?? edge
                : markUsesFaceSlot ? menuMark ?? mark : null;
            RgbaColor tint = !explicitForeground && !markImageUsesForeground && explicitTint is { } selected
                ? new RgbaColor(selected.R, selected.G, selected.B, byte.MaxValue)
                : foreground;
            markImage = sourceImage.Capture(tint, markImageStyle.Source.Origin == StyleOrigin.Framework);
        }
        if (face is null && edge is null && farEdge is null && mark is null && menuMark is null && !hasMarkImage) return null;
        double markerRadius = GetEffective(element, StyleProperties.CheckBoxMarkerRadius);

        bool explicitBackground = HasPresentedBackground(element);
        return new ChoiceArtworkState(face, edge, farEdge, mark, menuMark,
            explicitChoiceGeometry, markUsesFaceSlot,
            explicitBackground, explicitForeground, explicitBorder, explicitRadius, appearanceNone, markImage, hasMarkImage, markerRadius);
    }

    internal static bool UsesCompiledButtonFace(UiElement element) =>
        element.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> face) && face.Value;

    internal static bool TryGetManualGradientDecoration(UiElement element, out bool suppressThemeButtonFace)
    {
        suppressThemeButtonFace = false;
        bool isButton = element is Button or ToggleButton;
        if (UsesCompiledButtonFace(element))
        {
            suppressThemeButtonFace = true;
            return true;
        }

        if (!isButton && element is not ProgressBar) return false;
        if (!element.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
                out EffectiveStyle<CssGradient?> image) ||
            image.Value is null || image.Source.Origin != StyleOrigin.Theme) return false;

        suppressThemeButtonFace = isButton;
        return true;
    }

    private static bool ShouldSuppressCompiledButtonThemeImage(UiElement element)
    {
        if (HasPresentedBackground(element))
            return true;
        return element.TryGetEffectiveStyle(StyleProperties.Appearance, out EffectiveStyle<ControlAppearance> appearance) &&
            appearance.Value == ControlAppearance.None &&
            IsDirectlyPresented(appearance.Source.Origin);
    }

    private static bool HasPresentedBackground(UiElement element)
    {
        if (element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> presented) &&
            IsDirectlyPresented(presented.Source.Origin)) return true;
        return HasAuthoredColourReset(element, StyleProperties.BackgroundColor);
    }

    internal static bool HasAuthoredColourReset<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle stored) &&
        stored is EffectiveStyle<T> effective && effective.AuthoredColourReset;

    private static bool IsDirectlyPresented(StyleOrigin origin) =>
        origin is StyleOrigin.Author or StyleOrigin.Inline or StyleOrigin.Local or StyleOrigin.Transition;

    internal static T GetEffective<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : property.InitialValue;

    internal static T GetEffective<T>(UiElement element, StyleProperty<T> property, T fallback) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> effective) ? effective.Value : fallback;
}
