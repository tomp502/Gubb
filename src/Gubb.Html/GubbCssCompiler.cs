using Gubb.Compilation;

namespace Gubb.Html;

/// <summary>Applies Gubb CSS to the compiled form produced by a form compiler.</summary>
public static class GubbCssCompiler
{
    /// <summary>Returns a new description with the supplied CSS rules after any existing rules.</summary>
    /// <param name="description">The compiled form. Supply a source map (even an empty one) to retain CSS locations.</param>
    /// <param name="css">Self-contained Gubb CSS. Imports require the build tool's file-based stylesheet route.</param>
    /// <param name="file">The name shown in diagnostics and source locations.</param>
    /// <remarks>Each call resolves its own keyframes. Normal selector specificity and importance apply across calls.</remarks>
    /// <exception cref="HtmlCompilationException">The CSS cannot be compiled.</exception>
    public static CompiledUiDescription Append(CompiledUiDescription description, string css, string file = "<css>")
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(css);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        return Compile(description, css, file, null, new CssCompiler.InlineStyleSource(0, css));
    }

    internal static CompiledUiDescription AppendStyleSheet(CompiledUiDescription description,
        RelativeCssSource inputs, string styleSheet)
        => Compile(description, string.Empty, inputs.HtmlPath, inputs, new CssCompiler.LinkedStyleSource(styleSheet, 0));

    private static CompiledUiDescription Compile(CompiledUiDescription description, string source, string file,
        RelativeCssSource? inputs, CssCompiler.StyleSource style)
    {
        var locations = description.SourceMap?.Locations.ToList();
        var compiler = new CssCompiler(source, file, null, null, null, inputs, locations);
        compiler.ParseStyleSources([style], description.Rules);
        compiler.ValidateRetainedDeclarations(description.Nodes.SelectMany(node => node.InlineStyle));

        return new CompiledUiDescription(description.Nodes, compiler.Rules, description.RootNodeIndex,
            locations is null ? null : new CompiledSourceMap(locations));
    }
}
