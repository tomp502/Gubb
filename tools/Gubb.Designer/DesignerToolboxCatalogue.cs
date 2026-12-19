using System;
using System.Collections.Generic;

namespace Gubb.Designer;

internal sealed class DesignerToolboxEntry
{
    internal DesignerToolboxEntry(string kind, string caption, string groupKey, string groupCaption,
        string? visualStudioUnavailableReason = null, bool standalone = true)
    {
        Kind = kind;
        Caption = caption;
        GroupKey = groupKey;
        GroupCaption = groupCaption;
        VisualStudioUnavailableReason = visualStudioUnavailableReason;
        Standalone = standalone;
    }

    public string Kind { get; }
    public string Caption { get; }
    public string GroupKey { get; }
    public string GroupCaption { get; }
    public string? VisualStudioUnavailableReason { get; }
    public bool Standalone { get; }
}

internal static class DesignerToolboxCatalogue
{
    internal sealed class GroupDefinition
    {
        internal GroupDefinition(string key, string caption)
        {
            Key = key;
            Caption = caption;
        }

        public string Key { get; }
        public string Caption { get; }
    }

    private static readonly GroupDefinition[] Groups =
    {
        new GroupDefinition("inputs", "Inputs"),
        new GroupDefinition("choices", "Choices and pickers"),
        new GroupDefinition("containers", "Containers and navigation"),
        new GroupDefinition("data", "Data"),
        new GroupDefinition("display", "Display")
    };

    private static readonly DesignerToolboxEntry[] ToolboxEntries =
    {
        Entry("label", "Label", "display"),
        Entry("button", "Button", "display"),
        Entry("textbox", "TextBox", "inputs"),
        Entry("slider", "Slider", "inputs"),
        Entry("rangeslider", "RangeSlider", "inputs"),
        Entry("progress", "ProgressBar", "inputs"),
        Entry("rating", "Rating", "inputs", "No complete starter is available yet."),
        Entry("checkbox", "CheckBox", "choices"),
        Entry("select", "DropDownList", "choices"),
        Entry("listbox", "ListBox", "choices"),
        Entry("treeview", "TreeView", "data"),
        Entry("groupbox", "GroupBox", "containers"),
        Entry("expander", "Expander", "containers"),
        Entry("scrollpanel", "ScrollPanel", "containers"),
        Entry("timepicker", "TimePicker", "choices"),
        Entry("colourpicker", "ColourPicker", "choices"),
        Entry("datepicker", "DatePicker", "choices"),
        Entry("domainupdown", "DomainUpDown", "inputs"),
        Entry("barchart", "BarChart", "data"),
        Entry("numericupdown", "NumericUpDown", "inputs"),
        Entry("togglebutton", "ToggleButton", "choices"),
        Entry("linklabel", "LinkLabel", "choices", "The compiler requires a real Click handler; Designer-only no-op handlers are not allowed in app source."),
        Entry("combobox", "ComboBox", "choices"),
        Entry("listview", "ListView", "data"),
        Entry("toolbar", "ToolBar", "containers"),
        Entry("textarea", "TextEditor", "inputs"),
        Entry("colourfield", "ColourField", "display"),
        Entry("tabview", "TabView", "containers"),
        Entry("splitcontainer", "SplitContainer", "containers"),
        Entry("propertygrid", "PropertyGrid", "data"),
        Entry("datagrid", "DataGrid", "data"),
        Entry("richtextview", "RichTextView", "display"),
        Entry("statusbar", "StatusBar", "display"),
        Entry("calendar", "Calendar", "choices"),
        Entry("filebrowser", "FileBrowser", "containers", "FileBrowser requires the hosted file-browser service, which the Visual Studio preview does not provide."),
        Entry("image", "Image", "display"),
        Entry("radiobutton", "RadioButton group", "choices"),
        Entry("scrollbar", "ScrollBar with viewport", "containers"),
        Entry("container", "Container", "containers", standalone: false)
    };

    internal static IReadOnlyList<DesignerToolboxEntry> Entries { get; } = ToolboxEntries;
    internal static IReadOnlyList<GroupDefinition> GroupDefinitions { get; } = Groups;
    internal static IReadOnlyList<string> GroupKeys { get; } = Array.ConvertAll(Groups, group => group.Key);

    internal static bool CanInsertInVisualStudio(string? kind)
    {
        foreach (DesignerToolboxEntry entry in ToolboxEntries)
            if (entry.Kind == kind) return entry.VisualStudioUnavailableReason is null;
        return false;
    }

    private static DesignerToolboxEntry Entry(string kind, string caption, string group,
        string? visualStudioUnavailableReason = null, bool standalone = true) =>
        new DesignerToolboxEntry(kind, caption, group, FindGroup(group).Caption, visualStudioUnavailableReason, standalone);

    private static GroupDefinition FindGroup(string key)
    {
        foreach (GroupDefinition group in Groups)
            if (group.Key == key) return group;
        throw new KeyNotFoundException(key);
    }
}
