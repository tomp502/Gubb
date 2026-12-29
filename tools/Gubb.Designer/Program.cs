using System.Diagnostics;
using System.Globalization;
using Calendar = Gubb.Controls.Calendar;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Gubb.Assets;
using Gubb.Designer.CanvasProtocol;
using Gubb.Compilation;
using Gubb.Contracts.Hosting;
using Gubb.Controls;
using Gubb.Diagnostics;
using Gubb.Drawing;
using Gubb.Hosting;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Hosting.Vulkan;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Designer;

internal static partial class Program
{
    private const string NoopHandler = "designer-noop";
    private const string SelectionChangedHandler = "selection-changed";
    private const int PageSize = 5;
    private const int HtmlSourceMaximumBytes = 1_000_000;
    private static readonly IconImage FormFileFallback = FrameworkStyleDefaults.ListBoxFileImage.Value.Value ??
        throw new InvalidOperationException("The compiled ListBox file artwork is missing.");
    private static readonly IconImage FormFolderFallback = FrameworkStyleDefaults.ListBoxFolderImage.Value.Value ??
        throw new InvalidOperationException("The compiled ListBox folder artwork is missing.");
    private sealed record CssInput(string Identity, string Path);
    private sealed record StartupOptions(string? SourcePath, string? DocumentIdentity, IReadOnlyList<CssInput> CssInputs,
        bool PreserveSource = false, string? WorkbenchProjectPath = null, string? ProjectRoot = null,
        bool OpenKnownPartialSource = false, DesignerProject? Project = null);
    private sealed class RunHandlerContext
    {
        internal UiRoot Root { get; set; } = null!;
        internal UiInstance Instance { get; set; } = null!;
        internal bool ChangedLayout { get; set; }
    }

    private static readonly IReadOnlyDictionary<string, Func<RunHandlerContext, EventHandler>> RunHandlerFactories =
        new Dictionary<string, Func<RunHandlerContext, EventHandler>>(StringComparer.Ordinal)
        {
            ["read-field"] = context => (sender, _) =>
            {
                UiInstance scope = FindScope(sender as UiElement ?? throw new InvalidOperationException("Read requires its sender."));
                TextBox field = scope.Find<TextBox>("field") ?? throw new InvalidOperationException("Field is missing from its scope.");
                Label echo = scope.Find<Label>("echo") ?? throw new InvalidOperationException("Echo is missing from its scope.");
                echo.Text = $"{scope.Id}: {field.Text}";
                context.Root.UpdateLayout();
            },
            ["field-changed"] = _ => (sender, _) =>
            {
                TextBox field = sender as TextBox ?? throw new InvalidOperationException("Text change requires its TextBox sender.");
                UiInstance scope = FindScope(field);
                Label echo = scope.Find<Label>("echo") ?? throw new InvalidOperationException("Echo is missing from its scope.");
                echo.Text = field.Text.Length == 0 ? $"{scope.Id}: enter a value." : $"{scope.Id}: ready to read.";
            },
            ["change-layout"] = context => (_, _) =>
            {
                context.ChangedLayout = !context.ChangedLayout;
                UiElement layout = context.Instance.Find<UiElement>("layout") ?? throw new InvalidOperationException("Layout element is missing.");
                UiElement paragraph = context.Instance.Find<UiElement>("paragraph") ?? throw new InvalidOperationException("Paragraph element is missing.");
                if (context.ChangedLayout)
                {
                    paragraph.LocalStyle.Set(StyleProperties.FontSize, 20d);
                    paragraph.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Right);
                    layout.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(520));
                }
                else
                {
                    paragraph.LocalStyle.Clear(StyleProperties.FontSize);
                    paragraph.LocalStyle.Clear(StyleProperties.TextAlign);
                    layout.LocalStyle.Clear(LayoutProperties.Width);
                }
                context.Root.UpdateLayout();
            },
            ["advance-progress"] = context => (_, _) =>
            {
                ProgressBar progress = context.Instance.Find<ProgressBar>("progress") ?? throw new InvalidOperationException("Progress control is missing.");
                progress.Value = progress.Value >= 100 ? 0 : Math.Min(100, progress.Value + 25);
            },
            [SelectionChangedHandler] = _ => (sender, args) =>
            {
                DropDownList choice = sender as DropDownList ?? throw new InvalidOperationException("Selection change requires its DropDownList sender.");
                DropDownListSelectionChangedEventArgs selection = args as DropDownListSelectionChangedEventArgs
                    ?? throw new InvalidOperationException("Selection change requires its original typed arguments.");
                UiInstance scope = FindScope(choice);
                Label echo = scope.Find<Label>("selection-echo") ?? throw new InvalidOperationException("Selection echo is missing from its scope.");
                echo.Text = $"{scope.Id}: {FormatSelection(selection.OldIndex, selection.OldValue)} -> {FormatSelection(selection.NewIndex, selection.NewValue)}";
            },
            [NoopHandler] = _ => (_, _) => { }
        };

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "--visual-studio-canvas")
#if WINDOWS
                return RunVisualStudioCanvas();
#else
                throw new PlatformNotSupportedException("The Visual Studio canvas worker is available only on Windows.");
#endif
            if (args.Length > 0 && args[0] == "--run")
            {
                if (args.Length == 2) return RunCompiled(args[1]);
                throw new ArgumentException("Usage: Gubb.Designer --run <compiled.gubb>");
            }
            if (args.Length > 0 && args[0] == "--run-private")
            {
                if (args.Length == 2 && TryParseRunSnapshotId(args[1], out Guid snapshotId))
                    return RunPrivateCompiled(snapshotId);
                throw new ArgumentException("Usage: Gubb.Designer --run-private <generated-guid>");
            }
            if (args.Length > 0 && args[0] == "--run-workbench")
            {
                if (args.Length == 3)
                {
                    using var workbenchEditor = new DesignerEditor(ParseWorkbenchStartup(args[1], args[2]));
                    return workbenchEditor.Run();
                }
                throw new ArgumentException("Usage: Gubb.Designer --run-workbench <Gubb.ProjectWorkbench.csproj> <workbench.html>");
            }
            StartupOptions startup = ParseStartupOptions(args);
            using var editor = new DesignerEditor(startup);
            return editor.Run();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.ToString());
            return 1;
        }
    }

    private static StartupOptions ParseStartupOptions(string[] args)
    {
        if (args.Length == 0) return new StartupOptions(null, null, []);
        if (args.Length == 3 && args[1] == "--project" && File.Exists(args[2]))
        {
            string projectPath = Path.GetFullPath(args[2]);
            DesignerProject project = DesignerProject.ReadAsync(projectPath).GetAwaiter().GetResult();
            project.RequireForm(args[0]);
            return new StartupOptions(Path.GetFullPath(args[0]), null, [],
                ProjectRoot: Path.GetDirectoryName(projectPath), Project: project);
        }
        if (args.Length == 3 && args[1] == "--project-root" &&
            !string.IsNullOrWhiteSpace(args[0]) && !string.IsNullOrWhiteSpace(args[2]))
            return new StartupOptions(args[0], null, [], ProjectRoot: Path.GetFullPath(args[2]));
        if (args.Length == 2 && args[0] == "--preserve-source")
            return new StartupOptions(Path.GetFullPath(args[1]), null, [], PreserveSource: true);
        if (args.Length == 4 && args[0] == "--preserve-source" && args[2] == "--project-root" &&
            !string.IsNullOrWhiteSpace(args[1]) && !string.IsNullOrWhiteSpace(args[3]))
            return new StartupOptions(Path.GetFullPath(args[1]), null, [], ProjectRoot: Path.GetFullPath(args[3]), PreserveSource: true);
        if (args.Length == 5 && args[0] == "--preserve-source" && args[2] == "--project-root" && args[4] == "--partial-source" &&
            !string.IsNullOrWhiteSpace(args[1]) && !string.IsNullOrWhiteSpace(args[3]))
            return new StartupOptions(Path.GetFullPath(args[1]), null, [], ProjectRoot: Path.GetFullPath(args[3]),
                PreserveSource: true, OpenKnownPartialSource: true);
        const string usage = "Usage: Gubb.Designer [<source.html> [--project <project.csproj> | --project-root <directory> | --document-id <logical-id> [--css <logical-id> <physical-file>]...]] | --preserve-source <html-path> [--project-root <directory>] | --preserve-source <html-path> --project-root <directory> --partial-source | --preserve-source <html-path> --document-id <logical-id> [--css <logical-id> <physical-file>]... | --run <compiled.gubb>";
        bool preserveSource = args[0] == "--preserve-source";
        if (!preserveSource && args.Length == 1) return new StartupOptions(Path.GetFullPath(args[0]), null, []);
        int sourceIndex = preserveSource ? 1 : 0;
        int identityIndex = preserveSource ? 2 : 1;
        if (args.Length <= identityIndex + 1 || args[identityIndex] != "--document-id" ||
            string.IsNullOrWhiteSpace(args[identityIndex + 1]))
            throw new ArgumentException(usage);

        var cssInputs = new List<CssInput>();
        for (int index = identityIndex + 2; index < args.Length;)
        {
            if (args[index] != "--css" || index + 2 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                throw new ArgumentException(usage);
            string identity = args[index + 1];
            string path = CssCatalogueFileReader.ResolveCssPath(args[index + 2]);
            cssInputs.Add(new CssInput(identity, path));
            index += 3;
        }

        return new StartupOptions(Path.GetFullPath(args[sourceIndex]), args[identityIndex + 1], cssInputs,
            PreserveSource: preserveSource);
    }

    private static StartupOptions ParseWorkbenchStartup(string projectPath, string sourcePath)
    {
        string project = Path.GetFullPath(projectPath);
        string source = Path.GetFullPath(sourcePath);
        if (!string.Equals(Path.GetFileName(project), "Gubb.ProjectWorkbench.csproj", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(project))
            throw new ArgumentException("--run-workbench requires an existing Gubb.ProjectWorkbench.csproj.");
        if (!string.Equals(Path.GetFileName(source), "workbench.html", StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
            throw new ArgumentException("--run-workbench requires an existing workbench.html source path.");
        return new StartupOptions(source, null, [], WorkbenchProjectPath: project);
    }

    private static bool PathEquals(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static bool TryPathEquals(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try { return PathEquals(left, right); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static bool TryParseRunSnapshotId(string value, out Guid id) =>
        Guid.TryParseExact(value, "N", out id) && string.Equals(value, id.ToString("N"), StringComparison.Ordinal);

    private static string RunPresentationDirectoryPath(Guid id) => Path.Combine(Path.GetTempPath(), $"Gubb.Designer-{id:N}");
    private static string RunPresentationSnapshotPath(Guid id) => Path.Combine(RunPresentationDirectoryPath(id), "snapshot.run.json");

    private static void CreateRunPresentationDirectory(Guid id)
    {
        string directory = RunPresentationDirectoryPath(id);
        if (OperatingSystem.IsLinux())
        {
            const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(directory, privateDirectory);
            return;
        }

        Directory.CreateDirectory(directory);
    }

    private static void DeleteRunPresentationSnapshot(string path)
    {
        File.Delete(path);
        string? directory = Path.GetDirectoryName(path);
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory);
    }

    private static int RunPrivateCompiled(Guid snapshotId)
    {
        string presentationPath = RunPresentationSnapshotPath(snapshotId);
        try
        {
            PrivateRunSnapshot snapshot;
            using (FileStream input = File.OpenRead(presentationPath))
                snapshot = PrivateRunSnapshot.Read(input);
            return RunCompiled(PrivateRunSnapshot.ReadCompiledDescription(snapshot.CompiledUi), snapshot);
        }
        finally
        {
            try { DeleteRunPresentationSnapshot(presentationPath); }
            catch (Exception error)
            {
                try { Console.Error.WriteLine($"Run snapshot cleanup failed: {error}"); }
                catch { }
            }
        }
    }

    private static bool TryGetCanvasInsertionLayout(ApplicationDocument document,
        CompiledUiDescription model, int parentIndex, UiElement actualParent, int? referenceNodeIndex,
        out int rawContentIndex, out bool horizontal, out bool reverse)
    {
        rawContentIndex = -1;
        horizontal = false;
        reverse = false;
        if ((uint)parentIndex >= (uint)model.Nodes.Count) return false;
        IReadOnlyList<CompiledContent> content = model.Nodes[parentIndex].Content;
        IReadOnlyList<UiNode> actualChildren = actualParent.Children;
        if (actualChildren.Count != content.Count) return false;
        if (content.Any(item => item is CompiledContent.Text) &&
            (!actualParent.TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> whiteSpace) ||
             whiteSpace.Value is not (WhiteSpaceMode.Normal or WhiteSpaceMode.NoWrap))) return false;

        for (int index = 0; index < content.Count; index++)
        {
            switch (content[index])
            {
                case CompiledContent.Text text:
                    if (!IsCanvasWhitespace(text.Value) || actualChildren[index] is not UiText actualText ||
                        !string.Equals(actualText.Text, text.Value, StringComparison.Ordinal)) return false;
                    break;
                case CompiledContent.Node node:
                    if (actualChildren[index] is not UiElement child ||
                        !ReferenceEquals(child, document.ElementAt(node.Index)) ||
                        !child.TryGetEffectiveStyle(LayoutProperties.Position, out var position) || position.Value != PositionMode.Static ||
                        !child.TryGetEffectiveStyle(LayoutProperties.Order, out var order) || order.Value != 0) return false;
                    if (node.Index == referenceNodeIndex) rawContentIndex = index;
                    break;
                default:
                    return false;
            }
        }

        if (referenceNodeIndex is null) rawContentIndex = content.Count;
        else if (rawContentIndex < 0) return false;
        if (!actualParent.TryGetEffectiveStyle(LayoutProperties.Display, out var display)) return false;
        if (display.Value == LayoutDisplay.Block) return !horizontal;
        if (display.Value != LayoutDisplay.Flex ||
            !actualParent.TryGetEffectiveStyle(LayoutProperties.Direction, out var direction) ||
            !actualParent.TryGetEffectiveStyle(LayoutProperties.Wrap, out var wrap) || wrap.Value != FlexWrap.NoWrap)
            return false;
        switch (direction.Value)
        {
            case FlexDirection.Row: horizontal = true; break;
            case FlexDirection.RowReverse: horizontal = true; reverse = true; break;
            case FlexDirection.Column: break;
            case FlexDirection.ColumnReverse: reverse = true; break;
            default: return false;
        }
        return true;
    }

    private static bool TryFindClearSpaceReference(ApplicationDocument document, CompiledUiDescription model,
        int parentIndex, double x, double y, bool horizontal, bool reverse,
        IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> placements,
        out int referenceIndex)
    {
        referenceIndex = -1;
        if ((uint)parentIndex >= (uint)model.Nodes.Count ||
            !placements.TryGetValue(document.ElementAt(parentIndex), out var parentPlacement))
            return false;

        int? previousIndex = null;
        bool hasUnknownUnplacedChild = false;
        foreach (CompiledContent item in model.Nodes[parentIndex].Content)
        {
            if (item is not CompiledContent.Node node) continue;
            if (!placements.TryGetValue(document.ElementAt(node.Index), out var current))
            {
                UiElement child = document.ElementAt(node.Index);
                bool isResolvedHidden = child.TryGetEffectiveStyle(LayoutProperties.Display,
                    out EffectiveStyle<LayoutDisplay> display) && display.Value == LayoutDisplay.None;
                if (!isResolvedHidden)
                {
                    previousIndex = null;
                    hasUnknownUnplacedChild = true;
                }
                continue;
            }

            if (previousIndex is null && !hasUnknownUnplacedChild)
            {
                double childEdge = Along(current.Bounds, reverse);
                double parentEdge = Along(parentPlacement.Bounds, reverse);
                double start = reverse ? childEdge : parentEdge;
                double end = reverse ? parentEdge : childEdge;
                if (IsPositiveVisibleGap(parentPlacement, current, start, end, parentEdge, childEdge))
                {
                    referenceIndex = node.Index;
                    return true;
                }
            }
            else if (previousIndex is int priorIndex &&
                placements.TryGetValue(document.ElementAt(priorIndex), out var previous))
            {
                var physicalFirst = reverse ? current : previous;
                var physicalSecond = reverse ? previous : current;
                double start = Along(physicalFirst.Bounds, end: true);
                double end = Along(physicalSecond.Bounds, end: false);
                if (IsPositiveVisibleGap(physicalFirst, physicalSecond, start, end, start, end))
                {
                    referenceIndex = node.Index;
                    return true;
                }
            }

            previousIndex = node.Index;
            hasUnknownUnplacedChild = false;
        }

        return false;

        bool IsPositiveVisibleGap((LogicalBounds Bounds, LogicalBounds Clip) first,
            (LogicalBounds Bounds, LogicalBounds Clip) second, double start, double end,
            double firstEdge, double secondEdge)
        {
            double crossStart = Math.Max(Math.Max(AcrossStart(first.Bounds), AcrossStart(first.Clip)),
                Math.Max(AcrossStart(second.Bounds), AcrossStart(second.Clip)));
            double crossEnd = Math.Min(Math.Min(AcrossEnd(first.Bounds), AcrossEnd(first.Clip)),
                Math.Min(AcrossEnd(second.Bounds), AcrossEnd(second.Clip)));
            double along = horizontal ? x : y;
            double cross = horizontal ? y : x;
            bool inVisibleGap = start < end && along >= start && along < end && crossStart < crossEnd &&
                cross >= crossStart && cross < crossEnd;
            return inVisibleGap && IsVisibleClipEdge(first.Clip, firstEdge, cross) &&
                IsVisibleClipEdge(second.Clip, secondEdge, cross);
        }

        double Along(LogicalBounds bounds, bool end) => horizontal
            ? end ? bounds.Right : bounds.X
            : end ? bounds.Bottom : bounds.Y;

        double AcrossStart(LogicalBounds bounds) => horizontal ? bounds.Y : bounds.X;

        double AcrossEnd(LogicalBounds bounds) => horizontal ? bounds.Bottom : bounds.Right;

        bool IsVisibleClipEdge(LogicalBounds clip, double edge, double cross) => horizontal
            ? edge >= clip.X && edge <= clip.Right && cross >= clip.Y && cross < clip.Bottom
            : edge >= clip.Y && edge <= clip.Bottom && cross >= clip.X && cross < clip.Right;
    }

    private static bool IsCanvasWhitespace(string value)
    {
        foreach (char character in value)
            if (character is not (' ' or '\t' or '\r' or '\n' or '\f')) return false;
        return true;
    }

    private static int RunCompiled(string path)
    {
        CompiledUiDescription description = ReadCompiledDescription(path);
        return RunCompiled(description, null, Path.GetFileName(path));
    }

    private static int RunCompiled(CompiledUiDescription description, PrivateRunSnapshot? presentation, string? legacyTitle = null)
    {
        if (UnsupportedRunHandlerMessage(description) is { } unsupported)
            throw new InvalidDataException(unsupported);
        var handlerContext = new RunHandlerContext();
        Dictionary<string, EventHandler> handlers = description.Nodes.SelectMany(node => node.Events)
            .Select(binding => binding.HandlerKey).Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, key => RunHandlerFactories[key](handlerContext), StringComparer.Ordinal);
        using var document = ApplicationDocument.CreateForRun(description, handlers);
        StyleSheet[] appThemeSheets = presentation?.BuildAppThemeSheets() ?? [];
        StyleSheet[]? frameThemeSheets = presentation?.BuildFrameThemeSheets();
        if (presentation is not null) document.Root.SetThemeStyleSheets(appThemeSheets);
        handlerContext.Root = document.Root;
        handlerContext.Instance = document.Instance;
        using UiContext context = CreateHostContext(VulkanHosting.CreateRendering());
        UiWindow window = context.OpenWindow(UiContent.Automatic(document.Root), presentation is null
            ? new UiWindowOptions(legacyTitle ?? "Gubb Designer Run", 800, 500)
            : new UiWindowOptions(presentation.Title, presentation.Width, presentation.Height, Frame: presentation.FrameMode));
        UiElement? initialFocusTarget = document.InitialFocusTarget;
        if (initialFocusTarget is not null)
            window.ArmAuthoredAutofocus(initialFocusTarget, initialFocusTarget.AttachmentVersion);
        if (frameThemeSheets is not null) window.SetFrameThemeStyleSheets(frameThemeSheets);
        var menuEntries = document.AuthoredMenus.Select(menu => new UiMenuBarEntry(menu.Header, () =>
            AuthoredMenuProjection.CreateItems(menu.Model.Headers.Single().Items,
                action => new UiMenuAction(action.Label, true, static () => { })))).ToList();
        if (menuEntries.Count != 0) window.RegisterMenuBar(menuEntries);
        using (GubbTestHost.ConnectIfRequested(window))
        {
            context.Run();
        }
        document.DetachAndDispose();
        return 0;

    }

    private static UiContext CreateHostContext(UiRendering rendering)
    {
#if WINDOWS
        return Win32Hosting.CreateContext(rendering, new UiContextOptions());
#else
        return WaylandHosting.CreateContext(rendering, new UiContextOptions());
#endif
    }

    private static StyleSheet ResolveSuppliedTheme(string themeName) => themeName switch
    {
        "Gubb Light" => SuppliedThemes.GubbLight,
        "Gubb Dark" => SuppliedThemes.GubbDark,
        "Windows XP Blue" => SuppliedThemes.WindowsXpBlue,
        "Windows 7" => SuppliedThemes.Windows7,
        _ => throw new InvalidDataException($"Unknown supplied theme '{themeName}' in the private Run snapshot.")
    };

    private static CompiledUiDescription ReadCompiledDescription(string path)
    {
        using var input = File.OpenRead(path);
        return CompiledUiCodec.Read(input);
    }

    private static bool RequiresBuiltApp(CompiledUiDescription? description) =>
        description?.Nodes.Any(node => node.Kind == "component" || node.Properties.Any(property =>
            property.Key is "item-template-resource" or "component-resource" or "card-resource" or "text-field")) == true;

    private static string? UnsupportedRunHandlerMessage(CompiledUiDescription description)
    {
        if (RequiresBuiltApp(description))
            return "This preview uses a template or library control. Run the built application to supply its resources and registrations.";
        string? unknown = description.Nodes.SelectMany(node => node.Events)
            .Select(binding => binding.HandlerKey)
            .FirstOrDefault(key => !RunHandlerFactories.ContainsKey(key));
        return unknown is null ? null : $"Run handler '{unknown}' is not available in this prototype.";
    }

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("Control is not inside a compiled instance.");
    }

    private static string FormatSelection(int index, string? value) =>
        $"index {index}, value {(value is null ? "null" : $"\"{value}\"")}";

    private sealed class DesignerEditor : IDisposable
    {
        private sealed record RelativeCssPublication(bool HasLinkedInputs, RelativeCssInput[] Inputs,
            (string Path, RelativeCssRole Role)[] RoleAssignments);

        private readonly string? _documentIdentity;
        private readonly IReadOnlyList<CssInput> _cssInputs;
        private readonly string? _sourceSessionPath;
        private readonly string? _projectRoot;
        private readonly DesignerProject? _project;
        private readonly bool _preserveSource;
        private readonly string? _knownPartialSourcePath;
        private bool _preserveSourceHasUtf8Bom;
        private bool _hasModelBindings;
        private bool _relativeCssControlsApplied;
        private bool CatalogueMode => _documentIdentity is not null;
        private bool _relativeCssSourceOnly;
        private bool _lastAppliedRelativeCssSourceOnly;
        private bool _relativeCssSessionActive;
        private readonly RelativeCssSession _relativeCssSession = new();
        private readonly Dictionary<string, bool> _relativeCssDirtyState = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private bool _syncingRelativeCssInputs;
        private bool _rebuildingFormFiles;
        private readonly Dictionary<string, bool> _formFilesExpansion = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TreeNode> _formFileNodesByKey = new(StringComparer.Ordinal);
        private readonly Dictionary<TreeNode, FormFileEntry> _formFileEntries = new(ReferenceEqualityComparer.Instance);
        private long _formFilesGeneration;
        private DesignerFileIconAttachment? _formFileIcons;
        private bool _showEditPartialSource;
        private bool _showingCssSource;
        private bool RelativeCssEditMode => !CatalogueMode && !PreserveSource && _relativeCssSessionActive;
        private bool SourceOnly => CatalogueMode && !PreserveSource || _relativeCssSourceOnly && !RelativeCssEditMode;
        private bool PreserveSource => _preserveSource;
        private bool IsKnownPartialSource => _knownPartialSourcePath is not null && _sourcePath is not null &&
            PathEquals(_knownPartialSourcePath, _sourcePath);
        private bool IsKnownPartialPath(string path) => _knownPartialSourcePath is not null &&
            PathEquals(_knownPartialSourcePath, path);
        private bool RequiresSourcePreservingEdits => _project is not null || _hasModelBindings || RelativeCssEditMode || _appliedHtmlPartials.Count != 0;
        private bool LinkedPreserveSource => CatalogueMode && PreserveSource;
        private readonly UiRoot _chrome = new();
        private readonly UiElement _toolSurface = new() { Tag = "div" };
        private readonly UiElement _inspectorSurface = new() { Tag = "div" };
        private readonly UiElement _outlineSurface = new() { Tag = "div" };
        private readonly UiElement _toolScrollHost = new() { Tag = "div" };
        private readonly UiElement _inspectorScrollHost = new() { Tag = "div" };
        private readonly UiElement _outlineScrollHost = new() { Tag = "div" };
        private readonly UiElement _columnSplitHost = new() { Tag = "div" };
        private readonly UiElement _workspaceSplitHost = new() { Tag = "div" };
        private readonly UiElement _workSplitHost = new() { Tag = "div" };
        private readonly UiElement _rightSplitHost = new() { Tag = "div" };
        private readonly UiElement _frameSettingsCanvas = new() { Tag = "div" };
        private readonly ScrollPanel _toolScroll = new(280);
        private readonly ScrollPanel _inspectorScroll = new(420);
        private readonly ScrollPanel _outlineScroll = new(240);
        private readonly ScrollBar _toolboxScrollBar;
        private readonly ScrollBar _outlineScrollBar;
        private readonly ScrollBar _formFilesScrollBar;
        private readonly UiElement _toolCanvas = new() { Tag = "div" };
        private readonly UiElement _inspectorCanvas = new() { Tag = "div" };
        private readonly UiElement _outlineCanvas = new() { Tag = "div" };
        private readonly UiElement _selectionInspectorCanvas = new() { Tag = "div" };
        private readonly SplitContainer _columnSplit = new()
        {
            Orientation = SplitOrientation.LeftRight,
            PreferredFirstSize = 300,
            FirstPaneMinimum = 170,
            SecondPaneMinimum = 180,
            DividerThickness = 8
        };
        private readonly SplitContainer _workspaceSplit = new()
        {
            Orientation = SplitOrientation.LeftRight,
            PreferredFirstSize = 560,
            FirstPaneMinimum = 180,
            SecondPaneMinimum = 280,
            DividerThickness = 8
        };
        private readonly SplitContainer _workSplit = new()
        {
            Orientation = SplitOrientation.TopBottom,
            PreferredFirstSize = 380,
            FirstPaneMinimum = 120,
            SecondPaneMinimum = 120,
            DividerThickness = 8
        };
        private readonly SplitContainer _rightSplit = new()
        {
            Orientation = SplitOrientation.TopBottom,
            PreferredFirstSize = 230,
            FirstPaneMinimum = 120,
            SecondPaneMinimum = 120,
            DividerThickness = 8
        };
        private readonly UiRendering _rendering;
        private readonly UiPreview _preview;
        private readonly DesignerFramePreview _framePreview = new();
        private readonly record struct FramePreparationKey(UiFrameMode Mode, StyleSheet[] AppThemeStyleSheets,
            StyleSheet[]? FrameStyleSheets, LogicalBounds ClientRequest, double Scale, string Title,
            bool Active, int HoveredButton, int PressedButton);
        private FramePreparationKey? _publishedFrameKey;
        private readonly UiElement _previewCanvasHost = new() { Tag = "div" };
        private readonly ScrollPanel _previewCanvasScroll = new(120, horizontalScrollBar: true);
        private readonly UiElement _previewCanvas = new() { Tag = "div" };
        private readonly DropDownList _frameModeSelector = new(
            [new DropDownOption("Gubb drawn", "gubb-drawn"), new DropDownOption("Native", "native"),
                new DropDownOption("Frameless", "frameless")], selectedIndex: 0);
        private readonly DropDownList _frameThemeSelector = new(
            [new DropDownOption("Gubb Light", "Gubb Light"), new DropDownOption("Gubb Dark", "Gubb Dark"),
                new DropDownOption("Windows XP Blue", "Windows XP Blue"),
                new DropDownOption("Windows 7", "Windows 7")], selectedIndex: 1);
        private readonly DropDownList _frameActiveSelector = new(
            [new DropDownOption("Active", "active"), new DropDownOption("Inactive", "inactive")], selectedIndex: 0);
        private readonly DropDownList _frameHoverSelector = CreateCaptionStateSelector();
        private readonly DropDownList _framePressSelector = CreateCaptionStateSelector();
        private readonly TextBox _frameTitleField = new() { Placeholder = "Window title" };
        private readonly TextBox _appThemeCssPathField = new() { Placeholder = "App theme CSS path (optional)" };
        private readonly TextBox _frameCssPathField = new() { Placeholder = "Frame CSS path (e.g. frame.css)" };
        private readonly Label _frameModeNote = new();
        private readonly Button _applyFrameSettingsButton = new("Apply frame and theme");
        private readonly Label _frameSettingsHeading = new() { Text = "Form settings", FontSize = 14 };
        private readonly Label _frameSizeLabel = new() { Text = "800 × 500 px client. Preview and Run keep this size; the canvas scrolls." };
        private readonly Label _frameTitleLabel = new() { Text = "Window title" };
        private readonly Label _frameModeLabel = new() { Text = "Frame mode" };
        private readonly Label _frameThemeLabel = new() { Text = "Theme" };
        private readonly Label _frameActiveLabel = new() { Text = "Caption activity" };
        private readonly Label _frameHoverLabel = new() { Text = "Hovered button · inspection only" };
        private readonly Label _framePressLabel = new() { Text = "Pressed button · inspection only" };
        private readonly Label _appThemeCssLabel = new() { Text = "App theme CSS · optional" };
        private readonly Label _frameCssLabel = new() { Text = "Frame CSS · optional" };
        private readonly Button _selectionContextButton = new("Selection");
        private readonly Button _formContextButton = new("Form");
        private bool _formSettingsSelected;
        private DesignerFrameSettings _appliedFrameSettings = new(UiFrameMode.GubbDrawn, "Gubb Designer",
            "Gubb Dark", Active: true, HoveredButton: 0, PressedButton: 0, AppThemeCssPath: null, FrameCssPath: null);
        private LogicalBounds _frameClientRequest = new(0, 0, 800, 500);
        private StyleSheet[] _appliedAppThemeStyleSheets = [SuppliedThemes.GubbDark];
        private StyleSheet[]? _appliedFrameStyleSheets;
        private CompiledUiDescription? _appliedAppThemeCss;
        private CompiledUiDescription? _appliedFrameCss;
        private readonly UndoHistory _sourceHistory = new();
        private readonly TextEditor _source;
        private readonly TextBox _path = new();
        private readonly TextBox _text = new();
        private readonly CheckBox _checkedValue = new();
        private readonly UiElement _numericValueHost = new() { Tag = "div" };
        private readonly NumericUpDown _numericValue = new(CultureInfo.InvariantCulture)
        {
            Maximum = int.MaxValue,
            Minimum = int.MinValue,
            MaxDecimalPlaces = 0,
            Increment = 1
        };
        private readonly Button _useProgressPercentage = new("Use percentage");
        private bool _syncingNumericValue;
        private bool _numericValueEdited;
        private readonly Label _rangeUpperHeading = new() { Text = "Upper value" };
        private readonly Label _rangeDomain = new();
        private readonly UiElement _rangeUpperValueHost = new() { Tag = "div" };
        private readonly NumericUpDown _rangeUpperValue = new(CultureInfo.InvariantCulture)
        {
            Maximum = int.MaxValue,
            Minimum = int.MinValue,
            MaxDecimalPlaces = 0,
            Increment = 1
        };
        private readonly ColourField _colour = CreateColourField();
        private readonly TextEditor _inlineStyle = new(null)
        {
            Highlighting = TextEditorHighlighting.FollowTheme(TextEditorLanguage.Css,
                TextEditorHighlightingPalette.Dark),
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        private readonly Label _selection = new() { Text = "No element selected" };
        private readonly Button _editPartialSourceButton = new("Edit partial source");
        private readonly Label _outlineHeading = new() { Text = "Document tree", FontSize = 14 };
        private readonly Label _filesHeading = new() { Text = "Form files", FontSize = 14 };
        private readonly Label _activeFileBreadcrumb = new() { FontSize = 12 };
        private readonly Label _saveScopeHint = new() { Text = "Save writes form HTML and dirty CSS files, not just this file.", FontSize = 12 };
        private readonly Label _propertiesHeading = new() { Text = "Properties", FontSize = 14 };
        private readonly Label _identitySection = new() { Text = "Identity", FontSize = 14 };
        private readonly Label _contentSection = new() { Text = "Content and state", FontSize = 14 };
        private readonly Label _layoutSection = new() { Text = "Layout", FontSize = 14 };
        private readonly Label _appearanceSection = new() { Text = "Appearance", FontSize = 14 };
        private readonly Label _controlTypeLabel = new() { Text = "Control type" };
        private readonly Label _controlType = new();
        private readonly Label _idLabel = new() { Text = "ID" };
        private readonly Label _classesLabel = new() { Text = "CSS classes" };
        private readonly Label _textLabel = new() { Text = "Text" };
        private readonly Label _colourLabel = new() { Text = "Text colour" };
        private readonly Label _widthLabel = new() { Text = "Inline width" };
        private readonly Label _heightLabel = new() { Text = "Inline height" };
        private readonly Label _viewportHeightLabel = new() { Text = "Viewport height" };
        private readonly Label _dimensionHelp = new() { Text = "Blank clears the inline override and restores stylesheet/default sizing; auto stays explicit. Numbers use px." };
        private readonly Label _measuredSize = new();
        private readonly Label _propertyAvailability = new();
        private readonly TreeView _outline = new();
        private readonly TreeView _formFiles = new() { IsTabStop = true };
        private readonly TextBox _authoredId = new();
        private readonly TextBox _authoredClasses = new();
        private readonly TextBox _inlineWidth = new();
        private readonly TextBox _inlineHeight = new();
        private readonly TextBox _viewportHeight = new();
        private readonly Button _applyPropertiesButton = new("Apply content and colour");
        private readonly Button _applyInspectorFields = new("Apply ID, classes and dimensions");
        private readonly Label _valueHeading = new() { FontSize = 14 };
        private readonly Label _inlineStyleHeading = new() { Text = "Authored inline CSS (raw declarations)", FontSize = 14 };
        private readonly Label _inlineStyleNote = new() { Text = "CSS display controls layout participation." };
        private readonly Label _sourceHeading = new() { Text = "HTML source", FontSize = 16 };
        private readonly Label _previewHeading = new() { Text = "Preview", FontSize = 16 };
        private readonly Button _toolboxTabButton = new("Toolbox");
        private readonly Button _filesTabButton = new("Files");
        private readonly Button _outlineTabButton = new("Document tree");
        private readonly Button _inspectorTabButton = new("Properties");
        private readonly Button _previewTabButton = new("Preview");
        private readonly Button _sourceTabButton = new("Source");
        private readonly Label[] _statusLines = [new() { FontSize = 14 }, new() { FontSize = 14 }, new() { FontSize = 14 }];
        private readonly Dictionary<int, TreeNode> _outlineNodesByIndex = [];
        private readonly Dictionary<TreeNode, int> _outlineIndicesByNode = new(ReferenceEqualityComparer.Instance);
        private readonly List<UiElement> _chromeControls = [];
        private readonly Dictionary<UiElement, bool> _promptDisabledStates = new();
        private readonly Button _undoButton = new("Undo") { IsEnabled = false };
        private readonly Button _redoButton = new("Redo") { IsEnabled = false };
        private readonly Button _runButton = new("Run");
        private readonly Button _applySourceButton = new("Apply HTML");
        private readonly Button _applyInlineStyleButton = new("Apply inline CSS");
        private readonly Button _toggleCssButton = new("Show CSS");
        private readonly Button _discardSourceButton = new("Discard source");
        private readonly Label _promptMessage = new();
        private readonly Button _promptSave = new("Save");
        private readonly Button _promptDiscard = new("Discard");
        private readonly Button _promptCancel = new("Cancel");
        private const string ImageStarterPayload = "iVBORw0KGgoAAAANSUhEUgAAAIAAAABQCAYAAADRAH3kAAABD0lEQVR42u3bsQ2AMAwAwexCkyaTMASrMB4NQ9CwAXWgQrQIFAl8ln4B60o7LaXUyOWpD10CAAAAAAAAAAAAAAAAAAAAAIBLbw0AZ6lxAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAOAgBAAAAADASRgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPwCQh7VGbpu70AEAAAAAAAAAAAAAAAAAAHyv8UnHEu4GAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAeA0DAAAAAAAAAAAAAAAAAABo2g4J7kixcHQ2LgAAAABJRU5ErkJggg==";
        private static readonly (string Kind, string Caption)[] PaletteKinds = DesignerToolboxCatalogue.Entries
            .Where(entry => entry.Standalone)
            .Select(entry => (entry.Kind, entry.Caption))
            .ToArray();
        private static readonly (string Key, string Caption, string[] Kinds)[] ToolboxGroups = DesignerToolboxCatalogue.GroupDefinitions
            .Select(group => (group.Key, group.Caption, PaletteKinds
                .Where(item => DesignerToolboxCatalogue.Entries.Any(entry => entry.Kind == item.Kind && entry.GroupKey == group.Key))
                .Select(item => item.Kind).ToArray()))
            .ToArray();
        private static readonly StyleSheet DesignerChromeStyles = CreateDesignerChromeStyles();
        private readonly Button _sourceLabelDragButton = new("Label");
        private readonly Button _sourceLabelDragRepresentation = new("New Label");
        private readonly TextBox _toolboxSearch = new() { Placeholder = "Search controls" };
        private readonly Label _addTargetHint = new() { FontSize = 12 };
        private readonly TreeView _toolbox = new() { IsTabStop = true };
        private readonly Dictionary<string, bool> _toolboxExpansion = new(StringComparer.Ordinal);
        private bool _rebuildingToolbox;
        private bool _toolboxFilterActive;
        private bool _toolboxEnabledBeforePrompt;
        private readonly Button _statusPrevious = new("Prev msg") { IsEnabled = false };
        private readonly Button _statusNext = new("Next msg") { IsEnabled = false };
        private UiPostHandle? _posts;
        private readonly string? _workbenchProjectPath;
        private readonly string? _workbenchSourcePath;
        private CancellationTokenSource? _workbenchPublishCancellation;
        private long _workbenchRunGeneration;
        private bool _workbenchPublishInProgress;
        private Process? _workbenchProcess;
        private UiDragDrop? _dragDrop;
        private readonly List<IDisposable> _dragSourceRegistrations = [];
        private readonly List<Button> _toolboxDragRepresentations = [];
        private DropDestination? _validatedDropDestination;
        private IDisposable? _dragTargetRegistration;
        private long _dragRevision;
        private CompiledUiDescription? _description;
        private ApplicationDocument? _document;
        private IReadOnlyList<RelativeHtmlPartialInput> _appliedHtmlPartials = [];
        private IReadOnlyDictionary<int, HtmlPartialNodeMetadata> _appliedHtmlPartialNodes = new Dictionary<int, HtmlPartialNodeMetadata>();
        private string? _pendingOpenSourcePath;
        private DesignerSourceFile.Snapshot? _pendingOpenSourceBaseline;
        private string? _sourcePath;
        private string? _lastAppliedText;
        private string? _sourceOnlyRefreshDiagnostic;
        private string? _lastSavedText;
        private DesignerSourceFile.Snapshot? _sourceFileBaseline;
        private string? _openedRelativeCssSaveBackPath;
        private string _statusMessage = "Open an HTML form to begin.";
        private string? _pendingOpenPath;
        private DesignerSourceFile.Snapshot? _pendingOpenSnapshot;
        private UiWindow? _retryClose;
        private PendingDecision _pendingDecision;
        private int _page;
        private int? _selectedNodeIndex;
        private CompiledUiDescription? _outlinedDescription;
        private bool _syncingOutline;
        private IdReplacementConfirmation? _idReplacementConfirmation;
        private bool _syncingSource;
        private bool _allowClose;
        private bool _promptVisible;
        private bool _inspectorTabSelected;
        private bool _outlineTabSelected;
        private bool _filesTabSelected;
        private bool _sourceTabSelected;
        private bool _lastCompactWork;
        private bool _applyingSplitSize;
        private bool _applyingRightSplitSize;
        private bool _applyingColumnSplitSize;
        private bool _applyingWorkspaceSplitSize;
        private double _normalPreviewHeight = 640;
        private double _normalOutlineHeight = 230;
        private double _normalToolWidth = 300;
        private double _normalPropertiesWidth = 320;
        private bool _promptControlsAttached;
        private bool _outlineEnabledBeforePrompt;
        private bool _formFilesEnabledBeforePrompt;
        private bool _cssVisible;
        private int _statusPage;
        private int _statusPageCount = 1;
        private int _statusLineCharacters = 76;
        private bool _disposed;
        private LogicalBounds _lastViewport = new(0, 0, 1180, 760);
        private UiWindow? _window;
        private DesignerResizeTrace? _resizeTrace;
        private enum LeftToolView { Toolbox, Files }
        private LeftToolView _leftToolView;

        private enum FormFileEntryKind { Folder, RootHtml, Css, Partial }
        private sealed record FormFileEntry(string Key, FormFileEntryKind Kind, string Path, string DisplayPath);

        private sealed record DesignerDragPayload(string Kind);
        private readonly record struct ToolboxAddTarget(CompiledUiDescription Model, string Kind, int Parent, int? After);
        private sealed record DropDestination(int ParentIndex, int InsertionIndex, int? ReferenceNodeIndex,
            int? ReferenceChildIndex, PreviewInsertionPosition Position, PreviewInsertionAxis Axis, bool Reverse,
            UiElement HintParent, UiElement? HintReference,
            long Revision, UiRoot ContentRoot);
        private sealed record IdReplacementConfirmation(ApplicationDocument Document, int Index, string ExistingId,
            string ReplacementId, string ClassText, string WidthText, string HeightText, string ViewportHeightText);
        private readonly record struct DropHit(int NodeIndex, bool BlocksFallback, bool RequiresDescendant);

        private enum PendingDecision { None, Open, Close }
        private sealed record DesignerCompileResult(CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> RelativeCssInputs,
            IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes,
            HtmlBindingPlan? BindingPlan = null);

        private static ColourField CreateColourField()
        {
            const string source = "<div id=\"designer-colour-root\"><gubb-colour-field id=\"designer-colour-field\"></gubb-colour-field></div>";
            const string fieldId = "designer-colour-field";
            PreparedUi? prepared = null;
            ColourField? field = null;
            try
            {
                CompiledUiDescription description = HtmlUiCompiler.Compile(source, "<designer-colour-field>", includeSourceMap: false);
                prepared = CompiledUiLoader.Prepare(description);
                UiInstance instance = prepared.Instance;
                UiElement[] authoredRootChildren = instance.Children.OfType<UiElement>().ToArray();
                field = instance.Find<ColourField>(fieldId)
                    ?? throw new InvalidDataException("The inline Designer ColourField could not be prepared.");
                if (authoredRootChildren.Length != 1 || !ReferenceEquals(authoredRootChildren[0], field) ||
                    !ReferenceEquals(field.Parent, instance) || field.Id != fieldId || field.Tag != "gubb-colour-field" || field.IsDisposed)
                    throw new InvalidDataException("The inline Designer source must prepare exactly one ordered ColourField under its authored root.");
                if (!instance.RemoveChild(field))
                    throw new InvalidDataException("The inline Designer ColourField could not be detached from its authored root.");
                if (field.Parent is not null || field.IsDisposed)
                    throw new InvalidDataException("The inline Designer ColourField remained attached or disposed after detachment.");

                ColourField detached = field;
                prepared.Dispose();
                prepared = null;
                field = null;
                return detached;
            }
            catch (Exception primaryError)
            {
                List<Exception> errors = [primaryError];
                if (field is not null)
                {
                    try { if (!field.IsDisposed) field.Dispose(); }
                    catch (Exception cleanupError) { errors.Add(cleanupError); }
                }
                if (prepared is not null)
                {
                    try { prepared.Dispose(); }
                    catch (Exception cleanupError) { errors.Add(cleanupError); }
                }
                if (errors.Count == 1) throw;
                throw new AggregateException("Creating the inline Designer ColourField failed, and cleanup also reported errors.", errors);
            }
        }

        private static DropDownList CreateCaptionStateSelector() => new(
            [new DropDownOption("None", "0"), new DropDownOption("Minimise", "1"),
                new DropDownOption("Maximise", "2"), new DropDownOption("Close", "3")], selectedIndex: 0);

        internal DesignerEditor(StartupOptions startup)
        {
            _toolboxScrollBar = new(_toolbox.ScrollViewport);
            _outlineScrollBar = new(_outline.ScrollViewport);
            _formFilesScrollBar = new(_formFiles.ScrollViewport);
            _documentIdentity = startup.DocumentIdentity;
            _projectRoot = startup.ProjectRoot;
            _project = startup.Project;
            _cssInputs = startup.CssInputs;
            _preserveSource = startup.PreserveSource;
            _knownPartialSourcePath = startup.OpenKnownPartialSource && startup.SourcePath is not null
                ? Path.GetFullPath(startup.SourcePath) : null;
            _workbenchProjectPath = startup.WorkbenchProjectPath;
            _workbenchSourcePath = startup.WorkbenchProjectPath is null ? null : startup.SourcePath;
            _sourceSessionPath = startup.DocumentIdentity is null ? null : startup.SourcePath;
            if (_workbenchProjectPath is not null)
            {
                _frameClientRequest = new LogicalBounds(0, 0, 1000, 680);
                _frameSizeLabel.Text = "1000 × 680 px client. This preview keeps the Workbench Run size.";
                _appliedFrameSettings = _appliedFrameSettings with { Title = "Project Workbench", ThemeName = "Gubb Light" };
                _appliedAppThemeStyleSheets = [SuppliedThemes.GubbLight];
                _frameThemeSelector.SelectedIndex = 0;
            }
            _frameTitleField.Text = _appliedFrameSettings.Title;
            string? startupSource = null;
            string? startupPath = null;
            bool startupSourceHasUtf8Bom = false;
            DesignerSourceFile.Snapshot? startupSourceSnapshot = null;
            if (startup.SourcePath is not null)
            {
                startupPath = _projectRoot is null
                    ? Path.GetFullPath(startup.SourcePath)
                    : RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, startup.SourcePath);
                if (PreserveSource)
                {
                    startupSourceSnapshot = ReadPreservedSource(startupPath);
                    startupSource = startupSourceSnapshot.Source;
                    startupSourceHasUtf8Bom = startupSourceSnapshot.HasUtf8Bom;
                    _preserveSourceHasUtf8Bom = startupSourceHasUtf8Bom;
                }
                else
                {
                    startupSourceSnapshot = ReadOpenSource(startupPath);
                    startupSource = startupSourceSnapshot.Source;
                    startupSourceHasUtf8Bom = startupSourceSnapshot.HasUtf8Bom;
                }
            }
            _rendering = VulkanHosting.CreateRendering();
            _preview = _rendering.CreatePreview(CreateEmptyPreviewRoot(), new LogicalBounds(0, 0, 760, 640));
            _preview.ContentDetached += PreviewContentDetached;
            _preview.ElementClicked += PreviewElementClicked;
            _outline.SelectionChanged += OutlineSelectionChanged;
            _toolbox.SetActivationHandler((_, node) =>
            {
                if (_promptVisible || PreserveSource || SourceOnly || node?.Key is not string key ||
                    !key.StartsWith("tool:", StringComparison.Ordinal) || !ReferenceEquals(FindToolboxNode(key), node)) return;
                _toolbox.SelectedNode = node;
                AddSelectedToolboxControl();
            });
            _applyPropertiesButton.Click += (_, _) => ApplyProperties();
            _applyInspectorFields.Click += (_, _) => ApplyInspectorFields();
            _numericValue.ValueChanged += (_, _) =>
            {
                if (!_syncingNumericValue) _numericValueEdited = true;
            };
            _numericValue.Editor.TextChanged += (_, _) =>
            {
                if (!_syncingNumericValue) _numericValueEdited = true;
            };
            _useProgressPercentage.Click += (_, _) =>
            {
                _numericValueEdited = true;
                ApplyProperties();
            };
            _selectionContextButton.Click += (_, _) => SelectInspectorContext(form: false);
            _formContextButton.Click += (_, _) => SelectInspectorContext(form: true);
            _editPartialSourceButton.Click += (_, _) => OpenSelectedPartialSource();
            foreach (TextBox editor in new[] { _authoredId, _authoredClasses, _inlineWidth, _inlineHeight, _viewportHeight })
                editor.TextChanged += (_, _) => _idReplacementConfirmation = null;
            _source = new TextEditor(_sourceHistory)
            {
                Highlighting = TextEditorHighlighting.FollowTheme(TextEditorLanguage.Html,
                    TextEditorHighlightingPalette.Dark),
                ShowVerticalScrollBar = true,
                ShowHorizontalScrollBar = true
            };
            _source.Id = "designer-source";
            _filesTabButton.Id = "designer-files-tab";
            _formFiles.Id = "designer-form-files-tree";
            _source.TextChanged += SourceChanged;
            _source.OperationFailed += SourceOperationFailed;
            _sourceHistory.Changed += SourceHistoryChanged;
            _undoButton.Click += (_, _) => UndoSelectedSource();
            _redoButton.Click += (_, _) => RedoSelectedSource();
            _applySourceButton.Click += (_, _) => ApplySource();
            _applyFrameSettingsButton.Click += (_, _) => ApplyFrameSettings();
            _applyInlineStyleButton.Click += (_, _) => ApplyInlineStyle();
            _toggleCssButton.Click += (_, _) => SetCssVisible(!_cssVisible);
            _discardSourceButton.Click += (_, _) => DiscardSource();
            _promptSave.Click += (_, _) => ResolvePrompt(save: true);
            _promptDiscard.Click += (_, _) => ResolvePrompt(save: false);
            _promptCancel.Click += (_, _) => CancelPrompt();
            _statusPrevious.Click += (_, _) => PageStatus(-1);
            _statusNext.Click += (_, _) => PageStatus(1);
            _toolboxSearch.TextChanged += (_, _) => RefreshToolbox();
            _toolbox.SelectionChanged += (_, _) =>
            {
                if (!_rebuildingToolbox) RefreshAddPresentation();
            };
            _toolbox.ExpansionChanged += (_, args) =>
            {
                if (!_rebuildingToolbox && !_toolboxFilterActive && args.Node.Key is string key && key.StartsWith("group:", StringComparison.Ordinal))
                    _toolboxExpansion[key[6..]] = args.IsExpanded;
            };
            _formFiles.SelectionChanged += (_, args) =>
            {
                if (_promptVisible || _rebuildingFormFiles) return;
                if (args.NewNode is { } node && _formFileEntries.TryGetValue(node, out FormFileEntry? entry))
                {
                    if (entry.Kind == FormFileEntryKind.RootHtml)
                    {
                        SelectSourceFile("html");
                        SelectWorkPane(source: true);
                    }
                    else if (entry.Kind == FormFileEntryKind.Css)
                    {
                        SelectSourceFile(entry.Path);
                        SelectWorkPane(source: true);
                    }
                }
            };
            _formFiles.ExpansionChanged += (_, args) =>
            {
                if (!_rebuildingFormFiles && args.Node.Key is string key)
                    _formFilesExpansion[key] = args.IsExpanded;
            };
            _formFiles.SetActivationHandler((_, node) => ActivateFormFile(node));
            _path.Text = Path.Combine(AppContext.BaseDirectory, "designer-form.html");
            _framePreview.Id = "designer-frame-preview";
            _frameModeSelector.Id = "designer-frame-mode";
            _frameThemeSelector.Id = "designer-frame-theme";
            _frameActiveSelector.Id = "designer-frame-active";
            _frameHoverSelector.Id = "designer-frame-hover";
            _framePressSelector.Id = "designer-frame-pressed";
            _frameTitleField.Id = "designer-frame-title";
            _appThemeCssPathField.Id = "designer-app-theme-css";
            _frameCssPathField.Id = "designer-frame-css";
            _frameModeNote.Id = "designer-frame-mode-note";
            _applyFrameSettingsButton.Id = "designer-frame-apply";
            _selectionContextButton.Id = "designer-inspector-selection";
            _formContextButton.Id = "designer-inspector-form";
            _toolSurface.Id = "designer-tools-panel";
            _toolScroll.Id = "designer-tools-scroll";
            _toolboxScrollBar.Id = "designer-toolbox-scrollbar";
            _outlineSurface.Id = "designer-document-panel";
            _outlineScroll.Id = "designer-document-scroll";
            _outlineScrollBar.Id = "designer-document-scrollbar";
            _inspectorSurface.Id = "designer-properties-panel";
            _inspectorScroll.Id = "designer-properties-scroll";
            _toolboxTabButton.Id = "designer-toolbox-tab";
            _outlineTabButton.Id = "designer-document-tab";
            _inspectorTabButton.Id = "designer-properties-tab";
            _previewTabButton.Id = "designer-preview-tab";
            _sourceTabButton.Id = "designer-source-tab";
            _columnSplit.Id = "designer-tools-split";
            _columnSplit.Divider.Id = "designer-tools-divider";
            _workspaceSplit.Id = "designer-properties-split";
            _workspaceSplit.Divider.Id = "designer-properties-divider";
            _workSplit.Id = "designer-preview-source-split";
            _workSplit.Divider.Id = "designer-preview-source-divider";
            _rightSplit.Id = "designer-document-properties-split";
            _rightSplit.Divider.Id = "designer-document-properties-divider";
            _toolboxSearch.Id = "designer-toolbox-search";
            _toolbox.Id = "designer-toolbox-tree";
            _outline.Id = "designer-document-tree";
            _idLabel.Id = "designer-property-id-label";
            _authoredId.Id = "designer-property-id";
            _classesLabel.Id = "designer-property-classes-label";
            _authoredClasses.Id = "designer-property-classes";
            _controlTypeLabel.Id = "designer-property-control-type-label";
            _controlType.Id = "designer-property-control-type";
            _textLabel.Id = "designer-property-text-label";
            _text.Id = "designer-property-text";
            _colourLabel.Id = "designer-property-colour-label";
            _colour.Editor.Id = "designer-property-colour";
            _widthLabel.Id = "designer-property-width-label";
            _inlineWidth.Id = "designer-property-width";
            _heightLabel.Id = "designer-property-height-label";
            _inlineHeight.Id = "designer-property-height";
            _viewportHeightLabel.Id = "designer-property-viewport-height-label";
            _viewportHeight.Id = "designer-property-viewport-height";
            _dimensionHelp.Id = "designer-property-dimension-help";
            _measuredSize.Id = "designer-property-measured-size";
            _propertyAvailability.Id = "designer-property-availability";
            _identitySection.Id = "designer-property-identity-section";
            _contentSection.Id = "designer-property-content-section";
            _layoutSection.Id = "designer-property-layout-section";
            _appearanceSection.Id = "designer-property-appearance-section";
            _valueHeading.Id = "designer-property-value-label";
            _checkedValue.Id = "designer-property-checked";
            _numericValueHost.Id = "designer-property-number-host";
            _numericValue.Id = "designer-property-number";
            _useProgressPercentage.Id = "designer-use-progress-percentage";
            _applyInspectorFields.Id = "designer-property-apply-fields";
            _applyPropertiesButton.Id = "designer-property-apply-content";
            _toolboxTabButton.Click += (_, _) => SelectLeftToolView(LeftToolView.Toolbox);
            _filesTabButton.Click += (_, _) => SelectLeftToolView(LeftToolView.Files);
            _outlineTabButton.Click += (_, _) => SelectPanel(LeftToolView.Toolbox, outline: true, properties: false);
            _inspectorTabButton.Click += (_, _) => SelectPanel(LeftToolView.Toolbox, outline: false, properties: true);
            _previewTabButton.Click += (_, _) => SelectWorkPane(source: false);
            _sourceTabButton.Click += (_, _) => SelectWorkPane(source: true);
            Button open = AddButton("Open", (_, _) => Open());
            Button save = AddButton("Save", (_, _) => Save());
            save.Id = "designer-save";
            _applySourceButton.Id = "designer-apply";
            _runButton.Click += (_, _) => RunDocument();
            _runButton.Id = "designer-run";
            _statusLines[0].Id = "designer-status";
            Button run = _runButton;
            Button clearColor = AddButton("Clear colour", (_, _) => ClearColour());
            Button add = AddButton("Add", (_, _) => AddSelectedToolboxControl());
            clearColor.Id = "designer-property-clear-colour";
            add.Id = "designer-toolbox-add";
            Button remove = AddButton("Remove", (_, _) => Remove());
            Button up = AddButton("Up", (_, _) => Move(-1));
            Button down = AddButton("Down", (_, _) => Move(1));
            Button previous = AddButton("Previous", (_, _) => Page(-1));
            Button next = AddButton("Next", (_, _) => Page(1));
            Button parent = AddButton("Parent", (_, _) => SelectParent());
            foreach (UiElement pane in new[] { _columnSplit.FirstPane, _columnSplit.SecondPane,
                         _workspaceSplit.FirstPane, _workspaceSplit.SecondPane,
                         _workSplit.FirstPane, _workSplit.SecondPane,
                         _rightSplit.FirstPane, _rightSplit.SecondPane })
            {
                pane.Tag = "div";
                pane.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
                pane.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
                pane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
                pane.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
                pane.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            }
            _toolSurface.AddClass("designer-surface");
            _inspectorSurface.AddClass("designer-surface");
            _outlineSurface.AddClass("designer-surface");
            _preview.AddClass("designer-preview");
            _previewCanvasHost.AddClass("designer-preview-canvas-host");
            _previewCanvasScroll.AddClass("designer-preview-scroll");
            _previewCanvas.AddClass("designer-preview-canvas");
            _frameSettingsCanvas.AddClass("designer-form-settings");
            foreach (Label heading in new[] { _sourceHeading, _previewHeading, _filesHeading, _outlineHeading, _propertiesHeading, _frameSettingsHeading }) heading.AddClass("designer-heading");
            foreach (Label label in new[] { _identitySection, _contentSection, _layoutSection, _appearanceSection }) label.AddClass("designer-section");
            foreach (Label label in new[] { _valueHeading, _rangeUpperHeading, _rangeDomain, _controlTypeLabel, _controlType, _idLabel, _classesLabel, _textLabel, _colourLabel, _widthLabel, _heightLabel, _dimensionHelp, _measuredSize, _propertyAvailability, _inlineStyleHeading, _inlineStyleNote }) label.AddClass("designer-label");
            _activeFileBreadcrumb.AddClass("designer-file-breadcrumb");
            _saveScopeHint.AddClass("designer-file-save-scope");
            _selection.AddClass("designer-selection");
            _chrome.AddClass("gubb-surface");
            _colour.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            _colour.Editor.Placeholder = "Inline colour";
            _valueHeading.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _checkedValue.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _numericValueHost.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _useProgressPercentage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _viewportHeightLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _viewportHeight.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _inlineStyleNote.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            foreach (Label label in _statusLines) label.AddClass("designer-status");
            _addTargetHint.AddClass("designer-target-hint");
            _toolbox.AddClass("designer-tree");
            _toolbox.AddClass("designer-toolbox");
            _outline.AddClass("designer-tree");
            _formFiles.AddClass("designer-tree");
            _formFiles.AddClass("designer-form-files-tree");
            foreach (UiElement field in new UiElement[] { _path, _text, _checkedValue, _numericValue, _rangeUpperValue,
                         _authoredId, _authoredClasses, _inlineWidth, _inlineHeight, _viewportHeight, _source, _inlineStyle, _colour.Editor })
                field.AddClass("designer-field");
            foreach (Control field in new Control[] { _frameTitleField, _appThemeCssPathField, _frameCssPathField })
                field.AddClass("designer-field");
            _frameModeNote.AddClass("designer-form-note");
            foreach (Label label in new[] { _frameSizeLabel, _frameTitleLabel, _frameModeLabel, _frameThemeLabel,
                         _frameActiveLabel, _frameHoverLabel, _framePressLabel, _appThemeCssLabel, _frameCssLabel })
                label.AddClass("designer-form-label");
            _selectionContextButton.AddClass("designer-tab");
            _formContextButton.AddClass("designer-tab");
            foreach (SplitContainer split in new[] { _columnSplit, _workspaceSplit, _workSplit, _rightSplit })
                split.Divider.AddClass("designer-splitter");
            foreach (Button tab in new[] { _toolboxTabButton, _filesTabButton, _outlineTabButton,
                         _inspectorTabButton, _previewTabButton, _sourceTabButton })
                tab.AddClass("designer-tab");

            _chrome.AddChild(_columnSplitHost);
            _columnSplitHost.AddChild(_columnSplit);
            _columnSplit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            _columnSplit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _columnSplit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _columnSplit.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _columnSplit.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _columnSplit.FirstPane.AddChild(_toolSurface);
            _columnSplit.SecondPane.AddChild(_workspaceSplitHost);
            _workspaceSplitHost.AddChild(_workspaceSplit);
            _workspaceSplitHost.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            _workspaceSplitHost.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _workspaceSplitHost.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _workspaceSplitHost.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _workspaceSplitHost.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _workspaceSplit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            _workspaceSplit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _workspaceSplit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _workspaceSplit.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _workspaceSplit.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _workspaceSplit.FirstPane.AddChild(_workSplitHost);
            _workspaceSplit.SecondPane.AddChild(_rightSplitHost);
            _rightSplitHost.AddChild(_rightSplit);
            _rightSplit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            _rightSplit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _rightSplit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _rightSplit.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _rightSplit.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _workSplitHost.AddChild(_workSplit);
            _workSplit.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            _workSplit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _workSplit.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _workSplit.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _workSplit.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _toolScrollHost.AddChild(_toolScroll);
            _toolScrollHost.AddChild(_toolboxScrollBar);
            _toolScrollHost.AddChild(_formFilesScrollBar);
            _previewCanvasHost.AddChild(_previewCanvasScroll);
            _previewCanvasScroll.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _previewCanvasScroll.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            _previewCanvasScroll.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _previewCanvasScroll.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            _rightSplit.FirstPane.AddChild(_outlineSurface);
            _outlineSurface.AddChild(_outlineHeading);
            _outlineSurface.AddChild(_outlineScrollHost);
            _outlineScrollHost.AddChild(_outlineScroll);
            _outlineScrollHost.AddChild(_outlineScrollBar);
            _rightSplit.SecondPane.AddChild(_inspectorSurface);
            _inspectorSurface.AddChild(_propertiesHeading);
            _inspectorSurface.AddChild(_selectionContextButton);
            _inspectorSurface.AddChild(_formContextButton);
            _inspectorSurface.AddChild(_inspectorScrollHost);
            _inspectorScrollHost.AddChild(_inspectorScroll);
            _toolSurface.AddChild(_filesHeading);
            _toolSurface.AddChild(_toolScrollHost);
            foreach (ScrollPanel scroll in new[] { _toolScroll, _outlineScroll, _inspectorScroll })
            {
                scroll.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
                scroll.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
                scroll.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
                scroll.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            }
            _toolScroll.Content.AddChild(_toolCanvas);
            _outlineScroll.Content.AddChild(_outlineCanvas);
            _inspectorScroll.Content.AddChild(_inspectorCanvas);
            _frameSettingsCanvas.Id = "designer-frame-settings-canvas";
            _previewCanvasScroll.Content.AddChild(_previewCanvas);
            _numericValueHost.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            _numericValueHost.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _numericValue.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _numericValue.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _numericValueHost.AddChild(_numericValue);
            _rangeUpperValueHost.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _rangeUpperValueHost.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _rangeUpperValue.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _rangeUpperValue.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            _rangeUpperValueHost.AddChild(_rangeUpperValue);
            _chromeControls.Add(_propertiesHeading);
            _chromeControls.Add(_selectionContextButton);
            _chromeControls.Add(_formContextButton);
            _inspectorCanvas.AddChild(_selectionInspectorCanvas);
            _inspectorCanvas.AddChild(_frameSettingsCanvas);
            foreach (Label label in new[] { _identitySection, _contentSection, _layoutSection, _appearanceSection,
                         _controlTypeLabel, _controlType, _idLabel, _classesLabel, _textLabel, _colourLabel,
                         _widthLabel, _heightLabel, _viewportHeightLabel, _dimensionHelp, _measuredSize, _propertyAvailability })
            { _selectionInspectorCanvas.AddChild(label); _chromeControls.Add(label); }
            _selectionInspectorCanvas.AddChild(_selection); _chromeControls.Add(_selection);
            _selectionInspectorCanvas.AddChild(_editPartialSourceButton); _chromeControls.Add(_editPartialSourceButton);
            _selectionInspectorCanvas.AddChild(_text); _chromeControls.Add(_text);
            _selectionInspectorCanvas.AddChild(_valueHeading); _chromeControls.Add(_valueHeading);
            _selectionInspectorCanvas.AddChild(_checkedValue); _chromeControls.Add(_checkedValue);
            _selectionInspectorCanvas.AddChild(_numericValueHost); _chromeControls.Add(_numericValueHost); _chromeControls.Add(_numericValue);
            _selectionInspectorCanvas.AddChild(_useProgressPercentage); _chromeControls.Add(_useProgressPercentage);
            _selectionInspectorCanvas.AddChild(_rangeUpperHeading); _chromeControls.Add(_rangeUpperHeading);
            _selectionInspectorCanvas.AddChild(_rangeDomain); _chromeControls.Add(_rangeDomain);
            _selectionInspectorCanvas.AddChild(_rangeUpperValueHost); _chromeControls.Add(_rangeUpperValueHost); _chromeControls.Add(_rangeUpperValue);
            _selectionInspectorCanvas.AddChild(_colour); _chromeControls.Add(_colour.Editor); _chromeControls.Add(_colour.Swatch);
            foreach (Control control in new Control[]
                { _applyPropertiesButton, clearColor, _authoredId, _authoredClasses, _inlineWidth, _inlineHeight, _viewportHeight, _applyInspectorFields })
            { _selectionInspectorCanvas.AddChild(control); _chromeControls.Add(control); }
            _frameSettingsCanvas.AddChild(_frameSettingsHeading);
            foreach (Label label in new[] { _frameSizeLabel, _frameTitleLabel, _frameModeLabel, _frameThemeLabel,
                         _frameActiveLabel, _frameHoverLabel, _framePressLabel, _appThemeCssLabel, _frameCssLabel })
            { _frameSettingsCanvas.AddChild(label); _chromeControls.Add(label); }
            _chromeControls.Add(_outlineHeading);
            _chromeControls.Add(_toolboxScrollBar);
            _chromeControls.Add(_formFilesScrollBar);
            _chromeControls.Add(_outlineScrollBar);
            _outlineCanvas.AddChild(_outline);
            _workSplit.SecondPane.AddChild(_inlineStyleHeading); _chromeControls.Add(_inlineStyleHeading);
            _workSplit.SecondPane.AddChild(_inlineStyleNote); _chromeControls.Add(_inlineStyleNote);
            _workSplit.SecondPane.AddChild(_sourceHeading); _chromeControls.Add(_sourceHeading);
            _workSplit.FirstPane.AddChild(_previewHeading); _chromeControls.Add(_previewHeading);
            _workSplit.FirstPane.AddChild(_previewCanvasHost); _chromeControls.Add(_previewCanvasHost);
            foreach (UiElement control in new UiElement[] { _frameModeSelector, _frameThemeSelector,
                         _frameActiveSelector, _frameHoverSelector, _framePressSelector, _frameTitleField,
                         _appThemeCssPathField, _frameCssPathField, _applyFrameSettingsButton, _frameModeNote })
            { _frameSettingsCanvas.AddChild(control); _chromeControls.Add(control); }
            foreach (Button tab in new[] { _toolboxTabButton, _filesTabButton, _outlineTabButton,
                         _inspectorTabButton, _previewTabButton, _sourceTabButton })
            { _chrome.AddChild(tab); _chromeControls.Add(tab); }
            _workSplit.SecondPane.AddChild(_source); _chromeControls.Add(_source);
            _workSplit.SecondPane.AddChild(_inlineStyle); _chromeControls.Add(_inlineStyle);
            _chrome.AddChild(_path); _chromeControls.Add(_path);
            _workSplit.SecondPane.AddChild(_undoButton); _chromeControls.Add(_undoButton);
            _workSplit.SecondPane.AddChild(_redoButton); _chromeControls.Add(_redoButton);
            _workSplit.SecondPane.AddChild(_applySourceButton); _chromeControls.Add(_applySourceButton);
            _workSplit.SecondPane.AddChild(_applyInlineStyleButton); _chromeControls.Add(_applyInlineStyleButton);
            _workSplit.SecondPane.AddChild(_discardSourceButton); _chromeControls.Add(_discardSourceButton);
            foreach (var label in _statusLines) { _chrome.AddChild(label); _chromeControls.Add(label); }
            _chrome.AddChild(_statusPrevious); _chromeControls.Add(_statusPrevious);
            _chrome.AddChild(_statusNext); _chromeControls.Add(_statusNext);
            foreach (Control control in new Control[] { open, save, run, _toggleCssButton })
            { _chrome.AddChild(control); _chromeControls.Add(control); }
            foreach (Control control in new Control[] { remove, up, down, previous, next, parent })
            { _selectionInspectorCanvas.AddChild(control); _chromeControls.Add(control); }
            _toolCanvas.AddChild(_toolboxSearch); _chromeControls.Add(_toolboxSearch);
            _chromeControls.Add(_filesHeading);
            _toolCanvas.AddChild(_activeFileBreadcrumb); _chromeControls.Add(_activeFileBreadcrumb);
            _toolCanvas.AddChild(_saveScopeHint); _chromeControls.Add(_saveScopeHint);
            _toolCanvas.AddChild(_formFiles);
            _toolCanvas.AddChild(_addTargetHint); _chromeControls.Add(_addTargetHint);
            _toolCanvas.AddChild(_toolbox);
            _toolCanvas.AddChild(add); _chromeControls.Add(add);
            _sourceLabelDragButton.LocalStyle.Set(StyleProperties.FontSize, 12d);
            _toolCanvas.AddChild(_sourceLabelDragButton); _chromeControls.Add(_sourceLabelDragButton);
            foreach (var group in ToolboxGroups) _toolboxExpansion[group.Key] = true;
            RefreshToolbox();
            RefreshSourceLabelDrag();
            _previewCanvas.AddChild(_framePreview); _chromeControls.Add(_framePreview);
            _previewCanvas.AddChild(_preview); _chromeControls.Add(_preview);
            _workSplit.PreferredFirstSizeChanged += (_, args) =>
            {
                if (!_applyingSplitSize && !_lastCompactWork)
                {
                    using var trace = ResizeTrace("designer.split.work");
                    _normalPreviewHeight = args.NewValue;
                    if (_window is not null) ApplyLayout(_lastViewport);
                }
            };
            _rightSplit.PreferredFirstSizeChanged += (_, args) =>
            {
                if (!_applyingRightSplitSize && !_lastCompactWork && _lastViewport.Width >= 1000)
                {
                    using var trace = ResizeTrace("designer.split.right");
                    _normalOutlineHeight = args.NewValue;
                    if (_window is not null) ApplyLayout(_lastViewport);
                }
            };
            _columnSplit.PreferredFirstSizeChanged += (_, args) =>
            {
                if (!_applyingColumnSplitSize && !_lastCompactWork && _lastViewport.Width >= 1000)
                {
                    using var trace = ResizeTrace("designer.split.column");
                    _normalToolWidth = args.NewValue;
                    if (_window is not null) ApplyLayout(_lastViewport);
                }
            };
            _workspaceSplit.PreferredFirstSizeChanged += (_, args) =>
            {
                if (!_applyingWorkspaceSplitSize && !_lastCompactWork && _lastViewport.Width >= 1000)
                {
                    using var trace = ResizeTrace("designer.split.workspace");
                    double workspaceWidth = Math.Max(1, _lastViewport.Width - 24 - _normalToolWidth - 8);
                    _normalPropertiesWidth = Math.Max(280, workspaceWidth - args.NewValue - 8);
                    if (_window is not null) ApplyLayout(_lastViewport);
                }
            };
            ApplyChromeStyling();
            ApplyLayout(_lastViewport);
            if (SourceOnly) SetSourceOnlyControls();
            else if (PreserveSource) SetPreserveSourceControls();
            if (_cssInputs.Count > 0)
                _inlineStyleHeading.Text = "Edit linked CSS externally (raw declarations), then Apply HTML";
            if (startupSource is not null)
            {
                string opened = $"Opened {Path.GetFileName(startupPath)}.";
                LoadSource(startupSource, startupPath!, opened,
                    clearHistory: true, sourceHasUtf8Bom: startupSourceHasUtf8Bom,
                    sourceSnapshot: startupSourceSnapshot);
                return;
            }
            string starter = Path.Combine(AppContext.BaseDirectory, "starter-form.html");
            if (File.Exists(starter))
            {
                _path.Text = Path.Combine(AppContext.BaseDirectory, "designer-form.html");
                try
                {
                    string source = File.ReadAllText(starter);
                    _sourcePath = Path.GetFullPath(_path.Text);
                    _lastSavedText = null;
                    LoadSource(source, _sourcePath, "Starter form loaded. Save writes the current source.", clearHistory: true, sourceIsSaved: false);
                }
                catch (Exception error) { SetStatus(error.Message); }
            }
            else SetStatus("Open an HTML form to begin.");
        }

        private void SetSourceOnlyControls()
        {
            _inlineStyleHeading.Text = "Authored inline CSS (raw declarations) · view only";
            _previewHeading.Text = "Preview · source-only";
            _path.IsEnabled = !CatalogueMode;
            _text.IsEnabled = false;
            _checkedValue.IsEnabled = false;
            _numericValue.IsEnabled = false;
            _colour.IsEnabled = false;
            _colour.Editor.IsEnabled = false;
            _colour.Swatch.IsEnabled = false;
            _inlineStyle.IsEnabled = false;
            _applyInlineStyleButton.IsEnabled = false;
            _toolboxSearch.IsEnabled = false;
            _toolbox.IsEnabled = false;
            _applyPropertiesButton.IsEnabled = false;
            foreach (string caption in new[] { "Run", "Clear colour", "Remove", "Up", "Down" })
                FindButton(caption).IsEnabled = false;
            _sourceLabelDragButton.IsEnabled = false;
        }

        private void RefreshRelativeCssModeControls()
        {
            RefreshWorkbenchRunAvailability();
            RefreshAddPresentation();
            if (_relativeCssControlsApplied == SourceOnly) return;
            _relativeCssControlsApplied = SourceOnly;
            if (SourceOnly)
            {
                SetSourceOnlyControls();
                RefreshWorkbenchRunAvailability();
                _inlineStyleHeading.Text = "Edit linked CSS (raw declarations), then Apply";
                ApplyLayout(_lastViewport);
                return;
            }

            _path.IsEnabled = true;
            _inlineStyleHeading.Text = "Authored inline CSS (raw declarations)";
            _colour.IsEnabled = true;
            _colour.Editor.IsEnabled = true;
            _colour.Swatch.IsEnabled = true;
            bool canEditSelectedInlineStyle = _inlineStyle.IsEnabled;
            _applyInlineStyleButton.IsEnabled = _cssInputs.Count == 0 && canEditSelectedInlineStyle;
            _toolboxSearch.IsEnabled = !PreserveSource;
            _toolbox.IsEnabled = !PreserveSource;
            _applyPropertiesButton.IsEnabled = true;
            foreach (string caption in new[] { "Run", "Clear colour", "Remove", "Up", "Down" })
                FindButton(caption).IsEnabled = true;
            RefreshSourceLabelDrag();
            ApplyLayout(_lastViewport);
        }

        private void RefreshWorkbenchRunAvailability()
        {
            if (_workbenchProjectPath is null) return;
            _runButton.IsEnabled = !_promptVisible && !_workbenchPublishInProgress && _workbenchProcess is null && !CatalogueMode && !PreserveSource && !RequiresBuiltApp(_description);
        }

        private void SetPreserveSourceControls()
        {
            _inlineStyleHeading.Text = "Authored inline CSS (raw declarations) · view only";
            _path.IsEnabled = !CatalogueMode;
            _text.IsEnabled = false;
            _checkedValue.IsEnabled = false;
            _numericValue.IsEnabled = false;
            _colour.IsEnabled = false;
            _colour.Editor.IsEnabled = false;
            _colour.Swatch.IsEnabled = false;
            _inlineStyle.IsEnabled = false;
            _applyInlineStyleButton.IsEnabled = false;
            _toolboxSearch.IsEnabled = false;
            _toolbox.IsEnabled = false;
            foreach (string caption in new[] { "Run", "Clear colour", "Remove" })
                FindButton(caption).IsEnabled = false;
            _applyPropertiesButton.IsEnabled = false;
            FindButton("Up").IsEnabled = false;
            FindButton("Down").IsEnabled = false;
            RefreshSourceLabelDrag();
        }

        private static string SourceOnlyStatus(string message) =>
            $"{message} Source-only: edit HTML and linked CSS, then Apply and Save. Visual editing is disabled.";

        private static string PreserveSourceStatus(string message) =>
            $"{message} Preserve-source: raw HTML stays in the editor; visual edits are limited to Label/Button captions, toolbar Button order, and dragging Label onto the trailing half of a Label in an ordinary div.";

        private string SourceLoadedStatus(string message) => SourceOnly ? SourceOnlyStatus(message) :
            PreserveSource ? PreserveSourceStatus(message) : message;

        internal int Run()
        {
            using UiContext context = CreateHostContext(_rendering);
            string? tracePath = Environment.GetEnvironmentVariable("GUBB_DESIGNER_RESIZE_LOG");
            bool traceEnabled = !string.IsNullOrWhiteSpace(tracePath);
            UiWindow window = context.OpenWindow(UiContent.Automatic(_chrome),
                new UiWindowOptions(traceEnabled ? "Gubb Designer [resize timing - bounds fix]" : "Gubb Designer", 1180, 760));
            _window = window;
            window.GeometryChanged += WindowGeometryChanged;
            IDisposable? resizeHotkey = null;
            try
            {
                if (traceEnabled)
                {
                    _resizeTrace = new DesignerResizeTrace(Path.GetFullPath(tracePath!), window);
                    resizeHotkey = Hotkeys.Register(window, new KeyChord(Hotkey.F8), ToggleResizeTrace);
                    SetStatus("Resize timing capture is available; press F8 to start or stop it.");
                }
                _formFileIcons = new DesignerFileIconAttachment(window);
                RefreshFormFiles();
                if (window.Geometry is { } geometry) ApplyLayout(geometry.ContentBounds);
                _dragDrop = window.DragDrop;
                _dragTargetRegistration = _dragDrop.RegisterTarget(_preview, CanAcceptPreviewDrop, TryAppendDraggedControl, PreviewDropFeedback);
                RegisterDragSourceIfReady();
                _posts = window.Posts;
                window.CloseRequested += HandleCloseRequest;
                window.UndoRequested += (_, _) => UndoSelectedSource();
                window.RedoRequested += (_, _) => RedoSelectedSource();
                using var testing = GubbTestHost.ConnectIfRequested(window);
                context.Run();
            }
            finally
            {
                try { _resizeTrace?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine($"Designer resize trace could not be finalised: {error}"); }
                _resizeTrace = null;
                resizeHotkey?.Dispose();
                window.GeometryChanged -= WindowGeometryChanged;
                unchecked { _formFilesGeneration++; }
                _window = null;
            }
            return 0;
        }

        private void ToggleResizeTrace()
        {
            DesignerResizeTrace? trace = _resizeTrace;
            UiWindow? window = _window;
            if (trace is null || window is null) return;
            try
            {
                if (!trace.IsRecording)
                {
                    SetStatus("Resize timing capture started; press F8 to stop and write the log.");
                    trace.Start(window);
                    return;
                }
                string path = trace.StopAndWrite();
                Console.WriteLine($"Designer resize timing written: {path}");
                SetStatus($"Resize timing log written: {path}");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Designer resize timing failed: {error}");
                SetStatus($"Resize timing failed: {error.Message}");
            }
        }

        private UiBenchmarkTrace.Scope ResizeTrace(string phase) => _resizeTrace?.Begin(phase) ?? default;

        private void WindowGeometryChanged(object? sender, EventArgs args)
        {
            if (_window?.Geometry is { } geometry) ApplyLayout(geometry.ContentBounds);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelWorkbenchPublish();
            _source.TextChanged -= SourceChanged;
            _source.OperationFailed -= SourceOperationFailed;
            _sourceHistory.Changed -= SourceHistoryChanged;
            foreach (RelativeCssFile file in _relativeCssSession.Files)
            {
                file.Editor.TextChanged -= RelativeCssTextChanged;
                file.History.Changed -= SourceHistoryChanged;
            }
            Exception? error = null;
            try { RetireDragSource(); } catch (Exception caught) { error = caught; }
            unchecked { _formFilesGeneration++; }
            try { _formFileIcons?.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            _formFileIcons = null;
            _preview.ElementClicked -= PreviewElementClicked;
            _outline.SelectionChanged -= OutlineSelectionChanged;
            try { _sourceLabelDragRepresentation.Dispose(); }
            catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            try { _dragTargetRegistration?.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            _dragTargetRegistration = null;
            _dragDrop = null;
            try { _preview.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            try { _chrome.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            if (!_promptControlsAttached)
            {
                try { _promptMessage.Dispose(); _promptSave.Dispose(); _promptDiscard.Dispose(); _promptCancel.Dispose(); }
                catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            }
            if (error is not null) throw error;
        }

        private static void Place(UiElement control, double x, double y, double width, double height)
        {
            LocalStyle style = control.LocalStyle;
            SetIfChanged(style, LayoutProperties.Position, PositionMode.Absolute);
            SetIfChanged(style, LayoutProperties.Left, LayoutInset.Pixels(x));
            SetIfChanged(style, LayoutProperties.Top, LayoutInset.Pixels(y));
            SetIfChanged(style, LayoutProperties.Right, LayoutInset.Auto);
            SetIfChanged(style, LayoutProperties.Bottom, LayoutInset.Auto);
            SetIfChanged(style, LayoutProperties.Width, LayoutLength.Pixels(width));
            SetIfChanged(style, LayoutProperties.Height, LayoutLength.Pixels(height));
            SetIfChanged(style, LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            SetIfChanged(style, LayoutProperties.MarginLeft, 0d); SetIfChanged(style, LayoutProperties.MarginRight, 0d);
            SetIfChanged(style, LayoutProperties.MarginTop, 0d); SetIfChanged(style, LayoutProperties.MarginBottom, 0d);
            SetIfChanged(style, LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            SetIfChanged(style, LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            if (control is Button && height <= 24)
            {
                SetIfChanged(style, LayoutProperties.PaddingLeft, 0d); SetIfChanged(style, LayoutProperties.PaddingRight, 0d);
                SetIfChanged(style, LayoutProperties.PaddingTop, 0d); SetIfChanged(style, LayoutProperties.PaddingBottom, 0d);
            }
        }

        private static void SetIfChanged<T>(LocalStyle style, StyleProperty<T> property, T value)
        {
            if (!style.TryGet(property, out T current) || !EqualityComparer<T>.Default.Equals(current, value))
                style.Set(property, value);
        }

        private static void SetPreferredFirstSizeIfChanged(SplitContainer split, double value)
        {
            if (Math.Abs(split.PreferredFirstSize - value) > 1e-6)
                split.PreferredFirstSize = value;
        }

        private static void SetDividerThicknessIfVisible(SplitContainer split, double thickness)
        {
            if (thickness > 0)
            {
                if (Math.Abs(split.DividerThickness - thickness) > 1e-6)
                    split.DividerThickness = thickness;
                SetIfChanged(split.Divider.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
            }
            else
                SetIfChanged(split.Divider.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
        }

        private FramePreparationKey FrameKey(DesignerFrameSettings settings, StyleSheet[] appThemeStyleSheets,
            StyleSheet[]? frameStyleSheets) => new(settings.Mode, appThemeStyleSheets, frameStyleSheets,
                _frameClientRequest, _window?.Geometry?.Scale ?? 1, settings.Title, settings.Active,
                settings.HoveredButton, settings.PressedButton);

        private void RememberPublishedFrame(FramePreparationKey key) => _publishedFrameKey = key;

        private void ApplyLayout(LogicalBounds viewport)
        {
            using var trace = ResizeTrace("designer.layout.apply");
            const double compactColumnWidth = 1000;
            _lastViewport = viewport;
            double w = Math.Max(1, viewport.Width), h = Math.Max(1, viewport.Height);
            int statusLineCharacters = Math.Max(12, (int)((w - 184) / 8));
            if (_statusLineCharacters != statusLineCharacters)
            {
                _statusLineCharacters = statusLineCharacters;
                RefreshStatusLines();
            }
            string frameModeNote = _appliedFrameSettings.Mode switch
            {
                UiFrameMode.Native => "Native mode: this preview is client-only; Run opens the OS frame.",
                UiFrameMode.Frameless => "Frameless mode: the preview and Run have no frame insets.",
                _ => "Gubb-drawn mode: caption artwork is shown for inspection; it does not perform window actions."
            };
            if (_frameModeNote.Text != frameModeNote) _frameModeNote.Text = frameModeNote;
            double commandWidth = 62 + 6 + 62 + 6 + 62 + 6 + 88;
            double pathWidth = Math.Max(80, w - commandWidth - 44);
            Place(_path, 12, 10, pathWidth, 32);
            double buttonX = 20 + pathWidth;
            Place(FindButton("Open"), buttonX, 10, 62, 32);
            Place(FindButton("Save"), buttonX + 68, 10, 62, 32);
            Place(FindButton("Run"), buttonX + 136, 10, 62, 32);
            Place(_toggleCssButton, buttonX + 204, 10, 88, 32);

            double top = _promptVisible ? 88 : 52;
            if (_promptVisible)
            {
                Place(_promptMessage, 12, 48, w - 350, 30);
                Place(_promptSave, w - 330, 48, 70, 30);
                Place(_promptDiscard, w - 254, 48, 82, 30);
                Place(_promptCancel, w - 166, 48, 78, 30);
            }
            double bottom = Math.Max(top + 80, h - 76);
            bool compactColumns = w < compactColumnWidth;
            bool compactWork = w < 780 || h < 440;
            _lastCompactWork = compactWork;
            double panelTabHeight = 32;
            double workTabHeight = compactWork ? 32 : 0;
            double workTop = top + panelTabHeight + workTabHeight;
            double panelHeight = Math.Max(1, bottom - workTop);
            bool showToolColumn = !compactColumns || (!_outlineTabSelected && !_inspectorTabSelected);
            bool showRightPanels = !compactColumns || _outlineTabSelected || _inspectorTabSelected;
            double outerWidth = Math.Max(1, w - 24);
            double toolWidth = showToolColumn
                ? compactColumns ? Math.Clamp(w * .32, 180, 238) : Math.Clamp(_normalToolWidth, 260, 380)
                : 0;
            double columnDivider = showToolColumn ? 8 : 0;
            double workspaceWidth = Math.Max(1, outerWidth - toolWidth - columnDivider);
            double propertiesWidth = showRightPanels
                ? compactColumns ? Math.Clamp(w * .34, 190, 250) : Math.Clamp(_normalPropertiesWidth, 280, 380)
                : 0;
            double workspaceDivider = showRightPanels ? 8 : 0;
            double centreWidth = Math.Max(120, workspaceWidth - propertiesWidth - workspaceDivider);

            foreach (Button tab in new[] { _toolboxTabButton, _filesTabButton })
                SetIfChanged(tab.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
            foreach (Button tab in new[] { _outlineTabButton, _inspectorTabButton })
                SetIfChanged(tab.LocalStyle, LayoutProperties.Display, compactColumns ? LayoutDisplay.Block : LayoutDisplay.None);
            foreach (Button tab in new[] { _previewTabButton, _sourceTabButton })
                SetIfChanged(tab.LocalStyle, LayoutProperties.Display, compactWork ? LayoutDisplay.Block : LayoutDisplay.None);
            Place(_toolboxTabButton, 12, top, 82, 28);
            Place(_filesTabButton, 98, top, 70, 28);
            Place(_outlineTabButton, 174, top, 100, 28);
            Place(_inspectorTabButton, 280, top, 92, 28);
            SetSelectedTab(_toolboxTabButton, !_filesTabSelected && !_outlineTabSelected && !_inspectorTabSelected);
            SetSelectedTab(_filesTabButton, _filesTabSelected);
            SetSelectedTab(_outlineTabButton, _outlineTabSelected);
            SetSelectedTab(_inspectorTabButton, _inspectorTabSelected);
            double workspaceTabX = showToolColumn ? 12 + toolWidth + columnDivider + 8 : 20;
            Place(_previewTabButton, workspaceTabX, top + panelTabHeight, 94, 28);
            Place(_sourceTabButton, workspaceTabX + 100, top + panelTabHeight, 82, 28);
            SetSelectedTab(_previewTabButton, !_sourceTabSelected);
            SetSelectedTab(_sourceTabButton, _sourceTabSelected);

            Place(_columnSplitHost, 12, workTop, outerWidth, panelHeight);
            _columnSplit.FirstPaneMinimum = showToolColumn
                ? compactColumns ? Math.Min(170, toolWidth) : Math.Min(260, toolWidth)
                : 0;
            _columnSplit.SecondPaneMinimum = compactColumns
                ? Math.Min(180, workspaceWidth)
                : Math.Max(180, outerWidth - columnDivider - 380);
            SetDividerThicknessIfVisible(_columnSplit, columnDivider);
            _columnSplit.IsResizingEnabled = !compactColumns;
            _columnSplit.IsSplitterTabStop = !compactColumns;
            _applyingColumnSplitSize = true;
            SetPreferredFirstSizeIfChanged(_columnSplit, toolWidth);
            _applyingColumnSplitSize = false;

            _workspaceSplit.FirstPaneMinimum = compactColumns
                ? Math.Min(150, centreWidth)
                : Math.Max(180, workspaceWidth - workspaceDivider - 380);
            _workspaceSplit.SecondPaneMinimum = showRightPanels
                ? compactColumns ? Math.Min(180, propertiesWidth) : 280
                : 0;
            SetDividerThicknessIfVisible(_workspaceSplit, workspaceDivider);
            _workspaceSplit.IsResizingEnabled = !compactColumns && showRightPanels;
            _workspaceSplit.IsSplitterTabStop = !compactColumns && showRightPanels;
            _applyingWorkspaceSplitSize = true;
            SetPreferredFirstSizeIfChanged(_workspaceSplit, centreWidth);
            _applyingWorkspaceSplitSize = false;

            SetIfChanged(_toolSurface.LocalStyle, LayoutProperties.Display, showToolColumn ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_toolScrollHost.LocalStyle, LayoutProperties.Display, showToolColumn ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_rightSplitHost.LocalStyle, LayoutProperties.Display, showRightPanels ? LayoutDisplay.Block : LayoutDisplay.None);
            Place(_toolSurface, 0, 0, toolWidth, panelHeight);
            bool filesView = _leftToolView == LeftToolView.Files;
            SetIfChanged(_filesHeading.LocalStyle, LayoutProperties.Display, filesView ? LayoutDisplay.Block : LayoutDisplay.None);
            double toolContentTop = filesView ? 32 : 0;
            if (filesView) PlaceChrome(_filesHeading, 8, 4, Math.Max(1, toolWidth - 16), 24);
            double toolContentHeight = Math.Max(1, panelHeight - toolContentTop);
            Place(_toolScrollHost, 0, toolContentTop, toolWidth, toolContentHeight);
            _toolScroll.ViewportHeight = toolContentHeight;
            double toolCanvasWidth = Math.Max(1, toolWidth - 14);
            double toolCanvasHeight = showToolColumn ? LayoutToolPane(toolCanvasWidth, toolContentHeight) : 1;
            SetScrollCanvasExtent(_toolCanvas, toolCanvasWidth, toolCanvasHeight);

            SetIfChanged(_outlineSurface.LocalStyle, LayoutProperties.Display,
                compactColumns && !_outlineTabSelected ? LayoutDisplay.None : LayoutDisplay.Block);
            SetIfChanged(_inspectorSurface.LocalStyle, LayoutProperties.Display,
                compactColumns && !_inspectorTabSelected ? LayoutDisplay.None : LayoutDisplay.Block);
            double rightDivider = compactColumns ? 0 : 8;
            double minimumRightPaneHeight = Math.Max(0, Math.Min(120, (panelHeight - rightDivider) / 2));
            _rightSplit.FirstPaneMinimum = compactColumns
                ? (_outlineTabSelected ? Math.Min(100, panelHeight) : 0)
                : minimumRightPaneHeight;
            _rightSplit.SecondPaneMinimum = compactColumns
                ? (_inspectorTabSelected ? Math.Min(100, panelHeight) : 0)
                : minimumRightPaneHeight;
            SetDividerThicknessIfVisible(_rightSplit, rightDivider);
            _rightSplit.IsResizingEnabled = !compactColumns;
            _rightSplit.IsSplitterTabStop = !compactColumns;
            double maximumOutlineHeight = Math.Max(_rightSplit.FirstPaneMinimum,
                panelHeight - rightDivider - _rightSplit.SecondPaneMinimum);
            _applyingRightSplitSize = true;
            SetPreferredFirstSizeIfChanged(_rightSplit, compactColumns
                ? _outlineTabSelected ? panelHeight : 0
                : Math.Clamp(_normalOutlineHeight, _rightSplit.FirstPaneMinimum, maximumOutlineHeight));
            _applyingRightSplitSize = false;
            double outlinePaneHeight = Math.Clamp(_rightSplit.PreferredFirstSize,
                _rightSplit.FirstPaneMinimum, maximumOutlineHeight);
            double propertiesPaneHeight = Math.Max(0, panelHeight - outlinePaneHeight - rightDivider);
            Place(_outlineSurface, 0, 0, propertiesWidth, outlinePaneHeight);
            PlaceChrome(_outlineHeading, 8, 4, Math.Max(1, propertiesWidth - 16), 24);
            double outlineContentHeight = Math.Max(1, outlinePaneHeight - 32);
            Place(_outlineScrollHost, 0, 32, propertiesWidth, outlineContentHeight);
            Place(_inspectorSurface, 0, 0, propertiesWidth, propertiesPaneHeight);
            PlaceChrome(_propertiesHeading, 8, 4, Math.Max(1, propertiesWidth - 16), 24);
            double contextButtonWidth = Math.Max(1, (propertiesWidth - 22) / 2);
            PlaceChrome(_selectionContextButton, 8, 32, contextButtonWidth, 28);
            PlaceChrome(_formContextButton, 14 + contextButtonWidth, 32, contextButtonWidth, 28);
            SetSelectedTab(_selectionContextButton, !_formSettingsSelected);
            SetSelectedTab(_formContextButton, _formSettingsSelected);
            double inspectorContentHeight = Math.Max(1, propertiesPaneHeight - 64);
            Place(_inspectorScrollHost, 0, 64, propertiesWidth, inspectorContentHeight);
            _outlineScroll.ViewportHeight = outlineContentHeight;
            _inspectorScroll.ViewportHeight = inspectorContentHeight;
            double rightCanvasWidth = Math.Max(1, propertiesWidth - 14);
            LayoutOutline(rightCanvasWidth, outlineContentHeight);
            SetScrollCanvasExtent(_outlineCanvas, rightCanvasWidth, outlineContentHeight);
            LayoutInspectorPane(rightCanvasWidth);

            bool showSource = !compactWork || _sourceTabSelected;
            bool showPreview = !compactWork || !_sourceTabSelected;
            foreach (Control control in new Control[] { FindButton("Previous"), FindButton("Next"), FindButton("Parent") })
                SetIfChanged(control.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);

            double splitHeight = panelHeight;
            double divider = compactWork ? 1 : 8;
            double minimumPreview = compactWork ? 0 : Math.Min(120, splitHeight * .3);
            bool showInlineEditor = _cssVisible && showSource;
            double requestedInlineHeight = showInlineEditor ? Math.Clamp(splitHeight * .15, 48, 82) : 0;
            int sourceActionRows = SourceActionRowCount(Math.Max(1, centreWidth - 16));
            double sourceHeaderHeight = 32 + sourceActionRows * 26 + Math.Max(0, sourceActionRows - 1) * 4;
            double sourceBaseMinimum = 56 + sourceHeaderHeight + 96 + 8;
            double inlineCapacity = Math.Max(0, splitHeight - divider - minimumPreview - sourceBaseMinimum);
            double inlineHeight = Math.Min(requestedInlineHeight, inlineCapacity);
            double sourceMinimum = sourceBaseMinimum + inlineHeight;
            double effectivePreviewHeight = compactWork ? (showSource ? 0 : splitHeight) :
                Math.Clamp(_normalPreviewHeight, minimumPreview, Math.Max(minimumPreview, splitHeight - divider - sourceMinimum));
            double effectiveSourceHeight = compactWork ? splitHeight : Math.Max(1, splitHeight - effectivePreviewHeight - divider);
            Place(_workSplitHost, 0, 0, centreWidth, splitHeight);
            Place(_rightSplitHost, 0, 0, propertiesWidth, splitHeight);
            _workSplit.FirstPaneMinimum = minimumPreview;
            _workSplit.SecondPaneMinimum = compactWork ? 0 : Math.Min(sourceMinimum, splitHeight - minimumPreview - divider);
            _workSplit.DividerThickness = divider;
            _workSplit.IsResizingEnabled = !compactWork;
            _workSplit.IsSplitterTabStop = !compactWork;
            _applyingSplitSize = true;
            SetPreferredFirstSizeIfChanged(_workSplit, effectivePreviewHeight);
            _applyingSplitSize = false;
            SetIfChanged(_workSplit.FirstPane.LocalStyle, LayoutProperties.Display, showPreview ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_workSplit.SecondPane.LocalStyle, LayoutProperties.Display, showSource ? LayoutDisplay.Block : LayoutDisplay.None);
            double previewPaneHeight = showPreview ? effectivePreviewHeight : 1;
            PlaceChrome(_previewHeading, 8, 6, centreWidth - 16, 24);
            double canvasTop = 34;
            double canvasOuterHeight = Math.Max(1, previewPaneHeight - canvasTop - 4);
            ScrollPanelGutterMetrics canvasGutters = _previewCanvasScroll.GutterMetrics;
            double canvasViewportHeight = Math.Max(1, canvasOuterHeight - canvasGutters.HorizontalHeight);
            double canvasViewportWidth = Math.Max(1, centreWidth - canvasGutters.VerticalWidth);
            _previewCanvasScroll.ViewportHeight = canvasViewportHeight;
            PlaceChrome(_previewCanvasHost, 0, canvasTop, centreWidth, canvasOuterHeight);
            FramePreparationKey frameKey = FrameKey(_appliedFrameSettings, _appliedAppThemeStyleSheets, _appliedFrameStyleSheets);
            if (_publishedFrameKey is not { } publishedKey || publishedKey != frameKey)
            {
                using var frameTrace = ResizeTrace("designer.frame.prepare-publish");
                DesignerFramePreview.PreparedConfiguration frame = _framePreview.PrepareConfiguration(
                    _appliedFrameSettings.Mode, _appliedAppThemeStyleSheets, _appliedFrameStyleSheets,
                    _frameClientRequest, frameKey.Scale,
                    _appliedFrameSettings.Title, _appliedFrameSettings.Active, _appliedFrameSettings.HoveredButton,
                    _appliedFrameSettings.PressedButton);
                _framePreview.PublishConfiguration(frame);
                RememberPublishedFrame(frameKey);
            }
            LogicalBounds frameSurface = _framePreview.SurfaceBounds;
            LogicalBounds frameClient = _framePreview.ClientBounds;
            double canvasWidth = Math.Max(canvasViewportWidth, frameSurface.Width + 48);
            double canvasHeight = Math.Max(canvasViewportHeight, frameSurface.Height + 48);
            double frameX = frameSurface.Width + 48 <= canvasViewportWidth
                ? (canvasViewportWidth - frameSurface.Width) / 2 : 24;
            double frameY = frameSurface.Height + 48 <= canvasViewportHeight
                ? (canvasViewportHeight - frameSurface.Height) / 2 : 24;
            SetScrollCanvasExtent(_previewCanvas, canvasWidth, canvasHeight);
            PlaceChrome(_framePreview, frameX, frameY, frameSurface.Width, frameSurface.Height);
            PlaceChrome(_preview, frameX + frameClient.X, frameY + frameClient.Y,
                Math.Max(1, frameClient.Width), Math.Max(1, frameClient.Height));
            SetIfChanged(_previewHeading.LocalStyle, LayoutProperties.Display, showPreview ? LayoutDisplay.Block : LayoutDisplay.None);
            IReadOnlyList<StyleResolutionDiagnostic> previousStyleDiagnostics = _preview.ContentRoot.StyleDiagnostics;
            bool previousStyleDiagnosticsTruncated = _preview.ContentRoot.StyleDiagnosticsTruncated;
            using (ResizeTrace("designer.preview.viewport"))
                _preview.SetViewport(new LogicalBounds(0, 0, Math.Max(1, frameClient.Width), Math.Max(1, frameClient.Height)));
            UiRoot previewRoot = _preview.ContentRoot;
            if (previousStyleDiagnosticsTruncated != previewRoot.StyleDiagnosticsTruncated ||
                !previousStyleDiagnostics.SequenceEqual(previewRoot.StyleDiagnostics))
                RefreshStatusLines();
            using (ResizeTrace("designer.preview.measure")) RefreshMeasuredSize();

            SetIfChanged(_inlineStyleHeading.LocalStyle, LayoutProperties.Display, inlineHeight > 0 ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_inlineStyleNote.LocalStyle, LayoutProperties.Display, inlineHeight > 0 ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_inlineStyle.LocalStyle, LayoutProperties.Display, inlineHeight > 0 ? LayoutDisplay.Block : LayoutDisplay.None);
            bool showApplyInline = inlineHeight > 0 && _cssInputs.Count == 0 && !SourceOnly && !PreserveSource;
            SetIfChanged(_applyInlineStyleButton.LocalStyle, LayoutProperties.Display, showApplyInline ? LayoutDisplay.Block : LayoutDisplay.None);
            if (inlineHeight > 0)
            {
                PlaceChrome(_inlineStyleHeading, 8, 4, centreWidth - (showApplyInline ? 150 : 16), 24);
                if (showApplyInline) PlaceChrome(_applyInlineStyleButton, centreWidth - 134, 3, 126, 26);
                PlaceChrome(_inlineStyleNote, 8, 27, centreWidth - 16, 20);
                PlaceChrome(_inlineStyle, 8, 51, centreWidth - 16, inlineHeight);
            }
            double sourceTitleY = inlineHeight > 0 ? inlineHeight + 56 : 6;
            double sourcePaneHeight = effectiveSourceHeight;
            double sourceY = sourceTitleY + sourceHeaderHeight;
            double editorHeight = Math.Max(1, sourcePaneHeight - sourceY - 8);
            foreach (Control control in new Control[] { _sourceHeading, _source, _applySourceButton, _discardSourceButton, _undoButton, _redoButton })
                SetIfChanged(control.LocalStyle, LayoutProperties.Display, showSource ? LayoutDisplay.Block : LayoutDisplay.None);
            LayoutSourcePane(8, sourceTitleY, centreWidth - 16, sourceY, editorHeight);
            if (compactWork && !showSource)
                foreach (Control control in new Control[] { _sourceHeading, _source, _applySourceButton, _discardSourceButton, _undoButton, _redoButton, _inlineStyleHeading, _inlineStyleNote, _inlineStyle, _applyInlineStyleButton })
                    SetIfChanged(control.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
            for (int i = 0; i < _statusLines.Length; i++) Place(_statusLines[i], 12, bottom + 3 + i * 23, w - 170, 22);
            Place(_statusPrevious, w - 150, bottom + 3, 64, 24);
            Place(_statusNext, w - 82, bottom + 3, 70, 24);
        }

        private void LayoutOutline(double width, double height)
        {
            using var trace = ResizeTrace("designer.pane.outline");
            double viewportHeight = Math.Max(0, height);
            bool visible = viewportHeight > 0;
            SetIfChanged(_outline.LocalStyle, LayoutProperties.Display, visible ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_outlineScrollBar.LocalStyle, LayoutProperties.Display, visible ? LayoutDisplay.Block : LayoutDisplay.None);
            if (!visible) return;
            SetIfChanged(_outline.ViewportStyle, LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
            PlaceChrome(_outline, 8, 0, Math.Max(1, width - 16), viewportHeight);
            PlaceChrome(_outlineScrollBar, width, 0, 14, viewportHeight);
        }

        private void LayoutInspectorPane(double width)
        {
            using var trace = ResizeTrace("designer.pane.inspector");
            double innerWidth = Math.Max(1, width - 16);
            UiElement activeCanvas = _formSettingsSelected ? _frameSettingsCanvas : _selectionInspectorCanvas;
            UiElement inactiveCanvas = _formSettingsSelected ? _selectionInspectorCanvas : _frameSettingsCanvas;
            SetIfChanged(inactiveCanvas.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
            SetIfChanged(activeCanvas.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
            double contentHeight;
            if (_formSettingsSelected)
            {
                contentHeight = LayoutFormSettings(innerWidth);
                PlaceChrome(_frameSettingsCanvas, 8, 0, innerWidth, contentHeight);
            }
            else
            {
                contentHeight = LayoutSelectionInspector(innerWidth);
                PlaceChrome(_selectionInspectorCanvas, 8, 0, innerWidth, contentHeight);
            }
            SetScrollCanvasExtent(_inspectorCanvas, width, contentHeight);
        }

        private double LayoutSelectionInspector(double width)
        {
            const double gap = 6;
            const double labelHeight = 24;
            const double fieldHeight = 30;
            const double buttonHeight = 28;
            const double alignedLabelWidth = 108;
            const double removeMinWidth = 72;
            const double upMinWidth = 46;
            const double downMinWidth = 60;

            double y = 0;
            PlaceRow(_selection, labelHeight);
            PlaceRow(_identitySection, labelHeight);
            PlaceLabeledField(_controlTypeLabel, _controlType);
            PlaceLabeledField(_idLabel, _authoredId);
            PlaceLabeledField(_classesLabel, _authoredClasses);

            PlaceRow(_contentSection, labelHeight);
            PlaceLabeledField(_textLabel, _text);
            if (IsVisible(_valueHeading))
            {
                if (_valueHeading.Text == "Checked") PlaceLabeledField(_valueHeading, _checkedValue);
                else PlaceLabeledField(_valueHeading, _numericValueHost);
            }
            if (IsVisible(_useProgressPercentage)) PlaceRow(_useProgressPercentage, buttonHeight);
            if (IsVisible(_rangeUpperHeading)) PlaceLabeledField(_rangeUpperHeading, _rangeUpperValueHost);
            if (IsVisible(_rangeDomain)) PlaceRow(_rangeDomain, labelHeight);

            PlaceRow(_layoutSection, labelHeight);
            PlaceRow(_dimensionHelp, WrappedTextHeight(_dimensionHelp.Text, width, 14));
            PlaceLabeledField(_widthLabel, _inlineWidth);
            PlaceLabeledField(_heightLabel, _inlineHeight);
            if (IsVisible(_viewportHeightLabel)) PlaceLabeledField(_viewportHeightLabel, _viewportHeight);
            PlaceRow(_measuredSize, labelHeight);
            PlaceRow(_applyInspectorFields, buttonHeight);

            PlaceRow(_appearanceSection, labelHeight);
            PlaceLabeledField(_colourLabel, _colour);
            const double swatchSize = 16;
            double colourFieldWidth = width >= 260 ? width - alignedLabelWidth - gap : width;
            PlaceChrome(_colour.Editor, 0, 0, Math.Max(1, colourFieldWidth - swatchSize - gap), fieldHeight);
            PlaceChrome(_colour.Swatch, Math.Max(0, colourFieldWidth - swatchSize), (fieldHeight - swatchSize) / 2, swatchSize, swatchSize);
            PlaceRow(_applyPropertiesButton, buttonHeight);
            PlaceRow(FindButton("Clear colour"), buttonHeight);

            bool showAvailability = !string.IsNullOrEmpty(_propertyAvailability.Text);
            SetIfChanged(_propertyAvailability.LocalStyle, LayoutProperties.Display, showAvailability ? LayoutDisplay.Block : LayoutDisplay.None);
            if (showAvailability)
                PlaceRow(_propertyAvailability, WrappedTextHeight(_propertyAvailability.Text, width, 14));

            SetIfChanged(_editPartialSourceButton.LocalStyle, LayoutProperties.Display,
                _showEditPartialSource ? LayoutDisplay.Block : LayoutDisplay.None);
            if (_showEditPartialSource) PlaceRow(_editPartialSourceButton, buttonHeight);

            Button remove = FindButton("Remove");
            Button up = FindButton("Up");
            Button down = FindButton("Down");
            if (width >= removeMinWidth + upMinWidth + downMinWidth + 2 * gap)
            {
                double upX = width - upMinWidth - downMinWidth - gap;
                PlaceChrome(remove, 0, y, upX - gap, buttonHeight);
                PlaceChrome(up, upX, y, upMinWidth, buttonHeight);
                PlaceChrome(down, width - downMinWidth, y, downMinWidth, buttonHeight);
                y += buttonHeight + gap;
            }
            else
            {
                PlaceRow(remove, buttonHeight);
                PlacePair(up, down, (width - gap) / 2, buttonHeight);
            }
            return Math.Max(1, y);

            void PlaceRow(UiElement control, double height)
            {
                PlaceChrome(control, 0, y, width, height);
                y += height + gap;
            }

            void PlacePair(UiElement first, UiElement second, double firstWidth, double height)
            {
                PlaceChrome(first, 0, y, firstWidth, height);
                PlaceChrome(second, firstWidth + gap, y, width - firstWidth - gap, height);
                y += height + gap;
            }

            void PlaceLabeledField(UiElement label, UiElement field)
            {
                if (!IsVisible(label)) return;
                if (!IsVisible(field)) return;
                if (width >= 260)
                {
                    PlaceChrome(label, 0, y + (fieldHeight - labelHeight) / 2, alignedLabelWidth, labelHeight);
                    PlaceChrome(field, alignedLabelWidth + gap, y, width - alignedLabelWidth - gap, fieldHeight);
                    y += fieldHeight + gap;
                }
                else
                {
                    PlaceRow(label, labelHeight);
                    PlaceRow(field, fieldHeight);
                }
            }

            bool IsVisible(UiElement element) =>
                !element.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) || display != LayoutDisplay.None;
        }

        private double LayoutFormSettings(double width)
        {
            const double gap = 7;
            const double labelHeight = 23;
            const double fieldHeight = 34;
            double y = 0;
            PlaceChrome(_frameSettingsHeading, 0, y, width, 28);
            y += 34;
            PlaceChrome(_frameSizeLabel, 0, y, width, WrappedTextHeight(_frameSizeLabel.Text, width, 13));
            y += WrappedTextHeight(_frameSizeLabel.Text, width, 13) + gap;
            PlaceSetting(_frameTitleLabel, _frameTitleField);
            PlaceSetting(_frameModeLabel, _frameModeSelector);
            PlaceSetting(_frameThemeLabel, _frameThemeSelector);
            PlaceSetting(_frameActiveLabel, _frameActiveSelector);
            PlaceSetting(_frameHoverLabel, _frameHoverSelector);
            PlaceSetting(_framePressLabel, _framePressSelector);
            PlaceSetting(_appThemeCssLabel, _appThemeCssPathField);
            PlaceSetting(_frameCssLabel, _frameCssPathField);
            PlaceChrome(_applyFrameSettingsButton, 0, y, width, 34);
            y += 41;
            double noteHeight = WrappedTextHeight(_frameModeNote.Text, width, 13);
            PlaceChrome(_frameModeNote, 0, y, width, noteHeight);
            y += noteHeight;
            return Math.Max(1, y);

            void PlaceSetting(UiElement label, UiElement field)
            {
                PlaceChrome(label, 0, y, width, labelHeight);
                y += labelHeight;
                PlaceChrome(field, 0, y, width, fieldHeight);
                y += fieldHeight + gap;
            }
        }

        private static double WrappedTextHeight(string text, double width, double fontSize)
        {
            int columns = Math.Max(12, (int)(Math.Max(1, width) / Math.Max(6, fontSize * .52)));
            int lines = 0;
            foreach (string paragraph in text.Split('\n'))
            {
                int lineLength = 0;
                int paragraphLines = 1;
                foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (word.Length > columns)
                    {
                        if (lineLength > 0) { paragraphLines++; lineLength = 0; }
                        paragraphLines += word.Length / columns;
                        lineLength = word.Length % columns;
                        continue;
                    }
                    int required = word.Length + (lineLength == 0 ? 0 : 1);
                    if (lineLength > 0 && lineLength + required > columns)
                    {
                        paragraphLines++;
                        lineLength = word.Length;
                    }
                    else lineLength += required;
                }
                lines += paragraphLines;
            }
            return Math.Max(22, lines * Math.Ceiling(fontSize * 1.45) + 4);
        }

        private double LayoutToolPane(double width, double panelHeight)
        {
            using var trace = ResizeTrace("designer.pane.tool");
            bool toolboxPage = _leftToolView == LeftToolView.Toolbox;
            bool legacyPalette = toolboxPage && PreserveSource;
            bool showToolbox = toolboxPage && !legacyPalette && !SourceOnly;
            if (!showToolbox)
            {
                SetIfChanged(_toolbox.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
                SetIfChanged(_toolboxScrollBar.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
            }
            if (toolboxPage)
            {
                SetIfChanged(_formFiles.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
                SetIfChanged(_formFilesScrollBar.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
            }
            SetIfChanged(_filesHeading.LocalStyle, LayoutProperties.Display, toolboxPage ? LayoutDisplay.None : LayoutDisplay.Block);
            SetIfChanged(_activeFileBreadcrumb.LocalStyle, LayoutProperties.Display, toolboxPage ? LayoutDisplay.None : LayoutDisplay.Block);
            SetIfChanged(_saveScopeHint.LocalStyle, LayoutProperties.Display, toolboxPage ? LayoutDisplay.None : LayoutDisplay.Block);
            SetIfChanged(_toolboxSearch.LocalStyle, LayoutProperties.Display, showToolbox ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_addTargetHint.LocalStyle, LayoutProperties.Display, toolboxPage ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(FindButton("Add").LocalStyle, LayoutProperties.Display,
                showToolbox ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_sourceLabelDragButton.LocalStyle, LayoutProperties.Display,
                legacyPalette ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_sourceLabelDragButton.LocalStyle, StyleProperties.Visibility,
                legacyPalette ? VisibilityMode.Visible : VisibilityMode.Hidden);

            if (!toolboxPage)
            {
                PlaceChrome(_activeFileBreadcrumb, 8, 4, width - 16, 24);
                double saveHintHeight = WrappedTextHeight(_saveScopeHint.Text, Math.Max(1, width - 16), 12);
                PlaceChrome(_saveScopeHint, 8, 31, width - 16, saveHintHeight);
                double filesTop = 35 + saveHintHeight;
                double filesHeight = Math.Max(0, panelHeight - filesTop - 4);
                bool filesVisible = filesHeight > 0;
                SetIfChanged(_formFiles.LocalStyle, LayoutProperties.Display, filesVisible ? LayoutDisplay.Block : LayoutDisplay.None);
                SetIfChanged(_formFilesScrollBar.LocalStyle, LayoutProperties.Display, filesVisible ? LayoutDisplay.Block : LayoutDisplay.None);
                if (!filesVisible) return filesTop;
                SetIfChanged(_formFiles.ViewportStyle, LayoutProperties.Height, LayoutLength.Pixels(filesHeight));
                PlaceChrome(_formFiles, 8, filesTop, width - 16, filesHeight);
                PlaceChrome(_formFilesScrollBar, width, filesTop, 14, filesHeight);
                return filesTop + filesHeight;
            }
            if (legacyPalette)
            {
                PlaceChrome(_sourceLabelDragButton, 8, 8, width - 16, 28);
                double hintHeight = WrappedTextHeight(_addTargetHint.Text, Math.Max(1, width - 16), 12);
                PlaceChrome(_addTargetHint, 8, 42, width - 16, hintHeight);
                return 46 + hintHeight;
            }

            if (showToolbox)
            {
                double addWidth = Math.Min(72, Math.Max(58, width * .32));
                double addX = width - 8 - addWidth;
                PlaceChrome(_toolboxSearch, 8, 8, Math.Max(1, addX - 16), 30);
                PlaceChrome(FindButton("Add"), addX, 8, addWidth, 30);
                double hintHeight = WrappedTextHeight(_addTargetHint.Text, Math.Max(1, width - 16), 12);
                double hintTop = 44;
                PlaceChrome(_addTargetHint, 8, hintTop, width - 16, hintHeight);
                double toolboxTop = hintTop + hintHeight + 4;
                double toolboxHeight = Math.Max(0, panelHeight - toolboxTop - 4);
                bool toolboxVisible = toolboxHeight > 0;
                SetIfChanged(_toolbox.LocalStyle, LayoutProperties.Display, toolboxVisible ? LayoutDisplay.Block : LayoutDisplay.None);
                SetIfChanged(_toolboxScrollBar.LocalStyle, LayoutProperties.Display, toolboxVisible ? LayoutDisplay.Block : LayoutDisplay.None);
                if (!toolboxVisible) return toolboxTop;
                SetIfChanged(_toolbox.ViewportStyle, LayoutProperties.Height, LayoutLength.Pixels(toolboxHeight));
                PlaceChrome(_toolbox, 8, toolboxTop, width - 16, toolboxHeight);
                PlaceChrome(_toolboxScrollBar, width, toolboxTop, 14, toolboxHeight);
                return toolboxTop + toolboxHeight;
            }

            PlaceChrome(_addTargetHint, 8, 8, width - 16, 36);
            return 52;
        }

        private static void Attach(UiElement parent, UiElement child)
        {
            if (ReferenceEquals(child.Parent, parent)) return;
            child.Parent?.RemoveChild(child);
            parent.AddChild(child);
        }

        private static void SetScrollCanvasExtent(UiElement canvas, double width, double height)
        {
            SetIfChanged(canvas.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
            SetIfChanged(canvas.LocalStyle, LayoutProperties.Position, PositionMode.Relative);
            SetIfChanged(canvas.LocalStyle, LayoutProperties.Width, LayoutLength.Pixels(Math.Max(1, width)));
            SetIfChanged(canvas.LocalStyle, LayoutProperties.Height, LayoutLength.Pixels(Math.Max(1, height)));
        }

        private static void PlaceChrome(UiElement control, double x, double y, double width, double height) =>
            Place(control, x, y, Math.Max(1, width), Math.Max(1, height));

        private static void SetSelectedTab(Button tab, bool selected)
        {
            if (selected) tab.AddClass("designer-tab-selected");
            else tab.RemoveClass("designer-tab-selected");
        }

        private void SelectPanel(LeftToolView leftView, bool outline, bool properties)
        {
            _leftToolView = leftView;
            _filesTabSelected = leftView == LeftToolView.Files;
            _outlineTabSelected = outline;
            _inspectorTabSelected = properties;
            ApplyLayout(_lastViewport);
        }

        private void SelectLeftToolView(LeftToolView view) => SelectPanel(view, outline: false, properties: false);
        private void SelectInspectorContext(bool form)
        {
            _formSettingsSelected = form;
            if (form && _lastViewport.Width < 1000)
                SelectPanel(LeftToolView.Toolbox, outline: false, properties: true);
            else
                ApplyLayout(_lastViewport);
        }
        private void SelectWorkPane(bool source) { _sourceTabSelected = source; ApplyLayout(_lastViewport); }

        private void ApplyChromeStyling()
        {
            _chrome.SetStyleSheets([DesignerChromeStyles]);
            _chrome.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        }

        private static StyleSheet CreateDesignerChromeStyles()
        {
            const string source = """
                <style>
                  :root { background-color: #171a1f; color: #e5ebf3; }
                  button { font-size: 12px; }
                  .designer-surface { background-color: #252b34; }
                  .designer-preview { background-color: #202630; }
                  .designer-preview-canvas-host { background-color: #171a1f; }
                  .designer-preview-scroll { background-color: #171a1f; }
                  .designer-preview-canvas { background-color: #171a1f; }
                  .designer-form-settings { background-color: #252b34; }
                  .designer-field { background-color: #303946; color: #e5ebf3; }
                  .designer-heading { font-size: 16px; background-color: #303946; color: #e5ebf3; }
                  .designer-section { font-size: 14px; background-color: #303946; color: #e5ebf3; }
                  .designer-label { font-size: 14px; }
                  .designer-form-label { font-size: 12px; color: #d5deea; }
                  .designer-form-note { font-size: 12px; color: #b9c7d8; }
                  .designer-splitter { background-color: #414b59; }
                  .designer-splitter:hover { background-color: #82b3ff; }
                  .designer-splitter:focus { background-color: #82b3ff; border-width: 1px; border-color: #e5ebf3; }
                  .designer-file-breadcrumb { color: #c9d6e8; }
                  .designer-file-save-scope { color: #aab6c5; }
                  .designer-status { font-size: 12px; }
                  .designer-selection { font-size: 16px; color: #82b3ff; }
                  .designer-target-hint { color: #c1cad6; }
                  .designer-target-hint-error { color: #ffb4ab; }
                  .designer-tree .tree-selected { background-color: #344f72; color: #f1f3f4; }
                  .designer-tree:focus .tree-selected { border-bottom-color: #ffbf4d; }
                  .designer-tree .tree-caption { background-color: transparent; border-width: 0; border-radius: 0; color: #dbe4ef; padding: 4px 6px; text-align: left; }
                  .designer-tree .tree-caption:hover { background-color: #343b46; color: #f4f7fb; }
                  .designer-tree .tree-caption:focus { background-color: #39485b; border-bottom-width: 2px; border-bottom-color: #8ab4f8; color: #ffffff; }
                  .designer-tree .tree-selected { background-color: #304d6b; color: #ffffff; }
                  .designer-tree .tree-selected:hover { background-color: #3a5878; }
                  .designer-tree .tree-caption:disabled { color: #8793a1; }
                  .designer-tree .tree-disclosure { background-color: transparent; border-width: 0; border-radius: 0; color: #9eafc4; padding: 2px; }
                  .designer-tree .tree-disclosure:hover { background-color: #343b46; color: #f4f7fb; }
                  .designer-tab { color: #82b3ff; }
                  .designer-tab-selected { background-color: #344f72; color: #e7edf5; }
                  .designer-tab:focus { border-bottom-color: #ffbf4d; }
                </style>
                <div id="designer-chrome-style-root"></div>
                """;
            return CompiledUiLoader.LoadStyleSheet(HtmlUiCompiler.Compile(source, "<designer-chrome-styles>", includeSourceMap: false));
        }

        private void LayoutSourcePane(double rightX, double sourceTitleY, double rightWidth, double sourceY, double editorHeight)
        {
            using var trace = ResizeTrace("designer.pane.source");
            bool hasRelativeCssFiles = _relativeCssSession.Files.Count > 0;
            const double discardWidth = 116;
            SetIfChanged(_sourceHeading.LocalStyle, LayoutProperties.Display, LayoutDisplay.Block);
            SetIfChanged(_source.LocalStyle, LayoutProperties.Display, _showingCssSource ? LayoutDisplay.None : LayoutDisplay.Block);
            foreach (RelativeCssFile file in _relativeCssSession.Files)
            {
                Attach(_workSplit.SecondPane, file.Editor);
                bool selected = _showingCssSource && ReferenceEquals(file, _relativeCssSession.ActiveFile);
                SetIfChanged(file.Editor.LocalStyle, LayoutProperties.Display, selected ? LayoutDisplay.Block : LayoutDisplay.None);
                bool enabled = selected && !_promptVisible;
                if (file.Editor.IsEnabled != enabled) file.Editor.IsEnabled = enabled;
            }
            PlaceChrome(_sourceHeading, rightX, sourceTitleY, Math.Max(1, rightWidth), 24);
            string applyCaption = hasRelativeCssFiles ? "Apply" : "Apply HTML";
            if (_applySourceButton.Caption != applyCaption) _applySourceButton.Caption = applyCaption;
            double actionY = sourceTitleY + 28;
            if (rightWidth >= 326)
            {
                PlaceChrome(_applySourceButton, rightX, actionY, 82, 26);
                PlaceChrome(_discardSourceButton, rightX + 86, actionY, discardWidth, 26);
                PlaceChrome(_undoButton, rightX + 206, actionY, 56, 26);
                PlaceChrome(_redoButton, rightX + 266, actionY, 60, 26);
            }
            else if (rightWidth >= 202)
            {
                PlaceChrome(_applySourceButton, rightX, actionY, 82, 26);
                PlaceChrome(_discardSourceButton, rightX + 86, actionY, discardWidth, 26);
                PlaceChrome(_undoButton, rightX, actionY + 30, 56, 26);
                PlaceChrome(_redoButton, rightX + 60, actionY + 30, 60, 26);
            }
            else
            {
                PlaceChrome(_applySourceButton, rightX, actionY, rightWidth, 26);
                PlaceChrome(_discardSourceButton, rightX, actionY + 30, rightWidth, 26);
                PlaceChrome(_undoButton, rightX, actionY + 60, rightWidth, 26);
                PlaceChrome(_redoButton, rightX, actionY + 90, rightWidth, 26);
            }
            PlaceChrome(_source, rightX, sourceY, rightWidth, editorHeight);
            foreach (RelativeCssFile file in _relativeCssSession.Files) PlaceChrome(file.Editor, rightX, sourceY, rightWidth, editorHeight);
        }

        private static int SourceActionRowCount(double width) => width >= 326 ? 1 : width >= 202 ? 2 : 4;
        private void SetCssVisible(bool visible)
        {
            if (_cssVisible == visible) return;
            _cssVisible = visible;
            _toggleCssButton.Caption = visible ? "Hide CSS" : "Show CSS";
            ApplyLayout(_lastViewport);
        }

        private void SelectSourceFile(string? value, bool updateLayout = true)
        {
            RelativeCssFile? selected = value is null || value == "html" ? null :
                _relativeCssSession.Files.FirstOrDefault(file => PathEquals(file.Path, value));
            _relativeCssSession.SetActivePath(selected?.Path);
            bool showCss = selected is not null;
            _showingCssSource = showCss;
            _source.IsEnabled = !showCss;
            _sourceHeading.Text = selected is null
                ? IsKnownPartialSource ? "Shared HTML partial · save here, then Apply in containing form" : "HTML source"
                : CssFileLabel(selected);
            string selectedKey = selected is null ? "file:html" : CssFileKey(selected.Path);
            TreeNode? selectedNode = _formFiles.FindNode(selectedKey);
            if (!ReferenceEquals(_formFiles.SelectedNode, selectedNode))
            {
                _rebuildingFormFiles = true;
                try { _formFiles.SelectedNode = selectedNode; }
                finally { _rebuildingFormFiles = false; }
            }
            _activeFileBreadcrumb.Text = selected is null
                ? $"Form · {Path.GetFileName(CurrentFormPath)}"
                : $"Stylesheet · {CssDisplayPath(selected.Path)} · {selected.RoleLabel}";
            UndoHistory history = selected?.History ?? _sourceHistory;
            bool selectedDirty = selected is null
                ? IsKnownPartialSource ? HasUnsavedSource : !string.Equals(_source.Text, _lastAppliedText, StringComparison.Ordinal)
                : IsStylesheetUnapplied(selected);
            _undoButton.IsEnabled = history.CanUndo;
            _redoButton.IsEnabled = history.CanRedo;
            _discardSourceButton.IsEnabled = selectedDirty;
            _applySourceButton.IsEnabled = !IsKnownPartialSource;
            _applySourceButton.Caption = IsKnownPartialSource ? "Apply in form" :
                _relativeCssSession.Files.Count > 0 ? "Apply" : "Apply HTML";
            if (updateLayout) ApplyLayout(_lastViewport);
        }

        private RelativeCssPublication PrepareRelativeCssPublication(IReadOnlyList<RelativeCssInput> inputs,
            DesignerFrameStyles? candidateStyles = null)
        {
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var expanded = inputs.Select(input => input with
                { Path = CssCatalogueFileReader.ResolveCssPath(input.Path) }).ToList();
            DesignerFrameSettings settings = candidateStyles?.Settings ?? _appliedFrameSettings;
            foreach ((string? path, string identity) in new[]
                {
                    (settings.AppThemeCssPath, "designer-app-theme"),
                    (settings.FrameCssPath, "designer-frame-theme")
                })
            {
                if (path is null) continue;
                string fullPath = CssCatalogueFileReader.ResolveCssPath(path);
                if (expanded.Any(input => comparer.Equals(input.Path, fullPath))) continue;
                RelativeCssInput staged = candidateStyles?.ConfiguredInputs.FirstOrDefault(input => comparer.Equals(input.Path, fullPath))
                    ?? DesignerFrameConfiguration.ReadCssInput(fullPath, identity);
                RelativeCssFile? existing = _relativeCssSession.Files.FirstOrDefault(file => comparer.Equals(file.Path, fullPath));
                if (existing is { IsDirty: true })
                    staged = staged with { Text = existing.Editor.Text, IsSuppliedDraft = true };
                if (staged.IsSuppliedDraft && existing is null)
                    throw new InvalidOperationException($"The draft for configured stylesheet '{fullPath}' has no retained editor.");
                expanded.Add(staged with { Path = fullPath });
            }
            foreach (RelativeCssInput input in expanded.Where(input => input.IsSuppliedDraft))
                if (!_relativeCssSession.Files.Any(file => comparer.Equals(file.Path, input.Path)))
                    throw new InvalidOperationException($"The draft for configured stylesheet '{input.Path}' has no retained editor.");
            var roleAssignments = inputs.Select(input =>
                (CssCatalogueFileReader.ResolveCssPath(input.Path), RelativeCssRole.Linked)).ToList();
            if (settings.AppThemeCssPath is { } appCssPath)
                roleAssignments.Add((CssCatalogueFileReader.ResolveCssPath(appCssPath), RelativeCssRole.AppTheme));
            if (settings.FrameCssPath is { } frameCssPath)
                roleAssignments.Add((CssCatalogueFileReader.ResolveCssPath(frameCssPath), RelativeCssRole.FrameTheme));
            return new RelativeCssPublication(inputs.Count > 0, expanded.ToArray(), roleAssignments.ToArray());
        }

        private void PublishRelativeCssInputs(RelativeCssPublication publication)
        {
            _relativeCssSessionActive = publication.HasLinkedInputs;
            IReadOnlyList<RelativeCssFile> removed;
            _syncingRelativeCssInputs = true;
            try
            {
                removed = _relativeCssSession.SyncAppliedInputs(publication.Inputs);
                _relativeCssSession.AssignRoles(publication.RoleAssignments);
            }
            finally { _syncingRelativeCssInputs = false; }
            AttachRelativeCssEditors();
            foreach (RelativeCssFile file in removed)
                RemoveRelativeCssEditor(file);

            RefreshFormFiles();
        }

        private void PublishRelativeCssInputs(IReadOnlyList<RelativeCssInput> inputs,
            DesignerFrameStyles? candidateStyles = null) =>
            PublishRelativeCssInputs(PrepareRelativeCssPublication(inputs, candidateStyles));

        private void RecoverRelativeCssInputs(IReadOnlyList<RelativeCssInput> inputs, Exception error)
        {
            if (inputs.Count == 0) return;
            _relativeCssSession.AddRecoveredInputs(inputs);
            AttachRelativeCssEditors();

            string? failedPath = error is HtmlCompilationException compilationError ? compilationError.File : null;
            RelativeCssInput? failedInput = failedPath is null ? null : inputs.FirstOrDefault(input => PathEquals(input.Path, failedPath));
            if (failedInput is not null)
            {
                _showingCssSource = true;
                _relativeCssSession.SetActivePath(failedInput.Path);
            }
            RefreshFormFiles();
        }

        private void AttachRelativeCssEditors()
        {
            foreach (RelativeCssFile file in _relativeCssSession.Files)
            {
                if (_chromeControls.Contains(file.Editor)) continue;
                if (_relativeCssSession.Files.Count == 1)
                    file.Editor.Id = "designer-private-linked-css-source";
                file.Editor.TextChanged += RelativeCssTextChanged;
                file.History.Changed += SourceHistoryChanged;
                _workSplit.SecondPane.AddChild(file.Editor); _chromeControls.Add(file.Editor);
                _relativeCssDirtyState[file.Path] = file.IsDirty;
            }
        }

        private void RefreshFormFiles(bool documentChanged = false)
        {
            _formFileIcons?.ClearPendingCallbacks(documentChanged);
            string selectedKey = _showingCssSource && _relativeCssSession.ActivePath is { } activePath
                ? CssFileKey(activePath) : "file:html";
            unchecked { _formFilesGeneration++; }
            long generation = _formFilesGeneration;
            _formFileNodesByKey.Clear();
            _formFileEntries.Clear();
            _rebuildingFormFiles = true;
            try
            {
                _formFiles.ClearNodes();
                string htmlPath = CurrentFormPath;
                string htmlDirectory = Path.GetDirectoryName(Path.GetFullPath(htmlPath)) ?? AppContext.BaseDirectory;
                string rootName = Path.GetFileName(htmlDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(rootName)) rootName = "Form";
                TreeNode root = CreateFormFileNode(rootName, "folder:root", FormFileEntryKind.Folder, htmlDirectory,
                    rootName);
                _formFiles.AddNode(root);
                TreeNode html = CreateFormFileNode($"{Path.GetFileName(htmlPath)}{HtmlDirtyMarker()}", "file:html",
                    FormFileEntryKind.RootHtml, htmlPath, Path.GetFileName(htmlPath));
                root.AddNode(html);

                if (_relativeCssSession.Files.Count > 0)
                {
                    TreeNode cssRoot = CreateFormFileNode("Stylesheets", "folder:css", FormFileEntryKind.Folder,
                        htmlDirectory, "Stylesheets");
                    root.AddNode(cssRoot);
                    foreach (RelativeCssFile file in _relativeCssSession.Files.OrderBy(file => CssDisplayPath(file.Path), StringComparer.OrdinalIgnoreCase))
                        AddHierarchicalFile(cssRoot, htmlDirectory, file.Path, CssFileKey(file.Path), FormFileEntryKind.Css,
                            CssDisplayPath(file.Path), "folder:css");
                }

                if (_projectRoot is not null && _appliedHtmlPartials.Count > 0)
                {
                    TreeNode partialRoot = CreateFormFileNode("Partials · separate window", "folder:partials",
                        FormFileEntryKind.Folder, _projectRoot, "Partials");
                    root.AddNode(partialRoot);
                    var partialPaths = new HashSet<string>(OperatingSystem.IsWindows()
                        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                    foreach (RelativeHtmlPartialInput partial in _appliedHtmlPartials)
                    {
                        string path = partial.Path;
                        if (!partialPaths.Add(path)) continue;
                        AddHierarchicalFile(partialRoot, _projectRoot, path, PartialFileKey(path),
                            FormFileEntryKind.Partial, Path.GetRelativePath(_projectRoot, path), "folder:partials");
                    }
                }
                SetFolderExpansions(root);
                TreeNode? selected = _formFiles.FindNode(selectedKey) ?? _formFiles.FindNode("file:html");
                _formFiles.SelectedNode = selected;
                SetFolderExpansions(root);
            }
            finally { _rebuildingFormFiles = false; }
            RelativeCssFile? selectedCss = _relativeCssSession.Files.FirstOrDefault(file =>
                string.Equals(CssFileKey(file.Path), selectedKey, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            SelectSourceFile(selectedCss?.Path ?? "html", updateLayout: false);
            RefreshFormFileLabels();
            RequestFormFileIcons(generation);
        }

        private void SetFolderExpansions(TreeNode node)
        {
            if (node.Key is string key)
                node.IsExpanded = _formFilesExpansion.TryGetValue(key, out bool expanded) ? expanded :
                    key is "folder:root" or "folder:css" or "folder:partials";
            foreach (TreeNode child in node.Nodes) SetFolderExpansions(child);
        }

        private void AddHierarchicalFile(TreeNode parent, string baseDirectory, string fullPath, string fileKey,
            FormFileEntryKind kind, string displayPath, string rootKey)
        {
            string relative = Path.GetRelativePath(baseDirectory, fullPath);
            string[] parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            TreeNode current = parent;
            string currentKey = rootKey;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                currentKey += "/" + parts[i];
                TreeNode? folder = current.Nodes.FirstOrDefault(node => string.Equals(node.Key, currentKey, StringComparison.Ordinal));
                if (folder is null)
                {
                    folder = CreateFormFileNode(parts[i], currentKey, FormFileEntryKind.Folder,
                        Path.Combine(baseDirectory, Path.Combine(parts.Take(i + 1).ToArray())), parts[i]);
                    current.AddNode(folder);
                }
                current = folder;
            }
            current.AddNode(CreateFormFileNode($"{parts[^1]}{FileDirtyMarker(kind, fullPath)} · {FileRoleLabel(kind, fullPath)}",
                fileKey, kind, fullPath, displayPath));
        }

        private TreeNode CreateFormFileNode(string caption, string key, FormFileEntryKind kind, string path,
            string displayPath)
        {
            var node = new TreeNode(caption, key);
            _formFileNodesByKey.Add(key, node);
            _formFileEntries.Add(node, new FormFileEntry(key, kind, path, displayPath));
            node.Icon = kind == FormFileEntryKind.Folder ? FormFolderFallback : FormFileFallback;
            return node;
        }

        private void RequestFormFileIcons(long generation)
        {
            if (_formFileIcons is not { } icons) return;
            bool folderRequested = false;
            HashSet<string> requestedExtensions = new(StringComparer.OrdinalIgnoreCase);
            foreach ((TreeNode node, FormFileEntry entry) in _formFileEntries)
            {
                if (entry.Kind == FormFileEntryKind.Folder)
                {
                    node.Icon = icons.GetFolder() ?? FormFolderFallback;
                    if (!folderRequested)
                    {
                        folderRequested = true;
                        icons.RequestFolder(image => ApplyFormFileIcons(generation, null, image ?? FormFolderFallback));
                    }
                    continue;
                }

                string? extension = NormalizeFormFileIconExtension(Path.GetExtension(entry.Path));
                if (extension is null) continue;
                node.Icon = icons.GetFile(extension) ?? FormFileFallback;
                if (requestedExtensions.Add(extension))
                    icons.RequestFile(extension, image => ApplyFormFileIcons(generation, extension,
                        image ?? FormFileFallback));
            }
        }

        private void ApplyFormFileIcons(long generation, string? extension, IconImage image)
        {
            if (_disposed || generation != _formFilesGeneration || _window is null) return;
            foreach ((TreeNode node, FormFileEntry entry) in _formFileEntries)
            {
                bool matches = extension is null
                    ? entry.Kind == FormFileEntryKind.Folder
                    : entry.Kind != FormFileEntryKind.Folder && string.Equals(
                        NormalizeFormFileIconExtension(Path.GetExtension(entry.Path)), extension,
                        StringComparison.OrdinalIgnoreCase);
                if (matches) UpdateFormFileIcon(generation, entry.Key, node, image);
            }
        }

        private static string? NormalizeFormFileIconExtension(string? extension)
        {
            if (string.IsNullOrWhiteSpace(extension)) return null;
            string value = extension.Trim();
            if (value.Length is < 2 or > 64 || value[0] != '.') return null;
            for (int i = 1; i < value.Length; i++)
            {
                char c = value[i];
                if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-')) return null;
            }
            return value.ToLowerInvariant();
        }

        private void UpdateFormFileIcon(long generation, string key, TreeNode node, Gubb.Assets.IconImage image)
        {
            if (_disposed || generation != _formFilesGeneration || _window is null ||
                !_formFileNodesByKey.TryGetValue(key, out TreeNode? current) || !ReferenceEquals(current, node)) return;
            node.Icon = image;
        }

        private void ActivateFormFile(TreeNode? node)
        {
            if (_promptVisible || node is null || !_formFileEntries.TryGetValue(node, out FormFileEntry? entry) ||
                !_formFileNodesByKey.TryGetValue(entry.Key, out TreeNode? current) || !ReferenceEquals(current, node)) return;
            if (entry.Kind == FormFileEntryKind.Folder)
            {
                node.IsExpanded = !node.IsExpanded;
                return;
            }
            if (entry.Kind == FormFileEntryKind.Partial) OpenPartialSource(entry.Path);
            else if (entry.Kind == FormFileEntryKind.RootHtml)
            {
                SelectSourceFile("html");
                SelectWorkPane(source: true);
            }
            else if (entry.Kind == FormFileEntryKind.Css)
            {
                SelectSourceFile(entry.Path);
                SelectWorkPane(source: true);
            }
        }

        private string HtmlDirtyMarker() => string.Equals(_source.Text, _lastSavedText, StringComparison.Ordinal) ? string.Empty : " *";
        private string FileDirtyMarker(FormFileEntryKind kind, string path) => kind == FormFileEntryKind.Css &&
            _relativeCssSession.Files.FirstOrDefault(file => PathEquals(file.Path, path)) is { IsDirty: true } ? " *" : string.Empty;
        private string FileRoleLabel(FormFileEntryKind kind, string path) => kind == FormFileEntryKind.Css &&
            _relativeCssSession.Files.FirstOrDefault(file => PathEquals(file.Path, path)) is { } file ? file.RoleLabel : kind == FormFileEntryKind.Partial ? "partial" : "form";
        private string CurrentFormPath => !string.IsNullOrWhiteSpace(_sourcePath) ? _sourcePath :
            !string.IsNullOrWhiteSpace(_path.Text) ? _path.Text : Path.Combine(AppContext.BaseDirectory, "designer-form.html");

        private string CssDisplayPath(string path)
        {
            string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(CurrentFormPath)) ?? AppContext.BaseDirectory;
            return Path.GetRelativePath(baseDirectory, path);
        }
        private static string CssFileKey(string path) => "file:css:" + Path.GetFullPath(path);
        private static string PartialFileKey(string path) => "file:partial:" + Path.GetFullPath(path);

        private void RefreshFormFileLabels()
        {
            foreach ((TreeNode node, FormFileEntry entry) in _formFileEntries)
            {
                if (entry.Kind == FormFileEntryKind.RootHtml)
                    node.Text = $"{Path.GetFileName(entry.Path)}{HtmlDirtyMarker()}";
                else if (entry.Kind is FormFileEntryKind.Css or FormFileEntryKind.Partial)
                    node.Text = $"{Path.GetFileName(entry.Path)}{FileDirtyMarker(entry.Kind, entry.Path)} · {FileRoleLabel(entry.Kind, entry.Path)}";
            }
            if (_showingCssSource && _relativeCssSession.ActiveFile is { } active)
                _activeFileBreadcrumb.Text = $"Stylesheet · {CssDisplayPath(active.Path)} · {active.RoleLabel}{(active.IsDirty ? " *" : string.Empty)}";
            else _activeFileBreadcrumb.Text = $"Form · {Path.GetFileName(CurrentFormPath)}{HtmlDirtyMarker()}";
        }

        private void RemoveRelativeCssEditor(RelativeCssFile file)
        {
            _promptDisabledStates.Remove(file.Editor);
            file.Editor.TextChanged -= RelativeCssTextChanged;
            file.History.Changed -= SourceHistoryChanged;
            file.Editor.Parent?.RemoveChild(file.Editor); _chromeControls.Remove(file.Editor);
            file.Editor.Dispose();
            _relativeCssDirtyState.Remove(file.Path);
        }

        private void ResetRelativeCssSession()
        {
            foreach (RelativeCssFile file in _relativeCssSession.Reset()) RemoveRelativeCssEditor(file);
            _relativeCssDirtyState.Clear();
            RefreshFormFiles();
            ApplyLayout(_lastViewport);
        }

        private void PruneCleanRelativeCssFiles()
        {
            foreach (RelativeCssFile file in _relativeCssSession.PruneCleanUnreferencedFiles()) RemoveRelativeCssEditor(file);
            RefreshFormFiles();
            ApplyLayout(_lastViewport);
        }

        private string CssFileLabel(RelativeCssFile file) => $"{CssDisplayPath(file.Path)} · {file.RoleLabel}{(file.IsDirty ? " *" : string.Empty)}";

        private string CurrentSourceFileValue() => _showingCssSource && _relativeCssSession.ActivePath is { } path ? path : "html";

        private void RelativeCssTextChanged(object? sender, EventArgs args)
        {
            _idReplacementConfirmation = null;
            if (_syncingRelativeCssInputs) return;
            RelativeCssFile? file = _relativeCssSession.Files.FirstOrDefault(candidate => ReferenceEquals(candidate.Editor, sender));
            if (file is null) return;
            bool dirty = file.IsDirty;
            if (!_relativeCssDirtyState.TryGetValue(file.Path, out bool wasDirty) || wasDirty != dirty)
            {
                _relativeCssDirtyState[file.Path] = dirty;
                RefreshFormFileLabels();
            }
            SelectSourceFile(CurrentSourceFileValue(), updateLayout: false);
            RefreshAddPresentation();
            _statusMessage = "Stylesheet changed. Apply to update the preview; Save writes linked HTML and dirty CSS.";
            RefreshStatusLines();
        }

        private void UndoSelectedSource()
        {
            (_showingCssSource ? _relativeCssSession.ActiveFile?.History : _sourceHistory)?.Undo();
        }

        private void RedoSelectedSource()
        {
            (_showingCssSource ? _relativeCssSession.ActiveFile?.History : _sourceHistory)?.Redo();
        }

        private Button FindButton(string caption) => _chromeControls.OfType<Button>().First(button => button.Caption == caption);
        private Button AddButton(string caption, EventHandler click)
        {
            var button = new Button(caption); button.Click += click; return button;
        }

        private void Open()
        {
            if (_pendingDecision != PendingDecision.None) return;
            string path;
            DesignerSourceFile.Snapshot? sourceSnapshot = null;
            try
            {
                string requestedPath = _path.Text.Trim();
                path = _projectRoot is null ? Path.GetFullPath(requestedPath) :
                    RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, requestedPath);
                if (CatalogueMode && !string.Equals(path, _sourceSessionPath, StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus("This CSS catalogue is scoped to the HTML file opened at startup.");
                    return;
                }
                if (PreserveSource) sourceSnapshot = ReadPreservedSource(path);
                else sourceSnapshot = ReadOpenSource(path);
            }
            catch (Exception error) { SetStatus(error.Message); return; }
            if (HasUnsavedSource)
            {
                _pendingOpenPath = path;
                _pendingOpenSnapshot = _projectRoot is null ? null : sourceSnapshot;
                _pendingDecision = PendingDecision.Open;
                ShowPrompt($"Save source changes before opening {Path.GetFileName(path)}?");
                return;
            }
            CompleteOpen(path, sourceSnapshot);
        }

        private void CompleteOpen(string path, DesignerSourceFile.Snapshot? sourceSnapshot = null, bool discardChanges = false)
        {
            string source;
            bool sourceHasUtf8Bom = false;
            try
            {
                if (sourceSnapshot is null && _projectRoot is not null &&
                    _pendingOpenPath is not null && TryPathEquals(_pendingOpenPath, path))
                    sourceSnapshot = _pendingOpenSnapshot;
                if (_projectRoot is not null)
                    path = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, path);
                if (PreserveSource)
                {
                    sourceSnapshot ??= ReadPreservedSource(path);
                    source = sourceSnapshot.Source!;
                    sourceHasUtf8Bom = sourceSnapshot.HasUtf8Bom;
                }
                else
                {
                    sourceSnapshot ??= ReadOpenSource(path);
                    source = sourceSnapshot.Source!;
                    sourceHasUtf8Bom = sourceSnapshot.HasUtf8Bom;
                }
            }
            catch (Exception error) { SetStatus(error.Message); return; }
            if (_pendingDecision == PendingDecision.Open) ClearPendingPrompt();
            _pendingOpenSnapshot = null;
            // A same-path refresh keeps the last applied CSS inputs if compilation fails.
            if (discardChanges && _sourcePath is not null && PathEquals(path, _sourcePath))
                DiscardStylesheetsToDiskBaseline();
            string opened = $"Opened {Path.GetFileName(path)}.";
            LoadSource(source, path, opened,
                clearHistory: true, sourceHasUtf8Bom: sourceHasUtf8Bom,
                sourceSnapshot: sourceSnapshot);
        }

        private static DesignerSourceFile.Snapshot ReadOpenSource(string path)
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".htm")) throw new InvalidDataException("Open requires an .html or .htm source path.");
            if (!File.Exists(path)) throw new FileNotFoundException("HTML source was not found.", path);
            return DesignerSourceFile.Capture(path, HtmlSourceMaximumBytes);
        }

        private static DesignerSourceFile.Snapshot ReadPreservedSource(string path)
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".htm"))
                throw new InvalidDataException("Open requires an .html or .htm source path.");
            if (!File.Exists(path)) throw new FileNotFoundException("HTML source was not found.", path);
            DesignerSourceFile.Snapshot snapshot = DesignerSourceFile.CaptureStrictUtf8(path, HtmlSourceMaximumBytes);
            if (!snapshot.IsUtf8)
                throw new InvalidDataException("Preserve-source Open requires valid UTF-8 HTML.");
            return snapshot;
        }

        private void LoadSource(string source, string path, string message, bool clearHistory, bool sourceIsSaved = true,
            bool sourceHasUtf8Bom = false, DesignerSourceFile.Snapshot? sourceSnapshot = null)
        {
            if (PreserveSource)
            {
                LoadPreservedSource(source, path, SourceLoadedStatus(message), clearHistory, sourceIsSaved,
                    sourceHasUtf8Bom, sourceSnapshot);
                return;
            }
            CompiledUiDescription? parsed = null;
            string fullPath = Path.GetFullPath(path);
            bool samePath = _sourcePath is not null && string.Equals(fullPath, _sourcePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            bool retainCurrentPreview = _description is not null && _lastAppliedText is not null;
            bool previousRelativeCssSourceOnly = _relativeCssSourceOnly;
            SetSourceText(source, clearHistory);
            _path.Text = fullPath;
            bool candidateCommitted = false;
            IReadOnlyList<RelativeCssInput> cssInputsRead = [];
            RefreshEditor();
            try
            {
                DesignerCompileResult compileResult = CompileSource(source, fullPath, inputs => cssInputsRead = inputs,
                    useCurrentCssDrafts: samePath);
                cssInputsRead = compileResult.RelativeCssInputs;
                parsed = compileResult.Description;
                ValidateWithTemporaryPreview(parsed);
                CompiledUiDescription compiled = parsed;
                var candidate = CreatePreviewDocument(compiled);
                int firstIndex = Array.IndexOf(compiled.Nodes.ToArray(), FirstSelectable(compiled)!);
                if (firstIndex < 0) firstIndex = compiled.RootNodeIndex;
                ReplaceDocument(candidate, () =>
                {
                    candidateCommitted = true;
                    _pendingOpenSourcePath = null;
                    _pendingOpenSourceBaseline = null;
                    _sourcePath = fullPath;
                    if (sourceSnapshot is not null) _sourceFileBaseline = sourceSnapshot;
                    else if (!samePath) _sourceFileBaseline = null;
                    _preserveSourceHasUtf8Bom = sourceHasUtf8Bom;
                    _lastSavedText = sourceIsSaved ? source : null;
                    if (!samePath && !CatalogueMode)
                    {
                        _relativeCssSessionActive = false;
                        ResetRelativeCssSession();
                    }
                    bool hasOpenedRelativeCssBaseline = _projectRoot is null && !PreserveSource && !CatalogueMode &&
                        sourceSnapshot is { Exists: true } && PathEquals(sourceSnapshot.FullPath, fullPath);
                    if (!samePath)
                        _openedRelativeCssSaveBackPath = hasOpenedRelativeCssBaseline && compileResult.RelativeCssInputs.Count > 0
                            ? fullPath : null;
                    else if (hasOpenedRelativeCssBaseline && compileResult.RelativeCssInputs.Count > 0)
                        _openedRelativeCssSaveBackPath = fullPath;
                    if (compileResult.RelativeCssInputs.Count > 0) _relativeCssSessionActive = true;
                    _sourceOnlyRefreshDiagnostic = null;
                    _lastAppliedRelativeCssSourceOnly = _relativeCssSourceOnly;
                    _description = compiled;
                    _hasModelBindings = compileResult.BindingPlan is not null;
                    _lastAppliedText = source;
                    PublishPartialProvenance(compileResult);
                    _selectedNodeIndex = firstIndex;
                    _page = 0;
                    if (!CatalogueMode) PublishRelativeCssInputs(compileResult.RelativeCssInputs);
                });
                ApplyLayout(_lastViewport);
                RefreshEditor(); SetStatus(SourceLoadedStatus(message));
                RefreshRelativeCssModeControls();
            }
            catch (Exception error)
            {
                if (!candidateCommitted)
                {
                    _pendingOpenSourcePath = retainCurrentPreview && !samePath ? fullPath : null;
                    _pendingOpenSourceBaseline = _pendingOpenSourcePath is null ? null : sourceSnapshot;
                }
                string failureMessage = FormatSourceError(error, parsed);
                if (samePath && _lastAppliedRelativeCssSourceOnly && !_relativeCssSourceOnly)
                    _relativeCssSourceOnly = true;
                if (!candidateCommitted)
                    _relativeCssSourceOnly = retainCurrentPreview ? _lastAppliedRelativeCssSourceOnly : previousRelativeCssSourceOnly;
                if (!candidateCommitted)
                {
                    if (!retainCurrentPreview)
                    {
                        bool hadPreviousPreview = _description is not null || _lastAppliedText is not null;
                        if (hadPreviousPreview)
                        {
                            _description = null; _lastAppliedText = null; _selectedNodeIndex = null;
                            _hasModelBindings = false;
                            _appliedHtmlPartials = [];
                            _appliedHtmlPartialNodes = new Dictionary<int, HtmlPartialNodeMetadata>();
                            ReplaceWithEmptyContent();
                        }
                        _lastAppliedRelativeCssSourceOnly = sourceIsSaved && _relativeCssSourceOnly;
                        bool adoptOpenedSource = !samePath && sourceSnapshot is { Exists: true };
                        if (adoptOpenedSource)
                        {
                            _sourcePath = fullPath;
                            _sourceFileBaseline = sourceSnapshot;
                            _lastSavedText = source;
                            _preserveSourceHasUtf8Bom = sourceHasUtf8Bom;
                            _relativeCssSessionActive = false;
                            _showingCssSource = false;
                            ResetRelativeCssSession();
                        }
                        if (!CatalogueMode && !PreserveSource)
                            RecoverRelativeCssInputs(cssInputsRead, error);
                    }
                    if (retainCurrentPreview)
                        _sourceOnlyRefreshDiagnostic = failureMessage;
                }
                SelectSourceFile(CurrentSourceFileValue(), updateLayout: false);
                ApplyLayout(_lastViewport);
                RefreshEditor(); SetStatus(failureMessage);
                RefreshRelativeCssModeControls();
            }
        }

        private void LoadPreservedSource(string source, string path, string message, bool clearHistory,
            bool sourceIsSaved, bool sourceHasUtf8Bom, DesignerSourceFile.Snapshot? sourceSnapshot)
        {
            string fullPath = Path.GetFullPath(path);
            if (IsKnownPartialPath(fullPath))
            {
                if (_description is not null || _lastAppliedText is not null) ReplaceWithEmptyContent();
                _description = null;
                _selectedNodeIndex = null;
                _hasModelBindings = false;
                _appliedHtmlPartials = [];
                _appliedHtmlPartialNodes = new Dictionary<int, HtmlPartialNodeMetadata>();
                _sourcePath = fullPath;
                _path.Text = fullPath;
                _preserveSourceHasUtf8Bom = sourceHasUtf8Bom;
                _sourceFileBaseline = sourceSnapshot;
                _lastSavedText = sourceIsSaved ? source : null;
                _lastAppliedText = null;
                SetSourceText(source, clearHistory);
                RefreshEditor();
                SetStatus("Shared partial source. Save here, then Apply in the containing form.");
                return;
            }
            CompiledUiDescription? parsed = null;
            bool committed = false;
            bool retainCurrentPreview = CatalogueMode && _description is not null && _lastAppliedText is not null;
            try
            {
                DesignerCompileResult compileResult = CompileSource(source, fullPath);
                parsed = compileResult.Description;
                ValidateWithTemporaryPreview(parsed);
                var candidate = CreatePreviewDocument(parsed);
                int selectedIndex = Array.IndexOf(parsed.Nodes.ToArray(), FirstSelectable(parsed)!);
                if (selectedIndex < 0) selectedIndex = parsed.RootNodeIndex;
                ReplaceDocument(candidate, () =>
                {
                    committed = true;
                    if (CatalogueMode) _sourceOnlyRefreshDiagnostic = null;
                    _sourcePath = fullPath;
                    _path.Text = fullPath;
                    _preserveSourceHasUtf8Bom = sourceHasUtf8Bom;
                    if (sourceSnapshot is not null) _sourceFileBaseline = sourceSnapshot;
                    _lastSavedText = sourceIsSaved ? source : null;
                    _lastAppliedText = source;
                    PublishPartialProvenance(compileResult);
                    _description = parsed;
                    _selectedNodeIndex = selectedIndex;
                    _page = 0;
                    SetSourceText(source, clearHistory);
                });
                RefreshEditor();
                SetStatus(message);
            }
            catch (Exception error)
            {
                string failureMessage = FormatSourceError(error, parsed);
                bool updateSource = CatalogueMode || _description is null && _lastAppliedText is null;
                if (!committed && updateSource)
                {
                    bool adoptingDifferentRootedSource = _projectRoot is not null && sourceSnapshot is { Exists: true } &&
                        (_sourceFileBaseline is null || !PathEquals(_sourceFileBaseline.FullPath, fullPath));
                    _sourcePath = fullPath;
                    _path.Text = fullPath;
                    _preserveSourceHasUtf8Bom = sourceHasUtf8Bom;
                    if (adoptingDifferentRootedSource) _sourceFileBaseline = sourceSnapshot;
                    _lastSavedText = sourceIsSaved ? source : null;
                    SetSourceText(source, clearHistory);
                    if (!retainCurrentPreview) _selectedNodeIndex = null;
                    if (LinkedPreserveSource && retainCurrentPreview)
                        _sourceOnlyRefreshDiagnostic = failureMessage;
                }
                RefreshEditor();
                SetStatus(committed ? $"Preview/source replacement committed; cleanup reported: {error.Message}" : failureMessage);
            }
        }

        private DesignerCompileResult CompileSource(string source, string path,
            Action<IReadOnlyList<RelativeCssInput>>? relativeCssInputsReadOnFailure = null, bool useCurrentCssDrafts = true)
        {
            HtmlBindingPlan? bindingPlan = null;
            if (CatalogueMode)
            {
                var reader = new CssCatalogueFileReader();
                HtmlUiCompiler.CssCatalogueEntry[] entries = _cssInputs
                    .Select(input => new HtmlUiCompiler.CssCatalogueEntry(input.Identity, reader.Read(input.Path, $"CSS source '{input.Identity}'")))
                    .ToArray();
                CompiledUiDescription description = HtmlUiCompiler.CompileWithCssCatalogue(source, _documentIdentity!, entries,
                    includeSourceMap: true, bindings: plan => bindingPlan = plan);
                return new DesignerCompileResult(description, [], [], [], bindingPlan);
            }
            if (PreserveSource && _projectRoot is null)
            {
                CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(source, path, includeSourceMap: true,
                    bindings: plan => bindingPlan = plan);
                return new DesignerCompileResult(description, [], [], [], bindingPlan);
            }
            _relativeCssSourceOnly = false;
            bool relativeCssObserved = false;
            try
            {
                var result = DesignerFormCompiler.Compile(source, path, _projectRoot, _project,
                    useCurrentCssDrafts ? _relativeCssSession.GetDirtyDrafts() : null,
                    relativeCssReferenceObserved: () => relativeCssObserved = true,
                    onFailure: relativeCssInputsReadOnFailure);
                _relativeCssSourceOnly = relativeCssObserved;
                return new DesignerCompileResult(result.Description, result.Inputs, result.HtmlPartials, result.PartialNodes, result.BindingPlan);
            }
            catch
            {
                _relativeCssSourceOnly = relativeCssObserved;
                throw;
            }
        }

        private DesignerCompileResult CompileRelativeHtmlEdit(string source, string path)
        {
            if (!RelativeCssEditMode)
                throw new InvalidOperationException("Relative HTML edit compilation requires an applied linked CSS session.");
            var frozenInputs = _relativeCssSession.AppliedInputs.ToDictionary(input => input.Path,
                input => new RelativeCssDraft(input.Text, input.HasUtf8Bom),
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var result = DesignerFormCompiler.Compile(source, path, _projectRoot, _project, frozenInputs, freezeCss: true);
            return new DesignerCompileResult(result.Description, result.Inputs, result.HtmlPartials, result.PartialNodes, result.BindingPlan);
        }

        private CompiledUiDescription CompileEditedHtml(string source, string path) =>
            _projectRoot is null
                ? HtmlUiCompiler.Compile(source, path, includeSourceMap: true)
                : CompileSource(source, path).Description;

        private bool ApplySource()
        {
            if (IsKnownPartialSource)
            {
                SetStatus("Save this shared partial, then Apply the containing form to preview it.");
                return false;
            }
            if (PreserveSource)
            {
                return ApplyPreservedSource();
            }
            string source = _source.Text;
            string path = _path.Text.Trim();
            bool sameAppliedPath = _sourcePath is not null && TryPathEquals(_sourcePath, path);
            if (!sameAppliedPath && _relativeCssSession.Files.Any(file => file.IsDirty))
            {
                SetStatus("Apply cannot switch HTML files while linked CSS has unsaved edits. Restore the current path and Save or Discard the CSS draft, or use Open and its existing prompt.");
                return false;
            }
            bool applyingPendingOpen = _pendingOpenSourcePath is not null && TryPathEquals(_pendingOpenSourcePath, path);
            DesignerSourceFile.Snapshot? pendingOpenBaseline = applyingPendingOpen ? _pendingOpenSourceBaseline : null;
            CompiledUiDescription? parsed = null;
            bool candidateCommitted = false;
            IReadOnlyList<RelativeCssInput> cssInputsRead = [];
            try
            {
                DesignerCompileResult compileResult = CompileSource(source, path, inputs => cssInputsRead = inputs,
                    useCurrentCssDrafts: sameAppliedPath);
                cssInputsRead = compileResult.RelativeCssInputs;
                parsed = compileResult.Description;
                bool documentEnvelope = DesignerSourceEdits.IsHtmlEnvelope(source);
                bool willNormalise = !SourceOnly && _project is null && compileResult.BindingPlan is null && (!RelativeCssEditMode || !sameAppliedPath) &&
                    compileResult.HtmlPartials.Count == 0 && compileResult.RelativeCssInputs.Count == 0 && !documentEnvelope;
                bool prepareLinkedApplyOnLivePreview = (CatalogueMode || RelativeCssEditMode) && !willNormalise;
                if (!prepareLinkedApplyOnLivePreview) ValidateWithTemporaryPreview(parsed);
                string appliedSource = source;
                CompiledUiDescription compiled = parsed;
                if (willNormalise)
                {
                    appliedSource = HtmlSourceWriter.Write(parsed, authoredSource: source, authoredDescription: parsed);
                    compiled = CompileEditedHtml(appliedSource, path);
                }
                prepareLinkedApplyOnLivePreview &= ReferenceEquals(compiled, parsed);
                (int selectedIndex, int selectedPage) = MapSelectionForApply(compiled, compileResult.PartialNodes);
                DesignerFrameStyles frameStyles = PrepareFrameStyles(_appliedFrameSettings,
                    compileResult.RelativeCssInputs, compileResult.HtmlPartials.Select(partial => partial.Path));
                RelativeCssPublication? cssPublication = !CatalogueMode && !PreserveSource
                    ? PrepareRelativeCssPublication(compileResult.RelativeCssInputs, frameStyles)
                    : null;
                var candidate = CreatePreviewDocument(compiled, frameStyles.AppThemeStyleSheets);
                bool sourceUpdatedByApply = !(SourceOnly || RelativeCssEditMode && sameAppliedPath ||
                    compileResult.HtmlPartials.Count != 0 || compileResult.RelativeCssInputs.Count != 0);
                bool preserveSourceHistory = sourceUpdatedByApply && sameAppliedPath;
                Action? beforePreviewRetirement = preserveSourceHistory
                    ? () => ReplaceSourceBeforePreviewRetirement(source, appliedSource)
                    : prepareLinkedApplyOnLivePreview ? RetireDragSourceForValidatedReplacement : null;
                ReplaceDocument(candidate, () =>
                {
                    candidateCommitted = true;
                    string fullPath = Path.GetFullPath(path);
                    if (!sameAppliedPath)
                    {
                        _sourcePath = fullPath;
                        _sourceFileBaseline = applyingPendingOpen ? pendingOpenBaseline : null;
                        _lastSavedText = applyingPendingOpen ? pendingOpenBaseline?.Source : null;
                        _openedRelativeCssSaveBackPath = null;
                        if (!CatalogueMode && !PreserveSource)
                        {
                            _relativeCssSessionActive = false;
                            ResetRelativeCssSession();
                        }
                    }
                    _pendingOpenSourcePath = null;
                    _pendingOpenSourceBaseline = null;
                    if (_projectRoot is null && !PreserveSource && !CatalogueMode &&
                        _sourceFileBaseline is { Exists: true } baseline && PathEquals(baseline.FullPath, path) &&
                        compileResult.RelativeCssInputs.Count > 0)
                        _openedRelativeCssSaveBackPath = Path.GetFullPath(path);
                    if (compileResult.RelativeCssInputs.Count > 0) _relativeCssSessionActive = true;
                    _sourceOnlyRefreshDiagnostic = null;
                    _lastAppliedRelativeCssSourceOnly = _relativeCssSourceOnly;
                    _description = compiled;
                    _hasModelBindings = compileResult.BindingPlan is not null;
                    PublishPartialProvenance(compileResult);
                    _selectedNodeIndex = selectedIndex;
                    _page = selectedPage;
                    if (!sourceUpdatedByApply)
                    {
                        _lastAppliedText = source;
                        _sourceOnlyRefreshDiagnostic = null;
                    }
                    else
                    {
                        if (preserveSourceHistory) EnsureSourceMatchesCandidate(appliedSource);
                        else SetSourceText(appliedSource, clearHistory: true);
                        _lastAppliedText = appliedSource;
                    }
                    if (cssPublication is not null) PublishRelativeCssInputs(cssPublication);
                }, beforePreviewRetirement, frameStyles);
                ApplyLayout(_lastViewport);
                RefreshEditor(); SetStatus(RelativeCssEditMode && sameAppliedPath
                    ? "HTML and linked CSS applied; the authored HTML source was preserved."
                    : compileResult.HtmlPartials.Count != 0 ? "Source applied to the preview; caller HTML and partial placements were preserved exactly."
                    : compileResult.RelativeCssInputs.Count != 0 ? "Source applied to the preview; caller HTML and linked CSS inputs were preserved exactly."
                    : documentEnvelope ? "Document source applied to the preview; the HTML envelope, metadata and styles were preserved."
                    : SourceOnly ? "Source applied to the preview; HTML was preserved."
                    : "Source applied to the preview. Save writes the normalised source.");
                RefreshRelativeCssModeControls();
                return candidateCommitted;
            }
            catch (Exception error)
            {
                if (!candidateCommitted && !CatalogueMode && !PreserveSource &&
                    _description is null && _lastAppliedText is null)
                    RecoverRelativeCssInputs(cssInputsRead, error);
                SelectSourceFile(CurrentSourceFileValue(), updateLayout: false);
                ApplyLayout(_lastViewport);
                RefreshEditor();
                string message = FormatSourceError(error, parsed);
                if (_lastAppliedRelativeCssSourceOnly && !_relativeCssSourceOnly)
                    _relativeCssSourceOnly = true;
                bool retainedPreview = !candidateCommitted && _description is not null && _lastAppliedText is not null;
                if (retainedPreview)
                    _sourceOnlyRefreshDiagnostic = message;
                SetStatus(message);
                RefreshRelativeCssModeControls();
                return candidateCommitted;
            }
        }

        private bool ApplyPreservedSource()
        {
            if (IsKnownPartialSource)
            {
                SetStatus("Save this shared partial, then Apply the containing form to preview it.");
                return false;
            }
            string source = _source.Text;
            string path = _sourcePath ?? _path.Text.Trim();
            CompiledUiDescription? parsed = null;
            bool committed = false;
            try
            {
                DesignerCompileResult compileResult = CompileSource(source, path);
                parsed = compileResult.Description;
                bool prepareLinkedApplyOnLivePreview = LinkedPreserveSource;
                if (!prepareLinkedApplyOnLivePreview) ValidateWithTemporaryPreview(parsed);
                (int selectedIndex, int selectedPage) = MapSelectionForApply(parsed, compileResult.PartialNodes);
                var candidate = CreatePreviewDocument(parsed);
                ReplaceDocument(candidate, () =>
                {
                    committed = true;
                    if (LinkedPreserveSource) _sourceOnlyRefreshDiagnostic = null;
                    _description = parsed;
                    _hasModelBindings = compileResult.BindingPlan is not null;
                    PublishPartialProvenance(compileResult);
                    _lastAppliedText = source;
                    _selectedNodeIndex = selectedIndex;
                    _page = selectedPage;
                }, prepareLinkedApplyOnLivePreview ? RetireDragSourceForValidatedReplacement : null);
                RefreshEditor();
                SetStatus(LinkedPreserveSource
                    ? "Linked CSS reread from disk. Exact HTML applied to the preview without normalising it."
                    : "Raw source applied; the preview and source map match the exact editor text.");
                return committed;
            }
            catch (Exception error)
            {
                RefreshEditor();
                string message = committed
                    ? $"Preview/source replacement committed; cleanup reported: {error.Message}"
                    : FormatSourceError(error, parsed);
                if (!committed && LinkedPreserveSource && _description is not null && _lastAppliedText is not null)
                    _sourceOnlyRefreshDiagnostic = message;
                SetStatus(message);
                return committed;
            }
        }

        private static string FormatSourceError(Exception error, CompiledUiDescription? original)
        {
            if (original?.SourceMap is null ||
                !LayoutDiagnostics.TryGetFailureDetails(error, out LayoutFailureDetails? details))
                return error.Message;
            int nodeIndex = original.RootNodeIndex;
            for (int pathIndex = 1; pathIndex < details.TreePath.Count; pathIndex++)
            {
                int contentIndex = details.TreePath[pathIndex];
                if ((uint)contentIndex >= (uint)original.Nodes[nodeIndex].Content.Count ||
                    original.Nodes[nodeIndex].Content[contentIndex] is not CompiledContent.Node child)
                    return error.Message;
                nodeIndex = child.Index;
            }
            CompiledSourceLocation? location = details.StyleSource is { } source ? source.Origin switch
            {
                StyleOrigin.Inline => original.SourceMap.Locations.FirstOrDefault(item =>
                    item.Kind == CompiledSourceRecordKind.InlineDeclaration && item.OwnerIndex == nodeIndex && item.ItemIndex == source.DeclarationOrder),
                StyleOrigin.Author => original.SourceMap.Locations.FirstOrDefault(item =>
                    item.Kind == CompiledSourceRecordKind.RuleDeclaration && item.OwnerIndex == source.RuleOrder && item.ItemIndex == source.DeclarationOrder),
                _ => null
            } : null;
            location ??= nodeIndex < 0 ? null : original.SourceMap.Locations.FirstOrDefault(item =>
                item.Kind == CompiledSourceRecordKind.Node && item.OwnerIndex == nodeIndex);
            if (location is null) return error.Message;
            return $"{location.File}({location.Line},{location.Column}): {error.Message}";
        }

        private void ValidateWithTemporaryPreview(CompiledUiDescription description,
            IReadOnlyList<StyleSheet>? themeSheets = null)
        {
            ApplicationDocument candidate = CreatePreviewDocument(description, themeSheets);
            UiRoot initialRoot = CreateEmptyPreviewRoot();
            UiPreview? validation = null;
            try
            {
                validation = _rendering.CreatePreview(initialRoot, _preview.Viewport);
                UiRoot detached = validation.ReplaceContent(candidate.Root);
                detached.Dispose();
            }
            finally
            {
                try { validation?.Dispose(); }
                finally
                {
                    try { if (!candidate.Root.IsDisposed) candidate.DetachAndDispose(); }
                    finally { if (!initialRoot.IsDisposed) initialRoot.Dispose(); }
                }
            }
        }

        private ApplicationDocument CreatePreviewDocument(CompiledUiDescription description,
            IReadOnlyList<StyleSheet>? themeSheets = null)
        {
            ApplicationDocument candidate = ApplicationDocument.CreateForDesigner(description, InertHandlers(description), CreateFileBrowserPreview);
            try
            {
                candidate.Root.ResolveAllStyles = true;
                candidate.Root.SetThemeStyleSheets(themeSheets ?? _appliedAppThemeStyleSheets);
                return candidate;
            }
            catch
            {
                candidate.Dispose();
                throw;
            }

        }

        private DesignerFrameSettings ReadRequestedFrameSettings()
        {
            UiFrameMode mode = _frameModeSelector.SelectedValue switch
            {
                "gubb-drawn" => UiFrameMode.GubbDrawn,
                "native" => UiFrameMode.Native,
                "frameless" => UiFrameMode.Frameless,
                _ => throw new InvalidDataException("Choose a supported preview frame mode.")
            };
            string title = _frameTitleField.Text.Trim();
            if (title.Length == 0 || title.Length > 256 || title.Any(char.IsControl))
                throw new InvalidDataException("The preview title must contain 1 to 256 printable characters.");
            string theme = _frameThemeSelector.SelectedValue ?? throw new InvalidDataException("Choose a supplied theme.");
            bool active = _frameActiveSelector.SelectedValue switch
            {
                "active" => true,
                "inactive" => false,
                _ => throw new InvalidDataException("Choose active or inactive caption state.")
            };
            static int State(DropDownList selector) => selector.SelectedValue switch
            {
                "0" => 0, "1" => 1, "2" => 2, "3" => 3,
                _ => throw new InvalidDataException("Choose a valid caption-button inspection state.")
            };
            string? appPath = string.IsNullOrWhiteSpace(_appThemeCssPathField.Text) ? null : ResolveDesignerCssPath(_appThemeCssPathField.Text);
            string? framePath = string.IsNullOrWhiteSpace(_frameCssPathField.Text) ? null : ResolveDesignerCssPath(_frameCssPathField.Text);
            return new DesignerFrameSettings(mode, title, theme, active, State(_frameHoverSelector), State(_framePressSelector), appPath, framePath);
        }

        private string ResolveDesignerCssPath(string path, IEnumerable<string>? candidatePartialPaths = null)
        {
            string fullPath = CssCatalogueFileReader.ResolveCssPath(path.Trim());
            fullPath = _projectRoot is null ? fullPath : RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, fullPath);
            string[] protectedPaths = new[] { _sourcePath, _path.Text.Trim() }
                .Where(value => !string.IsNullOrWhiteSpace(value)).Cast<string>()
                .Concat(_appliedHtmlPartials.Select(input => input.Path))
                .Concat(candidatePartialPaths ?? []).ToArray();
            if (FilePathIdentity.PathsAliasAny(fullPath, protectedPaths))
                throw new InvalidDataException("A Designer app-theme or frame stylesheet cannot alias the HTML form or one of its included partials.");
            return fullPath;
        }

        private DesignerFrameStyles PrepareFrameStyles(DesignerFrameSettings settings,
            IReadOnlyList<RelativeCssInput>? candidateLinkedInputs = null,
            IEnumerable<string>? candidatePartialPaths = null)
        {
            StyleSheet theme = ResolveSuppliedTheme(settings.ThemeName);
            StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var inputsByPath = new Dictionary<string, RelativeCssInput>(comparer);
            if (candidateLinkedInputs is not null)
                foreach (RelativeCssInput input in candidateLinkedInputs)
                    inputsByPath[CssCatalogueFileReader.ResolveCssPath(input.Path)] = input;
            else
                foreach (RelativeCssInput input in _relativeCssSession.AppliedInputs)
                {
                    string inputPath = CssCatalogueFileReader.ResolveCssPath(input.Path);
                    RelativeCssFile? file = _relativeCssSession.Files.FirstOrDefault(candidate => comparer.Equals(candidate.Path, inputPath));
                    inputsByPath[inputPath] = file is { IsDirty: true } ? input with { Text = file.Editor.Text } : input;
                }

            var compiled = new Dictionary<string, (CompiledUiDescription Description, StyleSheet Sheet)>(comparer);
            var configuredInputs = new List<RelativeCssInput>();
            (CompiledUiDescription Description, StyleSheet Sheet)? Load(string? configuredPath, string identity)
            {
                if (configuredPath is null) return null;
                string fullPath = ResolveDesignerCssPath(configuredPath, candidatePartialPaths);
                RelativeCssInput disk = DesignerFrameConfiguration.ReadCssInput(fullPath, identity);
                RelativeCssFile? existing = _relativeCssSession.Files.FirstOrDefault(file => comparer.Equals(file.Path, fullPath));
                if (!inputsByPath.TryGetValue(fullPath, out RelativeCssInput? input))
                {
                    input = existing is { IsDirty: true } ? disk with { Text = existing.Editor.Text } : disk;
                    inputsByPath.Add(fullPath, input);
                }
                else if (existing is { IsDirty: true } && !input.IsSuppliedDraft)
                    input = disk with { Text = existing.Editor.Text };
                if (!configuredInputs.Any(existing => comparer.Equals(existing.Path, fullPath)))
                    configuredInputs.Add(input.IsSuppliedDraft ? disk : input);
                if (compiled.TryGetValue(fullPath, out var existingCompiled)) return existingCompiled;
                var result = DesignerFrameConfiguration.CompileCss(input.Text, fullPath);
                compiled.Add(fullPath, result);
                return result;
            }

            var appCss = Load(settings.AppThemeCssPath, "designer-app-theme");
            var frameCss = Load(settings.FrameCssPath, "designer-frame-theme");
            StyleSheet[] appThemeSheets = appCss is null ? [theme] : [theme, appCss.Value.Sheet];
            StyleSheet[]? frameSheets = frameCss is null ? null : [theme, frameCss.Value.Sheet];
            return new DesignerFrameStyles(settings, appThemeSheets, frameSheets,
                appCss?.Description, frameCss?.Description, Array.AsReadOnly(configuredInputs.ToArray()));
        }

        private DesignerFramePreview.PreparedConfiguration PrepareFrameDrawing(DesignerFrameStyles styles) =>
            _framePreview.PrepareConfiguration(styles.Settings.Mode, styles.AppThemeStyleSheets, styles.FrameStyleSheets,
                _frameClientRequest, _window?.Geometry?.Scale ?? 1, styles.Settings.Title, styles.Settings.Active,
                styles.Settings.HoveredButton, styles.Settings.PressedButton);

        private void ApplyFrameSettings()
        {
            if (_promptVisible) return;
            try
            {
                DesignerFrameSettings candidateSettings = ReadRequestedFrameSettings();
                DesignerFrameStyles candidate = PrepareFrameStyles(candidateSettings);
                if (_description is { } description)
                    ValidateWithTemporaryPreview(description, candidate.AppThemeStyleSheets);
                DesignerFramePreview.PreparedConfiguration frame = PrepareFrameDrawing(candidate);
                RelativeCssInput[] linkedInputs = _relativeCssSession.AppliedInputs.Where(input =>
                    _relativeCssSession.Files.FirstOrDefault(file => PathEquals(file.Path, input.Path)) is { } file &&
                    (file.Roles & RelativeCssRole.Linked) != 0).ToArray();
                RelativeCssPublication cssPublication = PrepareRelativeCssPublication(linkedInputs, candidate);
                _preview.ContentRoot.SetThemeStyleSheets(candidate.AppThemeStyleSheets);
                _appliedFrameSettings = candidate.Settings;
                _appliedAppThemeStyleSheets = candidate.AppThemeStyleSheets;
                _appliedFrameStyleSheets = candidate.FrameStyleSheets;
                _appliedAppThemeCss = candidate.AppThemeCss;
                _appliedFrameCss = candidate.FrameCss;
                _framePreview.PublishConfiguration(frame);
                RememberPublishedFrame(FrameKey(candidate.Settings, candidate.AppThemeStyleSheets, candidate.FrameStyleSheets));
                _appThemeCssPathField.Text = candidate.Settings.AppThemeCssPath ?? string.Empty;
                _frameCssPathField.Text = candidate.Settings.FrameCssPath ?? string.Empty;
                PublishRelativeCssInputs(cssPublication);
                ApplyLayout(_lastViewport);
                SetStatus("Preview frame and theme settings applied; caption controls remain inert.");
            }
            catch (Exception error)
            {
                SetStatus($"Frame or theme settings were not applied: {error.Message}");
            }
        }

        private void ReplaceDocument(ApplicationDocument candidate, Action? onCommitted = null,
            Action? beforePreviewRetirement = null, DesignerFrameStyles? frameStyles = null)
        {
            DesignerFrameStyles styles;
            DesignerFramePreview.PreparedConfiguration frame;
            try
            {
                styles = frameStyles ?? PrepareFrameStyles(_appliedFrameSettings);
                candidate.Root.SetThemeStyleSheets(styles.AppThemeStyleSheets);
                frame = PrepareFrameDrawing(styles);
            }
            catch (Exception primaryError)
            {
                try { candidate.Dispose(); }
                catch (Exception cleanupError)
                { throw new AggregateException("Designer frame preparation failed, and candidate disposal also failed.", primaryError, cleanupError); }
                throw;
            }
            ReplaceContent(candidate.Root, candidate, () =>
            {
                if (frameStyles is not null)
                {
                    _appliedFrameSettings = styles.Settings;
                    _appliedAppThemeStyleSheets = styles.AppThemeStyleSheets;
                    _appliedFrameStyleSheets = styles.FrameStyleSheets;
                    _appliedAppThemeCss = styles.AppThemeCss;
                    _appliedFrameCss = styles.FrameCss;
                }
                _framePreview.PublishConfiguration(frame);
                RememberPublishedFrame(FrameKey(styles.Settings, styles.AppThemeStyleSheets, styles.FrameStyleSheets));
                onCommitted?.Invoke();
            }, beforePreviewRetirement);
        }

        private void ReplaceWithEmptyContent() => ReplaceContent(CreateEmptyPreviewRoot(), null);

        private static UiRoot CreateEmptyPreviewRoot()
        {
            var root = new UiRoot();
            root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
            return root;
        }

        private void ReplaceContent(UiRoot candidateRoot, ApplicationDocument? candidateDocument, Action? onCommitted = null,
            Action? beforePreviewRetirement = null)
        {
            if (beforePreviewRetirement is null)
            {
                RetireDragSource();
                unchecked { _dragRevision++; }
            }
            bool beforePreviewRetirementInvoked = false;
            Action? guardedBeforePreviewRetirement = beforePreviewRetirement is null ? null : () =>
            {
                beforePreviewRetirementInvoked = true;
                beforePreviewRetirement();
            };
            Exception? linkedReplacementFailure = null;
            try
            {
            UiRoot previousRoot = _preview.ContentRoot;
            ApplicationDocument? previousDocument = _document;
            UiRoot detached = previousRoot;
            Exception? replacementError = null;
            try
            {
                detached = beforePreviewRetirement is null
                    ? _preview.ReplaceContent(candidateRoot)
                    : _preview.ReplaceContentForDesigner(candidateRoot, guardedBeforePreviewRetirement!);
            }
            catch (Exception error)
            {
                if (_preview.IsDisposed)
                {
                    try
                    {
                        if (candidateDocument is not null) candidateDocument.Dispose();
                        else if (!candidateRoot.IsDisposed) candidateRoot.Dispose();
                    }
                    catch (Exception cleanupError)
                    { throw new AggregateException("Preview replacement failed after preview disposal, and candidate cleanup failed.", error, cleanupError); }
                    throw;
                }
                if (!ReferenceEquals(_preview.ContentRoot, candidateRoot))
                {
                    try
                    {
                        if (!candidateRoot.IsDisposed)
                        {
                            if (candidateDocument is not null) candidateDocument.Dispose();
                            else candidateRoot.Dispose();
                        }
                    }
                    catch (Exception cleanupError)
                    { throw new AggregateException("Preview replacement failed before commit, and candidate cleanup failed.", error, cleanupError); }
                    throw;
                }
                replacementError = error;
            }

            _document = candidateDocument;
            _idReplacementConfirmation = null;
            Exception? bookkeepingError = null;
            try { onCommitted?.Invoke(); } catch (Exception error) { bookkeepingError = error; }
            try
            {
                RefreshFormFiles(documentChanged: true);
            }
            catch (Exception error)
            {
                bookkeepingError = bookkeepingError is null ? error :
                    new AggregateException("Document committed; both source bookkeeping and file-tree refresh failed.", bookkeepingError, error);
            }
            Exception? retirementError = null;
            try { DisposeDetachedContent(detached, previousDocument); } catch (Exception error) { retirementError = error; }
            if (replacementError is not null || bookkeepingError is not null || retirementError is not null)
            {
                List<Exception> errors = [];
                if (replacementError is not null) errors.Add(replacementError);
                if (bookkeepingError is not null) errors.Add(bookkeepingError);
                if (retirementError is not null) errors.Add(retirementError);
                try { RefreshEditor(); } catch (Exception error) { errors.Add(error); }
                throw new AggregateException("Preview replacement committed; the candidate remains current.", errors);
            }
            }
            catch (Exception error) when (beforePreviewRetirement is not null)
            {
                linkedReplacementFailure = error;
            }
            finally
            {
                if (!_preview.IsDisposed && (beforePreviewRetirement is null || beforePreviewRetirementInvoked))
                {
                    if (beforePreviewRetirement is null) RegisterDragSourceIfReady();
                    else
                    {
                        try { RegisterDragSourceIfReady(); }
                        catch (Exception registrationError)
                        {
                            linkedReplacementFailure = linkedReplacementFailure is null
                                ? registrationError
                                : new AggregateException("Preview replacement and drag source restoration both failed.",
                                    linkedReplacementFailure, registrationError);
                        }
                    }
                }
            }
            if (linkedReplacementFailure is not null) ExceptionDispatchInfo.Capture(linkedReplacementFailure).Throw();
        }

        private void RetireDragSourceForValidatedReplacement()
        {
            unchecked { _dragRevision++; }
            RetireDragSource();
        }

        private static void DisposeDetachedContent(UiRoot root, ApplicationDocument? document)
        {
            if (document is not null && ReferenceEquals(document.Root, root)) document.DetachAndDispose();
            else root.Dispose();
        }

        private void PreviewContentDetached(object? sender, UiPreviewContentDetachedEventArgs args)
        {
            ApplicationDocument? document = _document;
            if (document is not null && ReferenceEquals(document.Root, args.Root))
            {
                _document = null;
                _idReplacementConfirmation = null;
                document.DetachAndDispose();
            }
            else args.Root.Dispose();
        }

        private void DiscardSource()
        {
            if (_showingCssSource && _relativeCssSession.ActiveFile is { } cssFile)
            {
                if (!IsStylesheetUnapplied(cssFile)) { SetStatus("There are no unapplied stylesheet edits to discard."); return; }
                string? appliedText = _relativeCssSession.AppliedInputs.FirstOrDefault(input => PathEquals(input.Path, cssFile.Path))?.Text;
                cssFile.Editor.Text = appliedText ?? cssFile.BaselineText;
                cssFile.History.Clear();
                PruneCleanRelativeCssFiles();
                RefreshEditor();
                SetStatus("Stylesheet edits discarded; the applied CSS snapshot remains current.");
                return;
            }
            if (!HasUnappliedSource) { SetStatus("There are no source edits to discard."); return; }
            string restore = _lastAppliedText ?? _lastSavedText ?? string.Empty;
            _relativeCssSourceOnly = _lastAppliedRelativeCssSourceOnly;
            _pendingOpenSourcePath = null;
            _pendingOpenSourceBaseline = null;
            SetSourceText(restore, clearHistory: true);
            if (_sourcePath is not null) _path.Text = _sourcePath;
            RegisterDragSourceIfReady();
            RefreshEditor();
            RefreshRelativeCssModeControls();
            SetStatus(_sourceOnlyRefreshDiagnostic is not null
                ? "Source edits discarded; the last valid preview remains retained after the failed refresh."
                : _lastAppliedText is null
                ? "Source edits discarded; this file still has no valid applied preview."
                : "Source edits discarded; the last applied preview is current.");
        }

        private void DiscardStylesheetsToDiskBaseline()
        {
            foreach (RelativeCssFile file in _relativeCssSession.Files)
            {
                file.Editor.Text = file.BaselineText;
                file.History.Clear();
            }
            PruneCleanRelativeCssFiles();
            RefreshEditor();
        }

        private void ApplyProperties()
        {
            if (!TryCurrent(out var model)) return;
            try
            {
                int index = CurrentIndex(model); var node = model.Nodes[index];
                DesignerSourceEdits.RejectAuthoredMenuEdit(model, index);
                string text = _text.Text;
                if (PreserveSource)
                {
                    if (node.Kind is not ("label" or "button" or "splitbutton"))
                        throw new InvalidOperationException("Preserve-source visual captions are available for simple Label, Button and SplitButton controls only.");
                    if (!IsTextBoxSingleLine(text))
                        throw new InvalidDataException("A Label, Button or SplitButton caption must be well-formed single-line text without control characters, U+2028, or U+2029.");
                    CompiledUiDescription expected = ReplaceNode(model, index,
                        Copy(node, content: [CompiledContent.TextRun(text)]));
                    string source = DesignerSourceEdits.ReplaceCaption(_source.Text, model, index, text);
                    ApplyPreservedEdit(source, expected, index, "Caption applied without rewriting the surrounding HTML.");
                    return;
                }
                bool tabViewPageCaption = TryGetSelectedTabViewPage(model, index,
                    out int pageParentIndex, out int pageOrdinal, out string pageCaption);
                if (!tabViewPageCaption)
                {
                    string originalEditableText = node.Kind switch
                    {
                        "label" or "button" or "splitbutton" => ExistingText(node),
                        "textbox" => node.Properties.FirstOrDefault(property => property.Key == "text")?.Value.Value as string ?? "",
                        _ => ""
                    };
                    if (text.Length == 0 && !IsInspectorTextRepresentable(node, originalEditableText))
                        text = originalEditableText;
                }
                CompiledUiDescription next;
                string status;
                bool numericValueEdited = false;
                if (tabViewPageCaption)
                {
                    bool editableCaption = IsTextBoxSingleLine(pageCaption);
                    if (editableCaption)
                    {
                        if (string.IsNullOrWhiteSpace(text))
                            throw new InvalidDataException("TabView page captions must not be blank or whitespace-only.");
                        if (!IsTextBoxSingleLine(text))
                            throw new InvalidDataException("TabView page captions must be well-formed single-line text without control characters, U+2028, or U+2029.");
                        var parent = model.Nodes[pageParentIndex];
                        next = ReplaceNode(model, pageParentIndex, Copy(parent, properties: ReplaceTabViewPageTitle(parent, pageOrdinal, text)));
                        status = "TabView page caption and optional inline colour applied.";
                    }
                    else
                    {
                        next = model;
                        status = "TabView page caption is unsupported by the Text field and was retained; optional inline colour applied.";
                    }
                }
                else
                {
                    CheckBoxCheckState checkState = node.Kind == "checkbox" ? _checkedValue.CheckState : CheckBoxCheckState.Unchecked;
                    int numericValue = node.Kind is "slider" or "progress" or "rating" ? ReadNumericValue() : 0;
                    numericValueEdited = _numericValueEdited;
                    if (node.Kind == "textbox" && !IsTextBoxSingleLine(text))
                        throw new InvalidDataException("TextBox values must be well-formed single-line text without control characters, U+2028, or U+2029.");
                    CompiledNodeDefinition changed = node.Kind switch
                    {
                        "label" or "button" or "splitbutton" => Copy(node, content: [CompiledContent.TextRun(text)]),
                        "textbox" => Copy(node, properties: ReplaceTextProperty(node, text)),
                        "checkbox" => Copy(node, properties: ReplaceCheckBoxState(node, checkState)),
                        "textarea" or "linklabel" or "combobox" or "image" or "radiobutton" => node,
                        "slider" => Copy(node, properties: ReplaceNumberProperty(node, numericValue)),
                        "progress" when numericValueEdited => Copy(node, properties: ReplaceProgressValue(node, numericValue)),
                        "progress" => node,
                        "rating" when numericValueEdited => Copy(node, properties: ReplaceNumberProperty(node, numericValue)),
                        "rating" => node,
                        "rangeslider" => Copy(node, properties: ReplaceRangeSliderSelection(node, ReadRangeSliderValues())),
                        "element" or "groupbox" or "expander" or "scrollpanel" or "scrollviewport" or "scrollbar" or "colourfield" or "togglebutton" or "listbox" or "listview" or "splitcontainer" or "toolbar" or "timepicker" or "colourpicker" or "datepicker" or "calendar" or "domainupdown" or "barchart" or "propertygrid" or "datagrid" or "richtextview" or "statusbar" when text.Length == 0 => node,
                        _ => throw new InvalidOperationException("Select a Label, Button, TextBox, Slider, ProgressBar, Rating or SplitButton to edit its authored value; a blank container field only permits colour changes.")
                    };
                    next = ReplaceNode(model, index, changed);
                    status = node.Kind == "checkbox"
                        ? "Initial checkbox state and inline colour applied to authored values."
                        : node.Kind == "togglebutton"
                            ? "ToggleButton caption and initial checked state remain source-authored."
                            : node.Kind == "radiobutton"
                                ? "RadioButton group and initial selection remain source-authored."
                            : node.Kind is "timepicker" or "colourpicker" or "datepicker" or "calendar"
                                ? "Picker initial value remains source-authored; inline colour applied."
                                : node.Kind is "propertygrid" or "datagrid" or "richtextview" or "statusbar"
                                    ? "Initial model remains source-authored; inline colour applied."
                                    : node.Kind == "image"
                                        ? "Image PNG payload remains source-authored; inline colour applied."
                                    : "Text and inline colour applied to authored values.";
                }
                string colour = _colour.Editor.Text.Trim();
                if (colour.Length != 0) next = SetInlineColour(next, index, ParseColour(colour));
                if (RequiresSourcePreservingEdits)
                {
                    string source = RelativePropertySource(_source.Text, model, index, node, text, colour, numericValueEdited);
                    CommitSourcePreservingEdit(source, next, index, status);
                    return;
                }
                AcceptEdit(next, index, status);
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private string RelativePropertySource(string source, CompiledUiDescription model, int index,
            CompiledNodeDefinition node, string text, string colour, bool numericValueEdited)
        {
            if (colour.Length != 0)
                source = DesignerSourceEdits.SetInlineStyleProperty(source, model, index, "color", FormatColour(ParseColour(colour)));
            if (TryGetSelectedTabViewPage(model, index, out _, out _, out string caption))
            {
                if (IsTextBoxSingleLine(caption))
                    source = DesignerSourceEdits.SetTabViewPageTitle(source, model, index, text);
            }
            else
            {
                if (node.Kind == "label")
                {
                    string current = string.Concat(node.Content.OfType<CompiledContent.Text>().Select(value => value.Value));
                    if (!string.Equals(current, text, StringComparison.Ordinal))
                        source = DesignerSourceEdits.ReplaceCaption(source, model, index, text);
                }
                else if (node.Kind is "button" or "splitbutton")
                {
                    string current = string.Concat(node.Content.OfType<CompiledContent.Text>().Select(value => value.Value));
                    if (!string.Equals(current, text, StringComparison.Ordinal))
                        source = node.Tag == "input"
                            ? DesignerSourceEdits.SetInputValue(source, model, index, text)
                            : DesignerSourceEdits.ReplaceCaption(source, model, index, text);
                }
                else if (node.Kind == "textbox")
                {
                    string current = node.Properties.FirstOrDefault(property => property.Key == "text")?.Value.Value as string ?? "";
                    if (!string.Equals(current, text, StringComparison.Ordinal))
                        source = DesignerSourceEdits.SetInputValue(source, model, index, text);
                }
                else
                {
                    source = node.Kind switch
                    {
                        "checkbox" => DesignerSourceEdits.SetInputCheckBoxState(source, model, index, _checkedValue.CheckState),
                        "slider" => DesignerSourceEdits.SetNumericValue(source, model, index, ReadNumericValue()),
                        "progress" when numericValueEdited => DesignerSourceEdits.SetNumericValue(source, model, index, ReadNumericValue()),
                        "rating" when numericValueEdited => DesignerSourceEdits.SetNumericValue(source, model, index, ReadNumericValue()),
                        "rangeslider" => ApplyRangeSliderSource(source, model, index),
                        _ => source
                    };
                }
            }
            return source;
        }

        private string ApplyRangeSliderSource(string source, CompiledUiDescription model, int index)
        {
            var values = ReadRangeSliderValues();
            return DesignerSourceEdits.SetRangeSliderSelection(source, model, index, values.Lower, values.Upper);
        }

        private void ClearColour()
        {
            if (PreserveSource)
            { SetStatus("Clear colour is disabled in preserve-source mode."); return; }
            if (!TryCurrent(out var model)) return;
            try
            {
                int index = CurrentIndex(model); var node = model.Nodes[index];
                var inline = node.InlineStyle.Where(value => value.Key != "color").ToArray();
                CompiledUiDescription edited = ReplaceNode(model, index, Copy(node, inlineStyle: inline));
                if (RequiresSourcePreservingEdits)
                {
                    string source = DesignerSourceEdits.SetInlineStyleProperty(_source.Text, model, index, "color", "");
                    CommitSourcePreservingEdit(source, edited, index, "Inline colour cleared; stylesheet rules still apply.");
                }
                else AcceptEdit(edited, index, "Inline colour cleared; stylesheet rules still apply.");
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private void ApplyInlineStyle()
        {
            if (SourceOnly)
            { SetStatus("Visual editing is disabled in source-only mode. Edit the HTML and Apply it instead."); return; }
            if (PreserveSource)
            { SetStatus("Inline CSS editing is disabled in preserve-source mode."); return; }
            if (!TryCurrent(out var model)) return;
            try
            {
                string sourceBeforeEdit = _source.Text;
                int index = CurrentIndex(model);
                if (!CanFormatInlineStyle(model.Nodes[index]))
                {
                    SetStatus("The selected element has inline CSS that the visual editor cannot write back. Edit that CSS in the HTML source instead.");
                    return;
                }
                string attemptedStyle = _inlineStyle.Text;
                if (RequiresSourcePreservingEdits)
                {
                    string source = DesignerSourceEdits.ReplaceInlineStyle(_source.Text, model, index, attemptedStyle);
                    CommitSourcePreservingEdit(source, model, index, "Inline CSS applied while retaining the surrounding HTML.",
                        ignoreSelectedInlineStyle: index);
                    return;
                }
                bool documentEnvelope = DesignerSourceEdits.IsHtmlEnvelope(_source.Text);
                string html = documentEnvelope
                    ? DesignerSourceEdits.ReplaceEnvelopeRoot(_source.Text,
                        HtmlSourceWriter.Write(model, index, attemptedStyle, subtreeRootIndex: model.RootNodeIndex,
                            authoredSource: _source.Text, authoredDescription: model))
                    : HtmlSourceWriter.Write(model, index, attemptedStyle,
                        authoredSource: _source.Text, authoredDescription: model);
                DesignerCompileResult? envelopeCompileResult = documentEnvelope
                    ? CompileSource(html, _sourcePath ?? "designer-form.html") : null;
                var parsed = envelopeCompileResult?.Description ?? CompileEditedHtml(html, _sourcePath ?? "designer-form.html");
                string normalised = documentEnvelope ? html : HtmlSourceWriter.Write(parsed,
                    authoredSource: html, authoredDescription: parsed);
                var compiled = documentEnvelope ? parsed : CompileEditedHtml(normalised, _sourcePath ?? "designer-form.html");
                var candidate = CreatePreviewDocument(compiled);
                ReplaceDocument(candidate, () =>
                {
                    _description = compiled;
                    if (envelopeCompileResult is not null)
                    {
                        PublishPartialProvenance(envelopeCompileResult);
                        if (!CatalogueMode && !PreserveSource) PublishRelativeCssInputs(envelopeCompileResult.RelativeCssInputs);
                    }
                    _selectedNodeIndex = index;
                    EnsureSourceMatchesCandidate(normalised);
                    _lastAppliedText = normalised;
                }, () => ReplaceSourceBeforePreviewRetirement(sourceBeforeEdit, normalised));
                RefreshEditor();
                SetStatus("Inline CSS applied to the selected element.");
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private void AddSelectedToolboxControl()
        {
            var (target, hint, _) = EvaluateToolboxAdd();
            if (target is not { } destination)
            {
                SetStatus(hint);
                return;
            }
            var (model, kind, parent, after) = destination;
            try
            {
                CompiledUiDescription normalized = CreateAddedNode(model, kind, parent, after ?? parent,
                    out int newIndex, out Dictionary<int, int> sourceIndexMap);
                if (RequiresSourcePreservingEdits)
                {
                    string source = DesignerSourceEdits.InsertSubtree(_source.Text, model, parent, after, normalized, newIndex, project: _project);
                    CommitSourcePreservingEdit(source, CanonicalizeAddedSubtree(normalized, newIndex), newIndex,
                        $"Added {kind} '{normalized.Nodes[newIndex].Id}'.");
                    return;
                }
                AcceptEdit(normalized, newIndex, $"Added {kind} '{normalized.Nodes[newIndex].Id}'.", sourceIndexMap);
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private static string? GetAddKindError(CompiledNodeDefinition parent, string kind) =>
            parent.Kind == "toolbar" && kind != "button" ? "A ToolBar accepts Button additions only." : null;

        private static CompiledUiDescription CreateAddedNode(CompiledUiDescription model, string kind, int parent, int selected,
            out int addedIndex, out Dictionary<int, int> sourceIndexMap)
        {
            CompiledContent.Node[] children = model.Nodes[parent].Content.OfType<CompiledContent.Node>().ToArray();
            int selectedChild = Array.FindIndex(children, child => child.Index == selected);
            if (parent == selected)
                return CreateAddedNodeAt(model, kind, parent, null, PreviewInsertionPosition.Append, out addedIndex, out sourceIndexMap);
            if (selectedChild < 0)
                throw new InvalidOperationException("The selected insertion sibling is not a direct child of its parent.");
            return CreateAddedNodeAt(model, kind, parent, selected, PreviewInsertionPosition.After, out addedIndex, out sourceIndexMap);
        }

        internal static CompiledUiDescription CreateVisualStudioStarter(CompiledUiDescription model,
            string kind, int parentIndex, out int addedIndex)
        {
            return CreateAddedNodeAt(model, kind, parentIndex, null, PreviewInsertionPosition.Append,
                out addedIndex, out _);
        }

        private static CompiledUiDescription CreateAddedNodeAt(CompiledUiDescription model, string kind, int parent,
            int? referenceNodeIndex, PreviewInsertionPosition position, out int addedIndex, out Dictionary<int, int> sourceIndexMap)
        {
            int contentInsertionIndex = GetContentInsertionIndex(model.Nodes[parent], referenceNodeIndex, position);
            if (GetAddKindError(model.Nodes[parent], kind) is { } kindError)
                throw new InvalidOperationException(kindError);
            if (model.Nodes[parent].Kind is "tabview" or "splitcontainer")
                throw new InvalidOperationException("Add controls inside a TabView page or SplitContainer pane body; edit the structural body in HTML source.");
            int rawIndex = model.Nodes.Count;
            if (kind is "tabview" or "splitcontainer")
            {
                string[] ids = new string[5];
                for (int i = 0; i < ids.Length; i++) ids[i] = NextId(model, ids.Take(i).ToArray());
                bool isTabView = kind == "tabview";
                int width = isTabView ? 480 : 488;
                int height = isTabView ? 240 : 200;
                var outerStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("flex")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(width))),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(height))),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(width))),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(height))),
                    new("flex-shrink", StyleKeyword.Value, CompiledValue.From(0d))
                };
                var bodyStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box"))
                };
                var labelStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(30)))
                };
                var firstLabel = new CompiledNodeDefinition("label", ids[2], "label", inlineStyle: labelStyles,
                    content: [CompiledContent.TextRun(isTabView ? "Page 1 content" : "First pane")]);
                var secondLabel = new CompiledNodeDefinition("label", ids[4], "label", inlineStyle: labelStyles,
                    content: [CompiledContent.TextRun(isTabView ? "Page 2 content" : "Second pane")]);
                var firstBody = new CompiledNodeDefinition("element", ids[1], "div", inlineStyle: bodyStyles,
                    content: [CompiledContent.Child(rawIndex + 2)]);
                var secondBody = new CompiledNodeDefinition("element", ids[3], "div", inlineStyle: bodyStyles,
                    content: [CompiledContent.Child(rawIndex + 4)]);
                CompiledNodeDefinition outer = isTabView
                    ? new CompiledNodeDefinition("tabview", ids[0], StockControlTags.NameForKind("tabview"),
                        properties:
                        [
                            new("page-titles", CompiledValue.From("[\"Page 1\",\"Page 2\"]")),
                            new("selected-index", CompiledValue.From(0d))
                        ],
                        inlineStyle: outerStyles,
                        content: [CompiledContent.Child(rawIndex + 1), CompiledContent.Child(rawIndex + 3)])
                    : new CompiledNodeDefinition("splitcontainer", ids[0], StockControlTags.NameForKind("splitcontainer"),
                        properties:
                        [
                            new("orientation", CompiledValue.From("left-right")),
                            new("preferred-first-size", CompiledValue.From(240d)),
                            new("first-pane-minimum", CompiledValue.From(80d)),
                            new("second-pane-minimum", CompiledValue.From(80d)),
                            new("divider-thickness", CompiledValue.From(8d))
                        ],
                        inlineStyle: outerStyles,
                        content: [CompiledContent.Child(rawIndex + 1), CompiledContent.Child(rawIndex + 3)]);
                CompiledNodeDefinition[] subtreeNodes = [outer, firstBody, firstLabel, secondBody, secondLabel];
                var nodesWithSubtree = model.Nodes.Concat(subtreeNodes).ToArray();
                var parentContent = nodesWithSubtree[parent].Content.ToList();
                InsertAuthoredContent(parentContent, contentInsertionIndex, rawIndex);
                nodesWithSubtree[parent] = Copy(nodesWithSubtree[parent], content: parentContent);
                CompiledUiDescription subtree = Reindex(new CompiledUiDescription(nodesWithSubtree, model.Rules), out Dictionary<int, int> subtreeMap);
                addedIndex = subtreeMap[rawIndex];
                sourceIndexMap = subtreeMap;
                return subtree;
            }
            if (kind == "radiobutton")
            {
                string[] ids = new string[7];
                for (int i = 0; i < ids.Length; i++) ids[i] = NextId(model, ids.Take(i).ToArray());
                string groupKey = NextRadioGroupKey(model);
                CompiledNodeDefinition StyleNode(string nodeKind, string nodeId, string tag, int? width, int height,
                    string display, int? flexBasis = null, int? minWidth = null, int? minHeight = null,
                    double? flexShrink = null, int? marginBottom = null) => new(nodeKind, nodeId, tag,
                    inlineStyle: RadioStyle(width, height, display, flexBasis, minWidth, minHeight, flexShrink, marginBottom));
                CompiledNodeDefinition Radio(string radioId, bool isChecked) => new("radiobutton", radioId, "input",
                    properties: [new("group-key", CompiledValue.From(groupKey)), new("is-checked", CompiledValue.From(isChecked))],
                    inlineStyle: RadioStyle(20, 20, "block", 20, 20, 20, 0));
                CompiledNodeDefinition Caption(string labelId, string radioId, string caption) => new("label", labelId, "label",
                    properties: [new("label-for", CompiledValue.From(radioId))],
                    inlineStyle: RadioStyle(null, 20, "block", minWidth: 0), content: [CompiledContent.TextRun(caption)]);

                CompiledNodeDefinition wrapper = StyleNode("element", ids[0], "div", 280, 60, "block", minWidth: 280, minHeight: 60, flexShrink: 0);
                CompiledNodeDefinition firstRow = StyleNode("element", ids[1], "div", 280, 28, "flex", 28, 280, 28, 0, 4);
                CompiledNodeDefinition firstRadio = Radio(ids[2], true);
                CompiledNodeDefinition firstCaption = Caption(ids[3], ids[2], "Option 1");
                CompiledNodeDefinition secondRow = StyleNode("element", ids[4], "div", 280, 28, "flex", 28, 280, 28, 0);
                CompiledNodeDefinition secondRadio = Radio(ids[5], false);
                CompiledNodeDefinition secondCaption = Caption(ids[6], ids[5], "Option 2");
                CompiledNodeDefinition[] subtreeNodes =
                [
                    Copy(wrapper, content: [CompiledContent.Child(rawIndex + 1), CompiledContent.Child(rawIndex + 4)]),
                    Copy(firstRow, content: [CompiledContent.Child(rawIndex + 2), CompiledContent.Child(rawIndex + 3)]),
                    firstRadio, firstCaption,
                    Copy(secondRow, content: [CompiledContent.Child(rawIndex + 5), CompiledContent.Child(rawIndex + 6)]),
                    secondRadio, secondCaption
                ];
                var nodesWithSubtree = model.Nodes.Concat(subtreeNodes).ToArray();
                var parentContent = nodesWithSubtree[parent].Content.ToList();
                InsertAuthoredContent(parentContent, contentInsertionIndex, rawIndex);
                nodesWithSubtree[parent] = Copy(nodesWithSubtree[parent], content: parentContent);
                CompiledUiDescription subtree = Reindex(new CompiledUiDescription(nodesWithSubtree, model.Rules), out Dictionary<int, int> subtreeMap);
                addedIndex = subtreeMap[rawIndex];
                sourceIndexMap = subtreeMap;
                return subtree;
            }
            if (kind == "scrollbar")
            {
                string[] ids = new string[7];
                for (int i = 0; i < ids.Length; i++) ids[i] = NextId(model, ids.Take(i).ToArray());
                var wrapperStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("flex")),
                    new("flex-direction", StyleKeyword.Value, CompiledValue.From("row")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(294))),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(294))),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("flex-shrink", StyleKeyword.Value, CompiledValue.From(0d))
                };
                var viewportWrapperStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(280))),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(280))),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("flex-shrink", StyleKeyword.Value, CompiledValue.From(0d))
                };
                var viewportStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("max-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.None)),
                    new("max-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.None)),
                    new("padding-left", StyleKeyword.Value, CompiledValue.From(0d)),
                    new("padding-right", StyleKeyword.Value, CompiledValue.From(0d)),
                    new("padding-top", StyleKeyword.Value, CompiledValue.From(0d)),
                    new("padding-bottom", StyleKeyword.Value, CompiledValue.From(0d)),
                    new("border-radius", StyleKeyword.Value, CompiledValue.From(0d)),
                    new("overflow-y", StyleKeyword.Value, CompiledValue.From("auto")),
                    new("overflow-x", StyleKeyword.Value, CompiledValue.From("visible"))
                };
                var contentStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Auto)),
                    new("max-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.None)),
                    new("max-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.None))
                };
                var labelStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(280))),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(280))),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180)))
                };
                var barStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(14))),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(14))),
                    new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(180))),
                    new("flex-basis", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(14))),
                    new("flex-shrink", StyleKeyword.Value, CompiledValue.From(0d))
                };
                CompiledNodeDefinition wrapper = new("element", ids[0], "div", inlineStyle: wrapperStyles,
                    content: [CompiledContent.Child(rawIndex + 1), CompiledContent.Child(rawIndex + 6)]);
                CompiledNodeDefinition viewportWrapper = new("element", ids[1], "div", inlineStyle: viewportWrapperStyles,
                    content: [CompiledContent.Child(rawIndex + 2)]);
                CompiledNodeDefinition viewport = new("scrollviewport", ids[2], "div", inlineStyle: viewportStyles,
                    content: [CompiledContent.Child(rawIndex + 3)]);
                CompiledNodeDefinition scrollContent = new("element", ids[3], "div", inlineStyle: contentStyles,
                    content: [CompiledContent.Child(rawIndex + 4), CompiledContent.Child(rawIndex + 5)]);
                CompiledNodeDefinition topLabel = new("label", ids[4], "label", inlineStyle: labelStyles,
                    content: [CompiledContent.TextRun("Top of scrolling content")]);
                CompiledNodeDefinition bottomLabel = new("label", ids[5], "label", inlineStyle: labelStyles,
                    content: [CompiledContent.TextRun("Bottom of scrolling content")]);
                CompiledNodeDefinition bar = new("scrollbar", ids[6], "div",
                    properties: [new("orientation", CompiledValue.From("vertical")), new("viewport-id", CompiledValue.From(ids[2]))],
                    inlineStyle: barStyles);
                CompiledNodeDefinition[] subtreeNodes = [wrapper, viewportWrapper, viewport, scrollContent, topLabel, bottomLabel, bar];
                var nodesWithSubtree = model.Nodes.Concat(subtreeNodes).ToArray();
                var parentContent = nodesWithSubtree[parent].Content.ToList();
                InsertAuthoredContent(parentContent, contentInsertionIndex, rawIndex);
                nodesWithSubtree[parent] = Copy(nodesWithSubtree[parent], content: parentContent);
                CompiledUiDescription subtree = Reindex(new CompiledUiDescription(nodesWithSubtree, model.Rules), out Dictionary<int, int> subtreeMap);
                addedIndex = subtreeMap[rawIndex];
                sourceIndexMap = subtreeMap;
                return subtree;
            }
            string id = NextId(model);
            if (kind == "toolbar")
            {
                CompiledNodeDefinition[] subtreeNodes = CreateToolBarSubtree(model, id, rawIndex);
                var toolbarParentContent = model.Nodes[parent].Content.ToList();
                InsertAuthoredContent(toolbarParentContent, contentInsertionIndex, rawIndex);
                var toolbarNodes = model.Nodes.Concat(subtreeNodes).ToArray();
                toolbarNodes[parent] = Copy(toolbarNodes[parent], content: toolbarParentContent);
                CompiledUiDescription toolbarDescription = Reindex(new CompiledUiDescription(toolbarNodes, model.Rules), out Dictionary<int, int> toolbarMap);
                addedIndex = toolbarMap[rawIndex];
                sourceIndexMap = toolbarMap;
                return toolbarDescription;
            }
            bool composite = kind is "timepicker" or "colourpicker" or "datepicker" or "filebrowser" or "domainupdown";
            bool fixedNewSize = composite || kind is "barchart" or "image";
            (int Width, int Height) size = kind switch
            {
                "timepicker" => (600, 68), "colourpicker" => (600, 240), "datepicker" => (260, 36),
                "domainupdown" => (320, 48), "barchart" => (440, 180),
                "slider" or "rangeslider" => (180, 30), "select" => (240, 36), "listbox" or "treeview" => (280, 180),
                "numericupdown" or "combobox" => (280, 36),
                "togglebutton" => (240, 36), "linklabel" => (240, 30),
                "listview" => (300, 180), "textarea" => (320, 180), "colourfield" => (180, 36),
                "propertygrid" => (350, 240), "datagrid" => (600, 254),
                "richtextview" => (480, 200), "statusbar" => (350, 28),
                "calendar" => (350, 270), "filebrowser" => (480, 280),
                "image" => (128, 80),
                _ => (0, kind == "textbox" ? 36 : 30)
            };
            if (kind is "groupbox" or "expander" or "scrollpanel")
            {
                var outerStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(280)))
                };
                var labelStyles = new List<CompiledStyleValue>
                {
                    new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(30)))
                };
                string childId = NextId(model, id);
                var child = new CompiledNodeDefinition("label", childId, "label", inlineStyle: labelStyles, content: [CompiledContent.TextRun("Content")]);
                CompiledNodeDefinition container = kind switch
                {
                    "groupbox" => new CompiledNodeDefinition("groupbox", id, StockControlTags.NameForKind("groupbox"),
                        properties: [new("caption", CompiledValue.From("New group"))], inlineStyle: outerStyles, content: [CompiledContent.Child(rawIndex + 1)]),
                    "expander" => new CompiledNodeDefinition("expander", id, StockControlTags.NameForKind("expander"),
                        properties: [new("caption", CompiledValue.From("New section")), new("is-expanded", CompiledValue.From(true))], inlineStyle: outerStyles, content: [CompiledContent.Child(rawIndex + 1)]),
                    _ => new CompiledNodeDefinition("scrollpanel", id, StockControlTags.NameForKind("scrollpanel"),
                        properties: [new("viewport-height", CompiledValue.From(200d))], inlineStyle: outerStyles, content: [CompiledContent.Child(rawIndex + 1)])
                };
                var nodesWithSubtree = model.Nodes.Concat([container, child]).ToArray();
                var parentContent = nodesWithSubtree[parent].Content.ToList();
                InsertAuthoredContent(parentContent, contentInsertionIndex, rawIndex);
                nodesWithSubtree[parent] = Copy(nodesWithSubtree[parent], content: parentContent);
                CompiledUiDescription subtree = Reindex(new CompiledUiDescription(nodesWithSubtree, model.Rules), out Dictionary<int, int> subtreeMap);
                addedIndex = subtreeMap[rawIndex];
                sourceIndexMap = subtreeMap;
                return subtree;
            }

            var styles = new List<CompiledStyleValue>
            {
                new("display", StyleKeyword.Value, CompiledValue.From(composite ? "flex" : "block")),
                new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(size.Height)))
            };
            if (kind is "slider" or "rangeslider" or "select" or "listbox" or "treeview" or "numericupdown" or "togglebutton" or "linklabel" or "combobox" or "listview" or "textarea" or "colourfield" or "propertygrid" or "datagrid" or "richtextview" or "statusbar" or "calendar")
                styles.Add(new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(size.Width))));
            if (kind == "slider")
                styles.Add(new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(0))));
            if (kind == "rangeslider")
                styles.Add(new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(0))));
            if (fixedNewSize)
            {
                styles.Add(new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(size.Width))));
                styles.Add(new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(size.Width))));
                styles.Add(new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(size.Height))));
                styles.Add(new("flex-shrink", StyleKeyword.Value, CompiledValue.From(0d)));
            }
            const string optionsModel = "[{\"text\":\"First\",\"value\":\"First\",\"selected\":true},{\"text\":\"Second\",\"value\":\"Second\",\"selected\":false},{\"text\":\"Third\",\"value\":\"Third\",\"selected\":false}]";
            const string listBoxModel = "{\"items\":[\"First\",\"Second\",\"Third\"],\"selectedIndex\":0}";
            const string treeModel = "{\"nodes\":[{\"key\":\"root\",\"text\":\"Root\",\"expanded\":true,\"children\":[{\"key\":\"first\",\"text\":\"First\",\"expanded\":false,\"children\":[]},{\"key\":\"second\",\"text\":\"Second\",\"expanded\":false,\"children\":[]}]}],\"selected\":\"root\"}";
            const string comboBoxModel = "{\"items\":[\"First\",\"Second\",\"Third\"],\"text\":\"First\"}";
            const string domainModel = "{\"items\":[\"First\",\"Second\",\"Third\"],\"selectedIndex\":0}";
            const string chartModel = "{\"maximum\":100,\"bars\":[{\"label\":\"A\",\"value\":35},{\"label\":\"B\",\"value\":68}]}";
            const string listViewModel = "{\"columns\":[{\"caption\":\"Name\",\"width\":140},{\"caption\":\"Value\",\"width\":140}],\"rows\":[[\"First\",\"One\"],[\"Second\",\"Two\"]],\"selectedIndex\":0}";
            const string propertyGridModel = "{\"items\":[{\"key\":\"name\",\"name\":\"Name\",\"value\":\"Example\",\"isReadOnly\":false},{\"key\":\"version\",\"name\":\"Version\",\"value\":\"1.0\",\"isReadOnly\":true}]}";
            const string dataGridModel = "{\"columns\":[{\"header\":\"Name\",\"width\":180},{\"header\":\"State\",\"width\":140}],\"rows\":[[\"Example\",\"Ready\"],[\"Preview\",\"Draft\"]]}";
            const string richTextViewModel = "{\"runs\":[{\"text\":\"Hello \",\"foreground\":null,\"fontSize\":null},{\"text\":\"world\",\"foreground\":\"#205080\",\"fontSize\":18}]}";
            const string statusBarModel = "{\"panels\":[{\"text\":\"Ready\",\"width\":100},{\"text\":\"\",\"width\":null}]}";
            const string calendarModel = "{\"displayMonth\":\"2026-11-01\",\"selectedDate\":null}";
            var added = kind switch
            {
                "label" => new CompiledNodeDefinition("label", id, "label", inlineStyle: styles, content: [CompiledContent.TextRun("New label")]),
                "rating" => new CompiledNodeDefinition("rating", id, StockControlTags.NameForKind("rating"),
                    properties: [new("maximum", CompiledValue.From(5)), new("value", CompiledValue.From(0))],
                    inlineStyle: styles),
                "button" => new CompiledNodeDefinition("button", id, "button", content: [CompiledContent.TextRun("New button")], events: [new("Click", NoopHandler)]),
                "textbox" => new CompiledNodeDefinition("textbox", id, "input", properties: [new("text", CompiledValue.From(""))], inlineStyle: styles),
                "slider" => new CompiledNodeDefinition("slider", id, "input", properties: [new("value", CompiledValue.From(50d))], inlineStyle: styles),
                "rangeslider" => new CompiledNodeDefinition("rangeslider", id, StockControlTags.NameForKind("rangeslider"), properties:
                    [new("minimum", CompiledValue.From(0d)), new("maximum", CompiledValue.From(100d)),
                     new("lower-value", CompiledValue.From(20d)), new("upper-value", CompiledValue.From(80d))], inlineStyle: styles),
                "progress" => new CompiledNodeDefinition("progress", id, "progress", properties: [new("value", CompiledValue.From(0d))], inlineStyle: styles),
                "checkbox" => new CompiledNodeDefinition("checkbox", id, "input", inlineStyle: styles),
                "select" => new CompiledNodeDefinition("select", id, "select", properties: [new("options", CompiledValue.From(optionsModel))], inlineStyle: styles),
                "listbox" => new CompiledNodeDefinition("listbox", id, StockControlTags.NameForKind("listbox"), properties: [new("model", CompiledValue.From(listBoxModel))], inlineStyle: styles),
                "treeview" => new CompiledNodeDefinition("treeview", id, StockControlTags.NameForKind("treeview"), properties: [new("model", CompiledValue.From(treeModel))], inlineStyle: styles),
                "timepicker" => new CompiledNodeDefinition("timepicker", id, StockControlTags.NameForKind("timepicker"), properties: [new("selected-time", CompiledValue.From("13:24:05"))], inlineStyle: styles),
                "colourpicker" => new CompiledNodeDefinition("colourpicker", id, StockControlTags.NameForKind("colourpicker"), properties: [new("selected-colour", CompiledValue.From(new RgbColor(0x4A, 0x91, 0xCF)))], inlineStyle: styles),
                "datepicker" => new CompiledNodeDefinition("datepicker", id, StockControlTags.NameForKind("datepicker"), properties: [new("selected-date", CompiledValue.From("2026-11-04"))], inlineStyle: styles),
                "filebrowser" => new CompiledNodeDefinition("filebrowser", id, StockControlTags.NameForKind("filebrowser"), inlineStyle: styles),
                "domainupdown" => new CompiledNodeDefinition("domainupdown", id, StockControlTags.NameForKind("domainupdown"), properties: [new("model", CompiledValue.From(domainModel))], inlineStyle: styles),
                "barchart" => new CompiledNodeDefinition("barchart", id, StockControlTags.NameForKind("barchart"), properties: [new("model", CompiledValue.From(chartModel))], inlineStyle: styles),
                "numericupdown" => new CompiledNodeDefinition("numericupdown", id, StockControlTags.NameForKind("numericupdown"), properties: [
                    new("value", CompiledValue.FromDecimal(0m)), new("minimum", CompiledValue.FromDecimal(0m)),
                    new("maximum", CompiledValue.FromDecimal(100m)), new("increment", CompiledValue.FromDecimal(1m))], inlineStyle: styles),
                "togglebutton" => new CompiledNodeDefinition("togglebutton", id, StockControlTags.NameForKind("togglebutton"),
                    properties: [new("is-checked", CompiledValue.From(false))], inlineStyle: styles,
                    content: [CompiledContent.TextRun("New toggle")]),
                "linklabel" => new CompiledNodeDefinition("linklabel", id, StockControlTags.NameForKind("linklabel"),
                    properties: [new("text", CompiledValue.From("New link"))], inlineStyle: styles,
                    events: [new("Click", NoopHandler)]),
                "combobox" => new CompiledNodeDefinition("combobox", id, StockControlTags.NameForKind("combobox"),
                    properties: [new("model", CompiledValue.From(comboBoxModel))], inlineStyle: styles),
                "listview" => new CompiledNodeDefinition("listview", id, StockControlTags.NameForKind("listview"), properties: [new("model", CompiledValue.From(listViewModel))], inlineStyle: styles),
                "colourfield" => new CompiledNodeDefinition("colourfield", id, StockControlTags.NameForKind("colourfield"), properties: [new("text", CompiledValue.From("#4A91CF"))], inlineStyle: styles),
                "textarea" => new CompiledNodeDefinition("textarea", id, "textarea", properties: [new("text", CompiledValue.From("First line\nSecond line"))], inlineStyle: styles),
                "propertygrid" => new CompiledNodeDefinition("propertygrid", id, StockControlTags.NameForKind("propertygrid"), properties: [new("model", CompiledValue.From(propertyGridModel))], inlineStyle: styles),
                "datagrid" => new CompiledNodeDefinition("datagrid", id, StockControlTags.NameForKind("datagrid"), properties: [new("model", CompiledValue.From(dataGridModel))], inlineStyle: styles),
                "richtextview" => new CompiledNodeDefinition("richtextview", id, StockControlTags.NameForKind("richtextview"), properties: [new("model", CompiledValue.From(richTextViewModel))], inlineStyle: styles),
                "statusbar" => new CompiledNodeDefinition("statusbar", id, StockControlTags.NameForKind("statusbar"), properties: [new("model", CompiledValue.From(statusBarModel))], inlineStyle: styles),
                "calendar" => new CompiledNodeDefinition("calendar", id, StockControlTags.NameForKind("calendar"), properties: [new("model", CompiledValue.From(calendarModel))], inlineStyle: styles),
                "image" => new CompiledNodeDefinition("image", id, "img", properties: [new("png-base64", CompiledValue.From(ImageStarterPayload))], inlineStyle: styles),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported designer palette kind.")
            };
            var content = model.Nodes[parent].Content.ToList();
            InsertAuthoredContent(content, contentInsertionIndex, rawIndex);
            var nodes = model.Nodes.Concat([added]).ToArray();
            nodes[parent] = Copy(nodes[parent], content: content);
            CompiledUiDescription normalized = Reindex(new CompiledUiDescription(nodes, model.Rules), out sourceIndexMap);
            addedIndex = sourceIndexMap[rawIndex];
            return normalized;
        }

        private static int GetContentInsertionIndex(CompiledNodeDefinition parent, int? referenceNodeIndex, PreviewInsertionPosition position)
        {
            if (position == PreviewInsertionPosition.Append)
            {
                if (referenceNodeIndex is not null)
                    throw new InvalidOperationException("An append slot cannot name a reference child.");
                return parent.Content.Count;
            }

            if (referenceNodeIndex is not int reference)
                throw new InvalidOperationException("A before/after insertion slot must name its reference child.");
            for (int contentIndex = 0; contentIndex < parent.Content.Count; contentIndex++)
            {
                if (parent.Content[contentIndex] is not CompiledContent.Node child || child.Index != reference) continue;
                return position == PreviewInsertionPosition.Before ? contentIndex : contentIndex + 1;
            }
            throw new InvalidOperationException("The insertion reference is not a direct authored child of its parent.");
        }

        private static void InsertAuthoredContent(List<CompiledContent> content, int contentIndex, int newNodeIndex)
        {
            if ((uint)contentIndex > (uint)content.Count)
                throw new InvalidOperationException("The insertion slot is outside the authored parent content.");
            content.Insert(contentIndex, CompiledContent.Child(newNodeIndex));
        }

        private static CompiledNodeDefinition[] CreateToolBarSubtree(CompiledUiDescription model, string id, int rawIndex)
        {
            string firstId = NextId(model, id);
            string secondId = NextId(model, id, firstId);
            static CompiledNodeDefinition Command(string commandId, string caption) => new("button", commandId, "button",
                inlineStyle: [new("display", StyleKeyword.Value, CompiledValue.From("block")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(30)))],
                content: [CompiledContent.TextRun(caption)], events: [new("Click", NoopHandler)]);
            var toolbar = new CompiledNodeDefinition("toolbar", id, StockControlTags.NameForKind("toolbar"),
                inlineStyle: [new("display", StyleKeyword.Value, CompiledValue.From("flex")),
                    new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box")),
                    new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(280)))],
                content: [CompiledContent.Child(rawIndex + 1), CompiledContent.Child(rawIndex + 2)]);
            return [toolbar, Command(firstId, "Action1"), Command(secondId, "Action2")];
        }

        private static CompiledUiDescription CanonicalizeAddedSubtree(CompiledUiDescription edited, int rootIndex)
        {
            var nodes = edited.Nodes.ToArray();
            var pending = new Stack<int>();
            var visited = new HashSet<int>();
            pending.Push(rootIndex);
            while (pending.Count > 0)
            {
                int index = pending.Pop();
                if ((uint)index >= (uint)nodes.Length || !visited.Add(index))
                    throw new InvalidDataException("The generated control subtree contains an invalid or repeated node.");
                CompiledNodeDefinition node = nodes[index];
                foreach (CompiledContent.Node child in node.Content.OfType<CompiledContent.Node>()) pending.Push(child.Index);
                string[] generatedClasses = node.Kind switch
                {
                    "slider" => ["gubb-slider"],
                    "rangeslider" => ["gubb-slider", "gubb-range-slider"],
                    "progress" => ["gubb-progress"],
                    "rating" => ["gubb-rating"],
                    "splitbutton" => ["gubb-split-button"],
                    "scrollbar" => ["gubb-scrollbar"],
                    _ => []
                };
                string[] classes = [.. node.Classes,
                    .. generatedClasses.Where(generated => !node.Classes.Contains(generated, StringComparer.Ordinal))];
                IReadOnlyList<CompiledPropertyValue> properties = node.Properties;
                if (node.Kind == "radiobutton")
                    properties = properties.Where(property => property.Key != "is-checked" ||
                        property.Value is not { Kind: CompiledValueKind.Boolean, Value: false }).ToArray();
                if (node.Kind == "scrollbar")
                {
                    var order = new Dictionary<string, int>(StringComparer.Ordinal) { ["viewport-id"] = 0, ["orientation"] = 1 };
                    properties = properties.OrderBy(property => order.GetValueOrDefault(property.Key, 2)).ToArray();
                }
                nodes[index] = new CompiledNodeDefinition(node.Kind, node.Id, node.Tag, classes,
                    properties, node.InlineStyle, node.Content, node.Events, node.IsInstanceBoundary);
            }
            return new CompiledUiDescription(nodes, edited.Rules, edited.RootNodeIndex);
        }

        private void Remove()
        {
            if (PreserveSource)
            { SetStatus("Remove is disabled in preserve-source mode."); return; }
            if (!TryCurrent(out var model)) return;
            try
            {
                int index = CurrentIndex(model);
                DesignerSourceEdits.RejectAuthoredMenuEdit(model, index);
                if (index == model.RootNodeIndex) throw new InvalidOperationException("The root div cannot be removed.");
                if (DescendantNodeIndexes(model, index).Any(nodeIndex => IsPartialNode(model, nodeIndex)))
                    throw new InvalidOperationException("This caller-owned range contains an HTML partial placement and cannot be removed as a visual subtree.");
                int parent = ParentOf(model, index);
                if (model.Nodes[parent].Kind is "tabview" or "splitcontainer")
                    throw new InvalidOperationException(model.Nodes[parent].Kind == "tabview"
                        ? "TabView pages cannot be removed in the visual editor; edit the page structure in HTML source."
                        : "SplitContainer panes cannot be removed in the visual editor; edit the pane structure in HTML source.");
                var content = model.Nodes[parent].Content.ToList();
                int contentIndex = content.FindIndex(item => item is CompiledContent.Node child && child.Index == index);
                if (contentIndex < 0) throw new InvalidDataException("The selected element is not in its reported parent content.");
                bool adjacentTextRuns = contentIndex > 0 && contentIndex + 1 < content.Count &&
                    content[contentIndex - 1] is CompiledContent.Text && content[contentIndex + 1] is CompiledContent.Text;
                content.RemoveAt(contentIndex);
                var nodes = model.Nodes.ToArray(); nodes[parent] = Copy(nodes[parent], content: content);
                var edited = Reindex(new CompiledUiDescription(nodes, model.Rules), out var indexMap);
                if (RequiresSourcePreservingEdits)
                {
                    string source = DesignerSourceEdits.RemoveSubtree(_source.Text, model, index);
                    (int NodeIndex, int ContentIndex)? joinedText = adjacentTextRuns
                        ? (indexMap[parent], contentIndex - 1) : null;
                    CommitSourcePreservingEdit(source, edited, indexMap[parent], "Removed the selected element and its children.",
                        allowJoinedTextAt: joinedText);
                    return;
                }
                AcceptEdit(edited, indexMap[parent], "Removed the selected element and its children.", indexMap);
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private void Move(int delta)
        {
            if (!TryCurrent(out var model)) return;
            try
            {
                int index = CurrentIndex(model); int parent = ParentOf(model, index);
                DesignerSourceEdits.RejectAuthoredMenuEdit(model, index);
                if (PreserveSource)
                {
                    MovePreservedToolbarButton(model, index, delta);
                    return;
                }
                if (parent < 0) throw new InvalidOperationException("The root cannot be reordered.");
                if (model.Nodes[parent].Kind is "tabview" or "splitcontainer")
                    throw new InvalidOperationException(model.Nodes[parent].Kind == "tabview"
                        ? "TabView pages cannot be moved in the visual editor; edit the page structure in HTML source."
                        : "SplitContainer panes cannot be moved in the visual editor; edit the pane structure in HTML source.");
                var content = model.Nodes[parent].Content.ToList();
                int position = content.FindIndex(item => item is CompiledContent.Node child && child.Index == index);
                int target = position + delta;
                if (position < 0 || target < 0 || target >= content.Count) throw new InvalidOperationException("The selected element is already at that end of its parent block.");
                if (DescendantNodeIndexes(model, index).Any(nodeIndex => IsPartialNode(model, nodeIndex)) ||
                    content[target] is CompiledContent.Node movedTargetNode &&
                        DescendantNodeIndexes(model, movedTargetNode.Index).Any(nodeIndex => IsPartialNode(model, nodeIndex)))
                    throw new InvalidOperationException("A visual move cannot cross or carry an HTML partial placement.");
                (content[position], content[target]) = (content[target], content[position]);
                var nodes = model.Nodes.ToArray(); nodes[parent] = Copy(nodes[parent], content: content);
                var edited = Reindex(new CompiledUiDescription(nodes, model.Rules), out var indexMap);
                if (RequiresSourcePreservingEdits)
                {
                    string source;
                    string status;
                    if (model.Nodes[parent].Content[target] is CompiledContent.Node targetNode)
                    {
                        int earlierIndex = delta < 0 ? targetNode.Index : index;
                        int laterIndex = delta < 0 ? index : targetNode.Index;
                        source = DesignerSourceEdits.SwapAdjacentSiblings(_source.Text, model, earlierIndex, laterIndex);
                        status = "Adjacent HTML element siblings reordered while retaining the surrounding source.";
                    }
                    else if (model.Nodes[parent].Content[target] is CompiledContent.Text)
                    {
                        source = DesignerSourceEdits.SwapAdjacentNodeAndText(_source.Text, model, index, target);
                        status = "Element moved across one direct text span while retaining its exact source and comments.";
                    }
                    else throw new InvalidOperationException("Move requires an adjacent direct element or text slot.");
                    CommitSourcePreservingEdit(source, edited, indexMap[index], status);
                    return;
                }
                AcceptEdit(edited, indexMap[index], "Sibling order changed in the parent block.", indexMap);
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private static bool CanMovePreservedToolbarButton(CompiledUiDescription model, int index, int delta)
        {
            if ((uint)index >= (uint)model.Nodes.Count || delta is not (-1 or 1) || model.Nodes[index].Kind != "button") return false;
            int parent = ParentOf(model, index);
            if ((uint)parent >= (uint)model.Nodes.Count || model.Nodes[parent].Kind != "toolbar") return false;
            CompiledContent.Node[] siblings = model.Nodes[parent].Content.OfType<CompiledContent.Node>().ToArray();
            int position = Array.FindIndex(siblings, child => child.Index == index);
            int target = position + delta;
            return position >= 0 && (uint)target < (uint)siblings.Length && model.Nodes[siblings[target].Index].Kind == "button";
        }

        private bool AcceptEdit(CompiledUiDescription edited, int selectedIndex, string status,
            IReadOnlyDictionary<int, int>? authoredNodeIndexMap = null)
        {
            if (_project is not null || _hasModelBindings)
            {
                SetStatus("This edit has no source-span route that preserves project controls and binding declarations.");
                return false;
            }
            if (PreserveSource)
            {
                SetStatus("This visual edit is unavailable in preserve-source mode.");
                return false;
            }
            if (SourceOnly)
            {
                SetStatus("Visual editing is disabled in source-only mode. Edit the HTML and Apply it instead.");
                return false;
            }
            if (_appliedHtmlPartials.Count != 0)
            {
                SetStatus("This edit requires a caller-owned source span. HTML partial placements are retained as separate files.");
                return false;
            }
            string sourceBeforeEdit = _source.Text;
            bool documentEnvelope = DesignerSourceEdits.IsHtmlEnvelope(_source.Text);
            DesignerCompileResult? envelopeCompileResult = null;
            string html;
            if (documentEnvelope)
            {
                html = DesignerSourceEdits.ReplaceEnvelopeRoot(_source.Text,
                    HtmlSourceWriter.Write(edited, subtreeRootIndex: edited.RootNodeIndex,
                        authoredSource: _source.Text, authoredDescription: _description,
                        authoredNodeIndexMap: authoredNodeIndexMap));
                envelopeCompileResult = CompileSource(html, _sourcePath ?? "designer-form.html");
            }
            else html = HtmlSourceWriter.Write(edited, authoredSource: _source.Text, authoredDescription: _description,
                authoredNodeIndexMap: authoredNodeIndexMap);
            var compiled = envelopeCompileResult?.Description ?? CompileEditedHtml(html, _sourcePath ?? "designer-form.html");
            var candidate = CreatePreviewDocument(compiled);
            bool committed = false;
            try
            {
                ReplaceDocument(candidate, () =>
                {
                    committed = true;
                    _description = compiled; _selectedNodeIndex = selectedIndex;
                    if (envelopeCompileResult is not null)
                    {
                        PublishPartialProvenance(envelopeCompileResult);
                        if (!CatalogueMode && !PreserveSource) PublishRelativeCssInputs(envelopeCompileResult.RelativeCssInputs);
                    }
                    var visibleNodes = Selectable(compiled).ToArray();
                    int selectedRow = selectedIndex >= 0 && selectedIndex < compiled.Nodes.Count
                        ? Array.IndexOf(visibleNodes, compiled.Nodes[selectedIndex]) : -1;
                    _page = selectedRow < 0 ? 0 : selectedRow / PageSize;
                    EnsureSourceMatchesCandidate(html);
                    _lastAppliedText = html;
                }, () => ReplaceSourceBeforePreviewRetirement(sourceBeforeEdit, html));
                RefreshEditor(); SetStatus(status);
            }
            catch (Exception error)
            {
                RefreshEditor();
                SetStatus(committed ? $"Preview replacement committed; follow-up work reported: {error.Message}" : error.Message);
            }
            return committed;
        }

        private void MovePreservedToolbarButton(CompiledUiDescription model, int index, int delta)
        {
            if (delta is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(delta));
            int parent = ParentOf(model, index);
            if (model.Nodes[index].Kind != "button" || (uint)parent >= (uint)model.Nodes.Count || model.Nodes[parent].Kind != "toolbar")
                throw new InvalidOperationException("Preserve-source reordering is limited to Button siblings in a ToolBar.");
            CompiledContent.Node[] siblings = model.Nodes[parent].Content.OfType<CompiledContent.Node>().ToArray();
            int position = Array.FindIndex(siblings, child => child.Index == index);
            int targetPosition = position + delta;
            if (position < 0 || (uint)targetPosition >= (uint)siblings.Length || model.Nodes[siblings[targetPosition].Index].Kind != "button")
                throw new InvalidOperationException("The selected toolbar Button has no adjacent Button in that direction.");
            int siblingIndex = siblings[targetPosition].Index;

            var content = model.Nodes[parent].Content.ToList();
            int sourceItem = content.FindIndex(item => item is CompiledContent.Node child && child.Index == index);
            int targetItem = content.FindIndex(item => item is CompiledContent.Node child && child.Index == siblingIndex);
            if (sourceItem < 0 || targetItem < 0) throw new InvalidDataException("Toolbar Button order is ambiguous in the compiled source model.");
            (content[sourceItem], content[targetItem]) = (content[targetItem], content[sourceItem]);
            CompiledUiDescription expected = Reindex(ReplaceNode(model, parent,
                Copy(model.Nodes[parent], content: content)), out Dictionary<int, int> indexMap);
            string source = DesignerSourceEdits.MoveSibling(_source.Text, model, index, siblingIndex, before: delta < 0);
            ApplyPreservedEdit(source, expected, indexMap[index], "Toolbar Button order changed while retaining the surrounding HTML.");
        }

        private void ApplyPreservedEdit(string source, CompiledUiDescription expected, int selectedIndex, string status)
        {
            string sourceBeforeEdit = _source.Text;
            string path = _sourcePath ?? _path.Text.Trim();
            CompiledUiDescription? parsed = null;
            bool committed = false;
            try
            {
                DesignerCompileResult compileResult = CompileSource(source, path);
                parsed = compileResult.Description;
                ValidateWithTemporaryPreview(parsed);
                if (!SameCompiledNodes(expected, parsed))
                    throw new InvalidDataException("The source-preserving edit did not produce the expected compiled control tree.");
                if ((uint)selectedIndex >= (uint)parsed.Nodes.Count)
                    throw new InvalidDataException("The edited selection is outside the compiled candidate.");
                var candidate = CreatePreviewDocument(parsed);
                ReplaceDocument(candidate, () =>
                {
                    committed = true;
                    _hasModelBindings = compileResult.BindingPlan is not null;
                    if (LinkedPreserveSource) _sourceOnlyRefreshDiagnostic = null;
                    _description = parsed;
                    PublishPartialProvenance(compileResult);
                    EnsureSourceMatchesCandidate(source);
                    _lastAppliedText = source;
                    _selectedNodeIndex = selectedIndex;
                    int selectedRow = Array.IndexOf(Selectable(parsed).ToArray(), parsed.Nodes[selectedIndex]);
                    _page = selectedRow < 0 ? 0 : selectedRow / PageSize;
                }, () => ReplaceSourceBeforePreviewRetirement(sourceBeforeEdit, source));
                RefreshEditor();
                SetStatus(status);
            }
            catch (Exception error)
            {
                RefreshEditor();
                SetStatus(committed
                    ? $"Preview replacement committed; follow-up work reported: {error.Message}"
                    : FormatSourceError(error, parsed));
            }
        }

        private bool CommitSourcePreservingEdit(string source, CompiledUiDescription expected, int selectedIndex,
            string status, int? ignoreSelectedInlineStyle = null,
            (int NodeIndex, int ContentIndex)? allowJoinedTextAt = null)
        {
            string sourceBeforeEdit = _source.Text;
            string path = _sourcePath ?? _path.Text.Trim();
            CompiledUiDescription? parsed = null;
            bool committed = false;
            try
            {
                DesignerCompileResult compileResult = RelativeCssEditMode
                    ? CompileRelativeHtmlEdit(source, path)
                    : CompileSource(source, path);
                parsed = compileResult.Description;
                if (!SameHtmlPartials(_appliedHtmlPartials, compileResult.HtmlPartials))
                    throw new InvalidDataException("A consumed HTML partial changed on disk. Apply the source before making visual edits.");
                bool matches = ignoreSelectedInlineStyle is int styleIndex
                    ? SameCompiledNodesExceptInlineStyle(expected, parsed, styleIndex)
                    : SameCompiledNodes(expected, parsed, allowJoinedTextAt);
                if (!matches)
                    throw new InvalidDataException("The source-preserving edit did not produce the expected compiled control tree.");
                if ((uint)selectedIndex >= (uint)parsed.Nodes.Count)
                    throw new InvalidDataException("The edited selection is outside the compiled candidate.");
                var candidate = CreatePreviewDocument(parsed);
                ReplaceDocument(candidate, () =>
                {
                    committed = true;
                    _hasModelBindings = compileResult.BindingPlan is not null;
                    _description = parsed;
                    PublishPartialProvenance(compileResult);
                    EnsureSourceMatchesCandidate(source);
                    _lastAppliedText = source;
                    _selectedNodeIndex = selectedIndex;
                    int selectedRow = Array.IndexOf(Selectable(parsed).ToArray(), parsed.Nodes[selectedIndex]);
                    _page = selectedRow < 0 ? 0 : selectedRow / PageSize;
                    SelectSourceFile("html", updateLayout: false);
                }, () => ReplaceSourceBeforePreviewRetirement(sourceBeforeEdit, source));
                ApplyLayout(_lastViewport);
                RefreshEditor();
                RefreshRelativeCssModeControls();
                SetStatus(status);
                return committed;
            }
            catch (Exception error)
            {
                RefreshEditor();
                SetStatus(committed
                    ? $"Preview replacement committed; follow-up work reported: {error.Message}"
                    : FormatSourceError(error, parsed));
                return committed;
            }
        }

        private static bool SameHtmlPartials(IReadOnlyList<RelativeHtmlPartialInput> expected,
            IReadOnlyList<RelativeHtmlPartialInput> actual)
        {
            if (expected.Count != actual.Count) return false;
            for (int i = 0; i < expected.Count; i++)
                if (!PathEquals(expected[i].Identity, actual[i].Identity) ||
                    !PathEquals(expected[i].Path, actual[i].Path) ||
                    !string.Equals(expected[i].Text, actual[i].Text, StringComparison.Ordinal)) return false;
            return true;
        }

        private void EnsureAppliedPartialSnapshotCurrent()
        {
            if (_appliedHtmlPartials.Count == 0) return;
            if (_projectRoot is null) throw new InvalidOperationException("The applied HTML partial snapshot has no project root.");
            foreach (RelativeHtmlPartialInput applied in _appliedHtmlPartials)
            {
                string path = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, applied.Identity);
                if (!PathEquals(path, applied.Path))
                    throw new InvalidDataException("A consumed HTML partial path changed. Apply the caller source before visual edits.");
                string current = new CssCatalogueFileReader().ReadStrictUtf8(path, $"HTML partial '{applied.Identity}'");
                if (!string.Equals(applied.Text, current, StringComparison.Ordinal))
                    throw new InvalidDataException("A consumed HTML partial changed on disk. Apply the caller source before visual edits.");
            }
        }

        private bool IsPartialNode(CompiledUiDescription model, int index)
        {
            return (uint)index < (uint)model.Nodes.Count && _appliedHtmlPartialNodes.ContainsKey(index);
        }

        private void OpenSelectedPartialSource()
        {
            if (_promptVisible || _projectRoot is null || _description is null ||
                _selectedNodeIndex is not int selected || !IsPartialNode(_description, selected))
            {
                SetStatus("Select an applied HTML partial placement before opening its source.");
                return;
            }
            OpenPartialSource(_appliedHtmlPartialNodes[selected].SourcePath);
        }

        private void OpenPartialSource(string sourcePath)
        {
            try
            {
                if (_promptVisible || _projectRoot is null || _description is null)
                    throw new InvalidOperationException("Applied partial source is unavailable in the current Designer session.");
                string path = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, sourcePath);
                EnsureAppliedPartialSnapshotCurrent();
                RelativeHtmlPartialInput? applied = _appliedHtmlPartials.FirstOrDefault(input =>
                    PathEquals(input.Identity, path) && PathEquals(input.Path, path));
                if (applied is null)
                    throw new InvalidDataException("The requested file is not in the current committed partial provenance.");

                string process = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the Designer executable.");
                var start = new ProcessStartInfo(process)
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppContext.BaseDirectory
                };
                if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Program).Assembly.Location);
                start.ArgumentList.Add("--preserve-source");
                start.ArgumentList.Add(path);
                start.ArgumentList.Add("--project-root");
                start.ArgumentList.Add(_projectRoot);
                start.ArgumentList.Add("--partial-source");
                using Process child = Process.Start(start) ?? throw new InvalidOperationException("The partial source editor did not start.");
                SetStatus($"Opened the revalidated partial source in a separate Designer process (PID {child.Id}).");
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private bool HasCallerSource(CompiledUiDescription model, int index)
        {
            if (model.SourceMap is null || _sourcePath is null || (uint)index >= (uint)model.Nodes.Count) return false;
            CompiledSourceLocation? location = model.SourceMap.Locations.FirstOrDefault(item =>
                item.Kind == CompiledSourceRecordKind.Node && item.OwnerIndex == index);
            return location is not null && PathEquals(location.File, _sourcePath);
        }

        private static IEnumerable<int> DescendantNodeIndexes(CompiledUiDescription model, int root)
        {
            var pending = new Stack<int>();
            var seen = new HashSet<int>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                int index = pending.Pop();
                if ((uint)index >= (uint)model.Nodes.Count || !seen.Add(index)) continue;
                yield return index;
                foreach (CompiledContent.Node child in model.Nodes[index].Content.OfType<CompiledContent.Node>()) pending.Push(child.Index);
            }
        }

        private bool HasPartialInSubtree(CompiledUiDescription model, int root) =>
            DescendantNodeIndexes(model, root).Any(index => IsPartialNode(model, index));

        private bool CanMoveWithoutPartial(CompiledUiDescription model, int index, int delta)
        {
            if (HasPartialInSubtree(model, index)) return false;
            int parent = ParentOf(model, index);
            if ((uint)parent >= (uint)model.Nodes.Count) return true;
            CompiledContent[] content = model.Nodes[parent].Content.ToArray();
            int position = Array.FindIndex(content, item => item is CompiledContent.Node child && child.Index == index);
            int target = position + delta;
            return position < 0 || (uint)target >= (uint)content.Length ||
                content[target] is not CompiledContent.Node targetNode || !HasPartialInSubtree(model, targetNode.Index);
        }

        private void PublishPartialProvenance(DesignerCompileResult compileResult)
        {
            _appliedHtmlPartials = Array.AsReadOnly(compileResult.HtmlPartials.ToArray());
            _appliedHtmlPartialNodes = compileResult.PartialNodes.ToDictionary(item => item.NodeIndex);
        }

        private static bool SameCompiledNodes(CompiledUiDescription expected, CompiledUiDescription actual) =>
            DesignerSourceEdits.SameCompiledNodes(expected, actual);

        private static bool SameCompiledNodes(CompiledUiDescription expected, CompiledUiDescription actual,
            (int NodeIndex, int ContentIndex)? allowJoinedTextAt)
        {
            if (expected.RootNodeIndex != actual.RootNodeIndex || expected.Nodes.Count != actual.Nodes.Count) return false;
            for (int i = 0; i < expected.Nodes.Count; i++)
            {
                CompiledNodeDefinition left = expected.Nodes[i], right = actual.Nodes[i];
                bool sameContent = left.Content.SequenceEqual(right.Content);
                if (!sameContent && allowJoinedTextAt is { } join && i == join.NodeIndex)
                    sameContent = SameContentWithJoinedText(left.Content, right.Content, join.ContentIndex);
                if (left.Kind != right.Kind || left.Id != right.Id || left.Tag != right.Tag ||
                    left.IsInstanceBoundary != right.IsInstanceBoundary ||
                    !left.Classes.SequenceEqual(right.Classes, StringComparer.Ordinal) ||
                    !left.Properties.SequenceEqual(right.Properties) ||
                    !left.InlineStyle.SequenceEqual(right.InlineStyle) ||
                    !sameContent || !left.Events.SequenceEqual(right.Events)) return false;
            }
            return true;
        }

        private static bool SameContentWithJoinedText(IReadOnlyList<CompiledContent> expected,
            IReadOnlyList<CompiledContent> actual, int contentIndex)
        {
            if (contentIndex < 0 || contentIndex + 1 >= expected.Count || actual.Count != expected.Count - 1 ||
                expected[contentIndex] is not CompiledContent.Text before ||
                expected[contentIndex + 1] is not CompiledContent.Text after) return false;

            for (int expectedIndex = 0, actualIndex = 0; expectedIndex < expected.Count; expectedIndex++, actualIndex++)
            {
                CompiledContent expectedItem = expected[expectedIndex];
                if (expectedIndex == contentIndex)
                {
                    var joined = CompiledContent.TextRun(before.Value + after.Value);
                    if (!Equals(actual[actualIndex], joined)) return false;
                    expectedIndex++;
                    continue;
                }
                if (!Equals(expectedItem, actual[actualIndex])) return false;
            }
            return true;
        }

        private static bool SameCompiledNodesExceptInlineStyle(CompiledUiDescription expected,
            CompiledUiDescription actual, int ignoredStyleIndex)
        {
            if ((uint)ignoredStyleIndex >= (uint)expected.Nodes.Count ||
                expected.RootNodeIndex != actual.RootNodeIndex || expected.Nodes.Count != actual.Nodes.Count) return false;
            for (int i = 0; i < expected.Nodes.Count; i++)
            {
                CompiledNodeDefinition left = expected.Nodes[i], right = actual.Nodes[i];
                if (left.Kind != right.Kind || left.Id != right.Id || left.Tag != right.Tag ||
                    left.IsInstanceBoundary != right.IsInstanceBoundary ||
                    !left.Classes.SequenceEqual(right.Classes, StringComparer.Ordinal) ||
                    !left.Properties.SequenceEqual(right.Properties) ||
                    i != ignoredStyleIndex && !left.InlineStyle.SequenceEqual(right.InlineStyle) ||
                    !left.Content.SequenceEqual(right.Content) || !left.Events.SequenceEqual(right.Events)) return false;
            }
            return true;
        }

        private static bool InspectorCandidateMatches(CompiledUiDescription original, CompiledUiDescription candidate,
            int index, string source, string id, string classes, string width, string height, string? viewportHeight)
            => DesignerSourceEdits.InspectorCandidateMatches(original, candidate, index, source, id, classes, width, height, viewportHeight);

        private void ReplaceSourceBeforePreviewRetirement(string expectedText, string replacementText)
        {
            if (!string.Equals(_source.Text, expectedText, StringComparison.Ordinal))
                throw new InvalidOperationException("The source changed while the preview candidate was being prepared; the visual edit was not applied.");
            RetireDragSourceForValidatedReplacement();
            if (!ReplaceSourceWithHistory(expectedText, replacementText))
            {
                string message = !string.Equals(_source.Text, expectedText, StringComparison.Ordinal)
                    ? "The source changed while the visual edit was being recorded; the preview was not replaced."
                    : !_sourceHistory.CanAccept(expectedText, replacementText)
                        ? "This edit is too large to retain in the text history."
                        : "The source replacement was refused; the preview was not replaced.";
                throw new InvalidOperationException(message);
            }
        }

        private bool ReplaceSourceWithHistory(string expectedText, string text)
        {
            string currentText = _source.Text;
            if (!string.Equals(currentText, expectedText, StringComparison.Ordinal))
            {
                SetStatus("The source changed before the visual edit could be recorded; the preview was not replaced.");
                return false;
            }
            if (string.Equals(currentText, text, StringComparison.Ordinal)) return true;
            bool canAccept = _sourceHistory.CanAccept(currentText, text);
            _syncingSource = true;
            try
            {
                _source.Select(0, currentText.Length);
                if (!string.Equals(_source.Text, currentText, StringComparison.Ordinal))
                {
                    SetStatus("The source changed before the visual edit could be recorded; the preview was not replaced.");
                    return false;
                }
                _source.ReplaceSelection(text);
            }
            finally { _syncingSource = false; }
            if (!string.Equals(_source.Text, text, StringComparison.Ordinal))
            {
                if (canAccept)
                    SetStatus("The source changed while the visual edit was being recorded; the preview was not replaced.");
                return false;
            }
            return true;
        }

        private void EnsureSourceMatchesCandidate(string text)
        {
            if (!string.Equals(_source.Text, text, StringComparison.Ordinal))
                throw new InvalidOperationException("The source changed while the preview was being replaced; the preview is not recorded as applied to that source.");
        }

        private (int Index, int Page) MapSelectionForApply(CompiledUiDescription next,
            IReadOnlyList<HtmlPartialNodeMetadata> nextPartialNodes)
        {
            int index = MapSelectedNode(_description, _selectedNodeIndex, next, nextPartialNodes)
                ?? FirstCallerSelectableIndex(next, nextPartialNodes);
            if (index < 0) index = next.RootNodeIndex;
            int ordinal = Array.IndexOf(Selectable(next).ToArray(), next.Nodes[index]);
            return (index, ordinal < 0 ? 0 : ordinal / PageSize);
        }

        private static int FirstCallerSelectableIndex(CompiledUiDescription description,
            IReadOnlyList<HtmlPartialNodeMetadata> partialNodes)
        {
            var partialIndexes = partialNodes.Select(item => item.NodeIndex).ToHashSet();
            var selectable = new HashSet<CompiledNodeDefinition>(Selectable(description), ReferenceEqualityComparer.Instance);
            for (int index = 0; index < description.Nodes.Count; index++)
                if (selectable.Contains(description.Nodes[index]) && !partialIndexes.Contains(index)) return index;
            return description.RootNodeIndex;
        }

        private int? MapSelectedNode(CompiledUiDescription? previous, int? previousIndex, CompiledUiDescription next,
            IReadOnlyList<HtmlPartialNodeMetadata> nextPartialNodes)
        {
            if (previous is null || previousIndex is not int index || (uint)index >= (uint)previous.Nodes.Count) return null;
            if (_appliedHtmlPartialNodes.TryGetValue(index, out HtmlPartialNodeMetadata? partial))
            {
                int? nextPlacement = MapPartialPlacementRoot(previous, partial.PlacementRootIndex, next, nextPartialNodes);
                if (nextPlacement is null) return null;
                if (index == partial.PlacementRootIndex) return nextPlacement;
                int[]? selectedPath = AuthoredNodePathFromAncestor(previous, index, partial.PlacementRootIndex);
                CompiledNodeDefinition selected = previous.Nodes[index];
                HtmlPartialNodeMetadata[] placementNodes = nextPartialNodes
                    .Where(item => item.PlacementRootIndex == nextPlacement.Value).ToArray();
                HtmlPartialNodeMetadata[] sameSourceOffset = placementNodes.Where(item =>
                    PathEquals(item.SourcePath, partial.SourcePath) && item.SourceOffset == partial.SourceOffset &&
                    SameNodeIdentity(selected, next.Nodes[item.NodeIndex])).ToArray();
                if (sameSourceOffset.Length == 1) return sameSourceOffset[0].NodeIndex;
                int[] identityMatches = placementNodes.Where(item => selected.Id is not null &&
                        SameNodeIdentity(selected, next.Nodes[item.NodeIndex]))
                    .Select(item => item.NodeIndex).ToArray();
                if (identityMatches.Length == 1) return identityMatches[0];
                if (selectedPath is not null)
                    foreach (HtmlPartialNodeMetadata candidate in placementNodes)
                    {
                        int[]? candidatePath = AuthoredNodePathFromAncestor(next, candidate.NodeIndex, nextPlacement.Value);
                        if (candidatePath is not null && selectedPath.SequenceEqual(candidatePath) &&
                            SameNodeIdentity(selected, next.Nodes[candidate.NodeIndex])) return candidate.NodeIndex;
                    }
                return nextPlacement;
            }
            int? mapped = MapNodeIdentityOrPath(previous, index, next);
            return mapped;
        }

        private static int? MapPartialPlacementRoot(CompiledUiDescription previous, int previousRoot,
            CompiledUiDescription next, IReadOnlyList<HtmlPartialNodeMetadata> nextPartialNodes)
        {
            int[] roots = nextPartialNodes.Where(item => item.NodeIndex == item.PlacementRootIndex)
                .Select(item => item.NodeIndex).Distinct().ToArray();
            CompiledNodeDefinition selected = previous.Nodes[previousRoot];
            int[] identityMatches = roots.Where(index => selected.Id is not null &&
                    selected.Kind == next.Nodes[index].Kind && selected.Tag == next.Nodes[index].Tag &&
                    string.Equals(selected.Id, next.Nodes[index].Id, StringComparison.Ordinal))
                .ToArray();
            if (identityMatches.Length == 1) return identityMatches[0];
            int[]? path = AuthoredNodePath(previous, previousRoot);
            if (path is null || !TryResolveAuthoredNodePath(next, path, out int pathIndex) ||
                !roots.Contains(pathIndex) || !SameNodeIdentity(selected, next.Nodes[pathIndex])) return null;
            return pathIndex;
        }

        private static int[]? AuthoredNodePathFromAncestor(CompiledUiDescription description, int index, int ancestor)
        {
            var path = new List<int>();
            while (index != ancestor)
            {
                int parent = ParentOf(description, index);
                if ((uint)parent >= (uint)description.Nodes.Count) return null;
                CompiledContent.Node[] siblings = description.Nodes[parent].Content.OfType<CompiledContent.Node>().ToArray();
                int position = Array.FindIndex(siblings, child => child.Index == index);
                if (position < 0) return null;
                path.Add(position);
                index = parent;
            }
            path.Reverse();
            return path.ToArray();
        }

        private static int? MapNodeIdentityOrPath(CompiledUiDescription previous, int index, CompiledUiDescription next)
        {
            CompiledNodeDefinition selected = previous.Nodes[index];
            int[]? path = AuthoredNodePath(previous, index);
            int[] identityMatches = next.Nodes.Select((node, nodeIndex) => (node, nodeIndex))
                .Where(item => SameNodeIdentity(selected, item.node) && selected.Id is not null)
                .Select(item => item.nodeIndex).ToArray();
            if (identityMatches.Length == 1) return identityMatches[0];
            if (path is null || !TryResolveAuthoredNodePath(next, path, out int pathIndex) ||
                !SameNodeIdentity(selected, next.Nodes[pathIndex])) return null;
            return pathIndex;
        }

        private static bool SameNodeIdentity(CompiledNodeDefinition left, CompiledNodeDefinition right) =>
            left.Kind == right.Kind && left.Tag == right.Tag && left.Id == right.Id &&
            left.Classes.SequenceEqual(right.Classes, StringComparer.Ordinal);

        private static int[]? AuthoredNodePath(CompiledUiDescription description, int index)
        {
            var path = new List<int>();
            while (index != description.RootNodeIndex)
            {
                int parent = ParentOf(description, index);
                if ((uint)parent >= (uint)description.Nodes.Count) return null;
                CompiledContent.Node[] siblings = description.Nodes[parent].Content.OfType<CompiledContent.Node>().ToArray();
                int position = Array.FindIndex(siblings, child => child.Index == index);
                if (position < 0) return null;
                path.Add(position);
                index = parent;
            }
            path.Reverse();
            return path.ToArray();
        }

        private static bool TryResolveAuthoredNodePath(CompiledUiDescription description, IReadOnlyList<int> path, out int index)
        {
            index = description.RootNodeIndex;
            foreach (int childOrdinal in path)
            {
                CompiledContent.Node[] children = description.Nodes[index].Content.OfType<CompiledContent.Node>().ToArray();
                if ((uint)childOrdinal >= (uint)children.Length) return false;
                index = children[childOrdinal].Index;
            }
            return (uint)index < (uint)description.Nodes.Count;
        }

        private bool Save()
        {
            try
            {
                string path = _path.Text.Trim();
                return SaveTo(path);
            }
            catch (Exception error) { SetStatus(error.Message); return false; }
        }

        private bool SaveTo(string path)
        {
            bool savingKnownPartial = IsKnownPartialSource;
            string? originalPartialPath = _knownPartialSourcePath;
            var stagedCss = new List<(RelativeCssFile File, DesignerSourceFile.StagedFile Stage)>();
            DesignerSourceFile.StagedFile? stagedHtml = null;
            var savedCss = new List<RelativeCssFile>();
            bool htmlSaved = false;
            bool linkedSave = !PreserveSource && !CatalogueMode &&
                (_relativeCssSourceOnly || _relativeCssSession.Files.Count > 0 || _appliedHtmlPartials.Count > 0);
            Exception? failure = null;
            string? savedPath = null;
            try
            {
                if (_pendingOpenSourcePath is not null && _sourcePath is not null &&
                    !TryPathEquals(_pendingOpenSourcePath, _sourcePath))
                    throw new InvalidOperationException("Save is unavailable while a different or invalid Open path is unresolved. Apply it or discard it first.");
                path = _projectRoot is null
                    ? Path.GetFullPath(path)
                    : RelativeCssSource.ValidateProjectRootDestination(_projectRoot, path);
                if (FilePathIdentity.PathsAliasAny(path, _appliedHtmlPartials.Select(input => input.Path)))
                    throw new InvalidOperationException("Save cannot replace a file consumed as an HTML partial. Save the caller HTML to its own path.");
                if (Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".htm")) throw new InvalidDataException("Save requires an .html or .htm source path.");
                if (CatalogueMode && !string.Equals(path, _sourceSessionPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("This CSS catalogue is scoped to the HTML file opened at startup; Save must use that path.");
                if (linkedSave && _sourcePath is not null && !PathEquals(path, _sourcePath))
                    throw new InvalidOperationException("Relative CSS Save must use the opened HTML path so linked stylesheet paths keep their root.");
                string source = _source.Text;
                RelativeCssFile[] dirtyCss = !PreserveSource && !CatalogueMode
                    ? _relativeCssSession.Files.Where(file => file.IsDirty).ToArray()
                    : [];
                DesignerSourceFile.Snapshot? htmlBaseline = _sourceFileBaseline;
                if (htmlBaseline is not null && !PathEquals(htmlBaseline.FullPath, path)) htmlBaseline = null;
                bool htmlNeedsSave = htmlBaseline is null || !string.Equals(_lastSavedText, source, StringComparison.Ordinal);
                bool guardedSave = linkedSave || htmlBaseline is not null;
                foreach (RelativeCssFile file in dirtyCss)
                    ValidateProjectRootDestinationIfEnabled(file.Path);
                bool hasBom = guardedSave
                    ? htmlBaseline?.HasUtf8Bom ?? false
                    : (PreserveSource || RelativeCssEditMode) && _preserveSourceHasUtf8Bom;
                if (guardedSave)
                {
                    RelativeCssFile? invalidCss = dirtyCss.FirstOrDefault(file => !file.BaselineIsValidUtf8);
                    if (invalidCss is not null)
                        throw new InvalidOperationException($"Linked CSS Save is disabled because '{invalidCss.Path}' was not valid UTF-8. Its draft is retained and no files were changed.");

                    if (htmlNeedsSave) ValidateProjectRootDestinationIfEnabled(path);
                    if (htmlNeedsSave) stagedHtml = DesignerSourceFile.Stage(path, source, hasBom, HtmlSourceMaximumBytes);
                    foreach (RelativeCssFile file in dirtyCss)
                        stagedCss.Add((file, DesignerSourceFile.Stage(file.Path, file.Editor.Text, file.HasUtf8Bom, 1_048_576)));

                    if (htmlNeedsSave) ValidateHtmlSaveDestination(path, htmlBaseline);
                    foreach ((RelativeCssFile file, _) in stagedCss)
                    {
                        ValidateProjectRootDestinationIfEnabled(file.Path);
                        ValidateLinkedCssSaveDestination(file);
                    }

                    foreach ((RelativeCssFile file, DesignerSourceFile.StagedFile stage) in stagedCss)
                    {
                        ValidateProjectRootDestinationIfEnabled(file.Path);
                        ValidateLinkedCssSaveDestination(file);
                        file.UpdateSavedBaseline(stage.Replace());
                        savedCss.Add(file);
                    }
                    if (stagedHtml is not null)
                    {
                        ValidateProjectRootDestinationIfEnabled(path);
                        ValidateHtmlSaveDestination(path, htmlBaseline);
                        _sourceFileBaseline = stagedHtml.Replace();
                        htmlSaved = true;
                    }
                }
                else
                {
                    ValidateProjectRootDestinationIfEnabled(path);
                    stagedHtml = DesignerSourceFile.StageStandalone(path, source, hasBom);
                    ValidateProjectRootDestinationIfEnabled(path);
                    _sourceFileBaseline = stagedHtml.Replace();
                    htmlSaved = true;
                }
                if (htmlSaved)
                {
                    _sourcePath = path; _path.Text = _sourcePath; _lastSavedText = source;
                }
                _preserveSourceHasUtf8Bom = hasBom;
                savedPath = _sourcePath ?? path;
            }
            catch (Exception error) { failure = error; }

            foreach ((_, DesignerSourceFile.StagedFile stage) in stagedCss)
            {
                try { stage.Dispose(); }
                catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            }
            try { stagedHtml?.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }

            if (savedCss.Count > 0)
            {
                foreach (RelativeCssFile file in savedCss) _relativeCssDirtyState[file.Path] = file.IsDirty;
                try { PruneCleanRelativeCssFiles(); }
                catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            }
            if (failure is not null)
            {
                if (htmlSaved || savedCss.Count > 0)
                {
                    string saved = string.Join(", ", savedCss.Select(file => file.Path)
                        .Concat(htmlSaved ? [path] : []));
                    SetStatus($"Partial save: saved {saved}; remaining drafts are retained. {failure.Message}");
                }
                else if (!linkedSave) SetStatus(failure.Message);
                else SetStatus($"Save failed; no files were changed and linked CSS drafts remain in their editors. {failure.Message}");
                return false;
            }

            if (htmlSaved && _openedRelativeCssSaveBackPath is not null &&
                !PathEquals(path, _openedRelativeCssSaveBackPath))
                _openedRelativeCssSaveBackPath = null;

            if (savingKnownPartial && htmlSaved && !PathEquals(path, originalPartialPath!)) RefreshEditor();

            SetStatus(savedCss.Count == 0
                ? $"Saved source to {savedPath}"
                : htmlSaved
                    ? $"Saved HTML and {savedCss.Count} stylesheet{(savedCss.Count == 1 ? string.Empty : "s")} to disk."
                    : $"Saved {savedCss.Count} stylesheet{(savedCss.Count == 1 ? string.Empty : "s")}; HTML was unchanged.");
            return true;
        }

        private void ValidateProjectRootDestinationIfEnabled(string path)
        {
            if (_projectRoot is not null) _ = RelativeCssSource.ValidateProjectRootDestination(_projectRoot, path);
        }

        private static void ValidateHtmlSaveDestination(string path, DesignerSourceFile.Snapshot? baseline)
        {
            DesignerSourceFile.Snapshot current = DesignerSourceFile.CaptureOptionalFingerprint(path, HtmlSourceMaximumBytes);
            if (baseline is null)
            {
                if (current.Exists)
                    throw new InvalidOperationException("Conflict: the HTML destination exists without a matching file baseline. Open it again before saving.");
                return;
            }

            if (baseline.Exists != current.Exists)
                throw new InvalidOperationException(current.Exists
                    ? "Conflict: the HTML destination was created after it was opened. Open it again before saving."
                    : "Conflict: the HTML destination was removed after it was opened. Open it again before saving.");
            if (baseline.Exists && !baseline.Digest!.AsSpan().SequenceEqual(current.Digest!))
                throw new InvalidOperationException("Conflict: the HTML destination changed after it was opened. Open it again before saving.");
            if (baseline.Exists && !baseline.IsUtf8)
                throw new InvalidOperationException("HTML Save is disabled because the opened source is not valid UTF-8. The file was not changed.");
        }

        private static void ValidateLinkedCssSaveDestination(RelativeCssFile file)
        {
            byte[]? baselineDigest = file.BaselineSha256;
            if (baselineDigest is null)
                throw new InvalidOperationException($"Conflict: linked CSS '{file.Path}' has no disk baseline. Its draft was retained.");
            DesignerSourceFile.Snapshot current = DesignerSourceFile.CaptureOptionalFingerprint(file.Path, 1_048_576);
            if (!current.Exists || !baselineDigest.AsSpan().SequenceEqual(current.Digest!))
                throw new InvalidOperationException($"Conflict: linked CSS '{file.Path}' changed or was removed after it was opened. Its draft was retained.");
            if (!current.IsUtf8)
                throw new InvalidOperationException($"Linked CSS Save is disabled because '{file.Path}' is no longer valid UTF-8. Its draft was retained.");
        }

        private bool SaveCurrentForTransition()
        {
            if (_sourcePath is null) return Save();
            return SaveTo(_sourcePath);
        }

        private bool TryPrepareWorkbenchRun(out CompiledUiDescription description)
        {
            description = null!;
            if (_promptVisible || _workbenchProjectPath is null || _workbenchSourcePath is null || CatalogueMode || PreserveSource)
            { SetStatus("Workbench Run requires its ordinary bound HTML form."); return false; }
            if (_sourcePath is null || !PathEquals(_sourcePath, _workbenchSourcePath) ||
                !PathEquals(_path.Text.Trim(), _workbenchSourcePath))
            { SetStatus("Workbench Run is limited to the original bound workbench.html path."); return false; }
            try
            {
                if (ReadRequestedFrameSettings() != _appliedFrameSettings)
                { SetStatus("Apply the frame and theme settings before Workbench Run."); return false; }
            }
            catch (Exception error)
            { SetStatus($"Frame or theme settings are invalid: {error.Message}"); return false; }

            if (!ApplySource()) return false;
            if (_description is null || _lastAppliedText is null || HasUnappliedSource)
            { SetStatus("Apply did not produce a current Workbench form."); return false; }

            description = _description;
            return true;
        }

        private void RunWorkbench()
        {
            if (_workbenchPublishInProgress)
            { SetStatus("Workbench publish is already running."); return; }
            if (_workbenchProcess is not null)
            { SetStatus("ProjectWorkbench is still running."); return; }
            if (!TryPrepareWorkbenchRun(out CompiledUiDescription description)) return;

            PrivateRunSnapshot snapshot;
            try { snapshot = CreateRunSnapshot(description); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or InvalidOperationException or IOException)
            { SetStatus($"Could not prepare ProjectWorkbench Run: {error.Message}"); return; }

            UiPostHandle posts = _posts ?? throw new InvalidOperationException("The Designer window is not ready to report Workbench Run status.");
            var cancellation = new CancellationTokenSource();
            long generation = unchecked(++_workbenchRunGeneration);
            string projectPath = _workbenchProjectPath!;
            CancellationToken cancellationToken = cancellation.Token;
            _workbenchPublishCancellation = cancellation;
            _workbenchPublishInProgress = true;
            _runButton.IsEnabled = false;
            SetStatus("Publishing ProjectWorkbench with the current applied form...");
            string sourcePath = _workbenchSourcePath!;
            _ = PublishWorkbenchAsync(posts, generation, cancellation, cancellationToken, projectPath, sourcePath, snapshot);
        }

        private async Task PublishWorkbenchAsync(UiPostHandle posts, long generation, CancellationTokenSource cancellation,
            CancellationToken cancellationToken, string projectPath, string sourcePath, PrivateRunSnapshot snapshot)
        {
            WorkbenchPublishResult? result = null;
            Exception? failure = null;
            try
            {
                result = await Task.Run(() => WorkbenchRun.PublishAsync(projectPath, snapshot, cancellationToken))
                    .ConfigureAwait(false);
            }
            catch (Exception error) { failure = error; }

            if (!posts.TryPost(() => CompleteWorkbenchPublish(generation, cancellation, cancellationToken,
                    projectPath, sourcePath, snapshot, result, failure)))
                return;
        }

        private void CompleteWorkbenchPublish(long generation, CancellationTokenSource cancellation,
            CancellationToken cancellationToken, string projectPath, string sourcePath, PrivateRunSnapshot snapshot,
            WorkbenchPublishResult? result, Exception? failure)
        {
            if (!ReferenceEquals(_workbenchPublishCancellation, cancellation))
            { cancellation.Dispose(); return; }
            _workbenchPublishCancellation = null;
            _workbenchPublishInProgress = false;
            cancellation.Dispose();
            RefreshWorkbenchRunAvailability();

            if (_disposed || generation != _workbenchRunGeneration) return;
            if (failure is null && result?.Succeeded == true)
            {
                if (!IsCurrentWorkbenchRun(cancellationToken, projectPath, sourcePath, snapshot))
                { SetStatus("ProjectWorkbench Run was not started because the applied form or window settings changed during publish. Apply and run again."); return; }
            }
            if (failure is not null)
            { SetStatus($"Workbench publish failed: {failure.Message}"); return; }
            if (result is null || !result.Succeeded)
            {
                string step = result?.FailedStep is { } failedStep ? $" at {failedStep}" : string.Empty;
                string log = result is null ? string.Empty : $" Log: {result.LogPath}";
                SetStatus($"Workbench publish failed{step}: {result?.Error ?? "No publish result was returned."}{log}");
                return;
            }
            WorkbenchLaunchResult launch = WorkbenchRun.Launch(result);
            if (!launch.Succeeded || launch.Process is null)
            { SetStatus($"Workbench launch failed: {launch.Error}"); return; }
            Process process = launch.Process;
            _workbenchProcess = process;
            SetStatus($"Started ProjectWorkbench (PID {process.Id}); publish output is retained at {result.OutputDirectory}.");
            _ = ObserveWorkbenchProcessAsync(process, _posts!, generation);
        }

        private async Task ObserveWorkbenchProcessAsync(Process process, UiPostHandle posts, long generation)
        {
            string status;
            try
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
                status = $"ProjectWorkbench exited with code {process.ExitCode}.";
            }
            catch (Exception error) { status = $"ProjectWorkbench process monitoring failed: {error.Message}"; }
            finally { process.Dispose(); }
            posts.TryPost(() => CompleteWorkbenchProcess(generation, process, status));
        }

        private void CompleteWorkbenchProcess(long generation, Process process, string status)
        {
            if (_disposed || generation != _workbenchRunGeneration || !ReferenceEquals(_workbenchProcess, process)) return;
            _workbenchProcess = null;
            RefreshWorkbenchRunAvailability();
            if (!_disposed && generation == _workbenchRunGeneration) SetStatus(status);
        }

        private void RunDocument()
        {
            string? snapshotPath = null;
            bool ownsSnapshot = false;
            try
            {
                if (IsKnownPartialSource)
                { SetStatus("A shared partial is not a standalone form. Save here, then Apply it in the containing form."); return; }
                if (_workbenchProjectPath is not null)
                { RunWorkbench(); return; }
                if (SourceOnly)
                { SetStatus("Run is disabled in source-only mode; Apply previews the HTML without saving or launching a separate form."); return; }
                if (PreserveSource)
                { SetStatus("Run is disabled in preserve-source mode; Save writes the exact source and Apply updates the preview."); return; }
                if (_description is null || _lastAppliedText is null)
                { SetStatus("There is no valid applied source to Run. Apply the source first."); return; }
                if (HasUnappliedSourceBuffer)
                { SetStatus("Source changes are unapplied. Apply the source before Run."); return; }
                if (UnsupportedRunHandlerMessage(_description) is { } unsupported)
                { SetStatus(unsupported); return; }
                if (ReadRequestedFrameSettings() != _appliedFrameSettings)
                { SetStatus("Apply the frame and theme settings before Run."); return; }
                Guid runId = Guid.NewGuid();
                string snapshotId = runId.ToString("N");
                snapshotPath = RunPresentationSnapshotPath(runId);
                CreateRunPresentationDirectory(runId);
                ownsSnapshot = true;
            PrivateRunSnapshot snapshot = CreateRunSnapshot(_description,
                    Math.Max(1, _frameClientRequest.Width), Math.Max(1, _frameClientRequest.Height));
                byte[] snapshotBytes = snapshot.Encode();
                using (var output = new FileStream(snapshotPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(snapshotBytes);
                }
                string process = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the current executable.");
                var start = new ProcessStartInfo(process)
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppContext.BaseDirectory,
                    RedirectStandardError = true
                };
                if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Program).Assembly.Location);
                start.ArgumentList.Add("--run-private"); start.ArgumentList.Add(snapshotId);
                UiPostHandle posts = _posts ?? throw new InvalidOperationException("The designer window is not ready to report Run status.");
                var child = new Process { StartInfo = start };
                try
                {
                    if (!child.Start()) throw new InvalidOperationException("The Run process did not start.");
                }
                catch { child.Dispose(); throw; }
                ownsSnapshot = false;
                int? childId = null;
                Exception? childIdFailure = null;
                try { childId = child.Id; }
                catch (Exception error) { childIdFailure = error; }
                _ = ObserveRunProcessAsync(child, posts, snapshotPath);
                if (childIdFailure is not null)
                    throw new InvalidOperationException("The Run process started, but its PID could not be read.", childIdFailure);
                SetStatus($"Started separate Run process (PID {childId}); its window is starting independently.");
            }
            catch (Exception error)
            {
                string message = error.Message;
                if (ownsSnapshot && snapshotPath is not null)
                {
                    try { DeleteRunPresentationSnapshot(snapshotPath); }
                    catch (Exception cleanupError) { message += $" Snapshot cleanup failed: {cleanupError.Message}"; }
                }
                SetStatus(message);
            }
        }

        private PrivateRunSnapshot CreateRunSnapshot(CompiledUiDescription description) =>
            CreateRunSnapshot(description, 1000, 680);

        private PrivateRunSnapshot CreateRunSnapshot(CompiledUiDescription description, double width, double height) =>
            PrivateRunSnapshot.Create(description, _appliedFrameSettings.Title, _appliedFrameSettings.ThemeName,
                _appliedFrameSettings.Mode, width, height, _appliedAppThemeCss, _appliedFrameCss);

        private bool IsCurrentWorkbenchRun(CancellationToken cancellationToken, string projectPath,
            string sourcePath, PrivateRunSnapshot snapshot)
        {
            if (cancellationToken.IsCancellationRequested) return false;
            if (HasUnappliedSource) return false;
            if (_description is null) return false;
            if (_workbenchProjectPath is null || _workbenchSourcePath is null || _sourcePath is null) return false;

            if (!PathEquals(_workbenchProjectPath, projectPath) || !PathEquals(_workbenchSourcePath, sourcePath) ||
                !PathEquals(_sourcePath, sourcePath) || !TryPathEquals(_path.Text.Trim(), sourcePath))
                return false;

            try
            {
                if (ReadRequestedFrameSettings() != _appliedFrameSettings) return false;
            }
            catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or
                                           InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return false;
            }

            try
            {
                byte[] currentSnapshot = CreateRunSnapshot(_description).Encode();
                byte[] publishedSnapshot = snapshot.Encode();
                return currentSnapshot.AsSpan().SequenceEqual(publishedSnapshot);
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or
                                           InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private async Task ObserveRunProcessAsync(Process child, UiPostHandle posts, string snapshotPath)
        {
            string status = string.Empty;
            bool exited = false;
            try
            {
                string standardError = await child.StandardError.ReadToEndAsync().ConfigureAwait(false);
                await child.WaitForExitAsync().ConfigureAwait(false);
                exited = true;
                status = $"Run process exited with code {child.ExitCode}.";
                if (!string.IsNullOrWhiteSpace(standardError)) status += $" {standardError.Trim()}";
            }
            catch (Exception error)
            {
                status = $"Run process monitoring failed: {error.Message}";
                try
                {
                    await child.WaitForExitAsync().ConfigureAwait(false);
                    exited = true;
                }
                catch (Exception waitError) { status += $" Exit wait failed: {waitError.Message}"; }
            }
            finally
            {
                if (exited)
                {
                    try { DeleteRunPresentationSnapshot(snapshotPath); }
                    catch (Exception error) { status += $" Run snapshot cleanup failed: {error.Message}"; }
                }
                child.Dispose();
            }
            posts.TryPost(() => SetStatus(status));
        }

        private void Page(int delta)
        {
            if (_description is not { } description) return;
            CompiledNodeDefinition[] items = Selectable(description).ToArray();
            if (items.Length == 0) return;
            int pages = Math.Max(1, (items.Length + PageSize - 1) / PageSize);
            _page = Math.Clamp(_page + delta, 0, pages - 1);
            CompiledNodeDefinition item = items[Math.Min(_page * PageSize, items.Length - 1)];
            _selectedNodeIndex = Array.IndexOf(description.Nodes.ToArray(), item);
            RefreshEditor();
        }

        private void RefreshToolbox()
        {
            RetireDragSource();
            unchecked { _dragRevision++; }
            string query = _toolboxSearch.Text.Trim();
            bool filtering = query.Length != 0;
            if (filtering && !_toolboxFilterActive)
                foreach (TreeNode group in _toolbox.Nodes)
                    if (group.Key is string key && key.StartsWith("group:", StringComparison.Ordinal))
                        _toolboxExpansion[key[6..]] = group.IsExpanded;
            _toolboxFilterActive = filtering;
            string? selectedKey = _toolbox.SelectedNode?.Key;
            _rebuildingToolbox = true;
            try
            {
                _toolbox.ClearNodes();
                foreach (var definition in ToolboxGroups)
                {
                    var items = PaletteKinds.Where(item => definition.Kinds.Contains(item.Kind, StringComparer.Ordinal) &&
                        (!filtering || item.Caption.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            item.Kind.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
                    if (items.Length == 0) continue;
                    var group = new TreeNode(definition.Caption, $"group:{definition.Key}")
                    {
                        IsExpanded = filtering || !_toolboxExpansion.TryGetValue(definition.Key, out bool expanded) || expanded
                    };
                    foreach (var item in items)
                        group.AddNode(new TreeNode(item.Caption, $"tool:{item.Kind}"));
                    _toolbox.AddNode(group);
                }
                if (selectedKey is not null)
                    _toolbox.SelectedNode = FindToolboxNode(selectedKey);
            }
            finally { _rebuildingToolbox = false; }
            _toolbox.LocalStyle.Set(LayoutProperties.Display, !PreserveSource && !SourceOnly ? LayoutDisplay.Block : LayoutDisplay.None);
            _toolboxSearch.LocalStyle.Set(LayoutProperties.Display, !PreserveSource && !SourceOnly ? LayoutDisplay.Block : LayoutDisplay.None);
            _toolbox.IsEnabled = !PreserveSource && !SourceOnly && !_promptVisible;
            _toolboxSearch.IsEnabled = !PreserveSource && !SourceOnly && !_promptVisible;
            RefreshAddPresentation();
            RefreshSourceLabelDrag();
            RegisterDragSourceIfReady();
            KeepPromptControlsDisabled();
        }

        private TreeNode? FindToolboxNode(string key)
        {
            foreach (TreeNode group in _toolbox.Nodes)
            {
                if (group.Key == key) return group;
                TreeNode? child = group.Nodes.FirstOrDefault(node => node.Key == key);
                if (child is not null) return child;
            }
            return null;
        }

        private string? SelectedToolboxKind()
        {
            string? key = _toolbox.SelectedNode?.Key;
            if (key is not { } value || !value.StartsWith("tool:", StringComparison.Ordinal)) return null;
            string kind = value[5..];
            return PaletteKinds.Any(item => item.Kind == kind) ? kind : null;
        }

        private void RefreshAddPresentation()
        {
            var (target, hint, error) = EvaluateToolboxAdd();
            FindButton("Add").IsEnabled = target.HasValue;
            _addTargetHint.Text = hint;
            if (error) _addTargetHint.AddClass("designer-target-hint-error");
            else _addTargetHint.RemoveClass("designer-target-hint-error");
        }

        private (ToolboxAddTarget? Target, string Hint, bool Error) EvaluateToolboxAdd()
        {
            if (_promptVisible)
                return (null, "Resolve the save prompt before adding controls.", false);
            if (SourceOnly)
                return (null, "Visual Add is disabled in source-only mode.", false);
            if (HasUnappliedSource)
                return (null, "Apply or discard the HTML and stylesheet edits before choosing an Add target.", false);
            if (_description is not { } model || _selectedNodeIndex is not int selected ||
                (uint)selected >= (uint)model.Nodes.Count)
                return (null, "Apply a valid form and select an Outline element to choose an Add target.", false);
            if (PreserveSource)
            {
                bool isLabelAnchor = model.Nodes[selected].Kind == "label" && ParentOf(model, selected) is int parent &&
                    (uint)parent < (uint)model.Nodes.Count && model.Nodes[parent].Kind == "element" && model.Nodes[parent].Tag == "div";
                return (null, isLabelAnchor
                    ? "Label inserts after the selected Label inside its ordinary div."
                    : "Select a Label inside an ordinary div before using the Label palette item.", !isLabelAnchor);
            }
            if (!TryGetSupportedDropRoot(out _, out _))
                return (null, "Apply a supported form before adding controls.", true);
            if (SelectedToolboxKind() is not { } kind)
                return (null, "Choose a control in Toolbox; Add places it inside the selected container or after the selected sibling.", false);

            const string viewportRestriction = "A ScrollViewport already has its one content element; select a content container to add inside it.";
            int parentIndex = DesignerFormCompiler.ContentIndex(model, selected);
            int? after = null;
            if (model.Nodes[selected].Kind == "scrollviewport")
            {
                parentIndex = model.Nodes[selected].Content.OfType<CompiledContent.Node>().Single().Index;
                if (model.Nodes[parentIndex].Kind is not ("element" or "groupbox" or "expander" or "toolbar"))
                    return (null, viewportRestriction, true);
            }
            else if (!IsSupportedAuthoredContainer(model, selected))
            {
                parentIndex = ParentOf(model, selected);
                after = selected;
            }
            if ((uint)parentIndex >= (uint)model.Nodes.Count)
                return (null, "Select an Outline container that can accept the control.", true);
            if (IsPartialNode(model, parentIndex) || after is int partialAnchor && IsPartialNode(model, partialAnchor))
                return (null, "HTML partial placements and their children are read-only; choose a caller-owned container or sibling.", true);

            CompiledNodeDefinition parentNode = model.Nodes[parentIndex];
            if (parentNode.Kind is "tabview" or "splitcontainer")
                return (null, "Add controls inside a TabView page or SplitContainer pane body.", true);
            if (parentNode.Kind == "scrollviewport")
                return (null, viewportRestriction, true);
            if (!IsSupportedAuthoredContainer(model, parentIndex))
                return (null, "Select an Outline container that can accept the control.", true);
            if (GetAddKindError(parentNode, kind) is { } kindError)
                return (null, kindError, true);

            string parentName = parentNode.Tag ?? parentNode.Kind;
            string position = after is int anchor
                ? $"after <{model.Nodes[anchor].Tag ?? model.Nodes[anchor].Kind}>"
                : "at its end";
            string caption = PaletteKinds.First(item => item.Kind == kind).Caption;
            return (new ToolboxAddTarget(model, kind, parentIndex, after), $"Add {caption} inside <{parentName}> {position}.", false);
        }

        private void RefreshSourceLabelDrag()
        {
            _sourceLabelDragButton.IsEnabled = PreserveSource && !SourceOnly &&
                TryGetSupportedDropRoot(out _, out _);
        }

        private void SelectParent()
        {
            if (_description is not { } description || _selectedNodeIndex is not int selectedIndex ||
                (uint)selectedIndex >= (uint)description.Nodes.Count || selectedIndex == description.RootNodeIndex ||
                (uint)description.RootNodeIndex >= (uint)description.Nodes.Count)
            {
                SetStatus("The selected element has no available parent.");
                return;
            }

            int parentIndex = DesignerFormCompiler.PlacementIndex(description, ParentOf(description, selectedIndex));
            if ((uint)parentIndex >= (uint)description.Nodes.Count)
            {
                SetStatus("The selected element has no available parent.");
                return;
            }

            int selectableOrdinal = Array.IndexOf(Selectable(description).ToArray(), description.Nodes[parentIndex]);
            if (selectableOrdinal < 0)
            {
                SetStatus("The selected element's parent is not selectable.");
                return;
            }

            _selectedNodeIndex = parentIndex;
            _page = selectableOrdinal / PageSize;
            RefreshEditor();
        }

        private void OutlineSelectionChanged(object? sender, TreeViewSelectionChangedEventArgs args)
        {
            if (_promptVisible || _syncingOutline || _description is not { } description ||
                !ReferenceEquals(_outlinedDescription, description) || args.NewNode is not { } selectedNode ||
                !ReferenceEquals(selectedNode.TreeView, _outline) ||
                !_outlineIndicesByNode.TryGetValue(selectedNode, out int index)) return;
            _selectedNodeIndex = index;
            int ordinal = Array.IndexOf(Selectable(description).ToArray(), description.Nodes[index]);
            _page = ordinal < 0 ? 0 : ordinal / PageSize;
            RefreshEditor();
        }

        private void PreviewElementClicked(object? sender, UiPreviewElementClickedEventArgs args)
        {
            int? selected = null;
            if (args.Element is { } element && _document is { } document)
                for (UiElement? current = element; current is not null; current = current.Parent)
                    if (document.TryGetIndex(current, out int mappedIndex) &&
                        _description is not null && !DesignerFormCompiler.IsInterior(_description, mappedIndex))
                    {
                        selected = mappedIndex;
                        break;
                    }
            _selectedNodeIndex = selected;
            if (_description is { } description && selected is int index)
            {
                int ordinal = Array.IndexOf(Selectable(description).ToArray(), description.Nodes[index]);
                _page = ordinal < 0 ? 0 : ordinal / PageSize;
            }
            RefreshEditor();
        }

        private void RefreshOutline()
        {
            if (ReferenceEquals(_outlinedDescription, _description))
            {
                SyncOutlineSelection();
                return;
            }

            var expandedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (TreeNode root in _outline.Nodes) CaptureExpansion(root);
            _syncingOutline = true;
            try
            {
                _outline.ClearNodes();
                _outlineNodesByIndex.Clear();
                _outlineIndicesByNode.Clear();
                _outlinedDescription = _description;
                if (_description is { } description && (uint)description.RootNodeIndex < (uint)description.Nodes.Count)
                {
                    TreeNode root = CreateNode(description, description.RootNodeIndex, "root", siblingIndex: 0);
                    _outline.AddNode(root);
                    _outline.SelectedNode = _selectedNodeIndex is int index && _outlineNodesByIndex.TryGetValue(index, out TreeNode? selected)
                        ? selected : null;
                }
            }
            finally { _syncingOutline = false; }

            void CaptureExpansion(TreeNode node)
            {
                if (node.IsExpanded && node.Key is { } path) expandedPaths.Add(path);
                foreach (TreeNode child in node.Nodes) CaptureExpansion(child);
            }

            TreeNode CreateNode(CompiledUiDescription description, int index, string parentPath, int siblingIndex,
                Dictionary<string, int>? siblingIdOccurrences = null)
            {
                CompiledNodeDefinition definition = description.Nodes[index];
                string segment;
                if (definition.Id is { Length: > 0 } id)
                {
                    segment = "id:" + Uri.EscapeDataString(id);
                    if (siblingIdOccurrences is not null)
                    {
                        int occurrence = siblingIdOccurrences.GetValueOrDefault(id) + 1;
                        siblingIdOccurrences[id] = occurrence;
                        // EscapeDataString encodes '#' in authored IDs.
                        if (occurrence > 1) segment += "#" + occurrence.ToString(CultureInfo.InvariantCulture);
                    }
                }
                else segment = "index:" + siblingIndex.ToString(CultureInfo.InvariantCulture);

                string path = parentPath + "/" + segment;
                string caption = $"<{DesignerFormCompiler.SourceTag(description, index) ?? definition.Kind}>" + (definition.Id is { } nodeId ? $"  #{nodeId}" :
                    definition.Classes.Count > 0 ? $"  .{string.Join(".", definition.Classes)}" : "");
                var node = new TreeNode(caption, path) { IsExpanded = expandedPaths.Contains(path) };
                _outlineNodesByIndex[index] = node;
                _outlineIndicesByNode[node] = index;
                int childIndex = 0;
                Dictionary<string, int>? childIdOccurrences = null;
                int contentIndex = DesignerFormCompiler.ContentIndex(description, index);
                foreach (CompiledContent.Node child in description.Nodes[contentIndex].Content.OfType<CompiledContent.Node>())
                {
                    childIdOccurrences ??= new(StringComparer.Ordinal);
                    node.AddNode(CreateNode(description, child.Index, path, childIndex++, childIdOccurrences));
                }
                return node;
            }
        }

        private void SyncOutlineSelection()
        {
            if (_syncingOutline) return;
            _syncingOutline = true;
            try
            {
                _outline.SelectedNode = _selectedNodeIndex is int index && _outlineNodesByIndex.TryGetValue(index, out TreeNode? node)
                    ? node : null;
            }
            finally { _syncingOutline = false; }
        }

        private void RefreshInspectorFields(CompiledNodeDefinition node, int index)
        {
            _numericValueEdited = false;
            _authoredId.Text = node.Id ?? string.Empty;
            string classes = string.Join(" ", node.Classes.Where(value => !IsGeneratedClass(node.Kind, value)));
            if (!HasUnappliedSource && _description is { } description && HasCallerSource(description, index))
            {
                try { classes = DesignerSourceEdits.ReadAuthoredClassText(_source.Text, _description!, index); }
                catch (InvalidDataException) { }
                catch (ArgumentException) { }
            }
            _authoredClasses.Text = classes;
            _inlineWidth.Text = DesignerSourceEdits.InlineDimensionText(_description!, index, "width");
            _inlineHeight.Text = DesignerSourceEdits.InlineDimensionText(_description!, index, "height");
            bool isScrollPanel = node.Kind == "scrollpanel";
            SetIfChanged(_viewportHeightLabel.LocalStyle, LayoutProperties.Display, isScrollPanel ? LayoutDisplay.Block : LayoutDisplay.None);
            SetIfChanged(_viewportHeight.LocalStyle, LayoutProperties.Display, isScrollPanel ? LayoutDisplay.Block : LayoutDisplay.None);
            _viewportHeight.Text = isScrollPanel ? DesignerSourceEdits.ScrollPanelViewportHeightText(node) : string.Empty;
            _dimensionHelp.Text = isScrollPanel
                ? "Viewport height is a positive pixel number or Automatic; Automatic needs a definite parent height. Inline height sizes the outer CSS box."
                : "Blank clears the inline override and restores stylesheet/default sizing; auto stays explicit. Numbers use px.";
        }

        private void RefreshMeasuredSize()
        {
            if (_document is null || _description is null || _selectedNodeIndex is not int index ||
                (uint)index >= (uint)_description.Nodes.Count ||
                !_preview.TryGetElementPlacement(_document.ElementAt(index), out LogicalBounds measured, out _))
            {
                _measuredSize.Text = "Measured preview size: unavailable until placement is committed";
                return;
            }
            _measuredSize.Text = $"Measured preview size: {measured.Width.ToString("0.##", CultureInfo.InvariantCulture)} × {measured.Height.ToString("0.##", CultureInfo.InvariantCulture)} px";
        }

        private static string DisplayControlType(CompiledNodeDefinition node) => node.Kind switch
        {
            "label" => "Label",
            "button" => "Button",
            "splitbutton" => "SplitButton",
            "textbox" => "TextBox",
            "checkbox" => "CheckBox",
            "slider" => "Slider",
            "rangeslider" => "RangeSlider",
            "progress" => "ProgressBar",
            "rating" => "Rating",
            "textarea" => "TextEditor",
            "combobox" => "ComboBox",
            "select" => "DropDownList",
            "tabview" => "TabView",
            "scrollpanel" => "ScrollPanel",
            "scrollviewport" => "ScrollViewport",
            "scrollbar" => "ScrollBar",
            "radiobutton" => "RadioButton",
            "togglebutton" => "ToggleButton",
            "linklabel" => "LinkLabel",
            "listbox" => "ListBox",
            "listview" => "ListView",
            "treeview" => "TreeView",
            "groupbox" => "GroupBox",
            "expander" => "Expander",
            "splitcontainer" => "SplitContainer",
            "toolbar" => "ToolBar",
            "colourfield" => "ColourField",
            "colourpicker" => "ColourPicker",
            "datepicker" => "DatePicker",
            "timepicker" => "TimePicker",
            "filebrowser" => "FileBrowser",
            "domainupdown" => "DomainUpDown",
            "numericupdown" => "NumericUpDown",
            "barchart" => "BarChart",
            "propertygrid" => "PropertyGrid",
            "datagrid" => "DataGrid",
            "richtextview" => "RichTextView",
            "statusbar" => "StatusBar",
            "calendar" => "Calendar",
            "image" => "Image",
            _ => node.Tag ?? node.Kind
        };

        private static bool IsGeneratedClass(string kind, string value) => kind switch
        {
            "slider" => value == "gubb-slider",
            "rangeslider" => value is "gubb-slider" or "gubb-range-slider",
            "progress" => value == "gubb-progress",
            "rating" => value == "gubb-rating",
            "splitbutton" => value == "gubb-split-button",
            "scrollbar" => value == "gubb-scrollbar",
            _ => false
        };

        private void ApplyInspectorFields()
        {
            if (!TryCurrent(out CompiledUiDescription model) || _document is not { } document) return;
            string sourceBeforeEdit = _source.Text;
            int index = CurrentIndex(model);
            CompiledNodeDefinition node = model.Nodes[index];
            string existingId = node.Id ?? string.Empty;
            string replacementId = _authoredId.Text;
            string classes = _authoredClasses.Text;
            string width = _inlineWidth.Text;
            string height = _inlineHeight.Text;
            string? viewportHeight = node.Kind == "scrollpanel" ? _viewportHeight.Text : null;
            if (existingId.Length > 0 && !string.Equals(existingId, replacementId, StringComparison.Ordinal))
            {
                var confirmation = new IdReplacementConfirmation(document, index, existingId, replacementId, classes, width, height, viewportHeight ?? string.Empty);
                if (_idReplacementConfirmation != confirmation)
                {
                    _idReplacementConfirmation = confirmation;
                    SetStatus("Changing an existing ID affects only this document element. CSS selectors and external references keep the old ID. Apply the same values again to confirm.");
                    return;
                }
            }
            _idReplacementConfirmation = null;

            try
            {
                string source = DesignerSourceEdits.ApplyIdentitySizeFields(_source.Text, model, index,
                    replacementId, classes, width, height, identitySource => RelativeCssEditMode
                        ? CompileRelativeHtmlEdit(identitySource, _sourcePath ?? _path.Text.Trim()).Description
                        : CompileSource(identitySource, _sourcePath ?? _path.Text.Trim()).Description,
                    viewportHeight);
                if (string.Equals(source, _source.Text, StringComparison.Ordinal))
                {
                    SetStatus("Inspector fields are unchanged.");
                    return;
                }

                string path = _sourcePath ?? _path.Text.Trim();
                DesignerCompileResult inspectorCompile = RelativeCssEditMode
                    ? CompileRelativeHtmlEdit(source, path)
                    : CompileSource(source, path);
                if (!SameHtmlPartials(_appliedHtmlPartials, inspectorCompile.HtmlPartials))
                    throw new InvalidDataException("A consumed HTML partial changed on disk. Apply the source before editing Inspector fields.");
                CompiledUiDescription parsed = inspectorCompile.Description;
                if (!InspectorCandidateMatches(model, parsed, index, source, replacementId, classes, width, height, viewportHeight))
                    throw new InvalidDataException("The source edits did not produce the requested inspector fields without changing other authored elements.");
                var candidate = CreatePreviewDocument(parsed);
                ReplaceDocument(candidate, () =>
                {
                    _description = parsed;
                    PublishPartialProvenance(inspectorCompile);
                    _selectedNodeIndex = index;
                    EnsureSourceMatchesCandidate(source);
                    _lastAppliedText = source;
                }, () => ReplaceSourceBeforePreviewRetirement(sourceBeforeEdit, source));
                RefreshEditor();
                SetStatus(node.Kind == "scrollpanel"
                    ? "Authored identity, dimensions and ScrollPanel viewport height applied to the selected element."
                    : "Authored identity and inline dimensions applied to the selected element.");
            }
            catch (Exception error) { SetStatus(error.Message); }
        }

        private void RefreshEditor()
        {
            if (_idReplacementConfirmation is { } confirmation && confirmation.Index != _selectedNodeIndex)
                _idReplacementConfirmation = null;
            ClearValidatedInsertionHint();
            RefreshSourceLabelDrag();
            RefreshRows();
            RefreshAddPresentation();
            int? selectedIndex = _selectedNodeIndex;
            var node = _description is not null && selectedIndex is int nodeIndex && (uint)nodeIndex < (uint)_description.Nodes.Count
                ? _description.Nodes[nodeIndex] : null;
            if (node is null)
            {
                _showEditPartialSource = false;
                _editPartialSourceButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
                SetIfChanged(_viewportHeightLabel.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
                SetIfChanged(_viewportHeight.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
                _dimensionHelp.Text = "Blank clears the inline override and restores stylesheet/default sizing; auto stays explicit. Numbers use px.";
                _selection.Text = _description is null ? "No valid preview for this source" : "No element selected";
                _authoredId.Text = _authoredClasses.Text = _inlineWidth.Text = _inlineHeight.Text = _viewportHeight.Text = string.Empty;
                _authoredId.IsEnabled = _authoredClasses.IsEnabled = _inlineWidth.IsEnabled = _inlineHeight.IsEnabled = _viewportHeight.IsEnabled = false;
                _applyInspectorFields.IsEnabled = false;
                _controlType.Text = "—";
                _measuredSize.Text = "Measured preview size: unavailable";
                _propertyAvailability.Text = SourceOnly ? "Read-only: this preview is source-only." : "Select an element to inspect its properties.";
                _previewHeading.Text = IsKnownPartialSource ? "Shared partial · preview in the containing form" :
                    RequiresBuiltApp(_description) ? "Preview · run the built app for templates and library controls" :
                    _hasModelBindings ? "Preview and Run · literal defaults; bindings initialise in built apps" : SourceOnly ? "Preview · source-only" : LinkedPreserveSource ? "Preview · linked preserve-source" : PreserveSource ? "Preview · preserve-source" : "Preview · drop unavailable";
                _text.Text = ""; _text.IsEnabled = !SourceOnly && !PreserveSource;
                _valueHeading.Text = "Value";
                _valueHeading.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
                _checkedValue.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
                _numericValueHost.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
                _useProgressPercentage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _rangeUpperHeading.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _rangeDomain.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _rangeUpperValueHost.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
                _checkedValue.IsChecked = false;
                SetNumericInspectorValue(0);
                _checkedValue.IsEnabled = _numericValue.IsEnabled = false;
                _colour.IsEnabled = _colour.Editor.IsEnabled = _colour.Swatch.IsEnabled = false;
                _inlineStyle.IsEnabled = false;
                _applyPropertiesButton.IsEnabled = false;
                _colour.Editor.Text = ""; _inlineStyle.Text = ""; _preview.HighlightedElement = null;
                if (PreserveSource)
                {
                    _applyPropertiesButton.IsEnabled = false;
                    FindButton("Up").IsEnabled = false;
                    FindButton("Down").IsEnabled = false;
                    RefreshSourceLabelDrag();
                }
                KeepPromptControlsDisabled();
                return;
            }
            int selectedNodeIndex = selectedIndex!.Value;
            int ordinal = _description is null ? 0 : Array.IndexOf(Selectable(_description).ToArray(), node) + 1;
            bool partialNode = IsPartialNode(_description!, selectedNodeIndex);
            bool partialRange = HasPartialInSubtree(_description!, selectedNodeIndex);
            _showEditPartialSource = partialNode;
            _editPartialSourceButton.LocalStyle.Set(LayoutProperties.Display, partialNode ? LayoutDisplay.Block : LayoutDisplay.None);
            _editPartialSourceButton.IsEnabled = partialNode && _projectRoot is not null && !_promptVisible;
            string sourceStatus = partialNode
                ? $"  · {_appliedHtmlPartialNodes[selectedNodeIndex].SourcePath} (read-only)" : "";
            _selection.Text = $"Selected element #{ordinal}{sourceStatus}";
            RefreshInspectorFields(node, selectedNodeIndex);
            bool inspectorFieldsEnabled = !SourceOnly && !partialNode && !HasUnappliedSource && _document is not null;
            _authoredId.IsEnabled = _authoredClasses.IsEnabled = _inlineWidth.IsEnabled = _inlineHeight.IsEnabled = inspectorFieldsEnabled;
            _viewportHeight.IsEnabled = inspectorFieldsEnabled && node.Kind == "scrollpanel";
            _applyInspectorFields.IsEnabled = inspectorFieldsEnabled;
            _controlType.Text = DisplayControlType(node);
            _propertyAvailability.Text = SourceOnly ? "Read-only: source-only preview; edit the source to change authored values." :
                partialNode ? "Read-only: this element belongs to a resolved HTML partial." :
                HasUnappliedSource ? "Read-only: apply or discard pending source edits before editing properties." :
                "";
            RefreshMeasuredSize();
            if (!partialNode)
            {
                _colour.IsEnabled = !SourceOnly && !HasUnappliedSource;
                _colour.Editor.IsEnabled = !SourceOnly && !HasUnappliedSource;
                _colour.Swatch.IsEnabled = !SourceOnly && !HasUnappliedSource;
                _inlineStyle.IsEnabled = !SourceOnly && !PreserveSource && !HasUnappliedSource;
                _applyPropertiesButton.IsEnabled = !SourceOnly && !HasUnappliedSource;
                _applyInlineStyleButton.IsEnabled = !SourceOnly && !PreserveSource && !HasUnappliedSource && _cssInputs.Count == 0;
                FindButton("Remove").IsEnabled = !SourceOnly && !PreserveSource && !partialRange;
                FindButton("Up").IsEnabled = !SourceOnly && !PreserveSource && CanMoveWithoutPartial(_description!, selectedNodeIndex, -1);
                FindButton("Down").IsEnabled = !SourceOnly && !PreserveSource && CanMoveWithoutPartial(_description!, selectedNodeIndex, 1);
            }
            _previewHeading.Text = RequiresBuiltApp(_description) ? "Preview · run the built app for templates and library controls" :
                    _hasModelBindings ? "Preview and Run · literal defaults; bindings initialise in built apps" :
                SourceOnly ? "Preview · source-only" : LinkedPreserveSource ? "Preview · linked preserve-source" : PreserveSource ? "Preview · preserve-source" : TryGetSupportedDropRoot(out _, out _)
                    ? "Preview · drop at pointer"
                    : "Preview · drop unavailable";
            string pageCaption = "";
            bool isTabViewPage = _description is { } description && selectedIndex is int pageIndex &&
                TryGetSelectedTabViewPage(description, pageIndex, out _, out _, out pageCaption);
            string valueText = node.Kind switch
            {
                "textbox" => (string?)node.Properties.FirstOrDefault(value => value.Key == "text")?.Value.Value ?? "",
                "linklabel" => (string?)node.Properties.FirstOrDefault(value => value?.Key == "text")?.Value.Value ?? "",
                "textarea" or "checkbox" or "combobox" or "radiobutton" => "",
                "label" or "button" or "splitbutton" => string.Concat(node.Content.OfType<CompiledContent.Text>().Select(value => value.Value)),
                _ => ""
            };
            _text.Text = PreserveSource && (node.Kind is "label" or "button" or "splitbutton")
                ? (IsTextBoxSingleLine(valueText) ? valueText : "")
                : isTabViewPage ? (IsTextBoxSingleLine(pageCaption) ? pageCaption : "")
                : IsInspectorTextRepresentable(node, valueText) ? valueText : "";
            _text.IsEnabled = !SourceOnly && !partialNode && !HasUnappliedSource && (PreserveSource
                ? (node.Kind is "label" or "button" or "splitbutton") && IsTextBoxSingleLine(valueText)
                : isTabViewPage ? IsTextBoxSingleLine(pageCaption)
                : node.Kind is "label" or "button" or "splitbutton" or "textbox");
            bool hasCheckedValue = node.Kind == "checkbox";
            bool hasNumericValue = node.Kind is "slider" or "progress" or "rating";
            bool hasRangeValues = node.Kind == "rangeslider";
            bool indeterminateProgress = node.Kind == "progress" &&
                node.Properties.Any(property => property.Key == "indeterminate" && property.Value.Kind == CompiledValueKind.Boolean &&
                    property.Value.Value is true);
            _valueHeading.Text = hasCheckedValue ? "Checked" : hasRangeValues ? "Lower value" : "Value";
            _valueHeading.LocalStyle.Set(LayoutProperties.Display, hasCheckedValue || hasNumericValue || hasRangeValues ? LayoutDisplay.Block : LayoutDisplay.None);
            _checkedValue.LocalStyle.Set(LayoutProperties.Display, hasCheckedValue ? LayoutDisplay.Block : LayoutDisplay.None);
            _numericValueHost.LocalStyle.Set(LayoutProperties.Display, hasNumericValue || hasRangeValues ? LayoutDisplay.Block : LayoutDisplay.None);
            _useProgressPercentage.LocalStyle.Set(LayoutProperties.Display,
                indeterminateProgress ? LayoutDisplay.Block : LayoutDisplay.None);
            _rangeUpperHeading.LocalStyle.Set(LayoutProperties.Display, hasRangeValues ? LayoutDisplay.Block : LayoutDisplay.None);
            _rangeDomain.LocalStyle.Set(LayoutProperties.Display, hasRangeValues ? LayoutDisplay.Block : LayoutDisplay.None);
            if (hasRangeValues)
            {
                int minimum = (int)(double)(node.Properties.FirstOrDefault(value => value.Key == "minimum")?.Value.Value ?? 0d);
                int maximum = (int)(double)(node.Properties.FirstOrDefault(value => value.Key == "maximum")?.Value.Value ?? 100d);
                _rangeDomain.Text = $"Domain: {minimum}–{maximum}";
            }
            _rangeUpperValueHost.LocalStyle.Set(LayoutProperties.Display, hasRangeValues ? LayoutDisplay.Block : LayoutDisplay.None);
            if (hasNumericValue || hasRangeValues) _numericValue.LocalStyle.Clear(LayoutProperties.Display);
            bool valueEditable = !SourceOnly && !PreserveSource && !partialNode && !HasUnappliedSource;
            _checkedValue.IsEnabled = valueEditable && hasCheckedValue;
            _numericValue.IsEnabled = valueEditable && (hasNumericValue || hasRangeValues);
            _useProgressPercentage.IsEnabled = valueEditable && indeterminateProgress;
            _rangeUpperValue.IsEnabled = valueEditable && hasRangeValues;
            var numericValue = node.Properties.FirstOrDefault(value => value.Key == (hasRangeValues ? "lower-value" : "value"));
            if (hasCheckedValue)
            {
                DesignerSourceEdits.CheckBoxMode checkMode = DesignerSourceEdits.ReadCheckBoxMode(node);
                _checkedValue.CheckState = CheckBoxCheckState.Unchecked;
                _checkedValue.ThreeState = false;
                _checkedValue.ThreeState = checkMode.ThreeState;
                _checkedValue.CheckState = checkMode.Indeterminate ? CheckBoxCheckState.Indeterminate :
                    (bool?)node.Properties.FirstOrDefault(value => value.Key == "is-checked")?.Value.Value == true
                        ? CheckBoxCheckState.Checked : CheckBoxCheckState.Unchecked;
            }
            else
            {
                _checkedValue.CheckState = CheckBoxCheckState.Unchecked;
                _checkedValue.ThreeState = false;
            }
            SetNumericInspectorValue(hasNumericValue
                ? (int)(double)(numericValue?.Value.Value ?? (node.Kind == "slider" ? 50d : 0d))
                : hasRangeValues ? (int)(double)(numericValue?.Value.Value ?? 0d)
                : 0);
            _rangeUpperValue.Value = hasRangeValues
                ? (int)(double)(node.Properties.FirstOrDefault(value => value.Key == "upper-value")?.Value.Value ?? 100d)
                : 0;
            var colour = node.InlineStyle.FirstOrDefault(value => value.Key == "color");
            _colour.Editor.Text = colour is null || colour.Keyword != StyleKeyword.Value ||
                colour.DeclarationKind != CompiledStyleDeclarationKind.Typed ? "" : FormatColour((RgbaColor)colour.Value.Value!);
            bool canFormatInlineStyle = TryFormatInlineStyle(node, out string inlineStyle);
            _inlineStyle.Text = canFormatInlineStyle ? inlineStyle : "";
            _inlineStyleNote.Text = canFormatInlineStyle
                ? "CSS display controls layout participation."
                : "This selection contains inline CSS that the visual editor cannot write back. Edit it in the HTML source.";
            _inlineStyle.IsEnabled &= canFormatInlineStyle;
            _applyInlineStyleButton.IsEnabled &= canFormatInlineStyle;
            _preview.HighlightedElement = selectedIndex is int currentIndex && _document is { } document
                ? document.ElementAt(currentIndex) : null;
            if (partialNode)
            {
                _colour.IsEnabled = false;
                _colour.Editor.IsEnabled = false;
                _colour.Swatch.IsEnabled = false;
                _inlineStyle.IsEnabled = false;
                _applyPropertiesButton.IsEnabled = false;
                FindButton("Remove").IsEnabled = false;
                FindButton("Up").IsEnabled = false;
                FindButton("Down").IsEnabled = false;
                SetStatus("This element comes from a resolved HTML partial and is read-only in the visual editor.");
            }
            if (PreserveSource)
            {
                _applyPropertiesButton.IsEnabled = _text.IsEnabled;
                FindButton("Up").IsEnabled = CanMovePreservedToolbarButton(_description!, selectedNodeIndex, -1);
                FindButton("Down").IsEnabled = CanMovePreservedToolbarButton(_description!, selectedNodeIndex, 1);
                RefreshSourceLabelDrag();
                SetStatus(_text.IsEnabled
                    ? "Preserve-source edits captions exactly; Up/Down reorder toolbar Buttons, and the Label palette item inserts after a Label in a div."
                    : "Preserve-source visual edits are limited to simple Label/Button captions, toolbar Button order, and Label insertion after a Label in a div.");
            }
            else if (isTabViewPage && !IsTextBoxSingleLine(pageCaption)) SetStatus("This TabView page caption cannot be represented in the Text field; edit it in source. Apply content and colour retains it while allowing colour changes.");
            else if (isTabViewPage) SetStatus("Edit this TabView page caption in Text; Apply content and colour also applies an optional inline colour to the page.");
            else if (node.Kind == "textarea") SetStatus("TextArea initial text is authored in source; no visual text editor is available for this control.");
            else if (node.Kind == "checkbox") SetStatus("Edit the initial Checked state above, then choose Apply content and colour. Text does not apply.");
            else if (node.Kind == "radiobutton") SetStatus("RadioButton group and initial selection are authored in source; the text and value fields do not apply.");
            else if (node.Kind == "combobox") SetStatus("ComboBox choices and initial text are authored in source; the text field does not apply.");
            else if (node.Kind == "colourfield") SetStatus("ColourField raw text is authored in source; the text field does not apply.");
            else if (node.Kind == "timepicker") SetStatus("TimePicker initial time is authored in source; the text and value fields do not apply.");
            else if (node.Kind == "colourpicker") SetStatus("ColourPicker initial colour is authored in source; the text and value fields do not apply.");
            else if (node.Kind == "datepicker") SetStatus("DatePicker initial date is authored in source; the text and value fields do not apply.");
            else if (node.Kind == "filebrowser") SetStatus("Edit FileBrowser identity and layout here. Run opens the live browser.");
            else if (node.Kind == "calendar") SetStatus("Calendar display month and initial selection are authored in source; the text and value fields do not apply.");
            else if (node.Kind == "image") SetStatus("Image PNG data is authored in source; the text and value fields do not apply.");
            else if (node.Kind == "domainupdown") SetStatus("DomainUpDown items and initial selection are authored in source; the text and value fields do not apply.");
            else if (node.Kind == "barchart") SetStatus("BarChart maximum and bars are authored in source; the text and value fields do not apply.");
            else if (node.Kind == "togglebutton") SetStatus("ToggleButton caption and initial checked state are authored in source; the text and value fields do not apply.");
            else if (!canFormatInlineStyle)
                SetStatus("This selection contains inline CSS that the visual editor cannot write back. Its preview remains available; edit that CSS in the HTML source.");
            else if (node.Kind != "textbox" && NonAsciiText(node))
                SetStatus("Text contains non-ASCII characters; it remains unchanged unless you enter replacement text.");
            if (!SourceOnly && !partialNode && !HasUnappliedSource && !_text.IsEnabled && !hasCheckedValue && !hasNumericValue && _propertyAvailability.Text.Length == 0)
                _propertyAvailability.Text = $"Text is authored in source for {DisplayControlType(node)}; this field is read-only here.";
            KeepPromptControlsDisabled();
        }

        private void KeepPromptControlsDisabled()
        {
            if (!_promptVisible) return;
            foreach (UiElement control in _promptDisabledStates.Keys) control.IsEnabled = false;
            _toolbox.IsEnabled = false;
            _outline.IsEnabled = false;
            _formFiles.IsEnabled = false;
        }

        private void RefreshRows()
        {
            CompiledNodeDefinition[] items = _description is null ? [] : Selectable(_description).ToArray();
            int pages = Math.Max(1, (items.Length + PageSize - 1) / PageSize);
            _page = Math.Clamp(_page, 0, pages - 1);
            RefreshOutline();
        }

        private int CurrentIndex(CompiledUiDescription description) => _selectedNodeIndex is int index && (uint)index < (uint)description.Nodes.Count
            ? index : throw new InvalidOperationException("The selected element no longer exists.");

        private static bool CanFormatInlineStyle(CompiledNodeDefinition node) =>
            !node.InlineStyle.Any(value => value.Key == "-gubb-background-animation") &&
            TryFormatInlineStyle(node, out _);

        private static bool TryFormatInlineStyle(CompiledNodeDefinition node, out string formatted)
        {
            try { formatted = HtmlSourceWriter.FormatDeclarations(node.InlineStyle); return true; }
            catch (InvalidDataException) { formatted = ""; return false; }
        }

        private static bool IsInspectorTextRepresentable(string value) =>
            value.All(character => character is >= ' ' and <= '~');
        private static bool IsInspectorTextRepresentable(CompiledNodeDefinition node, string value) =>
            node.Kind == "textbox" ? IsTextBoxSingleLine(value) : IsInspectorTextRepresentable(value);
        private bool IsStylesheetUnapplied(RelativeCssFile file)
        {
            RelativeCssInput? applied = _relativeCssSession.AppliedInputs.FirstOrDefault(input => PathEquals(input.Path, file.Path));
            return applied is null ? file.IsDirty : !string.Equals(applied.Text, file.Editor.Text, StringComparison.Ordinal);
        }

        private bool HasUnappliedStylesheets => _relativeCssSession.Files.Any(file =>
            _relativeCssSession.AppliedInputs.Any(input => PathEquals(input.Path, file.Path)) && IsStylesheetUnapplied(file));

        private bool HasUnappliedSource => IsKnownPartialSource
            ? _lastSavedText is null || !string.Equals(_source.Text, _lastSavedText, StringComparison.Ordinal) ||
                _sourcePath is not null && !TryPathEquals(_sourcePath, _path.Text.Trim()) || HasUnappliedStylesheets
            : _lastAppliedText is null || !string.Equals(_source.Text, _lastAppliedText, StringComparison.Ordinal) ||
            _sourcePath is not null && !TryPathEquals(_sourcePath, _path.Text.Trim()) || HasUnappliedStylesheets;

        private bool HasUnappliedSourceBuffer => _lastAppliedText is null ||
            !string.Equals(_source.Text, _lastAppliedText, StringComparison.Ordinal) || HasUnappliedStylesheets;

        private bool HasUnsavedSource => _lastSavedText is null ||
            !string.Equals(_source.Text, _lastSavedText, StringComparison.Ordinal) || _relativeCssSession.Files.Any(file => file.IsDirty);

        private bool TryGetSupportedDropRoot(out CompiledUiDescription description, out UiRoot root)
        {
            description = _description!;
            root = _preview.ContentRoot;
            if (SourceOnly || _disposed || _promptVisible || HasUnappliedSource || _document is null || description is null ||
                _lastAppliedText is null || root.IsDisposed || !ReferenceEquals(_document.Root, root) ||
                !ReferenceEquals(_preview.Parent, _previewCanvas) ||
                !ReferenceEquals(_previewCanvas.Parent, _previewCanvasScroll.Content) ||
                !ReferenceEquals(_previewCanvasScroll.Parent, _previewCanvasHost) ||
                !ReferenceEquals(_previewCanvasHost.Parent, _workSplit.FirstPane) ||
                (uint)description.RootNodeIndex >= (uint)description.Nodes.Count) return false;
            CompiledNodeDefinition rootNode = description.Nodes[description.RootNodeIndex];
            return rootNode.Kind is "element" or "scrollpanel" or "scrollviewport";
        }

        private void RetireDragSource()
        {
            _validatedDropDestination = null;
            Exception? failure = null;
            try { _preview.SetInsertionHint(null); }
            catch (Exception error) { failure = error; }
            IDisposable[] registrations = _dragSourceRegistrations.ToArray();
            _dragSourceRegistrations.Clear();
            foreach (IDisposable registration in registrations)
            {
                try { registration.Dispose(); }
                catch (Exception error)
                { failure = failure is null ? error : new AggregateException(failure, error); }
            }
            Button[] representations = _toolboxDragRepresentations.ToArray();
            _toolboxDragRepresentations.Clear();
            foreach (Button representation in representations)
            {
                try { representation.Dispose(); }
                catch (Exception error)
                { failure = failure is null ? error : new AggregateException(failure, error); }
            }
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private void RegisterDragSourceIfReady()
        {
            if (_dragSourceRegistrations.Count != 0 || _dragDrop is null ||
                !TryGetSupportedDropRoot(out _, out UiRoot root)) return;
            if (!PreserveSource)
            {
                foreach (TreeNode group in _toolbox.Nodes)
                foreach (TreeNode node in group.Nodes)
                {
                    if (node.Key is not string key || !key.StartsWith("tool:", StringComparison.Ordinal) ||
                        !_toolbox.TryGetAccessibilityCaption(node, out Button caption)) continue;
                    string kind = key[5..];
                    long revision = _dragRevision;
                    TreeNode registeredNode = node;
                    var representation = new Button($"＋ {PaletteKinds.First(item => item.Kind == kind).Caption}");
                    _toolboxDragRepresentations.Add(representation);
                    _dragSourceRegistrations.Add(_dragDrop.RegisterSourceWithClick(caption,
                        () => TryGetSupportedDropRoot(out _, out UiRoot currentRoot) &&
                            revision == _dragRevision && ReferenceEquals(currentRoot, root)
                                ? new DesignerDragPayload(kind)
                                : null,
                        () =>
                        {
                            if (revision == _dragRevision && ReferenceEquals(FindToolboxNode(key), registeredNode))
                            {
                                _toolbox.SelectedNode = registeredNode;
                                _window?.TryFocus(caption);
                            }
                        },
                        completed: _ =>
                        {
                            if (revision == _dragRevision && ReferenceEquals(_preview.ContentRoot, root))
                                ClearValidatedInsertionHint();
                        },
                        representation: new ControlPlacement(representation, new LogicalBounds(12, 12, 150, 30))));
                }
                return;
            }
            long labelDragRevision = _dragRevision;
            UiRoot sourceRoot = root;
            _dragSourceRegistrations.Add(_dragDrop.RegisterSource(_sourceLabelDragButton,
                () => TryGetSupportedDropRoot(out _, out UiRoot currentRoot) &&
                    labelDragRevision == _dragRevision && ReferenceEquals(currentRoot, sourceRoot)
                    ? new DesignerDragPayload("label")
                    : null,
                completed: _ =>
                {
                    if (labelDragRevision == _dragRevision && ReferenceEquals(_preview.ContentRoot, sourceRoot))
                        ClearValidatedInsertionHint();
                },
                representation: new ControlPlacement(_sourceLabelDragRepresentation, new LogicalBounds(12, 12, 120, 30))));
        }

        private void PreviewDropFeedback(DragFeedback feedback)
        {
            if (feedback.Kind == DragFeedbackKind.Leave)
            {
                ClearValidatedInsertionHint();
                return;
            }
            if (!feedback.Accepted || !TrySetValidatedInsertionHint())
            {
                ClearValidatedInsertionHint();
                SetDropStatus("Drop unavailable here. Use a visible block or single-line flex area with a clear insertion order.");
                return;
            }
            if (_validatedDropDestination is { } destination && TryGetSupportedDropRoot(out CompiledUiDescription model, out _))
                SetDropStatus(PreserveSource
                    ? "Drop Label on the trailing half of a Label in an ordinary div to insert it after that Label."
                    : DescribeDropSlot(model, destination));
        }

        private bool TrySetValidatedInsertionHint()
        {
            if (_validatedDropDestination is not { } destination || destination.Revision != _dragRevision ||
                !TryGetSupportedDropRoot(out _, out UiRoot root) || !ReferenceEquals(destination.ContentRoot, root) ||
                !IsDropDestinationCurrent(destination)) return false;
            int childIndex = destination.ReferenceChildIndex ?? destination.InsertionIndex;
            UiElement? reference = destination.HintReference;
            PreviewInsertionPosition position = destination.Position;
            if (destination.Position == PreviewInsertionPosition.Append && destination.HintParent.Children.Count != 0)
            {
                for (int index = destination.HintParent.Children.Count - 1; index >= 0; index--)
                {
                    if (destination.HintParent.Children[index] is not UiElement element) continue;
                    childIndex = index;
                    reference = element;
                    position = PreviewInsertionPosition.After;
                    break;
                }
            }
            _preview.SetDesignerInsertionHint(destination.HintParent, childIndex, reference, position,
                destination.Axis, destination.Reverse);
            return true;
        }

        private void SetDropStatus(string message)
        {
            if (!string.Equals(_statusMessage, message, StringComparison.Ordinal)) SetStatus(message);
        }

        private static string DescribeDropSlot(CompiledUiDescription model, DropDestination destination)
        {
            if (destination.Position == PreviewInsertionPosition.Append) return "Inside panel";
            CompiledNodeDefinition reference = model.Nodes[destination.ReferenceNodeIndex!.Value];
            int paletteIndex = Array.FindIndex(PaletteKinds, item => item.Kind == reference.Kind);
            string name = paletteIndex >= 0 ? PaletteKinds[paletteIndex].Caption : reference.Tag ?? reference.Kind;
            return $"{(destination.Position == PreviewInsertionPosition.Before ? "Before" : "After")} {name}";
        }

        private void ClearValidatedInsertionHint()
        {
            _validatedDropDestination = null;
            _preview.ClearDesignerInsertionHint();
        }

        private bool CanAcceptPreviewDrop(DragContext context)
        {
            _validatedDropDestination = null;
            if (!TryGetSupportedDropRoot(out CompiledUiDescription model, out UiRoot root) || context.Payload is not DesignerDragPayload payload) return false;
            if (PreserveSource)
            {
                if (payload.Kind != "label") return false;
            }
            else if (!PaletteKinds.Any(item => item.Kind == payload.Kind)) return false;
            if (!ReferenceEquals(context.Target, _preview) || !ReferenceEquals(_preview.Parent, _previewCanvas) ||
                !ReferenceEquals(_previewCanvas.Parent, _previewCanvasScroll.Content) ||
                !ReferenceEquals(_previewCanvasHost.Parent, _workSplit.FirstPane) ||
                !TryResolvePointerDestination(model, root, _dragRevision, context.TargetX, context.TargetY,
                    out DropDestination destination)) return false;
            if (DesignerSourceEdits.IsAuthoredMenuNode(model, destination.ParentIndex)) return false;
            if (model.Nodes[destination.ParentIndex].Kind == "toolbar" && payload.Kind != "button") return false;
            _validatedDropDestination = destination;
            return true;
        }

        private bool TryAppendDraggedControl(DragContext context)
        {
            if (!CanAcceptPreviewDrop(context) || context.Payload is not DesignerDragPayload payload ||
                !TryGetSupportedDropRoot(out CompiledUiDescription model, out UiRoot root) ||
                _validatedDropDestination is not { } destination || destination.Revision != _dragRevision ||
                !ReferenceEquals(destination.ContentRoot, root))
            {
                ClearValidatedInsertionHint();
                return false;
            }
            ClearValidatedInsertionHint();
            if (PreserveSource)
            {
                try
                {
                    if (payload.Kind != "label" || model.Nodes[destination.ParentIndex].Kind != "element" ||
                        model.Nodes[destination.ParentIndex].Tag != "div" ||
                        destination.Position != PreviewInsertionPosition.After || destination.ReferenceNodeIndex is not int anchorIndex ||
                        model.Nodes[anchorIndex].Kind != "label" || ParentOf(model, anchorIndex) != destination.ParentIndex)
                        throw new InvalidOperationException("Preserve-source Label insertion requires a Label anchor inside an ordinary div.");
                    return InsertPreservedLabel(model, destination.ParentIndex, anchorIndex);
                }
                catch (Exception error) { SetStatus(error.Message); return false; }
            }
            if (!IsDropDestinationCurrent(destination))
            {
                SetStatus("The insertion slot changed before the drop. No control was added.");
                return false;
            }
            try
            {
                CompiledUiDescription edited = CreateAddedNodeAt(model, payload.Kind, destination.ParentIndex,
                    destination.ReferenceNodeIndex, destination.Position,
                    out int selectedIndex, out Dictionary<int, int> sourceIndexMap);
                if (RequiresSourcePreservingEdits)
                {
                    string source = DesignerSourceEdits.InsertSubtree(_source.Text, model, destination.ParentIndex,
                        destination.Position == PreviewInsertionPosition.After ? destination.ReferenceNodeIndex : null, edited, selectedIndex,
                        originalBeforeIndex: destination.Position == PreviewInsertionPosition.Before ? destination.ReferenceNodeIndex : null,
                        project: _project);
                    return CommitSourcePreservingEdit(source, CanonicalizeAddedSubtree(edited, selectedIndex), selectedIndex,
                        $"Added {PaletteKinds.First(item => item.Kind == payload.Kind).Caption} by drag and drop.");
                }
                return AcceptEdit(edited, selectedIndex, $"Added {PaletteKinds.First(item => item.Kind == payload.Kind).Caption} by drag and drop.", sourceIndexMap);
            }
            catch (Exception error) { SetStatus(error.Message); return false; }
        }

        private bool InsertPreservedLabel(CompiledUiDescription model, int parentIndex, int anchorIndex)
        {
            string sourceBeforeEdit = _source.Text;
            string labelId = NextId(model);
            string source = DesignerSourceEdits.InsertLabelAfter(_source.Text, model, anchorIndex, labelId, "New label");
            string path = _sourcePath ?? _path.Text.Trim();
            DesignerCompileResult compileResult = CompileSource(source, path);
            CompiledUiDescription parsed = compileResult.Description;
            ValidateWithTemporaryPreview(parsed);
            int[] inserted = parsed.Nodes.Select((node, index) => (node, index))
                .Where(item => item.node.Kind == "label" && item.node.Id == labelId)
                .Select(item => item.index).ToArray();
            int mappedAnchor = MapSelectedNode(model, anchorIndex, parsed, compileResult.PartialNodes)
                ?? throw new InvalidDataException("The source-preserving Label insertion could not remap its anchor.");
            int mappedParent = ParentOf(parsed, mappedAnchor);
            if (inserted.Length != 1 || (uint)mappedParent >= (uint)parsed.Nodes.Count ||
                parsed.Nodes[mappedParent].Kind != "element" || parsed.Nodes[mappedParent].Tag != "div" ||
                ParentOf(model, anchorIndex) != parentIndex || ParentOf(parsed, inserted[0]) != mappedParent)
                throw new InvalidDataException("The source-preserving Label insertion did not produce one direct Label child in the target div.");
            CompiledContent.Node[] children = parsed.Nodes[mappedParent].Content.OfType<CompiledContent.Node>().ToArray();
            int anchorPosition = Array.FindIndex(children, child => child.Index == mappedAnchor);
            if (anchorPosition < 0 || anchorPosition + 1 >= children.Length || children[anchorPosition + 1].Index != inserted[0])
                throw new InvalidDataException("The new Label was not placed immediately after its selected Label anchor.");

            var candidate = CreatePreviewDocument(parsed);
            bool committed = false;
            try
            {
                ReplaceDocument(candidate, () =>
                {
                    committed = true;
                    if (LinkedPreserveSource) _sourceOnlyRefreshDiagnostic = null;
                    _description = parsed;
                    PublishPartialProvenance(compileResult);
                    EnsureSourceMatchesCandidate(source);
                    _lastAppliedText = source;
                    _selectedNodeIndex = inserted[0];
                    int selectedRow = Array.IndexOf(Selectable(parsed).ToArray(), parsed.Nodes[inserted[0]]);
                    _page = selectedRow < 0 ? 0 : selectedRow / PageSize;
                }, () => ReplaceSourceBeforePreviewRetirement(sourceBeforeEdit, source));
                RefreshEditor();
                SetStatus("Label inserted after the selected Label while retaining the surrounding HTML.");
            }
            catch (Exception error)
            {
                RefreshEditor();
                SetStatus(committed
                    ? $"Preview replacement committed; follow-up work reported: {error.Message}"
                    : FormatSourceError(error, parsed));
                return committed;
            }
            return committed;
        }

        private bool TryResolvePointerDestination(CompiledUiDescription model, UiRoot root, long payloadRevision,
            double x, double y, out DropDestination destination)
        {
            destination = null!;
            ApplicationDocument? document = _document;
            if (document is null || !ReferenceEquals(document.Root, root) || payloadRevision != _dragRevision ||
                !double.IsFinite(x) || !double.IsFinite(y)) return false;
            IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)>? placements =
                _preview.GetDesignerInsertionPlacements(root);
            if (placements is null || payloadRevision != _dragRevision || !ReferenceEquals(_document, document) ||
                !ReferenceEquals(document.Root, root) || !TryGetSupportedDropRoot(out CompiledUiDescription currentModel,
                    out UiRoot currentRoot) || !ReferenceEquals(currentModel, model) || !ReferenceEquals(currentRoot, root)) return false;
            var hits = new List<DropHit>();
            var candidates = new List<DropDestination>();
            for (int index = 0; index < model.Nodes.Count; index++)
            {
                CompiledNodeDefinition node = model.Nodes[index];
                UiElement element = document.ElementAt(index);
                if (!placements.TryGetValue(element, out var placement) || !placement.Bounds.Contains(x, y) ||
                    !placement.Clip.Contains(x, y)) continue;
                LogicalBounds bounds = placement.Bounds;
                if (node.Kind == "tabview" || node.Kind == "splitcontainer")
                {
                    hits.Add(new(index, BlocksFallback: true, RequiresDescendant: true));
                    continue;
                }
                if (node.Kind is "groupbox" or "expander" or "scrollpanel" or "scrollviewport" or "toolbar")
                {
                    hits.Add(new(index, BlocksFallback: true, RequiresDescendant: false));
                    UiElement content = GetAuthoredContent(element, node.Kind);
                    UiElement hitArea = node.Kind == "scrollpanel" ? ((ScrollPanel)element).Viewport : content;
                    if (node.Kind == "scrollviewport" && node.Content.Count != 0) continue;
                    if (!placements.TryGetValue(hitArea, out var hitAreaPlacement) ||
                        !hitAreaPlacement.Bounds.Contains(x, y) || !hitAreaPlacement.Clip.Contains(x, y)) return false;
                    if (TryCreateAppendDestination(model, root, index, content, out DropDestination append))
                        candidates.Add(append);
                    continue;
                }
                if (node.Kind == "element")
                {
                    bool canAppend = TryCreateAppendDestination(model, root, index, element, out DropDestination append);
                    hits.Add(new(index, BlocksFallback: !canAppend || PreserveSource, RequiresDescendant: false));
                    if (canAppend) candidates.Add(append);
                    continue;
                }

                int parent = ParentOf(model, index);
                bool canInsert = IsSupportedAuthoredContainer(model, parent);
                if (!canInsert)
                {
                    hits.Add(new(index, BlocksFallback: true, RequiresDescendant: true));
                    continue;
                }
                UiElement? actualParent = element.Parent as UiElement;
                if (actualParent is null || !ReferenceEquals(actualParent, GetAuthoredContent(model, parent)) ||
                    !TryCreateSiblingDestination(model, root, parent, index, actualParent, bounds, x, y,
                        out DropDestination sibling))
                {
                    hits.Add(new(index, BlocksFallback: true, RequiresDescendant: true));
                    continue;
                }
                if (PreserveSource && sibling.Position != PreviewInsertionPosition.After)
                {
                    hits.Add(new(index, BlocksFallback: true, RequiresDescendant: true));
                    continue;
                }
                hits.Add(new(index, BlocksFallback: false, RequiresDescendant: true));
                candidates.Add(sibling);
            }

            if (PreserveSource)
                candidates.RemoveAll(candidate => candidate.Position != PreviewInsertionPosition.After ||
                    model.Nodes[candidate.ParentIndex].Kind != "element" || model.Nodes[candidate.ParentIndex].Tag != "div" ||
                    candidate.ReferenceNodeIndex is not int reference || model.Nodes[reference].Kind != "label" ||
                    ParentOf(model, reference) != candidate.ParentIndex);

            if (hits.Any(hit => IsPartialNode(model, hit.NodeIndex)) ||
                candidates.Any(candidate => IsPartialNode(model, candidate.ParentIndex) ||
                    candidate.ReferenceNodeIndex is int reference && IsPartialNode(model, reference)))
                return false;

            int[] hitIndexes = hits.Select(hit => hit.NodeIndex).Distinct().ToArray();
            for (int i = 0; i < hitIndexes.Length; i++)
                for (int j = i + 1; j < hitIndexes.Length; j++)
                    if (!IsAuthoredAncestor(model, hitIndexes[i], hitIndexes[j]) && !IsAuthoredAncestor(model, hitIndexes[j], hitIndexes[i]))
                        return false;
            if (candidates.Count == 0) return false;
            DropDestination chosen = candidates.OrderByDescending(candidate => AuthoredDepth(model,
                candidate.ReferenceNodeIndex ?? candidate.ParentIndex)).First();
            int effectiveIndex = chosen.ReferenceNodeIndex ?? chosen.ParentIndex;
            foreach (DropHit hit in hits)
            {
                if (!hit.BlocksFallback) continue;
                bool sameOrDescendant = hit.NodeIndex == effectiveIndex || IsAuthoredAncestor(model, hit.NodeIndex, effectiveIndex);
                if (!sameOrDescendant || hit.RequiresDescendant && hit.NodeIndex == effectiveIndex) return false;
            }
            if (!PreserveSource && chosen.Position == PreviewInsertionPosition.Append &&
                model.Nodes[chosen.ParentIndex].Kind == "element" &&
                !hits.Any(hit => hit.NodeIndex != chosen.ParentIndex && IsAuthoredAncestor(model, chosen.ParentIndex, hit.NodeIndex)) &&
                TryCreateClearSpaceDestination(document, model, chosen, x, y, placements,
                    out DropDestination clearSpace))
                chosen = clearSpace;
            destination = chosen;
            return true;
        }

        private bool TryCreateClearSpaceDestination(ApplicationDocument document, CompiledUiDescription model,
            DropDestination append, double x, double y,
            IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> placements,
            out DropDestination destination)
        {
            destination = null!;
            int parentIndex = append.ParentIndex;
            UiElement parent = document.ElementAt(parentIndex);
            PreviewInsertionAxis axis = append.Axis;
            bool reverse = append.Reverse;
            return TryFindClearSpaceReference(document, model, parentIndex, x, y,
                axis == PreviewInsertionAxis.Horizontal, reverse, placements,
                out int referenceIndex) && TryBefore(referenceIndex, out destination);

            bool TryBefore(int referenceIndex, out DropDestination before)
            {
                before = null!;
                if (IsPartialNode(model, referenceIndex) ||
                    !TryGetSupportedInsertionLayout(document, model, parentIndex, parent, referenceIndex,
                        out int referenceChildIndex, out _, out _)) return false;
                before = append with
                {
                    InsertionIndex = referenceChildIndex,
                    ReferenceNodeIndex = referenceIndex,
                    ReferenceChildIndex = referenceChildIndex,
                    Position = PreviewInsertionPosition.Before,
                    HintReference = document.ElementAt(referenceIndex)
                };
                return true;
            }

        }

        private bool TryCreateAppendDestination(CompiledUiDescription model, UiRoot root, int parentIndex,
            UiElement actualParent, out DropDestination destination)
        {
            destination = null!;
            if (!TryGetSupportedInsertionLayout(_document!, model, parentIndex, actualParent, null,
                    out int insertionIndex, out PreviewInsertionAxis axis, out bool reverse)) return false;
            destination = new DropDestination(parentIndex, insertionIndex, null, null, PreviewInsertionPosition.Append, axis, reverse,
                actualParent, null, _dragRevision, root);
            return true;
        }

        private bool TryCreateSiblingDestination(CompiledUiDescription model, UiRoot root, int parentIndex,
            int referenceIndex, UiElement actualParent, LogicalBounds bounds, double x, double y,
            out DropDestination destination)
        {
            destination = null!;
            if (!TryGetSupportedInsertionLayout(_document!, model, parentIndex, actualParent, referenceIndex,
                    out int referenceChildIndex, out PreviewInsertionAxis axis, out bool reverse)) return false;
            bool physicalLeadingHalf = axis == PreviewInsertionAxis.Horizontal
                ? x < bounds.X + bounds.Width / 2
                : y < bounds.Y + bounds.Height / 2;
            bool sourceBefore = reverse ? !physicalLeadingHalf : physicalLeadingHalf;
            PreviewInsertionPosition position = sourceBefore ? PreviewInsertionPosition.Before : PreviewInsertionPosition.After;
            destination = new DropDestination(parentIndex, referenceChildIndex + (sourceBefore ? 0 : 1), referenceIndex, referenceChildIndex,
                position, axis, reverse, actualParent, _document!.ElementAt(referenceIndex), _dragRevision, root);
            return true;
        }

        private static bool TryGetSupportedInsertionLayout(ApplicationDocument document, CompiledUiDescription model,
            int parentIndex, UiElement actualParent, int? referenceNodeIndex, out int rawContentIndex,
            out PreviewInsertionAxis axis, out bool reverse)
        {
            bool supported = TryGetCanvasInsertionLayout(document, model, parentIndex, actualParent,
                referenceNodeIndex, out rawContentIndex, out bool horizontal, out reverse);
            axis = horizontal ? PreviewInsertionAxis.Horizontal : PreviewInsertionAxis.Vertical;
            return supported;
        }

        private bool IsDropDestinationCurrent(DropDestination destination)
        {
            if (_document is null || _description is null || destination.HintParent.IsDisposed ||
                !ReferenceEquals(_document.Root, destination.ContentRoot) ||
                !IsSupportedAuthoredContainer(_description, destination.ParentIndex)) return false;
            UiElement currentParent = GetAuthoredContent(_description, destination.ParentIndex);
            if (!ReferenceEquals(currentParent, destination.HintParent) ||
                !TryGetSupportedInsertionLayout(_document, _description, destination.ParentIndex, currentParent,
                    destination.ReferenceNodeIndex, out int rawContentIndex, out PreviewInsertionAxis axis, out bool reverse) ||
                axis != destination.Axis || reverse != destination.Reverse ||
                (uint)destination.InsertionIndex > (uint)_description.Nodes[destination.ParentIndex].Content.Count) return false;
            if (destination.Position == PreviewInsertionPosition.Append)
                return destination.ReferenceNodeIndex is null && destination.ReferenceChildIndex is null && destination.HintReference is null &&
                    destination.InsertionIndex == rawContentIndex;
            if (destination.ReferenceNodeIndex is not int referenceIndex || destination.ReferenceChildIndex is not int referenceChildIndex ||
                destination.HintReference is null ||
                destination.HintReference.IsDisposed || (uint)referenceIndex >= (uint)_description.Nodes.Count ||
                !ReferenceEquals(_document.ElementAt(referenceIndex), destination.HintReference) ||
                ParentOf(_description, referenceIndex) != destination.ParentIndex) return false;
            if (!ReferenceEquals(destination.HintReference.Parent, currentParent)) return false;
            int expectedIndex = rawContentIndex + (destination.Position == PreviewInsertionPosition.After ? 1 : 0);
            return referenceChildIndex == rawContentIndex && destination.InsertionIndex == expectedIndex;
        }

        private static UiElement GetAuthoredContent(UiElement element, string kind) => kind switch
        {
            "scrollpanel" => ((ScrollPanel)element).Content,
            "scrollviewport" => element,
            "groupbox" => ((GroupBox)element).Content,
            "expander" => ((Expander)element).Content,
            _ => element
        };

        private UiElement GetAuthoredContent(CompiledUiDescription model, int index) =>
            GetAuthoredContent(_document!.ElementAt(index), model.Nodes[index].Kind);

        private static bool IsSupportedAuthoredContainer(CompiledUiDescription model, int index) =>
            (uint)index < (uint)model.Nodes.Count && model.Nodes[index].Kind is "element" or "groupbox" or "expander" or "scrollpanel" or "scrollviewport" or "toolbar";

        private static bool IsAuthoredAncestor(CompiledUiDescription model, int ancestor, int descendant)
        {
            for (int current = ParentOf(model, descendant); current >= 0; current = ParentOf(model, current))
                if (current == ancestor) return true;
            return false;
        }

        private static int AuthoredDepth(CompiledUiDescription model, int index)
        {
            int depth = 0;
            while ((index = ParentOf(model, index)) >= 0) depth++;
            return depth;
        }

        private void SourceChanged(object? sender, EventArgs e)
        {
            _idReplacementConfirmation = null;
            if (_syncingSource) return;
            SelectSourceFile(CurrentSourceFileValue(), updateLayout: false);
            RetireDragSource();
            unchecked { _dragRevision++; }
            RegisterDragSourceIfReady();
            if (PreserveSource)
            {
                _text.IsEnabled = false;
                _applyPropertiesButton.IsEnabled = false;
                FindButton("Up").IsEnabled = false;
                FindButton("Down").IsEnabled = false;
                RefreshSourceLabelDrag();
            }
            else RefreshSourceLabelDrag();
            RefreshAddPresentation();
            _statusMessage = IsKnownPartialSource
                ? "Shared partial changed. Save here, then Apply the containing form to preview it."
                : SourceOnly
                ? "Source changed. Apply compiles HTML and dirty linked CSS buffers, then rereads clean CSS from disk."
                : LinkedPreserveSource
                    ? "Source changed. Apply rereads linked CSS from disk and compiles the exact HTML buffer without normalising it."
                    : PreserveSource
                        ? "Source changed. Apply compiles the exact editor buffer without normalising it."
                        : "Source changed. Apply to update the preview.";
            _previewHeading.Text = IsKnownPartialSource ? "Shared partial · preview in the containing form" :
                RequiresBuiltApp(_description) ? "Preview · run the built app for templates and library controls" :
                    _hasModelBindings ? "Preview and Run · literal defaults; bindings initialise in built apps" :
                SourceOnly ? "Preview · source-only" : LinkedPreserveSource ? "Preview · linked preserve-source" : PreserveSource
                    ? "Preview · preserve-source; source unapplied"
                    : "Preview · source unapplied; drop unavailable";
            _statusPage = 0;
            RefreshStatusLines();
        }

        private void SourceOperationFailed(object? sender, TextEditorOperationFailedEventArgs e) => SetStatus(e.Message);
        private void SourceHistoryChanged(object? sender, EventArgs e)
        {
            SelectSourceFile(CurrentSourceFileValue(), updateLayout: false);
        }

        private void SetSourceText(string text, bool clearHistory)
        {
            RetireDragSource();
            unchecked { _dragRevision++; }
            _syncingSource = true;
            try { _source.Text = text; }
            finally { _syncingSource = false; }
            if (clearHistory) _sourceHistory.Clear();
            SourceHistoryChanged(this, EventArgs.Empty);
        }

        private bool TryCurrent(out CompiledUiDescription description)
        {
            if (SourceOnly)
            {
                SetStatus("Visual editing is disabled in source-only mode. Edit the HTML and Apply it instead.");
                description = null!; return false;
            }
            if (HasUnappliedSource)
            {
                SetStatus("Source edits are unapplied. Apply them or discard them before changing the visual form.");
                description = null!; return false;
            }
            if (_description is null || _selectedNodeIndex is null)
            { SetStatus("Open a valid form and select an element first."); description = null!; return false; }
            if (IsPartialNode(_description, _selectedNodeIndex.Value))
            { SetStatus("This element comes from a read-only HTML partial. Edit the resolved partial source separately."); description = null!; return false; }
            if (_appliedHtmlPartials.Count != 0 && !HasCallerSource(_description, _selectedNodeIndex.Value))
            { SetStatus("The selected element has no unambiguous caller source location for a visual edit."); description = null!; return false; }
            description = _description; return true;
        }

        private void ShowPrompt(string message)
        {
            ClearValidatedInsertionHint();
            _promptVisible = true; _promptMessage.Text = message;
            ApplyLayout(_lastViewport);
            if (!_promptControlsAttached)
            {
                _toolboxEnabledBeforePrompt = _toolbox.IsEnabled;
                _toolbox.IsEnabled = false;
                _outlineEnabledBeforePrompt = _outline.IsEnabled;
                _outline.IsEnabled = false;
                _formFilesEnabledBeforePrompt = _formFiles.IsEnabled;
                _formFiles.IsEnabled = false;
                _promptDisabledStates.Clear();
                foreach (UiElement control in _chromeControls)
                {
                    _promptDisabledStates.Add(control, control.IsEnabled);
                    control.IsEnabled = false;
                }
                _chrome.AddChild(_promptMessage); _chrome.AddChild(_promptSave); _chrome.AddChild(_promptDiscard); _chrome.AddChild(_promptCancel);
                _promptControlsAttached = true;
            }
            RefreshAddPresentation();
            RefreshStatusLines();
            RefreshWorkbenchRunAvailability();
            ApplyLayout(_lastViewport);
        }

        private void CancelPrompt()
        {
            ClearPendingPrompt();
            SetStatus("Operation cancelled.");
        }

        private void ResolvePrompt(bool save)
        {
            if (_pendingDecision == PendingDecision.Open)
            {
                string path = _pendingOpenPath!;
                DesignerSourceFile.Snapshot? baselineBeforeSave = _sourceFileBaseline;
                if (save && !SaveCurrentForTransition()) return;
                DesignerSourceFile.Snapshot? savedHtmlSnapshot = null;
                if (save && _projectRoot is not null && _sourcePath is not null &&
                    TryPathEquals(_sourcePath, path) && !ReferenceEquals(baselineBeforeSave, _sourceFileBaseline))
                    savedHtmlSnapshot = _sourceFileBaseline;
                CompleteOpen(path, savedHtmlSnapshot, discardChanges: !save);
                return;
            }
            if (_pendingDecision == PendingDecision.Close)
            {
                if (save && !SaveCurrentForTransition()) return;
                UiWindow? retry = _retryClose;
                _allowClose = true;
                ClearPendingPrompt();
                retry?.RequestClose();
            }
        }

        private void ClearPendingPrompt()
        {
            _pendingDecision = PendingDecision.None;
            _pendingOpenPath = null; _pendingOpenSnapshot = null; _retryClose = null;
            _promptVisible = false;
            if (_promptControlsAttached)
            {
                _chrome.RemoveChild(_promptMessage); _chrome.RemoveChild(_promptSave); _chrome.RemoveChild(_promptDiscard); _chrome.RemoveChild(_promptCancel);
                foreach ((UiElement control, bool wasEnabled) in _promptDisabledStates) control.IsEnabled = wasEnabled;
                _promptDisabledStates.Clear();
                _toolbox.IsEnabled = _toolboxEnabledBeforePrompt;
                _outline.IsEnabled = _outlineEnabledBeforePrompt;
                _formFiles.IsEnabled = _formFilesEnabledBeforePrompt;
                _promptControlsAttached = false;
            }
            RefreshAddPresentation();
            RefreshStatusLines();
            RefreshWorkbenchRunAvailability();
            ApplyLayout(_lastViewport);
        }

        private void HandleCloseRequest(object? sender, System.ComponentModel.CancelEventArgs args)
        {
            if (_allowClose) { _allowClose = false; CancelWorkbenchPublish(); return; }
            if (!HasUnsavedSource) { CancelWorkbenchPublish(); return; }
            args.Cancel = true;
            _pendingDecision = PendingDecision.Close;
            _retryClose = sender as UiWindow;
            ShowPrompt("Save source changes before closing the designer?");
        }

        private void CancelWorkbenchPublish()
        {
            unchecked { _workbenchRunGeneration++; }
            CancellationTokenSource? cancellation = _workbenchPublishCancellation;
            if (cancellation is null) return;
            _workbenchPublishCancellation = null;
            _workbenchPublishInProgress = false;
            cancellation.Cancel();
            cancellation.Dispose();
        }

        private void SetStatus(string text)
        {
            _statusMessage = text;
            _statusPage = 0;
            RefreshStatusLines();
        }

        private void RefreshStatusLines()
        {
            RefreshFormFileLabels();
            string state = HasUnsavedSource ? "Unsaved" : "Saved";
            state += HasUnappliedSource ? " | unapplied" : string.Empty;
            state += _sourceOnlyRefreshDiagnostic is not null
                ? " | preview retained; refresh failed" : HasUnappliedSource ? string.Empty : " | preview current";
            var linesToShow = new List<string> { $"{state} - {_statusMessage}" };
            if (_sourceOnlyRefreshDiagnostic is not null &&
                !string.Equals(_statusMessage, _sourceOnlyRefreshDiagnostic, StringComparison.Ordinal))
                linesToShow.Add(_sourceOnlyRefreshDiagnostic);
            foreach (var diagnostic in _preview.ContentRoot.StyleDiagnostics)
            {
                string element = diagnostic.Element.Tag is { Length: > 0 } tag ? $"<{tag}>" : "<element>";
                string location = diagnostic.File is null ? "" : diagnostic.Line is int line
                    ? $" at {diagnostic.File}({line},{diagnostic.Column})" : $" at {diagnostic.File}";
                linesToShow.Add($"CSS {element} {diagnostic.PropertyName}: {diagnostic.Reason}{location}");
            }
            if (_preview.ContentRoot.StyleDiagnosticsTruncated) linesToShow.Add("Additional CSS style diagnostics were truncated.");
            string complete = string.Join('\n', linesToShow);
            string[] lines = WrapStatus(complete, _statusLineCharacters);
            _statusPageCount = Math.Max(1, (lines.Length + _statusLines.Length - 1) / _statusLines.Length);
            _statusPage = Math.Clamp(_statusPage, 0, _statusPageCount - 1);
            int start = _statusPage * _statusLines.Length;
            for (int i = 0; i < _statusLines.Length; i++)
            {
                int at = start + i;
                _statusLines[i].Text = at < lines.Length ? lines[at] : string.Empty;
            }
            _statusPrevious.IsEnabled = _statusPage > 0;
            _statusNext.IsEnabled = _statusPage + 1 < _statusPageCount;
        }

        private void PageStatus(int delta)
        {
            _statusPage = Math.Clamp(_statusPage + delta, 0, _statusPageCount - 1);
            RefreshStatusLines();
        }

        private static string[] WrapStatus(string text, int limit)
        {
            var lines = new List<string>();
            foreach (string paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                string remaining = paragraph;
                while (remaining.Length > limit)
                {
                    int at = remaining.LastIndexOf(' ', limit, limit);
                    if (at <= 0) at = limit;
                    lines.Add(remaining[..at]);
                    remaining = remaining[at..].TrimStart();
                }
                lines.Add(remaining);
            }
            return lines.ToArray();
        }

        private int ReadNumericValue()
        {
            if (!_numericValue.TryCommit())
                throw new InvalidDataException("Slider, ProgressBar and Rating authored values must be signed Int32 integers.");
            return decimal.ToInt32(_numericValue.Value);
        }

        private void SetNumericInspectorValue(decimal value)
        {
            _syncingNumericValue = true;
            try { _numericValue.Value = value; }
            finally
            {
                _syncingNumericValue = false;
                _numericValueEdited = false;
            }
        }

        private (int Lower, int Upper) ReadRangeSliderValues()
        {
            if (!_numericValue.TryCommit() || !_rangeUpperValue.TryCommit())
                throw new InvalidDataException("RangeSlider ends must be signed Int32 integers.");
            int lower = decimal.ToInt32(_numericValue.Value), upper = decimal.ToInt32(_rangeUpperValue.Value);
            if (lower > upper) throw new InvalidDataException("The RangeSlider lower value cannot exceed its upper value.");
            return (lower, upper);
        }
    }

    private sealed class ApplicationDocument : IDisposable
    {
        private readonly PreparedUi _prepared;
        private readonly IReadOnlyList<UiElement>? _elements;
        private readonly Dictionary<UiElement, int>? _indicesByElement;
        internal UiRoot Root { get; }
        internal UiInstance Instance => _prepared.Instance;
        internal UiElement? InitialFocusTarget => _prepared.InitialFocusTarget;
        internal IReadOnlyList<AuthoredMenuBinding> AuthoredMenus => _prepared.AuthoredMenus;
        internal UiElement ElementAt(int index) => _elements is { } elements && (uint)index < (uint)elements.Count
            ? elements[index]
            : throw new ArgumentOutOfRangeException(nameof(index), "This prepared document has no Designer node index.");
        internal bool TryGetIndex(UiElement element, out int index)
        {
            if (_indicesByElement is null)
            {
                index = -1;
                return false;
            }
            return _indicesByElement.TryGetValue(element, out index);
        }
        private bool _disposed;
        private ApplicationDocument(PreparedUi prepared, UiRoot root)
        {
            _prepared = prepared;
            _elements = prepared.DesignerNodeIndex;
            if (_elements is not null)
            {
                _indicesByElement = new Dictionary<UiElement, int>(ReferenceEqualityComparer.Instance);
                for (int index = 0; index < _elements.Count; index++) _indicesByElement.Add(_elements[index], index);
            }
            Root = root;
        }
        internal static ApplicationDocument CreateForRun(CompiledUiDescription description,
            Dictionary<string, EventHandler> handlers) => CreatePrepared(description, root =>
            CompiledUiLoader.PrepareHostedForRoot(root, description,
                selectedFactory => UiForm.CreateHostedFileBrowser(selectedFactory ?? (static () => new UiFileBrowser())),
                CompiledUiRegistry.CreateDefault(), handlers));

        internal static ApplicationDocument CreateForDesigner(CompiledUiDescription description,
            IReadOnlyDictionary<string, EventHandler> handlers, Func<UiElement> fileBrowserFactory)
        {
            ArgumentNullException.ThrowIfNull(fileBrowserFactory);
            return CreatePrepared(description, root => CompiledUiLoader.PrepareHostedForDesignerForRoot(root, description,
                selectedFactory => UiForm.CreateHostedFileBrowser(selectedFactory ?? fileBrowserFactory),
                DesignerFormCompiler.Registry(description), handlers));
        }

        private static ApplicationDocument CreatePrepared(CompiledUiDescription description,
            Func<UiRoot, PreparedUi> prepare)
        {
            ArgumentNullException.ThrowIfNull(description);
            ArgumentNullException.ThrowIfNull(prepare);
            UiRoot root = new();
            PreparedUi? prepared = null;
            try
            {
                prepared = prepare(root);
                root.SetStyleSheets([prepared.StyleSheet]);
                root.AddChild(prepared.Instance);
                return new ApplicationDocument(prepared, root);
            }
            catch (Exception primaryError)
            {
                var failures = new List<Exception> { primaryError };
                if (prepared is not null)
                {
                    if (root.Children.Contains(prepared.Instance))
                    {
                        try { root.RemoveChild(prepared.Instance); }
                        catch (Exception error) { failures.Add(error); }
                    }
                    try { prepared.Dispose(); }
                    catch (Exception error) { failures.Add(error); }
                }
                try { root.Dispose(); }
                catch (Exception error) { failures.Add(error); }
                if (failures.Count != 1)
                    throw new AggregateException("The compiled document could not be prepared and cleaned up.", failures);
                ExceptionDispatchInfo.Capture(primaryError).Throw();
                throw;
            }
        }
        internal void DetachAndDispose() => Dispose();
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Exception? error = null;
            try { Root.RemoveChild(_prepared.Instance); } catch (Exception caught) { error = caught; }
            try { _prepared.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            try { Root.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            if (error is not null) throw error;
        }
    }

    internal static IReadOnlyDictionary<string, EventHandler> InertHandlers(CompiledUiDescription description) =>
        description.Nodes.SelectMany(node => node.Events).Select(binding => binding.HandlerKey).Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, static _ => (EventHandler)((_, _) => { }), StringComparer.Ordinal);

    private static UiElement CreateFileBrowserPreview()
    {
        var preview = new UiElement();
        preview.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        preview.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        preview.LocalStyle.Set(LayoutProperties.Gap, 8d);
        preview.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        preview.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        preview.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        preview.AddChild(new Label { Text = "FileBrowser preview" });
        return preview;
    }

    private static IEnumerable<CompiledNodeDefinition> Selectable(CompiledUiDescription description) =>
        description.Nodes.Where((node, index) => !DesignerFormCompiler.IsInterior(description, index) &&
            (index == description.RootNodeIndex || node.Kind is "component" or "label" or "button" or "splitbutton" or "checkbox" or "radiobutton" or "togglebutton" or "textbox" or "textarea" or "slider" or "rangeslider" or "rating" or "numericupdown" or "image" or "timepicker" or "colourpicker" or "datepicker" or "filebrowser" or "calendar" or "domainupdown" or "barchart" or "propertygrid" or "datagrid" or "richtextview" or "statusbar" or "linklabel" or "progress" or "select" or "tabview" or "treeview" or "listbox" or "listview" or "groupbox" or "expander" or "scrollpanel" or "scrollviewport" or "scrollbar" or "colourfield" or "splitcontainer" or "combobox" or "toolbar" || node.Kind == "element"));

    private static CompiledNodeDefinition? FirstSelectable(CompiledUiDescription description)
    {
        CompiledNodeDefinition root = description.Nodes[description.RootNodeIndex];
        return Selectable(description).FirstOrDefault(node => !ReferenceEquals(node, root)) ?? root;
    }
    private static int ParentOf(CompiledUiDescription description, int child) =>
        Array.FindIndex(description.Nodes.ToArray(), node => node.Content.OfType<CompiledContent.Node>().Any(item => item.Index == child));

    private static bool TryGetSelectedTabViewPage(CompiledUiDescription description, int pageIndex,
        out int parentIndex, out int pageOrdinal, out string caption)
    {
        parentIndex = ParentOf(description, pageIndex);
        pageOrdinal = -1;
        caption = "";
        if ((uint)parentIndex >= (uint)description.Nodes.Count || description.Nodes[parentIndex].Kind != "tabview") return false;

        var parent = description.Nodes[parentIndex];
        var children = parent.Content.OfType<CompiledContent.Node>().ToArray();
        if (children.Length != parent.Content.Count || children.Any(child => (uint)child.Index >= (uint)description.Nodes.Count) ||
            children.Select(child => child.Index).Distinct().Count() != children.Length)
            throw new InvalidDataException("TabView pages must align with its direct compiled children.");
        pageOrdinal = Array.FindIndex(children, child => child.Index == pageIndex);
        if (pageOrdinal < 0) return false;

        var titleProperties = parent.Properties.Where(value => value.Key == "page-titles").ToArray();
        if (titleProperties.Length != 1 || titleProperties[0].Value.Kind != CompiledValueKind.String || titleProperties[0].Value.Value is not string json)
            throw new InvalidDataException("TabView page captions require one JSON page-titles array.");
        try
        {
            using JsonDocument parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("TabView page-titles must be a JSON array.");
            var titles = parsed.RootElement.EnumerateArray().Select(value =>
            {
                if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                    throw new InvalidDataException("TabView page-titles must contain only non-blank strings.");
                return value.GetString()!;
            }).ToArray();
            if (titles.Length != children.Length)
                throw new InvalidDataException("TabView page captions must align with its direct compiled children.");
            caption = titles[pageOrdinal];
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("TabView page-titles is not valid JSON.", error);
        }
        return true;
    }

    private static CompiledUiDescription ReplaceNode(CompiledUiDescription description, int index, CompiledNodeDefinition replacement)
    {
        var nodes = description.Nodes.ToArray(); nodes[index] = replacement; return new CompiledUiDescription(nodes, description.Rules);
    }
    private static CompiledNodeDefinition Copy(CompiledNodeDefinition node, IReadOnlyList<CompiledPropertyValue>? properties = null,
        IReadOnlyList<CompiledStyleValue>? inlineStyle = null, IReadOnlyList<CompiledContent>? content = null) =>
        new(node.Kind, node.Id, node.Tag, node.Classes, properties ?? node.Properties, inlineStyle ?? node.InlineStyle,
            content ?? node.Content, node.Events, node.IsInstanceBoundary);

    private static IReadOnlyList<CompiledPropertyValue> ReplaceTextProperty(CompiledNodeDefinition node, string text)
    {
        var replacement = new CompiledPropertyValue("text", CompiledValue.From(text));
        var properties = new List<CompiledPropertyValue>(node.Properties.Count + 1);
        bool found = false;
        foreach (var property in node.Properties)
        {
            if (property.Key == "text")
            {
                properties.Add(replacement);
                found = true;
            }
            else properties.Add(property);
        }
        if (!found) properties.Add(replacement);
        return properties;
    }

    private static IReadOnlyList<CompiledPropertyValue> ReplaceTabViewPageTitle(CompiledNodeDefinition node, int pageOrdinal, string caption)
    {
        string json = (string)node.Properties.Single(value => value.Key == "page-titles").Value.Value!;
        using JsonDocument parsed = JsonDocument.Parse(json);
        string[] titles = parsed.RootElement.EnumerateArray().Select(value => value.GetString()!).ToArray();
        titles[pageOrdinal] = caption;
        string replacementJson = JsonSerializer.Serialize(titles);
        var properties = node.Properties.Select(property => property.Key == "page-titles"
            ? new CompiledPropertyValue(property.Key, CompiledValue.From(replacementJson)) : property).ToArray();
        return properties;
    }

    private static IReadOnlyList<CompiledPropertyValue> ReplaceNumberProperty(CompiledNodeDefinition node, int value)
    {
        var replacement = new CompiledPropertyValue("value", CompiledValue.From((double)value));
        var properties = new List<CompiledPropertyValue>(node.Properties.Count + 1);
        bool found = false;
        foreach (var property in node.Properties)
        {
            if (property.Key == "value")
            {
                properties.Add(replacement);
                found = true;
            }
            else properties.Add(property);
        }
        if (!found) properties.Add(replacement);
        return properties;
    }

    private static IReadOnlyList<CompiledPropertyValue> ReplaceProgressValue(CompiledNodeDefinition node, int value)
        => ReplaceNumberProperty(node, value).Where(property => property.Key != "indeterminate").ToArray();

    private static IReadOnlyList<CompiledPropertyValue> ReplaceRangeSliderSelection(CompiledNodeDefinition node, (int Lower, int Upper) selection)
    {
        var replacements = new Dictionary<string, CompiledPropertyValue>(StringComparer.Ordinal)
        {
            ["lower-value"] = new("lower-value", CompiledValue.From((double)selection.Lower)),
            ["upper-value"] = new("upper-value", CompiledValue.From((double)selection.Upper))
        };
        var properties = new List<CompiledPropertyValue>(node.Properties.Count + 2);
        foreach (CompiledPropertyValue property in node.Properties)
        {
            if (replacements.Remove(property.Key, out CompiledPropertyValue? replacement)) properties.Add(replacement);
            else properties.Add(property);
        }
        properties.AddRange(replacements.Values);
        return properties;
    }

    private static IReadOnlyList<CompiledPropertyValue> ReplaceCheckBoxState(CompiledNodeDefinition node, CheckBoxCheckState state)
    {
        DesignerSourceEdits.CheckBoxMode checkMode = DesignerSourceEdits.ReadCheckBoxMode(node);
        bool switchAppearance = checkMode.SwitchAppearance;
        bool threeState = checkMode.ThreeState;
        var properties = node.Properties.Where(property => property.Key is not ("is-checked" or "check-mode")).ToList();
        var stateProperties = new List<CompiledPropertyValue>(2);
        if (state == CheckBoxCheckState.Checked)
            stateProperties.Add(new("is-checked", CompiledValue.From(true)));
        if (state == CheckBoxCheckState.Indeterminate) threeState = true;
        string? nextMode = (switchAppearance, threeState, state == CheckBoxCheckState.Indeterminate) switch
        {
            (false, false, _) => null,
            (false, true, false) => "three-state",
            (false, true, true) => "three-state-indeterminate",
            (true, false, _) => "switch",
            (true, true, false) => "switch-three-state",
            (true, true, true) => "switch-three-state-indeterminate"
        };
        if (nextMode is not null) stateProperties.Add(new("check-mode", CompiledValue.From(nextMode)));
        int tabStopIndex = properties.FindIndex(property => property.Key == "is-tab-stop");
        properties.InsertRange(tabStopIndex >= 0 ? tabStopIndex : properties.Count, stateProperties);
        return properties;
    }

    private static CompiledUiDescription SetInlineColour(CompiledUiDescription model, int index, RgbaColor colour)
    {
        var node = model.Nodes[index]; var old = node.InlineStyle.FirstOrDefault(value => value.Key == "color");
        var values = node.InlineStyle.Where(value => value.Key != "color").ToList();
        values.Add(new("color", StyleKeyword.Value, CompiledValue.From(colour), old?.Important ?? false));
        return ReplaceNode(model, index, Copy(node, inlineStyle: values));
    }
    private static string ExistingText(CompiledNodeDefinition node) => string.Concat(node.Content.OfType<CompiledContent.Text>().Select(text => text.Value));
    private static bool NonAsciiText(CompiledNodeDefinition node) => node.Content.OfType<CompiledContent.Text>().Any(text => text.Value.Any(ch => ch is < ' ' or > '~'));
    private static bool IsRepresentableGroupBoxCaption(string value)
    {
        if (!IsWellFormedUtf16(value) || value.Contains('\r')) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            if (char.IsControl(character) && character is not ('\t' or '\n' or '\f') || character is '\u2028' or '\u2029') return false;
            int scalar;
            if (char.IsHighSurrogate(character)) scalar = char.ConvertToUtf32(character, value[++i]);
            else scalar = character;
            if (scalar is >= 0xFDD0 and <= 0xFDEF || (scalar & 0xFFFF) is 0xFFFE or 0xFFFF) return false;
        }
        return HasNoMixedWhitespaceGrapheme(value) && HasNoMixedWhitespaceGrapheme(CollapseGroupBoxWhitespace(value));

        static bool HasNoMixedWhitespaceGrapheme(string text)
        {
            TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                bool whitespace = false, other = false;
                foreach (char character in element)
                {
                    if (character is ' ' or '\t' or '\n' or '\f') whitespace = true;
                    else other = true;
                }
                if (whitespace && other) return false;
            }
            return true;
        }
    }

    private static string CollapseGroupBoxWhitespace(string value)
    {
        var result = new StringBuilder(value.Length);
        bool pending = false;
        foreach (char character in value)
        {
            if (character is ' ' or '\t' or '\n' or '\f') { pending = result.Length > 0; continue; }
            if (pending) result.Append(' ');
            result.Append(character);
            pending = false;
        }
        return result.ToString();
    }

    private static bool IsTextBoxSingleLine(string value)
    {
        if (!IsWellFormedUtf16(value)) return false;
        foreach (char character in value)
            if (char.IsControl(character) || character is '\u2028' or '\u2029') return false;
        return true;
    }
    private static bool IsRepresentableListItemText(string value)
    {
        if (!IsTextBoxSingleLine(value)) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            int scalar = char.IsHighSurrogate(character) ? char.ConvertToUtf32(character, value[++i]) : character;
            if (scalar is >= 0xFDD0 and <= 0xFDEF || (scalar & 0xFFFE) == 0xFFFE) return false;
        }
        return true;
    }
    private static bool IsWellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) return false;
            }
            else if (char.IsLowSurrogate(value[i])) return false;
        }
        return true;
    }
    private static string NextId(CompiledUiDescription model, params string?[] reserved)
    {
        var ids = model.Nodes.Select(node => node.Id).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
        foreach (string? value in reserved) if (value is not null) ids.Add(value);
        for (int n = 1; ; n++) if (!ids.Contains($"designer{n}")) return $"designer{n}";
    }

    private static string NextRadioGroupKey(CompiledUiDescription model)
    {
        var keys = model.Nodes.Where(node => node.Kind == "radiobutton")
            .SelectMany(node => node.Properties)
            .Where(property => property.Key == "group-key" && property.Value.Kind == CompiledValueKind.String)
            .Select(property => (string)property.Value.Value!)
            .ToHashSet(StringComparer.Ordinal);
        for (int n = 1; ; n++)
        {
            string candidate = $"designer-radio-group{n}";
            if (!keys.Contains(candidate)) return candidate;
        }
    }

    private static List<CompiledStyleValue> RadioStyle(int? width, int? height, string display,
        int? flexBasis = null, int? minWidth = null, int? minHeight = null,
        double? flexShrink = null, int? marginBottom = null)
    {
        var styles = new List<CompiledStyleValue>
        {
            new("display", StyleKeyword.Value, CompiledValue.From(display)),
            new("box-sizing", StyleKeyword.Value, CompiledValue.From("content-box"))
        };
        if (display == "flex") styles.Add(new("flex-direction", StyleKeyword.Value, CompiledValue.From("row")));
        if (width is int w) styles.Add(new("width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(w))));
        if (height is int h) styles.Add(new("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(h))));
        if (flexBasis is int basis) styles.Add(new("flex-basis", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(basis))));
        if (minWidth is int minimumWidth) styles.Add(new("min-width", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(minimumWidth))));
        if (minHeight is int minimumHeight) styles.Add(new("min-height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(minimumHeight))));
        if (flexShrink is double shrink) styles.Add(new("flex-shrink", StyleKeyword.Value, CompiledValue.From(shrink)));
        if (marginBottom is int margin) styles.Add(new("margin-bottom", StyleKeyword.Value, CompiledValue.From((double)margin)));
        return styles;
    }

    private static CompiledUiDescription Reindex(CompiledUiDescription model, out Dictionary<int, int> indexMap)
    {
        var output = new List<CompiledNodeDefinition>();
        var map = new Dictionary<int, int>();
        Visit(model.RootNodeIndex);
        indexMap = map;
        return new CompiledUiDescription(output, model.Rules);
        void Visit(int oldIndex)
        {
            var old = model.Nodes[oldIndex]; int nextIndex = output.Count; map.Add(oldIndex, nextIndex); output.Add(null!);
            var content = new List<CompiledContent>();
            foreach (var item in old.Content)
            {
                if (item is CompiledContent.Node child)
                {
                    int childIndex = output.Count; content.Add(CompiledContent.Child(childIndex)); Visit(child.Index);
                }
                else content.Add(item);
            }
            output[nextIndex] = Copy(old, content: content);
        }
    }


    private static RgbaColor ParseColour(string text)
    {
        if (text.Length is 4 or 5 or 7 or 9 && text[0] == '#')
        {
            try
            {
                return CssSelectedValueParser.ParseSolidColour(text)!.Value;
            }
            catch (FormatException)
            {
                throw new InvalidDataException("Colour contains a non-hexadecimal digit.");
            }
        }

        throw new InvalidDataException("Colour must use #RGB, #RGBA, #RRGGBB or #RRGGBBAA.");
    }

    private static string FormatColour(RgbColor color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    private static string FormatColour(RgbaColor color) => FormatBackground(color);
    private static string FormatBackground(RgbaColor color) => color.A == byte.MaxValue
        ? FormatColour(new RgbColor(color.R, color.G, color.B))
        : $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}";

    internal static class HtmlSourceWriter
    {
        private sealed record DropDownOption(string RawText, string? Value, bool Selected);
        private sealed record DropDownSourceModel(DropDownOption[] Options, string? SelectionChangedHandlerKey);
        private sealed record ComboBoxModel(string[] Items, string Text, bool SuggestionsEnabled, string? ValueChangedHandlerKey);
        private sealed record TreeViewNode(string Key, string Text, bool Expanded, TreeViewNode[] Children);
        private sealed record TreeViewModel(TreeViewNode[] Nodes, string? Selected);
        private sealed record SplitContainerMetadata(string? Orientation, string? CollapsedPane, double? PreferredFirstSize,
            double? FirstPaneMinimum, double? SecondPaneMinimum, double? DividerThickness);
        private sealed record ListBoxModel(string[] Items, int? SelectedIndex);
        private sealed record ListViewColumn(string Caption, double Width);
        private sealed record ListViewModel(ListViewColumn[] Columns, string[][] Rows, int? SelectedIndex);
        private sealed record CalendarModel(string DisplayMonth, string? SelectedDate);

        private static void RequireModelFields(JsonElement element, params string[] expected)
        {
            if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A model must be a JSON object.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
                if (!names.Add(property.Name) || !expected.Contains(property.Name, StringComparer.Ordinal))
                    throw new InvalidDataException("A model has a duplicate or unknown field.");
            if (names.Count != expected.Length) throw new InvalidDataException("A model omits a required field.");
        }

        private static bool IsRepresentableTextChangedHandlerKey(string value)
        {
            if (!IsWellFormedUtf16(value)) return false;
            for (int i = 0; i < value.Length; i++)
            {
                int scalar = char.IsHighSurrogate(value[i]) ? char.ConvertToUtf32(value[i], value[++i]) : value[i];
                if (scalar == '\r' || scalar == 0 || scalar is >= 1 and <= 8 or 11 or >= 14 and <= 31 or >= 0x7f and <= 0x9f ||
                    scalar is >= 0xfdd0 and <= 0xfdef || (scalar & 0xffff) is 0xfffe or 0xffff)
                    return false;
            }
            return true;
        }

        internal static string FormatDeclarations(IEnumerable<CompiledStyleValue> declarations) =>
            string.Join("; ", declarations.Select(Declaration));

        internal static string Write(CompiledUiDescription description, int? inlineStyleOverrideIndex = null,
            string? inlineStyleOverride = null, int? subtreeRootIndex = null,
            string? authoredSource = null, CompiledUiDescription? authoredDescription = null,
            IReadOnlyDictionary<int, int>? authoredNodeIndexMap = null)
        {
            ValidateScrollReferences(description);
            DesignerSourceEdits.AuthoredSourceAttributes? sourceAttributes = authoredSource is not null && authoredDescription is not null
                ? DesignerSourceEdits.ReadAuthoredAttributes(authoredSource, authoredDescription)
                : null;
            Dictionary<int, IReadOnlyDictionary<string, string?>> authoredAttributes = sourceAttributes is not null && authoredDescription is not null
                ? MapAuthoredAttributes(description, authoredDescription, sourceAttributes.Nodes, authoredNodeIndexMap)
                : [];
            var output = new StringBuilder();
            if (subtreeRootIndex is int subtreeIndex)
            {
                if ((uint)subtreeIndex >= (uint)description.Nodes.Count)
                    throw new InvalidDataException("The requested subtree root is outside the compiled description.");
                if (subtreeIndex == description.RootNodeIndex && sourceAttributes is { IsEnvelope: false })
                    output.Append(authoredSource![..sourceAttributes.RootOffset]);
                WriteNode(subtreeIndex, 0, inlineContext: false);
                return output.ToString();
            }
            if (sourceAttributes is { IsEnvelope: false })
                output.Append(authoredSource![..sourceAttributes.RootOffset]);
            if (sourceAttributes is null && description.Rules.Count != 0)
            {
                output.AppendLine("<style>");
                foreach (var rule in description.Rules)
                {
                    IReadOnlyList<ViewportRange>? ranges = rule.ViewportRanges;
                    if (rule.ContainerWidth is { } containerWidth)
                        output.Append("  @container ").Append(FormatContainerWidth(containerWidth)).AppendLine(" {");
                    else if (ranges is null && rule.MinWidth is double minWidth)
                        output.Append("  @media (min-width: ").Append(minWidth.ToString("R", CultureInfo.InvariantCulture)).AppendLine("px) {");
                    else if (ranges is not null)
                        output.Append("  @media ").Append(string.Join(", ", ranges.Select(FormatViewportRange))).AppendLine(" {");
                    bool guarded = ranges is not null || rule.MinWidth.HasValue || rule.ContainerWidth is not null;
                    output.Append(guarded ? "    " : "  ").Append(rule.DiagnosticSelectorText ?? rule.Selector.SourceText).Append(" { ");
                    output.Append(string.Join("; ", rule.Declarations.Select(Declaration))).AppendLine(" }");
                    if (guarded) output.AppendLine("  }");
                }
                output.AppendLine("</style>");
            }
            WriteNode(description.RootNodeIndex, 0, inlineContext: false);
            return output.ToString();

            static string FormatViewportRange(ViewportRange range)
            {
                var terms = new List<string>(4);
                Add("min-width", range.MinWidth); Add("max-width", range.MaxWidth);
                Add("min-height", range.MinHeight); Add("max-height", range.MaxHeight);
                return string.Join(" and ", terms);
                void Add(string name, double? value)
                {
                    if (value is double bound) terms.Add($"({name}: {bound.ToString("R", CultureInfo.InvariantCulture)}px)");
                }
            }

            static string FormatContainerWidth(ContainerWidthCondition condition)
            {
                var terms = new List<string>(2);
                if (condition.MinWidth is double minimum)
                    terms.Add($"(min-width: {minimum.ToString("R", CultureInfo.InvariantCulture)}px)");
                if (condition.MaxWidth is double maximum)
                    terms.Add($"(max-width: {maximum.ToString("R", CultureInfo.InvariantCulture)}px)");
                return string.Join(" and ", terms);
            }

            void WriteNode(int index, int depth, bool inlineContext, string? pageTitle = null)
            {
                var node = description.Nodes[index];
                if (node.Tag is { } name && StockControlTags.TryGet(name, out StockControlTag stock) && stock.Kind != node.Kind)
                    throw new InvalidDataException($"Node kind '{node.Kind}' cannot be written as '{name}'.");

                if (node.Kind == "toolbar")
                {
                    WriteToolBar(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "colourfield")
                {
                    WriteColourField(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "togglebutton")
                {
                    WriteToggleButton(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "groupbox")
                {
                    WriteGroupBox(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                DropDownSourceModel? dropDown = node.Kind == "select" ? ParseDropDownOptions(node) : null;
                if (node.Kind == "expander")
                {
                    WriteExpander(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "scrollpanel")
                {
                    WriteScrollPanel(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                ComboBoxModel? comboBoxModel = node.Kind == "combobox" ? ParseComboBoxModel(node, index, description) : null;
                if (comboBoxModel is not null)
                {
                    WriteComboBox(node, index, depth, inlineContext, comboBoxModel);
                    return;
                }
                if (node.Kind == "treeview")
                {
                    WriteTreeView(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "numericupdown")
                {
                    WriteNumericUpDown(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "timepicker")
                {
                    WriteTimePicker(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "colourpicker")
                {
                    WriteColourPicker(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "datepicker")
                {
                    WriteDatePicker(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "calendar")
                {
                    WriteCalendar(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "filebrowser")
                {
                    WriteFileBrowser(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "image")
                {
                    WriteImage(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind == "radiobutton")
                {
                    WriteRadioButton(node, index, depth, inlineContext);
                    return;
                }
                if (node.Kind is "domainupdown" or "barchart")
                {
                    WriteModelLeaf(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind is "propertygrid" or "datagrid" or "richtextview" or "statusbar")
                {
                    WriteDataStatusLeaf(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "listbox")
                {
                    WriteListBox(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "listview")
                {
                    WriteListView(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                if (node.Kind == "linklabel")
                {
                    WriteLinkLabel(node, index, depth, inlineContext, pageTitle);
                    return;
                }
                string[]? tabViewTitles = null;
                int? tabViewSelectedIndex = null;
                bool? tabViewShowCloseButtons = null;
                bool? tabViewAllowReordering = null;
                if (node.Kind == "tabview")
                {
                    if (!IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id))
                        throw new InvalidDataException("A TabView requires a div tag and a non-blank id.");
                    var titles = node.Properties.Where(value => value.Key == "page-titles").ToArray();
                    var selected = node.Properties.Where(value => value.Key == "selected-index").ToArray();
                    if (titles.Length != 1 || titles[0].Value.Kind != CompiledValueKind.String || titles[0].Value.Value is not string json)
                        throw new InvalidDataException("TabView page-titles must be one JSON array of strings.");
                    try
                    {
                        using JsonDocument parsed = JsonDocument.Parse(json);
                        if (parsed.RootElement.ValueKind != JsonValueKind.Array)
                            throw new InvalidDataException("TabView page-titles must be a JSON array.");
                        tabViewTitles = parsed.RootElement.EnumerateArray().Select(value =>
                        {
                            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                                throw new InvalidDataException("TabView page-titles must contain only non-blank strings.");
                            return value.GetString()!;
                        }).ToArray();
                    }
                    catch (Exception error) when (error is JsonException or InvalidOperationException)
                    { throw new InvalidDataException("TabView page-titles is not valid JSON.", error); }
                    if (node.Content.Any(value => value is not CompiledContent.Node) || node.Content.OfType<CompiledContent.Node>().Count() != tabViewTitles.Length)
                        throw new InvalidDataException("TabView page titles must align with its authored page children.");
                    if (selected.Length > 1) throw new InvalidDataException("A TabView cannot contain duplicate selected-index properties.");
                    if (selected.Length == 1)
                    {
                        if (selected[0].Value.Kind != CompiledValueKind.Number || selected[0].Value.Value is not double selectedNumber ||
                            !double.IsFinite(selectedNumber) || selectedNumber != Math.Truncate(selectedNumber) || selectedNumber < 0 || selectedNumber >= tabViewTitles.Length)
                            throw new InvalidDataException("TabView selected-index must identify an existing page.");
                        tabViewSelectedIndex = (int)selectedNumber;
                    }
                    tabViewShowCloseButtons = GetOptionalBoolean("show-close-buttons");
                    tabViewAllowReordering = GetOptionalBoolean("allow-reordering");

                    bool? GetOptionalBoolean(string name)
                    {
                        var matches = node.Properties.Where(property => property.Key == name).ToArray();
                        if (matches.Length == 0) return null;
                        if (matches.Length != 1 || matches[0].Value is not { Kind: CompiledValueKind.Boolean, Value: bool value })
                            throw new InvalidDataException($"TabView property '{name}' must be one optional Boolean value.");
                        return value;
                    }
                }
                SplitContainerMetadata? splitContainerMetadata = null;
                if (node.Kind == "splitcontainer")
                {
                    if (!IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) || index == description.RootNodeIndex ||
                        pageTitle is not null || node.IsInstanceBoundary || node.Events.Count != 0 ||
                        node.Content.Count != 2 || node.Content.Any(value => value is not CompiledContent.Node))
                        throw new InvalidDataException("A SplitContainer requires a nested div with a non-blank id, no instance boundary or events, and exactly two element pane children.");
                    var paneChildren = node.Content.OfType<CompiledContent.Node>().ToArray();
                    if (paneChildren.Any(child => (uint)child.Index >= (uint)description.Nodes.Count) ||
                        paneChildren.Select(child => child.Index).Distinct().Count() != 2)
                        throw new InvalidDataException("SplitContainer panes must be two distinct compiled child nodes.");
                    if (paneChildren.Any(child => description.Nodes[child.Index] is not { Kind: "element", Tag: { } paneTag } || !IsTag(paneTag, "div")))
                        throw new InvalidDataException("SplitContainer panes must be authored as ordinary div elements.");
                    splitContainerMetadata = ParseSplitContainerMetadata(node);
                }
                var enabledProperties = node.Properties.Where(value => value.Key == "is-enabled").ToArray();
                var passwordProperties = node.Properties.Where(value => value.Key == "is-password").ToArray();
                var checkedProperties = node.Properties.Where(value => value.Key == "is-checked").ToArray();
                var readOnlyProperties = node.Properties.Where(value => value.Key == "is-read-only").ToArray();
                var tabStopProperties = node.Properties.Where(value => value.Key == "is-tab-stop").ToArray();
                var autofocusProperties = node.Properties.Where(value => value.Key == "autofocus").ToArray();
                if (autofocusProperties.Length > 1 || autofocusProperties.Length == 1 &&
                    (node.Kind is not ("textbox" or "textarea" or "button" or "splitbutton" or "checkbox" or "radiobutton" or "slider" or "rangeslider" or "rating" or "select") ||
                     autofocusProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string marker } ||
                     !string.Equals(marker, "autofocus", StringComparison.Ordinal)))
                    throw new InvalidDataException("Autofocus must be one canonical marker on a supported control kind.");
                var sizeInCharactersProperties = node.Properties.Where(value => value.Key == "size-in-characters").ToArray();
                if (enabledProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'is-enabled' properties.");
                if (passwordProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'is-password' properties.");
                if (checkedProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'is-checked' properties.");
                if (readOnlyProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'is-read-only' properties.");
                if (tabStopProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'is-tab-stop' properties.");
                if (sizeInCharactersProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'size-in-characters' properties.");
                bool disabled = false;
                if (enabledProperties.Length == 1)
                {
                    var enabledProperty = enabledProperties[0].Value;
                    if (node.Kind is not ("button" or "splitbutton" or "checkbox" or "textbox" or "textarea" or "slider" or "rangeslider" or "rating" or "select" or "progress" or "label"))
                        throw new InvalidDataException($"Property 'is-enabled' is unsupported for node kind '{node.Kind}'.");
                    if (enabledProperty.Kind != CompiledValueKind.Boolean || enabledProperty.Value is not bool isEnabled)
                        throw new InvalidDataException("Property 'is-enabled' requires a Boolean value.");
                    disabled = !isEnabled;
                }
                bool isPassword = false;
                if (passwordProperties.Length == 1)
                {
                    var passwordProperty = passwordProperties[0].Value;
                    if (node.Kind != "textbox")
                        throw new InvalidDataException($"Property 'is-password' is unsupported for node kind '{node.Kind}'.");
                    if (passwordProperty.Kind != CompiledValueKind.Boolean || passwordProperty.Value is not bool value)
                        throw new InvalidDataException("Property 'is-password' requires a Boolean value.");
                    isPassword = value;
                }
                bool checkedState = false;
                if (checkedProperties.Length == 1)
                {
                    var checkedProperty = checkedProperties[0].Value;
                    if (node.Kind != "checkbox")
                        throw new InvalidDataException($"Property 'is-checked' is unsupported for node kind '{node.Kind}'.");
                    if (checkedProperty.Kind != CompiledValueKind.Boolean || checkedProperty.Value is not bool isChecked)
                        throw new InvalidDataException("Property 'is-checked' requires a Boolean value.");
                    checkedState = isChecked;
                }
                bool readOnly = false;
                if (readOnlyProperties.Length == 1)
                {
                    var readOnlyProperty = readOnlyProperties[0].Value;
                    if (node.Kind is not ("textbox" or "textarea"))
                        throw new InvalidDataException($"Property 'is-read-only' is unsupported for node kind '{node.Kind}'.");
                    if (readOnlyProperty.Kind != CompiledValueKind.Boolean || readOnlyProperty.Value is not bool value)
                        throw new InvalidDataException("Property 'is-read-only' requires a Boolean value.");
                    readOnly = value;
                }
                bool? tabStop = null;
                if (tabStopProperties.Length == 1)
                {
                    var tabStopProperty = tabStopProperties[0].Value;
                    if (node.Kind is not ("button" or "splitbutton" or "checkbox" or "textbox" or "textarea" or "slider" or "rangeslider" or "rating" or "select"))
                        throw new InvalidDataException($"Property 'is-tab-stop' is unsupported for node kind '{node.Kind}'.");
                    if (tabStopProperty.Kind != CompiledValueKind.Boolean || tabStopProperty.Value is not bool value)
                        throw new InvalidDataException("Property 'is-tab-stop' requires a Boolean value.");
                    tabStop = value;
                }
                int? sizeInCharacters = null;
                if (sizeInCharactersProperties.Length == 1)
                {
                    if (node.Kind != "textbox")
                        throw new InvalidDataException($"Property 'size-in-characters' is unsupported for node kind '{node.Kind}'.");
                    var property = sizeInCharactersProperties[0].Value;
                    if (property.Kind != CompiledValueKind.Number || property.Value is not double value ||
                        !double.IsFinite(value) || value < 1 || value > int.MaxValue || value != Math.Truncate(value))
                        throw new InvalidDataException("Property 'size-in-characters' requires a positive integral Int32 number.");
                    sizeInCharacters = (int)value;
                }
                var maxLengthProperties = node.Properties.Where(value => value.Key == "max-length").ToArray();
                if (maxLengthProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'max-length' properties.");
                int? maxLength = null;
                if (maxLengthProperties.Length == 1)
                {
                    if (node.Kind is not ("textbox" or "textarea"))
                        throw new InvalidDataException($"Property 'max-length' is unsupported for node kind '{node.Kind}'.");
                    var property = maxLengthProperties[0].Value;
                    if (property.Kind != CompiledValueKind.Number || property.Value is not double value ||
                        !double.IsFinite(value) || value < 0 || value > int.MaxValue || value != Math.Truncate(value))
                        throw new InvalidDataException("Property 'max-length' requires a non-negative integral Int32 number.");
                    maxLength = (int)value;
                }
                var wordWrapProperties = node.Properties.Where(value => value.Key == "word-wrap").ToArray();
                if (wordWrapProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'word-wrap' properties.");
                bool wordWrap = false;
                if (wordWrapProperties.Length == 1)
                {
                    if (node.Kind != "textarea")
                        throw new InvalidDataException($"Property 'word-wrap' is unsupported for node kind '{node.Kind}'.");
                    var property = wordWrapProperties[0].Value;
                    if (property.Kind != CompiledValueKind.Boolean || property.Value is not bool value)
                        throw new InvalidDataException("Textarea word-wrap requires a Boolean value.");
                    wordWrap = value;
                }
                var tableColumnSpanProperties = node.Properties.Where(value => value.Key == "table-column-span").ToArray();
                if (tableColumnSpanProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'table-column-span' properties.");
                int? tableColumnSpan = null;
                if (tableColumnSpanProperties.Length == 1)
                {
                    if (node.Kind != "element")
                        throw new InvalidDataException($"Property 'table-column-span' is unsupported for node kind '{node.Kind}'.");
                    var property = tableColumnSpanProperties[0].Value;
                    if (property.Kind != CompiledValueKind.Number || property.Value is not double value ||
                        !double.IsFinite(value) || value != Math.Truncate(value) || value < 1 || value > 1000)
                        throw new InvalidDataException("Property 'table-column-span' requires an integral number from 1 through 1000.");
                    tableColumnSpan = (int)value;
                }
                var tableRowSpanProperties = node.Properties.Where(value => value.Key == "table-row-span").ToArray();
                if (tableRowSpanProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'table-row-span' properties.");
                int? tableRowSpan = null;
                if (tableRowSpanProperties.Length == 1)
                {
                    if (node.Kind != "element")
                        throw new InvalidDataException($"Property 'table-row-span' is unsupported for node kind '{node.Kind}'.");
                    var property = tableRowSpanProperties[0].Value;
                    if (property.Kind != CompiledValueKind.Number || property.Value is not double rowSpanValue ||
                        !double.IsFinite(rowSpanValue) || rowSpanValue != Math.Truncate(rowSpanValue) || rowSpanValue < 1 || rowSpanValue > 65534)
                        throw new InvalidDataException("Property 'table-row-span' requires an integral number from 1 through 65534.");
                    tableRowSpan = (int)rowSpanValue;
                }
                var placeholderProperties = node.Properties.Where(value => value.Key == "placeholder").ToArray();
                if (placeholderProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'placeholder' properties.");
                bool hasPlaceholder = placeholderProperties.Length == 1;
                string? placeholder = null;
                if (hasPlaceholder)
                {
                    if (node.Kind is not ("textbox" or "textarea"))
                        throw new InvalidDataException($"Property 'placeholder' is unsupported for node kind '{node.Kind}'.");
                    var property = placeholderProperties[0].Value;
                    if (property.Kind != CompiledValueKind.String || property.Value is not string value)
                        throw new InvalidDataException("Property 'placeholder' requires a string value.");
                    if (node.Kind == "textbox" && !IsTextBoxSingleLine(value))
                        throw new InvalidDataException("TextBox placeholder must be well-formed single-line text without control characters, U+2028, or U+2029.");
                    if (node.Kind == "textarea" && !IsWellFormedUtf16(value))
                        throw new InvalidDataException("TextArea placeholder must contain well-formed UTF-16.");
                    placeholder = value;
                }
                bool buttonInput = node.Kind == "button" && string.Equals(node.Tag, "input", StringComparison.OrdinalIgnoreCase);
                string tag = buttonInput ? "input" : node.Tag ?? node.Kind switch { "element" or "splitcontainer" or "groupbox" or "rating" or "rangeslider" => "div", "label" => "label", "button" or "splitbutton" => "button", "checkbox" or "textbox" or "slider" => "input", "textarea" => "textarea", "progress" => "progress", "select" => "select", _ => throw new InvalidDataException($"Unsupported node kind '{node.Kind}'.") };
                int ratingValue = 0, ratingMaximum = 5;
                bool hasRatingValue = false, hasRatingMaximum = false;
                if (node.Kind == "rating")
                {
                    if (!IsTag(tag, "div") || string.IsNullOrWhiteSpace(node.Id) || index == description.RootNodeIndex ||
                        pageTitle is not null || node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0)
                        throw new InvalidDataException("A Rating requires a nested div with a non-blank id, no content, events or instance boundary.");
                    hasRatingValue = node.Properties.Any(property => property.Key == "value");
                    hasRatingMaximum = node.Properties.Any(property => property.Key == "maximum");
                    ratingValue = ReadRatingNumber("value", 0);
                    ratingMaximum = ReadRatingNumber("maximum", 5, requirePositive: true);
                    if (node.Properties.Any(property => property.Key is not ("value" or "maximum" or "is-enabled" or "is-tab-stop" or "autofocus")))
                        throw new InvalidDataException("Rating contains an unsupported property.");
                }
                int ReadRatingNumber(string name, int defaultValue, bool requirePositive = false)
                {
                    CompiledPropertyValue[] matches = node.Properties.Where(property => property.Key == name).ToArray();
                    if (matches.Length == 0) return defaultValue;
                    if (matches.Length != 1 || matches[0].Value is not { Kind: CompiledValueKind.Number, Value: double number } ||
                        !double.IsFinite(number) || number != Math.Truncate(number) ||
                        number < (requirePositive ? 1 : int.MinValue) || number > int.MaxValue)
                        throw new InvalidDataException($"Rating {name} must be one {(requirePositive ? "positive" : "signed")} Int32 number.");
                    return (int)number;
                }
                if (node.Kind == "progress" && enabledProperties.Length == 1 && !string.Equals(tag, "progress", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Progress 'is-enabled' requires the resolved tag to be progress.");
                if (node.Kind == "label" && enabledProperties.Length == 1 && !string.Equals(tag, "label", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Label 'is-enabled' requires the resolved tag to be label.");
                var labelForProperties = node.Properties.Where(value => value.Key == "label-for").ToArray();
                if (labelForProperties.Length > 1)
                    throw new InvalidDataException("A node cannot contain duplicate 'label-for' properties.");
                bool hasLabelFor = labelForProperties.Length == 1;
                string? labelFor = null;
                if (hasLabelFor)
                {
                    if (node.Kind != "label" || !string.Equals(tag, "label", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Property 'label-for' is unsupported for node kind '{node.Kind}'.");
                    var property = labelForProperties[0].Value;
                    if (property.Kind != CompiledValueKind.String || property.Value is not string value)
                        throw new InvalidDataException("Property 'label-for' requires a string value.");
                    labelFor = value;
                }
                if (node.Kind == "checkbox" && node.Content.Count != 0)
                    throw new InvalidDataException("A checkbox input cannot contain content.");
                if (node.Kind == "slider" && node.Content.Count != 0)
                    throw new InvalidDataException("A range input cannot contain content.");
                string? buttonInputCaption = null;
                if (buttonInput)
                {
                    if (node.Content.Any(value => value is not CompiledContent.Text))
                        throw new InvalidDataException("An input button can contain only caption text runs.");
                    buttonInputCaption = string.Concat(node.Content.OfType<CompiledContent.Text>().Select(value => value.Value));
                    if (buttonInputCaption.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
                        throw new InvalidDataException("Button input value cannot contain control characters, U+2028, or U+2029.");
                }
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                output.Append('<').Append(tag);
                if (node.Id is not null) Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (node.Kind == "rating")
                {
                    if (hasRatingValue) Attribute("value", ratingValue.ToString(CultureInfo.InvariantCulture));
                    if (hasRatingMaximum) Attribute("maximum", ratingMaximum.ToString(CultureInfo.InvariantCulture));
                }
                string? authoredMenuLayout = node.Properties.FirstOrDefault(property => property.Key == "authored-menu-layout")?.Value.Value as string;
                if (authoredMenuLayout == "bar")
                {
                    Attribute("role", "menubar");
                }
                else if (authoredMenuLayout == "item") Attribute("role", "none");
                if (node.Properties.FirstOrDefault(property => property.Key == "authored-menu")?.Value.Value is string)
                {
                    Attribute("type", "button");
                    Attribute("role", "menuitem");
                    Attribute("aria-haspopup", "menu");
                    Attribute("aria-expanded", "false");
                }
                string? barJson = authoredMenuLayout == "bar"
                    ? node.Content.OfType<CompiledContent.Node>()
                        .SelectMany(item => description.Nodes[item.Index].Content.OfType<CompiledContent.Node>())
                        .Select(item => description.Nodes[item.Index].Properties.FirstOrDefault(property => property.Key == "authored-menu")?.Value.Value as string)
                        .FirstOrDefault(value => value is not null)
                    : null;
                if (barJson is not null)
                {
                    AuthoredMenuModel barMetadata = AuthoredMenuModel.Parse(barJson);
                    if (barMetadata.BarLabel is string barLabel) Attribute("aria-label", barLabel);
                    if (barMetadata.BarLabelledBy is string barLabelledBy) Attribute("aria-labelledby", barLabelledBy);
                }
                if (node.Kind == "scrollbar")
                {
                    string targetId = node.Properties.Single(property => property.Key == "viewport-id").Value.Value as string
                        ?? throw new InvalidDataException("A ScrollBar requires a compiled viewport-id String.");
                    string orientation = node.Properties.Single(property => property.Key == "orientation").Value.Value as string
                        ?? throw new InvalidDataException("A ScrollBar requires a compiled orientation String.");
                    Attribute("viewport", targetId);
                    Attribute("orientation", orientation);
                }
                if (node.Kind == "rangeslider")
                {
                    (int minimum, int maximum, int lower, int upper) = CompiledUiCodec.ReadRangeSliderSelection(node);
                    Attribute("minimum", minimum.ToString(CultureInfo.InvariantCulture));
                    Attribute("maximum", maximum.ToString(CultureInfo.InvariantCulture));
                    Attribute("lower-value", lower.ToString(CultureInfo.InvariantCulture));
                    Attribute("upper-value", upper.ToString(CultureInfo.InvariantCulture));
                }
                if (node.Kind == "tabview")
                {
                    if (tabViewSelectedIndex is int selectedIndex)
                        Attribute("selected-index", selectedIndex.ToString(CultureInfo.InvariantCulture));
                    if (tabViewShowCloseButtons is bool showCloseButtons)
                        Attribute("show-close-buttons", showCloseButtons ? "true" : "false");
                    if (tabViewAllowReordering is bool allowReordering)
                        Attribute("allow-reordering", allowReordering ? "true" : "false");
                }
                if (splitContainerMetadata is not null)
                {
                    if (splitContainerMetadata.Orientation is string orientation) Attribute("orientation", orientation);
                    if (splitContainerMetadata.CollapsedPane is string collapsedPane) Attribute("collapsed-pane", collapsedPane);
                    if (splitContainerMetadata.PreferredFirstSize is double preferredFirstSize) Attribute("preferred-first-size", Number(preferredFirstSize));
                    if (splitContainerMetadata.FirstPaneMinimum is double firstPaneMinimum) Attribute("first-pane-minimum", Number(firstPaneMinimum));
                    if (splitContainerMetadata.SecondPaneMinimum is double secondPaneMinimum) Attribute("second-pane-minimum", Number(secondPaneMinimum));
                    if (splitContainerMetadata.DividerThickness is double dividerThickness) Attribute("divider-thickness", Number(dividerThickness));
                }
                if (pageTitle is not null) Attribute("gubb-tab-title", pageTitle);
                if (hasLabelFor) Attribute("for", labelFor);
                if (node.Kind is ("label" or "rating" or "rangeslider") && enabledProperties.Length == 1)
                    Attribute(node.Kind == "label" ? "gubb-is-enabled" : "is-enabled", (bool)enabledProperties[0].Value.Value! ? "true" : "false");
                if (tableColumnSpan is int span)
                {
                    bool tableCell = IsTag(tag, "td") || IsTag(tag, "th");
                    bool tableColumn = IsTag(tag, "col");
                    bool columnGroup = IsTag(tag, "colgroup");
                    bool hasChildElements = columnGroup && node.Content.OfType<CompiledContent.Node>().Any();
                    if (columnGroup && hasChildElements && span != 1)
                        throw new InvalidDataException("A non-default table-column-span cannot be written on a colgroup that contains child elements.");
                    if (tableCell) Attribute("colspan", span.ToString(CultureInfo.InvariantCulture));
                    else if (tableColumn) Attribute("span", span.ToString(CultureInfo.InvariantCulture));
                    else if (columnGroup && !hasChildElements) Attribute("span", span.ToString(CultureInfo.InvariantCulture));
                    else if (span != 1)
                        throw new InvalidDataException("A non-default table-column-span can be written only on td, th, col, or an empty colgroup.");
                }
                if (tableRowSpan is int requestedRowSpan)
                {
                    if (IsTag(tag, "td") || IsTag(tag, "th"))
                        Attribute("rowspan", requestedRowSpan.ToString(CultureInfo.InvariantCulture));
                    else if (requestedRowSpan != 1)
                        throw new InvalidDataException("A non-default table-row-span can be written only on td or th.");
                }
                if (node.IsInstanceBoundary) Attribute("gubb-instance", "true");
                if (autofocusProperties.Length == 1) Attribute("autofocus", "");
                if (disabled && node.Kind is not ("progress" or "label" or "rating" or "rangeslider")) Attribute("disabled", "");
                if (node.Kind == "checkbox")
                {
                    Attribute("type", "checkbox");
                    DesignerSourceEdits.CheckBoxMode mode = DesignerSourceEdits.ReadCheckBoxMode(node);
                    if (mode.SwitchAppearance) Attribute("gubb-appearance", "switch");
                    if (mode.ThreeState) Attribute("gubb-three-state", "true");
                    if (mode.Indeterminate) Attribute("gubb-indeterminate", "true");
                    else if (checkedState) Attribute("checked", "");
                }
                if (readOnly) Attribute("readonly", "");
                if (tabStop is bool isTabStop)
                {
                    if (node.Kind is "rating" or "rangeslider") Attribute("is-tab-stop", isTabStop ? "true" : "false");
                    else Attribute("tabindex", isTabStop ? "0" : "-1");
                }
                if (node.Kind == "textbox")
                {
                    if (!IsTag(tag, "input"))
                        throw new InvalidDataException("A TextBox source node must use an input tag.");
                    if (node.Events.Count > 1 || node.Events.Any(binding => binding is null || binding.EventKey != "TextChanged" ||
                        string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableTextChangedHandlerKey(binding.HandlerKey)))
                        throw new InvalidDataException("A TextBox can be written only with zero or one TextChanged handler whose key is representable in HTML source.");
                    Attribute("type", isPassword ? "password" : "text");
                    if (node.Events.Count == 1) Attribute("on-text-changed", node.Events[0].HandlerKey);
                    var property = node.Properties.FirstOrDefault(value => value.Key == "text");
                    string text = "";
                    if (property is not null)
                    {
                        if (property.Value.Kind != CompiledValueKind.String || property.Value.Value is not string value)
                            throw new InvalidDataException("TextBox value requires a string value.");
                        if (!IsTextBoxSingleLine(value))
                            throw new InvalidDataException("TextBox value must be well-formed single-line text without control characters, U+2028, or U+2029.");
                        text = value;
                    }
                    Attribute("value", text);
                    if (hasPlaceholder) Attribute("placeholder", placeholder);
                    if (maxLength is int textBoxMaxLength) Attribute("maxlength", textBoxMaxLength.ToString(CultureInfo.InvariantCulture));
                    if (sizeInCharacters is int textBoxSize) Attribute("size", textBoxSize.ToString(CultureInfo.InvariantCulture));
                }
                if (node.Kind == "slider")
                {
                    var property = node.Properties.FirstOrDefault(value => value.Key == "value");
                    int rangeValue = 50;
                    if (property is not null)
                    {
                        if (property.Value.Kind != CompiledValueKind.Number || property.Value.Value is not double number ||
                            !double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
                            throw new InvalidDataException("Range input value must be a finite integral Int32 number.");
                        rangeValue = (int)number;
                    }
                    Attribute("type", "range");
                    Attribute("value", rangeValue.ToString(CultureInfo.InvariantCulture));
                    if (authoredAttributes.TryGetValue(index, out IReadOnlyDictionary<string, string?>? rangeAttributes) &&
                        rangeAttributes.TryGetValue("form", out string? formId)) Attribute("form", formId);
                    foreach (string key in new[] { "minimum", "maximum" })
                    {
                        CompiledPropertyValue? bound = node.Properties.FirstOrDefault(value => value.Key == key);
                        if (bound is null) continue;
                        if (bound.Value.Kind != CompiledValueKind.Number || bound.Value.Value is not double number ||
                            !double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
                            throw new InvalidDataException($"Range input {key} must be a finite integral Int32 number.");
                        Attribute(key == "minimum" ? "min" : "max", ((int)number).ToString(CultureInfo.InvariantCulture));
                    }
                    Attribute("step", "1");
                }
                if (node.Kind == "button" || node.Kind == "splitbutton")
                {
                    var binding = node.Events.Count == 1 ? node.Events[0] : null;
                    if (node.Kind == "splitbutton" &&
                        (index == description.RootNodeIndex || !IsTag(tag, "button") || string.IsNullOrWhiteSpace(node.Id) ||
                         node.IsInstanceBoundary || pageTitle is not null || node.Content.Count != 1 ||
                         node.Content[0] is not CompiledContent.Text { Value: string splitCaption } ||
                         !CompiledUiRegistry.IsValidTextBoxText(splitCaption)))
                        throw new InvalidDataException("A SplitButton requires a nested button with an id, a plain-text caption and no TabView page role.");
                    if (node.Events.Count > 1 || (binding is not null && binding.EventKey != "Click"))
                        throw new InvalidDataException($"{(node.Kind == "splitbutton" ? "SplitButton" : "Button")} '{node.Id}' can be written only with zero or one Click handler key.");
                    if (buttonInput && binding is null)
                        throw new InvalidDataException($"Input button '{node.Id}' requires a Click handler key.");
                    if (buttonInput)
                    {
                        Attribute("type", "button");
                        Attribute("value", buttonInputCaption);
                    }
                    else if (IsTag(node.Tag, "button"))
                    {
                        // Preserve omission and spelling when saving an existing HTML button.
                        string? type = "button";
                        if (authoredAttributes.TryGetValue(index, out IReadOnlyDictionary<string, string?>? buttonAttributes))
                            type = buttonAttributes.GetValueOrDefault("type");
                        if (type is not null) Attribute("type", type);
                    }
                    if (binding is not null)
                        Attribute("on-click", binding.HandlerKey);
                }
                if (dropDown?.SelectionChangedHandlerKey is string selectionChangedHandlerKey)
                    EncodedSelectionChangedAttribute(selectionChangedHandlerKey);
                if (node.Kind == "rangeslider")
                {
                    if (node.Events.Count > 1 || node.Events.Any(binding => binding is null || binding.EventKey != "SelectionChanged" ||
                        string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableSelectionChangedHandlerKey(binding.HandlerKey)))
                        throw new InvalidDataException("A RangeSlider can contain only one SelectionChanged event with a representable non-blank handler key.");
                    if (node.Events.Count == 1) Attribute("on-selection-changed", node.Events[0].HandlerKey);
                }
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (node.Kind == "select")
                {
                    output.Append('>');
                    foreach (var option in dropDown!.Options)
                    {
                        output.Append("<option");
                        if (option.Value is not null) EncodedAttribute("value", option.Value);
                        if (option.Selected) Attribute("selected", "");
                        output.Append('>').Append(WebUtility.HtmlEncode(option.RawText)).Append("</option>");
                    }
                    output.Append("</select>");
                    return;
                }
                if (node.Kind == "element" && (string.Equals(tag, "br", StringComparison.OrdinalIgnoreCase) || string.Equals(tag, "hr", StringComparison.OrdinalIgnoreCase) || string.Equals(tag, "col", StringComparison.OrdinalIgnoreCase)))
                {
                    if (node.Content.Count != 0)
                        throw new InvalidDataException($"A generic {tag} element must be empty.");
                    output.Append('>');
                    return;
                }
                if (node.Kind == "progress")
                {
                    var property = node.Properties.FirstOrDefault(value => value.Key == "value");
                    CompiledPropertyValue[] modeProperties = node.Properties.Where(value => value.Key == "indeterminate").ToArray();
                    if (modeProperties.Length > 1)
                        throw new InvalidDataException("Progress indeterminate mode is invalid.");
                    bool indeterminate = false;
                    if (modeProperties.Length == 1)
                    {
                        CompiledValue modeValue = modeProperties[0].Value;
                        if (modeValue.Kind != CompiledValueKind.Boolean || modeValue.Value is not bool)
                            throw new InvalidDataException("Progress indeterminate mode is invalid.");
                        indeterminate = (bool)modeValue.Value!;
                    }
                    int progressValue = 0;
                    if (property is not null && (property.Value.Kind != CompiledValueKind.Number || property.Value.Value is not double number ||
                        !double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue))
                        throw new InvalidDataException("Progress value must be a finite integral Int32 number.");
                    if (property is not null) progressValue = (int)(double)property.Value.Value!;
                    if (indeterminate && progressValue != 0)
                        throw new InvalidDataException("An indeterminate ProgressBar with a nonzero retained value cannot be exported losslessly to HTML.");
                    if (!indeterminate) Attribute("value", progressValue.ToString(CultureInfo.InvariantCulture));
                    Attribute("max", "100");
                    if (enabledProperties.Length == 1)
                        Attribute("gubb-is-enabled", (bool)enabledProperties[0].Value.Value! ? "true" : "false");
                    output.Append("></progress>");
                    return;
                }
                if (node.Kind == "textarea")
                {
                    if (node.Content.Count != 0)
                        throw new InvalidDataException("A textarea takes its initial value from its typed text property.");
                    if (node.Events.Count > 1 || node.Events.Any(binding => binding is null || binding.EventKey != "TextChanged" ||
                        string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableTextChangedHandlerKey(binding.HandlerKey)))
                        throw new InvalidDataException("A textarea can be written only with zero or one TextChanged handler whose key is representable in HTML source.");
                    var property = node.Properties.FirstOrDefault(value => value.Key == "text");
                    if (property is not null && (property.Value.Kind != CompiledValueKind.String || property.Value.Value is not string))
                        throw new InvalidDataException("Textarea text must be a string property.");
                    string initialText = property is null ? "" : (string)property.Value.Value!;
                    var highlightLanguage = node.Properties.SingleOrDefault(value => value.Key == "highlight-language");
                    var highlightPalette = node.Properties.SingleOrDefault(value => value.Key == "highlight-palette");
                    if (highlightPalette is not null && highlightLanguage is null)
                        throw new InvalidDataException("Textarea highlight-palette requires highlight-language.");
                    if (highlightLanguage is not null)
                    {
                        if (highlightLanguage.Value.Kind != CompiledValueKind.String || highlightLanguage.Value.Value is not string highlightLanguageValue || highlightLanguageValue is not ("csharp" or "html" or "css"))
                            throw new InvalidDataException("Textarea highlight-language is invalid.");
                        Attribute("highlight", highlightLanguageValue);
                    }
                    if (highlightPalette is not null)
                    {
                        if (highlightPalette.Value.Kind != CompiledValueKind.String || highlightPalette.Value.Value is not string highlightPaletteValue || highlightPaletteValue is not ("theme" or "light" or "dark"))
                            throw new InvalidDataException("Textarea highlight-palette is invalid.");
                        Attribute("highlight-palette", highlightPaletteValue);
                    }
                    if (node.Events.Count == 1) Attribute("on-text-changed", node.Events[0].HandlerKey);
                    Attribute("wrap", wordWrap ? "soft" : "off");
                    if (hasPlaceholder) Attribute("placeholder", placeholder);
                    if (maxLength is int textAreaMaxLength) Attribute("maxlength", textAreaMaxLength.ToString(CultureInfo.InvariantCulture));
                    output.Append('>');
                    if (initialText.StartsWith('\n')) output.Append('\n');
                    output.Append(WebUtility.HtmlEncode(initialText).Replace("\r", "&#13;", StringComparison.Ordinal)).Append("</textarea>");
                    return;
                }
                if (node.Kind is "checkbox" or "textbox" or "slider" || buttonInput) { output.Append(" />"); return; }
                if (node.Kind is "label" or "button" or "splitbutton")
                {
                    CompiledPropertyValue? iconProperty = null;
                    foreach (CompiledPropertyValue? property in node.Properties)
                        if (property?.Key is "icon-png" or "icon-svg")
                        {
                            if (iconProperty is not null) throw new InvalidDataException("A Label or Button cannot repeat or mix icon image properties.");
                            iconProperty = property;
                        }
                    string? iconPayload = null;
                    bool iconIsSvg = false;
                    if (iconProperty is not null)
                    {
                        iconIsSvg = iconProperty.Key == "icon-svg";
                        bool isButton = node.Kind == "button" && IsTag(node.Tag, "button");
                        bool isLabel = node.Kind == "label" && IsTag(node.Tag, "label");
                        if ((!isButton && !isLabel) ||
                            iconProperty.Value is not { Kind: CompiledValueKind.String, Value: string payload } ||
                            node.Content.Count != 1 || node.Content[0] is not CompiledContent.Text { Value: string iconCaption } ||
                            string.IsNullOrWhiteSpace(iconCaption) || !CompiledUiRegistry.IsValidTextBoxText(iconCaption) ||
                            !(iconIsSvg ? CanonicalSvgPayload.IsValid(payload) : CanonicalPngPayload.IsValid(payload)))
                            throw new InvalidDataException("A Label or Button icon requires one supported PNG or SVG and one non-blank plain-text caption.");
                        iconPayload = payload;
                        try
                        {
                            if (iconIsSvg) _ = Gubb.Assets.SvgImage.LoadSvg(Convert.FromBase64String(payload));
                            else _ = CanonicalPngPayload.DecodeImage(payload);
                        }
                        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                        { throw new InvalidDataException($"The Label or Button icon-{(iconIsSvg ? "svg" : "png")} is not supported.", error); }
                    }
                    output.Append('>');
                    if (iconPayload is not null)
                    {
                        output.Append("<img");
                        Attribute("src", (iconIsSvg ? "data:image/svg+xml;base64," : "data:image/png;base64,") + iconPayload);
                        Attribute("alt", "");
                        Attribute("width", "16");
                        Attribute("height", "16");
                        output.Append(" />");
                    }
                    foreach (var text in node.Content.OfType<CompiledContent.Text>()) output.Append(WebUtility.HtmlEncode(text.Value));
                    output.Append("</").Append(tag).Append('>');
                    return;
                }
                bool paragraph = node.Kind == "element" && (IsTag(tag, "p") || IsTag(tag, "span") || IsTag(tag, "pre") || IsTag(tag, "code") ||
                    IsTag(tag, "kbd") || IsTag(tag, "samp") || IsTag(tag, "dt") ||
                    node.Content.OfType<CompiledContent.Text>().Any(text => !HtmlWhitespaceOnly(text.Value)) ||
                    node.Content.OfType<CompiledContent.Node>().Any(child =>
                        IsTag(description.Nodes[child.Index].Tag, "span") || IsTag(description.Nodes[child.Index].Tag, "code") ||
                        IsTag(description.Nodes[child.Index].Tag, "kbd") || IsTag(description.Nodes[child.Index].Tag, "samp") ||
                        IsTag(description.Nodes[child.Index].Tag, "br")));
                if (paragraph)
                {
                    output.Append('>');
                    CompiledContent? firstContent = node.Content.FirstOrDefault(item =>
                        item is CompiledContent.Node || item is CompiledContent.Text text && text.Value.Length != 0);
                    if (IsTag(tag, "pre") && firstContent is CompiledContent.Text leadingText &&
                        leadingText.Value[0] is '\n' or '\r') output.Append("\n");
                    foreach (var item in node.Content)
                    {
                        if (item is CompiledContent.Node child) WriteNode(child.Index, depth + 1, inlineContext: true);
                        else if (item is CompiledContent.Text text) output.Append(WebUtility.HtmlEncode(text.Value));
                    }
                    output.Append("</").Append(tag).Append('>');
                    return;
                }
                output.Append('>');
                int tabViewPageIndex = 0;
                foreach (var item in node.Content)
                    if (item is CompiledContent.Node child)
                    {
                        string? childPageTitle = tabViewTitles is null ? null : tabViewTitles[tabViewPageIndex++];
                        WriteNode(child.Index, depth + 1, inlineContext: true, pageTitle: childPageTitle);
                        if (description.Nodes[child.Index].Properties.FirstOrDefault(property => property.Key == "authored-menu")?.Value.Value is string menuJson)
                            WriteAuthoredMenuPopup(AuthoredMenuModel.Parse(menuJson).Headers.Single());
                    }
                    else if (item is CompiledContent.Text text) output.Append(WebUtility.HtmlEncode(text.Value));
                output.Append("</").Append(tag).Append('>');
            }

            void WriteAuthoredMenuPopup(AuthoredMenuHeader header)
            {
                output.Append("<ul role=\"menu\" aria-labelledby=\"").Append(WebUtility.HtmlEncode(header.Id)).Append('"');
                if (header.PopupLabel is string popupLabel) output.Append(" aria-label=\"").Append(WebUtility.HtmlEncode(popupLabel)).Append('"');
                if (header.PopupHidden) output.Append(" hidden");
                output.Append('>');
                WriteAuthoredMenuItems(header.Items);
                output.Append("</ul>");
            }

            void WriteAuthoredMenuItems(IReadOnlyList<AuthoredMenuItem> items)
            {
                foreach (AuthoredMenuItem item in items)
                {
                    switch (item)
                    {
                        case AuthoredMenuSeparator:
                            output.Append("<li role=\"separator\"></li>");
                            break;
                        case AuthoredMenuAction action:
                            output.Append("<li role=\"none\"><button type=\"button\" role=\"menuitem\" gubb-command=\"")
                                .Append(WebUtility.HtmlEncode(action.CommandKey)).Append("\">")
                                .Append(WebUtility.HtmlEncode(action.Label)).Append("</button></li>");
                            break;
                        case AuthoredMenuSubmenu submenu:
                            output.Append("<li role=\"none\"><button type=\"button\" role=\"menuitem\" aria-haspopup=\"menu\" aria-expanded=\"false\">")
                                .Append(WebUtility.HtmlEncode(submenu.Label)).Append("</button><ul role=\"menu\"");
                            if (submenu.AriaLabel is string submenuLabel) output.Append(" aria-label=\"").Append(WebUtility.HtmlEncode(submenuLabel)).Append('"');
                            if (submenu.Hidden) output.Append(" hidden");
                            output.Append('>');
                            WriteAuthoredMenuItems(submenu.Items);
                            output.Append("</ul></li>");
                            break;
                        default:
                            throw new InvalidDataException("Unknown authored menu item.");
                    }
                }
            }

            void WriteToolBar(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") ||
                    string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary || pageTitle is not null ||
                    node.Properties.Count > 1 || node.Properties.Any(property => property.Key != "overflow-enabled" ||
                        property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool }) ||
                    node.Events.Count != 0 || node.Content.Count > 256 ||
                    node.Content.Any(item => item is not CompiledContent.Node))
                    throw new InvalidDataException("A ToolBar requires a nested div with a non-blank id, no instance boundary, events, or TabView page role, at most one Boolean overflow-enabled property, and at most 256 Button children.");

                var children = node.Content.Cast<CompiledContent.Node>().ToArray();
                if (children.Select(child => child.Index).Distinct().Count() != children.Length ||
                    children.Any(child => (uint)child.Index >= (uint)description.Nodes.Count || child.Index == description.RootNodeIndex ||
                        description.Nodes[child.Index] is not { Kind: "button", Tag: "button" }))
                    throw new InvalidDataException("A ToolBar may contain only distinct ordinary Button child nodes.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (node.Properties.SingleOrDefault(property => property.Key == "overflow-enabled") is { } overflow)
                    Attribute("overflow", ((bool)overflow.Value.Value!).ToString().ToLowerInvariant());
                output.Append('>');
                foreach (var child in children) WriteNode(child.Index, depth + 1, inlineContext: true);
                output.Append("</").Append(tag).Append('>');
            }

            void WriteColourField(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Events.Count != 0 || pageTitle is not null || node.Content.Count != 0)
                    throw new InvalidDataException("A ColourField requires a nested div with a non-blank id, no instance boundary, page placement, events or compiled content.");
                if (node.Properties.Any(property => property is null || property.Key != "text") ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("ColourField supports only one optional text string property.");
                string? text = null;
                if (node.Properties.Count == 1)
                {
                    if (node.Properties[0].Value is not { Kind: CompiledValueKind.String, Value: string value } ||
                        !IsRepresentableListItemText(value))
                        throw new InvalidDataException("ColourField text must be representable single-line TextBox text.");
                    text = value;
                }

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (text is not null) Attribute("text", text);
                output.Append("></").Append(tag).Append('>');
            }

            void WriteGroupBox(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                bool fieldset = IsTag(node.Tag, "fieldset");
                if (index == description.RootNodeIndex || !fieldset && !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Events.Count != 0 || pageTitle is not null)
                    throw new InvalidDataException("A GroupBox requires a nested div or fieldset, a non-blank id, no instance boundary, no events, and cannot be a TabView page.");
                if (node.Properties.Any(property => property is null || property.Key != "caption") ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("GroupBox supports only one optional caption string property.");
                var captionProperties = node.Properties.Where(property => property.Key == "caption").ToArray();
                string? caption = null;
                if (captionProperties.Length == 1)
                {
                    var property = captionProperties[0].Value;
                    if (property.Kind != CompiledValueKind.String || property.Value is not string value)
                        throw new InvalidDataException("GroupBox caption requires a string value.");
                    if (!IsRepresentableGroupBoxCaption(value))
                        throw new InvalidDataException("GroupBox caption cannot be represented faithfully in HTML source.");
                    caption = value;
                }
                if (fieldset && node.Content.Any(item => item is not CompiledContent.Node))
                    throw new InvalidDataException("A fieldset GroupBox can contain only authored child elements.");
                if (!fieldset && node.Content.OfType<CompiledContent.Text>().Any(text => !HtmlWhitespaceOnly(text.Value)))
                    throw new InvalidDataException("A GroupBox cannot contain direct non-whitespace text.");
                if (!fieldset && node.Content.Any(item => item is not (CompiledContent.Text or CompiledContent.Node)))
                    throw new InvalidDataException("A GroupBox can contain only authored child elements and whitespace text.");
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = fieldset ? "fieldset" : AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (fieldset)
                {
                    output.Append('>');
                    if (caption is not null) output.Append("<legend>").Append(WebUtility.HtmlEncode(caption)).Append("</legend>");
                }
                else
                {
                    if (caption is not null) EncodedGroupBoxCaptionAttribute(caption);
                    output.Append('>');
                }
                foreach (var child in node.Content.OfType<CompiledContent.Node>())
                    WriteNode(child.Index, depth + 1, inlineContext: true);
                output.Append("</").Append(tag).Append('>');
            }

            void WriteExpander(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                bool isDetails = IsTag(node.Tag, "details");
                if (index == description.RootNodeIndex || (!isDetails && !IsTag(node.Tag, "div")) || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Events.Count != 0 || pageTitle is not null)
                    throw new InvalidDataException("An Expander requires a nested div or details, a non-blank id, no instance boundary, no events, and cannot be a TabView page.");
                if (node.Properties.Any(property => property is null || property.Key is not ("caption" or "is-expanded")) ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("Expander supports only caption and is-expanded properties, without duplicates.");
                string? caption = null;
                var captionProperties = node.Properties.Where(property => property.Key == "caption").ToArray();
                if (captionProperties.Length == 1)
                {
                    if (captionProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string value })
                        throw new InvalidDataException("Expander caption requires a string value.");
                    if (!IsRepresentableGroupBoxCaption(value))
                        throw new InvalidDataException("Expander caption cannot be represented faithfully in HTML source.");
                    caption = value;
                }
                bool? isExpanded = null;
                var expandedProperties = node.Properties.Where(property => property.Key == "is-expanded").ToArray();
                if (expandedProperties.Length == 1)
                {
                    if (expandedProperties[0].Value is not { Kind: CompiledValueKind.Boolean, Value: bool value })
                        throw new InvalidDataException("Expander is-expanded requires a Boolean value.");
                    isExpanded = value;
                }
                if (isDetails && (caption is null || isExpanded is null))
                    throw new InvalidDataException("A details Expander requires an explicit caption and initial expanded state.");
                if (node.Content.Any(item => item is not CompiledContent.Node))
                    throw new InvalidDataException("An Expander can contain only authored child elements.");
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = isDetails ? "details" : AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (isDetails)
                {
                    if (isExpanded == true) output.Append(" open");
                }
                else
                {
                    if (caption is not null) EncodedGroupBoxCaptionAttribute(caption);
                    if (isExpanded is bool expanded) Attribute("is-expanded", expanded ? "true" : "false");
                }
                output.Append('>');
                if (isDetails)
                    output.Append("<summary>").Append(WebUtility.HtmlEncode(caption)).Append("</summary>");
                foreach (var child in node.Content.OfType<CompiledContent.Node>())
                    WriteNode(child.Index, depth + 1, inlineContext: true);
                output.Append("</").Append(tag).Append('>');
            }

            void WriteToggleButton(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "button") ||
                    string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary || node.Events.Count != 0 || pageTitle is not null)
                    throw new InvalidDataException("A ToggleButton requires a nested button with a non-blank id, no instance boundary, events, or TabView page role.");
                if (node.Properties.Any(property => property is null || property.Key is not ("is-checked" or "is-enabled" or "is-tab-stop")) ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("ToggleButton supports optional Boolean is-checked, is-enabled and is-tab-stop properties.");
                if (node.Content.Count != 1 || node.Content[0] is not CompiledContent.Text { Value: string caption })
                    throw new InvalidDataException("A ToggleButton requires exactly one non-null caption text child.");
                if (!IsRepresentableSelectionChangedHandlerKey(caption) ||
                    !string.Equals(caption, CollapseHtmlWhitespace(caption), StringComparison.Ordinal))
                    throw new InvalidDataException("ToggleButton caption cannot be represented faithfully in HTML source.");
                bool? GetOptionalBoolean(string name)
                {
                    CompiledPropertyValue? property = node.Properties.FirstOrDefault(value => value.Key == name);
                    if (property is null) return null;
                    if (property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool value })
                        throw new InvalidDataException($"ToggleButton {name} requires a Boolean value.");
                    return value;
                }
                bool? isChecked = GetOptionalBoolean("is-checked");
                bool? isEnabled = GetOptionalBoolean("is-enabled");
                bool? isTabStop = GetOptionalBoolean("is-tab-stop");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "button");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (isChecked is bool checkedValue) Attribute("is-checked", checkedValue ? "true" : "false");
                if (isEnabled is false) Attribute("disabled", "");
                if (isTabStop is bool tabStop) Attribute("tabindex", tabStop ? "0" : "-1");
                output.Append('>').Append(WebUtility.HtmlEncode(caption)).Append("</").Append(tag).Append('>');
            }

            void WriteScrollPanel(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Events.Count != 0 || pageTitle is not null)
                    throw new InvalidDataException("A ScrollPanel requires a nested div with a non-blank id, no instance boundary, events or TabView page placement.");
                (double? height, bool horizontalScrollBar) = CompiledUiCodec.ReadScrollPanelProperties(node);
                if (node.Content.Any(item => item is not CompiledContent.Node))
                    throw new InvalidDataException("A ScrollPanel can contain only authored child elements.");
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (height is double fixedViewportHeight)
                    Attribute("viewport-height", fixedViewportHeight.ToString("R", CultureInfo.InvariantCulture));
                if (horizontalScrollBar)
                    Attribute("horizontal-scroll-bar", "true");
                output.Append('>');
                foreach (var child in node.Content.OfType<CompiledContent.Node>())
                    WriteNode(child.Index, depth + 1, inlineContext: true);
                output.Append("</").Append(tag).Append('>');
            }

            void WriteLinkLabel(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (IsTag(node.Tag, "a"))
                    throw new InvalidDataException("The Designer cannot write authored anchors because the compiled LinkLabel does not retain the original href.");
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "span") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || pageTitle is not null || node.Content.Count != 0)
                    throw new InvalidDataException("A LinkLabel requires a nested span with a non-blank id, no instance boundary, no TabView page placement, and no UI content.");
                if (node.Properties.Count != 1 || node.Properties.Any(property => property is not { Key: "text" }))
                    throw new InvalidDataException("A LinkLabel requires exactly one string 'text' property and no other properties.");
                if (node.Properties[0].Value is not { Kind: CompiledValueKind.String, Value: string text } || !IsTextBoxSingleLine(text))
                    throw new InvalidDataException("LinkLabel text must be a well-formed single line without control characters, U+2028, or U+2029.");
                if (node.Events.Count != 1 || node.Events[0] is not { EventKey: "Click", HandlerKey: { } handler } ||
                    string.IsNullOrWhiteSpace(handler) || !IsWellFormedUtf16(handler))
                    throw new InvalidDataException("A LinkLabel requires exactly one Click event with a non-blank, well-formed handler key.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "span");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                Attribute("on-click", handler);
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                output.Append('>').Append(WebUtility.HtmlEncode(text)).Append("</").Append(tag).Append('>');
            }

            void WriteTreeView(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                if (!IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary ||
                    node.Content.Count != 0 || node.Events.Count != 0)
                    throw new InvalidDataException("A TreeView requires a div tag, non-blank id, empty content and events, and no instance boundary.");
                if (node.Properties.Count is < 1 or > 3 || node.Properties.Any(value => value is null ||
                    value.Key is not ("model" or "is-enabled" or "is-tab-stop")) ||
                    node.Properties.Select(value => value.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("TreeView properties must contain one model and at most one of each optional Boolean state.");
                var properties = node.Properties.Where(value => value.Key == "model").ToArray();
                if (properties.Length != 1 || properties[0].Value.Kind != CompiledValueKind.String || properties[0].Value.Value is not string json)
                    throw new InvalidDataException("TreeView model must be exactly one string property.");
                foreach (var stateProperty in node.Properties.Where(value => value.Key is "is-enabled" or "is-tab-stop"))
                    if (stateProperty.Value.Kind != CompiledValueKind.Boolean || stateProperty.Value.Value is not bool)
                        throw new InvalidDataException($"TreeView property '{stateProperty.Key}' must be Boolean.");
                if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException("TreeView model exceeds the compiled String byte limit.");
                TreeViewModel model = ParseTreeViewModel(json);
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (model.Selected is not null) Attribute("selected-node", model.Selected);
                if (node.Properties.FirstOrDefault(value => value.Key == "is-enabled") is { } isEnabledProperty)
                    Attribute("is-enabled", (bool)isEnabledProperty.Value.Value! ? "true" : "false");
                if (node.Properties.FirstOrDefault(value => value.Key == "is-tab-stop") is { } isTabStopProperty)
                    Attribute("is-tab-stop", (bool)isTabStopProperty.Value.Value! ? "true" : "false");
                output.Append('>');
                foreach (TreeViewNode entry in model.Nodes) WriteEntry(entry, depth + 1);
                output.Append("</").Append(tag).Append('>');

                void WriteEntry(TreeViewNode entry, int entryDepth)
                {
                    output.AppendLine();
                    output.Append(' ', entryDepth * 2).Append("<div gubb-tree-node=\"").Append(WebUtility.HtmlEncode(entry.Key))
                        .Append("\" gubb-text=\"").Append(WebUtility.HtmlEncode(entry.Text)).Append('"');
                    if (entry.Expanded) output.Append(" gubb-expanded=\"true\"");
                    output.Append('>');
                    foreach (TreeViewNode child in entry.Children) WriteEntry(child, entryDepth + 1);
                    if (entry.Children.Length != 0) output.AppendLine().Append(' ', entryDepth * 2);
                    output.Append("</div>");
                }
            }

            void WriteListBox(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "ul") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0 || pageTitle is not null)
                    throw new InvalidDataException("A ListBox requires a nested ul with a non-blank id, no instance boundary, content, events or TabView page marker.");
                if (node.Properties.Count is < 1 or > 5 || node.Properties.Any(property => property is null ||
                    property.Key is not ("model" or "is-enabled" or "is-tab-stop" or "item-template" or "item-text")) ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("ListBox properties must contain one model and at most one of each optional Boolean state.");
                var modelProperties = node.Properties.Where(property => property.Key == "model").ToArray();
                if (modelProperties.Length != 1 || modelProperties[0].Value.Kind != CompiledValueKind.String || modelProperties[0].Value.Value is not string json)
                    throw new InvalidDataException("ListBox model must be exactly one string property.");
                foreach (var stateProperty in node.Properties.Where(property => property.Key is "is-enabled" or "is-tab-stop"))
                    if (stateProperty.Value.Kind != CompiledValueKind.Boolean || stateProperty.Value.Value is not bool)
                        throw new InvalidDataException($"ListBox property '{stateProperty.Key}' must be Boolean.");
                var templateProperties = node.Properties.Where(property => property.Key == "item-template").ToArray();
                var textProperties = node.Properties.Where(property => property.Key == "item-text").ToArray();
                if (templateProperties.Length != textProperties.Length)
                    throw new InvalidDataException("ListBox item-template and item-text properties must be supplied together.");
                if (templateProperties.Length == 1)
                {
                    if (templateProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string templateKey } ||
                        !CompiledComponentRegistration.IsValidKey(templateKey) ||
                        textProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string textField } ||
                        !CompiledUiCodec.IsValidTemplateFieldName(textField))
                        throw new InvalidDataException("ListBox item-template and item-text must contain a valid template key and field name.");
                }
                if (!IsWellFormedUtf16(json))
                    throw new InvalidDataException("ListBox model must contain well-formed UTF-16.");
                if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException("ListBox model exceeds the compiled String byte limit.");
                ListBoxModel model = ParseListBoxModel(json);
                if (templateProperties.Length == 1 && (model.Items.Length != 0 || model.SelectedIndex is not null))
                    throw new InvalidDataException("A ListBox with an item template must have an empty model.");
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "ul");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                if (templateProperties.Length == 1)
                {
                    Attribute("item-template", (string)templateProperties[0].Value.Value!);
                    Attribute("item-text", (string)textProperties[0].Value.Value!);
                }
                if (model.SelectedIndex is int selectedIndex)
                    Attribute("selected-index", selectedIndex.ToString(CultureInfo.InvariantCulture));
                if (node.Properties.FirstOrDefault(property => property.Key == "is-enabled") is { } isEnabledProperty)
                    Attribute("is-enabled", (bool)isEnabledProperty.Value.Value! ? "true" : "false");
                if (node.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is { } isTabStopProperty)
                    Attribute("is-tab-stop", (bool)isTabStopProperty.Value.Value! ? "true" : "false");
                output.Append('>');
                foreach (string item in model.Items)
                {
                    output.AppendLine();
                    output.Append(' ', (depth + 1) * 2).Append("<li>").Append(WebUtility.HtmlEncode(item)).Append("</li>");
                }
                if (model.Items.Length != 0) output.AppendLine().Append(indent);
                output.Append("</").Append(tag).Append('>');
            }

            void WriteModelLeaf(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                bool domain = node.Kind == "domainupdown";
                string kindName = domain ? "DomainUpDown" : "BarChart";
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary ||
                    node.Content.Count != 0 || node.Events.Count != 0 || pageTitle is not null || node.Properties.Count != 1 ||
                    node.Properties[0] is not { Key: "model", Value: { Kind: CompiledValueKind.String, Value: string json } } || !IsWellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException($"A compiled {kindName} requires a nested div, id, one model string, and no content, events or instance boundary.");
                string canonical;
                try
                {
                    canonical = domain
                        ? DomainUpDownCompiledModel.Parse(json).ToCanonicalJson()
                        : BarChartCompiledModel.Parse(json).ToCanonicalJson();
                }
                catch (InvalidDataException error)
                { throw new InvalidDataException($"The compiled {kindName} model for '{node.Id}' is invalid.", error); }
                if (Encoding.UTF8.GetByteCount(canonical) > 1024 * 1024) throw new InvalidDataException($"{kindName} model for '{node.Id}' exceeds the compiled String byte limit.");
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                EncodedAttribute("model", canonical);
                output.Append("></").Append(tag).Append('>');
            }

            void WriteDataStatusLeaf(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                bool propertyGrid = node.Kind == "propertygrid", dataGrid = node.Kind == "datagrid", richText = node.Kind == "richtextview";
                string kindName = propertyGrid ? "PropertyGrid" : dataGrid ? "DataGrid" : richText ? "RichTextView" : "StatusBar";

                string hostTag = node.Kind == "statusbar" ? "footer" : "div";
                string tag = AuthoredTag(node, hostTag);
                if (index == description.RootNodeIndex || !IsTag(node.Tag, hostTag) || string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary ||
                    node.Content.Count != 0 || node.Events.Count != 0 || pageTitle is not null || node.Properties.Count != 1 ||
                    node.Properties[0] is not { Key: "model", Value: { Kind: CompiledValueKind.String, Value: string json } } ||
                    !IsWellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException($"A compiled {kindName} requires a nested {tag}, id, one model string, and no content, events or instance boundary.");
                void Emit(string canonical)
                {
                    if (Encoding.UTF8.GetByteCount(canonical) > 1024 * 1024)
                        throw new InvalidDataException(dataGrid
                            ? $"{kindName} model exceeds the compiled String byte limit."
                            : $"{kindName} model for '{node.Id}' exceeds the compiled String byte limit.");
                    string indent = new(' ', depth * 2);
                    if (!inlineContext) output.Append(indent);
                    output.Append('<').Append(tag);
                    Attribute("id", node.Id);
                    if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                    if (inlineStyleOverrideIndex == index)
                    {
                        if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                    }
                    else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));

                    EncodedAttribute("model", canonical);
                    output.Append("></").Append(tag).Append('>');
                }
                string canonical;
                if (dataGrid)
                {
                    try { canonical = DataGridCompiledModel.Parse(json).ToCanonicalJson(); }
                    catch (InvalidDataException error)
                    { throw new InvalidDataException($"The compiled DataGrid model for '{node.Id}' is invalid.", error); }
                    Emit(canonical);
                    return;
                }
                try
                {
                    canonical = propertyGrid ? PropertyGridCompiledModel.Parse(json).ToCanonicalJson()
                        : richText ? RichTextViewCompiledModel.Parse(json).ToCanonicalJson()
                        : StatusBarCompiledModel.Parse(json).ToCanonicalJson();
                }
                catch (InvalidDataException error)
                { throw new InvalidDataException($"The compiled {kindName} model for '{node.Id}' is invalid.", error); }
                Emit(canonical);
            }

            void WriteListView(CompiledNodeDefinition node, int index, int depth, bool inlineContext, string? pageTitle)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0 || pageTitle is not null)
                    throw new InvalidDataException("A ListView requires a nested div with a non-blank id, no instance boundary, content, events or TabView page marker.");
                if (node.Properties.Any(property => property is not { Key: "model" } and not
                    { Key: "is-enabled" or "is-tab-stop", Value: { Kind: CompiledValueKind.Boolean, Value: bool } }) ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("A ListView accepts one model and at most one value for each optional Boolean property.");
                if (node.Properties.FirstOrDefault(property => property.Key == "model")?.Value is not
                    { Kind: CompiledValueKind.String, Value: string json })
                    throw new InvalidDataException("A ListView requires exactly one string 'model' property.");
                if (!IsWellFormedUtf16(json))
                    throw new InvalidDataException("ListView model must contain well-formed UTF-16.");
                if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException("ListView model exceeds the compiled String byte limit.");
                ListViewModel model = ParseListViewModel(json);
                string canonicalModel = JsonSerializer.Serialize(model, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                if (Encoding.UTF8.GetByteCount(canonicalModel) > 1024 * 1024)
                    throw new InvalidDataException("ListView model exceeds the compiled String byte limit.");
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                EncodedAttribute("model", canonicalModel);
                if (node.Properties.FirstOrDefault(property => property.Key == "is-enabled")?.Value.Value is bool isEnabled)
                    Attribute("is-enabled", isEnabled ? "true" : "false");
                if (node.Properties.FirstOrDefault(property => property.Key == "is-tab-stop")?.Value.Value is bool isTabStop)
                    Attribute("is-tab-stop", isTabStop ? "true" : "false");
                output.Append("></").Append(tag).Append('>');
            }

            static ListViewModel ParseListViewModel(string json)
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(json);
                    JsonElement root = document.RootElement;
                    RequireFields(root, "columns", "rows", "selectedIndex");
                    JsonElement columnsElement = root.GetProperty("columns");
                    JsonElement rowsElement = root.GetProperty("rows");
                    if (columnsElement.ValueKind != JsonValueKind.Array || columnsElement.GetArrayLength() is < 1 or > 32)
                        throw new InvalidDataException("ListView model columns must contain 1 through 32 entries.");
                    var columns = new List<ListViewColumn>();
                    double totalWidth = 0;
                    foreach (JsonElement item in columnsElement.EnumerateArray())
                    {
                        RequireFields(item, "caption", "width");
                        string caption = RequiredString(item.GetProperty("caption"), "ListView column caption");
                        JsonElement widthElement = item.GetProperty("width");
                        if (widthElement.ValueKind != JsonValueKind.Number || !widthElement.TryGetDouble(out double width) || !double.IsFinite(width) || width <= 0)
                            throw new InvalidDataException("ListView column width must be a finite positive number.");
                        totalWidth += width;
                        if (!double.IsFinite(totalWidth)) throw new InvalidDataException("ListView column widths must have a finite sum.");
                        if (!IsTextBoxSingleLine(caption))
                            throw new InvalidDataException("ListView column captions must be well-formed single-line text without control characters, U+2028 or U+2029.");
                        columns.Add(new(caption, width));
                    }
                    if (rowsElement.ValueKind != JsonValueKind.Array || rowsElement.GetArrayLength() > 256)
                        throw new InvalidDataException("ListView model rows must contain at most 256 entries.");
                    var rows = new List<string[]>();
                    foreach (JsonElement row in rowsElement.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != columns.Count)
                            throw new InvalidDataException("Each ListView row must contain exactly one string cell per column.");
                        var cells = new string[columns.Count];
                        int cellIndex = 0;
                        foreach (JsonElement cell in row.EnumerateArray())
                        {
                            string value = RequiredString(cell, "ListView cell");
                            if (!IsTextBoxSingleLine(value))
                                throw new InvalidDataException("ListView cells must be well-formed single-line text without control characters, U+2028 or U+2029.");
                            cells[cellIndex++] = value;
                        }
                        rows.Add(cells);
                    }
                    JsonElement selectedElement = root.GetProperty("selectedIndex");
                    int? selectedIndex = selectedElement.ValueKind switch
                    {
                        JsonValueKind.Null => null,
                        JsonValueKind.Number when selectedElement.TryGetInt32(out int value) => value,
                        _ => throw new InvalidDataException("ListView selectedIndex must be null or an integer row index.")
                    };
                    if ((rows.Count == 0 && selectedIndex is not null) ||
                        (selectedIndex is int selected && (uint)selected >= (uint)rows.Count))
                        throw new InvalidDataException("ListView selectedIndex must be null for empty rows or identify an existing row.");
                    return new(columns.ToArray(), rows.ToArray(), selectedIndex);
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException)
                {
                    throw new InvalidDataException("ListView model is not valid JSON.", error);
                }

                static void RequireFields(JsonElement element, params string[] names)
                {
                    if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ListView model fields must be JSON objects.");
                    var expected = names.ToHashSet(StringComparer.Ordinal);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonProperty property in element.EnumerateObject())
                        if (!expected.Contains(property.Name) || !seen.Add(property.Name))
                            throw new InvalidDataException($"ListView model contains an unknown or duplicate field '{property.Name}'.");
                    if (!seen.SetEquals(expected)) throw new InvalidDataException("ListView model is missing required fields.");
                }

                static string RequiredString(JsonElement element, string label) => element.ValueKind == JsonValueKind.String &&
                    element.GetString() is string value ? value : throw new InvalidDataException($"{label} must be a string.");
            }

            static ListBoxModel ParseListBoxModel(string json)
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(json);
                    JsonElement root = document.RootElement;
                    RequireFields(root, "items", "selectedIndex");
                    JsonElement itemsElement = root.GetProperty("items");
                    if (itemsElement.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException("ListBox model items must be an array.");
                    var items = new List<string>();
                    foreach (JsonElement item in itemsElement.EnumerateArray())
                    {
                        if (items.Count == 256) throw new InvalidDataException("A ListBox model cannot exceed 256 items.");
                        if (item.ValueKind != JsonValueKind.String || item.GetString() is not string text || !IsRepresentableListItemText(text))
                            throw new InvalidDataException("ListBox item text must be well-formed single-line text without control characters, noncharacters, U+2028 or U+2029.");
                        items.Add(text);
                    }
                    JsonElement selectedElement = root.GetProperty("selectedIndex");
                    int? selectedIndex = selectedElement.ValueKind switch
                    {
                        JsonValueKind.Null => null,
                        JsonValueKind.Number when selectedElement.TryGetInt32(out int value) => value,
                        _ => throw new InvalidDataException("ListBox selectedIndex must be null or an integer index.")
                    };
                    if (selectedIndex is int selected && (uint)selected >= (uint)items.Count)
                        throw new InvalidDataException("ListBox selectedIndex must identify an existing item.");
                    return new(items.ToArray(), selectedIndex);
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException)
                {
                    throw new InvalidDataException("ListBox model is not valid JSON.", error);
                }

                static void RequireFields(JsonElement element, params string[] names)
                {
                    if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ListBox model must be a JSON object.");
                    var expected = names.ToHashSet(StringComparer.Ordinal);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonProperty property in element.EnumerateObject())
                        if (!expected.Contains(property.Name) || !seen.Add(property.Name))
                            throw new InvalidDataException($"ListBox model contains an unknown or duplicate field '{property.Name}'.");
                    if (!seen.SetEquals(expected)) throw new InvalidDataException("ListBox model is missing required fields.");
                }
            }

            void WriteComboBox(CompiledNodeDefinition node, int index, int depth, bool inlineContext, ComboBoxModel model)
            {
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                Attribute("text", model.Text);
                if (model.SuggestionsEnabled) Attribute("suggestions", "true");
                if (model.ValueChangedHandlerKey is string handlerKey) EncodedValueChangedAttribute(handlerKey);
                output.Append('>');
                foreach (string item in model.Items)
                    output.Append("<option>").Append(WebUtility.HtmlEncode(item)).Append("</option>");
                output.Append("</").Append(tag).Append('>');
            }

            static ComboBoxModel ParseComboBoxModel(CompiledNodeDefinition node, int index, CompiledUiDescription description)
            {
                if (!IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) || index == description.RootNodeIndex ||
                    node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count > 1 || node.Events.Any(binding => binding is null ||
                        !string.Equals(binding.EventKey, "ValueChanged", StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableSelectionChangedHandlerKey(binding.HandlerKey)))
                    throw new InvalidDataException("A ComboBox requires a nested div with a non-blank id, empty content, no instance boundary, and at most one representable ValueChanged handler.");
                if (node.Properties.Count != 1 || node.Properties[0] is not { Key: "model", Value.Kind: CompiledValueKind.String, Value.Value: string json })
                    throw new InvalidDataException("ComboBox requires exactly one string model property.");
                if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException("ComboBox model exceeds the compiled String byte limit.");
                try
                {
                    var parsed = Gubb.Controls.ComboBox.ParseCompiledSourceModel(json);
                    string[] items = parsed.Items.Select(raw =>
                    {
                        if (!IsWellFormedUtf16(raw))
                            throw new InvalidDataException("ComboBox items must contain well-formed strings.");
                        if (raw.Contains('\r'))
                            throw new InvalidDataException("ComboBox item text containing CR cannot be represented by the current HTML source parser.");
                        if (!IsTextBoxSingleLine(CollapseHtmlWhitespace(raw)))
                            throw new InvalidDataException("ComboBox item captions must be well-formed single-line text.");
                        return raw;
                    }).ToArray();
                    if (!IsTextBoxSingleLine(parsed.Text))
                        throw new InvalidDataException("ComboBox initial text must be well-formed single-line text.");
                    return new(items, parsed.Text, parsed.SuggestionsEnabled, node.Events.Count == 0 ? null : node.Events[0].HandlerKey);
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException)
                {
                    throw new InvalidDataException("ComboBox model is not valid JSON.", error);
                }

            }

            void WriteNumericUpDown(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                if (!IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary ||
                    node.Content.Count != 0 || node.Events.Count > 1 || node.Events.Any(binding => binding is null ||
                        !string.Equals(binding.EventKey, "ValueChanged", StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableSelectionChangedHandlerKey(binding.HandlerKey)) ||
                    node.Properties.Count is < 4 or > 6)
                    throw new InvalidDataException("A NumericUpDown requires a nested div, an id, four decimal properties, at most two Boolean properties, no content or instance boundary, and at most one representable ValueChanged handler.");
                decimal GetDecimal(string name)
                {
                    var properties = node.Properties.Where(value => value.Key == name).ToArray();
                    if (properties.Length != 1 || properties[0].Value.Kind != CompiledValueKind.Decimal || properties[0].Value.Value is not decimal decimalValue)
                        throw new InvalidDataException($"NumericUpDown property '{name}' must be one decimal value.");
                    return decimalValue;
                }
                decimal value = GetDecimal("value"), minimum = GetDecimal("minimum"), maximum = GetDecimal("maximum"), increment = GetDecimal("increment");
                if (minimum > maximum || value < minimum || value > maximum || increment <= 0)
                    throw new InvalidDataException("NumericUpDown bounds must be ordered, value must be in range, and increment must be positive.");
                if (node.Properties.Any(property => property.Key is not ("value" or "minimum" or "maximum" or "increment" or "is-enabled" or "is-tab-stop")))
                    throw new InvalidDataException("A NumericUpDown contains an unsupported property.");
                bool? isEnabled = GetOptionalBoolean("is-enabled");
                bool? isTabStop = GetOptionalBoolean("is-tab-stop");
                bool? GetOptionalBoolean(string name)
                {
                    var matches = node.Properties.Where(property => property.Key == name).ToArray();
                    if (matches.Length > 1 || matches.Length == 1 && (matches[0].Value.Kind != CompiledValueKind.Boolean || matches[0].Value.Value is not bool))
                        throw new InvalidDataException($"NumericUpDown property '{name}' must be one optional Boolean value.");
                    return matches.Length == 0 ? null : (bool)matches[0].Value.Value!;
                }
                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0) Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
                Attribute("value", FormatDecimal(value));
                Attribute("minimum", FormatDecimal(minimum));
                Attribute("maximum", FormatDecimal(maximum));
                Attribute("increment", FormatDecimal(increment));
                if (isEnabled is bool enabled) Attribute("is-enabled", enabled ? "true" : "false");
                if (isTabStop is bool tabStop) Attribute("is-tab-stop", tabStop ? "true" : "false");
                if (node.Events.Count == 1) EncodedValueChangedAttribute(node.Events[0].HandlerKey);
                output.Append("></").Append(tag).Append('>');
            }

            void WriteTimePicker(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                if (!IsValidAuthoredPickerShape(node, index) ||
                    !CompiledUiCodec.TryReadTimePicker(node, out TimeOnly selectedTime, out bool masked,
                        out TimePickerPrecision precision, out bool precisionAuthored))
                    throw new InvalidDataException("A TimePicker requires a nested div, a non-blank id, a canonical selected-time string, and optional masked mode and seconds/minutes precision, with no authored content, events or instance boundary.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                Attribute("selected-time", selectedTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                if (masked) Attribute("picker-mode", "masked");
                if (precisionAuthored) Attribute("time-precision", precision == TimePickerPrecision.Minutes ? "minutes" : "seconds");
                output.Append("></").Append(tag).Append('>');
            }

            void WriteColourPicker(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                if (!IsValidAuthoredPickerShape(node, index) || node.Properties.Count != 1 ||
                    node.Properties[0] is not { Key: "selected-colour", Value.Kind: CompiledValueKind.RgbColor, Value.Value: RgbColor selectedColour })
                    throw new InvalidDataException("A ColourPicker requires a nested div, a non-blank id, one selected-colour RGB value, and no authored content, events or instance boundary.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                Attribute("selected-colour", FormatColour(selectedColour));
                output.Append("></").Append(tag).Append('>');
            }

            void WriteDatePicker(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                bool masked = node.Properties.Any(property => property.Key == "picker-mode");
                if (!IsValidAuthoredPickerShape(node, index) ||
                    !CompiledUiCodec.HasOnlySelectedValueAndOptionalMask(node, "selected-date", out string selectedDate) ||
                    !CompiledUiCodec.TryParseCanonicalDate(selectedDate, out _))
                    throw new InvalidDataException("A DatePicker requires a nested div, a non-blank id, one canonical selected-date string, and at most a masked picker mode, with no authored content, events or instance boundary.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                Attribute("selected-date", selectedDate);
                if (masked) Attribute("picker-mode", "masked");
                output.Append("></").Append(tag).Append('>');
            }

            void WriteRadioButton(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "input") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0 ||
                    TryGetSelectedTabViewPage(description, index, out _, out _, out _))
                    throw new InvalidDataException("A RadioButton requires a nested input with a non-blank id, no content, events or instance boundary, and cannot be a TabView page.");
                if (node.Properties.Any(property => property is null || property.Key is not ("group-key" or "is-checked" or "is-enabled" or "is-tab-stop" or "autofocus")) ||
                    node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                    throw new InvalidDataException("RadioButton supports one required group-key and optional is-checked, is-enabled and is-tab-stop Boolean properties.");

                var groupProperties = node.Properties.Where(property => property.Key == "group-key").ToArray();
                var checkedProperties = node.Properties.Where(property => property.Key == "is-checked").ToArray();
                var enabledProperties = node.Properties.Where(property => property.Key == "is-enabled").ToArray();
                var tabStopProperties = node.Properties.Where(property => property.Key == "is-tab-stop").ToArray();
                var autofocusProperties = node.Properties.Where(property => property.Key == "autofocus").ToArray();
                if (autofocusProperties.Length > 1 || autofocusProperties.Length == 1 &&
                    (autofocusProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string marker } ||
                     !string.Equals(marker, "autofocus", StringComparison.Ordinal)))
                    throw new InvalidDataException("RadioButton autofocus must be one canonical marker.");
                if (groupProperties.Length != 1 || groupProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string groupKey } ||
                    string.IsNullOrWhiteSpace(groupKey) || !IsRepresentableSelectionChangedHandlerKey(groupKey))
                    throw new InvalidDataException("RadioButton requires a non-blank, representable group-key string.");

                bool checkedState = false;
                if (checkedProperties.Length == 1)
                {
                    if (checkedProperties[0].Value is not { Kind: CompiledValueKind.Boolean, Value: bool value })
                        throw new InvalidDataException("RadioButton is-checked must be Boolean.");
                    checkedState = value;
                }
                bool? isEnabled = null;
                if (enabledProperties.Length == 1)
                {
                    if (enabledProperties[0].Value is not { Kind: CompiledValueKind.Boolean, Value: bool value })
                        throw new InvalidDataException("RadioButton is-enabled must be Boolean.");
                    isEnabled = value;
                }
                bool? isTabStop = null;
                if (tabStopProperties.Length == 1)
                {
                    if (tabStopProperties[0].Value is not { Kind: CompiledValueKind.Boolean, Value: bool value })
                        throw new InvalidDataException("RadioButton is-tab-stop must be Boolean.");
                    isTabStop = value;
                }

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                output.Append("<input");
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                Attribute("type", "radio");
                EncodedRadioGroupAttribute(groupKey);
                if (autofocusProperties.Length == 1) Attribute("autofocus", "");
                if (checkedState) Attribute("checked", "");
                if (isEnabled is false) Attribute("disabled", "");
                if (isTabStop is bool tabStop) Attribute("tabindex", tabStop ? "0" : "-1");
                output.Append(" />");
            }

            void WriteCalendar(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0 ||
                    TryGetSelectedTabViewPage(description, index, out _, out _, out _) || node.Properties.Count != 1 ||
                    node.Properties[0] is not { Key: "model", Value: { Kind: CompiledValueKind.String, Value: string json } } ||
                    !IsWellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                    throw new InvalidDataException("A Calendar requires a nested div, id, one model string, and no content, events or instance boundary.");

                string canonical;
                try
                {
                    using JsonDocument document = JsonDocument.Parse(json);
                    JsonElement root = document.RootElement;
                    RequireModelFields(root, "displayMonth", "selectedDate");
                    JsonElement monthElement = root.GetProperty("displayMonth");
                    JsonElement selectedElement = root.GetProperty("selectedDate");
                    if (monthElement.ValueKind != JsonValueKind.String || selectedElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                        throw new InvalidDataException("Calendar displayMonth must be a string and selectedDate must be a string or null.");
                    string displayMonth = monthElement.GetString()!;
                    string? selectedDate = selectedElement.ValueKind == JsonValueKind.Null ? null : selectedElement.GetString();
                    if (!IsCanonicalPickerDate(displayMonth) || !displayMonth.EndsWith("-01", StringComparison.Ordinal) ||
                        selectedDate is not null && !IsCanonicalPickerDate(selectedDate))
                        throw new InvalidDataException("Calendar dates must use canonical ASCII yyyy-MM-dd; displayMonth must be the first day of its month.");
                    canonical = JsonSerializer.Serialize(new CalendarModel(displayMonth, selectedDate),
                        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException)
                { throw new InvalidDataException("Calendar model is not valid JSON.", error); }
                if (Encoding.UTF8.GetByteCount(canonical) > 1024 * 1024)
                    throw new InvalidDataException("Calendar model exceeds the compiled String byte limit.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                EncodedAttribute("model", canonical);
                output.Append("></").Append(tag).Append('>');
            }

            void WriteFileBrowser(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                bool directSplitPane = ParentOf(description, index) is int parentIndex &&
                    description.Nodes[parentIndex].Kind == "splitcontainer";
                if (index == description.RootNodeIndex || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Properties.Count != 0 || node.Content.Count != 0 || node.Events.Count != 0 ||
                    TryGetSelectedTabViewPage(description, index, out _, out _, out _) || directSplitPane)
                    throw new InvalidDataException("A FileBrowser requires a nested div with a non-blank id, no properties, content, events or instance boundary, and cannot occupy a direct special slot.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                string tag = AuthoredTag(node, "div");
                output.Append('<').Append(tag);
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                output.Append("></").Append(tag).Append('>');
            }

            void WriteImage(CompiledNodeDefinition node, int index, int depth, bool inlineContext)
            {
                CompiledPropertyValue[] payloadProperties = node.Properties.Where(property => property.Key == "png-base64").ToArray();
                CompiledPropertyValue[] altProperties = node.Properties.Where(property => property.Key == "alt").ToArray();
                bool hasValidAlt = altProperties.Length == 1 &&
                    altProperties[0].Value is { Kind: CompiledValueKind.String, Value: string };
                if (index == description.RootNodeIndex || node.Tag != "img" || string.IsNullOrWhiteSpace(node.Id) ||
                    node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0 ||
                    TryGetSelectedTabViewPage(description, index, out _, out _, out _) ||
                    payloadProperties.Length != 1 || altProperties.Length > 1 || altProperties.Length == 1 && !hasValidAlt ||
                    node.Properties.Count != payloadProperties.Length + altProperties.Length ||
                    payloadProperties[0].Value is not { Kind: CompiledValueKind.String, Value: string payload } ||
                    !IsCanonicalPngPayload(payload))
                    throw new InvalidDataException("An Image requires a nested img, non-blank id, one canonical png-base64 String, optional String alt text, and no content, events or instance boundary.");

                string indent = new(' ', depth * 2);
                if (!inlineContext) output.Append(indent);
                output.Append("<img");
                Attribute("id", node.Id);
                if (node.Classes.Count != 0) Attribute("class", string.Join(" ", node.Classes));
                WritePickerStyle(node, index);
                if (altProperties.Length == 1) Attribute("alt", (string)altProperties[0].Value.Value!);
                Attribute("src", "data:image/png;base64," + payload);
                output.Append(" />");
            }

            static bool IsCanonicalPngPayload(string payload)
            {
                if (payload.Length is 0 or > 1_048_576 || payload.Length % 4 != 0) return false;
                try
                {
                    byte[] bytes = Convert.FromBase64String(payload);
                    return bytes.Length is > 0 and <= 786_432 && Convert.ToBase64String(bytes) == payload;
                }
                catch (FormatException) { return false; }
            }

            bool IsValidAuthoredPickerShape(CompiledNodeDefinition node, int index) =>
                index != description.RootNodeIndex && IsTag(node.Tag, "div") && !string.IsNullOrWhiteSpace(node.Id) &&
                !node.IsInstanceBoundary && node.Content.Count == 0 && node.Events.Count == 0 &&
                !TryGetSelectedTabViewPage(description, index, out _, out _, out _);

            void WritePickerStyle(CompiledNodeDefinition node, int index)
            {
                if (inlineStyleOverrideIndex == index)
                {
                    if (!string.IsNullOrWhiteSpace(inlineStyleOverride)) Attribute("style", inlineStyleOverride);
                }
                else if (node.InlineStyle.Count != 0)
                    Attribute("style", string.Join("; ", node.InlineStyle.Select(Declaration)));
            }

            static bool IsCanonicalPickerDate(string value) => CompiledUiCodec.TryParseCanonicalDate(value, out _);

            static string FormatDecimal(decimal value)
            {
                if (value == 0m) return "0";
                string text = value.ToString(CultureInfo.InvariantCulture);
                int point = text.IndexOf('.');
                if (point >= 0) text = text.TrimEnd('0').TrimEnd('.');
                return text;
            }

            static TreeViewModel ParseTreeViewModel(string json)
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(json);
                    JsonElement root = document.RootElement;
                    RequireFields(root, "nodes", "selected");
                    if (root.GetProperty("nodes").ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException("TreeView model nodes must be an array.");
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    int count = 0;
                    TreeViewNode[] nodes = ReadEntries(root.GetProperty("nodes"), 1);
                    JsonElement selectedElement = root.GetProperty("selected");
                    string? selected = selectedElement.ValueKind switch
                    {
                        JsonValueKind.Null => null,
                        JsonValueKind.String => selectedElement.GetString(),
                        _ => throw new InvalidDataException("TreeView selected must be a string or null.")
                    };
                    if (selected is not null && (!ValidKey(selected) || !keys.Contains(selected)))
                        throw new InvalidDataException("TreeView selected must name an existing node key.");
                    return new(nodes, selected);

                    TreeViewNode[] ReadEntries(JsonElement entries, int level)
                    {
                        if (level > 16 && entries.GetArrayLength() != 0)
                            throw new InvalidDataException("A TreeView model cannot exceed 16 levels.");
                        var result = new List<TreeViewNode>();
                        foreach (JsonElement entry in entries.EnumerateArray())
                        {
                            if (++count > 256) throw new InvalidDataException("A TreeView model cannot exceed 256 entries.");
                            RequireFields(entry, "key", "text", "expanded", "children");
                            string key = RequiredString(entry.GetProperty("key"), "TreeView node key");
                            string text = RequiredString(entry.GetProperty("text"), "TreeView node text");
                            JsonElement expandedElement = entry.GetProperty("expanded");
                            JsonElement childrenElement = entry.GetProperty("children");
                            if (!ValidKey(key)) throw new InvalidDataException("TreeView node keys must be non-blank, well-formed single-line text.");
                            if (!IsTextBoxSingleLine(text)) throw new InvalidDataException("TreeView node text must be well-formed single-line text without control characters, U+2028, or U+2029.");
                            if (!keys.Add(key)) throw new InvalidDataException($"Duplicate TreeView node key '{key}'.");
                            if (expandedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                                throw new InvalidDataException("TreeView node expanded must be a Boolean.");
                            if (childrenElement.ValueKind != JsonValueKind.Array)
                                throw new InvalidDataException("TreeView node children must be an array.");
                            TreeViewNode[] children = ReadEntries(childrenElement, level + 1);
                            result.Add(new(key, text, expandedElement.GetBoolean(), children));
                        }
                        return result.ToArray();
                    }
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException)
                {
                    throw new InvalidDataException("TreeView model is not valid JSON.", error);
                }

                static void RequireFields(JsonElement element, params string[] names)
                {
                    if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("TreeView model fields must be JSON objects.");
                    var expected = names.ToHashSet(StringComparer.Ordinal);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonProperty property in element.EnumerateObject())
                        if (!expected.Contains(property.Name) || !seen.Add(property.Name))
                            throw new InvalidDataException($"TreeView model contains an unknown or duplicate field '{property.Name}'.");
                    if (!seen.SetEquals(expected)) throw new InvalidDataException("TreeView model is missing required fields.");
                }

                static string RequiredString(JsonElement element, string label) => element.ValueKind == JsonValueKind.String
                    ? element.GetString()! : throw new InvalidDataException($"{label} must be a string.");

                static bool ValidKey(string value) => !string.IsNullOrWhiteSpace(value) && IsTextBoxSingleLine(value);
            }
            static void ValidateScrollReferences(CompiledUiDescription description)
            {
                var scopeByNode = new int[description.Nodes.Count];
                var visited = new HashSet<int>();
                void Assign(int index, int scope)
                {
                    if ((uint)index >= (uint)description.Nodes.Count || !visited.Add(index))
                        throw new InvalidDataException("The compiled authored tree is invalid while validating ScrollBar references.");
                    scopeByNode[index] = scope;
                    foreach (CompiledContent.Node child in description.Nodes[index].Content.OfType<CompiledContent.Node>())
                    {
                        if ((uint)child.Index >= (uint)description.Nodes.Count)
                            throw new InvalidDataException("A compiled child index is invalid while validating ScrollBar references.");
                        Assign(child.Index, description.Nodes[child.Index].IsInstanceBoundary ? child.Index : scope);
                    }
                }
                if ((uint)description.RootNodeIndex >= (uint)description.Nodes.Count)
                    throw new InvalidDataException("The compiled authored root is invalid while validating ScrollBar references.");
                Assign(description.RootNodeIndex, description.RootNodeIndex);
                bool IsDirectTabViewPage(int index) => description.Nodes.Any(parent => parent.Kind == "tabview" &&
                    parent.Content.OfType<CompiledContent.Node>().Any(child => child.Index == index));
                for (int i = 0; i < description.Nodes.Count; i++)
                {
                    CompiledNodeDefinition node = description.Nodes[i];
                    if (node.Kind == "scrollviewport" && (i == description.RootNodeIndex || IsDirectTabViewPage(i) || node.IsInstanceBoundary || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) ||
                        node.Properties.Count != 0 || node.Events.Count != 0 || node.Content.Count != 1 || node.Content[0] is not CompiledContent.Node))
                        throw new InvalidDataException("A ScrollViewport requires exactly one authored element child and no properties, events, or instance boundary.");
                    if (node.Kind != "scrollbar") continue;
                    CompiledPropertyValue[] targets = node.Properties.Where(property => property?.Key == "viewport-id").ToArray();
                    CompiledPropertyValue[] orientations = node.Properties.Where(property => property?.Key == "orientation").ToArray();
                    if (i == description.RootNodeIndex || IsDirectTabViewPage(i) || node.IsInstanceBoundary || !IsTag(node.Tag, "div") || string.IsNullOrWhiteSpace(node.Id) || targets.Length != 1 || orientations.Length != 1 ||
                        node.Properties.Count != 2 || node.Events.Count != 0 || node.Content.Count != 0 ||
                        targets[0].Value is not { Kind: CompiledValueKind.String, Value: string targetId } || string.IsNullOrWhiteSpace(targetId) ||
                        targetId.Any(char.IsWhiteSpace) || targetId.StartsWith('#') ||
                        orientations[0].Value is not { Kind: CompiledValueKind.String, Value: "vertical" or "horizontal" })
                        throw new InvalidDataException("A ScrollBar requires a bare viewport id, exact orientation, and no content, events, or instance boundary.");
                    if (!description.Nodes.Where((candidate, index) => scopeByNode[index] == scopeByNode[i] && candidate.Kind == "scrollviewport" &&
                        string.Equals(candidate.Id, targetId, StringComparison.Ordinal)).Any())
                        throw new InvalidDataException($"ScrollBar target '{targetId}' must name a ScrollViewport in the same instance scope.");
                }
                if (visited.Count != description.Nodes.Count)
                    throw new InvalidDataException("The compiled authored tree contains unreachable nodes while validating ScrollBar references.");
            }

            static bool IsTag(string? value, string expected) =>
                string.Equals(StockControlTags.GetFrameworkHostTag(value), expected, StringComparison.OrdinalIgnoreCase);

            static string AuthoredTag(CompiledNodeDefinition node, string hostTag)
            {
                if (node.Tag is not string tag || !IsTag(tag, hostTag))
                    throw new InvalidDataException($"Node kind '{node.Kind}' requires host tag '{hostTag}'.");
                return tag;
            }

            void Attribute(string name, string? value) => output.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(value ?? "")).Append('"');
            void EncodedAttribute(string name, string value) => output.Append(' ').Append(name).Append("=\"")
                .Append(WebUtility.HtmlEncode(value).Replace("\n", "&#10;", StringComparison.Ordinal)
                    .Replace("\t", "&#9;", StringComparison.Ordinal)).Append('"');
            void EncodedSelectionChangedAttribute(string value) => output.Append(" on-selection-changed=\"")
                .Append(WebUtility.HtmlEncode(value).Replace("\n", "&#10;", StringComparison.Ordinal)
                    .Replace("\t", "&#9;", StringComparison.Ordinal).Replace("\f", "&#12;", StringComparison.Ordinal)).Append('"');
            void EncodedRadioGroupAttribute(string value)
            {
                output.Append(" name=\"");
                int start = 0;
                for (int index = 0; index < value.Length; index++)
                {
                    if (value[index] is not ('\n' or '\t' or '\f')) continue;
                    output.Append(WebUtility.HtmlEncode(value[start..index])).Append("&#").Append((int)value[index]).Append(';');
                    start = index + 1;
                }
                output.Append(WebUtility.HtmlEncode(value[start..])).Append('"');
            }
            void EncodedValueChangedAttribute(string value) => output.Append(" on-value-changed=\"")
                .Append(WebUtility.HtmlEncode(value).Replace("\n", "&#10;", StringComparison.Ordinal)
                    .Replace("\t", "&#9;", StringComparison.Ordinal).Replace("\f", "&#12;", StringComparison.Ordinal)).Append('"');
            void EncodedGroupBoxCaptionAttribute(string value) => output.Append(" caption=\"")
                .Append(WebUtility.HtmlEncode(value).Replace("\n", "&#10;", StringComparison.Ordinal)
                    .Replace("\t", "&#9;", StringComparison.Ordinal).Replace("\f", "&#12;", StringComparison.Ordinal)).Append('"');
        }

        private static Dictionary<int, IReadOnlyDictionary<string, string?>> MapAuthoredAttributes(
            CompiledUiDescription description, CompiledUiDescription authoredDescription,
            IReadOnlyDictionary<int, IReadOnlyDictionary<string, string?>> sourceAttributes,
            IReadOnlyDictionary<int, int>? authoredNodeIndexMap)
        {
            var result = new Dictionary<int, IReadOnlyDictionary<string, string?>>();
            IEnumerable<KeyValuePair<int, int>> placements;
            if (authoredNodeIndexMap is not null)
                placements = authoredNodeIndexMap;
            else if (HasSameNodePlacement(description, authoredDescription))
                placements = Enumerable.Range(0, Math.Min(description.Nodes.Count, authoredDescription.Nodes.Count))
                    .Select(index => new KeyValuePair<int, int>(index, index));
            else
                placements = authoredDescription.Nodes.Select((node, sourceIndex) => (node, sourceIndex))
                    .SelectMany(source => description.Nodes.Select((node, targetIndex) => (node, targetIndex))
                        .Where(target => ReferenceEquals(source.node, target.node))
                        .Select(target => new KeyValuePair<int, int>(source.sourceIndex, target.targetIndex)));

            var usedTargetIndexes = new HashSet<int>();
            foreach ((int sourceIndex, int targetIndex) in placements)
            {
                if ((uint)sourceIndex >= (uint)authoredDescription.Nodes.Count ||
                    (uint)targetIndex >= (uint)description.Nodes.Count || !usedTargetIndexes.Add(targetIndex) ||
                    authoredDescription.Nodes[sourceIndex].Kind != description.Nodes[targetIndex].Kind ||
                    !sourceAttributes.TryGetValue(sourceIndex, out IReadOnlyDictionary<string, string?>? attributes)) continue;
                CompiledNodeDefinition sourceNode = authoredDescription.Nodes[sourceIndex];
                CompiledNodeDefinition targetNode = description.Nodes[targetIndex];
                if (SameButtonKindAndTag(sourceNode, targetNode) || sourceNode.Kind == "slider")
                    result[targetIndex] = attributes;
            }
            return result;
        }

        private static bool HasSameNodePlacement(CompiledUiDescription current, CompiledUiDescription authored)
        {
            if (current.Nodes.Count != authored.Nodes.Count || current.RootNodeIndex != authored.RootNodeIndex) return false;
            for (int index = 0; index < current.Nodes.Count; index++)
            {
                IReadOnlyList<CompiledContent> currentContent = current.Nodes[index].Content;
                IReadOnlyList<CompiledContent> authoredContent = authored.Nodes[index].Content;
                if (currentContent.Count != authoredContent.Count) return false;
                for (int item = 0; item < currentContent.Count; item++)
                {
                    if (currentContent[item] is CompiledContent.Node currentNode && authoredContent[item] is CompiledContent.Node authoredNode)
                    {
                        if (currentNode.Index != authoredNode.Index) return false;
                    }
                    else if (currentContent[item].GetType() != authoredContent[item].GetType()) return false;
                }
            }
            return true;
        }

        private static bool SameButtonKindAndTag(CompiledNodeDefinition left, CompiledNodeDefinition right) =>
            left.Kind == right.Kind && string.Equals(left.Tag, right.Tag, StringComparison.OrdinalIgnoreCase);

        internal static string WriteSubtree(CompiledUiDescription description, int rootIndex) =>
            Write(description, subtreeRootIndex: rootIndex);
        private static SplitContainerMetadata ParseSplitContainerMetadata(CompiledNodeDefinition node)
        {
            string[] allowed = ["orientation", "collapsed-pane", "preferred-first-size", "first-pane-minimum", "second-pane-minimum", "divider-thickness"];
            if (node.Properties.Any(value => value is null || !allowed.Contains(value.Key, StringComparer.Ordinal)) ||
                node.Properties.Select(value => value.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
                throw new InvalidDataException("SplitContainer metadata contains an unknown or duplicate property.");

            string? orientation = null;
            string? collapsedPane = null;
            var orientationProperties = node.Properties.Where(value => value.Key == "orientation").ToArray();
            if (orientationProperties.Length == 1)
            {
                var property = orientationProperties[0].Value;
                if (property is not { Kind: CompiledValueKind.String, Value: string value } || value is not ("left-right" or "top-bottom"))
                    throw new InvalidDataException("SplitContainer orientation must be 'left-right' or 'top-bottom'.");
                orientation = value;
            }

            var collapsedProperties = node.Properties.Where(value => value.Key == "collapsed-pane").ToArray();
            if (collapsedProperties.Length == 1)
            {
                var property = collapsedProperties[0].Value;
                if (property is not { Kind: CompiledValueKind.String, Value: string value } || value is not ("none" or "first" or "second"))
                    throw new InvalidDataException("SplitContainer collapsed pane must be 'none', 'first' or 'second'.");
                collapsedPane = value;
            }

            return new(orientation,
                collapsedPane,
                Number("preferred-first-size", positive: false),
                Number("first-pane-minimum", positive: false),
                Number("second-pane-minimum", positive: false),
                Number("divider-thickness", positive: true));

            double? Number(string key, bool positive)
            {
                var values = node.Properties.Where(value => value.Key == key).ToArray();
                if (values.Length == 0) return null;
                var property = values[0].Value;
                if (property is not { Kind: CompiledValueKind.Number, Value: double value } ||
                    !double.IsFinite(value) || (positive ? value <= 0 : value < 0))
                    throw new InvalidDataException($"SplitContainer {key} must be a finite number {(positive ? "greater than zero" : "at least zero")}.");
                return value;
            }
        }

        private static DropDownSourceModel ParseDropDownOptions(CompiledNodeDefinition node)
        {
            if (!string.Equals(node.Tag, "select", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(node.Id) || node.IsInstanceBoundary || node.Content.Count != 0)
                throw new InvalidDataException("A DropDownList requires a select tag, non-blank id, no instance boundary and no UI children.");
            if (node.Events.Any(binding => binding is null) || node.Events.Count > 1 ||
                node.Events.Any(binding => !string.Equals(binding.EventKey, "SelectionChanged", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableSelectionChangedHandlerKey(binding.HandlerKey)) ||
                node.Events.Select(binding => binding.EventKey).Distinct(StringComparer.Ordinal).Count() != node.Events.Count)
                throw new InvalidDataException("A DropDownList may contain only one SelectionChanged event with a representable non-blank handler key.");
            string? selectionChangedHandlerKey = node.Events.Count == 0 ? null : node.Events[0].HandlerKey;
            if (node.Properties.Any(property => property.Key is not ("options" or "is-enabled" or "is-tab-stop" or "autofocus")))
                throw new InvalidDataException("A DropDownList contains unsupported compiled properties.");
            var values = node.Properties.Where(property => property.Key == "options").ToArray();
            if (values.Length != 1 || values[0].Value.Kind != CompiledValueKind.String || values[0].Value.Value is not string json)
                throw new InvalidDataException("DropDownList requires exactly one string 'options' metadata property.");
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("DropDownList options metadata must be a JSON array.");
                var result = new List<DropDownOption>();
                int selectedCount = 0;
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Each DropDownList option must be an object.");
                    var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    foreach (var field in item.EnumerateObject())
                        if (!fields.TryAdd(field.Name, field.Value)) throw new InvalidDataException("DropDownList option fields cannot be duplicated.");
                    if (fields.Count != 3 || !fields.ContainsKey("text") || !fields.ContainsKey("value") || !fields.ContainsKey("selected"))
                        throw new InvalidDataException("Each DropDownList option requires exactly 'text', 'value' and 'selected' fields.");
                    if (fields["text"].ValueKind != JsonValueKind.String || fields["text"].GetString() is not string rawText || !IsWellFormedUtf16(rawText))
                        throw new InvalidDataException("DropDownList option text must be a well-formed string.");
                    if (rawText.Contains('\r')) throw new InvalidDataException("DropDownList option text containing CR cannot be represented by the current HTML source parser.");
                    string caption = CollapseHtmlWhitespace(rawText);
                    if (!IsTextBoxSingleLine(caption)) throw new InvalidDataException("DropDownList caption must be well-formed single-line text.");
                    string? value = fields["value"].ValueKind == JsonValueKind.Null ? null :
                        fields["value"].ValueKind == JsonValueKind.String ? fields["value"].GetString() : throw new InvalidDataException("DropDownList option value must be a string or null.");
                    if (value is not null && !IsWellFormedUtf16(value)) throw new InvalidDataException("DropDownList option value must be well-formed UTF-16.");
                    if (value?.Contains('\r') == true) throw new InvalidDataException("DropDownList option values containing CR cannot be represented by the current HTML source parser.");
                    if (fields["selected"].ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException("DropDownList option selected must be a Boolean.");
                    bool selected = fields["selected"].GetBoolean();
                    if (selected && ++selectedCount > 1) throw new InvalidDataException("DropDownList metadata cannot mark more than one option selected.");
                    result.Add(new(rawText, value, selected));
                }
                return new(result.ToArray(), selectionChangedHandlerKey);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            { throw new InvalidDataException("DropDownList options metadata is not valid JSON.", error); }
        }

        private static bool IsRepresentableSelectionChangedHandlerKey(string value)
            => CompiledUiCodec.IsRepresentableSymbolicHandlerKey(value);
        private static string CollapseHtmlWhitespace(string value)
        {
            var result = new StringBuilder(value.Length);
            bool pending = false;
            foreach (char character in value)
            {
                if (character is ' ' or '\t' or '\n' or '\r' or '\f') { pending = result.Length > 0; continue; }
                if (pending) result.Append(' ');
                result.Append(character); pending = false;
            }
            return result.ToString();
        }

        private static bool HtmlWhitespaceOnly(string value) => value.All(character => character is ' ' or '\t' or '\r' or '\n' or '\f');

        private static string Declaration(CompiledStyleValue value)
        {
            string text = value.Keyword switch
            {
                StyleKeyword.Inherit => "inherit", StyleKeyword.Initial => "initial", StyleKeyword.Unset => "unset", _ => Value(value)
            };
            return $"{value.Key}: {text}{(value.Important ? " !important" : "")}";
        }
        private static string Value(CompiledStyleValue declaration)
        {
            if (declaration.DeclarationKind == CompiledStyleDeclarationKind.TypedSpacing)
                return Length((LayoutLength)declaration.Value.Value!);
            if (declaration.DeclarationKind != CompiledStyleDeclarationKind.Typed)
                return declaration.Value.Value as string ?? "";
            return declaration.Key switch
            {
            "color" => FormatBackground((RgbaColor)declaration.Value.Value!),
            "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or "-gubb-text-editor-frame-color" or "-gubb-text-editor-focus-frame-color" or "-gubb-text-editor-selection-background-color" => FormatColour((RgbColor)declaration.Value.Value!),
            "-gubb-scrollbar-thumb-color" => ((RgbColor?)declaration.Value.Value) is { } thumbColour ? FormatColour(thumbColour) : "none",
            "-gubb-scrollbar-track-color" => ((RgbaColor?)declaration.Value.Value) is { } trackColour ? FormatBackground(trackColour) : "none",
            "background-color" => ((RgbaColor?)declaration.Value.Value) is { } background ? FormatBackground(background) : "initial",
            "background-image" or "-gubb-progress-fill-image" => FormatGradientImage((string?)declaration.Value.Value),
            "-gubb-caption-close-artwork" => (string?)declaration.Value.Value ?? "initial",
            "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color" =>
                ((RgbaColor?)declaration.Value.Value) is { } border ? FormatBackground(border) : "currentColor",
            "font-size" or "border-radius" or "border-top-left-radius" or "border-top-right-radius" or
            "border-bottom-right-radius" or "border-bottom-left-radius" or "outline-offset" or
            "-gubb-scrollbar-thumb-width" or "-gubb-scrollbar-thumb-radius" => Number((double)declaration.Value.Value!) + "px",
            "line-height" or "letter-spacing" => (string)declaration.Value.Value!,
            "opacity" => Number((double)declaration.Value.Value!),
            "transform" => (string)declaration.Value.Value!,
            "filter" or "backdrop-filter" => (string)declaration.Value.Value!,
            "transition" => (string)declaration.Value.Value!,
            "-gubb-background-animation" => throw new InvalidDataException("Finite CSS animations preserve authored source and cannot be written from compiled styles."),
            "box-shadow" or "-gubb-progress-fill-shadow" or "-gubb-progress-overlay-shadow" =>
                BoxShadowList.Parse((string)declaration.Value.Value!)?.ToString() ?? "none",
            "outline" => CssSelectedValueParser.ParseOutline((string)declaration.Value.Value!)?.ToString() ?? "none",
            "position" or "top" or "right" or "bottom" or "left" => (string)declaration.Value.Value!,
            "order" => int.Parse((string)declaration.Value.Value!, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
            "margin-left" or "margin-right" or "margin-top" or "margin-bottom" => Number((double)declaration.Value.Value!) + "px",
            "font-weight" or "font-family" or "text-align" or "white-space" or "overflow-wrap" or "object-fit" or "visibility" or "appearance" or "display" or "container-type" or "table-layout" or "border-collapse" or "border-spacing" or "vertical-align" or "grid-template-columns" or "grid-column-start" or "grid-column-end" or "justify-items" or "justify-self" or "list-style-type" or "overflow-y" or "overflow-x" or "box-sizing" or "z-index" or "align-items" or "align-self" or "flex-direction" or "flex-wrap" or "justify-content" or "align-content" or
            "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" => (string)declaration.Value.Value!,
            "aspect-ratio" => FormatAspectRatio((string)declaration.Value.Value!),
            "gap" or "row-gap" or "column-gap" => Number((double)declaration.Value.Value!) + "px",
            "flex-grow" or "flex-shrink" => Number((double)declaration.Value.Value!),
            "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height" or "flex-basis" => Length((LayoutLength)declaration.Value.Value!),
            "border-left-width" or "border-right-width" or "border-top-width" or "border-bottom-width" =>
                ((LayoutLength)declaration.Value.Value!).Kind == LayoutLengthKind.Auto ? throw new InvalidDataException("An unspecified border width cannot be written as a CSS declaration.") : Length((LayoutLength)declaration.Value.Value!),
                _ => throw new InvalidDataException($"Unsupported style property '{declaration.Key}'.")
            };
        }
        private static string FormatGradient(CssGradient gradient)
        {
            string geometry = gradient.Kind switch
            {
                CssGradientKind.Linear when gradient.AngleDegrees == 180 => "linear-gradient(to bottom",
                CssGradientKind.Linear => $"linear-gradient({Number(gradient.AngleDegrees)}deg",
                CssGradientKind.ToTopLeft => "linear-gradient(to top left",
                CssGradientKind.ToTopRight => "linear-gradient(to top right",
                CssGradientKind.ToBottomRight => "linear-gradient(to bottom right",
                CssGradientKind.ToBottomLeft => "linear-gradient(to bottom left",
                CssGradientKind.Circle => $"radial-gradient(circle at {Number(gradient.CentreX * 100)}% {Number(gradient.CentreY * 100)}%",
                CssGradientKind.Ellipse => $"radial-gradient(ellipse at {Number(gradient.CentreX * 100)}% {Number(gradient.CentreY * 100)}%",
                _ => throw new InvalidDataException("A compiled gradient has an unsupported geometry.")
            };
            IReadOnlyList<CssGradientStop> gradientStops = gradient.Stops;
            var formattedStops = new List<string>(gradientStops.Count);
            int left = 0;
            while (left < gradientStops.Count)
            {
                int right = left + 1;
                for (int candidate = gradientStops.Count - 1; candidate > left + 1; candidate--)
                {
                    bool evenlyDistributed = true;
                    int intervalCount = candidate - left;
                    for (int step = 1; step < intervalCount; step++)
                    {
                        double expectedOffset = CssSelectedValueParser.DistributeGradientStopOffset(
                            gradientStops[left].Offset, gradientStops[candidate].Offset, step, intervalCount);
                        if (gradientStops[left + step].Offset != expectedOffset)
                        {
                            evenlyDistributed = false;
                            break;
                        }
                    }

                    if (!evenlyDistributed)
                        continue;

                    right = candidate;
                    break;
                }

                formattedStops.Add(FormatGradientStop(gradientStops[left], includePosition: true));
                for (int stopIndex = left + 1; stopIndex < right; stopIndex++)
                    formattedStops.Add(FormatGradientStop(gradientStops[stopIndex], includePosition: false));
                left = right;
            }

            return $"{geometry}, {string.Join(", ", formattedStops)})";
        }
        private static string FormatGradientStop(CssGradientStop stop, bool includePosition)
        {
            string colour = FormatBackground(stop.Colour);
            return includePosition ? $"{colour} {Number(stop.Offset * 100)}%" : colour;
        }
        private static string FormatGradientValue(string value) =>
            FormatGradient(CssSelectedValueParser.ParseBackgroundImageCanonical(value)
                ?? throw new InvalidDataException("A compiled background-image value cannot be written as an absent typed declaration."));
        private static string FormatGradientImage(string? value) => value is null or "none"
            ? "none" : FormatGradientValue(value);
        private static string FormatAspectRatio(string value) => value == "auto" ? "auto"
            : Number(double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));
        private static string Length(LayoutLength value) => value.Kind switch
        {
            LayoutLengthKind.Pixels => Number(value.Value) + "px",
            LayoutLengthKind.Auto => "auto",
            LayoutLengthKind.Percentage => Number(value.Value) + "%",
            LayoutLengthKind.MinContent => "min-content",
            LayoutLengthKind.MaxContent => "max-content",
            LayoutLengthKind.None => "none",
            LayoutLengthKind.Em => Number(value.Value) + "em",
            LayoutLengthKind.Rem => Number(value.Value) + "rem",
            LayoutLengthKind.Calculated => CalculatedLength(value.Calculation!),
            _ => throw new InvalidDataException("Unknown layout length kind.")
        };
        private static string CalculatedLength(LengthCalculation calculation)
        {
            if (calculation.Operation == LayoutLengthOperation.Linear)
            {
                var terms = new List<string>();
                AddTerm(calculation.Pixels, "px");
                AddTerm(calculation.Percentage, "%");
                AddTerm(calculation.Em, "em");
                AddTerm(calculation.Rem, "rem");
                if (terms.Count == 0) return "0px";
                return "calc(" + terms[0] + string.Concat(terms.Skip(1).Select(term => term[0] == '-'
                    ? " - " + term[1..] : " + " + term)) + ")";

                void AddTerm(double amount, string unit)
                {
                    if (amount == 0) return;
                    string magnitude = Number(Math.Abs(amount)) + unit;
                    terms.Add(amount < 0 ? "-" + magnitude : magnitude);
                }
            }

            string[] operands = calculation.Values.Select(Length).ToArray();
            return calculation.Operation switch
            {
                LayoutLengthOperation.Add => $"calc({operands[0]} + {operands[1]})",
                LayoutLengthOperation.Subtract => $"calc({operands[0]} - {operands[1]})",
                LayoutLengthOperation.Scale => $"calc({operands[0]} * {Number(calculation.Scale)})",
                LayoutLengthOperation.Min => $"min({string.Join(", ", operands)})",
                LayoutLengthOperation.Max => $"max({string.Join(", ", operands)})",
                LayoutLengthOperation.Clamp => $"clamp({string.Join(", ", operands)})",
                _ => throw new InvalidDataException("Unknown calculated length operation.")
            };
        }
        private static string Number(double value)
        {
            string raw = value.ToString("R", CultureInfo.InvariantCulture);
            int exponentAt = raw.IndexOfAny(['e', 'E']);
            if (exponentAt < 0) return raw;
            int exponent = int.Parse(raw[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            string mantissa = raw[..exponentAt]; bool negative = mantissa.StartsWith('-');
            if (negative) mantissa = mantissa[1..];
            int point = mantissa.IndexOf('.'); if (point < 0) point = mantissa.Length;
            string digits = mantissa.Replace(".", "", StringComparison.Ordinal);
            int decimalAt = point + exponent;
            string expanded = decimalAt <= 0 ? "0." + new string('0', -decimalAt) + digits
                : decimalAt >= digits.Length ? digits + new string('0', decimalAt - digits.Length)
                : digits[..decimalAt] + "." + digits[decimalAt..];
            return negative ? "-" + expanded : expanded;
        }
    }
}
