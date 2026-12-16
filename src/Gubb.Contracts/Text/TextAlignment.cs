namespace Gubb.Styling;

/// <summary>Horizontal alignment for text within its available bounds.</summary>
public enum TextAlignment
{
    /// <summary>Place text at the left edge.</summary>
    Left,
    /// <summary>Centre text within the available width.</summary>
    Center,
    /// <summary>Place text against the right edge.</summary>
    Right
}

/// <summary>Controls whether an otherwise unbreakable word may wrap.</summary>
public enum OverflowWrapMode
{
    /// <summary>Wrap at permitted break opportunities; long words may overflow.</summary>
    Normal,
    /// <summary>Allow additional break opportunities inside long words when needed.</summary>
    Anywhere
}

/// <summary>Controls whitespace collapsing, line breaks and wrapping for authored text.</summary>
public enum WhiteSpaceMode
{
    /// <summary>Collapse runs of whitespace and wrap at available break opportunities.</summary>
    Normal,
    /// <summary>Collapse runs of whitespace without wrapping.</summary>
    NoWrap,
    /// <summary>Preserve whitespace and explicit line breaks without wrapping.</summary>
    Pre,
    /// <summary>Preserve whitespace and explicit line breaks while allowing wrapping.</summary>
    PreWrap
}
