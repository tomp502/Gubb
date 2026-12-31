using System.Globalization;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.CustomControls;

/// <summary>A Button subclass that preserves Click and then publishes its own notification.</summary>
public sealed class NotifyingButton : Button
{
    public NotifyingButton() { }

    public NotifyingButton(string caption) : base(caption) { }

    public event EventHandler? AfterClick;

    protected override void OnClick(EventArgs args)
    {
        base.OnClick(args);
        AfterClick?.Invoke(this, args);
    }
}

/// <summary>A TextEditor subclass that draws a small line label in CSS-reserved left padding.</summary>
public sealed class ViewportLabelEditor : TextEditor
{
    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        base.BuildContentDrawing(input, drawing);

        TextEditorViewport viewport = GetViewport(input);
        double gutterWidth = Math.Max(0, input.ContentOriginX);
        if (gutterWidth == 0) return;

        foreach (TextEditorViewportRow row in viewport.VisibleRows)
        {
            if (!row.IsFirstVisualRow) continue;
            drawing.DrawText((row.LogicalLine + 1).ToString(CultureInfo.InvariantCulture),
                new LogicalBounds(-gutterWidth, row.Top, gutterWidth, row.Height),
                TextAlignment.Right, baseline: row.Baseline);
        }
    }
}

/// <summary>A UiElement composite that assembles the supplied button and editor subclasses.</summary>
public sealed class EditorPanel : UiElement
{
    public EditorPanel()
    {
        Tag = "section";
        AddClass("editor-panel");
        Editor = new ViewportLabelEditor();
        SaveButton = new NotifyingButton("Save");
        AddChild(Editor);
        AddChild(SaveButton);
    }

    public ViewportLabelEditor Editor { get; }
    public NotifyingButton SaveButton { get; }
}

/// <summary>A library control whose choices are hosted by the window's public anchored-popup API.</summary>
public sealed class ChoicePicker : UiElement
{
    private readonly UiWindow _window;
    private readonly Button _anchor = new("Colour: Blue");
    private readonly Label _selection = new() { Text = "Selected: Blue" };
    private string _selected = "Blue";

    public ChoicePicker(UiWindow window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        Tag = "section";
        _anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _selection.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        AddChild(_anchor);
        AddChild(_selection);
        // The popup may not fit; only a committed choice changes Selected.
        _anchor.Click += (_, _) => _window.TryOpenPopup(_anchor, 168, 96, CreatePopupContent);
    }

    /// <summary>Gets the currently selected colour name.</summary>
    public string Selected => _selected;

    public event EventHandler? SelectionChanged;

    private UiElement CreatePopupContent(AnchoredPopup popup)
    {
        var choices = new UiElement { Tag = "div" };
        choices.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        foreach (string choice in new[] { "Blue", "Green", "Orange" })
        {
            var button = new Button(choice);
            button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            button.Click += (_, _) => popup.Commit(() =>
            {
                if (string.Equals(_selected, choice, StringComparison.Ordinal)) return;
                _selected = choice;
                _anchor.Caption = $"Colour: {choice}";
                _selection.Text = $"Selected: {choice}";
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            });
            choices.AddChild(button);
        }
        return choices;
    }
}

/// <summary>A scrollable library view that receives wheel input over its own buttons.</summary>
public sealed class WheelCompositeView : UiElement
{
    private readonly ScrollViewport _viewport = new();
    private readonly UiElement _scrollContent = new();
    private readonly Button _firstPart = new("First part");
    private readonly Button _secondPart = new("Second part");
    private readonly TextEditor _editor = new() { Text = "Application editor" };

    public WheelCompositeView()
    {
        Tag = "section";
        AddClass("wheel-composite");
        SetBlock(_scrollContent);
        SetBlock(_firstPart, 34);
        SetBlock(_secondPart, 34);
        SetBlock(_viewport, 48);
        SetBlock(_editor, 36);
        _scrollContent.AddChild(_firstPart);
        _scrollContent.AddChild(_secondPart);
        _scrollContent.AddChild(_editor);
        _viewport.AddChild(_scrollContent);
        AddChild(_viewport);
    }

    /// <summary>Gets the independent editor contained in the view.</summary>
    public TextEditor Editor => _editor;

    protected override bool OwnsPointerWheelPart(UiElement hit) =>
        ReferenceEquals(hit.Parent, _scrollContent) &&
        (ReferenceEquals(hit, _firstPart) || ReferenceEquals(hit, _secondPart));

    /// <summary>Gets the compiled component registration for this view.</summary>
    public static CompiledComponentRegistration ComponentRegistration { get; } =
        new("example.wheel-composite", static () => new WheelCompositeView());

    private static void SetBlock(UiElement element, double? height = null)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (height is double pixels) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(pixels));
    }
}

/// <summary>Registers the derived types for the compiled kinds their base classes already implement.</summary>
public static class ControlExtensionFactories
{
    public static CompiledUiRegistry Register(CompiledUiRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.UseControlFactory<NotifyingButton>("button", static _ => new NotifyingButton());
        registry.UseControlFactory<ViewportLabelEditor>("textarea", static _ => new ViewportLabelEditor());
        return registry;
    }
}
