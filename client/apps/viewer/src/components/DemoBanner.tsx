import type { DemoInfo } from "@pinmeld/api";
import { FlaskConical } from "lucide-react";
import { TopBanner } from "./TopBanner";

/** On a demo server: what the demo allows, and when everything is wiped and the samples put back. */
export function DemoBanner({ demo }: { demo: DemoInfo | null | undefined }) {
  if (!demo) return null;
  const resets = new Date(demo.nextResetAt).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  const practice = demo.practicePages[0];
  return (
    <TopBanner tone="demo" icon={FlaskConical}>
      <p>
        <span className="font-medium">This is the Pinmeld demo.</span> Everyone shares it, and it's reset every day at{" "}
        {resets}.
        {demo.limited && (
          <>
            {" "}
            You can add {demo.commentsPerDay} comments, {demo.repliesPerDay} replies and {demo.docsPerDay} docs a day.
            Comments go on the{" "}
            {practice ? (
              <a href={practice} target="_blank" rel="noreferrer" className="font-medium underline underline-offset-2">
                practice page
              </a>
            ) : (
              "practice page"
            )}
            , and pictures, drawing, links to other websites and some words are turned off. Everyone here appears as a
            guest.
          </>
        )}
      </p>
    </TopBanner>
  );
}
