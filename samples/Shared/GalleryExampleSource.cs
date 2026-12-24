using System;
using System.IO;
using System.Linq;

namespace Gubb.Playground;

public static class GalleryExampleSource
{
    internal readonly record struct Example(string SamplePath, string ResourceName, bool WholeFile = false);

    private const string GalleryResourcePrefix = "Gubb.Playground.Gallery.";
    private const string HtmlSourcePath = "samples/Shared/CombinedThemes/CustomCombined.html";
    private const string GalleryExamplesPath = "samples/Shared/GalleryExamples.cs";
    private const string GalleryExamplesResource = GalleryResourcePrefix + "GalleryExamples.cs";

    public static string Read(string key, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(source);

        Example example = Describe(key);
        if (example.WholeFile)
            return NonEmpty(key, source);

        string content = ExtractMarkedContent(key, source, example.SamplePath);
        return NonEmpty(key, content);
    }

    internal static bool HasMarkedExample(string key, string source)
    {
        Example example = Describe(key);
        if (example.WholeFile)
            throw new ArgumentException($"Gallery example '{key}' is a whole-file source, not a marked example.", nameof(key));

        string startMarker = $"gallery-source:{key}:start";
        string endMarker = $"gallery-source:{key}:end";
        int start = source.IndexOf(startMarker, StringComparison.Ordinal);
        int end = source.IndexOf(endMarker, StringComparison.Ordinal);
        bool hasStart = start >= 0;
        bool hasEnd = end >= 0;
        if (!hasStart && !hasEnd) return false;
        if (!hasStart || !hasEnd)
            throw new InvalidDataException($"Gallery example '{key}' has only one of its source markers in '{example.SamplePath}'.");
        if (source.IndexOf(startMarker, start + startMarker.Length, StringComparison.Ordinal) >= 0 ||
            source.IndexOf(endMarker, end + endMarker.Length, StringComparison.Ordinal) >= 0 || start >= end)
            throw new InvalidDataException($"Gallery example '{key}' has duplicate or reversed source markers in '{example.SamplePath}'.");
        return true;
    }

    public static string SamplePath(string key) => Describe(key).SamplePath;

    public static string ResourceName(string key) => Describe(key).ResourceName;

    private static Example Describe(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key == "rating.cs")
            return new("samples/Shared/CombinedThemesFormSample.cs", GalleryResourcePrefix + "CombinedThemesFormSample.cs");
        if (key == "rating.usage")
            return new("samples/Shared/CombinedThemesFormSample.cs", GalleryResourcePrefix + "CombinedThemesFormSample.cs");

        int separator = key.LastIndexOf('.');
        if (separator <= 0 || separator == key.Length - 1)
            throw new ArgumentException($"Unknown Gallery source example '{key}'.", nameof(key));
        string controlKey = key[..separator];
        string suffix = key[(controlKey.Length + 1)..];
        if (suffix == "html")
            return new(HtmlSourcePath, GalleryResourcePrefix + "CustomCombined.html");
        if (suffix == "css")
            return new(HtmlSourcePath, GalleryResourcePrefix + "CustomCombined.html");
        if (suffix is "cs" or "usage")
            return new(GalleryExamplesPath, GalleryExamplesResource);
        if (suffix == "xaml")
        {
            string name = PascalName(controlKey);
            return new($"samples/Shared/CombinedThemes/{name}.xaml", GalleryResourcePrefix + name + ".xaml", WholeFile: true);
        }
        if (suffix == "qt")
        {
            string name = PascalName(controlKey);
            return new($"samples/Shared/CombinedThemes/{name}.ui", GalleryResourcePrefix + name + ".ui", WholeFile: true);
        }

        throw new ArgumentException($"Unknown Gallery source example '{key}'.", nameof(key));
    }

    private static string ExtractMarkedContent(string key, string source, string samplePath)
    {
        int contentStart = MarkerBoundary(source, key, samplePath, $"gallery-source:{key}:start", afterLine: true);
        int contentEnd = MarkerBoundary(source, key, samplePath, $"gallery-source:{key}:end", afterLine: false);
        if (contentEnd < contentStart)
            throw new InvalidDataException($"Gallery example '{key}' has reversed markers in '{samplePath}'.");

        return RemoveCommonIndentation(source[contentStart..contentEnd].Trim('\r', '\n'));
    }

    private static string NonEmpty(string key, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException($"Gallery example '{key}' is empty.");
        return content;
    }

    private static string PascalName(string key) => string.Concat(key.Split('-').Select(part =>
        part.Length == 0 ? string.Empty : char.ToUpperInvariant(part[0]) + part[1..]));

    private static string RemoveCommonIndentation(string content)
    {
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int indentation = lines
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.TakeWhile(character => character is ' ' or '\t').Count())
            .DefaultIfEmpty(0)
            .Min();
        return string.Join("\n", lines.Select(line => line.Length >= indentation ? line[indentation..] : line)).Trim('\n');
    }

    private static int MarkerBoundary(string source, string key, string fileName, string marker, bool afterLine)
    {
        int markerIndex = source.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
            throw new InvalidDataException($"Gallery example '{key}' is missing marker '{marker}' in '{fileName}'.");

        int nextMarkerIndex = markerIndex + marker.Length;
        if (nextMarkerIndex < source.Length && source.IndexOf(marker, nextMarkerIndex, StringComparison.Ordinal) >= 0)
            throw new InvalidDataException($"Gallery example '{key}' has duplicate marker '{marker}' in '{fileName}'.");

        int lineStart = source.LastIndexOf('\n', Math.Max(0, markerIndex - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int lineEnd = source.IndexOf('\n', markerIndex);
        if (afterLine) return lineEnd < 0 ? source.Length : lineEnd + 1;
        return lineStart;
    }
}
