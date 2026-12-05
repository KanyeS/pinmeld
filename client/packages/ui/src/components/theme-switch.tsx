import { cn } from "cn";
import { Monitor, Moon, Sun } from "lucide-react";

export type ThemeSwitchValue = "system" | "light" | "dark";

const OPTIONS = [
  { value: "light", label: "Light", Icon: Sun },
  { value: "dark", label: "Dark", Icon: Moon },
  { value: "system", label: "System", Icon: Monitor },
] as const;

/** Light, dark or the system's: three buttons in a row, the chosen one pressed. */
export function ThemeSwitch({
  value,
  onChange,
  className,
}: {
  value: ThemeSwitchValue;
  onChange: (value: ThemeSwitchValue) => void;
  className?: string;
}) {
  return (
    <div role="radiogroup" aria-label="Theme" className={cn("flex gap-0.5 rounded-4xl bg-muted p-0.5", className)}>
      {OPTIONS.map(({ value: option, label, Icon }) => (
        <button
          key={option}
          type="button"
          role="radio"
          aria-checked={value === option}
          title={label}
          onClick={() => onChange(option)}
          className={cn(
            "flex flex-1 items-center justify-center gap-1 rounded-4xl px-2 py-1 text-xs text-muted-foreground outline-none transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/30 [&_svg]:size-3.5",
            value === option && "bg-background text-foreground shadow-sm",
          )}
        >
          <Icon aria-hidden />
          {label}
        </button>
      ))}
    </div>
  );
}
