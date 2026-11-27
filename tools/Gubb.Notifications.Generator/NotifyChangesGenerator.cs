using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Gubb.Notifications.Generator;

[Generator(LanguageNames.CSharp)]
public sealed class NotifyChangesGenerator : IIncrementalGenerator
{
    private const string ClassAttributeName = "Gubb.Notifications.NotifyChangesAttribute";
    private const string PropertyAttributeName = "Gubb.Notifications.NotifyAttribute";
    private const string DependsOnAttributeName = "Gubb.Notifications.DependsOnAttribute";

    private static readonly DiagnosticDescriptor InvalidClass = new(
        "GUBBNTF001", "Unsupported notification class",
        "[NotifyChanges] supports only top-level, non-generic, partial classes without a base class",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor ClassConflict = new(
        "GUBBNTF002", "Notification member conflict",
        "[NotifyChanges] cannot generate notification infrastructure because '{0}' already declares a member named PropertyChanged",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidProperty = new(
        "GUBBNTF003", "Unsupported notified property",
        "[Notify] requires an instance partial property with exactly get; and set; accessors and no implemented accessors, indexer, or explicit interface implementation",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor MissingClassAttribute = new(
        "GUBBNTF004", "Missing notification class marker",
        "[Notify] property '{0}' must be declared in a class marked [NotifyChanges]",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor DuplicateNotificationAttribute = new(
        "GUBBNTF005", "Duplicate notification attribute",
        "Property '{0}' has more than one [Notify] attribute",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidDependency = new(
        "GUBBNTF006", "Invalid computed dependency", "[DependsOn] on '{0}' is invalid: {1}",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor DependencyCycle = new(
        "GUBBNTF007", "Computed dependency cycle", "[DependsOn] contains a cycle: {0}",
        "Gubb.Notifications", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static output => output.AddSource(
            "NotifyChangesAttributes.g.cs", SourceText.From(AttributeSource, Encoding.UTF8)));

        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
            ClassAttributeName,
            static (node, _) => node is TypeDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol)
            .Collect();

        var annotatedProperties = context.SyntaxProvider.ForAttributeWithMetadataName(
            PropertyAttributeName,
            static (node, _) => node is PropertyDeclarationSyntax or IndexerDeclarationSyntax,
            static (attributeContext, _) => (IPropertySymbol)attributeContext.TargetSymbol)
            .Collect();

        var dependentProperties = context.SyntaxProvider.ForAttributeWithMetadataName(
            DependsOnAttributeName,
            static (node, _) => node is PropertyDeclarationSyntax or IndexerDeclarationSyntax,
            static (attributeContext, _) => (IPropertySymbol)attributeContext.TargetSymbol)
            .Collect();

        context.RegisterSourceOutput(classes.Combine(annotatedProperties).Combine(dependentProperties), static (production, pair) =>
            Emit(production, pair.Left.Left, pair.Left.Right, pair.Right));
    }

    private static void Emit(SourceProductionContext context,
        ImmutableArray<INamedTypeSymbol> markedClasses,
        ImmutableArray<IPropertySymbol> annotatedProperties,
        ImmutableArray<IPropertySymbol> dependentProperties)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var type in markedClasses)
        {
            if (!seen.Add(type)) continue;
            GenerateClass(context, type, dependentProperties);
        }

        foreach (var property in annotatedProperties)
        {
            if (!HasClassAttribute(property.ContainingType))
                context.ReportDiagnostic(Diagnostic.Create(MissingClassAttribute,
                    AttributeLocation(property), property.Name));
        }
        foreach (var property in dependentProperties)
            if (!HasClassAttribute(property.ContainingType))
                context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, AttributeLocation(property), property.Name,
                    "the containing class must have [NotifyChanges]"));
    }

    private static void GenerateClass(SourceProductionContext context, INamedTypeSymbol type,
        ImmutableArray<IPropertySymbol> allDependentProperties)
    {
        var declarations = type.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax())
            .OfType<TypeDeclarationSyntax>()
            .ToArray();
        var declaration = declarations.FirstOrDefault(node => node.AttributeLists.Count > 0);
        var location = declaration?.Identifier.GetLocation() ?? type.Locations.FirstOrDefault();

        bool partial = declarations.Length > 0 && declarations.All(node =>
            node is ClassDeclarationSyntax && node.Modifiers.Any(SyntaxKind.PartialKeyword) &&
            !node.Modifiers.Any(SyntaxKind.FileKeyword));
        if (type.TypeKind != TypeKind.Class || type.ContainingType is not null || type.Arity != 0 ||
            !partial || type.IsStatic || type.BaseType?.SpecialType != SpecialType.System_Object)
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidClass, location));
            return;
        }

        if (type.GetMembers("PropertyChanged").Length != 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(ClassConflict, location, type.Name));
            return;
        }

        var notifiedProperties = new List<IPropertySymbol>();
        var computedProperties = new List<IPropertySymbol>();
        var dependentInClass = allDependentProperties.Where(property =>
            SymbolEqualityComparer.Default.Equals(property.ContainingType, type)).ToArray();
        bool hasInvalidProperty = false;
        foreach (var member in type.GetMembers().OfType<IPropertySymbol>())
        {
            int attributeCount = member.GetAttributes().Count(attribute =>
                attribute.AttributeClass?.ToDisplayString() == PropertyAttributeName);
            if (attributeCount == 0) continue;
            if (attributeCount > 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(DuplicateNotificationAttribute,
                    AttributeLocation(member), member.Name));
                hasInvalidProperty = true;
            }

            var syntax = member.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
                .OfType<PropertyDeclarationSyntax>().FirstOrDefault();
            if (syntax is null || !IsSupportedProperty(member, syntax))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidProperty,
                    syntax?.Identifier.GetLocation() ?? AttributeLocation(member)));
                hasInvalidProperty = true;
                continue;
            }
            notifiedProperties.Add(member);
        }

        foreach (var property in dependentInClass)
        {
            var syntax = property.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
                .OfType<PropertyDeclarationSyntax>().FirstOrDefault();
            if (syntax is null || !IsSupportedComputedProperty(property, syntax))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidDependency,
                    syntax?.Identifier.GetLocation() ?? AttributeLocation(property), property.Name,
                    "requires an instance read-only property with one implemented get accessor; indexers and explicit interface properties are unsupported"));
                hasInvalidProperty = true;
                continue;
            }
            computedProperties.Add(property);
        }

        var roots = new HashSet<IPropertySymbol>(notifiedProperties, SymbolEqualityComparer.Default);
        var computed = new HashSet<IPropertySymbol>(computedProperties, SymbolEqualityComparer.Default);
        var graph = new Dictionary<IPropertySymbol, List<IPropertySymbol>>(SymbolEqualityComparer.Default);
        foreach (var property in computedProperties)
        {
            var dependencies = new List<IPropertySymbol>();
            if (!TryDependencyNames(property, out var dependencyNames))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, AttributeLocation(property), property.Name,
                    "requires at least one non-null property name"));
                hasInvalidProperty = true;
                graph[property] = dependencies;
                continue;
            }
            foreach (var name in dependencyNames)
            {
                var matches = type.GetMembers(name).OfType<IPropertySymbol>().ToArray();
                if (matches.Length != 1)
                {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, AttributeLocation(property), property.Name,
                        $"'{name}' must resolve to exactly one property on the same class"));
                    hasInvalidProperty = true;
                    continue;
                }
                var dependency = matches[0];
                if (SymbolEqualityComparer.Default.Equals(property, dependency))
                {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, AttributeLocation(property), property.Name,
                        "a property cannot depend on itself"));
                    hasInvalidProperty = true;
                    continue;
                }
                if (dependency.IsStatic || dependency.IsIndexer || dependency.GetMethod is null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, AttributeLocation(property), property.Name,
                        $"'{name}' must be a readable instance property, not static or indexed"));
                    hasInvalidProperty = true;
                    continue;
                }
                if (!roots.Contains(dependency) && !computed.Contains(dependency))
                {
                    string reason = dependency.SetMethod is not null
                        ? $"mutable property '{name}' must be marked [Notify] to be a dependency root"
                        : $"computed property '{name}' must explicitly declare [DependsOn]";
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, AttributeLocation(property), property.Name, reason));
                    hasInvalidProperty = true;
                    continue;
                }
                if (!dependencies.Contains(dependency, SymbolEqualityComparer.Default)) dependencies.Add(dependency);
            }
            graph[property] = dependencies;
        }
        var orderedComputed = TopologicalOrder(computedProperties, graph, out var cycle);
        if (cycle is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DependencyCycle, AttributeLocation(cycle[0]),
                string.Join(" -> ", cycle.Select(property => property.Name))));
            hasInvalidProperty = true;
        }

        if (hasInvalidProperty) return;

        var source = new StringBuilder();
        source.AppendLine("#nullable enable");
        if (!type.ContainingNamespace.IsGlobalNamespace)
        {
            source.Append("namespace ").Append(type.ContainingNamespace.ToDisplayString()).AppendLine(";");
        }

        if (type.DeclaredAccessibility == Accessibility.Public) source.Append("public ");
        source.Append("partial class ").Append(Escape(type.Name))
            .AppendLine(" : global::System.ComponentModel.INotifyPropertyChanged")
            .AppendLine("{")
            .AppendLine("    public event global::System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;");
        foreach (var property in notifiedProperties)
            AppendProperty(source, property, ReachableDependants(property, orderedComputed, graph));
        source.AppendLine("}");
        context.AddSource(HintName(type), SourceText.From(source.ToString(), Encoding.UTF8));
    }

    private static bool IsSupportedProperty(IPropertySymbol property, PropertyDeclarationSyntax syntax)
    {
        if (syntax.AccessorList is null) return false;
        var accessors = syntax.AccessorList.Accessors;
        return property.Type.TypeKind != TypeKind.Pointer && property.Type.TypeKind != TypeKind.FunctionPointer &&
            !property.Type.IsRefLikeType && property.IsPartialDefinition &&
            property.PartialImplementationPart is null && property.PartialDefinitionPart is null &&
            !property.IsAbstract && !property.IsExtern && property.ContainingType.TypeKind == TypeKind.Class &&
            property.ContainingType.ContainingType is null &&
            !property.IsStatic && !property.IsIndexer && property.ExplicitInterfaceImplementations.Length == 0 &&
            !property.ReturnsByRef && !property.ReturnsByRefReadonly &&
            syntax.Modifiers.Any(SyntaxKind.PartialKeyword) && syntax.ExplicitInterfaceSpecifier is null &&
            syntax.ExpressionBody is null && accessors.Count == 2 &&
            accessors.Count(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration)) == 1 &&
            accessors.Count(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration)) == 1 &&
            accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null);
    }

    private static void AppendProperty(StringBuilder source, IPropertySymbol property, IReadOnlyList<IPropertySymbol> dependants)
    {
        var syntax = property.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
            .OfType<PropertyDeclarationSyntax>().First();
        var modifiers = string.Join(" ", syntax.Modifiers.Select(modifier => modifier.ValueText));
        var getAccessor = syntax.AccessorList!.Accessors.First(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
        var setAccessor = syntax.AccessorList.Accessors.First(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration));
        source.Append("    ").Append(modifiers).Append(' ')
            .Append(TypeName(property.Type)).Append(' ').Append(Escape(property.Name)).AppendLine()
            .AppendLine("    {")
            .Append("        ").Append(string.Join(" ", getAccessor.Modifiers.Select(modifier => modifier.ValueText)))
            .AppendLine(" get => field;")
            .Append("        ").Append(string.Join(" ", setAccessor.Modifiers.Select(modifier => modifier.ValueText)))
            .AppendLine(" set")
            .AppendLine("        {")
            .Append("            if (global::System.Collections.Generic.EqualityComparer<")
            .Append(TypeName(property.Type)).AppendLine(">.Default.Equals(field, value)) return;")
            .AppendLine("            field = value;")
            .Append("            PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(")
            .Append(SymbolDisplay.FormatLiteral(property.Name, true)).AppendLine("));");
        foreach (var dependant in dependants)
            source.Append("            PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(")
                .Append(SymbolDisplay.FormatLiteral(dependant.Name, true)).AppendLine("));");
        source
            .AppendLine("        }")
            .Append("    }");
        source.AppendLine();
    }

    private static bool HasClassAttribute(INamedTypeSymbol? type) => type?.GetAttributes().Any(attribute =>
        attribute.AttributeClass?.ToDisplayString() == ClassAttributeName) == true;

    private static Location? AttributeLocation(ISymbol symbol)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            var node = reference.GetSyntax();
            if (node is PropertyDeclarationSyntax property && property.AttributeLists.Count > 0)
                return property.AttributeLists[0].GetLocation();
            if (node is TypeDeclarationSyntax type && type.AttributeLists.Count > 0)
                return type.AttributeLists[0].GetLocation();
        }
        return symbol.Locations.FirstOrDefault();
    }

    private static string HintName(INamedTypeSymbol type)
    {
        string name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        byte[] hash;
        using (var sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(name));
        return "NotifyChanges_" + BitConverter.ToString(hash).Replace("-", string.Empty) + ".g.cs";
    }

    private static bool IsSupportedComputedProperty(IPropertySymbol property, PropertyDeclarationSyntax syntax)
    {
        var accessors = syntax.AccessorList?.Accessors;
        return !property.IsStatic && !property.IsIndexer && property.ExplicitInterfaceImplementations.Length == 0 &&
            !property.ReturnsByRef && !property.ReturnsByRefReadonly && property.Type.TypeKind != TypeKind.Pointer &&
            property.Type.TypeKind != TypeKind.FunctionPointer && !property.Type.IsRefLikeType &&
            syntax.Initializer is null &&
            (syntax.ExpressionBody is not null || (accessors is { Count: 1 } &&
             accessors.Value[0].IsKind(SyntaxKind.GetAccessorDeclaration) &&
             (accessors.Value[0].Body is not null || accessors.Value[0].ExpressionBody is not null))) && property.SetMethod is null &&
            property.GetMethod is { IsStatic: false };
    }

    private static bool TryDependencyNames(IPropertySymbol property, out List<string> names)
    {
        names = new List<string>();
        foreach (var attribute in property.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != DependsOnAttributeName) continue;
            if (attribute.ConstructorArguments.Length != 1 || attribute.ConstructorArguments[0].Kind != TypedConstantKind.Array ||
                attribute.ConstructorArguments[0].IsNull) return false;
            foreach (var value in attribute.ConstructorArguments[0].Values)
            {
                if (value.IsNull || value.Value is not string name || string.IsNullOrWhiteSpace(name)) return false;
                names.Add(name);
            }
        }
        return names.Count > 0;
    }

    private static List<IPropertySymbol> TopologicalOrder(List<IPropertySymbol> nodes,
        Dictionary<IPropertySymbol, List<IPropertySymbol>> graph, out List<IPropertySymbol>? cycle)
    {
        var states = new Dictionary<IPropertySymbol, int>(SymbolEqualityComparer.Default);
        var path = new List<IPropertySymbol>();
        var result = new List<IPropertySymbol>();
        List<IPropertySymbol>? foundCycle = null;
        bool Visit(IPropertySymbol node)
        {
            if (states.TryGetValue(node, out int state))
            {
                if (state == 1)
                {
                    int index = path.FindIndex(item => SymbolEqualityComparer.Default.Equals(item, node));
                    foundCycle = path.Skip(index).Append(node).ToList();
                    return false;
                }
                return true;
            }
            states[node] = 1;
            path.Add(node);
            foreach (var dependency in graph[node].Where(graph.ContainsKey).OrderBy(item => item.Name, StringComparer.Ordinal))
                if (!Visit(dependency)) return false;
            path.RemoveAt(path.Count - 1);
            states[node] = 2;
            result.Add(node);
            return true;
        }
        foreach (var node in nodes.OrderBy(item => item.Name, StringComparer.Ordinal))
            if (!Visit(node)) break;
        cycle = foundCycle;
        return result;
    }

    private static IReadOnlyList<IPropertySymbol> ReachableDependants(IPropertySymbol root,
        List<IPropertySymbol> ordered, Dictionary<IPropertySymbol, List<IPropertySymbol>> graph)
    {
        var reachable = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default) { root };
        foreach (var node in ordered)
            if (graph[node].Any(reachable.Contains)) reachable.Add(node);
        return ordered.Where(reachable.Contains).ToArray();
    }

    private static string TypeName(ITypeSymbol type)
    {
        var format = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        return type.ToDisplayString(format);
    }

    private static string Escape(string identifier) =>
        SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None ||
        SyntaxFacts.GetContextualKeywordKind(identifier) != SyntaxKind.None
        ? "@" + identifier
        : identifier;

    private const string AttributeSource = """
        namespace Gubb.Notifications
        {
            [global::System.AttributeUsage(global::System.AttributeTargets.Class, Inherited = false)]
            internal sealed class NotifyChangesAttribute : global::System.Attribute { }

            [global::System.AttributeUsage(global::System.AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
            internal sealed class NotifyAttribute : global::System.Attribute { }

            [global::System.AttributeUsage(global::System.AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
            internal sealed class DependsOnAttribute : global::System.Attribute
            {
                public DependsOnAttribute(params string[] propertyNames) { }
            }
        }
        """;
}
