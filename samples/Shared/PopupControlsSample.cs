using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;
using System.Globalization;

namespace Gubb.Playground;

internal sealed class PopupControlsSample
{
    private sealed class InputCounts
    {
        internal int TextBoxSubmits { get; set; }
        internal int SliderChanges { get; set; }
        internal int RangeSliderChanges { get; set; }
        internal int TextEditorChanges { get; set; }
        internal int ScrollPanelWheelEvents { get; set; }
    }

    private sealed class WheelTotals
    {
        internal double Horizontal { get; set; }
        internal double Vertical { get; set; }
    }

    private sealed record Controls(TextBox Field, Slider Slider, RangeSlider Range, TextEditor Editor,
        ScrollPanel Scroll, Button Apply, InputCounts Counts, WheelTotals Wheel);

    private readonly Button _open = new("Open popup controls") { Id = "popup-controls-open" };
    private readonly Button _openGridPopup = new("Open grid popup") { Id = "popup-controls-grid-open" };
    private readonly Label _result = new() { Id = "popup-controls-result", Text = "No controls applied" };
    private readonly TextBox _readback = new() { Id = "popup-controls-readback", IsReadOnly = true, Text = "No controls applied" };
    private int _applyCount;

    internal UiRoot Root { get; } = new();

    internal PopupControlsSample()
    {
        Size(_open, 200, 36);
        Block(_result, 700, 42);
        Size(_readback, 700, 36);
        Root.AddChild(_open);
        Root.AddChild(_result);
        Root.AddChild(_readback);
        BuildControls(Root, ApplyOrdinary);
        Size(_openGridPopup, 200, 36);
        Root.AddChild(_openGridPopup);
    }

    internal void Attach(UiWindow window)
    {
        _open.Click += (_, _) => window.TryOpenPopup(_open, 540, 500, popup =>
        {
            var content = new UiElement { Id = "popup-controls-content", Tag = "div" };
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(520));
            BuildControls(content, values =>
            {
                string result = Capture(values);
                popup.Commit(() => Publish(result));
            });
            return content;
        });
        _openGridPopup.Click += (_, _) => window.TryOpenPopup(_openGridPopup, 360, 240, CreateGridPopupContent);
    }

    private static UiElement CreateGridPopupContent(AnchoredPopup popup)
    {
        var content = new UiElement { Id = "popup-grid-content", Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));

        var before = new Button("Before grid") { Id = "popup-grid-before" };
        Size(before, 140, 36);

        var grid = new DataGrid([new DataGridColumn("Name", 150), new DataGridColumn("Value", 150)],
            [["First", "Second"]]) { Id = "popup-grid" };
        Size(grid, 310, 100);
        var status = new Label { Id = "popup-grid-status", Text = "CellChanged 0" };
        Size(status, 310, 36);
        int changeCount = 0;
        grid.CellChanged += (_, args) =>
        {
            changeCount++;
            string column = args.Column == 0 ? "Name" : "Value";
            status.Text = $"CellChanged {changeCount}: {column}='{args.NewText}'.";
        };

        var after = new Button("After grid") { Id = "popup-grid-after" };
        Size(after, 140, 36);

        content.AddChild(before);
        content.AddChild(grid);
        content.AddChild(after);
        content.AddChild(status);
        return content;
    }

    private Controls BuildControls(UiElement parent, Action<Controls> apply)
    {
        var field = new TextBox { Id = "popup-controls-text-box", Text = "0123456789abcdefghijklmnopqrst" };
        Size(field, 320, 36);
        var slider = new Slider { Id = "popup-controls-slider", Value = 40, SmallChange = 2, LargeChange = 12 };
        Size(slider, 320, 36);
        var range = new RangeSlider { Id = "popup-controls-range", SmallChange = 2, LargeChange = 12 };
        range.SetSelection(20, 60);
        Size(range, 320, 36);
        var editor = new TextEditor
        {
            Id = "popup-controls-editor",
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true,
            Text = string.Join("\n", Enumerable.Range(0, 14).Select(index =>
                $"editor line {index:D2}: {new string((char)('a' + index % 20), 100)}"))
        };
        Size(editor, 320, 96);

        var scroll = new ScrollPanel(146, horizontalScrollBar: true) { Id = "popup-controls-scroll" };
        scroll.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(460));
        scroll.Content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(640));
        var counts = new InputCounts();
        var wheel = new WheelTotals();
        for (int index = 0; index < 10; index++)
        {
            var row = new Label { Id = $"popup-controls-scroll-row-{index}", Text = $"Scrollable row {index}" };
            row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
            row.PointerWheel += (_, args) =>
            {
                counts.ScrollPanelWheelEvents++;
                wheel.Horizontal += args.HorizontalDelta;
                wheel.Vertical += args.VerticalDelta;
            };
            scroll.Content.AddChild(row);
        }

        field.Submitted += (_, _) => counts.TextBoxSubmits++;
        slider.ValueChanged += (_, _) => counts.SliderChanges++;
        range.SelectionChanged += (_, _) => counts.RangeSliderChanges++;
        editor.TextChanged += (_, _) => counts.TextEditorChanges++;
        var applyButton = new Button("Apply") { Id = "popup-controls-apply" };
        Size(applyButton, 120, 36);
        var controls = new Controls(field, slider, range, editor, scroll, applyButton, counts, wheel);
        applyButton.Click += (_, _) => apply(controls);

        parent.AddChild(field);
        parent.AddChild(slider);
        parent.AddChild(range);
        parent.AddChild(editor);
        parent.AddChild(scroll);
        parent.AddChild(applyButton);
        return controls;
    }

    private void ApplyOrdinary(Controls controls) => Publish(Capture(controls));

    private static string Capture(Controls controls)
    {
        string horizontalWheel = controls.Wheel.Horizontal.ToString("0.##", CultureInfo.InvariantCulture);
        string verticalWheel = controls.Wheel.Vertical.ToString("0.##", CultureInfo.InvariantCulture);
        string verticalOffset = controls.Scroll.Viewport.ScrollOffsetY.ToString("0.##", CultureInfo.InvariantCulture);
        string horizontalOffset = controls.Scroll.Viewport.ScrollOffsetX.ToString("0.##", CultureInfo.InvariantCulture);
        string counts = $"{controls.Counts.TextBoxSubmits}/{controls.Counts.SliderChanges}/" +
            $"{controls.Counts.RangeSliderChanges}/{controls.Counts.TextEditorChanges}/" +
            controls.Counts.ScrollPanelWheelEvents;
        return $"text={controls.Field.Text}; slider={controls.Slider.Value}; " +
            $"range={controls.Range.LowerValue}-{controls.Range.UpperValue}; " +
            $"editor={controls.Editor.Text.Replace("\n", "|")}; " +
            $"events={counts}; wheel={horizontalWheel},{verticalWheel}; " +
            $"scroll={verticalOffset},{horizontalOffset}; " +
            $"focus={FocusedId(controls.Field, controls.Slider, controls.Range, controls.Editor, controls.Apply) ?? "none"}";
    }

    private void Publish(string result)
    {
        _applyCount++;
        _result.Text = $"Applied {_applyCount}: {result}";
        _readback.Text = _result.Text;
    }

    private static string? FocusedId(params Control[] controls)
    {
        foreach (Control control in controls)
            if (control.IsFocused) return control.Id;
        return null;
    }

    private static void Size(UiElement element, double width, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private static void Block(UiElement element, double width, double height) => Size(element, width, height);
}
