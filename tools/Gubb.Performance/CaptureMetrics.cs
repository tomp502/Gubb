using System.Diagnostics;
using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;

sealed record MetricReport(string Name, string Unit, double? Value, int Samples, string Aggregation, string Status,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    double? ObservedSeconds = null);
sealed record GubbPhaseReport(string Phase, int Count, double TotalSeconds, double MaximumSeconds, int MaximumDepth, bool NestedTotalsAreAdditive);
sealed record GubbStyleReport(int Count, double TotalSeconds, double DiscoverySeconds, double MatchingSeconds,
    double ResolvePublishSeconds, double SnapshotProofSeconds);
sealed record GubbWorkReport(string Status, int PhaseEvents, int StylePassEvents, GubbPhaseReport[] Phases,
    GubbStyleReport Style, string[] Notes);

sealed class CaptureMetrics
{
    private static readonly string[] UsefulCounters =
    [
        "cpu-usage", "working-set", "gc-heap-size", "alloc-rate", "gen-0-gc-count", "gen-1-gc-count",
        "gen-2-gc-count", "threadpool-thread-count", "threadpool-queue-length"
    ];
    private static readonly string[] SampleSummaryCounters = ["cpu-usage", "working-set", "gc-heap-size"];

    private readonly object _gate = new();
    private readonly Dictionary<string, CounterValue> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PhaseValue> _phases = new(StringComparer.Ordinal);
    private int _phaseEvents;
    private int _styleEvents;
    private readonly double[] _styleStageTotals = new double[4];
    private double _styleTotalSeconds;

    internal void Accept(TraceEvent traceEvent)
    {
        try
        {
            if (traceEvent.ProviderName == "System.Runtime" && traceEvent.EventName.Contains("EventCounters", StringComparison.Ordinal))
                ReadCounter(traceEvent);
            if (traceEvent.ProviderName == "Gubb-BenchmarkWorkTrace")
                ReadGubbEvent(traceEvent);
        }
        catch
        {
            // Keep draining if a provider payload differs from the versions understood here.
        }
    }

    private void ReadCounter(TraceEvent traceEvent)
    {
        AcceptCounterPayload(traceEvent.PayloadValue(0));
    }

    internal void AcceptCounterPayload(object? eventPayload)
    {
        if (!TryGetCounterPayload(eventPayload, out IDictionary<string, object> payload) ||
            !payload.TryGetValue("Name", out object? nameValue))
            return;

        string name = Convert.ToString(nameValue, CultureInfo.InvariantCulture) ?? string.Empty;
        if (name.Length == 0)
            return;

        string unit = payload.TryGetValue("DisplayUnits", out object? unitValue)
            ? Convert.ToString(unitValue, CultureInfo.InvariantCulture) ?? "unspecified"
            : "unspecified";
        string counterType = payload.TryGetValue("CounterType", out object? typeValue)
            ? Convert.ToString(typeValue, CultureInfo.InvariantCulture) ?? "unknown"
            : "unknown";
        bool hasIncrement = payload.TryGetValue("Increment", out object? increment);
        bool isAllocationIncrement = name == "alloc-rate" &&
            counterType.Equals("Sum", StringComparison.OrdinalIgnoreCase) && hasIncrement;
        object? numericValue = isAllocationIncrement ? increment :
            payload.TryGetValue("Mean", out object? mean) ? mean :
            hasIncrement ? increment :
            payload.TryGetValue("Count", out object? count) ? count : null;
        if (numericValue is null || !double.TryParse(Convert.ToString(numericValue, CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            return;

        lock (_gate)
        {
            _counters.TryGetValue(name, out CounterValue? prior);
            double total = (prior?.Total ?? 0) + value;
            double samplePeak = prior is null ? value : Math.Max(prior.SamplePeak, value);
            double? observedSeconds = name == "alloc-rate"
                ? AddObservedSeconds(prior?.ObservedSeconds, prior is not null, isAllocationIncrement, payload)
                : null;
            _counters[name] = new CounterValue(unit, counterType, value, total, samplePeak,
                (prior?.Samples ?? 0) + 1, observedSeconds);
        }
    }

    private static bool TryGetCounterPayload(object? eventPayload, out IDictionary<string, object> payload)
    {
        payload = null!;
        if (eventPayload is not IDictionary<string, object> outerPayload)
            return false;

        if (outerPayload.TryGetValue("Payload", out object? nestedPayload) &&
            nestedPayload is IDictionary<string, object> nested)
        {
            payload = nested;
            return true;
        }

        if (outerPayload.ContainsKey("Name"))
        {
            payload = outerPayload;
            return true;
        }

        return false;
    }

    private static double? AddObservedSeconds(double? priorSeconds, bool hasPrior, bool isAllocationIncrement,
        IDictionary<string, object> payload)
    {
        if (hasPrior && priorSeconds is null)
            return null;

        if (!isAllocationIncrement)
            return null;

        if (!payload.TryGetValue("IntervalSec", out object? intervalValue))
            return null;

        if (!double.TryParse(Convert.ToString(intervalValue, CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double intervalSeconds))
            return null;

        if (!double.IsFinite(intervalSeconds) || intervalSeconds <= 0)
            return null;

        if (priorSeconds is null)
            return intervalSeconds;

        double totalSeconds = priorSeconds.Value + intervalSeconds;
        return double.IsFinite(totalSeconds) ? totalSeconds : null;
    }

    private void ReadGubbEvent(TraceEvent traceEvent)
    {
        lock (_gate)
        {
            if ((int)traceEvent.ID == 1 && traceEvent.PayloadNames.Length >= 5)
            {
                string phase = Convert.ToString(traceEvent.PayloadValue(1), CultureInfo.InvariantCulture) ?? "unknown";
                long durationTicks = Convert.ToInt64(traceEvent.PayloadValue(3), CultureInfo.InvariantCulture);
                int depth = Convert.ToInt32(traceEvent.PayloadValue(4), CultureInfo.InvariantCulture);
                _phaseEvents++;
                _phases.TryGetValue(phase, out PhaseValue? prior);
                double seconds = durationTicks / (double)Stopwatch.Frequency;
                _phases[phase] = new PhaseValue((prior?.Count ?? 0) + 1, (prior?.TotalSeconds ?? 0) + seconds,
                    Math.Max(prior?.MaximumSeconds ?? 0, seconds), Math.Max(prior?.MaximumDepth ?? 0, depth));
            }
            else if ((int)traceEvent.ID == 2 && traceEvent.PayloadNames.Length >= 9)
            {
                _styleEvents++;
                _styleTotalSeconds += TicksToSeconds(traceEvent.PayloadValue(2));
                _styleStageTotals[0] += TicksToSeconds(traceEvent.PayloadValue(3));
                _styleStageTotals[1] += TicksToSeconds(traceEvent.PayloadValue(4));
                _styleStageTotals[2] += TicksToSeconds(traceEvent.PayloadValue(5));
                _styleStageTotals[3] += TicksToSeconds(traceEvent.PayloadValue(6));
            }
        }
    }

    internal MetricReport[] Snapshot()
    {
        lock (_gate)
        {
            var reports = new List<MetricReport>();
            foreach (string name in UsefulCounters)
            {
                if (!_counters.TryGetValue(name, out CounterValue? value))
                {
                    reports.Add(new MetricReport(name, ExpectedUnit(name), null, 0, "none", "unavailable"));
                    if (SampleSummaryCounters.Contains(name, StringComparer.Ordinal))
                    {
                        reports.Add(new MetricReport(name + "-average", ExpectedUnit(name), null, 0, "none", "unavailable"));
                        reports.Add(new MetricReport(name + "-peak", ExpectedUnit(name), null, 0, "none", "unavailable"));
                    }
                    continue;
                }

                bool sum = value.CounterType.Equals("Sum", StringComparison.OrdinalIgnoreCase);
                double reportedValue = sum ? value.Total : value.Latest;
                string unit = string.IsNullOrWhiteSpace(value.Unit) ? ExpectedUnit(name) : value.Unit;
                string aggregation = sum ? "sum of EventCounter increments" : "latest sample";
                reports.Add(new MetricReport(name, unit, reportedValue, value.Samples, aggregation, "available",
                    name == "alloc-rate" ? value.ObservedSeconds : null));

                if (SampleSummaryCounters.Contains(name, StringComparer.Ordinal))
                {
                    reports.Add(new MetricReport(name + "-average", unit, value.Total / value.Samples,
                        value.Samples, "arithmetic sample average", "available"));
                    reports.Add(new MetricReport(name + "-peak", unit, value.SamplePeak,
                        value.Samples, "sampled peak", "available"));
                }
            }

            return reports.ToArray();
        }
    }

    internal GubbWorkReport SnapshotGubb()
    {
        lock (_gate)
        {
            GubbPhaseReport[] phases = _phases.OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => new GubbPhaseReport(item.Key, item.Value.Count, item.Value.TotalSeconds,
                    item.Value.MaximumSeconds, item.Value.MaximumDepth, false)).ToArray();
            string status = _phaseEvents == 0 && _styleEvents == 0 ? "unavailable" : "available";
            var style = new GubbStyleReport(_styleEvents, _styleTotalSeconds, _styleStageTotals[0],
                _styleStageTotals[1], _styleStageTotals[2], _styleStageTotals[3]);
            return new GubbWorkReport(status, _phaseEvents, _styleEvents, phases, style,
                ["Phase scopes can nest; phase totals overlap and are not additive.", "Event loss can make counts and timings incomplete."]);
        }
    }

    private static double TicksToSeconds(object? value) =>
        Convert.ToInt64(value, CultureInfo.InvariantCulture) / (double)Stopwatch.Frequency;

    private static string ExpectedUnit(string name) => name switch
    {
        "cpu-usage" => "%",
        "working-set" or "gc-heap-size" => "MB",
        "alloc-rate" => "B/sec",
        "gen-0-gc-count" or "gen-1-gc-count" or "gen-2-gc-count" => "count",
        "threadpool-thread-count" or "threadpool-queue-length" => "count",
        _ => "unspecified"
    };

    private sealed record CounterValue(string Unit, string CounterType, double Latest, double Total,
        double SamplePeak, int Samples, double? ObservedSeconds);
    private sealed record PhaseValue(int Count, double TotalSeconds, double MaximumSeconds, int MaximumDepth);
}
