using System.Text;
using Gubb.Compilation;

namespace Gubb.Html;

/// <summary>Small owned HTML tokenizer and bounded one-root fragment or document-envelope tree builder.</summary>
internal sealed class OwnedHtmlFragmentParser(string source, Action<int, string> parseError, Action<int, string> fail,
    bool allowEnvelope = true, bool wrapperDefinition = false)
{
    enum TokenizerState { Data, TagOpen, EndTagOpen, TagName, BeforeAttributeName, AttributeName, AfterAttributeName, BeforeAttributeValue, AttributeValueDoubleQuoted, AttributeValueSingleQuoted, AttributeValueUnquoted, AfterAttributeValueQuoted, SelfClosingStartTag, MarkupDeclarationOpen, CommentStart, CommentStartDash, Comment, CommentLessThan, CommentLessThanBang, CommentLessThanBangDash, CommentLessThanBangDashDash, CommentEndDash, CommentEnd, CommentEndBang, RawText }
    internal sealed record Result(HtmlUiCompiler.Element? Root, IReadOnlyList<CssCompiler.StyleSource> Styles, bool IsEnvelope);
    readonly record struct StartTagToken(int StartOffset, string Name,
        Dictionary<string, HtmlUiCompiler.Attribute> Attributes, bool SelfClosing);
    internal sealed record CommentBoundary(int Offset);
    readonly List<HtmlUiCompiler.Element> stack = [];
    HtmlUiCompiler.Element? root;
    readonly List<CssCompiler.StyleSource> styles = [];
    int position;
    int elementCount;
    TokenizerState state = TokenizerState.Data;
    bool rootClosed;
    bool isEnvelope;
    bool envelopeBody;

    public Result Parse()
    {
        ValidateInput();
        isEnvelope = LooksLikeEnvelope();
        if (isEnvelope)
        {
            if (!allowEnvelope) FailAt(position, "HTML partials must remain fragment-only.");
            ParseEnvelope();
        }
        else ParseContent(stopAtBody: false);
        if (stack.Count != 0) ErrorAt(source.Length, $"Missing end tag for <{stack[^1].Name}>.");
        if (root is null) FailAt(0, "The root element must be div.");
        return new(root, styles, isEnvelope);
    }

    bool ParseContent(bool stopAtBody)
    {
        while (position < source.Length)
        {
            if (source[position] == '<')
            {
                state = TokenizerState.TagOpen;
                if (Starts("<!--")) { Comment(); continue; }
                if (stopAtBody && IsEnvelopeEndTag("body"))
                {
                    if (stack.Count != 0) ErrorAt(position, $"Missing end tag for <{stack[^1].Name}> before </body>.");
                    ConsumeEnvelopeEndTag("body");
                    return true;
                }
                if (position + 1 < source.Length && source[position + 1] == '/') { state = TokenizerState.EndTagOpen; EndTag(); continue; }
                if (position + 1 < source.Length && IsAsciiAlpha(source[position + 1])) { state = TokenizerState.TagName; StartTag(); continue; }
                if (position + 1 < source.Length && source[position + 1] is '!' or '?') { state = TokenizerState.MarkupDeclarationOpen; Error("Markup declarations are not supported in this fragment."); }
                Error("Invalid first character after '<'.");
            }
            state = TokenizerState.Data;
            Text();
        }
        return false;
    }

    void ParseEnvelope()
    {
        if (source.Length > 0 && source[0] == '\uFEFF') position++;
        SkipEnvelopeTrivia();
        ConsumeShortDoctype();
        SkipEnvelopeTrivia();
        Dictionary<string, HtmlUiCompiler.Attribute> htmlAttributes = ReadEnvelopeStartTag("html");
        if (htmlAttributes.Keys.Any(key => key != "lang"))
            FailAt(htmlAttributes.First(pair => pair.Key != "lang").Value.TokenOffset, "The html element accepts only an optional lang attribute.");

        SkipEnvelopeTrivia();
        ReadEnvelopeContainerTag("head");
        bool sawTitle = false, sawCharset = false, sawViewport = false, sawDescription = false;
        while (true)
        {
            SkipEnvelopeTrivia();
            if (IsEnvelopeEndTag("head")) { ConsumeEnvelopeEndTag("head"); break; }
            if (position >= source.Length) ErrorAt(source.Length, "EOF before </head>.");
            if (IsStartTag("style") || IsStartTag("link")) { StartTag(); continue; }
            if (IsStartTag("title"))
            {
                if (sawTitle) FailAt(position, "The document envelope accepts at most one title element.");
                ReadEnvelopeContainerTag("title");
                int contentStart = position;
                int close = FindRawEndTag("title", position);
                if (close < 0) ErrorAt(source.Length, "EOF in title text.");
                _ = Decode(source[contentStart..close], false, contentStart, false, out _);
                position = close;
                ConsumeEnvelopeEndTag("title");
                sawTitle = true;
                continue;
            }
            if (IsStartTag("meta"))
            {
                int offset = position;
                Dictionary<string, HtmlUiCompiler.Attribute> attributes = ReadEnvelopeStartTag("meta", out _);
                if (!attributes.TryGetValue("charset", out HtmlUiCompiler.Attribute? charset))
                {
                    if (!attributes.TryGetValue("name", out HtmlUiCompiler.Attribute? metaName))
                        FailAt(offset, "Only UTF-8 charset, viewport and description metadata are supported in head.");
                    HtmlUiCompiler.Attribute? content = attributes.GetValueOrDefault("content");
                    if (content is null) FailAt(offset, "Named metadata requires a content attribute.");
                    if (attributes.Keys.Any(key => key is not ("name" or "content")))
                        FailAt(attributes.First(pair => pair.Key is not ("name" or "content")).Value.TokenOffset, "Unsupported named metadata attribute.");
                    if (metaName!.Value.Equals("viewport", StringComparison.OrdinalIgnoreCase))
                    {
                        if (sawViewport) FailAt(offset, "The document envelope accepts at most one viewport meta element.");
                        if (!IsCommonViewport(content!.Value)) FailAt(content.Offset, "The viewport meta content is unsupported.");
                        sawViewport = true;
                    }
                    else if (metaName.Value.Equals("description", StringComparison.OrdinalIgnoreCase))
                    {
                        if (sawDescription) FailAt(offset, "The document envelope accepts at most one description meta element.");
                        sawDescription = true;
                    }
                    else FailAt(metaName.Offset, "Only viewport and description named metadata are supported in head.");
                }
                else
                {
                    if (attributes.Count != 1) FailAt(attributes.First(pair => pair.Key != "charset").Value.TokenOffset, "A charset meta element accepts only the charset attribute.");
                    if (!charset.Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) FailAt(charset.Offset, "Only UTF-8 charset metadata is supported.");
                    if (sawCharset) FailAt(offset, "The document envelope accepts at most one charset meta element.");
                    sawCharset = true;
                }
                continue;
            }
            FailAt(position, "Unsupported element or metadata in the document head.");
        }

        SkipEnvelopeTrivia();
        ReadEnvelopeContainerTag("body");
        envelopeBody = true;
        if (!ParseContent(stopAtBody: true)) ErrorAt(source.Length, "EOF before </body>.");
        if (root is null) FailAt(position, "The body must contain exactly one Gubb root div.");
        if (!rootClosed) ErrorAt(position, "The body root div must have an explicit end tag.");

        SkipEnvelopeTrivia();
        if (!IsEnvelopeEndTag("html")) ErrorAt(position, "Expected </html> after </body>.");
        ConsumeEnvelopeEndTag("html");
        SkipEnvelopeTrivia();
        if (position != source.Length) ErrorAt(position, "Only whitespace and comments may follow </html>.");
    }

    internal static bool HasEnvelopePrefix(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int at = source.Length > 0 && source[0] == '\uFEFF' ? 1 : 0;
        while (at < source.Length)
        {
            while (at < source.Length && Space(source[at])) at++;
            if (source.AsSpan(at).StartsWith("<!--", StringComparison.Ordinal))
            {
                int close = source.IndexOf("-->", at + 4, StringComparison.Ordinal);
                if (close < 0) return false;
                at = close + 3;
                continue;
            }
            if (source.AsSpan(at).StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase)) return true;
            const string html = "<html";
            if (!source.AsSpan(at).StartsWith(html, StringComparison.OrdinalIgnoreCase)) return false;
            int afterName = at + html.Length;
            return afterName < source.Length && (Space(source[afterName]) || source[afterName] is '/' or '>');
        }
        return false;
    }

    bool LooksLikeEnvelope() => HasEnvelopePrefix(source);

    void SkipEnvelopeTrivia()
    {
        while (position < source.Length)
        {
            if (Space(source[position])) { position++; continue; }
            if (Starts("<!--")) { Comment(); continue; }
            return;
        }
    }

    void ConsumeShortDoctype()
    {
        if (!source.AsSpan(position).StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase))
            FailAt(position, "An HTML envelope must begin with the short <!doctype html> declaration.");
        position += 9;
        if (position >= source.Length || !Space(source[position])) ErrorAt(position, "The short doctype requires whitespace before html.");
        while (position < source.Length && Space(source[position])) position++;
        if (!source.AsSpan(position).StartsWith("html", StringComparison.OrdinalIgnoreCase)) ErrorAt(position, "Only the short <!doctype html> declaration is supported.");
        position += 4;
        if (position < source.Length && !Space(source[position]) && source[position] != '>')
            ErrorAt(position, "Only the short <!doctype html> declaration is supported.");
        while (position < source.Length && Space(source[position])) position++;
        if (position >= source.Length || source[position] != '>') ErrorAt(position, "Only the short <!doctype html> declaration is supported.");
        position++;
    }

    Dictionary<string, HtmlUiCompiler.Attribute> ReadEnvelopeStartTag(string expectedName) =>
        ReadEnvelopeStartTag(expectedName, out _);

    void ReadEnvelopeContainerTag(string name)
    {
        Dictionary<string, HtmlUiCompiler.Attribute> attributes = ReadEnvelopeStartTag(name, out _);
        if (attributes.Count != 0) FailAt(attributes.First().Value.TokenOffset, $"The <{name}> element does not accept attributes in this profile.");
    }

    Dictionary<string, HtmlUiCompiler.Attribute> ReadEnvelopeStartTag(string expectedName, out bool selfClosing)
    {
        StartTagToken token = ReadStartTag();
        if (!token.Name.Equals(expectedName, StringComparison.Ordinal))
            ErrorAt(token.StartOffset, $"Expected <{expectedName}>.");
        selfClosing = token.SelfClosing;
        if (selfClosing && (expectedName is "html" or "head" or "body" or "title"))
            ErrorAt(token.StartOffset, $"The <{expectedName}> element cannot be self-closing.");
        return token.Attributes;
    }

    void ConsumeEnvelopeEndTag(string expectedName)
    {
        if (!IsEnvelopeEndTag(expectedName)) ErrorAt(position, $"Expected </{expectedName}>.");
        position += 2 + expectedName.Length;
        while (position < source.Length && Space(source[position])) position++;
        if (position >= source.Length || source[position] != '>') ErrorAt(position, $"Malformed </{expectedName}>.");
        position++;
    }

    bool IsEnvelopeEndTag(string name) => IsEndTagAt(position, name);
    bool IsEndTagAt(int at, string name)
    {
        if (at < 0 || at + name.Length + 2 > source.Length || source[at] != '<' || source[at + 1] != '/' ||
            !source.AsSpan(at + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) return false;
        int end = at + name.Length + 2;
        return end < source.Length && (Space(source[end]) || source[end] == '>');
    }

    bool IsStartTag(string name) => IsStartTagAt(position, name);
    bool IsStartTagAt(int at, string name)
    {
        if (at < 0 || at + name.Length + 1 > source.Length || source[at] != '<' ||
            !source.AsSpan(at + 1, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) return false;
        int end = at + name.Length + 1;
        return end < source.Length && (Space(source[end]) || source[end] is '/' or '>');
    }

    static bool IsCommonViewport(string content)
    {
        string[] parts = content.Split(',').Select(part => string.Join(' ', part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToArray();
        return parts.Length == 2 && parts[0].Equals("width=device-width", StringComparison.OrdinalIgnoreCase) &&
            (parts[1].Equals("initial-scale=1", StringComparison.OrdinalIgnoreCase) ||
             parts[1].Equals("initial-scale=1.0", StringComparison.OrdinalIgnoreCase));
    }

    StartTagToken ReadStartTag()
    {
        state = TokenizerState.TagName;
        int start = position++;
        int nameAt = position;
        while (position < source.Length && !Space(source[position]) && source[position] is not ('/' or '>')) position++;
        if (nameAt == position) Error("Expected a tag name.");
        string name = Fold(source[nameAt..position]);
        var attrs = new Dictionary<string, HtmlUiCompiler.Attribute>(StringComparer.Ordinal);
        bool selfClosing = false;
        while (true)
        {
            state = TokenizerState.BeforeAttributeName;
            while (position < source.Length && Space(source[position])) position++;
            if (position >= source.Length) ErrorAt(source.Length, "EOF in start tag.");
            if (source[position] == '>') { position++; break; }
            if (source[position] == '/' && position + 1 < source.Length && source[position + 1] == '>') { state = TokenizerState.SelfClosingStartTag; selfClosing = true; position += 2; break; }
            if (source[position] == '/') { Error("Unexpected '/' in start tag."); }
            int attrAt = position;
            state = TokenizerState.AttributeName;
            while (position < source.Length && !Space(source[position]) && source[position] is not ('=' or '>' or '/')) position++;
            if (position == attrAt) Error("Invalid attribute name.");
            string attrName = Fold(source[attrAt..position]);
            int attrNameEnd = position;
            if (attrName.Any(ch => ch is '\0' or '"' or '\'' or '<' or '`')) ErrorAt(attrAt, "Invalid character in attribute name.");
            state = TokenizerState.AfterAttributeName;
            while (position < source.Length && Space(source[position])) position++;
            int valueAt = attrAt; string raw = ""; bool quoted = false;
            char quoteCharacter = '\0';
            int attrTokenEnd = attrNameEnd;
            if (position < source.Length && source[position] == '=')
            {
                state = TokenizerState.BeforeAttributeValue;
                position++;
                while (position < source.Length && Space(source[position])) position++;
                if (position >= source.Length || source[position] == '>') ErrorAt(position, "Missing attribute value after '='.");
                if (source[position] is '"' or '\'')
                {
                    state = source[position] == '"' ? TokenizerState.AttributeValueDoubleQuoted : TokenizerState.AttributeValueSingleQuoted;
                    quoted = true; char quote = source[position++]; quoteCharacter = quote; valueAt = position;
                    while (position < source.Length && source[position] != quote) position++;
                    if (position >= source.Length) ErrorAt(source.Length, "EOF in quoted attribute value.");
                    raw = source[valueAt..position++]; attrTokenEnd = position;
                    state = TokenizerState.AfterAttributeValueQuoted;
                    if (position < source.Length && !Space(source[position]) && source[position] is not ('/' or '>')) ErrorAt(position, "Missing whitespace after quoted attribute value.");
                }
                else
                {
                    state = TokenizerState.AttributeValueUnquoted;
                    valueAt = position;
                    while (position < source.Length && !Space(source[position]) && source[position] != '>')
                    {
                        if (source[position] is '"' or '\'' or '<' or '=' or '`') ErrorAt(position, "Forbidden character in unquoted attribute value.");
                        position++;
                    }
                    raw = source[valueAt..position];
                    attrTokenEnd = position;
                }
            }
            if (raw.Contains('\0')) ErrorAt(valueAt + raw.IndexOf('\0'), "NUL in attribute value is a parse error.");
            string decoded = Decode(raw, true, valueAt, attrName == "style", out var styleOffsets);
            if (!attrs.TryAdd(attrName, new(decoded, raw, valueAt, attrAt, attrTokenEnd - attrAt,
                    valueAt, raw.Length, quoteCharacter, raw.Contains('&'), quoted, styleOffsets)))
                ErrorAt(attrAt, $"Duplicate attribute '{attrName}'.");
        }

        return new(start, name, attrs, selfClosing);
    }

    void StartTag()
    {
        StartTagToken token = ReadStartTag();
        int start = token.StartOffset;
        string name = token.Name;
        Dictionary<string, HtmlUiCompiler.Attribute> attrs = token.Attributes;
        bool selfClosing = token.SelfClosing;

        if (stack.Count != 0 && stack[^1].Name == "summary")
            FailAt(start, "A <summary> can contain only plain text.");
        if (stack.Count != 0 && stack[^1].Name == "legend")
            FailAt(start, "A <legend> can contain only plain text.");
        if (isEnvelope && envelopeBody && (name is "style" or "link"))
            FailAt(start, "Stylesheets are supported only in the document head.");
        if (name == "style")
        {
            if (root is not null || stack.Count != 0) FailAt(start, "style is supported only before the root div.");
            if (attrs.Count != 0 || selfClosing) FailAt(start, "The leading style element must not have attributes or be self-closing.");
            int contentStart = position;
            int close = FindRawEndTag("style", position);
            if (close < 0) ErrorAt(source.Length, "EOF in style RAWTEXT.");
            styles.Add(new CssCompiler.InlineStyleSource(contentStart, source[contentStart..close]));
            position = close;
            ConsumeRawEndTag("style");
            return;
        }
        if (name == "link")
        {
            if (root is not null || stack.Count != 0) FailAt(start, "link is supported only before the root div.");
            if (!attrs.TryGetValue("rel", out var relation) || !relation.Value.Equals("stylesheet", StringComparison.OrdinalIgnoreCase))
                FailAt(relation?.Offset ?? start, "A leading link must use rel=\"stylesheet\".");
            if (!attrs.TryGetValue("href", out var href)) FailAt(start, "A stylesheet link requires href.");
            foreach (var attribute in attrs)
                if (attribute.Key is not ("rel" or "href")) FailAt(attribute.Value.Offset, $"Unsupported stylesheet link attribute '{attribute.Key}'.");
            if (string.IsNullOrWhiteSpace(href!.Value)) FailAt(href.Offset, "A stylesheet link href must not be blank.");
            styles.Add(new CssCompiler.LinkedStyleSource(href.Value, href.Offset));
            return;
        }
        if (!Supported(name) && !HtmlUiCompiler.IsNamedElementName(name)) FailAt(start, $"Unsupported element <{name}>.");
        if (name == "summary")
        {
            if (stack.Count == 0 || stack[^1].Name != "details")
                FailAt(start, "A <summary> must be a direct child of <details>.");
            var details = stack[^1];
            if (details.Summary is not null)
                FailAt(start, "A <details> can contain only one <summary>.");
            if (details.Content.Any(part => part is HtmlUiCompiler.Element ||
                part is HtmlUiCompiler.TextPart text && !text.Value.All(Space)))
                FailAt(start, "A <summary> must precede the body of <details>.");
            if (attrs.Count != 0 && !(wrapperDefinition && attrs.Count == 1 && attrs.ContainsKey("gubb-param")))
                FailAt(attrs.Values.First().TokenOffset, "A <summary> cannot have attributes.");
        }
        if (name == "legend")
        {
            if (stack.Count == 0 || stack[^1].Name != "fieldset")
                FailAt(start, "A <legend> must be a direct child of <fieldset>.");
            var fieldset = stack[^1];
            if (fieldset.Legend is not null)
                FailAt(start, "A <fieldset> can contain only one leading <legend>.");
            if (fieldset.Content.Any(part => part is not HtmlUiCompiler.TextPart text || !text.Value.All(Space)))
                FailAt(start, "A <legend> must precede the body of <fieldset>.");
            if (attrs.Count != 0)
                FailAt(attrs.Values.First().TokenOffset, "A <legend> cannot have attributes.");
        }
        if ((name is "dt" or "dd") && (stack.Count == 0 || stack[^1].Name != "dl"))
            FailAt(start, $"<{name}> must be a direct child of dl.");
        if (name == "figcaption" && (stack.Count == 0 || stack[^1].Name != "figure"))
            FailAt(start, "<figcaption> must be a direct child of figure.");
        StockControlTag? stock = null;
        if (name.StartsWith("gubb-", StringComparison.Ordinal) && name is not ("gubb-column" or "gubb-item-template"))
        {
            if (!StockControlTags.TryGet(name, out var control))
                FailAt(start, $"Unknown reserved Gubb control <{name}>.");
            stock = control;
        }
        string host = stock?.HostTag ?? name;

        if (++elementCount > 512) FailAt(start, "The document exceeds 512 elements.");
        if (stack.Count >= 2 && stack[^1].Name == "p" && IsParagraphContainer(stack[^2].StockTag?.HostTag ?? stack[^2].Name) &&
            host is "p" or "div" or "section" or "article" or "main" or "header" or "footer" or "nav" or "aside" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "hr")
        {
            stack[^1].EndOffset = start;
            stack[^1].EndBoundary = HtmlUiCompiler.EndBoundaryKind.OmittedEndTag;
            stack[^1].EndBoundaryOffset = start;
            stack.RemoveAt(stack.Count - 1);
        }
        if (host == "button" && stack.Any(item => (item.StockTag?.HostTag ?? item.Name) == "button"))
            ErrorAt(start, "A button cannot be nested in a button.");
        if (IsHeading(name) && stack.Any(item => IsHeading(item.Name))) ErrorAt(start, "A heading cannot be nested in an open heading.");
        if (root is null)
        {
            if (name != "div" && !(wrapperDefinition && name == "details"))
                FailAt(start, "The root element must be div.");
            root = new(name, start);
        }
        else if (stack.Count == 0 || rootClosed) FailAt(start, "Only one root div is supported.");
        bool isVoid = name is "input" or "br" or "hr" or "col" or "img";
        if (isVoid)
        {
            if (selfClosing) { /* HTML void element */ }
        }
        else if (selfClosing) ErrorAt(start, $"Self-closing syntax is not acknowledged for <{name}>.");
        var element = root is not null && root.Offset == start ? root : new(name, start);
        element.StockTag = stock;
        if (name == "summary")
            stack[^1].Summary = element; // Keep the header out of the authored body child list, including for Designer edits.
        else if (name == "legend")
            stack[^1].Legend = element; // Keep the caption outside authored body child ordinals.
        else if (element != root)
            stack[^1].Content.Add(element);
        element.Attributes = attrs;
        element.StartTagEndOffset = position;
        if (isVoid)
        {
            element.EndOffset = position;
            element.EndBoundary = HtmlUiCompiler.EndBoundaryKind.VoidElement;
            element.EndBoundaryOffset = position;
        }
        if (!isVoid)
        {
            if (stack.Count >= 32) FailAt(start, "Nesting exceeds 32 elements.");
            stack.Add(element);
            if (name == "textarea")
            {
                int contentStart = position;
                int close = FindRawEndTag("textarea", contentStart);
                if (close < 0) ErrorAt(source.Length, "EOF in textarea RCDATA.");
                if (contentStart < close)
                {
                    string raw = source[contentStart..close];
                    string text = Decode(raw, false, contentStart, false, out _);
                    if (text.StartsWith('\n')) text = text[1..];
                    if (text.Length != 0) element.Content.Add(new HtmlUiCompiler.TextPart(text, contentStart, close - contentStart));
                }
                position = close;
                ConsumeRawEndTag("textarea");
                element.EndOffset = position;
                element.EndTagOffset = close;
                element.EndTagLength = position - close;
                element.EndBoundary = HtmlUiCompiler.EndBoundaryKind.ExplicitEndTag;
                element.EndBoundaryOffset = position;
                stack.RemoveAt(stack.Count - 1);
            }
        }
    }

    void EndTag()
    {
        state = TokenizerState.EndTagOpen;
        int start = position; position += 2; int nameAt = position;
        state = TokenizerState.TagName;
        while (position < source.Length && !Space(source[position]) && source[position] != '>') position++;
        if (nameAt == position) ErrorAt(start, "Missing end tag name.");
        string name = Fold(source[nameAt..position]);
        while (position < source.Length && Space(source[position])) position++;
        if (position >= source.Length) ErrorAt(source.Length, "EOF in end tag.");
        if (source[position] != '>') ErrorAt(position, "Malformed end tag.");
        position++;
        if (name is "input" or "br" or "hr" or "col" or "img" or "link") ErrorAt(start, $"Void element {name} must not have an end tag.");
        if (stack.Count >= 2 && stack[^1].Name == "p" && IsParagraphContainer(stack[^2].StockTag?.HostTag ?? stack[^2].Name) && stack[^2].Name == name)
        {
            stack[^1].EndOffset = start;
            stack[^1].EndBoundary = HtmlUiCompiler.EndBoundaryKind.OmittedEndTag;
            stack[^1].EndBoundaryOffset = start;
            stack.RemoveAt(stack.Count - 1);
        }
        int found = stack.FindLastIndex(item => item.Name == name);
        if (found < 0) ErrorAt(start, $"Unmatched end tag </{name}>.");
        if (IsHeading(name) && stack[^1].Name != name) ErrorAt(start, "Heading end tag does not match the open heading.");
        if (stack[^1].Name != name) ErrorAt(start, $"End tag </{name}> does not match open <{stack[^1].Name}>.");
        if (name == "details" && stack[^1].Summary is null)
            FailAt(stack[^1].Offset, "A <details> requires one leading <summary>.");
        stack[^1].EndOffset = position;
        stack[^1].EndTagOffset = start;
        stack[^1].EndTagLength = position - start;
        stack[^1].EndBoundary = HtmlUiCompiler.EndBoundaryKind.ExplicitEndTag;
        stack[^1].EndBoundaryOffset = position;
        stack.RemoveAt(stack.Count - 1);
        if (stack.Count == 0) rootClosed = true;
    }

    static bool IsParagraphContainer(string name) => name is "div" or "section" or "article" or "main" or "header" or "footer" or "nav" or "aside";

    static bool IsHeading(string name) => name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6";

    void Text()
    {
        state = TokenizerState.Data;
        int start = position;
        bool rawText = stack.Count > 0 && stack[^1].Name is "style";
        if (rawText) { ErrorAt(start, "Nested style content is unsupported."); }
        while (position < source.Length && source[position] != '<' && source[position] != '\0') position++;
        if (position == start && source[position] == '\0') ErrorAt(position, "NUL is not allowed in HTML source.");
        if (position == start) return;
        string raw = source[start..position];
        string decoded = Decode(raw, false, start, false, out _);
        if (stack.Count == 0)
        {
            if (!decoded.All(Space)) ErrorAt(start, "Only whitespace may appear outside the root div.");
            return;
        }
        var owner = stack[^1];
        if (owner.Name is "input" or "br" or "hr" or "col" or "img") ErrorAt(start, $"Void element {owner.Name} cannot contain text.");
        if (owner.Name == "pre" && owner.Content.Count == 0 && decoded.StartsWith('\n')) decoded = decoded[1..];
        owner.Content.Add(new HtmlUiCompiler.TextPart(decoded, start, position - start));
    }

    void Comment()
    {
        int start = position; position += 4;
        if (stack.Count > 0) stack[^1].Content.Add(new CommentBoundary(start));
        state = TokenizerState.CommentStart;
        while (position < source.Length)
        {
            char ch = source[position];
            if (ch == '\0') ErrorAt(position, "NUL in comment is a parse error.");
            switch (state)
            {
                case TokenizerState.CommentStart:
                    if (ch == '-') { state = TokenizerState.CommentStartDash; position++; }
                    else if (ch == '>') ErrorAt(position, "Abrupt closing of an empty comment is a parse error.");
                    else state = TokenizerState.Comment;
                    break;
                case TokenizerState.CommentStartDash:
                    if (ch == '-') { state = TokenizerState.CommentEnd; position++; }
                    else if (ch == '>') ErrorAt(position, "Abrupt closing of an empty comment is a parse error.");
                    else state = TokenizerState.Comment;
                    break;
                case TokenizerState.Comment:
                    if (ch == '<') { state = TokenizerState.CommentLessThan; position++; }
                    else if (ch == '-') { state = TokenizerState.CommentEndDash; position++; }
                    else position++;
                    break;
                case TokenizerState.CommentLessThan:
                    if (ch == '!') { state = TokenizerState.CommentLessThanBang; position++; }
                    else if (ch == '<') position++;
                    else state = TokenizerState.Comment;
                    break;
                case TokenizerState.CommentLessThanBang:
                    if (ch == '-') { state = TokenizerState.CommentLessThanBangDash; position++; }
                    else state = TokenizerState.Comment;
                    break;
                case TokenizerState.CommentLessThanBangDash:
                    if (ch == '-') { state = TokenizerState.CommentLessThanBangDashDash; position++; }
                    else state = TokenizerState.CommentEndDash;
                    break;
                case TokenizerState.CommentLessThanBangDashDash:
                    if (ch == '>') state = TokenizerState.CommentEnd;
                    else ErrorAt(position, "Nested comment is a parse error.");
                    break;
                case TokenizerState.CommentEndDash:
                    if (ch == '-') { state = TokenizerState.CommentEnd; position++; }
                    else state = TokenizerState.Comment;
                    break;
                case TokenizerState.CommentEnd:
                    if (ch == '>') { position++; state = TokenizerState.Data; return; }
                    if (ch == '!') { state = TokenizerState.CommentEndBang; position++; }
                    else if (ch == '-') position++;
                    else state = TokenizerState.Comment;
                    break;
                case TokenizerState.CommentEndBang:
                    if (ch == '>') ErrorAt(position, "Incorrectly closed comment is a parse error.");
                    if (ch == '-') { state = TokenizerState.CommentEndDash; position++; }
                    else state = TokenizerState.Comment;
                    break;
            }
        }
        ErrorAt(source.Length, "EOF in comment.");
    }

    void ValidateInput()
    {
        for (int i = 0; i < source.Length; i++)
        {
            int scalar = source[i];
            if (char.IsHighSurrogate(source[i]))
            {
                if (i + 1 >= source.Length || !char.IsLowSurrogate(source[i + 1])) ErrorAt(i, "Unpaired UTF-16 high surrogate.");
                scalar = char.ConvertToUtf32(source[i], source[++i]);
            }
            else if (char.IsLowSurrogate(source[i])) ErrorAt(i, "Unpaired UTF-16 low surrogate.");
            if (scalar == 0 || scalar is >= 1 and <= 8 or 11 or >= 14 and <= 31 or >= 0x7f and <= 0x9f)
                ErrorAt(i, "Control character in HTML input is a parse error.");
            if (scalar is >= 0xfdd0 and <= 0xfdef || (scalar & 0xffff) is 0xfffe or 0xffff)
                ErrorAt(i, "Unicode noncharacter in HTML input is a parse error.");
        }
    }

    void ConsumeRawEndTag(string name)
    {
        int at = position;
        position += 2;
        if (position + name.Length > source.Length || !source.AsSpan(position, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) ErrorAt(at, "Invalid raw-text end tag.");
        position += name.Length;
        while (position < source.Length && Space(source[position])) position++;
        if (position < source.Length && source[position] == '/') ErrorAt(position, "Self-closing flag on an end tag is a parse error.");
        if (position >= source.Length) ErrorAt(source.Length, "EOF in RAWTEXT end tag.");
        if (source[position] != '>') ErrorAt(position, "Malformed raw-text end tag.");
        position++;
    }

    int FindRawEndTag(string name, int from)
    {
        state = TokenizerState.RawText;
        for (int i = from; i + name.Length + 2 < source.Length; i++)
            if (source[i] == '<' && source[i + 1] == '/' && source.AsSpan(i + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase) && (Space(source[i + name.Length + 2]) || source[i + name.Length + 2] is '/' or '>')) return i;
        return -1;
    }

    static readonly Lazy<Dictionary<string, string>> NamedEntities = new(LoadEntities);
    static int MaximumEntityLength;

    static Dictionary<string, string> LoadEntities()
    {
        using var stream = typeof(OwnedHtmlFragmentParser).Assembly.GetManifestResourceStream("Gubb.Html.HtmlEntities.json") ?? throw new InvalidOperationException("Embedded HTML named-reference data is missing.");
        using var document = System.Text.Json.JsonDocument.Parse(stream);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            entries.Add(property.Name, property.Value.GetProperty("characters").GetString()!);
            MaximumEntityLength = Math.Max(MaximumEntityLength, property.Name.Length);
        }
        return entries;
    }

    string Decode(string raw, bool attribute, int offset, bool trackOffsets, out int[]? offsets)
    {
        offsets = null;
        if (raw.AsSpan().IndexOfAny('&', '\r') < 0) return raw;

        var result = new StringBuilder(raw.Length);
        List<int>? sourceOffsets = trackOffsets ? new List<int>(raw.Length + 1) : null;
        void Append(char value, int sourceOffset) { result.Append(value); sourceOffsets?.Add(sourceOffset); }
        void AppendString(string value, int sourceOffset) { result.Append(value); if (sourceOffsets is not null) for (int unit = 0; unit < value.Length; unit++) sourceOffsets.Add(sourceOffset); }
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '\r') { Append('\n', i); if (i + 1 < raw.Length && raw[i + 1] == '\n') i++; continue; }
            if (ch != '&') { Append(ch, i); continue; }
            if (i + 1 < raw.Length && raw[i + 1] == '#')
            {
                int p = i + 2; bool hex = p < raw.Length && raw[p] is 'x' or 'X'; if (hex) p++;
                int digitStart = p; while (p < raw.Length && (hex ? Uri.IsHexDigit(raw[p]) : raw[p] is >= '0' and <= '9')) p++;
                if (p == digitStart) ErrorAt(offset + i, "No digits after numeric character reference marker.");
                string digits = raw[digitStart..p];
                uint scalar;
                try { scalar = Convert.ToUInt32(digits, hex ? 16 : 10); } catch (OverflowException) { scalar = 0x110000; }
                if (p >= raw.Length || raw[p] != ';') ErrorAt(offset + i, "Numeric character reference is missing its semicolon.");
                p++;
                if (scalar == 0 || scalar == 13 || scalar > 0x10ffff || scalar is >= 0xd800 and <= 0xdfff ||
                    scalar is >= 1 and <= 8 or 11 or >= 14 and <= 31 or >= 0x7f and <= 0x9f ||
                    scalar is >= 0xfdd0 and <= 0xfdef || (scalar & 0xffff) is 0xfffe or 0xffff)
                    ErrorAt(offset + i, "Invalid or disallowed numeric character reference.");
                AppendString(char.ConvertFromUtf32((int)scalar), i); i = p - 1; continue;
            }
            string? match = null; string? value = null;
            if (i + 1 >= raw.Length || !char.IsAsciiLetterOrDigit(raw[i + 1])) { Append('&', i); continue; }
            var entityData = NamedEntities.Value;
            int available = Math.Min(MaximumEntityLength, raw.Length - i);
            for (int length = available; length > 1; length--)
            {
                if (!entityData.TryGetValue(raw.Substring(i, length), out value)) continue;
                match = raw.Substring(i, length);
                break;
            }
            if (match is null)
            {
                int nameEnd = i + 1;
                while (nameEnd < raw.Length && char.IsAsciiLetterOrDigit(raw[nameEnd])) nameEnd++;
                if (nameEnd > i + 1 && nameEnd < raw.Length && raw[nameEnd] == ';') ErrorAt(offset + i, "Unknown named character reference.");
                Append('&', i); continue;
            }
            bool semicolon = match.EndsWith(';'); int after = i + match.Length;
            if (attribute && !semicolon && after < raw.Length && (char.IsAsciiLetterOrDigit(raw[after]) || raw[after] == '=')) { Append('&', i); continue; }
            if (!semicolon) ErrorAt(offset + i, "Named character reference is missing its semicolon.");
            AppendString(value!, i); i = after - 1;
        }
        if (sourceOffsets is not null)
        {
            sourceOffsets.Add(raw.Length);
            bool identity = result.Length == raw.Length;
            for (int unit = 0; identity && unit < result.Length; unit++) identity = sourceOffsets[unit] == unit;
            if (!identity) offsets = sourceOffsets.ToArray();
        }
        return result.ToString();
    }
    static bool Supported(string name) => name is "div" or "section" or "article" or "main" or "header" or "footer" or "nav" or "aside" or "blockquote" or "ul" or "ol" or "li" or "p" or "pre" or "code" or "span" or "a" or "br" or "hr" or "img" or "label" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "input" or "button" or "progress" or "textarea" or "select" or "option" or "form" or "kbd" or "samp" or "dl" or "dt" or "dd" or "figure" or "figcaption" or "table" or "colgroup" or "col" or "thead" or "tbody" or "tfoot" or "tr" or "td" or "th" or "details" or "summary" or "fieldset" or "legend";
    static bool IsAsciiAlpha(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    static bool Space(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';
    static string Fold(string value) => string.Create(value.Length, value, (chars, text) => { for (int i = 0; i < chars.Length; i++) chars[i] = text[i] is >= 'A' and <= 'Z' ? (char)(text[i] + 32) : text[i]; });
    bool Starts(string value) => source.AsSpan(position).StartsWith(value, StringComparison.Ordinal);
    void Error(string message) => ErrorAt(position, message);
    void ErrorAt(int offset, string message) => parseError(offset, message);
    void FailAt(int offset, string message) => fail(offset, message);
}
