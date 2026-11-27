using Gubb.Hosting;

namespace Gubb.Playground;

internal sealed class OutlineResizeChildForm : UiForm
{
    internal OutlineResizeChildForm(UiWindow owner, bool showDiagnostics)
        : base("Gubb.Playground.CombinedThemes.CustomCombined.gubb",
            new UiWindowOptions("Outline resize child form", 520, 360, Owner: owner, Frame: UiFrameMode.GubbDrawn)
            { UseOutlineResize = true, ShowDiagnostics = showDiagnostics }) { }
}
