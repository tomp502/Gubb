using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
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
    internal UiElement? InitialFocusTarget { get; }
    internal IReadOnlyList<AuthoredMenuBinding> AuthoredMenus { get; }
    internal Button? DefaultButton { get; }
    internal Button? CancelButton { get; }
    internal IReadOnlyList<UiElement>? DesignerNodeIndex { get; }
    private bool _disposed;

    internal PreparedUi(UiInstance instance, StyleSheet styleSheet, UiElement? initialFocusTarget,
        List<AuthoredMenuBinding>? authoredMenus = null, IReadOnlyList<UiElement>? designerNodeIndex = null,
        Button? defaultButton = null, Button? cancelButton = null)
    {
        Instance = instance;
        StyleSheet = styleSheet;
        InitialFocusTarget = initialFocusTarget;
        AuthoredMenus = authoredMenus is null ? Array.Empty<AuthoredMenuBinding>() : Array.AsReadOnly(authoredMenus.ToArray());
        DesignerNodeIndex = designerNodeIndex;
        DefaultButton = defaultButton;
        CancelButton = cancelButton;
    }

    internal UiInstance TakeInstance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _disposed = true;
        return Instance;
    }

    internal void DisposeIfUnadopted()
    {
        if (_disposed || Instance.IsDisposed || Instance.OwnerThreadId.HasValue || Instance.Parent is not null) return;
        Dispose();
    }

    /// <summary>Disposes the prepared tree and its elements. Repeated calls have no effect.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Instance.Dispose();
        _disposed = true;
    }
}

internal sealed record CompiledTemplateFieldTarget(string FieldName, string TargetId);
internal sealed record CompiledTemplateValueTarget(string FieldName, string TargetId, string Text);

/// <summary>A compiled UI template that creates independent trees and applies named text values.</summary>
public sealed class CompiledUiTemplate
{
    private readonly CompiledUiDescription _description;
    private readonly CompiledUiRegistry? _registry;
    private readonly IReadOnlyList<CompiledTemplateFieldTarget> _targets;
    private readonly IReadOnlyList<string> _fieldNames;
    private readonly Lazy<StyleSheet> _styleSheet;

    /// <summary>Gets the reusable style sheet compiled with this template.</summary>
    public StyleSheet StyleSheet => _styleSheet.Value;

    internal IReadOnlyList<string> FieldNames => _fieldNames;
    internal bool HasTextFields => _fieldNames.Count != 0;
    internal bool HasComponentResources => _description.Nodes.Any(node => node.Properties.Any(property => property.Key == "component-resource"));

    internal IReadOnlyList<string> GetFieldTargetIds(string fieldName)
    {
        ValidatePrimaryField(fieldName);
        return Array.AsReadOnly(_targets.Where(target => StringComparer.Ordinal.Equals(target.FieldName, fieldName))
            .Select(target => target.TargetId).ToArray());
    }

    internal void ValidatePrimaryField(string fieldName)
    {
        ArgumentException.ThrowIfNullOrEmpty(fieldName);
        if (!_fieldNames.Contains(fieldName, StringComparer.Ordinal))
            throw new ArgumentException($"Template field '{fieldName}' is not declared by this template.", nameof(fieldName));
    }

    internal void ValidateListBoxSuitability(string primaryField)
    {
        ValidatePrimaryField(primaryField);
        if (_description.Nodes.Any(node => node.Kind is not ("element" or "label" or "image") || node.Events.Count != 0 ||
            node.Properties.Any(property => property.Key == "label-for")))
            throw new NotSupportedException("A compiled ListBox template can contain only passive elements, Labels and Images.");
    }

    internal CompiledUiTemplate(CompiledUiDescription description, CompiledUiRegistry? registry,
        Func<StyleSheet> createStyleSheet, IReadOnlyList<CompiledTemplateFieldTarget> targets)
    {
        _description = description;
        _registry = registry;
        _styleSheet = new Lazy<StyleSheet>(createStyleSheet);
        _targets = Array.AsReadOnly(targets.ToArray());
        _fieldNames = Array.AsReadOnly(targets.Select(target => target.FieldName)
            .Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>Creates a fresh, unattached instance with the supplied text values.</summary>
    /// <param name="values">Text keyed by the template's declared field names.</param>
    /// <param name="handlers">Application callbacks keyed by compiled event handler names.</param>
    /// <returns>A fresh instance owned by the caller until adopted by another element.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is null.</exception>
    /// <exception cref="ArgumentException">A required field is missing, null or invalid.</exception>
    /// <exception cref="InvalidDataException">A required event handler was not supplied.</exception>
    public UiInstance Create(IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, EventHandler>? handlers = null)
    {
        return CreateValidated(ValidateValues(values), handlers);
    }

    internal UiInstance CreateValidated(IReadOnlyList<CompiledTemplateValueTarget> validated,
        IReadOnlyDictionary<string, EventHandler>? handlers = null)
    {
        StyleSheet styleSheet = StyleSheet;
        PreparedUi prepared = CompiledUiLoader.PrepareTemplate(_description, handlers, _registry, styleSheet);
        try
        {
            if (styleSheet.Rules.Count != 0) prepared.Instance.SetComponentStyleSheetsCore([styleSheet]);
            if (!ApplyValidated(prepared.Instance, validated))
                throw new InvalidOperationException("A template Label target changed while its initial values were applied.");
            _ = ResolveTargets(prepared.Instance, validated);
            if (prepared.Instance.IsDisposed || prepared.Instance.OwnerThreadId.HasValue || prepared.Instance.Parent is not null)
                throw new InvalidOperationException("A template instance changed ownership while its initial values were applied.");
            return prepared.TakeInstance();
        }
        catch (Exception operationError)
        {
            try { prepared.DisposeIfUnadopted(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException("Template creation failed and its unadopted instance could not be disposed.",
                    operationError, cleanupError);
            }
            throw;
        }
    }

    /// <summary>Updates the text fields in one live instance, leaving its tree and styles intact.</summary>
    /// <param name="instance">The instance returned by this template or an independent copy of it.</param>
    /// <param name="values">Text keyed by the template's declared field names.</param>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> or <paramref name="values"/> is null.</exception>
    /// <exception cref="ArgumentException">A required field is missing, null or invalid.</exception>
    /// <exception cref="InvalidOperationException">The instance no longer contains every template Label target.</exception>
    public void ApplyValues(UiInstance instance, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(instance);
        IReadOnlyList<CompiledTemplateValueTarget> validated = ValidateValues(values);
        instance.VerifyOwnerThread();
        ObjectDisposedException.ThrowIf(instance.IsDisposed, instance);

        var labels = ResolveTargets(instance, validated);
        _ = ApplyValidatedValues(instance, validated, labels, excludedField: null, static () => true);
    }

    internal static bool ApplyValidatedValues(UiInstance instance,
        IReadOnlyList<CompiledTemplateValueTarget> values, IReadOnlyList<Label> labels,
        string? excludedField, Func<bool> isCurrent)
    {
        if (values.Count != labels.Count) throw new ArgumentException("Every template value must have one resolved Label.", nameof(labels));
        UiElement? originalParent = instance.Parent;
        for (int index = 0; index < values.Count; index++)
        {
            if (!isCurrent() || instance.IsDisposed || !ReferenceEquals(instance.Parent, originalParent)) return false;
            CompiledTemplateValueTarget target = values[index];
            if (excludedField is not null && StringComparer.Ordinal.Equals(target.FieldName, excludedField)) continue;
            Label label = labels[index];
            if (!ReferenceEquals(instance.Find<Label>(target.TargetId), label)) return false;
            if (StringComparer.Ordinal.Equals(label.Text, target.Text)) continue;
            label.Text = target.Text;
        }
        return true;
    }

    internal IReadOnlyList<CompiledTemplateValueTarget> ValidateValues(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var supplied = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in values)
            if (pair.Key is not null && !supplied.TryAdd(pair.Key, pair.Value))
                throw new ArgumentException($"Template field '{pair.Key}' was supplied more than once.", nameof(values));

        foreach (string fieldName in _fieldNames)
        {
            if (!supplied.TryGetValue(fieldName, out string? text) || text is null)
            {
                string targetId = _targets.First(target => string.Equals(target.FieldName, fieldName, StringComparison.Ordinal)).TargetId;
                throw new ArgumentException($"Template field '{fieldName}' for Label '{targetId}' requires a non-null text value.", nameof(values));
            }
            try { PlainLabelAdmission.ValidateText(text, $"template field '{fieldName}'"); }
            catch (ArgumentException error)
            {
                string targetId = _targets.First(target => string.Equals(target.FieldName, fieldName, StringComparison.Ordinal)).TargetId;
                throw new ArgumentException($"Template field '{fieldName}' for Label '{targetId}' is invalid: {error.Message}", nameof(values), error);
            }
        }

        return Array.AsReadOnly(_targets.Select(target => new CompiledTemplateValueTarget(
            target.FieldName, target.TargetId, supplied[target.FieldName]!)).ToArray());
    }

    internal static Label[] ResolveTargets(UiInstance instance, IReadOnlyList<CompiledTemplateValueTarget> values)
    {
        var labels = new Label[values.Count];
        for (int index = 0; index < values.Count; index++)
        {
            CompiledTemplateValueTarget target = values[index];
            labels[index] = instance.Find<Label>(target.TargetId) ??
                throw new InvalidOperationException($"Template field '{target.FieldName}' requires Label '{target.TargetId}' in this instance.");
        }
        return labels;
    }

    private static bool ApplyValidated(UiInstance instance, IReadOnlyList<CompiledTemplateValueTarget> values)
    {
        Label[] labels = ResolveTargets(instance, values);
        for (int index = 0; index < values.Count; index++)
        {
            if (instance.IsDisposed || instance.OwnerThreadId.HasValue || instance.Parent is not null) return false;
            Label label = labels[index];
            if (!ReferenceEquals(instance.Find<Label>(values[index].TargetId), label)) return false;
            if (!string.Equals(label.Text, values[index].Text, StringComparison.Ordinal))
                label.Text = values[index].Text;
        }
        return true;
    }
}

/// <summary>Loads styles and builds compiled definitions into a fresh tree before the caller attaches it.</summary>
public static partial class CompiledUiLoader
{
    private static readonly ConditionalWeakTable<UiElement, CompiledUiTemplate> AuthoredTemplates = new();

    internal sealed record RepeatHost(CompiledUiRegistry Registry, IReadOnlyDictionary<string, EventHandler> Handlers,
        ViewDefinition? FixedCard);

    private static readonly ConditionalWeakTable<UiElement, RepeatHost> AuthoredRepeats = new();

    internal static RepeatHost GetAuthoredRepeat(UiElement panel) =>
        AuthoredRepeats.TryGetValue(panel, out var host) ? host :
            throw new InvalidOperationException($"Panel '{panel.Id}' has no compiled repeat.");

    internal static CompiledUiTemplate GetAuthoredTemplate(UiElement target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.VerifyOwnerThread();
        return AuthoredTemplates.TryGetValue(target, out CompiledUiTemplate? template)
            ? template
            : throw new InvalidOperationException($"Element '{target.Id}' has no resolved compiled template resource.");
    }

    /// <summary>Loads a compiled template and its style sheet without creating elements or requiring field values.</summary>
    /// <param name="description">A compiled description with named template text fields.</param>
    /// <param name="registry">The registrations used to validate the description; defaults to Gubb's built-in registry.</param>
    /// <returns>A reusable template with an immutable field map and style sheet.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is null.</exception>
    /// <exception cref="InvalidDataException">The description contains invalid metadata.</exception>
    public static CompiledUiTemplate LoadTemplate(CompiledUiDescription description, CompiledUiRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        registry ??= CompiledUiRegistry.CreateDefault();
        CompiledUiCodec.ValidateForStyleSheetLoading(description, registry);
        if (description.Nodes.Any(node => node.Properties.Any(property =>
            registry.Properties.TryGetValue((node.Kind, property.Key), out CompiledUiRegistry.PropertyDefinition? definition) &&
            definition.FormButtonRole is not null)))
            throw new InvalidDataException("A reusable compiled UI template cannot declare form default or Cancel button roles.");
        var targets = description.Nodes.SelectMany(node => node.Properties
                .Where(property => property.Key == "text-field")
                .Select(property => new CompiledTemplateFieldTarget((string)property.Value.Value!, node.Id!)))
            .ToArray();
        return new CompiledUiTemplate(description, registry,
            () => CreateStyleSheet(description, registry, IndexStyleSources(description.SourceMap)), targets);
    }

    internal static PreparedUi PrepareTemplate(CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler>? handlers, CompiledUiRegistry? registry, StyleSheet styleSheet) =>
        PrepareCore(null, description, handlers, registry, hostedFileBrowserFactory: null, preparedStyleSheet: styleSheet,
            allowTemplateFields: true);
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
        ValidateRootOwner(owner);
        return PrepareCore(owner, description, handlers, registry, hostedFileBrowserFactory: null);
    }

    private static void ValidateRootOwner(UiRoot owner)
    {
        owner.VerifyOwnerThread();
        if (owner.OwnerThreadId.HasValue || owner.Parent is not null)
            throw new InvalidOperationException("PrepareForRoot requires a live, unattached UiRoot.");
    }

    internal static PreparedUi PrepareHostedForRoot(UiRoot owner, CompiledUiDescription description,
        Func<Func<UiElement>?, UiElement> fileBrowserFactory, CompiledUiRegistry registry,
        Dictionary<string, EventHandler> handlerSnapshot, string? hostedFormName = null, string? hostedResourceName = null)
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
            knownDefaultRegistry: true, formName: hostedFormName, hostedResourceName: hostedResourceName);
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
            knownDefaultRegistry: true, includeDesignerNodeIndex: true, allowTemplateFields: true);
    }

    private static PreparedUi PrepareCore(UiRoot? radioOwner, CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler>? handlers, CompiledUiRegistry? registry,
        Func<Func<UiElement>?, UiElement>? hostedFileBrowserFactory, bool knownDefaultRegistry = false, bool includeDesignerNodeIndex = false,
        Dictionary<string, EventHandler>? handlerSnapshot = null, StyleSheet? preparedStyleSheet = null,
        bool allowTemplateFields = false, string? formName = null, string? hostedResourceName = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        // Caller-provided factories and subscriptions can expose or reparent the new elements.
        bool useDefaultRegistry = knownDefaultRegistry || registry is null;
        registry ??= CompiledUiRegistry.CreateDefault();
        Dictionary<string, EventHandler> handlerMap = handlerSnapshot ?? SnapshotEventHandlers(handlers);
        var loadingMetadata = CompiledUiCodec.ValidateForLoading(description, handlerMap, registry, formName, hostedResourceName);
        bool hasTemplateFields = description.Nodes.Any(node => node.Properties.Any(property => property.Key == "text-field"));
        if (hasTemplateFields && !allowTemplateFields)
            throw new InvalidDataException("A compiled description with template text fields must be loaded with LoadTemplate and supplied values.");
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
        UiElement? initialFocusTarget = null;
        Button? defaultButton = null;
        Button? cancelButton = null;

        UiNode?[] created = new UiNode[description.Nodes.Count];
        var colourFieldCaptures = CapturesFor<ColourField.CompiledCapture>("colourfield");
        var listViewCaptures = CapturesFor<ListView.CompiledCapture?>("listview");
        var scrollPanelParts = CapturesFor<ScrollPanel.CompiledCapture>("scrollpanel");

        var datePickerInitialDates = CapturesFor<DateOnly?>("datepicker");
        var calendarModels = CapturesFor<CalendarCompiledModel?>("calendar");
        var listViewInlineStyles = CapturesFor<object[]?>("listview");
        IReadOnlyList<object>?[] expectedInlineDeclarations = specialisedNodes?.Keys.Any(CapturesInlineDeclarations) == true
            ? new IReadOnlyList<object>?[description.Nodes.Count] : [];
        var originalLinkLabelTextNodes = CapturesFor<UiText?>("linklabel");

        var toggleButtonTextNodes = CapturesFor<UiText?>("togglebutton");
        var createdSet = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
        UiElement?[]? componentContentTargets = null;
        var radioGroups = new Dictionary<string, RadioButtonGroup>(StringComparer.Ordinal);
        bool HasCurrentFactoryOwnership(UiElement element)
            => !element.IsDisposed && !element.OwnerThreadId.HasValue && element.Parent is null;
        void RequireCurrentFactoryOwnership(UiElement element)
        {
            if (HasCurrentFactoryOwnership(element)) return;
            throw new InvalidOperationException("A compiled control changed ownership while applying its initial metadata.");
        }
        void ApplyFactoryMetadataChange(UiElement element, Action change)
        {
            try { change(); }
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
        }
        bool HasReplaceablePlainCaption(UiElement element)
        {
            if (element.InternalChildren.Count == 0) return true;
            if (element.InternalChildren.Count != 1 || element.InternalChildren[0] is not UiText text) return false;
            return !text.IsDisposed && !text.OwnerThreadId.HasValue && ReferenceEquals(text.Parent, element) &&
                !createdSet.Contains(text);
        }
        bool IsFreshIndependentFactoryReturn(UiNode root)
        {
            if (root.IsDisposed || root.OwnerThreadId.HasValue || root.Parent is not null || root.ParentLinkRevision != 0 ||
                root.AttachmentVersion != 0) return false;
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<UiNode>();
            pending.Push(root);
            while (pending.TryPop(out UiNode? node))
            {
                if (!visited.Add(node) || node.IsDisposed || node.OwnerThreadId.HasValue || createdSet.Contains(node)) return false;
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
        void TryDisposeRejectedFactoryReturn(UiNode returned)
        {
            try
            {
                if (IsFreshIndependentFactoryReturn(returned)) returned.Dispose();
            }
            catch (Exception cleanupError)
            {
                rejectedFactoryCleanupFailure ??= cleanupError;
            }
        }
        UiInstance? instance = null;

        void CaptureComponentSubtree(UiElement component, int nodeIndex)
        {
            if (component.IsDisposed || component.OwnerThreadId.HasValue || component.Parent is not null || createdSet.Contains(component) ||
                component.ParentLinkRevision != 0 || component.AttachmentVersion != 0)
                throw new InvalidOperationException($"{ComponentReference(nodeIndex)} must return a fresh unattached root for each reference.");
            var pending = new Stack<(UiNode Node, UiElement Parent)>();
            foreach (UiNode child in component.InternalChildren.Reverse()) pending.Push((child, component));
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance) { component };
            while (pending.TryPop(out (UiNode Node, UiElement Parent) entry))
            {
                UiNode node = entry.Node;
                if (!visited.Add(node) || createdSet.Contains(node) || node.IsDisposed || node.OwnerThreadId.HasValue ||
                    node.AttachmentVersion != 0 || node.ParentLinkRevision == 0 || !ReferenceEquals(node.Parent, entry.Parent))
                    throw new InvalidOperationException($"{ComponentReference(nodeIndex)} must return an unattached, internally owned private subtree.");
                UiNode[] children = node is UiElement element ? element.InternalChildren.ToArray() : [];
                if (node is UiElement parent)
                    foreach (UiNode child in children.Reverse()) pending.Push((child, parent));
            }
            UiElement? leakedName = UiNode.EnumerateScopeElements(component).Skip(1).FirstOrDefault(element => element.Id is not null);
            if (leakedName is not null && visited.Any(node => !ReferenceEquals(node, component) && node.ParentLinkRevision != 1))
                throw new InvalidOperationException($"{ComponentReference(nodeIndex)} exposes private ID '{leakedName.Id}' and has a descendant that cannot be proven fresh; its tree was left untouched.");
            createdSet.UnionWith(visited);
            created[nodeIndex] = component;
            if (leakedName is not null)
                throw new InvalidOperationException($"{ComponentReference(nodeIndex)} exposes private ID '{leakedName.Id}'. Private IDs must be placed inside a UiInstance.");

            if (description.Nodes[nodeIndex].Content.Count == 0)
                return;

            if (component is not ICompiledContentHost host)
                throw new InvalidOperationException($"{ComponentReference(nodeIndex)} has caller content but does not implement ICompiledContentHost.");

            // Read the library property once, after the component has entered normal failure cleanup.
            UiElement target = host.Content;
            if (target is null || !visited.Contains(target) || target.IsDisposed || target.InternalChildren.Count != 0)
                throw new InvalidOperationException($"{ComponentReference(nodeIndex)} has an invalid caller content destination.");

            componentContentTargets ??= new UiElement?[description.Nodes.Count];
            componentContentTargets[nodeIndex] = target;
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
                ListViewCompiledModel? listViewModel = definition.Kind == "listview"
                    ? ListViewCompiledModel.Parse((string)definition.Properties.Single(property => property.Key == "model").Value.Value!)
                    : null;
                UiElement element = definition.Kind == "listview"
                    ? CreateRegisteredListView(definition, i, listViewModel!)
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
                    TryDisposeRejectedFactoryReturn(element);
                    throw new InvalidOperationException("The generic root kind is registered for an incompatible element type.");
                }
                created[i] = element;
                createdSet.Add(element);

                if (definition.Kind == "button" && registry.Kinds["button"].BuiltInButton)
                {
                    string? caption = null;
                    StringBuilder? joinedCaption = null;
                    foreach (CompiledContent content in definition.Content)
                    {
                        if (content is not CompiledContent.Text text) continue;
                        if (caption is null)
                        {
                            caption = text.Value;
                            continue;
                        }
                        joinedCaption ??= new StringBuilder(caption);
                        joinedCaption.Append(text.Value);
                    }
                    if (joinedCaption is not null) caption = joinedCaption.ToString();
                    if (caption is not null)
                    {
                        Button button = (Button)element;
                        if (!HasReplaceablePlainCaption(button))
                            throw new InvalidDataException("The loaded Button caption can replace only an empty control or one live owned UiText child.");

                        ApplyFactoryMetadataChange(button, () => button.Caption = caption);
                    }
                }

                if (definition.Kind == "togglebutton")
                {
                    ToggleButton toggleButton = (ToggleButton)element;
                    string caption = ((CompiledContent.Text)definition.Content[0]).Value;
                    ApplyFactoryMetadataChange(toggleButton, () => toggleButton.Caption = caption);

                    UiText? textNode = toggleButton.InternalChildren.Count == 1 && toggleButton.InternalChildren[0] is UiText text &&
                        !text.IsDisposed && !text.OwnerThreadId.HasValue && ReferenceEquals(text.Parent, toggleButton) &&
                        !createdSet.Contains(text) ? text : null;
                    bool hasExpectedContent = caption.Length == 0
                        ? toggleButton.InternalChildren.Count == 0
                        : textNode is not null && string.Equals(textNode.Text, caption, StringComparison.Ordinal);
                    if (!hasExpectedContent)
                        throw new InvalidDataException("The loaded ToggleButton caption must contain exactly one live owned UiText child, or no child for an empty caption.");
                    if (textNode is not null)
                    {
                        createdSet.Add(textNode);
                        toggleButtonTextNodes[i] = textNode;
                    }
                }

                if (definition.Kind == "expander")
                {
                    if (element is not Expander expander || !registry.Kinds[definition.Kind].Matches(element) || expander.IsDisposed ||
                        expander.OwnerThreadId.HasValue || expander.Parent is not null || expander.Tag is not null || expander.Id is not null ||
                        expander.InlineStyle.Declarations.Count != 0 ||
                        !expander.MatchesCompiledPresentation(string.Empty, expanded: true) ||
                        expander.Content.InternalChildren.Count != 0)
                        throw new InvalidOperationException("The reserved 'expander' factory must create a fresh Expander with its original constructor scaffold and default state.");
                    if (definition.Tag == "details") expander.HeaderButton.Tag = "summary";
                }
                if (definition.Kind == "listview" && !((ListView)element).HasCompiledDefaultOuter())
                    throw new InvalidDataException("The registered ListView factory must return a fresh ListView with default outer state.");
                if (i == description.RootNodeIndex) instance = (UiInstance)element;
                if (definition.Kind != "component" && definition.Tag is not null) element.Tag = definition.Tag;
                element.Id = definition.Id;
                SetCompiledClasses(element, definition);
                if (definition.Kind == "listview")
                {
                    ListView view = (ListView)element;
                    listViewCaptures[i] = view.CaptureCompiledState(listViewModel!, ExpectedParentIndex(i));
                    if (!view.CompiledTupleMatches(listViewCaptures[i]!))
                        throw new InvalidDataException("The registered ListView factory must supply the complete compiled tuple and default private parts.");
                }
                if (definition.Kind == "listbox")
                {
                    CompiledPropertyValue? templateKeyProperty = definition.Properties.FirstOrDefault(property => property.Key is "item-template" or "item-template-resource");
                    CompiledPropertyValue? primaryFieldProperty = definition.Properties.FirstOrDefault(property => property.Key == "item-text");
                    if (templateKeyProperty is not null && primaryFieldProperty is not null)
                    {
                        string templateKey = (string)templateKeyProperty.Value.Value!;
                        string primaryField = (string)primaryFieldProperty.Value.Value!;
                        string host = $"ListBox '{definition.Id}'";
                        IReadOnlyDictionary<string, CompiledUiTemplate> templateSource = templateKeyProperty.Key == "item-template"
                            ? registry.Templates
                            : registry.TemplateResources;
                        if (!templateSource.TryGetValue(templateKey, out CompiledUiTemplate? template))
                        {
                            if (templateKeyProperty.Key == "item-template")
                                throw new InvalidDataException($"{host} requires unregistered item template '{templateKey}' for field '{primaryField}'.");
                            throw new InvalidDataException($"{host} requires unresolved item template resource '{templateKey}' for field '{primaryField}'.");
                        }
                        try { ((ListBox)element).ValidateTemplateBinding(template, primaryField); }
                        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
                        {
                            throw new InvalidDataException($"{host} cannot use item template '{templateKey}' with field '{primaryField}': {error.Message}", error);
                        }
                        ((ListBox)element).SetAuthoredTemplate(templateKey, template, primaryField);
                    }
                    var modelProperty = definition.Properties.Single(property => property.Key == "model");
                    registry.Properties[("listbox", "model")].Set(element, modelProperty.Value);
                }
                else if (definition.Kind == "element" && definition.Properties.FirstOrDefault(property =>
                    property.Key is "card-resource" or "card-selector") is { } cardProperty)
                {
                    ViewDefinition? fixedCard = null;
                    if (cardProperty.Value.Value is string name)
                    {
                        if (!registry.CardResources.TryGetValue(name, out var card))
                            throw new InvalidOperationException($"Panel '{definition.Id}' requires the embedded card '{name}'.");
                        fixedCard = new ViewDefinition(card, registry, handlerMap, name);
                    }
                    AuthoredRepeats.Add(element, new(registry, handlerMap, fixedCard));
                }
                else if (definition.Kind == "element" && definition.Properties.FirstOrDefault(property =>
                    property.Key == "item-template-resource") is { } templateResourceProperty)
                {
                    string resourceName = (string)templateResourceProperty.Value.Value!;
                    if (!registry.TemplateResources.TryGetValue(resourceName, out CompiledUiTemplate? authoredTemplate))
                        throw new InvalidDataException($"Element '{definition.Id}' requires unresolved item template resource '{resourceName}'.");
                    AuthoredTemplates.Add(element, authoredTemplate);
                }
                if (definition.Kind == "slider" && registry.Kinds["slider"].BuiltInSlider &&
                    definition.Properties.Any(property => property.Key is "minimum" or "maximum"))
                {
                    if (element is not Slider slider)
                        throw new InvalidDataException("A slider with authored bounds requires a Slider control.");
                    (int minimum, int maximum) = CompiledUiCodec.ReadSliderBounds(definition);
                    ApplyFactoryMetadataChange(slider, () => slider.SetRange(minimum, maximum));
                }
                if (definition.Kind == "rangeslider" && registry.Kinds["rangeslider"].BuiltInRangeSlider)
                {
                    if (element is not RangeSlider rangeSlider)
                        throw new InvalidDataException("A range slider requires a RangeSlider control.");
                    (int minimum, int maximum, int lower, int upper) = CompiledUiCodec.ReadRangeSliderSelection(definition);
                    ApplyFactoryMetadataChange(rangeSlider, () => rangeSlider.SetRange(minimum, maximum));
                    ApplyFactoryMetadataChange(rangeSlider, () => rangeSlider.SetSelection(lower, upper));
                }
                List<object>? expectedInline = CapturesInlineDeclarations(definition.Kind) ? [] : null;
                string? authoredHighlightLanguage = null;
                string? authoredHighlightPalette = null;
                bool isBuiltInRating = definition.Kind == "rating" && registry.Kinds["rating"].BuiltInRating;
                CompiledPropertyValue? ratingMaximum = isBuiltInRating
                    ? definition.Properties.FirstOrDefault(property => property.Key == "maximum")
                    : null;
                foreach (CompiledPropertyValue property in definition.Properties)
                {
                    if (isBuiltInRating && ratingMaximum is { } authoredMaximum &&
                        (property.Key is "maximum" or "value"))
                    {
                        CompiledUiRegistry.PropertyDefinition maximumDefinition = registry.Properties[("rating", "maximum")];
                        ApplyFactoryMetadataChange(element, () => maximumDefinition.Set(element, authoredMaximum.Value));
                        ratingMaximum = null;
                    }
                    if (isBuiltInRating && property.Key == "maximum") continue;
                    if (definition.Kind == "listbox" && property.Key == "model") continue;
                    if (definition.Kind == "listbox" && property.Key is "item-template" or "item-template-resource" or "item-text") continue;
                    if (definition.Kind == "element" && property.Key == "item-template-resource") continue;
                    if (definition.Kind == "slider" && registry.Kinds["slider"].BuiltInSlider && (property.Key is "minimum" or "maximum")) continue;
                    if (definition.Kind == "rangeslider" && registry.Kinds["rangeslider"].BuiltInRangeSlider &&
                        property.Key is "minimum" or "maximum" or "lower-value" or "upper-value") continue;
                    // The built-in TimePicker constructor already consumed these codec values.
                    if (definition.Kind == "timepicker" && registry.Kinds[definition.Kind].BuiltInTimePicker) continue;
                    if (definition.Kind == "textarea" && registry.Kinds[definition.Kind].BuiltInTextEditor)
                    {
                        if (property.Key == "highlight-language") { authoredHighlightLanguage = (string)property.Value.Value!; continue; }
                        if (property.Key == "highlight-palette") { authoredHighlightPalette = (string)property.Value.Value!; continue; }
                    }
                    var propertyDefinition = registry.Properties[(definition.Kind, property.Key)];
                    ApplyFactoryMetadataChange(element, () => propertyDefinition.Set(element, property.Value));
                    if (propertyDefinition.FormButtonRole is { } formButtonRole)
                    {
                        if (element is not Button roleButton)
                            throw new InvalidDataException("A compiled form button role requires a Button.");
                        if (formButtonRole == CompiledUiRegistry.CompiledFormButtonRole.Default) defaultButton = roleButton;
                        if (formButtonRole == CompiledUiRegistry.CompiledFormButtonRole.Cancel) cancelButton = roleButton;
                    }
                    if (initialFocusTarget is null && propertyDefinition.IsAutofocusMarker)
                    {
                        if (definition.Kind == "component")
                        {
                            initialFocusTarget = element;
                        }
                        else
                        {
                            initialFocusTarget = element as Control;
                            if (initialFocusTarget is null)
                                element.TryChooseFocusPart(null, (part, isCurrent) =>
                                {
                                    if (!isCurrent()) return false;
                                    initialFocusTarget = part;
                                    return true;
                                });
                        }
                    }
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
                    if (declaration.DeclarationKind is CompiledStyleDeclarationKind.Typed or CompiledStyleDeclarationKind.TypedSpacing)
                    {
                        var compiledDeclaration = (IStyleDeclaration)registry.MakeDeclaration(declaration);
                        element.InlineStyle.AddTypedFromCompiled(compiledDeclaration, expectedInline);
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
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'scrollbar' kind must return a fresh actual ScrollBar.");
                }
                if (returned is not ScrollBar bar || !kind.Matches(returned) ||
                    bar.InternalChildren.Count != 0 || bar.Tag is not null || bar.Id is not null ||
                    !bar.Classes.Contains("gubb-scrollbar", StringComparer.Ordinal) || bar.InlineStyle.Declarations.Count != 0 || bar.LocalStyle.Entries.Any())
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'scrollbar' kind must return a fresh actual ScrollBar with an empty authored leaf and constructor defaults.");
                }
                if (!bar.HasCompiledTarget(viewport, orientation))
                {
                    TryDisposeRejectedFactoryReturn(bar);
                    throw new InvalidOperationException("The reserved 'scrollbar' factory must return a ScrollBar bound to the expected fresh viewport and orientation.");
                }
                created[i] = bar;
                createdSet.Add(bar);
                if (definition.Tag is not null) bar.Tag = definition.Tag;
                bar.Id = definition.Id;
                SetCompiledClasses(bar, definition);
                foreach (var property in definition.Properties) registry.Properties[(definition.Kind, property.Key)].Set(bar, property.Value);
                for (int declarationIndex = 0; declarationIndex < definition.InlineStyle.Count; declarationIndex++)
                {
                    CompiledStyleValue declaration = definition.InlineStyle[declarationIndex];
                    if (declaration.DeclarationKind is CompiledStyleDeclarationKind.Typed or CompiledStyleDeclarationKind.TypedSpacing)
                        bar.InlineStyle.AddTypedFromCompiled((IStyleDeclaration)registry.MakeDeclaration(declaration));
                    else
                        bar.InlineStyle.AddAuthoredFromCompiled((AuthoredCssDeclaration)registry.MakeDeclaration(declaration,
                            styleSources?.GetValueOrDefault(new(CompiledSourceRecordKind.InlineDeclaration, i, declarationIndex)),
                            $"inline:{i}:{declarationIndex}"));
                }
            }

            CheckSelectsAndInitialiseTabViews();

            StyleSheet styleSheet = preparedStyleSheet ?? CreateStyleSheet(description, registry, styleSources);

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
                if (definition.Kind == "component" && definition.Content.Count != 0)
                    VerifyComponentContentTarget(i);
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

                    }
                    else if (content is CompiledContent.Text text)
                    {
                        if (definition.Kind == "togglebutton" ||
                            definition.Kind == "button" && registry.Kinds["button"].BuiltInButton) continue;
                        var textNode = new UiText(text.Value);
                        contentParent.AddChild(textNode);
                    }
                }
                if (definition.Kind == "element" && definition.Properties.FirstOrDefault(property =>
                    property.Key == "component-resource") is { } componentResourceProperty)
                {
                    string resourceName = (string)componentResourceProperty.Value.Value!;
                    if (!registry.TemplateResources.TryGetValue(resourceName, out CompiledUiTemplate? componentTemplate))
                        throw new InvalidDataException($"Element '{definition.Id}' requires unresolved compiled component resource '{resourceName}'.");
                    if (componentTemplate.HasTextFields || componentTemplate.HasComponentResources)
                        throw new InvalidDataException($"Compiled component resource '{resourceName}' cannot require template text fields or contain another component resource.");
                    UiInstance component = componentTemplate.Create(new Dictionary<string, string>(StringComparer.Ordinal));
                    createdSet.Add(component);
                    contentParent.AddChild(component);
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
                    !HasCompiledClasses(radio, definition) ||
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
                    !HasCompiledClasses(bar, definition))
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
                bool? isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled") is { } enabledProperty
                    ? (bool)enabledProperty.Value.Value! : null;
                bool? isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is { } tabStopProperty
                    ? (bool)tabStopProperty.Value.Value! : null;
                if (!HasCompiledClasses(list, definition) || !list.CompiledModelMatches(model, definition.Tag, isEnabled, isTabStop))
                    throw new InvalidDataException("The loaded ListBox model or generated visual scaffold changed during preparation.");
                if (list.AuthoredTemplateBinding is { } authoredTemplate)
                {
                    try { list.ValidateTemplateBinding(authoredTemplate.Template, authoredTemplate.PrimaryField); }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        CompiledPropertyValue templateProperty = definition.Properties.Single(property => property.Key is "item-template" or "item-template-resource");
                        string templateReference = (string)templateProperty.Value.Value!;
                        throw new InvalidDataException($"Loaded ListBox '{definition.Id}' no longer has an empty, idle binding state for item template '{templateReference}' and field '{authoredTemplate.PrimaryField}'.", error);
                    }
                }
                list.ReleaseCompiledSeedIdentity();
            }
            foreach (int i in NodesOfKind("listview"))
            {
                var definition = description.Nodes[i];
                var view = (ListView)created[i]!;
                bool? isEnabled = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled") is { } enabledProperty
                    ? (bool)enabledProperty.Value.Value! : null;
                bool? isTabStop = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop") is { } tabStopProperty
                    ? (bool)tabStopProperty.Value.Value! : null;
                if (!view.CompiledStateMatches(listViewCaptures[i]!, definition.Tag, definition.Id, definition.Classes, listViewInlineStyles[i]!,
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
                if (!colourField.CompiledStateMatches(colourFieldCaptures[i], model, definition.Tag, definition.Id, definition.Classes, ExpectedParent(i)))
                    throw new InvalidDataException("The loaded ColourField, its owned Editor and Swatch, or its passive preview changed during preparation.");
            }
            foreach (int i in NodesOfKind("scrollpanel"))
            {
                var definition = description.Nodes[i];
                var panel = (ScrollPanel)created[i]!;
                double? height = ReadScrollPanelHeight(definition);
                bool horizontalScrollBar = ReadScrollPanelHorizontalScrollBar(definition);
                UiElement expectedParent = ExpectedParent(i) ?? throw new InvalidDataException("A compiled ScrollPanel requires an authored parent.");
                UiNode[] expectedChildren = definition.Content.Cast<CompiledContent.Node>().Select(child => created[child.Index]!).ToArray();
                IReadOnlyList<object> expectedInline = expectedInlineDeclarations[i] ??
                    throw new InvalidDataException("A compiled ScrollPanel has no captured inline style declarations.");
                UiElement contentRoot = panel.Content;
                if (!panel.HasCompiledScaffold(scrollPanelParts[i], height, horizontalScrollBar, requireFresh: false, expectedTag: definition.Tag) || !ReferenceEquals(panel.Parent, expectedParent) || panel.Id != definition.Id ||
                    !HasCompiledClasses(panel, definition) ||
                    panel.InlineStyle.Declarations.Count != expectedInline.Count ||
                    !panel.InlineStyle.Declarations.Zip(expectedInline).All(pair => ReferenceEquals(pair.First, pair.Second)) ||
                    contentRoot.InternalChildren.Count != expectedChildren.Length ||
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
                    !HasCompiledClasses(picker, definition) ||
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
                    !calendar.HasCompiledModelState(model.DisplayMonth, model.SelectedDate) ||
                    calendar.Tag != definition.Tag || calendar.Id != definition.Id ||
                    !HasCompiledClasses(calendar, definition) ||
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
            var prepared = new PreparedUi(instance!, styleSheet, initialFocusTarget, authoredMenus, designerNodeIndex,
                defaultButton, cancelButton);
            foreach (int i in NodesOfKind("treeview"))
                ((TreeView)created[i]!).ReleaseCompiledRollbackScaffold();
            return prepared;
        }
        catch (Exception primaryError)
        {
            var cleanupFailures = new List<Exception>();
            if (rejectedFactoryCleanupFailure is not null) cleanupFailures.Add(rejectedFactoryCleanupFailure);
            var attempted = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);

            foreach (RadioButtonGroup group in radioGroups.Values)
            {
                try { group.Dispose(); }
                catch (Exception error) { cleanupFailures.Add(error); }
            }

            foreach (UiNode? node in created)
                if (node is not null) DisposeIfStillOwned(node);
            if (instance is not null) DisposeIfStillOwned(instance);
            bool retired;
            do
            {
                retired = false;
                foreach (UiNode node in createdSet)
                    retired |= DisposeIfStillOwned(node);
            } while (retired);

            if (cleanupFailures.Count != 0)
                throw new AggregateException("Compiled UI preparation failed and cleanup reported errors.",
                    new[] { primaryError }.Concat(cleanupFailures));
            throw;

            bool DisposeIfStillOwned(UiNode node)
            {
                if (node.IsDisposed || node.OwnerThreadId.HasValue || node.Parent is not null ||
                    !createdSet.Contains(node) || !attempted.Add(node)) return false;
                try
                {
                    node.Dispose();
                    return true;
                }
                catch (Exception error)
                {
                    cleanupFailures.Add(error);
                    return true;
                }
            }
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
                    !registry.Kinds[definition.Kind].Matches(numeric) || !numeric.IsPendingCompiled)
                    throw new InvalidDataException("The registered NumericUpDown factory or property setters did not preserve the pending descriptor and scaffold.");
                numeric.CompleteCompiledInitialisation(value, minimum, maximum, increment, isEnabled, isTabStop);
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
                var enabledProperty = definition.Properties.FirstOrDefault(property => property.Key == "is-enabled");
                var tabStopProperty = definition.Properties.FirstOrDefault(property => property.Key == "is-tab-stop");
                string expectedCaption = ((CompiledContent.Text)definition.Content[0]).Value;
                UiElement? expectedParent = ExpectedParent(i);
                UiText? textNode = toggleButtonTextNodes[i];
                bool captionChildMatches = expectedCaption.Length == 0
                    ? textNode is null && toggleButton is not null && toggleButton.InternalChildren.Count == 0
                    : textNode is not null && toggleButton is not null && toggleButton.InternalChildren.Count == 1 &&
                        ReferenceEquals(toggleButton.InternalChildren[0], textNode) && !textNode.IsDisposed &&
                        ReferenceEquals(textNode.Parent, toggleButton) && string.Equals(textNode.Text, expectedCaption, StringComparison.Ordinal);
                if (toggleButton is null ||
                    toggleButton.IsDisposed || toggleButton.OwnerThreadId.HasValue || !ReferenceEquals(toggleButton.Parent, expectedParent) ||
                    toggleButton.Tag != definition.Tag || toggleButton.Id != definition.Id ||
                    !HasCompiledClasses(toggleButton, definition) ||
                    !string.Equals(toggleButton.Caption, expectedCaption, StringComparison.Ordinal) ||
                    !toggleButton.HasDefaultInteractionStateForCompiledLoading() ||
                    !captionChildMatches)
                    throw new InvalidDataException("The loaded ToggleButton metadata, caption text, interaction state, or parent changed during preparation.");

                bool checkedValueMatches = checkedProperty is null || toggleButton.IsChecked == (bool)checkedProperty.Value.Value!;
                bool enabledValueMatches = enabledProperty is null || toggleButton.IsEnabled == (bool)enabledProperty.Value.Value!;
                bool tabStopValueMatches = tabStopProperty is null || toggleButton.IsTabStop == (bool)tabStopProperty.Value.Value!;
                if (!checkedValueMatches || !enabledValueMatches || !tabStopValueMatches)
                    throw new InvalidDataException("The loaded ToggleButton did not preserve an authored IsChecked, IsEnabled or IsTabStop value.");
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
                    expander.Tag != definition.Tag || (definition.Tag == "details" && expander.HeaderButton.Tag != "summary") ||
                    !expander.MatchesCompiledPresentation(caption, expanded) || actualChildren.Count != expectedChildren.Length ||
                    expectedChildren.Where((child, childIndex) => !ReferenceEquals(actualChildren[childIndex], child) || !ReferenceEquals(child.Parent, expander.Content)).Any())
                    throw new InvalidDataException("The loaded Expander metadata, constructor-owned parts, presentation, or authored child order changed during preparation.");
            }
        }

        UiElement CreateRegisteredElement(CompiledNodeDefinition definition, int nodeIndex)
        {
            CompiledControlConstructionData.TimePicker? timePickerConstruction = null;
            string kindKey = definition.Kind;
            var kind = registry.Kinds[kindKey];
            UiElement candidate;
            UiElement? newlyCapturedComponent = null;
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
                double? height = ReadScrollPanelHeight(definition);
                bool horizontalScrollBar = ReadScrollPanelHorizontalScrollBar(definition);
                UiElement returned = kind.BuiltInScrollPanel && kind.DerivedFactory is null
                    ? height is double fixedHeight ? new ScrollPanel(fixedHeight, horizontalScrollBar) : new ScrollPanel(horizontalScrollBar)
                    : kind.Create(new CompiledControlConstruction(kindKey, definition.Id,
                        new CompiledControlConstructionData.ScrollPanel(height, horizontalScrollBar))) ?? throw new InvalidOperationException("Kind 'scrollpanel' returned null.");
                if (returned is not ScrollPanel scrollPanel)
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'scrollpanel' factory must return a ScrollPanel.");
                }
                var scrollPanelCapture = new ScrollPanel.CompiledCapture();
                scrollPanelCapture.Capture(scrollPanel);
                if (!kind.Matches(returned) || !scrollPanel.HasCompiledScaffold(scrollPanelCapture, height, horizontalScrollBar, requireFresh: true))
                {
                    TryDisposeRejectedFactoryReturn(scrollPanel);
                    throw new InvalidOperationException("The reserved 'scrollpanel' kind must create a fresh ScrollPanel with its compiled sizing and owned scaffold.");
                }
                scrollPanelParts[nodeIndex] = scrollPanelCapture;
                candidate = scrollPanel;
            }
            else if (definition.Kind == "scrollviewport")
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(kindKey, definition.Id)) ?? throw new InvalidOperationException("Kind 'scrollviewport' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null || createdSet.Contains(returned))
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'scrollviewport' kind must return a fresh unattached element.");
                }
                if (returned is not ScrollViewport viewport || !kind.Matches(returned) || viewport.InternalChildren.Count != 0)
                {
                    TryDisposeRejectedFactoryReturn(returned);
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
                (CompiledComponentRegistration registration, IReadOnlyDictionary<string, string> parameters) = loadingMetadata.GetComponent(nodeIndex);
                UiElement? returned = registration.ParameterizedFactory is { } parameterizedFactory
                    ? parameterizedFactory(registration.ResolveParameters(parameters), definition.Content.Count != 0)
                    : registration.Factory();
                candidate = returned ?? throw new InvalidOperationException($"{ComponentReference(nodeIndex)} factory returned null.");
                CaptureComponentSubtree(candidate, nodeIndex);

                if (registration.DefaultStyleSheets.Count != 0)
                {
                    var componentStyleSheets = new List<StyleSheet>(candidate.ComponentStyleSheets);
                    foreach (StyleSheet sheet in registration.DefaultStyleSheets)
                        if (!componentStyleSheets.Any(existing => ReferenceEquals(existing, sheet))) componentStyleSheets.Add(sheet);
                    candidate.SetComponentStyleSheetsCore(componentStyleSheets);
                }
                newlyCapturedComponent = candidate;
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
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'datepicker' kind must create a DatePicker.");
                }
                var picker = (DatePicker)returned;
                if (!kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(picker);
                    throw new InvalidOperationException("The reserved 'datepicker' kind must create a DatePicker.");
                }
                if (picker.IsMasked != masked)
                {
                    TryDisposeRejectedFactoryReturn(picker);
                    throw new InvalidOperationException("The reserved 'datepicker' kind must preserve its compiled picker mode.");
                }
                if (picker.IsDisposed || picker.OwnerThreadId.HasValue || picker.Parent is not null || createdSet.Contains(picker))
                {
                    TryDisposeRejectedFactoryReturn(picker);
                    throw new InvalidOperationException("The reserved 'datepicker' kind must return a fresh unattached DatePicker.");
                }
                if (!picker.HasCompiledInitialDateState(initialDate, requireFresh: true))
                {
                    TryDisposeRejectedFactoryReturn(picker);
                    throw new InvalidOperationException("The reserved 'datepicker' kind must create a fresh DatePicker with its authored constructor date and original button.");
                }
                datePickerInitialDates[nodeIndex] = initialDate;
                candidate = picker;
            }
            else if (definition.Kind == "timepicker")
            {
                if (!CompiledUiCodec.TryReadTimePicker(definition, out TimeOnly initialTime, out bool masked,
                    out TimePickerPrecision precision, out _))
                    throw new InvalidDataException("The compiled TimePicker selected time is invalid.");
                timePickerConstruction = new CompiledControlConstructionData.TimePicker(initialTime, masked, precision);
                UiElement returned = kind.BuiltInTimePicker && kind.DerivedFactory is null
                    ? new TimePicker(initialTime, masked, precision)
                    : kind.Create(new CompiledControlConstruction(kindKey, definition.Id, timePickerConstruction))
                        ?? throw new InvalidOperationException("Kind 'timepicker' returned null.");
                if (returned is not TimePicker)
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'timepicker' kind must create a TimePicker.");
                }
                candidate = returned;
            }
            else candidate = kind.Create(new CompiledControlConstruction(kindKey, definition.Id)) ?? throw new InvalidOperationException($"Kind '{kindKey}' returned null.");
            if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null)
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException($"Kind '{kindKey}' must create a fresh, unattached element for each node.");
            }
            if (createdSet.Contains(candidate) && !ReferenceEquals(candidate, newlyCapturedComponent))
                throw new InvalidOperationException($"Kind '{kindKey}' returned an element already used for another node.");
            if (timePickerConstruction is { } timeData && candidate is TimePicker timePicker &&
                !timePicker.MatchesCompiledConstruction(timeData.SelectedTime, timeData.Masked, timeData.Precision))
            {
                TryDisposeRejectedFactoryReturn(timePicker);
                throw new InvalidOperationException("The reserved 'timepicker' kind must preserve its authored constructor time, mode, precision and working parts.");
            }
            if (kindKey == "togglebutton")
            {
                if (candidate is not ToggleButton toggleButton || !kind.Matches(candidate))
                {
                    TryDisposeRejectedFactoryReturn(candidate);
                    throw new InvalidOperationException("The reserved 'togglebutton' factory must create a ToggleButton or subclass.");
                }
                bool hasExpectedFactoryScaffold = toggleButton.Tag == "button" && toggleButton.Id is null &&
                    toggleButton.InlineStyle.Declarations.Count == 0 &&
                    toggleButton.HasDefaultInteractionStateForCompiledLoading();
                if (!hasExpectedFactoryScaffold || !HasReplaceablePlainCaption(toggleButton))
                {
                    TryDisposeRejectedFactoryReturn(toggleButton);
                    throw new InvalidOperationException("The reserved 'togglebutton' factory must create a fresh ToggleButton with no child or one live owned UiText child, its default tag, id and inline style, and no active interaction state.");
                }

            }
            if (kindKey == "toolbar" && (candidate is not ToolBar toolbar || !kind.Matches(candidate) || !HasFreshToolBarDefaults(toolbar)))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("The reserved 'toolbar' kind must create a fresh empty ToolBar with its constructor defaults.");
            }
            if (kindKey == "colourfield")
            {
                if (candidate is not ColourField colourField)
                {
                    TryDisposeRejectedFactoryReturn(candidate);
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
                    TryDisposeRejectedFactoryReturn(colourField);
                    throw;
                }
            }
            if (kindKey == "treeview")
            {
                if (candidate is not TreeView tree || !tree.IsPendingCompiledLoad)
                {
                    TryDisposeRejectedFactoryReturn(candidate);
                    throw new InvalidOperationException("The reserved 'treeview' kind must create a pending TreeView.");
                }
                if (!kind.Matches(candidate) || !tree.IsCompiledScaffoldPristine())
                {
                    TryDisposeRejectedFactoryReturn(tree);
                    throw new InvalidOperationException("The reserved 'treeview' factory must create a fresh TreeView with its original scaffold.");
                }
            }
            if (kindKey == "listbox" &&
                (candidate is not ListBox list || !kind.Matches(candidate) || !list.HasPristineCompiledScaffold()))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("The reserved 'listbox' factory must create a fresh ListBox with its original scaffold.");
            }
            if (kindKey == "numericupdown" &&
                (candidate is not NumericUpDown numeric || !kind.Matches(candidate) || !numeric.IsPendingCompiled || !numeric.HasPristineCompiledScaffold()))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("The reserved 'numericupdown' kind must create a fresh pending NumericUpDown with its original scaffold.");
            }
            if (kindKey == "linklabel")
            {
                if (candidate is not LinkLabel linkLabel || !kind.Matches(candidate) ||
                    linkLabel.OriginalTextChildForCompiledLoading() is not { } originalText)
                {
                    TryDisposeRejectedFactoryReturn(candidate);
                    throw new InvalidOperationException("The reserved 'linklabel' kind must create a fresh LinkLabel with its original empty text child and default interaction state.");
                }
                originalLinkLabelTextNodes[nodeIndex] = originalText;
            }
            if (kindKey == "image" && (candidate is not Image image || !kind.Matches(candidate) ||
                image.Source is not null || candidate.InternalChildren.Count != 0))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("The reserved 'image' kind must create a fresh empty Image with no source or authored children.");
            }
            if (!kind.Matches(candidate) || kindKey == "tabview" && (candidate is not TabView tabView || !tabView.IsPendingCompiledLoad) ||
                kindKey == "select" && (candidate is not DropDownList dropDown || !dropDown.IsPendingCompiledLoad))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException(kindKey == "tabview"
                    ? "The reserved 'tabview' kind must create a pending TabView."
                    : kindKey == "select" ? "The reserved 'select' kind must create a pending DropDownList."
                    : $"Kind '{kindKey}' returned an incompatible element type.");
            }
            if (candidate is UiRoot or UiInstance)
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException($"Kind '{kindKey}' cannot create a root or nested instance.");
            }
            if (kindKey == "combobox")
            {
                string modelJson = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
                if (candidate is not ComboBox combo || !kind.Matches(candidate) || !combo.HasPristineCompiledScaffold())
                {
                    TryDisposeRejectedFactoryReturn(candidate);
                    throw new InvalidOperationException("The reserved 'combobox' kind must create a fresh ComboBox with its original private scaffold and default state.");
                }
                try { combo.VerifyCompiledSourceModel(modelJson); }
                catch
                {
                    TryDisposeRejectedFactoryReturn(combo);
                    throw;
                }
            }
            return candidate;
        }

        UiElement CreateRegisteredListView(CompiledNodeDefinition definition, int nodeIndex, ListViewCompiledModel model)
        {
            var kind = registry.Kinds[definition.Kind];
            ListView candidate;
            if (kind.BuiltInListView && kind.DerivedFactory is null)
            {
                candidate = ListView.CreateCompiled(model);
            }
            else
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id,
                    model)) ?? throw new InvalidOperationException("Kind 'listview' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null)
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("Kind 'listview' must create a fresh, unattached element for each node.");
                }
                if (createdSet.Contains(returned))
                    throw new InvalidOperationException("Kind 'listview' returned an element already used for another node.");
                if (returned is not ListView list || !kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'listview' factory must return a ListView.");
                }
                candidate = list;
            }
            if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("Kind 'listview' must create a fresh, unattached element for each node.");
            }
            created[nodeIndex] = candidate;
            createdSet.Add(candidate);
            if (kind.DerivedFactory is not null)
            {
                candidate.InitializeCompiledFactoryModel(model);
                if (!HasCurrentFactoryOwnership(candidate))
                    throw new InvalidOperationException("A derived ListView changed its ownership while applying the compiled model.");
            }
            return candidate;
        }

        UiElement CreateRegisteredBarChart(CompiledNodeDefinition definition, int nodeIndex)
        {
            var kind = registry.Kinds[definition.Kind];
            BarChartCompiledModel model = BarChartCompiledModel.Parse((string)definition.Properties.Single(property => property.Key == "model").Value.Value!);
            bool usesBuiltInFactory = kind.BuiltInBarChart && kind.DerivedFactory is null;
            BarChart candidate;
            if (usesBuiltInFactory)
            {
                candidate = new BarChart(model.Maximum);
            }
            else
            {
                UiElement returned = kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, model)) ?? throw new InvalidOperationException("Kind 'barchart' returned null.");
                if (returned.IsDisposed || returned.OwnerThreadId.HasValue || returned.Parent is not null || createdSet.Contains(returned))
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("Kind 'barchart' must create a fresh, unattached element for each node.");
                }
                if (returned is not BarChart || !kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'barchart' factory must return a BarChart.");
                }
                var chart = (BarChart)returned;
                candidate = chart;
            }
            if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("Kind 'barchart' must create a fresh, unattached element for each node.");
            }
            created[nodeIndex] = candidate;
            createdSet.Add(candidate);
            if (kind.BuiltInBarChart || kind.DerivedFactory is not null)
                candidate.SetBars(model.Bars);
            if (!HasCurrentFactoryOwnership(candidate))
                throw new InvalidOperationException("A BarChart changed its ownership while applying the compiled model.");
            if (!usesBuiltInFactory && (candidate.Maximum != model.Maximum || !candidate.Bars.SequenceEqual(model.Bars)))
                throw new InvalidDataException("The registered BarChart factory must supply the complete compiled tuple.");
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
            bool verifyFactoryModel;
            if (definition.Kind == "propertygrid")
            {
                propertyGridModel = PropertyGridCompiledModel.Parse(json);
                bool useBuiltInFactory = kind.BuiltInPropertyGrid && kind.DerivedFactory is null;
                verifyFactoryModel = !useBuiltInFactory;
                candidate = useBuiltInFactory
                    ? new PropertyGrid(propertyGridModel.Items.Select(item =>
                        new PropertyGridItem(item.Key, item.Name, item.Value, item.IsReadOnly)))
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, propertyGridModel));
            }
            else if (definition.Kind == "datagrid")
            {
                dataGridModel = DataGridCompiledModel.Parse(json);
                bool useBuiltInFactory = kind.BuiltInDataGrid && kind.DerivedFactory is null;
                verifyFactoryModel = !useBuiltInFactory;
                candidate = useBuiltInFactory
                    ? new DataGrid(dataGridModel.Columns, dataGridModel.Rows.Select(row => (IReadOnlyList<string>)row))
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, dataGridModel));
            }
            else
            {
                statusBarModel = StatusBarCompiledModel.Parse(json);
                bool useBuiltInFactory = kind.BuiltInStatusBar && kind.DerivedFactory is null;
                verifyFactoryModel = !useBuiltInFactory;
                candidate = useBuiltInFactory
                    ? new StatusBar(statusBarModel.Panels.Select(panel => new StatusBarPanel(panel.Text, panel.Width)))
                    : kind.Create(new CompiledControlConstruction(definition.Kind, definition.Id, statusBarModel));
            }
            if (candidate is null)
                throw new InvalidOperationException($"Kind '{definition.Kind}' returned null.");
            if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException($"Kind '{definition.Kind}' must create a fresh, unattached element for each node.");
            }

            try
            {
                if (definition.Kind == "propertygrid")
                {
                    if (candidate is not PropertyGrid propertyGrid || !kind.Matches(candidate))
                        throw new InvalidOperationException("The reserved 'propertygrid' factory must return a PropertyGrid.");
                    if (verifyFactoryModel) propertyGridModel!.Verify(propertyGrid);
                }
                else if (definition.Kind == "datagrid")
                {
                    if (candidate is not DataGrid dataGrid || !kind.Matches(candidate))
                        throw new InvalidOperationException("The reserved 'datagrid' factory must return a DataGrid.");
                    if (verifyFactoryModel) dataGridModel!.Verify(dataGrid);
                }
                else
                {
                    if (candidate is not StatusBar statusBar || !kind.Matches(candidate))
                        throw new InvalidOperationException("The reserved 'statusbar' factory must return a StatusBar.");
                    if (verifyFactoryModel) statusBarModel!.Verify(statusBar);
                }
            }
            catch
            {
                TryDisposeRejectedFactoryReturn(candidate);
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
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("Kind 'calendar' must return a fresh unattached element.");
                }
                if (returned is not Calendar calendar || !kind.Matches(returned))
                {
                    TryDisposeRejectedFactoryReturn(returned);
                    throw new InvalidOperationException("The reserved 'calendar' factory must return a Calendar.");
                }
                candidate = calendar;
            }
            if (!kind.Matches(candidate) || candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null || createdSet.Contains(candidate))
            {
                TryDisposeRejectedFactoryReturn(candidate);
                throw new InvalidOperationException("Kind 'calendar' must return a fresh unattached Calendar.");
            }
            if (!candidate.HasCompiledInitialState(model.DisplayMonth, model.SelectedDate, requireFresh: true))
            {
                TryDisposeRejectedFactoryReturn(candidate);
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
                "component" => componentContentTargets?[parentIndex] ?? parent,
                "groupbox" => ((GroupBox)parent).Content,
                "expander" => ((Expander)parent).Content,
                "scrollpanel" => ((ScrollPanel)parent).Content,
                "splitcontainer" => contentIndex == 0 ? ((SplitContainer)parent).FirstPane : ((SplitContainer)parent).SecondPane,
                "splitbutton" => ((SplitButton)parent).PrimaryButton,
                _ => parent
            };
        }

        string ComponentReference(int nodeIndex)
        {
            string key = loadingMetadata.GetComponent(nodeIndex).Registration.Key;
            return CompiledUiCodec.FormatComponentReference(description, nodeIndex, key, description.Nodes[nodeIndex].Id,
                formName, hostedResourceName);
        }

        void VerifyComponentContentTarget(int parentIndex)
        {
            // Later factories may have moved the panel or added children before insertion.
            UiElement target = componentContentTargets![parentIndex]!;
            if (target.IsDisposed || target.InternalChildren.Count != 0)
                throw new InvalidOperationException($"{ComponentReference(parentIndex)} has a caller content destination that is disposed or no longer empty.");

            for (UiNode? current = target; current is not null; current = current.Parent)
            {
                if (current is UiInstance)
                    throw new InvalidOperationException($"{ComponentReference(parentIndex)} has a caller content destination behind a nested UiInstance.");
                if (current.IsDisposed || !createdSet.Contains(current))
                    break;
                if (ReferenceEquals(current, created[parentIndex]))
                    return;
            }

            throw new InvalidOperationException($"{ComponentReference(parentIndex)} has a caller content destination detached from its component.");
        }
    }

    internal static Dictionary<string, EventHandler> SnapshotEventHandlers(
        IReadOnlyDictionary<string, EventHandler>? handlers)
    {
        var snapshot = new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        if (handlers is not null)
            foreach (var pair in handlers)
            {
                if (pair.Key is null)
                    throw new InvalidDataException("An event handler key cannot be null.");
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

    private static void SetCompiledClasses(UiElement element, CompiledNodeDefinition definition)
    {
        IEnumerable<string> classes = element.Classes.Concat(definition.Classes);
        string? requiredClass = RequiredCompiledClass(definition.Kind);
        if (requiredClass is not null) classes = classes.Append(requiredClass);
        element.SetClasses(classes);
    }

    private static bool HasCompiledClasses(UiElement element, CompiledNodeDefinition definition)
    {
        if (definition.Classes.Any(@class => !element.Classes.Contains(@class, StringComparer.Ordinal))) return false;
        string? requiredClass = RequiredCompiledClass(definition.Kind);
        return requiredClass is null || element.Classes.Contains(requiredClass, StringComparer.Ordinal);
    }

    private static string? RequiredCompiledClass(string kind) => kind switch
    {
        "checkbox" or "radiobutton" => "gubb-choice",
        "linklabel" => "gubb-link",
        "toolbar" => ToolBar.ThemeClassName,
        "filebrowser" => "gubb-file-browser",
        "scrollbar" => "gubb-scrollbar",
        _ => null
    };

    private static double? ReadScrollPanelHeight(CompiledNodeDefinition definition)
    {
        CompiledPropertyValue? property = definition.Properties.FirstOrDefault(item => item.Key == "viewport-height");
        return property is null ? null : (double)property.Value.Value!;
    }

    private static bool ReadScrollPanelHorizontalScrollBar(CompiledNodeDefinition definition) =>
        definition.Properties.Any(property => property.Key == "horizontal-scroll-bar" && property.Value.Value is true);

    private static void VerifyLoadedComboBox(ComboBox combo, CompiledNodeDefinition definition, UiElement expectedParent)
    {
        string modelJson = (string)definition.Properties.Single(property => property.Key == "model").Value.Value!;
        if (!combo.HasOriginalParts || !combo.HasDefaultCompiledState || combo.OwnerThreadId.HasValue ||
            !ReferenceEquals(combo.Parent, expectedParent) || combo.Tag != definition.Tag || combo.Id != definition.Id ||
            !HasCompiledClasses(combo, definition))
            throw new InvalidDataException("The loaded ComboBox or its private editor and arrow changed from the compiled descriptor and default state.");
        combo.VerifyCompiledSourceModel(modelJson);
    }

    private static bool HasFreshToolBarDefaults(ToolBar toolbar)
    {
        return !toolbar.IsDisposed && toolbar.OwnerThreadId is null && toolbar.Parent is null &&
            toolbar.Tag == "div" && toolbar.Id is null && toolbar.Classes.Contains(ToolBar.ThemeClassName) &&
            toolbar.InternalChildren.Count == 0 && toolbar.InlineStyle.Declarations.Count == 0 &&
            toolbar.HasDefaultInteractionStateForCompiledLoading() &&
            toolbar.AttachmentVersion == 0;
    }

    private static bool ToolBarMatchesCompiled(ToolBar toolbar, CompiledNodeDefinition definition,
        IReadOnlyList<Button> expectedButtons, IReadOnlyList<object> expectedInline, UiElement? expectedParent)
    {
        UiNode[] actualChildren = toolbar.InternalChildren
            .Where(child => !ReferenceEquals(child, toolbar.OverflowButton))
            .ToArray();
        bool expectedOverflowEnabled = definition.Properties.FirstOrDefault(property => property.Key == "overflow-enabled") is { } overflow &&
            (bool)overflow.Value.Value!;
        return !toolbar.IsDisposed && toolbar.OwnerThreadId is null && ReferenceEquals(toolbar.Parent, expectedParent) &&
            toolbar.Tag == definition.Tag && toolbar.Id == definition.Id &&
            toolbar.IsOverflowEnabled == expectedOverflowEnabled &&
            HasCompiledClasses(toolbar, definition) &&
            toolbar.HasDefaultInteractionStateForCompiledLoading() &&
            toolbar.InlineStyle.Declarations.Count == expectedInline.Count &&
            toolbar.InlineStyle.Declarations.Zip(expectedInline).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
            expectedInline.OfType<AuthoredCssDeclaration>()
                .Where(declaration => declaration.Kind == AuthoredCssDeclarationKind.DeferredShorthand)
                .All(declaration => declaration.ShorthandTargets is { } targets &&
                    targets.All(target => toolbar.InlineStyle.IsAuthoredTargetActive(declaration, target.Property))) &&
            actualChildren.Length == expectedButtons.Count &&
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
            label.Target = found;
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
            rules[i] = rule.ContainerWidth is { } containerWidth
                ? StyleRule.ForContainerWidth(selectorText, rule.Selector, declarations, containerWidth)
                : rule.ViewportRanges is { } ranges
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
