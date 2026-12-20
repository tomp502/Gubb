using Gubb.Assets;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.PictureChooser.Qt;

internal sealed class PictureChooserForm : UiForm
{
    private ListBox? _pictures;
    private Image? _preview;
    private Label? _status;
    private ListItem? _landscape;
    private ListItem? _portrait;
    private Image? _landscapeThumbnail;
    private Image? _portraitThumbnail;

    internal PictureChooserForm()
        : base("Gubb.PictureChooser.Qt.PictureChooser.gubb", new UiWindowOptions("Picture chooser", 760, 520)) { }

    protected override void OnLoad(UiWindow window)
    {
        _pictures = GetControl<ListBox>("pictures");
        _preview = GetControl<Image>("preview");
        _status = GetControl<Label>("status");
        _landscapeThumbnail = GetControl<Image>("landscapeThumbnail");
        _portraitThumbnail = GetControl<Image>("portraitThumbnail");

        _landscape = _pictures.Items[0];
        _portrait = _pictures.Items[1];
        void UpdatePreviewOnSelectionChanged(object? sender, ListBoxSelectionChangedEventArgs args) => UpdatePreview();
        _pictures.SelectionChanged += UpdatePreviewOnSelectionChanged;
        Own(() => _pictures.SelectionChanged -= UpdatePreviewOnSelectionChanged);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        ListItem? selected = _pictures?.SelectedItem;
        RasterImage? source = ReferenceEquals(selected, _landscape)
            ? _landscapeThumbnail!.Source
            : ReferenceEquals(selected, _portrait)
                ? _portraitThumbnail!.Source
                : null;

        _preview!.Source = source;
        _status!.Text = source is null ? "No picture selected" : $"{source.Width} × {source.Height} px";
    }
}

internal static class Program
{
    private static void Main() => GubbApplication.Run(new PictureChooserForm());
}
