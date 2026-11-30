using System.Text.RegularExpressions;
using Gubb.Styling;

namespace Gubb.Controls;

public sealed partial class TextEditorHighlighting
{
    private enum HtmlRegionKind : byte { Html, Css, Plain }

    private readonly record struct HtmlRegion(int Start, int Length, HtmlRegionKind Kind);

    private readonly record struct HtmlTag(int NameStart, int NameLength, int AttributesStart,
        int EndExclusive, bool Closing, bool SelfClosing);

    private TextEditorHighlightingSnapshot CreateHtmlSnapshot(string text, long started, ref int work,
        bool[] boundaries)
    {
        var regions = new List<HtmlRegion>();
        int htmlStart = 0;
        int position = 0;
        while (position < text.Length)
        {
            if (!Charge(ref work, started))
                return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
            if (text[position] != '<') { position++; continue; }

            if (StartsWith(text, position, "<!--"))
            {
                int commentEnd = FindHtmlCommentEnd(text, position + 4, ref work, started);
                if (commentEnd < 0) break;
                position = commentEnd;
                continue;
            }

            if (!TryReadHtmlTag(text, position, ref work, started, out HtmlTag tag,
                    out bool incomplete, out bool parseBudgetExceeded))
            {
                if (parseBudgetExceeded)
                    return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                if (incomplete) break;
                position++;
                continue;
            }
            position = tag.EndExclusive;
            if (tag.Closing || tag.SelfClosing) continue;
            if (TagNameEquals(text, tag, "script"))
            {
                if (!TryFindRawCloseTag(text, position, "script", ref work, started,
                        out _, out int scriptEnd, out bool scriptTimedOut))
                {
                    if (scriptTimedOut)
                        return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                    position = text.Length;
                }
                else position = scriptEnd;
                continue;
            }
            if (!TagNameEquals(text, tag, "style")) continue;

            AddRegion(regions, htmlStart, tag.EndExclusive - htmlStart, HtmlRegionKind.Html);
            int bodyStart = tag.EndExclusive;
            bool cssBody = HasCssStyleType(text, tag, ref work, started, out bool typeTimedOut);
            if (typeTimedOut)
                return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
            bool foundClose = TryFindRawCloseTag(text, bodyStart, "style", ref work, started,
                out int closeStart, out int closeEnd, out bool timedOut);
            if (timedOut)
                return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
            int bodyEnd = foundClose ? closeStart : text.Length;
            AddRegion(regions, bodyStart, bodyEnd - bodyStart, cssBody ? HtmlRegionKind.Css : HtmlRegionKind.Plain);
            if (!foundClose)
            {
                htmlStart = text.Length;
                position = text.Length;
                break;
            }
            htmlStart = closeStart;
            position = closeEnd;
        }
        AddRegion(regions, htmlStart, text.Length - htmlStart, HtmlRegionKind.Html);

        var spans = new List<TextEditorHighlightingSnapshot.Span>();
        foreach (HtmlRegion region in regions)
        {
            Rule[]? rules = region.Kind switch
            {
                HtmlRegionKind.Html => _rules,
                HtmlRegionKind.Css => _embeddedCssRules,
                _ => null
            };
            if (rules is not null && !AppendRegionSpans(text, region, rules,
                    _builtInLanguage == TextEditorLanguage.Html && region.Kind == HtmlRegionKind.Html,
                    started, ref work, boundaries, spans,
                    out string? diagnostic))
                return TextEditorHighlightingSnapshot.Plain(diagnostic ?? "highlighting work budget exceeded");
        }

        if (!Charge(ref work, started))
            return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
        return TextEditorHighlightingSnapshot.FromOwnedSpans(spans.ToArray(), UseEditorForegroundForSelectedSpans);
    }

    private bool AppendRegionSpans(string text, HtmlRegion region, Rule[] rules, bool splitBuiltInTags,
        long started, ref int work,
        bool[] boundaries, List<TextEditorHighlightingSnapshot.Span> spans, out string? diagnostic)
    {
        diagnostic = null;
        if (region.Length == 0) return true;
        ReadOnlySpan<char> input = text.AsSpan(region.Start, region.Length);
        bool useBuiltInCssFinders = _builtInLanguage == TextEditorLanguage.Html && region.Kind == HtmlRegionKind.Css;
        int skipCssDoubleQuoteBefore = 0;
        int skipCssSingleQuoteBefore = 0;
        var candidates = new Candidate[rules.Length];
        var starts = new int[rules.Length];
        int cursor = 0;
        while (cursor <= input.Length)
        {
            int winner = -1;
            int bestIndex = int.MaxValue;
            int bestLength = 0;
            for (int i = 0; i < rules.Length; i++)
            {
                if (!Charge(ref work, started))
                {
                    diagnostic = "highlighting work budget exceeded";
                    return false;
                }
                if (!candidates[i].Ready || candidates[i].Success && candidates[i].Index < cursor)
                {
                    int searchAt = Math.Max(cursor, starts[i]);
                    while (true)
                    {
                        if (!Charge(ref work, started))
                        {
                            diagnostic = "highlighting work budget exceeded";
                            return false;
                        }
                        int matchIndex;
                        int matchLength;
                        bool matched;
                        if (useBuiltInCssFinders)
                        {
                            matched = FindBuiltInCssRule(input, i, searchAt,
                                ref skipCssDoubleQuoteBefore, ref skipCssSingleQuoteBefore, started,
                                out matchIndex, out matchLength, out bool timedOut);
                            if (timedOut)
                            {
                                diagnostic = "a regex match timed out";
                                return false;
                            }
                        }
                        else
                        {
                            var matches = rules[i].Regex.EnumerateMatches(input, searchAt);
                            matched = matches.MoveNext();
                            if (matched)
                            {
                                matchIndex = matches.Current.Index;
                                matchLength = matches.Current.Length;
                            }
                            else matchIndex = matchLength = 0;
                        }
                        if (!matched)
                        {
                            candidates[i] = new Candidate(true, false, -1, 0);
                            break;
                        }
                        if (matchLength == 0)
                        {
                            diagnostic = "a rule produced a zero-length match";
                            return false;
                        }
                        long endLong = (long)matchIndex + matchLength;
                        if (matchIndex < searchAt || matchIndex < 0 || endLong < matchIndex || endLong > input.Length)
                        {
                            diagnostic = "a rule produced invalid match bounds";
                            return false;
                        }
                        int absoluteStart = region.Start + matchIndex;
                        int absoluteEnd = region.Start + (int)endLong;
                        if (!boundaries[absoluteStart] || !boundaries[absoluteEnd])
                        {
                            int next = -1;
                            for (int boundary = absoluteStart + 1; boundary < boundaries.Length; boundary++)
                            {
                                if (!Charge(ref work, started))
                                {
                                    diagnostic = "highlighting work budget exceeded";
                                    return false;
                                }
                                if (boundaries[boundary]) { next = boundary; break; }
                            }
                            int nextRelative = next < 0 ? -1 : next - region.Start;
                            if (nextRelative <= searchAt || nextRelative > input.Length)
                            {
                                diagnostic = "a rule produced invalid match bounds";
                                return false;
                            }
                            searchAt = nextRelative;
                            starts[i] = searchAt;
                            continue;
                        }
                        candidates[i] = new Candidate(true, true, matchIndex, matchLength);
                        break;
                    }
                }
                if (candidates[i].Success && candidates[i].Index < bestIndex)
                {
                    bestIndex = candidates[i].Index;
                    bestLength = candidates[i].Length;
                    winner = i;
                }
            }
            if (winner < 0) break;
            if (spans.Count == MaximumSpans)
            {
                diagnostic = "highlighting span limit exceeded";
                return false;
            }
            int end = bestIndex + bestLength;
            HtmlTagSplitResult splitResult = HtmlTagSplitResult.Fallback;
            if (splitBuiltInTags && rules[winner].StyleName == "tag" && _htmlTagColour.HasValue && _htmlPunctuationColour.HasValue &&
                _htmlAttributeColour.HasValue && _htmlValueColour.HasValue)
            {
                splitResult = TryAppendBuiltInHtmlTagSpans(text, region.Start + bestIndex, end - bestIndex, started,
                    ref work, boundaries, spans);
                if (splitResult == HtmlTagSplitResult.Success)
                {
                    cursor = end;
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        if (!Charge(ref work, started))
                        {
                            diagnostic = "highlighting work budget exceeded";
                            return false;
                        }
                        if (candidates[i].Success && candidates[i].Index < cursor) candidates[i] = default;
                    }
                    continue;
                }
            }
            if (splitResult is HtmlTagSplitResult.BudgetExceeded or HtmlTagSplitResult.SpanLimitExceeded)
            {
                diagnostic = splitResult == HtmlTagSplitResult.SpanLimitExceeded
                    ? "highlighting span limit exceeded"
                    : "highlighting work budget exceeded";
                return false;
            }
            spans.Add(new TextEditorHighlightingSnapshot.Span(region.Start + bestIndex, region.Start + end,
                rules[winner].Colour));
            cursor = end;
            for (int i = 0; i < candidates.Length; i++)
            {
                if (!Charge(ref work, started))
                {
                    diagnostic = "highlighting work budget exceeded";
                    return false;
                }
                if (candidates[i].Success && candidates[i].Index < cursor) candidates[i] = default;
            }
        }
        return true;
    }

    private enum HtmlTagSplitResult : byte { Fallback, Success, BudgetExceeded, SpanLimitExceeded }

    private HtmlTagSplitResult TryAppendBuiltInHtmlTagSpans(string text, int start, int length, long started,
        ref int work, bool[] boundaries, List<TextEditorHighlightingSnapshot.Span> spans)
    {
        if (_htmlTagColour is not RgbColor tagColour ||
            _htmlPunctuationColour is not RgbColor punctuationColour ||
            _htmlAttributeColour is not RgbColor attributeColour ||
            _htmlValueColour is not RgbColor valueColour)
            return HtmlTagSplitResult.Fallback;

        int originalCount = spans.Count;
        bool spanLimitExceeded = false;
        if (!TryReadHtmlTag(text, start, ref work, started, out HtmlTag tag,
                out bool incomplete, out bool budgetExceeded) || incomplete || budgetExceeded ||
            tag.EndExclusive != start + length)
            return budgetExceeded ? HtmlTagSplitResult.BudgetExceeded : HtmlTagSplitResult.Fallback;

        int end = tag.EndExclusive - 1;
        if (!AddBuiltInHtmlSpan(start, tag.NameStart - start, punctuationColour, boundaries, spans,
                ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
        if (tag.NameLength > 0)
            if (!AddBuiltInHtmlSpan(tag.NameStart, tag.NameLength, tagColour, boundaries, spans,
                    ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;

        int position = tag.AttributesStart;
        while (position < end)
        {
            if (!Charge(ref work, started)) { budgetExceeded = true; goto Failed; }
            if (char.IsWhiteSpace(text[position])) { position++; continue; }
            if (text[position] == '/')
            {
                if (!AddBuiltInHtmlSpan(position++, 1, punctuationColour, boundaries, spans,
                        ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
                continue;
            }
            int attributeStart = position;
            while (position < end && !char.IsWhiteSpace(text[position]) && text[position] is not '=' and not '/')
            {
                if (!Charge(ref work, started)) { budgetExceeded = true; goto Failed; }
                position++;
            }
            if (position == attributeStart) { position++; continue; }
            if (!AddBuiltInHtmlSpan(attributeStart, position - attributeStart, attributeColour, boundaries, spans,
                    ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!Charge(ref work, started)) { budgetExceeded = true; goto Failed; }
                position++;
            }
            if (position >= end || text[position] != '=') continue;
            if (!AddBuiltInHtmlSpan(position++, 1, punctuationColour, boundaries, spans,
                    ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!Charge(ref work, started)) { budgetExceeded = true; goto Failed; }
                position++;
            }
            int valueStart = position;
            if (position < end && text[position] is '\'' or '"')
            {
                char quote = text[position++];
                while (position < end && text[position] != quote)
                {
                    if (!Charge(ref work, started)) { budgetExceeded = true; goto Failed; }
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
                    if (!Charge(ref work, started)) { budgetExceeded = true; goto Failed; }
                    position++;
                }
            }
            if (position > valueStart)
                if (!AddBuiltInHtmlSpan(valueStart, position - valueStart, valueColour, boundaries, spans,
                        ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
        }
        if (!AddBuiltInHtmlSpan(end, 1, punctuationColour, boundaries, spans,
                ref work, started, ref spanLimitExceeded, out budgetExceeded)) goto Failed;
        return HtmlTagSplitResult.Success;

    Failed:
        spans.RemoveRange(originalCount, spans.Count - originalCount);
        return spanLimitExceeded ? HtmlTagSplitResult.SpanLimitExceeded :
            budgetExceeded ? HtmlTagSplitResult.BudgetExceeded : HtmlTagSplitResult.Fallback;
    }

    private static bool AddBuiltInHtmlSpan(int start, int length, RgbColor colour, bool[] boundaries,
        List<TextEditorHighlightingSnapshot.Span> spans, ref int work, long started,
        ref bool spanLimitExceeded, out bool budgetExceeded)
    {
        budgetExceeded = !Charge(ref work, started);
        if (budgetExceeded) return false;
        if (spans.Count == MaximumSpans)
        {
            spanLimitExceeded = true;
            return false;
        }
        if (length <= 0) return true;
        if (length <= 0 || start < 0 || start + length >= boundaries.Length ||
            !boundaries[start] || !boundaries[start + length]) return false;
        spans.Add(new TextEditorHighlightingSnapshot.Span(start, start + length, colour));
        return true;
    }

    private static bool TryReadHtmlTag(string text, int start, ref int work, long started,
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
                if (!Charge(ref work, started)) { incomplete = true; budgetExceeded = true; return false; }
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
            if (!Charge(ref work, started)) { incomplete = true; budgetExceeded = true; return false; }
            nameEnd++;
        }

        char quote = '\0';
        int end = nameEnd;
        for (; end < length; end++)
        {
            if (!Charge(ref work, started)) { incomplete = true; budgetExceeded = true; return false; }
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
            if (!Charge(ref work, started)) { incomplete = true; budgetExceeded = true; return false; }
            beforeEnd--;
        }
        bool selfClosing = beforeEnd >= nameEnd && text[beforeEnd] == '/';
        tag = new HtmlTag(nameStart, nameEnd - nameStart, nameEnd, end + 1, closing, selfClosing);
        return true;
    }

    private static bool HasCssStyleType(string text, HtmlTag tag, ref int work, long started, out bool timedOut)
    {
        timedOut = false;
        int end = tag.EndExclusive - 1;
        bool typeSeen = false;
        bool cssType = false;
        int position = tag.AttributesStart;
        while (position < end)
        {
            if (!Charge(ref work, started)) { timedOut = true; return false; }
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!Charge(ref work, started)) { timedOut = true; return false; }
                position++;
            }
            if (position >= end || text[position] == '/') break;
            int nameStart = position;
            while (position < end && !char.IsWhiteSpace(text[position]) && text[position] is not '=' and not '/' and not '>')
            {
                if (!Charge(ref work, started)) { timedOut = true; return false; }
                position++;
            }
            if (position == nameStart) { position++; continue; }
            ReadOnlySpan<char> attributeName = text.AsSpan(nameStart, position - nameStart);
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                if (!Charge(ref work, started)) { timedOut = true; return false; }
                position++;
            }
            ReadOnlySpan<char> value = ReadOnlySpan<char>.Empty;
            if (position < end && text[position] == '=')
            {
                position++;
                while (position < end && char.IsWhiteSpace(text[position]))
                {
                    if (!Charge(ref work, started)) { timedOut = true; return false; }
                    position++;
                }
                if (position < end && text[position] is '\'' or '"')
                {
                    char quote = text[position++];
                    int valueStart = position;
                    while (position < end && text[position] != quote)
                    {
                        if (!Charge(ref work, started)) { timedOut = true; return false; }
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
                        if (!Charge(ref work, started)) { timedOut = true; return false; }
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

    private static bool TryFindRawCloseTag(string text, int start, string name, ref int work, long started,
        out int closeStart, out int closeEnd, out bool timedOut)
    {
        closeStart = closeEnd = -1;
        timedOut = false;
        for (int position = start; position < text.Length; position++)
        {
            if (!Charge(ref work, started)) { timedOut = true; return false; }
            if (text[position] != '<' || position + 2 >= text.Length || text[position + 1] != '/') continue;
            if (!StartsWithIgnoreCase(text, position + 2, name)) continue;
            int boundary = position + 2 + name.Length;
            if (boundary >= text.Length || !(text[boundary] == '>' || text[boundary] == '/' ||
                    char.IsWhiteSpace(text[boundary]))) continue;
            if (!TryReadHtmlTag(text, position, ref work, started, out HtmlTag tag,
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

    private static int FindHtmlCommentEnd(string text, int start, ref int work, long started)
    {
        for (int position = start; position + 2 < text.Length; position++)
        {
            if (!Charge(ref work, started)) return -1;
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

    private static void AddRegion(List<HtmlRegion> regions, int start, int length, HtmlRegionKind kind)
    {
        if (length > 0) regions.Add(new HtmlRegion(start, length, kind));
    }
}
