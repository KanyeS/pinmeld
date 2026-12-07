import { CATEGORIES, categoryOf, HELP, type HelpPage, PRODUCTS, type Product, SEARCHES, SHOP_NAME } from "./catalog";

/**
 * The practice shop's pages, made when the site is built (vite.config.ts writes them to dist/try/shop/…, and serves them
 * in `vite dev`): plain HTML with a stylesheet and a little script from public/try/shop/.
 *
 * Like a real shop, it has a few problems on purpose, for practising comments and for site maps to find: an image without
 * alt text, a select without a label, an icon-only button without a name, colour swatches only a mouse can use, a field
 * labelled only by its placeholder, skipped heading levels, a page without an h1, low-contrast text, and a link to a
 * help page that doesn't exist. Links with a query (colours, searches, a newsletter link with tracking parameters) show
 * how site maps keep pages without their query.
 */

export const SHOP = "/try/shop/";

export interface ShopPage {
  /** Where it's served, ending in a slash. */
  path: string;
  html: string;
}

const money = (dollars: number) => `$${dollars}`;
const productUrl = (p: Product, colour?: string) =>
  `${SHOP}product/${p.slug}/${colour ? `?colour=${encodeURIComponent(colour)}` : ""}`;
const categoryUrl = (slug: string) => `${SHOP}category/${slug}/`;
const helpUrl = (slug: string) => `${SHOP}help/${slug}/`;
const searchUrl = (q: string) => `${SHOP}search/?q=${encodeURIComponent(q)}`;

/** Every page of the shop. */
export function shopPages(): ShopPage[] {
  return [
    { path: SHOP, html: home() },
    ...CATEGORIES.map((c) => ({ path: categoryUrl(c.slug), html: category(c.slug) })),
    ...PRODUCTS.map((p) => ({ path: `${SHOP}product/${p.slug}/`, html: product(p) })),
    ...HELP.map((h) => ({ path: helpUrl(h.slug), html: help(h) })),
    { path: `${SHOP}search/`, html: search() },
    { path: `${SHOP}basket/`, html: basket() },
  ];
}

/** The file a page is written to in dist/. */
export function fileOf(path: string): string {
  return `${path.replace(/^\//, "")}index.html`;
}

function layout(title: string, main: string, options: { description: string; script?: string }): string {
  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<!-- Google Tag Manager (pinmeld.online only), as on the site's other pages. -->
<script async src="/metrics/?id=GTM-58ZB8MQS"></script>
<script>
  window.dataLayer = window.dataLayer || [];
  function gtag(){dataLayer.push(arguments);}
  gtag('js', new Date());
</script>
<title>${title} · ${SHOP_NAME}</title>
<meta name="description" content="${options.description}">
<meta name="robots" content="noindex">
<link rel="icon" href="/assets/icon.svg" type="image/svg+xml">
<link rel="stylesheet" href="${SHOP}shop.css">
<script src="${SHOP}shop.js" defer></script>
</head>
<body>
<aside class="practice-strip" aria-label="About this shop">
  A practice shop for trying Pinmeld: nothing here is for sale. <a href="/try/">Back to Try Pinmeld</a>
</aside>
<header class="shop-header">
  <a class="logo" href="${SHOP}">⛰️ ${SHOP_NAME}</a>
  <nav aria-label="Shop">
    ${CATEGORIES.map((c) => `<a href="${categoryUrl(c.slug)}">${c.name}</a>`).join("\n    ")}
    <a href="${SHOP}search/">Search</a>
    <a href="${helpUrl("delivery")}">Help</a>
    <a href="${SHOP}basket/" class="basket-link">Basket (<span data-basket-count>0</span>)</a>
  </nav>
</header>
<main>
${main}
</main>
<footer class="shop-footer">
  <nav aria-label="Help">
    ${HELP.map((h) => `<a href="${helpUrl(h.slug)}">${h.title}</a>`).join("\n    ")}
  </nav>
  <p>${SHOP_NAME} is made up, for practising Pinmeld. <a href="/">About Pinmeld</a></p>
</footer>
</body>
</html>
`;
}

function card(p: Product): string {
  return `<article class="card">
  <a class="picture" href="${productUrl(p)}" style="--a: ${p.tint[0]}; --b: ${p.tint[1]}" aria-label="${p.name}">${p.emoji}</a>
  <h3><a href="${productUrl(p)}">${p.name}</a></h3>
  <p class="price">${money(p.price)}${p.was ? ` <s class="was">${money(p.was)}</s>` : ""}</p>
  <p class="colours">${p.colours.map((c) => `<a class="dot dot-${c}" href="${productUrl(p, c)}" title="${c}">${c}</a>`).join(" ")}</p>
</article>`;
}

function home(): string {
  const onSale = PRODUCTS.filter((p) => p.was);
  return layout(
    "Gear for the outdoors",
    `<section class="hero">
  <img src="${SHOP}img/hero.svg" width="1200" height="360">
  <div class="hero-text">
    <h1>Gear for the long way round</h1>
    <p>Shoes, packs and tents tested on real trails.</p>
    <a class="button" href="${categoryUrl("hiking")}">Shop hiking</a>
  </div>
</section>
<h2>Shop by activity</h2>
<div class="categories">
  ${CATEGORIES.map((c) => `<a class="category" href="${categoryUrl(c.slug)}"><strong>${c.name}</strong><span>${c.blurb}</span></a>`).join("\n  ")}
</div>
<h2>On sale this week</h2>
<div class="grid">
${onSale.map(card).join("\n")}
</div>
<section class="newsletter">
  <h2>The trail letter</h2>
  <p>New gear and routes, once a month. <a href="${searchUrl("sale")}&utm_source=newsletter&utm_medium=email">See this month's picks</a></p>
  <form onsubmit="event.preventDefault(); this.querySelector('p').hidden = false">
    <input type="email" name="email" placeholder="Your email address">
    <button type="submit">Sign up</button>
    <p hidden>Thanks! (Nothing was sent: this shop is pretend.)</p>
  </form>
</section>`,
    { description: "A made-up outdoor shop for practising Pinmeld." },
  );
}

function category(slug: string): string {
  const c = CATEGORIES.find((x) => x.slug === slug)!;
  const products = PRODUCTS.filter((p) => p.category === slug);
  return layout(
    c.name,
    `<nav class="crumbs" aria-label="Breadcrumbs"><a href="${SHOP}">Home</a> › ${c.name}</nav>
<h1>${c.name}</h1>
<p class="lead">${c.blurb}</p>
<div class="toolbar">
  <span>${products.length} products</span>
  <select name="sort">
    <option>Most popular</option>
    <option>Price, low to high</option>
    <option>Price, high to low</option>
  </select>
</div>
<div class="grid">
${products.map(card).join("\n")}
</div>`,
    { description: `${c.name} gear at ${SHOP_NAME}.` },
  );
}

function product(p: Product): string {
  const c = categoryOf(p);
  const related = PRODUCTS.filter((x) => x.category === p.category && x.slug !== p.slug);
  // The camp stove's page lost its h1 in a redesign: its name is only styled to look like a heading.
  const title = p.slug === "camp-stove" ? `<div class="title">${p.name}</div>` : `<h1 class="title">${p.name}</h1>`;
  return layout(
    p.name,
    `<nav class="crumbs" aria-label="Breadcrumbs"><a href="${SHOP}">Home</a> › <a href="${categoryUrl(c.slug)}">${c.name}</a> › ${p.name}</nav>
<div class="product">
  <div class="picture big" style="--a: ${p.tint[0]}; --b: ${p.tint[1]}" aria-hidden="true">${p.emoji}</div>
  <div class="details">
    ${title}
    <p class="stars" aria-label="${p.rating} out of 5 stars">${"★".repeat(p.rating)}${"☆".repeat(5 - p.rating)} <span>${p.reviews} reviews</span></p>
    <p class="price">${money(p.price)}${p.was ? ` <s class="was">was ${money(p.was)}</s>` : ""}</p>
    <p>${p.description}</p>
    <p class="label">Colour: <span data-colour>${p.colours[0]}</span></p>
    <div class="swatches">
      ${p.colours.map((colour) => `<span class="swatch dot-${colour}" data-pick="${colour}" title="${colour}"></span>`).join("\n      ")}
    </div>
    <div class="buy">
      <button class="button" type="button" data-add="${p.slug}">Add to basket</button>
      <button class="icon-button" type="button" data-wish><svg viewBox="0 0 24 24" width="20" height="20"><path d="M12 21s-7-4.4-9.5-8.5C.6 9.3 2.4 5 6.3 5c2.1 0 3.4 1.2 4.2 2.4h3c.8-1.2 2.1-2.4 4.2-2.4 3.9 0 5.7 4.3 3.8 7.5C19 16.6 12 21 12 21z" fill="none" stroke="currentColor" stroke-width="2"/></svg></button>
    </div>
    <p class="note">Free delivery over $75. <a href="${helpUrl("returns")}">60-day returns</a>.</p>
  </div>
</div>
<h2>Reviews</h2>
<p>${p.reviews} people have reviewed the ${p.name}. Reviews are pretend too.</p>
<h2>More ${c.name.toLowerCase()} gear</h2>
<div class="grid">
${related.map(card).join("\n")}
</div>`,
    { description: p.description },
  );
}

function help(h: HelpPage): string {
  const others = HELP.filter((x) => x.slug !== h.slug);
  const warranty =
    h.slug === "returns" ? `<p>Gear that's failed early? <a href="${SHOP}warranty/">Read our warranty</a>.</p>` : "";
  return layout(
    h.title,
    `<nav class="crumbs" aria-label="Breadcrumbs"><a href="${SHOP}">Home</a> › Help › ${h.title}</nav>
<h1>${h.title}</h1>
${h.body.map((p) => `<p>${p}</p>`).join("\n")}
${warranty}
<h4>Still stuck?</h4>
<p>${others.map((x) => `<a href="${helpUrl(x.slug)}">${x.title}</a>`).join(" · ")} · <a href="${SHOP}search/">Search the shop</a></p>`,
    { description: `${h.title} at ${SHOP_NAME}.` },
  );
}

function search(): string {
  return layout(
    "Search",
    `<h1>Search</h1>
<form class="search" action="${SHOP}search/">
  <label for="q">Search the shop</label>
  <input id="q" name="q" type="search">
  <button type="submit">Search</button>
</form>
<p class="popular">Popular: ${SEARCHES.map((q) => `<a href="${searchUrl(q)}">${q}</a>`).join(" · ")}</p>
<p data-results-summary>Showing everything.</p>
<div class="grid" data-results>
${PRODUCTS.map((p) => `<div data-text="${`${p.name} ${p.description} ${p.was ? "sale" : ""}`.toLowerCase()}">${card(p)}</div>`).join("\n")}
</div>`,
    { description: `Search ${SHOP_NAME}.` },
  );
}

function basket(): string {
  return layout(
    "Basket",
    `<h1>Your basket</h1>
<p data-basket-summary>Your basket is empty.</p>
<p><a class="button" href="${SHOP}">Keep shopping</a> <button type="button" data-basket-clear>Empty the basket</button></p>
<p class="note">Checkout is turned off: this shop is pretend.</p>`,
    { description: `Your basket at ${SHOP_NAME}.` },
  );
}
