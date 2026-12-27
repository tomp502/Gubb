using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ThemeFormSample
{
    private static readonly StyleSheet TealSheet = CreateSheet(
        new RgbaColor(12, 48, 52, byte.MaxValue), new RgbaColor(205, 245, 238, byte.MaxValue), new RgbaColor(28, 100, 95, byte.MaxValue), 22);
    private static readonly StyleSheet AmberSheet = CreateSheet(
        new RgbaColor(64, 38, 10, byte.MaxValue), new RgbaColor(255, 238, 196, byte.MaxValue), new RgbaColor(140, 86, 18, byte.MaxValue), 30);
    private static readonly IReadOnlyList<StyleSheet> TealSheets = Array.AsReadOnly<StyleSheet>([TealSheet]);
    private static readonly IReadOnlyList<StyleSheet> AmberSheets = Array.AsReadOnly<StyleSheet>([AmberSheet]);

    private readonly UiRoot _root = new();
    private readonly Label _label = new() { Id = "theme-label", Text = "Local foreground override survives theme changes." };
    private readonly Button _themeButton = new("Switch theme") { Id = "theme-button" };
    private readonly Button _clearOverrideButton = new("Clear label override") { Id = "clear-override" };
    private readonly Button _clickButton = new("Clicks: 0") { Id = "click-button" };
    private readonly TextBox _textBox = new() { Id = "theme-field", Text = "Type printable ASCII" };
    private int _themeIndex;
    private int _clicks;

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal ThemeFormSample()
    {
        _root.AddChild(_label);
        _root.AddChild(_themeButton);
        _root.AddChild(_clearOverrideButton);
        _root.AddChild(_clickButton);
        _root.AddChild(_textBox);
        _label.Foreground = new RgbaColor(240, 90, 130, 255);
        _themeButton.Click += (_, _) => SelectNextTheme();
        _clearOverrideButton.Click += (_, _) => ClearLabelOverride();
        _clickButton.Click += (_, _) => { _clicks++; _clickButton.Caption = $"Clicks: {_clicks}"; };
        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
    }

    internal void SelectNextTheme()
    {
        _themeIndex = (_themeIndex + 1) % 3;
        SelectTheme();
    }

    internal void ClearLabelOverride() => _label.LocalStyle.Clear(StyleProperties.Color);

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double x = 24, width = Math.Max(1, viewport.Width - 48), y = 28;
        var placements = new List<ControlPlacement>(5);
        void Place(Control control, double height)
        {
            var bounds = new LogicalBounds(x, y, width, height);
            placements.Add(new ControlPlacement(control, bounds));
            y += height + 12;
        }

        Place(_label, _label.Measure(width).Height);
        Place(_themeButton, _themeButton.Measure(width).Height);
        Place(_clearOverrideButton, _clearOverrideButton.Measure(width).Height);
        Place(_clickButton, _clickButton.Measure(width).Height);
        Place(_textBox, _textBox.Measure(width).Height);
        return Array.AsReadOnly(placements.ToArray());
    }

    private void SelectTheme()
    {
        switch (_themeIndex)
        {
            case 0: _root.SetStyleSheets([]); break;
            case 1: _root.SetStyleSheets(TealSheets); break;
            case 2: _root.SetStyleSheets(AmberSheets); break;
        }
    }

    private static StyleSheet CreateSheet(RgbaColor foreground, RgbaColor background, RgbaColor buttonBackground, double buttonSize)
    {
        static StyleDeclaration<RgbaColor> Color(RgbaColor value) =>
            new(StyleProperties.Color, StyleValue<RgbaColor>.From(value));
        static StyleDeclaration<RgbaColor?> Background(RgbaColor value) =>
            new(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(value));

        return new StyleSheet([
            new StyleRule("#theme-label", Color(foreground), Background(background)),
            new StyleRule("#theme-button", Color(foreground), Background(buttonBackground)),
            new StyleRule("#clear-override", Color(foreground), Background(buttonBackground)),
            new StyleRule("#click-button", Color(foreground), Background(buttonBackground)),
            new StyleRule("#theme-field", Color(foreground), Background(background)),
            new StyleRule("#theme-button, #clear-override, #click-button", new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(buttonSize))),
            new StyleRule("#theme-button:hover, #clear-override:hover, #click-button:hover, #theme-field:focus", Background(buttonBackground)),
            new StyleRule("#theme-button:active, #clear-override:active, #click-button:active", Background(background))
        ]);
    }
}
