(() => {
  "use strict";

  const expressions = {
    markup: /<!--[\s\S]*?-->|<\/?[A-Za-z][\w:-]*|\/?>|[A-Za-z_:][\w:.-]*(?=\s*=)|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'/g,
    css: /\/\*[\s\S]*?\*\/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|#[0-9a-fA-F]{3,8}\b|\b\d+(?:\.\d+)?(?:px|em|rem|vh|vw|%|ms|s)?\b|@[A-Za-z_-][\w-]*|--?[A-Za-z_-][\w-]*|[.#][A-Za-z_-][\w-]*|::?[A-Za-z_-][\w-]*|[A-Za-z_-][\w-]*(?=\s*:)|[{}:;,()]/g,
    csharp: /\/\/[^\r\n]*|\/\*[\s\S]*?\*\/|@"(?:""|[^"])*"|\$?"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\b\d+(?:\.\d+)?(?:[fFdDmMuUlL]+)?\b|[A-Za-z_]\w*|[\[\]{}().,;:?<>+\-*/=]/g,
    shell: /#[^\r\n]*|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|--?[A-Za-z][\w-]*|\b\d+(?:\.\d+)?\b|[A-Za-z_][\w.-]*|[\\/.:=]/g
  };
  const csharpKeywords = new Set(("abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get global if implicit in int interface internal is lock long namespace new null object operator out override params partial private protected public readonly ref return sbyte sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile while").split(" "));
  const cssKeywords = new Set(["important", "inherit", "initial", "unset", "revert", "none", "auto", "block", "inline", "flex", "grid", "table", "column", "row", "center", "solid", "transparent"]);
  const knownTypes = new Set(("Action AddressModel Button CancellationToken CustomContentMeasurement CustomControl CustomControlMeasureInput CustomControlPaintInput CustomDrawingBuilder Dictionary EventHandler EventHandler EventArgs FormBindings GubbApplication GubbForm IDisposable INotifyPropertyChanged Label LogicalBounds OrderModel PropertyChangedEventHandler PropertyChangedEventArgs IReadOnlyDictionary IReadOnlyList SearchField Stream StyleSheet TextBox UiContextOptions UiElement UiFrameMode UiMessageBoxOptions UiMessageBoxKind UiPromptStartResult UiRoot UiThemeOptions UiThemeMode UiWindow UiWindowOptions").split(" "));
  const classNames = /(?:^|\s)language-(html|xml|css|csharp|cs|javascript|js|shell|bash|powershell|text)(?:\s|$)/i;

  function languageOf(code, source) {
    const tagged = code.className.match(classNames);
    if (tagged) {
      const name = tagged[1].toLowerCase();
      if (name === "html" || name === "xml") return "markup";
      if (name === "css") return "css";
      if (name === "csharp" || name === "cs") return "csharp";
      if (name === "shell" || name === "bash" || name === "powershell") return "shell";
      return null;
    }
    const trimmed = source.trimStart();
    if (/^<!--|^<\/?[A-Za-z][\w:-]*(?:\s|>|\/)/.test(trimmed)) return "markup";
    if (/^[.#@A-Za-z_-][^{]*\{/.test(trimmed) && /(?:display|color|width|height|padding|margin|font-)/.test(trimmed)) return "css";
    if (/^(?:using\s|namespace\s|public\s|private\s|static\s|var\s|Gubb\.|dotnet\s)/.test(trimmed)) {
      return /^\s*(?:dotnet|Gubb\.Designer)/.test(trimmed) ? "shell" : "csharp";
    }
    return null;
  }

  function languageLabel(language) {
    return language === "markup" ? "HTML / XML" :
      language === "csharp" ? "C#" : language === "css" ? "CSS" : "Command";
  }

  function tokenClass(language, token, source, offset) {
    if (language === "markup") {
      if (token.startsWith("<!--")) return "tok-comment";
      if (token[0] === "<" && token !== ">" && token !== "/>") return "tok-tag";
      if (/^(?:["'])/.test(token)) return "tok-string";
      if (/^[A-Za-z_:][\w:.-]*$/.test(token)) return "tok-attr";
      return "tok-punctuation";
    }
    if (language === "css") {
      if (token.startsWith("/*")) return "tok-comment";
      if (/^(?:["'])/.test(token)) return "tok-string";
      if (/^(?:#|--|\d|@)/.test(token)) return /^#[0-9a-f]/i.test(token) || /^\d/.test(token) ? "tok-number" : "tok-property";
      if (/^[.#:]/.test(token)) return "tok-type";
      if (/^[A-Za-z_-]/.test(token)) return cssKeywords.has(token.toLowerCase()) ? "tok-keyword" : "tok-property";
      return "tok-punctuation";
    }
    if (language === "shell") {
      if (token[0] === "#") return "tok-comment";
      if (/^(?:["'])/.test(token)) return "tok-string";
      if (/^--?/.test(token)) return "tok-keyword";
      if (/^\d/.test(token)) return "tok-number";
      return "tok-type";
    }
    if (token.startsWith("//") || token.startsWith("/*")) return "tok-comment";
    if (/^(?:\$?@?"|')/.test(token)) return "tok-string";
    if (/^\d/.test(token)) return "tok-number";
    if (csharpKeywords.has(token)) return "tok-keyword";
    if (knownTypes.has(token) || /^[A-Z][A-Za-z0-9_]*$/.test(token)) return "tok-type";
    if (source[offset - 1] === ".") return "tok-property";
    if (/^[{}()[\].,;:?<>+\-*/=]$/.test(token)) return "tok-punctuation";
    return "";
  }

  function appendText(fragment, value) {
    if (value) fragment.appendChild(document.createTextNode(value));
  }

  function highlight(code) {
    if (code.dataset.highlight === "manual" || code.dataset.highlighted === "true") return;
    const source = code.textContent;
    const language = languageOf(code, source);
    if (!language) return;
    const expression = expressions[language];
    const fragment = document.createDocumentFragment();
    let cursor = 0;
    for (const match of source.matchAll(expression)) {
      const token = match[0];
      const offset = match.index;
      appendText(fragment, source.slice(cursor, offset));
      const className = tokenClass(language, token, source, offset);
      if (className) {
        const span = document.createElement("span");
        span.className = className;
        span.appendChild(document.createTextNode(token));
        fragment.appendChild(span);
      } else {
        appendText(fragment, token);
      }
      cursor = offset + token.length;
    }
    appendText(fragment, source.slice(cursor));
    code.replaceChildren(fragment);
    code.dataset.highlighted = "true";
    const pre = code.parentElement;
    if (pre && pre.tagName === "PRE" && !pre.querySelector(".code-language")) {
      const caption = document.createElement("span");
      caption.className = "code-language";
      caption.textContent = languageLabel(language);
      pre.insertBefore(caption, code);
    }
  }

  document.querySelectorAll("pre > code").forEach(highlight);
})();