// Settings shared by the content script, the background service worker and the options page.
// Everything is in chrome.storage.sync except the API key, which stays on this computer (chrome.storage.local).
(() => {
  'use strict';

  const DEFAULTS = {
    /** Translate and show subtitles at all. */
    enabled: true,
    /** 'vi' shows only the Vietnamese line; 'both' shows the original line above it. */
    mode: 'both',
    /** Subtitle size in percent of the default size. */
    fontScale: 100,
    /** 'google' (free, no key) or 'claude' (Anthropic API key needed). */
    provider: 'claude',
    /** Claude model used when provider is 'claude'. */
    claudeModel: 'claude-haiku-5-5',
    /** Turn YouTube's CC on by itself when a video starts, so there is a track to translate. */
    autoCaptions: true,
    /** Translate subtitle tracks with thinking at medium effort (slower start, better pronouns); Claude only. */
    carefulTranslation: true,
    /**
     * Text read in the picture with Claude as translator: show Google's translation at once and swap in Claude's
     * when it arrives, a second or two later, so short lines are not gone before their translation.
     */
    quickDraft: true,
    /** Read burned-in subtitles and other text in the picture. */
    screenText: false,
    /** Who reads the picture: 'local' (model in the extension, free, white outlined text) or 'claude' (any text). */
    screenTextEngine: 'local',
  };

  /** Kept on this computer only: the API key, and the glossary (can pass sync's 8 KB per-item limit). */
  const LOCAL_KEYS = { claudeKey: '', glossary: '' };

  /** Reads all settings, with defaults for the ones never saved. */
  async function load() {
    const [synced, local] = await Promise.all([
      chrome.storage.sync.get(DEFAULTS),
      chrome.storage.local.get(LOCAL_KEYS),
    ]);
    return Object.assign({}, DEFAULTS, synced, local);
  }

  /** Saves some settings; the API key goes to local storage, the rest to sync. */
  async function save(values) {
    const synced = {};
    const local = {};
    for (const [key, value] of Object.entries(values)) {
      if (key in LOCAL_KEYS) {
        local[key] = value;
      } else {
        synced[key] = value;
      }
    }
    await Promise.all([
      Object.keys(synced).length ? chrome.storage.sync.set(synced) : null,
      Object.keys(local).length ? chrome.storage.local.set(local) : null,
    ]);
  }

  self.YTVS = Object.assign(self.YTVS || {}, { DEFAULTS, LOCAL_KEYS, load, save });
})();
