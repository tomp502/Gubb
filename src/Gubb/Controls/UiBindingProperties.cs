namespace Gubb.Controls;

/// <summary>Provides typed binding definitions for ordinary controls.</summary>
public static class UiBindingProperties
{
    internal static UiBindingProperty<TextBox, string> TextBoxText { get; } = new(nameof(TextBox.Text),
        textBox => textBox.Text, (textBox, value) => textBox.Text = value, textBox => textBox.TextRevision,
        (textBox, changed) =>
        {
            EventHandler handler = (_, _) => changed();
            textBox.TextChanged += handler;
            return () => textBox.TextChanged -= handler;
        });

    internal static UiBindingProperty<CheckBox, bool> CheckBoxChecked { get; } = new(nameof(CheckBox.IsChecked),
        checkBox => checkBox.IsChecked, (checkBox, value) => checkBox.IsChecked = value,
        checkBox => checkBox.CheckedRevision,
        (checkBox, changed) =>
        {
            EventHandler<CheckBoxCheckedChangedEventArgs> handler = (_, _) => changed();
            checkBox.CheckedChanged += handler;
            return () => checkBox.CheckedChanged -= handler;
        });

    /// <summary>Gets a binding definition for <see cref="CheckBox.CheckState"/>.</summary>
    /// <remarks>It reads and writes the three-state value and subscribes to <see cref="CheckBox.CheckStateChanged"/>.</remarks>
    public static UiBindingProperty<CheckBox, CheckBoxCheckState> CheckBoxCheckState { get; } = new(nameof(CheckBox.IsChecked),
        checkBox => checkBox.CheckState, (checkBox, value) => checkBox.CheckState = value,
        checkBox => checkBox.CheckedRevision,
        (checkBox, changed) =>
        {
            EventHandler<CheckBoxCheckStateChangedEventArgs> handler = (_, _) => changed();
            checkBox.CheckStateChanged += handler;
            return () => checkBox.CheckStateChanged -= handler;
        });

    /// <summary>Gets a binding definition for <see cref="Slider.Value"/>.</summary>
    /// <remarks>Two-way bindings read the current value on <see cref="Slider.ValueChanged"/>.</remarks>
    public static UiBindingProperty<Slider, int> SliderValue { get; } = new(nameof(Slider.Value),
        slider => slider.Value, (slider, value) => slider.Value = value, slider => slider.ValuePublicationRevision,
        (slider, changed) =>
        {
            EventHandler<SliderValueChangedEventArgs> handler = (_, _) => changed();
            slider.ValueChanged += handler;
            return () => slider.ValueChanged -= handler;
        });

    /// <summary>Gets a binding definition for <see cref="Rating.Value"/>.</summary>
    /// <remarks>Two-way bindings use <see cref="Rating.ValueChanged"/> for committed scores. Hover previews do not update the model.</remarks>
    public static UiBindingProperty<Rating, int> RatingValue { get; } = new(nameof(Rating.Value),
        rating => rating.Value, (rating, value) => rating.Value = value, rating => rating.ValuePublicationRevision,
        (rating, changed) =>
        {
            EventHandler<RatingValueChangedEventArgs> handler = (_, _) => changed();
            rating.ValueChanged += handler;
            return () => rating.ValueChanged -= handler;
        });

    /// <summary>Gets a binding definition for <see cref="TextEditor.Text"/>.</summary>
    /// <remarks>Two-way bindings read the current text on <see cref="TextEditor.TextChanged"/>.</remarks>
    public static UiBindingProperty<TextEditor, string> TextEditorText { get; } = new(nameof(TextEditor.Text),
        editor => editor.Text, (editor, value) => editor.Text = value, editor => editor.TextPublicationRevision,
        (editor, changed) =>
        {
            EventHandler handler = (_, _) => changed();
            editor.TextChanged += handler;
            return () => editor.TextChanged -= handler;
        });

    /// <summary>Gets a binding definition for <see cref="DatePicker.SelectedDate"/>.</summary>
    /// <remarks>Two-way bindings read the current date on <see cref="DatePicker.SelectionChanged"/>.</remarks>
    public static UiBindingProperty<DatePicker, DateOnly?> DatePickerSelectedDate { get; } = new(nameof(DatePicker.SelectedDate),
        picker => picker.SelectedDate, (picker, value) => picker.SelectedDate = value, picker => picker.SelectedDateRevision,
        (picker, changed) =>
        {
            EventHandler<CalendarSelectionChangedEventArgs> handler = (_, _) => changed();
            picker.SelectionChanged += handler;
            return () => picker.SelectionChanged -= handler;
        });
}
