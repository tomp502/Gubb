using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Groups direct Button children into one keyboard navigation entry.</summary>
public sealed class ToolBar : UiElement
{
    internal const string ThemeClassName = "gubb-toolbar";

    private long _enabledGeneration;

    public ToolBar()
    {
        Tag = "div";
        AddClass(ThemeClassName);
    }

    internal long EnabledGeneration => _enabledGeneration;

    internal Button? RememberedButton { get; private set; }
    internal long RememberedButtonAttachment { get; private set; }
    internal long RememberedOwnerAttachment { get; private set; }

    internal void RememberFocus(Button button)
    {
        RememberedButton = button;
        RememberedButtonAttachment = button.AttachmentVersion;
        RememberedOwnerAttachment = AttachmentVersion;
    }

    internal Button? GetRememberedButton(IReadOnlyList<Button> eligible) =>
        !IsDisposed && RememberedOwnerAttachment == AttachmentVersion && RememberedButton is { IsDisposed: false } button &&
        RememberedButtonAttachment == button.AttachmentVersion && eligible.Contains(button, ReferenceEqualityComparer.Instance)
            ? button : null;

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        unchecked { _enabledGeneration++; }
    }
}
