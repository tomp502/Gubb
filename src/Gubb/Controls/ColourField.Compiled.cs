using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public partial class ColourField
{
    internal readonly record struct CompiledCapture(TextBox? Editor, Label? Swatch);

    internal readonly struct CompiledModel(string rawText)
    {
        internal string RawText { get; } = rawText;
        internal RgbaColor? ExpectedBackground { get; } = ParseSwatchBackground(rawText);
    }

    internal CompiledCapture CaptureCompiledState() => new(Editor, Swatch);

    internal bool HasFreshCompiledDefaults(CompiledCapture capture)
    {
        TextBox editor = capture.Editor!;
        Label swatch = capture.Swatch!;
        var children = InternalChildren;
        return !IsDisposed && OwnerThreadId is null && Parent is null &&
            Tag == "div" && Id is null && Classes.Count == 0 && IsEnabled &&
            InlineStyle.Declarations.Count == 0 && children.Count == 2 &&
            ReferenceEquals(children[0], editor) && ReferenceEquals(children[1], swatch) &&
            !editor.IsDisposed && editor.OwnerThreadId is null && ReferenceEquals(editor.Parent, this) &&
            editor.Tag == "input" && editor.Id is null && editor.Classes.Count == 0 && editor.InlineStyle.Declarations.Count == 0 &&
            editor.InternalChildren.Count == 0 &&
            editor.Text.Length == 0 && editor.Placeholder.Length == 0 && !editor.IsPassword && !editor.IsReadOnly &&
            editor.MaxLength is null && editor.SizeInCharacters == 20 && editor.IsEnabled && editor.IsTabStop &&
            !swatch.IsDisposed && swatch.OwnerThreadId is null && ReferenceEquals(swatch.Parent, this) &&
            swatch.Tag == "label" && swatch.Id is null && swatch.Classes.Count == 0 && swatch.InlineStyle.Declarations.Count == 0 &&
            swatch.InternalChildren.Count == 0 && swatch.Text.Length == 0 && swatch.Target is null && !swatch.IsTabStop && swatch.IsEnabled &&
            HasOuterLocalStyles() && HasEditorLocalStyles(editor) && HasSwatchLocalStyles(swatch, null);
    }

    internal bool CompiledStateMatches(CompiledCapture capture, CompiledModel model,
        string? authoredId, IReadOnlyList<string> authoredClasses, UiElement? expectedParent)
    {
        TextBox editor = capture.Editor!;
        Label swatch = capture.Swatch!;
        var children = InternalChildren;
        return !IsDisposed && OwnerThreadId is null && ReferenceEquals(Parent, expectedParent) &&
            Tag == "div" && Id == authoredId &&
            Classes.Count == authoredClasses.Count && authoredClasses.SequenceEqual(Classes) &&
            IsEnabled && children.Count == 2 && ReferenceEquals(children[0], editor) && ReferenceEquals(children[1], swatch) &&
            !editor.IsDisposed && editor.OwnerThreadId is null && ReferenceEquals(editor.Parent, this) &&
            editor.Tag == "input" && editor.Id is null && editor.Classes.Count == 0 && editor.InlineStyle.Declarations.Count == 0 &&
            editor.InternalChildren.Count == 0 &&
            editor.Text == model.RawText && editor.Placeholder.Length == 0 && !editor.IsPassword && !editor.IsReadOnly &&
            editor.MaxLength is null && editor.SizeInCharacters == 20 && editor.IsEnabled && editor.IsTabStop &&
            !swatch.IsDisposed && swatch.OwnerThreadId is null && ReferenceEquals(swatch.Parent, this) &&
            swatch.Tag == "label" && swatch.Id is null && swatch.Classes.Count == 0 && swatch.InlineStyle.Declarations.Count == 0 &&
            swatch.InternalChildren.Count == 0 && swatch.Text.Length == 0 && swatch.Target is null && !swatch.IsTabStop && swatch.IsEnabled &&
            HasOuterLocalStyles() && HasEditorLocalStyles(editor) &&
            HasSwatchLocalStyles(swatch, model.ExpectedBackground);
    }

    private bool HasOuterLocalStyles() =>
        LocalStyle.Entries.Count() == 3 &&
        LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) && display == LayoutDisplay.Flex &&
        LocalStyle.TryGet(LayoutProperties.Direction, out FlexDirection direction) && direction == FlexDirection.Row &&
        LocalStyle.TryGet(LayoutProperties.AlignItems, out FlexAlignItems alignItems) && alignItems == FlexAlignItems.Center;

    private static bool HasEditorLocalStyles(TextBox editor) =>
        editor.LocalStyle.Entries.Count() == 5 &&
        editor.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) && display == LayoutDisplay.Block &&
        editor.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double grow) && grow == 1d &&
        editor.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double shrink) && shrink == 1d &&
        editor.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength basis) && basis == LayoutLength.Pixels(0) &&
        editor.LocalStyle.TryGet(LayoutProperties.MinWidth, out LayoutLength minWidth) && minWidth == LayoutLength.Pixels(0);

    private static bool HasSwatchLocalStyles(Label swatch, RgbaColor? expectedBackground) =>
        swatch.LocalStyle.Entries.Count() == 4 &&
        swatch.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) && display == LayoutDisplay.Block &&
        swatch.LocalStyle.TryGet(LayoutProperties.FlexGrow, out double grow) && grow == 0d &&
        swatch.LocalStyle.TryGet(LayoutProperties.FlexShrink, out double shrink) && shrink == 0d &&
        swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? background) && background == expectedBackground;
}
