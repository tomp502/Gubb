using System.Text.Json;
using System.Text.Json.Serialization;
using Gubb.Compilation;

namespace Gubb.Html;

internal static class HtmlCustomDataGenerator
{
    private static readonly string[] InputTypes = ["text", "password", "number", "range", "button", "checkbox", "radio"];

    private static readonly string[] BindingSlots =
    [
        "caption", "command", "command-parameter", "items", "selected-item", "selected-value", "selected-row-key",
        "enabled", "text", "source", "source-path", "checked", "value", "visible"
    ];

    internal static string GenerateJson()
    {
        var tags = new List<Tag>();
        foreach (StockControlTag stock in StockControlTags.All)
        {
            string title = stock.Name["gubb-".Length..].Replace('-', ' ');
            tags.Add(CreateTag(stock.Name, stock.Kind, $"Gubb {title}. Use an explicit closing tag. The gubb- prefix is reserved for stock controls.",
                HtmlControlSettings.Stock(stock.Kind)));
        }

        foreach (var (name, kind) in HtmlControlSettings.HtmlTags)
        {
            tags.Add(name == "input" ? CreateInput() :
                CreateTag(name, kind, $"Gubb settings for <{name}>.", HtmlControlSettings.Html(name, kind)));
        }

        tags.Add(new Tag("gubb-column", "A direct child of a bound gubb-data-grid.",
        [
            new("header", "Column heading in display order."),
            new("width", "Positive column width in pixels."),
            new("binding", "Override the model property for this column."),
            new("editor", "Cell editor for this column.", [new("text"), new("checkbox"), new("fixed-choice")])
        ]));
        tags.Add(new Tag("gubb-item-template", "One card choice inside a panel with bind-items.",
            [new("src", "Compiled card resource name ending in .gubb.")]));

        return JsonSerializer.Serialize(new CustomData(tags), new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        }) + Environment.NewLine;
    }

    // HTML custom data has one list per tag. Keep the applicable input types
    // alongside each entry so the project editor can narrow that list.
    private static Tag CreateInput()
    {
        var settings = new List<(string Type, Attribute Attribute)>();
        foreach (string type in InputTypes)
        {
            string kind = HtmlControlSettings.InputKind(type);
            var attributes = HtmlControlSettings.Html("input", type == "number" ? "integer" : kind);
            foreach (var attribute in CreateTag("input", kind, string.Empty, attributes).Attributes)
                settings.Add((type, attribute));
        }

        var choices = settings.GroupBy(entry => entry.Attribute.Name)
            .Select(group => group.First().Attribute with { GubbInputTypes = group.Select(entry => entry.Type).ToArray() })
            .ToArray();
        return new Tag("input", "Gubb settings depend on the input type.", choices);
    }

    private static Tag CreateTag(string name, string kind, string description, ReadOnlySpan<string> settings)
    {
        var attributes = new List<Attribute>();
        foreach (string setting in settings)
            attributes.Add(new Attribute(setting, AttributeDescription(setting), AttributeValues(setting, name, kind)));

        if (kind == "datagrid")
            attributes.Add(new Attribute("bind-columns", "The model property that supplies the column definitions for bind-items."));
        if (name == "div")
        {
            attributes.Add(new Attribute("gubb-model", "The fully qualified C# model type on the root element."));
            attributes.Add(new Attribute("gubb-include", "A project-relative HTML partial."));
            attributes.Add(new Attribute("gubb-bind-model", "A property supplying the included partial's model."));
            attributes.Add(new Attribute("gubb-component", "The registered control key. A named placement can use its HTML alias instead."));
            attributes.Add(new Attribute("gubb-item-template", "The compiled card to repeat for each item."));
            attributes.Add(new Attribute("bind-items", "A collection of models for the repeated cards."));
        }

        foreach (string slot in BindingSlots)
        {
            string defaultMode = HtmlBindingPlan.DefaultModeForSlot(slot);
            if (Supports(defaultMode))
                attributes.Add(new Attribute($"bind-{slot}", $"Bind {slot} to a model property. Defaults to {defaultMode}."));
            if (Supports("one-way"))
                attributes.Add(new Attribute($"bind-{slot}.one-way", $"Read {slot} from the model without writing changes back."));
            if (Supports("two-way"))
                attributes.Add(new Attribute($"bind-{slot}.two-way", $"Keep {slot} and the model property in step."));

            bool Supports(string mode) =>
                HtmlBindingPlan.TryResolveTargetKind(slot, kind, mode, out _);
        }
        return new Tag(name, description, attributes);
    }

    private static Value[]? AttributeValues(string name, string tag, string kind) => name switch
    {
        "is-tab-stop" or "is-enabled" or "is-expanded" or "check-boxes" or "horizontal-scroll-bar" or
            "is-checked" or "overflow" or "show-close-buttons" or "allow-reordering" => [new("true"), new("false")],
        "orientation" when kind == "scrollbar" => [new("horizontal"), new("vertical")],
        "orientation" when kind == "splitcontainer" => [new("left-right"), new("top-bottom")],
        "collapsed-pane" => [new("none"), new("first"), new("second")],
        "picker-mode" when kind is "datepicker" or "timepicker" => [new("masked")],
        "time-precision" when kind == "timepicker" => [new("minutes"), new("seconds")],
        "type" when tag == "input" => InputTypes.Select(type => new Value(type)).ToArray(),
        "type" when tag == "button" || kind == "splitbutton" => [new("button")],
        _ => null
    };

    private static string AttributeDescription(string name) => name switch
    {
        "viewport-height" => "A positive viewport height in CSS pixels. Omit this attribute to let the runtime choose automatically.",
        "on-click" => "The application event handler key invoked when the control is clicked.",
        "on-text-changed" => "The application event handler key invoked when text changes.",
        "on-selection-changed" => "The application event handler key invoked when selection changes.",
        "on-value-changed" => "The application event handler key invoked when the value changes.",
        _ => $"The {name} attribute supported by the Gubb HTML compiler."
    };

    private sealed record CustomData(IReadOnlyList<Tag> Tags, double Version = 1.1);
    private sealed record Tag(string Name, string Description, IReadOnlyList<Attribute> Attributes);
    private sealed record Attribute(string Name, string Description, Value[]? Values = null, string[]? GubbInputTypes = null);
    private sealed record Value(string Name, string? Description = null);
}