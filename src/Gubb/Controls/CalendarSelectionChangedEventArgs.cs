namespace Gubb.Controls;

/// <summary>Immutable dates for one effective calendar selection change.</summary>
public sealed class CalendarSelectionChangedEventArgs(DateOnly? oldDate, DateOnly? newDate) : EventArgs
{
    /// <summary>Gets the previous selected date, or null when there was no selection.</summary>
    public DateOnly? OldDate { get; } = oldDate;
    /// <summary>Gets the new selected date, or null when the selection was cleared.</summary>
    public DateOnly? NewDate { get; } = newDate;
}
