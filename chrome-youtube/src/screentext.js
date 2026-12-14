// "Text in the picture" mode: reads burned-in subtitles and other text shown in the video (titles, signs, slides)
// from the video frames, either on this computer (the recognition model in the extension, white outlined text) or
// with Claude (any text), and draws the Vietnamese over the place it was read from.
//
// A few times a second a small grayscale copy of the frame is compared with the frame last sent; when some part of
// it changed (and not too soon after the last request) the frame is read, which returns each text block with its
// box, kind and translation. Labels for text in the scene disappear as soon as their area of the picture
// changes; subtitles stay until the next reply.
(() => {
  'use strict';

  /** How often a frame is checked for changes (ms). */
  const SAMPLE_MS = 200;
  /**
   * Per reader ('local': the model in the extension, free; 'claude': Claude reads the picture, paid): fewest ms
   * between two requests, requests out at the same time (the newest frame's reply wins), JPEG quality, and the
   * background message that does the reading, and the grid of cells used to see changes (finer cells notice a
   * subtitle line changing on a still picture; reading locally is free, so it can afford more reads).
   */
  const ENGINES = {
    local: { gapMs: 250, maxInFlight: 1, jpegQuality: 0.92, message: 'ocrFrame', cellsX: 16, cellsY: 15 },
    claude: { gapMs: 700, maxInFlight: 2, jpegQuality: 0.8, message: 'readFrame', cellsX: 8, cellsY: 6 },
  };
  /** After a failed read, wait this long before the next one (ms). */
  const ERROR_BACKOFF_MS = 3000;
  /** Size of the grayscale copy used to see changes. */
  const THUMB_W = 160;
  const THUMB_H = 90;
  /** Mean brightness change (0-255) of one cell (the largest change decides) that counts as new content. */
  const CHANGE_LEVEL = 10;
  /** Mean brightness change inside a text label's box that hides the label. */
  const LABEL_GONE_LEVEL = 16;
  /** Frames darker than this on average are skipped (black screens, protected videos). */
  const BLACK_LEVEL = 6;
  /** Width of the frame sent: for Claude 1280x720 is about 1,200 image tokens and is not resized by the API. */
  const SEND_MAX_WIDTH = 1280;
  /** A subtitle read with its top below this share of the picture height counts as burned in. */
  const BURNED_MIN_TOP = 0.6;
  /** Subtitle lines sent back as context for pronouns. */
  const HISTORY_LINES = 4;
  /** Smallest label font (px) for text in the scene. */
  const MIN_FONT_PX = 11;
  /** Label font size of text in the scene as a share of one original text line's height. */
  const FONT_SHARE_OF_LINE = 0.78;
  /** Subtitle font size as a share of the picture's height, and its smallest size (px), before the font setting. */
  const SUBTITLE_FONT_SHARE = 0.052;
  const MIN_SUBTITLE_FONT_PX = 16;

  /**
   * Creates the screen-text reader. showError(message) shows an error to the viewer.
   * Call update(player, video, settings, videoId, info) every animation frame (info: the video's title and channel).
   */
  function create(showError) {
    const thumbCanvas = document.createElement('canvas');
    thumbCanvas.width = THUMB_W;
    thumbCanvas.height = THUMB_H;
    const thumbContext = thumbCanvas.getContext('2d', { willReadFrequently: true });
    const sendCanvas = document.createElement('canvas');

    const layer = document.createElement('div');
    layer.className = 'ytvs-screen';

    let videoId = '';
    let lastSample = 0;
    let lastRequest = 0;
    let inFlight = 0;
    /** Number of the last request sent and of the one whose reply is on screen. */
    let sentNumber = 0;
    let shownNumber = 0;
    let stopped = false;
    let sentThumb = null;
    /** Blocks on screen: { kind, vi, box: [x0, y0, x1, y1] as 0-1 shares, lines, thumb, element }. */
    let blocks = [];
    let history = [];
    let layout = '';
    /** A caption track is on screen: it gives the dialogue, so burned-in subtitles are only located, not shown. */
    let captionsShown = false;
    /** Top of the highest burned-in subtitle seen in this video, as a share of the picture height (or null). */
    let burnedTop = null;
    /** The picture's place in the player (px), from the last place(). */
    let picture = null;

    function reset() {
      blocks.forEach((b) => b.element.remove());
      blocks = [];
      history = [];
      sentThumb = null;
      shownNumber = sentNumber;
      layout = '';
      burnedTop = null;
    }

    function grabThumb(video) {
      thumbContext.drawImage(video, 0, 0, THUMB_W, THUMB_H);
      const rgba = thumbContext.getImageData(0, 0, THUMB_W, THUMB_H).data;
      const luma = new Uint8Array(THUMB_W * THUMB_H);
      let sum = 0;
      for (let i = 0, p = 0; i < luma.length; i++, p += 4) {
        luma[i] = (rgba[p] * 77 + rgba[p + 1] * 150 + rgba[p + 2] * 29) >> 8;
        sum += luma[i];
      }
      return { luma: luma, mean: sum / luma.length };
    }

    /** Mean absolute difference of two thumbs inside a box given in 0-1 shares. */
    function regionChange(a, b, x0, y0, x1, y1) {
      const left = Math.max(0, Math.floor(x0 * THUMB_W));
      const top = Math.max(0, Math.floor(y0 * THUMB_H));
      const right = Math.min(THUMB_W, Math.max(left + 1, Math.ceil(x1 * THUMB_W)));
      const bottom = Math.min(THUMB_H, Math.max(top + 1, Math.ceil(y1 * THUMB_H)));
      let sum = 0;
      for (let y = top; y < bottom; y++) {
        for (let x = left; x < right; x++) {
          const i = y * THUMB_W + x;
          sum += Math.abs(a.luma[i] - b.luma[i]);
        }
      }
      return sum / ((right - left) * (bottom - top));
    }

    function largestCellChange(a, b, cellsX, cellsY) {
      let largest = 0;
      for (let cy = 0; cy < cellsY; cy++) {
        for (let cx = 0; cx < cellsX; cx++) {
          largest = Math.max(largest, regionChange(a, b, cx / cellsX, cy / cellsY, (cx + 1) / cellsX, (cy + 1) / cellsY));
        }
      }
      return largest;
    }

    function engineOf(settings) {
      return ENGINES[settings.screenTextEngine] || ENGINES.local;
    }

    async function read(video, thumb, settings, info) {
      const engine = engineOf(settings);
      inFlight++;
      lastRequest = Date.now();
      sentThumb = thumb;
      const forVideo = videoId;
      const number = ++sentNumber;

      const scale = Math.min(1, SEND_MAX_WIDTH / video.videoWidth);
      sendCanvas.width = Math.round(video.videoWidth * scale);
      sendCanvas.height = Math.round(video.videoHeight * scale);
      sendCanvas.getContext('2d').drawImage(video, 0, 0, sendCanvas.width, sendCanvas.height);
      const image = sendCanvas.toDataURL('image/jpeg', engine.jpegQuality).split(',')[1];
      // The canvas is reused by the next request; keep this frame's size.
      const width = sendCanvas.width;
      const height = sendCanvas.height;
      const started = Date.now();

      let reply;
      try {
        reply = await chrome.runtime.sendMessage({
          type: engine.message, image: image, width: width, height: height,
          video: info ? { title: info.title, channel: info.channel } : {}, previous: history.slice(-HISTORY_LINES),
          skipSubtitles: captionsShown,
        });
      } catch (e) {
        reply = { ok: false, error: 'Tiện ích vừa được cập nhật, hãy tải lại trang.', fatal: true };
      }
      inFlight--;
      console.debug('[Phụ đề Việt] đọc khung hình #' + number + ' (' + engine.message + '):', Date.now() - started, 'ms',
        reply && reply.ms ? '(đọc chữ ' + reply.ms + ' ms)' : '');
      // Another video, or a newer frame's reply is already shown.
      if (forVideo !== videoId || number < shownNumber) {
        return;
      }
      if (!reply || !reply.ok) {
        showError(reply ? reply.error : 'Không đọc được chữ trong hình.');
        if (reply && reply.fatal) {
          stopped = true;
        }
        lastRequest = Date.now() + ERROR_BACKOFF_MS;
        return;
      }
      shownNumber = number;
      logTimings(reply.items, started);
      show(reply.items, thumb, width, height, settings);
      // Some text is still being translated: read again soon even if the picture stays the same.
      if (reply.pending && number === sentNumber) {
        sentThumb = null;
      }
    }

    /** For the console: how long after a subtitle was first read its draft and its final translation showed. */
    const timings = new Map();
    function logTimings(items, frameSent) {
      for (const item of items) {
        if (item.kind !== 'subtitle' || !item.text) {
          continue;
        }
        const key = item.text.toLowerCase();
        let entry = timings.get(key);
        if (!entry) {
          entry = { first: frameSent, draft: false, final: false };
          timings.set(key, entry);
          if (timings.size > 50) {
            timings.delete(timings.keys().next().value);
          }
        }
        const step = item.draft ? 'draft' : 'final';
        if (!entry[step]) {
          entry[step] = true;
          console.debug('[Phụ đề Việt] ' + (item.draft ? 'bản nháp' : 'bản dịch') + ' sau', Date.now() - entry.first,
            'ms:', item.text, '→', item.vi);
        }
      }
    }

    /**
     * One subtitle label for all subtitle lines read in a frame: lines read apart would each be placed over their
     * own line and cover one another.
     */
    function mergeSubtitles(items) {
      const subtitles = items.filter((item) => item.kind === 'subtitle');
      if (subtitles.length < 2) {
        return items;
      }
      const merged = {
        kind: 'subtitle',
        text: subtitles.map((item) => item.text || '').join(' ').trim(),
        vi: subtitles.map((item) => item.vi).join('\n'),
        draft: subtitles.some((item) => item.draft),
        box: [
          Math.min(...subtitles.map((item) => item.box[0])), Math.min(...subtitles.map((item) => item.box[1])),
          Math.max(...subtitles.map((item) => item.box[2])), Math.max(...subtitles.map((item) => item.box[3])),
        ],
        lines: subtitles.reduce((n, item) => n + Math.max(1, item.lines || 1), 0),
      };
      return items.filter((item) => item.kind !== 'subtitle').concat([merged]);
    }

    function show(items, thumb, width, height, settings) {
      blocks.forEach((b) => b.element.remove());
      blocks = [];
      // Where burned-in subtitles sit (lower part of the picture only, so a title read as a subtitle does not count).
      for (const item of items) {
        const top = item.box[1] / height;
        if (item.kind === 'subtitle' && top >= BURNED_MIN_TOP) {
          burnedTop = burnedTop === null ? top : Math.min(burnedTop, top);
        }
      }
      const shown = items.filter((item) => item.vi && !(captionsShown && item.kind === 'subtitle'));
      for (const item of mergeSubtitles(shown)) {
        const [x0, y0, x1, y1] = item.box;
        const block = {
          kind: item.kind,
          vi: item.vi,
          box: [x0 / width, y0 / height, x1 / width, y1 / height],
          lines: Math.max(1, item.lines || 1),
          thumb: thumb,
          element: document.createElement('div'),
        };
        block.element.className = 'ytvs-label ytvs-' + block.kind + (settings.mode === 'both' ? ' ytvs-above' : '');
        block.element.textContent = block.vi;
        layer.append(block.element);
        blocks.push(block);
        // The same subtitle is read many times while it is on screen; keep it once. Quick drafts are not context.
        const last = history[history.length - 1];
        if (block.kind === 'subtitle' && !item.draft && !(last && last.vi === item.vi)) {
          history.push(item.text ? { src: item.text, vi: item.vi } : { vi: item.vi });
        }
      }
      history = history.slice(-HISTORY_LINES);
      layout = '';
    }

    /** Places the layer over the picture (inside any black bars) and the labels over their boxes. */
    function place(player, video, settings) {
      const playerRect = player.getBoundingClientRect();
      const videoRect = video.getBoundingClientRect();
      const ratio = video.videoWidth / video.videoHeight || 16 / 9;
      let width = videoRect.width;
      let height = videoRect.height;
      if (width / height > ratio) {
        width = height * ratio;
      } else {
        height = width / ratio;
      }
      const left = videoRect.left - playerRect.left + (videoRect.width - width) / 2;
      const top = videoRect.top - playerRect.top + (videoRect.height - height) / 2;
      picture = { top: top, height: height };
      const scale = (settings.fontScale || 100) / 100;
      const key = [left, top, width, height, blocks.length, scale].join('|');
      if (key === layout) {
        return;
      }
      layout = key;
      Object.assign(layer.style, { left: left + 'px', top: top + 'px', width: width + 'px', height: height + 'px' });
      for (const block of blocks) {
        const [x0, y0, x1, y1] = block.box;
        const above = block.element.classList.contains('ytvs-above');
        // Subtitles get one size like normal subtitles; text in the scene follows the size of what it translates.
        const fontSize = block.kind === 'subtitle'
          ? Math.max(MIN_SUBTITLE_FONT_PX, height * SUBTITLE_FONT_SHARE * scale)
          : Math.max(MIN_FONT_PX, (((y1 - y0) * height) / block.lines) * FONT_SHARE_OF_LINE * scale);
        Object.assign(block.element.style, {
          left: ((x0 + x1) / 2) * width + 'px',
          top: y0 * height + 'px',
          // Covering the original: at least as large as it. Above it: only as wide as the Vietnamese.
          minWidth: above ? '' : (x1 - x0) * width + 'px',
          minHeight: above ? '' : (y1 - y0) * height + 'px',
          fontSize: fontSize + 'px',
        });
      }
    }

    function update(player, video, settings, currentVideoId, info, captionsOnScreen) {
      const on = settings.enabled && settings.screenText && currentVideoId && !stopped &&
        document.visibilityState === 'visible' && video.readyState >= 2 && video.videoWidth > 0 &&
        !player.classList.contains('ad-showing');
      if (currentVideoId !== videoId) {
        videoId = currentVideoId;
        reset();
      }
      captionsShown = Boolean(captionsOnScreen);
      for (const block of blocks) {
        if (block.kind === 'subtitle' && captionsShown) {
          block.element.hidden = true;
        }
      }
      if (layer.parentNode !== player) {
        player.append(layer);
      }
      layer.hidden = !on;
      if (!on) {
        return;
      }
      place(player, video, settings);

      const now = Date.now();
      if (now - lastSample < SAMPLE_MS) {
        return;
      }
      lastSample = now;

      let thumb;
      try {
        thumb = grabThumb(video);
      } catch (e) {
        stopped = true;
        showError('Video này không cho chụp hình, không đọc được chữ.');
        return;
      }
      if (thumb.mean < BLACK_LEVEL) {
        return;
      }

      // Scene text whose part of the picture changed is no longer there.
      for (const block of blocks) {
        if (block.kind !== 'subtitle') {
          block.element.hidden = regionChange(block.thumb, thumb, ...block.box) > LABEL_GONE_LEVEL;
        }
      }

      const engine = engineOf(settings);
      if (inFlight >= engine.maxInFlight || now - lastRequest < engine.gapMs) {
        return;
      }
      if (sentThumb && largestCellChange(sentThumb, thumb, engine.cellsX, engine.cellsY) < CHANGE_LEVEL) {
        return;
      }
      read(video, thumb, settings, info);
    }

    /** Lets a stopped reader try again (after the settings change). */
    function resume() {
      stopped = false;
      sentThumb = null;
    }

    /** Top of the burned-in subtitles in player px, when this reader is on and has seen some; else null. */
    function burnedSubtitleTop() {
      if (layer.hidden || burnedTop === null || !picture) {
        return null;
      }
      return picture.top + burnedTop * picture.height;
    }

    return { update, resume, burnedSubtitleTop };
  }

  self.YTVS = Object.assign(self.YTVS || {}, { ScreenText: { create } });
})();
