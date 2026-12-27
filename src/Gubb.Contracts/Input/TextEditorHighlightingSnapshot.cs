using Gubb.Styling;

namespace Gubb.Controls;

internal sealed class TextEditorHighlightingSnapshot
{
    internal readonly record struct Span(int Start, int End, RgbaColor Colour);

    private readonly Span[] _spans;
    internal string? Diagnostic { get; }
    internal bool UseEditorForegroundForSelectedSpans { get; }

    internal TextEditorHighlightingSnapshot(Span[] spans, string? diagnostic, bool useEditorForegroundForSelectedSpans = false)
        : this(spans, diagnostic, useEditorForegroundForSelectedSpans, cloneSpans: true) { }

    private TextEditorHighlightingSnapshot(Span[] spans, string? diagnostic, bool useEditorForegroundForSelectedSpans,
        bool cloneSpans)
    {
        _spans = cloneSpans ? (Span[])spans.Clone() : spans;
        Diagnostic = diagnostic;
        UseEditorForegroundForSelectedSpans = useEditorForegroundForSelectedSpans;
    }

    internal static TextEditorHighlightingSnapshot FromOwnedSpans(Span[] spans, bool useEditorForegroundForSelectedSpans = false)
    {
        ArgumentNullException.ThrowIfNull(spans);
        return new TextEditorHighlightingSnapshot(spans, null, useEditorForegroundForSelectedSpans, cloneSpans: false);
    }

    internal static TextEditorHighlightingSnapshot Plain(string diagnostic) => new([], diagnostic);

    internal RgbaColor GetForeground(int absoluteUtf16Index, RgbaColor fallback)
        => TryGetForeground(absoluteUtf16Index, out RgbaColor foreground) ? foreground : fallback;

    internal bool TryGetForeground(int absoluteUtf16Index, out RgbaColor foreground)
    {
        int low = 0, high = _spans.Length - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            Span span = _spans[middle];
            if (absoluteUtf16Index < span.Start) high = middle - 1;
            else if (absoluteUtf16Index >= span.End) low = middle + 1;
            else { foreground = span.Colour; return true; }
        }
        foreground = default;
        return false;
    }
}
