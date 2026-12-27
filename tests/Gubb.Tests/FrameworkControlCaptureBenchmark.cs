using System.Text.Json;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.FrameworkOperations;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class FrameworkControlCaptureBenchmark
{
    internal static IReadOnlyList<BatchResult> RunOperationBatches(int count, int warmup, int repeats,
        Action<int>? setup, Action<int> apply, Action<int> verify, Func<string> result) =>
        MeasurementLoop.Run(count, warmup, repeats, apply, verify, result, setup);

    [Test]
    public void MeasurementLoopRunsSetupOutsideEachMeasuredApplyAndVerifiesEachBatch()
    {
        var events = new List<string>();
        IReadOnlyList<BatchResult> batches = MeasurementLoop.Run(2, 1, 2,
            apply: index => events.Add($"apply:{index}"),
            verify: index => events.Add($"verify:{index}"),
            result: () => "checked",
            setup: index => events.Add($"setup:{index}"));

        Assert.That(events, Is.EqualTo(new[]
        {
            "setup:0", "apply:0", "verify:0",
            "setup:1", "apply:1", "setup:2", "apply:2", "verify:2",
            "setup:3", "apply:3", "setup:4", "apply:4", "verify:4"
        }));
        Assert.That(batches.Select(batch => batch.AppliedWork), Is.EqualTo(new[] { 2, 2 }));
        Assert.That(batches.Select(batch => batch.Result), Is.All.EqualTo("checked"));
    }

    [Test]
    [Explicit("Runs the isolated ControlCoordinator.Capture workload and writes a fresh JSON report.")]
    public void CaptureControlFrameInReleaseBatches()
    {
        string outputPath = Environment.GetEnvironmentVariable("GUBB_FRAMEWORK_CAPTURE_OUTPUT") ??
            throw new InvalidOperationException("Set GUBB_FRAMEWORK_CAPTURE_OUTPUT to a fresh JSON path.");
        int count = ReadPositive("GUBB_FRAMEWORK_CAPTURE_COUNT", 10_000);
        int warmup = ReadNonNegative("GUBB_FRAMEWORK_CAPTURE_WARMUP", 2_000);
        int repeats = ReadPositive("GUBB_FRAMEWORK_CAPTURE_REPEATS", 5);
        outputPath = Path.GetFullPath(outputPath);
        if (File.Exists(outputPath)) throw new IOException($"Output already exists: {outputPath}");

        (ControlCoordinator coordinator, Label label, Button button) = CreateCoordinator();
        using (coordinator)
        {
            int capturedControls = 0;
            long visualSerial = 0;
            bool capturedExpectedControls = false;
            IReadOnlyList<BatchResult> batches = MeasurementLoop.Run(count, warmup, repeats,
                _ =>
                {
                    using ControlFrame frame = coordinator.Capture();
                    capturedControls = frame.Controls.Count;
                    visualSerial = frame.VisualSerial;
                    capturedExpectedControls = capturedControls == 2 &&
                        ReferenceEquals(frame.Controls[0].Origin, label) &&
                        ReferenceEquals(frame.Controls[1].Origin, button);
                },
                _ =>
                {
                    if (!capturedExpectedControls)
                        throw new InvalidOperationException($"Control capture returned {capturedControls} controls at visual serial {visualSerial}.");
                },
                () => $"controls={capturedControls};visualSerial={visualSerial}");

            var report = new
            {
                Build = BuildFacts.Capture(),
                Count = count,
                Warmup = warmup,
                Repeats = repeats,
                Operations = new[]
                {
                    new
                    {
                        Name = "capture",
                        Description = "Capture and dispose a ControlFrame through ControlCoordinator.Capture.",
                        Batches = batches
                    }
                }
            };
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            using (var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
        }
    }

    [Test]
    [Explicit("Runs a managed framework workload and writes a fresh JSON report.")]
    public void RunFrameworkWorkloadInReleaseBatches()
    {
        string operation = Environment.GetEnvironmentVariable("GUBB_FRAMEWORK_WORKLOAD_OPERATION") ??
            throw new InvalidOperationException("Set GUBB_FRAMEWORK_WORKLOAD_OPERATION to grid-scroll, editor-edit or css-paint.");
        string outputPath = Environment.GetEnvironmentVariable("GUBB_FRAMEWORK_WORKLOAD_OUTPUT") ??
            throw new InvalidOperationException("Set GUBB_FRAMEWORK_WORKLOAD_OUTPUT to a fresh JSON path.");
        int count = ReadPositive("GUBB_FRAMEWORK_WORKLOAD_COUNT", 24);
        int warmup = ReadNonNegative("GUBB_FRAMEWORK_WORKLOAD_WARMUP", 4);
        int repeats = ReadPositive("GUBB_FRAMEWORK_WORKLOAD_REPEATS", 3);
        outputPath = Path.GetFullPath(outputPath);
        if (File.Exists(outputPath)) throw new IOException($"Output already exists: {outputPath}");

        IReadOnlyList<FrameworkWorkloadOperation> operations = operation switch
        {
            "grid-scroll" => FrameworkGridScrollBenchmark.RunGridScrollWorkload(count, warmup, repeats),
            "editor-edit" => FrameworkEditorEditBenchmark.RunEditorWorkload(count, warmup, repeats),
            "css-paint" => FrameworkCssPaintBenchmark.Run(count, warmup, repeats),
            _ => throw new ArgumentException($"Unsupported framework workload operation '{operation}'.")
        };
        var report = new
        {
            Build = BuildFacts.Capture(),
            Count = count,
            Warmup = warmup,
            Repeats = repeats,
            Operations = operations
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
    }

    private static (ControlCoordinator Coordinator, Label Label, Button Button) CreateCoordinator()
    {
        var label = new Label { Text = "capture workload" };
        var button = new Button("Action");
        var coordinator = new ControlCoordinator(
            [new ControlPlacement(label, new LogicalBounds(0, 0, 160, 24)),
                new ControlPlacement(button, new LogicalBounds(170, 0, 80, 24))], button, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 320, 120));
        return (coordinator, label, button);
    }

    private static int ReadPositive(string name, int fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return value is null ? fallback : int.TryParse(value, out int parsed) && parsed > 0
            ? parsed : throw new ArgumentException($"{name} must be a positive integer.");
    }

    private static int ReadNonNegative(string name, int fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return value is null ? fallback : int.TryParse(value, out int parsed) && parsed >= 0
            ? parsed : throw new ArgumentException($"{name} must be a non-negative integer.");
    }
}

internal sealed record FrameworkWorkloadOperation(string Name, string Description, IReadOnlyList<BatchResult> Batches);
