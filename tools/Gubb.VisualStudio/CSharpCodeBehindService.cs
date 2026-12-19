using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using EnvDTE;
using Gubb.Designer.CanvasProtocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.Design.Serialization;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;
using RoslynProject = Microsoft.CodeAnalysis.Project;
using RoslynDocument = Microsoft.CodeAnalysis.Document;
using DteProject = EnvDTE.Project;
using SystemProcess = System.Diagnostics.Process;

namespace Gubb.VisualStudio;

internal sealed class CSharpCodeBehindService
{
    private readonly GubbDesignerPackage _package;
    private readonly IVsEditorAdaptersFactoryService _adapters;
    private readonly ITextUndoHistoryRegistry _undoHistories;

    public CSharpCodeBehindService(GubbDesignerPackage package, IVsEditorAdaptersFactoryService adapters,
        ITextUndoHistoryRegistry undoHistories)
    {
        _package = package;
        _adapters = adapters;
        _undoHistories = undoHistories;
    }

    public Task ExecuteAsync(IVsHierarchy hierarchy, uint itemId, string htmlFormPath, string action,
        CanvasCodeModel? model, string? handlerKey, string? methodName,
        ITextBuffer htmlBuffer, ITextSnapshot htmlSnapshot, CanvasSourceReplacement? htmlReplacement,
        Func<bool> stillCurrent, Action<bool, string> completed)
    {
        return _package.JoinableTaskFactory.RunAsync(async () =>
        {
            bool success = false;
            string message;
            try
            {
                message = await ExecuteCoreAsync(hierarchy, itemId, htmlFormPath, action, model,
                    handlerKey, methodName, htmlBuffer, htmlSnapshot, htmlReplacement, stillCurrent,
                    value => success = value);
            }
            catch (Exception ex)
            {
                message = ex.Message;
            }

            await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
            completed(success, message);
        }).Task;
    }

    private async Task<string> ExecuteCoreAsync(IVsHierarchy hierarchy, uint itemId, string htmlFormPath,
        string action, CanvasCodeModel? model, string? handlerKey,
        string? methodName, ITextBuffer htmlBuffer, ITextSnapshot htmlSnapshot,
        CanvasSourceReplacement? htmlReplacement, Func<bool> stillCurrent, Action<bool> setSuccess)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!stillCurrent() || !ReferenceEquals(htmlBuffer.CurrentSnapshot, htmlSnapshot))
            return "The selected form changed while the C# edit was being prepared. Retry the operation.";

        ProjectContext context = ResolveProject(hierarchy, itemId, htmlFormPath);
        string metadata = await ReadFormMetadataAsync(context, htmlFormPath);
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!stillCurrent() || !ReferenceEquals(htmlBuffer.CurrentSnapshot, htmlSnapshot))
            return "The selected form changed while the C# edit was being prepared. Retry the operation.";

        Compilation compilation = await context.Project.GetCompilationAsync() ??
            throw new InvalidOperationException("Visual Studio did not provide the selected project compilation.");
        if (compilation is not CSharpCompilation csharp)
            throw new InvalidOperationException("Visual Studio did not provide a C# compilation for the selected project.");

        FormSource form = FindForm(csharp, context.Project, metadata);
        if (action == "go-to-handler")
        {
            if (string.IsNullOrWhiteSpace(handlerKey))
                return "Choose an event handler before navigating to its method.";
            string selectedHandlerKey = handlerKey ?? throw new InvalidOperationException("Choose an event handler before navigating to its method.");
            if (!CSharpCodeBehindGenerator.TryResolveHandler(csharp, form.Tree, form.MetadataName,
                    selectedHandlerKey, out IMethodSymbol? handler, out string failure) || handler is null)
                return failure;

            await NavigateToHandlerAsync(context.Project, hierarchy, itemId, htmlBuffer, handler, stillCurrent);
            setSuccess(true);
            return string.Empty;
        }

        CodeBehindGeneration generated;
        if (action == "regenerate-controls")
        {
            if (model is null)
                return "The canvas worker did not return a current code model.";
            generated = CSharpCodeBehindGenerator.RegenerateNamedControls(csharp, form.Tree, model, form.MetadataName);
        }
        else if (action is "create-handler" or "bind-handler")
        {
            if (model is null)
                return "The canvas worker did not return a current code model.";
            if (string.IsNullOrWhiteSpace(handlerKey) || string.IsNullOrWhiteSpace(methodName))
                return "Choose an event handler and method name first.";
            string selectedHandlerKey = handlerKey ?? throw new InvalidOperationException("Choose an event handler first.");
            string selectedMethodName = methodName ?? throw new InvalidOperationException("Choose a method name first.");
            generated = CSharpCodeBehindGenerator.BindHandler(csharp, form.Tree, model, form.MetadataName,
                selectedHandlerKey, selectedMethodName, action == "create-handler");
        }
        else
        {
            return $"Unknown C# operation '{action}'.";
        }

        if (!generated.Success)
            return generated.Message;
        if (generated.Source == form.Text && htmlReplacement is null)
        {
            setSuccess(true);
            return generated.Message;
        }

        using var docDataService = new DesignerDocDataService(_package, hierarchy, itemId, _adapters.GetBufferAdapter(htmlBuffer));
        DocData sourceDocData = docDataService.GetFileDocData(form.Path, FileAccess.ReadWrite, createTemplate: null) ??
            throw new InvalidOperationException("Visual Studio could not open the C# source document data.");
        if (sourceDocData.Data is not IVsTextLines sourceLines)
            throw new InvalidOperationException("Visual Studio did not provide the native C# text document data.");
        ITextBuffer sourceBuffer = _adapters.GetDocumentBuffer(sourceLines) ??
            throw new InvalidOperationException("Visual Studio could not adapt the native C# document buffer.");
        ITextSnapshot sourceSnapshot = sourceBuffer.CurrentSnapshot;
        if (!string.Equals(sourceSnapshot.GetText(), form.Text, StringComparison.Ordinal))
            return "The open C# document differs from Visual Studio's current project source. Save or reload the C# document, then retry.";

        if (!stillCurrent() || !ReferenceEquals(htmlBuffer.CurrentSnapshot, htmlSnapshot))
            return "The selected form changed while the C# document was opening. Retry the operation.";
        if (sourceBuffer.CurrentSnapshot.Version != sourceSnapshot.Version)
            return "The C# document changed while the operation was being prepared. Retry the operation.";

        ApplyEdits(sourceBuffer, sourceSnapshot, generated.Source, htmlBuffer, htmlSnapshot,
            htmlReplacement, stillCurrent);
        setSuccess(true);
        if (action is "create-handler" or "bind-handler")
        {
            try
            {
                SyntaxTree generatedTree = CSharpSyntaxTree.ParseText(sourceBuffer.CurrentSnapshot.GetText(),
                    (CSharpParseOptions)form.Tree.Options, form.Tree.FilePath, form.Tree.Encoding);
                CSharpCompilation generatedCompilation = csharp.ReplaceSyntaxTree(form.Tree, generatedTree);
                if (!CSharpCodeBehindGenerator.TryResolveHandler(generatedCompilation, generatedTree, form.MetadataName,
                        handlerKey!, out IMethodSymbol? generatedHandler, out string navigationFailure) || generatedHandler is null)
                    return "C# changes were applied. " + navigationFailure;
                await NavigateToHandlerAsync(context.Project, hierarchy, itemId, htmlBuffer, generatedHandler, stillCurrent: null);
            }
            catch (Exception ex)
            {
                return "C# changes were applied, but Visual Studio could not navigate to the handler: " + ex.Message;
            }
        }
        else
        {
            try { OpenCSharpDocument(form.Path).Frame.Show(); }
            catch (Exception ex) { return "C# changes were applied, but Visual Studio could not open the C# editor: " + ex.Message; }
        }
        return FormatGenerationMessage(generated);
    }

    private ProjectContext ResolveProject(IVsHierarchy hierarchy, uint itemId, string htmlFormPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VisualStudioWorkspace workspace = _package.ComponentModel?.GetService<VisualStudioWorkspace>() ??
            throw new InvalidOperationException("Visual Studio did not provide its Roslyn project workspace.");
        List<RoslynProject> projects = workspace.CurrentSolution.Projects
            .Where(project => project.Language == LanguageNames.CSharp && SameComObject(workspace.GetHierarchy(project.Id), hierarchy))
            .Where(project => !string.IsNullOrWhiteSpace(project.FilePath))
            .ToList();
        if (projects.Count == 0)
            throw new InvalidOperationException("The selected project has no loaded C# project in Visual Studio's current workspace.");
        if (projects.Count > 1)
            throw new InvalidOperationException("Visual Studio has multiple active C# project contexts for this project. The Designer cannot choose a target framework safely.");

        RoslynProject project = projects[0];
        string projectPath = Path.GetFullPath(project.FilePath!);
        string? configuration = null;
        string? platform = null;
        try
        {
            IVsSolution solution = (IVsSolution?)Package.GetGlobalService(typeof(SVsSolution)) ??
                throw new InvalidOperationException("Visual Studio did not provide its solution service.");
            if (solution.GetUniqueNameOfProject(hierarchy, out string uniqueName) >= 0)
            {
                DTE? dte = (DTE?)Package.GetGlobalService(typeof(DTE));
                DteProject? dteProject = FindDteProject(dte?.Solution?.Projects, uniqueName);
                if (dteProject?.ConfigurationManager?.ActiveConfiguration is Configuration active)
                {
                    configuration = active.ConfigurationName;
                    platform = active.PlatformName;
                }
            }
        }
        catch (COMException)
        {
            throw new InvalidOperationException("Visual Studio could not identify the active project configuration.");
        }

        if (configuration is null || platform is null)
            throw new InvalidOperationException("Visual Studio did not provide an active configuration for the selected project.");

        if (hierarchy is not IVsProject selectedProject || selectedProject.GetMkDocument(itemId, out string itemPath) < 0 ||
            !SamePath(itemPath, htmlFormPath))
            throw new InvalidOperationException("The selected project item no longer refers to the open Gubb form.");

        if (!File.Exists(projectPath))
            throw new InvalidOperationException("The selected C# project file is not available on disk.");
        return new ProjectContext(project, projectPath, configuration, platform);
    }

    private static async Task<string> ReadFormMetadataAsync(ProjectContext context, string selectedHtmlPath)
    {
        var start = new ProcessStartInfo("dotnet", QuoteArgument("msbuild") + " " + QuoteArgument(context.ProjectPath) +
            " -getProperty:TargetFramework,TargetFrameworks -getItem:GubbForm,GubbStarterForm -nologo" +
            " -property:Configuration=" + QuoteProperty(context.Configuration) +
            " -property:Platform=" + QuoteProperty(context.Platform))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(context.ProjectPath)!
        };
        using SystemProcess process = SystemProcess.Start(start) ?? throw new InvalidOperationException("MSBuild did not start.");
        Task<string> outputRead = process.StandardOutput.ReadToEndAsync();
        Task<string> errorRead = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(outputRead, errorRead, Task.Run(() => process.WaitForExit())).ConfigureAwait(false);
        string output = await outputRead.ConfigureAwait(false);
        string error = await errorRead.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("MSBuild could not evaluate the selected project's Gubb form items: " + error.Trim());

        FormItemsResult? result;
        using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(output)))
            result = (FormItemsResult?)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(FormItemsResult),
                new System.Runtime.Serialization.Json.DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream);
        if (result?.Items is null)
            throw new InvalidOperationException("MSBuild returned no evaluated Gubb form items.");

        string targetFramework = string.Empty;
        string targetFrameworks = string.Empty;
        if (result.Properties is not null)
        {
            if (result.Properties.TryGetValue("TargetFramework", out string? activeFramework))
                targetFramework = activeFramework ?? string.Empty;
            if (result.Properties.TryGetValue("TargetFrameworks", out string? declaredFrameworks))
                targetFrameworks = declaredFrameworks ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(targetFramework) && !string.IsNullOrWhiteSpace(targetFrameworks))
            throw new InvalidOperationException("MSBuild did not resolve one target framework for the active project configuration.");

        var matches = new List<string>();
        foreach (string itemType in new[] { "GubbForm", "GubbStarterForm" })
        {
            if (!result.Items.TryGetValue(itemType, out List<FormItem>? forms))
                continue;
            foreach (FormItem item in forms)
            {
                if (string.IsNullOrWhiteSpace(item.Identity))
                    continue;
                string candidate = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(context.ProjectPath)!, item.Identity));
                if (!SamePath(candidate, selectedHtmlPath))
                    continue;
                string resourceName = item.ResourceName;
                if (string.IsNullOrWhiteSpace(resourceName))
                {
                    if (!string.Equals(itemType, "GubbForm", StringComparison.Ordinal))
                        continue;
                    string relative = GetRelativePath(Path.GetDirectoryName(context.ProjectPath)!, candidate);
                    resourceName = Path.ChangeExtension(relative, ".gubb").Replace('\\', '/');
                }
                matches.Add(resourceName);
            }
        }
        if (matches.Count != 1)
            throw new InvalidOperationException(matches.Count == 0
                ? "The selected HTML file is not an evaluated GubbForm or GubbStarterForm item in the active project configuration."
                : "The selected HTML file has more than one evaluated Gubb resource identity in the active project configuration.");
        return matches[0];
    }

    private static FormSource FindForm(CSharpCompilation compilation, RoslynProject project, string resourceName)
    {
        INamedTypeSymbol? uiForm = compilation.GetTypeByMetadataName("Gubb.Hosting.UiForm");
        if (uiForm is null)
            throw new InvalidOperationException("The selected project compilation does not reference Gubb.Hosting.UiForm.");
        var matches = new List<FormSource>();
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel semantic = compilation.GetSemanticModel(tree);
            foreach (ClassDeclarationSyntax declaration in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (semantic.GetDeclaredSymbol(declaration) is not INamedTypeSymbol type || !DerivesFrom(type, uiForm))
                    continue;
                if (!HasResourceConstructor(type, semantic, declaration, uiForm, resourceName))
                    continue;
                RoslynDocument? document = project.GetDocument(tree);
                if (document?.FilePath is not string path)
                    continue;
                matches.Add(new FormSource(GetMetadataName(type), tree,
                    tree.GetText().ToString(), Path.GetFullPath(path)));
            }
        }
        if (matches.Count != 1)
            throw new InvalidOperationException(matches.Count == 0
                ? "No source form class derives from Gubb.Hosting.UiForm and passes this evaluated ResourceName to its base constructor."
                : "More than one source form class resolves to this resource name. The Designer cannot choose one safely.");
        return matches[0];
    }

    private static bool HasResourceConstructor(INamedTypeSymbol type, SemanticModel semantic, ClassDeclarationSyntax declaration,
        INamedTypeSymbol uiForm, string resourceName)
    {
        foreach (ConstructorDeclarationSyntax constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Initializer?.ThisOrBaseKeyword.IsKind(SyntaxKind.BaseKeyword) != true)
                continue;
            if (semantic.GetSymbolInfo(constructor.Initializer).Symbol is not IMethodSymbol baseConstructor ||
                !SymbolEqualityComparer.Default.Equals(baseConstructor.ContainingType, uiForm))
                continue;
            foreach (ArgumentSyntax argument in constructor.Initializer.ArgumentList.Arguments)
            {
                if (semantic.GetOperation(argument) is not Microsoft.CodeAnalysis.Operations.IArgumentOperation operation ||
                    !string.Equals(operation.Parameter?.Name, "resourceName", StringComparison.Ordinal))
                    continue;
                Optional<object?> value = semantic.GetConstantValue(argument.Expression);
                if (value.HasValue && value.Value is string text && string.Equals(text, resourceName, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private OpenedSource OpenCSharpDocument(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VsShellUtilities.OpenDocument(_package, path, Guid.Empty, out _, out _, out IVsWindowFrame frame);
        ErrorHandler.ThrowOnFailure(frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocData, out object documentData));
        IVsTextBuffer? bufferAdapter = documentData as IVsTextBuffer;
        if (bufferAdapter is null && documentData is IVsTextBufferProvider provider &&
            provider.GetTextBuffer(out IVsTextLines lines) >= 0)
            bufferAdapter = lines as IVsTextBuffer;
        if (bufferAdapter is null)
            throw new InvalidOperationException("Visual Studio did not expose the selected C# document buffer.");
        ITextBuffer buffer = _adapters.GetDocumentBuffer(bufferAdapter) ??
            throw new InvalidOperationException("Visual Studio could not adapt the selected C# document buffer.");
        ErrorHandler.ThrowOnFailure(frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out object viewData));
        return new OpenedSource(buffer, viewData as IVsTextView, frame);
    }

    private void ApplyEdits(ITextBuffer sourceBuffer, ITextSnapshot sourceSnapshot, string sourceText,
        ITextBuffer htmlBuffer, ITextSnapshot htmlSnapshot, CanvasSourceReplacement? htmlReplacement,
        Func<bool> stillCurrent)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!stillCurrent() || !ReferenceEquals(htmlBuffer.CurrentSnapshot, htmlSnapshot) ||
            !ReferenceEquals(sourceBuffer.CurrentSnapshot, sourceSnapshot))
            throw new InvalidOperationException("The HTML or C# document changed before the edit could be applied. Retry the operation.");

        bool hasHtmlReplacement = htmlReplacement is not null;
        if (hasHtmlReplacement && (htmlReplacement!.Offset < 0 || htmlReplacement.Length < 0 ||
            htmlReplacement.Offset + htmlReplacement.Length > htmlSnapshot.Length))
            throw new InvalidOperationException("The requested HTML edit no longer matches the open form buffer.");

        TextSpan sourceReplacement = GetReplacement(sourceSnapshot.GetText(), sourceText);
        bool editsSource = sourceReplacement.Length > 0 || sourceReplacement.Text.Length > 0;
        bool editsHtml = hasHtmlReplacement &&
            (htmlReplacement!.Length > 0 || !string.IsNullOrEmpty(htmlReplacement.Text));
        if (!editsSource && !editsHtml)
            return;
        if (editsSource && sourceBuffer.IsReadOnly(new Span(sourceReplacement.Start, sourceReplacement.Length)))
            throw new InvalidOperationException("The selected C# source range is read-only.");
        if (editsHtml && htmlBuffer.IsReadOnly(new Span(htmlReplacement!.Offset, htmlReplacement.Length)))
            throw new InvalidOperationException("The selected HTML form range is read-only.");

        ITextUndoHistory? sourceHistory = null;
        if (editsSource && !_undoHistories.TryGetHistory(sourceBuffer, out sourceHistory!))
            throw new InvalidOperationException("Visual Studio did not provide an undo history for the C# document.");
        ITextUndoHistory? htmlHistory = null;
        if (editsHtml && !_undoHistories.TryGetHistory(htmlBuffer, out htmlHistory!))
            throw new InvalidOperationException("Visual Studio did not provide an undo history for the HTML document.");

        bool pairedEdit = editsSource && editsHtml;
        IVsLinkedUndoTransactionManager? linked = pairedEdit ? _package.LinkedUndoManager : null;
        if (pairedEdit)
        {
            if (linked is null)
                throw new InvalidOperationException("Visual Studio did not provide linked undo transactions for the paired form edit.");
            ErrorHandler.ThrowOnFailure(linked.OpenLinkedUndo((uint)LinkedTransactionFlags.mdtStrict, "Edit Gubb form and C# code"));
        }
        ITextUndoTransaction? sourceUndo = null;
        ITextUndoTransaction? htmlUndo = null;
        try
        {
            sourceUndo = sourceHistory?.CreateTransaction("Edit Gubb form C# code");
            htmlUndo = htmlHistory?.CreateTransaction("Edit Gubb form HTML");
            ITextSnapshot expectedHtmlSnapshot = htmlSnapshot;
        if (editsHtml)
        {
                using ITextEdit htmlEdit = htmlBuffer.CreateEdit();
                if (!htmlEdit.Replace(new Span(htmlReplacement!.Offset, htmlReplacement.Length), htmlReplacement.Text))
                    throw new InvalidOperationException("Visual Studio refused the HTML form edit.");
                ITextSnapshot appliedHtml = htmlEdit.Apply();
                if (htmlEdit.Canceled || appliedHtml is null)
                    throw new InvalidOperationException("Visual Studio cancelled the HTML form edit.");
                expectedHtmlSnapshot = htmlBuffer.CurrentSnapshot;
                string expectedHtmlText = htmlSnapshot.GetText().Remove(htmlReplacement.Offset, htmlReplacement.Length)
                    .Insert(htmlReplacement.Offset, htmlReplacement.Text);
                if (!ReferenceEquals(sourceBuffer.CurrentSnapshot, sourceSnapshot) ||
                    !string.Equals(expectedHtmlSnapshot.GetText(), expectedHtmlText, StringComparison.Ordinal))
                throw new InvalidOperationException("The HTML or C# document changed during the paired edit. Both edits were cancelled.");
            }
            if (editsSource)
            {
                using ITextEdit sourceEdit = sourceBuffer.CreateEdit();
                if (!sourceEdit.Replace(new Span(sourceReplacement.Start, sourceReplacement.Length), sourceReplacement.Text))
                    throw new InvalidOperationException("Visual Studio refused the C# source edit.");
                ITextSnapshot appliedSource = sourceEdit.Apply();
                if (sourceEdit.Canceled || appliedSource is null)
                    throw new InvalidOperationException("Visual Studio cancelled the C# source edit.");
            }
            if (!ReferenceEquals(htmlBuffer.CurrentSnapshot, expectedHtmlSnapshot) ||
                (editsSource && !string.Equals(sourceBuffer.CurrentSnapshot.GetText(), sourceText, StringComparison.Ordinal)))
                throw new InvalidOperationException("The HTML or C# document changed during the paired edit. Both edits were cancelled.");
            sourceUndo?.Complete();
            htmlUndo?.Complete();
            if (linked is not null)
                ErrorHandler.ThrowOnFailure(linked.CloseLinkedUndo());
        }
        catch
        {
            htmlUndo?.Cancel();
            sourceUndo?.Cancel();
            linked?.AbortLinkedUndo();
            throw;
        }
        finally
        {
            htmlUndo?.Dispose();
            sourceUndo?.Dispose();
        }
    }

    private async Task NavigateToHandlerAsync(RoslynProject project, IVsHierarchy hierarchy, uint itemId,
        ITextBuffer htmlBuffer, IMethodSymbol handler, Func<bool>? stillCurrent)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (stillCurrent is not null && !stillCurrent())
            throw new InvalidOperationException("The selected form changed before navigation. Retry the operation.");
        SyntaxReference? reference = handler.DeclaringSyntaxReferences.FirstOrDefault();
        if (reference is null)
            throw new InvalidOperationException("Visual Studio could not locate the handler method in source.");
        SyntaxNode? handlerSyntax = await reference.GetSyntaxAsync();
        if (handlerSyntax is not MethodDeclarationSyntax method)
            throw new InvalidOperationException("Visual Studio could not locate the handler method in source.");
        string path = project.GetDocument(reference.SyntaxTree)?.FilePath ?? reference.SyntaxTree.FilePath;
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Visual Studio did not provide the handler source file path.");
        using var docDataService = new DesignerDocDataService(_package, hierarchy, itemId, _adapters.GetBufferAdapter(htmlBuffer));
        DocData docData = docDataService.GetFileDocData(path, FileAccess.ReadWrite, createTemplate: null) ??
            throw new InvalidOperationException("Visual Studio could not open the handler source document data.");
        if (docData.Data is not IVsTextLines sourceLines)
            throw new InvalidOperationException("Visual Studio did not provide the native handler source document data.");
        ITextBuffer sourceBuffer = _adapters.GetDocumentBuffer(sourceLines) ??
            throw new InvalidOperationException("Visual Studio could not adapt the handler source buffer.");
        string expectedSource = (await reference.SyntaxTree.GetTextAsync()).ToString();
        if (!string.Equals(sourceBuffer.CurrentSnapshot.GetText(), expectedSource, StringComparison.Ordinal))
            throw new InvalidOperationException("The C# source changed after Visual Studio resolved the handler. Retry when its current project snapshot is available.");
        if (stillCurrent is not null && !stillCurrent())
            throw new InvalidOperationException("The selected form changed before navigation. Retry the operation.");
        OpenedSource opened = OpenCSharpDocument(path);
        if (!ReferenceEquals(opened.Buffer, sourceBuffer) ||
            !string.Equals(opened.Buffer.CurrentSnapshot.GetText(), expectedSource, StringComparison.Ordinal) ||
            opened.View is null)
            throw new InvalidOperationException("The native C# editor does not show the source snapshot used to resolve the handler.");
        FileLinePositionSpan location = method.Identifier.GetLocation().GetLineSpan();
        IWpfTextView? wpfView = _adapters.GetWpfTextView(opened.View);
        if (wpfView is null)
            throw new InvalidOperationException("Visual Studio did not provide the handler's native text view.");
        ITextSnapshot snapshot = opened.Buffer.CurrentSnapshot;
        int start = Math.Min(location.StartLinePosition.Line, snapshot.LineCount - 1);
        ITextSnapshotLine line = snapshot.GetLineFromLineNumber(start);
        int position = Math.Min(line.Start.Position + location.StartLinePosition.Character, line.End.Position);
        SnapshotPoint point = new(snapshot, position);
        wpfView.Caret.MoveTo(point);
        wpfView.ViewScroller.EnsureSpanVisible(new SnapshotSpan(snapshot, method.SpanStart, method.Span.Length));
        opened.Frame.Show();
    }

    private static TextSpan GetReplacement(string oldText, string newText)
    {
        int prefix = 0;
        int limit = Math.Min(oldText.Length, newText.Length);
        while (prefix < limit && oldText[prefix] == newText[prefix])
            prefix++;
        int suffix = 0;
        while (suffix < oldText.Length - prefix && suffix < newText.Length - prefix &&
            oldText[oldText.Length - suffix - 1] == newText[newText.Length - suffix - 1])
            suffix++;
        return new TextSpan(prefix, oldText.Length - prefix - suffix, newText.Substring(prefix, newText.Length - prefix - suffix));
    }

    private static DteProject? FindDteProject(Projects? projects, string uniqueName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (projects is null)
            return null;
        foreach (DteProject project in projects)
        {
            if (string.Equals(project.UniqueName, uniqueName, StringComparison.OrdinalIgnoreCase))
                return project;
            DteProject? nested = FindNestedDteProject(project.ProjectItems, uniqueName);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static DteProject? FindNestedDteProject(ProjectItems? items, string uniqueName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (items is null) return null;
        foreach (ProjectItem item in items)
        {
            DteProject? nested = item.SubProject;
            if (nested is null) continue;
            if (string.Equals(nested.UniqueName, uniqueName, StringComparison.OrdinalIgnoreCase)) return nested;
            DteProject? deeper = FindNestedDteProject(nested.ProjectItems, uniqueName);
            if (deeper is not null) return deeper;
        }
        return null;
    }

    private static bool SameComObject(object? left, object right)
    {
        if (left is null)
            return false;
        IntPtr leftPointer = Marshal.GetIUnknownForObject(left);
        IntPtr rightPointer = Marshal.GetIUnknownForObject(right);
        try { return leftPointer == rightPointer; }
        finally { Marshal.Release(leftPointer); Marshal.Release(rightPointer); }
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
                return true;
        }
        return false;
    }

    private static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static string QuoteArgument(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
    private static string QuoteProperty(string value) => QuoteArgument(value);

    private static string GetMetadataName(INamedTypeSymbol type)
    {
        var names = new Stack<string>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            names.Push(current.MetadataName);
        string typeName = string.Join("+", names);
        return type.ContainingNamespace.IsGlobalNamespace ? typeName : type.ContainingNamespace.ToDisplayString() + "." + typeName;
    }

    private static string GetRelativePath(string root, string path)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var rootUri = new Uri(fullRoot);
        var pathUri = new Uri(Path.GetFullPath(path));
        return Uri.UnescapeDataString(rootUri.MakeRelativeUri(pathUri).ToString()).Replace('/', Path.DirectorySeparatorChar);
    }

    private static string FormatGenerationMessage(CodeBehindGeneration generation) => generation.Diagnostics.Count == 0
        ? generation.Message
        : generation.Message + Environment.NewLine + string.Join(Environment.NewLine, generation.Diagnostics);

    private sealed record ProjectContext(RoslynProject Project, string ProjectPath, string Configuration, string Platform);
    private sealed record FormSource(string MetadataName, SyntaxTree Tree, string Text, string Path);
    private sealed record OpenedSource(ITextBuffer Buffer, IVsTextView? View, IVsWindowFrame Frame);
    private sealed record TextSpan(int Start, int Length, string Text);

    [System.Runtime.Serialization.DataContract]
    private sealed class FormItemsResult
    {
        [System.Runtime.Serialization.DataMember(Name = "Properties")] public Dictionary<string, string>? Properties { get; set; }
        [System.Runtime.Serialization.DataMember(Name = "Items")] public Dictionary<string, List<FormItem>>? Items { get; set; }
    }

    [System.Runtime.Serialization.DataContract]
    private sealed class FormItem
    {
        [System.Runtime.Serialization.DataMember(Name = "Identity")] public string Identity { get; set; } = string.Empty;
        [System.Runtime.Serialization.DataMember(Name = "ResourceName")] public string ResourceName { get; set; } = string.Empty;
    }
}
