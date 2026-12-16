using System.Buffers;
using System.Globalization;
using System.Text;

namespace Gubb.Controls;

/// <summary>Shared UTF-16 and text-element boundary operations for text controls.</summary>
internal static class TextBoundary
{
    internal static int WordBoundary(string text, int position, int direction)
    {
        int cursor = Math.Clamp(position, 0, text.Length);
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int boundaryIndex = Array.BinarySearch(boundaries, cursor);
        if (boundaryIndex < 0) boundaryIndex = ~boundaryIndex;
        if (direction > 0)
        {
            if (boundaryIndex >= boundaries.Length) return text.Length;
            if (WordClass(text, boundaries, boundaryIndex) == 0)
            {
                while (boundaryIndex < boundaries.Length && WordClass(text, boundaries, boundaryIndex) == 0) boundaryIndex++;
                return boundaryIndex == boundaries.Length ? text.Length : boundaries[boundaryIndex];
            }
            int wordClass = WordClass(text, boundaries, boundaryIndex);
            while (boundaryIndex < boundaries.Length && WordClass(text, boundaries, boundaryIndex) == wordClass) boundaryIndex++;
            while (boundaryIndex < boundaries.Length && WordClass(text, boundaries, boundaryIndex) == 0) boundaryIndex++;
            return boundaryIndex == boundaries.Length ? text.Length : boundaries[boundaryIndex];
        }
        if (boundaryIndex <= 0) return 0;
        int previousIndex = boundaryIndex - 1;
        while (previousIndex >= 0 && WordClass(text, boundaries, previousIndex) == 0) previousIndex--;
        if (previousIndex >= 0)
        {
            int wordClass = WordClass(text, boundaries, previousIndex);
            while (previousIndex >= 0 && WordClass(text, boundaries, previousIndex) == wordClass) previousIndex--;
        }
        return previousIndex < 0 ? 0 : boundaries[previousIndex + 1];
    }

    internal static (int Start, int Length) WordRangeAt(string text, int position)
    {
        int logicalStart = Math.Clamp(position, 0, text.Length);
        while (logicalStart > 0 && text[logicalStart - 1] is not ('\r' or '\n')) logicalStart--;
        int logicalEnd = Math.Clamp(position, 0, text.Length);
        while (logicalEnd < text.Length && text[logicalEnd] is not ('\r' or '\n')) logicalEnd++;
        string logicalLine = text[logicalStart..logicalEnd];
        int[] boundaries = StringInfo.ParseCombiningCharacters(logicalLine);
        if (boundaries.Length == 0) return (0, 0);
        int localPosition = Math.Clamp(position - logicalStart, 0, logicalLine.Length);
        int index = Array.BinarySearch(boundaries, localPosition);
        if (index < 0) index = Math.Clamp(~index - 1, 0, boundaries.Length - 1);
        int wordClass = WordClass(logicalLine, boundaries, index);
        if (wordClass == 0) return (position, 0);
        if (wordClass != 1)
        {
            int punctuationEnd = index + 1 == boundaries.Length ? logicalLine.Length : boundaries[index + 1];
            int punctuationStart = logicalStart + boundaries[index];
            return (punctuationStart, punctuationEnd + logicalStart - punctuationStart);
        }
        int start = index, end = index + 1;
        while (start > 0 && WordClass(logicalLine, boundaries, start - 1) == wordClass) start--;
        while (end < boundaries.Length && WordClass(logicalLine, boundaries, end) == wordClass) end++;
        int rangeStart = logicalStart + boundaries[start];
        int rangeEnd = logicalStart + (end == boundaries.Length ? logicalLine.Length : boundaries[end]);
        return (rangeStart, rangeEnd - rangeStart);
    }

    private static int WordClass(string text, int[] boundaries, int index)
    {
        int start = boundaries[index];
        int end = index + 1 == boundaries.Length ? text.Length : boundaries[index + 1];
        OperationStatus status = Rune.DecodeFromUtf16(text.AsSpan(start, end - start), out Rune rune, out _);
        if (status != OperationStatus.Done) return 2;
        if (Rune.IsWhiteSpace(rune)) return 0;
        return rune.Value == '_' || Rune.IsLetterOrDigit(rune) ? 1 : 2;
    }

    internal static int NextBoundary(string text, int position) => position >= text.Length ? text.Length : position + StringInfo.GetNextTextElementLength(text, position);

    internal static bool AreTextElementBoundaries(string text, int first, int second)
    {
        if (first < 0 || second < first || second > text.Length) return false;
        if (first == 0 && second == text.Length) return true;

        int boundary = 0;
        while (boundary < first)
        {
            boundary = NextBoundary(text, boundary);
            if (boundary > first) return false;
        }
        if (boundary == second || second == text.Length) return true;
        while (boundary < second)
        {
            boundary = NextBoundary(text, boundary);
            if (boundary > second) return false;
        }
        return boundary == second;
    }

    internal static (int Start, int End) DeleteRange(string text, int anchor, int caret, bool backward, bool byWord)
    {
        int start = Math.Min(anchor, caret), end = Math.Max(anchor, caret);
        if (start != end) return (start, end);
        int target = byWord
            ? WordBoundary(text, caret, backward ? -1 : 1)
            : backward ? PreviousBoundary(text, caret) : NextBoundary(text, caret);
        return (Math.Min(target, caret), Math.Max(target, caret));
    }

    internal static int SnapBoundary(string text, int position)
    {
        position = Math.Clamp(position, 0, text.Length);
        int start = 0;
        while (start < text.Length)
        {
            int end = NextBoundary(text, start);
            if (position <= end) return position == start ? start : end;
            start = end;
        }
        return text.Length;
    }

    internal static int PreviousBoundary(string text, int position)
    {
        // Segment the truncated prefix to preserve the result at interior UTF-16 positions.
        ReadOnlySpan<char> prefix = text.AsSpan(0, Math.Clamp(position, 0, text.Length));
        int previous = 0;
        for (int offset = 0; offset < prefix.Length;)
        {
            previous = offset;
            offset += StringInfo.GetNextTextElementLength(prefix[offset..]);
        }
        return previous;
    }
}
