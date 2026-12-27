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
    private readonly Label _readout = new() { Id = "progress-readout", Text = "Value: 0. Theme: Gubb Light. CSS: theme." };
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
    private readonly Button _mode = new("Show indeterminate") { Id = "progress-toggle-mode" };
    private static readonly StyleSheet ProgressOverrideSheet = CreateProgressOverrideSheet();
    private readonly StyleSheet[] _themes =
    [
        SuppliedThemes.GubbLight,
        SuppliedThemes.GubbDark,
        SuppliedThemes.WindowsXpBlue,
        SuppliedThemes.Windows7
    ];
    private readonly string[] _themeNames =
    [
        "Gubb Light",
        "Gubb Dark",
        "Windows XP Blue",
        "Windows 7"
    ];
    private int _themeIndex = 0;
    private bool _isEnabled = true;
    private bool _usesProgressOverride;

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal ProgressBarFormSample()
    {
        // The legacy placement host does not paint the root's themed background.
        _root.AddClass("gubb-surface");
        _surface.AddClass("gubb-surface");
        _root.AddChild(_surface);
        _root.AddChild(_instructions);
        _root.AddChild(_readout);
        _root.AddChild(_progress);
        _root.AddChild(_zero);
        _root.AddChild(_quarter);
        _root.AddChild(_full);
        _root.AddChild(_below);
        _root.AddChild(_above);
        _root.AddChild(_repeat);
        _root.AddChild(_enabled);
        _root.AddChild(_theme);
        _root.AddChild(_override);
        _root.AddChild(_mode);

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
        _mode.Click += (_, _) =>
        {
            _progress.Mode = _progress.Mode == ProgressBarMode.Determinate
                ? ProgressBarMode.Indeterminate : ProgressBarMode.Determinate;
            _mode.Caption = _progress.Mode == ProgressBarMode.Indeterminate
                ? "Show percentage" : "Show indeterminate";
            UpdateReadout("Mode changed; Value is retained.");
        };

        _root.SetThemeStyleSheets([_themes[_themeIndex]]);
        InitialPlacements = Layout(new LogicalBounds(0, 0, 600, 230));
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
            new ControlPlacement(_override, new LogicalBounds(x + 446, 140, 106, 32)),
            new ControlPlacement(_mode, new LogicalBounds(x, 184, 176, 32))
        });
    }

    public void Dispose() => _root.Dispose();

    private void SetValue(int requested, string action)
    {
        _progress.Value = requested;
        UpdateReadout($"{action} -> effective value {_progress.Value}.");
    }

    private void UpdateReadout(string message)
    {
        string mode = _progress.Mode == ProgressBarMode.Indeterminate ? " Mode: Indeterminate." : string.Empty;
        _readout.Text = $"Value: {_progress.Value}.{mode} Theme: {_themeNames[_themeIndex]}. CSS: {(_usesProgressOverride ? "app override" : "theme")}. {message}";
    }

    private static StyleSheet CreateProgressOverrideSheet()
    {
        static StyleDeclaration<RgbaColor> Color(RgbaColor value) =>
            new(StyleProperties.Color, StyleValue<RgbaColor>.From(value));
        static StyleDeclaration<RgbaColor?> Background(RgbaColor value) =>
            new(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(value));

        return new StyleSheet([
            new StyleRule(".gubb-progress", Color(new RgbaColor(194, 24, 91, byte.MaxValue)), Background(new RgbaColor(252, 228, 236, byte.MaxValue))),
            new StyleRule(".gubb-progress:disabled", Color(new RgbaColor(165, 107, 131, byte.MaxValue)), Background(new RgbaColor(234, 221, 228, byte.MaxValue)))
        ]);
    }
}
