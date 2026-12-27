using System.Diagnostics;
using System.Text;
using Gubb.Compilation;

namespace Gubb.Designer;

internal sealed record WorkbenchPublishResult(
    bool Succeeded,
    string OutputDirectory,
    string LogPath,
    string? ExecutablePath,
    string? FailedStep,
    int? ExitCode,
    string? Error);

internal sealed record WorkbenchLaunchResult(Process? Process, string? Error)
{
    internal bool Succeeded => Process is not null;
}

/// <summary>Publishes a configured Workbench project with the current compiled form.</summary>
internal static class WorkbenchRun
{
    internal static async Task<WorkbenchPublishResult> PublishAsync(
        string projectPath,
        CompiledUiDescription description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(description);

        return await PublishAsync(projectPath, PrivateRunSnapshot.EncodeCompiledDescription(description),
            "workbench.gubb", cancellationToken).ConfigureAwait(false);
    }

    internal static Task<WorkbenchPublishResult> PublishAsync(
        string projectPath,
        PrivateRunSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(snapshot);
        return PublishAsync(projectPath, snapshot.Encode(), "workbench.run.json", cancellationToken);
    }

    private static async Task<WorkbenchPublishResult> PublishAsync(
        string projectPath,
        byte[] resourceBytes,
        string resourceFileName,
        CancellationToken cancellationToken)
    {

        string project = Path.GetFullPath(projectPath);
        if (!string.Equals(Path.GetFileName(project), "Gubb.ProjectWorkbench.csproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The project must be Gubb.ProjectWorkbench.csproj.", nameof(projectPath));
        if (!File.Exists(project))
            throw new FileNotFoundException("The configured ProjectWorkbench project does not exist.", project);

        string root = Directory.CreateTempSubdirectory("Gubb.ProjectWorkbench-").FullName;
        string resourceDirectory = Path.Combine(root, "resource");
        string artifactsDirectory = Path.Combine(root, "artifacts");
        string outputDirectory = Path.Combine(root, "publish");
        string logPath = Path.Combine(root, "publish.log");
        string resourcePath = Path.Combine(resourceDirectory, resourceFileName);
        string runtimeIdentifier = OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
        string executableName = OperatingSystem.IsWindows() ? "Gubb.ProjectWorkbench.exe" : "Gubb.ProjectWorkbench";
        string executablePath = Path.Combine(outputDirectory, executableName);
        Directory.CreateDirectory(resourceDirectory);
        Directory.CreateDirectory(outputDirectory);

        try
        {
            await File.WriteAllBytesAsync(resourcePath, resourceBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            await WriteLogAsync(logPath, $"Step: Write compiled resource\n{error}").ConfigureAwait(false);
            return new(false, outputDirectory, logPath, null, "Write compiled resource", null, error.Message);
        }

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("publish");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--runtime");
        start.ArgumentList.Add(runtimeIdentifier);
        start.ArgumentList.Add("--self-contained");
        start.ArgumentList.Add("false");
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(outputDirectory);
        start.ArgumentList.Add("--artifacts-path");
        start.ArgumentList.Add(artifactsDirectory);
        start.ArgumentList.Add("-p:GubbWorkbenchFormResource=" + resourcePath);

        ProcessResult publish;
        try
        {
            publish = await RunProcessAsync(start, cancellationToken).ConfigureAwait(false);
            await WriteLogAsync(logPath, FormatProcessLog("Step: dotnet publish", publish)).ConfigureAwait(false);
        }
        catch (OperationCanceledException error)
        {
            await WriteLogAsync(logPath, "Step: dotnet publish\nPublish cancelled.").ConfigureAwait(false);
            return new(false, outputDirectory, logPath, null, "dotnet publish", null, error.Message);
        }
        catch (Exception error)
        {
            await WriteLogAsync(logPath, $"Step: dotnet publish\n{error}").ConfigureAwait(false);
            return new(false, outputDirectory, logPath, null, "dotnet publish", null, error.Message);
        }

        if (publish.ExitCode != 0)
            return new(false, outputDirectory, logPath, null, "dotnet publish", publish.ExitCode,
                $"dotnet publish exited with code {publish.ExitCode}.");
        if (!File.Exists(executablePath))
        {
            await AppendLogAsync(logPath, $"Step: Locate executable\nExpected publish output was not found: {executablePath}").ConfigureAwait(false);
            return new(false, outputDirectory, logPath, null, "Locate executable", null,
                "The expected ProjectWorkbench executable was not produced.");
        }

        return new(true, outputDirectory, logPath, executablePath, null, publish.ExitCode, null);
    }

    /// <summary>Starts only a successful publish result; the caller owns session checks and the returned process.</summary>
    internal static WorkbenchLaunchResult Launch(WorkbenchPublishResult publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if (!publish.Succeeded || string.IsNullOrWhiteSpace(publish.ExecutablePath))
            return new(null, "The Workbench publish result is not successful.");
        if (!File.Exists(publish.ExecutablePath))
            return new(null, $"The published executable no longer exists: {publish.ExecutablePath}");

        try
        {
            var start = new ProcessStartInfo(publish.ExecutablePath)
            {
                WorkingDirectory = publish.OutputDirectory,
                UseShellExecute = false
            };
            Process? process = Process.Start(start);
            return process is null
                ? new(null, "The operating system did not return a process for the published executable.")
                : new(process, null);
        }
        catch (Exception error)
        {
            return new(null, error.Message);
        }
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool OutputTruncated);

    private static async Task<ProcessResult> RunProcessAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException($"Could not start '{start.FileName}'.");
        Task<(string Text, bool Truncated)> stdout = ReadBoundedAsync(process.StandardOutput);
        Task<(string Text, bool Truncated)> stderr = ReadBoundedAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        (string stdoutText, bool stdoutTruncated) = await stdout.ConfigureAwait(false);
        (string stderrText, bool stderrTruncated) = await stderr.ConfigureAwait(false);
        return new ProcessResult(process.ExitCode, stdoutText, stderrText, stdoutTruncated || stderrTruncated);
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(StreamReader reader)
    {
        const int maximumCharacters = 512 * 1024;
        var captured = new StringBuilder(Math.Min(maximumCharacters, 16 * 1024));
        var buffer = new char[8192];
        bool truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            int remaining = maximumCharacters - captured.Length;
            if (remaining > 0) captured.Append(buffer, 0, Math.Min(read, remaining));
            if (read > remaining) truncated = true;
        }
        return (captured.ToString(), truncated);
    }

    private static string FormatProcessLog(string step, ProcessResult result) =>
        $"{step}\nExit code: {result.ExitCode}\n--- stdout ---\n{result.StandardOutput}\n--- stderr ---\n{result.StandardError}" +
        (result.OutputTruncated ? "\n[Process output truncated after 512 KiB per stream.]" : "");

    private static Task WriteLogAsync(string path, string value) => File.WriteAllTextAsync(path, value);
    private static Task AppendLogAsync(string path, string value) => File.AppendAllTextAsync(path, Environment.NewLine + value);
}
