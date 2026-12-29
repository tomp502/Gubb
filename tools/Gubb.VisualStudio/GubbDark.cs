using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Gubb.VisualStudio;

internal static class GubbDark
{
    // WPF bridge for the Gubb Dark values in src/Gubb/Themes/Assets/GubbDark.html.
    public static readonly Brush SurfaceBrush = BrushFor("#111e2b");
    public static readonly Brush TextBrush = BrushFor("#e7f0f7");
    public static readonly Brush ButtonBrush = BrushFor("#263c50");
    public static readonly Brush ButtonFaceBrush = BrushFor("#2d4960");
    public static readonly Brush EdgeBrush = BrushFor("#496980");
    public static readonly Brush SplitterBrush = BrushFor("#23394c");
    public static readonly Brush FocusBrush = BrushFor("#e9b99e");
    private static readonly Brush HoverBrush = BrushFor("#3a5c73");
    private static readonly Brush PressedBrush = BrushFor("#20384b");
    private static readonly Brush DisabledTextBrush = BrushFor("#8197a8");
    private static readonly Style ButtonStyle = CreateButtonStyleCore();
    private static readonly Style ResizeThumbStyle = CreateResizeThumbStyleCore();

    public static Style CreateButtonStyle()
    {
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, TextBrush));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.TemplateProperty, CreateButtonTemplate()));

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, HoverBrush));
        hover.Setters.Add(new Setter(Control.BorderBrushProperty, FocusBrush));
        style.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Control.BackgroundProperty, PressedBrush));
        pressed.Setters.Add(new Setter(Control.BorderBrushProperty, FocusBrush));
        style.Triggers.Add(pressed);

        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Control.BackgroundProperty, ButtonFaceBrush));
        focused.Setters.Add(new Setter(Control.BorderBrushProperty, FocusBrush));
        style.Triggers.Add(focused);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(Control.ForegroundProperty, DisabledTextBrush));
        style.Triggers.Add(disabled);
        return style;
    }

    public static void ApplyButton(Button button)
    {
        button.Style = ButtonStyle;
        button.Focusable = true;
    }

    public static void ApplyResizeThumb(Thumb thumb)
    {
        thumb.Style = ResizeThumbStyle;
        thumb.Focusable = true;
    }

    public static void ApplyRadioButton(RadioButton button, bool selected)
    {
        button.Foreground = TextBrush;
        button.Background = selected ? ButtonFaceBrush : ButtonBrush;
        button.BorderBrush = selected ? FocusBrush : EdgeBrush;
        button.BorderThickness = new Thickness(1);
        button.Focusable = true;
    }

    private static Brush BrushFor(string value)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromInvariantString(value)!;
        brush.Freeze();
        return brush;
    }

    private static Style CreateButtonStyleCore() => CreateButtonStyle();

    private static ControlTemplate CreateButtonTemplate()
    {
#pragma warning disable CS0618 // FrameworkElementFactory is the WPF template builder available to this net48 extension.
        var border = new FrameworkElementFactory(typeof(Border), "ButtonBorder");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
        content.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ContentControl.ContentTemplateProperty));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        content.SetValue(ContentPresenter.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        content.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        border.AppendChild(content);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
#pragma warning restore CS0618
        return template;
    }

    private static Style CreateResizeThumbStyleCore()
    {
#pragma warning disable CS0618 // FrameworkElementFactory is the WPF template builder available to this net48 extension.
        var track = new FrameworkElementFactory(typeof(Border), "ResizeTrack");
        track.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        track.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        track.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));

        var grip = new FrameworkElementFactory(typeof(StackPanel), "ResizeGrip");
        grip.SetValue(StackPanel.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        grip.SetValue(StackPanel.VerticalAlignmentProperty, VerticalAlignment.Center);
        foreach (int index in new[] { 0, 1, 2 })
        {
            var line = new FrameworkElementFactory(typeof(Border));
            line.SetValue(Border.WidthProperty, 16.0);
            line.SetValue(Border.HeightProperty, 1.0);
            line.SetValue(Border.BackgroundProperty, EdgeBrush);
            line.SetValue(Border.MarginProperty, new Thickness(0, 0, 0, index == 2 ? 0 : 1));
            grip.AppendChild(line);
        }
        track.AppendChild(grip);

        var template = new ControlTemplate(typeof(Thumb)) { VisualTree = track };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, FocusBrush, "ResizeTrack"));
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "ResizeGrip"));
        template.Triggers.Add(hover);

        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, FocusBrush, "ResizeTrack"));
        focused.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "ResizeGrip"));
        template.Triggers.Add(focused);

        var dragging = new Trigger { Property = Thumb.IsDraggingProperty, Value = true };
        dragging.Setters.Add(new Setter(Border.BackgroundProperty, HoverBrush, "ResizeTrack"));
        dragging.Setters.Add(new Setter(Border.BorderBrushProperty, FocusBrush, "ResizeTrack"));
        template.Triggers.Add(dragging);
#pragma warning restore CS0618

        var style = new Style(typeof(Thumb));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.BackgroundProperty, SplitterBrush));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, EdgeBrush));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 1, 0, 1)));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        return style;
    }
}
