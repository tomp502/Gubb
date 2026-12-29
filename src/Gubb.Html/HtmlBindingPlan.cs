using System.Globalization;
using System.Text;
using Gubb.Compilation;

namespace Gubb.Html;

internal sealed class HtmlBindingPlan(string rootId, string modelType, string modelFile, int modelLine, int modelColumn,
    IReadOnlyList<HtmlBindingPlan.Declaration> declarations, IReadOnlyList<HtmlBindingPlan.Partial>? partials = null)
{
    internal string RootId { get; } = rootId;
    internal string ModelType { get; } = modelType;
    internal string ModelFile { get; } = modelFile;
    internal int ModelLine { get; } = modelLine;
    internal int ModelColumn { get; } = modelColumn;
    internal IReadOnlyList<Declaration> Declarations { get; } = Array.AsReadOnly(declarations.ToArray());
    internal IReadOnlyList<Partial> Partials { get; } = Array.AsReadOnly((partials ?? []).ToArray());

    internal sealed record TemplateFieldBinding(string FieldName, string PropertyName);
    internal sealed record TemplateProjection(string PrimaryField, IReadOnlyList<TemplateFieldBinding> Fields);
    internal sealed record TemplateExport(string Name, string TargetId, string ControlKind, string Property, string TargetKind);
    internal sealed record IntegerBounds(int? Minimum, int? Maximum)
    {
        internal static IntegerBounds Parse(string? minimum, string? maximum)
        {
            int? min = ReadLimit(minimum, "minimum");
            int? max = ReadLimit(maximum, "maximum");
            if (min > max)
                throw new InvalidDataException("The minimum must not exceed the maximum.");
            return new(min, max);
        }

        private static int? ReadLimit(string? text, string name)
        {
            if (text is null)
                return null;
            if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
                return value;

            throw new InvalidDataException($"The {name} must be a whole number in the Int32 range.");
        }
    }

    // Only a repeat supplies the item and, where requested, the model supplying the collection.
    internal sealed record ItemContext(string[] ParentCommands)
    {
        internal static ItemContext? From(IEnumerable<Declaration> bindings)
        {
            var commands = new List<string>();
            bool needsItem = false;
            foreach (var binding in bindings)
            {
                needsItem |= binding.IsItemParameter;
                if (binding.ParentCommand is { } name && !commands.Contains(name))
                    commands.Add(name);
            }
            return needsItem || commands.Count != 0 ? new(commands.ToArray()) : null;
        }
    }

    internal Card ToCard(string resourceName, string bindingClass) =>
        new(resourceName, ModelType, bindingClass, Context);

    private ItemContext? Context => ItemContext.From(Declarations.Concat(Partials.SelectMany(partial => partial.Declarations)));

    internal sealed record Card(string ResourceName, string ModelType, string BindingClass, ItemContext? Context = null)
    {
        internal string ModelName => ModelType.StartsWith("global::", StringComparison.Ordinal) ? ModelType[8..] : ModelType;

        internal static Card Resolve(string file, string reference, Func<string, string, Card>? resolve)
        {
            if (string.IsNullOrWhiteSpace(reference) || Path.IsPathRooted(reference) || reference.Contains('\\') ||
                !reference.EndsWith(".gubb", StringComparison.OrdinalIgnoreCase) ||
                reference.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidDataException("An item template must name a relative .gubb file using forward slashes.");
            if (resolve is null)
                throw new InvalidDataException("A repeated card requires the form compiler's project asset resolver.");
            return resolve(file, reference);
        }
    }

    internal sealed record CardChoice(Card Card, FormSourceLocation Source);

    internal sealed record Declaration(string TargetId, string TargetKind, string PropertyName, string Mode,
        string File, int Line, int Column, TemplateProjection? Projection = null, TemplateExport? Export = null,
        string? ComponentPropertyName = null, string? ComponentTypeName = null, string? ComponentDescriptorName = null,
        FormOptionProjection? Options = null, FormDataGridProjection? Grid = null, IntegerBounds? Integer = null,
        string? ClassToken = null, Card? RepeatedCard = null, IReadOnlyList<CardChoice>? Choices = null)
    {
        internal string? ParentCommand => TargetKind == "button-command" && PropertyName.StartsWith(ParentPrefix, StringComparison.Ordinal)
            ? PropertyName[ParentPrefix.Length..] : null;
        internal bool IsItemParameter => TargetKind == "button-command-parameter" && PropertyName == "$item";
    }

    private const string ParentPrefix = "$parent.";

    internal static bool IsBindingOperand(string kind, string? slot, string value)
    {
        if (IsIdentifier(value))
            return true;
        if (kind != "button")
            return false;
        if (slot == "command-parameter")
            return value == "$item";

        return slot == "command" && value.StartsWith(ParentPrefix, StringComparison.Ordinal) &&
            IsIdentifier(value[ParentPrefix.Length..]);
    }

    internal sealed record Partial(string RootId, string ModelMember, string ModelType, string ModelFile, int ModelLine, int ModelColumn,
        string SelectorFile, int SelectorLine, int SelectorColumn, IReadOnlyList<Declaration> Declarations);

    internal static bool TryResolveTemplateExport(CompiledUiDescription description, string slot,
        out TemplateExport? export, out string? error)
        => TryResolveTemplateExport(description, slot, out export, out error, out _);

    internal static bool TryResolveTemplateExport(CompiledUiDescription description, string slot,
        out TemplateExport? export, out string? error, out bool declared)
    {
        ArgumentNullException.ThrowIfNull(description);
        if (!IsTemplateBindingSlot(slot))
        {
            export = null;
            error = $"Binding slot '{slot}' is not a lowercase kebab-case name.";
            declared = false;
            return false;
        }
        var matches = description.Nodes.SelectMany(node => node.Properties.Where(property =>
                property.Key is "component-property-value" or "component-property-placeholder" or "component-action-click")
            .Select(property => (Node: node, Name: (string)property.Value.Value!)))
            .Where(item => string.Equals(TemplateActionBindingSlot(item.Name), slot, StringComparison.Ordinal)).ToArray();
        string exportName = matches.Length == 1 ? matches[0].Name : slot;
        declared = matches.Length != 0;
        if (matches.Length != 1)
        {
            export = null;
            error = matches.Length == 0
                ? $"Compiled component does not declare export '{exportName}'."
                : $"Compiled component declares export '{exportName}' more than once.";
            return false;
        }
        string controlKind = matches[0].Node.Kind switch
        {
            "textbox" => "textbox",
            "button" => "button",
            _ => ""
        };
        if (controlKind.Length == 0 || matches[0].Node.Id is null)
        {
            export = null;
            error = $"Compiled component export '{exportName}' has no supported typed target.";
            return false;
        }
        string metadataKey = matches[0].Node.Properties.Single(property =>
            (property.Key is "component-property-value" or "component-property-placeholder" or "component-action-click") &&
            string.Equals(property.Value.Value as string, exportName, StringComparison.Ordinal)).Key;
        string targetKind = metadataKey switch
        {
            "component-property-value" => "textbox",
            "component-property-placeholder" => "template-placeholder",
            _ => "button-command"
        };
        export = new TemplateExport(exportName, matches[0].Node.Id!, controlKind, metadataKey, targetKind);
        error = null;
        return true;
    }

    internal static string? TemplateExportNameConflict(string exportName, bool html)
    {
        string slot = CanonicalBindingSlot(ComponentBindingSpelling.ToBindingName(exportName));
        bool reserved = html ? ComponentBindingSpelling.IsHtmlHostSlot(slot) : slot == "enabled";
        if (!reserved) return null;

        return $"Compiled component export '{exportName}' conflicts with the inherited {slot} binding. Rename the export to 'Content{exportName}'.";
    }

    internal static bool TryValidateTemplateExportNames(CompiledUiDescription description, out string? error, bool html = false)
    {
        ArgumentNullException.ThrowIfNull(description);
        string? errorMessage = description.Nodes.SelectMany(node => node.Properties)
            .Where(property => property.Key is "component-property-value" or "component-property-placeholder" or "component-action-click")
            .Select(property => (string)property.Value.Value!)
            .Select(name => TemplateExportNameConflict(name, html))
            .FirstOrDefault(message => message is not null);
        error = errorMessage;
        return errorMessage is null;
    }

    internal static bool TryResolveTemplateBindingMode(TemplateExport export, string? requestedMode,
        out string mode, out string? error)
    {
        ArgumentNullException.ThrowIfNull(export);
        bool editableValue = export.Property == "component-property-value";
        mode = requestedMode is null or "default" ? (editableValue ? "two-way" : "one-way") : requestedMode;
        if ((mode is "one-way" or "two-way") && (editableValue || mode == "one-way"))
        {
            error = null;
            return true;
        }
        error = editableValue
            ? "A value export supports only one-way or two-way mode."
            : "Placeholder and action exports support only one-way mode.";
        return false;
    }

    internal static bool IsTemplateBindingSlot(string slot)
    {
        if (string.IsNullOrEmpty(slot) || slot[0] == '-' || slot[^1] == '-') return false;
        bool needsCharacter = true;
        foreach (char character in slot)
        {
            if (character == '-')
            {
                if (needsCharacter) return false;
                needsCharacter = true;
                continue;
            }
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9')) return false;
            needsCharacter = false;
        }
        return !needsCharacter;
    }

    internal static string TemplateActionBindingSlot(string actionName)
        => ComponentBindingSpelling.ToBindingName(actionName);

    internal static IReadOnlyList<string> MissingTemplateActionSlots(CompiledUiDescription description,
        IReadOnlySet<string> providedSlots)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(providedSlots);
        return description.Nodes.SelectMany(node => node.Properties)
            .Where(property => property.Key == "component-action-click")
            .Select(property => TemplateActionBindingSlot((string)property.Value.Value!))
            .Where(slot => !providedSlots.Contains(slot))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static bool TryResolveTargetKind(string slot, string controlKind, string mode, out string targetKind)
    {
        targetKind = (slot, controlKind, mode) switch
        {
            ("caption", "button", "one-way") => "button-caption",
            ("command", "button", "one-way") => "button-command",
            ("command-parameter", "button", "one-way") => "button-command-parameter",
            ("items", "listbox", "one-way") => "listbox-items",
            ("selected-item", "listbox", "two-way") => "listbox-selection",
            ("items", "select", "one-way") => "dropdown-items",
            ("selected-item", "select", "two-way") => "dropdown-selection-item",
            ("selected-value", "select", "two-way") => "dropdown-selection-value",
            ("items", "datagrid", "one-way") => "datagrid-items",
            ("selected-item", "datagrid", "two-way") => "datagrid-selection-item",
            ("selected-row-key", "datagrid", "two-way") => "datagrid-selection-row-key",
            ("item", "template", "one-way") => "template-item",
            ("enabled", _, "one-way") => "enabled",
            ("text", "label", "one-way") => "label",
            ("source", "image", "one-way") => "image-source",
            ("source-path", "image", "one-way") => "image-path",
            ("checked", "checkbox", _) => "checkbox",
            ("value", "textbox", _) => "textbox",
            ("value", "textarea", _) => "textarea",
            ("value", "slider", _) => "slider",
            ("value", "rating", _) => "rating",
            ("value", "datepicker", _) => "datepicker",
            ("visible", _, "one-way") => "visible",
            _ => ""
        };
        return targetKind.Length != 0;
    }

    internal static string DefaultModeForSlot(string slot) =>
        slot is "value" or "checked" or "selected-item" or "selected-value" or "selected-row-key" ? "two-way" : "one-way";

    internal static string? ClassBindingError(string token, string? classes, FormWrapper? wrapper = null,
        string? placement = null)
    {
        if (token.Any(char.IsWhiteSpace) || !CssCompiler.IsLiteralClassName(token))
            return "Bind exactly one CSS class name without escapes, spaces or a direction.";
        if (wrapper?.VisualClasses.Contains(token, StringComparer.Ordinal) == true)
            return $"Wrapper placement '{placement ?? "wrapper"}' already supplies class '{token}'. Rename the bound class.";
        if (classes?.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries)
                .Contains(token, StringComparer.Ordinal) == true)
            return $"Class '{token}' is already supplied on this element.";
        return null;
    }

    internal static bool TryParseBindingAttribute(string attributeName, out string slot, out string? direction, out string? error)
    {
        const string prefix = "bind-";
        slot = "";
        direction = null;
        error = null;
        if (!attributeName.StartsWith(prefix, StringComparison.Ordinal)) return false;

        string target = attributeName[prefix.Length..];
        int modifierOffset = target.IndexOf('.');
        if (modifierOffset >= 0)
        {
            if (modifierOffset != target.LastIndexOf('.'))
            {
                error = "A binding accepts one terminal .one-way or .two-way modifier.";
                return false;
            }

            direction = target[(modifierOffset + 1)..];
            if (direction is not ("one-way" or "two-way"))
            {
                error = "A binding modifier must be exactly .one-way or .two-way.";
                return false;
            }
            target = target[..modifierOffset];
        }

        if (target.Length == 0 || !IsBindingName(target))
        {
            error = "A binding name must contain one lower-case hyphenated property name.";
            return false;
        }

        slot = CanonicalBindingSlot(target);
        return true;
    }

    internal static string CanonicalBindingSlot(string slot) => ComponentBindingSpelling.CanonicalSlot(slot);

    internal static bool TryResolveComponentBinding(GubbComponentDeclaration component, string bindingName,
        string? requestedMode, out GubbBindableProperty? property, out string mode, out string? error)
        => GubbComponentDeclarations.TryResolveBinding(component, bindingName, requestedMode, out property, out mode, out error);

    internal static bool TryResolveComponentBinding(GubbComponentDeclaration component, string bindingName,
        string? requestedMode, out GubbBindableProperty? property, out string mode, out string? error, out bool declared)
        => GubbComponentDeclarations.TryResolveBinding(component, bindingName, requestedMode, out property, out mode, out error, out declared);

    internal static bool IsBindingName(string value)
    {
        if (value.Length == 0 || value[0] is < 'a' or > 'z') return false;
        bool previousSeparator = false;
        foreach (char character in value)
        {
            if (character == '-')
            {
                if (previousSeparator) return false;
                previousSeparator = true;
                continue;
            }
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_')) return false;
            previousSeparator = false;
        }
        return !previousSeparator;
    }

    internal string GenerateCSharp(string bindingClass, string? resourceName = null)
    {
        (string className, string classNamespace) = GetBindingClassParts(bindingClass, resourceName);
        string modelTypeName = ModelType.StartsWith("global::", StringComparison.Ordinal) ? ModelType[8..] : ModelType;
        string modelType = "global::" + string.Join('.', modelTypeName.Split('.').Select(EscapeIdentifier));
        ItemContext? context = Context;
        string itemBindName = UniqueName("BindItem", [className]);
        var generatedNames = new HashSet<string>(StringComparer.Ordinal) { className };
        string stateName = UniqueName("__GubbBindingLifetime", generatedNames);
        string tableName = UniqueName("__gubbBindingInstances", generatedNames);
        string ensureTargetName = UniqueName("__GubbEnsureBindingTarget", generatedNames);
        string ensureScopeName = UniqueName("__GubbEnsureBindingScope", generatedNames);
        string setupFlagName = UniqueName("__gubbBindingSetupInProgress", generatedNames);
        string replacementTypeName = UniqueName("ReplacementAttachment", generatedNames);
        string replaceableBindName = UniqueName("BindReplaceable", generatedNames);
        string diagnosticsBindName = UniqueName("BindWithDiagnostics", generatedNames);
        string diagnosticsReplaceableBindName = UniqueName("BindReplaceableWithDiagnostics", generatedNames);
        string bindCoreName = UniqueName("__GubbBindCore", generatedNames);
        string draftBindCoreName = UniqueName("__GubbBindDraftCore", generatedNames);
        static string SafeIdentifier(string value)
        {
            var result = new StringBuilder(value.Length);
            foreach (char character in value) result.Append(IdentifierPart(character) ? character : '_');
            return result.ToString();
        }
        var partialReplaceNames = Partials.Select(partial =>
            (Partial: partial, Method: UniqueName("BindPartial_" + SafeIdentifier(partial.RootId), generatedNames),
                ReplaceMethod: UniqueName("TryReplacePartial_" + SafeIdentifier(partial.ModelMember), generatedNames),
                Group: "partial:" + partial.RootId)).ToArray();
        // Partial declarations belong at their Include in the calling form, regardless of setup order.
        var positions = Declarations.Select(item => (Scope: RootId, Item: item, item.Line, item.Column))
            .Concat(Partials.SelectMany(partial => partial.Declarations.Select(item =>
                (Scope: partial.RootId, Item: item, Line: partial.SelectorLine, Column: partial.SelectorColumn))));
        var editPositions = positions
            .Where(entry => entry.Item.TargetKind is "datagrid-items" or "repeat" ||
                entry.Item.Mode == "two-way" && entry.Item.TargetKind is "textbox" or "integer")
            .OrderBy(entry => entry.Line)
            .ThenBy(entry => entry.Column)
            .Select((entry, index) => (Key: (entry.Scope, entry.Item), Index: index))
            .ToDictionary(item => item.Key, item => item.Index);

        var itemsBindingNames = new Dictionary<(string ScopeRoot, string TargetId), string>();
        for (int i = 0; i < Declarations.Count; i++)
            if (IsItemsBinding(Declarations[i].TargetKind))
                itemsBindingNames.Add((RootId, Declarations[i].TargetId), ItemsBindingVariable(Declarations[i].TargetKind, "root", i));
        for (int p = 0; p < Partials.Count; p++)
        for (int i = 0; i < Partials[p].Declarations.Count; i++)
            if (IsItemsBinding(Partials[p].Declarations[i].TargetKind))
                itemsBindingNames.Add((Partials[p].RootId, Partials[p].Declarations[i].TargetId),
                    ItemsBindingVariable(Partials[p].Declarations[i].TargetKind, "partial_" + p, i));

        static IEnumerable<int> BindingOrder(IReadOnlyList<Declaration> items)
            => Enumerable.Range(0, items.Count).OrderBy(index => IsItemsBinding(items[index].TargetKind) ? 0 : 1);
        static bool IsItemsBinding(string targetKind) => targetKind is "listbox-items" or "dropdown-items" or "datagrid-items";
        static string ItemsBindingVariable(string targetKind, string scope, int index) => targetKind switch
        {
            "listbox-items" => "templateItems_" + scope + "_" + index,
            "dropdown-items" => "dropDownItems_" + scope + "_" + index,
            "datagrid-items" => "gridItems_" + scope + "_" + index,
            _ => throw new InvalidOperationException("An items binding variable requires an items target.")
        };
        static string ControlType(Declaration declaration) => declaration.TargetKind == "component-property"
            ? "global::" + string.Join('.', declaration.ComponentTypeName!.Split('.').Select(EscapeIdentifier))
            : declaration.TargetKind switch
            {
                "label" => "global::Gubb.Controls.Label",
                "image-source" or "image-path" => "global::Gubb.Controls.Image",
                "button-caption" => "global::Gubb.Controls.Button",
                "button-command" => "global::Gubb.Controls.Button",
                "button-command-parameter" => "global::Gubb.Controls.Button",
                "listbox-items" => "global::Gubb.Controls.ListBox",
                "listbox-selection" => "global::Gubb.Controls.ListBox",
                "dropdown-items" => "global::Gubb.Controls.DropDownList",
                "dropdown-selection-item" => "global::Gubb.Controls.DropDownList",
                "dropdown-selection-value" => "global::Gubb.Controls.DropDownList",
                "datagrid-items" => "global::Gubb.Controls.DataGrid",
                "datagrid-selection-item" => "global::Gubb.Controls.DataGrid",
                "datagrid-selection-row-key" => "global::Gubb.Controls.DataGrid",
                "template-item" => "global::Gubb.Ui.UiElement",
                "enabled" => "global::Gubb.Ui.UiElement",
                "visible" or "class" or "repeat" => "global::Gubb.Ui.UiElement",
                "template-placeholder" => "global::Gubb.Controls.TextBox",
                "textbox" or "integer" => "global::Gubb.Controls.TextBox",
                "textarea" => "global::Gubb.Controls.TextEditor",
                "checkbox" => "global::Gubb.Controls.CheckBox",
                "slider" => "global::Gubb.Controls.Slider",
                "rating" => "global::Gubb.Controls.Rating",
                "datepicker" => "global::Gubb.Controls.DatePicker",
                _ => throw new InvalidOperationException()
            };
        string requireInteger = UniqueName("__GubbRequireInt32", generatedNames);

        string BindingExpression(Declaration declaration, string target, string model, string ownerCurrent,
            string faultCallback)
        {
            string property = EscapeIdentifier(declaration.PropertyName), name = Literal(declaration.PropertyName);
            string callbackArgument = ", " + faultCallback;
            if (declaration.ClassToken is { } token)
            {
                string cssClass = Literal(token);
                return $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, " +
                    $"(t, v) => {{ if (v) t.AddClass({cssClass}); else t.RemoveClass({cssClass}); }}, {ownerCurrent}{callbackArgument})";
            }
            if (declaration.Integer is { } bounds)
            {
                // Pass the inferred member type by reference so C# cannot widen a short or byte to Int32.
                string getter = $"m => {{ var value = m.{property}; return {requireInteger}(in value); }}";
                if (declaration.Mode == "one-way")
                    return $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, {getter}, " +
                        $"(t, v) => t.Text = v.ToString(global::System.Globalization.CultureInfo.InvariantCulture), {ownerCurrent}{callbackArgument})";

                string min = bounds.Minimum?.ToString(CultureInfo.InvariantCulture) ?? "null";
                string max = bounds.Maximum?.ToString(CultureInfo.InvariantCulture) ?? "null";
                return $"global::Gubb.Controls.UiBinding.BindIntegerOwned({target}, {model}, {name}, {getter}, " +
                    $"(m, v) => m.{property} = v, {ownerCurrent}{callbackArgument}, {min}, {max})";
            }
            if (declaration.TargetKind == "component-property")
            {
                string targetProperty = EscapeIdentifier(declaration.ComponentPropertyName!);
                string setter = $"(t, v) => t.{targetProperty} = v";
                if (declaration.Mode == "two-way")
                {
                    string descriptor = EscapeIdentifier(declaration.ComponentDescriptorName!);
                    return $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::{string.Join('.', declaration.ComponentTypeName!.Split('.').Select(EscapeIdentifier))}.{descriptor}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})";
                }
                return $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, {setter}, {ownerCurrent}{callbackArgument})";
            }
            return declaration.TargetKind switch
            {
                "label" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v, {ownerCurrent}{callbackArgument})",
                "button-caption" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Caption = v, {ownerCurrent}{callbackArgument})",
                "enabled" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.IsEnabled = v, {ownerCurrent}{callbackArgument})",
                "image-source" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Source = v, {ownerCurrent}, {faultCallback})",
                "image-path" => $"global::Gubb.Controls.UiBinding.BindImagePathOwned({target}, {model}, {name}, m => m.{property}, {ownerCurrent}, {faultCallback})",
                "visible" => $"global::Gubb.Controls.UiBinding.BindVisibleOwned({target}, {model}, {name}, m => m.{property}, {ownerCurrent}, {faultCallback})",
                "textbox" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTextOwned({target}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "textbox" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v, {ownerCurrent}{callbackArgument})",
                "checkbox" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindCheckedOwned({target}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "checkbox" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => {{ if (t.IsChecked != v) t.IsChecked = v; }}, {ownerCurrent}{callbackArgument})",
                "slider" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.SliderValue, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "rating" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.RatingValue, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "textarea" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.TextEditorText, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "textarea" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v, {ownerCurrent}{callbackArgument})",
                "datepicker" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.DatePickerSelectedDate, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "datepicker" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.SelectedDate = v, {ownerCurrent}{callbackArgument})",
                _ => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Value = v, {ownerCurrent}{callbackArgument})"
            };
        }
        var draftDeclarations = new List<(string ScopeRoot, Declaration Declaration, string Member)>();
        var draftMemberNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (Declaration declaration in Declarations.Where(static declaration =>
                     declaration.TargetKind == "textbox" && declaration.Mode == "two-way"))
            draftDeclarations.Add((RootId, declaration, DraftMember(RootId, declaration.TargetId, declaration.Export?.Name)));
        foreach (Partial partial in Partials)
        foreach (Declaration declaration in partial.Declarations.Where(static declaration =>
                     declaration.TargetKind == "textbox" && declaration.Mode == "two-way"))
            draftDeclarations.Add((partial.RootId, declaration, DraftMember(partial.RootId, declaration.TargetId, declaration.Export?.Name)));
        var draftIndexes = draftDeclarations.Select((item, index) =>
                (item.ScopeRoot, item.Declaration.TargetId, item.Declaration.Export?.Name, index))
            .ToDictionary(static item => (item.ScopeRoot, item.TargetId, item.Name), static item => item.index);
        string optionsTypeName = UniqueName("DraftOptions", generatedNames);
        string attachmentTypeName = UniqueName("DraftAttachment", generatedNames);
        string DraftMember(string scopeRoot, string targetId, string? exportName)
        {
            string source = scopeRoot == RootId ? targetId : scopeRoot + "_" + targetId;
            if (exportName is not null) source += "_" + exportName;
            var name = new StringBuilder("Draft_");
            foreach (char character in source) name.Append(IdentifierPart(character) ? character : '_');
            return UniqueName(name.ToString(), draftMemberNames);
        }
        var b = new StringBuilder();
        b.AppendLine("#nullable enable");
        if (classNamespace.Length != 0) b.Append("namespace ").Append(classNamespace).AppendLine(";");
        b.AppendLine("internal static class " + className);
        b.AppendLine("{");
        if (Declarations.Any(item => item.Integer is not null) || Partials.Any(partial => partial.Declarations.Any(item => item.Integer is not null)))
            b.Append("    private static int ").Append(requireInteger).AppendLine("(in int value) => value;");

        bool hasOwnedCleanup = Declarations.Concat(Partials.SelectMany(static partial => partial.Declarations))
            .Any(static declaration => declaration.TargetKind is "button-command" or "button-command-parameter" or "listbox-items");
        if (hasOwnedCleanup)
        {
            b.AppendLine("    private sealed class BindingCleanup(global::System.Action cleanup) : global::System.IDisposable");
            b.AppendLine("    {");
            b.AppendLine("        private global::System.Action? action = cleanup;");
            b.AppendLine("        public void Dispose() { global::System.Action? current = action; action = null; current?.Invoke(); }");
            b.AppendLine("    }");
        }
        b.Append("    private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::Gubb.Ui.UiInstance, ").Append(stateName).Append("> ").Append(tableName).AppendLine(" = new();");
        b.Append("    internal sealed class ").Append(stateName).AppendLine(" : global::Gubb.Controls.IUiEditBinding, global::Gubb.Controls.IGeneratedEditReadiness");
        b.AppendLine("    {");
        b.AppendLine("        private readonly int thread = global::System.Environment.CurrentManagedThreadId;");
        b.AppendLine("        private global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<global::System.IDisposable>>? groups = new();");
        b.AppendLine("        private readonly global::System.Collections.Generic.List<string> order = new();");
        b.Append("        private bool Complete => partialModels.Count == ").Append(Partials.Count);
        if (Declarations.Count != 0)
            b.Append(" && HasGroup(\"root\")");
        b.AppendLine(";");
        b.AppendLine("""
                private readonly global::System.Collections.Generic.List<global::Gubb.Controls.GeneratedEdit> pendingEdits = new();
                private readonly global::System.Collections.Generic.Dictionary<string, object> partialModels = new();
                private int editRevision;

                internal void Add(string group, global::System.IDisposable item, global::Gubb.Ui.UiElement? control = null,
                    int index = 0, string? draftName = null)
                {
                    var current = groups;
                    if (current is null)
                    {
                        var retired = new global::System.ObjectDisposedException(GetType().Name);
                        try
                        {
                            item.Dispose();
                        }
                        catch (global::System.Exception cleanup)
                        {
                            throw new global::System.AggregateException(retired, cleanup);
                        }
                        throw retired;
                    }
                    if (!current.TryGetValue(group, out var owned))
                    {
                        owned = new();
                        current.Add(group, owned);
                        order.Add(group);
                    }
                    owned.Add(item);
                    if (control is null)
                        return;

                    // Grid items attach before selection. A replacement partial may attach after later fields.
                    var edit = new global::Gubb.Controls.GeneratedEdit(index, group, draftName, control, item);
                    int position = pendingEdits.Count;
                    while (position > 0 && pendingEdits[position - 1].Index > index)
                        position--;
                    pendingEdits.Insert(position, edit);
                    editRevision++;
                }

                internal bool HasDirtyDrafts(string? group = null)
                {
                    foreach (var item in pendingEdits)
                        if ((group is null || item.Group == group) && item.Pending)
                            return true;
                    return false;
                }

                private void VerifyUsable()
                {
                    if (global::System.Environment.CurrentManagedThreadId != thread)
                        throw new global::System.InvalidOperationException("Check edits on the creating UI thread.");
                    if (groups is null)
                        throw new global::System.ObjectDisposedException(GetType().Name);
                }

                public bool HasPendingEdits
                {
                    get
                    {
                        VerifyUsable();
                        return HasDirtyDrafts();
                    }
                }

                public bool IsReady
                {
                    get
                    {
                        if (!IsActive || !Complete)
                            return false;

                        foreach (var item in pendingEdits)
                            if (!item.IsReady)
                                return false;
                        return true;
                    }
                }

                public bool TryCommitEdits([global::System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out global::Gubb.Controls.UiEditError? error)
                {
                    VerifyUsable();
                    if (!Complete)
                    {
                        error = new(owner!, "Bind the model again before saving.");
                        return false;
                    }

                    int revision = editRevision;
                    return global::Gubb.Controls.GeneratedEdit.TryCommitEdits(pendingEdits, owner!, Current, out error);

                    bool Current()
                    {
                        return IsActive && revision == editRevision && Complete;
                    }
                }

                internal global::Gubb.Controls.UiTextDraftBinding? GetDraft(string name)
                {
                    foreach (var item in pendingEdits)
                        if (item.Name == name)
                            return item.Binding as global::Gubb.Controls.UiTextDraftBinding;
                    return null;
                }
        """);
        b.AppendLine("        internal void SetPartial(string group, object model) => partialModels[group] = model;");
        b.AppendLine("        internal object? GetPartial(string group) => partialModels.TryGetValue(group, out var model) ? model : null;");
        b.AppendLine("        internal bool HasGroup(string group) => groups is { } current && current.ContainsKey(group);");
        b.AppendLine("        internal bool IsActive => groups is not null;");
        b.AppendLine($$"""
                internal void RetireAll()
                {
                    VerifyDisposalThread();
                    if (groups is not { } current)
                        return;

                    pendingEdits.Clear();
                    editRevision++;
                    partialModels.Clear();
                    var retiredOrder = order.ToArray();
                    order.Clear();
                    groups = new();
                    ReleaseGroups(current, retiredOrder);
                }

                internal void RemoveGroup(string group)
                {
                    VerifyDisposalThread();
                    if (groups is null || !groups.Remove(group, out var owned))
                        return;

                    order.Remove(group);
                    if (pendingEdits.RemoveAll(item => item.Group == group) != 0)
                        editRevision++;
                    partialModels.Remove(group);

                    global::System.Collections.Generic.List<global::System.Exception>? errors = null;
                    Release(owned, ref errors);
                    ThrowCleanupErrors(errors);
                }

                public void Dispose()
                {
                    VerifyDisposalThread();
                    if (groups is not { } owned)
                        return;

                    groups = null;
                    pendingEdits.Clear();
                    partialModels.Clear();
                    var form = owner;
                    owner = null;
                    try
                    {
                        ReleaseGroups(owned, order);
                    }
                    finally
                    {
                        if (form is not null)
                            {{tableName}}.Remove(form);
                    }
                }

                private void VerifyDisposalThread()
                {
                    if (global::System.Environment.CurrentManagedThreadId != thread)
                        throw new global::System.InvalidOperationException("Binding disposal must run on its creating thread.");
                }

                private static void ReleaseGroups(
                    global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<global::System.IDisposable>> owned,
                    global::System.Collections.Generic.IReadOnlyList<string> names)
                {
                    global::System.Collections.Generic.List<global::System.Exception>? errors = null;
                    for (int i = names.Count - 1; i >= 0; i--)
                        if (owned.TryGetValue(names[i], out var group))
                            Release(group, ref errors);
                    ThrowCleanupErrors(errors);
                }

                private static void Release(global::System.Collections.Generic.List<global::System.IDisposable> owned,
                    ref global::System.Collections.Generic.List<global::System.Exception>? errors)
                {
                    for (int i = owned.Count - 1; i >= 0; i--)
                    {
                        try
                        {
                            owned[i].Dispose();
                        }
                        catch (global::System.Exception error)
                        {
                            (errors ??= new()).Add(error);
                        }
                    }
                }

                private static void ThrowCleanupErrors(global::System.Collections.Generic.List<global::System.Exception>? errors)
                {
                    if (errors is { Count: 1 })
                        global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
                    if (errors is { Count: > 1 })
                        throw new global::System.AggregateException(errors);
                }

            """);
        b.AppendLine("        internal global::Gubb.Ui.UiInstance? owner;");
        b.AppendLine("    }");

        if (context is null)
            AppendStandaloneMethods();
        else
            AppendItemMethods(context);

        void AppendStandaloneMethods()
        {
            if (draftDeclarations.Count != 0)
            {
                b.Append("    internal sealed class ").Append(optionsTypeName).AppendLine();
                b.AppendLine("    {");
                foreach (var draft in draftDeclarations)
                    b.Append("        internal global::Gubb.Controls.UiTextDraftPolicy? ").Append(draft.Member).AppendLine(" { get; init; }");
                b.AppendLine("    }");
                b.Append("    internal sealed class ").Append(attachmentTypeName).AppendLine(" : global::Gubb.Controls.IUiEditBinding, global::Gubb.Controls.IGeneratedEditReadiness");
                b.AppendLine("    {");
                b.Append("        private readonly ").Append(stateName).AppendLine(" state;");
                b.Append("        internal ").Append(attachmentTypeName).Append('(').Append(stateName).Append(" state");
                for (int i = 0; i < draftDeclarations.Count; i++)
                    b.Append(", global::Gubb.Controls.UiTextDraftBinding? draft_").Append(i);
                b.AppendLine(")");
                b.AppendLine("        {");
                b.AppendLine("            this.state = state;");
                for (int i = 0; i < draftDeclarations.Count; i++)
                    b.Append("            ").Append(draftDeclarations[i].Member).Append(" = draft_").Append(i).AppendLine(";");
                b.AppendLine("        }");
                for (int i = 0; i < draftDeclarations.Count; i++)
                    b.Append("        internal global::Gubb.Controls.UiTextDraftBinding? ").Append(draftDeclarations[i].Member).AppendLine(" { get; }");
                b.Append("        internal ").Append(stateName).AppendLine(" Lifetime => state;");
                b.AppendLine("        public bool HasPendingEdits => state.HasPendingEdits;");
                b.AppendLine("        public bool IsReady => state.IsReady;");
                b.AppendLine("        public bool TryCommitEdits([global::System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out global::Gubb.Controls.UiEditError? error) => state.TryCommitEdits(out error);");
                b.AppendLine("        public void Dispose() => state.Dispose();");
                b.AppendLine("    }");
            }
            b.Append("    internal sealed class ").Append(replacementTypeName).AppendLine(" : global::Gubb.Controls.IUiEditBinding, global::Gubb.Controls.IGeneratedEditReadiness");
            b.AppendLine("    {");
            b.AppendLine("        private readonly int thread = global::System.Environment.CurrentManagedThreadId;");
            b.AppendLine("        private global::Gubb.Ui.UiInstance? form;");
            b.Append("        private ").Append(stateName).AppendLine("? lifetime;");
            b.AppendLine("        private global::System.Action<global::Gubb.Controls.UiBindingFault>? faultCallback;");
            if (draftDeclarations.Count != 0) b.Append("        private ").Append(optionsTypeName).AppendLine("? options;");
            b.AppendLine("        private long generation;");
            b.AppendLine("        private readonly global::System.Collections.Generic.Dictionary<string, long> scopeGenerations = new();");
            b.AppendLine("        private bool disposed, replacing;");
            b.Append("        internal ").Append(replacementTypeName).Append("(global::Gubb.Ui.UiInstance form, ").Append(stateName).Append("? lifetime");
            if (draftDeclarations.Count != 0) b.Append(", ").Append(optionsTypeName).Append("? options");
            b.Append(", global::System.Action<global::Gubb.Controls.UiBindingFault>? faultCallback = null");
            b.AppendLine(")");
            b.AppendLine("        {");
            b.AppendLine("            this.form = form; this.lifetime = lifetime; this.faultCallback = faultCallback;");
            if (draftDeclarations.Count != 0) b.AppendLine("            this.options = options;");
            b.AppendLine("        }");
            b.AppendLine("        private void VerifyThread() { if (global::System.Environment.CurrentManagedThreadId != thread) throw new global::System.InvalidOperationException(\"A binding attachment can only be accessed from its creating UI thread.\"); }");
            b.AppendLine("        private void VerifyUsable() { VerifyThread(); if (disposed || form is null) throw new global::System.ObjectDisposedException(GetType().Name); }");
            b.AppendLine("        internal bool IsCurrent(long value) => !disposed && value == generation && form is not null;");
            b.AppendLine("        internal void EnsureCurrent(long value) { if (!IsCurrent(value)) throw new global::System.ObjectDisposedException(GetType().Name); }");
            b.AppendLine("        internal long ScopeGeneration(string group) => scopeGenerations.TryGetValue(group, out long value) ? value : 0;");
            b.AppendLine("        private void SetScopeGeneration(string group, long value) => scopeGenerations[group] = value;");
            b.AppendLine("        internal bool IsCurrent(long rootGeneration, string group, long scopeGeneration) => IsCurrent(rootGeneration) && ScopeGeneration(group) == scopeGeneration;");
            b.AppendLine("        internal void EnsureCurrent(long rootGeneration, string group, long scopeGeneration) { if (!IsCurrent(rootGeneration, group, scopeGeneration)) throw new global::System.ObjectDisposedException(GetType().Name); }");
            b.Append("        internal void SetLifetime(").Append(stateName).AppendLine(" value, long expected) { EnsureCurrent(expected); lifetime = value; }");
            b.Append("        internal ").Append(stateName).Append("? GetLifetimeForBind(long expected) { EnsureCurrent(expected); return lifetime; }").AppendLine();
            b.AppendLine("        public bool TryReplaceModel(" + modelType + " replacement)");
            b.AppendLine("        {");
            b.AppendLine("            VerifyUsable(); global::System.ArgumentNullException.ThrowIfNull(replacement); if (replacing) return false;");
            b.AppendLine("            if (lifetime is { } current && current.HasDirtyDrafts()) return false;");
            b.AppendLine("            long reserved = unchecked(++generation); replacing = true; var old = lifetime;");
            b.AppendLine("            try");
            b.AppendLine("            {");
            b.AppendLine("                old?.RetireAll(); EnsureCurrent(reserved);");
            if (draftDeclarations.Count == 0)
            {
                b.Append("                var attached = ").Append(className).Append('.').Append(bindCoreName).AppendLine("(form!, replacement, this, reserved, faultCallback);");
                b.AppendLine("                if (!IsCurrent(reserved)) { attached.Dispose(); EnsureCurrent(reserved); }");
            }
            else
            {
                b.AppendLine("                if (options is null)");
                b.AppendLine("                {");
                b.Append("                    var attached = ").Append(className).Append('.').Append(bindCoreName).AppendLine("(form!, replacement, this, reserved, faultCallback);");
                b.AppendLine("                    if (!IsCurrent(reserved)) { attached.Dispose(); EnsureCurrent(reserved); }");
                b.AppendLine("                }");
                b.AppendLine("                else");
                b.AppendLine("                {");
                b.Append("                    var attached = ").Append(className).Append('.').Append(draftBindCoreName).AppendLine("(form!, replacement, options, this, reserved, faultCallback);");
                b.AppendLine("                    if (!IsCurrent(reserved)) { attached.Dispose(); EnsureCurrent(reserved); }");
                b.AppendLine("                }");
                b.AppendLine("                EnsureCurrent(reserved); if (lifetime is null) throw new global::System.InvalidOperationException(\"Generated binding lifetime was not established.\");");
            }
            b.AppendLine("                return true;");
            b.AppendLine("            }");
            b.AppendLine("            catch { if (lifetime is { IsActive: false }) lifetime = null; throw; }");
            b.AppendLine("            finally { if (generation == reserved) replacing = false; }");
            b.AppendLine("        }");
            foreach (var item in partialReplaceNames)
            {
                string partialTypeName = item.Partial.ModelType.StartsWith("global::", StringComparison.Ordinal) ? item.Partial.ModelType[8..] : item.Partial.ModelType;
                string partialType = "global::" + string.Join('.', partialTypeName.Split('.').Select(EscapeIdentifier));
                b.Append("        internal bool ").Append(item.ReplaceMethod).Append('(').Append(partialType).AppendLine(" replacement)");
                b.AppendLine("        {");
                b.AppendLine("            VerifyUsable(); global::System.ArgumentNullException.ThrowIfNull(replacement); if (replacing) return false;");
                b.Append("            const string group = ").Append(Literal(item.Group)).AppendLine(";");
                b.Append("            var current = lifetime; var owner = form!; if (current is null) return false; if (current.HasGroup(group) && global::System.Object.ReferenceEquals(current.GetPartial(group), replacement)) return true; if (current.HasDirtyDrafts(group)) return false;").AppendLine();
                b.AppendLine("            long rootGeneration = generation; long reserved = unchecked(ScopeGeneration(group) + 1); SetScopeGeneration(group, reserved); replacing = true;");
                b.AppendLine("            try");
                b.AppendLine("            {");
                b.AppendLine("                current.RemoveGroup(group); EnsureCurrent(rootGeneration, group, reserved);");
                b.Append("                ").Append(className).Append('.').Append(item.Method).Append("(current, owner, replacement, ");
                if (draftDeclarations.Count != 0) b.Append("options"); else b.Append("null");
                b.Append(", this, rootGeneration, reserved, faultCallback); current.SetPartial(group, replacement); EnsureCurrent(rootGeneration, group, reserved); return true;").AppendLine();
                b.AppendLine("            }");
                b.AppendLine("            catch (global::System.Exception setup)");
                b.AppendLine("            {");
                b.AppendLine("                try { current.RemoveGroup(group); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw;");
                b.AppendLine("            }");
                b.AppendLine("            finally { if (generation == rootGeneration) replacing = false; }");
                b.AppendLine("        }");
            }
            for (int i = 0; i < draftDeclarations.Count; i++)
                b.Append("        internal global::Gubb.Controls.UiTextDraftBinding? ").Append(draftDeclarations[i].Member).Append(" => lifetime?.GetDraft(").Append(Literal(draftDeclarations[i].Member)).AppendLine(");");
            b.AppendLine("""
                    private global::Gubb.Controls.IUiEditBinding CurrentEdits
                    {
                        get
                        {
                            VerifyUsable();
                            return lifetime ?? throw new global::System.InvalidOperationException("The model has no active bindings.");
                        }
                    }

                    public bool HasPendingEdits => CurrentEdits.HasPendingEdits;

                    public bool IsReady => lifetime?.IsReady == true;

                    public bool TryCommitEdits([global::System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out global::Gubb.Controls.UiEditError? error) =>
                        CurrentEdits.TryCommitEdits(out error);

            """);
            b.AppendLine("""
                    public void Dispose()
                    {
                        VerifyThread();
                        if (disposed)
                            return;

                        disposed = true;
                        unchecked { generation++; }
                        form = null;
                        faultCallback = null;

                        var current = lifetime;
                        lifetime = null;
                        current?.Dispose();
                    }
                """);
            b.AppendLine("    }");
            if (resourceName is not null)
            {
                b.Append("    internal static global::Gubb.Controls.IUiEditBinding CreateIn(global::Gubb.Ui.UiElement parent, ")
                    .Append(modelType).AppendLine(" model,");
                b.AppendLine("        global::System.Collections.Generic.IReadOnlyDictionary<string, global::System.EventHandler>? handlers = null,");
                b.AppendLine("        global::Gubb.Compilation.CompiledUiRegistry? registry = null,");
                b.AppendLine("        global::System.Action<global::Gubb.Controls.UiBindingFault>? onFault = null) =>");
                b.Append("        global::Gubb.Compilation.CompiledUiLoader.CreateIn(parent, typeof(").Append(className)
                    .Append(").Assembly, ").Append(Literal(resourceName)).AppendLine(", model,");
                b.Append("            (view, item) => ").Append(bindCoreName).AppendLine("(view, item, null, 0, onFault), handlers, registry);");
                b.AppendLine();
                b.Append("    internal static global::Gubb.Controls.RepeatedCard For(").Append(modelType).AppendLine(" item)");
                b.AppendLine("    {");
                b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(item);");
                b.Append("        return new(typeof(").Append(className).Append(").Assembly, ").Append(Literal(resourceName))
                    .AppendLine(", (view, fault) =>");
                b.Append("            ").Append(bindCoreName).AppendLine("(view, item, null, 0, fault));");
                b.AppendLine("    }");
                b.AppendLine();
            }

            AppendBindMethod(withDraftOptions: false);
            if (draftDeclarations.Count != 0) AppendBindMethod(withDraftOptions: true);
            b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(replaceableBindName)
                .Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).AppendLine(" model)");
            b.AppendLine("    {");
            b.Append("        var owner = new ").Append(replacementTypeName).Append("(form, null");
            if (draftDeclarations.Count != 0) b.Append(", null");
            b.AppendLine(");");
            b.AppendLine("        try");
            b.AppendLine("        {");
            b.Append("            ").Append(bindCoreName).AppendLine("(form, model, owner, 0); return owner;");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
            b.AppendLine("    }");
            b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(diagnosticsReplaceableBindName).Append("(global::Gubb.Ui.UiInstance form, ")
                .Append(modelType).AppendLine(" model, global::System.Action<global::Gubb.Controls.UiBindingFault> onFault)");
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(onFault);");
            b.Append("        var owner = new ").Append(replacementTypeName).Append("(form, null");
            if (draftDeclarations.Count != 0) b.Append(", null");
            b.AppendLine(", onFault);");
            b.AppendLine("        try");
            b.AppendLine("        {");
            b.Append("            ").Append(bindCoreName).AppendLine("(form, model, owner, 0, onFault); return owner;");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
            b.AppendLine("    }");
            if (draftDeclarations.Count != 0)
            {
                b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(replaceableBindName)
                    .Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model, ").Append(optionsTypeName).AppendLine(" options)");
                b.AppendLine("    {");
                b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(options);");
                b.Append("        var owner = new ").Append(replacementTypeName).AppendLine("(form, null, options);");
                b.AppendLine("        try");
                b.AppendLine("        {");
                b.Append("            ").Append(draftBindCoreName).AppendLine("(form, model, options, owner, 0); return owner;");
                b.AppendLine("        }");
                b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
                b.AppendLine("    }");
                b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(diagnosticsReplaceableBindName).Append("(global::Gubb.Ui.UiInstance form, ")
                    .Append(modelType).Append(" model, ").Append(optionsTypeName).AppendLine(" options, global::System.Action<global::Gubb.Controls.UiBindingFault> onFault)");
                b.AppendLine("    {");
                b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(options); global::System.ArgumentNullException.ThrowIfNull(onFault);");
                b.Append("        var owner = new ").Append(replacementTypeName).AppendLine("(form, null, options, onFault);");
                b.AppendLine("        try");
                b.AppendLine("        {");
                b.Append("            ").Append(draftBindCoreName).AppendLine("(form, model, options, owner, 0, onFault); return owner;");
                b.AppendLine("        }");
                b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
                b.AppendLine("    }");
            }
            foreach (var item in partialReplaceNames) AppendPartialBindMethod(item.Partial, item.Method, item.Group);
        }

        b.Append("    private static void ").Append(ensureTargetName).AppendLine("<T>(global::Gubb.Ui.UiInstance scope, T target, global::Gubb.Ui.GeneratedBindingCapture capture, string id) where T : global::Gubb.Ui.UiElement");
        b.AppendLine("    {");
        b.AppendLine("        if (!capture.IsCurrent(scope, target)) throw new global::System.InvalidOperationException(\"Binding target '\" + id + \"' is no longer the captured target in the prepared form.\");");
        b.AppendLine("    }");
        if (Partials.Count != 0)
        {
            b.Append("    private static void ").Append(ensureScopeName).AppendLine("(global::Gubb.Ui.UiInstance form, global::Gubb.Ui.UiInstance scope, global::Gubb.Ui.GeneratedBindingCapture capture, string id)");
            b.AppendLine("    {");
            b.AppendLine("        if (!capture.IsCurrent(form, scope))");
            b.AppendLine("            throw new global::System.InvalidOperationException(\"Partial binding scope '\" + id + \"' is no longer the captured scope in the prepared form.\");");
            b.AppendLine("    }");
        }
        void AppendPropertyStatement(Declaration declaration, string statement, FormSourceLocation? source = null,
            string? member = null)
        {
            // External compilers can omit setup locations. In that case keep the enclosing binding's span.
            int column = source?.Column ?? declaration.Column;
            int length = source is not null && member is not null ? member.Length : declaration.PropertyName.Length;
            AppendLineDirective(b, source?.Line ?? declaration.Line, column, column + length,
                source?.File ?? declaration.File, statement.Length);
            b.AppendLine(statement);
            b.AppendLine("            #line default");
        }

        string ItemsBindingName(string scopeRoot, string targetId)
            => itemsBindingNames.TryGetValue((scopeRoot, targetId), out string? name)
                ? name
                : throw new InvalidOperationException($"Control '{targetId}' has no compiled items binding.");

        string OptionProjectionExpression(FormOptionProjection? options, string model)
        {
            if (options is null) throw new InvalidOperationException("A DropDownList items binding requires option projection metadata.");
            if (options.SelectorMember is not null) return model + "." + EscapeIdentifier(options.SelectorMember);

            string text = "item." + EscapeIdentifier(options.TextMember!);
            if (options.ValueMember is null || options.ValueMember == options.TextMember)
                return "item => { var caption = " + text + "; return new global::Gubb.Controls.DropDownOption(caption, caption); }";
            string value = "item." + EscapeIdentifier(options.ValueMember);
            return "item => new global::Gubb.Controls.DropDownOption(" + text + ", " + value + ")";
        }

        string GridColumnsVariable(string scopeRoot, string targetId) => ItemsBindingName(scopeRoot, targetId) + "_columns";

        void AppendGridColumns(Declaration declaration, string model, string variable)
        {
            var grid = declaration.Grid ?? throw new InvalidOperationException("A DataGrid items binding requires column metadata.");
            bool copy = grid.ColumnBindings.Any(binding => binding is not null);
            string original = copy ? variable + "Source" : variable;
            AppendMember(grid.ColumnsMember, grid.ColumnsSource, $"var {original}");
            if (!copy)
                return;

            string countError = Literal("DataGrid column binding count does not match the authored columns.");
            b.AppendLine($"            if ({original} is null) throw new global::System.InvalidOperationException({countError});");
            b.AppendLine($"            var {variable} = global::System.Linq.Enumerable.ToArray({original});");
            b.AppendLine($"            if ({variable}.Length != {grid.ColumnBindings.Length}) throw new global::System.InvalidOperationException({countError});");
            for (int i = 0; i < grid.ColumnBindings.Length; i++)
                if (grid.ColumnBindings[i] is { } replacement)
                    AppendMember(replacement, grid.ColumnSources?[i], $"{variable}[{i}]");

            void AppendMember(string name, FormSourceLocation? location, string target)
            {
                string statement = $"            {target} = {model}.{EscapeIdentifier(name)};";
                AppendPropertyStatement(declaration, statement, location, name);
            }
        }

        string ProjectValues(TemplateProjection? projection)
        {
            if (projection is null) throw new InvalidOperationException("A compiled template binding requires template field projection metadata.");
            return "item => new global::System.Collections.Generic.Dictionary<string, string> { " +
                string.Join(", ", projection.Fields.Select(field => "[" + Literal(field.FieldName) + "] = item." + EscapeIdentifier(field.PropertyName))) + " }";
        }

        string MissingTargetMessage(Declaration declaration, string scopeRoot, bool partial)
        {
            string targetId = declaration.Export?.TargetId ?? declaration.TargetId;
            string targetType = ControlType(declaration);
            string scopeName = partial ? "partial " : "";
            string message = "Expected " + scopeName + "binding target '" + targetId + "' of type " + targetType +
                " for model member '" + declaration.PropertyName + "' in scope '" + scopeRoot + "'";
            if (declaration.Export is not null)
                message += " through component host '" + declaration.TargetId + "'";
            return Literal(message + " is missing or has the wrong type.");
        }

        string MissingComponentHostMessage(Declaration declaration, string scopeRoot, bool partial)
        {
            string scopeName = partial ? "partial " : "";
            string message = "Expected " + scopeName + "component host '" + declaration.TargetId + "' of type UiElement for model member '" +
                declaration.PropertyName + "' in scope '" + scopeRoot + "'.";
            return Literal(message);
        }

        string MissingComponentScopeMessage(Declaration declaration, string scopeRoot, bool partial)
        {
            string scopeName = partial ? "partial " : "";
            string message = "Expected exactly one loaded " + scopeName + "component scope for target '" +
                declaration.Export!.TargetId + "' of type " + ControlType(declaration) + " and model member '" +
                declaration.PropertyName + "' in scope '" + scopeRoot + "' through host '" + declaration.TargetId + "'.";
            return Literal(message);
        }

        string MissingPartialScopeMessage(Partial partial)
        {
            if (partial.Declarations.Count == 0)
            {
                string emptyMessage = "Expected exactly one partial binding scope '" + partial.RootId +
                    "' for model member '" + partial.ModelMember + "' of type " + partial.ModelType + ".";
                return Literal(emptyMessage);
            }

            Declaration declaration = partial.Declarations[0];
            string message = "Expected exactly one partial binding scope '" + partial.RootId + "' containing target '" +
                declaration.TargetId + "' of type " + ControlType(declaration) + " for model member '" +
                declaration.PropertyName + "'.";
            return Literal(message);
        }

        static string CardHelper(Card card, out string name)
        {
            var (helperName, helperNamespace) = GetBindingClassParts(card.BindingClass, card.ResourceName);
            name = helperName;
            return "global::" + (helperNamespace.Length == 0 ? "" : helperNamespace + ".") + helperName;
        }

        static string ParentArguments(Card card, string model)
        {
            if (card.Context is not { ParentCommands.Length: > 0 } context)
                return "";

            string arguments = ", " + model;
            foreach (var command in context.ParentCommands)
                arguments += $", parentModel => parentModel.{EscapeIdentifier(command)}";
            return arguments;
        }

        void AppendRepeat(Declaration declaration, string scopeRoot, string target, string model, string ownerCurrent,
            string group, string faultCallback)
        {
            string property = EscapeIdentifier(declaration.PropertyName);
            string begin = $"            state.Add({Literal(group)}, global::Gubb.Controls.UiBinding.BindRepeatedOwned({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, ";
            string end = $", {ownerCurrent}, {faultCallback}), {target}, {editPositions[(scopeRoot, declaration)]});";
            if (declaration.RepeatedCard is { } card)
            {
                string helper = CardHelper(card, out string helperName);
                string connect;
                if (card.Context is not null)
                {
                    string bind = UniqueName("BindItem", [helperName]);
                    connect = $"(view, item) => {helper}.{bind}(view, item{ParentArguments(card, model)}, {faultCallback})";
                }
                else
                {
                    string diagnostics = UniqueName("BindWithDiagnostics", [helperName]);
                    connect = $"(view, item) => {faultCallback} is null ? {helper}.Bind(view, item) : {helper}.{diagnostics}(view, item, {faultCallback})";
                }
                AppendPropertyStatement(declaration, begin + connect + end);
                return;
            }

            AppendPropertyStatement(declaration, begin + "item => item switch");
            b.AppendLine("            {");
            foreach (var choice in declaration.Choices!)
            {
                Card candidate = choice.Card;
                string type = "global::" + string.Join('.', candidate.ModelName.Split('.').Select(EscapeIdentifier));
                string helper = CardHelper(candidate, out _);
                string arm = $"                {type} value => {helper}.For(value{ParentArguments(candidate, model)}),";
                FormSourceLocation source = choice.Source;
                AppendLineDirective(b, source.Line, source.Column, source.Column + 1, source.File, arm.Length);
                b.AppendLine(arm);
                b.AppendLine("            #line default");
            }
            string message = Literal($"Panel '{declaration.TargetId}' has no card for item type ");
            b.AppendLine($"                _ => throw new global::System.NotSupportedException({message} + item!.GetType().FullName)");
            b.Append("            }").AppendLine(end);
        }

        void AppendOwnedProperty(Declaration declaration, string scopeRoot, string target, string model, string ownerCurrent,
            string group, string faultCallback)
        {
            string expression;
            if (declaration.TargetKind == "repeat")
            {
                AppendRepeat(declaration, scopeRoot, target, model, ownerCurrent, group, faultCallback);
                return;
            }

            if (declaration.TargetKind == "listbox-items")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                string bindingName = ItemsBindingName(scopeRoot, declaration.TargetId);
                expression = $"global::Gubb.Controls.UiBinding.BindTemplateItems({target}, {model}.{property}, {ProjectValues(declaration.Projection)})";
                AppendPropertyStatement(declaration, $"            var {bindingName} = {expression};");
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, new BindingCleanup({bindingName}.DisposeAndClearItems));");
                return;
            }
            if (declaration.TargetKind == "dropdown-items")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                string bindingName = ItemsBindingName(scopeRoot, declaration.TargetId);
                expression = $"global::Gubb.Controls.UiBinding.BindItemsOwned({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, {OptionProjectionExpression(declaration.Options, model)}, {ownerCurrent}, {faultCallback})";
                AppendPropertyStatement(declaration, $"            var {bindingName} = {expression};");
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {bindingName});");
                return;
            }
            if (declaration.TargetKind == "listbox-selection")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                string bindingName = ItemsBindingName(scopeRoot, declaration.TargetId);
                expression = $"global::Gubb.Controls.UiBinding.BindSelectedItem({bindingName}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v)";
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression});");
                return;
            }
            if (declaration.TargetKind is "dropdown-selection-item" or "dropdown-selection-value")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                string bindingName = ItemsBindingName(scopeRoot, declaration.TargetId);
                string method = declaration.TargetKind == "dropdown-selection-item" ? "BindSelectedItemOwned" : "BindSelectedValueOwned";
                expression = $"global::Gubb.Controls.UiBinding.{method}({bindingName}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}, {faultCallback})";
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression});");
                return;
            }
            if (declaration.TargetKind == "datagrid-items")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                string bindingName = ItemsBindingName(scopeRoot, declaration.TargetId);
                string columnsName = GridColumnsVariable(scopeRoot, declaration.TargetId);
                AppendGridColumns(declaration, model, columnsName);
                string rowKey = declaration.Grid!.RowKeyMember is { } keyMember
                    ? $"item => item.{EscapeIdentifier(keyMember)}"
                    : "null";
                expression = $"global::Gubb.Controls.UiBinding.BindItemsOwned({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, {columnsName}, {rowKey}, {ownerCurrent}, {faultCallback})";
                AppendPropertyStatement(declaration, $"            var {bindingName} = {expression};");
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {bindingName}, {target}, {editPositions[(scopeRoot, declaration)]});");
                return;
            }
            if (declaration.TargetKind is "datagrid-selection-item" or "datagrid-selection-row-key")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                string bindingName = ItemsBindingName(scopeRoot, declaration.TargetId);
                string method = declaration.TargetKind == "datagrid-selection-item" ? "BindSelectedItemOwned" : "BindSelectedRowKeyOwned";
                expression = $"global::Gubb.Controls.UiBinding.{method}({bindingName}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}, {faultCallback})";
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression});");
                return;
            }
            if (declaration.TargetKind == "template-item")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                expression = $"global::Gubb.Controls.UiBinding.BindTemplate({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, {ProjectValues(declaration.Projection)})";
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression});");
                return;
            }
            if (declaration.TargetKind is "button-command" or "button-command-parameter")
            {
                string valueName = "bound_" + SafeIdentifier(target) + (declaration.TargetKind == "button-command" ? "_command" : "_parameter");
                string targetProperty = declaration.TargetKind == "button-command" ? "Command" : "CommandParameter";
                string trackedType = declaration.TargetKind == "button-command"
                    ? "global::System.Windows.Input.ICommand?"
                    : "object?";
                string unchanged = $"global::System.Object.ReferenceEquals({target}.{targetProperty}, {valueName})";
                b.Append("            ").Append(trackedType).Append(' ').Append(valueName).AppendLine(" = null;");
                b.Append("            state.Add(").Append(Literal(group)).Append(", new BindingCleanup(() => { if (!").Append(target)
                    .Append(".IsDisposed && ").Append(unchanged).Append(") ").Append(target).Append('.').Append(targetProperty).AppendLine(" = null; }));");
                if (declaration.IsItemParameter)
                {
                    AppendPropertyStatement(declaration, $"            {target}.CommandParameter = {valueName} = model;");
                    return;
                }

                string source = model;
                string member = declaration.PropertyName;
                string getter;
                if (declaration.ParentCommand is { } command)
                {
                    source = "parent";
                    member = command;
                    getter = "get" + command;
                }
                else
                {
                    getter = "m => m." + EscapeIdentifier(member);
                }

                expression = $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {source}, {Literal(member)}, {getter}, (t, v) => t.{targetProperty} = {valueName} = v, {ownerCurrent}, {faultCallback})";
            }
            else if (declaration.TargetKind == "template-placeholder")
            {
                string property = EscapeIdentifier(declaration.PropertyName);
                expression = $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, (t, v) => t.Placeholder = v, {ownerCurrent}, {faultCallback})";
            }
            else expression = BindingExpression(declaration, target, model, ownerCurrent, faultCallback);

            string edit = declaration is { TargetKind: "integer", Mode: "two-way" }
                ? $", {target}, {editPositions[(scopeRoot, declaration)]}"
                : "";
            AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression}{edit});");
        }

        void AppendItemMethods(ItemContext item)
        {
            string typeParameter = "";
            string parameters = "";
            string arguments = "";
            string constraint = "";
            if (item.ParentCommands.Length != 0)
            {
                typeParameter = "<TParent>";
                parameters = ", TParent parent";
                arguments = ", parent";
                constraint = " where TParent : class, global::System.ComponentModel.INotifyPropertyChanged";
                foreach (var name in item.ParentCommands)
                {
                    parameters += $", global::System.Func<TParent, global::System.Windows.Input.ICommand?> get{name}";
                    arguments += $", get{name}";
                }
            }

            if (resourceName is not null)
            {
                b.Append("    internal static global::Gubb.Controls.RepeatedCard For").Append(typeParameter)
                    .Append('(').Append(modelType).Append(" item").Append(parameters).Append(')').AppendLine(constraint);
                b.AppendLine("    {");
                b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(item);");
                b.Append("        return new(typeof(").Append(className).Append(").Assembly, ").Append(Literal(resourceName))
                    .Append(", (view, fault) => ").Append(itemBindName).Append("(view, item").Append(arguments).AppendLine(", fault));");
                b.AppendLine("    }");
            }

            AppendLineDirective(b, ModelLine, ModelColumn, ModelColumn + Math.Max(1, ModelType.Length), ModelFile);
            b.Append("    internal static global::Gubb.Controls.IUiEditBinding ").Append(itemBindName).Append(typeParameter)
                .Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model").Append(parameters)
                .Append(", global::System.Action<global::Gubb.Controls.UiBindingFault>? onFault)").AppendLine(constraint);
            b.AppendLine("    #line default");
            AppendBindBody(withDraftOptions: false);
        }

        void AppendBindMethod(bool withDraftOptions)
        {
            AppendLineDirective(b, ModelLine, ModelColumn, ModelColumn + Math.Max(1, ModelType.Length), ModelFile);
            b.Append("    internal static ");
            b.Append(withDraftOptions ? attachmentTypeName : "global::Gubb.Controls.IUiEditBinding");
            b.Append(" Bind(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model");
            if (withDraftOptions) b.Append(", ").Append(optionsTypeName).Append(" options");
            b.AppendLine(")");
            b.AppendLine("    #line default");
            b.AppendLine("    {");
            b.Append("        return ").Append(withDraftOptions ? draftBindCoreName : bindCoreName).Append("(form, model");
            if (withDraftOptions) b.Append(", options");
            b.AppendLine(", null, 0);");
            b.AppendLine("    }");
            b.Append("    internal static ").Append(withDraftOptions ? attachmentTypeName : "global::Gubb.Controls.IUiEditBinding")
                .Append(' ').Append(diagnosticsBindName).Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model");
            if (withDraftOptions) b.Append(", ").Append(optionsTypeName).Append(" options");
            b.AppendLine(", global::System.Action<global::Gubb.Controls.UiBindingFault> onFault)");
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(onFault);");
            b.Append("        return ").Append(withDraftOptions ? draftBindCoreName : bindCoreName).Append("(form, model");
            if (withDraftOptions) b.Append(", options");
            b.AppendLine(", null, 0, onFault);");
            b.AppendLine("    }");
            b.Append("    private static ").Append(withDraftOptions ? attachmentTypeName : "global::Gubb.Controls.IUiEditBinding");
            b.Append(' ').Append(withDraftOptions ? draftBindCoreName : bindCoreName).Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model");
            if (withDraftOptions) b.Append(", ").Append(optionsTypeName).Append(" options");
            b.Append(", ").Append(replacementTypeName).AppendLine("? owner, long generation, global::System.Action<global::Gubb.Controls.UiBindingFault>? onFault = null)");
            AppendBindBody(withDraftOptions);
        }

        void AppendBindBody(bool withDraftOptions)
        {
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(form); global::System.ArgumentNullException.ThrowIfNull(model);");
            if (withDraftOptions) b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(options);");
            b.Append("        if (form.Id != ").Append(Literal(RootId)).AppendLine(") throw new global::System.ArgumentException(\"The form root ID does not match this binding plan.\", nameof(form));");
            if (context is not null)
            {
                b.Append("        var state = new ").Append(stateName).AppendLine(" { owner = form };");
                b.Append("        ").Append(tableName).AppendLine(".Add(form, state);");
            }
            else
            {
                b.AppendLine("        owner?.EnsureCurrent(generation);");
                b.Append("        if (owner is null && ").Append(tableName).AppendLine(".TryGetValue(form, out _)) throw new global::System.InvalidOperationException(\"Bindings are already attached to this form.\");");
                b.Append("        var state = owner?.GetLifetimeForBind(generation); bool createdLifetime = state is null; state ??= new ").Append(stateName).AppendLine(" { owner = form };");
                b.Append("        if (owner is null || createdLifetime) ").Append(tableName).AppendLine(".Add(form, state);");
                b.AppendLine("        owner?.SetLifetime(state, generation);");
            }
            b.Append("        bool ").Append(setupFlagName).AppendLine(" = true;");
            b.AppendLine("        try");
            b.AppendLine("        {");
            for (int i = 0; i < Declarations.Count; i++)
            {
                Declaration declaration = Declarations[i];
                string suffix = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string target = "target_" + suffix;
                if (declaration.Export is null)
                    AppendDirectTargetLookup(b, "            ", target, "form", declaration, RootId, partial: false);
                else
                    AppendComponentTargetLookup(b, "            ", target, "form", declaration, RootId, partial: false,
                        "templateHost_" + suffix, "templateScopes_" + suffix, "templateScope_" + suffix);
            }
            for (int i = 0; i < Declarations.Count; i++)
            {
                Declaration declaration = Declarations[i];
                string suffix = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string captureOwner = declaration.Export is null ? "form" : "templateScope_" + suffix;
                AppendTargetCapture(b, "            ", "targetCapture_" + suffix, captureOwner, "target_" + suffix,
                    declaration.Export?.TargetId ?? declaration.TargetId);
            }
            for (int p = 0; p < Partials.Count; p++)
            {
                Partial partial = Partials[p];
                b.Append("            var scopeCapture_").Append(p).Append(" = global::Gubb.Ui.GeneratedBindingCapture.CapturePartial(form, ")
                    .Append(Literal(partial.RootId)).Append(", ").Append(MissingPartialScopeMessage(partial))
                    .Append(", out var scope_").Append(p).AppendLine(");");
                for (int i = 0; i < partial.Declarations.Count; i++)
                {
                    Declaration declaration = partial.Declarations[i];
                    string target = "partialTarget_" + p + "_" + i;
                    string partialIndex = p.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string declarationIndex = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string suffix = partialIndex + "_" + declarationIndex;
                    string scopeExpression = "scope_" + partialIndex;
                    if (declaration.Export is null)
                        AppendDirectTargetLookup(b, "            ", target, scopeExpression, declaration, partial.RootId, partial: true);
                    else
                        AppendComponentTargetLookup(b, "            ", target, scopeExpression, declaration, partial.RootId, partial: true,
                            "partialTemplateHost_" + suffix, "partialTemplateScopes_" + suffix, "partialTemplateScope_" + suffix);
                    string captureOwner = declaration.Export is null ? scopeExpression : "partialTemplateScope_" + suffix;
                    AppendTargetCapture(b, "            ", "partialTargetCapture_" + suffix, captureOwner, target,
                        declaration.Export?.TargetId ?? declaration.TargetId);
                }
            }
            for (int p = 0; p < Partials.Count; p++)
            {
                Partial partial = Partials[p];
                b.Append("            ").Append(ensureScopeName).Append("(form, scope_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
                string childModelType = partial.ModelType.StartsWith("global::", StringComparison.Ordinal) ? partial.ModelType[8..] : partial.ModelType;
                string qualifiedChildModelType = "global::" + string.Join('.', childModelType.Split('.').Select(EscapeIdentifier));
                b.AppendLine("        #line default");
                AppendLineDirective(b, partial.ModelLine, partial.ModelColumn, partial.ModelColumn + Math.Max(1, partial.ModelType.Length), partial.ModelFile);
                b.Append("            ").Append(qualifiedChildModelType).Append(" model_").Append(p).AppendLine(";");
                b.AppendLine("        #line default");
                AppendLineDirective(b, partial.SelectorLine, partial.SelectorColumn, partial.SelectorColumn + Math.Max(1, partial.ModelMember.Length), partial.SelectorFile);
                b.Append("            model_").Append(p).Append(" = model.").Append(EscapeIdentifier(partial.ModelMember)).AppendLine(" ?? throw new global::System.InvalidOperationException(\"Selected partial model is null.\");");
                b.AppendLine("        #line default");
            if (context is null) b.AppendLine("            owner?.EnsureCurrent(generation);");
                b.Append("            ").Append(ensureScopeName).Append("(form, scope_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
                b.Append("            state.SetPartial(").Append(Literal("partial:" + partial.RootId)).Append(", model_").Append(p).AppendLine(");");
            }

            void AppendBinding(Declaration declaration, string scopeRoot, string target, string model, string scopeExpression,
                string targetCapture, string? scopeValidation, string scopeCurrentExpression, string group, string faultCallback)
            {
                string capturedTargetId = declaration.Export?.TargetId ?? declaration.TargetId;
                if (scopeValidation is not null) b.Append("            ").AppendLine(scopeValidation);
                b.Append("            ").Append(ensureTargetName).Append("(").Append(scopeExpression).Append(", ").Append(target).Append(", ").Append(targetCapture).Append(", ").Append(Literal(capturedTargetId)).AppendLine(");");
                string scopeGeneration = "scopeGeneration_" + SafeIdentifier(target);
                string ownerCurrent;
                if (context is not null)
                {
                    ownerCurrent = $"() => state.IsActive && (!{setupFlagName} || ({scopeCurrentExpression}))";
                }
                else
                {
                    ownerCurrent = "() => owner is null || (owner.IsCurrent(generation, " + Literal(group) + ", " + scopeGeneration + ") && (!" + setupFlagName + " || (" + scopeCurrentExpression + ")))";
                    b.Append("            long ").Append(scopeGeneration).Append(" = owner is null ? 0 : owner.ScopeGeneration(").Append(Literal(group)).AppendLine(");");
                }
                if (withDraftOptions && declaration.TargetKind == "textbox" && declaration.Mode == "two-way" &&
                    draftIndexes.TryGetValue((scopeRoot, declaration.TargetId, declaration.Export?.Name), out int draftIndex))
                {
                    string draftVar = "draft_" + draftIndex;
                    string policyVar = "draftPolicy_" + draftIndex;
                    string property = EscapeIdentifier(declaration.PropertyName);
                    string policyMember = draftDeclarations[draftIndex].Member;
                    b.Append("            global::Gubb.Controls.UiTextDraftBinding? ").Append(draftVar).Append(" = null;");
                    b.Append(" if (options.").Append(policyMember).Append(" is { } ").Append(policyVar).AppendLine(")");
                    b.AppendLine("            {");
                    AppendPropertyStatement(declaration,
                        $"                {draftVar} = global::Gubb.Controls.UiBinding.BindDraftTextOwned({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v, {policyVar}, {ownerCurrent}, {faultCallback});");
                    b.AppendLine("            }");
                    b.Append("            if (").Append(draftVar).Append(" is not null) state.Add(").Append(Literal(group)).Append(", ").Append(draftVar).Append(", ").Append(target)
                        .Append(", ").Append(editPositions[(scopeRoot, declaration)]).Append(", ").Append(Literal(policyMember)).AppendLine(");");
                    b.AppendLine("            else");
                }
                AppendOwnedProperty(declaration, scopeRoot, target, model, ownerCurrent, group, faultCallback);
            if (context is null) b.AppendLine("            owner?.EnsureCurrent(generation);");
                b.Append("            ").Append(ensureTargetName).Append("(").Append(scopeExpression).Append(", ").Append(target).Append(", ").Append(targetCapture).Append(", ").Append(Literal(capturedTargetId)).AppendLine(");");
                if (scopeValidation is not null) b.Append("            ").AppendLine(scopeValidation);
            }

            foreach (int i in BindingOrder(Declarations))
            {
                Declaration declaration = Declarations[i];
                string scope = declaration.Export is null ? "form" : "templateScope_" + i;
                string scopeCurrent = declaration.Export is null
                    ? "targetCapture_" + i + ".IsCurrent(form, target_" + i + ")"
                    : "targetCapture_" + i + ".IsCurrent(" + scope + ", target_" + i + ") && global::System.Object.ReferenceEquals(" + scope + ".Parent, templateHost_" + i + ")";
                string? scopeValidation = declaration.Export is null ? null
                    : "if (!global::System.Object.ReferenceEquals(" + scope + ".Parent, templateHost_" + i + ")) throw new global::System.InvalidOperationException(\"Component scope is no longer attached to its host.\");";
                AppendBinding(declaration, RootId, "target_" + i, "model", scope, "targetCapture_" + i, scopeValidation, scopeCurrent, "root", "onFault");
            }
            for (int p = 0; p < Partials.Count; p++)
            {
                string faultCallback = "onFault";
                if (Partials[p].Declarations.Count > 0)
                {
                    faultCallback = "partialFaultCallback_" + p;
                    b.Append("            global::System.Action<global::Gubb.Controls.UiBindingFault>? ").Append(faultCallback)
                        .Append(" = onFault is null ? null : fault => onFault(fault with { ScopeId = ")
                        .Append(Literal(Partials[p].RootId)).AppendLine(" });");
                }
            foreach (int i in BindingOrder(Partials[p].Declarations))
            {
                Declaration declaration = Partials[p].Declarations[i];
                string target = "partialTarget_" + p + "_" + i;
                string scope = declaration.Export is null ? $"scope_{p}" : "partialTemplateScope_" + p + "_" + i;
                string? validation = declaration.Export is null
                    ? $"{ensureScopeName}(form, scope_{p}, scopeCapture_{p}, {Literal(Partials[p].RootId)});"
                    : $"{ensureScopeName}(form, scope_{p}, scopeCapture_{p}, {Literal(Partials[p].RootId)}); if (!global::System.Object.ReferenceEquals({scope}.Parent, partialTemplateHost_{p}_{i})) throw new global::System.InvalidOperationException(\"Partial component scope is no longer attached to its host.\");";
                string current = $"scopeCapture_{p}.IsCurrent(form, scope_{p}) && partialTargetCapture_{p}_{i}.IsCurrent({scope}, {target})";
                if (declaration.Export is not null) current += $" && global::System.Object.ReferenceEquals({scope}.Parent, partialTemplateHost_{p}_{i})";
                AppendBinding(declaration, Partials[p].RootId, target, "model_" + p, scope,
                    "partialTargetCapture_" + p + "_" + i, validation, current, "partial:" + Partials[p].RootId, faultCallback);
            }
            }

            for (int i = 0; i < Declarations.Count; i++)
            {
                Declaration declaration = Declarations[i];
                if (declaration.Export is not null)
                    b.Append("            ").Append(ensureTargetName).Append("(templateScope_").Append(i).Append(", target_").Append(i).Append(", targetCapture_").Append(i).Append(", ").Append(Literal(declaration.Export.TargetId)).AppendLine(");");
                else
                    b.Append("            ").Append(ensureTargetName).Append("(form, target_").Append(i).Append(", targetCapture_").Append(i).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
            }
            for (int p = 0; p < Partials.Count; p++)
            {
                Partial partial = Partials[p];
                b.Append("            ").Append(ensureScopeName).Append("(form, scope_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
                for (int i = 0; i < partial.Declarations.Count; i++)
                {
                    Declaration declaration = partial.Declarations[i];
                    string targetScope = declaration.Export is null ? $"scope_{p}" : "partialTemplateScope_" + p + "_" + i;
                    string capturedId = declaration.Export?.TargetId ?? declaration.TargetId;
                    b.Append("            ").Append(ensureTargetName).Append('(').Append(targetScope).Append(", partialTarget_").Append(p).Append('_').Append(i).Append(", partialTargetCapture_").Append(p).Append('_').Append(i).Append(", ").Append(Literal(capturedId)).AppendLine(");");
                }
            }
            if (context is null) b.AppendLine("            owner?.EnsureCurrent(generation);");

            if (withDraftOptions)
            {
                b.Append("            return new ").Append(attachmentTypeName).Append("(state");
                for (int i = 0; i < draftDeclarations.Count; i++) b.Append(", draft_").Append(i);
                b.AppendLine(");");
            }
            else b.AppendLine("            return state;");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup)");
            b.AppendLine("        {");
            string retire = context is null ? "if (owner is null) state.Dispose(); else state.RetireAll();" : "state.Dispose();";
            b.Append("            try { ").Append(retire).AppendLine(" } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); }");
            b.AppendLine("            throw;");
            b.AppendLine("        }");
            b.Append("        finally { ").Append(setupFlagName).AppendLine(" = false; }");
            b.AppendLine("    }");
        }
        void AppendPartialBindMethod(Partial partial, string methodName, string group)
        {
            string partialTypeName = partial.ModelType.StartsWith("global::", StringComparison.Ordinal) ? partial.ModelType[8..] : partial.ModelType;
            string partialType = "global::" + string.Join('.', partialTypeName.Split('.').Select(EscapeIdentifier));
            b.Append("    private static void ").Append(methodName).Append("(").Append(stateName)
                .Append(" state, global::Gubb.Ui.UiInstance form, ").Append(partialType).Append(" model, ");
            if (draftDeclarations.Count != 0) b.Append(optionsTypeName).Append("? options, "); else b.Append("object? options, ");
            b.Append(replacementTypeName).AppendLine(" owner, long generation, long scopeGeneration, global::System.Action<global::Gubb.Controls.UiBindingFault>? onFault)");
            b.AppendLine("    {");
            b.Append("        owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration); global::System.ArgumentNullException.ThrowIfNull(form); global::System.ArgumentNullException.ThrowIfNull(model);");
            b.Append("        if (form.Id != ").Append(Literal(RootId)).AppendLine(" || form.IsDisposed) throw new global::System.InvalidOperationException(\"The prepared form root is no longer available.\");");
            b.Append("        bool ").Append(setupFlagName).AppendLine(" = true;");
            b.AppendLine("        try");
            b.AppendLine("        {");
            if (partial.Declarations.Count != 0)
                b.AppendLine("            global::System.Action<global::Gubb.Controls.UiBindingFault>? partialFaultCallback = onFault is null ? null : fault => onFault(fault with { ScopeId = " + Literal(partial.RootId) + " });");
            b.Append("            var scopeCapture = global::Gubb.Ui.GeneratedBindingCapture.CapturePartial(form, ")
                .Append(Literal(partial.RootId)).Append(", ").Append(MissingPartialScopeMessage(partial)).AppendLine(", out var scope);");
            foreach (int i in BindingOrder(partial.Declarations))
            {
                Declaration declaration = partial.Declarations[i];
                string target = "target_" + i;
                string capture = "targetCapture_" + i;
                string suffix = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (declaration.Export is null)
                    AppendDirectTargetLookup(b, "            ", target, "scope", declaration, partial.RootId, partial: true);
                else
                    AppendComponentTargetLookup(b, "            ", target, "scope", declaration, partial.RootId, partial: true,
                        "templateHost_" + suffix, "templateScopes_" + suffix, "templateScope_" + suffix);
                string captureOwner = declaration.Export is null ? "scope" : "templateScope_" + suffix;
                AppendTargetCapture(b, "            ", capture, captureOwner, target, declaration.Export?.TargetId ?? declaration.TargetId);
            }
            b.Append("            ").Append(ensureScopeName).Append("(form, scope, scopeCapture, ").Append(Literal(partial.RootId)).Append("); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
            foreach (int i in BindingOrder(partial.Declarations))
            {
                Declaration declaration = partial.Declarations[i];
                string target = "target_" + i, capture = "targetCapture_" + i;
                string targetScope = declaration.Export is null ? "scope" : "templateScope_" + i;
                string capturedId = declaration.Export?.TargetId ?? declaration.TargetId;
                b.Append("            ").Append(ensureTargetName).Append('(').Append(targetScope).Append(", ").Append(target).Append(", ").Append(capture).Append(", ").Append(Literal(capturedId)).Append("); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
                var draft = declaration.TargetKind == "textbox" && declaration.Mode == "two-way"
                    ? draftDeclarations.FirstOrDefault(value => value.ScopeRoot == partial.RootId &&
                        value.Declaration.TargetId == declaration.TargetId && value.Declaration.Export?.Name == declaration.Export?.Name)
                    : default;
                string targetCurrent = declaration.Export is null
                    ? capture + ".IsCurrent(scope, " + target + ")"
                    : capture + ".IsCurrent(" + targetScope + ", " + target + ") && global::System.Object.ReferenceEquals(" + targetScope + ".Parent, templateHost_" + i + ")";
                string ownerCurrent = "() => owner.IsCurrent(generation, " + Literal(group) + ", scopeGeneration) && (!" + setupFlagName + " || (scopeCapture.IsCurrent(form, scope) && " + targetCurrent + "))";
                if (draft.Member is not null && draftDeclarations.Count != 0)
                {
                    string policy = "policy_" + i;
                    string property = EscapeIdentifier(declaration.PropertyName);
                    b.Append("            if (options?.").Append(draft.Member).Append(" is { } ").Append(policy).AppendLine(")");
                    b.AppendLine("            {");
                    AppendPropertyStatement(declaration,
                        $"                var draft = global::Gubb.Controls.UiBinding.BindDraftTextOwned({target}, model, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v, {policy}, {ownerCurrent}, partialFaultCallback);");
                    b.Append("                state.Add(").Append(Literal(group)).Append(", draft, ").Append(target)
                        .Append(", ").Append(editPositions[(partial.RootId, declaration)]).Append(", ").Append(Literal(draft.Member)).AppendLine(");");
                    b.AppendLine("            }");
                    b.AppendLine("            else");
                }
                AppendOwnedProperty(declaration, partial.RootId, target, "model", ownerCurrent, group, "partialFaultCallback");
                b.Append("            ").Append(ensureScopeName).Append("(form, scope, scopeCapture, ").Append(Literal(partial.RootId)).Append("); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
                b.Append("            ").Append(ensureTargetName).Append('(').Append(targetScope).Append(", ").Append(target).Append(", ").Append(capture).Append(", ").Append(Literal(capturedId)).AppendLine(");");
            }
            b.AppendLine("        }");
            b.Append("        finally { ").Append(setupFlagName).AppendLine(" = false; }");
            b.AppendLine("    }");
        }
        b.AppendLine("}");

        void AppendDirectTargetLookup(StringBuilder builder, string indent, string targetName, string ownerExpression,
            Declaration declaration, string scopeRoot, bool partial)
        {
            builder.Append(indent).Append("var ").Append(targetName).Append(" = ").Append(ownerExpression)
                .Append(".Find<").Append(ControlType(declaration)).Append(">(").Append(Literal(declaration.TargetId))
                .Append(") ?? throw new global::System.InvalidOperationException(")
                .Append(MissingTargetMessage(declaration, scopeRoot, partial)).AppendLine(");");
        }

        void AppendComponentTargetLookup(StringBuilder builder, string indent, string targetName, string ownerExpression,
            Declaration declaration, string scopeRoot, bool partial, string hostName, string childScopesName,
            string componentScopeName)
        {
            builder.Append(indent).Append("var ").Append(hostName).Append(" = ").Append(ownerExpression)
                .Append(".Find<global::Gubb.Ui.UiElement>(").Append(Literal(declaration.TargetId))
                .Append(") ?? throw new global::System.InvalidOperationException(")
                .Append(MissingComponentHostMessage(declaration, scopeRoot, partial)).AppendLine(");");
            builder.Append(indent).Append("var ").Append(childScopesName)
                .Append(" = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.OfType<global::Gubb.Ui.UiInstance>(")
                .Append(hostName).AppendLine(".Children));");
            builder.Append(indent).Append("if (").Append(childScopesName)
                .Append(".Length != 1) throw new global::System.InvalidOperationException(")
                .Append(MissingComponentScopeMessage(declaration, scopeRoot, partial)).AppendLine(");");
            builder.Append(indent).Append("var ").Append(componentScopeName).Append(" = ")
                .Append(childScopesName).AppendLine("[0];");
            builder.Append(indent).Append("var ").Append(targetName).Append(" = ").Append(componentScopeName)
                .Append(".Find<").Append(ControlType(declaration)).Append(">(")
                .Append(Literal(declaration.Export!.TargetId)).Append(") ?? throw new global::System.InvalidOperationException(")
                .Append(MissingTargetMessage(declaration, scopeRoot, partial)).AppendLine(");");
        }

        static void AppendTargetCapture(StringBuilder builder, string indent, string captureName, string ownerExpression,
            string targetName, string targetId)
        {
            builder.Append(indent).Append("var ").Append(captureName)
                .Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(").Append(ownerExpression).Append(", ")
                .Append(targetName).Append(", ").Append(Literal(targetId)).AppendLine(");");
        }

        return b.ToString();
    }

    internal void ValidateBindingClass(string bindingClass, string? resourceName = null) =>
        _ = GetBindingClassParts(bindingClass, resourceName);

    private static (string ClassName, string Namespace) GetBindingClassParts(string bindingClass, string? resourceName)
    {
        string[] classParts = bindingClass.Split('.');
        if (classParts.Length == 0 || classParts.Any(part => !IsIdentifier(part)))
            throw new ArgumentException("A qualified C# class name is required.", nameof(bindingClass));
        string className = EscapeIdentifier(classParts[^1]);
        if (className == "Bind" || resourceName is not null && className is ("CreateIn" or "For"))
            throw new ArgumentException($"The generated helper class name '{className}' conflicts with its required {className} method.", nameof(bindingClass));
        string classNamespace = classParts.Length > 1 ? string.Join('.', classParts[..^1].Select(EscapeIdentifier)) : "";
        return (className, classNamespace);
    }

    internal static bool IsQualifiedType(string value)
    {
        string candidate = value.StartsWith("global::", StringComparison.Ordinal) ? value[8..] : value;
        return candidate.Split('.').All(IsIdentifier);
    }

    internal static bool IsIdentifier(string value) => value.Length > 0 && IdentifierStart(value[0]) && value.Skip(1).All(IdentifierPart);
    private static string UniqueName(string candidate, HashSet<string> used)
    {
        string name = candidate;
        for (int suffix = 2; !used.Add(name); suffix++) name = candidate + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return name;
    }
    private static void AppendLineDirective(StringBuilder builder, int line, int startColumn, int endColumn,
        string file, int? characterOffset = null)
    {
        builder.Append("            #line (").Append(line).Append(',').Append(startColumn)
            .Append(")-(").Append(line).Append(',').Append(Math.Max(startColumn + 1, endColumn)).Append(") ");
        if (characterOffset is int offset)
            builder.Append(Math.Min(offset, 65_535)).Append(' ');
        builder.Append('"').Append(DirectiveFile(file)).AppendLine("\"");
    }

    private static string DirectiveFile(string file)
    {
        bool windowsPath = OperatingSystem.IsWindows() || file.Length >= 3 && char.IsAsciiLetter(file[0]) && file[1] == ':' && file[2] is '\\' or '/';
        var safe = new StringBuilder(file.Length);
        foreach (char character in file)
        {
            if (character == '\\' && windowsPath) safe.Append('/');
            else if (character == '"') safe.Append("%22");
            else if (char.IsControl(character) || character is '\u2028' or '\u2029') safe.Append('%').Append(((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            else safe.Append(character);
        }
        return safe.ToString();
    }
    private static bool IdentifierStart(char c) => c == '_' || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.UppercaseLetter or System.Globalization.UnicodeCategory.LowercaseLetter or System.Globalization.UnicodeCategory.TitlecaseLetter or System.Globalization.UnicodeCategory.ModifierLetter or System.Globalization.UnicodeCategory.OtherLetter or System.Globalization.UnicodeCategory.LetterNumber;
    private static bool IdentifierPart(char c) => IdentifierStart(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.DecimalDigitNumber or System.Globalization.UnicodeCategory.ConnectorPunctuation or System.Globalization.UnicodeCategory.Format;
    internal static string EscapeIdentifier(string value) => Keywords.Contains(value) ? "@" + value : value;
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    { "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while" };
    internal static string Literal(string value)
    {
        var b = new StringBuilder(value.Length + 2).Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '\\': b.Append("\\\\"); break;
                case '"': b.Append("\\\""); break;
                case '\r': b.Append("\\r"); break;
                case '\n': b.Append("\\n"); break;
                case '\t': b.Append("\\t"); break;
                default:
                    if (char.IsControl(character) || character is '\u2028' or '\u2029') b.Append("\\u").Append(((int)character).ToString("X4"));
                    else b.Append(character);
                    break;
            }
        }
        return b.Append('"').ToString();
    }

}
