using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class TabsThemesFormSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly TabView _tabs;
    private readonly Button _themeButton;
    private readonly Button _selectOtherPage;
    private readonly Button _setHeaderOverride;
    private readonly Button _clearHeaderOverride;
    private readonly Label _themeState;
    private readonly (string Name, StyleSheet Sheet)[] _themes;
    private int _themeIndex = 0;

    internal UiRoot Root => _root;

    internal TabsThemesFormSample()
    {
        const string appResourceName = "Gubb.Playground.TabsThemes.TabsThemes.gubb";
        const string customThemeResourceName = "Gubb.Playground.TabsThemes.CustomTabs.gubb";
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        using Stream appStream = typeof(TabsThemesFormSample).Assembly.GetManifestResourceStream(appResourceName)
            ?? throw new InvalidOperationException($"The Tabs themes app resource '{appResourceName}' is missing.");
        CompiledUiDescription appDescription = CompiledUiCodec.Read(appStream, registry);
        _prepared = CompiledUiLoader.Prepare(appDescription, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["update-page"] = OnUpdatePage
        }, registry);

        try
        {
            using Stream customThemeStream = typeof(TabsThemesFormSample).Assembly.GetManifestResourceStream(customThemeResourceName)
                ?? throw new InvalidOperationException($"The custom Tabs theme resource '{customThemeResourceName}' is missing.");
            CompiledUiDescription customThemeDescription = CompiledUiCodec.Read(customThemeStream, registry);
            StyleSheet customTheme = CompiledUiLoader.LoadStyleSheet(customThemeDescription, registry);
            _themes =
            [
                ("Gubb Light", SuppliedThemes.GubbLight),
                ("Gubb Dark", SuppliedThemes.GubbDark),
                ("Windows XP Blue", SuppliedThemes.WindowsXpBlue),
                ("Windows 7", SuppliedThemes.Windows7),
                ("Custom theme", customTheme)
            ];

            _root.SetStyleSheets([_prepared.StyleSheet]);
            _root.AddChild(_prepared.Instance);
            _tabs = _prepared.Instance.Find<TabView>("tabs-theme-view")
                ?? throw new InvalidOperationException("The authored Tabs themes TabView is missing.");
            _tabs.PageCloseRequested += (_, args) =>
            {
                if (!_tabs.RemovePage(args.Page)) return;

                try { args.Page.Dispose(); }
                finally { UpdatePageActionAvailability(); }
            };

            _themeButton = _prepared.Instance.Find<Button>("tabs-theme-cycle")
                ?? throw new InvalidOperationException("The authored theme cycle button is missing.");
            _themeButton.Click += (_, _) => SelectNextTheme();
            _selectOtherPage = _prepared.Instance.Find<Button>("tabs-select-other-page")
                ?? throw new InvalidOperationException("The authored select page button is missing.");
            _selectOtherPage.Click += (_, _) => SelectOtherPage();
            _setHeaderOverride = _prepared.Instance.Find<Button>("tabs-set-header-override")
                ?? throw new InvalidOperationException("The authored header override button is missing.");
            _setHeaderOverride.Click += (_, _) => SetHeaderOverride();
            _clearHeaderOverride = _prepared.Instance.Find<Button>("tabs-clear-header-override")
                ?? throw new InvalidOperationException("The authored clear header override button is missing.");
            _clearHeaderOverride.Click += (_, _) => ClearHeaderOverride();
            UpdatePageActionAvailability();
            _themeState = _prepared.Instance.Find<Label>("tabs-theme-state")
                ?? throw new InvalidOperationException("The authored theme state label is missing.");
            SelectTheme();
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

    internal void SelectOtherPage() => _tabs.SelectedIndex = (_tabs.SelectedIndex + 1) % _tabs.PageCount;

    public void Dispose()
    {
        try { _root.Dispose(); }
        finally { _prepared.Dispose(); }
    }

    private void OnUpdatePage(object? sender, EventArgs args)
    {
        Button button = sender as Button ?? throw new InvalidOperationException("The page update requires its Button sender.");
        UiInstance scope = FindScope(button);
        string id = button.Id ?? throw new InvalidOperationException("The page update button has no authored ID.");
        string prefix = id.StartsWith("tabs-general-preferences-", StringComparison.Ordinal)
            ? "tabs-general-preferences"
            : id.StartsWith("tabs-build-configuration-", StringComparison.Ordinal)
                ? "tabs-build-configuration"
                : throw new InvalidOperationException("The update action is outside its expected authored page.");
        Label state = scope.Find<Label>($"{prefix}-state") ?? throw new InvalidOperationException("The authored page state label is missing.");
        Slider slider = scope.Find<Slider>($"{prefix}-slider") ?? throw new InvalidOperationException("The authored page slider is missing.");
        string pageName = prefix == "tabs-general-preferences" ? "First page" : "Second page";
        state.Text = $"{pageName} button clicked; slider {slider.Value}";
    }

    private void UpdatePageActionAvailability()
    {
        bool hasAtLeastTwoPages = _tabs.PageCount >= 2;
        _selectOtherPage.IsEnabled = hasAtLeastTwoPages;
        _setHeaderOverride.IsEnabled = hasAtLeastTwoPages;
        _clearHeaderOverride.IsEnabled = hasAtLeastTwoPages;
    }

    private void SetHeaderOverride()
    {
        LocalStyle header = _tabs.GetHeaderStyle(1);
        header.Set(StyleProperties.Color, new RgbColor(24, 57, 65));
        header.Set(StyleProperties.BackgroundColor, new RgbaColor(243, 201, 105, byte.MaxValue));
    }

    private void ClearHeaderOverride()
    {
        LocalStyle header = _tabs.GetHeaderStyle(1);
        header.Clear(StyleProperties.Color);
        header.Clear(StyleProperties.BackgroundColor);
    }

    private void SelectTheme()
    {
        _root.SetThemeStyleSheets([_themes[_themeIndex].Sheet]);
        _themeButton.Caption = $"{_themes[_themeIndex].Name} (F6)";
        _themeState.Text = _themes[_themeIndex].Name;
    }

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("The page control is not inside an authored instance.");
    }
}
