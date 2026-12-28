using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Playground.Shared;
using Gubb.Ui;
using System.Globalization;

namespace Gubb.Playground;

internal sealed class PopupControlsSample
{
    private const string TextBoxClipboardOriginal = "0123456789abcdefghijklmnopqrst";
    private const string TextBoxClipboardReplacement = "replacement text";
    private const string TextEditorClipboardReplacement = "replacement editor line";
    private static readonly string TextEditorClipboardOriginal = string.Join("\n",
        Enumerable.Range(0, 14).Select(index =>
            $"editor line {index:D2}: {new string((char)('a' + index % 20), 100)}"));

    private enum HeldSliderAction
    {
        None,
        FocusTextBox,
        OpenPopup
    }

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
    private readonly Button _armHeldSliderFocusChange = new("Arm held Slider focus change")
        { Id = "popup-controls-arm-held-slider-focus-change" };
    private readonly Button _armHeldSliderPopup = new("Arm held Slider popup")
        { Id = "popup-controls-arm-held-slider-popup" };
    private const string HeldSliderPopupFieldId = "popup-controls-held-slider-popup-field";
    private readonly Label _result = new() { Id = "popup-controls-result", Text = "No controls applied" };
    private readonly TextBox _readback = new() { Id = "popup-controls-readback", IsReadOnly = true, Text = "No controls applied" };
    private readonly bool _heldKeyProof;
    private int _applyCount;
    private UiWindow? _window;
    private IDisposable? _testing;
    private Slider? _heldSlider;
    private HeldSliderAction _heldSliderAction;
    private int _sliderChangesBeforeFocusTransfer;

    internal UiRoot Root { get; } = new();

    internal PopupControlsSample(bool heldKeyProof = false)
    {
        _heldKeyProof = heldKeyProof;
        Size(_open, 200, 36);
        Size(_result, 700, 42);
        Size(_readback, 700, 36);
        Root.AddChild(_open);
        Root.AddChild(_result);
        Root.AddChild(_readback);
        if (_heldKeyProof)
        {
            Size(_armHeldSliderFocusChange, 240, 36);
            Root.AddChild(_armHeldSliderFocusChange);
            Size(_armHeldSliderPopup, 200, 36);
            Root.AddChild(_armHeldSliderPopup);
        }
        BuildControls(Root, ApplyOrdinary, "ordinary", () => _window is { State: UiWindowState.Open });
        Size(_openGridPopup, 200, 36);
        Root.AddChild(_openGridPopup);
    }

    internal void Attach(UiWindow window)
    {
        _window = window;
        _testing = GubbTestHost.ConnectIfRequested(window);
        window.Closed += (_, _) =>
        {
            _testing?.Dispose();
            _testing = null;
        };
        if (_heldKeyProof)
        {
            _armHeldSliderFocusChange.Click += (_, _) => ArmHeldSlider(window, HeldSliderAction.FocusTextBox);
            _armHeldSliderPopup.Click += (_, _) => ArmHeldSlider(window, HeldSliderAction.OpenPopup);
        }

        _open.Click += (_, _) => window.TryOpenPopup(_open, 540, 500, popup =>
        {
            var content = new UiElement { Id = "popup-controls-content", Tag = "div" };
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(520));
            if (_testing is not null) _result.Text = "No controls applied";
            BuildControls(content, values =>
            {
                string result = Capture(values);
                popup.Commit(() => Publish(result));
            }, "popup", () => popup.IsOpen);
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

    private void BuildControls(UiElement parent, Action<Controls> apply, string scope, Func<bool> isCurrent)
    {
        var field = new TextBox { Id = "popup-controls-text-box", Text = TextBoxClipboardOriginal };
        Size(field, 320, 36);
        var slider = new Slider { Id = "popup-controls-slider", Value = 40, SmallChange = 2, LargeChange = 12 };
        if (_heldKeyProof)
        {
            slider.SetRange(0, 10_000);
            slider.Value = 4_000;
            if (ReferenceEquals(parent, Root)) _heldSlider = slider;
        }
        Size(slider, 320, 36);
        var range = new RangeSlider { Id = "popup-controls-range", SmallChange = 2, LargeChange = 12 };
        range.SetRange(0, _heldKeyProof ? 10_000 : 100);
        range.SetSelection(_heldKeyProof ? 2_000 : 20, _heldKeyProof ? 6_000 : 60);
        Size(range, 320, 36);
        var editor = new TextEditor
        {
            Id = "popup-controls-editor",
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true,
            Text = TextEditorClipboardOriginal
        };
        Size(editor, 320, 96);

        ClipboardSelectionProof? fieldClipboardProof = null;
        field.SelectionChanged += (_, _) =>
        {
            if (_testing is null) return;
            if (_window is not { State: UiWindowState.Open } window) return;
            fieldClipboardProof ??= new ClipboardSelectionProof(window, TextBoxClipboardOriginal,
                TextBoxClipboardReplacement, $"{scope} TextBox", _result, isCurrent);
            fieldClipboardProof.Observe(field.Text, field.SelectionStart, field.SelectionLength);
        };

        ClipboardSelectionProof? editorClipboardProof = null;
        editor.SelectionChanged += (_, _) =>
        {
            if (_testing is null) return;
            if (_window is not { State: UiWindowState.Open } window) return;
            editorClipboardProof ??= new ClipboardSelectionProof(window, TextEditorClipboardOriginal,
                TextEditorClipboardReplacement, $"{scope} TextEditor", _result, isCurrent);
            editorClipboardProof.Observe(editor.Text, editor.SelectionStart, editor.SelectionLength);
        };

        var scroll = new ScrollPanel(146, horizontalScrollBar: true) { Id = "popup-controls-scroll" };
        if (_heldKeyProof) scroll.VerticalScrollBar.Id = "popup-controls-scroll-bar";
        scroll.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(460));
        scroll.Content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(640));
        var counts = new InputCounts();
        var wheel = new WheelTotals();
        int rowCount = _heldKeyProof ? 100 : 10;
        for (int index = 0; index < rowCount; index++)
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
        slider.ValueChanged += (_, _) =>
        {
            counts.SliderChanges++;
            if (!_heldKeyProof || _window is not { } window || _heldSliderAction == HeldSliderAction.None)
                return;

            // Change focus on the second Slider change to check that later repeats do not reach the new target.
            _sliderChangesBeforeFocusTransfer++;
            if (_sliderChangesBeforeFocusTransfer < 2)
                return;

            HeldSliderAction action = _heldSliderAction;
            _heldSliderAction = HeldSliderAction.None;
            if (action == HeldSliderAction.OpenPopup)
            {
                OpenHeldSliderPopup(window, slider);
                return;
            }

            field.Select(0, 0);
            if (!window.TryFocus(field))
                throw new InvalidOperationException("The held-key proof TextBox could not receive focus after the Slider changed.");
        };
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

    private void ArmHeldSlider(UiWindow window, HeldSliderAction action)
    {
        _heldSliderAction = action;
        _sliderChangesBeforeFocusTransfer = 0;

        if (_heldSlider is not { } slider || !window.TryFocus(slider))
            throw new InvalidOperationException("The held-key proof Slider could not receive focus.");
    }

    private static void OpenHeldSliderPopup(UiWindow window, Slider slider)
    {
        bool requestAdmitted = window.TryOpenPopup(slider, 220, 56, _ =>
        {
            var content = new UiElement { Id = "popup-controls-held-slider-popup-content", Tag = "div" };
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
            var field = new TextBox { Id = HeldSliderPopupFieldId, Text = "popup draft" };
            Size(field, 180, 36);
            field.Select(0, 0);
            content.AddChild(field);
            return content;
        });
        if (!requestAdmitted)
            throw new InvalidOperationException("The held-key proof Slider could not open its anchored popup.");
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
}
