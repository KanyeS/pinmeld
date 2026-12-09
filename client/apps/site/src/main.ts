/**
 * The showcase page at https://pinmeld.online. One module per section; each sets up its mock page and starts its demo.
 * Marks, cursors and comment cards are the extension's own code (@pinmeld/overlay); see lib/stage.ts.
 */
import "./styles.css";
import "./store-links";
import outfit from "@fontsource-variable/outfit/files/outfit-latin-wght-normal.woff2?url";
import {
  ArrowLeftRight,
  ArrowRight,
  Bell,
  Bug,
  CircleX,
  Columns3,
  createIcons,
  ExternalLink,
  FileCheck,
  FileText,
  Globe,
  Hash,
  Image,
  Kanban,
  Keyboard,
  Link,
  Lock,
  LogIn,
  Mail,
  MessagesSquare,
  MousePointerClick,
  Move,
  Network,
  PenLine,
  Play,
  Redo2,
  RefreshCw,
  RotateCcw,
  ScrollText,
  Search,
  Shield,
  ShieldAlert,
  Sparkles,
  Square,
  Star,
  StickyNote,
  Undo2,
  Upload,
  Video,
  Webhook,
  Workflow,
} from "lucide";
import { exposeColors } from "./lib/people";
import { access, appearance } from "./sections/access";
import { address } from "./sections/address";
import { anchors } from "./sections/anchors";
import { boards } from "./sections/boards";
import { bugContext } from "./sections/bug-context";
import { hero } from "./sections/hero";
import { history } from "./sections/history";
import { improve } from "./sections/improve";
import { issues } from "./sections/issues";
import { kanban } from "./sections/kanban";
import { mcp } from "./sections/mcp";
import { setUpPage } from "./sections/page";
import { presence } from "./sections/presence";
import { record } from "./sections/record";
import { review } from "./sections/review";
import { share } from "./sections/share";
import { sitemaps } from "./sections/sitemaps";
import { sites } from "./sections/sites";
import { threads } from "./sections/threads";
import { tools } from "./sections/tools";

// The overlay's badges and cards use the extension's font name for Outfit.
void new FontFace("Pinmeld Outfit", `url(${outfit})`, { weight: "100 900", display: "swap" })
  .load()
  .then((face) => document.fonts.add(face));

// Icons: Lucide, the set the shadcn components use. Each `<i data-lucide="name">` in the page becomes its SVG.
createIcons({
  icons: {
    ArrowLeftRight,
    ArrowRight,
    Bell,
    Bug,
    CircleX,
    Columns3,
    ExternalLink,
    FileCheck,
    FileText,
    Globe,
    Hash,
    Image,
    Kanban,
    Keyboard,
    Link,
    Lock,
    LogIn,
    Mail,
    MessagesSquare,
    MousePointerClick,
    Move,
    Network,
    PenLine,
    Play,
    Redo2,
    RefreshCw,
    RotateCcw,
    ScrollText,
    Search,
    Shield,
    ShieldAlert,
    Sparkles,
    Square,
    Star,
    StickyNote,
    Undo2,
    Upload,
    Video,
    Webhook,
    Workflow,
  },
});

exposeColors();
setUpPage();
hero();
tools();
anchors();
presence();
bugContext();
record();
improve();
address();
threads();
issues();
history();
share();
// The doc editor (CodeMirror, Yjs and markdown) is most of the page's code: fetch it only as the section comes near.
whenNear("#docs", () => import("./sections/docs/index").then(({ docs }) => docs()));
boards();
kanban();
sitemaps();
sites();
mcp();
review();
access();
appearance();

/** Runs `load` once, when the element is within about a screen of the viewport. */
function whenNear(selector: string, load: () => Promise<unknown>): void {
  const el = document.querySelector(selector);
  if (!el) return;
  const observer = new IntersectionObserver(
    (entries) => {
      if (!entries.some((e) => e.isIntersecting)) return;
      observer.disconnect();
      void load();
    },
    { rootMargin: "100% 0px" },
  );
  observer.observe(el);
}
