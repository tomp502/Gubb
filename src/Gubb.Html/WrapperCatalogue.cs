using System.Xml;
using Gubb.Html;
using Gubb.Xaml;

namespace Gubb.Compilation;

/// <summary>Names published by the project's GubbWrapper inputs, shared by both form compilers.</summary>
internal sealed class WrapperCatalogue
{
    private readonly Dictionary<string, FormWrapper> html = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FormWrapper> xaml = new(StringComparer.Ordinal);

    internal WrapperCatalogue(IEnumerable<FormWrapper> wrappers, GubbComponentDeclarations? declarations = null,
        IReadOnlyList<string>? projectOutputs = null)
    {
        foreach (FormWrapper wrapper in wrappers)
        {
            string stem = Path.GetFileNameWithoutExtension(wrapper.SourcePath);
            string name = HtmlUiCompiler.MarkupName(stem);
            InvalidDataException Conflict(string other) =>
                new($"GubbWrapper '{wrapper.SourcePath}' publishes '{stem}' and '{name}', which conflict with {other}.");

            try { XmlConvert.VerifyNCName(stem); }
            catch (XmlException error)
            {
                throw new InvalidDataException($"GubbWrapper '{wrapper.SourcePath}' needs a valid XAML element name.", error);
            }

            if (XamlUiCompiler.IsReservedName(stem) || name.StartsWith("gubb-", StringComparison.Ordinal))
                throw Conflict("a reserved Gubb element name");
            if (!HtmlUiCompiler.IsNamedElementName(name))
                throw new InvalidDataException($"GubbWrapper '{wrapper.SourcePath}' needs a hyphenated HTML name. Use a name such as SettingsSection.");

            if (html.TryGetValue(name, out FormWrapper? previous))
                throw Conflict($"GubbWrapper '{previous.SourcePath}'");
            foreach (string output in projectOutputs ?? [])
                if (HtmlUiCompiler.MarkupName(Path.GetFileNameWithoutExtension(output)) == name)
                    throw Conflict($"form output '{output}'");

            string shortName = ComponentBindingSpelling.ToBindingName(stem);
            foreach (GubbComponentDeclaration component in declarations?.Components ?? [])
                if (HtmlUiCompiler.MatchesName(component, name) || XamlUiCompiler.MatchesName(component, stem, shortName))
                    throw Conflict($"registered component '{component.Key}' in '{component.AssemblyName}'");

            html.Add(name, wrapper);
            xaml.Add(stem, wrapper);
        }
    }

    internal FormWrapper? FindHtml(string name) => html.GetValueOrDefault(name);

    internal FormWrapper? FindXaml(string name) => xaml.GetValueOrDefault(name);
}
