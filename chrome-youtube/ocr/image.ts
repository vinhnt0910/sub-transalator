/** A picture as RGBA bytes, row by row (what ImageData holds). */
export interface RgbaImage {
  data: Uint8ClampedArray | Uint8Array;
  width: number;
  height: number;
}

/** A rectangle in pixels: x0/y0 inclusive, x1/y1 exclusive. */
export interface Box {
  x0: number;
  y0: number;
  x1: number;
  y1: number;
}

/** A block of text read from the picture: one subtitle (all its lines) or one piece of scene text. */
export interface TextBlock {
  /** "subtitle" for centred white text, "text" for anything else. */
  kind: 'subtitle' | 'text';
  text: string;
  box: Box;
  lines: number;
  /** Lowest line confidence in the block, 0-1. */
  confidence: number;
}
