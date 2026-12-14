// Reads text rows with the PaddleOCR recognition model the PC app uses (PP-OCRv6 small, ONNX), through
// onnxruntime-web. Same input as pc/Ocr/OnnxTextRecognizer.cs: the row cropped with some padding, resized to 48 px
// high at its own aspect, BGR scaled to [-1, 1], padded with 0 to a width bucket; greedy CTC decoding.

import type * as Ort from 'onnxruntime-web';
import type { Box, RgbaImage } from './image';

const INPUT_HEIGHT = 48;
/** Padding added above and below a row, as a share of its height (tall letters and the outline). */
const VERTICAL_PAD_SHARE = 0.3;
/** Padding added left and right, as a share of the row height. */
const SIDE_PAD_SHARE = 0.4;
/**
 * Rows are read at their own width rounded up to this, as in the PC app. The model's time grows with the width
 * (about 0.2 ms per column on the CPU) and a batch is no faster than its rows one by one, so each row is run alone
 * instead of being padded to the widest row.
 */
const WIDTH_STEP = 32;
const MAX_WIDTH = 3200;
const MIN_CROP_PX = 4;
/** (p / 255 - 0.5) / 0.5 == p / 127.5 - 1 */
const PIXEL_SCALE = 127.5;

/** One row read: its text and how sure the model was (mean probability of the letters kept, 0-1). */
export interface RowRead {
  text: string;
  confidence: number;
}

type OrtModule = typeof Ort;

/**
 * Parses the "character_dict:" list of the model's inference.yml (one "  - x" item per line, quoted when needed);
 * a space is the last class (use_space_char), as in the PC app's LoadDictionary.
 */
export function parseDictionary(yaml: string): string[] {
  const itemPrefix = '  - ';
  const lines = yaml.split(/\r?\n/);
  const start = lines.findIndex((l) => l.trim() === 'character_dict:');
  const characters: string[] = [];
  for (let i = start + 1; start >= 0 && i < lines.length && lines[i].startsWith(itemPrefix); i++) {
    let item = lines[i].slice(itemPrefix.length);
    if (item.length >= 2 && item[0] === "'" && item[item.length - 1] === "'") {
      item = item.slice(1, -1).replace(/''/g, "'");
    } else if (item.length >= 2 && item[0] === '"' && item[item.length - 1] === '"') {
      item = JSON.parse(item);
    }
    characters.push(item);
  }
  characters.push(' ');
  return characters;
}

/** The recognition model, loaded once. */
export class Recognizer {
  private constructor(
    private readonly ort: OrtModule,
    private readonly session: Ort.InferenceSession,
    private readonly characters: string[],
  ) {}

  /** Loads the model (inference.onnx bytes) and its dictionary (inference.yml text). */
  static async create(ort: OrtModule, model: Uint8Array, dictionaryYaml: string): Promise<Recognizer> {
    const session = await ort.InferenceSession.create(model, {
      executionProviders: ['wasm'],
      graphOptimizationLevel: 'all',
    });
    const characters = parseDictionary(dictionaryYaml);
    if (characters.length < 2) {
      throw new Error('inference.yml has no character_dict');
    }
    return new Recognizer(ort, session, characters);
  }

  /** Reads the text in each row of the picture, in order. */
  async readRows(image: RgbaImage, rows: Box[]): Promise<RowRead[]> {
    const reads: RowRead[] = [];
    for (const row of rows) {
      const crop = cropFor(image, row);
      reads.push(crop ? await this.readCrop(image, crop) : { text: '', confidence: 0 });
    }
    return reads;
  }

  private async readCrop(image: RgbaImage, crop: Crop): Promise<RowRead> {
    const bucket = Math.min(MAX_WIDTH, Math.ceil(crop.width / WIDTH_STEP) * WIDTH_STEP);
    const input = new Float32Array(3 * INPUT_HEIGHT * bucket);
    writeTensorData(image, crop.box, Math.min(crop.width, bucket), bucket, input, 0);
    const tensor = new this.ort.Tensor('float32', input, [1, 3, INPUT_HEIGHT, bucket]);
    const outputs = await this.session.run({ [this.session.inputNames[0]]: tensor });
    const output = outputs[this.session.outputNames[0]];
    const [, steps, classes] = output.dims as readonly number[];
    const read = this.decode(output.data as Float32Array, steps, classes);
    tensor.dispose();
    output.dispose();
    return read;
  }

  /** Greedy CTC: best class per step, repeats merged, class 0 (blank) dropped. */
  private decode(scores: Float32Array, steps: number, classes: number): RowRead {
    let text = '';
    let previous = -1;
    let sure = 0;
    let kept = 0;
    for (let t = 0; t < steps; t++) {
      const offset = t * classes;
      let best = 0;
      let bestScore = -Infinity;
      for (let c = 0; c < classes; c++) {
        const score = scores[offset + c];
        if (score > bestScore) {
          bestScore = score;
          best = c;
        }
      }
      if (best !== 0 && best !== previous && best - 1 < this.characters.length) {
        text += this.characters[best - 1];
        sure += bestScore;
        kept++;
      }
      previous = best;
    }
    return { text: text.trim(), confidence: kept > 0 ? sure / kept : 0 };
  }
}

interface Crop {
  box: Box;
  /** Width at the model height. */
  width: number;
}

/** The padded crop of a row and its width once scaled to the model height, or null when too small. */
function cropFor(image: RgbaImage, row: Box): Crop | null {
  const rowHeight = row.y1 - row.y0;
  const box = {
    x0: Math.max(0, Math.floor(row.x0 - rowHeight * SIDE_PAD_SHARE)),
    x1: Math.min(image.width, Math.ceil(row.x1 + rowHeight * SIDE_PAD_SHARE)),
    y0: Math.max(0, Math.floor(row.y0 - rowHeight * VERTICAL_PAD_SHARE)),
    y1: Math.min(image.height, Math.ceil(row.y1 + rowHeight * VERTICAL_PAD_SHARE)),
  };
  if (box.x1 - box.x0 < MIN_CROP_PX || box.y1 - box.y0 < MIN_CROP_PX) {
    return null;
  }
  return { box, width: Math.max(MIN_CROP_PX, Math.round(((box.x1 - box.x0) * INPUT_HEIGHT) / (box.y1 - box.y0))) };
}

/**
 * Crops, resizes (bilinear) to INPUT_HEIGHT x width, and writes planes B, G, R in [-1, 1] into out at offset; the
 * rest of the bucket width stays 0.
 */
function writeTensorData(image: RgbaImage, crop: Box, width: number, bucket: number, out: Float32Array, offset: number): void {
  const { data, width: imageWidth } = image;
  const plane = INPUT_HEIGHT * bucket;
  const scaleX = (crop.x1 - crop.x0) / width;
  const scaleY = (crop.y1 - crop.y0) / INPUT_HEIGHT;
  for (let y = 0; y < INPUT_HEIGHT; y++) {
    const sy = Math.min(crop.y1 - 1, Math.max(crop.y0, crop.y0 + (y + 0.5) * scaleY - 0.5));
    const yA = Math.floor(sy);
    const yB = Math.min(crop.y1 - 1, yA + 1);
    const fy = sy - yA;
    for (let x = 0; x < width; x++) {
      const sx = Math.min(crop.x1 - 1, Math.max(crop.x0, crop.x0 + (x + 0.5) * scaleX - 0.5));
      const xA = Math.floor(sx);
      const xB = Math.min(crop.x1 - 1, xA + 1);
      const fx = sx - xA;
      const pAA = (yA * imageWidth + xA) * 4;
      const pAB = (yA * imageWidth + xB) * 4;
      const pBA = (yB * imageWidth + xA) * 4;
      const pBB = (yB * imageWidth + xB) * 4;
      const target = offset + y * bucket + x;
      for (let channel = 0; channel < 3; channel++) {
        const top = data[pAA + channel] * (1 - fx) + data[pAB + channel] * fx;
        const bottom = data[pBA + channel] * (1 - fx) + data[pBB + channel] * fx;
        const value = top * (1 - fy) + bottom * fy;
        // Plane order B, G, R: what the model was trained on.
        out[(2 - channel) * plane + target] = value / PIXEL_SCALE - 1;
      }
    }
  }
}
