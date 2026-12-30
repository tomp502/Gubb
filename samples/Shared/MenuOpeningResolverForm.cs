using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Playground.Shared;

internal sealed class MenuOpeningResolverForm : UiForm
{
    private int _openingCount;

    internal MenuOpeningResolverForm()
        : base("Gubb.Playground.MenuOpeningResolver.menu-opening-resolver.gubb",
            new UiWindowOptions("Menu Opening Resolver Proof", 480, 240, Frame: UiFrameMode.GubbDrawn))
    {
        MenuOpeningResolver = ResolveMenuOpening;
    }

    private IReadOnlyDictionary<string, UiResolvedMenuCommand> ResolveMenuOpening(UiWindow window, string rootId)
    {
        if (rootId != "file-menu")
            throw new InvalidOperationException($"Unexpected menu root '{rootId}'.");

        int opening = ++_openingCount;
        string caption = $"Open project (opening {opening})";

        return new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["project.open"] = new(_ =>
                GetControl<Label>("menu-diagnostic").Text = $"Opened project from menu opening {opening}.", caption)
        };
    }

    protected override void OnLoad(UiWindow window) => _ = GubbTestHost.ConnectIfRequested(window);
}
