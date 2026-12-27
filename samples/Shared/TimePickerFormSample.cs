using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class TimePickerFormSample
{
    private readonly TimePicker _picker = new(new TimeOnly(9, 30, 0));
    private readonly Label _readout = new() { Text = "Selected: 09:30:00" };
    private readonly Button _assign = new("Set 17:05:42") { IsTabStop = true };
    private bool _testProofAssigned;
    internal UiRoot Root { get; } = new();

    internal TimePickerFormSample(bool testProof = false)
    {
        if (testProof)
        {
            Root.Id = "time-picker-proof-owner";
            _readout.Id = "time-picker-proof-readout";
            _picker.Id = "time-picker-proof";
            _picker.TestingMinuteIncrementButton.Id = "time-picker-minute-increment";
            _picker.TestingMinuteField.Id = "time-picker-minute-field";
            _picker.Children.OfType<UiElement>().Last().Children.OfType<NumericUpDown>().Single().Id = "time-picker-second-field";
            _assign.Id = "time-picker-proof-action";
        }
        var heading = new Label { Text = "TimePicker: hours, minutes and seconds" };
        var instructions = new Label { Text = "Edit a field or use its arrows. Fields do not carry into one another. The button assigns all three fields." };
        heading.FontSize = 24;
        heading.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        instructions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _readout.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _readout.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        _assign.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _picker.SelectionChanged += (_, change) =>
        {
            _readout.Text = $"Selected: {change.NewTime:HH:mm:ss}; previous: {change.OldTime:HH:mm:ss}";
        };
        _assign.Click += (_, _) =>
        {
            if (testProof && _testProofAssigned)
            {
                if (_picker.Precision == TimePickerPrecision.Seconds)
                {
                    _picker.Precision = TimePickerPrecision.Minutes;
                    _assign.Caption = "Use seconds";
                }
                else
                {
                    _picker.Precision = TimePickerPrecision.Seconds;
                    _testProofAssigned = false;
                    _assign.Caption = "Set 17:05:42";
                }
                return;
            }

            _picker.SelectedTime = new TimeOnly(17, 5, 42);
            _readout.Text = $"Selected: {_picker.SelectedTime:HH:mm:ss}; application assigned all fields.";
            if (testProof)
            {
                _testProofAssigned = true;
                _assign.Caption = "Use minutes";
            }
        };

        Root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        Root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(760));
        Root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        Root.AddChild(heading);
        Root.AddChild(instructions);
        Root.AddChild(_picker);
        Root.AddChild(_readout);
        Root.AddChild(_assign);
    }
}
