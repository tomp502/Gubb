using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;
using Gubb.Hosting.Win32;

namespace Gubb.Playground;

internal sealed class AccessibilityFormSample : IDisposable
{
    private readonly RadioButtonGroup _deliveryGroup;
    private readonly Dictionary<UiElement, string> _names = new();
    private readonly TextBox _account = new() { Text = "Avery" };
    private readonly TextBox _email = new() { Text = "avery@example.test" };
    private readonly TextEditor _notes = new() { Text = "Add delivery notes here." };
    private readonly TextEditor _summary = new() { Text = "The current form values appear here.", IsReadOnly = true };
    private readonly CheckBox _updates = new() { IsChecked = true };
    private readonly RadioButton _standard;
    private readonly RadioButton _express;
    private readonly ListBox _regions = new();
    private readonly ComboBox _search = new(["North depot", "South terminal"], "North depot");
    private readonly DropDownList _route = new(
        [new DropDownOption("Route A", "A"), new DropDownOption("Route B", "B")], selectedIndex: 0);
    private readonly Label _status = new() { Text = "Ready." };

    internal UiRoot Root { get; } = new();
    internal Win32AccessibilityOptions AccessibilityOptions => new() { Names = _names, Status = _status };

    internal AccessibilityFormSample()
    {
        _deliveryGroup = new RadioButtonGroup(Root);
        _standard = new RadioButton(_deliveryGroup);
        _express = new RadioButton(_deliveryGroup);
        _deliveryGroup.SelectedButton = _standard;

        _regions.AddItem(new ListItem("North"));
        _regions.AddItem(new ListItem("Central"));
        _regions.AddItem(new ListItem("South"));
        _regions.SelectedItem = _regions.Items[0];
        _regions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(76));
        _notes.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(68));
        _summary.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(68));
        _account.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));
        _email.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));
        _notes.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));
        _summary.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));
        _regions.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));
        _search.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));
        _route.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(240));

        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        content.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        content.LocalStyle.Set(LayoutProperties.Gap, 7);
        content.LocalStyle.Set(LayoutProperties.PaddingTop, 14d);
        content.LocalStyle.Set(LayoutProperties.PaddingRight, 16d);
        content.LocalStyle.Set(LayoutProperties.PaddingBottom, 14d);
        content.LocalStyle.Set(LayoutProperties.PaddingLeft, 16d);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);

        AddField(content, "Account name", _account);
        AddField(content, "Email address", _email);
        AddField(content, "Notes", _notes);
        AddField(content, "Summary", _summary);
        AddField(content, "Region", _regions);
        AddField(content, "Search region", _search);
        AddField(content, "Delivery route", _route);
        AddChoiceField(content, "Delivery speed");
        AddField(content, "Receive account updates", _updates);

        var actions = new UiElement();
        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(36));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(36));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var save = new Button("Save");
        var clear = new Button("Clear notes");
        save.Click += (_, _) =>
        {
            _summary.Text = $"{_account.Text} · {_email.Text} · {_route.SelectedValue ?? "No route"}";
            _status.Text = "Form saved.";
        };
        clear.Click += (_, _) => { _notes.Text = string.Empty; _status.Text = "Notes cleared."; };
        actions.AddChild(save);
        actions.AddChild(clear);
        content.AddChild(actions);
        _status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        _status.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(24));
        _status.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(24));
        _status.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        content.AddChild(_status);
        var scrollPanel = new ScrollPanel(660);
        scrollPanel.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(400));
        scrollPanel.Content.AddChild(content);
        Root.AddChild(scrollPanel);

        Name(_account, "Account name");
        Name(_email, "Email address");
        Name(_notes, "Notes");
        Name(_summary, "Summary");
        Name(_regions, "Region");
        Name(_search, "Search region");
        Name(_route, "Delivery route");
        Name(_standard, "Standard");
        Name(_express, "Express");
        Name(_updates, "Receive account updates");
        Name(save, "Save");
        Name(clear, "Clear notes");
    }

    public void Dispose() => _deliveryGroup.Dispose();

    private void AddField(UiElement content, string labelText, UiElement field)
    {
        double height = field switch
        {
            TextEditor => 68,
            ListBox => 76,
            _ => 36
        };
        AddFieldRow(content, labelText, height, row => row.AddChild(field));
    }

    private void AddChoiceField(UiElement content, string labelText) =>
        AddFieldRow(content, labelText, 36, row =>
        {
            row.AddChild(new Label { Text = "Standard" });
            row.AddChild(_standard);
            row.AddChild(new Label { Text = "Express" });
            row.AddChild(_express);
        });

    private void AddFieldRow(UiElement content, string labelText, double height, Action<UiElement> addFields)
    {
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
        row.LocalStyle.Set(LayoutProperties.Gap, 10);
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        row.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        row.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        row.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var label = new Label { Text = labelText };
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(138));
        label.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(138));
        row.AddChild(label);
        addFields(row);
        content.AddChild(row);
    }

    private void Name(UiElement element, string name) => _names.Add(element, name);
}
