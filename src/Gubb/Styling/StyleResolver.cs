using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Diagnostics;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Styling;

/// <summary>Resolves the supported style cascade and stores completed effective values on each element.</summary>
public sealed class StyleResolver
{
    private const int AuthorImportantRank = 5;
    private const int InlineImportantRank = 6;
    private readonly record struct ActiveRule(StyleRule Rule, int Order);
    private readonly record struct Candidate(object? Value, StyleKeyword Keyword, StyleSource Source,
        int Rank, Specificity Specificity, int RuleOrder, long DeclarationOrder, AuthoredCssDeclaration? Authored = null,
        string? ProjectionKey = null, int ProjectionOrder = -1);
    private sealed record StyleReuseSnapshot(UiRoot Root, int? RootOwnerThreadId, long RootAttachment,
        double? ViewportWidth, double? ViewportHeight, StyleSheet[] AuthorSheets, StyleSheet[] ThemeSheets,
        IStyleProperty[] Properties, Dictionary<UiNode, NodeStyleSnapshot> Nodes,
        HashSet<IStyleProperty> SafeLocalGeometryProperties);
    private sealed record NodeStyleSnapshot(int? OwnerThreadId, long Attachment, UiElement? Parent,
        long ParentLinkRevision, long ChildStructureRevision, long LocalStyleRevision,
        Dictionary<IStyleProperty, PropertyStyleSnapshot> Properties);
    private static readonly Dictionary<IStyleProperty, PropertyStyleSnapshot> EmptyPropertySnapshots =
        new(ReferenceEqualityComparer.Instance);
    private sealed record PropertyStyleSnapshot(bool HasCandidate, Candidate Candidate, IEffectiveStyle Output,
        UiElement? ParentInput, IEffectiveStyle? ParentOutput);
    private readonly record struct LocalGeometryReplacement(UiElement Element, IStyleProperty Property,
        object? Value, IEffectiveStyle Effective, Candidate Candidate, PropertyStyleSnapshot PriorSnapshot);
    private sealed class LocalGeometryKeyComparer : IEqualityComparer<(UiElement Element, IStyleProperty Property)>
    {
        internal static LocalGeometryKeyComparer Instance { get; } = new();
        public bool Equals((UiElement Element, IStyleProperty Property) left,
            (UiElement Element, IStyleProperty Property) right) =>
            ReferenceEquals(left.Element, right.Element) && ReferenceEquals(left.Property, right.Property);
        public int GetHashCode((UiElement Element, IStyleProperty Property) value) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Element),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Property));
    }
    private StyleReuseSnapshot? _previousSuccessfulSnapshot;
    private sealed record ShorthandResolution(bool Valid, Dictionary<string, (StyleKeyword Keyword, object? Value)> Values, string? Reason);
    private sealed class CascadeWinners
    {
        internal Dictionary<IStyleProperty, Candidate> Typed { get; } = new(ReferenceEqualityComparer.Instance);
        internal Dictionary<string, Candidate> Custom { get; } = new(StringComparer.Ordinal);
        internal Dictionary<IStyleProperty, Candidate> Deferred { get; } = new(ReferenceEqualityComparer.Instance);
    }
    private sealed record ComputedCustomValue(bool IsValid, string Text, CssAuthoredTokens? Tokens,
        int ReferenceHeight = 0, string? InvalidReason = null)
    {
        internal static ComputedCustomValue Invalid { get; } = new(false, string.Empty, null, 0, "The custom property is invalid.");
        internal static ComputedCustomValue InvalidValue(string reason) => new(false, string.Empty, null, 0, reason);
    }
    private sealed class ResolutionBudget
    {
        internal long Visits { get; private set; }
        internal bool Visit() => ++Visits <= 1_048_576;
    }
    private sealed class SubstitutionContext
    {
        internal int Visits { get; set; }
    }
    private readonly record struct CssTokenView(string Source, IReadOnlyList<CssAuthoredToken> Tokens, int Start, int End);

    public bool Update(UiRoot root)
        => UpdateCore(root, null);

    public bool Update(UiRoot root, double viewportWidth)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth), "Viewport width must be finite and non-negative.");
        return UpdateCore(root, viewportWidth, null);
    }

    public bool Update(UiRoot root, double viewportWidth, double viewportHeight)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth), "Viewport width must be finite and non-negative.");
        if (!double.IsFinite(viewportHeight) || viewportHeight < 0) throw new ArgumentOutOfRangeException(nameof(viewportHeight), "Viewport height must be finite and non-negative.");
        return UpdateCore(root, viewportWidth, viewportHeight);
    }

    internal bool TryUpdateLocalGeometry(UiRoot root, double? viewportWidth, double? viewportHeight,
        IReadOnlyList<UiElement.LocalGeometryStyleNotification> notifications, out bool layoutChanged)
    {
        try
        {
            bool updated = TryUpdateLocalGeometryCore(root, viewportWidth, viewportHeight, notifications, out layoutChanged);
            if (!updated) _previousSuccessfulSnapshot = null;
            return updated;
        }
        catch
        {
            _previousSuccessfulSnapshot = null;
            throw;
        }
    }

    private bool TryUpdateLocalGeometryCore(UiRoot root, double? viewportWidth, double? viewportHeight,
        IReadOnlyList<UiElement.LocalGeometryStyleNotification> notifications, out bool layoutChanged)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(notifications);
        root.VerifyOwnerThread();
        layoutChanged = false;
        StyleReuseSnapshot? snapshot = _previousSuccessfulSnapshot;
        if (snapshot is null || snapshot.SafeLocalGeometryProperties.Count == 0 ||
            !ReferenceEquals(snapshot.Root, root) || snapshot.RootOwnerThreadId != root.OwnerThreadId ||
            snapshot.RootAttachment != root.AttachmentVersion || snapshot.ViewportWidth != viewportWidth || snapshot.ViewportHeight != viewportHeight ||
            !SameReferences(snapshot.AuthorSheets, root.StyleSheets.ToArray()) || !SameReferences(snapshot.ThemeSheets, root.ThemeStyleSheets.ToArray()) ||
            root.StyleDiagnostics.Count != 0 || root.StyleDiagnosticsTruncated || notifications.Count == 0)
            return false;

        UiNode[] nodes = Walk(root).ToArray();
        if (nodes.Length != snapshot.Nodes.Count) return false;
        for (int i = 0; i < nodes.Length; i++)
            if (!snapshot.Nodes.TryGetValue(nodes[i], out NodeStyleSnapshot? stamp) || stamp is null ||
                !HasSameNodeStamp(nodes[i], stamp)) return false;

        var changedRevisions = new Dictionary<UiElement, long>(ReferenceEqualityComparer.Instance);
        var stagedValues = new Dictionary<(UiElement Element, IStyleProperty Property), object?>(LocalGeometryKeyComparer.Instance);
        var priorStyles = new Dictionary<(UiElement Element, IStyleProperty Property), IEffectiveStyle>(LocalGeometryKeyComparer.Instance);
        UiElement.LocalGeometryStyleNotification? splitNotification = null;
        foreach (UiElement.LocalGeometryStyleNotification notification in notifications)
        {
            if (!notification.IsComplete || notification.Batches.Count == 0) return false;
            if (notification.Split is { } split)
            {
                if (splitNotification is not null || !ReferenceEquals(notification.Origin, split) || notification.Batches.Count < 2 ||
                    !notification.Batches.Any(batch => ReferenceEquals(batch.Element, split.FirstHostForCoordinator)) ||
                    !notification.Batches.Any(batch => ReferenceEquals(batch.Element, split.SecondHostForCoordinator)) ||
                    notification.OwnerThreadId != split.OwnerThreadId || notification.AttachmentVersion != split.AttachmentVersion ||
                    !ReferenceEquals(notification.Parent, split.Parent) || notification.ParentLinkRevision != split.ParentLinkRevision ||
                    notification.ConfigurationAfter != unchecked(notification.ConfigurationBefore + 1) ||
                    split.ConfigurationRevision != notification.ConfigurationAfter || split.Orientation != notification.Orientation)
                    return false;
                splitNotification = notification;
            }

            foreach (UiElement.LocalStyleMutationBatch batch in notification.Batches)
            {
                if (batch.StartOwnerThreadId != batch.EndOwnerThreadId || batch.StartAttachmentVersion != batch.EndAttachmentVersion ||
                    !ReferenceEquals(batch.StartParent, batch.EndParent) || batch.StartParentLinkRevision != batch.EndParentLinkRevision ||
                    !snapshot.Nodes.TryGetValue(batch.Element, out NodeStyleSnapshot? nodeSnapshot) || nodeSnapshot is null ||
                    batch.StartOwnerThreadId != nodeSnapshot.OwnerThreadId || batch.StartAttachmentVersion != nodeSnapshot.Attachment ||
                    !ReferenceEquals(batch.StartParent, nodeSnapshot.Parent) || batch.StartParentLinkRevision != nodeSnapshot.ParentLinkRevision ||
                    batch.MutationCount < 0 || batch.Mutations.Count == 0 && batch.MutationCount != 0 ||
                    batch.Mutations.Count != 0 && batch.MutationCount == 0 ||
                    batch.EndRevision - batch.StartRevision != batch.MutationCount) return false;
                long expectedRevision = changedRevisions.TryGetValue(batch.Element, out long previousEnd)
                    ? previousEnd : nodeSnapshot.LocalStyleRevision;
                if (batch.StartRevision != expectedRevision) return false;
                var batchProperties = new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance);
                foreach (LocalStyleMutation mutation in batch.Mutations)
                {
                    if (!IsLocalGeometryReplacement(mutation) || !snapshot.SafeLocalGeometryProperties.Contains(mutation.Property) ||
                        mutation.BeforeRevision < batch.StartRevision || mutation.AfterRevision > batch.EndRevision ||
                        mutation.AfterRevision <= mutation.BeforeRevision || !batchProperties.Add(mutation.Property) ||
                        !mutation.Property.IsValidBoxed(mutation.NewValue)) return false;
                    var key = (batch.Element, mutation.Property);
                    if (stagedValues.TryGetValue(key, out object? priorNewValue))
                    {
                        if (!Equals(priorNewValue, mutation.OldValue)) return false;
                    }
                    else
                    {
                        if (!nodeSnapshot.Properties.TryGetValue(mutation.Property, out PropertyStyleSnapshot? propertySnapshot) ||
                            propertySnapshot is null || !propertySnapshot.HasCandidate || propertySnapshot.Candidate.Authored is not null ||
                            propertySnapshot.Candidate.Source.Origin != StyleOrigin.Local || propertySnapshot.Candidate.Rank != 7 ||
                            propertySnapshot.ParentInput is not null || propertySnapshot.Output.Source.Origin != StyleOrigin.Local ||
                            !Equals(propertySnapshot.Candidate.Value, mutation.OldValue) ||
                            !snapshot.SafeLocalGeometryProperties.Contains(mutation.Property)) return false;
                        IEffectiveStyle previousEffective = propertySnapshot.Output;
                        if (
                            previousEffective.Source.Origin != StyleOrigin.Local || !Equals(previousEffective.ValueUntyped, mutation.OldValue) ||
                            !batch.Element.TryGetUnderlyingEffectiveBoxed(mutation.Property, out IEffectiveStyle currentEffective) ||
                            !ReferenceEquals(previousEffective, currentEffective)) return false;
                        priorStyles.Add(key, previousEffective);
                    }
                    stagedValues[key] = mutation.NewValue;
                }
                changedRevisions[batch.Element] = batch.EndRevision;
            }
        }
        if (stagedValues.Count == 0) return false;
        foreach (UiNode node in nodes)
        {
            if (node is not UiElement element) continue;
            long expectedRevision = changedRevisions.TryGetValue(element, out long changedRevision)
                ? changedRevision : snapshot.Nodes[element].LocalStyleRevision;
            if (element.LocalStyle.Revision != expectedRevision) return false;
        }
        foreach (var pair in stagedValues)
            if (!pair.Key.Element.LocalStyle.TryGetUntyped(pair.Key.Property, out object? current) || !Equals(current, pair.Value)) return false;
        if (splitNotification is not null && !ValidateSplitMutationValues(splitNotification)) return false;

        var replacements = new LocalGeometryReplacement[stagedValues.Count];
        var refreshedNodeSnapshots = new Dictionary<UiElement, NodeStyleSnapshot>(ReferenceEqualityComparer.Instance);
        int index = 0;
        foreach (var pair in stagedValues)
        {
            IStyleProperty property = pair.Key.Property;
            NodeStyleSnapshot nodeSnapshot;
            if (!refreshedNodeSnapshots.TryGetValue(pair.Key.Element, out nodeSnapshot!))
            {
                NodeStyleSnapshot priorNode = snapshot.Nodes[pair.Key.Element];
                var refreshedProperties = new Dictionary<IStyleProperty, PropertyStyleSnapshot>(priorNode.Properties,
                    ReferenceEqualityComparer.Instance);
                nodeSnapshot = priorNode with { Properties = refreshedProperties };
                refreshedNodeSnapshots[pair.Key.Element] = nodeSnapshot;
            }
            if (!pair.Key.Element.LocalStyle.TryGetEntry(property, out object? value, out long order) ||
                !nodeSnapshot.Properties.TryGetValue(property, out PropertyStyleSnapshot? old) || old is null) return false;
            IEffectiveStyle effective = property.MakeEffective(pair.Value, new StyleSource(StyleOrigin.Local));
            Candidate candidate = old.Candidate with { Value = value, DeclarationOrder = order };
            replacements[index++] = new(pair.Key.Element, property, pair.Value, effective, candidate, old);
            nodeSnapshot.Properties[property] = old with
            { Candidate = candidate, Output = effective, ParentInput = null, ParentOutput = null };
            refreshedNodeSnapshots[pair.Key.Element] = nodeSnapshot with
            { LocalStyleRevision = changedRevisions[pair.Key.Element] };
        }
        foreach (LocalGeometryReplacement replacement in replacements)
        {
            IEffectiveStyle prior = priorStyles[(replacement.Element, replacement.Property)];
            if (replacement.Property.Effect == StyleEffect.Layout && !Equals(prior.ValueUntyped, replacement.Value)) layoutChanged = true;
        }
        try
        {
            foreach (LocalGeometryReplacement replacement in replacements)
                replacement.Element.SetEffectiveUntyped(replacement.Property, replacement.Effective);
            foreach (var pair in refreshedNodeSnapshots) snapshot.Nodes[pair.Key] = pair.Value;
        }
        catch
        {
            _previousSuccessfulSnapshot = null;
            throw;
        }
        return true;
    }

    internal bool UpdateGridRowsRegion(UiRoot root, double viewportWidth, double viewportHeight, UiElement rowsContainer,
        IReadOnlyList<DataGrid.RowStyleReuseCandidate> reuseCandidates)
    {
        ArgumentNullException.ThrowIfNull(rowsContainer);
        ArgumentNullException.ThrowIfNull(reuseCandidates);
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        if (!double.IsFinite(viewportHeight) || viewportHeight < 0) throw new ArgumentOutOfRangeException(nameof(viewportHeight));
        return UpdateCore(root, viewportWidth, viewportHeight, rowsContainer, reuseCandidates);
    }

    private bool UpdateCore(UiRoot root, double? viewportWidth, double? viewportHeight = null, UiElement? requestedRegion = null,
        IReadOnlyList<DataGrid.RowStyleReuseCandidate>? reuseCandidates = null)
    {
        StyleReuseSnapshot? previousSnapshot = _previousSuccessfulSnapshot;
        _previousSuccessfulSnapshot = null;
        ArgumentNullException.ThrowIfNull(root);
        root.VerifyOwnerThread();
        using var passTiming = UiBenchmarkTrace.BeginStylePassTiming();
        var authorSheets = root.StyleSheets;
        var themeSheets = root.ThemeStyleSheets;
        if (!viewportWidth.HasValue || !viewportHeight.HasValue)
            VerifyViewportDimensions(authorSheets.Concat(themeSheets), viewportWidth, viewportHeight);
        var nodes = Walk(root).ToArray();
        var diagnostics = new List<StyleResolutionDiagnostic>();
        bool diagnosticsTruncated = false;
        var budgets = new ResolutionBudget();
        var customByElement = new Dictionary<UiElement, Dictionary<string, ComputedCustomValue>>(ReferenceEqualityComparer.Instance);
        var properties = new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance)
        { StyleProperties.Color, StyleProperties.SliderTrackColor, StyleProperties.SliderFocusOutlineColor, StyleProperties.ChoiceFaceColor, StyleProperties.ChoiceEdgeColor, StyleProperties.ChoiceFarEdgeColor, StyleProperties.ChoiceMarkColor, StyleProperties.MenuCheckColor, StyleProperties.TextEditorFrameColor, StyleProperties.TextEditorFocusFrameColor, StyleProperties.TextEditorFarEdgeColor, StyleProperties.FileChooserRowFarEdgeColor, StyleProperties.TextEditorSelectionBackgroundColor, StyleProperties.FontSize, StyleProperties.FontWeight, StyleProperties.FontFamily, StyleProperties.TextAlign, StyleProperties.OverflowWrap, StyleProperties.WhiteSpace, StyleProperties.Visibility, StyleProperties.Appearance, StyleProperties.BackgroundColor, StyleProperties.BorderRadius, StyleProperties.Transition, StyleProperties.BackgroundAnimation, StyleProperties.BoxShadow, StyleProperties.Outline, StyleProperties.OutlineOffset, LayoutProperties.Display, LayoutProperties.BoxSizing, LayoutProperties.GridTemplateColumns, LayoutProperties.GridColumnStart, LayoutProperties.GridColumnEnd, LayoutProperties.JustifyItems, LayoutProperties.JustifySelf, LayoutProperties.Order, LayoutProperties.Position, LayoutProperties.ZIndex, LayoutProperties.Top, LayoutProperties.Bottom, LayoutProperties.Left, LayoutProperties.Right, LayoutProperties.ListStyleType, LayoutProperties.PaddingLeft, LayoutProperties.PaddingRight, LayoutProperties.PaddingTop, LayoutProperties.PaddingBottom, LayoutProperties.TableLayout, LayoutProperties.BorderCollapse, LayoutProperties.BorderSpacing, LayoutProperties.VerticalAlign, LayoutProperties.OverflowY, LayoutProperties.OverflowX };
        bool hasInlineAuthoredDeclarations = false;
        foreach (var node in nodes)
        {
            if (node is UiElement element)
            {
                AddFrameworkDefaultProperties(element, properties);
                AddStatusBarFrameworkProperties(element, properties);
                foreach (var property in element.EffectivePropertyKeys) properties.Add(property);
                foreach (var declaration in element.InlineStyle.TypedDeclarations) properties.Add(declaration.PropertyUntyped);
                foreach (var declaration in element.InlineStyle.AuthoredCssDeclarations)
                {
                    hasInlineAuthoredDeclarations = true;
                    if (declaration.Kind == AuthoredCssDeclarationKind.DeferredLonghand && declaration.TargetProperty is { } inlineTarget)
                        properties.Add(inlineTarget);
                    else if (declaration.Kind == AuthoredCssDeclarationKind.DeferredShorthand && declaration.ShorthandTargets is { } targets)
                        foreach (var target in targets) properties.Add(target.Property);
                }
                foreach (var pair in element.LocalStyle.Entries) properties.Add(pair.Key);
                if (element is StatusBar)
                {
                    properties.Add(LayoutProperties.BorderTopColor);
                    properties.Add(LayoutProperties.BorderBottomColor);
                    properties.Add(LayoutProperties.BorderLeftColor);
                    properties.Add(LayoutProperties.BorderRightColor);
                }
                if (element is Button closeButton && Gubb.Controls.TabView.TryGetCloseButtonOwner(closeButton, out _, out _))
                {
                    properties.Add(LayoutProperties.Width);
                    properties.Add(LayoutProperties.Height);
                }
            }
            else if (node is UiText text)
                foreach (var property in text.EffectivePropertyKeys) properties.Add(property);
        }
        var authorRules = CollectRules(authorSheets, properties, viewportWidth, viewportHeight);
        var themeRules = CollectRules(themeSheets, properties, viewportWidth, viewportHeight);
        ThemeAppearance appearance = themeSheets.Count == 0 ? ThemeAppearance.Unspecified : themeSheets[^1].ThemeAppearance;

        if (properties.Contains(LayoutProperties.Gap))
        {
            properties.Add(LayoutProperties.RowGap);
            properties.Add(LayoutProperties.ColumnGap);
        }

        var resolutionProperties = properties.Select(property =>
        {
            Type type = property.GetType();
            // Only StyleProperty<T> guarantees immutable metadata without callbacks.
            StyleEffect? fixedEffect = type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(StyleProperty<>)
                ? property.Effect : null;
            return (Property: property, FixedEffect: fixedEffect);
        }).ToArray();
        passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
        HashSet<IStyleProperty> safeLocalGeometryProperties = GetSafeLocalGeometryProperties(authorSheets, themeSheets, nodes);
        StyleSheet[] authorSheetSnapshot = authorSheets.ToArray();
        StyleSheet[] themeSheetSnapshot = themeSheets.ToArray();
        IStyleProperty[] propertySnapshot = resolutionProperties.Select(item => item.Property).ToArray();
        bool cacheEligible = requestedRegion is null && !hasInlineAuthoredDeclarations &&
            root.StyleDiagnostics.Count == 0 && !root.StyleDiagnosticsTruncated &&
            resolutionProperties.All(item => item.FixedEffect.HasValue) &&
            !HasAuthoredDeclarations(authorSheetSnapshot) && !HasAuthoredDeclarations(themeSheetSnapshot);
        if (previousSnapshot is not null && !CanReuseSnapshot(previousSnapshot, root, viewportWidth, viewportHeight,
            authorSheetSnapshot, themeSheetSnapshot, propertySnapshot, cacheEligible)) previousSnapshot = null;
        Dictionary<UiNode, NodeStyleSnapshot>? stagedNodeSnapshots = null;
        bool nodeSetChanged = previousSnapshot is null;
        UiNode[] resolutionNodes = nodes;
        HashSet<UiElement>? reusableRows = null;
        bool regionInputsStable = false;
        UiElement? skippedRow = null;
        if (requestedRegion is { } region && CanResolveRegion(root, nodes, region, properties, resolutionProperties,
            authorRules, themeRules, hasInlineAuthoredDeclarations))
        {
            resolutionNodes = Walk(region).ToArray();
            if (reuseCandidates is { Count: > 0 } &&
                authorRules.Concat(themeRules).All(active => active.Rule.MinWidth is null && active.Rule.ViewportRanges is null &&
                    active.Rule.Selector.IsStableForGridRows(resolutionNodes)))
            {
                reusableRows = new HashSet<UiElement>(reuseCandidates.Count, ReferenceEqualityComparer.Instance);
                foreach (DataGrid.RowStyleReuseCandidate candidate in reuseCandidates)
                    if (candidate.Element.OwnerThreadId == root.OwnerThreadId && !candidate.Element.IsDisposed &&
                        ReferenceEquals(candidate.Element.Parent, region) && candidate.Element.AttachmentVersion == candidate.Attachment &&
                        candidate.Element.ChildStructureRevision == candidate.ChildStructureRevision &&
                        HasCurrentPropertySet(candidate.Element, resolutionProperties))
                        reusableRows.Add(candidate.Element);
                regionInputsStable = reusableRows.Count != 0;
            }
        }
        var layoutChanged = false;
        foreach (var node in resolutionNodes)
        {
            if (skippedRow is { } previousRow)
            {
                if (IsWithin(previousRow, node)) continue;
                skippedRow = null;
            }
            if (node is UiElement currentElement && reusableRows is { Count: > 0 } && regionInputsStable && reusableRows.Contains(currentElement))
            { skippedRow = currentElement; continue; }
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.Matching);
            var winners = node is UiElement element ? BuildWinners(element, themeRules, authorRules) : null;
            Dictionary<string, ComputedCustomValue>? customValues = null;
            if (node is UiElement customElement)
            {
                Dictionary<string, ComputedCustomValue>? parentValues = customElement.Parent is UiElement parentElement && customByElement.TryGetValue(parentElement, out var inherited)
                    ? inherited : null;
                customValues = ComputeCustomProperties(winners!, parentValues, budgets);
                customByElement.Add(customElement, customValues);
            }
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
            Dictionary<AuthoredCssDeclaration, ShorthandResolution>? shorthandResults = null;
            NodeStyleSnapshot? previousNode = null;
            bool hasPreviousNode = cacheEligible && previousSnapshot is not null && previousSnapshot.Nodes.TryGetValue(node, out previousNode);
            if (cacheEligible && !hasPreviousNode) nodeSetChanged = true;
            bool nodeCanReuse = hasPreviousNode && HasSameNodeStamp(node, previousNode!);
            Dictionary<IStyleProperty, PropertyStyleSnapshot>? stagedProperties = null;
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.ResolvePublish);
            foreach (var (property, fixedEffect) in resolutionProperties)
            {
                Candidate currentCandidate = default;
                bool hasCandidate = winners is not null && winners.Typed.TryGetValue(property, out currentCandidate);
                IEffectiveStyle? previous = null;
                if (fixedEffect is null or StyleEffect.Layout)
                {
                    if (node is UiElement previousElement && TryGetUnderlying(previousElement, property, out var oldElement)) previous = oldElement;
                    else if (node is UiText previousText && previousText.TryGetEffectiveBoxed(property, out var oldText)) previous = oldText;
                }
                var hadPrevious = previous is not null;
                var previousValue = previous?.ValueUntyped;
                IEffectiveStyle reusedStyle = default!;
                bool reused = nodeCanReuse && fixedEffect.HasValue &&
                    TryReuseEffective(node, property, currentCandidate, hasCandidate, previousNode!,
                        out reusedStyle);
                IEffectiveStyle resolved;
                if (reused) resolved = reusedStyle;
                else
                    resolved = node is UiElement elementNode
                        ? ResolveWithDeferred(elementNode, property, fixedEffect.HasValue, winners!, customValues!, budgets,
                            ref shorthandResults, diagnostics, ref diagnosticsTruncated)
                        : ResolveText((UiText)node, property);
                if (ReferenceEquals(node, requestedRegion) && regionInputsStable)
                {
                    IEffectiveStyle? priorStyle = node is UiElement regionElement &&
                        TryGetUnderlying(regionElement, property, out IEffectiveStyle prior) ? prior : null;
                    object? priorValue = priorStyle?.ValueUntyped;
                    object? resolvedValue = resolved.ValueUntyped;
                    if (priorStyle is null ||
                        !IsSafeReuseValue(priorValue) || !IsSafeReuseValue(resolvedValue) ||
                        !Equals(priorValue, resolvedValue) || priorStyle.Source != resolved.Source)
                        regionInputsStable = false;
                }
                if (!reused)
                {
                    if (node is UiElement targetElement) targetElement.SetEffectiveUntyped(property, resolved);
                    else ((UiText)node).SetEffectiveUntyped(property, resolved);
                }
                if (cacheEligible && !reused)
                {
                    bool canStore = IsReuseValue(resolved.ValueUntyped) &&
                        (!hasCandidate || IsReuseValue(currentCandidate.Value) && currentCandidate.Authored is null);
                    if (canStore || stagedProperties is not null || hasPreviousNode && previousNode!.Properties.ContainsKey(property))
                    {
                        stagedProperties ??= hasPreviousNode
                            ? new Dictionary<IStyleProperty, PropertyStyleSnapshot>(previousNode!.Properties, ReferenceEqualityComparer.Instance)
                            : new Dictionary<IStyleProperty, PropertyStyleSnapshot>(ReferenceEqualityComparer.Instance);
                        if (canStore)
                        {
                            UiElement? parentInput = GetRequiredParent(node, property, hasCandidate, currentCandidate);
                            IEffectiveStyle? parentOutput = null;
                            if (parentInput is not null && TryGetUnderlying(parentInput, property, out IEffectiveStyle capturedParentOutput))
                                parentOutput = capturedParentOutput;
                            stagedProperties[property] = new PropertyStyleSnapshot(hasCandidate, currentCandidate, resolved,
                                parentInput, parentOutput);
                        }
                        else stagedProperties.Remove(property);
                    }
                }
                if ((fixedEffect ?? property.Effect) == StyleEffect.Layout && (!hadPrevious || !Equals(previousValue, resolved.ValueUntyped)))
                    layoutChanged = true;
            }
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
            if (node is TextEditor editor) editor.UpdateThemeAppearance(appearance);
            if (node is UiElement styledElement)
                styledElement.SetBackgroundColorCascadeImportant(IsBackgroundColorImportant(winners!));
            bool localStyleRevisionChanged = node is UiElement localStyleElement && hasPreviousNode &&
                localStyleElement.LocalStyle.Revision != previousNode!.LocalStyleRevision;
            if (cacheEligible && (stagedProperties is not null || !hasPreviousNode || !nodeCanReuse || localStyleRevisionChanged))
            {
                stagedNodeSnapshots ??= previousSnapshot is null
                    ? new Dictionary<UiNode, NodeStyleSnapshot>(ReferenceEqualityComparer.Instance)
                    : new Dictionary<UiNode, NodeStyleSnapshot>(previousSnapshot.Nodes, ReferenceEqualityComparer.Instance);
                stagedNodeSnapshots[node] = CaptureNodeSnapshot(node, stagedProperties ??
                    (hasPreviousNode ? previousNode!.Properties : EmptyPropertySnapshots));
            }
        }
        passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
        root.PublishStyleDiagnostics(diagnostics, diagnosticsTruncated);
        if (cacheEligible && diagnostics.Count == 0 && !diagnosticsTruncated)
        {
            stagedNodeSnapshots ??= previousSnapshot!.Nodes;
            if (nodeSetChanged || stagedNodeSnapshots.Count != nodes.Length)
            {
                if (ReferenceEquals(stagedNodeSnapshots, previousSnapshot?.Nodes))
                    stagedNodeSnapshots = new Dictionary<UiNode, NodeStyleSnapshot>(stagedNodeSnapshots, ReferenceEqualityComparer.Instance);
                var currentNodes = new HashSet<UiNode>(nodes, ReferenceEqualityComparer.Instance);
                foreach (UiNode staleNode in stagedNodeSnapshots.Keys.Where(node => !currentNodes.Contains(node)).ToArray())
                    stagedNodeSnapshots.Remove(staleNode);
            }
            _previousSuccessfulSnapshot = new StyleReuseSnapshot(root, root.OwnerThreadId, root.AttachmentVersion,
                viewportWidth, viewportHeight, authorSheetSnapshot, themeSheetSnapshot, propertySnapshot, stagedNodeSnapshots,
                safeLocalGeometryProperties);
        }
        passTiming?.Complete();
        return layoutChanged;
    }

    private static bool HasAuthoredDeclarations(IEnumerable<StyleSheet> sheets) =>
        sheets.SelectMany(sheet => sheet.Rules).Any(rule => rule.Declarations.Any(declaration => declaration is AuthoredCssDeclaration));

    private static HashSet<IStyleProperty> GetSafeLocalGeometryProperties(IReadOnlyList<StyleSheet> authorSheets,
        IReadOnlyList<StyleSheet> themeSheets, UiNode[] nodes)
    {
        IStyleProperty[] geometry = [LayoutProperties.Left, LayoutProperties.Top, LayoutProperties.Width,
            LayoutProperties.Height, LayoutProperties.MinHeight, LayoutProperties.FlexBasis, LayoutProperties.MinWidth];
        var safe = new HashSet<IStyleProperty>(geometry, ReferenceEqualityComparer.Instance);
        foreach (StyleSheet sheet in authorSheets.Concat(themeSheets))
            foreach (object declaration in sheet.Rules.SelectMany(rule => rule.Declarations))
                if (!RemoveInheritedGeometry(declaration, safe)) return new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in nodes.OfType<UiElement>())
        {
            foreach (IStyleDeclaration declaration in element.InlineStyle.TypedDeclarations)
                if (!RemoveInheritedGeometry(declaration, safe)) return new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance);
            if (element.InlineStyle.AuthoredCssDeclarations.Count != 0)
                return new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance);
        }
        return safe;

        static bool RemoveInheritedGeometry(object declaration, HashSet<IStyleProperty> safe)
        {
            if (declaration is not IStyleDeclaration typed ||
                !declaration.GetType().IsConstructedGenericType ||
                declaration.GetType().GetGenericTypeDefinition() != typeof(StyleDeclaration<>)) return false;
            if (safe.Contains(typed.PropertyUntyped) && typed.Keyword is StyleKeyword.Inherit or StyleKeyword.Unset)
                safe.Remove(typed.PropertyUntyped);
            return true;
        }
    }

    private static bool IsLocalGeometryReplacement(LocalStyleMutation mutation) => mutation.HadOldValue &&
        mutation.HasNewValue && mutation.AfterRevision > mutation.BeforeRevision &&
        (ReferenceEquals(mutation.Property, LayoutProperties.Left) || ReferenceEquals(mutation.Property, LayoutProperties.Top) ||
         ReferenceEquals(mutation.Property, LayoutProperties.Width) || ReferenceEquals(mutation.Property, LayoutProperties.Height) ||
         ReferenceEquals(mutation.Property, LayoutProperties.MinHeight) || ReferenceEquals(mutation.Property, LayoutProperties.FlexBasis) ||
         ReferenceEquals(mutation.Property, LayoutProperties.MinWidth));

    private static bool ValidateSplitMutationValues(UiElement.LocalGeometryStyleNotification notification)
    {
        SplitContainer split = notification.Split!;
        if (notification.SplitBatches.Count != 2 ||
            !notification.SplitBatches.Any(batch => ReferenceEquals(batch.Element, split.FirstHostForCoordinator)) ||
            !notification.SplitBatches.Any(batch => ReferenceEquals(batch.Element, split.SecondHostForCoordinator))) return false;
        bool horizontal = split.Orientation == SplitOrientation.LeftRight;
        foreach (UiElement.LocalStyleMutationBatch batch in notification.SplitBatches)
        {
            bool first = ReferenceEquals(batch.Element, split.FirstHostForCoordinator);
            bool second = ReferenceEquals(batch.Element, split.SecondHostForCoordinator);
            if (!first && !second) continue;
            foreach (LocalStyleMutation mutation in batch.Mutations)
            {
                object? expected = null;
                if (ReferenceEquals(mutation.Property, LayoutProperties.FlexBasis))
                    expected = LayoutLength.Pixels(first ? split.PreferredFirstSize : 0);
                else if (ReferenceEquals(mutation.Property, horizontal ? LayoutProperties.MinWidth : LayoutProperties.MinHeight))
                    expected = LayoutLength.Pixels(first ? split.FirstPaneMinimum : split.SecondPaneMinimum);
                else if (ReferenceEquals(mutation.Property, horizontal ? LayoutProperties.MinHeight : LayoutProperties.MinWidth))
                    expected = LayoutLength.Pixels(0);
                else return false;
                if (!Equals(expected, mutation.NewValue)) return false;
            }
        }
        return notification.Batches.Any(batch => ReferenceEquals(batch.Element, split.FirstHostForCoordinator) &&
            batch.Mutations.Any(mutation => ReferenceEquals(mutation.Property, LayoutProperties.FlexBasis)));
    }

    private static bool CanReuseSnapshot(StyleReuseSnapshot snapshot, UiRoot root, double? viewportWidth,
        double? viewportHeight, StyleSheet[] authorSheets, StyleSheet[] themeSheets,
        IStyleProperty[] properties, bool eligible) => eligible && ReferenceEquals(snapshot.Root, root) &&
        snapshot.RootOwnerThreadId == root.OwnerThreadId && snapshot.RootAttachment == root.AttachmentVersion &&
        snapshot.ViewportWidth == viewportWidth && snapshot.ViewportHeight == viewportHeight &&
        SameReferences(snapshot.AuthorSheets, authorSheets) && SameReferences(snapshot.ThemeSheets, themeSheets) &&
        SameReferences(snapshot.Properties, properties);

    private static bool SameReferences<T>(T[] left, T[] right) where T : class
    {
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
            if (!ReferenceEquals(left[i], right[i])) return false;
        return true;
    }

    private static bool HasSameNodeStamp(UiNode node, NodeStyleSnapshot snapshot) =>
        node.OwnerThreadId == snapshot.OwnerThreadId && node.AttachmentVersion == snapshot.Attachment &&
        ReferenceEquals(node.Parent, snapshot.Parent) && node.ParentLinkRevision == snapshot.ParentLinkRevision &&
        node.ChildStructureRevision == snapshot.ChildStructureRevision;

    private static NodeStyleSnapshot CaptureNodeSnapshot(UiNode node,
        Dictionary<IStyleProperty, PropertyStyleSnapshot> properties) =>
        new(node.OwnerThreadId, node.AttachmentVersion, node.Parent, node.ParentLinkRevision,
            node.ChildStructureRevision, node is UiElement element ? element.LocalStyle.Revision : 0, properties);

    private static bool TryReuseEffective(UiNode node, IStyleProperty property, Candidate candidate, bool hasCandidate,
        NodeStyleSnapshot previousNode, out IEffectiveStyle result)
    {
        result = default!;
        if (hasCandidate && (!IsReuseValue(candidate.Value) || candidate.Authored is not null) ||
            !previousNode.Properties.TryGetValue(property, out PropertyStyleSnapshot? prior) || prior is null ||
            prior.HasCandidate != hasCandidate || hasCandidate && !SameCandidate(prior.Candidate, candidate)) return false;
        IEffectiveStyle? current = node switch
        {
            UiElement element when TryGetUnderlying(element, property, out IEffectiveStyle value) => value,
            UiText text when text.TryGetEffectiveBoxed(property, out IEffectiveStyle value) => value,
            _ => null
        };
        if (current is null || !ReferenceEquals(current, prior.Output)) return false;
        UiElement? requiredParent = GetRequiredParent(node, property, hasCandidate, candidate);
        if (!ReferenceEquals(requiredParent, prior.ParentInput)) return false;
        if (requiredParent is not null)
        {
            if (!TryGetUnderlying(requiredParent, property, out IEffectiveStyle currentParent) || prior.ParentOutput is null ||
                !Equals(currentParent.ValueUntyped, prior.ParentOutput.ValueUntyped) || currentParent.Source != prior.ParentOutput.Source)
                return false;
        }
        result = prior.Output;
        return true;
    }

    private static UiElement? GetRequiredParent(UiNode node, IStyleProperty property, bool hasCandidate, Candidate candidate)
    {
        if (node is UiText text) return property.Inherited ? text.Parent : null;
        if (node is not UiElement element) return null;
        bool readsParent = hasCandidate
            ? candidate.Keyword == StyleKeyword.Inherit || candidate.Keyword == StyleKeyword.Unset && property.Inherited
            : property.Inherited;
        return readsParent ? element.Parent : null;
    }

    private static bool SameCandidate(Candidate left, Candidate right) =>
        Equals(left.Value, right.Value) && left.Keyword == right.Keyword && left.Source == right.Source &&
        left.Rank == right.Rank && left.Specificity == right.Specificity && left.RuleOrder == right.RuleOrder &&
        left.DeclarationOrder == right.DeclarationOrder && ReferenceEquals(left.Authored, right.Authored) &&
        string.Equals(left.ProjectionKey, right.ProjectionKey, StringComparison.Ordinal) &&
        left.ProjectionOrder == right.ProjectionOrder;

    private static bool IsReuseValue(object? value)
    {
        if (value is null) return true;
        Type type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || type == typeof(string)) return true;
        return type == typeof(RgbColor) || type == typeof(RgbaColor) ||
            type == typeof(LayoutLength) || type == typeof(LayoutInset) || type == typeof(GridPlacement) ||
            type == typeof(TableBorderSpacing) || type == typeof(BorderRadiusTransition) ||
            type == typeof(InsetBoxShadow) || type == typeof(OutlineStyle) ||
            type == typeof(CssVerticalGradient) || type == typeof(GridTrackList) ||
            type == typeof(BackgroundColorKeyframeAnimation);
    }

    private static bool IsSafeReuseValue(object? value) => value is null || value is string ||
        value.GetType().IsPrimitive || value.GetType().IsEnum ||
        value.GetType().Assembly == typeof(StyleResolver).Assembly || value.GetType().Assembly == typeof(RgbColor).Assembly;

    private static bool HasCurrentPropertySet(UiElement row,
        (IStyleProperty Property, StyleEffect? FixedEffect)[] properties)
    {
        if (!HasStyles(row)) return false;
        foreach (UiNode child in row.InternalChildren)
        {
            if (child is not UiElement element || !HasStyles(element)) return false;
            foreach (UiNode text in element.InternalChildren)
                if (text is not UiText uiText || !HasStyles(uiText)) return false;
        }
        return true;

        bool HasStyles(UiNode node)
        {
            foreach (var item in properties)
            {
                bool hasStyle = node switch
                {
                    UiElement element => element.TryGetEffectiveBoxed(item.Property, out _),
                    UiText text => text.TryGetEffectiveBoxed(item.Property, out _),
                    _ => false
                };
                if (!hasStyle) return false;
            }
            return true;
        }
    }

    private static bool IsWithin(UiElement ancestor, UiNode node)
    {
        for (UiElement? current = node as UiElement ?? node.Parent; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static bool CanResolveRegion(UiRoot root, UiNode[] nodes, UiElement region,
        HashSet<IStyleProperty> properties, (IStyleProperty Property, StyleEffect? FixedEffect)[] resolutionProperties,
        List<ActiveRule> authorRules, List<ActiveRule> themeRules, bool hasInlineAuthoredDeclarations)
    {
        UiElement? parent = region.Parent;
        if (root.StyleDiagnostics.Count != 0 || root.StyleDiagnosticsTruncated ||
            root.OwnerThreadId is not int ownerThreadId || region.OwnerThreadId != ownerThreadId ||
            root.HasDetachingSubtree() || region.IsDisposed || region.HasDetachingSubtree() || parent is null ||
            !nodes.Contains(region, ReferenceEqualityComparer.Instance) ||
            hasInlineAuthoredDeclarations || resolutionProperties.Any(item => item.FixedEffect is null))
            return false;
        foreach (IStyleProperty property in properties)
            if (!parent.TryGetUnderlyingEffectiveBoxed(property, out _)) return false;
        foreach (ActiveRule active in authorRules.Concat(themeRules))
            if (active.Rule.Declarations.Any(declaration => declaration is AuthoredCssDeclaration)) return false;

        return true;
    }

    public T GetEffective<T>(UiElement element, StyleProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(element); ArgumentNullException.ThrowIfNull(property);
        if (!element.TryGetEffective(property, out var effective))
            throw new InvalidOperationException("Effective styles are available after the root's first completed style update.");
        return effective.Value;
    }

    public T GetEffective<T>(UiText text, StyleProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(text); ArgumentNullException.ThrowIfNull(property);
        if (!text.TryGetEffective(property, out var effective))
            throw new InvalidOperationException("Effective styles are available after the root's first completed style update.");
        return effective.Value;
    }

    private static IEffectiveStyle ResolveText(UiText text, IStyleProperty property)
    {
        if (property.Inherited && text.Parent is UiElement parent && TryGetUnderlying(parent, property, out var inherited))
            return property.MakeEffective(inherited.ValueUntyped, new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent));
        return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));
    }

    private static void VerifyViewportDimensions(IEnumerable<StyleSheet> sheets, double? width, double? height)
    {
        bool needsHeight = false;
        foreach (var sheet in sheets)
            foreach (var rule in sheet.Rules)
            {
                if (!width.HasValue && rule.MinWidth.HasValue)
                    throw new InvalidOperationException("A viewport width is required to resolve width-dependent style rules.");
                if (rule.ViewportRanges is not { } ranges) continue;
                foreach (var range in ranges)
                {
                    if (!width.HasValue && (range.MinWidth.HasValue || range.MaxWidth.HasValue))
                        throw new InvalidOperationException("A viewport width is required to resolve width-dependent style rules.");
                    if (!height.HasValue && (range.MinHeight.HasValue || range.MaxHeight.HasValue))
                        needsHeight = true;
                }
            }
        if (needsHeight)
            throw new InvalidOperationException("A viewport height is required to resolve height-dependent style rules.");
    }

    private static List<ActiveRule> CollectRules(IReadOnlyList<StyleSheet> sheets, HashSet<IStyleProperty> properties,
        double? viewportWidth, double? viewportHeight)
    {
        var activeRules = new List<ActiveRule>();
        int ruleOrder = 0;
        foreach (var sheet in sheets)
            foreach (var rule in sheet.Rules)
            {
                if (RuleMatches(rule.MinWidth, rule.ViewportRanges, viewportWidth, viewportHeight))
                    activeRules.Add(new(rule, ruleOrder));
                ruleOrder++;
                // Inactive rules still contribute the effective property keys.
                foreach (var declaration in rule.Declarations)
                    if (declaration is IStyleDeclaration typed) properties.Add(typed.PropertyUntyped);
                    else if (declaration is AuthoredCssDeclaration { Kind: AuthoredCssDeclarationKind.DeferredLonghand } authored &&
                        authored.TargetProperty is { } property) properties.Add(property);
                    else if (declaration is AuthoredCssDeclaration { Kind: AuthoredCssDeclarationKind.DeferredShorthand, ShorthandTargets: { } targets })
                        foreach (var target in targets) properties.Add(target.Property);
            }
        return activeRules;
    }

    private static CascadeWinners BuildWinners(UiElement element, List<ActiveRule> themeRules, List<ActiveRule> authorRules)
    {
        var winners = new CascadeWinners();
        AddFrameworkDefaults(element, winners.Typed);
        AddRuleCandidates(element, winners, themeRules, StyleOrigin.Theme);
        AddRuleCandidates(element, winners, authorRules, StyleOrigin.Author);
        var inlineDeclarations = element.InlineStyle.Declarations;
        for (var inlineDeclarationIndex = 0; inlineDeclarationIndex < inlineDeclarations.Count; inlineDeclarationIndex++)
        {
            object declaration = inlineDeclarations[inlineDeclarationIndex];
            bool important = declaration switch { IStyleDeclaration typed => typed.Important, AuthoredCssDeclaration authored => authored.Important, _ => false };
            AddCandidate(winners, declaration, StyleOrigin.Inline, null,
                important ? InlineImportantRank : 3, default, int.MaxValue, inlineDeclarationIndex, element.InlineStyle);
        }
        foreach (var local in element.LocalStyle.Entries)
            AddPropertyCandidate(winners.Typed, local.Key, new Candidate(local.Value, StyleKeyword.Value,
                new StyleSource(StyleOrigin.Local), 7, default, int.MaxValue, local.Order));
        return winners;
    }

    private static bool IsBackgroundColorImportant(CascadeWinners winners)
    {
        bool hasTyped = winners.Typed.TryGetValue(StyleProperties.BackgroundColor, out Candidate typed);
        if (winners.Deferred.TryGetValue(StyleProperties.BackgroundColor, out Candidate deferred) && deferred.Authored is not null &&
            (!hasTyped || Compare(deferred, typed) > 0))
            return deferred.Rank is AuthorImportantRank or InlineImportantRank;
        return hasTyped && (typed.Rank is AuthorImportantRank or InlineImportantRank);
    }

    private static void AddRuleCandidates(UiElement element, CascadeWinners winners, List<ActiveRule> activeRules, StyleOrigin origin)
    {
        bool isAuthor = origin == StyleOrigin.Author;
        foreach (var (rule, ruleOrder) in activeRules)
        {
            if (!rule.Selector.TryMatch(element, out var specificity)) continue;
            for (int declarationIndex = 0; declarationIndex < rule.Declarations.Count; declarationIndex++)
            {
                object declaration = rule.Declarations[declarationIndex];
                bool important = isAuthor && (declaration switch { IStyleDeclaration typed => typed.Important, AuthoredCssDeclaration authored => authored.Important, _ => false });
                AddCandidate(winners, declaration, origin, rule.SelectorText,
                    isAuthor ? (important ? AuthorImportantRank : 2) : 1, specificity, ruleOrder, declarationIndex);
            }
        }
    }

    private static bool RuleMatches(double? minWidth, IReadOnlyList<ViewportRange>? ranges, double? width, double? height)
    {
        if (minWidth is double minimum && width < minimum) return false;
        if (ranges is null) return true;
        for (int index = 0; index < ranges.Count; index++)
            if (ranges[index].Matches(width, height)) return true;
        return false;
    }

    private static void AddCandidate(CascadeWinners winners, object declaration, StyleOrigin origin, string? selector,
        int rank, Specificity specificity, int ruleOrder, int declarationOrder, InlineStyle? inlineOwner = null)
    {
        if (declaration is IStyleDeclaration typed)
        {
            AddPropertyCandidate(winners.Typed, typed.PropertyUntyped,
                MakeCandidate(typed, origin, selector, rank, specificity, ruleOrder, declarationOrder));
            return;
        }
        if (declaration is not AuthoredCssDeclaration authored) return;
        var candidate = new Candidate(authored.Value, authored.Keyword,
            new StyleSource(origin, selector, ruleOrder, declarationOrder), rank, specificity, ruleOrder, declarationOrder, authored);
        if (authored.Kind == AuthoredCssDeclarationKind.CustomProperty)
        {
            if (!winners.Custom.TryGetValue(authored.Key, out var old) || Compare(candidate, old) > 0) winners.Custom[authored.Key] = candidate;
        }
        else if (authored.TargetProperty is { } property)
            AddPropertyCandidate(winners.Deferred, property, candidate);
        else if (authored.Kind == AuthoredCssDeclarationKind.DeferredShorthand && authored.ShorthandTargets is { } targets)
            for (int projectionOrder = 0; projectionOrder < targets.Count; projectionOrder++)
            {
                var target = targets[projectionOrder];
                if (inlineOwner is not null && !inlineOwner.IsAuthoredTargetActive(authored, target.Property)) continue;
                var projection = candidate with { ProjectionKey = target.Key, ProjectionOrder = projectionOrder };
                if (!winners.Deferred.TryGetValue(target.Property, out var previousProjection) || Compare(projection, previousProjection) > 0)
                    winners.Deferred[target.Property] = projection;
            }
    }

    private static IEffectiveStyle ResolveWithDeferred(UiElement element, IStyleProperty property, bool hasFixedMetadata,
        CascadeWinners winners, Dictionary<string, ComputedCustomValue> customValues,
        ResolutionBudget budget, ref Dictionary<AuthoredCssDeclaration, ShorthandResolution>? shorthandResults,
        List<StyleResolutionDiagnostic> diagnostics, ref bool diagnosticsTruncated)
    {
        if (!winners.Deferred.TryGetValue(property, out var deferred) || deferred.Authored is not { } authored)
            return Resolve(element, property, winners.Typed, hasFixedMetadata);

        bool hasTyped = winners.Typed.TryGetValue(property, out var typed);
        if (hasTyped && Compare(typed, deferred) >= 0) return Resolve(element, property, winners.Typed, hasFixedMetadata);

        if (ReferenceEquals(property, StyleProperties.Transition))
        {
            // Transition metadata deliberately does not participate in custom-property substitution.
            try
            {
                if (authored.Tokens?.Tokens.Any(CssAuthoredTokens.IsVarFunction) == true)
                    throw new FormatException("The transition property does not accept var().");
                CompiledValue parsed = CssSelectedValueParser.Parse(authored.Key, authored.Value);
                object? decoded = authored.DecodeDeferred(parsed);
                if (property.IsValidBoxed(decoded)) return property.MakeEffective(decoded!, deferred.Source);
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException or InvalidDataException)
            { AddDiagnostic(element, authored, error.Message, diagnostics, ref diagnosticsTruncated); }
            return ResolveUnset(element, property, deferred.Source);
        }

        if (authored.Kind == AuthoredCssDeclarationKind.DeferredShorthand ||
            ReferenceEquals(authored.TargetProperty, LayoutProperties.Gap))
        {
            shorthandResults ??= new(ReferenceEqualityComparer.Instance);
            if (!shorthandResults.TryGetValue(authored, out var result))
            {
                result = ResolveShorthand(authored, customValues, budget);
                shorthandResults.Add(authored, result);
                if (!result.Valid)
                    AddDiagnostic(element, authored, result.Reason ?? "The substituted shorthand is invalid.", diagnostics, ref diagnosticsTruncated);
            }
            if (result.Valid && result.Values.TryGetValue(deferred.ProjectionKey ?? authored.Key, out var selected))
                return selected.Keyword == StyleKeyword.Value
                    ? property.MakeEffective(selected.Value!, deferred.Source)
                    : ApplyReset(element, property, selected.Keyword, deferred.Source);
            return ResolveUnset(element, property, deferred.Source);
        }

        string? reason = null;
        if (authored.Tokens is { } tokens && TrySubstitute(tokens, customValues, new SubstitutionContext(), budget,
            out string substituted, out _, out reason))
        {
            try
            {
                var classification = CssSelectedValueParser.ClassifyCssWideKeyword(substituted);
                if (CssSelectedValueParser.TryGetStyleKeyword(classification, out StyleKeyword keyword))
                    return ApplyReset(element, property, keyword, deferred.Source);
                if (classification is CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert or CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer)
                {
                    reason = $"The substituted CSS-wide keyword '{GetUnsupportedCssWideKeyword(classification)}' is unsupported.";
                }
                else
                {
                    CompiledValue parsed = CssSelectedValueParser.Parse(authored.Key, substituted);
                    object? decoded = authored.DecodeDeferred(parsed);
                    if (property.IsValidBoxed(decoded)) return property.MakeEffective(decoded!, deferred.Source);
                    reason = "Variable substitution produced a value that is invalid for this property.";
                }
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException or
                InvalidDataException or CssSelectedValueParser.CssMathLimitException)
            { reason = error.Message; }
        }
        reason ??= "Variable substitution produced a value that is invalid for this property.";
        AddDiagnostic(element, authored, reason, diagnostics, ref diagnosticsTruncated);
        return ResolveUnset(element, property, deferred.Source);
    }

    private static ShorthandResolution ResolveShorthand(AuthoredCssDeclaration authored,
        Dictionary<string, ComputedCustomValue> customValues, ResolutionBudget budget)
    {
        string? reason = null;
        if (authored.Tokens is null || !TrySubstitute(authored.Tokens, customValues, new SubstitutionContext(), budget,
            out string substituted, out _, out reason))
            return new(false, new(StringComparer.Ordinal), reason ?? "Variable substitution produced an invalid shorthand.");
        try
        {
            var classification = CssSelectedValueParser.ClassifyCssWideKeyword(substituted);
            if (classification is CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert or CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer)
                return new(false, new(StringComparer.Ordinal), $"The substituted CSS-wide keyword '{GetUnsupportedCssWideKeyword(classification)}' is unsupported.");
            if (CssSelectedValueParser.TryGetStyleKeyword(classification, out StyleKeyword keyword))
            {
                var keywordValues = new Dictionary<string, (StyleKeyword Keyword, object? Value)>(StringComparer.Ordinal);
                if (authored.ShorthandTargets is { } keywordTargets)
                    foreach (var target in keywordTargets) keywordValues[target.Key] = (keyword, null);
                else
                    keywordValues[authored.Key] = (keyword, null);
                return new(true, keywordValues, null);
            }
            var values = new Dictionary<string, (StyleKeyword Keyword, object? Value)>(StringComparer.Ordinal);
            if (authored.ShorthandTargets is not { } targets)
            {
                // Old deferred gap records decode a single number shared by all projected candidates.
                object? decoded = authored.DecodeDeferred(CssSelectedValueParser.Parse(authored.Key, substituted));
                if (!authored.TargetProperty!.IsValidBoxed(decoded))
                    throw new FormatException("Variable substitution produced a value that is invalid for this property.");
                values[authored.Key] = (StyleKeyword.Value, decoded);
                return new(true, values, null);
            }
            foreach (var expanded in CssSelectedValueParser.ExpandShorthand(authored.Key, substituted, StyleKeyword.Value))
            {
                var target = targets.First(binding => binding.Key == expanded.Key);
                CompiledValue parsed = CssSelectedValueParser.Parse(expanded.Key, expanded.Value);
                object? decoded = target.Decode(parsed);
                if (!target.Property.IsValidBoxed(decoded)) throw new FormatException($"Variable substitution produced a value invalid for '{expanded.Key}'.");
                values[expanded.Key] = (StyleKeyword.Value, decoded);
            }
            if (values.Count != targets.Count)
                throw new FormatException("The substituted shorthand did not produce every registered target.");
            return new(true, values, null);
        }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException or
            InvalidDataException or CssSelectedValueParser.CssMathLimitException)
        { return new(false, new(StringComparer.Ordinal), error.Message); }
    }

    private static void AddDiagnostic(UiElement element, AuthoredCssDeclaration authored, string reason,
        List<StyleResolutionDiagnostic> diagnostics, ref bool diagnosticsTruncated)
    {
        if (diagnostics.Count < 256)
        {
            var location = authored.SourceLocation;
            diagnostics.Add(new StyleResolutionDiagnostic(element, authored.Key, authored.Identity, reason,
                location?.File, location?.Line, location?.Column));
        }
        else diagnosticsTruncated = true;
    }

    private static IEffectiveStyle ResolveUnset(UiElement element, IStyleProperty property, StyleSource source)
        => ApplyReset(element, property, StyleKeyword.Unset, source);

    private static IEffectiveStyle ApplyReset(UiElement element, IStyleProperty property, StyleKeyword keyword, StyleSource source)
    {
        if (keyword == StyleKeyword.Initial)
            return property.MakeEffective(property.InitialBoxed, source);
        if (keyword == StyleKeyword.Inherit || keyword == StyleKeyword.Unset && property.Inherited)
        {
            if (element.Parent is UiElement parent && TryGetUnderlying(parent, property, out var inherited))
                return property.MakeEffective(inherited.ValueUntyped, new StyleSource(StyleOrigin.Inherited,
                    source.Selector, source.RuleOrder, source.DeclarationOrder, parent));
            return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));
        }
        return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));
    }

    private static string GetUnsupportedCssWideKeyword(CssSelectedValueParser.CssWideKeywordKind kind)
    {
        return kind switch
        {
            CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert => "revert",
            CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer => "revert-layer",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private static Dictionary<string, ComputedCustomValue> ComputeCustomProperties(CascadeWinners winners,
        Dictionary<string, ComputedCustomValue>? inherited, ResolutionBudget budget)
    {
        Dictionary<string, ComputedCustomValue>? inheritedComputed = inherited?.ToDictionary(pair => pair.Key,
            pair => pair.Value.IsValid ? pair.Value with { ReferenceHeight = 0 } : pair.Value,
            StringComparer.Ordinal);
        var local = winners.Custom;
        if (local.Count == 0) return inheritedComputed ?? new(StringComparer.Ordinal);
        var computed = inheritedComputed is null
            ? new Dictionary<string, ComputedCustomValue>(StringComparer.Ordinal)
            : new Dictionary<string, ComputedCustomValue>(inheritedComputed, StringComparer.Ordinal);
        var cyclic = FindCyclicCustomProperties(local, budget, out var dependencyFirstOrder, out var workLimited);
        var resolving = new HashSet<string>(StringComparer.Ordinal);
        var visits = new Dictionary<string, ComputedCustomValue>(StringComparer.Ordinal);
        ComputedCustomValue ResolveName(string name)
        {
            if (workLimited.Contains(name)) return ComputedCustomValue.InvalidValue("CSS variable aggregate token-visit budget exhausted during custom-property analysis.");
            if (cyclic.Contains(name)) return ComputedCustomValue.InvalidValue($"Custom property '{name}' participates in a variable cycle.");
            if (!local.TryGetValue(name, out var candidate))
                return inheritedComputed is not null && inheritedComputed.TryGetValue(name, out var inheritedValue)
                    ? inheritedValue : ComputedCustomValue.InvalidValue($"Custom property '{name}' is missing.");
            if (visits.TryGetValue(name, out var cached)) return cached;
            if (!resolving.Add(name)) return ComputedCustomValue.InvalidValue($"Custom property '{name}' participates in a variable cycle.");
            ComputedCustomValue result;
            if (candidate.Keyword == StyleKeyword.Initial) result = ComputedCustomValue.InvalidValue($"Custom property '{name}' has the initial guaranteed-invalid value.");
            else if (candidate.Keyword is StyleKeyword.Inherit or StyleKeyword.Unset)
                result = inheritedComputed is not null && inheritedComputed.TryGetValue(name, out var inheritedValue)
                    ? inheritedValue
                    : ComputedCustomValue.InvalidValue($"Custom property '{name}' has no inherited value.");
            else if (candidate.Authored?.Tokens is { } tokens)
            {
                if (TrySubstitute(new CssTokenView(tokens.Source, tokens.Tokens, 0, tokens.Tokens.Count),
                    inheritedComputed, local, ResolveName, 0, new SubstitutionContext(), budget,
                    out string text, out int referenceHeight, out string? failure))
                {
                    try { result = new(true, text, CssAuthoredTokens.Create(text, 4_096, 16_384), referenceHeight); }
                    catch (FormatException error) { result = ComputedCustomValue.InvalidValue(error.Message); }
                }
                else result = ComputedCustomValue.InvalidValue(failure ?? $"Custom property '{name}' is invalid.");
            }
            else result = ComputedCustomValue.InvalidValue($"Custom property '{name}' has no retained token value.");
            resolving.Remove(name);
            visits[name] = result;
            return result;
        }

        foreach (var name in dependencyFirstOrder) computed[name] = ResolveName(name);
        return computed;
    }

    private static HashSet<string> FindCyclicCustomProperties(Dictionary<string, Candidate> local,
        ResolutionBudget budget, out List<string> dependencyFirstOrder, out HashSet<string> workLimited)
    {
        var edges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var reverseEdges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var cyclic = new HashSet<string>(StringComparer.Ordinal);
        workLimited = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>(local.Count);
        foreach (var (name, candidate) in local)
        {
            var references = new HashSet<string>(StringComparer.Ordinal);
            if (candidate.Authored?.Tokens is { } tokens)
                for (int i = 0; i < tokens.Tokens.Count; i++)
                {
                    if (!budget.Visit())
                    {
                        workLimited.UnionWith(local.Keys);
                        order.AddRange(local.Keys);
                        dependencyFirstOrder = order;
                        return cyclic;
                    }
                    if (CssAuthoredTokens.IsVarFunction(tokens.Tokens[i]) && TryReadVar(tokens.Tokens, i, out string reference, out _, out _) &&
                        local.ContainsKey(reference) && references.Add(reference))
                    {
                        if (!reverseEdges.TryGetValue(reference, out var dependents))
                        {
                            dependents = new HashSet<string>(StringComparer.Ordinal);
                            reverseEdges.Add(reference, dependents);
                        }
                        dependents.Add(name);
                    }
                }
            edges[name] = references;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var traversal = new List<(string Name, HashSet<string>.Enumerator Neighbours)>();
        foreach (string root in local.Keys)
        {
            if (!visited.Add(root)) continue;
            traversal.Add((root, edges[root].GetEnumerator()));
            while (traversal.Count != 0)
            {
                int last = traversal.Count - 1;
                var frame = traversal[last];
                HashSet<string>.Enumerator neighbours = frame.Neighbours;
                if (neighbours.MoveNext())
                {
                    traversal[last] = (frame.Name, neighbours);
                    string next = neighbours.Current;
                    if (visited.Add(next)) traversal.Add((next, edges[next].GetEnumerator()));
                    continue;
                }

                neighbours.Dispose();
                traversal.RemoveAt(last);
                order.Add(frame.Name);
            }
        }

        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var componentStack = new List<string>();
        var component = new List<string>();
        for (int i = order.Count - 1; i >= 0; i--)
        {
            string root = order[i];
            if (!assigned.Add(root)) continue;
            componentStack.Add(root);
            component.Clear();
            while (componentStack.Count != 0)
            {
                int last = componentStack.Count - 1;
                string current = componentStack[last];
                componentStack.RemoveAt(last);
                component.Add(current);
                if (reverseEdges.TryGetValue(current, out var dependents))
                    foreach (string next in dependents)
                        if (assigned.Add(next)) componentStack.Add(next);
            }

            if (component.Count > 1 || edges[root].Contains(root)) cyclic.UnionWith(component);
        }

        dependencyFirstOrder = order;
        return cyclic;
    }

    private static bool TrySubstitute(CssAuthoredTokens value,
        Dictionary<string, ComputedCustomValue> customValues, SubstitutionContext context,
        ResolutionBudget budget, out string output, out int referenceHeight, out string? reason) =>
        TrySubstitute(new CssTokenView(value.Source, value.Tokens, 0, value.Tokens.Count), customValues, null,
            name => customValues.TryGetValue(name, out var found) ? found : ComputedCustomValue.InvalidValue($"Custom property '{name}' is missing."),
            0, context, budget, out output, out referenceHeight, out reason);

    private static bool TrySubstitute(CssTokenView value, Dictionary<string, ComputedCustomValue>? inherited,
        Dictionary<string, Candidate>? local, Func<string, ComputedCustomValue> resolveCustom, int fallbackDepth,
        SubstitutionContext context, ResolutionBudget budget, out string output, out int referenceHeight, out string? reason)
    {
        var tokens = value.Tokens;
        var result = new System.Text.StringBuilder();
        referenceHeight = 0;
        bool boundaryBeforeNext = false;
        bool pendingWhitespace = false;
        var expectedTokens = new List<(CssAuthoredTokenKind Kind, string Value, bool Spaced)>();
        static string Signature(CssAuthoredToken token) => token.Kind is CssAuthoredTokenKind.Identifier or CssAuthoredTokenKind.Function or CssAuthoredTokenKind.Hash or CssAuthoredTokenKind.AtKeyword
            ? token.Decoded ?? token.Text
            : token.Text;
        void AddExpected(CssAuthoredToken token, bool forceBoundary = false)
        {
            if (token.Kind == CssAuthoredTokenKind.Whitespace) { pendingWhitespace = true; return; }
            expectedTokens.Add((token.Kind, Signature(token), expectedTokens.Count > 0 && (pendingWhitespace || forceBoundary)));
            pendingWhitespace = false;
        }
        bool Append(string text, bool addBoundary)
        {
            bool needsSpace = addBoundary && result.Length > 0 && result[^1] != ' ' && text.Length > 0 && text[0] != ' ';
            if (result.Length + text.Length + (needsSpace ? 1 : 0) > 16_384) return false;
            if (needsSpace) result.Append(' ');
            result.Append(text);
            return true;
        }
        for (int i = value.Start; i < value.End; i++)
        {
            if (!budget.Visit() || ++context.Visits > 16_384)
            { output = string.Empty; referenceHeight = 0; reason = "CSS variable token-visit budget exhausted."; return false; }
            var token = tokens[i];
            if (!CssAuthoredTokens.IsVarFunction(token))
            {
                bool addBoundary = boundaryBeforeNext && token.Kind != CssAuthoredTokenKind.Whitespace;
                if (!Append(CssAuthoredTokens.SerializeToken(token), addBoundary))
                { output = string.Empty; reason = "CSS variable substitution exceeds 16,384 UTF-16 characters."; return false; }
                AddExpected(token, addBoundary);
                boundaryBeforeNext = false;
                continue;
            }
            if (fallbackDepth >= 128 || !TryReadVar(tokens, i, out string name, out int comma, out int close))
            { output = string.Empty; referenceHeight = 0; reason = fallbackDepth >= 128 ? "CSS variable fallback nesting exceeds the token framing limit." : "A var() argument is malformed."; return false; }
            ComputedCustomValue resolved = resolveCustom(name);
            string replacement;
            int selectedHeight;
            if (resolved.IsValid)
            {
                selectedHeight = 1 + resolved.ReferenceHeight;
                if (selectedHeight > 32)
                { output = string.Empty; referenceHeight = 0; reason = "CSS variable reference depth exceeds 32."; return false; }
                replacement = resolved.Text;
            }
            else if (comma >= 0)
            {
                if (!TrySubstitute(new CssTokenView(value.Source, tokens, comma + 1, close), inherited, local, resolveCustom, fallbackDepth + 1, context, budget,
                    out replacement, out int fallbackHeight, out reason)) { output = string.Empty; referenceHeight = 0; return false; }
                selectedHeight = 1 + fallbackHeight;
                if (selectedHeight > 32)
                { output = string.Empty; referenceHeight = 0; reason = "CSS variable reference depth exceeds 32."; return false; }
            }
            else { output = string.Empty; referenceHeight = 0; reason = resolved.InvalidReason ?? $"Custom property '{name}' is invalid and has no fallback."; return false; }
            referenceHeight = Math.Max(referenceHeight, selectedHeight);

            if (replacement.Length != 0)
            {
                if (!Append(replacement, true))
                { output = string.Empty; referenceHeight = 0; reason = "CSS variable substitution exceeds 16,384 UTF-16 characters."; return false; }
                try
                {
                    var replacementTokens = CssAuthoredTokens.TokenizeExpanded(replacement);
                    bool firstReplacementToken = true;
                    foreach (var replacementToken in replacementTokens)
                    {
                        if (!budget.Visit() || ++context.Visits > 16_384)
                        { output = string.Empty; referenceHeight = 0; reason = "CSS variable token-visit budget exhausted."; return false; }
                        AddExpected(replacementToken, firstReplacementToken);
                        if (replacementToken.Kind != CssAuthoredTokenKind.Whitespace) firstReplacementToken = false;
                    }
                }
                catch (FormatException error) { output = string.Empty; reason = error.Message; return false; }
            }
            else pendingWhitespace = true;
            boundaryBeforeNext = true;
            i = close;
        }
        output = CssAuthoredTokens.TrimWhitespace(result.ToString());
        if (output.Length > 16_384)
            { referenceHeight = 0; reason = "CSS variable substitution exceeds 16,384 UTF-16 characters."; return false; }
        try
        {
            var expanded = CssAuthoredTokens.TokenizeExpanded(output);
            if (expanded.Count > 4_096 || context.Visits + expanded.Count > 16_384)
            { referenceHeight = 0; reason = "CSS variable substitution exceeds its output-token or token-visit limit."; return false; }
            var actualTokens = new List<(CssAuthoredTokenKind Kind, string Value, bool Spaced)>();
            bool actualWhitespace = false;
            for (int i = 0; i < expanded.Count; i++)
            {
                if (!budget.Visit() || ++context.Visits > 16_384)
                { referenceHeight = 0; reason = "CSS variable token-visit budget exhausted."; return false; }
                var expandedToken = expanded[i];
                if (expandedToken.Kind == CssAuthoredTokenKind.Whitespace) { actualWhitespace = true; continue; }
                if (CssAuthoredTokens.IsVarFunction(expandedToken))
                { referenceHeight = 0; reason = "CSS variable substitution left an unresolved var() token."; return false; }
                actualTokens.Add((expandedToken.Kind, Signature(expandedToken), actualTokens.Count > 0 && actualWhitespace));
                actualWhitespace = false;
            }
            if (!actualTokens.SequenceEqual(expectedTokens))
            { referenceHeight = 0; reason = "CSS variable substitution changed the token sequence during safe serialisation."; return false; }
        }
        catch (FormatException error) { referenceHeight = 0; reason = error.Message; return false; }
        reason = null;
        return true;
    }

    private static bool TryReadVar(IReadOnlyList<CssAuthoredToken> tokens, int start, out string name, out int comma, out int close)
    {
        name = string.Empty; comma = -1;
        close = CssAuthoredTokens.FindClose(tokens, start);
        int cursor = CssAuthoredTokens.SkipWhitespace(tokens, start + 1, close);
        if (cursor >= close || tokens[cursor].Kind != CssAuthoredTokenKind.Identifier) return false;
        name = tokens[cursor].Decoded ?? tokens[cursor].Text;
        if (!CssAuthoredTokens.IsCustomPropertyName(name)) return false;
        cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor + 1, close);
        if (cursor == close) return true;
        if (tokens[cursor].Text != ",") return false;
        comma = cursor;
        return true;
    }


    private static IEffectiveStyle Resolve(UiElement element, IStyleProperty property,
        Dictionary<IStyleProperty, Candidate> winners, bool hasFixedMetadata)
    {
        var hasWinner = winners.TryGetValue(property, out var winner);
        bool readParentEffective = !hasFixedMetadata || (hasWinner
            ? winner.Keyword == StyleKeyword.Inherit || winner.Keyword == StyleKeyword.Unset && property.Inherited
            : property.Inherited);
        IEffectiveStyle parentEffective = default!;
        var hasParent = element.Parent is UiElement parent && readParentEffective && TryGetUnderlying(parent, property, out parentEffective);
        var parentValue = hasParent ? parentEffective.ValueUntyped : null;

        object? value;
        StyleSource source;
        if (hasWinner)
        {
            var selected = winner;
            if (selected.Keyword == StyleKeyword.Value)
                return property.MakeEffective(selected.Value!, selected.Source);
            return ApplyReset(element, property, selected.Keyword, selected.Source);
        }
        else if (property.Inherited && hasParent) { value = parentValue; source = new StyleSource(StyleOrigin.Inherited, InheritedFrom: element.Parent); }
        else { value = property.InitialBoxed; source = new StyleSource(StyleOrigin.Initial); }
        return property.MakeEffective(value!, source);
    }

    private static bool TryGetUnderlying(UiElement element, IStyleProperty property, out IEffectiveStyle value) =>
        ReferenceEquals(property, StyleProperties.BorderRadius) || ReferenceEquals(property, StyleProperties.BackgroundColor) ||
            ReferenceEquals(property, StyleProperties.Transition)
            ? element.TryGetUnderlyingEffectiveBoxed(property, out value)
            : element.TryGetEffectiveBoxed(property, out value);

    private static void AddFrameworkDefaults(UiElement element, Dictionary<IStyleProperty, Candidate> winners)
    {
        if (element is ScrollPanel)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelRootDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelRootDirection));
        }
        else if (element.Parent is ScrollPanel wrapperOwner && wrapperOwner.OwnsWrapper(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelWrapperDisplay));
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelWrapperFlexGrow));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelWrapperFlexBasis));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelWrapperMinWidth));
        }
        else if (element.Parent is UiElement viewportWrapper &&
            viewportWrapper.Parent is ScrollPanel viewportOwner && viewportOwner.OwnsViewport(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportDisplay));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportMinWidth));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportMinHeight));
            AddWinner(winners, LayoutProperties.MaxWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportMaxWidth));
            AddWinner(winners, LayoutProperties.MaxHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportMaxHeight));
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportPaddingTop));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportPaddingRight));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportPaddingBottom));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportPaddingLeft));
            AddWinner(winners, StyleProperties.BorderRadius, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportBorderRadius));
            AddWinner(winners, LayoutProperties.OverflowY, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelViewportOverflowY));
        }
        else if (element.Parent is ScrollViewport contentViewport &&
            contentViewport.Parent is UiElement contentWrapper && contentWrapper.Parent is ScrollPanel contentOwner && contentOwner.OwnsContent(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelContentDisplay));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelContentWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelContentHeight));
        }
        else if (element is ScrollBar verticalBar &&
            element.Parent is ScrollPanel verticalOwner && verticalOwner.OwnsVerticalBar(element) && verticalBar.Orientation == ScrollBarOrientation.Vertical)
        {
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelVerticalBarFlexShrink));
        }
        else if (element is ScrollBar horizontalBar &&
            element.Parent is UiElement horizontalWrapper && horizontalWrapper.Parent is ScrollPanel horizontalOwner &&
            horizontalOwner.OwnsWrapper(horizontalWrapper) && horizontalOwner.OwnsHorizontalBar(element) && horizontalBar.Orientation == ScrollBarOrientation.Horizontal)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelHorizontalBarDisplay));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelHorizontalBarWidth));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.ScrollPanelHorizontalBarFlexShrink));
        }
        else if (element is Calendar)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootDirection));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootGap));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootHeight));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootFlexBasis));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootMinHeight));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRootFlexShrink));
        }
        else if (element.HasClass("calendar-layout-row") && element.Parent is Calendar rowOwner && rowOwner.OwnsLayoutPart(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowDirection));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowGap));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowHeight));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowFlexBasis));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowMinHeight));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarRowFlexShrink));
        }
        else if (element.HasClass("calendar-layout-cell") && element.Parent is UiElement calendarRow &&
            calendarRow.HasClass("calendar-layout-row") && calendarRow.Parent is Calendar cellOwner && cellOwner.OwnsLayoutPart(element))
        {
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(cellOwner.IsMonthLabel(element)
                ? FrameworkStyleDefaults.CalendarMonthFlexGrow
                : FrameworkStyleDefaults.CalendarCellFlexGrow));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarCellFlexBasis));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarCellMinWidth));
        }
        else if (element is DatePicker)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.DatePickerDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.DatePickerDirection));
        }
        else if (element is NumericUpDown || element is DomainUpDown || element is ComboBox)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperDirection));
        }
        else if (element is TextBox stepperEditor && stepperEditor.HasClass("stepper-editor") && IsStepperEditor(stepperEditor))
        {
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperEditorFlexGrow));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperEditorFlexShrink));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperEditorMinWidth));
        }
        else if (element is Button stepperButton && stepperButton.HasClass("stepper-button") && IsStepperButton(stepperButton))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperButtonWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperButtonMinWidth));
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperButtonFlexGrow));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.StepperButtonFlexShrink));
        }
        else if (element is TimePicker)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerDirection));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerHeight));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerMinWidth));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerMinHeight));
        }
        else if (element.HasClass("time-picker-column") && element.Parent is TimePicker columnOwner && columnOwner.OwnsStylePart(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerColumnDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerColumnDirection));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerColumnWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerColumnHeight));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerColumnMinWidth));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerColumnMinHeight));
        }
        else if (element is Label && element.HasClass("time-picker-label") && IsTimePickerColumnPart(element))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerLabelWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerLabelHeight));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerLabelMinHeight));
        }
        else if (element is ColourPicker)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerDirection));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerGap));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerMinWidth));
        }
        else if (element.HasClass("colour-picker-row") && element.Parent is ColourPicker colourRowOwner && colourRowOwner.OwnsStylePart(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowDirection));
            AddWinner(winners, LayoutProperties.AlignItems, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowAlignItems));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowGap));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowMinWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowHeight));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerRowMinHeight));
        }
        else if (element is Slider && element.HasClass("colour-picker-slider") && IsColourPickerRowPart(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSliderDisplay));
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSliderFlexGrow));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSliderFlexShrink));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSliderFlexBasis));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSliderMinWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSliderHeight));
        }
        else if (element is Label colourLabel && IsColourPickerLabel(colourLabel))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerLabelDisplay));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(colourLabel.HasClass("colour-picker-name")
                ? FrameworkStyleDefaults.ColourPickerNameWidth : FrameworkStyleDefaults.ColourPickerValueWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(colourLabel.HasClass("colour-picker-name")
                ? FrameworkStyleDefaults.ColourPickerNameMinWidth : FrameworkStyleDefaults.ColourPickerValueMinWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerLabelHeight));
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerLabelFlexGrow));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerLabelFlexShrink));
        }
        else if (element is Rectangle swatch && swatch.HasClass("colour-picker-swatch") && IsColourPickerSwatch(swatch))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchDisplay));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchMinWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchHeight));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchMinHeight));
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchFlexGrow));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourPickerSwatchFlexShrink));
        }
        // These parts also carry the general stepper roles, so apply their more specific dimensions additively.
        if (element is NumericUpDown timeField && timeField.HasClass("time-picker-field") && IsTimePickerColumnPart(timeField))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerFieldWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerFieldHeight));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerFieldMinWidth));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerFieldMinHeight));
        }
        if (element is TextBox timeEditor && timeEditor.HasClass("time-picker-editor") && IsTimePickerEditor(timeEditor))
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.TimePickerEditorHeight));
        if (element is Button calendarDay && calendarDay.CalendarOwner is { } calendarOwner &&
            calendarDay.HasClass("calendar-day-selected") && calendarOwner.TryGetPartDate(calendarDay, out DateOnly calendarDate) &&
            calendarOwner.SelectedDate == calendarDate)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(FrameworkStyleDefaults.CalendarDaySelectedBackground));
        if (element is StatusBar)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarDirection));
            AddWinner(winners, LayoutProperties.AlignItems, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarAlignItems));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarFlexShrink));
            AddWinner(winners, LayoutProperties.BoxSizing, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarBoxSizing));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarHeight));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarMinHeight));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPaddingLeft));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPaddingRight));
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPaddingTop));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPaddingBottom));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarGap));
            AddWinner(winners, LayoutProperties.BorderTopWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarTopBorderWidth));
            AddWinner(winners, LayoutProperties.BorderTopStyle, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarTopBorderStyle));
            AddWinner(winners, LayoutProperties.BorderTopColor, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarTopEdgeColor));
            AddWinner(winners, LayoutProperties.BorderBottomColor, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarBottomEdgeColor));
            AddWinner(winners, LayoutProperties.BorderLeftColor, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarLeftSeparatorColor));
            AddWinner(winners, LayoutProperties.BorderRightColor, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarRightSeparatorColor));
        }
        if (element.HasClass(StatusBar.PanelClassName))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPanelDisplay));
            AddWinner(winners, LayoutProperties.BoxSizing, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPanelBoxSizing));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPanelHeight));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPanelMinHeight));
            AddWinner(winners, StyleProperties.FontSize, MakeFrameworkCandidate(FrameworkStyleDefaults.StatusBarPanelFontSize));
        }
        if (element.Parent is GroupBox groupBox && groupBox.OwnsFrame(element))
        {
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFramePaddingTop));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFramePaddingRight));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFramePaddingBottom));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFramePaddingLeft));
            AddWinner(winners, LayoutProperties.BorderTopWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderTopWidth));
            AddWinner(winners, LayoutProperties.BorderRightWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderRightWidth));
            AddWinner(winners, LayoutProperties.BorderBottomWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderBottomWidth));
            AddWinner(winners, LayoutProperties.BorderLeftWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderLeftWidth));
            AddWinner(winners, LayoutProperties.BorderTopStyle, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderTopStyle));
            AddWinner(winners, LayoutProperties.BorderRightStyle, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderRightStyle));
            AddWinner(winners, LayoutProperties.BorderBottomStyle, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderBottomStyle));
            AddWinner(winners, LayoutProperties.BorderLeftStyle, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxFrameBorderLeftStyle));
        }
        else if (element.Parent is UiElement groupBoxFrame && groupBoxFrame.Parent is GroupBox captionOwner &&
            captionOwner.OwnsFrame(groupBoxFrame) && captionOwner.OwnsCaption(element))
            AddWinner(winners, LayoutProperties.MarginBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.GroupBoxCaptionMarginBottom));
        if (element is ToolBar)
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolBarDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolBarDirection));
        }
        if (element is RichTextView)
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.RichTextViewWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.RichTextViewHeight));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.RichTextViewMinHeight));
        }
        else if (element.Parent is RichTextView parentRichTextView && parentRichTextView.OwnsScrollPanel(element))
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.RichTextViewScrollWidth));

        if (PropertyGrid.TryGetStylePart(element, out PropertyGridStylePart propertyGridPart))
        {
            switch (propertyGridPart)
            {
                case PropertyGridStylePart.Row:
                    AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridRowHeight));
                    AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridRowMinHeight));
                    AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridRowGap));
                    break;
                case PropertyGridStylePart.Name:
                    AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridNameWidth));
                    AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridNameMinWidth));
                    AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridRowHeight));
                    AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridRowMinHeight));
                    break;
                case PropertyGridStylePart.Editor:
                    AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridEditorHeight));
                    AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.PropertyGridEditorMinHeight));
                    break;
            }
        }
        if (element is ColourField)
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourFieldGap));
        else if (element.Parent is ColourField parentColourField && parentColourField.OwnsSwatch(element))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourFieldSwatchWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ColourFieldSwatchHeight));
        }
        if (element is ScrollViewport && !Gubb.Controls.ListBox.TryGetOwnedViewport(element, out _) && !Gubb.Controls.ListView.TryGetOwnedViewport(element, out _))
            AddWinner(winners, LayoutProperties.OverflowY, MakeFrameworkCandidate(new StyleDeclaration<OverflowMode>(LayoutProperties.OverflowY, StyleValue<OverflowMode>.From(OverflowMode.Auto))));
        if (Gubb.Controls.ListBox.TryGetOwnedViewport(element, out _))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportHeight));
            AddWinner(winners, LayoutProperties.OverflowX, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportOverflowX));
            AddWinner(winners, LayoutProperties.OverflowY, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportOverflowY));
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportPaddingTop));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportPaddingRight));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportPaddingBottom));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxViewportPaddingLeft));
        }
        else if (Gubb.Controls.ListView.TryGetOwnedViewport(element, out _))
        {
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportHeight));
            AddWinner(winners, LayoutProperties.OverflowX, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportOverflowX));
            AddWinner(winners, LayoutProperties.OverflowY, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportOverflowY));
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportPaddingTop));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportPaddingRight));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportPaddingBottom));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewViewportPaddingLeft));
        }
        if (element is ScrollBar listViewBar && Gubb.Controls.ListView.TryGetOwnedHorizontalScrollBar(listViewBar, out _))
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.ListViewScrollBarHeight));
        if (element is UiElement treeGroup && Gubb.Controls.TreeView.TryGetOwnedGroup(treeGroup, out _))
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.TreeNodeIndent));
        if (element is not ToolBar && element.Tag is string blockTag && IsFrameworkBlockTag(blockTag) &&
            !HasFileBrowserFlexDisplayRole(element))
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.BlockDisplay));
        if (element.Tag is string tableTag)
        {
            switch (tableTag.ToLowerInvariant())
            {
                case "table":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableDisplay));
                    AddWinner(winners, LayoutProperties.BoxSizing, MakeFrameworkCandidate(FrameworkStyleDefaults.TableBoxSizing));
                    AddWinner(winners, LayoutProperties.BorderCollapse, MakeFrameworkCandidate(FrameworkStyleDefaults.TableSeparateBorders));
                    AddWinner(winners, LayoutProperties.BorderSpacing, MakeFrameworkCandidate(FrameworkStyleDefaults.TableDefaultBorderSpacing));
                    break;
                case "thead":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableHeaderGroupDisplay));
                    AddWinner(winners, LayoutProperties.VerticalAlign, MakeFrameworkCandidate(FrameworkStyleDefaults.TableMiddleAlignment));
                    break;
                case "tbody":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableRowGroupDisplay));
                    AddWinner(winners, LayoutProperties.VerticalAlign, MakeFrameworkCandidate(FrameworkStyleDefaults.TableMiddleAlignment));
                    break;
                case "tfoot":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableFooterGroupDisplay));
                    AddWinner(winners, LayoutProperties.VerticalAlign, MakeFrameworkCandidate(FrameworkStyleDefaults.TableMiddleAlignment));
                    break;
                case "colgroup":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableColumnGroupDisplay));
                    break;
                case "col":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableColumnDisplay));
                    break;
                case "tr":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableRowDisplay));
                    AddWinner(winners, LayoutProperties.VerticalAlign, MakeFrameworkCandidate(
                        element.Parent?.Tag?.Equals("table", StringComparison.OrdinalIgnoreCase) == true
                            ? FrameworkStyleDefaults.TableMiddleAlignment : FrameworkStyleDefaults.TableInheritedAlignment));
                    break;
                case "td":
                case "th":
                    AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.TableCellDisplay));
                    AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.TableCellPaddingTop));
                    AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.TableCellPaddingRight));
                    AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.TableCellPaddingBottom));
                    AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.TableCellPaddingLeft));
                    AddWinner(winners, LayoutProperties.VerticalAlign, MakeFrameworkCandidate(FrameworkStyleDefaults.TableInheritedAlignment));
                    break;
            }
        }
        if (element.Tag is string preTag && preTag.Equals("pre", StringComparison.OrdinalIgnoreCase))
        {
            AddWinner(winners, StyleProperties.WhiteSpace, MakeFrameworkCandidate(FrameworkStyleDefaults.PreWhiteSpace));
            AddWinner(winners, StyleProperties.FontFamily, MakeFrameworkCandidate(FrameworkStyleDefaults.MonospaceFont));
        }
        if (element.Tag is string codeTag && (codeTag.Equals("code", StringComparison.OrdinalIgnoreCase)
            || codeTag.Equals("kbd", StringComparison.OrdinalIgnoreCase)
            || codeTag.Equals("samp", StringComparison.OrdinalIgnoreCase)))
            AddWinner(winners, StyleProperties.FontFamily, MakeFrameworkCandidate(FrameworkStyleDefaults.MonospaceFont));
        if (element.Tag is string listTag && listTag.Equals("li", StringComparison.OrdinalIgnoreCase))
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ListItemDisplay));
        if (element.Tag is string ulTag && ulTag.Equals("ul", StringComparison.OrdinalIgnoreCase))
        {
            AddWinner(winners, LayoutProperties.ListStyleType, MakeFrameworkCandidate(FrameworkStyleDefaults.DiscListStyle));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ListPaddingLeft));
        }
        if (element.Tag is string olTag && olTag.Equals("ol", StringComparison.OrdinalIgnoreCase))
        {
            AddWinner(winners, LayoutProperties.ListStyleType, MakeFrameworkCandidate(FrameworkStyleDefaults.DecimalListStyle));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ListPaddingLeft));
        }
        if (element.AuthoredMenuLayoutRole == "bar")
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.MenuBarDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.MenuBarDirection));
            AddWinner(winners, LayoutProperties.ListStyleType, MakeFrameworkCandidate(FrameworkStyleDefaults.MenuBarListStyle));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.MenuBarPadding));
        }
        else if (element.AuthoredMenuLayoutRole == "item")
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.BlockDisplay));
        if (element is Control listViewRow && ListView.TryGetOwnedRow(listViewRow, out var listView, out ListViewItem? listViewItem, out bool listViewHeader))
        {
            bool selected = !listViewHeader && listViewItem is not null && listView.IsSelected(listViewItem);
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(listViewRow)
                ? FrameworkStyleDefaults.TreeDisabledForeground
                : listViewHeader ? FrameworkStyleDefaults.TabHeaderForeground
                : selected || listViewRow is ListViewRow foregroundRow && foregroundRow.IsPressed
                    ? FrameworkStyleDefaults.TreeSelectedForeground : FrameworkStyleDefaults.TreeCaptionForeground));
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(listViewRow)
                ? FrameworkStyleDefaults.TreeDisabledBackground
                : listViewHeader ? FrameworkStyleDefaults.TabHeaderBackground
                : selected || listViewRow is ListViewRow backgroundRow && backgroundRow.IsPressed
                    ? FrameworkStyleDefaults.TreeSelectedBackground : FrameworkStyleDefaults.TreeCaptionBackground));
        }
        else if (element is Control dataGridCell && (dataGridCell.HasClass("datagrid-cell-selected") || dataGridCell.HasClass("datagrid-cell-draft")))
        {
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(FrameworkStyleDefaults.TreeSelectedForeground));
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(dataGridCell.HasClass("datagrid-cell-draft")
                ? FrameworkStyleDefaults.DataGridDraftBackground : FrameworkStyleDefaults.TreeSelectedBackground));
        }
        else if (element is LinkLabel linkLabel)
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(linkLabel)
                ? FrameworkStyleDefaults.LinkLabelDisabledForeground
                : linkLabel.IsPressed ? FrameworkStyleDefaults.LinkLabelPressedForeground : FrameworkStyleDefaults.LinkLabelNormalForeground));
        else if (element is Button treeButton && TreeView.TryGetOwnedButton(treeButton, out var tree, out TreeNode? treeNode, out bool disclosure))
        {
            if (!disclosure) AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.TreeCaptionMinWidth));
            bool selected = treeNode is null ? false : tree.IsSelected(treeNode);
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(treeButton)
                ? FrameworkStyleDefaults.TreeDisabledForeground : disclosure ? FrameworkStyleDefaults.TreeDisclosureForeground
                : selected ? FrameworkStyleDefaults.TreeSelectedForeground : FrameworkStyleDefaults.TreeCaptionForeground));
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(treeButton)
                ? FrameworkStyleDefaults.TreeDisabledBackground : disclosure ? FrameworkStyleDefaults.TreeDisclosureBackground
                : selected ? FrameworkStyleDefaults.TreeSelectedBackground : FrameworkStyleDefaults.TreeCaptionBackground));
        }
        else if (element is Button listButton && ListBox.TryGetOwnedButton(listButton, out var list, out ListItem? listItem, out _))
        {
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ListBoxRowMinWidth));
            bool selected = listItem is not null && list.IsSelected(listItem);
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(listButton)
                ? FrameworkStyleDefaults.TreeDisabledForeground
                : selected ? FrameworkStyleDefaults.TreeSelectedForeground : FrameworkStyleDefaults.TreeCaptionForeground));
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(!ControlEnabledState.IsEnabled(listButton)
                ? FrameworkStyleDefaults.TreeDisabledBackground
                : selected ? FrameworkStyleDefaults.TreeSelectedBackground : FrameworkStyleDefaults.TreeCaptionBackground));
        }
        else if (Gubb.Controls.TabView.TryGetOwnedPageWrapper(element, out _))
        {
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.TabPageWrapperFlexGrow));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.TabPageWrapperFlexBasis));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.TabPageWrapperMinHeight));
        }
        else if (element is Button && Gubb.Controls.TabView.TryGetOwnedHeaderIndex(element, out var tabs, out int index))
        {
            bool selected = tabs.SelectedIndex == index;
            bool enabled = tabs.IsEnabled && element.IsEnabled;
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(!enabled ? FrameworkStyleDefaults.TreeDisabledForeground : selected
                ? FrameworkStyleDefaults.TabSelectedForeground : FrameworkStyleDefaults.TabHeaderForeground));
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(!enabled ? FrameworkStyleDefaults.TreeDisabledBackground : selected
                ? FrameworkStyleDefaults.TabSelectedBackground : FrameworkStyleDefaults.TabHeaderBackground));
        }
        else if (element is Button closeButton && Gubb.Controls.TabView.TryGetCloseButtonOwner(closeButton, out _, out _))
        {
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(closeButton.IsPressed
                ? FrameworkStyleDefaults.ButtonPressedBackground : FrameworkStyleDefaults.ButtonNormalBackground));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.TabCloseButtonWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.TabCloseButtonHeight));
        }
        else if (element is Button overflowButton && Gubb.Controls.TabView.TryGetOwnedOverflowButton(overflowButton, out _))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.TabOverflowButtonWidth));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.TabOverflowButtonBasis));
        }
        else if (element is Button button)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(button.IsPressed ? FrameworkStyleDefaults.ButtonPressedBackground : FrameworkStyleDefaults.ButtonNormalBackground));
        else if (element is Gubb.Controls.ToggleButton toggle)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(toggle.IsPressed ? FrameworkStyleDefaults.ButtonPressedBackground : FrameworkStyleDefaults.ButtonNormalBackground));
        else if (element is TextBox || element.Tag?.Equals("input", StringComparison.OrdinalIgnoreCase) == true)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(FrameworkStyleDefaults.TextBoxBackground));
        else if (element is TextEditor)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(FrameworkStyleDefaults.TextEditorBackground));
        else if (element is Gubb.Controls.DropDownList)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(FrameworkStyleDefaults.DropDownListBackground));
        else if (element is Gubb.Controls.ProgressBar)
            AddWinner(winners, StyleProperties.BackgroundColor, MakeFrameworkCandidate(FrameworkStyleDefaults.ProgressBarBackground));
        if (element is Label && element.HasClass("datagrid-validation"))
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(FrameworkStyleDefaults.DataGridValidationForeground));
        if (element is UiRoot)
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(FrameworkStyleDefaults.RootColor));
        if (element is UiRoot)
            AddWinner(winners, StyleProperties.FontSize, MakeFrameworkCandidate(FrameworkStyleDefaults.RootFontSize));
        else if (element is Label)
            AddWinner(winners, StyleProperties.FontSize, MakeFrameworkCandidate(FrameworkStyleDefaults.LabelFontSize));
        else if (element is Control)
            AddWinner(winners, StyleProperties.FontSize, MakeFrameworkCandidate(FrameworkStyleDefaults.ControlFontSize));

        if (element.HasClass("gubb-file-browser"))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserDirection));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserGap));
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserFlexGrow));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserFlexShrink));
            AddWinner(winners, LayoutProperties.FlexBasis, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserFlexBasis));
        }
        if (IsFileBrowserRow(element) || IsFilePickerRow(element))
        {
            bool pickerRow = IsFilePickerRow(element);
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(pickerRow ? FrameworkStyleDefaults.FilePickerRowDisplay : FrameworkStyleDefaults.FileBrowserRowDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(pickerRow ? FrameworkStyleDefaults.FilePickerRowDirection : FrameworkStyleDefaults.FileBrowserRowDirection));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(pickerRow ? FrameworkStyleDefaults.FilePickerRowFlexShrink : FrameworkStyleDefaults.FileBrowserRowFlexShrink));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(pickerRow ? FrameworkStyleDefaults.FilePickerRowGap : FrameworkStyleDefaults.FileBrowserRowGap));
            AddWinner(winners, LayoutProperties.AlignItems, MakeFrameworkCandidate(pickerRow ? FrameworkStyleDefaults.FilePickerRowAlignItems : FrameworkStyleDefaults.FileBrowserRowAlignItems));
        }
        if (IsFileBrowserLocation(element))
        {
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserLocationFlexGrow));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserLocationMinWidth));
        }
        if (IsFileBrowserStatus(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserStatusDisplay));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserStatusMinHeight));
            AddWinner(winners, LayoutProperties.MaxHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserStatusMaxHeight));
            AddWinner(winners, StyleProperties.OverflowWrap, MakeFrameworkCandidate(FrameworkStyleDefaults.FileBrowserStatusOverflowWrap));
        }
        if (element is UiRoot && element.HasClass("gubb-file-picker-root"))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerRootWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerRootHeight));
        }
        if (IsFilePickerBrowserFit(element))
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerBrowserFitMinHeight));
        if (IsFilePickerContent(element))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentDirection));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentGap));
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentWidth));
            AddWinner(winners, LayoutProperties.Height, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentHeight));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentMinWidth));
            AddWinner(winners, LayoutProperties.BoxSizing, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentBoxSizing));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentPaddingLeft));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentPaddingRight));
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentPaddingTop));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerContentPaddingBottom));
        }
        if (IsFilePickerSubpart(element, "gubb-file-picker-edit"))
        {
            AddWinner(winners, LayoutProperties.FlexGrow, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerEditFlexGrow));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerEditMinWidth));
        }
        if (IsFilePickerSubpart(element, "gubb-file-picker-filter"))
        {
            AddWinner(winners, LayoutProperties.Width, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerFilterWidth));
            AddWinner(winners, LayoutProperties.MinWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerFilterMinWidth));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerFilterFlexShrink));
        }
        if (IsFilePickerContentPart(element, "gubb-file-picker-status"))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerStatusDisplay));
            AddWinner(winners, LayoutProperties.MinHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerStatusMinHeight));
            AddWinner(winners, LayoutProperties.MaxHeight, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerStatusMaxHeight));
            AddWinner(winners, StyleProperties.OverflowWrap, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerStatusOverflowWrap));
        }
        if (IsFilePickerContentPart(element, "gubb-file-picker-actions"))
            AddWinner(winners, LayoutProperties.JustifyContent, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerActionsJustifyContent));
        if (IsFilePickerContentPart(element, "gubb-file-picker-places"))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerPlacesDisplay));
            AddWinner(winners, LayoutProperties.Direction, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerPlacesDirection));
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerPlacesFlexShrink));
            AddPropertyCandidate(winners, LayoutProperties.Gap, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerPlacesGap));
            AddWinner(winners, LayoutProperties.AlignItems, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerPlacesAlignItems));
        }
        if (element.HasClass("gubb-file-picker-place") && element.Parent is UiElement places &&
            places.HasClass("gubb-file-picker-places") && IsFilePickerContentPart(places, "gubb-file-picker-places"))
            AddWinner(winners, LayoutProperties.FlexShrink, MakeFrameworkCandidate(FrameworkStyleDefaults.FilePickerPlaceFlexShrink));
        if (element.HasClass("gubb-tooltip") && element.Parent is UiRoot tooltipRoot && tooltipRoot.HasClass("gubb-tooltip-overlay"))
        {
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipDisplay));
            AddWinner(winners, LayoutProperties.MaxWidth, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipMaxWidth));
            AddWinner(winners, LayoutProperties.BoxSizing, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipBoxSizing));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipPaddingLeft));
            AddWinner(winners, LayoutProperties.PaddingRight, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipPaddingRight));
            AddWinner(winners, LayoutProperties.PaddingTop, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipPaddingTop));
            AddWinner(winners, LayoutProperties.PaddingBottom, MakeFrameworkCandidate(FrameworkStyleDefaults.ToolTipPaddingBottom));
        }
    }

    private static void AddFrameworkDefaultProperties(UiElement element, HashSet<IStyleProperty> properties)
    {
        bool isPickerPart = element is Calendar or DatePicker or NumericUpDown or DomainUpDown or ComboBox or TimePicker or ColourPicker ||
            element.HasClass("calendar-layout-row") || element.HasClass("calendar-layout-cell") ||
            element.HasClass("stepper-editor") || element.HasClass("stepper-button") ||
            element.HasClass("time-picker-column") || element.HasClass("time-picker-label") ||
            element.HasClass("time-picker-field") || element.HasClass("time-picker-editor") ||
            element.HasClass("colour-picker-row") || element.HasClass("colour-picker-slider") || element.HasClass("colour-picker-name") ||
            element.HasClass("colour-picker-value") || element.HasClass("colour-picker-swatch");
        bool isFrameworkDefaultOwner = element is ScrollPanel or GroupBox or PropertyGrid or ToolBar or RichTextView or ColourField or
            ListBox or ListView or TreeView or TabView;
        bool isOwnedTabPageWrapper = Gubb.Controls.TabView.TryGetOwnedPageWrapper(element, out _);
        bool isNewFrameworkPart =
            element.HasClass("gubb-file-browser") || IsFileBrowserRow(element) || IsFileBrowserLocation(element) ||
            IsFileBrowserStatus(element) || element is UiRoot && element.HasClass("gubb-file-picker-root") ||
            IsFilePickerContent(element) || IsFilePickerBrowserFit(element) || IsFilePickerRow(element) ||
            IsFilePickerSubpart(element, "gubb-file-picker-edit") || IsFilePickerSubpart(element, "gubb-file-picker-filter") ||
            IsFilePickerContentPart(element, "gubb-file-picker-status") || IsFilePickerContentPart(element, "gubb-file-picker-actions") ||
            IsFilePickerContentPart(element, "gubb-file-picker-places") ||
            element.HasClass("gubb-file-picker-place") && element.Parent is UiElement parentPlaces &&
                parentPlaces.HasClass("gubb-file-picker-places") && IsFilePickerContentPart(parentPlaces, "gubb-file-picker-places") ||
            element.HasClass("gubb-tooltip") && element.Parent is UiRoot parentToolTip && parentToolTip.HasClass("gubb-tooltip-overlay");
        if (!isPickerPart && !isFrameworkDefaultOwner && !isNewFrameworkPart && !isOwnedTabPageWrapper) return;
        properties.Add(LayoutProperties.Display);
        properties.Add(LayoutProperties.Direction);
        properties.Add(LayoutProperties.AlignItems);
        properties.Add(LayoutProperties.JustifyContent);
        properties.Add(LayoutProperties.Gap);
        properties.Add(LayoutProperties.Width);
        properties.Add(LayoutProperties.Height);
        properties.Add(LayoutProperties.MinWidth);
        properties.Add(LayoutProperties.MinHeight);
        properties.Add(LayoutProperties.MaxWidth);
        properties.Add(LayoutProperties.MaxHeight);
        properties.Add(LayoutProperties.PaddingLeft);
        properties.Add(LayoutProperties.PaddingRight);
        properties.Add(LayoutProperties.PaddingTop);
        properties.Add(LayoutProperties.PaddingBottom);
        properties.Add(LayoutProperties.BoxSizing);
        properties.Add(LayoutProperties.FlexBasis);
        properties.Add(LayoutProperties.FlexGrow);
        properties.Add(LayoutProperties.FlexShrink);
        properties.Add(LayoutProperties.MarginBottom);
        properties.Add(LayoutProperties.BorderTopWidth);
        properties.Add(LayoutProperties.BorderRightWidth);
        properties.Add(LayoutProperties.BorderBottomWidth);
        properties.Add(LayoutProperties.BorderLeftWidth);
        properties.Add(LayoutProperties.BorderTopStyle);
        properties.Add(LayoutProperties.BorderRightStyle);
        properties.Add(LayoutProperties.BorderBottomStyle);
        properties.Add(LayoutProperties.BorderLeftStyle);
        properties.Add(LayoutProperties.BorderTopColor);
        properties.Add(LayoutProperties.BorderRightColor);
        properties.Add(LayoutProperties.BorderBottomColor);
        properties.Add(LayoutProperties.BorderLeftColor);
        properties.Add(LayoutProperties.OverflowX);
        properties.Add(LayoutProperties.OverflowY);
        properties.Add(StyleProperties.BorderRadius);
    }

    private static void AddStatusBarFrameworkProperties(UiElement element, HashSet<IStyleProperty> properties)
    {
        if (element is StatusBar)
        {
            properties.Add(LayoutProperties.Display);
            properties.Add(LayoutProperties.Direction);
            properties.Add(LayoutProperties.AlignItems);
            properties.Add(LayoutProperties.FlexShrink);
            properties.Add(LayoutProperties.BoxSizing);
            properties.Add(LayoutProperties.Height);
            properties.Add(LayoutProperties.MinHeight);
            properties.Add(LayoutProperties.PaddingLeft);
            properties.Add(LayoutProperties.PaddingRight);
            properties.Add(LayoutProperties.PaddingTop);
            properties.Add(LayoutProperties.PaddingBottom);
            properties.Add(LayoutProperties.Gap);
            properties.Add(LayoutProperties.BorderTopWidth);
            properties.Add(LayoutProperties.BorderTopStyle);
            properties.Add(LayoutProperties.BorderTopColor);
            properties.Add(LayoutProperties.BorderBottomColor);
            properties.Add(LayoutProperties.BorderLeftColor);
            properties.Add(LayoutProperties.BorderRightColor);
        }
        else if (element.HasClass(StatusBar.PanelClassName))
        {
            properties.Add(LayoutProperties.Display);
            properties.Add(LayoutProperties.BoxSizing);
            properties.Add(LayoutProperties.Height);
            properties.Add(LayoutProperties.MinHeight);
            properties.Add(StyleProperties.FontSize);
        }
    }

    private static bool IsFileBrowserRow(UiElement element) => element.HasClass("gubb-file-browser-row") &&
        element.Parent is UiElement browser && browser.HasClass("gubb-file-browser");

    private static bool IsFileBrowserLocation(UiElement element) => element.HasClass("gubb-file-browser-location") &&
        element.Parent is UiElement row && IsFileBrowserRow(row);

    private static bool IsFileBrowserStatus(UiElement element) => element.HasClass("gubb-file-browser-status") &&
        element.Parent is UiElement browser && browser.HasClass("gubb-file-browser");

    private static bool HasFileBrowserFlexDisplayRole(UiElement element) => element.HasClass("gubb-file-browser") ||
        IsFileBrowserRow(element) || IsFilePickerRow(element) || IsFilePickerContent(element) ||
        IsFilePickerContentPart(element, "gubb-file-picker-places");

    private static bool IsFilePickerContent(UiElement element) => element.HasClass("gubb-file-picker-content") &&
        element.Parent is UiRoot root && root.HasClass("gubb-file-picker-root");

    private static bool IsFilePickerBrowserFit(UiElement element) => element.HasClass("gubb-file-picker-browser-fit") &&
        element.HasClass("gubb-file-browser") && element.Parent is UiElement content && IsFilePickerContent(content);

    private static bool IsFilePickerRow(UiElement element) => element.HasClass("gubb-file-picker-row") &&
        element.Parent is UiElement content && IsFilePickerContent(content);

    private static bool IsFilePickerContentPart(UiElement element, string role) => element.HasClass(role) &&
        element.Parent is UiElement content && IsFilePickerContent(content);

    private static bool IsFilePickerSubpart(UiElement element, string role) => element.HasClass(role) &&
        element.Parent is UiElement row && IsFilePickerRow(row);

    private static bool IsStepperEditor(TextBox editor) => editor.Parent switch
    {
        NumericUpDown numeric => numeric.IsEditor(editor),
        DomainUpDown domain => domain.IsEditor(editor),
        ComboBox combo => combo.IsEditor(editor),
        _ => false
    };

    private static bool IsStepperButton(Button button) => button.Parent switch
    {
        NumericUpDown numeric => numeric.IsSpinner(button),
        DomainUpDown domain => domain.IsSpinner(button),
        ComboBox combo => combo.OwnsPart(button),
        _ => false
    };

    private static bool IsTimePickerColumnPart(UiElement element) =>
        element.Parent is UiElement column && column.HasClass("time-picker-column") &&
        column.Parent is TimePicker owner && owner.OwnsStylePart(element);

    private static bool IsTimePickerEditor(TextBox editor) => editor.Parent is NumericUpDown field &&
        field.Parent is UiElement column && column.HasClass("time-picker-column") &&
        column.Parent is TimePicker owner && owner.OwnsStylePart(editor) && field.IsEditor(editor);

    private static bool IsColourPickerRowPart(UiElement element) =>
        element.Parent is UiElement row && row.HasClass("colour-picker-row") &&
        row.Parent is ColourPicker owner && owner.OwnsStylePart(element);

    private static bool IsColourPickerLabel(Label label) =>
        (label.HasClass("colour-picker-name") || label.HasClass("colour-picker-value")) && IsColourPickerRowPart(label);

    private static bool IsColourPickerSwatch(Rectangle swatch) => swatch.Parent is ColourPicker owner && owner.OwnsStylePart(swatch);

    private static bool IsFrameworkBlockTag(string tag) =>
        tag.Equals("div", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("section", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("article", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("main", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("header", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("footer", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("nav", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("aside", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("hr", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("dl", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("dt", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("dd", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("figure", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("figcaption", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("ul", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("ol", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("p", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("pre", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("h1", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("h2", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("h3", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("h4", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("h5", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("h6", StringComparison.OrdinalIgnoreCase);

    private static Candidate MakeFrameworkCandidate(IStyleDeclaration declaration) =>
        MakeCandidate(declaration, StyleOrigin.Framework, null, 0, default, 0, 0);

    private static void AddPropertyCandidate(Dictionary<IStyleProperty, Candidate> winners, IStyleProperty property, Candidate candidate)
    {
        AddWinner(winners, property, candidate);
        if (ReferenceEquals(property, LayoutProperties.Gap))
        {
            AddWinner(winners, LayoutProperties.RowGap, candidate);
            AddWinner(winners, LayoutProperties.ColumnGap, candidate);
        }
    }

    private static void AddWinner(Dictionary<IStyleProperty, Candidate> winners, IStyleProperty property, Candidate candidate)
    {
        if (!winners.TryGetValue(property, out var winner) || Compare(candidate, winner) > 0)
            winners[property] = candidate;
    }

    private static Candidate MakeCandidate(IStyleDeclaration declaration, StyleOrigin origin, string? selector,
        int rank, Specificity specificity, int ruleOrder, int declarationOrder) =>
        new(declaration.Keyword == StyleKeyword.Value
                ? declaration is IRawStyleDeclaration raw ? raw.RawValueUntyped : declaration.ValueUntyped
                : null,
            declaration.Keyword,
            new StyleSource(origin, selector, ruleOrder, declarationOrder), rank, specificity, ruleOrder, declarationOrder);

    private static int Compare(Candidate left, Candidate right)
    {
        var value = left.Rank.CompareTo(right.Rank); if (value != 0) return value;
        value = left.Specificity.CompareTo(right.Specificity); if (value != 0) return value;
        value = left.RuleOrder.CompareTo(right.RuleOrder); if (value != 0) return value;
        value = left.DeclarationOrder.CompareTo(right.DeclarationOrder); return value != 0 ? value : left.ProjectionOrder.CompareTo(right.ProjectionOrder);
    }

    private static IEnumerable<UiNode> Walk(UiNode root)
    {
        yield return root;
        foreach (var child in root.InternalChildren)
            foreach (var descendant in Walk(child)) yield return descendant;
    }
}
