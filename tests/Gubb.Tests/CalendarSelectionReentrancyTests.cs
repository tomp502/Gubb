using Gubb.Controls;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CalendarSelectionReentrancyTests
{
    [Test]
    public void ReentrantSelectionSetterDeliversNestedThenOuterNotifications()
    {
        using var calendar = new Calendar(new DateOnly(2026, 11, 1))
        {
            SelectedDate = new DateOnly(2026, 11, 1)
        };
        var observed = new List<(DateOnly? OldDate, DateOnly? NewDate)>();
        bool reentered = false;
        calendar.SelectionChanged += (_, change) =>
        {
            if (!reentered && change.NewDate == new DateOnly(2026, 11, 2))
            {
                reentered = true;
                calendar.SelectedDate = new DateOnly(2026, 11, 3);
            }
        };
        calendar.SelectionChanged += (_, change) => observed.Add((change.OldDate, change.NewDate));

        calendar.SelectedDate = new DateOnly(2026, 11, 2);

        Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2026, 11, 3)));
        Assert.That(observed, Is.EqualTo(new[]
        {
            ((DateOnly?)new DateOnly(2026, 11, 2), (DateOnly?)new DateOnly(2026, 11, 3)),
            ((DateOnly?)new DateOnly(2026, 11, 1), (DateOnly?)new DateOnly(2026, 11, 2))
        }));
    }

    [Test]
    public void ReentrantRangeChangeDeliversNestedThenOuterNotifications()
    {
        using var calendar = new Calendar(new DateOnly(2026, 11, 15))
        {
            SelectedDate = new DateOnly(2026, 11, 15)
        };
        var observed = new List<(DateOnly? OldDate, DateOnly? NewDate)>();
        bool reentered = false;
        calendar.SelectionChanged += (_, change) =>
        {
            if (!reentered && change.NewDate is null)
            {
                reentered = true;
                calendar.SelectedDate = new DateOnly(2026, 12, 10);
            }
        };
        calendar.SelectionChanged += (_, change) => observed.Add((change.OldDate, change.NewDate));

        calendar.SetRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        Assert.That(calendar.MinimumDate, Is.EqualTo(new DateOnly(2026, 12, 1)));
        Assert.That(calendar.MaximumDate, Is.EqualTo(new DateOnly(2026, 12, 31)));
        Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2026, 12, 10)));
        Assert.That(observed, Is.EqualTo(new[]
        {
            ((DateOnly?)null, (DateOnly?)new DateOnly(2026, 12, 10)),
            ((DateOnly?)new DateOnly(2026, 11, 15), (DateOnly?)null)
        }));
    }
}
