using System.Text.Json;
using System.Text.Json.Serialization;
using Gubb.Html;

namespace Gubb.Compilation;

// The producer stores declarations only. The consumer checks them against the decoded
// controls and generates a helper for the resource in its own assembly.
internal sealed record CardBuildData(string BindingClass, FormBindings Bindings)
{
    // A library can expose its own Visible property. Preserve a host binding on import.
    internal const string HostVisibilitySlot = "$host.visible";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 16
    };

    internal static byte[] Encode(CompiledUiDescription description, HtmlBindingPlan? plan, string? bindingClass)
    {
        if (plan is null || bindingClass is null || !CanExport(plan.Declarations) ||
            plan.Partials.Any(partial => !CanExport(partial.Declarations)))
        {
            using var ordinary = CompiledUiCodec.Encode(description);
            return ordinary.ToArray();
        }

        var bindings = new FormBindings(plan.ModelType, Location(plan.ModelFile, plan.ModelLine, plan.ModelColumn),
            plan.Declarations.Select(Export).ToArray())
        {
            Placements = plan.Partials.Select(partial => new FormBindingPlacement(partial.RootId, partial.ModelMember,
                Location(partial.SelectorFile, partial.SelectorLine, partial.SelectorColumn), partial.ModelType,
                Location(partial.ModelFile, partial.ModelLine, partial.ModelColumn),
                partial.Declarations.Select(Export).ToArray())).ToArray()
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new CardBuildData(bindingClass, bindings), Options);
        using var encoded = CompiledUiCodec.Encode(description, bindingDeclarations: bytes);
        return encoded.ToArray();

        // A grid, list or option projection needs its original compiler. Do not export a partial plan.
        static bool CanExport(IReadOnlyList<HtmlBindingPlan.Declaration> declarations) =>
            declarations.All(item => item.Grid is null && item.Projection is null && item.Options is null &&
                item.TargetKind is not ("listbox-selection" or "datagrid-selection-item" or "datagrid-selection-row-key"
                    or "dropdown-selection-item" or "dropdown-selection-value"));
    }

    private static FormSourceLocation Location(string file, int line, int column) =>
        new(Path.GetFileName(file.Replace('\\', '/')), line, column);

    private static FormBinding Export(HtmlBindingPlan.Declaration declaration)
    {
        string slot = declaration.TargetKind switch
        {
            _ when declaration.Export is not null => HtmlBindingPlan.TemplateActionBindingSlot(declaration.Export.Name),
            "repeat" => "items",
            "label" => "text",
            "image-source" => "source",
            "image-path" => "source-path",
            "button-caption" => "caption",
            "button-command" => "command",
            "button-command-parameter" => "command-parameter",
            "checkbox" => "checked",
            "textbox" or "integer" or "textarea" or "slider" or "datepicker" or "rating" => "value",
            "enabled" => "enabled",
            "visible" => HostVisibilitySlot,
            "class" => "class." + declaration.ClassToken,
            "component-property" => declaration.ComponentPropertyName!,
            _ => throw new InvalidDataException($"Cannot export a '{declaration.TargetKind}' binding.")
        };
        return new FormBinding(declaration.TargetId, slot, declaration.PropertyName, declaration.Mode,
            Location(declaration.File, declaration.Line, declaration.Column))
        {
            Integer = declaration.Integer,
            Choices = declaration.Choices?.Select(choice => new FormCardChoice(choice.Card.ResourceName,
                Location(choice.Source.File, choice.Source.Line, choice.Source.Column))).ToArray()
        };
    }

    internal static (CompiledUiDescription Description, CardBuildData? Data) Read(Stream stream)
    {
        CardBuildData? data = null;
        CompiledUiDescription description = CompiledUiCodec.ReadForBuild(stream, bytes =>
        {
            try
            {
                data = JsonSerializer.Deserialize<CardBuildData>(bytes.Span, Options);
                if (data?.Bindings is null || string.IsNullOrWhiteSpace(data.BindingClass))
                    throw new InvalidDataException("A compiled card needs a binding class and model declarations.");
            }
            catch (JsonException error)
            {
                throw new InvalidDataException($"Invalid compiled binding declarations: {error.Message}", error);
            }
        });
        return (description, data);
    }

    internal HtmlBindingPlan Validate(CompiledUiDescription description, string resourceName,
        GubbComponentDeclarations? components, Func<string, CompiledUiDescription?>? resolveComponent = null,
        Func<string, HtmlBindingPlan.Card>? resolveCard = null)
    {
        var plan = FormBuildResult.CreateBindingPlan(description, Bindings,
            componentDeclarations: components, resolveComponentResource: resolveComponent, resolveCard: resolveCard,
            compiledCard: true);
        plan.ValidateBindingClass(BindingClass, resourceName);
        return plan;
    }
}
