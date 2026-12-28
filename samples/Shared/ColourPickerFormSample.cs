using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Playground.Shared;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ColourPickerFormSample : IDisposable
{
    private readonly UiRoot _root = new();
    private readonly ColourPicker _picker;
    private readonly PreparedUi _authoredField;
    private readonly Label _readout = new();
    private readonly Button _assignColour = new("Assign preset colour");
    private readonly Button _toggleEnabled = new("Disable picker");
    private UiWindow? _window;
    private readonly RgbColor[] _presets = [new(72, 154, 218), new(224, 104, 68)];
    private int _presetIndex;
    private bool _enabled = true;

    internal UiRoot Root => _root;

    internal ColourPickerFormSample(bool testProof = false)
    {
        const string authoredFieldHtml = """
            <div id="colour-field-sample">
              <div id="raw-colour" data-gubb-colourfield="true" data-gubb-text="#4A91CF"></div>
            </div>
            """;
        var registry = CompiledUiRegistry.CreateDefault();
        _authoredField = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile(authoredFieldHtml), registry: registry);
        ColourField field = _authoredField.Instance.Find<ColourField>("raw-colour")
            ?? throw new InvalidDataException("The authored ColourField is missing.");
        _authoredField.Instance.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(448));
        _authoredField.Instance.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        _authoredField.Instance.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(36));
        _authoredField.Instance.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(36));
        _authoredField.Instance.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var fieldLabel = new Label { Text = "Raw RGB colour" };
        SetFixedHeight(fieldLabel, 22);
        field.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        field.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        field.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(36));
        field.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(36));
        field.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);

        _picker = new ColourPicker(_presets[0]);
        TextBox? proofEditor = null;
        if (testProof)
        {
            _root.Id = "colour-picker-proof-owner";
            _readout.Id = "colour-picker-proof-readout";
            _picker.Id = "colour-picker-proof";
            _picker.TestingRedChannel.Id = "colour-picker-red-channel";
            proofEditor = _picker.Children.OfType<TextBox>().Single();
            proofEditor.Id = "colour-picker-hex-editor";
        }
        var heading = new Label { Text = "RGB colour picker", FontSize = 24 };
        if (testProof) heading.Id = "colour-picker-proof-heading";
        var actions = new UiElement();

        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Gap, 10d);
        _root.LocalStyle.Set(LayoutProperties.PaddingTop, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingRight, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingBottom, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingLeft, 16d);
        _root.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        SetFixedHeight(heading, 32);
        _readout.FontSize = 16;
        SetFixedHeight(_readout, 28);

        _picker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _picker.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(448));
        _picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        _picker.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(240));
        _picker.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _picker.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _picker.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);

        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        SetFixedHeight(_assignColour, 38);
        SetFixedHeight(_toggleEnabled, 38);
        _assignColour.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(210));
        _toggleEnabled.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(170));

        _picker.SelectedColourChanged += (_, args) => UpdateReadout(args.NewColour);
        if (proofEditor is not null)
        {
            ClipboardSelectionProof? clipboardProof = null;
            proofEditor.SelectionChanged += (_, _) =>
            {
                if (_window is not { State: UiWindowState.Open } window) return;
                clipboardProof ??= new ClipboardSelectionProof(window, "#804020", "#010203",
                    "colour picker", heading, () => ReferenceEquals(_window, window));
                clipboardProof.Observe(proofEditor.Text, proofEditor.SelectionStart, proofEditor.SelectionLength,
                    allowWholeOriginalSelection: true);
            };
        }
        _assignColour.Click += (_, _) =>
        {
            _presetIndex = (_presetIndex + 1) % _presets.Length;
            _picker.SelectedColour = _presets[_presetIndex];
        };
        _toggleEnabled.Click += (_, _) =>
        {
            _enabled = !_enabled;
            _picker.IsEnabled = _enabled;
            _toggleEnabled.Caption = _enabled ? "Disable picker" : "Enable picker";
        };

        UpdateReadout(_picker.SelectedColour);
        actions.AddChild(_assignColour);
        actions.AddChild(_toggleEnabled);
        _root.AddChild(heading);
        _root.AddChild(_readout);
        _root.AddChild(_picker);
        _root.AddChild(fieldLabel);
        _root.AddChild(_authoredField.Instance);
        _root.AddChild(actions);
        fieldLabel.Target = field.Editor;
    }

    private void UpdateReadout(RgbColor colour) =>
        _readout.Text = $"Selected colour: R {colour.R}, G {colour.G}, B {colour.B}";

    internal void AttachWindow(UiWindow window)
    {
        _window = window;
        window.Closed += (_, _) => _window = null;
    }

    private static void SetFixedHeight(UiElement element, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
    }

    public void Dispose()
    {
        _root.Dispose();
        _authoredField.Dispose();
    }
}
