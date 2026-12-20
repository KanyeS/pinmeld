import { Spinner } from "@pinmeld/ui/components/spinner";
import { cn } from "@pinmeld/ui/lib/utils";
import type { ReactNode } from "react";
import { ClaudePanel } from "@/claude/ClaudePanel";
import { chatOffered, useClaudeOpen } from "@/claude/desktop-chat";
import { AppHeader } from "@/components/AppHeader";
import { useOptionalMe } from "@/lib/me";

/**
 * @param wide Full-width pages (docs) use the whole window; others sit in a centred column.
 * @param fill The page is exactly the window's height (the graph): it gets what the header and any banners leave, and
 * the window never scrolls.
 */
export function Layout({ children, wide, fill }: { children: ReactNode; wide?: boolean; fill?: boolean }) {
  // The AI panel docks on the right of every page while it's open, where there's a model to chat with.
  const me = useOptionalMe();
  const claude = useClaudeOpen() && !!me && chatOffered(me.features.assistant);
  const page = (
    <div className={cn("flex flex-col", fill ? "h-svh" : "min-h-svh", claude && "min-w-0 flex-1")}>
      <AppHeader wide={wide} />
      <main className={cn("flex-1", fill && "flex min-h-0 flex-col")}>{children}</main>
    </div>
  );
  if (!claude) return page;
  return (
    <div className="flex items-start">
      {page}
      <ClaudePanel />
    </div>
  );
}

export function Page({ className, children }: { className?: string; children: ReactNode }) {
  return <div className={cn("mx-auto w-full max-w-6xl px-5 pt-8 pb-16", className)}>{children}</div>;
}

export function PageTitle({ children, badge }: { children: ReactNode; badge?: ReactNode }) {
  return (
    <h1 className="mt-1 mb-6 flex items-center gap-3 font-heading text-2xl font-semibold tracking-tight">
      {children}
      {badge && <span className="font-sans">{badge}</span>}
    </h1>
  );
}

export function SectionTitle({ children }: { children: ReactNode }) {
  return <h2 className="mt-10 mb-3 font-heading text-base font-semibold">{children}</h2>;
}

export function Loading() {
  return (
    <div className="flex items-center gap-2 py-8 text-muted-foreground">
      <Spinner /> Loading…
    </div>
  );
}

export function ErrorText({ error }: { error: Error | null | undefined }) {
  return error ? (
    <p role="alert" className="text-sm text-destructive">
      {error.message}
    </p>
  ) : null;
}
