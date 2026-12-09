/**
 * Links to the extension's store listings, tagged so we know which page and button sent people there.
 *
 * Each link is written in the HTML with its UTM tags (so it works without scripts): utm_source=pinmeld.online,
 * utm_medium=website, and utm_campaign naming the button. The Chrome Web Store passes those three tags to its
 * analytics (Developer Dashboard → Analytics → Page views by campaign); it doesn't report utm_content, which is why the
 * button goes in utm_campaign.
 *
 * A click also tells Google Tag Manager, as an `extension_install_click` event with the store and the button, for a
 * GTM trigger on that event.
 */

declare global {
  interface Window {
    dataLayer?: Record<string, unknown>[];
  }
}

/** The extension's Chrome Web Store listing. */
export const CHROME_STORE = "https://chromewebstore.google.com/detail/pinmeld/ijoiodhgbgfnjaogjhnbfibnagjcbhjg";

/** The store listing's address, tagged with the button that links to it. */
export function chromeStoreLink(campaign: string): string {
  const url = new URL(CHROME_STORE);
  url.searchParams.set("utm_source", "pinmeld.online");
  url.searchParams.set("utm_medium", "website");
  url.searchParams.set("utm_campaign", campaign);
  return url.href;
}

/** Sends an event to Google Tag Manager for each click on a store link (`<a data-store="chrome">`). */
export function trackStoreLinks(): void {
  document.addEventListener("click", (event) => {
    const link = (event.target as Element | null)?.closest<HTMLAnchorElement>("a[data-store]");
    if (!link) return;
    const campaign = new URL(link.href).searchParams.get("utm_campaign");
    window.dataLayer ??= [];
    window.dataLayer.push({ event: "extension_install_click", store: link.dataset.store, placement: campaign });
  });
}

trackStoreLinks();
