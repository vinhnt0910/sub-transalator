// Finds rows of subtitle-like text without a detection model: white letters with a dark outline or shadow, the
// way the PC app keeps only near-white pixels (SubtitleImageFilter, threshold 175 on each pixel's darkest channel).
// A white pixel counts only when a dark pixel is close to it, so bright sky, snow or walls do not; then rows are
// found from the horizontal profile and split into separate texts where the gap is wider than a few letters.

import type { Box, RgbaImage } from './image';

/** A pixel is white text when its darkest channel is at least this (the PC app's SubtitleWhiteThreshold). */
const WHITE_LEVEL = 175;
/** A pixel is outline/shadow when its brightest channel is at most this. */
const DARK_LEVEL = 100;
/** How far (px) from a white pixel the dark outline may be, left/right/up/down. */
const OUTLINE_REACH = 3;
/** A pixel row belongs to a text row when it has at least this share of the width in text pixels... */
const MIN_ROW_PIXEL_SHARE = 0.003;
/** ...and at least this share of its text row's busiest pixel row (splits lines whose letters nearly touch). */
const MIN_ROW_PEAK_SHARE = 0.12;
/** Text rows shorter or taller than these shares of the picture height are not text. */
const MIN_ROW_HEIGHT_SHARE = 0.014;
const MAX_ROW_HEIGHT_SHARE = 0.1;
/** Smallest text row height in pixels. */
const MIN_ROW_HEIGHT_PX = 8;
/** A horizontal gap wider than this many row heights splits a row into separate texts. */
const SPLIT_GAP_HEIGHTS = 2.2;
/** A text narrower than this many row heights (about two letters) is dropped. */
const MIN_WIDTH_HEIGHTS = 1.5;
/** Share of a text's columns that must hold text pixels. */
const MIN_COLUMN_SHARE = 0.25;
/** Share of a text's area in text pixels: below is specks, above is a bright patch rather than letters. */
const MIN_FILL_SHARE = 0.04;
const MAX_FILL_SHARE = 0.55;

/** Marks white pixels that have a dark pixel near them. */
export function textMask(image: RgbaImage): Uint8Array {
  const { data, width, height } = image;
  const size = width * height;
  const white = new Uint8Array(size);
  const dark = new Uint8Array(size);
  for (let i = 0, p = 0; i < size; i++, p += 4) {
    const r = data[p];
    const g = data[p + 1];
    const b = data[p + 2];
    const low = r < g ? (r < b ? r : b) : (g < b ? g : b);
    const high = r > g ? (r > b ? r : b) : (g > b ? g : b);
    white[i] = low >= WHITE_LEVEL ? 1 : 0;
    dark[i] = high <= DARK_LEVEL ? 1 : 0;
  }

  const mask = new Uint8Array(size);
  for (let y = 0; y < height; y++) {
    const row = y * width;
    for (let x = 0; x < width; x++) {
      const i = row + x;
      if (!white[i]) {
        continue;
      }
      for (let d = 1; d <= OUTLINE_REACH; d++) {
        if ((x - d >= 0 && dark[i - d]) || (x + d < width && dark[i + d]) ||
            (y - d >= 0 && dark[i - d * width]) || (y + d < height && dark[i + d * width])) {
          mask[i] = 1;
          break;
        }
      }
    }
  }
  return mask;
}

/** Pixel-row spans [y0, y1) whose text-pixel count passes the given test. */
function spans(counts: Int32Array, from: number, to: number, keep: (count: number) => boolean): Array<[number, number]> {
  const result: Array<[number, number]> = [];
  let start = -1;
  for (let y = from; y <= to; y++) {
    const on = y < to && keep(counts[y]);
    if (on && start < 0) {
      start = y;
    } else if (!on && start >= 0) {
      result.push([start, y]);
      start = -1;
    }
  }
  return result;
}

/** Finds the boxes of white outlined text rows, top to bottom, left to right. */
export function findTextRows(image: RgbaImage, mask: Uint8Array = textMask(image)): Box[] {
  const { width, height } = image;
  const rowCounts = new Int32Array(height);
  for (let y = 0; y < height; y++) {
    let count = 0;
    for (let x = 0, i = y * width; x < width; x++, i++) {
      count += mask[i];
    }
    rowCounts[y] = count;
  }

  const minPixels = Math.max(3, Math.round(width * MIN_ROW_PIXEL_SHARE));
  const minHeight = Math.max(MIN_ROW_HEIGHT_PX, Math.round(height * MIN_ROW_HEIGHT_SHARE));
  const maxHeight = Math.round(height * MAX_ROW_HEIGHT_SHARE);
  const rows: Array<[number, number]> = [];
  for (const [y0, y1] of spans(rowCounts, 0, height, (c) => c >= minPixels)) {
    // Lines whose letters nearly touch: split where the count drops far below this span's peak.
    let peak = 0;
    for (let y = y0; y < y1; y++) {
      peak = Math.max(peak, rowCounts[y]);
    }
    for (const part of spans(rowCounts, y0, y1, (c) => c >= peak * MIN_ROW_PEAK_SHARE)) {
      const rowHeight = part[1] - part[0];
      if (rowHeight >= minHeight && rowHeight <= maxHeight) {
        rows.push(part);
      }
    }
  }

  const boxes: Box[] = [];
  for (const [y0, y1] of rows) {
    const rowHeight = y1 - y0;
    const columns = new Int32Array(width);
    for (let y = y0; y < y1; y++) {
      for (let x = 0, i = y * width; x < width; x++, i++) {
        columns[x] += mask[i];
      }
    }
    const maxGap = rowHeight * SPLIT_GAP_HEIGHTS;
    let start = -1;
    let last = -1;
    const flush = () => {
      if (start >= 0) {
        addText(boxes, columns, start, last + 1, y0, y1);
      }
    };
    for (let x = 0; x < width; x++) {
      if (columns[x] === 0) {
        continue;
      }
      if (start >= 0 && x - last > maxGap) {
        flush();
        start = -1;
      }
      if (start < 0) {
        start = x;
      }
      last = x;
    }
    flush();
  }
  return boxes;
}

function addText(boxes: Box[], columns: Int32Array, x0: number, x1: number, y0: number, y1: number): void {
  const rowHeight = y1 - y0;
  const width = x1 - x0;
  if (width < rowHeight * MIN_WIDTH_HEIGHTS) {
    return;
  }
  let usedColumns = 0;
  let pixels = 0;
  for (let x = x0; x < x1; x++) {
    if (columns[x] > 0) {
      usedColumns++;
      pixels += columns[x];
    }
  }
  const fill = pixels / (width * rowHeight);
  if (usedColumns / width >= MIN_COLUMN_SHARE && fill >= MIN_FILL_SHARE && fill <= MAX_FILL_SHARE) {
    boxes.push({ x0, y0, x1, y1 });
  }
}
