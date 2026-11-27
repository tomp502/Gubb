using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class SuppliedThemesFormSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly Label _overrideLabel;
    private readonly Label _status;
    private readonly TextBox _field;
    private readonly Slider _slider;
    private readonly Label _sliderReadout;
    private readonly Button _themeButton;
    private readonly Button _enabledButton;
    private readonly Button _holdOverrideButton;
    private readonly Button _clearOverrideButton;
    private readonly Button _sliderOverrideButton;
    private readonly Button _clickButton;
    private readonly Button _appProbeButton;
    private readonly (string Name, StyleSheet Sheet)[] _themes;
    private int _themeIndex = 2;
    private int _clicks;
    private bool _controlsEnabled = true;
    private bool _sliderColoursSet;

    internal UiRoot Root => _root;

    internal SuppliedThemesFormSample()
    {
        _themes = LoadCustomStyles();
        const string resourceName = "Gubb.Playground.SuppliedThemes.SuppliedThemes.gubb";
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        using Stream stream = typeof(SuppliedThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The authored sample resource '{resourceName}' is missing.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), registry: registry);
        try
        {
            _overrideLabel = Find<Label>("supplied-themes-override");
            _status = Find<Label>("supplied-themes-status");
            _field = Find<TextBox>("supplied-themes-field");
            _slider = Find<Slider>("supplied-themes-slider");
            _sliderReadout = Find<Label>("supplied-themes-slider-readout");
            _themeButton = Find<Button>("supplied-themes-cycle");
            _enabledButton = Find<Button>("supplied-themes-enabled");
            _holdOverrideButton = Find<Button>("supplied-themes-hold-override");
            _clearOverrideButton = Find<Button>("supplied-themes-clear-override");
            _sliderOverrideButton = Find<Button>("supplied-themes-slider-colours");
            _clickButton = Find<Button>("supplied-themes-clicks");
            _appProbeButton = Find<Button>("supplied-themes-app-probe");

            _themeButton.Click += (_, _) => SelectNextTheme();
            _enabledButton.Click += (_, _) => ToggleFieldEnabled();
            _holdOverrideButton.Click += (_, _) => HoldLabelColour();
            _clearOverrideButton.Click += (_, _) => ClearLabelColour();
            _sliderOverrideButton.Click += (_, _) => ToggleSliderColours();
            _slider.ValueChanged += (_, args) => _sliderReadout.Text = SliderReadout(args.Value);
            _clickButton.Click += (_, _) => { _clicks++; _clickButton.Caption = $"Clicks: {_clicks}"; };
            _appProbeButton.Click += (_, _) => _status.Text = "The lower-specificity author CSS rule wins over the themed hover rule.";
            _root.SetStyleSheets([_prepared.StyleSheet]);
            SelectTheme();
            _root.Add(_prepared.Instance);
        }
        catch
        {
            try { _root.Dispose(); }
            finally { _prepared.Dispose(); }
            throw;
        }
    }

    internal void SelectNextTheme()
    {
        _themeIndex = (_themeIndex + 1) % _themes.Length;
        SelectTheme();
    }

    public void Dispose()
    {
        try { _root.Dispose(); }
        finally { _prepared.Dispose(); }
    }

    private T Find<T>(string id) where T : UiElement => _prepared.Instance.Find<T>(id)
        ?? throw new InvalidDataException($"Authored SuppliedThemes control '{id}' is missing.");

    private void SelectTheme()
    {
        _root.SetThemeStyleSheets([_themes[_themeIndex].Sheet]);
        _status.Text = $"Theme: {_themes[_themeIndex].Name}. Field text and click count are retained.";
    }

    private void ToggleFieldEnabled()
    {
        _controlsEnabled = !_controlsEnabled;
        _field.IsEnabled = _controlsEnabled;
        _slider.IsEnabled = _controlsEnabled;
        _clickButton.IsEnabled = _controlsEnabled;
        _enabledButton.Caption = _controlsEnabled ? "Disable field, Slider and counter" : "Enable field, Slider and counter";
        _status.Text = _controlsEnabled ? "Field, Slider and click counter enabled." : "Field, Slider and click counter disabled.";
    }

    private void ToggleSliderColours()
    {
        _sliderColoursSet = !_sliderColoursSet;
        if (_sliderColoursSet)
        {
            _slider.LocalStyle.Set(StyleProperties.Color, new RgbColor(190, 65, 120));
            _slider.LocalStyle.Set(StyleProperties.SliderTrackColor, new RgbColor(40, 140, 105));
            _slider.LocalStyle.Set(StyleProperties.SliderFocusOutlineColor, new RgbColor(235, 150, 35));
            _sliderOverrideButton.Caption = "Clear Slider colours";
        }
        else
        {
            _slider.LocalStyle.Clear(StyleProperties.Color);
            _slider.LocalStyle.Clear(StyleProperties.SliderTrackColor);
            _slider.LocalStyle.Clear(StyleProperties.SliderFocusOutlineColor);
            _sliderOverrideButton.Caption = "Set Slider colours";
        }
        _sliderReadout.Text = SliderReadout(_slider.Value);
    }

    private string SliderReadout(int value) => $"Slider: {value} - local colours {(_sliderColoursSet ? "set" : "clear")}";

    private void HoldLabelColour()
    {
        _overrideLabel.LocalStyle.Set(StyleProperties.Color, new RgbColor(186, 55, 105));
        _overrideLabel.Text = "Pink Label local colour override is set.";
        _status.Text = "Label colour held locally; switch themes, then clear it to reveal the latest theme colour.";
    }

    private void ClearLabelColour()
    {
        bool cleared = _overrideLabel.LocalStyle.Clear(StyleProperties.Color);
        if (cleared) _overrideLabel.Text = "Label local colour override is clear.";
        _status.Text = cleared ? "Label local colour cleared; the current theme is visible." : "Label has no local colour to clear.";
    }

    private static (string Name, StyleSheet Sheet)[] LoadCustomStyles()
    {
        const string resourceName = "Gubb.Playground.SuppliedThemes.CustomGallery.gubb";
        using var stream = typeof(SuppliedThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The sample theme resource '{resourceName}' is missing.");
        CompiledUiDescription description = CompiledUiCodec.Read(stream);
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        string[] appSelectors = [".gallery-layout", ".gallery-surface", ".gallery-app-probe", ".gallery-slider"];
        var themeRules = description.Rules.Where(rule => !appSelectors.Contains(rule.DiagnosticSelectorText, StringComparer.Ordinal)).ToArray();
        StyleSheet customTheme = CompiledUiLoader.LoadStyleSheet(new CompiledUiDescription(description.Nodes, themeRules), registry);
        return [
            ("Gubb Light", SuppliedThemes.GubbLight),
            ("Gubb Dark", SuppliedThemes.GubbDark),
            ("WinForms Light", SuppliedThemes.WinFormsLight),
            ("Custom replacement", customTheme)
        ];
    }
}
