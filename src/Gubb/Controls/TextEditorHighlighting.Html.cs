using System.Text.RegularExpressions;
using Gubb.Styling;

namespace Gubb.Controls;

public sealed partial class TextEditorHighlighting
{
    private enum HtmlRegionKind : byte { Html, Css, Plain }

    private readonly record struct HtmlRegion(int Start, int Length, HtmlRegionKind Kind);

    private readonly record struct HtmlTag(int NameStart, int NameLength, int AttributesStart,
        int EndExclusive, bool Closing, bool SelfClosing);

    private TextEditorHighlightingSnapshot CreateHtmlSnapshot(string text, TextEditorHighlightingPassBudget budget,
        bool[] boundaries, bool captureRoles, CssLexicalCache? priorCache, CssEditMap? editMap, long revision,
        out TextEditorHighlightingRoleSnapshot? roles,
        out TextEditorHighlightingPassBudget? materializationBudget, out CssLexicalCache? lexicalCache)
    {
        roles = null;
        materializationBudget = null;
        lexicalCache = null;
        var regions = new List<HtmlRegion>();
        int htmlStart = 0;
        int position = 0;
        while (position < text.Length)
        {
            if (!budget.TryCharge(1)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            if (text[position] != '<') { position++; continue; }

            if (StartsWith(text, position, "<!--"))
            {
                int commentEnd = FindHtmlCommentEnd(text, position + 4, budget);
                if (commentEnd < 0) break;
                position = commentEnd;
                continue;
            }

            if (!TryReadHtmlTag(text, position, budget, out HtmlTag tag,
                    out bool incomplete, out bool parseBudgetExceeded))
            {
                if (parseBudgetExceeded)
                    return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                if (incomplete) break;
                position++;
                continue;
            }
            position = tag.EndExclusive;
            if (tag.Closing || tag.SelfClosing) continue;
            if (TagNameEquals(text, tag, "script"))
            {
                if (!TryFindRawCloseTag(text, position, "script", budget,
                        out _, out int scriptEnd, out bool scriptTimedOut))
                {
                    if (scriptTimedOut)
                        return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                    position = text.Length;
                }
                else position = scriptEnd;
                continue;
            }
            if (!TagNameEquals(text, tag, "style")) continue;

            if (!AddRegion(regions, htmlStart, tag.EndExclusive - htmlStart, HtmlRegionKind.Html, budget))
                return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            int bodyStart = tag.EndExclusive;
            bool cssBody = HasCssStyleType(text, tag, budget, out bool typeTimedOut);
            if (typeTimedOut)
                return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            bool foundClose = TryFindRawCloseTag(text, bodyStart, "style", budget,
                out int closeStart, out int closeEnd, out bool timedOut);
            if (timedOut)
                return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            int bodyEnd = foundClose ? closeStart : text.Length;
            if (!AddRegion(regions, bodyStart, bodyEnd - bodyStart, cssBody ? HtmlRegionKind.Css : HtmlRegionKind.Plain, budget))
                return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            if (!foundClose)
            {
                htmlStart = text.Length;
                position = text.Length;
                break;
            }
            htmlStart = closeStart;
            position = closeEnd;
        }
        if (!AddRegion(regions, htmlStart, text.Length - htmlStart, HtmlRegionKind.Html, budget))
            return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);

        var spans = new List<TextEditorHighlightingSnapshot.Span>();
        var roleSpans = captureRoles ? new List<TextEditorHighlightingRoleSnapshot.RoleSpan>() : null;
        var cssRegions = new List<CssRegionCache>();
        int priorRegionIndex = 0;
        IReadOnlyDictionary<string, RgbaColor>? cssColours = null;
        foreach (HtmlRegion region in regions)
        {
            if (region.Kind == HtmlRegionKind.Css)
            {
                if (cssColours is null)
                {
                    if (!budget.TryCharge(BuiltInStyleNames(TextEditorLanguage.Css).Length))
                        return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                    cssColours = GetBuiltInRoleColours();
                }
                CssRegionCache? prior = null;
                CssEditMap? localMap = null;
                bool unchanged = false;
                if (priorCache is { Strategy: TextEditorLanguage.Html } && editMap is not null)
                {
                    if (!FindPriorCssRegion(region, priorCache.Regions, ref priorRegionIndex, editMap, budget,
                            out prior, out localMap, out unchanged))
                        return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                }
                ReadOnlySpan<char> cssText = text.AsSpan(region.Start, region.Length);
                if (!TryCreateCssRegionData(cssText, region.Start, region.Start + region.Length, boundaries,
                        budget, prior, localMap, unchanged, out CssRegionCache? cssData, out string? cssDiagnostic))
                    return TextEditorHighlightingSnapshot.Plain(cssDiagnostic ?? budget.FailureDiagnostic);
                if (cssRegions.Count == cssRegions.Capacity && !GrowCssList(cssRegions, MaximumWork, budget) ||
                    !budget.TryCharge(1)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                cssRegions.Add(cssData!);
                var cssRoles = new List<TextEditorHighlightingRoleSnapshot.RoleSpan>();
                if (!TryAppendCssRoleSpansFromRoles(cssText, region.Start, cssData!.Roles, boundaries,
                        budget, cssRoles, out cssDiagnostic))
                    return TextEditorHighlightingSnapshot.Plain(cssDiagnostic ?? budget.FailureDiagnostic);
                foreach (TextEditorHighlightingRoleSnapshot.RoleSpan role in cssRoles)
                {
                    if (spans.Count == MaximumSpans)
                        return TextEditorHighlightingSnapshot.Plain(budget.IsHealthy ? "highlighting span limit exceeded" : budget.FailureDiagnostic);
                    if (spans.Count == spans.Capacity && !GrowCssList(spans, MaximumSpans, budget) ||
                        !budget.TryCharge(1)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                    if (!cssColours.TryGetValue(role.Role, out RgbaColor colour))
                        return TextEditorHighlightingSnapshot.Plain("The built-in CSS role colour is missing.");
                    spans.Add(new TextEditorHighlightingSnapshot.Span(role.Start, role.End, colour));
                    if (roleSpans is not null)
                    {
                        if (roleSpans.Count == MaximumSpans)
                            return TextEditorHighlightingSnapshot.Plain("highlighting span limit exceeded");
                        if (roleSpans.Count == roleSpans.Capacity && !GrowCssList(roleSpans, MaximumSpans, budget) ||
                            !budget.TryCharge(1)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
                        roleSpans.Add(role);
                    }
                }
                continue;
            }
            if (region.Kind == HtmlRegionKind.Html && !AppendBuiltInHtmlRegionSpans(text, region, budget, boundaries, spans, roleSpans, out string? diagnostic))
                return TextEditorHighlightingSnapshot.Plain(diagnostic ?? budget.FailureDiagnostic);
        }

        TextEditorHighlightingRoleSnapshot? completedRoles = null;
        if (roleSpans is not null)
        {
            if (!budget.TryCharge(roleSpans.Count)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            completedRoles = new TextEditorHighlightingRoleSnapshot(roleSpans.ToArray());
        }
        if (!budget.TryCharge(spans.Count)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
        TextEditorHighlightingSnapshot completedSnapshot = TextEditorHighlightingSnapshot.FromOwnedSpans(
            spans.ToArray(), UseEditorForegroundForSelectedSpans);
        if (!budget.TryCharge(cssRegions.Count)) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
        var candidateCache = new CssLexicalCache(text, revision, TextEditorLanguage.Html, cssRegions.ToArray());
        if (!budget.TryComplete()) return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
        roles = completedRoles;
        materializationBudget = completedRoles is null ? null : budget;
        lexicalCache = candidateCache;
        return completedSnapshot;
    }

    private static bool FindPriorCssRegion(HtmlRegion current, CssRegionCache[] priorRegions,
        ref int priorIndex, CssEditMap editMap, TextEditorHighlightingPassBudget budget,
        out CssRegionCache? prior, out CssEditMap? localMap,
        out bool unchanged)
    {
        prior = null;
        localMap = null;
        unchanged = false;
        while (priorIndex < priorRegions.Length)
        {
            if (!budget.TryCharge(1)) return false;
            CssRegionCache candidate = priorRegions[priorIndex];
            if (!TryMapCssRegion(candidate, editMap, out int mappedStart, out int mappedEnd))
            { priorIndex++; continue; }
            if (mappedEnd < current.Start) { priorIndex++; continue; }
            if (mappedStart > current.Start) return true;
            if (mappedStart != current.Start || mappedEnd != current.Start + current.Length)
            { priorIndex++; continue; }
            priorIndex++;
            prior = candidate;
            localMap = editMap.Slice(candidate.Start, candidate.End, current.Start,
                current.Start + current.Length, out unchanged);
            if (localMap is null) prior = null;
            return true;
        }
        return true;
    }

    private static bool TryMapCssRegion(CssRegionCache region, CssEditMap map, out int mappedStart, out int mappedEnd)
    {
        if (region.End <= map.PrefixLength)
        {
            mappedStart = region.Start;
            mappedEnd = region.End;
            return true;
        }
        if (region.Start >= map.OldSuffixStart)
        {
            mappedStart = region.Start + map.Shift;
            mappedEnd = region.End + map.Shift;
            return true;
        }
        if (region.Start < map.PrefixLength && region.End > map.OldSuffixStart)
        {
            mappedStart = region.Start;
            mappedEnd = region.End + map.Shift;
            return true;
        }
        mappedStart = mappedEnd = 0;
        return false;
    }

    private bool AppendBuiltInHtmlRegionSpans(string text, HtmlRegion region,
        TextEditorHighlightingPassBudget budget, bool[] boundaries,
        List<TextEditorHighlightingSnapshot.Span> spans,
        List<TextEditorHighlightingRoleSnapshot.RoleSpan>? roleSpans, out string? diagnostic)
    {
        diagnostic = null;
        if (_htmlCommentColour is not RgbaColor commentColour ||
            _htmlEntityColour is not RgbaColor entityColour ||
            _htmlTagColour is not RgbaColor tagColour)
        {
            diagnostic = "The built-in HTML role colours are incomplete.";
            return false;
        }

        int end = region.Start + region.Length;
        int position = region.Start;
        bool commentCloserMissing = false;
        while (position < end)
        {
            if (!budget.TryCharge(1)) { diagnostic = budget.FailureDiagnostic; return false; }
            char current = text[position];
            if (current == '<')
            {
                if (StartsWith(text, position, "<!--"))
                {
                    int commentEnd = commentCloserMissing ? -1 :
                        FindBuiltInHtmlCommentEnd(text, position + 4, end, budget);
                    if (commentEnd < 0)
                    {
                        if (!budget.IsHealthy) { diagnostic = budget.FailureDiagnostic; return false; }
                        commentCloserMissing = true;
                        position++;
                        continue;
                    }
                    if (!boundaries[position] || !boundaries[commentEnd])
                    {
                        if (!MovePastInvalidBuiltInMatch(position, boundaries, budget,
                                out position, out diagnostic)) return false;
                        continue;
                    }
                    if (!AppendBuiltInHtmlSpan(position, commentEnd, commentColour, "comment", budget,
                            boundaries, spans, roleSpans, out diagnostic)) return false;
                    position = commentEnd;
                    continue;
                }

                if (TryReadBuiltInHtmlTag(text, position, end, budget,
                        out int tagEnd, out bool tagBudgetExceeded))
                {
                    if (!boundaries[position] || !boundaries[tagEnd])
                    {
                        if (!MovePastInvalidBuiltInMatch(position, boundaries, budget,
                                out position, out diagnostic)) return false;
                        continue;
                    }
                    HtmlTagSplitResult splitResult = TryAppendBuiltInHtmlTagSpans(text, position,
                        tagEnd - position, budget, boundaries, spans, roleSpans);
                    if (splitResult == HtmlTagSplitResult.BudgetExceeded)
                    { diagnostic = budget.FailureDiagnostic; return false; }
                    if (splitResult == HtmlTagSplitResult.SpanLimitExceeded)
                    { diagnostic = "highlighting span limit exceeded"; return false; }
                    if (splitResult == HtmlTagSplitResult.Fallback &&
                        !AppendBuiltInHtmlSpan(position, tagEnd, tagColour, "tag", budget,
                            boundaries, spans, roleSpans, out diagnostic)) return false;
                    position = tagEnd;
                    continue;
                }
                if (tagBudgetExceeded) { diagnostic = budget.FailureDiagnostic; return false; }
            }
            else if (current == '&')
            {
                if (TryReadBuiltInHtmlEntity(text, position, end, budget,
                        out int entityEnd, out bool entityBudgetExceeded))
                {
                    if (!boundaries[position] || !boundaries[entityEnd])
                    {
                        if (!MovePastInvalidBuiltInMatch(position, boundaries, budget,
                                out position, out diagnostic)) return false;
                        continue;
                    }
                    if (!AppendBuiltInHtmlSpan(position, entityEnd, entityColour, "entity", budget,
                            boundaries, spans, roleSpans, out diagnostic)) return false;
                    position = entityEnd;
                    continue;
                }
                if (entityBudgetExceeded) { diagnostic = budget.FailureDiagnostic; return false; }
            }
            position++;
        }
        return true;
    }

    private bool AppendBuiltInHtmlSpan(int start, int end, RgbaColor colour, string role,
        TextEditorHighlightingPassBudget budget, bool[] boundaries,
        List<TextEditorHighlightingSnapshot.Span> spans,
        List<TextEditorHighlightingRoleSnapshot.RoleSpan>? roleSpans, out string? diagnostic)
    {
        bool spanLimitExceeded = false;
        if (AddBuiltInHtmlSpan(start, end - start, colour, role, boundaries, spans,
                roleSpans, budget, ref spanLimitExceeded, out bool budgetExceeded))
        { diagnostic = null; return true; }
        diagnostic = spanLimitExceeded ? "highlighting span limit exceeded" :
            budgetExceeded ? budget.FailureDiagnostic : "The built-in HTML span is not grapheme-aligned.";
        return false;
    }

    private static int FindBuiltInHtmlCommentEnd(string text, int start, int limit,
        TextEditorHighlightingPassBudget budget)
    {
        for (int position = start; position + 2 < limit; position++)
        {
            if (!budget.TryCharge(1)) return -1;
            if (text[position] == '-' && text[position + 1] == '-' && text[position + 2] == '>')
                return position + 3;
        }
        return -1;
    }

    private static bool MovePastInvalidBuiltInMatch(int start, bool[] boundaries,
        TextEditorHighlightingPassBudget budget, out int position, out string? diagnostic)
    {
        position = start + 1;
        diagnostic = null;
        while (position < boundaries.Length)
        {
            if (!budget.TryCharge(1)) { diagnostic = budget.FailureDiagnostic; return false; }
            if (boundaries[position]) return true;
            position++;
        }
        return true;
    }

    private static bool TryReadBuiltInHtmlTag(string text, int start, int limit,
        TextEditorHighlightingPassBudget budget, out int endExclusive, out bool budgetExceeded)
    {
        endExclusive = start;
        budgetExceeded = false;
        int position = start + 1;
        if (position < limit && text[position] == '/')
        {
            if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
            position++;
        }
        if (position >= limit || !IsAsciiLetter(text[position])) return false;
        if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
        position++;
        while (position < limit && IsHtmlNameCharacter(text[position]))
        {
            if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
            position++;
        }

        while (position < limit)
        {
            if (text[position] == '>') { endExclusive = position + 1; return true; }
            if (text[position] == '/' && position + 1 < limit && text[position + 1] == '>')
            { endExclusive = position + 2; return true; }

            int whitespaceStart = position;
            while (position < limit && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            if (position < limit && text[position] == '>') { endExclusive = position + 1; return true; }
            if (position + 1 < limit && text[position] == '/' && text[position + 1] == '>')
            { endExclusive = position + 2; return true; }
            if (position == whitespaceStart || position >= limit || !IsHtmlAttributeStart(text[position])) return false;

            if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
            position++;
            while (position < limit && IsHtmlAttributeCharacter(text[position]))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            int attributeEnd = position;
            while (position < limit && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            if (position >= limit || text[position] != '=')
            {
                position = attributeEnd;
                continue;
            }
            if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
            position++;
            while (position < limit && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            if (position >= limit) return false;
            if (text[position] is '\'' or '"')
            {
                char quote = text[position];
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
                while (position < limit && text[position] != quote)
                {
                    if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                    position++;
                }
                if (position >= limit) return false;
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            else
            {
                int valueStart = position;
                while (position < limit && IsHtmlUnquotedValueCharacter(text[position]))
                {
                    if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                    position++;
                }
                if (position == valueStart) return false;
            }
        }
        return false;
    }

    private static bool TryReadBuiltInHtmlEntity(string text, int start, int limit,
        TextEditorHighlightingPassBudget budget, out int endExclusive, out bool budgetExceeded)
    {
        endExclusive = start;
        budgetExceeded = false;
        int position = start + 1;
        if (position >= limit) return false;
        if (text[position] == '#')
        {
            if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
            position++;
            bool hexadecimal = position < limit && text[position] == 'x';
            if (hexadecimal)
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            int digits = position;
            while (position < limit && (hexadecimal
                       ? text[position] is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f'
                       : text[position] is >= '0' and <= '9'))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                position++;
            }
            if (position == digits) return false;
        }
        else
        {
            if (!IsAsciiLetter(text[position])) return false;
            int nameLength = 0;
            while (position < limit && IsAsciiLetterOrDigit(text[position]))
            {
                if (nameLength == 32) return false;
                if (!budget.TryCharge(1)) { budgetExceeded = true; return false; }
                nameLength++;
                position++;
            }
        }
        if (position >= limit || text[position] != ';') return false;
        endExclusive = position + 1;
        return true;
    }

    private static bool IsHtmlAttributeStart(char value) => IsAsciiLetter(value) || value is '_' or ':';

    private static bool IsHtmlAttributeCharacter(char value) =>
        IsAsciiLetter(value) || value is >= '0' and <= '9' or ':' or '.' or '_' or '-';

    private static bool IsHtmlUnquotedValueCharacter(char value) =>
        !char.IsWhiteSpace(value) && value is not '\'' and not '"' and not '=' and not '<' and not '>' and not '`';

    private static bool IsAsciiLetterOrDigit(char value) => IsAsciiLetter(value) || value is >= '0' and <= '9';

    private enum HtmlTagSplitResult : byte { Fallback, Success, BudgetExceeded, SpanLimitExceeded }

    private HtmlTagSplitResult TryAppendBuiltInHtmlTagSpans(string text, int start, int length,
        TextEditorHighlightingPassBudget budget, bool[] boundaries, List<TextEditorHighlightingSnapshot.Span> spans,
        List<TextEditorHighlightingRoleSnapshot.RoleSpan>? roleSpans)
    {
        if (_htmlTagColour is not RgbaColor tagColour ||
            _htmlPunctuationColour is not RgbaColor punctuationColour ||
            _htmlAttributeColour is not RgbaColor attributeColour ||
            _htmlValueColour is not RgbaColor valueColour)
            return HtmlTagSplitResult.Fallback;

        int originalCount = spans.Count;
        int originalRoleCount = roleSpans?.Count ?? 0;
        bool spanLimitExceeded = false;
        if (!TryReadHtmlTag(text, start, budget, out HtmlTag tag,
                out bool incomplete, out bool budgetExceeded) || incomplete || budgetExceeded ||
            tag.EndExclusive != start + length)
            return budgetExceeded ? HtmlTagSplitResult.BudgetExceeded : HtmlTagSplitResult.Fallback;

        int end = tag.EndExclusive - 1;
        if (!AddBuiltInHtmlSpan(start, tag.NameStart - start, punctuationColour, "punctuation", boundaries, spans, roleSpans,
                budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
        if (tag.NameLength > 0)
            if (!AddBuiltInHtmlSpan(tag.NameStart, tag.NameLength, tagColour, "tag", boundaries, spans, roleSpans,
                    budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;

        int position = tag.AttributesStart;
        while (position < end)
        {
            if (!budget.TryCharge(1)) { budgetExceeded = true; goto Failed; }
            if (char.IsWhiteSpace(text[position])) { position++; continue; }
            if (text[position] == '/')
            {
                if (!AddBuiltInHtmlSpan(position++, 1, punctuationColour, "punctuation", boundaries, spans, roleSpans,
                        budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
                continue;
            }
            int attributeStart = position;
            while (position < end && !char.IsWhiteSpace(text[position]) && text[position] is not '=' and not '/')
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; goto Failed; }
                position++;
            }
            if (position == attributeStart) { position++; continue; }
            if (!AddBuiltInHtmlSpan(attributeStart, position - attributeStart, attributeColour, "attribute", boundaries, spans, roleSpans,
                    budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; goto Failed; }
                position++;
            }
            if (position >= end || text[position] != '=') continue;
            if (!AddBuiltInHtmlSpan(position++, 1, punctuationColour, "punctuation", boundaries, spans, roleSpans,
                    budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { budgetExceeded = true; goto Failed; }
                position++;
            }
            int valueStart = position;
            if (position < end && text[position] is '\'' or '"')
            {
                char quote = text[position++];
                while (position < end && text[position] != quote)
                {
                    if (!budget.TryCharge(1)) { budgetExceeded = true; goto Failed; }
                    position++;
                }
                if (position < end) position++;
            }
            else
            {
                // Once an attribute assignment has started, a trailing slash belongs
                // to the unquoted value. The existing tag parser remains authoritative
                // for structural `/>` punctuation when no assignment consumed it.
                while (position < end && !char.IsWhiteSpace(text[position]))
                {
                    if (!budget.TryCharge(1)) { budgetExceeded = true; goto Failed; }
                    position++;
                }
            }
            if (position > valueStart)
                if (!AddBuiltInHtmlSpan(valueStart, position - valueStart, valueColour, "value", boundaries, spans, roleSpans,
                        budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
        }
        if (!AddBuiltInHtmlSpan(end, 1, punctuationColour, "punctuation", boundaries, spans, roleSpans,
                budget, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
        return HtmlTagSplitResult.Success;

    Failed:
        spans.RemoveRange(originalCount, spans.Count - originalCount);
        if (roleSpans is not null)
            roleSpans.RemoveRange(originalRoleCount, roleSpans.Count - originalRoleCount);
        return spanLimitExceeded ? HtmlTagSplitResult.SpanLimitExceeded :
            budgetExceeded ? HtmlTagSplitResult.BudgetExceeded : HtmlTagSplitResult.Fallback;
    }

    private bool AddBuiltInHtmlSpan(int start, int length, RgbaColor colour, string role, bool[] boundaries,
        List<TextEditorHighlightingSnapshot.Span> spans,
        List<TextEditorHighlightingRoleSnapshot.RoleSpan>? roleSpans, TextEditorHighlightingPassBudget budget,
        ref bool spanLimitExceeded, out bool budgetExceeded)
    {
        budgetExceeded = !budget.TryCharge(1);
        if (budgetExceeded) return false;
        if (spans.Count == MaximumSpans)
        {
            spanLimitExceeded = true;
            return false;
        }
        if (length <= 0) return true;
        if (length <= 0 || start < 0 || start + length >= boundaries.Length ||
            !boundaries[start] || !boundaries[start + length]) return false;
        if (spans.Count == spans.Capacity && !GrowCssList(spans, MaximumSpans, budget) ||
            !budget.TryCharge(1)) { budgetExceeded = true; return false; }
        spans.Add(new TextEditorHighlightingSnapshot.Span(start, start + length, colour));
        if (roleSpans is not null)
        {
            if (roleSpans.Count == MaximumSpans) { spanLimitExceeded = true; return false; }
            if (roleSpans.Count == roleSpans.Capacity && !GrowCssList(roleSpans, MaximumSpans, budget) ||
                !budget.TryCharge(1)) { budgetExceeded = true; return false; }
            roleSpans.Add(new TextEditorHighlightingRoleSnapshot.RoleSpan(start, start + length, role));
        }
        return true;
    }

    private bool TryReadHtmlTag(string text, int start, TextEditorHighlightingPassBudget budget,
        out HtmlTag tag, out bool incomplete, out bool budgetExceeded)
    {
        tag = default;
        incomplete = false;
        budgetExceeded = false;
        int length = text.Length;
        int nameStart = start + 1;
        if (nameStart < length && text[nameStart] is '!' or '?')
        {
            char declarationQuote = '\0';
            for (int declarationEnd = nameStart + 1; declarationEnd < length; declarationEnd++)
            {
                if (!budget.TryCharge(1)) { incomplete = true; budgetExceeded = true; return false; }
                char current = text[declarationEnd];
                if (declarationQuote != '\0')
                {
                    if (current == declarationQuote) declarationQuote = '\0';
                }
                else if (current is '\'' or '"') declarationQuote = current;
                else if (current == '>')
                {
                    tag = new HtmlTag(nameStart, 0, declarationEnd, declarationEnd + 1, false, false);
                    return true;
                }
            }
            incomplete = true;
            return false;
        }
        bool closing = nameStart < length && text[nameStart] == '/';
        if (closing) nameStart++;
        if (nameStart >= length || !IsAsciiLetter(text[nameStart])) return false;
        int nameEnd = nameStart + 1;
        while (nameEnd < length && IsHtmlNameCharacter(text[nameEnd]))
        {
            if (!budget.TryCharge(1)) { incomplete = true; budgetExceeded = true; return false; }
            nameEnd++;
        }

        char quote = '\0';
        int end = nameEnd;
        for (; end < length; end++)
        {
            if (!budget.TryCharge(1)) { incomplete = true; budgetExceeded = true; return false; }
            char current = text[end];
            if (quote != '\0')
            {
                if (current == quote) quote = '\0';
                continue;
            }
            if (current is '\'' or '"') { quote = current; continue; }
            if (current == '>') break;
        }
        if (end == length) { incomplete = true; return false; }

        int beforeEnd = end - 1;
        while (beforeEnd >= nameEnd && char.IsWhiteSpace(text[beforeEnd]))
        {
            if (!budget.TryCharge(1)) { incomplete = true; budgetExceeded = true; return false; }
            beforeEnd--;
        }
        bool selfClosing = beforeEnd >= nameEnd && text[beforeEnd] == '/';
        tag = new HtmlTag(nameStart, nameEnd - nameStart, nameEnd, end + 1, closing, selfClosing);
        return true;
    }

    private bool HasCssStyleType(string text, HtmlTag tag, TextEditorHighlightingPassBudget budget, out bool timedOut)
    {
        timedOut = false;
        int end = tag.EndExclusive - 1;
        bool typeSeen = false;
        bool cssType = false;
        int position = tag.AttributesStart;
        while (position < end)
        {
            if (!budget.TryCharge(1)) { timedOut = true; return false; }
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { timedOut = true; return false; }
                position++;
            }
            if (position >= end || text[position] == '/') break;
            int nameStart = position;
            while (position < end && !char.IsWhiteSpace(text[position]) && text[position] is not '=' and not '/' and not '>')
            {
                if (!budget.TryCharge(1)) { timedOut = true; return false; }
                position++;
            }
            if (position == nameStart) { position++; continue; }
            ReadOnlySpan<char> attributeName = text.AsSpan(nameStart, position - nameStart);
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!budget.TryCharge(1)) { timedOut = true; return false; }
                position++;
            }
            ReadOnlySpan<char> value = ReadOnlySpan<char>.Empty;
            if (position < end && text[position] == '=')
            {
                position++;
                while (position < end && char.IsWhiteSpace(text[position]))
                {
                    if (!budget.TryCharge(1)) { timedOut = true; return false; }
                    position++;
                }
                if (position < end && text[position] is '\'' or '"')
                {
                    char quote = text[position++];
                    int valueStart = position;
                    while (position < end && text[position] != quote)
                    {
                        if (!budget.TryCharge(1)) { timedOut = true; return false; }
                        position++;
                    }
                    value = text.AsSpan(valueStart, position - valueStart);
                    if (position < end) position++;
                }
                else
                {
                    int valueStart = position;
                    while (position < end && !char.IsWhiteSpace(text[position]) && text[position] != '>')
                    {
                        if (!budget.TryCharge(1)) { timedOut = true; return false; }
                        position++;
                    }
                    value = text.AsSpan(valueStart, position - valueStart);
                }
            }
            if (!typeSeen && attributeName.Equals("type", StringComparison.OrdinalIgnoreCase))
            {
                typeSeen = true;
                cssType = value.Equals("text/css", StringComparison.OrdinalIgnoreCase);
            }
        }
        return !typeSeen || cssType;
    }

    private bool TryFindRawCloseTag(string text, int start, string name, TextEditorHighlightingPassBudget budget,
        out int closeStart, out int closeEnd, out bool timedOut)
    {
        closeStart = closeEnd = -1;
        timedOut = false;
        for (int position = start; position < text.Length; position++)
        {
            if (!budget.TryCharge(1)) { timedOut = true; return false; }
            if (text[position] != '<' || position + 2 >= text.Length || text[position + 1] != '/') continue;
            if (!StartsWithIgnoreCase(text, position + 2, name)) continue;
            int boundary = position + 2 + name.Length;
            if (boundary >= text.Length || !(text[boundary] == '>' || text[boundary] == '/' ||
                    char.IsWhiteSpace(text[boundary]))) continue;
            if (!TryReadHtmlTag(text, position, budget, out HtmlTag tag,
                    out _, out bool parseBudgetExceeded))
            {
                if (parseBudgetExceeded) timedOut = true;
                return false;
            }
            if (!tag.Closing || !TagNameEquals(text, tag, name)) continue;
            closeStart = position;
            closeEnd = tag.EndExclusive;
            return true;
        }
        return false;
    }

    private int FindHtmlCommentEnd(string text, int start, TextEditorHighlightingPassBudget budget)
    {
        for (int position = start; position + 2 < text.Length; position++)
        {
            if (!budget.TryCharge(1)) return -1;
            if (text[position] == '-' && text[position + 1] == '-' && text[position + 2] == '>')
                return position + 3;
        }
        return -1;
    }

    private static bool TagNameEquals(string text, HtmlTag tag, string name)
    {
        int boundary = tag.NameStart + tag.NameLength;
        return text.AsSpan(tag.NameStart, tag.NameLength).Equals(name, StringComparison.OrdinalIgnoreCase) &&
            boundary < text.Length && (text[boundary] == '>' || text[boundary] == '/' || char.IsWhiteSpace(text[boundary]));
    }

    private static bool StartsWith(string text, int position, string value) =>
        position >= 0 && position + value.Length <= text.Length && text.AsSpan(position, value.Length).SequenceEqual(value);

    private static bool StartsWithIgnoreCase(string text, int position, string value) =>
        position >= 0 && position + value.Length <= text.Length &&
        text.AsSpan(position, value.Length).Equals(value, StringComparison.OrdinalIgnoreCase);

    private static bool IsAsciiLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsHtmlNameCharacter(char value) => IsAsciiLetter(value) || value is >= '0' and <= '9' or ':' or '-';

    private static bool AddRegion(List<HtmlRegion> regions, int start, int length, HtmlRegionKind kind,
        TextEditorHighlightingPassBudget budget)
    {
        if (length <= 0) return true;
        if (regions.Count == MaximumWork || regions.Count == regions.Capacity &&
            !GrowCssList(regions, MaximumWork, budget) || !budget.TryCharge(1)) return false;
        regions.Add(new HtmlRegion(start, length, kind));
        return true;
    }
}
