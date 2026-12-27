using System;
using System.Linq;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Themes;

namespace Gubb.Playground;

internal sealed partial class CombinedThemesFormSample
{
    private readonly bool _captionThemeSwitchTestProof;

    internal bool CaptionThemeSwitchTestProof => _captionThemeSwitchTestProof;

    internal CombinedThemesFormSample(bool includeMessageBoxTestAction, bool captionThemeSwitchTestProof = false)
        : this()
    {
        _themes = [.. _themes, ("Gubb Dark (Modern)", SuppliedThemes.GubbDarkModern)];
        _controls.GalleryThemeSelect.ReplaceOptions(
            _themes.Select(theme => new DropDownOption(theme.Name, theme.Name)), _themeIndex);

        _captionThemeSwitchTestProof = captionThemeSwitchTestProof;
        SetPlaygroundProofIds();

        if (captionThemeSwitchTestProof)
        {
            int initialThemeIndex = Array.FindIndex(_themes, theme => theme.Name == "Windows XP Blue");
            if (initialThemeIndex < 0)
                throw new InvalidOperationException("The combined theme gallery does not include Windows XP Blue.");

            _controls.GalleryThemeSelect.SelectedIndex = initialThemeIndex;
        }

        if (includeMessageBoxTestAction)
        {
            var messageBoxTest = new Button("Message box")
            {
                Id = "combined-message-box-test",
                Tag = "button"
            };
            messageBoxTest.Click += (_, _) => StartConfirmationMessageBox();
            _controls.CombinedToolbar.AddChild(messageBoxTest);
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

        _controls.GalleryThemeSelect.SelectedIndex = nextThemeIndex;
    }

    private void SetPlaygroundProofIds()
    {
        DatePicker maskedDate = _controls.GalleryDateMasked;
        maskedDate.Children.OfType<TextBox>().Single().Id = "gallery-date-masked-editor";

        TimePicker maskedTime = _controls.GalleryTimeMasked;
        maskedTime.Children.OfType<TextBox>().Single().Id = "gallery-time-masked-editor";

        _controls.GalleryColourField.Editor.Id = "gallery-colour-field-editor";
        _controls.GalleryExpander.HeaderButton.Id = "gallery-expander-header";
        _controls.GalleryScroll.VerticalScrollBar.Id = "gallery-scroll-bar";
    }

    internal void SetSplitButtonUiPilotIds()
    {
        SplitButton button = _splitButton ?? throw new InvalidOperationException("The Gallery SplitButton is not prepared.");
        button.PrimaryButton.Id = "gallery-split-primary";
        button.ArrowButton.Id = "gallery-split-arrow";
    }
}
