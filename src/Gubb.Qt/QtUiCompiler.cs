using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Html;
using Gubb.Styling;

namespace Gubb.Qt;

/// <summary>Compiles a bounded Qt Widgets Designer grid and one level of included grids to a Gubb form.</summary>
public static partial class QtUiCompiler
{
    private const int MaximumIncludedFiles = 32;
    private const int MaximumWidgetNesting = 16;
    /// <summary>Reads a Qt 4.0 UI document without taking ownership of the stream.</summary>
    /// <param name="input">XML containing one QWidget with a QGridLayout.</param>
    /// <param name="file">The source path to retain in the optional source map.</param>
    /// <param name="includeSourceMap">Whether to retain locations for the loader.</param>
    /// <exception cref="XmlException">Malformed XML or unsupported Designer content.</exception>
    public static CompiledUiDescription Compile(Stream input, string file, bool includeSourceMap = true)
        => CompileForBuild(input, file, projectRoot: null, includeSourceMap: includeSourceMap).Description;

    /// <summary>Compiles a Qt Designer form and reports its project inputs and binding declarations.</summary>
    public static (CompiledUiDescription Description, FormBuildResult BuildResult) CompileForBuild(
        Stream input, string file, string? projectRoot, bool includeSourceMap = true,
        GubbComponentDeclarations? componentDeclarations = null)
    {
        if (projectRoot is not null) ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        string? fullProjectRoot = projectRoot is null ? null : Path.GetFullPath(projectRoot);
        return CompileCore(input, file, includeSourceMap, fullProjectRoot, NewIncludeCache(),
            new ImageReadContext(fullProjectRoot, file), componentDeclarations);
    }

    private static (CompiledUiDescription Description, FormBuildResult BuildResult) CompileCore(
        Stream input, string file, bool includeSourceMap, string? projectRoot,
        Dictionary<string, (CompiledUiDescription Description, FormBuildResult BuildResult)> includeCache,
        ImageReadContext imageReader, GubbComponentDeclarations? componentDeclarations, int includeDepth = 0)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        if (projectRoot is not null) ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 256_000
        });
        XElement ui = XElement.Load(reader, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        if (ui.Name != "ui" || (string?)ui.Attribute("version") != "4.0")
            throw Error(ui, "Expected a Qt Designer <ui version=\"4.0\"> document.");
        Check(ui, ["version"], ["class", "widget", "tabstops", "resources", "connections", "customwidgets"]);
        Text(One(ui, "class"));
        ValidateCustomWidgets(ui, componentDeclarations);
        foreach (string name in new[] { "resources", "connections" })
            if (Optional(ui, name) is { } empty) Check(empty, [], []);

        XElement root = One(ui, "widget");
        Check(root, ["class", "name"], ["property", "layout"]);
        RequireClass(root, "QWidget");
        var names = new HashSet<string>(StringComparer.Ordinal);
        string rootName = ObjectName(root, names);
        var properties = Properties(root, "geometry", "gubbClass", "gubbModelType");
        properties.TryGetValue("gubbModelType", out XElement? modelType);
        if (properties.TryGetValue("geometry", out var rect))
            CheckPreviewGeometry(rect);

        XElement layout = One(root, "layout");
        Check(layout, ["class", "name"], ["item", "property"]);
        RequireClass(layout, "QGridLayout");
        ObjectName(layout, names);
        var items = layout.Elements("item")
            .Select(item => ReadItem(item, names, file, projectRoot, includeCache, imageReader, componentDeclarations, includeDepth)).ToArray();
        if (items.Length is 0 or > 128)
            throw Error(layout, "A grid must have between 1 and 128 items.");
        var visual = items.OrderBy(item => item.Row).ThenBy(item => item.Column).ToArray();
        int columns = visual.Max(item => item.Column + item.Span);
        var css = GridCss(layout, rootName, columns, items.Any(item => item.Included is not null));
        int nextCell = 0;
        for (int i = 0; i < visual.Length; i++)
        {
            Item item = visual[i];
            if (item.Row * columns + item.Column != nextCell)
                throw Error(item.Source, "The grid must fill each row without gaps or overlapping items.");
            nextCell += item.Span;
            string selector = items.Any(candidate => candidate.Included is not null)
                ? $":where(div#{rootName}) > :where(#{item.Node.Id})"
                : $":where(#{item.Node.Id})";
            css.AppendLine(CultureInfo.InvariantCulture,
                $"{selector} {{ order: {i}; grid-column: {item.Column + 1} / span {item.Span}; width: auto; height: auto; }}");
        }
        if (nextCell % columns != 0)
            throw Error(visual[^1].Source, "The final row of the grid is incomplete.");

        // Gubb traverses children in logical order. CSS order above only changes grid placement.
        if (Optional(ui, "tabstops") is { } stops)
        {
            if (items.Any(item => item.Node.Kind == "element" && item.Children is { Count: > 0 }))
                throw Error(stops, "Omit tabstops for QWidget groups. Gubb follows the document order.");
            ApplyTabOrder(stops, items);
        }
        var content = Enumerable.Range(1, items.Length).Select(CompiledContent.Child).ToArray();
        var container = new CompiledNodeDefinition("element", rootName, "div", Classes(properties), content: content);
        List<CompiledSourceLocation>? locations = includeSourceMap ? [] : null;
        locations?.Add(Location(root, CompiledSourceRecordKind.Node, 0, file));
        var allItems = new List<Item>(items);
        var nodes = new List<CompiledNodeDefinition> { container };
        nodes.AddRange(items.Select(item => item.Node));
        for (int itemIndex = 0; itemIndex < allItems.Count; itemIndex++)
        {
            Item item = allItems[itemIndex];
            int nodeIndex = itemIndex + 1;
            locations?.Add(Location(item.Widget, CompiledSourceRecordKind.Node, nodeIndex, file));
            if (item.Click is { } click)
                locations?.Add(Location(click, CompiledSourceRecordKind.EventBinding, nodeIndex, file));

            if (item.Children is not { Count: > 0 } children) continue;

            int firstChildIndex = allItems.Count + 1;
            allItems.AddRange(children);
            nodes.AddRange(children.Select(child => child.Node));
            nodes[nodeIndex] = new CompiledNodeDefinition(item.Node.Kind, item.Node.Id, item.Node.Tag,
                item.Node.Classes, item.Node.Properties, item.Node.InlineStyle,
                Enumerable.Range(firstChildIndex, children.Count).Select(CompiledContent.Child).ToArray(),
                item.Node.Events, item.Node.IsInstanceBoundary);
        }
        ResolveBuddies(allItems);
        ValidateRadioSelections(allItems);
        var rules = new List<CompiledStyleRule>();
        for (int itemIndex = 0; itemIndex < allItems.Count; itemIndex++)
        {
            Item item = allItems[itemIndex];
            if (item.Included is not { } included) continue;
            int itemNodeIndex = itemIndex + 1;
            var childRoot = included.Nodes[included.RootNodeIndex];
            int ruleOffset = rules.Count;
            var indexMap = new int[included.Nodes.Count];
            indexMap[included.RootNodeIndex] = itemNodeIndex;
            for (int childIndex = 0; childIndex < included.Nodes.Count; childIndex++)
            {
                if (childIndex == included.RootNodeIndex) continue;
                indexMap[childIndex] = nodes.Count;
                nodes.Add(null!);
            }
            for (int childIndex = 0; childIndex < included.Nodes.Count; childIndex++)
            {
                CompiledNodeDefinition child = included.Nodes[childIndex];
                var nodeContent = child.Content.Select(value => value is CompiledContent.Node reference
                    ? CompiledContent.Child(indexMap[reference.Index]) : value).ToArray();
                if (childIndex == included.RootNodeIndex)
                {
                    nodes[itemNodeIndex] = new CompiledNodeDefinition(child.Kind, item.Node.Id, child.Tag,
                        child.Classes.Concat(item.Node.Classes).Distinct(StringComparer.Ordinal).ToArray(), child.Properties,
                        child.InlineStyle, nodeContent, child.Events, isInstanceBoundary: true);
                }
                else
                {
                    nodes[indexMap[childIndex]] = new CompiledNodeDefinition(child.Kind, child.Id, child.Tag, child.Classes,
                        child.Properties, child.InlineStyle, nodeContent, child.Events, child.IsInstanceBoundary);
                }
            }
            foreach (CompiledStyleRule rule in included.Rules)
                rules.Add(ScopeRule(rule, rootName, item.Node.Id!, childRoot.Id!));
            if (locations is not null && included.SourceMap is { } childMap)
                locations.AddRange(childMap.Locations
                    .Where(location => location.Kind != CompiledSourceRecordKind.Node || location.OwnerIndex != included.RootNodeIndex)
                    .Select(location => location with
                    {
                        OwnerIndex = location.Kind is CompiledSourceRecordKind.Rule or CompiledSourceRecordKind.RuleDeclaration
                            ? ruleOffset + location.OwnerIndex
                            : indexMap[location.OwnerIndex]
                    }));
        }
        var form = new CompiledUiDescription(nodes, rules,
            sourceMap: locations is null ? null : new CompiledSourceMap(locations));
        form = GubbCssCompiler.Append(form, css.ToString(), file + ".grid.css");
        string sourceFile = projectRoot is null
            ? Path.GetFileName(file)
            : Path.GetRelativePath(projectRoot, Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(projectRoot, file)))
                .Replace(Path.DirectorySeparatorChar, '/');
        FormBindings? bindings = CreateBindings(modelType, allItems, sourceFile);
        var inputs = allItems.Where(item => item.IncludedFile is not null).Select(item => item.IncludedFile!)
            .Concat(allItems.Where(item => item.Included is not null).SelectMany(item => item.IncludedInputs))
            .Concat(allItems.Where(item => item.ImageInput is not null).Select(item => item.ImageInput!))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        var result = new FormBuildResult(inputs, bindings);
        bool hasUnresolvedAssetBindings = allItems.Any(item =>
            HasDirectBoundComponentResource(item.Node, item.Bindings) ||
            item.Included is { } included && item.IncludedBindings is { } includedBindings &&
            HasIncludedBoundComponentResource(included, includedBindings.Declarations));
        try
        {
            if (!hasUnresolvedAssetBindings)
            {
                if (componentDeclarations is null) result.Validate(form);
                else result.Validate(form, componentDeclarations);
            }
        }
        catch (HtmlCompilationException error)
        {
            string location = $"({error.Line},{error.Column}): ";
            int messageStart = error.Message.IndexOf(location, StringComparison.Ordinal);
            string message = messageStart < 0 ? error.Message : error.Message[(messageStart + location.Length)..];
            throw new XmlException(message, error, error.Line, error.Column);
        }
        return (form, result);

        static bool HasDirectBoundComponentResource(CompiledNodeDefinition node,
            IReadOnlyList<(string Slot, string Property, string Mode, XElement Source)> bindings) =>
            bindings.Count != 0 && node.Properties.Any(property => property.Key == "component-resource");

        static bool HasIncludedBoundComponentResource(CompiledUiDescription description, IReadOnlyList<FormBinding> bindings) =>
            description.Nodes.Any(node => node.Properties.Any(property => property.Key == "component-resource") &&
                bindings.Any(binding => binding.TargetId == node.Id));
    }

    private sealed record GridSetup(string Member, XElement Source, string? RowKey, XElement?[] Overrides);

    private sealed record Item(XElement Source, XElement Widget, int Row, int Column, int Span,
        CompiledNodeDefinition Node, XElement? Click, string? Buddy, XElement? BuddySource,
        IReadOnlyList<(string Slot, string Property, string Mode, XElement Source)> Bindings,
        CompiledUiDescription? Included = null, FormBindings? IncludedBindings = null,
        XElement? ModelMember = null, string? IncludedFile = null,
        IReadOnlyList<string>? InputFiles = null, string? ImageInput = null,
        IReadOnlyList<Item>? Children = null, GridSetup? Grid = null,
        FormOptionProjection? Options = null)
    {
        public IReadOnlyList<string> IncludedInputs => InputFiles ?? [];
    }

    private static Dictionary<string, (CompiledUiDescription Description, FormBuildResult BuildResult)> NewIncludeCache()
        => new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private sealed class ImageReadContext(string? projectRoot, string primaryFile)
    {
        private FormImageReader? _reader;

        public (string Input, CompiledPropertyValue Property) ReadPng(string containingFile, string reference)
        {
            if (projectRoot is null)
                throw new InvalidDataException("QLabel pixmap requires a project root.");

            _reader ??= new FormImageReader(projectRoot, primaryFile);
            return _reader.ReadPng(containingFile, reference);
        }
    }

    private static Item ReadInclude(XElement item, XElement widget, string name, int row, int column, int span,
        string file, string? projectRoot,
        Dictionary<string, (CompiledUiDescription Description, FormBuildResult BuildResult)> includeCache,
        ImageReadContext imageReader, GubbComponentDeclarations? componentDeclarations, int includeDepth)
    {
        var properties = WidgetProperties(widget, ["sizePolicy", "gubbClass", "gubbSource"],
            out List<WidgetBinding> widgetBindings);
        XElement source = properties.GetValueOrDefault("gubbSource")!;
        if (string.IsNullOrWhiteSpace(source.Value))
            throw Error(source, "gubbSource requires a non-blank relative .ui or .gubb path.");
        if (projectRoot is null)
            throw Error(source, "gubbSource requires a project root.");

        string extension = Path.GetExtension(source.Value);
        if (extension.Equals(".gubb", StringComparison.OrdinalIgnoreCase))
            return ReadCompiledAsset(item, widget, name, row, column, span, source, properties, widgetBindings, componentDeclarations);
        if (!extension.Equals(".ui", StringComparison.OrdinalIgnoreCase))
            throw Error(source, "gubbSource must name a relative .ui or .gubb file.");
        if (includeDepth != 0)
            throw Error(widget, "A .ui file cannot include another .ui file.");
        XElement? modelMember = null;
        foreach (var binding in widgetBindings)
        {
            if (binding.PropertyName != "gubbBindModel")
                throw Error(binding.Source, "A .ui include accepts only gubbBindModel.");
            if (modelMember is not null)
                throw Error(binding.Source, "Duplicate property 'gubbBindModel'.");
            modelMember = binding.Source;
        }

        ValidateExpandingSizePolicy(widget, properties, name);

        string childPath;
        try
        {
            childPath = FormCompilerInputs.ResolveInputPath(projectRoot, file, source.Value);
        }
        catch (FileNotFoundException error)
        {
            var location = (IXmlLineInfo)source;
            throw new HtmlCompilationException(file, Math.Max(location.LineNumber, 1),
                Math.Max(location.LinePosition, 1), $"Included file '{error.FileName ?? source.Value}' could not be read. {error.Message}");
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException)
        {
            throw Error(source, error.Message);
        }
        string childRelative = Path.GetRelativePath(projectRoot, childPath).Replace(Path.DirectorySeparatorChar, '/');
        if (!includeCache.TryGetValue(childPath, out var child))
        {
            if (includeCache.Count >= MaximumIncludedFiles)
                throw Error(source, $"A form may include at most {MaximumIncludedFiles} distinct .ui files.");
            try
            {
                using var stream = File.OpenRead(childPath);
                child = CompileCore(stream, childPath, includeSourceMap: true, projectRoot, includeCache, imageReader,
                    componentDeclarations, includeDepth + 1);
                includeCache.Add(childPath, child);
            }
            catch (XmlException error)
            {
                throw new HtmlCompilationException(childPath, Math.Max(error.LineNumber, 1), Math.Max(error.LinePosition, 1),
                    error.Message.Split(Environment.NewLine, 2)[0]);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                var location = (IXmlLineInfo)source;
                throw new HtmlCompilationException(file, Math.Max(location.LineNumber, 1),
                    Math.Max(location.LinePosition, 1), $"Included file '{childPath}' could not be read. {error.Message}");
            }
        }

        if (modelMember is not null && child.BuildResult.Bindings is null)
            throw Error(modelMember, "gubbBindModel requires gubbModelType and at least one binding declaration in the included form.");

        var node = new CompiledNodeDefinition("element", name, "div", Classes(properties), isInstanceBoundary: true);
        return new Item(item, widget, row, column, span, node, null, null, null, [], child.Description,
            child.BuildResult.Bindings, modelMember, childRelative, InputFiles: child.BuildResult.Inputs);
    }

    private static Item ReadCompiledAsset(XElement item, XElement widget, string name, int row, int column, int span,
        XElement source, Dictionary<string, XElement> properties, IReadOnlyList<WidgetBinding> widgetBindings,
        GubbComponentDeclarations? componentDeclarations)
    {
        if (componentDeclarations is null)
            throw Error(source, "A .gubb gubbSource requires Gubb.Build project asset resolution. Register the Qt compiler with AcceptsComponentDeclarations=\"true\" and build through the Gubb starter target.");
        if (Path.IsPathRooted(source.Value))
            throw Error(source, "A compiled .gubb reference must be relative to the .ui file.");

        ValidateExpandingSizePolicy(widget, properties, name);

        var bindings = ResolveBindings("component-resource", widgetBindings);
        var host = new CompiledNodeDefinition("element", name, "div", Classes(properties), properties:
            [new("component-resource", CompiledValue.From(source.Value))]);
        return new Item(item, widget, row, column, span, host, null, null, null, bindings);
    }

    private static Item ReadItem(XElement item, HashSet<string> names, string file, string? projectRoot,
        Dictionary<string, (CompiledUiDescription Description, FormBuildResult BuildResult)> includeCache,
        ImageReadContext imageReader, GubbComponentDeclarations? componentDeclarations, int includeDepth)
    {
        Check(item, ["row", "column", "rowspan", "colspan"], ["widget"]);
        if (item.Attribute("rowspan") is { } rowSpan && Number(rowSpan, 1) != 1)
            throw Error(rowSpan, "QGridLayout row spans are unsupported.");
        int row = Number(Required(item, "row"), 0, 127);
        int column = Number(Required(item, "column"), 0, 127);
        int span = item.Attribute("colspan") is { } value ? Number(value, 1, 128 - column) : 1;

        XElement widget = One(item, "widget");
        return ReadWidget(item, widget, names, file, projectRoot, includeCache, imageReader,
            componentDeclarations, includeDepth, row, column, span, widgetNesting: 0);
    }

    private static Item ReadWidget(XElement item, XElement widget, HashSet<string> names, string file, string? projectRoot,
        Dictionary<string, (CompiledUiDescription Description, FormBuildResult BuildResult)> includeCache,
        ImageReadContext imageReader, GubbComponentDeclarations? componentDeclarations, int includeDepth,
        int row, int column, int span, int widgetNesting)
    {
        if (widgetNesting > MaximumWidgetNesting)
            throw Error(widget, $"Widget nesting cannot exceed {MaximumWidgetNesting} levels.");

        string widgetClass = Required(widget, "class").Value;
        string name = ObjectName(widget, names);
        if (widgetClass == "QWidget" && widget.Elements("property").Any(property => (string?)property.Attribute("name") == "gubbSource"))
        {
            // The included grid's scoped rules address a placement directly below the root.
            if (widgetNesting != 0)
                throw Error(widget, "Put gubbSource on a direct item in the root grid.");
            Check(widget, ["class", "name"], ["property"]);
            return ReadInclude(item, widget, name, row, column, span, file, projectRoot, includeCache, imageReader,
                componentDeclarations, includeDepth);
        }

        Item ReadChild(XElement child) => ReadWidget(child, child, names, file, projectRoot, includeCache,
            imageReader, componentDeclarations, includeDepth, 0, 0, 1, widgetNesting + 1);

        Item ReadPositionedChild(XElement child)
        {
            RemovePreviewGeometry(child);
            return ReadChild(child);
        }

        if (ResolveAppComponentBeforeStock(widget, widgetClass, componentDeclarations) is { } component)
        {
            Check(widget, ["class", "name"], ["property", "widget"]);
            var settings = WidgetProperties(widget, ["gubbClass", "sizePolicy"], out var authored, allowParameters: true);
            ValidateExpandingSizePolicy(widget, settings, name);
            var fields = new List<CompiledPropertyValue> { new("component-key", CompiledValue.From(component.Key)) };
            var parameters = ReadComponentParameters(settings);
            if (parameters.Count != 0)
            {
                try { fields.Add(FormControlModels.ComponentParameters(parameters)); }
                catch (ArgumentException error) { throw Error(widget, error.Message); }
            }

            var host = new CompiledNodeDefinition("component", name, "div", Classes(settings), properties: fields);
            return new Item(item, widget, row, column, span, host, null, null, null,
                ResolveBindings("component", authored, component), Children: ReadDirectChildren(widget, ReadPositionedChild));
        }

        if (widgetClass == "QWidget")
        {
            Check(widget, ["class", "name"], ["property", "widget"]);
            var settings = Properties(widget, "gubbClass", "sizePolicy");
            ValidateExpandingSizePolicy(widget, settings, name);
            var group = new CompiledNodeDefinition("element", name, "div", Classes(settings));
            Item[] members = widget.Elements("widget").Select(ReadPositionedChild).ToArray();
            return new Item(item, widget, row, column, span, group, null, null, null, [], Children: members);
        }

        if (ContainerWidgetKind(widgetClass) is { } containerKind)
            return ReadContainerWidget(item, widget, name, row, column, span, containerKind, names, ReadChild);

        string? modelKind = ModelWidgetKind(widgetClass);
        string[] children = (modelKind, widgetClass) switch
        {
            ("qtablewidget", _) => ["property", "column"],
            ("qcombobox", _) or (_, "QListWidget") => ["property", "item"],
            _ => ["property"]
        };
        Check(widget, ["class", "name"], children);
        if (modelKind is not null)
            return ReadModelWidget(item, widget, name, row, column, span, modelKind);

        string kind = StockKind(widgetClass) ?? throw Error(widget, $"Unsupported grid widget '{widgetClass}'. Expected a supported Qt widget or a component declared for the qt compiler.");
        string[] allowedProperties = kind switch
        {
            "label" => ["text", "buddy", "pixmap", "scaledContents", "gubbClass", "sizePolicy"],
            "listbox" => ["currentRow", "selectionMode", "sortingEnabled", "gubbClass", "sizePolicy"],
            "button" => ["text", "checkable", "checked", "gubbClass", "gubbClick", "sizePolicy"],
            "textbox" => ["text", "gubbClass", "sizePolicy"],
            "checkbox" => ["text", "checked", "tristate", "gubbClass", "sizePolicy"],
            "radiobutton" => ["text", "checked", "gubbGroup", "gubbClass", "sizePolicy"],
            "togglebutton" => ["text", "checked", "gubbClass", "sizePolicy"],
            "linklabel" or "splitbutton" => ["text", "gubbClick", "gubbClass", "sizePolicy"],
            "textarea" => ["plainText", "readOnly", "placeholderText", "lineWrapMode", "gubbClass", "sizePolicy"],
            "numericupdown" => ["value", "minimum", "maximum", "singleStep", "gubbClass", "sizePolicy"],
            "slider" => ["value", "minimum", "maximum", "orientation", "singleStep", "pageStep", "gubbClass", "sizePolicy"],
            "rangeslider" => ["lowerValue", "upperValue", "minimum", "maximum", "orientation", "singleStep", "pageStep", "gubbClass", "sizePolicy"],
            "progress" => ["value", "minimum", "maximum", "gubbClass", "sizePolicy"],
            "datepicker" => ["date", "gubbClass", "sizePolicy"],
            "timepicker" => ["time", "gubbClass", "sizePolicy"],
            "calendar" => ["selectedDate", "gubbClass", "sizePolicy"],
            "colourfield" => ["text", "gubbClass", "sizePolicy"],
            "colourpicker" => ["selectedColour", "gubbClass", "sizePolicy"],
            "rating" => ["gubbMaximum", "gubbValue", "gubbClass", "sizePolicy"],
            _ => throw new InvalidOperationException($"No property list for '{kind}'.")
        };
        var properties = WidgetProperties(widget, allowedProperties, out var widgetBindings);
        var bindingDeclarations = ResolveBindings(kind, widgetBindings);
        if (kind == "button" && properties.TryGetValue("checkable", out XElement? checkable) && Boolean(checkable))
        {
            if (properties.ContainsKey("gubbClick") || bindingDeclarations.Any(binding => binding.Slot is "command" or "command-parameter" or "caption"))
                throw Error(checkable, "A checkable QPushButton cannot declare button click or caption bindings.");
            kind = "togglebutton";
        }
        else if (kind == "button" && properties.TryGetValue("checked", out XElement? checkedButton) && Boolean(checkedButton))
        {
            throw Error(checkedButton, "A QPushButton can be checked only when checkable is true.");
        }
        ValidateExpandingSizePolicy(widget, properties, name);

        if (kind == "listbox")
        {
            if (properties.TryGetValue("sortingEnabled", out XElement? sortingEnabled) && Boolean(sortingEnabled))
                throw Error(sortingEnabled, "QListWidget sorting is unsupported.");
            if (properties.TryGetValue("selectionMode", out XElement? selectionMode) &&
                Text(selectionMode) is not ("SingleSelection" or "QAbstractItemView::SingleSelection" or
                    "QAbstractItemView::SelectionMode::SingleSelection"))
                throw Error(selectionMode, "QListWidget selectionMode must be SingleSelection.");

            var labels = new List<string>();
            foreach (XElement listItem in widget.Elements("item"))
            {
                Check(listItem, [], ["property"]);
                Dictionary<string, XElement> itemProperties = Properties(listItem, "text");
                if (!itemProperties.TryGetValue("text", out XElement? itemText))
                    throw Error(listItem, "Each QListWidget item requires a text string property.");
                labels.Add(itemText.Value);
            }

            int? selectedIndex = null;
            if (properties.TryGetValue("currentRow", out XElement? currentRow))
            {
                int rowIndex = Number(currentRow, -1, labels.Count - 1);
                if (rowIndex >= 0) selectedIndex = rowIndex;
            }

            CompiledPropertyValue model;
            try
            {
                model = FormControlModels.ListBox(labels, selectedIndex);
            }
            catch (InvalidDataException error)
            {
                throw Error(widget, error.Message);
            }

            var listNode = new CompiledNodeDefinition("listbox", name, "ul", Classes(properties), properties: [model]);
            return new Item(item, widget, row, column, span, listNode, null, null, null, bindingDeclarations);
        }

        XElement? text = properties.GetValueOrDefault("text") ?? properties.GetValueOrDefault("plainText");
        XElement? pixmap = properties.GetValueOrDefault("pixmap");
        bool isPixmap = kind == "label" && pixmap is not null;
        if (isPixmap)
        {
            if (text is not null && text.Value.Length != 0)
                throw Error(text, "Pixmap QLabel text must be absent or empty.");
            if (properties.TryGetValue("buddy", out XElement? buddyForImage))
                throw Error(buddyForImage, "Pixmap QLabel buddy is unsupported.");
            if (bindingDeclarations.FirstOrDefault(binding => binding.Slot == "text").Source is { } textSource)
                throw Error(textSource, "Pixmap QLabel text binding is unsupported.");
            if (!properties.TryGetValue("scaledContents", out XElement? scaledContents) || !Boolean(scaledContents))
                throw Error(properties.GetValueOrDefault("scaledContents") ?? widget, "Pixmap QLabel requires scaledContents=true.");
        }
        else if (kind == "label" && properties.TryGetValue("scaledContents", out XElement? scaledWithoutImage))
            throw Error(scaledWithoutImage, "scaledContents is supported only for a pixmap QLabel.");
        if (kind is "label" or "button" or "togglebutton" or "splitbutton" or "linklabel" && text is null && !isPixmap)
            throw Error(widget, $"Widget '{name}' needs an explicit text property.");
        if (kind != "textarea" && text is not null && (text.Value.Length > 4096 || text.Value.Any(char.IsControl)))
            throw Error(text, "Expected plain single-line text up to 4096 characters.");
        if (kind == "textbox" && text is not null && !IsValidTextBoxText(text.Value))
            throw Error(text, "QLineEdit text must contain well-formed UTF-16 without control characters or Unicode line separators.");
        // AutoText can interpret a tag or an HTML escape. Gubb draws a literal label.
        if (kind == "label" && !isPixmap && (text!.Value.Contains('<') || text.Value.Contains("&lt;", StringComparison.OrdinalIgnoreCase)))
            throw Error(text, "QLabel text that could select rich text is unsupported.");
        if (kind == "label" && !isPixmap && text!.Value.Contains('&'))
            throw Error(text, "QLabel mnemonic captions are unsupported.");
        if (kind is "button" or "togglebutton" && text!.Value.Contains('&'))
            throw Error(text, "QPushButton mnemonics and escaped ampersands are unsupported.");
        if (kind == "linklabel" && !IsValidTextBoxText(text!.Value))
            throw Error(text, "GubbLinkLabel text must be a single line without control characters or Unicode line separators.");
        if (kind == "checkbox" && text is { Value.Length: > 0 })
            throw Error(text, "QCheckBox captions are unsupported; use an adjacent QLabel buddy with an empty checkbox caption.");
        if (kind == "radiobutton" && text is { Value.Length: > 0 })
            throw Error(text, "QRadioButton captions are unsupported; use an adjacent QLabel buddy with an empty radio caption.");
        if (kind == "checkbox" && properties.TryGetValue("tristate", out var tristate) && Boolean(tristate))
            throw Error(tristate, "QCheckBox tristate is unsupported.");
        properties.TryGetValue("gubbClick", out var click);
        if (click is not null && (kind is not ("button" or "linklabel" or "splitbutton") || string.IsNullOrWhiteSpace(click.Value)))
            throw Error(click, "gubbClick requires a non-blank handler key on a clickable stock widget.");
        if (kind == "linklabel" && click is null)
            throw Error(widget, "GubbLinkLabel requires a gubbClick handler.");
        if (click is not null && bindingDeclarations.Any(binding => binding.Slot == "command"))
            throw Error(click, "A button cannot declare both a Click handler and a bound command.");
        var nodeProperties = new List<CompiledPropertyValue>();
        if (kind == "textbox" && text is not null) nodeProperties.Add(new("text", CompiledValue.From(text.Value)));
        if (kind == "checkbox" && properties.TryGetValue("checked", out var checkedValue))
            nodeProperties.Add(new("is-checked", CompiledValue.From(Boolean(checkedValue))));
        if (kind == "rating")
        {
            if (properties.TryGetValue("gubbMaximum", out XElement? maximum))
                nodeProperties.Add(new("maximum", CompiledValue.From((double)Number(maximum, 1))));
            if (properties.TryGetValue("gubbValue", out XElement? ratingValue))
                nodeProperties.Add(new("value", CompiledValue.From((double)Number(ratingValue, int.MinValue))));
        }
        if (kind == "radiobutton")
        {
            XElement group = properties.GetValueOrDefault("gubbGroup")
                ?? throw Error(widget, "QRadioButton requires a non-blank gubbGroup property.");
            if (string.IsNullOrWhiteSpace(group.Value)) throw Error(group, "gubbGroup requires a non-blank group name.");
            nodeProperties.Add(new("group-key", CompiledValue.From(group.Value)));
            if (properties.TryGetValue("checked", out XElement? checkedRadio))
                nodeProperties.Add(new("is-checked", CompiledValue.From(Boolean(checkedRadio))));
        }
        if (kind == "togglebutton" && properties.TryGetValue("checked", out XElement? checkedToggle))
            nodeProperties.Add(new("is-checked", CompiledValue.From(Boolean(checkedToggle))));
        if (kind == "textarea")
        {
            if (text is not null) nodeProperties.Add(new("text", CompiledValue.From(text.Value)));
            if (properties.TryGetValue("readOnly", out XElement? readOnly))
                nodeProperties.Add(new("is-read-only", CompiledValue.From(Boolean(readOnly))));
            if (properties.TryGetValue("placeholderText", out XElement? placeholder))
                nodeProperties.Add(new("placeholder", CompiledValue.From(placeholder.Value)));
            if (properties.TryGetValue("lineWrapMode", out XElement? wrapMode))
            {
                bool wordWrap = Text(wrapMode) switch
                {
                    "QPlainTextEdit::WidgetWidth" => true,
                    "QPlainTextEdit::NoWrap" => false,
                    _ => throw Error(wrapMode, "QPlainTextEdit lineWrapMode must be WidgetWidth or NoWrap.")
                };
                nodeProperties.Add(new("word-wrap", CompiledValue.From(wordWrap)));
            }
        }
        if (kind == "numericupdown")
            AddNumericUpDownProperties(nodeProperties, properties, widget);
        if (kind == "slider")
            AddSliderProperties(nodeProperties, properties, widget);
        if (kind == "rangeslider")
            AddRangeSliderProperties(nodeProperties, properties, widget);
        if (kind == "progress")
            AddProgressProperties(nodeProperties, properties, widget);
        if (kind == "datepicker")
        {
            XElement date = properties.GetValueOrDefault("date") ?? throw Error(widget, "QDateEdit requires a date property.");
            nodeProperties.Add(new("selected-date", CompiledValue.From(ReadDate(date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        }
        if (kind == "timepicker")
        {
            XElement time = properties.GetValueOrDefault("time") ?? throw Error(widget, "QTimeEdit requires a time property.");
            nodeProperties.Add(new("selected-time", CompiledValue.From(ReadTime(time).ToString("HH:mm:ss", CultureInfo.InvariantCulture))));
        }
        if (kind == "calendar")
        {
            XElement selectedDate = properties.GetValueOrDefault("selectedDate") ?? throw Error(widget, "QCalendarWidget requires a selectedDate property.");
            DateOnly date = ReadDate(selectedDate);
            DateOnly displayMonth = new(date.Year, date.Month, 1);
            nodeProperties.Add(new("model", CompiledValue.From(CalendarModel(displayMonth, date))));
        }
        if (kind == "colourfield" && text is not null)
            nodeProperties.Add(new("text", CompiledValue.From(text.Value)));
        if (kind == "linklabel" && text is not null)
            nodeProperties.Add(new("text", CompiledValue.From(text.Value)));
        if (kind == "colourpicker")
        {
            XElement colour = properties.GetValueOrDefault("selectedColour") ?? throw Error(widget, "GubbColourPicker requires a selectedColour property.");
            nodeProperties.Add(new("selected-colour", CompiledValue.From(ReadColour(colour))));
        }
        if (kind == "label" && !isPixmap && properties.TryGetValue("buddy", out var buddyValue))
            nodeProperties.Add(new("label-for", CompiledValue.From(buddyValue.Value)));
        string? imageInput = null;
        if (isPixmap)
        {
            try
            {
                (imageInput, CompiledPropertyValue property) = imageReader.ReadPng(file, pixmap!.Value);
                nodeProperties.Add(property);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw Error(pixmap!, error.Message);
            }
        }
        if (isPixmap) kind = "image";
        string tag = kind switch
        {
            "image" => "img",
            "textbox" or "checkbox" or "radiobutton" or "slider" => "input",
            "togglebutton" or "splitbutton" => "button",
            "linklabel" => "span",
            "progress" => "progress",
            "textarea" => "textarea",
            "rating" or "numericupdown" or "rangeslider" => "div",
            "datepicker" or "timepicker" or "calendar" or "colourfield" or "colourpicker" => "div",
            _ => kind
        };
        string[] classes = Classes(properties);
        if (kind == "rating") classes = classes.Append("gubb-rating").Distinct(StringComparer.Ordinal).ToArray();
        if (kind == "progress" && !classes.Contains("gubb-progress", StringComparer.Ordinal)) classes = classes.Append("gubb-progress").ToArray();
        if (kind == "slider" && !classes.Contains("gubb-slider", StringComparer.Ordinal)) classes = classes.Append("gubb-slider").ToArray();
        if (kind == "rangeslider")
            classes = classes.Append("gubb-slider").Append("gubb-range-slider").Distinct(StringComparer.Ordinal).ToArray();
        if (kind == "splitbutton" && !classes.Contains("gubb-split-button", StringComparer.Ordinal))
            classes = classes.Append("gubb-split-button").ToArray();
        var node = new CompiledNodeDefinition(kind, name, tag, classes, properties: nodeProperties,
            content: isPixmap || text is null || kind is "textbox" or "checkbox" or "radiobutton" or "textarea" or "colourfield" or "linklabel" ? [] : [CompiledContent.TextRun(text.Value)],
            events: click is null ? [] : [new CompiledEventBinding("Click", click.Value)]);
        string? buddy = properties.TryGetValue("buddy", out var buddyProperty) ? buddyProperty.Value : null;
        XElement? buddySource = properties.GetValueOrDefault("buddy");
        return new Item(item, widget, row, column, span, node, click, buddy, buddySource, bindingDeclarations,
            ImageInput: imageInput);
    }

    private static FormBindings? CreateBindings(XElement? modelType, IReadOnlyList<Item> items, string sourceFile)
    {
        bool hasDeclarations = items.Any(item => item.Bindings.Count != 0 || item.ModelMember is not null);
        if (modelType is null && !hasDeclarations) return null;
        if (modelType is null)
        {
            Item item = items.First(item => item.ModelMember is not null || item.Bindings.Count != 0);
            XObject source = item.ModelMember ?? item.Bindings[0].Source;
            throw Error(source, "Binding properties require gubbModelType on the root QWidget.");
        }
        if (string.IsNullOrWhiteSpace(modelType.Value))
            throw Error(modelType, "gubbModelType requires a qualified C# model type.");

        FormSourceLocation Source(XElement element)
        {
            var line = (IXmlLineInfo)element;
            return new FormSourceLocation(sourceFile.Replace(Path.DirectorySeparatorChar, '/'), line.LineNumber, line.LinePosition);
        }
        FormDataGridProjection? Projection(GridSetup? grid)
        {
            if (grid is null) return null;
            return new(grid.Member, grid.RowKey, grid.Overrides.Select(item => item?.Value).ToArray())
            {
                ColumnsSource = Source(grid.Source),
                ColumnSources = grid.Overrides.Select(item => item is null ? null : Source(item)).ToArray()
            };
        }

        var placements = new List<FormBindingPlacement>();
        foreach (Item item in items.Where(item => item.ModelMember is not null))
        {
            FormBindings child = item.IncludedBindings!;
            placements.Add(new FormBindingPlacement(item.Node.Id!, item.ModelMember!.Value, Source(item.ModelMember),
                child.ModelType, child.Source, child.Declarations));
        }
        return new FormBindings(modelType.Value, Source(modelType), items.SelectMany(item => item.Bindings.Select(binding =>
            new FormBinding(item.Node.Id!, binding.Slot, binding.Property, binding.Mode, Source(binding.Source))
            {
                Grid = binding.Slot == "items" ? Projection(item.Grid) : null,
                Options = binding.Slot == "items" ? item.Options : null
            })).ToArray())
        { Placements = placements };
    }

    private static CompiledStyleRule ScopeRule(CompiledStyleRule rule, string rootId, string placementId, string childRootId)
    {
        string source = rule.DiagnosticSelectorText
            ?? throw new InvalidDataException("A compiled Qt grid rule has no selector text to scope.");
        string scoped = string.Join(", ", SplitSelectorList(source).Select(branch =>
        {
            string childRootSelector = $"#{childRootId})";
            if (branch.Contains(childRootSelector, StringComparison.Ordinal))
            {
                string rewritten = branch.Replace(childRootSelector, $"#{placementId})", StringComparison.Ordinal);
                return $":where(#{rootId}) > {rewritten}";
            }

            return $":where(#{rootId}) > :where(#{placementId}) > {branch}";
        }));
        var selector = Selector.Parse(scoped);
        return rule.ViewportRanges is { } ranges
            ? CompiledStyleRule.ForViewport(selector, rule.Declarations, ranges, scoped)
            : new CompiledStyleRule(selector, rule.Declarations, scoped, rule.MinWidth);
    }

    private static IReadOnlyList<string> SplitSelectorList(string source)
    {
        var branches = new List<string>();
        int depth = 0;
        int start = 0;
        for (int index = 0; index < source.Length; index++)
        {
            if (source[index] == '(') depth++;
            if (source[index] == ')') depth--;
            if (source[index] == ',' && depth == 0)
            {
                branches.Add(source[start..index].Trim());
                start = index + 1;
            }
        }
        branches.Add(source[start..].Trim());
        return branches;
    }

    private static void RemovePreviewGeometry(XElement child)
    {
        // Designer saves local rectangles on widgets without a layout. CSS positions these children.
        XElement? geometry = null;
        foreach (XElement property in child.Elements("property"))
        {
            if ((string?)property.Attribute("name") != "geometry") continue;
            if (geometry is not null)
                throw Error(property, "Duplicate property 'geometry'.");
            Check(property, ["name", "stdset"], ["rect"]);
            CheckPreviewGeometry(One(property, "rect"));
            geometry = property;
        }
        geometry?.Remove();
    }

    private static void CheckPreviewGeometry(XElement rect)
    {
        Check(rect, [], ["x", "y", "width", "height"]);
        foreach (string part in new[] { "x", "y", "width", "height" })
            Number(One(rect, part), part is "x" or "y" ? int.MinValue : 1);
    }

    private static void ResolveBuddies(IReadOnlyList<Item> items)
    {
        var fields = items.Where(item => item.Node.Kind is "textbox" or "checkbox" or "radiobutton" or "select")
            .Select(item => item.Node.Id!).ToHashSet(StringComparer.Ordinal);
        foreach (Item item in items.Where(item => item.Buddy is not null))
            if (!fields.Contains(item.Buddy!))
                throw Error(item.BuddySource!, $"QLabel buddy '{item.Buddy}' must name a QLineEdit, QCheckBox, QRadioButton or non-editable QComboBox in this form.");
    }

    private static void ValidateRadioSelections(IReadOnlyList<Item> items)
    {
        var checkedGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (Item item in items.Where(item => item.Node.Kind == "radiobutton" &&
            item.Node.Properties.Any(property => property.Key == "is-checked" && property.Value.Value is true)))
        {
            string group = (string)item.Node.Properties.Single(property => property.Key == "group-key").Value.Value!;
            if (!checkedGroups.Add(group))
                throw Error(item.Widget, $"RadioButton group '{group}' already has an initially checked member.");
        }
    }

    private static void ApplyTabOrder(XElement stops, Item[] items)
    {
        Check(stops, [], ["tabstop"]);
        var focusStops = items.Where(item => IsTabStopKind(item.Node.Kind))
            .ToDictionary(item => item.Node.Id!);
        var ordered = new Queue<Item>();
        foreach (var stop in stops.Elements())
        {
            string name = Text(stop);
            if (!focusStops.Remove(name, out Item? button))
                throw Error(stop, $"Tab stop '{name}' must name a focusable widget exactly once.");
            ordered.Enqueue(button);
        }
        if (focusStops.Count != 0)
            throw Error(stops, "List every focusable widget in the Tab order or omit tabstops.");
        for (int i = 0; i < items.Length; i++)
            if (IsTabStopKind(items[i].Node.Kind)) items[i] = ordered.Dequeue();
    }

    private static bool IsTabStopKind(string kind) =>
        kind is "button" or "textbox" or "checkbox" or "radiobutton" or "togglebutton" or "splitbutton" or
            "linklabel" or "textarea" or "numericupdown" or "domainupdown" or "slider" or "rangeslider" or "listbox" or
            "rating" or "select" or "combobox" or "treeview" or "listview" or "datagrid" or "propertygrid" or
            "richtextview" or "datepicker" or "timepicker" or "calendar" or "colourfield" or "colourpicker" or
            "filebrowser";

    private static string? StockKind(string widgetClass) => widgetClass switch
    {
        "QLabel" => "label",
        "QPushButton" => "button",
        "QLineEdit" => "textbox",
        "QCheckBox" => "checkbox",
        "QListWidget" => "listbox",
        "QRadioButton" => "radiobutton",
        "QPlainTextEdit" => "textarea",
        "QSpinBox" => "numericupdown",
        "QSlider" => "slider",
        "QProgressBar" => "progress",
        "QDateEdit" => "datepicker",
        "QTimeEdit" => "timepicker",
        "QCalendarWidget" => "calendar",
        "GubbRating" => "rating",
        "GubbRangeSlider" => "rangeslider",
        "GubbSplitButton" => "splitbutton",
        "GubbLinkLabel" => "linklabel",
        "GubbColourField" => "colourfield",
        "GubbColourPicker" => "colourpicker",
        _ => null
    };

    private static Dictionary<string, string> ReadComponentParameters(Dictionary<string, XElement> properties)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, XElement value) in properties)
        {
            if (!name.StartsWith("gubbParam", StringComparison.Ordinal)) continue;
            string parameterName = ComponentBindingSpelling.ToBindingName(name["gubbParam".Length..]);
            if (parameterName.Length == 0)
                throw Error(value, "A gubbParam property requires a parameter name.");
            if (!parameters.TryAdd(parameterName, value.Value))
                throw Error(value, $"Duplicate component parameter '{parameterName}'.");
        }
        return parameters;
    }

    private static void ValidateCustomWidgets(XElement ui, GubbComponentDeclarations? componentDeclarations)
    {
        XElement? customWidgets = Optional(ui, "customwidgets");
        if (customWidgets is null) return;

        Check(customWidgets, [], ["customwidget"]);
        var declaredClasses = new HashSet<string>(StringComparer.Ordinal);
        foreach (XElement customWidget in customWidgets.Elements("customwidget"))
        {
            Check(customWidget, [], ["class", "extends", "header", "container"]);
            string widgetClass = Text(One(customWidget, "class"));
            if (string.IsNullOrWhiteSpace(widgetClass))
                throw Error(customWidget, "A custom widget requires a non-blank class.");
            if (!declaredClasses.Add(widgetClass))
                throw Error(customWidget, $"Duplicate custom widget class '{widgetClass}'.");

            if (Optional(customWidget, "container") is { } container)
                _ = Boolean(container);

            string baseClass = Text(One(customWidget, "extends"));
            if (string.IsNullOrWhiteSpace(baseClass))
                throw Error(customWidget, $"Custom widget '{widgetClass}' requires a non-blank base class.");
            bool hasRegisteredComponent = ResolveAppComponentBeforeStock(
                customWidget, widgetClass, componentDeclarations) is not null;
            bool hasStockMapping = StockKind(widgetClass) is not null || ModelWidgetKind(widgetClass) is not null ||
                ContainerWidgetKind(widgetClass) is not null;
            if (!hasRegisteredComponent && hasStockMapping && baseClass != "QWidget")
                throw Error(customWidget, $"Custom widget '{widgetClass}' must extend QWidget.");

        }
    }

    private static StringBuilder GridCss(XElement layout, string rootName, int columns, bool hasIncludes)
    {
        var props = Properties(layout, "leftMargin", "topMargin", "rightMargin", "bottomMargin",
            "spacing", "horizontalSpacing", "verticalSpacing");
        int Pixels(string key, int fallback = 0) => props.TryGetValue(key, out var value) ? Number(value, 0) : fallback;
        if (props.ContainsKey("spacing") && (props.ContainsKey("horizontalSpacing") || props.ContainsKey("verticalSpacing")))
            throw Error(layout, "Choose spacing or separate horizontalSpacing and verticalSpacing.");
        int gap = Pixels("spacing");
        string tracks = string.Join(' ', Enumerable.Repeat("minmax(0, 1fr)", columns));
        var css = new StringBuilder();
        css.AppendLine(CultureInfo.InvariantCulture,
            $":where({(hasIncludes ? "div" : string.Empty)}#{rootName}) {{ display: grid; grid-template-columns: {tracks}; align-content: stretch; width: auto; height: 100%; box-sizing: border-box;");
        css.AppendLine(CultureInfo.InvariantCulture,
            $"padding: {Pixels("topMargin")}px {Pixels("rightMargin")}px {Pixels("bottomMargin")}px {Pixels("leftMargin")}px;");
        css.AppendLine(CultureInfo.InvariantCulture,
            $"gap: {Pixels("verticalSpacing", gap)}px {Pixels("horizontalSpacing", gap)}px; }}");
        return css;
    }

    private static void AddNumericUpDownProperties(List<CompiledPropertyValue> nodeProperties,
        Dictionary<string, XElement> properties, XElement widget)
    {
        int minimum = ReadOptionalInteger(properties, "minimum", 0);
        int maximum = ReadOptionalInteger(properties, "maximum", 99);
        int value = ReadOptionalInteger(properties, "value", 0);
        int increment = ReadOptionalInteger(properties, "singleStep", 1);
        if (minimum > maximum)
            throw Error(properties.GetValueOrDefault("maximum") ?? properties.GetValueOrDefault("minimum") ?? widget,
                "QSpinBox minimum must not exceed maximum.");
        if (increment <= 0)
            throw Error(properties["singleStep"], "QSpinBox singleStep must be positive.");

        value = Math.Clamp(value, minimum, maximum);
        nodeProperties.Add(new("minimum", CompiledValue.FromDecimal(minimum)));
        nodeProperties.Add(new("maximum", CompiledValue.FromDecimal(maximum)));
        nodeProperties.Add(new("increment", CompiledValue.FromDecimal(increment)));
        nodeProperties.Add(new("value", CompiledValue.FromDecimal(value)));
    }

    private static void AddSliderProperties(List<CompiledPropertyValue> nodeProperties,
        Dictionary<string, XElement> properties, XElement widget)
    {
        int minimum = ReadOptionalInteger(properties, "minimum", 0);
        int maximum = ReadOptionalInteger(properties, "maximum", 99);
        int value = ReadOptionalInteger(properties, "value", 0);
        if (minimum > maximum)
            throw Error(properties.GetValueOrDefault("maximum") ?? properties.GetValueOrDefault("minimum") ?? widget,
                "QSlider minimum must not exceed maximum.");
        ValidateHorizontalSliderProperties(properties);

        nodeProperties.Add(new("minimum", CompiledValue.From((double)minimum)));
        nodeProperties.Add(new("maximum", CompiledValue.From((double)maximum)));
        nodeProperties.Add(new("value", CompiledValue.From((double)Math.Clamp(value, minimum, maximum))));
    }

    private static void AddRangeSliderProperties(List<CompiledPropertyValue> nodeProperties,
        Dictionary<string, XElement> properties, XElement widget)
    {
        int minimum = ReadOptionalInteger(properties, "minimum", 0);
        int maximum = ReadOptionalInteger(properties, "maximum", 100);
        int lower = ReadOptionalInteger(properties, "lowerValue", minimum);
        int upper = ReadOptionalInteger(properties, "upperValue", maximum);
        if (minimum > maximum || lower < minimum || lower > upper || upper > maximum)
            throw Error(properties.GetValueOrDefault("lowerValue") ?? properties.GetValueOrDefault("upperValue") ?? widget,
                "GubbRangeSlider values must be ordered inside its minimum and maximum.");
        ValidateHorizontalSliderProperties(properties);

        nodeProperties.Add(new("minimum", CompiledValue.From((double)minimum)));
        nodeProperties.Add(new("maximum", CompiledValue.From((double)maximum)));
        nodeProperties.Add(new("lower-value", CompiledValue.From((double)lower)));
        nodeProperties.Add(new("upper-value", CompiledValue.From((double)upper)));
    }

    private static void AddProgressProperties(List<CompiledPropertyValue> nodeProperties,
        Dictionary<string, XElement> properties, XElement widget)
    {
        int minimum = ReadOptionalInteger(properties, "minimum", 0);
        int maximum = ReadOptionalInteger(properties, "maximum", 100);
        int value = ReadOptionalInteger(properties, "value", minimum);
        if (minimum == 0 && maximum == 0)
        {
            nodeProperties.Add(new("indeterminate", CompiledValue.From(true)));
            return;
        }
        if (minimum >= maximum)
            throw Error(properties.GetValueOrDefault("maximum") ?? properties.GetValueOrDefault("minimum") ?? widget,
                "QProgressBar maximum must exceed minimum, except for the 0–0 indeterminate range.");

        long clampedValue = Math.Clamp((long)value, minimum, maximum);
        double progress = (double)(clampedValue - minimum) * 100d / (maximum - (long)minimum);
        nodeProperties.Add(new("value", CompiledValue.From((double)Math.Clamp((int)Math.Round(progress), 0, 100))));
    }

    private static void ValidateHorizontalSliderProperties(Dictionary<string, XElement> properties)
    {
        if (properties.TryGetValue("orientation", out XElement? orientation) && Text(orientation) is not ("Horizontal" or "Qt::Horizontal"))
            throw Error(orientation, "Qt vertical sliders are unsupported.");
        if (properties.TryGetValue("singleStep", out XElement? smallStep) && Number(smallStep, 1) != 1)
            throw Error(smallStep, "Qt singleStep values other than the Gubb default are unsupported.");
        if (properties.TryGetValue("pageStep", out XElement? largeStep) && Number(largeStep, 1) != 10)
            throw Error(largeStep, "Qt pageStep values other than the Gubb default are unsupported.");
    }

    private static int ReadOptionalInteger(Dictionary<string, XElement> properties, string key, int fallback) =>
        properties.TryGetValue(key, out XElement? value) ? Number(value, int.MinValue) : fallback;

    private static DateOnly ReadDate(XElement source)
    {
        Check(source, [], ["year", "month", "day"]);
        int year = Number(One(source, "year"), 1, 9999);
        int month = Number(One(source, "month"), 1, 12);
        int day = Number(One(source, "day"), 1, 31);
        try { return new DateOnly(year, month, day); }
        catch (ArgumentOutOfRangeException) { throw Error(source, "Expected a valid Qt calendar date."); }
    }

    private static TimeOnly ReadTime(XElement source)
    {
        Check(source, [], ["hour", "minute", "second"]);
        int hour = Number(One(source, "hour"), 0, 23);
        int minute = Number(One(source, "minute"), 0, 59);
        int second = Number(One(source, "second"), 0, 59);
        return new TimeOnly(hour, minute, second);
    }

    private static string CalendarModel(DateOnly displayMonth, DateOnly? selectedDate) =>
        "{\"displayMonth\":\"" + displayMonth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) +
        "\",\"selectedDate\":" + (selectedDate is { } selected
            ? "\"" + selected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\""
            : "null") + "}";

    private static RgbColor ReadColour(XElement source)
    {
        Check(source, [], ["red", "green", "blue", "alpha"]);
        byte red = (byte)Number(One(source, "red"), 0, byte.MaxValue);
        byte green = (byte)Number(One(source, "green"), 0, byte.MaxValue);
        byte blue = (byte)Number(One(source, "blue"), 0, byte.MaxValue);
        if (Optional(source, "alpha") is { } alpha && Number(alpha, 0, byte.MaxValue) != byte.MaxValue)
            throw Error(alpha, "GubbColourPicker does not support a transparent selectedColour.");
        return new RgbColor(red, green, blue);
    }

    private sealed record WidgetBinding(string Member, string? RequestedMode, XElement Source, string PropertyName);

    private static List<(string Slot, string Property, string Mode, XElement Source)> ResolveBindings(
        string kind, IReadOnlyList<WidgetBinding> authored, GubbComponentDeclaration? component = null)
    {
        var result = new List<(string Slot, string Property, string Mode, XElement Source)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (WidgetBinding binding in authored)
        {
            string slot = ComponentBindingSpelling.ToBindingName(binding.Member);
            if (slot == "is-enabled") slot = "enabled";

            string mode;
            if (component is not null && slot != "enabled" &&
                (slot != "visible" || component.Properties.Any(property => property.Name == "Visible")))
            {
                if (!GubbComponentDeclarations.TryResolveBinding(component, binding.Member, binding.RequestedMode,
                    out var property, out mode, out string? error))
                    throw Error(binding.Source, error!);
                slot = ComponentBindingSpelling.ToBindingName(property!.Name);
            }
            else if (kind == "component-resource" && slot != "enabled")
            {
                // Only the project build can resolve an export's default direction.
                mode = binding.RequestedMode ?? "default";
            }
            else
            {
                string defaultMode = (kind, slot) switch
                {
                    (_, "enabled" or "visible") => "one-way",
                    ("label", "text") => "one-way",
                    ("button", "caption" or "command" or "command-parameter") => "one-way",
                    ("textbox", "value") or ("checkbox", "checked") => "two-way",
                    ("select", "items") => "one-way",
                    ("select", "selected-item" or "selected-value") => "two-way",
                    ("datagrid", "items" or "columns") => "one-way",
                    ("datagrid", "selected-item" or "selected-row-key") => "two-way",
                    _ => throw Error(binding.Source, $"Unsupported {kind} binding '{binding.PropertyName}'.")
                };
                mode = binding.RequestedMode ?? defaultMode;
                if (mode != defaultMode && slot is not ("value" or "checked"))
                    throw Error(binding.Source, $"Binding '{binding.Member}' does not support {mode} updates.");
            }

            if (!seen.Add(slot))
                throw Error(binding.Source, $"Binding member '{binding.Member}' is declared more than once.");
            result.Add((slot, binding.Source.Value, mode, binding.Source));
        }
        return result;
    }

    private static (string Member, string? Mode)? BindingName(string name)
    {
        if (name.StartsWith("gubbBind", StringComparison.Ordinal)) return (name["gubbBind".Length..], null);
        if (name.StartsWith("gubbOneWay", StringComparison.Ordinal)) return (name["gubbOneWay".Length..], "one-way");
        if (name.StartsWith("gubbTwoWay", StringComparison.Ordinal)) return (name["gubbTwoWay".Length..], "two-way");
        return null;
    }

    private static Dictionary<string, XElement> WidgetProperties(XElement owner, string[] allowed,
        out List<WidgetBinding> bindings, bool allowParameters = false)
    {
        bindings = [];
        return Properties(owner, allowed, bindings, allowParameters);
    }

    private static Dictionary<string, XElement> Properties(XElement owner, params string[] allowed) =>
        Properties(owner, allowed, bindings: null, allowParameters: false);

    private static Dictionary<string, XElement> Properties(XElement owner, string[] allowed,
        List<WidgetBinding>? bindings, bool allowParameters)
    {
        var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement property in owner.Elements("property"))
        {
            string name = Required(property, "name").Value;
            if (bindings is not null && BindingName(name) is { } binding)
            {
                if (binding.Member.Length == 0)
                    throw Error(property, $"{name} requires a member name.");
                Check(property, ["name", "stdset"], ["string"]);
                XElement operand = One(property, "string");
                if (string.IsNullOrWhiteSpace(Text(operand, "notr")))
                    throw Error(operand, $"{name} requires a non-blank model property name.");
                bindings.Add(new WidgetBinding(binding.Member, binding.Mode, operand, name));
                continue;
            }

            bool parameter = allowParameters && name.StartsWith("gubbParam", StringComparison.Ordinal);
            if (!parameter && !allowed.Contains(name))
                throw Error(property, $"Unsupported {owner.Attribute("class")?.Value} property '{name}'.");
            string type = name switch
            {
                "gubbRowKey" or "gubbOptionText" or "gubbOptionValue" or "gubbOptionSelector" => "string",
                _ when parameter => "string",
                _ when name.StartsWith("gubbColumn", StringComparison.Ordinal) => ColumnPropertyType(property, name),
                "title" or "gubbCaption" or "gubbViewportId" or "gubbOrientation" or "gubbModel" => "string",
                "widgetResizable" or "gubbIsExpanded" or "editable" => "bool",
                "horizontalScrollBarPolicy" or "verticalScrollBarPolicy" or "orientation" => "enum",
                "geometry" => "rect",
                "sizePolicy" => "sizepolicy",
                "pixmap" => "pixmap",
                "selectedColour" => "color",
                "date" or "selectedDate" => "date",
                "time" => "time",
                "text" or "plainText" or "placeholderText" or "gubbGroup" or "gubbClass" or "gubbClick" or "gubbModelType" or "gubbSource" => "string",
                "buddy" => "cstring",
                "checked" or "checkable" or "readOnly" or "tristate" or "scaledContents" or "sortingEnabled" => "bool",
                "selectionMode" or "lineWrapMode" => "enum",
                _ => "number"
            };
            Check(property, ["name", "stdset"], [type]);
            XElement value = One(property, type);
            if (!result.TryAdd(name, value)) throw Error(property, $"Duplicate property '{name}'.");
            if (type is "string" or "cstring") Text(value, "notr");
            else if (type == "enum") Text(value);
            else if (type == "pixmap") Text(value);
        }
        return result;
    }

    private static GubbComponentDeclaration? ResolveRegisteredComponent(XElement widget, string widgetClass,
        GubbComponentDeclarations? declarations)
    {
        if (declarations is null || string.IsNullOrWhiteSpace(widgetClass)) return null;
        try { return declarations.Resolve(widgetClass, "qt"); }
        catch (KeyNotFoundException) { return null; }
        catch (InvalidOperationException error) { throw Error(widget, error.Message); }
    }

    private static GubbComponentDeclaration? ResolveAppComponentBeforeStock(XElement widget, string widgetClass,
        GubbComponentDeclarations? declarations)
    {
        if (widgetClass is "QLabel" or "QPushButton" or "QLineEdit" or "QCheckBox" or "QListWidget")
            return null;

        return ResolveRegisteredComponent(widget, widgetClass, declarations);
    }

    private static bool Boolean(XElement source)
    {
        string value = Text(source);
        return value switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw Error(source, "Expected true or false.")
        };
    }

    private static bool IsValidTextBoxText(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (char.IsControl(character) || character is '\u2028' or '\u2029') return false;
            if (char.IsHighSurrogate(character))
            {
                if (++index >= value.Length || !char.IsLowSurrogate(value[index])) return false;
            }
            else if (char.IsLowSurrogate(character))
                return false;
        }
        return true;
    }

    private static string[] Classes(Dictionary<string, XElement> properties)
    {
        if (!properties.TryGetValue("gubbClass", out var value)) return [];
        return value.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string ObjectName(XElement source, HashSet<string> names)
    {
        string name = Required(source, "name").Value;
        if (name.Length is 0 or > 128 || !(char.IsAsciiLetter(name[0]) || name[0] == '_') ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw Error(source, "Use an object name of up to 128 ASCII letters, digits or underscores, starting with a letter or underscore.");
        if (!names.Add(name)) throw Error(source, $"Duplicate object name '{name}'.");
        return name;
    }

    private static void RequireClass(XElement source, string expected)
    {
        if (Required(source, "class").Value != expected) throw Error(source, $"Expected {expected}.");
    }

    private static XAttribute Required(XElement source, string name) =>
        source.Attribute(name) ?? throw Error(source, $"Missing '{name}' on <{source.Name}>.");

    private static XElement One(XElement source, string name) =>
        Optional(source, name) ?? throw Error(source, $"Missing <{name}> on <{source.Name}>.");

    private static XElement? Optional(XElement source, string name)
    {
        var matches = source.Elements(name).Take(2).ToArray();
        if (matches.Length > 1) throw Error(matches[1], $"Duplicate <{name}>.");
        return matches.FirstOrDefault();
    }

    private static string Text(XElement source, params string[] attributes)
    {
        Check(source, attributes, [], allowText: true);
        return source.Value;
    }

    private static int Number(XObject source, int minimum, int maximum = int.MaxValue)
    {
        string text = source is XElement element ? Text(element) : ((XAttribute)source).Value;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ||
            value < minimum || value > maximum)
            throw Error(source, $"Expected an integer from {minimum} to {maximum}.");
        return value;
    }

    private static void ValidateExpandingSizePolicy(XElement widget, Dictionary<string, XElement> properties, string name)
    {
        XElement policy = properties.GetValueOrDefault("sizePolicy")
            ?? throw Error(widget, $"Set the size policy of '{name}' to Expanding in both directions.");
        Check(policy, ["hsizetype", "vsizetype"], ["horstretch", "verstretch"]);

        if (Required(policy, "hsizetype").Value != "Expanding" || Required(policy, "vsizetype").Value != "Expanding")
            throw Error(policy, "Grid items must use Expanding in both directions.");

        foreach (string part in new[] { "horstretch", "verstretch" })
            if (Optional(policy, part) is { } stretch)
                Number(stretch, 0, 0);
    }

    private static void Check(XElement source, string[] attributes, string[] children, bool allowText = false)
    {
        foreach (var attribute in source.Attributes())
            if (!attributes.Contains(attribute.Name.ToString()))
                throw Error(attribute, $"Unsupported attribute '{attribute.Name}' on <{source.Name}>.");
        foreach (var child in source.Elements())
            if (!children.Contains(child.Name.ToString()))
                throw Error(child, $"Unsupported <{child.Name}> on <{source.Name}>.");
        if (!allowText && source.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
            throw Error(source, $"Unexpected text in <{source.Name}>.");
    }

    private static XmlException Error(XObject source, string message)
    {
        var line = (IXmlLineInfo)source;
        return new XmlException(message, null, line.LineNumber, line.LinePosition);
    }

    private static CompiledSourceLocation Location(XElement source, CompiledSourceRecordKind kind, int owner, string file)
    {
        var line = (IXmlLineInfo)source;
        return new CompiledSourceLocation(kind, owner, 0, file, line.LineNumber, line.LinePosition);
    }
}
