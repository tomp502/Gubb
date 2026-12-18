namespace Gubb.Controls;

/// <summary>Provides typed binding definitions for ordinary controls.</summary>
public static class UiBindingProperties
{
    internal static UiBindingProperty<CheckBox, bool> CheckBoxChecked { get; } = new(nameof(CheckBox.IsChecked),
        checkBox => checkBox.IsChecked, (checkBox, value) => checkBox.IsChecked = value,
        checkBox => checkBox.CheckedRevision,
        (checkBox, changed) =>
        {
            EventHandler<CheckBoxCheckedChangedEventArgs> handler = (_, _) => changed();
            checkBox.CheckedChanged += handler;
            return new Removal(() => checkBox.CheckedChanged -= handler);
        });

    /// <summary>Gets the notifying CheckBox.CheckState definition.</summary>
    public static UiBindingProperty<CheckBox, CheckBoxCheckState> CheckBoxCheckState { get; } = new(nameof(CheckBox.IsChecked),
        checkBox => checkBox.CheckState, (checkBox, value) => checkBox.CheckState = value,
        checkBox => checkBox.CheckedRevision,
        (checkBox, changed) =>
        {
            EventHandler<CheckBoxCheckStateChangedEventArgs> handler = (_, _) => changed();
            checkBox.CheckStateChanged += handler;
            return new Removal(() => checkBox.CheckStateChanged -= handler);
        });

    /// <summary>Gets the notifying Slider.Value definition.</summary>
    public static UiBindingProperty<Slider, int> SliderValue { get; } = new(nameof(Slider.Value),
        slider => slider.Value, (slider, value) => slider.Value = value, slider => slider.ValuePublicationRevision,
        (slider, changed) =>
        {
            EventHandler<SliderValueChangedEventArgs> handler = (_, _) => changed();
            slider.ValueChanged += handler;
            return new Removal(() => slider.ValueChanged -= handler);
        });

    /// <summary>Gets the notifying Rating.Value definition.</summary>
    public static UiBindingProperty<Rating, int> RatingValue { get; } = new(nameof(Rating.Value),
        rating => rating.Value, (rating, value) => rating.Value = value, rating => rating.ValuePublicationRevision,
        (rating, changed) =>
        {
            EventHandler<RatingValueChangedEventArgs> handler = (_, _) => changed();
            rating.ValueChanged += handler;
            return new Removal(() => rating.ValueChanged -= handler);
        });

    /// <summary>Gets the notifying TextEditor.Text definition.</summary>
    public static UiBindingProperty<TextEditor, string> TextEditorText { get; } = new(nameof(TextEditor.Text),
        editor => editor.Text, (editor, value) => editor.Text = value, editor => editor.TextPublicationRevision,
        (editor, changed) =>
        {
            EventHandler handler = (_, _) => changed();
            editor.TextChanged += handler;
            return new Removal(() => editor.TextChanged -= handler);
        });

    /// <summary>Gets the notifying DatePicker.SelectedDate definition.</summary>
    public static UiBindingProperty<DatePicker, DateOnly?> DatePickerSelectedDate { get; } = new(nameof(DatePicker.SelectedDate),
        picker => picker.SelectedDate, (picker, value) => picker.SelectedDate = value, picker => picker.SelectedDateRevision,
        (picker, changed) =>
        {
            EventHandler<CalendarSelectionChangedEventArgs> handler = (_, _) => changed();
            picker.SelectionChanged += handler;
            return new Removal(() => picker.SelectionChanged -= handler);
        });

    private sealed class Removal(Action remove) : IDisposable
    {
        private Action? _remove = remove;
        public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
    }
}
