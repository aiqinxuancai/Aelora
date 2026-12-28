import { $, html } from './core.js';
import { readPreference, writePreference } from './preferences.js';
import { createDanmaku, parseDanmaku, DANMAKU_FILE_LIMIT } from './danmaku.js';

const PREFERENCE = 'aelora.danmaku';
const LEGACY_PREFERENCE = 'aria2fast.danmaku';
const DEFAULT_OPACITY = 75;

export const danmakuControls = html`<button type="button" id="player-danmaku" role="switch" aria-checked="false" disabled>弹幕</button><details id="player-danmaku-settings" class="player-danmaku-settings"><summary>弹幕设置</summary><div class="player-danmaku-panel"><label data-danmaku-sources hidden>弹幕来源<select id="player-danmaku-source"><option value="" disabled>选择弹幕来源</option></select></label><button type="button" id="player-danmaku-online" hidden>从弹弹play PC 获取</button><label>导入弹幕文件<input type="file" id="player-danmaku-file" accept=".xml,.json,application/xml,text/xml,application/json"></label><label for="player-danmaku-opacity"><span>不透明度 <output id="player-danmaku-opacity-value" for="player-danmaku-opacity"></output></span><input type="range" id="player-danmaku-opacity" min="10" max="100" step="5"></label><p class="hint" id="player-danmaku-status" role="status"></p></div></details>`;

export function bindDanmaku(video, sources, onlineUrl) {
  const overlay = $('#player-danmaku-layer');
  const renderer = createDanmaku(video, overlay);
  const toggle = $('#player-danmaku');
  const select = $('#player-danmaku-source');
  const fetchOnline = $('#player-danmaku-online');
  const fileInput = $('#player-danmaku-file');
  const status = $('#player-danmaku-status');
  const opacityInput = $('#player-danmaku-opacity');
  const opacityValue = $('#player-danmaku-opacity-value');
  let saved = null;
  try {
    saved = JSON.parse(readPreference(PREFERENCE, LEGACY_PREFERENCE));
  } catch {}
  let enabled = saved?.enabled !== false;
  let opacity = Number.isFinite(saved?.opacity) ? Math.min(100, Math.max(10, saved.opacity)) : DEFAULT_OPACITY;
  let active = '',
    generation = 0,
    controller = null;
  const retainedSources = new Map();
  const remember = () => writePreference(PREFERENCE, JSON.stringify({ enabled, opacity }));
  const updateOpacity = () => {
    opacityInput.value = opacity;
    opacityValue.textContent = opacity + '%';
    renderer.setOpacity(opacity / 100);
  };
  const updateToggle = () => {
    toggle.disabled = !active && (!onlineUrl || fetchOnline.disabled);
    toggle.setAttribute('aria-checked', String(!!active && enabled));
    renderer.setEnabled(!!active && enabled);
  };
  for (const source of sources) select.add(new Option(source.label, source.url));
  select.value = active;
  select.parentElement.hidden = !sources.length;
  fetchOnline.hidden = !onlineUrl;
  status.textContent = sources.length ? '正在读取弹幕…' : '可导入 XML 或 JSON 弹幕文件。';
  updateOpacity();
  updateToggle();

  function show(key, comments) {
    active = key;
    select.value = key;
    renderer.setComments(comments);
    updateToggle();
    status.textContent = '已加载 ' + comments.length + ' 条弹幕。';
  }

  async function load(key, read, { label, enable = false } = {}) {
    const request = ++generation;
    controller?.abort();
    const abort = new AbortController();
    controller = abort;
    const online = key === 'online';
    fetchOnline.disabled = online;
    updateToggle();
    status.textContent = online ? '正在匹配并获取在线弹幕…' : '正在读取弹幕…';
    try {
      const text = await read(abort.signal);
      if (request !== generation) return;
      const comments = parseDanmaku(text);
      if (!comments.length) throw new Error('文件中没有可显示的弹幕');
      if (label) {
        let option = [...select.options].find(option => option.value === key);
        if (!option) {
          option = new Option('', key);
          select.add(option);
        }
        option.textContent = label;
        select.parentElement.hidden = false;
        retainedSources.set(key, comments);
      }
      if (enable) {
        enabled = true;
        remember();
      }
      if (online) fetchOnline.textContent = '重新获取在线弹幕';
      show(key, comments);
    } catch (error) {
      if (request !== generation) return;
      select.value = active;
      status.textContent = '无法加载弹幕：' + error.message;
      if (online) fetchOnline.textContent = '重试获取在线弹幕';
    } finally {
      if (request === generation) {
        controller = null;
        fetchOnline.disabled = false;
        updateToggle();
      }
    }
  }

  const readSource = async (url, signal) => {
    const response = await fetch(url, { signal });
    if (!response.ok) {
      const error = await response.json().catch(() => null);
      throw new Error(error?.error || '读取失败（' + response.status + '）');
    }
    return response.text();
  };
  const loadSource = url => load(url, signal => readSource(url, signal));
  const loadOnline = enable =>
    load('online', signal => readSource(onlineUrl, signal), { label: '弹弹play PC', enable });
  fetchOnline.onclick = () => loadOnline(true);
  select.onchange = () => {
    const key = select.value;
    if (retainedSources.has(key)) {
      generation++;
      controller?.abort();
      controller = null;
      fetchOnline.disabled = false;
      show(key, retainedSources.get(key));
    } else loadSource(key);
  };
  fileInput.onchange = () => {
    const file = fileInput.files[0];
    fileInput.value = '';
    if (!file) return;
    if (file.size > DANMAKU_FILE_LIMIT) {
      status.textContent = '弹幕文件不能超过 10 MB。';
      return;
    }
    load('local', () => file.text(), { label: file.name + '（本次播放）', enable: true });
  };
  toggle.onclick = () => {
    if (!active) {
      loadOnline(true);
      return;
    }
    enabled = !enabled;
    updateToggle();
    remember();
  };
  opacityInput.oninput = () => {
    opacity = Number(opacityInput.value);
    updateOpacity();
    remember();
  };
  if (sources.length) loadSource(sources[0].url);
  else if (onlineUrl && enabled) loadOnline(false);

  return () => {
    generation++;
    controller?.abort();
    renderer.destroy();
  };
}
