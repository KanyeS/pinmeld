/**
 * The practice shop's catalogue: a made-up outdoor shop under /try/shop/, for trying Pinmeld's comments and site maps
 * on a site with some depth (categories, products, help pages, search). Nothing here is for sale.
 */

export interface Category {
  slug: string;
  name: string;
  blurb: string;
}

export interface Product {
  slug: string;
  name: string;
  category: string;
  /** In dollars. */
  price: number;
  /** The price before a sale, when it's on sale. */
  was?: number;
  emoji: string;
  /** Two colours for the picture's gradient. */
  tint: [string, string];
  colours: string[];
  rating: number;
  reviews: number;
  description: string;
}

export interface HelpPage {
  slug: string;
  title: string;
  /** Paragraphs. */
  body: string[];
}

export const SHOP_NAME = "Trailhead Outfitters";

export const CATEGORIES: Category[] = [
  { slug: "running", name: "Running", blurb: "Shoes and layers for road and trail." },
  { slug: "hiking", name: "Hiking", blurb: "Boots, packs and everything for a long day out." },
  { slug: "camping", name: "Camping", blurb: "Sleep well, eat well, stay dry." },
];

export const PRODUCTS: Product[] = [
  {
    slug: "trail-runner-2",
    name: "Trail Runner 2",
    category: "running",
    price: 129,
    was: 172,
    emoji: "👟",
    tint: ["#f97316", "#8b5cf6"],
    colours: ["orange", "blue", "black"],
    rating: 4,
    reviews: 128,
    description: "Light, grippy and waterproof, for muddy trails and wet commutes.",
  },
  {
    slug: "road-racer",
    name: "Road Racer",
    category: "running",
    price: 149,
    emoji: "👟",
    tint: ["#0ea5e9", "#22c55e"],
    colours: ["white", "green"],
    rating: 5,
    reviews: 54,
    description: "A springy carbon plate for race day, and a wide toe box for the miles before it.",
  },
  {
    slug: "wind-shell",
    name: "Wind Shell",
    category: "running",
    price: 89,
    emoji: "🧥",
    tint: ["#64748b", "#0f172a"],
    colours: ["grey", "yellow"],
    rating: 4,
    reviews: 31,
    description: "Packs into its own pocket and keeps the wind off on cold mornings.",
  },
  {
    slug: "summit-boot",
    name: "Summit Boot",
    category: "hiking",
    price: 219,
    emoji: "🥾",
    tint: ["#a16207", "#422006"],
    colours: ["brown", "black"],
    rating: 5,
    reviews: 212,
    description: "Leather uppers, a stiff sole for scrambling, and a membrane that keeps feet dry.",
  },
  {
    slug: "day-pack-24",
    name: "Day Pack 24",
    category: "hiking",
    price: 95,
    was: 119,
    emoji: "🎒",
    tint: ["#16a34a", "#14532d"],
    colours: ["green", "orange", "blue"],
    rating: 4,
    reviews: 88,
    description: "24 litres, a ventilated back panel and a sleeve for a water bladder.",
  },
  {
    slug: "trekking-poles",
    name: "Trekking Poles",
    category: "hiking",
    price: 59,
    emoji: "🦯",
    tint: ["#334155", "#94a3b8"],
    colours: ["grey"],
    rating: 3,
    reviews: 19,
    description: "Folding aluminium poles that save your knees on the way down.",
  },
  {
    slug: "two-person-tent",
    name: "Two-Person Tent",
    category: "camping",
    price: 279,
    emoji: "⛺",
    tint: ["#eab308", "#ca8a04"],
    colours: ["yellow", "green"],
    rating: 4,
    reviews: 67,
    description: "Pitches in five minutes, weighs under two kilos, and stands up to a gale.",
  },
  {
    slug: "down-sleeping-bag",
    name: "Down Sleeping Bag",
    category: "camping",
    price: 189,
    was: 239,
    emoji: "🛌",
    tint: ["#6366f1", "#1e1b4b"],
    colours: ["blue", "red"],
    rating: 5,
    reviews: 143,
    description: "Warm down to −5 °C and packs to the size of a loaf of bread.",
  },
  {
    slug: "camp-stove",
    name: "Camp Stove",
    category: "camping",
    price: 45,
    emoji: "🔥",
    tint: ["#ef4444", "#7f1d1d"],
    colours: ["red"],
    rating: 4,
    reviews: 40,
    description: "Boils a litre of water in three minutes on a standard gas canister.",
  },
];

export const HELP: HelpPage[] = [
  {
    slug: "delivery",
    title: "Delivery",
    body: [
      "Orders placed before 2 pm go out the same day. Standard delivery takes two to four working days.",
      "Delivery is free on orders over $75.",
    ],
  },
  {
    slug: "returns",
    title: "Returns",
    body: [
      "Send anything back within 60 days, unworn and with its tags, for a full refund.",
      "Boots that have been on a trail can still come back if they've failed: see the warranty page.",
    ],
  },
  {
    slug: "sizing",
    title: "Size guide",
    body: [
      "Our shoes run true to size. If you're between sizes, go up half a size for trail shoes.",
      "Packs are sized by back length: measure from the bone at the base of your neck to the top of your hips.",
    ],
  },
];

/** Searches the search page links to: each opens the same page with a different query. */
export const SEARCHES = ["waterproof", "lightweight", "sale"];

export function categoryOf(product: Product): Category {
  return CATEGORIES.find((c) => c.slug === product.category)!;
}

/**
 * The practice account, for trying sign-ins (a site map's "fill in the sign-in form" and "send a header" options, the
 * review plugin's sign_in_to_site): its details are on the sign-in page, as nothing behind it is real. Its pages under
 * /try/shop/account/ redirect to the sign-in page until you've signed in.
 */
export const PRACTICE_ACCOUNT = {
  email: "practice@pinmeld.online",
  password: "trailhead-practice",
  /** The one-time code's secret (base32, as an authenticator app takes it): 6 digits, 30-second steps, SHA-1. */
  totp: "TRAILHEAD234PRAC",
  /**
   * The header that signs in instead, when a server answers: `vite dev` and `vite preview` check it (vite.config.ts).
   * pinmeld.online is static files, which can't see a request's headers, so there only the form signs in.
   */
  header: { name: "X-Trailhead-Pass", value: "practice-pass" },
  /** The cookie signing in sets, for /try/shop/ only. */
  cookie: "trailhead-session",
} as const;

export interface Order {
  id: string;
  date: string;
  status: string;
  items: string[];
}

export const ORDERS: Order[] = [
  { id: "10421", date: "2 November", status: "Delivered", items: ["summit-boot", "trekking-poles"] },
  { id: "10388", date: "14 October", status: "Delivered", items: ["day-pack-24"] },
  { id: "10302", date: "29 August", status: "Returned", items: ["trail-runner-2"] },
];
