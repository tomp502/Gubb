using System.Reflection;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture, NonParallelizable]
public sealed partial class HeadlessToolCliTests
{
    [Test]
    public async Task UiPilotRunnerHelpAndUnknownCaseReturnBeforeAnyTargetLaunch()
    {
        CliResult help = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "--help");
        Assert.That(help.ExitCode, Is.Zero);
        Assert.That(help.StandardOutput, Does.Contain("Usage: Gubb.UiPilot.Runner"));
        Assert.That(help.StandardOutput, Does.Contain("Win32 or a local Linux X11 or Wayland session."));

        string linuxUsage = help.StandardOutput.Split(Environment.NewLine)
            .Single(line => line.StartsWith("Usage: Gubb.UiPilot.Runner <case> --app <absolute-linux-apphost>",
                StringComparison.Ordinal));
        Assert.That(linuxUsage, Does.Contain("held-key-controls"));
        Assert.That(linuxUsage, Does.Contain("contacts-appearance"));
        Assert.That(linuxUsage, Does.Not.Contain("quote-actions"));
        Assert.That(linuxUsage, Does.Not.Contain("places-rename"));
        Assert.That(linuxUsage, Does.Not.Contain("controls-periods"));
        Assert.That(linuxUsage, Does.Not.Contain("shipping-billing-orders"));
        Assert.That(linuxUsage, Does.Not.Contain("preferences-sections"));

        string windowsUsage = help.StandardOutput.Split(Environment.NewLine)
            .Single(line => line.StartsWith("Usage: Gubb.UiPilot.Runner <case> --app <published-exe>",
                StringComparison.Ordinal));
        Assert.That(windowsUsage, Does.Contain("shipping-billing-orders"));
        Assert.That(windowsUsage, Does.Contain("preferences-sections"));

        CliResult unknown = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "unknown-case", "--app", "safe-nonexistent-target");
        Assert.That(unknown.ExitCode, Is.EqualTo(2));
        Assert.That(unknown.StandardOutput, Is.Empty);
        Assert.That(unknown.StandardError, Does.Contain("Unknown test case 'unknown-case'"));
    }

    [Test]
    public async Task UiPilotRunnerRejectsFormerWslgOptionsBeforeCallingTheRunner()
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "calculator", "--wslg", "--distribution", "",
            "--app", "/safe/app", "--relay", "/safe/relay");

        AssertRunnerRefusalBeforeLaunch(result);
    }

    [Test]
    public async Task UiPilotRunnerRejectsChildArgumentsForOrdinarySampleStartupBeforeLaunching()
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "sample-startup", "--app",
            SafeRunnerAppPath("missing-sample"), "--", "--ui", "csharp");

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardOutput, Is.Empty);
        Assert.That(result.StandardError, Does.Contain(
            "The sample-startup case accepts no child arguments; it must exercise the sample's normal launch route."));
    }

    [TestCase("--not-a-catalogue-mode")]
    [TestCase("--frame-proof")]
    [TestCase("--app-vulkan")]
    [TestCase("--two-windows")]
    [TestCase("--post-result")]
    public async Task UiPilotRunnerRejectsUnsupportedCatalogueStartupModesBeforeLaunching(string mode)
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "catalogue-startup", "--app",
            SafeRunnerAppPath("missing-playground"), "--", mode);

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardOutput, Is.Empty);
        string host = OperatingSystem.IsLinux() ? "Wayland" : "Win32";
        Assert.That(result.StandardError, Does.Contain($"'{mode}' is not a supported {host} catalogue startup mode."));
    }

    [Test]
    public async Task UiPilotRunnerRejectsRetiredWslgStartupCommandsBeforeLaunching()
    {
        CliResult wslgCaseOnWin32 = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "wslg-sample-startup", "--app",
            SafeRunnerAppPath("missing-playground"));
        Assert.That(wslgCaseOnWin32.ExitCode, Is.EqualTo(2));
        Assert.That(wslgCaseOnWin32.StandardOutput, Is.Empty, "Unknown retired commands cannot emit a success receipt.");
        Assert.That(wslgCaseOnWin32.StandardError, Does.Contain("Unknown test case 'wslg-sample-startup'."));

        CliResult win32CaseOnWslg = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "sample-startup", "--wslg",
            "--distribution", "safe-distro", "--app", SafeRunnerAppPath("missing-playground"), "--relay", "/safe/missing-relay");
        AssertRunnerRefusalBeforeLaunch(win32CaseOnWslg);
    }

    [Test]
    public async Task UiPilotRunnerRejectsOrdinaryPlaygroundStartupBecauseItCanOpenMultipleWindows()
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "sample-startup", "--app",
            SafeRunnerAppPath(OperatingSystem.IsLinux() ? "Gubb.Playground.Wayland" : "Gubb.Playground.Win32.exe"));

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardOutput, Is.Empty);
        Assert.That(result.StandardError, Does.Contain(
            "The Playground ordinary route can open multiple windows; use catalogue-startup with a supported single-window mode."));
    }

    [Test, Platform("Linux")]
    public async Task UiPilotRunnerChecksSupportedAndRefusedLinuxNamesBeforeLaunching()
    {
        CliResult supported = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "held-key-controls", "--app",
            "/safe/missing-controls", "--", "--popup-controls");
        Assert.That(supported.ExitCode, Is.EqualTo(2));
        Assert.That(supported.StandardOutput, Is.Empty);
        Assert.That(supported.StandardError, Does.Contain(
            "The held-key-controls case requires -- --popup-controls --held-key-proof."));

        CliResult refused = await InvokeEntryPointAsync("Gubb.UiPilot.Runner", "controls-periods", "--app",
            "/safe/missing-controls", "--", "--registry");
        Assert.That(refused.ExitCode, Is.EqualTo(2));
        Assert.That(refused.StandardOutput, Is.Empty);
        Assert.That(refused.StandardError, Does.Contain("The local Linux driver does not yet support the 'controls-periods' case."));
    }

    private static void AssertRunnerRefusalBeforeLaunch(CliResult result)
    {
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardOutput, Is.Empty, "A refused invocation must not emit a success receipt.");
        Assert.That(result.StandardError, Does.Contain("Usage: Gubb.UiPilot.Runner"));
        Assert.That(result.StandardError, Does.Contain(OperatingSystem.IsLinux()
            ? "On Linux use:"
            : "Specify a Win32 or local Linux"));
    }

    private static string SafeRunnerAppPath(string fileName) => OperatingSystem.IsWindows()
        ? Path.Combine(@"C:\safe", fileName)
        : Path.Combine("/safe", fileName);

    private static async Task<CliResult> InvokeEntryPointAsync(string assemblyName, params string[] arguments)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var capturedOut = new StringWriter();
        using var capturedError = new StringWriter();
        try
        {
            Console.SetOut(capturedOut);
            Console.SetError(capturedError);
            MethodInfo entryPoint = Assembly.Load(assemblyName).EntryPoint
                ?? throw new InvalidOperationException($"{assemblyName} has no entry point.");
            object? result = entryPoint.Invoke(null, [arguments]);
            int exitCode = result switch
            {
                int code => code,
                Task<int> task => await task,
                Task task => await CompleteAsync(task),
                _ => 0
            };
            return new CliResult(exitCode, capturedOut.ToString(), capturedError.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static async Task<int> CompleteAsync(Task task)
    {
        await task;
        return 0;
    }

    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError);
}
