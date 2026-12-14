// Content script on youtube.com: receives the caption track the player loaded (from hook.js), translates it in
// chunks through the background worker (the part being watched first), keeps the result per video, and draws the
// Vietnamese subtitle over the player in place of YouTube's own captions.
(() => {
  'use strict';

  const { Captions } = self.YTVS;

  const HOOK_SOURCE = 'ytvs-hook';
  /** Subtitle groups sent in one translation request. */
  const CHUNK_SIZE = 30;
  /** Translated groups sent along as context for the next chunk. */
  const CONTEXT_LINES = 6;
  /** Quick pass (Claude): lines per request, how far ahead of playback it looks, and its wait when all is done (ms). */
  const QUICK_LINES = 8;
  const QUICK_LOOKAHEAD = 12;
  const QUICK_IDLE_MS = 400;
  /** Attempts per chunk before giving up on it. */
  const MAX_TRIES = 3;
  const RETRY_DELAY_MS = 2000;
  /** Saved videos kept; the oldest are removed past this. */
  const CACHE_MAX_VIDEOS = 300;
  const CACHE_PRUNE_COUNT = 50;
  const CACHE_PREFIX = 'ytvs-cache|';
  /** Bump when grouping changes so old cached translations are not matched to new groups. */
  const CACHE_FORMAT = 'g2';
  /** How long an error stays on screen (ms). */
  const ERROR_SHOW_MS = 8000;
  /** Font size as a share of the player height, at 100 %. */
  const FONT_SHARE_OF_HEIGHT = 0.052;
  const MIN_FONT_PX = 16;
  /** Space left between the subtitle and burned-in subtitles under it, and above the player controls (px). */
  const BURNED_GAP_PX = 6;
  const CONTROLS_CLEAR_PX = 68;
  /** Wait this long into a video before turning CC on by itself (s). */
  const AUTO_CC_AFTER_S = 1;

  let settings = Object.assign({}, self.YTVS.DEFAULTS, self.YTVS.LOCAL_KEYS);
  /** The caption track being shown; see startTrack. */
  let track = null;
  let generation = 0;
  let autoCcVideo = '';
  let ui = null;
  let errorUntil = 0;
  /** Reads burned-in subtitles and other text in the picture when settings.screenText is on. */
  const screenText = self.YTVS.ScreenText.create(showError);
  let infoVideo = '';
  /** Title, channel and description of the video on screen, for the screen-text reader. */
  let info = null;

  // ---------- settings ----------

  const ready = self.YTVS.load().then((loaded) => {
    settings = loaded;
  });

  chrome.storage.onChanged.addListener((changes) => {
    const before = translationSetup();
    let settingChanged = false;
    for (const [key, change] of Object.entries(changes)) {
      if (key in self.YTVS.DEFAULTS || key in self.YTVS.LOCAL_KEYS) {
        settings[key] = change.newValue === undefined ? (self.YTVS.DEFAULTS[key] ?? '') : change.newValue;
        settingChanged = true;
      }
    }
    // Cache writes land here too; only settings matter.
    if (!settingChanged) {
      return;
    }
    // A new provider, model or key, or turning back on: translate again (cached results are kept per provider).
    if (track && (translationSetup() !== before || ('enabled' in changes && settings.enabled))) {
      startTrack(track.source);
    }
    errorUntil = 0;
    screenText.resume();
  });

  function translationSetup() {
    return [settings.provider, settings.claudeModel, settings.claudeKey, settings.carefulTranslation, settings.glossary].join('|');
  }

  /** Short hash of a string, to tell cached translations made with different glossaries apart. */
  function hashOf(text) {
    let hash = 5381;
    for (let i = 0; i < text.length; i++) {
      hash = ((hash << 5) + hash + text.charCodeAt(i)) | 0;
    }
    return (hash >>> 0).toString(36);
  }

  // ---------- page helpers ----------

  function currentVideoId() {
    const url = new URL(location.href);
    const fromQuery = url.searchParams.get('v');
    if (fromQuery) {
      return fromQuery;
    }
    const match = url.pathname.match(/^\/(?:shorts|embed|live)\/([\w-]{11})/);
    return match ? match[1] : '';
  }

  function findPlayer() {
    return document.querySelector('#movie_player') || document.querySelector('.html5-video-player');
  }

  function videoTitle() {
    const heading = document.querySelector('h1.ytd-watch-metadata, #title h1');
    const text = heading ? heading.textContent : document.title.replace(/ - YouTube$/, '');
    return (text || '').trim();
  }

  /**
   * Title, channel and description of the video: from the player (hook.js) when it is this video, otherwise from the
   * page (the page can still show the previous video's title just after moving to another one).
   */
  function videoInfo(videoId, details) {
    if (details && details.videoId === videoId && details.title) {
      return { title: details.title, channel: details.channel, description: details.description };
    }
    const channel = document.querySelector('ytd-watch-metadata ytd-channel-name a, #owner #channel-name a');
    return { title: videoTitle(), channel: channel ? channel.textContent.trim() : '', description: '' };
  }

  function captionsOn(player) {
    const button = player.querySelector('.ytp-subtitles-button');
    return !button || button.getAttribute('aria-pressed') !== 'false';
  }

  // ---------- caption tracks ----------

  window.addEventListener('message', (event) => {
    const data = event.data;
    if (event.source !== window || !data || data.source !== HOOK_SOURCE) {
      return;
    }
    let url;
    try {
      url = new URL(data.url, location.href);
    } catch (e) {
      return;
    }
    const params = url.searchParams;
    const source = {
      videoId: params.get('v') || currentVideoId(),
      lang: params.get('lang') || '',
      kind: params.get('kind') || '',
      tlang: params.get('tlang') || '',
      text: data.text,
      details: data.details,
    };
    source.key = [source.videoId, source.lang, source.kind, source.tlang].join('|');
    // The player loads the same track again now and then; keep the work already done.
    if (track && track.source.key === source.key && track.source.text === source.text) {
      return;
    }
    startTrack(source);
  });

  /** Starts showing (and translating) a caption track; any older track's work stops. */
  async function startTrack(source) {
    await ready;
    const cues = Captions.parse(source.text, source.kind === 'asr');
    if (cues.length === 0) {
      return;
    }
    const groups = Captions.group(cues);
    const target = (source.tlang || source.lang).toLowerCase();
    const myGeneration = ++generation;
    const chunks = [];
    for (let from = 0; from < groups.length; from += CHUNK_SIZE) {
      chunks.push({ from: from, to: Math.min(from + CHUNK_SIZE, groups.length), state: 'todo', tries: 0 });
    }
    track = {
      source: source,
      generation: myGeneration,
      groups: groups,
      translations: new Array(groups.length).fill(null),
      // Per group: true once translated by the main (chunk) pass; quick translations are shown but not cached.
      final: new Array(groups.length).fill(false),
      // Groups the quick pass asked for already (it does not ask twice).
      quickAsked: new Array(groups.length).fill(false),
      chunks: chunks,
      // Already Vietnamese: leave YouTube's own captions alone.
      isVietnamese: target === 'vi' || target.startsWith('vi-'),
      cacheKey: CACHE_PREFIX + [CACHE_FORMAT, settings.provider, claudeSetup(), source.key].join('|'),
      notesKey: CACHE_PREFIX + ['notes', CACHE_FORMAT, settings.claudeModel, source.key].join('|'),
      video: videoInfo(source.videoId, source.details),
      notes: '',
      notesTried: false,
      stopped: false,
      // Not translating because nobody would see it (see trackWanted); render() starts it when that changes.
      waiting: false,
      running: false,
      quickRunning: false,
      // Claude tokens spent on this track, per pass (see addUsage).
      usage: {},
    };
    if (track.isVietnamese || !settings.enabled) {
      return;
    }
    pruneCache().catch(() => {});
    const t = track;
    await loadCache(t);
    if (isCurrent(t)) {
      runTrack(t);
    }
  }

  /**
   * Whether the caption track is worth translating now. With text in the picture on and CC off the player can still
   * load a track (an auto-generated one, say) that is never shown; translating it would only cost API calls.
   */
  function trackWanted() {
    const player = findPlayer();
    return !settings.screenText || !player || captionsOn(player);
  }

  /**
   * Writes the notes (once) and translates what is left, unless the track is not wanted now. With Claude, a quick
   * pass runs beside it so the lines being watched are not left in English while the notes and the careful chunks
   * take their time.
   */
  async function runTrack(t) {
    if (t.running) {
      return;
    }
    if (!trackWanted()) {
      t.waiting = true;
      return;
    }
    t.waiting = false;
    t.running = true;
    if (settings.provider === 'claude') {
      quickPass(t);
    }
    try {
      if (!t.notesTried && settings.provider === 'claude' && t.chunks.some((c) => c.state !== 'done')) {
        t.notesTried = true;
        await loadNotes(t);
      }
      if (isCurrent(t)) {
        await translateTrack(t);
      }
    } finally {
      t.running = false;
    }
  }

  /** What else decides a Claude translation besides the track: model, careful mode, glossary. */
  function claudeSetup() {
    if (settings.provider !== 'claude') {
      return '';
    }
    return [settings.claudeModel, settings.carefulTranslation ? 'careful' : 'fast', hashOf(settings.glossary || '')].join('|');
  }

  /**
   * Gets the notes for this video (pronouns, names, terms) made from its whole transcript: from the cache, or by
   * asking Claude once. Without notes the translation still goes on.
   */
  async function loadNotes(t) {
    const stored = cacheIgnored() ? null : (await chrome.storage.local.get(t.notesKey))[t.notesKey];
    if (stored && typeof stored.notes === 'string') {
      t.notes = stored.notes;
      return;
    }
    t.preparingNotes = true;
    let reply;
    try {
      reply = await chrome.runtime.sendMessage({ type: 'videoNotes', video: t.video, transcript: t.groups.map((g) => g.text) });
    } catch (e) {
      reply = null;
    }
    t.preparingNotes = false;
    if (reply) {
      addUsage(t, 'notes', reply.usage);
    }
    if (reply && reply.ok && reply.notes) {
      t.notes = reply.notes;
      console.debug('[Phụ đề Việt] ghi chú video:\n' + reply.notes);
      chrome.storage.local.set({ [t.notesKey]: { time: Date.now(), notes: reply.notes } });
    } else if (reply && !reply.ok) {
      showError(reply.error);
    }
  }

  function isCurrent(t) {
    return track === t && t.generation === generation;
  }

  // ---------- translation ----------

  function nextChunk(t, video) {
    const index = Math.max(0, Captions.indexAt(t.groups, video ? video.currentTime * 1000 : 0));
    const at = t.chunks.findIndex((c) => index >= c.from && index < c.to);
    const order = t.chunks.slice(Math.max(0, at)).concat(t.chunks.slice(0, Math.max(0, at)));
    return order.find((c) => c.state === 'todo') || null;
  }

  async function translateTrack(t) {
    while (isCurrent(t) && settings.enabled && !t.stopped) {
      // CC turned off while text in the picture is on: pause until it is wanted again.
      if (!trackWanted()) {
        t.waiting = true;
        break;
      }
      const chunk = nextChunk(t, document.querySelector('video'));
      if (!chunk) {
        break;
      }
      chunk.state = 'busy';
      const lines = t.groups.slice(chunk.from, chunk.to).map((g) => g.text);
      const previous = [];
      for (let i = Math.max(0, chunk.from - CONTEXT_LINES); i < chunk.from; i++) {
        if (t.translations[i]) {
          previous.push({ src: t.groups[i].text, vi: t.translations[i] });
        }
      }

      let reply;
      try {
        reply = await chrome.runtime.sendMessage({
          type: 'translate', lines: lines, previous: previous, video: t.video, notes: t.notes, careful: true,
        });
      } catch (e) {
        // The extension was reloaded or updated: this page's script is orphaned.
        reply = { ok: false, error: 'Tiện ích vừa được cập nhật, hãy tải lại trang.', fatal: true };
      }
      if (!isCurrent(t)) {
        return;
      }
      if (reply) {
        addUsage(t, 'main', reply.usage);
      }

      if (reply && reply.ok) {
        reply.translations.forEach((text, i) => {
          if (text) {
            t.translations[chunk.from + i] = text;
            t.final[chunk.from + i] = true;
          }
        });
        chunk.state = 'done';
        saveCache(t);
      } else {
        showError(reply ? reply.error : 'Không dịch được.');
        if (reply && reply.fatal) {
          chunk.state = 'todo';
          t.stopped = true;
          break;
        }
        chunk.tries++;
        chunk.state = chunk.tries >= MAX_TRIES ? 'failed' : 'todo';
        await new Promise((resolve) => setTimeout(resolve, RETRY_DELAY_MS * chunk.tries));
      }
    }
    if (isCurrent(t) && t.chunks.every((c) => c.state === 'done' || c.state === 'failed') && Object.keys(t.usage).length) {
      console.debug('[Phụ đề Việt] dịch xong cả video (' + t.groups.length + ' câu, ' +
        t.groups.reduce((n, g) => n + g.text.length, 0) + ' ký tự). Token:', JSON.stringify(t.usage));
    }
  }

  /**
   * Quick pass: keeps the next few lines from the playback position translated, fast and without waiting for the
   * video notes (they are used once they exist). The main pass replaces these translations as it reaches them.
   */
  async function quickPass(t) {
    if (t.quickRunning) {
      return;
    }
    t.quickRunning = true;
    try {
      while (isCurrent(t) && settings.enabled && !t.stopped && trackWanted() && !t.final.every(Boolean)) {
        const video = document.querySelector('video');
        const at = Math.max(0, Captions.indexAt(t.groups, video ? video.currentTime * 1000 : 0));
        // The next untranslated line close ahead, and the untranslated lines right after it.
        let from = -1;
        for (let i = at; i < Math.min(t.groups.length, at + QUICK_LOOKAHEAD); i++) {
          if (!t.translations[i] && !t.quickAsked[i]) {
            from = i;
            break;
          }
        }
        if (from < 0) {
          await new Promise((resolve) => setTimeout(resolve, QUICK_IDLE_MS));
          continue;
        }
        let to = from;
        while (to < t.groups.length && to - from < QUICK_LINES && !t.translations[to] && !t.quickAsked[to]) {
          t.quickAsked[to] = true;
          to++;
        }
        const previous = [];
        for (let i = Math.max(0, from - CONTEXT_LINES); i < from; i++) {
          if (t.translations[i]) {
            previous.push({ src: t.groups[i].text, vi: t.translations[i] });
          }
        }
        let reply;
        try {
          reply = await chrome.runtime.sendMessage({
            type: 'translate', lines: t.groups.slice(from, to).map((g) => g.text), previous: previous,
            video: t.video, notes: t.notes, careful: false,
          });
        } catch (e) {
          return;
        }
        if (!isCurrent(t)) {
          return;
        }
        if (reply) {
          addUsage(t, 'quick', reply.usage);
        }
        if (reply && reply.ok) {
          reply.translations.forEach((text, i) => {
            // The main pass may have answered meanwhile; its translation stays.
            if (text && !t.final[from + i]) {
              t.translations[from + i] = text;
            }
          });
        } else if (reply && reply.fatal) {
          return;
        } else {
          await new Promise((resolve) => setTimeout(resolve, RETRY_DELAY_MS));
        }
      }
    } finally {
      t.quickRunning = false;
    }
  }

  // ---------- cache (chrome.storage.local) ----------

  /**
   * For measuring: with sessionStorage 'ytvs-nocache' set to '1' (from the page's console) saved translations and
   * notes are ignored, so the whole track is translated again and its token count logged.
   */
  function cacheIgnored() {
    try {
      return sessionStorage.getItem('ytvs-nocache') === '1';
    } catch (e) {
      return false;
    }
  }

  /** Adds a reply's token counts to the track's total for that pass ('notes', 'main', 'quick') and logs them. */
  function addUsage(t, pass, usage) {
    if (!usage || !usage.calls) {
      return;
    }
    const total = t.usage[pass] || { model: usage.model, calls: 0, input: 0, output: 0, cacheRead: 0, cacheWrite: 0 };
    for (const field of ['calls', 'input', 'output', 'cacheRead', 'cacheWrite']) {
      total[field] += usage[field] || 0;
    }
    t.usage[pass] = total;
    console.debug('[Phụ đề Việt] token ' + pass + ':', JSON.stringify(usage), '| tổng:', JSON.stringify(t.usage));
  }

  async function loadCache(t) {
    if (cacheIgnored()) {
      return;
    }
    const stored = (await chrome.storage.local.get(t.cacheKey))[t.cacheKey];
    if (!stored || !Array.isArray(stored.items) || stored.items.length !== t.groups.length) {
      return;
    }
    t.translations = stored.items.map((s) => s || null);
    t.final = t.translations.map(Boolean);
    for (const chunk of t.chunks) {
      if (t.final.slice(chunk.from, chunk.to).every(Boolean)) {
        chunk.state = 'done';
      }
    }
  }

  /** Saves the main pass's translations only: a quick one would otherwise pass for final next time. */
  function saveCache(t) {
    const items = t.translations.map((s, i) => (t.final[i] ? s : null));
    return chrome.storage.local.set({ [t.cacheKey]: { time: Date.now(), items: items } });
  }

  async function pruneCache() {
    const all = await chrome.storage.local.get(null);
    const keys = Object.keys(all).filter((k) => k.startsWith(CACHE_PREFIX));
    if (keys.length > CACHE_MAX_VIDEOS) {
      keys.sort((a, b) => (all[a].time || 0) - (all[b].time || 0));
      await chrome.storage.local.remove(keys.slice(0, CACHE_PRUNE_COUNT));
    }
  }

  // ---------- drawing ----------

  function buildUi() {
    const root = document.createElement('div');
    root.className = 'ytvs-overlay';
    const box = document.createElement('div');
    box.className = 'ytvs-box';
    const original = document.createElement('div');
    original.className = 'ytvs-original';
    const vietnamese = document.createElement('div');
    vietnamese.className = 'ytvs-vi';
    box.append(original, vietnamese);
    root.append(box);
    const status = document.createElement('div');
    status.className = 'ytvs-status';
    return { root, box, original, vietnamese, status, player: null, height: 0 };
  }

  /**
   * Removes the speaker-change marks ">>" of auto-generated subtitles from a line on screen. They are kept in what is
   * sent to Claude, where they help tell the speakers apart; a mark inside a line starts a new line instead.
   */
  function withoutSpeakerMarks(text) {
    return text.replace(/^\s*(?:>>|&gt;&gt;)\s*/, '').replace(/\s*(?:>>|&gt;&gt;)\s*/g, '\n').trim();
  }

  function setText(element, text) {
    if (element.textContent !== text) {
      element.textContent = text;
    }
  }

  function showError(message) {
    if (!ui) {
      return;
    }
    setText(ui.status, 'Phụ đề Việt: ' + message);
    ui.status.classList.add('ytvs-error');
    errorUntil = Date.now() + ERROR_SHOW_MS;
  }

  function updateStatus(t) {
    if (Date.now() < errorUntil) {
      return;
    }
    ui.status.classList.remove('ytvs-error');
    const busy = t && !t.isVietnamese && settings.enabled && !t.stopped && !t.waiting &&
      t.chunks.some((c) => c.state !== 'done' && c.state !== 'failed');
    if (busy && t.preparingNotes) {
      setText(ui.status, 'Đang đọc cả video để ghi chú xưng hô, tên riêng…');
    } else if (busy) {
      const done = t.chunks.filter((c) => c.state === 'done').length;
      setText(ui.status, 'Đang dịch phụ đề… ' + Math.round((done / t.chunks.length) * 100) + '%');
    } else {
      setText(ui.status, '');
    }
  }

  function tryAutoCaptions(player, video, videoId) {
    // Videos read from the picture usually have burned-in subtitles; CC on top would show them twice.
    if (!settings.autoCaptions || settings.screenText || autoCcVideo === videoId || video.currentTime < AUTO_CC_AFTER_S) {
      return;
    }
    autoCcVideo = videoId;
    const button = player.querySelector('.ytp-subtitles-button');
    if (button && button.getAttribute('aria-pressed') === 'false' && button.offsetParent !== null) {
      button.click();
    }
  }

  function render() {
    requestAnimationFrame(render);
    const player = findPlayer();
    const video = player && player.querySelector('video');
    if (!player || !video) {
      return;
    }
    if (!ui) {
      ui = buildUi();
    }
    if (ui.player !== player || !ui.root.isConnected) {
      player.append(ui.root, ui.status);
      ui.player = player;
    }

    const videoId = currentVideoId();
    const t = track && track.source.videoId === videoId ? track : null;
    if (settings.enabled && !t && videoId) {
      tryAutoCaptions(player, video, videoId);
    }
    // CC turned on, or text in the picture turned off: the waiting track is needed now.
    if (t && t.waiting && settings.enabled && isCurrent(t) && trackWanted()) {
      runTrack(t);
    }
    updateStatus(t);
    if (!info || infoVideo !== videoId || (t && info.title !== t.video.title)) {
      infoVideo = videoId;
      info = t ? t.video : videoInfo(videoId, null);
    }
    // Any caption track on screen (ours or YouTube's Vietnamese one) gives the dialogue; the picture reader then
    // leaves burned-in subtitles alone so the same line is not shown twice.
    const captionsShown = Boolean(settings.enabled && t && captionsOn(player));
    screenText.update(player, video, settings, videoId, info, captionsShown);

    const active = settings.enabled && t && !t.isVietnamese && captionsOn(player);
    player.classList.toggle('ytvs-on', Boolean(active));
    if (!active) {
      ui.root.hidden = true;
      return;
    }

    const height = player.clientHeight;
    const scale = (settings.fontScale || 100) / 100;
    if (height !== ui.height || ui.scale !== scale) {
      ui.height = height;
      ui.scale = scale;
      ui.root.style.fontSize = Math.max(MIN_FONT_PX, height * FONT_SHARE_OF_HEIGHT * scale) + 'px';
    }
    // Burned-in subtitles found by the picture reader: sit just above them instead of on top of them.
    const burnedTop = screenText.burnedSubtitleTop();
    const bottom = burnedTop === null ? ''
      : Math.max(height - burnedTop + BURNED_GAP_PX, player.classList.contains('ytp-autohide') ? 0 : CONTROLS_CLEAR_PX) + 'px';
    if (ui.root.style.bottom !== bottom) {
      ui.root.style.bottom = bottom;
    }

    const now = video.currentTime * 1000;
    const index = Captions.indexAt(t.groups, now);
    const group = index >= 0 && now < t.groups[index].end ? t.groups[index] : null;
    if (!group) {
      ui.root.hidden = true;
      return;
    }
    const translated = t.translations[index];
    ui.root.hidden = false;
    // Not translated yet: show the original line so nothing is missed.
    const showOriginal = settings.mode === 'both' && translated;
    ui.original.hidden = !showOriginal;
    setText(ui.original, showOriginal ? withoutSpeakerMarks(group.text) : '');
    setText(ui.vietnamese, withoutSpeakerMarks(translated || group.text));
    ui.vietnamese.classList.toggle('ytvs-pending', !translated);
  }

  requestAnimationFrame(render);
})();
