using System;

namespace Gubb.Html;

internal static class HtmlControlSettings
{
    internal static IReadOnlyDictionary<string, string> HtmlTags { get; } = CreateHtmlTags();

    private static Dictionary<string, string> CreateHtmlTags()
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fieldset"] = "groupbox",
            ["details"] = "expander",
            ["img"] = "image",
            ["a"] = "linklabel",
            ["input"] = "textbox",
            ["textarea"] = "textarea",
            ["form"] = "element",
            ["button"] = "button",
            ["progress"] = "progress",
            ["select"] = "select"
        };
        foreach (string name in new[] { "label", "h1", "h2", "h3", "h4", "h5", "h6" })
            tags.Add(name, "label");
        foreach (string name in new[]
        {
            "div", "section", "article", "main", "header", "footer", "nav", "aside",
            "blockquote", "ul", "ol", "li", "p", "pre", "code", "span", "br", "hr",
            "kbd", "samp", "dl", "dt", "dd", "figure", "figcaption", "table", "colgroup",
            "col", "thead", "tbody", "tfoot", "tr", "td", "th"
        })
            tags.Add(name, "element");
        return tags;
    }

    private static readonly Dictionary<string, string[]> StockByKind = new(StringComparer.Ordinal)
    {
        ["listbox"] = ["item-template", "item-text", "check-boxes", "selected-index",
            "is-enabled", "is-tab-stop"],
        ["treeview"] = ["selected-node", "is-enabled", "is-tab-stop"],
        ["listview"] = ["model", "is-enabled", "is-tab-stop"],
        ["datagrid"] = ["model", "row-key"],
        ["domainupdown"] = ["model"],
        ["barchart"] = ["model"],
        ["propertygrid"] = ["model"],
        ["richtextview"] = ["model"],
        ["statusbar"] = ["model"],
        ["calendar"] = ["model"],
        ["splitbutton"] = ["type", "disabled", "tabindex", "on-click"],
        ["togglebutton"] = ["is-checked", "disabled", "tabindex"],
        ["linklabel"] = ["on-click"],
        ["combobox"] = ["text", "suggestions", "on-value-changed"],
        ["numericupdown"] = ["value", "minimum", "maximum", "increment",
            "is-enabled", "is-tab-stop", "on-value-changed"],
        ["rating"] = ["value", "maximum", "is-enabled", "is-tab-stop"],
        ["rangeslider"] = ["minimum", "maximum", "lower-value", "upper-value",
            "is-enabled", "is-tab-stop", "on-selection-changed"],
        ["colourfield"] = ["text"],
        ["colourpicker"] = ["selected-colour"],
        ["timepicker"] = ["selected-time", "picker-mode", "time-precision"],
        ["datepicker"] = ["selected-date", "picker-mode"],
        ["groupbox"] = ["caption"],
        ["expander"] = ["caption", "is-expanded"],
        ["toolbar"] = ["overflow"],
        ["scrollpanel"] = ["viewport-height", "horizontal-scroll-bar"],
        ["scrollbar"] = ["viewport", "orientation"],
        ["splitcontainer"] = ["orientation", "collapsed-pane", "preferred-first-size",
            "first-pane-minimum", "second-pane-minimum", "divider-thickness"],
        ["tabview"] = ["selected-index", "show-close-buttons", "allow-reordering"],
    };

    private static readonly Dictionary<(string Tag, string? InputKind), string[]> HtmlByTag = new()
    {
        [("input", "integer")] = ["type", "min", "max", "step", "size", "placeholder",
            "on-text-changed", "disabled", "readonly", "tabindex"],
        [("input", "slider")] = ["type", "value", "min", "max", "step", "form",
            "disabled", "tabindex"],
        [("input", "checkbox")] = ["type", "checked", "disabled", "tabindex",
            "gubb-three-state", "gubb-indeterminate", "gubb-appearance"],
        [("input", "radiobutton")] = ["type", "name", "checked", "disabled", "tabindex"],
        [("input", "button")] = ["type", "value", "on-click", "disabled", "tabindex",
            "gubb-default", "gubb-cancel"],
        [("input", "textbox")] = ["type", "value", "placeholder", "maxlength", "size",
            "on-text-changed", "disabled", "readonly", "tabindex"],
        [("textarea", null)] = ["wrap", "placeholder", "maxlength", "disabled", "readonly",
            "tabindex", "on-text-changed", "gubb-highlight", "gubb-highlight-palette"],
        [("button", null)] = ["type", "on-click", "disabled", "tabindex", "gubb-default", "gubb-cancel"],
        [("select", null)] = ["disabled", "tabindex", "on-selection-changed",
            "gubb-option-text", "gubb-option-value", "gubb-option-selector"],
        [("progress", null)] = ["value", "max", "gubb-is-enabled"],
        [("label", null)] = ["for", "gubb-is-enabled"],
        [("img", null)] = ["src", "alt"],
        [("a", null)] = ["href"],
        [("div", null)] = ["gubb-instance", "gubb-src"],
        [("details", null)] = ["open"],
        [("td", null)] = ["colspan", "rowspan"],
        [("th", null)] = ["colspan", "rowspan"],
        [("colgroup", null)] = ["span"],
        [("col", null)] = ["span"],
    };

    internal static string InputKind(string type) => type.ToLowerInvariant() switch
    {
        "range" => "slider",
        "button" => "button",
        "checkbox" => "checkbox",
        "radio" => "radiobutton",
        _ => "textbox"
    };

    internal static ReadOnlySpan<string> Stock(string kind) => StockByKind.GetValueOrDefault(kind);

    internal static ReadOnlySpan<string> Html(string tag, string kind) =>
        HtmlByTag.GetValueOrDefault((tag, tag == "input" ? kind : null));
}
