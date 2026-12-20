/** Excalidraw's file format, as far as boards use it. */

/** An Excalidraw element: the fields we read and write (it has more; it fills in what's missing when it opens a file). */
export interface XElement {
  id: string;
  type: string;
  x: number;
  y: number;
  width: number;
  height: number;
  angle?: number;
  strokeColor?: string;
  backgroundColor?: string;
  fillStyle?: string;
  strokeWidth?: number;
  strokeStyle?: string;
  roughness?: number;
  opacity?: number;
  groupIds?: string[];
  frameId?: string | null;
  roundness?: { type: number } | null;
  seed?: number;
  version?: number;
  versionNonce?: number;
  isDeleted?: boolean;
  boundElements?: { type: string; id: string }[] | null;
  updated?: number;
  link?: string | null;
  locked?: boolean;
  // text
  text?: string;
  originalText?: string;
  fontSize?: number;
  fontFamily?: number;
  textAlign?: string;
  verticalAlign?: string;
  containerId?: string | null;
  lineHeight?: number;
  autoResize?: boolean;
  // lines, arrows, pen strokes
  points?: [number, number][];
  startBinding?: { elementId: string; focus: number; gap: number } | null;
  endBinding?: { elementId: string; focus: number; gap: number } | null;
  startArrowhead?: string | null;
  endArrowhead?: string | null;
  lastCommittedPoint?: null;
  pressures?: number[];
  simulatePressure?: boolean;
  elbowed?: boolean;
  // images and frames
  fileId?: string;
  status?: string;
  scale?: [number, number];
  name?: string | null;
}

export interface XFile {
  mimeType: string;
  id: string;
  dataURL: string;
  created: number;
}

export interface XScene {
  type: "excalidraw";
  version: 2;
  source: string;
  elements: XElement[];
  appState: { viewBackgroundColor: string; gridSize: number | null };
  files: Record<string, XFile>;
}
