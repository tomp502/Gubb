using System.Globalization;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Html;

internal sealed class CssCompiler
{
    internal abstract record StyleSource;
    internal sealed record InlineStyleSource(int ContentOffset, string Text) : StyleSource;
    internal sealed record LinkedStyleSource(string Identity, int HrefOffset) : StyleSource;

    internal static bool ValidIdentity(string value)
    {
        if (value.Length is < 1 or > 256 || value[0] == '/' || value[^1] == '/') return false;
        foreach (var segment in value.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..") return false;
            foreach (char c in segment) if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.' or '-')) return false;
        }
        return true;
    }

    private sealed class CssDeclarationRejectionException(string message) : Exception(message);
    private sealed record AnimationUse(AnimationRequest? Request, string File, int Line, int Column);
    private sealed record AnimationRequest(string Name, double DurationSeconds, TransitionEasing Easing);
    private sealed record CssStyleSheetInput(string Identity, string DiagnosticPath, string Text);
    private sealed record CssCommentGap(int Start, int End, int CleanedBoundary);
    private readonly record struct CssRawAtomExtent(int OwnerId, int Start, int End, CssRawAtomKind Kind);
    private readonly record struct CssEscapeExtent(int OwnerId, int Start, int End, bool IsHex, int TerminatorStart, int TerminatorEnd);
    private sealed record CssTextView(string Text, string UnrepairedText, int[] OriginalOffsets, int[] OutputOwners,
        IReadOnlyList<CssCommentGap> Comments, IReadOnlyList<CssRawAtomExtent> RawAtoms, bool HasNonCssWhitespace);

    private const int MaxRules = 256, MaxSourceRules = 256;
    private readonly string? documentIdentity;
    private readonly Dictionary<string, string>? catalogue;
    private readonly RelativeCssSource? relativeCssSource;
    private readonly List<HtmlCompilationWarning>? warningCollector;
    private readonly List<CompiledSourceLocation>? locations;
    private readonly List<CompiledStyleRule> rules = [];
    private readonly Dictionary<string, (RgbaColor From, RgbaColor To)> keyframes = new(StringComparer.Ordinal);
    private readonly Dictionary<CompiledStyleValue, AnimationUse> animationUses = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int[]> sourceLineStarts = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> activeImports = new(StringComparer.Ordinal);
    private readonly List<string> importChain = [];
    private string activeSource;
    private string activeFile;
    private string? activeIdentity;
    private string? activeIncludeSite;
    private int importOccurrences, linkedStyleOccurrences, importedDepth, expandedCssUnits;
    private int sourceRuleCount;
    private int mediaCount;
    private int? activeInlineAttributeOffset;
    private int[]? activeInlineSourceOffsets;
    private int activeInlineRawLength;
    private int relativeCssReferenceCount;

    internal CssCompiler(string source, string file, string? documentIdentity,
        Dictionary<string, string>? catalogue, List<HtmlCompilationWarning>? warningCollector,
        RelativeCssSource? relativeCssSource, List<CompiledSourceLocation>? locations, int[]? initialSourceLineStarts = null)
    {
        this.documentIdentity = documentIdentity;
        this.catalogue = catalogue;
        this.warningCollector = warningCollector;
        this.relativeCssSource = relativeCssSource;
        this.locations = locations;
        activeSource = source;
        activeFile = documentIdentity ?? file;
        activeIdentity = documentIdentity;
        if (initialSourceLineStarts is not null) sourceLineStarts[source] = initialSourceLineStarts;
    }

    internal IReadOnlyList<CompiledStyleRule> Rules => rules;
    internal int RelativeCssReferenceCount => relativeCssReferenceCount;

    internal void AppendImplicitRule(Selector selector, string selectorText, IReadOnlyList<CompiledStyleValue> declarations,
        int ruleOffset, IReadOnlyList<int> declarationOffsets, string sourceText, string sourceFile)
    {
        if (locations is not null && declarations.Count != declarationOffsets.Count)
            throw new ArgumentException("Each implicit declaration requires a source location.", nameof(declarationOffsets));
        if (++sourceRuleCount > MaxSourceRules) Fail(ruleOffset, "The document exceeds 256 CSS source rules.");
        if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
        int index = rules.Count;
        rules.Add(new CompiledStyleRule(selector, declarations, selectorText));
        if (locations is null) return;
        string oldSource = activeSource, oldFile = activeFile;
        activeSource = sourceText;
        activeFile = sourceFile;
        try
        {
            AddSourceLocation(CompiledSourceRecordKind.Rule, index, 0, ruleOffset);
            for (int i = 0; i < declarationOffsets.Count; i++)
                AddSourceLocation(CompiledSourceRecordKind.RuleDeclaration, index, i, declarationOffsets[i]);
        }
        finally { activeSource = oldSource; activeFile = oldFile; }
    }

    internal IReadOnlyList<CompiledStyleRule>? WrapperDefaults(IReadOnlyList<FormWrapper>? used)
    {
        if (used is null)
            return null;

        var defaults = new List<CompiledStyleRule>();
        foreach (FormWrapper wrapper in used.Distinct())
        {
            int start = defaults.Count;
            if (wrapper.Description.Rules.Count > MaxRules - start)
                Fail(0, "The document exceeds 256 style rules including wrapper defaults.");

            defaults.AddRange(wrapper.Description.Rules);
            if (locations is null || wrapper.Description.SourceMap is not { } map)
                continue;

            foreach (CompiledSourceLocation item in map.Locations)
            {
                if (item.Kind is CompiledSourceRecordKind.Rule or CompiledSourceRecordKind.RuleDeclaration)
                    locations.Add(item with { OwnerIndex = start + item.OwnerIndex });
            }
        }
        return defaults;
    }

    internal void ParseStyleSources(IReadOnlyList<StyleSource> styles, IReadOnlyList<CompiledStyleRule>? precedingRules = null)
    {
        // Start at the existing rule count so new source locations identify the combined sheet.
        if (precedingRules is not null) rules.AddRange(precedingRules);

        long topLevelCssUnits = 0;
        foreach (InlineStyleSource style in styles.OfType<InlineStyleSource>()) topLevelCssUnits += style.Text.Length;
        if (topLevelCssUnits > 2_048_000)
        {
            long accumulatedCssUnits = 0;
            foreach (InlineStyleSource style in styles.OfType<InlineStyleSource>())
            {
                accumulatedCssUnits += style.Text.Length;
                if (accumulatedCssUnits > 2_048_000) Fail(style.ContentOffset, "Expanded CSS exceeds 2,048,000 characters.");
            }
        }
        expandedCssUnits = (int)topLevelCssUnits;
        foreach (StyleSource style in styles)
        {
            if (style is LinkedStyleSource linkedStyle) ParseLinkedStyle(linkedStyle);
            else ParseStyle((InlineStyleSource)style);
        }
        ResolveRuleAnimations();
    }

    internal void ValidateRetainedDeclarations(IEnumerable<CompiledStyleValue> inlineDeclarations)
    {
        var retainedDeclarations = inlineDeclarations.Concat(rules.SelectMany(rule => rule.Declarations))
            .Where(declaration => declaration.DeclarationKind is not (CompiledStyleDeclarationKind.Typed or CompiledStyleDeclarationKind.TypedSpacing)).ToArray();
        if (retainedDeclarations.Length > 4_096) Fail(0, "The document exceeds 4,096 retained custom or deferred CSS declarations.");
        if (retainedDeclarations.Where(declaration => declaration.DeclarationKind == CompiledStyleDeclarationKind.CustomProperty)
            .Select(declaration => declaration.Key).Distinct(StringComparer.Ordinal).Take(257).Count() > 256)
            Fail(0, "The document exceeds 256 distinct custom property names.");
    }

        int CssCommentEnd(string text, int start, int end, int baseOffset)
        {
            int close = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
            if (close < 0 || close + 2 > end) Fail(baseOffset + start, "Unclosed CSS comment.");
            return close + 2;
        }

    internal static int[] WinningInlineIndexes(IReadOnlyList<CompiledStyleValue> declarations)
    {
        var winners = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < declarations.Count; i++)
        {
            CompiledStyleValue current = declarations[i];
            if (!winners.TryGetValue(current.Key, out int previous) || current.Important || !declarations[previous].Important)
                winners[current.Key] = i;
        }
        return winners.Values.Order().ToArray();
    }

    internal List<CompiledStyleValue> ParseInlineDeclarations(string value, int attributeOffset, int rawLength,
        int[]? sourceOffsets, string sourceText, string sourceFile, string? identity, string? includeSite,
        out List<int>? offsets)
    {
        string oldSource = activeSource, oldFile = activeFile;
        string? oldIdentity = activeIdentity, oldIncludeSite = activeIncludeSite;
        int? oldAttributeOffset = activeInlineAttributeOffset;
        int[]? oldSourceOffsets = activeInlineSourceOffsets;
        int oldRawLength = activeInlineRawLength;
        activeSource = sourceText; activeFile = sourceFile; activeIdentity = identity; activeIncludeSite = includeSite;
        activeInlineAttributeOffset = attributeOffset;
        activeInlineSourceOffsets = sourceOffsets;
        activeInlineRawLength = rawLength;
        try
        {
            var result = ParseDeclarations(value, 0, out offsets, resolveInlineDuplicates: true);
            if (offsets is not null)
                for (int i = 0; i < offsets.Count; i++) offsets[i] = MapActiveOffset(offsets[i]);
            if (animationUses.Count == 0) return result;
            CompiledStyleValue[]? resolved = ResolveAnimationDeclarations(result);
            return resolved is null ? result : resolved.ToList();
        }
        finally
        {
            activeSource = oldSource; activeFile = oldFile; activeIdentity = oldIdentity; activeIncludeSite = oldIncludeSite;
            activeInlineAttributeOffset = oldAttributeOffset;
            activeInlineSourceOffsets = oldSourceOffsets;
            activeInlineRawLength = oldRawLength;
        }
    }

        static int ReadCssEscapedCodePoint(string text, int index, out int consumed)
        {
            int start = index;
            static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            static int Hex(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c - 'A' + 10;
            if (IsHex(text[index]))
            {
                int codePoint = 0, digits = 0;
                while (index < text.Length && digits < 6 && IsHex(text[index]))
                {
                    codePoint = codePoint * 16 + Hex(text[index++]); digits++;
                }
                if (index < text.Length && text[index] is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    char terminator = text[index++];
                    if (terminator == '\r' && index < text.Length && text[index] == '\n') index++;
                }
                consumed = index - start;
                return codePoint == 0 || codePoint is >= 0xD800 and <= 0xDFFF || codePoint > 0x10FFFF ? 0xFFFD : codePoint;
            }
            char first = text[index];
            if (char.IsHighSurrogate(first) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                consumed = 2;
                return char.ConvertToUtf32(first, text[index + 1]);
            }
            consumed = 1;
            return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
        }

        internal static bool IsLiteralClassName(string name) =>
            TryReadCssValueIdentifier(name, 0, out int end, out string decoded) && end == name.Length && decoded == name;

        private static bool TryReadCssValueIdentifier(string text, int start, out int end, out string decoded)
        {
            end = start;
            decoded = string.Empty;
            if ((uint)start >= (uint)text.Length) return false;

            static bool IsNameStart(int codePoint) => codePoint is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= 0x80;
            static bool IsName(int codePoint) => IsNameStart(codePoint) || codePoint is '-' or >= '0' and <= '9';
            static bool IsValidEscape(string source, int index) => index + 1 < source.Length && source[index + 1] is not ('\r' or '\n' or '\f');
            static int ReadRawCodePoint(string source, int index, out int length)
            {
                char first = source[index];
                if (char.IsHighSurrogate(first) && index + 1 < source.Length && char.IsLowSurrogate(source[index + 1]))
                {
                    length = 2;
                    return char.ConvertToUtf32(first, source[index + 1]);
                }
                length = 1;
                return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
            }

            bool startsWithEscape = text[start] == '\\' && IsValidEscape(text, start);
            int firstCodePoint = startsWithEscape ? 0 : ReadRawCodePoint(text, start, out _);
            bool startsIdentifier = startsWithEscape || IsNameStart(firstCodePoint);
            if (firstCodePoint == '-')
            {
                int next = start + 1;
                if (next < text.Length)
                {
                    if (text[next] == '\\') startsIdentifier = IsValidEscape(text, next);
                    else
                    {
                        int nextCodePoint = ReadRawCodePoint(text, next, out _);
                        startsIdentifier = nextCodePoint == '-' || IsNameStart(nextCodePoint);
                    }
                }
                else startsIdentifier = false;
            }
            if (!startsIdentifier) return false;

            var result = new System.Text.StringBuilder();
            int i = start;
            while (i < text.Length)
            {
                if (text[i] == '\\')
                {
                    if (!IsValidEscape(text, i)) break;
                    int codePoint = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    result.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed + 1;
                }
                else
                {
                    int codePoint = ReadRawCodePoint(text, i, out int consumed);
                    if (!IsName(codePoint)) break;
                    result.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed;
                }
            }
            end = i;
            decoded = result.ToString();
            return i > start;
        }

        private static string NormalizeEscapedKeyword(string value, params string[] keywords)
        {
            if (!value.Contains('\\') || !TryReadCssValueIdentifier(value, 0, out int end, out string decoded) || end != value.Length)
                return value;
            foreach (string keyword in keywords)
                if (EqualsAsciiIgnoreCase(decoded, keyword)) return keyword;
            return value;
        }

        private static bool EqualsAsciiIgnoreCase(string value, string keyword)
        {
            if (value.Length != keyword.Length) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c is >= 'A' and <= 'Z') c = (char)(c + ('a' - 'A'));
                if (c != keyword[i]) return false;
            }
            return true;
        }

        private static string NormalizeDirectValueKeyword(string key, string value)
        {
            string[]? keywords = key switch
            {
                "text-align" => ["left", "center", "right"],
                "overflow-wrap" => ["normal", "anywhere"],
                "object-fit" => ["contain", "cover", "fill"],
                "white-space" => ["normal", "nowrap", "pre", "pre-wrap"],
                "text-decoration" => ["none"],
                "appearance" => ["auto", "none"],
                "display" => ["inline", "block", "flex", "list-item", "none", "grid", "table", "table-header-group", "table-row-group", "table-footer-group", "table-row", "table-cell", "table-column-group", "table-column"],
                "container-type" => ["normal", "inline-size"],
                "table-layout" => ["auto", "fixed"],
                "border-collapse" => ["separate", "collapse"],
                "vertical-align" => ["baseline", "top", "middle", "bottom"],
                "visibility" => ["visible", "hidden"],
                "list-style-type" => ["disc", "decimal", "none"],
                "overflow-y" => ["visible", "auto", "clip"],
                "overflow-x" => ["visible", "auto", "clip"],
                "box-sizing" => ["content-box", "border-box"],
                "position" => ["static", "relative", "absolute"],
                "top" or "right" or "bottom" or "left" => ["auto"],
                "justify-items" => ["normal", "stretch", "start", "end", "center"],
                "justify-self" => ["auto", "normal", "stretch", "start", "end", "center"],
                "align-items" => ["stretch", "center", "flex-start", "flex-end", "baseline"],
                "align-self" => ["auto", "stretch", "center", "flex-start", "flex-end", "baseline"],
                "flex-direction" => ["row", "column", "row-reverse", "column-reverse"],
                "flex-wrap" => ["nowrap", "wrap"],
                "justify-content" => ["normal", "flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly"],
                "align-content" => ["stretch", "flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly"],
                "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" => ["none", "solid"],
                _ => null
            };
            return keywords is null ? value : NormalizeEscapedKeyword(value, keywords);
        }

        static bool TryDecodeEscapedWideKeyword(string value, out StyleKeyword keyword)
        {
            if (!value.Contains('\\')) { keyword = StyleKeyword.Value; return false; }
            return CssSelectedValueParser.TryGetStyleKeyword(
                CssSelectedValueParser.ClassifyCssWideKeyword(value), out keyword);
        }

        // One bounded lexical walk supplies original-source spans to CSS consumers.
        // A requested boundary is returned before consuming it, so callers need not
        // validate text beyond the boundary they actually use.
        int ScanCss(string text, int start, int end, string delimiters, int baseOffset, Action<int, int, bool, bool>? visit = null)
        {
            Span<char> stack = stackalloc char[128]; int depth = 0;
            int i = start;
            while (i < end)
            {
                int spanStart = i; char c = text[i]; bool top = depth == 0, comment = false;
                if (c == '/' && i + 1 < end && text[i + 1] == '*')
                {
                    i = CssCommentEnd(text, i, end, baseOffset); comment = true;
                }
                else if (c is '\'' or '"')
                {
                    char quote = c; i++;
                    while (i < end && text[i] != quote)
                    {
                        if (text[i] is '\r' or '\n' or '\f') Fail(baseOffset + i, "Unescaped newline in CSS string.");
                        if (text[i] == '\\')
                        {
                            int escapeOffset = i;
                            int escapedAt = i + 1;
                            if (escapedAt >= end) Fail(baseOffset + escapeOffset, "Trailing CSS escape.");
                            if (text[escapedAt] is '\r' or '\n' or '\f')
                            {
                                if (text[escapedAt] == '\r' && escapedAt + 1 < end && text[escapedAt + 1] == '\n') escapedAt++;
                                i = escapedAt + 1;
                                continue;
                            }
                            _ = ReadCssEscapedCodePoint(text, escapedAt, out int consumed);
                            i = escapedAt + consumed;
                            continue;
                        }
                        i++;
                    }
                    if (i >= end) Fail(baseOffset + end, "Unclosed CSS string.");
                    i++;
                }
                else if (c == '\\')
                {
                    if (i + 1 >= end) Fail(baseOffset + i, "Trailing CSS escape.");
                    if (text[i + 1] is '\r' or '\n' or '\f') Fail(baseOffset + i, "Invalid CSS escape.");
                    _ = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    i += consumed + 1;
                }
                else if (c == '!') i++;
                else if (c is '(' or '[' or '{' or ')' or ']' or '}')
                {
                    if (top && delimiters.Contains(c)) return i;
                    if (c is '(' or '[' or '{')
                    {
                        if (depth == stack.Length) Fail(baseOffset + i, "CSS nesting exceeds 128 levels.");
                        stack[depth++] = c switch { '(' => ')', '[' => ']', _ => '}' };
                    }
                    else if (depth == 0) Fail(baseOffset + i, "Unexpected CSS closing delimiter.");
                    else { if (stack[depth - 1] != c) Fail(baseOffset + i, "Mismatched CSS closing delimiter."); depth--; }
                    i++;
                }
                else
                {
                    if (top && delimiters.Contains(c)) return i;
                    i++;
                    while (i < end && text[i] is not ('/' or '\\' or '\'' or '"' or '(' or '[' or '{' or ')' or ']' or '}' or '!') && !delimiters.Contains(text[i])) i++;
                }
                visit?.Invoke(spanStart, i - spanStart, top, comment);
            }
            if (depth != 0) Fail(baseOffset + end, "Unclosed CSS delimiter.");
            return -1;
        }

        List<string> SplitCssValueComponents(string value, int declarationOffset)
        {
            const string whitespace = " \t\r\n\f";
            var components = new List<string>();
            int cursor = 0;
            while (cursor < value.Length)
            {
                while (cursor < value.Length && whitespace.Contains(value[cursor])) cursor++;
                if (cursor == value.Length) break;
                int boundary = FindCssBoundary(value, cursor, whitespace, declarationOffset);
                int componentEnd = boundary < 0 ? value.Length : boundary;
                components.Add(value[cursor..componentEnd]);
                cursor = componentEnd;
            }
            return components;
        }

        int FindCssBoundary(string text, int start, string delimiters, int baseOffset) => ScanCss(text, start, text.Length, delimiters, baseOffset);

        private enum CssRawAtomKind { Whitespace, String, Identifier, FunctionOpening, Number, Dimension, Percentage, Hash, AtKeyword, Punctuation, Cdo, Cdc, CommentOpening }

        CssTextView CreateCssTextView(string text, int offset, bool declarationValue = false)
        {
            var comments = new List<CssCommentGap>();
            bool[] removed = new bool[text.Length];
            ScanCss(text, 0, text.Length, "", offset, (start, length, _, comment) =>
            {
                if (!comment) return;
                for (int i = start; i < start + length; i++) removed[i] = true;
                if (comments.Count > 0 && comments[^1].End == start)
                    comments[^1] = comments[^1] with { End = start + length };
                else comments.Add(new(start, start + length, 0));
            });

            List<CssEscapeExtent> escapes = [];
            List<CssRawAtomExtent> rawAtoms = TokenizeCssAtoms(text, comments, escapes);
            int[] rawOwners = Enumerable.Repeat(-1, text.Length).ToArray();
            foreach (CssRawAtomExtent atom in rawAtoms)
                for (int i = atom.Start; i < atom.End; i++) rawOwners[i] = atom.OwnerId;

            var syntheticBefore = new Dictionary<int, CssEscapeExtent>();
            var replaceTerminator = new Dictionary<int, CssEscapeExtent>();
            var escapesAtEnd = escapes.GroupBy(escape => escape.End).ToDictionary(group => group.Key, group => group.First());
            foreach (CssCommentGap gap in comments)
            {
                if (!escapesAtEnd.TryGetValue(gap.Start, out CssEscapeExtent escape) || !escape.IsHex) continue;
                int after = gap.End;
                if (after < text.Length && CssSelectedValueParser.IsCssWhitespace(text[after]) && escape.TerminatorStart < 0)
                    syntheticBefore[after] = escape;
                else if (escape.TerminatorStart >= 0 && escape.TerminatorEnd == gap.Start &&
                    escape.TerminatorEnd == escape.TerminatorStart + 1 && text[escape.TerminatorStart] == '\r' &&
                    after < text.Length && text[after] == '\n')
                    replaceTerminator[escape.TerminatorStart] = escape;
            }

            var output = new System.Text.StringBuilder(text.Length);
            var origins = new List<int>(text.Length + 1);
            var outputOwners = new List<int>(text.Length + 1);
            var syntheticCountByOwner = new int[rawAtoms.Count];
            bool nonCssWhitespace = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (removed[i]) continue;
                if (char.IsWhiteSpace(text[i]) && !CssSelectedValueParser.IsCssWhitespace(text[i])) nonCssWhitespace = true;
                if (replaceTerminator.TryGetValue(i, out CssEscapeExtent replaced))
                {
                    output.Append(' '); origins.Add(replaced.Start); outputOwners.Add(replaced.OwnerId);
                    continue;
                }
                if (syntheticBefore.TryGetValue(i, out CssEscapeExtent synthetic))
                {
                    output.Append(' '); origins.Add(synthetic.Start); outputOwners.Add(synthetic.OwnerId);
                    syntheticCountByOwner[synthetic.OwnerId]++;
                }
                output.Append(text[i]); origins.Add(i); outputOwners.Add(rawOwners[i]);
            }
            origins.Add(text.Length);

            for (int gapIndex = 0; gapIndex < comments.Count; gapIndex++)
            {
                CssCommentGap gap = comments[gapIndex];
                int boundary = 0;
                while (boundary < output.Length && origins[boundary] < gap.End) boundary++;
                comments[gapIndex] = gap with { CleanedBoundary = boundary };
            }

            string cleanedWithoutRepair = new(text.Where((_, index) => !removed[index]).ToArray());
            List<CssRawAtomExtent> cleanedAtoms = TokenizeCssAtoms(output.ToString(), [], []);
            string? mismatch = ValidateAtomCorrespondence(rawAtoms, cleanedAtoms, outputOwners, syntheticCountByOwner, out int failureOffset);
            if (mismatch is not null)
            {
                int reportOffset = FindBoundaryGap(rawAtoms, comments, cleanedAtoms, outputOwners, failureOffset) ?? failureOffset;
                if (declarationValue) throw new CssDeclarationRejectionException(mismatch);
                Fail(offset + reportOffset, mismatch);
            }
            return new(output.ToString(), cleanedWithoutRepair, origins.ToArray(), outputOwners.ToArray(), comments, rawAtoms, nonCssWhitespace);
        }

        static List<CssRawAtomExtent> TokenizeCssAtoms(string text, IReadOnlyList<CssCommentGap> comments, List<CssEscapeExtent> escapes)
        {
            var result = new List<CssRawAtomExtent>();
            int start = 0;
            int nextOwner = 0;
            foreach (CssCommentGap gap in comments)
            {
                ScanRange(start, gap.Start);
                start = gap.End;
            }
            ScanRange(start, text.Length);
            return result;

            void ScanRange(int start, int end)
            {
                int i = start;
                while (i < end)
                {
                    int atomStart = i;
                    char c = text[i];
                    CssRawAtomKind kind;
                    if (CssSelectedValueParser.IsCssWhitespace(c))
                    {
                        while (i < end && CssSelectedValueParser.IsCssWhitespace(text[i])) i++;
                        kind = CssRawAtomKind.Whitespace;
                    }
                    else if (i + 4 <= end && StartsAt(text, i, "<!--")) { i += 4; kind = CssRawAtomKind.Cdo; }
                    else if (i + 3 <= end && StartsAt(text, i, "-->")) { i += 3; kind = CssRawAtomKind.Cdc; }
                    else if (i + 2 <= end && StartsAt(text, i, "/*")) { i += 2; kind = CssRawAtomKind.CommentOpening; }
                    else if (c is '\'' or '"')
                    {
                        int close = i + 1;
                        while (close < end && text[close] != c)
                        {
                            if (text[close] == '\\')
                            {
                                int escapedAt = close + 1;
                                if (escapedAt >= end) { close = end; break; }
                                if (text[escapedAt] is '\r' or '\n' or '\f')
                                {
                                    if (text[escapedAt] == '\r' && escapedAt + 1 < end && text[escapedAt + 1] == '\n') escapedAt++;
                                    close = escapedAt + 1;
                                    continue;
                                }
                                _ = ReadCssEscapedCodePoint(text, escapedAt, out int consumed);
                                close = escapedAt + consumed;
                            }
                            else close++;
                        }
                        i = Math.Min(end, close + 1);
                        kind = CssRawAtomKind.String;
                    }
                    else if (c == '#')
                    {
                        i++;
                        if (i < end) i = ConsumeCssNameSequence(text, i, end);
                        kind = i == atomStart + 1 ? CssRawAtomKind.Punctuation : CssRawAtomKind.Hash;
                    }
                    else if (c == '@' && i + 1 < end && TryReadCssValueIdentifier(text, i + 1, out int atNameEnd, out _) && atNameEnd <= end)
                    {
                        i = atNameEnd; kind = CssRawAtomKind.AtKeyword;
                    }
                    else if (TryReadCssNumberPrefix(text, i, out int numberEnd, out _) && numberEnd <= end)
                    {
                        i = numberEnd; kind = CssRawAtomKind.Number;
                        if (i < end && text[i] == '%') { i++; kind = CssRawAtomKind.Percentage; }
                        else if (i < end && TryReadCssValueIdentifier(text, i, out int unitEnd, out _) && unitEnd <= end)
                        { i = unitEnd; kind = CssRawAtomKind.Dimension; }
                    }
                    else if (TryReadCssValueIdentifier(text, i, out int identifierEnd, out _) && identifierEnd <= end)
                    {
                        i = identifierEnd; kind = CssRawAtomKind.Identifier;
                        if (i < end && text[i] == '(') { i++; kind = CssRawAtomKind.FunctionOpening; }
                    }
                    else
                    {
                        i++; kind = CssRawAtomKind.Punctuation;
                    }
                    int ownerId = nextOwner++;
                    result.Add(new(ownerId, atomStart, i, kind));
                    if (kind is CssRawAtomKind.Identifier or CssRawAtomKind.FunctionOpening or CssRawAtomKind.Dimension or CssRawAtomKind.Hash or CssRawAtomKind.AtKeyword)
                        RecordEscapes(atomStart, i, ownerId);
                }
            }

            void RecordEscapes(int atomStart, int atomEnd, int ownerId)
            {
                int i = atomStart;
                while (i < atomEnd)
                {
                    if (text[i] != '\\') { i++; continue; }
                    int start = i, next = i + 1;
                    bool hex = next < atomEnd && Uri.IsHexDigit(text[next]);
                    int terminatorStart = -1, terminatorEnd = -1;
                    _ = ReadCssEscapedCodePoint(text, next, out int consumed);
                    if (hex)
                    {
                        int digitsEnd = next;
                        while (digitsEnd < atomEnd && digitsEnd - next < 6 && Uri.IsHexDigit(text[digitsEnd])) digitsEnd++;
                        if (digitsEnd < atomEnd && CssSelectedValueParser.IsCssWhitespace(text[digitsEnd]))
                        {
                            terminatorStart = digitsEnd;
                            terminatorEnd = digitsEnd + 1;
                            if (text[digitsEnd] == '\r' && terminatorEnd < atomEnd && text[terminatorEnd] == '\n') terminatorEnd++;
                        }
                    }
                    i = Math.Min(atomEnd, next + consumed);
                    escapes.Add(new(ownerId, start, i, hex, terminatorStart, terminatorEnd));
                }
            }
        }

        static string? ValidateAtomCorrespondence(IReadOnlyList<CssRawAtomExtent> rawAtoms, IReadOnlyList<CssRawAtomExtent> cleanedAtoms,
            IReadOnlyList<int> outputOwners, IReadOnlyList<int> syntheticCounts, out int failureOffset)
        {
            failureOffset = 0;
            var rawByOwner = rawAtoms.ToDictionary(atom => atom.OwnerId);
            var outputCharCounts = new int[rawAtoms.Count];
            foreach (int owner in outputOwners) if ((uint)owner < (uint)outputCharCounts.Length) outputCharCounts[owner]++;
            var cleanAtomCounts = new int[rawAtoms.Count];
            var orderedOwners = new List<int>();
            foreach (CssRawAtomExtent clean in cleanedAtoms)
            {
                var owners = new HashSet<int>();
                for (int i = clean.Start; i < clean.End; i++)
                {
                    int owner = outputOwners[i];
                    if (owner >= 0) owners.Add(owner);
                }
                if (clean.Kind == CssRawAtomKind.CommentOpening)
                {
                    failureOffset = clean.Start;
                    return "CSS comment openings cannot be assembled across removed comment gaps.";
                }
                if (clean.Kind == CssRawAtomKind.Whitespace)
                {
                    foreach (int owner in owners)
                    {
                        if (!rawByOwner.TryGetValue(owner, out CssRawAtomExtent raw) || raw.Kind != CssRawAtomKind.Whitespace)
                        { failureOffset = clean.Start; return "Comment removal would consume non-whitespace CSS token text."; }
                    }
                    continue;
                }
                if (owners.Count != 1)
                { failureOffset = clean.Start; return "Comment removal would join separate CSS tokens."; }
                int soleOwner = owners.Single();
                if (!rawByOwner.TryGetValue(soleOwner, out CssRawAtomExtent source) || source.Kind == CssRawAtomKind.Whitespace || source.Kind != clean.Kind)
                { failureOffset = clean.Start; return "Comment removal would change a CSS token boundary."; }
                cleanAtomCounts[soleOwner]++;
                orderedOwners.Add(soleOwner);
            }
            foreach (CssRawAtomExtent raw in rawAtoms)
            {
                int expected = raw.End - raw.Start + syntheticCounts[raw.OwnerId];
                if (outputCharCounts[raw.OwnerId] != expected)
                { failureOffset = raw.Start; return "Comment removal would lose or duplicate CSS token text."; }
                if (raw.Kind != CssRawAtomKind.Whitespace && cleanAtomCounts[raw.OwnerId] != 1)
                { failureOffset = raw.Start; return "Comment removal would split or lose a CSS token."; }
            }
            if (!orderedOwners.SequenceEqual(rawAtoms.Where(atom => atom.Kind != CssRawAtomKind.Whitespace).Select(atom => atom.OwnerId)))
            { failureOffset = 0; return "Comment removal would reorder CSS tokens."; }
            return null;
        }

        static int? FindBoundaryGap(IReadOnlyList<CssRawAtomExtent> rawAtoms, IReadOnlyList<CssCommentGap> comments,
            IReadOnlyList<CssRawAtomExtent> cleanedAtoms, IReadOnlyList<int> outputOwners, int cleanedOffset)
        {
            CssRawAtomExtent? affected = cleanedAtoms.FirstOrDefault(atom => atom.Start <= cleanedOffset && cleanedOffset < atom.End) is CssRawAtomExtent found && found.End > found.Start ? found : null;
            if (affected is not CssRawAtomExtent atom) return comments.FirstOrDefault()?.Start;
            int[] owners = outputOwners.Skip(atom.Start).Take(atom.End - atom.Start).Where(owner => owner >= 0).Distinct().Order().ToArray();
            for (int i = 1; i < owners.Length; i++)
            {
                CssRawAtomExtent left = rawAtoms[owners[i - 1]], right = rawAtoms[owners[i]];
                CssCommentGap? gap = comments.FirstOrDefault(candidate => candidate.Start >= left.End && candidate.End <= right.Start);
                if (gap is not null) return gap.Start;
            }
            return comments.FirstOrDefault()?.Start;
        }

        static int ConsumeCssNameSequence(string text, int start, int end)
        {
            int i = start;
            while (i < end)
            {
                if (text[i] == '\\')
                {
                    if (i + 1 >= end || text[i + 1] is '\r' or '\n' or '\f') break;
                    _ = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    i += consumed + 1;
                    continue;
                }
                char c = text[i];
                if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' || c >= '\u0080')) break;
                i++;
            }
            return i;
        }

        static bool StartsAt(string text, int index, string value) =>
            index + value.Length <= text.Length && text.AsSpan(index, value.Length).SequenceEqual(value);

        string CleanCss(string text, int offset)
            => CleanCss(text, offset, out _);

        string CleanCss(string text, int offset, out int topLevelBang)
            => CleanCss(text, offset, out topLevelBang, out _);

        string CleanCss(string text, int offset, out int topLevelBang, out int rawTopLevelBang, int initialCapacity = -1, int appendStart = 0, int appendEnd = -1, bool declarationValue = false, CssTextView? existingView = null)
        {
            if (appendEnd < 0) appendEnd = text.Length;
            CssTextView view = existingView ?? CreateCssTextView(text, offset, declarationValue);
            var result = new System.Text.StringBuilder(initialCapacity < 0 ? text.Length : initialCapacity);
            int[] cleanIndex = new int[view.Text.Length];
            Array.Fill(cleanIndex, -1);
            int bang = -1;
            int rawBang = -1;
            for (int i = 0; i < view.Text.Length; i++)
            {
                int source = view.OriginalOffsets[i];
                bool insertedTerminator = i > 0 && source == view.OriginalOffsets[i - 1] && view.Text[i] == ' ';
                if (source >= appendStart && source < appendEnd || insertedTerminator && source >= appendStart && source < appendEnd)
                { cleanIndex[i] = result.Length; result.Append(view.Text[i]); }
            }
            ScanCss(view.Text, 0, view.Text.Length, "", offset, (spanStart, spanLength, top, comment) =>
            {
                if (!comment && top && spanLength == 1 && view.Text[spanStart] == '!')
                {
                    int source = view.OriginalOffsets[spanStart];
                    if (cleanIndex[spanStart] >= 0) { bang = cleanIndex[spanStart]; rawBang = source; }
                }
            });
            topLevelBang = bang;
            rawTopLevelBang = rawBang;
            return result.ToString();
        }
        int SkipLeadingCssTrivia(string text, int start, int end, int offset)
        {
            int i = start;
            while (i < end)
            {
                if (char.IsWhiteSpace(text[i])) { i++; continue; }
                if (text[i] == '/' && i + 1 < end && text[i + 1] == '*')
                {
                    i = CssCommentEnd(text, i, end, offset); continue;
                }
                break;
            }
            return i;
        }
        int SkipImportTrivia(string text, int start, int end, int offset)
        {
            int i = start;
            while (i < end)
            {
                if (text[i] is ' ' or '\t' or '\r' or '\n' or '\f') { i++; continue; }
                if (text[i] == '/' && i + 1 < end && text[i + 1] == '*') { i = CssCommentEnd(text, i, end, offset); continue; }
                break;
            }
            return i;
        }
        static bool IsSupportedStyleKey(string key) => key is
            "-gubb-choice-marker-size" or "-gubb-choice-marker-inset" or "-gubb-choice-marker-edge" or
            "-gubb-checkbox-mark-extent" or "-gubb-checkbox-marker-radius" or "-gubb-checkbox-focus-edge" or "-gubb-checkbox-focus-fallback-color" or
            "-gubb-radiobutton-mark-extent" or "-gubb-radiobutton-focus-inset" or "-gubb-radiobutton-focus-edge" or "-gubb-radiobutton-focus-fallback-color" or
            "-gubb-toggle-pressed-strip-thickness" or "-gubb-toggle-focus-inset" or "-gubb-toggle-focus-edge" or
            "-gubb-link-focus-inset" or "-gubb-link-focus-edge" or "-gubb-dropdown-arrow-width" or
            "-gubb-dropdown-text-leading-inset" or "-gubb-dropdown-text-trailing-reserve" or
            "-gubb-slider-thumb-size" or "-gubb-slider-track-thickness" or "-gubb-slider-focus-edge" or
            "-gubb-data-grid-row-height" or "-gubb-data-grid-header-height" or "-gubb-data-grid-scrollbar-thickness" or
            "-gubb-data-grid-baseline-rows-viewport-height" or "-gubb-data-grid-validation-band-height" or
            "-gubb-text-box-frame-color" or "-gubb-text-box-focus-frame-color" or
            "-gubb-listbox-file-image" or "-gubb-listbox-folder-image" or "-gubb-listbox-row-icon-leading" or "-gubb-listbox-row-icon-size" or "-gubb-listbox-row-text-offset" or
            "-gubb-listview-cell-inset-left" or "-gubb-listview-cell-inset-right" or "-gubb-listview-cell-inset-top" or "-gubb-listview-cell-inset-bottom" or
            "-gubb-tree-view-branch-line-color" or "-gubb-tree-view-branch-line-width" or "-gubb-tree-view-branch-halo-color" or "-gubb-tree-view-branch-halo-extra-width" or
            "-gubb-caption-artwork-image" or "-gubb-button-artwork-image" or "-gubb-rating-filled-image" or "-gubb-rating-empty-image" or "-gubb-rating-star-size" or "-gubb-rating-star-gap" or
            "-gubb-slider-track-top-edge-color" or "-gubb-slider-track-bottom-edge-color" or "-gubb-choice-mark-image" or "-gubb-compiled-range-face" or "-gubb-range-thumb-image" or "-gubb-text-editor-scrollbar-face" or "-gubb-text-editor-scrollbar-thumb-image" or "-gubb-progress-fill-image" or "-gubb-progress-fill-shadow" or "-gubb-progress-overlay-shadow" or "-gubb-scrollbar-thumb-width" or "-gubb-scrollbar-thumb-radius" or "-gubb-scrollbar-thumb-color" or "-gubb-scrollbar-track-color" or "-gubb-scrollbar-min-thumb-length-px" or "-gubb-text-editor-scrollbar-gutter-width-px" or "-gubb-text-editor-scrollbar-separator-width-px" or
            "-gubb-text-editor-frame-width-px" or "-gubb-text-editor-caret-width-px" or "-gubb-text-box-frame-width-px" or "-gubb-text-box-text-inset-px" or
            "-gubb-control-focus-mark-color" or "-gubb-toggle-checked-dark-mark-ink" or "-gubb-toggle-checked-light-mark-ink" or "-gubb-toggle-checked-mark-height" or "-gubb-toggle-pressed-mark-factor" or
            "-gubb-text-editor-caret-color" or "-gubb-text-editor-placeholder-color" or "-gubb-text-editor-selection-color" or
            "-gubb-text-editor-highlight-comment-color" or "-gubb-text-editor-highlight-string-color" or
            "-gubb-text-editor-highlight-keyword-color" or "-gubb-text-editor-highlight-number-color" or
            "-gubb-text-editor-highlight-tag-color" or "-gubb-text-editor-highlight-entity-color" or
            "-gubb-text-editor-highlight-property-color" or "-gubb-text-editor-highlight-length-color" or
            "-gubb-text-editor-highlight-punctuation-color" or "-gubb-text-editor-highlight-attribute-color" or
            "-gubb-text-editor-highlight-value-color" or
            "-gubb-link-label-idle-underline-thickness" or "-gubb-link-label-pressed-underline-thickness" or "-gubb-icon-slot-width" or "-gubb-icon-slot-height" or "-gubb-progress-fill-color" or
            "-gubb-splitter-grip-ink" or "-gubb-splitter-grip-visible" or "-gubb-splitter-grip-mark-length" or "-gubb-splitter-grip-mark-thickness" or "-gubb-splitter-grip-mark-gap" or
            "-gubb-bar-chart-axis-ink" or "-gubb-bar-chart-label-ink" or "-gubb-bar-chart-series-ink" or "-gubb-bar-chart-axis-thickness-px" or "-gubb-bar-chart-value-band-px" or "-gubb-bar-chart-label-band-px" or "-gubb-bar-chart-band-gap-px" or "-gubb-bar-chart-bar-inset-px" or
            "color" or "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or "-gubb-choice-mark-color" or "-gubb-menu-check-color" or "-gubb-text-editor-frame-color" or "-gubb-text-editor-focus-frame-color" or "-gubb-text-editor-selection-background-color" or "-gubb-caption-close-artwork" or "-gubb-caption-frame-artwork" or "-gubb-caption-artwork-image" or "-gubb-rating-filled-image" or "-gubb-rating-empty-image" or "-gubb-rating-star-size" or "-gubb-rating-star-gap" or "-gubb-tree-view-branch-line-color" or "-gubb-tree-view-branch-line-width" or "-gubb-tree-view-branch-halo-color" or "-gubb-caption-layout" or "background-color" or "background-image" or "opacity" or "transform" or "clip-path" or "filter" or "backdrop-filter" or "border-radius" or "border-top-left-radius" or "border-top-right-radius" or "border-bottom-right-radius" or "border-bottom-left-radius" or "transition" or "box-shadow" or "outline" or "outline-offset" or "font-size" or "font-weight" or "line-height" or "letter-spacing" or "font-family" or "text-align" or "white-space" or "overflow-wrap" or "object-fit" or "aspect-ratio" or "appearance" or "display" or "visibility" or "container-type" or "grid-template-columns" or "grid-column-start" or "grid-column-end" or "justify-items" or "justify-self" or "list-style-type" or "overflow-y" or "overflow-x" or "box-sizing" or "position" or "z-index" or "order" or "table-layout" or "border-collapse" or "border-spacing" or "vertical-align" or "top" or "right" or "bottom" or "left" or "width" or "height" or
            "min-width" or "min-height" or "max-width" or "max-height" or "flex-basis" or "row-gap" or "column-gap" or
            "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
            "margin-left" or "margin-right" or "margin-top" or "margin-bottom" or
            "flex-grow" or "flex-shrink" or "align-items" or "align-self" or "flex-direction" or "flex-wrap" or "justify-content" or "align-content" or
            "border-left-width" or "border-right-width" or "border-top-width" or "border-bottom-width" or
            "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" or
            "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color";

        static bool IsResetSupportedStyleKey(string key) => IsSupportedStyleKey(key) || key is
            "text-overflow" or "-gubb-text-editor-far-edge-color" or "-gubb-file-chooser-row-far-edge-color" or
            "-gubb-text-box-placeholder-italic" or "-gubb-button-face" or
            "-gubb-preview-selection-color" or "-gubb-preview-selection-thickness" or
            "-gubb-preview-insertion-color" or "-gubb-preview-insertion-thickness" or
            "-gubb-preview-insertion-arm-length" or "-gubb-preview-insertion-bracket-height" or
            "-gubb-preview-designer-contrast-color" or "-gubb-preview-designer-outline-thickness" or
            "-gubb-preview-designer-inset" or "-gubb-preview-designer-line-inset";

        static bool IsVariableCapableLonghand(string key) => key != "border-radius" && IsSupportedStyleKey(key) &&
            CompiledUiRegistry.GetDeferredLonghandValueType(key) is not null;

        static bool IsVariableCapableShorthand(string key) => key is "background" or "padding" or "margin" or "border-width" or
            "border-style" or "border-color" or "border" or "border-top" or "border-right" or "border-bottom" or
            "border-left" or "flex" or "flex-flow" or "gap" or "grid-column" or "overflow" or "inset" or "border-radius";

        void ParseStyle(InlineStyleSource style) => ParseStyleRange(style.Text, 0, style.Text.Length, style.ContentOffset, null, false);

        void ParseLinkedStyle(LinkedStyleSource style)
        {
            if (relativeCssSource is not null)
            {
                if (++linkedStyleOccurrences > 64) Fail(style.HrefOffset, "Linked stylesheets exceed 64 occurrences.");
                string requested = relativeCssSource.ProjectRootMode
                    ? ResolveProjectRootImport(style.Identity, style.HrefOffset, "CSS link")
                    : ResolveImport(null, style.Identity, style.HrefOffset, "CSS link");
                ParseRelativeStyleSheet(requested, style.HrefOffset, "CSS link");
                return;
            }
            if (documentIdentity is null || catalogue is null)
                Fail(style.HrefOffset,
                    $"String compilation cannot load linked stylesheet '{style.Identity}'. Put CSS in an embedded <style> block, or compile a GubbForm project or use Gubb.Build compile-html to load linked files.");
            if (++linkedStyleOccurrences > 64) Fail(style.HrefOffset, "Linked stylesheets exceed 64 occurrences.");
            string resolved = ResolveImport(documentIdentity!, style.Identity, style.HrefOffset, "CSS link");
            if (!catalogue!.ContainsKey(resolved)) Fail(style.HrefOffset, $"CSS link '{resolved}' is not in the supplied catalogue.");
            ParseCataloguedStyleSheet(resolved, style.HrefOffset);
        }

        void ParseStyleRange(string text, int start, int end, int baseOffset, IReadOnlyList<ViewportRange>? ranges,
            bool insideMedia, ContainerWidthCondition? containerWidth = null)
        {
            int q = start;
            bool sawRule = false;
            while (q < end)
            {
                while (q < end)
                {
                    int trivia = SkipImportTrivia(text, q, end, baseOffset);
                    if (trivia < end && text[trivia] == ';') trivia++;
                    if (trivia == q) break;
                    q = trivia;
                }
                if (q >= end) break;
                if (text[q] == '@')
                {
                    if (IsKeyframesAtRule(text, q, end, out int keyframesNameEnd))
                    {
                        if (insideMedia || containerWidth is not null) Fail(baseOffset + q, "CSS keyframes are supported only at the top level.");
                        q = ParseKeyframesRule(text, q, keyframesNameEnd, end, baseOffset);
                        sawRule = true;
                        continue;
                    }
                    if (IsMediaAtRule(text, q, end, out int mediaNameEnd))
                    {
                        if (insideMedia || containerWidth is not null) Fail(baseOffset + q, "Nested CSS conditions are unsupported.");
                        int mediaEnd = ParseMediaGroup(text, q, mediaNameEnd, end, baseOffset);
                        sawRule = true;
                        q = mediaEnd;
                        continue;
                    }
                    if (IsContainerAtRule(text, q, end, out int containerNameEnd))
                    {
                        if (insideMedia || containerWidth is not null) Fail(baseOffset + q, "Nested CSS conditions are unsupported.");
                        int containerEnd = ParseContainerGroup(text, q, containerNameEnd, end, baseOffset);
                        sawRule = true;
                        q = containerEnd;
                        continue;
                    }
                    if (IsSupportsAtRule(text, q, end, out int supportsNameEnd))
                    {
                        if (insideMedia || containerWidth is not null) Fail(baseOffset + q, "At-rules inside CSS conditions are unsupported.");
                        q = SkipUnsupportedSupportsRule(text, q, supportsNameEnd, end, baseOffset);
                        sawRule = true;
                        continue;
                    }
                    if (insideMedia || containerWidth is not null) Fail(baseOffset + q, "At-rules inside CSS conditions are unsupported.");
                    if (!TryReadCssValueIdentifier(text, q + 1, out int atRuleNameEnd, out string atRuleName))
                        Fail(baseOffset + q, "Unsupported CSS at-rule.");
                    if (!atRuleName.Equals("import", StringComparison.OrdinalIgnoreCase))
                        Fail(baseOffset + q, $"Unsupported CSS at-rule '@{atRuleName}'.");
                    if (sawRule || (relativeCssSource is null && (documentIdentity is null || catalogue is null)))
                        Fail(baseOffset + q, "CSS imports must precede rules and require an explicit catalogue.");
                    int importEnd = ParseImport(text, atRuleNameEnd, q, baseOffset, activeIdentity);
                    q = importEnd;
                    continue;
                }
                int brace = insideMedia ? ScanCss(text, q, end, "{}", baseOffset) : FindCssBoundary(text, q, "{}", baseOffset);
                if (brace < 0 || text[brace] != '{') Fail(baseOffset + q, "Expected '{' after selector.");
                // Preserve the flat parser's raw selector validation before body framing.
                string rawSelector = text[q..brace];
                ValidateCssComments(rawSelector, baseOffset + q);
                int bodyEnd = insideMedia ? ScanCss(text, brace + 1, end, "}", baseOffset) : FindCssBoundary(text, brace + 1, "}", baseOffset); if (bodyEnd < 0) Fail(baseOffset + brace, "Unclosed CSS rule.");
                ParseQualifiedRule(text, q, brace, bodyEnd, baseOffset, 0, null, false, ranges, containerWidth);
                q = bodyEnd + 1;
                sawRule = true;
            }
        }

        int SkipUnsupportedSupportsRule(string text, int at, int nameEnd, int end, int baseOffset)
        {
            int conditionStart = SkipImportTrivia(text, nameEnd, end, baseOffset);
            if (conditionStart >= end || text[conditionStart] != '(')
                Fail(baseOffset + at, "@supports accepts only one positive CSS property test for an unknown property.");

            int conditionEnd = ScanCss(text, conditionStart + 1, end, ")", baseOffset);
            if (conditionEnd < 0 || conditionEnd >= end || text[conditionEnd] != ')')
                Fail(baseOffset + conditionStart, "Unclosed @supports property test.");

            string condition = text[(conditionStart + 1)..conditionEnd];
            int propertyStart = SkipImportTrivia(condition, 0, condition.Length, baseOffset + conditionStart + 1);
            if (!TryReadCssValueIdentifier(condition, propertyStart, out int propertyEnd, out string property))
                Fail(baseOffset + conditionStart + 1 + propertyStart, "@supports requires one CSS property name.");

            propertyEnd = SkipImportTrivia(condition, propertyEnd, condition.Length, baseOffset + conditionStart + 1);
            if (property.StartsWith("--", StringComparison.Ordinal) || propertyEnd >= condition.Length || condition[propertyEnd] != ':')
                Fail(baseOffset + conditionStart, "@supports accepts only one positive CSS property test for an unknown property.");

            int valueStart = SkipImportTrivia(condition, propertyEnd + 1, condition.Length, baseOffset + conditionStart + 1);
            int valueEnd = condition.Length;
            while (valueEnd > valueStart && CssSelectedValueParser.IsCssWhitespace(condition[valueEnd - 1])) valueEnd--;
            if (valueStart >= valueEnd || IsKnownSupportsProperty(property))
                Fail(baseOffset + conditionStart, "@supports accepts only one positive CSS property test for an unknown property.");

            int brace = SkipImportTrivia(text, conditionEnd + 1, end, baseOffset);
            if (brace >= end || text[brace] != '{')
                Fail(baseOffset + conditionEnd + 1, "Expected '{' after the @supports property test.");
            int bodyEnd = ScanCss(text, brace + 1, end, "}", baseOffset);
            if (bodyEnd < 0 || text[bodyEnd] != '}')
                Fail(baseOffset + brace, "Unclosed @supports block.");
            return bodyEnd + 1;
        }

        static bool IsSupportsAtRule(string text, int at, int end, out int nameEnd)
        {
            nameEnd = at + 1;
            return TryReadCssValueIdentifier(text, at + 1, out nameEnd, out string name) &&
                name.Equals("supports", StringComparison.OrdinalIgnoreCase) && nameEnd <= end;
        }

        static bool IsKnownSupportsProperty(string property)
        {
            string key = property.ToLowerInvariant();
            return IsResetSupportedStyleKey(key) || IsVariableCapableShorthand(key) ||
                IsVariableCapableLonghand(key) || key is "animation" or "text-decoration";
        }

        static bool IsKeyframesAtRule(string text, int at, int end, out int nameEnd)
        {
            nameEnd = at + 1;
            return TryReadCssValueIdentifier(text, at + 1, out nameEnd, out string name) &&
                name.Equals("keyframes", StringComparison.OrdinalIgnoreCase) && nameEnd <= end;
        }

        int ParseKeyframesRule(string text, int at, int atRuleNameEnd, int end, int baseOffset)
        {
            if (++sourceRuleCount > MaxSourceRules) Fail(baseOffset + at, "The document exceeds 256 CSS source rules.");
            int nameStart = SkipLeadingCssTrivia(text, atRuleNameEnd, end, baseOffset);
            if (!TryReadCssValueIdentifier(text, nameStart, out int keyframesNameEnd, out string name))
            { Fail(baseOffset + nameStart, "@keyframes requires one supported name."); return end; }
            if (keyframesNameEnd > end || !IsSupportedKeyframesName(name))
            { Fail(baseOffset + nameStart, "@keyframes requires one supported name."); return end; }
            int brace = ScanCss(text, keyframesNameEnd, end, "{}", baseOffset);
            if (brace < 0 || text[brace] != '{' || SkipLeadingCssTrivia(text, keyframesNameEnd, brace, baseOffset) != brace)
                Fail(baseOffset + keyframesNameEnd, "@keyframes requires one name followed by a block.");
            int bodyEnd = ScanCss(text, brace + 1, end, "}", baseOffset);
            if (bodyEnd < 0 || text[bodyEnd] != '}') Fail(baseOffset + brace, "Unclosed @keyframes block.");

            RgbaColor? from = null, to = null;
            bool percentageStops = false, namedStops = false;
            int cursor = brace + 1;
            while (cursor < bodyEnd)
            {
                int stopStart = SkipLeadingCssTrivia(text, cursor, bodyEnd, baseOffset);
                while (stopStart < bodyEnd && text[stopStart] == ';') stopStart = SkipLeadingCssTrivia(text, stopStart + 1, bodyEnd, baseOffset);
                if (stopStart >= bodyEnd) break;
                int stopBrace = ScanCss(text, stopStart, bodyEnd, "{}", baseOffset);
                if (stopBrace < 0 || text[stopBrace] != '{') Fail(baseOffset + stopStart, "Expected a keyframe endpoint block.");
                int stopEnd = ScanCss(text, stopBrace + 1, bodyEnd, "}", baseOffset);
                if (stopEnd < 0 || stopEnd > bodyEnd) Fail(baseOffset + stopBrace, "Unclosed keyframe endpoint block.");
                string stop = CleanCss(text[stopStart..stopBrace], baseOffset + stopStart).Trim();
                string normalizedStop = stop.ToLowerInvariant();
                bool isFrom = false, named = false;
                if (normalizedStop == "from" || normalizedStop == "to")
                {
                    named = true; isFrom = normalizedStop == "from";
                }
                else if (stop == "0%" || stop == "100%")
                {
                    named = false; isFrom = stop == "0%";
                }
                else Fail(baseOffset + stopStart, "Keyframes support only from/to or 0%/100% endpoints.");
                if (named && percentageStops || !named && namedStops)
                    Fail(baseOffset + stopStart, "Keyframe endpoints must use either from/to or 0%/100%.");
                namedStops |= named; percentageStops |= !named;
                var declarations = ParseDeclarations(text[(stopBrace + 1)..stopEnd], baseOffset + stopBrace + 1,
                    out _, allowImportant: false);
                if (declarations.Count != 1) Fail(baseOffset + stopBrace + 1,
                    "Each keyframe endpoint must declare exactly one supported background-color value.");
                CompiledStyleValue colourDeclaration = declarations[0];
                if (colourDeclaration is not { Key: "background-color", Keyword: StyleKeyword.Value,
                    Value: { Kind: CompiledValueKind.NullableRgbaColor, Value: RgbaColor } })
                    Fail(baseOffset + stopBrace + 1, "Each keyframe endpoint must declare exactly one supported background-color value.");
                RgbaColor colour = (RgbaColor)colourDeclaration.Value.Value!;
                if (isFrom)
                {
                    if (from is not null) Fail(baseOffset + stopStart, "The starting keyframe endpoint is duplicated.");
                    from = colour;
                }
                else
                {
                    if (to is not null) Fail(baseOffset + stopStart, "The ending keyframe endpoint is duplicated.");
                    to = colour;
                }
                cursor = stopEnd + 1;
            }
            if (from is not RgbaColor fromColour || to is not RgbaColor toColour)
            { Fail(baseOffset + at, "@keyframes requires both supported endpoints."); return bodyEnd + 1; }
            keyframes[name] = (fromColour, toColour);
            return bodyEnd + 1;
        }

        void ResolveRuleAnimations()
        {
            if (animationUses.Count == 0) return;
            for (int i = 0; i < rules.Count; i++)
            {
                CompiledStyleRule rule = rules[i];
                if (!rule.Declarations.Any(declaration => animationUses.ContainsKey(declaration))) continue;
                CompiledStyleValue[] declarations = ResolveAnimationDeclarations(rule.Declarations)!;
                rules[i] = rule.ContainerWidth is { } containerWidth
                    ? CompiledStyleRule.ForContainerWidth(rule.Selector, declarations, containerWidth, rule.DiagnosticSelectorText)
                    : rule.ViewportRanges is { } ranges
                    ? CompiledStyleRule.ForViewport(rule.Selector, declarations, ranges, rule.DiagnosticSelectorText)
                    : new CompiledStyleRule(rule.Selector, declarations, rule.DiagnosticSelectorText, rule.MinWidth);
            }
        }

        CompiledStyleValue[]? ResolveAnimationDeclarations(IReadOnlyList<CompiledStyleValue> declarations)
        {
            if (!declarations.Any(declaration => animationUses.ContainsKey(declaration))) return null;
            var resolved = new CompiledStyleValue[declarations.Count];
            for (int i = 0; i < declarations.Count; i++)
            {
                CompiledStyleValue declaration = declarations[i];
                if (declaration.Key != "animation" || !animationUses.TryGetValue(declaration, out AnimationUse? use))
                { resolved[i] = declaration; continue; }
                CompiledValue value = default;
                if (declaration.Keyword == StyleKeyword.Value && use.Request is { } request)
                {
                    if (!keyframes.TryGetValue(request.Name, out var endpoints))
                        throw new HtmlCompilationException(use.File, use.Line, use.Column, $"Animation keyframes '{request.Name}' are not defined.");
                    value = CompiledValue.From(new BackgroundColorKeyframeAnimation(request.Name, request.DurationSeconds,
                        request.Easing, endpoints.From, endpoints.To).ToCanonicalString());
                }
                else if (declaration.Keyword == StyleKeyword.Value)
                    value = CompiledValue.From(string.Empty); // animation:none
                resolved[i] = new CompiledStyleValue(StyleProperties.BackgroundAnimation.Name, declaration.Keyword, value,
                    declaration.Important);
            }
            return resolved;
        }

        static bool IsSupportedKeyframesName(string name) => name.Length is >= 1 and <= 128 &&
            !name.Equals("none", StringComparison.OrdinalIgnoreCase) &&
            name.All(character => !char.IsWhiteSpace(character) && !char.IsControl(character) && character != '|');

        static AnimationRequest? ParseAnimationRequest(string value)
        {
            CssAuthoredToken[] tokens = CssAuthoredTokens.Create(value, maximumTokens: 8, maximumCharacters: 256).Tokens
                .Where(token => token.Kind != CssAuthoredTokenKind.Whitespace).ToArray();
            if (tokens.Length == 1 && tokens[0].Kind == CssAuthoredTokenKind.Identifier &&
                string.Equals(tokens[0].Decoded ?? tokens[0].Text, "none", StringComparison.OrdinalIgnoreCase))
                return null;
            if (tokens.Length != 3 || tokens[0].Kind != CssAuthoredTokenKind.Identifier || tokens[1].Kind != CssAuthoredTokenKind.Dimension ||
                tokens[2].Kind != CssAuthoredTokenKind.Identifier)
                throw new FormatException("animation supports one keyframes name, one positive duration, and one linear, ease or ease-out timing function.");
            string name = tokens[0].Decoded ?? tokens[0].Text;
            if (!IsSupportedKeyframesName(name))
                throw new FormatException("animation requires a supported case-sensitive keyframes name.");
            if (!CssAuthoredTokens.TryReadDimension(tokens[1], out string number, out string unit) ||
                !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double duration) ||
                !double.IsFinite(duration) || duration <= 0 ||
                !(unit.Equals("s", StringComparison.OrdinalIgnoreCase) || unit.Equals("ms", StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("animation duration must be finite, positive, and use s or ms.");
            if (unit.Equals("ms", StringComparison.OrdinalIgnoreCase)) duration /= 1000d;
            if (!double.IsFinite(duration) || duration <= 0) throw new FormatException("animation duration must be finite and positive.");
            string timing = tokens[2].Decoded ?? tokens[2].Text;
            TransitionEasing easing = timing.ToLowerInvariant() switch
            {
                "linear" => TransitionEasing.Linear, "ease" => TransitionEasing.Ease, "ease-out" => TransitionEasing.EaseOut,
                _ => throw new FormatException("animation timing supports only linear, ease or ease-out.")
            };
            return new AnimationRequest(name, duration, easing);
        }

        static bool IsMediaAtRule(string text, int at, int end, out int nameEnd)
        {
            nameEnd = at + 1;
            return TryReadCssValueIdentifier(text, at + 1, out nameEnd, out string name) &&
                name.Equals("media", StringComparison.OrdinalIgnoreCase) && nameEnd <= end;
        }

        static bool IsContainerAtRule(string text, int at, int end, out int nameEnd)
        {
            nameEnd = at + 1;
            return TryReadCssValueIdentifier(text, at + 1, out nameEnd, out string name) &&
                name.Equals("container", StringComparison.OrdinalIgnoreCase) && nameEnd <= end;
        }

        int ParseContainerGroup(string text, int at, int nameEnd, int end, int baseOffset)
        {
            int queryStart = SkipImportTrivia(text, nameEnd, end, baseOffset);
            if (queryStart >= end || text[queryStart] != '(')
                Fail(baseOffset + at, "@container requires an unnamed min-width or max-width pixel condition.");
            int headerEnd = ScanCss(text, queryStart, end, "{}", baseOffset);
            if (headerEnd < 0 || text[headerEnd] != '{') Fail(baseOffset + queryStart, "Expected '{' after the container condition.");
            string query = text[queryStart..headerEnd];
            double? minimum = null, maximum = null;
            int cursor = 0;
            int terms = 0;
            while (cursor < query.Length)
            {
                cursor = SkipImportTrivia(query, cursor, query.Length, baseOffset + queryStart);
                if (cursor >= query.Length || query[cursor++] != '(') Fail(baseOffset + queryStart + cursor, "Each container range must be parenthesised.");
                int termStart = cursor;
                int termEnd = ScanCss(query, termStart, query.Length, ")", baseOffset + queryStart);
                if (termEnd < 0) Fail(baseOffset + queryStart + termStart - 1, "Unclosed container range.");
                int featureCursor = SkipImportTrivia(query, termStart, termEnd, baseOffset + queryStart);
                if (!TryReadCssValueIdentifier(query, featureCursor, out int featureEnd, out string feature))
                    Fail(baseOffset + queryStart + featureCursor, "Expected min-width or max-width.");
                feature = feature.ToLowerInvariant();
                if (feature is not ("min-width" or "max-width"))
                    Fail(baseOffset + queryStart + featureCursor, "Container queries support only min-width and max-width.");
                featureEnd = SkipImportTrivia(query, featureEnd, termEnd, baseOffset + queryStart);
                if (featureEnd >= termEnd || query[featureEnd++] != ':')
                    Fail(baseOffset + queryStart + featureEnd, "Expected ':' after the container width feature.");
                featureEnd = SkipImportTrivia(query, featureEnd, termEnd, baseOffset + queryStart);
                double width = 0;
                if (!TryReadCssNumberPrefix(query, featureEnd, out int numberEnd, out bool nonZero) ||
                    !CssSelectedValueParser.TryParseCssNumber(query[featureEnd..numberEnd], out width) || width < 0)
                    Fail(baseOffset + queryStart + featureEnd, "A container width must be finite and non-negative.");
                bool hasUnit = TryReadCssValueIdentifier(query, numberEnd, out int unitEnd, out string unit) &&
                    unit.Equals("px", StringComparison.OrdinalIgnoreCase);
                if (nonZero && !hasUnit) Fail(baseOffset + queryStart + numberEnd, "A container width must use px unless its value is unitless zero.");
                int afterValue = SkipImportTrivia(query, hasUnit ? unitEnd : numberEnd, termEnd, baseOffset + queryStart);
                if (afterValue != termEnd) Fail(baseOffset + queryStart + afterValue, "Unexpected content in container width range.");
                if (feature == "min-width") minimum = minimum is double oldMin ? Math.Max(oldMin, width) : width;
                else maximum = maximum is double oldMax ? Math.Min(oldMax, width) : width;
                if (++terms > 2) Fail(baseOffset + queryStart + termStart, "A container query supports one minimum and one maximum width.");
                cursor = SkipImportTrivia(query, termEnd + 1, query.Length, baseOffset + queryStart);
                if (cursor == query.Length) break;
                if (!TryReadCssValueIdentifier(query, cursor, out int andEnd, out string conjunction) || !conjunction.Equals("and", StringComparison.OrdinalIgnoreCase))
                    Fail(baseOffset + queryStart + cursor, "Only 'and' may join container width bounds.");
                cursor = SkipImportTrivia(query, andEnd, query.Length, baseOffset + queryStart);
                if (cursor >= query.Length) Fail(baseOffset + queryStart + andEnd, "A container width conjunction needs another range.");
            }
            ContainerWidthCondition condition;
            try { condition = new(minimum, maximum); }
            catch (ArgumentException error) { Fail(baseOffset + queryStart, error.Message); throw; }
            int bodyEnd = ScanCss(text, headerEnd + 1, end, "}", baseOffset);
            if (bodyEnd < 0) Fail(baseOffset + headerEnd, "Unclosed container query block.");
            ParseStyleRange(text, headerEnd + 1, bodyEnd, baseOffset, null, false, condition);
            return bodyEnd + 1;
        }

        int ParseMediaGroup(string text, int at, int nameEnd, int end, int baseOffset)
        {
            if (++mediaCount > 256) Fail(baseOffset + at, "The document exceeds 256 CSS media groups.");
            int queryStart = SkipImportTrivia(text, nameEnd, end, baseOffset);
            if (queryStart >= end || text[queryStart] != '(') Fail(baseOffset + at, "Only width and height pixel range conditions are supported in @media.");
            int headerEnd = ScanCss(text, queryStart, end, "{}", baseOffset);
            if (headerEnd < 0 || text[headerEnd] != '{') Fail(baseOffset + queryStart, "Expected '{' after the CSS media condition.");
            string query = text[queryStart..headerEnd];
            var alternatives = new List<ViewportRange>();
            int queryCursor = 0;
            int totalTerms = 0;
            while (queryCursor < query.Length)
            {
                queryCursor = SkipImportTrivia(query, queryCursor, query.Length, baseOffset + queryStart);
                ViewportRange combined = default;
                bool hasTerm = false;
                while (queryCursor < query.Length)
                {
                    if (query[queryCursor] != '(') Fail(baseOffset + queryStart + queryCursor, "Each media range condition must be parenthesised.");
                    int termStart = ++queryCursor;
                    int termEnd = ScanCss(query, termStart, query.Length, ")", baseOffset + queryStart);
                    if (termEnd < 0) Fail(baseOffset + queryStart + termStart - 1, "Unclosed CSS media condition.");
                    var term = ParseMediaTerm(query, termStart, termEnd, baseOffset + queryStart);
                    combined = hasTerm ? Intersect(combined, term) : term;
                    hasTerm = true;
                    if (++totalTerms > 32) Fail(baseOffset + queryStart + termStart, "A media query exceeds 32 range terms.");
                    queryCursor = SkipImportTrivia(query, termEnd + 1, query.Length, baseOffset + queryStart);
                    if (queryCursor == query.Length || query[queryCursor] == ',') break;
                    if (!TryReadCssValueIdentifier(query, queryCursor, out int andEnd, out string conjunction) || !conjunction.Equals("and", StringComparison.OrdinalIgnoreCase))
                        Fail(baseOffset + queryStart + queryCursor, "Only 'and' may join range conditions.");
                    queryCursor = SkipImportTrivia(query, andEnd, query.Length, baseOffset + queryStart);
                    if (queryCursor >= query.Length || query[queryCursor] != '(')
                        Fail(baseOffset + queryStart + andEnd, "The 'and' keyword must be followed by a parenthesised range condition.");
                }
                if (!hasTerm) Fail(baseOffset + queryStart + queryCursor, "A media query requires a range condition.");
                alternatives.Add(combined);
                if (alternatives.Count > 16) Fail(baseOffset + queryStart + queryCursor, "A media query exceeds 16 alternatives.");
                if (queryCursor < query.Length && query[queryCursor] == ',')
                {
                    queryCursor++;
                    if (SkipImportTrivia(query, queryCursor, query.Length, baseOffset + queryStart) == query.Length)
                        Fail(baseOffset + queryStart + queryCursor - 1, "A media query cannot end with an empty alternative.");
                }
            }
            if (alternatives.Count == 0) Fail(baseOffset + queryStart, "A media query requires a range condition.");
            int bodyEnd = ScanCss(text, headerEnd + 1, end, "}", baseOffset);
            if (bodyEnd < 0) Fail(baseOffset + headerEnd, "Unclosed CSS media group.");
            ParseStyleRange(text, headerEnd + 1, bodyEnd, baseOffset, Array.AsReadOnly(alternatives.ToArray()), true);
            return bodyEnd + 1;

            ViewportRange ParseMediaTerm(string source, int termStart, int termEnd, int sourceOffset)
            {
                int cursor = SkipImportTrivia(source, termStart, termEnd, sourceOffset);
                if (!TryReadCssValueIdentifier(source, cursor, out int featureEnd, out string feature))
                    Fail(sourceOffset + cursor, "Expected a media range feature.");
                feature = feature.ToLowerInvariant();
                if (feature is not ("min-width" or "max-width" or "min-height" or "max-height"))
                    Fail(sourceOffset + cursor, "Only min-width, max-width, min-height and max-height are supported.");
                cursor = SkipImportTrivia(source, featureEnd, termEnd, sourceOffset);
                if (cursor >= termEnd || source[cursor++] != ':') Fail(sourceOffset + cursor, "Expected ':' after the media feature.");
                cursor = SkipImportTrivia(source, cursor, termEnd, sourceOffset);
                double value = 0;
                if (!TryReadCssNumberPrefix(source, cursor, out int numberEnd, out bool nonZeroMantissa) ||
                    !CssSelectedValueParser.TryParseCssNumber(source[cursor..numberEnd], out value) || value < 0)
                    Fail(sourceOffset + cursor, "A media range must use a finite non-negative pixel value.");
                bool hasUnit = TryReadCssValueIdentifier(source, numberEnd, out int unitEnd, out string unit) && unit.Equals("px", StringComparison.OrdinalIgnoreCase);
                if (!hasUnit && nonZeroMantissa) Fail(sourceOffset + numberEnd, "A media range must use px unless its value is unitless zero.");
                cursor = SkipImportTrivia(source, hasUnit ? unitEnd : numberEnd, termEnd, sourceOffset);
                if (cursor != termEnd) Fail(sourceOffset + cursor, "Unexpected content in media range condition.");
                return feature switch
                {
                    "min-width" => new(value, null, null, null), "max-width" => new(null, value, null, null),
                    "min-height" => new(null, null, value, null), _ => new(null, null, null, value)
                };
            }

            static ViewportRange Intersect(ViewportRange a, ViewportRange b) => new(
                Max(a.MinWidth, b.MinWidth), Min(a.MaxWidth, b.MaxWidth), Max(a.MinHeight, b.MinHeight), Min(a.MaxHeight, b.MaxHeight));
            static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
            static double? Min(double? a, double? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
        }

        void ParseQualifiedRule(string text, int selectorStart, int brace, int bodyEnd, int baseOffset, int depth, Selector? parent, bool nested,
            IReadOnlyList<ViewportRange>? ranges, ContainerWidthCondition? containerWidth)
        {
            int ruleOffset = baseOffset + selectorStart;
            if (nested && depth > 8) Fail(ruleOffset, "CSS nesting exceeds 8 qualified-rule levels.");
            if (!nested && rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
            if (++sourceRuleCount > MaxSourceRules) Fail(ruleOffset, "The document exceeds 256 CSS source rules.");
            string rawSelector = text[selectorStart..brace];
            string authored = CleanSelector(rawSelector, ruleOffset);
            Selector parsed;
            string selectorText;
            if (!nested)
            {
                selectorText = authored;
                if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
                parsed = ParseSelector(selectorText, ruleOffset);
            }
            else
            {
                selectorText = LowerNestedSelector(authored, parent!.SourceText, ruleOffset);
                if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
                CheckSelectorBudget(selectorText, ruleOffset);
                parsed = ParseSelector(selectorText, ruleOffset);
            }

            // The enclosing scan has already validated the complete body, including
            // cumulative lexical nesting depth. Keep ranges into the original source.
            var children = new List<(int Start, int Brace, int End)>();
            int cursor = brace + 1;
            while (cursor < bodyEnd)
            {
                int item = SkipLeadingCssTrivia(text, cursor, bodyEnd, baseOffset);
                while (item < bodyEnd && text[item] == ';') item = SkipLeadingCssTrivia(text, item + 1, bodyEnd, baseOffset);
                if (item >= bodyEnd) break;
                if (text[item] == '@') Fail(baseOffset + item, "Nested CSS at-rules are unsupported.");
                if (text[item] != '&')
                {
                    int semi = FindCssBoundary(text, item, ";}", baseOffset);
                    if (semi < 0 || semi >= bodyEnd) break;
                    cursor = semi + 1;
                    continue;
                }
                int childBrace = FindCssBoundary(text, item, "{}", baseOffset);
                if (childBrace < 0 || text[childBrace] != '{') Fail(baseOffset + item, "Expected '{' after nested selector.");
                int childEnd = FindCssBoundary(text, childBrace + 1, "}", baseOffset);
                if (childEnd < 0 || childEnd > bodyEnd) Fail(baseOffset + childBrace, "Unclosed nested CSS rule.");
                if (children.Count >= MaxSourceRules - sourceRuleCount)
                    Fail(baseOffset + item, "The document exceeds 256 CSS source rules.");
                children.Add((item, childBrace, childEnd));
                cursor = childEnd + 1;
            }

            if (children.Count == 0)
            {
                var decl = ParseDeclarations(text[(brace + 1)..bodyEnd], baseOffset + brace + 1, out var offsets);
                AddCompiledRule(parsed, selectorText, decl, ruleOffset, offsets, ranges, containerWidth);
                return;
            }

            int runStart = brace + 1;
            foreach (var child in children)
            {
                EmitRun(runStart, child.Start);
                ParseQualifiedRule(text, child.Start, child.Brace, child.End, baseOffset, depth + 1,
                    parsed, true, ranges, containerWidth);
                runStart = child.End + 1;
            }
            EmitRun(runStart, bodyEnd);

            void EmitRun(int start, int end)
            {
                int first = SkipLeadingCssTrivia(text, start, end, baseOffset);
                while (first < end && text[first] == ';') first = SkipLeadingCssTrivia(text, first + 1, end, baseOffset);
                if (first >= end) return;
                // Ignore only empty terminators and trivia. ParseDeclarations retains
                // its existing balanced-value framing and semantic recovery policy.
                if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
                var decl = ParseDeclarations(text[start..end], baseOffset + start, out var offsets);
                AddCompiledRule(parsed, selectorText, decl, ruleOffset, offsets, ranges, containerWidth);
            }

            void AddCompiledRule(Selector effective, string effectiveText, List<CompiledStyleValue> decl, int ownerOffset,
                List<int>? offsets, IReadOnlyList<ViewportRange>? guard, ContainerWidthCondition? containerGuard)
            {
                CompiledStyleRule compiled = containerGuard is { } widthCondition
                    ? CompiledStyleRule.ForContainerWidth(effective, decl, widthCondition, effectiveText)
                    : guard is null
                    ? new CompiledStyleRule(effective, decl, effectiveText)
                    : guard.Count == 1 && guard[0] is { MinWidth: double minWidth, MaxWidth: null, MinHeight: null, MaxHeight: null }
                        ? new CompiledStyleRule(effective, decl, effectiveText, minWidth)
                        : CompiledStyleRule.ForViewport(effective, decl, guard, effectiveText);
                int ri = rules.Count; rules.Add(compiled);
                if (locations is null) return;
                AddSourceLocation(CompiledSourceRecordKind.Rule, ri, 0, ownerOffset);
                for (int i = 0; i < decl.Count; i++) AddSourceLocation(CompiledSourceRecordKind.RuleDeclaration, ri, i, offsets![i]);
            }
        }

        void CheckSelectorBudget(string selector, int offset)
        {
            if (selector.Length > 1024 || selector.Count(c => c == ',') >= 16 || selector.Count(c => c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' ') > 64)
                Fail(offset, "Selector exceeds the prototype length or complexity limit.");
        }

        void ValidateCssComments(string text, int offset)
        {
            _ = CreateCssTextView(text, offset);
        }

        string CleanSelector(string text, int offset)
        {
            CssTextView view = CreateCssTextView(text, offset);
            string cleaned = view.Text;
            string unrepaired = view.UnrepairedText;
            long cleanedLength = 0, firstContent = -1, lastContentEnd = -1;
            long commas = 0, complexity = 0, complexityAtLastContent = 0, leadingComplexity = 0;
            foreach (char c in unrepaired)
            {
                if (c == ',') commas++;
                if (c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' ')
                {
                    complexity++;
                    if (firstContent < 0) leadingComplexity++;
                }
                if (!CssSelectedValueParser.IsCssWhitespace(c))
                {
                    if (firstContent < 0) firstContent = cleanedLength;
                    lastContentEnd = cleanedLength + 1;
                    complexityAtLastContent = complexity;
                }
                cleanedLength++;
            }
            long resultLength = firstContent < 0 ? 0 : lastContentEnd - firstContent;
            if (resultLength > 1024 || commas >= 16 || complexityAtLastContent - leadingComplexity > 64)
                Fail(offset, "Selector exceeds the prototype length or complexity limit.");
            if (firstContent < 0) return string.Empty;
            int first = 0, last = cleaned.Length;
            while (first < last && CssSelectedValueParser.IsCssWhitespace(cleaned[first])) first++;
            while (last > first && CssSelectedValueParser.IsCssWhitespace(cleaned[last - 1])) last--;
            string selector = cleaned[first..last];
            CheckSelectorBudget(selector, offset);
            return selector;
        }

        Selector ParseSelector(string selector, int offset)
        {
            try { return Selector.Parse(selector); }
            catch (Exception ex) { throw Error(offset, $"Unsupported selector: {ex.Message}"); }
        }

        string LowerNestedSelector(string child, string parent, int offset)
        {
            var branches = new List<string>(); int start = 0;
            while (start <= child.Length)
            {
                int comma = FindCssBoundary(child, start, ",", offset);
                int end = comma < 0 ? child.Length : comma;
                string branch = CssSelectedValueParser.TrimCssWhitespace(child[start..end]);
                if (branch.Length == 0 || branch[0] != '&') Fail(offset, "Every nested selector branch must begin with '&'.");
                int nestingTokens = 0;
                ScanCss(branch, 0, branch.Length, "", offset + start, (a, length, _, comment) =>
                {
                    // ScanCss groups ordinary characters into spans. Count literal
                    // ampersands in those spans, but ignore quoted and escaped spans.
                    if (!comment && branch[a] is not ('\\' or '\'' or '"'))
                        for (int i = a; i < a + length; i++) if (branch[i] == '&') nestingTokens++;
                });
                if (nestingTokens != 1) Fail(offset, "A nested selector branch must contain exactly one nesting token.");
                string suffix = branch[1..];
                if (suffix.Length > 0 && (char.IsLetterOrDigit(suffix[0]) || suffix[0] == '_' || suffix[0] == '-' || suffix[0] >= '\u0080'))
                    Fail(offset, "A nesting token must be followed by a compound suffix or combinator.");
                branches.Add(suffix);
                if (comma < 0) break;
                start = comma + 1;
            }
            long generatedLength = (long)branches.Count * (parent.Length + 5L) + branches.Sum(s => (long)s.Length) + branches.Count - 1;
            long generatedCommas = (long)branches.Count * parent.Count(c => c == ',') + branches.Sum(s => (long)s.Count(c => c == ',')) + branches.Count - 1;
            long generatedComplexity = (long)branches.Count * parent.Count(c => c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' ') +
                branches.Sum(s => (long)s.Count(c => c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' '));
            if (generatedLength > 1024 || generatedCommas >= 16 || generatedComplexity > 64)
                Fail(offset, "Selector exceeds the prototype length or complexity limit.");
            var output = new System.Text.StringBuilder((int)generatedLength);
            for (int i = 0; i < branches.Count; i++)
            {
                if (i > 0) output.Append(',');
                output.Append(":is(").Append(parent).Append(')').Append(branches[i]);
            }
            return output.ToString();
        }

        int ParseImport(string text, int nameEnd, int at, int baseOffset, string? containingIdentity)
        {
            int i = SkipImportTrivia(text, nameEnd, text.Length, baseOffset);
            if (i >= text.Length || text[i] is not ('\'' or '"'))
                Fail(baseOffset + at, relativeCssSource is null
                    ? "@import requires one quoted catalogue identity."
                    : "@import requires one quoted local stylesheet path.");
            string requested = ReadImportString(text, ref i, baseOffset);
            i = SkipImportTrivia(text, i, text.Length, baseOffset);
            if (i >= text.Length || text[i] != ';') Fail(baseOffset + at, "@import must end with a semicolon.");
            if (relativeCssSource is not null) relativeCssReferenceCount++;
            importOccurrences++;
            if (importOccurrences > 64) Fail(baseOffset + at, "CSS imports exceed 64 occurrences.");
            if (relativeCssSource is not null)
            {
                string resolved = relativeCssSource.ProjectRootMode
                    ? ResolveProjectRootImport(requested, baseOffset + at, "CSS import")
                    : ResolveImport(containingIdentity, requested, baseOffset + at);
                ParseRelativeStyleSheet(resolved, baseOffset + at, "CSS import");
            }
            else
            {
                string resolved = ResolveImport(containingIdentity!, requested, baseOffset + at);
                ParseCataloguedStyleSheet(resolved, baseOffset + at);
            }
            return i + 1;
        }

        void ParseRelativeStyleSheet(string requested, int referenceOffset, string referenceKind)
        {
            RelativeCssInput input;
            try { input = relativeCssSource!.ProjectRootMode ? relativeCssSource.ReadReference(activeFile, requested) : relativeCssSource.Read(requested); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException or OverflowException)
            {
                Fail(referenceOffset, $"Unable to read {referenceKind.ToLowerInvariant()} '{requested}': {error.Message}");
                return;
            }

            ExpandStyleSheet(new CssStyleSheetInput(input.Identity, input.Path, input.Text), referenceOffset);
        }

        void ParseCataloguedStyleSheet(string resolved, int referenceOffset)
        {
            if (!catalogue!.TryGetValue(resolved, out string? imported)) Fail(referenceOffset, $"CSS import '{resolved}' is not in the supplied catalogue.");
            ExpandStyleSheet(new CssStyleSheetInput(resolved, resolved, imported!), referenceOffset);
        }

        void ExpandStyleSheet(CssStyleSheetInput sheet, int referenceOffset)
        {
            if (!activeImports.Add(sheet.Identity))
                Fail(referenceOffset, $"CSS import cycle: {string.Join(" -> ", importChain.Append(sheet.Identity))}.");
            importChain.Add(sheet.Identity);
            importedDepth++;
            var oldSource = activeSource; var oldFile = activeFile; var oldIdentity = activeIdentity;
            try
            {
                if (importedDepth > 8) Fail(referenceOffset, "CSS import nesting exceeds 8 sheets.");
                expandedCssUnits = checked(expandedCssUnits + sheet.Text.Length);
                if (expandedCssUnits > 2_048_000) Fail(referenceOffset, "Expanded CSS exceeds 2,048,000 characters.");
                activeSource = sheet.Text; activeFile = sheet.DiagnosticPath; activeIdentity = sheet.Identity;
                ParseStyle(new InlineStyleSource(0, sheet.Text));
            }
            finally
            {
                activeSource = oldSource; activeFile = oldFile; activeIdentity = oldIdentity;
                importedDepth--; activeImports.Remove(sheet.Identity); importChain.RemoveAt(importChain.Count - 1);
            }
        }


        string ReadImportString(string text, ref int i, int baseOffset)
        {
            char quote = text[i++]; var result = new System.Text.StringBuilder();
            while (i < text.Length && text[i] != quote)
            {
                if (text[i] is '\r' or '\n' or '\f') Fail(baseOffset + i, "Unescaped newline in CSS import string.");
                if (text[i] != '\\') { result.Append(text[i++]); continue; }
                int escape = i++; if (i >= text.Length) Fail(baseOffset + escape, "Trailing CSS escape.");
                if (text[i] is '\r' or '\n' or '\f')
                {
                    if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    i++; continue;
                }
                int cp = ReadCssEscapedCodePoint(text, i, out int consumed);
                result.Append(char.ConvertFromUtf32(cp)); i += consumed;
            }
            if (i >= text.Length) Fail(baseOffset + i, "Unclosed CSS import string.");
            i++; return result.ToString();
        }

        string ResolveImport(string? containing, string requested, int offset, string referenceKind = "CSS import")
        {
            ValidateImportToken(requested, offset, referenceKind);
            var parts = containing is null ? new List<string>() : containing.Split('/').SkipLast(1).ToList();
            foreach (var segment in requested.Split('/'))
            {
                if (segment == ".") continue;
                if (segment == "..")
                {
                    if (parts.Count == 0)
                        Fail(offset, relativeCssSource is null
                            ? $"{referenceKind} escapes the catalogue root."
                            : $"{referenceKind} escapes the form directory.");
                    parts.RemoveAt(parts.Count - 1);
                }
                else parts.Add(segment);
            }
            string result = string.Join('/', parts);
            if (result.Length > 256 || !ValidIdentity(result)) Fail(offset, $"{referenceKind} resolves to an invalid catalogue identity.");
            return result;
        }

        string ResolveProjectRootImport(string requested, int offset, string referenceKind)
        {
            ValidateImportToken(requested, offset, referenceKind);
            if (requested.Length > 256) Fail(offset, $"{referenceKind} resolves to an invalid catalogue identity.");
            if (OperatingSystem.IsWindows() && requested.Split('/').Any(segment => segment is not ("." or "..") && segment.EndsWith(".", StringComparison.Ordinal)))
                Fail(offset, $"{referenceKind} identity contains a path segment ending in a dot, which Windows does not preserve.");
            return requested;
        }

        void ValidateImportToken(string requested, int offset, string referenceKind)
        {
            if (requested.Length == 0 || requested.Contains(':') || requested.Contains('\\') || requested.Contains('?') || requested.Contains('#') || requested.StartsWith('/') || requested.StartsWith("//", StringComparison.Ordinal))
                Fail(offset, $"Forbidden {referenceKind} identity.");
            foreach (string segment in requested.Split('/'))
                if (segment.Length == 0 || segment.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')))
                    Fail(offset, $"{referenceKind} identity contains unsupported characters.");
        }

        List<CompiledStyleValue> ParseDeclarations(string text, int offset, out List<int>? declarationOffsets,
            bool resolveInlineDuplicates = false, bool allowImportant = true)
        {
            var result = new List<CompiledStyleValue>();
            List<int>? offsets = locations is null ? null : [];
            int start = 0;
            while (start < text.Length)
            {
                int end = FindCssBoundary(text, start, ";", offset); if (end < 0) end = text.Length;
                string raw = text[start..end];
                int first = SkipLeadingCssTrivia(raw, 0, raw.Length, offset + start);
                int trailing = raw.Length;
                bool hasNonCssTrailingWhitespace = false;
                while (trailing > first && char.IsWhiteSpace(raw[trailing - 1]))
                {
                    hasNonCssTrailingWhitespace |= raw[trailing - 1] is not (' ' or '\t' or '\r' or '\n' or '\f');
                    trailing--;
                }
                string part = first == raw.Length ? string.Empty : raw[first..].TrimEnd();
                if (part.Length == 0) { start = end + 1; continue; }
                int declarationOffset = offset + start + first;
                int colon = FindCssBoundary(part, 0, ":", declarationOffset); if (colon < 1) Fail(declarationOffset, "Expected CSS property: value.");
                string rawKey = part[..colon];
                _ = CleanCss(rawKey, declarationOffset); // Validate the existing comment boundaries without joining identifiers.
                string key = ParseDeclarationName(rawKey, declarationOffset);
                bool customProperty = key.StartsWith("--", StringComparison.Ordinal);
                string rawAuthoredValue = raw[first..][(colon + 1)..];
                int rawValueOffset = declarationOffset + colon + 1;
                try
                {
                    CssTextView candidateView = CreateCssTextView(rawAuthoredValue, rawValueOffset, declarationValue: true);
                    string cleanedAuthoredValue = CleanCss(rawAuthoredValue, rawValueOffset, out _, out _,
                        declarationValue: true, existingView: candidateView);
                    bool authoredCandidate = customProperty || (key != "transition" &&
                        (IsVariableCapableLonghand(key) || IsVariableCapableShorthand(key) || key == "background") &&
                        (cleanedAuthoredValue.Contains("var", StringComparison.OrdinalIgnoreCase) || cleanedAuthoredValue.Contains('\\')));
                    string valuePart = authoredCandidate ? raw[first..] : part;
                    CssTextView rawValueView = authoredCandidate
                        ? candidateView
                        : CreateCssTextView(valuePart[(colon + 1)..], rawValueOffset, declarationValue: true);
                    string rawValue = CleanCss(valuePart[(colon + 1)..], rawValueOffset,
                        out int importantBang, out int rawImportantBang, existingView: rawValueView);
                    var stagedValues = new List<CompiledStyleValue>();
                    if (key == "gap" && (rawValueView.HasNonCssWhitespace || hasNonCssTrailingWhitespace))
                        throw new CssDeclarationRejectionException("'gap' expects one or two non-negative pixel lengths separated by CSS whitespace.");
                    if ((IsEdgeShorthand(key) || IsBorderShorthand(key) || IsFlexShorthand(key) || IsFlexFlowShorthand(key) || IsGridColumnShorthand(key)) &&
                        (rawValueView.HasNonCssWhitespace ||
                         (IsBorderShorthand(key) || IsFlexShorthand(key) || IsFlexFlowShorthand(key) || IsGridColumnShorthand(key)) && hasNonCssTrailingWhitespace))
                        throw new CssDeclarationRejectionException( key is "padding" or "margin"
                            ? $"Expected one to four non-negative pixel values for '{key}'."
                            : IsBorderShorthand(key)
                                ? $"Expected supported values separated by CSS whitespace for '{key}'."
                                : IsFlexShorthand(key)
                                    ? "Expected supported values separated by CSS whitespace for 'flex'."
                                    : IsFlexFlowShorthand(key)
                                        ? "Expected supported values separated by CSS whitespace for 'flex-flow'."
                                        : IsGridColumnShorthand(key)
                                            ? "Expected grid-column placements separated by at most one slash and CSS whitespace."
                                : $"Expected one to four supported values for '{key}'.");
                    int leadingTrim;
                    string value;
                    if (authoredCandidate)
                    {
                        leadingTrim = 0;
                        while (leadingTrim < rawValue.Length && CssSelectedValueParser.IsCssWhitespace(rawValue[leadingTrim])) leadingTrim++;
                        value = CssAuthoredTokens.TrimWhitespace(rawValue);
                    }
                    else
                    {
                        leadingTrim = rawValue.Length - rawValue.TrimStart().Length;
                        value = rawValue.Trim();
                    }
                    if (importantBang >= 0) importantBang -= leadingTrim;
                    bool important = StripImportant(ref value, importantBang, valuePart[(colon + 1)..], rawImportantBang, rawValueOffset);
                    if (important && !allowImportant)
                        Fail(declarationOffset, "The !important priority is unsupported in keyframes.");
                    StyleKeyword keyword = StyleKeyword.Value;
                    if (!value.Contains('\\'))
                        CssSelectedValueParser.TryGetStyleKeyword(CssSelectedValueParser.ClassifyCssWideIdentifier(value), out keyword);
                    else if (!rawValueView.HasNonCssWhitespace && !hasNonCssTrailingWhitespace)
                        CssSelectedValueParser.TryGetStyleKeyword(CssSelectedValueParser.ClassifyCssWideKeyword(value), out keyword);
                    string lower = value.ToLowerInvariant();
                    bool hasVariableReference = false;
                    CssAuthoredTokens? authoredTokens = null;
                    bool mayContainVariable = value.Contains("var", StringComparison.OrdinalIgnoreCase) || value.Contains('\\');
                    if (customProperty || key != "transition" && mayContainVariable && (key == "background" || IsVariableCapableLonghand(key) || IsVariableCapableShorthand(key)))
                    {
                        if (IsVariableCapableShorthand(key))
                        {
                            try
                            {
                                int framingLimit = Math.Max(1, value.Length);
                                var probe = CssAuthoredTokens.Create(value, maximumTokens: framingLimit, maximumCharacters: framingLimit);
                                hasVariableReference = probe.Tokens.Any(CssAuthoredTokens.IsVarFunction);
                                if (hasVariableReference) authoredTokens = CssAuthoredTokens.Create(value);
                            }
                            catch (FormatException ex) { throw Error(declarationOffset, ex.Message); }
                            if (hasVariableReference)
                            {
                                try { CssAuthoredTokens.ValidateVarFunctions(authoredTokens!); }
                                catch (FormatException ex) { throw new CssDeclarationRejectionException(ex.Message); }
                            }
                        }
                        else
                        {
                            try { authoredTokens = CssAuthoredTokens.Create(value); }
                            catch (FormatException ex) { throw Error(declarationOffset, ex.Message); }
                            try { CssAuthoredTokens.ValidateVarFunctions(authoredTokens); }
                            catch (FormatException ex) { throw new CssDeclarationRejectionException(ex.Message); }
                            hasVariableReference = authoredTokens.Tokens.Any(CssAuthoredTokens.IsVarFunction);
                        }
                    }
                    if (customProperty && keyword == StyleKeyword.Value && authoredTokens is not null)
                    {
                        var customKeyword = CssSelectedValueParser.ClassifyCssWideKeyword(value);
                        if (CssSelectedValueParser.TryGetStyleKeyword(customKeyword, out StyleKeyword customStyleKeyword))
                        {
                            keyword = customStyleKeyword;
                        }
                        else if (customKeyword is CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert or CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer)
                            throw new CssDeclarationRejectionException("The custom property value uses unsupported 'revert' or 'revert-layer'.");
                    }
                    if (keyword == StyleKeyword.Value && key != "font-family" && value.Contains('\\'))
                    {
                        bool hasNonCssWhitespace = rawValueView.HasNonCssWhitespace;
                        if (!hasNonCssWhitespace && !hasNonCssTrailingWhitespace &&
                            TryDecodeEscapedWideKeyword(value, out StyleKeyword escapedKeyword))
                            keyword = escapedKeyword;
                    }
                    bool escapedWideCandidate = value.Contains('\\') && TryDecodeEscapedWideKeyword(value, out _);
                    if (value.Contains('\\') && key is not ("font-family" or "box-shadow") && !escapedWideCandidate &&
                        (rawValueView.HasNonCssWhitespace || hasNonCssTrailingWhitespace))
                        throw new CssDeclarationRejectionException("Non-CSS whitespace is unsupported in escaped CSS values.");
                    if (key == "font-family" && !hasVariableReference)
                    {
                        if (value.Length > 512) Fail(declarationOffset, "Font family lists are limited to 512 characters.");
                        if (value.Split(',').Length > 16) Fail(declarationOffset, "Font family lists are limited to 16 families.");
                        try
                        {
                            (value, StyleKeyword decodedKeyword) = CssSelectedValueParser.NormalizeFontFamily(value, false);
                            if (decodedKeyword != StyleKeyword.Value) keyword = decodedKeyword;
                        }
                        catch (CssSelectedValueParser.CssFontFamilyLimitException ex) { Fail(declarationOffset, ex.Message); }
                        catch (Exception ex) when ((ex is FormatException or ArgumentException) && ex is not HtmlCompilationException) { throw new CssDeclarationRejectionException(ex.Message); }
                        if (keyword == StyleKeyword.Value && value.Split(',').Length > 16) Fail(declarationOffset, "Font family lists are limited to 16 families.");
                    }
                    if (keyword == StyleKeyword.Value && !customProperty && !hasVariableReference)
                    {
                        value = NormalizeDirectValueKeyword(key, value);
                        lower = value.ToLowerInvariant();
                    }
                    if (key == "animation")
                    {
                        AnimationRequest? request = null;
                        if (keyword == StyleKeyword.Value)
                        {
                            try { request = ParseAnimationRequest(value); }
                            catch (FormatException error) { throw Error(declarationOffset, error.Message); }
                        }
                        var animation = new CompiledStyleValue(key, keyword,
                            keyword == StyleKeyword.Value ? CompiledValue.From(request is null ? string.Empty : request.Name) : default, important);
                        stagedValues.Add(animation);
                        int mappedOffset = Math.Clamp(MapActiveOffset(declarationOffset), 0, activeSource.Length);
                        (int line, int column) = SourcePosition(activeSource, mappedOffset);
                        animationUses.Add(animation, new AnimationUse(request, activeFile, line, column));
                    }
                    else if (key == "text-decoration" && keyword == StyleKeyword.Value && lower == "none")
                    {
                        stagedValues.Add(new("-gubb-link-label-idle-underline-thickness", StyleKeyword.Value,
                            CompiledValue.From(0d), important));
                        stagedValues.Add(new("-gubb-link-label-pressed-underline-thickness", StyleKeyword.Value,
                            CompiledValue.From(0d), important));
                    }
                    else if (customProperty)
                    {
                        stagedValues.Add(new(key, keyword, keyword == StyleKeyword.Value ? CompiledValue.From(value) : default,
                            important, CompiledStyleDeclarationKind.CustomProperty));
                    }
                    else if (keyword == StyleKeyword.Value && hasVariableReference && IsVariableCapableLonghand(key))
                    {
                        stagedValues.Add(new(key, keyword, CompiledValue.From(value), important,
                            CompiledStyleDeclarationKind.DeferredLonghand));
                    }
                    else if (keyword == StyleKeyword.Value && hasVariableReference && IsVariableCapableShorthand(key))
                    {
                        stagedValues.Add(new(key, keyword, CompiledValue.From(value), important,
                            CompiledStyleDeclarationKind.DeferredShorthand));
                    }
                    else if (key == "gap" || key == "background" || IsBorderShorthand(key) || IsEdgeShorthand(key) || IsFlexShorthand(key) || IsFlexFlowShorthand(key) || IsGridColumnShorthand(key) || key == "overflow")
                    {
                        IReadOnlyList<(string Key, string Value, StyleKeyword Keyword)> expansions;
                        try { expansions = CssSelectedValueParser.ExpandShorthand(key, value, keyword, retainScalarGap: true, retainScalarBorderRadius: true); }
                        catch (CssSelectedValueParser.CssMathLimitException) { throw; }
                        catch (Exception ex) when (ex is FormatException or ArgumentException)
                        { throw new CssDeclarationRejectionException(ex.Message); }
                        foreach (var (expandedKey, expandedValue, expandedKeyword) in expansions)
                        {
                            CompiledValue expandedTyped = default;
                            if (expandedKeyword == StyleKeyword.Value)
                            {
                                try
                                {
                                    string expandedTypedValue = expandedKey == "background-color"
                                        ? NormalizeLonghandColour(expandedValue, hasNonCssTrailingWhitespace, rawValueView.HasNonCssWhitespace)
                                        : expandedValue;
                                    expandedTyped = ConvertTypedLonghand(expandedKey, expandedTypedValue, declarationOffset);
                                }
                                catch (Exception ex) when ((ex is FormatException or ArgumentException) && ex is not HtmlCompilationException) { throw new CssDeclarationRejectionException(ex.Message); }
                            }
                            stagedValues.Add(new(expandedKey, expandedKeyword, expandedTyped, important,
                                TypedKindForSpacing(expandedKey, expandedTyped)));
                        }
                    }
                    else
                    {
                        CompiledValue typed = default;
                        if (keyword == StyleKeyword.Value)
                        {
                            try
                            {
                                string typedValue = IsLonghandColour(key)
                                    ? NormalizeLonghandColour(value, hasNonCssTrailingWhitespace, rawValueView.HasNonCssWhitespace)
                                    : value;
                                typed = ConvertTypedLonghand(key, typedValue, declarationOffset);
                            }
                            catch (Exception ex) when ((ex is FormatException or ArgumentException) && ex is not HtmlCompilationException) { throw new CssDeclarationRejectionException(ex.Message); }
                        }
                        else if (!IsResetSupportedStyleKey(key)) throw new CssDeclarationRejectionException($"Unsupported CSS property '{key}'.");
                        stagedValues.Add(new(key, keyword, typed, important, TypedKindForSpacing(key, typed)));
                    }

                    result.AddRange(stagedValues);
                    if (offsets is not null)
                        for (int i = 0; i < stagedValues.Count; i++) offsets.Add(declarationOffset);
                }
                catch (CssSelectedValueParser.CssMathLimitException ex)
                {
                    throw Error(declarationOffset, ex.Message);
                }
                catch (CssDeclarationRejectionException ex)
                {
                    if (warningCollector is null) throw Error(declarationOffset, ex.Message);
                    int mapped = Math.Clamp(MapActiveOffset(declarationOffset), 0, activeSource.Length);
                    (int line, int column) = SourcePosition(activeSource, mapped);
                    warningCollector.Add(new(activeFile, line, column, $"Skipped unsupported or invalid CSS declaration: {ex.Message}"));
                }
                start = end + 1;
            }
            if (resolveInlineDuplicates)
            {
                int[] ordered = WinningInlineIndexes(result);
                if (offsets is not null) offsets = ordered.Select(i => offsets[i]).ToList();
                result = ordered.Select(i => result[i]).ToList();
            }
            declarationOffsets = offsets;
            return result;

            CompiledValue ConvertTypedLonghand(string key, string value, int declarationOffset) => key switch
            {
                "-gubb-choice-mark-image" => CompiledValue.From(ParseImage(value, declarationOffset, "choice mark")),
                "-gubb-listbox-file-image" => CompiledValue.From(ParseImage(value, declarationOffset, "listbox file")),
                "-gubb-listbox-folder-image" => CompiledValue.From(ParseImage(value, declarationOffset, "listbox folder")),
                "-gubb-caption-artwork-image" => CompiledValue.From(ParseArtworkImage(value, declarationOffset, "caption artwork")),
                "-gubb-button-artwork-image" => CompiledValue.From(ParseArtworkImage(value, declarationOffset, "button artwork")),
                "-gubb-rating-filled-image" => CompiledValue.From(ParseArtworkImage(value, declarationOffset, "rating filled-star artwork")),
                "-gubb-rating-empty-image" => CompiledValue.From(ParseArtworkImage(value, declarationOffset, "rating empty-star artwork")),
                _ => CssSelectedValueParser.Parse(key, value)
            };

            string ParseImage(string value, int declarationOffset, string role)
            {
                string source = value.Trim();
                if (source.Equals("none", StringComparison.OrdinalIgnoreCase)) return "none";
                if (!source.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !source.EndsWith(')'))
                    throw new FormatException($"-gubb-{role.Replace(' ', '-')}-image accepts none or one bounded PNG or SVG url().");
                source = source[4..^1].Trim();
                if (source.Length >= 2 && source[0] is '\'' or '"' && source[^1] == source[0])
                    source = source[1..^1];
                else if (source.Contains('\'') || source.Contains('"') || source.Any(char.IsWhiteSpace))
                    throw new FormatException($"A {role} PNG url() must be quoted when it contains whitespace.");

                const string pngDataPrefix = "data:image/png;base64,";
                const string svgDataPrefix = "data:image/svg+xml;base64,";
                if (source.StartsWith(pngDataPrefix, StringComparison.Ordinal))
                {
                    string payload = source[pngDataPrefix.Length..];
                    ValidatePngPayload(payload);
                    return payload;
                }
                if (source.StartsWith(svgDataPrefix, StringComparison.Ordinal))
                {
                    string payload = source[svgDataPrefix.Length..];
                    ValidateSvgPayload(payload);
                    return "svg:" + payload;
                }
                bool png = source.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
                bool svg = source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
                if (source.Length == 0 || source[0] == '/' || source.Contains('\\') || source.Contains(':') ||
                    source.Contains('?') || source.Contains('#') || source.Split('/').Any(segment => segment.Length == 0) || !(png || svg))
                    throw new FormatException($"A {role} image url() must be a bounded relative .png or .svg path, or matching data URI.");
                RelativeCssSource? cssSource = relativeCssSource;
                if (cssSource is null || !cssSource.ProjectRootMode)
                {
                    Fail(declarationOffset, $"Relative {role} image paths require file-backed compilation with an explicit project root.");
                    return "none";
                }
                try
                {
                    RelativeImageInput input = cssSource.ReadImageReference(activeFile, source);
                    return input.Format == RelativeImageFormat.Svg ? "svg:" + input.Payload : input.Payload;
                }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                { Fail(declarationOffset, $"The {role} image source is invalid: {error.Message}"); throw; }

                void ValidatePngPayload(string payload)
                {
                    if (!CanonicalPngPayload.IsValid(payload))
                        Fail(declarationOffset, $"A {role} PNG data URI must contain canonical padded base64 PNG data within the supported size.");
                    try { _ = CanonicalPngPayload.DecodeImage(payload); }
                    catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                    { Fail(declarationOffset, $"The {role} PNG is not supported: {error.Message}"); }
                }

                void ValidateSvgPayload(string payload)
                {
                    if (!CanonicalSvgPayload.IsValid(payload))
                        Fail(declarationOffset, $"A {role} SVG data URI must contain canonical padded base64 SVG data within the supported size.");
                    try { _ = Gubb.Assets.SvgImage.LoadSvg(Convert.FromBase64String(payload)); }
                    catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                    { Fail(declarationOffset, $"The {role} SVG is not supported: {error.Message}"); }
                }
            }

            string ParseArtworkImage(string value, int declarationOffset, string role)
            {
                string source = value.Trim();
                if (source.Equals("none", StringComparison.OrdinalIgnoreCase)) return "none";

                bool tintWithCurrentColor = false;
                int close = source.LastIndexOf(')');
                if (close >= 0 && source[(close + 1)..].Trim().Equals("currentColor", StringComparison.OrdinalIgnoreCase))
                {
                    tintWithCurrentColor = true;
                    source = source[..(close + 1)];
                }

                string payload = ParseImage(source, declarationOffset, role);
                return tintWithCurrentColor ? "mask:" + payload : payload;
            }

            static bool IsLonghandColour(string key) => key is "color" or "background-color" or
                "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or
                "-gubb-checkbox-focus-fallback-color" or "-gubb-radiobutton-focus-fallback-color" or
                "-gubb-control-focus-mark-color" or "-gubb-toggle-checked-dark-mark-ink" or
                "-gubb-toggle-checked-light-mark-ink" or "-gubb-progress-fill-color" or
                "-gubb-slider-track-top-edge-color" or "-gubb-slider-track-bottom-edge-color" or
                "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or "-gubb-choice-mark-color" or "-gubb-menu-check-color" or "-gubb-text-editor-frame-color" or
                "-gubb-text-editor-focus-frame-color" or "-gubb-text-editor-selection-background-color" or
                "-gubb-text-box-frame-color" or "-gubb-text-box-focus-frame-color" or
                "-gubb-text-editor-caret-color" or "-gubb-text-editor-placeholder-color" or "-gubb-text-editor-selection-color" or
                "-gubb-text-editor-highlight-comment-color" or "-gubb-text-editor-highlight-string-color" or
                "-gubb-text-editor-highlight-keyword-color" or "-gubb-text-editor-highlight-number-color" or
                "-gubb-text-editor-highlight-tag-color" or "-gubb-text-editor-highlight-entity-color" or
                "-gubb-text-editor-highlight-property-color" or "-gubb-text-editor-highlight-length-color" or
                "-gubb-text-editor-highlight-punctuation-color" or "-gubb-text-editor-highlight-attribute-color" or
                "-gubb-text-editor-highlight-value-color" or
                "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color";

            string NormalizeLonghandColour(string value, bool hasNonCssTrailingWhitespace, bool hasNonCssWhitespaceOutsideComments)
            {
                if (!value.Contains('\\')) return value;
                if (!TryReadCssValueIdentifier(value, 0, out int end, out string name) || end != value.Length) return value;
                if (!CssSelectedValueParser.TryNamedColour(name, out _)) return value;
                if (hasNonCssTrailingWhitespace || hasNonCssWhitespaceOutsideComments)
                    throw new FormatException("Escaped colour values may use only CSS whitespace separators.");
                return name;
            }

            string ParseDeclarationName(string rawName, int declarationOffset)
            {
                int i = SkipLeadingCssTrivia(rawName, 0, rawName.Length, declarationOffset);
                if (i >= rawName.Length || !WouldStartIdentifier(rawName, i))
                    Fail(declarationOffset, "Expected one CSS identifier as the property name.");

                var decoded = new System.Text.StringBuilder(rawName.Length);
                while (i < rawName.Length)
                {
                    if (rawName[i] == '\\')
                    {
                        if (i + 1 >= rawName.Length || IsCssNewline(rawName[i + 1]))
                            Fail(declarationOffset, "Invalid CSS escape in property name.");
                        int scalar = ReadCssEscapedCodePoint(rawName, i + 1, out int consumed);
                        decoded.Append(char.ConvertFromUtf32(scalar));
                        i += consumed + 1;
                        continue;
                    }

                    int next = ReadCodePoint(rawName, i, out int length);
                    if (!IsIdentifierCodePoint(next)) break;
                    decoded.Append(char.ConvertFromUtf32(next));
                    i += length;
                }

                int trailing = SkipLeadingCssTrivia(rawName, i, rawName.Length, declarationOffset);
                if (trailing != rawName.Length)
                    Fail(declarationOffset, "Expected one CSS identifier followed only by whitespace or comments.");
                string name = decoded.ToString();
                if (name.StartsWith("--", StringComparison.Ordinal) && !CssAuthoredTokens.IsCustomPropertyName(name))
                    Fail(declarationOffset, "A custom property name must contain at least one valid identifier character after '--'.");
                if (!name.StartsWith("--", StringComparison.Ordinal))
                    for (int index = 0; index < decoded.Length; index++)
                        if (decoded[index] is >= 'A' and <= 'Z') decoded[index] = (char)(decoded[index] + ('a' - 'A'));
                return decoded.ToString();
            }

            static bool WouldStartIdentifier(string text, int index)
            {
                int first = ReadCodePoint(text, index, out int firstLength);
                if (first == '-')
                {
                    int nextIndex = index + firstLength;
                    if (nextIndex >= text.Length) return false;
                    if (text[nextIndex] == '\\') return nextIndex + 1 < text.Length && !IsCssNewline(text[nextIndex + 1]);
                    int next = ReadCodePoint(text, nextIndex, out _);
                    return IsIdentifierStartCodePoint(next) || next == '-';
                }
                if (first == '\\') return index + 1 < text.Length && !IsCssNewline(text[index + 1]);
                return IsIdentifierStartCodePoint(first);
            }

            static bool IsIdentifierCodePoint(int codePoint) => IsIdentifierStartCodePoint(codePoint) || codePoint == '-' || codePoint is >= '0' and <= '9';
            static bool IsIdentifierStartCodePoint(int codePoint) => codePoint is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= 0x80;
            static bool IsCssNewline(char c) => c is '\n' or '\r' or '\f';

            static int ReadCodePoint(string text, int index, out int length)
            {
                char first = text[index];
                if (char.IsHighSurrogate(first) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                {
                    length = 2;
                    return char.ConvertToUtf32(first, text[index + 1]);
                }
                length = 1;
                return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
            }

            static bool IsBorderShorthand(string key) => key is "border" or "border-top" or "border-right" or "border-bottom" or "border-left";
            static bool IsFlexShorthand(string key) => key == "flex";
            static bool IsFlexFlowShorthand(string key) => key == "flex-flow";
            static bool IsGridColumnShorthand(string key) => key == "grid-column";
            static bool IsEdgeShorthand(string key) => key is "padding" or "margin" or "border-width" or "border-style" or "border-color" or "inset" or "border-radius";


        }

        bool StripImportant(ref string value, int bang, string rawValue, int rawBang, int rawOffset)
        {
            if (bang < 0 || rawBang < 0) return false;
            int index = SkipLeadingCssTrivia(rawValue, rawBang + 1, rawValue.Length, rawOffset);
            if (index >= rawValue.Length || !StartsIdentifier(rawValue, index)) return false;
            var identifier = new System.Text.StringBuilder();
            while (index < rawValue.Length)
            {
                int codePoint;
                if (rawValue[index] == '\\')
                {
                    if (index + 1 >= rawValue.Length || rawValue[index + 1] is '\n' or '\r' or '\f') return false;
                    codePoint = ReadCssEscapedCodePoint(rawValue, index + 1, out int consumed);
                    index += consumed + 1;
                }
                else
                {
                    char current = rawValue[index];
                    if (!IsIdentifierCharacter(current)) break;
                    if (char.IsHighSurrogate(current) && index + 1 < rawValue.Length && char.IsLowSurrogate(rawValue[index + 1]))
                    {
                        codePoint = char.ConvertToUtf32(current, rawValue[index + 1]); index += 2;
                    }
                    else { codePoint = current; index++; }
                }
                identifier.Append(char.ConvertFromUtf32(codePoint));
            }
            index = SkipLeadingCssTrivia(rawValue, index, rawValue.Length, rawOffset);
            string decoded = identifier.ToString();
            if (index != rawValue.Length || decoded.Length != "important".Length ||
                decoded.Any(c => c is not (>= 'A' and <= 'Z') and not (>= 'a' and <= 'z')) ||
                !decoded.Equals("important", StringComparison.OrdinalIgnoreCase)) return false;
            value = value[..bang].TrimEnd(); return true;

            static bool StartsIdentifier(string text, int start)
            {
                char first = text[start];
                if (first == '\\') return start + 1 < text.Length && text[start + 1] is not ('\n' or '\r' or '\f');
                if (first == '-')
                {
                    int next = start + 1;
                    if (next >= text.Length) return false;
                    if (text[next] == '\\') return next + 1 < text.Length && text[next + 1] is not ('\n' or '\r' or '\f');
                    return text[next] == '-' || char.IsLetter(text[next]) || text[next] == '_';
                }
                return char.IsLetter(first) || first == '_';
            }

            static bool IsIdentifierCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';
        }

        private static string NormalizeEscapedDimensionUnit(string value, bool allowRelativeUnits)
        {
            if (!TryReadCssNumberPrefix(value, 0, out int numberEnd, out _) || numberEnd >= value.Length || value[numberEnd] == '%') return value;
            if (!TryReadCssValueIdentifier(value, numberEnd, out int unitEnd, out string decoded) || unitEnd != value.Length)
                return value;
            if (!value.AsSpan(numberEnd, unitEnd - numberEnd).Contains('\\') || decoded.Any(c => c > 0x7F)) return value;

            string unit = decoded.ToLowerInvariant();
            bool absolute = unit is "px" or "cm" or "mm" or "q" or "in" or "pt" or "pc";
            if (unit != "px" && !absolute && !(allowRelativeUnits && unit is "em" or "rem")) return value;
            return value[..numberEnd] + unit;
        }

        private static bool TryReadCssNumberPrefix(string text, int start, out int end, out bool nonZeroMantissa)
        {
            int i = start;
            if (i < text.Length && text[i] is '+' or '-') i++;
            int integerStart = i;
            nonZeroMantissa = false;
            while (i < text.Length && char.IsAsciiDigit(text[i])) { nonZeroMantissa |= text[i] != '0'; i++; }
            bool hasDigits = i > integerStart;
            if (i < text.Length && text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                while (i < text.Length && char.IsAsciiDigit(text[i])) { nonZeroMantissa |= text[i] != '0'; i++; }
                hasDigits = true;
            }
            if (!hasDigits) { end = 0; nonZeroMantissa = false; return false; }
            if (i < text.Length && text[i] is 'e' or 'E')
            {
                int exponentEnd = i + 1;
                if (exponentEnd < text.Length && text[exponentEnd] is '+' or '-') exponentEnd++;
                int exponentDigits = exponentEnd;
                while (exponentEnd < text.Length && char.IsAsciiDigit(text[exponentEnd])) exponentEnd++;
                if (exponentEnd > exponentDigits) i = exponentEnd;
            }
            end = i;
            return true;
        }

        private static double AbsoluteLengthScale(string unit) => unit.ToLowerInvariant() switch
        {
            "px" => 1d,
            "cm" => 96d / 2.54d,
            "mm" => 96d / 25.4d,
            "q" => 96d / 101.6d,
            "in" => 96d,
            "pt" => 96d / 72d,
            "pc" => 16d,
            _ => 0d
        };

        private static (string Numeric, double Scale) AbsoluteLength(string text)
        {
            if (text.EndsWith("cm", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("cm"));
            if (text.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("mm"));
            if (text.EndsWith("q", StringComparison.OrdinalIgnoreCase)) return (text[..^1], AbsoluteLengthScale("q"));
            if (text.EndsWith("in", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("in"));
            if (text.EndsWith("pt", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("pt"));
            if (text.EndsWith("pc", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("pc"));
            return (text, 1d);
        }

        static double Number(string value, string unit, bool positive = false)
        {
            if (unit == "px" && CssSelectedValueParser.StartsWithMathFunction(value))
            {
                CssSelectedValueParser.CssMathValue expression = CssSelectedValueParser.ParseMathExpression(value);
                if (expression.Kind != CssSelectedValueParser.CssMathKind.Pixels || (positive ? expression.Value <= 0d : expression.Value < 0d))
                    throw new FormatException($"Expected a non-negative {unit} number{(positive ? " greater than zero" : "") }.");
                return expression.Value;
            }
            if (unit == "px") value = NormalizeEscapedDimensionUnit(value, allowRelativeUnits: false);
            bool hasUnit = value.EndsWith(unit, StringComparison.OrdinalIgnoreCase);
            string numeric = hasUnit ? value[..^unit.Length] : unit == "px" ? value : "";
            double scale = 1;
            bool hasAbsoluteUnit = false;
            if (unit == "px" && !hasUnit)
            {
                (numeric, scale) = AbsoluteLength(value);
                hasAbsoluteUnit = numeric.Length != value.Length;
            }
            bool unitlessZero = !hasUnit && !hasAbsoluteUnit && unit == "px" &&
                TryReadCssNumberPrefix(numeric, 0, out int numericEnd, out bool nonZeroMantissa) &&
                numericEnd == numeric.Length && !nonZeroMantissa;
            if (numeric.Length == 0 || !string.Equals(numeric, numeric.Trim(), StringComparison.Ordinal) ||
                !CssSelectedValueParser.TryParseCssNumber(numeric, out var number) ||
                (!hasUnit && !hasAbsoluteUnit && !unitlessZero) || (positive ? number <= 0 : number < 0))
                throw new FormatException($"Expected a non-negative {unit} number{(positive ? " greater than zero" : "") }.");
            double converted = scale == 1 ? number : number * scale;
            if (!double.IsFinite(converted))
                throw new FormatException($"The {unit} conversion is outside the supported numeric range.");
            return converted;

        }
        static double FlexFactor(string value)
        {
            if (!CssSelectedValueParser.TryParseCssNumber(value, out double factor) || factor < 0)
                throw new FormatException("Expected a finite non-negative CSS number.");
            return factor;
        }

    private static CompiledStyleDeclarationKind TypedKindForSpacing(string key, CompiledValue value) =>
        value.Kind == CompiledValueKind.LayoutLength && key is
            "gap" or "row-gap" or "column-gap" or "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
            "margin-left" or "margin-right" or "margin-top" or "margin-bottom"
            ? CompiledStyleDeclarationKind.TypedSpacing
            : CompiledStyleDeclarationKind.Typed;

    private (int Line, int Column) SourcePosition(string text, int offset) =>
        SourcePosition(text, offset, sourceLineStarts);

    private static (int Line, int Column) SourcePosition(string text, int offset, Dictionary<string, int[]> sourceLineStarts)
    {
        if (!sourceLineStarts.TryGetValue(text, out int[]? starts))
        {
            starts = SourceLineMap.BuildLineStarts(text);
            sourceLineStarts.Add(text, starts);
        }
        return SourceLineMap.Position(text, offset, starts);
    }

    private void AddSourceLocation(CompiledSourceRecordKind kind, int ownerIndex, int itemIndex, int offset)
    {
        (int line, int column) = SourcePosition(activeSource, offset, sourceLineStarts);
        locations!.Add(new(kind, ownerIndex, itemIndex, activeFile, line, column));
    }

    private void Fail(int offset, string message) => throw Error(offset, message);

    private int MapActiveOffset(int offset)
    {
        if (activeInlineAttributeOffset is not int attributeOffset) return offset;
        int rawOffset = activeInlineSourceOffsets is null
            ? Math.Clamp(offset, 0, activeInlineRawLength)
            : activeInlineSourceOffsets[Math.Clamp(offset, 0, activeInlineSourceOffsets.Length - 1)];
        return attributeOffset + rawOffset;
    }

    private HtmlCompilationException Error(int offset, string message)
    {
        int mapped = Math.Clamp(MapActiveOffset(offset), 0, activeSource.Length);
        if (activeIncludeSite is not null) message += $" ({activeIncludeSite}).";
        (int line, int column) = SourcePosition(activeSource, mapped, sourceLineStarts);
        return new(activeFile, line, column, message);
    }
}
