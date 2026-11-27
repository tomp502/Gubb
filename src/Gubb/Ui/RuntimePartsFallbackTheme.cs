using Gubb.Compilation;
using Gubb.Styling;

namespace Gubb.Ui;

internal static class RuntimePartsFallbackTheme
{
    private static readonly Lazy<StyleSheet> Cached = new(Load);
    internal static StyleSheet Sheet => Cached.Value;

    private static StyleSheet Load()
    {
        const string resourceName = "Gubb.Themes.RuntimePartsFallback.gubb";
        using Stream stream = typeof(RuntimePartsFallbackTheme).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The runtime-parts fallback resource '{resourceName}' is missing.");
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }
}
