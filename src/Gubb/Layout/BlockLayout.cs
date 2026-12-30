using System.Collections.ObjectModel;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Layout;

/// <summary>Contains the margin, border, padding and content bounds calculated for one element.</summary>
public readonly record struct LayoutBox
{
    /// <summary>Creates a box using border and content bounds; padding defaults to content and margin to border.</summary>
    /// <param name="borderBox">The outer border bounds.</param>
    /// <param name="contentBox">The inner content bounds.</param>
    public LayoutBox(LogicalBounds borderBox, LogicalBounds contentBox) : this(borderBox, contentBox, contentBox, borderBox) { }
    /// <summary>Creates a box with all four calculated bounds.</summary>
    /// <param name="borderBox">The border bounds.</param>
    /// <param name="contentBox">The content bounds.</param>
    /// <param name="paddingBox">The bounds inside the border and around content.</param>
    /// <param name="marginBox">The outer bounds including margins.</param>
    public LayoutBox(LogicalBounds borderBox, LogicalBounds contentBox, LogicalBounds paddingBox, LogicalBounds marginBox) =>
        (BorderBox, ContentBox, PaddingBox, MarginBox) = (borderBox, contentBox, paddingBox, marginBox);
    /// <summary>Gets the outer bounds including the border.</summary>
    public LogicalBounds BorderBox { get; }
    /// <summary>Gets the bounds available to the element's content.</summary>
    public LogicalBounds ContentBox { get; }
    /// <summary>Gets the bounds inside the border and around content.</summary>
    public LogicalBounds PaddingBox { get; }
    /// <summary>Gets the outer bounds including margins.</summary>
    public LogicalBounds MarginBox { get; }
    internal LayoutBox Offset(double x, double y) => new(Shift(BorderBox, x, y), Shift(ContentBox, x, y), Shift(PaddingBox, x, y), Shift(MarginBox, x, y));
    internal static LogicalBounds Shift(LogicalBounds b, double x, double y) => new(b.X + x, b.Y + y, b.Width, b.Height);
}

// Retain the diagnostic type consumed by the source/designer path.
internal sealed class LayoutValidationException : NotSupportedException
{
    public StyleSource? StyleSource { get; }
    public IReadOnlyList<int> TreePath { get; }
    private LayoutValidationException(string message, UiElement element, string property, FailureContext context) : base(context.Message)
    {
        StyleSource = context.StyleSource;
        TreePath = context.TreePath;
    }

    internal LayoutValidationException(string message, UiElement element, string property)
        : this(message, element, property, FailureContext.Create(message, element, property))
    {
    }

    private sealed record FailureContext(string Message, StyleSource? StyleSource, IReadOnlyList<int> TreePath)
    {
        internal static FailureContext Create(string message, UiElement element, string property)
        {
            IStyleProperty? definition = DefinitionFor(property);
            StyleSource? styleSource = null;
            if (definition is not null)
            {
                if (ReferenceEquals(definition, StyleProperties.BorderRadius))
                {
                    if (element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> radius))
                        styleSource = radius.Source;
                }
                else if (element.TryGetUnanimatedStyleBoxed(definition, out IEffectiveStyle effective))
                    styleSource = effective.Source;
            }
            var path = new List<int>();
            UiNode? current = element;
            while (current?.Parent is UiElement parent)
            {
                path.Add(parent.Children.ToList().FindIndex(child => ReferenceEquals(child, current)));
                current = parent;
            }
            path.Reverse();

            string details = $"Element {Describe(element)}, property '{property}'.";
            if (element.Parent is { } immediateParent)
                details += $" Immediate parent: {Describe(immediateParent)} (display {immediateParent.StoredDisplay}).";

            UiElement? owner = element.Parent;
            while (owner is not null && owner.Id is null)
                owner = owner.Parent;
            if (owner is not null && !ReferenceEquals(owner, element.Parent))
                details += $" Nearest named enclosing element: {Describe(owner)}.";

            if (styleSource is { Origin: not StyleOrigin.Initial } source)
            {
                string origin = source.Origin == StyleOrigin.Local ? "local style" : source.Selector is { Length: > 0 } selector
                    ? $"{source.Origin} selector '{selector}'" : source.Origin.ToString();
                details += $" Style source: {origin}.";
            }

            return new FailureContext($"{message} {details}", styleSource, Array.AsReadOnly(path.ToArray()));
        }

        private static IStyleProperty? DefinitionFor(string property) => property switch
        {
            "width" => LayoutProperties.Width, "height" => LayoutProperties.Height,
            "min-width" => LayoutProperties.MinWidth, "min-height" => LayoutProperties.MinHeight,
            "max-width" => LayoutProperties.MaxWidth, "max-height" => LayoutProperties.MaxHeight,
            "display" => LayoutProperties.Display, "overflow-y" => LayoutProperties.OverflowY, "overflow-x" => LayoutProperties.OverflowX, "flex-basis" => LayoutProperties.FlexBasis,
            "border-radius" => StyleProperties.BorderRadius,
            "position" => LayoutProperties.Position, "top" => LayoutProperties.Top, "right" => LayoutProperties.Right, "bottom" => LayoutProperties.Bottom, "left" => LayoutProperties.Left,
            "flex-grow" => LayoutProperties.FlexGrow, "flex-shrink" => LayoutProperties.FlexShrink,
            "align-items" => LayoutProperties.AlignItems, "align-self" => LayoutProperties.AlignSelf,
            "flex-direction" => LayoutProperties.Direction, "flex-wrap" => LayoutProperties.Wrap,
            "grid-template-columns" => LayoutProperties.GridTemplateColumns,
            "grid-column-start" => LayoutProperties.GridColumnStart, "grid-column-end" => LayoutProperties.GridColumnEnd,
            "table-layout" => LayoutProperties.TableLayout, "border-collapse" => LayoutProperties.BorderCollapse,
            "border-spacing" => LayoutProperties.BorderSpacing, "vertical-align" => LayoutProperties.VerticalAlign,
            "font-size" => StyleProperties.FontSize, "white-space" => StyleProperties.WhiteSpace,
            "z-index" => LayoutProperties.ZIndex, _ => null
        };

        private static string Describe(UiElement element)
        {
            string name = element.Id is { Length: > 0 } id ? $"#{id}" :
                element.Tag is { Length: > 0 } tag ? $"<{tag}>" : string.Empty;
            string classes = element.Classes.Count == 0 ? string.Empty : $".{string.Join('.', element.Classes)}";
            return $"{element.GetType().Name}{name}{classes}";
        }
    }
}

/// <summary>A completed layout snapshot with bounds and inline fragments for its elements.</summary>
public sealed class BlockLayoutResult
{
    private readonly IReadOnlyDictionary<UiElement, LayoutBox> _boxes;
    private readonly IReadOnlyList<ControlPlacement> _placements;
    private readonly Dictionary<Control, PreparedTextLayout> _preparedText;
    private readonly IReadOnlyDictionary<UiElement, IReadOnlyList<LogicalBounds>> _fragments;
    private readonly IReadOnlyDictionary<UiElement, PreparedInlineParagraph> _preparedInline;
    private IReadOnlyList<UiElement> _drawOrder;
    private IReadOnlyList<LayoutPaintEntry> _paintOrder;
    private readonly IReadOnlyDictionary<UiElement, LayoutBox> _displayBoxes;
    private readonly IReadOnlyDictionary<UiElement, LogicalBounds> _clips;
    private IReadOnlyDictionary<UiElement, OwnerPaintIndices> _ownerPaintIndices;
    private readonly IReadOnlyDictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY, double ExtentY, double Height, double OffsetY)> _scrollStates;
    private IReadOnlyList<LayoutPaintEntry> _unstackedPaintOrder;
    private readonly IReadOnlyDictionary<UiElement, int> _visualOrder;
    private UiElement[] _stackingContextCandidates;
    private readonly Dictionary<UiElement, ShapeClip>? _shapeClips;
    private HashSet<UiElement> _drawingGroupContexts;
    private HashSet<UiElement> _stackingContexts;
    private readonly int _thread = Environment.CurrentManagedThreadId;

    private BlockLayoutResult(BlockLayoutResult source, List<ControlPlacement> placements,
        LayoutPaintEntry[] paintOrder, Dictionary<UiElement, LayoutBox> displayBoxes,
        Dictionary<UiElement, LogicalBounds> clips,
        Dictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX,
            OverflowMode ModeY, double ExtentY, double Height, double OffsetY)> scrollStates,
        LayoutPaintEntry[] unstackedPaintOrder)
    {
        _boxes = source._boxes;
        _placements = placements.AsReadOnly();
        _preparedText = new Dictionary<Control, PreparedTextLayout>(source._preparedText, ReferenceEqualityComparer.Instance);
        _fragments = source._fragments;
        _preparedInline = source._preparedInline;
        _drawOrder = source._drawOrder;
        _paintOrder = Array.AsReadOnly(paintOrder);
        _unstackedPaintOrder = Array.AsReadOnly(unstackedPaintOrder);
        _visualOrder = source._visualOrder;
        _stackingContextCandidates = source._stackingContextCandidates;
        _drawingGroupContexts = source._drawingGroupContexts;
        _stackingContexts = source._stackingContexts;
        _displayBoxes = new ReadOnlyDictionary<UiElement, LayoutBox>(displayBoxes);
        _shapeClips = CreateShapeClips(_drawingGroupContexts, displayBoxes);
        _clips = new ReadOnlyDictionary<UiElement, LogicalBounds>(clips);
        _ownerPaintIndices = source._ownerPaintIndices;
        _scrollStates = new ReadOnlyDictionary<UiElement,
            (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY,
                double ExtentY, double Height, double OffsetY)>(scrollStates);
    }

    internal BlockLayoutResult(Dictionary<UiElement, LayoutBox> boxes, List<ControlPlacement> placements,
        Dictionary<Control, PreparedTextLayout> text, Dictionary<UiElement, IReadOnlyList<LogicalBounds>> fragments,
        Dictionary<UiElement, PreparedInlineParagraph> inline, List<UiElement> drawOrder, List<LayoutPaintEntry> paintOrder,
        Dictionary<UiElement, LayoutBox> displayBoxes, Dictionary<UiElement, LogicalBounds> clips,
        Dictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY, double ExtentY, double Height, double OffsetY)> scrollStates,
        IReadOnlyList<LayoutPaintEntry> unstackedPaintOrder, IReadOnlyDictionary<UiElement, int> visualOrder)
    {
        _boxes = new ReadOnlyDictionary<UiElement, LayoutBox>(boxes); _placements = Array.AsReadOnly(placements.ToArray());
        _preparedText = text;
        _fragments = new ReadOnlyDictionary<UiElement, IReadOnlyList<LogicalBounds>>(fragments);
        _preparedInline = new ReadOnlyDictionary<UiElement, PreparedInlineParagraph>(inline);
        _drawOrder = Array.AsReadOnly(drawOrder.ToArray());
        _paintOrder = Array.AsReadOnly(paintOrder.ToArray());
        _unstackedPaintOrder = unstackedPaintOrder;
        _visualOrder = visualOrder;
        _stackingContextCandidates = GetStackingContextCandidates(unstackedPaintOrder);
        _drawingGroupContexts = LayoutPaintOrder.GetDrawingGroupContexts(unstackedPaintOrder);
        _stackingContexts = LayoutPaintOrder.GetStackingContexts(unstackedPaintOrder);
        _displayBoxes = new ReadOnlyDictionary<UiElement, LayoutBox>(displayBoxes);
        _shapeClips = CreateShapeClips(_drawingGroupContexts, displayBoxes);
        _clips = new ReadOnlyDictionary<UiElement, LogicalBounds>(clips);
        _ownerPaintIndices = CreateOwnerPaintIndices(unstackedPaintOrder);
        _scrollStates = new ReadOnlyDictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY, double ExtentY, double Height, double OffsetY)>(scrollStates);
    }

    private static Dictionary<UiElement, ShapeClip>? CreateShapeClips(HashSet<UiElement> drawingGroups,
        IReadOnlyDictionary<UiElement, LayoutBox> displayBoxes)
    {
        Dictionary<UiElement, ShapeClip>? shapeClips = null;
        foreach (UiElement owner in drawingGroups)
        {
            ClipShape shape = BlockLayout.Get(owner, StyleProperties.ClipPath);
            if (shape == ClipShape.None || !displayBoxes.TryGetValue(owner, out LayoutBox box)) continue;

            // The isolated shape group has no image of the content behind its owner to sample.
            if (BlockLayout.Get(owner, StyleProperties.BackdropFilterBlur) > 0)
                throw BlockLayout.Error(owner, "backdrop-filter",
                    "A shape clip and backdrop blur on the same element are unsupported.");

            shapeClips ??= new(ReferenceEqualityComparer.Instance);
            shapeClips.Add(owner, new ShapeClip(shape, box.BorderBox));
        }

        return shapeClips;
    }

    // Scrolling moves entries but preserves their positions before stacking.
    private readonly record struct OwnerPaintIndices(int DecorationIndex, int ContentIndex);

    private static IReadOnlyDictionary<UiElement, OwnerPaintIndices> CreateOwnerPaintIndices(
        IReadOnlyList<LayoutPaintEntry> unstackedPaintOrder)
    {
        var entries = new Dictionary<UiElement, OwnerPaintIndices>(unstackedPaintOrder.Count, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < unstackedPaintOrder.Count; index++)
        {
            LayoutPaintEntry entry = unstackedPaintOrder[index];
            // Owners without a separate content entry use their first entry for clipping.
            if (!entries.TryGetValue(entry.Owner, out OwnerPaintIndices indices))
                indices = new(index, index);

            if (entry.ContentOnly)
                indices = indices with { ContentIndex = index };
            else if (entry.DecorationOnly)
                indices = indices with { DecorationIndex = index };

            entries[entry.Owner] = indices;
        }
        return new ReadOnlyDictionary<UiElement, OwnerPaintIndices>(entries);
    }

    private LayoutPaintEntry? GetOwnerClipEntry(UiElement owner) =>
        _ownerPaintIndices.TryGetValue(owner, out OwnerPaintIndices indices)
            ? _unstackedPaintOrder[indices.ContentIndex]
            : null;

    private void Verify(UiElement element)
    {
        if (Environment.CurrentManagedThreadId != _thread) throw new InvalidOperationException("Layout snapshots must be queried on their owner thread.");
        ArgumentNullException.ThrowIfNull(element); element.VerifyOwnerThread();
    }
    /// <summary>Gets the element's calculated box when it participated in this layout.</summary>
    /// <param name="element">An element on the layout's owner thread.</param>
    /// <param name="box">Receives the calculated bounds, or the default value if absent.</param>
    /// <returns><see langword="true"/> if the element has bounds in this snapshot.</returns>
    public bool TryGetBounds(UiElement element, out LayoutBox box) { Verify(element); return _boxes.TryGetValue(element, out box); }
    /// <summary>Gets bounds relative to another element's border-box origin.</summary>
    /// <param name="element">The element whose bounds are requested.</param>
    /// <param name="relativeTo">The element whose origin is subtracted.</param>
    /// <param name="box">Receives the relative bounds, or the default value if either element is absent.</param>
    /// <returns><see langword="true"/> if both elements have bounds in this snapshot.</returns>
    public bool TryGetBounds(UiElement element, UiElement relativeTo, out LayoutBox box)
    {
        Verify(element); Verify(relativeTo);
        if (_boxes.TryGetValue(element, out box) && _boxes.TryGetValue(relativeTo, out var origin))
        { box = box.Offset(-origin.BorderBox.X, -origin.BorderBox.Y); return true; }
        box = default; return false;
    }
    /// <summary>Gets the element's inline layout fragments in the snapshot's coordinate space.</summary>
    /// <param name="element">The element whose fragments are requested.</param>
    /// <param name="fragments">Receives the ordered fragments, or an empty list if absent.</param>
    /// <returns><see langword="true"/> if fragments were recorded for the element.</returns>
    public bool TryGetLayoutFragments(UiElement element, out IReadOnlyList<LogicalBounds> fragments)
    {
        Verify(element); if (_fragments.TryGetValue(element, out fragments!)) return true;
        fragments = Array.Empty<LogicalBounds>(); return false;
    }
    /// <summary>Gets inline fragments relative to another element's border-box origin.</summary>
    /// <param name="element">The element whose fragments are requested.</param>
    /// <param name="relativeTo">The element whose origin is subtracted.</param>
    /// <param name="fragments">Receives the ordered relative fragments, or an empty list if absent.</param>
    /// <returns><see langword="true"/> if both elements have the bounds and fragments needed.</returns>
    public bool TryGetLayoutFragments(UiElement element, UiElement relativeTo, out IReadOnlyList<LogicalBounds> fragments)
    {
        Verify(element); Verify(relativeTo);
        if (_fragments.TryGetValue(element, out var found) && _boxes.TryGetValue(relativeTo, out var origin))
        { fragments = Array.AsReadOnly(found.Select(f => LayoutBox.Shift(f, -origin.BorderBox.X, -origin.BorderBox.Y)).ToArray()); return true; }
        fragments = Array.Empty<LogicalBounds>(); return false;
    }
    internal IReadOnlyList<ControlPlacement> Placements => _placements;
    internal IReadOnlyDictionary<UiElement, PreparedInlineParagraph> PreparedInline => _preparedInline;
    internal IReadOnlyList<UiElement> DrawOrder => _drawOrder;
    internal IReadOnlyList<LayoutPaintEntry> PaintOrder => _paintOrder;
    internal bool HasDrawingGroupContexts => _drawingGroupContexts.Count != 0;
    internal IReadOnlyList<LayoutPaintEntry> GetCurrentPaintOrder(UiRoot root)
        => GetCurrentPaintOrder(root, out _);

    internal IReadOnlyList<LayoutPaintEntry> GetCurrentPaintOrder(UiRoot root, out bool hasActiveTransforms)
    {
        hasActiveTransforms = !BlockLayout.Get(root, StyleProperties.Transform).IsNone;
        bool retiredOwnersFound = false;
        bool drawingGroupsChanged = false;
        bool stackingChanged = false;
        foreach (UiElement element in _stackingContextCandidates)
        {
            if (element.IsDisposed || element.IsDetaching || element.OwnerThreadId != root.OwnerThreadId)
            {
                retiredOwnersFound = true;
                continue;
            }

            bool drawingGroup = BlockLayout.HasDrawingGroup(element);
            bool hasTransform = !BlockLayout.Get(element, StyleProperties.Transform).IsNone;
            hasActiveTransforms |= hasTransform;
            bool stackingContext = drawingGroup || hasTransform;
            drawingGroupsChanged |= drawingGroup != _drawingGroupContexts.Contains(element);
            stackingChanged |= stackingContext != _stackingContexts.Contains(element);
        }

        if (!retiredOwnersFound && !drawingGroupsChanged && !stackingChanged) return _paintOrder;

        if (retiredOwnersFound)
        {
            _unstackedPaintOrder = _unstackedPaintOrder
                .Where(entry => IsCurrentLayoutOwner(entry.Owner, root))
                .ToArray();
            _ownerPaintIndices = CreateOwnerPaintIndices(_unstackedPaintOrder);
            _stackingContextCandidates = GetStackingContextCandidates(_unstackedPaintOrder);
            drawingGroupsChanged = true;
            stackingChanged = true;
        }

        if (drawingGroupsChanged) _drawingGroupContexts = LayoutPaintOrder.GetDrawingGroupContexts(_unstackedPaintOrder);
        if (stackingChanged) _stackingContexts = LayoutPaintOrder.GetStackingContexts(_unstackedPaintOrder);
        if (!stackingChanged) return _paintOrder;

        _paintOrder = Array.AsReadOnly(LayoutPaintOrder.ApplyStackingOrder(root, _unstackedPaintOrder, _visualOrder).ToArray());
        _drawOrder = Array.AsReadOnly(_paintOrder.Where(entry => entry.DecorationOnly)
            .Select(entry => entry.Owner).ToArray());
        return _paintOrder;
    }

    private static bool IsCurrentLayoutOwner(UiElement element, UiRoot root)
    {
        if (element.IsDisposed || element.IsDetaching || element.OwnerThreadId != root.OwnerThreadId)
            return false;

        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || current.OwnerThreadId != root.OwnerThreadId)
                return false;
            if (ReferenceEquals(current, root)) return true;
        }

        return false;
    }

    private static UiElement[] GetStackingContextCandidates(IReadOnlyList<LayoutPaintEntry> paintOrder) =>
        paintOrder.Select(entry => entry.Owner)
            .Where(element => element is not UiRoot)
            .Distinct<UiElement>(ReferenceEqualityComparer.Instance)
            .ToArray();
    internal IReadOnlyList<UiElement> GetCurrentDrawOrder(UiRoot root)
    {
        GetCurrentPaintOrder(root);
        return _drawOrder;
    }
    internal bool TryGetDisplayBounds(UiElement element, out LayoutBox box) => _displayBoxes.TryGetValue(element, out box);
    internal bool TryGetClip(UiElement element, out LogicalBounds clip) => _clips.TryGetValue(element, out clip);

    internal ShapeContour? GetShapeContour(UiElement owner)
    {
        if (_shapeClips is null || !_shapeClips.TryGetValue(owner, out ShapeClip? clip)) return null;
        return clip.Project(GetDisplayTransform(owner));
    }

    internal bool IsInsideShapeClips(UiElement element, double x, double y)
    {
        if (_shapeClips is null) return true;
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (GetShapeContour(current) is { } contour && !contour.Contains(x, y)) return false;
        return true;
    }

    internal DisplayTransform GetDisplayTransform(UiElement element)
    {
        Verify(element);
        if (!_displayBoxes.ContainsKey(element)) return DisplayTransform.Identity;

        DisplayTransform transform = DisplayTransform.Identity;
        for (UiElement? current = element; current is not null; current = current.Parent as UiElement)
        {
            if (current.StoredDisplay == LayoutDisplay.Inline && current is not Control) continue;
            if (!_displayBoxes.TryGetValue(current, out LayoutBox currentBox)) continue;

            TransformList value = BlockLayout.Get(current, StyleProperties.Transform);
            if (value.IsNone) continue;

            DisplayTransform local = BlockLayout.ResolveDisplayTransform(value, currentBox.BorderBox);
            transform = local.Compose(transform);
        }

        return transform;
    }

    internal bool TryGetProjectedBounds(UiElement element, out LayoutBox box)
    {
        Verify(element);
        if (!_displayBoxes.TryGetValue(element, out LayoutBox displayBox))
        {
            box = default;
            return false;
        }

        DisplayTransform transform = GetDisplayTransform(element);
        if (transform.IsIdentity)
        {
            box = displayBox;
            return true;
        }

        box = new(transform.Map(displayBox.BorderBox), transform.Map(displayBox.ContentBox),
            transform.Map(displayBox.PaddingBox), transform.Map(displayBox.MarginBox));
        return true;
    }

    internal bool TryGetProjectedClip(UiElement element, out LogicalBounds clip)
    {
        Verify(element);
        if (!_clips.TryGetValue(element, out LogicalBounds existingClip))
        {
            clip = default;
            return false;
        }

        if (GetOwnerClipEntry(element) is { } entry)
        {
            if (!HasTransformedClipOwner(entry))
            {
                clip = existingClip;
                return true;
            }

            LogicalBounds ownerBounds = GetDisplayTransform(element).Map(entry.Bounds);
            LogicalBounds ancestorClip = entry.ClipOwners is { Count: > 0 } clips
                ? ProjectClipOwners(clips)
                : GetDisplayTransform(element).Map(entry.AncestorClip);
            clip = ancestorClip.Intersect(ownerBounds);
            return true;
        }

        for (UiElement? ancestor = element.Parent as UiElement; ancestor is not null;
            ancestor = ancestor.Parent as UiElement)
        {
            if (GetOwnerClipEntry(ancestor) is not { } ancestorEntry) continue;
            if (!HasTransformedClipOwner(ancestorEntry) && GetDisplayTransform(element).IsIdentity)
            {
                clip = existingClip;
                return true;
            }

            LogicalBounds baseClip = ProjectClip(ancestorEntry);
            LogicalBounds bounds = _displayBoxes.TryGetValue(element, out LayoutBox displayBox)
                ? GetDisplayTransform(element).Map(displayBox.BorderBox)
                : GetDisplayTransform(element).Map(existingClip);
            clip = baseClip.Intersect(bounds);
            return true;
        }

        clip = GetDisplayTransform(element).Map(existingClip);
        return true;
    }

    internal bool TryGetProjectedAncestorClip(UiElement element, out LogicalBounds clip)
    {
        Verify(element);
        if (GetOwnerClipEntry(element) is { } entry)
        {
            clip = ProjectAncestorClip(entry);
            return true;
        }

        clip = default;
        return false;
    }

    internal bool TryGetProjectedFilterClip(UiElement element, out LogicalBounds clip)
    {
        Verify(element);
        if (GetOwnerClipEntry(element) is not { } entry)
        {
            clip = default;
            return false;
        }

        if (entry.ClipOwners is not { Count: > 0 } clips)
        {
            clip = GetDisplayTransform(element).Map(entry.AncestorClip);
            return true;
        }

        if (!clips.Any(clip => clip.Owner is not null))
        {
            clip = default;
            return false;
        }

        clip = ProjectClipOwners(clips, skipRootViewport: true);
        return true;
    }

    internal LayoutPaintEntry ProjectEntry(LayoutPaintEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ProjectEntry(entry, GetDisplayTransform(entry.Owner));
    }

    internal LayoutPaintEntry ProjectEntry(LayoutPaintEntry entry, DisplayTransform transform)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool clipChanged = HasTransformedClipOwner(entry, transform);
        if (transform.IsIdentity && !clipChanged) return entry;

        return entry with
        {
            Bounds = transform.Map(entry.Bounds),
            Clip = ProjectClip(entry),
            AncestorClip = ProjectAncestorClip(entry),
            Marker = entry.Marker is { } marker ? marker with { Bounds = transform.Map(marker.Bounds) } : null
        };
    }

    internal LayoutPaintEntry ProjectFilterPaintEntry(LayoutPaintEntry entry, LogicalBounds viewport,
        double filterSupportX, double filterSupportY)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Verify(entry.Owner);
        if (filterSupportX <= 0 && filterSupportY <= 0) return ProjectEntry(entry);

        LogicalBounds expandedViewport = LogicalBoundsMath.ExpandFinite(viewport, filterSupportX, filterSupportY);
        if (entry.ClipOwners is not { Count: > 0 } clips || !clips.Any(clip => clip.Owner is null))
            return ProjectEntry(entry);

        LayoutPaintEntry projected = ProjectEntry(entry);
        LogicalBounds ancestorClip = ProjectClipOwners(clips, expandedViewport);
        LogicalBounds clip = entry.OwnerClip is { } ownerClip
            ? ancestorClip.Intersect(GetDisplayTransform(entry.Owner).Map(ownerClip))
            : ancestorClip;
        return projected with { Clip = clip, AncestorClip = ancestorClip };
    }

    private LogicalBounds ProjectClip(LayoutPaintEntry entry)
    {
        LogicalBounds projected = entry.ClipOwners is { Count: > 0 } clips
            ? ProjectClipOwners(clips)
            : GetDisplayTransform(entry.Owner).Map(entry.Clip);
        if (entry.OwnerClip is not { } ownerClip) return projected;
        return projected.Intersect(GetDisplayTransform(entry.Owner).Map(ownerClip));
    }

    private LogicalBounds ProjectAncestorClip(LayoutPaintEntry entry) => entry.ClipOwners is { Count: > 0 } clips
        ? ProjectClipOwners(clips)
        : GetDisplayTransform(entry.Owner).Map(entry.AncestorClip);

    private bool HasTransformedClipOwner(LayoutPaintEntry entry, DisplayTransform ownerTransform)
    {
        if (!ownerTransform.IsIdentity) return true;
        if (entry.ClipOwners is not { Count: > 0 } clips) return false;
        for (int index = 0; index < clips.Count; index++)
        {
            LayoutClip source = clips[index];
            if (source.Owner is { } owner && !GetDisplayTransform(owner).IsIdentity) return true;
        }
        return false;
    }

    private bool HasTransformedClipOwner(LayoutPaintEntry entry) =>
        HasTransformedClipOwner(entry, GetDisplayTransform(entry.Owner));

    private LogicalBounds ProjectClipOwners(IReadOnlyList<LayoutClip> clips,
        LogicalBounds? rootViewportOverride = null, bool skipRootViewport = false)
    {
        LogicalBounds? projected = null;
        for (int index = 0; index < clips.Count; index++)
        {
            LayoutClip source = clips[index];
            if (source.Owner is null && skipRootViewport) continue;
            DisplayTransform ownerTransform = source.Owner is null
                ? DisplayTransform.Identity
                : GetDisplayTransform(source.Owner);
            LogicalBounds sourceBounds = source.Owner is null && rootViewportOverride is { } replacement
                ? replacement : source.Bounds;
            LogicalBounds clip = ownerTransform.Map(sourceBounds);
            projected = projected is { } previous ? previous.Intersect(clip) : clip;
        }

        return projected ?? default;
    }

    internal bool TryGetScrollState(UiElement viewport, out (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY, double ExtentY, double Height, double OffsetY) state) =>
        _scrollStates.TryGetValue(viewport, out state);

    internal bool TryScroll(UiElement viewport, out BlockLayoutResult candidate)
    {
        Verify(viewport);
        candidate = null!;

        if (!_scrollStates.TryGetValue(viewport, out var previousScroll)) return false;
        // Wrapped paragraphs keep their logical line fragments. Inline children with
        // separate geometry have no corresponding block paint entry.
        if (_boxes.Count != _ownerPaintIndices.Count) return false;
        if (_unstackedPaintOrder.Any(entry => entry.Marker is not null || entry.Element is null)) return false;
        if (_displayBoxes.Keys.Any(element => element.StoredDisplay is LayoutDisplay.Table or LayoutDisplay.TableHeaderGroup or
            LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or LayoutDisplay.TableRow or LayoutDisplay.TableCell or
            LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn)) return false;

        double requestedX = Math.Clamp(viewport.ScrollOffsetXForLayout, 0, Math.Max(0, previousScroll.ExtentX - previousScroll.Width));
        double requestedY = Math.Clamp(viewport.ScrollOffsetForLayout, 0, Math.Max(0, previousScroll.ExtentY - previousScroll.Height));
        if (requestedX == previousScroll.OffsetX && requestedY == previousScroll.OffsetY) return false;

        foreach (var pair in _scrollStates)
        {
            if (ReferenceEquals(pair.Key, viewport)) continue;
            if (pair.Key.ScrollOffsetXForLayout != pair.Value.OffsetX || pair.Key.ScrollOffsetForLayout != pair.Value.OffsetY)
                return false;
        }

        var nextScrollStates = new Dictionary<UiElement,
            (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY, double ExtentY, double Height, double OffsetY)>(
                _scrollStates.Count, ReferenceEqualityComparer.Instance);
        foreach (var pair in _scrollStates) nextScrollStates.Add(pair.Key, pair.Value);
        nextScrollStates[viewport] = previousScroll with { OffsetX = requestedX, OffsetY = requestedY };

        var displayBoxes = new Dictionary<UiElement, LayoutBox>(_displayBoxes.Count, ReferenceEqualityComparer.Instance);
        foreach (var pair in _displayBoxes)
        {
            if (GetOwnerClipEntry(pair.Key) is not { } ownerEntry || !_boxes.TryGetValue(pair.Key, out LayoutBox logicalBox))
                return false;

            (double offsetX, double offsetY) = GetScrollOffset(ownerEntry.ClipOwners, nextScrollStates);
            displayBoxes[pair.Key] = logicalBox.Offset(-offsetX, -offsetY);
        }

        var unstackedPaintOrder = new LayoutPaintEntry[_unstackedPaintOrder.Count];
        var clips = new Dictionary<UiElement, LogicalBounds>(_ownerPaintIndices.Count, ReferenceEqualityComparer.Instance);
        var projectedClipOwners = new Dictionary<IReadOnlyList<LayoutClip>, (LayoutClip[] Owners, LogicalBounds Clip)>(
            _scrollStates.Count, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < _unstackedPaintOrder.Count; index++)
        {
            LayoutPaintEntry entry = _unstackedPaintOrder[index];
            IReadOnlyList<LayoutClip>? clipOwners = entry.ClipOwners;
            if (clipOwners is not { Count: > 0 } || !ClipOwnersContainViewport(clipOwners))
            {
                unstackedPaintOrder[index] = entry;
                if (entry.DecorationOnly)
                    clips[entry.Owner] = _clips[entry.Owner];

                continue;
            }

            LogicalBounds ancestorClip;
            if (projectedClipOwners.TryGetValue(clipOwners, out var cached))
            {
                clipOwners = cached.Owners;
                ancestorClip = cached.Clip;
            }
            else
            {
                var movedClipOwners = new LayoutClip[clipOwners.Count];
                for (int clipIndex = 0; clipIndex < clipOwners.Count; clipIndex++)
                {
                    LayoutClip source = clipOwners[clipIndex];
                    if (source.Owner is not { } owner || !ClipOwnerMovesWithViewport(owner))
                    {
                        movedClipOwners[clipIndex] = source;
                        continue;
                    }

                    LayoutBox clipOwnerBox = displayBoxes[owner];
                    LayoutBox previousClipOwnerBox = _displayBoxes[owner];
                    bool scrollClip = source.Bounds == previousClipOwnerBox.ContentBox &&
                        (BlockLayout.Get(owner, LayoutProperties.OverflowX) == OverflowMode.Auto ||
                         BlockLayout.Get(owner, LayoutProperties.OverflowY) == OverflowMode.Auto);
                    bool hiddenClip = source.Bounds == previousClipOwnerBox.PaddingBox && BlockLayout.IsClippingOverflow(owner);
                    LogicalBounds bounds = scrollClip
                        ? clipOwnerBox.ContentBox
                        : hiddenClip ? clipOwnerBox.PaddingBox
                        : owner.GetOwnedLayoutChildClip(clipOwnerBox.ContentBox) ?? source.Bounds;
                    movedClipOwners[clipIndex] = source with { Bounds = bounds };
                }
                ancestorClip = IntersectClips(movedClipOwners, entry.AncestorClip);
                projectedClipOwners.Add(clipOwners, (movedClipOwners, ancestorClip));
                clipOwners = movedClipOwners;
            }

            LayoutBox ownerBox = displayBoxes[entry.Owner];
            LogicalBounds? ownerClip = entry.OwnerClip is null
                ? null
                : entry.ContentOnly && BlockLayout.IsClippingOverflow(entry.Owner)
                    ? ownerBox.PaddingBox
                    : ownerBox.BorderBox;
            LogicalBounds clip = ownerClip is { } ownClip ? ancestorClip.Intersect(ownClip) : ancestorClip;
            unstackedPaintOrder[index] = entry with
            {
                Bounds = ownerBox.BorderBox,
                Clip = clip,
                AncestorClip = ancestorClip,
                ClipOwners = clipOwners,
                OwnerClip = ownerClip
            };

            if (entry.DecorationOnly)
                clips[entry.Owner] = ancestorClip.Intersect(ownerBox.BorderBox);
        }

        var paintOrder = new LayoutPaintEntry[_paintOrder.Count];
        for (int index = 0; index < _paintOrder.Count; index++)
        {
            LayoutPaintEntry entry = _paintOrder[index];
            OwnerPaintIndices indices = _ownerPaintIndices[entry.Owner];
            int unstackedIndex = entry.ContentOnly ? indices.ContentIndex : indices.DecorationIndex;
            paintOrder[index] = unstackedPaintOrder[unstackedIndex];
        }

        var placements = new List<ControlPlacement>(_placements.Count);
        foreach (LayoutPaintEntry entry in paintOrder)
            if (entry is { ContentOnly: true, Element: Control control } && clips.TryGetValue(control, out LogicalBounds controlClip))
                placements.Add(new(control, entry.Bounds, controlClip));

        candidate = new BlockLayoutResult(this, placements, paintOrder, displayBoxes, clips, nextScrollStates, unstackedPaintOrder);
        return true;

        bool ClipOwnersContainViewport(IReadOnlyList<LayoutClip> clipOwners)
        {
            for (int index = 0; index < clipOwners.Count; index++)
                if (ReferenceEquals(clipOwners[index].Owner, viewport)) return true;
            return false;
        }

        bool ClipOwnerMovesWithViewport(UiElement owner) => ReferenceEquals(owner, viewport) ||
            GetOwnerClipEntry(owner) is { ClipOwners: { } ownerClips } && ClipOwnersContainViewport(ownerClips);
    }

    private static (double X, double Y) GetScrollOffset(
        IReadOnlyList<LayoutClip>? clipOwners,
        IReadOnlyDictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX,
            OverflowMode ModeY, double ExtentY, double Height, double OffsetY)> scrollStates)
    {
        double x = 0;
        double y = 0;
        if (clipOwners is null) return (x, y);

        // Emit appends each ancestor's clips together. They all clip the child, but its content moves only once.
        UiElement? previousOwner = null;
        for (int index = 0; index < clipOwners.Count; index++)
        {
            LayoutClip clip = clipOwners[index];
            if (ReferenceEquals(previousOwner, clip.Owner)) continue;
            previousOwner = clip.Owner;

            if (clip.Owner is not { } owner || !scrollStates.TryGetValue(owner, out var scroll)) continue;
            x += scroll.OffsetX;
            y += scroll.OffsetY;
        }

        return (x, y);
    }

    private static LogicalBounds IntersectClips(IReadOnlyList<LayoutClip>? clips, LogicalBounds fallback)
    {
        if (clips is not { Count: > 0 }) return fallback;

        LogicalBounds result = clips[0].Bounds;
        for (int index = 1; index < clips.Count; index++)
            result = result.Intersect(clips[index].Bounds);
        return result;
    }

    internal bool HasOneScrollOffsetChangeWithSameRangesFrom(BlockLayoutResult candidate)
    {
        if (_scrollStates.Count != candidate._scrollStates.Count) return false;
        bool changed = false;
        foreach (var pair in _scrollStates)
        {
            if (!candidate._scrollStates.TryGetValue(pair.Key, out var next)) return false;
            var previous = pair.Value;
            if (previous.ModeX != next.ModeX || previous.ExtentX != next.ExtentX || previous.Width != next.Width ||
                previous.ModeY != next.ModeY || previous.ExtentY != next.ExtentY || previous.Height != next.Height) return false;
            if (previous.OffsetX == next.OffsetX && previous.OffsetY == next.OffsetY) continue;
            if (changed) return false;
            changed = true;
        }
        return changed;
    }
    internal List<(ScrollViewport Viewport, ScrollViewportChangedEventArgs Args)>? CommitScrollState()
    {
        List<(ScrollViewport Viewport, ScrollViewportChangedEventArgs Args)>? changed = null;
        foreach (var pair in _scrollStates)
        {
            ScrollViewport? viewport = pair.Key as ScrollViewport;
            ScrollViewportState previous = default;
            if (viewport?.HasScrollChangedHandlers == true)
                previous = viewport.CaptureCommittedState();

            pair.Key.CommitScrollState(pair.Value.ModeX, pair.Value.ExtentX, pair.Value.Width, pair.Value.OffsetX,
                pair.Value.ModeY, pair.Value.ExtentY, pair.Value.Height, pair.Value.OffsetY);

            if (viewport?.HasScrollChangedHandlers != true) continue;
            ScrollViewportState current = viewport.CaptureCommittedState();
            if (previous == current) continue;
            (changed ??= []).Add((viewport, new ScrollViewportChangedEventArgs(previous, current)));
        }
        return changed;
    }
    internal bool TryGetPreparedText(Control control, out PreparedTextLayout text)
    {
        return _preparedText.TryGetValue(control, out text!);
    }

    internal void ApplyPreparedText((Control Control, PreparedTextLayout Text)[] replacements)
    {
        // Local preparation only stages controls found in this completed layout.
        foreach ((Control control, PreparedTextLayout text) in replacements)
            _preparedText[control] = text;
    }
}

internal sealed record LayoutPaintEntry(UiElement Owner, UiElement? Element, PreparedInlineParagraph? Inline, LogicalBounds Bounds, LogicalBounds Clip,
    PreparedListMarker? Marker = null, bool DecorationOnly = false, bool ContentOnly = false, IReadOnlyList<UiElement>? AtomicGroups = null,
    LogicalBounds AncestorClip = default, IReadOnlyList<LayoutClip>? ClipOwners = null, LogicalBounds? OwnerClip = null);
internal readonly record struct LayoutClip(UiElement? Owner, LogicalBounds Bounds);
internal sealed record PreparedListMarker(UiElement Owner, PreparedTextLayout Text, LogicalBounds Bounds);

internal static class LayoutPaintOrder
{
    internal static HashSet<UiElement> GetDrawingGroupContexts(IReadOnlyList<LayoutPaintEntry> sourceEntries) =>
    sourceEntries.Select(entry => entry.Owner)
    .Where(element => element is not UiRoot && BlockLayout.HasDrawingGroup(element))
    .ToHashSet<UiElement>(ReferenceEqualityComparer.Instance);

    internal static HashSet<UiElement> GetStackingContexts(IReadOnlyList<LayoutPaintEntry> sourceEntries) =>
        sourceEntries.Select(entry => entry.Owner)
            .Where(element => element is not UiRoot &&
                (BlockLayout.HasDrawingGroup(element) ||
                    !BlockLayout.Get(element, StyleProperties.Transform).IsNone))
            .ToHashSet<UiElement>(ReferenceEqualityComparer.Instance);

    internal static IReadOnlyList<LayoutPaintEntry> ApplyStackingOrder(UiRoot root,
    IReadOnlyList<LayoutPaintEntry> sourceEntries, IReadOnlyDictionary<UiElement, int> visualOrder)
    {
        HashSet<UiElement> stackingContextSet = GetStackingContexts(sourceEntries);
        UiElement[] stackingContexts = stackingContextSet.ToArray();
        UiElement[] positionedElements = sourceEntries.Select(entry => entry.Owner)
        .Where(element => element is not UiRoot && BlockLayout.Get(element, LayoutProperties.Position) != PositionMode.Static)
        .Distinct<UiElement>(ReferenceEqualityComparer.Instance)
        .ToArray();
        UiElement[] contexts = positionedElements
        .Where(element => BlockLayout.Get(element, LayoutProperties.ZIndex).HasValue)
        .Concat(stackingContexts)
        .Distinct<UiElement>(ReferenceEqualityComparer.Instance)
        .ToArray();
        if (positionedElements.Length == 0 && stackingContexts.Length == 0)
        {
            var ordered = new List<LayoutPaintEntry>(sourceEntries.Count);
            AppendNormalEntries(ordered, sourceEntries.Select((entry, index) => (Index: index, Entry: entry)));
            return ordered;
        }

        var firstPaintIndex = new Dictionary<UiElement, int>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < sourceEntries.Count; index++)
        firstPaintIndex.TryAdd(sourceEntries[index].Owner, index);
        int Visual(UiElement element) => visualOrder.TryGetValue(element, out int value)
        ? value
        : firstPaintIndex.GetValueOrDefault(element, int.MaxValue);
        int StackingLevel(UiElement element) => BlockLayout.Get(element, LayoutProperties.Position) == PositionMode.Static
        ? 0
        : BlockLayout.Get(element, LayoutProperties.ZIndex) ?? 0;

        var contextSet = new HashSet<UiElement>(contexts, ReferenceEqualityComparer.Instance);
        bool IsContext(UiElement element) => contextSet.Contains(element);
        UiElement NearestContext(UiElement element)
        {
            for (UiElement? current = element; current is not null; current = current.Parent as UiElement)
            if (IsContext(current)) return current;
            return root;
        }

        var childrenByContext = new Dictionary<UiElement, List<UiElement>>(ReferenceEqualityComparer.Instance);
        foreach (UiElement child in contexts)
        {
            UiElement parent = NearestContext(child.Parent as UiElement ?? root);
            if (!childrenByContext.TryGetValue(parent, out var children)) childrenByContext[parent] = children = [];
            children.Add(child);
        }

        var autoGroupsByContext = new Dictionary<UiElement, List<UiElement>>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in positionedElements.Where(element =>
        !BlockLayout.Get(element, LayoutProperties.ZIndex).HasValue))
        {
            UiElement context = NearestContext(element.Parent as UiElement ?? root);
            if (!autoGroupsByContext.TryGetValue(context, out var groups)) autoGroupsByContext[context] = groups = [];
            if (NearestAutoGroup(element, context) == element) groups.Add(element);
        }
        UiElement? NearestAutoGroup(UiElement element, UiElement context)
        {
            for (UiElement? current = element; current is not null && !ReferenceEquals(current, context);
            current = current.Parent as UiElement)
            {
                if (IsContext(current)) return null;
                if (BlockLayout.Get(current, LayoutProperties.Position) != PositionMode.Static &&
                !BlockLayout.Get(current, LayoutProperties.ZIndex).HasValue)
                return current;
            }
            return null;
        }

        var normalEntriesByContext = new Dictionary<UiElement, List<(int Index, LayoutPaintEntry Entry)>>
        (ReferenceEqualityComparer.Instance);
        var entriesByAutoGroup = new Dictionary<UiElement, List<(int Index, LayoutPaintEntry Entry)>>
        (ReferenceEqualityComparer.Instance);
        for (int index = 0; index < sourceEntries.Count; index++)
        {
            LayoutPaintEntry entry = sourceEntries[index];
            UiElement context = NearestContext(entry.Owner);
            if (NearestAutoGroup(entry.Owner, context) is { } auto)
            {
                if (!entriesByAutoGroup.TryGetValue(auto, out var grouped)) entriesByAutoGroup[auto] = grouped = [];
                grouped.Add((index, entry));
            }
            else
            {
                if (!normalEntriesByContext.TryGetValue(context, out var entries)) normalEntriesByContext[context] = entries = [];
                entries.Add((index, entry));
            }
        }

        var result = new List<LayoutPaintEntry>(sourceEntries.Count);
        void AppendContext(UiElement context, bool includeOwnerDecoration)
        {
            normalEntriesByContext.TryGetValue(context, out var entries);
            entries ??= [];
            if (includeOwnerDecoration)
            result.AddRange(entries.Where(item => ReferenceEquals(item.Entry.Owner, context) && item.Entry.DecorationOnly)
            .Select(item => item.Entry));

            childrenByContext.TryGetValue(context, out var foundChildren);
            UiElement[] children = foundChildren?.ToArray() ?? [];
            foreach (UiElement child in children.Where(child => StackingLevel(child) < 0)
            .OrderBy(StackingLevel).ThenBy(Visual))
            AppendContext(child, true);

            var normal = entries.Where(item =>
            !(ReferenceEquals(item.Entry.Owner, context) && item.Entry.DecorationOnly && includeOwnerDecoration)).ToArray();
            AppendNormalEntries(result, normal);

            var middle = new List<(int Visual, UiElement? Context, UiElement? Auto)>();
            foreach (UiElement child in children)
            if (StackingLevel(child) == 0) middle.Add((Visual(child), child, null));
            if (autoGroupsByContext.TryGetValue(context, out var autoGroups))
            foreach (UiElement element in autoGroups) middle.Add((Visual(element), null, element));
            foreach (var item in middle.OrderBy(item => item.Visual))
            {
                if (item.Context is { } child) AppendContext(child, true);
                else if (item.Auto is { } auto && entriesByAutoGroup.TryGetValue(auto, out var groupEntries))
                AppendNormalEntries(result, groupEntries);
            }

            foreach (UiElement child in children.Where(child => StackingLevel(child) > 0)
            .OrderBy(StackingLevel).ThenBy(Visual))
            AppendContext(child, true);
        }

        AppendContext(root, true);
        return result;
    }

    private static void AppendNormalEntries(List<LayoutPaintEntry> result,
        IEnumerable<(int Index, LayoutPaintEntry Entry)> entries, int depth = 0)
    {
        bool hasDeeperGroup = false;
        foreach (var item in entries)
        {
            int groupDepth = item.Entry.AtomicGroups?.Count ?? 0;
            if (groupDepth > depth)
                hasDeeperGroup = true;

            if (item.Entry.DecorationOnly && groupDepth == depth)
                result.Add(item.Entry);
        }

        if (!hasDeeperGroup)
        {
            foreach (var item in entries)
            {
                if (!item.Entry.DecorationOnly || (item.Entry.AtomicGroups?.Count ?? 0) != depth)
                    result.Add(item.Entry);
            }

            return;
        }

        AppendGroupedEntries(result, entries, depth);
    }

    private static void AppendGroupedEntries(List<LayoutPaintEntry> result,
        IEnumerable<(int Index, LayoutPaintEntry Entry)> entries, int depth)
    {
        var remaining = entries
            .Where(item => !(item.Entry.DecorationOnly && (item.Entry.AtomicGroups?.Count ?? 0) == depth))
            .ToArray();
        var grouped = remaining.Where(item => (item.Entry.AtomicGroups?.Count ?? 0) > depth)
            .GroupBy(item => item.Entry.AtomicGroups![depth], ReferenceEqualityComparer.Instance);
        var units = new List<(int First, (int Index, LayoutPaintEntry Entry)[]? Entries, LayoutPaintEntry? Single)>();
        foreach (var group in grouped)
        {
            var members = group.ToArray();
            units.Add((members[0].Index, members, null));
        }

        foreach (var item in remaining.Where(item => (item.Entry.AtomicGroups?.Count ?? 0) <= depth))
            units.Add((item.Index, null, item.Entry));

        foreach (var unit in units.OrderBy(unit => unit.First))
        {
            if (unit.Entries is { } childEntries) AppendNormalEntries(result, childEntries, depth + 1);
            else if (unit.Single is { } entry) result.Add(entry);
        }
    }
}

/// <summary>Shared normal-flow and bounded single-line flex layout.</summary>
public static class BlockLayout
{
    internal static bool HasFilterContext(UiElement element) =>
        Get(element, StyleProperties.FilterBlur) is not null ||
        Get(element, StyleProperties.BackdropFilterBlur) is not null;

    internal static bool HasDrawingGroup(UiElement element) =>
        Get(element, StyleProperties.Opacity) < 1 || HasFilterContext(element) ||
        Get(element, StyleProperties.ClipPath) != ClipShape.None;

    internal static bool EstablishesContainingBlock(UiElement element) =>
        Get(element, LayoutProperties.Position) != PositionMode.Static ||
        !Get(element, StyleProperties.Transform).IsNone || HasFilterContext(element);

    internal static bool TryPrepareLocalLabelText(UiRoot root, Label label, BlockLayoutResult previous,
        ContentMeasurementContext measurementContext, Action ensureCurrent, out PreparedTextLayout? prepared)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(ensureCurrent);
        prepared = null;

        if (!HasFixedHeightAndStaticLabelFlow(label))
            return false;

        bool staticBlockPath = HasLocalLabelStaticBlockPath(root, label);
        bool autoWidthFlexPath = !staticBlockPath && HasLocalLabelAutoWidthFlexPath(root, label);
        if (!staticBlockPath && !autoWidthFlexPath)
            return false;

        if (!previous.TryGetBounds(label, out LayoutBox oldBox) ||
            !previous.TryGetPreparedText(label, out PreparedTextLayout oldText))
            return false;

        if (oldBox.BorderBox.Width <= 0 || oldBox.BorderBox.Height <= 0 ||
            oldBox.ContentBox.Width <= 0 || oldBox.ContentBox.Height <= 0 || oldText.Lines.Count == 0)
            return false;

        if (autoWidthFlexPath)
        {
            if (measurementContext.MeasureText is null) return false;
            ContentMeasurement widths = label.MeasureContent(
                measurementContext with { IsIntrinsicWidthRequest = true }, 0);
            ensureCurrent();
            if (widths.MinContentWidth != oldBox.ContentBox.Width ||
                widths.MaxContentWidth != oldBox.ContentBox.Width)
                return false;
        }

        prepared = label.PrepareLayoutContent(measurementContext, oldBox.ContentBox.Width, oldBox.ContentBox.Height);
        ensureCurrent();
        if (prepared is null || !IsContainedLabelText(prepared, oldBox.ContentBox) ||
            prepared.Lines.Count == 0 || prepared.Lines[0].Baseline != oldText.Lines[0].Baseline ||
            autoWidthFlexPath && (prepared.Lines.Count != 1 || prepared.Height != oldText.Height))
        {
            prepared = null;
            return false;
        }

        return true;
    }

    private static bool HasLocalLabelStaticBlockPath(UiRoot root, Label label)
    {
        if (!HasPositivePixelDimension(label, LayoutProperties.Width) ||
            !HasAutoConstraint(label, LayoutProperties.MinWidth) ||
            !HasNoMaximum(label, LayoutProperties.MaxWidth))
            return false;

        for (UiElement? current = label.Parent; current is not null; current = current.Parent)
        {
            bool hostRoot = ReferenceEquals(current, root);
            if (!hostRoot)
            {
                bool supportedContainerType = current.GetType() == typeof(UiElement) || current is UiInstance;
                if (!supportedContainerType)
                    return false;

                if (!EffectiveEquals(current, LayoutProperties.Display, LayoutDisplay.Block))
                    return false;

                if (!HasUnconstrainedDimension(current, LayoutProperties.Width) ||
                    !HasUnconstrainedDimension(current, LayoutProperties.Height) ||
                    !HasAutoConstraint(current, LayoutProperties.MinWidth) ||
                    !HasAutoConstraint(current, LayoutProperties.MinHeight) ||
                    !HasNoMaximum(current, LayoutProperties.MaxWidth) ||
                    !HasNoMaximum(current, LayoutProperties.MaxHeight))
                    return false;
            }

            if (!EffectiveEquals(current, LayoutProperties.Position, PositionMode.Static) ||
                !EffectiveEquals(current, LayoutProperties.OverflowX, OverflowMode.Visible) ||
                !EffectiveEquals(current, LayoutProperties.OverflowY, OverflowMode.Visible)) return false;

            if (hostRoot) return true;
        }
        return false;
    }

    private static bool HasLocalLabelAutoWidthFlexPath(UiRoot root, Label label)
    {
        if (label.HasCustomContentMeasurement)
            return false;

        if (!HasAutoConstraint(label, LayoutProperties.Width) ||
            !HasAutoConstraint(label, LayoutProperties.FlexBasis) ||
            !EffectiveEquals(label, LayoutProperties.FlexGrow, 0d) ||
            !HasAutoConstraint(label, LayoutProperties.MinWidth) ||
            !HasNoMaximum(label, LayoutProperties.MaxWidth))
            return false;

        if (!EffectiveEquals(label, StyleProperties.WhiteSpace, WhiteSpaceMode.Normal) ||
            !EffectiveEquals(label, StyleProperties.OverflowWrap, OverflowWrapMode.Normal))
            return false;

        if (label.Parent is not UiElement cell)
            return false;

        if (cell.InternalChildren.Count != 1 || !ReferenceEquals(cell.InternalChildren[0], label))
            return false;

        if (!EffectiveEquals(cell, LayoutProperties.Display, LayoutDisplay.Flex) ||
            !EffectiveEquals(cell, LayoutProperties.Direction, FlexDirection.Row) ||
            !EffectiveEquals(cell, LayoutProperties.Wrap, FlexWrap.NoWrap))
            return false;

        if (!HasPositivePixelDimension(cell, LayoutProperties.Width) ||
            !HasPositivePixelDimension(cell, LayoutProperties.Height) || !HasExplicitZeroMinimumWidth(cell))
            return false;

        for (UiElement? current = cell; current is not null; current = current.Parent)
        {
            if (current.HasCustomContentMeasurement ||
                !EffectiveEquals(current, LayoutProperties.Position, PositionMode.Static)) return false;
            bool hostRoot = ReferenceEquals(current, root);
            if (!hostRoot && Get(current, LayoutProperties.Display) is LayoutDisplay.Inline or LayoutDisplay.ListItem)
                return false;
            if (current is ScrollViewport)
            {
                if (!EffectiveEquals(current, LayoutProperties.OverflowX, OverflowMode.Visible) ||
                    !EffectiveEquals(current, LayoutProperties.OverflowY, OverflowMode.Auto)) return false;
            }
            else if (!EffectiveEquals(current, LayoutProperties.OverflowX, OverflowMode.Visible) ||
                !EffectiveEquals(current, LayoutProperties.OverflowY, OverflowMode.Visible)) return false;
            if (hostRoot) return true;
        }
        return false;
    }

    private static bool HasFixedHeightAndStaticLabelFlow(Label label) =>
        HasPositivePixelDimension(label, LayoutProperties.Height) &&
        HasAutoConstraint(label, LayoutProperties.MinHeight) &&
        HasNoMaximum(label, LayoutProperties.MaxHeight) &&
        EffectiveEquals(label, LayoutProperties.Display, LayoutDisplay.Block) &&
        EffectiveEquals(label, LayoutProperties.Position, PositionMode.Static) &&
        EffectiveEquals(label, LayoutProperties.OverflowX, OverflowMode.Visible) &&
        EffectiveEquals(label, LayoutProperties.OverflowY, OverflowMode.Visible);

    // The initial auto minimum can retain intrinsic width; this path needs an explicit zero.
    private static bool HasExplicitZeroMinimumWidth(UiElement element) =>
        element.TryGetEffectiveStyle(LayoutProperties.MinWidth, out EffectiveStyle<LayoutLength> minimumWidth) &&
        minimumWidth.Value.Kind == LayoutLengthKind.Pixels && minimumWidth.Value.Value == 0 &&
        minimumWidth.Source.Origin != StyleOrigin.Initial;

    private static bool HasPositivePixelDimension(UiElement element, StyleProperty<LayoutLength> property)
    {
        LayoutLength value = GetEffectiveValue(element, property);
        return value.Kind == LayoutLengthKind.Pixels && value.Value > 0;
    }

    private static bool HasAutoConstraint(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveValue(element, property).IsAuto;

    private static bool HasNoMaximum(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveValue(element, property).Kind == LayoutLengthKind.None;

    private static bool HasUnconstrainedDimension(UiElement element, StyleProperty<LayoutLength> property) =>
        GetEffectiveValue(element, property).Kind is LayoutLengthKind.Auto or LayoutLengthKind.Pixels or
            LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem;

    private static bool EffectiveEquals<T>(UiElement element, StyleProperty<T> property, T expected) =>
        EqualityComparer<T>.Default.Equals(GetEffectiveValue(element, property), expected);

    private static T GetEffectiveValue<T>(UiElement element, StyleProperty<T> property) =>
        element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;

    private static bool IsContainedLabelText(PreparedTextLayout text, LogicalBounds content)
    {
        if (!double.IsFinite(text.Height) || text.Height > content.Height || text.Width > content.Width) return false;
        foreach (PreparedTextLine line in text.Lines)
        {
            if (!double.IsFinite(line.Baseline) || line.Baseline < 0 || line.Baseline > content.Height)
                return false;
            double x = 0;
            foreach (PreparedGlyph glyph in line.Glyphs)
            {
                double right = x + glyph.XOffset + glyph.XAdvance;
                if (!double.IsFinite(right) || right > content.Width) return false;
                x += glyph.XAdvance;
            }
        }
        return true;
    }

    private sealed record MixedFlowPart(IReadOnlyList<UiNode>? Inline, UiElement? Block);
    private enum NormalFlowKind { BlockOnly, Paragraph, Mixed }
    private const int MaximumDepth = 256, MaximumElements = 100_000, MaximumLayoutWork = 1_000_000;
    internal const int MaximumGridColumns = MaximumElements;
    /// <summary>Calculates layout for the root in the supplied viewport.</summary>
    /// <param name="root">The root whose current tree and styles are laid out.</param>
    /// <param name="viewport">The viewport bounds in logical pixels.</param>
    /// <returns>An immutable snapshot of the calculated bounds and paint order.</returns>
    public static BlockLayoutResult Calculate(UiRoot root, LogicalBounds viewport) => Calculate(root, viewport, null);
    internal static BlockLayoutResult Calculate(UiRoot root, LogicalBounds viewport, PlainTextPreparer? prepareText) => Calculate(root, viewport, prepareText, null);
    internal static double? ResolveDefiniteLength(UiRoot root, UiElement element,
        StyleProperty<LayoutLength> property, double? percentageBasis)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(element);
        return ResolveDefiniteLength(root, element, Get(element, property), property.Name, percentageBasis);
    }
    internal static double? ResolveDefiniteLength(UiRoot root, UiElement element, LayoutLength value,
        string propertyName, double? percentageBasis)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(element);
        return value.Kind switch
        {
            LayoutLengthKind.Pixels => value.Value,
            LayoutLengthKind.Percentage => percentageBasis.HasValue
                ? Finite(percentageBasis.Value * (value.Value / 100))
                : throw Error(element, propertyName, "A percentage needs a definite, non-cyclic containing size."),
            LayoutLengthKind.Em => Finite(value.Value * Get(element, StyleProperties.FontSize)),
            LayoutLengthKind.Rem => Finite(value.Value * Get(root, StyleProperties.FontSize)),
            LayoutLengthKind.Calculated => ResolveCalculatedLength(root, element, value, propertyName, percentageBasis),
            _ => null
        };
    }
    private static double? ResolveCalculatedLength(UiRoot root, UiElement element, LayoutLength value,
        string propertyName, double? percentageBasis)
    {
        double? resolved = value.ResolveCalculated(percentageBasis,
            Get(element, StyleProperties.FontSize), Get(root, StyleProperties.FontSize));
        if (resolved.HasValue) return Finite(resolved.Value);
        if (value.HasPercentageTerm)
            throw Error(element, propertyName, "A percentage needs a definite, non-cyclic containing size.");
        return null;
    }
    private static bool IsAutoIndefiniteHeight(UiElement element, bool tableCell, double? containingHeight)
    {
        if (tableCell || containingHeight.HasValue || Get(element, LayoutProperties.Position) == PositionMode.Absolute)
            return false;

        LayoutLength height = Get(element, LayoutProperties.Height);
        return height.Kind == LayoutLengthKind.Percentage ||
            height.Kind == LayoutLengthKind.Calculated && height.HasPercentageTerm;
    }
    private static bool UsesBorderBox(UiElement element) =>
        Get(element, LayoutProperties.BoxSizing) == LayoutBoxSizing.BorderBox;
    private static double WidthFromAspectRatio(double contentHeight, double ratio, UiElement element, Edges edges)
    {
        bool borderBox = UsesBorderBox(element);
        double boxWidth = (contentHeight + (borderBox ? edges.Vertical : 0)) * ratio;
        return Finite(Math.Max(0, boxWidth - (borderBox ? edges.Horizontal : 0)));
    }
    private static double HeightFromAspectRatio(double contentWidth, double ratio, UiElement element, Edges edges)
    {
        bool borderBox = UsesBorderBox(element);
        double boxHeight = (contentWidth + (borderBox ? edges.Horizontal : 0)) / ratio;
        return Finite(Math.Max(0, boxHeight - (borderBox ? edges.Vertical : 0)));
    }

    private static LogicalBounds CreateReportedMarginBox(Node node, double x, double y) =>
        new(Finite(x - node.Margin.Left), Finite(y - node.Margin.Top),
            Math.Max(0, node.OuterWidth), Math.Max(0, node.OuterHeight));
    internal static double? ResolveDefiniteContentLength(UiRoot root, UiElement element,
        StyleProperty<LayoutLength> property, double? percentageBasis, double edges, bool floor = true)
    {
        if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> effective)) return null;
        double? resolved = ResolveDefiniteLength(root, element, effective.Value, property.Name, percentageBasis);
        return resolved.HasValue
            ? ContentBoxLength(element, effective.Value, resolved.Value, edges, floor)
            : null;
    }
    internal static double ContentBoxLength(UiElement element, LayoutLength length, double resolved,
        double edges, bool floor = true)
    {
        if (element.TryGetEffectiveStyle(LayoutProperties.BoxSizing, out EffectiveStyle<LayoutBoxSizing> sizing) &&
            sizing.Value == LayoutBoxSizing.BorderBox && length.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated)
            resolved -= edges;
        return floor ? Math.Max(0, resolved) : resolved;
    }
    internal static DisplayTransform ResolveDisplayTransform(TransformList value, LogicalBounds borderBox)
    {
        if (value.IsNone) return DisplayTransform.Identity;

        var resolved = value.Resolve(borderBox.Width, borderBox.Height);
        double centreX = borderBox.X + borderBox.Width / 2;
        double centreY = borderBox.Y + borderBox.Height / 2;
        return new(resolved.ScaleX, resolved.ScaleY,
            centreX + resolved.TranslateX - resolved.ScaleX * centreX,
            centreY + resolved.TranslateY - resolved.ScaleY * centreY);
    }
    private static double? ResolveContentLength(UiRoot root, UiElement element,
        StyleProperty<LayoutLength> property, double? basis, double edges, double? automatic = null,
        Func<UiElement, (double Min, double Max)>? intrinsic = null, bool floor = true,
        bool hasOwnedHeightAssignment = false)
    {
        LayoutLength value = Get(element, property, hasOwnedHeightAssignment);
        double? resolved = ResolveDefiniteLength(root, element, value, property.Name, basis);
        if (!resolved.HasValue)
        {
            resolved = value.Kind switch
            {
                LayoutLengthKind.Auto => automatic,
                LayoutLengthKind.None => null,
                LayoutLengthKind.MinContent => (intrinsic ?? throw Error(element, property.Name,
                    "This width depends on intrinsic content and cannot be resolved independently.")).Invoke(element).Min,
                LayoutLengthKind.MaxContent => (intrinsic ?? throw Error(element, property.Name,
                    "This width depends on intrinsic content and cannot be resolved independently.")).Invoke(element).Max,
                _ => throw Error(element, property.Name, "Unsupported length kind.")
            };
        }

        return resolved.HasValue ? ContentBoxLength(element, value, resolved.Value, edges, floor) : null;
    }
    private static double ResolveContentWidth(UiRoot root, UiElement element, double availableWidth,
        Edges edges, Edges margin, double? assignedWidth = null, double? requestedWidth = null,
        Func<UiElement, (double Min, double Max)>? intrinsic = null)
    {
        double preferredWidth = assignedWidth ?? requestedWidth ??
            Math.Max(0, availableWidth - edges.Horizontal - margin.Horizontal);
        double minimumWidth = ResolveContentLength(root, element, LayoutProperties.MinWidth,
            availableWidth, edges.Horizontal, intrinsic: intrinsic) ?? 0;
        double maximumWidth = ResolveContentLength(root, element, LayoutProperties.MaxWidth,
            availableWidth, edges.Horizontal, intrinsic: intrinsic) ?? double.PositiveInfinity;
        return ClampContentSize(preferredWidth, minimumWidth, maximumWidth);
    }
    internal static double ClampContentSize(double content, double minimum, double maximum) =>
        Math.Max(minimum, Math.Min(content, maximum));

    internal static Func<UiElement, double?> CreateContainerWidthLookup(UiRoot root, double viewportWidth)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.VerifyOwnerThread();
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        return new ContainerWidthResolver(root, viewportWidth).Resolve;
    }

    private sealed class ContainerWidthResolver(UiRoot root, double viewportWidth)
    {
        private readonly Dictionary<UiElement, double?> _widths = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, Dictionary<UiElement, double>> _rowWidths = new(ReferenceEqualityComparer.Instance);
        private int _work;

        public double? Resolve(UiElement element)
        {
            root.VerifyOwnerThread();
            ArgumentNullException.ThrowIfNull(element);
            if (_widths.TryGetValue(element, out double? cached)) return cached;

            var path = new List<UiElement>();
            for (UiNode? current = element; current is UiElement item; current = item.Parent)
            {
                if (path.Count > MaximumDepth) throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                if (item.StoredDisplay == LayoutDisplay.None)
                {
                    _widths[element] = null;
                    return null;
                }
                path.Add(item);
                if (ReferenceEquals(item, root)) break;
            }

            if (path.Count == 0 || !ReferenceEquals(path[^1], root))
            {
                _widths[element] = null;
                return null;
            }

            path.Reverse();
            double parentContentWidth = viewportWidth;
            double? currentWidth = null;
            for (int index = 0; index < path.Count; index++)
            {
                UiElement current = path[index];
                if (index > 0 && Get(current, LayoutProperties.Position) == PositionMode.Absolute)
                    throw Error(current, "position", "An absolutely positioned element does not have an independent flow width allocation.");
                if (index > 0 && current.StoredDisplay == LayoutDisplay.Inline &&
                    path[index - 1].StoredDisplay != LayoutDisplay.Flex)
                    throw Error(current, "display", "An inline element inside block flow has no independent width allocation.");
                if (current.StoredDisplay is LayoutDisplay.TableCell or LayoutDisplay.TableRow or
                    LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or
                    LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn)
                    throw Error(current, "display", "Table-internal widths are not available to container queries.");
                if (_widths.TryGetValue(current, out double? knownWidth))
                {
                    currentWidth = knownWidth;
                    if (!currentWidth.HasValue) break;
                    parentContentWidth = currentWidth.Value;
                    continue;
                }
                if (index == 0)
                {
                    currentWidth = ResolveElementWidth(current, viewportWidth, assignedWidth: viewportWidth);
                }
                else
                {
                    UiElement parent = path[index - 1];
                    if (parent.StoredDisplay is LayoutDisplay.Grid or LayoutDisplay.Table ||
                        parent is not UiRoot && parent.StoredDisplay == LayoutDisplay.Inline)
                        throw Error(current, "width", "The parent layout does not expose an independent child width allocation.");
                    if (parent is FileBrowserEntriesBand || parent is Control)
                        throw Error(current, "width", "The parent assigns this child's layout outside ordinary block allocation.");
                    if (parent.StoredDisplay == LayoutDisplay.Flex && IsHorizontalFlex(parent))
                    {
                        Dictionary<UiElement, double> allocated = ResolveRow(parent, parentContentWidth);
                        if (!allocated.TryGetValue(current, out double rowWidth))
                            throw Error(current, "width", "The element is not allocated by its flex row.");
                        currentWidth = ResolveElementWidth(current, parentContentWidth, rowWidth);
                    }
                    else if (parent.StoredDisplay == LayoutDisplay.Flex)
                    {
                        if (Get(parent, LayoutProperties.Wrap) != FlexWrap.NoWrap)
                            throw Error(parent, "flex-wrap", "Container queries cannot use an unresolved wrapping flex column.");
                        double? assignedWidth = null;
                        if (Get(current, LayoutProperties.Width).IsAuto &&
                            Alignment(current, parent) == FlexAlignItems.Stretch &&
                            !HasAutoMargin(current, horizontal: true))
                        {
                            Edges childEdges = Padding(current) + Border(current);
                            assignedWidth = Math.Max(0, parentContentWidth - childEdges.Horizontal - Margin(current).Horizontal);
                        }
                        currentWidth = ResolveElementWidth(current, parentContentWidth, assignedWidth);
                    }
                    else
                    {
                        currentWidth = ResolveElementWidth(current, parentContentWidth);
                    }
                }

                if (!currentWidth.HasValue) break;
                _widths[current] = currentWidth;
                parentContentWidth = currentWidth.Value;
            }

            return _widths.TryGetValue(element, out double? result) ? result : null;
        }

        private double ResolveElementWidth(UiElement element, double availableWidth, double? assignedWidth = null)
        {
            if (element is FileBrowserEntriesBand)
                throw Error(element, "width", "File browser entries reserve width outside ordinary block allocation.");
            Edges edges = Padding(element) + Border(element);
            Edges margin = Margin(element);
            LayoutLength requested = Get(element, LayoutProperties.Width);
            double? requestedWidth = ResolveContentLength(root, element, LayoutProperties.Width,
                availableWidth, edges.Horizontal);
            LayoutLength height = Get(element, LayoutProperties.Height);
            if (!assignedWidth.HasValue && !requestedWidth.HasValue &&
                Get(element, LayoutProperties.AspectRatio).HasValue && !height.IsAuto)
                throw Error(element, "width", "This width depends on the element's allocated height.");
            if (assignedWidth is null && requested.Kind == LayoutLengthKind.Auto &&
                element.Parent is UiElement parent && parent.StoredDisplay == LayoutDisplay.Flex &&
                !IsHorizontalFlex(parent))
            {
                if (HasAutoMargin(element, horizontal: true))
                    throw Error(element, "margin", "A flex column with horizontal auto margins needs intrinsic width measurement.");
                if (Alignment(element, parent) != FlexAlignItems.Stretch)
                    throw Error(element, "width", "A non-stretched flex column needs intrinsic width measurement.");
            }

            return ResolveContentWidth(root, element, availableWidth, edges, margin,
                assignedWidth, requestedWidth);
        }

        private Dictionary<UiElement, double> ResolveRow(UiElement row, double availableWidth)
        {
            if (_rowWidths.TryGetValue(row, out Dictionary<UiElement, double>? cached)) return cached;
            if (Get(row, LayoutProperties.Wrap) != FlexWrap.NoWrap)
                throw Error(row, "flex-wrap", "Container queries cannot use an unresolved wrapping flex row.");
            if (row is FileBrowserEntriesBand)
                throw Error(row, "display", "This flex row has an owner-specific width allocation.");

            List<UiElement> children = BlockChildren(row).OrderBy(child => Get(child, LayoutProperties.Order)).ToList();
            double gap = Get(row, LayoutProperties.ColumnGap);
            double inner = availableWidth;
            var items = new List<FlexItem>(children.Count);
            foreach (UiElement child in children)
            {
                if (child is FileBrowserEntriesBand)
                    throw Error(child, "display", "This flex item has an owner-specific width allocation.");
                if (Get(child, LayoutProperties.Position) == PositionMode.Absolute)
                    throw Error(child, "position", "A flex row item needs static positioning.");
                Edges edge = Padding(child) + Border(child);
                Edges margin = Margin(child);
                FlexContentLengthResolver resolve = (property, basis, itemEdges, automatic, floor) =>
                    ResolveContentLength(root, child, property, basis, itemEdges, automatic,
                        intrinsic: null, floor: floor);
                (double? specified, double? basis) = ResolveFlexItemBasis(child,
                    LayoutProperties.Width, inner, edge, resolve);
                LayoutLength basisValue = Get(child, LayoutProperties.FlexBasis);
                LayoutLength minimumValue = Get(child, LayoutProperties.MinWidth);
                if ((!basis.HasValue && basisValue.IsAuto) || minimumValue.IsAuto)
                    throw Error(child, minimumValue.IsAuto ? "min-width" : "width",
                        "This flex item needs intrinsic width measurement, which cannot be resolved independently.");

                var item = new FlexItem(child, margin, edge)
                {
                    Grow = Get(child, LayoutProperties.FlexGrow),
                    Shrink = Get(child, LayoutProperties.FlexShrink)
                };
                SetFlexItemSizing(item, true, inner, edge.Horizontal, specified, basis, resolve,
                    () => basis ?? 0, () => 0);
                items.Add(item);
            }

            ChargeWork(children.Count);
            Calculation.SizeFlexLine(items, inner, gap, true, ChargeWork);
            var result = new Dictionary<UiElement, double>(ReferenceEqualityComparer.Instance);
            foreach (FlexItem item in items) result[item.Element] = item.Target;
            _rowWidths[row] = result;
            return result;
        }

        private void ChargeWork(int amount)
        {
            if (amount < 0 || amount > MaximumLayoutWork - _work)
                throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
            _work += amount;
        }
    }

    private static bool IsHorizontalFlex(UiElement element) =>
        Get(element, LayoutProperties.Direction) is FlexDirection.Row or FlexDirection.RowReverse;
    internal static (double Horizontal, double Vertical) BorderExtents(UiElement element)
    {
        Edges border = Border(element);
        return (border.Horizontal, border.Vertical);
    }
    internal static BlockLayoutResult Calculate(UiRoot root, LogicalBounds viewport, PlainTextPreparer? prepareText, InlineTextPreparer? prepareInline, TextContentMeasurer? measureText = null, InlineTextMaxContentMeasurer? measureInlineMaxContent = null, InlineTextIntrinsicMeasurer? measureInlineIntrinsic = null, TextEditorGeometryPreparer? prepareEditor = null, TextBoxGeometryPreparer? prepareTextBox = null)
        => Calculate(root, viewport, prepareText, prepareInline, measureText, measureInlineMaxContent,
            measureInlineIntrinsic, prepareEditor, prepareTextBox, null);

    internal static BlockLayoutResult Calculate(UiRoot root, LogicalBounds viewport, PlainTextPreparer? prepareText,
        InlineTextPreparer? prepareInline, TextContentMeasurer? measureText,
        InlineTextMaxContentMeasurer? measureInlineMaxContent, InlineTextIntrinsicMeasurer? measureInlineIntrinsic,
        TextEditorGeometryPreparer? prepareEditor, TextBoxGeometryPreparer? prepareTextBox,
        Func<DataGrid, double, bool>? completeDataGridLayout)
    {
        ArgumentNullException.ThrowIfNull(root); root.VerifyOwnerThread(); int count = 0, layoutWork = 0;
        if (Get(root, StyleProperties.ClipPath) != ClipShape.None)
            throw Error(root, "clip-path", "The UI root does not support shape clipping.");

        void ChargeLayoutWork(int amount)
        {
            if (amount > MaximumLayoutWork - layoutWork)
            {
                layoutWork = MaximumLayoutWork + 1;
                throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
            }
            layoutWork += amount;
        }
        void Check(UiNode node, int depth, bool ancestorOmitted)
        {
            if (depth > MaximumDepth || ++count > MaximumElements) throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
            if (node is UiElement structural && IsBreak(structural) && structural.InternalChildren.Count != 0)
                throw Error(structural, "children", "A br element must be empty.");
            if (ancestorOmitted)
            {
                foreach (UiNode child in node.InternalChildren) Check(child, depth + 1, ancestorOmitted: true);
                return;
            }

            LayoutDisplay display = node is UiElement styled ? styled.StoredDisplay : default;
            bool omitted = false;
            if (node is UiElement positioned)
            {
                omitted = display == LayoutDisplay.None ||
                    (depth == 0 && positioned.Parent is UiElement rootParent && IsOmittedByDisplayNone(rootParent));
                PositionMode position = Get(positioned, LayoutProperties.Position);
                if (!omitted && IsTableLayoutRole(display) &&
                    positioned.Parent is UiElement tableParent &&
                    IsActualInFlowItem(positioned, display, tableParent.StoredDisplay, position))
                    throw Error(positioned, "display", "A table structure cannot be a direct flex or grid item.");
                if (!omitted && Get(positioned, LayoutProperties.ZIndex) is not null &&
                    position == PositionMode.Static && positioned.Parent is UiElement itemParent &&
                    IsActualInFlowItem(positioned, display, itemParent.StoredDisplay, position))
                    throw Error(positioned, "z-index", "A numeric z-index is unsupported on a static in-flow flex or grid item.");
                if (position != PositionMode.Static)
                {
                    if (positioned is UiRoot) throw Error(positioned, "position", "The host root cannot be positioned.");
                    if (Get(positioned, LayoutProperties.OverflowX) == OverflowMode.Auto || Get(positioned, LayoutProperties.OverflowY) == OverflowMode.Auto)
                        throw Error(positioned, "position", "An overflow area cannot be positioned.");
                    if (positioned is not Control && display is LayoutDisplay.Inline or LayoutDisplay.ListItem or LayoutDisplay.Flex or LayoutDisplay.Grid)
                        throw Error(positioned, "position", "Positioned ordinary elements must use block display.");
                    if (position == PositionMode.Relative && positioned.Parent is UiElement layoutParent && layoutParent.StoredDisplay is LayoutDisplay.Flex or LayoutDisplay.Grid)
                        throw Error(positioned, "position", "Relative positioning of in-flow flex or grid items is unsupported.");
                    if (position == PositionMode.Absolute)
                    {
                        for (UiNode? ancestor = positioned.Parent; ancestor is UiElement parent; ancestor = parent.Parent)
                        {
                            if (Get(parent, LayoutProperties.Position) is PositionMode.Relative or PositionMode.Absolute ||
                                HasFilterContext(parent) || !Get(parent, StyleProperties.Transform).IsNone) break;
                            if (Get(parent, LayoutProperties.OverflowX) == OverflowMode.Auto || Get(parent, LayoutProperties.OverflowY) == OverflowMode.Auto || IsClippingOverflow(parent))
                                throw Error(positioned, "position", "An absolute containing block cannot cross an overflow-area boundary.");
                        }
                    }
                }
            }
            if (node is UiElement element && IsBreak(element))
            {
                if (display is not (LayoutDisplay.Inline or LayoutDisplay.None))
                    throw Error(element, "display", "Block-displayed br elements are unsupported.");
            }
            if (node is UiElement clipScroll)
            {
                OverflowMode overflowX = Get(clipScroll, LayoutProperties.OverflowX), overflowY = Get(clipScroll, LayoutProperties.OverflowY);
                bool clipsOverflow = overflowX is OverflowMode.Clip or OverflowMode.Hidden || overflowY is OverflowMode.Clip or OverflowMode.Hidden;
                if (clipsOverflow && (overflowX != overflowY || overflowX is not (OverflowMode.Clip or OverflowMode.Hidden)))
                    throw Error(clipScroll, overflowX is OverflowMode.Clip or OverflowMode.Hidden ? "overflow-y" : "overflow-x", "Clipping overflow modes must be paired with the same value on both axes.");
                if (clipsOverflow)
                {
                    if (clipScroll is UiRoot) throw Error(clipScroll, "overflow", "The host root cannot clip overflow; apply overflow:clip to an ordinary child element.");
                    if (!omitted)
                    {
                        if (overflowX == OverflowMode.Hidden)
                        {
                            if (clipScroll is not Label label || !label.SupportsHiddenOverflow)
                                throw Error(clipScroll, "overflow", "Paired overflow:hidden is supported only on plain Label leaves.");
                        }
                        else
                        {
                            if (clipScroll is Control) throw Error(clipScroll, "overflow", "Controls cannot be overflow clipping containers.");
                            if (display is not (LayoutDisplay.Block or LayoutDisplay.Flex or LayoutDisplay.Grid))
                                throw Error(clipScroll, "display", "Paired overflow:clip is supported on ordinary block, flex and grid elements.");
                        }
                        if (HasRoundedCorners(clipScroll))
                            throw Error(clipScroll, "overflow", "Rounded overflow clips are unsupported.");
                    }
                }
            }
            if (node is UiElement scroll && (Get(scroll, LayoutProperties.OverflowY) == OverflowMode.Auto || Get(scroll, LayoutProperties.OverflowX) == OverflowMode.Auto))
            {
                bool horizontal = Get(scroll, LayoutProperties.OverflowX) == OverflowMode.Auto;
                if (horizontal && Get(scroll, LayoutProperties.OverflowY) != OverflowMode.Auto)
                    throw Error(scroll, "overflow-y", "Horizontal overflow currently requires vertical overflow auto.");
                if (scroll is UiRoot)
                    throw Error(scroll, horizontal ? "overflow-x" : "overflow-y", "The host root cannot be an overflow area; apply overflow to an ordinary child element.");
                if (!omitted)
                {
                    if (scroll is Control) throw Error(scroll, horizontal ? "overflow-x" : "overflow-y", "Controls cannot be overflow areas.");
                    bool noWrapFlexRow = display == LayoutDisplay.Flex && horizontal &&
                        Get(scroll, LayoutProperties.Direction) == FlexDirection.Row && Get(scroll, LayoutProperties.Wrap) == FlexWrap.NoWrap;
                    LayoutLength height = Get(scroll, LayoutProperties.Height);
                    bool pixelHeightFlexRow = noWrapFlexRow && height.Kind == LayoutLengthKind.Pixels;
                    bool autoHeightFlexRow = noWrapFlexRow && height.IsAuto && IsBoundedNoWrapFlexRowTree(scroll, ChargeLayoutWork);
                    bool hasDefaultRowPaddingAndRadius =
                        (pixelHeightFlexRow || autoHeightFlexRow) && Padding(scroll) == default && !HasRoundedCorners(scroll);
                    pixelHeightFlexRow &= hasDefaultRowPaddingAndRadius;
                    autoHeightFlexRow &= hasDefaultRowPaddingAndRadius;
                    bool autoHeightColumnViewport = IsAutoHeightVerticalOverflow(scroll);
                    bool ownerAllocatedViewportHeight = scroll.Parent is UiElement owner && owner.AllowsAllocatedViewportHeight(scroll) &&
                        Get(scroll, LayoutProperties.Height) == LayoutLength.Percentage(100);
                    if (pixelHeightFlexRow)
                    {
                        if (scroll.InternalChildren.Any(child => child is UiText text && !Whitespace(text.Text)))
                            throw Error(scroll, "children", "A scrolling flex row cannot contain non-whitespace UiText siblings.");
                    }
                    else if (!autoHeightFlexRow)
                    {
                        UiElement[] children = scroll.InternalChildren.OfType<UiElement>().ToArray();
                        if (children.Length != 1 || children[0] is Control or UiRoot ||
                            autoHeightColumnViewport && children[0].GetType() != typeof(UiElement) ||
                            scroll.InternalChildren.Any(child => child is UiText text && !Whitespace(text.Text)))
                        {
                            if (autoHeightColumnViewport)
                                throw Error(scroll, "children", "An auto-height overflow pane requires one ordinary block content element and no UiText siblings.");
                            throw Error(scroll, "children", "An overflow area requires one ordinary block content element and no UiText siblings.");
                        }
                        if (autoHeightColumnViewport)
                        {
                            if (AutoHeightVerticalOverflowShapeError(scroll) is { } shapeError)
                                throw Error(scroll, shapeError.Property, shapeError.Message);
                        }
                        else if (Get(scroll, LayoutProperties.Height).IsAuto)
                            throw Error(scroll, horizontal ? "overflow-x" : "height", "Auto-height overflow is supported only for a vertical pane allocated by a definite nowrap flex column.");
                        else
                        {
                            string? invalidPaneProperty = null;
                            if (display != LayoutDisplay.Block) invalidPaneProperty = "display";
                            else if (!Get(scroll, LayoutProperties.Width).IsAuto) invalidPaneProperty = "width";
                            else if (Get(scroll, LayoutProperties.Height).Kind != LayoutLengthKind.Pixels && !ownerAllocatedViewportHeight)
                                invalidPaneProperty = "height";
                            else if (!Get(scroll, LayoutProperties.MinWidth).IsAuto) invalidPaneProperty = "min-width";
                            else if (Get(scroll, LayoutProperties.MaxWidth).Kind != LayoutLengthKind.None) invalidPaneProperty = "max-width";
                            else if (!Get(scroll, LayoutProperties.MinHeight).IsAuto) invalidPaneProperty = "min-height";
                            else if (Get(scroll, LayoutProperties.MaxHeight).Kind != LayoutLengthKind.None) invalidPaneProperty = "max-height";
                            else if (HasRoundedCorners(scroll)) invalidPaneProperty = "border-radius";
                            if (invalidPaneProperty is not null)
                                throw Error(scroll, invalidPaneProperty,
                                    "An overflow area requires display:block, auto width, fixed pixel height, no min/max size and no rounded clip.");
                        }
                        UiElement content = children[0];
                        LayoutLength contentWidth = Get(content, LayoutProperties.Width);
                        bool allowedWidth = contentWidth.IsAuto || horizontal && (contentWidth.Kind == LayoutLengthKind.MaxContent || contentWidth.Kind == LayoutLengthKind.Pixels && contentWidth.Value > 0);
                        string? invalidContentProperty = null;
                        if (!allowedWidth) invalidContentProperty = "width";
                        else if (!Get(content, LayoutProperties.Height).IsAuto) invalidContentProperty = "height";
                        else if (content.StoredDisplay != LayoutDisplay.Block &&
                            !(autoHeightColumnViewport && content.StoredDisplay == LayoutDisplay.Grid))
                            invalidContentProperty = "display";
                        else if (!Get(content, LayoutProperties.MinWidth).IsAuto) invalidContentProperty = "min-width";
                        else if (!Get(content, LayoutProperties.MinHeight).IsAuto) invalidContentProperty = "min-height";
                        else if (Get(content, LayoutProperties.MaxWidth).Kind != LayoutLengthKind.None) invalidContentProperty = "max-width";
                        else if (Get(content, LayoutProperties.MaxHeight).Kind != LayoutLengthKind.None) invalidContentProperty = "max-height";
                        if (invalidContentProperty is not null)
                        {
                            if (autoHeightColumnViewport)
                                throw Error(scroll, "children", "Allocated vertical overflow content must be an auto-height block or Grid with no min/max size.");
                            throw Error(content, invalidContentProperty,
                                "Overflow content must be an auto-height block with no min/max size; horizontal overflow also allows positive pixel or max-content width.");
                        }
                    }
                }
            }
            foreach (var child in node.InternalChildren) Check(child, depth + 1, omitted);
        }
        void CheckCurrentTree()
        {
            count = 0;
            Check(root, 0, ancestorOmitted: false);
        }

        Check(root, 0, ancestorOmitted: false);
        return new Calculation(new(prepareText, measureText, measureInlineMaxContent,
            measureInlineIntrinsic, prepareTextBox, prepareInline, prepareEditor), ChargeLayoutWork,
            completeDataGridLayout, CheckCurrentTree).Run(root, viewport);
    }
    internal static void ValidateInlineStyles(UiRoot root)
    {
        void Walk(UiElement element)
        {
            LayoutDisplay display = element.StoredDisplay;
            if (display == LayoutDisplay.None) return;

            if (element is not Control && display is not (LayoutDisplay.Flex or LayoutDisplay.Grid))
            {
                NormalFlowKind normalFlow = ClassifyNormalFlow(element);
                if (normalFlow == NormalFlowKind.Mixed)
                {
                    foreach (MixedFlowPart part in BuildMixedFlowParts(element))
                    {
                        if (part.Inline is { } inline)
                            _ = CollectInline(element, inline, collect: false);
                        else if (part.Block is { } block)
                            Walk(block);
                    }
                    return;
                }

                if (normalFlow == NormalFlowKind.Paragraph)
                {
                    _ = CollectInline(element, collect: false);
                    return;
                }
            }

            IReadOnlyList<UiNode> children = element.InternalChildren;
            for (int index = 0; index < children.Count; index++)
                if (children[index] is UiElement child) Walk(child);
        }
        Walk(root);
    }
    internal static void ValidateInlineOwnerPaintStyles(IEnumerable<UiElement> owners, int skip = 0)
    {
        ArgumentNullException.ThrowIfNull(owners);
        if (skip < 0) throw new ArgumentOutOfRangeException(nameof(skip));
        int index = 0;
        foreach (UiElement owner in owners)
        {
            if (index++ < skip) continue;
            ValidateInlineOwnerPaintStyle(owner);
        }
    }
    private static void ValidateInlineOwnerPaintStyle(UiElement owner)
    {
        if (owner.StoredDisplay == LayoutDisplay.None ||
            Get(owner, StyleProperties.Visibility) == VisibilityMode.Hidden) return;
        if (owner.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> image) &&
            image.Value is not null)
        {
            string source = image.Source.Selector is { Length: > 0 } selector
                ? $"winning selector '{selector}'" : $"winning origin '{image.Source.Origin}'";
            throw Error(owner, "background-image", $"Inline text-run owners do not support background images ({source}).");
        }
        if (Get(owner, StyleProperties.ClipPath) != ClipShape.None)
            throw Error(owner, "clip-path", "Inline text-run owners do not support shape clipping.");
        if (owner.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> opacity) &&
            opacity.Value < 1)
            throw Error(owner, "opacity", "Inline text-run owners do not support opacity.");
        if (owner.TryGetEffectiveStyle(StyleProperties.FilterBlur, out EffectiveStyle<double?> filterBlur) &&
            filterBlur.Value is not null)
            throw Error(owner, "filter", "Inline text-run owners do not support filter blur.");
        if (owner.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur,
            out EffectiveStyle<double?> backdropFilterBlur) && backdropFilterBlur.Value is not null)
            throw Error(owner, "backdrop-filter", "Inline text-run owners do not support backdrop blur.");
    }
    internal static bool IsTableStructureWithoutDecoration(LayoutDisplay display) =>
        display is LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or
            LayoutDisplay.TableRow or LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn;

    private static void ValidateTableStructureDecoration(UiElement element)
    {
        // Style validation runs before presentation transitions commit their targets for this frame.
        bool hasBackgroundColour = element.TryGetBackgroundColorTarget(out EffectiveStyle<RgbaColor?> background) &&
            background.Value is { A: > 0 };
        bool hasRoundedCorners = false;
        for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
        {
            StyleProperty<double> corner = StyleProperties.BorderRadiusCorners[index];
            if (element.TryGetBorderRadiusTarget(corner, out EffectiveStyle<double> radius) && radius.Value != 0)
            {
                hasRoundedCorners = true;
                break;
            }
        }
        bool hasShadow = element.TryGetBoxShadowTarget(out EffectiveStyle<BoxShadowList?> shadow) && shadow.Value is not null;

        if (hasBackgroundColour || hasRoundedCorners || hasShadow)
            throw Error(element, "background-color", "Table structures do not support backgrounds, rounded corners or shadows.");
    }

    internal static void ValidateTableStyles(UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.VerifyOwnerThread();
        int count = 0;
        void Walk(UiNode node, int depth)
        {
            if (depth > MaximumDepth || ++count > MaximumElements)
                throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
            if (node is not UiElement element) return;
            LayoutDisplay display = element.StoredDisplay;
            if (display == LayoutDisplay.None) return;
            if (IsTableStructureWithoutDecoration(display))
            {
                if (Get(element, StyleProperties.Visibility) != VisibilityMode.Hidden &&
                    Get(element, StyleProperties.BackgroundImage) is not null)
                    throw Error(element, "background-image", "Table groups, rows and columns do not support background images.");
                ValidateTableStructureDecoration(element);
            }
            if (element is not Control && IsListTag(element, "th") && display == LayoutDisplay.TableCell)
                ValidateTableHeaderStyle(element);
            foreach (UiNode child in element.InternalChildren) Walk(child, depth + 1);
        }
        Walk(root, 0);
    }
    private readonly record struct Edges(double Left, double Top, double Right, double Bottom)
    {
        public double Horizontal => Finite(Left + Right);
        public double Vertical => Finite(Top + Bottom);
        public static Edges operator +(Edges a, Edges b) => new(Finite(a.Left + b.Left), Finite(a.Top + b.Top), Finite(a.Right + b.Right), Finite(a.Bottom + b.Bottom));
    }
    private sealed class Node(UiElement element, Edges margin, Edges padding, Edges border)
    {
        public UiElement Element = element;
        public Edges Margin = margin, Padding = padding, Border = border;
        public double Width, Height, X, Y, TopMargin = margin.Top, BottomMargin = margin.Bottom;
        public double? FirstBaseline;
        public ContentBaseline? MeasuredBaseline;
        public double RelativeX, RelativeY;
        public bool Through;
        public List<Node> Children = [];
        public List<Node> PositionedChildren = [];
        public List<FlowEntry> Flow = [];
        public PreparedTextLayout? Text;
        public PreparedInlineParagraph? Inline;
        public PreparedTextLayout? Marker;
        public double MarkerBaseline;
        public bool HasActiveItemFallbackLine;
        public double ActiveItemFallbackBaseline;
        public double ScrollOffset;
        public double ScrollOffsetX;
        public Node? ScrollContent;
        public double BorderWidth => Finite(Width + Padding.Horizontal + Border.Horizontal);
        public double BorderHeight => Finite(Height + Padding.Vertical + Border.Vertical);
        public double OuterWidth => Finite(BorderWidth + Margin.Horizontal);
        public double OuterHeight => Finite(BorderHeight + Margin.Vertical);
    }
    internal readonly ref struct OwnedChildCandidate
    {
        private readonly Node _node;
        internal bool HasVerticalAutoOverflow { get; }
        internal double OuterHeight => _node.OuterHeight;
        internal double MarginLeft => _node.Margin.Left;
        internal double MarginTop => _node.Margin.Top;
        internal OwnedChildCandidate(object node, bool hasVerticalAutoOverflow) =>
            (_node, HasVerticalAutoOverflow) = ((Node)node, hasVerticalAutoOverflow);

        internal void AppendTo(object parent, double x, double y)
        {
            Node node = _node;
            node.X = x;
            node.Y = y;
            ((Node)parent).Children.Add(node);
        }
    }
    internal readonly ref struct OwnedChildBuilder
    {
        private readonly Calculation _calculation;
        private readonly Node _parent;
        private readonly double? _containingHeight;
        internal OwnedChildBuilder(object calculation, object parent, double? containingHeight) =>
            (_calculation, _parent, _containingHeight) = ((Calculation)calculation, (Node)parent, containingHeight);

        internal (double HorizontalEdges, double VerticalEdges, double MarginHorizontal,
            double MarginVertical, double MarginLeft, double MarginTop) GetBox(UiElement child)
        {
            Edges edges = Padding(child) + Border(child);
            Edges margin = Margin(child);
            return (edges.Horizontal, edges.Vertical, margin.Horizontal, margin.Vertical, margin.Left, margin.Top);
        }

        internal (double ContentWidth, double OuterWidth) ResolveCappedContentWidth(UiElement child,
            double availableOuterWidth) => _calculation.ResolveCappedContentWidth(child, availableOuterWidth);

        internal OwnedChildCandidate Build(UiElement child, double assignedContentWidth,
            double assignedContentHeight, UiElement? observedViewport) => _calculation.BuildOwnedChild(child,
                _parent.Width, _containingHeight, assignedContentWidth, assignedContentHeight, observedViewport);

        internal OwnedChildCandidate BuildNaturalHeight(UiElement child, double assignedContentWidth) =>
            _calculation.BuildNaturalHeightOwnedChild(child, _parent.Width, _containingHeight, assignedContentWidth);

        internal void Append(OwnedChildCandidate candidate, double x, double y) => candidate.AppendTo(_parent, x, y);
    }
    private sealed record FlowEntry(Node? Child, PreparedInlineParagraph? Inline, double X, double Y, double Width, double Height, bool Through = false);
    private readonly record struct BaselineSearch(double Value, bool Found, bool Stop)
    {
        internal static BaselineSearch Skip => new(0, false, false);
        internal static BaselineSearch Boundary => new(0, false, true);
        internal static BaselineSearch At(double value) => new(value, true, false);
    }
    private sealed class FlexItem(UiElement element, Edges margin, Edges edge)
    {
        public UiElement Element = element;
        public Edges Margin = margin, Edge = edge;
        public double Basis, Minimum, Maximum, Hypothetical, Target, Grow, Shrink;
        public bool Frozen;
        public bool AssignedHeightIsDefinite;
        public int ViolationSign;
        public Node? Node;
    }
    private delegate double? FlexContentLengthResolver(StyleProperty<LayoutLength> property,
        double? basis, double edges, double? automatic, bool floor);
    private static (double? Specified, double? Basis) ResolveFlexItemBasis(UiElement child,
        StyleProperty<LayoutLength> mainProperty, double? mainBasis, Edges edges,
        FlexContentLengthResolver resolveContentLength)
    {
        double? specified = resolveContentLength(mainProperty, mainBasis, edges.Horizontal, null, false);
        LayoutLength basisValue = Get(child, LayoutProperties.FlexBasis);
        if (!specified.HasValue && basisValue.IsAuto)
            specified = ResolveIndependentAspectWidth(child, edges, resolveContentLength);
        double? basis = basisValue.IsAuto
            ? specified
            : resolveContentLength(LayoutProperties.FlexBasis, mainBasis, edges.Horizontal, null, false);
        return (specified, basis);
    }

    private static double? ResolveIndependentAspectWidth(UiElement child, Edges edges,
        FlexContentLengthResolver resolveContentLength)
    {
        if (!Get(child, LayoutProperties.Width).IsAuto)
            return null;

        double? aspectRatio = Get(child, LayoutProperties.AspectRatio);
        if (!aspectRatio.HasValue)
            return null;

        LayoutLength height = Get(child, LayoutProperties.Height);
        if (height.IsAuto || height.HasPercentageTerm)
            return null;

        double? contentHeight = resolveContentLength(LayoutProperties.Height, null,
            edges.Vertical, null, true);
        if (!contentHeight.HasValue)
            return null;

        LayoutLength minimumHeight = Get(child, LayoutProperties.MinHeight);
        LayoutLength maximumHeight = Get(child, LayoutProperties.MaxHeight);
        if (minimumHeight.HasPercentageTerm || maximumHeight.HasPercentageTerm)
            return null;

        double minimum = resolveContentLength(LayoutProperties.MinHeight, null,
            edges.Vertical, null, true) ?? 0;
        double maximum = resolveContentLength(LayoutProperties.MaxHeight, null,
            edges.Vertical, null, true) ?? double.PositiveInfinity;
        double constrainedHeight = ClampContentSize(contentHeight.Value, minimum, maximum);
        return WidthFromAspectRatio(constrainedHeight, aspectRatio.Value, child, edges);
    }
    private static void SetFlexItemSizing(FlexItem item, bool row, double? mainBasis,
        double sizingEdge, double? specified, double? basis,
        FlexContentLengthResolver resolveContentLength, Func<double> naturalMain,
        Func<double> naturalMinimum)
    {
        UiElement child = item.Element;
        StyleProperty<LayoutLength> minimumProperty = row ? LayoutProperties.MinWidth : LayoutProperties.MinHeight;
        StyleProperty<LayoutLength> maximumProperty = row ? LayoutProperties.MaxWidth : LayoutProperties.MaxHeight;
        item.Basis = basis ?? naturalMain();

        double automaticMinimum = 0;
        if (Get(child, minimumProperty).IsAuto)
        {
            automaticMinimum = naturalMinimum();
            if (specified.HasValue) automaticMinimum = Math.Min(automaticMinimum, specified.Value);
            double? maximum = resolveContentLength(maximumProperty, mainBasis, sizingEdge, null, true);
            if (maximum.HasValue) automaticMinimum = Math.Min(automaticMinimum, maximum.Value);
        }

        item.Minimum = resolveContentLength(minimumProperty, mainBasis, sizingEdge, automaticMinimum, true) ?? automaticMinimum;
        item.Maximum = Math.Max(item.Minimum,
            resolveContentLength(maximumProperty, mainBasis, sizingEdge, null, true) ?? double.PositiveInfinity);
        item.Hypothetical = Math.Max(item.Minimum, Math.Min(Math.Max(0, item.Basis), item.Maximum));
        item.Target = item.Basis;
    }
    private interface ITrackIntrinsicMeasurement
    {
        (double Min, double Max) MeasureTrackIntrinsic(UiElement element);
    }

    private interface IGridChildLayout : ITrackIntrinsicMeasurement
    {
        double FitContentColumnWidth(UiElement child, double availableWidth, Edges edges, Edges margin);
        double ClampHeight(UiElement element, double contentHeight, double? containingHeight, double edges);
        Node BuildChild(UiElement child, double availableWidth, double? assignedContentWidth,
            double? assignedContentHeight);
    }

    private interface ITableChildLayout : ITrackIntrinsicMeasurement
    {
        Node BuildCell(UiElement element, double availableWidth, double assignedContentWidth);
    }

    private sealed class Calculation(ContentMeasurementContext measurement,
        Action<int> chargeLayoutWork, Func<DataGrid, double, bool>? completeDataGridLayout,
        Action validateMaterialisedTree) : IGridChildLayout, ITableChildLayout
    {
        private bool _chargeIntrinsicWork;
        private double _rootFontSize;
        private readonly Dictionary<UiElement, (double Min, double Max)> _intrinsic = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, (UiElement Table, LogicalBounds Bounds)> _pendingTableColumnGeometry = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY, double ExtentY, double Height, double OffsetY)> _scrollStates = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, int> _listOrdinals = new(ReferenceEqualityComparer.Instance);
        private readonly List<(UiElement Element, Node ContainingBlock)> _absoluteRequests = [];
        private readonly Dictionary<UiElement, Node> _scrollNodes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, int> _sourceOrder = new(ReferenceEqualityComparer.Instance);
        private bool _completedDataGridLayoutChanged;
        private UiRoot? _root;
        private LogicalBounds _viewport;
        private void ChargeLayoutWork() => chargeLayoutWork(1);
        private void ChargeLayoutWork(int count) => chargeLayoutWork(count);
        private void ChargeIntrinsicWork()
        {
            if (_chargeIntrinsicWork) ChargeLayoutWork();
        }

        (double Min, double Max) ITrackIntrinsicMeasurement.MeasureTrackIntrinsic(UiElement element)
        {
            bool previous = _chargeIntrinsicWork;
            _chargeIntrinsicWork = true;
            try { return Intrinsic(element); }
            finally { _chargeIntrinsicWork = previous; }
        }

        double IGridChildLayout.ClampHeight(UiElement element, double contentHeight,
            double? containingHeight, double edges) => Clamp(element, false, contentHeight, containingHeight, edges);

        Node IGridChildLayout.BuildChild(UiElement child, double availableWidth,
            double? assignedContentWidth, double? assignedContentHeight) =>
            Build(child, availableWidth, null, assignedContentWidth, assignedContentHeight, boundary: true);

        Node ITableChildLayout.BuildCell(UiElement element, double availableWidth, double assignedContentWidth) =>
            Build(element, availableWidth, null, assignedContentWidth, null, boundary: true, tableCell: true);

        public BlockLayoutResult Run(UiRoot root, LogicalBounds viewport)
        {
            _root = root; _viewport = viewport;
            _rootFontSize = Get(root, StyleProperties.FontSize);

            void RebuildTreeOrder()
            {
                _listOrdinals.Clear();
                _sourceOrder.Clear();
                AssignListOrdinals(root);
                int sourceIndex = 0;
                foreach (UiElement element in ParticipatingElements(root))
                {
                    _sourceOrder[element] = sourceIndex++;
                    // A reached pane changing from Auto to paired Visible or Clip needs a committed zero reset.
                    if (!element.HasCommittedAutoOverflow) continue;
                    OverflowMode modeX = Get(element, LayoutProperties.OverflowX), modeY = Get(element, LayoutProperties.OverflowY);
                    if (modeX == OverflowMode.Visible && modeY == OverflowMode.Visible || modeX == OverflowMode.Clip && modeY == OverflowMode.Clip)
                        _scrollStates[element] = (modeX, 0, 0, 0, modeY, 0, 0, 0);
                }
            }
            RebuildTreeOrder();
            Node? selectedRoot = null;
            if (root.StoredDisplay != LayoutDisplay.None)
            {
                // UiRoot is the host's initial containing block, not an authored auto-height div.
                Node node = Build(root, viewport.Width, viewport.Height, viewport.Width, viewport.Height, boundary: true);
                selectedRoot = node;
                // Build has assigned each DataGrid its height; finish allocated grids while collecting absolute children.
                CompleteAllocatedGridsAndQueueAbsoluteChildren(node, node);
                for (int index = 0; index < _absoluteRequests.Count; index++)
                {
                    var request = _absoluteRequests[index];
                    Node positioned = BuildAbsolute(request.Element, request.ContainingBlock);
                    request.ContainingBlock.PositionedChildren.Add(positioned);
                    CompleteAllocatedGridsAndQueueAbsoluteChildren(positioned, positioned);
                }
                if (_completedDataGridLayoutChanged)
                {
                    validateMaterialisedTree();
                    RebuildTreeOrder();
                }
                foreach (var pair in _scrollNodes)
                {
                    UiElement element = pair.Key; Node scrollNode = pair.Value;
                    var old = _scrollStates[element];
                    bool flexRow = element.StoredDisplay == LayoutDisplay.Flex;
                    Node? content = scrollNode.ScrollContent;
                    double positionedRight = flexRow
                        ? scrollNode.Children.Aggregate(0d, (extent, child) => Math.Max(extent, MaxRightPositioned(child)))
                        : content is null ? 0 : MaxRightPositioned(content);
                    double positionedBottom = flexRow
                        ? scrollNode.Children.Aggregate(0d, (extent, child) => Math.Max(extent, MaxBottomPositioned(child)))
                        : content is null ? 0 : MaxBottomPositioned(content);
                    (double transformedRight, double transformedBottom) = flexRow
                        ? scrollNode.Children.Aggregate((Right: 0d, Bottom: 0d), (extent, child) =>
                        {
                            var childExtent = GetTransformedOverflowExtent(child);
                            return (Math.Max(extent.Right, childExtent.Right), Math.Max(extent.Bottom, childExtent.Bottom));
                        })
                        : content is null ? (0d, 0d) : GetTransformedOverflowExtent(content);
                    double extentX = old.ModeX == OverflowMode.Auto
                        ? Math.Max(old.ExtentX, Math.Max(positionedRight, transformedRight)) : old.ExtentX;
                    double extentY = old.ModeY == OverflowMode.Auto
                        ? Math.Max(old.ExtentY, Math.Max(positionedBottom, transformedBottom)) : old.ExtentY;
                    if (!flexRow && content is not null && old.ModeX == OverflowMode.Visible && old.ModeY == OverflowMode.Auto && positionedRight > old.Width + 0.001)
                        throw Error(content.Element, "width", "Vertical overflow content must fit the viewport width.");
                    double offsetX = Math.Clamp(element.ScrollOffsetXForLayout, 0, Math.Max(0, extentX - old.Width));
                    double offsetY = Math.Clamp(element.ScrollOffsetForLayout, 0, Math.Max(0, extentY - old.Height));
                    _scrollStates[element] = (old.ModeX, extentX, old.Width, offsetX, old.ModeY, extentY, old.Height, offsetY);
                    scrollNode.ScrollOffsetX = offsetX; scrollNode.ScrollOffset = offsetY;
                }
            }

            var output = new LayoutOutput(chargeLayoutWork, _sourceOrder);
            return output.CreateResult(root, selectedRoot, viewport, _pendingTableColumnGeometry, _scrollStates);
        }

        private void AssignListOrdinals(UiElement root)
        {
            void Visit(UiElement element)
            {
                LayoutDisplay display = element.StoredDisplay;
                if (display == LayoutDisplay.None) return;
                bool list = IsHtmlListContainer(element);
                if (list && element is Control)
                    throw Error(element, "display", "ul and ol list containers must be ordinary elements, not controls.");
                if (display == LayoutDisplay.ListItem && (element is Control || !IsListTag(element, "li")))
                    throw Error(element, "display", "list-item display is supported only on li elements.");
                if (list)
                {
                    int ordinal = 0;
                    foreach (UiNode child in element.InternalChildren)
                    {
                        if (child is UiText text)
                        {
                            if (!Whitespace(text.Text)) throw Error(element, "children", "A list accepts only li items and formatting whitespace.");
                            continue;
                        }
                        if (child is not UiElement item)
                            throw Error(element, "children", "A list accepts only li items and formatting whitespace.");
                        LayoutDisplay itemDisplay = item.StoredDisplay;
                        if (itemDisplay == LayoutDisplay.None) continue;
                        if (item is Control || !IsListTag(item, "li"))
                            throw Error(element, "children", "A list accepts only li items and formatting whitespace.");
                        if (itemDisplay == LayoutDisplay.ListItem && display != LayoutDisplay.Block)
                            throw Error(item, "display", "An active list item requires its ul or ol parent to have block display.");
                        if (itemDisplay == LayoutDisplay.ListItem) _listOrdinals[item] = ++ordinal;
                        Visit(item);
                    }
                    return;
                }
                if (display == LayoutDisplay.ListItem)
                {
                    bool hasVisibleOrdinaryListParent = element.Parent is UiElement parent && parent is not Control &&
                        IsHtmlListContainer(parent) && parent.StoredDisplay != LayoutDisplay.None;
                    if (!hasVisibleOrdinaryListParent)
                        throw Error(element, "display", "An active list item must be an li directly inside a visible ul or ol.");
                }
                foreach (UiElement child in element.InternalChildren.OfType<UiElement>())
                    if (child.StoredDisplay != LayoutDisplay.None) Visit(child);
            }
            Visit(root);
        }
        private ContentMeasurement Measure(Control control, double width, bool needsFirstBaseline = false)
        {
            control.EnsureSupportedWhiteSpace();
            ContentMeasurementContext context = measurement with { NeedsFirstBaseline = needsFirstBaseline };

            ContentMeasurement MeasureStock()
            {
                try { return control.MeasureContent(context, Math.Max(0, width)); }
                catch (NotSupportedException ex) { throw Error(control, "width", ex.Message); }
            }

            ContentMeasurement result;
            if (control is CustomControl || !control.HasCustomContentMeasurement)
            {
                result = MeasureStock();
            }
            else
            {
                ContentMeasurement? baseMeasurement = null;
                var input = new CustomControlMeasureInput(
                    CustomContentMeasurementRequest.Both,
                    Math.Max(0, width), control.CaptureExtensionStyles(),
                    () =>
                    {
                        ContentMeasurement stock = MeasureStock();
                        baseMeasurement = stock;
                        return new CustomContentMeasurement(stock.MinContentWidth, stock.MaxContentWidth, stock.Height);
                    });
                CustomContentMeasurement measured = control.MeasureExtensionContent(input);
                if (baseMeasurement is { } stock && measured == input.BaseMeasurement)
                    result = stock;
                else
                    result = new ContentMeasurement(measured.MinContentWidth, measured.PreferredContentWidth, measured.Height);
            }
            if (!double.IsFinite(result.MinContentWidth) || !double.IsFinite(result.MaxContentWidth) || !double.IsFinite(result.Height) ||
                result.MinContentWidth < 0 || result.MaxContentWidth < result.MinContentWidth || result.Height < 0)
                throw new InvalidOperationException("Content measurement returned invalid dimensions.");
            return result;
        }

        private (double Min, double Max) ApplyCustomIntrinsicWidth(UiElement element,
            Func<(double Min, double Max)> measureBase)
        {
            var input = new CustomControlMeasureInput(CustomContentMeasurementRequest.Width, 0,
                element.CaptureExtensionStyles(),
                () =>
                {
                    var measured = measureBase();
                    return new CustomContentMeasurement(measured.Min, measured.Max, 0);
                });
            CustomContentMeasurement result = element.MeasureExtensionContent(input);
            return (result.MinContentWidth, result.PreferredContentWidth);
        }

        private (double Min, double Max) Intrinsic(UiElement element)
        {
            if (_intrinsic.TryGetValue(element, out var known)) return known;
            ChargeIntrinsicWork();
            bool nonWrappingColumn = element.StoredDisplay == LayoutDisplay.Flex &&
                Get(element, LayoutProperties.Direction) is (FlexDirection.Column or FlexDirection.ColumnReverse) &&
                Get(element, LayoutProperties.Wrap) == FlexWrap.NoWrap;
            (double Min, double Max) MeasureStockIntrinsic()
            {
                if (!nonWrappingColumn && HasUnsupportedIntrinsicWidthFlex(element))
                    throw Error(element, "width", "Intrinsic measurement of a subtree containing a flex, grid or table container is unsupported; supply definite sizing and an explicit minimum.");
                (double Min, double Max) stock;
                if (nonWrappingColumn)
                {
                    stock = MeasureNonWrappingColumnIntrinsic(element);
                }
                else if (element.TryGetIntrinsicContentWidths(GetIntrinsicOuterWidths, out var ownedWidths))
                {
                    stock = ownedWidths;
                }
                else if (element is Control control)
                {
                    if (control is CustomControl)
                    {
                        stock = (0, 0);
                    }
                    else
                    {
                        ContentMeasurement measured;
                        try
                        {
                            measured = control.MeasureContent(
                                measurement with { IsIntrinsicWidthRequest = true }, 0);
                        }
                        catch (NotSupportedException ex) { throw Error(control, "width", ex.Message); }
                        stock = (measured.MinContentWidth, measured.MaxContentWidth);
                    }
                }
                else
                {
                    NormalFlowKind normalFlow = ClassifyNormalFlow(element);
                    if (normalFlow == NormalFlowKind.Mixed)
                    {
                        double min = 0, max = 0;
                        foreach (MixedFlowPart part in BuildMixedFlowParts(element))
                        {
                            ChargeIntrinsicWork();
                            var contribution = part.Inline is { } inline
                                ? MeasureInlineIntrinsic(element, CollectInline(element, inline).Runs)
                                : MeasureBlockIntrinsicContribution(part.Block!);
                            min = Math.Max(min, contribution.Min);
                            max = Math.Max(max, contribution.Max);
                        }
                        stock = (min, max);
                    }
                    else if (normalFlow == NormalFlowKind.Paragraph)
                    {
                        stock = MeasureInlineIntrinsic(element, CollectInline(element).Runs);
                    }
                    else
                    {
                        double min = 0, max = 0;
                        foreach (UiElement child in BlockChildren(element))
                        {
                            ChargeIntrinsicWork();
                            var contribution = MeasureBlockIntrinsicContribution(child);
                            min = Math.Max(min, contribution.Min);
                            max = Math.Max(max, contribution.Max);
                        }
                        stock = (min, max);
                    }
                }
                if (!double.IsFinite(stock.Min) || !double.IsFinite(stock.Max) || stock.Min < 0 || stock.Max < stock.Min)
                    throw new InvalidOperationException("Intrinsic sizing produced invalid dimensions.");
                return stock;
            }

            (double Min, double Max) result;
            if (element.HasCustomContentMeasurement)
                result = ApplyCustomIntrinsicWidth(element, MeasureStockIntrinsic);
            else result = MeasureStockIntrinsic();
            if (!double.IsFinite(result.Min) || !double.IsFinite(result.Max) || result.Min < 0 || result.Max < result.Min)
                throw new InvalidOperationException("Intrinsic sizing produced invalid dimensions.");
            _intrinsic[element] = result; return result;
        }

        private (double Min, double Max) MeasureNonWrappingColumnIntrinsic(UiElement column)
        {
            double minimum = 0, preferred = 0;
            foreach (UiElement child in BlockChildren(column))
            {
                ChargeIntrinsicWork();
                (double Min, double Max) intrinsic;
                LayoutLength childWidth = Get(child, LayoutProperties.Width);
                if (IsDefiniteNumericLength(childWidth))
                {
                    intrinsic = (0, 0);
                }
                else if (child.StoredDisplay == LayoutDisplay.Flex &&
                    Get(child, LayoutProperties.Direction) is (FlexDirection.Row or FlexDirection.RowReverse) &&
                    Get(child, LayoutProperties.Wrap) == FlexWrap.NoWrap)
                {
                    LayoutLength[] rowWidths =
                    [
                        Get(child, LayoutProperties.MinWidth),
                        Get(child, LayoutProperties.MaxWidth)
                    ];
                    if (rowWidths.Any(static value => value.Kind == LayoutLengthKind.Percentage) ||
                        !TryMeasureBoundedNoWrapFlexRow(child, column, 0, out intrinsic,
                            percentageBasisIsDefinite: false))
                        throw Error(child, "width", "This row needs a definite width before its column can be measured.");
                }
                else
                {
                    intrinsic = Intrinsic(child);
                }

                Edges edges = Padding(child) + Border(child);
                Edges margins = Margin(child);
                var contribution = IntrinsicBlockOuterWidthContributions(child, intrinsic, edges, margins);
                minimum = Math.Max(minimum, contribution.Min);
                preferred = Math.Max(preferred, contribution.Max);
            }

            return (minimum, preferred);
        }

        internal (double Min, double Max) GetIntrinsicOuterWidths(UiElement element)
        {
            (double Min, double Max) content = Intrinsic(element);
            Edges edges = Padding(element) + Border(element);
            Edges margins = Margin(element);
            return (Finite(content.Min + edges.Horizontal + margins.Horizontal),
                Finite(content.Max + edges.Horizontal + margins.Horizontal));
        }

        private bool HasUnsupportedIntrinsicWidthFlex(UiElement element)
        {
            ChargeIntrinsicWork();
            LayoutDisplay display = element.StoredDisplay;
            if (display == LayoutDisplay.None) return false;
            if (display is LayoutDisplay.Flex or LayoutDisplay.Grid or LayoutDisplay.Table or LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn) return true;
            IReadOnlyList<UiNode> children = element.InternalChildren;
            for (int index = 0; index < children.Count; index++)
            {
                if (children[index] is not UiElement child) continue;
                ChargeIntrinsicWork();
                LayoutDisplay childDisplay = child.StoredDisplay;
                if (childDisplay == LayoutDisplay.None || Get(child, LayoutProperties.Position) == PositionMode.Absolute ||
                    child.HasCustomContentMeasurement || HasDefiniteIntrinsicWidth(child)) continue;
                if (HasUnsupportedIntrinsicWidthFlex(child)) return true;
            }
            return false;
        }

        private (double Min, double Max) MeasureInlineIntrinsic(UiElement owner, IReadOnlyList<InlineTextRun> runs)
        {
            foreach (InlineTextRun _ in runs) ChargeIntrinsicWork();
            WhiteSpaceMode whiteSpace = Get(owner, StyleProperties.WhiteSpace);
            FontWeight parentWeight = Get(owner, StyleProperties.FontWeight);
            double parentFontSize = Get(owner, StyleProperties.FontSize);
            TextSpacing parentSpacing = owner.GetEffectiveTextSpacing(parentFontSize);
            bool mixed = runs.Any(run => run.FontFamily != Get(owner, StyleProperties.FontFamily) || run.FontSize != parentFontSize ||
                run.Weight != parentWeight || run.Spacing != parentSpacing);
            if (whiteSpace == WhiteSpaceMode.NoWrap && mixed)
            {
                var measure = measurement.MeasureInlineMaxContent ?? throw Error(owner, "width", "Mixed NoWrap intrinsic measurement requires a text provider.");
                double width = measure(runs, Get(owner, StyleProperties.FontFamily), parentFontSize, parentWeight, parentSpacing);
                return (width, width);
            }
            if (whiteSpace is WhiteSpaceMode.Pre or WhiteSpaceMode.PreWrap ||
                whiteSpace == WhiteSpaceMode.Normal && (mixed || runs.Any(run => run.OverflowWrap == OverflowWrapMode.Anywhere)))
            {
                var measure = measurement.MeasureInlineIntrinsic ?? throw Error(owner, "width", "Shaped inline intrinsic measurement requires a text provider.");
                var widths = measure(runs, Get(owner, StyleProperties.FontFamily), parentFontSize, whiteSpace, parentWeight, parentSpacing);
                return (widths.MinContentWidth, widths.MaxContentWidth);
            }
            var measureText = measurement.MeasureText ?? throw Error(owner, "width", "Intrinsic text measurement requires a text provider.");
            var segments = new List<string>(); var current = new System.Text.StringBuilder(); int length = 0;
            foreach (var run in runs)
            {
                if (run.ForcedBreak) { segments.Add(current.ToString()); current.Clear(); }
                else { length += run.Text.Length; if (length > 4096) throw Error(owner, "width", "Inline paragraph exceeds the proof's source length limit."); current.Append(run.Text); }
            }
            if (current.Length != 0 || segments.Count == 0) segments.Add(current.ToString());
            double min = 0, max = 0;
            foreach (string segment in segments)
            {
                ChargeIntrinsicWork();
                var metrics = measureText(segment, Get(owner, StyleProperties.FontFamily), parentFontSize, true, parentWeight,
                    spacing: parentSpacing);
                min = Math.Max(min, whiteSpace == WhiteSpaceMode.NoWrap ? metrics.MaxContentWidth : metrics.MinContentWidth);
                max = Math.Max(max, metrics.MaxContentWidth);
            }
            if (whiteSpace == WhiteSpaceMode.NoWrap) min = max;
            return (min, max);
        }

        private double BuildMixedFlow(Node node, IReadOnlyList<MixedFlowPart> parts, double? fixedHeight,
            double? containingHeight, double? childHeightBasis, bool boundary, bool preserveEmptyMargins, UiElement? heightOwner,
            bool deferEmptyCollapse, out bool collapseEmptyFlowAfterIntrinsic)
        {
            collapseEmptyFlowAfterIntrinsic = false;
            UiElement owner = node.Element;
            bool collapseTop = !boundary && node.Padding.Top + node.Border.Top == 0;
            bool collapseBottom = !boundary && !fixedHeight.HasValue && node.Padding.Bottom + node.Border.Bottom == 0 &&
                (ContentLength(owner, LayoutProperties.MinHeight, containingHeight, node.Padding.Vertical + node.Border.Vertical, 0) ?? 0) == 0;
            double cursor = 0, pending = 0;
            bool atStart = true;
            var empty = new List<Node>();
            void BuildInline(IReadOnlyList<UiNode> inline)
            {
                var source = CollectInline(owner, inline);
                double fontSize = Get(owner, StyleProperties.FontSize);
                var prepared = (measurement.PrepareInline ?? throw Error(owner, "display", "Mixed normal flow requires a text provider."))(
                    source.Runs, Get(owner, StyleProperties.FontFamily), fontSize, node.Width,
                    Get(owner, StyleProperties.TextAlign), Get(owner, StyleProperties.WhiteSpace), Get(owner, StyleProperties.FontWeight),
                    owner.GetEffectiveTextSpacing(fontSize));
                if (prepared.Text.Width != node.Width) throw new InvalidOperationException("Inline preparation returned the wrong width.");
                var paragraph = new PreparedInlineParagraph(prepared, source.Owners);
                double group = Math.Max(pending, 0);
                double y = atStart && collapseTop ? 0 : Finite(cursor + group);
                bool through = prepared.Text.Lines.Count == 0;
                node.Flow.Add(new(null, paragraph, 0, y, node.Width, prepared.Text.Height, through));
                if (through) pending = group;
                else
                {
                    foreach (var carried in empty) carried.Y = y;
                    cursor = Finite(y + prepared.Text.Height); pending = 0; atStart = false; empty.Clear();
                }
            }
            foreach (var part in parts)
            {
                if (part.Inline is { } inline) { BuildInline(inline); continue; }
                UiElement item = part.Block!;
                LayoutDisplay display = item.StoredDisplay;
                if (display == LayoutDisplay.Inline && item is Control)
                    throw Error(item, "display", "This control is forced to inline display in block flow. Remove that override or place the control in a flex layout.");
                var next = BuildOwnedHeightChild(owner, item, node.Width, childHeightBasis, fixedHeight, heightOwner); next.X = next.Margin.Left;
                double group = Math.Max(pending, next.TopMargin);
                if (atStart && collapseTop)
                {
                    node.TopMargin = Math.Max(node.TopMargin, group);
                    next.Y = 0;
                }
                else next.Y = Finite(cursor + group);
                foreach (var carried in empty) carried.Y = next.Y;
                node.Children.Add(next);
                node.Flow.Add(new(next, null, next.X, next.Y, next.BorderWidth, next.BorderHeight, next.Through));
                if (next.Through)
                {
                    pending = Math.Max(group, next.BottomMargin); empty.Add(next);
                    if (atStart && collapseTop) node.TopMargin = Math.Max(node.TopMargin, pending);
                }
                else { cursor = Finite(next.Y + next.BorderHeight); pending = next.BottomMargin; atStart = false; empty.Clear(); }
            }
            if (collapseBottom) node.BottomMargin = Math.Max(node.BottomMargin, pending); else cursor = Finite(cursor + pending);
            foreach (var carried in empty) carried.Y = cursor;
            double usedMin = ContentLength(owner, LayoutProperties.MinHeight, containingHeight, node.Padding.Vertical + node.Border.Vertical, 0) ?? 0;
            node.Through = !boundary && node.Padding.Vertical + node.Border.Vertical == 0 && usedMin == 0 &&
                (!fixedHeight.HasValue || fixedHeight == 0) && node.Flow.All(entry => entry.Through);
            if (node.Through && deferEmptyCollapse)
            {
                collapseEmptyFlowAfterIntrinsic = true;
                return cursor;
            }
            if (node.Through && !preserveEmptyMargins)
            {
                node.TopMargin = node.BottomMargin = Math.Max(node.TopMargin, node.BottomMargin);
                return 0;
            }
            return cursor;
        }
        private double? Resolve(UiElement element, StyleProperty<LayoutLength> property, double? basis, double? automatic = null,
            (double Min, double Max)? intrinsic = null, bool hasOwnedHeightAssignment = false)
        {
            Func<UiElement, (double Min, double Max)> measure = intrinsic.HasValue
                ? _ => intrinsic.Value
                : Intrinsic;
            return BlockLayout.ResolveContentLength(_root!, element, property, basis, 0, automatic,
                measure, floor: false, hasOwnedHeightAssignment: hasOwnedHeightAssignment);
        }
        private double IntrinsicContentWidth(UiElement element, double natural,
            (double Min, double Max) intrinsic, double horizontalEdges) =>
            BlockLayout.ResolveContentLength(_root!, element, LayoutProperties.Width, null,
                horizontalEdges, natural, _ => intrinsic) ?? natural;

        private (double Min, double Max) IntrinsicBlockOuterWidthContributions(UiElement element,
            (double Min, double Max) intrinsic, Edges edges, Edges margins)
        {
            double? ratioWidth = ResolveIndependentAspectWidth(element, edges);
            if (ratioWidth is double derivedWidth)
            {
                double outer = OuterWidth(derivedWidth);
                return (outer, outer);
            }

            return (OuterWidth(IntrinsicContentWidth(element, intrinsic.Min, intrinsic, edges.Horizontal)),
                OuterWidth(IntrinsicContentWidth(element, intrinsic.Max, intrinsic, edges.Horizontal)));

            double OuterWidth(double content)
            {
                double constrained = Clamp(element, true, content, null, edges.Horizontal);
                return Finite(constrained + edges.Horizontal + margins.Horizontal);
            }
        }

        private (double Min, double Max) MeasureBlockIntrinsicContribution(UiElement child)
        {
            LayoutLength childWidth = Get(child, LayoutProperties.Width);
            (double Min, double Max) intrinsic = IsDefiniteNumericLength(childWidth)
                ? (0, 0)
                : Intrinsic(child);
            Edges edges = Padding(child) + Border(child);
            Edges margins = Margin(child);
            return IntrinsicBlockOuterWidthContributions(child, intrinsic, edges, margins);
        }

        private double? ResolveIndependentAspectWidth(UiElement element, Edges edges) =>
            BlockLayout.ResolveIndependentAspectWidth(element, edges,
                (property, basis, itemEdges, automatic, floor) =>
                    ContentLength(element, property, basis, itemEdges, automatic, floor));
        private double? ContentLength(UiElement element, StyleProperty<LayoutLength> property, double? basis, double edges,
            double? automatic = null, bool floor = true, bool hasOwnedHeightAssignment = false) =>
            ResolveContentLength(_root!, element, property, basis, edges, automatic, Intrinsic, floor,
                hasOwnedHeightAssignment);
        private double Clamp(UiElement element, bool horizontal, double content, double? basis, double edges,
            double autoMinimum = 0, bool hasOwnedHeightAssignment = false)
        {
            bool useOwnedHeightAssignment = !horizontal && hasOwnedHeightAssignment;
            double min = ContentLength(element, horizontal ? LayoutProperties.MinWidth : LayoutProperties.MinHeight, basis, edges,
                autoMinimum, hasOwnedHeightAssignment: useOwnedHeightAssignment) ?? autoMinimum;
            double max = ContentLength(element, horizontal ? LayoutProperties.MaxWidth : LayoutProperties.MaxHeight, basis, edges) ?? double.PositiveInfinity;
            return BlockLayout.ClampContentSize(content, min, max);
        }
        internal (double ContentWidth, double OuterWidth) ResolveCappedContentWidth(UiElement child, double availableOuterWidth)
        {
            Edges edges = Padding(child) + Border(child);
            Edges margin = Margin(child);
            double automaticContentWidth = Math.Max(0, availableOuterWidth - edges.Horizontal - margin.Horizontal);
            double requestedContentWidth = ContentLength(child, LayoutProperties.Width, availableOuterWidth,
                edges.Horizontal, automatic: automaticContentWidth) ?? automaticContentWidth;
            double requestedOuterWidth = requestedContentWidth + edges.Horizontal + margin.Horizontal;
            double cappedOuterWidth = Math.Min(requestedOuterWidth, availableOuterWidth);
            double cappedContentWidth = Math.Max(0, cappedOuterWidth - edges.Horizontal - margin.Horizontal);
            double contentWidth = Clamp(child, true, cappedContentWidth, availableOuterWidth, edges.Horizontal);
            return (contentWidth, contentWidth + edges.Horizontal + margin.Horizontal);
        }
        internal OwnedChildCandidate BuildOwnedChild(UiElement child, double availableWidth,
            double? containingHeight, double assignedContentWidth, double assignedContentHeight,
            UiElement? observedViewport)
        {
            Node candidate = Build(child, availableWidth, containingHeight,
                assignedContentWidth, assignedContentHeight, boundary: true);
            bool hasOverflow = observedViewport is not null &&
                _scrollStates.TryGetValue(observedViewport, out var scroll) &&
                scroll.ModeY == OverflowMode.Auto && scroll.ExtentY > scroll.Height;
            return new OwnedChildCandidate(candidate, hasOverflow);
        }
        internal OwnedChildCandidate BuildNaturalHeightOwnedChild(UiElement child, double availableWidth,
            double? containingHeight, double assignedContentWidth)
        {
            Node candidate = Build(child, availableWidth, containingHeight, assignedContentWidth, boundary: true);
            return new OwnedChildCandidate(candidate, hasVerticalAutoOverflow: false);
        }
        private Node BuildOwnedHeightChild(UiElement parent, UiElement child, double availableWidth,
            double? containingHeight, double? parentContentHeight, UiElement? heightOwner,
            double? assignedWidth = null, double? assignedHeight = null, bool boundary = false,
            bool naturalHeightOnly = false, bool tableCell = false, bool definiteColumnAllocation = false,
            bool assignedHeightIsDefinite = true, bool needsFirstBaseline = false)
        {
            bool hasOwnedHeight = false;
            double ownedHeight = 0;
            if (heightOwner is not null && parentContentHeight is double availableContentHeight &&
                double.IsFinite(availableContentHeight) && availableContentHeight >= 0)
            {
                double? availableChildParentContentHeight = heightOwner.GetAllocatedChildParentContentHeight(
                    parent, child, availableContentHeight);
                if (availableChildParentContentHeight is double allocatedParentContentHeight &&
                    double.IsFinite(allocatedParentContentHeight) && allocatedParentContentHeight >= 0)
                {
                    Edges edges = Padding(child) + Border(child);
                    Edges margin = Margin(child);
                    double childVerticalEdges = edges.Vertical;
                    double childVerticalMargins = margin.Vertical;
                    if (double.IsFinite(childVerticalEdges) && childVerticalEdges >= 0 &&
                        double.IsFinite(childVerticalMargins))
                    {
                        ownedHeight = Math.Max(0, allocatedParentContentHeight - childVerticalEdges - childVerticalMargins);
                        hasOwnedHeight = true;
                    }
                }
            }
            return Build(child, availableWidth, containingHeight, assignedWidth,
                hasOwnedHeight ? ownedHeight : assignedHeight, boundary, naturalHeightOnly, tableCell,
                definiteColumnAllocation, hasOwnedHeight ? heightOwner : null, hasOwnedHeight,
                hasOwnedHeight || assignedHeightIsDefinite, needsFirstBaseline);
        }
        private Node Build(UiElement element, double availableWidth, double? containingHeight, double? assignedWidth = null,
            double? assignedHeight = null, bool boundary = false, bool naturalHeightOnly = false, bool tableCell = false,
            bool definiteColumnAllocation = false, UiElement? inheritedHeightOwner = null, bool hasOwnedHeightAssignment = false,
            bool assignedHeightIsDefinite = true, bool needsFirstBaseline = false)
        {
            ChargeLayoutWork();
            var display = element.StoredDisplay;
            if (element is ToolBar { IsOverflowEnabled: true } &&
                display is not (LayoutDisplay.None or LayoutDisplay.Flex))
            {
                throw Error(element, "overflow", "ToolBar overflow requires a horizontal, non-wrapping row.");
            }

            bool activeListItem = display == LayoutDisplay.ListItem && _listOrdinals.ContainsKey(element);
            if (display == LayoutDisplay.Inline && !boundary)
            {
                if (element is Control)
                    throw Error(element, "display", "This control is forced to inline display. Remove that override or place the control in a flex layout.");
                throw Error(element, "display", "Inline elements must belong to a text paragraph or participate as flex items.");
            }
            if (display is LayoutDisplay.Flex or LayoutDisplay.Grid or LayoutDisplay.Table && element is Control) throw Error(element, "display", "A control cannot be a layout container.");
            if ((display is LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or LayoutDisplay.TableRow or LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn) && !tableCell)
                throw Error(element, "display", "Table row, group and column displays are supported only in their matching table structure.");
            if (display == LayoutDisplay.TableCell && !tableCell)
                throw Error(element, "display", "Table-cell display is supported only as a participating table cell.");
            if (tableCell && display != LayoutDisplay.TableCell)
                throw Error(element, "display", "A table cell requires table-cell display.");
            var node = new Node(element, Margin(element), Padding(element), Border(element)); var edges = node.Padding + node.Border;
            double? requestedWidth = tableCell && assignedWidth.HasValue
                ? null
                : ContentLength(element, LayoutProperties.Width, availableWidth, edges.Horizontal);
            double? requestedHeight = naturalHeightOnly || IsAutoIndefiniteHeight(element, tableCell, containingHeight)
                ? null
                : ContentLength(element, LayoutProperties.Height, containingHeight, edges.Vertical);
            double? aspectRatio = Get(element, LayoutProperties.AspectRatio);
            double? fixedHeight = assignedHeight ?? requestedHeight;
            if (fixedHeight.HasValue)
                fixedHeight = Clamp(element, false, fixedHeight.Value, containingHeight, edges.Vertical,
                    hasOwnedHeightAssignment: hasOwnedHeightAssignment);
            double? ratioWidth = null;
            if (!assignedWidth.HasValue && !requestedWidth.HasValue && fixedHeight.HasValue && aspectRatio.HasValue)
                ratioWidth = WidthFromAspectRatio(fixedHeight.Value, aspectRatio.Value, element, edges);
            node.Width = ResolveContentWidth(_root!, element, availableWidth, edges, node.Margin,
                assignedWidth, requestedWidth ?? ratioWidth, Intrinsic);
            if (!boundary)
                node.Margin = ResolveBlockAutoMargins(element, node.Margin, edges, availableWidth, node.Width);
            double? ratioHeight = null;
            if (!fixedHeight.HasValue && aspectRatio.HasValue)
            {
                ratioHeight = HeightFromAspectRatio(node.Width, aspectRatio.Value, element, edges);
                fixedHeight = naturalHeightOnly
                    ? ratioHeight
                    : Clamp(element, false, ratioHeight.Value, containingHeight, edges.Vertical,
                        hasOwnedHeightAssignment: hasOwnedHeightAssignment);
            }
            double? childHeightBasis = assignedHeight.HasValue && !assignedHeightIsDefinite
                ? null
                : fixedHeight;
            UiElement? activeHeightOwner = inheritedHeightOwner ?? element.GetLayoutChildHeightOwner(fixedHeight);
            double naturalHeight;
            bool collapseEmptyBlockAfterIntrinsic = false;
            element.ValidateAdmittedLayout();
            if (element.TryArrangeLayoutChildren(node.Width, fixedHeight,
                    new OwnedChildBuilder(this, node, containingHeight), out naturalHeight))
            {
                // The owner selected and appended its final child candidates.
            }
            else if (element is DataGrid dataGrid && completeDataGridLayout is not null)
                naturalHeight = dataGrid.NaturalLayoutHeight;
            else if (element is Control control)
            {
                control.EnsureSupportedWhiteSpace();
                control.ValidateLayoutContent();
                // Controls own measurement; explicitly sized unsupported controls need no intrinsic path.
                ContentMeasurement? baselineMeasurement = needsFirstBaseline && control.SupportsFirstTextBaseline
                    ? Measure(control, node.Width, needsFirstBaseline: true)
                    : null;
                if (fixedHeight.HasValue) naturalHeight = fixedHeight.Value;
                else
                {
                    ContentMeasurement measured = baselineMeasurement ?? Measure(control, node.Width);
                    naturalHeight = measured.Height;
                    node.Text = measured.PreparedText;
                }
                node.Text ??= baselineMeasurement?.PreparedText;
                if (baselineMeasurement is { FirstBaseline: { } baseline })
                    node.MeasuredBaseline = baseline;
                node.Text ??= control.PrepareLayoutContent(measurement, node.Width, fixedHeight);
            }
            else if (Get(element, LayoutProperties.OverflowY) == OverflowMode.Auto || Get(element, LayoutProperties.OverflowX) == OverflowMode.Auto)
            {
                bool allocatedColumnViewport = IsAutoHeightVerticalOverflow(element);
                if (allocatedColumnViewport)
                {
                    if (!definiteColumnAllocation || !fixedHeight.HasValue)
                        throw Error(element, "height", "An auto-height vertical overflow pane requires a final allocation from a definite nowrap flex column.");
                }
                bool flexRow = element.StoredDisplay == LayoutDisplay.Flex;
                if (flexRow)
                {
                    if (Get(element, LayoutProperties.OverflowX) != OverflowMode.Auto || Get(element, LayoutProperties.OverflowY) != OverflowMode.Auto)
                        throw Error(element, "overflow-y", "A scrolling flex row requires both horizontal and vertical overflow auto.");
                    naturalHeight = Flex(node, fixedHeight, containingHeight, activeHeightOwner, naturalHeightOnly,
                        childHeightBasis);
                    double extentX = node.Children.Aggregate(0d, (extent, child) => Math.Max(extent, MaxRightPositioned(child)));
                    double extentY = node.Children.Aggregate(0d, (extent, child) => Math.Max(extent, MaxBottomPositioned(child)));
                    var transformedExtent = node.Children.Aggregate((Right: 0d, Bottom: 0d), (extent, child) =>
                    {
                        var childExtent = GetTransformedOverflowExtent(child);
                        return (Math.Max(extent.Right, childExtent.Right), Math.Max(extent.Bottom, childExtent.Bottom));
                    });
                    extentX = Math.Max(extentX, transformedExtent.Right);
                    extentY = Math.Max(extentY, transformedExtent.Bottom);
                    double scrollHeight = fixedHeight ?? Clamp(element, false, naturalHeight, containingHeight, edges.Vertical);
                    _scrollNodes[element] = node;
                    _scrollStates[element] = (OverflowMode.Auto, extentX, node.Width, 0,
                        OverflowMode.Auto, extentY, scrollHeight, 0);
                }
                else
                {
                UiElement[] children = BlockChildren(element).ToArray();
                if (children.Length != 1 || element.InternalChildren.Any(child => child is UiText text && !Whitespace(text.Text)))
                    throw Error(element, "children", "A vertical overflow area requires exactly one element child and no UiText siblings.");
                if (!fixedHeight.HasValue) throw Error(element, "height", "A vertical overflow area requires a fixed logical height.");
                bool horizontal = Get(element, LayoutProperties.OverflowX) == OverflowMode.Auto;
                var content = Build(children[0], node.Width, fixedHeight.Value, boundary: true, naturalHeightOnly: true);
                content.X = content.Margin.Left; content.Y = content.Margin.Top;
                if (!horizontal && MaxRight(content) > node.Width + 0.001)
                    throw Error(children[0], "width", "Vertical overflow content must fit the viewport width.");
                node.Children.Add(content); node.ScrollContent = content; _scrollNodes[element] = node;
                double extentX = horizontal ? MaxRight(content) : 0;
                _scrollStates[element] = (horizontal ? OverflowMode.Auto : OverflowMode.Visible, extentX, node.Width, 0,
                    OverflowMode.Auto, content.OuterHeight, fixedHeight.Value, 0);
                naturalHeight = fixedHeight.Value;
                }
            }
            else if (display == LayoutDisplay.Flex) naturalHeight = Flex(node, fixedHeight, containingHeight, activeHeightOwner,
                naturalHeightOnly, childHeightBasis);
            else if (display == LayoutDisplay.Grid)
                naturalHeight = GridLayout.Calculate(_root!, node, fixedHeight, containingHeight,
                    naturalHeightOnly, this, chargeLayoutWork);
            else if (display == LayoutDisplay.Table)
                naturalHeight = TableLayout.Calculate(_root!, node, fixedHeight, this, chargeLayoutWork,
                    _pendingTableColumnGeometry);
            else if (display is LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or LayoutDisplay.TableRow)
                throw Error(element, "display", "Table row and group displays are supported only in their matching table structure.");
            else
            {
                NormalFlowKind normalFlow = ClassifyNormalFlow(element);
                if (normalFlow == NormalFlowKind.Mixed)
                    naturalHeight = BuildMixedFlow(node, BuildMixedFlowParts(element), fixedHeight, containingHeight,
                        childHeightBasis, boundary, activeListItem, activeHeightOwner,
                        element.HasCustomContentMeasurement, out collapseEmptyBlockAfterIntrinsic);
                else if (normalFlow == NormalFlowKind.Paragraph)
                {
                    var source = CollectInline(element);
                    double fontSize = Get(element, StyleProperties.FontSize);
                    var prepared = (measurement.PrepareInline ?? throw Error(element, "display", "Inline paragraph layout requires a text provider."))(
                        source.Runs, Get(element, StyleProperties.FontFamily), fontSize, node.Width,
                        Get(element, StyleProperties.TextAlign), Get(element, StyleProperties.WhiteSpace), Get(element, StyleProperties.FontWeight),
                        element.GetEffectiveTextSpacing(fontSize));
                    if (prepared.Text.Width != node.Width) throw new InvalidOperationException("Inline preparation returned the wrong width.");
                    node.Inline = new(prepared, source.Owners);
                    naturalHeight = prepared.Text.Height;
                }
                else
                    naturalHeight = BuildBlockChildren(node, containingHeight, childHeightBasis, fixedHeight, boundary, activeListItem,
                        activeHeightOwner, out collapseEmptyBlockAfterIntrinsic);
            }
            if (activeListItem && _listOrdinals.TryGetValue(element, out int ordinal))
            {
                ListStyleType markerType = Get(element, LayoutProperties.ListStyleType);
                BaselineSearch firstLine = FindFirstBaseline(node, false);
                TextContentMetrics? fallbackMetrics = null;
                PreparedTextLayout? fallbackLine = null;
                if (markerType != ListStyleType.None)
                {
                    string marker = markerType == ListStyleType.Decimal ? $"{ordinal}." : "•";
                    double fontSize = Get(element, StyleProperties.FontSize);
                    FontWeight fontWeight = Get(element, StyleProperties.FontWeight);
                    TextSpacing spacing = element.GetEffectiveTextSpacing(fontSize);
                    var measure = measurement.MeasureText ?? throw Error(element, "font-size", "List markers require a text provider.");
                    var metrics = measure(marker, Get(element, StyleProperties.FontFamily), fontSize, false, fontWeight, spacing: spacing);
                    var prepare = measurement.PrepareText ?? throw Error(element, "font-size", "List markers require a text provider.");
                    node.Marker = prepare(marker, Get(element, StyleProperties.FontFamily), fontSize, metrics.MaxContentWidth, fontWeight, spacing);
                    fallbackMetrics = metrics;
                    fallbackLine = node.Marker;
                }
                else if (!firstLine.Found)
                {
                    double fontSize = Get(element, StyleProperties.FontSize);
                    string? fontFamily = Get(element, StyleProperties.FontFamily);
                    FontWeight fontWeight = Get(element, StyleProperties.FontWeight);
                    TextSpacing spacing = element.GetEffectiveTextSpacing(fontSize);
                    var measure = measurement.MeasureText ?? throw Error(element, "font-size", "Active list items require a text provider for their natural line.");
                    fallbackMetrics = measure("M", fontFamily, fontSize, false, fontWeight, spacing: spacing);
                    var prepare = measurement.PrepareText ?? throw Error(element, "font-size", "Active list items require a text provider for their natural line.");
                    fallbackLine = prepare("M", fontFamily, fontSize, fallbackMetrics.Value.MaxContentWidth, fontWeight, spacing);
                }
                if (firstLine.Found)
                {
                    node.MarkerBaseline = firstLine.Value;
                }
                else
                {
                    double baseline = fallbackLine is { Lines.Count: > 0 } line ? line.Lines[0].Baseline : Get(element, StyleProperties.FontSize);
                    node.ActiveItemFallbackBaseline = baseline;
                    node.HasActiveItemFallbackLine = true;
                    if (node.Marker is not null) node.MarkerBaseline = baseline;
                    if (fallbackLine is not null && fallbackMetrics is { } metrics)
                        naturalHeight = Math.Max(naturalHeight, Math.Max(fallbackLine.Height, metrics.LineHeight));
                    node.Through = false;
                }
            }
            if (element is not Control && element.HasCustomContentMeasurement)
            {
                var input = new CustomControlMeasureInput(CustomContentMeasurementRequest.Height, node.Width,
                    element.CaptureExtensionStyles(),
                    () => new CustomContentMeasurement(node.Width, node.Width, naturalHeight));
                naturalHeight = element.MeasureExtensionContent(input).Height;
            }
            node.Height = naturalHeightOnly ? ratioHeight ?? naturalHeight : Clamp(element, false, fixedHeight ?? naturalHeight,
                containingHeight, edges.Vertical, hasOwnedHeightAssignment: hasOwnedHeightAssignment);
            if (node.MeasuredBaseline is { } measuredBaseline)
                node.FirstBaseline = edges.Top + measuredBaseline.Resolve(node.Width, node.Height);
            else if (needsFirstBaseline && element is not Control)
            {
                BaselineSearch firstLine = FindFirstBaseline(node);
                node.FirstBaseline = firstLine.Found ? edges.Top + firstLine.Value : node.BorderHeight;
            }
            if (collapseEmptyBlockAfterIntrinsic)
            {
                node.Through = node.Height == 0;
                if (node.Through && !activeListItem)
                    node.TopMargin = node.BottomMargin = Math.Max(node.TopMargin, node.BottomMargin);
            }
            bool collapsibleEmptyContent = (element is Control emptyControl && emptyControl.HasCollapsibleEmptyContent) ||
                (node.Inline is { } inlineParagraph && inlineParagraph.Text.Text.Lines.Count == 0);
            if (!boundary && !activeListItem && collapsibleEmptyContent &&
                edges.Vertical == 0 && node.Height == 0 && (Get(element, LayoutProperties.Height).IsAuto || requestedHeight == 0) &&
                (ContentLength(element, LayoutProperties.MinHeight, containingHeight, edges.Vertical, 0) ?? 0) == 0)
            {
                node.Through = true;
                node.TopMargin = node.BottomMargin = Math.Max(node.TopMargin, node.BottomMargin);
            }
            if (Get(element, LayoutProperties.Position) == PositionMode.Relative)
            {
                LayoutInset left = Get(element, LayoutProperties.Left), right = Get(element, LayoutProperties.Right);
                LayoutInset top = Get(element, LayoutProperties.Top), bottom = Get(element, LayoutProperties.Bottom);
                node.RelativeX = left.IsAuto ? right.IsAuto ? 0 : -ResolveInset(right, availableWidth, element, "right") : ResolveInset(left, availableWidth, element, "left");
                node.RelativeY = top.IsAuto ? bottom.IsAuto ? 0 : -ResolveInset(bottom, containingHeight, element, "bottom") : ResolveInset(top, containingHeight, element, "top");
            }
            Finite(node.BorderWidth); Finite(node.BorderHeight); return node;
        }

        private double BuildBlockChildren(Node node, double? containingHeight, double? childHeightBasis,
            double? fixedHeight,
            bool boundary, bool activeListItem, UiElement? activeHeightOwner,
            out bool collapseEmptyBlockAfterIntrinsic)
        {
            UiElement element = node.Element;
            Edges edges = node.Padding + node.Border;
            bool collapseTop = !boundary && edges.Top == 0;
            bool collapseBottom = !boundary && !fixedHeight.HasValue && edges.Bottom == 0 &&
                (ContentLength(element, LayoutProperties.MinHeight, containingHeight, edges.Vertical, 0) ?? 0) == 0;
            double cursor = 0, pending = 0;
            bool atStart = true;
            var empty = new List<Node>();
            foreach (UiElement child in BlockChildren(element))
            {
                Node next = BuildOwnedHeightChild(element, child, node.Width, childHeightBasis, fixedHeight,
                    activeHeightOwner);
                next.X = next.Margin.Left;
                double group = Math.Max(pending, next.TopMargin);
                if (atStart && collapseTop)
                {
                    node.TopMargin = Math.Max(node.TopMargin, group);
                    next.Y = 0;
                }
                else
                {
                    next.Y = Finite(cursor + group);
                }

                foreach (Node carried in empty) carried.Y = next.Y;
                node.Children.Add(next);
                if (next.Through)
                {
                    pending = Math.Max(group, next.BottomMargin);
                    empty.Add(next);
                    if (atStart && collapseTop) node.TopMargin = Math.Max(node.TopMargin, pending);
                }
                else
                {
                    cursor = Finite(next.Y + next.BorderHeight);
                    pending = next.BottomMargin;
                    atStart = false;
                    empty.Clear();
                }
            }

            if (collapseBottom) node.BottomMargin = Math.Max(node.BottomMargin, pending);
            else cursor = Finite(cursor + pending);
            foreach (Node carried in empty) carried.Y = cursor;

            double usedMin = ContentLength(element, LayoutProperties.MinHeight, containingHeight, edges.Vertical, 0) ?? 0;
            collapseEmptyBlockAfterIntrinsic = !boundary && edges.Vertical == 0 && usedMin == 0 &&
                (!fixedHeight.HasValue || fixedHeight == 0) && node.Children.All(child => child.Through);
            return collapseEmptyBlockAfterIntrinsic ? 0 : cursor;
        }

        private void CompleteAllocatedGridsAndQueueAbsoluteChildren(Node node, Node containingBlock)
        {
            if (node.Element is DataGrid grid && completeDataGridLayout is not null)
            {
                bool rowsChanged = completeDataGridLayout(grid, node.Height);
                _completedDataGridLayoutChanged |= rowsChanged;
                _ = BuildBlockChildren(node, node.Height, node.Height, node.Height,
                    true, false, null, out _);
            }

            bool establishesContainingBlock = EstablishesContainingBlock(node.Element);
            Node candidate = establishesContainingBlock ? node : containingBlock;
            foreach (UiElement child in node.Element.InternalChildren.OfType<UiElement>())
                if (child.StoredDisplay != LayoutDisplay.None && Get(child, LayoutProperties.Position) == PositionMode.Absolute)
                    _absoluteRequests.Add((child, candidate));
            if (node.Flow.Count != 0)
            {
                foreach (Node child in node.Flow.Where(entry => entry.Child is not null).Select(entry => entry.Child!))
                    CompleteAllocatedGridsAndQueueAbsoluteChildren(child, candidate);
            }
            else
                foreach (Node child in node.Children)
                    CompleteAllocatedGridsAndQueueAbsoluteChildren(child, candidate);
        }

        private Node BuildAbsolute(UiElement element, Node containingBlock)
        {
            bool rootViewport = ReferenceEquals(containingBlock.Element, _root);
            double cbWidth = rootViewport ? _viewport.Width : Finite(containingBlock.Width + containingBlock.Padding.Horizontal);
            double cbHeight = rootViewport ? _viewport.Height : Finite(containingBlock.Height + containingBlock.Padding.Vertical);
            LayoutDisplay display = element.StoredDisplay;
            bool ordinaryBlock = element is not Control && display == LayoutDisplay.Block;
            LayoutLength width = Get(element, LayoutProperties.Width);
            foreach (var property in new[] { LayoutProperties.MinWidth, LayoutProperties.MinHeight, LayoutProperties.MaxWidth, LayoutProperties.MaxHeight })
            {
                var value = Get(element, property);
                if (value.Kind is LayoutLengthKind.MinContent or LayoutLengthKind.MaxContent)
                    throw Error(element, property.Name, "Intrinsic absolute sizing constraints are unsupported.");
            }
            LayoutLength height = Get(element, LayoutProperties.Height);
            if (!height.IsAuto && height.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated))
                throw Error(element, "height", "An absolute block requires auto or a numeric height.");
            LayoutInset left = Get(element, LayoutProperties.Left), right = Get(element, LayoutProperties.Right);
            LayoutInset top = Get(element, LayoutProperties.Top), bottom = Get(element, LayoutProperties.Bottom);
            bool horizontalPair = !left.IsAuto && !right.IsAuto;
            bool verticalPair = !top.IsAuto && !bottom.IsAuto;
            if (horizontalPair)
            {
                if (!ordinaryBlock || !width.IsAuto)
                    throw Error(element, "left", "Paired horizontal insets require auto width on an ordinary block element.");
            }
            else
            {
                if (left.IsAuto == right.IsAuto)
                    throw Error(element, "left", "An absolute block requires exactly one non-auto horizontal inset.");
                if (width.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated))
                    throw Error(element, "width", "An absolute block requires an explicit numeric width.");
            }
            if (verticalPair)
            {
                if (!ordinaryBlock || !height.IsAuto)
                    throw Error(element, "top", "Paired vertical insets require auto height on an ordinary block element.");
            }
            else if (top.IsAuto == bottom.IsAuto)
                throw Error(element, "top", "An absolute block requires exactly one non-auto vertical inset.");

            double? assignedWidth = null, assignedHeight = null;
            if (horizontalPair || verticalPair)
            {
                Edges edges = Padding(element) + Border(element);
                Edges margins = Margin(element);
                if (horizontalPair)
                {
                    double leading = ResolveInset(left, cbWidth, element, "left");
                    double trailing = ResolveInset(right, cbWidth, element, "right");
                    assignedWidth = Math.Max(0, Finite(cbWidth - leading - trailing - margins.Horizontal - edges.Horizontal));
                }
                if (verticalPair)
                {
                    double leading = ResolveInset(top, cbHeight, element, "top");
                    double trailing = ResolveInset(bottom, cbHeight, element, "bottom");
                    assignedHeight = Math.Max(0, Finite(cbHeight - leading - trailing - margins.Vertical - edges.Vertical));
                }
            }
            Node result = Build(element, cbWidth, cbHeight, assignedWidth, assignedHeight, boundary: true);
            double leftValue = ResolveInset(left.IsAuto ? right : left, cbWidth, element, left.IsAuto ? "right" : "left");
            double topValue = ResolveInset(top.IsAuto ? bottom : top, cbHeight, element, top.IsAuto ? "bottom" : "top");
            double paddingOriginX = rootViewport ? 0 : containingBlock.Border.Left;
            double paddingOriginY = rootViewport ? 0 : containingBlock.Border.Top;
            double paddingRight = rootViewport ? cbWidth : containingBlock.Border.Left + containingBlock.Padding.Left + containingBlock.Width + containingBlock.Padding.Right;
            double paddingBottom = rootViewport ? cbHeight : containingBlock.Border.Top + containingBlock.Padding.Top + containingBlock.Height + containingBlock.Padding.Bottom;
            result.X = left.IsAuto
                ? Finite(paddingRight - leftValue - result.BorderWidth - result.Margin.Right)
                : Finite(paddingOriginX + leftValue + result.Margin.Left);
            result.Y = top.IsAuto
                ? Finite(paddingBottom - topValue - result.BorderHeight - result.Margin.Bottom)
                : Finite(paddingOriginY + topValue + result.Margin.Top);
            return result;
        }

        private double ResolveInset(LayoutInset inset, double? basis, UiElement element, string property) => inset.Kind switch
        {
            LayoutInsetKind.Pixels => inset.Value,
            LayoutInsetKind.Percentage => basis.HasValue ? Finite(basis.Value * (inset.Value / 100)) : throw Error(element, property, "A percentage inset needs a definite containing size."),
            LayoutInsetKind.Em => Finite(inset.Value * Get(element, StyleProperties.FontSize)),
            LayoutInsetKind.Rem => Finite(inset.Value * _rootFontSize),
            _ => 0
        };

        private static BaselineSearch FindFirstBaseline(Node node, bool includeOwnMarker = true)
        {
            if (includeOwnMarker)
            {
                if (node.HasActiveItemFallbackLine) return BaselineSearch.At(node.ActiveItemFallbackBaseline);
                if (node.Marker is { Lines.Count: > 0 }) return BaselineSearch.At(node.MarkerBaseline);
            }
            bool opaque = node.Element is Control || node.Element.StoredDisplay is LayoutDisplay.Flex or LayoutDisplay.Grid or LayoutDisplay.Table or LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or LayoutDisplay.TableRow or LayoutDisplay.TableCell or LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn ||
                Get(node.Element, LayoutProperties.OverflowY) == OverflowMode.Auto || Get(node.Element, LayoutProperties.OverflowX) == OverflowMode.Auto;
            if (opaque)
            {
                bool empty = node.Height == 0 && node.BorderHeight == 0 && (node.Text?.Lines.Count ?? 0) == 0 &&
                    node.Children.All(child => child.Through) && node.Flow.All(entry => entry.Through);
                return empty ? BaselineSearch.Skip : BaselineSearch.Boundary;
            }
            if (node.Inline is { Text.Text.Lines.Count: > 0 } paragraph) return BaselineSearch.At(paragraph.Text.Text.Lines[0].Baseline);
            if (node.Flow.Count != 0)
            {
                foreach (FlowEntry entry in node.Flow.OrderBy(entry => entry.Y))
                {
                    if (entry.Inline is { Text.Text.Lines.Count: > 0 } inline) return BaselineSearch.At(entry.Y + inline.Text.Text.Lines[0].Baseline);
                    if (entry.Child is { } child)
                    {
                        BaselineSearch childResult = FindFirstBaseline(child);
                        if (childResult.Found) return BaselineSearch.At(entry.Y + child.Border.Top + child.Padding.Top + childResult.Value);
                        if (childResult.Stop) return BaselineSearch.Boundary;
                    }
                }
            }
            else foreach (Node child in node.Children.OrderBy(child => child.Y))
            {
                BaselineSearch childResult = FindFirstBaseline(child);
                if (childResult.Found) return BaselineSearch.At(child.Y + child.Border.Top + child.Padding.Top + childResult.Value);
                if (childResult.Stop) return BaselineSearch.Boundary;
            }
            if (node.Through) return BaselineSearch.Skip;
            return node.BorderHeight > 0 || node.Height > 0 ? BaselineSearch.Boundary : BaselineSearch.Skip;
        }

        private static double Baseline(Node node)
        {
            if (node.FirstBaseline.HasValue) return node.FirstBaseline.Value;
            BaselineSearch firstLine = FindFirstBaseline(node);
            return firstLine.Found
                ? node.Padding.Top + node.Border.Top + firstLine.Value
                : node.BorderHeight;
        }

        private static (double Above, double Below, bool HasItems) BaselineLine(List<FlexItem> items, UiElement parent)
        {
            double above = 0, below = 0;
            bool hasItems = false;
            foreach (FlexItem item in items)
            {
                if (Alignment(item.Element, parent) != FlexAlignItems.Baseline ||
                    HasAutoMargin(item.Element, horizontal: false))
                    continue;

                double baseline = Baseline(item.Node!);
                above = Math.Max(above, item.Margin.Top + baseline);
                below = Math.Max(below, item.Margin.Bottom + item.Node!.BorderHeight - baseline);
                hasItems = true;
            }
            return (above, below, hasItems);
        }

        private double Flex(Node container, double? fixedHeight, double? containingHeight, UiElement? heightOwner,
            bool naturalHeightOnly, double? childHeightBasis)
        {
            UiElement element = container.Element; var direction = Get(element, LayoutProperties.Direction);
            bool row = direction is FlexDirection.Row or FlexDirection.RowReverse;
            bool reverse = direction is FlexDirection.RowReverse or FlexDirection.ColumnReverse;
            bool wrap = Get(element, LayoutProperties.Wrap) == FlexWrap.Wrap;
            ToolBar? overflowToolbar = element is ToolBar toolbar && toolbar.IsOverflowEnabled ? toolbar : null;
            if (overflowToolbar is not null && (direction != FlexDirection.Row || wrap))
                throw Error(element, "overflow", "ToolBar overflow requires a horizontal, non-wrapping row.");
            if (overflowToolbar is not null && !overflowToolbar.HasOnlyButtonChildren)
                throw Error(element, "overflow", "ToolBar overflow requires direct Button children.");
            if (overflowToolbar is not null)
            {
                foreach (UiElement child in overflowToolbar.InternalChildren)
                {
                    if (Get(child, LayoutProperties.Display) == LayoutDisplay.None) continue;
                    if (Get(child, LayoutProperties.Position) != PositionMode.Static ||
                        Get(child, LayoutProperties.Order) != 0)
                        throw Error(child, "overflow",
                            "ToolBar overflow requires visible Buttons in source order and normal flow.");
                }
            }
            bool definiteColumnAllocation = direction == FlexDirection.Column && fixedHeight.HasValue && !wrap;
            var wrappedRowMinimum = Get(element, LayoutProperties.MinHeight);
            if (wrap && (!fixedHeight.HasValue && !row || row && !fixedHeight.HasValue &&
                (Get(element, LayoutProperties.Height).Kind != LayoutLengthKind.Auto ||
                 !(wrappedRowMinimum.IsAuto ||
                   wrappedRowMinimum.Kind is (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem) && wrappedRowMinimum.Value >= 0) ||
                 !HasSupportedWrappedRowMaximum(element))))
                throw Error(element, "flex-wrap", row
                    ? "A row without a definite height requires auto height, an auto or nonnegative pixel or font-relative minimum height, and no maximum height or a nonnegative pixel or font-relative maximum."
                    : "A wrapped column requires a definite content height.");
            bool contentHeightColumn = !row && !fixedHeight.HasValue;
            double main = row ? container.Width : fixedHeight ?? 0;
            double? cross = row ? fixedHeight : container.Width;
            var children = new List<UiElement>();
            bool requiresSort = false;
            int previousOrder = int.MinValue;
            // Validate every in-flow child before sizing any of them.
            foreach (UiElement child in BlockChildren(element))
            {
                children.Add(child);
                if (requiresSort) continue;
                int order = Get(child, LayoutProperties.Order);
                requiresSort = order < previousOrder;
                previousOrder = order;
            }
            IEnumerable<UiElement> orderedChildren = requiresSort
                ? children.OrderBy(static child => Get(child, LayoutProperties.Order))
                : children;
            double mainGap = Get(element, row ? LayoutProperties.ColumnGap : LayoutProperties.RowGap);
            var items = new List<FlexItem>(children.Count);
            foreach (var child in orderedChildren)
            {
                var margin = Margin(child);
                var edges = Padding(child) + Border(child);
                var item = new FlexItem(child, margin, edges)
                { Grow = Get(child, LayoutProperties.FlexGrow), Shrink = Get(child, LayoutProperties.FlexShrink) };
                if (contentHeightColumn && IsAutoHeightVerticalOverflow(child))
                    throw Error(child, "height", "An auto-height vertical overflow pane requires a final allocation from a definite nowrap flex column.");
                double edge = row ? edges.Horizontal : edges.Vertical;
                var mainProperty = row ? LayoutProperties.Width : LayoutProperties.Height;
                var minProperty = row ? LayoutProperties.MinWidth : LayoutProperties.MinHeight;
                var maxProperty = row ? LayoutProperties.MaxWidth : LayoutProperties.MaxHeight;
                var basisValue = Get(child, LayoutProperties.FlexBasis); var mainValue = Get(child, mainProperty);
                var minimumValue = Get(child, minProperty);
                bool allocatedVerticalOverflowPane = definiteColumnAllocation && IsAutoHeightVerticalOverflow(child);
                double? wrappedColumnWidth = null;
                if (wrap && !row)
                {
                    var widthValue = Get(child, LayoutProperties.Width);
                    if (!widthValue.IsAuto && widthValue.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated or LayoutLengthKind.MinContent or LayoutLengthKind.MaxContent))
                        throw Error(child, "width", "A wrapped column item requires auto, min-content, max-content or an explicit numeric width.");
                    if (!basisValue.IsAuto && basisValue.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated))
                        throw Error(child, "flex-basis", "A wrapped column item requires flex-basis:auto or a definite numeric flex-basis.");
                    if (basisValue.IsAuto && !mainValue.IsAuto && mainValue.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated))
                        throw Error(child, "height", "A wrapped column item with flex-basis:auto requires auto height or a definite numeric height.");
                    wrappedColumnWidth = widthValue.IsAuto
                        ? FitContentColumnWidth(child, container.Width, edges, margin)
                        : ContentLength(child, LayoutProperties.Width, container.Width, edges.Horizontal);
                }
                bool gridFlexItem = child.StoredDisplay == LayoutDisplay.Grid;
                bool definiteGridMainSize = IsNumericFlexWidth(basisValue) || basisValue.IsAuto && IsNumericFlexWidth(mainValue);
                bool explicitGridMinimum = IsNumericFlexWidth(minimumValue);
                bool allocatedGridRowItem = gridFlexItem && row && !wrap &&
                    Get(child, LayoutProperties.Position) == PositionMode.Static && definiteGridMainSize && explicitGridMinimum;
                bool nestedFlex = child.StoredDisplay == LayoutDisplay.Flex;
                bool knownWidthColumnFlex = nestedFlex && !row && !wrap &&
                    direction is (FlexDirection.Column or FlexDirection.ColumnReverse) &&
                    Get(child, LayoutProperties.Position) == PositionMode.Static &&
                    (HasKnownColumnWidthShape(child, element) || IsFitContentColumn(child, element));
                bool naturalStaticColumnInColumn = knownWidthColumnFlex &&
                    Get(child, LayoutProperties.Direction) is (FlexDirection.Column or FlexDirection.ColumnReverse) &&
                    Get(child, LayoutProperties.Wrap) == FlexWrap.NoWrap &&
                    Get(child, LayoutProperties.Height).IsAuto &&
                    Get(child, LayoutProperties.FlexBasis).IsAuto &&
                    Get(child, LayoutProperties.FlexGrow) == 0 && Get(child, LayoutProperties.FlexShrink) == 0 &&
                    Get(child, LayoutProperties.OverflowX) != OverflowMode.Auto &&
                    Get(child, LayoutProperties.OverflowY) != OverflowMode.Auto;
                bool boundedRowInColumn = nestedFlex && !row &&
                    Get(child, LayoutProperties.Direction) is (FlexDirection.Row or FlexDirection.RowReverse) &&
                    Get(child, LayoutProperties.Wrap) == FlexWrap.NoWrap &&
                    Get(child, LayoutProperties.Width).IsAuto &&
                    Alignment(child, element) != FlexAlignItems.Stretch &&
                    TryMeasureBoundedNoWrapFlexRow(child, element, container.Width, out _);
                bool autoHeightWrappedRow = IsAutoHeightWrappedRow(child);
                bool autoHeightGrid = child.StoredDisplay == LayoutDisplay.Grid;
                var autoHeightColumnError = contentHeightColumn && (autoHeightWrappedRow || autoHeightGrid)
                    ? AutoHeightColumnContainerError(child, element)
                    : null;
                if (autoHeightColumnError is { Property: "width" } invalidColumnChild)
                    throw Error(child, invalidColumnChild.Property, invalidColumnChild.Message);
                bool naturalWrappedRowInColumn = contentHeightColumn && autoHeightWrappedRow && autoHeightColumnError is null;
                bool naturalGridInColumn = contentHeightColumn && autoHeightGrid && autoHeightColumnError is null;
                bool canReuseNaturalNode = contentHeightColumn &&
                    (naturalStaticColumnInColumn || naturalWrappedRowInColumn || naturalGridInColumn);
                bool knownWidthColumnGrid = gridFlexItem && !row && !wrap &&
                    direction is (FlexDirection.Column or FlexDirection.ColumnReverse) &&
                    Get(child, LayoutProperties.Position) == PositionMode.Static &&
                    HasKnownColumnWidthShape(child, element);
                bool allocatedGridColumnItem = knownWidthColumnGrid &&
                    (!contentHeightColumn || naturalGridInColumn);
                if (gridFlexItem && !allocatedGridRowItem && !allocatedGridColumnItem)
                {
                    if (contentHeightColumn && autoHeightColumnError is { } columnError)
                        throw Error(child, columnError.Property, columnError.Message);
                    if (row && !wrap)
                    {
                        if (Get(child, LayoutProperties.Position) != PositionMode.Static)
                            throw Error(child, "position", "A grid flex item must use static positioning.");
                        if (!definiteGridMainSize)
                            throw Error(child, basisValue.IsAuto ? "width" : "flex-basis",
                                "A grid in a non-wrapping flex row requires a definite numeric width or flex-basis.");
                        if (!explicitGridMinimum)
                            throw Error(child, "min-width", "A grid in a non-wrapping flex row requires an explicit numeric min-width.");
                    }
                    if (row && wrap)
                        throw Error(element, "flex-wrap", "A wrapping flex row cannot contain a Grid item.");
                    throw Error(child, "display", "This grid does not meet the sizing requirements for its flex parent.");
                }
                (double Min, double Max)? boundedRowIntrinsic = null;
                if (row && nestedFlex &&
                    (basisValue.IsAuto && mainValue.IsAuto || minimumValue.IsAuto) &&
                    TryMeasureBoundedNoWrapFlexRow(child, element, container.Width, out var measuredIntrinsic))
                    boundedRowIntrinsic = measuredIntrinsic;
                bool hasSupportedNestedFlexShape = knownWidthColumnFlex ||
                    naturalWrappedRowInColumn || boundedRowInColumn || boundedRowIntrinsic.HasValue;
                if (nestedFlex && !hasSupportedNestedFlexShape)
                {
                    if (!IsNumericFlexWidth(minimumValue))
                        throw Error(child, minProperty.Name, $"A nested flex item needs an explicit numeric {minProperty.Name}.");
                    if (basisValue.IsAuto && !IsNumericFlexWidth(mainValue))
                        throw Error(child, mainProperty.Name, $"A nested flex item needs a definite {mainProperty.Name} or flex-basis.");
                    if (!basisValue.IsAuto && !IsNumericFlexWidth(basisValue))
                        throw Error(child, "flex-basis", "A nested flex item needs a numeric flex-basis.");
                }
                double? mainBasis = row ? main : childHeightBasis;
                double sizingEdge = edge;
                double? specified;
                double? basis;
                if (row)
                {
                    FlexContentLengthResolver resolve = (property, percentageBasis, itemEdges, automatic, floor) =>
                        ContentLength(child, property, percentageBasis, itemEdges, automatic, floor);
                    (specified, basis) = ResolveFlexItemBasis(child, mainProperty, mainBasis, edges, resolve);
                }
                else
                {
                    specified = mainBasis is null && mainProperty == LayoutProperties.Height &&
                        mainValue.HasPercentageTerm
                        ? null
                        : ContentLength(child, mainProperty, mainBasis, sizingEdge, floor: false);
                    basis = basisValue.IsAuto
                        ? specified
                        : mainBasis is null && basisValue.HasPercentageTerm
                            ? null
                            : ContentLength(child, LayoutProperties.FlexBasis, mainBasis, sizingEdge, floor: false);
                }
                if (allocatedVerticalOverflowPane && !basis.HasValue)
                    throw Error(child, "flex-basis", "An allocated vertical overflow pane requires a definite flex-basis or height.");
                Node? measured = null;
                double NaturalMain()
                {
                    if (row) return boundedRowIntrinsic?.Max ?? Intrinsic(child).Max;
                    if (child is DataGrid dataGrid && completeDataGridLayout is not null)
                        return dataGrid.NaturalLayoutHeight;
                    double? width = wrappedColumnWidth ?? ColumnWidth(child, container.Width, edges, margin, Alignment(child, element));
                    measured ??= Build(child, container.Width, mainBasis, width, boundary: true, naturalHeightOnly: true);
                    if (canReuseNaturalNode && !basis.HasValue && !child.HasCustomContentMeasurement)
                        item.Node = measured;
                    return measured.Height;
                }

                double NaturalMinimum()
                {
                    if (row)
                        return boundedRowIntrinsic?.Min ?? Intrinsic(child).Min;

                    return allocatedVerticalOverflowPane ? 0 : NaturalMain();
                }

                FlexContentLengthResolver resolveLength = (property, percentageBasis, itemEdges, automatic, floor) =>
                    ContentLength(child, property, percentageBasis, itemEdges, automatic, floor);
                SetFlexItemSizing(item, row, mainBasis, sizingEdge, specified, basis, resolveLength,
                    NaturalMain, NaturalMinimum);
                item.AssignedHeightIsDefinite = childHeightBasis.HasValue || !row && basis.HasValue;
                items.Add(item);
            }
            double EdgeAndMargin(FlexItem i) => row ? i.Edge.Horizontal + i.Margin.Horizontal : i.Edge.Vertical + i.Margin.Vertical;
            if (wrap)
            {
                double crossGap = Get(element, row ? LayoutProperties.RowGap : LayoutProperties.ColumnGap);
                return FlexWrapped(container, items, mainGap, crossGap, row, reverse, fixedHeight, heightOwner,
                    naturalHeightOnly, childHeightBasis);
            }
            if (overflowToolbar is not null)
            {
                var measuredItems = items.Select(item => ((Button)item.Element,
                    Finite(item.Hypothetical + item.Edge.Horizontal + item.Margin.Horizontal))).ToArray();
                List<int>? selectedIndices = overflowToolbar.SelectOverflowItemIndices(measuredItems, main, mainGap);
                if (selectedIndices is null)
                    throw Error(overflowToolbar, "overflow", "ToolBar overflow needs its More button to participate in layout.");

                var selectedItems = new List<FlexItem>(selectedIndices.Count);
                foreach (int selectedIndex in selectedIndices) selectedItems.Add(items[selectedIndex]);
                items = selectedItems;
            }
            double gapTotal = Finite(mainGap * Math.Max(0, items.Count - 1));
            double naturalContentHeight = 0;
            if (contentHeightColumn)
            {
                naturalContentHeight = Finite(items.Sum(i => i.Hypothetical + EdgeAndMargin(i)) + gapTotal);
                main = Clamp(element, false, naturalContentHeight, containingHeight, container.Padding.Vertical + container.Border.Vertical);
            }
            SizeFlexLine(items, main, mainGap, row, ChargeLayoutWork);
            double lineCross = cross ?? 0;
            foreach (var item in items)
            {
                var align = Alignment(item.Element, element);
                double? height = !row ? item.Target : cross.HasValue && align == FlexAlignItems.Stretch &&
                    !HasAutoMargin(item.Element, horizontal: false) && Get(item.Element, LayoutProperties.Height).IsAuto
                    ? Math.Max(0, cross.Value - item.Edge.Vertical - item.Margin.Vertical) : null;
                bool reusableNaturalNode = item.Node is { } naturalNode && heightOwner is null &&
                    !item.Element.HasCustomContentMeasurement &&
                    item.Target == naturalNode.Height;
                if (!reusableNaturalNode)
                {
                    double? width = row
                        ? item.Target
                        : ColumnWidth(item.Element, container.Width, item.Edge, item.Margin, align);
                    item.Node = BuildOwnedHeightChild(element, item.Element, container.Width, childHeightBasis, fixedHeight,
                        heightOwner, width, height,
                        boundary: true, definiteColumnAllocation: definiteColumnAllocation,
                        assignedHeightIsDefinite: item.AssignedHeightIsDefinite,
                        needsFirstBaseline: row && align == FlexAlignItems.Baseline);
                }
                if (!cross.HasValue) lineCross = Math.Max(lineCross, row ? item.Node!.OuterHeight : item.Node!.OuterWidth);
            }
            (double baselineAbove, double baselineBelow, bool hasBaselineItems) =
                row ? BaselineLine(items, element) : (0, 0, false);
            if (hasBaselineItems && !cross.HasValue)
                lineCross = Math.Max(lineCross, baselineAbove + baselineBelow);
            if (row && !cross.HasValue) lineCross = Clamp(element, false, lineCross, containingHeight, container.Padding.Vertical + container.Border.Vertical);
            double freeMain = Finite(main - gapTotal - items.Sum(i => row ? i.Node!.OuterWidth : i.Node!.OuterHeight));
            freeMain = DistributeFlexAutoMargins(items, row, freeMain);
            (double offset, double between) = BlockLayout.Justify(freeMain, mainGap, items.Count,
                Get(element, LayoutProperties.JustifyContent), reverse);
            foreach (var item in items)
            {
                var align = Alignment(item.Element, element);
                bool hasCrossAutoMargin = HasAutoMargin(item.Element, horizontal: !row);
                if (row && !cross.HasValue && align == FlexAlignItems.Stretch && !hasCrossAutoMargin &&
                    Get(item.Element, LayoutProperties.Height).IsAuto)
                {
                    item.Node = BuildOwnedHeightChild(element, item.Element, container.Width, childHeightBasis, fixedHeight,
                        heightOwner, item.Target, Math.Max(0, lineCross - item.Edge.Vertical - item.Margin.Vertical), true,
                        assignedHeightIsDefinite: false);
                    item.Node.Margin = item.Margin;
                }
                var node = item.Node!; double spare = lineCross - (row ? node.OuterHeight : node.OuterWidth);
                double crossOffset;
                if (ResolveFlexCrossAutoMargins(item, node, row, spare))
                {
                    crossOffset = 0;
                }
                else
                {
                    crossOffset = row && align == FlexAlignItems.Baseline
                        ? baselineAbove - item.Margin.Top - Baseline(item.Node!)
                        : align == FlexAlignItems.Center ? spare / 2 : align == FlexAlignItems.FlexEnd ? spare : 0;
                }
                node.X = row
                    ? Finite((reverse ? main - offset - node.OuterWidth : offset) + node.Margin.Left)
                    : Finite(crossOffset + node.Margin.Left);
                node.Y = row
                    ? Finite(crossOffset + node.Margin.Top)
                    : Finite((reverse ? main - offset - node.OuterHeight : offset) + node.Margin.Top);
                offset = Finite(offset + (row ? node.OuterWidth : node.OuterHeight) + between); container.Children.Add(node);
            }
            return row ? lineCross : naturalHeightOnly && contentHeightColumn ? naturalContentHeight : main;
        }
        private double FlexWrapped(Node container, List<FlexItem> items, double mainGap, double crossGap,
            bool row, bool reverse, double? fixedHeight, UiElement? heightOwner, bool naturalHeightOnly,
            double? childHeightBasis)
        {
            if (items.Count == 0) return fixedHeight ?? 0;
            double main = row ? container.Width : fixedHeight ?? throw Error(container.Element, "height", "A wrapped column requires a definite content height.");
            double OuterHypothetical(FlexItem item) => Finite(item.Hypothetical +
                (row ? item.Edge.Horizontal : item.Edge.Vertical) +
                (row ? item.Margin.Horizontal : item.Margin.Vertical));
            var lines = new List<List<FlexItem>>();
            var line = new List<FlexItem>(); double occupied = 0;
            foreach (var item in items)
            {
                double outer = OuterHypothetical(item), needed = Finite(outer + (line.Count == 0 ? 0 : mainGap));
                if (line.Count > 0 && Finite(occupied + needed) > main)
                { lines.Add(line); line = []; occupied = 0; needed = outer; }
                line.Add(item); occupied = Finite(occupied + needed);
            }
            lines.Add(line);

            foreach (var itemsInLine in lines) SizeFlexLine(itemsInLine, main, mainGap, row, ChargeLayoutWork);
            foreach (var item in items)
            {
                var widthValue = Get(item.Element, LayoutProperties.Width);
                double? width = row ? item.Target : widthValue.IsAuto
                    ? FitContentColumnWidth(item.Element, container.Width, item.Edge, item.Margin)
                    : ContentLength(item.Element, LayoutProperties.Width, container.Width, item.Edge.Horizontal)
                        ?? throw Error(item.Element, "width", "A wrapped column item requires auto, min-content, max-content or an explicit numeric width.");
                double? height = row ? null : item.Target;
                item.Node = BuildOwnedHeightChild(container.Element, item.Element, container.Width,
                    childHeightBasis, fixedHeight, heightOwner, width, height, boundary: true,
                    assignedHeightIsDefinite: item.AssignedHeightIsDefinite,
                    needsFirstBaseline: row && Alignment(item.Element, container.Element) == FlexAlignItems.Baseline);
            }

            var lineCrossSizes = new double[lines.Count];
            var lineBaselines = new (double Above, double Below, bool HasItems)[lines.Count];
            for (int index = 0; index < lines.Count; index++)
            {
                List<FlexItem> itemsInLine = lines[index];
                lineCrossSizes[index] = itemsInLine.Max(item => row ? item.Node!.OuterHeight : item.Node!.OuterWidth);
                if (row)
                {
                    lineBaselines[index] = BaselineLine(itemsInLine, container.Element);
                    if (lineBaselines[index].HasItems)
                        lineCrossSizes[index] = Math.Max(lineCrossSizes[index], lineBaselines[index].Above + lineBaselines[index].Below);
                }
            }

            double occupiedCross = Finite(lineCrossSizes.Sum() + crossGap * Math.Max(0, lines.Count - 1));
            double usedCross = row
                ? fixedHeight ?? Clamp(container.Element, false, occupiedCross, null, container.Padding.Vertical + container.Border.Vertical)
                : container.Width;
            double freeCross = Finite(usedCross - occupiedCross);
            double lineOffset = 0, lineGap = crossGap;
            switch (Get(container.Element, LayoutProperties.AlignContent))
            {
                case FlexAlignContent.Stretch:
                    if (freeCross > 0)
                    {
                        double share = Finite(freeCross / lines.Count);
                        for (int index = 0; index < lineCrossSizes.Length; index++)
                            lineCrossSizes[index] = Finite(lineCrossSizes[index] + share);
                    }
                    break;
                case FlexAlignContent.FlexEnd:
                    lineOffset = freeCross;
                    break;
                case FlexAlignContent.Center:
                    lineOffset = Finite(freeCross / 2);
                    break;
                case FlexAlignContent.SpaceBetween:
                    if (lines.Count > 1 && freeCross > 0)
                        lineGap = Finite(lineGap + freeCross / (lines.Count - 1));
                    break;
                case FlexAlignContent.SpaceAround:
                    if (freeCross > 0)
                    {
                        lineGap = Finite(lineGap + freeCross / lines.Count);
                        lineOffset = Finite(freeCross / (2 * lines.Count));
                    }
                    break;
                case FlexAlignContent.SpaceEvenly:
                    (lineOffset, lineGap) = BlockLayout.DistributeEvenly(freeCross, crossGap, lines.Count);
                    break;
            }

            double lineTop = lineOffset;
            for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
            {
                var itemsInLine = lines[lineIndex]; double lineCross = lineCrossSizes[lineIndex];
                foreach (var item in itemsInLine)
                    if (row && Alignment(item.Element, container.Element) == FlexAlignItems.Stretch &&
                        !HasAutoMargin(item.Element, horizontal: false) && Get(item.Element, LayoutProperties.Height).IsAuto)
                        item.Node = BuildOwnedHeightChild(container.Element, item.Element, container.Width,
                            childHeightBasis, fixedHeight, heightOwner, item.Target,
                            Math.Max(0, lineCross - item.Edge.Vertical - item.Margin.Vertical), true,
                            assignedHeightIsDefinite: childHeightBasis.HasValue);
                    else if (!row && Get(item.Element, LayoutProperties.Width).IsAuto &&
                        Alignment(item.Element, container.Element) == FlexAlignItems.Stretch &&
                        !HasAutoMargin(item.Element, horizontal: true))
                        item.Node = BuildOwnedHeightChild(container.Element, item.Element, container.Width,
                            childHeightBasis,
                            fixedHeight, heightOwner, Math.Max(0, lineCross - item.Edge.Horizontal - item.Margin.Horizontal),
                            item.Target, true, assignedHeightIsDefinite: item.AssignedHeightIsDefinite);

                double gapTotal = Finite(mainGap * Math.Max(0, itemsInLine.Count - 1));
                double freeMain = Finite(main - gapTotal - itemsInLine.Sum(item => row ? item.Node!.OuterWidth : item.Node!.OuterHeight));
                freeMain = DistributeFlexAutoMargins(itemsInLine, row, freeMain);
                (double offset, double between) = BlockLayout.Justify(freeMain, mainGap, itemsInLine.Count,
                    Get(container.Element, LayoutProperties.JustifyContent), reverse);
                foreach (var item in itemsInLine)
                {
                    var node = item.Node!; var align = Alignment(item.Element, container.Element);
                    double spare = lineCross - (row ? node.OuterHeight : node.OuterWidth);
                    double crossOffset;
                    if (ResolveFlexCrossAutoMargins(item, node, row, spare))
                    {
                        crossOffset = 0;
                    }
                    else
                    {
                        crossOffset = row && align == FlexAlignItems.Baseline
                            ? lineBaselines[lineIndex].Above - item.Margin.Top - Baseline(node)
                            : align == FlexAlignItems.Center ? spare / 2 : align == FlexAlignItems.FlexEnd ? spare : 0;
                    }
                    node.X = Finite((row ? reverse ? main - offset - node.OuterWidth : offset : lineTop + crossOffset) + node.Margin.Left);
                    node.Y = Finite((row ? lineTop + crossOffset : reverse ? main - offset - node.OuterHeight : offset) + node.Margin.Top);
                    offset = Finite(offset + (row ? node.OuterWidth : node.OuterHeight) + between); container.Children.Add(node);
                }
                lineTop = Finite(lineTop + lineCross + (lineIndex + 1 < lines.Count ? lineGap : 0));
            }
            return row ? naturalHeightOnly ? occupiedCross : usedCross : main;
        }

        private bool HasSupportedWrappedRowMaximum(UiElement element)
        {
            var maximum = Get(element, LayoutProperties.MaxHeight);
            return maximum.Kind == LayoutLengthKind.None ||
                (maximum.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem) && maximum.Value >= 0;
        }
        internal static void SizeFlexLine(List<FlexItem> items, double main, double gap, bool row, Action<int> charge)
        {
            double EdgeAndMargin(FlexItem item) => Finite(row
                ? item.Edge.Horizontal + item.Margin.Horizontal
                : item.Edge.Vertical + item.Margin.Vertical);
            double gapTotal = Finite(gap * Math.Max(0, items.Count - 1));
            bool growing = Finite(items.Sum(item => item.Hypothetical + EdgeAndMargin(item)) + gapTotal) < main;
            int activeCount = 0;
            foreach (var item in items)
            {
                if ((growing ? item.Grow : item.Shrink) == 0 || (growing ? item.Basis > item.Hypothetical : item.Basis < item.Hypothetical))
                { item.Target = item.Hypothetical; item.Frozen = true; }
                if (!item.Frozen) activeCount++;
            }
            double Free() => Finite(main - gapTotal - items.Sum(item => (item.Frozen ? item.Target : item.Basis) + EdgeAndMargin(item)));
            double Weight(FlexItem item) => growing ? item.Grow : item.Shrink * Math.Max(0, item.Basis);
            double initialFree = Free();
            for (int pass = 0; activeCount > 0; pass++)
            {
                if (pass > items.Count) throw new InvalidOperationException("Flex sizing failed to freeze an item.");
                if (pass > 0) charge(checked(items.Count * 5));
                double free = pass == 0 ? initialFree : Free();
                double factor = 0;
                foreach (var item in items)
                    if (!item.Frozen) factor += growing ? item.Grow : item.Shrink;
                factor = Finite(factor);
                if (factor < 1 && Math.Abs(initialFree * factor) < Math.Abs(free)) free = initialFree * factor;
                double weights = 0;
                foreach (var item in items)
                    if (!item.Frozen) weights += Weight(item);
                weights = Finite(weights);
                double total = 0;
                foreach (var item in items)
                {
                    if (item.Frozen) continue;
                    double weight = Weight(item);
                    double target = Finite(item.Basis + (weights == 0 ? 0 : free * (weight / weights)));
                    item.Target = Math.Max(item.Minimum, Math.Min(Math.Max(0, target), item.Maximum));
                    double violation = item.Target - target;
                    total = Finite(total + violation);
                    item.ViolationSign = Math.Sign(violation);
                }
                int freezeSign = Math.Sign(total);
                foreach (var item in items)
                    if (!item.Frozen && (freezeSign == 0 || item.ViolationSign == freezeSign))
                    {
                        item.Frozen = true;
                        activeCount--;
                    }
            }
        }
        private double? ColumnWidth(UiElement child, double available, Edges edges, Edges margin, FlexAlignItems align)
        {
            if (!Get(child, LayoutProperties.Width).IsAuto) return null;
            if (align == FlexAlignItems.Stretch) return Math.Max(0, available - edges.Horizontal - margin.Horizontal);
            if (Get(child, LayoutProperties.AspectRatio).HasValue)
            {
                double? aspectWidth = ResolveIndependentAspectWidth(child, edges);
                if (aspectWidth.HasValue) return aspectWidth.Value;
            }

            return FitContentColumnWidth(child, available, edges, margin);
        }
        private (string Property, string Message)? AutoHeightColumnContainerError(UiElement child, UiElement parent)
        {
            LayoutLength minimum = Get(child, LayoutProperties.MinHeight);
            LayoutLength maximum = Get(child, LayoutProperties.MaxHeight);

            if (Get(child, LayoutProperties.Position) != PositionMode.Static)
                return ("position", "A natural-height column item must use static positioning.");
            if (!Get(child, LayoutProperties.Height).IsAuto)
                return ("height", "A natural-height column item requires auto height.");
            if (!Get(child, LayoutProperties.FlexBasis).IsAuto)
                return ("flex-basis", "A natural-height column item requires flex-basis:auto.");
            if (Get(child, LayoutProperties.FlexGrow) != 0)
                return ("flex-grow", "A natural-height column item requires flex-grow:0.");
            if (Get(child, LayoutProperties.OverflowX) != OverflowMode.Visible)
                return ("overflow-x", "A natural-height column item requires visible horizontal overflow.");
            if (Get(child, LayoutProperties.OverflowY) != OverflowMode.Visible)
                return ("overflow-y", "A natural-height column item requires visible vertical overflow.");
            bool hasKnownWidth = HasKnownColumnWidthShape(child, parent);
            if (!hasKnownWidth)
                return ("width", "An auto-height column item needs a stretch or definite numeric width.");
            if (!minimum.IsAuto && !IsDefiniteNumericLength(minimum))
                return ("min-height", "A natural-height column item needs an automatic or definite numeric min-height.");
            if (maximum.Kind != LayoutLengthKind.None && !IsDefiniteNumericLength(maximum))
                return ("max-height", "A natural-height column item needs no max-height or a definite numeric max-height.");

            return null;
        }

        private static bool IsAutoHeightWrappedRow(UiElement child) =>
            child.StoredDisplay == LayoutDisplay.Flex &&
            Get(child, LayoutProperties.Direction) is (FlexDirection.Row or FlexDirection.RowReverse) &&
            Get(child, LayoutProperties.Wrap) == FlexWrap.Wrap;

        private bool HasKnownColumnWidthShape(UiElement child, UiElement parent)
        {
            LayoutLength width = Get(child, LayoutProperties.Width);
            if (width.IsAuto) return Alignment(child, parent) == FlexAlignItems.Stretch;

            return width.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or
                LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated;
        }

        private bool IsFitContentColumn(UiElement child, UiElement parent) =>
            child.StoredDisplay == LayoutDisplay.Flex &&
            Get(child, LayoutProperties.Direction) is (FlexDirection.Column or FlexDirection.ColumnReverse) &&
            Get(child, LayoutProperties.Wrap) == FlexWrap.NoWrap &&
            Get(child, LayoutProperties.Width).IsAuto &&
            Alignment(child, parent) != FlexAlignItems.Stretch &&
            Get(child, LayoutProperties.OverflowX) != OverflowMode.Auto &&
            Get(child, LayoutProperties.OverflowY) != OverflowMode.Auto;

        private static bool IsNumericFlexWidth(LayoutLength value) =>
            value.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated;

        private bool TryMeasureBoundedNoWrapFlexRow(UiElement row, UiElement parent, double availableWidth,
            out (double Min, double Max) intrinsic, bool percentageBasisIsDefinite = true)
        {
            intrinsic = default;
            if (!double.IsFinite(availableWidth) || availableWidth < 0 || parent is Control ||
                parent.StoredDisplay != LayoutDisplay.Flex)
                return false;

            FlexDirection parentDirection = Get(parent, LayoutProperties.Direction);
            bool parentIsRow = parentDirection is FlexDirection.Row or FlexDirection.RowReverse;
            bool parentDirectionIsSupported = parentIsRow ||
                parentDirection is FlexDirection.Column or FlexDirection.ColumnReverse;
            if (!parentDirectionIsSupported) return false;

            if (!parentIsRow && Get(parent, LayoutProperties.Wrap) != FlexWrap.NoWrap) return false;
            if (!MeasureRow(row, availableWidth, percentageBasisIsDefinite, out intrinsic)) return false;

            return true;

            bool MeasureRow(UiElement candidate, double width, bool widthIsDefinite, out (double Min, double Max) result)
            {
                result = default;
                ChargeLayoutWork();
                if (widthIsDefinite && _intrinsic.TryGetValue(candidate, out result)) return true;
                if (!IsBoundedFlexRowContainer(candidate, allowRoundedVisibleOverflow: true)) return false;

                double gap = Get(candidate, LayoutProperties.ColumnGap);
                if (!double.IsFinite(gap) || gap < 0) return false;
                double minimumTotal = 0, maximumTotal = 0;
                int itemCount = 0;
                foreach (UiNode node in candidate.InternalChildren)
                {
                    ChargeLayoutWork();
                    if (node is UiText text)
                    {
                        if (!Whitespace(text.Text)) return false;
                        continue;
                    }
                    if (node is not UiElement child) return false;
                    if (child.StoredDisplay == LayoutDisplay.None || Get(child, LayoutProperties.Position) == PositionMode.Absolute) continue;

                    if (!TryGetBoundedFlexRowChildShape(child, ChargeLayoutWork, widthIsDefinite,
                            out bool nestedRow, allowRoundedVisibleOverflow: true)) return false;
                    LayoutLength childWidth = Get(child, LayoutProperties.Width);
                    LayoutLength basisValue = Get(child, LayoutProperties.FlexBasis);
                    LayoutLength minimumValue = Get(child, LayoutProperties.MinWidth);
                    double grow = Get(child, LayoutProperties.FlexGrow);
                    double shrink = Get(child, LayoutProperties.FlexShrink);
                    Edges edges = Padding(child) + Border(child);
                    Edges margin = Margin(child);
                    FlexContentLengthResolver resolve = (property, percentageBasis, itemEdges, automatic, floor) =>
                        ContentLength(child, property, percentageBasis, itemEdges, automatic, floor);
                    (double? specified, double? basis) = ResolveFlexItemBasis(child,
                        LayoutProperties.Width, width, edges, resolve);
                    double? maximum = ContentLength(child, LayoutProperties.MaxWidth, width, edges.Horizontal);
                    double? explicitMinimum = minimumValue.IsAuto
                        ? null
                        : ContentLength(child, LayoutProperties.MinWidth, width, edges.Horizontal);
                    bool naturalGrowContribution = childWidth.IsAuto && grow > 0;
                    bool needsNaturalMeasure = !basis.HasValue || minimumValue.IsAuto || naturalGrowContribution;
                    (double Min, double Max) childIntrinsic = default;
                    if (needsNaturalMeasure)
                    {
                        if (nestedRow)
                        {
                            if (!MeasureRow(child, width, widthIsDefinite, out childIntrinsic)) return false;
                        }
                        else childIntrinsic = Intrinsic(child);
                    }
                    double minimumNaturalContribution = childIntrinsic.Min;
                    double preferredNaturalContribution = childIntrinsic.Max;
                    if (naturalGrowContribution && shrink == 0 && basis.HasValue)
                    {
                        minimumNaturalContribution = Math.Max(minimumNaturalContribution, basis.Value);
                        preferredNaturalContribution = Math.Max(preferredNaturalContribution, basis.Value);
                    }
                    double preferred = naturalGrowContribution ? preferredNaturalContribution : basis ?? childIntrinsic.Max;
                    double autoMinimum = minimumValue.IsAuto ? minimumNaturalContribution : 0;
                    if (specified.HasValue && minimumValue.IsAuto) autoMinimum = Math.Min(autoMinimum, specified.Value);
                    if (maximum.HasValue && minimumValue.IsAuto) autoMinimum = Math.Min(autoMinimum, maximum.Value);
                    double minimum = explicitMinimum ?? autoMinimum;
                    double maximumWidth = maximum ?? double.PositiveInfinity;
                    double maximumHypothetical = Math.Min(Math.Max(0, preferred), maximumWidth);
                    double hypothetical = Math.Max(minimum, maximumHypothetical);
                    bool definitePreferredSize = !childWidth.IsAuto || !basisValue.IsAuto;
                    double minimumHypothetical = naturalGrowContribution
                        ? Math.Max(minimum, Math.Min(Math.Max(0, minimumNaturalContribution), maximumWidth))
                        : definitePreferredSize || grow == 0 && shrink == 0 ? hypothetical : minimum;
                    minimumTotal = Finite(minimumTotal + minimumHypothetical + edges.Horizontal + margin.Horizontal);
                    maximumTotal = Finite(maximumTotal + hypothetical + edges.Horizontal + margin.Horizontal);
                    itemCount++;
                }
                double gapTotal = Finite(gap * Math.Max(0, itemCount - 1));
                var stockIntrinsic = (Math.Max(0, Finite(minimumTotal + gapTotal)),
                    Math.Max(0, Finite(maximumTotal + gapTotal)));
                result = candidate.HasCustomContentMeasurement
                    ? ApplyCustomIntrinsicWidth(candidate, () => stockIntrinsic)
                    : stockIntrinsic;
                if (widthIsDefinite) _intrinsic[candidate] = result;
                return true;
            }
        }
        public double FitContentColumnWidth(UiElement child, double available, Edges edges, Edges margin)
        {
            double limit = Math.Max(0, available - edges.Horizontal - margin.Horizontal);
            var intrinsic = Intrinsic(child);
            return Math.Min(intrinsic.Max, Math.Max(intrinsic.Min, limit));
        }
        private static double MaxRight(Node node, double parentContentX = 0)
        {
            double x = parentContentX + node.X;
            double right = x + node.BorderWidth + node.Margin.Right;
            if (Get(node.Element, LayoutProperties.OverflowX) == OverflowMode.Auto || Get(node.Element, LayoutProperties.OverflowY) == OverflowMode.Auto || IsClippingOverflow(node.Element)) return right;
            foreach (var child in node.Children) right = Math.Max(right,
                MaxRight(child, x + node.Border.Left + node.Padding.Left));
            return right;
        }
        private static double MaxRightPositioned(Node node, double parentContentX = 0)
        {
            double x = parentContentX + node.X + node.RelativeX;
            double right = x + node.BorderWidth + node.Margin.Right;
            if (Get(node.Element, LayoutProperties.OverflowX) == OverflowMode.Auto || Get(node.Element, LayoutProperties.OverflowY) == OverflowMode.Auto || IsClippingOverflow(node.Element)) return right;
            double childOrigin = x + node.Border.Left + node.Padding.Left;
            IEnumerable<Node> children = node.Flow.Count != 0 ? node.Flow.Where(entry => entry.Child is not null).Select(entry => entry.Child!) : node.Children;
            foreach (Node child in children) right = Math.Max(right, MaxRightPositioned(child, childOrigin));
            foreach (Node child in node.PositionedChildren) right = Math.Max(right, MaxRightPositioned(child, x));
            return right;
        }
        private static double MaxBottomPositioned(Node node, double parentContentY = 0)
        {
            double y = parentContentY + node.Y + node.RelativeY;
            double bottom = y + node.BorderHeight + node.Margin.Bottom;
            if (Get(node.Element, LayoutProperties.OverflowY) == OverflowMode.Auto || IsClippingOverflow(node.Element)) return bottom;
            double childOrigin = y + node.Border.Top + node.Padding.Top;
            IEnumerable<Node> children = node.Flow.Count != 0 ? node.Flow.Where(entry => entry.Child is not null).Select(entry => entry.Child!) : node.Children;
            foreach (Node child in children) bottom = Math.Max(bottom, MaxBottomPositioned(child, childOrigin));
            foreach (Node child in node.PositionedChildren) bottom = Math.Max(bottom, MaxBottomPositioned(child, y));
            return bottom;
        }

        private static (double Right, double Bottom) GetTransformedOverflowExtent(Node node) =>
            GetTransformedOverflowExtent(node, 0, 0, DisplayTransform.Identity);

        private static (double Right, double Bottom) GetTransformedOverflowExtent(Node node,
            double parentContentX, double parentContentY, DisplayTransform parentTransform)
        {
            double x = parentContentX + node.X + node.RelativeX;
            double y = parentContentY + node.Y + node.RelativeY;
            var border = new LogicalBounds(x, y, node.BorderWidth, node.BorderHeight);
            DisplayTransform transform = parentTransform.Compose(ResolveNodeTransform(node, border));
            LogicalBounds margin = CreateReportedMarginBox(node, x, y);
            double right = Math.Max(margin.Right, transform.Map(margin).Right);
            double bottom = Math.Max(margin.Bottom, transform.Map(margin).Bottom);
            bool clipsChildren = Get(node.Element, LayoutProperties.OverflowX) == OverflowMode.Auto ||
                Get(node.Element, LayoutProperties.OverflowY) == OverflowMode.Auto || IsClippingOverflow(node.Element);
            if (clipsChildren) return (right, bottom);

            double childOriginX = x + node.Border.Left + node.Padding.Left;
            double childOriginY = y + node.Border.Top + node.Padding.Top;
            IEnumerable<Node> children = node.Flow.Count != 0
                ? node.Flow.Where(entry => entry.Child is not null).Select(entry => entry.Child!)
                : node.Children;
            foreach (Node child in children)
            {
                var childExtent = GetTransformedOverflowExtent(child, childOriginX, childOriginY, transform);
                right = Math.Max(right, childExtent.Right);
                bottom = Math.Max(bottom, childExtent.Bottom);
            }
            foreach (Node child in node.PositionedChildren)
            {
                var childExtent = GetTransformedOverflowExtent(child, x, y, transform);
                right = Math.Max(right, childExtent.Right);
                bottom = Math.Max(bottom, childExtent.Bottom);
            }
            return (right, bottom);
        }

        private static DisplayTransform ResolveNodeTransform(Node node, LogicalBounds borderBox) =>
            BlockLayout.ResolveDisplayTransform(Get(node.Element, StyleProperties.Transform), borderBox);
    }

    private sealed class LayoutOutput(Action<int> chargeLayoutWork,
        IReadOnlyDictionary<UiElement, int> sourceOrder)
    {
        private readonly Dictionary<UiElement, LayoutBox> _boxes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Control, PreparedTextLayout> _text = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, IReadOnlyList<LogicalBounds>> _fragments = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, PreparedInlineParagraph> _inline = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, LayoutBox> _displayBoxes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UiElement, LogicalBounds> _clips = new(ReferenceEqualityComparer.Instance);
        private readonly List<ControlPlacement> _placements = [];
        private readonly List<UiElement> _drawOrder = [];
        private readonly List<LayoutPaintEntry> _paintOrder = [];
        private readonly List<(int SourceIndex, List<LayoutPaintEntry> Entries)> _positionedPaint = [];
        private readonly Dictionary<UiElement, int> _visualOrder = new(ReferenceEqualityComparer.Instance);

        private enum InlineFragmentMode { Paragraph, Mixed }

        internal BlockLayoutResult CreateResult(UiRoot root, Node? selectedRoot, LogicalBounds viewport,
            IReadOnlyDictionary<UiElement, (UiElement Table, LogicalBounds Bounds)> tableColumnGeometry,
            Dictionary<UiElement, (OverflowMode ModeX, double ExtentX, double Width, double OffsetX, OverflowMode ModeY,
                double ExtentY, double Height, double OffsetY)> scrollStates)
        {
            LayoutPaintEntry[] unstackedPaintOrder = [];
            if (selectedRoot is not null)
            {
                Emit(selectedRoot, viewport.X, viewport.Y, 0, 0, viewport, _paintOrder,
                    inheritedClipOwners: [new LayoutClip(null, viewport)]);
                PublishTableColumnGeometry(tableColumnGeometry);

                if (_positionedPaint.Count != 0)
                {
                    AssignVisualOrder(root);
                    _positionedPaint.Sort((left, right) => left.SourceIndex.CompareTo(right.SourceIndex));
                }

                foreach (var positioned in _positionedPaint)
                    _paintOrder.AddRange(positioned.Entries);

                unstackedPaintOrder = _paintOrder.ToArray();
                ApplyStackingOrder(root);
            }

            foreach (LayoutPaintEntry entry in _paintOrder)
            {
                if (entry.DecorationOnly) _drawOrder.Add(entry.Owner);
                if (entry is { ContentOnly: true, Element: Control control })
                    _placements.Add(new(control, entry.Bounds, _clips[control]));
            }

            return new(_boxes, _placements, _text, _fragments, _inline, _drawOrder, _paintOrder,
                _displayBoxes, _clips, scrollStates, unstackedPaintOrder, _visualOrder);
        }

        internal void PublishTableColumnGeometry(IReadOnlyDictionary<UiElement, (UiElement Table, LogicalBounds Bounds)> tableColumnGeometry)
        {
            foreach (var pair in tableColumnGeometry)
            {
                chargeLayoutWork(1);
                if (!_boxes.TryGetValue(pair.Value.Table, out LayoutBox tableBox) || !_displayBoxes.TryGetValue(pair.Value.Table, out LayoutBox displayTableBox))
                    throw Error(pair.Value.Table, "display", "Table column geometry requires a published table box.");
                if (!_clips.TryGetValue(pair.Value.Table, out LogicalBounds tableClip))
                    throw Error(pair.Value.Table, "display", "Table column geometry requires a published table clip.");
                LogicalBounds local = pair.Value.Bounds;
                LogicalBounds bounds = LayoutBox.Shift(local, tableBox.ContentBox.X, tableBox.ContentBox.Y);
                LogicalBounds displayBounds = LayoutBox.Shift(local, displayTableBox.ContentBox.X, displayTableBox.ContentBox.Y);
                _boxes[pair.Key] = new(bounds, bounds);
                _displayBoxes[pair.Key] = new(displayBounds, displayBounds);
                _clips[pair.Key] = tableClip.Intersect(displayBounds);
            }
        }

        private void Emit(Node node, double x, double y, double translateX, double translateY, LogicalBounds clip,
            List<LayoutPaintEntry> inheritedPaint, IReadOnlyList<UiElement>? inheritedAtomicGroups = null,
            IReadOnlyList<LayoutClip>? inheritedClipOwners = null)
        {
            x = Finite(x + node.X + node.RelativeX);
            y = Finite(y + node.Y + node.RelativeY);
            var edge = node.Padding + node.Border;

            bool isStatic = Get(node.Element, LayoutProperties.Position) == PositionMode.Static;
            List<LayoutPaintEntry> paint = isStatic ? inheritedPaint : [];
            IReadOnlyList<UiElement>? atomicGroups = isStatic ? inheritedAtomicGroups : null;
            if (node.Element is Control && (atomicGroups is null || !ReferenceEquals(atomicGroups[^1], node.Element)))
                atomicGroups = atomicGroups is null ? [node.Element] : atomicGroups.Append(node.Element).ToArray();
            var content = new LogicalBounds(Finite(x + edge.Left), Finite(y + edge.Top), node.Width, node.Height);
            var border = new LogicalBounds(x, y, node.BorderWidth, node.BorderHeight);
            var padding = new LogicalBounds(x + node.Border.Left, y + node.Border.Top, node.Width + node.Padding.Horizontal, node.Height + node.Padding.Vertical);
            var margin = CreateReportedMarginBox(node, x, y);
            _boxes.Add(node.Element, new(border, content, padding, margin));
            var displayBorder = LayoutBox.Shift(border, translateX, translateY);
            var displayContent = LayoutBox.Shift(content, translateX, translateY);
            var displayPadding = LayoutBox.Shift(padding, translateX, translateY);
            var displayMargin = LayoutBox.Shift(margin, translateX, translateY);
            _displayBoxes[node.Element] = new(displayBorder, displayContent, displayPadding, displayMargin);
            bool clipsOverflow = IsClippingOverflow(node.Element);
            var effectiveClip = clip.Intersect(displayBorder);
            var contentClip = clipsOverflow ? clip.Intersect(displayPadding) : effectiveClip;
            _clips[node.Element] = effectiveClip;
            IReadOnlyList<LayoutClip> ancestorClipOwners = inheritedClipOwners ?? [new LayoutClip(null, clip)];
            bool splitInlineMarker = node.Marker is not null && node.Inline is not null;
            paint.Add(new LayoutPaintEntry(node.Element, node.Element, null, displayBorder, clipsOverflow ? clip : effectiveClip,
                DecorationOnly: true, AtomicGroups: atomicGroups, AncestorClip: clip, ClipOwners: ancestorClipOwners,
                OwnerClip: clipsOverflow ? null : displayBorder));
            if (!splitInlineMarker)
                paint.Add(new LayoutPaintEntry(node.Element, node.Element, null, displayBorder, contentClip,
                    ContentOnly: true, AtomicGroups: atomicGroups, AncestorClip: clip, ClipOwners: ancestorClipOwners,
                    OwnerClip: clipsOverflow ? displayPadding : displayBorder));
            if (node.Marker is { } markerText)
            {
                double fontSize = Get(node.Element, StyleProperties.FontSize);
                double gap = fontSize * 0.5;
                double baseline = displayContent.Y + node.MarkerBaseline;
                double markerLineBaseline = markerText.Lines.Count == 0 ? markerText.FontSize : markerText.Lines[0].Baseline;
                var markerBounds = new LogicalBounds(displayBorder.X - gap - markerText.Width,
                    baseline - markerLineBaseline, markerText.Width, markerText.Height);
                paint.Add(new LayoutPaintEntry(node.Element, null, null, markerBounds, clip,
                    new PreparedListMarker(node.Element, markerText, markerBounds), AtomicGroups: atomicGroups,
                    ClipOwners: ancestorClipOwners));
            }
            if (splitInlineMarker)
                paint.Add(new LayoutPaintEntry(node.Element, null, node.Inline, displayContent, contentClip,
                    AtomicGroups: atomicGroups, ClipOwners: ancestorClipOwners,
                    OwnerClip: clipsOverflow ? displayPadding : displayBorder));
            _fragments[node.Element] = Array.AsReadOnly(border.Width > 0 && border.Height > 0 ? new[] { border } : Array.Empty<LogicalBounds>());
            if (node.Element is Control control && node.Text is { } text) _text[control] = text;
            if (node.Inline is { } paragraph)
            {
                _inline[node.Element] = paragraph;
                CollectInlineFragments(paragraph, content.X, content.Y, node.Element,
                    InlineFragmentMode.Paragraph, translateX, translateY, clipsOverflow ? contentClip : clip);
            }
            LogicalBounds childClip = clip;
            double childTranslateX = translateX, childTranslateY = translateY;
            IReadOnlyList<LayoutClip> childClipOwners = ancestorClipOwners;
            if (clipsOverflow)
            {
                childClip = contentClip;
                childClipOwners = [.. ancestorClipOwners, new LayoutClip(node.Element, displayPadding)];
            }
            else if (Get(node.Element, LayoutProperties.OverflowY) == OverflowMode.Auto || Get(node.Element, LayoutProperties.OverflowX) == OverflowMode.Auto)
            {
                var scrollClip = LayoutBox.Shift(content, translateX, translateY);
                var viewportClip = clip.Intersect(scrollClip);
                childClip = viewportClip;
                childClipOwners = [.. ancestorClipOwners, new LayoutClip(node.Element, scrollClip)];
                childTranslateX -= node.ScrollOffsetX;
                childTranslateY -= node.ScrollOffset;
            }
            // Keep this clip next to the same element's overflow clip so GetScrollOffset counts its scroll only once.
            if (node.Element.GetOwnedLayoutChildClip(displayContent) is { } ownedContentClip)
            {
                childClip = childClip.Intersect(ownedContentClip);
                childClipOwners = [.. childClipOwners, new LayoutClip(node.Element, ownedContentClip)];
            }
            if (node.Flow.Count != 0)
            {
                foreach (var entry in node.Flow)
                {
                    if (entry.Child is { } child)
                    {
                        IReadOnlyList<UiElement>? childGroups = node.Element.StoredDisplay is LayoutDisplay.Flex or LayoutDisplay.Grid
                            ? atomicGroups is null ? [child.Element] : atomicGroups.Append(child.Element).ToArray()
                            : atomicGroups;
                        Emit(child, content.X, content.Y, childTranslateX, childTranslateY, childClip, paint,
                            childGroups, childClipOwners); continue;
                    }
                    if (entry.Inline is not { } inlineRun) continue;
                    double runX = Finite(content.X + entry.X), runY = Finite(content.Y + entry.Y);
                    var runDisplay = new LogicalBounds(Finite(runX + childTranslateX), Finite(runY + childTranslateY), entry.Width, entry.Height);
                    paint.Add(new LayoutPaintEntry(node.Element, null, inlineRun, runDisplay,
                        childClip.Intersect(runDisplay), AtomicGroups: atomicGroups,
                        ClipOwners: childClipOwners, OwnerClip: runDisplay));
                    CollectInlineFragments(inlineRun, runX, runY, node.Element,
                        InlineFragmentMode.Mixed, childTranslateX, childTranslateY, childClip.Intersect(runDisplay));
                }
            }
            else foreach (var child in node.Children)
            {
                IReadOnlyList<UiElement>? childGroups = node.Element.StoredDisplay is LayoutDisplay.Flex or LayoutDisplay.Grid
                    ? atomicGroups is null ? [child.Element] : atomicGroups.Append(child.Element).ToArray()
                    : atomicGroups;
                Emit(child, content.X, content.Y, childTranslateX, childTranslateY, childClip, paint,
                    childGroups, childClipOwners);
            }
            foreach (Node positionedChild in node.PositionedChildren)
                Emit(positionedChild, x, y, childTranslateX, childTranslateY, childClip, paint,
                    inheritedClipOwners: childClipOwners);
            if (!isStatic)
                _positionedPaint.Add((sourceOrder[node.Element], paint));
        }
        private void CollectInlineFragments(PreparedInlineParagraph inline, double originX, double originY,
            UiElement boundaryOwner, InlineFragmentMode mode, double translateX, double translateY, LogicalBounds clip)
        {
            var accumulated = new Dictionary<UiElement, List<LogicalBounds>>(ReferenceEqualityComparer.Instance);
            foreach (var pair in inline.Text.Fragments)
            {
                if ((uint)pair.Key >= (uint)inline.Owners.Count)
                    throw new InvalidOperationException("Text preparation returned an invalid owner slot.");
                if (mode == InlineFragmentMode.Mixed && pair.Key == 0) continue;

                UiElement owner = inline.Owners[pair.Key];
                bool emptyBreak = pair.Value.Count == 0 &&
                    (mode == InlineFragmentMode.Mixed || owner is not Control) &&
                    string.Equals(owner.Tag, "br", StringComparison.OrdinalIgnoreCase);
                if (emptyBreak)
                {
                    _fragments[owner] = Array.Empty<LogicalBounds>();
                    continue;
                }

                foreach (LogicalBounds fragment in pair.Value)
                {
                    LogicalBounds shifted = LayoutBox.Shift(fragment, originX, originY);
                    for (UiElement? current = owner; current is not null; current = current.Parent as UiElement)
                    {
                        bool atBoundary = ReferenceEquals(current, boundaryOwner);
                        if (atBoundary && mode == InlineFragmentMode.Mixed) break;

                        if (!accumulated.TryGetValue(current, out List<LogicalBounds>? fragments))
                            accumulated[current] = fragments = [];
                        fragments.Add(shifted);

                        if (atBoundary) break;
                    }
                }
            }

            foreach (var pair in accumulated)
            {
                LogicalBounds[] ordered = pair.Value.Where(fragment => fragment.Width > 0 && fragment.Height > 0)
                    .GroupBy(fragment => (fragment.Y, fragment.Height))
                    .OrderBy(group => group.Key.Y)
                    .Select(group => Union(group.ToArray()))
                    .ToArray();
                bool isBoundary = ReferenceEquals(pair.Key, boundaryOwner);
                if (ordered.Length == 0 && (mode == InlineFragmentMode.Mixed || !isBoundary)) continue;

                _fragments[pair.Key] = Array.AsReadOnly(ordered);
                if (isBoundary)
                    continue;

                LogicalBounds union = Union(ordered);
                _boxes[pair.Key] = new(union, union);
                LogicalBounds shown = LayoutBox.Shift(union, translateX, translateY);
                _displayBoxes[pair.Key] = new(shown, shown);
                _clips[pair.Key] = clip.Intersect(shown);
            }

            if (mode == InlineFragmentMode.Paragraph && !accumulated.ContainsKey(boundaryOwner))
                _fragments[boundaryOwner] = Array.Empty<LogicalBounds>();
        }
        private void AssignVisualOrder(UiElement parent)
        {
            int visualIndex = 0;
            void Visit(UiElement element)
            {
                if (element.StoredDisplay == LayoutDisplay.None) return;
                _visualOrder[element] = visualIndex++;
                UiElement[] participatingChildren = element.InternalChildren.OfType<UiElement>()
                    .Where(child => child.StoredDisplay != LayoutDisplay.None).ToArray();
                IEnumerable<UiElement> children = participatingChildren;
                if (element.StoredDisplay == LayoutDisplay.Flex)
                {
                    int previousOrder = int.MinValue;
                    foreach (UiElement child in participatingChildren)
                    {
                        int order = FlexVisualOrder(child);
                        if (order < previousOrder)
                        {
                            children = participatingChildren.OrderBy(FlexVisualOrder);
                            break;
                        }
                        previousOrder = order;
                    }
                }
                else if (element.StoredDisplay == LayoutDisplay.Grid)
                {
                    children = participatingChildren.Select((child, index) =>
                            (Child: child, Index: index, Order: Get(child, LayoutProperties.Order)))
                        .OrderBy(item => item.Order).ThenBy(item => item.Index).Select(item => item.Child);
                }
                foreach (UiElement child in children) Visit(child);
            }

            Visit(parent);
        }

        private static int FlexVisualOrder(UiElement child) =>
            Get(child, LayoutProperties.Position) == PositionMode.Absolute ? 0 : Get(child, LayoutProperties.Order);

        private void ApplyStackingOrder(UiRoot root)
        {
            IReadOnlyList<LayoutPaintEntry> ordered = LayoutPaintOrder.ApplyStackingOrder(root, _paintOrder, _visualOrder);
            _paintOrder.Clear();
            _paintOrder.AddRange(ordered);
        }

    }
    private static class TableLayout
    {
        private sealed class TableCellLayout(UiElement element, int startColumn, int columnSpan, int requestedRowSpan)
        {
            public UiElement Element { get; } = element;
            public int StartColumn { get; set; } = startColumn;
            public int ColumnSpan { get; } = columnSpan;
            public int RequestedRowSpan { get; } = requestedRowSpan;
            public int EffectiveRowSpan { get; set; } = 1;
        }
        private sealed record TableRowLayout(UiElement Element, IReadOnlyList<TableCellLayout> Cells);
        private sealed record TableGroupLayout(UiElement Element, IReadOnlyList<TableRowLayout> Rows);
        private sealed record TableColumnLayout(UiElement? Element, LayoutLength Width);
        private enum TableColumnHint : byte { Auto, Length, Percentage }
        private enum FixedTableDistribution : byte { Length, Percentage, Equal }
        private sealed record TableColumnRange(UiElement Element, int FirstColumn, int ColumnCount);
        private readonly record struct TableStructure(UiElement Table, TableLayoutMode Mode,
            TableBorderSpacing Spacing, IReadOnlyList<TableRowLayout> DirectRows,
            IReadOnlyList<TableGroupLayout> Groups, IReadOnlyList<TableColumnLayout> ColumnDescriptors,
            IReadOnlyList<TableColumnRange> ColumnRanges, IReadOnlyList<TableColumnRange> ColumnGroups,
            TableRowLayout? FirstParticipatingRow, int ColumnCount, int ParticipatingRows,
            double RowWidth, double AvailableColumnsWidth);

        internal static double Calculate(UiRoot root, Node container, double? fixedHeight,
            ITableChildLayout childLayout, Action<int> chargeLayoutWork,
            Dictionary<UiElement, (UiElement Table, LogicalBounds Bounds)> pendingColumnGeometry)
        {
            TableStructure structure = ReadTableStructure(root, container, fixedHeight, chargeLayoutWork);
            double[] columnWidths;
            if (structure.ColumnCount == 0) columnWidths = [];
            else if (structure.Mode == TableLayoutMode.Auto)
                columnWidths = CalculateAutoTableColumnWidths(root, structure, childLayout, chargeLayoutWork);
            else columnWidths = CalculateFixedTableColumnWidths(root, structure, chargeLayoutWork);

            return BuildAndPlaceTableRows(container, structure, columnWidths, childLayout,
                chargeLayoutWork, pendingColumnGeometry);
        }

        private static double[] CalculateAutoTableColumnWidths(UiRoot root, TableStructure structure,
            ITableChildLayout childLayout, Action<int> chargeLayoutWork)
        {
            UiElement table = structure.Table;
            IReadOnlyList<TableRowLayout> directRows = structure.DirectRows;
            IReadOnlyList<TableGroupLayout> groups = structure.Groups;
            IReadOnlyList<TableColumnLayout> descriptors = structure.ColumnDescriptors;
            int columns = structure.ColumnCount;
            double horizontalSpacing = structure.Spacing.Horizontal;
            double availableColumnsWidth = structure.AvailableColumnsWidth;
            if (columns > MaximumElements)
                throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
            IEnumerable<TableRowLayout> AllRows()
            {
                foreach (TableRowLayout row in directRows)
                {
                    chargeLayoutWork(1);
                    yield return row;
                }
                foreach (TableGroupLayout group in groups)
                {
                    chargeLayoutWork(1);
                    foreach (TableRowLayout row in group.Rows)
                    {
                        chargeLayoutWork(1);
                        yield return row;
                    }
                }
            }

            int cellCount = 0;
            // Reject oversized table input before requesting intrinsic cell measurements.
            foreach (TableRowLayout row in AllRows())
            {
                int rowCellCount = row.Cells.Count;
                int remainingCells = MaximumElements - cellCount;
                // Charge through the first disallowed cell, as in the individual cell check.
                chargeLayoutWork(Math.Min(rowCellCount, remainingCells + 1));
                if (rowCellCount > remainingCells)
                    throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                cellCount += rowCellCount;
            }
            var minimum = new double[columns];
            var preferred = new double[columns];
            List<(int Start, int End, double Minimum, double Preferred, int Ordinal)>? spans = null;
            int ordinal = 0;
            foreach (TableRowLayout row in AllRows())
            foreach (TableCellLayout cell in row.Cells)
            {
                chargeLayoutWork(1);
                int start = cell.StartColumn, end = start + cell.ColumnSpan;
                Edges edges = Padding(cell.Element) + Border(cell.Element);
                (double Min, double Max) intrinsic = childLayout.MeasureTrackIntrinsic(cell.Element);
                double minRequirement = Finite(intrinsic.Min + edges.Horizontal);
                double preferredRequirement = Finite(intrinsic.Max + edges.Horizontal);
                LayoutLength cellWidth = Get(cell.Element, LayoutProperties.Width);
                if (!cellWidth.IsAuto)
                {
                    double resolved = ResolveDefiniteLength(root, cell.Element, LayoutProperties.Width,
                        cellWidth.Kind == LayoutLengthKind.Percentage ? availableColumnsWidth : null)!.Value;
                    double widthRequirement = Get(cell.Element, LayoutProperties.BoxSizing) == LayoutBoxSizing.ContentBox
                        ? Finite(resolved + edges.Horizontal)
                        : Math.Max(resolved, edges.Horizontal);
                    minRequirement = Math.Max(minRequirement, widthRequirement);
                    preferredRequirement = Math.Max(preferredRequirement, widthRequirement);
                }
                preferredRequirement = Math.Max(minRequirement, preferredRequirement);
                double internalSpacing = horizontalSpacing * (cell.ColumnSpan - 1d);
                if (!double.IsFinite(internalSpacing))
                    throw Error(cell.Element, "border-spacing", "Cell span spacing exceeds the supported table width.");
                minRequirement = Math.Max(0, Finite(minRequirement - internalSpacing));
                preferredRequirement = Math.Max(minRequirement, Math.Max(0, Finite(preferredRequirement - internalSpacing)));
                int sourceOrdinal = ordinal++;
                if (cell.ColumnSpan == 1)
                {
                    minimum[start] = Math.Max(minimum[start], minRequirement);
                    preferred[start] = Math.Max(preferred[start], preferredRequirement);
                }
                else (spans ??= []).Add((start, end, minRequirement, preferredRequirement, sourceOrdinal));
            }

            for (int index = 0; index < descriptors.Count; index++)
            {
                chargeLayoutWork(1);
                TableColumnLayout descriptor = descriptors[index];
                LayoutLength hint = descriptor.Width;
                if (hint.IsAuto) continue;
                double resolved = ResolveDefiniteLength(root, descriptor.Element!, LayoutProperties.Width,
                    hint.Kind == LayoutLengthKind.Percentage ? availableColumnsWidth : null)!.Value;
                double floor = Math.Max(0, resolved);
                minimum[index] = Math.Max(minimum[index], floor);
                preferred[index] = Math.Max(preferred[index], minimum[index]);
            }
            try
            {
                spans?.Sort((left, right) =>
                {
                    chargeLayoutWork(1);
                    int order = (left.End - left.Start).CompareTo(right.End - right.Start);
                    if (order != 0) return order;
                    order = left.Start.CompareTo(right.Start);
                    if (order != 0) return order;
                    order = right.Minimum.CompareTo(left.Minimum);
                    if (order != 0) return order;
                    order = right.Preferred.CompareTo(left.Preferred);
                    return order != 0 ? order : left.Ordinal.CompareTo(right.Ordinal);
                });
            }
            catch (InvalidOperationException exception) when (exception.InnerException is InvalidOperationException)
            { throw new InvalidOperationException("The UI tree exceeds the layout resource limits."); }
            DistributeSpans(minimum, usePreferred: false);
            for (int index = 0; index < columns; index++)
            {
                chargeLayoutWork(1);
                preferred[index] = Math.Max(preferred[index], minimum[index]);
            }
            DistributeSpans(preferred, usePreferred: true);

            void DistributeSpans(double[] tracks, bool usePreferred)
            {
                if (spans is null) return;
                int previousStart = -1, previousEnd = -1;
                double covered = 0;
                foreach (var span in spans)
                {
                    chargeLayoutWork(1);
                    bool sameRange = span.Start == previousStart && span.End == previousEnd;
                    covered = DistributeTableTrackDeficit(tracks, span.Start, span.End,
                        usePreferred ? span.Preferred : span.Minimum, sameRange ? covered : null, chargeLayoutWork);
                    previousStart = span.Start;
                    previousEnd = span.End;
                }
            }

            double low = SumTableTracks(minimum, chargeLayoutWork);
            double high = 0;
            int lastPositive = -1;
            for (int index = 0; index < columns; index++)
            {
                chargeLayoutWork(1);
                high = Finite(high + preferred[index]);
                if (preferred[index] > 0)
                {
                    lastPositive = index;
                }
            }
            if (low > availableColumnsWidth)
                throw Error(table, "width", "Table cell and column minimum width requirements exceed the available column width.");
            if (availableColumnsWidth == low)
            {
                // The minimum copy and its first reconciliation sum would reproduce low exactly.
                chargeLayoutWork(columns);
                chargeLayoutWork(columns);
                return minimum;
            }
            var widths = new double[columns];
            bool interpolating = availableColumnsWidth <= high;
            if (interpolating)
            {
                double range = high - low;
                double amount = Finite(availableColumnsWidth - low);
                double remaining = amount;
                int lastEligible = -1;
                for (int index = 0; index < columns; index++)
                {
                    chargeLayoutWork(1);
                    if (preferred[index] > minimum[index]) lastEligible = index;
                }
                for (int index = 0; index < columns; index++)
                {
                    chargeLayoutWork(1);
                    double headroom = Finite(preferred[index] - minimum[index]);
                    if (headroom <= 0)
                    {
                        widths[index] = minimum[index];
                        continue;
                    }
                    double addition = index == lastEligible
                        ? Math.Min(headroom, remaining)
                        : Math.Min(Math.Min(headroom, remaining), Finite(amount * (headroom / range)));
                    widths[index] = Finite(minimum[index] + addition);
                    remaining = Math.Max(0, Finite(remaining - (widths[index] - minimum[index])));
                }
            }
            else
            {
                double surplus = Finite(availableColumnsWidth - high);
                // Nonnegative preferred tracks already supplied the weight and last positive index.
                chargeLayoutWork(columns);
                double weight = lastPositive >= 0 ? high : columns;
                double remaining = surplus;
                int lastEligible = lastPositive >= 0 ? lastPositive : columns - 1;
                if (lastPositive >= 0) chargeLayoutWork(columns);
                for (int index = 0; index < columns; index++)
                {
                    chargeLayoutWork(1);
                    double trackWeight = lastPositive >= 0 ? preferred[index] : 1;
                    double addition = trackWeight <= 0 ? 0 : index == lastEligible
                        ? remaining
                        : Math.Min(remaining, Finite(surplus * (trackWeight / weight)));
                    widths[index] = Finite(preferred[index] + addition);
                    remaining = Math.Max(0, Finite(remaining - addition));
                }
            }
            ReconcileTableTrackTotal(widths, minimum, preferred, availableColumnsWidth, interpolating, lastPositive >= 0, chargeLayoutWork);
            return widths;
        }

        private static double DistributeTableTrackDeficit(double[] tracks, int start, int end,
            double requirement, double? previousExtent, Action<int> chargeLayoutWork)
        {
            double covered = 0;
            if (previousExtent is double extent)
            {
                chargeLayoutWork(end - start);
                covered = extent;
            }
            else
                for (int index = start; index < end; index++)
                {
                    chargeLayoutWork(1);
                    covered = Finite(covered + tracks[index]);
                }
            if (covered >= requirement) return covered;
            double deficit = Finite(requirement - covered);
            double share = Finite(deficit / (end - start));
            double remaining = deficit;
            for (int index = start; index < end; index++)
            {
                chargeLayoutWork(1);
                double addition = index == end - 1 ? remaining : Math.Min(share, remaining);
                double old = tracks[index];
                tracks[index] = Finite(old + addition);
                remaining = Math.Max(0, Finite(remaining - (tracks[index] - old)));
            }
            // Only the final track can change during residual correction.
            int last = end - 1;
            double prefix = 0;
            for (int index = start; index < last; index++)
            {
                chargeLayoutWork(1);
                prefix = Finite(prefix + tracks[index]);
            }
            chargeLayoutWork(1);
            covered = Finite(prefix + tracks[last]);
            while (covered < requirement)
            {
                chargeLayoutWork(1);
                double residual = Finite(requirement - covered);
                double old = tracks[last];
                double corrected = Finite(old + residual);
                if (corrected <= old) corrected = Math.BitIncrement(old);
                tracks[last] = corrected;
                chargeLayoutWork(end - start);
                covered = Finite(prefix + tracks[last]);
            }
            return covered;
        }

        private static double SumTableTracks(double[] tracks, Action<int> chargeLayoutWork)
        {
            double total = 0;
            foreach (double track in tracks)
            {
                chargeLayoutWork(1);
                total = Finite(total + track);
            }
            return total;
        }

        private static void ReconcileTableTrackTotal(double[] widths, double[] minimum, double[] preferred, double target,
            bool interpolating, bool hasPositivePreferred, Action<int> chargeLayoutWork)
        {
            double total = SumTableTracks(widths, chargeLayoutWork);
            while (total != target)
            {
                double residual = Finite(target - total);
                bool growing = residual > 0;
                int lastEligible = -1;
                for (int index = widths.Length - 1; index >= 0; index--)
                {
                    chargeLayoutWork(1);
                    bool eligible;
                    if (growing && interpolating)
                    {
                        eligible = widths[index] < preferred[index];
                    }
                    else if (growing)
                    {
                        eligible = !hasPositivePreferred || preferred[index] > 0;
                    }
                    else
                    {
                        eligible = widths[index] > minimum[index];
                    }

                    if (!eligible) continue;
                    lastEligible = index;
                    break;
                }
                if (lastEligible < 0) return;

                double old = widths[lastEligible];
                double limit;
                if (growing && interpolating)
                {
                    limit = preferred[lastEligible];
                }
                else if (growing)
                {
                    limit = double.PositiveInfinity;
                }
                else
                {
                    limit = minimum[lastEligible];
                }

                double candidate = Finite(old + residual);
                if (growing)
                {
                    if (candidate > limit) candidate = limit;
                    if (candidate <= old)
                    {
                        candidate = Math.BitIncrement(old);
                        if (candidate > limit) return;
                    }
                }
                else
                {
                    if (candidate < limit) candidate = limit;
                    if (candidate >= old)
                    {
                        candidate = Math.BitDecrement(old);
                        if (candidate < limit) return;
                    }
                }
                if (candidate == old) return;

                widths[lastEligible] = candidate;
                double candidateTotal = SumTableTracks(widths, chargeLayoutWork);
                double currentDistance = Math.Abs(target - total);
                double candidateDistance = Math.Abs(target - candidateTotal);
                bool closer = candidateDistance < currentDistance;
                bool equalDistance = candidateDistance == currentDistance;
                bool movesFromOverfullToWithinWidth = candidateTotal <= target && total > target;
                bool tiedWithinWidth = equalDistance && movesFromOverfullToWithinWidth;
                bool reachesLimitWithoutChangingTotal = candidate == limit && candidateTotal == total;
                if (closer || tiedWithinWidth || reachesLimitWithoutChangingTotal)
                {
                    total = candidateTotal;
                    continue;
                }

                widths[lastEligible] = old;
                return;
            }
        }

        private static double[] CalculateFixedTableColumnWidths(UiRoot root, TableStructure structure,
            Action<int> chargeLayoutWork)
        {
            UiElement table = structure.Table;
            TableRowLayout? firstParticipatingRow = structure.FirstParticipatingRow;
            IReadOnlyList<TableColumnLayout> columnDescriptors = structure.ColumnDescriptors;
            int columns = structure.ColumnCount;
            double horizontalSpacing = structure.Spacing.Horizontal;
            double availableColumnsWidth = structure.AvailableColumnsWidth;
            var columnWidths = new double[columns];
            var hintKinds = new TableColumnHint[columns];
            if (firstParticipatingRow is not null)
            {
                foreach (TableCellLayout cellHint in firstParticipatingRow.Cells)
                {
                    chargeLayoutWork(1);
                    LayoutLength cellWidth = Get(cellHint.Element, LayoutProperties.Width);
                    if (cellWidth.IsAuto) continue;
                    bool allTracksOverridden = true;
                    int spanEnd = cellHint.StartColumn + cellHint.ColumnSpan;
                    for (int index = cellHint.StartColumn; index < spanEnd; index++)
                    {
                        chargeLayoutWork(1);
                        if (index >= columnDescriptors.Count || columnDescriptors[index].Width.IsAuto)
                        {
                            allTracksOverridden = false;
                            break;
                        }
                    }
                    if (allTracksOverridden) continue;

                    bool percentage = cellWidth.Kind == LayoutLengthKind.Percentage;
                    double totalContribution;
                    if (percentage)
                    {
                        totalContribution = ResolveDefiniteLength(root, cellHint.Element, LayoutProperties.Width,
                            availableColumnsWidth)!.Value;
                    }
                    else
                    {
                        double resolved = ResolveDefiniteLength(root, cellHint.Element, LayoutProperties.Width, null)!.Value;
                        Edges edges = Padding(cellHint.Element) + Border(cellHint.Element);
                        double borderWidth = Get(cellHint.Element, LayoutProperties.BoxSizing) == LayoutBoxSizing.ContentBox
                            ? Finite(resolved + edges.Horizontal)
                            : Math.Max(resolved, edges.Horizontal);
                        totalContribution = Math.Max(0, Finite(borderWidth - horizontalSpacing * (cellHint.ColumnSpan - 1)));
                    }

                    double contribution = Finite(totalContribution / cellHint.ColumnSpan);
                    double assignedContribution = 0;
                    int lastColumn = spanEnd - 1;
                    TableColumnHint hintKind = percentage ? TableColumnHint.Percentage : TableColumnHint.Length;
                    for (int index = cellHint.StartColumn; index < spanEnd; index++)
                    {
                        chargeLayoutWork(1);
                        double trackContribution = index == lastColumn
                            ? Finite(totalContribution - assignedContribution)
                            : contribution;
                        columnWidths[index] = trackContribution;
                        hintKinds[index] = hintKind;
                        assignedContribution = Finite(assignedContribution + trackContribution);
                    }
                }
            }

            int autoColumnCount = 0;
            int lastAutoColumn = -1;
            for (int index = 0; index < columns; index++)
            {
                chargeLayoutWork(1);
                if (index < columnDescriptors.Count && columnDescriptors[index] is { Width.IsAuto: false } descriptor)
                {
                    LayoutLength hint = descriptor.Width;
                    bool percentage = hint.Kind == LayoutLengthKind.Percentage;
                    columnWidths[index] = ResolveDefiniteLength(root, descriptor.Element!, LayoutProperties.Width,
                        percentage ? availableColumnsWidth : null)!.Value;
                    hintKinds[index] = percentage ? TableColumnHint.Percentage : TableColumnHint.Length;
                }

                if (hintKinds[index] != TableColumnHint.Auto) continue;
                autoColumnCount++;
                lastAutoColumn = index;
            }

            double hintedWidth = 0;
            for (int index = 0; index < columns; index++)
            {
                chargeLayoutWork(1);
                if (columnWidths[index] > availableColumnsWidth - hintedWidth)
                    throw Error(table, "width", "Table column width hints exceed the available table column width.");
                hintedWidth += columnWidths[index];
            }

            double remainingWidth = Finite(availableColumnsWidth - hintedWidth);
            if (autoColumnCount > 0)
            {
                double share = Finite(remainingWidth / autoColumnCount);
                double assigned = 0;
                for (int index = 0; index <= lastAutoColumn; index++)
                {
                    if (hintKinds[index] != TableColumnHint.Auto) continue;
                    chargeLayoutWork(1);
                    double columnShare = index == lastAutoColumn ? Finite(remainingWidth - assigned) : share;
                    columnWidths[index] = columnShare;
                    assigned = Finite(assigned + columnShare);
                }
                return columnWidths;
            }

            if (remainingWidth <= 0) return columnWidths;

            double weight = 0;
            for (int index = 0; index < columns; index++)
            {
                chargeLayoutWork(1);
                if (hintKinds[index] == TableColumnHint.Length) weight = Finite(weight + columnWidths[index]);
            }

            FixedTableDistribution distribution = FixedTableDistribution.Length;
            if (weight == 0)
            {
                distribution = FixedTableDistribution.Percentage;
                for (int index = 0; index < columns; index++)
                {
                    chargeLayoutWork(1);
                    if (hintKinds[index] == TableColumnHint.Percentage) weight = Finite(weight + columnWidths[index]);
                }
            }
            if (weight == 0)
            {
                distribution = FixedTableDistribution.Equal;
                weight = columns;
            }

            double assignedRemainder = 0;
            int lastWeightedColumn = -1;
            for (int index = 0; index < columns; index++)
            {
                chargeLayoutWork(1);
                double trackWeight = distribution switch
                {
                    FixedTableDistribution.Length when hintKinds[index] == TableColumnHint.Length => columnWidths[index],
                    FixedTableDistribution.Percentage when hintKinds[index] == TableColumnHint.Percentage => columnWidths[index],
                    FixedTableDistribution.Equal => 1,
                    _ => 0
                };
                if (trackWeight > 0) lastWeightedColumn = index;
                double share = Finite(remainingWidth * (trackWeight / weight));
                columnWidths[index] = Finite(columnWidths[index] + share);
                assignedRemainder = Finite(assignedRemainder + share);
            }
            if (lastWeightedColumn >= 0)
                columnWidths[lastWeightedColumn] = Finite(columnWidths[lastWeightedColumn] + (remainingWidth - assignedRemainder));
            return columnWidths;
        }


        private static TableStructure ReadTableStructure(UiRoot root, Node container,
            double? fixedHeight, Action<int> chargeLayoutWork)
        {
            UiElement table = container.Element;
            LayoutLength width = Get(table, LayoutProperties.Width);
            TableLayoutMode tableLayout = Get(table, LayoutProperties.TableLayout);
            if (table is Control || ReferenceEquals(table, root) || Get(table, LayoutProperties.Position) != PositionMode.Static ||
                Get(table, LayoutProperties.OverflowX) != OverflowMode.Visible || Get(table, LayoutProperties.OverflowY) != OverflowMode.Visible)
                throw Error(table, "display", "A table requires an ordinary, non-root, static container with visible overflow.");
            if (tableLayout is not (TableLayoutMode.Fixed or TableLayoutMode.Auto))
                throw Error(table, "table-layout", "The table layout mode is unsupported.");
            if (width.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Percentage) || width.Value <= 0 || container.Width <= 0)
                throw Error(table, "width", "A table requires an explicit positive width with a definite percentage basis.");
            if (!Get(table, LayoutProperties.Height).IsAuto || fixedHeight.HasValue || !Get(table, LayoutProperties.MinWidth).IsAuto ||
                !Get(table, LayoutProperties.MinHeight).IsAuto || Get(table, LayoutProperties.MaxWidth).Kind != LayoutLengthKind.None ||
                Get(table, LayoutProperties.MaxHeight).Kind != LayoutLengthKind.None)
                throw Error(table, "height", "Tables require auto height and default minimum and maximum dimensions.");
            if (Get(table, LayoutProperties.BorderCollapse) != TableBorderCollapse.Separate)
                throw Error(table, "border-collapse", "Only separate table borders are supported.");
            TableBorderSpacing spacing = Get(table, LayoutProperties.BorderSpacing);
            if (!double.IsFinite(spacing.Horizontal) || !double.IsFinite(spacing.Vertical) || spacing.Horizontal < 0 || spacing.Vertical < 0)
                throw Error(table, "border-spacing", "Table border spacing must be finite and non-negative.");

            var directRows = new List<TableRowLayout>();
            var groups = new List<TableGroupLayout>();
            var columnDescriptors = new List<TableColumnLayout>();
            var columnRanges = new List<TableColumnRange>();
            var columnGroups = new List<TableColumnRange>();
            bool sawDirectRows = false, sawGroups = false, sawHeader = false, sawBody = false, sawFooter = false;
            int columnCount = -1;
            foreach (UiNode childNode in table.InternalChildren)
            {
                chargeLayoutWork(1);
                if (childNode is UiText text)
                {
                    if (!Whitespace(text.Text)) throw Error(table, "children", "A table accepts only formatting whitespace between row structures.");
                    continue;
                }
                if (childNode is not UiElement child) throw Error(table, "children", "A table accepts only column groups, rows, row groups and formatting whitespace.");
                LayoutDisplay display = child.StoredDisplay;
                if (display == LayoutDisplay.None) continue;
                if (display == LayoutDisplay.TableColumnGroup)
                {
                    if (sawDirectRows || sawGroups)
                        throw Error(child, "display", "Column groups must precede table rows and row groups.");
                    ValidateTableSurface(child, allowWidthHint: true);
                    if (!Get(child, LayoutProperties.Width).IsAuto)
                        throw Error(child, "width", "Table column groups require auto width.");
                    int firstColumn = columnDescriptors.Count;
                    bool hasColumns = false;
                    foreach (UiNode columnNode in child.InternalChildren)
                    {
                        chargeLayoutWork(1);
                        if (columnNode is UiText columnText)
                        {
                            if (!Whitespace(columnText.Text)) throw Error(child, "children", "A column group accepts only columns and formatting whitespace.");
                            continue;
                        }
                        if (columnNode is not UiElement column) throw Error(child, "children", "A column group accepts only columns and formatting whitespace.");
                        LayoutDisplay columnDisplay = column.StoredDisplay;
                        if (columnDisplay == LayoutDisplay.None) continue;
                        if (columnDisplay != LayoutDisplay.TableColumn)
                            throw Error(column, "display", "Column groups may contain only table columns.");
                        ValidateTableSurface(column, allowWidthHint: true);
                        foreach (UiNode content in column.InternalChildren)
                        {
                            chargeLayoutWork(1);
                            if (content is UiText childText && Whitespace(childText.Text)) continue;
                            throw Error(column, "children", "Table columns cannot contain elements or meaningful text.");
                        }
                        LayoutLength columnWidth = Get(column, LayoutProperties.Width);
                        if (columnWidth.Kind != LayoutLengthKind.Auto &&
                            (columnWidth.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Percentage) ||
                             !double.IsFinite(columnWidth.Value) || columnWidth.Value < 0))
                            throw Error(column, "width", "Table column widths must be auto or a finite non-negative pixel, em, rem or percentage value.");
                        int span = column.TableColumnSpan;
                        AddColumnDescriptors(column, columnWidth, span);
                        columnRanges.Add(new(column, columnDescriptors.Count - span, span));
                        hasColumns = true;
                    }
                    if (!hasColumns)
                        AddColumnDescriptors(null, LayoutLength.Auto, child.TableColumnSpan);
                    columnGroups.Add(new(child, firstColumn, columnDescriptors.Count - firstColumn));
                    continue;
                }
                if (display == LayoutDisplay.TableRow)
                {
                    if (sawGroups) throw Error(child, "display", "A table cannot mix direct rows with row groups.");
                    sawDirectRows = true;
                    directRows.Add(ReadTableRow(child));
                    continue;
                }
                if (display is not (LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup))
                    throw Error(child, "children", "A table accepts only column groups, direct rows or table row groups.");
                if (sawDirectRows) throw Error(child, "display", "A table cannot mix direct rows with row groups.");
                sawGroups = true;
                switch (display)
                {
                    case LayoutDisplay.TableHeaderGroup:
                        if (sawHeader || sawBody || sawFooter) throw Error(child, "display", "A table header group must appear once before body and footer groups.");
                        sawHeader = true;
                        break;
                    case LayoutDisplay.TableRowGroup:
                        if (sawFooter) throw Error(child, "display", "Body row groups must precede the optional footer group.");
                        sawBody = true;
                        break;
                    case LayoutDisplay.TableFooterGroup:
                        if (sawFooter) throw Error(child, "display", "A table can have only one footer group.");
                        sawFooter = true;
                        break;
                }
                ValidateTableSurface(child);
                groups.Add(new(child, ReadTableRows(child)));
            }

            int participatingRows = directRows.Count + groups.Sum(group => group.Rows.Count);
            TableRowLayout? firstParticipatingRow = directRows.FirstOrDefault();
            if (firstParticipatingRow is null)
            {
                foreach (TableGroupLayout group in groups)
                {
                    chargeLayoutWork(1);
                    if (group.Rows.Count == 0) continue;
                    firstParticipatingRow = group.Rows[0];
                    break;
                }
            }
            if (firstParticipatingRow is not null)
            {
                columnCount = 0;
                foreach (TableCellLayout cell in firstParticipatingRow.Cells)
                {
                    chargeLayoutWork(1);
                    if (cell.ColumnSpan > MaximumElements - columnCount)
                        throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                    columnCount += cell.ColumnSpan;
                }
                if (columnCount <= 0)
                    throw Error(firstParticipatingRow.Element, "children", "The first participating table row must establish a positive column count.");
                if (columnCount > MaximumElements)
                    throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                var occupiedUntil = new int[columnCount];
                if (directRows.Count > 0) MapRows(directRows, occupiedUntil, 0);
                int groupStart = 0;
                foreach (TableGroupLayout group in groups)
                {
                    MapRows(group.Rows, occupiedUntil, groupStart);
                    groupStart += group.Rows.Count;
                }
            }
            int columns = Math.Max(0, columnCount);
            if (columnDescriptors.Count > columns)
                throw Error(table, "children", "Column descriptors cannot exceed the participating row cell count.");
            double rowWidth = container.Width;
            double availableColumnsWidth = 0;
            if (columns > 0)
            {
                double occupiedSpacing = spacing.Horizontal * (columns + 1d);
                if (!double.IsFinite(occupiedSpacing) || occupiedSpacing > container.Width)
                    throw Error(table, "border-spacing", "Horizontal border spacing leaves insufficient width for the table columns.");
                availableColumnsWidth = Finite(container.Width - occupiedSpacing);
                rowWidth = Finite(container.Width - 2 * spacing.Horizontal);
            }
            return new(table, tableLayout, spacing, directRows, groups, columnDescriptors, columnRanges,
                columnGroups, firstParticipatingRow, columns, participatingRows, rowWidth, availableColumnsWidth);

            void AddColumnDescriptors(UiElement? element, LayoutLength columnWidth, int span)
            {
                if (span > MaximumElements - columnDescriptors.Count)
                    throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                var descriptor = new TableColumnLayout(element, columnWidth);
                for (int index = 0; index < span; index++)
                {
                    chargeLayoutWork(1);
                    columnDescriptors.Add(descriptor);
                }
            }

            void MapRows(IReadOnlyList<TableRowLayout> rows, int[] occupiedUntil, int groupStart)
            {
                int fullWidthEndRow = 0;
                for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                {
                    TableRowLayout row = rows[rowIndex];
                    int absoluteRow = groupStart + rowIndex;
                    int cursor = 0;
                    foreach (TableCellLayout cell in row.Cells)
                    {
                        chargeLayoutWork(1);
                        while (cursor < columnCount && occupiedUntil[cursor] > absoluteRow)
                        {
                            chargeLayoutWork(1);
                            cursor++;
                        }
                        if (cell.ColumnSpan > columnCount - cursor)
                            throw Error(cell.Element, "children", "Table cells exceed the established table column count.");
                        int endColumn = cursor + cell.ColumnSpan;
                        for (int column = cursor; column < endColumn; column++)
                        {
                            chargeLayoutWork(1);
                            if (occupiedUntil[column] > absoluteRow)
                                throw Error(cell.Element, "children", "A table cell overlaps a column occupied by an earlier row span.");
                        }
                        int effectiveSpan = Math.Min(cell.RequestedRowSpan, rows.Count - rowIndex);
                        int endRow = rowIndex + effectiveSpan;
                        int absoluteEndRow = groupStart + endRow;
                        for (int column = cursor; column < endColumn; column++)
                        {
                            chargeLayoutWork(1);
                            occupiedUntil[column] = absoluteEndRow;
                        }
                        if (cell.ColumnSpan == columnCount) fullWidthEndRow = endRow;
                        cell.StartColumn = cursor;
                        cell.EffectiveRowSpan = effectiveSpan;
                        cursor = endColumn;
                    }
                    // Skipped and marked slots cover the prefix. A full-width span also covers subsequent empty rows.
                    int coveredColumns = row.Cells.Count == 0 && rowIndex < fullWidthEndRow ? columnCount : cursor;
                    chargeLayoutWork(coveredColumns);
                    for (int column = coveredColumns; column < columnCount; column++)
                    {
                        chargeLayoutWork(1);
                        if (occupiedUntil[column] <= absoluteRow)
                            throw Error(row.Element, "children", "Every participating table row must occupy the same positive column count.");
                    }
                }
            }

            IReadOnlyList<TableRowLayout> ReadTableRows(UiElement parent)
            {
                var rows = new List<TableRowLayout>();
                foreach (UiNode rowNode in parent.InternalChildren)
                {
                    chargeLayoutWork(1);
                    if (rowNode is UiText text)
                    {
                        if (!Whitespace(text.Text)) throw Error(parent, "children", "A table row group accepts only rows and formatting whitespace.");
                        continue;
                    }
                    if (rowNode is not UiElement row) throw Error(parent, "children", "A table row group accepts only rows and formatting whitespace.");
                    LayoutDisplay rowDisplay = row.StoredDisplay;
                    if (rowDisplay == LayoutDisplay.None) continue;
                    if (rowDisplay != LayoutDisplay.TableRow)
                        throw Error(row, "display", "Table row groups may contain only table rows.");
                    rows.Add(ReadTableRow(row));
                }
                return rows;
            }

            TableRowLayout ReadTableRow(UiElement row)
            {
                ValidateTableSurface(row);
                var cells = new List<TableCellLayout>();
                foreach (UiNode cellNode in row.InternalChildren)
                {
                    chargeLayoutWork(1);
                    if (cellNode is UiText text)
                    {
                        if (!Whitespace(text.Text)) throw Error(row, "children", "A table row accepts only cells and formatting whitespace.");
                        continue;
                    }
                    if (cellNode is not UiElement cell) throw Error(row, "children", "A table row accepts only cells and formatting whitespace.");
                    LayoutDisplay cellDisplay = cell.StoredDisplay;
                    if (cellDisplay == LayoutDisplay.None) continue;
                    if (cell is Control || cellDisplay != LayoutDisplay.TableCell)
                        throw Error(cell, "display", "A table row may contain only ordinary table cells.");
                    ValidateTableSurface(cell, allowBoxDecoration: true, allowEdges: true, allowWidthHint: true);
                    LayoutLength widthHint = Get(cell, LayoutProperties.Width);
                    if (widthHint.Kind != LayoutLengthKind.Auto &&
                        (widthHint.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Percentage) ||
                         !double.IsFinite(widthHint.Value) || widthHint.Value < 0))
                        throw Error(cell, "width", "Table cell widths must be auto or a finite non-negative pixel, em, rem or percentage value.");
                    TableVerticalAlign align = Get(cell, LayoutProperties.VerticalAlign);
                    if (align == TableVerticalAlign.Baseline)
                        throw Error(cell, "vertical-align", "Baseline table-cell alignment is unsupported; use top, middle or bottom.");
                    if (IsListTag(cell, "th"))
                        ValidateTableHeaderStyle(cell);
                    ValidateTableCellContent(cell, chargeLayoutWork);
                    int span = cell.TableColumnSpan;
                    if (span > MaximumElements)
                        throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                    int rowSpan = cell.TableRowSpan;
                    cells.Add(new(cell, -1, span, rowSpan));
                }
                return new(row, cells);
            }
        }

        private static double SumColumnRangeWidth(double[] columnWidths, double horizontalSpacing,
            int firstColumn, int columnSpan, Action<int> chargeLayoutWork)
        {
            double width = 0;
            int endColumn = firstColumn + columnSpan;
            for (int index = firstColumn; index < endColumn; index++)
            {
                chargeLayoutWork(1);
                width = Finite(width + columnWidths[index]);
                if (index + 1 < endColumn) width = Finite(width + horizontalSpacing);
            }
            return width;
        }

        private static double BuildAndPlaceTableRows(Node container, TableStructure structure,
            double[] columnWidths, ITableChildLayout childLayout, Action<int> chargeLayoutWork,
            Dictionary<UiElement, (UiElement Table, LogicalBounds Bounds)> pendingColumnGeometry)
        {
            UiElement table = structure.Table;
            TableBorderSpacing spacing = structure.Spacing;
            IReadOnlyList<TableRowLayout> directRows = structure.DirectRows;
            IReadOnlyList<TableGroupLayout> groups = structure.Groups;
            IReadOnlyList<TableColumnRange> columnRanges = structure.ColumnRanges;
            IReadOnlyList<TableColumnRange> columnGroups = structure.ColumnGroups;
            int participatingRows = structure.ParticipatingRows;
            bool sawGroups = groups.Count != 0;
            double rowWidth = structure.RowWidth;

            var columnStarts = new double[columnWidths.Length + 1];
            double trackX = spacing.Horizontal;
            for (int index = 0; index < columnWidths.Length; index++)
            {
                chargeLayoutWork(1);
                columnStarts[index] = trackX;
                trackX = Finite(trackX + columnWidths[index] + spacing.Horizontal);
            }
            columnStarts[columnWidths.Length] = trackX;

            var rowNodes = new Node[participatingRows];
            var rowHeights = new double[participatingRows];
            var cells = new List<(Node Node, TableVerticalAlign Align, int Start, int End)>();
            var constraints = new List<(int Start, int End, double Height, int Ordinal)>();
            bool[]? spanOrigins = null;
            int globalRow = 0, cellOrdinal = 0;
            void BuildRow(TableRowLayout row, int rowIndex)
            {
                chargeLayoutWork(1);
                var rowNode = new Node(row.Element, default, default, default) { Width = rowWidth };
                rowNodes[rowIndex] = rowNode;
                foreach (TableCellLayout rowCell in row.Cells)
                {
                    UiElement cellElement = rowCell.Element;
                    chargeLayoutWork(1);
                    Edges edges = Padding(cellElement) + Border(cellElement);
                    double columnWidth = SumColumnRangeWidth(columnWidths, spacing.Horizontal,
                            rowCell.StartColumn, rowCell.ColumnSpan, chargeLayoutWork);
                    if (edges.Horizontal > columnWidth)
                        throw Error(cellElement, "padding-left", "Cell padding and borders must fit within the fixed table column width.");
                    Node cell = childLayout.BuildCell(cellElement, columnWidth, columnWidth - edges.Horizontal);
                    cell.X = columnStarts[rowCell.StartColumn] - spacing.Horizontal;
                    cell.Y = 0;
                    rowNode.Children.Add(cell);
                    int endRow = rowIndex + rowCell.EffectiveRowSpan;
                    var align = Get(cellElement, LayoutProperties.VerticalAlign);
                    int ordinal = cellOrdinal++;
                    cells.Add((cell, align, rowIndex, endRow));
                    if (endRow == rowIndex + 1)
                        rowHeights[rowIndex] = Math.Max(rowHeights[rowIndex], cell.BorderHeight);
                    else
                    {
                        spanOrigins ??= new bool[participatingRows];
                        spanOrigins[rowIndex] = true;
                        constraints.Add((rowIndex, endRow, cell.BorderHeight, ordinal));
                    }
                }
            }

            BuildRows();
            ResolveRowSpans();
            AlignCells();
            double totalRowsHeight = SumRowHeights();
            double naturalHeight = participatingRows == 0
                ? 0
                : Finite(totalRowsHeight + spacing.Vertical * (participatingRows + 1d));

            PlaceRows();
            PublishColumnGeometry();
            return naturalHeight;

            void BuildRows()
            {
                if (sawGroups)
                {
                    foreach (TableGroupLayout group in groups)
                    {
                        chargeLayoutWork(1);
                        foreach (TableRowLayout row in group.Rows) BuildRow(row, globalRow++);
                    }
                }
                else
                {
                    foreach (TableRowLayout row in directRows)
                    {
                        BuildRow(row, globalRow++);
                    }
                }
            }

            void ResolveRowSpans()
            {
                try
                {
                    constraints.Sort((left, right) =>
                    {
                        chargeLayoutWork(1);
                        int order = left.End.CompareTo(right.End);
                        if (order != 0) return order;
                        order = right.Start.CompareTo(left.Start);
                        if (order != 0) return order;
                        order = right.Height.CompareTo(left.Height);
                        return order != 0 ? order : left.Ordinal.CompareTo(right.Ordinal);
                    });
                }
                catch (InvalidOperationException exception) when (exception.InnerException is InvalidOperationException)
                {
                    throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                }

                List<int>? recipients = null;
                foreach (var constraint in constraints)
                {
                    chargeLayoutWork(1);
                    double covered = SpanExtent(constraint.Start, constraint.End);
                    double deficit = Math.Max(0, Finite(constraint.Height - covered));
                    if (deficit <= 0) continue;
                    recipients?.Clear();
                    int lastRecipient = -1;
                    for (int row = constraint.Start + 1; row < constraint.End; row++)
                    {
                        chargeLayoutWork(1);
                        if (spanOrigins![row]) (recipients ??= []).Add(row);
                    }
                    if (recipients is { Count: > 0 })
                    {
                        lastRecipient = recipients[^1];
                        double share = deficit / recipients.Count, assigned = 0;
                        for (int index = 0; index < recipients.Count; index++)
                        {
                            chargeLayoutWork(1);
                            int row = recipients[index];
                            double add = index == recipients.Count - 1 ? Math.Max(0, deficit - assigned) : share;
                            rowHeights[row] = Finite(rowHeights[row] + add);
                            assigned = Finite(assigned + add);
                        }
                    }
                    else
                    {
                        double weight = 0;
                        int lastPositive = -1;
                        for (int row = constraint.Start; row < constraint.End; row++)
                        {
                            chargeLayoutWork(1);
                            if (rowHeights[row] > 0)
                            {
                                weight = Finite(weight + rowHeights[row]);
                                lastPositive = row;
                            }
                        }
                        if (weight > 0)
                        {
                            lastRecipient = lastPositive;
                            double assigned = 0;
                            for (int row = constraint.Start; row < constraint.End; row++)
                            {
                                chargeLayoutWork(1);
                                if (rowHeights[row] == 0) continue;
                                double add = row == lastPositive ? Math.Max(0, deficit - assigned) : deficit * (rowHeights[row] / weight);
                                rowHeights[row] = Finite(rowHeights[row] + add);
                                assigned = Finite(assigned + add);
                            }
                        }
                        else lastRecipient = constraint.End - 1;
                        if (weight == 0) rowHeights[lastRecipient] = Finite(rowHeights[lastRecipient] + deficit);
                    }
                    double reconciled = SpanExtent(constraint.Start, constraint.End);
                    while (reconciled < constraint.Height)
                    {
                        chargeLayoutWork(1);
                        double residual = Finite(constraint.Height - reconciled);
                        double oldHeight = rowHeights[lastRecipient];
                        double corrected = Finite(oldHeight + residual);
                        if (corrected <= oldHeight) corrected = Finite(Math.BitIncrement(oldHeight));
                        rowHeights[lastRecipient] = corrected;
                        reconciled = SpanExtent(constraint.Start, constraint.End);
                    }
                }
            }

            double SpanExtent(int start, int end)
            {
                double extent = 0;
                for (int row = start; row < end; row++)
                {
                    chargeLayoutWork(1);
                    extent = Finite(extent + rowHeights[row]);
                    if (row + 1 < end) extent = Finite(extent + spacing.Vertical);
                }
                return extent;
            }

            void AlignCells()
            {
                int previousStart = -1, previousEnd = -1;
                double alignmentExtent = 0;
                foreach (var item in cells)
                {
                    chargeLayoutWork(1);
                    // Row heights have settled. Reusing an extent still costs one work unit per covered row.
                    if (item.Start == previousStart && item.End == previousEnd)
                        chargeLayoutWork(item.End - item.Start);
                    else
                    {
                        alignmentExtent = SpanExtent(item.Start, item.End);
                        previousStart = item.Start;
                        previousEnd = item.End;
                    }
                    double spare = Math.Max(0, Finite(alignmentExtent - item.Node.BorderHeight));
                    switch (item.Align)
                    {
                        case TableVerticalAlign.Top:
                            item.Node.Padding = item.Node.Padding with { Bottom = Finite(item.Node.Padding.Bottom + spare) };
                            break;
                        case TableVerticalAlign.Middle:
                            double half = spare / 2;
                            item.Node.Padding = item.Node.Padding with { Top = Finite(item.Node.Padding.Top + half), Bottom = Finite(item.Node.Padding.Bottom + (spare - half)) };
                            break;
                        case TableVerticalAlign.Bottom:
                            item.Node.Padding = item.Node.Padding with { Top = Finite(item.Node.Padding.Top + spare) };
                            break;
                        default:
                            throw Error(item.Node.Element, "vertical-align", "Table cells require top, middle or bottom vertical alignment.");
                    }
                }
            }

            double SumRowHeights()
            {
                double totalRowsHeight = 0;
                foreach (double height in rowHeights)
                {
                    chargeLayoutWork(1);
                    totalRowsHeight = Finite(totalRowsHeight + height);
                }
                return totalRowsHeight;
            }

            void PlaceRows()
            {
                if (sawGroups)
                {
                    int offset = 0;
                    bool hasRowsBefore = false;
                    double tableY = spacing.Vertical;
                    foreach (TableGroupLayout group in groups)
                    {
                        chargeLayoutWork(1);
                        var groupNode = new Node(group.Element, default, default, default)
                        {
                            Width = participatingRows == 0 ? container.Width : rowWidth,
                            X = participatingRows == 0 ? 0 : spacing.Horizontal,
                            Y = participatingRows == 0 ? 0 : tableY
                        };
                        double groupHeight = 0, rowY = 0;
                        for (int index = 0; index < group.Rows.Count; index++)
                        {
                            chargeLayoutWork(1);
                            Node rowNode = rowNodes[offset++];
                            rowNode.Height = rowHeights[offset - 1];
                            rowNode.Y = rowY;
                            groupNode.Children.Add(rowNode);
                            groupHeight = Finite(groupHeight + rowNode.Height);
                            rowY = Finite(rowY + rowNode.Height + (index + 1 < group.Rows.Count ? spacing.Vertical : 0));
                        }
                        if (group.Rows.Count != 0)
                        {
                            if (hasRowsBefore) groupNode.Y = Finite(tableY + spacing.Vertical);
                            groupNode.Height = Finite(groupHeight + spacing.Vertical * Math.Max(0, group.Rows.Count - 1));
                            tableY = Finite(groupNode.Y + groupNode.Height);
                            hasRowsBefore = true;
                        }
                        container.Children.Add(groupNode);
                    }
                }
                else
                {
                    double rowY = spacing.Vertical;
                    for (int index = 0; index < directRows.Count; index++)
                    {
                        chargeLayoutWork(1);
                        Node rowNode = rowNodes[index];
                        rowNode.Height = rowHeights[index];
                        rowNode.Y = rowY;
                        rowNode.X = spacing.Horizontal;
                        container.Children.Add(rowNode);
                        rowY = Finite(rowY + rowNode.Height + spacing.Vertical);
                    }
                }
            }

            void PublishColumnGeometry()
            {
                double trackHeight = participatingRows == 0 ? 0 : Finite(totalRowsHeight + spacing.Vertical * (participatingRows - 1d));
                foreach (TableColumnRange range in columnRanges)
                {
                    RecordColumnGeometry(range);
                }
                foreach (TableColumnRange group in columnGroups)
                {
                    RecordColumnGeometry(group);
                }
                void RecordColumnGeometry(TableColumnRange range)
                {
                    chargeLayoutWork(1);
                    pendingColumnGeometry[range.Element] = (table, new(columnStarts[range.FirstColumn], spacing.Vertical,
                        SumColumnRangeWidth(columnWidths, spacing.Horizontal, range.FirstColumn,
                            range.ColumnCount, chargeLayoutWork), trackHeight));
                }
            }
        }

        private static void ValidateTableSurface(UiElement element, bool allowBoxDecoration = false,
            bool allowEdges = false, bool allowWidthHint = false)
        {
            if (element is Control || Get(element, LayoutProperties.Position) != PositionMode.Static ||
                Get(element, LayoutProperties.OverflowX) != OverflowMode.Visible || Get(element, LayoutProperties.OverflowY) != OverflowMode.Visible)
                throw Error(element, "display", "Table structures require ordinary static elements with visible overflow.");
            if (!allowBoxDecoration)
            {
                if (Get(element, StyleProperties.BackgroundImage) is not null)
                    throw Error(element, "background-image", "Table structures do not support background images.");
                ValidateTableStructureDecoration(element);
            }
            LayoutLength width = Get(element, LayoutProperties.Width);
            if (!(allowWidthHint || width.IsAuto) || !Get(element, LayoutProperties.Height).IsAuto ||
                !Get(element, LayoutProperties.MinWidth).IsAuto || !Get(element, LayoutProperties.MinHeight).IsAuto ||
                Get(element, LayoutProperties.MaxWidth).Kind != LayoutLengthKind.None || Get(element, LayoutProperties.MaxHeight).Kind != LayoutLengthKind.None)
                throw Error(element, "width", "Table rows, groups and cells require auto dimensions and default minimum and maximum sizes.");
            if (Margin(element) != default || !allowEdges && (Padding(element) != default || Border(element) != default))
                throw Error(element, "padding", "Table and row structures require zero edges; table cells require zero margins.");
        }

        private static void ValidateTableCellContent(UiElement cell, Action<int> chargeLayoutWork)
        {
            void Visit(UiElement element, bool root)
            {
                chargeLayoutWork(1);
                LayoutDisplay display = element.StoredDisplay;
                if (display == LayoutDisplay.None) return;
                if (Get(element, LayoutProperties.Position) != PositionMode.Static)
                    throw Error(element, "position", "Positioned descendants are unsupported inside table cells.");
                if (Get(element, LayoutProperties.OverflowX) == OverflowMode.Auto || Get(element, LayoutProperties.OverflowY) == OverflowMode.Auto)
                    throw Error(element, "overflow-y", "Overflow areas are unsupported inside table cells.");
                if (!root && display is LayoutDisplay.Table or LayoutDisplay.Flex or LayoutDisplay.Grid or LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or LayoutDisplay.TableRow or LayoutDisplay.TableCell or LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn)
                    throw Error(element, "display", "Nested tables, flex containers and grids are unsupported inside table cells.");
                foreach (UiElement child in element.InternalChildren.OfType<UiElement>()) Visit(child, false);
            }
            Visit(cell, true);
        }
    }

    private static class GridLayout
    {
        internal static double Calculate(UiRoot root, Node container, double? fixedHeight,
            double? containingHeight, bool naturalHeightOnly, IGridChildLayout childLayout,
            Action<int> chargeLayoutWork)
        {
            UiElement element = container.Element;
            if (element is Control || ReferenceEquals(element, root) || Get(element, LayoutProperties.Position) != PositionMode.Static)
                throw Error(element, "display", "Grid requires an ordinary non-root static container.");
            if (!double.IsFinite(container.Width)) throw Error(element, "width", "Grid requires a definite available width.");

            GridTrackList columns = Get(element, LayoutProperties.GridTemplateColumns);
            if (columns.Count == 0) throw Error(element, "grid-template-columns", "Grid requires explicit nonempty columns.");
            double columnGap = Get(element, LayoutProperties.ColumnGap);
            double rowGap = Get(element, LayoutProperties.RowGap);
            GridRepeatKind repeatKind = columns.RepeatKind;
            int columnCount = columns.Count;
            if (repeatKind is GridRepeatKind.AutoFill or GridRepeatKind.AutoFit)
            {
                GridTrack repeatedTrack = columns[0];
                double numerator = container.Width + columnGap;
                double denominator = repeatedTrack.MinimumPixels + columnGap;
                if (!double.IsFinite(numerator) || !double.IsFinite(denominator) || denominator <= 0)
                    throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                double repeatedCount = Math.Max(1, Math.Floor(numerator / denominator));
                if (!double.IsFinite(repeatedCount) || repeatedCount > MaximumGridColumns)
                    throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                columnCount = (int)repeatedCount;
            }
            else if (columnCount > MaximumGridColumns)
            {
                throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
            }

            GridTrack TrackAt(int column) => repeatKind == GridRepeatKind.None ? columns[column] : columns[0];
            bool[]? activeColumns = repeatKind == GridRepeatKind.AutoFit ? new bool[columnCount] : null;
            bool IsActiveColumn(int column) => activeColumns is null || activeColumns[column];
            double factorTotal = 0;
            var trackWidths = new double[columnCount];
            bool hasContentTrack = columns.Any(static track => track.Kind is
                GridTrackKind.MaxContent or GridTrackKind.MinContent or GridTrackKind.Auto);
            bool hasAutomaticFractionTrack = columns.Any(static track => track.Kind == GridTrackKind.Fraction);
            bool needsTrackContributions = hasContentTrack || hasAutomaticFractionTrack;
            double[] trackPreferredCaps = hasContentTrack ? new double[columnCount] : [];
            for (int index = 0; index < columnCount; index++)
            {
                GridTrack track = TrackAt(index);
                chargeLayoutWork(1);
                if (!double.IsFinite(track.Value) || track.Value < 0) throw Error(element, "grid-template-columns", "Grid track values must be finite and nonnegative.");
                if (track.Kind == GridTrackKind.Pixels) trackWidths[index] = track.Value;
                else if (IsFractional(track))
                {
                    if (activeColumns is null) factorTotal = Finite(factorTotal + track.Value);
                    if (track.Kind == GridTrackKind.MinMaxFraction) trackWidths[index] = track.MinimumPixels;
                }
                else if (track.Kind is not (GridTrackKind.MaxContent or GridTrackKind.MinContent or GridTrackKind.Auto))
                    throw Error(element, "grid-template-columns", "The Grid track kind is unsupported.");
            }
            double[] trackStarts = new double[columnCount + 1];
            var placements = new List<(UiElement Child, int Row, int Column, int Span)>();
            var eligible = new List<UiElement>();
            foreach (UiNode childNode in element.InternalChildren)
            {
                chargeLayoutWork(1);
                if (childNode is UiText text)
                {
                    if (!Whitespace(text.Text)) throw Error(element, "children", "Grid does not support meaningful anonymous text; use an explicit child element.");
                    continue;
                }
                if (childNode is not UiElement child) throw Error(element, "children", "Grid children must be elements and formatting whitespace.");
                LayoutDisplay childDisplay = child.StoredDisplay;
                if (childDisplay == LayoutDisplay.None) continue;
                if (Get(child, LayoutProperties.Position) != PositionMode.Static)
                    throw Error(child, "position", "Grid does not support positioned direct children.");
                if (child is not Control && (childDisplay is LayoutDisplay.Inline or LayoutDisplay.ListItem))
                    throw Error(child, "display", "Grid items must be ordinary blocks, controls, grids or supported flex action groups; inline/list items are unsupported.");
                if (childDisplay == LayoutDisplay.Flex && child is Control)
                    throw Error(child, "display", "A control cannot be a flex action group.");
                ValidateGridItemSize(child);
                GridPlacement start = Get(child, LayoutProperties.GridColumnStart);
                GridPlacement end = Get(child, LayoutProperties.GridColumnEnd);
                if (start.Kind is not (GridPlacementKind.Auto or GridPlacementKind.Line) ||
                    end.Kind is not (GridPlacementKind.Auto or GridPlacementKind.Span))
                    throw Error(child, start.Kind == GridPlacementKind.Span ? "grid-column-start" : "grid-column-end", "Grid column start accepts auto or a line; column end accepts auto or a span.");
                int span = end.Kind == GridPlacementKind.Span ? end.Value : 1;
                if (span > columnCount)
                    throw Error(child, "grid-column-end", "Grid spans cannot exceed the explicit column count.");
                int column = start.Kind == GridPlacementKind.Line ? start.Value - 1 : 0;
                if (start.Kind == GridPlacementKind.Line && (column < 0 || column >= columnCount || span <= 0 || span > columnCount - column))
                    throw Error(child, "grid-column-start", "Grid placement must fit within the explicit columns.");
                if (start.Kind == GridPlacementKind.Auto && span <= 0)
                    throw Error(child, "grid-column-end", "Grid placement must fit within the explicit columns.");
                eligible.Add(child);
            }

            long cursor = 0;
            int occupiedCount = 0;
            foreach (UiElement child in eligible.OrderBy(child => Get(child, LayoutProperties.Order)))
            {
                GridPlacement start = Get(child, LayoutProperties.GridColumnStart);
                GridPlacement end = Get(child, LayoutProperties.GridColumnEnd);
                int span = end.Kind == GridPlacementKind.Span ? end.Value : 1;
                int column = start.Kind == GridPlacementKind.Line ? start.Value - 1 : (int)(cursor % columnCount);
                int row = checked((int)Math.Max(0L, cursor / columnCount));
                if (start.Kind == GridPlacementKind.Auto && span > columnCount - column)
                {
                    row++;
                    column = 0;
                }
                while (true)
                {
                    chargeLayoutWork(1);
                    // Every earlier span ends at or before the cursor. An explicit line behind it wraps to the next row.
                    if ((long)row * columnCount + column >= cursor) break;
                    row++;
                }
                placements.Add((child, row, column, span));
                for (int col = column; col < column + span; col++)
                {
                    chargeLayoutWork(2);
                    if (++occupiedCount > MaximumElements) throw new InvalidOperationException("The UI tree exceeds the layout resource limits.");
                    if (activeColumns is not null) activeColumns[col] = true;
                }
                cursor = (long)row * columnCount + column + span;
            }

            int activeColumnCount = columnCount;
            if (activeColumns is not null)
            {
                activeColumnCount = 0;
                factorTotal = 0;
                for (int column = 0; column < columnCount; column++)
                {
                    chargeLayoutWork(1);
                    if (!activeColumns[column])
                    {
                        trackWidths[column] = 0;
                        continue;
                    }

                    activeColumnCount++;
                    GridTrack track = TrackAt(column);
                    if (IsFractional(track)) factorTotal = Finite(factorTotal + track.Value);
                }
            }

            double columnGaps = Finite(columnGap * Math.Max(0, activeColumnCount - 1));
            (double MinContent, double AutomaticMinimum, double Preferred)[] singleSpanContributions = needsTrackContributions
                ? new (double MinContent, double AutomaticMinimum, double Preferred)[columnCount]
                : [];
            if (needsTrackContributions)
            {
                foreach (var placement in placements)
                {
                    if (placement.Span != 1) continue;
                    GridTrackKind kind = TrackAt(placement.Column).Kind;
                    bool needsMinimumContent = kind == GridTrackKind.MinContent;
                    bool needsAutomaticMinimum = kind is GridTrackKind.MaxContent or GridTrackKind.MinContent or
                        GridTrackKind.Auto or GridTrackKind.Fraction;
                    bool needsPreferred = kind is GridTrackKind.MaxContent or GridTrackKind.Auto;
                    if (!needsMinimumContent && !needsAutomaticMinimum && !needsPreferred) continue;

                    chargeLayoutWork(1);
                    var contribution = MeasureGridContribution(placement.Child,
                        needsMinimumContent, needsAutomaticMinimum, needsPreferred);
                    var current = singleSpanContributions[placement.Column];
                    singleSpanContributions[placement.Column] =
                        (Math.Max(current.MinContent, contribution.MinContent),
                         Math.Max(current.AutomaticMinimum, contribution.AutomaticMinimum),
                         Math.Max(current.Preferred, contribution.Preferred));
                }
                for (int column = 0; column < columnCount; column++)
                {
                    GridTrackKind kind = TrackAt(column).Kind;
                    if (kind is not (GridTrackKind.MaxContent or GridTrackKind.MinContent or GridTrackKind.Auto or GridTrackKind.Fraction))
                        continue;
                    chargeLayoutWork(1);
                    var contribution = singleSpanContributions[column];
                    if (kind == GridTrackKind.MaxContent)
                        trackWidths[column] = trackPreferredCaps[column] = contribution.Preferred;
                    else if (kind == GridTrackKind.MinContent)
                        trackWidths[column] = trackPreferredCaps[column] = contribution.MinContent;
                    else if (kind == GridTrackKind.Auto)
                    {
                        trackWidths[column] = contribution.AutomaticMinimum;
                        trackPreferredCaps[column] = Math.Max(contribution.AutomaticMinimum, contribution.Preferred);
                    }
                    else trackWidths[column] = contribution.AutomaticMinimum;
                }
                if (hasContentTrack)
                {
                    var contentSpans = placements.Where(static placement => placement.Span > 1)
                        .GroupBy(static placement => placement.Span)
                        .OrderBy(static group => group.Key);
                    foreach (var spanGroup in contentSpans)
                    {
                        ApplyContentSpanGrowth(spanGroup, preferred: false);
                        ApplyContentSpanGrowth(spanGroup, preferred: true);
                    }
                }
                if (hasAutomaticFractionTrack)
                    ApplyExplicitFractionSpanFloors();
            }

            double availableForTracks = Math.Max(0, Finite(container.Width - columnGaps));
            double autoGrowth = Math.Max(0, Finite(availableForTracks - trackWidths.Sum()));
            if (hasContentTrack && autoGrowth > 0)
            {
                var autoTracks = Enumerable.Range(0, columnCount)
                    .Where(column => IsActiveColumn(column) && TrackAt(column).Kind == GridTrackKind.Auto && trackWidths[column] < trackPreferredCaps[column])
                    .OrderBy(column => trackPreferredCaps[column] - trackWidths[column])
                    .ToArray();
                foreach (int column in autoTracks) chargeLayoutWork(1);
                int activeAutoTracks = autoTracks.Length;
                foreach (int column in autoTracks)
                {
                    if (autoGrowth <= 0 || activeAutoTracks == 0) break;
                    double share = autoGrowth / activeAutoTracks;
                    double cap = trackPreferredCaps[column] - trackWidths[column];
                    double growth = Math.Min(share, cap);
                    trackWidths[column] = Finite(trackWidths[column] + growth);
                    autoGrowth = Math.Max(0, Finite(autoGrowth - growth));
                    activeAutoTracks--;
                }
            }

            double usedNonFractionWidth = 0;
            for (int column = 0; column < columnCount; column++)
            {
                if (!IsActiveColumn(column) || IsFractional(TrackAt(column))) continue;
                usedNonFractionWidth = Finite(usedNonFractionWidth + trackWidths[column]);
            }

            double flexibleSpace = Math.Max(0, Finite(availableForTracks - usedNonFractionWidth));
            double remainingFactor = factorTotal;
            bool hasPositiveFractionFloor = false;
            for (int column = 0; column < columnCount; column++)
            {
                if (IsActiveColumn(column) && IsFractional(TrackAt(column)) && trackWidths[column] > 0)
                    hasPositiveFractionFloor = true;
            }

            if (!hasPositiveFractionFloor)
            {
                double divisor = Math.Max(1, factorTotal);
                for (int column = 0; column < columnCount; column++)
                {
                    if (!IsActiveColumn(column)) continue;
                    GridTrack track = TrackAt(column);
                    if (!IsFractional(track)) continue;
                    double width = Math.Max(0, Finite(availableForTracks - usedNonFractionWidth)) *
                        (track.Value / divisor);
                    trackWidths[column] = Math.Max(trackWidths[column], Finite(width));
                }
            }
            else
            {
                bool[] frozenFractions = new bool[columnCount];
                var floorThresholds = new List<(double Threshold, int Column)>();
                for (int column = 0; column < columnCount; column++)
                {
                    if (!IsActiveColumn(column)) continue;
                    GridTrack track = TrackAt(column);
                    if (!IsFractional(track)) continue;
                    double floor = trackWidths[column];
                    double factor = track.Value;
                    if (floor <= 0) continue;
                    if (factor == 0)
                    {
                        frozenFractions[column] = true;
                        flexibleSpace = Finite(flexibleSpace - floor);
                        continue;
                    }
                    floorThresholds.Add((floor / factor, column));
                }

                chargeLayoutWork(floorThresholds.Count);
                floorThresholds.Sort(static (left, right) => right.Threshold.CompareTo(left.Threshold));
                foreach (var (threshold, column) in floorThresholds)
                {
                    double unitShare = Math.Max(0, flexibleSpace) / Math.Max(1, remainingFactor);
                    if (threshold <= unitShare) break;
                    frozenFractions[column] = true;
                    flexibleSpace = Finite(flexibleSpace - trackWidths[column]);
                    remainingFactor = Math.Max(0, Finite(remainingFactor - TrackAt(column).Value));
                }

                double remainingSpace = Math.Max(0, flexibleSpace);
                double fractionDivisor = Math.Max(1, remainingFactor);
                for (int column = 0; column < columnCount; column++)
                {
                    if (!IsActiveColumn(column) || frozenFractions[column]) continue;
                    GridTrack track = TrackAt(column);
                    if (!IsFractional(track)) continue;
                    double fractionWidth = Finite(remainingSpace * (track.Value / fractionDivisor));
                    trackWidths[column] = Math.Max(trackWidths[column], fractionWidth);
                }
            }

            FlexJustifyContent justifyContent = Get(element, LayoutProperties.JustifyContent);
            double freeWidth = Finite(container.Width - trackWidths.Sum() - columnGaps);
            if (hasContentTrack && justifyContent == FlexJustifyContent.Normal && freeWidth > 0)
            {
                int autoTrackCount = 0;
                for (int column = 0; column < columnCount; column++)
                {
                    chargeLayoutWork(1);
                    if (IsActiveColumn(column) && TrackAt(column).Kind == GridTrackKind.Auto) autoTrackCount++;
                }

                if (autoTrackCount > 0)
                {
                    double share = freeWidth / autoTrackCount;
                    for (int column = 0; column < columnCount; column++)
                    {
                        chargeLayoutWork(1);
                        if (IsActiveColumn(column) && TrackAt(column).Kind == GridTrackKind.Auto)
                            trackWidths[column] = Finite(trackWidths[column] + share);
                    }
                }
            }

            int[]? activeColumnsBefore = activeColumns is null ? null : new int[columnCount + 1];
            for (int column = 0; column < columnCount; column++)
            {
                trackStarts[column + 1] = Finite(trackStarts[column] + trackWidths[column]);
                if (activeColumnsBefore is not null)
                {
                    chargeLayoutWork(1);
                    activeColumnsBefore[column + 1] = activeColumnsBefore[column] + (IsActiveColumn(column) ? 1 : 0);
                }
            }

            freeWidth = Finite(container.Width - trackStarts[^1] - columnGaps);
            var columnDistribution = BlockLayout.Justify(freeWidth, columnGap, activeColumnCount, justifyContent);
            double leadingOffset = Finite(columnDistribution.Offset), distributedGap = Finite(columnDistribution.Between);
            if (justifyContent == FlexJustifyContent.SpaceAround && freeWidth < 0)
            {
                // Negative free space uses the safe start fallback for Grid tracks.
                leadingOffset = 0;
                distributedGap = columnGap;
            }

            var placed = new List<(Node Node, int Row, double AreaX, double AreaWidth)>();
            foreach (var placement in placements)
            {
                double areaWidth = Finite(trackStarts[placement.Column + placement.Span] - trackStarts[placement.Column] +
                    distributedGap * (placement.Span - 1));
                int activeBefore = activeColumnsBefore is null ? placement.Column : activeColumnsBefore[placement.Column];
                double areaX = Finite(leadingOffset + trackStarts[placement.Column] +
                    distributedGap * activeBefore);
                Edges margin = Margin(placement.Child), edges = Padding(placement.Child) + Border(placement.Child);
                GridJustifyItems justify = GridJustification(placement.Child, element);
                double? itemWidth = Get(placement.Child, LayoutProperties.Width).IsAuto
                    ? justify is GridJustifyItems.Normal or GridJustifyItems.Stretch
                        ? Math.Max(0, areaWidth - edges.Horizontal - margin.Horizontal)
                        : childLayout.FitContentColumnWidth(placement.Child, areaWidth, edges, margin)
                    : null;
                Node item = childLayout.BuildChild(placement.Child, areaWidth, itemWidth, assignedContentHeight: null);
                placed.Add((item, placement.Row, areaX, areaWidth));
            }

            (double MinContent, double AutomaticMinimum, double Preferred) MeasureGridContribution(
                UiElement child, bool needMinContent, bool needAutomaticMinimum, bool needPreferred)
            {
                Edges edges = Padding(child) + Border(child);
                Edges margin = Margin(child);
                LayoutLength width = Get(child, LayoutProperties.Width);
                bool definiteWidth = IsDefiniteNumericLength(width);
                double? specified = definiteWidth
                    ? ResolveContentLength(root, child, LayoutProperties.Width, null, edges.Horizontal)
                    : null;

                LayoutLength minimumWidth = Get(child, LayoutProperties.MinWidth);
                bool minimumNeedsGridBasis = minimumWidth.Kind == LayoutLengthKind.Percentage ||
                    (minimumWidth.Kind == LayoutLengthKind.Calculated && minimumWidth.HasPercentageTerm);
                double? explicitMinimum = minimumNeedsGridBasis
                    ? 0
                    : ResolveContentLength(root, child, LayoutProperties.MinWidth, null, edges.Horizontal);
                LayoutLength maximumWidth = Get(child, LayoutProperties.MaxWidth);
                bool maximumNeedsGridBasis = maximumWidth.Kind == LayoutLengthKind.Percentage ||
                    (maximumWidth.Kind == LayoutLengthKind.Calculated && maximumWidth.HasPercentageTerm);
                double? maximum = maximumNeedsGridBasis
                    ? null
                    : ResolveContentLength(root, child, LayoutProperties.MaxWidth, null, edges.Horizontal);
                bool automaticMinimumNeedsIntrinsic = !definiteWidth && minimumWidth.IsAuto &&
                    Get(child, LayoutProperties.OverflowX) is not (OverflowMode.Auto or OverflowMode.Hidden);
                bool needIntrinsic = !definiteWidth &&
                    (needMinContent || needPreferred || needAutomaticMinimum && automaticMinimumNeedsIntrinsic);
                (double Min, double Max) intrinsic = needIntrinsic ? childLayout.MeasureTrackIntrinsic(child) : (0, 0);

                double minContent = needMinContent
                    ? BlockLayout.ClampContentSize(specified ?? intrinsic.Min, explicitMinimum ?? 0, maximum ?? double.PositiveInfinity)
                    : 0;
                double automaticMinimum = 0;
                if (needAutomaticMinimum)
                {
                    automaticMinimum = specified ?? (explicitMinimum ??
                        (minimumWidth.IsAuto && automaticMinimumNeedsIntrinsic ? intrinsic.Min : 0));
                    automaticMinimum = BlockLayout.ClampContentSize(automaticMinimum,
                        explicitMinimum ?? 0, maximum ?? double.PositiveInfinity);
                }

                double preferred = 0;
                if (needPreferred)
                {
                    double preferredMinimum = Math.Max(explicitMinimum ?? 0, automaticMinimum);
                    preferred = BlockLayout.ClampContentSize(specified ?? intrinsic.Max,
                        preferredMinimum, maximum ?? double.PositiveInfinity);
                }

                return (Finite(minContent + edges.Horizontal + margin.Horizontal),
                    Finite(automaticMinimum + edges.Horizontal + margin.Horizontal),
                    Finite(preferred + edges.Horizontal + margin.Horizontal));
            }

            void ApplyContentSpanGrowth(IEnumerable<(UiElement Child, int Row, int Column, int Span)> spanGroup,
                bool preferred)
            {
                var proposedWidths = new Dictionary<int, double>();
                foreach (var placement in spanGroup)
                {
                    chargeLayoutWork(placement.Span);
                    var growable = new List<int>();
                    double current = 0;
                    bool crossesFraction = false;
                    for (int column = placement.Column; column < placement.Column + placement.Span; column++)
                    {
                        GridTrackKind kind = TrackAt(column).Kind;
                        if (IsFractional(TrackAt(column)))
                        {
                            crossesFraction = true;
                            break;
                        }

                        current = Finite(current + (preferred && kind == GridTrackKind.Auto
                            ? Math.Max(trackWidths[column], trackPreferredCaps[column])
                            : trackWidths[column]));
                        bool canGrow = preferred
                            ? kind is GridTrackKind.MaxContent or GridTrackKind.Auto
                            : kind is GridTrackKind.MaxContent or GridTrackKind.MinContent or GridTrackKind.Auto;
                        if (canGrow) growable.Add(column);
                    }
                    if (crossesFraction || growable.Count == 0) continue;

                    current = Finite(current + columnGap * (placement.Span - 1));
                    var contribution = MeasureGridContribution(placement.Child,
                        needMinContent: true, needAutomaticMinimum: true, needPreferred: preferred);
                    bool containsMinContent = growable.Any(column => TrackAt(column).Kind == GridTrackKind.MinContent);
                    double target = preferred
                        ? contribution.Preferred
                        : containsMinContent ? contribution.MinContent : contribution.AutomaticMinimum;
                    double deficit = Math.Max(0, Finite(target - current));
                    if (deficit == 0) continue;

                    chargeLayoutWork(growable.Count);
                    double share = deficit / growable.Count;
                    foreach (int column in growable)
                    {
                        double proposed = preferred && TrackAt(column).Kind == GridTrackKind.Auto
                            ? Finite(trackPreferredCaps[column] + share)
                            : Finite(trackWidths[column] + share);
                        if (!proposedWidths.TryGetValue(column, out double previous) || proposed > previous)
                            proposedWidths[column] = proposed;
                    }
                }

                foreach (var (column, proposed) in proposedWidths)
                {
                    chargeLayoutWork(1);
                    if (preferred && TrackAt(column).Kind == GridTrackKind.Auto)
                    {
                        trackPreferredCaps[column] = Math.Max(trackPreferredCaps[column], proposed);
                        continue;
                    }
                    trackWidths[column] = Math.Max(trackWidths[column], proposed);
                    trackPreferredCaps[column] = Math.Max(trackPreferredCaps[column], trackWidths[column]);
                }
            }

            void ApplyExplicitFractionSpanFloors()
            {
                var proposedFloors = new Dictionary<int, double>();
                foreach (var placement in placements)
                {
                    if (placement.Span <= 1) continue;
                    bool hasFraction = false;
                    var bareFractions = new List<int>();
                    double weightTotal = 0;
                    double current = columnGap * (placement.Span - 1);
                    for (int column = placement.Column; column < placement.Column + placement.Span; column++)
                    {
                        chargeLayoutWork(1);
                        current = Finite(current + trackWidths[column]);
                        if (!IsFractional(TrackAt(column))) continue;
                        hasFraction = true;
                        if (TrackAt(column).Kind != GridTrackKind.Fraction) continue;
                        bareFractions.Add(column);
                        weightTotal = Finite(weightTotal + TrackAt(column).Value);
                    }
                    if (!hasFraction || bareFractions.Count == 0 || weightTotal <= 0)
                        continue;

                    bool hasDefiniteMinimum = IsDefiniteNumericLength(Get(placement.Child, LayoutProperties.Width)) ||
                        IsDefiniteNumericLength(Get(placement.Child, LayoutProperties.MinWidth));
                    if (!hasDefiniteMinimum)
                        continue;

                    var contribution = MeasureGridContribution(placement.Child,
                        needMinContent: false, needAutomaticMinimum: true, needPreferred: false);
                    double deficit = Math.Max(0, Finite(contribution.AutomaticMinimum - current));
                    if (deficit == 0) continue;
                    foreach (int column in bareFractions)
                    {
                        double proposed = Finite(trackWidths[column] + deficit * (TrackAt(column).Value / weightTotal));
                        if (!proposedFloors.TryGetValue(column, out double previous) || proposed > previous)
                            proposedFloors[column] = proposed;
                    }
                }

                foreach (var (column, floor) in proposedFloors)
                {
                    chargeLayoutWork(1);
                    trackWidths[column] = Math.Max(trackWidths[column], floor);
                }
            }

            static bool IsFractional(GridTrack track) =>
                track.Kind is GridTrackKind.ZeroMinFraction or GridTrackKind.Fraction or GridTrackKind.MinMaxFraction;

            int rowCount = placed.Count == 0 ? 0 : placed[^1].Row + 1;
            double[] rowHeights = new double[rowCount], rowY = new double[rowCount];
            foreach (var item in placed) rowHeights[item.Row] = Math.Max(rowHeights[item.Row], item.Node.OuterHeight);
            double naturalHeight = 0;
            for (int row = 0; row < rowCount; row++)
            {
                chargeLayoutWork(1);
                naturalHeight = Finite(naturalHeight + rowHeights[row] + (row + 1 < rowCount ? rowGap : 0));
            }

            double usedHeight = fixedHeight ?? childLayout.ClampHeight(element, naturalHeight, containingHeight,
                container.Padding.Vertical + container.Border.Vertical);
            double freeHeight = Finite(usedHeight - naturalHeight), rowOffset = 0, distributedRowGap = rowGap;
            switch (Get(element, LayoutProperties.AlignContent))
            {
                case FlexAlignContent.Stretch:
                    if (rowCount > 0 && freeHeight > 0)
                    {
                        double share = Finite(freeHeight / rowCount);
                        for (int row = 0; row < rowCount; row++) rowHeights[row] = Finite(rowHeights[row] + share);
                    }
                    break;
                case FlexAlignContent.FlexEnd:
                    rowOffset = freeHeight;
                    break;
                case FlexAlignContent.Center:
                    rowOffset = Finite(freeHeight / 2);
                    break;
                case FlexAlignContent.SpaceBetween:
                    if (rowCount > 1 && freeHeight > 0)
                        distributedRowGap = Finite(distributedRowGap + freeHeight / (rowCount - 1));
                    break;
                case FlexAlignContent.SpaceAround:
                    if (rowCount > 0 && freeHeight > 0)
                    {
                        distributedRowGap = Finite(distributedRowGap + freeHeight / rowCount);
                        rowOffset = Finite(freeHeight / (2 * rowCount));
                    }
                    break;
                case FlexAlignContent.SpaceEvenly:
                    (rowOffset, distributedRowGap) = BlockLayout.DistributeEvenly(freeHeight, rowGap, rowCount);
                    break;
            }

            double rowTop = rowOffset;
            for (int row = 0; row < rowCount; row++)
            {
                rowY[row] = rowTop;
                rowTop = Finite(rowTop + rowHeights[row] + (row + 1 < rowCount ? distributedRowGap : 0));
            }
            foreach (var item in placed)
            {
                Node node = item.Node;
                double areaHeight = rowHeights[item.Row];
                FlexAlignItems align = Alignment(node.Element, element);
                if (align == FlexAlignItems.Stretch && Get(node.Element, LayoutProperties.Height).IsAuto)
                {
                    double height = Math.Max(0, areaHeight - node.Padding.Vertical - node.Border.Vertical - node.Margin.Vertical);
                    double? width = Get(node.Element, LayoutProperties.Width).IsAuto
                        ? node.Width : null;
                    // The row supplies no percentage basis for the item itself.
                    // Children can resolve percentages against the height allocated to the item.
                    node = childLayout.BuildChild(node.Element, item.AreaWidth, width, height);
                }
                double spare = areaHeight - node.OuterHeight;
                double offset = align == FlexAlignItems.Center ? spare / 2 : align == FlexAlignItems.FlexEnd ? spare : 0;
                double spareX = item.AreaWidth - node.OuterWidth;
                GridJustifyItems justify = GridJustification(node.Element, element);
                double offsetX = justify == GridJustifyItems.Center ? spareX / 2
                    : justify == GridJustifyItems.End ? spareX : 0;
                node.X = Finite(item.AreaX + offsetX + node.Margin.Left);
                node.Y = Finite(rowY[item.Row] + offset + node.Margin.Top);
                container.Children.Add(node);
            }
            return naturalHeightOnly ? naturalHeight : usedHeight;

            static void ValidateGridItemSize(UiElement child)
            {
                bool Numeric(LayoutLength value, bool percentage = false) =>
                    value.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem ||
                    percentage && value.Kind == LayoutLengthKind.Percentage ||
                    value.Kind == LayoutLengthKind.Calculated && (percentage || !value.HasPercentageTerm);
                LayoutLength width = Get(child, LayoutProperties.Width), height = Get(child, LayoutProperties.Height);
                LayoutLength minWidth = Get(child, LayoutProperties.MinWidth), maxWidth = Get(child, LayoutProperties.MaxWidth);
                LayoutLength minHeight = Get(child, LayoutProperties.MinHeight), maxHeight = Get(child, LayoutProperties.MaxHeight);
                if (!width.IsAuto && !Numeric(width, true)) throw Error(child, "width", "Grid item width must be auto or a definite numeric width.");
                if (!height.IsAuto && !Numeric(height)) throw Error(child, "height", "Grid item height must be auto or a definite numeric height; percentage heights depend on the row being measured.");
                if (!minWidth.IsAuto && !Numeric(minWidth, true)) throw Error(child, "min-width", "Grid item min-width must be auto or a definite numeric value.");
                if (maxWidth.Kind != LayoutLengthKind.None && !Numeric(maxWidth, true)) throw Error(child, "max-width", "Grid item max-width must be none or a definite numeric value.");
                if (!minHeight.IsAuto && !Numeric(minHeight)) throw Error(child, "min-height", "Grid item min-height must be auto or a definite numeric value.");
                if (maxHeight.Kind != LayoutLengthKind.None && !Numeric(maxHeight)) throw Error(child, "max-height", "Grid item max-height must be none or a definite numeric value.");
            }

        }

        private static GridJustifyItems GridJustification(UiElement item, UiElement parent) => Get(item, LayoutProperties.JustifySelf) switch
        {
            GridJustifySelf.Auto => Get(parent, LayoutProperties.JustifyItems),
            GridJustifySelf.Normal => GridJustifyItems.Normal,
            GridJustifySelf.Stretch => GridJustifyItems.Stretch,
            GridJustifySelf.Start => GridJustifyItems.Start,
            GridJustifySelf.End => GridJustifyItems.End,
            GridJustifySelf.Center => GridJustifyItems.Center,
            _ => GridJustifyItems.Normal
        };
    }

    private static (double Offset, double Between) Justify(double freeMain, double gap, int count, FlexJustifyContent justify, bool reverse = false)
    {
        double offset = 0, between = gap;
        switch (justify)
        {
            case FlexJustifyContent.FlexEnd: offset = freeMain; break;
            case FlexJustifyContent.Center: offset = freeMain / 2; break;
            case FlexJustifyContent.SpaceBetween: if (count > 1 && freeMain > 0) between += freeMain / (count - 1); break;
            case FlexJustifyContent.SpaceAround:
                if (freeMain >= 0 && count > 0) { between += freeMain / count; offset = freeMain / (2 * count); }
                else offset = freeMain / 2;
                break;
            case FlexJustifyContent.SpaceEvenly:
                // Offsets on a reversed axis are measured from the container's end edge.
                if (reverse && freeMain < 0) return (freeMain, gap);
                return DistributeEvenly(freeMain, gap, count);
        }
        return (offset, between);
    }

    private static (double Offset, double Between) DistributeEvenly(double freeSpace, double gap, int count)
    {
        if (freeSpace <= 0 || count == 0) return (0, gap);
        double share = freeSpace / (count + 1);
        return (share, Finite(gap + share));
    }


    private static IEnumerable<UiElement> ParticipatingElements(UiElement root)
    {
        if (root.StoredDisplay == LayoutDisplay.None) yield break;
        yield return root;
        foreach (UiElement child in root.InternalChildren.OfType<UiElement>())
            foreach (UiElement descendant in ParticipatingElements(child)) yield return descendant;
    }
    private static bool IsBreak(UiElement element) => element is not Control &&
        string.Equals(element.Tag, "br", StringComparison.OrdinalIgnoreCase);
    private static bool IsOmittedByDisplayNone(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current.StoredDisplay == LayoutDisplay.None) return true;
        return false;
    }
    internal static bool IsClippingOverflow(UiElement element) =>
        Get(element, LayoutProperties.OverflowX) == Get(element, LayoutProperties.OverflowY) &&
        Get(element, LayoutProperties.OverflowX) is OverflowMode.Clip or OverflowMode.Hidden;
    private static bool IsActualInFlowItem(UiElement child, LayoutDisplay display, LayoutDisplay parentDisplay, PositionMode position)
    {
        if (display == LayoutDisplay.None || position == PositionMode.Absolute) return false;
        if (parentDisplay == LayoutDisplay.Flex) return true;
        if (parentDisplay != LayoutDisplay.Grid) return false;
        // Invalid flex or Grid children are diagnosed by their container during layout.
        return (child is Control || display is not (LayoutDisplay.Inline or LayoutDisplay.ListItem)) &&
            !(display == LayoutDisplay.Flex && child is Control);
    }
    private static bool HasDefiniteIntrinsicWidth(UiElement element)
    {
        LayoutLength width = Get(element, LayoutProperties.Width);
        LayoutLength minimum = Get(element, LayoutProperties.MinWidth);
        LayoutLength maximum = Get(element, LayoutProperties.MaxWidth);
        return IsDefiniteNumericLength(width) &&
            (minimum.IsAuto || IsDefiniteNumericLength(minimum)) &&
            (maximum.Kind == LayoutLengthKind.None || IsDefiniteNumericLength(maximum));
    }

    private static bool IsDefiniteNumericLength(LayoutLength value) =>
        value.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem ||
        value.Kind == LayoutLengthKind.Calculated && !value.HasPercentageTerm;
    private static bool IsTableLayoutRole(LayoutDisplay display) => display is LayoutDisplay.Table or LayoutDisplay.TableHeaderGroup or LayoutDisplay.TableRowGroup or LayoutDisplay.TableFooterGroup or LayoutDisplay.TableRow or LayoutDisplay.TableCell or LayoutDisplay.TableColumnGroup or LayoutDisplay.TableColumn;
    private static FlexAlignItems Alignment(UiElement item, UiElement parent)
    {
        FlexAlignItems alignment = Get(item, LayoutProperties.AlignSelf) switch
        {
            FlexAlignSelf.Auto => Get(parent, LayoutProperties.AlignItems), FlexAlignSelf.Stretch => FlexAlignItems.Stretch,
            FlexAlignSelf.Center => FlexAlignItems.Center, FlexAlignSelf.FlexEnd => FlexAlignItems.FlexEnd,
            FlexAlignSelf.Baseline => FlexAlignItems.Baseline, _ => FlexAlignItems.FlexStart
        };
        bool row = Get(parent, LayoutProperties.Direction) is FlexDirection.Row or FlexDirection.RowReverse;
        if (!row && HasAutoMargin(item, horizontal: true)) return FlexAlignItems.FlexStart;
        return alignment == FlexAlignItems.Baseline && !row ? FlexAlignItems.FlexStart : alignment;
    }

    private static bool Whitespace(string text)
    {
        foreach (char character in text.AsSpan())
        {
            if (character is not (' ' or '\t' or '\r' or '\n' or '\f'))
                return false;
        }

        return true;
    }
    private static bool IsListTag(UiElement element, string tag) => string.Equals(element.Tag, tag, StringComparison.OrdinalIgnoreCase);
    private static bool IsHtmlListContainer(UiElement element) =>
        element is not ListBox && (IsListTag(element, "ul") || IsListTag(element, "ol"));
    private static void ValidateTableHeaderStyle(UiElement cell)
    {
        if (!cell.TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> textAlign) ||
            textAlign.Source.InheritedFrom is not null || textAlign.Source.Origin is not (StyleOrigin.Author or StyleOrigin.Theme or StyleOrigin.Inline or StyleOrigin.Local) ||
            !Enum.IsDefined(textAlign.Value))
            throw Error(cell, "text-align", "A table header cell requires a directly resolved left, center or right text alignment.");
    }
    private static bool IsStrictInlineContainer(UiElement element) => element.Tag is string tag &&
        (tag.Equals("p", StringComparison.OrdinalIgnoreCase) || tag.Equals("span", StringComparison.OrdinalIgnoreCase) ||
         tag.Equals("pre", StringComparison.OrdinalIgnoreCase) || tag.Equals("code", StringComparison.OrdinalIgnoreCase));

    private static NormalFlowKind ClassifyNormalFlow(UiElement element)
    {
        if (string.Equals(element.Tag, "pre", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(element.Tag, "code", StringComparison.OrdinalIgnoreCase))
            return NormalFlowKind.Paragraph;

        bool strictInlineContainer = IsStrictInlineContainer(element);
        bool preservesWhitespace = Get(element, StyleProperties.WhiteSpace) is WhiteSpaceMode.Pre or WhiteSpaceMode.PreWrap;
        bool hasText = false;
        bool hasInlineContent = false;
        bool hasBlock = false;

        IReadOnlyList<UiNode> children = element.InternalChildren;
        for (int index = 0; index < children.Count; index++)
        {
            UiNode child = children[index];
            if (!IsFlowChild(child, strictInlineContainer))
                continue;

            if (child is UiText text)
            {
                hasText = true;
                if (preservesWhitespace || !Whitespace(text.Text))
                    hasInlineContent = true;

                continue;
            }

            if (child is UiElement item && IsInlineElement(item))
            {
                hasInlineContent = true;
                continue;
            }

            if (child is not UiElement && !strictInlineContainer)
                throw Error(element, "display", "Normal flow admits only text and elements.");

            hasBlock = true;
        }

        // Formatting whitespace alone forms a paragraph, but does not split a run of blocks.
        if (!hasInlineContent)
            return hasText && !hasBlock ? NormalFlowKind.Paragraph : NormalFlowKind.BlockOnly;

        // Keep strict paragraphs intact so inline validation reports invalid block children.
        return hasBlock && !strictInlineContainer ? NormalFlowKind.Mixed : NormalFlowKind.Paragraph;
    }

    private static bool IsFlowChild(UiNode node, bool strictInlineContainer) =>
        node is not UiElement child || child.StoredDisplay != LayoutDisplay.None &&
        (strictInlineContainer || Get(child, LayoutProperties.Position) != PositionMode.Absolute);

    private static bool IsInlineElement(UiElement element) =>
        element is not Control && element.StoredDisplay == LayoutDisplay.Inline;

    private static List<MixedFlowPart> BuildMixedFlowParts(UiElement element)
    {
        var parts = new List<MixedFlowPart>();
        List<UiNode>? inline = null;
        IReadOnlyList<UiNode> children = element.InternalChildren;
        for (int index = 0; index < children.Count; index++)
        {
            UiNode child = children[index];
            if (!IsFlowChild(child, strictInlineContainer: false))
                continue;

            if (child is not UiElement block || IsInlineElement(block))
            {
                (inline ??= []).Add(child);
                continue;
            }

            if (inline is not null)
            {
                parts.Add(new(inline, null));
                inline = null;
            }
            parts.Add(new(null, block));
        }

        if (inline is not null)
            parts.Add(new(inline, null));

        return parts;
    }

    private static IEnumerable<UiElement> BlockChildren(UiElement element)
    {
        foreach (var child in element.InternalChildren)
        {
            if (child is UiText text && Whitespace(text.Text)) continue;
            if (child is not UiElement item) throw Error(element, "display", "Non-whitespace text requires a paragraph or a control item.");
            if (item.StoredDisplay != LayoutDisplay.None && Get(item, LayoutProperties.Position) != PositionMode.Absolute) yield return item;
        }
    }
    private static (IReadOnlyList<InlineTextRun> Runs, IReadOnlyList<UiElement> Owners) CollectInline(
        UiElement paragraph, IReadOnlyList<UiNode>? topLevel = null, bool collect = true)
    {
        bool strictInlineContainer = IsStrictInlineContainer(paragraph);
        List<UiElement>? owners = collect ? new List<UiElement> { paragraph } : null;
        List<InlineTextRun>? runs = collect ? new List<InlineTextRun>() : null;
        string? Family(UiElement element) => Get(element, StyleProperties.FontFamily);
        double Size(UiElement element) => Get(element, StyleProperties.FontSize);
        FontWeight Weight(UiElement element) => Get(element, StyleProperties.FontWeight);
        TextSpacing Spacing(UiElement element) => element.GetEffectiveTextSpacing(Size(element));
        void AddChild(UiElement element, UiNode child, int slot, IReadOnlyList<int> ancestors)
        {
            if (child is UiText text)
            {
                if (runs is not null)
                    runs.Add(new(text.Text, slot, FontFamily: Family(element), FontSize: Size(element), Ancestors: ancestors,
                        Weight: Weight(element), OverflowWrap: Get(element, StyleProperties.OverflowWrap), Spacing: Spacing(element)));
                return;
            }
            if (child is not UiElement span) throw Error(paragraph, "display", "Inline paragraphs admit only text and noninteractive spans.");
            if (span.StoredDisplay == LayoutDisplay.None) return;
            ValidateInlineOwnerPaintStyle(span);
            if (span is Control)
                throw Error(span, "display", "A control cannot be inside an inline paragraph. Place the control in block flow or a flex layout.");
            if (Get(span, StyleProperties.WhiteSpace) != Get(paragraph, StyleProperties.WhiteSpace))
                throw Error(span, "white-space", "Visible inline elements must use the paragraph's white-space mode.");
            if (string.Equals(span.Tag, "br", StringComparison.OrdinalIgnoreCase))
            {
                if (span.InternalChildren.Count != 0) throw Error(span, "display", "A br element must be empty.");
                if (span.StoredDisplay != LayoutDisplay.Inline) throw Error(span, "display", "A br element requires inline display.");
                if (HasUnsupportedInlineRestrictions(span, paragraph, true))
                    throw Error(span, "display", "Inline br elements require shared font metrics and no explicit dimensions, background, radius, shadow or box edges.");
                if (owners is null) return;
                int breakSlot = owners.Count;
                owners.Add(span);
                if (runs is not null)
                    runs.Add(InlineTextRun.Break(breakSlot, Family(span), Size(span), ancestors, Weight(span), Spacing(span)));
                return;
            }
            if (span.StoredDisplay != LayoutDisplay.Inline || HasUnsupportedInlineRestrictions(span, paragraph, true))
                throw Error(span, "display", "Inline spans require no explicit dimensions, radius, shadow or box edges.");
            if (owners is null)
            {
                Walk(span, 0, Array.Empty<int>());
                return;
            }

            int next = owners.Count;
            owners.Add(span);
            int[] childAncestors = ancestors.Append(next).ToArray();
            runs!.Add(InlineTextRun.Scope(next, Family(span), Size(span), childAncestors, true, Weight(span), Spacing(span)));
            Walk(span, next, childAncestors);
            runs.Add(InlineTextRun.Scope(next, Family(span), Size(span), childAncestors, false, Weight(span), Spacing(span)));
        }
        void Walk(UiElement element, int slot, IReadOnlyList<int> ancestors)
        {
            IReadOnlyList<UiNode> children = element.InternalChildren;
            bool isParagraph = ReferenceEquals(element, paragraph);
            if (isParagraph && topLevel is not null)
            {
                for (int index = 0; index < topLevel.Count; index++) AddChild(element, topLevel[index], slot, ancestors);
                return;
            }

            for (int index = 0; index < children.Count; index++)
            {
                UiNode child = children[index];
                if (isParagraph && !IsFlowChild(child, strictInlineContainer))
                {
                    continue;
                }
                AddChild(element, child, slot, ancestors);
            }
        }
        Walk(paragraph, 0, collect ? [0] : Array.Empty<int>());
        return collect
            ? (Array.AsReadOnly(runs!.ToArray()), Array.AsReadOnly(owners!.ToArray()))
            : (Array.Empty<InlineTextRun>(), Array.Empty<UiElement>());
    }
    private static bool HasUnsupportedInlineRestrictions(UiElement element, UiElement paragraph, bool mixedMetricsAllowed) =>
        (!mixedMetricsAllowed && (Get(element, StyleProperties.FontSize) != Get(paragraph, StyleProperties.FontSize) ||
        Get(element, StyleProperties.FontFamily) != Get(paragraph, StyleProperties.FontFamily) ||
        Get(element, StyleProperties.FontWeight) != Get(paragraph, StyleProperties.FontWeight))) ||
        !Get(element, LayoutProperties.Width).IsAuto || !Get(element, LayoutProperties.Height).IsAuto ||
        !Get(element, LayoutProperties.MinWidth).IsAuto || !Get(element, LayoutProperties.MinHeight).IsAuto ||
        Get(element, LayoutProperties.MaxWidth).Kind != LayoutLengthKind.None || Get(element, LayoutProperties.MaxHeight).Kind != LayoutLengthKind.None ||
        element.StoredDisplay != LayoutDisplay.TableCell && Get(element, LayoutProperties.VerticalAlign) != TableVerticalAlign.Baseline ||
        (element is Control || string.Equals(element.Tag, "br", StringComparison.OrdinalIgnoreCase)) && (Get(element, StyleProperties.BackgroundColor) is not null || Get(element, StyleProperties.BackgroundImage) is not null) ||
        HasRoundedCorners(element) ||
        Get(element, StyleProperties.BoxShadow) is not null ||
        element.StoredDisplay != LayoutDisplay.TableCell && (Padding(element) != default || Border(element) != default) || Margin(element) != default;
    private static Edges Padding(UiElement element) => new(Get(element, LayoutProperties.PaddingLeft), Get(element, LayoutProperties.PaddingTop), Get(element, LayoutProperties.PaddingRight), Get(element, LayoutProperties.PaddingBottom));
    private static Edges Margin(UiElement element) => new(Get(element, LayoutProperties.MarginLeft), Get(element, LayoutProperties.MarginTop), Get(element, LayoutProperties.MarginRight), Get(element, LayoutProperties.MarginBottom));

    private static bool HasAutoMargin(UiElement element, bool horizontal) =>
        horizontal
            ? element.IsMarginAuto(LayoutProperties.MarginLeft) || element.IsMarginAuto(LayoutProperties.MarginRight)
            : element.IsMarginAuto(LayoutProperties.MarginTop) || element.IsMarginAuto(LayoutProperties.MarginBottom);

    private static int AutoMarginCount(UiElement element, bool horizontal)
    {
        if (horizontal)
            return (element.IsMarginAuto(LayoutProperties.MarginLeft) ? 1 : 0) +
                (element.IsMarginAuto(LayoutProperties.MarginRight) ? 1 : 0);

        return (element.IsMarginAuto(LayoutProperties.MarginTop) ? 1 : 0) +
            (element.IsMarginAuto(LayoutProperties.MarginBottom) ? 1 : 0);
    }

    private static Edges ShareAutoMargins(UiElement element, Edges margin, bool horizontal, double share)
    {
        if (horizontal)
            return new(
                element.IsMarginAuto(LayoutProperties.MarginLeft) ? share : margin.Left,
                margin.Top,
                element.IsMarginAuto(LayoutProperties.MarginRight) ? share : margin.Right,
                margin.Bottom);

        return new(
            margin.Left,
            element.IsMarginAuto(LayoutProperties.MarginTop) ? share : margin.Top,
            margin.Right,
            element.IsMarginAuto(LayoutProperties.MarginBottom) ? share : margin.Bottom);
    }

    private static bool ResolveFlexCrossAutoMargins(FlexItem item, Node node, bool row, double spare)
    {
        bool horizontal = !row;
        int autoCount = AutoMarginCount(item.Element, horizontal);
        if (autoCount == 0) return false;

        double share = double.IsFinite(spare) && spare > 0 ? spare / autoCount : 0;
        item.Margin = ShareAutoMargins(item.Element, item.Margin, horizontal, share);
        node.Margin = item.Margin;
        return true;
    }

    private static Edges ResolveBlockAutoMargins(UiElement element, Edges margin, Edges edges,
        double availableWidth, double contentWidth)
    {
        int autoCount = AutoMarginCount(element, horizontal: true);
        if (autoCount == 0) return margin;

        double freeSpace = Finite(availableWidth - contentWidth - edges.Horizontal - margin.Horizontal);
        if (freeSpace <= 0) return margin;

        return ShareAutoMargins(element, margin, true, freeSpace / autoCount);
    }

    private static double DistributeFlexAutoMargins(List<FlexItem> items, bool horizontal, double freeSpace)
    {
        if (freeSpace <= 0) return freeSpace;

        int autoCount = items.Sum(item => AutoMarginCount(item.Element, horizontal));
        if (autoCount == 0) return freeSpace;

        double share = Finite(freeSpace / autoCount);
        foreach (FlexItem item in items)
        {
            if (AutoMarginCount(item.Element, horizontal) == 0) continue;
            item.Margin = ShareAutoMargins(item.Element, item.Margin, horizontal, share);
            if (item.Node is { } node) node.Margin = item.Margin;
        }

        return 0;
    }
    private static Edges Border(UiElement element)
    {
        double Width(StyleProperty<LayoutLength> width, StyleProperty<LayoutBorderStyle> style)
        {
            if (Get(element, style) == LayoutBorderStyle.None) return 0;
            var value = Get(element, width);
            if (value.Kind != LayoutLengthKind.Pixels) throw Error(element, width.Name, "A solid border requires an explicit pixel width.");
            return value.Value;
        }
        return new(Width(LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftStyle), Width(LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopStyle),
            Width(LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle), Width(LayoutProperties.BorderBottomWidth, LayoutProperties.BorderBottomStyle));
    }
    private static LogicalBounds Union(IReadOnlyList<LogicalBounds> values)
    {
        double left = values.Min(b => b.X), top = values.Min(b => b.Y), right = values.Max(b => b.Right), bottom = values.Max(b => b.Bottom);
        return new(left, top, right - left, bottom - top);
    }
    internal static T Get<T>(UiElement element, StyleProperty<T> property, bool hasOwnedHeightAssignment = false)
    {
        if (property is StyleProperty<LayoutLength> layoutProperty &&
            element.TryGetAllocatedLength(layoutProperty, hasOwnedHeightAssignment, out LayoutLength layoutValue))
            return (T)(object)layoutValue;
        return element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;
    }
    private static bool HasRoundedCorners(UiElement element)
    {
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
            if (Get(element, corner) != 0) return true;
        return false;
    }
    private static double Finite(double value) => double.IsFinite(value) ? value : throw new InvalidOperationException("Layout produced a non-finite value.");
    private static bool IsBoundedFlexRowContainer(UiElement row, bool allowRoundedVisibleOverflow = false)
    {
        static bool DefiniteOrAuto(LayoutLength value) => value.IsAuto || value.Kind is
            LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated;

        return row is not Control && row.StoredDisplay == LayoutDisplay.Flex &&
            Get(row, LayoutProperties.Direction) is (FlexDirection.Row or FlexDirection.RowReverse) &&
            Get(row, LayoutProperties.Wrap) == FlexWrap.NoWrap &&
            DefiniteOrAuto(Get(row, LayoutProperties.Width)) &&
            DefiniteOrAuto(Get(row, LayoutProperties.FlexBasis)) &&
            DefiniteOrAuto(Get(row, LayoutProperties.MinWidth)) &&
            (Get(row, LayoutProperties.MaxWidth).Kind == LayoutLengthKind.None || DefiniteOrAuto(Get(row, LayoutProperties.MaxWidth))) &&
            (!HasRoundedCorners(row) || allowRoundedVisibleOverflow &&
                Get(row, LayoutProperties.OverflowX) == OverflowMode.Visible &&
                Get(row, LayoutProperties.OverflowY) == OverflowMode.Visible);
    }
    private static bool TryGetBoundedFlexRowChildShape(UiElement child, Action<int> chargeWork,
        bool percentageBasisIsDefinite, out bool nestedRow,
        bool allowRoundedVisibleOverflow = false)
    {
        bool ResolvableWidth(LayoutLength value) => value.IsAuto || value.Kind is
            LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem ||
            value.Kind == LayoutLengthKind.Calculated &&
                (percentageBasisIsDefinite || !value.HasPercentageTerm);

        nestedRow = child.StoredDisplay == LayoutDisplay.Flex;
        if (nestedRow)
        {
            if (child is Control || !IsBoundedFlexRowContainer(child, allowRoundedVisibleOverflow)) return false;
        }
        else if (child is Control control)
        {
            if (control.StoredDisplay is LayoutDisplay.Grid or LayoutDisplay.Table) return false;
            foreach (UiNode descendant in control.InternalChildren)
            {
                chargeWork(1);
                if (descendant is UiText) continue;
                if (descendant is UiElement descendantElement &&
                    descendantElement.StoredDisplay != LayoutDisplay.None &&
                    Get(descendantElement, LayoutProperties.Position) != PositionMode.Absolute)
                    return false;
            }
        }
        else
        {
            if (child.StoredDisplay != LayoutDisplay.Block || child.InternalChildren.Count != 0) return false;
        }

        LayoutLength width = Get(child, LayoutProperties.Width);
        LayoutLength basis = Get(child, LayoutProperties.FlexBasis);
        LayoutLength minimum = Get(child, LayoutProperties.MinWidth);
        LayoutLength maximum = Get(child, LayoutProperties.MaxWidth);
        double grow = Get(child, LayoutProperties.FlexGrow);
        double shrink = Get(child, LayoutProperties.FlexShrink);
        return ResolvableWidth(width) && ResolvableWidth(basis) && ResolvableWidth(minimum) &&
            (maximum.Kind == LayoutLengthKind.None || ResolvableWidth(maximum)) &&
            double.IsFinite(grow) && grow >= 0 && double.IsFinite(shrink) && shrink >= 0;
    }
    private static bool IsBoundedNoWrapFlexRowTree(UiElement row, Action<int> chargeWork)
    {
        static bool NaturalOrNumeric(LayoutLength value) => value.IsAuto || value.Kind is
            LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem ||
            value.Kind == LayoutLengthKind.Calculated && !value.HasPercentageTerm;
        static bool NumericWidth(LayoutLength value) => value.IsAuto || value.Kind is
            LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated;

        chargeWork(1);
        if (!IsBoundedFlexRowContainer(row) ||
            Get(row, LayoutProperties.OverflowX) is not (OverflowMode.Visible or OverflowMode.Auto) ||
            Get(row, LayoutProperties.OverflowY) is not (OverflowMode.Visible or OverflowMode.Auto) ||
            (Get(row, LayoutProperties.OverflowX) == OverflowMode.Auto) != (Get(row, LayoutProperties.OverflowY) == OverflowMode.Auto) ||
            !NaturalOrNumeric(Get(row, LayoutProperties.Height)) ||
            !NaturalOrNumeric(Get(row, LayoutProperties.MinHeight)) ||
            !(Get(row, LayoutProperties.MaxHeight).Kind == LayoutLengthKind.None || NaturalOrNumeric(Get(row, LayoutProperties.MaxHeight))) ||
            !NumericWidth(Get(row, LayoutProperties.Width)) ||
            !NumericWidth(Get(row, LayoutProperties.FlexBasis)) ||
            !NumericWidth(Get(row, LayoutProperties.MinWidth)) ||
            !(Get(row, LayoutProperties.MaxWidth).Kind == LayoutLengthKind.None || NumericWidth(Get(row, LayoutProperties.MaxWidth))))
            return false;

        double gap = Get(row, LayoutProperties.ColumnGap);
        if (!double.IsFinite(gap) || gap < 0) return false;

        foreach (UiNode node in row.InternalChildren)
        {
            chargeWork(1);
            if (node is UiText text)
            {
                if (!Whitespace(text.Text)) return false;
                continue;
            }
            if (node is not UiElement child) return false;
            if (child.StoredDisplay == LayoutDisplay.None || Get(child, LayoutProperties.Position) == PositionMode.Absolute) continue;
            if (!TryGetBoundedFlexRowChildShape(child, chargeWork, percentageBasisIsDefinite: true, out bool nestedRow) ||
                nestedRow && !IsBoundedNoWrapFlexRowTree(child, chargeWork)) return false;
        }
        return true;
    }
    private static bool IsAutoHeightVerticalOverflow(UiElement element) =>
        Get(element, LayoutProperties.OverflowY) == OverflowMode.Auto &&
        Get(element, LayoutProperties.OverflowX) == OverflowMode.Visible && Get(element, LayoutProperties.Height).IsAuto;
    private static (string Property, string Message)? AutoHeightVerticalOverflowShapeError(UiElement element)
    {
        if (element.GetType() != typeof(UiElement)) return ("overflow-y", "Allocated vertical overflow is supported only on an ordinary UiElement pane.");
        if (element.StoredDisplay != LayoutDisplay.Block) return ("display", "An allocated vertical overflow pane requires display:block.");
        if (HasRoundedCorners(element)) return ("border-radius", "An allocated vertical overflow pane requires square clipping.");
        return null;
    }
    internal static LayoutValidationException Error(UiElement element, string property, string message) => new(message, element, property);
}
