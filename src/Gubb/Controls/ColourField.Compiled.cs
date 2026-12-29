using Gubb.Drawing;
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
            Tag == "div" && Id is null && IsEnabled &&
            InlineStyle.Declarations.Count == 0 && children.Count == 2 &&
            ReferenceEquals(children[0], editor) && ReferenceEquals(children[1], swatch) &&
            !editor.IsDisposed && editor.OwnerThreadId is null && ReferenceEquals(editor.Parent, this) &&
            editor.Tag == "input" && editor.Id is null &&
            editor.InternalChildren.Count == 0 &&
            editor.Text.Length == 0 && !editor.IsPassword && !editor.IsReadOnly &&
            editor.MaxLength is null && editor.SizeInCharacters == 20 && editor.IsEnabled && editor.IsTabStop &&
            !swatch.IsDisposed && swatch.OwnerThreadId is null && ReferenceEquals(swatch.Parent, this) &&
            swatch.Tag == "label" && swatch.Id is null &&
            swatch.InternalChildren.Count == 0 && swatch.Text.Length == 0 && swatch.Target is null && !swatch.IsTabStop && swatch.IsEnabled &&
            HasSwatchBackground(swatch, null);
    }

    internal bool CompiledStateMatches(CompiledCapture capture, CompiledModel model, string? expectedTag,
        string? authoredId, IReadOnlyList<string> authoredClasses, UiElement? expectedParent)
    {
        TextBox editor = capture.Editor!;
        Label swatch = capture.Swatch!;
        var children = InternalChildren;
        return !IsDisposed && OwnerThreadId is null && ReferenceEquals(Parent, expectedParent) &&
            Tag == expectedTag && Id == authoredId &&
            authoredClasses.All(Classes.Contains) &&
            IsEnabled && children.Count == 2 && ReferenceEquals(children[0], editor) && ReferenceEquals(children[1], swatch) &&
            !editor.IsDisposed && editor.OwnerThreadId is null && ReferenceEquals(editor.Parent, this) &&
            editor.Tag == "input" && editor.Id is null &&
            editor.InternalChildren.Count == 0 &&
            editor.Text == model.RawText && !editor.IsPassword && !editor.IsReadOnly &&
            editor.MaxLength is null && editor.SizeInCharacters == 20 && editor.IsEnabled && editor.IsTabStop &&
            !swatch.IsDisposed && swatch.OwnerThreadId is null && ReferenceEquals(swatch.Parent, this) &&
            swatch.Tag == "label" && swatch.Id is null &&
            swatch.InternalChildren.Count == 0 && swatch.Text.Length == 0 && swatch.Target is null && !swatch.IsTabStop && swatch.IsEnabled &&
            HasSwatchBackground(swatch, model.ExpectedBackground);
    }

    private static bool HasSwatchBackground(Label swatch, RgbaColor? expectedBackground) =>
        swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? background) && background == expectedBackground;
}
