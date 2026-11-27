namespace Gubb.Controls;

/// <summary>Immutable dates for one effective calendar selection change.</summary>
public sealed class CalendarSelectionChangedEventArgs(DateOnly? oldDate, DateOnly? newDate) : EventArgs
{
    public DateOnly? OldDate { get; } = oldDate;
    public DateOnly? NewDate { get; } = newDate;
}
