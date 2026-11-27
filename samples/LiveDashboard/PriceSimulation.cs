using System.Diagnostics;
using System.Globalization;

namespace Gubb.LiveDashboard;

internal enum DashboardCase { FirstRun, Rate24, Rate96, Rate384, Burst }
internal enum BenchmarkUpdateMode { PostPerUpdate, BoundedInbox }

internal readonly record struct PriceArrival(TimeSpan Due, int Row, int Column, int Cents);

internal static class PriceSimulation
{
    internal const int Seed = 530_2026;
    internal const int PriceColumns = 3;
    internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);
    internal static readonly string[] Symbols =
    [
        "AAPL", "MSFT", "NVDA", "AMZN", "GOOGL", "META", "BRK.B", "LLY",
        "AVGO", "JPM", "V", "XOM", "TSLA", "UNH", "WMT", "MA", "COST", "PG",
        "JNJ", "HD", "ORCL", "ABBV", "BAC", "KO", "NFLX", "CRM", "CVX", "MRK",
        "AMD", "PEP", "ACN", "TMO", "LIN", "MCD", "CSCO", "ABT", "QCOM", "WFC",
        "DHR", "ADBE", "TXN", "INTU", "AMGN", "PM", "IBM", "CAT", "GE", "NOW",
        "GS", "ISRG", "UBER", "DIS", "LOW", "SPGI", "RTX", "NEE", "AXP", "T",
        "PFE", "BKNG", "HON", "BLK", "AMAT", "SYK"
    ];

    internal static IReadOnlyList<IReadOnlyList<string>> CreateRows(int count)
    {
        var rows = new IReadOnlyList<string>[count];
        for (int row = 0; row < count; row++)
        {
            rows[row] =
            [
                Symbols[row],
                FormatPrice(InitialCents(row, 0)),
                FormatPrice(InitialCents(row, 1)),
                FormatPrice(InitialCents(row, 2))
            ];
        }
        return rows;
    }

    internal static int InitialCents(int row, int column) => 5_000 + row * 7_319 + column * 1_733;

    internal static IReadOnlyList<PriceArrival> CreateSchedule(DashboardCase scenario)
    {
        int rowCount = RowCount(scenario);
        double aggregateRate = RequestedRate(scenario);
        double perCellRate = aggregateRate / (rowCount * PriceColumns);
        var arrivals = new List<(long DueTicks, int Row, int Column, int Cents, int Order)>();
        int order = 0;
        DashboardCase streamCase = scenario == DashboardCase.Burst ? DashboardCase.Rate24 : scenario;

        for (int row = 0; row < rowCount; row++)
        for (int column = 0; column < PriceColumns; column++)
        {
            var random = new Random(unchecked(Seed + (int)streamCase * 104_729 + row * 7_919 + column * 97_409));
            double elapsedSeconds = 0;
            int cents = InitialCents(row, column);
            while (true)
            {
                elapsedSeconds += -Math.Log(1 - random.NextDouble()) / perCellRate;
                if (elapsedSeconds >= Duration.TotalSeconds) break;
                cents = Math.Max(100, cents + random.Next(-85, 86));
                arrivals.Add(((long)(elapsedSeconds * TimeSpan.TicksPerSecond), row, column, cents, order++));
            }
        }

        if (scenario == DashboardCase.Burst)
        {
            var burstRandom = new Random(unchecked(Seed + 991_027));
            for (int i = 0; i < 24; i++)
            {
                int row = burstRandom.Next(rowCount);
                int column = burstRandom.Next(PriceColumns);
                int cents = InitialCents(row, column) + burstRandom.Next(-600, 601);
                long offsetTicks = (long)(TimeSpan.FromMilliseconds(150).Ticks * i / 23d);
                arrivals.Add((Duration.Ticks / 2 + offsetTicks, row, column, Math.Max(100, cents), order++));
            }
        }

        arrivals.Sort(static (left, right) =>
        {
            int due = left.DueTicks.CompareTo(right.DueTicks);
            return due != 0 ? due : left.Order.CompareTo(right.Order);
        });
        return arrivals.Select(arrival => new PriceArrival(
            TimeSpan.FromTicks(arrival.DueTicks), arrival.Row, arrival.Column, arrival.Cents)).ToArray();
    }

    internal static int RowCount(DashboardCase scenario) => scenario == DashboardCase.FirstRun ? 24 : 64;

    internal static int RequestedRate(DashboardCase scenario) => scenario switch
    {
        DashboardCase.FirstRun => 8,
        DashboardCase.Rate24 or DashboardCase.Burst => 24,
        DashboardCase.Rate96 => 96,
        DashboardCase.Rate384 => 384,
        _ => throw new ArgumentOutOfRangeException(nameof(scenario))
    };

    internal static string FormatPrice(int cents) =>
        (cents / 100d).ToString("C2", CultureInfo.GetCultureInfo("en-GB"));

    internal static TimeSpan WaitUntil(long startTimestamp, TimeSpan due)
    {
        TimeSpan remaining = due - Stopwatch.GetElapsedTime(startTimestamp);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal static PriceArrival QuietArrival(int index)
    {
        const int rowCount = 24;
        int cell = index % (rowCount * PriceColumns);
        int row = cell / PriceColumns;
        int column = cell % PriceColumns;
        int step = index / (rowCount * PriceColumns) + 1;
        int direction = ((index * 17 + column * 13) & 1) == 0 ? 1 : -1;
        int cents = Math.Max(100, InitialCents(row, column) + direction * (step % 37 + 1) * 3);
        return new PriceArrival(TimeSpan.Zero, row, column, cents);
    }
}
