using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal static class GalleryExamples
{
    // gallery-source:button.usage:start
    internal static void Button(GalleryControls controls)
    {
        controls.GalleryButton.Click += (_, _) => controls.GalleryButtonLabel.Text = "Applied";
    }
    // gallery-source:button.usage:end

    // gallery-source:toggle-button.usage:start
    internal static void ToggleButton(GalleryControls controls)
    {
        controls.GalleryToggle.IsChecked = true;
    }
    // gallery-source:toggle-button.usage:end

    // gallery-source:check-box.usage:start
    internal static void CheckBox(GalleryControls controls)
    {
        controls.GalleryCheck.IsChecked = true;
    }
    // gallery-source:check-box.usage:end

    // gallery-source:radio-button.usage:start
    internal static void RadioButton(GalleryControls controls)
    {
        var selectedMode = controls.GalleryRadio.Group.SelectedButton;
    }
    // gallery-source:radio-button.usage:end

    // gallery-source:segmented-choice.usage:start
    internal static void SegmentedChoice(GalleryControls controls)
    {
        RadioButton day = controls.GallerySegmentDay;
        RadioButton week = controls.GallerySegmentWeek;
        RadioButton month = controls.GallerySegmentMonth;
        Label readout = controls.GallerySegmentReadout;
        RadioButtonGroup period = week.Group;
        string PeriodText(RadioButton? selected) => selected == day ? "Period: Day"
            : selected == week ? "Period: Week"
            : selected == month ? "Period: Month" : "Period: none";
        readout.Text = PeriodText(period.SelectedButton);
        period.SelectionChanged += (_, args) => readout.Text = PeriodText(args.NewButton);
    }
    // gallery-source:segmented-choice.usage:end

    // gallery-source:slider.usage:start
    internal static void Slider(GalleryControls controls)
    {
        controls.GallerySlider.Value = 48;
    }
    // gallery-source:slider.usage:end

    // gallery-source:numeric-up-down.usage:start
    internal static void NumericUpDown(GalleryControls controls)
    {
        controls.GalleryNumber.Value = 4;
    }
    // gallery-source:numeric-up-down.usage:end

    // gallery-source:domain-up-down.usage:start
    internal static void DomainUpDown(GalleryControls controls)
    {
        controls.GalleryDomain.SelectedIndex = 0;
    }
    // gallery-source:domain-up-down.usage:end

    // gallery-source:combo-box.usage:start
    internal static void ComboBox(GalleryControls controls)
    {
        controls.GalleryChoice.Text = "Wayland";
    }
    // gallery-source:combo-box.usage:end

    // gallery-source:drop-down-list.usage:start
    internal static void DropDownList(GalleryControls controls)
    {
        controls.GalleryDropdown.SelectedIndex = 1;
    }
    // gallery-source:drop-down-list.usage:end

    // gallery-source:label.usage:start
    internal static void Label(GalleryControls controls)
    {
        controls.GalleryLabelPlain.Text = "Ready";
    }
    // gallery-source:label.usage:end

    // gallery-source:text-box.usage:start
    internal static void TextBox(GalleryControls controls)
    {
        controls.GalleryReadonly.Text = "Read-only value";
    }
    // gallery-source:text-box.usage:end

    // gallery-source:text-editor.usage:start
    internal static void TextEditor(GalleryControls controls)
    {
        controls.GalleryEditorHighlighted.Text = "Updated text";
    }
    // gallery-source:text-editor.usage:end

    // gallery-source:tree-view.usage:start
    internal static void TreeView(GalleryControls controls)
    {
        var selectedNode = controls.GalleryTree.SelectedNode;
    }
    // gallery-source:tree-view.usage:end

    // gallery-source:list-box.usage:start
    internal static void ListBox(GalleryControls controls)
    {
        var selectedItem = controls.GalleryListBox.SelectedItem;
    }
    // gallery-source:list-box.usage:end

    // gallery-source:list-view.usage:start
    internal static void ListView(GalleryControls controls)
    {
        var selectedRow = controls.GalleryListView.SelectedItem;
    }
    // gallery-source:list-view.usage:end

    // gallery-source:data-grid.usage:start
    internal static void DataGrid(GalleryControls controls)
    {
        string status = controls.GalleryGrid.GetCellText(0, 0);
    }
    // gallery-source:data-grid.usage:end

    // gallery-source:date-picker.usage:start
    internal static void DatePicker(GalleryControls controls)
    {
        DatePicker picker = controls.GalleryDateMasked;
        Label committedDate = controls.GalleryDateMaskedCommitted;
        picker.SelectionChanged += (_, args) =>
            committedDate.Text = $"Committed date: {args.NewDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "<none>"}";
    }
    // gallery-source:date-picker.usage:end

    // gallery-source:calendar.usage:start
    internal static void Calendar(GalleryControls controls)
    {
        var selectedDate = controls.GalleryCalendar.SelectedDate;
    }
    // gallery-source:calendar.usage:end

    // gallery-source:time-picker.usage:start
    internal static void TimePicker(GalleryControls controls)
    {
        TimePicker picker = controls.GalleryTimeMasked;
        Label committedTime = controls.GalleryTimeMaskedCommitted;
        picker.SelectionChanged += (_, args) =>
            committedTime.Text = $"Committed time: {args.NewTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";
    }
    // gallery-source:time-picker.usage:end

    // gallery-source:colour-picker.usage:start
    internal static void ColourPicker(GalleryControls controls)
    {
        var selectedColour = controls.GalleryColourPicker.SelectedColour;
    }
    // gallery-source:colour-picker.usage:end

    // gallery-source:colour-field.usage:start
    internal static void ColourField(GalleryControls controls)
    {
        ColourField field = controls.GalleryColourField;
        Label readout = controls.GalleryColourFieldSwatch;
        void UpdateSwatchReadout()
        {
            field.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? background);
            readout.Text = background is { } colour
                ? $"Swatch: #{colour.R:x2}{colour.G:x2}{colour.B:x2}"
                : "Swatch: none";
        }
        UpdateSwatchReadout();
        field.Editor.TextChanged += (_, _) => UpdateSwatchReadout();
    }
    // gallery-source:colour-field.usage:end

    // gallery-source:group-box.usage:start
    internal static void GroupBox(GalleryControls controls)
    {
        controls.GalleryGroup.Caption = "Connection";
    }
    // gallery-source:group-box.usage:end

    // gallery-source:expander.usage:start
    internal static void Expander(GalleryControls controls)
    {
        controls.GalleryExpander.IsExpanded = true;
    }
    // gallery-source:expander.usage:end

    // gallery-source:tab-view.usage:start
    internal static void TabView(GalleryControls controls)
    {
        controls.CombinedTabs.SelectedIndex = 1;
    }
    // gallery-source:tab-view.usage:end

    // gallery-source:split-container.usage:start
    internal static void SplitContainer(GalleryControls controls)
    {
        var orientation = controls.GallerySplit.Orientation;
    }
    // gallery-source:split-container.usage:end

    // gallery-source:property-grid.usage:start
    internal static void PropertyGrid(GalleryControls controls)
    {
        var items = controls.GalleryPropertyGrid.Items;
    }
    // gallery-source:property-grid.usage:end

    // gallery-source:scroll-bar.usage:start
    internal static void ScrollBar(GalleryControls controls)
    {
        controls.GalleryScrollbar.IsEnabled = false;
    }
    // gallery-source:scroll-bar.usage:end

    // gallery-source:progress-bar.usage:start
    internal static void ProgressBar(GalleryControls controls)
    {
        controls.GalleryProgressSquare.Value = 64;
    }
    // gallery-source:progress-bar.usage:end

    // gallery-source:bar-chart.usage:start
    internal static void BarChart(GalleryControls controls)
    {
        var bars = controls.GalleryChart.Bars;
    }
    // gallery-source:bar-chart.usage:end

    // gallery-source:rich-text-view.usage:start
    internal static void RichTextView(GalleryControls controls)
    {
        var runs = controls.GalleryRichText.Runs;
    }
    // gallery-source:rich-text-view.usage:end

    // gallery-source:status-bar.usage:start
    internal static void StatusBar(GalleryControls controls)
    {
        controls.GalleryStatus.Panels[0].Text = "Ready";
    }
    // gallery-source:status-bar.usage:end

    // gallery-source:image.usage:start
    internal static void Image(GalleryControls controls)
    {
        var imageSource = controls.GalleryImage.Source;
    }
    // gallery-source:image.usage:end

    // gallery-source:file-browser.usage:start
    internal static void FileBrowser(GalleryControls controls)
    {
        var fileBrowser = new UiFileBrowser(AppContext.BaseDirectory);
        controls.GalleryFileBrowserFrame.AddChild(fileBrowser);
    }
    // gallery-source:file-browser.usage:end

    // gallery-source:binding.usage:start
    internal static void Binding(GalleryControls controls, GalleryBindingModel model, ICollection<IDisposable> bindings)
    {
        bindings.Add(UiBinding.BindText(controls.GalleryBindingText, model, nameof(GalleryBindingModel.Text), source => source.Text,
            (source, value) => source.Text = value));
        bindings.Add(UiBinding.BindChecked(controls.GalleryBindingCheck, model, nameof(GalleryBindingModel.Checked), source => source.Checked,
            (source, value) => source.Checked = value));
        bindings.Add(UiBinding.BindOneWay(controls.GalleryBindingReadout, model, nameof(GalleryBindingModel.Readout),
            source => source.Readout, (target, value) => target.Text = value));
        controls.GalleryBindingUpdate.Click += (_, _) => { model.Text = "From model"; model.Checked = true; };
    }
    // gallery-source:binding.usage:end

    // gallery-source:button.cs:start
    internal static Button CreateButton() => new("Apply");
    // gallery-source:button.cs:end

    // gallery-source:split-button.cs:start
    internal static SplitButton CreateSplitButton() => new();
    // gallery-source:split-button.cs:end

    // gallery-source:toggle-button.cs:start
    internal static ToggleButton CreateToggleButton() => new("Pin");
    // gallery-source:toggle-button.cs:end

    // gallery-source:check-box.cs:start
    internal static CheckBox CreateCheckBox() => new();
    // gallery-source:check-box.cs:end

    // gallery-source:radio-button.cs:start
    internal static RadioButton CreateRadioButton(UiRoot root)
    {
        var group = new RadioButtonGroup(root);
        return new RadioButton(group);
    }
    // gallery-source:radio-button.cs:end

    // gallery-source:segmented-choice.cs:start
    internal static (RadioButton Day, RadioButton Week, RadioButton Month) CreateSegmentedChoice(UiRoot root)
    {
        var group = new RadioButtonGroup(root);
        return (new RadioButton(group), new RadioButton(group), new RadioButton(group));
    }
    // gallery-source:segmented-choice.cs:end

    // gallery-source:slider.cs:start
    internal static Slider CreateSlider() => new();
    // gallery-source:slider.cs:end

    // gallery-source:range-slider.cs:start
    internal static RangeSlider CreateRangeSlider() => new();
    // gallery-source:range-slider.cs:end

    // gallery-source:numeric-up-down.cs:start
    internal static NumericUpDown CreateNumericUpDown() => new();
    // gallery-source:numeric-up-down.cs:end

    // gallery-source:domain-up-down.cs:start
    internal static DomainUpDown CreateDomainUpDown() => new(["Local", "Remote"], selectedIndex: 0);
    // gallery-source:domain-up-down.cs:end

    // gallery-source:combo-box.cs:start
    internal static ComboBox CreateComboBox() =>
        new(["Win32", "Wayland", "Vulkan"], text: "Win32", suggestionsEnabled: true);
    // gallery-source:combo-box.cs:end

    // gallery-source:drop-down-list.cs:start
    internal static DropDownList CreateDropDownList() => new(
        [new("Local", "Local"), new("Remote", "Remote"), new("Build", "Build")], selectedIndex: 0);
    // gallery-source:drop-down-list.cs:end

    // gallery-source:label.cs:start
    internal static Label CreateLabel() => new() { Text = "Ready" };
    // gallery-source:label.cs:end

    // gallery-source:text-box.cs:start
    internal static TextBox CreateTextBox() => new() { Text = "Search" };
    // gallery-source:text-box.cs:end

    // gallery-source:text-editor.cs:start
    internal static TextEditor CreateTextEditor() => new() { Text = "Editable notes" };
    // gallery-source:text-editor.cs:end

    // gallery-source:tree-view.cs:start
    internal static TreeView CreateTreeView() => new();
    // gallery-source:tree-view.cs:end

    // gallery-source:list-box.cs:start
    internal static ListBox CreateListBox() => new();
    // gallery-source:list-box.cs:end

    // gallery-source:list-view.cs:start
    internal static ListView CreateListView() => new([new("Stage", 170), new("State", 140)]);
    // gallery-source:list-view.cs:end

    // gallery-source:data-grid.cs:start
    internal static DataGrid CreateDataGrid() => new(
        new[] { new DataGridColumn("Work item", 190), new DataGridColumn("State", 150) },
        new IReadOnlyList<string>[] { new[] { "Window", "Ready" } });
    // gallery-source:data-grid.cs:end

    // gallery-source:date-picker.cs:start
    internal static DatePicker CreateDatePicker() => new(new DateOnly(2026, 11, 22));
    // gallery-source:date-picker.cs:end

    // gallery-source:calendar.cs:start
    internal static Gubb.Controls.Calendar CreateCalendar() => new(new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1));
    // gallery-source:calendar.cs:end

    // gallery-source:time-picker.cs:start
    internal static TimePicker CreateTimePicker() => new(new TimeOnly(9, 30));
    // gallery-source:time-picker.cs:end

    // gallery-source:colour-picker.cs:start
    internal static ColourPicker CreateColourPicker() => new(new RgbColor(49, 93, 146));
    // gallery-source:colour-picker.cs:end

    // gallery-source:colour-field.cs:start
    internal static ColourField CreateColourField() => new();
    // gallery-source:colour-field.cs:end

    // gallery-source:group-box.cs:start
    internal static GroupBox CreateGroupBox() => new();
    // gallery-source:group-box.cs:end

    // gallery-source:expander.cs:start
    internal static Expander CreateExpander() => new("Build options");
    // gallery-source:expander.cs:end

    // gallery-source:tab-view.cs:start
    internal static TabView CreateTabView() => new(
        [("First", new Label { Text = "First page" }), ("Second", new Label { Text = "Second page" })]);
    // gallery-source:tab-view.cs:end

    // gallery-source:split-container.cs:start
    internal static SplitContainer CreateSplitContainer() => new();
    // gallery-source:split-container.cs:end

    // gallery-source:property-grid.cs:start
    internal static PropertyGrid CreatePropertyGrid() => new([
        new PropertyGridItem("build", "Build", "Ready")]);
    // gallery-source:property-grid.cs:end

    // gallery-source:scroll-panel.cs:start
    internal static ScrollPanel CreateScrollPanel() => new();
    // gallery-source:scroll-panel.cs:end

    // gallery-source:scroll-bar.cs:start
    internal static (ScrollViewport Viewport, ScrollBar Vertical, ScrollBar Horizontal) CreateScrollBars()
    {
        var viewport = new ScrollViewport();
        var vertical = new ScrollBar(viewport, ScrollBarOrientation.Vertical);
        var horizontal = new ScrollBar(viewport, ScrollBarOrientation.Horizontal);

        return (viewport, vertical, horizontal);
    }
    // gallery-source:scroll-bar.cs:end

    // gallery-source:progress-bar.cs:start
    internal static ProgressBar CreateProgressBar() => new();
    // gallery-source:progress-bar.cs:end

    // gallery-source:bar-chart.cs:start
    internal static BarChart CreateBarChart() => new(100);
    // gallery-source:bar-chart.cs:end

    // gallery-source:rich-text-view.cs:start
    internal static RichTextView CreateRichTextView() => new([new("Build: ready")]);
    // gallery-source:rich-text-view.cs:end

    // gallery-source:status-bar.cs:start
    internal static StatusBar CreateStatusBar() => new([new("Ready", 120)]);
    // gallery-source:status-bar.cs:end

    // gallery-source:tool-bar.cs:start
    internal static ToolBar CreateToolBar() => new();
    // gallery-source:tool-bar.cs:end

    // gallery-source:link-label.cs:start
    internal static LinkLabel CreateLinkLabel() => new("Open details");
    // gallery-source:link-label.cs:end

    // gallery-source:image.cs:start
    internal static Image CreateImage() => new();
    // gallery-source:image.cs:end

    // gallery-source:file-browser.cs:start
    internal static UiFileBrowser CreateFileBrowser(string directory) => new(directory);
    // gallery-source:file-browser.cs:end

    // gallery-source:menus.cs:start
    internal static UiMenuAction CreateMenuAction(Action activate) => new("Open", true, activate);
    // gallery-source:menus.cs:end

}

internal sealed class GalleryBindingModel : INotifyPropertyChanged
{
    private const int MaximumLabelTextLength = 4096;

    private string _text = "Original";
    private bool _checked;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            PropertyChanged?.Invoke(this, new(nameof(Text)));
            PropertyChanged?.Invoke(this, new(nameof(Readout)));
        }
    }

    internal bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            PropertyChanged?.Invoke(this, new(nameof(Checked)));
            PropertyChanged?.Invoke(this, new(nameof(Readout)));
        }
    }

    internal string Readout
    {
        get
        {
            string suffix = Checked ? " | On" : " | Off";
            int maximumValueLength = MaximumLabelTextLength - suffix.Length;
            if (Text.Length <= maximumValueLength)
                return Text + suffix;

            int prefixLength = maximumValueLength - 1;
            if (char.IsHighSurrogate(Text[prefixLength - 1]))
                prefixLength--;
            return Text[..prefixLength] + "…" + suffix;
        }
    }
}

internal sealed partial class CombinedThemesFormSample
{
    private void ConfigureGalleryHandlers(Dictionary<string, EventHandler> handlers)
    {
        // gallery-source:split-button.usage:start
        handlers["gallery-split-save"] = (_, _) => SetSplitButtonStatus("Save");
        // gallery-source:split-button.usage:end

        // gallery-source:range-slider.usage:start
        handlers["range-slider-readout"] = (_, args) =>
        {
            if (args is RangeSliderSelectionChangedEventArgs selection &&
                _rangeSliderReadout is { IsDisposed: false } readout)
                readout.Text = $"{selection.LowerValue}–{selection.UpperValue}";
        };
        // gallery-source:range-slider.usage:end

        // gallery-source:scroll-panel.usage:start
        handlers["disable-scroll"] = (_, _) =>
        {
            bool enabled = !_controls.GalleryScroll.Viewport.IsEnabled;
            _controls.GalleryScroll.Viewport.IsEnabled = enabled;
            _controls.GalleryScroll.VerticalScrollBar.IsEnabled = enabled;
            _controls.ScrollbarButton.Caption = enabled ? "Disable scrolling" : "Enable scrolling";
            SetStatus(enabled
                ? "ScrollPanel scrolling enabled."
                : "ScrollPanel scrolling disabled by the application.");
        };
        // gallery-source:scroll-panel.usage:end

        // gallery-source:tool-bar.usage:start
        handlers["gallery-toolbar-refresh"] = (_, _) => SetStatus("Preview toolbar: Refreshed.");
        handlers["gallery-toolbar-open"] = (_, _) => SetStatus("Preview toolbar: Open selected.");
        handlers["gallery-toolbar-save"] = (_, _) => SetStatus("Preview toolbar: Saved.");
        // gallery-source:tool-bar.usage:end

        // gallery-source:link-label.usage:start
        handlers["gallery-link"] = (_, _) => SetStatus("Gallery LinkLabel activated.");
        // gallery-source:link-label.usage:end

        // gallery-source:menus.usage:start
        handlers["open-dialog"] = (_, _) => RequestOpen();
        handlers["about-dialog"] = (_, _) => StartMessageDialog("About Gubb",
            "Gubb is a native GUI toolkit with HTML and CSS authoring.");
        handlers["counter"] = (_, _) => _controls.GalleryCounter.Caption = $"Clicks: {++_clicks}";
        // gallery-source:menus.usage:end

        handlers["show-menus"] = (_, _) => ShowMenusPage();
    }
}
