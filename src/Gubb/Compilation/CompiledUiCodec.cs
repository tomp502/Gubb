using System.Buffers.Binary;
using System.Globalization;
using Gubb.Controls;
using System.Text;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Compilation;

/// <summary>Reads and writes the current indexed compiled UI schema.</summary>
public static class CompiledUiCodec
{
    private const ushort SchemaVersion = 8;
    private const int MaximumFileBytes = 16 * 1024 * 1024;

    internal static bool IsValidTemplateFieldName(string value) => value.Length > 0 && IsTemplateIdentifierStart(value[0]) &&
        value.Skip(1).All(IsTemplateIdentifierPart);

    private static bool IsTemplateIdentifierStart(char value) => value == '_' || char.GetUnicodeCategory(value) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or
        UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber;

    private static bool IsTemplateIdentifierPart(char value) => IsTemplateIdentifierStart(value) ||
        char.GetUnicodeCategory(value) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
        UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.Format;
    private const int MaximumStringBytes = 1024 * 1024;
    private const int MaximumRecords = 100_000;
    private const int MaximumDepth = 256;
    private const int MaximumRetainedDeclarations = 4_096;
    private static readonly byte[] Magic = [(byte)'G', (byte)'U', (byte)'B', (byte)'B'];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static bool IsRepresentableSymbolicHandlerKey(string value)
    {
        if (value.Contains('\r')) return false;
        try { StrictUtf8.GetByteCount(value); }
        catch (EncoderFallbackException) { return false; }
        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            int scalar = char.IsHighSurrogate(character) ? char.ConvertToUtf32(character, value[++i]) : character;
            if (scalar is >= 0 and <= 8 or 11 or >= 14 and <= 31 or >= 0x7f and <= 0x9f ||
                scalar is >= 0xfdd0 and <= 0xfdef || (scalar & 0xffff) is 0xfffe or 0xffff)
                return false;
        }
        return true;
    }

    internal static (int Minimum, int Maximum) ReadSliderBounds(CompiledNodeDefinition node)
    {
        int ReadBound(string key, int fallback)
        {
            CompiledPropertyValue? property = node.Properties.FirstOrDefault(item => item.Key == key);
            if (property is null) return fallback;
            if (property.Value.Kind != CompiledValueKind.Number || property.Value.Value is not double value ||
                !double.IsFinite(value) || value != Math.Truncate(value) || value < int.MinValue || value > int.MaxValue)
                throw new InvalidDataException($"Slider {key} must be a finite integral Int32 number.");
            return (int)value;
        }

        int minimum = ReadBound("minimum", 0);
        int maximum = ReadBound("maximum", 100);
        if (minimum > maximum) throw new InvalidDataException("Slider minimum must not exceed maximum.");
        return (minimum, maximum);
    }

    internal static (int Minimum, int Maximum, int Lower, int Upper) ReadRangeSliderSelection(CompiledNodeDefinition node)
    {
        int ReadInteger(string key, int fallback)
        {
            CompiledPropertyValue? property = node.Properties.FirstOrDefault(item => item.Key == key);
            if (property is null) return fallback;
            if (property.Value.Kind != CompiledValueKind.Number || property.Value.Value is not double value ||
                !double.IsFinite(value) || value != Math.Truncate(value) || value < int.MinValue || value > int.MaxValue)
                throw new InvalidDataException($"RangeSlider {key} must be a finite integral Int32 number.");
            return (int)value;
        }
        int minimum = ReadInteger("minimum", 0), maximum = ReadInteger("maximum", 100);
        int lower = ReadInteger("lower-value", minimum), upper = ReadInteger("upper-value", maximum);
        if (minimum > maximum) throw new InvalidDataException("RangeSlider minimum must not exceed maximum.");
        if (lower > upper) throw new InvalidDataException("RangeSlider lower-value must not exceed upper-value.");
        return (minimum, maximum, Math.Clamp(lower, minimum, maximum), Math.Clamp(upper, minimum, maximum));
    }

    internal static (double? ViewportHeight, bool HorizontalScrollBar) ReadScrollPanelProperties(CompiledNodeDefinition node)
    {
        ArgumentNullException.ThrowIfNull(node);

        double? viewportHeight = null;
        bool horizontalScrollBar = false;
        bool hasHorizontalScrollBar = false;
        foreach (CompiledPropertyValue? property in node.Properties)
        {
            if (property is null)
                throw new InvalidDataException("A ScrollPanel property cannot be null.");

            if (property.Key == "viewport-height")
            {
                if (viewportHeight.HasValue || property.Value is not { Kind: CompiledValueKind.Number, Value: double height } ||
                    !double.IsFinite(height) || height <= 0)
                    throw new InvalidDataException("A ScrollPanel viewport-height property must be a finite positive Number and appear once.");

                viewportHeight = height;
                continue;
            }

            if (property.Key == "horizontal-scroll-bar")
            {
                if (hasHorizontalScrollBar || property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool enabled })
                    throw new InvalidDataException("A ScrollPanel horizontal-scroll-bar property must be a Boolean and appear once.");

                hasHorizontalScrollBar = true;
                horizontalScrollBar = enabled;
                continue;
            }

            throw new InvalidDataException("A ScrollPanel accepts only viewport-height and horizontal-scroll-bar properties.");
        }

        return (viewportHeight, horizontalScrollBar);
    }

    internal static bool TryParseCanonicalTime(string value, out TimeOnly time)
    {
        time = default;
        if (value.Length != 8 || value[2] != ':' || value[5] != ':') return false;
        for (int index = 0; index < value.Length; index++)
            if (index is not (2 or 5) && value[index] is not (>= '0' and <= '9')) return false;
        return TimeOnly.TryParseExact(value, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    internal static bool TryParseCanonicalDate(string value, out DateOnly date)
    {
        date = default;
        if (value.Length != 10 || value[4] != '-' || value[7] != '-') return false;
        for (int index = 0; index < value.Length; index++)
            if (index is not (4 or 7) && value[index] is not (>= '0' and <= '9')) return false;
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>Writes a validated compiled UI description to a writable stream.</summary>
    /// <param name="destination">The stream receiving the encoded bytes. It remains open.</param>
    /// <param name="description">The semantic description to encode.</param>
    /// <param name="registry">The kind and property registry; defaults to Gubb's built-in registry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> or <paramref name="description"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> cannot be written.</exception>
    /// <exception cref="InvalidDataException">The description is invalid or exceeds a compiled-format limit.</exception>
    public static void Write(Stream destination, CompiledUiDescription description, CompiledUiRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(destination); ArgumentNullException.ThrowIfNull(description);
        if (!destination.CanWrite) throw new ArgumentException("The destination stream must be writable.", nameof(destination));
        using var encoded = Encode(description, registry);
        encoded.CopyTo(destination);
    }

    internal static MemoryStream Encode(CompiledUiDescription description, CompiledUiRegistry? registry = null)
    {
        registry ??= CompiledUiRegistry.CreateDefault();
        ValidateDescription(description, registry);
        var strings = StringTable.Create(description);
        var output = new MemoryStream();
        output.Write(Magic);
        WriteUInt16(output, SchemaVersion); WriteUInt16(output, 0);
        WriteCount(output, strings.Values.Count);
        foreach (var value in strings.Values)
        {
            var bytes = StrictUtf8.GetBytes(value);
            if (bytes.Length > MaximumStringBytes) throw new InvalidDataException("A compiled UI string exceeds the byte limit.");
            WriteInt32(output, bytes.Length); output.Write(bytes); CheckSize(output);
        }
        WriteCount(output, description.Nodes.Count); WriteInt32(output, description.RootNodeIndex);
        foreach (var node in description.Nodes)
        {
            WriteIndex(output, strings, node.Kind); WriteOptionalIndex(output, strings, node.Id); WriteOptionalIndex(output, strings, node.Tag); output.WriteByte(node.IsInstanceBoundary ? (byte)1 : (byte)0);
            WriteCount(output, node.Classes.Count); foreach (var className in node.Classes) WriteIndex(output, strings, className);
            WriteCount(output, node.Properties.Count);
            foreach (var property in node.Properties)
            {
                WriteIndex(output, strings, property.Key);
                var definition = registry.Properties[(node.Kind, property.Key)]; WriteValue(output, strings, definition.Kind, property.Value);
            }
            WriteCount(output, node.InlineStyle.Count); foreach (var declaration in node.InlineStyle) WriteStyleValue(output, strings, registry, declaration);
            WriteCount(output, node.Content.Count);
            foreach (var content in node.Content)
            {
                if (content is CompiledContent.Node child) { output.WriteByte(1); WriteInt32(output, child.Index); }
                else if (content is CompiledContent.Text text) { output.WriteByte(2); WriteIndex(output, strings, text.Value); }
                else throw new InvalidDataException("Unknown compiled content record.");
            }
            WriteCount(output, node.Events.Count);
            foreach (var binding in node.Events) { WriteIndex(output, strings, binding.EventKey); WriteIndex(output, strings, binding.HandlerKey); }
            CheckSize(output);
        }
        WriteCount(output, description.Rules.Count);
        foreach (var rule in description.Rules)
        {
            WriteOptionalIndex(output, strings, rule.DiagnosticSelectorText);
            output.WriteByte(rule.ContainerWidth is not null ? (byte)3 : rule.ViewportRanges is not null ? (byte)2 : rule.MinWidth.HasValue ? (byte)1 : (byte)0);
            if (rule.MinWidth is double minimumWidth && rule.ViewportRanges is null) WriteInt64(output, BitConverter.DoubleToInt64Bits(minimumWidth));
            if (rule.ViewportRanges is { } ranges)
            {
                WriteCount(output, ranges.Count, 16);
                foreach (var range in ranges)
                {
                    WriteOptionalBound(output, range.MinWidth); WriteOptionalBound(output, range.MaxWidth);
                    WriteOptionalBound(output, range.MinHeight); WriteOptionalBound(output, range.MaxHeight);
                }
            }
            if (rule.ContainerWidth is { } containerWidth)
            {
                WriteOptionalBound(output, containerWidth.MinWidth);
                WriteOptionalBound(output, containerWidth.MaxWidth);
            }
            var branches = rule.Selector.ExportCompiledParts();
            WriteCount(output, branches.Count);
            foreach (var branch in branches)
            {
                WriteCount(output, branch.Count);
                foreach (var part in branch)
                {
                    output.WriteByte((byte)part.RelationToPrevious); WriteCount(output, part.Tests.Count);
                    foreach (var test in part.Tests) { output.WriteByte((byte)test.Kind); WriteOptionalIndex(output, strings, test.Value); }
                }
            }
            WriteCount(output, rule.Declarations.Count);
            foreach (var declaration in rule.Declarations) WriteStyleValue(output, strings, registry, declaration);
            CheckSize(output);
        }
        if (description.SourceMap is null) WriteCount(output, 0);
        else
        {
            WriteCount(output, description.SourceMap.Locations.Count);
            foreach (var location in description.SourceMap.Locations)
            {
                output.WriteByte((byte)location.Kind); WriteInt32(output, location.OwnerIndex); WriteInt32(output, location.ItemIndex);
                WriteIndex(output, strings, location.File); WriteInt32(output, location.Line); WriteInt32(output, location.Column);
            }
        }
        CheckSize(output);
        output.Position = 0;
        return output;
    }

    /// <summary>Reads and validates a compiled UI description from a readable stream.</summary>
    /// <param name="source">The stream containing the compiled bytes. It is read from its current position and remains open.</param>
    /// <param name="registry">The kind and property registry; defaults to Gubb's built-in registry.</param>
    /// <returns>The semantic description represented by the file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="source"/> cannot be read.</exception>
    /// <exception cref="InvalidDataException">The stream is not a valid supported compiled UI file or exceeds a format limit.</exception>
    public static CompiledUiDescription Read(Stream source, CompiledUiRegistry? registry = null) =>
        ReadCore(source, registry, formName: null, resourceName: null);

    internal static CompiledUiDescription ReadForHostedForm(Stream source, CompiledUiRegistry registry,
        string formName, string resourceName) => ReadCore(source, registry, formName, resourceName);

    private static CompiledUiDescription ReadCore(Stream source, CompiledUiRegistry? registry,
        string? formName, string? resourceName)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("The source stream must be readable.", nameof(source));
        registry ??= CompiledUiRegistry.CreateDefault();
        using var buffer = new MemoryStream();
        var chunk = new byte[8192]; int read;
        while ((read = source.Read(chunk, 0, chunk.Length)) != 0)
        {
            if (buffer.Length + read > MaximumFileBytes) throw new InvalidDataException("The compiled UI file exceeds the byte limit.");
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        var input = buffer;
        for (var i = 0; i < Magic.Length; i++) if (ReadByte(input) != Magic[i]) throw new InvalidDataException("The file is not a Gubb compiled UI.");
        if (ReadUInt16(input) != SchemaVersion) throw new InvalidDataException("Unsupported Gubb compiled UI schema version; recompile the UI source.");
        if (ReadUInt16(input) != 0) throw new InvalidDataException("Unsupported compiled UI header flags.");
        var stringCount = ReadCount(input); var strings = new string[stringCount]; var stringSet = new HashSet<string>(StringComparer.Ordinal);
        var fileBytes = input.GetBuffer();
        for (var i = 0; i < stringCount; i++)
        {
            var length = ReadCount(input, MaximumStringBytes);
            if (length > input.Length - input.Position) throw new EndOfStreamException("The compiled UI file ended unexpectedly.");
            var bytes = fileBytes.AsSpan((int)input.Position, length);
            input.Position += length;
            try { strings[i] = StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException error) { throw new InvalidDataException("The compiled UI contains invalid UTF-8.", error); }
            if (!stringSet.Add(strings[i])) throw new InvalidDataException("The compiled UI string table contains duplicate entries.");
        }
        var nodeCount = ReadCount(input); var rootIndex = ReadInt32(input);
        if (nodeCount == 0 || rootIndex < 0 || rootIndex >= nodeCount) throw new InvalidDataException("The compiled UI root index is invalid.");
        var nodes = new CompiledNodeDefinition[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            var kind = GetString(strings, ReadIndex(input)); var id = GetOptionalString(strings, ReadInt32(input)); var tag = GetOptionalString(strings, ReadInt32(input)); bool isInstanceBoundary = ReadByte(input) switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid instance-boundary marker.") };
            if (!registry.Kinds.ContainsKey(kind)) throw new InvalidDataException($"Unknown compiled element kind '{kind}'.");
            var classes = new string[ReadCount(input)]; for (var j = 0; j < classes.Length; j++) classes[j] = GetString(strings, ReadIndex(input));
            var properties = new CompiledPropertyValue[ReadCount(input)];
            for (var j = 0; j < properties.Length; j++)
            {
                var key = GetString(strings, ReadIndex(input));
                if (!registry.Properties.TryGetValue((kind, key), out var definition)) throw new InvalidDataException($"Unknown property '{key}' for kind '{kind}'.");
                properties[j] = new(key, ReadValue(input, strings, definition.Kind));
            }
            var inline = new CompiledStyleValue[ReadCount(input)]; for (var j = 0; j < inline.Length; j++) inline[j] = ReadStyleValue(input, strings, registry);
            var content = new CompiledContent[ReadCount(input)];
            for (var j = 0; j < content.Length; j++) content[j] = ReadByte(input) switch
            {
                1 => CompiledContent.Child(ReadInt32(input)),
                2 => CompiledContent.TextRun(GetString(strings, ReadIndex(input))),
                _ => throw new InvalidDataException("Unknown compiled content record kind.")
            };
            var events = new CompiledEventBinding[ReadCount(input)];
            for (var j = 0; j < events.Length; j++) events[j] = new(GetString(strings, ReadIndex(input)), GetString(strings, ReadIndex(input)));
            nodes[i] = new(kind, id, tag, classes, properties, inline, content, events, isInstanceBoundary);
        }
        var rules = new CompiledStyleRule[ReadCount(input)];
        for (var i = 0; i < rules.Length; i++)
        {
            var diagnostic = GetOptionalString(strings, ReadInt32(input));
            byte conditionTag = ReadByte(input);
            double? minimumWidth = conditionTag == 1 ? ReadMinimumWidth(input) : null;
            ContainerWidthCondition? containerWidth = conditionTag == 3
                ? ReadContainerWidthCondition(input)
                : null;
            IReadOnlyList<ViewportRange>? ranges = conditionTag switch
            {
                0 or 1 or 3 => null,
                2 => ReadViewportRanges(input),
                _ => throw new InvalidDataException("Unknown compiled style condition tag.")
            };
            var branches = new List<IReadOnlyList<SelectorPart>>();
            var branchCount = ReadCount(input);
            for (var b = 0; b < branchCount; b++)
            {
                var parts = new List<SelectorPart>(); var partCount = ReadCount(input);
                for (var p = 0; p < partCount; p++)
                {
                    var relation = (SelectorRelation)ReadByte(input); var tests = new List<SelectorTest>(); var testCount = ReadCount(input);
                    for (var t = 0; t < testCount; t++) tests.Add(new SelectorTest((SelectorTestKind)ReadByte(input), GetOptionalString(strings, ReadInt32(input))));
                    parts.Add(new SelectorPart(tests.AsReadOnly(), relation));
                }
                branches.Add(parts.AsReadOnly());
            }
            Selector selector;
            try { selector = Selector.FromCompiledParts(diagnostic, branches); }
            catch (InvalidDataException) { throw; }
            var declarations = new CompiledStyleValue[ReadCount(input)];
            for (var j = 0; j < declarations.Length; j++) declarations[j] = ReadStyleValue(input, strings, registry);
            rules[i] = containerWidth is { } condition
                ? CompiledStyleRule.ForContainerWidth(selector, declarations, condition, diagnostic)
                : ranges is null
                    ? new(selector, declarations, diagnostic, minimumWidth)
                    : CompiledStyleRule.ForViewport(selector, declarations, ranges, diagnostic);
        }
        var sourceLocations = new CompiledSourceLocation[ReadCount(input)];
        for (var i = 0; i < sourceLocations.Length; i++) sourceLocations[i] = new((CompiledSourceRecordKind)ReadByte(input), ReadInt32(input), ReadInt32(input), GetString(strings, ReadIndex(input)), ReadInt32(input), ReadInt32(input));
        var sourceMap = sourceLocations.Length == 0 ? null : new CompiledSourceMap(sourceLocations);
        if (input.Position != input.Length) throw new InvalidDataException("Trailing bytes follow the compiled UI records.");
        var description = new CompiledUiDescription(nodes, rules, rootIndex, sourceMap);
        ValidateDescription(description, registry, formName: formName, resourceName: resourceName);
        return description;
    }

    internal static string FormatComponentReference(CompiledUiDescription description, int nodeIndex,
        string key, string? id, string? formName, string? resourceName)
    {
        string? location = null;
        if (description.SourceMap is { } sourceMap)
        {
            foreach (CompiledSourceLocation? candidate in sourceMap.Locations)
            {
                if (candidate is null || !Enum.IsDefined(candidate.Kind) || candidate.Kind != CompiledSourceRecordKind.Node ||
                    candidate.OwnerIndex != nodeIndex || candidate.ItemIndex != 0 ||
                    nodeIndex < 0 || nodeIndex >= description.Nodes.Count || candidate.Line < 1 || candidate.Column < 1 ||
                    string.IsNullOrWhiteSpace(candidate.File))
                    continue;

                location = $"{candidate.File}({candidate.Line},{candidate.Column})";
                break;
            }
        }

        string formContext = string.IsNullOrWhiteSpace(formName) || string.IsNullOrWhiteSpace(resourceName)
            ? string.Empty
            : $"Form '{formName}' resource '{resourceName}': ";
        if (location is not null)
        {
            string identity = string.IsNullOrWhiteSpace(id) ? $" (node {nodeIndex})" : $" (id '{id}', node {nodeIndex})";
            return $"{formContext}Component '{key}'{identity} at {location}";
        }

        string authoredId = string.IsNullOrWhiteSpace(id) ? string.Empty : $" on '{id}'";
        return $"{formContext}Component '{key}'{authoredId} at node {nodeIndex}";
    }

    internal sealed class LoadingMetadata(
        (int ParentIndex, int ContentIndex)[] authoredParents, Dictionary<int, int>? scrollBarTargets,
        Dictionary<int, AuthoredMenuModel>? authoredMenus,
        Dictionary<int, (CompiledComponentRegistration Registration, IReadOnlyDictionary<string, string> Parameters)>? components)
    {
        internal (int ParentIndex, int ContentIndex)[] AuthoredParents { get; } = authoredParents;
        internal IReadOnlyDictionary<int, AuthoredMenuModel>? AuthoredMenus { get; } = authoredMenus;
        internal int GetScrollBarTarget(int nodeIndex) => scrollBarTargets![nodeIndex];
        internal AuthoredMenuModel GetAuthoredMenu(int nodeIndex) => AuthoredMenus?.GetValueOrDefault(nodeIndex)
            ?? throw new InvalidDataException("Validated authored menu metadata is missing from the loading descriptor.");
        internal (CompiledComponentRegistration Registration, IReadOnlyDictionary<string, string> Parameters) GetComponent(int nodeIndex) => components![nodeIndex];
    }

    internal static LoadingMetadata ValidateForLoading(CompiledUiDescription description,
        IReadOnlyDictionary<string, EventHandler> handlers, CompiledUiRegistry registry,
        string? formName = null, string? resourceName = null)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        LoadingMetadata metadata = ValidateDescription(description, registry, collectLoadingMetadata: true,
            formName, resourceName)!;
        foreach (var node in description.Nodes)
        {
            foreach (var binding in node.Events)
                if (!handlers.TryGetValue(binding.HandlerKey, out var handler) || handler is null)
                    throw new InvalidDataException($"Required event handler '{binding.HandlerKey}' was not supplied.");
        }
        return metadata;
    }

    internal static void ValidateForStyleSheetLoading(CompiledUiDescription description, CompiledUiRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(registry);
        ValidateDescription(description, registry);
    }

    private static void ValidateTabViewNode(CompiledUiDescription description, int index, CompiledNodeDefinition node)
    {
        if (index == description.RootNodeIndex || node.IsInstanceBoundary)
            throw new InvalidDataException("A TabView cannot be the root or an instance boundary.");
        var titlesProperty = node.Properties.FirstOrDefault(property => property?.Key == "page-titles");
        if (titlesProperty?.Value is not { Kind: CompiledValueKind.String, Value: string titleJson })
            throw new InvalidDataException("A TabView requires string property 'page-titles'.");
        var titles = TabView.ParseCompiledPageTitles(titleJson);
        var selectedProperty = node.Properties.FirstOrDefault(property => property?.Key == "selected-index");
        double selectedIndex = 0;
        if (selectedProperty is not null)
        {
            if (selectedProperty.Value is not { Kind: CompiledValueKind.Number, Value: double number } ||
                !double.IsFinite(number) || number < 0 || number > int.MaxValue || Math.Truncate(number) != number)
                throw new InvalidDataException("A TabView selected index must be a non-negative Int32.");
            selectedIndex = number;
        }
        if (selectedProperty is not null && (titles.Length == 0 || selectedIndex >= titles.Length))
            throw new InvalidDataException("The TabView selected index is outside its page range.");
        foreach (var property in node.Properties)
        {
            if (property?.Key is "show-close-buttons" or "allow-reordering" &&
                property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                throw new InvalidDataException($"TabView property '{property.Key}' must be a Boolean.");
        }
        if (node.Content.Count != titles.Length || node.Content.Any(item => item is not CompiledContent.Node))
            throw new InvalidDataException("A TabView requires one page child per title and cannot contain text.");
        foreach (var child in node.Content.Cast<CompiledContent.Node>())
        {
            if (child.Index < 0 || child.Index >= description.Nodes.Count)
                throw new InvalidDataException("A TabView page child index is out of range.");
            var page = description.Nodes[child.Index] ?? throw new InvalidDataException("A TabView page child is null.");
            if (page.Kind != "element" || !string.Equals(page.Tag, "div", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A TabView page must be a generic div element.");
        }
    }

    private static void ValidateTreeViewNode(CompiledNodeDefinition node, int index, int rootIndex)
    {
        if (index == rootIndex || node.IsInstanceBoundary || !string.Equals(node.Tag, "div", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0 || node.Properties.Count is < 1 or > 3)
            throw new InvalidDataException("A compiled TreeView requires a nested div, an id, a valid model, and no content, events, or instance boundary.");
        int models = 0;
        int enabled = 0;
        int tabStops = 0;
        foreach (CompiledPropertyValue? property in node.Properties)
        {
            if (property is null) throw new InvalidDataException("A compiled TreeView property is null.");
            switch (property.Key)
            {
                case "model":
                    models++;
                    if (property.Value is not { Kind: CompiledValueKind.String, Value: string json } || !TreeView.IsValidCompiledModel(json))
                        throw new InvalidDataException("A compiled TreeView model must be one valid String value.");
                    break;
                case "is-enabled":
                    enabled++;
                    if (property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                        throw new InvalidDataException("A compiled TreeView is-enabled property must be Boolean.");
                    break;
                case "is-tab-stop":
                    tabStops++;
                    if (property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                        throw new InvalidDataException("A compiled TreeView is-tab-stop property must be Boolean.");
                    break;
                default:
                    throw new InvalidDataException($"Unsupported compiled TreeView property '{property.Key}'.");
            }
        }
        if (models != 1 || enabled > 1 || tabStops > 1)
            throw new InvalidDataException("A compiled TreeView requires exactly one model and at most one of each optional Boolean property.");
    }

    private static void ValidateListBoxNode(CompiledNodeDefinition node, int index, int rootIndex)
    {
        if (index == rootIndex || node.IsInstanceBoundary || !string.Equals(node.Tag, "ul", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0)
            throw new InvalidDataException("A compiled ListBox requires a nested ul, a non-blank id, one valid model, and no content, events, or instance boundary.");
        CompiledPropertyValue[] models = node.Properties.Where(property => property?.Key == "model").ToArray();
        if (models.Length != 1 || models[0]?.Value is not
            { Kind: CompiledValueKind.String, Value: string json } || !ListBoxCompiledModel.IsValidCompiledModel(json))
            throw new InvalidDataException("A compiled ListBox requires one valid String model.");
        CompiledPropertyValue[] templateKeys = node.Properties.Where(property => property?.Key == "item-template").ToArray();
        CompiledPropertyValue[] templateResources = node.Properties.Where(property => property?.Key == "item-template-resource").ToArray();
        CompiledPropertyValue[] primaryFields = node.Properties.Where(property => property?.Key == "item-text").ToArray();
        CompiledPropertyValue[] checkBoxes = node.Properties.Where(property => property?.Key == "check-boxes").ToArray();
        bool hasTemplate = templateKeys.Length == 1 || templateResources.Length == 1;
        bool hasNamedTemplate = templateKeys.Length == 1;
        bool hasResourceTemplate = templateResources.Length == 1;
        bool hasCheckBoxes = checkBoxes.Length == 1;
        if (templateKeys.Length > 1 || templateResources.Length > 1 || primaryFields.Length > 1 || checkBoxes.Length > 1)
            throw new InvalidDataException("A compiled ListBox permits at most one of each item-template, item-template-resource, item-text and check-boxes property.");
        if (templateKeys.Length + templateResources.Length != primaryFields.Length || hasNamedTemplate && hasResourceTemplate)
            throw new InvalidDataException("A compiled ListBox item template requires exactly one item-text field and either one item-template key or one item-template-resource value.");
        if (hasCheckBoxes && checkBoxes[0].Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
            throw new InvalidDataException("A compiled ListBox check-boxes property must be Boolean.");
        if (hasNamedTemplate && (templateKeys[0].Value is not { Kind: CompiledValueKind.String, Value: string key } ||
            !CompiledComponentRegistration.IsValidKey(key)))
            throw new InvalidDataException("A compiled ListBox item-template key is invalid.");
        if (hasResourceTemplate && (templateResources[0].Value is not { Kind: CompiledValueKind.String, Value: string resourceName } ||
            string.IsNullOrWhiteSpace(resourceName)))
            throw new InvalidDataException("A compiled ListBox item-template-resource value is invalid.");
        if (hasTemplate)
        {
            if (primaryFields[0].Value is not { Kind: CompiledValueKind.String, Value: string field } ||
                !IsValidTemplateFieldName(field))
                throw new InvalidDataException("A compiled ListBox item-text field is invalid.");
            if (ListBoxCompiledModel.Parse((string)models[0].Value.Value!) is not { Items.Count: 0, SelectedIndex: null })
                throw new InvalidDataException("A compiled ListBox item template requires an empty model.");
        }
        foreach (CompiledPropertyValue? property in node.Properties)
            if (property is not { Key: "model" or "item-template" or "item-template-resource" or "item-text" } and
                not { Key: "is-enabled" or "is-tab-stop" or "check-boxes", Value: { Kind: CompiledValueKind.Boolean, Value: bool } })
                throw new InvalidDataException("A compiled ListBox supports only model, template declarations, and Boolean is-enabled, is-tab-stop or check-boxes properties.");
    }

    private static void ValidateComboBoxNode(CompiledNodeDefinition node, int index, int rootIndex)
    {
        if (index == rootIndex || node.IsInstanceBoundary || node.Tag != "div" || string.IsNullOrWhiteSpace(node.Id) ||
            node.Content.Count != 0 || node.Events.Count > 1 ||
            node.Events.Any(binding => binding is null || !string.Equals(binding.EventKey, "ValueChanged", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableSymbolicHandlerKey(binding.HandlerKey)) ||
            node.Properties.Count != 1 ||
            node.Properties[0] is not { Key: "model", Value: { Kind: CompiledValueKind.String, Value: string json } } ||
            !ComboBox.IsValidCompiledSourceModel(json))
            throw new InvalidDataException("A compiled ComboBox requires a nested div with an id, one valid model string, at most one representable ValueChanged binding, and no content or instance boundary.");
    }

    private static void ValidateListViewNode(CompiledNodeDefinition node, int index, int rootIndex, CompiledUiRegistry registry)
    {
        if (index == rootIndex || node.IsInstanceBoundary || !string.Equals(node.Tag, "div", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0)
            throw new InvalidDataException("A compiled ListView requires a nested div, a non-blank id, and no content, events, or instance boundary.");
        if (!registry.Properties.TryGetValue(("listview", "model"), out var modelProperty) || modelProperty.Kind != CompiledValueKind.String ||
            node.Properties.FirstOrDefault(property => property?.Key == "model")?.Value is not
                { Kind: CompiledValueKind.String, Value: string json } || !ListViewCompiledModel.IsValid(json))
            throw new InvalidDataException("A compiled ListView requires a valid String model.");
        foreach (CompiledPropertyValue? property in node.Properties)
            if (property is not { Key: "model" } and not { Key: "is-enabled" or "is-tab-stop", Value: { Kind: CompiledValueKind.Boolean, Value: bool } })
                throw new InvalidDataException("A compiled ListView supports only model, Boolean is-enabled and Boolean is-tab-stop properties.");
    }

    private static void ValidateAuthoredModelLeaf(CompiledNodeDefinition node, int index, int rootIndex, string kind, string tag, Func<string, bool> valid)
    {
        if (index == rootIndex || node.IsInstanceBoundary || node.Tag != tag || string.IsNullOrWhiteSpace(node.Id) ||
            node.Content.Count != 0 || node.Events.Count != 0 || node.Properties.Count != 1 ||
            node.Properties[0] is not { Key: "model", Value: { Kind: CompiledValueKind.String, Value: string json } } || !valid(json))
            throw new InvalidDataException($"A compiled {kind} requires a nested {tag} with a non-blank id, one valid model, and no content, events, or instance boundary.");
    }

    private static void ValidateFileBrowserNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary || node.Tag != "div" || string.IsNullOrWhiteSpace(node.Id) ||
            node.Properties.Count != 0 || node.Events.Count != 0 || node.Content.Count != 0)
            throw new InvalidDataException("A compiled FileBrowser requires a nested div with a non-blank id and no properties, content, events, or instance boundary.");
    }

    private static LoadingMetadata? ValidateDescription(CompiledUiDescription description, CompiledUiRegistry registry,
        bool collectLoadingMetadata = false, string? formName = null, string? resourceName = null)
    {
        if (description.Nodes.Count == 0 || description.Nodes.Count > MaximumRecords || description.RootNodeIndex < 0 || description.RootNodeIndex >= description.Nodes.Count)
            throw new InvalidDataException("The compiled UI node count or root index is invalid.");
        if (description.Nodes[description.RootNodeIndex]?.Kind != "element")
            throw new InvalidDataException("The root record must use the generic 'element' kind.");
        if (description.Rules.Count > MaximumRecords) throw new InvalidDataException("The compiled UI has too many style rules.");
        int retainedAuthoredDeclarations = 0;
        List<int>? scrollBars = null;
        Dictionary<int, string>? authoredMenuLayouts = null;
        Dictionary<int, AuthoredMenuModel>? authoredMenuHeaders = null;
        Dictionary<int, (CompiledComponentRegistration Registration, IReadOnlyDictionary<string, string> Parameters)>? components = null;
        HashSet<int>? directTabViewPages = null;
        int autofocusCandidates = 0;
        int defaultButtonCandidates = 0;
        int cancelButtonCandidates = 0;
        bool IsRootOrDirectTabViewPage(int index) => index == description.RootNodeIndex ||
            (directTabViewPages ??= CollectDirectTabViewPages(description)).Contains(index);

        var customPropertyNames = new HashSet<string>(StringComparer.Ordinal);
        var templateTargetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in description.Rules)
            if (rule is null || rule.MinWidth is double width && (!double.IsFinite(width) || width < 0) ||
                rule.ViewportRanges is { Count: > 16 } || rule.ContainerWidth is { } condition &&
                    (condition.MinWidth is double minimum && (!double.IsFinite(minimum) || minimum < 0) ||
                     condition.MaxWidth is double maximum && (!double.IsFinite(maximum) || maximum < 0) ||
                     condition.MinWidth is double lower && condition.MaxWidth is double upper && lower > upper))
                throw new InvalidDataException("A compiled style rule has an invalid viewport or container condition.");
        var componentExportNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < description.Nodes.Count; i++)
        {
            var node = description.Nodes[i] ?? throw new InvalidDataException("A node record is null.");
            if (!registry.Kinds.ContainsKey(node.Kind)) throw new InvalidDataException($"Unknown compiled element kind '{node.Kind}'.");
            if (node.IsInstanceBoundary && (i == description.RootNodeIndex || node.Kind != "element")) throw new InvalidDataException("Only a nested generic element can establish a compiled UI instance boundary.");
            CompiledPropertyValue[] componentResources = node.Properties.Where(property => property?.Key == "component-resource").ToArray();
            if (componentResources.Length != 0 && (componentResources.Length != 1 || node.Kind != "element" ||
                i == description.RootNodeIndex || node.IsInstanceBoundary || node.Events.Count != 0 ||
                node.Properties.Any(property => property?.Key == "item-template-resource") ||
                node.Content.Any(content => content is CompiledContent.Node || content is CompiledContent.Text { Value: var text } && !string.IsNullOrWhiteSpace(text))))
                throw new InvalidDataException("A compiled data-only component host must be a nested empty generic element with one component-resource and no events.");
            foreach (CompiledPropertyValue export in node.Properties.Where(property => property?.Key is
                "component-property-value" or "component-property-placeholder" or "component-action-click"))
                if (export.Value.Value is not string name || !componentExportNames.Add(name))
                    throw new InvalidDataException($"Compiled component export name '{export.Value.Value}' is blank or repeated.");
            if (node.Kind == "component")
            {
                CompiledPropertyValue[] componentKeys = node.Properties.Where(property => property?.Key == "component-key").ToArray();
                if (componentKeys.Length != 1 || componentKeys[0]?.Value.Value is not string key || !CompiledComponentRegistration.IsValidKey(key))
                    throw new InvalidDataException($"Compiled component at node {i} requires one valid namespaced 'component-key'.");
                string Reference() => FormatComponentReference(description, i, key, node.Id, formName, resourceName);
                if (i == description.RootNodeIndex || node.IsInstanceBoundary || node.Content.Count != 0 || node.Events.Count != 0)
                    throw new InvalidDataException($"{Reference()} must be a nested, empty component reference without event bindings.");
                CompiledPropertyValue[] parameterMaps = node.Properties.Where(property => property?.Key == "component-parameters").ToArray();
                int autofocusMarkers = node.Properties.Count(property => property?.Key == "autofocus");
                if (parameterMaps.Length > 1 || autofocusMarkers > 1 ||
                    node.Properties.Count != 1 + parameterMaps.Length + autofocusMarkers)
                    throw new InvalidDataException($"{Reference()} accepts one optional valid 'component-parameters' map and one optional autofocus marker.");
                IReadOnlyDictionary<string, string> authored = CompiledComponentParameters.Empty;
                if (parameterMaps.Length == 1)
                {
                    if (parameterMaps[0]?.Value is not { Kind: CompiledValueKind.String, Value: string json } ||
                        !CompiledComponentParameters.TryDeserialize(json, out authored))
                        throw new InvalidDataException($"{Reference()} has an invalid 'component-parameters' map.");
                }
                CompiledComponentRegistration? registration = null;
                if (registry.Components.TryGetValue(key, out registration))
                {
                    foreach (string name in authored.Keys)
                        if (!registration.ParameterDefaults.ContainsKey(name))
                            throw new InvalidDataException($"{Reference()} has no parameter '{name}'.");
                }
                if (collectLoadingMetadata)
                {
                    if (registration is null)
                        throw new InvalidDataException($"{Reference()} has no registration in this form.");
                    (components ??= []).Add(i, (registration, authored));
                }
            }
            if (node.Kind == "tabview") ValidateTabViewNode(description, i, node);
            if (node.Kind == "togglebutton") ValidateToggleButtonNode(node, IsRootOrDirectTabViewPage(i));
            if (node.Kind == "expander")
            {
                if (!registry.Properties.TryGetValue(("expander", "caption"), out var captionDefinition) || captionDefinition.Kind != CompiledValueKind.String ||
                    !registry.Properties.TryGetValue(("expander", "is-expanded"), out var expandedDefinition) || expandedDefinition.Kind != CompiledValueKind.Boolean)
                    throw new InvalidDataException("The reserved Expander properties must be registered as String caption and Boolean is-expanded values.");
                ValidateExpanderNode(node, i, description.RootNodeIndex);
            }
            if (node.Kind == "combobox")
            {
                if (!registry.Properties.TryGetValue(("combobox", "model"), out var modelProperty) || modelProperty.Kind != CompiledValueKind.String)
                    throw new InvalidDataException("The reserved ComboBox model property must be registered as a String.");
                ValidateComboBoxNode(node, i, description.RootNodeIndex);
            }
            if (node.Kind == "timepicker")
            {
                if (!registry.Properties.TryGetValue(("timepicker", "selected-time"), out var selectedTimeProperty) ||
                    selectedTimeProperty.Kind != CompiledValueKind.String)
                    throw new InvalidDataException("The reserved TimePicker selected-time property must be registered as a String.");
                ValidateTimePickerNode(node, IsRootOrDirectTabViewPage(i));
            }
            if (node.Kind == "colourpicker")
            {
                if (!registry.Properties.TryGetValue(("colourpicker", "selected-colour"), out var selectedColourProperty) ||
                    selectedColourProperty.Kind != CompiledValueKind.RgbColor)
                    throw new InvalidDataException("The reserved ColourPicker selected-colour property must be registered as an RgbColor.");
                ValidateColourPickerNode(node, IsRootOrDirectTabViewPage(i));
            }
            if (node.Kind == "datepicker")
            {
                if (!registry.Properties.TryGetValue(("datepicker", "selected-date"), out var selectedDateProperty) ||
                    selectedDateProperty.Kind != CompiledValueKind.String)
                    throw new InvalidDataException("The reserved DatePicker selected-date property must be registered as a String.");
                ValidateDatePickerNode(node, IsRootOrDirectTabViewPage(i));
            }
            if (node.Kind == "calendar")
            {
                if (!registry.Properties.TryGetValue(("calendar", "model"), out var modelProperty) ||
                    modelProperty.Kind != CompiledValueKind.String)
                    throw new InvalidDataException("The reserved Calendar model property must be registered as a String.");
                ValidateCalendarNode(node, IsRootOrDirectTabViewPage(i));
            }
            if (node.Kind == "image")
            {
                if (!registry.Properties.TryGetValue(("image", "png-base64"), out var payloadProperty) ||
                    payloadProperty.Kind != CompiledValueKind.String)
                    throw new InvalidDataException("The reserved Image png-base64 property must be registered as a String.");
                ValidateImageNode(node, IsRootOrDirectTabViewPage(i));
            }
            if (node.Kind == "toolbar") ValidateToolBarNode(description, i, node);
            if (node.Kind == "splitcontainer") ValidateSplitContainerNode(description, i, node);
            if (node.Kind == "select")
            {
                if (i == description.RootNodeIndex || node.IsInstanceBoundary || string.IsNullOrWhiteSpace(node.Id) ||
                    !string.Equals(node.Tag, "select", StringComparison.OrdinalIgnoreCase) || node.Content.Count != 0 || node.Events.Count > 1)
                    throw new InvalidDataException("A compiled select requires an id, has no instance boundary or content, and permits at most one SelectionChanged event.");
                if (node.Events.Any(binding => binding is null || binding.EventKey != "SelectionChanged" || string.IsNullOrWhiteSpace(binding.HandlerKey)))
                    throw new InvalidDataException("A compiled select permits only one non-blank SelectionChanged handler binding.");
                if (node.Properties.Any(property => property is null || property.Key is not ("options" or "is-enabled" or "is-tab-stop" or "autofocus")))
                    throw new InvalidDataException("A compiled select contains an unsupported property.");
                CompiledPropertyValue? options = node.Properties.FirstOrDefault(property => property?.Key == "options");
                if (options?.Value is not { Kind: CompiledValueKind.String, Value: string json } || !DropDownList.IsValidCompiledOptions(json))
                    throw new InvalidDataException("A compiled select requires valid options metadata.");
            }
            if (node.Kind == "treeview") ValidateTreeViewNode(node, i, description.RootNodeIndex);
            if (node.Kind == "listbox") ValidateListBoxNode(node, i, description.RootNodeIndex);
            if (node.Kind == "listview") ValidateListViewNode(node, i, description.RootNodeIndex, registry);
            if (node.Kind == "filebrowser") ValidateFileBrowserNode(node, IsRootOrDirectTabViewPage(i));
            if (node.Kind == "groupbox" && string.Equals(node.Tag, "fieldset", StringComparison.OrdinalIgnoreCase))
                ValidateFieldsetGroupBoxNode(node, IsRootOrDirectTabViewPage(i));
            if (node.Kind == "propertygrid") ValidateAuthoredModelLeaf(node, i, description.RootNodeIndex, "PropertyGrid", "div", PropertyGridCompiledModel.IsValid);
            if (node.Kind == "datagrid") ValidateAuthoredModelLeaf(node, i, description.RootNodeIndex, "DataGrid", "div", DataGridCompiledModel.IsValid);
            if (node.Kind == "richtextview") ValidateAuthoredModelLeaf(node, i, description.RootNodeIndex, "RichTextView", "div", RichTextViewCompiledModel.IsValid);
            if (node.Kind == "statusbar") ValidateAuthoredModelLeaf(node, i, description.RootNodeIndex, "StatusBar", "footer", StatusBarCompiledModel.IsValid);
            if (node.Kind == "domainupdown") ValidateAuthoredModelLeaf(node, i, description.RootNodeIndex, "DomainUpDown", "div", DomainUpDownCompiledModel.IsValid);
            if (node.Kind == "barchart") ValidateAuthoredModelLeaf(node, i, description.RootNodeIndex, "BarChart", "div", BarChartCompiledModel.IsValid);
            if (node.Kind == "scrollpanel") ValidateScrollPanelNode(node, i, description.RootNodeIndex, registry);
            if (node.Kind == "scrollviewport") ValidateScrollViewportNode(node, IsRootOrDirectTabViewPage(i));
            if (node.Kind == "scrollbar")
            {
                ValidateScrollBarNode(node, IsRootOrDirectTabViewPage(i), registry);
                (scrollBars ??= []).Add(i);
            }
            if (node.Kind == "numericupdown") ValidateNumericUpDownNode(node, i, description.RootNodeIndex);
            if (node.Kind == "linklabel") ValidateLinkLabelNode(node, i, description.RootNodeIndex);
            if (node.Kind == "colourfield")
            {
                ValidateColourFieldNode(node, IsRootOrDirectTabViewPage(i));
            }
            var classes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var className in node.Classes)
                if (string.IsNullOrWhiteSpace(className) || className.Any(char.IsWhiteSpace) || !classes.Add(className)) throw new InvalidDataException("A node has an invalid or duplicate class token.");
            var properties = new HashSet<string>(StringComparer.Ordinal);
            CompiledPropertyValue? iconProperty = null;
            foreach (var property in node.Properties)
            {
                if (property is null || !properties.Add(property.Key) || !registry.Properties.TryGetValue((node.Kind, property.Key), out var definition))
                    throw new InvalidDataException($"Unknown or repeated property on kind '{node.Kind}'.");
                if (property.Key == "label-for" && (node.Kind != "label" ||
                    node.Tag is not null && !string.Equals(node.Tag, "label", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Property 'label-for' is supported only on a label element.");
                if (property.Key == "text-field")
                {
                    if (node.Kind != "label" || !string.Equals(node.Tag, "label", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(node.Id) || node.Content.Any(item => item is not CompiledContent.Text { Value.Length: 0 }))
                        throw new InvalidDataException("A compiled template text field requires an empty Label with a non-blank id.");
                    if (!templateTargetIds.Add(node.Id))
                        throw new InvalidDataException($"Compiled template text field target id '{node.Id}' is repeated.");
                }
                ValidateValue(property.Value, definition.Kind);
                if (!definition.IsValid(property.Value))
                    throw new InvalidDataException($"Invalid value for property '{property.Key}'.");
                if (property.Key is "icon-png" or "icon-svg")
                {
                    if (iconProperty is not null) throw new InvalidDataException("A compiled node cannot mix or repeat icon image properties.");
                    iconProperty = property;
                }
                if (definition.IsAutofocusMarker && ++autofocusCandidates > 1)
                    throw new InvalidDataException("A compiled form can have only one autofocus control.");
                if (definition.FormButtonRole is { } formButtonRole)
                {
                    if (formButtonRole == CompiledUiRegistry.CompiledFormButtonRole.Default && ++defaultButtonCandidates > 1)
                        throw new InvalidDataException("A compiled form can have only one default button.");
                    if (formButtonRole == CompiledUiRegistry.CompiledFormButtonRole.Cancel && ++cancelButtonCandidates > 1)
                        throw new InvalidDataException("A compiled form can have only one Cancel button.");
                }
                if (registry.SupportsAuthoredMenus && property.Key == "authored-menu-layout")
                {
                    if (node.Kind != "element" || property.Value.Value is not string layoutRole || layoutRole is not ("bar" or "item"))
                        throw new InvalidDataException("Authored menu layout roles require one valid role on a generic element.");
                    (authoredMenuLayouts ??= []).Add(i, layoutRole);
                }
                else if (registry.SupportsAuthoredMenus && property.Key == "authored-menu")
                {
                    if (node.Kind != "button" || !string.Equals(node.Tag, "button", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(node.Id) || property.Value.Value is not string menuJson)
                        throw new InvalidDataException("Authored menu metadata must be attached to a button with a non-blank id.");
                    AuthoredMenuModel menu = AuthoredMenuModel.Parse(menuJson);
                    if (menu.Headers.Count != 1 || !string.Equals(menu.Headers[0].Id, node.Id, StringComparison.Ordinal))
                        throw new InvalidDataException("Authored menu metadata must identify its attached header button.");
                    (authoredMenuHeaders ??= []).Add(i, menu);
                }
            }
            if (iconProperty is not null) ValidateIconNode(node, iconProperty, properties);
            if (node.Kind == "textarea" && registry.Kinds[node.Kind].BuiltInTextEditor &&
                node.Properties.Any(property => property.Key == "highlight-palette") &&
                !node.Properties.Any(property => property.Key == "highlight-language"))
                throw new InvalidDataException("A compiled textarea highlight-palette requires highlight-language.");
            if (node.Kind == "slider" && registry.Kinds["slider"].BuiltInSlider &&
                node.Properties.Any(property => property.Key is "minimum" or "maximum"))
                _ = ReadSliderBounds(node);
            if (node.Kind == "rangeslider" && registry.Kinds["rangeslider"].BuiltInRangeSlider)
                _ = ReadRangeSliderSelection(node);
            var inlineKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var declaration in node.InlineStyle)
            {
                if (declaration is null || !inlineKeys.Add(declaration.Key)) throw new InvalidDataException("An inline style property is repeated.");
                ValidateStyleValue(declaration, registry);
                if (declaration.DeclarationKind is not (CompiledStyleDeclarationKind.Typed or CompiledStyleDeclarationKind.TypedSpacing))
                {
                    retainedAuthoredDeclarations++;
                    if (declaration.DeclarationKind == CompiledStyleDeclarationKind.CustomProperty) customPropertyNames.Add(declaration.Key);
                }
            }
            foreach (var content in node.Content)
                if (content is null || content is not CompiledContent.Node and not CompiledContent.Text) throw new InvalidDataException("A node has invalid content.");
            if (node.Kind == "element" && node.Tag is not null && (string.Equals(node.Tag, "br", StringComparison.OrdinalIgnoreCase) || string.Equals(node.Tag, "hr", StringComparison.OrdinalIgnoreCase) || string.Equals(node.Tag, "col", StringComparison.OrdinalIgnoreCase)) &&
                node.Content.Count != 0)
                throw new InvalidDataException($"A generic {node.Tag} element must be empty.");
            if ((node.Kind is "label" or "button" or "splitbutton") && node.Content.Any(item => item is CompiledContent.Node))
                throw new InvalidDataException($"A {node.Kind} can contain ordered text runs only.");
            if (node.Kind == "textbox" && node.Content.Count != 0)
                throw new InvalidDataException("A textbox takes its initial value from its typed text property.");
            if (node.Kind == "textarea" && node.Content.Count != 0)
                throw new InvalidDataException("A textarea takes its initial value from its typed text property.");
            if (node.Kind == "checkbox" && node.Content.Count != 0)
                throw new InvalidDataException("A checkbox input cannot contain content.");
            if (node.Kind == "checkbox") ValidateCheckBoxState(node);
            if (node.Kind == "radiobutton") ValidateRadioButtonNode(node, IsRootOrDirectTabViewPage(i));
            if (node.Kind == "progress" && node.Content.Count != 0)
                throw new InvalidDataException("A progress control cannot contain fallback content.");
            if (node.Kind == "slider" && node.Content.Count != 0)
                throw new InvalidDataException("A slider cannot contain content.");
            if (node.Kind == "rating" && node.Content.Count != 0)
                throw new InvalidDataException("A rating cannot contain content.");
            if (node.Kind == "rangeslider" && node.Content.Count != 0)
                throw new InvalidDataException("A range slider cannot contain content.");
            if (node.Kind == "textbox" && node.Events.Count(binding => binding is { EventKey: "TextChanged" }) > 1)
                throw new InvalidDataException("A compiled TextBox can have at most one TextChanged binding.");
            if (node.Kind == "textarea" && node.Events.Count(binding => binding is { EventKey: "TextChanged" }) > 1)
                throw new InvalidDataException("A compiled textarea can have at most one TextChanged binding.");
            foreach (var binding in node.Events)
                if (binding is null || !registry.Events.ContainsKey((node.Kind, binding.EventKey)) ||
                    string.IsNullOrWhiteSpace(binding.HandlerKey) || !IsRepresentableSymbolicHandlerKey(binding.HandlerKey))
                    throw new InvalidDataException($"Unknown event or invalid handler key on kind '{node.Kind}'.");
        }
        if (description.Nodes.Any(node => node.Properties.Any(property => property.Key == "text-field")) &&
            description.Nodes.Any(node => node.IsInstanceBoundary))
            throw new InvalidDataException("A compiled template cannot cross a nested UiInstance scope.");
        var checkedRadioGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (CompiledNodeDefinition radio in description.Nodes.Where(node => node.Kind == "radiobutton"))
        {
            string key = (string)radio.Properties.Single(property => property.Key == "group-key").Value.Value!;
            if (radio.Properties.FirstOrDefault(property => property.Key == "is-checked") is { } checkedProperty &&
                (bool)checkedProperty.Value.Value! && !checkedRadioGroups.Add(key))
                throw new InvalidDataException($"RadioButton group '{key}' cannot have more than one initially checked member.");
        }
        var state = new byte[description.Nodes.Count]; var reached = 0;
        Visit(description.RootNodeIndex, 0);
        if (reached != description.Nodes.Count) throw new InvalidDataException("The compiled UI contains orphaned nodes.");
        ValidateAuthoredMenuTree(description, registry, authoredMenuLayouts, authoredMenuHeaders);
        var authoredParents = collectLoadingMetadata ? new (int ParentIndex, int ContentIndex)[description.Nodes.Count] : null;
        if (authoredParents is not null) authoredParents[description.RootNodeIndex] = (-1, -1);
        var scrollBarScopes = scrollBars is null ? null : new Dictionary<int, int>(scrollBars.Count);
        // Tuple keys use ordinal equality for the ID.
        var scrollViewports = scrollBars is null ? null : new Dictionary<(int Scope, string Id), int>();
        ValidateScopeIds(description.RootNodeIndex, description.RootNodeIndex, new HashSet<string>(StringComparer.Ordinal));
        void ValidateScopeIds(int index, int scope, HashSet<string> ids)
        {
            var node = description.Nodes[index];
            if (node.Id is not null && !ids.Add(node.Id)) throw new InvalidDataException($"The compiled UI contains duplicate id '{node.Id}' within an instance scope.");
            if (scrollBars is not null)
            {
                if (node.Kind == "scrollbar") scrollBarScopes!.Add(index, scope);
                if (node.Kind == "scrollviewport") scrollViewports!.Add((scope, node.Id!), index);
            }
            for (int contentIndex = 0; contentIndex < node.Content.Count; contentIndex++)
            {
                if (node.Content[contentIndex] is not CompiledContent.Node child) continue;
                if (authoredParents is not null) authoredParents[child.Index] = (index, contentIndex);
                if (description.Nodes[child.Index].IsInstanceBoundary) ValidateScopeIds(child.Index, child.Index, new HashSet<string>(StringComparer.Ordinal));
                else ValidateScopeIds(child.Index, scope, ids);
            }
        }
        void Visit(int index, int depth)
        {
            if (index < 0 || index >= description.Nodes.Count) throw new InvalidDataException("A child node index is out of range.");
            if (depth > MaximumDepth) throw new InvalidDataException("The compiled UI tree is too deep.");
            if (state[index] == 1) throw new InvalidDataException("The compiled UI tree contains a cycle.");
            if (state[index] == 2) throw new InvalidDataException("The compiled UI tree shares a child node.");
            state[index] = 1; reached++;
            foreach (var item in description.Nodes[index].Content) if (item is CompiledContent.Node child) Visit(child.Index, depth + 1);
            state[index] = 2;
        }
        // Each bar's scope is read once, so the loader can reuse its entry for the target.
        var scrollBarTargets = collectLoadingMetadata ? scrollBarScopes : null;
        if (scrollBars is not null)
        {
            // Report invalid targets in node-index order, after graph and duplicate-ID checks.
            foreach (int i in scrollBars)
            {
                CompiledNodeDefinition bar = description.Nodes[i];
                string targetId = (string)bar.Properties.Single(property => property.Key == "viewport-id").Value.Value!;
                if (!scrollViewports!.TryGetValue((scrollBarScopes![i], targetId), out int targetIndex))
                    throw new InvalidDataException($"ScrollBar target '{targetId}' must name an authored ScrollViewport in the same compiled instance scope.");
                if (scrollBarTargets is not null) scrollBarTargets[i] = targetIndex;
            }
        }
        foreach (var rule in description.Rules)
        {
            if (rule is null || rule.Selector is null) throw new InvalidDataException("A style rule or its selector is null.");
            foreach (var declaration in rule.Declarations)
            {
                ValidateStyleValue(declaration, registry);
                if (declaration.DeclarationKind is not (CompiledStyleDeclarationKind.Typed or CompiledStyleDeclarationKind.TypedSpacing))
                {
                    retainedAuthoredDeclarations++;
                    if (declaration.DeclarationKind == CompiledStyleDeclarationKind.CustomProperty) customPropertyNames.Add(declaration.Key);
                }
            }
        }
        if (retainedAuthoredDeclarations > MaximumRetainedDeclarations)
            throw new InvalidDataException("The compiled UI has too many retained custom or deferred declarations.");
        if (customPropertyNames.Count > 256) throw new InvalidDataException("The compiled UI has more than 256 distinct custom property names.");
        if (description.SourceMap is not null)
            foreach (var location in description.SourceMap.Locations)
            {
                if (location is null || !Enum.IsDefined(location.Kind) || location.Line < 1 || location.Column < 1 || string.IsNullOrWhiteSpace(location.File)) throw new InvalidDataException("A source-map location is invalid.");
                var max = location.Kind switch
                {
                    CompiledSourceRecordKind.Node => description.Nodes.Count,
                    CompiledSourceRecordKind.Rule or CompiledSourceRecordKind.RuleDeclaration => description.Rules.Count,
                    CompiledSourceRecordKind.InlineDeclaration or CompiledSourceRecordKind.EventBinding => description.Nodes.Count,
                    _ => 0
                };
                if (location.OwnerIndex < 0 || location.OwnerIndex >= max || location.ItemIndex < 0 ||
                    location.Kind == CompiledSourceRecordKind.InlineDeclaration && location.ItemIndex >= description.Nodes[location.OwnerIndex].InlineStyle.Count ||
                    location.Kind == CompiledSourceRecordKind.EventBinding && location.ItemIndex >= description.Nodes[location.OwnerIndex].Events.Count ||
                    location.Kind == CompiledSourceRecordKind.RuleDeclaration && location.ItemIndex >= description.Rules[location.OwnerIndex].Declarations.Count ||
                    (location.Kind is CompiledSourceRecordKind.Node or CompiledSourceRecordKind.Rule) && location.ItemIndex != 0)
                    throw new InvalidDataException("A source-map record index is invalid.");
            }
        return authoredParents is null ? null : new LoadingMetadata(authoredParents, scrollBarTargets, authoredMenuHeaders, components);
    }

    private static void ValidateAuthoredMenuTree(CompiledUiDescription description, CompiledUiRegistry registry,
        IReadOnlyDictionary<int, string>? layoutRoles, IReadOnlyDictionary<int, AuthoredMenuModel>? menuButtons)
    {
        if (!registry.SupportsAuthoredMenus) return;
        int layoutCount = layoutRoles?.Count ?? 0;
        int menuButtonCount = menuButtons?.Count ?? 0;
        if (layoutCount == 0 && menuButtonCount == 0) return;
        int[] bars = layoutRoles?.Where(pair => pair.Value == "bar").Select(pair => pair.Key).ToArray() ?? [];
        if (bars.Length != 1) throw new InvalidDataException("An authored menu tree must contain exactly one menu bar.");
        int barIndex = bars[0];
        CompiledNodeDefinition bar = description.Nodes[barIndex];
        if (!description.Nodes[description.RootNodeIndex].Content.OfType<CompiledContent.Node>().Any(child => child.Index == barIndex) ||
            !string.Equals(bar.Tag, "ul", StringComparison.OrdinalIgnoreCase) || bar.Kind != "element" ||
            bar.Properties.Count != 1 || bar.Events.Count != 0 || !OnlyWhitespaceText(bar.Content))
            throw new InvalidDataException("An authored menu bar must be a direct ul child of the form root.");
        CompiledContent.Node[] barItems = bar.Content.OfType<CompiledContent.Node>().ToArray();
        if (barItems.Length == 0 || barItems.Length > 256)
            throw new InvalidDataException("An authored menu bar requires 1–256 retained header wrappers.");
        var headers = new HashSet<string>(StringComparer.Ordinal);
        var foundButtons = new HashSet<int>();
        foreach (CompiledContent.Node itemReference in barItems)
        {
            int itemIndex = itemReference.Index;
            CompiledNodeDefinition item = description.Nodes[itemIndex];
            if (layoutRoles is null || !layoutRoles.TryGetValue(itemIndex, out string? itemRole) || itemRole != "item" ||
                !string.Equals(item.Tag, "li", StringComparison.OrdinalIgnoreCase) || item.Kind != "element" ||
                item.Properties.Count != 1 || item.Events.Count != 0 || !OnlyWhitespaceText(item.Content))
                throw new InvalidDataException("An authored menu bar may contain only marked li header wrappers.");
            int[] buttons = item.Content.OfType<CompiledContent.Node>().Select(child => child.Index)
                .Where(index => menuButtons?.ContainsKey(index) == true).ToArray();
            if (buttons.Length != 1 || item.Content.OfType<CompiledContent.Node>().Count() != 1)
                throw new InvalidDataException("Each authored menu wrapper requires only one compiled header button.");
            int buttonIndex = buttons[0];
            CompiledNodeDefinition headerNode = description.Nodes[buttonIndex];
            AuthoredMenuHeader header = menuButtons![buttonIndex].Headers[0];
            string caption = string.Concat(headerNode.Content.OfType<CompiledContent.Text>().Select(text => text.Value));
            if (headerNode.Content.Count != 1 || headerNode.Content[0] is not CompiledContent.Text || caption != header.Label ||
                headerNode.Events.Count != 0 || headerNode.Properties.Any(property => property.Key is not ("authored-menu" or "is-enabled" or "is-tab-stop")) ||
                !foundButtons.Add(buttonIndex) || !headers.Add(header.Id))
                throw new InvalidDataException("Authored menu headers must be unique.");
        }
        if (foundButtons.Count != menuButtonCount || layoutCount != barItems.Length + 1)
            throw new InvalidDataException("Authored menu metadata is detached from its retained bar wrappers.");
        if (foundButtons.Count == 0) throw new InvalidDataException("An authored menu bar requires at least one retained header button.");
        AuthoredMenuModel[] models = foundButtons.Select(index => menuButtons![index]).ToArray();
        if (models.Select(model => model.BarLabel).Distinct(StringComparer.Ordinal).Count() != 1 ||
            models.Select(model => model.BarLabelledBy).Distinct(StringComparer.Ordinal).Count() != 1 ||
            models[0].BarLabelledBy is string labelledBy && !headers.Contains(labelledBy))
            throw new InvalidDataException("Authored menu bar labels must be consistent and labelledby must name a retained header.");

        static bool OnlyWhitespaceText(IReadOnlyList<CompiledContent> content) =>
            content.OfType<CompiledContent.Text>().All(text => text.Value.All(character => character is ' ' or '\t' or '\r' or '\n' or '\f'));
    }

    private static void ValidateFieldsetGroupBoxNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            string.IsNullOrWhiteSpace(node.Id) || node.Events.Count != 0 ||
            node.Properties.Any(property => property is null || property.Key != "caption") || node.Properties.Count > 1 ||
            node.Properties.FirstOrDefault(property => property.Key == "caption")?.Value is { } caption &&
                (caption.Kind != CompiledValueKind.String || caption.Value is not string text || !GroupBox.IsValidCompiledCaption(text)) ||
            node.Content.Any(content => content is not CompiledContent.Node))
            throw new InvalidDataException("A compiled fieldset GroupBox requires a nested id, an optional valid caption, node-only content, and no events or instance boundary.");
    }

    private static void ValidateScrollPanelNode(CompiledNodeDefinition node, int index, int rootIndex, CompiledUiRegistry registry)
    {
        if (!registry.Properties.TryGetValue(("scrollpanel", "viewport-height"), out var heightDefinition) || heightDefinition.Kind != CompiledValueKind.Number)
            throw new InvalidDataException("The reserved ScrollPanel viewport-height property must be registered as a Number.");
        if (!registry.Properties.TryGetValue(("scrollpanel", "horizontal-scroll-bar"), out var horizontalDefinition) || horizontalDefinition.Kind != CompiledValueKind.Boolean)
            throw new InvalidDataException("The reserved ScrollPanel horizontal-scroll-bar property must be registered as a Boolean.");
        _ = ReadScrollPanelProperties(node);
        if (index == rootIndex || node.IsInstanceBoundary || !string.Equals(node.Tag, "div", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Events.Count != 0 ||
            node.Content.Any(content => content is not CompiledContent.Node))
            throw new InvalidDataException("A compiled ScrollPanel requires a nested div, id, an optional finite positive viewport-height Number and horizontal-scroll-bar Boolean, no events or instance boundary, and node-only content.");
    }

    private static void ValidateScrollViewportNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary || !string.Equals(node.Tag, "div", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Properties.Count != 0 || node.Events.Count != 0 ||
            node.Content.Count != 1 || node.Content[0] is not CompiledContent.Node)
            throw new InvalidDataException("A compiled ScrollViewport requires a nested div with an id and exactly one element child, with no properties, events, or instance boundary.");
    }

    private static void ValidateScrollBarNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage, CompiledUiRegistry registry)
    {
        if (!registry.Properties.TryGetValue(("scrollbar", "viewport-id"), out var targetProperty) || targetProperty.Kind != CompiledValueKind.String ||
            !registry.Properties.TryGetValue(("scrollbar", "orientation"), out var orientationProperty) || orientationProperty.Kind != CompiledValueKind.String)
            throw new InvalidDataException("The reserved ScrollBar properties must be registered as Strings.");
        var targets = node.Properties.Where(property => property?.Key == "viewport-id").ToArray();
        var orientations = node.Properties.Where(property => property?.Key == "orientation").ToArray();
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary || !string.Equals(node.Tag, "div", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Properties.Count != 2 || targets.Length != 1 || orientations.Length != 1 ||
            targets[0]?.Value is not { Kind: CompiledValueKind.String, Value: string targetId } || string.IsNullOrWhiteSpace(targetId) ||
            targetId.Any(char.IsWhiteSpace) || targetId.StartsWith('#') ||
            orientations[0]?.Value is not { Kind: CompiledValueKind.String, Value: "vertical" or "horizontal" } ||
            node.Events.Count != 0 || node.Content.Count != 0)
            throw new InvalidDataException("A compiled ScrollBar requires a nested div, id, viewport-id and exact orientation String properties, with no content, events, or instance boundary.");
    }

    private static void ValidateToolBarNode(CompiledUiDescription description, int index, CompiledNodeDefinition node)
    {
        bool validOverflowProperty = node.Properties.Count == 0 || node.Properties.Count == 1 &&
            node.Properties[0] is { Key: "overflow-enabled", Value.Kind: CompiledValueKind.Boolean, Value.Value: bool };
        if (index == description.RootNodeIndex || node.IsInstanceBoundary ||
            !string.Equals(node.Tag, "div", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(node.Id) ||
            !validOverflowProperty || node.Events.Count != 0 || node.Content.Count > 256 ||
            node.Content.Any(item => item is not CompiledContent.Node))
            throw new InvalidDataException("A compiled ToolBar requires a nested div with a non-blank id, an optional Boolean overflow-enabled property, no events, and at most 256 direct Button children.");

        foreach (CompiledContent.Node child in node.Content.Cast<CompiledContent.Node>())
        {
            if (child.Index < 0 || child.Index >= description.Nodes.Count)
                throw new InvalidDataException("A ToolBar child index is out of range.");
            CompiledNodeDefinition button = description.Nodes[child.Index] ?? throw new InvalidDataException("A ToolBar child record is null.");
            if (button.Kind != "button" || !string.Equals(button.Tag, "button", StringComparison.Ordinal))
                throw new InvalidDataException("A compiled ToolBar can contain only ordinary Button node references.");
        }
    }

    private static void ValidateToggleButtonNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            !string.Equals(node.Tag, "button", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(node.Id) ||
            node.Events.Count != 0 || node.Content.Count != 1 || node.Content[0] is not CompiledContent.Text { Value: not null })
            throw new InvalidDataException("A compiled ToggleButton requires a nested button with a non-blank id, one text record, no events or instance boundary, and cannot be a direct TabView page.");

        bool hasChecked = false, hasEnabled = false, hasTabStop = false;
        foreach (CompiledPropertyValue? property in node.Properties)
        {
            if (property is null || property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                throw new InvalidDataException("A compiled ToggleButton permits only optional Boolean is-checked, is-enabled and is-tab-stop properties.");
            switch (property.Key)
            {
                case "is-checked" when !hasChecked: hasChecked = true; break;
                case "is-enabled" when !hasEnabled: hasEnabled = true; break;
                case "is-tab-stop" when !hasTabStop: hasTabStop = true; break;
                default:
                    throw new InvalidDataException("A compiled ToggleButton permits only one of each optional Boolean is-checked, is-enabled and is-tab-stop property.");
            }
        }
    }

    private static void ValidateRadioButtonNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            node.Tag != "input" || string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0)
            throw new InvalidDataException("A compiled RadioButton requires a nested input with a non-blank id, no content, events, instance boundary, or direct TabView page placement.");
        bool hasGroup = false, hasChecked = false, hasEnabled = false, hasTabStop = false, hasAutofocus = false;
        foreach (CompiledPropertyValue? property in node.Properties)
        {
            if (property is null) throw new InvalidDataException("A compiled RadioButton property is null.");
            switch (property.Key)
            {
                case "group-key":
                    if (hasGroup || property.Value is not { Kind: CompiledValueKind.String, Value: string groupKey } || string.IsNullOrWhiteSpace(groupKey))
                        throw new InvalidDataException("A compiled RadioButton requires one non-blank String group-key.");
                    hasGroup = true;
                    break;
                case "is-checked":
                    if (hasChecked || property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                        throw new InvalidDataException("A compiled RadioButton permits one optional Boolean is-checked property.");
                    hasChecked = true;
                    break;
                case "is-enabled":
                    if (hasEnabled || property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                        throw new InvalidDataException("A compiled RadioButton permits one optional Boolean is-enabled property.");
                    hasEnabled = true;
                    break;
                case "is-tab-stop":
                    if (hasTabStop || property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                        throw new InvalidDataException("A compiled RadioButton permits one optional Boolean is-tab-stop property.");
                    hasTabStop = true;
                    break;
                case "autofocus":
                    if (hasAutofocus || property.Value is not { Kind: CompiledValueKind.String, Value: string marker } ||
                        !string.Equals(marker, "autofocus", StringComparison.Ordinal))
                        throw new InvalidDataException("A compiled RadioButton permits one canonical autofocus marker.");
                    hasAutofocus = true;
                    break;
                default:
                    throw new InvalidDataException($"A compiled RadioButton has unsupported property '{property.Key}'.");
            }
        }
        if (!hasGroup) throw new InvalidDataException("A compiled RadioButton requires group-key.");
    }

    private static void ValidateCheckBoxState(CompiledNodeDefinition node)
    {
        string? mode = node.Properties.FirstOrDefault(property => property.Key == "check-mode")?.Value.Value as string;
        bool hasChecked = node.Properties.Any(property => property.Key == "is-checked");
        if ((mode is "three-state-indeterminate" or "switch-three-state-indeterminate") && hasChecked)
            throw new InvalidDataException("An indeterminate CheckBox cannot also declare is-checked.");
    }

    private static void ValidateExpanderNode(CompiledNodeDefinition node, int index, int rootIndex)
    {
        if (index == rootIndex || node.IsInstanceBoundary || node.Tag is not ("div" or "details") ||
            string.IsNullOrWhiteSpace(node.Id) || node.Events.Count != 0 || node.Content.Any(item => item is not CompiledContent.Node))
            throw new InvalidDataException("A compiled Expander requires a nested div or details with a non-blank id, no instance boundary or events, and node-only content.");

        bool hasCaption = false, hasExpandedState = false;
        foreach (CompiledPropertyValue? property in node.Properties)
        {
            if (property is null)
                throw new InvalidDataException("A compiled Expander property is null.");
            switch (property.Key)
            {
                case "caption":
                    if (property.Value is not { Kind: CompiledValueKind.String, Value: string caption } || !GroupBox.IsValidCompiledCaption(caption))
                        throw new InvalidDataException("A compiled Expander caption must be a valid GroupBox-compatible String.");
                    hasCaption = true;
                    break;
                case "is-expanded":
                    if (property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool })
                        throw new InvalidDataException("A compiled Expander is-expanded property must be Boolean.");
                    hasExpandedState = true;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported compiled Expander property '{property.Key}'.");
            }
        }
        if (node.Tag == "details" && (!hasCaption || !hasExpandedState))
            throw new InvalidDataException("A compiled details Expander requires an explicit caption and initial expanded state.");
    }

    private static void ValidateSplitContainerNode(CompiledUiDescription description, int index, CompiledNodeDefinition node)
    {
        if (index == description.RootNodeIndex || node.IsInstanceBoundary ||
            !string.Equals(node.Tag, "div", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(node.Id) ||
            node.Events.Count != 0 || node.Content.Count != 2 || node.Content.Any(item => item is not CompiledContent.Node))
            throw new InvalidDataException("A compiled SplitContainer requires a nested div with an id, two direct div panes, and no events or instance boundary.");

        var properties = new HashSet<string>(StringComparer.Ordinal);
        foreach (CompiledPropertyValue? property in node.Properties)
        {
            if (property is null || !properties.Add(property.Key))
                throw new InvalidDataException("A compiled SplitContainer has a null or repeated property.");
            switch (property.Key)
            {
                case "orientation":
                    if (property.Value is not { Kind: CompiledValueKind.String, Value: string orientation } || orientation is not ("left-right" or "top-bottom"))
                        throw new InvalidDataException("A compiled SplitContainer orientation must be left-right or top-bottom.");
                    break;
                case "collapsed-pane":
                    if (property.Value is not { Kind: CompiledValueKind.String, Value: string collapsedPane } ||
                        collapsedPane is not ("none" or "first" or "second"))
                        throw new InvalidDataException("A compiled SplitContainer collapsed pane must be none, first or second.");
                    break;
                case "preferred-first-size":
                case "first-pane-minimum":
                case "second-pane-minimum":
                    if (property.Value is not { Kind: CompiledValueKind.Number, Value: double size } || !double.IsFinite(size) || size < 0)
                        throw new InvalidDataException($"A compiled SplitContainer property '{property.Key}' must be a finite non-negative number.");
                    break;
                case "divider-thickness":
                    if (property.Value is not { Kind: CompiledValueKind.Number, Value: double thickness } || !double.IsFinite(thickness) || thickness <= 0)
                        throw new InvalidDataException("A compiled SplitContainer divider thickness must be finite and greater than zero.");
                    break;
                default:
                    throw new InvalidDataException($"Unsupported compiled SplitContainer property '{property.Key}'.");
            }
        }

        foreach (var child in node.Content.Cast<CompiledContent.Node>())
        {
            if (child.Index < 0 || child.Index >= description.Nodes.Count)
                throw new InvalidDataException("A SplitContainer pane child index is out of range.");
            var pane = description.Nodes[child.Index] ?? throw new InvalidDataException("A SplitContainer pane record is null.");
            if (pane.Kind != "element" || !string.Equals(pane.Tag, "div", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A SplitContainer pane must be an ordinary div element.");
        }
    }

    private static void ValidateLinkLabelNode(CompiledNodeDefinition node, int index, int rootIndex)
    {
        if (index == rootIndex || node.IsInstanceBoundary || !string.Equals(node.Tag, "span", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Properties.Count != 1 || node.Events.Count != 1)
            throw new InvalidDataException("A compiled LinkLabel requires a nested span with an id, one valid String text property, no content or instance boundary, and exactly one Click binding.");
        if (node.Properties[0] is not { Key: "text", Value: { Kind: CompiledValueKind.String, Value: string text } } ||
            !LinkLabel.IsValidText(text) || node.Events[0] is not { EventKey: "Click" })
            throw new InvalidDataException("A compiled LinkLabel requires a nested span with an id, one valid String text property, no content or instance boundary, and exactly one Click binding.");
    }

    private static void ValidateColourFieldNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            !string.Equals(node.Tag, "div", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(node.Id) ||
            node.Content.Count != 0 || node.Events.Count != 0 || node.Properties.Count > 1)
            throw new InvalidDataException("A compiled ColourField requires a nested div with an id, optional valid String text, no content or events, and no instance boundary or direct TabView page placement.");
        if (node.Properties.Count == 1 &&
            (node.Properties[0] is not { Key: "text", Value: { Kind: CompiledValueKind.String, Value: string text } } ||
                !CompiledUiRegistry.IsValidTextBoxText(text)))
            throw new InvalidDataException("A compiled ColourField text property must be a valid single-line TextBox String.");
    }

    private static HashSet<int> CollectDirectTabViewPages(CompiledUiDescription description)
    {
        var pages = new HashSet<int>();
        foreach (var parent in description.Nodes)
        {
            if (parent?.Kind != "tabview") continue;
            foreach (var item in parent.Content)
                if (item is CompiledContent.Node child && (uint)child.Index < (uint)description.Nodes.Count)
                    pages.Add(child.Index);
        }
        return pages;
    }

    private static void ValidateTimePickerNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            node.Tag != "div" || string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0 ||
            !TryReadTimePicker(node, out _, out _, out _, out _))
            throw new InvalidDataException("A compiled TimePicker requires a nested div with a non-blank id, a canonical selected-time String, and optional masked mode and seconds/minutes precision, with no content, events, instance boundary, or direct TabView page placement.");
    }

    internal static bool TryReadTimePicker(CompiledNodeDefinition node, out TimeOnly selectedTime,
        out bool masked, out TimePickerPrecision precision, out bool precisionAuthored)
    {
        selectedTime = default;
        masked = false;
        precision = TimePickerPrecision.Seconds;
        precisionAuthored = false;
        if (node.Properties.Count is < 1 or > 3 ||
            node.Properties.Select(property => property.Key).Distinct(StringComparer.Ordinal).Count() != node.Properties.Count)
            return false;

        CompiledPropertyValue? selectedProperty = node.Properties.FirstOrDefault(property => property.Key == "selected-time");
        if (selectedProperty is not { Value: { Kind: CompiledValueKind.String, Value: string time } } ||
            !TryParseCanonicalTime(time, out selectedTime)) return false;

        foreach (CompiledPropertyValue property in node.Properties)
        {
            if (property.Key == "selected-time") continue;
            if (property is { Key: "picker-mode", Value: { Kind: CompiledValueKind.String, Value: "masked" } })
            {
                masked = true;
                continue;
            }
            if (property is { Key: "time-precision", Value: { Kind: CompiledValueKind.String, Value: "minutes" } })
            {
                precisionAuthored = true;
                precision = TimePickerPrecision.Minutes;
                continue;
            }
            if (property is { Key: "time-precision", Value: { Kind: CompiledValueKind.String, Value: "seconds" } })
            {
                precisionAuthored = true;
                continue;
            }
            return false;
        }

        return precision != TimePickerPrecision.Minutes || selectedTime.Second == 0;
    }

    private static void ValidateColourPickerNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            node.Tag != "div" || string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0 ||
            node.Properties.Count != 1 ||
            node.Properties[0] is not { Key: "selected-colour", Value: { Kind: CompiledValueKind.RgbColor, Value: RgbColor _ } })
            throw new InvalidDataException("A compiled ColourPicker requires a nested div with a non-blank id, one selected-colour RgbColor property, and no content, events, instance boundary, or direct TabView page placement.");
    }

    private static void ValidateDatePickerNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            node.Tag != "div" || string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0 ||
            !HasOnlySelectedValueAndOptionalMask(node, "selected-date", out string date) ||
            !TryParseCanonicalDate(date, out _))
            throw new InvalidDataException("A compiled DatePicker requires a nested div with a non-blank id, one canonical selected-date String, and at most data-gubb-picker-mode=masked, with no content, events, instance boundary, or direct TabView page placement.");
    }

    internal static bool HasOnlySelectedValueAndOptionalMask(CompiledNodeDefinition node, string selectedKey, out string selected)
    {
        selected = string.Empty;
        if (node.Properties.Count is < 1 or > 2) return false;
        CompiledPropertyValue? selectedProperty = node.Properties.FirstOrDefault(property => property.Key == selectedKey);
        if (selectedProperty is not { Value: { Kind: CompiledValueKind.String, Value: string value } }) return false;
        if (node.Properties.Any(property => property.Key != selectedKey &&
                property is not { Key: "picker-mode", Value: { Kind: CompiledValueKind.String, Value: "masked" } })) return false;
        if (node.Properties.Count == 2 && !node.Properties.Any(property => property.Key == "picker-mode")) return false;
        selected = value;
        return true;
    }

    private static void ValidateCalendarNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            node.Tag != "div" || string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0 || node.Properties.Count != 1 ||
            node.Properties[0] is not { Key: "model", Value: { Kind: CompiledValueKind.String, Value: string json } } ||
            !CalendarCompiledModel.IsValidJson(json))
            throw new InvalidDataException("A compiled Calendar requires a nested div with a non-blank id, one valid model String, and no content, events, instance boundary, or direct TabView page placement.");
    }

    private static void ValidateImageNode(CompiledNodeDefinition node, bool isRootOrDirectTabViewPage)
    {
        if (isRootOrDirectTabViewPage || node.IsInstanceBoundary ||
            node.Tag != "img" || string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count != 0 ||
            node.Properties.Count != 1 ||
            node.Properties[0] is not { Key: "png-base64", Value: { Kind: CompiledValueKind.String, Value: string payload } } ||
            !CanonicalPngPayload.IsValid(payload))
            throw new InvalidDataException("A compiled Image requires a nested img with a non-blank id, one valid png-base64 String, and no content, events, instance boundary, or direct TabView page placement.");
    }

    private static void ValidateIconNode(CompiledNodeDefinition node, CompiledPropertyValue iconProperty,
        HashSet<string> propertyKeys)
    {
        bool svg = iconProperty.Key == "icon-svg";
        bool button = node.Kind == "button" && string.Equals(node.Tag, "button", StringComparison.Ordinal) && !propertyKeys.Contains("authored-menu");
        bool label = node.Kind == "label" && string.Equals(node.Tag, "label", StringComparison.Ordinal);
        if (!button && !label)
            throw new InvalidDataException("Icon images are supported only on an ordinary Button or Label element.");
        if (iconProperty.Value is not { Kind: CompiledValueKind.String, Value: string payload })
            throw new InvalidDataException($"A compiled icon-{(svg ? "svg" : "png")} must be one canonical image String.");
        if (node.Content.Count != 1 || node.Content[0] is not CompiledContent.Text { Value: string caption } ||
            string.IsNullOrWhiteSpace(caption) || !CompiledUiRegistry.IsValidTextBoxText(caption))
            throw new InvalidDataException("A compiled Button or Label with an icon requires one non-blank plain-text caption and no child records.");
        try
        {
            if (svg) _ = CanonicalSvgPayload.DecodeImage(payload);
            else _ = CanonicalPngPayload.DecodeImage(payload);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { throw new InvalidDataException($"The compiled icon-{(svg ? "svg" : "png")} is not supported.", error); }
    }

    private static void ValidateNumericUpDownNode(CompiledNodeDefinition node, int index, int rootIndex)
    {
        string[] decimalNames = ["value", "minimum", "maximum", "increment"];
        string[] booleanNames = ["is-enabled", "is-tab-stop"];
        if (index == rootIndex || node.IsInstanceBoundary || !string.Equals(node.Tag, "div", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(node.Id) || node.Content.Count != 0 || node.Events.Count > 1 ||
            node.Events.Any(binding => binding is null || !string.Equals(binding.EventKey, "ValueChanged", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(binding.HandlerKey)) ||
            node.Properties.Count < decimalNames.Length || node.Properties.Count > decimalNames.Length + booleanNames.Length ||
            decimalNames.Any(name => node.Properties.Count(property => property?.Key == name) != 1) ||
            booleanNames.Any(name => node.Properties.Count(property => property?.Key == name) > 1) ||
            node.Properties.Any(property => property is null ||
                decimalNames.Contains(property.Key, StringComparer.Ordinal) && property.Value is not { Kind: CompiledValueKind.Decimal, Value: decimal } ||
                booleanNames.Contains(property.Key, StringComparer.Ordinal) && property.Value is not { Kind: CompiledValueKind.Boolean, Value: bool } ||
                !decimalNames.Contains(property.Key, StringComparer.Ordinal) && !booleanNames.Contains(property.Key, StringComparer.Ordinal)))
            throw new InvalidDataException("A compiled NumericUpDown requires four decimal properties, at most one of each supported Boolean property, zero or one ValueChanged binding with a non-blank handler key, and no content or instance boundary.");

        decimal value = (decimal)node.Properties.Single(property => property.Key == "value").Value.Value!;
        decimal minimum = (decimal)node.Properties.Single(property => property.Key == "minimum").Value.Value!;
        decimal maximum = (decimal)node.Properties.Single(property => property.Key == "maximum").Value.Value!;
        decimal increment = (decimal)node.Properties.Single(property => property.Key == "increment").Value.Value!;
        if (minimum > maximum || value < minimum || value > maximum || increment <= 0)
            throw new InvalidDataException("A compiled NumericUpDown tuple must have ordered bounds, an in-range value, and a positive increment.");
    }

    private static void ValidateStyleValue(CompiledStyleValue declaration, CompiledUiRegistry registry)
    {
        if (!Enum.IsDefined(declaration.Keyword)) throw new InvalidDataException("A style declaration has an unknown keyword.");
        if (!Enum.IsDefined(declaration.DeclarationKind)) throw new InvalidDataException("A style declaration has an unknown compiled case.");
        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.Typed)
        {
            if (!registry.Styles.TryGetValue(declaration.Key, out var definition)) throw new InvalidDataException($"Unknown style property '{declaration.Key}'.");
            if (declaration.Keyword == StyleKeyword.Value) ValidateValue(declaration.Value, definition.Kind);
            else if (declaration.Keyword != StyleKeyword.Initial && declaration.Keyword != StyleKeyword.Inherit && declaration.Keyword != StyleKeyword.Unset)
                throw new InvalidDataException("A style declaration has an unsupported keyword.");
            _ = definition.MakeDeclaration(declaration.Keyword, declaration.Value, declaration.Important);
            return;
        }
        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.TypedSpacing)
        {
            if (!registry.Styles.TryGetValue(declaration.Key, out var definition) ||
                definition.Property is not StyleProperty<double> property || !LayoutProperties.IsSpacingProperty(property) ||
                declaration.Keyword != StyleKeyword.Value || declaration.Value.Kind != CompiledValueKind.LayoutLength)
                throw new InvalidDataException($"A compiled spacing value for '{declaration.Key}' is invalid.");
            ValidateValue(declaration.Value, CompiledValueKind.LayoutLength, LayoutProperties.IsMarginProperty(property));
            if (declaration.Value.Value is not LayoutLength length || !LayoutProperties.IsValidSpacingValue(property, length))
                throw new InvalidDataException($"A compiled spacing value for '{declaration.Key}' is invalid.");
            return;
        }
        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.CustomProperty)
        {
            if (!Gubb.Styling.CssAuthoredTokens.IsCustomPropertyName(declaration.Key)) throw new InvalidDataException("A custom property has an invalid case-sensitive name.");
        }
        else if (declaration.DeclarationKind == CompiledStyleDeclarationKind.DeferredLonghand)
        {
            if (declaration.Keyword != StyleKeyword.Value)
                throw new InvalidDataException("A deferred declaration has an unsupported keyword.");
            (CompiledValueKind Kind, Type ValueType)? expected = declaration.Key switch
            {
                "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or
                "-gubb-checkbox-focus-fallback-color" or "-gubb-radiobutton-focus-fallback-color" or
                "-gubb-toggle-checked-dark-mark-ink" or "-gubb-toggle-checked-light-mark-ink" or
                "-gubb-text-editor-frame-color" or "-gubb-text-editor-focus-frame-color" or
                "-gubb-text-editor-selection-background-color" or "-gubb-splitter-grip-ink" or
                "-gubb-bar-chart-axis-ink" => (CompiledValueKind.RgbColor, typeof(RgbColor)),
                "-gubb-text-box-frame-color" or "-gubb-text-box-focus-frame-color" => (CompiledValueKind.RgbColor, typeof(RgbColor)),
                "-gubb-control-focus-mark-color" or "-gubb-progress-fill-color" or
                "-gubb-text-editor-far-edge-color" or "-gubb-text-editor-caret-color" or
                "-gubb-text-editor-placeholder-color" or "-gubb-text-editor-selection-color" or
                "-gubb-bar-chart-label-ink" or "-gubb-bar-chart-series-ink" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
                "-gubb-text-editor-highlight-comment-color" or "-gubb-text-editor-highlight-string-color" or
                "-gubb-text-editor-highlight-keyword-color" or "-gubb-text-editor-highlight-number-color" or
                "-gubb-text-editor-highlight-tag-color" or "-gubb-text-editor-highlight-entity-color" or
                "-gubb-text-editor-highlight-property-color" or "-gubb-text-editor-highlight-length-color" or
                "-gubb-text-editor-highlight-punctuation-color" or "-gubb-text-editor-highlight-attribute-color" or
                "-gubb-text-editor-highlight-value-color" =>
                    (CompiledValueKind.NullableRgbColor, typeof(TextEditorHighlightRoleColour)),
                "-gubb-file-chooser-row-far-edge-color" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
                "-gubb-tree-view-branch-line-color" or "-gubb-tree-view-branch-halo-color" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
                "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or
                "-gubb-choice-mark-color" or "-gubb-menu-check-color" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
                "color" => (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor)),
                "background-color" => (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor?)),
                "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color" =>
                    (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor?)),
                "gap" or "row-gap" or "column-gap" or "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
                "margin-left" or "margin-right" or "margin-top" or "margin-bottom" or
                "flex-grow" or "flex-shrink" or "border-radius" or "border-top-left-radius" or "border-top-right-radius" or
                "border-bottom-right-radius" or "border-bottom-left-radius" or "font-size" or "outline-offset" or
                "-gubb-toggle-checked-mark-height" or "-gubb-link-label-idle-underline-thickness" or
                "-gubb-link-label-pressed-underline-thickness" or "-gubb-icon-slot-width" or "-gubb-icon-slot-height" or
                "-gubb-toggle-pressed-mark-factor" =>
                    (CompiledValueKind.Number, typeof(double)),
                "-gubb-choice-marker-size" or "-gubb-choice-marker-inset" or "-gubb-choice-marker-edge" or
                "-gubb-checkbox-mark-extent" or "-gubb-checkbox-marker-radius" or "-gubb-checkbox-focus-edge" or "-gubb-radiobutton-mark-extent" or
                "-gubb-radiobutton-focus-inset" or "-gubb-radiobutton-focus-edge" or
                "-gubb-toggle-pressed-strip-thickness" or "-gubb-toggle-focus-inset" or "-gubb-toggle-focus-edge" or
                "-gubb-link-focus-inset" or "-gubb-link-focus-edge" or "-gubb-dropdown-arrow-width" or
                "-gubb-dropdown-text-leading-inset" or "-gubb-dropdown-text-trailing-reserve" or
                "-gubb-slider-thumb-size" or "-gubb-slider-track-thickness" or "-gubb-slider-focus-edge" =>
                    (CompiledValueKind.Number, typeof(double)),
                "-gubb-text-editor-frame-width-px" or "-gubb-text-editor-caret-width-px" or
                "-gubb-text-box-frame-width-px" or "-gubb-text-box-text-inset-px" =>
                    (CompiledValueKind.Number, typeof(double)),
                "-gubb-tree-view-branch-line-width" or "-gubb-tree-view-branch-halo-extra-width" or
                "-gubb-listview-cell-inset-left" or "-gubb-listview-cell-inset-right" or
                "-gubb-listview-cell-inset-top" or "-gubb-listview-cell-inset-bottom" or
                "-gubb-listbox-row-icon-leading" or "-gubb-listbox-row-icon-size" or "-gubb-listbox-row-text-offset" or
                "-gubb-scrollbar-min-thumb-length-px" or "-gubb-text-editor-scrollbar-gutter-width-px" or
                "-gubb-text-editor-scrollbar-separator-width-px" or "-gubb-splitter-grip-mark-length" or
                "-gubb-splitter-grip-mark-thickness" or "-gubb-splitter-grip-mark-gap" or
                "-gubb-bar-chart-axis-thickness-px" or "-gubb-bar-chart-value-band-px" or
                "-gubb-bar-chart-label-band-px" or "-gubb-bar-chart-band-gap-px" or
                "-gubb-bar-chart-bar-inset-px" =>
                    (CompiledValueKind.Number, typeof(double)),
                "-gubb-splitter-grip-visible" => (CompiledValueKind.Boolean, typeof(bool)),
                "font-weight" => (CompiledValueKind.String, typeof(FontWeight)),
                "line-height" => (CompiledValueKind.String, typeof(LineHeight)),
                "letter-spacing" => (CompiledValueKind.String, typeof(double?)),
                "font-family" => (CompiledValueKind.String, typeof(string)),
                "text-align" => (CompiledValueKind.String, typeof(TextAlignment)),
                "overflow-wrap" => (CompiledValueKind.String, typeof(OverflowWrapMode)),
                "object-fit" => (CompiledValueKind.String, typeof(ImageFit)),
                "white-space" => (CompiledValueKind.String, typeof(WhiteSpaceMode)),
                "text-overflow" => (CompiledValueKind.String, typeof(TextOverflowMode)),
                "visibility" => (CompiledValueKind.String, typeof(VisibilityMode)),
                "aspect-ratio" => (CompiledValueKind.String, typeof(double?)),
                "appearance" => (CompiledValueKind.String, typeof(ControlAppearance)),
                "box-shadow" => (CompiledValueKind.String, typeof(BoxShadow?)),
                "outline" => (CompiledValueKind.String, typeof(OutlineStyle?)),
                "position" => (CompiledValueKind.String, typeof(PositionMode)),
                "order" => (CompiledValueKind.String, typeof(int)),
                "z-index" => (CompiledValueKind.String, typeof(int?)),
                "top" or "right" or "bottom" or "left" => (CompiledValueKind.String, typeof(LayoutInset)),
                "display" => (CompiledValueKind.String, typeof(LayoutDisplay)),
                "container-type" => (CompiledValueKind.String, typeof(LayoutContainerType)),
                "table-layout" => (CompiledValueKind.String, typeof(TableLayoutMode)),
                "border-collapse" => (CompiledValueKind.String, typeof(TableBorderCollapse)),
                "border-spacing" => (CompiledValueKind.String, typeof(TableBorderSpacing)),
                "vertical-align" => (CompiledValueKind.String, typeof(TableVerticalAlign)),
                "grid-template-columns" => (CompiledValueKind.String, typeof(GridTrackList)),
                "grid-column-start" => (CompiledValueKind.String, typeof(GridPlacement)),
                "grid-column-end" => (CompiledValueKind.String, typeof(GridPlacement)),
                "justify-items" => (CompiledValueKind.String, typeof(GridJustifyItems)),
                "justify-self" => (CompiledValueKind.String, typeof(GridJustifySelf)),
                "list-style-type" => (CompiledValueKind.String, typeof(ListStyleType)),
                "overflow-y" => (CompiledValueKind.String, typeof(OverflowMode)),
                "overflow-x" => (CompiledValueKind.String, typeof(OverflowMode)),
                "box-sizing" => (CompiledValueKind.String, typeof(LayoutBoxSizing)),
                "align-items" => (CompiledValueKind.String, typeof(FlexAlignItems)),
                "align-self" => (CompiledValueKind.String, typeof(FlexAlignSelf)),
                "flex-direction" => (CompiledValueKind.String, typeof(FlexDirection)),
                "flex-wrap" => (CompiledValueKind.String, typeof(FlexWrap)),
                "justify-content" => (CompiledValueKind.String, typeof(FlexJustifyContent)),
                "align-content" => (CompiledValueKind.String, typeof(FlexAlignContent)),
                "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" => (CompiledValueKind.String, typeof(LayoutBorderStyle)),
                "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height" or "flex-basis" or
                "-gubb-data-grid-row-height" or "-gubb-data-grid-header-height" or "-gubb-data-grid-scrollbar-thickness" or
                "-gubb-data-grid-baseline-rows-viewport-height" or "-gubb-data-grid-validation-band-height" or
                "border-left-width" or "border-right-width" or "border-top-width" or "border-bottom-width" =>
                    (CompiledValueKind.LayoutLength, typeof(LayoutLength)),
                _ => null
            };
            if (expected is not { } supported)
                throw new InvalidDataException("A deferred declaration has an unsupported property or keyword.");
            if (!registry.Styles.TryGetValue(declaration.Key, out var deferredDefinition) ||
                deferredDefinition.Kind != supported.Kind || deferredDefinition.ValueType != supported.ValueType)
                throw new InvalidDataException($"Deferred CSS property '{declaration.Key}' is not registered with its required value kind.");
        }
        else if (declaration.DeclarationKind == CompiledStyleDeclarationKind.DeferredShorthand)
        {
            if (declaration.Keyword != StyleKeyword.Value)
                throw new InvalidDataException("A deferred shorthand must retain a source value.");
            foreach (string target in Gubb.Styling.CssSelectedValueParser.ShorthandTargets(declaration.Key))
            {
                (CompiledValueKind Kind, Type ValueType) expected = target switch
                {
                    "border-top-left-radius" or "border-top-right-radius" or "border-bottom-right-radius" or "border-bottom-left-radius" => (CompiledValueKind.Number, typeof(double)),
                    "row-gap" or "column-gap" or "padding-top" or "padding-right" or "padding-bottom" or "padding-left" or
                    "margin-top" or "margin-right" or "margin-bottom" or "margin-left" or "flex-grow" or "flex-shrink" => (CompiledValueKind.Number, typeof(double)),
                    "border-top-width" or "border-right-width" or "border-bottom-width" or "border-left-width" or "flex-basis" => (CompiledValueKind.LayoutLength, typeof(LayoutLength)),
                    "border-top-style" or "border-right-style" or "border-bottom-style" or "border-left-style" => (CompiledValueKind.String, typeof(LayoutBorderStyle)),
                    "border-top-color" or "border-right-color" or "border-bottom-color" or "border-left-color" => (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor?)),
                    "flex-direction" => (CompiledValueKind.String, typeof(FlexDirection)),
                    "flex-wrap" => (CompiledValueKind.String, typeof(FlexWrap)),
                    "overflow-x" or "overflow-y" => (CompiledValueKind.String, typeof(OverflowMode)),
                    "grid-column-start" or "grid-column-end" => (CompiledValueKind.String, typeof(GridPlacement)),
                    "background-color" => (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor?)),
                    "background-image" => (CompiledValueKind.String, typeof(CssGradient)),
                    "top" or "right" or "bottom" or "left" => (CompiledValueKind.String, typeof(LayoutInset)),
                    _ => throw new InvalidDataException($"Deferred CSS shorthand target '{target}' is unsupported.")
                };
                if (!registry.Styles.TryGetValue(target, out var style) || style.Kind != expected.Kind || style.ValueType != expected.ValueType)
                    throw new InvalidDataException($"Deferred CSS shorthand target '{target}' is not registered with its required value kind.");
            }
        }
        if (declaration.Keyword == StyleKeyword.Value)
        {
            if (declaration.Value.Kind != CompiledValueKind.String || declaration.Value.Value is not string text)
                throw new InvalidDataException("An authored CSS declaration must retain its source value as a string.");
            if (text.Length > 4_096) throw new InvalidDataException("An authored CSS declaration exceeds 4,096 UTF-16 characters.");
            try
            {
                var tokens = Gubb.Styling.CssAuthoredTokens.Create(text);
                Gubb.Styling.CssAuthoredTokens.ValidateVarFunctions(tokens);
                if (declaration.DeclarationKind == CompiledStyleDeclarationKind.CustomProperty)
                {
                    var classification = Gubb.Styling.CssSelectedValueParser.ClassifyCssWideKeyword(text);
                    if (classification is Gubb.Styling.CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert or
                        Gubb.Styling.CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer)
                        throw new InvalidDataException("Custom property 'revert' and 'revert-layer' values are unsupported.");
                    StyleKeyword expected = Gubb.Styling.CssSelectedValueParser.TryGetStyleKeyword(classification, out StyleKeyword keyword)
                        ? keyword : StyleKeyword.Value;
                    if (expected != declaration.Keyword) throw new InvalidDataException("A custom CSS-wide keyword has an inconsistent compiled tag.");
                }
            }
            catch (FormatException error) { throw new InvalidDataException("An authored CSS declaration has invalid token framing or exceeds its limits.", error); }
        }
        else if (declaration.DeclarationKind == CompiledStyleDeclarationKind.DeferredLonghand ||
            declaration.Keyword != StyleKeyword.Initial && declaration.Keyword != StyleKeyword.Inherit && declaration.Keyword != StyleKeyword.Unset)
            throw new InvalidDataException("A style declaration has an unsupported keyword.");
    }

    private static void ValidateValue(CompiledValue value, CompiledValueKind expected, bool allowNegativeLayoutLength = false)
    {
        if (value.Kind != expected) throw new InvalidDataException($"A value has kind {value.Kind}; expected {expected}.");
        switch (expected)
        {
            case CompiledValueKind.String when value.Value is string text:
                if (StrictUtf8.GetByteCount(text) > MaximumStringBytes) throw new InvalidDataException("A string value exceeds the byte limit."); break;
            case CompiledValueKind.Boolean when value.Value is bool: break;
            case CompiledValueKind.Number when value.Value is double number && double.IsFinite(number): break;
            case CompiledValueKind.Decimal when value.Value is decimal: break;
            case CompiledValueKind.RgbColor when value.Value is RgbColor: break;
            case CompiledValueKind.NullableRgbColor when value.Value is null or RgbColor: break;
            case CompiledValueKind.NullableRgbaColor when value.Value is null or RgbaColor: break;
            case CompiledValueKind.LayoutLength when value.Value is LayoutLength length && Enum.IsDefined(length.Kind) &&
                (length.Kind is LayoutLengthKind.Auto or LayoutLengthKind.MinContent or LayoutLengthKind.MaxContent or LayoutLengthKind.None ||
                 length.Kind == LayoutLengthKind.Calculated && length.IsValidCalculated &&
                    (!allowNegativeLayoutLength || !length.HasPercentageTerm) ||
                 double.IsFinite(length.Value) && (allowNegativeLayoutLength || length.Value >= 0)): break;
            default: throw new InvalidDataException("A compiled value payload does not match its declared type.");
        }
    }

    private static void WriteStyleValue(Stream stream, StringTable strings, CompiledUiRegistry registry, CompiledStyleValue declaration)
    {
        WriteIndex(stream, strings, declaration.Key); stream.WriteByte((byte)declaration.DeclarationKind);
        stream.WriteByte((byte)declaration.Keyword); stream.WriteByte(declaration.Important ? (byte)1 : (byte)0);
        if (declaration.Keyword == StyleKeyword.Value)
        {
            if (declaration.DeclarationKind == CompiledStyleDeclarationKind.Typed)
                WriteValue(stream, strings, registry.Styles[declaration.Key].Kind, declaration.Value);
            else if (declaration.DeclarationKind == CompiledStyleDeclarationKind.TypedSpacing)
                WriteValue(stream, strings, CompiledValueKind.LayoutLength, declaration.Value,
                    LayoutProperties.IsMarginProperty(registry.Styles[declaration.Key].Property));
            else WriteIndex(stream, strings, (string)declaration.Value.Value!);
        }
    }
    private static CompiledStyleValue ReadStyleValue(Stream stream, string[] strings, CompiledUiRegistry registry)
    {
        var key = GetString(strings, ReadIndex(stream));
        var kind = (CompiledStyleDeclarationKind)ReadByte(stream);
        if (!Enum.IsDefined(kind)) throw new InvalidDataException("Unknown compiled style declaration case.");
        var keyword = (StyleKeyword)ReadByte(stream); var important = ReadByte(stream) switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid important flag.") };
        CompiledValue value = default;
        if (keyword == StyleKeyword.Value)
        {
            if (kind == CompiledStyleDeclarationKind.Typed)
            {
                if (!registry.Styles.TryGetValue(key, out var definition)) throw new InvalidDataException($"Unknown style property '{key}'.");
                value = ReadValue(stream, strings, definition.Kind);
            }
            else if (kind == CompiledStyleDeclarationKind.TypedSpacing)
            {
                if (!registry.Styles.TryGetValue(key, out var definition) || definition.Property is not StyleProperty<double> property ||
                    !LayoutProperties.IsSpacingProperty(property))
                    throw new InvalidDataException($"Unknown compiled spacing property '{key}'.");
                value = ReadValue(stream, strings, CompiledValueKind.LayoutLength, LayoutProperties.IsMarginProperty(property));
            }
            else value = CompiledValue.From(GetString(strings, ReadIndex(stream)));
        }
        return new(key, keyword, value, important, kind);
    }

    private static void WriteValue(Stream stream, StringTable strings, CompiledValueKind kind, CompiledValue value,
        bool allowNegativeLayoutLength = false)
    {
        ValidateValue(value, kind, allowNegativeLayoutLength);
        switch (kind)
        {
            case CompiledValueKind.String: WriteIndex(stream, strings, (string)value.Value!); break;
            case CompiledValueKind.Boolean: stream.WriteByte((bool)value.Value! ? (byte)1 : (byte)0); break;
            case CompiledValueKind.Number: WriteInt64(stream, BitConverter.DoubleToInt64Bits((double)value.Value!)); break;
            case CompiledValueKind.Decimal:
                foreach (int part in decimal.GetBits((decimal)value.Value!)) WriteInt32(stream, part);
                break;
            case CompiledValueKind.RgbColor: WriteColor(stream, (RgbColor)value.Value!); break;
            case CompiledValueKind.NullableRgbColor:
                stream.WriteByte(value.Value is null ? (byte)0 : (byte)1); if (value.Value is RgbColor color) WriteColor(stream, color); break;
            case CompiledValueKind.NullableRgbaColor:
                stream.WriteByte(value.Value is null ? (byte)0 : (byte)1); if (value.Value is RgbaColor rgba) WriteColor(stream, rgba); break;
            case CompiledValueKind.LayoutLength:
                WriteLayoutLength(stream, (LayoutLength)value.Value!, 0);
                break;
            default: throw new InvalidDataException("Unknown compiled value kind.");
        }
    }

    private static void WriteLayoutLength(Stream stream, LayoutLength length, int depth)
    {
        if (depth > LengthCalculation.MaximumDepth || !length.IsValidCalculated)
            throw new InvalidDataException("A calculated layout length exceeds its limits.");

        switch (length.Kind)
        {
            case LayoutLengthKind.Auto: stream.WriteByte(0); break;
            case LayoutLengthKind.Pixels: stream.WriteByte(1); WriteInt64(stream, BitConverter.DoubleToInt64Bits(length.Value)); break;
            case LayoutLengthKind.Percentage: stream.WriteByte(2); WriteInt64(stream, BitConverter.DoubleToInt64Bits(length.Value)); break;
            case LayoutLengthKind.MinContent: stream.WriteByte(3); break;
            case LayoutLengthKind.MaxContent: stream.WriteByte(4); break;
            case LayoutLengthKind.None: stream.WriteByte(5); break;
            case LayoutLengthKind.Em: stream.WriteByte(6); WriteInt64(stream, BitConverter.DoubleToInt64Bits(length.Value)); break;
            case LayoutLengthKind.Rem: stream.WriteByte(7); WriteInt64(stream, BitConverter.DoubleToInt64Bits(length.Value)); break;
            case LayoutLengthKind.Calculated:
                var calculation = length.Calculation!;
                stream.WriteByte(8);
                stream.WriteByte((byte)calculation.Operation);
                if (calculation.Operation == LayoutLengthOperation.Linear)
                {
                    WriteInt64(stream, BitConverter.DoubleToInt64Bits(calculation.Pixels));
                    WriteInt64(stream, BitConverter.DoubleToInt64Bits(calculation.Percentage));
                    WriteInt64(stream, BitConverter.DoubleToInt64Bits(calculation.Em));
                    WriteInt64(stream, BitConverter.DoubleToInt64Bits(calculation.Rem));
                    break;
                }

                if (calculation.Operation == LayoutLengthOperation.Scale)
                    WriteInt64(stream, BitConverter.DoubleToInt64Bits(calculation.Scale));
                WriteCount(stream, calculation.Values.Count, LengthCalculation.MaximumNodes);
                foreach (LayoutLength operand in calculation.Values)
                    WriteLayoutLength(stream, operand, depth + 1);
                break;
            default: throw new InvalidDataException("Unknown layout length kind.");
        }
    }

    private static CompiledValue ReadValue(Stream stream, string[] strings, CompiledValueKind kind,
        bool allowNegativeLayoutLength = false, int calculatedDepth = 0) => kind switch
    {
        CompiledValueKind.String => CompiledValue.From(GetString(strings, ReadIndex(stream))),
        CompiledValueKind.Boolean => ReadByte(stream) switch { 0 => CompiledValue.From(false), 1 => CompiledValue.From(true), _ => throw new InvalidDataException("Invalid Boolean value.") },
        CompiledValueKind.Number => CompiledValue.From(BitConverter.Int64BitsToDouble(ReadInt64(stream))),
        CompiledValueKind.Decimal => ReadDecimal(stream),
        CompiledValueKind.RgbColor => CompiledValue.From(ReadColor(stream)),
        CompiledValueKind.NullableRgbColor => ReadByte(stream) switch { 0 => CompiledValue.From((RgbColor?)null), 1 => CompiledValue.From((RgbColor?)ReadColor(stream)), _ => throw new InvalidDataException("Invalid nullable color marker.") },
        CompiledValueKind.NullableRgbaColor => ReadByte(stream) switch { 0 => CompiledValue.From((RgbaColor?)null), 1 => CompiledValue.From((RgbaColor?)ReadRgbaColor(stream)), _ => throw new InvalidDataException("Invalid nullable RGBA color marker.") },
        CompiledValueKind.LayoutLength => ReadByte(stream) switch
        {
            0 => CompiledValue.From(LayoutLength.Auto),
            1 => ReadNumericLength(stream, percentage: false, allowNegative: allowNegativeLayoutLength),
            2 => ReadNumericLength(stream, percentage: true, allowNegative: allowNegativeLayoutLength),
            3 => CompiledValue.From(LayoutLength.MinContent),
            4 => CompiledValue.From(LayoutLength.MaxContent),
            5 => CompiledValue.From(LayoutLength.None),
            6 => ReadNumericLength(stream, percentage: false, em: true, allowNegative: allowNegativeLayoutLength),
            7 => ReadNumericLength(stream, percentage: false, rem: true, allowNegative: allowNegativeLayoutLength),
            8 => ReadCalculatedLength(stream, calculatedDepth),
            _ => throw new InvalidDataException("Invalid layout length marker.")
        },
        _ => throw new InvalidDataException("Unknown compiled value kind.")
    };

    private static CompiledValue ReadCalculatedLength(Stream stream, int depth)
    {
        if (depth > LengthCalculation.MaximumDepth)
            throw new InvalidDataException("A calculated layout length exceeds its expression depth limit.");

        var operation = (LayoutLengthOperation)ReadByte(stream);
        if (!Enum.IsDefined(operation)) throw new InvalidDataException("Invalid calculated layout length operation.");
        if (operation == LayoutLengthOperation.Linear)
        {
            double pixels = ReadFinite(stream);
            double percentage = ReadFinite(stream);
            double em = ReadFinite(stream);
            double rem = ReadFinite(stream);
            int units = (pixels != 0 ? 1 : 0) + (percentage != 0 ? 1 : 0) + (em != 0 ? 1 : 0) + (rem != 0 ? 1 : 0);
            bool signedIntermediate = depth > 0 && units == 1 && (pixels < 0 || percentage < 0 || em < 0 || rem < 0);
            if (units < 2 && !signedIntermediate)
                throw new InvalidDataException("A calculated layout length must contain a mixed-unit value or a signed intermediate term.");
            return CompiledValue.From(LayoutLength.CalculatedLinear(pixels, percentage, em, rem));
        }

        double scale = operation == LayoutLengthOperation.Scale ? ReadFinite(stream) : 0;
        int count = ReadCount(stream, LengthCalculation.MaximumNodes);
        int expected = operation == LayoutLengthOperation.Clamp ? 3 : operation == LayoutLengthOperation.Scale ? 1 : -1;
        if (expected >= 0 && count != expected || operation is LayoutLengthOperation.Min or LayoutLengthOperation.Max && count < 2 ||
            operation is LayoutLengthOperation.Add or LayoutLengthOperation.Subtract && count != 2)
            throw new InvalidDataException("A calculated layout length has the wrong operand count.");

        var values = new LayoutLength[count];
        for (int index = 0; index < count; index++)
        {
            CompiledValue operand = ReadValue(stream, [], CompiledValueKind.LayoutLength, calculatedDepth: depth + 1);
            values[index] = (LayoutLength)operand.Value!;
        }

        try { return CompiledValue.From(LayoutLength.CalculatedValue(operation, values, scale)); }
        catch (ArgumentException error) { throw new InvalidDataException("A calculated layout length is invalid.", error); }
    }

    private static double ReadFinite(Stream stream)
    {
        double value = BitConverter.Int64BitsToDouble(ReadInt64(stream));
        if (!double.IsFinite(value)) throw new InvalidDataException("A calculated layout length must be finite.");
        return value;
    }

    private static CompiledValue ReadDecimal(Stream stream)
    {
        int low, middle, high, flags;
        try { low = ReadInt32(stream); middle = ReadInt32(stream); high = ReadInt32(stream); flags = ReadInt32(stream); }
        catch (EndOfStreamException error) { throw new InvalidDataException("A compiled decimal payload is truncated.", error); }
        int scale = (flags >> 16) & 0xff;
        if ((flags & unchecked((int)0x7f00ffff)) != 0 || scale > 28)
            throw new InvalidDataException("A compiled decimal has invalid reserved flags or scale.");
        try { return CompiledValue.FromDecimal(new decimal(low, middle, high, (flags & int.MinValue) != 0, (byte)scale)); }
        catch (ArgumentException error) { throw new InvalidDataException("A compiled decimal payload is invalid.", error); }
    }

    private static CompiledValue ReadNumericLength(Stream stream, bool percentage, bool em = false, bool rem = false,
        bool allowNegative = false)
    {
        var value = BitConverter.Int64BitsToDouble(ReadInt64(stream));
        if (allowNegative)
        {
            if (!double.IsFinite(value)) throw new InvalidDataException("A spacing length must be finite.");
            if (percentage) throw new InvalidDataException("A spacing length cannot be a percentage.");
            return CompiledValue.From(LayoutLength.Spacing(em ? LayoutLengthKind.Em : rem ? LayoutLengthKind.Rem : LayoutLengthKind.Pixels, value));
        }
        if (!double.IsFinite(value) || value < 0)
            throw new InvalidDataException("A layout length must be finite and non-negative.");
        return CompiledValue.From(percentage ? LayoutLength.Percentage(value) : em ? LayoutLength.Em(value) : rem ? LayoutLength.Rem(value) : LayoutLength.Pixels(value));
    }

    private static double ReadMinimumWidth(Stream stream)
    {
        double value = BitConverter.Int64BitsToDouble(ReadInt64(stream));
        if (!double.IsFinite(value) || value < 0) throw new InvalidDataException("A compiled style minimum width is invalid.");
        return value;
    }

    private static IReadOnlyList<ViewportRange> ReadViewportRanges(Stream stream)
    {
        int count = ReadCount(stream, 16);
        if (count == 0) throw new InvalidDataException("A viewport condition must contain at least one alternative.");
        var ranges = new ViewportRange[count];
        for (int i = 0; i < count; i++)
            try { ranges[i] = new(ReadOptionalBound(stream), ReadOptionalBound(stream), ReadOptionalBound(stream), ReadOptionalBound(stream)); }
            catch (ArgumentException error) { throw new InvalidDataException("A compiled viewport range is invalid.", error); }
        return Array.AsReadOnly(ranges);
    }

    private static ContainerWidthCondition ReadContainerWidthCondition(Stream stream)
    {
        try { return new ContainerWidthCondition(ReadOptionalBound(stream), ReadOptionalBound(stream)); }
        catch (ArgumentException error) { throw new InvalidDataException("A compiled container width condition is invalid.", error); }
    }

    private static double? ReadOptionalBound(Stream stream) => ReadByte(stream) switch
    {
        0 => null,
        1 => ReadMinimumWidth(stream),
        _ => throw new InvalidDataException("Invalid optional viewport bound marker.")
    };

    private static void WriteOptionalBound(Stream stream, double? value)
    {
        stream.WriteByte(value.HasValue ? (byte)1 : (byte)0);
        if (value is double number) WriteInt64(stream, BitConverter.DoubleToInt64Bits(number));
    }

    private static void WriteColor(Stream stream, RgbColor color) { stream.WriteByte(color.R); stream.WriteByte(color.G); stream.WriteByte(color.B); }
    private static RgbColor ReadColor(Stream stream) => new(ReadByte(stream), ReadByte(stream), ReadByte(stream));
    private static void WriteColor(Stream stream, RgbaColor color) { stream.WriteByte(color.R); stream.WriteByte(color.G); stream.WriteByte(color.B); stream.WriteByte(color.A); }
    private static RgbaColor ReadRgbaColor(Stream stream) => new(ReadByte(stream), ReadByte(stream), ReadByte(stream), ReadByte(stream));
    private static void WriteIndex(Stream stream, StringTable strings, string value) => WriteInt32(stream, strings.Index[value]);
    private static void WriteOptionalIndex(Stream stream, StringTable strings, string? value) => WriteInt32(stream, value is null ? -1 : strings.Index[value]);
    private static string GetString(string[] strings, int index) => index >= 0 && index < strings.Length ? strings[index] : throw new InvalidDataException("A string index is out of range.");
    private static string? GetOptionalString(string[] strings, int index) => index == -1 ? null : GetString(strings, index);
    private static int ReadIndex(Stream stream) => ReadInt32(stream) is var index && index >= 0 ? index : throw new InvalidDataException("A required string index is invalid.");
    private static int ReadCount(Stream stream, int maximum = MaximumRecords) { var value = ReadInt32(stream); return value >= 0 && value <= maximum ? value : throw new InvalidDataException("A compiled UI record count is out of range."); }
    private static void WriteCount(Stream stream, int value) { if (value < 0 || value > MaximumRecords) throw new InvalidDataException("A compiled UI record count is out of range."); WriteInt32(stream, value); }
    private static void WriteCount(Stream stream, int value, int maximum) { if (value < 0 || value > maximum) throw new InvalidDataException("A compiled UI record count is out of range."); WriteInt32(stream, value); }
    private static void CheckSize(MemoryStream stream) { if (stream.Length > MaximumFileBytes) throw new InvalidDataException("The compiled UI file exceeds the byte limit."); }
    private static byte ReadByte(Stream stream) { var value = stream.ReadByte(); return value < 0 ? throw new EndOfStreamException("The compiled UI file ended unexpectedly.") : (byte)value; }
    private static ushort ReadUInt16(Stream stream) { Span<byte> bytes = stackalloc byte[2]; ReadExact(stream, bytes); return BinaryPrimitives.ReadUInt16LittleEndian(bytes); }
    private static int ReadInt32(Stream stream) { Span<byte> bytes = stackalloc byte[4]; ReadExact(stream, bytes); return BinaryPrimitives.ReadInt32LittleEndian(bytes); }
    private static long ReadInt64(Stream stream) { Span<byte> bytes = stackalloc byte[8]; ReadExact(stream, bytes); return BinaryPrimitives.ReadInt64LittleEndian(bytes); }
    private static void ReadExact(Stream stream, Span<byte> bytes) { var offset = 0; while (offset < bytes.Length) { var read = stream.Read(bytes[offset..]); if (read == 0) throw new EndOfStreamException("The compiled UI file ended unexpectedly."); offset += read; } }
    private static void WriteUInt16(Stream stream, ushort value) { Span<byte> bytes = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(bytes, value); stream.Write(bytes); }
    private static void WriteInt32(Stream stream, int value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(bytes, value); stream.Write(bytes); }
    private static void WriteInt64(Stream stream, long value) { Span<byte> bytes = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(bytes, value); stream.Write(bytes); }

    private sealed class StringTable
    {
        internal List<string> Values { get; } = []; internal Dictionary<string, int> Index { get; } = new(StringComparer.Ordinal);
        internal void Add(string? value) { if (value is null || Index.ContainsKey(value)) return; if (StrictUtf8.GetByteCount(value) > MaximumStringBytes) throw new InvalidDataException("A compiled UI string exceeds the byte limit."); Index.Add(value, Values.Count); Values.Add(value); }
        internal static StringTable Create(CompiledUiDescription description)
        {
            var table = new StringTable();
            foreach (var node in description.Nodes)
            {
                table.Add(node.Kind); table.Add(node.Id); table.Add(node.Tag);
                foreach (var value in node.Classes) table.Add(value);
                foreach (var property in node.Properties) { table.Add(property.Key); table.Add(property.Value.Value as string); }
                foreach (var style in node.InlineStyle) { table.Add(style.Key); table.Add(style.Value.Value as string); }
                foreach (var item in node.Content) if (item is CompiledContent.Text text) table.Add(text.Value);
                foreach (var binding in node.Events) { table.Add(binding.EventKey); table.Add(binding.HandlerKey); }
            }
            foreach (var rule in description.Rules)
            {
                table.Add(rule.DiagnosticSelectorText ?? rule.Selector.SourceText);
                foreach (var branch in rule.Selector.ExportCompiledParts()) foreach (var part in branch) foreach (var test in part.Tests) table.Add(test.Value);
                foreach (var declaration in rule.Declarations) { table.Add(declaration.Key); table.Add(declaration.Value.Value as string); }
            }
            foreach (var node in description.Nodes) foreach (var declaration in node.InlineStyle) { table.Add(declaration.Key); table.Add(declaration.Value.Value as string); }
            if (description.SourceMap is not null) foreach (var location in description.SourceMap.Locations) table.Add(location.File);
            if (table.Values.Count > MaximumRecords) throw new InvalidDataException("The compiled UI has too many strings.");
            return table;
        }
    }
}
