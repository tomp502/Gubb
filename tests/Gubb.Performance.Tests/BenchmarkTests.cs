using NUnit.Framework;

namespace Gubb.Performance.Tests;

[TestFixture]
public sealed class BenchmarkTests
{
    [Test]
    public void ReadsSingleApplicationWithOneDefaultRepetition()
    {
        using var files = new BenchmarkFiles();

        bool valid = PerformanceBenchmark.TryRead(
            ["--runner", files.Runner, "--app", files.App, "--case", "counter", "--output", files.Output],
            out PerformanceBenchmark.BenchmarkOptions? options,
            out string? error);

        Assert.That(valid, Is.True, error);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.Repetitions, Is.EqualTo(1));
        Assert.That(options.Detailed, Is.False);
        Assert.That(options.App, Is.EqualTo(Path.GetFullPath(files.App)));
        Assert.That(options.ChildArguments, Is.Empty);
    }

    [Test]
    public void ReadsRepeatCountAndArgumentsForTheApplication()
    {
        using var files = new BenchmarkFiles();

        bool valid = PerformanceBenchmark.TryRead(
            ["--runner", files.Runner, "--app", files.App, "--case", "grid", "--repetitions", "3",
                "--output", files.Output, "--detailed", "--", "--large", "value"],
            out PerformanceBenchmark.BenchmarkOptions? options,
            out string? error);

        Assert.That(valid, Is.True, error);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.Repetitions, Is.EqualTo(3));
        Assert.That(options.Detailed, Is.True);
        Assert.That(options.ChildArguments, Is.EqualTo(new[] { "--large", "value" }));
    }

    [Test]
    public void RejectsRepeatCountOutsideSupportedRange()
    {
        using var files = new BenchmarkFiles();

        bool valid = PerformanceBenchmark.TryRead(
            ["--runner", files.Runner, "--app", files.App, "--case", "counter", "--repetitions", "0", "--output", files.Output],
            out PerformanceBenchmark.BenchmarkOptions? options,
            out string? error);

        Assert.That(valid, Is.False);
        Assert.That(options, Is.Null);
        Assert.That(error, Does.Contain("between 1 and 100"));
    }

    private sealed class BenchmarkFiles : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"gubb-benchmark-test-{Guid.NewGuid():N}");

        public string Runner { get; }
        public string App { get; }
        public string Output { get; }

        public BenchmarkFiles()
        {
            Directory.CreateDirectory(_directory);
            Runner = Path.Combine(_directory, "runner.dll");
            App = Path.Combine(_directory, "application.exe");
            Output = Path.Combine(_directory, "output");
            File.WriteAllText(Runner, "runner");
            File.WriteAllText(App, "application");
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
    }
}
