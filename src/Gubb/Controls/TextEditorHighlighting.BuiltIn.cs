using System.Diagnostics;

namespace Gubb.Controls;

public sealed partial class TextEditorHighlighting
{
    private static readonly string[] CSharpKeywords =
    [
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
        "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
    ];
    static TextEditorHighlighting() => Array.Sort(CSharpKeywords, StringComparer.Ordinal);

    private static bool FindCSharpComment(string text, int searchAt, int lastBlockClose, long passStarted,
        out int index, out int length, out bool timedOut)
    {
        int slash = searchAt;
        long searchStarted = Stopwatch.GetTimestamp();
        timedOut = false;
        while (slash < text.Length)
        {
            int found = text.IndexOf('/', slash);
            if (SearchExceeded(text.Length - slash, searchStarted, passStarted, ref timedOut)) break;
            if (found < 0) break;
            if (found + 1 < text.Length && text[found + 1] == '/')
            {
                int end = found + 2;
                int newline = text.AsSpan(end).IndexOfAny('\r', '\n');
                end = newline < 0 ? text.Length : end + newline;
                if (SearchExceeded(end - found, searchStarted, passStarted, ref timedOut)) break;
                index = found;
                length = end - found;
                return true;
            }
            if (found + 1 < text.Length && text[found + 1] == '*' && lastBlockClose >= found + 2)
            {
                int close = text.IndexOf("*/", found + 2, StringComparison.Ordinal);
                if (SearchExceeded(close < 0 ? text.Length - found : close + 2 - found,
                    searchStarted, passStarted, ref timedOut)) break;
                if (close >= 0)
                {
                    index = found;
                    length = close + 2 - found;
                    return true;
                }
            }
            slash = found + 1;
        }
        SearchExceeded(0, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool FindCSharpKeyword(string text, int searchAt, long passStarted,
        out int index, out int length, out bool timedOut)
    {
        int position = searchAt;
        int scanned = 0;
        long searchStarted = Stopwatch.GetTimestamp();
        timedOut = false;
        while (position < text.Length)
        {
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            if (!IsAsciiWord(text[position]) || position > 0 && IsAsciiWord(text[position - 1]))
            {
                position++;
                continue;
            }
            int end = position + 1;
            while (end < text.Length && IsAsciiWord(text[end]))
            {
                end++;
                scanned++;
                if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            }
            if (timedOut || Stopwatch.GetElapsedTime(passStarted) > PassTimeout) break;
            if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            ReadOnlySpan<char> word = text.AsSpan(position, end - position);
            int low = 0;
            int high = CSharpKeywords.Length - 1;
            while (low <= high)
            {
                int middle = low + ((high - low) >> 1);
                int comparison = word.CompareTo(CSharpKeywords[middle].AsSpan(), StringComparison.Ordinal);
                if (comparison == 0)
                {
                    index = position;
                    length = word.Length;
                    if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) return false;
                    return true;
                }
                if (comparison < 0) high = middle - 1;
                else low = middle + 1;
            }
            position = end;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool FindCSharpLiteral(string text, int searchAt, ref int skipDoubleQuoteBefore, long passStarted,
        out int index, out int length, out bool timedOut)
    {
        int position = searchAt;
        int scanned = 0;
        long searchStarted = Stopwatch.GetTimestamp();
        timedOut = false;
        while (position < text.Length)
        {
            int nextQuote = text.AsSpan(position).IndexOfAny('"', '\'');
            int opening = nextQuote < 0 ? -1 : position + nextQuote;
            if (SearchExceeded(opening < 0 ? text.Length - position : opening - position + 1,
                    searchStarted, passStarted, ref timedOut)) break;
            if (opening < 0) break;
            if (text[opening] == '"' && opening < skipDoubleQuoteBefore)
            {
                position = opening + 1;
                continue;
            }

            bool isString = text[opening] == '"';
            if (TryScanCSharpLiteral(text, opening, isString, out int end, out int retryAt, ref scanned,
                    searchStarted, passStarted, ref timedOut))
            {
                if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                index = opening;
                length = end - opening;
                return true;
            }
            if (timedOut) break;
            if (isString) skipDoubleQuoteBefore = Math.Max(skipDoubleQuoteBefore, retryAt);
            position = opening + 1;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool TryScanCSharpLiteral(string text, int opening, bool isString, out int end, out int retryAt,
        ref int scanned, long searchStarted, long passStarted, ref bool timedOut)
    {
        int position = opening + 1;
        retryAt = opening + 1;
        if (!isString)
        {
            if (position >= text.Length || text[position] is '\r' or '\n') { end = 0; retryAt = opening + 1; return false; }
            if (text[position] == '\\')
            {
                if (!TryReadCSharpEscape(text, position, out position)) { end = 0; retryAt = opening + 1; return false; }
            }
            else if (text[position] == '\'') { end = 0; retryAt = opening + 1; return false; }
            else position++;
            if (position < text.Length && text[position] == '\'') { end = position + 1; retryAt = 0; return true; }
            end = 0; retryAt = opening + 1;
            return false;
        }

        while (position < text.Length)
        {
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut))
            {
                end = 0;
                retryAt = position;
                return false;
            }
            char current = text[position];
            if (current == '"') { end = position + 1; retryAt = 0; return true; }
            if (current is '\r' or '\n') { retryAt = position; break; }
            if (current == '\\')
            {
                int slash = position;
                if (!TryReadCSharpEscape(text, slash, out position)) { retryAt = slash; break; }
            }
            else position++;
        }
        end = 0;
        if (position >= text.Length) retryAt = text.Length;
        return false;
    }

    private static bool TryReadCSharpEscape(string text, int slash, out int end)
    {
        int escaped = slash + 1;
        if (escaped >= text.Length || text[escaped] is '\r' or '\n') { end = 0; return false; }
        char kind = text[escaped];
        if (kind == 'x')
        {
            int digit = escaped + 1;
            while (digit < text.Length && digit <= escaped + 4 && IsAsciiHex(text[digit])) digit++;
            end = digit;
            return digit > escaped + 1;
        }
        if (kind is 'u' or 'U')
        {
            int digits = kind == 'u' ? 4 : 8;
            int finish = escaped + 1 + digits;
            if (finish > text.Length) { end = 0; return false; }
            for (int digit = escaped + 1; digit < finish; digit++)
                if (!IsAsciiHex(text[digit])) { end = 0; return false; }
            end = finish;
            return true;
        }
        end = escaped + 1;
        return true;
    }

    private static bool FindCSharpNumber(string text, int searchAt, long passStarted,
        out int index, out int length, out bool timedOut)
    {
        long searchStarted = Stopwatch.GetTimestamp();
        timedOut = false;
        int position = searchAt;
        int scanned = 0;
        while (position < text.Length)
        {
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            char current = text[position];
            if (current is >= '0' and <= '9' && (position == 0 || !IsAsciiWord(text[position - 1])))
            {
                if (TryScanDigitNumber(text, position, out int end, ref scanned,
                        searchStarted, passStarted, ref timedOut))
                {
                    if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                    index = position;
                    length = end - position;
                    return true;
                }
                if (timedOut) break;
            }
            else if (current == '.' && (position == 0 || !IsAsciiWord(text[position - 1])) &&
                position + 1 < text.Length && text[position + 1] is >= '0' and <= '9')
            {
                int end = position + 1;
                while (end < text.Length && IsAsciiDigit(text[end]))
                {
                    end++;
                    scanned++;
                    if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                }
                if (timedOut) break;
                TryScanExponent(text, ref end, ref scanned, searchStarted, passStarted, ref timedOut);
                if (timedOut) break;
                while (end < text.Length && IsCSharpNumberSuffix(text[end]))
                {
                    end++;
                    scanned++;
                    if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                }
                if (timedOut) break;
                if (HasWordBoundary(text, end))
                {
                    if (SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                    index = position;
                    length = end - position;
                    return true;
                }
            }
            position++;
        }
        SearchExceeded(scanned, searchStarted, passStarted, ref timedOut);
        index = length = 0;
        return false;
    }

    private static bool TryScanDigitNumber(string text, int start, out int end, ref int scanned,
        long searchStarted, long passStarted, ref bool timedOut)
    {
        int position = start;
        if (text[position] == '0' && position + 1 < text.Length && text[position + 1] is 'x' or 'X')
        {
            position += 2;
            int digits = position;
            while (position < text.Length && IsAsciiHex(text[position]))
            {
                position++;
                scanned++;
                if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            }
            if (timedOut) { end = 0; return false; }
            if (position == digits) { end = 0; return false; }
        }
        else
        {
            while (position < text.Length && IsAsciiDigit(text[position]))
            {
                position++;
                scanned++;
                if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            }
            if (timedOut) { end = 0; return false; }
            int integerEnd = position;
            int dotEnd = -1;
            if (position < text.Length && text[position] == '.')
            {
                position++;
                dotEnd = position;
                while (position < text.Length && IsAsciiDigit(text[position]))
                {
                    position++;
                    scanned++;
                    if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
                }
                if (timedOut) { end = 0; return false; }
            }
            TryScanExponent(text, ref position, ref scanned, searchStarted, passStarted, ref timedOut);
            if (timedOut) { end = 0; return false; }
            while (position < text.Length && IsCSharpNumberSuffix(text[position]))
            {
                position++;
                scanned++;
                if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
            }
            if (timedOut) { end = 0; return false; }
            if (HasWordBoundary(text, position)) { end = position; return true; }
            if (dotEnd >= 0)
            {
                if (HasWordBoundary(text, dotEnd)) { end = dotEnd; return true; }
                if (HasWordBoundary(text, integerEnd)) { end = integerEnd; return true; }
                end = 0;
                return false;
            }
            end = 0;
            return false;
        }

        while (position < text.Length && IsCSharpNumberSuffix(text[position]))
        {
            position++;
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
        }
        if (timedOut) { end = 0; return false; }
        if (HasWordBoundary(text, position)) { end = position; return true; }
        end = 0;
        return false;
    }

    private static bool TryScanExponent(string text, ref int position, ref int scanned,
        long searchStarted, long passStarted, ref bool timedOut)
    {
        if (position >= text.Length || text[position] is not ('e' or 'E')) return false;
        int digit = position + 1;
        if (digit < text.Length && text[digit] is '+' or '-') digit++;
        int firstDigit = digit;
        while (digit < text.Length && IsAsciiDigit(text[digit]))
        {
            digit++;
            scanned++;
            if ((scanned & 255) == 0 && SearchExceeded(scanned, searchStarted, passStarted, ref timedOut)) break;
        }
        if (timedOut) return false;
        if (digit == firstDigit) return false;
        position = digit;
        return true;
    }

    private static bool HasWordBoundary(string text, int position)
    {
        bool before = position > 0 && IsAsciiWord(text[position - 1]);
        bool after = position < text.Length && IsAsciiWord(text[position]);
        return before != after;
    }

    private static bool IsAsciiDigit(char value) => value is >= '0' and <= '9';
    private static bool IsAsciiHex(char value) => IsAsciiDigit(value) || value is >= 'A' and <= 'F' or >= 'a' and <= 'f';
    private static bool IsCSharpNumberSuffix(char value) => value is 'f' or 'F' or 'd' or 'D' or 'm' or 'M' or 'u' or 'U' or 'l' or 'L';

    private static bool SearchExceeded(int scanned, long searchStarted, long passStarted, ref bool timedOut)
    {
        if (Stopwatch.GetElapsedTime(passStarted) > PassTimeout) return true;
        if (scanned > 0 && Stopwatch.GetElapsedTime(searchStarted) > MatchTimeout)
        {
            timedOut = true;
            return true;
        }
        return false;
    }

    private static bool IsAsciiWord(char value) =>
        value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_';

}
