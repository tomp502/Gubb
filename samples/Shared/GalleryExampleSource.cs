using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Gubb.Playground;

public static class GalleryExampleSource
{
    internal readonly record struct Example(string SamplePath, string ResourceName, bool WholeFile = false);

    private static readonly IReadOnlyDictionary<string, Example> Examples =
        new Dictionary<string, Example>(StringComparer.Ordinal)
        {
            ["rating.html"] = new("samples/Shared/CombinedThemes/CustomCombined.html", "Gubb.Playground.Gallery.CustomCombined.html"),
            ["rating.xaml"] = new("samples/Shared/CombinedThemes/Rating.xaml", "Gubb.Playground.Gallery.Rating.xaml", WholeFile: true),
            ["rating.qt"] = new("samples/Shared/CombinedThemes/Rating.ui", "Gubb.Playground.Gallery.Rating.ui", WholeFile: true),
            ["rating.cs"] = new("samples/Shared/CombinedThemesFormSample.cs", "Gubb.Playground.Gallery.CombinedThemesFormSample.cs"),
            ["rating.usage"] = new("samples/Shared/CombinedThemesFormSample.cs", "Gubb.Playground.Gallery.CombinedThemesFormSample.cs")
        };

    public static string Read(string key, string source)
    {
        if (!Examples.TryGetValue(key, out Example example))
            throw new ArgumentException($"Unknown Gallery source example '{key}'.", nameof(key));

        string content;
        if (example.WholeFile)
            content = source;
        else
        {
            int contentStart = MarkerBoundary(source, key, example.SamplePath,
                $"gallery-source:{key}:start", afterLine: true);
            int contentEnd = MarkerBoundary(source, key, example.SamplePath,
                $"gallery-source:{key}:end", afterLine: false);
            if (contentEnd < contentStart)
                throw new InvalidDataException($"Gallery example '{key}' has reversed markers in '{example.SamplePath}'.");

            content = source[contentStart..contentEnd];
        }
        content = content.Trim('\r', '\n');
        if (content.Length == 0)
            throw new InvalidDataException($"Gallery example '{key}' is empty in '{example.SamplePath}'.");

        return RemoveCommonIndentation(content);
    }

    public static string SamplePath(string key) => Examples.TryGetValue(key, out Example example)
        ? example.SamplePath
        : throw new ArgumentException($"Unknown Gallery source example '{key}'.", nameof(key));

    public static string ResourceName(string key) => Examples.TryGetValue(key, out Example example)
        ? example.ResourceName
        : throw new ArgumentException($"Unknown Gallery source example '{key}'.", nameof(key));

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
