import { monitorReviews } from './anime-review.js';
import { $, state, api, run, toast, refreshConfig, heading, icon, time, empty, html, raw } from './core.js';
import { downloads, addTask, refreshTasks } from './downloads.js';
import { subscriptions } from './subscriptions.js';
import { anime } from './anime.js';
import { settings } from './settings.js';
import { library } from './library.js';
import { play } from './player.js';
import { bindBackdropClose } from './dialog-events.js';
import { render as renderUpdate } from './update.js';
const names = {
  downloads: '下载任务',
  subscriptions: '我的订阅',
  anime: '发现番剧',
  library: '媒体库',
  play: '正在播放',
  activity: '活动记录',
  settings: '设置中心'
};
function noticeMarkup(n) {
  return html`<div class="log-row"><time>${time(n.time)}</time><span class="badge ${n.level}">${{ success: '成功', info: '信息', warning: '提醒', error: '失败' }[n.level] || n.level}</span>${raw(
    n.details
      ? html`<details><summary>${n.message}</summary><div class="notice-details">${n.details}</div></details>`
      : html`<span>${n.message}</span>`
  )}</div>`;
}
function showNotices(notices) {
  const box = $('#activity-list');
  if (!box) return;
  const level = $('#activity-level').value;
  const shown = notices.filter(n => !level || level === n.level);
  const expanded = new Set([...box.querySelectorAll('details[open]')].map(d => d.querySelector('summary').textContent));
  box.innerHTML = shown.length
    ? shown.map(noticeMarkup).join('')
    : empty(level ? '没有符合条件的记录' : '暂无活动', '下载、订阅和番剧评析的动态会出现在这里。', 'sleep');
  box.querySelectorAll('details').forEach(d => {
    d.open = expanded.has(d.querySelector('summary').textContent);
  });
}

let authenticated = false;
// #page, #page?query, or #page/id for a library work (#library/id) or an episode in the player (#play/id).
async function render() {
  if (!authenticated) return;
  closeSearch();
  const [page, ...rest] = (location.hash.slice(1).split('?')[0] || 'downloads').split('/');
  let param = rest.join('/');
  try {
    param = decodeURIComponent(param);
  } catch {}
  // The fullscreen element and media element must stay connected across episode changes.
  if (page === 'play' && state.playEpisode) return state.playEpisode(param);
  state.leave?.();
  state.leave = null;
  state.page = Object.hasOwn(names, page) ? page : 'downloads';
  document.title = names[state.page] + ' · Aelora';
  window.scrollTo(0, 0);
  const section = state.page === 'play' ? 'library' : state.page;
  document.querySelectorAll('.sidebar nav a').forEach(a => {
    const active = a.dataset.page === section;
    a.classList.toggle('active', active);
    if (active) a.setAttribute('aria-current', 'page');
    else a.removeAttribute('aria-current');
  });
  $('#content').innerHTML = '<div class="loading">正在载入…</div>';
  try {
    if (state.page === 'activity') {
      await refreshConfig();
      if (state.page !== 'activity') return;
      const levels =
        '<select id="activity-level" aria-label="按类型筛选活动"><option value="">全部活动</option><option value="success">成功</option><option value="info">信息</option><option value="warning">提醒</option><option value="error">失败</option></select>';
      $('#content').innerHTML =
        html`${raw(heading('活动记录', '查看下载、订阅和番剧评析的最新进展', levels))}<div class="panel" id="activity-list"></div>`;
      $('#activity-level').onchange = () => showNotices(state.config.notices);
      showNotices(state.config.notices);
    } else await { downloads, subscriptions, anime, library, play, settings }[state.page](param);
  } catch (error) {
    $('#content').innerHTML =
      html`${raw(heading(names[state.page], ''))}<div class="callout error">${error.message}</div>`;
    toast(error.message, true);
  }
}
async function enter() {
  await refreshConfig();
  authenticated = true;
  monitorReviews(true);
  $('#login').hidden = true;
  $('#shell').hidden = false;
  await render();
}
function login() {
  authenticated = false;
  state.leave?.();
  state.leave = null;
  monitorReviews(false);
  $('#shell').hidden = true;
  $('#login').hidden = false;
  $('#modal').close();
  $('#login-error').textContent = '';
  $('#login-form input').focus();
}
$('#login-form').addEventListener('submit', e => {
  e.preventDefault();
  run(async () => {
    try {
      await api('/auth/login', 'POST', { password: new FormData(e.target).get('password') });
      e.target.reset();
      $('#login-error').textContent = '';
      await enter();
    } catch (error) {
      $('#login-error').textContent = error.message;
    }
  }, e.target.querySelector('button'));
});
const search = $('#global-search');
const query = $('#global-query');
function openSearch() {
  search.classList.add('expanded');
  query.focus();
}
function closeSearch() {
  search.classList.remove('expanded');
  query.blur();
}
search.onsubmit = e => {
  e.preventDefault();
  const q = query.value.trim();
  if (!q || !query.getClientRects().length) return openSearch();
  closeSearch();
  query.value = '';
  const hash = '#anime?mode=search&q=' + encodeURIComponent(q);
  if (location.hash === hash) $('#finder-q')?.focus();
  else location.hash = hash;
};
$('#search-close').onclick = closeSearch;
search.onkeydown = e => {
  if (e.key === 'Escape') {
    e.preventDefault();
    query.value = '';
    closeSearch();
  }
};
document.addEventListener('keydown', e => {
  if (
    e.key !== '/' ||
    e.ctrlKey ||
    e.altKey ||
    e.metaKey ||
    e.isComposing ||
    !authenticated ||
    e.target.closest('input, textarea, select, [contenteditable]') ||
    $('dialog[open], :fullscreen, .player-fullscreen-fallback')
  )
    return;
  e.preventDefault();
  openSearch();
});

const themeButton = $('#theme-toggle');
function updateThemeButton() {
  const dark = document.documentElement.dataset.theme === 'dark';
  themeButton.title = dark ? '切换到浅色主题' : '切换到深色主题';
  themeButton.setAttribute('aria-label', themeButton.title);
  themeButton.innerHTML = icon(dark ? 'sun' : 'moon');
  const current = $('#theme-' + window.getTheme());
  if (current) current.checked = true;
}
themeButton.onclick = () => window.setTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark');
document.addEventListener('aelora-theme', updateThemeButton);
updateThemeButton();

$('#modal-close').addEventListener('click', () => $('#modal').close());
bindBackdropClose($('#modal'));
$('#quick-add').addEventListener('click', () => addTask());
$('#node-select').addEventListener('change', e =>
  run(async () => {
    await api('/nodes/' + encodeURIComponent(e.target.value) + '/select', 'POST');
    await refreshConfig();
    await render();
  })
);
window.addEventListener('hashchange', () => run(render));
window.addEventListener('auth-expired', login);
let polling = false;
setInterval(async () => {
  if (!authenticated || document.hidden || state.page !== 'downloads' || $('#modal').open || polling) return;
  polling = true;
  try {
    await refreshTasks();
  } finally {
    polling = false;
  }
}, 4000);
// Keeps the sidebar version line current; the status is cached on the server, which checks GitHub on its own schedule.
setInterval(async () => {
  if (!authenticated || document.hidden) return;
  try {
    renderUpdate(await api('/update'));
  } catch {}
}, 60000);
run(async () => {
  const auth = await api('/auth');
  if (auth.authenticated) await enter();
  else login();
});

let activityRefreshing = false;
setInterval(async () => {
  if (!authenticated || state.page !== 'activity' || document.hidden || activityRefreshing) return;
  activityRefreshing = true;
  try {
    const config = await api('/state');
    if (state.page === 'activity' && JSON.stringify(state.config.notices) !== JSON.stringify(config.notices)) {
      state.config.notices = config.notices;
      showNotices(config.notices);
    }
  } catch {
  } finally {
    activityRefreshing = false;
  }
}, 2000);
