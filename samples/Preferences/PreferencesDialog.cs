using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Settings;
#if GUBB_REGISTERED_SECTIONS
using Gubb.Compilation;
using Gubb.CustomControls;
#endif
#if GUBB_PREFERENCES_SECTIONS
using Gubb.Notifications;
#endif

namespace Gubb.Preferences;

internal sealed class PreferencesDialog : UiForm
{
#if GUBB_PREFERENCES_SECTIONS
    private const int DialogHeight = 440;
#else
    private const int DialogHeight = 360;
#endif

    private readonly SettingsStore _store;
    private IReadOnlyDictionary<string, SettingsValue> _overrides;
    private readonly Action<IReadOnlyDictionary<string, SettingsValue>, string, bool, int> _applied;
    private readonly string _greeting;
    private readonly bool _hintsEnabled;
    private readonly int _pageSize;

    internal PreferencesDialog(SettingsStore store, IReadOnlyDictionary<string, SettingsValue> overrides,
        string greeting, bool hintsEnabled, int pageSize,
        Action<IReadOnlyDictionary<string, SettingsValue>, string, bool, int> applied)
        : base("Gubb.Preferences.Dialog.gubb", new UiWindowOptions("Preferences settings", 440, DialogHeight))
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
        var controls = new PreferencesControls(Instance);
#if GUBB_PREFERENCES_SECTIONS
        var model = new PreferencesDraft(_greeting, _hintsEnabled, _pageSize);
        var bindings = Own(PreferencesFormView.Bind(Instance, model));
        controls.Apply.Click += (_, _) =>
        {
            if (!bindings.TryCommitEdits(out var error))
            {
                controls.Status.Text = error.Message;
                window.TryFocus(error.Control);
                return;
            }

            Apply(window, controls, model.Greeting, model.HintsEnabled, model.PageSize);
        };
#else
        controls.Greeting.Text = _greeting;
        controls.HintsEnabled.IsChecked = _hintsEnabled;
        controls.PageSize.Text = _pageSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        controls.Apply.Click += (_, _) =>
        {
            int.TryParse(controls.PageSize.Text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int pageSize);
            Apply(window, controls, controls.Greeting.Text, controls.HintsEnabled.IsChecked, pageSize);
        };
#endif

        controls.Cancel.Click += (_, _) => RequestCancel();
        Own(window.RegisterCancelButton(controls.Cancel));
    }

#if GUBB_REGISTERED_SECTIONS
    protected override IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() =>
        [SettingsSection.ComponentRegistration];
#endif

    private void Apply(UiWindow window, PreferencesControls controls,
        string greetingText, bool hintsEnabled, int pageSizeValue)
    {
        if (!MainForm.TryValidateGreeting(greetingText, out string value))
        {
            controls.Status.Text = $"Enter a nonblank, single-line greeting of at most {SettingsStore.MaximumStringLength} characters.";
            window.TryFocus(controls.Greeting);
            return;
        }

        if (pageSizeValue is < 1 or > 500)
        {
            controls.Status.Text = "Enter a whole page size from 1 to 500.";
            window.TryFocus(controls.PageSize);
            return;
        }

        ApplyValues(value, hintsEnabled, pageSizeValue, controls.Status);
    }

    private void ApplyValues(string value, bool hintsEnabled, int pageSizeValue, Label status)
    {
        var candidate = new Dictionary<string, SettingsValue>(_overrides, StringComparer.Ordinal);
        SetOverride(candidate, "greeting", SettingsValue.From(value));
        SetOverride(candidate, "hintsEnabled", SettingsValue.From(hintsEnabled));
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
        _applied(candidate, value, hintsEnabled, pageSizeValue);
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

#if GUBB_PREFERENCES_SECTIONS
[NotifyChanges]
internal sealed partial class PreferencesDraft(string greeting, bool hintsEnabled, int pageSize)
{
    [Notify]
    public partial string Greeting { get; set; } = greeting;

    [Notify]
    public partial bool HintsEnabled { get; set; } = hintsEnabled;

    [Notify]
    public partial int PageSize { get; set; } = pageSize;
}
#endif
