// Frame -> text blocks: find white outlined rows, read each with the model, drop unsure or non-English reads, and
// join rows stacked under each other into one block (a two-line subtitle is one sentence to translate).

import type { Box, RgbaImage, TextBlock } from './image';
import type { Recognizer } from './recognizer';
import { findTextRows } from './rows';

/** Reads below this mean letter probability are dropped. */
const MIN_CONFIDENCE = 0.75;
/** At least this share of a read's non-space characters must be letters. */
const MIN_LETTER_SHARE = 0.6;
/** Rows this many row heights apart (or closer) vertically are lines of one block... */
const LINE_GAP_HEIGHTS = 1.5;
/** ...when their centres are at most this share of the width apart. */
const LINE_CENTER_SHARE = 0.2;
/** A block whose centre is within this share of the width from the middle is a subtitle. */
const SUBTITLE_CENTER_SHARE = 0.15;

interface ReadRow {
  box: Box;
  text: string;
  confidence: number;
}

function looksLikeText(text: string): boolean {
  const compact = text.replace(/\s+/g, '');
  const letters = (compact.match(/\p{L}/gu) || []).length;
  return letters >= 2 && letters / compact.length >= MIN_LETTER_SHARE;
}

/** Reads all white outlined text in the frame. Returns blocks top to bottom. */
export async function readBlocks(image: RgbaImage, recognizer: Recognizer): Promise<TextBlock[]> {
  const boxes = findTextRows(image);
  const reads = boxes.length > 0 ? await recognizer.readRows(image, boxes) : [];
  const rows: ReadRow[] = [];
  boxes.forEach((box, i) => {
    if (reads[i].confidence >= MIN_CONFIDENCE && looksLikeText(reads[i].text)) {
      rows.push({ box, text: reads[i].text, confidence: reads[i].confidence });
    }
  });
  return joinRows(rows, image.width);
}

function joinRows(rows: ReadRow[], width: number): TextBlock[] {
  const blocks: Array<TextBlock & { lastRow: Box }> = [];
  for (const row of rows) {
    const center = (row.box.x0 + row.box.x1) / 2;
    const block = blocks.find((b) => {
      const gap = row.box.y0 - b.lastRow.y1;
      const blockCenter = (b.lastRow.x0 + b.lastRow.x1) / 2;
      const height = Math.max(row.box.y1 - row.box.y0, b.lastRow.y1 - b.lastRow.y0);
      return gap >= 0 && gap <= height * LINE_GAP_HEIGHTS && Math.abs(center - blockCenter) <= width * LINE_CENTER_SHARE;
    });
    if (block) {
      block.text += ' ' + row.text;
      block.box = {
        x0: Math.min(block.box.x0, row.box.x0), y0: block.box.y0,
        x1: Math.max(block.box.x1, row.box.x1), y1: row.box.y1,
      };
      block.lines++;
      block.confidence = Math.min(block.confidence, row.confidence);
      block.lastRow = row.box;
    } else {
      blocks.push({ kind: 'text', text: row.text, box: { ...row.box }, lines: 1, confidence: row.confidence, lastRow: row.box });
    }
  }
  return blocks.map(({ lastRow, ...block }) => ({
    ...block,
    kind: Math.abs((block.box.x0 + block.box.x1) / 2 - width / 2) <= width * SUBTITLE_CENTER_SHARE ? 'subtitle' : 'text',
  }));
}
