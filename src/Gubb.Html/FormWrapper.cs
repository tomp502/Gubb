using Gubb.Controls;
using Gubb.Html;

namespace Gubb.Compilation;

/// <summary>Interprets a GubbWrapper input after the form compiler or codec has checked its tree.</summary>
internal sealed class FormWrapper
{
    // These IDs travel in a normal .gubb file. Only a wrapper build interprets them.
    internal const string VisualId = "__gubb_wrapper_visual";
    internal const string BodyId = "__gubb_wrapper_body";
    private const string ParameterPrefix = "__gubb_wrapper_parameter_";

    private readonly HashSet<string> parameterNames = new(StringComparer.Ordinal);
    private readonly int visualIndex;
    private readonly int bodyIndex;

    internal string SourcePath { get; }
    internal CompiledUiDescription Description { get; }
    internal string VisualKind => Description.Nodes[visualIndex].Kind;
    internal IReadOnlyList<string> VisualClasses => Description.Nodes[visualIndex].Classes;

    internal FormWrapper(string sourcePath, CompiledUiDescription description)
    {
        SourcePath = sourcePath;
        Description = description;

        CompiledNodeDefinition shell = description.Nodes[description.RootNodeIndex];
        if (shell.Kind != "element" || shell.Id is not null || shell.Classes.Count != 0 ||
            shell.Properties.Count != 0 || shell.InlineStyle.Count != 0 || shell.Events.Count != 0 || shell.IsInstanceBoundary)
            throw Error("Expected a plain document shell.");
        if (shell.Content is not [CompiledContent.Node visual])
            throw Error("Expected one visual root inside the document shell.");

        visualIndex = visual.Index;
        if (VisualKind is not ("element" or "expander") || description.Nodes[visualIndex].Id is null)
            throw Error("Expected a wrapper visual root. An ordinary form cannot be used as a wrapper.");

        if (VisualKind == "element" && description.Nodes[visualIndex].Tag != "div")
            throw Error("A generic wrapper visual root must be a div.");

        bodyIndex = -1;
        for (int index = 0; index < description.Nodes.Count; index++)
        {
            if (index == description.RootNodeIndex)
                continue;

            CompiledNodeDefinition node = description.Nodes[index];
            bool expander = index == visualIndex && node.Kind == "expander";
            if (!expander && node.Kind is not ("element" or "label"))
                throw Error($"A presentation wrapper cannot contain '{node.Kind}'.");
            if (node.IsInstanceBoundary || node.Events.Count != 0)
                throw Error("A wrapper cannot declare a private scope or event handler.");
            foreach (CompiledPropertyValue property in node.Properties)
                if (!expander || property.Key is not ("caption" or "is-expanded"))
                    throw Error($"Property '{property.Key}' is not allowed in a wrapper.");

            if (node.Id is null || index == visualIndex && node.Id == VisualId)
                continue;
            if (node.Id == BodyId)
            {
                if (bodyIndex >= 0 || index == visualIndex || node.Kind != "element" || node.Tag != "div" || node.Content.Count != 0)
                    throw Error("The wrapper needs one empty generic body inside its visual root.");
                bodyIndex = index;
                continue;
            }

            if (ParameterName(node) is not { } name || !CompiledComponentParameters.IsValidName(name))
                throw Error($"Unexpected identifier '{node.Id}' in a wrapper.");
            if (node.Tag is "br" or "hr" or "col")
                throw Error($"Parameter '{name}' cannot target an empty {node.Tag} element.");
            if (!expander && node.Content.Any(item => item is not CompiledContent.Text))
                throw Error($"Parameter '{name}' requires a literal text destination.");
            if (expander && !node.Properties.Any(property => property.Key == "caption"))
                throw Error($"Parameter '{name}' requires a default caption.");
            if (!parameterNames.Add(name))
                throw Error($"Parameter '{name}' is repeated.");
        }
        if (bodyIndex < 0)
            throw Error("The wrapper needs one empty body.");
        if (parameterNames.Count > CompiledComponentParameters.MaximumCount)
            throw Error($"A wrapper accepts at most {CompiledComponentParameters.MaximumCount} parameters.");
    }

    internal bool Accepts(string name) => parameterNames.Contains(name);

    internal static string ParameterId(string name) => ParameterPrefix + name;

    private static string? ParameterName(CompiledNodeDefinition node) =>
        node.Id is { } id && id.StartsWith(ParameterPrefix, StringComparison.Ordinal) ? id[ParameterPrefix.Length..] : null;

    internal void Place(int index, int depth, string? id, IReadOnlyList<string> classes,
        IReadOnlyList<CompiledStyleValue> inline, IReadOnlyDictionary<string, string> parameters,
        List<CompiledNodeDefinition> nodes, List<CompiledSourceLocation>? locations, Func<int> reserveNode,
        Func<int, IReadOnlyList<CompiledContent>> makeChildren, Action<int, int>? mapInline = null,
        Action<int>? mapBody = null)
    {
        if (VisualKind == "expander" && string.IsNullOrWhiteSpace(id))
            throw Error("An Expander placement requires an ID.");
        foreach (string name in parameters.Keys)
            if (!Accepts(name))
                throw Error($"Unknown wrapper parameter '{name}'.");

        // Inline keys are unique in the codec. Preserve the winning declarations and their original sources.
        IReadOnlyList<CompiledStyleValue> defaults = Description.Nodes[visualIndex].InlineStyle;
        CompiledStyleValue[] combined = [.. defaults, .. inline];
        int[] winners = CssCompiler.WinningInlineIndexes(combined);
        if (locations is not null && mapInline is not null)
        {
            for (int i = 0; i < winners.Length; i++)
                if (winners[i] >= defaults.Count)
                    mapInline(winners[i] - defaults.Count, i);
        }

        int[]? remap = locations is not null && Description.SourceMap is not null ? new int[Description.Nodes.Count] : null;
        Copy(visualIndex, index, depth);

        if (remap is null)
            return;

        // The caller maps the placement and its inline declarations. Rules are shared across placements.
        foreach (CompiledSourceLocation location in Description.SourceMap!.Locations)
        {
            if (location.Kind is not (CompiledSourceRecordKind.Node or CompiledSourceRecordKind.InlineDeclaration))
                continue;
            if (location.OwnerIndex == Description.RootNodeIndex ||
                location.OwnerIndex == visualIndex && location.Kind == CompiledSourceRecordKind.Node)
                continue;
            int item = location.OwnerIndex == visualIndex
                ? Array.BinarySearch(winners, location.ItemIndex)
                : location.ItemIndex;
            if (item >= 0)
                locations!.Add(location with { OwnerIndex = remap[location.OwnerIndex], ItemIndex = item });
        }

        void Copy(int sourceIndex, int targetIndex, int targetDepth)
        {
            if (targetDepth >= HtmlUiCompiler.MaximumNestingDepth || nodes.Count > HtmlUiCompiler.MaximumNodes)
                throw Error("The composed form exceeds the element count or nesting limit.");
            if (remap is not null)
                remap[sourceIndex] = targetIndex;

            CompiledNodeDefinition source = Description.Nodes[sourceIndex];
            bool root = sourceIndex == visualIndex;
            IReadOnlyList<CompiledPropertyValue> properties = source.Properties;
            string? value = null;
            string? name = ParameterName(source);
            if (name is not null)
                parameters.TryGetValue(name, out value);

            IReadOnlyList<CompiledContent> content;
            if (sourceIndex == bodyIndex)
            {
                mapBody?.Invoke(targetIndex);
                content = makeChildren(targetDepth + 1);
            }
            else if (value is not null && source.Kind != "expander")
            {
                if (source.Kind == "label")
                {
                    try
                    {
                        PlainLabelAdmission.ValidateText(value, name!);
                    }
                    catch (ArgumentException error)
                    {
                        throw Error(error.Message);
                    }
                }
                content = [CompiledContent.TextRun(value)];
            }
            else
            {
                if (value is not null)
                {
                    if (!GroupBox.IsValidCompiledCaption(value))
                        throw Error("The supplied caption is not valid Expander text.");
                    properties = source.Properties.Select(property => property.Key == "caption"
                        ? new CompiledPropertyValue("caption", CompiledValue.From(value)) : property).ToArray();
                }
                var children = new List<CompiledContent>(source.Content.Count);
                foreach (CompiledContent item in source.Content)
                {
                    if (item is CompiledContent.Node child)
                    {
                        int childIndex = reserveNode();
                        Copy(child.Index, childIndex, targetDepth + 1);
                        children.Add(CompiledContent.Child(childIndex));
                    }
                    else
                        children.Add(item);
                }
                content = children;
            }

            nodes[targetIndex] = new(source.Kind, root ? id : null, source.Tag,
                root ? source.Classes.Union(classes, StringComparer.Ordinal).ToArray() : source.Classes,
                properties, root ? winners.Select(i => combined[i]).ToArray() : source.InlineStyle, content);
        }
    }

    private InvalidDataException Error(string message) => new($"GubbWrapper '{SourcePath}': {message}");
}
