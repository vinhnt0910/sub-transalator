// Options page and popup: every field saves as soon as it changes; open YouTube tabs pick the change up at once.
(async () => {
  'use strict';

  const CACHE_PREFIX = 'ytvs-cache|';
  const SAVED_SHOW_MS = 1500;

  const settings = await self.YTVS.load();
  const checkboxes = ['enabled', 'autoCaptions', 'screenText', 'carefulTranslation', 'quickDraft'];
  const fields = ['mode', 'fontScale', 'provider', 'claudeKey', 'screenTextEngine', 'glossary'];
  const saved = document.getElementById('saved');
  let savedTimer = 0;

  function flashSaved(text) {
    saved.textContent = text;
    clearTimeout(savedTimer);
    savedTimer = setTimeout(() => { saved.textContent = ''; }, SAVED_SHOW_MS);
  }

  function refresh() {
    document.getElementById('fontScaleValue').textContent = document.getElementById('fontScale').value;
    document.getElementById('claude').hidden = document.getElementById('provider').value !== 'claude';
  }

  for (const id of checkboxes) {
    const input = document.getElementById(id);
    input.checked = Boolean(settings[id]);
    input.addEventListener('change', () => self.YTVS.save({ [id]: input.checked }).then(() => flashSaved('Đã lưu')));
  }

  for (const id of fields) {
    const input = document.getElementById(id);
    input.value = settings[id];
    input.addEventListener('change', () => {
      const value = input.type === 'range' ? Number(input.value) : input.value.trim();
      self.YTVS.save({ [id]: value }).then(() => flashSaved('Đã lưu'));
    });
    input.addEventListener('input', refresh);
  }

  // Model: a list of the current models, and "Khác" with a text box for any other model id.
  const modelList = document.getElementById('claudeModel');
  const modelOther = document.getElementById('claudeModelOther');
  const listed = [...modelList.options].map((o) => o.value).filter(Boolean);
  const current = settings.claudeModel || self.YTVS.DEFAULTS.claudeModel;
  modelList.value = listed.includes(current) ? current : '';
  modelOther.value = listed.includes(current) ? '' : current;
  modelOther.hidden = modelList.value !== '';

  function saveModel(value) {
    self.YTVS.save({ claudeModel: value }).then(() => flashSaved('Đã lưu'));
  }
  modelList.addEventListener('change', () => {
    modelOther.hidden = modelList.value !== '';
    if (modelList.value) {
      saveModel(modelList.value);
    } else {
      modelOther.focus();
    }
  });
  modelOther.addEventListener('change', () => {
    const value = modelOther.value.trim();
    if (value) {
      saveModel(value);
    }
  });

  document.getElementById('clearCache').addEventListener('click', async () => {
    const all = await chrome.storage.local.get(null);
    const keys = Object.keys(all).filter((k) => k.startsWith(CACHE_PREFIX));
    await chrome.storage.local.remove(keys);
    flashSaved('Đã xoá ' + keys.length + ' video');
  });

  refresh();
})();
