using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture, NonParallelizable]
public sealed class TwoFormStarterPublishAcceptanceTests
{
    [Test, Explicit("Requires the exact local Gubb package feed and runs real MSBuild build/publish operations.")]
    public async Task TwoFormBuildAndPublishPreserveLastGoodArtifactsAcrossMetadataFailures()
    {
        string feed = Environment.GetEnvironmentVariable("GUBB_PACKAGE_FEED") ?? string.Empty;
        Assert.That(Directory.Exists(feed), Is.True, $"Set GUBB_PACKAGE_FEED to a local feed containing the required Gubb packages: {feed}");

        string repository = FindRepositoryRoot();
        using var temporary = new TemporaryDirectory();
        string projectDirectory = Path.Combine(temporary.Path, "Gubb.Starter.TwoForm");
        CopyDirectory(Path.Combine(repository, "samples", "Gubb.Starter.TwoForm"), projectDirectory);
        CopyDirectory(Path.Combine(repository, "samples", "Gubb.Starter"), Path.Combine(temporary.Path, "Gubb.Starter"));
        File.Copy(Path.Combine(repository, "global.json"), Path.Combine(temporary.Path, "global.json"));
        string projectFile = Path.Combine(projectDirectory, "Gubb.Starter.TwoForm.csproj");

        ProcessResult restore = await RunDotnetAsync(projectDirectory, feed, "tool", "restore", "--add-source", feed);
        Assert.That(restore.ExitCode, Is.Zero, restore.Output);
        string platform = OperatingSystem.IsWindows() ? "Win32" : "Wayland";
        ProcessResult initialBuild = await RunBuildOrPublishAsync(projectDirectory, projectFile, feed, platform, "Build");
        Assert.That(initialBuild.ExitCode, Is.Zero, initialBuild.Output);
        ProcessResult initialPublish = await RunBuildOrPublishAsync(projectDirectory, projectFile, feed, platform, "Publish");
        Assert.That(initialPublish.ExitCode, Is.Zero, initialPublish.Output);

        string intermediate = Path.Combine(projectDirectory, "obj", "Release", platform == "Win32" ? "net10.0-windows" : "net10.0");
        string outputDirectory = Path.Combine(projectDirectory, "bin", "Release", platform == "Win32" ? "net10.0-windows" : "net10.0", "publish");
        string assemblyPath = Path.Combine(outputDirectory, "Gubb.Starter.TwoForm.dll");
        var outputPaths = new[]
        {
            Path.Combine(intermediate, "CounterForm.gubb"),
            Path.Combine(intermediate, "StatusForm.gubb"),
            assemblyPath
        };
        Dictionary<string, byte[]> knownGood = Snapshot(outputPaths);

        SetFormMetadata(projectFile, "Forms/Status/Form.html", "OutputFile", "nested/../CounterForm.gubb");
        await AssertFailurePreservesAsync(projectDirectory, projectFile, feed, platform, outputPaths, knownGood,
            "outputs resolve to the same path");

        SetFormMetadata(projectFile, "Forms/Status/Form.html", "OutputFile", "StatusForm.gubb");
        SetFormMetadata(projectFile, "Forms/Status/Form.html", "ResourceName", "GubbStarter.TwoForm.Counter.gubb");
        await AssertFailurePreservesAsync(projectDirectory, projectFile, feed, platform, outputPaths, knownGood,
            "Duplicate embedded resource name 'GubbStarter.TwoForm.Counter.gubb'");

        SetFormMetadata(projectFile, "Forms/Status/Form.html", "ResourceName", "GubbStarter.TwoForm.Status.gubb");
        ProcessResult recoveredBuild = await RunBuildOrPublishAsync(projectDirectory, projectFile, feed, platform, "Build");
        Assert.That(recoveredBuild.ExitCode, Is.Zero, recoveredBuild.Output);
        ProcessResult recoveredPublish = await RunBuildOrPublishAsync(projectDirectory, projectFile, feed, platform, "Publish");
        Assert.That(recoveredPublish.ExitCode, Is.Zero, recoveredPublish.Output);

        VerifyManifestResource(assemblyPath, "GubbStarter.TwoForm.Counter.gubb", outputPaths[0]);
        VerifyManifestResource(assemblyPath, "GubbStarter.TwoForm.Status.gubb", outputPaths[1]);
    }

    private static async Task AssertFailurePreservesAsync(string directory, string projectFile, string feed,
        string platform, string[] paths, IReadOnlyDictionary<string, byte[]> knownGood, string diagnostic)
    {
        ProcessResult build = await RunBuildOrPublishAsync(directory, projectFile, feed, platform, "Build");
        Assert.That(build.ExitCode, Is.Not.Zero, build.Output);
        Assert.That(build.Output, Does.Contain(diagnostic));
        AssertSnapshot(paths, knownGood);

        ProcessResult publish = await RunBuildOrPublishAsync(directory, projectFile, feed, platform, "Publish");
        Assert.That(publish.ExitCode, Is.Not.Zero, publish.Output);
        Assert.That(publish.Output, Does.Contain(diagnostic));
        AssertSnapshot(paths, knownGood);
    }

    private static Dictionary<string, byte[]> Snapshot(IEnumerable<string> paths) =>
        paths.ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static void AssertSnapshot(IEnumerable<string> paths, IReadOnlyDictionary<string, byte[]> expected)
    {
        foreach (string path in paths)
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(expected[path]), $"A failed starter operation changed {path}.");
    }

    private static void VerifyManifestResource(string assemblyPath, string resourceName, string compiledPath)
    {
        Assembly assembly = Assembly.Load(File.ReadAllBytes(assemblyPath));
        using Stream resource = assembly.GetManifestResourceStream(resourceName)
            ?? throw new AssertionException($"Published assembly is missing '{resourceName}'.");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        Assert.That(bytes.ToArray(), Is.EqualTo(File.ReadAllBytes(compiledPath)), $"Published resource '{resourceName}' differs from {compiledPath}.");
    }

    private static void SetFormMetadata(string projectFile, string identity, string name, string value)
    {
        XDocument document = XDocument.Load(projectFile);
        XElement form = document.Descendants("GubbStarterForm").Single(item => (string?)item.Attribute("Include") == identity);
        form.SetAttributeValue(name, value);
        document.Save(projectFile);
    }

    private static Task<ProcessResult> RunDotnetAsync(string directory, string feed, params string[] arguments) =>
        RunProcessAsync("dotnet", directory, feed, TimeSpan.FromMinutes(5), arguments);

    private static Task<ProcessResult> RunBuildOrPublishAsync(string directory, string projectFile, string feed,
        string platform, string target)
    {
        string? fullMsbuild = Environment.GetEnvironmentVariable("GUBB_FULL_MSBUILD_EXE");
        if (!string.IsNullOrWhiteSpace(fullMsbuild))
        {
            Assert.That(File.Exists(fullMsbuild), Is.True, $"GUBB_FULL_MSBUILD_EXE does not exist: {fullMsbuild}");
            return RunProcessAsync(fullMsbuild, directory, feed, TimeSpan.FromMinutes(5),
                projectFile, "/restore", "/target:" + target, "/property:Configuration=Release",
                "/property:GubbStarterPlatform=" + platform, "/nologo", "/verbosity:minimal");
        }

        return RunProcessAsync("dotnet", directory, feed, TimeSpan.FromMinutes(5),
            target == "Build" ? "build" : "publish", projectFile, "-c", "Release", "-p:GubbStarterPlatform=" + platform);
    }

    private static async Task<ProcessResult> RunProcessAsync(string executable, string directory, string feed,
        TimeSpan timeout, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.Environment["GUBB_PACKAGE_FEED"] = feed;
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeoutSource = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        {
            Exception? terminationFailure = null;
            try { process.Kill(entireProcessTree: true); }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                terminationFailure = exception;
            }
            await process.WaitForExitAsync();
            string timedOutOutput = (await stdout) + (await stderr);
            string teardown = terminationFailure is null ? string.Empty : $" Process-tree teardown reported: {terminationFailure.Message}.";
            throw new TimeoutException($"{executable} {string.Join(" ", arguments)} timed out after {timeout}.{teardown} Output: {timedOutOutput}");
        }
        return new ProcessResult(process.ExitCode, (await stdout) + (await stderr));
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "Gubb.slnx"))) return current.FullName;
        throw new DirectoryNotFoundException("Could not locate Gubb.slnx from the test output directory.");
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        foreach (string child in Directory.EnumerateDirectories(source))
        {
            string name = Path.GetFileName(child);
            if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(".vs", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyDirectory(child, Path.Combine(destination, name));
        }
    }

    private sealed record ProcessResult(int ExitCode, string Output);

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Gubb.Project.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
