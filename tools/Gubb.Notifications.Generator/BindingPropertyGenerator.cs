using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Gubb.Notifications.Generator;

[Generator(LanguageNames.CSharp)]
public sealed class BindingPropertyGenerator : IIncrementalGenerator
{
    private const string AttributeName = "Gubb.Compilation.GubbBindableAttribute";

    private static readonly DiagnosticDescriptor InvalidType = new(
        "GUBB1001", "Unsupported two-way binding type",
        "[GubbBindable(TwoWay = true)] requires a top-level, non-generic partial class derived from UiElement",
        "Gubb.Binding", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidProperty = new(
        "GUBB1002", "Unsupported two-way binding property",
        "[GubbBindable(TwoWay = true)] requires a public, non-static, non-indexed property with public get and set accessors",
        "Gubb.Binding", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor MissingEvent = new(
        "GUBB1003", "Missing property change event",
        "[GubbBindable(TwoWay = true)] requires an accessible instance {0} event named '{1}' of type Action, EventHandler or EventHandler<T>",
        "Gubb.Binding", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor MemberConflict = new(
        "GUBB1004", "Binding descriptor member conflict",
        "[GubbBindable(TwoWay = true)] cannot generate '{0}Property' because the control already declares that member",
        "Gubb.Binding", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor ExplicitDescriptorConflict = new(
        "GUBB1005", "Conflicting binding descriptor options",
        "[GubbBindable(TwoWay = true)] cannot be combined with the explicit descriptor constructor",
        "Gubb.Binding", DiagnosticSeverity.Error, true);

    private static readonly SymbolDisplayFormat GeneratedTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var properties = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax or
                Microsoft.CodeAnalysis.CSharp.Syntax.IndexerDeclarationSyntax,
            static (attributeContext, _) => (IPropertySymbol)attributeContext.TargetSymbol)
            .Collect();

        context.RegisterSourceOutput(properties.Combine(context.CompilationProvider),
            static (production, pair) => Emit(production, pair.Left, pair.Right));
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<IPropertySymbol> candidates,
        Compilation compilation)
    {
        foreach (IPropertySymbol property in candidates)
        {
            AttributeData? attribute = property.GetAttributes().FirstOrDefault(candidate =>
                candidate.AttributeClass?.ToDisplayString() == AttributeName);
            if (attribute is null || !IsTwoWay(attribute)) continue;

            Location location = property.Locations.FirstOrDefault() ?? Location.None;
            if (attribute.ConstructorArguments.Length != 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(ExplicitDescriptorConflict, location));
                continue;
            }

            INamedTypeSymbol type = property.ContainingType;
            if (!IsSupportedType(type))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidType, location));
                continue;
            }

            if (!IsSupportedProperty(property))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidProperty, location));
                continue;
            }

            string descriptorName = property.Name + "Property";
            if (HasMemberInHierarchy(type, descriptorName))
            {
                context.ReportDiagnostic(Diagnostic.Create(MemberConflict, location, property.Name));
                continue;
            }

            string eventName = property.Name + "Changed";
            IEventSymbol? changeEvent = FindEvent(type, eventName);
            string? eventKind = changeEvent is null ? null : SupportedEventKind(changeEvent, type, compilation);
            if (changeEvent is null || eventKind is null)
            {
                context.ReportDiagnostic(Diagnostic.Create(MissingEvent, location, property.Name, eventName));
                continue;
            }

            context.AddSource(HintName(type, property), SourceText.From(GenerateType(type, property, changeEvent, eventKind), Encoding.UTF8));
        }
    }

    private static bool IsTwoWay(AttributeData attribute) =>
        attribute.NamedArguments.Any(argument => argument.Key == "TwoWay" && argument.Value.Value is true);

    private static bool IsSupportedType(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.ContainingType is not null || type.Arity != 0 ||
            type.DeclaringSyntaxReferences.Length == 0)
            return false;

        foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax declaration ||
                !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
                return false;
        }

        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == "Gubb.Ui.UiElement") return true;
        return false;
    }

    private static bool IsSupportedProperty(IPropertySymbol property) =>
        property.DeclaredAccessibility == Accessibility.Public && !property.IsStatic && !property.IsIndexer &&
        property.ExplicitInterfaceImplementations.Length == 0 && !property.ReturnsByRef && !property.ReturnsByRefReadonly &&
        property.Type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer) && !property.Type.IsRefLikeType &&
        property.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
        property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false };

    private static bool HasMemberInHierarchy(INamedTypeSymbol type, string name)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
            if (current.GetMembers(name).Length != 0) return true;
        return false;
    }

    private static IEventSymbol? FindEvent(INamedTypeSymbol type, string name)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            ImmutableArray<ISymbol> members = current.GetMembers(name);
            if (members.Length == 0) continue;
            return members.OfType<IEventSymbol>().FirstOrDefault();
        }
        return null;
    }

    private static string? SupportedEventKind(IEventSymbol changeEvent, INamedTypeSymbol declaringType,
        Compilation compilation)
    {
        if (changeEvent.IsStatic ||
            !compilation.IsSymbolAccessibleWithin(changeEvent, declaringType, throughType: declaringType)) return null;
        INamedTypeSymbol? eventType = changeEvent.Type as INamedTypeSymbol;
        if (eventType is null) return null;
        string name = eventType.OriginalDefinition.ToDisplayString();
        if (name == "System.Action" && eventType.Arity == 0) return "Action";
        if (name == "System.EventHandler" && eventType.Arity == 0) return "EventHandler";
        if (name == "System.EventHandler<TEventArgs>" && eventType.Arity == 1) return "EventHandlerOfT";
        return null;
    }

    private static string GenerateType(INamedTypeSymbol type, IPropertySymbol property,
        IEventSymbol changeEvent, string eventKind)
    {
        string targetType = type.ToDisplayString(GeneratedTypeFormat);
        string valueType = property.Type.ToDisplayString(GeneratedTypeFormat);
        string eventType = changeEvent.Type.ToDisplayString(GeneratedTypeFormat);
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated />");
        source.AppendLine("#nullable enable");
        if (!type.ContainingNamespace.IsGlobalNamespace)
            source.Append("namespace ").Append(type.ContainingNamespace.ToDisplayString()).AppendLine(";");
        source.Append("partial class ").Append(Escape(type.Name)).AppendLine();
        source.AppendLine("{");
        source.Append("    /// <summary>Binds <c>").Append(property.Name)
            .Append("</c> in both directions using the <c>").Append(changeEvent.Name).AppendLine("</c> event.</summary>");
        source.Append("    public static global::Gubb.Controls.UiBindingProperty<").Append(targetType).Append(", ")
            .Append(valueType).Append("> ").Append(Escape(property.Name + "Property")).AppendLine(" { get; } = new(");
        string escapedProperty = Escape(property.Name);
        source.Append("        nameof(").Append(escapedProperty).AppendLine("),");
        source.Append("        static target => target.").Append(escapedProperty).AppendLine(",");
        source.Append("        static (target, value) => target.").Append(escapedProperty).AppendLine(" = value,");
        source.AppendLine("        static (target, changed) =>");
        source.AppendLine("        {");
        if (eventKind == "Action") source.Append("            global::System.Action handler = changed;").AppendLine();
        else source.Append("            ").Append(eventType).Append(" handler = (_, _) => changed();").AppendLine();
        string escapedEvent = Escape(changeEvent.Name);
        source.Append("            target.").Append(escapedEvent).AppendLine(" += handler;");
        source.Append("            return () => target.").Append(escapedEvent).AppendLine(" -= handler;");
        source.AppendLine("        });");
        source.AppendLine("}");
        return source.ToString();
    }

    private static string HintName(INamedTypeSymbol type, IPropertySymbol property) =>
        type.ToDisplayString(GeneratedTypeFormat).Replace("global::", "") +
        "." + property.Name + ".BindingProperty.g.cs";

    private static string Escape(string identifier) =>
        SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None ||
        SyntaxFacts.GetContextualKeywordKind(identifier) != SyntaxKind.None ? "@" + identifier : identifier;
}
