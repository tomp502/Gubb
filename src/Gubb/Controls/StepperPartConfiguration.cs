using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Controls;

internal static class StepperPartConfiguration
{
    internal static void ConfigureEditor(TextBox editor)
    {
        editor.AddClass("stepper-editor");
    }

    internal static void ConfigureButton(Button button, string semanticName)
    {
        button.IsTabStop = false;
        button.SetFrameworkThemeFace(false);
        button.SetSemanticNameOverride(semanticName);
        button.AddClass("stepper-button");
        button.UseButtonArtworkSlot = true;
        button.AddClass(Button.ButtonArtworkRoleClassName);
    }

    internal static void AddEditorStyles(StyleResolver.FrameworkStyleContribution contribution)
    {
        contribution.DiscoverLayoutProperties();
        contribution.Discover(StyleProperties.BorderRadius);
        contribution.Add(FrameworkStyleDefaults.StepperEditorFlexGrow);
        contribution.Add(FrameworkStyleDefaults.StepperEditorFlexShrink);
        contribution.Add(FrameworkStyleDefaults.StepperEditorMinWidth);
        contribution.Add(FrameworkStyleDefaults.StepperEditorHeight);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBoxSizing);
        contribution.Add(FrameworkStyleDefaults.StepperEditorPaddingTop);
        contribution.Add(FrameworkStyleDefaults.StepperEditorPaddingRight);
        contribution.Add(FrameworkStyleDefaults.StepperEditorPaddingBottom);
        contribution.Add(FrameworkStyleDefaults.StepperEditorPaddingLeft);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderTopWidth);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderRightWidth);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderBottomWidth);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderLeftWidth);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderTopStyle);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderRightStyle);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderBottomStyle);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderLeftStyle);
        contribution.Add(FrameworkStyleDefaults.StepperEditorBorderRadius);
    }

    internal static void AddButtonStyles(StyleResolver.FrameworkStyleContribution contribution,
        IStyleDeclaration? artwork = null)
    {
        contribution.DiscoverLayoutProperties();
        contribution.Discover(StyleProperties.BorderRadius);
        contribution.Discover(StyleProperties.ButtonArtworkImage);
        contribution.Discover(StyleProperties.IconSlotWidth);
        contribution.Discover(StyleProperties.IconSlotHeight);
        if (artwork is not null) contribution.Add(artwork);
        contribution.Add(FrameworkStyleDefaults.StepperButtonWidth);
        contribution.Add(FrameworkStyleDefaults.StepperButtonMinWidth);
        contribution.Add(FrameworkStyleDefaults.StepperButtonFlexGrow);
        contribution.Add(FrameworkStyleDefaults.StepperButtonFlexShrink);
        contribution.Add(FrameworkStyleDefaults.StepperButtonHeight);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBoxSizing);
        contribution.Add(FrameworkStyleDefaults.StepperButtonPaddingTop);
        contribution.Add(FrameworkStyleDefaults.StepperButtonPaddingRight);
        contribution.Add(FrameworkStyleDefaults.StepperButtonPaddingBottom);
        contribution.Add(FrameworkStyleDefaults.StepperButtonPaddingLeft);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderTopWidth);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderRightWidth);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderBottomWidth);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderLeftWidth);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderTopStyle);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderRightStyle);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderBottomStyle);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderLeftStyle);
        contribution.Add(FrameworkStyleDefaults.StepperButtonBorderRadius);
        contribution.Add(FrameworkStyleDefaults.StepperArtworkSlotWidth);
        contribution.Add(FrameworkStyleDefaults.StepperArtworkSlotHeight);
    }
}
