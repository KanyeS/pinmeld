// The practice shop's behaviour (see src/shop/pages.ts): a basket kept in this browser, colour swatches, the wishlist
// heart, and search. Plain script, served as is.
(() => {
  const KEY = "trailhead-basket";
  const read = () => {
    try {
      return JSON.parse(localStorage.getItem(KEY) || "[]");
    } catch {
      return [];
    }
  };
  const write = (items) => localStorage.setItem(KEY, JSON.stringify(items));
  const show = () => {
    const items = read();
    for (const el of document.querySelectorAll("[data-basket-count]")) el.textContent = String(items.length);
    const summary = document.querySelector("[data-basket-summary]");
    if (summary) {
      summary.textContent = items.length
        ? `${items.length} ${items.length === 1 ? "item" : "items"}: ${items.join(", ").replaceAll("-", " ")}.`
        : "Your basket is empty.";
    }
  };

  document.addEventListener("click", (event) => {
    const target = event.target instanceof Element ? event.target : null;
    const add = target?.closest("[data-add]");
    if (add) {
      write([...read(), add.getAttribute("data-add")]);
      add.textContent = "Added ✓";
      setTimeout(() => {
        add.textContent = "Add to basket";
      }, 1500);
      show();
    }
    if (target?.closest("[data-basket-clear]")) {
      write([]);
      show();
    }
    // Swatches answer clicks only: there's no way to pick a colour from the keyboard (on purpose, for practice).
    const swatch = target?.closest("[data-pick]");
    if (swatch) {
      for (const s of document.querySelectorAll("[data-pick]")) s.classList.toggle("on", s === swatch);
      const label = document.querySelector("[data-colour]");
      if (label) label.textContent = swatch.getAttribute("data-pick");
    }
    const wish = target?.closest("[data-wish]");
    if (wish) wish.classList.toggle("on");
  });

  // A colour from the address (?colour=blue) is picked when the page opens.
  const colour = new URLSearchParams(location.search).get("colour");
  if (colour) document.querySelector(`[data-pick="${CSS.escape(colour)}"]`)?.dispatchEvent(new MouseEvent("click", { bubbles: true }));

  // Search: the results are all on the page, filtered by ?q=.
  const results = document.querySelector("[data-results]");
  if (results) {
    const q = (new URLSearchParams(location.search).get("q") || "").trim().toLowerCase();
    const input = document.querySelector("#q");
    if (input) input.value = q;
    let shown = 0;
    for (const item of results.children) {
      const match = !q || (item.getAttribute("data-text") || "").includes(q);
      item.hidden = !match;
      if (match) shown++;
    }
    const summary = document.querySelector("[data-results-summary]");
    if (summary && q) summary.textContent = `${shown} ${shown === 1 ? "result" : "results"} for “${q}”.`;
  }

  show();
})();
