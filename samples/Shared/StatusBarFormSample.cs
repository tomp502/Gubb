using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class StatusBarFormSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly Button _updateText;
    private readonly Button _resize;
    private bool _updated;
    private bool _narrow;

    internal UiRoot Root => _root;

    internal StatusBarFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        using var stream = typeof(StatusBarFormSample).Assembly.GetManifestResourceStream("Gubb.Playground.StatusBar.status-bar.gubb")
            ?? throw new InvalidOperationException("The compiled StatusBar sample shell is missing.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), registry: registry);
        try
        {
            _root.SetStyleSheets([_prepared.StyleSheet]);
            _root.AddChild(_prepared.Instance);

            UiElement surface = Find<UiElement>("status-bar-surface");
            var statusBar = Find<StatusBar>("status-bar-control");
            IReadOnlyList<StatusBarPanel> panels = statusBar.Panels;
            _updateText = Find<Button>("status-bar-update");
            _resize = Find<Button>("status-bar-resize");
            statusBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            statusBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
            statusBar.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(28));
            statusBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            statusBar.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);


            _updateText.Click += (_, _) =>
            {
                _updated = !_updated;
                panels[0].Text = _updated ? "Saved" : "Ready";
                panels[1].Text = _updated ? "Line 4, Column 12" : "Line 1, Column 1";
                panels[2].Text = _updated ? "Text changed through the panel objects" : "Three panels; the last fills spare width";
            };
            _resize.Click += (_, _) =>
            {
                _narrow = !_narrow;
                var width = _narrow ? 360 : 600;
                surface.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
                _resize.Caption = _narrow ? "Widen surface" : "Narrow surface";
            };
        }
        catch
        {
            _prepared.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _root.Dispose();
        _prepared.Dispose();
    }

    private T Find<T>(string id) where T : UiElement =>
        _prepared.Instance.Find<T>(id) ?? throw new InvalidOperationException($"The compiled StatusBar sample control '{id}' is missing.");

}
