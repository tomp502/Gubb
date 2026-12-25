using System.Globalization;
using System.Text;
using Gubb.Compilation;
using Gubb.Ui;

namespace Gubb.Html;

internal static class ControlsClassEmitter
{
    public static string Generate(CompiledUiDescription description, string controlsClass, string formPath,
        GubbComponentDeclarations? componentDeclarations = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(controlsClass);
        ArgumentException.ThrowIfNullOrWhiteSpace(formPath);

        if (controlsClass.StartsWith("global::", StringComparison.Ordinal))
            throw Error($"ControlsClass '{controlsClass}' must use a dot-separated C# class name without the global:: prefix.");
        string[] classParts = controlsClass.Split('.');
        if (!HtmlBindingPlan.IsQualifiedType(controlsClass))
            throw Error($"ControlsClass '{controlsClass}' must be a qualified C# class name.");

        string sourceClassName = classParts[^1];
        string escapedClassName = HtmlBindingPlan.EscapeIdentifier(classParts[^1]);
        string classNamespace = string.Join('.', classParts[..^1].Select(HtmlBindingPlan.EscapeIdentifier));
        var controls = CollectControls(description, componentDeclarations, sourceClassName, formPath);
        var source = new StringBuilder();
        source.AppendLine("#nullable enable");
        if (classNamespace.Length != 0)
        {
            source.Append("namespace ").Append(classNamespace).AppendLine(";");
            source.AppendLine();
        }

        source.AppendLine("/// <summary>Provides typed references to named controls in one UI instance.</summary>");
        source.Append("internal sealed class ").Append(escapedClassName).AppendLine();
        source.AppendLine("{");
        source.AppendLine("    private readonly global::Gubb.Ui.UiInstance _instance;");
        for (int index = 0; index < controls.Count; index++)
            source.Append("    private ").Append(controls[index].TypeName).Append("? __control")
                .Append(index.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
        source.AppendLine();
        source.Append("    public ").Append(HtmlBindingPlan.EscapeIdentifier(sourceClassName))
            .AppendLine("(global::Gubb.Ui.UiInstance instance)");
        source.AppendLine("    {");
        source.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(instance);");
        source.AppendLine("        _instance = instance;");
        source.AppendLine("    }");

        for (int index = 0; index < controls.Count; index++)
        {
            (string id, string memberName, string typeName) = controls[index];
            string field = "__control" + index.ToString(CultureInfo.InvariantCulture);
            string idLiteral = HtmlBindingPlan.Literal(id);
            string escapedIdLiteral = System.Security.SecurityElement.Escape(idLiteral)!;
            source.AppendLine();
            source.Append("    /// <summary>Gets the control with authored ID <c>").Append(escapedIdLiteral)
                .AppendLine("</c> from this UI instance.</summary>");
            source.AppendLine("    /// <remarks>The first successful lookup is cached by this helper instance. Create a new helper after replacing the control.</remarks>");
            source.Append("    public ");
            if (HidesObjectMember(memberName)) source.Append("new ");
            source.Append(typeName).Append(' ')
                .Append(HtmlBindingPlan.EscapeIdentifier(memberName)).Append(" => ")
                .Append(field).Append(" ??= _instance.GetControl<").Append(typeName).Append(">(")
                .Append(idLiteral).AppendLine(");");
        }

        source.AppendLine("}");
        return source.ToString();

        HtmlCompilationException Error(string message) => new(formPath, 1, 1, message);
    }

    private static List<NamedControl> CollectControls(CompiledUiDescription description,
        GubbComponentDeclarations? componentDeclarations, string className, string formPath)
    {
        if (description.RootNodeIndex < 0 || description.RootNodeIndex >= description.Nodes.Count)
            throw new HtmlCompilationException(formPath, 1, 1, "The compiled form has no valid root node for ControlsClass generation.");

        var registry = CompiledUiRegistry.CreateDefault();
        var pending = new Stack<(int Index, bool IsRoot)>();
        pending.Push((description.RootNodeIndex, true));
        var controls = new List<NamedControl>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        while (pending.TryPop(out (int Index, bool IsRoot) current))
        {
            if (current.Index < 0 || current.Index >= description.Nodes.Count)
                throw new HtmlCompilationException(formPath, 1, 1, "The compiled form contains an invalid child reference while generating ControlsClass.");

            CompiledNodeDefinition node = description.Nodes[current.Index];
            if (!current.IsRoot && node.IsInstanceBoundary) continue;

            if (node.Id is { } id)
            {
                string memberName = ToMemberName(id);
                if (!HtmlBindingPlan.IsIdentifier(memberName))
                    throw NameError(id, memberName, formPath,
                        $"ID '{id}' maps to '{memberName}', which is not a valid C# identifier.");
                if (StringComparer.Ordinal.Equals(memberName, className))
                    throw NameError(id, memberName, formPath,
                        $"ID '{id}' maps to '{memberName}', which conflicts with the generated controls class name.");
                if (names.TryGetValue(memberName, out string? existingId))
                    throw NameError(id, memberName, formPath,
                        $"IDs '{existingId}' and '{id}' both map to '{memberName}'.");

                names.Add(memberName, id);
                controls.Add(new NamedControl(id, memberName,
                    current.IsRoot ? "global::Gubb.Ui.UiInstance" : ResolveType(node, registry, componentDeclarations)));
            }

            for (int childIndex = node.Content.Count - 1; childIndex >= 0; childIndex--)
                if (node.Content[childIndex] is CompiledContent.Node child)
                    pending.Push((child.Index, false));
        }

        return controls;
    }

    private static string ResolveType(CompiledNodeDefinition node, CompiledUiRegistry registry,
        GubbComponentDeclarations? componentDeclarations)
    {
        if (node.Kind == "component" && componentDeclarations is not null)
        {
            string? key = node.Properties.FirstOrDefault(property => property.Key == "component-key")?.Value.Value as string;
            GubbComponentDeclaration? declaration = key is null
                ? null
                : componentDeclarations.Components.FirstOrDefault(component => component.Key == key);
            if (declaration is not null && HtmlBindingPlan.IsQualifiedType(declaration.TypeName))
                return QualifyType(declaration.TypeName);
        }

        if (registry.Kinds.TryGetValue(node.Kind, out CompiledUiRegistry.KindDefinition? kind) &&
            kind.ElementType is { } elementType && elementType.FullName is { } fullName &&
            HtmlBindingPlan.IsQualifiedType(fullName))
            return QualifyType(fullName);

        return "global::Gubb.Ui.UiElement";
    }

    private static string QualifyType(string typeName)
    {
        string candidate = typeName.StartsWith("global::", StringComparison.Ordinal) ? typeName[8..] : typeName;
        return "global::" + string.Join('.', candidate.Split('.').Select(HtmlBindingPlan.EscapeIdentifier));
    }

    private static string ToMemberName(string id)
    {
        var member = new StringBuilder(id.Length);
        bool capitalise = true;
        foreach (char character in id)
        {
            UnicodeCategory category = char.GetUnicodeCategory(character);
            bool isWordCharacter = char.IsLetterOrDigit(character) || category is
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
            if (!isWordCharacter)
            {
                capitalise = true;
                continue;
            }

            member.Append(capitalise ? char.ToUpperInvariant(character) : character);
            capitalise = false;
        }

        return member.ToString();
    }

    private static bool HidesObjectMember(string memberName) => memberName is
        "Equals" or "GetHashCode" or "GetType" or "ToString" or "ReferenceEquals" or "MemberwiseClone" or "Finalize";

    private static HtmlCompilationException NameError(string id, string memberName, string formPath, string detail) =>
        new(formPath, 1, 1,
            $"Cannot generate controls member '{memberName}' from ID '{id}': {detail} Rename the ID so each generated C# member is a valid, unique identifier and does not match the controls class name.");

    private sealed record NamedControl(string Id, string MemberName, string TypeName);
}
