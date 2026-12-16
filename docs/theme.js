(function () {
  const storageKey = "gubb-docs-theme";
  const root = document.documentElement;
  const scriptUrl = document.currentScript && document.currentScript.src
    ? new URL(document.currentScript.src)
    : new URL("theme.js", document.baseURI);
  const docsRoot = new URL(".", scriptUrl);
  const isFileReview = location.protocol === "file:";

  function readStoredTheme() {
    try {
      return localStorage.getItem(storageKey);
    } catch {
      return null;
    }
  }

  function setThemeQuery(url, theme) {
    url.searchParams.delete("theme");
    if (theme === "light") url.searchParams.set("theme", "light");
  }

  function applyTheme(theme) {
    root.dataset.theme = theme;
    const meta = document.querySelector('meta[name="color-scheme"]');
    if (meta) meta.content = theme === "light" ? "light dark" : "dark light";

    const toggle = document.querySelector(".theme-toggle");
    if (toggle) toggle.setAttribute("aria-pressed", String(theme === "light"));

  }

  function rememberTheme(theme) {
    if (isFileReview) {
      const current = new URL(location.href);
      setThemeQuery(current, theme);
      try {
        history.replaceState(history.state, "", current.href);
      } catch {
        // Link updates still carry the selection if the file URL cannot be rewritten.
      }
      updateFileLinks(theme);
      return;
    }

    try {
      localStorage.setItem(storageKey, theme);
    } catch {
      // Keep the current page usable when storage is disabled.
    }
  }

  function isDocsHtml(url) {
    if (url.protocol !== "file:" || !url.pathname.toLowerCase().endsWith(".html")) return false;
    return url.host === docsRoot.host && url.pathname.toLowerCase().startsWith(docsRoot.pathname.toLowerCase());
  }

  function updateFileLink(link, theme) {
    if (link.hasAttribute("download")) return;
    const raw = link.getAttribute("href");
    if (!raw || raw.startsWith("#")) return;
    let url;
    try {
      url = new URL(raw, location.href);
    } catch {
      return;
    }
    if (!isDocsHtml(url) || url.pathname === location.pathname) return;
    setThemeQuery(url, theme);
    link.href = url.href;
  }

  function updateFileLinks(theme) {
    document.querySelectorAll("a[href]").forEach(link => updateFileLink(link, theme));
  }

  let initialTheme;
  if (isFileReview) {
    initialTheme = new URL(location.href).searchParams.get("theme");
  } else {
    initialTheme = readStoredTheme();
  }
  if (initialTheme !== "light" && initialTheme !== "dark") initialTheme = "dark";
  applyTheme(initialTheme);

  function initialiseControl() {
    const guides = document.querySelector(".guide-menu");
    if (guides) {
      const narrow = window.matchMedia("(max-width: 700px)");
      guides.open = !narrow.matches;
      narrow.addEventListener("change", () => { guides.open = !narrow.matches; });
    }

    const header = document.querySelector("header.site-header");
    if (!header) return;

    const toggle = document.createElement("button");
    toggle.className = "theme-toggle";
    toggle.type = "button";
    toggle.textContent = "Light mode";
    toggle.setAttribute("aria-pressed", String(root.dataset.theme === "light"));
    header.append(toggle);
    toggle.addEventListener("click", () => {
      const theme = root.dataset.theme === "light" ? "dark" : "light";
      applyTheme(theme);
      rememberTheme(theme);
    });

    if (isFileReview) updateFileLinks(root.dataset.theme);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", initialiseControl, { once: true });
  } else {
    initialiseControl();
  }

  document.addEventListener("click", event => {
    const link = event.target && event.target.closest ? event.target.closest("a[href]") : null;
    if (link && isFileReview) updateFileLink(link, root.dataset.theme || "dark");
  });
}());
