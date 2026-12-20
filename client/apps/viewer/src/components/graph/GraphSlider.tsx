import { Label } from "@pinmeld/ui/components/label";
import { useState } from "react";
import { inRange, type SliderRange } from "./graphModel";

/** One of the graph's sliders, remembered in the browser. */
export function useStoredSetting(key: string, range: SliderRange): [number, (value: number) => void] {
  const [value, setValue] = useState(() => inRange(range, localStorage.getItem(key)));
  const set = (next: number) => {
    const v = inRange(range, next);
    setValue(v);
    localStorage.setItem(key, String(v));
  };
  return [value, set];
}

/** A labelled slider showing its value as a percentage; double-click puts it back to its default. */
export function GraphSlider(props: {
  label: string;
  range: SliderRange;
  value: number;
  onChange: (value: number) => void;
}) {
  const { label, range, value, onChange } = props;
  return (
    <Label className="flex flex-col items-stretch gap-1.5 font-normal">
      <span className="flex items-center justify-between text-xs text-muted-foreground">
        {label}
        <span className="tabular-nums">{Math.round(value * 100)}%</span>
      </span>
      <input
        type="range"
        className="w-full accent-primary"
        min={range.min}
        max={range.max}
        step={range.step}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
        onDoubleClick={() => onChange(range.default)}
        title="Double-click to reset"
      />
    </Label>
  );
}
