using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Settings;

namespace Gubb.Preferences;

internal sealed class MainForm : UiForm
{
    internal static readonly IReadOnlyDictionary<string, SettingsValue> Defaults =
        new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
        {
            ["greeting"] = SettingsValue.From("Hello"),
            ["hintsEnabled"] = SettingsValue.From(true),
            ["pageSize"] = SettingsValue.From(20L)
        };

    private readonly SettingsStore _store;
    private IReadOnlyDictionary<string, SettingsValue> _overrides = null!;
    private string _greeting = Defaults["greeting"].AsString();
    private bool _hintsEnabled = Defaults["hintsEnabled"].AsBoolean();
    private int _pageSize = (int)Defaults["pageSize"].AsInt64();

    internal MainForm()
        : this(new SettingsStore("gubb.samples.preferences", SettingsLocation.UserConfiguration, Defaults)) { }

    internal MainForm(SettingsStore store) : base("Gubb.Preferences.Main.gubb", new UiWindowOptions("Preferences", 680, 520)) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    internal static bool TryValidateGreeting(string text, out string value)
    {
        try
        {
            TextBox.ValidateSingleLineText(text);
        }
        catch (ArgumentException)
        {
            value = string.Empty;
            return false;
        }

        value = text.Trim();
        if (value.Length == 0 || value.Length > SettingsStore.MaximumStringLength) return false;
        return true;
    }

    protected override void OnLoad(UiWindow window)
    {
        SettingsLoadResult loaded = _store.Load();
        bool canEdit = loaded.Outcome is SettingsOutcome.Loaded or SettingsOutcome.Missing;
        bool invalidSavedGreeting = false;
        bool invalidSavedPageSize = false;

        if (canEdit)
        {
            _overrides = loaded.SavedOverrides;
            string savedGreeting = loaded.EffectiveValues["greeting"].AsString();
            invalidSavedGreeting = !TryValidateGreeting(savedGreeting, out _greeting);
            if (invalidSavedGreeting) _greeting = Defaults["greeting"].AsString();
            _hintsEnabled = loaded.EffectiveValues["hintsEnabled"].AsBoolean();
            long savedPageSize = loaded.EffectiveValues["pageSize"].AsInt64();
            invalidSavedPageSize = savedPageSize is < 1 or > 500;
            _pageSize = invalidSavedPageSize ? (int)Defaults["pageSize"].AsInt64() : (int)savedPageSize;
        }

        var controls = new MainControls(Instance);
        Label greeting = controls.Greeting;
        Label hint = controls.Hint;
        Label listSummary = controls.ListSummary;
        Label[] listItems = [
            controls.Item1, controls.Item2, controls.Item3, controls.Item4,
            controls.Item5, controls.Item6, controls.Item7, controls.Item8
        ];
        Label storePath = controls.StorePath;
        Label status = controls.Status;
        Button openPreferences = controls.OpenPreferences;

        void Refresh()
        {
            greeting.Text = _greeting;
            hint.Text = _hintsEnabled
                ? "Hint: change a setting, then choose Apply to save it."
                : "Hints are hidden.";
            hint.LocalStyle.Set(LayoutProperties.Display,
                _hintsEnabled ? LayoutDisplay.Block : LayoutDisplay.None);
            int shownItems = Math.Min(_pageSize, listItems.Length);
            listSummary.Text = $"Fictional reference list — showing {shownItems} of {listItems.Length} examples (page size {_pageSize})";
            for (int index = 0; index < listItems.Length; index++)
                listItems[index].LocalStyle.Set(LayoutProperties.Display,
                    index < shownItems ? LayoutDisplay.Block : LayoutDisplay.None);
        }

        storePath.Text = loaded.Path is null ? "Settings file: unavailable" : $"Settings file: {loaded.Path}";
        status.Text = loaded.Outcome switch
        {
            SettingsOutcome.Missing => "No settings file yet. Defaults are in use.",
            SettingsOutcome.Loaded when invalidSavedGreeting => $"The saved greeting cannot be displayed. Enter a nonblank, single-line greeting of at most {SettingsStore.MaximumStringLength} characters in Preferences and apply it to repair this value.",
            SettingsOutcome.Loaded when invalidSavedPageSize => "The saved page size is outside 1–500. Set a valid page size in Preferences and apply it to repair this value.",
            SettingsOutcome.Loaded => "Settings loaded.",
            _ => $"Settings could not be read ({loaded.Outcome}). Changes are disabled to protect the existing file. {loaded.Diagnostic}"
        };
        Refresh();
        openPreferences.IsEnabled = canEdit;
        openPreferences.Click += (_, _) =>
        {
            if (!canEdit) return;

            window.OpenModalForm(new PreferencesDialog(_store, _overrides, _greeting, _hintsEnabled, _pageSize,
                (overrides, greetingValue, hintsEnabledValue, pageSizeValue) =>
                {
                    _overrides = overrides;
                    _greeting = greetingValue;
                    _hintsEnabled = hintsEnabledValue;
                    _pageSize = pageSizeValue;
                    status.Text = "Settings saved.";
                    Refresh();
                }), _ => { });
        };

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }
}
