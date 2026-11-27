namespace Gubb.Styling;

// A bounded CSS subset: comma-separated names, optionally quoted, without escapes.
internal static class FontFamilyList
{
    internal static bool IsValid(string? value)
    {
        if (value is null) return true;
        try { Parse(value); return true; }
        catch (FormatException) { return false; }
    }

    internal static string[] Parse(string value)
    {
        if (value.Length > 512) throw new FormatException("Font family lists are limited to 512 characters.");
        string[] names = value.Split(',');
        if (names.Length > 16) throw new FormatException("Font family lists are limited to 16 families.");
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i].Trim();
            bool quoted = name.Length >= 2 && name[0] is '\'' or '"' && name[^1] == name[0];
            if (quoted) name = name[1..^1];
            if (string.IsNullOrWhiteSpace(name) || name.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-' or '_')) ||
                !quoted && name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(part => char.IsDigit(part[0])))
                throw new FormatException("Font families require names or quoted names separated by commas; escapes are unsupported.");
            names[i] = name;
        }
        return names;
    }
}
