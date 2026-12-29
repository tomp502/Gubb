using System.Diagnostics;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.UiPilot;

internal static class DesignerRunAutofocusCase
{
    private const string Source = """
        <div id="order" style="display: block">
          <input id="first" type="text" style="display: block">
          <input id="field" type="text" style="display: block" autofocus>
          <button id="read" style="display: block" on-click="read-field">Read</button>
          <label id="echo" style="display: block">Waiting</label>
        </div>
        """;

    internal static async Task<GubbTestReceipt> RunAsync(string executable,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token)
    {
        string fixturePath = Path.Combine(Path.GetTempPath(), $"Gubb.UiPilot.Runner-designer-run-autofocus-{Guid.NewGuid():N}");
        string compiledPath = Path.Combine(fixturePath, "autofocus.gubb");

        try
        {
            CreatePrivateDirectory(fixturePath);

            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
            CompiledUiDescription description = HtmlUiCompiler.Compile(Source, compiledPath, includeSourceMap: false);
            await using (var output = new FileStream(compiledPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                CompiledUiCodec.Write(output, description, registry);
            byte[] compiledBytes = await File.ReadAllBytesAsync(compiledPath, token);

            GubbTestReceipt legacyReceipt = await GubbTest.RunAsync(executable,
                CheckAutofocusAndReadAsync, new GubbTestOptions
                {
                    Arguments = ["--run", compiledPath],
                    AllowInitialCaptionClick = true
                }, token);
            emitReceipt(legacyReceipt);
            ValidateReceipt(legacyReceipt, "legacy compiled-file");

            Guid snapshotId = Guid.NewGuid();
            string snapshotDirectory = Path.Combine(Path.GetTempPath(), $"Gubb.Designer-{snapshotId:N}");
            string snapshotPath = Path.Combine(snapshotDirectory, "snapshot.run.json");
            try
            {
                CreatePrivateDirectory(snapshotDirectory);
                byte[] snapshot = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Version = 1,
                    CompiledUi = compiledBytes,
                    Title = "UiPilot Private Autofocus",
                    ThemeName = "Gubb Light",
                    FrameMode = UiFrameMode.GubbDrawn,
                    Width = 800d,
                    Height = 500d,
                    AppThemeCss = (byte[]?)null,
                    FrameCss = (byte[]?)null
                });
                await using (var output = new FileStream(snapshotPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await output.WriteAsync(snapshot, token);

                GubbTestReceipt privateReceipt = await GubbTest.RunAsync(executable,
                    CheckAutofocusAndReadAsync, new GubbTestOptions
                    {
                        Arguments = ["--run-private", snapshotId.ToString("N")],
                        AllowInitialCaptionClick = true
                    }, token);
                emitReceipt(privateReceipt);
                ValidateReceipt(privateReceipt, "private generic form");
                return privateReceipt;
            }
            finally
            {
                if (File.Exists(snapshotPath))
                    File.Delete(snapshotPath);
                if (Directory.Exists(snapshotDirectory))
                    Directory.Delete(snapshotDirectory);
            }
        }
        finally
        {
            if (File.Exists(compiledPath))
                File.Delete(compiledPath);
            if (Directory.Exists(fixturePath))
                Directory.Delete(fixturePath);
        }
    }

    private static async Task CheckAutofocusAndReadAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement field = window.ById("field");

        await window.PressAsync(GubbTestKey.Digit7, token);

        Stopwatch elapsed = Stopwatch.StartNew();
        GubbTestTextState fieldState;
        do
        {
            token.ThrowIfCancellationRequested();
            fieldState = await field.ReadTextStateAsync(token);
            if (!string.IsNullOrEmpty(fieldState.Text))
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }
        while (elapsed.Elapsed < TimeSpan.FromSeconds(2));

        GubbTestTextState firstState = await window.ById("first").ReadTextStateAsync(token);
        if (firstState.Text != string.Empty || firstState.CaretIndex != 0 ||
            fieldState.Text != "7" || fieldState.CaretIndex != 1)
            throw new InvalidDataException(
                $"Designer Run initial key differed; first text='{firstState.Text ?? "<unavailable>"}' caret={firstState.CaretIndex?.ToString() ?? "<unavailable>"}, " +
                $"field text='{fieldState.Text ?? "<unavailable>"}' caret={fieldState.CaretIndex?.ToString() ?? "<unavailable>"}.");

        await field.ExpectFocusedAsync(token);
        await window.ById("read").ClickAsync(token);
        await window.ById("echo").ExpectTextAsync("order: 7", token);
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(path, privateDirectory);
            return;
        }

        Directory.CreateDirectory(path);
    }

    private static void ValidateReceipt(GubbTestReceipt receipt, string route)
    {
        if (DesignerCaseSupport.ExpectedHost == "Wayland")
        {
            DesignerCaseSupport.RequireWaylandCompletion(receipt, requireNoInput: false);
            return;
        }

        bool hasExpectedWindow = receipt.Window is { } windowInfo &&
            DesignerCaseSupport.IsExpectedHost(windowInfo.Host) &&
            windowInfo.Handle != 0;
        bool closedNormally = receipt.ChildProcessId > 0 && receipt.ChildExitCode == 0 &&
            receipt.CloseRequested && !receipt.UserCloseRequested && !receipt.ForcedTermination &&
            receipt.CleanupErrors.Count == 0;
        if (receipt.Outcome != "passed" || !hasExpectedWindow || !closedNormally)
            throw ReceiptFailure($"Designer Run autofocus did not finish through the {route} route with the expected host and a normal owned-process close.", receipt);
    }

    private static InvalidDataException ReceiptFailure(string message, GubbTestReceipt receipt)
    {
        var error = new InvalidDataException(message);
        GubbTest.AttachReceipt(error, receipt);
        return error;
    }
}
