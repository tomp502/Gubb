using System.Text;
using System.Text.Json;
using System.Globalization;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Html;
using Gubb.Designer.CanvasProtocol;

namespace Gubb.Designer;

/// <summary>Small source-preserving edits for the authored shapes exposed by the Designer.</summary>
internal static partial class DesignerSourceEdits
{
    private static readonly (string Kind, string EventName, string AttributeName)[] VisualStudioAuthoredEvents =
    [
        ("button", "Click", "on-click"),
        ("splitbutton", "Click", "on-click"),
        ("linklabel", "Click", "on-click"),
        ("textbox", "TextChanged", "on-text-changed"),
        ("textarea", "TextChanged", "on-text-changed"),
        ("select", "SelectionChanged", "on-selection-changed"),
        ("rangeslider", "SelectionChanged", "on-selection-changed"),
        ("numericupdown", "ValueChanged", "on-value-changed"),
        ("combobox", "ValueChanged", "on-value-changed")
    ];

    internal static IReadOnlyList<string> GetVisualStudioAuthoredEvents(string source,
        CompiledUiDescription description, int nodeIndex)
    {
        ArgumentNullException.ThrowIfNull(description);
        if ((uint)nodeIndex >= (uint)description.Nodes.Count)
            throw new ArgumentOutOfRangeException(nameof(nodeIndex));

        CompiledNodeDefinition node = description.Nodes[nodeIndex];
        if (node.Kind == "button")
        {
            var (_, element) = GetNode(Parse(source), description, nodeIndex);
            if (element.Attributes.ContainsKey("bind-command")) return [];
        }
        return VisualStudioAuthoredEvents
            .Where(item => item.Kind == node.Kind)
            .Select(item => item.EventName)
            .ToArray();
    }

    internal static bool TryGetVisualStudioEventAttribute(string kind, string eventName, out string attributeName)
    {
        foreach (var item in VisualStudioAuthoredEvents)
        {
            if (item.Kind != kind || item.EventName != eventName) continue;
            attributeName = item.AttributeName;
            return true;
        }

        attributeName = string.Empty;
        return false;
    }

    internal static bool SameCompiledNodes(CompiledUiDescription expected, CompiledUiDescription actual)
    {
        if (expected.RootNodeIndex != actual.RootNodeIndex || expected.Nodes.Count != actual.Nodes.Count) return false;
        for (int index = 0; index < expected.Nodes.Count; index++)
        {
            CompiledNodeDefinition left = expected.Nodes[index];
            CompiledNodeDefinition right = actual.Nodes[index];
            if (left.Kind != right.Kind || left.Id != right.Id || left.Tag != right.Tag ||
                left.IsInstanceBoundary != right.IsInstanceBoundary ||
                !left.Classes.SequenceEqual(right.Classes, StringComparer.Ordinal) ||
                !left.Properties.SequenceEqual(right.Properties) || !left.InlineStyle.SequenceEqual(right.InlineStyle) ||
                !left.Content.SequenceEqual(right.Content) || !left.Events.SequenceEqual(right.Events)) return false;
        }
        return true;
    }

    internal static bool InspectorCandidateMatches(CompiledUiDescription original, CompiledUiDescription candidate,
        int index, string source, string id, string classes, string width, string height, string? viewportHeight = null)
    {
        if (original.RootNodeIndex != candidate.RootNodeIndex || original.Nodes.Count != candidate.Nodes.Count ||
            (uint)index >= (uint)candidate.Nodes.Count) return false;
        CompiledNodeDefinition before = original.Nodes[index];
        CompiledNodeDefinition after = candidate.Nodes[index];
        string? expectedId = id.Length == 0 ? null : id;
        if (!string.Equals(after.Id, expectedId, StringComparison.Ordinal) ||
            !string.Equals(ReadAuthoredClassText(source, candidate, index), classes, StringComparison.Ordinal)) return false;
        string[] expectedClasses = classes.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        expectedClasses = expectedClasses.Concat(after.Kind switch
        {
            "slider" => ["gubb-slider"],
            "rangeslider" => ["gubb-slider", "gubb-range-slider"],
            "progress" => ["gubb-progress"],
            "rating" => ["gubb-rating"],
            "splitbutton" => ["gubb-split-button"],
            "scrollbar" => ["gubb-scrollbar"],
            _ => Array.Empty<string>()
        }).Distinct(StringComparer.Ordinal).ToArray();
        var allClasses = DesignerFormCompiler.WrapperClasses(original, index).Union(expectedClasses, StringComparer.Ordinal);
        if (!allClasses.SequenceEqual(after.Classes, StringComparer.Ordinal)) return false;

        foreach ((string property, string requested) in new[] { ("width", width), ("height", height) })
        {
            bool authored = AuthoredInlineIndex(candidate, index, property) is not null;
            if (authored != !string.IsNullOrWhiteSpace(requested)) return false;
        }
        if (!before.InlineStyle.Where(declaration => declaration.Key is not ("width" or "height"))
                .SequenceEqual(after.InlineStyle.Where(declaration => declaration.Key is not ("width" or "height")))) return false;

        IReadOnlyList<CompiledPropertyValue> expectedProperties = before.Properties;
        if (before.Kind == "scrollpanel" && viewportHeight is not null)
        {
            double? requestedViewportHeight = ParseViewportHeightEditorValue(viewportHeight);
            expectedProperties = before.Properties.Where(property => property.Key != "viewport-height").ToList();
            if (requestedViewportHeight is double fixedHeight)
                expectedProperties = expectedProperties.Append(new("viewport-height", CompiledValue.From(fixedHeight))).ToArray();
            if (!SameCompiledProperties(expectedProperties, after.Properties)) return false;
            expectedProperties = after.Properties;
        }
        var expectedNode = new CompiledNodeDefinition(before.Kind, after.Id, before.Tag, after.Classes,
            expectedProperties, after.InlineStyle, before.Content, before.Events, before.IsInstanceBoundary);
        CompiledNodeDefinition[] nodes = original.Nodes.ToArray();
        nodes[index] = expectedNode;
        var expected = new CompiledUiDescription(nodes, original.Rules, original.RootNodeIndex, original.SourceMap);
        return SameCompiledNodes(expected, candidate);
    }

    private static int? AuthoredInlineIndex(CompiledUiDescription form, int index, string property)
    {
        var declarations = form.Nodes[index].InlineStyle;
        var caller = DesignerFormCompiler.CallerInlineIndexes(form, index);
        int? found = null;
        for (int i = 0; i < declarations.Count; i++)
        {
            if (declarations[i].Key != property || caller?.Contains(i) == false)
                continue;
            if (found is not null)
                throw Unsupported("The compiled inline declaration is ambiguous.");
            found = i;
        }
        return found;
    }

    internal static CompiledStyleValue? AuthoredInline(CompiledUiDescription form, int index, string property) =>
        AuthoredInlineIndex(form, index, property) is int position ? form.Nodes[index].InlineStyle[position] : null;

    internal static string InlineDimensionText(CompiledNodeDefinition node, string property) =>
        FormatDimension(node.InlineStyle.FirstOrDefault(value => value.Key == property));

    internal static string InlineDimensionText(CompiledUiDescription form, int index, string property) =>
        FormatDimension(AuthoredInline(form, index, property));

    private static string FormatDimension(CompiledStyleValue? declaration)
    {
        if (declaration is null) return string.Empty;
        string formatted = Program.HtmlSourceWriter.FormatDeclarations([declaration]);
        int separator = formatted.IndexOf(':');
        if (separator < 0) return string.Empty;
        string value = formatted[(separator + 1)..].Trim();
        int important = value.LastIndexOf("!important", StringComparison.OrdinalIgnoreCase);
        return important < 0 ? value : value[..important].TrimEnd();
    }

    internal static string ApplyIdentitySizeFields(string source, CompiledUiDescription model, int index,
        string id, string classes, string width, string height,
        Func<string, CompiledUiDescription> compileAfterIdentity, string? viewportHeight = null)
    {
        ArgumentNullException.ThrowIfNull(compileAfterIdentity);
        CompiledNodeDefinition node = model.Nodes[index];
        string existingId = node.Id ?? string.Empty;
        string existingClasses = ReadAuthoredClassText(source, model, index);
        (string Property, CompiledSourceLocation Location)[] existingDimensions = new[] { "width", "height" }
            .Select(property => (Property: property, Index: AuthoredInlineIndex(model, index, property)))
            .Where(item => item.Index.HasValue)
            .Select(item =>
            {
                string property = item.Property;
                int itemIndex = item.Index!.Value;
                CompiledSourceLocation[] locations = model.SourceMap?.Locations.Where(location =>
                    location.Kind == CompiledSourceRecordKind.InlineDeclaration && location.OwnerIndex == index &&
                    location.ItemIndex == itemIndex).ToArray() ?? [];
                if (locations.Length != 1) throw Unsupported($"The inline {property} source location is ambiguous.");
                return (Property: property, Location: locations[0]);
            })
            .OrderByDescending(item => item.Location.Line)
            .ThenByDescending(item => item.Location.Column)
            .ToArray();
        foreach (var item in existingDimensions)
        {
            string requested = item.Property == "width" ? width : height;
            if (string.Equals(InlineDimensionText(model, index, item.Property), requested, StringComparison.Ordinal)) continue;
            source = SetInlineStyleProperty(source, model, index, item.Property, requested);
        }
        foreach (string property in new[] { "width", "height" })
        {
            if (AuthoredInlineIndex(model, index, property) is not null) continue;
            string requested = property == "width" ? width : height;
            if (!string.IsNullOrWhiteSpace(requested))
                source = SetInlineStyleProperty(source, model, index, property, requested);
        }
        if (viewportHeight is not null)
            source = SetScrollPanelViewportHeight(source, model, index, viewportHeight);
        if (!string.Equals(existingId, id, StringComparison.Ordinal))
            source = SetAuthoredIdOrClass(source, model, index, "id", id.Length == 0 ? null : id);
        if (!string.Equals(existingClasses, classes, StringComparison.Ordinal))
        {
            CompiledUiDescription identityUpdatedModel = string.Equals(existingId, id, StringComparison.Ordinal)
                ? model
                : compileAfterIdentity(source);
            source = SetAuthoredIdOrClass(source, identityUpdatedModel, index, "class",
                classes.Length == 0 ? null : classes);
        }
        return source;
    }

    internal static string ScrollPanelViewportHeightText(CompiledNodeDefinition node)
    {
        if (node.Kind != "scrollpanel") throw Unsupported("Viewport height applies only to a ScrollPanel.");
        double? height = node.Properties.FirstOrDefault(property => property.Key == "viewport-height")?.Value.Value as double?;
        return height is double fixedHeight ? fixedHeight.ToString("R", CultureInfo.InvariantCulture) : "Automatic";
    }

    internal static double? ParseViewportHeightEditorValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string trimmed = value.Trim();
        if (string.Equals(trimmed, "Automatic", StringComparison.OrdinalIgnoreCase)) return null;
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double height) ||
            !double.IsFinite(height) || height <= 0)
            throw Unsupported("Viewport height must be a finite positive number or Automatic.");
        return height;
    }

    private static string SetScrollPanelViewportHeight(string source, CompiledUiDescription model, int index, string value)
    {
        CompiledNodeDefinition node = model.Nodes[index];
        if (node.Kind != "scrollpanel") throw Unsupported("Viewport height applies only to a ScrollPanel.");
        double? requestedHeight = ParseViewportHeightEditorValue(value);
        double? currentHeight = node.Properties.FirstOrDefault(property => property.Key == "viewport-height")?.Value.Value as double?;
        if (currentHeight == requestedHeight) return source;

        var document = Parse(source);
        var (_, element) = GetNode(document, model, index);
        if (requestedHeight is not double fixedHeight)
            return element.Attributes.TryGetValue("viewport-height", out var existing)
                ? RemoveAttribute(source, existing)
                : source;
        string formatted = fixedHeight.ToString("R", CultureInfo.InvariantCulture);
        return element.Attributes.TryGetValue("viewport-height", out var attribute)
            ? ReplaceAttributeValue(source, attribute, formatted)
            : SetAttribute(source, element, "viewport-height", formatted);
    }

    private static bool SameCompiledProperties(IReadOnlyList<CompiledPropertyValue> expected,
        IReadOnlyList<CompiledPropertyValue> actual) => expected.Count == actual.Count &&
        expected.OrderBy(property => property.Key, StringComparer.Ordinal).SequenceEqual(
            actual.OrderBy(property => property.Key, StringComparer.Ordinal));

    internal readonly record struct CheckBoxMode(bool SwitchAppearance, bool ThreeState, bool Indeterminate);

    internal static CheckBoxMode ReadCheckBoxMode(CompiledNodeDefinition node)
    {
        string? mode = node.Properties.FirstOrDefault(property => property.Key == "check-mode")?.Value.Value as string;
        return mode switch
        {
            null => new(false, false, false),
            "switch" => new(true, false, false),
            "three-state" => new(false, true, false),
            "three-state-indeterminate" => new(false, true, true),
            "switch-three-state" => new(true, true, false),
            "switch-three-state-indeterminate" => new(true, true, true),
            _ => throw Unsupported("The compiled CheckBox mode is unsupported.")
        };
    }

    internal static string ReplaceCaption(string source, CompiledUiDescription model, int index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ValidateText(text, nameof(text));
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        if (node.Kind is not ("label" or "button" or "splitbutton") || element.Name != node.Tag)
            throw Unsupported("Caption edits require a Label, Button or SplitButton with direct text only.");
        HtmlUiCompiler.TextPart[]? iconCaptionSpans = GetIconCaptionSpans(node, element);
        if (element.Content.Any(part => part is HtmlUiCompiler.Element) && iconCaptionSpans is null)
            throw Unsupported("Caption edits require a Label, Button or SplitButton with direct text only.");
        string current = string.Concat(node.Content.OfType<CompiledContent.Text>().Select(value => value.Value));
        HtmlUiCompiler.TextPart[] spans = iconCaptionSpans ?? element.Content.OfType<HtmlUiCompiler.TextPart>().ToArray();
        if (node.Content.Count != 1 || node.Content[0] is not CompiledContent.Text ||
            !string.Equals(NormalizeCaption(string.Concat(spans.Select(part => part.Value))), current, StringComparison.Ordinal))
            throw Unsupported("The source caption no longer matches the compiled node.");
        if (spans.Length == 0) source = Replace(source, element.StartTagEndOffset, 0, EncodeText(text));
        else
            for (int span = spans.Length - 1; span >= 0; span--)
                source = Replace(source, spans[span].Offset, spans[span].Length, span == 0 ? EncodeText(text) : string.Empty);
        var candidateDocument = Parse(source);
        if (!candidateDocument.ElementsByOffset.TryGetValue(element.Offset, out HtmlUiCompiler.Element? candidateElement) ||
            candidateElement.Content.Any(part => part is HtmlUiCompiler.Element) && iconCaptionSpans is null)
            throw Unsupported("The edited caption did not reparse to the requested direct text while preserving its source structure.");
        HtmlUiCompiler.TextPart[] candidateSpans = GetIconCaptionSpans(node, candidateElement) ??
            candidateElement.Content.OfType<HtmlUiCompiler.TextPart>().ToArray();
        if (!string.Equals(NormalizeCaption(string.Concat(candidateSpans.Select(part => part.Value))),
                NormalizeCaption(text), StringComparison.Ordinal))
            throw Unsupported("The edited caption did not reparse to the requested direct text while preserving its source structure.");
        return source;
    }

    private static HtmlUiCompiler.TextPart[]? GetIconCaptionSpans(CompiledNodeDefinition node, HtmlUiCompiler.Element element)
    {
        CompiledPropertyValue? iconProperty = null;
        foreach (CompiledPropertyValue? property in node.Properties)
            if (property?.Key is "icon-png" or "icon-svg")
            {
                if (iconProperty is not null) throw Unsupported("The compiled node repeats icon metadata.");
                iconProperty = property;
            }
        if (iconProperty is null) return null;
        bool button = node.Kind == "button" && string.Equals(node.Tag, "button", StringComparison.OrdinalIgnoreCase);
        bool label = node.Kind == "label" && string.Equals(node.Tag, "label", StringComparison.Ordinal);
        if ((!button && !label) ||
            iconProperty.Value is not { Kind: CompiledValueKind.String, Value: string expectedPayload })
            throw Unsupported("The compiled icon metadata is invalid.");
        if (element.Name != (button ? "button" : "label")) throw Unsupported("The authored icon no longer belongs to its ordinary element.");

        HtmlUiCompiler.Element[] images = element.Content.OfType<HtmlUiCompiler.Element>().ToArray();
        if (images.Length != 1 || images[0].Name != "img")
            throw Unsupported("The authored element no longer has exactly one direct icon image.");
        HtmlUiCompiler.Element image = images[0];
        foreach (var (name, attribute) in image.Attributes)
            if (name is not ("src" or "alt" or "width" or "height"))
                throw Unsupported($"Unsupported authored icon attribute '{name}'.");
        string prefix = iconProperty.Key == "icon-svg" ? "data:image/svg+xml;base64," : "data:image/png;base64,";
        if (!image.Attributes.TryGetValue("src", out var sourceAttribute) ||
            !sourceAttribute.Value.StartsWith(prefix, StringComparison.Ordinal) ||
            !string.Equals(sourceAttribute.Value[prefix.Length..], expectedPayload, StringComparison.Ordinal) ||
            !image.Attributes.TryGetValue("alt", out var altAttribute) || altAttribute.Value.Length != 0)
            throw Unsupported("The authored icon no longer matches the compiled image and empty alt text.");
        bool hasWidth = image.Attributes.TryGetValue("width", out var width);
        bool hasHeight = image.Attributes.TryGetValue("height", out var height);
        if (hasWidth != hasHeight || hasWidth && (width!.Value != "16" || height!.Value != "16"))
            throw Unsupported("The authored icon dimensions are no longer supported.");

        int iconIndex = element.Content.IndexOf(image);
        for (int partIndex = 0; partIndex < iconIndex; partIndex++)
            if (element.Content[partIndex] is not HtmlUiCompiler.TextPart whitespace ||
                whitespace.Value.Any(character => character is not (' ' or '\t' or '\r' or '\n' or '\f')))
                throw Unsupported("The authored icon is no longer the leading child.");
        var captionSpans = new List<HtmlUiCompiler.TextPart>();
        for (int partIndex = iconIndex + 1; partIndex < element.Content.Count; partIndex++)
            if (element.Content[partIndex] is HtmlUiCompiler.TextPart text) captionSpans.Add(text);
            else throw Unsupported("The authored icon must be followed by plain caption text only.");
        return captionSpans.ToArray();
    }

    internal static string SetInputValue(string source, CompiledUiDescription model, int index, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateText(value, nameof(value));
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        if (element.Name != "input" || node.Kind is not ("textbox" or "button"))
            throw Unsupported("Value edits require an ordinary TextBox or input Button.");
        string compiledValue = node.Kind == "textbox"
            ? node.Properties.FirstOrDefault(property => property.Key == "text")?.Value.Value as string ?? ""
            : string.Concat(node.Content.OfType<CompiledContent.Text>().Select(part => part.Value));
        string authoredValue = element.Attributes.TryGetValue("value", out HtmlUiCompiler.Attribute? valueAttribute)
            ? valueAttribute.Value : "";
        if (!string.Equals(authoredValue, compiledValue, StringComparison.Ordinal))
            throw Unsupported("The input value no longer matches the compiled node.");
        return SetAttribute(source, element, "value", value);
    }

    internal static string SetNumericValue(string source, CompiledUiDescription model, int index, int value)
    {
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        bool rating = node.Kind == "rating" && element.Name == "gubb-rating";
        if (!rating && !((element.Name == "input" && node.Kind == "slider") || (element.Name == "progress" && node.Kind == "progress")))
            throw Unsupported("Numeric value edits require a Slider, ProgressBar or Rating element.");
        CompiledPropertyValue[] compiled = node.Properties.Where(property => property.Key == "value").ToArray();
        double expected;
        if (rating && compiled.Length == 0) expected = 0;
        else if (compiled.Length != 1 || compiled[0].Value is not { Kind: CompiledValueKind.Number, Value: double compiledValue } ||
            !double.IsFinite(compiledValue) || compiledValue != Math.Truncate(compiledValue))
            throw Unsupported("The compiled numeric value is missing or not an integral finite number.");
        else expected = compiledValue;
        if (rating)
        {
            CompiledPropertyValue[] maximumProperties = node.Properties.Where(property => property.Key == "maximum").ToArray();
            int maximum = 5;
            if (maximumProperties.Length == 1)
            {
                if (maximumProperties[0].Value is not { Kind: CompiledValueKind.Number, Value: double maximumNumber } ||
                    !double.IsFinite(maximumNumber) || maximumNumber != Math.Truncate(maximumNumber) || maximumNumber <= 0 || maximumNumber > int.MaxValue)
                    throw Unsupported("The compiled Rating maximum is invalid.");
                maximum = (int)maximumNumber;
            }
            else if (maximumProperties.Length != 0)
                throw Unsupported("The compiled Rating maximum is duplicated.");
            if (element.Attributes.TryGetValue("maximum", out HtmlUiCompiler.Attribute? authoredMaximum))
            {
                if (authoredMaximum.HasEntities || !int.TryParse(authoredMaximum.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMaximum) ||
                    maximumProperties.Length != 1 || parsedMaximum != maximum)
                    throw Unsupported("The authored Rating maximum no longer matches the compiled control.");
            }
            else if (maximumProperties.Length != 0)
                throw Unsupported("The authored Rating maximum no longer matches the compiled control.");
            if (expected < int.MinValue || expected > int.MaxValue)
                throw Unsupported("The compiled Rating value is outside the Int32 range.");
            if (element.Attributes.TryGetValue("value", out HtmlUiCompiler.Attribute? authoredValue))
            {
                if (authoredValue.HasEntities || !int.TryParse(authoredValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedValue) ||
                    compiled.Length != 1 || parsedValue != expected)
                    throw Unsupported("The authored Rating value no longer matches the compiled control.");
            }
            else if (compiled.Length != 0)
                throw Unsupported("The authored Rating value no longer matches the compiled control.");
        }
        if (element.Name == "input" && node.Kind == "slider" && !element.Attributes.ContainsKey("value"))
        {
            if (!element.Attributes.TryGetValue("type", out var typeAttribute) ||
                !typeAttribute.Value.Equals("range", StringComparison.OrdinalIgnoreCase))
                throw Unsupported("The source input type no longer matches the compiled Slider.");

            int minimum = 0, maximum = 100;
            bool hasMinimum = element.Attributes.TryGetValue("min", out var minimumAttribute);
            bool hasMaximum = element.Attributes.TryGetValue("max", out var maximumAttribute);
            if (hasMinimum && !int.TryParse(minimumAttribute!.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out minimum))
                throw Unsupported("The authored Slider minimum is not an invariant Int32 value.");
            if (hasMaximum && !int.TryParse(maximumAttribute!.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out maximum))
                throw Unsupported("The authored Slider maximum is not an invariant Int32 value.");
            if (minimum > maximum) throw Unsupported("The authored Slider minimum exceeds its maximum.");
            if (!MatchesOptionalRangeMetadata("minimum", hasMinimum, minimum) ||
                !MatchesOptionalRangeMetadata("maximum", hasMaximum, maximum))
                throw Unsupported("The authored Slider bounds no longer match the compiled node.");

            int midpoint = HtmlUiCompiler.GetRangeInputDefaultValue(minimum, maximum);
            if (expected != midpoint)
                throw Unsupported("The compiled Slider value no longer matches its implicit range midpoint.");
            return value == midpoint
                ? source
                : SetAttribute(source, element, "value", value.ToString(CultureInfo.InvariantCulture));

            bool MatchesOptionalRangeMetadata(string key, bool present, int expected)
            {
                CompiledPropertyValue[] metadata = node.Properties.Where(property => property.Key == key).ToArray();
                if (!present) return metadata.Length == 0;
                return metadata.Length == 1 &&
                    metadata[0].Value is { Kind: CompiledValueKind.Number, Value: double actual } &&
                    double.IsFinite(actual) && actual == expected;
            }
        }
        int defaultValue = 0;
        if (element.Attributes.TryGetValue("value", out var attribute))
        {
            if (attribute.HasEntities || !int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out defaultValue))
                throw Unsupported("The authored numeric value is not a plain invariant integer.");
        }
        if (defaultValue != expected) throw Unsupported("The authored numeric value no longer matches the compiled control.");
        return SetAttribute(source, element, "value", value.ToString(CultureInfo.InvariantCulture));
    }

    internal static string SetRangeSliderSelection(string source, CompiledUiDescription model, int index, int lower, int upper)
    {
        if (lower > upper) throw new ArgumentOutOfRangeException(nameof(lower), "The lower value cannot exceed the upper value.");
        var (node, element) = GetNode(Parse(source), model, index);
        if (node.Kind != "rangeslider" || element.Name != "gubb-range-slider" ||
            node.Tag != "gubb-range-slider")
            throw Unsupported("RangeSlider edits require the original gubb-range-slider.");
        (int minimum, int maximum, int compiledLower, int compiledUpper) = CompiledUiCodec.ReadRangeSliderSelection(node);
        if (lower < minimum || upper > maximum)
            throw Unsupported("The RangeSlider ends must remain within the authored bounds.");
        int authoredMinimum = ReadAuthored("minimum", 0);
        int authoredMaximum = ReadAuthored("maximum", 100);
        if (authoredMinimum > authoredMaximum)
            throw Unsupported("The authored RangeSlider bounds no longer match the compiled node.");
        int rawAuthoredLower = ReadAuthored("lower-value", authoredMinimum);
        int rawAuthoredUpper = ReadAuthored("upper-value", authoredMaximum);
        if (rawAuthoredLower > rawAuthoredUpper)
            throw Unsupported("The authored RangeSlider ends no longer match the compiled node.");
        int authoredLower = Math.Clamp(rawAuthoredLower, authoredMinimum, authoredMaximum);
        int authoredUpper = Math.Clamp(rawAuthoredUpper, authoredMinimum, authoredMaximum);
        if (minimum != authoredMinimum || maximum != authoredMaximum ||
            compiledLower != authoredLower || compiledUpper != authoredUpper)
            throw Unsupported("The authored RangeSlider bounds or values no longer match the compiled node.");
        source = SetAttribute(source, element, "lower-value", lower.ToString(CultureInfo.InvariantCulture));
        // Reparse after changing the first attribute so the second edit uses current source offsets.
        element = GetNode(Parse(source), model, index).Element;
        return SetAttribute(source, element, "upper-value", upper.ToString(CultureInfo.InvariantCulture));

        int ReadAuthored(string name, int fallback)
        {
            if (!element.Attributes.TryGetValue(name, out var attribute)) return fallback;
            if (!int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                throw Unsupported($"The authored RangeSlider {name} is not an invariant Int32 value.");
            return value;
        }
    }

    internal static string SetInputBooleanAttribute(string source, CompiledUiDescription model, int index, string name, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(name);
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        bool applicable = element.Name == "input" && name switch
        {
            "disabled" => node.Kind is "textbox" or "button" or "checkbox" or "radiobutton" or "slider",
            "readonly" => node.Kind == "textbox",
            "checked" => node.Kind is "checkbox" or "radiobutton",
            _ => false
        };
        if (!applicable) throw Unsupported("This boolean attribute is not supported for the selected input.");
        bool authoredState = element.Attributes.ContainsKey(name);
        bool compiledState = name switch
        {
            "disabled" => !GetBooleanProperty(node, "is-enabled", true),
            "readonly" => GetBooleanProperty(node, "is-read-only", false),
            "checked" => GetBooleanProperty(node, "is-checked", false),
            _ => false
        };
        if (authoredState != compiledState) throw Unsupported("The source boolean attribute no longer matches the compiled node.");
        if (!enabled)
            return element.Attributes.TryGetValue(name, out var existing) ? RemoveAttribute(source, existing) : source;
        return element.Attributes.TryGetValue(name, out var current)
            ? current.Value.Length == 0 || current.Value.Equals(name, StringComparison.OrdinalIgnoreCase)
                ? source
                : ReplaceAttributeValue(source, current, name)
            : SetAttribute(source, element, name, name);
    }

    internal static string SetInputCheckBoxState(string source, CompiledUiDescription model, int index, CheckBoxCheckState state)
    {
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        if (node.Kind != "checkbox" || element.Name != "input" ||
            !element.Attributes.TryGetValue("type", out var type) || !string.Equals(type.Value, "checkbox", StringComparison.OrdinalIgnoreCase))
            throw Unsupported("A CheckBox state edit requires its authored checkbox input.");

        CheckBoxMode mode = ReadCheckBoxMode(node);
        bool threeState = mode.ThreeState;
        bool authoredChecked = element.Attributes.ContainsKey("checked");
        bool authoredIndeterminate = element.Attributes.TryGetValue("gubb-indeterminate", out var indeterminateAttribute) &&
            string.Equals(indeterminateAttribute.Value, "true", StringComparison.OrdinalIgnoreCase);
        bool compiledIndeterminate = mode.Indeterminate;
        bool compiledChecked = node.Properties.Any(property => property.Key == "is-checked" && property.Value.Value is true);
        bool sourceThreeState = element.Attributes.TryGetValue("gubb-three-state", out var threeStateAttribute) &&
            string.Equals(threeStateAttribute.Value, "true", StringComparison.OrdinalIgnoreCase);
        bool sourceSwitch = element.Attributes.TryGetValue("gubb-appearance", out var appearanceAttribute) &&
            string.Equals(appearanceAttribute.Value, "switch", StringComparison.Ordinal);
        if (sourceThreeState != threeState ||
            sourceSwitch != mode.SwitchAppearance ||
            element.Attributes.ContainsKey("gubb-appearance") && !sourceSwitch ||
            authoredIndeterminate != compiledIndeterminate || authoredChecked != compiledChecked)
            throw Unsupported("The source checkbox state no longer matches the compiled CheckBox.");
        if (state == CheckBoxCheckState.Indeterminate && !threeState)
            throw Unsupported("An indeterminate CheckBox requires three-state=true.");

        bool wantChecked = state == CheckBoxCheckState.Checked;
        bool wantIndeterminate = state == CheckBoxCheckState.Indeterminate;
        var edits = new List<(int Offset, int Length, string Value)>();
        AddRemoval("checked", wantChecked);
        AddRemoval("gubb-indeterminate", wantIndeterminate);
        var additions = new List<string>(2);
        if (wantChecked && !element.Attributes.ContainsKey("checked")) additions.Add("checked=\"\"");
        if (wantIndeterminate && !element.Attributes.ContainsKey("gubb-indeterminate")) additions.Add("gubb-indeterminate=\"true\"");
        if (additions.Count != 0)
        {
            int insertion = element.StartTagEndOffset - 1;
            if (insertion < 0 || source[insertion] != '>') throw Unsupported("The source checkbox start-tag boundary is invalid.");
            if (insertion > 0 && source[insertion - 1] == '/') insertion--;
            while (insertion > element.Offset && source[insertion - 1] is ' ' or '\t' or '\r' or '\n' or '\f') insertion--;
            edits.Add((insertion, 0, " " + string.Join(" ", additions)));
        }
        foreach (var edit in edits.OrderByDescending(edit => edit.Offset))
            source = Replace(source, edit.Offset, edit.Length, edit.Value);
        return source;

        void AddRemoval(string name, bool keep)
        {
            if (!element.Attributes.TryGetValue(name, out var attribute)) return;
            if (!keep) edits.Add((attribute.TokenOffset, attribute.TokenLength, string.Empty));
            else if (name == "gubb-indeterminate" && !string.Equals(attribute.Value, "true", StringComparison.OrdinalIgnoreCase))
                edits.Add((attribute.TokenOffset, attribute.TokenLength, "gubb-indeterminate=\"true\""));
        }
    }

    internal static string SetTabViewPageTitle(string source, CompiledUiDescription model, int pageIndex, string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        ValidateText(title, nameof(title));
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, pageIndex);
        var (page, element) = GetNode(document, model, pageIndex);
        int parentIndex = FindParent(model, pageIndex);
        if (element.Name != "div" || page.Tag != "div" || parentIndex < 0 || model.Nodes[parentIndex].Kind != "tabview" ||
            !model.Nodes[parentIndex].Content.OfType<CompiledContent.Node>().Any(child => child.Index == pageIndex) ||
            !element.Attributes.TryGetValue("gubb-tab-title", out var attribute))
            throw Unsupported("A page title edit requires a direct authored TabView page.");
        if (string.IsNullOrWhiteSpace(title)) throw Unsupported("A TabView page title must not be blank.");
        string[] titles = ReadTabViewTitles(model.Nodes[parentIndex]);
        int pageOrdinal = model.Nodes[parentIndex].Content.OfType<CompiledContent.Node>().ToList().FindIndex(child => child.Index == pageIndex);
        if ((uint)pageOrdinal >= (uint)titles.Length || !string.Equals(titles[pageOrdinal], attribute.Value, StringComparison.Ordinal))
            throw Unsupported("The source page title no longer matches the compiled TabView.");
        return ReplaceAttributeValue(source, attribute, title);
    }

    internal static string ReplaceInlineStyle(string source, CompiledUiDescription model, int index, string style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (_, element) = GetNode(document, model, index);
        return SetAttribute(source, element, "style", style);
    }

    internal static string SetAuthoredIdOrClass(string source, CompiledUiDescription model, int index, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name is not ("id" or "class")) throw Unsupported("Only authored id and class attributes can be changed here.");
        if (value is not null) ValidateText(value, nameof(value));
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        if (name == "id" && !string.Equals(node.Id, element.Attributes.GetValueOrDefault("id")?.Value, StringComparison.Ordinal))
            throw Unsupported("The source id no longer matches the compiled node.");
        if (value is null) return element.Attributes.TryGetValue(name, out var existing) ? RemoveAttribute(source, existing) : source;
        return SetAttribute(source, element, name, value);
    }

    internal static string ReadAuthoredClassText(string source, CompiledUiDescription model, int index)
    {
        var document = Parse(source);
        var (_, element) = GetNode(document, model, index);
        return element.Attributes.TryGetValue("class", out var attribute) ? attribute.Value : string.Empty;
    }

    internal static string SetInlineStyleProperty(string source, CompiledUiDescription model, int index, string property, string value)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        if (property is not ("width" or "height" or "color"))
            throw Unsupported("Inspector inline edits are limited to width, height, and color.");
        var document = Parse(source);
        RejectAuthoredMenuEdit(model, index);
        var (node, element) = GetNode(document, model, index);
        int? declarationIndex = AuthoredInlineIndex(model, index, property);
        if (!element.Attributes.TryGetValue("style", out var styleAttribute))
        {
            if (declarationIndex is not null) throw Unsupported("The compiled inline declaration has no authored style attribute.");
            if (string.IsNullOrWhiteSpace(value)) return source;
            return SetAttribute(source, element, "style", $"{property}: {value}");
        }
        IReadOnlyList<InlineDeclarationSpan> authoredDeclarations = FindInlineDeclarations(styleAttribute.RawValue);
        InlineDeclarationSpan[] matches = authoredDeclarations.Where(declaration =>
            string.Equals(declaration.Property, property, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1)
            throw Unsupported($"Cannot edit '{property}' because the style attribute contains duplicate declarations.");
        bool clear = string.IsNullOrWhiteSpace(value);
        if (declarationIndex is null)
        {
            if (clear && matches.Length == 0) return source;
            if (matches.Length != 0)
                throw Unsupported($"The authored '{property}' declaration is not represented by the compiled inline style.");
            string separator = styleAttribute.RawValue.Length == 0 || styleAttribute.RawValue.TrimEnd().EndsWith(';') ? " " : "; ";
            return AppendAttributeValue(source, styleAttribute, separator + property + ": " + value);
        }
        if (matches.Length != 1)
            throw Unsupported($"The compiled '{property}' declaration has no unique authored declaration.");

        CompiledSourceLocation[] declarationLocations = model.SourceMap!.Locations.Where(location =>
            location.Kind == CompiledSourceRecordKind.InlineDeclaration && location.OwnerIndex == index &&
            location.ItemIndex == declarationIndex).ToArray();
        if (declarationLocations.Length != 1) throw Unsupported("The inline declaration source map is ambiguous.");
        int declarationOffset = SourceOffsetFromLocation(document, declarationLocations[0]);
        if (styleAttribute.StyleSourceOffsets is not null)
            throw Unsupported("The inline style contains decoded source characters, so its declaration boundary is ambiguous.");
        int relativeStart = declarationOffset - styleAttribute.RawValueOffset;
        if ((uint)relativeStart >= (uint)styleAttribute.RawValue.Length || matches[0].Start != relativeStart)
            throw Unsupported("The inline declaration source span is outside its style attribute.");
        int relativeEnd = FindDeclarationEnd(styleAttribute.RawValue, relativeStart);
        string declarationText = styleAttribute.RawValue[relativeStart..relativeEnd];
        if (declarationText.Contains("/*", StringComparison.Ordinal))
            throw Unsupported("The selected inline declaration contains a comment and cannot be replaced without dropping that comment.");
        if (clear)
        {
            int removeEnd = matches[0].Terminator >= 0 ? matches[0].Terminator + 1 : matches[0].SegmentEnd;
            return Replace(source, declarationOffset, removeEnd - relativeStart, string.Empty);
        }
        string important = node.InlineStyle[declarationIndex.Value].Important ? " !important" : string.Empty;
        return Replace(source, declarationOffset, relativeEnd - relativeStart, property + ": " + value + important);
    }

    internal static string MoveSibling(string source, CompiledUiDescription model, int index, int siblingIndex, bool before)
    {
        ArgumentNullException.ThrowIfNull(model);
        RejectAuthoredMenuEdit(model, index);
        RejectAuthoredMenuEdit(model, siblingIndex);
        var document = Parse(source);
        var (node, element) = GetNode(document, model, index);
        var (targetNode, targetElement) = GetNode(document, model, siblingIndex);
        int parentIndex = FindParent(model, index);
        if (node.Kind != "button" || targetNode.Kind != "button" || parentIndex < 0 ||
            FindParent(model, siblingIndex) != parentIndex || model.Nodes[parentIndex].Kind != "toolbar" ||
            element.Name != "button" || targetElement.Name != "button")
            throw Unsupported("Only ordinary Button children of the same ToolBar can be moved.");
        var parentElement = GetNode(document, model, parentIndex).Element;
        if (parentElement.Name != "gubb-tool-bar" ||
            !ContainsDirectChild(parentElement, element) || !ContainsDirectChild(parentElement, targetElement))
            throw Unsupported("The source elements are not direct children of the compiled ToolBar.");

        int[] modelSiblings = model.Nodes[parentIndex].Content.OfType<CompiledContent.Node>().Select(child => child.Index).ToArray();
        if (modelSiblings.Length < 2 || modelSiblings.Any(child => model.Nodes[child].Kind != "button"))
            throw Unsupported("The ToolBar must contain ordinary Button children only.");
        HtmlUiCompiler.Element[] parsedChildren = parentElement.Content.OfType<HtmlUiCompiler.Element>().ToArray();
        if (parsedChildren.Length != modelSiblings.Length || parsedChildren.Any(child => child.Name != "button"))
            throw Unsupported("The ToolBar source children no longer match the compiled Button list.");
        var sourceSiblings = modelSiblings.Select(child =>
        {
            var (_, siblingElement) = GetNode(document, model, child);
            if (siblingElement.Name != "button" || siblingElement.EndOffset <= siblingElement.Offset)
                throw Unsupported("A ToolBar Button has no complete source span.");
            return (Index: child, Element: siblingElement);
        }).OrderBy(item => item.Element.Offset).ToList();
        if (sourceSiblings.Select(item => item.Index).Distinct().Count() != modelSiblings.Length ||
            sourceSiblings.Zip(sourceSiblings.Skip(1), (left, right) => left.Element.EndOffset <= right.Element.Offset).Any(valid => !valid))
            throw Unsupported("ToolBar Button source spans are ambiguous or overlapping.");
        int from = sourceSiblings.FindIndex(item => item.Index == index);
        int to = sourceSiblings.FindIndex(item => item.Index == siblingIndex);
        if (from < 0 || to < 0) throw Unsupported("The requested ToolBar siblings are not present in source.");
        if (from == to) return source;
        var originalSlots = sourceSiblings.ToArray();
        var moving = sourceSiblings[from];
        sourceSiblings.RemoveAt(from);
        to = sourceSiblings.FindIndex(item => item.Index == siblingIndex);
        sourceSiblings.Insert(before ? to : to + 1, moving);

        var replacements = new List<(int Offset, int Length, string Text)>(sourceSiblings.Count);
        for (int slot = 0; slot < sourceSiblings.Count; slot++)
        {
            var originalSlot = originalSlots[slot].Element;
            var desired = sourceSiblings[slot].Element;
            string originalText = source.Substring(originalSlot.Offset, originalSlot.EndOffset - originalSlot.Offset);
            string desiredText = source.Substring(desired.Offset, desired.EndOffset - desired.Offset);
            if (!string.Equals(originalText, desiredText, StringComparison.Ordinal))
                replacements.Add((originalSlot.Offset, originalSlot.EndOffset - originalSlot.Offset, desiredText));
        }
        foreach (var edit in replacements.OrderByDescending(edit => edit.Offset))
            source = Replace(source, edit.Offset, edit.Length, edit.Text);
        return source;
    }

    internal static string InsertLabelAfter(string source, CompiledUiDescription model, int anchorIndex, string labelId, string text)
    {
        ArgumentNullException.ThrowIfNull(model);
        RejectAuthoredMenuEdit(model, anchorIndex);
        ArgumentNullException.ThrowIfNull(labelId);
        ArgumentNullException.ThrowIfNull(text);
        ValidateText(labelId, nameof(labelId));
        ValidateText(text, nameof(text));
        if (string.IsNullOrWhiteSpace(labelId)) throw Unsupported("A label id must not be blank.");
        var document = Parse(source);
        var (anchor, element) = GetNode(document, model, anchorIndex);
        if (anchor.Kind != "label" || anchor.Tag != "label" || element.Name != "label" ||
            element.EndOffset <= element.Offset || anchorIndex == model.RootNodeIndex)
            throw Unsupported("A new Label can only follow an authored Label inside a generic div.");
        if (model.Nodes.Any(node => string.Equals(node.Id, labelId, StringComparison.Ordinal)) ||
            document.ElementsByOffset.Values.Any(item => item.Attributes.TryGetValue("id", out var id) &&
                string.Equals(id.Value, labelId, StringComparison.Ordinal)))
            throw Unsupported($"The id '{labelId}' is already in use.");

        int parentIndex = FindParent(model, anchorIndex);
        if (parentIndex < 0) throw Unsupported("The anchor has no source parent.");
        var (parentNode, parent) = GetNode(document, model, parentIndex);
        if (parentNode.Kind != "element" || parentNode.Tag != "div" || parent.Name != "div")
            throw Unsupported("The anchor Label must be a direct child of a generic div.");
        if (!ContainsDirectChild(parent, element)) throw Unsupported("The anchor is not a direct child of its compiled parent.");

        string insertion = FormatInsertedSibling(source, element.Offset,
            $"<label id=\"{EncodeAttribute(labelId)}\">{EncodeText(text)}</label>");
        return Replace(source, element.EndOffset, 0, insertion);
    }

    private sealed record ParsedDocument(string Source, HtmlUiCompiler.Element Root, bool IsEnvelope,
        IReadOnlyDictionary<int, HtmlUiCompiler.Element> ElementsByOffset,
        IReadOnlyDictionary<(int Line, int Column), int> ElementOffsetsByLocation);
    private sealed record InlineDeclarationSpan(string Property, int Start, int SegmentEnd, int Terminator);

    internal sealed record AuthoredSourceAttributes(int RootOffset, bool IsEnvelope,
        IReadOnlyDictionary<int, IReadOnlyDictionary<string, string?>> Nodes);

    internal static AuthoredSourceAttributes ReadAuthoredAttributes(string source, CompiledUiDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        ParsedDocument document = Parse(source);
        var result = new Dictionary<int, IReadOnlyDictionary<string, string?>>();
        if (description.SourceMap is not null)
        {
            foreach (CompiledSourceLocation location in description.SourceMap.Locations)
            {
                if (location.Kind != CompiledSourceRecordKind.Node ||
                    (uint)location.OwnerIndex >= (uint)description.Nodes.Count ||
                    !document.ElementOffsetsByLocation.TryGetValue((location.Line, location.Column), out int offset) ||
                    !document.ElementsByOffset.TryGetValue(offset, out HtmlUiCompiler.Element? element)) continue;
                CompiledNodeDefinition node = description.Nodes[location.OwnerIndex];
                if (node.Kind is not ("button" or "splitbutton" or "slider")) continue;
                string attributeName = node.Kind == "slider" ? "form" : "type";
                var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
                if (element.Attributes.TryGetValue(attributeName, out HtmlUiCompiler.Attribute? attribute))
                    attributes[attributeName] = attribute.Value;
                result[location.OwnerIndex] = attributes;
            }
        }
        return new(document.Root.Offset, document.IsEnvelope, result);
    }

    internal static string SetEventHandler(string source, CompiledUiDescription description, int nodeIndex,
        string eventName, string handlerKey, DesignerProject? project = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(eventName);
        ArgumentNullException.ThrowIfNull(handlerKey);
        ParsedDocument document = Parse(source);
        (CompiledNodeDefinition node, HtmlUiCompiler.Element element) = GetNode(document, description, nodeIndex);
        if (!TryGetVisualStudioEventAttribute(node.Kind, eventName, out string attributeName) ||
            node.Kind == "button" && eventName == "Click" && element.Attributes.ContainsKey("bind-command"))
            throw Unsupported($"Event '{eventName}' is not supported for kind '{node.Kind}'.");
        if (project?.PackagedSdk == true)
            CheckSdkNames(project, [(element.Name, attributeName)]);
        return SetAttribute(source, element, attributeName, handlerKey);
    }

    internal static void CheckInsertion(DesignerProject? project, string markup)
    {
        if (project?.PackagedSdk != true) return;
        var names = new List<(string Tag, string? Attribute)>();
        foreach (var element in Parse("<div>" + markup + "</div>").ElementsByOffset.Values)
        {
            if (element.StockTag is not null) names.Add((element.Name, null));
            foreach (string name in element.Attributes.Keys)
            {
                if (name.StartsWith("gubb-", StringComparison.Ordinal) || name.StartsWith("on-", StringComparison.Ordinal))
                    names.Add((element.Name, name));
            }
        }
        if (names.Count != 0) CheckSdkNames(project, names);
    }

    private static void CheckSdkNames(DesignerProject project, List<(string Tag, string? Attribute)> names)
    {
        if (!File.Exists(project.HtmlCustomData))
            throw Unsupported("The selected SDK does not provide HTML names for this insertion.");

        using var file = File.OpenRead(project.HtmlCustomData);
        using var data = JsonDocument.Parse(file);
        var tags = data.RootElement.GetProperty("tags").EnumerateArray();
        foreach (var (tag, attribute) in names)
        {
            bool supported = tags.Any(entry => entry.GetProperty("name").GetString() == tag &&
                (attribute is null || entry.GetProperty("attributes").EnumerateArray().Any(
                    item => item.GetProperty("name").GetString() == attribute)));
            if (!supported)
                throw Unsupported($"The selected SDK does not declare {attribute ?? tag} for <{tag}>.");
        }
    }

    private static ParsedDocument Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            var parsed = new OwnedHtmlFragmentParser(source,
                (offset, message) => throw Unsupported($"Invalid or stale HTML source at offset {offset}: {message}"),
                (offset, message) => throw Unsupported($"Unsupported HTML source at offset {offset}: {message}")).Parse();
            if (parsed.Root is null) throw Unsupported("HTML source has no root element.");
            var elements = new Dictionary<int, HtmlUiCompiler.Element>();
            void Visit(HtmlUiCompiler.Element element)
            {
                if (!elements.TryAdd(element.Offset, element)) throw Unsupported("HTML source contains ambiguous element offsets.");
                foreach (var child in element.Content.OfType<HtmlUiCompiler.Element>()) Visit(child);
            }
            Visit(parsed.Root);
            var locations = new Dictionary<(int Line, int Column), int>();
            int line = 1, column = 1;
            for (int offset = 0; offset <= source.Length; offset++)
            {
                if (elements.ContainsKey(offset) && !locations.TryAdd((line, column), offset))
                    throw Unsupported("HTML source contains ambiguous element locations.");
                if (offset < source.Length)
                {
                    if (source[offset] == '\n') { line++; column = 1; }
                    else column++;
                }
            }
            return new(source, parsed.Root, parsed.IsEnvelope, elements, locations);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("HTML source could not be parsed for a source-preserving edit.", error);
        }
    }

    internal static IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> ReadSourceSpans(
        string source, CompiledUiDescription description, string formPath, ISet<int>? nodesWithImpliedEndTags = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        nodesWithImpliedEndTags?.Clear();
        if (description.SourceMap is null) return new Dictionary<int, (int, int)>();

        ParsedDocument document;
        try
        {
            document = Parse(source);
        }
        catch (InvalidDataException)
        {
            return new Dictionary<int, (int, int)>();
        }
        string expectedPath = Path.GetFullPath(formPath);
        var spans = new Dictionary<int, (int, int)>();
        foreach (IGrouping<int, CompiledSourceLocation> nodeLocations in description.SourceMap.Locations
                     .Where(location => location.Kind == CompiledSourceRecordKind.Node)
                     .GroupBy(location => location.OwnerIndex))
        {
            if ((uint)nodeLocations.Key >= (uint)description.Nodes.Count) continue;
            CompiledSourceLocation[] locations = nodeLocations.ToArray();
            if (locations.Length != 1 || !SameSourcePath(locations[0].File, expectedPath)) continue;

            CompiledSourceLocation location = locations[0];
            if (!document.ElementOffsetsByLocation.TryGetValue((location.Line, location.Column), out int offset) ||
                !document.ElementsByOffset.TryGetValue(offset, out HtmlUiCompiler.Element? element)) continue;

            CompiledNodeDefinition node = description.Nodes[nodeLocations.Key];
            if (DesignerFormCompiler.IsInterior(description, nodeLocations.Key) ||
                element.Name != DesignerFormCompiler.SourceTag(description, nodeLocations.Key)) continue;
            bool hasId = element.Attributes.TryGetValue("id", out HtmlUiCompiler.Attribute? id);
            bool idMatches = node.Id is null ? !hasId : hasId && id!.Value == node.Id;
            if (!idMatches) continue;
            if (element.EndOffset <= element.Offset || element.EndOffset > source.Length) continue;

            spans.Add(nodeLocations.Key, (element.Offset, element.EndOffset));
            if (element.EndBoundary == HtmlUiCompiler.EndBoundaryKind.OmittedEndTag)
                nodesWithImpliedEndTags?.Add(nodeLocations.Key);
        }
        return spans;
    }

    private static bool SameSourcePath(string sourcePath, string expectedPath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return false;
        try
        {
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(sourcePath), expectedPath, comparison);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static bool IsHtmlEnvelope(string source) => OwnedHtmlFragmentParser.HasEnvelopePrefix(source);

    internal static string ReplaceEnvelopeRoot(string source, string replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentNullException.ThrowIfNull(source);
        (HtmlUiCompiler.Element Root, bool IsEnvelope) parsed = ParseEnvelopeRoot(source);
        if (!parsed.IsEnvelope) throw Unsupported("The source is not an explicit HTML document envelope.");
        HtmlUiCompiler.Element root = parsed.Root;
        if (root.Name != "div" || root.EndBoundary != HtmlUiCompiler.EndBoundaryKind.ExplicitEndTag ||
            root.EndOffset <= root.Offset || root.EndOffset > source.Length)
            throw Unsupported("The document envelope root has no safe source span.");
        return Replace(source, root.Offset, root.EndOffset - root.Offset, replacement);
    }

    private static (HtmlUiCompiler.Element Root, bool IsEnvelope) ParseEnvelopeRoot(string source)
    {
        try
        {
            var parsed = new OwnedHtmlFragmentParser(source,
                (offset, message) => throw Unsupported($"Invalid or stale HTML source at offset {offset}: {message}"),
                (offset, message) => throw Unsupported($"Unsupported HTML source at offset {offset}: {message}")).Parse();
            if (parsed.Root is null) throw Unsupported("HTML source has no root element.");
            return (parsed.Root, parsed.IsEnvelope);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("HTML source could not be parsed for an envelope root edit.", error);
        }
    }

    private static (CompiledNodeDefinition Node, HtmlUiCompiler.Element Element) GetNode(
        ParsedDocument document, CompiledUiDescription model, int index)
    {
        ArgumentNullException.ThrowIfNull(model);
        if ((uint)index >= (uint)model.Nodes.Count || model.SourceMap is null)
            throw Unsupported("The compiled node has no usable source map.");
        CompiledSourceLocation[] locations = model.SourceMap.Locations
            .Where(location => location.Kind == CompiledSourceRecordKind.Node && location.OwnerIndex == index).ToArray();
        if (locations.Length != 1) throw Unsupported("The compiled node has an ambiguous source location.");
        int offset = OffsetFromLocation(document, locations[0]);
        if (!document.ElementsByOffset.TryGetValue(offset, out var element))
            throw Unsupported("The compiled node source location no longer names an element.");
        var node = model.Nodes[index];
        if (DesignerFormCompiler.IsInterior(model, index) ||
            element.Name != DesignerFormCompiler.SourceTag(model, index) ||
            node.Id is not null && (!element.Attributes.TryGetValue("id", out var id) || id.Value != node.Id))
            throw Unsupported("The compiled node no longer matches its source element.");
        if (element.EndOffset <= element.Offset)
            throw Unsupported("The source element has no complete span.");
        return (node, element);
    }

    private static int OffsetFromLocation(ParsedDocument document, CompiledSourceLocation location)
    {
        if (document.ElementOffsetsByLocation.TryGetValue((location.Line, location.Column), out int elementOffset))
            return elementOffset;
        return SourceOffsetFromLocation(document, location);
    }

    private static int SourceOffsetFromLocation(ParsedDocument document, CompiledSourceLocation location)
    {
        if (location.Line < 1 || location.Column < 1) throw Unsupported("A source-map location is invalid.");
        int line = 1, column = 1;
        for (int offset = 0; offset <= document.Source.Length; offset++)
        {
            if (line == location.Line && column == location.Column) return offset;
            // HtmlUiCompiler counts UTF-16 code units and treats LF as the line boundary; CR in CRLF advances the prior line's column.
            if (offset < document.Source.Length)
            {
                if (document.Source[offset] == '\n') { line++; column = 1; }
                else column++;
            }
        }
        throw Unsupported("A source-map location cannot be resolved to an offset.");
    }

    private static string[] ReadTabViewTitles(CompiledNodeDefinition tabView)
    {
        CompiledPropertyValue[] properties = tabView.Properties.Where(property => property.Key == "page-titles").ToArray();
        if (properties.Length != 1 || properties[0].Value.Kind != CompiledValueKind.String || properties[0].Value.Value is not string json)
            throw Unsupported("The compiled TabView has no usable page-title list.");
        try
        {
            using JsonDocument parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind != JsonValueKind.Array) throw Unsupported("The compiled TabView page-title list is invalid.");
            return parsed.RootElement.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
                ? item.GetString()! : throw Unsupported("The compiled TabView page-title list is invalid.")).ToArray();
        }
        catch (JsonException error) { throw new InvalidDataException("The compiled TabView page-title list is invalid.", error); }
    }

    private static string SetAttribute(string source, HtmlUiCompiler.Element element, string name, string value)
    {
        if (element.Attributes.TryGetValue(name, out var attribute))
        {
            if (!attribute.WasQuoted && attribute.RawValueLength == 0 && attribute.RawValueOffset == attribute.TokenOffset)
                return Replace(source, attribute.TokenOffset, attribute.TokenLength,
                    source.Substring(attribute.TokenOffset, attribute.TokenLength) + $"=\"{EncodeAttribute(value)}\"");
            return ReplaceAttributeValue(source, attribute, value);
        }
        int insertion = element.StartTagEndOffset - 1;
        if (insertion < 0 || source[insertion] != '>') throw Unsupported("The source start-tag boundary is invalid.");
        if (insertion > 0 && source[insertion - 1] == '/') insertion--;
        while (insertion > element.Offset && source[insertion - 1] is ' ' or '\t' or '\r' or '\n' or '\f') insertion--;
        return Replace(source, insertion, 0, $" {name}=\"{EncodeAttribute(value)}\"");
    }

    private static string ReplaceAttributeValue(string source, HtmlUiCompiler.Attribute attribute, string value)
    {
        if (!attribute.WasQuoted && attribute.RawValueLength == 0 && attribute.RawValueOffset == attribute.TokenOffset)
            throw Unsupported("A bare attribute requires its name to be preserved while adding a value.");
        string raw = EncodeText(value);
        if (attribute.WasQuoted)
        {
            raw = attribute.QuoteCharacter switch
            {
                '\'' => raw.Replace("'", "&#39;", StringComparison.Ordinal),
                '"' => raw.Replace("\"", "&quot;", StringComparison.Ordinal),
                _ => throw Unsupported("The source attribute quote character is invalid.")
            };
        }
        else if (raw.Length == 0 || raw.Any(character => char.IsWhiteSpace(character) || character is '"' or '\'' or '`' or '=' or '<' or '>'))
        {
            raw = "\"" + raw.Replace("\"", "&quot;", StringComparison.Ordinal) + "\"";
        }
        return Replace(source, attribute.RawValueOffset, attribute.RawValueLength, raw);
    }

    private static string AppendAttributeValue(string source, HtmlUiCompiler.Attribute attribute, string value)
    {
        int end = attribute.RawValueOffset + attribute.RawValueLength;
        if (attribute.WasQuoted)
        {
            string encoded = EncodeText(value).Replace(attribute.QuoteCharacter == '\'' ? "'" : "\"",
                attribute.QuoteCharacter == '\'' ? "&#39;" : "&quot;", StringComparison.Ordinal);
            return Replace(source, end, 0, encoded);
        }
        string unquotedEncoded = EncodeText(value).Replace("\"", "&quot;", StringComparison.Ordinal);
        source = Replace(source, end, 0, unquotedEncoded + "\"");
        return Replace(source, attribute.RawValueOffset, 0, "\"");
    }

    private static string RemoveAttribute(string source, HtmlUiCompiler.Attribute attribute) =>
        Replace(source, attribute.TokenOffset, attribute.TokenLength, string.Empty);

    private static IReadOnlyList<InlineDeclarationSpan> FindInlineDeclarations(string text)
    {
        var declarations = new List<InlineDeclarationSpan>();
        int segmentStart = 0;
        while (segmentStart < text.Length)
        {
            int start = SkipInlineCssTrivia(text, segmentStart);
            int terminator = FindInlineCssTerminator(text, start);
            int segmentEnd = terminator >= 0 ? terminator : text.Length;
            if (start < segmentEnd)
            {
                int colon = FindInlineCssColon(text, start, segmentEnd);
                if (colon < 0) throw Unsupported("The inline style declaration has no property separator.");
                string property = NormaliseInlineProperty(text[start..colon]);
                declarations.Add(new(property, start, segmentEnd, terminator));
            }
            if (terminator < 0) break;
            segmentStart = terminator + 1;
        }
        return declarations;
    }

    private static int SkipInlineCssTrivia(string text, int start)
    {
        while (start < text.Length)
        {
            if (text[start] is ' ' or '\t' or '\r' or '\n' or '\f') { start++; continue; }
            if (start + 1 < text.Length && text[start] == '/' && text[start + 1] == '*')
            {
                int close = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
                if (close < 0) throw Unsupported("The inline CSS declaration contains an unclosed comment.");
                start = close + 2;
                continue;
            }
            break;
        }
        return start;
    }

    private static int FindInlineCssTerminator(string text, int start)
    {
        char quote = '\0';
        int parentheses = 0, brackets = 0;
        for (int index = start; index < text.Length; index++)
        {
            char character = text[index];
            if (quote != '\0')
            {
                if (character == '\\') { index++; continue; }
                if (character == quote) quote = '\0';
                continue;
            }
            if (character == '/' && index + 1 < text.Length && text[index + 1] == '*')
            {
                int close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0) throw Unsupported("The inline CSS declaration contains an unclosed comment.");
                index = close + 1;
                continue;
            }
            if (character is '\'' or '"') { quote = character; continue; }
            if (character == '\\') { index++; continue; }
            if (character == '(') { parentheses++; continue; }
            if (character == ')') { if (parentheses == 0) throw Unsupported("The inline CSS declaration has an unmatched parenthesis."); parentheses--; continue; }
            if (character == '[') { brackets++; continue; }
            if (character == ']') { if (brackets == 0) throw Unsupported("The inline CSS declaration has an unmatched bracket."); brackets--; continue; }
            if (character == ';' && parentheses == 0 && brackets == 0) return index;
        }
        if (quote != '\0' || parentheses != 0 || brackets != 0)
            throw Unsupported("The inline CSS declaration has an ambiguous value boundary.");
        return -1;
    }

    private static int FindInlineCssColon(string text, int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            if (text[index] == '/' && index + 1 < end && text[index + 1] == '*')
            {
                int close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0 || close >= end) throw Unsupported("The inline CSS property contains an unclosed comment.");
                index = close + 1;
                continue;
            }
            if (text[index] == '\\')
                throw Unsupported("An escaped inline CSS property name cannot be edited safely.");
            if (text[index] == ':') return index;
        }
        return -1;
    }

    private static string NormaliseInlineProperty(string rawProperty)
    {
        var cleaned = new StringBuilder(rawProperty.Length);
        for (int index = 0; index < rawProperty.Length; index++)
        {
            if (rawProperty[index] == '/' && index + 1 < rawProperty.Length && rawProperty[index + 1] == '*')
            {
                int close = rawProperty.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0) throw Unsupported("The inline CSS property contains an unclosed comment.");
                cleaned.Append(' ');
                index = close + 1;
                continue;
            }
            if (rawProperty[index] == '\\')
                throw Unsupported("An escaped inline CSS property name cannot be edited safely.");
            cleaned.Append(rawProperty[index]);
        }
        return cleaned.ToString().Trim().ToLowerInvariant();
    }

    private static int FindDeclarationEnd(string text, int start)
    {
        char quote = '\0';
        int parentheses = 0, brackets = 0;
        for (int index = start; index < text.Length; index++)
        {
            char character = text[index];
            if (quote != '\0')
            {
                if (character == '\\') { index++; continue; }
                if (character == quote) quote = '\0';
                continue;
            }
            if (character == '/' && index + 1 < text.Length && text[index + 1] == '*')
            {
                int close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0) throw Unsupported("The inline CSS declaration contains an unclosed comment.");
                index = close + 1;
                continue;
            }
            if (character is '\'' or '"') { quote = character; continue; }
            if (character == '\\') { index++; continue; }
            if (character == '(') { parentheses++; continue; }
            if (character == ')') { if (parentheses == 0) throw Unsupported("The inline CSS declaration has an unmatched parenthesis."); parentheses--; continue; }
            if (character == '[') { brackets++; continue; }
            if (character == ']') { if (brackets == 0) throw Unsupported("The inline CSS declaration has an unmatched bracket."); brackets--; continue; }
            if (character == ';' && parentheses == 0 && brackets == 0) return TrimCssSpaceEnd(text, start, index);
        }
        if (quote != '\0' || parentheses != 0 || brackets != 0)
            throw Unsupported("The inline CSS declaration has an ambiguous value boundary.");
        return TrimCssSpaceEnd(text, start, text.Length);
    }

    private static int TrimCssSpaceEnd(string text, int start, int end)
    {
        while (end > start && text[end - 1] is ' ' or '\t' or '\r' or '\n' or '\f') end--;
        return end;
    }

    private static bool GetBooleanProperty(CompiledNodeDefinition node, string key, bool fallback)
    {
        CompiledPropertyValue? property = node.Properties.FirstOrDefault(item => item.Key == key);
        return property is { Value.Kind: CompiledValueKind.Boolean, Value.Value: bool value } ? value : fallback;
    }

    private static int FindParent(CompiledUiDescription model, int child)
    {
        int parent = -1;
        for (int index = 0; index < model.Nodes.Count; index++)
            if (model.Nodes[index].Content.OfType<CompiledContent.Node>().Any(item => item.Index == child))
            {
                if (parent >= 0) throw Unsupported("The compiled node has multiple parents.");
                parent = index;
            }
        return parent;
    }

    internal static void RejectAuthoredMenuEdit(CompiledUiDescription model, int index)
    {
        if (IsAuthoredMenuNode(model, index))
            throw Unsupported("Authored menu structure is source-edited; edit its HTML instead of changing it through a generic visual operation.");
    }

    internal static bool IsAuthoredMenuNode(CompiledUiDescription model, int index)
    {
        if ((uint)index >= (uint)model.Nodes.Count) return false;
        for (int current = index; current >= 0; current = FindParent(model, current))
        {
            CompiledNodeDefinition node = model.Nodes[current];
            if (node.Properties.Any(property => property.Key is "authored-menu" or "authored-menu-layout"))
                return true;
            if (current == model.RootNodeIndex) break;
        }
        return false;
    }

    private static bool ContainsDirectChild(HtmlUiCompiler.Element parent, HtmlUiCompiler.Element child) =>
        parent.Content.OfType<HtmlUiCompiler.Element>().Any(item => ReferenceEquals(item, child));

    private static string FormatInsertedSibling(string source, int anchorOffset, string markup)
    {
        int lineStart = source.LastIndexOf('\n', Math.Max(0, anchorOffset - 1)) + 1;
        string indentation = source[lineStart..anchorOffset];
        if (indentation.Any(character => character is not (' ' or '\t')) || anchorOffset == lineStart && source.Length == 0)
            return markup;
        bool hasCrLf = lineStart >= 2 && source[lineStart - 1] == '\n' && source[lineStart - 2] == '\r';
        string newline = hasCrLf ? "\r\n" : "\n";
        return newline + indentation + markup;
    }

    private static string NormalizeCaption(string text)
    {
        var result = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char character in text)
        {
            if (character is ' ' or '\t' or '\r' or '\n' or '\f') { pendingSpace = result.Length > 0; continue; }
            if (pendingSpace) result.Append(' ');
            result.Append(character);
            pendingSpace = false;
        }
        return result.ToString();
    }

    private static void ValidateText(string value, string parameter)
    {
        for (int index = 0; index < value.Length; index++)
        {
            int scalar = value[index];
            if (char.IsHighSurrogate(value[index]))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                    throw new ArgumentException("Text must contain well-formed UTF-16.", parameter);
                scalar = char.ConvertToUtf32(value[index], value[++index]);
            }
            else if (char.IsLowSurrogate(value[index])) throw new ArgumentException("Text must contain well-formed UTF-16.", parameter);
            if (scalar == 0 || scalar is >= 1 and <= 8 or 11 or >= 14 and <= 31 or >= 0x7f and <= 0x9f ||
                scalar is >= 0xfdd0 and <= 0xfdef || (scalar & 0xffff) is 0xfffe or 0xffff)
                throw new ArgumentException("Text contains a disallowed control or Unicode noncharacter.", parameter);
        }
    }

    private static string EncodeText(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string EncodeAttribute(string value) => EncodeText(value)
        .Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);

    private static string Replace(string source, int offset, int length, string replacement)
    {
        if (offset < 0 || length < 0 || offset > source.Length - length) throw Unsupported("A source span is outside the input.");
        return string.Concat(source.AsSpan(0, offset), replacement, source.AsSpan(offset + length));
    }

    private static InvalidDataException Unsupported(string message) => new(message);
}
