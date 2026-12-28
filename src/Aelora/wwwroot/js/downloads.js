import { uploadField, bindUpload } from './task-upload.js';
import { downloadError } from './download-errors.js';
import { directoryField, bindDirectory, rememberDirectory } from './directory-picker.js';
import {
  $,
  icon,
  state,
  api,
  bytes,
  nameOf,
  statusName,
  toast,
  run,
  modal,
  closeModal,
  empty,
  field,
  check,
  bindForm,
  nodeOptions,
  reportResults,
  html,
  raw
} from './core.js';

const filters = [
  ['all', '全部任务'],
  ['active', '下载中'],
  ['waiting', '等待中'],
  ['paused', '已暂停'],
  ['complete', '已完成'],
  ['error', '失败']
];
function welcome() {
  const now = new Date();
  const hour = now.getHours();
  const greeting = hour < 6 || hour >= 18 ? '晚上好' : hour < 12 ? '早上好' : hour < 14 ? '中午好' : '下午好';
  const date =
    now.toLocaleDateString('zh-CN', { month: 'long', day: 'numeric' }) +
    '  ·  ' +
    now.toLocaleDateString('zh-CN', { weekday: 'long' });
  return html`<section class="scenic-banner welcome">
    <div class="banner-kicker">${raw(icon('calendar'))}<time>${date}</time></div>
    <h2>${greeting}<span class="greeting-tail">，今天看点什么？</span><span class="spark">${raw(icon('spark'))}</span></h2>
    <div class="banner-links">
      <a class="button primary" href="#anime?day=today">${raw(icon('play'))}今日放送</a>
      <a class="button" href="#subscriptions">${raw(icon('bookmark'))}我的订阅</a>
    </div>
  </section>`;
}

function stats() {
  return [
    ['down', 'download', '下载速度'],
    ['up', 'upload', '上传速度'],
    ['active', 'active', '进行中'],
    ['complete', 'check', '已完成']
  ]
    .map(
      ([id, symbol, label]) => html`<div class="stat stat-${id}">
    <span class="stat-icon">${raw(icon(symbol))}</span>
    <div><span>${label}</span><strong id="stat-${id}">—</strong></div>
  </div>`
    )
    .join('');
}
function speed(value) {
  const [amount, unit] = bytes(value).split(' ');
  return html`${amount} <small>${unit ? unit + '/s' : ''}</small>`;
}

export async function downloads() {
  $('#content').innerHTML = html`${raw(welcome())}
    <div class="page-heading download-heading">
      <div class="download-title">
        <h1>下载任务</h1>
        <button id="refresh-tasks" class="icon-button quiet" aria-label="刷新任务" title="刷新任务">${raw(icon('refresh'))}</button>
      </div>
      <div class="toolbar download-controls">
        <button data-global="pauseAll" class="with-icon" title="全部暂停" aria-label="全部暂停">${raw(icon('pause'))}<span>全部暂停</span></button>
        <button data-global="resumeAll" class="with-icon" title="全部继续" aria-label="全部继续">${raw(icon('play'))}<span>全部继续</span></button>
        <button id="global-options" class="with-icon" title="下载设置" aria-label="下载设置">${raw(icon('sliders'))}<span>下载设置</span></button>
        <button id="remove-by-status" class="with-icon" title="按状态移除" aria-label="按状态移除">${raw(icon('trash'))}<span>按状态移除</span></button>
      </div>
    </div>
    <div class="stats">${raw(stats())}</div>
    <div id="rpc-error"></div>
    <section class="panel tasks-panel" aria-label="任务列表">
      <div class="panel-head">
        <div class="tabs" id="task-tabs">${raw(
          filters
            .map(
              ([id, title]) =>
                html`<button data-filter="${id}" aria-pressed="${state.filter === id}">${title}<span></span></button>`
            )
            .join('')
        )}</div>
        <label class="inline-search">${raw(icon('search'))}<input id="task-search" class="search" type="search" placeholder="搜索任务" aria-label="搜索任务" value="${state.search}"></label>
      </div>
      <div class="toolbar" id="bulk-actions" hidden>
        <strong id="selection-count"></strong>
        <button data-bulk="resume" class="with-icon">${raw(icon('play'))}继续所选</button>
        <button data-bulk="pause" class="with-icon">${raw(icon('pause'))}暂停所选</button>
        <button data-bulk="remove" class="danger">移除所选</button>
        <button id="clear-selection" class="quiet">取消选择</button>
      </div>
      <div id="task-list"><div class="loading">连接 Aria2…</div></div>
    </section>
    <div class="download-note">${raw(icon('info'))}文件保存在下载节点所在设备。本地节点的已完成文件可从任务详情中取回。</div>`;
  $('#refresh-tasks').onclick = e => run(refreshTasks, e.currentTarget);
  $('#clear-selection').onclick = () => {
    state.selected.clear();
    renderList();
  };
  $('#task-tabs').onclick = e => {
    const button = e.target.closest('[data-filter]');
    if (!button) return;
    state.filter = button.dataset.filter;
    renderList();
  };
  $('#task-search').oninput = e => {
    state.search = e.target.value;
    renderList();
  };
  document
    .querySelectorAll('[data-bulk]')
    .forEach(b => (b.onclick = () => run(() => action(b.dataset.bulk, [...state.selected]), b)));
  document
    .querySelectorAll('[data-global]')
    .forEach(b => (b.onclick = () => run(() => action(b.dataset.global, []), b)));
  $('#remove-by-status').onclick = removeByStatus;
  $('#global-options').onclick = () => run(() => options());
  await refreshTasks();
}

export async function refreshTasks() {
  const node = state.config.selectedNodeId;
  const list = $('#task-list');
  if (!list) return;
  try {
    const result = await api('/tasks?node=' + encodeURIComponent(node));
    if (state.page !== 'downloads' || state.config.selectedNodeId !== node || !list.isConnected) return;
    state.tasks = [...result.active, ...result.waiting, ...result.stopped];
    const available = new Set(state.tasks.map(t => t.gid));
    for (const id of state.selected) if (!available.has(id)) state.selected.delete(id);
    $('#stat-down').innerHTML = speed(result.stats.downloadSpeed);
    $('#stat-up').innerHTML = speed(result.stats.uploadSpeed);
    $('#stat-active').innerHTML =
      html`${result.stats.numActive} <small id="stat-waiting">${Number(result.stats.numWaiting) ? result.stats.numWaiting + ' 等待中' : ''}</small>`;
    $('#stat-complete').textContent = result.stopped.filter(x => x.status === 'complete').length;
    $('#rpc-error').innerHTML = '';
    $('#connection-dot').classList.add('online');
    $('#connection-label').textContent = '节点已连接';
    renderList();
  } catch (error) {
    if (state.page !== 'downloads' || state.config.selectedNodeId !== node || !list.isConnected) return;
    state.tasks = [];
    state.selected.clear();
    document.querySelectorAll('.stat strong').forEach(el => (el.textContent = '—'));
    updateControls([]);
    $('#connection-dot').classList.remove('online');
    $('#connection-label').textContent = '节点未连接';
    $('#rpc-error').innerHTML =
      html`<div class="callout error">${error.message}<br>请在设置中心检查节点地址、RPC 密钥或本地 aria2 执行文件。</div>`;
    $('#task-list').innerHTML = empty(
      '暂时无法连接下载节点',
      '你的订阅与配置仍然保留。连接恢复后，任务会自动同步。',
      'sleep',
      '<a href="#settings" class="button">检查节点设置</a>'
    );
  }
}

function updateControls(tasks) {
  $('#task-tabs')
    .querySelectorAll('[data-filter]')
    .forEach(button => {
      const id = button.dataset.filter;
      const count = id === 'all' ? state.tasks.length : state.tasks.filter(t => t.status === id).length;
      button.setAttribute('aria-pressed', String(id === state.filter));
      $('span', button).textContent = count || id === 'all' ? count : '';
    });
  const selected = state.selected.size;
  $('#bulk-actions').hidden = !selected;
  $('#selection-count').textContent = '已选 ' + selected + ' 项';
  const all = $('#select-all');
  if (all) {
    const visible = tasks.filter(t => state.selected.has(t.gid)).length;
    all.checked = visible > 0 && visible === tasks.length;
    all.indeterminate = visible > 0 && visible < tasks.length;
  }
}

function taskRow(t) {
  const name = nameOf(t);
  const percent =
    Number(t.totalLength) > 0 ? Math.min(100, (Number(t.completedLength) / Number(t.totalLength)) * 100) : 0;
  const fileIcon = t.bittorrent || /\.(mkv|mp4|webm|mov|avi)$/i.test(name) ? 'video' : 'file';
  const remove = ['complete', 'error', 'removed'].includes(t.status) ? 'forget' : 'remove';
  let action = '';
  if (['active', 'waiting', 'paused'].includes(t.status)) {
    const paused = t.status === 'paused';
    action = html`<button data-action="${paused ? 'resume' : 'pause'}" data-gid="${t.gid}">${paused ? '继续' : '暂停'}</button>`;
  } else if (t.status === 'error') {
    action = html`<button data-action="retry" data-gid="${t.gid}">重试</button>`;
  }
  return html`<tr data-status="${t.status}">
    <td><label class="row-select"><input type="checkbox" data-select="${t.gid}" ${raw(state.selected.has(t.gid) ? 'checked' : '')} aria-label="选择 ${name}"></label></td>
    <td><div class="task-file">
      <span class="file-icon">${raw(icon(fileIcon))}</span>
      <div>
        <button class="task-name" data-detail="${t.gid}" title="${name}"><span>${name}</span></button>
        <span class="file-meta">${t.gid} · ${bytes(t.totalLength)}</span>
      </div>
    </div></td>
    <td>
      <span>${percent.toFixed(1)}%</span>
      <div class="progress"><span style="width:${percent}%"></span></div>
      <span class="file-meta">${bytes(t.completedLength)} / ${bytes(t.totalLength)}</span>
    </td>
    <td class="nowrap${Number(t.downloadSpeed) > 0 ? '' : ' idle'}">${bytes(t.downloadSpeed)}/s<br><span class="file-meta">↑ ${bytes(t.uploadSpeed)}/s</span></td>
    <td>
      <span class="badge ${t.status}">${statusName(t.status)}</span>
      ${raw(t.status === 'error' ? html`<span class="file-meta">${downloadError(t)}</span>` : '')}
    </td>
    <td><div class="row-actions">
      ${raw(action)}
      <button class="danger" data-action="${remove}" data-gid="${t.gid}">移除</button>
    </div></td>
  </tr>`;
}

function renderList() {
  const list = $('#task-list');
  const tasks = state.tasks.filter(
    x =>
      (state.filter === 'all' || x.status === state.filter) &&
      nameOf(x).toLowerCase().includes(state.search.toLowerCase())
  );
  if (!tasks.length) {
    const filtered = state.filter !== 'all' || state.search;
    updateControls(tasks);
    if ($(filtered ? '#reset-tasks' : '#empty-add', list)) return;
    list.innerHTML = filtered
      ? empty('没有匹配的任务', '试试其他任务状态或关键词。', 'sleep', '<button id="reset-tasks">清除筛选</button>')
      : empty(
          '还没有下载任务',
          '添加下载链接、磁力链接或种子文件，也可以从番剧日历开始追番。',
          'parcel',
          html`<button id="empty-add" class="with-icon">${raw(icon('plus'))}新建任务</button>`
        );
    if (filtered)
      $('#reset-tasks').onclick = () => {
        state.search = $('#task-search').value = '';
        state.filter = 'all';
        renderList();
      };
    else $('#empty-add').onclick = () => addTask();
    return;
  }
  // Keep the keyboard on the same task and action when polling changes the order of the rows.
  const focused = list.querySelector(':focus');
  list.innerHTML = html`<div class="table-scroll"><table>
    <thead><tr>
      <th><input id="select-all" type="checkbox" aria-label="选择所有可见任务"></th>
      <th>文件名称</th><th>进度</th><th>速度</th><th>状态</th><th>操作</th>
    </tr></thead>
    <tbody>${raw(tasks.map(taskRow).join(''))}</tbody>
  </table></div>`;
  updateControls(tasks);
  if (focused) {
    const selector = focused.id
      ? '#' + CSS.escape(focused.id)
      : [...focused.attributes]
          .filter(attr => attr.name.startsWith('data-'))
          .map(attr => '[' + attr.name + '="' + CSS.escape(attr.value) + '"]')
          .join('');
    if (selector) $(selector, list)?.focus({ preventScroll: true });
  }
  $('#select-all').onchange = e => {
    tasks.forEach(t => (e.target.checked ? state.selected.add(t.gid) : state.selected.delete(t.gid)));
    renderList();
  };
  $('#task-list')
    .querySelectorAll('[data-select]')
    .forEach(x => {
      x.onchange = () => {
        if (x.checked) state.selected.add(x.dataset.select);
        else state.selected.delete(x.dataset.select);
        updateControls(tasks);
      };
    });
  $('#task-list')
    .querySelectorAll('[data-detail]')
    .forEach(x => (x.onclick = () => run(() => detail(x.dataset.detail))));
  $('#task-list')
    .querySelectorAll('[data-action]')
    .forEach(x => (x.onclick = () => run(() => action(x.dataset.action, [x.dataset.gid]), x)));
}

function removeByStatus() {
  const nodeId = state.config.selectedNodeId;
  const node = state.config.nodes.find(n => n.id === nodeId)?.name || nodeId;
  const statuses = [
    ['complete', '已完成'],
    ['error', '出错'],
    ['removed', '已移除'],
    ['paused', '已暂停'],
    ['waiting', '等待中'],
    ['active', '下载中 / 做种中']
  ];
  modal(
    '按状态移除任务',
    html`<form id="remove-status-form" class="stack"><p>节点：<strong>${node}</strong></p><p class="hint">移除此节点中所勾选状态的全部任务，不受当前搜索、列表筛选或勾选任务限制。已下载文件和订阅记录会保留。</p><div class="form-grid">${raw(
      statuses
        .map(
          ([value, label]) =>
            html`<label class="check"><input type="checkbox" name="status" value="${value}">${label}</label>`
        )
        .join('')
    )}</div><p id="remove-status-warning" class="callout" hidden>选中的下载中、等待或暂停任务将停止下载，并移除任务记录。</p><p id="remove-status-result" class="hint" role="status">请选择要移除的状态。</p><div class="form-actions"><button type="button" id="cancel-remove-status">取消</button><button type="submit" class="danger" disabled>移除所选状态的全部任务</button></div></form>`
  );
  const form = $('#remove-status-form'),
    submit = form.querySelector('[type=submit]'),
    result = $('#remove-status-result');
  const selected = () => [...form.querySelectorAll('input:checked')].map(x => x.value);
  form.onchange = () => {
    submit.disabled = !selected().length;
    $('#remove-status-warning').hidden = !selected().some(s => ['active', 'waiting', 'paused'].includes(s));
    result.textContent = selected().length
      ? '将移除：' +
        statuses
          .filter(([value]) => selected().includes(value))
          .map(([, label]) => label)
          .join('、')
      : '请选择要移除的状态。';
  };
  $('#cancel-remove-status').onclick = closeModal;
  form.onsubmit = e => {
    e.preventDefault();
    const choices = selected();
    if (!choices.length || submit.disabled) return;
    run(async () => {
      form.querySelectorAll('input').forEach(x => (x.disabled = true));
      try {
        const results = await api('/tasks/remove-by-status', 'POST', { nodeId, statuses: choices });
        const removed = results.filter(x => x.removed).length,
          failed = results.filter(x => x.error),
          skipped = results.length - removed - failed.length;
        result.textContent =
          '已移除 ' +
          removed +
          ' 个任务' +
          (skipped ? '，' + skipped + ' 个状态已变化，已跳过' : '') +
          (failed.length
            ? '。失败 ' + failed.length + ' 个：' + failed.map(x => x.gid + '：' + x.error).join('；')
            : '');
        if (!failed.length) {
          closeModal();
          toast(result.textContent);
        } else toast('部分任务未能移除，请查看弹窗中的原因', true);
        state.selected.clear();
        if (state.page === 'downloads') await refreshTasks();
      } finally {
        form.querySelectorAll('input').forEach(x => (x.disabled = false));
      }
    }, submit);
  };
}

async function action(action, gids) {
  if (['pause', 'resume', 'retry', 'remove', 'forget'].includes(action) && !gids.length) {
    toast('请先选择任务');
    return;
  }
  if (['remove', 'forget', 'purge'].includes(action) && !confirm('确认移除任务或清理记录？已下载文件会保留。')) return;
  if (action === 'remove') {
    const done = gids.filter(id =>
      ['complete', 'error', 'removed'].includes(state.tasks.find(t => t.gid === id)?.status)
    );
    const live = gids.filter(id => !done.includes(id));
    if (done.length)
      reportResults(
        await api('/tasks/action', 'POST', { action: 'forget', gids: done, nodeId: state.config.selectedNodeId })
      );
    if (live.length)
      reportResults(await api('/tasks/action', 'POST', { action, gids: live, nodeId: state.config.selectedNodeId }));
  } else reportResults(await api('/tasks/action', 'POST', { action, gids, nodeId: state.config.selectedNodeId }));
  state.selected.clear();
  toast('操作已完成');
  await refreshTasks();
}

export function addTask(initial = '') {
  modal(
    '新建下载任务',
    html`<form id="add-form" class="stack"><label>下载链接 <span class="hint">每行一个，支持 HTTP / FTP / Magnet，最多 200 个</span><textarea name="urls" rows="6" placeholder="https://example.com/file.zip">${initial}</textarea></label><div class="form-grid"><label>下载节点<select name="nodeId">${raw(nodeOptions(state.config.selectedNodeId))}</select></label>${raw(directoryField('保存目录（节点上的路径）'))}</div>${raw(uploadField())}<details><summary>高级参数</summary><div class="form-grid" style="margin-top:15px">${raw(field('下载限速（0 = 不限制）', 'limit', '0'))}${raw(field('HTTP 单服务器连接数', 'connections', '', 'number', 'min="1" max="16" placeholder="使用节点默认值"'))}${raw(field('Referer', 'referer'))}${raw(field('输出文件名（单链接）', 'out'))}</div></details><div class="form-actions"><button type="submit" class="primary">开始下载 →</button></div></form>`
  );
  bindDirectory($('#add-form'));
  const selectedFile = bindUpload($('#add-form'));
  bindForm('#add-form', async (data, form) => {
    const file = selectedFile();
    if (file) {
      const body = new FormData();
      body.append('file', file);
      body.append('nodeId', data.nodeId);
      body.append('directory', data.directory);
      await api('/tasks/upload', 'POST', body);
    } else {
      const urls = data.urls
        .split(/\r?\n/)
        .map(x => x.trim())
        .filter(Boolean);
      if (!urls.length) throw new Error('请填写下载链接或选择种子文件');
      const opts = { 'max-download-limit': data.limit };
      if (data.connections) opts['max-connection-per-server'] = String(data.connections);
      if (data.referer) opts.referer = data.referer;
      if (data.out && urls.length === 1) opts.out = data.out;
      const results = await api('/tasks', 'POST', {
        urls,
        directory: data.directory || null,
        nodeId: data.nodeId,
        options: opts
      });
      const failed = results.filter(x => x.error);
      if (failed.length) {
        form.elements.urls.value = failed.map(x => x.url).join('\n');
        reportResults(failed);
      }
    }
    rememberDirectory(data.nodeId, data.directory);
    closeModal();
    toast('任务已添加');
    if (state.page === 'downloads') await refreshTasks();
  });
}

async function detail(gid) {
  const node = state.config.selectedNodeId;
  const task = await api('/tasks/' + gid + '?node=' + encodeURIComponent(node));
  modal(
    '任务详情',
    html`<h3>${nameOf(task)}</h3><div class="detail-metrics"><div>${bytes(task.totalLength)}<small>总大小</small></div><div>${bytes(task.downloadSpeed)}/s<small>下载速度</small></div><div>${task.connections || 0}<small>连接数</small></div></div><div class="callout">状态：${statusName(task.status)}<br>目录：${task.dir}<br>GID：${gid}${raw(task.status === 'error' ? html`<br>${downloadError(task)}` : '')}</div><h3>任务文件</h3><div class="file-list">${raw(
      (task.files || [])
        .map(
          (f, i) =>
            html`<div class="file-row"><input data-file="${f.index}" type="checkbox" ${raw(f.selected === 'true' ? 'checked' : '')} aria-label="选择文件"><span>${f.path}<br><small class="muted">${bytes(f.length)}</small></span>${raw(
              node === 'local' && task.status === 'complete' ? html`<a href="/api/files/${gid}/${i}">取回文件</a>` : ''
            )}</div>`
        )
        .join('')
    )}</div><div class="form-actions"><button id="task-options">参数</button><button id="task-peers">Peers</button><button id="task-top">队列置顶</button><button id="select-files">保存文件选择</button>${raw(node === 'local' && task.status === 'complete' ? '<button id="rename-preview">AI 整理</button>' : '')}</div><div id="detail-extra"></div>`
  );
  $('#task-options').onclick = () => run(() => options(gid));
  $('#task-top').onclick = () =>
    run(async () => {
      await api('/tasks/' + gid + '/position', 'POST', { nodeId: node, position: 0 });
      toast('已移至队列顶部');
    });
  $('#task-peers').onclick = () =>
    run(async () => {
      const peers = await api('/tasks/' + gid + '/peers?node=' + encodeURIComponent(node));
      $('#detail-extra').innerHTML = html`<pre class="pre">${JSON.stringify(peers, null, 2)}</pre>`;
    });
  $('#select-files').onclick = () =>
    run(async () => {
      const selection = [...document.querySelectorAll('[data-file]:checked')].map(x => x.dataset.file).join(',');
      if (!selection) throw new Error('至少选择一个文件');
      await api('/options', 'POST', { nodeId: node, gid, options: { 'select-file': selection } });
      toast('文件选择已保存');
    });
  if ($('#rename-preview'))
    $('#rename-preview').onclick = () =>
      run(async () => {
        const changes = await api('/files/' + gid + '/rename/preview', 'POST');
        modal(
          '确认 AI 整理方案',
          html`<p class="hint">仅整理已完成的本地文件；先核对新名称。整理后 Aria2 原任务记录中的路径不会更新。</p><div class="stack">${raw(
            changes.map((x, i) => html`<label>${x.old}<input data-rename="${i}" value="${x.new}"></label>`).join('')
          )}</div><div class="form-actions"><button id="apply-rename" class="primary">确认重命名</button></div>`
        );
        $('#apply-rename').onclick = () =>
          run(async () => {
            const edited = changes.map((x, i) => ({ ...x, new: $('[data-rename="' + i + '"]').value }));
            await api('/files/' + gid + '/rename', 'POST', edited);
            closeModal();
            toast('整理完成');
          });
      }, $('#rename-preview'));
}

async function options(gid = null) {
  const node = state.config.selectedNodeId;
  const config = await api('/options?node=' + encodeURIComponent(node) + (gid ? '&gid=' + gid : ''));
  if (!gid && node === 'local') config['bt-tracker'] = state.config.settings.localOptions?.['bt-tracker'] || '';
  const fields = gid
    ? [
        ['max-download-limit', '下载限速'],
        ['max-upload-limit', '上传限速'],
        ['split', '分片数'],
        ['seed-ratio', '分享率']
      ]
    : [
        ['max-overall-download-limit', '总下载限速'],
        ['max-overall-upload-limit', '总上传限速'],
        ['max-concurrent-downloads', '同时下载数'],
        ['seed-ratio', '分享率']
      ];
  modal(
    gid ? '任务参数' : '全局下载参数',
    html`<form id="options-form"><p class="hint">限速单位为字节/秒，支持 K / M（例如 512K、1M），0 表示不限速。限速保存后即时生效。</p><div class="form-grid">${raw(fields.map(([key, label]) => field(label, key, config[key] || '0')).join(''))}<label class="full">手动追加 BT Trackers（逗号分隔）<textarea name="bt-tracker" rows="4">${config['bt-tracker'] || ''}</textarea></label></div><div class="form-actions"><button type="submit" class="primary">保存参数</button></div></form>`
  );
  bindForm('#options-form', async data => {
    await api('/options', 'POST', { nodeId: node, gid, options: data });
    if (!gid && node === 'local')
      state.config.settings.localOptions = { ...state.config.settings.localOptions, ...data };
    closeModal();
    toast('参数已生效');
  });
}
