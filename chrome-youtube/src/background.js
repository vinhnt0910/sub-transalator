// Service worker: does the translation requests (content scripts cannot call other sites themselves).
// Message { type: 'translate', lines: string[], previous: {src, vi}[], video, notes, careful } -> { ok, translations };
// { type: 'videoNotes', video, transcript: string[] } -> { ok, notes }; readFrame / ocrFrame for text in the picture.
// Errors: { ok: false, error, fatal } where fatal means retrying will not help until the settings change.
'use strict';

importScripts('settings.js');

const GOOGLE_URL = 'https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=vi&dt=t';
const CLAUDE_URL = 'https://api.anthropic.com/v1/messages';
const ANTHROPIC_VERSION = '2026-10-21';
const CLAUDE_MAX_TOKENS = 8000;
/** Room for thinking plus the reply when translating carefully or writing video notes. */
const CLAUDE_CAREFUL_MAX_TOKENS = 16000;
/** Longest transcript sent for video notes (characters, about 40,000 tokens). */
const TRANSCRIPT_MAX_CHARS = 150000;
/** Parallel requests when Google has to be asked line by line. */
const GOOGLE_PARALLEL = 4;

/** Rules for names and pronouns, shared by every prompt that translates. */
const NAME_AND_PRONOUN_RULES =
  'Names: never translate or transliterate the name of a person, nickname, channel, brand, product, company, team, ' +
  'place, game, film, book or song; copy it exactly as written (Mark stays Mark, not "Đánh dấu"; Apple the company ' +
  'stays Apple). A capitalised word in the middle of a sentence is usually a name. Titles become Vietnamese with the ' +
  'name kept (Mr. Smith -> ông Smith, Dr. Lee -> bác sĩ Lee). ' +
  'Countries, languages and peoples are not kept: use their usual Vietnamese names (Spanish -> tiếng Tây Ban Nha, ' +
  'Germany -> Đức, Russian people -> người Nga, English -> tiếng Anh). Cities and other places use the form ' +
  'Vietnamese normally writes (London and New York stay as they are, Beijing -> Bắc Kinh). ' +
  'Pronouns (xưng hô): pick them from who speaks to whom, their age and relationship, and keep the same pair for the ' +
  'same two people through the whole video, following "notes" and "previous". A host talking to the audience says ' +
  '"mình" / "các bạn" ("tôi" / "các bạn" when formal); friends "tớ" / "cậu", or "tao" / "mày" when the tone is rough. ' +
  'Do not write "bạn" for every "you" and do not switch pairs in the middle of a conversation; use family pronouns ' +
  'only between real relatives. ' +
  'The viewer\'s "glossary", when given, overrides everything: a line "X" means keep X exactly, "X = Y" means always ' +
  'write Y for X.';

const CLAUDE_INSTRUCTIONS =
  'You translate the subtitles of a YouTube video into natural, spoken Vietnamese, the way a good Vietnamese ' +
  'subtitler would. The input is JSON: "video" has the title, channel and description; "notes", when given, were ' +
  'made from the whole transcript (who speaks to whom with the pronouns to use, names, terms); "glossary" is the ' +
  'viewer\'s own list; "previous" holds the lines just before with their translation; "lines" lists the lines to ' +
  'translate, in order, each with an "id". ' + NAME_AND_PRONOUN_RULES + ' ' +
  'Give exactly one translation for every id: never merge two lines into one or split a line. When a sentence runs ' +
  'over several lines, translate each line\'s own part so the lines read on naturally one after another. ' +
  'Auto-generated subtitles may have no punctuation or misheard words (names especially: use the spelling in ' +
  '"notes"): work out the meaning from context. Keep English words Vietnamese speakers normally use as they are ' +
  '(YouTube, livestream, email, code). Translate sound tags in brackets ([Music] -> [Nhạc]); speaker marks like ' +
  '">>" or "NAME:" stay, with the name unchanged.';

const NOTES_INSTRUCTIONS =
  'You prepare notes for translating the subtitles of a YouTube video into Vietnamese. The input is JSON with the ' +
  'video title, channel, description and the transcript (subtitle lines, maybe auto-generated). Give: "summary", one ' +
  'English sentence on what the video is; "speakers", every person who speaks or is spoken to, by name when the ' +
  'transcript or description gives it, otherwise by role (host, guest, narrator, viewers), each with "role", whom ' +
  'they mainly talk to ("talks_to"), and the Vietnamese pronouns they use for themselves ("self") and for that ' +
  'listener ("other"), chosen from age, relationship and tone (host to viewers: mình / các bạn; interviewer to an ' +
  'older guest: em / anh or chị; old friends: tớ / cậu or tao / mày); "names", every proper name in the transcript ' +
  'that must stay untranslated (people, nicknames, channels, brands, products, games, films, songs, and places that ' +
  'Vietnamese writes as in English), never countries, languages or peoples, which go in "terms" with their usual ' +
  'Vietnamese name (Spanish -> tiếng Tây Ban Nha, Germany -> Đức); spelled ' +
  'correctly (fix spellings that auto-generated subtitles got wrong, using the title and description); "terms", ' +
  'recurring topic words with the Vietnamese to use (keep the English where Vietnamese speakers do).';

/** Reply shape for video notes. */
const NOTES_SCHEMA = {
  type: 'object',
  properties: {
    summary: { type: 'string' },
    speakers: {
      type: 'array',
      items: {
        type: 'object',
        properties: {
          name: { type: 'string' }, role: { type: 'string' }, talks_to: { type: 'string' },
          self: { type: 'string' }, other: { type: 'string' },
        },
        required: ['name', 'role', 'talks_to', 'self', 'other'],
        additionalProperties: false,
      },
    },
    names: { type: 'array', items: { type: 'string' } },
    terms: {
      type: 'array',
      items: {
        type: 'object',
        properties: { term: { type: 'string' }, vi: { type: 'string' } },
        required: ['term', 'vi'],
        additionalProperties: false,
      },
    },
  },
  required: ['summary', 'speakers', 'names', 'terms'],
  additionalProperties: false,
};

/** Reply shape enforced by the API: one { id, vi } per input line. */
const CLAUDE_REPLY_SCHEMA = {
  type: 'object',
  properties: {
    translations: {
      type: 'array',
      items: {
        type: 'object',
        properties: { id: { type: 'integer' }, vi: { type: 'string' } },
        required: ['id', 'vi'],
        additionalProperties: false,
      },
    },
  },
  required: ['translations'],
  additionalProperties: false,
};

const CLAUDE_FRAME_MAX_TOKENS = 4000;

const FRAME_INSTRUCTIONS =
  'You read the text shown in one frame of a YouTube video and translate it into natural, spoken Vietnamese. ' +
  'Find every readable piece of text in the picture that is not already Vietnamese: burned-in subtitles, titles, ' +
  'captions, slides, signs, labels, screens, documents. Skip channel watermarks and logos, text too small or blurred ' +
  'to read, and text that is only numbers, names or code. Give one block per separate piece of text (a subtitle with ' +
  'all its lines is one block; each sign is one block; list subtitles first) with: kind "subtitle" for dialogue or ' +
  'narration subtitles, otherwise "text"; vi, the Vietnamese translation; box, the block\'s [left, top, right, bottom] ' +
  'edges in pixels of this image (size in "image_size"); lines, the number of text lines in the block. ' +
  'When there is no such text, return an empty list. The JSON with the image gives the "video" (title, channel), the ' +
  'viewer\'s "glossary" and the "previous" subtitles. ' + NAME_AND_PRONOUN_RULES;

/** Reply shape for a frame: the text blocks found. */
const FRAME_REPLY_SCHEMA = {
  type: 'object',
  properties: {
    items: {
      type: 'array',
      items: {
        type: 'object',
        properties: {
          kind: { type: 'string', enum: ['subtitle', 'text'] },
          vi: { type: 'string' },
          box: { type: 'array', items: { type: 'integer' } },
          lines: { type: 'integer' },
        },
        required: ['kind', 'vi', 'box', 'lines'],
        additionalProperties: false,
      },
    },
  },
  required: ['items'],
  additionalProperties: false,
};

const COMMAND_TOGGLE_SCREEN_TEXT = 'toggle-screen-text';

/** The hidden page that runs the local text recognition (built from ocr/offscreen.ts). */
const OFFSCREEN_URL = 'offscreen.html';
/** While the hidden page starts, a message can arrive before it listens: try again this often, this many times. */
const OFFSCREEN_RETRY_MS = 100;
const OFFSCREEN_RETRIES = 30;
/** Translations of text read locally, kept while the worker lives (normalized text -> Vietnamese). */
const OCR_CACHE_MAX = 2000;
const ocrTranslations = new Map();
/** Texts read locally that are being translated now (normalized text -> request), so none is sent twice. */
const ocrPending = new Map();
/** The last failed translation of text read locally; the next frame's reply reports it. */
let ocrTranslateError = null;
/**
 * Two readings this alike (0-1, by edit distance) are the same text with a few letters misread, so the second
 * reuses the first one's translation. Shorter texts must match exactly.
 */
const OCR_SAME_TEXT = 0.86;
const OCR_FUZZY_MIN_LENGTH = 8;
/** Google drafts of text still being translated by Claude (normalized text -> Vietnamese). */
const ocrDrafts = new Map();
const OCR_DRAFTS_MAX = 300;
/** How long a frame's reply waits for Google's draft of new text (ms); past that it comes on a later frame. */
const OCR_DRAFT_WAIT_MS = 700;
let creatingOffscreen = null;

/** An error that retrying will not fix (bad or missing key). */
class FatalError extends Error {}

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message && message.type === 'translate') {
    const meter = newMeter();
    translate(message, meter).then(
      (translations) => sendResponse({ ok: true, translations: translations, usage: meter }),
      (error) => sendResponse({ ok: false, error: error.message || String(error), fatal: error instanceof FatalError, usage: meter }));
    return true;
  }
  if (message && message.type === 'videoNotes') {
    const meter = newMeter();
    videoNotes(message, meter).then(
      (notes) => sendResponse({ ok: true, notes: notes, usage: meter }),
      (error) => sendResponse({ ok: false, error: error.message || String(error), fatal: error instanceof FatalError, usage: meter }));
    return true;
  }
  if (message && message.type === 'readFrame') {
    readFrame(message).then(
      (items) => sendResponse({ ok: true, items: items }),
      (error) => sendResponse({ ok: false, error: error.message || String(error), fatal: error instanceof FatalError }));
    return true;
  }
  if (message && message.type === 'ocrFrame') {
    ocrFrame(message).then(
      (result) => sendResponse({ ok: true, items: result.items, pending: result.pending, ms: result.ms }),
      (error) => sendResponse({ ok: false, error: error.message || String(error), fatal: error instanceof FatalError }));
    return true;
  }
  if (message && message.type === 'openOptions') {
    chrome.runtime.openOptionsPage();
  }
  return false;
});

chrome.commands.onCommand.addListener(async (command) => {
  if (command === COMMAND_TOGGLE_SCREEN_TEXT) {
    const settings = await self.YTVS.load();
    await self.YTVS.save({ screenText: !settings.screenText });
  }
});

/** Token counts of the Claude calls made for one request (thinking is counted in output). */
function newMeter() {
  return { model: '', calls: 0, input: 0, output: 0, cacheRead: 0, cacheWrite: 0 };
}

async function translate(message, meter) {
  const settings = await self.YTVS.load();
  if (settings.provider === 'claude') {
    return translateWithClaude(message, settings, meter);
  }
  return translateWithGoogle(message.lines);
}

// ---------- Google Translate (free web endpoint, no key) ----------

async function googleRequest(text) {
  const response = await fetch(GOOGLE_URL, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8' },
    body: 'q=' + encodeURIComponent(text),
  });
  if (!response.ok) {
    throw new Error('Google Dịch trả lỗi ' + response.status + (response.status === 429 ? ' (gửi quá nhiều, thử lại sau)' : ''));
  }
  const data = await response.json();
  return (data[0] || []).map((part) => part[0] || '').join('');
}

async function translateWithGoogle(lines) {
  // One request for all lines, one line each; if Google merges or splits lines, ask line by line instead.
  const joined = await googleRequest(lines.join('\n'));
  const parts = joined.split('\n').map((s) => s.trim());
  if (parts.length === lines.length) {
    return parts;
  }
  const result = new Array(lines.length);
  let next = 0;
  const worker = async () => {
    while (next < lines.length) {
      const i = next++;
      result[i] = (await googleRequest(lines[i])).trim();
    }
  };
  await Promise.all(Array.from({ length: GOOGLE_PARALLEL }, worker));
  return result;
}

// ---------- Claude (Anthropic API) ----------

/**
 * Translates lines with Claude. Each line goes with its index as id and comes back matched by id, so a merged or
 * dropped line only loses that line: missing ones are asked again once, and any still missing come back as null
 * (the original text is shown for them).
 */
async function translateWithClaude(message, settings, meter) {
  const key = claudeKey(settings);
  const result = new Array(message.lines.length).fill(null);
  let missing = message.lines.map((_, i) => i);
  for (let attempt = 0; attempt < 2 && missing.length > 0; attempt++) {
    const lines = missing.map((i) => ({ id: i, text: message.lines[i] }));
    const input = {
      video: message.video || {},
      notes: message.notes || undefined,
      glossary: settings.glossary.trim() || undefined,
      previous: message.previous || [],
      lines: lines,
    };
    // Subtitle tracks are translated ahead of playback, so they can take the slower, more careful way.
    const careful = Boolean(message.careful && settings.carefulTranslation);
    const reply = await claudeRequest(key, settings, {
      instructions: CLAUDE_INSTRUCTIONS, schema: CLAUDE_REPLY_SCHEMA, content: JSON.stringify(input),
      maxTokens: careful ? CLAUDE_CAREFUL_MAX_TOKENS : CLAUDE_MAX_TOKENS, effort: careful ? 'medium' : 'low',
      meter: meter,
    });
    for (const item of Array.isArray(reply.translations) ? reply.translations : []) {
      if (item && Number.isInteger(item.id) && missing.includes(item.id) && typeof item.vi === 'string' && item.vi.trim()) {
        result[item.id] = item.vi.trim();
      }
    }
    missing = missing.filter((i) => result[i] === null);
  }
  if (result.every((s) => s === null)) {
    throw new Error('Claude không trả về bản dịch nào.');
  }
  return result;
}

/** One Messages API call with a JSON reply shape; returns the parsed reply. */
async function claudeRequest(key, settings, request) {
  const model = settings.claudeModel || self.YTVS.DEFAULTS.claudeModel;
  const effort = request.effort || 'low';
  // Fast requests (quick pass, text in the picture) turn thinking off where the model allows it: Haiku takes
  // { type: 'disabled' }; Sonnet 5.5 rejects that and takes { type: 'between_tools' } (no thinking without tools)
  // instead. Opus and Fable cannot turn it off and think little at low effort. Careful requests keep adaptive thinking.
  const thinkingOff = effort !== 'low' ? null
    : model.indexOf('haiku') !== -1 ? { type: 'disabled' }
      : model.indexOf('sonnet-5-5') !== -1 ? { type: 'between_tools' }
        : null;
  const response = await fetch(CLAUDE_URL, {
    method: 'POST',
    headers: {
      'content-type': 'application/json',
      'x-api-key': key,
      'anthropic-version': ANTHROPIC_VERSION,
      'anthropic-dangerous-direct-browser-access': 'true',
    },
    body: JSON.stringify(Object.assign({
      model: model,
      max_tokens: request.maxTokens,
      // The instructions are the same on every call; when too short to cache this simply does nothing.
      system: [{ type: 'text', text: request.instructions, cache_control: { type: 'ephemeral' } }],
      output_config: { effort: effort, format: { type: 'json_schema', schema: request.schema } },
      messages: [{ role: 'user', content: request.content }],
    }, thinkingOff ? { thinking: thinkingOff } : {})),
  });

  const data = await response.json().catch(() => null);
  const usage = data && data.usage;
  if (request.meter && usage) {
    request.meter.model = model;
    request.meter.calls++;
    request.meter.input += usage.input_tokens || 0;
    request.meter.output += usage.output_tokens || 0;
    request.meter.cacheRead += usage.cache_read_input_tokens || 0;
    request.meter.cacheWrite += usage.cache_creation_input_tokens || 0;
  }
  if (!response.ok) {
    const detail = data && data.error && data.error.message ? data.error.message : 'HTTP ' + response.status;
    if (response.status === 401 || response.status === 403) {
      throw new FatalError('API key Claude không dùng được: ' + detail);
    }
    if (response.status === 400 || response.status === 404) {
      throw new FatalError('Claude từ chối yêu cầu (kiểm tra tên model): ' + detail);
    }
    throw new Error('Claude lỗi: ' + detail);
  }
  if (data.stop_reason === 'refusal') {
    throw new Error('Claude không dịch đoạn này.');
  }
  if (data.stop_reason === 'max_tokens') {
    throw new Error('Câu trả lời của Claude bị cắt giữa chừng.');
  }

  const text = (data.content || []).filter((b) => b.type === 'text').map((b) => b.text).join('');
  try {
    return JSON.parse(text);
  } catch (e) {
    throw new Error('Claude trả về dữ liệu không đọc được.');
  }
}

function claudeKey(settings) {
  const key = (settings.claudeKey || '').trim();
  if (!key) {
    throw new FatalError('Chưa nhập API key Claude (bấm biểu tượng tiện ích → Cài đặt).');
  }
  return key;
}

/**
 * Reads and translates the text in one video frame (JPEG, base64). Always uses Claude, whatever the subtitle
 * provider is. Returns blocks { kind, vi, box: [x0, y0, x1, y1] in image pixels, lines }.
 */
async function readFrame(message) {
  const settings = await self.YTVS.load();
  const key = claudeKey(settings);
  const context = {
    video: message.video || {},
    glossary: settings.glossary.trim() || undefined,
    previous: message.previous || [],
    image_size: [message.width, message.height],
  };
  const reply = await claudeRequest(key, settings, {
    instructions: FRAME_INSTRUCTIONS, schema: FRAME_REPLY_SCHEMA, maxTokens: CLAUDE_FRAME_MAX_TOKENS,
    content: [
      { type: 'image', source: { type: 'base64', media_type: 'image/jpeg', data: message.image } },
      { type: 'text', text: JSON.stringify(context) },
    ],
  });
  const items = Array.isArray(reply.items) ? reply.items : [];
  return items.filter((item) => item && typeof item.vi === 'string' && item.vi.trim() &&
    Array.isArray(item.box) && item.box.length === 4 && item.box[2] > item.box[0] && item.box[3] > item.box[1])
    .map((item) => ({
      kind: item.kind === 'subtitle' ? 'subtitle' : 'text',
      vi: item.vi.trim(),
      box: item.box.map((v, i) => Math.max(0, Math.min(v, i % 2 === 0 ? message.width : message.height))),
      lines: Number.isInteger(item.lines) && item.lines > 0 ? item.lines : 1,
    }));
}

// ---------- Local text recognition (offscreen page) ----------

async function ensureOffscreen() {
  if (await chrome.offscreen.hasDocument()) {
    return;
  }
  if (!creatingOffscreen) {
    creatingOffscreen = chrome.offscreen.createDocument({
      url: OFFSCREEN_URL,
      reasons: ['WORKERS'],
      justification: 'Runs the text recognition model on video frames.',
    }).finally(() => {
      creatingOffscreen = null;
    });
  }
  await creatingOffscreen;
}

async function askOffscreen(request) {
  for (let attempt = 0; ; attempt++) {
    try {
      return await chrome.runtime.sendMessage(request);
    } catch (error) {
      // "Receiving end does not exist": the page is still loading its script. When it never answers, its script is
      // missing: the extension was loaded from the source folder instead of the build output.
      if (attempt >= OFFSCREEN_RETRIES) {
        throw new FatalError('Trang đọc chữ không chạy. Hãy chạy build.ps1 rồi nạp thư mục chrome-youtube\\dist ' +
          '(không phải thư mục chrome-youtube) trong chrome://extensions.');
      }
      await new Promise((resolve) => setTimeout(resolve, OFFSCREEN_RETRY_MS));
    }
  }
}

/** Same text despite small OCR differences (case, punctuation, spacing). */
function textKey(text) {
  return text.toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim();
}

/** Edit distance of two strings, as a likeness from 0 (nothing shared) to 1 (equal). */
function likeness(a, b) {
  let previous = Array.from({ length: b.length + 1 }, (_, j) => j);
  for (let i = 1; i <= a.length; i++) {
    const row = [i];
    for (let j = 1; j <= b.length; j++) {
      row[j] = Math.min(previous[j] + 1, row[j - 1] + 1, previous[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
    }
    previous = row;
  }
  return 1 - previous[b.length] / Math.max(a.length, b.length, 1);
}

/** The key in map for this text: the same key, or one read from the same text with a few letters misread. */
function findText(map, key) {
  if (map.has(key)) {
    return key;
  }
  if (key.length < OCR_FUZZY_MIN_LENGTH) {
    return null;
  }
  for (const other of map.keys()) {
    const longer = Math.max(key.length, other.length);
    if (Math.abs(key.length - other.length) <= longer * (1 - OCR_SAME_TEXT) && likeness(key, other) >= OCR_SAME_TEXT) {
      return other;
    }
  }
  return null;
}

/** Starts translating texts read locally; frames read while it runs find them pending. */
function startOcrTranslation(texts, message) {
  const keys = texts.map(textKey);
  const request = translate({ lines: texts, previous: message.previous || [], video: message.video || {} })
    .then((translated) => {
      // A line the translator left out shows as read, so it is not asked for again on every frame.
      keys.forEach((key, i) => {
        ocrTranslations.set(key, translated[i] || ocrDrafts.get(key) || texts[i]);
        ocrDrafts.delete(key);
      });
      while (ocrTranslations.size > OCR_CACHE_MAX) {
        ocrTranslations.delete(ocrTranslations.keys().next().value);
      }
    }, (error) => {
      ocrTranslateError = error;
    })
    .finally(() => keys.forEach((key) => ocrPending.delete(key)));
  keys.forEach((key) => ocrPending.set(key, request));
}

/** Google's translation of texts, or null when it takes longer than waitMs or fails. */
async function googleDraft(texts, waitMs) {
  let timer = 0;
  const late = new Promise((resolve) => {
    timer = setTimeout(() => resolve(null), waitMs);
  });
  try {
    return await Promise.race([translateWithGoogle(texts).catch(() => null), late]);
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Reads the text in one video frame on this computer. Text translated before comes back at once. New text is sent
 * for translation without waiting for it; with Claude translating and quick drafts on, Google's translation (a few
 * hundred ms) is waited for and shown until Claude's arrives. The reply says pending while any text waits for its
 * final translation, so the page reads again soon and finds it.
 * Returns { items: [{ kind, text, vi, draft, box, lines }], pending, ms }.
 */
async function ocrFrame(message) {
  if (ocrTranslateError) {
    const error = ocrTranslateError;
    ocrTranslateError = null;
    throw error;
  }
  const settings = await self.YTVS.load();
  await ensureOffscreen();
  const result = await askOffscreen({ type: 'ocr-offscreen', image: message.image });
  if (!result || !result.ok) {
    throw new Error('Đọc chữ trên máy lỗi: ' + (result ? result.error : 'trang đọc chữ không trả lời'));
  }

  // A caption track on screen gives the dialogue: burned-in subtitles are only located (vi ''), not translated.
  const skipped = (block) => Boolean(message.skipSubtitles) && block.kind === 'subtitle';
  const missing = [];
  for (const block of result.blocks) {
    if (skipped(block)) {
      continue;
    }
    const key = textKey(block.text);
    if (findText(ocrTranslations, key) === null && findText(ocrPending, key) === null &&
        !missing.some((text) => textKey(text) === key)) {
      missing.push(block.text);
    }
  }
  if (missing.length > 0) {
    startOcrTranslation(missing, message);
    if (settings.provider === 'claude' && settings.quickDraft) {
      const drafts = await googleDraft(missing, OCR_DRAFT_WAIT_MS);
      missing.forEach((text, i) => {
        const key = textKey(text);
        // Claude may already have answered while Google was asked.
        if (drafts && drafts[i] && !ocrTranslations.has(key)) {
          ocrDrafts.set(key, drafts[i]);
        }
      });
      while (ocrDrafts.size > OCR_DRAFTS_MAX) {
        ocrDrafts.delete(ocrDrafts.keys().next().value);
      }
    }
  }

  const items = [];
  let pending = false;
  for (const block of result.blocks) {
    if (skipped(block)) {
      items.push({
        kind: block.kind, text: block.text, vi: '', box: [block.box.x0, block.box.y0, block.box.x1, block.box.y1],
        lines: block.lines,
      });
      continue;
    }
    const key = textKey(block.text);
    const known = findText(ocrTranslations, key);
    const draft = known === null ? findText(ocrDrafts, key) : null;
    if (known === null) {
      pending = true;
    }
    if (known === null && draft === null) {
      continue;
    }
    items.push({
      kind: block.kind,
      text: block.text,
      vi: known !== null ? ocrTranslations.get(known) : ocrDrafts.get(draft),
      draft: known === null,
      box: [block.box.x0, block.box.y0, block.box.x1, block.box.y1],
      lines: block.lines,
    });
  }
  return { items: items, pending: pending, ms: result.ms };
}

// ---------- Video notes ----------

/**
 * Reads a video's whole transcript once and writes notes for its translation: who talks to whom with the pronouns
 * to use, names to keep, recurring terms. Returns them as plain text for the translation prompt.
 */
async function videoNotes(message, meter) {
  const settings = await self.YTVS.load();
  const key = claudeKey(settings);
  const transcript = (message.transcript || []).join('\n').slice(0, TRANSCRIPT_MAX_CHARS);
  const reply = await claudeRequest(key, settings, {
    instructions: NOTES_INSTRUCTIONS, schema: NOTES_SCHEMA, maxTokens: CLAUDE_CAREFUL_MAX_TOKENS, effort: 'medium',
    content: JSON.stringify({ video: message.video || {}, transcript: transcript }), meter: meter,
  });
  return renderNotes(reply);
}

function renderNotes(notes) {
  const lines = [];
  if (notes.summary) {
    lines.push('Summary: ' + notes.summary);
  }
  const speakers = Array.isArray(notes.speakers) ? notes.speakers : [];
  if (speakers.length > 0) {
    lines.push('Speakers and pronouns:');
    for (const s of speakers) {
      lines.push(`- ${s.name} (${s.role}) to ${s.talks_to}: self "${s.self}", other "${s.other}"`);
    }
  }
  const names = Array.isArray(notes.names) ? notes.names.filter(Boolean) : [];
  if (names.length > 0) {
    lines.push('Names to keep as written: ' + names.join(', '));
  }
  const terms = Array.isArray(notes.terms) ? notes.terms : [];
  if (terms.length > 0) {
    lines.push('Terms: ' + terms.map((t) => `${t.term} -> ${t.vi}`).join('; '));
  }
  return lines.join('\n');
}
