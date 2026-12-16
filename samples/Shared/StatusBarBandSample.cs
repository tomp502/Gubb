using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class StatusBarBandSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly StatusBar _codeBar;
    private readonly StatusBar _compiledBar;
    private readonly StatusBarPanel _codePanel;
    private readonly StatusBarPanel _compiledPanel;
    private readonly PreparedUi _compiled;
    private readonly Button _update = new("Update panel text") { Id = "status-band-update" };
    private readonly Button _toggle = new("Detach status bar") { Id = "status-band-toggle" };
    private readonly Button _switch = new("Use compiled StatusBar") { Id = "status-band-source" };
    private readonly Button _move = new("Move to left") { Id = "status-band-edge" };
    private readonly Label _status = new() { Id = "status-band-readout", Text = "The window owns the attached band placement." };
    private UiWindow? _window;
    private StatusBar _active;
    private bool _attached;
    private bool _compiledActive;
    private bool _updated;
    private UiStatusBarEdge _edge = UiStatusBarEdge.Bottom;

    internal UiRoot Root => _root;

    internal static bool TryParseOptions(string[] args, bool allowRenderer, out bool useGdi,
        out double? minimumWidth, out double? minimumHeight, out bool resizeProofHeadroom)
    {
        useGdi = false;
        minimumWidth = minimumHeight = null;
        resizeProofHeadroom = false;
        if (args.Length == 0 || args[0] != "--status-bar-band-form") return false;
        bool minimumSeen = false, rendererSeen = false;
        for (int index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--min" when !minimumSeen && index + 1 < args.Length:
                    minimumSeen = true;
                    switch (args[++index])
                    {
                        case "width": minimumWidth = 900; break;
                        case "height": minimumHeight = 450; break;
                        case "both": minimumWidth = 900; minimumHeight = 450; break;
                        default: return false;
                    }
                    break;
                case "--renderer" when allowRenderer && !rendererSeen && index + 1 < args.Length:
                    rendererSeen = true;
                    switch (args[++index])
                    {
                        case "vulkan": useGdi = false; break;
                        case "gdi": useGdi = true; break;
                        default: return false;
                    }
                    break;
                case "--resize-proof-headroom" when allowRenderer && !resizeProofHeadroom:
                    resizeProofHeadroom = true;
                    break;
                default: return false;
            }
        }
        return true;
    }

    internal StatusBarBandSample()
    {
        _codePanel = new StatusBarPanel("C# StatusBar", 160);
        _codeBar = new StatusBar([_codePanel, new StatusBarPanel("Ready")]);

        const string source = """
            <div>
              <footer id="compiled-status-band" data-gubb-statusbar="true" data-gubb-statusbar-model='{"panels":[{"text":"Compiled StatusBar","width":180},{"text":"Ready","width":null}]}'>
              </footer>
            </div>
            """;
        _compiled = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile(source));
        _compiledBar = _compiled.Instance.Find<StatusBar>("compiled-status-band") ??
            throw new InvalidOperationException("The compiled status bar was not created.");
        _compiledBar.Parent!.RemoveChild(_compiledBar);
        _compiledPanel = _compiledBar.Panels[0];
        _active = _codeBar;

        var heading = new Label { Text = "Attached StatusBar", FontSize = 24 };
        var content = new Label { Text = "The main root keeps its origin while the window reserves a band at the selected edge." };
        var contentRoot = new UiElement();
        var actions = new UiElement();
        contentRoot.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        contentRoot.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        contentRoot.LocalStyle.Set(LayoutProperties.Gap, 10d);
        contentRoot.LocalStyle.Set(LayoutProperties.PaddingTop, 18d);
        contentRoot.LocalStyle.Set(LayoutProperties.PaddingRight, 18d);
        contentRoot.LocalStyle.Set(LayoutProperties.PaddingBottom, 18d);
        contentRoot.LocalStyle.Set(LayoutProperties.PaddingLeft, 18d);
        contentRoot.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        SetFixedHeight(heading, 34);
        SetFixedHeight(content, 48);
        SetFixedHeight(_status, 28);
        SetFixedHeight(actions, 40);
        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        SetFixedHeight(_update, 38);
        SetFixedHeight(_toggle, 38);
        SetFixedHeight(_switch, 38);
        SetFixedHeight(_move, 38);
        _update.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(170));
        _toggle.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(170));
        _switch.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(190));
        _move.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(150));

        _update.Click += (_, _) => UpdatePanelText();
        _toggle.Click += (_, _) => ToggleAttachment();
        _switch.Click += (_, _) => SwitchSource();
        _move.Click += (_, _) => MoveBand();
        actions.AddChild(_update);
        actions.AddChild(_toggle);
        actions.AddChild(_switch);
        actions.AddChild(_move);
        contentRoot.AddChild(heading);
        contentRoot.AddChild(content);
        contentRoot.AddChild(_status);
        contentRoot.AddChild(actions);
        _root.AddChild(contentRoot);
    }

    internal void Attach(UiWindow window)
    {
        _window = window;
        _window.SetStatusBar(_active, _edge, BandThickness);
        _attached = true;
    }

    public void Dispose()
    {
        try { _root.Dispose(); }
        finally
        {
            if (!_codeBar.IsDisposed) _codeBar.Dispose();
            if (!_compiledBar.IsDisposed) _compiledBar.Dispose();
            _compiled.Dispose();
        }
    }

    private void UpdatePanelText()
    {
        _updated = !_updated;
        string text = _updated ? "Saved · Line 4, Column 12" : "Ready · Line 1, Column 1";
        (_compiledActive ? _compiledPanel : _codePanel).Text = text;
        _status.Text = $"{(_compiledActive ? "Compiled" : "C#")} panel: {text}";
    }

    private void ToggleAttachment()
    {
        if (_window is null) return;
        if (_attached)
        {
            _window.SetStatusBar(null);
            _attached = false;
            _toggle.Caption = "Restore status bar";
            _status.Text = "The status bar is detached, and the caller still owns it.";
        }
        else
        {
            _window.SetStatusBar(_active, _edge, BandThickness);
            _attached = true;
            _toggle.Caption = "Detach status bar";
            _status.Text = $"{(_compiledActive ? "Compiled" : "C#")} status bar restored.";
        }
    }

    private void SwitchSource()
    {
        if (_window is null) return;
        StatusBar next = _compiledActive ? _codeBar : _compiledBar;
        if (_attached) _window.SetStatusBar(next, _edge, BandThickness);
        _active = next;
        _compiledActive = !_compiledActive;
        _switch.Caption = _compiledActive ? "Use C# StatusBar" : "Use compiled StatusBar";
        _status.Text = $"Using {(_compiledActive ? "compiled" : "C#")} StatusBar, " + (_attached ? "attached." : "detached.");
    }

    private void MoveBand()
    {
        if (_window is null) return;
        _edge = _edge switch
        {
            UiStatusBarEdge.Bottom => UiStatusBarEdge.Left,
            UiStatusBarEdge.Left => UiStatusBarEdge.Top,
            UiStatusBarEdge.Top => UiStatusBarEdge.Right,
            _ => UiStatusBarEdge.Bottom
        };
        if (_attached) _window.SetStatusBar(_active, _edge, BandThickness);
        _move.Caption = $"Move to {NextEdge(_edge)}";
        _status.Text = $"{(_compiledActive ? "Compiled" : "C#")} status bar is at the {_edge.ToString().ToLowerInvariant()}, " + (_attached ? "attached." : "detached.");
    }

    private double BandThickness => _edge is UiStatusBarEdge.Left or UiStatusBarEdge.Right ? 190 : 28;
    private static string NextEdge(UiStatusBarEdge edge) => edge switch
    {
        UiStatusBarEdge.Bottom => "left",
        UiStatusBarEdge.Left => "top",
        UiStatusBarEdge.Top => "right",
        _ => "bottom"
    };

    private static void SetFixedHeight(UiElement element, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
    }
}
