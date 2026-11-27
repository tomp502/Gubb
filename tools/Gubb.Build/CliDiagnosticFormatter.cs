using Gubb.Html;

internal static class CliDiagnosticFormatter
{
    internal static string Format(HtmlCompilationException error, IReadOnlyDictionary<string, string>? sourcePaths = null)
    {
        string? path = null;
        if (sourcePaths is not null) sourcePaths.TryGetValue(error.File, out path);
        if (path is null && Path.IsPathRooted(error.File)) path = error.File;
        if (path is null) return FormatToolError(error.Message);

        string prefix = $"{error.File}({error.Line},{error.Column}): ";
        string diagnostic = error.Message.StartsWith(prefix, StringComparison.Ordinal)
            ? error.Message[prefix.Length..]
            : error.Message;
        return $"{Path.GetFullPath(path)}({error.Line},{error.Column}): error GUBB1001: {diagnostic}";
    }

    internal static string FormatToolError(string message) => $"Gubb.Build: error GUBB1000: {message}";
}
