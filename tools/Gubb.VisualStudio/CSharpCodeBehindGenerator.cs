using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Gubb.Designer.CanvasProtocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Gubb.VisualStudio;

internal sealed class CodeBehindGeneration
{
    public CodeBehindGeneration(string source, string message, IReadOnlyList<string> diagnostics)
    {
        Source = source;
        Message = message;
        Diagnostics = diagnostics;
    }

    public string Source { get; }
    public string Message { get; }
    public IReadOnlyList<string> Diagnostics { get; }
    public bool Success => Source.Length > 0;
}

internal static class CSharpCodeBehindGenerator
{
    private const string RegionStart = "// <gubb-designer-generated checksum=\"";
    private const string RegionEnd = "// </gubb-designer-generated>";

    public static CodeBehindGeneration RegenerateNamedControls(
        CSharpCompilation compilation,
        SyntaxTree sourceTree,
        CanvasCodeModel codeModel,
        string formTypeName)
    {
        return Generate(compilation, sourceTree, codeModel, formTypeName, new Dictionary<string, string>(StringComparer.Ordinal),
            createEventMap: false, new List<string>());
    }

    public static CodeBehindGeneration BindHandler(
        CSharpCompilation compilation,
        SyntaxTree sourceTree,
        CanvasCodeModel codeModel,
        string formTypeName,
        string handlerKey,
        string methodName,
        bool createMethod)
    {
        var newHandlers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [handlerKey] = methodName
        };
        var methodsToCreate = new List<string>();
        if (createMethod)
            methodsToCreate.Add(methodName);

        return Generate(compilation, sourceTree, codeModel, formTypeName, newHandlers, createEventMap: true, methodsToCreate);
    }

    public static bool TryResolveHandler(
        CSharpCompilation compilation,
        SyntaxTree sourceTree,
        string formTypeName,
        string handlerKey,
        out IMethodSymbol? handler,
        out string failure)
    {
        handler = null;
        failure = string.Empty;
        INamedTypeSymbol? formType = compilation.GetTypeByMetadataName(formTypeName);
        if (formType is null)
        {
            failure = "The selected form type is unavailable in the current project compilation.";
            return false;
        }

        MethodDeclarationSyntax? authoredMap = FindEventHandlerOverride(formType)?
            .DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
            .OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (authoredMap is null)
        {
            failure = "This form has no GetEventHandlers override to resolve.";
            return false;
        }

        string source = authoredMap.SyntaxTree.GetText().ToString();
        if (!TryReadGeneratedRegion(source, out string generatedRegion, out _, out _, out string markerFailure))
        {
            failure = markerFailure;
            return false;
        }

        Dictionary<string, string> generatedMappings = ReadGeneratedHandlers(generatedRegion, new[] { handlerKey });
        bool mappingFound = generatedMappings.TryGetValue(handlerKey, out string? methodName);
        if (!mappingFound)
        {
            mappingFound = TryReadHandwrittenMapping(compilation.GetSemanticModel(authoredMap.SyntaxTree), authoredMap, handlerKey, out string handwrittenMethod);
            methodName = mappingFound ? handwrittenMethod : null;
        }
        if (methodName is null)
        {
            failure = $"Handler key '{handlerKey}' has no statically resolvable method entry in GetEventHandlers.";
            return false;
        }

        IMethodSymbol[] candidates = FindMethodsInHierarchy(formType, methodName);
        IMethodSymbol[] compatible = GetCompatibleHandlers(compilation, candidates);
        if (compatible.Length != 1)
        {
            failure = compatible.Length == 0
                ? $"Handler '{methodName}' is missing or has an incompatible EventHandler signature."
                : $"Handler '{methodName}' is overloaded ambiguously for EventHandler.";
            return false;
        }

        handler = compatible[0];
        return true;
    }

    private static CodeBehindGeneration Generate(
        CSharpCompilation compilation,
        SyntaxTree sourceTree,
        CanvasCodeModel codeModel,
        string formTypeName,
        IReadOnlyDictionary<string, string> requestedHandlers,
        bool createEventMap,
        List<string> methodsToCreate)
    {
        string source = sourceTree.GetText().ToString();
        SyntaxNode root = sourceTree.GetRoot();
        SemanticModel semanticModel = compilation.GetSemanticModel(sourceTree);
        INamedTypeSymbol? formType = compilation.GetTypeByMetadataName(formTypeName);
        if (formType is null)
            return Failure("Visual Studio could not resolve the selected Gubb form type in the current project compilation.");

        ClassDeclarationSyntax? declaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(candidate => SymbolEqualityComparer.Default.Equals(semanticModel.GetDeclaredSymbol(candidate), formType));
        if (declaration is null)
            return Failure("The selected form type has no class declaration in the opened C# document.");

        if (declaration.Modifiers.Any(SyntaxKind.StaticKeyword))
            return Failure("A static class cannot contain Gubb form controls.");

        string lineEnding = source.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
        if (!TryReadGeneratedRegion(source, out string existingRegion, out int regionStart, out int regionLength, out string regionFailure))
            return Failure(regionFailure);
        if (regionStart >= 0 && (regionStart < declaration.OpenBraceToken.Span.End ||
            regionStart + regionLength > declaration.CloseBraceToken.SpanStart))
            return Failure("The Gubb Designer generated region is outside the selected form class. Move its markers into that class before regenerating code.");

        HashSet<string> generatedMembers = GetGeneratedPropertyNames(existingRegion);
        List<Accessor> accessors = CreateAccessors(compilation, formType, codeModel, generatedMembers, out List<string> diagnostics);
        Dictionary<string, string> handlers = ReadGeneratedHandlers(existingRegion, codeModel.HandlerKeys);
        foreach (KeyValuePair<string, string> requestedHandler in requestedHandlers)
        {
            if (!codeModel.HandlerKeys.Contains(requestedHandler.Key, StringComparer.Ordinal))
                return Failure($"Handler key '{requestedHandler.Key}' is not present in the current compiled form.");

            if (handlers.TryGetValue(requestedHandler.Key, out string? existingMethod) &&
                !string.Equals(existingMethod, requestedHandler.Value, StringComparison.Ordinal))
                return Failure($"Handler key '{requestedHandler.Key}' is already assigned to '{existingMethod}'. Choose that method or remove the existing binding first.");

            handlers[requestedHandler.Key] = requestedHandler.Value;
        }

        foreach (string key in codeModel.HandlerKeys)
        {
            if (handlers.ContainsKey(key))
                continue;

            string? inferredMethod = FindCompatibleHandlerByName(compilation, formType, key);
            if (inferredMethod is not null)
                handlers.Add(key, inferredMethod);
        }

        IMethodSymbol? eventHandlerOverride = FindEventHandlerOverride(formType);
        MethodDeclarationSyntax? handwrittenMap = eventHandlerOverride?.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax()).OfType<MethodDeclarationSyntax>().FirstOrDefault();
        bool hasHandwrittenMap = handwrittenMap is not null &&
            (handwrittenMap.SyntaxTree != sourceTree || !IsInsideRegion(handwrittenMap.SpanStart, regionStart, regionLength));
        if (createEventMap && hasHandwrittenMap)
            return Failure("This form already defines GetEventHandlers by hand. The Designer will not overwrite that method; navigate to a resolvable entry or edit the method in the C# editor.");

        if (createEventMap)
        {
            foreach (string key in codeModel.HandlerKeys)
            {
                if (!handlers.ContainsKey(key))
                    return Failure($"Handler key '{key}' has no generated method assignment. Bind it before regenerating the event map.");
            }
        }

        foreach (KeyValuePair<string, string> handler in handlers)
        {
            if (!codeModel.HandlerKeys.Contains(handler.Key, StringComparer.Ordinal))
                return Failure($"Generated event mapping contains stale key '{handler.Key}'. Refresh the canvas code model before editing events.");
        }

        var missingMethods = new List<string>();
        foreach (string methodName in methodsToCreate.Distinct(StringComparer.Ordinal))
        {
            if (!SyntaxFacts.IsValidIdentifier(methodName) || SyntaxFacts.GetKeywordKind(methodName) != SyntaxKind.None)
                return Failure($"'{methodName}' is not a valid C# method name.");

            IMethodSymbol[] existingMethods = FindMethodsInHierarchy(formType, methodName);
            if (existingMethods.Length > 0)
            {
                if (!IsCompatibleHandler(compilation, existingMethods, out string incompatibility))
                    return Failure($"Cannot create handler '{methodName}': {incompatibility}");
                continue;
            }

            missingMethods.Add(methodName);
        }

        var pendingStubNames = new HashSet<string>(missingMethods, StringComparer.Ordinal);
        if (!TryReadExistingHandlers(compilation, formType, handlers, pendingStubNames, out string methodFailure))
            return Failure(methodFailure);

        bool includeEventMap = createEventMap || existingRegion.IndexOf("GetEventHandlers", StringComparison.Ordinal) >= 0;
        if (includeEventMap && !hasHandwrittenMap)
        {
            foreach (string key in codeModel.HandlerKeys)
            {
                if (!handlers.ContainsKey(key))
                    return Failure($"Handler key '{key}' is not assigned to a method. Bind it before regenerating the generated event map.");
            }
        }

        string generatedBody = BuildGeneratedBody(accessors, handlers, includeEventMap && !hasHandwrittenMap, lineEnding);
        string updated = ReplaceOrInsertRegion(source, declaration, generatedBody, lineEnding, existingRegion, regionStart, regionLength);
        if (missingMethods.Count > 0)
            updated = InsertHandlerMethods(compilation, sourceTree, updated, formTypeName, missingMethods, lineEnding);

        if (!CandidateCompiles(compilation, sourceTree, updated, out string compileFailure))
            return Failure(compileFailure);

        if (string.Equals(source, updated, StringComparison.Ordinal))
            return new CodeBehindGeneration(source, "The C# form already matches the current Gubb form.", diagnostics);

        string summary = createEventMap
            ? "Named controls and the event map were updated in the form's C# file."
            : "Named control accessors were regenerated in the form's C# file.";
        return new CodeBehindGeneration(updated, summary, diagnostics);
    }

    private static List<Accessor> CreateAccessors(
        CSharpCompilation compilation,
        INamedTypeSymbol formType,
        CanvasCodeModel model,
        ISet<string> generatedMembers,
        out List<string> diagnostics)
    {
        diagnostics = new List<string>();
        var result = new List<Accessor>();
        foreach (CanvasCodeNode node in model.Nodes)
        {
            if (!node.IsAddressable)
            {
                if (node.Id.Length > 0)
                    diagnostics.Add($"Control '{node.Id}': {node.UnsupportedReason}");
                continue;
            }

            string memberName = EscapeIdentifier(node.Id);
            bool conflictsWithFormMember = formType.GetMembers(node.Id).Any(member => !generatedMembers.Contains(member.Name));
            bool conflictsWithBaseMember = HasBaseMember(formType, node.Id);
            bool conflictsWithContainingMember = HasContainingMember(formType, node.Id);
            bool conflictsWithTypeName = string.Equals(node.Id, formType.Name, StringComparison.Ordinal);
            if (conflictsWithFormMember || conflictsWithBaseMember || conflictsWithContainingMember || conflictsWithTypeName)
            {
                diagnostics.Add($"Control '{node.Id}' conflicts with a member or type name already in scope for '{formType.Name}'.");
                continue;
            }

            if (!SyntaxFacts.IsValidIdentifier(node.Id) && SyntaxFacts.GetKeywordKind(node.Id) == SyntaxKind.None)
            {
                diagnostics.Add($"Control '{node.Id}' is not a valid C# identifier.");
                continue;
            }

            INamedTypeSymbol? elementType = compilation.GetTypeByMetadataName(node.ElementType);
            if (elementType is null || !compilation.IsSymbolAccessibleWithin(elementType, formType))
            {
                diagnostics.Add($"Control '{node.Id}' has an element type that is missing or inaccessible in the current project: {node.ElementType}");
                continue;
            }

            result.Add(new Accessor(node.Id, memberName, elementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
        }

        return result;
    }

    private static bool HasContainingMember(INamedTypeSymbol formType, string name)
    {
        for (INamedTypeSymbol? containingType = formType.ContainingType; containingType is not null;
            containingType = containingType.ContainingType)
        {
            if (containingType.GetMembers(name).Length > 0 || string.Equals(containingType.Name, name, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool HasBaseMember(INamedTypeSymbol formType, string name)
    {
        for (INamedTypeSymbol? baseType = formType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.GetMembers(name).Length > 0)
                return true;
        }

        return false;
    }

    private static string? FindCompatibleHandlerByName(CSharpCompilation compilation, INamedTypeSymbol formType, string methodName)
    {
        if (!SyntaxFacts.IsValidIdentifier(methodName) || SyntaxFacts.GetKeywordKind(methodName) != SyntaxKind.None)
            return null;

        IMethodSymbol[] compatible = GetCompatibleHandlers(compilation, FindMethodsInHierarchy(formType, methodName));
        return compatible.Length == 1 ? compatible[0].Name : null;
    }

    private static IMethodSymbol[] FindMethodsInHierarchy(INamedTypeSymbol formType, string methodName)
    {
        var candidates = new List<IMethodSymbol>();
        for (INamedTypeSymbol? type = formType; type is not null; type = type.BaseType)
            candidates.AddRange(type.GetMembers(methodName).OfType<IMethodSymbol>());
        return candidates.ToArray();
    }

    private static IMethodSymbol? FindEventHandlerOverride(INamedTypeSymbol formType)
    {
        for (INamedTypeSymbol? type = formType; type is not null; type = type.BaseType)
        {
            IMethodSymbol? method = type.GetMembers("GetEventHandlers").OfType<IMethodSymbol>()
                .FirstOrDefault(candidate => candidate.MethodKind == MethodKind.Ordinary && candidate.IsOverride);
            if (method is not null)
                return method;
        }

        return null;
    }

    private static HashSet<string> GetGeneratedPropertyNames(string generatedRegion)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (generatedRegion.Length == 0)
            return names;

        SyntaxNode root = CSharpSyntaxTree.ParseText(generatedRegion).GetRoot();
        foreach (PropertyDeclarationSyntax property in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
            names.Add(property.Identifier.ValueText);
        return names;
    }

    private static bool TryReadGeneratedRegion(string source, out string body, out int start, out int length, out string failure)
    {
        body = string.Empty;
        start = -1;
        length = 0;
        failure = string.Empty;
        int startCount = Count(source, RegionStart);
        int endCount = Count(source, RegionEnd);
        if (startCount == 0 && endCount == 0)
            return true;
        if (startCount != 1 || endCount != 1)
        {
            failure = "The generated Gubb Designer region is duplicated or incomplete. Edit its markers manually before regenerating code.";
            return false;
        }

        int markerStart = source.IndexOf(RegionStart, StringComparison.Ordinal);
        int checksumEnd = source.IndexOf("\">", markerStart, StringComparison.Ordinal);
        int endMarker = source.IndexOf(RegionEnd, markerStart, StringComparison.Ordinal);
        if (checksumEnd < 0 || endMarker < 0 || checksumEnd > endMarker)
        {
            failure = "The generated Gubb Designer region markers are malformed.";
            return false;
        }

        int markerLineEnd = source.IndexOf('\n', checksumEnd);
        int endMarkerLineStart = source.LastIndexOf('\n', endMarker);
        if (markerLineEnd < 0 || markerLineEnd >= endMarker || endMarkerLineStart < markerLineEnd)
        {
            failure = "The generated Gubb Designer region has no body.";
            return false;
        }

        int markerLineStart = source.LastIndexOf('\n', markerStart) + 1;
        int endMarkerLineEnd = source.IndexOf('\n', endMarker);
        if (endMarkerLineEnd < 0) endMarkerLineEnd = source.Length;
        string markerLine = source.Substring(markerLineStart, markerLineEnd - markerLineStart);
        string endMarkerLine = source.Substring(endMarkerLineStart + 1, endMarkerLineEnd - endMarkerLineStart - 1);
        if (!string.Equals(markerLine.Trim(), source.Substring(markerStart, checksumEnd + 2 - markerStart).Trim(), StringComparison.Ordinal) ||
            !string.Equals(endMarkerLine.Trim(), RegionEnd, StringComparison.Ordinal))
        {
            failure = "The generated Gubb Designer region markers must each occupy their own line.";
            return false;
        }
        int bodyStart = markerLineEnd + 1;
        int bodyEnd = endMarkerLineStart + 1;
        body = source.Substring(bodyStart, bodyEnd - bodyStart);
        string declaredChecksum = source.Substring(markerStart + RegionStart.Length, checksumEnd - markerStart - RegionStart.Length);
        if (!string.Equals(declaredChecksum, Checksum(body), StringComparison.OrdinalIgnoreCase))
        {
            failure = "The generated Gubb Designer region was edited by hand. Revert or repair that region before regenerating code.";
            return false;
        }

        start = markerLineStart;
        int afterEndMarker = endMarkerLineEnd;
        if (afterEndMarker < source.Length && source[afterEndMarker] == '\r') afterEndMarker++;
        if (afterEndMarker < source.Length && source[afterEndMarker] == '\n') afterEndMarker++;
        length = afterEndMarker - start;
        return true;
    }

    private static string ReplaceOrInsertRegion(string source, ClassDeclarationSyntax declaration,
        string body, string lineEnding, string existingBody, int regionStart, int regionLength)
    {
        string formattedBody = IndentBody(body, lineEnding);
        string checksum = Checksum(formattedBody + lineEnding);
        string region = "    " + RegionStart + checksum + "\">" + lineEnding +
            formattedBody + lineEnding + "    " + RegionEnd + lineEnding;
        if (regionStart >= 0)
            return source.Substring(0, regionStart) + region + source.Substring(regionStart + regionLength);

        int closingBracePosition = declaration.CloseBraceToken.SpanStart;
        int lineStart = source.LastIndexOf('\n', closingBracePosition) + 1;
        string textBeforeBraceOnLine = source.Substring(lineStart, closingBracePosition - lineStart);
        int insertion = textBeforeBraceOnLine.Trim().Length == 0 ? lineStart : closingBracePosition;
        string before = source.Substring(0, insertion);
        string after = source.Substring(insertion);
        string prefix = before.EndsWith(lineEnding, StringComparison.Ordinal) ? string.Empty : lineEnding;
        return before + prefix + region + after;
    }

    private static string IndentBody(string body, string lineEnding)
    {
        string[] lines = body.Split(new[] { lineEnding }, StringSplitOptions.None);
        return string.Join(lineEnding, lines.Select(line => line.Length == 0 ? string.Empty : "    " + line));
    }

    private static string BuildGeneratedBody(IReadOnlyList<Accessor> accessors, IReadOnlyDictionary<string, string> handlers,
        bool includeMap, string lineEnding)
    {
        var lines = new List<string>();
        foreach (Accessor accessor in accessors)
        {
            lines.Add($"private {accessor.TypeName} {accessor.MemberName} => GetControl<{accessor.TypeName}>({SymbolDisplay.FormatLiteral(accessor.Id, true)});");
        }

        if (includeMap)
        {
            if (lines.Count > 0) lines.Add(string.Empty);
            lines.Add("protected override global::System.Collections.Generic.IReadOnlyDictionary<string, global::System.EventHandler> GetEventHandlers() =>");
            lines.Add("    new global::System.Collections.Generic.Dictionary<string, global::System.EventHandler>(global::System.StringComparer.Ordinal)");
            lines.Add("    {");
            foreach (KeyValuePair<string, string> handler in handlers.OrderBy(item => item.Key, StringComparer.Ordinal))
                lines.Add($"        [{SymbolDisplay.FormatLiteral(handler.Key, true)}] = {EscapeIdentifier(handler.Value)},");
            lines.Add("    };");
        }

        return string.Join(lineEnding + "    ", lines);
    }

    private static Dictionary<string, string> ReadGeneratedHandlers(string body, IEnumerable<string> usedKeys)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (body.Length == 0)
            return result;

        SyntaxNode root = CSharpSyntaxTree.ParseText(body).GetRoot();
        foreach (AssignmentExpressionSyntax assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is not ImplicitElementAccessSyntax elementAccess ||
                elementAccess.ArgumentList.Arguments.Count != 1 ||
                elementAccess.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax keyLiteral ||
                !keyLiteral.IsKind(SyntaxKind.StringLiteralExpression) ||
                assignment.Right is not IdentifierNameSyntax method)
                continue;

            string key = keyLiteral.Token.ValueText;
            if (usedKeys.Contains(key, StringComparer.Ordinal))
                result[key] = method.Identifier.ValueText;
        }

        return result;
    }

    private static bool TryReadExistingHandlers(CSharpCompilation compilation, INamedTypeSymbol formType,
        IReadOnlyDictionary<string, string> handlers, ISet<string> pendingStubNames, out string failure)
    {
        failure = string.Empty;
        foreach (string methodName in handlers.Values.Distinct(StringComparer.Ordinal))
        {
            IMethodSymbol[] candidates = FindMethodsInHierarchy(formType, methodName);
            if (candidates.Length == 0)
            {
                if (pendingStubNames.Contains(methodName))
                    continue;

                failure = $"Generated event mapping refers to missing method '{methodName}'. Restore the method or rebind the event.";
                return false;
            }

            if (!IsCompatibleHandler(compilation, candidates, out string reason))
            {
                failure = $"Generated event mapping refers to incompatible method '{methodName}': {reason}";
                return false;
            }
        }

        return true;
    }

    private static bool IsCompatibleHandler(CSharpCompilation compilation, IEnumerable<IMethodSymbol> candidates, out string reason)
    {
        INamedTypeSymbol? objectType = compilation.GetSpecialType(SpecialType.System_Object);
        INamedTypeSymbol? eventArgsType = compilation.GetTypeByMetadataName("System.EventArgs");
        IMethodSymbol[] compatible = GetCompatibleHandlers(compilation, candidates);

        if (compatible.Length == 1)
        {
            reason = string.Empty;
            return true;
        }

        reason = compatible.Length > 1
            ? "more than one overload can accept the EventHandler arguments."
            : "a method with that name exists but does not accept (object, EventArgs) and return void.";
        return false;
    }

    private static IMethodSymbol[] GetCompatibleHandlers(CSharpCompilation compilation, IEnumerable<IMethodSymbol> candidates)
    {
        INamedTypeSymbol objectType = compilation.GetSpecialType(SpecialType.System_Object);
        INamedTypeSymbol? eventArgsType = compilation.GetTypeByMetadataName("System.EventArgs");
        return candidates.Where(method =>
        {
            if (method.ReturnType.SpecialType != SpecialType.System_Void || method.Parameters.Length != 2 || eventArgsType is null)
                return false;
            return compilation.ClassifyConversion(objectType, method.Parameters[0].Type).IsImplicit &&
                compilation.ClassifyConversion(eventArgsType, method.Parameters[1].Type).IsImplicit;
        }).ToArray();
    }

    private static bool TryReadHandwrittenMapping(SemanticModel semanticModel, MethodDeclarationSyntax method,
        string handlerKey, out string methodName)
    {
        methodName = string.Empty;
        ExpressionSyntax? returnedExpression = GetReturnedDictionaryExpression(method);
        if (returnedExpression is null)
            return false;

        var matches = new List<string>();
        foreach (AssignmentExpressionSyntax assignment in returnedExpression.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is not ImplicitElementAccessSyntax elementAccess ||
                elementAccess.ArgumentList.Arguments.Count != 1 ||
                elementAccess.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax keyLiteral ||
                !keyLiteral.IsKind(SyntaxKind.StringLiteralExpression) ||
                !string.Equals(keyLiteral.Token.ValueText, handlerKey, StringComparison.Ordinal))
                continue;

            if (TryGetMethodName(semanticModel, assignment.Right, out string candidate))
                matches.Add(candidate);
        }

        foreach (InitializerExpressionSyntax initializer in returnedExpression.DescendantNodesAndSelf().OfType<InitializerExpressionSyntax>())
        {
            foreach (InitializerExpressionSyntax entry in initializer.Expressions.OfType<InitializerExpressionSyntax>())
            {
                if (!entry.IsKind(SyntaxKind.ComplexElementInitializerExpression) || entry.Expressions.Count != 2 ||
                    entry.Expressions[0] is not LiteralExpressionSyntax keyLiteral ||
                    !keyLiteral.IsKind(SyntaxKind.StringLiteralExpression) ||
                    !string.Equals(keyLiteral.Token.ValueText, handlerKey, StringComparison.Ordinal))
                    continue;

                if (TryGetMethodName(semanticModel, entry.Expressions[1], out string candidate))
                    matches.Add(candidate);
            }
        }

        if (matches.Count != 1)
            return false;

        methodName = matches[0];
        return true;
    }

    private static ExpressionSyntax? GetReturnedDictionaryExpression(MethodDeclarationSyntax method)
    {
        if (method.ExpressionBody?.Expression is ExpressionSyntax expression)
            return expression;

        if (method.Body is null)
            return null;

        ReturnStatementSyntax[] returns = method.Body.Statements.OfType<ReturnStatementSyntax>()
            .Where(statement => statement.Expression is not null).ToArray();
        return returns.Length == 1 ? returns[0].Expression : null;
    }

    private static bool TryGetMethodName(SemanticModel semanticModel, ExpressionSyntax expression, out string methodName)
    {
        methodName = string.Empty;
        SymbolInfo symbolInfo = semanticModel.GetSymbolInfo(expression);
        if (symbolInfo.Symbol is not IMethodSymbol method)
            return false;

        methodName = method.Name;
        return true;
    }

    private static string InsertHandlerMethods(CSharpCompilation compilation, SyntaxTree originalTree,
        string source, string formTypeName, IEnumerable<string> methods, string lineEnding)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, (CSharpParseOptions)originalTree.Options,
            originalTree.FilePath, originalTree.Encoding);
        CSharpCompilation candidateCompilation = compilation.ReplaceSyntaxTree(originalTree, tree);
        INamedTypeSymbol? formType = candidateCompilation.GetTypeByMetadataName(formTypeName);
        if (formType is null)
            return source;

        SemanticModel semanticModel = candidateCompilation.GetSemanticModel(tree);
        SyntaxNode root = tree.GetRoot();
        ClassDeclarationSyntax? declaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(candidate => SymbolEqualityComparer.Default.Equals(semanticModel.GetDeclaredSymbol(candidate), formType));
        if (declaration is null)
            return source;

        var lines = new List<string>();
        foreach (string method in methods.Distinct(StringComparer.Ordinal))
        {
            if (lines.Count > 0)
                lines.Add(string.Empty);
            lines.Add($"private void {EscapeIdentifier(method)}(object? sender, global::System.EventArgs e)");
            lines.Add("{");
            lines.Add("}");
        }
        int closeBrace = declaration.CloseBraceToken.SpanStart;
        int lineStart = source.LastIndexOf('\n', closeBrace) + 1;
        bool closingBraceIsIndentedAlone = source.Substring(lineStart, closeBrace - lineStart).Trim().Length == 0;
        string formattedMethods = string.Join(lineEnding, lines.Select(line => line.Length == 0 ? string.Empty : "    " + line));
        if (closingBraceIsIndentedAlone)
            return source.Insert(lineStart, formattedMethods + lineEnding);

        string insertion = lineEnding + formattedMethods + lineEnding + "    ";
        return source.Insert(closeBrace, insertion);
    }

    private static bool CandidateCompiles(CSharpCompilation compilation, SyntaxTree sourceTree, string candidate, out string failure)
    {
        failure = string.Empty;
        SyntaxTree candidateTree = CSharpSyntaxTree.ParseText(candidate, (CSharpParseOptions)sourceTree.Options,
            sourceTree.FilePath, sourceTree.Encoding);
        Diagnostic[] before = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error &&
            diagnostic.Location.SourceTree == sourceTree).ToArray();
        CSharpCompilation candidateCompilation = compilation.ReplaceSyntaxTree(sourceTree, candidateTree);
        Diagnostic[] after = candidateCompilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error &&
            diagnostic.Location.SourceTree == candidateTree).ToArray();
        var beforeCounts = before.GroupBy(DiagnosticKey).ToDictionary(group => group.Key, group => group.Count());
        foreach (IGrouping<string, Diagnostic> group in after.GroupBy(DiagnosticKey))
        {
            int previousCount = beforeCounts.TryGetValue(group.Key, out int count) ? count : 0;
            int addedCount = group.Count() - previousCount;
            if (addedCount > 0)
            {
                failure = $"The generated C# did not compile: {group.First().GetMessage()}";
                return false;
            }
        }

        return true;
    }

    private static string DiagnosticKey(Diagnostic diagnostic) => diagnostic.Id + "|" + diagnostic.GetMessage();

    private static bool IsInsideRegion(int position, int regionStart, int regionLength) =>
        regionStart >= 0 && position >= regionStart && position < regionStart + regionLength;

    private static string EscapeIdentifier(string value) =>
        SyntaxFacts.GetKeywordKind(value) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(value) != SyntaxKind.None
            ? "@" + value
            : value;

    private static int Count(string value, string token)
    {
        int count = 0;
        int position = 0;
        while ((position = value.IndexOf(token, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += token.Length;
        }

        return count;
    }

    private static string Checksum(string value)
    {
        using SHA256 hash = SHA256.Create();
        byte[] bytes = hash.ComputeHash(Encoding.UTF8.GetBytes(value));
        return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static CodeBehindGeneration Failure(string message) => new(string.Empty, message, Array.Empty<string>());

    private sealed class Accessor
    {
        public Accessor(string id, string memberName, string typeName)
        {
            Id = id;
            MemberName = memberName;
            TypeName = typeName;
        }

        public string Id { get; }
        public string MemberName { get; }
        public string TypeName { get; }
    }
}
