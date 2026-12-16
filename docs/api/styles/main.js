// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

document.addEventListener("click", event => {
  const link = event.target.closest("a.skip-link[href='#content']");
  if (!link) return;

  document.querySelector("main#content[tabindex='-1']")?.focus();
});

collapseInheritedMembers();
adaptDocFxSearchQueries();

function collapseInheritedMembers() {
  document.querySelectorAll(".inheritedMembers").forEach(section => {
    const heading = section.querySelector(":scope > h5");
    if (!heading) return;

    const details = document.createElement("details");
    details.className = "api-inherited-members";
    const summary = document.createElement("summary");
    if (heading.id) summary.id = heading.id;
    summary.textContent = heading.textContent.trim() || "Inherited Members";
    const members = document.createElement("div");
    members.className = "api-inherited-member-links";

    for (const child of Array.from(section.childNodes)) {
      if (child !== heading) members.append(child);
    }

    details.append(summary, members);
    section.replaceWith(details);
  });
}

function adaptDocFxSearchQueries() {
  const searchField = document.getElementById("search-query");
  const relativePath = document.querySelector("meta[property='docfx:rel']")?.content;
  if (!searchField || relativePath === undefined || !window.Worker) return;

  searchField.addEventListener("input", () => {
    if (searchField.value === "") window.jQuery(searchField).trigger("keyup");
  });

  const NativeWorker = window.Worker;
  const searchWorkerPath = relativePath + "styles/search-worker.min.js";
  // DocFX's query parser keeps dots inside a term, while its index splits API-name dots.
  window.Worker = new Proxy(NativeWorker, {
    construct(workerConstructor, args, newTarget) {
      if (args[0] !== searchWorkerPath) return Reflect.construct(workerConstructor, args, newTarget);

      window.Worker = NativeWorker;
      const worker = Reflect.construct(workerConstructor, args, workerConstructor);
      const postMessage = worker.postMessage.bind(worker);
      worker.postMessage = (message, ...options) => {
        if (message && typeof message.q === "string") {
          const query = message.q.replace(/([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+)/g, value => value.replace(/\./g, " "));
          return postMessage({ ...message, q: query }, ...options);
        }
        return postMessage(message, ...options);
      };
      return worker;
    }
  });
}
