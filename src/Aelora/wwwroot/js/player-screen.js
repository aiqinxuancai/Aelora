import { $, html, raw, icon } from './core.js';
import { clock } from './media.js';
import { bindBackdropClose } from './dialog-events.js';

export const playerFrame = html`<div class="player-frame" tabindex="-1" role="region" aria-label="视频播放器">
  <video id="player" controls controlslist="nofullscreen" playsinline preload="metadata"></video>
  <div id="player-danmaku-layer" class="player-danmaku-layer" aria-hidden="true"></div>
  <div class="player-top">
    <button type="button" id="player-fullscreen" aria-pressed="false"></button>
    <strong id="player-heading"></strong>
    <button type="button" id="player-system" hidden></button>
    <button type="button" id="player-settings" aria-label="播放设置" aria-haspopup="dialog" aria-controls="player-drawer">${raw(icon('sliders'))}<span>设置</span></button>
    <button type="button" id="player-picker" aria-haspopup="dialog" aria-controls="player-drawer">${raw(icon('episodes'))}<span>选集</span></button>
  </div>
  <div class="player-bottom">
    <button type="button" id="player-play"></button>
    <a id="player-forward" hidden>${raw(icon('next'))}</a>
    <span id="player-time">0:00</span>
    <input id="player-seek" type="range" min="0" max="0" value="0" step="0.1" aria-label="播放进度">
    <span id="player-duration">0:00</span>
    <button type="button" id="player-mute"></button>
    <input id="player-volume" type="range" min="0" max="1" step="0.05" value="1" aria-label="音量">
  </div>
  <div class="player-message" role="status" hidden></div>
  <button type="button" id="player-resume" aria-label="播放" hidden>${raw(icon('play'))}</button>
  <div id="player-next" class="player-next" hidden></div>
  <dialog id="player-drawer" aria-labelledby="player-drawer-title">
    <div class="player-drawer-head"><h2 id="player-drawer-title"></h2>
      <button type="button" aria-label="关闭面板" autofocus>${raw(icon('close'))}</button>
    </div>
    <div class="player-drawer-body"></div>
  </dialog>
</div>`;

function setButton(button, glyph, label, showLabel = false) {
  button.title = label;
  button.setAttribute('aria-label', label);
  button.innerHTML = icon(glyph) + (showLabel ? html`<span>${label}</span>` : '');
}

// A single set of inputs keeps selections, imported files and event handlers in sync with the inline player.
function bindDrawer(drawer, wake) {
  const body = $('.player-drawer-body', drawer);
  let placeholder, wasInert;
  function restore() {
    if (!placeholder) return;
    body.firstElementChild.inert = wasInert;
    placeholder.replaceWith(body.firstElementChild);
    placeholder = null;
    wake();
  }
  function close() {
    drawer.close();
    restore(); // The native close event is queued and can arrive after the next episode loads.
  }
  function open(content, title) {
    wasInert = content.inert;
    placeholder = document.createComment('player controls');
    content.before(placeholder);
    body.replaceChildren(content);
    content.inert = false;
    $('#player-drawer-title').textContent = title;
    drawer.showModal();
    body.scrollTop = 0;
    centerEpisode(content);
    wake();
  }
  bindBackdropClose(drawer);
  drawer.addEventListener('close', () => {
    if (!drawer.open) restore();
  });
  $('.player-drawer-head button', drawer).onclick = close;
  drawer.onclick = event => {
    if (event.target.closest('.player-episodes a')) close();
  };
  return { open, close };
}

function centerEpisode(list) {
  const active = $('.player-episodes a.active', list);
  if (!active) return;
  const scroller = active.parentElement;
  const start = active.offsetTop - (scroller.clientHeight - active.offsetHeight) / 2;
  let row = active;
  while (row.previousElementSibling && row.previousElementSibling.offsetTop >= start) row = row.previousElementSibling;
  scroller.scrollTop = row.previousElementSibling ? row.offsetTop : 0;
}

// Allow for the controls in native WebVTT layout without shifting the video or changing the subtitle file.
function bindCaptions(video, signal) {
  const frame = video.parentElement;
  const original = new Map();
  function reset() {
    for (const [cue, line] of original) cue.line = line;
    original.clear();
  }
  function position() {
    if (!frame.matches('.is-immersive:not(.is-idle)')) return reset();
    // WebVTT counts rows from the top (0) or bottom (-1). Leave authored positions alone.
    const rows = Math.ceil(60 / Math.max(12, frame.clientHeight * 0.055));
    for (const track of video.textTracks) {
      if (track.mode !== 'showing') continue;
      for (const cue of track.activeCues || []) {
        if (!cue.snapToLines || original.has(cue) || !(cue.line === 'auto' || cue.line === 0)) continue;
        original.set(cue, cue.line);
        const top = cue.line === 0;
        // Chromium needs an explicit base row to redraw an already visible auto-positioned cue.
        if (cue.line === 'auto') cue.line = -1;
        cue.line = top ? rows : -rows - cue.text.split('\n').length;
      }
    }
  }
  video.addEventListener('cuechange', position, { capture: true, signal });
  video.addEventListener('emptied', reset, { signal });
  return position;
}

function bindTransport(video, on) {
  const play = $('#player-play');
  const resume = $('#player-resume');
  const seek = $('#player-seek');
  const elapsed = $('#player-time');
  const duration = $('#player-duration');
  let knownDuration = 0;
  const mute = $('#player-mute');
  const volume = $('#player-volume');
  const fill = range =>
    range.style.setProperty('--played', (Number(range.max) ? (100 * range.value) / range.max : 0) + '%');
  function updateTime() {
    if (seek.matches(':active')) return;
    seek.value = video.currentTime;
    preview();
  }
  function preview() {
    elapsed.textContent = clock(Number(seek.value));
    seek.setAttribute('aria-valuetext', elapsed.textContent);
    fill(seek);
  }
  function updateDuration() {
    const seconds = Number.isFinite(video.duration) ? video.duration : 0;
    seek.max = seconds;
    seek.disabled = !seconds;
    duration.textContent = seconds || knownDuration ? clock(seconds || knownDuration) : '--:--';
    updateTime();
  }
  function updatePlay() {
    const paused = video.paused;
    setButton(play, paused ? 'play' : 'pause', paused ? '播放' : '暂停');
    resume.hidden = !paused || video.ended || !video.readyState || !!video.error;
  }
  function updateVolume() {
    const silent = video.muted || !video.volume;
    setButton(mute, silent ? 'muted' : 'sound', silent ? '取消静音' : '静音');
    volume.value = silent ? 0 : video.volume;
    fill(volume);
  }
  function togglePlay() {
    if (video.paused) video.play().catch(updatePlay);
    else video.pause();
  }
  play.onclick = resume.onclick = togglePlay;
  mute.onclick = () => {
    if (!video.volume) {
      video.volume = 1;
      video.muted = false;
    } else video.muted = !video.muted;
  };
  volume.oninput = () => {
    video.volume = Number(volume.value);
    video.muted = !video.volume;
  };
  seek.oninput = preview;
  seek.onchange = () => {
    video.currentTime = Number(seek.value);
  };
  on(video, 'timeupdate', updateTime);
  on(video, 'waiting', () => video.parentElement.classList.add('is-buffering'));
  for (const event of ['playing', 'canplay', 'pause', 'error', 'emptied'])
    on(video, event, () => video.parentElement.classList.remove('is-buffering'));
  on(video, 'durationchange', updateDuration);
  on(video, 'volumechange', updateVolume);
  for (const event of ['play', 'pause', 'ended', 'loadedmetadata', 'error', 'emptied']) on(video, event, updatePlay);
  updatePlay();
  updateVolume();
  updateDuration();
  return {
    play,
    mute,
    togglePlay,
    setDurationHint(seconds) {
      knownDuration = seconds;
      updateDuration();
    }
  };
}

export function bindPlayerScreen(video) {
  const frame = video.parentElement;
  const fullscreen = $('#player-fullscreen');
  const system = $('#player-system');
  const bar = $('.player-bar');
  const list = $('.player-list');
  const notice = $('#player-notice');
  const message = $('.player-message');
  const settings = $('#player-settings');
  const picker = $('#player-picker');
  const forward = $('#player-forward');
  const nextBox = $('#player-next');
  const drawer = $('#player-drawer');
  const panel = bindDrawer(drawer, wake);
  const events = new AbortController();
  const on = (target, type, fn) => target.addEventListener(type, fn, { signal: events.signal });
  const landscape = matchMedia('(orientation: landscape) and (max-height: 550px) and (pointer: coarse)');
  const native = () => (document.fullscreenElement || document.webkitFullscreenElement) === frame;
  const request = () => {
    if (frame.requestFullscreen) return document.fullscreenEnabled !== false && frame.requestFullscreen;
    return document.webkitFullscreenEnabled !== false && frame.webkitRequestFullscreen;
  };
  const positionCaptions = bindCaptions(video, events.signal);
  let immersive = false;
  let automatic = false;
  let idleTimer;
  let dragging = false;

  function hide() {
    if (
      video.paused ||
      video.ended ||
      drawer.open ||
      dragging ||
      frame.querySelector('button:focus-visible, a:focus-visible, input:focus-visible')
    )
      return;
    frame.classList.add('is-idle');
    positionCaptions();
  }
  function wake() {
    clearTimeout(idleTimer);
    if (frame.classList.contains('is-idle')) {
      frame.classList.remove('is-idle');
      positionCaptions();
    }
    if (!video.paused && !drawer.open && !dragging) idleTimer = setTimeout(hide, 2700);
  }
  on(frame, 'pointermove', event => {
    if (event.pointerType === 'mouse') wake();
  });
  on(frame, 'focusin', event => {
    if (event.target.matches(':focus-visible')) wake();
  });
  on(frame, 'pointerdown', event => {
    if (event.target.closest('.player-bottom')) {
      dragging = true;
      wake();
    }
  });
  const release = () => {
    if (!dragging) return;
    dragging = false;
    wake();
  };
  on(window, 'pointerup', release);
  on(window, 'pointercancel', release);
  on(video, 'click', () => {
    if (immersive && !frame.classList.contains('is-idle')) hide();
    else wake();
  });
  for (const event of ['playing', 'pause', 'ended', 'seeking']) on(video, event, wake);

  function updateSystem() {
    const canOpenVideo =
      video.webkitEnterFullscreen && video.webkitSupportsFullscreen !== false && video.readyState > 0;
    system.hidden = !immersive || native() || (!request() && !canOpenVideo);
    if (system.hidden) return;
    if (request()) setButton(system, 'expand', '系统全屏', true);
    else {
      setButton(system, 'video', '系统播放', true);
      system.title = '使用系统播放器，网页弹幕和选集将暂时隐藏';
    }
  }
  function display(active, auto = false) {
    panel.close();
    immersive = active;
    automatic = auto;
    frame.classList.toggle('is-immersive', active);
    frame.classList.toggle('player-fullscreen-fallback', active && !native());
    video.controls = !active;
    fullscreen.setAttribute('aria-pressed', String(active));
    setButton(fullscreen, active ? 'collapse' : 'expand', active ? '退出全屏' : '全屏', !active);
    if (active) frame.append(notice);
    else $('.player-keys').before(notice);
    for (const element of [$('.sidebar'), $('.topbar'), $('.back-link'), bar, list]) element.inert = active;
    updateSystem();
    positionCaptions();
    wake();
    if (active) frame.focus({ preventScroll: true });
  }
  function fallback() {
    if (events.signal.aborted) return;
    display(true, automatic);
    system.hidden = true;
  }
  async function enterSystem() {
    if (!request()) {
      if (!immersive) display(true);
      else {
        try {
          video.webkitEnterFullscreen();
        } catch {
          system.hidden = true;
        }
      }
      return;
    }
    try {
      await request().call(frame);
    } catch {
      fallback();
    }
  }
  function exit() {
    if (native()) {
      const leave = document.exitFullscreen ?? document.webkitExitFullscreen;
      leave.call(document)?.catch(() => {});
    }
    display(false);
  }
  function syncFullscreen() {
    if (native()) display(true);
    else if (immersive && !frame.classList.contains('player-fullscreen-fallback')) display(false);
  }
  on(document, 'fullscreenchange', syncFullscreen);
  on(document, 'webkitfullscreenchange', syncFullscreen);
  on(frame, 'webkitfullscreenerror', fallback);
  on(video, 'loadedmetadata', updateSystem);
  on(video, 'webkitendfullscreen', wake);
  on(landscape, 'change', () => {
    if (landscape.matches && !immersive) display(true, true);
    else if (!landscape.matches && automatic) exit();
  });
  // Rotation has no user activation. A fixed frame keeps HTML subtitles, comments and controls accessible.
  display(landscape.matches, landscape.matches);
  fullscreen.onclick = () => (immersive ? exit() : enterSystem());
  system.onclick = enterSystem;
  settings.onclick = () => panel.open($('#player-options'), '播放设置');
  picker.onclick = () => panel.open(list, picker.title + ' · ' + $('.muted', list).textContent);

  const { play, mute, togglePlay, setDurationHint } = bindTransport(video, on);

  on(document, 'keydown', event => {
    if (
      event.defaultPrevented ||
      event.ctrlKey ||
      event.metaKey ||
      event.altKey ||
      event.isComposing ||
      $('#modal').open ||
      drawer.open
    )
      return;
    const key = event.key.toLowerCase();
    if (key === 'escape' && immersive) {
      event.preventDefault();
      exit();
      return;
    }
    const target = event.target;
    if (
      target.closest('input,textarea,select,[contenteditable]') ||
      (key === ' ' && target.closest('a,button,summary'))
    )
      return;
    const nativeControl = target === video && video.controls;
    if ((key === ' ' && !nativeControl) || key === 'k') togglePlay();
    else if ((key === 'arrowleft' || key === 'arrowright') && !nativeControl && video.readyState)
      video.currentTime = Math.max(0, video.currentTime + (key === 'arrowleft' ? -10 : 10));
    else if (key === 'f') fullscreen.click();
    else if (key === 'm') mute.click();
    else if (key === 'n' && !forward.hidden) forward.click();
    else return;
    event.preventDefault();
    wake();
  });

  return {
    loading() {
      panel.close();
      wake();
      notice.replaceChildren();
      setDurationHint(0);
      nextBox.hidden = bar.hidden = list.hidden = forward.hidden = true;
      bar.replaceChildren();
      list.replaceChildren();
      settings.disabled = picker.disabled = play.disabled = true;
      $('#player-heading').textContent = '';
      message.hidden = false;
      message.innerHTML = '<span class="loading">正在载入视频…</span>';
      if (!immersive) window.scrollTo(0, 0);
    },
    ready({ title, next, movie, duration }) {
      setDurationHint(duration);
      bar.hidden = list.hidden = false;
      message.hidden = true;
      settings.disabled = picker.disabled = play.disabled = false;
      $('#player-heading').textContent = title;
      setButton(picker, 'episodes', movie ? '文件' : '选集', true);
      forward.hidden = !next;
      if (next) {
        forward.href = '#play/' + next.id;
        forward.title = movie ? '下一个视频' : '下一集';
        forward.setAttribute('aria-label', forward.title);
      } else forward.removeAttribute('href');
      centerEpisode(list);
      updateSystem();
    },
    failed(error, retry) {
      message.innerHTML = html`<div class="callout error">${error} <button type="button">重试</button></div>`;
      message.hidden = false;
      $('button', message).onclick = retry;
    },
    closePanel: panel.close,
    destroy() {
      exit();
      events.abort();
      clearTimeout(idleTimer);
    }
  };
}
