using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

internal static partial class PerformanceResults
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static async Task<int> RunCommandAsync(string command, string[] args)
    {
        try
        {
            return command switch
            {
                "benchmark" => await PerformanceBenchmark.RunAsync(args),
                "report" => await WriteSavedReportAsync(args, compare: false),
                "compare" => await WriteSavedReportAsync(args, compare: true),
                _ => UsageError("Expected benchmark, report or compare.")
            };
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Performance command failed: {exception.Message}");
            return 1;
        }
    }

    private static async Task<int> WriteSavedReportAsync(string[] args, bool compare)
    {
        int inputCount = compare ? 2 : 1;
        if (args.Length != inputCount + 2 || args[inputCount] != "--output")
            return UsageError(compare ? "Usage: compare <before.json> <after.json> --output <new-dir>" : "Usage: report <result.json|file.nettrace> --output <new-dir>");

        string[] inputPaths = args.Take(inputCount).Select(Path.GetFullPath).ToArray();
        string output = Path.GetFullPath(args[inputCount + 1]);
        if (Directory.Exists(output) || File.Exists(output)) return UsageError("The output directory must be new.");
        foreach (string path in inputPaths)
            if (!File.Exists(path)) return UsageError($"Saved result does not exist: {path}");

        bool allocationTrace = !compare && Path.GetExtension(inputPaths[0]).Equals(".nettrace", StringComparison.OrdinalIgnoreCase);
        object summary;
        if (allocationTrace)
            summary = AllocationTraceReport.Read(inputPaths[0]);
        else
        {
            SavedResult[] results = inputPaths.Select(ReadSavedResult).ToArray();
            summary = compare ? Compare(results[0], results[1]) : results[0].WithRunSummaries();
        }
        string heading = compare ? "Gubb performance comparison" : "Gubb performance report";
        Directory.CreateDirectory(output);
        string jsonPath = Path.Combine(output, "summary.json");
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(summary, JsonOptions));
        await File.WriteAllTextAsync(Path.Combine(output, "index.html"), MakeHtml(heading, summary));
        Console.WriteLine($"Wrote {jsonPath}");
        Console.WriteLine($"Wrote {Path.Combine(output, "index.html")}");
        return 0;
    }

    private static SavedResult ReadSavedResult(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        string kind = String(root, "kind") ?? "capture";
        string? caseName = String(root, "caseName");
        JsonElement build = Get(root, "Build");
        if (Get(root, "Operations").ValueKind == JsonValueKind.Array)
        {
            if (build.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Framework batch result is missing its Build facts.");
            var operations = new List<SavedOperation>();
            foreach (JsonElement operation in Get(root, "Operations").EnumerateArray())
            {
                string name = String(operation, "Name") ?? "unknown";
                string description = String(operation, "Description") ?? "";
                var batches = new List<SavedBatch>();
                foreach (JsonElement batch in Array(operation, "Batches"))
                    batches.Add(new SavedBatch(Integer(batch, "Repeat"), Integer(batch, "AppliedWork"),
                        Number(batch, "ElapsedMilliseconds"), Number(batch, "ThreadAllocatedBytes"),
                        Number(batch, "ThreadAllocatedBytesPerOperation"), String(batch, "Result")));
                operations.Add(new SavedOperation(name, description, batches));
            }
            return new SavedResult(DisplayName(path), "framework-batches", caseName,
                new SavedEnvironment(String(build, "MachineName"), String(build, "OperatingSystem"),
                    String(build, "RuntimeVersion"), String(build, "ProcessArchitecture"), null, null, null, null, null),
                Number(root, "Count"), Number(root, "Warmup"), Number(root, "Repeats"), [], operations,
                new SavedMetadata(new { build = build.Clone(), count = Number(root, "Count"), warmup = Number(root, "Warmup"), repeats = Number(root, "Repeats") }, null, null, null, [], String(build, "Configuration"), Number(build, "ProcessorCount"), String(build, "HarnessAssemblySha256"), String(build, "GubbAssemblySha256"), String(build, "StartedUtc") ?? String(root, "CreatedAtUtc")));
        }

        if (kind == "gubb-performance-benchmark")
        {
            if (Integer(root, "schemaVersion") != 1) throw new InvalidDataException("Unsupported benchmark manifest schema version.");
            var runs = new List<SavedRun>();
            foreach (JsonElement run in Array(root, "runs"))
            {
                JsonElement capture = Get(run, "capture");
                JsonElement receipt = Get(run, "receipt");
                SavedRun savedRun = ReadCapture(capture, String(run, "phase"), Integer(run, "repetition"),
                    String(run, "status"), String(run, "failure"), receipt,
                    String(run, "appSha256"), String(root, "caseName"), Bool(root, "detailed"));
                runs.Add(savedRun with { Binaries = Array(run, "binaries").Select(binary => new SavedBinary(String(binary, "name") ?? "unknown", String(binary, "sha256"))).ToArray() });
            }
            JsonElement machine = Get(root, "machine");
            JsonElement firstCapture = Array(root, "runs").FirstOrDefault() is JsonElement firstRun ? Get(firstRun, "capture") : default;
            SavedEnvironment captureEnvironment = firstCapture.ValueKind == JsonValueKind.Object
                ? ReadEnvironment(firstCapture) : new SavedEnvironment(null, null, null, null, null, null, null, null, null);
            return new SavedResult(DisplayName(path), kind, caseName,
                new SavedEnvironment(String(machine, "name"), String(machine, "os") ?? captureEnvironment.Os, String(machine, "runtime") ?? captureEnvironment.Runtime,
                    captureEnvironment.Architecture, BooleanText(root, "detailed"), captureEnvironment.Diagnostics, captureEnvironment.TraceEvent, null, null), null, null, null, runs, [],
                new SavedMetadata(new { machine = machine.Clone(), appSha256 = String(root, "appSha256"), runnerSha256 = String(root, "runnerSha256") },
                    String(root, "app"), String(root, "runner"), String(root, "runnerSha256"), Array(root, "arguments").Select(item => item.GetString() ?? "").ToArray(), null, null, null, null, String(root, "createdAtUtc")));
        }

        if (Get(root, "SchemaVersion").ValueKind != JsonValueKind.Number ||
            (Get(root, "Complete").ValueKind == JsonValueKind.Undefined && Get(root, "Metrics").ValueKind != JsonValueKind.Array))
            throw new InvalidDataException("Input is not a supported Gubb performance capture or framework batch result.");

        return new SavedResult(DisplayName(path), kind,
            String(Get(root, "Journey"), "Case"), ReadEnvironment(root),
            null, null, null, [ReadCapture(root, "saved", 1, null, null, default, null, null)], [],
            new SavedMetadata(new { target = CloneOptional(Get(root, "Target")), settings = CloneOptional(Get(root, "Settings")), tool = CloneOptional(Get(root, "Tool")), gubbWork = CloneOptional(Get(root, "GubbWork")) }, null, null, null, [], null, null, null, null, String(root, "StartedAtUtc")));
    }

    private static SavedRun ReadCapture(JsonElement capture, string? phase, int? repetition, string? status,
        string? failure, JsonElement receipt, string? appHash, string? caseName, bool? requestedDetailed = null)
    {
        string? functionalSignature = FunctionalSignature(receipt, out bool hasMeasurementBoundaries,
            out bool receiptFailed, out bool wheelParametersMissing);
        if (capture.ValueKind != JsonValueKind.Object)
        {
            return new SavedRun(phase ?? "saved", repetition, status ?? "incomplete", failure ?? "capture unavailable",
                caseName, null, null, null, null, null, appHash, functionalSignature, [], [], null)
            {
                MeasurementBoundaries = hasMeasurementBoundaries,
                ReceiptFailed = receiptFailed,
                WheelParametersMissing = wheelParametersMissing,
                RequestedDetailed = requestedDetailed
            };
        }

        var metrics = new List<SavedMetric>();
        foreach (JsonElement metric in Array(capture, "Metrics"))
        {
            string name = String(metric, "Name") ?? "unknown";
            double? observedSeconds = Number(metric, "ObservedSeconds");
            string? aggregation = String(metric, "Aggregation");
            bool isIncrementTotal = aggregation?.Equals(CaptureMetrics.SumIncrementAggregation, StringComparison.OrdinalIgnoreCase) == true;
            string? unit = String(metric, "Unit");
            if (name == "alloc-rate" && isIncrementTotal && unit == "B/sec")
                unit = "B";
            metrics.Add(new SavedMetric(name, Number(metric, "Value"),
                unit, Number(metric, "Samples"), aggregation, String(metric, "Status"),
                isIncrementTotal ? observedSeconds : null,
                isIncrementTotal ? SummariseCoverage([observedSeconds]).Description : null));
        }
        JsonElement journey = Get(capture, "Journey");
        JsonElement window = Get(journey, "Window");
        JsonElement frame = Get(journey, "FrameCapture");
        string? captureStatus = Bool(capture, "Complete") is bool complete
            ? complete ? "complete" : "incomplete"
            : null;
        string? journeyStatus = String(journey, "Status");
        bool statusConflict = status is "complete" or "incomplete" &&
            (KnownDifferent(status, captureStatus) || KnownDifferent(status, journeyStatus));
        statusConflict |= KnownDifferent(captureStatus, journeyStatus);
        bool detailedConflict = KnownDifferent(requestedDetailed, Bool(Get(capture, "Settings"), "Detailed"));
        string effectiveStatus = status ?? captureStatus ?? "incomplete";
        if ((statusConflict || detailedConflict) && (effectiveStatus is "complete" or "incomplete"))
            effectiveStatus = "incomplete";
        bool effectiveCaptureComplete = Bool(capture, "Complete") == true && effectiveStatus == "complete";
        metrics.AddRange(ReadFrameMetrics(frame, effectiveCaptureComplete));
        JsonElement work = Get(capture, "GubbWork");
        var phases = new List<SavedPhase>();
        foreach (JsonElement item in Array(work, "Phases"))
            phases.Add(new SavedPhase(String(item, "Phase") ?? "unknown", Number(item, "Count"),
                Number(item, "TotalSeconds"), Number(item, "MaximumSeconds"), Number(item, "MaximumDepth")));
        foreach (SavedPhase phaseValue in phases)
        {
            string prefix = "gubb-phase:" + phaseValue.Name + ":";
            metrics.Add(new SavedMetric(prefix + "count", phaseValue.Count, "count", phaseValue.Count, "phase event count", "available"));
            metrics.Add(new SavedMetric(prefix + "total", phaseValue.TotalSeconds, "s", phaseValue.Count, "overlapping phase total", "available"));
            metrics.Add(new SavedMetric(prefix + "maximum", phaseValue.MaximumSeconds, "s", phaseValue.Count, "maximum phase duration", "available"));
        }
        double? duration = Number(capture, "ActualDurationSeconds");
        metrics.Add(new SavedMetric("capture-duration", duration, "s", 1, "capture elapsed", duration is null ? "unavailable" : "available"));
        double? journeyDuration = Number(journey, "DurationSeconds");
        if (journey.ValueKind == JsonValueKind.Object)
            metrics.Add(new SavedMetric("journey-duration", journeyDuration, "s", journeyDuration is null ? 0 : 1,
                "monotonic elapsed", journeyDuration is null ? "unavailable" : "available"));
        SavedEnvironment environment = ReadEnvironment(capture);
        string? effectiveFailure = failure ?? String(capture, "IncompleteReason");
        if ((statusConflict || detailedConflict) && effectiveFailure is null)
            effectiveFailure = statusConflict ? "Run and capture status fields conflict." : "Requested and actual detailed capture settings conflict.";
        return new SavedRun(phase ?? "saved", repetition,
            effectiveStatus,
            effectiveFailure, String(journey, "Case") ?? caseName,
            String(window, "host"), String(window, "renderer"), Number(window, "scale"),
            Number(window, "contentWidth"), Number(window, "contentHeight"), appHash,
            functionalSignature, metrics, phases, frame.ValueKind == JsonValueKind.Object ? frame.Clone() : null,
            Number(capture, "ActualDurationSeconds"), Bool(Get(capture, "Settings"), "Detailed"),
            String(work, "Status"), Number(work, "PhaseEvents"), Number(work, "StylePassEvents"),
            String(Get(capture, "Target"), "Name"), Number(capture, "RequestedDurationSeconds"), null,
            String(frame, "owner"), String(Get(capture, "Settings"), "CaptureMode"),
            Number(window, "pixelWidth"), Number(window, "pixelHeight"),
            WorkloadFacts: WorkloadFacts(journey), MeasurementBoundaries: hasMeasurementBoundaries,
            ReceiptFailed: receiptFailed, WheelParametersMissing: wheelParametersMissing,
            RequestedDetailed: requestedDetailed) with
        {
            JourneyDurationSeconds = journeyDuration
        };
    }

    private static SavedEnvironment ReadEnvironment(JsonElement root)
    {
        JsonElement environment = Get(root, "Environment");
        JsonElement settings = Get(root, "Settings");
        JsonElement tool = Get(root, "Tool");
        return new SavedEnvironment(null, String(environment, "OperatingSystem"),
            String(environment, "CollectorRuntime"), String(environment, "CollectorArchitecture"),
            BooleanText(settings, "Detailed"), String(tool, "DiagnosticsClientAssemblyVersion"),
            String(tool, "TraceEventAssemblyVersion"), null, null);
    }

    private static SavedMetric[] ReadFrameMetrics(JsonElement frame, bool captureComplete)
    {
        JsonElement summary = Get(frame, "summary");
        bool complete = String(frame, "status") == "complete" && summary.ValueKind == JsonValueKind.Object;
        var result = new List<SavedMetric>();
        long? processAllocatedBytes = complete && captureComplete ? NonnegativeInteger(frame, "processAllocatedBytes") : null;
        result.Add(new SavedMetric("frame-process-allocated-bytes", processAllocatedBytes,
            "B", processAllocatedBytes is null ? null : 1, "process total, capture interval estimate",
            processAllocatedBytes is null ? "unavailable" : "available"));
        double? elapsedSeconds = complete ? ParseElapsedSeconds(summary) : null;
        result.Add(new SavedMetric("frame-capture-elapsed", elapsedSeconds, "s", elapsedSeconds is null ? null : 1,
            "complete frame capture elapsed", elapsedSeconds is null ? "unavailable" : "available"));
        Add("frame-successful-host-draws", complete ? Number(summary, "SuccessfulHostDraws") : null, "count", 1);
        Add("frame-host-draw-retries", complete ? Number(summary, "HostDrawRetries") : null, "count", 1);
        AddStatistic("frame-paint-to-draw-start-p95", "PaintToDrawStart", "P95Milliseconds");
        AddStatistic("frame-paint-to-draw-start-maximum", "PaintToDrawStart", "MaximumMilliseconds");
        AddStatistic("frame-draw-duration-p95", "DrawDuration", "P95Milliseconds");
        AddStatistic("frame-draw-duration-maximum", "DrawDuration", "MaximumMilliseconds");
        AddStatistic("frame-draw-gap-p95", "SuccessfulDrawGap", "P95Milliseconds");
        AddStatistic("frame-draw-gap-maximum", "SuccessfulDrawGap", "MaximumMilliseconds");
        JsonElement gap = Get(summary, "SuccessfulDrawGap");
        Add("frame-draw-gap-samples", complete ? Number(gap, "RecordedSamples") : null, "count", Number(gap, "RecordedSamples"));
        Add("frame-draw-gap-omitted-samples", complete ? Number(gap, "OmittedSamples") : null, "count", Number(gap, "OmittedSamples"));
        bool rendererAvailable = complete && Bool(summary, "RendererMetricsAvailable") == true;
        double? rendererDraws = Number(summary, "RendererMetricsDraws");
        bool hasRendererSamples = rendererAvailable && rendererDraws > 0;
        Add("frame-renderer-metric-draws", rendererAvailable ? rendererDraws : null, "count", rendererDraws);
        Add("frame-draw-commands", hasRendererSamples ? Number(summary, "DrawCommandsTotal") : null, "count", rendererDraws);
        Add("frame-prepared-glyph-quads", hasRendererSamples ? Number(summary, "PreparedGlyphQuadsTotal") : null, "count", rendererDraws);
        AddStatistic("frame-renderer-recording-p95", "RendererRecordingTime", "P95Milliseconds");
        AddStatistic("frame-renderer-recording-maximum", "RendererRecordingTime", "MaximumMilliseconds");
        string? recordingTotal = String(summary, "RendererRecordingTimeTotal");
        double? recordingMilliseconds = TimeSpan.TryParse(recordingTotal, System.Globalization.CultureInfo.InvariantCulture, out TimeSpan recordingDuration)
            ? recordingDuration.TotalMilliseconds : null;
        Add("frame-renderer-recording-total", hasRendererSamples ? recordingMilliseconds : null, "ms", rendererDraws);
        Add("frame-host-submission-duration", null, "ms", null);
        Add("frame-gpu-execution-duration", null, "ms", null);
        return result.ToArray();

        static double? ParseElapsedSeconds(JsonElement summary)
        {
            string? elapsed = String(summary, "Elapsed");
            return TimeSpan.TryParse(elapsed, CultureInfo.InvariantCulture, out TimeSpan duration) && duration >= TimeSpan.Zero
                ? duration.TotalSeconds
                : null;
        }

        void Add(string name, double? value, string unit, double? samples) =>
            result.Add(new SavedMetric(name, value, unit, samples, null, value is null ? "unavailable" : "available"));

        void AddStatistic(string name, string statisticName, string valueName)
        {
            JsonElement statistic = Get(summary, statisticName);
            double? samples = complete ? Number(statistic, "RecordedSamples") : null;
            double? value = samples > 0 ? Number(statistic, valueName) : null;
            Add(name, value, "ms", samples);
        }
    }

    private static long? NonnegativeInteger(JsonElement item, string name)
    {
        JsonElement value = Get(item, name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long result) || result < 0)
            return null;
        return result;
    }

    private static string? FunctionalSignature(JsonElement receipt, out bool hasMeasurementBoundaries,
        out bool receiptFailed, out bool wheelParametersMissing)
    {
        hasMeasurementBoundaries = false;
        receiptFailed = String(receipt, "Outcome")?.Equals("failed", StringComparison.OrdinalIgnoreCase) == true;
        wheelParametersMissing = false;
        if (receipt.ValueKind != JsonValueKind.Object || Get(receipt, "Steps").ValueKind != JsonValueKind.Array) return null;
        JsonElement[] steps = Get(receipt, "Steps").EnumerateArray().ToArray();
        receiptFailed |= steps.Any(step => String(step, "Error") is not null ||
            String(step, "Status")?.Equals("failed", StringComparison.OrdinalIgnoreCase) == true);
        int begin = System.Array.FindIndex(steps, step => ActionIs(step, "begin renderer frame capture"));
        int end = System.Array.FindIndex(steps, step => ActionIs(step, "end renderer frame capture"));
        hasMeasurementBoundaries = begin >= 0 && end > begin;
        if (hasMeasurementBoundaries)
            steps = steps[(begin + 1)..end];
        var applied = new List<object>();
        object? previousControlPoll = null;
        foreach (JsonElement step in steps)
        {
            string action = String(step, "Action") ?? "";
            string? status = String(step, "Status");
            if (action.Contains("wheel", StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(String(step, "WheelAxis")) || Integer(step, "WheelDetents") is null))
                wheelParametersMissing = true;

            if (ActionIs(step, "read main window geometry") || ActionIs(step, "read case element state"))
            {
                previousControlPoll = null;
                continue;
            }

            var stepSignature = new
            {
                action,
                phase = String(step, "Phase"),
                locator = String(step, "Locator"),
                status,
                error = String(step, "Error"),
                expected = String(step, "ExpectedText"),
                observed = ActionIs(step, "expect text") ? String(step, "ObservedText") : null,
                region = String(step, "RequestedRegionKey"),
                elementKind = String(step, "ElementKind"),
                elementScope = String(step, "ElementScope"),
                enabled = Bool(step, "ElementEnabled"),
                visible = Bool(step, "ElementVisible"),
                focused = Bool(step, "ElementFocused"),
                wheelAxis = String(step, "WheelAxis"),
                wheelDetents = Integer(step, "WheelDetents"),
                attempted = Number(step, "AttemptedInputEvents"),
                inserted = Number(step, "InsertedInputEvents")
            };
            if (IsNotReadyControlStateRetry(step))
            {
                previousControlPoll = null;
                continue;
            }

            bool controlPoll = IsSuccessfulControlStatePoll(step);
            if (controlPoll && Equals(stepSignature, previousControlPoll)) continue;
            previousControlPoll = controlPoll ? stepSignature : null;
            applied.Add(stepSignature);
        }
        return JsonSerializer.Serialize(applied);
    }


    private static bool ActionIs(JsonElement step, string action) =>
        String(step, "Action")?.Equals(action, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsNotReadyControlStateRetry(JsonElement step) =>
        ActionIs(step, "read exact control state") &&
        String(step, "Status")?.Equals("not-ready", StringComparison.OrdinalIgnoreCase) == true &&
        Number(step, "AttemptedInputEvents") == 0 && Number(step, "InsertedInputEvents") == 0;

    private static bool IsSuccessfulControlStatePoll(JsonElement step) =>
        ActionIs(step, "read exact control state") &&
        String(step, "Status")?.Equals("ok", StringComparison.OrdinalIgnoreCase) == true &&
        Number(step, "AttemptedInputEvents") == 0 && Number(step, "InsertedInputEvents") == 0;
    private static Dictionary<string, string>? WorkloadFacts(JsonElement journey)
    {
        JsonElement facts = Get(journey, "WorkloadFacts");
        if (facts.ValueKind != JsonValueKind.Object || facts.EnumerateObject().Count() == 0) return null;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in facts.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String) return null;
            result.Add(property.Name, property.Value.GetString()!);
        }
        return result;
    }

    private static SavedComparison Compare(SavedResult before, SavedResult after)
    {
        var groups = new List<SavedGroupComparison>();
        string[] provenance = ProvenanceMismatches(before, after);
        string[] warnings = ProvenanceWarnings(before, after);
        if (before.Operations.Count > 0 || after.Operations.Count > 0)
        {
            foreach (string name in before.Operations.Select(item => item.Name).Union(after.Operations.Select(item => item.Name), StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                SavedOperation? left = before.Operations.SingleOrDefault(item => item.Name == name);
                SavedOperation? right = after.Operations.SingleOrDefault(item => item.Name == name);
                var reasons = provenance.ToList();
                if (left is null || right is null) reasons.Add("operation name is missing from one result");
                else
                {
                    SavedBatch[] leftBatches = left.Batches.OrderBy(batch => batch.Repeat).ToArray();
                    SavedBatch[] rightBatches = right.Batches.OrderBy(batch => batch.Repeat).ToArray();
                    if (leftBatches.Length == 0 || rightBatches.Length == 0) reasons.Add("operation has no measured batches");
                    if (leftBatches.Concat(rightBatches).Any(batch => batch.AppliedWork is null || batch.Result is null)) reasons.Add("applied work or checked outcome is unavailable");
                    if (leftBatches.Length != before.Repeats || rightBatches.Length != after.Repeats)
                        reasons.Add("measured batch count differs from declared repeat count");
                    if (leftBatches.Where((batch, index) => batch.Repeat != index + 1).Any() ||
                        rightBatches.Where((batch, index) => batch.Repeat != index + 1).Any())
                        reasons.Add("batch repeat indexes are incomplete or out of order");
                    if (leftBatches.Any(batch => KnownDifferent(batch.AppliedWork, before.Count)) ||
                        rightBatches.Any(batch => KnownDifferent(batch.AppliedWork, after.Count)))
                        reasons.Add("applied work differs from the declared batch count");
                    foreach ((SavedBatch leftBatch, SavedBatch rightBatch) in leftBatches.Zip(rightBatches))
                    {
                        if (KnownDifferent(leftBatch.AppliedWork, rightBatch.AppliedWork)) reasons.Add("applied work counts differ");
                        if (leftBatch.Result is not null && rightBatch.Result is not null && leftBatch.Result != rightBatch.Result)
                            reasons.Add("checked outcomes differ for an overlapping batch");
                    }
                }
                SavedMetric[] beforeMetrics = left is null ? [] : FrameworkMetrics(left);
                SavedMetric[] afterMetrics = right is null ? [] : FrameworkMetrics(right);
                string[] distinctReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
                groups.Add(new SavedGroupComparison(name, "framework batches", distinctReasons.Length > 0 ? "mismatch" : warnings.Length > 0 ? "unverified" : "compared",
                    distinctReasons, distinctReasons.Length == 0 ? CompareMetrics(beforeMetrics, afterMetrics) : []));
            }
            return new SavedComparison(before.Name, after.Name, Identity(before), Identity(after), warnings, groups);
        }

        foreach (string phase in before.Runs.Select(run => run.Phase).Union(after.Runs.Select(run => run.Phase), StringComparer.Ordinal).Distinct().Order(StringComparer.Ordinal))
        {
            SavedRun[] left = before.Runs.Where(run => run.Phase == phase).OrderBy(run => run.Repetition).ToArray();
            SavedRun[] right = after.Runs.Where(run => run.Phase == phase).OrderBy(run => run.Repetition).ToArray();
            var reasons = provenance.ToList();
            if (left.Length == 0 || right.Length == 0) reasons.Add("first/repeat phase is missing from one result");
            if (left.Any(run => run.Status != "complete") || right.Any(run => run.Status != "complete")) reasons.Add("one or more captures are incomplete");
            reasons.AddRange(RunCompatibilityReasons(left.Concat(right).ToArray()));
            if (BinaryMismatchReasons(left).Length > 0 || BinaryMismatchReasons(right).Length > 0)
                reasons.Add("application binary changed within a result's repetitions");
            string[] distinctReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
            groups.Add(new SavedGroupComparison(phase, "launch repetition", distinctReasons.Length > 0 ? "mismatch" : warnings.Length > 0 ? "unverified" : "compared", distinctReasons,
                distinctReasons.Length == 0 ? CompareMetrics(left.SelectMany(run => run.Metrics).ToArray(), right.SelectMany(run => run.Metrics).ToArray()) : []));
        }
        return new SavedComparison(before.Name, after.Name, Identity(before), Identity(after), warnings, groups);
    }

    private static string[] ProvenanceMismatches(SavedResult before, SavedResult after)
    {
        var reasons = new List<string>();
        if (KnownDifferent(before.CaseName, after.CaseName)) reasons.Add("case name differs");
        if (KnownDifferent(before.Environment.Os, after.Environment.Os)) reasons.Add("operating systems differ");
        if (KnownDifferent(before.Environment.Runtime, after.Environment.Runtime)) reasons.Add("runtimes differ");
        if (KnownDifferent(before.Environment.Diagnostics, after.Environment.Diagnostics) || KnownDifferent(before.Environment.TraceEvent, after.Environment.TraceEvent)) reasons.Add("diagnostic tool versions differ");
        if (KnownDifferent(before.Environment.Architecture, after.Environment.Architecture)) reasons.Add("process architectures differ");
        if (KnownDifferent(before.Metadata.Configuration, after.Metadata.Configuration)) reasons.Add("build configurations differ");
        if (before.Kind == "gubb-performance-benchmark" && after.Kind == "gubb-performance-benchmark" && !before.Metadata.Arguments.SequenceEqual(after.Metadata.Arguments)) reasons.Add("child arguments differ");
        if (before.Kind != after.Kind) reasons.Add("saved result formats differ");
        if (KnownDifferent(before.Count, after.Count)) reasons.Add("framework batch count differs");
        if (KnownDifferent(before.Warmup, after.Warmup)) reasons.Add("framework warmup counts differ");
        if (KnownDifferent(before.Environment.Machine, after.Environment.Machine)) reasons.Add("machine differs");
        if (before.Kind == "capture" && after.Kind == "capture")
        {
            SavedRun? left = before.Runs.SingleOrDefault();
            SavedRun? right = after.Runs.SingleOrDefault();
            if (left is not null && right is not null)
            {
                bool journeyFactsMatch = KnownEqual(left.CaseName, right.CaseName) && KnownEqual(left.Host, right.Host) &&
                    KnownEqual(left.Renderer, right.Renderer) && KnownEqual(left.Scale, right.Scale) &&
                    KnownEqual(left.Width, right.Width) && KnownEqual(left.Height, right.Height);
                bool attachedFactsMatch = KnownEqual(left.TargetProcessName, right.TargetProcessName) &&
                    KnownEqual(left.RequestedDurationSeconds, right.RequestedDurationSeconds);
                if (!journeyFactsMatch && !attachedFactsMatch)
                    reasons.Add("captures lack matching journey case and geometry or attached process name and requested duration");
            }
        }
        return reasons.ToArray();
    }

    private static string[] ProvenanceWarnings(SavedResult before, SavedResult after)
    {
        var warnings = new List<string>();
        if (before.Environment.Machine is null || after.Environment.Machine is null) warnings.Add("machine identity was not recorded");
        if (before.Kind == "gubb-performance-benchmark" && after.Kind == "gubb-performance-benchmark" &&
            before.Metadata.RunnerHash is not null && after.Metadata.RunnerHash is not null && before.Metadata.RunnerHash != after.Metadata.RunnerHash)
            warnings.Add("UiPilot Runner hashes differ");
        if (before.Kind == "framework-batches" && after.Kind == "framework-batches" &&
            before.Metadata.HarnessHash is not null && after.Metadata.HarnessHash is not null && before.Metadata.HarnessHash != after.Metadata.HarnessHash)
            warnings.Add("FrameworkOperations harness hashes differ");
        if (before.Environment.Os is null || after.Environment.Os is null) warnings.Add("operating system provenance is incomplete");
        if (before.Environment.Runtime is null || after.Environment.Runtime is null) warnings.Add("runtime provenance is incomplete");
        if (!(before.Kind == "framework-batches" && after.Kind == "framework-batches") &&
            (before.Environment.Detailed is null || after.Environment.Detailed is null ||
             before.Runs.Any(run => run.Detailed is null) || after.Runs.Any(run => run.Detailed is null)))
            warnings.Add("requested or actual detailed capture setting is unknown on some inputs");
        if (!(before.Kind == "framework-batches" && after.Kind == "framework-batches") &&
            (before.Environment.Diagnostics is null || after.Environment.Diagnostics is null ||
             before.Environment.TraceEvent is null || after.Environment.TraceEvent is null))
            warnings.Add("diagnostic tool provenance is incomplete");
        if (before.Kind == "gubb-performance-benchmark" && after.Kind == "gubb-performance-benchmark" && (before.Metadata.App is null || after.Metadata.App is null)) warnings.Add("application or child argument provenance is incomplete");
        if (before.Kind != "framework-batches" && after.Kind != "framework-batches" && (before.Runs.Any(run => run.FunctionalSignature is null) || after.Runs.Any(run => run.FunctionalSignature is null))) warnings.Add("UiPilot receipt was not recorded on both sides");
        if (before.Runs.Any(run => run.Host is null || run.Renderer is null || run.Scale is null || run.Width is null || run.Height is null) ||
            after.Runs.Any(run => run.Host is null || run.Renderer is null || run.Scale is null || run.Width is null || run.Height is null)) warnings.Add("host, renderer or window geometry is incomplete");
        if (before.Runs.Any(run => run.CaptureMode is null) || after.Runs.Any(run => run.CaptureMode is null)) warnings.Add("capture mode provenance is incomplete");
        if (before.Runs.Any(run => run.Frame is not null && run.FrameOwner is null) || after.Runs.Any(run => run.Frame is not null && run.FrameOwner is null)) warnings.Add("frame capture owner was not recorded");
        if (before.Kind == "gubb-performance-benchmark" && after.Kind == "gubb-performance-benchmark" &&
            before.Runs.Concat(after.Runs).Any(run => run.FunctionalSignature is not null && !run.MeasurementBoundaries))
            warnings.Add("older UiPilot receipt has no complete renderer frame capture boundaries; recorded actions are compared, but measured work is unverified");
        if (before.Kind == "gubb-performance-benchmark" && after.Kind == "gubb-performance-benchmark")
        {
            SavedRun[] benchmarkRuns = before.Runs.Concat(after.Runs).ToArray();
            bool anyFactsRecorded = benchmarkRuns.Any(run => run.WorkloadFacts is { Count: > 0 });
            bool someFactsMissing = benchmarkRuns.Any(run => run.WorkloadFacts is null or { Count: 0 });
            bool applicationRunMissingFacts = benchmarkRuns.Any(run =>
                run.FrameOwner?.Equals("Application", StringComparison.OrdinalIgnoreCase) == true &&
                run.WorkloadFacts is null or { Count: 0 });
            bool hasUnavailableFacts = benchmarkRuns.Any(run => run.WorkloadFacts?.Values.Any(IsUnavailableFact) == true);
            if (anyFactsRecorded && someFactsMissing || applicationRunMissingFacts || hasUnavailableFacts)
                warnings.Add("journey workload facts are missing or explicitly unavailable on some runs; recorded values are compared and unresolved settings remain unverified");
            if (benchmarkRuns.Any(run => run.WheelParametersMissing))
                warnings.Add("measured UiPilot wheel actions are missing axis or detents; wheel input is unverified");
        }
        return warnings.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string[] RunCompatibilityReasons(SavedRun[] runs)
    {
        var reasons = new List<string>();
        if (HasKnownDifferences(runs.Select(run => run.CaseName))) reasons.Add("case name differs");
        if (HasKnownDifferences(runs.Select(run => run.CaptureMode))) reasons.Add("capture modes differ");
        if (HasKnownDifferences(runs.Select(run => run.EffectiveDetailed))) reasons.Add("diagnostic settings differ");
        if (HasKnownDifferences(runs.Select(run => run.FrameOwner))) reasons.Add("frame capture owner differs");
        if (HasKnownDifferences(runs.Select(run => run.Host)) || HasKnownDifferences(runs.Select(run => run.Renderer)) ||
            HasKnownDifferences(runs.Select(run => run.Scale)) || HasKnownDifferences(runs.Select(run => run.Width)) ||
            HasKnownDifferences(runs.Select(run => run.Height)) || HasKnownDifferences(runs.Select(run => run.PixelWidth)) ||
            HasKnownDifferences(runs.Select(run => run.PixelHeight))) reasons.Add("host, renderer, scale or window geometry differs");
        string[] knownWork = runs.Select(run => run.FunctionalSignature).Where(value => value is not null).Distinct(StringComparer.Ordinal).ToArray()!;
        if (knownWork.Length > 1) reasons.Add("recorded UiPilot actions or outcomes differ");
        if (runs.Any(run => run.ReceiptFailed)) reasons.Add("one or more UiPilot receipt actions failed");
        Dictionary<string, string>[] recordedFacts = runs.Where(run => run.WorkloadFacts is not null)
            .Select(run => run.WorkloadFacts!).ToArray();
        string[] differingFacts = recordedFacts.SelectMany(facts => facts.Keys).Distinct(StringComparer.Ordinal)
            .Where(key => recordedFacts.Where(facts => facts.ContainsKey(key)).Select(facts => facts[key])
                .Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Order(StringComparer.Ordinal).ToArray();
        if (differingFacts.Length > 0)
            reasons.Add("journey workload facts differ: " + string.Join(", ", differingFacts));
        string[] missingFacts = recordedFacts.Length > 1
            ? recordedFacts.SelectMany(facts => facts.Keys).Distinct(StringComparer.Ordinal)
                .Where(key => recordedFacts.Any(facts => !facts.ContainsKey(key))).Order(StringComparer.Ordinal).ToArray()
            : [];
        if (missingFacts.Length > 0)
            reasons.Add("journey workload facts are missing from a contributing run: " + string.Join(", ", missingFacts));
        return reasons.ToArray();
    }

    private static bool HasKnownDifferences(IEnumerable<string?> values) =>
        values.Where(value => value is not null).Distinct(StringComparer.Ordinal).Skip(1).Any();

    private static bool HasKnownDifferences(IEnumerable<double?> values) =>
        values.Where(value => value is not null).Distinct().Skip(1).Any();

    private static bool HasKnownDifferences(IEnumerable<bool?> values) =>
        values.Where(value => value is not null).Distinct().Skip(1).Any();

    private static bool IsUnavailableFact(string value) =>
        value.Equals("unavailable", StringComparison.OrdinalIgnoreCase);

    private static bool KnownDifferent<T>(T? before, T? after) where T : class => before is not null && after is not null && !before.Equals(after);
    private static bool KnownDifferent(bool? before, bool? after) => before is not null && after is not null && before != after;
    private static bool KnownDifferent(double? before, double? after) => before is not null && after is not null && before != after;
    private static bool KnownEqual<T>(T? before, T? after) where T : class => before is not null && after is not null && before.Equals(after);
    private static bool KnownEqual(double? before, double? after) => before is not null && after is not null && before == after;
    private static string[] BinaryMismatchReasons(SavedRun[] runs) =>
        runs.Select(run => run.AppHash).Distinct().Count() > 1 ||
        runs.Select(run => BinarySignature(run.Binaries ?? [])).Distinct(StringComparer.Ordinal).Count() > 1
            ? ["application binary changed within a result's repetitions"]
            : [];
    private static string BinarySignature(SavedBinary[] binaries) => string.Join(";", binaries.OrderBy(item => item.Name, StringComparer.Ordinal).Select(item => item.Name + "=" + item.Sha256));
    private static string DisplayName(string path)
    {
        string directory = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        string fileName = Path.GetFileName(path);
        return string.IsNullOrEmpty(directory) ? fileName : Path.Combine(directory, fileName);
    }

    private static SavedMetricDelta[] CompareMetrics(SavedMetric[] before, SavedMetric[] after)
    {
        var deltas = new List<SavedMetricDelta>();
        var names = before.Select(metric => metric.Name)
            .Union(after.Select(metric => metric.Name), StringComparer.Ordinal);

        foreach (string name in names.Order(StringComparer.Ordinal))
        {
            MetricSummary leftSummary = SummariseMetrics(before.Where(metric => metric.Name == name).ToArray());
            MetricSummary rightSummary = SummariseMetrics(after.Where(metric => metric.Name == name).ToArray());

            SavedMetric? representative = leftSummary.AvailableCount > 0 ? leftSummary.Representative :
                rightSummary.AvailableCount > 0 ? rightSummary.Representative :
                leftSummary.Representative ?? rightSummary.Representative;
            string? unit = representative?.Unit;
            string? aggregation = representative?.Aggregation;
            bool sameUnit = SemanticsMatch(leftSummary, unit, aggregation) && SemanticsMatch(rightSummary, unit, aggregation);
            double? leftMedian = sameUnit ? leftSummary.Median : null;
            double? rightMedian = sameUnit ? rightSummary.Median : null;

            bool isIncrementCounter = aggregation?.Equals(CaptureMetrics.SumIncrementAggregation, StringComparison.OrdinalIgnoreCase) == true;
            string? beforeCoverage = isIncrementCounter ? leftSummary.Coverage?.Description ?? "unknown" : null;
            string? afterCoverage = isIncrementCounter ? rightSummary.Coverage?.Description ?? "unknown" : null;
            bool sameCounterCoverage = true;
            if (isIncrementCounter)
            {
                sameCounterCoverage = leftSummary.Coverage?.UniformSeconds is > 0 &&
                    leftSummary.Coverage.UniformSeconds == rightSummary.Coverage?.UniformSeconds;
            }

            double? difference = sameCounterCoverage ? rightMedian - leftMedian : null;
            string status = !sameUnit ? "units or aggregation differ" :
                leftMedian is null || rightMedian is null ? "unavailable in one or both results" :
                !sameCounterCoverage ? "counter interval coverage is unknown or differs between runs" :
                "median of available values; compare workload and provenance";

            double? leftMinimum = sameUnit ? leftSummary.Minimum : null;
            double? leftMaximum = sameUnit ? leftSummary.Maximum : null;
            double? rightMinimum = sameUnit ? rightSummary.Minimum : null;
            double? rightMaximum = sameUnit ? rightSummary.Maximum : null;
            deltas.Add(new SavedMetricDelta(name, leftMedian, rightMedian, difference, unit,
                leftSummary.AvailableCount, rightSummary.AvailableCount, leftMinimum, leftMaximum, rightMinimum, rightMaximum,
                leftSummary.Samples, rightSummary.Samples, aggregation, status, beforeCoverage, afterCoverage));
        }
        return deltas.ToArray();
    }

    private static CoverageSummary SummariseCoverage(IEnumerable<double?> coverageValues)
    {
        double?[] observed = coverageValues.ToArray();
        if (observed.Length == 0 || observed.Any(seconds => seconds is not > 0))
            return new CoverageSummary(null, "unknown");

        double minimum = observed.Min(seconds => seconds!.Value);
        double maximum = observed.Max(seconds => seconds!.Value);
        if (minimum == maximum)
            return new CoverageSummary(minimum, $"{minimum.ToString("R", CultureInfo.InvariantCulture)} s per run");

        return new CoverageSummary(null,
            $"mixed ({minimum.ToString("R", CultureInfo.InvariantCulture)}–{maximum.ToString("R", CultureInfo.InvariantCulture)} s per run)");
    }

    private static MetricSummary SummariseMetrics(SavedMetric[] values)
    {
        SavedMetric[] available = values.Where(metric => metric.Value is not null).ToArray();
        SavedMetric? representative = available.FirstOrDefault() ?? values.FirstOrDefault();
        bool stableSemantics = representative is null || available.All(metric =>
            metric.Unit == representative.Unit && metric.Aggregation == representative.Aggregation);
        CoverageSummary? coverage = representative?.Aggregation?.Equals(
            CaptureMetrics.SumIncrementAggregation, StringComparison.OrdinalIgnoreCase) == true
            ? SummariseCoverage(values.Select(metric => metric.ObservedSeconds))
            : null;

        return new MetricSummary(representative, stableSemantics,
            stableSemantics ? Median(available.Select(metric => metric.Value!.Value)) : null,
            stableSemantics && available.Length > 0 ? available.Min(metric => metric.Value) : null,
            stableSemantics && available.Length > 0 ? available.Max(metric => metric.Value) : null,
            available.Sum(metric => metric.Samples ?? 0), available.Length, coverage);
    }

    private static bool SemanticsMatch(MetricSummary summary, string? unit, string? aggregation) =>
        summary.AvailableCount == 0 || summary.StableSemantics &&
        summary.Representative is { } representative && representative.Unit == unit && representative.Aggregation == aggregation;

    private static SavedMetric[] FrameworkMetrics(SavedOperation operation) =>
        [
            .. operation.Batches.Select(batch => new SavedMetric("elapsed-ms", batch.ElapsedMilliseconds, "ms", batch.AppliedWork, "batch elapsed time", "available")),
            .. operation.Batches.Select(batch => new SavedMetric("allocated-bytes-per-operation", batch.ThreadAllocatedBytesPerOperation, "B/op", batch.AppliedWork, "thread allocation per applied operation", "available"))
        ];

    private static SavedComparisonIdentity Identity(SavedResult result)
    {
        string? workload = result.Kind == "framework-batches"
            ? $"{string.Join("; ", result.Operations.Select(operation => operation.Name + ": " + operation.Description))}; count {result.Count?.ToString() ?? "unknown"}; warmup {result.Warmup?.ToString() ?? "unknown"}; repeats {result.Repeats?.ToString() ?? "unknown"}"
            : result.CaseName ?? result.Runs.FirstOrDefault()?.TargetProcessName;
        string? hashes = result.Kind switch
        {
            "gubb-performance-benchmark" => string.Join("; ", result.Runs.SelectMany(run => (run.Binaries ?? []).Select(binary => binary.Name + "=" + (binary.Sha256 ?? "unknown")))
                .Distinct(StringComparer.Ordinal)
                .Prepend("apphost=" + (result.Runs.FirstOrDefault()?.AppHash ?? "unknown"))),
            "framework-batches" => "harness=" + (result.Metadata.HarnessHash ?? "unknown") + "; Gubb=" + (result.Metadata.GubbHash ?? "unknown"),
            _ => "unknown"
        };
        SavedRun? run = result.Runs.FirstOrDefault();
        string? geometry = run is null ? null : $"{run.Width?.ToString() ?? "unknown"}×{run.Height?.ToString() ?? "unknown"} logical; {run.PixelWidth?.ToString() ?? "unknown"}×{run.PixelHeight?.ToString() ?? "unknown"} px; scale {run.Scale?.ToString() ?? "unknown"}";
        string? renderer = run is null ? null : run.Host is null && run.Renderer is null ? null : $"{run.Host ?? "unknown"} / {run.Renderer ?? "unknown"}";
        string? diagnostics = result.Environment.Diagnostics is null && result.Environment.TraceEvent is null
            ? null : $"DiagnosticsClient {result.Environment.Diagnostics ?? "unknown"}; TraceEvent {result.Environment.TraceEvent ?? "unknown"}";
        string? arguments = result.Metadata.Arguments.Length == 0 ? null : string.Join(" ", result.Metadata.Arguments);
        return new SavedComparisonIdentity(result.Metadata.Date, result.Metadata.App ?? run?.TargetProcessName, workload, hashes, result.Environment.Machine,
            result.Environment.Os, result.Environment.Runtime, result.Environment.Architecture, arguments, renderer, geometry, diagnostics,
            result.Environment.Detailed, EventPipeCollectionMode(result),
            FormatWorkloadFacts(result.Runs), result.Metadata.Configuration, result.Metadata.ProcessorCount, run?.FrameOwner,
            run?.Metrics.FirstOrDefault(metric => metric.Name == "frame-capture-elapsed")?.Value);
    }

    private static string? FormatWorkloadFacts(IEnumerable<SavedRun> runs)
    {
        SavedRun[] recordedRuns = runs.OrderBy(run => run.Repetition).ToArray();
        string[] names = recordedRuns.Where(run => run.WorkloadFacts is not null)
            .SelectMany(run => run.WorkloadFacts!.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
            return null;

        return string.Join("; ", names.Select(name =>
        {
            string[] values = recordedRuns.Where(run => run.WorkloadFacts?.ContainsKey(name) == true)
                .Select(run => run.WorkloadFacts![name]).Distinct(StringComparer.Ordinal).ToArray();
            if (values.Length == 1 && recordedRuns.All(run => run.WorkloadFacts?.ContainsKey(name) == true))
                return $"{name}={values[0]}";

            string changes = string.Join("; ", recordedRuns.Select(run =>
                $"run {run.Repetition}: {run.WorkloadFacts?.GetValueOrDefault(name) ?? "unavailable"}"));
            return $"{name} varies ({changes})";
        }));
    }

    private static double? Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        if (sorted.Length == 0) return null;
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }

    private static string MakeHtml(string heading, object summary)
    {
        var html = new StringBuilder("<!doctype html><meta charset=utf-8><meta name=viewport content=\"width=device-width,initial-scale=1\"><title>");
        html.Append(HtmlEncoder.Default.Encode(heading));
        html.Append("</title><style>body{font:15px system-ui;max-width:1100px;margin:2rem auto;padding:0 1rem;color:#18212b}table{border-collapse:collapse;width:100%;margin:1rem 0}td,th{border:1px solid #ccd3da;padding:.55rem;text-align:left;vertical-align:top}code{overflow-wrap:anywhere}.muted{color:#586675}</style><h1>");
        html.Append(HtmlEncoder.Default.Encode(heading));
        html.Append(summary is AllocationTraceReport.AllocationReport
            ? "</h1>"
            : "</h1><p class=muted>Missing values are unavailable, not zero. Differences are signed after minus before. First launches remain separate from later repetitions; repeated values are summarised by median. Trial count is shown separately from metric samples or applied work; the range is the minimum to maximum trial value.</p>");
        if (summary is SavedComparison comparison)
        {
            html.Append("<p>Before: <code>").Append(HtmlEncoder.Default.Encode(comparison.Before)).Append("</code>; after: <code>").Append(HtmlEncoder.Default.Encode(comparison.After)).Append("</code></p>");
            AppendComparisonIdentity(html, "Before identity", comparison.BeforeIdentity);
            AppendComparisonIdentity(html, "After identity", comparison.AfterIdentity);
            if (comparison.Warnings.Length > 0) html.Append("<p class=muted>Unverified: ").Append(HtmlEncoder.Default.Encode(string.Join("; ", comparison.Warnings))).Append("</p>");
            foreach (SavedGroupComparison group in comparison.Groups)
            {
                html.Append("<h2>").Append(HtmlEncoder.Default.Encode(group.Name)).Append(" — ").Append(HtmlEncoder.Default.Encode(group.Status)).Append("</h2>");
                if (group.Reasons.Length > 0) html.Append("<p>").Append(HtmlEncoder.Default.Encode(string.Join("; ", group.Reasons))).Append("</p>");
                html.Append("<table><thead><tr><th>Metric</th><th>Before median</th><th>After median</th><th>After − before</th><th>Before range</th><th>After range</th><th>Trials</th><th>Metric samples or operations</th><th>Aggregation</th><th>Status</th></tr></thead><tbody>");
                foreach (SavedMetricDelta delta in group.Deltas)
                {
                    html.Append("<tr>");
                    html.Append("<td>").Append(HtmlEncoder.Default.Encode(delta.Name)).Append("</td>");
                    html.Append("<td>").Append(Show(delta.Before, delta.Unit)).Append(CoverageSuffix(delta.BeforeCoverage)).Append("</td>");
                    html.Append("<td>").Append(Show(delta.After, delta.Unit)).Append(CoverageSuffix(delta.AfterCoverage)).Append("</td>");
                    html.Append("<td>").Append(Show(delta.AfterMinusBefore, delta.Unit)).Append("</td>");
                    html.Append("<td>").Append(Show(delta.BeforeMinimum, delta.Unit)).Append(" – ").Append(Show(delta.BeforeMaximum, delta.Unit)).Append("</td>");
                    html.Append("<td>").Append(Show(delta.AfterMinimum, delta.Unit)).Append(" – ").Append(Show(delta.AfterMaximum, delta.Unit)).Append("</td>");
                    html.Append("<td>").Append(ShowCount(delta.BeforeTrials)).Append(" / ").Append(ShowCount(delta.AfterTrials)).Append("</td>");
                    html.Append("<td>").Append(ShowCount(delta.BeforeSamples)).Append(" / ").Append(ShowCount(delta.AfterSamples)).Append("</td>");
                    html.Append("<td>").Append(HtmlEncoder.Default.Encode(delta.Aggregation ?? "unknown")).Append("</td>");
                    html.Append("<td>").Append(HtmlEncoder.Default.Encode(delta.Status)).Append("</td>");
                    html.Append("</tr>");
                }
                html.Append("</tbody></table>");
            }
        }
        else if (summary is SavedResult result)
        {
            html.Append("<p>Kind: ").Append(HtmlEncoder.Default.Encode(result.Kind)).Append("; case: ").Append(HtmlEncoder.Default.Encode(result.CaseName ?? "unavailable")).Append("</p>");
            html.Append("<p>Machine: ").Append(HtmlEncoder.Default.Encode(result.Environment.Machine ?? "unavailable"));
            html.Append("; OS: ").Append(HtmlEncoder.Default.Encode(result.Environment.Os ?? "unavailable"));
            html.Append("; runtime: ").Append(HtmlEncoder.Default.Encode(result.Environment.Runtime ?? "unavailable"));
            html.Append("; architecture: ").Append(HtmlEncoder.Default.Encode(result.Environment.Architecture ?? "unavailable"));
            html.Append("; EventPipe diagnostics: ").Append(HtmlEncoder.Default.Encode(result.Environment.Diagnostics ?? "unavailable"));
            html.Append("; TraceEvent: ").Append(HtmlEncoder.Default.Encode(result.Environment.TraceEvent ?? "unavailable"));
            html.Append("; EventPipe collection mode: ").Append(HtmlEncoder.Default.Encode(EventPipeCollectionMode(result)));
            html.Append("</p>");
            if (result.Metadata.Configuration is not null) html.Append("<p>Build configuration: ").Append(HtmlEncoder.Default.Encode(result.Metadata.Configuration)).Append("; processor count: ").Append(ShowCount(result.Metadata.ProcessorCount)).Append("; harness SHA-256: <code>").Append(HtmlEncoder.Default.Encode(result.Metadata.HarnessHash ?? "unavailable")).Append("</code>; Gubb SHA-256: <code>").Append(HtmlEncoder.Default.Encode(result.Metadata.GubbHash ?? "unavailable")).Append("</code></p>");
            if (result.Metadata.App is not null) html.Append("<p>Application: <code>").Append(HtmlEncoder.Default.Encode(result.Metadata.App)).Append("</code>; runner: <code>").Append(HtmlEncoder.Default.Encode(result.Metadata.Runner ?? "unavailable")).Append("</code>; runner SHA-256: <code>").Append(HtmlEncoder.Default.Encode(result.Metadata.RunnerHash ?? "unavailable")).Append("</code>; child arguments: <code>").Append(HtmlEncoder.Default.Encode(string.Join(" ", result.Metadata.Arguments))).Append("</code></p>");
            if (result.RunSummaries.Length > 0)
            {
                html.Append("<h2>Repetition medians</h2><table><thead><tr><th>Phase</th><th>Runs complete</th><th>Metric</th><th>Median</th><th>Samples</th><th>Status</th></tr></thead><tbody>");
                foreach (SavedRunGroup group in result.RunSummaries)
                {
                    foreach (SavedMetric metric in group.Metrics)
                    {
                        html.Append("<tr>");
                        html.Append("<td>").Append(HtmlEncoder.Default.Encode(group.Phase)).Append("</td>");
                        html.Append("<td>").Append(group.CompleteRuns).Append(" / ").Append(group.Runs).Append("</td>");
                        html.Append("<td>").Append(HtmlEncoder.Default.Encode(metric.Name)).Append("</td>");
                        html.Append("<td>").Append(Show(metric.Value, metric.Unit)).Append(CoverageSuffix(metric.Coverage)).Append("</td>");
                        html.Append("<td>").Append(ShowCount(metric.Samples)).Append("</td>");
                        html.Append("<td>").Append(HtmlEncoder.Default.Encode(metric.Status ?? "")).Append("</td>");
                        html.Append("</tr>");
                    }
                }
                html.Append("</tbody></table>");
            }
            foreach (SavedRun run in result.Runs)
            {
                html.Append("<h2>").Append(HtmlEncoder.Default.Encode(run.Phase)).Append(" ").Append(run.Repetition?.ToString() ?? "").Append(" — ").Append(HtmlEncoder.Default.Encode(run.Status)).Append("</h2>");
                if (run.Failure is not null) html.Append("<p>").Append(HtmlEncoder.Default.Encode(run.Failure)).Append("</p>");
                html.Append("<p>Host: ").Append(HtmlEncoder.Default.Encode(run.Host ?? "unavailable"));
                html.Append("; renderer: ").Append(HtmlEncoder.Default.Encode(run.Renderer ?? "unavailable"));
                html.Append("; scale: ").Append(Show(run.Scale, ""));
                html.Append("; initial logical window: ").Append(Show(run.Width, "")).Append(" × ").Append(Show(run.Height, ""));
                html.Append("; initial pixel window: ").Append(Show(run.PixelWidth, "px")).Append(" × ").Append(Show(run.PixelHeight, "px"));
                html.Append("; EventPipe collection: ").Append(HtmlEncoder.Default.Encode(CollectionMode(run.EffectiveDetailed)));
                html.Append("; EventPipe capture duration: ").Append(Show(run.DurationSeconds, "s"));
                if (run.CaptureMode == "journey")
                    html.Append("; UiPilot journey duration: ").Append(Show(run.JourneyDurationSeconds, "s"));
                else if (run.CaptureMode == "duration")
                    html.Append("; UiPilot journey duration: unavailable (attached-process capture)");
                html.Append("</p>");
                if (run.Frame is { } frame)
                {
                    JsonElement frameSummary = Get(frame, "summary");
                    html.Append("<p>Frame capture owner: ").Append(HtmlEncoder.Default.Encode(String(frame, "owner") ?? "unavailable"))
                        .Append("; status: ").Append(HtmlEncoder.Default.Encode(String(frame, "status") ?? "unavailable"))
                        .Append("; elapsed: ").Append(HtmlEncoder.Default.Encode(String(frameSummary, "Elapsed") ?? "unavailable"));
                    if (String(frame, "reason") is { } reason)
                        html.Append("; incomplete reason: ").Append(HtmlEncoder.Default.Encode(reason));
                    html.Append("</p>");
                }
                html.Append("<p>Gubb work: ").Append(HtmlEncoder.Default.Encode(run.GubbWorkStatus ?? "unavailable")).Append("; phase events: ").Append(ShowCount(run.PhaseEvents)).Append("; style passes: ").Append(ShowCount(run.StylePassEvents)).Append("; target process: ").Append(HtmlEncoder.Default.Encode(run.TargetProcessName ?? "unavailable")).Append("; requested duration: ").Append(Show(run.RequestedDurationSeconds, "s")).Append("</p>");
                if (run.WorkloadFacts is { Count: > 0 })
                {
                    html.Append("<h3>Recorded workload facts</h3><ul>");
                    foreach ((string name, string value) in run.WorkloadFacts.OrderBy(fact => fact.Key, StringComparer.Ordinal))
                        html.Append("<li>").Append(HtmlEncoder.Default.Encode(name)).Append(": ").Append(HtmlEncoder.Default.Encode(value)).Append("</li>");
                    html.Append("</ul>");
                }
                if (run.AppHash is not null || run.Binaries is { Length: > 0 })
                {
                    html.Append("<p>Apphost SHA-256: <code>").Append(HtmlEncoder.Default.Encode(run.AppHash ?? "unavailable")).Append("</code></p><ul>");
                    foreach (SavedBinary binary in run.Binaries ?? []) html.Append("<li><code>").Append(HtmlEncoder.Default.Encode(binary.Name)).Append("</code> SHA-256 <code>").Append(HtmlEncoder.Default.Encode(binary.Sha256 ?? "unavailable")).Append("</code></li>");
                    html.Append("</ul>");
                }
                AppendMetrics(html, run.Metrics);
                if (run.Phases.Count > 0)
                {
                    html.Append("<h3>Gubb work phases</h3><table><thead><tr><th>Phase</th><th>Count</th><th>Total</th><th>Maximum</th><th>Depth</th></tr></thead><tbody>");
                    foreach (SavedPhase phase in run.Phases)
                    {
                        html.Append("<tr>");
                        html.Append("<td>").Append(HtmlEncoder.Default.Encode(phase.Name)).Append("</td>");
                        html.Append("<td>").Append(ShowCount(phase.Count)).Append("</td>");
                        html.Append("<td>").Append(Show(phase.TotalSeconds, "s")).Append("</td>");
                        html.Append("<td>").Append(Show(phase.MaximumSeconds, "s")).Append("</td>");
                        html.Append("<td>").Append(ShowCount(phase.MaximumDepth)).Append("</td>");
                        html.Append("</tr>");
                    }
                    html.Append("</tbody></table><p class=muted>Nested phase totals can overlap; they are not additive.</p>");
                }
            }
            foreach (SavedOperation operation in result.Operations)
            {
                html.Append("<h2>").Append(HtmlEncoder.Default.Encode(operation.Name)).Append("</h2><p>").Append(HtmlEncoder.Default.Encode(operation.Description)).Append("</p><table><thead><tr><th>Repeat</th><th>Applied work</th><th>Result</th><th>Elapsed</th><th>Allocated bytes</th><th>Bytes/op</th></tr></thead><tbody>");
                foreach (SavedBatch batch in operation.Batches)
                {
                    html.Append("<tr>");
                    html.Append("<td>").Append(ShowCount(batch.Repeat)).Append("</td>");
                    html.Append("<td>").Append(ShowCount(batch.AppliedWork)).Append("</td>");
                    html.Append("<td>").Append(HtmlEncoder.Default.Encode(batch.Result ?? "unavailable")).Append("</td>");
                    html.Append("<td>").Append(Show(batch.ElapsedMilliseconds, "ms")).Append("</td>");
                    html.Append("<td>").Append(Show(batch.ThreadAllocatedBytes, "B")).Append("</td>");
                    html.Append("<td>").Append(Show(batch.ThreadAllocatedBytesPerOperation, "B/op")).Append("</td>");
                    html.Append("</tr>");
                }
                html.Append("</tbody></table>");
            }
        }
        else if (summary is AllocationTraceReport.AllocationReport allocations)
        {
            html.Append("<h2>Allocation samples</h2><p><code>").Append(HtmlEncoder.Default.Encode(allocations.FileName))
                .Append("</code>, ").Append(allocations.SampleCount).Append(" samples, ")
                .Append(allocations.WeightedBytes.ToString("N0", CultureInfo.InvariantCulture)).Append(" weighted sampled bytes, lost events ")
                .Append(allocations.LostEvents).Append(" and samples without stacks ").Append(allocations.SamplesWithoutStack)
                .Append(".</p><p class=muted>").Append(HtmlEncoder.Default.Encode(allocations.SamplingNote)).Append("</p>");
            AppendAllocationGroups(html, "Allocated types", allocations.Types);
            AppendAllocationGroups(html, "Allocating paths (first six resolved frames)", allocations.AllocatingPaths);
            AppendAllocationGroups(html, "Weighted bytes by relative second", allocations.TimeBuckets);
            html.Append("<p>Per-sample type, object size, weight, relative time and stack frames are in summary.json.</p>");
        }
        html.Append(summary is AllocationTraceReport.AllocationReport
            ? "<p>HTML and summary JSON are self-contained. The reader used only the saved trace.</p>"
            : "<p>HTML and summary JSON are self-contained. The reader used only the saved input JSON.</p>");
        return html.ToString();
    }

    private static void AppendAllocationGroups(StringBuilder html, string heading, AllocationTraceReport.AllocationGroup[] groups)
    {
        html.Append("<h2>").Append(HtmlEncoder.Default.Encode(heading)).Append("</h2><table><thead><tr><th>Weighted sampled bytes</th><th>Samples</th><th>Name</th></tr></thead><tbody>");
        foreach (AllocationTraceReport.AllocationGroup group in groups)
            html.Append("<tr><td>").Append(group.WeightedBytes.ToString("N0", CultureInfo.InvariantCulture))
                .Append("</td><td>").Append(group.Count).Append("</td><td><code>")
                .Append(HtmlEncoder.Default.Encode(group.Name)).Append("</code></td></tr>");
        html.Append("</tbody></table>");
    }

    private static void AppendMetrics(StringBuilder html, IEnumerable<SavedMetric> metrics)
    {
        html.Append("<table><thead><tr><th>Metric</th><th>Value</th><th>Samples</th><th>Aggregation</th><th>Status</th></tr></thead><tbody>");
        foreach (SavedMetric metric in metrics)
        {
            html.Append("<tr>");
            html.Append("<td>").Append(HtmlEncoder.Default.Encode(metric.Name)).Append("</td>");
            html.Append("<td>").Append(Show(metric.Value, metric.Unit)).Append(CoverageSuffix(metric.Coverage)).Append("</td>");
            html.Append("<td>").Append(ShowCount(metric.Samples)).Append("</td>");
            html.Append("<td>").Append(HtmlEncoder.Default.Encode(metric.Aggregation ?? "")).Append("</td>");
            html.Append("<td>").Append(HtmlEncoder.Default.Encode(metric.Status ?? "")).Append("</td>");
            html.Append("</tr>");
        }
        html.Append("</tbody></table>");
    }

    private static string CoverageSuffix(string? coverage) =>
        coverage is null ? "" : $" <span class=muted>(observed time: {HtmlEncoder.Default.Encode(coverage)})</span>";

    private static void AppendComparisonIdentity(StringBuilder html, string heading, SavedComparisonIdentity identity)
    {
        html.Append("<h2>").Append(HtmlEncoder.Default.Encode(heading)).Append("</h2><ul>");
        Add("Date", identity.Date);
        Add("Application", identity.App);
        Add("Operation/workload", identity.Workload);
        Add("Binary hashes", identity.BinaryHashes);
        Add("Machine", identity.Machine);
        Add("OS", identity.Os);
        Add("Runtime", identity.Runtime);
        Add("Architecture", identity.Architecture);
        Add("Arguments", identity.Arguments);
        Add("Host / renderer", identity.Renderer);
        Add("Geometry", identity.Geometry);
        Add("Diagnostics", identity.Diagnostics);
        Add("EventPipe collection", identity.EventPipeCollection);
        Add("Recorded workload facts", identity.WorkloadFacts);
        Add("First run frame capture owner", identity.FirstRunFrameCaptureOwner);
        Add("First run frame capture elapsed", identity.FirstRunFrameCaptureElapsedSeconds is double elapsedSeconds
            ? elapsedSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " s"
            : null);
        Add("Build configuration", identity.Configuration);
        Add("Processor count", identity.ProcessorCount?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        html.Append("</ul>");

        void Add(string name, string? value) => html.Append("<li>").Append(HtmlEncoder.Default.Encode(name)).Append(": ").Append(HtmlEncoder.Default.Encode(value ?? "unknown")).Append("</li>");
    }

    private static string Show(double? value, string? unit) => value is null ? "unavailable" : value.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " " + HtmlEncoder.Default.Encode(unit ?? "");
    private static string ShowCount(double? value) => value?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "unavailable";

    private static int UsageError(string message) { Console.Error.WriteLine(message); return 2; }
    private static string? String(JsonElement item, string name) => Get(item, name).ValueKind == JsonValueKind.String ? Get(item, name).GetString() : null;
    private static double? Number(JsonElement item, string name) => Get(item, name).ValueKind == JsonValueKind.Number ? Get(item, name).GetDouble() : null;
    private static int? Integer(JsonElement item, string name) => Get(item, name).ValueKind == JsonValueKind.Number ? Get(item, name).GetInt32() : null;
    private static bool? Bool(JsonElement item, string name) => Get(item, name).ValueKind is JsonValueKind.True or JsonValueKind.False ? Get(item, name).GetBoolean() : null;
    private static string? BooleanText(JsonElement item, string name) => Bool(item, name)?.ToString();
    private static JsonElement Get(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement result) ? result : default;
    private static JsonElement? CloneOptional(JsonElement item) => item.ValueKind == JsonValueKind.Undefined ? null : item.Clone();
    private static IEnumerable<JsonElement> Array(JsonElement item, string name) => Get(item, name).ValueKind == JsonValueKind.Array ? Get(item, name).EnumerateArray() : [];

    private sealed record SavedResult(string Name, string Kind, string? CaseName, SavedEnvironment Environment,
        double? Count, double? Warmup, double? Repeats, List<SavedRun> Runs, List<SavedOperation> Operations, SavedMetadata Metadata)
    {
        public SavedRunGroup[] RunSummaries { get; init; } = [];

        public SavedResult WithRunSummaries() => this with { RunSummaries = SummariseRuns(Runs) };

        private static SavedRunGroup[] SummariseRuns(List<SavedRun> runs) => runs.GroupBy(run => run.Phase, StringComparer.Ordinal).Select(group =>
        {
            SavedRun[] completed = group.Where(run => run.Status == "complete").ToArray();
            bool stableWork = completed.Length == group.Count() &&
                RunCompatibilityReasons(completed).Length == 0 && BinaryMismatchReasons(completed).Length == 0;
            SavedMetric[] metrics = stableWork ? completed.SelectMany(run => run.Metrics).GroupBy(metric => metric.Name, StringComparer.Ordinal)
                .Select(values =>
                {
                    MetricSummary summary = SummariseMetrics(values.ToArray());
                    string status = !summary.StableSemantics ? "units or aggregation vary" :
                        summary.Median is null ? "unavailable" : "median of available runs";

                    return new SavedMetric(values.Key, summary.Median,
                        summary.Representative?.Unit, summary.Samples, summary.Representative?.Aggregation,
                        status, null, summary.Coverage?.Description);
                }).ToArray() : [];
            return new SavedRunGroup(group.Key, group.Count(), completed.Length, stableWork ? "summarised" : "not pooled: incomplete or changed work/provenance", metrics);
        }).ToArray();
    }
    private sealed record SavedEnvironment(string? Machine, string? Os, string? Runtime, string? Architecture,
        string? Detailed, string? Diagnostics, string? TraceEvent, string? Host, string? Renderer);
    private sealed record SavedMetadata(object? Details, string? App, string? Runner, string? RunnerHash, string[] Arguments,
        string? Configuration, double? ProcessorCount, string? HarnessHash, string? GubbHash, string? Date);
    private sealed record SavedRun(string Phase, int? Repetition, string Status, string? Failure, string? CaseName,
        string? Host, string? Renderer, double? Scale, double? Width, double? Height, string? AppHash,
        string? FunctionalSignature, List<SavedMetric> Metrics, List<SavedPhase> Phases, JsonElement? Frame,
        double? DurationSeconds = null, bool? Detailed = null, string? GubbWorkStatus = null,
        double? PhaseEvents = null, double? StylePassEvents = null, string? TargetProcessName = null,
        double? RequestedDurationSeconds = null, SavedBinary[]? Binaries = null, string? FrameOwner = null,
        string? CaptureMode = null, double? PixelWidth = null, double? PixelHeight = null,
        double? JourneyDurationSeconds = null,
        Dictionary<string, string>? WorkloadFacts = null, bool MeasurementBoundaries = false,
        bool ReceiptFailed = false, bool WheelParametersMissing = false,
        bool? RequestedDetailed = null)
    {
        public bool? EffectiveDetailed => Detailed ?? RequestedDetailed;
    }
    private sealed record SavedBinary(string Name, string? Sha256);
    private sealed record SavedRunGroup(string Phase, int Runs, int CompleteRuns, string Status, SavedMetric[] Metrics);
    private sealed record CoverageSummary(double? UniformSeconds, string Description);
    private sealed record MetricSummary(SavedMetric? Representative, bool StableSemantics, double? Median,
        double? Minimum, double? Maximum, double? Samples, int AvailableCount,
        CoverageSummary? Coverage);
    private sealed record SavedMetric(string Name, double? Value, string? Unit, double? Samples, string? Aggregation,
        string? Status,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        double? ObservedSeconds = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? Coverage = null);
    private sealed record SavedPhase(string Name, double? Count, double? TotalSeconds, double? MaximumSeconds, double? MaximumDepth);
    private sealed record SavedBatch(int? Repeat, int? AppliedWork, double? ElapsedMilliseconds,
        double? ThreadAllocatedBytes, double? ThreadAllocatedBytesPerOperation, string? Result);
    private sealed record SavedOperation(string Name, string Description, List<SavedBatch> Batches);
    private sealed record SavedGroupComparison(string Name, string Kind, string Status, string[] Reasons,
        SavedMetricDelta[] Deltas);
    private sealed record SavedMetricDelta(string Name, double? Before, double? After, double? AfterMinusBefore,
        string? Unit, int BeforeTrials, int AfterTrials, double? BeforeMinimum, double? BeforeMaximum,
        double? AfterMinimum, double? AfterMaximum, double? BeforeSamples, double? AfterSamples, string? Aggregation,
        string Status,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? BeforeCoverage = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? AfterCoverage = null);
    private sealed record SavedComparisonIdentity(string? Date, string? App, string? Workload, string? BinaryHashes,
        string? Machine, string? Os, string? Runtime, string? Architecture, string? Arguments, string? Renderer,
        string? Geometry, string? Diagnostics, string? Detailed, string? EventPipeCollection, string? WorkloadFacts,
        string? Configuration, double? ProcessorCount,
        string? FirstRunFrameCaptureOwner, double? FirstRunFrameCaptureElapsedSeconds);
    private sealed record SavedComparison(string Before, string After, SavedComparisonIdentity BeforeIdentity,
        SavedComparisonIdentity AfterIdentity, string[] Warnings, List<SavedGroupComparison> Groups);
}
