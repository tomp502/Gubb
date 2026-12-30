using Gubb.Ui;
using System.Globalization;

namespace Gubb.Styling;

/// <summary>Selector precedence as counts of IDs, classes and states, then element names.</summary>
/// <param name="Ids">The number of ID tests.</param>
/// <param name="ClassesAndStates">The number of class, attribute and supported pseudo-class tests.</param>
/// <param name="Tags">The number of element-name tests.</param>
public readonly record struct Specificity(int Ids, int ClassesAndStates, int Tags) : IComparable<Specificity>
{
    /// <summary>Compares specificity lexicographically by ID, class/state, then tag count.</summary>
    /// <param name="other">The specificity to compare.</param>
    /// <returns>A negative value, zero or a positive value according to selector precedence.</returns>
    public int CompareTo(Specificity other)
    {
        var value = Ids.CompareTo(other.Ids);
        if (value != 0) return value;
        value = ClassesAndStates.CompareTo(other.ClassesAndStates);
        return value != 0 ? value : Tags.CompareTo(other.Tags);
    }
}

internal enum SelectorRelation { None, Descendant, Child, AdjacentSibling, SubsequentSibling }
internal enum SelectorTestKind { Universal, Tag, Id, Class, Hover, Active, Focus, Enabled, Disabled, FirstChild, LastChild, OnlyChild, NthChild, NthLastChild, FirstOfType, LastOfType, OnlyOfType, NthOfType, NthLastOfType, NotStart, NotEnd, NotBranch, IsStart, IsEnd, IsBranch, WhereStart, WhereEnd, WhereBranch, LogicalDescendant = 28, LogicalChild = 29, LogicalAdjacentSibling = 30, LogicalSubsequentSibling = 31, Checked = 32, ReadOnly = 33, ReadWrite = 34, FocusWithin = 35, PlaceholderShown = 36, Root = 37, NthChildOfStart = 38, NthLastChildOfStart = 39, NthOfBranch = 40, NthOfEnd = 41, IdPresent = 42, IdEquals = 43, IdEqualsAsciiIgnoreCase = 44, IdIncludes = 45, IdIncludesAsciiIgnoreCase = 46, IdDashMatch = 47, IdDashMatchAsciiIgnoreCase = 48, IdPrefix = 49, IdPrefixAsciiIgnoreCase = 50, IdSuffix = 51, IdSuffixAsciiIgnoreCase = 52, IdSubstring = 53, IdSubstringAsciiIgnoreCase = 54, ClassIncludes = 55, ClassIncludesAsciiIgnoreCase = 56, Indeterminate = 57, FocusVisible = 58 }
internal readonly record struct SelectorTest(SelectorTestKind Kind, string? Value = null);
internal sealed record SelectorPart(IReadOnlyList<SelectorTest> Tests, SelectorRelation RelationToPrevious);
internal sealed record SelectorBranch(IReadOnlyList<SelectorPart> Parts, Specificity Specificity)
{
    internal bool NeedMemo { get; } = HasConvergingTraversal(Parts);
    internal SelectorTest? RequiredDirectState { get; } = Selector.RequiredDirectState(Parts[^1].Tests);

    private static bool HasConvergingTraversal(IReadOnlyList<SelectorPart> parts)
    {
        // Matching walks right to left. If only the final step can branch,
        // each candidate for the leftmost compound is visited just once.
        for (var index = 2; index < parts.Count; index++)
            if (parts[index].RelationToPrevious is SelectorRelation.Descendant or SelectorRelation.SubsequentSibling)
                return true;
        return false;
    }
}

/// <summary>A parsed selector in Gubb's supported CSS subset.</summary>
/// <remarks>This is not a browser selector engine. Only the grammar implemented by <see cref="Parse(string)"/> is accepted.</remarks>
public sealed class Selector
{
    private const int MaximumLogicalGroupDepth = 32;
    private sealed class SelectorFatalException(string message) : FormatException(message);
    private struct LogicalMatchContext
    {
        private Dictionary<LogicalGroupKey, LogicalGroup>? _groups;
        private Dictionary<LogicalPartKey, bool>? _results;
        private Dictionary<UiElement, Dictionary<UiElement, UiElement?>>? _previousSiblings;

        internal Dictionary<LogicalGroupKey, LogicalGroup> Groups => _groups ??= new(LogicalGroupKeyComparer.Instance);
        internal Dictionary<LogicalPartKey, bool> Results => _results ??= new(LogicalPartKeyComparer.Instance);
        internal UiElement? ScopeRoot;

        internal UiElement? PreviousElementSibling(UiElement node)
        {
            if (node.Parent is not UiElement parent) return null;
            var previousSiblings = _previousSiblings ??= new(ReferenceEqualityComparer.Instance);
            if (!previousSiblings.TryGetValue(parent, out var previousByNode))
            {
                previousByNode = new Dictionary<UiElement, UiElement?>(ReferenceEqualityComparer.Instance);
                UiElement? previous = null;
                foreach (var child in parent.InternalChildren)
                {
                    if (child is not UiElement element) continue;
                    previousByNode.Add(element, previous);
                    previous = element;
                }
                previousSiblings.Add(parent, previousByNode);
            }
            return previousByNode.TryGetValue(node, out var previousSibling) ? previousSibling : null;
        }
    }
    private sealed class LogicalMatchFrame(int index, UiElement node)
    {
        internal int Index { get; } = index;
        internal UiElement Node { get; } = node;
        internal bool Evaluated;
        internal SelectorRelation Relation;
        internal UiElement? NextCandidate;
    }
    private sealed record LogicalGroup(SelectorTestKind Kind, SelectorPart[][] Alternatives, int EndIndex, int A = 0, int B = 0);
    private readonly record struct LogicalGroupKey(IReadOnlyList<SelectorTest> Tests, int StartIndex);
    private readonly record struct LogicalPartKey(IReadOnlyList<SelectorTest> Tests, int StartIndex, int Alternative, int Part, UiElement Node);
    private sealed class LogicalGroupKeyComparer : IEqualityComparer<LogicalGroupKey>
    {
        internal static readonly LogicalGroupKeyComparer Instance = new();
        public bool Equals(LogicalGroupKey x, LogicalGroupKey y) => ReferenceEquals(x.Tests, y.Tests) && x.StartIndex == y.StartIndex;
        public int GetHashCode(LogicalGroupKey key) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Tests), key.StartIndex);
    }
    private sealed class LogicalPartKeyComparer : IEqualityComparer<LogicalPartKey>
    {
        internal static readonly LogicalPartKeyComparer Instance = new();
        public bool Equals(LogicalPartKey x, LogicalPartKey y) => ReferenceEquals(x.Tests, y.Tests) && x.StartIndex == y.StartIndex && x.Alternative == y.Alternative && x.Part == y.Part && ReferenceEquals(x.Node, y.Node);
        public int GetHashCode(LogicalPartKey key) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Tests), key.StartIndex, key.Alternative, key.Part, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Node));
    }
    private readonly SelectorBranch[] _branches;
    internal bool CanUseDirectStateFilter { get; }
    /// <summary>Gets the selector text supplied to <see cref="Parse(string)"/>.</summary>
    public string SourceText { get; }
    /// <summary>Gets the greatest specificity among selector-list branches.</summary>
    public Specificity Specificity => _branches.Max(x => x.Specificity);

    private Selector(string sourceText, SelectorBranch[] branches)
    {
        SourceText = sourceText;
        _branches = branches;
        CanUseDirectStateFilter = CanRestrictStateChangesCore(branches, null);
    }

    internal bool CanRestrictStateChanges(IReadOnlySet<UiElement> pendingElements,
        bool includesPlaceholderChange = false)
    {
        if (CanUseDirectStateFilter && !includesPlaceholderChange) return true;

        return CanRestrictStateChangesCore(_branches, pendingElements, includesPlaceholderChange);
    }

    private static bool CanRestrictStateChangesCore(SelectorBranch[] branches,
        IReadOnlySet<UiElement>? pendingElements, bool includesPlaceholderChange = false)
    {
        foreach (SelectorBranch branch in branches)
        {
            int rightmostPart = branch.Parts.Count - 1;
            for (int partIndex = 0; partIndex < branch.Parts.Count; partIndex++)
            {
                SelectorPart part = branch.Parts[partIndex];
                bool hasSensitiveState = false;
                SelectorTest? outerClass = null;
                bool hasComplexRelation = false;
                int groupDepth = 0;

                for (int testIndex = 0; testIndex < part.Tests.Count; testIndex++)
                {
                    SelectorTest test = part.Tests[testIndex];

                    if (IsGroupStart(test.Kind))
                    {
                        if (IsNthOfStart(test.Kind)) hasComplexRelation = true;
                        groupDepth++;
                        continue;
                    }

                    if (IsGroupEnd(test.Kind))
                    {
                        groupDepth--;
                        continue;
                    }

                    if (IsGroupBranch(test.Kind)) continue;

                    if (test.Kind == SelectorTestKind.FocusWithin) return false;

                    bool isSensitiveState = test.Kind is
                        SelectorTestKind.Hover or SelectorTestKind.Active or SelectorTestKind.Focus or
                        SelectorTestKind.FocusVisible ||
                        test.Kind == SelectorTestKind.PlaceholderShown && includesPlaceholderChange;
                    if (isSensitiveState)
                    {
                        hasSensitiveState = true;
                    }

                    if (IsLogicalRelation(test.Kind)) hasComplexRelation = true;

                    if (groupDepth == 0 && test.Kind == SelectorTestKind.Class)
                        outerClass ??= test;
                }

                if (!hasSensitiveState) continue;
                if (hasComplexRelation) return false;
                if (partIndex == rightmostPart) continue;
                if (pendingElements is null) return false;
                if (outerClass is not { } classTest) return false;

                // A pending element may have just left the state. Its class still tells us if the rule could apply.
                foreach (UiElement element in pendingElements)
                {
                    if (MatchesTest(classTest, element)) return false;
                }
            }
        }

        return true;
    }

    internal bool IsStableForGridRows(UiNode[] regionNodes)
    {
        foreach (SelectorBranch branch in _branches)
        {
            bool sensitive = branch.Parts.Any(part => part.RelationToPrevious is SelectorRelation.AdjacentSibling or SelectorRelation.SubsequentSibling ||
                part.Tests.Any(test => test.Kind is SelectorTestKind.FirstChild or SelectorTestKind.LastChild or
                    SelectorTestKind.OnlyChild or SelectorTestKind.NthChild or SelectorTestKind.NthLastChild or
                    SelectorTestKind.FirstOfType or SelectorTestKind.LastOfType or SelectorTestKind.OnlyOfType or
                    SelectorTestKind.NthOfType or SelectorTestKind.NthLastOfType or SelectorTestKind.NthChildOfStart or
                    SelectorTestKind.NthLastChildOfStart or SelectorTestKind.FocusWithin or
                    SelectorTestKind.LogicalAdjacentSibling or SelectorTestKind.LogicalSubsequentSibling));
            if (!sensitive) continue;

            SelectorPart rightmost = branch.Parts[^1];
            int depth = 0;
            string? mandatoryClass = null;
            foreach (SelectorTest test in rightmost.Tests)
            {
                if (IsGroupStart(test.Kind)) { depth++; continue; }
                if (IsGroupEnd(test.Kind)) { depth--; continue; }
                if (depth == 0 && test.Kind == SelectorTestKind.Class && test.Value is { } name)
                { mandatoryClass = name; break; }
            }
            if (mandatoryClass is null) return false;
            foreach (UiNode node in regionNodes)
                if (node is UiElement element && element.HasClass(mandatoryClass)) return false;
        }
        return true;
    }

    /// <summary>Parses a supported selector or comma-separated selector list.</summary>
    /// <param name="text">Non-blank selector text.</param>
    /// <returns>A selector that can be used in a <see cref="StyleRule"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="text"/> is null, empty or whitespace.</exception>
    /// <exception cref="FormatException">The text is malformed or uses unsupported selector syntax.</exception>
    public static Selector Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ValidateFraming(text);
        var branches = SplitList(text).Select(branch => ParseBranch(branch)).ToArray();
        return new Selector(text, branches);
    }

    internal bool TryMatch(UiElement element, out Specificity specificity) => TryMatch(element, null, out specificity);

    internal bool TryMatch(UiElement element, UiElement? scopeRoot, out Specificity specificity)
    {
        var best = default(Specificity);
        var matched = false;
        var logicalContext = new LogicalMatchContext { ScopeRoot = scopeRoot };
        foreach (var branch in _branches)
        {
            if (branch.RequiredDirectState is { } requiredState && !MatchesTest(requiredState, element)) continue;
            var lastIndex = branch.Parts.Count - 1;
            var branchMatches = MatchesTests(branch.Parts[lastIndex].Tests, element, 1, ref logicalContext) &&
                (lastIndex == 0 || MatchPreviousParts(branch, lastIndex, element,
                    branch.NeedMemo ? new(ReferenceEqualityComparer.Instance) : null, ref logicalContext));
            if (branchMatches && (!matched || branch.Specificity.CompareTo(best) > 0))
            { best = branch.Specificity; matched = true; }
        }
        specificity = best;
        return matched;
    }

    internal IReadOnlyList<IReadOnlyList<SelectorPart>> ExportCompiledParts() =>
        _branches.Select(branch => (IReadOnlyList<SelectorPart>)branch.Parts.ToArray()).ToArray();

    internal static Selector FromCompiledParts(string? sourceText, IEnumerable<IEnumerable<SelectorPart>> compiledBranches)
    {
        ArgumentNullException.ThrowIfNull(compiledBranches);
        var branches = new List<SelectorBranch>();
        foreach (var sourceBranch in compiledBranches)
        {
            var parts = sourceBranch?.ToArray() ?? throw new InvalidDataException("A compiled selector branch is null.");
            if (parts.Length == 0) throw new InvalidDataException("A compiled selector branch has no parts.");
            var ids = 0; var classes = 0; var tags = 0;
            for (var partIndex = 0; partIndex < parts.Length; partIndex++)
            {
                var part = parts[partIndex] ?? throw new InvalidDataException("A compiled selector part is null.");
                if (part.Tests is null || part.Tests.Count == 0 ||
                    !Enum.IsDefined(part.RelationToPrevious) ||
                    (partIndex == 0 ? part.RelationToPrevious != SelectorRelation.None : part.RelationToPrevious == SelectorRelation.None))
                    throw new InvalidDataException("A compiled selector has an invalid part relation or empty test list.");
                var frames = new List<LogicalValidationFrame> { new(null) };
                foreach (var test in part.Tests)
                {
                    if (!Enum.IsDefined(test.Kind)) throw new InvalidDataException("A compiled selector has an unknown test kind.");
                    if (IsGroupStart(test.Kind))
                    {
                        if ((IsNthOfStart(test.Kind) ? !IsCanonicalNthValue(test.Value) : test.Value is not null) || frames.Count > MaximumLogicalGroupDepth) throw new InvalidDataException("A compiled selector has an invalid logical-group start marker.");
                        var parent = frames[^1]; if (parent.PendingRelation is not null) parent.PendingRelation = null; parent.TestIndex++; parent.HasAny = true;
                        frames.Add(new LogicalValidationFrame(test.Kind));
                        continue;
                    }
                    if (IsGroupEnd(test.Kind))
                    {
                        if (frames.Count == 1 || test.Kind != GroupEnd(frames[^1].Kind!.Value) || !frames[^1].HasAny || frames[^1].TestIndex == 0 || frames[^1].PendingRelation is not null || test.Value is not null) throw new InvalidDataException("A compiled selector has an invalid logical-group end marker.");
                        var completed = frames[^1]; completed.RecordMaximum(); frames.RemoveAt(frames.Count - 1);
                        var specificity = completed.Kind == SelectorTestKind.WhereStart ? default : IsNthOfStart(completed.Kind!.Value) ? AddSpecificity(new Specificity(0, 1, 0), completed.Maximum) : completed.Maximum;
                        frames[^1].Add(specificity);
                        continue;
                    }
                    if (IsGroupBranch(test.Kind))
                    {
                        if (frames.Count == 1 || test.Kind != GroupBranch(frames[^1].Kind!.Value) || !frames[^1].HasAny || frames[^1].TestIndex == 0 || frames[^1].PendingRelation is not null || test.Value is not null)
                            throw new InvalidDataException("A compiled selector has an invalid logical-group branch marker.");
                        frames[^1].RecordMaximum(); frames[^1].ResetBranch();
                        continue;
                    }
                    if (IsLogicalRelation(test.Kind))
                    {
                        if (frames.Count == 1 || test.Value is not null || frames[^1].TestIndex == 0 || frames[^1].PendingRelation is not null)
                            throw new InvalidDataException("A compiled selector has a misplaced logical relation.");
                        frames[^1].PendingRelation = test.Kind;
                        frames[^1].ResetCompound();
                        continue;
                    }
                    var needsValue = test.Kind is SelectorTestKind.Tag or SelectorTestKind.Id or SelectorTestKind.Class;
                    var needsAttributeValue = IsAttributeValueKind(test.Kind);
                    var needsNthValue = test.Kind is SelectorTestKind.NthChild or SelectorTestKind.NthLastChild or SelectorTestKind.NthOfType or SelectorTestKind.NthLastOfType;
                    if (needsValue && (test.Value is null || !IsValidCompiledIdent(test.Value)) ||
                        needsAttributeValue && !IsValidCompiledAttributeValue(test.Value) ||
                        test.Kind == SelectorTestKind.IdPresent && test.Value is not null ||
                        needsNthValue && !IsCanonicalNthValue(test.Value) ||
                        !needsValue && !needsAttributeValue && test.Kind != SelectorTestKind.IdPresent && !needsNthValue && test.Value is not null)
                        throw new InvalidDataException("A compiled selector test has an invalid value.");
                    var frame = frames[^1];
                    if (frame.PendingRelation is not null) frame.PendingRelation = null;
                    var currentTestIndex = frame.TestIndex;
                    switch (test.Kind)
                    {
                        case SelectorTestKind.Universal:
                            if (currentTestIndex != 0 || frame.HasUniversal) throw new InvalidDataException("Universal selector tests must appear once at the start of a compound.");
                            frame.HasUniversal = true;
                            break;
                        case SelectorTestKind.Tag:
                            if (frame.HasTag || currentTestIndex != 0 || frame.HasUniversal) throw new InvalidDataException("A selector compound has an invalid tag test.");
                            frame.HasTag = true;
                            frame.Add(new Specificity(0, 0, 1));
                            break;
                        case SelectorTestKind.Id: frame.Add(new Specificity(1, 0, 0)); break;
                        case SelectorTestKind.Class: case SelectorTestKind.Hover: case SelectorTestKind.Active:
                        case SelectorTestKind.Focus: case SelectorTestKind.FocusVisible: case SelectorTestKind.FocusWithin: case SelectorTestKind.PlaceholderShown: case SelectorTestKind.Root: case SelectorTestKind.Enabled: case SelectorTestKind.Disabled: case SelectorTestKind.Checked: case SelectorTestKind.Indeterminate: case SelectorTestKind.ReadOnly: case SelectorTestKind.ReadWrite:
                        case SelectorTestKind.FirstChild: case SelectorTestKind.LastChild: case SelectorTestKind.OnlyChild:
                        case SelectorTestKind.NthChild: case SelectorTestKind.NthLastChild:
                        case SelectorTestKind.NthOfType: case SelectorTestKind.NthLastOfType:
                        case SelectorTestKind.FirstOfType: case SelectorTestKind.LastOfType: case SelectorTestKind.OnlyOfType:
                        case SelectorTestKind.IdPresent: case SelectorTestKind.IdEquals: case SelectorTestKind.IdEqualsAsciiIgnoreCase:
                        case SelectorTestKind.IdIncludes: case SelectorTestKind.IdIncludesAsciiIgnoreCase: case SelectorTestKind.IdDashMatch: case SelectorTestKind.IdDashMatchAsciiIgnoreCase:
                        case SelectorTestKind.IdPrefix: case SelectorTestKind.IdPrefixAsciiIgnoreCase: case SelectorTestKind.IdSuffix: case SelectorTestKind.IdSuffixAsciiIgnoreCase:
                        case SelectorTestKind.IdSubstring: case SelectorTestKind.IdSubstringAsciiIgnoreCase: case SelectorTestKind.ClassIncludes: case SelectorTestKind.ClassIncludesAsciiIgnoreCase:
                            frame.Add(new Specificity(0, 1, 0));
                            break;
                    }
                    frame.TestIndex++; frame.HasAny = true;
                }
                if (frames.Count != 1) throw new InvalidDataException("A compiled selector has an unclosed logical group.");
                ids += frames[0].Current.Ids; classes += frames[0].Current.ClassesAndStates; tags += frames[0].Current.Tags;
                parts[partIndex] = new SelectorPart(Array.AsReadOnly(part.Tests.ToArray()), part.RelationToPrevious);
            }
            branches.Add(new SelectorBranch(Array.AsReadOnly(parts), new Specificity(ids, classes, tags)));
        }
        if (branches.Count == 0) throw new InvalidDataException("A compiled selector has no branches.");
        return new Selector(sourceText ?? string.Empty, branches.ToArray());
    }

    private static bool IsValidCompiledIdent(string value)
    {
        try { var index = 0; return ReadCanonicalIdent(value, ref index) == value && index == value.Length; }
        catch (FormatException) { return false; }
    }

    private static bool IsAttributeValueKind(SelectorTestKind kind) => kind is
        SelectorTestKind.IdEquals or SelectorTestKind.IdEqualsAsciiIgnoreCase or
        SelectorTestKind.IdIncludes or SelectorTestKind.IdIncludesAsciiIgnoreCase or
        SelectorTestKind.IdDashMatch or SelectorTestKind.IdDashMatchAsciiIgnoreCase or
        SelectorTestKind.IdPrefix or SelectorTestKind.IdPrefixAsciiIgnoreCase or
        SelectorTestKind.IdSuffix or SelectorTestKind.IdSuffixAsciiIgnoreCase or
        SelectorTestKind.IdSubstring or SelectorTestKind.IdSubstringAsciiIgnoreCase or
        SelectorTestKind.ClassIncludes or SelectorTestKind.ClassIncludesAsciiIgnoreCase;

    private static bool IsValidCompiledAttributeValue(string? value)
    {
        if (value is null) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\0') return false;
            if (char.IsHighSurrogate(c))
            {
                if (++i >= value.Length || !char.IsLowSurrogate(value[i])) return false;
            }
            else if (char.IsLowSurrogate(c)) return false;
        }
        return true;
    }

    private sealed class LogicalValidationFrame(SelectorTestKind? kind)
    {
        internal SelectorTestKind? Kind { get; } = kind;
        internal int TestIndex; internal bool HasTag; internal bool HasUniversal; internal bool HasAny;
        internal SelectorTestKind? PendingRelation;
        internal Specificity Current; internal Specificity Maximum;
        internal void Add(Specificity value) => Current = new(Current.Ids + value.Ids, Current.ClassesAndStates + value.ClassesAndStates, Current.Tags + value.Tags);
        internal void RecordMaximum() { if (Current.CompareTo(Maximum) > 0) Maximum = Current; }
        internal void ResetCompound() { TestIndex = 0; HasTag = HasUniversal = false; }
        internal void ResetBranch() { Current = default; PendingRelation = null; ResetCompound(); HasAny = false; }
    }

    internal static SelectorTest? RequiredDirectState(IReadOnlyList<SelectorTest> tests)
    {
        var depth = 0;
        foreach (SelectorTest test in tests)
        {
            if (IsGroupStart(test.Kind)) { depth++; continue; }
            if (IsGroupEnd(test.Kind)) { depth--; continue; }
            if (depth == 0 && test.Kind is SelectorTestKind.Hover or SelectorTestKind.Active or SelectorTestKind.Focus or SelectorTestKind.FocusVisible)
                return test;
        }
        return null;
    }

    private static bool IsGroupStart(SelectorTestKind kind) => kind is SelectorTestKind.NotStart or SelectorTestKind.IsStart or SelectorTestKind.WhereStart or SelectorTestKind.NthChildOfStart or SelectorTestKind.NthLastChildOfStart;
    private static bool IsNthOfStart(SelectorTestKind kind) => kind is SelectorTestKind.NthChildOfStart or SelectorTestKind.NthLastChildOfStart;
    private static bool IsGroupEnd(SelectorTestKind kind) => kind is SelectorTestKind.NotEnd or SelectorTestKind.IsEnd or SelectorTestKind.WhereEnd or SelectorTestKind.NthOfEnd;
    private static bool IsGroupBranch(SelectorTestKind kind) => kind is SelectorTestKind.NotBranch or SelectorTestKind.IsBranch or SelectorTestKind.WhereBranch or SelectorTestKind.NthOfBranch;
    private static bool IsLogicalRelation(SelectorTestKind kind) => kind is SelectorTestKind.LogicalDescendant or SelectorTestKind.LogicalChild or SelectorTestKind.LogicalAdjacentSibling or SelectorTestKind.LogicalSubsequentSibling;
    private static SelectorTestKind LogicalRelation(SelectorRelation relation) => relation switch
    { SelectorRelation.Descendant => SelectorTestKind.LogicalDescendant, SelectorRelation.Child => SelectorTestKind.LogicalChild, SelectorRelation.AdjacentSibling => SelectorTestKind.LogicalAdjacentSibling, SelectorRelation.SubsequentSibling => SelectorTestKind.LogicalSubsequentSibling, _ => throw new InvalidDataException("A logical relation must connect compounds.") };
    private static SelectorRelation ToSelectorRelation(SelectorTestKind relation) => relation switch
    { SelectorTestKind.LogicalDescendant => SelectorRelation.Descendant, SelectorTestKind.LogicalChild => SelectorRelation.Child, SelectorTestKind.LogicalAdjacentSibling => SelectorRelation.AdjacentSibling, SelectorTestKind.LogicalSubsequentSibling => SelectorRelation.SubsequentSibling, _ => throw new InvalidDataException("Unknown logical relation.") };
    private static SelectorTestKind GroupEnd(SelectorTestKind start) => start switch
    { SelectorTestKind.NotStart => SelectorTestKind.NotEnd, SelectorTestKind.IsStart => SelectorTestKind.IsEnd, SelectorTestKind.WhereStart => SelectorTestKind.WhereEnd, SelectorTestKind.NthChildOfStart or SelectorTestKind.NthLastChildOfStart => SelectorTestKind.NthOfEnd, _ => throw new InvalidDataException("Unknown logical-group start.") };
    private static SelectorTestKind GroupBranch(SelectorTestKind start) => start switch
    { SelectorTestKind.NotStart => SelectorTestKind.NotBranch, SelectorTestKind.IsStart => SelectorTestKind.IsBranch, SelectorTestKind.WhereStart => SelectorTestKind.WhereBranch, SelectorTestKind.NthChildOfStart or SelectorTestKind.NthLastChildOfStart => SelectorTestKind.NthOfBranch, _ => throw new InvalidDataException("Unknown logical-group start.") };

    private static Specificity AddSpecificity(Specificity left, Specificity right) => new(left.Ids + right.Ids, left.ClassesAndStates + right.ClassesAndStates, left.Tags + right.Tags);

    private static bool IsCanonicalNthValue(string? value)
    {
        if (value is null) return false;
        var comma = value.IndexOf(',');
        if (comma <= 0 || comma != value.LastIndexOf(',') || comma == value.Length - 1) return false;
        if (!int.TryParse(value.AsSpan(0, comma), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var a) ||
            !int.TryParse(value.AsSpan(comma + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var b)) return false;
        return value == FormatNthValue(a, b);
    }

    private static (int A, int B) ParseCanonicalNthValue(string value)
    {
        var comma = value.IndexOf(',');
        return (int.Parse(value.AsSpan(0, comma), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
            int.Parse(value.AsSpan(comma + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
    }

    private static bool MatchesNthFormula(long position, int a, int b)
    {
        if (position <= 0) return false;
        if (a == 0) return position == b;
        var delta = position - (long)b;
        return delta % a == 0 && delta / a >= 0;
    }

    private static string FormatNthValue(int a, int b) => string.Create(CultureInfo.InvariantCulture, $"{a},{b}");

    private static UiElement? FirstCandidate(UiElement node, SelectorRelation relation, ref LogicalMatchContext logicalContext) => relation switch
    {
        SelectorRelation.Child or SelectorRelation.Descendant => ReferenceEquals(node, logicalContext.ScopeRoot) ? null : node.Parent as UiElement,
        SelectorRelation.AdjacentSibling or SelectorRelation.SubsequentSibling =>
            ReferenceEquals(node, logicalContext.ScopeRoot) ? null : logicalContext.PreviousElementSibling(node),
        _ => null
    };

    private static UiElement? NextCandidate(UiElement candidate, SelectorRelation relation, ref LogicalMatchContext logicalContext) => relation switch
    {
        SelectorRelation.Descendant => ReferenceEquals(candidate, logicalContext.ScopeRoot) ? null : candidate.Parent as UiElement,
        SelectorRelation.SubsequentSibling =>
            ReferenceEquals(candidate, logicalContext.ScopeRoot) ? null : logicalContext.PreviousElementSibling(candidate),
        _ => null
    };

    private static bool MatchPart(SelectorBranch branch, int index, UiElement node, Dictionary<UiElement, Dictionary<int, bool>>? memo, ref LogicalMatchContext logicalContext)
    {
        Dictionary<int, bool>? nodeMemo = null;
        if (memo is not null && memo.TryGetValue(node, out nodeMemo) && nodeMemo.TryGetValue(index, out var known)) return known;
        var result = MatchesTests(branch.Parts[index].Tests, node, 1, ref logicalContext) &&
            MatchPreviousParts(branch, index, node, memo, ref logicalContext);
        if (memo is not null)
        {
            if (nodeMemo is null) memo[node] = nodeMemo = new Dictionary<int, bool>();
            nodeMemo[index] = result;
        }
        return result;
    }

    private static bool MatchPreviousParts(SelectorBranch branch, int index, UiElement node, Dictionary<UiElement, Dictionary<int, bool>>? memo, ref LogicalMatchContext logicalContext)
    {
        if (index == 0) return true;
        var relation = branch.Parts[index].RelationToPrevious;
        var candidate = FirstCandidate(node, relation, ref logicalContext);
        while (candidate is not null)
        {
            if (MatchPart(branch, index - 1, candidate, memo, ref logicalContext)) return true;
            candidate = NextCandidate(candidate, relation, ref logicalContext);
        }
        return false;
    }

    private static bool MatchesTests(IReadOnlyList<SelectorTest> tests, UiElement node, int depth, ref LogicalMatchContext logicalContext)
    {
        var index = 0;
        while (index < tests.Count)
        {
            var test = tests[index];
            if (IsGroupStart(test.Kind))
            {
                if (!MatchLogicalGroup(tests, ref index, node, depth, ref logicalContext)) return false;
            }
            else if (IsGroupEnd(test.Kind) || IsGroupBranch(test.Kind) ||
                !MatchesAtomicTest(test, node, logicalContext.ScopeRoot)) return false;
            index++;
        }
        return true;
    }

    private static bool TryGetSimpleGroupEnd(IReadOnlyList<SelectorTest> tests, int startIndex,
        out int endIndex)
    {
        endIndex = startIndex;
        var kind = tests[startIndex].Kind;
        if (kind is not (SelectorTestKind.NotStart or SelectorTestKind.IsStart or SelectorTestKind.WhereStart))
            return false;

        // Validation rules out empty alternatives, so in a simple group each test is followed by a separator or end.
        for (int markerIndex = startIndex + 2; markerIndex < tests.Count; markerIndex += 2)
        {
            var marker = tests[markerIndex].Kind;
            if (marker == GroupEnd(kind))
            {
                endIndex = markerIndex;
                return true;
            }

            if (marker != GroupBranch(kind)) return false;
        }

        return false;
    }

    private static bool MatchesAtomicTest(SelectorTest test, UiElement node, UiElement? scopeRoot) =>
        ReferenceEquals(node, scopeRoot)
            ? MatchesScopeRootTest(test, node)
            : MatchesTest(test, node);

    private static bool MatchLogicalGroup(IReadOnlyList<SelectorTest> tests, ref int index, UiElement node, int depth, ref LogicalMatchContext logicalContext)
    {
        if (depth > MaximumLogicalGroupDepth) throw new InvalidDataException($"Compiled selector nesting exceeds {MaximumLogicalGroupDepth} groups.");
        var startIndex = index;
        if (TryGetSimpleGroupEnd(tests, startIndex, out int simpleEndIndex))
        {
            bool anyAlternativeMatches = false;
            for (int testIndex = startIndex + 1; testIndex < simpleEndIndex; testIndex += 2)
            {
                if (!MatchesAtomicTest(tests[testIndex], node, logicalContext.ScopeRoot)) continue;
                anyAlternativeMatches = true;
                break;
            }

            index = simpleEndIndex;
            return tests[startIndex].Kind == SelectorTestKind.NotStart
                ? !anyAlternativeMatches
                : anyAlternativeMatches;
        }

        var key = new LogicalGroupKey(tests, startIndex);
        if (!logicalContext.Groups.TryGetValue(key, out var group))
        {
            group = ParseLogicalGroup(tests, startIndex);
            logicalContext.Groups.Add(key, group);
        }
        index = group.EndIndex;
        if (IsNthOfStart(group.Kind)) return MatchesNthFilteredPosition(tests, startIndex, group, node, depth, ref logicalContext);
        for (var alternative = 0; alternative < group.Alternatives.Length; alternative++)
            if (MatchLogicalParts(tests, startIndex, group, alternative, group.Alternatives[alternative].Length - 1, node, depth, ref logicalContext))
                return group.Kind == SelectorTestKind.NotStart ? false : true;
        return group.Kind == SelectorTestKind.NotStart;
    }

    private static LogicalGroup ParseLogicalGroup(IReadOnlyList<SelectorTest> tests, int startIndex)
    {
        var kind = tests[startIndex].Kind;
        var alternatives = new List<List<SelectorPart>>();
        var parts = new List<SelectorPart>();
        var compound = new List<SelectorTest>();
        var relation = SelectorRelation.None;
        var nested = new List<SelectorTestKind>();
        for (var index = startIndex + 1; index < tests.Count; index++)
        {
            var test = tests[index];
            if (nested.Count == 0 && test.Kind == GroupEnd(kind))
            {
                FinishCompound();
                alternatives.Add(parts);
                var (a, b) = IsNthOfStart(kind) ? ParseCanonicalNthValue(tests[startIndex].Value!) : (0, 0);
                return new LogicalGroup(kind, alternatives.Select(x => x.ToArray()).ToArray(), index, a, b);
            }
            if (nested.Count == 0 && test.Kind == GroupBranch(kind))
            {
                FinishCompound();
                alternatives.Add(parts); parts = new List<SelectorPart>(); relation = SelectorRelation.None;
                continue;
            }
            if (nested.Count == 0 && IsLogicalRelation(test.Kind))
            {
                FinishCompound();
                relation = ToSelectorRelation(test.Kind);
                continue;
            }
            if (IsGroupStart(test.Kind)) nested.Add(test.Kind);
            else if (IsGroupEnd(test.Kind))
            {
                if (nested.Count == 0 || test.Kind != GroupEnd(nested[^1])) throw new InvalidDataException("A compiled logical selector has mismatched group markers.");
                nested.RemoveAt(nested.Count - 1);
            }
            compound.Add(test);
        }
        throw new InvalidDataException("A compiled logical selector group is unclosed.");

        void FinishCompound()
        {
            if (compound.Count == 0) return;
            parts.Add(new SelectorPart(compound.ToArray(), parts.Count == 0 ? SelectorRelation.None : relation));
            compound = new List<SelectorTest>();
        }
    }

    private static bool MatchesNthFilteredPosition(IReadOnlyList<SelectorTest> tests, int startIndex, LogicalGroup group, UiElement node, int depth, ref LogicalMatchContext logicalContext)
    {
        var parent = ReferenceEquals(node, logicalContext.ScopeRoot) ? null : node.Parent as UiElement;
        long position = 0;
        long total = 0;
        var found = false;
        if (parent is null)
        {
            found = MatchesLogicalFilter(tests, startIndex, group, node, depth, ref logicalContext);
            if (found) position = total = 1;
        }
        else
        {
            foreach (var child in parent.InternalChildren)
            {
                if (child is not UiElement sibling || !MatchesLogicalFilter(tests, startIndex, group, sibling, depth, ref logicalContext)) continue;
                total++;
                if (ReferenceEquals(sibling, node)) { found = true; position = total; }
            }
        }
        if (!found) return false;
        if (group.Kind == SelectorTestKind.NthLastChildOfStart) position = total - position + 1;
        return MatchesNthFormula(position, group.A, group.B);
    }

    private static bool MatchesScopeRootTest(SelectorTest test, UiElement node) => test.Kind switch
    {
        SelectorTestKind.FirstChild or SelectorTestKind.LastChild or SelectorTestKind.OnlyChild => true,
        SelectorTestKind.FirstOfType or SelectorTestKind.LastOfType or SelectorTestKind.OnlyOfType =>
            !string.IsNullOrEmpty(node.Tag),
        SelectorTestKind.NthChild or SelectorTestKind.NthLastChild => MatchesFirstPosition(test.Value!),
        SelectorTestKind.NthOfType or SelectorTestKind.NthLastOfType =>
            !string.IsNullOrEmpty(node.Tag) && MatchesFirstPosition(test.Value!),
        _ => MatchesTest(test, node)
    };

    private static bool MatchesFirstPosition(string value)
    {
        var (a, b) = ParseCanonicalNthValue(value);
        return MatchesNthFormula(1, a, b);
    }

    private static bool MatchesLogicalFilter(IReadOnlyList<SelectorTest> tests, int startIndex, LogicalGroup group, UiElement candidate, int depth, ref LogicalMatchContext logicalContext)
    {
        for (var alternative = 0; alternative < group.Alternatives.Length; alternative++)
            if (MatchLogicalParts(tests, startIndex, group, alternative, group.Alternatives[alternative].Length - 1, candidate, depth, ref logicalContext))
                return true;
        return false;
    }

    private static bool MatchLogicalParts(IReadOnlyList<SelectorTest> tests, int startIndex, LogicalGroup group, int alternative, int index, UiElement node, int depth, ref LogicalMatchContext logicalContext)
    {
        if (index < 0) return false;
        var results = logicalContext.Results;
        var parts = group.Alternatives[alternative];
        var pending = new List<LogicalMatchFrame> { new(index, node) };
        while (pending.Count != 0)
        {
            var frame = pending[^1];
            var key = new LogicalPartKey(tests, startIndex, alternative, frame.Index, frame.Node);
            if (!frame.Evaluated)
            {
                if (results.TryGetValue(key, out var known))
                {
                    if (known)
                    {
                        MarkPendingMatched();
                        return true;
                    }
                    pending.RemoveAt(pending.Count - 1);
                    continue;
                }
                if (!MatchesTests(parts[frame.Index].Tests, frame.Node, depth + 1, ref logicalContext))
                {
                    results[key] = false;
                    pending.RemoveAt(pending.Count - 1);
                    continue;
                }
                if (frame.Index == 0)
                {
                    MarkPendingMatched();
                    return true;
                }
                frame.Relation = parts[frame.Index].RelationToPrevious;
                frame.NextCandidate = FirstCandidate(frame.Node, frame.Relation, ref logicalContext);
                frame.Evaluated = true;
            }
            if (frame.NextCandidate is null)
            {
                results[key] = false;
                pending.RemoveAt(pending.Count - 1);
                continue;
            }
            var candidate = frame.NextCandidate;
            frame.NextCandidate = NextCandidate(candidate, frame.Relation, ref logicalContext);
            pending.Add(new LogicalMatchFrame(frame.Index - 1, candidate));
        }
        return false;

        void MarkPendingMatched()
        {
            foreach (var matchedFrame in pending)
                results[new LogicalPartKey(tests, startIndex, alternative, matchedFrame.Index, matchedFrame.Node)] = true;
        }
    }

    private static bool ContainsFocusedElement(UiElement node)
    {
        foreach (var descendant in UiNode.EnumerateAllElements(node))
            if (descendant.IsFocused) return true;
        return false;
    }
    private static bool MatchesTest(SelectorTest test, UiElement node) => test.Kind switch
    {
        SelectorTestKind.Universal => true,
        SelectorTestKind.Tag => string.Equals(node.Tag, test.Value, StringComparison.OrdinalIgnoreCase),
        SelectorTestKind.Id => string.Equals(node.Id, test.Value, StringComparison.Ordinal),
        SelectorTestKind.Class => node.HasClass(test.Value!) || node.HasFrameworkSelectorClass(test.Value!),
        SelectorTestKind.IdPresent => node.Id is not null,
        SelectorTestKind.IdEquals => MatchIdValue(node.Id, test.Value!, AttributeOperator.Equals, false),
        SelectorTestKind.IdEqualsAsciiIgnoreCase => MatchIdValue(node.Id, test.Value!, AttributeOperator.Equals, true),
        SelectorTestKind.IdIncludes => MatchIdValue(node.Id, test.Value!, AttributeOperator.Includes, false),
        SelectorTestKind.IdIncludesAsciiIgnoreCase => MatchIdValue(node.Id, test.Value!, AttributeOperator.Includes, true),
        SelectorTestKind.IdDashMatch => MatchIdValue(node.Id, test.Value!, AttributeOperator.DashMatch, false),
        SelectorTestKind.IdDashMatchAsciiIgnoreCase => MatchIdValue(node.Id, test.Value!, AttributeOperator.DashMatch, true),
        SelectorTestKind.IdPrefix => MatchIdValue(node.Id, test.Value!, AttributeOperator.Prefix, false),
        SelectorTestKind.IdPrefixAsciiIgnoreCase => MatchIdValue(node.Id, test.Value!, AttributeOperator.Prefix, true),
        SelectorTestKind.IdSuffix => MatchIdValue(node.Id, test.Value!, AttributeOperator.Suffix, false),
        SelectorTestKind.IdSuffixAsciiIgnoreCase => MatchIdValue(node.Id, test.Value!, AttributeOperator.Suffix, true),
        SelectorTestKind.IdSubstring => MatchIdValue(node.Id, test.Value!, AttributeOperator.Substring, false),
        SelectorTestKind.IdSubstringAsciiIgnoreCase => MatchIdValue(node.Id, test.Value!, AttributeOperator.Substring, true),
        SelectorTestKind.ClassIncludes => MatchClassValue(node, test.Value!, false),
        SelectorTestKind.ClassIncludesAsciiIgnoreCase => MatchClassValue(node, test.Value!, true),
        SelectorTestKind.Hover => node.IsHovered,
        SelectorTestKind.Active => node.IsActive,
        SelectorTestKind.Focus => node.IsFocused,
        SelectorTestKind.FocusVisible => node.IsFocusVisible,
        SelectorTestKind.FocusWithin => ContainsFocusedElement(node),
        SelectorTestKind.PlaceholderShown => node.PlaceholderShownSelectorState,
        SelectorTestKind.Root => node is UiRoot,
        SelectorTestKind.Enabled => node.EnabledSelectorState == true,
        SelectorTestKind.Disabled => node.EnabledSelectorState == false,
        SelectorTestKind.Checked => node.CheckedSelectorState,
        SelectorTestKind.Indeterminate => node.IndeterminateSelectorState,
        SelectorTestKind.ReadOnly => !node.ReadWriteSelectorState,
        SelectorTestKind.ReadWrite => node.ReadWriteSelectorState,
        SelectorTestKind.FirstChild => IsFirstElementChild(node),
        SelectorTestKind.LastChild => IsLastElementChild(node),
        SelectorTestKind.OnlyChild => IsOnlyElementChild(node),
        SelectorTestKind.NthChild => MatchesNthPosition(node, test.Value!, fromEnd: false, ofType: false),
        SelectorTestKind.NthLastChild => MatchesNthPosition(node, test.Value!, fromEnd: true, ofType: false),
        SelectorTestKind.NthOfType => MatchesNthPosition(node, test.Value!, fromEnd: false, ofType: true),
        SelectorTestKind.NthLastOfType => MatchesNthPosition(node, test.Value!, fromEnd: true, ofType: true),
        SelectorTestKind.FirstOfType => MatchesTypePosition(node, first: true, last: false),
        SelectorTestKind.LastOfType => MatchesTypePosition(node, first: false, last: true),
        SelectorTestKind.OnlyOfType => MatchesTypePosition(node, first: true, last: true),
        _ => false
    };
    private enum AttributeOperator { Equals, Includes, DashMatch, Prefix, Suffix, Substring }

    private static bool MatchIdValue(string? id, string operand, AttributeOperator op, bool asciiIgnoreCase)
    {
        if (id is null) return false;
        var value = id.AsSpan(); var wanted = operand.AsSpan();
        if ((op is AttributeOperator.Includes or AttributeOperator.Prefix or AttributeOperator.Suffix or AttributeOperator.Substring) && wanted.IsEmpty) return false;
        return op switch
        {
            AttributeOperator.Equals => AttributeEquals(value, wanted, asciiIgnoreCase),
            AttributeOperator.Includes => ContainsIdWord(value, wanted, asciiIgnoreCase),
            AttributeOperator.DashMatch => AttributeEquals(value, wanted, asciiIgnoreCase) || value.Length > wanted.Length && value[ wanted.Length ] == '-' && AttributeEquals(value[..wanted.Length], wanted, asciiIgnoreCase),
            AttributeOperator.Prefix => value.Length >= wanted.Length && AttributeEquals(value[..wanted.Length], wanted, asciiIgnoreCase),
            AttributeOperator.Suffix => value.Length >= wanted.Length && AttributeEquals(value[^wanted.Length..], wanted, asciiIgnoreCase),
            AttributeOperator.Substring => ContainsSequence(value, wanted, asciiIgnoreCase),
            _ => false
        };
    }

    private static bool MatchClassValue(UiElement node, string operand, bool asciiIgnoreCase) =>
        operand.Length != 0 && (asciiIgnoreCase ? node.HasClassIgnoringAsciiCase(operand) : node.HasClass(operand));

    private static bool ContainsIdWord(ReadOnlySpan<char> value, ReadOnlySpan<char> wanted, bool asciiIgnoreCase)
    {
        var start = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i != value.Length && !IsAttributeWordWhitespace(value[i])) continue;
            if (AttributeEquals(value[start..i], wanted, asciiIgnoreCase)) return true;
            start = i + 1;
        }
        return false;
    }

    private static bool ContainsSequence(ReadOnlySpan<char> value, ReadOnlySpan<char> wanted, bool asciiIgnoreCase)
    {
        if (wanted.Length == 0 || wanted.Length > value.Length) return false;
        for (var i = 0; i <= value.Length - wanted.Length; i++)
            if (AttributeEquals(value.Slice(i, wanted.Length), wanted, asciiIgnoreCase)) return true;
        return false;
    }

    private static bool AttributeEquals(ReadOnlySpan<char> left, ReadOnlySpan<char> right, bool asciiIgnoreCase)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            var a = left[i]; var b = right[i];
            if (asciiIgnoreCase)
            {
                if (a is >= 'A' and <= 'Z') a = (char)(a + ('a' - 'A'));
                if (b is >= 'A' and <= 'Z') b = (char)(b + ('a' - 'A'));
            }
            if (a != b) return false;
        }
        return true;
    }

    private static bool IsAttributeWordWhitespace(char value) => value is '\t' or '\n' or '\f' or '\r' or ' ';

    private static bool IsFirstElementChild(UiElement node)
    {
        if (node.Parent is not UiElement parent) return true;
        foreach (var child in parent.InternalChildren)
            if (child is UiElement sibling) return ReferenceEquals(sibling, node);
        return false;
    }

    private static bool IsLastElementChild(UiElement node)
    {
        if (node.Parent is not UiElement parent) return true;
        UiElement? last = null;
        foreach (var child in parent.InternalChildren)
            if (child is UiElement sibling) last = sibling;
        return ReferenceEquals(last, node);
    }

    private static bool IsOnlyElementChild(UiElement node)
    {
        if (node.Parent is not UiElement parent) return true;
        UiElement? only = null;
        foreach (var child in parent.InternalChildren)
        {
            if (child is not UiElement sibling) continue;
            if (only is not null) return false;
            only = sibling;
        }
        return ReferenceEquals(only, node);
    }

    private static bool MatchesNthPosition(UiElement node, string value, bool fromEnd, bool ofType)
    {
        var tag = node.Tag;
        if (ofType && string.IsNullOrEmpty(tag)) return false;
        var comma = value.IndexOf(',');
        var a = int.Parse(value.AsSpan(0, comma), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var b = int.Parse(value.AsSpan(comma + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        long position;
        if (node.Parent is not UiElement parent) position = 1;
        else
        {
            long count = 0; long forward = 0; var found = false;
            foreach (var child in parent.InternalChildren)
            {
                if (child is not UiElement element || ofType && !string.Equals(element.Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
                count++;
                if (ReferenceEquals(element, node)) { forward = count; found = true; }
            }
            if (!found) return false;
            position = fromEnd ? count - forward + 1 : forward;
        }
        return MatchesNthFormula(position, a, b);
    }

    private static bool MatchesTypePosition(UiElement node, bool first, bool last)
    {
        var tag = node.Tag;
        if (string.IsNullOrEmpty(tag)) return false;
        if (node.Parent is not UiElement parent) return true;

        var found = false;
        foreach (var child in parent.InternalChildren)
        {
            if (child is not UiElement sibling || !string.Equals(sibling.Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
            if (ReferenceEquals(sibling, node)) { found = true; continue; }
            if ((!found && first) || (found && last)) return false;
        }
        return found;
    }

    private static string[] SplitList(string text)
    {
        var result = SplitTopLevel(text, ',').Select(TrimCssWhitespace).ToArray();
        if (result.Any(item => item.Length == 0)) throw Unsupported(text);
        return result;
    }

    private static void AppendInnerBranch(List<SelectorTest> tests, SelectorBranch branch)
    {
        for (var partIndex = 0; partIndex < branch.Parts.Count; partIndex++)
        {
            var part = branch.Parts[partIndex];
            if (partIndex != 0) tests.Add(new(LogicalRelation(part.RelationToPrevious)));
            tests.AddRange(part.Tests);
        }
    }

    private static bool TrySplitNthOfArgument(string argument, out string formula, out string filter)
    {
        formula = argument;
        filter = string.Empty;
        var delimiters = new List<char>();
        for (var start = 0; start < argument.Length; start++)
        {
            if (argument[start] == '\\') { SkipCssEscape(argument, ref start, inString: false); continue; }
            if (argument[start] == '/' && start + 1 < argument.Length && argument[start + 1] == '*') { SkipComment(argument, ref start); continue; }
            if (argument[start] is '\'' or '"') { SkipString(argument, ref start); continue; }
            if (IsOpeningDelimiter(argument[start])) { delimiters.Add(argument[start]); continue; }
            if (IsClosingDelimiter(argument[start])) { delimiters.RemoveAt(delimiters.Count - 1); continue; }
            if (delimiters.Count != 0) continue;
            if (!IsNthWhitespace(argument[start])) continue;
            var identifierStart = start;
            while (identifierStart < argument.Length && IsNthWhitespace(argument[identifierStart])) identifierStart++;
            if (identifierStart == argument.Length) break;
            var identifierEnd = identifierStart;
            string identifier;
            try { identifier = ReadIdent(argument, ref identifierEnd); }
            catch (FormatException) { continue; }
            if (!identifier.Equals("of", StringComparison.OrdinalIgnoreCase) ||
                identifierEnd < argument.Length && (IsIdentCharacter(argument[identifierEnd]) || argument[identifierEnd] == '\\')) continue;
            var candidateFormula = TrimCssWhitespace(argument[..start]);
            formula = candidateFormula;
            filter = TrimCssWhitespace(argument[identifierEnd..]);
            return true;
        }
        return false;
    }
    private static string[] SplitLogicalAlternatives(string argument, string selectorText, bool forgiving)
    {
        var result = SplitTopLevel(argument, ',').Select(TrimCssWhitespace).ToArray();
        if (!forgiving && result.Any(item => item.Length == 0)) throw Unsupported(selectorText);
        return result;
    }

    private static string[] SplitTopLevel(string text, char separator)
    {
        var result = new List<string>(); var start = 0; var stack = new List<char>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\') { SkipCssEscape(text, ref i, inString: false); continue; }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*') { SkipComment(text, ref i); continue; }
            if (text[i] is '\'' or '"') { SkipString(text, ref i); continue; }
            if (IsOpeningDelimiter(text[i])) { stack.Add(text[i]); continue; }
            if (IsClosingDelimiter(text[i])) { stack.RemoveAt(stack.Count - 1); continue; }
            if (text[i] == separator && stack.Count == 0) { result.Add(text[start..i]); start = i + 1; }
        }
        result.Add(text[start..]);
        return result.ToArray();
    }

    private static void ValidateFraming(string text)
    {
        var stack = new List<char>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\') { SkipCssEscape(text, ref i, inString: false); continue; }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*') { SkipComment(text, ref i); continue; }
            if (text[i] is '\'' or '"') { SkipString(text, ref i); continue; }
            if (IsOpeningDelimiter(text[i])) { stack.Add(text[i]); continue; }
            if (IsClosingDelimiter(text[i]))
            {
                if (stack.Count == 0 || !MatchesDelimiter(stack[^1], text[i])) throw FramingError(text);
                stack.RemoveAt(stack.Count - 1);
            }
        }
        if (stack.Count != 0) throw FramingError(text);
    }

    private static void SkipCssEscape(string text, ref int index, bool inString)
    {
        index++;
        if (index >= text.Length) throw FramingError(text);
        if (text[index] is '\r' or '\n' or '\f')
        {
            if (!inString) throw FramingError(text);
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            return;
        }
        if (IsHex(text[index]))
        {
            var digits = 0;
            while (index < text.Length && digits < 6 && IsHex(text[index])) { index++; digits++; }
            if (index < text.Length && IsCssWhitespace(text[index]))
            {
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                return;
            }
            index--;
            return;
        }
    }

    private static void SkipComment(string text, ref int index)
    {
        var end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
        if (end < 0) throw FramingError(text);
        index = end + 1;
    }

    private static void SkipString(string text, ref int index)
    {
        var quote = text[index];
        for (index++; index < text.Length; index++)
        {
            if (text[index] == quote) return;
            if (text[index] is '\r' or '\n' or '\f') throw FramingError(text);
            if (text[index] == '\\') SkipCssEscape(text, ref index, inString: true);
        }
        throw FramingError(text);
    }

    private static int FindMatchingClose(string text, int openIndex)
    {
        var stack = new List<char> { text[openIndex] };
        for (var i = openIndex + 1; i < text.Length; i++)
        {
            if (text[i] == '\\') { SkipCssEscape(text, ref i, inString: false); continue; }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*') { SkipComment(text, ref i); continue; }
            if (text[i] is '\'' or '"') { SkipString(text, ref i); continue; }
            if (IsOpeningDelimiter(text[i])) { stack.Add(text[i]); continue; }
            if (IsClosingDelimiter(text[i]))
            {
                stack.RemoveAt(stack.Count - 1);
                if (stack.Count == 0) return i;
            }
        }
        throw FramingError(text);
    }

    private static string TrimCssWhitespace(string value)
    {
        var start = 0; var end = value.Length;
        while (start < end && IsNthWhitespace(value[start])) start++;
        while (end > start && IsNthWhitespace(value[end - 1])) end--;
        return value[start..end];
    }

    private static SelectorTest ReadAttributeSelector(string text, ref int index)
    {
        index++;
        SkipAttributeTrivia(text, ref index);
        var name = ReadAttributeIdent(text, ref index);
        var isId = AsciiEquals(name, "id");
        var isClass = AsciiEquals(name, "class");
        if (!isId && !isClass) throw Unsupported(text);
        SkipAttributeTrivia(text, ref index);
        if (index < text.Length && text[index] == ']')
        {
            if (!isId) throw Unsupported(text);
            index++;
            return new(SelectorTestKind.IdPresent);
        }

        AttributeOperator op;
        if (index < text.Length && text[index] == '=') { op = AttributeOperator.Equals; index++; }
        else if (index < text.Length && (text[index] is '~' or '|' or '^' or '$' or '*'))
        {
            op = text[index] switch
            {
                '~' => AttributeOperator.Includes,
                '|' => AttributeOperator.DashMatch,
                '^' => AttributeOperator.Prefix,
                '$' => AttributeOperator.Suffix,
                '*' => AttributeOperator.Substring,
                _ => throw Unsupported(text)
            };
            index++;
            SkipAttributeComments(text, ref index);
            if (index >= text.Length || text[index++] != '=') throw Unsupported(text);
        }
        else throw Unsupported(text);
        if (isClass && op != AttributeOperator.Includes) throw Unsupported(text);
        SkipAttributeTrivia(text, ref index);
        var quoted = index < text.Length && text[index] is '\'' or '"';
        var value = quoted ? ReadAttributeString(text, ref index) : ReadAttributeIdent(text, ref index);
        var hadSeparator = quoted;
        var beforeTrivia = index;
        SkipAttributeTrivia(text, ref index);
        hadSeparator |= index != beforeTrivia;
        var ignoreCase = false;
        if (index < text.Length && text[index] != ']')
        {
            if (!hadSeparator) throw Unsupported(text);
            var flag = ReadAttributeIdent(text, ref index);
            if (AsciiEquals(flag, "i")) ignoreCase = true;
            else if (!AsciiEquals(flag, "s")) throw Unsupported(text);
            SkipAttributeTrivia(text, ref index);
        }
        if (index >= text.Length || text[index++] != ']') throw Unsupported(text);

        var kind = isClass ? ignoreCase ? SelectorTestKind.ClassIncludesAsciiIgnoreCase : SelectorTestKind.ClassIncludes : (op, ignoreCase) switch
        {
            (AttributeOperator.Equals, false) => SelectorTestKind.IdEquals,
            (AttributeOperator.Equals, true) => SelectorTestKind.IdEqualsAsciiIgnoreCase,
            (AttributeOperator.Includes, false) => SelectorTestKind.IdIncludes,
            (AttributeOperator.Includes, true) => SelectorTestKind.IdIncludesAsciiIgnoreCase,
            (AttributeOperator.DashMatch, false) => SelectorTestKind.IdDashMatch,
            (AttributeOperator.DashMatch, true) => SelectorTestKind.IdDashMatchAsciiIgnoreCase,
            (AttributeOperator.Prefix, false) => SelectorTestKind.IdPrefix,
            (AttributeOperator.Prefix, true) => SelectorTestKind.IdPrefixAsciiIgnoreCase,
            (AttributeOperator.Suffix, false) => SelectorTestKind.IdSuffix,
            (AttributeOperator.Suffix, true) => SelectorTestKind.IdSuffixAsciiIgnoreCase,
            (AttributeOperator.Substring, false) => SelectorTestKind.IdSubstring,
            _ => SelectorTestKind.IdSubstringAsciiIgnoreCase
        };
        return new(kind, value);
    }

    private static void SkipAttributeTrivia(string text, ref int index)
    {
        while (index < text.Length)
        {
            if (IsCssWhitespace(text[index])) { index++; continue; }
            if (text[index] == '/' && index + 1 < text.Length && text[index + 1] == '*') { SkipComment(text, ref index); index++; continue; }
            break;
        }
    }

    private static void SkipAttributeComments(string text, ref int index)
    {
        while (index + 1 < text.Length && text[index] == '/' && text[index + 1] == '*')
        {
            SkipComment(text, ref index);
            index++;
        }
    }

    private static string ReadAttributeIdent(string text, ref int index)
    {
        var start = index;
        if (index >= text.Length || !IsAttributeIdentStart(text, index)) throw Unsupported(text);
        if (text[index] == '-')
        {
            index++;
            if (index < text.Length && text[index] == '-') index++;
            else if (index >= text.Length || !IsAttributeNameStart(text, index) && !IsAttributeEscapeStart(text, index)) throw Unsupported(text);
        }
        while (index < text.Length)
        {
            if (IsAttributeNameCharacter(text, index, out var scalarLength)) { index += scalarLength; continue; }
            if (text[index] == '\\' && index + 1 < text.Length && text[index + 1] is not ('\r' or '\n' or '\f'))
            {
                SkipAttributeEscape(text, ref index, inString: false, out _);
                continue;
            }
            break;
        }
        return DecodeAttributeToken(text, start, index);
    }

    private static bool IsAttributeIdentStart(string text, int index) => text[index] == '-' || IsAttributeEscapeStart(text, index) || IsAttributeNameStart(text, index);
    private static bool IsAttributeEscapeStart(string text, int index) => text[index] == '\\' && index + 1 < text.Length && text[index + 1] is not ('\r' or '\n' or '\f');

    private static bool IsAttributeNameCharacter(string text, int index, out int scalarLength)
    {
        var scalar = ReadAttributeScalar(text, index, out scalarLength);
        return IsAttributeNameStartScalar(scalar) || scalar is >= '0' and <= '9' or '-';
    }

    private static bool IsAttributeNameStart(string text, int index) => IsAttributeNameStartScalar(ReadAttributeScalar(text, index, out _));

    private static bool IsAttributeNameStartScalar(int scalar) =>
        scalar is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or
        0x00b7 or >= 0x00c0 and <= 0x00d6 or >= 0x00d8 and <= 0x00f6 or >= 0x00f8 and <= 0x037d or
        >= 0x037f and <= 0x1fff or >= 0x200c and <= 0x200d or >= 0x203f and <= 0x2040 or
        >= 0x2070 and <= 0x218f or >= 0x2c00 and <= 0x2fef or >= 0x3001 and <= 0xd7ff or
        >= 0xf900 and <= 0xfdcf or >= 0xfdf0 and <= 0xfffd or >= 0x10000 and <= 0x10ffff;

    private static int ReadAttributeScalar(string text, int index, out int length)
    {
        var first = text[index];
        if (first == '\0' || char.IsLowSurrogate(first)) { length = 1; return 0xfffd; }
        if (char.IsHighSurrogate(first))
        {
            if (index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                length = 2;
                return char.ConvertToUtf32(first, text[index + 1]);
            }
            length = 1;
            return 0xfffd;
        }
        length = 1;
        return first;
    }

    private static string DecodeAttributeToken(string text, int start, int end)
    {
        var result = new System.Text.StringBuilder(end - start);
        for (var i = start; i < end;)
        {
            if (text[i] == '\\') { SkipAttributeEscape(text, ref i, inString: false, out var escaped); result.Append(escaped); }
            else AppendPreprocessedCodeUnit(text, ref i, result);
        }
        return result.ToString();
    }

    private static string ReadAttributeString(string text, ref int index)
    {
        var quote = text[index++];
        var result = new System.Text.StringBuilder();
        while (index < text.Length)
        {
            if (text[index] == quote) { index++; return result.ToString(); }
            if (text[index] is '\r' or '\n' or '\f') throw Unsupported(text);
            if (text[index] == '\\')
            {
                if (index + 1 < text.Length && text[index + 1] is '\r' or '\n' or '\f')
                {
                    index++;
                    if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                    index++;
                    continue;
                }
                SkipAttributeEscape(text, ref index, inString: true, out var escaped);
                result.Append(escaped);
                continue;
            }
            AppendPreprocessedCodeUnit(text, ref index, result);
        }
        throw Unsupported(text);
    }

    private static void AppendPreprocessedCodeUnit(string text, ref int index, System.Text.StringBuilder result)
    {
        var c = text[index++];
        if (c == '\0' || char.IsLowSurrogate(c)) { result.Append('\uFFFD'); return; }
        if (char.IsHighSurrogate(c))
        {
            if (index < text.Length && char.IsLowSurrogate(text[index])) { result.Append(c); result.Append(text[index++]); }
            else result.Append('\uFFFD');
            return;
        }
        result.Append(c);
    }

    private static void SkipAttributeEscape(string text, ref int index, bool inString, out string decoded)
    {
        index++;
        if (index >= text.Length) throw Unsupported(text);
        if (text[index] is '\r' or '\n' or '\f')
        {
            if (!inString) throw Unsupported(text);
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            index++;
            decoded = string.Empty;
            return;
        }
        if (!IsHex(text[index]))
        {
            var b = new System.Text.StringBuilder(2);
            AppendPreprocessedCodeUnit(text, ref index, b);
            decoded = b.ToString();
            return;
        }
        var scalar = 0; var count = 0;
        while (index < text.Length && count < 6 && IsHex(text[index])) { scalar = scalar * 16 + HexValue(text[index++]); count++; }
        if (index < text.Length && IsCssWhitespace(text[index]))
        {
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index += 2;
            else index++;
        }
        if (scalar == 0 || scalar > 0x10ffff || scalar is >= 0xd800 and <= 0xdfff) scalar = 0xfffd;
        decoded = char.ConvertFromUtf32(scalar);
    }

    private static bool AsciiEquals(string value, string ascii)
    {
        if (value.Length != ascii.Length) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is >= 'A' and <= 'Z') c = (char)(c + ('a' - 'A'));
            if (c != ascii[i]) return false;
        }
        return true;
    }

    private static SelectorBranch ParseBranch(string text, int logicalDepth = 0, bool strictFiltered = false)
    {
        var parts = new List<SelectorPart>(); var tests = new List<SelectorTest>();
        var ids = 0; var classes = 0; var tags = 0; var i = 0; var pending = SelectorRelation.None; var needCompound = true;
        while (i < text.Length)
        {
            if (IsNthWhitespace(text[i]))
            {
                while (i < text.Length && IsNthWhitespace(text[i])) i++;
                if (i < text.Length && text[i] is not ('>' or '+' or '~')) { Finish(); pending = SelectorRelation.Descendant; needCompound = true; }
                continue;
            }
            if (text[i] is '>' or '+' or '~')
            {
                if (needCompound) throw Unsupported(text);
                var relation = text[i++] switch { '>' => SelectorRelation.Child, '+' => SelectorRelation.AdjacentSibling, '~' => SelectorRelation.SubsequentSibling, _ => throw Unsupported(text) };
                Finish(); while (i < text.Length && IsNthWhitespace(text[i])) i++;
                pending = relation; needCompound = true; continue;
            }
            if (text[i] == '*') { if (tests.Count != 0) throw Unsupported(text); tests.Add(new(SelectorTestKind.Universal)); i++; needCompound = false; continue; }
            if (text[i] is '#' or '.')
            {
                var marker = text[i++]; var value = ReadIdent(text, ref i); if (marker == '#') { tests.Add(new(SelectorTestKind.Id, value)); ids++; } else { tests.Add(new(SelectorTestKind.Class, value)); classes++; }
                needCompound = false; continue;
            }
            if (text[i] == '[')
            {
                tests.Add(ReadAttributeSelector(text, ref i));
                classes++;
                needCompound = false; continue;
            }
            if (text[i] == ':')
            {
                i++; var name = ReadIdent(text, ref i);
                if (name.Equals("not", StringComparison.OrdinalIgnoreCase) || name.Equals("is", StringComparison.OrdinalIgnoreCase) || name.Equals("where", StringComparison.OrdinalIgnoreCase))
                {
                    if (i >= text.Length || text[i] != '(') throw Unsupported(text);
                    if (logicalDepth >= MaximumLogicalGroupDepth) throw new SelectorFatalException($"Logical selector nesting exceeds {MaximumLogicalGroupDepth} groups.");
                    var open = i;
                    var close = FindMatchingClose(text, open);
                    var argument = text[(open + 1)..close];
                    i = close + 1;
                    var isNot = name.Equals("not", StringComparison.OrdinalIgnoreCase);
                    var isWhere = name.Equals("where", StringComparison.OrdinalIgnoreCase);
                    var forgiving = !isNot && !strictFiltered;
                    var alternatives = SplitLogicalAlternatives(argument, text, forgiving);
                    var startKind = isNot ? SelectorTestKind.NotStart : isWhere ? SelectorTestKind.WhereStart : SelectorTestKind.IsStart;
                    tests.Add(new(startKind));
                    var alternativeSpecificities = new List<Specificity>();
                    foreach (var alternative in alternatives)
                    {
                        if (alternative.Length == 0) continue;
                        SelectorBranch inner;
                        try
                        {
                            inner = ParseBranch(alternative, logicalDepth + 1, strictFiltered);
                        }
                        catch (FormatException error) when (forgiving && error is not SelectorFatalException)
                        { continue; }
                        if (alternativeSpecificities.Count != 0) tests.Add(new(GroupBranch(startKind)));
                        for (var partIndex = 0; partIndex < inner.Parts.Count; partIndex++)
                        {
                            var part = inner.Parts[partIndex];
                            if (partIndex != 0) tests.Add(new(LogicalRelation(part.RelationToPrevious)));
                            tests.AddRange(part.Tests);
                        }
                        alternativeSpecificities.Add(inner.Specificity);
                    }
                    if (alternativeSpecificities.Count == 0)
                    {
                        // Reuse the existing negated-universal markers for a group that can never match.
                        tests[^1] = new(SelectorTestKind.NotStart);
                        tests.Add(new(SelectorTestKind.Universal));
                        tests.Add(new(SelectorTestKind.NotEnd));
                        needCompound = false; continue;
                    }
                    tests.Add(new(GroupEnd(startKind)));
                    var maximum = alternativeSpecificities.Max();
                    if (!isWhere) { ids += maximum.Ids; classes += maximum.ClassesAndStates; tags += maximum.Tags; }
                    needCompound = false; continue;
                }
                if (name.Equals("nth-child", StringComparison.OrdinalIgnoreCase) || name.Equals("nth-last-child", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("nth-of-type", StringComparison.OrdinalIgnoreCase) || name.Equals("nth-last-of-type", StringComparison.OrdinalIgnoreCase))
                {
                    if (i >= text.Length || text[i] != '(') throw Unsupported(text);
                    var open = i;
                    var close = FindMatchingClose(text, open);
                    var argument = text[(open + 1)..close];
                    i = close + 1;
                    var nthName = name.ToLowerInvariant();
                    var isChild = nthName is "nth-child" or "nth-last-child";
                    var formula = argument;
                    var filter = string.Empty;
                    var hasFilter = isChild && TrySplitNthOfArgument(argument, out formula, out filter);
                    int a;
                    int b;
                    if (hasFilter)
                    {
                        try
                        {
                            if (!isChild || filter.Length == 0) throw Unsupported(text);
                            (a, b) = ParseNthArgument(formula);
                        }
                        catch (FormatException error) when (error is not SelectorFatalException)
                        { throw new SelectorFatalException(error.Message); }
                    }
                    else (a, b) = ParseNthArgument(argument);
                    if (hasFilter)
                    {
                        if (logicalDepth >= MaximumLogicalGroupDepth) throw new SelectorFatalException($"Logical selector nesting exceeds {MaximumLogicalGroupDepth} groups.");
                        string[] alternatives;
                        try { alternatives = SplitLogicalAlternatives(filter, text, forgiving: false); }
                        catch (FormatException error) when (error is not SelectorFatalException)
                        { throw new SelectorFatalException(error.Message); }
                        var startKind = nthName == "nth-child" ? SelectorTestKind.NthChildOfStart : SelectorTestKind.NthLastChildOfStart;
                        tests.Add(new(startKind, FormatNthValue(a, b)));
                        var specificities = new List<Specificity>();
                        foreach (var alternative in alternatives)
                        {
                            SelectorBranch inner;
                            try { inner = ParseBranch(alternative, logicalDepth + 1, strictFiltered: true); }
                            catch (FormatException error) when (error is not SelectorFatalException)
                            { throw new SelectorFatalException(error.Message); }
                            if (specificities.Count != 0) tests.Add(new(SelectorTestKind.NthOfBranch));
                            AppendInnerBranch(tests, inner);
                            specificities.Add(inner.Specificity);
                        }
                        tests.Add(new(SelectorTestKind.NthOfEnd));
                        var maximum = specificities.Max();
                        ids += maximum.Ids; classes += 1 + maximum.ClassesAndStates; tags += maximum.Tags;
                    }
                    else
                    {
                        var nthKind = nthName switch
                        {
                            "nth-child" => SelectorTestKind.NthChild,
                            "nth-last-child" => SelectorTestKind.NthLastChild,
                            "nth-of-type" => SelectorTestKind.NthOfType,
                            _ => SelectorTestKind.NthLastOfType
                        };
                        tests.Add(new(nthKind, FormatNthValue(a, b)));
                        classes++;
                    }
                    needCompound = false; continue;
                }
                var kind = name.ToLowerInvariant() switch { "root" => SelectorTestKind.Root, "hover" => SelectorTestKind.Hover, "active" => SelectorTestKind.Active, "focus" => SelectorTestKind.Focus, "focus-visible" => SelectorTestKind.FocusVisible, "focus-within" => SelectorTestKind.FocusWithin, "placeholder-shown" => SelectorTestKind.PlaceholderShown, "enabled" => SelectorTestKind.Enabled, "disabled" => SelectorTestKind.Disabled, "checked" => SelectorTestKind.Checked, "indeterminate" => SelectorTestKind.Indeterminate, "read-only" => SelectorTestKind.ReadOnly, "read-write" => SelectorTestKind.ReadWrite, "first-child" => SelectorTestKind.FirstChild, "last-child" => SelectorTestKind.LastChild, "only-child" => SelectorTestKind.OnlyChild, "first-of-type" => SelectorTestKind.FirstOfType, "last-of-type" => SelectorTestKind.LastOfType, "only-of-type" => SelectorTestKind.OnlyOfType, _ => throw Unsupported(text) };
                tests.Add(new(kind)); classes++; needCompound = false; continue;
            }
            if (IsIdentStart(text[i]))
            {
                if (tests.Count != 0) throw Unsupported(text);
                tests.Add(new(SelectorTestKind.Tag, ReadIdent(text, ref i))); tags++; needCompound = false; continue;
            }
            throw Unsupported(text);
        }
        if (needCompound) throw Unsupported(text);
        Finish();
        return new SelectorBranch(parts, new(ids, classes, tags));

        void Finish()
        {
            if (tests.Count == 0) { if (parts.Count != 0) throw Unsupported(text); return; }
            parts.Add(new SelectorPart(tests.ToArray(), parts.Count == 0 ? SelectorRelation.None : pending));
            tests = new List<SelectorTest>();
        }
    }

    private static (int A, int B) ParseNthArgument(string argument)
    {
        var start = 0; var end = argument.Length;
        while (start < end && IsNthWhitespace(argument[start])) start++;
        while (end > start && IsNthWhitespace(argument[end - 1])) end--;
        if (start == end) throw Unsupported(argument);
        var value = argument[start..end];
        if (value.Equals("odd", StringComparison.OrdinalIgnoreCase)) return (2, 1);
        if (value.Equals("even", StringComparison.OrdinalIgnoreCase)) return (2, 0);

        var nIndex = -1;
        for (var i = 0; i < value.Length; i++)
            if (value[i] is 'n' or 'N') { if (nIndex >= 0) throw Unsupported(argument); nIndex = i; }
        if (nIndex < 0)
        {
            if (!TryParseSignedNthInteger(value, out var integer)) throw Unsupported(argument);
            return (0, integer);
        }

        var coefficientText = value[..nIndex];
        int a;
        if (coefficientText.Length == 0 || coefficientText == "+") a = 1;
        else if (coefficientText == "-") a = -1;
        else if (!TryParseSignedNthInteger(coefficientText, out a)) throw Unsupported(argument);

        var remainder = value[(nIndex + 1)..];
        var index = 0;
        while (index < remainder.Length && IsNthWhitespace(remainder[index])) index++;
        if (index == remainder.Length) return (a, 0);
        var sign = remainder[index++];
        if (sign is not ('+' or '-')) throw Unsupported(argument);
        while (index < remainder.Length && IsNthWhitespace(remainder[index])) index++;
        var digitStart = index;
        while (index < remainder.Length && remainder[index] is >= '0' and <= '9') index++;
        if (digitStart == index || index != remainder.Length || !TryParseMagnitude(remainder.AsSpan(digitStart, index - digitStart), sign == '-', out var b))
            throw Unsupported(argument);
        return (a, b);
    }

    private static bool TryParseSignedNthInteger(string value, out int result)
    {
        result = 0;
        if (value.Length == 0) return false;
        var negative = value[0] == '-';
        var offset = value[0] is '+' or '-' ? 1 : 0;
        if (offset == value.Length) return false;
        for (var i = offset; i < value.Length; i++) if (value[i] is < '0' or > '9') return false;
        return TryParseMagnitude(value.AsSpan(offset), negative, out result);
    }

    private static bool TryParseMagnitude(ReadOnlySpan<char> digits, bool negative, out int result)
    {
        result = 0;
        ulong magnitude = 0;
        var limit = negative ? 2147483648UL : int.MaxValue;
        foreach (var digit in digits)
        {
            if (digit is < '0' or > '9') return false;
            var value = (uint)(digit - '0');
            if (magnitude > (limit - value) / 10) return false;
            magnitude = magnitude * 10 + value;
        }
        if (negative)
        {
            result = magnitude == 2147483648UL ? int.MinValue : -(int)magnitude;
        }
        else
        {
            result = (int)magnitude;
        }
        return true;
    }

    private static bool IsNthWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';

    private static string ReadIdent(string text, ref int index)
    {
        var value = new System.Text.StringBuilder();
        while (index < text.Length)
        {
            if (text[index] == '\\') { value.Append(ReadEscape(text, ref index)); continue; }
            if (!IsIdentCharacter(text[index])) break;
            value.Append(text[index++]);
        }
        var canonical = value.ToString();
        var canonicalIndex = 0;
        if (canonical.Length == 0 || ReadCanonicalIdent(canonical, ref canonicalIndex) != canonical || canonicalIndex != canonical.Length)
            throw Unsupported(text);
        return canonical;
    }

    private static string ReadCanonicalIdent(string text, ref int index)
    {
        var start = index;
        while (index < text.Length && IsIdentCharacter(text[index])) index++;
        if (start == index) throw Unsupported(text);
        var first = text[start];
        if (!(char.IsLetter(first) || first == '_' || first == '-' && index > start + 1 &&
              (char.IsLetter(text[start + 1]) || text[start + 1] is '-' or '_')))
            throw Unsupported(text);
        return text[start..index];
    }

    private static char ReadEscape(string text, ref int index)
    {
        index++;
        if (index >= text.Length || text[index] is '\r' or '\n' or '\f') throw Unsupported(text);
        int value;
        if (IsHex(text[index]))
        {
            value = 0; var digits = 0;
            while (index < text.Length && digits < 6 && IsHex(text[index]))
            {
                value = value * 16 + HexValue(text[index++]); digits++;
            }
            if (value > 0x7f || !IsAsciiIdentCharacter((char)value)) throw Unsupported(text);
            if (index < text.Length && IsCssWhitespace(text[index]))
            {
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index += 2;
                else index++;
            }
            return (char)value;
        }

        value = text[index++];
        if (value > 0x7f || !IsAsciiIdentCharacter((char)value)) throw Unsupported(text);
        return (char)value;
    }

    private static bool IsIdentCharacter(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';
    private static bool IsAsciiIdentCharacter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_';
    private static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';
    private static int HexValue(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'F' ? c - 'A' + 10 : c - 'a' + 10;
    private static bool IsCssWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';
    private static bool IsOpeningDelimiter(char c) => c is '(' or '[' or '{';
    private static bool IsClosingDelimiter(char c) => c is ')' or ']' or '}';
    private static bool MatchesDelimiter(char open, char close) => (open, close) is ('(', ')') or ('[', ']') or ('{', '}');
    private static bool IsIdentStart(char c) => char.IsLetter(c) || c is '_' or '-' or '\\';
    private static FormatException Unsupported(string selector) => new($"Unsupported or invalid selector: '{selector}'.");
    private static SelectorFatalException FramingError(string selector) => new($"Malformed selector framing in '{selector}'.");
}

/// <summary>The parsed style sheet and non-fatal warnings returned by permissive parsing.</summary>
/// <param name="StyleSheet">The rules that were accepted.</param>
/// <param name="Warnings">Selector or declaration problems omitted in permissive mode.</param>
public sealed record SelectorParseResult(StyleSheet StyleSheet, IReadOnlyList<string> Warnings);

/// <summary>Parses selector/declaration pairs into typed style rules.</summary>
/// <remarks>This parser handles selectors and already-created declarations; it does not parse CSS declaration text.</remarks>
public static class StyleSheetParser
{
    /// <summary>Parses rules, either rejecting invalid entries or returning warnings for omitted entries.</summary>
    /// <param name="rules">Selector text and supported typed declarations.</param>
    /// <param name="strict">When true, an invalid selector or declaration throws; otherwise that rule or declaration is omitted with a warning.</param>
    /// <returns>The accepted style sheet and any permissive-mode warnings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> is null.</exception>
    /// <exception cref="ArgumentException">Strict mode encounters null or unsupported declarations.</exception>
    /// <exception cref="FormatException">Strict mode encounters malformed or unsupported selector syntax.</exception>
    public static SelectorParseResult Parse(IEnumerable<(string Selector, IReadOnlyList<object> Declarations)> rules, bool strict = true)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var parsed = new List<StyleRule>(); var warnings = new List<string>();
        foreach (var (selector, declarations) in rules)
        {
            Selector? compiledSelector = null;
            try
            {
                compiledSelector = Selector.Parse(selector);
            }
            catch (Exception error) when (error is FormatException or ArgumentException)
            { if (strict) throw; warnings.Add(error.Message); }
            if (compiledSelector is null) continue;

            if (declarations is null)
            {
                var warning = $"Declarations for selector '{selector}' were omitted because the list is null.";
                if (strict) throw new ArgumentException(warning, nameof(rules));
                warnings.Add(warning);
                continue;
            }

            var validDeclarations = new List<object>();
            foreach (var declaration in declarations)
            {
                if (declaration is IStyleDeclaration) validDeclarations.Add(declaration);
                else
                {
                    var warning = $"An unsupported declaration in selector '{selector}' was omitted.";
                    if (strict) throw new ArgumentException(warning, nameof(rules));
                    warnings.Add(warning);
                }
            }
            parsed.Add(new StyleRule(selector, compiledSelector, validDeclarations));
        }
        return new(new StyleSheet(parsed), warnings.AsReadOnly());
    }
}
