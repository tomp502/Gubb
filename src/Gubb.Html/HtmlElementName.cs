using System;
using System.Linq;

namespace Gubb.Compilation;

internal static class HtmlElementName
{
    internal static bool IsNamedElementName(string name) => name.Length >= 3 && name.Contains('-') &&
        name[0] is >= 'a' and <= 'z' && name.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    internal static string MarkupName(string stem)
    {
        var result = new System.Text.StringBuilder(stem.Length + 8);
        for (int index = 0; index < stem.Length; index++)
        {
            char character = stem[index];
            if (char.IsUpper(character))
            {
                if (index != 0 && result.Length != 0 && result[result.Length - 1] != '-') result.Append('-');
                result.Append(char.ToLowerInvariant(character));
            }
            else if (char.IsLetterOrDigit(character)) result.Append(char.ToLowerInvariant(character));
            else if (result.Length != 0 && result[result.Length - 1] != '-') result.Append('-');
        }
        return result.ToString().Trim('-');
    }
}
