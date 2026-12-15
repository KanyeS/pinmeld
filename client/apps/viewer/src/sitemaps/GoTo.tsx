import { elementOnPageUrl } from "@pinmeld/overlay";
import { Button } from "@pinmeld/ui/components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { Crosshair } from "lucide-react";

const GO_TO_HINT = "Opens the page, scrolled to this element and outlined (with the Pinmeld extension)";

/**
 * Opens the live page at the element. A page kept without its query but found with one (`/watch?v=…`) is offered at
 * each address it was found at: the element may be on some of them only.
 */
export function GoTo({ selector, pageUrl, addresses }: { selector: string; pageUrl: string; addresses: string[] }) {
  if (addresses.length <= 1) {
    return (
      <Button
        variant="link"
        size="xs"
        render={
          <a href={elementOnPageUrl(addresses[0] ?? pageUrl, selector)} target="_blank" rel="noopener noreferrer" />
        }
        title={GO_TO_HINT}
      >
        <Crosshair />
        Go to
      </Button>
    );
  }
  return (
    <DropdownMenu>
      <DropdownMenuTrigger render={<Button variant="link" size="xs" title={GO_TO_HINT} />}>
        <Crosshair />
        Go to…
      </DropdownMenuTrigger>
      <DropdownMenuContent className="max-w-96">
        <DropdownMenuLabel>Found at {addresses.length} addresses</DropdownMenuLabel>
        {addresses.map((address) => (
          <DropdownMenuItem
            key={address}
            render={<a href={elementOnPageUrl(address, selector)} target="_blank" rel="noopener noreferrer" />}
          >
            <span className="truncate font-mono text-xs" title={address}>
              {shortAddress(address)}
            </span>
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

/** An address without its origin: the path and query are what tell a page's addresses apart. */
function shortAddress(address: string): string {
  const url = new URL(address);
  return url.pathname + url.search + url.hash;
}
