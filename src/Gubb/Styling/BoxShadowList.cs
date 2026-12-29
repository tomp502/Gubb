using System.Collections;

namespace Gubb.Styling;

/// <summary>An ordered, immutable CSS box-shadow list containing one or more layers.</summary>
public sealed class BoxShadowList : IReadOnlyList<BoxShadow>, IEquatable<BoxShadowList>
{
    private readonly BoxShadow[] _items;

    /// <summary>Creates a non-empty shadow list from the supplied layers.</summary>
    public BoxShadowList(IEnumerable<BoxShadow> shadows)
    {
        ArgumentNullException.ThrowIfNull(shadows);
        _items = shadows.ToArray();
        if (_items.Length == 0) throw new ArgumentException("A box-shadow list must contain at least one layer.", nameof(shadows));
    }

    /// <summary>Creates a single-layer shadow list.</summary>
    public BoxShadowList(BoxShadow shadow) => _items = [shadow];

    private BoxShadowList(BoxShadow[] shadows)
    {
        _items = shadows;
        if (_items.Length == 0) throw new ArgumentException("A box-shadow list must contain at least one layer.", nameof(shadows));
    }

    internal static BoxShadowList CreateOwned(BoxShadow[] shadows) => new(shadows);

    /// <summary>Gets the number of shadow layers.</summary>
    public int Count => _items.Length;

    /// <summary>Gets a shadow layer by its CSS paint order.</summary>
    public BoxShadow this[int index] => _items[index];

    /// <summary>Parses a comma-separated CSS box-shadow list; <c>none</c> returns null.</summary>
    public static BoxShadowList? Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return null;

        var shadows = new List<BoxShadow>();
        int start = 0;
        int depth = 0;
        IReadOnlyList<CssAuthoredToken> tokens = CssAuthoredTokens.Create(value,
            Math.Max(1, value.Length), Math.Max(1, value.Length)).Tokens;
        foreach (CssAuthoredToken token in tokens)
        {
            if (token.Kind == CssAuthoredTokenKind.Function ||
                token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is "(" or "[" or "{")
            {
                depth++;
            }
            else if (token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is ")" or "]" or "}")
            {
                depth--;
            }
            else if (depth == 0 && token.Kind == CssAuthoredTokenKind.Punctuation && token.Text == ",")
            {
                AddLayer(value[start..token.Start]);
                start = token.Start + token.Text.Length;
            }
        }

        AddLayer(value[start..]);
        return new BoxShadowList(shadows);

        void AddLayer(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) throw Invalid();
            BoxShadow? shadow = BoxShadow.Parse(source.Trim());
            if (shadow is null) throw Invalid();
            shadows.Add(shadow.Value);
        }

        static FormatException Invalid() => new("box-shadow requires one or more comma-separated supported shadows.");
    }

    /// <inheritdoc />
    public bool Equals(BoxShadowList? other) => other is not null && _items.AsSpan().SequenceEqual(other._items);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is BoxShadowList other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (BoxShadow shadow in _items) hash.Add(shadow);
        return hash.ToHashCode();
    }

    /// <summary>Compares two lists by layer count, order and values.</summary>
    public static bool operator ==(BoxShadowList? left, BoxShadowList? right) =>
        ReferenceEquals(left, right) || left is not null && left.Equals(right);

    /// <summary>Compares two lists by layer count, order and values.</summary>
    public static bool operator !=(BoxShadowList? left, BoxShadowList? right) => !(left == right);

    /// <summary>Formats the ordered layers as a canonical CSS box-shadow list.</summary>
    public override string ToString() => string.Join(", ", _items.Select(shadow => shadow.ToString()));

    /// <inheritdoc />
    public IEnumerator<BoxShadow> GetEnumerator() => ((IEnumerable<BoxShadow>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
