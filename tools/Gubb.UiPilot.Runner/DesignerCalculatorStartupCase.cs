using System.Text;
using Gubb.UiPilot;

internal static class DesignerCalculatorStartupCase
{
    internal static bool TryValidateArguments(string executable, string[] arguments, out string? error)
    {
        error = null;
        if (!string.Equals(Path.GetFileNameWithoutExtension(executable), "Gubb.Designer", StringComparison.OrdinalIgnoreCase))
        {
            error = "The designer-calculator-startup case requires the Gubb.Designer executable.";
            return false;
        }
        if (arguments is not [var htmlPath, "--project-root", var projectRoot] ||
            htmlPath.Contains('\0') || projectRoot.Contains('\0') ||
            !Path.IsPathFullyQualified(htmlPath) || !Path.IsPathFullyQualified(projectRoot))
        {
            error = "The designer-calculator-startup case requires an absolute calculator.html path followed by --project-root and its absolute directory.";
            return false;
        }

        string fullHtml;
        string fullRoot;
        try
        {
            fullHtml = Path.GetFullPath(htmlPath);
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        }
        catch (Exception pathError) when (pathError is ArgumentException or IOException or NotSupportedException)
        {
            error = "The supplied Calculator HTML path or project root is invalid.";
            return false;
        }
        StringComparison pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetFileName(fullHtml), "calculator.html", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(fullHtml), fullRoot, pathComparison) ||
            !File.Exists(fullHtml) || !File.Exists(Path.Combine(fullRoot, "calculator.css")))
        {
            error = "The designer-calculator-startup case requires existing calculator.html and calculator.css files directly under the supplied project root.";
            return false;
        }

        return true;
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, string[] childArguments,
        CancellationToken token)
    {
        string htmlPath = Path.GetFullPath(childArguments[0]);
        string root = Path.GetFullPath(childArguments[2]);
        string cssPath = Path.Combine(root, "calculator.css");
        byte[] originalHtml = await File.ReadAllBytesAsync(htmlPath, token);
        byte[] originalCss = await File.ReadAllBytesAsync(cssPath, token);
        string html = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(originalHtml);
        if (originalHtml.Length == 0 || originalCss.Length == 0 || !html.Contains("calculator.css", StringComparison.Ordinal))
            throw new InvalidDataException("The supplied Calculator HTML/CSS pair was empty or the HTML did not link calculator.css.");

        GubbTestWindowGeometry? initial = null;
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            GubbTestWindow window = app.MainWindow;
            GubbTestWindowGeometry first = await window.ReadGeometryAsync(caseToken);
            RequirePositiveGeometry(first);
            GubbTestTextState source = await window.ById("designer-source").ReadTextStateAsync(caseToken);
            if (source.Kind != "TextEditor" || source.Text != html)
                throw new InvalidDataException("Designer did not expose the exact supplied Calculator HTML in designer-source.");
            GubbTestElementObservation status = await window.ById("designer-status").ObserveForCaseAsync(caseToken);
            if (status.Kind != "Label" || status.Text != "Saved | preview current - Opened calculator.html.")
                throw new InvalidDataException("Designer did not report a successful calculator.html open and initial preview commit.");
            GubbTestElementObservation framePreview = await window.ById("designer-frame-preview").ObserveForCaseAsync(caseToken);
            if (!framePreview.Visible || !HasPositiveBounds(framePreview))
                throw new InvalidDataException("Designer frame preview was absent or had no positive projected bounds.");
            GubbTestWindowGeometry second = await window.ReadGeometryAsync(caseToken);
            RequirePositiveGeometry(second);
            if (second.Id != first.Id || second.Handle != first.Handle || second.ProcessId != first.ProcessId ||
                second.Renderer != first.Renderer || second.Frame != first.Frame)
                throw new InvalidDataException("Designer window identity or presentation changed between startup observations.");
            initial = first;
        }, new GubbTestOptions { Arguments = childArguments }, token);

        if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32" } closed ||
            initial is not { } opened || closed.Id != opened.Id || closed.Handle != opened.Handle ||
            receipt.ChildProcessId != opened.ProcessId || receipt.ChildExitCode != 0 ||
            !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination ||
            receipt.CleanupErrors.Count != 0)
            throw ReceiptFailure("The Calculator-in-Designer route did not retain its original Win32 window through normal owned-process close.", receipt);

        RequireUnchanged(htmlPath, originalHtml, "Calculator HTML changed during read-only startup verification.");
        RequireUnchanged(cssPath, originalCss, "Calculator CSS changed during read-only startup verification.");
        return receipt;
    }

    private static void RequirePositiveGeometry(GubbTestWindowGeometry geometry)
    {
        if (geometry.Host != "Win32" || geometry.Handle == 0 || geometry.ProcessId == 0 ||
            !double.IsFinite(geometry.Scale) || geometry.Scale <= 0 ||
            !double.IsFinite(geometry.ContentWidth) || geometry.ContentWidth <= 0 ||
            !double.IsFinite(geometry.ContentHeight) || geometry.ContentHeight <= 0 ||
            geometry.PixelWidth <= 0 || geometry.PixelHeight <= 0)
            throw new InvalidDataException("Designer did not publish positive Win32 window geometry.");
    }

    private static bool HasPositiveBounds(GubbTestElementObservation observation) =>
        observation.Left is { } left && double.IsFinite(left) &&
        observation.Top is { } top && double.IsFinite(top) &&
        observation.Width is { } width && double.IsFinite(width) && width > 0 &&
        observation.Height is { } height && double.IsFinite(height) && height > 0;

    private static void RequireUnchanged(string path, byte[] original, string message)
    {
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
            throw new InvalidDataException(message);
    }

    private static InvalidDataException ReceiptFailure(string message, GubbTestReceipt receipt)
    {
        var error = new InvalidDataException(message);
        error.Data["Gubb.UiPilot.Receipt"] = receipt;
        return error;
    }
}
