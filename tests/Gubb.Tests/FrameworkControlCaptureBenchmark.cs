using System.Text.Json;
using System.Security.Cryptography;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.FrameworkOperations;
using Gubb.Styling;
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
            throw new InvalidOperationException("Set GUBB_FRAMEWORK_WORKLOAD_OPERATION to grid-scroll, editor-edit, editor-edit-wrapped, css-paint, svg-icon or pointer-move.");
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
            "editor-edit-wrapped" => FrameworkEditorEditBenchmark.RunWrappedEditorWorkload(count, warmup, repeats),
            "css-paint" => FrameworkCssPaintBenchmark.Run(count, warmup, repeats),
            "svg-icon" => FrameworkSvgIconBenchmark.Run(count, warmup, repeats),
            "pointer-move" => FrameworkPointerMoveBenchmark.Run(count, warmup, repeats),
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

internal static class FrameworkSvgIconBenchmark
{
    private static readonly RgbaColor FirstColour = new(40, 110, 190, 255);
    private static readonly RgbaColor SecondColour = new(210, 55, 105, 255);

    internal static IReadOnlyList<FrameworkWorkloadOperation> Run(int count, int warmup, int repeats)
    {
        byte[] source = ReadSquaresSvg();
        var operations = new List<FrameworkWorkloadOperation>(5);

        AddFreshResolve("svg-icon-16", 16, count, warmup, repeats, source, operations);
        AddFreshResolve("svg-icon-25", 25, count, warmup, repeats, source, operations);
        AddAlternatingMisses(count, warmup, repeats, source, operations);
        AddCachedHit(count, warmup, repeats, source, operations);
        AddFreshResolve("svg-icon-512", 512, count, warmup, repeats, source, operations);

        return operations;
    }

    private static void AddFreshResolve(string name, int size, int count, int warmup, int repeats,
        byte[] source, List<FrameworkWorkloadOperation> operations)
    {
        SvgImage? image = null;
        DecodedRasterImage? resolved = null;
        operations.Add(Measure(name,
            $"Parse squares.svg during setup, then resolve one {size} by {size} SVG image.",
            count, warmup, repeats,
            _ => image = SvgImage.LoadSvg(source),
            _ => resolved = image!.Resolve(size, size, FirstColour, tintWithCurrentColor: false),
            _ => VerifySize(resolved, size, name),
            () => Result(resolved!, "fresh-source")));
    }

    private static void AddAlternatingMisses(int count, int warmup, int repeats, byte[] source,
        List<FrameworkWorkloadOperation> operations)
    {
        SvgImage image = SvgImage.LoadSvg(source);
        (int primedSize, RgbaColor primedColour) = KeyFor(1);
        DecodedRasterImage resolved = image.Resolve(primedSize, primedSize, primedColour, tintWithCurrentColor: false);
        DecodedRasterImage? previous = null;

        operations.Add(Measure("svg-icon-alternating-miss",
            "Alternate 16px and 25px resolves with different foreground colours on one parsed SVG source.",
            count, warmup, repeats,
            null,
            index =>
            {
                (int size, RgbaColor colour) = KeyFor(index);
                previous = resolved;
                resolved = image.Resolve(size, size, colour, tintWithCurrentColor: false);
            },
            index =>
            {
                (int expectedSize, _) = KeyFor(index);
                VerifySize(resolved, expectedSize, "svg-icon-alternating-miss");
                if (ReferenceEquals(previous, resolved))
                    throw new InvalidOperationException("Alternating SVG size and foreground reused the preceding raster.");
            },
            () => Result(resolved, "cache-miss")));
    }

    private static void AddCachedHit(int count, int warmup, int repeats, byte[] source,
        List<FrameworkWorkloadOperation> operations)
    {
        SvgImage image = SvgImage.LoadSvg(source);
        DecodedRasterImage cached = image.Resolve(25, 25, FirstColour, tintWithCurrentColor: false);
        DecodedRasterImage? resolved = null;
        operations.Add(Measure("svg-icon-cached-hit",
            "Resolve the same 25px SVG source, foreground and tint after priming its one-entry cache.",
            count, warmup, repeats,
            null,
            _ => resolved = image.Resolve(25, 25, FirstColour, tintWithCurrentColor: false),
            _ =>
            {
                VerifySize(resolved, 25, "svg-icon-cached-hit");
                if (!ReferenceEquals(cached, resolved))
                    throw new InvalidOperationException("An identical SVG resolve did not return its cached raster.");
            },
            () => Result(resolved!, "same-raster")));
    }

    private static FrameworkWorkloadOperation Measure(string name, string description,
        int count, int warmup, int repeats, Action<int>? setup, Action<int> apply,
        Action<int> verify, Func<string> result) =>
        new(name, description, FrameworkControlCaptureBenchmark.RunOperationBatches(
            count, warmup, repeats, setup, apply, verify, result));

    private static (int Size, RgbaColor Colour) KeyFor(int index) => (index & 1) == 0
        ? (16, FirstColour)
        : (25, SecondColour);

    private static void VerifySize(DecodedRasterImage? image, int expectedSize, string name)
    {
        if (image is null || image.Width != expectedSize || image.Height != expectedSize)
            throw new InvalidOperationException($"{name} returned {image?.Width} by {image?.Height}; expected {expectedSize} by {expectedSize}.");
    }

    private static string Result(DecodedRasterImage image, string cacheOutcome) =>
        $"size={image.Width}x{image.Height};cache={cacheOutcome};rgba-sha256={Convert.ToHexString(SHA256.HashData(image.RgbaPixels)).ToLowerInvariant()}";

    private static byte[] ReadSquaresSvg()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Gubb.slnx")))
            directory = directory.Parent;
        if (directory is null) throw new DirectoryNotFoundException("Could not locate Gubb.slnx for the SVG workload.");
        return File.ReadAllBytes(Path.Combine(directory.FullName, "src", "Gubb", "Themes", "Assets", "Tabler", "squares.svg"));
    }
}

internal static class FrameworkPointerMoveBenchmark
{
    internal static IReadOnlyList<FrameworkWorkloadOperation> Run(int count, int warmup, int repeats)
    {
        var operations = new List<FrameworkWorkloadOperation>(6);
        foreach (int controlCount in new[] { 16, 512 })
        {
            AddCase(controlCount, "same-hit-unfocused", keyboardFocused: false, siblingCrossing: false,
                count, warmup, repeats, operations);
            AddCase(controlCount, "same-hit-focused", keyboardFocused: true, siblingCrossing: false,
                count, warmup, repeats, operations);
            AddCase(controlCount, "sibling-crossing", keyboardFocused: false, siblingCrossing: true,
                count, warmup, repeats, operations);
        }

        return operations;
    }

    private static void AddCase(int controlCount, string caseName, bool keyboardFocused, bool siblingCrossing,
        int count, int warmup, int repeats, List<FrameworkWorkloadOperation> operations)
    {
        using SubtreeLayoutCoverageTests.PointerMoveFixture fixture =
            SubtreeLayoutCoverageTests.PointerMoveFixture.Create(controlCount, new LogicalBounds(0, 0, 200, 200));
        if (keyboardFocused)
        {
            fixture.Coordinator.SetKeyboardFocus(true);
            if (!fixture.Coordinator.SetKeyboardTarget(fixture.Buttons[0]))
                throw new InvalidOperationException("The pointer-move workload could not focus its first button.");
        }

        var points = siblingCrossing
            ? new[] { fixture.Point(fixture.Buttons[1], 0.25, 0.5), fixture.Point(fixture.Buttons[0], 0.75, 0.5) }
            : new[]
            {
                fixture.Point(fixture.Buttons[0], 0.25, 0.5),
                fixture.Point(fixture.Buttons[0], 0.5, 0.5),
                fixture.Point(fixture.Buttons[0], 0.75, 0.5)
            };
        int pointIndex = 0;
        var lastPoint = points[^1];
        fixture.Coordinator.PointerMoved(lastPoint.X, lastPoint.Y);

        operations.Add(Measure($"pointer-move-{controlCount}-{caseName}",
            $"Move across {caseName} points in a {controlCount}-button tree.", count, warmup, repeats,
            index =>
            {
                pointIndex = index;
                var point = points[index % points.Length];
                lastPoint = point;
                fixture.Coordinator.PointerMoved(point.X, point.Y);
            },
            index =>
            {
                var point = points[index % points.Length];
                VerifyHover(fixture, fixture.Buttons[point.ButtonIndex], keyboardFocused);
            },
            () => $"hovered={fixture.Buttons[lastPoint.ButtonIndex].IsHovered};keyboard-focus={fixture.Coordinator.HasKeyboardFocus};button={lastPoint.ButtonIndex};point={pointIndex % points.Length}"));

        VerifyClick(fixture, fixture.Buttons[lastPoint.ButtonIndex], (lastPoint.X, lastPoint.Y));
    }

    private static FrameworkWorkloadOperation Measure(string name, string description, int count, int warmup,
        int repeats, Action<int> apply, Action<int> verify, Func<string> result) =>
        new(name, description, FrameworkControlCaptureBenchmark.RunOperationBatches(
            count, warmup, repeats, null, apply, verify, result));

    private static void VerifyHover(SubtreeLayoutCoverageTests.PointerMoveFixture fixture,
        Button expected, bool expectedKeyboardFocus)
    {
        if (fixture.Coordinator.HasKeyboardFocus != expectedKeyboardFocus)
            throw new InvalidOperationException($"PointerMoved changed keyboard focus to {fixture.Coordinator.HasKeyboardFocus}.");
        if (!expected.IsHovered || fixture.Buttons.Any(button =>
            !ReferenceEquals(button, expected) && button.IsHovered))
            throw new InvalidOperationException($"PointerMoved did not leave only button {Array.IndexOf(fixture.Buttons, expected)} hovered.");
    }

    private static void VerifyClick(SubtreeLayoutCoverageTests.PointerMoveFixture fixture,
        Button expected, (double X, double Y) point)
    {
        int expectedClicks = 0;
        int otherClicks = 0;
        Button other = ReferenceEquals(expected, fixture.Buttons[0]) ? fixture.Buttons[1] : fixture.Buttons[0];
        expected.Click += (_, _) => expectedClicks++;
        other.Click += (_, _) => otherClicks++;
        if (!fixture.Coordinator.PointerPressed(point.X, point.Y))
            throw new InvalidOperationException("The pointer-move workload could not press its final hovered button.");
        fixture.Coordinator.PointerReleased(point.X, point.Y);
        if (expectedClicks != 1 || otherClicks != 0)
            throw new InvalidOperationException($"The final pointer click reached its expected button {expectedClicks} times and the adjacent button {otherClicks} times.");
    }
}
