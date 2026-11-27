using System.Globalization;
using System.Text;

namespace Gubb.Controls;

internal static class NumericText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static void ValidateCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var format = culture.NumberFormat;
        string[] tokens = [format.PositiveSign, format.NegativeSign, format.NumberDecimalSeparator];
        foreach (string token in tokens)
        {
            if (string.IsNullOrEmpty(token) || !IsValidToken(token))
                throw new ArgumentException("Culture numeric tokens must be nonempty printable text without digits, whitespace, control or format characters.", nameof(culture));
        }
        for (int i = 0; i < tokens.Length; i++)
            for (int j = i + 1; j < tokens.Length; j++)
                if (tokens[i].StartsWith(tokens[j], StringComparison.Ordinal) || tokens[j].StartsWith(tokens[i], StringComparison.Ordinal))
                    throw new ArgumentException("Culture numeric tokens must be pairwise prefix-free.", nameof(culture));
    }

    internal static bool TryParse(string text, CultureInfo culture, out decimal value, out NumericCommitRejectionReason reason)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(culture);
        value = 0;
        if (text.Length == 0) { reason = NumericCommitRejectionReason.EmptyText; return false; }

        NumberFormatInfo format = culture.NumberFormat;
        ReadOnlySpan<char> rest = text.AsSpan();
        bool negative = false;
        if (rest.StartsWith(format.PositiveSign.AsSpan(), StringComparison.Ordinal)) rest = rest[format.PositiveSign.Length..];
        else if (rest.StartsWith(format.NegativeSign.AsSpan(), StringComparison.Ordinal))
        { negative = true; rest = rest[format.NegativeSign.Length..]; }

        int separator = rest.IndexOf(format.NumberDecimalSeparator.AsSpan(), StringComparison.Ordinal);
        if (separator >= 0 && rest[(separator + format.NumberDecimalSeparator.Length)..].IndexOf(format.NumberDecimalSeparator.AsSpan(), StringComparison.Ordinal) >= 0)
        { reason = NumericCommitRejectionReason.InvalidFormat; return false; }
        ReadOnlySpan<char> whole = separator < 0 ? rest : rest[..separator];
        ReadOnlySpan<char> fraction = separator < 0 ? [] : rest[(separator + format.NumberDecimalSeparator.Length)..];
        if (whole.Length + fraction.Length == 0) { reason = NumericCommitRejectionReason.InvalidFormat; return false; }
        if (!AsciiDigits(whole) || !AsciiDigits(fraction)) { reason = NumericCommitRejectionReason.InvalidFormat; return false; }

        int first = 0;
        while (first < whole.Length && whole[first] == '0') first++;
        int lastFraction = fraction.Length;
        while (lastFraction > 0 && fraction[lastFraction - 1] == '0') lastFraction--;
        ReadOnlySpan<char> significantWhole = whole[first..];
        int significantDigits = significantWhole.Length + lastFraction;
        if (significantDigits == 0) { reason = default; return true; }
        int scale = lastFraction;
        if (scale > 28 || significantDigits > 29) { reason = NumericCommitRejectionReason.UnrepresentableValue; return false; }

        UInt128 coefficient = 0;
        foreach (char digit in significantWhole) coefficient = coefficient * 10 + (uint)(digit - '0');
        for (int i = 0; i < lastFraction; i++) coefficient = coefficient * 10 + (uint)(fraction[i] - '0');
        UInt128 max = ((UInt128)1 << 96) - 1;
        if (coefficient > max) { reason = NumericCommitRejectionReason.UnrepresentableValue; return false; }
        uint lo = (uint)coefficient;
        uint mid = (uint)(coefficient >> 32);
        uint hi = (uint)(coefficient >> 64);
        value = new decimal(unchecked((int)lo), unchecked((int)mid), unchecked((int)hi), negative, (byte)scale);
        reason = default;
        return true;
    }

    internal static bool TryParseInvariant(string text, out decimal value, out NumericCommitRejectionReason reason) =>
        TryParse(text, Invariant, out value, out reason);

    internal static string Format(decimal value, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        bool negative = (bits[3] & int.MinValue) != 0;
        int scale = (bits[3] >> 16) & 0x7f;
        UInt128 coefficient = (uint)bits[0] | ((UInt128)(uint)bits[1] << 32) | ((UInt128)(uint)bits[2] << 64);
        if (coefficient == 0) return "0";
        while (scale > 0 && coefficient % 10 == 0) { coefficient /= 10; scale--; }
        Span<char> digitsBuffer = stackalloc char[29];
        int count = 0;
        do { digitsBuffer[count++] = (char)('0' + (int)(coefficient % 10)); coefficient /= 10; } while (coefficient != 0);
        for (int left = 0, right = count - 1; left < right; left++, right--)
            (digitsBuffer[left], digitsBuffer[right]) = (digitsBuffer[right], digitsBuffer[left]);
        var builder = new StringBuilder();
        if (negative) builder.Append(culture.NumberFormat.NegativeSign);
        if (scale == 0) builder.Append(digitsBuffer[..count]);
        else if (count <= scale)
        {
            builder.Append('0').Append(culture.NumberFormat.NumberDecimalSeparator);
            builder.Append('0', scale - count).Append(digitsBuffer[..count]);
        }
        else
        {
            builder.Append(digitsBuffer[..(count - scale)]).Append(culture.NumberFormat.NumberDecimalSeparator).Append(digitsBuffer[(count - scale)..count]);
        }
        return builder.ToString();
    }

    internal static string FormatInvariant(decimal value) => Format(value, Invariant);

    private static bool AsciiDigits(ReadOnlySpan<char> value)
    {
        foreach (char c in value) if (c is < '0' or > '9') return false;
        return true;
    }

    private static bool IsValidToken(string token)
    {
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (char.IsSurrogate(c))
            {
                if (!char.IsHighSurrogate(c) || i + 1 >= token.Length || !char.IsLowSurrogate(token[++i])) return false;
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(token, i - 1);
                if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) return false;
                continue;
            }
            if (c is >= '0' and <= '9' || char.IsWhiteSpace(c)) return false;
            UnicodeCategory current = char.GetUnicodeCategory(c);
            if (current is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) return false;
        }
        return true;
    }
}
