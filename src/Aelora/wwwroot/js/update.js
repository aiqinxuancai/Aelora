import { $, esc, api, toast, run, modal, bytes, time, html, raw, switchField } from './core.js';

// Version and update status shown in the sidebar, in Settings and in the update dialog.
let current = null;
let installing = false;

const percent = d => (d.total ? Math.min(100, Math.round((d.received * 100) / d.total)) : 0);

export function updateSummary(u) {
  if (!u) return { text: '', tone: '' };
  const d = u.download || {},
    latest = u.latest?.version;
  if (d.state === 'installing') return { text: '正在安装更新…', short: '安装中', tone: 'update' };
  if (d.state === 'ready') return { text: '新版本 ' + latest + ' 已就绪', short: '更新就绪', tone: 'update' };
  if (d.state === 'downloading') {
    const progress = d.total ? ' ' + percent(d) + '%' : '';
    return { text: '正在下载更新' + progress, short: progress ? '下载' + progress : '下载中', tone: 'update' };
  }
  if (u.checking) return { text: '正在检查更新…', short: '检查中', tone: '' };
  if (d.state === 'failed') return { text: '更新失败', short: '更新失败', tone: 'warning' };
  if (u.hasUpdate) return { text: '发现新版本 ' + latest, short: '有更新', tone: 'update' };
  if (u.error) return { text: '检查更新失败', short: '检查失败', tone: 'warning' };
  if (u.latest)
    return u.development
      ? { text: '最新发行版 ' + latest, short: '最新 ' + latest, tone: 'latest' }
      : { text: '已是最新版本', short: '已是最新', tone: 'latest' };
  return { text: '尚未检查更新', short: '未检查', tone: '' };
}

function renderSidebar(u) {
  const box = $('#version-info');
  if (!box) return;
  const s = updateSummary(u);
  const label = `版本与更新，${u.current}，${s.text}`;
  box.innerHTML = html`<span class="version-current">${u.current}</span> <span class="version-dot ${s.tone}" aria-hidden="true"></span><span class="version-status ${s.tone}">${s.short}</span>`;
  box.setAttribute('aria-label', label);
  const detail = u.download?.state === 'failed' ? u.download.message : u.error;
  box.title = [label, u.checkedAt && '上次检查 ' + time(u.checkedAt), detail].filter(Boolean).join('\n');
}

function actionButtons(u, inDialog) {
  const d = u.download || {},
    out = [];
  if (u.hasUpdate && u.mode === 'desktop' && u.canInstall) {
    if (d.state === 'ready')
      out.push('<button type="button" class="primary compact" data-update="install">重启并更新</button>');
    else if (d.state !== 'downloading' && d.state !== 'installing')
      out.push(
        html`<button type="button" class="primary compact" data-update="download">${raw(d.state === 'failed' ? '重新下载' : '下载更新')}</button>`
      );
  }
  if (!inDialog && (u.hasUpdate || u.latest || u.error))
    out.push('<button type="button" class="compact" data-update="details">详情</button>');
  if (d.state !== 'downloading' && d.state !== 'installing')
    out.push(
      u.checking
        ? '<button type="button" class="compact" disabled>检查中…</button>'
        : '<button type="button" class="compact" data-update="check">检查更新</button>'
    );
  return out.join('');
}

/** The Settings row; desktop builds that can update themselves also offer the background download switch. */
export function versionRow(u) {
  if (!u) return '';
  const s = updateSummary(u);
  const auto =
    u.mode === 'desktop' && u.canInstall ? switchField('自动下载新版本', 'autoDownloadUpdates', u.autoDownload) : '';
  return html`<div class="setting-label"><strong>版本</strong><small>${u.current}${raw(s.text ? html` · <span class="version-status ${s.tone}">${s.text}</span>` : '')}</small></div><div class="row-actions">${raw(auto)}${raw(actionButtons(u, false))}</div>`;
}

function renderSettings(u) {
  const row = $('#settings-version');
  if (!row) return;
  // Keep an unsaved switch as the user left it.
  const box = row.querySelector('[name=autoDownloadUpdates]');
  const checked = box?.checked;
  row.innerHTML = versionRow(u);
  const next = row.querySelector('[name=autoDownloadUpdates]');
  if (next && box) next.checked = checked;
}

function dialogBody(u) {
  const d = u.download || {},
    s = updateSummary(u);
  const published = u.latest?.published ? new Date(u.latest.published).toLocaleDateString('zh-CN') : '';
  let status = '';
  if (d.state === 'downloading')
    status = html`<div class="update-progress"><div class="progress"><span style="width:${percent(d)}%"></span></div><small>${d.message}${raw(d.total ? ' · ' + bytes(d.received) + ' / ' + bytes(d.total) : '')}</small></div>`;
  else if (d.state === 'failed') status = html`<p class="callout error">${d.message}</p>`;
  else if (u.error) status = html`<p class="callout error">${u.error}</p>`;
  let guide = '';
  if (u.hasUpdate && u.mode === 'docker' && u.docker)
    guide = html`<div class="update-guide"><p>在 compose.yaml 所在目录执行以下命令更新镜像并重建容器：</p><div class="update-command"><code>${u.docker.command}</code><button type="button" class="compact" data-update="copy">复制</button></div><p class="hint">使用 docker run 部署时，先执行 <code>docker pull ${u.docker.image}:latest</code>（带 ffmpeg 的镜像为 <code>latest-ffmpeg</code>），再用原参数重新创建容器。数据保存在挂载的 /data 中。</p></div>`;
  else if (u.hasUpdate && u.mode === 'desktop' && !u.canInstall)
    guide = html`<p class="hint">${u.installBlocker}。</p>`;
  else if (u.hasUpdate && u.mode === 'desktop' && d.state === 'ready')
    guide = '<p class="hint">更新时会先保存下载会话并退出，替换程序后自动重新启动，配置与下载记录不受影响。</p>';
  const notes = u.latest?.notes?.trim()
    ? html`<details class="release-notes" ${raw(u.hasUpdate ? 'open' : '')}><summary>更新内容</summary><div>${u.latest.notes.slice(0, 6000)}</div></details>`
    : '';
  const link =
    u.latest || u.hasUpdate
      ? html`<a class="button compact" href="${u.releasesUrl}" target="_blank" rel="noopener">${raw(u.hasUpdate && !(u.mode === 'desktop' && u.canInstall) && u.mode !== 'docker' ? '前往下载' : '发行说明')} ↗</a>`
      : '';
  return html`<div class="update-panel"><dl class="update-versions"><div><dt>当前版本</dt><dd>${u.current}</dd></div><div><dt>最新发行版</dt><dd>${raw(u.latest ? esc(u.latest.version) + (published ? html` <small>${published}</small>` : '') : '—')}</dd></div></dl><p class="update-summary ${s.tone}">${s.text}</p>${raw(status)}${raw(guide)}${raw(notes)}<div class="update-actions">${raw(actionButtons(u, true))}${raw(link)}</div></div>`;
}

function renderDialog(u) {
  if (installing) return; // waitForRestart owns the dialog until the new version answers
  const body = $('#modal-body .update-panel')?.parentElement;
  if (!body || !$('#modal').open) return;
  body.innerHTML = dialogBody(u);
}

// All views share the cached server status. Only the server initiates automatic release checks.
let statusTimer;
function scheduleStatus() {
  clearTimeout(statusTimer);
  if (!current || installing || document.hidden) return;
  const busy = current.checking || current.download?.state === 'downloading';
  statusTimer = setTimeout(refreshStatus, busy ? 1000 : 60000);
}

async function refreshStatus() {
  clearTimeout(statusTimer);
  const previous = current;
  if (!previous || installing || document.hidden) return;
  try {
    const status = await api('/update');
    if (previous !== current || installing) return;
    if (status.checking && previous.checking) scheduleStatus();
    else render(status);
  } catch {
    scheduleStatus();
  }
}

export function render(u) {
  if (!u) return;
  current = u;
  renderSidebar(u);
  renderSettings(u);
  renderDialog(u);
  scheduleStatus();
}

export function showUpdate() {
  if (!current) return;
  modal('版本与更新', dialogBody(current));
}

async function waitForRestart(previous) {
  const started = Date.now();
  const body = () => $('#modal-body .update-panel');
  const show = markup => {
    const panel = body();
    if (panel) panel.innerHTML = markup;
  };
  show(
    '<p class="update-summary update">正在安装更新，程序将自动重启</p><p class="hint">安装期间页面会短暂无法访问，完成后自动刷新。请不要关闭程序。</p><div class="update-progress"><div class="progress indeterminate"><span></span></div></div>'
  );
  while (Date.now() - started < 180000) {
    await new Promise(resolve => setTimeout(resolve, 1500));
    try {
      const response = await fetch('/api/update', { headers: { 'X-Aelora': '1' }, cache: 'no-store' });
      if (response.ok) {
        const u = await response.json();
        if (u.instance !== previous) {
          location.reload();
          return;
        }
      }
    } catch {}
  }
  show(
    '<p class="callout error">更新耗时较长。如程序没有自动启动，请手动打开；安装记录在数据目录的 update/update.log。</p>'
  );
  installing = false;
  scheduleStatus();
}

async function act(action, button) {
  if (action === 'details') return showUpdate();
  if (action === 'copy') {
    await navigator.clipboard.writeText(current.docker.command);
    toast('已复制命令');
    return;
  }
  if (action === 'check') {
    const u = await api('/update/check', 'POST');
    render(u);
    toast(updateSummary(u).text || '检查完成', Boolean(u.error));
    return;
  }
  if (action === 'download') {
    render(await api('/update/download', 'POST'));
    if (!$('#modal').open) showUpdate();
    return;
  }
  if (action === 'install') {
    if (installing || !confirm('将保存下载会话并重启程序以完成更新，确定继续？')) return;
    installing = true;
    const previous = current.instance;
    if (!$('#modal').open || !$('#modal-body .update-panel')) showUpdate();
    try {
      render(await api('/update/install', 'POST'));
    } catch (error) {
      installing = false;
      scheduleStatus();
      throw error;
    }
    await waitForRestart(previous);
  }
}

document.addEventListener('click', e => {
  const button = e.target.closest('[data-update]');
  if (button) {
    e.preventDefault();
    run(() => act(button.dataset.update, button), button);
    return;
  }
  if (e.target.closest('#version-info')) showUpdate();
});
window.addEventListener('aelora-config', e => render(e.detail?.update));
window.addEventListener('auth-expired', () => {
  current = null;
  clearTimeout(statusTimer);
});
document.addEventListener('visibilitychange', refreshStatus);
