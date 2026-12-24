using System;
using System.Linq;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed partial class CombinedThemesFormSample
{
    private readonly bool _captionThemeSwitchTestProof;

    internal bool CaptionThemeSwitchTestProof => _captionThemeSwitchTestProof;

    internal CombinedThemesFormSample(bool includeMessageBoxTestAction, bool captionThemeSwitchTestProof = false)
        : this()
    {
        _captionThemeSwitchTestProof = captionThemeSwitchTestProof;
        SetPlaygroundProofIds();

        if (captionThemeSwitchTestProof)
        {
            int initialThemeIndex = Array.FindIndex(_themes, theme => theme.Name == "Windows XP Blue");
            if (initialThemeIndex < 0)
                throw new InvalidOperationException("The combined theme gallery does not include Windows XP Blue.");

            _themeSelect.SelectedIndex = initialThemeIndex;
        }

        if (includeMessageBoxTestAction)
        {
            var messageBoxTest = new Button("Message box")
            {
                Id = "combined-message-box-test",
                Tag = "button"
            };
            messageBoxTest.Click += (_, _) => StartConfirmationMessageBox();
            _toolbar.AddChild(messageBoxTest);
            ShowMenusPage();
        }
    }

    internal void SelectNextTheme()
    {
        if (_closing || IsApplyingTheme || Root.IsDisposed || !_captionThemeSwitchTestProof)
            return;

        int nextThemeIndex = _themeIndex + 1;
        if (nextThemeIndex >= _themes.Length)
            nextThemeIndex = 0;

        _themeSelect.SelectedIndex = nextThemeIndex;
    }

    private void SetPlaygroundProofIds()
    {
        UiInstance instance = _preparedControlsLifetime?.Instance
            ?? throw new InvalidOperationException("The combined theme controls are not prepared.");

        DatePicker maskedDate = instance.GetControl<DatePicker>("gallery-date-masked");
        maskedDate.Children.OfType<TextBox>().Single().Id = "gallery-date-masked-editor";

        TimePicker maskedTime = instance.GetControl<TimePicker>("gallery-time-masked");
        maskedTime.Children.OfType<TextBox>().Single().Id = "gallery-time-masked-editor";

        instance.GetControl<ColourField>("gallery-colour-field").Editor.Id = "gallery-colour-field-editor";
        _layoutExpander.HeaderButton.Id = "gallery-expander-header";
        _demoScroll.VerticalScrollBar.Id = "gallery-scroll-bar";
    }

    internal void SetSplitButtonUiPilotIds()
    {
        SplitButton button = _splitButton ?? throw new InvalidOperationException("The Gallery SplitButton is not prepared.");
        button.PrimaryButton.Id = "gallery-split-primary";
        button.ArrowButton.Id = "gallery-split-arrow";
    }
}
