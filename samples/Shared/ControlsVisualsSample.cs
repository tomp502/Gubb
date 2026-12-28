using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class ControlsVisualsSample : IDisposable
{
    internal UiRoot Root { get; } = new();

    internal ControlsVisualsSample()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly referenceDate = today.Day == 1 ? today.AddDays(1) : today.AddDays(-1);
        Root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);

        var layout = new UiElement();
        layout.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        layout.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        layout.LocalStyle.Set(LayoutProperties.Gap, 8d);
        layout.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(560));

        var datePicker = new DatePicker(today) { Id = "visual-date-picker" };
        datePicker.Part.Id = "visual-date-picker-disclosure";
        datePicker.SetRange(today.AddYears(-5), today.AddYears(5));
        datePicker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(280));
        datePicker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        datePicker.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        layout.AddChild(datePicker);

        var calendar = new Calendar(today) { Id = "visual-calendar", SelectedDate = today };
        calendar.SetRange(today.AddYears(-5), today.AddYears(5));
        calendar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        calendar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(260));
        calendar.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        FindDay(calendar, today).Id = "visual-calendar-today";
        FindDay(calendar, referenceDate).Id = "visual-calendar-reference";
        FindByClass<Button>(calendar, "calendar-month").Id = "visual-calendar-month";
        FindByClass<Button>(calendar, "calendar-back").Id = "visual-calendar-back";
        layout.AddChild(calendar);

        var status = new Label { Id = "visual-toolbar-status", Text = "No toolbar command has run." };
        status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        status.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);

        var toolBar = new ToolBar { Id = "visual-toolbar" };
        toolBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(72));
        toolBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        toolBar.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        int invocationCount = 0;
        for (int index = 1; index <= 26; index++)
        {
            string caption = $"Command {index:00}";
            var command = new Button(caption) { Id = $"visual-toolbar-command-{index:00}" };
            command.Click += (_, _) =>
            {
                invocationCount++;
                status.Text = $"Last command: {caption}; calls: {invocationCount}.";
            };
            toolBar.AddChild(command);
        }

        toolBar.IsOverflowEnabled = true;
        Button more = toolBar.Children.OfType<Button>().Single(button => button.Caption == "More");
        more.Id = "visual-toolbar-more";
        layout.AddChild(toolBar);
        layout.AddChild(status);
        Root.AddChild(layout);
    }

    public void Dispose() => Root.Dispose();

    private static Button FindDay(Calendar calendar, DateOnly date) =>
        Descendants(calendar).OfType<Button>().Single(button =>
            button.Classes.Contains("calendar-day", StringComparer.Ordinal) &&
            button.Caption == date.Day.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static T FindByClass<T>(UiNode root, string className) where T : UiElement =>
        Descendants(root).OfType<T>().Single(element => element.Classes.Contains(className, StringComparer.Ordinal));

    private static IEnumerable<UiNode> Descendants(UiNode root)
    {
        foreach (UiNode child in root.Children)
        {
            yield return child;
            foreach (UiNode descendant in Descendants(child))
                yield return descendant;
        }
    }
}