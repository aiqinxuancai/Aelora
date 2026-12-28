export const $ = (selector, root = document) => root.querySelector(selector);
export const esc = value =>
  String(value ?? '').replace(
    /[&<>"']/g,
    c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]
  );

const RAW = Symbol('raw markup');

/**
 * Builds markup: every ${value} is escaped as esc() does, unless it is wrapped in raw(). Returns a plain string, so
 * results can be joined, concatenated and assigned to innerHTML.
 */
export function html(strings, ...values) {
  let markup = strings[0];
  for (let i = 0; i < values.length; i++) {
    const value = values[i];
    markup += (value !== null && typeof value === 'object' && RAW in value ? value[RAW] : esc(value)) + strings[i + 1];
  }
  return markup;
}

/**
 * Puts a value into an html`` template unescaped, converted to text as string concatenation would. Only for markup
 * built here (another html`` result or a helper returning markup) or values known to be safe, such as numbers;
 * never for text from the server, a feed, a file name or the user.
 */
export function raw(value) {
  return { [RAW]: '' + value };
}

export const state = {
  config: null,
  page: '',
  tasks: [],
  selected: new Set(),
  filter: 'all',
  search: '',
  playEpisode: null
};
export const bytes = value => {
  if (value === null || value === undefined || value === '') return '—';
  let n = Number(value);
  if (!Number.isFinite(n) || n < 0) return '—';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (n >= 1024 && i < 4) {
    n /= 1024;
    i++;
  }
  return (i ? n.toFixed(1) : n) + ' ' + units[i];
};
export const maskSecrets = value => String(value ?? '').replace(/([?&](?:jackett_)?apikey=)[^&#]*/gi, '$1***');
export const time = value =>
  value
    ? new Date(value).toLocaleString('zh-CN', { month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })
    : '尚未检查';
export const statusName = value =>
  ({ active: '下载中', waiting: '等待中', paused: '已暂停', complete: '已完成', error: '出错', removed: '已移除' })[
    value
  ] || value;
export const nameOf = task =>
  task.bittorrent?.info?.name ||
  task.files?.[0]?.path?.split(/[\\/]/).pop() ||
  maskSecrets(task.files?.[0]?.uris?.[0]?.uri) ||
  task.gid;
export async function api(path, method = 'GET', body) {
  const options = { method, headers: { 'X-Aelora': '1' } };
  if (body !== undefined) {
    if (body instanceof FormData) options.body = body;
    else {
      options.headers['Content-Type'] = 'application/json';
      options.body = JSON.stringify(body);
    }
  }
  const response = await fetch('/api' + path, options);
  const text = await response.text();
  let result;
  try {
    result = text ? JSON.parse(text) : null;
  } catch {
    throw new Error('服务返回了无法识别的内容');
  }
  if (!response.ok) {
    if (response.status === 401 && path != '/auth/login') window.dispatchEvent(new Event('auth-expired'));
    throw new Error(
      result?.error || (response.status === 429 ? '操作太频繁，请稍后再试' : '请求失败：' + response.status)
    );
  }
  return result;
}
export function toast(message, error = false) {
  const item = document.createElement('div');
  item.className = 'toast' + (error ? ' error' : '');
  item.textContent = message;
  $('#toasts').append(item);
  while ($('#toasts').children.length > 2) $('#toasts').firstElementChild.remove();
  setTimeout(() => item.remove(), error ? 9000 : 4500);
}
export async function run(action, button) {
  if (button) button.disabled = true;
  try {
    return await action();
  } catch (error) {
    toast(error.message, true);
  } finally {
    if (button) button.disabled = false;
  }
}
export function modal(title, markup) {
  $('#modal-title').textContent = title;
  $('#modal-body').innerHTML = markup;
  if (!$('#modal').open) $('#modal').showModal();
}
export const closeModal = () => $('#modal').close();
export const icon = name =>
  html`<svg class="icon" aria-hidden="true" focusable="false"><use href="/art/icons.svg#${name}"/></svg>`;
export const heading = (title, subtitle = '', actions = '') =>
  html`<div class="page-heading"><div><h1>${title}</h1>${raw(subtitle ? html`<p>${subtitle}</p>` : '')}</div>${raw(actions ? html`<div class="toolbar">${raw(actions)}</div>` : '')}</div>`;
export const empty = (title, description, art = 'parcel', actions = '') =>
  html`<div class="empty"><img src="/art/${art}.webp" alt=""><h3>${title}</h3><p>${description}</p>${raw(actions)}</div>`;
export const field = (label, name, value = '', type = 'text', extra = '') =>
  html`<label>${label}<input name="${name}" type="${type}" value="${value}" ${raw(extra)}></label>`;
// Keep native keyboard interaction and boolean form serialization for on/off options.
export const switchField = (label, name, value = false) =>
  html`<label class="switch-field"><input name="${name}" type="checkbox" role="switch" ${raw(value ? 'checked' : '')}><span>${label}</span></label>`;
export const nodeOptions = selected =>
  state.config.nodes
    .map(n => html`<option value="${n.id}" ${raw(n.id === selected ? 'selected' : '')}>${n.name}</option>`)
    .join('');
export function formData(form) {
  const out = Object.fromEntries(new FormData(form));
  form.querySelectorAll('input[type=checkbox][name]').forEach(x => (out[x.name] = x.checked));
  form.querySelectorAll('input[type=number][name]').forEach(x => (out[x.name] = Number(x.value)));
  return out;
}
export function bindForm(id, handler) {
  const form = $(id);
  form.addEventListener('submit', e => {
    e.preventDefault();
    run(() => handler(formData(form), form), form.querySelector('[type=submit]'));
  });
}
export async function refreshConfig() {
  const previous = state.config?.selectedNodeId;
  state.config = await api('/state');
  if (previous !== state.config.selectedNodeId) {
    state.selected.clear();
    $('#connection-dot').classList.remove('online');
    $('#connection-label').textContent = '尚未检查连接';
  }
  $('#node-select').innerHTML = nodeOptions(state.config.selectedNodeId);
  window.dispatchEvent(new CustomEvent('aelora-config', { detail: state.config }));
  return state.config;
}
export function reportResults(results) {
  if (!Array.isArray(results)) return;
  const errors = results.filter(x => x.error);
  if (errors.length) throw new Error(errors.map(x => (x.url || x.gid) + ': ' + x.error).join('\n'));
}
