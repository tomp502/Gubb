using System.Globalization;
using System.Runtime.InteropServices;
using Calendar = Gubb.Controls.Calendar;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Compilation;

/// <summary>An unattached UI tree and its reusable author style sheet.</summary>
/// <remarks>Dispose this value when the prepared tree is no longer needed; disposal releases the owned <see cref="UiInstance"/>.</remarks>
public sealed class PreparedUi : IDisposable
{
    /// <summary>Gets the unattached element tree built from the compiled description.</summary>
    public UiInstance Instance { get; }
    /// <summary>Gets the style sheet created from the description's rules.</summary>
    public StyleSheet StyleSheet { get; }
    internal Control? InitialFocusTarget { get; }
    internal IReadOnlyList<AuthoredMenuBinding> AuthoredMenus { get; }
    internal IReadOnlyList<UiElement>? DesignerNodeIndex { get; }
    private bool _disposed;

    internal PreparedUi(UiInstance instance, StyleSheet styleSheet, Control? initialFocusTarget,
        List<AuthoredMenuBinding>? authoredMenus = null, IReadOnlyList<UiElement>? designerNodeIndex = null) =>
        (Instance, StyleSheet, InitialFocusTarget, AuthoredMenus, DesignerNodeIndex) = (instance, styleSheet, initialFocusTarget,
            authoredMenus is null ? Array.Empty<AuthoredMenuBinding>() : Array.AsReadOnly(authoredMenus.ToArray()),
            designerNodeIndex);

    /// <summary>Disposes the prepared tree and its elements. Repeated calls have no effect.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Instance.Dispose();
        _disposed = true;
    }
}

/// <summary>Loads styles and builds compiled definitions into a fresh tree before the caller attaches it.</summary>
public static class CompiledUiLoader
{
    /// <summary>Loads compiled rules as a reusable style sheet without creating UI elements; inline node declarations are not extracted.</summary>
    /// <param name="description">The compiled description containing style rules.</param>
    /// <param name="registry">The registry used to resolve typed style properties; defaults to Gubb's built-in registry.</param>
    /// <returns>A style sheet that can be applied to a root or component.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is null.</exception>
    /// <exception cref="InvalidDataException">A rule, selector or registered style value is invalid.</exception>
    public static StyleSheet LoadStyleSheet(CompiledUiDescription description, CompiledUiRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        registry ??= CompiledUiRegistry.CreateDefault();
        CompiledUiCodec.ValidateForStyleSheetLoading(description, registry);
        return CreateStyleSheet(description, registry, IndexStyleSources(description.SourceMap));
    }

    /// <summary>Builds a fresh unattached UI tree and style sheet from a compiled description.</summary>
    /// <param name="description">The compiled node and style definitions.</param>
    /// <param name="handlers">Application callbacks keyed by the handler names in compiled event bindings.</param>
    /// <param name="registry">The element, property, event and style registrations; defaults to Gubb's built-in registry.</param>
    /// <returns>The tree, style sheet and owned instance container. Dispose it if the tree is discarded.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is null.</exception>
    /// <exception cref="InvalidDataException">The description's compiled metadata is invalid or a required handler is missing.</exception>
    /// <exception cref="InvalidOperationException">A component factory returns a stale, attached or incompatible element, or the description contains radio buttons that require an owner root.</exception>
    public static PreparedUi Prepare(CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null)
        => PrepareCore(null, description, handlers, registry, hostedFileBrowserFactory: null);

    internal static PreparedUi PrepareForDesignerForRoot(UiRoot owner, CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        owner.VerifyOwnerThread();
        if (owner.OwnerThreadId.HasValue || owner.Parent is not null)
            throw new InvalidOperationException("PrepareForDesignerForRoot requires a live, unattached UiRoot.");
        return PrepareCore(owner, description, handlers, registry, hostedFileBrowserFactory: null, includeDesignerNodeIndex: true);
    }

    /// <summary>Builds a fresh unattached tree whose compiled radio-button groups use the supplied root as their owner.</summary>
    /// <param name="owner">A live, unattached root used to own compiled radio-button groups. The prepared tree remains unattached.</param>
    /// <param name="description">The compiled node and style definitions.</param>
    /// <param name="handlers">Application callbacks keyed by the handler names in compiled event bindings.</param>
    /// <param name="registry">The element, property, event and style registrations; defaults to Gubb's built-in registry.</param>
    /// <returns>The prepared tree and its reusable style sheet. This method does not attach the tree to <paramref name="owner"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> or <paramref name="description"/> is null.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="owner"/> has been disposed.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="owner"/> is attached, a factory returns a stale or incompatible element, or the description contains radio buttons with a non-built-in factory.</exception>
    /// <exception cref="InvalidDataException">The description's compiled metadata is invalid or a required handler is missing.</exception>
    public static PreparedUi PrepareForRoot(UiRoot owner, CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        owner.VerifyOwnerThread();
        if (owner.OwnerThreadId.HasValue || owner.Parent is not null)
            throw new InvalidOperationException("PrepareForRoot requires a live, unattached UiRoot.");
        return PrepareCore(owner, description, handlers, registry, hostedFileBrowserFactory: null);
    }

    internal static PreparedUi PrepareHostedForRoot(UiRoot owner, CompiledUiDescription description,
        Func<Func<UiElement>?, UiElement> fileBrowserFactory, CompiledUiRegistry registry,
        Dictionary<string, EventHandler> handlerSnapshot)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(fileBrowserFactory);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handlerSnapshot);
        owner.VerifyOwnerThread();
        if (owner.OwnerThreadId.HasValue || owner.Parent is not null)
            throw new InvalidOperationException("PrepareHostedForRoot requires a live, unattached UiRoot.");
        return PrepareCore(owner, description, handlers: null, registry: registry, hostedFileBrowserFactory: fileBrowserFactory,
            handlerSnapshot: handlerSnapshot,
            knownDefaultRegistry: true);
    }

    internal static PreparedUi PrepareHostedForDesignerForRoot(UiRoot owner, CompiledUiDescription description,
        Func<Func<UiElement>?, UiElement> fileBrowserFactory, CompiledUiRegistry registry,
        IReadOnlyDictionary<string, EventHandler>? handlers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(fileBrowserFactory);
        ArgumentNullException.ThrowIfNull(registry);
        owner.VerifyOwnerThread();
        if (owner.OwnerThreadId.HasValue || owner.Parent is not null)
            throw new InvalidOperationException("PrepareHostedForDesignerForRoot requires a live, unattached UiRoot.");
        return PrepareCore(owner, description, handlers, registry, hostedFileBrowserFactory: fileBrowserFactory,
            knownDefaultRegistry: true, includeDesignerNodeIndex: true);
    }

    private static PreparedUi PrepareCore(UiRoot? radioOwner, CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler>? handlers, CompiledUiRegistry? registry,
        Func<Func<UiElement>?, UiElement>? hostedFileBrowserFactory, bool knownDefaultRegistry = false, bool includeDesignerNodeIndex = false,
        Dictionary<string, EventHandler>? handlerSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        // Caller-provided factories and subscriptions can expose or reparent the new elements.
        bool useDefaultRegistry = knownDefaultRegistry || registry is null;
        registry ??= CompiledUiRegistry.CreateDefault();
        Dictionary<string, EventHandler> handlerMap = handlerSnapshot ?? SnapshotEventHandlers(handlers);
        var loadingMetadata = CompiledUiCodec.ValidateForLoading(description, handlerMap, registry);
        var specialisedNodes = IndexSpecialisedNodes(description.Nodes);
        ReadOnlySpan<int> radioButtonIndexes = NodesOfKind("radiobutton");
        bool hasRadioButtons = !radioButtonIndexes.IsEmpty;
        if (hasRadioButtons && radioOwner is null)
            throw new InvalidOperationException("Compiled RadioButtons require PrepareForRoot so their selection groups have an owner.");
        if (hasRadioButtons && !registry.Kinds["radiobutton"].BuiltInRadioButton)
            throw new InvalidOperationException("Compiled RadioButtons require the built-in RadioButton factory.");

        var styleSources = IndexStyleSources(description.SourceMap);
        var authoredParents = loadingMetadata.AuthoredParents;
        List<AuthoredMenuBinding>? authoredMenus = null;
        Control? initialFocusTarget = null;

        UiNode?[] created = new UiNode[description.Nodes.Count];
        var colourFieldCaptures = CapturesFor<ColourField.CompiledCapture>("colourfield");
        var listViewCaptures = CapturesFor<ListView.CompiledCapture?>("listview");
        bool hasCapturedScrollPanel = false;
        var scrollPanelParts = CapturesFor<ScrollPanel.CompiledCapture>("scrollpanel");
        var capturedScrollPanels = CapturesFor<ScrollPanel?>("scrollpanel");
        var datePickerInitialDates = CapturesFor<DateOnly?>("datepicker");
        var calendarModels = CapturesFor<CalendarCompiledModel?>("calendar");
        var scrollPanelInlineStyles = CapturesFor<object[]?>("scrollpanel");
        var listViewInlineStyles = CapturesFor<object[]?>("listview");
        IReadOnlyList<object>?[] expectedInlineDeclarations = specialisedNodes?.Keys.Any(CapturesInlineDeclarations) == true
            ? new IReadOnlyList<object>?[description.Nodes.Count] : [];
        var originalLinkLabelTextNodes = CapturesFor<UiText?>("linklabel");
        var originalToggleButtons = CapturesFor<ToggleButton?>("togglebutton");
        var expectedToggleParents = CapturesFor<UiElement?>("togglebutton");
        var originalToggleButtonTexts = CapturesFor<UiText?>("togglebutton");
        var createdSet = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
        HashSet<UiNode>? componentNodes = null;
        var skipDispose = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
        var radioGroups = new Dictionary<string, RadioButtonGroup>(StringComparer.Ordinal);
        // A preserved branch may still be nested beneath otherwise disposable created nodes.
        void ProtectCreatedAncestors(IEnumerable<UiNode> branches)
        {
            foreach (UiNode branch in branches)
            {
                var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
                UiNode? current = branch;
                while (current is not null && visited.Add(current))
                {
                    if (createdSet.Contains(current)) skipDispose.Add(current);
                    try
                    {
                        if (current.OwnerThreadId.HasValue) break;
                        current = current.Parent;
                    }
                    catch { break; }
                }
            }
        }
        bool IsCapturedComponentNode(UiNode node) => componentNodes?.Contains(node) == true;
        bool IsCurrentComponentOwnedNode(UiNode node)
        {
            if (componentNodes is null) return false;
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            UiNode? current = node;
            bool inComponent = false;
            while (current is not null && visited.Add(current))
            {
                if (current.IsDisposed || current.OwnerThreadId.HasValue || skipDispose.Contains(current)) return false;
                if (componentNodes.Contains(current)) inComponent = true;
                UiElement? parent = current.Parent;
                if (parent is null) return inComponent && (createdSet.Contains(current) || componentNodes.Contains(current));
                current = parent;
            }
            return false;
        }
        bool HasCurrentFactoryOwnership(UiElement element)
        {
            try
            {
                return !element.IsDisposed && !element.OwnerThreadId.HasValue && element.Parent is null;
            }
            catch
            {
                ProtectCreatedAncestors([element]);
                throw;
            }
        }
        void RequireCurrentFactoryOwnership(UiElement element)
        {
            if (HasCurrentFactoryOwnership(element)) return;
            ProtectCreatedAncestors([element]);
            throw new InvalidOperationException("A compiled control changed ownership while applying its initial metadata.");
        }
        bool ContainsCapturedComponentNode(UiNode branch)
        {
            if (componentNodes is null) return false;
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<UiNode>();
            pending.Push(branch);
            while (pending.TryPop(out UiNode? node))
            {
                if (!visited.Add(node) || node.IsDisposed) continue;
                if (componentNodes.Contains(node)) return true;
                if (node.OwnerThreadId is int ownerThreadId && ownerThreadId != Environment.CurrentManagedThreadId)
                    return true;
                if (node is UiElement element)
                    foreach (UiNode child in element.InternalChildren) pending.Push(child);
            }
            return false;
        }
        bool IsCurrentLoaderOwnedTree(UiNode node)
        {
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            UiNode? current = node;
            while (current is not null && visited.Add(current))
            {
                if (current.IsDisposed || current.OwnerThreadId.HasValue || skipDispose.Contains(current)) return false;
                UiElement? parent = current.Parent;
                if (parent is null) return createdSet.Contains(current) || IsCapturedComponentNode(current);
                current = parent;
            }
            return false;
        }
        bool IsFreshIndependentFactoryReturn(UiNode root, Func<bool> hasOwnedStructure)
        {
            if (root.IsDisposed || root.OwnerThreadId.HasValue || root.Parent is not null || root.ParentLinkRevision != 0 ||
                root.AttachmentVersion != 0 || !hasOwnedStructure()) return false;
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<UiNode>();
            pending.Push(root);
            while (pending.TryPop(out UiNode? node))
            {
                if (!visited.Add(node) || node.IsDisposed || node.OwnerThreadId.HasValue || createdSet.Contains(node) ||
                    IsCapturedComponentNode(node) || skipDispose.Contains(node) ||
                    capturedScrollPanels.Any(panel => ReferenceEquals(panel, node)) ||
                    originalToggleButtons.Any(button => ReferenceEquals(button, node)) ||
                    originalToggleButtonTexts.Any(text => ReferenceEquals(text, node))) return false;
                foreach (ScrollPanel.CompiledCapture capture in scrollPanelParts)
                    if (ReferenceEquals(capture.Content, node) || ReferenceEquals(capture.Viewport, node) ||
                        ReferenceEquals(capture.VerticalScrollBar, node) || ReferenceEquals(capture.HorizontalScrollBar, node) ||
                        ReferenceEquals(capture.Wrapper, node)) return false;
                if (node is not UiElement element) continue;
                foreach (UiNode child in element.InternalChildren)
                {
                    if (!ReferenceEquals(child.Parent, element)) return false;
                    pending.Push(child);
                }
            }
            return true;
        }
        Exception? rejectedFactoryCleanupFailure = null;
        void TryDisposeRejectedFactoryReturn(UiNode returned, Func<bool> hasOwnedStructure)
        {
            try
            {
                if (IsFreshIndependentFactoryReturn(returned, hasOwnedStructure)) returned.Dispose();
            }
            catch (Exception cleanupError)
            {
                rejectedFactoryCleanupFailure ??= cleanupError;
            }
        }
        var toggleOwnershipFailures = new List<Exception>();
        bool toggleOwnershipUnsafe = false;
        BarChart? rejectedStagedBarChart = null;
        Dictionary<UiNode, int>? rollbackCreatedIndexes = null;
        Dictionary<UiNode, long>? rollbackParentLinkRevisions = null;
        Dictionary<UiText, UiElement?>? rollbackToggleCaptionParents = null;
        Dictionary<UiNode, List<UiNode>>? rollbackExpectedChildren = null;
        HashSet<UiNode>? rollbackOwnershipUncertain = null;
        UiInstance? instance = null;

        void CaptureComponentSubtree(UiElement component, string key, string? id, int nodeIndex)
        {
            string reference = $"Component '{key}' (id '{id ?? "<none>"}')";
            if (component.IsDisposed || component.OwnerThreadId.HasValue || component.Parent is not null || createdSet.Contains(component) ||
                component.ParentLinkRevision != 0 || component.AttachmentVersion != 0)
                throw new InvalidOperationException($"{reference} must return a fresh unattached root for each reference.");
            bool hasInvalidPrivateScope = component.InternalChildren.Count != 0 && component.InternalChildren.Any(child => child is not UiInstance);
            var pending = new Stack<(UiNode Node, UiElement Parent)>();
            foreach (UiNode child in component.InternalChildren.Reverse()) pending.Push((child, component));
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance) { component };
            var captured = new List<UiNode> { component };
            while (pending.TryPop(out (UiNode Node, UiElement Parent) entry))
            {
                UiNode node = entry.Node;
                if (!visited.Add(node) || createdSet.Contains(node) || node.IsDisposed || node.OwnerThreadId.HasValue ||
                    node.AttachmentVersion != 0 || node.ParentLinkRevision == 0 || !ReferenceEquals(node.Parent, entry.Parent))
                    throw new InvalidOperationException($"{reference} must return an unattached, internally owned private subtree.");
                UiNode[] children = node is UiElement element ? element.InternalChildren.ToArray() : [];
                captured.Add(node);
                if (node is UiElement parent)
                    foreach (UiNode child in children.Reverse()) pending.Push((child, parent));
            }
            if (hasInvalidPrivateScope && captured.Any(node => !ReferenceEquals(node, component) && node.ParentLinkRevision != 1))
                throw new InvalidOperationException($"{reference} has an invalid private scope and a descendant that cannot be proven fresh; its tree was left untouched.");
            foreach (UiNode node in captured)
            {
                (componentNodes ??= new(ReferenceEqualityComparer.Instance)).Add(node);
                createdSet.Add(node);
            }
            created[nodeIndex] = component;
            if (hasInvalidPrivateScope)
                throw new InvalidOperationException($"{reference} must place its private controls inside direct UiInstance scopes.");
        }
        try
        {
            if (hasRadioButtons)
            {
                instance = new UiInstance();
                created[description.RootNodeIndex] = instance;
                createdSet.Add(instance);
                foreach (int i in radioButtonIndexes)
                {
                    string key = (string)description.Nodes[i].Properties.Single(property => property.Key == "group-key").Value.Value!;
                    if (radioGroups.ContainsKey(key)) continue;
                    var group = new RadioButtonGroup(radioOwner!) { CompiledKey = key };
                    radioGroups.Add(key, group);
                    instance.RegisterBeforeDisposeCallback(group.Dispose);
                }
            }
            for (var i = 0; i < description.Nodes.Count; i++)
            {
                var definition = description.Nodes[i];
                if (definition.Kind == "scrollbar") continue;
                UiElement element = definition.Kind == "listview"
                    ? CreateRegisteredListView(definition, i)
                    : definition.Kind == "barchart"
                    ? CreateRegisteredBarChart(definition, i)
                    : definition.Kind == "propertygrid" || definition.Kind == "datagrid" || definition.Kind == "statusbar"
                    ? CreateRegisteredDataStatus(definition)
                    : definition.Kind == "calendar"
                    ? CreateRegisteredCalendar(definition, i)
                    : i == description.RootNodeIndex && instance is not null
                    ? instance
                    : i == description.RootNodeIndex || definition.IsInstanceBoundary
                    ? new UiInstance()
                    : CreateRegisteredElement(definition, i);
                if ((i == description.RootNodeIndex || definition.IsInstanceBoundary) && !registry.Kinds[definition.Kind].Matches(element))
                {
                    if (!hasCapturedScrollPanel) element.Dispose();
                    throw new InvalidOperationException("The generic root kind is registered for an incompatible element type.");
                }
                created[i] = element;
                createdSet.Add(element);
                if (definition.Kind == "togglebutton") originalToggleButtons[i] = element as ToggleButton;
                if (definition.Kind == "expander")
                {
                    if (element is not Expander expander || !registry.Kinds[definition.Kind].Matches(element) || expander.IsDisposed ||
                        expander.OwnerThreadId.HasValue || expander.Parent is not null || expander.Tag is not null || expander.Id is not null ||
                        expander.Classes.Count != 0 || expander.InlineStyle.Declarations.Count != 0 ||
                        !expander.MatchesCompiledPresentation(string.Empty, expanded: true, requireDefaultDisplays: true) ||
                        expander.Content.InternalChildren.Count != 0)
                        throw new InvalidOperationException("The reserved 'expander' factory must create a fresh Expander with its original constructor scaffold and default state.");
                    if (definition.Tag == "details") expander.HeaderButton.Tag = "summary";
                }
                if (definition.Kind == "listview" && !((ListView)element).HasCompiledDefaultOuter())
                    throw new InvalidDataException("The registered ListView factory must return a fresh ListView with default outer state.");
                if (definition.Kind == "linklabel")
                {
                    originalLinkLabelTextNodes[i] = ((LinkLabel)element).OriginalTextChildForCompiledLoading()
                        ?? throw new InvalidOperationException("The reserved 'linklabel' factory must create a fresh LinkLabel with its original empty text child and default interaction state.");
                }
                if (i == description.RootNodeIndex) instance = (UiInstance)element;
                if (definition.Kind != "component" && definition.Tag is not null) element.Tag = definition.Tag;
                element.Id = definition.Id;
                element.SetClasses(definition.Kind switch
                {
                    "checkbox" or "radiobutton" => definition.Classes.Append("gubb-choice"),
                    "linklabel" => definition.Classes.Append("gubb-link"),
                    "toolbar" => definition.Classes.Append(ToolBar.ThemeClassName),
                    "filebrowser" => element.Classes.Concat(definition.Classes).Append("gubb-file-browser"),
                    "component" => element.Classes.Concat(definition.Classes).Distinct(StringComparer.Ordinal),
                    _ => definition.Classes
                });
                if (definition.Kind == "listview")
                {
                    ListView view = (ListView)element;
                    var modelProperty = definition.Properties.Single(property => property.Key == "model");
                    ListViewCompiledModel model = ListViewCompiledModel.Parse((string)modelProperty.Value.Value!);
                    listViewCaptures[i] = view.CaptureCompiledState(ExpectedParentIndex(i));
                    if (!view.CompiledTupleMatches(listViewCaptures[i]!, model))
                        throw new InvalidDataException("The registered ListView factory must supply the complete compiled tuple and default private parts.");
                    registry.Properties[("listview", "model")].Set(view, modelProperty.Value);
                }
                if (definition.Kind == "listbox")
                {
                    var modelProperty = definition.Properties.Single(property => property.Key == "model");
                    registry.Properties[("listbox", "model")].Set(element, modelProperty.Value);
                }
                if (definition.Kind == "slider" && registry.Kinds["slider"].BuiltInSlider &&
                    definition.Properties.Any(property => property.Key is "minimum" or "maximum"))
                {
                    if (element is not Slider slider)
                        throw new InvalidDataException("A slider with authored bounds requires a Slider control.");
                    (int minimum, int maximum) = CompiledUiCodec.ReadSliderBounds(definition);
                    slider.SetRange(minimum, maximum);
                }
                List<object>? expectedInline = CapturesInlineDeclarations(definition.Kind) ? [] : null;
                string? authoredHighlightLanguage = null;
                string? authoredHighlightPalette = null;
                foreach (var property in definition.Properties)
                {
                    if ((definition.Kind is "listview" or "listbox") && property.Key == "model") continue;
                    if (definition.Kind == "slider" && registry.Kinds["slider"].BuiltInSlider && (property.Key is "minimum" or "maximum")) continue;
                    if (definition.Kind == "textarea" && registry.Kinds[definition.Kind].BuiltInTextEditor)
                    {
                        if (property.Key == "highlight-language") { authoredHighlightLanguage = (string)property.Value.Value!; continue; }
                        if (property.Key == "highlight-palette") { authoredHighlightPalette = (string)property.Value.Value!; continue; }
                    }
                    var propertyDefinition = registry.Properties[(definition.Kind, property.Key)];
                    try { propertyDefinition.Set(element, property.Value); }
                    catch (Exception callbackError)
                    {
                        try { RequireCurrentFactoryOwnership(element); }
                        catch (Exception ownershipError)
                        {
                            throw new AggregateException("Compiled metadata callback failed after changing control ownership.",
                                callbackError, ownershipError);
                        }
                        throw;
                    }
                    RequireCurrentFactoryOwnership(element);
                    if (initialFocusTarget is null && propertyDefinition.IsAutofocusMarker)
                        initialFocusTarget = element as Control ??
                            throw new InvalidDataException("The compiled autofocus node did not create a control.");
                    if (registry.SupportsAuthoredMenus && property.Key == "authored-menu")
                    {
                        if (element is not Button header) throw new InvalidDataException("Authored menu metadata requires a Button header.");
                        authoredMenus ??= [];
                        authoredMenus.Add(new AuthoredMenuBinding(header, loadingMetadata.GetAuthoredMenu(i)));
                    }
                }
                if (authoredHighlightLanguage is not null)
                {
                    TextEditor editor = (TextEditor)element;
                    TextEditorLanguage language = authoredHighlightLanguage switch
                    {
                        "csharp" => TextEditorLanguage.CSharp,
                        "html" => TextEditorLanguage.Html,
                        "css" => TextEditorLanguage.Css,
                        _ => throw new InvalidDataException("A compiled textarea highlight-language is invalid.")
                    };
                    editor.Highlighting = authoredHighlightPalette switch
                    {
                        null or "theme" => TextEditorHighlighting.FollowTheme(language),
                        "light" => TextEditorHighlighting.GetBuiltIn(language, TextEditorHighlightingPalette.Light),
                        "dark" => TextEditorHighlighting.GetBuiltIn(language, TextEditorHighlightingPalette.Dark),
                        _ => throw new InvalidDataException("A compiled textarea highlight-palette is invalid.")
                    };
                }
                if (definition.Kind == "listview" && element.InlineStyle.Declarations.Count != 0)
                    throw new InvalidDataException("A ListView property setter cannot add outer inline styles.");
                if (definition.Kind == "scrollpanel" && element.InlineStyle.Declarations.Count != 0)
                    throw new InvalidDataException("A ScrollPanel height setter cannot add outer inline styles.");
                for (var declarationIndex = 0; declarationIndex < definition.InlineStyle.Count; declarationIndex++)
                {
                    var declaration = definition.InlineStyle[declarationIndex];
                    if (declaration.DeclarationKind == CompiledStyleDeclarationKind.Typed)
                    {
                        var compiledDeclaration = (IStyleDeclaration)registry.Styles[declaration.Key].MakeDeclaration(declaration.Keyword, declaration.Value, declaration.Important);
                        element.InlineStyle.AddTypedFromCompiled(compiledDeclaration);
                        expectedInline?.Add(compiledDeclaration);
                    }
                    else
                    {
                        var compiledDeclaration = (AuthoredCssDeclaration)registry.MakeDeclaration(declaration,
                            styleSources?.GetValueOrDefault(new(CompiledSourceRecordKind.InlineDeclaration, i, declarationIndex)),
                            $"inline:{i}:{declarationIndex}");
                        element.InlineStyle.AddAuthoredFromCompiled(compiledDeclaration);
                        expectedInline?.Add(compiledDeclaration);
                    }
                }
                if (definition.Kind == "listview")
                    listViewInlineStyles[i] = element.InlineStyle.Declarations.ToArray();
                if (definition.Kind == "scrollpanel")
                    scrollPanelInlineStyles[i] = expectedInline!.ToArray();
                if (expectedInline is not null) expectedInlineDeclarations[i] = expectedInline.AsReadOnly();
                if (definition.Kind != "combobox")
                    foreach (var binding in definition.Events)
                        registry.Events[(definition.Kind, binding.EventKey)].Subscribe(element, handlerMap[binding.HandlerKey]);
            }

            foreach (int i in NodesOfKind("scrollbar"))
            {
                CompiledNodeDefinition definition = description.Nodes[i];
                int targetIndex = loadingMetadata.GetScrollBarTarget(i);
                ScrollViewport viewport = (ScrollViewport)created[targetIndex]!;
                ScrollBarOrientation orientation = (string)definition.Properties.Single(property => property.Key == "orientation").Value.Value! == "vertical"
                    ? ScrollBarOrientation.Vertical : ScrollBarOrientation.Horizontal;
                var kind = registry.Kinds["scrollbar"];
                UiElement returned = kind.BuiltInScrollBar && kind.DerivedFactory is null
                    ? new ScrollBar(viewport, orientation)
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id,
                        new CompiledControlConstructionData.ScrollBar(viewport, orientation))) ?? throw new InvalidOperationException("Kind 'scrollbar' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null || createdSet.Contains(returned))
                    throw new InvalidOperationException("The reserved 'scrollbar' kind must return a fresh actual ScrollBar.");
                created[i] = returned;
                createdSet.Add(returned);
                if (returned is not ScrollBar bar || !kind.Matches(returned) ||
                    bar.InternalChildren.Count != 0 || bar.Tag is not null || bar.Id is not null || bar.Classes.Count != 1 ||
                    !bar.Classes.Contains("gubb-scrollbar", StringComparer.Ordinal) || bar.InlineStyle.Declarations.Count != 0 || bar.LocalStyle.Entries.Any())
                    throw new InvalidOperationException("The reserved 'scrollbar' kind must return a fresh actual ScrollBar with an empty authored leaf and constructor defaults.");
                if (!ReferenceEquals(bar.Viewport, viewport) || bar.Orientation != orientation)
                    throw new InvalidOperationException("The reserved 'scrollbar' factory must return a ScrollBar bound to the expected fresh viewport and orientation.");
                if (definition.Tag is not null) bar.Tag = definition.Tag;
                bar.Id = definition.Id;
                var classes = definition.Classes.Contains("gubb-scrollbar", StringComparer.Ordinal) ? definition.Classes : definition.Classes.Append("gubb-scrollbar");
                bar.SetClasses(classes);
                foreach (var property in definition.Properties) registry.Properties[(definition.Kind, property.Key)].Set(bar, property.Value);
                for (int declarationIndex = 0; declarationIndex < definition.InlineStyle.Count; declarationIndex++)
                {
                    CompiledStyleValue declaration = definition.InlineStyle[declarationIndex];
                    if (declaration.DeclarationKind == CompiledStyleDeclarationKind.Typed)
                        bar.InlineStyle.AddTypedFromCompiled((IStyleDeclaration)registry.Styles[declaration.Key].MakeDeclaration(declaration.Keyword, declaration.Value, declaration.Important));
                    else
                        bar.InlineStyle.AddAuthoredFromCompiled((AuthoredCssDeclaration)registry.MakeDeclaration(declaration,
                            styleSources?.GetValueOrDefault(new(CompiledSourceRecordKind.InlineDeclaration, i, declarationIndex)),
                            $"inline:{i}:{declarationIndex}"));
                }
            }

            CheckSelectsAndInitialiseTabViews();

            StyleSheet styleSheet = CreateStyleSheet(description, registry, styleSources);

            CompletePendingModels();

            for (var i = 0; i < description.Nodes.Count; i++)
            {
                var definition = description.Nodes[i];
                if (definition.Kind == "tabview") continue;
                if (definition.Kind == "splitcontainer")
                {
                    foreach (CompiledContent.Node pane in definition.Content)
                        ExpectedParent(pane.Index)!.AddChild(created[pane.Index]!);
                    continue;
                }
                UiElement contentParent = ResolveContentParent(i, contentIndex: 0);
                if (definition.Kind == "label")
                {
                    string labelText = string.Concat(definition.Content.OfType<CompiledContent.Text>().Select(text => text.Value));
                    try { PlainLabelAdmission.ValidateText(labelText, "compiled label text"); }
                    catch (ArgumentException error)
                    { throw new InvalidDataException($"Compiled Label node {i} has invalid text: {error.Message}", error); }
                }
                foreach (var content in definition.Content)
                {
                    if (content is CompiledContent.Node child)
                    {
                        contentParent.AddChild(created[child.Index]!);
                        if (description.Nodes[child.Index].Kind == "togglebutton") expectedToggleParents[child.Index] = contentParent;
                    }
                    else if (content is CompiledContent.Text text)
                    {
                        var textNode = new UiText(text.Value);
                        if (definition.Kind == "togglebutton")
                        {
                            createdSet.Add(textNode);
                            originalToggleButtonTexts[i] = textNode;
                        }
                        contentParent.AddChild(textNode);
                    }
                }
            }
            foreach (int i in radioButtonIndexes)
            {
                var definition = description.Nodes[i];
                RadioButton radio = (RadioButton)created[i]!;
                string key = (string)definition.Properties.Single(property => property.Key == "group-key").Value.Value!;
                bool expectedChecked = definition.Properties.FirstOrDefault(property => property.Key == "is-checked") is { } checkedProperty &&
                    (bool)checkedProperty.Value.Value!;
                bool expectedEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled") is not { } enabledProperty ||
                    (bool)enabledProperty.Value.Value!;
                bool expectedTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is not { } tabStopProperty ||
                    (bool)tabStopProperty.Value.Value!;
                IReadOnlyList<object> expectedInline = expectedInlineDeclarations[i] ??
                    throw new InvalidDataException("A compiled RadioButton has no captured inline style declarations.");
                if (radio.IsDisposed || radio.OwnerThreadId.HasValue || !ReferenceEquals(radio.Parent, ExpectedParent(i)) ||
                    !ReferenceEquals(radio.Group, radioGroups[key]) || !radio.Group.IsLiveMember(radio) || radio.Group.SelectedButton is not null ||
                    radio.CompiledInitialChecked != expectedChecked || radio.Tag != "input" || radio.Id != definition.Id ||
                    !definition.Classes.Append("gubb-choice").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                        .SequenceEqual(radio.Classes.Order(StringComparer.Ordinal), StringComparer.Ordinal) ||
                    radio.IsEnabled != expectedEnabled || radio.IsTabStop != expectedTabStop || radio.InternalChildren.Count != 0 ||
                    radio.InlineStyle.Declarations.Count != expectedInline.Count ||
                    !radio.InlineStyle.Declarations.Zip(expectedInline).All(pair => ReferenceEquals(pair.First, pair.Second)))
                    throw new InvalidDataException("The loaded RadioButton group, initial selection, metadata, or authored parent changed during preparation.");
            }
            foreach (int i in NodesOfKind("toolbar"))
            {
                var definition = description.Nodes[i];
                if (created[i] is not ToolBar toolbar || expectedInlineDeclarations[i] is not { } expectedInline ||
                    !ToolBarMatchesCompiled(toolbar, definition,
                        definition.Content.Cast<CompiledContent.Node>().Select(child => (Button)created[child.Index]!).ToArray(),
                        expectedInline, ExpectedParent(i)))
                    throw new InvalidDataException("The loaded ToolBar or its direct Button children changed during preparation.");
            }
            ResolveLabelTargets(instance!, useDefaultRegistry);
            foreach (int i in NodesOfKind("scrollbar"))
            {
                CompiledNodeDefinition definition = description.Nodes[i];
                int targetIndex = loadingMetadata.GetScrollBarTarget(i);
                ScrollBar bar = (ScrollBar)created[i]!;
                ScrollViewport viewport = (ScrollViewport)created[targetIndex]!;
                ScrollBarOrientation orientation = (string)definition.Properties.Single(property => property.Key == "orientation").Value.Value! == "vertical"
                    ? ScrollBarOrientation.Vertical : ScrollBarOrientation.Horizontal;
                if (bar.IsDisposed || !ReferenceEquals(bar.Parent, ExpectedParent(i)) || !ReferenceEquals(bar.Viewport, viewport) ||
                    bar.Orientation != orientation || bar.Tag != definition.Tag || bar.Id != definition.Id ||
                    !bar.Classes.Order(StringComparer.Ordinal).SequenceEqual(definition.Classes.Append("gubb-scrollbar").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal))
                    throw new InvalidDataException("The loaded ScrollBar, borrowed ScrollViewport reference, orientation, or authored parent changed during preparation.");
            }
            foreach (int i in NodesOfKind("numericupdown"))
                ((NumericUpDown)created[i]!).VerifyCompiledInitialisation();
            foreach (int i in NodesOfKind("treeview"))
            {
                var tree = (TreeView)created[i]!;
                var definition = description.Nodes[i];
                string model = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                bool? isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled") is { } enabledProperty
                    ? (bool)enabledProperty.Value.Value! : null;
                bool? isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is { } tabStopProperty
                    ? (bool)tabStopProperty.Value.Value! : null;
                if (!tree.CompiledModelMatches(model, isEnabled, isTabStop))
                    throw new InvalidDataException("The loaded TreeView model or generated visual scaffold changed during preparation.");
            }
            foreach (int i in NodesOfKind("listbox"))
            {
                var list = (ListBox)created[i]!;
                var definition = description.Nodes[i];
                string model = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                bool isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled")?.Value.Value is not false;
                bool isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop")?.Value.Value is not false;
                if (!list.CompiledModelMatches(model, isEnabled, isTabStop))
                    throw new InvalidDataException("The loaded ListBox model or generated visual scaffold changed during preparation.");
                list.ReleaseCompiledSeedIdentity();
            }
            foreach (int i in NodesOfKind("listview"))
            {
                var definition = description.Nodes[i];
                var view = (ListView)created[i]!;
                ListViewCompiledModel model = ListViewCompiledModel.Parse((string)definition.Properties.Single(property => property.Key == "model").Value.Value!);
                bool isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled")?.Value.Value is not false;
                bool isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop")?.Value.Value is not false;
                if (!view.CompiledStateMatches(listViewCaptures[i]!, model, definition.Id, definition.Classes, listViewInlineStyles[i]!,
                    ExpectedParentIndex(i), ExpectedParent(i), isEnabled, isTabStop))
                    throw new InvalidDataException("The loaded ListView tuple, interaction state, original private parts, or authored parent changed during preparation.");
            }
            foreach (int i in NodesOfKind("linklabel"))
            {
                var definition = description.Nodes[i];
                string text = (string)definition.Properties[0].Value.Value!;
                if (created[i] is not LinkLabel linkLabel || originalLinkLabelTextNodes[i] is not { } originalText ||
                    !linkLabel.CompiledTextAndOriginalChildMatch(originalText, text))
                    throw new InvalidDataException("The loaded LinkLabel text or original private text child changed during preparation.");
            }
            VerifyLoadedToggleButtons();
            foreach (int i in NodesOfKind("combobox"))
                VerifyLoadedComboBox((ComboBox)created[i]!, description.Nodes[i], ExpectedParent(i) ??
                    throw new InvalidDataException("A compiled ComboBox has no authored parent."));
            VerifyLoadedExpanders();
            foreach (int i in NodesOfKind("colourfield"))
            {
                var definition = description.Nodes[i];
                var colourField = (ColourField)created[i]!;
                var model = new ColourField.CompiledModel(definition.Properties.Count == 0
                    ? string.Empty
                    : (string)definition.Properties[0].Value.Value!);
                if (!colourField.CompiledStateMatches(colourFieldCaptures[i], model, definition.Id, definition.Classes, ExpectedParent(i)))
                    throw new InvalidDataException("The loaded ColourField, its owned Editor and Swatch, or its passive preview changed during preparation.");
            }
            foreach (int i in NodesOfKind("scrollpanel"))
            {
                var definition = description.Nodes[i];
                var panel = (ScrollPanel)created[i]!;
                double height = (double)definition.Properties.Single(property => property.Key == "viewport-height").Value.Value!;
                UiElement expectedParent = ExpectedParent(i) ?? throw new InvalidDataException("A compiled ScrollPanel requires an authored parent.");
                UiNode[] expectedChildren = definition.Content.Cast<CompiledContent.Node>().Select(child => created[child.Index]!).ToArray();
                UiElement contentRoot = panel.Content;
                if (!panel.HasCompiledScaffold(scrollPanelParts[i], height, requireFresh: false) || !ReferenceEquals(panel.Parent, expectedParent) || panel.Id != definition.Id ||
                    !definition.Classes.Order(StringComparer.Ordinal).SequenceEqual(panel.Classes.Order(StringComparer.Ordinal), StringComparer.Ordinal) ||
                    !panel.InlineStyle.Declarations.Zip(scrollPanelInlineStyles[i]!).All(pair => ReferenceEquals(pair.First, pair.Second)) ||
                    panel.InlineStyle.Declarations.Count != scrollPanelInlineStyles[i]!.Length || contentRoot.InternalChildren.Count != expectedChildren.Length ||
                    expectedChildren.Where((child, index) => !ReferenceEquals(contentRoot.InternalChildren[index], child) || !ReferenceEquals(child.Parent, contentRoot)).Any())
                    throw new InvalidDataException("The loaded ScrollPanel scaffold, metadata, parent, styles, or authored child order changed during preparation.");
            }
            foreach (int i in NodesOfKind("datepicker"))
            {
                var definition = description.Nodes[i];
                var picker = (DatePicker)created[i]!;
                var expectedParent = ExpectedParent(i);
                var expectedInline = expectedInlineDeclarations[i] ?? throw new InvalidDataException("A compiled DatePicker has no captured inline style declarations.");
                if (expectedParent is null || picker.IsDisposed || !ReferenceEquals(picker.Parent, expectedParent) ||
                    !picker.HasCompiledInitialDateState(datePickerInitialDates[i]!.Value, requireFresh: false) ||
                    picker.Tag != definition.Tag || picker.Id != definition.Id ||
                    !definition.Classes.Order(StringComparer.Ordinal).SequenceEqual(picker.Classes.Order(StringComparer.Ordinal), StringComparer.Ordinal) ||
                    picker.InlineStyle.Declarations.Count != expectedInline.Count ||
                    !picker.InlineStyle.Declarations.Zip(expectedInline).All(pair => ReferenceEquals(pair.First, pair.Second)))
                    throw new InvalidDataException("The loaded DatePicker, its original button, authored initial date, or metadata changed during preparation.");
            }
            foreach (int i in NodesOfKind("calendar"))
            {
                var definition = description.Nodes[i];
                Calendar calendar = (Calendar)created[i]!;
                CalendarCompiledModel model = calendarModels[i] ?? throw new InvalidDataException("A compiled Calendar has no captured model.");
                UiElement? expectedParent = ExpectedParent(i);
                IReadOnlyList<object> expectedInline = expectedInlineDeclarations[i] ?? throw new InvalidDataException("A compiled Calendar has no captured inline style declarations.");
                if (expectedParent is null || calendar.IsDisposed || !ReferenceEquals(calendar.Parent, expectedParent) ||
                    !calendar.HasCompiledModelState(model.DisplayMonth, model.SelectedDate) || !calendar.HasCompiledScaffold ||
                    calendar.Tag != definition.Tag || calendar.Id != definition.Id ||
                    !definition.Classes.Order(StringComparer.Ordinal).SequenceEqual(calendar.Classes.Order(StringComparer.Ordinal), StringComparer.Ordinal) ||
                    calendar.InlineStyle.Declarations.Count != expectedInline.Count ||
                    !calendar.InlineStyle.Declarations.Zip(expectedInline).All(pair => ReferenceEquals(pair.First, pair.Second)))
                    throw new InvalidDataException("The loaded Calendar, its original parts, authored model, or metadata changed during preparation.");
            }
            if (hasRadioButtons)
            {
                radioOwner!.VerifyOwnerThread();
                if (radioOwner.OwnerThreadId.HasValue || radioOwner.Parent is not null)
                    throw new InvalidOperationException("The PrepareForRoot owner must remain live and unattached during preparation.");
                foreach (int i in radioButtonIndexes)
                {
                    var radio = (RadioButton)created[i]!;
                    if (radio.CompiledInitialChecked) radio.Group.SetSelection(radio, notify: false);
                }
            }
            foreach (int i in NodesOfKind("combobox"))
            {
                CompiledNodeDefinition definition = description.Nodes[i];
                ComboBox combo = (ComboBox)created[i]!;
                foreach (CompiledEventBinding binding in definition.Events)
                    registry.Events[(definition.Kind, binding.EventKey)].Subscribe(combo, handlerMap[binding.HandlerKey]);
            }
            IReadOnlyList<UiElement>? designerNodeIndex = null;
            if (includeDesignerNodeIndex)
            {
                var elements = new UiElement[created.Length];
                for (int i = 0; i < created.Length; i++)
                    elements[i] = created[i] as UiElement ?? throw new InvalidDataException("A prepared Designer node has no runtime element.");
                designerNodeIndex = Array.AsReadOnly(elements);
            }
            var prepared = new PreparedUi(instance!, styleSheet, initialFocusTarget, authoredMenus, designerNodeIndex);
            foreach (int i in NodesOfKind("treeview"))
                ((TreeView)created[i]!).ReleaseCompiledRollbackScaffold();
            return prepared;
        }
        catch (Exception primaryError)
        {
            var toggleCleanupFailures = new List<Exception>();
            if (rejectedFactoryCleanupFailure is not null) toggleCleanupFailures.Add(rejectedFactoryCleanupFailure);
            var attemptedStagedDisposals = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            rollbackCreatedIndexes = new Dictionary<UiNode, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < created.Length; i++)
                if (created[i] is { } node) rollbackCreatedIndexes.TryAdd(node, i);
            rollbackParentLinkRevisions = new Dictionary<UiNode, long>(ReferenceEqualityComparer.Instance);
            foreach (UiNode node in createdSet)
                if (!IsCapturedComponentNode(node)) rollbackParentLinkRevisions.TryAdd(node, node.ParentLinkRevision);
            rollbackToggleCaptionParents = new Dictionary<UiText, UiElement?>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < originalToggleButtonTexts.Length; i++)
                if (originalToggleButtonTexts[i] is { } textNode)
                    rollbackToggleCaptionParents.TryAdd(textNode, expectedToggleParents[i]);
            rollbackExpectedChildren = new Dictionary<UiNode, List<UiNode>>(ReferenceEqualityComparer.Instance);
            rollbackOwnershipUncertain = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            foreach ((UiNode node, int index) in rollbackCreatedIndexes)
            {
                try
                {
                    if (!IsCapturedComponentNode(node) && ExpectedParent(index) is { } parent && createdSet.Contains(parent))
                        AddExpectedRollbackChild(parent, node);
                }
                catch { rollbackOwnershipUncertain.Add(node); }
            }
            foreach ((UiText textNode, UiElement? parent) in rollbackToggleCaptionParents)
                if (parent is not null && createdSet.Contains(parent)) AddExpectedRollbackChild(parent, textNode);
            UiNode[] stagedRoots = CaptureStagedRoots(toggleCleanupFailures);
            foreach (RadioButtonGroup group in radioGroups.Values)
            {
                try { group.Dispose(); } catch (Exception error) { toggleCleanupFailures.Add(error); }
            }

            if (hasCapturedScrollPanel)
            {
                ProtectCapturedScrollPanelBranches();
                ProtectToggleBranches();
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                if (toggleOwnershipFailures.Count != 0 || toggleCleanupFailures.Count != 0)
                    throw new AggregateException("Compiled UI preparation failed; independent staged cleanup also reported errors.",
                        new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primaryError).Throw();
                throw;
            }

            bool unsafeToggleCleanup = false;
            if (toggleOwnershipUnsafe)
            {
                ProtectToggleBranches(forceProtect: true);
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                throw new AggregateException(
                    "Compiled UI preparation failed after ToggleButton ownership became unsafe; its branch was preserved while independent roots were retired where safe.",
                    new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
            }

            // Check every live reserved control before changing any child or disposing any created root.
            if (!AllToggleOwnershipMatches(toggleCleanupFailures))
            {
                ProtectToggleBranches();
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                throw new AggregateException(
                    "Compiled UI preparation failed after ToggleButton ownership changed or became uninspectable; its branch was preserved while independent roots were retired where safe.",
                    new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
            }

            for (var i = 0; i < created.Length; i++)
            {
                // A rejected factory candidate may already have had its one local cleanup attempt.
                if (description.Nodes[i].Kind != "togglebutton" || created[i] is not ToggleButton toggleButton) continue;
                UiNode[] actualChildren;
                try
                {
                    if (toggleButton.IsDisposed) continue;
                    actualChildren = toggleButton.InternalChildren.ToArray();
                }
                catch (Exception error)
                {
                    toggleCleanupFailures.Add(error);
                    unsafeToggleCleanup = true;
                    continue;
                }
                foreach (UiNode child in actualChildren)
                {
                    if (createdSet.Contains(child)) continue;
                    if (skipDispose.Contains(toggleButton)) break;
                    try
                    {
                        if (toggleButton.IsDisposed) break;
                        if (!HasExpectedToggleOwnership(i, toggleButton))
                        {
                            toggleOwnershipUnsafe = true;
                            toggleCleanupFailures.Add(new InvalidOperationException(
                                "ToggleButton ownership changed before graft cleanup; further cleanup was skipped."));
                            break;
                        }
                    }
                    catch (Exception error)
                    {
                        toggleOwnershipUnsafe = true;
                        toggleCleanupFailures.Add(error);
                        break;
                    }
                    if (skipDispose.Contains(toggleButton)) break;
                    if (skipDispose.Contains(child)) continue;
                    try { toggleButton.RemoveChild(child); }
                    catch (Exception error) { toggleCleanupFailures.Add(error); }
                    if (skipDispose.Contains(toggleButton)) break;
                    try
                    {
                        if (!HasExpectedToggleOwnership(i, toggleButton))
                        {
                            toggleOwnershipUnsafe = true;
                            toggleCleanupFailures.Add(new InvalidOperationException(
                                "ToggleButton ownership changed during graft cleanup; further cleanup was skipped."));
                        }
                    }
                    catch (Exception error)
                    {
                        toggleOwnershipUnsafe = true;
                        toggleCleanupFailures.Add(error);
                    }
                    if (toggleOwnershipUnsafe) break;
                }
                if (toggleOwnershipUnsafe) break;
                try
                {
                    if (!toggleButton.IsDisposed && !HasExpectedToggleOwnership(i, toggleButton))
                    {
                        toggleOwnershipUnsafe = true;
                        toggleCleanupFailures.Add(new InvalidOperationException(
                            "ToggleButton ownership changed after graft cleanup; recursive cleanup was skipped."));
                    }
                    else if (!toggleButton.IsDisposed && toggleButton.InternalChildren.Any(child => !createdSet.Contains(child)))
                    {
                        unsafeToggleCleanup = true;
                        toggleCleanupFailures.Add(new InvalidOperationException("A ToggleButton retained an unknown child; recursive UI cleanup was skipped to preserve foreign ownership."));
                    }
                }
                catch (Exception error)
                {
                    toggleCleanupFailures.Add(error);
                    unsafeToggleCleanup = true;
                }
            }
            if (!AllToggleOwnershipMatches(toggleCleanupFailures))
            {
                ProtectToggleBranches();
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                throw new AggregateException(
                    "Compiled UI preparation failed after ToggleButton ownership changed or became uninspectable; its branch was preserved while independent roots were retired where safe.",
                    new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
            }
            bool liveToggleRemains = false;
            var toggleLivenessFailures = new List<Exception>();
            for (var i = 0; i < created.Length; i++)
            {
                if (description.Nodes[i].Kind != "togglebutton") continue;
                ToggleButton? toggleButton = originalToggleButtons[i] ?? created[i] as ToggleButton;
                if (toggleButton is null) continue;
                try
                {
                    if (!toggleButton.IsDisposed) liveToggleRemains = true;
                }
                catch (Exception error)
                {
                    liveToggleRemains = true;
                    toggleLivenessFailures.Add(error);
                }
            }
            if (liveToggleRemains)
            {
                ProtectToggleBranches(forceProtect: true);
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                throw new AggregateException(
                    "Compiled UI preparation failed and ToggleButton branch cleanup is incomplete; its branch was preserved while independent roots were retired where safe.",
                    new[] { primaryError }
                        .Concat(toggleOwnershipFailures)
                        .Concat(toggleCleanupFailures)
                        .Concat(toggleLivenessFailures)
                        .Append(new InvalidOperationException("A captured ToggleButton remains live or its liveness cannot be confirmed after graft cleanup.")));
            }
            if (unsafeToggleCleanup)
            {
                foreach (UiText? textNode in originalToggleButtonTexts)
                {
                    if (textNode is null || skipDispose.Contains(textNode)) continue;
                    try
                    {
                        if (!textNode.IsDisposed && textNode.Parent is null && attemptedStagedDisposals.Add(textNode)) textNode.Dispose();
                    }
                    catch (Exception error)
                    {
                        toggleCleanupFailures.Add(error);
                    }
                }
                ProtectToggleBranches(forceProtect: true);
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                throw new AggregateException(
                    "Compiled UI preparation failed and ToggleButton recursive cleanup was unsafe; its branch was preserved while independent roots were retired where safe.",
                    new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
            }
            for (int i = 0; i < created.Length; i++)
                if (created[i] is ListView listView && !IsCapturedComponentNode(listView))
                {
                    if (skipDispose.Contains(listView)) continue;
                    try { listView.CleanupFailedCompiledLoad(listViewCaptures.Length == 0 ? null : listViewCaptures[i]); }
                    catch (Exception error) { toggleCleanupFailures.Add(error); }
                }
            for (int i = 0; i < created.Length; i++)
                if (created[i] is ComboBox combo && !IsCapturedComponentNode(combo))
                {
                    if (skipDispose.Contains(combo)) continue;
                    try { combo.DetachFromForeignParent(createdSet); }
                    catch (Exception error) { toggleCleanupFailures.Add(error); }
                    if (skipDispose.Contains(combo)) continue;
                    try { combo.CleanupFailedCompiledLoad(); }
                    catch (Exception error) { toggleCleanupFailures.Add(error); }
                }
            for (int i = 0; i < created.Length; i++)
            {
                if (created[i] is not ToolBar toolbar || IsCapturedComponentNode(toolbar) || toolbar.IsDisposed) continue;
                if (skipDispose.Contains(toolbar)) continue;
                foreach (UiNode child in toolbar.InternalChildren.ToArray())
                    if (!createdSet.Contains(child))
                    {
                        if (skipDispose.Contains(toolbar)) break;
                        if (skipDispose.Contains(child)) continue;
                        try { toolbar.RemoveChild(child); }
                        catch (Exception error) { toggleCleanupFailures.Add(error); }
                    }
            }
            for (int i = 0; i < created.Length; i++)
                if (created[i] is NumericUpDown numeric && !IsCapturedComponentNode(numeric))
                {
                    if (skipDispose.Contains(numeric)) continue;
                    try { numeric.CleanupFailedCompiledInitialisation(); }
                    catch (Exception error) { toggleCleanupFailures.Add(error); }
                }
            for (int i = 0; i < created.Length; i++)
            {
                if (created[i] is not TreeView tree || IsCapturedComponentNode(tree)) continue;
                try
                {
                    if (skipDispose.Contains(tree)) continue;
                    UiElement? expectedParent = tree.Parent is null ? null : ExpectedParent(i);
                    if (!tree.CleanupFailedCompiledLoad(expectedParent)) ProtectCreatedAncestors([tree]);
                }
                catch (Exception error)
                {
                    ProtectCreatedAncestors([tree]);
                    toggleCleanupFailures.Add(error);
                }
            }
            for (int i = 0; i < created.Length; i++)
                if (created[i] is ListBox list && !IsCapturedComponentNode(list))
                {
                    if (skipDispose.Contains(list)) continue;
                    try { list.CleanupFailedCompiledLoad(); }
                    catch (Exception error) { toggleCleanupFailures.Add(error); }
                }
            for (int i = 0; i < created.Length; i++)
                if (created[i] is ColourField colourField && !IsCapturedComponentNode(colourField))
                {
                    UiNode[] preserved;
                    if (skipDispose.Contains(colourField)) continue;
                    try { preserved = colourField.CleanupFailedCompiledLoad(colourFieldCaptures.Length == 0 ? default : colourFieldCaptures[i], createdSet); }
                    catch (Exception error)
                    {
                        toggleCleanupFailures.Add(error);
                        preserved = [colourField];
                    }
                    ProtectCreatedAncestors(preserved);
                }
            if (!AllToggleOwnershipMatches(toggleCleanupFailures))
            {
                ProtectToggleBranches();
                RetireStagedRoots(stagedRoots, attemptedStagedDisposals, toggleCleanupFailures);
                throw new AggregateException(
                    "Compiled UI preparation failed after ToggleButton ownership changed or became uninspectable; its branch was preserved while independent roots were retired where safe.",
                    new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
            }
            foreach (UiNode? node in created)
            {
                if (node is null || node.IsDisposed || skipDispose.Contains(node) || attemptedStagedDisposals.Contains(node)) continue;
                if (ReferenceEquals(node, rejectedStagedBarChart))
                {
                    bool safeChart;
                    try { safeChart = node.ParentLinkRevision == 0 && IsSafeStagedRoot(node); }
                    catch (Exception error)
                    {
                        ProtectCreatedAncestors([node]);
                        toggleCleanupFailures.Add(error);
                        continue;
                    }
                    if (!safeChart)
                    {
                        ProtectCreatedAncestors([node]);
                        continue;
                    }
                }
                bool containsComponent;
                try { containsComponent = ContainsCapturedComponentNode(node); }
                catch (Exception error)
                {
                    ProtectCreatedAncestors([node]);
                    toggleCleanupFailures.Add(error);
                    continue;
                }
                if (containsComponent)
                {
                    try
                    {
                        if (!IsCurrentLoaderOwnedTree(node)) continue;
                    }
                    catch (Exception error)
                    {
                        ProtectCreatedAncestors([node]);
                        toggleCleanupFailures.Add(error);
                        continue;
                    }
                }
                if (IsCapturedComponentNode(node))
                {
                    try
                    {
                        if (!IsCurrentComponentOwnedNode(node)) continue;
                    }
                    catch (Exception error)
                    {
                        ProtectCreatedAncestors([node]);
                        toggleCleanupFailures.Add(error);
                        continue;
                    }
                }
                attemptedStagedDisposals.Add(node);
                try { node.Dispose(); }
                catch (Exception error) { toggleCleanupFailures.Add(error); }
            }
            foreach (UiText? textNode in originalToggleButtonTexts)
            {
                if (textNode is null || skipDispose.Contains(textNode)) continue;
                try
                {
                    if (!textNode.IsDisposed && textNode.Parent is null && attemptedStagedDisposals.Add(textNode)) textNode.Dispose();
                }
                catch (Exception error) { toggleCleanupFailures.Add(error); }
            }
            RetireDetachedComponentNodes(attemptedStagedDisposals, toggleCleanupFailures);
            if (toggleCleanupFailures.Count != 0 || toggleOwnershipFailures.Count != 0)
                throw new AggregateException("Compiled UI preparation failed and ToggleButton cleanup reported errors.",
                    new[] { primaryError }.Concat(toggleOwnershipFailures).Concat(toggleCleanupFailures));
            throw;
        }

        // The index is complete before these spans are used.
        ReadOnlySpan<int> NodesOfKind(string kind) => CollectionsMarshal.AsSpan(specialisedNodes?.GetValueOrDefault(kind));

        T[] CapturesFor<T>(string kind) => NodesOfKind(kind).IsEmpty ? [] : new T[description.Nodes.Count];

        static bool CapturesInlineDeclarations(string kind) => kind is "toolbar" or "scrollpanel" or "datepicker" or "calendar" or "radiobutton";

        void CheckSelectsAndInitialiseTabViews()
        {
            foreach (int i in NodesOfKind("select"))
            {
                var definition = description.Nodes[i];
                string options = (string)definition.Properties.First(property => property.Key == "options").Value.Value!;
                if (created[i] is not DropDownList dropDown || dropDown.IsDisposed || dropDown.OwnerThreadId.HasValue ||
                    dropDown.Parent is not null || dropDown.IsPendingCompiledLoad || !dropDown.StagedMetadataMatches(options))
                    throw new InvalidDataException("The registered select factory or metadata setter did not preserve the compiled descriptor.");
            }

            foreach (int i in NodesOfKind("tabview"))
            {
                var definition = description.Nodes[i];
                var tabView = (TabView)created[i]!;
                string titles = (string)definition.Properties.First(property => property.Key == "page-titles").Value.Value!;
                var selectedProperty = definition.Properties.FirstOrDefault(property => property.Key == "selected-index");
                double? selectedIndex = selectedProperty is null ? null : (double)selectedProperty.Value.Value!;
                bool? showCloseButtons = definition.Properties.FirstOrDefault(property => property.Key == "show-close-buttons") is { } closeProperty
                    ? (bool)closeProperty.Value.Value! : null;
                bool? allowReordering = definition.Properties.FirstOrDefault(property => property.Key == "allow-reordering") is { } reorderProperty
                    ? (bool)reorderProperty.Value.Value! : null;
                if (tabView.IsDisposed || tabView.OwnerThreadId.HasValue || tabView.Parent is not null ||
                    !tabView.IsPendingCompiledLoad || !tabView.StagedMetadataMatches(titles, selectedIndex, showCloseButtons, allowReordering))
                    throw new InvalidDataException("The registered TabView factory or metadata setters did not preserve the compiled descriptor.");
                var pages = definition.Content.Cast<CompiledContent.Node>()
                    .Select(child => (UiElement)created[child.Index]!).ToArray();
                tabView.InitializeFromCompiled(pages);
            }
        }

        void CompletePendingModels()
        {
            foreach (int i in NodesOfKind("numericupdown"))
            {
                var definition = description.Nodes[i];
                var numeric = (NumericUpDown)created[i]!;
                decimal value = (decimal)definition.Properties.Single(property => property.Key == "value").Value.Value!;
                decimal minimum = (decimal)definition.Properties.Single(property => property.Key == "minimum").Value.Value!;
                decimal maximum = (decimal)definition.Properties.Single(property => property.Key == "maximum").Value.Value!;
                decimal increment = (decimal)definition.Properties.Single(property => property.Key == "increment").Value.Value!;
                bool? isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled") is { } enabledProperty
                    ? (bool)enabledProperty.Value.Value! : null;
                bool? isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is { } tabStopProperty
                    ? (bool)tabStopProperty.Value.Value! : null;
                if (numeric.IsDisposed || numeric.OwnerThreadId.HasValue || numeric.Parent is not null ||
                    !registry.Kinds[definition.Kind].Matches(numeric) || !numeric.IsPendingCompiled || !numeric.HasCompleteCompiledTuple ||
                    !numeric.HasCompiledTuple(value, minimum, maximum, increment) || !numeric.HasCompiledState(isEnabled, isTabStop) ||
                    !numeric.HasPristineCompiledScaffold())
                    throw new InvalidDataException("The registered NumericUpDown factory or property setters did not preserve the pending descriptor and scaffold.");
                numeric.CompleteCompiledInitialisation();
            }

            foreach (int i in NodesOfKind("treeview"))
            {
                var definition = description.Nodes[i];
                var tree = (TreeView)created[i]!;
                string model = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                bool? isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled") is { } enabledProperty
                    ? (bool)enabledProperty.Value.Value! : null;
                bool? isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is { } tabStopProperty
                    ? (bool)tabStopProperty.Value.Value! : null;
                if (!tree.IsPendingCompiledLoad || !tree.StagedMetadataMatches(model, isEnabled, isTabStop) || !tree.IsCompiledScaffoldPristine())
                    throw new InvalidDataException("The registered TreeView factory or metadata setters did not preserve the pending compiled model and scaffold.");
                tree.InitializeFromCompiled();
            }
        }

        void VerifyLoadedToggleButtons()
        {
            foreach (int i in NodesOfKind("togglebutton"))
            {
                var definition = description.Nodes[i];
                var toggleButton = created[i] as ToggleButton;
                var checkedProperty = definition.Properties.FirstOrDefault(property => property.Key == "is-checked");
                bool expectedChecked = checkedProperty is null ? false : (bool)checkedProperty.Value.Value!;
                bool expectedEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled")?.Value.Value is not false;
                bool expectedTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop")?.Value.Value is not false;
                string expectedCaption = ((CompiledContent.Text)definition.Content[0]).Value;
                UiElement? expectedParent = ExpectedParent(i);
                UiText? textNode = originalToggleButtonTexts[i];
                if (toggleButton is null || !ReferenceEquals(toggleButton, originalToggleButtons[i]) || textNode is null ||
                    toggleButton.IsDisposed || toggleButton.OwnerThreadId.HasValue || !ReferenceEquals(toggleButton.Parent, expectedParent) ||
                    toggleButton.Tag != "button" || toggleButton.Id != definition.Id ||
                    !toggleButton.Classes.Order(StringComparer.Ordinal).SequenceEqual(definition.Classes.Order(StringComparer.Ordinal), StringComparer.Ordinal) ||
                    !string.Equals(toggleButton.Caption, expectedCaption, StringComparison.Ordinal) || toggleButton.IsChecked != expectedChecked ||
                    !toggleButton.HasDefaultInteractionStateForCompiledLoading() ||
                    toggleButton.IsEnabled != expectedEnabled || toggleButton.IsTabStop != expectedTabStop || toggleButton.LocalStyle.Entries.Count() != 0 ||
                    toggleButton.InternalChildren.Count != 1 || !ReferenceEquals(toggleButton.InternalChildren[0], textNode) ||
                    textNode.IsDisposed || !ReferenceEquals(textNode.Parent, toggleButton) ||
                    !string.Equals(textNode.Text, expectedCaption, StringComparison.Ordinal))
                    throw new InvalidDataException("The loaded ToggleButton metadata, caption text, default state, or authored parent changed during preparation.");
            }
        }

        void VerifyLoadedExpanders()
        {
            foreach (int i in NodesOfKind("expander"))
            {
                var definition = description.Nodes[i];
                var expander = (Expander)created[i]!;
                string caption = definition.Properties.FirstOrDefault(property => property.Key == "caption") is { } captionProperty
                    ? (string)captionProperty.Value.Value! : string.Empty;
                bool expanded = definition.Properties.FirstOrDefault(property => property.Key == "is-expanded") is { } expandedProperty
                    ? (bool)expandedProperty.Value.Value! : true;
                var expectedChildren = definition.Content.Cast<CompiledContent.Node>().Select(child => created[child.Index]!).ToArray();
                var actualChildren = expander.Content.InternalChildren;
                if (expander.IsDisposed || expander.OwnerThreadId.HasValue || !registry.Kinds[definition.Kind].Matches(expander) ||
                    !ReferenceEquals(expander.Parent, ExpectedParent(i)) ||
                    (definition.Tag == "details" && (expander.Tag != "details" || expander.HeaderButton.Tag != "summary")) ||
                    !expander.MatchesCompiledPresentation(caption, expanded) || actualChildren.Count != expectedChildren.Length ||
                    expectedChildren.Where((child, childIndex) => !ReferenceEquals(actualChildren[childIndex], child) || !ReferenceEquals(child.Parent, expander.Content)).Any())
                    throw new InvalidDataException("The loaded Expander metadata, constructor-owned parts, presentation, or authored child order changed during preparation.");
            }
        }

        UiElement CreateRegisteredElement(CompiledNodeDefinition definition, int nodeIndex)
        {
            string kindKey = definition.Kind;
            var kind = registry.Kinds[kindKey];
            UiElement candidate;
            if (kindKey == "radiobutton")
            {
                string key = (string)definition.Properties.Single(property => property.Key == "group-key").Value.Value!;
                candidate = kind.DerivedFactory is null
                    ? new RadioButton(radioGroups[key], key)
                    : kind.Create(new CompiledControlConstruction(kindKey, definition.Id,
                        new CompiledControlConstructionData.RadioButton(radioGroups[key], key))) ??
                        throw new InvalidOperationException("Kind 'radiobutton' returned null.");
            }
            else if (kind.IsBuiltInComboBox && kind.DerivedFactory is null)
            {
                string modelJson = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                var model = ComboBox.ParseCompiledSourceModel(modelJson);
                candidate = new ComboBox(model.Items.Select(ComboBox.CollapseHtmlWhitespaceForCompiled), model.Text, model.SuggestionsEnabled);
            }
            else if (kind.IsBuiltInComboBox)
            {
                string modelJson = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                var model = ComboBox.ParseCompiledSourceModel(modelJson);
                candidate = kind.Create(new CompiledControlConstruction(kindKey, definition.Id,
                    new CompiledControlConstructionData.ComboBox(
                        model.Items.Select(ComboBox.CollapseHtmlWhitespaceForCompiled).ToArray(), model.Text, model.SuggestionsEnabled)))
                    ?? throw new InvalidOperationException("Kind 'combobox' returned null.");
            }
            else if (definition.Kind == "scrollpanel")
            {
                double height = (double)definition.Properties.Single(property => property.Key == "viewport-height").Value.Value!;
                UiElement returned = kind.BuiltInScrollPanel && kind.DerivedFactory is null
                    ? new ScrollPanel(height)
                    : kind.Create(new CompiledControlConstruction(kindKey, definition.Id,
                        new CompiledControlConstructionData.ScrollPanel(height))) ?? throw new InvalidOperationException("Kind 'scrollpanel' returned null.");
                hasCapturedScrollPanel = true;
                if (returned is not ScrollPanel scrollPanel)
                    throw new InvalidOperationException("The reserved 'scrollpanel' factory must return a ScrollPanel.");
                capturedScrollPanels[nodeIndex] = scrollPanel;
                scrollPanelParts[nodeIndex].Capture(scrollPanel);
                if (!kind.Matches(returned) || !scrollPanel.HasCompiledScaffold(scrollPanelParts[nodeIndex], height, requireFresh: true))
                    throw new InvalidOperationException("The reserved 'scrollpanel' kind must create a fresh ScrollPanel with its original fixed-height scaffold and defaults.");
                candidate = scrollPanel;
            }
            else if (definition.Kind == "scrollviewport")
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(kindKey, definition.Id)) ?? throw new InvalidOperationException("Kind 'scrollviewport' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null || createdSet.Contains(returned))
                    throw new InvalidOperationException("The reserved 'scrollviewport' kind must return a fresh unattached element.");
                if (returned is not ScrollViewport viewport || !kind.Matches(returned) || viewport.InternalChildren.Count != 0)
                {
                    created[nodeIndex] = returned;
                    createdSet.Add(returned);
                    throw new InvalidOperationException("The reserved 'scrollviewport' kind must return a fresh ScrollViewport with no constructor-owned children.");
                }
                candidate = viewport;
            }
            else if (definition.Kind == "filebrowser")
            {
                if (hostedFileBrowserFactory is null)
                    throw new InvalidOperationException("A compiled FileBrowser requires an ordinary hosted UiForm factory.");
                Func<UiElement>? selectedFactory = kind.DerivedFactory is null
                    ? null
                    : () => kind.Create(new CompiledControlConstruction(kindKey, definition.Id));
                candidate = hostedFileBrowserFactory(selectedFactory);
            }
            else if (definition.Kind == "numericupdown" && kind.DerivedFactory is not null)
            {
                candidate = kind.Create(new CompiledControlConstruction(kindKey, definition.Id, CultureInfo.CurrentCulture))
                    ?? throw new InvalidOperationException("Kind 'numericupdown' returned null.");
            }
            else if (kind.BuiltInComponent)
            {
                string key = (string)definition.Properties.Single(property => property.Key == "component-key").Value.Value!;
                if (!registry.Components.TryGetValue(key, out CompiledComponentRegistration? registration))
                    throw new InvalidDataException($"Compiled component key '{key}' has no registration in this form.");
                IReadOnlyDictionary<string, string>? authoredParameters = definition.Properties.FirstOrDefault(property => property.Key == "component-parameters") is { } parameterProperty
                    ? CompiledComponentParameters.Deserialize((string)parameterProperty.Value.Value!)
                    : null;
                IReadOnlyDictionary<string, string> resolvedParameters = registration.ResolveParameters(authoredParameters);
                candidate = (registration.ParameterizedFactory is { } parameterizedFactory
                    ? parameterizedFactory(resolvedParameters)
                    : registration.Factory()) ?? throw new InvalidOperationException($"Component '{key}' (id '{definition.Id ?? "<none>"}') returned null.");
                CaptureComponentSubtree(candidate, key, definition.Id, nodeIndex);
            }
            else if (definition.Kind == "datepicker")
            {
                string dateText = (string)definition.Properties.Single(property => property.Key == "selected-date").Value.Value!;
                if (!CompiledUiCodec.TryParseCanonicalDate(dateText, out DateOnly initialDate))
                    throw new InvalidDataException("The compiled DatePicker selected date is invalid.");
                bool masked = definition.Properties.Any(property => property.Key == "picker-mode");
                var construction = new CompiledControlConstructionData.DatePicker(initialDate, masked);
                UiElement returned = kind.BuiltInDatePicker && kind.DerivedFactory is null
                    ? new DatePicker(initialDate, masked)
                    : kind.Create(new CompiledControlConstruction(kindKey, definition.Id, construction)) ?? throw new InvalidOperationException("Kind 'datepicker' returned null.");
                if (returned is not DatePicker)
                {
                    TryDisposeRejectedFactoryReturn(returned, () => returned is UiElement element && element.InternalChildren.Count == 0);
                    throw new InvalidOperationException("The reserved 'datepicker' kind must create a DatePicker.");
                }
                var picker = (DatePicker)returned;
                if (!kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'datepicker' kind must create a DatePicker.");
                }
                if (picker.IsMasked != masked)
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'datepicker' kind must preserve its compiled picker mode.");
                }
                if (picker.IsDisposed || picker.OwnerThreadId.HasValue || picker.Parent is not null || createdSet.Contains(picker))
                    throw new InvalidOperationException("The reserved 'datepicker' kind must return a fresh unattached DatePicker.");
                if (!picker.HasCompiledInitialDateState(initialDate, requireFresh: true))
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'datepicker' kind must create a fresh DatePicker with its authored constructor date and original button.");
                }
                datePickerInitialDates[nodeIndex] = initialDate;
                candidate = picker;
            }
            else if (definition.Kind == "timepicker")
            {
                string timeText = (string)definition.Properties.Single(property => property.Key == "selected-time").Value.Value!;
                if (!CompiledUiCodec.TryParseCanonicalTime(timeText, out TimeOnly initialTime))
                    throw new InvalidDataException("The compiled TimePicker selected time is invalid.");
                bool masked = definition.Properties.Any(property => property.Key == "picker-mode");
                var construction = new CompiledControlConstructionData.TimePicker(initialTime, Masked: masked);
                UiElement returned = masked && kind.BuiltInTimePicker && kind.DerivedFactory is null
                    ? new TimePicker(initialTime, masked: true)
                    : kind.Create(new CompiledControlConstruction(kindKey, definition.Id, construction)) ?? throw new InvalidOperationException("Kind 'timepicker' returned null.");
                if (returned is not TimePicker)
                {
                    TryDisposeRejectedFactoryReturn(returned, () => returned is UiElement element && element.InternalChildren.Count == 0);
                    throw new InvalidOperationException("The reserved 'timepicker' kind must create a TimePicker.");
                }
                var picker = (TimePicker)returned;
                if (!kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'timepicker' kind must create a TimePicker.");
                }
                if (picker.IsDisposed || picker.OwnerThreadId.HasValue || picker.Parent is not null || createdSet.Contains(picker) || !picker.PartsAlive)
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'timepicker' kind must return a fresh TimePicker with original parts.");
                }
                if (picker.IsMasked != masked)
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'timepicker' kind must preserve its requested picker mode.");
                }
                if (masked && !picker.HasCompiledInitialMaskedState(initialTime))
                {
                    TryDisposeRejectedFactoryReturn(picker, () => picker.HasOwnedFactoryStructure());
                    throw new InvalidOperationException("The reserved 'timepicker' kind must create a fresh masked TimePicker with its authored constructor time.");
                }
                candidate = picker;
            }
            else candidate = kind.Create(new CompiledControlConstruction(kindKey, definition.Id)) ?? throw new InvalidOperationException($"Kind '{kindKey}' returned null.");
            ToggleButton? actualToggleButton = kindKey == "togglebutton" && candidate is ToggleButton toggleCandidate
                ? toggleCandidate
                : null;
            if (actualToggleButton is not null)
            {
                originalToggleButtons[nodeIndex] = actualToggleButton;
                bool candidateDisposed;
                try { candidateDisposed = actualToggleButton.IsDisposed; }
                catch
                {
                    toggleOwnershipUnsafe = true;
                    throw;
                }
                if (candidateDisposed)
                    throw new InvalidOperationException($"Kind '{kindKey}' must create a fresh, unattached element for each node.");

                if (createdSet.Contains(actualToggleButton))
                    throw new InvalidOperationException($"Kind '{kindKey}' returned an element already used for another node.");

                bool candidateIsFresh;
                try
                {
                    candidateIsFresh = !actualToggleButton.OwnerThreadId.HasValue && actualToggleButton.Parent is null;
                }
                catch
                {
                    toggleOwnershipUnsafe = true;
                    throw;
                }
                if (!candidateIsFresh)
                {
                    toggleOwnershipUnsafe = true;
                    toggleOwnershipFailures.Add(new InvalidOperationException(
                        "The reserved ToggleButton factory candidate is parented, attached, already used, or cannot be confirmed fresh."));
                    throw new InvalidOperationException($"Kind '{kindKey}' must create a fresh, unattached element for each node.");
                }
            }
            else
            {
                if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null)
                    throw new InvalidOperationException($"Kind '{kindKey}' must create a fresh, unattached element for each node.");
                if (createdSet.Contains(candidate) && componentNodes?.Contains(candidate) != true)
                    throw new InvalidOperationException($"Kind '{kindKey}' returned an element already used for another node.");
            }
            if (kindKey == "togglebutton")
            {
                if (candidate is not ToggleButton || !kind.Matches(candidate))
                {
                    var failure = new InvalidOperationException("The reserved 'togglebutton' factory must create a ToggleButton or subclass.");
                    try
                    {
                        if (!candidate.IsDisposed && !candidate.OwnerThreadId.HasValue && candidate.Parent is null)
                            candidate.Dispose();
                    }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException("The reserved 'togglebutton' factory returned an incompatible element and cleanup failed.",
                            failure, cleanupError);
                    }
                    throw failure;
                }
                var toggleButton = (ToggleButton)candidate;
                Exception? inspectionFailure = null;
                bool freshDefaultsMatch = false;
                try
                {
                    freshDefaultsMatch = kind.Matches(candidate) && !toggleButton.IsDisposed && toggleButton.OwnerThreadId is null &&
                        toggleButton.Parent is null && toggleButton.Tag == "button" && toggleButton.Id is null && toggleButton.Classes.Count == 0 &&
                        toggleButton.InternalChildren.Count == 0 && toggleButton.InlineStyle.Declarations.Count == 0 &&
                        toggleButton.LocalStyle.Entries.Count() == 0 && toggleButton.Caption == string.Empty && !toggleButton.IsChecked &&
                        toggleButton.HasDefaultInteractionStateForCompiledLoading() && toggleButton.IsEnabled && toggleButton.IsTabStop;
                }
                catch (Exception error)
                {
                    inspectionFailure = error;
                }
                if (!freshDefaultsMatch)
                {
                    Exception failure = inspectionFailure ?? new InvalidOperationException(
                        "The reserved 'togglebutton' factory must create a fresh ToggleButton with empty caption and constructor defaults.");
                    if (hasCapturedScrollPanel)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    var cleanupFailures = new List<Exception>();
                    bool eligibleForCleanup = false;
                    bool rejectedToggleIsDisposed = false;
                    try
                    {
                        rejectedToggleIsDisposed = toggleButton.IsDisposed;
                    }
                    catch (Exception error)
                    {
                        toggleOwnershipUnsafe = true;
                        cleanupFailures.Add(error);
                    }
                    if (!rejectedToggleIsDisposed && !toggleOwnershipUnsafe)
                    {
                        try
                        {
                            eligibleForCleanup = toggleButton.OwnerThreadId is null && toggleButton.Parent is null &&
                                !createdSet.Contains(toggleButton);
                            if (!eligibleForCleanup)
                            {
                                toggleOwnershipUnsafe = true;
                                cleanupFailures.Add(new InvalidOperationException(
                                    "The rejected ToggleButton is parented, attached, already used, or cannot be confirmed fresh; its children and control were left untouched."));
                            }
                        }
                        catch (Exception error)
                        {
                            toggleOwnershipUnsafe = true;
                            cleanupFailures.Add(error);
                        }
                    }
                    if (eligibleForCleanup)
                    {
                        UiNode[] unexpectedChildren = [];
                        bool childrenCaptured = false;
                        try
                        {
                            unexpectedChildren = toggleButton.InternalChildren.ToArray();
                            childrenCaptured = true;
                        }
                        catch (Exception error)
                        {
                            cleanupFailures.Add(error);
                        }
                        if (childrenCaptured)
                        {
                            foreach (UiNode child in unexpectedChildren)
                            {
                                bool eligibleBeforeRemove = false;
                                try
                                {
                                    if (toggleButton.IsDisposed) break;
                                    eligibleBeforeRemove = toggleButton.OwnerThreadId is null && toggleButton.Parent is null &&
                                        !createdSet.Contains(toggleButton);
                                    if (!eligibleBeforeRemove)
                                    {
                                        toggleOwnershipUnsafe = true;
                                        cleanupFailures.Add(new InvalidOperationException(
                                            "The rejected ToggleButton changed ownership before child cleanup; remaining cleanup was skipped."));
                                        break;
                                    }
                                }
                                catch (Exception error)
                                {
                                    toggleOwnershipUnsafe = true;
                                    cleanupFailures.Add(error);
                                    break;
                                }

                                try { toggleButton.RemoveChild(child); }
                                catch (Exception error) { cleanupFailures.Add(error); }

                                try
                                {
                                    if (toggleButton.IsDisposed) break;
                                    bool eligibleAfterRemove = toggleButton.OwnerThreadId is null && toggleButton.Parent is null &&
                                        !createdSet.Contains(toggleButton);
                                    if (!eligibleAfterRemove)
                                    {
                                        toggleOwnershipUnsafe = true;
                                        cleanupFailures.Add(new InvalidOperationException(
                                            "The rejected ToggleButton changed ownership during child cleanup; remaining cleanup was skipped."));
                                        break;
                                    }
                                }
                                catch (Exception error)
                                {
                                    toggleOwnershipUnsafe = true;
                                    cleanupFailures.Add(error);
                                    break;
                                }
                            }

                            if (!toggleOwnershipUnsafe)
                            {
                                bool stillEligible = false;
                                bool childFree = false;
                                try
                                {
                                    rejectedToggleIsDisposed = toggleButton.IsDisposed;
                                    if (!rejectedToggleIsDisposed)
                                    {
                                        stillEligible = toggleButton.OwnerThreadId is null && toggleButton.Parent is null &&
                                            !createdSet.Contains(toggleButton);
                                        if (!stillEligible)
                                        {
                                            toggleOwnershipUnsafe = true;
                                            cleanupFailures.Add(new InvalidOperationException(
                                                "The rejected ToggleButton changed ownership; recursive disposal was skipped."));
                                        }
                                        else
                                        {
                                            childFree = toggleButton.InternalChildren.Count == 0;
                                        }
                                    }
                                }
                                catch (Exception error)
                                {
                                    toggleOwnershipUnsafe = true;
                                    cleanupFailures.Add(error);
                                }
                                if (!rejectedToggleIsDisposed && stillEligible && childFree && !toggleOwnershipUnsafe)
                                {
                                    try { toggleButton.Dispose(); }
                                    catch (Exception error) { cleanupFailures.Add(error); }
                                }
                                else if (!toggleOwnershipUnsafe && !rejectedToggleIsDisposed && stillEligible && !childFree)
                                {
                                    cleanupFailures.Add(new InvalidOperationException(
                                        "The rejected ToggleButton retained children; recursive disposal was skipped."));
                                }
                            }
                        }
                    }
                    else
                    {
                        if (!rejectedToggleIsDisposed && !toggleOwnershipUnsafe)
                            cleanupFailures.Add(new InvalidOperationException(
                                "The rejected ToggleButton was not confirmed live, unattached, parentless and unused; disposal was skipped."));
                    }

                    if (cleanupFailures.Count == 0)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    throw new AggregateException("The ToggleButton factory result failed default inspection and cleanup was incomplete.",
                        new[] { failure }.Concat(cleanupFailures));
                }
            }
            if (kindKey == "toolbar" && (candidate is not ToolBar toolbar || !kind.Matches(candidate) || !HasFreshToolBarDefaults(toolbar)))
            {
                if (candidate is ToolBar invalidToolbar)
                    foreach (UiNode child in invalidToolbar.InternalChildren.ToArray())
                        try { if (!hasCapturedScrollPanel) invalidToolbar.RemoveChild(child); } catch { }
                try { if (!hasCapturedScrollPanel) candidate.Dispose(); } catch { }
                throw new InvalidOperationException("The reserved 'toolbar' kind must create a fresh empty ToolBar with its constructor defaults.");
            }
            if (kindKey == "colourfield")
            {
                if (candidate is not ColourField colourField)
                {
                    try { if (!hasCapturedScrollPanel) candidate.Dispose(); } catch { }
                    throw new InvalidOperationException("The reserved 'colourfield' factory must create a fresh ColourField with its original Editor and Swatch scaffold and constructor defaults.");
                }

                try
                {
                    colourFieldCaptures[nodeIndex] = colourField.CaptureCompiledState();
                    if (!kind.Matches(candidate) || !colourField.HasFreshCompiledDefaults(colourFieldCaptures[nodeIndex]))
                        throw new InvalidOperationException("The reserved 'colourfield' factory must create a fresh ColourField with its original Editor and Swatch scaffold and constructor defaults.");
                }
                catch
                {
                    UiNode[] preserved;
                    try { preserved = hasCapturedScrollPanel ? [colourField] : colourField.CleanupFailedCompiledLoad(colourFieldCaptures[nodeIndex], createdSet); }
                    catch { preserved = [colourField]; }
                    ProtectCreatedAncestors(preserved);
                    throw;
                }
            }
            if (kindKey == "treeview")
            {
                if (candidate is not TreeView tree || !tree.IsPendingCompiledLoad)
                {
                    var failure = new InvalidOperationException("The reserved 'treeview' kind must create a pending TreeView.");
                    if (!hasCapturedScrollPanel && candidate is TreeView invalidTree)
                        ThrowInvalidTreeViewFactory(invalidTree, failure);
                    if (!hasCapturedScrollPanel && candidate is not TreeView) candidate.Dispose();
                    throw failure;
                }
                if (!kind.Matches(candidate) || !tree.IsCompiledScaffoldPristine())
                {
                    ThrowInvalidTreeViewFactory(tree,
                        new InvalidOperationException("The reserved 'treeview' factory must create a fresh TreeView with its original scaffold."));
                }
            }
            if (kindKey == "listbox")
            {
                if (candidate is not ListBox list || !kind.Matches(candidate) || !list.HasPristineCompiledScaffold())
                {
                    if (candidate is ListBox invalidList)
                    {
                        try { if (!hasCapturedScrollPanel) invalidList.CleanupFailedCompiledLoad(); } catch { }
                        try { if (!hasCapturedScrollPanel) invalidList.Dispose(); } catch { }
                    }
                    else
                    {
                        try { if (!hasCapturedScrollPanel) candidate.Dispose(); } catch { }
                    }
                    throw new InvalidOperationException("The reserved 'listbox' factory must create a fresh ListBox with its original scaffold.");
                }
            }
            if (kindKey == "numericupdown")
            {
                if (candidate is not NumericUpDown numeric || !kind.Matches(candidate) || !numeric.IsPendingCompiled || !numeric.HasPristineCompiledScaffold())
                {
                    if (candidate is NumericUpDown invalidNumeric)
                    {
                        try { if (!hasCapturedScrollPanel) invalidNumeric.CleanupFailedCompiledInitialisation(); }
                        finally { if (!hasCapturedScrollPanel) invalidNumeric.Dispose(); }
                    }
                    else if (!hasCapturedScrollPanel) candidate.Dispose();
                    throw new InvalidOperationException("The reserved 'numericupdown' kind must create a fresh pending NumericUpDown with its original scaffold.");
                }
            }
            if (kindKey == "linklabel" && (candidate is not LinkLabel linkLabel || !kind.Matches(candidate) ||
                linkLabel.OriginalTextChildForCompiledLoading() is null))
            {
                TryDisposeRejectedFactoryReturn(candidate, () => candidate is LinkLabel returnedLinkLabel &&
                    returnedLinkLabel.HasOriginalTextChildStructureForCompiledLoading());
                throw new InvalidOperationException("The reserved 'linklabel' kind must create a fresh LinkLabel with its original empty text child and default interaction state.");
            }
            if (kindKey == "image" && (candidate is not Image image || !kind.Matches(candidate) ||
                image.Source is not null || candidate.InternalChildren.Count != 0))
            {
                TryDisposeRejectedFactoryReturn(candidate, () => candidate is Image returnedImage &&
                    returnedImage.InternalChildren.Count == 0);
                throw new InvalidOperationException("The reserved 'image' kind must create a fresh empty Image with no source or authored children.");
            }
            if (!kind.Matches(candidate) || kindKey == "tabview" && (candidate is not TabView tabView || !tabView.IsPendingCompiledLoad) ||
                kindKey == "select" && (candidate is not DropDownList dropDown || !dropDown.IsPendingCompiledLoad))
            {
                if (kindKey != "treeview") if (!hasCapturedScrollPanel) candidate.Dispose();
                throw new InvalidOperationException(kindKey == "tabview"
                    ? "The reserved 'tabview' kind must create a pending TabView."
                    : kindKey == "select" ? "The reserved 'select' kind must create a pending DropDownList."
                    : $"Kind '{kindKey}' returned an incompatible element type.");
            }
            if (candidate is UiRoot or UiInstance)
            {
                if (!hasCapturedScrollPanel) candidate.Dispose();
                throw new InvalidOperationException($"Kind '{kindKey}' cannot create a root or nested instance.");
            }
            if (kindKey == "combobox")
            {
                string modelJson = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                if (candidate is not ComboBox combo || !kind.Matches(candidate) || !combo.HasPristineCompiledScaffold())
                {
                    if (candidate is ComboBox invalidCombo)
                    {
                        try { if (!hasCapturedScrollPanel) { invalidCombo.DetachFromForeignParent(createdSet); invalidCombo.CleanupFailedCompiledLoad(); } }
                        finally { if (!hasCapturedScrollPanel) invalidCombo.Dispose(); }
                    }
                    else if (!hasCapturedScrollPanel) candidate.Dispose();
                    throw new InvalidOperationException("The reserved 'combobox' kind must create a fresh ComboBox with its original private scaffold and default state.");
                }
                try { combo.VerifyCompiledSourceModel(modelJson); }
                catch
                {
                    try { if (!hasCapturedScrollPanel) combo.CleanupFailedCompiledLoad(); }
                    finally { if (!hasCapturedScrollPanel) combo.Dispose(); }
                    throw;
                }
            }
            return candidate;
        }

        void ThrowInvalidTreeViewFactory(TreeView tree, InvalidOperationException failure)
        {
            if (hasCapturedScrollPanel) throw failure;
            try
            {
                if (tree.CleanupFailedCompiledLoad()) tree.Dispose();
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(failure.Message, failure, cleanupError);
            }
            throw failure;
        }

        UiElement CreateRegisteredListView(CompiledNodeDefinition definition, int nodeIndex)
        {
            var kind = registry.Kinds[definition.Kind];
            string json = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
            ListView candidate;
            if (kind.BuiltInListView && kind.DerivedFactory is null)
            {
                candidate = ListView.CreateCompiled(ListViewCompiledModel.Parse(json));
            }
            else
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id,
                    ListViewCompiledModel.Parse(json))) ?? throw new InvalidOperationException("Kind 'listview' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null)
                    throw new InvalidOperationException("Kind 'listview' must create a fresh, unattached element for each node.");
                if (createdSet.Contains(returned))
                    throw new InvalidOperationException("Kind 'listview' returned an element already used for another node.");
                if (returned is not ListView list || !kind.Matches(returned))
                {
                    try { if (!hasCapturedScrollPanel) returned.Dispose(); } catch { }
                    throw new InvalidOperationException("The reserved 'listview' factory must return a ListView.");
                }
                candidate = list;
            }
            if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
                throw new InvalidOperationException("Kind 'listview' must create a fresh, unattached element for each node.");
            created[nodeIndex] = candidate;
            createdSet.Add(candidate);
            if (kind.DerivedFactory is not null)
            {
                try { candidate.InitializeCompiledFactoryModel(ListViewCompiledModel.Parse(json)); }
                finally
                {
                    try
                    {
                        if (!HasCurrentFactoryOwnership(candidate)) ProtectCreatedAncestors([candidate]);
                    }
                    catch { ProtectCreatedAncestors([candidate]); }
                }
                if (!HasCurrentFactoryOwnership(candidate))
                {
                    ProtectCreatedAncestors([candidate]);
                    throw new InvalidOperationException("A derived ListView changed its ownership while applying the compiled model.");
                }
            }
            return candidate;
        }

        UiElement CreateRegisteredBarChart(CompiledNodeDefinition definition, int nodeIndex)
        {
            var kind = registry.Kinds[definition.Kind];
            BarChartCompiledModel model = BarChartCompiledModel.Parse((string)definition.Properties.Single(property => property.Key == "model").Value.Value!);
            BarChart candidate;
            if (kind.BuiltInBarChart && kind.DerivedFactory is null)
            {
                candidate = new BarChart(model.Maximum);
                candidate.SetBars(model.Bars.Select(bar => new BarChartBar(bar.Label, bar.Value)));
            }
            else
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, model)) ?? throw new InvalidOperationException("Kind 'barchart' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null || createdSet.Contains(returned))
                    throw new InvalidOperationException("Kind 'barchart' must create a fresh, unattached element for each node.");
                if (returned is not BarChart || !kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(returned, () => returned is UiElement element && element.InternalChildren.Count == 0);
                    throw new InvalidOperationException("The reserved 'barchart' factory must return a BarChart.");
                }
                var chart = (BarChart)returned;
                candidate = chart;
            }
            if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
                throw new InvalidOperationException("Kind 'barchart' must create a fresh, unattached element for each node.");
            created[nodeIndex] = candidate;
            createdSet.Add(candidate);
            rejectedStagedBarChart = candidate;
            if (kind.DerivedFactory is not null)
                candidate.SetBars(model.Bars.Select(bar => new BarChartBar(bar.Label, bar.Value)));
            if (candidate.Maximum != model.Maximum || !candidate.Bars.SequenceEqual(model.Bars.Select(bar => new BarChartBar(bar.Label, bar.Value))))
                throw new InvalidDataException("The registered BarChart factory must supply the complete compiled tuple.");
            rejectedStagedBarChart = null;
            return candidate;
        }

        UiElement CreateRegisteredDataStatus(CompiledNodeDefinition definition)
        {
            var kind = registry.Kinds[definition.Kind];
            string json = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
            UiElement candidate;
            PropertyGridCompiledModel? propertyGridModel = null;
            DataGridCompiledModel? dataGridModel = null;
            StatusBarCompiledModel? statusBarModel = null;
            if (definition.Kind == "propertygrid")
            {
                propertyGridModel = PropertyGridCompiledModel.Parse(json);
                candidate = kind.BuiltInPropertyGrid && kind.DerivedFactory is null
                    ? new PropertyGrid(propertyGridModel.Items.Select(item =>
                        new PropertyGridItem(item.Key, item.Name, item.Value, item.IsReadOnly)))
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, propertyGridModel));
            }
            else if (definition.Kind == "datagrid")
            {
                dataGridModel = DataGridCompiledModel.Parse(json);
                candidate = kind.BuiltInDataGrid && kind.DerivedFactory is null
                    ? new DataGrid(dataGridModel.Columns, dataGridModel.Rows.Select(row => (IReadOnlyList<string>)row))
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, dataGridModel));
            }
            else
            {
                statusBarModel = StatusBarCompiledModel.Parse(json);
                candidate = kind.BuiltInStatusBar && kind.DerivedFactory is null
                    ? new StatusBar(statusBarModel.Panels.Select(panel => new StatusBarPanel(panel.Text, panel.Width)))
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, statusBarModel));
            }
            if (candidate is null || candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
                throw new InvalidOperationException($"Kind '{definition.Kind}' must create a fresh, unattached element for each node.");

            try
            {
                if (definition.Kind == "propertygrid")
                {
                    if (candidate is not PropertyGrid propertyGrid || !kind.Matches(candidate))
                        throw new InvalidOperationException("The reserved 'propertygrid' factory must return a PropertyGrid.");
                    propertyGridModel!.Verify(propertyGrid);
                }
                else if (definition.Kind == "datagrid")
                {
                    if (candidate is not DataGrid dataGrid || !kind.Matches(candidate))
                        throw new InvalidOperationException("The reserved 'datagrid' factory must return a DataGrid.");
                    dataGridModel!.Verify(dataGrid);
                }
                else
                {
                    if (candidate is not StatusBar statusBar || !kind.Matches(candidate))
                        throw new InvalidOperationException("The reserved 'statusbar' factory must return a StatusBar.");
                    statusBarModel!.Verify(statusBar);
                }
            }
            catch
            {
                TryDisposeRejectedFactoryReturn(candidate, () => candidate switch
                {
                    StatusBar statusBar => statusBar.HasOwnedFactoryStructure(),
                    PropertyGrid propertyGrid => propertyGrid.HasOwnedFactoryStructure(),
                    DataGrid dataGrid => dataGrid.HasOwnedFactoryStructure(),
                    _ => candidate.InternalChildren.Count == 0
                });
                throw;
            }
            return candidate;
        }

        UiElement CreateRegisteredCalendar(CompiledNodeDefinition definition, int nodeIndex)
        {
            var kind = registry.Kinds[definition.Kind];
            string json = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
            CalendarCompiledModel model = CalendarCompiledModel.Parse(json);
            Calendar candidate;
            if (kind.BuiltInCalendar && kind.DerivedFactory is null)
                candidate = new Calendar(model.DisplayMonth);
            else
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, model)) ?? throw new InvalidOperationException("Kind 'calendar' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null || createdSet.Contains(returned))
                    throw new InvalidOperationException("Kind 'calendar' must return a fresh unattached element.");
                if (returned is not Calendar calendar || !kind.Matches(returned))
                    throw new InvalidOperationException("The reserved 'calendar' factory must return a Calendar.");
                candidate = calendar;
            }
            if (!kind.Matches(candidate) || candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
                throw new InvalidOperationException("Kind 'calendar' must return a fresh unattached Calendar.");
            if (!candidate.HasCompiledInitialState(requireFresh: true))
            {
                if (candidate.HasCompiledScaffold && !candidate.IsDisposed && !candidate.OwnerThreadId.HasValue && candidate.Parent is null && !createdSet.Contains(candidate))
                    try { if (!hasCapturedScrollPanel) candidate.Dispose(); } catch { }
                throw new InvalidOperationException("The reserved 'calendar' factory must return a fresh Calendar with its original unselected constructor state and private layout.");
            }
            calendarModels[nodeIndex] = model;
            return candidate;
        }

        int? ExpectedParentIndex(int childIndex)
        {
            int parentIndex = authoredParents[childIndex].ParentIndex;
            return parentIndex >= 0 ? parentIndex : null;
        }

        UiElement? ExpectedParent(int childIndex)
        {
            var (parentIndex, contentIndex) = authoredParents[childIndex];
            return parentIndex < 0 ? null : ResolveContentParent(parentIndex, contentIndex);
        }

        UiElement ResolveContentParent(int parentIndex, int contentIndex)
        {
            UiElement parent = (UiElement)created[parentIndex]!;
            return description.Nodes[parentIndex].Kind switch
            {
                "groupbox" => ((GroupBox)parent).Content,
                "expander" => ((Expander)parent).Content,
                "scrollpanel" => ((ScrollPanel)parent).Content,
                "splitcontainer" => contentIndex == 0 ? ((SplitContainer)parent).FirstPane : ((SplitContainer)parent).SecondPane,
                _ => parent
            };
        }

        UiNode[] CaptureStagedRoots(List<Exception> failures)
        {
            var roots = new List<UiNode>();
            foreach (UiNode node in createdSet)
            {
                try
                {
                    if (node.IsDisposed || node.OwnerThreadId.HasValue || node.Parent is not null ||
                        !IsCapturedComponentNode(node) &&
                        (node.ParentLinkRevision != 0 || !rollbackParentLinkRevisions!.ContainsKey(node))) continue;
                    if (IsCapturedComponentNode(node) || rollbackCreatedIndexes!.ContainsKey(node) ||
                        node is UiText textNode && rollbackToggleCaptionParents!.ContainsKey(textNode))
                        roots.Add(node);
                }
                catch (Exception error)
                {
                    skipDispose.Add(node);
                    failures.Add(error);
                }
            }
            return roots.ToArray();
        }

        bool IsSafeStagedRoot(UiNode root)
        {
            if ((!createdSet.Contains(root) && !IsCapturedComponentNode(root)) || root.IsDisposed ||
                root.OwnerThreadId.HasValue || root.Parent is not null || skipDispose.Contains(root))
                return false;

            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<UiNode>();
            pending.Push(root);
            while (pending.TryPop(out UiNode? node))
            {
                if (!visited.Add(node)) return false;
                if (node.IsDisposed || node.OwnerThreadId.HasValue || skipDispose.Contains(node)) return false;
                bool componentOwned = IsCurrentComponentOwnedNode(node);
                if (!createdSet.Contains(node) && !componentOwned) return false;
                if (createdSet.Contains(node) && !IsCapturedComponentNode(node) &&
                    (!rollbackParentLinkRevisions!.TryGetValue(node, out long capturedLinkRevision) ||
                     node.ParentLinkRevision != capturedLinkRevision)) return false;
                if (rollbackOwnershipUncertain!.Contains(node)) return false;
                IReadOnlyList<UiNode> children = node.InternalChildren;
                foreach (UiNode child in children)
                {
                    if (child.IsDisposed || child.OwnerThreadId.HasValue || !ReferenceEquals(child.Parent, node) ||
                        !createdSet.Contains(child) && !IsCurrentComponentOwnedNode(child))
                    {
                        ProtectCreatedAncestors([child]);
                        ProtectCreatedAncestors([root]);
                        return false;
                    }
                    if (!IsCapturedComponentNode(child) && rollbackCreatedIndexes!.TryGetValue(child, out int index))
                    {
                        UiElement? expectedParent = ExpectedParent(index);
                        if (!ReferenceEquals(expectedParent, node))
                        {
                            ProtectCreatedAncestors([child]);
                            ProtectCreatedAncestors([root]);
                            if (expectedParent is not null) ProtectCreatedAncestors([expectedParent]);
                            return false;
                        }
                    }
                    else if (!IsCurrentComponentOwnedNode(child))
                    {
                        bool expectedToggleCaption = child is UiText textNode &&
                            rollbackToggleCaptionParents!.TryGetValue(textNode, out UiElement? expectedParent) &&
                            ReferenceEquals(expectedParent, node);
                        if (!expectedToggleCaption)
                        {
                            ProtectCreatedAncestors([child]);
                            ProtectCreatedAncestors([root]);
                            return false;
                        }
                    }
                    pending.Push(child);
                }
            }
            foreach (UiNode node in visited)
                if (rollbackExpectedChildren!.TryGetValue(node, out List<UiNode>? expectedChildren))
                    foreach (UiNode expectedChild in expectedChildren)
                    {
                        if (IsCapturedComponentNode(expectedChild)) continue;
                        if (expectedChild.IsDisposed || expectedChild.OwnerThreadId.HasValue)
                        {
                            ProtectCreatedAncestors([expectedChild]);
                            ProtectCreatedAncestors([root]);
                            return false;
                        }
                        if (!(expectedChild.Parent is null && expectedChild.ParentLinkRevision == 0) &&
                            (!visited.Contains(expectedChild) || !ReferenceEquals(expectedChild.Parent, node)))
                        {
                            ProtectCreatedAncestors([expectedChild]);
                            ProtectCreatedAncestors([root]);
                            return false;
                        }
                    }
            return true;
        }

        void AddExpectedRollbackChild(UiNode parent, UiNode child)
        {
            if (!rollbackExpectedChildren!.TryGetValue(parent, out List<UiNode>? children))
                rollbackExpectedChildren.Add(parent, children = []);
            children.Add(child);
        }

        void RetireStagedRoots(IEnumerable<UiNode> roots, HashSet<UiNode> attempted, List<Exception> failures)
        {
            foreach (UiNode root in roots)
            {
                if (attempted.Contains(root) || skipDispose.Contains(root) || root.IsDisposed) continue;
                bool safe;
                try { safe = IsSafeStagedRoot(root); }
                catch (Exception error)
                {
                    ProtectCreatedAncestors([root]);
                    failures.Add(error);
                    continue;
                }
                if (!safe || skipDispose.Contains(root) || !attempted.Add(root)) continue;
                try { root.Dispose(); }
                catch (Exception error) { failures.Add(error); }
            }
            RetireDetachedComponentNodes(attempted, failures);
        }

        void RetireDetachedComponentNodes(HashSet<UiNode> attempted, List<Exception> failures)
        {
            if (componentNodes is null) return;
            bool found;
            do
            {
                found = false;
                foreach (UiNode node in componentNodes)
                {
                    if (attempted.Contains(node) || skipDispose.Contains(node)) continue;
                    try
                    {
                        if (node.IsDisposed || node.OwnerThreadId.HasValue || node.Parent is not null ||
                            !IsCurrentComponentOwnedNode(node)) continue;
                        attempted.Add(node);
                        found = true;
                        try { node.Dispose(); }
                        catch (Exception error) { failures.Add(error); }
                    }
                    catch (Exception error)
                    {
                        skipDispose.Add(node);
                        failures.Add(error);
                    }
                }
            } while (found);
        }

        void ProtectCapturedScrollPanelBranches()
        {
            foreach (ScrollPanel? panel in capturedScrollPanels)
            {
                if (panel is null) continue;
                ProtectCreatedAncestors([panel]);
            }
            foreach (ScrollPanel.CompiledCapture capture in scrollPanelParts)
            {
                foreach (UiNode? part in new UiNode?[]
                    { capture.Content, capture.Viewport, capture.VerticalScrollBar, capture.HorizontalScrollBar, capture.Wrapper })
                    if (part is not null) ProtectCreatedAncestors([part]);
            }
        }

        void ProtectToggleBranches(bool forceProtect = false)
        {
            for (int i = 0; i < originalToggleButtons.Length; i++)
            {
                ToggleButton? toggleButton = originalToggleButtons[i];
                if (toggleButton is null) continue;
                bool safe = false;
                try
                {
                    safe = toggleButton.IsDisposed || HasExpectedToggleOwnership(i, toggleButton) &&
                        toggleButton.InternalChildren.All(child => createdSet.Contains(child) && ReferenceEquals(child.Parent, toggleButton));
                }
                catch { }
                if (safe && !forceProtect) continue;
                ProtectCreatedAncestors([toggleButton]);
                UiElement? expectedParent = expectedToggleParents[i];
                try { expectedParent ??= ExpectedParent(i); }
                catch { }
                if (expectedParent is not null) ProtectCreatedAncestors([expectedParent]);
            }
        }

        bool AllToggleOwnershipMatches(List<Exception> failures)
        {
            if (toggleOwnershipUnsafe) return false;
            bool matches = true;
            for (var i = 0; i < created.Length; i++)
            {
                if (description.Nodes[i].Kind != "togglebutton") continue;
                ToggleButton? toggleButton = originalToggleButtons[i] ?? created[i] as ToggleButton;
                if (toggleButton is null) continue;
                try
                {
                    if (toggleButton.IsDisposed || HasExpectedToggleOwnership(i, toggleButton)) continue;
                    matches = false;
                    toggleOwnershipUnsafe = true;
                    failures.Add(new InvalidOperationException(
                        "A ToggleButton no longer has its expected physical parent; recursive UI cleanup was skipped to preserve ownership."));
                }
                catch (Exception error)
                {
                    matches = false;
                    toggleOwnershipUnsafe = true;
                    failures.Add(error);
                }
            }
            return matches;
        }

        bool HasExpectedToggleOwnership(int nodeIndex, ToggleButton toggleButton) =>
            toggleButton.IsDisposed || (!toggleButton.OwnerThreadId.HasValue &&
                ReferenceEquals(toggleButton.Parent, expectedToggleParents[nodeIndex]));
    }

    internal static Dictionary<string, EventHandler> SnapshotEventHandlers(
        IReadOnlyDictionary<string, EventHandler>? handlers)
    {
        var snapshot = new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        if (handlers is not null)
            foreach (var pair in handlers)
                if (!snapshot.TryAdd(pair.Key, pair.Value))
                    throw new InvalidDataException($"Duplicate event handler key '{pair.Key}'.");
        return snapshot;
    }

    internal static Dictionary<string, EventHandler> SnapshotHostedEventHandlers(
        IReadOnlyDictionary<string, EventHandler>? handlers)
    {
        var snapshot = new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        if (handlers is null) return snapshot;
        foreach (KeyValuePair<string, EventHandler> pair in handlers)
        {
            if (pair.Key is null || string.IsNullOrWhiteSpace(pair.Key) ||
                !CompiledUiCodec.IsRepresentableSymbolicHandlerKey(pair.Key))
                throw new InvalidDataException($"Invalid event handler key '{pair.Key}'.");
            if (pair.Value is null)
                throw new InvalidDataException($"Event handler '{pair.Key}' is null.");
            if (!snapshot.TryAdd(pair.Key, pair.Value))
                throw new InvalidDataException($"Duplicate event handler key '{pair.Key}'.");
        }
        return snapshot;
    }

    private static Dictionary<string, List<int>>? IndexSpecialisedNodes(IReadOnlyList<CompiledNodeDefinition> nodes)
    {
        Dictionary<string, List<int>>? specialisedNodes = null;
        for (int i = 0; i < nodes.Count; i++)
        {
            string kind = nodes[i].Kind;
            if (kind is not ("radiobutton" or "scrollbar" or "select" or "tabview" or "numericupdown" or "treeview" or
                "toolbar" or "listbox" or "listview" or "linklabel" or "togglebutton" or "combobox" or "expander" or
                "colourfield" or "scrollpanel" or "datepicker" or "calendar"))
                continue;

            specialisedNodes ??= new(StringComparer.Ordinal);
            if (!specialisedNodes.TryGetValue(kind, out var indexes))
                specialisedNodes.Add(kind, indexes = []);
            indexes.Add(i);
        }
        return specialisedNodes;
    }

    private static void VerifyLoadedComboBox(ComboBox combo, CompiledNodeDefinition definition, UiElement expectedParent)
    {
        string modelJson = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
        if (!combo.HasOriginalParts || !combo.HasDefaultCompiledState || combo.OwnerThreadId.HasValue ||
            !ReferenceEquals(combo.Parent, expectedParent) || combo.Tag != "div" || combo.Id != definition.Id ||
            !combo.Classes.Order(StringComparer.Ordinal).SequenceEqual(definition.Classes.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new InvalidDataException("The loaded ComboBox or its private editor and arrow changed from the compiled descriptor and default state.");
        combo.VerifyCompiledSourceModel(modelJson);
    }

    private static bool HasFreshToolBarDefaults(ToolBar toolbar)
    {
        var local = toolbar.LocalStyle.Entries.ToArray();
        return !toolbar.IsDisposed && toolbar.OwnerThreadId is null && toolbar.Parent is null &&
            toolbar.Tag == "div" && toolbar.Id is null && toolbar.Classes.Count == 1 && toolbar.Classes.Contains(ToolBar.ThemeClassName) &&
            toolbar.InternalChildren.Count == 0 && toolbar.InlineStyle.Declarations.Count == 0 &&
            local.Length == 0 &&
            toolbar.HasDefaultInteractionStateForCompiledLoading() &&
            toolbar.AttachmentVersion == 0;
    }

    private static bool ToolBarMatchesCompiled(ToolBar toolbar, CompiledNodeDefinition definition,
        IReadOnlyList<Button> expectedButtons, IReadOnlyList<object> expectedInline, UiElement? expectedParent)
    {
        var actualChildren = toolbar.InternalChildren;
        return !toolbar.IsDisposed && toolbar.OwnerThreadId is null && ReferenceEquals(toolbar.Parent, expectedParent) &&
            toolbar.Tag == "div" && toolbar.Id == definition.Id &&
            toolbar.Classes.Count == definition.Classes.Count + (definition.Classes.Contains(ToolBar.ThemeClassName) ? 0 : 1) &&
            toolbar.Classes.Contains(ToolBar.ThemeClassName) && definition.Classes.All(toolbar.Classes.Contains) &&
            toolbar.HasDefaultInteractionStateForCompiledLoading() &&
            !toolbar.LocalStyle.Entries.Any() &&
            toolbar.InlineStyle.Declarations.Count == expectedInline.Count &&
            toolbar.InlineStyle.Declarations.Zip(expectedInline).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
            expectedInline.OfType<AuthoredCssDeclaration>()
                .Where(declaration => declaration.Kind == AuthoredCssDeclarationKind.DeferredShorthand)
                .All(declaration => declaration.ShorthandTargets is { } targets &&
                    targets.All(target => toolbar.InlineStyle.IsAuthoredTargetActive(declaration, target.Property))) &&
            actualChildren.Count == expectedButtons.Count &&
            expectedButtons.Select((button, childPosition) => ReferenceEquals(actualChildren[childPosition], button) && ReferenceEquals(button.Parent, toolbar))
                .All(static result => result);
    }

    private static void ResolveLabelTargets(UiInstance root, bool canIndexScopes)
    {
        UiInstance? firstScope = null;
        Dictionary<UiInstance, Dictionary<string, UiElement>?>? scopes = null;
        foreach (Label label in UiNode.EnumerateAllElements(root).OfType<Label>())
        {
            string? id = label.PendingTargetId;
            if (id is null) continue;
            UiInstance? scope = null;
            for (UiElement? current = label; current is not null; current = current.Parent)
                if (current is UiInstance instance) { scope = instance; break; }
            // Setting an attached label's target can call back into any scope.
            if (label.OwnerThreadId.HasValue || scope?.OwnerThreadId is not null) canIndexScopes = false;
            UiElement? found = scope is null || id.Length == 0 ? null : FindTarget(scope, id);
            label.Target = Label.IsSupportedTarget(found) ? found : null;
            label.ClearPendingTargetId();
        }

        UiElement? FindTarget(UiInstance scope, string id)
        {
            if (canIndexScopes && firstScope is not null)
            {
                scopes ??= new() { [firstScope] = null };
                if (scopes.TryGetValue(scope, out var byId))
                {
                    if (byId is null)
                    {
                        byId = new(StringComparer.Ordinal);
                        foreach (var element in UiNode.EnumerateScopeElements(scope))
                            if (element.Id is string elementId) byId.TryAdd(elementId, element);
                        scopes[scope] = byId;
                    }
                    return byId.GetValueOrDefault(id);
                }
                scopes.Add(scope, null); // The first lookup in this scope stays linear.
            }
            else if (canIndexScopes) firstScope = scope;
            return UiNode.EnumerateScopeElements(scope).FirstOrDefault(element => string.Equals(element.Id, id, StringComparison.Ordinal));
        }
    }

    private static StyleSheet CreateStyleSheet(CompiledUiDescription description, CompiledUiRegistry registry,
        Dictionary<SourceKey, CompiledSourceLocation>? styleSources)
    {
        var rules = new StyleRule[description.Rules.Count];
        for (var i = 0; i < rules.Length; i++)
        {
            var rule = description.Rules[i];
            var declarations = rule.Declarations.Select((value, declarationIndex) => registry.MakeDeclaration(value,
                styleSources?.GetValueOrDefault(new(CompiledSourceRecordKind.RuleDeclaration, i, declarationIndex)),
                $"rule:{i}:{declarationIndex}")).ToArray();
            string selectorText = rule.DiagnosticSelectorText ?? rule.Selector.SourceText;
            rules[i] = rule.ViewportRanges is { } ranges
                ? StyleRule.ForViewport(selectorText, rule.Selector, declarations, ranges)
                : new StyleRule(selectorText, rule.Selector, declarations, rule.MinWidth);
        }
        return new StyleSheet(rules);
    }

    private readonly record struct SourceKey(CompiledSourceRecordKind Kind, int OwnerIndex, int ItemIndex);

    private static Dictionary<SourceKey, CompiledSourceLocation>? IndexStyleSources(CompiledSourceMap? sourceMap)
    {
        if (sourceMap is null) return null;
        Dictionary<SourceKey, CompiledSourceLocation>? styleSources = null;
        foreach (var location in sourceMap.Locations)
        {
            if (location.Kind is not (CompiledSourceRecordKind.RuleDeclaration or CompiledSourceRecordKind.InlineDeclaration)) continue;
            styleSources ??= new();
            styleSources.TryAdd(new(location.Kind, location.OwnerIndex, location.ItemIndex), location);
        }
        return styleSources;
    }
}
