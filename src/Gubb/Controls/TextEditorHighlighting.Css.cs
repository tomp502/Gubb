using System.Diagnostics;
using System.Globalization;

namespace Gubb.Controls;

public sealed partial class TextEditorHighlighting
{
    private static readonly string[] BuiltInCssProperties =
    [
        "align-items", "background-color", "background", "border-color", "border-radius", "border-style",
        "border-width", "border", "bottom", "color", "display", "flex-direction", "flex-grow",
        "flex-shrink", "flex", "font-family", "font-size", "font-style", "font-weight", "font", "gap",
        "height", "left", "line-height", "margin-bottom", "margin-left", "margin-right", "margin-top",
        "margin", "max-height", "max-width", "min-height", "min-width", "opacity", "overflow-x",
        "overflow-y", "overflow", "padding-bottom", "padding-left", "padding-right", "padding-top",
        "padding", "position", "right", "top", "transform", "width", "z-index"
    ];

    private static readonly string[] BuiltInCssUnits =
    ["px", "em", "rem", "vw", "vh", "vmin", "vmax", "pt", "pc", "cm", "mm", "in", "ex", "ch"];

    private static bool FindBuiltInCssRule(ReadOnlySpan<char> input, int ruleIndex, int searchAt,
        ref int skipDoubleQuoteBefore, ref int skipSingleQuoteBefore, long passStarted,
        out int index, out int length, out bool timedOut)
    {
        long searchStarted = Stopwatch.GetTimestamp();
        int scanned = 0;
        timedOut = false;
        bool found = ruleIndex switch
        {
            0 => FindBuiltInCssComment(input, searchAt, ref scanned, searchStarted, passStarted, ref timedOut,
                out index, out length),
            1 => FindBuiltInCssString(input, searchAt, ref skipDoubleQuoteBefore, ref skipSingleQuoteBefore,
                ref scanned, searchStarted, passStarted, ref timedOut, out index, out length),
            2 => FindBuiltInCssProperty(input, searchAt, ref scanned, searchStarted, passStarted,
                ref timedOut, out index, out length),
            3 => FindBuiltInCssLength(input, searchAt, ref scanned, searchStarted, passStarted,
                ref timedOut, out index, out length),
            _ => throw new ArgumentOutOfRangeException(nameof(ruleIndex))
        };
        if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) found = false;
        if (!found) index = length = 0;
        return found;
    }

    private static bool FindBuiltInCssComment(ReadOnlySpan<char> input, int searchAt, ref int scanned,
        long searchStarted, long passStarted, ref bool timedOut, out int index, out int length)
    {
        int position = searchAt;
        while (position < input.Length)
        {
            int relative = input[position..].IndexOf("/*".AsSpan());
            int opening = relative < 0 ? -1 : position + relative;
            scanned += relative < 0 ? input.Length - position : relative + 2;
            if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            if (opening < 0) break;
            int closeRelative = input[(opening + 2)..].IndexOf("*/".AsSpan());
            scanned += closeRelative < 0 ? input.Length - opening - 2 : closeRelative + 2;
            if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            if (closeRelative < 0) break;
            index = opening;
            length = closeRelative + 4;
            return true;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool FindBuiltInCssString(ReadOnlySpan<char> input, int searchAt,
        ref int skipDoubleQuoteBefore, ref int skipSingleQuoteBefore, ref int scanned,
        long searchStarted, long passStarted, ref bool timedOut, out int index, out int length)
    {
        int position = searchAt;
        while (position < input.Length)
        {
            char current = input[position];
            if (current is not ('\'' or '"'))
            {
                position++;
                scanned++;
                if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                continue;
            }
            if (current == '"' && position < skipDoubleQuoteBefore ||
                current == '\'' && position < skipSingleQuoteBefore)
            {
                position++;
                scanned++;
                continue;
            }
            if (TryScanBuiltInCssString(input, position, current, ref scanned, searchStarted, passStarted,
                    ref timedOut, out int end, out int retryAt))
            {
                if (!SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
                {
                    index = position;
                    length = end - position;
                    return true;
                }
                break;
            }
            if (timedOut) break;
            if (current == '"') skipDoubleQuoteBefore = Math.Max(skipDoubleQuoteBefore, retryAt);
            else skipSingleQuoteBefore = Math.Max(skipSingleQuoteBefore, retryAt);
            position++;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool TryScanBuiltInCssString(ReadOnlySpan<char> input, int opening, char quote,
        ref int scanned, long searchStarted, long passStarted, ref bool timedOut, out int end, out int retryAt)
    {
        int position = opening + 1;
        int nextCheck = ((scanned / 256) + 1) * 256;
        while (position < input.Length)
        {
            char current = input[position];
            if (current == quote)
            {
                end = position + 1;
                retryAt = 0;
                return true;
            }
            if (current is '\r' or '\n') break;
            if (current == '\\')
            {
                if (position + 1 >= input.Length) { position = input.Length; break; }
                if (input[position + 1] is '\r' or '\n') { position += 2; scanned++; break; }
                position += 2;
                scanned += 2;
            }
            else
            {
                position++;
                scanned++;
            }
            if (scanned >= nextCheck)
            {
                nextCheck = scanned + 256;
                if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
                {
                    end = 0;
                    retryAt = position;
                    return false;
                }
            }
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        end = 0;
        retryAt = position;
        return false;
    }

    private static bool FindBuiltInCssProperty(ReadOnlySpan<char> input, int searchAt, ref int scanned,
        long searchStarted, long passStarted, ref bool timedOut, out int index, out int length)
    {
        int position = searchAt;
        if (position == 0 && TryMatchBuiltInCssProperty(input, 0, allowAnchor: true, ref scanned,
                searchStarted, passStarted, ref timedOut, out int startLength))
        {
            scanned += startLength;
            if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
            {
                index = length = 0;
                return false;
            }
            else
            {
                index = 0;
                length = startLength;
                return true;
            }
        }
        if (timedOut) { index = length = 0; return false; }
        while (position < input.Length)
        {
            char current = input[position];
            if (current is ';' or '{')
            {
                if (TryMatchBuiltInCssProperty(input, position, allowAnchor: false, ref scanned,
                        searchStarted, passStarted, ref timedOut, out int matchLength))
                {
                    if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                    index = position;
                    length = matchLength;
                    return true;
                }
                if (timedOut) break;
            }
            position++;
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool TryMatchBuiltInCssProperty(ReadOnlySpan<char> input, int start, bool allowAnchor,
        ref int scanned, long searchStarted, long passStarted, ref bool timedOut, out int length)
    {
        int position = start;
        if (!allowAnchor) position++;
        int nextCheck = ((scanned / 256) + 1) * 256;
        while (position < input.Length && char.IsWhiteSpace(input[position]))
        {
            position++;
            scanned++;
            if (scanned >= nextCheck)
            {
                nextCheck = scanned + 256;
                if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
                {
                    length = 0;
                    return false;
                }
            }
        }
        foreach (string property in BuiltInCssProperties)
        {
            if (!input[position..].StartsWith(property.AsSpan(), StringComparison.Ordinal)) continue;
            int end = position + property.Length;
            while (end < input.Length && char.IsWhiteSpace(input[end]))
            {
                end++;
                scanned++;
                if (scanned >= nextCheck)
                {
                    nextCheck = scanned + 256;
                    if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
                    {
                        length = 0;
                        return false;
                    }
                }
            }
            if (end < input.Length && input[end] == ':')
            {
                scanned += end + 1 - start;
                length = end + 1 - start;
                return true;
            }
        }
        length = 0;
        return false;
    }

    private static bool FindBuiltInCssLength(ReadOnlySpan<char> input, int searchAt, ref int scanned,
        long searchStarted, long passStarted, ref bool timedOut, out int index, out int length)
    {
        int position = searchAt;
        while (position < input.Length)
        {
            char current = input[position];
            bool digitStart = current is >= '0' and <= '9' && IsCssWordBoundary(input, position);
            bool leadingDotStart = current == '.' && !IsCssWordBoundary(input, position) &&
                position + 1 < input.Length && input[position + 1] is >= '0' and <= '9';
            if (digitStart || leadingDotStart)
            {
                int numberEnd = position + (leadingDotStart ? 1 : 0);
                int nextCheck = ((scanned / 256) + 1) * 256;
                while (numberEnd < input.Length && input[numberEnd] is >= '0' and <= '9')
                {
                    numberEnd++;
                    scanned++;
                    if (scanned >= nextCheck)
                    {
                        nextCheck = scanned + 256;
                        if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                    }
                }
                if (timedOut || Stopwatch.GetElapsedTime(passStarted) > PassTimeout) break;
                if (!leadingDotStart && numberEnd < input.Length && input[numberEnd] == '.' && numberEnd + 1 < input.Length &&
                    input[numberEnd + 1] is >= '0' and <= '9')
                {
                    numberEnd++;
                    scanned++;
                    nextCheck = scanned + 256;
                    while (numberEnd < input.Length && input[numberEnd] is >= '0' and <= '9')
                    {
                        numberEnd++;
                        scanned++;
                        if (scanned >= nextCheck)
                        {
                            nextCheck = scanned + 256;
                            if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                        }
                    }
                    if (timedOut || Stopwatch.GetElapsedTime(passStarted) > PassTimeout) break;
                }
                if (TryMatchBuiltInCssUnit(input, numberEnd, out int end))
                {
                    if (!SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
                    {
                        index = position;
                        length = end - position;
                        return true;
                    }
                    break;
                }
            }
            position++;
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool TryMatchBuiltInCssUnit(ReadOnlySpan<char> input, int start, out int end)
    {
        if (start < input.Length && input[start] == '%')
        {
            end = start + 1;
            return true;
        }
        foreach (string unit in BuiltInCssUnits)
        {
            int unitEnd = start + unit.Length;
            if (unitEnd > input.Length || !input[start..unitEnd].SequenceEqual(unit.AsSpan())) continue;
            if (IsCssWordBoundary(input, unitEnd))
            {
                end = unitEnd;
                return true;
            }
        }
        end = 0;
        return false;
    }

    private static bool IsCssWordBoundary(ReadOnlySpan<char> input, int position)
    {
        bool before = position > 0 && IsCssRegexWord(input[position - 1]);
        bool after = position < input.Length && IsCssRegexWord(input[position]);
        return before != after;
    }

    private static bool IsCssRegexWord(char value)
    {
        if (value is '\u200c' or '\u200d') return true;
        return CharUnicodeInfo.GetUnicodeCategory(value) is
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or
            UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or
            UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation;
    }
}
