using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Diagnostics;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Styling;

/// <summary>Resolves matching author and theme rules, inline declarations, local values and framework defaults into effective styles.</summary>
/// <remarks>The resolver stores completed values on the supplied root and must be called on its owner thread. Viewport-aware overloads use logical-pixel dimensions when evaluating conditional rules; the resolver does not choose or attach theme sheets.</remarks>
public sealed class StyleResolver
{
    private const int AuthorImportantRank = 5;
    private const int InlineImportantRank = 6;
    private static readonly HashSet<IStyleProperty> LocalGeometryProperties = new(
        [LayoutProperties.Left, LayoutProperties.Top, LayoutProperties.Width, LayoutProperties.Height, LayoutProperties.AspectRatio,
         LayoutProperties.MinHeight, LayoutProperties.FlexBasis, LayoutProperties.MinWidth],
        ReferenceEqualityComparer.Instance);
    private readonly record struct ActiveRule(StyleRule Rule, int Order);
    private readonly record struct ResolutionProperty(IStyleProperty Property, StyleEffect? FixedEffect,
        bool CanOmitInitialDefault);
    internal readonly record struct StructuralReuseCandidate(UiElement Element, long Attachment,
        long ChildStructureRevision);
    internal sealed class LocalGeometryStyleChange
    {
        private readonly List<LocalStyleMutation> _mutations = [];

        internal UiElement Element { get; }
        internal int? OwnerThreadId { get; }
        internal long AttachmentVersion { get; }
        internal UiElement? Parent { get; }
        internal long ParentLinkRevision { get; }
        internal long StartRevision { get; }
        internal long EndRevision { get; private set; }
        internal IReadOnlyList<LocalStyleMutation> Mutations => _mutations;

        internal LocalGeometryStyleChange(UiElement element, LocalStyleMutation mutation)
        {
            Element = element;
            OwnerThreadId = element.OwnerThreadId;
            AttachmentVersion = element.AttachmentVersion;
            Parent = element.Parent;
            ParentLinkRevision = element.ParentLinkRevision;
            StartRevision = mutation.BeforeRevision;
            EndRevision = mutation.AfterRevision;
            _mutations.Add(mutation);
        }

        internal bool TryAppend(LocalStyleMutation mutation)
        {
            if (EndRevision != mutation.BeforeRevision || OwnerThreadId != Element.OwnerThreadId ||
                AttachmentVersion != Element.AttachmentVersion || !ReferenceEquals(Parent, Element.Parent) ||
                ParentLinkRevision != Element.ParentLinkRevision) return false;

            for (int i = 0; i < _mutations.Count; i++)
            {
                LocalStyleMutation previous = _mutations[i];
                if (!ReferenceEquals(previous.Property, mutation.Property)) continue;
                if (!Equals(previous.NewValue, mutation.OldValue)) return false;
                _mutations[i] = previous with
                {
                    NewValue = mutation.NewValue,
                    AfterRevision = mutation.AfterRevision
                };
                EndRevision = mutation.AfterRevision;
                return true;
            }

            _mutations.Add(mutation);
            EndRevision = mutation.AfterRevision;
            return true;
        }
    }
    internal readonly record struct Candidate(object? Value, StyleKeyword Keyword, StyleSource Source,
        int Rank, Specificity Specificity, int RuleOrder, long DeclarationOrder, AuthoredCssDeclaration? Authored = null,
        string? ProjectionKey = null, int ProjectionOrder = -1);
    internal readonly struct FrameworkStyleContribution
    {
        private readonly HashSet<IStyleProperty>? _properties;
        private readonly Dictionary<IStyleProperty, Candidate>? _winners;

        internal FrameworkStyleContribution(HashSet<IStyleProperty>? properties, Dictionary<IStyleProperty, Candidate>? winners)
        { _properties = properties; _winners = winners; }

        internal void Add(IStyleDeclaration declaration)
        {
            Discover(declaration.PropertyUntyped);
            if (_winners is { } winners)
                AddWinner(winners, declaration.PropertyUntyped, MakeFrameworkCandidate(declaration));
        }

        internal void AddProperty(IStyleDeclaration declaration)
        {
            Add(declaration);
            if (_winners is { } winners && ReferenceEquals(declaration.PropertyUntyped, LayoutProperties.Gap))
            {
                Candidate candidate = MakeFrameworkCandidate(declaration);
                AddWinner(winners, LayoutProperties.RowGap, candidate);
                AddWinner(winners, LayoutProperties.ColumnGap, candidate);
            }
            if (_properties is { } properties && ReferenceEquals(declaration.PropertyUntyped, LayoutProperties.Gap))
            {
                properties.Add(LayoutProperties.RowGap);
                properties.Add(LayoutProperties.ColumnGap);
            }
        }

        internal void Discover(IStyleProperty property)
        {
            if (ReferenceEquals(property, StyleProperties.BorderRadius))
                foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
                    _properties?.Add(corner);
            else
                _properties?.Add(property);
        }

        internal void AddState(FrameworkStateDefaults defaults)
        {
            if (defaults.First is { } first) Add(first);
            if (defaults.Second is { } second) Add(second);
            if (defaults.Third is { } third) Add(third);
        }

        internal void DiscoverLayoutProperties()
        {
            if (_properties is not { } properties) return;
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
            properties.Add(LayoutProperties.AspectRatio);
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
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
                properties.Add(corner);
        }
    }
    private sealed record StyleReuseSnapshot(UiRoot Root, int? RootOwnerThreadId, long RootAttachment,
        double? ViewportWidth, double? ViewportHeight, StyleSheet[] AuthorSheets, StyleSheet[] ThemeSheets,
        ResolutionProperty[] Properties, Dictionary<UiNode, NodeStyleSnapshot> Nodes,
        HashSet<IStyleProperty> SafeLocalGeometryProperties, bool Participating);

    private sealed record NodeStyleSnapshot(int? OwnerThreadId, long Attachment, UiElement? Parent,
        long ParentLinkRevision, long ChildStructureRevision, long LocalStyleRevision,
        Dictionary<IStyleProperty, PropertyStyleSnapshot> Properties, int TypedWinnerCount)
    {
        internal long LocalStyleRevision { get; set; } = LocalStyleRevision;
    }

    private static readonly Dictionary<IStyleProperty, PropertyStyleSnapshot> EmptyPropertySnapshots =
        new(ReferenceEqualityComparer.Instance);

    private sealed record PropertyStyleSnapshot(bool HasCandidate, Candidate Candidate, IEffectiveStyle Output,
        UiElement? ParentInput, IEffectiveStyle? ParentOutput, bool IsAutoMargin,
        bool ParentMarginIsAuto, double? ElementFontSize, double? RootFontSize)
    {
        internal bool HasCandidate { get; set; } = HasCandidate;
        internal Candidate Candidate { get; set; } = Candidate;
        internal IEffectiveStyle Output { get; set; } = Output;
        internal UiElement? ParentInput { get; set; } = ParentInput;
        internal IEffectiveStyle? ParentOutput { get; set; } = ParentOutput;

        internal void RefreshLocalCandidate(Candidate candidate, IEffectiveStyle output)
        {
            HasCandidate = true;
            Candidate = candidate;
            Output = output;
            ParentInput = null;
            ParentOutput = null;
        }
    }

    private readonly record struct LocalGeometryReplacement(UiElement Element, IStyleProperty Property,
        IEffectiveStyle Effective);
    private sealed class HostedNodeWork(UiNode node, CascadeWinners? winners,
        Dictionary<string, ComputedCustomValue>? customValues,
        Dictionary<AuthoredCssDeclaration, ShorthandResolution>? shorthandResults,
        IEffectiveStyle? stagedDisplay, List<StyleResolutionDiagnostic>? displayDiagnostics,
        bool displayDiagnosticsTruncated)
    {
        internal UiNode Node { get; } = node;
        internal CascadeWinners? Winners { get; } = winners;
        internal Dictionary<string, ComputedCustomValue>? CustomValues { get; } = customValues;
        internal Dictionary<AuthoredCssDeclaration, ShorthandResolution>? ShorthandResults { get; } = shorthandResults;
        internal IEffectiveStyle? StagedDisplay { get; } = stagedDisplay;
        internal List<StyleResolutionDiagnostic>? DisplayDiagnostics { get; } = displayDiagnostics;
        internal bool DisplayDiagnosticsTruncated { get; } = displayDiagnosticsTruncated;
    }
    private sealed record HostedPassInput(HashSet<IStyleProperty> Properties,
        List<ActiveRule> FrameworkRules, List<ActiveRule> ThemeRules, List<ActiveRule> AuthorRules,
        Dictionary<StyleSheet, List<ActiveRule>> ComponentRules,
        ThemeAppearance Appearance, IReadOnlyList<HostedNodeWork> Works,
        ResolutionBudget Budget,
        bool HasInlineAuthoredDeclarations, bool PreviousWasParticipating,
        IReadOnlyList<UiElement> BoundariesToClear, bool RegionScoped, UiElement? Region,
        bool PendingShortcut,
        ResolutionProperty[] ResolutionProperties);
    private StyleReuseSnapshot? _previousSuccessfulSnapshot;
    private sealed record ShorthandResolution(bool Valid, Dictionary<string, (StyleKeyword Keyword, object? Value)> Values, string? Reason);
    private sealed class CascadeWinners
    {
        private Dictionary<IStyleProperty, Candidate>? _deferred;

        internal CascadeWinners(int typedCapacity) =>
            Typed = new Dictionary<IStyleProperty, Candidate>(typedCapacity, ReferenceEqualityComparer.Instance);

        internal Dictionary<IStyleProperty, Candidate> Typed { get; }
        internal Dictionary<string, Candidate>? Custom { get; private set; }

        internal void AddCustom(string name, Candidate candidate)
        {
            Custom ??= new(StringComparer.Ordinal);
            if (!Custom.TryGetValue(name, out var old) || Compare(candidate, old) > 0)
                Custom[name] = candidate;
        }

        internal Dictionary<IStyleProperty, Candidate> GetOrCreateDeferred() =>
            _deferred ??= new(ReferenceEqualityComparer.Instance);

        internal bool ContainsDeferred(IStyleProperty property) => _deferred?.ContainsKey(property) == true;

        internal bool TryGetDeferred(IStyleProperty property, out Candidate candidate)
        {
            if (_deferred is not null) return _deferred.TryGetValue(property, out candidate);

            candidate = default;
            return false;
        }
    }

    private sealed record ComputedCustomValue(bool IsValid, string Text, CssAuthoredTokens? Tokens,
        int ReferenceHeight = 0, string? InvalidReason = null, StyleSource Source = default,
        AuthoredCssDeclaration? Authored = null)
    {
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

    /// <summary>Resolves styles when no rule depends on viewport dimensions or a container width.</summary>
    /// <param name="root">The root whose applied sheets and element tree are resolved.</param>
    /// <returns>True when a layout-affecting value is first resolved or changes; paint-only changes may return false.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The caller is on another thread or a rule needs viewport dimensions.
    /// For container queries, pass the actual viewport width to <see cref="Update(UiRoot, double)"/>.</exception>
    public bool Update(UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (HasContainerWidthConditions(root.StyleSheets, root.ThemeStyleSheets))
            throw new InvalidOperationException("Container width rules require Update(root, viewportWidth) with the actual viewport width.");
        return UpdateCore(root, null);
    }

    /// <summary>Resolves viewport and container width rules using the actual width of the viewport.</summary>
    /// <param name="root">The root whose applied sheets and element tree are resolved.</param>
    /// <param name="viewportWidth">Viewport width in logical pixels.</param>
    /// <returns>True when a layout-affecting value is first resolved or changes; paint-only changes may return false.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="viewportWidth"/> is negative or non-finite.</exception>
    /// <exception cref="InvalidOperationException">The caller is on another thread or a rule requires the viewport height.</exception>
    public bool Update(UiRoot root, double viewportWidth)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth), "Viewport width must be finite and non-negative.");
        return UpdateCore(root, viewportWidth, null);
    }

    /// <summary>Resolves styles using viewport dimensions for width- and height-conditioned rules.</summary>
    /// <param name="root">The root whose applied sheets and element tree are resolved.</param>
    /// <param name="viewportWidth">Viewport width in logical pixels.</param>
    /// <param name="viewportHeight">Viewport height in logical pixels.</param>
    /// <returns>True when a layout-affecting value is first resolved or changes; paint-only changes may return false.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A viewport dimension is negative or non-finite.</exception>
    /// <exception cref="InvalidOperationException">Called from a thread other than the root's owner thread.</exception>
    public bool Update(UiRoot root, double viewportWidth, double viewportHeight)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth), "Viewport width must be finite and non-negative.");
        if (!double.IsFinite(viewportHeight) || viewportHeight < 0) throw new ArgumentOutOfRangeException(nameof(viewportHeight), "Viewport height must be finite and non-negative.");
        return UpdateCore(root, viewportWidth, viewportHeight);
    }

    internal bool HasCurrentParticipatingSnapshot(UiRoot root, double? viewportWidth, double? viewportHeight)
    {
        root.VerifyOwnerThread();
        StyleReuseSnapshot? snapshot = _previousSuccessfulSnapshot;
        return snapshot is { Participating: true } && root.HasParticipatingStyles &&
            ReferenceEquals(snapshot.Root, root) && snapshot.RootOwnerThreadId == root.OwnerThreadId &&
            snapshot.RootAttachment == root.AttachmentVersion && snapshot.ViewportWidth == viewportWidth &&
            snapshot.ViewportHeight == viewportHeight &&
            root.HasStyleSheetReferences(snapshot.AuthorSheets, snapshot.ThemeSheets) && !root.HasOrdinaryStyleDiagnostics;
    }

    internal bool UpdateHosted(UiRoot root, double? viewportWidth, double? viewportHeight,
        IReadOnlySet<UiElement>? pendingElements = null, double? layoutViewportWidth = null,
        bool includesPlaceholderChange = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (viewportWidth is double width && (!double.IsFinite(width) || width < 0))
            throw new ArgumentOutOfRangeException(nameof(viewportWidth), "Viewport width must be finite and non-negative.");
        if (viewportHeight is double height && (!double.IsFinite(height) || height < 0))
            throw new ArgumentOutOfRangeException(nameof(viewportHeight), "Viewport height must be finite and non-negative.");
        bool hasContainerQueries = HasContainerWidthConditions(root.StyleSheets, root.ThemeStyleSheets);
        if (hasContainerQueries)
            return UpdateCore(root, viewportWidth, viewportHeight, pendingElements: null,
                layoutViewportWidth: layoutViewportWidth ?? viewportWidth,
                participatingOverride: !root.ResolveAllStyles, hasContainerWidthConditions: true);
        if (root.ResolveAllStyles)
            return UpdateCore(root, viewportWidth, viewportHeight, null, null, pendingElements,
                layoutViewportWidth: layoutViewportWidth, hasContainerWidthConditions: null,
                includesPlaceholderChange: includesPlaceholderChange);
        return UpdateHostedCore(root, viewportWidth, viewportHeight, pendingElements,
            layoutViewportWidth: layoutViewportWidth, includesPlaceholderChange: includesPlaceholderChange);
    }

    private bool UpdateHostedCore(UiRoot root, double? viewportWidth, double? viewportHeight,
        IReadOnlySet<UiElement>? pendingElements, UiElement? requestedRegion = null,
        IReadOnlyList<StructuralReuseCandidate>? reuseCandidates = null,
        bool? previousParticipationOverride = null, double? layoutViewportWidth = null,
        bool includesPlaceholderChange = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.VerifyOwnerThread();
        bool previousWasParticipating = previousParticipationOverride ?? root.HasParticipatingStyles;
        root.HasParticipatingStyles = false;
        StyleReuseSnapshot? previousSnapshot = _previousSuccessfulSnapshot;
        IReadOnlyList<StyleSheet> authorSheets = root.StyleSheets;
        IReadOnlyList<StyleSheet> themeSheets = root.ThemeStyleSheets;
        VerifyViewportDimensions(authorSheets.Concat(themeSheets), viewportWidth, viewportHeight);
        var properties = CreateResolutionPropertySet();
        List<ActiveRule> frameworkRules = CollectRules([FrameworkStyleDefaults.ControlDefaults], properties,
            viewportWidth, viewportHeight);
        List<ActiveRule> authorRules = CollectRules(authorSheets, properties, viewportWidth, viewportHeight);
        List<ActiveRule> themeRules = CollectRules(themeSheets, properties, viewportWidth, viewportHeight);
        Dictionary<StyleSheet, List<ActiveRule>> componentRules = [];
        if (!root.OwnerThreadId.HasValue || root.MayHaveComponentStyleSheets)
        {
            componentRules = CollectComponentRules(Walk(root), properties, viewportWidth, viewportHeight);
            root.MayHaveComponentStyleSheets = componentRules.Count != 0;
        }

        if (componentRules.Values.Any(rules => rules.Any(active => active.Rule.ContainerWidth is not null)))
        {
            if (!viewportWidth.HasValue)
                throw new InvalidOperationException("Container width rules require Update(root, viewportWidth) with the actual viewport width.");
            return UpdateCore(root, viewportWidth, viewportHeight, pendingElements: null,
                layoutViewportWidth: layoutViewportWidth ?? viewportWidth, participatingOverride: !root.ResolveAllStyles,
                hasContainerWidthConditions: true);
        }
        VerifyViewportDimensions(componentRules.Keys, viewportWidth, viewportHeight);
        ThemeAppearance appearance = themeSheets.Count == 0 ? ThemeAppearance.Unspecified : themeSheets[^1].ThemeAppearance;
        var budgets = new ResolutionBudget();
        var customByElement = new Dictionary<UiElement, Dictionary<string, ComputedCustomValue>>(ReferenceEqualityComparer.Instance);
        var stagedDisplayByElement = new Dictionary<UiElement, IEffectiveStyle>(ReferenceEqualityComparer.Instance);
        var works = new List<HostedNodeWork>();
        bool hasInlineAuthoredDeclarations = false;
        var boundariesToClear = new List<UiElement>();

        bool hasEligiblePreviousSnapshot = componentRules.Count == 0 && previousWasParticipating && previousSnapshot is not null &&
            previousSnapshot.Participating && ReferenceEquals(previousSnapshot.Root, root) &&
            previousSnapshot.RootOwnerThreadId == root.OwnerThreadId &&
            previousSnapshot.RootAttachment == root.AttachmentVersion &&
            root.HasStyleSheetReferences(previousSnapshot.AuthorSheets, previousSnapshot.ThemeSheets) &&
            !root.HasOrdinaryStyleDiagnostics;
        if (!hasEligiblePreviousSnapshot) previousSnapshot = null;

        // A breakpoint can change the winners, but their previous count still helps size the dictionary.
        var nodesForSizing = previousSnapshot?.Nodes;
        if (previousSnapshot is not null &&
            !ViewportDimensionsCompatible(authorSheets, themeSheets, previousSnapshot.ViewportWidth,
                previousSnapshot.ViewportHeight, viewportWidth, viewportHeight))
            previousSnapshot = null;

        List<UiNode>? pendingNodes = null;
        bool pendingEligible = pendingElements is { Count: > 0 } && previousSnapshot is not null &&
            CanResolvePendingElements(previousSnapshot, root, viewportWidth, viewportHeight,
                pendingElements, frameworkRules, includesPlaceholderChange: includesPlaceholderChange);
        bool pendingShortcut = pendingEligible &&
            TryCollectParticipatingNodes(root, previousSnapshot!, out pendingNodes, pendingElements);

        bool regionPathValid = requestedRegion is not null && previousSnapshot is not null &&
            CanUseHostedRegionPath(root, requestedRegion, previousSnapshot);
        bool useRegion = regionPathValid && requestedRegion is { Parent: { } regionParent } &&
            CanResolveRegion(root, [requestedRegion], requestedRegion, properties,
                GetResolutionProperties(properties), authorRules, themeRules, frameworkRules,
                hasInlineAuthoredDeclarations: false, participating: true) &&
            previousSnapshot!.Properties.All(item => regionParent.TryGetUnanimatedStyleBoxed(item.Property, out _));
        if (previousSnapshot is not null && (pendingShortcut || useRegion))
            foreach (ResolutionProperty item in previousSnapshot!.Properties) properties.Add(item.Property);
        if (!pendingShortcut) pendingElements = null;
        if (!useRegion) requestedRegion = null;

        Stack<UiNode>? stack = pendingShortcut ? null : new Stack<UiNode>();
        stack?.Push(requestedRegion ?? root);
        UiElement? ancestorNeedingPreparation = null;
        int pendingNodeIndex = 0;
        while (pendingShortcut ? pendingNodeIndex < pendingNodes!.Count : stack!.Count != 0)
        {
            UiNode node = pendingShortcut ? pendingNodes![pendingNodeIndex++] : stack!.Pop();
            if (ancestorNeedingPreparation is not null && !IsWithin(ancestorNeedingPreparation, node))
                ancestorNeedingPreparation = null;
            if (node.OwnerThreadId != root.OwnerThreadId || node.IsDisposed || node.IsDetaching)
                throw new InvalidOperationException("A participating style node is no longer current on the root's owner thread.");

            bool isPendingElement = pendingShortcut && node is UiElement pendingElement &&
                pendingElements!.Contains(pendingElement);
            if (pendingShortcut && ancestorNeedingPreparation is null && !isPendingElement)
                continue;

            CollectNodeProperties(node, properties, ref hasInlineAuthoredDeclarations);
            if (node is not UiElement element)
            {
                works.Add(new HostedNodeWork(node, null, null, null, null, null, false));
                continue;
            }

            NodeStyleSnapshot? priorNode = nodesForSizing?.GetValueOrDefault(node);
            CascadeWinners winners = BuildWinners(element, frameworkRules, themeRules, authorRules,
                properties, componentRules: componentRules,
                previousTypedWinnerCount: priorNode?.TypedWinnerCount ?? 0);
            if (isPendingElement && ancestorNeedingPreparation is null &&
                !CanReusePendingAncestor(element, winners, previousSnapshot!))
                ancestorNeedingPreparation = element;
            Dictionary<string, ComputedCustomValue>? inheritedCustom = element.Parent is UiElement parent &&
                customByElement.TryGetValue(parent, out var parentValues) ? parentValues : null;
            Dictionary<string, ComputedCustomValue> custom = ComputeCustomProperties(winners, inheritedCustom, budgets);
            customByElement.Add(element, custom);
            var shorthandResults = new Dictionary<AuthoredCssDeclaration, ShorthandResolution>(ReferenceEqualityComparer.Instance);
            var displayDiagnostics = new List<StyleResolutionDiagnostic>();
            bool displayDiagnosticsTruncated = false;
            IEffectiveStyle? ParentDisplay(UiElement parent, IStyleProperty property)
            {
                if (!ReferenceEquals(property, LayoutProperties.Display))
                    return null;
                if (stagedDisplayByElement.TryGetValue(parent, out IEffectiveStyle? staged)) return staged;
                return parent.TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out IEffectiveStyle stored) ? stored : null;
            }
            IEffectiveStyle stagedDisplay = ResolveWithDeferred(element, LayoutProperties.Display, true,
                winners, custom, budgets, ref shorthandResults, displayDiagnostics,
                ref displayDiagnosticsTruncated, ParentDisplay);
            stagedDisplayByElement[element] = stagedDisplay;
            works.Add(new HostedNodeWork(node, winners, custom, shorthandResults, stagedDisplay,
                displayDiagnostics, displayDiagnosticsTruncated));

            IEffectiveStyle priorDisplay = default!;
            bool hadPriorDisplay = element.TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out priorDisplay!);
            if (Equals(stagedDisplay.ValueUntyped, LayoutDisplay.None))
            {
                if (!previousWasParticipating || !hadPriorDisplay || !Equals(priorDisplay.ValueUntyped, LayoutDisplay.None))
                    boundariesToClear.Add(element);
            }
            else if (!pendingShortcut) PushChildren(stack!, node);
        }

        ResolutionProperty[] resolutionProperties = FinaliseResolutionProperties(properties);
        if (pendingShortcut && previousSnapshot is not null &&
            !SamePropertySequence(previousSnapshot.Properties, resolutionProperties))
            return UpdateHostedCore(root, viewportWidth, viewportHeight, null,
                previousParticipationOverride: previousWasParticipating, layoutViewportWidth: layoutViewportWidth);
        if (useRegion && requestedRegion is { } discoveredRegion &&
            !CanResolveRegion(root, works.Select(work => work.Node), discoveredRegion, properties, resolutionProperties,
                authorRules, themeRules, frameworkRules, hasInlineAuthoredDeclarations, participating: true))
            return UpdateHostedCore(root, viewportWidth, viewportHeight, null,
                previousParticipationOverride: previousWasParticipating, layoutViewportWidth: layoutViewportWidth);
        if (pendingShortcut && previousSnapshot is not null &&
            !ArePendingWorksCurrent(root, previousSnapshot, works))
            return UpdateHostedCore(root, viewportWidth, viewportHeight, null,
                previousParticipationOverride: previousWasParticipating, layoutViewportWidth: layoutViewportWidth);
        var input = new HostedPassInput(properties, frameworkRules, themeRules, authorRules, componentRules, appearance,
            works, budgets, hasInlineAuthoredDeclarations, previousWasParticipating,
            boundariesToClear, useRegion, useRegion ? requestedRegion : null,
            pendingShortcut, resolutionProperties);
        return UpdateCore(root, viewportWidth, viewportHeight,
            useRegion ? requestedRegion : null, useRegion ? reuseCandidates : null,
            pendingShortcut ? pendingElements : null, input, hasContainerWidthConditions: false);
    }
    internal static bool IsRawLocalGeometryWrite(LocalStyleMutation mutation) =>
        mutation.HadOldValue && mutation.HasNewValue && LocalGeometryProperties.Contains(mutation.Property) &&
        mutation.AfterRevision == unchecked(mutation.BeforeRevision + 1) &&
        mutation.Property.IsValidBoxed(mutation.OldValue) && mutation.Property.IsValidBoxed(mutation.NewValue);

    internal bool TryUpdateLocalGeometry(UiRoot root, double? viewportWidth, double? viewportHeight,
        IReadOnlyList<LocalGeometryStyleChange> changes, out bool layoutChanged)
    {
        try
        {
            bool updated = TryUpdateLocalGeometryCore(root, viewportWidth, viewportHeight, changes, out layoutChanged);
            if (!updated) _previousSuccessfulSnapshot = null;
            return updated;
        }
        catch
        {
            _previousSuccessfulSnapshot = null;
            throw;
        }
    }

    internal bool TryUpdateLocalBackgroundColorAssignment(UiRoot root, UiElement element,
        LocalStyleMutation mutation, double? viewportWidth, double? viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(element);
        root.VerifyOwnerThread();
        if (!mutation.HasNewValue || !ReferenceEquals(mutation.Property, StyleProperties.BackgroundColor))
            return false;
        if (mutation.AfterRevision != unchecked(mutation.BeforeRevision + 1) ||
            element.LocalStyle.Revision != mutation.AfterRevision ||
            !element.LocalStyle.TryGetEntry(StyleProperties.BackgroundColor, out object? currentValue, out long currentOrder) ||
            !Equals(currentValue, mutation.NewValue) || currentOrder != mutation.AfterRevision)
            return false;
        // A first local value may mask an invalid authored value and needs a style pass to clear its diagnostic.
        if (!mutation.HadOldValue && root.HasOrdinaryStyleDiagnostics) return false;

        IStyleProperty backgroundProperty = StyleProperties.BackgroundColor;
        Candidate candidate = MakeLocalCandidate(currentValue, currentOrder);
        IEffectiveStyle effective = backgroundProperty.MakeEffective(candidate.Value, candidate.Source);
        StyleReuseSnapshot? snapshot = _previousSuccessfulSnapshot;
        bool hasCurrentEffective = element.TryGetUnanimatedStyleBoxed(backgroundProperty,
            out IEffectiveStyle currentEffective);
        element.SetEffectiveStyleUntyped(StyleProperties.BackgroundColor, effective);

        if (snapshot is null || !ReferenceEquals(snapshot.Root, root) ||
            snapshot.RootOwnerThreadId != root.OwnerThreadId || snapshot.RootAttachment != root.AttachmentVersion ||
            snapshot.Participating != root.HasParticipatingStyles ||
            !root.HasStyleSheetReferences(snapshot.AuthorSheets, snapshot.ThemeSheets) || root.HasOrdinaryStyleDiagnostics ||
            !ViewportDimensionsCompatible(snapshot.AuthorSheets, snapshot.ThemeSheets,
                snapshot.ViewportWidth, snapshot.ViewportHeight, viewportWidth, viewportHeight))
            return true;

        if (!snapshot.Nodes.TryGetValue(element, out NodeStyleSnapshot? nodeSnapshot) || nodeSnapshot is null ||
            !HasSameNodeStamp(element, nodeSnapshot) || nodeSnapshot.LocalStyleRevision != mutation.BeforeRevision)
            return true;

        if (!hasCurrentEffective ||
            !nodeSnapshot.Properties.TryGetValue(backgroundProperty, out PropertyStyleSnapshot? propertySnapshot) ||
            propertySnapshot is null || !ReferenceEquals(propertySnapshot.Output, currentEffective))
            return true;

        // This single write has already taken effect. Geometry batches must still stage every change before publishing.
        propertySnapshot.RefreshLocalCandidate(candidate, effective);
        nodeSnapshot.LocalStyleRevision = mutation.AfterRevision;
        return true;
    }

    private bool TryUpdateLocalGeometryCore(UiRoot root, double? viewportWidth, double? viewportHeight,
        IReadOnlyList<LocalGeometryStyleChange> changes, out bool layoutChanged)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(changes);
        root.VerifyOwnerThread();
        layoutChanged = false;
        StyleReuseSnapshot? snapshot = _previousSuccessfulSnapshot;
        if (snapshot is null || snapshot.SafeLocalGeometryProperties.Count == 0 ||
            !ReferenceEquals(snapshot.Root, root) || snapshot.RootOwnerThreadId != root.OwnerThreadId ||
            snapshot.RootAttachment != root.AttachmentVersion ||
            snapshot.Participating != root.HasParticipatingStyles ||
            !root.HasStyleSheetReferences(snapshot.AuthorSheets, snapshot.ThemeSheets) ||
            root.HasOrdinaryStyleDiagnostics || changes.Count == 0)
            return false;
        if (!ViewportDimensionsCompatible(snapshot.AuthorSheets, snapshot.ThemeSheets,
            snapshot.ViewportWidth, snapshot.ViewportHeight, viewportWidth, viewportHeight)) return false;

        IReadOnlyList<UiNode> nodes;
        if (snapshot.Participating)
        {
            if (!TryCollectParticipatingNodes(root, snapshot, out List<UiNode>? storedNodes) || storedNodes is null)
                return false;
            nodes = storedNodes;
        }
        else
        {
            nodes = Walk(root).ToArray();
            if (nodes.Count != snapshot.Nodes.Count) return false;
            for (int i = 0; i < nodes.Count; i++)
                if (!snapshot.Nodes.TryGetValue(nodes[i], out NodeStyleSnapshot? stamp) || stamp is null ||
                    !HasSameNodeStamp(nodes[i], stamp)) return false;
        }

        var replacements = new List<LocalGeometryReplacement>();
        var refreshedNodeSnapshots = new Dictionary<UiElement, NodeStyleSnapshot>(ReferenceEqualityComparer.Instance);
        bool stagedLayoutChanged = false;

        foreach (LocalGeometryStyleChange change in changes)
        {
            if (!snapshot.Nodes.TryGetValue(change.Element, out NodeStyleSnapshot? nodeSnapshot) || nodeSnapshot is null ||
                change.StartRevision != nodeSnapshot.LocalStyleRevision) return false;

            Dictionary<IStyleProperty, PropertyStyleSnapshot>? refreshedProperties = null;
            foreach (LocalStyleMutation mutation in change.Mutations)
            {
                IStyleProperty property = mutation.Property;
                if (!snapshot.SafeLocalGeometryProperties.Contains(property) ||
                    !nodeSnapshot.Properties.TryGetValue(property, out PropertyStyleSnapshot? propertySnapshot) ||
                    propertySnapshot is null || !propertySnapshot.HasCandidate || propertySnapshot.Candidate.Authored is not null ||
                    propertySnapshot.Candidate.Source.Origin != StyleOrigin.Local || propertySnapshot.Candidate.Rank != 7 ||
                    propertySnapshot.ParentInput is not null || propertySnapshot.ParentOutput is not null ||
                    propertySnapshot.Output.Source.Origin != StyleOrigin.Local ||
                    !Equals(propertySnapshot.Candidate.Value, mutation.OldValue) ||
                    !Equals(propertySnapshot.Output.ValueUntyped, mutation.OldValue) ||
                    !change.Element.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle currentEffective) ||
                    !ReferenceEquals(propertySnapshot.Output, currentEffective) ||
                    !change.Element.LocalStyle.TryGetEntry(property, out object? currentValue, out long currentOrder) ||
                    !Equals(currentValue, mutation.NewValue) || currentOrder != mutation.AfterRevision)
                    return false;

                IEffectiveStyle effective = property.MakeEffective(currentValue, new StyleSource(StyleOrigin.Local));
                Candidate candidate = propertySnapshot.Candidate with
                { Value = currentValue, DeclarationOrder = currentOrder };
                refreshedProperties ??= new Dictionary<IStyleProperty, PropertyStyleSnapshot>(nodeSnapshot.Properties,
                    ReferenceEqualityComparer.Instance);
                refreshedProperties[property] = propertySnapshot with
                { Candidate = candidate, Output = effective, ParentInput = null, ParentOutput = null };
                if (property.Effect == StyleEffect.Layout && !Equals(propertySnapshot.Output.ValueUntyped, currentValue))
                    stagedLayoutChanged = true;
                replacements.Add(new(change.Element, property, effective));
            }
            if (refreshedProperties is not null)
                refreshedNodeSnapshots.Add(change.Element, nodeSnapshot with
                { LocalStyleRevision = change.EndRevision, Properties = refreshedProperties });
        }
        if (replacements.Count == 0) return false;
        foreach (UiNode node in nodes)
        {
            if (node is not UiElement element) continue;
            long expectedRevision = refreshedNodeSnapshots.TryGetValue(element, out NodeStyleSnapshot? refreshed)
                ? refreshed.LocalStyleRevision : snapshot.Nodes[element].LocalStyleRevision;
            if (element.LocalStyle.Revision != expectedRevision) return false;
        }
        foreach (LocalGeometryReplacement replacement in replacements)
            replacement.Element.SetEffectiveStyleUntyped(replacement.Property, replacement.Effective);
        foreach (var pair in refreshedNodeSnapshots) snapshot.Nodes[pair.Key] = pair.Value;
        layoutChanged = stagedLayoutChanged;
        return true;
    }

    internal bool UpdateLayoutPreparationRegion(UiRoot root, double viewportWidth, double viewportHeight,
        UiElement region, IReadOnlyList<StructuralReuseCandidate> reuseCandidates, double? layoutViewportWidth = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(reuseCandidates);
        if (!double.IsFinite(viewportWidth) || viewportWidth < 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        if (!double.IsFinite(viewportHeight) || viewportHeight < 0) throw new ArgumentOutOfRangeException(nameof(viewportHeight));
        if (HasContainerWidthConditions(root.StyleSheets, root.ThemeStyleSheets))
            return UpdateCore(root, viewportWidth, viewportHeight,
                layoutViewportWidth: layoutViewportWidth ?? viewportWidth,
                participatingOverride: !root.ResolveAllStyles, hasContainerWidthConditions: true);
        if (!root.ResolveAllStyles)
            return UpdateHostedCore(root, viewportWidth, viewportHeight, null, region, reuseCandidates,
                layoutViewportWidth: layoutViewportWidth);
        return UpdateCore(root, viewportWidth, viewportHeight, region, reuseCandidates,
            layoutViewportWidth: layoutViewportWidth, hasContainerWidthConditions: null);
    }

    private bool UpdateCore(UiRoot root, double? viewportWidth, double? viewportHeight = null, UiElement? requestedRegion = null,
        IReadOnlyList<StructuralReuseCandidate>? reuseCandidates = null, IReadOnlySet<UiElement>? pendingElements = null,
        HostedPassInput? hostedInput = null, double? layoutViewportWidth = null,
        bool? participatingOverride = null, bool? hasContainerWidthConditions = null,
        bool includesPlaceholderChange = false)
    {
        StyleReuseSnapshot? previousSnapshot = _previousSuccessfulSnapshot;
        _previousSuccessfulSnapshot = null;
        ArgumentNullException.ThrowIfNull(root);
        root.VerifyOwnerThread();
        root.MarkPresentationInputsUnsettled();
        bool previousWasParticipating = hostedInput?.PreviousWasParticipating ?? root.HasParticipatingStyles;
        root.HasParticipatingStyles = false;
        using var passTiming = UiBenchmarkTrace.BeginStylePassTiming();
        var authorSheets = root.StyleSheets;
        var themeSheets = root.ThemeStyleSheets;
        IReadOnlyList<UiNode>? ordinaryNodes = hostedInput is null ? Walk(root).ToArray() : null;
        IEnumerable<UiNode> nodes = ordinaryNodes ?? hostedInput!.Works.Select(work => work.Node);
        var properties = hostedInput?.Properties ?? CreateResolutionPropertySet();
        var componentRules = hostedInput?.ComponentRules ?? CollectComponentRules(nodes, properties, viewportWidth, viewportHeight);
        bool containerQueryPass = hasContainerWidthConditions ??
            (HasContainerWidthConditions(authorSheets, themeSheets) ||
                componentRules.Values.Any(rules => rules.Any(active => active.Rule.ContainerWidth is not null)));
        if (containerQueryPass && !viewportWidth.HasValue)
            throw new InvalidOperationException("Container width rules require Update(root, viewportWidth) with the actual viewport width.");
        layoutViewportWidth ??= viewportWidth;
        if (!viewportWidth.HasValue || !viewportHeight.HasValue)
        {
            VerifyViewportDimensions(authorSheets.Concat(themeSheets), viewportWidth, viewportHeight);
            VerifyViewportDimensions(componentRules.Keys,
                viewportWidth, viewportHeight);
        }
        if (containerQueryPass)
        {
            requestedRegion = null;
            reuseCandidates = null;
            pendingElements = null;
        }
        var diagnostics = new List<StyleResolutionDiagnostic>();
        bool diagnosticsTruncated = false;
        var budgets = hostedInput?.Budget ?? new ResolutionBudget();
        var customByElement = new Dictionary<UiElement, Dictionary<string, ComputedCustomValue>>(ReferenceEqualityComparer.Instance);
        bool hasInlineAuthoredDeclarations = false;
        if (hostedInput is null)
        foreach (var node in nodes)
        {
            if (node is UiElement element) AddFrameworkOwnerContributions(element, properties, null);
            CollectNodeProperties(node, properties, ref hasInlineAuthoredDeclarations);
        }
        var frameworkRules = hostedInput?.FrameworkRules ?? CollectRules([FrameworkStyleDefaults.ControlDefaults], properties, viewportWidth, viewportHeight);
        var authorRules = hostedInput?.AuthorRules ?? CollectRules(authorSheets, properties, viewportWidth, viewportHeight);
        var themeRules = hostedInput?.ThemeRules ?? CollectRules(themeSheets, properties, viewportWidth, viewportHeight);
        ThemeAppearance appearance = hostedInput?.Appearance ?? (themeSheets.Count == 0 ? ThemeAppearance.Unspecified : themeSheets[^1].ThemeAppearance);
        if (hostedInput is not null) hasInlineAuthoredDeclarations = hostedInput.HasInlineAuthoredDeclarations;

        ResolutionProperty[] resolutionProperties = hostedInput?.ResolutionProperties ??
            FinaliseResolutionProperties(properties);
        passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
        StyleSheet[] authorSheetSnapshot = authorSheets.ToArray();
        StyleSheet[] themeSheetSnapshot = themeSheets.ToArray();
        bool participatingPass = hostedInput is not null || participatingOverride == true;
        if (hostedInput?.RegionScoped == true) requestedRegion = hostedInput.Region;
        bool cacheEligible = componentRules.Count == 0 && !containerQueryPass &&
            (requestedRegion is null || participatingPass && hostedInput?.RegionScoped == true) && !hasInlineAuthoredDeclarations &&
            !root.HasOrdinaryStyleDiagnostics &&
            resolutionProperties.All(item => item.FixedEffect.HasValue);

        HashSet<IStyleProperty>? safeLocalGeometryProperties = null;
        if (cacheEligible && hostedInput?.RegionScoped != true)
        {
            safeLocalGeometryProperties = hostedInput?.PendingShortcut == true
                ? previousSnapshot!.SafeLocalGeometryProperties
                : GetSafeLocalGeometryProperties(authorSheets, themeSheets, nodes);
        }

        if (participatingPass)
        {
            if (!previousWasParticipating || hostedInput?.RegionScoped == true || previousSnapshot is null ||
                !CanReuseSnapshot(previousSnapshot, root,
                    authorSheetSnapshot, themeSheetSnapshot, resolutionProperties, cacheEligible, participating: true))
                previousSnapshot = null;
        }
        else if (previousSnapshot is not null && !CanReuseSnapshot(previousSnapshot, root,
            authorSheetSnapshot, themeSheetSnapshot, resolutionProperties, cacheEligible, participating: false))
        {
            previousSnapshot = null;
        }
        bool resolvePendingElements = hostedInput?.PendingShortcut == true ||
            pendingElements is { Count: > 0 } && requestedRegion is null &&
            previousSnapshot is not null && CanResolvePendingElements(previousSnapshot, root,
                viewportWidth, viewportHeight, pendingElements, frameworkRules, ordinaryNodes,
                includesPlaceholderChange);
        Dictionary<UiNode, NodeStyleSnapshot>? stagedNodeSnapshots = hostedInput?.PendingShortcut == true &&
            previousSnapshot is not null ? previousSnapshot.Nodes : null;
        bool nodeSetChanged = previousSnapshot is null;
        IReadOnlyList<UiNode>? resolutionNodes = ordinaryNodes;
        HashSet<UiElement>? reusableRows = null;
        bool regionInputsStable = false;
        UiElement? skippedRow = null;
        UiElement? changedSubtree = null;
        if (componentRules.Count == 0 && requestedRegion is { } region && CanResolveRegion(root, nodes, region, properties, resolutionProperties,
            authorRules, themeRules, frameworkRules, hasInlineAuthoredDeclarations, participatingPass))
        {
            UiNode[] regionNodes = participatingPass ? nodes.ToArray() : Walk(region).ToArray();
            if (reuseCandidates is { Count: > 0 } &&
                authorRules.Concat(themeRules).Concat(frameworkRules).All(active => active.Rule.MinWidth is null && active.Rule.ViewportRanges is null &&
                    active.Rule.Selector.IsStableForGridRows(regionNodes)))
            {
                reusableRows = new HashSet<UiElement>(reuseCandidates.Count, ReferenceEqualityComparer.Instance);
                foreach (StructuralReuseCandidate candidate in reuseCandidates)
                    if (candidate.Element.OwnerThreadId == root.OwnerThreadId && !candidate.Element.IsDisposed &&
                        ReferenceEquals(candidate.Element.Parent, region) && candidate.Element.AttachmentVersion == candidate.Attachment &&
                        candidate.Element.ChildStructureRevision == candidate.ChildStructureRevision &&
                        HasCurrentPropertySet(candidate.Element, resolutionProperties))
                        reusableRows.Add(candidate.Element);
                regionInputsStable = reusableRows.Count != 0;
            }
            resolutionNodes = regionNodes;
        }
        var layoutChanged = false;
        var containerWidthLookup = containerQueryPass && layoutViewportWidth is double knownLayoutWidth
            ? BlockLayout.CreateContainerWidthLookup(root, knownLayoutWidth)
            : null;
        var containerBoundariesToClear = containerQueryPass && participatingPass ? new List<UiElement>() : null;
        IEnumerable<(UiNode Node, HostedNodeWork? Work)> passItems;
        if (hostedInput is not null)
        {
            passItems = hostedInput.Works.Select(static work => (work.Node, (HostedNodeWork?)work));
        }
        else
        {
            IEnumerable<UiNode> passNodes = containerQueryPass
                ? WalkContainerQueryPass(root, participatingPass)
                : resolutionNodes!;
            passItems = passNodes.Select(static node => (node, (HostedNodeWork?)null));
        }
        foreach (var (node, hostedWork) in passItems)
        {
            if (resolvePendingElements)
            {
                if (changedSubtree is not null && !IsWithin(changedSubtree, node)) changedSubtree = null;
                bool isPendingElement = node is UiElement pendingElement && pendingElements!.Contains(pendingElement);
                if (!isPendingElement && changedSubtree is null)
                {
                    continue;
                }
            }
            if (skippedRow is { } previousRow)
            {
                if (IsWithin(previousRow, node)) continue;
                skippedRow = null;
            }
            if (node is UiElement currentElement && reusableRows is { Count: > 0 } && regionInputsStable && reusableRows.Contains(currentElement))
            { skippedRow = currentElement; continue; }
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.Matching);
            NodeStyleSnapshot? previousNode = null;
            bool hasPreviousNode = cacheEligible && previousSnapshot is not null && previousSnapshot.Nodes.TryGetValue(node, out previousNode);
            CascadeWinners? winners = hostedWork?.Winners;
            if (hostedInput is null && node is UiElement element)
                winners = BuildWinners(element, frameworkRules, themeRules, authorRules,
                    containerWidthLookup: containerWidthLookup, componentRules: componentRules,
                    previousTypedWinnerCount: previousNode?.TypedWinnerCount ?? 0);

            Dictionary<string, ComputedCustomValue>? customValues = null;
            if (hostedInput is not null) customValues = hostedWork!.CustomValues;
            else if (node is UiElement customElement)
            {
                Dictionary<string, ComputedCustomValue>? parentValues = customElement.Parent is UiElement parentElement && customByElement.TryGetValue(parentElement, out var inherited)
                    ? inherited : null;
                customValues = ComputeCustomProperties(winners!, parentValues, budgets);
                customByElement.Add(customElement, customValues);
            }
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
            Dictionary<AuthoredCssDeclaration, ShorthandResolution>? shorthandResults = hostedWork?.ShorthandResults;
            if (cacheEligible && !hasPreviousNode) nodeSetChanged = true;
            bool nodeCanReuse = hasPreviousNode && HasSameNodeStamp(node, previousNode!);
            bool effectiveStyleChanged = false;
            IEffectiveStyle? previousDisplay = null;
            bool hadPreviousDisplay = node is UiElement displayElementBefore &&
                displayElementBefore.TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out previousDisplay!);
            object? previousDisplayValue = previousDisplay?.ValueUntyped;
            Dictionary<IStyleProperty, PropertyStyleSnapshot>? stagedProperties = null;
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.ResolvePublish);
            ResolutionProperty[] nodeResolutionProperties = resolutionProperties;
            if (node is UiElement optedElement && optedElement.CssVariableProperties.Count != 0)
            {
                IStyleProperty[] localInputs = optedElement.CssVariableProperties
                    .Where(property => !properties.Contains(property)).ToArray();
                if (localInputs.Length != 0)
                    nodeResolutionProperties = [.. resolutionProperties,
                        .. localInputs.Select(property => new ResolutionProperty(property, property.Effect,
                            CanOmitInitialDefault: false))];
            }
            foreach (ResolutionProperty resolutionProperty in nodeResolutionProperties)
            {
                IStyleProperty property = resolutionProperty.Property;
                StyleEffect? fixedEffect = resolutionProperty.FixedEffect;
                bool isCssVariableProperty = node is UiElement variableOwner &&
                    variableOwner.IsCssVariableProperty(property);
                bool wasAutoMargin = node is UiElement marginElementBefore && LayoutProperties.IsMarginProperty(property) &&
                    marginElementBefore.IsMarginAuto((StyleProperty<double>)property);
                Candidate currentCandidate = default;
                bool hasCandidate = winners is not null && winners.Typed.TryGetValue(property, out currentCandidate);
                bool hasDeferredCandidate = winners?.ContainsDeferred(property) == true;
                IEffectiveStyle? previous = null;
                if (fixedEffect is null or StyleEffect.Layout || resolvePendingElements)
                {
                    if (node is UiElement previousElement && previousElement.TryGetUnanimatedStyleBoxed(property, out var oldElement)) previous = oldElement;
                    else if (node is UiText previousText && previousText.TryGetEffectiveStyleBoxed(property, out var oldText)) previous = oldText;
                }
                var hadPrevious = previous is not null;
                IEffectiveStyle reusedStyle = default!;
                bool reused = !isCssVariableProperty && !hasDeferredCandidate && nodeCanReuse && fixedEffect.HasValue &&
                    TryReuseEffective(node, resolutionProperty, currentCandidate, hasCandidate, previousNode!,
                        out reusedStyle);
                object? previousValue = reused ? null : previous?.ValueUntyped;
                IEffectiveStyle resolved;
                if (reused) resolved = reusedStyle;
                else if (hostedWork?.StagedDisplay is { } stagedDisplay && ReferenceEquals(property, LayoutProperties.Display))
                    resolved = stagedDisplay;
                else if (isCssVariableProperty && node is UiElement cssVariableElement)
                    resolved = ResolveCssVariable(cssVariableElement, property, winners!, customValues!,
                        diagnostics, ref diagnosticsTruncated);
                else
                    resolved = node is UiElement elementNode
                        ? ResolveWithDeferred(elementNode, property, fixedEffect.HasValue, winners!, customValues!, budgets,
                            ref shorthandResults, diagnostics, ref diagnosticsTruncated)
                        : ResolveText((UiText)node, property);
                if (ReferenceEquals(property, LayoutProperties.Display) && hostedWork?.DisplayDiagnostics is { Count: > 0 } stagedDisplayDiagnostics)
                    AppendDiagnostics(diagnostics, stagedDisplayDiagnostics, ref diagnosticsTruncated,
                        hostedWork.DisplayDiagnosticsTruncated);
                if (ReferenceEquals(node, requestedRegion) && regionInputsStable)
                {
                    IEffectiveStyle? priorStyle = node is UiElement regionElement &&
                        regionElement.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle prior) ? prior : null;
                    object? priorValue = priorStyle?.ValueUntyped;
                    object? resolvedValue = resolved.ValueUntyped;
                    if (priorStyle is null ||
                        !IsSafeReuseValue(priorValue) || !IsSafeReuseValue(resolvedValue) ||
                        !Equals(priorValue, resolvedValue) || priorStyle.Source != resolved.Source)
                        regionInputsStable = false;
                }
                if (!reused)
                {
                    if (node is UiElement targetElement) targetElement.SetEffectiveStyleUntyped(property, resolved);
                    else ((UiText)node).SetEffectiveStyleUntyped(property, resolved);
                }
                bool isAutoMargin = node is UiElement styledMargin && LayoutProperties.IsMarginProperty(property) &&
                    styledMargin.IsMarginAuto((StyleProperty<double>)property);
                bool autoMarginChanged = wasAutoMargin != isAutoMargin;
                if (resolvePendingElements && (!hadPrevious || autoMarginChanged || !reused && (!IsSafeReuseValue(previous!.ValueUntyped) ||
                    !IsSafeReuseValue(resolved.ValueUntyped) || !Equals(previous.ValueUntyped, resolved.ValueUntyped) ||
                    previous.Source != resolved.Source))) effectiveStyleChanged = true;
                if (cacheEligible && !reused && !isCssVariableProperty && !hasDeferredCandidate)
                {
                    bool omitInitialDefault = IsOmittableInitialDefault(resolutionProperty.CanOmitInitialDefault,
                        hasCandidate, resolved);
                    bool isCalculatedSpacing = hasCandidate && LayoutProperties.IsSpacingProperty(property) &&
                        currentCandidate.Value is LayoutLength { Kind: LayoutLengthKind.Calculated };
                    bool canStore = !omitInitialDefault && IsReuseValue(resolved.ValueUntyped) &&
                        (!hasCandidate || IsReuseValue(currentCandidate.Value) && currentCandidate.Authored is null) &&
                        !isCalculatedSpacing;
                    if (canStore || stagedProperties is not null || hasPreviousNode && previousNode!.Properties.ContainsKey(property))
                    {
                        stagedProperties ??= hasPreviousNode
                            ? new Dictionary<IStyleProperty, PropertyStyleSnapshot>(previousNode!.Properties, ReferenceEqualityComparer.Instance)
                            : new Dictionary<IStyleProperty, PropertyStyleSnapshot>(ReferenceEqualityComparer.Instance);
                        if (canStore)
                        {
                            UiElement? parentInput = GetRequiredParent(node, property, hasCandidate, currentCandidate);
                            IEffectiveStyle? parentOutput = null;
                            if (parentInput is not null && parentInput.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle capturedParentOutput))
                                parentOutput = capturedParentOutput;
                            double? elementFontSize = null;
                            double? rootFontSize = null;
                            if (node is UiElement fontElement && currentCandidate.Value is LayoutLength length &&
                                length.Kind is LayoutLengthKind.Em or LayoutLengthKind.Rem)
                            {
                                elementFontSize = GetElementFontSize(fontElement);
                                rootFontSize = GetRootFontSize(fontElement);
                            }
                            bool parentMarginIsAuto = parentInput is not null && property is StyleProperty<double> marginProperty &&
                                LayoutProperties.IsMarginProperty(property) && parentInput.IsMarginAuto(marginProperty);
                            stagedProperties[property] = new PropertyStyleSnapshot(hasCandidate, currentCandidate, resolved,
                                parentInput, parentOutput, isAutoMargin, parentMarginIsAuto, elementFontSize, rootFontSize);
                        }
                        else stagedProperties.Remove(property);
                    }
                }
                if ((fixedEffect ?? property.Effect) == StyleEffect.Layout &&
                    (!hadPrevious || autoMarginChanged || !reused && !Equals(previousValue, resolved.ValueUntyped)))
                    layoutChanged = true;
            }
            if (containerBoundariesToClear is not null && node is UiElement hiddenBoundary &&
                Equals(hiddenBoundary.StoredDisplay, LayoutDisplay.None) &&
                (!previousWasParticipating || !hadPreviousDisplay || !Equals(previousDisplayValue, LayoutDisplay.None)))
                containerBoundariesToClear.Add(hiddenBoundary);
            passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
            if (node is UiElement appearanceOwner) appearanceOwner.OnThemeAppearanceResolved(appearance);
            if (node is UiElement styledElement)
                styledElement.SetBackgroundColorCascadeImportant(IsBackgroundColorImportant(winners!));
            if (effectiveStyleChanged && node is UiElement changedElement && changedSubtree is null)
                changedSubtree = changedElement;
            bool localStyleRevisionChanged = node is UiElement localStyleElement && hasPreviousNode &&
                localStyleElement.LocalStyle.Revision != previousNode!.LocalStyleRevision;
            if (cacheEligible && (stagedProperties is not null || !hasPreviousNode || !nodeCanReuse || localStyleRevisionChanged))
            {
                stagedNodeSnapshots ??= previousSnapshot is null
                    ? new Dictionary<UiNode, NodeStyleSnapshot>(ReferenceEqualityComparer.Instance)
                    : new Dictionary<UiNode, NodeStyleSnapshot>(previousSnapshot.Nodes, ReferenceEqualityComparer.Instance);
                stagedNodeSnapshots[node] = CaptureNodeSnapshot(node, stagedProperties ??
                    (hasPreviousNode ? previousNode!.Properties : EmptyPropertySnapshots), winners?.Typed.Count ?? 0);
            }
        }
        passTiming?.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
        root.PublishStyleDiagnostics(diagnostics, diagnosticsTruncated);
        if (hostedInput is not null)
            foreach (UiElement boundary in hostedInput.BoundariesToClear) boundary.ClearStoredStylesBelow();
        if (containerBoundariesToClear is not null)
            foreach (UiElement boundary in containerBoundariesToClear) boundary.ClearStoredStylesBelow();
        if (safeLocalGeometryProperties is not null && diagnostics.Count == 0 && !diagnosticsTruncated)
        {
            stagedNodeSnapshots ??= previousSnapshot!.Nodes;
            if (hostedInput?.PendingShortcut != true && (nodeSetChanged || stagedNodeSnapshots.Count != (hostedInput?.Works.Count ?? ordinaryNodes!.Count)))
            {
                if (ReferenceEquals(stagedNodeSnapshots, previousSnapshot?.Nodes))
                    stagedNodeSnapshots = new Dictionary<UiNode, NodeStyleSnapshot>(stagedNodeSnapshots, ReferenceEqualityComparer.Instance);
                var currentNodes = new HashSet<UiNode>(nodes, ReferenceEqualityComparer.Instance);
                foreach (UiNode staleNode in stagedNodeSnapshots.Keys.Where(node => !currentNodes.Contains(node)).ToArray())
                    stagedNodeSnapshots.Remove(staleNode);
            }
            _previousSuccessfulSnapshot = new StyleReuseSnapshot(root, root.OwnerThreadId, root.AttachmentVersion,
                viewportWidth, viewportHeight, authorSheetSnapshot, themeSheetSnapshot, resolutionProperties, stagedNodeSnapshots,
                safeLocalGeometryProperties, Participating: participatingPass);
        }
        passTiming?.Complete();
        if (participatingPass) root.HasParticipatingStyles = true;
        return layoutChanged;
    }

    private static void AddResolutionProperty(HashSet<IStyleProperty> properties, IStyleProperty property)
    {
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
                properties.Add(corner);
            return;
        }
        properties.Add(property);
    }

    private static HashSet<IStyleProperty> CreateResolutionPropertySet() => new(ReferenceEqualityComparer.Instance)
    {
        StyleProperties.Color,
        StyleProperties.SliderTrackColor,
        StyleProperties.SliderFocusOutlineColor,
        StyleProperties.ChoiceFaceColor,
        StyleProperties.ChoiceEdgeColor,
        StyleProperties.ChoiceFarEdgeColor,
        StyleProperties.ChoiceMarkColor,

        StyleProperties.CaptionArtworkImage,
        StyleProperties.ButtonArtworkImage,
        StyleProperties.RatingFilledImage,
        StyleProperties.RatingEmptyImage,
        StyleProperties.RatingStarSize,
        StyleProperties.RatingStarGap,

        StyleProperties.MenuCheckColor,
        StyleProperties.TextEditorFrameColor,
        StyleProperties.TextEditorFocusFrameColor,
        StyleProperties.TextEditorFrameWidth,
        StyleProperties.TextEditorCaretColor,
        StyleProperties.TextEditorCaretWidth,
        StyleProperties.TextEditorPlaceholderColor,
        StyleProperties.TextEditorSelectionColor,
        StyleProperties.TextBoxFrameColor,
        StyleProperties.TextBoxFocusFrameColor,
        StyleProperties.TextBoxFrameWidth,
        StyleProperties.TextBoxTextInset,
        StyleProperties.TextEditorFarEdgeColor,
        StyleProperties.FileChooserRowFarEdgeColor,
        StyleProperties.TextEditorSelectionBackgroundColor,

        StyleProperties.FontSize,
        StyleProperties.FontWeight,
        StyleProperties.LineHeight,
        StyleProperties.LetterSpacing,
        StyleProperties.FontFamily,
        StyleProperties.TextAlign,
        StyleProperties.OverflowWrap,
        StyleProperties.WhiteSpace,
        StyleProperties.TextOverflow,

        StyleProperties.Visibility,
        StyleProperties.Appearance,
        StyleProperties.Opacity,
        StyleProperties.ClipPath,
        StyleProperties.Transform,
        StyleProperties.FilterBlur,
        StyleProperties.BackdropFilterBlur,
        StyleProperties.BackgroundColor,
        StyleProperties.BorderTopLeftRadius,
        StyleProperties.BorderTopRightRadius,
        StyleProperties.BorderBottomRightRadius,
        StyleProperties.BorderBottomLeftRadius,
        StyleProperties.Transition,
        StyleProperties.BackgroundAnimation,
        StyleProperties.BoxShadow,
        StyleProperties.Outline,
        StyleProperties.OutlineOffset,

        LayoutProperties.Display,
        LayoutProperties.ContainerType,
        LayoutProperties.BoxSizing,
        LayoutProperties.GridTemplateColumns,
        LayoutProperties.GridColumnStart,
        LayoutProperties.GridColumnEnd,
        LayoutProperties.JustifyItems,
        LayoutProperties.JustifySelf,
        LayoutProperties.Order,
        LayoutProperties.Position,
        LayoutProperties.ZIndex,
        LayoutProperties.Top,
        LayoutProperties.Bottom,
        LayoutProperties.Left,
        LayoutProperties.Right,
        LayoutProperties.ListStyleType,
        LayoutProperties.PaddingLeft,
        LayoutProperties.PaddingRight,
        LayoutProperties.PaddingTop,
        LayoutProperties.PaddingBottom,
        LayoutProperties.TableLayout,
        LayoutProperties.BorderCollapse,
        LayoutProperties.BorderSpacing,
        LayoutProperties.VerticalAlign,
        LayoutProperties.OverflowY,
        LayoutProperties.OverflowX
    };

    private static ResolutionProperty[] FinaliseResolutionProperties(HashSet<IStyleProperty> properties)
    {
        if (properties.Contains(LayoutProperties.Gap))
        {
            properties.Add(LayoutProperties.RowGap);
            properties.Add(LayoutProperties.ColumnGap);
        }

        return GetResolutionProperties(properties);
    }

    private static ResolutionProperty[] GetResolutionProperties(
        HashSet<IStyleProperty> properties) => properties.Select(property =>
    {
        Type type = property.GetType();
        StyleEffect? fixedEffect = type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(StyleProperty<>)
            ? property.Effect : null;
        bool canOmitInitialDefault = fixedEffect.HasValue && CanOmitInitialDefault(property);
        return new ResolutionProperty(property, fixedEffect, canOmitInitialDefault);
    }).OrderBy(item => ReferenceEquals(item.Property, StyleProperties.FontSize) ? 0 : 1).ToArray();

    private static void CollectNodeProperties(UiNode node, HashSet<IStyleProperty> properties,
        ref bool hasInlineAuthoredDeclarations)
    {
        if (node is UiElement element)
        {
            foreach (IStyleProperty property in element.EffectivePropertyKeys)
                if (!element.IsCssVariableProperty(property)) AddResolutionProperty(properties, property);
            IReadOnlyList<object> inlineDeclarations = element.InlineStyle.InternalDeclarations;
            for (int index = 0; index < inlineDeclarations.Count; index++)
            {
                if (inlineDeclarations[index] is IStyleDeclaration typedDeclaration &&
                    !element.IsCssVariableProperty(typedDeclaration.PropertyUntyped))
                    AddResolutionProperty(properties, typedDeclaration.PropertyUntyped);
            }
            for (int index = 0; index < inlineDeclarations.Count; index++)
            {
                if (inlineDeclarations[index] is AuthoredCssDeclaration declaration)
                {
                    hasInlineAuthoredDeclarations = true;
                    if (declaration.Kind == AuthoredCssDeclarationKind.DeferredLonghand && declaration.TargetProperty is { } target)
                        properties.Add(target);
                    else if (declaration.Kind == AuthoredCssDeclarationKind.DeferredShorthand && declaration.ShorthandTargets is { } targets)
                        foreach (var shorthandTarget in targets) properties.Add(shorthandTarget.Property);
                }
            }
            foreach (var pair in element.LocalStyle.Entries)
                if (!element.IsCssVariableProperty(pair.Key)) AddResolutionProperty(properties, pair.Key);
        }
        else if (node is UiText text)
            foreach (IStyleProperty property in text.EffectivePropertyKeys) properties.Add(property);
    }

    private static void PushChildren(Stack<UiNode> stack, UiNode node)
    {
        for (int index = node.InternalChildren.Count - 1; index >= 0; index--)
            stack.Push(node.InternalChildren[index]);
    }

    private static bool SamePropertySequence(ResolutionProperty[] previous, ResolutionProperty[] current)
    {
        if (previous.Length != current.Length) return false;

        for (int index = 0; index < current.Length; index++)
        {
            if (!ReferenceEquals(previous[index].Property, current[index].Property))
                return false;
        }

        return true;
    }

    private static bool TryCollectParticipatingNodes(UiRoot root, StyleReuseSnapshot snapshot,
        out List<UiNode>? nodes, IReadOnlySet<UiElement>? pendingElements = null)
    {
        nodes = [];
        int visitedCount = 0;
        var stack = new Stack<(UiNode Node, bool HasPendingAncestor)>();
        stack.Push((root, false));
        while (stack.Count != 0)
        {
            (UiNode node, bool hasPendingAncestor) = stack.Pop();
            bool pendingSubtree = hasPendingAncestor || pendingElements is not null &&
                node is UiElement pendingElement && pendingElements.Contains(pendingElement);
            bool isInvalidNode = node.OwnerThreadId != root.OwnerThreadId || node.IsDisposed || node.IsDetaching;
            if (isInvalidNode || !snapshot.Nodes.TryGetValue(node, out NodeStyleSnapshot? stamp) || stamp is null)
            { nodes = null; return false; }
            if (!HasSameNodeStamp(node, stamp))
            { nodes = null; return false; }
            if (pendingElements is not null && node is UiElement pendingStyled &&
                (pendingStyled.LocalStyle.Revision != stamp.LocalStyleRevision ||
                 !InlineDeclarationsAreSupported(pendingStyled.InlineStyle)))
            { nodes = null; return false; }
            visitedCount++;
            if (pendingElements is null || pendingSubtree) nodes.Add(node);
            if (node is UiElement currentElement)
            {
                if (!currentElement.TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out IEffectiveStyle display))
                { nodes = null; return false; }
                if (!Equals(display.ValueUntyped, LayoutDisplay.None))
                    for (int index = node.InternalChildren.Count - 1; index >= 0; index--)
                        stack.Push((node.InternalChildren[index], pendingSubtree));
            }
        }
        if (visitedCount != snapshot.Nodes.Count) { nodes = null; return false; }
        return true;
    }

    private static bool CanUseHostedRegionPath(UiRoot root, UiElement region, StyleReuseSnapshot snapshot)
    {
        if (!snapshot.Participating || !ReferenceEquals(snapshot.Root, root) ||
            snapshot.RootOwnerThreadId != root.OwnerThreadId || snapshot.RootAttachment != root.AttachmentVersion ||
            root.HasOrdinaryStyleDiagnostics || region.IsDisposed || region.IsDetaching ||
            region.OwnerThreadId != root.OwnerThreadId) return false;

        bool isRegion = true;
        for (UiElement? current = region; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || current.OwnerThreadId != root.OwnerThreadId ||
                !snapshot.Nodes.TryGetValue(current, out NodeStyleSnapshot? prior) || prior is null)
                return false;
            bool samePath = isRegion
                ? prior.OwnerThreadId == current.OwnerThreadId && prior.Attachment == current.AttachmentVersion &&
                    ReferenceEquals(prior.Parent, current.Parent) && prior.ParentLinkRevision == current.ParentLinkRevision
                : HasSameNodeStamp(current, prior) && prior.LocalStyleRevision == current.LocalStyle.Revision;
            if (!samePath || !current.TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out IEffectiveStyle display) ||
                Equals(display.ValueUntyped, LayoutDisplay.None)) return false;
            if (ReferenceEquals(current, root)) return true;
            isRegion = false;
        }
        return false;
    }

    private static HashSet<IStyleProperty> GetSafeLocalGeometryProperties(IReadOnlyList<StyleSheet> authorSheets,
        IReadOnlyList<StyleSheet> themeSheets, IEnumerable<UiNode> nodes)
    {
        var safe = new HashSet<IStyleProperty>(LocalGeometryProperties, ReferenceEqualityComparer.Instance);
        foreach (StyleSheet sheet in authorSheets.Concat(themeSheets))
            foreach (object declaration in sheet.Rules.SelectMany(rule => rule.Declarations))
                if (!RemoveInheritedGeometry(declaration, safe)) return new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in nodes.OfType<UiElement>())
        {
            foreach (object declaration in element.InlineStyle.InternalDeclarations)
                if (declaration is not IStyleDeclaration typed || !RemoveInheritedGeometry(typed, safe))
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

    // Viewport rules are re-matched before their unchanged outputs can be reused.
    private static bool CanReuseSnapshot(StyleReuseSnapshot snapshot, UiRoot root,
        StyleSheet[] authorSheets, StyleSheet[] themeSheets, ResolutionProperty[] properties,
        bool eligible, bool participating) => eligible && snapshot.Participating == participating &&
        ReferenceEquals(snapshot.Root, root) &&
        snapshot.RootOwnerThreadId == root.OwnerThreadId && snapshot.RootAttachment == root.AttachmentVersion &&
        SameReferences(snapshot.AuthorSheets, authorSheets) && SameReferences(snapshot.ThemeSheets, themeSheets) &&
        SamePropertySequence(snapshot.Properties, properties);

    private static bool CanResolvePendingElements(StyleReuseSnapshot snapshot, UiRoot root,
        double? viewportWidth, double? viewportHeight, IReadOnlySet<UiElement> pendingElements,
        IReadOnlyList<ActiveRule> frameworkRules, IReadOnlyList<UiNode>? nodes = null,
        bool includesPlaceholderChange = false)
    {
        if (snapshot.ViewportWidth != viewportWidth || snapshot.ViewportHeight != viewportHeight ||
            pendingElements.Count == 0) return false;

        foreach (StyleSheet sheet in root.StyleSheets.Concat(root.ThemeStyleSheets))
        foreach (StyleRule rule in sheet.Rules)
        {
            if (!rule.Selector.CanRestrictStateChanges(pendingElements, includesPlaceholderChange)) return false;
            foreach (object declaration in rule.Declarations)
                if (!IsSupportedTypedDeclaration(declaration)) return false;
        }

        foreach (ActiveRule active in frameworkRules)
        {
            if (!active.Rule.Selector.CanRestrictStateChanges(pendingElements, includesPlaceholderChange)) return false;
            foreach (object declaration in active.Rule.Declarations)
                if (!IsSupportedTypedDeclaration(declaration)) return false;
        }

        foreach (UiElement element in pendingElements)
            if (!snapshot.Nodes.ContainsKey(element) || element.IsDisposed || element.IsDetaching ||
                element.OwnerThreadId != root.OwnerThreadId) return false;
        if (nodes is not null)
        {
            if (snapshot.Nodes.Count != nodes.Count) return false;
            foreach (UiNode node in nodes)
            {
                if (!snapshot.Nodes.TryGetValue(node, out NodeStyleSnapshot? prior) || prior is null ||
                    !HasSameNodeStamp(node, prior) ||
                    node is UiElement element && (element.LocalStyle.Revision != prior.LocalStyleRevision ||
                        !InlineDeclarationsAreSupported(element.InlineStyle)))
                    return false;
            }
        }
        return pendingElements.Count != 0;
    }

    private static bool ArePendingWorksCurrent(UiRoot root, StyleReuseSnapshot snapshot,
        IReadOnlyList<HostedNodeWork> works)
    {
        if (snapshot.RootAttachment != root.AttachmentVersion ||
            !root.HasStyleSheetReferences(snapshot.AuthorSheets, snapshot.ThemeSheets))
            return false;

        foreach (HostedNodeWork work in works)
        {
            UiNode node = work.Node;
            if (node.OwnerThreadId != root.OwnerThreadId || node.IsDisposed || node.IsDetaching ||
                !snapshot.Nodes.TryGetValue(node, out NodeStyleSnapshot? prior) || prior is null ||
                !HasSameNodeStamp(node, prior) ||
                node is UiElement element && (element.LocalStyle.Revision != prior.LocalStyleRevision ||
                    work.StagedDisplay is not { } display ||
                    !element.TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out IEffectiveStyle currentDisplay) ||
                    !Equals(display.ValueUntyped, currentDisplay.ValueUntyped)))
                return false;
        }
        return true;
    }

    private static bool IsSupportedTypedDeclaration(object declaration)
    {
        // Only margins accept auto. The snapshot tracks it separately from the resolved zero pixels.
        if (declaration is SpacingDeclaration { Value.Kind: LayoutLengthKind.Auto }) return true;

        Type type = declaration.GetType();
        return type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(StyleDeclaration<>);
    }

    private static bool InlineDeclarationsAreSupported(InlineStyle inlineStyle)
    {
        IReadOnlyList<object> declarations = inlineStyle.InternalDeclarations;
        for (int index = 0; index < declarations.Count; index++)
            if (!IsSupportedTypedDeclaration(declarations[index])) return false;
        return true;
    }

    internal static bool HasViewportConditions(IEnumerable<StyleSheet> authorSheets, IEnumerable<StyleSheet> themeSheets)
    {
        return authorSheets.Concat(themeSheets).Any(sheet => sheet.Rules.Any(rule =>
            rule.MinWidth.HasValue || rule.ViewportRanges is not null || rule.ContainerWidth is not null));
    }

    internal static bool HasViewportConditions(UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (HasViewportConditions(root.StyleSheets, root.ThemeStyleSheets)) return true;
        return HasComponentViewportConditions(root);
    }

    internal static bool ViewportStylesUnchanged(UiRoot root, LogicalBounds previousViewport,
        LogicalBounds currentViewport)
    {
        if (HasComponentViewportConditions(root)) return false;

        return AuthorThemeViewportRulesEquivalent(root.StyleSheets, root.ThemeStyleSheets,
            previousViewport.Width, previousViewport.Height, currentViewport.Width, currentViewport.Height);
    }

    private static bool AuthorThemeViewportRulesEquivalent(IEnumerable<StyleSheet> authorSheets,
        IEnumerable<StyleSheet> themeSheets, double? oldWidth, double? oldHeight,
        double? newWidth, double? newHeight)
    {
        foreach (StyleSheet sheet in authorSheets.Concat(themeSheets))
        foreach (StyleRule rule in sheet.Rules)
        {
            // A container can change width even when a preview fixes the style viewport.
            if (rule.ContainerWidth is not null) return false;
            if (rule.MinWidth is null && rule.ViewportRanges is null) continue;

            if (RuleMatches(rule.MinWidth, rule.ViewportRanges, oldWidth, oldHeight) !=
                RuleMatches(rule.MinWidth, rule.ViewportRanges, newWidth, newHeight)) return false;
        }

        return true;
    }

    private static bool HasComponentViewportConditions(UiRoot root)
    {
        if (root.OwnerThreadId.HasValue && !root.MayHaveComponentStyleSheets) return false;
        var checkedSheets = new HashSet<StyleSheet>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in Walk(root).OfType<UiElement>())
        foreach (StyleSheet sheet in element.ComponentStyleSheets)
        {
            if (!checkedSheets.Add(sheet)) continue;
            if (sheet.Rules.Any(rule => rule.MinWidth.HasValue || rule.ViewportRanges is not null ||
                rule.ContainerWidth is not null)) return true;
        }

        return false;
    }

    private static bool HasContainerWidthConditions(IEnumerable<StyleSheet> authorSheets,
        IEnumerable<StyleSheet> themeSheets) => authorSheets.Concat(themeSheets)
        .Any(sheet => sheet.Rules.Any(rule => rule.ContainerWidth is not null));


    private static bool ViewportDimensionsCompatible(IEnumerable<StyleSheet> authorSheets, IEnumerable<StyleSheet> themeSheets,
        double? oldWidth, double? oldHeight, double? newWidth, double? newHeight) =>
        oldWidth == newWidth && oldHeight == newHeight || !HasViewportConditions(authorSheets, themeSheets);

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
        Dictionary<IStyleProperty, PropertyStyleSnapshot> properties, int typedWinnerCount) =>
        new(node.OwnerThreadId, node.AttachmentVersion, node.Parent, node.ParentLinkRevision,
            node.ChildStructureRevision, node is UiElement element ? element.LocalStyle.Revision : 0, properties,
            typedWinnerCount);

    private static bool CanReusePendingAncestor(UiElement element, CascadeWinners winners,
        StyleReuseSnapshot snapshot)
    {
        if (element.InternalChildren.Count == 0 ||
            !element.InternalChildren.Any(static child => child is UiElement) ||
            element.CssVariableProperties.Count != 0 ||
            !snapshot.Nodes.TryGetValue(element, out NodeStyleSnapshot? priorElement) || priorElement is null)
            return false;

        foreach (ResolutionProperty resolutionProperty in snapshot.Properties)
        {
            IStyleProperty property = resolutionProperty.Property;
            bool hasCandidate = winners.Typed.TryGetValue(property, out Candidate candidate);
            if (!TryReuseEffective(element, resolutionProperty, candidate, hasCandidate, priorElement, out _))
                return false;
        }

        return true;
    }

    private static bool TryReuseEffective(UiNode node, ResolutionProperty resolutionProperty, Candidate candidate,
        bool hasCandidate, NodeStyleSnapshot previousNode, out IEffectiveStyle result)
    {
        result = default!;
        IStyleProperty property = resolutionProperty.Property;
        if (hasCandidate && (!IsReuseValue(candidate.Value) || candidate.Authored is not null)) return false;

        bool hasPrior = previousNode.Properties.TryGetValue(property, out PropertyStyleSnapshot? prior);
        if (!hasPrior || prior is null)
        {
            if (!TryGetCurrentEffective(node, property, out IEffectiveStyle initialOutput) ||
                !IsOmittableInitialDefault(resolutionProperty.CanOmitInitialDefault, hasCandidate, initialOutput)) return false;

            if (node is UiElement initialMarginElement && LayoutProperties.IsMarginProperty(property) &&
                initialMarginElement.IsMarginAuto((StyleProperty<double>)property)) return false;

            result = initialOutput;
            return true;
        }

        if (prior.HasCandidate != hasCandidate || hasCandidate && !SameCandidate(prior.Candidate, candidate)) return false;
        if (node is UiElement marginElement && LayoutProperties.IsMarginProperty(property) &&
            marginElement.IsMarginAuto((StyleProperty<double>)property) != prior.IsAutoMargin) return false;
        if (node is UiElement fontElement && candidate.Value is LayoutLength length && length.Kind is LayoutLengthKind.Em or LayoutLengthKind.Rem)
        {
            if (length.Kind == LayoutLengthKind.Em && prior.ElementFontSize != GetElementFontSize(fontElement) ||
                length.Kind == LayoutLengthKind.Rem && prior.RootFontSize != GetRootFontSize(fontElement)) return false;
        }
        if (!TryGetCurrentEffective(node, property, out IEffectiveStyle current) || !ReferenceEquals(current, prior.Output)) return false;
        UiElement? requiredParent = GetRequiredParent(node, property, hasCandidate, candidate);
        if (!ReferenceEquals(requiredParent, prior.ParentInput)) return false;
        if (requiredParent is not null)
        {
            if (!requiredParent.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle currentParent) || prior.ParentOutput is null ||
                !Equals(currentParent.ValueUntyped, prior.ParentOutput.ValueUntyped) || currentParent.Source != prior.ParentOutput.Source)
                return false;
            if (requiredParent is UiElement parentElement && property is StyleProperty<double> marginProperty &&
                LayoutProperties.IsMarginProperty(property) && parentElement.IsMarginAuto(marginProperty) != prior.ParentMarginIsAuto)
                return false;
        }
        result = prior.Output;
        return true;
    }

    private static bool TryGetCurrentEffective(UiNode node, IStyleProperty property, out IEffectiveStyle effective)
    {
        switch (node)
        {
            case UiElement element when element.TryGetUnanimatedStyleBoxed(property, out effective):
            case UiText text when text.TryGetEffectiveStyleBoxed(property, out effective):
                return true;
            default:
                effective = default!;
                return false;
        }
    }

    // A colour reset can suppress theme artwork even when the stored source is Initial.
    private static bool CanOmitInitialDefault(IStyleProperty property) =>
        !property.Inherited && !IsAuthoredColourProperty(property) && IsReuseValue(property.InitialBoxed);

    private static bool IsOmittableInitialDefault(bool canOmitInitialDefault, bool hasCandidate,
        IEffectiveStyle effective) =>
        canOmitInitialDefault && !hasCandidate && effective.Source.Origin == StyleOrigin.Initial;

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
        return type == typeof(RgbColor) || type == typeof(RgbaColor) || type == typeof(TransformList) ||
            type == typeof(ClipShape) || type == typeof(LayoutLength) || type == typeof(LayoutInset) || type == typeof(GridPlacement) ||
            type == typeof(TableBorderSpacing) || type == typeof(TransitionList) ||
            type == typeof(FontWeight) || type == typeof(LineHeight) ||
            type == typeof(BoxShadowList) || type == typeof(OutlineStyle) ||
            type == typeof(CssGradient) || type == typeof(GridTrackList) ||
            type == typeof(BackgroundColorKeyframeAnimation);
    }

    private static bool IsSafeReuseValue(object? value) => value is null || value is string ||
        value.GetType().IsPrimitive || value.GetType().IsEnum ||
        value.GetType().Assembly == typeof(StyleResolver).Assembly || value.GetType().Assembly == typeof(RgbColor).Assembly;

    private static bool HasCurrentPropertySet(UiElement row,
        ResolutionProperty[] properties)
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
                    UiElement element => element.TryGetUnanimatedStyleBoxed(item.Property, out _),
                    UiText text => text.TryGetEffectiveStyleBoxed(item.Property, out _),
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

    private static bool CanResolveRegion(UiRoot root, IEnumerable<UiNode> nodes, UiElement region,
        HashSet<IStyleProperty> properties, ResolutionProperty[] resolutionProperties,
        List<ActiveRule> authorRules, List<ActiveRule> themeRules, List<ActiveRule> frameworkRules,
        bool hasInlineAuthoredDeclarations, bool participating = false)
    {
        UiElement? parent = region.Parent;
        if (root.HasOrdinaryStyleDiagnostics ||
            root.OwnerThreadId is not int ownerThreadId || region.OwnerThreadId != ownerThreadId ||
            !participating && root.HasDetachingNodeInSubtree() || region.IsDisposed || region.IsDetaching || parent is null ||
            !nodes.Contains(region, ReferenceEqualityComparer.Instance) ||
            hasInlineAuthoredDeclarations || resolutionProperties.Any(item => item.FixedEffect is null))
            return false;
        foreach (IStyleProperty property in properties)
            if (!parent.TryGetUnanimatedStyleBoxed(property, out _)) return false;
        foreach (ActiveRule active in authorRules.Concat(themeRules).Concat(frameworkRules))
            if (active.Rule.Declarations.Any(declaration => declaration is AuthoredCssDeclaration)) return false;

        return true;
    }

    /// <summary>Reads an available resolved value currently stored on an element.</summary>
    /// <typeparam name="T">The property's value type.</typeparam>
    /// <param name="element">The styled element.</param>
    /// <param name="property">The registered property.</param>
    /// <returns>The current effective value, including the property's initial value when no override applies.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> or <paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The property is not available on the resolved element, the corner radii differ for a scalar radius read, styles have not been computed, or access is from a non-owner thread.</exception>
    public T GetEffective<T>(UiElement element, StyleProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(element); ArgumentNullException.ThrowIfNull(property);
        if (!element.TryGetEffectiveStyle(property, out var effective))
        {
            if (ReferenceEquals(property, StyleProperties.BorderRadius) && HasResolvedBorderRadius(element))
                throw new InvalidOperationException("The four effective corner radii differ; read the individual corner properties instead.");
            throw new InvalidOperationException("Effective styles are available after the root's first completed style update.");
        }
        return effective.Value;
    }

    /// <summary>Reads an available resolved value currently stored on a text node.</summary>
    /// <typeparam name="T">The property's value type.</typeparam>
    /// <param name="text">The styled text node.</param>
    /// <param name="property">The registered property.</param>
    /// <returns>The current effective value, including the property's initial value when no override applies.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The property is not available on the resolved text node, styles have not been computed, or access is from a non-owner thread.</exception>
    public T GetEffective<T>(UiText text, StyleProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(text); ArgumentNullException.ThrowIfNull(property);
        if (!text.TryGetEffectiveStyle(property, out var effective))
            throw new InvalidOperationException("Effective styles are available after the root's first completed style update.");
        return effective.Value;
    }

    internal IEffectiveStyle ResolveHiddenStyle(UiRoot root, UiNode target, IStyleProperty property,
        LogicalBounds? viewport)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(property);
        root.VerifyOwnerThread();

        var chain = new List<UiNode>();
        for (UiNode? current = target; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || current.OwnerThreadId != root.OwnerThreadId)
                throw new InvalidOperationException("The requested node is not current on this root's owner thread.");
            chain.Add(current);
            if (ReferenceEquals(current, root)) break;
        }
        if (chain.Count == 0 || !ReferenceEquals(chain[^1], root))
            throw new InvalidOperationException("The requested node is not attached to this root.");
        chain.Reverse();

        double? width = viewport?.Width;
        double? height = viewport?.Height;
        IReadOnlyList<StyleSheet> authorSheets = root.StyleSheets;
        IReadOnlyList<StyleSheet> themeSheets = root.ThemeStyleSheets;
        VerifyViewportDimensions(authorSheets.Concat(themeSheets), width, height);
        var properties = new HashSet<IStyleProperty>(ReferenceEqualityComparer.Instance) { property };
        bool resolveElementFont = LayoutProperties.IsSpacingProperty(property) ||
            target is UiElement targetElement && targetElement.IsCssVariableProperty(property) && property is StyleProperty<double>;
        if (resolveElementFont) properties.Add(StyleProperties.FontSize);
        var frameworkRules = CollectRules([FrameworkStyleDefaults.ControlDefaults], properties, width, height);
        var authorRules = CollectRules(authorSheets, properties, width, height);
        var themeRules = CollectRules(themeSheets, properties, width, height);
        var componentRules = CollectComponentRules(chain, properties, width, height);
        double? CompletedContainerWidth(UiElement container)
        {
            if (container.StoredDisplay == LayoutDisplay.None || !root.TryGetLayoutBounds(container, out LayoutBox box))
                return null;
            return box.ContentBox.Width;
        }
        var budgets = new ResolutionBudget();
        var diagnostics = new List<StyleResolutionDiagnostic>();
        bool diagnosticsTruncated = false;
        var customByElement = new Dictionary<UiElement, Dictionary<string, ComputedCustomValue>>(ReferenceEqualityComparer.Instance);
        var resolvedByElement = new Dictionary<UiElement, IEffectiveStyle>(ReferenceEqualityComparer.Instance);
        var fontByElement = new Dictionary<UiElement, double>(ReferenceEqualityComparer.Instance);
        var rootFontByElement = new Dictionary<UiElement, double>(ReferenceEqualityComparer.Instance);
        IEffectiveStyle? ParentStyle(UiElement parent, IStyleProperty requestedProperty)
        {
            if (!ReferenceEquals(requestedProperty, property)) return null;
            return resolvedByElement.TryGetValue(parent, out IEffectiveStyle? resolved) ? resolved : null;
        }
        IEffectiveStyle? FontParentStyle(UiElement parent, IStyleProperty requestedProperty) =>
            ReferenceEquals(requestedProperty, StyleProperties.FontSize) && fontByElement.TryGetValue(parent, out double size)
                ? new EffectiveStyle<double>(size, new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent))
                : null;

        foreach (UiNode node in chain)
        {
            if (node is not UiElement element) continue;
            CascadeWinners winners = BuildWinners(element, frameworkRules, themeRules, authorRules,
                containerWidthLookup: CompletedContainerWidth, componentRules: componentRules);
            Dictionary<string, ComputedCustomValue>? inherited = element.Parent is UiElement parent &&
                customByElement.TryGetValue(parent, out var parentValues) ? parentValues : null;
            Dictionary<string, ComputedCustomValue> custom = ComputeCustomProperties(winners, inherited, budgets);
            customByElement.Add(element, custom);
            var shorthandResults = new Dictionary<AuthoredCssDeclaration, ShorthandResolution>(ReferenceEqualityComparer.Instance);
            double? currentFontSize = null;
            double? rootFontSize = null;
            if (resolveElementFont)
            {
                var fontShorthandResults = new Dictionary<AuthoredCssDeclaration, ShorthandResolution>(ReferenceEqualityComparer.Instance);
                IEffectiveStyle font = ResolveWithDeferred(element, StyleProperties.FontSize, true,
                    winners, custom, budgets, ref fontShorthandResults, diagnostics, ref diagnosticsTruncated, FontParentStyle);
                currentFontSize = (double)font.ValueUntyped!;
                fontByElement.Add(element, currentFontSize.Value);
                rootFontSize = element.Parent is UiElement parentFont && rootFontByElement.TryGetValue(parentFont, out double inheritedRootFont)
                    ? inheritedRootFont : currentFontSize;
                rootFontByElement.Add(element, rootFontSize.Value);
            }
            IEffectiveStyle resolved = element.IsCssVariableProperty(property)
                ? ResolveCssVariable(element, property, winners, custom, diagnostics,
                    ref diagnosticsTruncated, currentFontSize, rootFontSize, ParentStyle, updateAutoMargin: false)
                : ResolveWithDeferred(element, property,
                    property.GetType().IsConstructedGenericType && property.GetType().GetGenericTypeDefinition() == typeof(StyleProperty<>),
                    winners, custom, budgets, ref shorthandResults, diagnostics, ref diagnosticsTruncated, ParentStyle,
                    currentFontSize, rootFontSize, updateAutoMargin: false);
            resolvedByElement.Add(element, resolved);
        }

        IEffectiveStyle result = target is UiText text
            ? ResolveText(text, property, ParentStyle)
            : resolvedByElement[target as UiElement ?? throw new InvalidOperationException("The requested node cannot provide effective style values.")];
        root.PublishHiddenStyleDiagnostics(diagnostics, diagnosticsTruncated);
        return result;
    }

    private static IEffectiveStyle ResolveText(UiText text, IStyleProperty property,
        Func<UiElement, IStyleProperty, IEffectiveStyle?>? parentStyle = null)
    {
        if (property.Inherited && text.Parent is UiElement parent)
        {
            IEffectiveStyle? inherited = parentStyle?.Invoke(parent, property);
            if (inherited is null && parentStyle is null && parent.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle stored))
                inherited = stored;
            if (inherited is { } effective)
                return property.MakeEffective(effective.ValueUntyped, new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent));
        }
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
                    if (declaration is IStyleDeclaration typed) AddResolutionProperty(properties, typed.PropertyUntyped);
                    else if (declaration is AuthoredCssDeclaration { Kind: AuthoredCssDeclarationKind.DeferredLonghand } authored &&
                        authored.TargetProperty is { } property) properties.Add(property);
                    else if (declaration is AuthoredCssDeclaration { Kind: AuthoredCssDeclarationKind.DeferredShorthand, ShorthandTargets: { } targets })
                        foreach (var target in targets) properties.Add(target.Property);
            }
        return activeRules;
    }

    private static Dictionary<StyleSheet, List<ActiveRule>> CollectComponentRules(IEnumerable<UiNode> nodes,
        HashSet<IStyleProperty> properties, double? viewportWidth, double? viewportHeight)
    {
        var rulesBySheet = new Dictionary<StyleSheet, List<ActiveRule>>(ReferenceEqualityComparer.Instance);
        foreach (UiNode node in nodes)
        {
            if (node is not UiElement element || element.ComponentStyleSheets.Count == 0) continue;
            foreach (StyleSheet sheet in element.ComponentStyleSheets)
                if (!rulesBySheet.ContainsKey(sheet))
                    rulesBySheet.Add(sheet, CollectRules([sheet], properties, viewportWidth, viewportHeight));
        }
        return rulesBySheet;
    }

    private static CascadeWinners BuildWinners(UiElement element, List<ActiveRule> frameworkRules,
        List<ActiveRule> themeRules, List<ActiveRule> authorRules, HashSet<IStyleProperty>? discovery = null,
        Func<UiElement, double?>? containerWidthLookup = null,
        Dictionary<StyleSheet, List<ActiveRule>>? componentRules = null,
        int previousTypedWinnerCount = 0)
    {
        var winners = new CascadeWinners(Math.Max(element.LocalStyle.ValueCount, previousTypedWinnerCount));
        bool ownerAnsweredState = AddFrameworkOwnerContributions(element, discovery, winners.Typed);
        AddFrameworkDefaults(element, winners.Typed, includeElementStateDefaults: !ownerAnsweredState);
        AddRuleCandidates(element, winners, frameworkRules, StyleOrigin.Framework, containerWidthLookup);
        if (element is Control && !winners.Typed.ContainsKey(LayoutProperties.Display) &&
            !winners.ContainsDeferred(LayoutProperties.Display))
            winners.Typed.TryAdd(LayoutProperties.Display,
                MakeFrameworkCandidate(FrameworkStyleDefaults.BlockDisplay));
        AddRuleCandidates(element, winners, themeRules, StyleOrigin.Theme, containerWidthLookup);
        int appRuleOrderOffset = componentRules is not { Count: > 0 } ? 0 :
            AddComponentRuleCandidates(element, winners, componentRules, containerWidthLookup);
        AddRuleCandidates(element, winners, authorRules, StyleOrigin.Author, containerWidthLookup,
            ruleOrderOffset: appRuleOrderOffset);
        IReadOnlyList<object> inlineDeclarations = element.InlineStyle.InternalDeclarations;
        for (var inlineDeclarationIndex = 0; inlineDeclarationIndex < inlineDeclarations.Count; inlineDeclarationIndex++)
        {
            object declaration = inlineDeclarations[inlineDeclarationIndex];
            bool important = declaration switch { IStyleDeclaration typed => typed.Important, AuthoredCssDeclaration authored => authored.Important, _ => false };
            AddCandidate(winners, declaration, StyleOrigin.Inline, null,
                important ? InlineImportantRank : 4, default, int.MaxValue, inlineDeclarationIndex, element.InlineStyle);
        }
        foreach (var local in element.LocalStyle.Entries)
            AddPropertyCandidate(winners.Typed, local.Key, MakeLocalCandidate(local.Value, local.Order));
        if (element.HasBindingVisibilityHide)
            AddPropertyCandidate(winners.Typed, LayoutProperties.Display, new Candidate(LayoutDisplay.None, StyleKeyword.Value,
                new StyleSource(StyleOrigin.Local), 8, default, int.MaxValue, int.MaxValue));
        return winners;
    }

    private static bool AddFrameworkOwnerContributions(UiElement element, HashSet<IStyleProperty>? properties,
        Dictionary<IStyleProperty, Candidate>? winners)
    {
        var contribution = new FrameworkStyleContribution(properties, winners);
        element.AddInstalledFrameworkStyleContribution(contribution);
        bool stateAnswered = false;
        for (UiElement? owner = element; owner is not null; owner = owner.Parent)
        {
            bool ownerAnswered = owner.AddFrameworkStyleContribution(element, contribution);
            if (ownerAnswered) stateAnswered = true;
        }
        return stateAnswered;
    }

    private static bool IsBackgroundColorImportant(CascadeWinners winners)
    {
        bool hasTyped = winners.Typed.TryGetValue(StyleProperties.BackgroundColor, out Candidate typed);
        if (winners.TryGetDeferred(StyleProperties.BackgroundColor, out Candidate deferred) && deferred.Authored is not null &&
            (!hasTyped || Compare(deferred, typed) > 0))
            return deferred.Rank is AuthorImportantRank or InlineImportantRank;
        return hasTyped && (typed.Rank is AuthorImportantRank or InlineImportantRank);
    }

    private static void AddRuleCandidates(UiElement element, CascadeWinners winners, List<ActiveRule> activeRules,
        StyleOrigin origin, Func<UiElement, double?>? containerWidthLookup = null,
        UiElement? scopeRoot = null, int ruleOrderOffset = 0)
    {
        bool isAuthor = origin == StyleOrigin.Author;
        foreach (ActiveRule activeRule in activeRules)
        {
            StyleRule rule = activeRule.Rule;
            int ruleOrder = activeRule.Order;
            if (!rule.Selector.TryMatch(element, scopeRoot, out var specificity)) continue;
            if (rule.ContainerWidth is { } condition && !MatchesContainerWidth(element, condition, containerWidthLookup))
                continue;
            for (int declarationIndex = 0; declarationIndex < rule.Declarations.Count; declarationIndex++)
            {
                object declaration = rule.Declarations[declarationIndex];
                bool important = isAuthor && (declaration switch { IStyleDeclaration typed => typed.Important, AuthoredCssDeclaration authored => authored.Important, _ => false });
                AddCandidate(winners, declaration, origin, rule.SelectorText,
                    origin switch
                    {
                        StyleOrigin.Framework => 0,
                        StyleOrigin.Theme => 1,
                        _ => important ? AuthorImportantRank : scopeRoot is null ? 3 : 2
                    }, specificity, ruleOrderOffset + ruleOrder, declarationIndex);
            }
        }
    }

    private static int AddComponentRuleCandidates(UiElement element, CascadeWinners winners,
        Dictionary<StyleSheet, List<ActiveRule>> componentRules, Func<UiElement, double?>? containerWidthLookup)
    {
        int orderOffset = 0;
        for (UiElement? scopeRoot = element; scopeRoot is not null; scopeRoot = scopeRoot.Parent)
        {
            foreach (StyleSheet sheet in scopeRoot.ComponentStyleSheets)
            {
                if (!componentRules.TryGetValue(sheet, out List<ActiveRule>? rules)) continue;
                AddRuleCandidates(element, winners, rules, StyleOrigin.Author, containerWidthLookup,
                    scopeRoot, ruleOrderOffset: orderOffset);
                orderOffset += rules.Count == 0 ? 0 : rules[^1].Order + 1;
            }
        }
        return orderOffset;
    }

    private static bool MatchesContainerWidth(UiElement element, ContainerWidthCondition condition,
        Func<UiElement, double?>? containerWidthLookup)
    {
        for (UiElement? ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.TryGetUnanimatedStyleBoxed(LayoutProperties.ContainerType, out IEffectiveStyle type) ||
                !Equals(type.ValueUntyped, LayoutContainerType.InlineSize))
                continue;

            double? width = containerWidthLookup?.Invoke(ancestor);
            return width is double value && condition.Matches(value);
        }

        return false;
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
            winners.AddCustom(authored.Key, candidate);
        }
        else if (authored.TargetProperty is { } property)
            AddPropertyCandidate(winners.GetOrCreateDeferred(), property, candidate);
        else if (authored.Kind == AuthoredCssDeclarationKind.DeferredShorthand && authored.ShorthandTargets is { } targets)
            for (int projectionOrder = 0; projectionOrder < targets.Count; projectionOrder++)
            {
                var target = targets[projectionOrder];
                if (inlineOwner is not null && !inlineOwner.IsAuthoredTargetActive(authored, target.Property)) continue;
                var projection = candidate with { ProjectionKey = target.Key, ProjectionOrder = projectionOrder };
                Dictionary<IStyleProperty, Candidate> deferred = winners.GetOrCreateDeferred();
                if (!deferred.TryGetValue(target.Property, out var previousProjection) ||
                    Compare(projection, previousProjection) > 0)
                    deferred[target.Property] = projection;
            }
    }

    private static IEffectiveStyle ResolveWithDeferred(UiElement element, IStyleProperty property, bool hasFixedMetadata,
        CascadeWinners winners, Dictionary<string, ComputedCustomValue> customValues,
        ResolutionBudget budget, ref Dictionary<AuthoredCssDeclaration, ShorthandResolution>? shorthandResults,
        List<StyleResolutionDiagnostic> diagnostics, ref bool diagnosticsTruncated,
        Func<UiElement, IStyleProperty, IEffectiveStyle?>? parentStyle = null,
        double? elementFontSize = null, double? rootFontSize = null, bool updateAutoMargin = true)
    {
        if (!winners.TryGetDeferred(property, out var deferred) || deferred.Authored is not { } authored)
            return Resolve(element, property, winners.Typed, hasFixedMetadata, parentStyle, elementFontSize, rootFontSize, updateAutoMargin);

        bool hasTyped = winners.Typed.TryGetValue(property, out var typed);
        if (hasTyped && Compare(typed, deferred) >= 0)
            return Resolve(element, property, winners.Typed, hasFixedMetadata, parentStyle, elementFontSize, rootFontSize, updateAutoMargin);

        if (ReferenceEquals(property, StyleProperties.Transition))
        {
            // Transition metadata deliberately does not participate in custom-property substitution.
            try
            {
                if (authored.Tokens?.Tokens.Any(CssAuthoredTokens.IsVarFunction) == true)
                    throw new FormatException("The transition property does not accept var().");
                CompiledValue parsed = CssSelectedValueParser.Parse(authored.Key, authored.Value);
                object? decoded = authored.DecodeDeferred(parsed);
                if (IsValidStyleValue(property, decoded))
                    return MakeEffective(element, property, decoded!, deferred.Source, elementFontSize, rootFontSize, updateAutoMargin);
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException or InvalidDataException)
            { AddDiagnostic(element, authored, error.Message, diagnostics, ref diagnosticsTruncated); }
            return ResolveUnset(element, property, deferred.Source, parentStyle, updateAutoMargin);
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
                    ? MakeEffective(element, property, selected.Value!, deferred.Source, elementFontSize, rootFontSize, updateAutoMargin)
                    : ApplyReset(element, property, selected.Keyword, deferred.Source, parentStyle, updateAutoMargin);
            return ResolveUnset(element, property, deferred.Source, parentStyle, updateAutoMargin);
        }

        string? reason = null;
        if (authored.Tokens is { } tokens && TrySubstitute(tokens, customValues, new SubstitutionContext(), budget,
            out string substituted, out _, out reason))
        {
            try
            {
                var classification = CssSelectedValueParser.ClassifyCssWideKeyword(substituted);
                if (CssSelectedValueParser.TryGetStyleKeyword(classification, out StyleKeyword keyword))
                    return ApplyReset(element, property, keyword, deferred.Source, parentStyle, updateAutoMargin);
                if (classification is CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert or CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer)
                {
                    reason = $"The substituted CSS-wide keyword '{GetUnsupportedCssWideKeyword(classification)}' is unsupported.";
                }
                else
                {
                    CompiledValue parsed = CssSelectedValueParser.Parse(authored.Key, substituted);
                    object? decoded = authored.DecodeDeferred(parsed);
                    if (IsValidStyleValue(property, decoded))
                        return MakeEffective(element, property, decoded!, deferred.Source, elementFontSize, rootFontSize, updateAutoMargin);
                    reason = "Variable substitution produced a value that is invalid for this property.";
                }
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException or
                InvalidDataException or CssSelectedValueParser.CssMathLimitException)
            { reason = error.Message; }
        }
        reason ??= "Variable substitution produced a value that is invalid for this property.";
        AddDiagnostic(element, authored, reason, diagnostics, ref diagnosticsTruncated);
        return ResolveUnset(element, property, deferred.Source, parentStyle, updateAutoMargin);
    }

    private static IEffectiveStyle ResolveCssVariable(UiElement element, IStyleProperty property,
        CascadeWinners winners, Dictionary<string, ComputedCustomValue> customValues,
        List<StyleResolutionDiagnostic> diagnostics, ref bool diagnosticsTruncated,
        double? elementFontSize = null, double? rootFontSize = null,
        Func<UiElement, IStyleProperty, IEffectiveStyle?>? parentStyle = null, bool updateAutoMargin = true)
    {
        if (winners.Typed.ContainsKey(property))
            return Resolve(element, property, winners.Typed, hasFixedMetadata: true,
                parentStyle: parentStyle, elementFontSize: elementFontSize, rootFontSize: rootFontSize,
                updateAutoMargin: updateAutoMargin);

        string propertyName = UiElement.GetCssVariableName(property);
        if (!customValues.TryGetValue(propertyName, out ComputedCustomValue? customValue) || customValue is null)
            return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));
        if (!customValue.IsValid)
            return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));

        try
        {
            object value = property switch
            {
                StyleProperty<RgbColor> => ParseRgbColour(customValue.Text),
                StyleProperty<double> length => ResolveCustomLength(length, customValue.Text,
                    elementFontSize ?? GetElementFontSize(element), rootFontSize ?? GetRootFontSize(element)),
                _ => throw new InvalidOperationException("Only RGB colour and numeric length properties can consume CSS variables.")
            };
            if (!property.IsValidBoxed(value))
                throw new FormatException("The custom property value is outside the consuming style property's supported range.");
            return property.MakeEffective(value, customValue.Source);
        }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException or
            InvalidDataException or CssSelectedValueParser.CssMathLimitException)
        {
            if (customValue.Authored is { } declaration)
                AddDiagnostic(element, declaration, error.Message, diagnostics, ref diagnosticsTruncated);
            return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));
        }

        static double ResolveCustomLength(StyleProperty<double> property, string text, double fontSize, double rootFontSize)
        {
            CompiledValue parsed = CssSelectedValueParser.ParseNonNegativeLength(property.Name, text);
            double pixels = parsed.Value switch
            {
                double numeric => numeric,
                LayoutLength length when IsSupportedCssVariableLength(length) => ResolveSpacingPixels(length, fontSize, rootFontSize),
                _ => throw new FormatException("CSS variable lengths support non-negative px, em, rem and their supported math forms.")
            };
            if (!double.IsFinite(pixels) || pixels < 0)
                throw new FormatException("The resolved CSS variable length must be finite and non-negative.");
            return pixels;
        }

        static RgbColor ParseRgbColour(string text) => CssSelectedValueParser.ParseOpaqueColour(text);

        static bool IsSupportedCssVariableLength(LayoutLength length) => !length.HasPercentageTerm &&
            length.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem or LayoutLengthKind.Calculated;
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
                if (!IsValidStyleValue(authored.TargetProperty!, decoded))
                    throw new FormatException("Variable substitution produced a value that is invalid for this property.");
                values[authored.Key] = (StyleKeyword.Value, decoded);
                return new(true, values, null);
            }
            foreach (var expanded in CssSelectedValueParser.ExpandShorthand(authored.Key, substituted, StyleKeyword.Value))
            {
                var target = targets.First(binding => binding.Key == expanded.Key);
                CompiledValue parsed = CssSelectedValueParser.Parse(expanded.Key, expanded.Value);
                object? decoded = target.Decode(parsed);
                if (!IsValidStyleValue(target.Property, decoded)) throw new FormatException($"Variable substitution produced a value invalid for '{expanded.Key}'.");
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

    private static void AppendDiagnostics(List<StyleResolutionDiagnostic> destination,
        IReadOnlyList<StyleResolutionDiagnostic> source, ref bool truncated, bool sourceTruncated)
    {
        int remaining = Math.Max(0, 256 - destination.Count);
        int count = Math.Min(remaining, source.Count);
        for (int index = 0; index < count; index++) destination.Add(source[index]);
        truncated |= sourceTruncated || source.Count > count;
    }

    private static IEffectiveStyle ResolveUnset(UiElement element, IStyleProperty property, StyleSource source,
        Func<UiElement, IStyleProperty, IEffectiveStyle?>? parentStyle = null, bool updateAutoMargin = true)
        => ApplyReset(element, property, StyleKeyword.Unset, source, parentStyle, updateAutoMargin);

    private static bool IsValidStyleValue(IStyleProperty property, object? value) =>
        property is StyleProperty<double> spacing && value is LayoutLength length
            ? LayoutProperties.IsValidSpacingValue(spacing, length)
            : property.IsValidBoxed(value);

    private static IEffectiveStyle MakeEffective(UiElement element, IStyleProperty property, object value,
        StyleSource source, double? elementFontSize = null, double? rootFontSize = null, bool updateAutoMargin = true)
    {
        if (property is not StyleProperty<double> spacing || !LayoutProperties.IsSpacingProperty(property) || value is not LayoutLength length)
        {
            if (updateAutoMargin && property is StyleProperty<double> margin && LayoutProperties.IsMarginProperty(property))
                element.SetMarginAuto(margin, false);
            return property.MakeEffective(value, source);
        }

        bool isAuto = length.Kind == LayoutLengthKind.Auto;
        if (updateAutoMargin && LayoutProperties.IsMarginProperty(property))
            element.SetMarginAuto(spacing, isAuto);
        double fontSize = elementFontSize ?? GetElementFontSize(element);
        double resolvedRootFontSize = rootFontSize ?? GetRootFontSize(element);
        double pixels = ResolveSpacingPixels(length, fontSize, resolvedRootFontSize);
        if (!double.IsFinite(pixels) || !LayoutProperties.IsMarginProperty(property) && pixels < 0)
            return property.MakeEffective(property.InitialBoxed, new StyleSource(StyleOrigin.Initial));
        return property.MakeEffective(pixels, source);
    }

    private static double ResolveSpacingPixels(LayoutLength length, double fontSize, double rootFontSize) => length.Kind switch
    {
        LayoutLengthKind.Pixels => length.Value,
        LayoutLengthKind.Em => length.Value * fontSize,
        LayoutLengthKind.Rem => length.Value * rootFontSize,
        LayoutLengthKind.Calculated => length.ResolveCalculated(null, fontSize, rootFontSize) ?? double.NaN,
        LayoutLengthKind.Auto => 0,
        _ => throw new InvalidOperationException($"Unsupported spacing length {length.Kind}.")
    };

    private static double GetElementFontSize(UiElement element) =>
        element.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> fontSize)
            ? fontSize.Value : StyleProperties.FontSize.InitialValue;

    private static double GetRootFontSize(UiElement element)
    {
        UiElement root = element;
        while (root.Parent is UiElement parent) root = parent;
        return GetElementFontSize(root);
    }

    private static IEffectiveStyle ApplyReset(UiElement element, IStyleProperty property, StyleKeyword keyword, StyleSource source,
        Func<UiElement, IStyleProperty, IEffectiveStyle?>? parentStyle = null, bool updateAutoMargin = true)
    {
        if (updateAutoMargin && property is StyleProperty<double> marginProperty && LayoutProperties.IsMarginProperty(property))
            element.SetMarginAuto(marginProperty, false);
        bool authoredColourReset = IsAuthoredColourProperty(property) &&
            source.Origin is StyleOrigin.Author or StyleOrigin.Inline;
        if (keyword == StyleKeyword.Initial)
            return MakeResetEffective(property, property.InitialBoxed, source, authoredColourReset);
        if (keyword == StyleKeyword.Inherit || keyword == StyleKeyword.Unset && property.Inherited)
        {
            if (element.Parent is UiElement parent)
            {
                IEffectiveStyle? inherited = null;
                if (parentStyle is not null)
                    inherited = parentStyle(parent, property);
                else if (parent.TryGetUnanimatedStyleBoxed(property, out IEffectiveStyle stored))
                    inherited = stored;

                if (inherited is { } effective)
                {
                    if (updateAutoMargin && keyword == StyleKeyword.Inherit && property is StyleProperty<double> inheritedMargin &&
                        LayoutProperties.IsMarginProperty(property) && parent.IsMarginAuto(inheritedMargin))
                        element.SetMarginAuto(inheritedMargin, true);
                    return MakeResetEffective(property, effective.ValueUntyped, new StyleSource(StyleOrigin.Inherited,
                        source.Selector, source.RuleOrder, source.DeclarationOrder, parent), authoredColourReset);
                }
            }
        }

        return MakeResetEffective(property, property.InitialBoxed, new StyleSource(StyleOrigin.Initial), authoredColourReset);
    }

    private static bool IsAuthoredColourProperty(IStyleProperty property) =>
        ReferenceEquals(property, StyleProperties.BackgroundColor) ||
        ReferenceEquals(property, StyleProperties.Color) ||
        ReferenceEquals(property, StyleProperties.ProgressFillColor);

    private static IEffectiveStyle MakeResetEffective(IStyleProperty property, object? value,
        StyleSource source, bool authoredColourReset)
    {
        IEffectiveStyle effective = property.MakeEffective(value, source);
        if (!authoredColourReset) return effective;
        return effective switch
        {
            EffectiveStyle<RgbaColor?> background => background with { AuthoredColourReset = true },
            EffectiveStyle<RgbaColor> colour => colour with { AuthoredColourReset = true },
            EffectiveStyle<RgbColor?> nullableColour => nullableColour with { AuthoredColourReset = true },
            EffectiveStyle<RgbColor> colour => colour with { AuthoredColourReset = true },
            _ => effective
        };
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
        Dictionary<string, Candidate>? local = winners.Custom;
        if (local is null) return inheritedComputed ?? new(StringComparer.Ordinal);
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
                    try { result = new(true, text, CssAuthoredTokens.Create(text, 4_096, 16_384), referenceHeight,
                        Source: candidate.Source, Authored: candidate.Authored); }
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
            if (fallbackDepth >= 128)
            {
                output = string.Empty;
                referenceHeight = 0;
                reason = "CSS variable fallback nesting exceeds the token framing limit.";
                return false;
            }

            if (!TryReadVar(tokens, i, out string name, out int comma, out int close))
            {
                output = string.Empty;
                referenceHeight = 0;
                reason = "A var() argument is malformed.";
                return false;
            }

            ComputedCustomValue resolved = resolveCustom(name);
            string replacement;
            int selectedHeight;
            if (resolved.IsValid)
            {
                selectedHeight = 1 + resolved.ReferenceHeight;
                replacement = resolved.Text;
            }
            else if (comma >= 0)
            {
                if (!TrySubstitute(new CssTokenView(value.Source, tokens, comma + 1, close), inherited, local, resolveCustom, fallbackDepth + 1, context, budget,
                    out replacement, out int fallbackHeight, out reason))
                {
                    output = string.Empty;
                    referenceHeight = 0;
                    return false;
                }

                selectedHeight = 1 + fallbackHeight;
            }
            else
            {
                output = string.Empty;
                referenceHeight = 0;
                reason = resolved.InvalidReason ?? $"Custom property '{name}' is invalid and has no fallback.";
                return false;
            }

            if (selectedHeight > 32)
            {
                output = string.Empty;
                referenceHeight = 0;
                reason = "CSS variable reference depth exceeds 32.";
                return false;
            }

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
        Dictionary<IStyleProperty, Candidate> winners, bool hasFixedMetadata,
        Func<UiElement, IStyleProperty, IEffectiveStyle?>? parentStyle = null,
        double? elementFontSize = null, double? rootFontSize = null, bool updateAutoMargin = true)
    {
        var hasWinner = winners.TryGetValue(property, out var winner);
        bool readParentEffective = !hasFixedMetadata || (hasWinner
            ? winner.Keyword == StyleKeyword.Inherit || winner.Keyword == StyleKeyword.Unset && property.Inherited
            : property.Inherited);
        IEffectiveStyle parentEffective = default!;
        bool hasParent = false;
        if (element.Parent is UiElement parent && readParentEffective)
        {
            if (parentStyle?.Invoke(parent, property) is { } stagedParent)
            { parentEffective = stagedParent; hasParent = true; }
            else if (parentStyle is null && parent.TryGetUnanimatedStyleBoxed(property, out parentEffective)) hasParent = true;
        }
        var parentValue = hasParent ? parentEffective.ValueUntyped : null;

        object? value;
        StyleSource source;
        if (hasWinner)
        {
            var selected = winner;
            if (selected.Keyword == StyleKeyword.Value)
                return MakeEffective(element, property, selected.Value!, selected.Source, elementFontSize, rootFontSize, updateAutoMargin);
            return ApplyReset(element, property, selected.Keyword, selected.Source, parentStyle, updateAutoMargin);
        }
        else if (property.Inherited && hasParent) { value = parentValue; source = new StyleSource(StyleOrigin.Inherited, InheritedFrom: element.Parent); }
        else { value = property.InitialBoxed; source = new StyleSource(StyleOrigin.Initial); }
        return MakeEffective(element, property, value!, source, elementFontSize, rootFontSize, updateAutoMargin);
    }

    private static bool HasResolvedBorderRadius(UiElement element)
    {
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
            if (element.TryGetEffectiveStyle(corner, out _)) return true;
        return false;
    }

    private static void AddFrameworkDefaults(UiElement element, Dictionary<IStyleProperty, Candidate> winners,
        bool includeElementStateDefaults)
    {
        string? frameworkTag = StockControlTags.GetFrameworkHostTag(element.Tag);
        if (frameworkTag is string blockTag && IsFrameworkBlockTag(blockTag))
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.BlockDisplay));
        if (frameworkTag is string tableTag)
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
        if (frameworkTag is string preTag && preTag.Equals("pre", StringComparison.OrdinalIgnoreCase))
        {
            AddWinner(winners, StyleProperties.WhiteSpace, MakeFrameworkCandidate(FrameworkStyleDefaults.PreWhiteSpace));
            AddWinner(winners, StyleProperties.FontFamily, MakeFrameworkCandidate(FrameworkStyleDefaults.MonospaceFont));
        }
        if (frameworkTag is string codeTag && (codeTag.Equals("code", StringComparison.OrdinalIgnoreCase)
            || codeTag.Equals("kbd", StringComparison.OrdinalIgnoreCase)
            || codeTag.Equals("samp", StringComparison.OrdinalIgnoreCase)))
            AddWinner(winners, StyleProperties.FontFamily, MakeFrameworkCandidate(FrameworkStyleDefaults.MonospaceFont));
        if (frameworkTag is string listTag && listTag.Equals("li", StringComparison.OrdinalIgnoreCase))
            AddWinner(winners, LayoutProperties.Display, MakeFrameworkCandidate(FrameworkStyleDefaults.ListItemDisplay));
        if (frameworkTag is string ulTag && ulTag.Equals("ul", StringComparison.OrdinalIgnoreCase))
        {
            AddWinner(winners, LayoutProperties.ListStyleType, MakeFrameworkCandidate(FrameworkStyleDefaults.DiscListStyle));
            AddWinner(winners, LayoutProperties.PaddingLeft, MakeFrameworkCandidate(FrameworkStyleDefaults.ListPaddingLeft));
        }
        if (frameworkTag is string olTag && olTag.Equals("ol", StringComparison.OrdinalIgnoreCase))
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
        if (includeElementStateDefaults) AddFrameworkStateDefaults(winners, element.GetFrameworkStateDefaults());
        if (element is UiRoot)
            AddWinner(winners, StyleProperties.Color, MakeFrameworkCandidate(FrameworkStyleDefaults.RootColor));
        if (element is UiRoot)
            AddWinner(winners, StyleProperties.FontSize, MakeFrameworkCandidate(FrameworkStyleDefaults.RootFontSize));
        else if (element is Control control)
            AddWinner(winners, StyleProperties.FontSize, MakeFrameworkCandidate(control.FrameworkFontSizeDeclaration));

    }

    private static bool IsFrameworkBlockTag(string tag) =>
        tag.Equals("div", StringComparison.OrdinalIgnoreCase)
        || tag.Equals("fieldset", StringComparison.OrdinalIgnoreCase)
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

    private static void AddFrameworkStateDefaults(Dictionary<IStyleProperty, Candidate> winners, FrameworkStateDefaults defaults)
    {
        if (defaults.First is { } first) AddWinner(winners, first.PropertyUntyped, MakeFrameworkCandidate(first));
        if (defaults.Second is { } second) AddWinner(winners, second.PropertyUntyped, MakeFrameworkCandidate(second));
        if (defaults.Third is { } third) AddWinner(winners, third.PropertyUntyped, MakeFrameworkCandidate(third));
    }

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
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
                AddWinner(winners, corner, candidate);
            return;
        }
        if (!winners.TryGetValue(property, out var winner) || Compare(candidate, winner) > 0)
            winners[property] = candidate;
    }

    private static Candidate MakeCandidate(IStyleDeclaration declaration, StyleOrigin origin, string? selector,
        int rank, Specificity specificity, int ruleOrder, int declarationOrder) =>
        new(declaration.Keyword == StyleKeyword.Value ? declaration.ValueUntyped : null,
            declaration.Keyword,
            new StyleSource(origin, selector, ruleOrder, declarationOrder), rank, specificity, ruleOrder, declarationOrder);

    private static Candidate MakeLocalCandidate(object? value, long order) =>
        new(value, StyleKeyword.Value, new StyleSource(StyleOrigin.Local), 7, default, int.MaxValue, order);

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

    private static IEnumerable<UiNode> WalkContainerQueryPass(UiRoot root, bool participating)
    {
        var pending = new Queue<UiNode>();
        pending.Enqueue(root);

        while (pending.Count != 0)
        {
            UiNode node = pending.Dequeue();
            if (node.OwnerThreadId != root.OwnerThreadId || node.IsDisposed || node.IsDetaching)
                throw new InvalidOperationException("A style node is no longer current on the root's owner thread.");

            yield return node;
            if (node is not UiElement element || participating && element.StoredDisplay == LayoutDisplay.None)
                continue;

            foreach (UiNode child in node.InternalChildren)
                pending.Enqueue(child);
        }
    }
}
