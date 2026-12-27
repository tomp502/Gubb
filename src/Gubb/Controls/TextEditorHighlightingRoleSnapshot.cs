using Gubb.Styling;

namespace Gubb.Controls;

internal sealed class TextEditorHighlightingRoleSnapshot
{
    internal readonly record struct RoleSpan(int Start, int End, string Role);

    private readonly RoleSpan[] _spans;
    internal TextEditorHighlightingRoleSnapshot(RoleSpan[] ownedSpans)
    {
        _spans = ownedSpans ?? throw new ArgumentNullException(nameof(ownedSpans));
    }

    internal TextEditorHighlightingSnapshot Materialize(IReadOnlyDictionary<string, RgbaColor> colours,
        bool useEditorForegroundForSelectedSpans, TextEditorHighlightingPassBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(colours);
        if (budget is not null && !budget.TryCharge(_spans.Length))
            return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
        var spans = new TextEditorHighlightingSnapshot.Span[_spans.Length];
        for (int index = 0; index < _spans.Length; index++)
        {
            if (budget is not null && !budget.TryCharge(1))
                return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
            RoleSpan roleSpan = _spans[index];
            if (!colours.TryGetValue(roleSpan.Role, out RgbaColor colour))
                throw new InvalidDataException($"The effective built-in highlighting palette is missing role '{roleSpan.Role}'.");
            spans[index] = new TextEditorHighlightingSnapshot.Span(roleSpan.Start, roleSpan.End, colour);
        }
        if (budget is not null && !budget.TryComplete())
            return TextEditorHighlightingSnapshot.Plain(budget.FailureDiagnostic);
        return TextEditorHighlightingSnapshot.FromOwnedSpans(spans, useEditorForegroundForSelectedSpans);
    }
}
