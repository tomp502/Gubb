using System.Buffers;
using System.Globalization;
using System.Text;

namespace Gubb.Controls;

internal static class TypeAheadText
{
    internal static bool IsValidInput(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 128) return false;
        for (int index = 0; index < text.Length;)
        {
            OperationStatus status = Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed);
            if (status != OperationStatus.Done || rune.Value == ' ') return false;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            index += consumed;
        }
        return true;
    }

    internal static string NextPrefix(string prefix, string text, bool continuing)
    {
        if (!continuing) return text;
        if (IsSingleTextElement(prefix) && IsSingleTextElement(text) &&
            string.Equals(prefix, text, StringComparison.OrdinalIgnoreCase)) return prefix;
        return prefix.Length + text.Length <= 128 ? prefix + text : text;
    }

    private static bool IsSingleTextElement(string text)
    {
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        return elements.MoveNext() && !elements.MoveNext();
    }
}
