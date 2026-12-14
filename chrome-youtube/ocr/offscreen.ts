// Entry of offscreen.html, a hidden extension page created by the background worker: loads the recognition model
// once and answers { type: 'ocr-offscreen', image } (a JPEG frame, base64) with the text blocks found in it.

import * as ort from 'onnxruntime-web/wasm';
import { readBlocks } from './pipeline';
import { Recognizer } from './recognizer';
import type { TextBlock } from './image';

const MODEL_URL = chrome.runtime.getURL('models/rec/inference.onnx');
const DICTIONARY_URL = chrome.runtime.getURL('models/rec/inference.yml');
/** CPU threads for the model (only when the page is cross-origin isolated; see the manifest). */
const MAX_THREADS = 4;

ort.env.wasm.wasmPaths = chrome.runtime.getURL('ort/');
ort.env.wasm.numThreads = self.crossOriginIsolated ? Math.min(MAX_THREADS, navigator.hardwareConcurrency || 1) : 1;

interface OcrRequest {
  type: 'ocr-offscreen';
  image: string;
}

type OcrReply = { ok: true; blocks: TextBlock[]; ms: number } | { ok: false; error: string };

let recognizer: Promise<Recognizer> | null = null;

function loadRecognizer(): Promise<Recognizer> {
  if (!recognizer) {
    recognizer = (async () => {
      const [model, dictionary] = await Promise.all([
        fetch(MODEL_URL).then((r) => r.arrayBuffer()),
        fetch(DICTIONARY_URL).then((r) => r.text()),
      ]);
      return Recognizer.create(ort, new Uint8Array(model), dictionary);
    })();
    // A failed load is tried again on the next frame.
    recognizer.catch(() => {
      recognizer = null;
    });
  }
  return recognizer;
}

async function decodeJpeg(base64: string): Promise<ImageData> {
  const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
  const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/jpeg' }));
  const canvas = new OffscreenCanvas(bitmap.width, bitmap.height);
  const context = canvas.getContext('2d', { willReadFrequently: true });
  if (!context) {
    throw new Error('no 2d canvas');
  }
  context.drawImage(bitmap, 0, 0);
  bitmap.close();
  return context.getImageData(0, 0, canvas.width, canvas.height);
}

async function read(request: OcrRequest): Promise<OcrReply> {
  const started = performance.now();
  const [model, image] = await Promise.all([loadRecognizer(), decodeJpeg(request.image)]);
  const blocks = await readBlocks(image, model);
  return { ok: true, blocks, ms: Math.round(performance.now() - started) };
}

chrome.runtime.onMessage.addListener((message: unknown, _sender, sendResponse: (reply: OcrReply) => void) => {
  const request = message as OcrRequest | null;
  if (!request || request.type !== 'ocr-offscreen') {
    return false;
  }
  read(request).then(sendResponse, (error: unknown) => {
    sendResponse({ ok: false, error: error instanceof Error ? error.message : String(error) });
  });
  return true;
});

// Start loading the model right away; the first frame then waits less.
loadRecognizer().catch(() => {});
