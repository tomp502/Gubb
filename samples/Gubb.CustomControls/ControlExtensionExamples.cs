using System.Globalization;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.CustomControls;

/// <summary>A Button subclass that preserves Click and then publishes its own notification.</summary>
public sealed class NotifyingButton(string caption) : Button(caption)
{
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

/// <summary>Registers the derived types for the compiled kinds their base classes already implement.</summary>
public static class ControlExtensionFactories
{
    public static CompiledUiRegistry Register(CompiledUiRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return registry
            .UseControlFactory<NotifyingButton>("button", static _ => new NotifyingButton(""))
            .UseControlFactory<ViewportLabelEditor>("textarea", static _ => new ViewportLabelEditor());
    }
}
