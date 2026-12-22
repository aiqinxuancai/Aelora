export const DANMAKU_FILE_LIMIT = 10 * 1024 * 1024;
const MAX_COMMENTS = 50000;
const MAX_TEXT = 160;
const BILIBILI_MODES = { 1: 'scroll', 2: 'scroll', 3: 'scroll', 4: 'bottom', 5: 'top', 6: 'reverse' };
const DPLAYER_MODES = { 0: 'scroll', 1: 'top', 2: 'bottom' };
const NAMED_MODES = {
  scroll: 'scroll',
  reverse: 'reverse',
  top: 'top',
  bottom: 'bottom',
  right: 'scroll',
  left: 'reverse'
};

function number(value) {
  if (typeof value === 'number' || (typeof value === 'string' && value.trim())) return Number(value);
  return NaN;
}

function cssColor(value) {
  if (typeof value === 'string' && /^#(?:[0-9a-f]{3}|[0-9a-f]{6})$/i.test(value)) return value;
  const color = number(value);
  return Number.isInteger(color) && color >= 0 && color <= 0xffffff
    ? '#' + color.toString(16).padStart(6, '0')
    : '#ffffff';
}

function comment(time, text, mode, color, size) {
  const at = number(time);
  if (!Number.isFinite(at) || at < 0 || typeof text !== 'string' || typeof mode !== 'string') return null;
  const content = text.replace(/[\s\u0000-\u001f\u007f-\u009f]+/g, ' ').trim();
  if (!content) return null;
  let displayed = '',
    length = 0;
  for (const character of content) {
    if (length++ === MAX_TEXT) break;
    displayed += character;
  }
  const font = number(size);
  return {
    time: at,
    text: displayed,
    mode,
    color: cssColor(color),
    size: Number.isFinite(font) ? Math.max(14, Math.min(36, font)) : 25
  };
}

function jsonMode(value, numbers) {
  if (value == null) return 'scroll';
  if (typeof value !== 'string' && typeof value !== 'number') return undefined;
  const key = String(value).toLowerCase();
  return NAMED_MODES[key] ?? numbers[key];
}

function jsonComment(item) {
  if (Array.isArray(item)) {
    if (item.length === 2) return comment(item[0], item[1], 'scroll');
    const [time, type, color, author, text] = item;
    return comment(time, item.length === 4 ? author : text, jsonMode(type, DPLAYER_MODES), color);
  }
  if (item && typeof item === 'object') {
    const mode = item.mode == null ? jsonMode(item.type, DPLAYER_MODES) : jsonMode(item.mode, BILIBILI_MODES);
    return comment(item.time, item.text, mode, item.color, item.size);
  }
  return null;
}

/** Bilibili XML or timed JSON comments, with timestamps in seconds. */
export function parseDanmaku(text) {
  if (text.length > DANMAKU_FILE_LIMIT) throw new Error('弹幕文件不能超过 10 MB');
  const source = text.trim();
  let entries, read;
  if (source.startsWith('<')) {
    if (/<!DOCTYPE/i.test(source)) throw new Error('弹幕 XML 不支持文档类型声明');
    const xml = new DOMParser().parseFromString(source, 'application/xml');
    if (xml.querySelector('parsererror')) throw new Error('无法读取弹幕 XML');
    entries = xml.querySelectorAll('d[p]');
    read = entry => {
      const [time, mode, size, color] = entry.getAttribute('p').split(',', 4);
      return comment(time, entry.textContent, BILIBILI_MODES[mode?.trim()], color, size);
    };
  } else {
    let data;
    try {
      data = JSON.parse(source);
    } catch {
      throw new Error('无法读取弹幕 JSON');
    }
    entries = Array.isArray(data) ? data : (data?.comments ?? data?.data);
    if (!Array.isArray(entries)) throw new Error('弹幕 JSON 需要包含弹幕列表');
    read = jsonComment;
  }
  const comments = [];
  for (const entry of entries) {
    const parsed = read(entry);
    if (parsed) comments.push(parsed);
    if (comments.length === MAX_COMMENTS) break;
  }
  return comments.sort((a, b) => a.time - b.time);
}

const SCROLL_TIME = 6;
const FIXED_TIME = 4;
const MAX_VISIBLE = 40;
const MAX_PER_FRAME = 24;
const EDGE = 4;
const ROW_GAP = 3;
const TEXT_GAP = 16;

function upperBound(comments, time) {
  let first = 0,
    last = comments.length;
  while (first < last) {
    const middle = (first + last) >>> 1;
    if (comments[middle].time <= time) first = middle + 1;
    else last = middle;
  }
  return first;
}

function scrolling(item) {
  return item.mode === 'scroll' || item.mode === 'reverse';
}

function position(item, time, width) {
  if (!scrolling(item)) return (width - item.width) / 2;
  const progress = (time - item.time) / SCROLL_TIME;
  return item.mode === 'reverse'
    ? (width + item.width) * progress - item.width
    : width - (width + item.width) * progress;
}

function blocksLane(item, other, time, width) {
  if (!scrolling(item) || other.mode !== item.mode) return true;
  // Check the gap at both ends of the overlap. Both comments travel at a constant speed.
  const gap = at =>
    item.mode === 'reverse'
      ? position(other, at, width) - position(item, at, width) - item.width
      : position(item, at, width) - position(other, at, width) - other.width;
  return gap(time) < TEXT_GAP || gap(Math.min(item.end, other.end)) < TEXT_GAP;
}

function lane(item, active, time, width, height) {
  const bottom = item.mode === 'bottom';
  const blocked = active
    .filter(other => blocksLane(item, other, time, width))
    .map(other => ({ start: bottom ? height - other.y - other.height : other.y, height: other.height }))
    .sort((a, b) => a.start - b.start);
  let top = EDGE;
  for (const row of blocked) {
    if (top + item.height + ROW_GAP <= row.start) break;
    top = Math.max(top, row.start + row.height + ROW_GAP);
  }
  if (top + item.height + EDGE > height) return null;
  return bottom ? height - top - item.height : top;
}

/** Paint comments from the media clock so pause, seek, buffering and playback rate stay in sync. */
export function createDanmaku(video, overlay) {
  let comments = [],
    active = [],
    next = 0,
    frame = 0,
    enabled = false,
    lastTime = null,
    width = 0,
    height = 0;

  function clear() {
    for (const item of active) item.element.remove();
    active = [];
    lastTime = null;
  }

  function stop() {
    if (frame) cancelAnimationFrame(frame);
    frame = 0;
  }

  function paint() {
    const time = video.currentTime;
    if (!enabled || !comments.length || video.seeking || video.ended || !Number.isFinite(time)) return;
    const w = overlay.clientWidth,
      h = overlay.clientHeight;
    if (!w || !h) return;
    if (w !== width || h !== height || (lastTime !== null && (time < lastTime || time - lastTime >= SCROLL_TIME)))
      clear();
    if (time === lastTime) return;
    if (lastTime === null) next = upperBound(comments, time - SCROLL_TIME);
    lastTime = time;
    width = w;
    height = h;

    if (active.length)
      active = active.filter(item => {
        if (item.end > time) return true;
        item.element.remove();
        return false;
      });

    const end = upperBound(comments, time);
    const start = Math.max(next, end - MAX_PER_FRAME);
    next = end;
    if (start < end && active.length < MAX_VISIBLE) {
      const batch = [];
      const fragment = document.createDocumentFragment();
      const scale = Math.max(0.7, Math.min(1.25, w / 640));
      for (let index = start; index < end && batch.length < MAX_VISIBLE - active.length; index++) {
        const entry = comments[index];
        const expiry = entry.time + (scrolling(entry) ? SCROLL_TIME : FIXED_TIME);
        if (expiry <= time) continue;
        const element = document.createElement('span');
        element.className = 'danmaku-comment';
        element.dataset.mode = entry.mode;
        element.textContent = entry.text;
        element.style.color = entry.color;
        element.style.fontSize = Math.round(entry.size * scale) + 'px';
        fragment.append(element);
        batch.push({ ...entry, element, end: expiry });
      }
      overlay.append(fragment);
      // Measure all new nodes before updating their styles to keep layout work bounded.
      for (const item of batch) {
        item.width = item.element.offsetWidth;
        item.height = item.element.offsetHeight;
      }
      for (const item of batch) {
        const y = lane(item, active, time, w, h);
        if (y === null) {
          item.element.remove();
          continue;
        }
        item.y = y;
        item.element.style.top = y + 'px';
        active.push(item);
      }
    }
    for (const item of active)
      item.element.style.transform = 'translateX(' + position(item, time, w).toFixed(2) + 'px)';
  }

  function schedule() {
    if (!frame && enabled && comments.length && !video.paused && !video.ended && !video.seeking)
      frame = requestAnimationFrame(tick);
  }
  function tick() {
    frame = 0;
    paint();
    schedule();
  }
  function sync() {
    paint();
    schedule();
  }
  function reset() {
    stop();
    clear();
    sync();
  }
  function hide() {
    stop();
    clear();
  }
  function pause() {
    stop();
    paint();
  }

  const events = {
    playing: sync,
    timeupdate: paint,
    ratechange: sync,
    pause,
    seeking: hide,
    seeked: reset,
    loadedmetadata: reset,
    emptied: hide,
    ended: hide
  };
  for (const [type, handler] of Object.entries(events)) video.addEventListener(type, handler);
  const resize = new ResizeObserver(sync);
  resize.observe(overlay);

  return {
    setComments(items) {
      comments = items;
      reset();
    },
    setEnabled(value) {
      if (enabled === value) return;
      enabled = value;
      if (enabled) reset();
      else hide();
    },
    setOpacity(value) {
      if (Number.isFinite(value)) overlay.style.opacity = String(Math.min(1, Math.max(0, value)));
    },
    destroy() {
      hide();
      resize.disconnect();
      for (const [type, handler] of Object.entries(events)) video.removeEventListener(type, handler);
    }
  };
}
