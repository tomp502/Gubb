namespace Gubb.Compilation;

internal static class ComponentBindingSpelling
{
    internal static string ToBindingName(string propertyName)
    {
        var result = new System.Text.StringBuilder(propertyName.Length + 8);
        for (int index = 0; index < propertyName.Length; index++)
        {
            char character = propertyName[index];
            if (char.IsUpper(character))
            {
                if (index != 0) result.Append('-');
                result.Append(char.ToLowerInvariant(character));
            }
            else result.Append(character);
        }
        return result.ToString();
    }
}
