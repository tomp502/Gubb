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

    internal UiNode[] CleanupFailedCompiledLoad(CompiledCapture capture, IReadOnlySet<UiNode> createdSet)
    {
        if (IsDisposed) return [];

        try
        {
            if (OwnerThreadId.HasValue) return [this];
            UiElement? outerParent = Parent;
            if (outerParent is not null && !createdSet.Contains(outerParent)) return [this];
        }
        catch { return [this]; }

        if (capture.Editor is not TextBox editor || capture.Swatch is not Label swatch)
        {
            UiNode[] children;
            try { children = InternalChildren.ToArray(); } catch { return [this]; }
            foreach (UiNode child in children)
                try { RemoveChild(child); } catch { }

            try
            {
                if (InternalChildren.Count != 0) return [this];
                if (!OwnerThreadId.HasValue && Parent is null) Dispose();
            }
            catch { return [this]; }
            return [];
        }

        UiElement[] knownParts = [editor, swatch];
        var preserved = new List<UiNode>(3);
        UiElement? editorParent;
        UiElement? swatchParent;
        bool preserveEditor = false;
        bool preserveSwatch = false;
        try { editorParent = editor.Parent; }
        catch { editorParent = null; preserveEditor = true; }
        try { swatchParent = swatch.Parent; }
        catch { swatchParent = null; preserveSwatch = true; }
        preserveEditor |= editorParent is not null && !ReferenceEquals(editorParent, this) && !knownParts.Any(known => ReferenceEquals(known, editorParent));
        preserveSwatch |= swatchParent is not null && !ReferenceEquals(swatchParent, this) && !knownParts.Any(known => ReferenceEquals(known, swatchParent));
        // Keep every known descendant of a preserved part intact as part of that branch.
        bool propagated;
        do
        {
            propagated = false;
            if (!preserveEditor && preserveSwatch && ReferenceEquals(editorParent, swatch))
            {
                preserveEditor = true;
                propagated = true;
            }
            if (!preserveSwatch && preserveEditor && ReferenceEquals(swatchParent, editor))
            {
                preserveSwatch = true;
                propagated = true;
            }
        } while (propagated);
        if (preserveEditor) preserved.Add(editor);
        if (preserveSwatch && !ReferenceEquals(swatch, editor)) preserved.Add(swatch);

        UiNode[] outerChildren;
        try { outerChildren = InternalChildren.ToArray(); }
        catch { return [this]; }
        foreach (UiNode child in outerChildren)
            if (!ReferenceEquals(child, editor) && !ReferenceEquals(child, swatch))
                try { RemoveChild(child); } catch { }

        foreach (UiElement part in knownParts)
        {
            if (part.IsDisposed || (ReferenceEquals(part, swatch) && ReferenceEquals(part, editor))) continue;
            if (preserved.Contains(part, ReferenceEqualityComparer.Instance)) continue;
            UiElement? parent;
            try { parent = part.Parent; }
            catch { preserved.Add(part); continue; }
            if (parent is not null && !ReferenceEquals(parent, this) && !knownParts.Any(known => ReferenceEquals(known, parent)))
            {
                preserved.Add(part);
                continue;
            }

            UiNode[] children;
            try { children = part.InternalChildren.ToArray(); }
            catch { preserved.Add(part); continue; }
            foreach (UiNode child in children)
                try { part.RemoveChild(child); } catch { }
            try
            {
                if (part.InternalChildren.Count != 0) preserved.Add(part);
            }
            catch { preserved.Add(part); }
        }

        foreach (UiElement part in knownParts)
        {
            if (part.IsDisposed || (ReferenceEquals(part, swatch) && ReferenceEquals(part, editor))) continue;
            if (preserved.Contains(part, ReferenceEqualityComparer.Instance)) continue;
            try
            {
                UiElement? parent = part.Parent;
                if (ReferenceEquals(parent, this) || knownParts.Any(known => ReferenceEquals(known, parent)))
                    parent!.RemoveChild(part);
                else if (parent is not null && !createdSet.Contains(parent))
                    if (!preserved.Contains(part, ReferenceEqualityComparer.Instance)) preserved.Add(part);
            }
            catch { }
        }

        try
        {
            if (InternalChildren.Count != 0)
            {
                if (!preserved.Contains(this, ReferenceEqualityComparer.Instance)) preserved.Add(this);
            }
            else if (!IsDisposed && !OwnerThreadId.HasValue && Parent is null)
                Dispose();
        }
        catch
        {
            if (!preserved.Contains(this, ReferenceEqualityComparer.Instance)) preserved.Add(this);
        }

        foreach (UiElement part in knownParts)
        {
            if (part.IsDisposed || (ReferenceEquals(part, swatch) && ReferenceEquals(part, editor))) continue;
            if (preserved.Contains(part, ReferenceEqualityComparer.Instance)) continue;
            try
            {
                if (!part.OwnerThreadId.HasValue && part.Parent is null && part.InternalChildren.Count == 0)
                    part.Dispose();
                else if (part.Parent is not null && !ReferenceEquals(part.Parent, this) && !knownParts.Any(known => ReferenceEquals(known, part.Parent)) &&
                    !preserved.Contains(part, ReferenceEqualityComparer.Instance))
                    preserved.Add(part);
            }
            catch
            {
                if (!preserved.Contains(part, ReferenceEqualityComparer.Instance)) preserved.Add(part);
            }
        }
        return preserved.ToArray();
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
