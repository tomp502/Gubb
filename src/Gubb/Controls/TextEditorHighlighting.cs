using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gubb.Compilation;
using Gubb.Styling;

namespace Gubb.Controls;

/// <summary>An immutable set of ordered lexical rules and foreground colours for a <see cref="TextEditor"/>.</summary>
/// <remarks>Parsing is bounded; if highlighting cannot be applied to the current document, the editor displays plain text and exposes a diagnostic. Highlighting never changes document text or selection.</remarks>
public sealed partial class TextEditorHighlighting
{
    private const int MaximumDocumentLength = 64 * 1024;
    private const int MaximumRules = 64;
    private const int MaximumPatternLength = 4 * 1024;
    private const int MaximumTextLength = 256 * 1024;
    private const int MaximumSpans = 20_000;
    private const int MaximumWork = 250_000;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan PassTimeout = TimeSpan.FromMilliseconds(25);
    private static readonly Lazy<IReadOnlyDictionary<string, StyleValue<RgbaColor>>> BuiltInPaletteRoles =
        new(LoadBuiltInPaletteRoles, LazyThreadSafetyMode.ExecutionAndPublication);
    private readonly Rule[] _rules;
    private readonly TextEditorLanguage? _builtInLanguage;
    private readonly TextEditorHighlightingPalette _builtInPalette;
    private readonly bool _followsTheme;
    private readonly RgbaColor? _htmlCommentColour;
    private readonly RgbaColor? _htmlEntityColour;
    private readonly RgbaColor? _htmlTagColour;
    private readonly RgbaColor? _htmlPunctuationColour;
    private readonly RgbaColor? _htmlAttributeColour;
    private readonly RgbaColor? _htmlValueColour;
    private readonly TimeSpan _matchTimeout;
    private readonly TimeSpan _passTimeout;
    internal bool UseEditorForegroundForSelectedSpans { get; }

    private TextEditorHighlighting(Rule[] rules, TextEditorLanguage? builtInLanguage = null,
        TextEditorHighlightingPalette builtInPalette = TextEditorHighlightingPalette.Light, bool followsTheme = false,
        bool useEditorForegroundForSelectedSpans = false,
        RgbaColor? htmlCommentColour = null, RgbaColor? htmlEntityColour = null,
        RgbaColor? htmlTagColour = null, RgbaColor? htmlPunctuationColour = null,
        RgbaColor? htmlAttributeColour = null, RgbaColor? htmlValueColour = null,
        TimeSpan? matchTimeout = null, TimeSpan? passTimeout = null)
    {
        (_rules, _builtInLanguage, _builtInPalette, _followsTheme, UseEditorForegroundForSelectedSpans,
            _htmlCommentColour, _htmlEntityColour, _htmlTagColour, _htmlPunctuationColour,
            _htmlAttributeColour, _htmlValueColour) =
            (rules, builtInLanguage, builtInPalette, followsTheme, useEditorForegroundForSelectedSpans,
                htmlCommentColour, htmlEntityColour, htmlTagColour, htmlPunctuationColour,
                htmlAttributeColour, htmlValueColour);
        _matchTimeout = matchTimeout ?? MatchTimeout;
        _passTimeout = passTimeout ?? PassTimeout;
    }

    /// <summary>Gets the shared built-in lexical highlighting profile for a language and palette.</summary>
    /// <param name="language">The language to highlight.</param>
    /// <param name="palette">The fixed light or dark palette.</param>
    /// <returns>A cached immutable profile.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Either enum value is not supported.</exception>
    public static TextEditorHighlighting GetBuiltIn(TextEditorLanguage language, TextEditorHighlightingPalette palette)
    {
        if ((uint)language >= 3)
            throw new ArgumentOutOfRangeException(nameof(language));
        if ((uint)palette >= 2)
            throw new ArgumentOutOfRangeException(nameof(palette));
        return BuiltIns.Profiles[(int)language, (int)palette].Value;
    }

    internal static TextEditorHighlighting CreateBuiltInTestProfile(TextEditorLanguage language,
        TextEditorHighlightingPalette palette, TimeSpan matchTimeout, TimeSpan passTimeout)
    {
        if ((uint)language >= 3) throw new ArgumentOutOfRangeException(nameof(language));
        if ((uint)palette >= 2) throw new ArgumentOutOfRangeException(nameof(palette));
        if (matchTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(matchTimeout));
        if (passTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(passTimeout));
        return LoadBuiltIn(language, palette, matchTimeout, passTimeout);
    }

    /// <summary>Creates a built-in language profile whose palette follows the root theme appearance.</summary>
    /// <param name="language">The language to highlight.</param>
    /// <param name="initialPalette">The palette used before a root theme declares an appearance.</param>
    /// <returns>A profile that selects its light or dark built-in palette from the current root theme.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Either enum value is not supported.</exception>
    public static TextEditorHighlighting FollowTheme(TextEditorLanguage language,
        TextEditorHighlightingPalette initialPalette = TextEditorHighlightingPalette.Light)
    {
        if ((uint)language >= 3) throw new ArgumentOutOfRangeException(nameof(language));
        if ((uint)initialPalette >= 2) throw new ArgumentOutOfRangeException(nameof(initialPalette));
        TextEditorHighlighting profile = GetBuiltIn(language, initialPalette);
        return new TextEditorHighlighting(profile._rules, language, initialPalette, followsTheme: true,
            useEditorForegroundForSelectedSpans: profile.UseEditorForegroundForSelectedSpans,
            htmlCommentColour: profile._htmlCommentColour,
            htmlEntityColour: profile._htmlEntityColour,
            htmlTagColour: profile._htmlTagColour,
            htmlPunctuationColour: profile._htmlPunctuationColour,
            htmlAttributeColour: profile._htmlAttributeColour,
            htmlValueColour: profile._htmlValueColour,
            matchTimeout: profile._matchTimeout,
            passTimeout: profile._passTimeout);
    }

    internal bool FollowsTheme => _followsTheme;
    internal TextEditorLanguage? BuiltInLanguage => _builtInLanguage;
    internal TextEditorHighlightingPalette InitialPalette => _builtInPalette;
    internal bool IsBuiltIn => _builtInLanguage.HasValue;
    internal bool SupportsCssEditReuse => _builtInLanguage is TextEditorLanguage.Css or TextEditorLanguage.Html;
    internal TextEditorHighlightingPalette BuiltInPalette => _builtInPalette;

    internal IReadOnlyDictionary<string, RgbaColor> GetBuiltInRoleColours()
    {
        if (_builtInLanguage is not TextEditorLanguage language)
            throw new InvalidOperationException("Only a built-in highlighting profile has built-in role colours.");
        string languagePrefix = language == TextEditorLanguage.CSharp ? "csharp-" : "html-css-";
        string palettePrefix = _builtInPalette == TextEditorHighlightingPalette.Light ? "light-" : "dark-";
        var colours = new Dictionary<string, RgbaColor>(StringComparer.Ordinal);
        foreach (string role in BuiltInStyleNames(language))
        {
            string compiledRole = languagePrefix + palettePrefix + role;
            if (!BuiltInPaletteRoles.Value.TryGetValue(compiledRole, out StyleValue<RgbaColor> value) || value.Keyword != StyleKeyword.Value)
                throw new InvalidDataException($"The compiled built-in highlighting palette is missing the colour role '{compiledRole}'.");
            colours.Add(role, value.Value);
        }
        return colours;
    }

    internal int BuiltInRoleColourCount => _builtInLanguage is TextEditorLanguage language
        ? BuiltInStyleNames(language).Length : 0;

    internal TextEditorHighlightingPassBudget? CreateRoleMaterializationBudget() =>
        _builtInLanguage is TextEditorLanguage.Css or TextEditorLanguage.Html
            ? new TextEditorHighlightingPassBudget(Stopwatch.GetTimestamp(), 0, MaximumWork, _passTimeout)
            : null;

    internal TextEditorHighlighting ForPalette(TextEditorHighlightingPalette palette) =>
        !_followsTheme || palette == _builtInPalette ? this : GetBuiltIn(_builtInLanguage!.Value, palette);

    internal TextEditorHighlightingSnapshot MaterializeRoleSnapshot(TextEditorHighlightingRoleSnapshot roles,
        IReadOnlyDictionary<string, RgbaColor> colours, bool useEditorForegroundForSelectedSpans,
        TextEditorHighlightingPassBudget? budget)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if ((_builtInLanguage is TextEditorLanguage.Css or TextEditorLanguage.Html) && budget is null)
            budget = new TextEditorHighlightingPassBudget(Stopwatch.GetTimestamp(), 0, MaximumWork, _passTimeout);
        return roles.Materialize(colours, useEditorForegroundForSelectedSpans, budget);
    }

    /// <summary>Parses a language definition and named foreground palette from JSON.</summary>
    /// <param name="languageJson">JSON containing an identifier and ordered regex rules.</param>
    /// <param name="styleJson">JSON defining the named foreground colours used by those rules.</param>
    /// <returns>An immutable profile. Earlier rules win when matches begin at the same text position.</returns>
    /// <remarks>Patterns use .NET regular expressions with non-backtracking execution. Input sizes, rule count, pattern length, match time and total work are bounded. Unsupported patterns or malformed definitions fail during parsing; a later document-specific budget failure is reported by <see cref="TextEditor.HighlightingDiagnostic"/>.</remarks>
    /// <exception cref="ArgumentNullException">Either JSON argument is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">A definition is malformed, exceeds a supported limit, refers to a missing style, or contains an unsupported pattern.</exception>
    public static TextEditorHighlighting Parse(string languageJson, string styleJson)
    {
        ArgumentNullException.ThrowIfNull(languageJson);
        ArgumentNullException.ThrowIfNull(styleJson);
        JsonDocument language = ParseDocument(languageJson, "language");
        using (language)
        using (JsonDocument styles = ParseDocument(styleJson, "style"))
        {
            JsonElement rules = GetLanguageRules(language.RootElement);
            Dictionary<string, RgbaColor> palette = ParsePalette(styles.RootElement);
            return ParseRules(rules, palette, MatchTimeout);
        }
    }

    private static TextEditorHighlighting ParseLanguage(string languageJson, IReadOnlyDictionary<string, RgbaColor> palette,
        TimeSpan matchTimeout)
    {
        using JsonDocument language = ParseDocument(languageJson, "language");
        return ParseLanguage(language.RootElement, palette, matchTimeout);
    }

    private static TextEditorHighlighting ParseLanguage(JsonElement root, IReadOnlyDictionary<string, RgbaColor> palette,
        TimeSpan matchTimeout)
    {
        JsonElement rules = GetLanguageRules(root);
        return ParseRules(rules, palette, matchTimeout);
    }

    private static JsonElement GetLanguageRules(JsonElement root)
    {
        RequireObject(root, "language");
        CheckProperties(root, "language", "id", "rules");
        string id = RequiredString(root, "id", "language");
        if (string.IsNullOrWhiteSpace(id)) throw DefinitionError("language", "id must not be empty");
        JsonElement rulesElement = root.GetProperty("rules");
        if (rulesElement.ValueKind != JsonValueKind.Array) throw DefinitionError("language", "rules must be an array");
        if (rulesElement.GetArrayLength() > MaximumRules) throw DefinitionError("language", $"rules exceeds the {MaximumRules} rule limit");
        return rulesElement;
    }

    private static TextEditorHighlighting ParseRules(JsonElement rulesElement, IReadOnlyDictionary<string, RgbaColor> palette,
        TimeSpan matchTimeout)
    {
        var rules = new Rule[rulesElement.GetArrayLength()];
        int index = 0;
        foreach (JsonElement item in rulesElement.EnumerateArray())
        {
            string where = $"language rule {index}";
            RequireObject(item, where);
            CheckProperties(item, where, "pattern", "style");
            string pattern = RequiredString(item, "pattern", where);
            if (pattern.Length > MaximumPatternLength)
                throw DefinitionError(where, $"pattern length must not exceed {MaximumPatternLength} UTF-16 code units");
            string styleName = RequiredString(item, "style", where);
            if (!palette.TryGetValue(styleName, out RgbaColor colour))
                throw DefinitionError(where, $"style '{styleName}' is not defined in the style palette");
            Regex regex;
            try
            {
                regex = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, matchTimeout);
            }
            catch (ArgumentException ex)
            {
                throw DefinitionError(where, $"pattern is invalid or unsupported: {ex.Message}");
            }
            catch (NotSupportedException ex)
            {
                throw DefinitionError(where, $"pattern is unsupported: {ex.Message}");
            }
            rules[index++] = new Rule(regex, colour, styleName);
        }
        return new TextEditorHighlighting(rules);
    }

    internal TextEditorHighlightingSnapshot CreateSnapshot(string text) =>
        CreateSnapshot(text, 0, captureRoles: false, priorCache: null, previousText: null, previousRevision: 0,
            singleDelta: null, group: null, undo: false, out _, out _, out _);

    internal TextEditorHighlightingSnapshot CreateSnapshotWithRoles(string text, out TextEditorHighlightingRoleSnapshot? roles,
        out TextEditorHighlightingPassBudget? materializationBudget) =>
        CreateSnapshot(text, 0, captureRoles: true, priorCache: null, previousText: null, previousRevision: 0,
            singleDelta: null, group: null, undo: false, out roles, out materializationBudget, out _);

    internal TextEditorHighlightingSnapshot CreateSnapshotForEditor(string text, long revision, CssLexicalCache? priorCache,
        string? previousText, long previousRevision, TextEditDelta? singleDelta, EditGroup? group, bool undo,
        bool captureRoles, out TextEditorHighlightingRoleSnapshot? roles,
        out TextEditorHighlightingPassBudget? materializationBudget, out CssLexicalCache? lexicalCache) =>
        CreateSnapshot(text, revision, captureRoles, priorCache, previousText, previousRevision,
            singleDelta, group, undo, out roles, out materializationBudget, out lexicalCache);

    private TextEditorHighlightingSnapshot CreateSnapshot(string text, long revision, bool captureRoles,
        CssLexicalCache? priorCache, string? previousText, long previousRevision,
        TextEditDelta? singleDelta, EditGroup? group, bool undo,
        out TextEditorHighlightingRoleSnapshot? roles, out TextEditorHighlightingPassBudget? materializationBudget,
        out CssLexicalCache? lexicalCache)
    {
        roles = null;
        materializationBudget = null;
        lexicalCache = null;
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumTextLength) return TextEditorHighlightingSnapshot.Plain("text exceeds the highlighting length limit");
        long started = Stopwatch.GetTimestamp();
        int work = 0;
        bool useBuiltInAsciiFinders = _builtInLanguage == TextEditorLanguage.CSharp &&
            text.AsSpan().IndexOfAnyExceptInRange('\0', '\x7f') < 0;
        int lastBlockCommentClose = useBuiltInAsciiFinders ? text.LastIndexOf("*/", StringComparison.Ordinal) : -1;
        int skipCSharpDoubleQuoteBefore = 0;
        bool[] boundaries = new bool[text.Length + 1];
        boundaries[0] = true;
        try
        {
            int position = 0;
            while (position < text.Length)
            {
                if (!Charge(ref work, started)) return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                int length = StringInfo.GetNextTextElementLength(text, position);
                if (length <= 0 || position + length > text.Length)
                    return TextEditorHighlightingSnapshot.Plain("grapheme boundary scan failed");
                position += length;
                boundaries[position] = true;
            }

            if (_builtInLanguage == TextEditorLanguage.Css)
                return CreateBuiltInCssSyntaxSnapshot(text, started, work, boundaries, captureRoles,
                    revision, priorCache, previousText, previousRevision, singleDelta, group, undo,
                    out roles, out materializationBudget, out lexicalCache);

            if (_builtInLanguage == TextEditorLanguage.Html)
            {
                var htmlBudget = new TextEditorHighlightingPassBudget(started, work, MaximumWork, _passTimeout);
                if (!TryCreateCssEditMap(priorCache, previousText, previousRevision, text,
                        singleDelta, group, undo, htmlBudget, out CssEditMap? editMap))
                    return TextEditorHighlightingSnapshot.Plain(htmlBudget.FailureDiagnostic);
                return CreateHtmlSnapshot(text, htmlBudget, boundaries, captureRoles, priorCache, editMap,
                    revision, out roles, out materializationBudget, out lexicalCache);
            }

            var candidates = new Candidate[_rules.Length];
            var starts = new int[_rules.Length];
            var spans = new List<TextEditorHighlightingSnapshot.Span>();
            var roleSpans = captureRoles ? new List<TextEditorHighlightingRoleSnapshot.RoleSpan>() : null;
            int cursor = 0;
            while (cursor <= text.Length)
            {
                int winner = -1;
                int bestIndex = int.MaxValue;
                int bestLength = 0;
                for (int i = 0; i < _rules.Length; i++)
                {
                    if (!Charge(ref work, started)) return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                    if (!candidates[i].Ready || candidates[i].Success && candidates[i].Index < cursor)
                    {
                        int searchAt = Math.Max(cursor, starts[i]);
                        while (true)
                        {
                            int matchIndex;
                            int matchLength;
                            bool matched;
                            if (!Charge(ref work, started)) return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                            if (useBuiltInAsciiFinders && i == 0)
                            {
                                matched = FindCSharpComment(text, searchAt, lastBlockCommentClose, started,
                                    out matchIndex, out matchLength, out bool timedOut);
                                if (timedOut) return TextEditorHighlightingSnapshot.Plain("a regex match timed out");
                            }
                            else if (useBuiltInAsciiFinders && i == 2)
                            {
                                matched = FindCSharpKeyword(text, searchAt, started, out matchIndex, out matchLength, out bool timedOut);
                                if (timedOut) return TextEditorHighlightingSnapshot.Plain("a regex match timed out");
                            }
                            else if (useBuiltInAsciiFinders && i == 1)
                            {
                                matched = FindCSharpLiteral(text, searchAt, ref skipCSharpDoubleQuoteBefore, started,
                                    out matchIndex, out matchLength, out bool timedOut);
                                if (timedOut) return TextEditorHighlightingSnapshot.Plain("a regex match timed out");
                            }
                            else if (useBuiltInAsciiFinders && i == 3)
                            {
                                matched = FindCSharpNumber(text, searchAt, started, out matchIndex, out matchLength, out bool timedOut);
                                if (timedOut) return TextEditorHighlightingSnapshot.Plain("a regex match timed out");
                            }
                            else
                            {
                                Match match = _rules[i].Regex.Match(text, searchAt);
                                matched = match.Success;
                                matchIndex = match.Index;
                                matchLength = match.Length;
                            }
                            if (!matched)
                            {
                                candidates[i] = new Candidate(true, false, -1, 0);
                                break;
                            }
                            if (matchLength == 0) return TextEditorHighlightingSnapshot.Plain("a rule produced a zero-length match");
                            long endLong = (long)matchIndex + matchLength;
                            if (matchIndex < searchAt || matchIndex < 0 || endLong < matchIndex || endLong > text.Length)
                                return TextEditorHighlightingSnapshot.Plain("a rule produced invalid match bounds");
                            if (!boundaries[matchIndex] || !boundaries[(int)endLong])
                            {
                                int next = -1;
                                if (matchIndex >= 0 && matchIndex < text.Length)
                                {
                                    for (int boundary = matchIndex + 1; boundary < boundaries.Length; boundary++)
                                    {
                                        if (!Charge(ref work, started)) return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                                        if (boundaries[boundary]) { next = boundary; break; }
                                    }
                                }
                                if (next <= searchAt) return TextEditorHighlightingSnapshot.Plain("a rule produced invalid match bounds");
                                searchAt = next;
                                starts[i] = searchAt;
                                continue;
                            }
                            candidates[i] = new Candidate(true, true, matchIndex, matchLength);
                            break;
                        }
                    }
                    if (candidates[i].Success && candidates[i].Index < bestIndex)
                    {
                        bestIndex = candidates[i].Index;
                        bestLength = candidates[i].Length;
                        winner = i;
                    }
                }
                if (winner < 0) break;
                if (spans.Count == MaximumSpans) return TextEditorHighlightingSnapshot.Plain("highlighting span limit exceeded");
                int end = bestIndex + bestLength;
                spans.Add(new TextEditorHighlightingSnapshot.Span(bestIndex, end, _rules[winner].Colour));
                roleSpans?.Add(new TextEditorHighlightingRoleSnapshot.RoleSpan(bestIndex, end, _rules[winner].StyleName));
                cursor = end;
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (!Charge(ref work, started)) return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
                    if (candidates[i].Success && candidates[i].Index < cursor) candidates[i] = default;
                }
            }
            if (!Charge(ref work, started)) return TextEditorHighlightingSnapshot.Plain("highlighting work budget exceeded");
            if (roleSpans is not null)
                roles = new TextEditorHighlightingRoleSnapshot(roleSpans.ToArray());
            return TextEditorHighlightingSnapshot.FromOwnedSpans(spans.ToArray(), UseEditorForegroundForSelectedSpans);
        }

        catch (RegexMatchTimeoutException)
        {
            return TextEditorHighlightingSnapshot.Plain("a regex match timed out");
        }
    }

    private static bool TryCreateCssEditMap(CssLexicalCache? priorCache, string? previousText,
        long previousRevision, string currentText, TextEditDelta? singleDelta, EditGroup? group, bool undo,
        TextEditorHighlightingPassBudget budget, out CssEditMap? editMap)
    {
        editMap = null;
        if (priorCache is null || previousText is null || !ReferenceEquals(priorCache.Source, previousText) ||
            priorCache.Revision != previousRevision) return true;
        return CssEditMap.TryCreate(previousText, currentText, previousRevision,
            singleDelta, group, undo, budget, out editMap);
    }

    private bool Charge(ref int work, long started)
    {
        if (++work > MaximumWork) return false;
        return Stopwatch.GetElapsedTime(started) <= _passTimeout;
    }

    private static Lazy<TextEditorHighlighting>[,] CreateBuiltInProfiles()
    {
        var profiles = new Lazy<TextEditorHighlighting>[3, 2];
        for (int language = 0; language < profiles.GetLength(0); language++)
        for (int palette = 0; palette < profiles.GetLength(1); palette++)
        {
            TextEditorLanguage capturedLanguage = (TextEditorLanguage)language;
            TextEditorHighlightingPalette capturedPalette = (TextEditorHighlightingPalette)palette;
            profiles[language, palette] = new Lazy<TextEditorHighlighting>(
                () => LoadBuiltIn(capturedLanguage, capturedPalette),
                LazyThreadSafetyMode.ExecutionAndPublication);
        }
        return profiles;
    }

    private static TextEditorHighlighting LoadBuiltIn(TextEditorLanguage language, TextEditorHighlightingPalette palette) =>
        LoadBuiltIn(language, palette, MatchTimeout, PassTimeout);

    private static TextEditorHighlighting LoadBuiltIn(TextEditorLanguage language, TextEditorHighlightingPalette palette,
        TimeSpan matchTimeout, TimeSpan passTimeout)
    {
        string languageName = language switch
        {
            TextEditorLanguage.CSharp => "CSharp",
            TextEditorLanguage.Html => "Html",
            TextEditorLanguage.Css => "Css",
            _ => throw new ArgumentOutOfRangeException(nameof(language))
        };
        string paletteName = palette switch
        {
            TextEditorHighlightingPalette.Light => "Light",
            TextEditorHighlightingPalette.Dark => "Dark",
            _ => throw new ArgumentOutOfRangeException(nameof(palette))
        };
        string prefix = "Gubb.Controls.TextEditorHighlighting.";
        string? languageJson = language switch
        {
            TextEditorLanguage.Css or TextEditorLanguage.Html => null,
            _ => ReadBuiltInResource(prefix + languageName + ".language.json")
        };
        string rolePrefix = language == TextEditorLanguage.CSharp
            ? "csharp-" + paletteName.ToLowerInvariant() + "-"
            : "html-css-" + paletteName.ToLowerInvariant() + "-";
        var colours = new Dictionary<string, RgbaColor>(StringComparer.Ordinal);
        foreach (string styleName in BuiltInStyleNames(language))
        {
            string role = rolePrefix + styleName;
            if (!BuiltInPaletteRoles.Value.TryGetValue(role, out StyleValue<RgbaColor> value) || value.Keyword != StyleKeyword.Value)
                throw new InvalidDataException($"The compiled built-in highlighting palette is missing the colour role '{role}'.");
            colours.Add(styleName, value.Value);
        }
        TextEditorHighlighting parsed = languageJson is null
            ? new TextEditorHighlighting([])
            : ParseLanguage(languageJson, colours, matchTimeout);
        string selectedRole = "csharp-dark-selected";
        bool useEditorForegroundForSelectedSpans = language == TextEditorLanguage.CSharp &&
            palette == TextEditorHighlightingPalette.Dark &&
            BuiltInPaletteRoles.Value.TryGetValue(selectedRole, out StyleValue<RgbaColor> selectedValue) &&
            selectedValue.Keyword == StyleKeyword.Inherit;
        return new TextEditorHighlighting(parsed._rules, language, palette,
            useEditorForegroundForSelectedSpans: useEditorForegroundForSelectedSpans,
            htmlCommentColour: language == TextEditorLanguage.Html ? colours["comment"] : null,
            htmlEntityColour: language == TextEditorLanguage.Html ? colours["entity"] : null,
            htmlTagColour: language == TextEditorLanguage.Html ? colours["tag"] : null,
            htmlPunctuationColour: language == TextEditorLanguage.Html ? colours["punctuation"] : null,
            htmlAttributeColour: language == TextEditorLanguage.Html ? colours["attribute"] : null,
            htmlValueColour: language == TextEditorLanguage.Html ? colours["value"] : null,
            matchTimeout: matchTimeout,
            passTimeout: passTimeout);
    }

    private static class BuiltIns
    {
        internal static readonly Lazy<TextEditorHighlighting>[,] Profiles = CreateBuiltInProfiles();
    }

    private static string ReadBuiltInResource(string resourceName)
    {
        using Stream stream = typeof(TextEditorHighlighting).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Built-in highlighting resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static IReadOnlyDictionary<string, StyleValue<RgbaColor>> LoadBuiltInPaletteRoles()
    {
        using Stream stream = typeof(TextEditorHighlighting).Assembly.GetManifestResourceStream(
            "Gubb.Controls.TextEditorHighlighting.BuiltInPalettes.gubb")
            ?? throw new InvalidOperationException("The compiled built-in highlighting palette resource was not found.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        StyleSheet sheet = CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream, registry), registry);
        HashSet<string> expected = BuiltInPaletteRoleNames();
        var roles = new Dictionary<string, StyleValue<RgbaColor>>(StringComparer.Ordinal);
        foreach (StyleRule rule in sheet.Rules)
        {
            string selector = rule.SelectorText;
            if (selector.Length < 2 || selector[0] != '.' || !expected.Contains(selector[1..]))
                throw new InvalidDataException($"The compiled built-in highlighting palette contains an unknown selector '{selector}'.");
            if (rule.Declarations.Count != 1 || rule.Declarations[0] is not StyleDeclaration<RgbaColor> declaration ||
                !ReferenceEquals(declaration.Property, StyleProperties.Color) || declaration.Important)
                throw new InvalidDataException($"The compiled built-in highlighting role '{selector}' must contain one ordinary color declaration.");
            StyleValue<RgbaColor> value = declaration.Value;
            string role = selector[1..];
            bool selectedTextRole = role == "csharp-dark-selected";
            if (selectedTextRole ? value.Keyword != StyleKeyword.Inherit : value.Keyword != StyleKeyword.Value)
                throw new InvalidDataException($"The compiled built-in highlighting role '{selector}' has an invalid value.");
            if (!roles.TryAdd(role, value))
                throw new InvalidDataException($"The compiled built-in highlighting palette contains duplicate role '{selector}'.");
        }
        if (roles.Count != expected.Count)
        {
            string? missing = expected.FirstOrDefault(role => !roles.ContainsKey(role));
            throw new InvalidDataException($"The compiled built-in highlighting palette is missing role '{missing}'.");
        }
        return roles;
    }

    private static HashSet<string> BuiltInPaletteRoleNames()
    {
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (TextEditorHighlightingPalette palette in Enum.GetValues<TextEditorHighlightingPalette>())
        {
            string paletteName = palette == TextEditorHighlightingPalette.Light ? "light" : "dark";
            foreach (string styleName in BuiltInStyleNames(TextEditorLanguage.CSharp))
                roles.Add($"csharp-{paletteName}-{styleName}");
            foreach (string styleName in BuiltInStyleNames(TextEditorLanguage.Html))
                roles.Add($"html-css-{paletteName}-{styleName}");
        }
        roles.Add("csharp-dark-selected");
        return roles;
    }

    private static string[] BuiltInStyleNames(TextEditorLanguage language) => language switch
    {
        TextEditorLanguage.CSharp => ["comment", "string", "keyword", "number"],
        TextEditorLanguage.Html => ["comment", "string", "keyword", "number", "tag", "entity", "property", "length",
            "punctuation", "attribute", "value"],
        TextEditorLanguage.Css => ["comment", "string", "property", "length"],
        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    private static Dictionary<string, RgbaColor> ParsePalette(JsonElement root)
    {
        RequireObject(root, "style");
        CheckProperties(root, "style", "styles");
        JsonElement styles = root.GetProperty("styles");
        RequireObject(styles, "style styles");
        var palette = new Dictionary<string, RgbaColor>(StringComparer.Ordinal);
        foreach (JsonProperty property in styles.EnumerateObject())
        {
            if (property.Name.Length == 0) throw DefinitionError("style styles", "style names must not be empty");
            if (property.Value.ValueKind != JsonValueKind.Object) throw DefinitionError($"style '{property.Name}'", "definition must be an object");
            CheckProperties(property.Value, $"style '{property.Name}'", "foreground");
            string colour = RequiredString(property.Value, "foreground", $"style '{property.Name}'");
            if (colour.Length != 7 || colour[0] != '#' ||
                !byte.TryParse(colour.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte red) ||
                !byte.TryParse(colour.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte green) ||
                !byte.TryParse(colour.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte blue))
                throw DefinitionError($"style '{property.Name}'", "foreground must be a #RRGGBB colour");
            if (!palette.TryAdd(property.Name, new RgbaColor(red, green, blue, byte.MaxValue)))
                throw DefinitionError("style styles", $"duplicate style name '{property.Name}'");
        }
        return palette;
    }

    private static JsonDocument ParseDocument(string json, string name)
    {
        if (json.Length > MaximumDocumentLength) throw DefinitionError(name, $"JSON exceeds the {MaximumDocumentLength} UTF-16 code unit limit");
        try { return JsonDocument.Parse(json); }
        catch (JsonException ex) { throw DefinitionError(name, $"JSON is malformed: {ex.Message}"); }
    }

    private static void RequireObject(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object) throw DefinitionError(where, "must be an object");
    }

    private static void CheckProperties(JsonElement element, string where, params string[] expected)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw DefinitionError(where, $"duplicate property '{property.Name}'");
            if (!expected.Contains(property.Name, StringComparer.Ordinal)) throw DefinitionError(where, $"unsupported property '{property.Name}'");
        }
        foreach (string name in expected)
            if (!seen.Contains(name)) throw DefinitionError(where, $"required property '{name}' is missing");
    }

    private static string RequiredString(JsonElement element, string name, string where)
    {
        JsonElement value = element.GetProperty(name);
        if (value.ValueKind != JsonValueKind.String) throw DefinitionError(where, $"'{name}' must be a string");
        return value.GetString()!;
    }

    private static FormatException DefinitionError(string where, string detail) => new($"Invalid {where} definition: {detail}");

    private sealed record Rule(Regex Regex, RgbaColor Colour, string StyleName);

    private readonly record struct Candidate(bool Ready, bool Success, int Index, int Length);
}
