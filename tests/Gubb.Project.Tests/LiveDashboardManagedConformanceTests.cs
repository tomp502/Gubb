using Gubb.Controls;
using Gubb.LiveDashboard;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class LiveDashboardManagedConformanceTests
{
    [Test]
    public void Price_schedules_are_repeatable_ordered_bounded_and_match_requested_rates()
    {
        foreach ((DashboardCase scenario, int expectedRows, int rate) in new[]
        {
            (DashboardCase.FirstRun, 24, 8), (DashboardCase.Rate24, 64, 24),
            (DashboardCase.Rate96, 64, 96), (DashboardCase.Rate384, 64, 384)
        })
        {
            IReadOnlyList<PriceArrival> schedule = PriceSimulation.CreateSchedule(scenario);
            IReadOnlyList<PriceArrival> repeated = PriceSimulation.CreateSchedule(scenario);
            double expectedEvents = rate * PriceSimulation.Duration.TotalSeconds;
            double allowance = 6 * Math.Sqrt(expectedEvents) + 30;

            Assert.That(schedule, Is.EqualTo(repeated), scenario.ToString());
            Assert.That(schedule.Count, Is.InRange(expectedEvents - allowance, expectedEvents + allowance), scenario.ToString());
            Assert.That(schedule.All(arrival => arrival.Due >= TimeSpan.Zero && arrival.Due < PriceSimulation.Duration), Is.True, scenario.ToString());
            Assert.That(schedule.All(arrival => arrival.Row >= 0 && arrival.Row < expectedRows && arrival.Column is >= 0 and < PriceSimulation.PriceColumns), Is.True, scenario.ToString());
            Assert.That(schedule.Zip(schedule.Skip(1), (left, right) => left.Due <= right.Due).All(ordered => ordered), Is.True, scenario.ToString());
        }
    }

    [Test]
    public void Burst_schedule_adds_exactly_twenty_four_bounded_arrivals_to_the_rate_24_stream()
    {
        List<PriceArrival> baseline = PriceSimulation.CreateSchedule(DashboardCase.Rate24).ToList();
        List<PriceArrival> burst = PriceSimulation.CreateSchedule(DashboardCase.Burst).ToList();

        foreach (PriceArrival arrival in baseline) Assert.That(burst.Remove(arrival), Is.True);
        Assert.That(burst, Has.Count.EqualTo(24));
        Assert.That(burst.All(arrival => arrival.Due >= TimeSpan.FromSeconds(15) && arrival.Due <= TimeSpan.FromMilliseconds(15150)), Is.True);
        Assert.That(burst.All(arrival => arrival.Row is >= 0 and < 64 && arrival.Column is >= 0 and < 3), Is.True);
    }

    [TestCase(0, 0, 0)]
    [TestCase(71, 23, 2)]
    [TestCase(72, 0, 0)]
    [TestCase(144, 0, 0)]
    public void Quiet_arrival_coordinates_wrap_over_the_24_by_3_grid(int index, int row, int column)
    {
        PriceArrival arrival = PriceSimulation.QuietArrival(index);
        Assert.That((arrival.Row, arrival.Column, arrival.Due), Is.EqualTo((row, column, TimeSpan.Zero)));
        Assert.That(arrival.Cents, Is.GreaterThanOrEqualTo(100));
    }

    [Test]
    public void Price_table_applies_cell_updates_and_flash_style_without_opening_a_window()
    {
        var table = new PriceTable();
        try
        {
            table.SetRows([["AAA", "£1.01", "£2.02", "£3.03"]]);
            table.SetPrice(0, 1, "£99.99");
            Label cell = Descendants(table.Root).OfType<Label>().Single(label => label.Text == "£99.99");
            RgbaColor tint = new(34, 139, 84, 88);

            table.SetPriceFlash(0, 1, tint);
            Assert.That(cell.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? background), Is.True);
            Assert.That(background, Is.EqualTo(tint));
            table.SetPriceFlash(0, 1, null);
            Assert.That(cell.LocalStyle.TryGet(StyleProperties.BackgroundColor, out background), Is.True);
            Assert.That(background, Is.Null);
        }
        finally { table.Root.Dispose(); }
    }

    [Test]
    public void Price_format_is_fixed_to_gbp_with_two_fractional_digits()
    {
        Assert.That(PriceSimulation.FormatPrice(12345), Is.EqualTo("£123.45"));
        Assert.That(PriceSimulation.FormatPrice(100), Is.EqualTo("£1.00"));
    }

    private static IEnumerable<UiNode> Descendants(UiNode root)
    {
        yield return root;
        foreach (UiNode child in root.Children)
            foreach (UiNode descendant in Descendants(child)) yield return descendant;
    }
}
