# Site maps

A site map follows a site's links and maps every page it reaches: which pages link where, how many clicks each is from
the start, and what's wrong on each one. It's for checking navigation and accessibility, not for testing security: it
only follows links a visitor can see and click, and never guesses addresses, submits forms or presses buttons.

In the demo, open **Practice shop site map** in the Pinmeld tour product: a map of the
[practice shop](https://pinmeld.online/try/shop/), a pretend outdoor shop with a few problems hidden on purpose.
It signs in with the shop's practice account, so its account and order pages are mapped too: see how under
**On the server**.
Visitors can't map sites in the demo, but everything else on the map is there to try.

## What a map shows

- **The diagram:** one card per route, laid out left to right by clicks from the start page. Pages whose addresses differ
  only by a slug, like `/product/trail-runner-2/` and `/product/road-racer/`, are one route, `/product/:slug`, and only
  a few of them are opened. Each card is the page's skeleton (its regions, headings, text, links, buttons and fields,
  with no styles or screenshots), with problems outlined in red (errors) and amber (warnings).
- **The page panel:** click a card to see its page large, its problems, how long it took to load and where it links.
  Click a problem to find it in the skeleton, read how to fix it, **Comment** on it (the comment is pinned to the
  element on the live page), or **Go to** it: the page opens scrolled to the element, outlined. Pages that links reached
  with a query, like `?colour=blue`, list the addresses they were found at.
- **Report:** totals, the accessibility rules broken across the site, the pages with the most problems, and broken
  links, pages buried deep, things only a mouse can click, and pages in sitemap.xml that nothing links to.
- **Changes:** compares a run with an earlier one: routes added and gone, pages newly broken or fixed, new and resolved
  problems.

## Checks

- **Accessibility:** [axe-core](https://github.com/dequelabs/axe-core) checks every page against WCAG 2.2 A and AA, and
  the skeleton adds its own checks: a missing h1, skipped heading levels, fields labelled only by a placeholder, buttons
  with no name.
- **Keyboard:** things that look clickable but can't be reached with the keyboard.
- **Links:** pages that answer with an error, and pages that send visitors to another site.
- **Speed:** load timings for every page, and a **Full audit** with Google's PageSpeed Insights for public pages.

## Running a map

- **From the extension:** **Map this site** in the toolbar menu crawls the site in your own browser, so pages you're
  signed in to work. It opens a window of its own and reads one page at a time, about one a second.
- **On the server:** from **On the server** on the map, now or on a schedule, signed in with a test account or a
  sign-in header. The site has to publish the map's line at `/.well-known/pinmeld.txt` first, to show it wants to be
  crawled (hosted sites don't need it). The server's crawler keeps away from private networks.
- Either way it stays on the one site, keeps to robots.txt, and skips links that look like actions (sign out, delete).

## Grouping routes

When the crawl can't tell that part of an address is a slug (three help topics look like three different pages),
choose **Group … as one route** on the card's panel (or **Show separately** to undo a grouping). The choice is kept on
the map as a rule, so it applies to every run.
The practice shop's map has two: categories and help topics.

## Who can do what

| | Viewer | Commenter and above |
|---|---|---|
| Look at maps, reports and changes | ✓ | ✓ |
| Comment on a problem | | ✓ |
| Run a map, audit a page, group routes | | ✓ |

Site maps can be turned off under Admin → Features. See [Administering a server](15-admin.md).

#guide
