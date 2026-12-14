// Runs in the page's own JavaScript world (MAIN) before YouTube's scripts. The YouTube player downloads a caption
// track from /api/timedtext when captions are turned on; that request carries a proof-of-origin token the extension
// cannot make itself, so instead of fetching captions we copy the player's own response and post it to content.js.
(() => {
  'use strict';

  const MESSAGE_SOURCE = 'ytvs-hook';
  const TIMEDTEXT_PATH = '/api/timedtext';

  const isTimedText = (url) => typeof url === 'string' && url.indexOf(TIMEDTEXT_PATH) !== -1;

  /** Longest video description passed on (characters). */
  const DESCRIPTION_MAX = 1500;

  /** Title, channel and description of the video the player has loaded (empty when not known). */
  const videoDetails = () => {
    try {
      const player = document.getElementById('movie_player');
      const response = player && typeof player.getPlayerResponse === 'function' ? player.getPlayerResponse() : null;
      const details = (response && response.videoDetails) || {};
      return {
        videoId: details.videoId || '',
        title: details.title || '',
        channel: details.author || '',
        description: (details.shortDescription || '').slice(0, DESCRIPTION_MAX),
      };
    } catch (e) {
      return { videoId: '', title: '', channel: '', description: '' };
    }
  };

  const post = (url, text) => {
    if (typeof text === 'string' && text.length > 0) {
      window.postMessage({ source: MESSAGE_SOURCE, url: url, text: text, details: videoDetails() }, location.origin);
    }
  };

  const originalFetch = window.fetch;
  window.fetch = function (input) {
    const result = originalFetch.apply(this, arguments);
    try {
      const url = typeof input === 'string' ? input : input && input.url;
      if (isTimedText(url)) {
        result.then((response) => response.clone().text()).then((text) => post(url, text)).catch(() => {});
      }
    } catch (e) {
      // Never break the page's own request.
    }
    return result;
  };

  const originalOpen = XMLHttpRequest.prototype.open;
  XMLHttpRequest.prototype.open = function (method, url) {
    this.__ytvsUrl = String(url);
    return originalOpen.apply(this, arguments);
  };

  const originalSend = XMLHttpRequest.prototype.send;
  XMLHttpRequest.prototype.send = function () {
    if (isTimedText(this.__ytvsUrl)) {
      this.addEventListener('load', () => {
        try {
          const text = this.responseType === '' || this.responseType === 'text'
            ? this.responseText
            : (typeof this.response === 'string' ? this.response : '');
          post(this.responseURL || this.__ytvsUrl, text);
        } catch (e) {
          // Ignore unreadable responses.
        }
      });
    }
    return originalSend.apply(this, arguments);
  };
})();
