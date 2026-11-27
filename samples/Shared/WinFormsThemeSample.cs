using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class WinFormsThemeSample : IDisposable
{
    readonly PreparedUi prepared;
    readonly string initialName;
    readonly string initialLocation;
    readonly ComboBox location;
    internal UiRoot Root { get; } = new();

    internal WinFormsThemeSample()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "winforms-theme.gubb");
        if (!File.Exists(path))
            throw new FileNotFoundException("Compile samples/Shared/WinFormsTheme/form.html to winforms-theme.gubb beside the playground executable first.", path);

        CompiledUiDescription description;
        using (var input = File.OpenRead(path)) description = CompiledUiCodec.Read(input);
        prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["apply"] = (_, _) => Apply(),
            ["reset"] = (_, _) => Reset(),
            ["toggle-enabled"] = (_, _) => ToggleEnabled(),
            ["unavailable"] = (_, _) => { }
        });
        try
        {
            initialName = Find<TextBox>("name").Text;
            location = Find<ComboBox>("location");
            initialLocation = location.Text;
            location.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(23));
            location.LocalStyle.Set(LayoutProperties.FlexGrow, 1);
            location.LocalStyle.Set(LayoutProperties.FlexShrink, 1);
            location.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
            location.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            location.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));

            Find<Button>("unavailable").IsEnabled = false;
            Find<TextBox>("locked").IsEnabled = false;
            Root.SetStyleSheets([prepared.StyleSheet]);
            Root.Add(prepared.Instance);
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    void Apply() => Find<Label>("summary").Text =
        $"Applied: {Find<TextBox>("name").Text} / {location.Text}";

    void Reset()
    {
        Find<TextBox>("name").Text = initialName;
        location.SelectedIndex = -1;
        location.Text = initialLocation;
        SetEnabled(true);
        Find<Label>("summary").Text = "Original values restored.";
    }

    void ToggleEnabled()
    {
        bool enabled = !Find<TextBox>("name").IsEnabled;
        SetEnabled(enabled);
        Find<Label>("summary").Text = enabled ? "Fields enabled." : "Fields disabled.";
    }

    void SetEnabled(bool enabled)
    {
        Find<TextBox>("name").IsEnabled = enabled;
        location.IsEnabled = enabled;
        Find<Button>("apply").IsEnabled = enabled;
    }

    T Find<T>(string id) where T : UiElement => prepared.Instance.Find<T>(id)
        ?? throw new InvalidDataException($"The WinForms theme sample requires {typeof(T).Name} '{id}'.");

    public void Dispose() => prepared.Dispose();
}
