using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Gubb.Compilation;
using Gubb.Contracts.Hosting;
using Gubb.Designer;
using Gubb.Hosting;
using Gubb.Html;
using NUnit.Framework;
using PrivateRunSnapshot = Gubb.Designer.PrivateRunSnapshot;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class PublishedApplicationAssetAcceptanceTests
{
    [Test]
    [Explicit("Publishes ProjectWorkbench with a disposable candidate form; run as a focused acceptance check.")]
    public async Task ExplicitWorkbenchPublishEmbedsOnlyTheCandidateAndLeavesTrackedDefaultUnchanged()
    {
        Assert.That(OperatingSystem.IsWindows(), Is.True,
            "ProjectWorkbench publishes the Win32 Release configuration.");

        string root = FindRepositoryRoot();
        string applicationRoot = Path.Combine(root, "samples", "ProjectWorkbench");
        string project = Path.Combine(applicationRoot, "Gubb.ProjectWorkbench.csproj");
        string trackedResource = Path.Combine(applicationRoot, "workbench.gubb");
        string htmlSourcePath = Path.Combine(applicationRoot, "workbench.html");
        string cssSourcePath = Path.Combine(applicationRoot, "workbench.css");
        byte[] trackedDefault = File.ReadAllBytes(trackedResource);
        WorkbenchPublishResult? publish = null;

        using var temporary = new TemporaryDirectory();
        string candidateHtmlPath = Path.Combine(temporary.Path, "workbench.html");
        string candidateCssPath = Path.Combine(temporary.Path, "workbench.css");
        File.Copy(cssSourcePath, candidateCssPath);
        string candidateSource = File.ReadAllText(htmlSourcePath);
        const string buttonAnchor = "<button id=\"open-folder\" on-click=\"open-folder\">Open Folder</button>";
        Assert.That(candidateSource, Does.Contain(buttonAnchor));
        candidateSource = candidateSource.Replace(buttonAnchor,
            "<button id=\"open-folder\" on-click=\"open-folder\">Open Folder Candidate</button>", StringComparison.Ordinal);
        string candidateCss = File.ReadAllText(candidateCssPath);
        const string cssAnchor = "min-width: 520px;";
        Assert.That(candidateCss, Does.Contain(cssAnchor));
        File.WriteAllText(candidateCssPath, candidateCss.Replace(cssAnchor, "min-width: 521px;", StringComparison.Ordinal), new UTF8Encoding(false));
        File.WriteAllText(candidateHtmlPath, candidateSource, new UTF8Encoding(false));

        try
        {
            var compiled = HtmlUiCompiler.CompileWithRelativeCss(candidateSource, candidateHtmlPath,
                includeSourceMap: true, projectRoot: temporary.Path);
            byte[] expectedCandidate;
            using (var encoded = new MemoryStream())
            {
                CompiledUiCodec.Write(encoded, compiled.Description);
                expectedCandidate = encoded.ToArray();
            }
            Assert.That(expectedCandidate, Is.Not.EqualTo(trackedDefault),
                "The candidate must be distinguishable from the tracked default resource.");

            publish = await WorkbenchRun.PublishAsync(project, compiled.Description);
            Assert.That(publish.Succeeded, Is.True,
                $"ProjectWorkbench publish failed at {publish.FailedStep}: {publish.Error}. Log: {publish.LogPath}");
            string publishedAssembly = Path.Combine(publish.OutputDirectory, "Gubb.ProjectWorkbench.dll");
            Assert.That(publishedAssembly, Does.Exist);
            var context = new AssemblyLoadContext("published-workbench-candidate-" + Guid.NewGuid(), isCollectible: true);
            try
            {
                using var assemblyBytes = new MemoryStream(File.ReadAllBytes(publishedAssembly));
                Assembly assembly = context.LoadFromStream(assemblyBytes);
                const string resourceName = "Gubb.ProjectWorkbench.workbench.gubb";
                Assert.That(assembly.GetManifestResourceNames().Count(name => name == resourceName), Is.EqualTo(1));
                using Stream resource = assembly.GetManifestResourceStream(resourceName)
                    ?? throw new AssertionException($"Missing resource '{resourceName}'.");
                using var contents = new MemoryStream();
                resource.CopyTo(contents);
                Assert.That(contents.ToArray(), Is.EqualTo(expectedCandidate));
            }
            finally { context.Unload(); }
        }
        finally
        {
            if (publish is not null)
            {
                string outputDirectory = Path.GetFullPath(publish.OutputDirectory);
                string? publishRoot = Directory.GetParent(outputDirectory)?.FullName;
                string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                bool isExpectedOutput = string.Equals(Path.GetFileName(outputDirectory), "publish", StringComparison.Ordinal) &&
                    publishRoot is not null && Path.GetFileName(publishRoot).StartsWith("Gubb.ProjectWorkbench-", StringComparison.Ordinal) &&
                    string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(publishRoot) ?? string.Empty), tempRoot,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                if (isExpectedOutput && Directory.Exists(publishRoot!)) Directory.Delete(publishRoot!, recursive: true);
            }
            Assert.That(File.ReadAllBytes(trackedResource), Is.EqualTo(trackedDefault),
                "Candidate publishing must not modify the tracked default resource.");
        }
    }

    [Test]
    [Explicit("Publishes ProjectWorkbench with the applied Designer Run snapshot and checks its private resource.")]
    public async Task ExplicitConfiguredWorkbenchPublishEmbedsOnlyThePrivateRunSnapshot()
    {
        Assert.That(OperatingSystem.IsWindows(), Is.True,
            "ProjectWorkbench publishes the Win32 Release configuration.");

        string root = FindRepositoryRoot();
        string project = Path.Combine(root, "samples", "ProjectWorkbench", "Gubb.ProjectWorkbench.csproj");
        using var temporary = new TemporaryDirectory();
        string appCssPath = Path.Combine(temporary.Path, "app.css");
        string frameCssPath = Path.Combine(temporary.Path, "frame.css");
        CompiledUiDescription form = HtmlUiCompiler.Compile("<div id=\"root\">Candidate</div>",
            Path.Combine(temporary.Path, "candidate.html"), includeSourceMap: true);
        CompiledUiDescription appCss = HtmlUiCompiler.Compile("<style>div { color: #123456; }</style><div></div>",
            appCssPath, includeSourceMap: false);
        CompiledUiDescription frameCss = HtmlUiCompiler.Compile("<style>div { padding: 3px; }</style><div></div>",
            frameCssPath, includeSourceMap: false);
        var expected = new PrivateRunSnapshot(1, PrivateRunSnapshot.EncodeCompiledDescription(form),
            "Candidate Workbench", "Gubb Dark", UiFrameMode.Frameless, 760, 520,
            PrivateRunSnapshot.EncodeCompiledDescription(appCss), PrivateRunSnapshot.EncodeCompiledDescription(frameCss));
        byte[] expectedBytes = expected.Encode();
        WorkbenchPublishResult? publish = null;

        try
        {
            publish = await WorkbenchRun.PublishAsync(project, expected);
            Assert.That(publish.Succeeded, Is.True,
                $"Configured Workbench publish failed at {publish.FailedStep}: {publish.Error}. Log: {publish.LogPath}");

            string publishedAssembly = Path.Combine(publish.OutputDirectory, "Gubb.ProjectWorkbench.dll");
            var context = new AssemblyLoadContext("published-workbench-private-run-" + Guid.NewGuid(), isCollectible: true);
            try
            {
                using var assemblyBytes = new MemoryStream(File.ReadAllBytes(publishedAssembly));
                Assembly assembly = context.LoadFromStream(assemblyBytes);
                Assert.That(assembly.GetManifestResourceNames(), Is.EquivalentTo(["Gubb.ProjectWorkbench.private-run.json"]));
                using Stream resource = assembly.GetManifestResourceStream("Gubb.ProjectWorkbench.private-run.json")
                    ?? throw new AssertionException("Missing the configured private Run resource.");
                using var contents = new MemoryStream();
                resource.CopyTo(contents);
                Assert.That(contents.ToArray(), Is.EqualTo(expectedBytes));
                Assert.That(PrivateRunSnapshot.Read(contents.ToArray()).Encode(), Is.EqualTo(expectedBytes));
            }
            finally { context.Unload(); }
        }
        finally
        {
            if (publish is not null)
            {
                string outputDirectory = Path.GetFullPath(publish.OutputDirectory);
                string? publishRoot = Directory.GetParent(outputDirectory)?.FullName;
                string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                bool isExpectedOutput = string.Equals(Path.GetFileName(outputDirectory), "publish", StringComparison.Ordinal) &&
                    publishRoot is not null && Path.GetFileName(publishRoot).StartsWith("Gubb.ProjectWorkbench-", StringComparison.Ordinal) &&
                    string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(publishRoot) ?? string.Empty), tempRoot,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                if (isExpectedOutput && Directory.Exists(publishRoot!)) Directory.Delete(publishRoot!, recursive: true);
            }
        }
    }

    [Test]
    public void PrivateRunSnapshotKeepsAbsentAndExplicitCssOverridesDistinct()
    {
        CompiledUiDescription form = HtmlUiCompiler.Compile("<div></div>", "form.html", includeSourceMap: false);
        CompiledUiDescription explicitEmptyCss = HtmlUiCompiler.Compile("<div></div>", "empty-override.html", includeSourceMap: false);
        var noOverrides = PrivateRunSnapshot.Create(form, "Workbench", "Gubb Light", UiFrameMode.GubbDrawn,
            800, 600, null, null);
        var appOnly = PrivateRunSnapshot.Create(form, "Workbench", "Gubb Light", UiFrameMode.GubbDrawn,
            800, 600, explicitEmptyCss, null);
        var sharedSource = PrivateRunSnapshot.Create(form, "Workbench", "Gubb Light", UiFrameMode.GubbDrawn,
            800, 600, explicitEmptyCss, explicitEmptyCss);

        Assert.That(noOverrides.BuildAppThemeSheets(), Has.Length.EqualTo(1));
        Assert.That(noOverrides.BuildFrameThemeSheets(), Is.Null);
        Assert.That(appOnly.BuildAppThemeSheets(), Has.Length.EqualTo(2));
        Assert.That(appOnly.BuildFrameThemeSheets(), Is.Null);
        Assert.That(sharedSource.BuildAppThemeSheets(), Has.Length.EqualTo(2));
        Assert.That(sharedSource.BuildFrameThemeSheets(), Has.Length.EqualTo(2));
        Assert.That(sharedSource.AppThemeCss, Is.SameAs(sharedSource.FrameCss));
        Assert.That(PrivateRunSnapshot.Read(sharedSource.Encode()).Encode(), Is.EqualTo(sharedSource.Encode()));
    }

    [Test]
    [Explicit("Publishes four Release applications; run as a focused acceptance check.")]
    public async Task ReleasePublishesContainEveryTrackedFormResourceWithExactIdentityAndBytes()
    {
        Assert.That(OperatingSystem.IsWindows(), Is.True,
            "These application projects publish the Win32 Release configuration.");

        string root = FindRepositoryRoot();
        var assets = HeadlessToolCliTests.TrackedApplicationAssets;

        using var temporary = new TemporaryDirectory();
        foreach (string projectName in assets.Select(asset => asset.Project).Distinct())
        {
            string project = Path.Combine(root, "samples", projectName, "Gubb." + projectName + ".csproj");
            string output = Path.Combine(temporary.Path, projectName);
            ProcessResult publish = await RunDotnetAsync(root, "publish", project, "--configuration", "Release",
                "--runtime", "win-x64", "--self-contained", "false", "--output", output);
            Assert.That(publish.ExitCode, Is.EqualTo(0),
                $"Release publish failed for {projectName}.\n{publish.Output}");
        }

        foreach (var asset in assets)
        {
            string projectDirectory = Path.Combine(root, "samples", asset.Project);
            byte[] expected = File.ReadAllBytes(Path.Combine(projectDirectory, asset.Compiled));
            string publishedAssembly = Path.Combine(temporary.Path, asset.Project, asset.Assembly + ".dll");
            Assert.That(File.Exists(publishedAssembly), Is.True, $"Missing published assembly {publishedAssembly}.");

            var context = new AssemblyLoadContext("published-asset-" + Guid.NewGuid(), isCollectible: true);
            try
            {
                using var assemblyBytes = new MemoryStream(File.ReadAllBytes(publishedAssembly));
                Assembly assembly = context.LoadFromStream(assemblyBytes);
                string[] resourceNames = assembly.GetManifestResourceNames();
                Assert.That(resourceNames.Count(name => name == asset.Resource), Is.EqualTo(1),
                    $"Expected exactly one resource named {asset.Resource} in {publishedAssembly}.");
                using Stream resource = assembly.GetManifestResourceStream(asset.Resource)
                    ?? throw new AssertionException($"Missing resource '{asset.Resource}' in {publishedAssembly}.");
                using var contents = new MemoryStream();
                resource.CopyTo(contents);
                byte[] actual = contents.ToArray();
                Assert.That(actual.Length, Is.EqualTo(expected.Length),
                    $"Published resource length differs for {asset.Resource}.");
                Assert.That(actual, Is.EqualTo(expected),
                    $"Published resource bytes differ for {asset.Resource}.");
            }
            finally
            {
                context.Unload();
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Gubb.slnx")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate Gubb.slnx.");
    }

    private static async Task<ProcessResult> RunDotnetAsync(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            _ = await stdout;
            _ = await stderr;
            throw new TimeoutException($"dotnet {string.Join(' ', arguments)} did not finish within five minutes.");
        }
        return new ProcessResult(process.ExitCode, (await stdout) + (await stderr));
    }

    private sealed record ProcessResult(int ExitCode, string Output);

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gubb-published-assets-" + Guid.NewGuid());
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
