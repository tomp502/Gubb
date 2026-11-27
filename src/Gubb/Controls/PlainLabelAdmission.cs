namespace Gubb.Controls;

/// <summary>Shared admission rules for ordinary plain Label text and its drawing size.</summary>
internal static class PlainLabelAdmission
{
    internal const int MaximumTextLength = 4096;
    internal const double MaximumFontSize = 256;

    internal static void ValidateText(string text, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(text, parameterName);
        if (text.Length > MaximumTextLength)
            throw new ArgumentException($"Label text cannot exceed {MaximumTextLength} UTF-16 code units.", parameterName);
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (value == '\0')
                throw new ArgumentException("Label text cannot contain NUL.", parameterName);
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]))
                    throw new ArgumentException("Label text must contain well-formed UTF-16.", parameterName);
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("Label text must contain well-formed UTF-16.", parameterName);
        }
    }

    internal static bool IsValidFontSize(double value) => double.IsFinite(value) && value > 0 && value <= MaximumFontSize;

    internal static void ValidateFontSize(double value, string parameterName)
    {
        if (!IsValidFontSize(value))
            throw new ArgumentOutOfRangeException(parameterName, $"Label font size must be positive, finite and no greater than {MaximumFontSize}.");
    }
}
