using System.Globalization;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>An editable raw colour string with a passive preview for the supported #RRGGBB form.</summary>
/// <remarks>The editor retains its raw text and normal <see cref="TextBox"/> editing behaviour. The preview
/// is updated only for trimmed text accepted by the designer's #RRGGBB grammar; all other text clears it.
/// Applications use <see cref="Editor"/> to edit the raw text. This element owns its children: do not add,
/// remove, reorder, reparent, replace or dispose the owned parts, or alter the swatch text, target or computed
/// background. Hosts that place controls manually must place the exposed editor and swatch leaves individually.</remarks>
public partial class ColourField : UiElement
{
    internal override string TestingControlKind => "ColourField";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.AddProperty(FrameworkStyleDefaults.ColourFieldGap);
        }
        else if (OwnsSwatch(element))
        {
            contribution.Add(FrameworkStyleDefaults.ColourFieldSwatchWidth);
            contribution.Add(FrameworkStyleDefaults.ColourFieldSwatchHeight);
        }
        return false;
    }

    internal override bool AllowsDescendantTextPointerAutoScroll(Control part) =>
        !ReferenceEquals(part.Parent, this) || !OwnsPart(part);
    private readonly TextBox _editor;
    private readonly Label _swatch;
    private bool _partsReleased;

    /// <summary>Creates an editor and a passive swatch for valid <c>#RRGGBB</c> text.</summary>
    /// <remarks>The editor starts empty. The swatch is transparent until the editor contains a supported colour.</remarks>
    public ColourField()
    {
        Tag = "div";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);

        _editor = new TextBox();
        _editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _editor.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _editor.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        _editor.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _editor.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        _swatch = new Label { Target = null, IsTabStop = false, Text = string.Empty };
        _swatch.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _swatch.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        _swatch.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        _swatch.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)null);

        base.AddChild(_editor);
        base.AddChild(_swatch);
        _editor.OwnerTextChanged += OnEditorTextChanged;
        RegisterBeforeDisposeCallback(ReleaseParts);
    }

    /// <summary>Gets the editable field that owns the raw text and its normal editing behaviour.</summary>
    /// <remarks>Do not dispose or reparent this owned part.</remarks>
    public TextBox Editor
    {
        get { VerifyOwnerThread(); EnsurePartsAvailable(); return _editor; }
    }

    /// <summary>Gets the passive preview label. Its background is maintained by this field.</summary>
    /// <remarks>Do not dispose or reparent the label, or change its text, target or computed background.</remarks>
    public Label Swatch
    {
        get { VerifyOwnerThread(); EnsurePartsAvailable(); return _swatch; }
    }

    internal bool OwnsPart(Control control) => ReferenceEquals(_editor, control);
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control))
        {
            enabled = IsEnabled && !IsDisposed && PartsAlive;
            return true;
        }
        enabled = false;
        return false;
    }
    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        ReferenceEquals(hit.Parent, this) && OwnsPart(hit) ? this : null;
    internal override bool TryCollectPrivateTextDisableDependencies(Control part, Action<UiElement> add)
    {
        if (!ReferenceEquals(part.Parent, this) || !OwnsPart(part)) return false;
        part.CollectDisableDependencies(part, DisableRevisionDependencyContext.Direct, add);
        return true;
    }
    internal bool OwnsSwatch(UiElement element) => ReferenceEquals(_swatch, element);
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (dependent is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control)) add(this);
    }
    internal bool PartsAlive => !_partsReleased && !IsDisposed && !_editor.IsDisposed;
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!OwnsPart(part)) return false;
        enabled = IsEnabled && !IsDisposed && PartsAlive && root.IsInRootForOwner(this) && root.ContainsCurrentElement(this);
        return true;
    }

    private void OnEditorTextChanged(object? sender, EventArgs args)
    {
        if (_partsReleased || IsDisposed || _editor.IsDisposed || _swatch.IsDisposed) return;
        int currentThread = Environment.CurrentManagedThreadId;
        if (OwnerThreadId is int ownerThread && ownerThread != currentThread) return;
        if (_editor.OwnerThreadId is int editorThread && editorThread != currentThread) return;
        if (_swatch.OwnerThreadId is int swatchThread && swatchThread != currentThread) return;
        if (!ReferenceEquals(_editor.Parent, this) || !ReferenceEquals(_swatch.Parent, this)) return;

        RgbaColor? preview = ParseSwatchBackground(_editor.Text);
        _swatch.LocalStyle.Set(StyleProperties.BackgroundColor, preview);
    }

    private static RgbaColor? ParseSwatchBackground(string rawText)
    {
        string candidate = rawText.Trim();
        return candidate.Length == 7 && candidate[0] == '#' &&
            byte.TryParse(candidate.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte red) &&
            byte.TryParse(candidate.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte green) &&
            byte.TryParse(candidate.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte blue)
                ? new RgbaColor(red, green, blue, byte.MaxValue)
                : null;
    }

    private void EnsurePartsAvailable()
    {
        if (_partsReleased || IsDisposed || _editor.IsDisposed || _swatch.IsDisposed)
            throw new ObjectDisposedException(nameof(ColourField));
    }

    private void ReleaseParts()
    {
        _partsReleased = true;
        int currentThread = Environment.CurrentManagedThreadId;
        if (!_editor.IsDisposed && (_editor.OwnerThreadId is not int editorThread || editorThread == currentThread))
            _editor.OwnerTextChanged -= OnEditorTextChanged;
    }
}
