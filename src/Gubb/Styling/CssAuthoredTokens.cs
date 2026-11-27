using System.Globalization;
using System.Text;

namespace Gubb.Styling;

internal enum CssAuthoredTokenKind { Whitespace, Identifier, Function, String, Number, Dimension, Percentage, Hash, AtKeyword, Punctuation }

internal readonly record struct CssAuthoredToken(CssAuthoredTokenKind Kind, int Start, int Length, string Text, string? Decoded = null);

/// <summary>Bounded flat CSS token extents retained with authored values for safe var() substitution.</summary>
internal sealed class CssAuthoredTokens
{
    internal const int DefaultMaximumTokens = 1_024;
    internal const int DefaultMaximumCharacters = 4_096;

    internal IReadOnlyList<CssAuthoredToken> Tokens { get; }
    internal string Source { get; }

    private CssAuthoredTokens(string source, List<CssAuthoredToken> tokens) => (Source, Tokens) = (source, tokens.AsReadOnly());

    internal static CssAuthoredTokens Create(string source, int maximumTokens = DefaultMaximumTokens, int maximumCharacters = DefaultMaximumCharacters)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > maximumCharacters) throw new FormatException($"An authored CSS declaration exceeds {maximumCharacters} UTF-16 characters.");
        var tokens = new List<CssAuthoredToken>();
        var delimiters = new List<char>();
        for (int i = 0; i < source.Length;)
        {
            int start = i;
            char c = source[i];
            CssAuthoredTokenKind kind;
            string? decoded = null;
            if (IsWhitespace(c))
            {
                while (i < source.Length && IsWhitespace(source[i])) i++;
                kind = CssAuthoredTokenKind.Whitespace;
            }
            else if (c is '\'' or '"')
            {
                char quote = c; i++;
                while (i < source.Length && source[i] != quote)
                {
                    if (source[i] == '\\')
                    {
                        if (++i >= source.Length) throw new FormatException("A CSS string ends with an incomplete escape.");
                        if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
                    }
                    else if (source[i] is '\r' or '\n' or '\f') throw new FormatException("A CSS string contains an unescaped line break.");
                    i++;
                }
                if (i >= source.Length) throw new FormatException("A CSS string is not closed.");
                i++; kind = CssAuthoredTokenKind.String;
            }
            else if (IsNumberStart(source, i))
            {
                i = ConsumeNumber(source, i);
                if (i < source.Length && source[i] == '%') { i++; kind = CssAuthoredTokenKind.Percentage; }
                else if (i < source.Length && WouldStartIdentifier(source, i)) { i = ConsumeName(source, i, out _); kind = CssAuthoredTokenKind.Dimension; }
                else kind = CssAuthoredTokenKind.Number;
            }
            else if (c == '#' && i + 1 < source.Length && WouldStartIdentifier(source, i + 1))
            {
                i = ConsumeName(source, i + 1, out decoded);
                kind = CssAuthoredTokenKind.Hash;
            }
            else if (c == '@' && i + 1 < source.Length && WouldStartIdentifier(source, i + 1))
            {
                i = ConsumeName(source, i + 1, out decoded);
                kind = CssAuthoredTokenKind.AtKeyword;
            }
            else if (WouldStartIdentifier(source, i))
            {
                i = ConsumeName(source, i, out decoded);
                if (i < source.Length && source[i] == '(') { i++; kind = CssAuthoredTokenKind.Function; delimiters.Add('('); }
                else kind = CssAuthoredTokenKind.Identifier;
            }
            else
            {
                i++;
                if (c is '(' or '[' or '{') delimiters.Add(c);
                else if (c is ')' or ']' or '}')
                {
                    char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                    if (delimiters.Count == 0 || delimiters[^1] != expected)
                        throw new FormatException("An authored CSS value has mismatched delimiters.");
                    delimiters.RemoveAt(delimiters.Count - 1);
                }
                kind = CssAuthoredTokenKind.Punctuation;
            }
            if (tokens.Count >= maximumTokens) throw new FormatException($"An authored CSS declaration exceeds {maximumTokens} tokens.");
            tokens.Add(new(kind, start, i - start, source[start..i], decoded));
            if (delimiters.Count > 128) throw new FormatException("An authored CSS declaration exceeds 128 nested CSS components.");
        }
        if (delimiters.Count != 0) throw new FormatException("An authored CSS value has unclosed delimiters.");
        return new(source, tokens);
    }

    internal static bool IsCustomPropertyName(string name)
    {
        if (name.Length < 3 || !name.StartsWith("--", StringComparison.Ordinal)) return false;
        try
        {
            CssAuthoredTokens tokens = Create(name);
            return tokens.Tokens.Count == 1 && tokens.Tokens[0].Kind == CssAuthoredTokenKind.Identifier &&
                string.Equals(tokens.Tokens[0].Decoded ?? tokens.Tokens[0].Text, name, StringComparison.Ordinal);
        }
        catch (FormatException) { return false; }
    }

    internal static List<CssAuthoredToken> TokenizeExpanded(string source) => Create(source, 4_096, 16_384).Tokens.ToList();

    internal static bool TryReadDimension(CssAuthoredToken token, out string number, out string unit)
    {
        number = unit = string.Empty;
        if (token.Kind != CssAuthoredTokenKind.Dimension) return false;
        int numberEnd = ConsumeNumber(token.Text, 0);
        if (numberEnd == 0 || numberEnd >= token.Text.Length) return false;
        int end = ConsumeName(token.Text, numberEnd, out string? decoded);
        if (end != token.Text.Length || decoded is null) return false;
        number = token.Text[..numberEnd];
        unit = decoded;
        return true;
    }

    internal static string TrimWhitespace(string source)
    {
        int start = 0, end = source.Length;
        while (start < end && IsWhitespace(source[start])) start++;
        while (end > start && IsWhitespace(source[end - 1])) end--;
        return source[start..end];
    }

    internal static void ValidateVarFunctions(CssAuthoredTokens value)
    {
        var tokens = value.Tokens;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!IsVarFunction(tokens[i])) continue;
            int close = FindClose(tokens, i);
            int cursor = SkipWhitespace(tokens, i + 1, close);
            if (cursor >= close || tokens[cursor].Kind != CssAuthoredTokenKind.Identifier ||
                !IsCustomPropertyName(tokens[cursor].Decoded ?? tokens[cursor].Text))
                throw new FormatException("var() requires one valid custom property name as its first argument.");
            cursor = SkipWhitespace(tokens, cursor + 1, close);
            if (cursor < close && tokens[cursor].Text != ",")
                throw new FormatException("var() accepts a custom property name followed by an optional comma and fallback.");
        }
    }

    internal static bool IsVarFunction(CssAuthoredToken token) => token.Kind == CssAuthoredTokenKind.Function &&
        string.Equals(token.Decoded ?? token.Text[..^1], "var", StringComparison.OrdinalIgnoreCase);

    internal static string SerializeToken(CssAuthoredToken token) => token.Kind switch
    {
        CssAuthoredTokenKind.Identifier when token.Decoded is not null => token.Decoded,
        CssAuthoredTokenKind.Function when token.Decoded is not null => token.Decoded + "(",
        CssAuthoredTokenKind.Hash when token.Decoded is not null => "#" + token.Decoded,
        CssAuthoredTokenKind.AtKeyword when token.Decoded is not null => "@" + token.Decoded,
        _ => token.Text
    };

    internal static int FindClose(IReadOnlyList<CssAuthoredToken> tokens, int functionIndex)
    {
        int depth = 1;
        for (int i = functionIndex + 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == CssAuthoredTokenKind.Function || token.Kind == CssAuthoredTokenKind.Punctuation && token.Text == "(") depth++;
            else if (token.Kind == CssAuthoredTokenKind.Punctuation && token.Text == ")" && --depth == 0) return i;
        }
        throw new FormatException("A var() function is not closed.");
    }

    internal static int SkipWhitespace(IReadOnlyList<CssAuthoredToken> tokens, int start, int end)
    {
        while (start < end && tokens[start].Kind == CssAuthoredTokenKind.Whitespace) start++;
        return start;
    }

    internal static bool IsWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';
    private static bool IsName(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' || c >= 0x80;
    private static bool WouldStartIdentifier(string text, int i) => i < text.Length &&
        (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is not ('\r' or '\n' or '\f') ||
         text[i] is '_' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' || text[i] >= 0x80 ||
         text[i] == '-' && i + 1 < text.Length && (text[i + 1] == '-' || IsName(text[i + 1]) || text[i + 1] == '\\'));
    private static bool IsNumberStart(string text, int i) => char.IsAsciiDigit(text[i]) ||
        text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]) ||
        text[i] is '+' or '-' && i + 1 < text.Length && (char.IsAsciiDigit(text[i + 1]) || text[i + 1] == '.' && i + 2 < text.Length && char.IsAsciiDigit(text[i + 2]));
    private static int ConsumeNumber(string text, int i)
    {
        if (text[i] is '+' or '-') i++;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        if (i + 1 < text.Length && text[i] == '.' && char.IsAsciiDigit(text[i + 1])) { i++; while (i < text.Length && char.IsAsciiDigit(text[i])) i++; }
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            int exponent = i + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-') exponent++;
            if (exponent < text.Length && char.IsAsciiDigit(text[exponent])) { i = exponent + 1; while (i < text.Length && char.IsAsciiDigit(text[i])) i++; }
        }
        return i;
    }
    private static int ConsumeName(string text, int i, out string decoded)
    {
        var builder = new StringBuilder();
        while (i < text.Length)
        {
            if (text[i] == '\\')
            {
                if (i + 1 >= text.Length || text[i + 1] is '\r' or '\n' or '\f') throw new FormatException("A CSS identifier contains an invalid escape.");
                i++;
                if (char.IsAsciiHexDigit(text[i]))
                {
                    int value = 0, count = 0;
                    while (i < text.Length && count < 6 && char.IsAsciiHexDigit(text[i])) { value = checked(value * 16 + int.Parse(text.AsSpan(i, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i++; count++; }
                    if (i < text.Length && IsWhitespace(text[i]))
                    {
                        if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                        i++;
                    }
                    if (!Rune.IsValid(value) || value == 0) value = 0xFFFD;
                    builder.Append(new Rune(value).ToString());
                }
                else { builder.Append(text[i]); i++; }
            }
            else if (IsName(text[i])) { builder.Append(text[i]); i++; }
            else break;
        }
        decoded = builder.ToString();
        return i;
    }
}
