namespace Gubb;

internal static class Utf16Text
{
    internal static bool IsWellFormed(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            if (char.IsHighSurrogate(value[index]))
            {
                if (++index >= value.Length || !char.IsLowSurrogate(value[index])) return false;
            }
            else if (char.IsLowSurrogate(value[index]))
                return false;
        }
        return true;
    }

    internal static void Validate(string value, string parameterName)
    {
        if (!IsWellFormed(value))
            throw new ArgumentException("The string must contain well-formed UTF-16.", parameterName);
    }
}
