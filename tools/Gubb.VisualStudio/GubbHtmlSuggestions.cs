using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gubb.Compilation;
using Gubb.Designer.CanvasProtocol;

namespace Gubb.VisualStudio;

internal sealed class GubbHtmlSuggestions
{
    internal sealed record Choice(string Name, string Description, string[]? InputTypes = null);
    internal sealed record Completion(int Start, int Length, IReadOnlyList<Choice> Choices);
    private sealed record Element(Choice Tag, IReadOnlyList<Choice> Attributes);

    private readonly Dictionary<string, Element> _elements = new(StringComparer.OrdinalIgnoreCase);

    internal static GubbHtmlSuggestions? Read(DesignerProject project, string? currentForm = null)
    {
        if (!File.Exists(project.HtmlCustomData)) return null;
        using var file = File.OpenRead(project.HtmlCustomData);
        using var data = JsonDocument.Parse(file);
        var result = new GubbHtmlSuggestions();
        foreach (JsonElement tag in data.RootElement.GetProperty("tags").EnumerateArray())
        {
            Choice name = ReadChoice(tag);
            Choice[] attributes = tag.TryGetProperty("attributes", out var entries)
                ? entries.EnumerateArray().Select(ReadChoice).ToArray() : Array.Empty<Choice>();
            result._elements.Add(name.Name, new Element(name, attributes));
        }
        result.AddProjectElements(project, currentForm);
        return result;

        static Choice ReadChoice(JsonElement element)
        {
            string name = element.GetProperty("name").GetString()!;
            string description = element.TryGetProperty("description", out var value) ? value.ToString() : string.Empty;
            string[]? types = element.TryGetProperty("gubbInputTypes", out var inputs)
                ? inputs.EnumerateArray().Select(input => input.GetString()!).ToArray() : null;
            return new Choice(name, "Gubb SDK · " + description, types);
        }
    }

    private void AddProjectElements(DesignerProject project, string? currentForm)
    {
        var candidates = new List<Element>();
        string? ownTag = null;
        foreach (var form in project.Forms)
        {
            if (!File.Exists(form.FullPath)) continue;
            AddFile(form.OutputFile, "Gubb form output");
            if (string.Equals(form.FullPath, currentForm, StringComparison.OrdinalIgnoreCase))
                ownTag = candidates.Last().Tag.Name;
        }
        foreach (string wrapper in project.Wrappers.Where(File.Exists))
            AddFile(wrapper, "Gubb wrapper");

        string catalogue = project.ComponentCatalogue;
        if (File.Exists(catalogue))
        {
            try
            {
                using var file = File.OpenRead(catalogue);
                using var data = JsonDocument.Parse(file);
                candidates.AddRange(LibraryElements(data.RootElement).ToArray());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or KeyNotFoundException)
            {
                // A build may be replacing the catalogue. Keep the SDK and project names.
            }
        }

        foreach (var group in candidates.GroupBy(item => item.Tag.Name, StringComparer.Ordinal))
        {
            string name = group.Key;
            if (name == ownTag) continue;
            if (!HtmlElementName.IsNamedElementName(name) || name.StartsWith("gubb-", StringComparison.Ordinal)) continue;
            if (group.Count() == 1 && !_elements.ContainsKey(name)) _elements.Add(name, group.Single());
        }

        void AddFile(string path, string kind)
        {
            var tag = new Choice(HtmlElementName.MarkupName(Path.GetFileNameWithoutExtension(path)), kind + " · " + path);
            candidates.Add(new Element(tag, Array.Empty<Choice>()));
        }
    }

    private static IEnumerable<Element> LibraryElements(JsonElement catalogue)
    {
        foreach (var component in catalogue.EnumerateArray())
        {
            string key = component.GetProperty("Key").GetString()!;
            var bindings = new List<Choice>();
            foreach (var property in component.GetProperty("Properties").EnumerateArray())
            {
                string name = property.GetProperty("Name").GetString()!;
                string slot = ComponentBindingSpelling.ToBindingName(name);
                string binding = "bind-" + slot;
                bool host = ComponentBindingSpelling.IsHtmlHostSlot(slot);
                bool twoWay = !host && property.GetProperty("PropertyDescriptorName").ValueKind == JsonValueKind.String;
                string help = (host ? "Host" : key) + " · " + name + " · ";
                bindings.Add(new Choice(binding, help + (twoWay ? "two-way by default" : "one-way")));
                bindings.Add(new Choice(binding + ".one-way", help + "model to control"));
                if (twoWay)
                    bindings.Add(new Choice(binding + ".two-way", help + "model and control update each other"));
            }
            var known = bindings.GroupBy(item => item.Name).Where(group => group.Count() == 1)
                .Select(group => group.Single()).ToArray();
            foreach (var alias in component.GetProperty("MarkupNames").EnumerateArray())
            {
                if (alias.GetProperty("Compiler").GetString() != "html") continue;
                string name = alias.GetProperty("Name").GetString()!;
                yield return new Element(new Choice(name, "Gubb library · " + key), known);
            }
        }
    }

    // Scan the current start tag only. A value, comment or incomplete quote is
    // never an attribute-name position. The compiler owns markup validation.
    private static readonly Regex Attribute = new(
        """\G\s+(?<name>[\w.:-]+)(?:\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s"'<>=]+)))?""",
        RegexOptions.CultureInvariant);

    internal Completion? At(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length) return null;
        int open = text.LastIndexOf('<', caret - 1);
        if (open < 0 || text.LastIndexOf("<!--", caret - 1, StringComparison.Ordinal) >
            text.LastIndexOf("-->", caret - 1, StringComparison.Ordinal)) return null;
        int start = open + 1;
        int end = start;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '-')) end++;
        if (caret <= end)
            return Complete(start, end, _elements.Values.Select(element => element.Tag)
                .Where(tag => tag.Name.IndexOf('-') >= 0));
        if (start == end || !_elements.TryGetValue(text.Substring(start, end - start), out var tag))
            return null;

        int tokenStart = -1;
        int tokenEnd = -1;
        var supplied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int position = end;
        while (position < text.Length)
        {
            Match match = Attribute.Match(text, position);
            if (!match.Success) break;
            Group name = match.Groups["name"];
            int afterName = name.Index + name.Length;
            if (caret > position && caret <= afterName)
            {
                tokenStart = Math.Min(caret, name.Index);
                tokenEnd = caret < name.Index ? caret : afterName;
            }
            if (caret < name.Index || caret > afterName)
                supplied[Target(name.Value)] = match.Groups["value"].Value;
            position += match.Length;
            if (position < text.Length && text[position] == '=' && caret > position) return null;
        }
        if (tokenStart < 0)
        {
            if (caret <= position || !string.IsNullOrWhiteSpace(text.Substring(position, caret - position))) return null;
            tokenStart = tokenEnd = caret;
        }
        return Complete(tokenStart, tokenEnd, tag.Attributes.Where(item => Available(tag.Tag.Name, item, supplied)));

        Completion? Complete(int from, int to, IEnumerable<Choice> choices)
        {
            string prefix = text.Substring(from, caret - from);
            Choice[] matches = choices.Where(choice => choice.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length == 0 ? null : new Completion(from, to - from, matches);
        }
    }

    private static string Target(string name)
    {
        int dot = name.IndexOf('.');
        if (dot < 0 || !name.StartsWith("bind-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("bind-class.", StringComparison.OrdinalIgnoreCase)) return name;
        return name.Substring(0, dot);
    }

    private static bool Available(string tag, Choice choice, Dictionary<string, string> supplied)
    {
        string target = Target(choice.Name);
        if (supplied.ContainsKey(target)) return false;
        if (choice.InputTypes is not null)
        {
            string type = supplied.TryGetValue("type", out var value) ? value : "text";
            if (!choice.InputTypes.Contains(type, StringComparer.OrdinalIgnoreCase)) return false;
        }
        if (tag == "img" && target is "src" or "bind-source" or "bind-source-path")
            return !supplied.ContainsKey("src") && !supplied.ContainsKey("bind-source") && !supplied.ContainsKey("bind-source-path");
        if (tag == "gubb-data-grid")
        {
            if (target == "model" && (supplied.ContainsKey("bind-items") || supplied.ContainsKey("bind-columns"))) return false;
            if (target is "bind-items" or "bind-columns" && supplied.ContainsKey("model")) return false;
        }
        if (target == "on-click" && supplied.ContainsKey("bind-command")) return false;
        if (target == "bind-command" && supplied.ContainsKey("on-click")) return false;
        if (target == "bind-selected-item" && (supplied.ContainsKey("bind-selected-value") ||
            supplied.ContainsKey("bind-selected-row-key"))) return false;
        if (target is "bind-selected-value" or "bind-selected-row-key" && supplied.ContainsKey("bind-selected-item"))
            return false;
        return true;
    }
}
