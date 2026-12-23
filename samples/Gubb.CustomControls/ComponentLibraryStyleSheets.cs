using Gubb.Compilation;
using Gubb.Styling;

namespace Gubb.CustomControls;

internal static class ComponentLibraryStyleSheets
{
    internal static IReadOnlyList<StyleSheet> Load(string componentName)
    {
        string resourceName = $"{typeof(ComponentLibraryStyleSheets).Namespace}.{componentName}.gubb";
        using Stream stream = typeof(ComponentLibraryStyleSheets).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The compiled {componentName} asset was not embedded.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        return Array.AsReadOnly(new[] { CompiledUiLoader.LoadStyleSheet(description, registry) });
    }
}
