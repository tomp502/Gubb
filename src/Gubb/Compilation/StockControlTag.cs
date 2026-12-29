namespace Gubb.Compilation;

internal readonly record struct StockControlTag(string Name, string Kind, string HostTag);

internal static class StockControlTags
{
    private static readonly StockControlTag[] Tags =
    [
        new("gubb-list-box", "listbox", "ul"),
        new("gubb-menu-bar", "element", "ul"),
        new("gubb-split-button", "splitbutton", "button"),
        new("gubb-toggle-button", "togglebutton", "button"),
        new("gubb-link-label", "linklabel", "span"),
        new("gubb-status-bar", "statusbar", "footer"),
        new("gubb-tree-view", "treeview", "div"),
        new("gubb-list-view", "listview", "div"),
        new("gubb-domain-up-down", "domainupdown", "div"),
        new("gubb-bar-chart", "barchart", "div"),
        new("gubb-property-grid", "propertygrid", "div"),
        new("gubb-data-grid", "datagrid", "div"),
        new("gubb-rich-text-view", "richtextview", "div"),
        new("gubb-numeric-up-down", "numericupdown", "div"),
        new("gubb-rating", "rating", "div"),
        new("gubb-group-box", "groupbox", "div"),
        new("gubb-file-browser", "filebrowser", "div"),
        new("gubb-expander", "expander", "div"),
        new("gubb-tool-bar", "toolbar", "div"),
        new("gubb-combo-box", "combobox", "div"),
        new("gubb-colour-field", "colourfield", "div"),
        new("gubb-time-picker", "timepicker", "div"),
        new("gubb-colour-picker", "colourpicker", "div"),
        new("gubb-date-picker", "datepicker", "div"),
        new("gubb-calendar", "calendar", "div"),
        new("gubb-scroll-viewport", "scrollviewport", "div"),
        new("gubb-scroll-bar", "scrollbar", "div"),
        new("gubb-scroll-panel", "scrollpanel", "div"),
        new("gubb-split-container", "splitcontainer", "div"),
        new("gubb-tab-view", "tabview", "div"),
        new("gubb-range-slider", "rangeslider", "div")
    ];

    internal static IReadOnlyList<StockControlTag> All => Tags;

    internal static string NameForKind(string kind)
    {
        // A generic element can also represent ordinary HTML. Its kind alone never selects a menu.
        if (kind != "element")
            foreach (StockControlTag tag in Tags)
                if (tag.Kind == kind) return tag.Name;

        throw new ArgumentException($"No unique stock HTML name for control kind '{kind}'.", nameof(kind));
    }

    internal static string? GetEffectiveHostTag(string? name, string kind)
    {
        if (name is null) return null;
        return TryGet(name, out StockControlTag stock) && stock.Kind == kind ? stock.HostTag : name;
    }

    internal static string? GetFrameworkHostTag(string? name) =>
        name is not null && TryGet(name, out StockControlTag stock) ? stock.HostTag : name;

    internal static bool TryGet(string name, out StockControlTag tag)
    {
        if (!name.StartsWith("gubb-", StringComparison.Ordinal))
        {
            tag = default;
            return false;
        }

        foreach (StockControlTag candidate in Tags)
        {
            if (!StringComparer.Ordinal.Equals(candidate.Name, name)) continue;
            tag = candidate;
            return true;
        }

        tag = default;
        return false;
    }
}
