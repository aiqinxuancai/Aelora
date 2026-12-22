import { monitorReviews } from './anime-review.js';
import { $, state, api, run, toast, refreshConfig, heading, esc, time, empty, html, raw } from './core.js';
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
let authenticated = false;
// #page, #page?query, or #page/id for a library work (#library/id) or an episode in the player (#play/id).
async function render() {
  if (!authenticated) return;
  const [page, ...rest] = (location.hash.slice(1).split('?')[0] || 'downloads').split('/');
  let param = rest.join('/');
  try {
    param = decodeURIComponent(param);
  } catch {}
  state.leave?.();
  state.leave = null;
  state.page = names[page] ? page : 'downloads';
  $('#breadcrumb-title').textContent = names[state.page];
  const section = state.page === 'play' ? 'library' : state.page;
  document.querySelectorAll('nav a').forEach(a => a.classList.toggle('active', a.dataset.page === section));
  $('#content').innerHTML = '<div class="loading">正在载入…</div>';
  try {
    if (state.page === 'activity') {
      await refreshConfig();
      $('#content').innerHTML =
        html`${raw(heading('活动记录', '下载、订阅、番剧调查与评析进度'))}<div class="panel">${raw(
          state.config.notices.length
            ? state.config.notices
                .map(
                  n =>
                    html`<div class="log-row"><time>${time(n.time)}</time><span class="badge ${n.level}">${{ success: '成功', info: '信息', warning: '提醒', error: '失败' }[n.level] || n.level}</span><span>${n.message}</span></div>`
                )
                .join('')
            : empty('一切就绪', '新的下载与订阅动态会出现在这里。', '≋')
        )}</div>`;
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
$('#modal-close').addEventListener('click', () => $('#modal').close());
bindBackdropClose($('#modal'));
$('#quick-add').addEventListener('click', () => addTask());
$('#node-select').addEventListener('change', e =>
  run(async () => {
    await api('/nodes/' + encodeURIComponent(e.target.value) + '/select', 'POST');
    state.selected.clear();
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
    if (state.page === 'activity') {
      state.config.notices = config.notices;
      const panel = document.querySelector('#content .panel');
      if (panel)
        panel.innerHTML = config.notices
          .map(
            n =>
              html`<div class="log-row"><time>${time(n.time)}</time><span class="badge ${n.level}">${{ success: '成功', info: '信息', warning: '提醒', error: '失败' }[n.level] || n.level}</span><span>${n.message}</span></div>`
          )
          .join('');
    }
  } catch {
  } finally {
    activityRefreshing = false;
  }
}, 2000);
