using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ProgressBarFormSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly Label _surface = new();
    private readonly Label _instructions = new() { Text = "ProgressBar is passive. Use the buttons to set or clamp its value; resize to check its track width." };
    private readonly Label _readout = new() { Id = "progress-readout", Text = "Value: 0. Theme: WinForms Light. CSS: theme." };
    private readonly ProgressBar _progress = new() { Id = "progress-bar" };
    private readonly Button _zero = new("Set 0") { Id = "progress-set-zero" };
    private readonly Button _quarter = new("Set 25") { Id = "progress-set-quarter" };
    private readonly Button _full = new("Set 100") { Id = "progress-set-full" };
    private readonly Button _below = new("Set -20") { Id = "progress-set-below" };
    private readonly Button _above = new("Set 120") { Id = "progress-set-above" };
    private readonly Button _repeat = new("Set current value") { Id = "progress-repeat" };
    private readonly Button _enabled = new("Disable bar") { Id = "progress-toggle-enabled" };
    private readonly Button _theme = new("Next theme") { Id = "progress-next-theme" };
    private readonly Button _override = new("Override fill") { Id = "progress-toggle-override" };
    private static readonly StyleSheet ProgressOverrideSheet = CreateProgressOverrideSheet();
    private readonly StyleSheet[] _themes =
    [
        SuppliedThemes.GubbLight,
        SuppliedThemes.GubbDark,
        SuppliedThemes.WinFormsLight,
        SuppliedThemes.WindowsXpBlue,
        SuppliedThemes.Windows7,
        SuppliedThemes.WinFormsDark,
        SuppliedThemes.Gubb
    ];
    private readonly string[] _themeNames =
    [
        "Gubb Light",
        "Gubb Dark",
        "WinForms Light",
        "Windows XP Blue",
        "Windows 7",
        "WinForms Dark",
        "Gubb"
    ];
    private int _themeIndex = 2;
    private bool _isEnabled = true;
    private bool _usesProgressOverride;

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal ProgressBarFormSample()
    {
        // The legacy placement host does not paint the root's themed background.
        _root.AddClass("gubb-surface");
        _surface.AddClass("gubb-surface");
        _root.Add(_surface);
        _root.Add(_instructions);
        _root.Add(_readout);
        _root.Add(_progress);
        _root.Add(_zero);
        _root.Add(_quarter);
        _root.Add(_full);
        _root.Add(_below);
        _root.Add(_above);
        _root.Add(_repeat);
        _root.Add(_enabled);
        _root.Add(_theme);
        _root.Add(_override);

        _zero.Click += (_, _) => SetValue(0, "Set 0");
        _quarter.Click += (_, _) => SetValue(25, "Set 25");
        _full.Click += (_, _) => SetValue(100, "Set 100");
        _below.Click += (_, _) => SetValue(-20, "Set -20");
        _above.Click += (_, _) => SetValue(120, "Set 120");
        _repeat.Click += (_, _) =>
        {
            _progress.Value = _progress.Value;
            UpdateReadout("Repeated the effective value; no value change was published.");
        };
        _enabled.Click += (_, _) =>
        {
            _isEnabled = !_isEnabled;
            _progress.IsEnabled = _isEnabled;
            _enabled.Caption = _isEnabled ? "Disable bar" : "Enable bar";
            UpdateReadout(_isEnabled ? "Bar enabled." : "Bar disabled; Value remains writable.");
        };
        _theme.Click += (_, _) =>
        {
            _themeIndex = (_themeIndex + 1) % _themes.Length;
            _root.SetThemeStyleSheets([_themes[_themeIndex]]);
            UpdateReadout("Theme changed.");
        };
        _override.Click += (_, _) =>
        {
            _usesProgressOverride = !_usesProgressOverride;
            _root.SetStyleSheets(_usesProgressOverride ? [ProgressOverrideSheet] : []);
            _override.Caption = _usesProgressOverride ? "Clear override" : "Override fill";
            UpdateReadout(_usesProgressOverride ? "Override on." : "Override cleared.");
        };

        _root.SetThemeStyleSheets([_themes[_themeIndex]]);
        InitialPlacements = Layout(new LogicalBounds(0, 0, 600, 190));
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double x = 24;
        double width = Math.Max(0, viewport.Width - 48);
        double gap = 8;
        return Array.AsReadOnly(new[]
        {
            new ControlPlacement(_surface, new LogicalBounds(0, 0, viewport.Width, viewport.Height)),
            new ControlPlacement(_instructions, new LogicalBounds(x, 12, width, 24)),
            new ControlPlacement(_readout, new LogicalBounds(x, 38, width, 24)),
            new ControlPlacement(_progress, new LogicalBounds(x, 68, width, 16)),
            new ControlPlacement(_zero, new LogicalBounds(x, 96, 76, 32)),
            new ControlPlacement(_quarter, new LogicalBounds(x + 76 + gap, 96, 76, 32)),
            new ControlPlacement(_full, new LogicalBounds(x + 160, 96, 76, 32)),
            new ControlPlacement(_below, new LogicalBounds(x + 244, 96, 76, 32)),
            new ControlPlacement(_above, new LogicalBounds(x + 328, 96, 76, 32)),
            new ControlPlacement(_repeat, new LogicalBounds(x, 140, 150, 32)),
            new ControlPlacement(_enabled, new LogicalBounds(x + 158, 140, 136, 32)),
            new ControlPlacement(_theme, new LogicalBounds(x + 302, 140, 136, 32)),
            new ControlPlacement(_override, new LogicalBounds(x + 446, 140, 106, 32))
        });
    }

    public void Dispose() => _root.Dispose();

    private void SetValue(int requested, string action)
    {
        _progress.Value = requested;
        UpdateReadout($"{action} -> effective value {_progress.Value}.");
    }

    private void UpdateReadout(string message) =>
        _readout.Text = $"Value: {_progress.Value}. Theme: {_themeNames[_themeIndex]}. CSS: {(_usesProgressOverride ? "app override" : "theme")}. {message}";

    private static StyleSheet CreateProgressOverrideSheet()
    {
        static StyleDeclaration<RgbColor> Color(RgbColor value) =>
            new(StyleProperties.Color, StyleValue<RgbColor>.From(value));
        static StyleDeclaration<RgbaColor?> Background(RgbaColor value) =>
            new(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(value));

        return new StyleSheet([
            new StyleRule(".gubb-progress", Color(new RgbColor(194, 24, 91)), Background(new RgbaColor(252, 228, 236, byte.MaxValue))),
            new StyleRule(".gubb-progress:disabled", Color(new RgbColor(165, 107, 131)), Background(new RgbaColor(234, 221, 228, byte.MaxValue)))
        ]);
    }
}
