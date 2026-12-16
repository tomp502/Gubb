using System.Diagnostics;

namespace Gubb.Controls;

public sealed partial class TextEditorHighlighting
{
    internal enum CssTokenKind : byte
    {
        Whitespace, Comment, Ident, Function, AtKeyword, Hash, String, BadString, Url, BadUrl,
        Number, Percentage, Dimension, UnicodeRange, Delim, Colon, Semicolon, Comma,
        OpenParen, CloseParen, OpenBracket, CloseBracket, OpenBrace, CloseBrace, Cdo, Cdc
    }

    private enum CssRole : byte { Foreground, Comment, String, Property, Length }
    private enum CssBoundary : byte { End, Semicolon, OpenBrace, CloseBrace }

    internal readonly record struct CssToken(CssTokenKind Kind, int Start, int End,
        int ValueStart = -1, int ValueEnd = -1, bool CustomName = false, bool FontFaceName = false,
        bool UnicodeRangeName = false);

    internal sealed class CssLexicalCache(string source, long revision, TextEditorLanguage strategy, CssRegionCache[] regions)
    {
        internal string Source { get; } = source;
        internal long Revision { get; } = revision;
        internal TextEditorLanguage Strategy { get; } = strategy;
        internal CssRegionCache[] Regions { get; } = regions;
    }

    internal sealed class CssRegionCache(int start, int end, CssToken[] tokens, byte[] roles, int[] checkpoints)
    {
        internal int Start { get; } = start;
        internal int End { get; } = end;
        internal CssToken[] Tokens { get; } = tokens;
        internal byte[] Roles { get; } = roles;
        internal int[] Checkpoints { get; } = checkpoints;
    }

    internal sealed class CssEditMap(string oldSource, long oldRevision, int newLength,
        int prefixLength, int oldSuffixStart, int newSuffixStart, int sourceOffset = 0, int oldLengthOverride = -1)
    {
        internal string OldSource { get; } = oldSource;
        internal long OldRevision { get; } = oldRevision;
        internal int OldLength => oldLengthOverride >= 0 ? oldLengthOverride : OldSource.Length - SourceOffset;
        internal int SourceOffset { get; } = sourceOffset;
        internal int NewLength { get; } = newLength;
        internal int PrefixLength { get; } = prefixLength;
        internal int OldSuffixStart { get; } = oldSuffixStart;
        internal int NewSuffixStart { get; } = newSuffixStart;
        internal int Shift => NewLength - OldLength;

        internal static bool TryCreate(string oldSource, string newSource, long oldRevision,
            TextEditDelta? singleDelta, EditGroup? group, bool undo,
            TextEditorHighlightingPassBudget budget, out CssEditMap? editMap)
        {
            editMap = null;
            if (singleDelta is null && (group is null || group.Deltas.Count == 0)) return true;
            int currentLength = oldSource.Length;
            int prefixLength = currentLength;
            int suffixLength = currentLength;
            bool valid = true;
            bool Apply(int offset, int removedLength, int insertedLength)
            {
                if (!budget.TryCharge(1)) return false;
                if (offset < 0 || removedLength < 0 || insertedLength < 0 ||
                    offset > currentLength || removedLength > currentLength - offset)
                { valid = false; return true; }
                prefixLength = Math.Min(prefixLength, offset);
                suffixLength = Math.Min(suffixLength, currentLength - offset - removedLength);
                long nextLength = (long)currentLength - removedLength + insertedLength;
                if (nextLength < 0 || nextLength > int.MaxValue) { valid = false; return true; }
                currentLength = (int)nextLength;
                return true;
            }

            if (singleDelta is TextEditDelta delta)
            {
                if (!Apply(delta.Offset, delta.Removed.Length, delta.Inserted.Length)) return false;
            }
            else if (undo)
            {
                for (int index = group!.Deltas.Count - 1; index >= 0; index--)
                {
                    TextEditDelta item = group.Deltas[index];
                    if (!Apply(item.Offset, item.Inserted.Length, item.Removed.Length)) return false;
                    if (!valid) break;
                }
            }
            else
            {
                foreach (TextEditDelta item in group!.Deltas)
                {
                    if (!Apply(item.Offset, item.Removed.Length, item.Inserted.Length)) return false;
                    if (!valid) break;
                }
            }
            if (!valid || currentLength != newSource.Length) return true;
            editMap = new CssEditMap(oldSource, oldRevision, newSource.Length, prefixLength,
                oldSource.Length - suffixLength, newSource.Length - suffixLength);
            return true;
        }

        internal CssEditMap? Slice(int oldStart, int oldEnd, int newStart, int newEnd, out bool unchanged)
        {
            unchanged = false;
            if (oldEnd <= PrefixLength)
            {
                if (newStart != oldStart || newEnd != oldEnd) return null;
                unchanged = true;
                int length = oldEnd - oldStart;
                return new CssEditMap(OldSource, OldRevision, length, length, length, length, oldStart, length);
            }
            if (oldStart >= OldSuffixStart)
            {
                if (newStart != oldStart + Shift || newEnd != oldEnd + Shift) return null;
                unchanged = true;
                int length = oldEnd - oldStart;
                return new CssEditMap(OldSource, OldRevision, length, length, length, length, oldStart, length);
            }
            if (oldStart >= PrefixLength || oldEnd <= OldSuffixStart ||
                newStart != oldStart || newEnd != oldEnd + Shift) return null;
            int oldLength = oldEnd - oldStart;
            int newLength = newEnd - newStart;
            int prefix = PrefixLength - oldStart;
            int oldSuffix = OldSuffixStart - oldStart;
            int newSuffix = NewSuffixStart - newStart;
            if (prefix < 0 || prefix > oldLength || oldSuffix < prefix || oldSuffix > oldLength ||
                newSuffix < prefix || newSuffix > newLength) return null;
            return new CssEditMap(OldSource, OldRevision, newLength,
                prefix, oldSuffix, newSuffix, oldStart, oldLength);
        }

        internal bool TryMapCheckpoint(int oldOffset, out int newOffset)
        {
            if (oldOffset == 0) { newOffset = 0; return true; }
            if (oldOffset < PrefixLength) { newOffset = oldOffset; return true; }
            if (oldOffset >= OldSuffixStart) { newOffset = oldOffset + Shift; return true; }
            newOffset = 0;
            return false;
        }
    }

    private readonly record struct CssNameFacts(bool CustomName, bool IsUrl, bool IsFontFace,
        bool IsUnicodeRangeName);

    private TextEditorHighlightingSnapshot CreateBuiltInCssSyntaxSnapshot(string text, long started, int work,
        bool[] graphemeBoundaries, bool captureRoles, long revision, CssLexicalCache? priorCache,
        string? previousText, long previousRevision, TextEditDelta? singleDelta, EditGroup? group, bool undo,
        out TextEditorHighlightingRoleSnapshot? roles,
        out TextEditorHighlightingPassBudget? materializationBudget, out CssLexicalCache? lexicalCache)
    {
        roles = null;
        materializationBudget = null;
        lexicalCache = null;
        var budget = new TextEditorHighlightingPassBudget(started, work, MaximumWork, _passTimeout);
        if (!TryCreateCssEditMap(priorCache, previousText, previousRevision, text,
                singleDelta, group, undo, budget, out CssEditMap? editMap))
            return CssBudgetFallback(budget);
        var roleSpans = new List<TextEditorHighlightingRoleSnapshot.RoleSpan>();
        CssRegionCache? prior = priorCache is { Strategy: TextEditorLanguage.Css } && priorCache.Regions.Length == 1
            ? priorCache.Regions[0] : null;
        bool unchanged = false;
        CssEditMap? localMap = prior is null ? null : editMap?.Slice(0, prior.End, 0, text.Length, out unchanged);
        bool unchangedRegion = prior is not null && editMap is not null && localMap is not null && unchanged;
        if (!TryCreateCssRegionData(text.AsSpan(), 0, text.Length, graphemeBoundaries, budget,
                prior, localMap, unchangedRegion, out CssRegionCache? region, out string? diagnostic) ||
            !TryAppendCssRoleSpansFromRoles(text.AsSpan(), 0, region!.Roles, graphemeBoundaries,
                budget, roleSpans, out diagnostic))
            return TextEditorHighlightingSnapshot.Plain(diagnostic ?? budget.FailureDiagnostic);

        if (!budget.TryCharge(roleSpans.Count))
            return CssBudgetFallback(budget);
        var builtRoles = new TextEditorHighlightingRoleSnapshot(roleSpans.ToArray());
        if (captureRoles)
        {
            roles = builtRoles;
            if (!budget.TryComplete())
            {
                roles = null;
                return CssBudgetFallback(budget);
            }
            materializationBudget = budget;
            if (!budget.TryCharge(1)) { roles = null; materializationBudget = null; return CssBudgetFallback(budget); }
            lexicalCache = new CssLexicalCache(text, revision, TextEditorLanguage.Css, [region!]);
            if (!budget.TryComplete()) { roles = null; materializationBudget = null; lexicalCache = null; return CssBudgetFallback(budget); }
            return TextEditorHighlightingSnapshot.FromOwnedSpans([], UseEditorForegroundForSelectedSpans);
        }
        if (!budget.TryCharge(BuiltInRoleColourCount)) return CssBudgetFallback(budget);
        TextEditorHighlightingSnapshot snapshot = MaterializeRoleSnapshot(builtRoles, GetBuiltInRoleColours(),
            UseEditorForegroundForSelectedSpans, budget);
        if (snapshot.Diagnostic is null)
        {
            if (!budget.TryCharge(1)) return CssBudgetFallback(budget);
            lexicalCache = new CssLexicalCache(text, revision, TextEditorLanguage.Css, [region!]);
            if (!budget.TryComplete()) { lexicalCache = null; return CssBudgetFallback(budget); }
        }
        else { roles = null; }
        return snapshot;
    }

    private static TextEditorHighlightingSnapshot CssBudgetFallback(TextEditorHighlightingPassBudget budget) =>
        TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);

    private static string CssRoleName(CssRole role) => role switch
    {
        CssRole.Comment => "comment",
        CssRole.String => "string",
        CssRole.Property => "property",
        CssRole.Length => "length",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static bool TryAppendCssRoleSpans(ReadOnlySpan<char> text, int origin, bool[] graphemeBoundaries,
        TextEditorHighlightingPassBudget budget, List<TextEditorHighlightingRoleSnapshot.RoleSpan> roleSpans,
        out string? diagnostic)
    {
        if (!TryCreateCssRegionData(text, origin, origin + text.Length, graphemeBoundaries,
                budget, null, null, unchanged: false, out CssRegionCache? data, out diagnostic)) return false;
        return TryAppendCssRoleSpansFromRoles(text, origin, data!.Roles, graphemeBoundaries,
            budget, roleSpans, out diagnostic);
    }

    private static bool TryCreateCssRegionData(ReadOnlySpan<char> text, int absoluteStart, int absoluteEnd,
        bool[] graphemeBoundaries, TextEditorHighlightingPassBudget budget, CssRegionCache? prior,
        CssEditMap? editMap, bool unchanged, out CssRegionCache? data, out string? diagnostic)
    {
        data = null;
        diagnostic = null;
        if (unchanged && prior is not null)
        {
            if (!budget.TryCharge(1)) { diagnostic = budget.FailureDiagnostic; return false; }
            data = new CssRegionCache(absoluteStart, absoluteEnd, prior.Tokens, prior.Roles, prior.Checkpoints);
            return true;
        }
        if (!budget.TryCharge(text.Length)) { diagnostic = budget.FailureDiagnostic; return false; }
        var sourceRoles = new byte[text.Length];
        var tokens = new List<CssToken>();
        var checkpoints = new List<int>();
        if (!budget.TryCharge(1)) { diagnostic = budget.FailureDiagnostic; return false; }
        checkpoints.Add(0);
        int scanPosition = 0;
        int firstIndex = 0;
        if (prior is not null && editMap is not null && editMap.NewLength == text.Length &&
            editMap.OldLength == prior.Roles.Length)
        {
            int restart = 0;
            foreach (int checkpoint in prior.Checkpoints)
            {
                if (!budget.TryCharge(1)) { diagnostic = budget.FailureDiagnostic; return false; }
                if (checkpoint < editMap.PrefixLength && checkpoint > restart) restart = checkpoint;
            }
            firstIndex = CopyCssPrefix(prior, restart, tokens, sourceRoles, checkpoints, budget);
            if (firstIndex < 0) { diagnostic = budget.FailureDiagnostic; return false; }
            scanPosition = restart;
        }
        if (!ClassifyCssTokens(text, tokens, sourceRoles, ref scanPosition, firstIndex, budget,
                prior, editMap, checkpoints, out _))
        { diagnostic = budget.FailureDiagnostic; return false; }
        if (!budget.TryCharge(tokens.Count) || !budget.TryCharge(checkpoints.Count))
        { diagnostic = budget.FailureDiagnostic; return false; }
        data = new CssRegionCache(absoluteStart, absoluteEnd, tokens.ToArray(), sourceRoles, checkpoints.ToArray());
        return true;
    }

    private static int CopyCssPrefix(CssRegionCache prior, int checkpoint, List<CssToken> tokens,
        byte[] roles, List<int> checkpoints, TextEditorHighlightingPassBudget budget)
    {
        int count = 0;
        while (count < prior.Tokens.Length)
        {
            if (!budget.TryCharge(1)) return -1;
            if (prior.Tokens[count].End > checkpoint) break;
            count++;
        }
        if (!budget.TryCharge(checkpoint)) return -1;
        Array.Copy(prior.Roles, 0, roles, 0, checkpoint);
        for (int index = 0; index < count; index++)
        {
            if (tokens.Count == tokens.Capacity && !GrowCssList(tokens, MaximumWork, budget) ||
                !budget.TryCharge(1)) return -1;
            tokens.Add(prior.Tokens[index]);
        }
        foreach (int priorCheckpoint in prior.Checkpoints)
        {
            if (priorCheckpoint > checkpoint) break;
            if (checkpoints.Count == checkpoints.Capacity && !GrowCssList(checkpoints, MaximumWork, budget) ||
                !budget.TryCharge(1)) return -1;
            if (checkpoints[^1] != priorCheckpoint) checkpoints.Add(priorCheckpoint);
        }
        return count;
    }

    private static bool TryAppendCssRoleSpansFromRoles(ReadOnlySpan<char> text, int origin, byte[] sourceRoles,
        bool[] graphemeBoundaries, TextEditorHighlightingPassBudget budget,
        List<TextEditorHighlightingRoleSnapshot.RoleSpan> roleSpans, out string? diagnostic)
    {
        diagnostic = null;
        if (text.Length == 0) return true;

        int regionEnd = origin + text.Length;
        int position = 0;
        if (!graphemeBoundaries[origin])
        {
            int next = NextDocumentBoundary(origin, graphemeBoundaries, budget);
            if (next < 0) { diagnostic = budget.IsHealthy ? "grapheme boundary scan failed" : budget.FailureDiagnostic; return false; }
            if (next >= regionEnd) return true;
            position = next - origin;
        }
        while (position < text.Length)
        {
            int absoluteStart = origin + position;
            int end = NextDocumentBoundary(absoluteStart, graphemeBoundaries, budget);
            if (end < 0) { diagnostic = budget.IsHealthy ? "grapheme boundary scan failed" : budget.FailureDiagnostic; return false; }
            if (end > regionEnd) break;
            CssRole role = (CssRole)sourceRoles[position];
            if (role != CssRole.Foreground)
            {
                int runEnd = end;
                while (runEnd < regionEnd)
                {
                    int next = NextDocumentBoundary(runEnd, graphemeBoundaries, budget);
                    if (next < 0) { diagnostic = budget.IsHealthy ? "grapheme boundary scan failed" : budget.FailureDiagnostic; return false; }
                    if (next > regionEnd) break;
                    if ((CssRole)sourceRoles[runEnd - origin] != role) break;
                    runEnd = next;
                }
                if (roleSpans.Count == MaximumSpans)
                { diagnostic = "highlighting span limit exceeded"; return false; }
                if (roleSpans.Count == roleSpans.Capacity && !GrowCssList(roleSpans, MaximumSpans, budget) ||
                    !budget.TryCharge(1))
                { diagnostic = budget.FailureDiagnostic; return false; }
                roleSpans.Add(new TextEditorHighlightingRoleSnapshot.RoleSpan(absoluteStart, runEnd, CssRoleName(role)));
                end = runEnd;
            }
            position = end - origin;
        }
        return true;
    }

    private static int NextDocumentBoundary(int position, bool[] boundaries, TextEditorHighlightingPassBudget budget)
    {
        int next = position + 1;
        while (next < boundaries.Length && !boundaries[next])
        {
            if (!budget.TryCharge(1)) return -1;
            next++;
        }
        if (next >= boundaries.Length || !budget.TryCharge(1)) return -1;
        return next;
    }

    private static bool TryTokenizeCss(ReadOnlySpan<char> text, List<CssToken> tokens,
        TextEditorHighlightingPassBudget budget, bool unicodeRangesAllowed = false)
    {
        int position = 0;
        return TryEnsureCssTokens(text, tokens, budget, ref position, int.MaxValue, unicodeRangesAllowed, out bool reachedEnd) && reachedEnd;
    }

    private static bool TryEnsureCssTokens(ReadOnlySpan<char> text, List<CssToken> tokens,
        TextEditorHighlightingPassBudget budget, ref int position, int minimumTokenCount,
        bool unicodeRangesAllowed, out bool reachedEnd)
    {
        reachedEnd = false;
        while (position < text.Length && tokens.Count < minimumTokenCount)
        {
            int start = position;
            int current = ReadCssCodePoint(text, position, out int currentLength);
            if (!budget.TryCharge(currentLength)) return false;

            if (current == '/' && PeekCssCodePoint(text, position + currentLength, budget) == '*')
            {
                position += currentLength + 1;
                while (position < text.Length)
                {
                    int value = ReadCssCodePoint(text, position, out int length);
                    if (!budget.TryCharge(length)) return false;
                    if (value == '*' && PeekCssCodePoint(text, position + length, budget) == '/')
                    {
                        position += length + 1;
                        break;
                    }
                    position += length;
                }
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.Comment, start, position), budget)) return false;
                continue;
            }

            if (IsCssWhitespace(current))
            {
                position += currentLength;
                while (position < text.Length)
                {
                    int value = ReadCssCodePoint(text, position, out int length);
                    if (!budget.TryCharge(length)) return false;
                    if (!IsCssWhitespace(value)) break;
                    position += length;
                }
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.Whitespace, start, position), budget)) return false;
                continue;
            }

            if (current is '"' or '\'')
            {
                if (!ConsumeCssString(text, ref position, current, budget, out bool bad)) return false;
                if (!AddCssToken(tokens, new CssToken(bad ? CssTokenKind.BadString : CssTokenKind.String,
                        start, position), budget)) return false;
                continue;
            }

            if (current == '<' && StartsWithCss(text, position, "<!--", budget))
            {
                position += 4;
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.Cdo, start, position), budget)) return false;
                continue;
            }
            if (current == '-' && StartsWithCss(text, position, "-->", budget))
            {
                position += 3;
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.Cdc, start, position), budget)) return false;
                continue;
            }

            if (unicodeRangesAllowed && (current == 'u' || current == 'U') &&
                StartsCssUnicodeRange(text, position, budget))
            {
                if (!ConsumeCssUnicodeRange(text, ref position, budget)) return false;
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.UnicodeRange, start, position), budget)) return false;
                continue;
            }

            if (WouldStartCssNumber(text, position, budget))
            {
                if (!ConsumeCssNumber(text, ref position, budget, out CssTokenKind numericKind)) return false;
                if (numericKind == CssTokenKind.Number && WouldStartCssIdent(text, position, budget))
                {
                    _ = ConsumeCssName(text, ref position, budget, out bool success);
                    if (!success) return false;
                    numericKind = CssTokenKind.Dimension;
                }
                else if (numericKind == CssTokenKind.Number && PeekCssCodePoint(text, position, budget) == '%')
                {
                    if (!ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
                    numericKind = CssTokenKind.Percentage;
                }
                if (!AddCssToken(tokens, new CssToken(numericKind, start, position), budget)) return false;
                continue;
            }

            if (current == '@' && WouldStartCssIdent(text, position + currentLength, budget))
            {
                position += currentLength;
                CssNameFacts facts = ConsumeCssName(text, ref position, budget, out bool success);
                if (!success) return false;
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.AtKeyword, start, position,
                        FontFaceName: facts.IsFontFace), budget)) return false;
                continue;
            }

            if (current == '#' && (IsCssNameCodePoint(PeekCssCodePoint(text, position + currentLength, budget)) ||
                                   IsValidCssEscape(text, position + currentLength, budget)))
            {
                position += currentLength;
                _ = ConsumeCssName(text, ref position, budget, out bool success);
                if (!success) return false;
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.Hash, start, position), budget)) return false;
                continue;
            }

            if (WouldStartCssIdent(text, position, budget))
            {
                CssNameFacts facts = ConsumeCssName(text, ref position, budget, out bool success);
                if (!success) return false;
                if (PeekCssCodePoint(text, position, budget) == '(')
                {
                    int open = position;
                    if (facts.IsUrl)
                    {
                        position++;
                        if (!ConsumeCssWhitespace(text, ref position, budget)) return false;
                        int first = PeekCssCodePoint(text, position, budget);
                        int afterFirst = CssNextPosition(text, position, budget);
                        if (!budget.IsHealthy) return false;
                        int second = PeekCssCodePoint(text, afterFirst, budget);
                        bool quotedUrl = first is '"' or '\'' || IsCssWhitespace(first) && (second is '"' or '\'');
                        if (!quotedUrl)
                        {
                            if (!ConsumeCssUrl(text, start, ref position, budget, out CssToken urlToken)) return false;
                            if (!AddCssToken(tokens, new CssToken(CssTokenKind.Function, start, open), budget)) return false;
                            if (!AddCssToken(tokens, urlToken, budget)) return false;
                            continue;
                        }
                    }
                    else
                    {
                        if (!AddCssToken(tokens, new CssToken(CssTokenKind.Function, start, open), budget)) return false;
                        if (!AddCssToken(tokens, new CssToken(CssTokenKind.OpenParen, open, open + 1), budget)) return false;
                        position++;
                        continue;
                    }

                    if (!AddCssToken(tokens, new CssToken(CssTokenKind.Function, start, open), budget)) return false;
                    if (!AddCssToken(tokens, new CssToken(CssTokenKind.OpenParen, open, open + 1), budget)) return false;
                    continue;
                }
                if (!AddCssToken(tokens, new CssToken(CssTokenKind.Ident, start, position,
                        CustomName: facts.CustomName, FontFaceName: facts.IsFontFace,
                        UnicodeRangeName: facts.IsUnicodeRangeName), budget)) return false;
                continue;
            }

            CssTokenKind kind = current switch
            {
                ':' => CssTokenKind.Colon,
                ';' => CssTokenKind.Semicolon,
                ',' => CssTokenKind.Comma,
                '(' => CssTokenKind.OpenParen,
                ')' => CssTokenKind.CloseParen,
                '[' => CssTokenKind.OpenBracket,
                ']' => CssTokenKind.CloseBracket,
                '{' => CssTokenKind.OpenBrace,
                '}' => CssTokenKind.CloseBrace,
                _ => CssTokenKind.Delim
            };
            position += currentLength;
            if (!AddCssToken(tokens, new CssToken(kind, start, position), budget)) return false;
        }
        reachedEnd = position >= text.Length;
        return reachedEnd ? budget.TryComplete() : budget.IsHealthy;
    }

    private static bool ApplyCssLexicalRoles(List<CssToken> tokens, byte[] sourceRoles, int origin,
        TextEditorHighlightingPassBudget budget)
        => ApplyCssLexicalRoles(tokens, 0, tokens.Count, sourceRoles, origin, budget);

    private static bool ApplyCssLexicalRoles(List<CssToken> tokens, int startIndex, int endIndex,
        byte[] sourceRoles, int origin, TextEditorHighlightingPassBudget budget)
    {
        for (int index = startIndex; index < endIndex; index++)
        {
            CssToken token = tokens[index];
            if (!budget.TryCharge(1)) return false;
            CssRole role = token.Kind switch
            {
                CssTokenKind.Comment => CssRole.Comment,
                CssTokenKind.String or CssTokenKind.BadString => CssRole.String,
                CssTokenKind.Url or CssTokenKind.BadUrl => CssRole.String,
                CssTokenKind.Function or CssTokenKind.AtKeyword => CssRole.Property,
                CssTokenKind.Number or CssTokenKind.Percentage or CssTokenKind.Dimension or CssTokenKind.UnicodeRange => CssRole.Length,
                _ => CssRole.Foreground
            };
            int start = origin + (token.Kind is CssTokenKind.Url or CssTokenKind.BadUrl ? token.ValueStart : token.Start);
            int end = origin + (token.Kind is CssTokenKind.Url or CssTokenKind.BadUrl ? token.ValueEnd : token.End);
            if (role != CssRole.Foreground && end > start &&
                !SetCssRole(sourceRoles, start, end, role, budget)) return false;
        }
        return true;
    }

    private static bool TryEnsureCssToken(ReadOnlySpan<char> text, List<CssToken> tokens,
        ref int scanPosition, int index, byte[] sourceRoles, TextEditorHighlightingPassBudget budget,
        out bool exists)
    {
        exists = index < tokens.Count;
        if (exists) return budget.IsHealthy;
        int oldCount = tokens.Count;
        if (!TryEnsureCssTokens(text, tokens, budget, ref scanPosition, index + 1,
                unicodeRangesAllowed: false, out bool reachedEnd)) return false;
        if (tokens.Count > oldCount && !ApplyCssLexicalRoles(tokens, oldCount, tokens.Count,
                sourceRoles, 0, budget)) return false;
        exists = index < tokens.Count;
        return exists || reachedEnd;
    }
    private static bool ClassifyCssTokens(ReadOnlySpan<char> text, List<CssToken> tokens, byte[] sourceRoles,
        ref int scanPosition, int firstIndex, TextEditorHighlightingPassBudget budget,
        CssRegionCache? reusable, CssEditMap? editMap, List<int> checkpoints, out bool reusedSuffix)
    {
        reusedSuffix = false;
        var fontFaceFrames = new List<bool>(4) { false };
        var delimiters = new List<CssTokenKind>(4);
        int index = firstIndex;
        while (true)
        {
            if (!TryEnsureCssToken(text, tokens, ref scanPosition, index, sourceRoles, budget, out bool exists)) return false;
            if (!exists) break;
            if (!budget.TryCharge(1)) return false;
            CssToken token = tokens[index];
            if (token.Kind == CssTokenKind.CloseBrace)
            {
                bool returnedToRoot = fontFaceFrames.Count == 2;
                if (fontFaceFrames.Count > 1) fontFaceFrames.RemoveAt(fontFaceFrames.Count - 1);
                index++;
                if (returnedToRoot && !RecordCssCheckpoint(text.Length, token.End, index, scanPosition,
                        tokens, sourceRoles, reusable, editMap, checkpoints, budget, out reusedSuffix)) return false;
                if (reusedSuffix) return true;
                continue;
            }
            if (token.Kind is CssTokenKind.Whitespace or CssTokenKind.Comment or CssTokenKind.Semicolon)
            {
                index++;
                if (token.Kind == CssTokenKind.Semicolon && fontFaceFrames.Count == 1 &&
                    !RecordCssCheckpoint(text.Length, token.End, index, scanPosition, tokens, sourceRoles,
                        reusable, editMap, checkpoints, budget, out reusedSuffix)) return false;
                if (reusedSuffix) return true;
                continue;
            }
            if ((token.Kind is CssTokenKind.Cdo or CssTokenKind.Cdc) && fontFaceFrames.Count == 1)
            {
                index++;
                continue;
            }

            int segmentStart = index;
            int candidate = token.Kind == CssTokenKind.Ident ? index : -1;
            int colon = -1;
            if (candidate >= 0)
            {
                if (!TryNextCssSignificant(text, tokens, ref scanPosition, candidate + 1, sourceRoles,
                        budget, out colon)) return false;
                if (colon >= 0 && tokens[colon].Kind != CssTokenKind.Colon) colon = -1;
            }

            if (token.Kind == CssTokenKind.AtKeyword)
            {
                if (!TryFindCssBoundary(text, tokens, ref scanPosition, index + 1, customValue: false,
                        delimiters, sourceRoles, budget, out int boundaryIndex, out CssBoundary boundary)) return false;
                if (boundary == CssBoundary.OpenBrace)
                {
                    if (!PushCssFrame(fontFaceFrames, token.FontFaceName, budget)) return false;
                    index = boundaryIndex + 1;
                }
                else
                {
                    index = boundary == CssBoundary.Semicolon ? boundaryIndex + 1 : boundaryIndex;
                    if (boundary == CssBoundary.Semicolon && fontFaceFrames.Count == 1 &&
                        !RecordCssCheckpoint(text.Length, tokens[boundaryIndex].End, index, scanPosition,
                            tokens, sourceRoles, reusable, editMap, checkpoints, budget, out reusedSuffix)) return false;
                }
                if (reusedSuffix) return true;
                continue;
            }

            if (candidate >= 0 && colon >= 0)
            {
                if (tokens[candidate].CustomName)
                {
                    if (!SetCssRole(sourceRoles, tokens[candidate].Start, tokens[candidate].End, CssRole.Property, budget)) return false;
                    if (!TryFindCssBoundary(text, tokens, ref scanPosition, colon + 1, customValue: true,
                            delimiters, sourceRoles, budget, out int boundaryIndex, out CssBoundary boundary)) return false;
                    index = boundary == CssBoundary.Semicolon ? boundaryIndex + 1 : boundaryIndex;
                    if (boundary == CssBoundary.Semicolon && fontFaceFrames.Count == 1 &&
                        !RecordCssCheckpoint(text.Length, tokens[boundaryIndex].End, index, scanPosition,
                            tokens, sourceRoles, reusable, editMap, checkpoints, budget, out reusedSuffix)) return false;
                    if (reusedSuffix) return true;
                    continue;
                }

                if (!TryFindCssBoundary(text, tokens, ref scanPosition, colon + 1, customValue: false,
                        delimiters, sourceRoles, budget, out int candidateBoundary, out CssBoundary candidateResult)) return false;
                if (candidateResult == CssBoundary.OpenBrace)
                {
                    if (!MarkCssIdentifiers(tokens, segmentStart, candidateBoundary, sourceRoles, budget)) return false;
                    if (!PushCssFrame(fontFaceFrames, false, budget)) return false;
                    index = candidateBoundary + 1;
                    continue;
                }
                if (!SetCssRole(sourceRoles, tokens[candidate].Start, tokens[candidate].End, CssRole.Property, budget)) return false;
                if (fontFaceFrames[^1] && tokens[candidate].UnicodeRangeName)
                {
                    int valueStart = tokens[colon].End;
                    int valueEnd = candidateResult == CssBoundary.End ? text.Length : tokens[candidateBoundary].Start;
                    for (int raw = valueStart; raw < valueEnd; raw++)
                    {
                        if (!budget.TryCharge(1)) return false;
                        sourceRoles[raw] = (byte)CssRole.Foreground;
                    }

                    ReadOnlySpan<char> value = text.Slice(valueStart, valueEnd - valueStart);
                    var contextualTokens = new List<CssToken>(Math.Min(value.Length, 1024));
                    if (!TryTokenizeCss(value, contextualTokens, budget, unicodeRangesAllowed: true) ||
                        !ApplyCssLexicalRoles(contextualTokens, sourceRoles, valueStart, budget)) return false;
                }
                index = candidateResult == CssBoundary.Semicolon ? candidateBoundary + 1 : candidateBoundary;
                if (candidateResult == CssBoundary.Semicolon && fontFaceFrames.Count == 1 &&
                    !RecordCssCheckpoint(text.Length, tokens[candidateBoundary].End, index, scanPosition,
                        tokens, sourceRoles, reusable, editMap, checkpoints, budget, out reusedSuffix)) return false;
                if (reusedSuffix) return true;
                continue;
            }

            if (!TryFindCssBoundary(text, tokens, ref scanPosition, index, customValue: false,
                    delimiters, sourceRoles, budget, out int defaultBoundary, out CssBoundary defaultResult)) return false;
            if (defaultResult == CssBoundary.OpenBrace)
            {
                if (!MarkCssIdentifiers(tokens, segmentStart, defaultBoundary, sourceRoles, budget)) return false;
                if (!PushCssFrame(fontFaceFrames, false, budget)) return false;
                index = defaultBoundary + 1;
            }
            else
            {
                index = defaultResult == CssBoundary.Semicolon ? defaultBoundary + 1 : defaultBoundary;
                if (defaultResult == CssBoundary.Semicolon && fontFaceFrames.Count == 1 &&
                    !RecordCssCheckpoint(text.Length, tokens[defaultBoundary].End, index, scanPosition,
                        tokens, sourceRoles, reusable, editMap, checkpoints, budget, out reusedSuffix)) return false;
            }
            if (reusedSuffix) return true;
        }
        return budget.TryComplete();
    }

    private static bool TryNextCssSignificant(ReadOnlySpan<char> text, List<CssToken> tokens,
        ref int scanPosition, int index, byte[] roles, TextEditorHighlightingPassBudget budget, out int significant)
    {
        while (TryEnsureCssToken(text, tokens, ref scanPosition, index, roles, budget, out bool exists))
        {
            if (!exists) { significant = -1; return true; }
            if (!budget.TryCharge(1)) { significant = -1; return false; }
            if (tokens[index].Kind is not (CssTokenKind.Whitespace or CssTokenKind.Comment))
            { significant = index; return true; }
            index++;
        }
        significant = -1;
        return false;
    }

    private static bool TryFindCssBoundary(ReadOnlySpan<char> text, List<CssToken> tokens,
        ref int scanPosition, int start, bool customValue, List<CssTokenKind> delimiters, byte[] roles,
        TextEditorHighlightingPassBudget budget, out int boundaryIndex, out CssBoundary boundary)
    {
        delimiters.Clear();
        for (int index = start; ; index++)
        {
            if (!TryEnsureCssToken(text, tokens, ref scanPosition, index, roles, budget, out bool exists))
            { boundaryIndex = index; boundary = CssBoundary.End; return false; }
            if (!exists) { boundaryIndex = tokens.Count; boundary = CssBoundary.End; return true; }
            if (!budget.TryCharge(1)) { boundaryIndex = index; boundary = CssBoundary.End; return false; }
            CssTokenKind kind = tokens[index].Kind;
            if (kind is CssTokenKind.OpenParen or CssTokenKind.OpenBracket ||
                customValue && kind == CssTokenKind.OpenBrace)
            {
                if (delimiters.Count >= MaximumWork || delimiters.Count == delimiters.Capacity &&
                    !GrowCssList(delimiters, MaximumWork, budget))
                { boundaryIndex = index; boundary = CssBoundary.End; return false; }
                delimiters.Add(kind);
                continue;
            }
            if (kind is CssTokenKind.CloseParen or CssTokenKind.CloseBracket || customValue && kind == CssTokenKind.CloseBrace)
            {
                if (delimiters.Count > 0 && CssMatches(delimiters[^1], kind))
                {
                    delimiters.RemoveAt(delimiters.Count - 1);
                    continue;
                }
                if (kind == CssTokenKind.CloseBrace && delimiters.Count == 0)
                { boundaryIndex = index; boundary = CssBoundary.CloseBrace; return true; }
                continue;
            }
            if (delimiters.Count != 0) continue;
            if (kind == CssTokenKind.Semicolon)
            { boundaryIndex = index; boundary = CssBoundary.Semicolon; return true; }
            if (kind == CssTokenKind.OpenBrace && !customValue)
            { boundaryIndex = index; boundary = CssBoundary.OpenBrace; return true; }
            if (kind == CssTokenKind.CloseBrace)
            { boundaryIndex = index; boundary = CssBoundary.CloseBrace; return true; }
        }
    }

    private static bool RecordCssCheckpoint(int textLength, int offset, int nextTokenIndex, int scanPosition,
        List<CssToken> tokens, byte[] roles, CssRegionCache? reusable, CssEditMap? editMap,
        List<int> checkpoints, TextEditorHighlightingPassBudget budget, out bool reusedSuffix)
    {
        reusedSuffix = false;
        if (offset <= 0 || offset >= textLength || scanPosition != offset || tokens.Count != nextTokenIndex ||
            tokens.Count == 0 || tokens[^1].End != offset) return true;
        if (checkpoints.Count == 0 || checkpoints[^1] != offset)
        {
            if (checkpoints.Count == MaximumWork || checkpoints.Count == checkpoints.Capacity &&
                !GrowCssList(checkpoints, MaximumWork, budget) || !budget.TryCharge(1)) return false;
            checkpoints.Add(offset);
        }
        if (reusable is null || editMap is null || offset < editMap.NewSuffixStart) return true;

        int oldOffset = -1;
        foreach (int candidate in reusable.Checkpoints)
        {
            if (!budget.TryCharge(1)) return false;
            if (candidate < editMap.OldSuffixStart || !editMap.TryMapCheckpoint(candidate, out int mapped) || mapped != offset)
                continue;
            oldOffset = candidate;
            break;
        }
        if (oldOffset < 0 || oldOffset >= reusable.Roles.Length || oldOffset > reusable.Tokens.LastOrDefault().End)
            return true;
        int suffixLength = reusable.Roles.Length - oldOffset;
        if (offset + suffixLength != textLength || !budget.TryCharge(suffixLength)) return false;
        Array.Copy(reusable.Roles, oldOffset, roles, offset, suffixLength);

        foreach (CssToken token in reusable.Tokens)
        {
            if (!budget.TryCharge(1)) return false;
            if (token.Start < oldOffset) continue;
            if (tokens.Count >= MaximumWork || tokens.Count == tokens.Capacity &&
                !GrowCssList(tokens, MaximumWork, budget) || !budget.TryCharge(1)) return false;
            tokens.Add(ShiftCssToken(token, editMap.Shift));
        }
        foreach (int checkpoint in reusable.Checkpoints)
        {
            if (!budget.TryCharge(1)) return false;
            if (checkpoint <= oldOffset) continue;
            if (checkpoints.Count >= MaximumWork || checkpoints.Count == checkpoints.Capacity &&
                !GrowCssList(checkpoints, MaximumWork, budget) || !budget.TryCharge(1)) return false;
            checkpoints.Add(checkpoint + editMap.Shift);
        }
        reusedSuffix = true;
        return true;
    }

    private static CssToken ShiftCssToken(CssToken token, int shift) => token with
    {
        Start = token.Start + shift,
        End = token.End + shift,
        ValueStart = token.ValueStart < 0 ? -1 : token.ValueStart + shift,
        ValueEnd = token.ValueEnd < 0 ? -1 : token.ValueEnd + shift
    };

    private static bool MarkCssIdentifiers(List<CssToken> tokens, int start, int end, byte[] roles,
        TextEditorHighlightingPassBudget budget)
    {
        for (int index = start; index < end && index < tokens.Count; index++)
        {
            if (!budget.TryCharge(1)) return false;
            CssToken token = tokens[index];
            if ((token.Kind is CssTokenKind.Ident or CssTokenKind.Hash) &&
                !SetCssRole(roles, token.Start, token.End, CssRole.Property, budget))
                return false;
        }
        return true;
    }

    private static bool SetCssRole(byte[] roles, int start, int end, CssRole role,
        TextEditorHighlightingPassBudget budget)
    {
        if (start < 0 || end < start || end > roles.Length || !budget.TryCharge(end - start)) return false;
        Array.Fill(roles, (byte)role, start, end - start);
        return true;
    }

    private static bool PushCssFrame(List<bool> frames, bool fontFace, TextEditorHighlightingPassBudget budget)
    {
        if (frames.Count >= MaximumWork) return false;
        if (frames.Count == frames.Capacity && !GrowCssList(frames, MaximumWork, budget)) return false;
        frames.Add(fontFace);
        return true;
    }

    private static bool GrowCssList<T>(List<T> list, int maximum, TextEditorHighlightingPassBudget budget)
    {
        int next = list.Capacity == 0 ? 4 : list.Capacity >= maximum / 2 ? maximum : list.Capacity * 2;
        if (next <= list.Count || next > maximum || !budget.TryCharge(1)) return false;
        list.Capacity = next;
        return true;
    }

    private static bool AddCssToken(List<CssToken> tokens, CssToken token, TextEditorHighlightingPassBudget budget)
    {
        if (tokens.Count >= MaximumWork) return false;
        if (tokens.Count == tokens.Capacity && !GrowCssList(tokens, MaximumWork, budget)) return false;
        if (!budget.TryCharge(1)) return false;
        tokens.Add(token);
        return true;
    }

    private static bool CssMatches(CssTokenKind opening, CssTokenKind closing) =>
        opening == CssTokenKind.OpenParen && closing == CssTokenKind.CloseParen ||
        opening == CssTokenKind.OpenBracket && closing == CssTokenKind.CloseBracket ||
        opening == CssTokenKind.OpenBrace && closing == CssTokenKind.CloseBrace;

    private static bool ConsumeCssString(ReadOnlySpan<char> text, ref int position, int quote,
        TextEditorHighlightingPassBudget budget, out bool bad)
    {
        if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { bad = true; return false; }
        while (position < text.Length)
        {
            int value = ReadCssCodePoint(text, position, out int length);
            if (!budget.TryCharge(length)) { bad = true; return false; }
            if (value == quote)
            {
                position += length;
                bad = false;
                return true;
            }
            if (value == '\n') { bad = true; return true; }
            if (value == '\\')
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { bad = true; return false; }
                if (position < text.Length && PeekCssCodePoint(text, position, budget) == '\n')
                {
                    if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { bad = true; return false; }
                    continue;
                }
                if (position < text.Length && !ConsumeCssEscapeTail(text, ref position, budget, out _))
                { bad = true; return false; }
                continue;
            }
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { bad = true; return false; }
        }
        bad = false;
        return true;
    }

    private static bool ConsumeCssUrl(ReadOnlySpan<char> text, int functionStart, ref int position,
        TextEditorHighlightingPassBudget budget, out CssToken token)
    {
        int valueStart = position;
        int valueEnd = position;
        bool bad = false;
        while (position < text.Length)
        {
            int value = ReadCssCodePoint(text, position, out int length);
            if (!budget.TryCharge(length)) { token = default; return false; }
            if (value == ')')
            {
                valueEnd = position;
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { token = default; return false; }
                token = new CssToken(bad ? CssTokenKind.BadUrl : CssTokenKind.Url, functionStart, position,
                    valueStart, valueEnd);
                return true;
            }
            if (IsCssWhitespace(value))
            {
                valueEnd = position;
                if (!ConsumeCssWhitespace(text, ref position, budget)) { token = default; return false; }
                if (PeekCssCodePoint(text, position, budget) == ')')
                {
                    if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { token = default; return false; }
                    token = new CssToken(bad ? CssTokenKind.BadUrl : CssTokenKind.Url, functionStart, position,
                        valueStart, valueEnd);
                    return true;
                }
                bad = true;
                break;
            }
            if (value is '"' or '\'' or '(' || IsCssNonPrintable(value))
            {
                valueEnd = position;
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { token = default; return false; }
                bad = true;
                break;
            }
            if (value == '\\')
            {
                if (!IsValidCssEscape(text, position, budget))
                {
                    valueEnd = position;
                    bad = true;
                    break;
                }
                if (!ConsumeCssCodePoint(text, ref position, budget, out _) ||
                    !ConsumeCssEscapeTail(text, ref position, budget, out _)) { token = default; return false; }
                valueEnd = position;
                continue;
            }
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { token = default; return false; }
            valueEnd = position;
        }
        while (position < text.Length)
        {
            int value = ReadCssCodePoint(text, position, out int length);
            if (!budget.TryCharge(length)) { token = default; return false; }
            if (value == ')')
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { token = default; return false; }
                break;
            }
            if (value == '\\' && IsValidCssEscape(text, position, budget))
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out _) ||
                    !ConsumeCssEscapeTail(text, ref position, budget, out _)) { token = default; return false; }
                continue;
            }
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { token = default; return false; }
        }
        token = new CssToken(CssTokenKind.BadUrl, functionStart, position, valueStart, valueEnd);
        return true;
    }

    private static bool ConsumeCssNumber(ReadOnlySpan<char> text, ref int position, TextEditorHighlightingPassBudget budget,
        out CssTokenKind kind)
    {
        if (PeekCssCodePoint(text, position, budget) is '+' or '-')
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
        while (IsCssDigit(PeekCssCodePoint(text, position, budget)))
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
        if (PeekCssCodePoint(text, position, budget) == '.' && IsCssDigit(PeekCssCodePoint(text, CssNextPosition(text, position, budget), budget)))
        {
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
            while (IsCssDigit(PeekCssCodePoint(text, position, budget)))
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
        }
        int exponent = PeekCssCodePoint(text, position, budget);
        if (exponent is 'e' or 'E')
        {
            int afterE = CssNextPosition(text, position, budget);
            if (!budget.IsHealthy) { kind = default; return false; }
            int afterSign = PeekCssCodePoint(text, afterE, budget);
            if (IsCssDigit(afterSign) || (afterSign is '+' or '-') && IsCssDigit(PeekCssCodePoint(text, CssNextPosition(text, afterE, budget), budget)))
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
                if (PeekCssCodePoint(text, position, budget) is '+' or '-')
                    if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
                while (IsCssDigit(PeekCssCodePoint(text, position, budget)))
                    if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { kind = default; return false; }
            }
        }
        kind = CssTokenKind.Number;
        return true;
    }

    private static bool StartsCssUnicodeRange(ReadOnlySpan<char> text, int position,
        TextEditorHighlightingPassBudget budget)
    {
        int prefix = PeekCssCodePoint(text, position, budget);
        if (prefix is not ('u' or 'U')) return false;
        int afterPrefix = CssNextPosition(text, position, budget);
        int plus = PeekCssCodePoint(text, afterPrefix, budget);
        if (plus != '+') return false;
        int afterPlus = CssNextPosition(text, afterPrefix, budget);
        int firstValue = PeekCssCodePoint(text, afterPlus, budget);
        return budget.IsHealthy && (IsCssHexDigit(firstValue) || firstValue == '?');
    }

    private static bool ConsumeCssUnicodeRange(ReadOnlySpan<char> text, ref int position,
        TextEditorHighlightingPassBudget budget)
    {
        if (!ConsumeCssCodePoint(text, ref position, budget, out _) ||
            !ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
        int count = 0;
        bool wildcard = false;
        while (count < 6)
        {
            int value = PeekCssCodePoint(text, position, budget);
            if (!IsCssHexDigit(value)) break;
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
            count++;
        }
        while (count < 6 && PeekCssCodePoint(text, position, budget) == '?')
        {
            wildcard = true;
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
            count++;
        }
        if (!wildcard && count != 0 && PeekCssCodePoint(text, position, budget) == '-')
        {
            int afterHyphen = CssNextPosition(text, position, budget);
            if (!budget.IsHealthy) return false;
            if (IsCssHexDigit(PeekCssCodePoint(text, afterHyphen, budget)))
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
                int endCount = 0;
                while (endCount < 6)
                {
                    if (!IsCssHexDigit(PeekCssCodePoint(text, position, budget))) break;
                    if (!ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
                    endCount++;
                }
            }
        }
        return budget.IsHealthy;
    }

    private static CssNameFacts ConsumeCssName(ReadOnlySpan<char> text, ref int position,
        TextEditorHighlightingPassBudget budget, out bool success)
    {
        int decodedCount = 0;
        int first = -1, second = -1;
        bool urlCandidate = true, fontCandidate = true, unicodeRangeCandidate = true;
        while (position < text.Length)
        {
            int value = ReadCssCodePoint(text, position, out int length);
            if (!budget.TryCharge(length)) { success = false; return default; }
            int decoded;
            if (value == '\\' && IsValidCssEscape(text, position, budget))
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out _) ||
                    !ConsumeCssEscapeTail(text, ref position, budget, out decoded))
                { success = false; return default; }
            }
            else if (IsCssNameCodePoint(value))
            {
                if (!ConsumeCssCodePoint(text, ref position, budget, out decoded))
                { success = false; return default; }
            }
            else break;

            if (decodedCount == 0) first = decoded;
            else if (decodedCount == 1) second = decoded;
            if (decodedCount < 3)
            {
                int expected = decodedCount switch { 0 => 'u', 1 => 'r', _ => 'l' };
                int lower = decoded is >= 'A' and <= 'Z' ? decoded + 32 : decoded;
                if (lower != expected) urlCandidate = false;
            }
            string fontFace = "font-face";
            int fontExpected = decodedCount < fontFace.Length ? fontFace[decodedCount] : -1;
            if (decoded is >= 'A' and <= 'Z') decoded += 32;
            if (decodedCount >= fontFace.Length || decoded != fontExpected) fontCandidate = false;
            const string unicodeRangeName = "unicode-range";
            int unicodeExpected = decodedCount < unicodeRangeName.Length ? unicodeRangeName[decodedCount] : -1;
            if (decodedCount >= unicodeRangeName.Length || decoded != unicodeExpected) unicodeRangeCandidate = false;
            decodedCount++;
        }
        success = true;
        return new CssNameFacts(first == '-' && second == '-', urlCandidate && decodedCount == 3,
            fontCandidate && decodedCount == "font-face".Length,
            unicodeRangeCandidate && decodedCount == "unicode-range".Length);
    }

    private static bool ConsumeCssEscapeTail(ReadOnlySpan<char> text, ref int position,
        TextEditorHighlightingPassBudget budget, out int decoded)
    {
        if (position >= text.Length) { decoded = 0xfffd; return true; }
        int first = ReadCssCodePoint(text, position, out int firstLength);
        if (!budget.TryCharge(firstLength)) { decoded = 0xfffd; return false; }
        if (IsCssHexDigit(first))
        {
            int value = 0;
            int count = 0;
            while (count < 6)
            {
                int digit = PeekCssCodePoint(text, position, budget);
                if (!IsCssHexDigit(digit)) break;
                value = value * 16 + HexValue(digit);
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { decoded = 0xfffd; return false; }
                count++;
            }
            if (IsCssWhitespace(PeekCssCodePoint(text, position, budget)))
                if (!ConsumeCssCodePoint(text, ref position, budget, out _)) { decoded = 0xfffd; return false; }
            decoded = value == 0 || value > 0x10ffff || value is >= 0xd800 and <= 0xdfff ? 0xfffd : value;
            return true;
        }
        return ConsumeCssCodePoint(text, ref position, budget, out decoded);
    }

    private static bool ConsumeCssWhitespace(ReadOnlySpan<char> text, ref int position, TextEditorHighlightingPassBudget budget)
    {
        while (position < text.Length)
        {
            int value = ReadCssCodePoint(text, position, out int length);
            if (!budget.TryCharge(length)) return false;
            if (!IsCssWhitespace(value)) return true;
            if (!ConsumeCssCodePoint(text, ref position, budget, out _)) return false;
        }
        return true;
    }

    private static bool ConsumeCssCodePoint(ReadOnlySpan<char> text, ref int position,
        TextEditorHighlightingPassBudget budget, out int value)
    {
        value = ReadCssCodePoint(text, position, out int length);
        if (length == 0 || !budget.TryCharge(length)) return false;
        position += length;
        return true;
    }

    private static int PeekCssCodePoint(ReadOnlySpan<char> text, int position, TextEditorHighlightingPassBudget budget)
    {
        if (!budget.IsHealthy) return int.MinValue;
        int value = ReadCssCodePoint(text, position, out int length);
        if (length != 0 && !budget.TryCharge(length)) return int.MinValue;
        return value;
    }

    private static bool IsValidCssEscape(ReadOnlySpan<char> text, int position, TextEditorHighlightingPassBudget budget)
    {
        if (PeekCssCodePoint(text, position, budget) != '\\') return false;
        int nextPosition = CssNextPosition(text, position, budget);
        int next = PeekCssCodePoint(text, nextPosition, budget);
        return budget.IsHealthy && next != '\n';
    }

    private static bool WouldStartCssIdent(ReadOnlySpan<char> text, int position, TextEditorHighlightingPassBudget budget)
    {
        int first = PeekCssCodePoint(text, position, budget);
        if (first == '-')
        {
            int secondPosition = CssNextPosition(text, position, budget);
            int second = PeekCssCodePoint(text, secondPosition, budget);
            return IsCssNameStart(second) || second == '-' || IsValidCssEscape(text, secondPosition, budget);
        }
        return IsCssNameStart(first) || IsValidCssEscape(text, position, budget);
    }

    private static bool WouldStartCssNumber(ReadOnlySpan<char> text, int position, TextEditorHighlightingPassBudget budget)
    {
        int first = PeekCssCodePoint(text, position, budget);
        int secondPosition = CssNextPosition(text, position, budget);
        int second = PeekCssCodePoint(text, secondPosition, budget);
        if (first is '+' or '-')
        {
            if (IsCssDigit(second)) return true;
            return second == '.' && IsCssDigit(PeekCssCodePoint(text, CssNextPosition(text, secondPosition, budget), budget));
        }
        if (first == '.') return IsCssDigit(second);
        return IsCssDigit(first);
    }

    private static bool StartsWithCss(ReadOnlySpan<char> text, int position, string value, TextEditorHighlightingPassBudget budget)
    {
        if (position + value.Length > text.Length) return false;
        if (!budget.TryCharge(value.Length)) return false;
        return text.Slice(position, value.Length).SequenceEqual(value.AsSpan());
    }

    private static int CssNextPosition(ReadOnlySpan<char> text, int position, TextEditorHighlightingPassBudget budget)
    {
        if (position >= text.Length) return text.Length;
        _ = ReadCssCodePoint(text, position, out int length);
        if (!budget.TryCharge(length)) return text.Length;
        return position + length;
    }

    private static int ReadCssCodePoint(ReadOnlySpan<char> text, int position, out int rawLength)
    {
        if ((uint)position >= (uint)text.Length) { rawLength = 0; return -1; }
        char first = text[position];
        if (first == '\r')
        {
            rawLength = position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
            return '\n';
        }
        if (first == '\f') { rawLength = 1; return '\n'; }
        if (first == '\0') { rawLength = 1; return 0xfffd; }
        if (char.IsHighSurrogate(first) && position + 1 < text.Length && char.IsLowSurrogate(text[position + 1]))
        {
            rawLength = 2;
            return char.ConvertToUtf32(first, text[position + 1]);
        }
        rawLength = 1;
        return char.IsSurrogate(first) ? 0xfffd : first;
    }

    private static bool IsCssNameStart(int value) => IsCssLetter(value) || IsCssNonAsciiIdent(value) || value == '_';
    private static bool IsCssNameCodePoint(int value) => IsCssNameStart(value) || IsCssDigit(value) || value == '-';
    private static bool IsCssLetter(int value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    private static bool IsCssDigit(int value) => value is >= '0' and <= '9';
    private static bool IsCssHexDigit(int value) => IsCssDigit(value) || value is >= 'A' and <= 'F' or >= 'a' and <= 'f';
    private static bool IsAsciiHexDigit(char value) => value is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';
    private static int HexValue(int value) => value <= '9' ? value - '0' : (value | 0x20) - 'a' + 10;
    private static bool IsCssWhitespace(int value) => value is 0x09 or 0x0a or 0x20;
    private static bool IsCssNonPrintable(int value) => value is >= 0x00 and <= 0x08 or 0x0b or >= 0x0e and <= 0x1f or 0x7f;

    private static bool IsCssNonAsciiIdent(int value) => value == 0x00b7 ||
        value is >= 0x00c0 and <= 0x00d6 or >= 0x00d8 and <= 0x00f6 or >= 0x00f8 and <= 0x037d or
        >= 0x037f and <= 0x1fff or 0x200c or 0x200d or 0x203f or 0x2040 or
        >= 0x2070 and <= 0x218f or >= 0x2c00 and <= 0x2fef or >= 0x3001 and <= 0xd7ff or
        >= 0xf900 and <= 0xfdcf or >= 0xfdf0 and <= 0xfffd or >= 0x10000 and <= 0x10ffff;
}

internal sealed class TextEditorHighlightingPassBudget
{
    private readonly long _started;
    private readonly int _maximumWork;
    private readonly TimeSpan _timeout;
    private int _work;
    private string? _failureDiagnostic;

    internal TextEditorHighlightingPassBudget(long started, int work, int maximumWork, TimeSpan timeout) =>
        (_started, _work, _maximumWork, _timeout) = (started, work, maximumWork, timeout);

    internal bool TryCharge(int amount)
    {
        if (_failureDiagnostic is not null) return false;
        if (amount < 0 || _work > _maximumWork - amount)
            return Fail("highlighting work budget exceeded");
        int previousWork = _work;
        _work += amount;
        if ((previousWork >> 6) == (_work >> 6) && amount < 64) return true;
        return Stopwatch.GetElapsedTime(_started) <= _timeout || Fail("highlighting pass timed out");
    }

    internal bool TryComplete()
    {
        if (_failureDiagnostic is not null) return false;
        return Stopwatch.GetElapsedTime(_started) <= _timeout || Fail("highlighting pass timed out");
    }

    internal bool IsHealthy => _failureDiagnostic is null;

    internal string FailureDiagnostic => _failureDiagnostic ?? "highlighting work budget exceeded";

    private bool Fail(string diagnostic)
    {
        _failureDiagnostic = diagnostic;
        return false;
    }

}
