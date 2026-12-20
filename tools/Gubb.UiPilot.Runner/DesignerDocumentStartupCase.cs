using System.Text;
using Gubb.Html;
using Gubb.UiPilot;

internal static class DesignerDocumentStartupCase
{
    internal static bool TryValidateArguments(string executable, string[] arguments, out string? error)
    {
        error = null;
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
        {
            error = "The designer-document-startup case requires the Gubb.Designer executable.";
            return false;
        }
        if (arguments is not [var htmlPath, "--project-root", var projectRoot] ||
            htmlPath.Contains('\0') || projectRoot.Contains('\0') ||
            !Path.IsPathFullyQualified(htmlPath) || !Path.IsPathFullyQualified(projectRoot))
        {
            error = "The designer-document-startup case requires an absolute HTML path followed by --project-root and its absolute directory.";
            return false;
        }
        try
        {
            string fullHtml = Path.GetFullPath(htmlPath);
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
            string relativeHtml = Path.GetRelativePath(fullRoot, fullHtml);
            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!Directory.Exists(fullRoot) || !File.Exists(fullHtml) ||
                Path.GetExtension(fullHtml).ToLowerInvariant() is not (".html" or ".htm") ||
                Path.IsPathRooted(relativeHtml) || relativeHtml == ".." ||
                relativeHtml.StartsWith(".." + Path.DirectorySeparatorChar, pathComparison) ||
                relativeHtml.StartsWith(".." + Path.AltDirectorySeparatorChar, pathComparison))
            {
                error = "The designer-document-startup HTML file must exist inside the supplied project root.";
                return false;
            }
        }
        catch (Exception pathError) when (pathError is ArgumentException or IOException or NotSupportedException)
        {
            error = "The supplied HTML path or project root is invalid.";
            return false;
        }
        return true;
    }
    internal static async Task<GubbTestReceipt> RunAsync(string executable, string[] childArguments,
        CancellationToken token)
    {
        string htmlPath = Path.GetFullPath(childArguments[0]);
        string root = Path.GetFullPath(childArguments[2]);
        byte[] originalHtml = await File.ReadAllBytesAsync(htmlPath, token);
        string html = ReadHtml(originalHtml);
        if (originalHtml.Length == 0)
            throw new InvalidDataException("The supplied Designer HTML file was empty.");
        IReadOnlyDictionary<string, byte[]> originalInputs = ReadLinkedInputBytes(htmlPath, root, html);
        GubbTestWindowGeometry? initial = null;
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            GubbTestWindow window = app.MainWindow;
            GubbTestWindowGeometry first = await window.ReadGeometryAsync(caseToken);
            RequirePositiveGeometry(first);
            if (first.Renderer is not ("GDI" or "Vulkan"))
                throw new InvalidDataException($"Designer reported unsupported renderer '{first.Renderer}'.");
            GubbTestTextState source = await window.ById("designer-source").ReadTextStateAsync(caseToken);
            if (source.Kind != "TextEditor" || string.IsNullOrWhiteSpace(source.Text) ||
                !string.Equals(source.Text, html, StringComparison.Ordinal))
                throw new InvalidDataException("Designer did not load the exact supplied HTML into designer-source.");
            GubbTestElementObservation status = await window.ById("designer-status").ObserveForCaseAsync(caseToken);
            string expectedStatus = $"Saved | preview current - Opened {Path.GetFileName(htmlPath)}.";
            if (status.Kind != "Label" || status.Text != expectedStatus)
                throw new InvalidDataException($"Designer did not report a committed preview for the supplied document; expected '{expectedStatus}', observed '{status.Text ?? "<empty>"}'.");
            GubbTestElementObservation preview = await window.ById("designer-frame-preview").ObserveForCaseAsync(caseToken);
            if (!preview.Visible || !HasPositiveBounds(preview))
                throw new InvalidDataException("Designer frame preview was absent or had no positive projected bounds.");
            GubbTestWindowGeometry second = await window.ReadGeometryAsync(caseToken);
            RequirePositiveGeometry(second);
            if (second.Id != first.Id || second.Handle != first.Handle || second.ProcessId != first.ProcessId ||
                second.Renderer != first.Renderer || second.Frame != first.Frame)
                throw new InvalidDataException("Designer window identity or presentation changed during document startup observations.");
            initial = first;
        }, new GubbTestOptions { Arguments = childArguments }, token);
        if (receipt.Outcome != "passed" || receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) ||
            closed.Renderer is not ("GDI" or "Vulkan") || initial is not { } opened ||
            closed.Id != opened.Id || closed.Handle != opened.Handle || receipt.ChildProcessId != opened.ProcessId ||
            receipt.ChildExitCode != 0 || !receipt.CloseRequested || receipt.UserCloseRequested ||
            receipt.ForcedTermination || receipt.CleanupErrors.Count != 0 ||
            receipt.Steps.Any(step => step.AttemptedInputEvents != 0 || step.InsertedInputEvents != 0))
            throw ReceiptFailure("Designer document startup did not retain its Win32 window through zero-input normal owned-process close.", receipt);
        try
        {
            RequireUnchanged(htmlPath, originalHtml, "Designer document startup changed the HTML file bytes.");
            foreach ((string path, byte[] originalBytes) in originalInputs)
                RequireUnchanged(path, originalBytes, $"Designer document startup changed linked input '{Path.GetFileName(path)}'.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            GubbTest.AttachReceipt(error, receipt);
            throw;
        }
        return receipt;
    }

    private static string ReadHtml(byte[] bytes)
    {
        string html = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        return html.TrimStart('\uFEFF');
    }

    private static IReadOnlyDictionary<string, byte[]> ReadLinkedInputBytes(string htmlPath, string root, string html)
    {
        var images = new List<RelativeImageInput>();
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, htmlPath, includeSourceMap: false,
            projectRoot: root, imageInputsRead: imageInputs => images.AddRange(imageInputs));
        var inputs = new Dictionary<string, byte[]>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal);
        IEnumerable<string> linkedPaths = compiled.Inputs.Select(input => input.Path)
            .Concat(compiled.HtmlPartials.Select(partial => partial.Path))
            .Concat(images.Select(image => image.Path));
        foreach (string path in linkedPaths)
        {
            string fullPath = Path.GetFullPath(path);
            inputs.TryAdd(fullPath, File.ReadAllBytes(fullPath));
        }

        return inputs;
    }
    private static void RequirePositiveGeometry(GubbTestWindowGeometry geometry)
    {
        if (!DesignerCaseSupport.IsExpectedHost(geometry.Host) || !DesignerCaseSupport.HasExpectedHandle(geometry) || geometry.ProcessId == 0 ||
            !double.IsFinite(geometry.Scale) || geometry.Scale <= 0 ||
            !double.IsFinite(geometry.ContentWidth) || geometry.ContentWidth <= 0 ||
            !double.IsFinite(geometry.ContentHeight) || geometry.ContentHeight <= 0 ||
            geometry.PixelWidth <= 0 || geometry.PixelHeight <= 0)
            throw new InvalidDataException("Designer did not publish positive window geometry.");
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
        GubbTest.AttachReceipt(error, receipt);
        return error;
    }
}
