using Gubb.Styling;
using Gubb.TextLayout;

namespace Gubb.Rendering.Text;

internal sealed class PortableTextPreparation : TextPreparation
{
    internal new HarfBuzzFreeTypeTextProvider TextProvider => (HarfBuzzFreeTypeTextProvider)base.TextProvider;

    internal PortableTextPreparation() : base(new HarfBuzzFreeTypeTextProvider()) { }

    internal IReadOnlyList<string> GetSupportedTextEditorFontFamilies() =>
        TextProvider.GetSupportedTextEditorFontFamilies();

    internal bool TryPrepareTextEditorFontFamily(string rendererName, string singleFamilyRequest, double fontSize,
        FontWeight weight, bool needsBold, out string? canonicalFamily, out string? error)
    {
        IReadOnlyList<string> supported = GetSupportedTextEditorFontFamilies();
        string? canonical = supported.FirstOrDefault(family =>
            family.Equals(singleFamilyRequest, StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
        {
            canonicalFamily = null;
            error = $"{rendererName} does not report '{singleFamilyRequest}' as an available text family.";
            return false;
        }

        try
        {
            IReadOnlyList<(int Start, int Length)>? boldRuns = needsBold ? [(0, 1)] : null;
            PrepareEditor(" ", fontSize, 0, false, weight, boldRuns, $"\"{canonical}\"");
            canonicalFamily = canonical;
            error = null;
            return true;
        }
        catch (Exception refusal) when (refusal is NotSupportedException or FileNotFoundException)
        {
            canonicalFamily = null;
            error = refusal.Message;
            return false;
        }
    }
}
