using System.Globalization;
using Gubb.Compilation;
using Gubb.Layout;

namespace Gubb.Styling;

internal static class CssSelectedValueParser
{
    internal enum CssWideKeywordKind { Value, Initial, Inherit, Unset, UnsupportedRevert, UnsupportedRevertLayer }

    internal static CssWideKeywordKind ClassifyCssWideKeyword(string value)
    {
        var tokens = CssAuthoredTokens.Create(value, 4_096, 16_384).Tokens;
        CssAuthoredToken? only = null;
        foreach (var token in tokens)
        {
            if (token.Kind == CssAuthoredTokenKind.Whitespace) continue;
            if (only.HasValue) return CssWideKeywordKind.Value;
            only = token;
        }
        return only is { Kind: CssAuthoredTokenKind.Identifier } identifier
            ? ClassifyCssWideIdentifier(identifier.Decoded ?? identifier.Text)
            : CssWideKeywordKind.Value;
    }

    internal static CssWideKeywordKind ClassifyCssWideIdentifier(string decodedIdentifier) =>
        decodedIdentifier.ToLowerInvariant() switch
        {
            "initial" => CssWideKeywordKind.Initial,
            "inherit" => CssWideKeywordKind.Inherit,
            "unset" => CssWideKeywordKind.Unset,
            "revert" => CssWideKeywordKind.UnsupportedRevert,
            "revert-layer" => CssWideKeywordKind.UnsupportedRevertLayer,
            _ => CssWideKeywordKind.Value
        };

    internal static bool TryGetStyleKeyword(CssWideKeywordKind kind, out StyleKeyword keyword)
    {
        keyword = kind switch
        {
            CssWideKeywordKind.Initial => StyleKeyword.Initial,
            CssWideKeywordKind.Inherit => StyleKeyword.Inherit,
            CssWideKeywordKind.Unset => StyleKeyword.Unset,
            _ => StyleKeyword.Value
        };
        return kind is CssWideKeywordKind.Initial or CssWideKeywordKind.Inherit or CssWideKeywordKind.Unset;
    }

    internal static string[] ShorthandTargets(string key) => key switch
    {
        "gap" => ["row-gap", "column-gap"],
        "padding" => ["padding-top", "padding-right", "padding-bottom", "padding-left"],
        "margin" => ["margin-top", "margin-right", "margin-bottom", "margin-left"],
        "border-width" => ["border-top-width", "border-right-width", "border-bottom-width", "border-left-width"],
        "border-style" => ["border-top-style", "border-right-style", "border-bottom-style", "border-left-style"],
        "border-color" => ["border-top-color", "border-right-color", "border-bottom-color", "border-left-color"],
        "border" => ["border-top-width", "border-right-width", "border-bottom-width", "border-left-width", "border-top-style", "border-right-style", "border-bottom-style", "border-left-style", "border-top-color", "border-right-color", "border-bottom-color", "border-left-color"],
        "border-top" => ["border-top-width", "border-top-style", "border-top-color"],
        "border-right" => ["border-right-width", "border-right-style", "border-right-color"],
        "border-bottom" => ["border-bottom-width", "border-bottom-style", "border-bottom-color"],
        "border-left" => ["border-left-width", "border-left-style", "border-left-color"],
        "flex" => ["flex-grow", "flex-shrink", "flex-basis"],
        "flex-flow" => ["flex-direction", "flex-wrap"],
        "overflow" => ["overflow-x", "overflow-y"],
        "grid-column" => ["grid-column-start", "grid-column-end"],
        "background" => ["background-color", "background-image"],
        "inset" => ["top", "right", "bottom", "left"],
        "border-radius" => ["border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius"],
        _ => throw new InvalidDataException($"Deferred CSS shorthand '{key}' is not supported.")
    };

    internal static IReadOnlyList<(string Key, string Value, StyleKeyword Keyword)> ExpandShorthand(
        string key, string value, StyleKeyword keyword, bool retainScalarGap = false, bool retainScalarBorderRadius = false)
    {
        if (key == "gap")
        {
            if (keyword != StyleKeyword.Value)
                return retainScalarGap ? [(key, value, keyword)] : [("row-gap", value, keyword), ("column-gap", value, keyword)];
            var components = SplitComponents(value);
            if (components.Count is < 1 or > 2)
                throw new FormatException("'gap' expects one or two non-negative pixel lengths.");
            if (components.Count == 1 && retainScalarGap)
                return [(key, components[0], keyword)];
            return [("row-gap", components[0], keyword), ("column-gap", components[^1], keyword)];
        }
        if (keyword != StyleKeyword.Value)
            return ShorthandTargets(key).Select(target => (target, value, keyword)).ToArray();
        if (key == "grid-column") return ExpandGridColumn(value);
        if (key is "padding" or "margin" or "border-width" or "border-style" or "border-color" or "inset" or "border-radius")
        {
            var components = SplitComponents(value);
            if (components.Count is < 1 or > 4)
                throw key == "inset"
                    ? new FormatException("'inset' expects one to four supported offsets.")
                    : new FormatException($"Expected one to four supported values for '{key}'.");
            if (key == "border-radius")
            {
                if (retainScalarBorderRadius && components.Count == 1)
                    return [("border-radius", components[0], keyword)];
            }
            string[] sides = key == "border-style" ? components.Select(component => NormalizeKeyword(component, "none", "solid")).ToArray() : components.ToArray();
            string[] expanded = sides.Length switch
            {
                1 => [sides[0], sides[0], sides[0], sides[0]],
                2 => [sides[0], sides[1], sides[0], sides[1]],
                3 => [sides[0], sides[1], sides[2], sides[1]],
                _ => sides
            };
            string[] keys = ShorthandTargets(key);
            if (key == "inset")
                for (int index = 0; index < keys.Length; index++) _ = Parse(keys[index], expanded[index]);
            return keys.Select((target, i) => (target, expanded[i], keyword)).ToArray();
        }
        if (key is "border" or "border-top" or "border-right" or "border-bottom" or "border-left")
        {
            var components = SplitComponents(value);
            if (components.Count is < 2 or > 3) throw BorderError();
            string? width = null, style = null, colour = null;
            foreach (string component in components)
            {
                string normalized = NormalizeKeyword(component, "none", "solid");
                if (width is null && IsValid("border-top-width", component)) width = component;
                else if (style is null && normalized.ToLowerInvariant() is "none" or "solid") style = normalized;
                else if (colour is null && IsBorderColour(component)) colour = component;
                else throw BorderError();
            }
            if (width is null || style is null) throw BorderError();
            colour ??= "currentColor";
            string[] targets = ShorthandTargets(key);
            return targets.Select(target => (target, target.EndsWith("-width", StringComparison.Ordinal) ? width :
                target.EndsWith("-style", StringComparison.Ordinal) ? style : colour, keyword)).ToArray();
        }
        if (key == "flex")
        {
            string normalized = NormalizeKeyword(value, "none", "auto");
            if (normalized.Equals("none", StringComparison.OrdinalIgnoreCase)) return [ ("flex-grow", "0", keyword), ("flex-shrink", "0", keyword), ("flex-basis", "auto", keyword) ];
            if (normalized.Equals("auto", StringComparison.OrdinalIgnoreCase)) return [ ("flex-grow", "1", keyword), ("flex-shrink", "1", keyword), ("flex-basis", "auto", keyword) ];
            var components = SplitComponents(value);
            string grow, shrink, basis;
            try
            {
                switch (components.Count)
                {
                    case 1:
                        if (IsValid("flex-grow", components[0])) { grow = components[0]; shrink = "1"; basis = "0%"; }
                        else { basis = NormalizeKeyword(components[0], "auto"); _ = Parse("flex-basis", basis); grow = "1"; shrink = "1"; }
                        break;
                    case 2:
                        _ = Parse("flex-grow", components[0]); grow = components[0];
                        if (IsValid("flex-shrink", components[1])) { shrink = components[1]; basis = "0%"; }
                        else { basis = NormalizeKeyword(components[1], "auto"); _ = Parse("flex-basis", basis); shrink = "1"; }
                        break;
                    case 3:
                        _ = Parse("flex-grow", components[0]); _ = Parse("flex-shrink", components[1]);
                        grow = components[0]; shrink = components[1]; basis = NormalizeKeyword(components[2], "auto"); _ = Parse("flex-basis", basis);
                        break;
                    default: throw new FormatException();
                }
            }
            catch (FormatException) { throw new FormatException("'flex' expects supported grow/shrink factors, a supported basis, or their ordered combination."); }
            return [("flex-grow", grow, keyword), ("flex-shrink", shrink, keyword), ("flex-basis", basis, keyword)];
        }
        if (key == "flex-flow")
        {
            var components = SplitComponents(value);
            string direction = "row", wrap = "nowrap";
            bool hasDirection = false, hasWrap = false;
            foreach (string component in components)
            {
                string normalized = NormalizeKeyword(component, "row", "column", "row-reverse", "column-reverse", "nowrap", "wrap");
                string lower = normalized.ToLowerInvariant();
                if (lower is "row" or "column" or "row-reverse" or "column-reverse")
                { if (hasDirection) throw FlowError(); direction = lower; hasDirection = true; }
                else if (lower is "nowrap" or "wrap")
                { if (hasWrap) throw FlowError(); wrap = lower; hasWrap = true; }
                else throw FlowError();
            }
            if (components.Count is < 1 or > 2) throw FlowError();
            return [("flex-direction", direction, keyword), ("flex-wrap", wrap, keyword)];
        }
        if (key == "overflow")
        {
            var components = SplitComponents(value);
            if (components.Count != 1) throw new FormatException("'overflow' accepts one supported value.");
            string mode = NormalizeKeyword(components[0], "visible", "auto", "clip", "hidden").ToLowerInvariant();
            if (mode is not ("visible" or "auto" or "clip" or "hidden")) throw new FormatException("'overflow' accepts visible, auto, clip or hidden.");
            return [("overflow-x", mode, keyword), ("overflow-y", mode, keyword)];
        }
        if (key == "background")
        {
            List<string> components = SplitComponents(value);
            if (components.Count != 1)
                throw new FormatException("'background' accepts one supported colour, none or one supported linear-gradient() or radial-gradient().");
            string component = components[0];
            if (component.Equals("none", StringComparison.OrdinalIgnoreCase))
                return [("background-color", "transparent", keyword), ("background-image", "none", keyword)];
            if (IsGradientFunction(component))
            {
                _ = Parse("background-image", component);
                return [("background-color", "transparent", keyword), ("background-image", component, keyword)];
            }
            _ = Parse("background-color", component);
            return [("background-color", component, keyword), ("background-image", "none", keyword)];
        }
        throw new InvalidDataException($"CSS shorthand '{key}' is not supported.");

        static FormatException BorderError() => new("A border shorthand requires one supported width and style, with an optional colour.");
        static FormatException FlowError() => new("'flex-flow' expects one supported direction and/or one supported wrapping value.");
        static bool IsValid(string property, string component) { try { _ = Parse(property, component); return true; } catch (FormatException) { return false; } }
        static bool IsBorderColour(string component) => component.Equals("currentcolor", StringComparison.OrdinalIgnoreCase) || IsValid("color", component);
    }

    private static IReadOnlyList<(string Key, string Value, StyleKeyword Keyword)> ExpandGridColumn(string value)
    {
        var tokens = CssAuthoredTokens.Create(value).Tokens;
        int depth = 0;
        CssAuthoredToken? slash = null;
        foreach (CssAuthoredToken token in tokens)
        {
            if (token.Kind == CssAuthoredTokenKind.Function || token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is "(" or "[" or "{")
                depth++;
            else if (token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is ")" or "]" or "}")
                depth--;
            else if (depth == 0 && token.Kind == CssAuthoredTokenKind.Punctuation && token.Text == "/")
            {
                if (slash is not null) throw new FormatException("'grid-column' accepts at most one top-level slash.");
                slash = token;
            }
        }

        string start, end;
        if (slash is { } separator)
        {
            start = CssAuthoredTokens.TrimWhitespace(value[..separator.Start]);
            end = CssAuthoredTokens.TrimWhitespace(value[(separator.Start + separator.Length)..]);
            if (start.Length == 0) throw new FormatException("'grid-column' requires a start placement before '/'.");
            if (end.Length == 0) throw new FormatException("'grid-column' requires an end placement after '/'.");
        }
        else
        {
            start = CssAuthoredTokens.TrimWhitespace(value);
            end = "auto";
            if (start.Length == 0) throw new FormatException("'grid-column' requires a start placement.");
        }

        string normalizedStart = ParseGridPlacement(start, allowSpan: false);
        string normalizedEnd = ParseGridPlacement(end, allowSpan: true);
        return [("grid-column-start", normalizedStart, StyleKeyword.Value), ("grid-column-end", normalizedEnd, StyleKeyword.Value)];
    }

    private static List<string> SplitComponents(string value)
    {
        // Input length is the token upper bound; callers enforce source and substitution limits.
        int framingLimit = Math.Max(1, value.Length);
        var tokens = CssAuthoredTokens.Create(value, maximumTokens: framingLimit, maximumCharacters: framingLimit).Tokens;
        var parts = new List<string>(); int start = -1, depth = 0;
        foreach (var token in tokens)
        {
            if (token.Kind == CssAuthoredTokenKind.Whitespace && depth == 0)
            { if (start >= 0) { parts.Add(value[start..token.Start]); start = -1; } continue; }
            if (start < 0) start = token.Start;
            if (token.Kind == CssAuthoredTokenKind.Function || token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is "(" or "[" or "{") depth++;
            else if (token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is ")" or "]" or "}") depth--;
        }
        if (start >= 0) parts.Add(value[start..]);
        return parts;
    }

    private static string NormalizeKeyword(string value, params string[] keywords)
    {
        if (!value.Contains('\\')) return value;
        int framingLimit = Math.Max(1, value.Length);
        var tokens = CssAuthoredTokens.Create(value, maximumTokens: framingLimit, maximumCharacters: framingLimit).Tokens;
        if (tokens.Count != 1 || tokens[0].Kind != CssAuthoredTokenKind.Identifier) return value;
        string decoded = tokens[0].Decoded ?? value;
        return keywords.FirstOrDefault(keyword => decoded.Equals(keyword, StringComparison.OrdinalIgnoreCase)) ?? value;
    }

    internal sealed class CssMathLimitException(string message) : Exception(message);

    internal static CompiledValue Parse(string property, string value)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        string lower = value.ToLowerInvariant();
        if (property == "overflow-wrap") lower = NormalizeEscapedKeyword(lower, "normal", "anywhere");
        if (property == "object-fit") lower = NormalizeEscapedKeyword(lower, "contain", "cover", "fill");
        if (property == "text-overflow") lower = NormalizeEscapedKeyword(lower, "clip", "ellipsis");
        if (property == "position") lower = NormalizeEscapedKeyword(lower, "static", "relative", "absolute");
        if (property == "z-index") lower = NormalizeEscapedKeyword(lower, "auto");
        if (property == "visibility") lower = NormalizeEscapedKeyword(lower, "visible", "hidden");
        if (property == "display") lower = NormalizeEscapedKeyword(lower, "inline", "block", "flex", "list-item", "none", "grid", "table", "table-header-group", "table-row-group", "table-footer-group", "table-row", "table-cell", "table-column-group", "table-column");
        if (property == "table-layout") lower = NormalizeEscapedKeyword(lower, "auto", "fixed");
        if (property == "border-collapse") lower = NormalizeEscapedKeyword(lower, "separate", "collapse");
        if (property == "vertical-align") lower = NormalizeEscapedKeyword(lower, "baseline", "top", "middle", "bottom");
        if (property == "justify-content")
            lower = NormalizeEscapedKeyword(lower, "normal", "flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly");
        if (property == "align-content") lower = NormalizeEscapedKeyword(lower, "space-evenly");
        return property switch
        {
            "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or
            "-gubb-checkbox-focus-fallback-color" or "-gubb-radiobutton-focus-fallback-color" or
            "-gubb-toggle-checked-dark-mark-ink" or
            "-gubb-toggle-checked-light-mark-ink" or
            "-gubb-slider-track-top-edge-color" or "-gubb-slider-track-bottom-edge-color" or
            "-gubb-text-editor-frame-color" or "-gubb-text-editor-focus-frame-color" or
            "-gubb-text-box-frame-color" or "-gubb-text-box-focus-frame-color" or
            "-gubb-text-editor-selection-background-color" or "-gubb-splitter-grip-ink" or
            "-gubb-bar-chart-axis-ink" or "-gubb-preview-selection-color" or
            "-gubb-preview-insertion-color" or "-gubb-preview-designer-contrast-color" => CompiledValue.From(Color(value)),
            "color" => CompiledValue.From(ParseSolidColour(value) ?? throw new FormatException("color requires a supported CSS solid colour.")),
            "-gubb-bar-chart-label-ink" or "-gubb-bar-chart-series-ink" =>
                CompiledValue.From((RgbColor?)(lower == "none" ? null : Color(value))),
            "-gubb-progress-fill-color" => CompiledValue.From((RgbColor?)(lower == "currentcolor" ? null : Color(value))),
            "-gubb-control-focus-mark-color" => CompiledValue.From((RgbColor?)Color(value)),
            "-gubb-text-editor-caret-color" or "-gubb-text-editor-placeholder-color" or "-gubb-text-editor-selection-color" =>
                CompiledValue.From((RgbColor?)(lower is "none" or "currentcolor" ? null : Color(value))),
            "-gubb-text-editor-highlight-comment-color" or "-gubb-text-editor-highlight-string-color" or
            "-gubb-text-editor-highlight-keyword-color" or "-gubb-text-editor-highlight-number-color" or
            "-gubb-text-editor-highlight-tag-color" or "-gubb-text-editor-highlight-entity-color" or
            "-gubb-text-editor-highlight-property-color" or "-gubb-text-editor-highlight-length-color" or
            "-gubb-text-editor-highlight-punctuation-color" or "-gubb-text-editor-highlight-attribute-color" or
            "-gubb-text-editor-highlight-value-color" =>
                CompiledValue.From((RgbColor?)(lower == "currentcolor" ? null : Color(value))),
            "-gubb-text-editor-far-edge-color" => CompiledValue.From((RgbColor?)(lower == "none" ? null : Color(value))),
            "-gubb-file-chooser-row-far-edge-color" => CompiledValue.From((RgbColor?)(lower == "none" ? null : Color(value))),
            "-gubb-scrollbar-thumb-color" => CompiledValue.From((RgbColor?)(lower == "none" ? null : Color(value))),
            "-gubb-scrollbar-track-color" => CompiledValue.From((RgbaColor?)(lower == "none" ? null : ParseSolidColour(value))),
            "-gubb-compiled-range-face" when lower is "true" or "false" => CompiledValue.From(lower == "true"),
            "-gubb-text-editor-scrollbar-face" when lower is "true" or "false" => CompiledValue.From(lower == "true"),
            "-gubb-text-box-placeholder-italic" when lower is "true" or "false" => CompiledValue.From(lower == "true"),
            "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or "-gubb-choice-mark-color" or "-gubb-menu-check-color" or
            "-gubb-tree-view-branch-line-color" or "-gubb-tree-view-branch-halo-color" =>
                CompiledValue.From((RgbColor?)(lower == "none" ? null : Color(value))),
            "-gubb-splitter-grip-visible" when lower is "true" or "false" => CompiledValue.From(lower == "true"),
            "background-color" => CompiledValue.From(ParseSolidColour(value)),
            "background-image" => CompiledValue.From(ParseBackgroundImage(value)),
            "-gubb-progress-fill-shadow" or "-gubb-progress-overlay-shadow" =>
                CompiledValue.From(ParseProgressInsetShadows(value)?.ToString() ?? "none"),
            "opacity" => CompiledValue.From(ParseOpacity(value)),
            "transform" => CompiledValue.From(ParseTransformList(value).ToCssString()),
            "clip-path" => ParseClipPath(value),
            "filter" or "backdrop-filter" => CompiledValue.From(FormatBlur(ParseBlur(value))),
            "-gubb-range-thumb-image" or "-gubb-text-editor-scrollbar-thumb-image" or "-gubb-progress-fill-image" => CompiledValue.From(ParseBackgroundImage(value)),
            "-gubb-caption-close-artwork" when lower is "none" or "xp-blue" => CompiledValue.From(lower),
            "-gubb-caption-frame-artwork" when lower is "none" or "xp-blue" => CompiledValue.From(lower),
            "-gubb-button-face" when lower is "true" or "false" => CompiledValue.From(lower == "true"),
            "transition" => CompiledValue.From(ParseTransitionList(value).ToCssString()),
            "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color" =>
                CompiledValue.From(lower == "currentcolor" ? null : ParseSolidColour(value)),
            "gap" or "row-gap" or "column-gap" or "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
            "margin-left" or "margin-right" or "margin-top" or "margin-bottom" => ParseSpacing(property, value),
            "font-size" => CompiledValue.From(Number(value, "px", positive: true)),
            "font-weight" => CompiledValue.From(ParseFontWeight(value).ToString()),
            "line-height" => CompiledValue.From(ParseLineHeightValue(value).ToCssString()),
            "letter-spacing" => CompiledValue.From(FormatLetterSpacing(ParseLetterSpacingValue(value))),
            "border-radius" or "border-top-left-radius" or "border-top-right-radius" or
            "border-bottom-right-radius" or "border-bottom-left-radius" => CompiledValue.From(Number(value, "px")),
            "outline-offset" => CompiledValue.From(ParseOutlineOffset(value)),
            "-gubb-tree-view-branch-line-width" => CompiledValue.From(Number(value, "px")),
            "-gubb-tree-view-branch-halo-extra-width" => CompiledValue.From(Number(value, "px")),
            "-gubb-listview-cell-inset-left" or "-gubb-listview-cell-inset-right" or
            "-gubb-listview-cell-inset-top" or "-gubb-listview-cell-inset-bottom" => CompiledValue.From(Number(value, "px")),
            "-gubb-listbox-row-icon-leading" or "-gubb-listbox-row-icon-size" or "-gubb-listbox-row-text-offset" => CompiledValue.From(Number(value, "px")),
            "-gubb-toggle-checked-mark-height" or "-gubb-link-label-idle-underline-thickness" or "-gubb-link-label-pressed-underline-thickness" or
            "-gubb-icon-slot-width" or "-gubb-icon-slot-height" => CompiledValue.From(Number(value, "px")),
            "-gubb-toggle-pressed-mark-factor" => CompiledValue.From(Number(value, "")),
            "-gubb-choice-marker-size" or "-gubb-choice-marker-inset" or "-gubb-choice-marker-edge" or
            "-gubb-checkbox-mark-extent" or "-gubb-checkbox-marker-radius" or "-gubb-checkbox-focus-edge" or "-gubb-radiobutton-mark-extent" or
            "-gubb-radiobutton-focus-inset" or "-gubb-radiobutton-focus-edge" or
            "-gubb-toggle-pressed-strip-thickness" or "-gubb-toggle-focus-inset" or "-gubb-toggle-focus-edge" or
            "-gubb-link-focus-inset" or "-gubb-link-focus-edge" or "-gubb-dropdown-arrow-width" or
            "-gubb-dropdown-text-leading-inset" or "-gubb-dropdown-text-trailing-reserve" or
            "-gubb-slider-thumb-size" or "-gubb-slider-track-thickness" or "-gubb-slider-focus-edge" or "-gubb-rating-star-size" or "-gubb-rating-star-gap" => CompiledValue.From(Number(value, "px")),
            "-gubb-scrollbar-thumb-width" or "-gubb-scrollbar-thumb-radius" or
            "-gubb-scrollbar-min-thumb-length-px" or "-gubb-text-editor-scrollbar-gutter-width-px" or
            "-gubb-text-editor-scrollbar-separator-width-px" or "-gubb-text-editor-frame-width-px" or
            "-gubb-text-editor-caret-width-px" or "-gubb-text-box-frame-width-px" or "-gubb-text-box-text-inset-px" => CompiledValue.From(Number(value, "px")),
            "-gubb-splitter-grip-mark-length" or "-gubb-splitter-grip-mark-thickness" or "-gubb-splitter-grip-mark-gap" or
            "-gubb-bar-chart-axis-thickness-px" or "-gubb-bar-chart-value-band-px" or "-gubb-bar-chart-label-band-px" or
            "-gubb-bar-chart-band-gap-px" or "-gubb-bar-chart-bar-inset-px" => CompiledValue.From(Number(value, "px")),
            "-gubb-preview-selection-thickness" or "-gubb-preview-insertion-thickness" or
            "-gubb-preview-insertion-arm-length" or "-gubb-preview-insertion-bracket-height" or
            "-gubb-preview-designer-outline-thickness" or "-gubb-preview-designer-inset" or
            "-gubb-preview-designer-line-inset" => CompiledValue.From(Number(value, "")),
            "font-family" => CompiledValue.From(ParseFontFamily(value)),
            "text-align" when lower is "left" or "center" or "right" => CompiledValue.From(lower),
            "overflow-wrap" when lower is "normal" or "anywhere" => CompiledValue.From(lower),
            "object-fit" when lower is "contain" or "cover" or "fill" => CompiledValue.From(lower),
            "white-space" when lower is "normal" or "nowrap" or "pre" or "pre-wrap" => CompiledValue.From(lower),
            "text-overflow" when lower is "clip" or "ellipsis" => CompiledValue.From(lower),
            "-gubb-caption-layout" when lower is "ordinary" or "grouped" => CompiledValue.From(lower),
            "appearance" when lower is "auto" or "none" => CompiledValue.From(lower),
            "container-type" when lower is "normal" or "inline-size" => CompiledValue.From(lower),
            "box-shadow" => CompiledValue.From(BoxShadowList.Parse(value)?.ToString() ?? "none"),
            "outline" => CompiledValue.From(ParseOutline(value)?.ToString() ?? "none"),
            "display" when lower is "inline" or "block" or "flex" or "list-item" or "none" or "grid" or "table" or "table-header-group" or "table-row-group" or "table-footer-group" or "table-row" or "table-cell" or "table-column-group" or "table-column" => CompiledValue.From(lower),
            "table-layout" when lower is "auto" or "fixed" => CompiledValue.From(lower),
            "border-collapse" when lower is "separate" or "collapse" => CompiledValue.From(lower),
            "border-spacing" => CompiledValue.From(ParseTableBorderSpacing(value)),
            "vertical-align" when lower is "baseline" or "top" or "middle" or "bottom" => CompiledValue.From(lower),
            "grid-template-columns" => CompiledValue.From(ParseGridTrackList(value, allowRepeat: true)),
            "grid-column-start" => CompiledValue.From(ParseGridPlacement(value, allowSpan: false)),
            "grid-column-end" => CompiledValue.From(ParseGridPlacement(value, allowSpan: true)),
            "justify-items" when lower is "normal" or "stretch" or "start" or "end" or "center" => CompiledValue.From(lower),
            "justify-self" when lower is "auto" or "normal" or "stretch" or "start" or "end" or "center" => CompiledValue.From(lower),
            "list-style-type" when lower is "disc" or "decimal" or "none" => CompiledValue.From(lower),
            "overflow-y" when lower is "visible" or "auto" or "clip" or "hidden" => CompiledValue.From(lower),
            "overflow-x" when lower is "visible" or "auto" or "clip" or "hidden" => CompiledValue.From(lower),
            "box-sizing" when lower is "content-box" or "border-box" => CompiledValue.From(lower),
            "aspect-ratio" => CompiledValue.From(ParseAspectRatio(value)),
            "order" => CompiledValue.From(ParseOrder(value)),
            "position" when lower is "static" or "relative" or "absolute" => CompiledValue.From(lower),
            "visibility" when lower is "visible" or "hidden" => CompiledValue.From(lower),
            "z-index" => CompiledValue.From(ParseZIndex(value)),
            "top" or "right" or "bottom" or "left" => CompiledValue.From(ParseInsetLiteral(value)),
            "flex-grow" or "flex-shrink" => CompiledValue.From(FlexFactor(value)),
            "align-items" when lower is "stretch" or "center" or "flex-start" or "flex-end" or "baseline" => CompiledValue.From(lower),
            "align-self" when lower is "auto" or "stretch" or "center" or "flex-start" or "flex-end" or "baseline" => CompiledValue.From(lower),
            "flex-direction" when lower is "row" or "column" or "row-reverse" or "column-reverse" => CompiledValue.From(lower),
            "flex-wrap" when lower is "nowrap" or "wrap" => CompiledValue.From(lower),
            "justify-content" when lower is "normal" or "flex-start" or "flex-end" or "center" or "space-between" or "space-around" or "space-evenly" => CompiledValue.From(lower),
            "align-content" when lower is "stretch" or "flex-start" or "flex-end" or "center" or "space-between" or "space-around" or "space-evenly" => CompiledValue.From(lower),
            "border-left-width" or "border-right-width" or "border-top-width" or "border-bottom-width" =>
                CompiledValue.From(LayoutLength.Pixels(Number(value, "px"))),
            "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" when lower is "none" or "solid" => CompiledValue.From(lower),
            "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height" or "flex-basis" or
            "-gubb-data-grid-row-height" or "-gubb-data-grid-header-height" or "-gubb-data-grid-scrollbar-thickness" or
            "-gubb-data-grid-baseline-rows-viewport-height" or "-gubb-data-grid-validation-band-height" =>
                CompiledValue.From(ParseLength(property, value)),
            _ => throw new FormatException($"Unsupported or invalid CSS value '{value}' for '{property}'.")
        };
    }

    internal static BoxShadowList? ParseProgressInsetShadows(string value)
    {
        BoxShadowList? shadows = BoxShadowList.Parse(value);
        if (shadows is not null && shadows.Any(shadow => !shadow.Inset))
            throw new FormatException("Progress shadows must all use the inset keyword.");
        return shadows;
    }

    private static string ParseAspectRatio(string value)
    {
        string text = value.Trim();
        if (text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        string[] parts = text.Split('/');
        if (parts.Length is < 1 or > 2 || parts.Any(part =>
                !double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                !double.IsFinite(number) || number <= 0))
            throw new FormatException("aspect-ratio accepts auto or positive finite numbers separated by one slash.");

        double numerator = double.Parse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
        double denominator = parts.Length == 1 ? 1 : double.Parse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
        double ratio = numerator / denominator;
        if (!double.IsFinite(ratio) || ratio <= 0)
            throw new FormatException("aspect-ratio must resolve to a positive finite value.");
        return ratio.ToString("R", CultureInfo.InvariantCulture);
    }

    internal static CompiledValue ParseNonNegativeLength(string propertyName, string value) =>
        ParseSpacing(propertyName, value, customNonNegative: true);

    private static CompiledValue ParseSpacing(string property, string value, bool customNonNegative = false)
    {
        bool margin = property is "margin-left" or "margin-right" or "margin-top" or "margin-bottom";
        string trimmed = value.Trim();
        string lower = trimmed.ToLowerInvariant();
        if (lower == "auto")
        {
            if (!margin) throw new FormatException($"The '{property}' property does not accept auto.");
            return CompiledValue.From(LayoutLength.Auto);
        }
        if (CssMathExpressionParser.StartsWithFunction(trimmed))
        {
            CssMathValue expression = new CssMathExpressionParser(trimmed).Parse();
            LayoutLength length = expression.Length ?? expression.Kind switch
            {
                CssMathKind.Pixels => LayoutLength.Spacing(LayoutLengthKind.Pixels, expression.Value),
                CssMathKind.Em => LayoutLength.Spacing(LayoutLengthKind.Em, expression.Value),
                CssMathKind.Rem => LayoutLength.Spacing(LayoutLengthKind.Rem, expression.Value),
                _ => throw new FormatException("Spacing math accepts only pixel, em and rem lengths.")
            };
            bool validSpacing = customNonNegative
                ? LayoutProperties.IsValidNonNegativeSpacingLength(length)
                : LayoutProperties.IsValidSpacingValue(SpacingProperty(property), length);
            if (length.HasPercentageTerm || !validSpacing)
                throw new FormatException($"The '{property}' value is outside its supported spacing range.");
            return CompiledValue.From(length);
        }
        if (lower.EndsWith("rem", StringComparison.Ordinal))
            return CompiledValue.From(LayoutLength.Spacing(LayoutLengthKind.Rem, Number(trimmed, "rem", signed: margin)));
        if (lower.EndsWith("em", StringComparison.Ordinal))
            return CompiledValue.From(LayoutLength.Spacing(LayoutLengthKind.Em, Number(trimmed, "em", signed: margin)));
        if (margin && trimmed.StartsWith("-", StringComparison.Ordinal))
            return CompiledValue.From(LayoutLength.Spacing(LayoutLengthKind.Pixels, Number(trimmed, "px", signed: true)));
        return CompiledValue.From(Number(trimmed, "px", signed: margin));

        static StyleProperty<double> SpacingProperty(string name) => name switch
        {
            "gap" => LayoutProperties.Gap,
            "row-gap" => LayoutProperties.RowGap,
            "column-gap" => LayoutProperties.ColumnGap,
            "padding-left" => LayoutProperties.PaddingLeft,
            "padding-right" => LayoutProperties.PaddingRight,
            "padding-top" => LayoutProperties.PaddingTop,
            "padding-bottom" => LayoutProperties.PaddingBottom,
            "margin-left" => LayoutProperties.MarginLeft,
            "margin-right" => LayoutProperties.MarginRight,
            "margin-top" => LayoutProperties.MarginTop,
            "margin-bottom" => LayoutProperties.MarginBottom,
            _ => throw new FormatException("Unknown spacing property.")
        };
    }

    private static string ParseBackgroundImage(string value)
    {
        string trimmed = TrimCssWhitespace(value);
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)) return "none";
        int openingParenthesis = trimmed.IndexOf('(');
        if (openingParenthesis <= 0 || !trimmed.EndsWith(')'))
            throw new FormatException("background-image accepts none or one supported linear-gradient() or radial-gradient().");

        string functionName = trimmed[..openingParenthesis];
        string[] parts = SplitFunctionArguments(trimmed[(openingParenthesis + 1)..^1]);
        if (functionName.Equals("linear-gradient", StringComparison.OrdinalIgnoreCase))
        {
            double angleDegrees = 180;
            int firstStop = 0;
            CssGradientKind? directionKind = null;
            if (TryParseLinearDirection(parts[0], out CssGradientKind? parsedKind, out double parsedAngle))
            {
                directionKind = parsedKind;
                angleDegrees = parsedAngle;
                firstStop = 1;
            }

            List<CssGradientStop> stops = ParseGradientStops(parts, firstStop);
            CssGradient gradient = directionKind is { } kind
                ? new CssGradient(kind, stops)
                : CssGradient.Linear(angleDegrees, stops);
            return gradient.ToCanonicalString();
        }

        if (functionName.Equals("radial-gradient", StringComparison.OrdinalIgnoreCase))
        {
            CssGradientKind kind = CssGradientKind.Ellipse;
            double centreX = .5;
            double centreY = .5;
            int firstStop = 0;
            if (TryParseRadialPrelude(parts[0], out CssGradientKind parsedKind, out double parsedCentreX,
                    out double parsedCentreY))
            {
                kind = parsedKind;
                centreX = parsedCentreX;
                centreY = parsedCentreY;
                firstStop = 1;
            }

            return new CssGradient(kind, centreX, centreY, ParseGradientStops(parts, firstStop)).ToCanonicalString();
        }

        throw new FormatException("background-image accepts none or one supported linear-gradient() or radial-gradient().");
    }

    private static bool IsGradientFunction(string value) =>
        value.StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("radial-gradient(", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseLinearDirection(string value, out CssGradientKind? directionKind,
        out double angleDegrees)
    {
        directionKind = null;
        angleDegrees = 180;
        List<string> components = SplitComponents(value);
        if (components.Count == 1 && TryParseGradientAngle(components[0], out angleDegrees))
            return true;
        if (components.Count is < 2 or > 3 || !components[0].Equals("to", StringComparison.OrdinalIgnoreCase))
            return false;

        string first = components[1].ToLowerInvariant();
        string? second = components.Count == 3 ? components[2].ToLowerInvariant() : null;
        (bool Horizontal, bool Vertical) firstAxis = DirectionAxis(first);
        if (firstAxis == default)
            return false;

        bool horizontal = firstAxis.Horizontal;
        bool vertical = firstAxis.Vertical;
        if (second is not null)
        {
            (bool Horizontal, bool Vertical) secondAxis = DirectionAxis(second);
            if (secondAxis == default || horizontal == secondAxis.Horizontal || vertical == secondAxis.Vertical)
                return false;
            horizontal |= secondAxis.Horizontal;
            vertical |= secondAxis.Vertical;
        }

        if (horizontal && vertical)
        {
            bool top = first == "top" || second == "top";
            bool left = first == "left" || second == "left";
            directionKind = (top, left) switch
            {
                (true, true) => CssGradientKind.ToTopLeft,
                (true, false) => CssGradientKind.ToTopRight,
                (false, false) => CssGradientKind.ToBottomRight,
                _ => CssGradientKind.ToBottomLeft
            };
            return true;
        }

        angleDegrees = first is "top" or "bottom"
            ? first == "top" ? 0 : 180
            : first == "left" ? 270 : 90;
        return true;

        static (bool Horizontal, bool Vertical) DirectionAxis(string component) => component switch
        {
            "left" or "right" => (true, false),
            "top" or "bottom" => (false, true),
            _ => default
        };
    }

    private static bool TryParseGradientAngle(string value, out double angleDegrees)
    {
        angleDegrees = 0;
        string unit;
        double multiplier;
        if (value.EndsWith("deg", StringComparison.OrdinalIgnoreCase))
        {
            unit = "deg";
            multiplier = 1;
        }
        else if (value.EndsWith("grad", StringComparison.OrdinalIgnoreCase))
        {
            unit = "grad";
            multiplier = .9;
        }
        else if (value.EndsWith("rad", StringComparison.OrdinalIgnoreCase))
        {
            unit = "rad";
            multiplier = 180 / Math.PI;
        }
        else if (value.EndsWith("turn", StringComparison.OrdinalIgnoreCase))
        {
            unit = "turn";
            multiplier = 360;
        }
        else
        {
            return TryParseCssNumber(value, out double zero) && zero == 0;
        }

        if (!TryParseCssNumber(value[..^unit.Length], out double number))
            return false;

        angleDegrees = number * multiplier;
        return double.IsFinite(angleDegrees);
    }

    private static bool TryParseRadialPrelude(string value, out CssGradientKind kind, out double centreX,
        out double centreY)
    {
        kind = CssGradientKind.Ellipse;
        centreX = .5;
        centreY = .5;
        List<string> components = SplitComponents(value);
        if (components.Count == 0)
            return false;

        int shapeIndex = 0;
        if (components[0].Equals("circle", StringComparison.OrdinalIgnoreCase))
        {
            kind = CssGradientKind.Circle;
            shapeIndex = 1;
        }
        else if (components[0].Equals("ellipse", StringComparison.OrdinalIgnoreCase))
        {
            shapeIndex = 1;
        }
        else if (!components[0].Equals("at", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int atIndex = components.FindIndex(component => component.Equals("at", StringComparison.OrdinalIgnoreCase));
        if (atIndex < 0)
            return shapeIndex > 0 && components.Count == shapeIndex;
        if (atIndex != shapeIndex || atIndex + 1 >= components.Count)
            return false;

        return TryParseRadialPosition(components[(atIndex + 1)..], out centreX, out centreY);
    }

    private static bool TryParseRadialPosition(List<string> components, out double centreX, out double centreY)
    {
        centreX = .5;
        centreY = .5;
        if (components.Count is < 1 or > 2)
            return false;

        if (components.Count == 1)
        {
            if (TryParseAxisPosition(components[0], true, out centreX))
                return true;
            return TryParseAxisPosition(components[0], false, out centreY);
        }

        string first = components[0];
        string second = components[1];
        bool hasHorizontal = TryParseAxisPosition(first, true, out double horizontal);
        bool hasVertical = TryParseAxisPosition(second, false, out double vertical);
        if (hasHorizontal && hasVertical)
        {
            centreX = horizontal;
            centreY = vertical;
            return true;
        }

        if (IsRadialKeyword(first) && IsRadialKeyword(second) &&
            TryParseAxisPosition(first, false, out vertical) &&
            TryParseAxisPosition(second, true, out horizontal))
        {
            centreX = horizontal;
            centreY = vertical;
            return true;
        }

        return false;

        static bool IsRadialKeyword(string value) => value.Equals("left", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("right", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("top", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("bottom", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("center", StringComparison.OrdinalIgnoreCase);

        static bool TryParseAxisPosition(string value, bool horizontal, out double position)
        {
            position = .5;
            string keyword = value.ToLowerInvariant();
            if (keyword == "center")
                return true;
            if ((horizontal && keyword == "left") || (!horizontal && keyword == "top"))
            {
                position = 0;
                return true;
            }
            if ((horizontal && keyword == "right") || (!horizontal && keyword == "bottom"))
            {
                position = 1;
                return true;
            }

            if (!value.EndsWith('%') || !TryParseCssNumber(value[..^1], out double percentage) ||
                percentage is < 0 or > 100)
                return false;
            position = percentage / 100;
            return true;
        }
    }

    private static List<CssGradientStop> ParseGradientStops(string[] parts, int firstStop)
    {
        if (parts.Length - firstStop is < 2 or > 8)
            throw new FormatException("A gradient requires two to eight colour stops.");

        var colours = new RgbaColor[parts.Length - firstStop];
        var offsets = new double?[colours.Length];
        for (int index = 0; index < colours.Length; index++)
        {
            List<string> components = SplitComponents(parts[index + firstStop]);
            if (components.Count is < 1 or > 2)
                throw new FormatException("Each gradient stop accepts a supported solid colour and an optional percentage.");

            colours[index] = ParseSolidColour(components[0])
                ?? throw new FormatException("Gradient stops require a supported CSS solid colour.");
            if (components.Count == 2)
            {
                string position = components[1];
                if (!position.EndsWith('%') || !TryParseCssNumber(position[..^1], out double percentage) ||
                    !double.IsFinite(percentage) || percentage is < 0 or > 100)
                    throw new FormatException("Gradient stop positions must be finite percentages from 0% to 100%.");
                offsets[index] = percentage / 100;
            }
        }

        offsets[0] ??= 0;
        offsets[^1] ??= 1;
        double previous = 0;
        for (int index = 0; index < offsets.Length; index++)
        {
            if (offsets[index] is { } offset)
            {
                offsets[index] = Math.Max(offset, previous);
                previous = offsets[index]!.Value;
            }
        }

        int left = 0;
        while (left < offsets.Length - 1)
        {
            int right = left + 1;
            while (right < offsets.Length && offsets[right] is null)
                right++;

            double start = offsets[left]!.Value;
            double end = offsets[right]!.Value;
            int missing = right - left - 1;
            for (int step = 1; step <= missing; step++)
                offsets[left + step] = DistributeGradientStopOffset(start, end, step, missing + 1);
            left = right;
        }

        return colours.Select((colour, index) => new CssGradientStop(offsets[index]!.Value, colour)).ToList();
    }

    internal static double DistributeGradientStopOffset(double startOffset, double endOffset, int step,
        int intervalCount) => startOffset + (endOffset - startOffset) * step / intervalCount;

    internal static CssGradient? ParseBackgroundImageCanonical(string value)
    {
        if (value == "none") return null;
        return CssGradient.ParseCanonical(value);
    }

    private static string[] SplitFunctionArguments(string value)
    {
        var result = new List<string>();
        int start = 0, depth = 0;
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (character == '(') depth++;
            else if (character == ')') depth--;
            else if (character == ',' && depth == 0)
            {
                result.Add(TrimCssWhitespace(value[start..index]));
                start = index + 1;
            }
        }
        result.Add(TrimCssWhitespace(value[start..]));
        return result.ToArray();
    }

    internal static OutlineStyle? ParseOutline(string value)
    {
        var components = SplitComponents(value);
        if (components.Count == 1 && NormalizeKeyword(components[0], "none").Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;

        const string error = "outline requires none or an explicit non-negative px width, solid and a supported CSS solid colour.";
        if (components.Count != 3) throw new FormatException(error);
        double? width = null;
        RgbaColor? colour = null;
        bool hasColour = false;
        bool solid = false;
        foreach (string component in components)
        {
            string dimension = NormalizeEscapedDimensionUnit(component, allowRelativeUnits: false);
            if (width is null && dimension.EndsWith("px", StringComparison.OrdinalIgnoreCase) &&
                TryParseCssNumber(dimension[..^2], out double pixels) && pixels >= 0)
                width = pixels == 0 ? 0 : pixels;
            else if (!solid && NormalizeKeyword(component, "solid").Equals("solid", StringComparison.OrdinalIgnoreCase))
                solid = true;
            else if (!hasColour && component.Equals("currentcolor", StringComparison.OrdinalIgnoreCase))
                hasColour = true;
            else if (!hasColour)
            {
                colour = ParseSolidColour(component);
                hasColour = colour is not null;
            }
            else throw new FormatException(error);
        }
        if (width is null || !solid || !hasColour) throw new FormatException(error);
        return new OutlineStyle(width.Value, colour);
    }

    internal static double ParseOutlineOffset(string value)
    {
        const string error = "outline-offset requires a finite signed px value or unitless zero.";
        string normalized = NormalizeEscapedDimensionUnit(value, allowRelativeUnits: false);
        if (normalized.EndsWith("px", StringComparison.OrdinalIgnoreCase) &&
            TryParseCssNumber(normalized[..^2], out double pixels))
            return pixels;
        if (TryReadCssNumberPrefix(normalized, 0, out int numberEnd, out bool nonZeroMantissa) &&
            numberEnd == normalized.Length && !nonZeroMantissa && TryParseCssNumber(normalized, out double zero) && zero == 0d)
            return 0d;
        throw new FormatException(error);
    }

    internal static double ParseOpacity(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string trimmed = TrimCssWhitespace(value);
        if (StartsWithMathFunction(trimmed))
        {
            CssMathValue expression = ParseMathExpression(trimmed, CssMathMode.ColourComponent);
            if (expression.Kind is not (CssMathKind.Scalar or CssMathKind.Percentage))
                throw new FormatException("opacity math must resolve to a number or percentage.");
            double calculatedOpacity = expression.Kind == CssMathKind.Percentage
                ? expression.Value / 100d
                : expression.Value;
            return Math.Clamp(calculatedOpacity, 0d, 1d);
        }

        bool isPercentage = trimmed.EndsWith('%');
        double opacity = isPercentage
            ? Number(trimmed, "%", signed: true) / 100d
            : Number(trimmed, "", signed: true);
        return Math.Clamp(opacity, 0d, 1d);
    }

    internal static double? ParseBlur(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string source = RemoveComments(value);
        var tokens = CssAuthoredTokens.Create(source, 16, 128).Tokens;
        CssAuthoredToken[] meaningful = tokens.Where(token => token.Kind != CssAuthoredTokenKind.Whitespace).ToArray();
        if (meaningful.Length == 1 && meaningful[0].Kind == CssAuthoredTokenKind.Identifier &&
            string.Equals(meaningful[0].Decoded ?? meaningful[0].Text, "none", StringComparison.OrdinalIgnoreCase))
            return null;

        if (meaningful.Length == 2 && meaningful[0].Kind == CssAuthoredTokenKind.Function &&
            string.Equals(meaningful[0].Decoded ?? meaningful[0].Text[..^1], "blur", StringComparison.OrdinalIgnoreCase) &&
            meaningful[1].Kind == CssAuthoredTokenKind.Punctuation && meaningful[1].Text == ")")
            return 0;

        if (meaningful.Length != 3 || meaningful[0].Kind != CssAuthoredTokenKind.Function ||
            !string.Equals(meaningful[0].Decoded ?? meaningful[0].Text[..^1], "blur", StringComparison.OrdinalIgnoreCase) ||
            meaningful[1].Kind is not (CssAuthoredTokenKind.Dimension or CssAuthoredTokenKind.Number) ||
            meaningful[2].Kind != CssAuthoredTokenKind.Punctuation || meaningful[2].Text != ")")
            throw new FormatException("filter and backdrop-filter support none or one blur() with a non-negative pixel radius.");

        double parsed;
        if (meaningful[1].Kind == CssAuthoredTokenKind.Number)
        {
            if (!TryParseCssNumber(meaningful[1].Text, out parsed) || parsed != 0)
                throw new FormatException("blur() requires a pixel radius.");
        }
        else
        {
            string dimension = NormalizeEscapedDimensionUnit(meaningful[1].Text, allowRelativeUnits: false);
            if (!dimension.EndsWith("px", StringComparison.OrdinalIgnoreCase) ||
                !TryParseCssNumber(dimension[..^2], out parsed))
                throw new FormatException("blur() requires a pixel radius.");
        }

        if (!double.IsFinite(parsed) || parsed < 0)
            throw new FormatException("blur() requires a finite non-negative pixel radius.");
        return parsed;
    }

    internal static string FormatBlur(double? radius) => radius is null
        ? "none"
        : $"blur({radius.Value.ToString("R", CultureInfo.InvariantCulture)}px)";

    internal static TransitionList ParseTransitionList(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // CSS comments separate adjacent tokens. Remove them before using the shared tokenizer;
        // quoted strings and escapes are still scanned so comment-like text is not discarded.
        string source = RemoveComments(value);
        var tokens = CssAuthoredTokens.Create(source, 128, 256).Tokens;
        var items = tokens.Where(token => token.Kind != CssAuthoredTokenKind.Whitespace).ToArray();
        if (items.Length == 1 && items[0].Kind == CssAuthoredTokenKind.Identifier &&
            string.Equals(items[0].Decoded ?? items[0].Text, "none", StringComparison.OrdinalIgnoreCase))
            return TransitionList.None;
        var entries = new List<TransitionEntry>();
        var group = new List<CssAuthoredToken>();
        foreach (var token in tokens)
        {
            if (token.Kind == CssAuthoredTokenKind.Punctuation && token.Text == ",")
            {
                entries.Add(ParseTransitionEntry(group));
                group.Clear();
            }
            else if (token.Kind != CssAuthoredTokenKind.Whitespace) group.Add(token);
        }
        if (group.Count == 0)
            throw new FormatException(entries.Count == 0
                ? "transition requires none or a comma-separated list of supported property, duration and easing entries."
                : "A transition list cannot end with an empty item.");
        entries.Add(ParseTransitionEntry(group));
        return new TransitionList(entries.ToArray());

        static TransitionEntry ParseTransitionEntry(List<CssAuthoredToken> tokens)
        {
            if (tokens.Count != 3) throw new FormatException("Each transition requires a supported property, a time and linear, ease or ease-out easing.");
            TransitionProperty? property = null;
            double? duration = null;
            TransitionEasing? easing = null;
            foreach (CssAuthoredToken token in tokens)
            {
                string identifier = token.Decoded ?? token.Text;
                if (token.Kind == CssAuthoredTokenKind.Identifier && property is null &&
                    TransitionCssNames.TryParseProperty(identifier, out TransitionProperty parsedProperty))
                    property = parsedProperty;
                else if (token.Kind == CssAuthoredTokenKind.Identifier && easing is null &&
                    TransitionCssNames.TryParseEasing(identifier, out TransitionEasing parsedEasing))
                    easing = parsedEasing;
                else if (token.Kind == CssAuthoredTokenKind.Dimension && duration is null && CssAuthoredTokens.TryReadDimension(token, out string number, out string unit) &&
                    (unit.Equals("s", StringComparison.OrdinalIgnoreCase) || unit.Equals("ms", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || !double.IsFinite(seconds) || seconds < 0)
                        throw new FormatException("transition duration must be a finite non-negative time.");
                    if (unit.Equals("ms", StringComparison.OrdinalIgnoreCase)) seconds /= 1000;
                    if (!double.IsFinite(seconds)) throw new FormatException("transition duration is too large.");
                    duration = seconds;
                }
                else throw new FormatException("transition supports one supported CSS property, a non-negative time and linear, ease or ease-out easing.");
            }
            if (property is null || duration is null || easing is null) throw new FormatException("Each transition requires a supported property, a time and easing.");
            return new TransitionEntry(property.Value, duration.Value, easing.Value);
        }
    }

    internal static TransformList ParseTransformList(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string source = RemoveComments(value);
        var tokens = CssAuthoredTokens.Create(source, 128, 1_024).Tokens;
        CssAuthoredToken[] meaningful = tokens.Where(token => token.Kind != CssAuthoredTokenKind.Whitespace).ToArray();
        if (meaningful.Length == 1 && meaningful[0].Kind == CssAuthoredTokenKind.Identifier &&
            string.Equals(meaningful[0].Decoded ?? meaningful[0].Text, "none", StringComparison.OrdinalIgnoreCase))
            return TransformList.None;

        var operations = new List<TransformOperation>();
        for (int index = 0; index < tokens.Count;)
        {
            CssAuthoredToken function = tokens[index];
            if (function.Kind == CssAuthoredTokenKind.Whitespace)
            {
                index++;
                continue;
            }
            if (function.Kind != CssAuthoredTokenKind.Function)
                throw InvalidTransform("Expected a translate or scale function.");

            int closeIndex = index + 1;
            while (closeIndex < tokens.Count && !(tokens[closeIndex].Kind == CssAuthoredTokenKind.Punctuation && tokens[closeIndex].Text == ")"))
            {
                if (tokens[closeIndex].Kind == CssAuthoredTokenKind.Function ||
                    tokens[closeIndex].Kind == CssAuthoredTokenKind.Punctuation && tokens[closeIndex].Text == "(")
                    throw InvalidTransform("Nested transform functions are not supported.");
                closeIndex++;
            }
            if (closeIndex >= tokens.Count) throw InvalidTransform("A transform function is not closed.");
            CssAuthoredToken[] arguments = tokens.Skip(index + 1).Take(closeIndex - index - 1)
                .Where(token => token.Kind is not (CssAuthoredTokenKind.Whitespace or CssAuthoredTokenKind.Punctuation) || token.Text == ",")
                .ToArray();
            if (arguments.Any(token => token.Kind == CssAuthoredTokenKind.Punctuation && token.Text != ","))
                throw InvalidTransform("Only commas may separate transform arguments.");
            CssAuthoredToken[] values = arguments.Where(token => token.Text != ",").ToArray();
            int commaCount = arguments.Count(token => token.Text == ",");
            if (values.Length is < 1 or > 2 || commaCount > 1 || commaCount != 0 && values.Length != 2)
                throw InvalidTransform("A transform function requires one or two supported arguments.");

            string name = function.Decoded ?? function.Text[..^1];
            TransformOperation operation = name.ToLowerInvariant() switch
            {
                "translate" => TransformOperation.Translate(ParseLength(values[0]),
                    values.Length == 2 ? ParseLength(values[1]) : TransformLength.Pixels(0)),
                "translatex" when values.Length == 1 => TransformOperation.TranslateX(ParseLength(values[0])),
                "translatey" when values.Length == 1 => TransformOperation.TranslateY(ParseLength(values[0])),
                "scale" => TransformOperation.Scale(ParseNumber(values[0]), values.Length == 2 ? ParseNumber(values[1]) : ParseNumber(values[0])),
                "scalex" when values.Length == 1 => TransformOperation.ScaleX(ParseNumber(values[0])),
                "scaley" when values.Length == 1 => TransformOperation.ScaleY(ParseNumber(values[0])),
                "rotate" or "skew" or "skewx" or "skewy" or "matrix" or "matrix3d" or "perspective" =>
                    throw InvalidTransform($"The {name} function is not supported."),
                _ => throw InvalidTransform($"The {name} function is not supported.")
            };
            operations.Add(operation);
            index = closeIndex + 1;
        }
        if (operations.Count == 0) throw InvalidTransform("transform requires none or a supported transform function list.");
        return new TransformList(operations.ToArray());

        static TransformLength ParseLength(CssAuthoredToken token)
        {
            if (token.Kind == CssAuthoredTokenKind.Percentage &&
                double.TryParse(token.Text.AsSpan(0, token.Text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double percentage) &&
                double.IsFinite(percentage)) return TransformLength.Percentage(percentage);
            if (token.Kind == CssAuthoredTokenKind.Dimension && CssAuthoredTokens.TryReadDimension(token, out string number, out string unit) &&
                unit.Equals("px", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double pixels) && double.IsFinite(pixels))
                return TransformLength.Pixels(pixels);
            if (token.Kind == CssAuthoredTokenKind.Number &&
                double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double zero) && zero == 0)
                return TransformLength.Pixels(0);
            throw InvalidTransform("Translations accept signed px or % lengths and unitless zero.");
        }

        static double ParseNumber(CssAuthoredToken token)
        {
            if (token.Kind == CssAuthoredTokenKind.Number &&
                double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
                return number;
            throw InvalidTransform("Scales accept finite unitless numbers.");
        }

        static FormatException InvalidTransform(string detail) =>
            new($"transform supports ordered translate, translateX, translateY, scale, scaleX and scaleY functions; {detail}");
    }

    private static string RemoveComments(string value)
    {
        var result = new System.Text.StringBuilder(value.Length);
        char quote = '\0';
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (quote != '\0')
            {
                result.Append(c);
                if (c == '\\' && i + 1 < value.Length) result.Append(value[++i]);
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c == '\\' && i + 1 < value.Length)
            {
                result.Append(c).Append(value[++i]);
                continue;
            }
            if (c is '\'' or '"') { quote = c; result.Append(c); continue; }
            if (c == '/' && i + 1 < value.Length && value[i + 1] == '*')
            {
                int end = value.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) throw new FormatException("A CSS comment is not closed.");
                result.Append(' ');
                i = end + 1;
                continue;
            }
            result.Append(c);
        }
        return result.ToString();
    }

    internal static string ParseZIndex(string value)
    {
        string token = CssAuthoredTokens.TrimWhitespace(value);
        if (NormalizeEscapedKeyword(token, "auto").Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        if (token.Length == 0) throw new FormatException("z-index requires auto or a signed 32-bit integer.");
        int digit = token[0] is '+' or '-' ? 1 : 0;
        if (digit == token.Length || token.AsSpan(digit).IndexOfAnyExceptInRange('0', '9') >= 0 ||
            !int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number))
            throw new FormatException("z-index requires auto or a signed 32-bit integer.");
        return number.ToString(CultureInfo.InvariantCulture);
    }

    private static string ParseOrder(string value)
    {
        string token = CssAuthoredTokens.TrimWhitespace(value);
        if (token.Length == 0) throw new FormatException("order requires a signed 32-bit integer.");
        int digit = token[0] is '+' or '-' ? 1 : 0;
        if (digit == token.Length || token.AsSpan(digit).IndexOfAnyExceptInRange('0', '9') >= 0 ||
            !int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number))
            throw new FormatException("order requires a signed 32-bit integer.");
        return number.ToString(CultureInfo.InvariantCulture);
    }

    internal static string ParseTableBorderSpacing(string value)
    {
        var parsed = ParseTableBorderSpacingValue(value);
        return FormatGridNumber(parsed.Horizontal) + "px " + FormatGridNumber(parsed.Vertical) + "px";
    }

    internal static TableBorderSpacing ParseTableBorderSpacingValue(string value)
    {
        var components = SplitComponents(value);
        if (components.Count is < 1 or > 2) throw new FormatException("border-spacing requires one or two absolute lengths.");
        double horizontal = ParseAbsolutePixelLength(components[0]);
        double vertical = components.Count == 1 ? horizontal : ParseAbsolutePixelLength(components[1]);
        return new TableBorderSpacing(horizontal, vertical);

        static double ParseAbsolutePixelLength(string component)
        {
            if (CssMathExpressionParser.StartsWithFunction(component))
                throw new FormatException("border-spacing does not accept CSS math expressions.");
            double pixels = Number(component, "px");
            if (pixels < 0) throw new FormatException("border-spacing lengths must be non-negative.");
            return pixels;
        }
    }
    internal sealed class CssFontFamilyLimitException(string message) : FormatException(message);

    private static bool WouldStartIdentifier(string text, int index)
    {
        int first = ReadCodePoint(text, index, out int firstLength);
        if (first == '-')
        {
            int nextIndex = index + firstLength;
            if (nextIndex >= text.Length) return false;
            if (text[nextIndex] == '\\') return nextIndex + 1 < text.Length && !IsCssNewline(text[nextIndex + 1]);
            int next = ReadCodePoint(text, nextIndex, out _);
            return IsIdentifierStartCodePoint(next) || next == '-';
        }
        if (first == '\\') return index + 1 < text.Length && !IsCssNewline(text[index + 1]);
        return IsIdentifierStartCodePoint(first);
    }

    private static bool IsIdentifierCodePoint(int codePoint) => IsIdentifierStartCodePoint(codePoint) || codePoint == '-' || codePoint is >= '0' and <= '9';
    private static bool IsIdentifierStartCodePoint(int codePoint) => codePoint is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= 0x80;
    private static bool IsCssNewline(char c) => c is '\n' or '\r' or '\f';

    private static int ReadCodePoint(string text, int index, out int length)
    {
        char first = text[index];
        if (char.IsHighSurrogate(first) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(first, text[index + 1]);
        }
        length = 1;
        return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
    }
    internal static (string Value, StyleKeyword Keyword) NormalizeFontFamily(string value, bool hasRawComment)
    {
        if (value.Length > 512) throw new CssFontFamilyLimitException("Font family lists are limited to 512 characters.");
        if (value.Split(',').Length > 16) throw new CssFontFamilyLimitException("Font family lists are limited to 16 families.");
        if (!value.Contains('\\')) return (value, StyleKeyword.Value);
        bool inString = false;
        char activeQuote = '\0';
        bool hasUnquotedEscape = false;
        for (int at = 0; at < value.Length; at++)
        {
            char c = value[at];
            if (inString)
            {
                if (c == '\\') { at++; continue; }
                if (c == activeQuote) inString = false;
            }
            else if (c is '\'' or '"') { inString = true; activeQuote = c; }
            else if (c == '\\') hasUnquotedEscape = true;
        }
        if (hasUnquotedEscape)
        {
            if (hasRawComment) throw new FormatException("Comments are unsupported in font-family values containing unquoted escapes.");
            return DecodeEscapedFontFamilyList(value);
        }

        return (DecodeQuotedFontFamilyEscapes(value), StyleKeyword.Value);
    }

    private static (string Value, StyleKeyword Keyword) DecodeEscapedFontFamilyList(string value)
    {
        var output = new System.Text.StringBuilder(value.Length);
        var families = new List<string>();
        int start = 0;
        for (int i = 0; i <= value.Length; i++)
        {
            if (i != value.Length && value[i] != ',') continue;
            families.Add(value[start..i]);
            start = i + 1;
        }
        StyleKeyword soleKeyword = StyleKeyword.Value;
        for (int familyIndex = 0; familyIndex < families.Count; familyIndex++)
        {
            string family = families[familyIndex];
            int left = 0, right = family.Length;
            while (left < right && CssSelectedValueParser.IsCssWhitespace(family[left])) left++;
            while (right > left && CssSelectedValueParser.IsCssWhitespace(family[right - 1])) right--;
            if (familyIndex > 0) output.Append(',');
            if (left < right && family[left] is '\'' or '"')
            {
                output.Append(DecodeQuotedFontFamilyEscapes(family[left..right]));
                continue;
            }
            if (left == right) throw new FormatException("Expected a font family name.");
            int i = left;
            if (!WouldStartIdentifier(family, i)) throw new FormatException("Expected a CSS identifier at the start of an unquoted font family.");
            var name = new System.Text.StringBuilder();
            int identifierCount = 0;
            string? reservedIdentifier = null;
            bool hasGenericIdentifier = false;
            string? singleGenericIdentifier = null;
            while (i < right)
            {
                if (CssSelectedValueParser.IsCssWhitespace(family[i]))
                {
                    while (i < right && CssSelectedValueParser.IsCssWhitespace(family[i])) i++;
                    if (i == right) break;
                    if (!WouldStartIdentifier(family, i)) throw new FormatException("Expected a CSS identifier after whitespace in an unquoted font family.");
                    name.Append(' ');
                    continue;
                }
                if (!WouldStartIdentifier(family, i)) throw new FormatException("Expected a CSS identifier in an unquoted font family.");
                var identifier = new System.Text.StringBuilder();
                while (i < right)
                {
                    if (family[i] == '\\')
                    {
                        if (i + 1 >= right || IsCssNewline(family[i + 1])) throw new FormatException("Invalid CSS escape in unquoted font family.");
                        int scalar = ReadCssEscapedCodePoint(family, i + 1, out int consumed);
                        AppendFontFamilyScalar(name, identifier, scalar);
                        i += consumed + 1;
                    }
                    else
                    {
                        int scalar = ReadCodePoint(family, i, out int length);
                        if (!IsIdentifierCodePoint(scalar)) break;
                        AppendFontFamilyScalar(name, identifier, scalar);
                        i += length;
                    }
                }
                identifierCount++;
                string identifierValue = identifier.ToString().ToLowerInvariant();
                CssWideKeywordKind wideKind = ClassifyCssWideIdentifier(identifierValue);
                if (wideKind is CssWideKeywordKind.UnsupportedRevert or CssWideKeywordKind.UnsupportedRevertLayer || identifierValue == "default")
                    throw new FormatException($"Reserved or unsupported font-family keyword '{identifierValue}'.");
                if (identifierValue is "caption" or "icon" or "menu" or "message-box" or "small-caption" or "status-bar")
                    throw new FormatException($"System font keyword '{identifierValue}' is unsupported in an unquoted font family.");
                if (identifierValue is "serif" or "sans-serif" or "system-ui" or "cursive" or "fantasy" or "math" or "monospace" or "ui-serif" or "ui-sans-serif" or "ui-monospace" or "ui-rounded")
                {
                    hasGenericIdentifier = true;
                    singleGenericIdentifier = identifierValue;
                }
                if (TryGetStyleKeyword(wideKind, out _)) reservedIdentifier = identifierValue;
                if (i < right && !CssSelectedValueParser.IsCssWhitespace(family[i])) throw new FormatException("Invalid character in unquoted font family.");
            }
            string decoded = name.ToString();
            if (decoded.Any(ch => !char.IsLetterOrDigit(ch) && ch is not (' ' or '-' or '_')))
                throw new FormatException("Font families require names or quoted names separated by commas; escapes are unsupported.");
            if (reservedIdentifier is not null && (families.Count != 1 || identifierCount != 1))
                throw new FormatException($"Reserved or unsupported font-family keyword '{reservedIdentifier}' cannot appear in a font-family list.");
            if (hasGenericIdentifier && identifierCount != 1)
                throw new FormatException("Generic font-family names cannot appear as tokens in a multi-identifier family name.");
            if (reservedIdentifier is not null)
            {
                _ = TryGetStyleKeyword(ClassifyCssWideIdentifier(reservedIdentifier), out soleKeyword);
                continue;
            }
            if (singleGenericIdentifier is not null && identifierCount == 1) output.Append(singleGenericIdentifier);
            else output.Append('\"').Append(decoded).Append('\"');
        }
        string result = soleKeyword == StyleKeyword.Value ? output.ToString() : "";
        if (value.Length > 512 || result.Length > 512) throw new CssFontFamilyLimitException("Font family lists are limited to 512 characters.");
        if (families.Count > 16) throw new CssFontFamilyLimitException("Font family lists are limited to 16 families.");
        if (soleKeyword == StyleKeyword.Value && !StyleProperties.FontFamily.IsValid(result))
            throw new FormatException("Font families require names or quoted names separated by commas; escapes are unsupported.");
        return (result, soleKeyword);

        static void AppendFontFamilyScalar(System.Text.StringBuilder builder, System.Text.StringBuilder identifier, int scalar)
        {
            if (scalar == 0xFFFD || scalar > char.MaxValue || !char.IsLetterOrDigit((char)scalar) && scalar is not (' ' or '-' or '_'))
                throw new FormatException("Escaped font-family characters are outside the supported name subset.");
            builder.Append((char)scalar);
            identifier.Append((char)scalar);
        }
    }

    private static string DecodeQuotedFontFamilyEscapes(string value)
    {
        var decoded = new System.Text.StringBuilder(value.Length);
        for (int i = 0; i < value.Length;)
        {
            char c = value[i];
            if (c is not ('\'' or '"')) { decoded.Append(c); i++; continue; }
            char quote = c;
            int stringStart = i++;
            var content = new System.Text.StringBuilder();
            while (i < value.Length && value[i] != quote)
            {
                if (value[i] is '\r' or '\n' or '\f') throw new FormatException("Unescaped newline in CSS string.");
                if (value[i] != '\\') { content.Append(value[i++]); continue; }
                i++;
                if (i >= value.Length) throw new FormatException("Trailing CSS escape.");
                char escaped = value[i];
                if (escaped is '\r' or '\n' or '\f')
                {
                    if (escaped == '\r' && i + 1 < value.Length && value[i + 1] == '\n') i += 2;
                    else i++;
                    continue;
                }
                int scalar = ReadCssEscapedCodePoint(value, i, out int consumed);
                content.Append(char.ConvertFromUtf32(scalar)); i += consumed;
            }
            if (i >= value.Length) throw new FormatException("Unclosed CSS string.");
            if (content.Length > 512) throw new CssFontFamilyLimitException("Font family lists are limited to 512 characters.");
            if (content.ToString().Any(ch => !char.IsLetterOrDigit(ch) && ch is not (' ' or '-' or '_')))
                throw new FormatException("Font families require names or quoted names separated by commas; escapes are unsupported.");
            decoded.Append(value, stringStart, 1).Append(content).Append(quote);
            i++;
        }
        if (decoded.Length > 512) throw new CssFontFamilyLimitException("Font family lists are limited to 512 characters.");
        return decoded.ToString();
    }

    private static double FlexFactor(string value)
    {
        if (!TryParseCssNumber(value, out double factor) || factor < 0)
            throw new FormatException("Expected a non-negative finite flex factor.");
        return factor;
    }

    private static string ParseFontFamily(string value)
    {
        (string normalized, StyleKeyword keyword) = NormalizeFontFamily(value, hasRawComment: false);
        if (keyword != StyleKeyword.Value)
            throw new FormatException("Font-family CSS-wide keywords are handled before value parsing.");
        if (!StyleProperties.FontFamily.IsValid(normalized))
            throw new FormatException("Font families require names or quoted names separated by commas; escapes are unsupported.");
        return normalized;
    }
    private static LayoutLength ParseLength(string property, string value)
    {
        bool allowAuto = property is "width" or "height" or "min-width" or "min-height" or "flex-basis";
        bool allowNone = property is "max-width" or "max-height";
        bool allowIntrinsic = property is "width" or "min-width" or "max-width";

        value = NormalizeEscapedDimensionKeyword(property, value);
        value = NormalizeEscapedDimensionUnit(value, allowRelativeUnits: true);
        string lower = value.ToLowerInvariant();
        if (allowAuto && lower == "auto") return LayoutLength.Auto;
        if (allowNone && lower == "none") return LayoutLength.None;
        if (allowIntrinsic && lower == "min-content") return LayoutLength.MinContent;
        if (allowIntrinsic && lower == "max-content") return LayoutLength.MaxContent;
        if (CssMathExpressionParser.StartsWithFunction(value))
        {
            CssMathValue expression = new CssMathExpressionParser(value).Parse();
            if (expression.Kind == CssMathKind.Calculated && expression.Length is { } calculated)
                return calculated;
            if (expression.Value < 0d) throw new FormatException("Expected a non-negative CSS length.");
            return expression.Kind switch
            {
                CssMathKind.Pixels => LayoutLength.Pixels(expression.Value),
                CssMathKind.Em => LayoutLength.Em(expression.Value),
                CssMathKind.Rem => LayoutLength.Rem(expression.Value),
                CssMathKind.Percentage => LayoutLength.Percentage(expression.Value),
                _ => throw new FormatException("Expected a supported dimensional CSS length.")
            };
        }
        if (lower.EndsWith('%')) return LayoutLength.Percentage(ReadLiteralNumber(lower, "%"));
        if (lower.EndsWith("rem", StringComparison.Ordinal)) return LayoutLength.Rem(ReadLiteralNumber(lower, "rem"));
        if (lower.EndsWith("em", StringComparison.Ordinal)) return LayoutLength.Em(ReadLiteralNumber(lower, "em"));
        return LayoutLength.Pixels(ReadLiteralNumber(value, "px"));

        double ReadLiteralNumber(string authoredValue, string unit)
        {
            if (TryReadLiteralNumber(authoredValue, unit, positive: false, signed: false,
                    out double number, out LiteralNumberReadError error))
                return number;
            if (error == LiteralNumberReadError.ConversionOutOfRange)
                throw new FormatException($"The {unit} conversion is outside the supported numeric range.");
            throw new FormatException(
                $"Invalid value '{value}' for '{property}'. Try a non-negative CSS length such as 140px.");
        }
    }

    internal static string ParseGridTrackList(string value, bool allowRepeat = false)
    {
        return FormatGridTrackList(ParseGridTrackListValue(value, allowRepeat));
    }

    internal static GridTrackList ParseGridTrackListValue(string value, bool allowRepeat = false)
    {
        string normalized = NormalizeEscapedKeyword(value, "none");
        if (normalized.Equals("none", StringComparison.OrdinalIgnoreCase)) return GridTrackList.None;
        var tokens = CssAuthoredTokens.Create(value).Tokens;
        int firstTrack = CssAuthoredTokens.SkipWhitespace(tokens, 0, tokens.Count);
        if (firstTrack < tokens.Count && tokens[firstTrack].Kind == CssAuthoredTokenKind.Function &&
            IsTokenName(tokens[firstTrack], "repeat") && IsDynamicRepeat(tokens, firstTrack))
            return ReadDynamicRepeat(firstTrack);

        var groups = new List<(GridTrack[] Tracks, int Repetitions)>();
        bool hasRepeat = false;
        long expandedTracks = 0, expandedTokens = 0, expandedCharacters = 0;
        int index = CssAuthoredTokens.SkipWhitespace(tokens, 0, tokens.Count);
        while (index < tokens.Count)
        {
            GridTrack[] tracks;
            int repetitions = 1, trackCount = 1, tokenCount;
            if (allowRepeat && tokens[index].Kind == CssAuthoredTokenKind.Function && IsTokenName(tokens[index], "repeat"))
            {
                hasRepeat = true;
                (tracks, repetitions, trackCount, tokenCount) = ReadRepeat();
            }
            else
            {
                var (track, parsedTokenCount) = ReadGridTrack(tokens, ref index);
                tracks = [track];
                tokenCount = parsedTokenCount;
            }

            groups.Add((tracks, repetitions));
            expandedTracks += (long)trackCount * repetitions;
            // Count one separator after each copy and remove the final separator below.
            expandedTokens += (long)(tokenCount + 1) * repetitions;
            int groupCharacterCount = tracks.Sum(track => FormatGridTrack(track).Length) + tracks.Length - 1;
            expandedCharacters += (long)(groupCharacterCount + 1) * repetitions;
            SkipTrackSeparator(tokens.Count);
        }
        if (groups.Count == 0) throw new FormatException("grid-template-columns requires at least one track or none.");
        if (hasRepeat)
        {
            if (expandedTracks > BlockLayout.MaximumGridColumns)
                throw new FormatException($"Grid repeat() expands beyond the layout limit of {BlockLayout.MaximumGridColumns:N0} columns.");
            if (expandedTokens - 1 > CssAuthoredTokens.DefaultMaximumTokens)
                throw new FormatException($"Grid repeat() expands beyond {CssAuthoredTokens.DefaultMaximumTokens:N0} CSS tokens.");
            if (expandedCharacters - 1 > CssAuthoredTokens.DefaultMaximumCharacters)
                throw new FormatException($"Grid repeat() expands beyond {CssAuthoredTokens.DefaultMaximumCharacters:N0} UTF-16 characters.");
        }

        var output = new List<GridTrack>((int)expandedTracks);
        foreach (var (tracks, repetitions) in groups)
        {
            for (int i = 0; i < repetitions; i++)
                output.AddRange(tracks);
        }
        return new GridTrackList(output.ToArray());

        bool IsDynamicRepeat(IReadOnlyList<CssAuthoredToken> authoredTokens, int repeatIndex)
        {
            int close = CssAuthoredTokens.FindClose(authoredTokens, repeatIndex);
            int argument = CssAuthoredTokens.SkipWhitespace(authoredTokens, repeatIndex + 1, close);
            return argument < close && authoredTokens[argument].Kind == CssAuthoredTokenKind.Identifier &&
                (IsTokenName(authoredTokens[argument], "auto-fill") || IsTokenName(authoredTokens[argument], "auto-fit"));
        }

        GridTrackList ReadDynamicRepeat(int repeatIndex)
        {
            int close = CssAuthoredTokens.FindClose(tokens, repeatIndex);
            int cursor = CssAuthoredTokens.SkipWhitespace(tokens, repeatIndex + 1, close);
            GridRepeatKind repeatKind = IsTokenName(tokens[cursor], "auto-fill")
                ? GridRepeatKind.AutoFill
                : GridRepeatKind.AutoFit;
            cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor + 1, close);
            if (cursor >= close || tokens[cursor].Text != ",")
                throw new FormatException("Dynamic grid repeat() requires a comma after auto-fill or auto-fit.");
            cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor + 1, close);
            if (cursor >= close)
                throw new FormatException("Dynamic grid repeat() requires one minmax() track.");
            var (track, _) = ReadGridTrack(tokens, ref cursor);
            if (track.Kind != GridTrackKind.MinMaxFraction || track.MinimumPixels <= 0)
                throw new FormatException("Dynamic grid repeat() requires one minmax() track with a positive pixel minimum.");
            cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor, close);
            if (cursor != close)
                throw new FormatException("Dynamic grid repeat() accepts exactly one minmax() track.");
            int afterRepeat = CssAuthoredTokens.SkipWhitespace(tokens, close + 1, tokens.Count);
            if (afterRepeat != tokens.Count)
                throw new FormatException("Dynamic grid repeat() must be the only grid track definition.");
            return repeatKind == GridRepeatKind.AutoFill
                ? GridTrackList.AutoFill(track.MinimumPixels, track.Value)
                : GridTrackList.AutoFit(track.MinimumPixels, track.Value);
        }

        (GridTrack[] Tracks, int Repetitions, int TrackCount, int TokenCount) ReadRepeat()
        {
            int close = CssAuthoredTokens.FindClose(tokens, index);
            index = CssAuthoredTokens.SkipWhitespace(tokens, index + 1, close);
            if (index >= close || tokens[index].Kind != CssAuthoredTokenKind.Number ||
                !int.TryParse(tokens[index].Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int count) || count <= 0)
                throw new FormatException("Grid repeat() requires a positive integer count.");
            index = CssAuthoredTokens.SkipWhitespace(tokens, index + 1, close);
            if (index >= close || tokens[index].Text != ",")
                throw new FormatException("Grid repeat() requires a comma after the count.");
            index = CssAuthoredTokens.SkipWhitespace(tokens, index + 1, close);
            if (index == close) throw new FormatException("Grid repeat() requires at least one track after the comma.");

            var tracks = new List<GridTrack>();
            int canonicalTokens = 0;
            while (index < close)
            {
                var (track, tokenCount) = ReadGridTrack(tokens, ref index);
                tracks.Add(track);
                canonicalTokens += tokenCount;
                SkipTrackSeparator(close);
            }
            index = close + 1;
            return (tracks.ToArray(), count, tracks.Count, canonicalTokens + tracks.Count - 1);
        }

        void SkipTrackSeparator(int end)
        {
            int next = CssAuthoredTokens.SkipWhitespace(tokens, index, end);
            if (next < end && next == index)
                throw new FormatException("Grid tracks must be separated by CSS whitespace.");
            index = next;
        }
    }

    internal static string FormatGridTrackList(GridTrackList tracks)
    {
        if (tracks.Count == 0) return "none";
        if (tracks.RepeatKind == GridRepeatKind.AutoFill)
            return "repeat(auto-fill," + FormatGridTrack(tracks[0]) + ")";
        if (tracks.RepeatKind == GridRepeatKind.AutoFit)
            return "repeat(auto-fit," + FormatGridTrack(tracks[0]) + ")";
        return string.Join(" ", tracks.Select(FormatGridTrack));
    }

    private static string FormatGridTrack(GridTrack track) => track.Kind switch
    {
        GridTrackKind.Pixels => FormatGridNumber(track.Value) + "px",
        GridTrackKind.ZeroMinFraction => "minmax(0," + FormatGridNumber(track.Value) + "fr)",
        GridTrackKind.Fraction => FormatGridNumber(track.Value) + "fr",
        GridTrackKind.MinMaxFraction => "minmax(" + FormatGridNumber(track.MinimumPixels) + "px," + FormatGridNumber(track.Value) + "fr)",
        GridTrackKind.MaxContent => "max-content",
        GridTrackKind.MinContent => "min-content",
        GridTrackKind.Auto => "auto",
        _ => throw new ArgumentOutOfRangeException(nameof(track))
    };

    private static CompiledValue ParseClipPath(string value)
    {
        _ = ClipShape.ParseCss(value);
        return CompiledValue.From(value.Trim());
    }

    private static (GridTrack Track, int TokenCount) ReadGridTrack(IReadOnlyList<CssAuthoredToken> tokens, ref int index)
    {
        var token = tokens[index++];
        if (token.Kind == CssAuthoredTokenKind.Dimension && TryGridDimension(token.Text, "px", out double pixels))
            return (GridTrack.Pixels(pixels), 1);
        if (token.Kind == CssAuthoredTokenKind.Dimension && TryGridDimension(token.Text, "fr", out double fraction))
            return (GridTrack.Fraction(fraction), 1);
        if (token.Kind == CssAuthoredTokenKind.Number && TryParseCssNumber(token.Text, out double zero) && zero == 0)
            return (GridTrack.Pixels(0), 1);
        if (token.Kind == CssAuthoredTokenKind.Identifier)
        {
            if (IsTokenName(token, "max-content")) return (GridTrack.MaxContent, 1);
            if (IsTokenName(token, "min-content")) return (GridTrack.MinContent, 1);
            if (IsTokenName(token, "auto")) return (GridTrack.Auto, 1);
        }
        if (token.Kind != CssAuthoredTokenKind.Function || !IsTokenName(token, "minmax"))
            throw new FormatException("Grid columns require whitespace-separated px, fr, content-sized, or minmax(Npx,Nfr) tracks.");

        int close = CssAuthoredTokens.FindClose(tokens, index - 1);
        int cursor = CssAuthoredTokens.SkipWhitespace(tokens, index, close);
        double minimumPixels;
        if (cursor < close && tokens[cursor].Kind == CssAuthoredTokenKind.Number &&
            TryParseCssNumber(tokens[cursor].Text, out double minimumNumber) && minimumNumber == 0)
        {
            minimumPixels = 0;
        }
        else if (cursor < close && tokens[cursor].Kind == CssAuthoredTokenKind.Dimension &&
            TryGridDimension(tokens[cursor].Text, "px", out double minimum))
        {
            minimumPixels = minimum;
        }
        else
        {
            throw new FormatException("Grid minmax tracks require a non-negative pixel minimum.");
        }
        cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor + 1, close);
        if (cursor >= close || tokens[cursor].Text != ",") throw new FormatException("Grid minmax tracks require a comma after the minimum.");
        cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor + 1, close);
        if (cursor >= close || tokens[cursor].Kind != CssAuthoredTokenKind.Dimension ||
            !TryGridDimension(tokens[cursor].Text, "fr", out double factor))
            throw new FormatException("Grid minmax tracks accept only a non-negative fr maximum.");
        cursor = CssAuthoredTokens.SkipWhitespace(tokens, cursor + 1, close);
        if (cursor != close) throw new FormatException("Grid minmax tracks accept exactly minmax(Npx,Nfr).");
        index = close + 1;
        return (GridTrack.MinMaxFraction(minimumPixels, factor), 5);
    }

    internal static string ParseGridPlacement(string value, bool allowSpan)
    {
        string normalized = NormalizeEscapedKeyword(value, "auto");
        if (normalized.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        var tokens = CssAuthoredTokens.Create(value, 16, 128).Tokens;
        int index = CssAuthoredTokens.SkipWhitespace(tokens, 0, tokens.Count);
        bool span = index < tokens.Count && tokens[index].Kind == CssAuthoredTokenKind.Identifier && IsTokenName(tokens[index], "span");
        if (span != allowSpan) throw new FormatException(allowSpan
            ? "grid-column-end accepts auto or span followed by a positive integer."
            : "grid-column-start accepts auto or a positive integer line.");
        if (span) index++;
        index = CssAuthoredTokens.SkipWhitespace(tokens, index, tokens.Count);
        if (index >= tokens.Count || tokens[index].Kind != CssAuthoredTokenKind.Number ||
            !int.TryParse(tokens[index].Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) || number <= 0)
            throw new FormatException("Grid column placement requires a positive CSS integer without a fraction or exponent.");
        index = CssAuthoredTokens.SkipWhitespace(tokens, index + 1, tokens.Count);
        if (index != tokens.Count) throw new FormatException("Grid column placement contains unsupported extra tokens.");
        return span ? "span " + number.ToString(CultureInfo.InvariantCulture) : number.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryGridDimension(string value, string unit, out double number)
    {
        number = 0;
        if (!TryReadCssNumberPrefix(value, 0, out int numberEnd, out _) || numberEnd == value.Length ||
            !TryReadCssValueIdentifier(value, numberEnd, out int unitEnd, out string decoded) || unitEnd != value.Length ||
            !decoded.Equals(unit, StringComparison.OrdinalIgnoreCase)) return false;

        string normalized = value[..numberEnd] + unit;
        number = Number(normalized, unit, positive: false);
        return number >= 0;
    }

    private static string FormatGridNumber(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    internal static FontWeight ParseFontWeight(string value)
    {
        string trimmed = TrimCssWhitespace(value);
        string lower = trimmed.ToLowerInvariant();
        if (lower == "normal") return FontWeight.Normal;
        if (lower == "bold") return FontWeight.Bold;

        if (!TryParseCssNumber(trimmed, out double weight) || weight is < 1 or > 1000)
            throw new FormatException($"Unsupported or invalid CSS value '{trimmed}' for 'font-weight'.");

        return new FontWeight(weight);
    }

    internal static LineHeight ParseLineHeightValue(string value)
    {
        string normalized = NormalizeEscapedDimensionUnit(value.Trim(), allowRelativeUnits: false);
        normalized = NormalizeEscapedKeyword(normalized, "normal");
        if (normalized.Equals("normal", StringComparison.OrdinalIgnoreCase)) return LineHeight.Normal;

        bool pixels = normalized.EndsWith("px", StringComparison.OrdinalIgnoreCase);
        string numeric = pixels ? normalized[..^2] : normalized;
        if (!TryParseCssNumber(numeric, out double number) || number < 0)
            throw new FormatException("Line height must be normal, a non-negative number, or a non-negative px value.");

        return pixels ? LineHeight.Pixels(number) : LineHeight.Multiplier(number);
    }

    internal static double? ParseLetterSpacingValue(string value)
    {
        string normalized = NormalizeEscapedDimensionUnit(value.Trim(), allowRelativeUnits: false);
        normalized = NormalizeEscapedKeyword(normalized, "normal");
        if (normalized.Equals("normal", StringComparison.OrdinalIgnoreCase)) return null;

        bool pixels = normalized.EndsWith("px", StringComparison.OrdinalIgnoreCase);
        string numeric = pixels ? normalized[..^2] : normalized;
        if (!TryParseCssNumber(numeric, out double number) || (!pixels && number != 0))
            throw new FormatException("Letter spacing must be normal or a signed px value; only zero may omit px.");

        return number == 0 ? 0 : number;
    }

    internal static string FormatLetterSpacing(double? value) => value is null
        ? "normal" : (value.Value == 0 ? 0 : value.Value).ToString("R", CultureInfo.InvariantCulture) + "px";

    private static bool IsTokenName(CssAuthoredToken token, string name) =>
        string.Equals(token.Decoded ?? token.Text.TrimEnd('('), name, StringComparison.OrdinalIgnoreCase);
    internal static LayoutInset ParseInsetValue(string value)
    {
        if (CssMathExpressionParser.StartsWithFunction(value))
        {
            CssMathValue expression = ParseMathExpression(value);
            return expression.Kind switch
            {
                CssMathKind.Scalar when expression.Value == 0 => LayoutInset.Pixels(0),
                CssMathKind.Pixels => LayoutInset.Pixels(expression.Value),
                CssMathKind.Percentage => LayoutInset.Percentage(expression.Value),
                CssMathKind.Em => LayoutInset.Em(expression.Value),
                CssMathKind.Rem => LayoutInset.Rem(expression.Value),
                _ => throw new FormatException("Inset math must resolve to one supported length unit.")
            };
        }

        value = NormalizeEscapedDimensionUnit(value, allowRelativeUnits: true);
        string lower = value.ToLowerInvariant();
        lower = NormalizeEscapedKeyword(lower, "auto");
        if (lower == "auto") return LayoutInset.Auto;
        if (lower.EndsWith('%')) return LayoutInset.Percentage(Number(lower, "%", signed: true));
        if (lower.EndsWith("rem", StringComparison.Ordinal)) return LayoutInset.Rem(Number(lower, "rem", signed: true));
        if (lower.EndsWith("em", StringComparison.Ordinal)) return LayoutInset.Em(Number(lower, "em", signed: true));
        if (!lower.EndsWith("px", StringComparison.Ordinal) && !(TryParseCssNumber(lower, out double zero) && zero == 0))
            throw new FormatException("Insets accept only px, em, rem, percentages, or unitless zero.");
        return LayoutInset.Pixels(Number(value, "px", signed: true));
    }

    private static string ParseInsetLiteral(string value)
    {
        _ = ParseInsetValue(value);
        return NormalizeEscapedDimensionUnit(value, allowRelativeUnits: true).ToLowerInvariant();
    }

    private static string NormalizeEscapedKeyword(string value, params string[] keywords)
    {
        if (!value.Contains('\\') || !TryReadCssValueIdentifier(value, 0, out int end, out string decoded) || end != value.Length) return value;
        foreach (string keyword in keywords)
            if (decoded.Equals(keyword, StringComparison.OrdinalIgnoreCase)) return keyword;
        return value;
    }

    internal static bool StartsWithMathFunction(string value) => CssMathExpressionParser.StartsWithFunction(value);

    internal static CssMathValue ParseMathExpression(string value, CssMathMode mode = CssMathMode.Length) => new CssMathExpressionParser(value, mode).Parse();

    internal enum CssMathKind { Scalar, Pixels, Em, Rem, Percentage, Angle, Calculated }
    internal enum CssMathMode { Length, ColourComponent, Hue }
    internal readonly record struct CssMathValue(CssMathKind Kind, double Value, LayoutLength? Length = null);

    private sealed class CssMathExpressionParser(string text, CssMathMode mode = CssMathMode.Length)
    {
        private const int MaximumDepth = 32;
        private const int MaximumNodes = 256;
        private int position, depth, nodes;

        internal static bool StartsWithFunction(string value) =>
            TryReadCssValueIdentifier(value, 0, out int end, out string name) &&
            end < value.Length && value[end] == '(' && IsFunctionName(name);

        private static bool IsFunctionName(string name) =>
            EqualsAsciiIgnoreCase(name, "calc") ||
            EqualsAsciiIgnoreCase(name, "min") ||
            EqualsAsciiIgnoreCase(name, "max") ||
            EqualsAsciiIgnoreCase(name, "clamp");

        internal CssMathValue Parse()
        {
            CssMathValue result = ParseFunction();
            SkipWhitespace();
            if (position != text.Length) throw InvalidExpression();
            return result;
        }

        private CssMathValue ParseSum()
        {
            CssMathValue left = ParseProduct();
            while (true)
            {
                int beforeWhitespace = position;
                SkipWhitespace();
                if (position >= text.Length || text[position] is not ('+' or '-'))
                {
                    position = beforeWhitespace;
                    return left;
                }
                if (position == beforeWhitespace) throw InvalidExpression();
                char operation = text[position++];
                int afterOperator = position;
                SkipWhitespace();
                if (position == afterOperator) throw InvalidExpression();
                CountNode();
                CssMathValue right = ParseProduct();
                left = Add(left, right, operation == '-');
            }
        }

        private CssMathValue ParseProduct()
        {
            CssMathValue left = ParsePrimary();
            while (true)
            {
                int beforeWhitespace = position;
                SkipWhitespace();
                if (position >= text.Length || text[position] is not ('*' or '/'))
                {
                    position = beforeWhitespace;
                    return left;
                }
                char operation = text[position++];
                SkipWhitespace();
                CountNode();
                CssMathValue right = ParsePrimary();
                left = operation == '*' ? Multiply(left, right) : Divide(left, right);
            }
        }

        private CssMathValue ParsePrimary()
        {
            SkipWhitespace();
            if (position >= text.Length) throw InvalidExpression();
            if (text[position] == '(')
            {
                EnterLevel();
                position++;
                CssMathValue grouped = ParseSum();
                SkipWhitespace();
                Require(')');
                position++;
                depth--;
                return grouped;
            }
            if (char.IsAsciiLetter(text[position]) || text[position] == '\\') return ParseFunction();
            if (!(char.IsAsciiDigit(text[position]) || text[position] is '.' or '+' or '-')) throw InvalidExpression();

            EnsureNodeAvailable();
            if (!TryReadCssNumberPrefix(text, position, out int numberEnd, out _) ||
                !TryParseCssNumber(text[position..numberEnd], out double number))
                throw InvalidExpression();

            int unitEnd = numberEnd;
            string unit = string.Empty;
            bool literalPercentageSuffix = false;
            if (numberEnd < text.Length && text[numberEnd] == '%')
            {
                unitEnd++;
                unit = "%";
                literalPercentageSuffix = true;
            }
            else if (TryReadCssValueIdentifier(text, numberEnd, out int identifierEnd, out string decodedUnit))
            {
                unitEnd = identifierEnd;
                unit = decodedUnit;
            }
            if (unit.Any(c => c > 0x7F)) throw InvalidExpression();
            double literalValue = number;
            CssMathKind kind;
            if (unit.Length == 0) kind = CssMathKind.Scalar;
            else if (literalPercentageSuffix) kind = CssMathKind.Percentage;
            else if (EqualsAsciiIgnoreCase(unit, "em")) kind = CssMathKind.Em;
            else if (EqualsAsciiIgnoreCase(unit, "rem")) kind = CssMathKind.Rem;
            else if (mode == CssMathMode.Hue && TryHueAngleScale(unit, out double angleScale))
            {
                literalValue = number * angleScale;
                if (!double.IsFinite(literalValue)) throw InvalidExpression();
                kind = CssMathKind.Angle;
            }
            else
            {
                double scale = AbsoluteLengthScale(unit);
                if (scale == 0d) throw InvalidExpression();
                literalValue = number * scale;
                if (!double.IsFinite(literalValue)) throw InvalidExpression();
                kind = CssMathKind.Pixels;
            }
            if ((mode == CssMathMode.ColourComponent && kind is not (CssMathKind.Scalar or CssMathKind.Percentage)) ||
                (mode == CssMathMode.Hue && kind is not (CssMathKind.Scalar or CssMathKind.Angle)))
                throw InvalidExpression();
            CountNode();
            position = unitEnd;
            return new(kind, literalValue);
        }

        private CssMathValue ParseFunction()
        {
            if (!TryReadCssValueIdentifier(text, position, out int nameEnd, out string decodedName) ||
                nameEnd >= text.Length || text[nameEnd] != '(' || !IsFunctionName(decodedName))
                throw InvalidExpression();
            position = nameEnd;
            string name = decodedName.ToLowerInvariant();

            CountNode();
            EnterLevel();
            position++;
            SkipWhitespace();
            if (name == "calc")
            {
                CssMathValue expression = ParseSum();
                SkipWhitespace();
                Require(')');
                position++;
                depth--;
                return expression;
            }

            var arguments = new List<CssMathValue>();
            arguments.Add(ParseSum());
            SkipWhitespace();
            while (position < text.Length && text[position] == ',')
            {
                position++;
                SkipWhitespace();
                arguments.Add(ParseSum());
                SkipWhitespace();
            }
            Require(')');
            position++;
            depth--;

            if ((name == "clamp" && arguments.Count != 3) || arguments.Count == 0)
                throw InvalidExpression();
            CssMathValue first = arguments[0];
            bool hasDifferentKinds = arguments.Any(argument => argument.Kind != first.Kind);
            bool hasCalculatedOperand = arguments.Any(argument => argument.Kind == CssMathKind.Calculated);
            if (mode == CssMathMode.Length && (hasDifferentKinds || hasCalculatedOperand))
            {
                if (arguments.Any(argument => argument.Kind is CssMathKind.Scalar or CssMathKind.Angle))
                    throw InvalidExpression();
                LayoutLength[] lengths = arguments.Select(ToLength).ToArray();
                LayoutLength calculated = name switch
                {
                    "min" => LayoutLength.Minimum(lengths),
                    "max" => LayoutLength.Maximum(lengths),
                    _ => LayoutLength.CalculatedValue(LayoutLengthOperation.Clamp, lengths)
                };
                return FromLength(calculated);
            }
            if (hasDifferentKinds || hasCalculatedOperand) throw InvalidExpression();
            if (name == "clamp")
                return FiniteResult(first.Kind, Math.Max(arguments[0].Value, Math.Min(arguments[1].Value, arguments[2].Value)));

            double selected = first.Value;
            for (int i = 1; i < arguments.Count; i++)
                selected = name == "min" ? Math.Min(selected, arguments[i].Value) : Math.Max(selected, arguments[i].Value);
            return FiniteResult(first.Kind, selected);
        }

        private CssMathValue Add(CssMathValue left, CssMathValue right, bool subtract)
        {
            if (mode == CssMathMode.Length && left.Kind is not (CssMathKind.Scalar or CssMathKind.Angle) &&
                right.Kind is not (CssMathKind.Scalar or CssMathKind.Angle) &&
                (left.Kind == CssMathKind.Calculated || right.Kind == CssMathKind.Calculated || left.Kind != right.Kind))
                return FromLength(LayoutLength.Add(ToLength(left), ToLength(right), subtract));
            if (left.Kind != right.Kind) throw InvalidExpression();
            double value = subtract ? left.Value - right.Value : left.Value + right.Value;
            return FiniteResult(left.Kind, value);
        }

        private CssMathValue Multiply(CssMathValue left, CssMathValue right)
        {
            if (left.Kind != CssMathKind.Scalar && right.Kind != CssMathKind.Scalar) throw InvalidExpression();
            if (mode == CssMathMode.Length && (left.Kind == CssMathKind.Calculated || right.Kind == CssMathKind.Calculated))
            {
                CssMathValue calculated = left.Kind == CssMathKind.Calculated ? left : right;
                CssMathValue scalar = left.Kind == CssMathKind.Scalar ? left : right;
                return FromLength(LayoutLength.Scale(ToLength(calculated), scalar.Value));
            }
            double value = left.Value * right.Value;
            CssMathKind resultKind = left.Kind == CssMathKind.Scalar ? right.Kind : left.Kind;
            return FiniteResult(resultKind, value);
        }

        private CssMathValue Divide(CssMathValue left, CssMathValue right)
        {
            if (right.Kind != CssMathKind.Scalar || right.Value == 0d) throw InvalidExpression();
            if (mode == CssMathMode.Length && left.Kind == CssMathKind.Calculated)
                return FromLength(LayoutLength.Scale(ToLength(left), 1d / right.Value));
            return FiniteResult(left.Kind, left.Value / right.Value);
        }

        private static LayoutLength ToLength(CssMathValue value) => value.Length ?? value.Kind switch
        {
            CssMathKind.Pixels => NumericLength(LayoutLengthKind.Pixels, value.Value),
            CssMathKind.Percentage => NumericLength(LayoutLengthKind.Percentage, value.Value),
            CssMathKind.Em => NumericLength(LayoutLengthKind.Em, value.Value),
            CssMathKind.Rem => NumericLength(LayoutLengthKind.Rem, value.Value),
            _ => throw InvalidExpression()
        };

        private static LayoutLength NumericLength(LayoutLengthKind kind, double value)
        {
            if (value < 0) return LayoutLength.SignedTerm(kind, value);
            return kind switch
            {
                LayoutLengthKind.Pixels => LayoutLength.Pixels(value),
                LayoutLengthKind.Percentage => LayoutLength.Percentage(value),
                LayoutLengthKind.Em => LayoutLength.Em(value),
                LayoutLengthKind.Rem => LayoutLength.Rem(value),
                _ => throw InvalidExpression()
            };
        }

        private static CssMathValue FromLength(LayoutLength value)
        {
            if (value.TryGetSingleLinearTerm(out LayoutLengthKind termKind, out double termValue))
                return FromTerm(termKind, termValue);

            return value.Kind switch
            {
                LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem =>
                    FromTerm(value.Kind, value.Value),
                LayoutLengthKind.Calculated => new(CssMathKind.Calculated, 0, value),
                _ => throw InvalidExpression()
            };
        }

        private static CssMathValue FromTerm(LayoutLengthKind kind, double value) => kind switch
        {
            LayoutLengthKind.Pixels => new(CssMathKind.Pixels, value),
            LayoutLengthKind.Percentage => new(CssMathKind.Percentage, value),
            LayoutLengthKind.Em => new(CssMathKind.Em, value),
            LayoutLengthKind.Rem => new(CssMathKind.Rem, value),
            _ => throw InvalidExpression()
        };

        private static CssMathValue FiniteResult(CssMathKind kind, double value) =>
            double.IsFinite(value) ? new(kind, value) : throw InvalidExpression();

        private void CountNode()
        {
            EnsureNodeAvailable();
            nodes++;
        }

        private void EnsureNodeAvailable()
        {
            if (nodes >= MaximumNodes) throw new CssMathLimitException("CSS math expression exceeds 256 nodes.");
        }

        private void EnterLevel()
        {
            if (depth >= MaximumDepth) throw new CssMathLimitException("CSS math expression exceeds 32 nested function or parenthesis levels.");
            depth++;
        }

        private void SkipWhitespace()
        {
            while (position < text.Length && IsCssWhitespace(text[position])) position++;
        }

        private void Require(char expected)
        {
            if (position >= text.Length || text[position] != expected) throw InvalidExpression();
        }

        private static FormatException InvalidExpression() => new("Expected a supported finite CSS math expression.");
    }

        static int ReadCssEscapedCodePoint(string text, int index, out int consumed)
        {
            int start = index;
            static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            static int Hex(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c - 'A' + 10;
            if (IsHex(text[index]))
            {
                int codePoint = 0, digits = 0;
                while (index < text.Length && digits < 6 && IsHex(text[index]))
                {
                    codePoint = codePoint * 16 + Hex(text[index++]); digits++;
                }
                if (index < text.Length && text[index] is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    char terminator = text[index++];
                    if (terminator == '\r' && index < text.Length && text[index] == '\n') index++;
                }
                consumed = index - start;
                return codePoint == 0 || codePoint is >= 0xD800 and <= 0xDFFF || codePoint > 0x10FFFF ? 0xFFFD : codePoint;
            }
            char first = text[index];
            if (char.IsHighSurrogate(first) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                consumed = 2;
                return char.ConvertToUtf32(first, text[index + 1]);
            }
            consumed = 1;
            return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
        }


        private static bool TryReadCssValueIdentifier(string text, int start, out int end, out string decoded)
        {
            end = start;
            decoded = string.Empty;
            if ((uint)start >= (uint)text.Length) return false;

            static bool IsNameStart(int codePoint) => codePoint is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= 0x80;
            static bool IsName(int codePoint) => IsNameStart(codePoint) || codePoint is '-' or >= '0' and <= '9';
            static bool IsValidEscape(string source, int index) => index + 1 < source.Length && source[index + 1] is not ('\r' or '\n' or '\f');
            static int ReadRawCodePoint(string source, int index, out int length)
            {
                char first = source[index];
                if (char.IsHighSurrogate(first) && index + 1 < source.Length && char.IsLowSurrogate(source[index + 1]))
                {
                    length = 2;
                    return char.ConvertToUtf32(first, source[index + 1]);
                }
                length = 1;
                return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
            }

            bool startsWithEscape = text[start] == '\\' && IsValidEscape(text, start);
            int firstCodePoint = startsWithEscape ? 0 : ReadRawCodePoint(text, start, out _);
            bool startsIdentifier = startsWithEscape || IsNameStart(firstCodePoint);
            if (firstCodePoint == '-')
            {
                int next = start + 1;
                if (next < text.Length)
                {
                    if (text[next] == '\\') startsIdentifier = IsValidEscape(text, next);
                    else
                    {
                        int nextCodePoint = ReadRawCodePoint(text, next, out _);
                        startsIdentifier = nextCodePoint == '-' || IsNameStart(nextCodePoint);
                    }
                }
                else startsIdentifier = false;
            }
            if (!startsIdentifier) return false;

            var result = new System.Text.StringBuilder();
            int i = start;
            while (i < text.Length)
            {
                if (text[i] == '\\')
                {
                    if (!IsValidEscape(text, i)) break;
                    int codePoint = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    result.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed + 1;
                }
                else
                {
                    int codePoint = ReadRawCodePoint(text, i, out int consumed);
                    if (!IsName(codePoint)) break;
                    result.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed;
                }
            }
            end = i;
            decoded = result.ToString();
            return i > start;
        }


        private static bool EqualsAsciiIgnoreCase(string value, string keyword)
        {
            if (value.Length != keyword.Length) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c is >= 'A' and <= 'Z') c = (char)(c + ('a' - 'A'));
                if (c != keyword[i]) return false;
            }
            return true;
        }


        internal static bool TryNamedColour(string value, out RgbColor colour)
        {
            foreach (char c in value)
                if (c is not (>= 'A' and <= 'Z') and not (>= 'a' and <= 'z')) { colour = default; return false; }
            RgbColor? found = value.ToLowerInvariant() switch
            {
                "aliceblue" => new(240, 248, 255),
                "antiquewhite" => new(250, 235, 215),
                "aqua" => new(0, 255, 255),
                "aquamarine" => new(127, 255, 212),
                "azure" => new(240, 255, 255),
                "beige" => new(245, 245, 220),
                "bisque" => new(255, 228, 196),
                "black" => new(0, 0, 0),
                "blanchedalmond" => new(255, 235, 205),
                "blue" => new(0, 0, 255),
                "blueviolet" => new(138, 43, 226),
                "brown" => new(165, 42, 42),
                "burlywood" => new(222, 184, 135),
                "cadetblue" => new(95, 158, 160),
                "chartreuse" => new(127, 255, 0),
                "chocolate" => new(210, 105, 30),
                "coral" => new(255, 127, 80),
                "cornflowerblue" => new(100, 149, 237),
                "cornsilk" => new(255, 248, 220),
                "crimson" => new(220, 20, 60),
                "cyan" => new(0, 255, 255),
                "darkblue" => new(0, 0, 139),
                "darkcyan" => new(0, 139, 139),
                "darkgoldenrod" => new(184, 134, 11),
                "darkgray" => new(169, 169, 169),
                "darkgreen" => new(0, 100, 0),
                "darkgrey" => new(169, 169, 169),
                "darkkhaki" => new(189, 183, 107),
                "darkmagenta" => new(139, 0, 139),
                "darkolivegreen" => new(85, 107, 47),
                "darkorange" => new(255, 140, 0),
                "darkorchid" => new(153, 50, 204),
                "darkred" => new(139, 0, 0),
                "darksalmon" => new(233, 150, 122),
                "darkseagreen" => new(143, 188, 143),
                "darkslateblue" => new(72, 61, 139),
                "darkslategray" => new(47, 79, 79),
                "darkslategrey" => new(47, 79, 79),
                "darkturquoise" => new(0, 206, 209),
                "darkviolet" => new(148, 0, 211),
                "deeppink" => new(255, 20, 147),
                "deepskyblue" => new(0, 191, 255),
                "dimgray" => new(105, 105, 105),
                "dimgrey" => new(105, 105, 105),
                "dodgerblue" => new(30, 144, 255),
                "firebrick" => new(178, 34, 34),
                "floralwhite" => new(255, 250, 240),
                "forestgreen" => new(34, 139, 34),
                "fuchsia" => new(255, 0, 255),
                "gainsboro" => new(220, 220, 220),
                "ghostwhite" => new(248, 248, 255),
                "gold" => new(255, 215, 0),
                "goldenrod" => new(218, 165, 32),
                "gray" => new(128, 128, 128),
                "green" => new(0, 128, 0),
                "greenyellow" => new(173, 255, 47),
                "grey" => new(128, 128, 128),
                "honeydew" => new(240, 255, 240),
                "hotpink" => new(255, 105, 180),
                "indianred" => new(205, 92, 92),
                "indigo" => new(75, 0, 130),
                "ivory" => new(255, 255, 240),
                "khaki" => new(240, 230, 140),
                "lavender" => new(230, 230, 250),
                "lavenderblush" => new(255, 240, 245),
                "lawngreen" => new(124, 252, 0),
                "lemonchiffon" => new(255, 250, 205),
                "lightblue" => new(173, 216, 230),
                "lightcoral" => new(240, 128, 128),
                "lightcyan" => new(224, 255, 255),
                "lightgoldenrodyellow" => new(250, 250, 210),
                "lightgray" => new(211, 211, 211),
                "lightgreen" => new(144, 238, 144),
                "lightgrey" => new(211, 211, 211),
                "lightpink" => new(255, 182, 193),
                "lightsalmon" => new(255, 160, 122),
                "lightseagreen" => new(32, 178, 170),
                "lightskyblue" => new(135, 206, 250),
                "lightslategray" => new(119, 136, 153),
                "lightslategrey" => new(119, 136, 153),
                "lightsteelblue" => new(176, 196, 222),
                "lightyellow" => new(255, 255, 224),
                "lime" => new(0, 255, 0),
                "limegreen" => new(50, 205, 50),
                "linen" => new(250, 240, 230),
                "magenta" => new(255, 0, 255),
                "maroon" => new(128, 0, 0),
                "mediumaquamarine" => new(102, 205, 170),
                "mediumblue" => new(0, 0, 205),
                "mediumorchid" => new(186, 85, 211),
                "mediumpurple" => new(147, 112, 219),
                "mediumseagreen" => new(60, 179, 113),
                "mediumslateblue" => new(123, 104, 238),
                "mediumspringgreen" => new(0, 250, 154),
                "mediumturquoise" => new(72, 209, 204),
                "mediumvioletred" => new(199, 21, 133),
                "midnightblue" => new(25, 25, 112),
                "mintcream" => new(245, 255, 250),
                "mistyrose" => new(255, 228, 225),
                "moccasin" => new(255, 228, 181),
                "navajowhite" => new(255, 222, 173),
                "navy" => new(0, 0, 128),
                "oldlace" => new(253, 245, 230),
                "olive" => new(128, 128, 0),
                "olivedrab" => new(107, 142, 35),
                "orange" => new(255, 165, 0),
                "orangered" => new(255, 69, 0),
                "orchid" => new(218, 112, 214),
                "palegoldenrod" => new(238, 232, 170),
                "palegreen" => new(152, 251, 152),
                "paleturquoise" => new(175, 238, 238),
                "palevioletred" => new(219, 112, 147),
                "papayawhip" => new(255, 239, 213),
                "peachpuff" => new(255, 218, 185),
                "peru" => new(205, 133, 63),
                "pink" => new(255, 192, 203),
                "plum" => new(221, 160, 221),
                "powderblue" => new(176, 224, 230),
                "purple" => new(128, 0, 128),
                "rebeccapurple" => new(102, 51, 153),
                "red" => new(255, 0, 0),
                "rosybrown" => new(188, 143, 143),
                "royalblue" => new(65, 105, 225),
                "saddlebrown" => new(139, 69, 19),
                "salmon" => new(250, 128, 114),
                "sandybrown" => new(244, 164, 96),
                "seagreen" => new(46, 139, 87),
                "seashell" => new(255, 245, 238),
                "sienna" => new(160, 82, 45),
                "silver" => new(192, 192, 192),
                "skyblue" => new(135, 206, 235),
                "slateblue" => new(106, 90, 205),
                "slategray" => new(112, 128, 144),
                "slategrey" => new(112, 128, 144),
                "snow" => new(255, 250, 250),
                "springgreen" => new(0, 255, 127),
                "steelblue" => new(70, 130, 180),
                "tan" => new(210, 180, 140),
                "teal" => new(0, 128, 128),
                "thistle" => new(216, 191, 216),
                "tomato" => new(255, 99, 71),
                "turquoise" => new(64, 224, 208),
                "violet" => new(238, 130, 238),
                "wheat" => new(245, 222, 179),
                "white" => new(255, 255, 255),
                "whitesmoke" => new(245, 245, 245),
                "yellow" => new(255, 255, 0),
                "yellowgreen" => new(154, 205, 50),
                _ => null
            };
            colour = found.GetValueOrDefault();
            return found.HasValue;
        }
        internal static RgbaColor? ParseSolidColour(string value)
        {
            value = NormalizeColourFunctionName(value);
            if (value.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return new RgbaColor(0, 0, 0, 0);
            if (value.Length == 5 && value[0] == '#')
            {
                static int Nibble(char digit) => digit is >= '0' and <= '9' ? digit - '0' : digit is >= 'a' and <= 'f' ? digit - 'a' + 10 : digit is >= 'A' and <= 'F' ? digit - 'A' + 10 : throw new FormatException("RGBA colours must use hexadecimal digits.");
                return new RgbaColor((byte)(Nibble(value[1]) * 17), (byte)(Nibble(value[2]) * 17),
                    (byte)(Nibble(value[3]) * 17), (byte)(Nibble(value[4]) * 17));
            }
            if (value.Length == 9 && value[0] == '#')
            {
                try
                {
                    return new RgbaColor(byte.Parse(value.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
                        byte.Parse(value.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
                        byte.Parse(value.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
                        byte.Parse(value.AsSpan(7, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                }
                catch (FormatException) { throw new FormatException("RGBA colours must use hexadecimal digits."); }
            }
            if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
            {
                if (IsModernRgbFunction(value))
                    return ParseModernRgbFunction(value, allowAlpha: true);
                if (value.Length < 7 || value[^1] != ')') throw new FormatException("background-color rgba() requires exactly four comma-separated components.");
                string[] components = SplitColourComponents(value[5..^1], ',');
                if (components.Length != 4) throw new FormatException("background-color rgba() requires exactly four comma-separated components.");
                string alpha = TrimCssWhitespace(components[3]);
                CssMathValue[] channelValues = ParseRgbComponents(components[..3], "rgba() channels");
                CssMathValue alphaValue = ParseColourComponent(alpha, "rgba() alpha must be a finite CSS number, optionally followed immediately by %.");
                byte[] rgb = QuantizeLegacyRgbChannels(channelValues, "rgba() channels");
                byte parsedAlpha = QuantizeAlpha(alphaValue);
                return new RgbaColor(rgb[0], rgb[1], rgb[2], parsedAlpha);
            }
            if (IsHslFunction(value))
                return ParseHslFunction(value, allowAlpha: true);
            if (IsHwbFunction(value))
                return ParseHwbFunction(value, allowAlpha: true);
            if (IsModernRgbFunction(value))
                return ParseModernRgbFunction(value, allowAlpha: true);
            RgbColor opaque = Color(value);
            return new RgbaColor(opaque.R, opaque.G, opaque.B, byte.MaxValue);
        }

        static RgbColor Color(string value)
        {
            value = NormalizeColourFunctionName(value);
            if (TryNamedColour(value, out RgbColor named)) return named;
            if (IsHslFunction(value))
            {
                RgbaColor hsl = ParseHslFunction(value, allowAlpha: false);
                return new(hsl.R, hsl.G, hsl.B);
            }
            if (IsHwbFunction(value))
            {
                RgbaColor hwb = ParseHwbFunction(value, allowAlpha: false);
                return new(hwb.R, hwb.G, hwb.B);
            }
            if (value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase))
            {
                if (IsModernRgbFunction(value))
                {
                    RgbaColor modern = ParseModernRgbFunction(value, allowAlpha: false);
                    return new(modern.R, modern.G, modern.B);
                }
                if (value.Length < 6 || value[^1] != ')') throw new FormatException("Colours must use an opaque CSS named colour, #RGB, #RRGGBB, or bounded rgb()/hsl() syntax.");
                byte[] rgb = ParseRgbChannels(SplitColourComponents(value[4..^1], ','), "rgb() channels");
                return new(rgb[0], rgb[1], rgb[2]);
            }
            if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && IsModernRgbFunction(value))
            {
                RgbaColor modern = ParseModernRgbFunction(value, allowAlpha: false);
                return new(modern.R, modern.G, modern.B);
            }
            if (value.Length == 4 && value[0] == '#')
            {
                int r = Hex(value[1]), g = Hex(value[2]), b = Hex(value[3]);
                return new((byte)(r * 17), (byte)(g * 17), (byte)(b * 17));
            }
            if (value.Length != 7 || value[0] != '#' || !byte.TryParse(value.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var red) || !byte.TryParse(value.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var green) || !byte.TryParse(value.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var blue)) throw new FormatException("Colours must use an opaque CSS named colour, #RGB, #RRGGBB, or bounded rgb()/hsl() syntax.");
            return new(red, green, blue);

            static int Hex(char digit) => digit is >= '0' and <= '9' ? digit - '0' : digit is >= 'a' and <= 'f' ? digit - 'a' + 10 : digit is >= 'A' and <= 'F' ? digit - 'A' + 10 : throw new FormatException("Colours must use hexadecimal digits in #RGB or #RRGGBB.");

        }

        internal static RgbColor ParseOpaqueColour(string value)
        {
            return Color(value);
        }

        private static string NormalizeColourFunctionName(string value)
        {
            if (!TryReadCssValueIdentifier(value, 0, out int end, out string decoded) ||
                end >= value.Length || value[end] != '(' || !value.AsSpan(0, end).Contains('\\') ||
                decoded.Any(c => c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z')))
                return value;

            string name = decoded.ToLowerInvariant();
            return name is "rgb" or "rgba" or "hsl" or "hsla" or "hwb"
                ? name + value[end..]
                : value;
        }

        static CssMathValue ParseColourMath(string value)
        {
            CssMathValue result = new CssMathExpressionParser(value, CssMathMode.ColourComponent).Parse();
            if (result.Kind is not (CssMathKind.Scalar or CssMathKind.Percentage))
                throw new FormatException("Colour component math must resolve to a number or percentage.");
            return result;
        }

        static CssMathValue ParseHueMath(string value)
        {
            CssMathValue result = new CssMathExpressionParser(value, CssMathMode.Hue).Parse();
            if (result.Kind is not (CssMathKind.Scalar or CssMathKind.Angle))
                throw new FormatException("Hue math must resolve to degrees or an angle.");
            return result;
        }

        static bool TryHueAngleScale(string unit, out double scale)
        {
            if (EqualsAsciiIgnoreCase(unit, "deg")) { scale = 1d; return true; }
            if (EqualsAsciiIgnoreCase(unit, "grad")) { scale = 0.9d; return true; }
            if (EqualsAsciiIgnoreCase(unit, "rad")) { scale = 180d / Math.PI; return true; }
            if (EqualsAsciiIgnoreCase(unit, "turn")) { scale = 360d; return true; }
            scale = 0d;
            return false;
        }

        static CssMathValue ParseColourComponent(string value, string error)
        {
            if (CssMathExpressionParser.StartsWithFunction(value)) return ParseColourMath(value);
            bool percentage = value.EndsWith('%');
            string numeric = percentage ? value[..^1] : value;
            if (!TryParseCssNumber(numeric, out double number)) throw new FormatException(error);
            return new(percentage ? CssMathKind.Percentage : CssMathKind.Scalar, number);
        }

        static string[] SplitColourComponents(string text, char delimiter)
        {
            var components = new List<string>();
            int depth = 0, start = 0;
            for (int i = 0; i < text.Length;)
            {
                if (text[i] == '\\') { i = SkipColourEscape(text, i); continue; }
                if (text[i] == '(') depth++;
                else if (text[i] == ')')
                {
                    if (depth == 0) throw new FormatException("Colour function delimiters are unbalanced.");
                    depth--;
                }
                else if (depth == 0 && text[i] == delimiter)
                {
                    components.Add(TrimCssWhitespace(text[start..i]));
                    start = i + 1;
                }
                i++;
            }
            if (depth != 0) throw new FormatException("Colour function delimiters are unbalanced.");
            components.Add(TrimCssWhitespace(text[start..]));
            return components.ToArray();
        }

        static string[] SplitColourWhitespaceComponents(string text)
        {
            var components = new List<string>();
            int depth = 0, start = -1;
            for (int i = 0; i < text.Length;)
            {
                if (text[i] == '\\')
                {
                    if (start < 0) start = i;
                    i = SkipColourEscape(text, i);
                    continue;
                }
                if (text[i] == '(') depth++;
                else if (text[i] == ')')
                {
                    if (depth == 0) throw new FormatException("Colour function delimiters are unbalanced.");
                    depth--;
                }
                if (depth == 0 && IsCssWhitespace(text[i]))
                {
                    if (start >= 0)
                    {
                        components.Add(text[start..i]);
                        start = -1;
                    }
                }
                else if (start < 0) start = i;
                i++;
            }
            if (depth != 0) throw new FormatException("Colour function delimiters are unbalanced.");
            if (start >= 0) components.Add(text[start..]);
            return components.ToArray();
        }

        static int SkipColourEscape(string text, int slash)
        {
            if (slash + 1 >= text.Length || text[slash + 1] is '\r' or '\n' or '\f')
                throw new FormatException("Colour component contains an invalid CSS escape.");
            _ = ReadCssEscapedCodePoint(text, slash + 1, out int consumed);
            return slash + consumed + 1;
        }

        static bool IsModernRgbFunction(string value)
        {
            bool function = value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase);
            int nameLength = value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) ? 5 : 4;
            if (!function || value.Length <= nameLength + 1 || value[^1] != ')') return false;
            return SplitColourComponents(value[nameLength..^1], ',').Length == 1;
        }

        static bool IsHslFunction(string value) =>
            value.StartsWith("hsl(", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("hsla(", StringComparison.OrdinalIgnoreCase);

        static bool IsHwbFunction(string value) =>
            value.StartsWith("hwb(", StringComparison.OrdinalIgnoreCase);

        static RgbaColor ParseHslFunction(string value, bool allowAlpha)
        {
            int open = value.IndexOf('(');
            if (open < 0 || value[^1] != ')')
                throw new FormatException("hsl()/hsla() requires a closing parenthesis.");

            string body = value[(open + 1)..^1];
            string[] slashParts = SplitColourComponents(body, '/');
            bool hasSlashAlpha = slashParts.Length == 2;
            if (slashParts.Length > 2)
                throw new FormatException("An explicit HSL alpha is supported only for background-color.");

            string hueText;
            string saturationText;
            string lightnessText;
            string alphaText = hasSlashAlpha ? TrimCssWhitespace(slashParts[1]) : "";
            string channelsText = slashParts[0];
            string[] commaComponents = SplitColourComponents(channelsText, ',');
            bool commaForm = commaComponents.Length > 1;
            if (commaForm)
            {
                string[] components = commaComponents;
                if (components.Length is not (3 or 4))
                    throw new FormatException("HSL comma syntax requires exactly three components, or four for background-color.");
                hueText = TrimCssWhitespace(components[0]);
                saturationText = TrimCssWhitespace(components[1]);
                lightnessText = TrimCssWhitespace(components[2]);
                if (components.Length == 4) alphaText = TrimCssWhitespace(components[3]);
            }
            else
            {
                string[] channels = SplitColourWhitespaceComponents(channelsText);
                if (channels.Length != 3)
                    throw new FormatException("Modern hsl()/hsla() requires exactly three ASCII-whitespace-separated components.");
                hueText = channels[0];
                saturationText = channels[1];
                lightnessText = channels[2];
            }

            bool hasCommaAlpha = commaForm && commaComponents.Length == 4;
            bool hasAlpha = hasSlashAlpha || hasCommaAlpha;
            bool hueIsMath = CssMathExpressionParser.StartsWithFunction(hueText);
            CssMathValue hueMath = hueIsMath ? ParseHueMath(hueText) : default;
            CssMathValue saturationComponent = ParseColourComponent(saturationText, "HSL saturation must be a finite CSS percentage.");
            CssMathValue lightnessComponent = ParseColourComponent(lightnessText, "HSL lightness must be a finite CSS percentage.");
            CssMathValue alphaComponent = hasAlpha && alphaText.Length != 0
                ? ParseColourComponent(alphaText, "HSL alpha must be a finite CSS number or percentage.")
                : default;

            if (hasSlashAlpha && commaForm)
                throw new FormatException("HSL comma syntax cannot be mixed with slash alpha.");
            if (hasAlpha && !allowAlpha)
                throw new FormatException("An explicit HSL alpha is supported only for background-color.");
            double hue = hueIsMath
                ? NormalizeMathHue(hueMath.Value)
                : ParseHslHue(hueText);
            if (saturationComponent.Kind != CssMathKind.Percentage)
                throw new FormatException("HSL saturation must be a finite CSS percentage.");
            if (lightnessComponent.Kind != CssMathKind.Percentage)
                throw new FormatException("HSL lightness must be a finite CSS percentage.");
            if (hasAlpha && alphaText.Length == 0)
                throw new FormatException("HSL alpha must be a finite CSS number or percentage.");
            double saturation = saturationComponent.Value;
            double lightness = lightnessComponent.Value;
            if (saturation < 0d) saturation = 0d;
            if (saturation > 100d)
                throw new FormatException("HSL saturation must not exceed 100%.");
            if (lightness < 0d || lightness > 100d)
                throw new FormatException("HSL lightness must be between 0% and 100%.");

            byte alpha = byte.MaxValue;
            if (hasAlpha) alpha = QuantizeAlpha(alphaComponent);

            double h = hue / 30d;
            double s = saturation / 100d;
            double l = lightness / 100d;
            double a = s * Math.Min(l, 1d - l);
            byte red = HslChannel(0d, h, l, a);
            byte green = HslChannel(8d, h, l, a);
            byte blue = HslChannel(4d, h, l, a);
            return new RgbaColor(red, green, blue, alpha);
        }

        static double ParseHslHue(string text)
        {
            return ParseCssHue(text, "HSL");
        }

        static double NormalizeMathHue(double value)
        {
            value %= 360d;
            if (value < 0d) value += 360d;
            return value;
        }

        static double ParseCssHue(string text, string function)
        {
            text = NormalizeEscapedHueUnit(text);
            string unit;
            double turn;
            if (text.EndsWith("deg", StringComparison.OrdinalIgnoreCase)) { unit = "deg"; turn = 360d; }
            else if (text.EndsWith("grad", StringComparison.OrdinalIgnoreCase)) { unit = "grad"; turn = 400d; }
            else if (text.EndsWith("rad", StringComparison.OrdinalIgnoreCase)) { unit = "rad"; turn = 2d * Math.PI; }
            else if (text.EndsWith("turn", StringComparison.OrdinalIgnoreCase)) { unit = "turn"; turn = 1d; }
            else { unit = ""; turn = 360d; }

            string numeric = unit.Length == 0 ? text : text[..^unit.Length];
            if (!TryParseCssNumber(numeric, out double value))
                throw new FormatException($"{function} hue must be a finite CSS number with an attached deg, grad, rad or turn unit.");
            // Reduce before converting units so finite large inputs cannot overflow during conversion.
            value %= turn;
            if (value < 0d) value += turn;
            return unit switch
            {
                "grad" => value * 0.9d,
                "rad" => value * (180d / Math.PI),
                "turn" => value * 360d,
                _ => value
            };
        }

        static string NormalizeEscapedHueUnit(string text)
        {
            if (!TryReadCssNumberPrefix(text, 0, out int numberEnd, out _) || numberEnd >= text.Length ||
                !TryReadCssValueIdentifier(text, numberEnd, out int unitEnd, out string decodedUnit) ||
                unitEnd != text.Length || !text.AsSpan(numberEnd, unitEnd - numberEnd).Contains('\\') ||
                decodedUnit.Any(character => character > 0x7F) || !TryHueAngleScale(decodedUnit, out _))
                return text;

            return text[..numberEnd] + decodedUnit.ToLowerInvariant();
        }

        static RgbaColor ParseHwbFunction(string value, bool allowAlpha)
        {
            int open = value.IndexOf('(');
            if (open < 0 || value[^1] != ')')
                throw new FormatException("hwb() requires a closing parenthesis.");

            string body = value[(open + 1)..^1];
            string[] slashParts = SplitColourComponents(body, '/');
            bool hasAlpha = slashParts.Length == 2;
            if (slashParts.Length > 2)
                throw new FormatException("An explicit HWB alpha is supported only for background-color.");

            string channelsText = slashParts[0];
            string alphaText = hasAlpha ? TrimCssWhitespace(slashParts[1]) : "";
            string[] channels = SplitColourWhitespaceComponents(channelsText);
            if (channels.Length != 3)
                throw new FormatException("Modern hwb() requires exactly three ASCII-whitespace-separated components.");

            bool hueIsMath = CssMathExpressionParser.StartsWithFunction(channels[0]);
            CssMathValue hueMath = hueIsMath ? ParseHueMath(channels[0]) : default;
            CssMathValue whiteComponent = ParseColourComponent(channels[1], "HWB whiteness must be a finite CSS percentage.");
            CssMathValue blackComponent = ParseColourComponent(channels[2], "HWB blackness must be a finite CSS percentage.");
            CssMathValue alphaComponent = hasAlpha && alphaText.Length != 0
                ? ParseColourComponent(alphaText, "HWB alpha must be a finite CSS number or percentage.")
                : default;

            if (hasAlpha && !allowAlpha)
                throw new FormatException("An explicit HWB alpha is supported only for background-color.");
            double hue = hueIsMath
                ? NormalizeMathHue(hueMath.Value)
                : ParseCssHue(channels[0], "HWB");
            if (whiteComponent.Kind != CssMathKind.Percentage)
                throw new FormatException("HWB whiteness must be a finite CSS percentage.");
            if (blackComponent.Kind != CssMathKind.Percentage)
                throw new FormatException("HWB blackness must be a finite CSS percentage.");
            if (hasAlpha && alphaText.Length == 0)
                throw new FormatException("HWB alpha must be a finite CSS number or percentage.");
            double whiteness = whiteComponent.Value;
            double blackness = blackComponent.Value;
            if (whiteness < 0d || whiteness > 100d)
                throw new FormatException("HWB whiteness must be between 0% and 100%.");
            if (blackness < 0d || blackness > 100d)
                throw new FormatException("HWB blackness must be between 0% and 100%.");

            byte alpha = hasAlpha ? QuantizeAlpha(alphaComponent) : byte.MaxValue;
            double white = whiteness / 100d;
            double black = blackness / 100d;
            if (white + black >= 1d)
            {
                byte grey = (byte)Math.Floor((white / (white + black)) * 255d + 0.5d);
                return new RgbaColor(grey, grey, grey, alpha);
            }

            // Preserve the pure hue channels as doubles until whiteness and blackness are applied.
            hue %= 360d;
            double sector = hue / 60d;
            int index = (int)Math.Floor(sector);
            double fraction = sector - index;
            double descending = 1d - fraction;
            (double red, double green, double blue) = index switch
            {
                0 => (1d, fraction, 0d),
                1 => (descending, 1d, 0d),
                2 => (0d, 1d, fraction),
                3 => (0d, descending, 1d),
                4 => (fraction, 0d, 1d),
                _ => (1d, 0d, descending)
            };
            double scale = 1d - white - black;
            return new RgbaColor(ToHwbChannel(red * scale + white), ToHwbChannel(green * scale + white),
                ToHwbChannel(blue * scale + white), alpha);

            static byte ToHwbChannel(double channel) => (byte)Math.Floor(channel * 255d + 0.5d);
        }

        static byte HslChannel(double n, double hue, double lightness, double a)
        {
            double k = (n + hue) % 12d;
            double channel = lightness - a * Math.Max(-1d, Math.Min(Math.Min(k - 3d, 9d - k), 1d));
            return (byte)Math.Floor(channel * 255d + 0.5d);
        }

        static RgbaColor ParseModernRgbFunction(string value, bool allowAlpha)
        {
            int open = value.IndexOf('(');
            if (open < 0 || value[^1] != ')') throw new FormatException("Modern rgb()/rgba() requires a closing parenthesis.");
            string body = value[(open + 1)..^1];
            string[] slashParts = SplitColourComponents(body, '/');
            bool hasAlpha = slashParts.Length == 2;
            if (slashParts.Length > 2)
                throw new FormatException("An explicit modern RGB alpha is supported only for background-color.");

            string channelsText = slashParts[0];
            string alphaText = hasAlpha ? TrimCssWhitespace(slashParts[1]) : "";
            string[] channels = SplitColourWhitespaceComponents(channelsText);
            if (channels.Length != 3)
                throw new FormatException("Modern rgb()/rgba() requires exactly three ASCII-whitespace-separated channels.");

            CssMathValue[] channelValues = channels.Select(ParseRgbComponent).ToArray();
            CssMathValue alphaValue = hasAlpha && alphaText.Length != 0
                ? ParseColourComponent(alphaText, "Modern RGB alpha must be a finite CSS number or percentage.")
                : default;
            byte[] rgb = channelValues.Select(QuantizeRgbComponent).ToArray();

            byte alpha = byte.MaxValue;
            if (hasAlpha)
            {
                if (alphaText.Length == 0) throw new FormatException("Modern RGB slash alpha requires one finite CSS number or percentage.");
                if (!allowAlpha) throw new FormatException("An explicit modern RGB alpha is supported only for background-color.");
                alpha = QuantizeAlpha(alphaValue);
            }
            return new RgbaColor(rgb[0], rgb[1], rgb[2], alpha);
        }

        static CssMathValue ParseRgbComponent(string channel) => ParseColourComponent(channel,
            "Modern RGB channels must be finite CSS numbers or percentages.");

        static byte QuantizeRgbComponent(CssMathValue component)
        {
            double number = component.Kind == CssMathKind.Percentage
                ? Math.Clamp(component.Value, 0d, 100d) * 255d / 100d
                : Math.Clamp(component.Value, 0d, 255d);
            return (byte)Math.Floor(number + 0.5d);
        }

        static byte QuantizeAlpha(CssMathValue component)
        {
            double opacity = component.Kind == CssMathKind.Percentage
                ? Math.Clamp(component.Value, 0d, 100d) * 255d / 100d
                : Math.Clamp(component.Value, 0d, 1d) * 255d;
            return (byte)Math.Floor(opacity + 0.5d);
        }

        static byte[] ParseRgbChannels(IReadOnlyList<string> channels, string function)
        {
            if (channels.Count != 3)
                throw new FormatException(function == "rgb() channels"
                    ? "rgb() requires exactly three comma-separated channels."
                    : "rgba() requires exactly three comma-separated RGB channels.");
            return QuantizeLegacyRgbChannels(ParseRgbComponents(channels, function), function);
        }

        static CssMathValue[] ParseRgbComponents(IReadOnlyList<string> channels, string function)
        {
            string error = function == "rgb() channels"
                ? "rgb() channels must be finite CSS numbers, optionally followed immediately by %."
                : "rgba() channels must be finite CSS numbers, optionally followed immediately by %.";
            return channels.Select(channel => ParseColourComponent(TrimCssWhitespace(channel), error)).ToArray();
        }

        static byte[] QuantizeLegacyRgbChannels(CssMathValue[] values, string function)
        {
            bool percentage = values[0].Kind == CssMathKind.Percentage;
            if (values.Skip(1).Any(component => (component.Kind == CssMathKind.Percentage) != percentage))
                throw new FormatException(function == "rgb() channels"
                    ? "rgb() channels must all be numbers or all be percentages."
                    : "rgba() channels must all be numbers or all be percentages.");
            // The compiled model stores 8-bit channels, so values are quantised here with ties rounded up.
            byte[] rgb = values.Select(QuantizeRgbComponent).ToArray();
            return rgb;
        }

        internal static string TrimCssWhitespace(string text)
        {
            int start = 0, end = text.Length;
            while (start < end && IsCssWhitespace(text[start])) start++;
            while (end > start && IsCssWhitespace(text[end - 1])) end--;
            return text[start..end];
        }

        internal static bool IsCssWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';

        internal static bool TryParseCssNumber(string text, out double number)
        {
            number = 0;
            return TryReadCssNumberPrefix(text, 0, out int end, out _) && end == text.Length &&
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
        }

        private static bool TryReadCssNumberPrefix(string text, int start, out int end, out bool nonZeroMantissa)
        {
            int i = start;
            if (i < text.Length && text[i] is '+' or '-') i++;
            int integerStart = i;
            nonZeroMantissa = false;
            while (i < text.Length && char.IsAsciiDigit(text[i])) { nonZeroMantissa |= text[i] != '0'; i++; }
            bool hasDigits = i > integerStart;
            if (i < text.Length && text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                while (i < text.Length && char.IsAsciiDigit(text[i])) { nonZeroMantissa |= text[i] != '0'; i++; }
                hasDigits = true;
            }
            if (!hasDigits) { end = 0; nonZeroMantissa = false; return false; }
            if (i < text.Length && text[i] is 'e' or 'E')
            {
                int exponentEnd = i + 1;
                if (exponentEnd < text.Length && text[exponentEnd] is '+' or '-') exponentEnd++;
                int exponentDigits = exponentEnd;
                while (exponentEnd < text.Length && char.IsAsciiDigit(text[exponentEnd])) exponentEnd++;
                if (exponentEnd > exponentDigits) i = exponentEnd;
            }
            end = i;
            return true;
        }

        internal static string NormalizeEscapedDimensionUnit(string value, bool allowRelativeUnits)
        {
            if (!TryReadCssNumberPrefix(value, 0, out int numberEnd, out _) || numberEnd >= value.Length || value[numberEnd] == '%') return value;
            if (!TryReadCssValueIdentifier(value, numberEnd, out int unitEnd, out string decoded) || unitEnd != value.Length)
                return value;
            if (!value.AsSpan(numberEnd, unitEnd - numberEnd).Contains('\\') || decoded.Any(c => c > 0x7F)) return value;

            string unit = decoded.ToLowerInvariant();
            bool absolute = unit is "px" or "cm" or "mm" or "q" or "in" or "pt" or "pc";
            if (unit != "px" && !absolute && !(allowRelativeUnits && unit is "em" or "rem")) return value;
            return value[..numberEnd] + unit;
        }

        internal static string NormalizeEscapedDimensionKeyword(string property, string value)
        {
            if (!value.Contains('\\') || !TryReadCssValueIdentifier(value, 0, out int end, out string decoded) || end != value.Length)
                return value;
            string[] keywords = property switch
            {
                "width" or "min-width" => ["auto", "min-content", "max-content"],
                "height" or "min-height" or "flex-basis" => ["auto"],
                "max-width" => ["none", "min-content", "max-content"],
                "max-height" => ["none"],
                _ => []
            };
            foreach (string keyword in keywords)
                if (decoded.Equals(keyword, StringComparison.OrdinalIgnoreCase)) return keyword;
            return value;
        }

        private static double AbsoluteLengthScale(string unit) => unit.ToLowerInvariant() switch
        {
            "px" => 1d,
            "cm" => 96d / 2.54d,
            "mm" => 96d / 25.4d,
            "q" => 96d / 101.6d,
            "in" => 96d,
            "pt" => 96d / 72d,
            "pc" => 16d,
            _ => 0d
        };

        private static (string Numeric, double Scale) AbsoluteLength(string text)
        {
            if (text.EndsWith("cm", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("cm"));
            if (text.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("mm"));
            if (text.EndsWith("q", StringComparison.OrdinalIgnoreCase)) return (text[..^1], AbsoluteLengthScale("q"));
            if (text.EndsWith("in", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("in"));
            if (text.EndsWith("pt", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("pt"));
            if (text.EndsWith("pc", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("pc"));
            return (text, 1d);
        }

        private enum LiteralNumberReadError
        {
            None,
            Invalid,
            ConversionOutOfRange
        }

        private static bool TryReadLiteralNumber(string value, string unit, bool positive, bool signed,
            out double number, out LiteralNumberReadError error)
        {
            number = 0;
            error = LiteralNumberReadError.Invalid;
            if (unit == "px") value = NormalizeEscapedDimensionUnit(value, allowRelativeUnits: false);
            bool hasUnit = value.EndsWith(unit, StringComparison.OrdinalIgnoreCase);
            string numeric = hasUnit ? value[..^unit.Length] : unit == "px" ? value : "";
            double scale = 1;
            bool hasAbsoluteUnit = false;
            if (unit == "px" && !hasUnit)
            {
                (numeric, scale) = AbsoluteLength(value);
                hasAbsoluteUnit = numeric.Length != value.Length;
            }
            bool unitlessZero = !hasUnit && !hasAbsoluteUnit && unit == "px" &&
                TryReadCssNumberPrefix(numeric, 0, out int numericEnd, out bool nonZeroMantissa) &&
                numericEnd == numeric.Length && !nonZeroMantissa;
            if (numeric.Length == 0 || !string.Equals(numeric, numeric.Trim(), StringComparison.Ordinal) ||
                !TryParseCssNumber(numeric, out number) ||
                (!hasUnit && !hasAbsoluteUnit && !unitlessZero) || (positive ? number <= 0 : !signed && number < 0))
            {
                number = 0;
                return false;
            }

            double converted = scale == 1 ? number : number * scale;
            if (!double.IsFinite(converted))
            {
                number = 0;
                error = LiteralNumberReadError.ConversionOutOfRange;
                return false;
            }
            number = converted;
            error = LiteralNumberReadError.None;
            return true;
        }

        internal static double Number(string value, string unit, bool positive = false, bool signed = false)
        {
            if (unit == "px" && CssMathExpressionParser.StartsWithFunction(value))
            {
                CssMathValue expression = new CssMathExpressionParser(value).Parse();
                if (expression.Kind != CssMathKind.Pixels || (positive ? expression.Value <= 0d : !signed && expression.Value < 0d))
                    throw new FormatException($"Expected a non-negative {unit} number{(positive ? " greater than zero" : "") }.");
                return expression.Value;
            }
            if (!TryReadLiteralNumber(value, unit, positive, signed, out double number, out LiteralNumberReadError error))
            {
                if (error == LiteralNumberReadError.ConversionOutOfRange)
                    throw new FormatException($"The {unit} conversion is outside the supported numeric range.");
                throw new FormatException($"Expected a non-negative {unit} number{(positive ? " greater than zero" : "") }.");
            }
            return number;

        }
}
