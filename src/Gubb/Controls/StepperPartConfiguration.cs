using Gubb.Layout;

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
    }
}
