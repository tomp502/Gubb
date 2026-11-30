using System.Text;
using Gubb.Compilation;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Styling;

namespace Gubb.Designer;

internal sealed record DesignerFrameSettings(UiFrameMode Mode, string Title, string ThemeName,
    bool Active, int HoveredButton, int PressedButton, string? AppThemeCssPath, string? FrameCssPath);

internal sealed record DesignerFrameStyles(DesignerFrameSettings Settings, StyleSheet[] AppThemeStyleSheets,
    StyleSheet[]? FrameStyleSheets, CompiledUiDescription? AppThemeCss, CompiledUiDescription? FrameCss,
    IReadOnlyList<RelativeCssInput> ConfiguredInputs);

internal static class DesignerFrameConfiguration
{
    private const int MaximumCssBytes = 1_048_576;

    internal static (CompiledUiDescription Description, StyleSheet StyleSheet) CompileCss(string source, string path)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Encoding.UTF8.GetByteCount(source) > MaximumCssBytes)
            throw new InvalidDataException($"Stylesheet '{path}' exceeds the 1 MiB input limit.");
        string html = $"<style>\n{source}\n</style>\n<div id=\"designer-theme-root\"></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(html, path, includeSourceMap: false);
        if (description.Rules.SelectMany(rule => rule.Declarations).Any(declaration => declaration.Important))
            throw new InvalidDataException($"Stylesheet '{path}' contains !important, which the Designer frame and app-theme inputs do not accept.");
        return (description, CompiledUiLoader.LoadStyleSheet(description));
    }

    internal static RelativeCssInput ReadCssInput(string path, string identity)
    {
        string fullPath = CssCatalogueFileReader.ResolveCssPath(path);
        var reader = new CssCatalogueFileReader();
        CssCatalogueFileReadResult read = reader.ReadWithProvenance(fullPath, $"Designer {identity} stylesheet");
        if (!read.IsValidUtf8)
            throw new InvalidDataException($"Designer {identity} stylesheet '{fullPath}' is not valid UTF-8.");
        return new RelativeCssInput(identity, fullPath, read.Text, read.Sha256, read.IsValidUtf8,
            read.HasUtf8Bom, IsSuppliedDraft: false);
    }
}
