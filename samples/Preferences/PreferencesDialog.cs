using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Settings;

namespace Gubb.Preferences;

internal sealed class PreferencesDialog : UiForm
{
    private readonly SettingsStore _store;
    private IReadOnlyDictionary<string, SettingsValue> _overrides;
    private readonly Action<IReadOnlyDictionary<string, SettingsValue>, string, bool, int> _applied;
    private readonly string _greeting;
    private readonly bool _hintsEnabled;
    private readonly int _pageSize;

    internal PreferencesDialog(SettingsStore store, IReadOnlyDictionary<string, SettingsValue> overrides,
        string greeting, bool hintsEnabled, int pageSize,
        Action<IReadOnlyDictionary<string, SettingsValue>, string, bool, int> applied)
        : base("Gubb.Preferences.Dialog.gubb", new UiWindowOptions("Preferences settings", 440, 360))
    {
        _store = store;
        _overrides = overrides;
        _greeting = greeting;
        _hintsEnabled = hintsEnabled;
        _pageSize = pageSize;
        _applied = applied;
    }

    protected override void OnLoad(UiWindow window)
    {
        TextBox greeting = GetControl<TextBox>("greeting");
        CheckBox hints = GetControl<CheckBox>("hints-enabled");
        TextBox pageSize = GetControl<TextBox>("page-size");
        Label status = GetControl<Label>("status");

        greeting.Text = _greeting;
        hints.IsChecked = _hintsEnabled;
        pageSize.Text = _pageSize.ToString(System.Globalization.CultureInfo.InvariantCulture);

        GetControl<Button>("apply").Click += (_, _) => Apply(window, greeting, hints, pageSize, status);
        GetControl<Button>("cancel").Click += (_, _) => RequestCancel();
    }

    private void Apply(UiWindow window, TextBox greeting, CheckBox hints, TextBox pageSize, Label status)
    {
        if (!MainForm.TryValidateGreeting(greeting.Text, out string value))
        {
            status.Text = $"Enter a nonblank, single-line greeting of at most {SettingsStore.MaximumStringLength} characters.";
            window.TryFocus(greeting);
            return;
        }

        if (!int.TryParse(pageSize.Text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int pageSizeValue) || pageSizeValue is < 1 or > 500)
        {
            status.Text = "Enter a whole page size from 1 to 500.";
            window.TryFocus(pageSize);
            return;
        }

        var candidate = new Dictionary<string, SettingsValue>(_overrides, StringComparer.Ordinal);
        SetOverride(candidate, "greeting", SettingsValue.From(value));
        SetOverride(candidate, "hintsEnabled", SettingsValue.From(hints.IsChecked));
        SetOverride(candidate, "pageSize", SettingsValue.From((long)pageSizeValue));
        if (candidate.Count > SettingsStore.MaximumEntries)
        {
            status.Text = $"Could not save settings: the store limit is {SettingsStore.MaximumEntries} saved values, so existing keys were kept.";
            return;
        }

        SettingsSaveResult result = _store.Save(candidate);
        if (!result.Succeeded)
        {
            status.Text = $"Could not save settings ({result.Outcome}). {result.Diagnostic}";
            return;
        }

        _overrides = candidate;
        _applied(candidate, value, hints.IsChecked, pageSizeValue);
        status.Text = "Settings saved. Apply again to save further changes, or Cancel to close.";
    }

    private void SetOverride(Dictionary<string, SettingsValue> overrides, string key, SettingsValue value)
    {
        if (value.Equals(MainForm.Defaults[key]))
        {
            overrides.Remove(key);
            return;
        }

        overrides[key] = value;
    }
}
