import { directoryField, bindDirectory, rememberDirectory, previewDialog } from './directory-picker.js';
import { autofillButton, bindAutofill } from './subscription-autofill.js';
import {
  $,
  esc,
  icon,
  state,
  api,
  toast,
  run,
  modal,
  closeModal,
  heading,
  empty,
  field,
  check,
  bindForm,
  nodeOptions,
  time,
  maskSecrets,
  bytes,
  html,
  raw
} from './core.js';
let list = [];
let removeMenuListeners = () => {};
let statusFilter = 'all';
let query = '';
function ago(value) {
  if (!value) return '尚未检查';
  const minutes = Math.floor((Date.now() - new Date(value)) / 60000);
  if (minutes < 1) return '刚刚检查';
  if (minutes < 60) return minutes + ' 分钟前检查';
  if (minutes < 1440) return Math.floor(minutes / 60) + ' 小时前检查';
  if (minutes < 43200) return Math.floor(minutes / 1440) + ' 天前检查';
  return time(value) + ' 检查';
}
// Mikan posters come at the thumbnail's own size (cropped to 2:3): a 400 px poster shrunk by the browser looks jagged.
const posterAttributes = url =>
  /^\/api\/anime\/\d+\/poster$/.test(url)
    ? 'src="' +
      esc(url) +
      '?w=96" srcset="' +
      esc(url) +
      '?w=96 96w, ' +
      esc(url) +
      '?w=144 144w" sizes="(max-width: 760px) 56px, 72px"'
    : 'src="' + esc(url) + '"';
function subscriptionCard(s, showNode) {
  const id = s.id;
  const submitted = s.history.filter(h => !h.skipped).length;
  const node = showNode ? state.config.nodes.find(n => n.id === s.nodeId)?.name || s.nodeId : '';
  const rules = [
    s.filter ? ['包含', s.filter, s.isFilterRegex] : null,
    s.excludeFilter ? ['排除', s.excludeFilter, s.isExcludeFilterRegex] : null
  ].filter(Boolean);
  const extra = s.lastError
    ? [html`<span class="sub-error" title="${s.lastError}">检查失败：${s.lastError}</span>`]
    : rules.map(
        ([label, value, regex]) =>
          html`<span class="sub-rule" title="${label}${raw(regex ? '（正则）' : '')}：${value}"><small>${label}${raw(regex ? ' .*' : '')}</small><span>${value}</span></span>`
      );
  const meta = html`<span>已提交 <b>${submitted}</b></span>
    <span title="最近检查：${time(s.lastChecked)}">${ago(s.lastChecked)}</span>
    ${raw(node ? html`<span title="下载节点">${node}</span>` : '')}`;
  // Mikan's poster first, then the media library's; the image is removed when none loads.
  const poster = s.posters?.length
    ? html`<div class="sub-poster" aria-hidden="true"><img alt="" loading="lazy" data-poster="0" ${raw(posterAttributes(s.posters[0]))}></div>`
    : '';
  const status = !s.enabled ? '已暂停' : s.lastError ? '异常' : '追更中';
  return html`<article class="sub-card${raw(s.enabled ? '' : ' paused')}${raw(poster ? ' has-poster' : '')}" data-sub-id="${id}">
    ${raw(poster)}<div class="sub-placeholder" aria-hidden="true">${raw(icon('rss'))}</div>
    <div class="sub-main">
      <div class="sub-title"><h3 title="${s.name + '\n' + maskSecrets(s.url)}">${s.name}</h3></div>
      <div class="sub-meta"><span class="sub-status ${s.enabled && s.lastError ? 'error' : ''}">${status}</span>${raw(meta)}</div>
      <div class="sub-tags">${raw(extra.join('') || '<span class="sub-rule">全部发布</span>')}</div>
    </div>
    <div class="sub-actions"><button data-edit="${id}" aria-label="编辑：${s.name}" title="编辑">${raw(icon('edit'))}</button><details class="sub-more"><summary aria-label="${s.name}：更多操作" title="更多操作">${raw(icon('more'))}</summary><div class="sub-menu"><button data-history="${id}">查看历史</button><button data-check="${id}">立即检查</button><button data-redownload="${id}">重新下载全部</button><button data-toggle="${id}">${raw(s.enabled ? '暂停订阅' : '启用订阅')}</button><button data-delete="${id}" class="danger">删除订阅</button></div></details></div></article>`;
}

const statuses = [
  ['all', '全部订阅', () => true],
  ['active', '追更中', s => s.enabled && !s.lastError],
  ['paused', '已暂停', s => !s.enabled],
  ['error', '异常', s => s.enabled && !!s.lastError]
];

function filterCards() {
  const match = statuses.find(([key]) => key === statusFilter)[2];
  const keyword = query.trim().toLowerCase();
  let count = 0;
  document.querySelectorAll('#sub-tabs button').forEach(button => {
    button.setAttribute('aria-pressed', String(button.dataset.status === statusFilter));
  });
  document.querySelectorAll('.sub-grid .sub-card').forEach((card, i) => {
    const s = list[i];
    card.hidden = !match(s) || !s.name.toLowerCase().includes(keyword);
    if (!card.hidden) count++;
  });
  $('#sub-no-matches').hidden = count > 0;
}

export async function subscriptions() {
  removeMenuListeners();
  list = await api('/subscriptions');
  if (state.page !== 'subscriptions') return;
  const showNode = new Set(list.map(s => s.nodeId)).size > 1;
  const actions = html`<button class="with-icon" id="check-subs">${raw(icon('refresh'))}立即检查</button>
    <button id="new-sub" class="with-icon primary">${raw(icon('plus'))}添加订阅</button>`;
  const controls = html`<div class="sub-controls">
    <div class="tabs" id="sub-tabs">${raw(
      statuses
        .map(
          ([key, label, match]) =>
            html`<button data-status="${key}">${label} <span>${list.filter(match).length}</span></button>`
        )
        .join('')
    )}</div>
    <label class="inline-search">${raw(icon('search'))}<input type="search" id="sub-search" class="search" placeholder="搜索订阅名称" aria-label="搜索订阅" value="${query}"></label>
  </div>`;
  $('#content').innerHTML =
    html`${raw(heading('我的订阅', '每 ' + state.config.settings.subscriptionIntervalMinutes + ' 分钟自动检查，匹配后提交下载', actions))}
    ${raw(list.length ? controls : '')}
    <div class="sub-grid">${raw(list.map(s => subscriptionCard(s, showNode)).join(''))}</div>
    <div class="panel" id="sub-no-matches">${raw(
      list.length
        ? empty('没有匹配的订阅', '试试其他订阅状态或关键词。', 'sleep')
        : empty(
            '还没有订阅',
            '从番剧日历选择喜欢的作品和字幕组，或添加 RSS 地址。',
            'star',
            html`<a href="#anime" class="button primary">${raw(icon('anime'))}发现番剧</a>`
          )
    )}</div>`;
  if (list.length) {
    $('#sub-search').oninput = e => {
      query = e.target.value;
      filterCards();
    };
    $('#sub-tabs').onclick = e => {
      const button = e.target.closest('button');
      if (!button) return;
      statusFilter = button.dataset.status;
      filterCards();
    };
    filterCards();
  }
  $('#content')
    .querySelectorAll('.sub-poster img')
    .forEach(img =>
      img.addEventListener('error', () => {
        const s = list.find(x => x.id === img.closest('.sub-card').dataset.subId);
        const next = Number(img.dataset.poster) + 1;
        if (s?.posters?.[next]) {
          img.dataset.poster = next;
          img.removeAttribute('srcset');
          img.removeAttribute('sizes');
          img.src = s.posters[next];
          return;
        }
        img.closest('.sub-card').classList.remove('has-poster');
        img.parentElement.remove();
      })
    );
  $('#new-sub').onclick = () => editSubscription();
  $('#check-subs').onclick = e =>
    run(async () => {
      showCheck(await api('/subscriptions/check', 'POST', {}));
      await subscriptions();
    }, e.currentTarget);
  $('#content')
    .querySelectorAll('[data-edit]')
    .forEach(b => (b.onclick = () => editSubscription(list.find(x => x.id === b.dataset.edit))));
  $('#content')
    .querySelectorAll('[data-check]')
    .forEach(
      b =>
        (b.onclick = () =>
          run(async () => {
            showCheck(await api('/subscriptions/check', 'POST', { id: b.dataset.check }));
            await subscriptions();
          }, b))
    );
  $('#content')
    .querySelectorAll('[data-redownload]')
    .forEach(
      b =>
        (b.onclick = () =>
          run(async () => {
            if (
              !confirm(
                '重新提交此订阅源当前全部匹配资源？将忽略首次跳过和已提交历史，仍遵守包含/排除条件。可能产生重复任务；不会删除或强制覆盖现有文件。'
              )
            )
              return;
            showCheck(await api('/subscriptions/' + encodeURIComponent(b.dataset.redownload) + '/redownload', 'POST'));
            await subscriptions();
          }, b))
    );
  $('#content')
    .querySelectorAll('[data-toggle]')
    .forEach(
      b =>
        (b.onclick = () =>
          run(async () => {
            const s = list.find(x => x.id === b.dataset.toggle);
            await api('/subscriptions', 'POST', { ...s, enabled: !s.enabled });
            await subscriptions();
          }, b))
    );
  $('#content')
    .querySelectorAll('[data-delete]')
    .forEach(b => (b.onclick = () => deleteSubscription(list.find(x => x.id === b.dataset.delete))));
  $('#content')
    .querySelectorAll('[data-history]')
    .forEach(
      b =>
        (b.onclick = () => {
          const s = list.find(x => x.id === b.dataset.history);
          modal(
            s.name + ' · 订阅历史',
            s.history.length
              ? s.history
                  .slice()
                  .reverse()
                  .map(
                    h =>
                      html`<div class="file-row"><span>${h.title}<br><small class="muted">${time(h.time)} · ${raw(h.skipped ? '首次检查跳过（未下载）' : '已提交下载')}</small></span></div>`
                  )
                  .join('')
              : empty('暂无记录', '等待下一次订阅检查。', 'sleep')
          );
        })
    );
  const closeMenus = event => {
    if (event.type === 'keydown' && event.key !== 'Escape') return;
    const current = event.target.closest('.sub-more');
    document.querySelectorAll('.sub-more[open]').forEach(menu => {
      if (event.type === 'click' && menu === current && !event.target.closest('.sub-menu button')) return;
      menu.open = false;
      if (event.type === 'keydown') menu.querySelector('summary').focus();
    });
  };
  document.addEventListener('click', closeMenus);
  document.addEventListener('keydown', closeMenus);
  removeMenuListeners = () => {
    document.removeEventListener('click', closeMenus);
    document.removeEventListener('keydown', closeMenus);
  };
  state.leave = () => {
    removeMenuListeners();
    query = '';
    statusFilter = 'all';
  };
}

// Files are only listed for the local node: the server cannot reach a remote node's disk.
function deleteSubscription(s) {
  const local = s.nodeId === 'local';
  const path = '/subscriptions/' + encodeURIComponent(s.id);
  const node = state.config.nodes.find(n => n.id === s.nodeId)?.name || s.nodeId;
  modal(
    '删除订阅',
    html`<form id="delete-sub-form" class="stack"><p>确定删除订阅「<b>${s.name}</b>」吗？删除后不再检查更新，订阅历史一并移除。</p>${raw(
      local
        ? html`<div class="delete-files"><label class="check"><input type="checkbox" name="deleteFiles" disabled>同时删除有归属记录的本机文件</label><p class="hint" id="delete-files-summary" role="status">正在查找此订阅下载的文件…</p><div class="delete-file-list" id="delete-file-list" hidden></div><details id="legacy-subscription-files"><summary>选择旧文件</summary><div class="legacy-subscription-browser"><p class="hint">请核对要删除的文件。快捷选择仅作用于当前目录。</p><div class="legacy-directory"><button type="button" class="compact" data-legacy-parent hidden>上一级</button><span class="hint" data-legacy-directory></span></div><p class="hint" data-legacy-status role="status"></p><div class="legacy-file-actions" data-legacy-actions role="group" aria-label="当前目录快捷选择" hidden><button type="button" data-legacy-select="all">全选文件</button><button type="button" data-legacy-select="video">仅选视频</button><button type="button" data-legacy-select="non-video">仅选非视频</button><button type="button" data-legacy-select="subtitle">仅选字幕</button><button type="button" data-legacy-select="clear">清空本目录选择</button></div><div class="delete-file-list" data-legacy-entries></div></div></details><details id="selected-subscription-files" hidden><summary></summary><div class="delete-file-list"></div></details></div><p class="hint">删除有归属记录的文件时，未完成的任务会先停止并从下载列表移除。删除的文件无法恢复。</p>`
        : html`<p class="hint">已下载的任务和文件会保留。此订阅下载到远程节点「${node}」，无法从这里删除那里的文件。</p>`
    )}<div class="form-actions"><button type="button" id="cancel-delete-sub">取消</button><button type="submit" class="primary danger-solid">删除订阅</button></div></form>`
  );
  const form = $('#delete-sub-form');
  const submit = form.querySelector('[type=submit]');
  const selection = { root: null, files: new Map() };
  $('#cancel-delete-sub').onclick = closeModal;
  if (local) {
    const box = form.elements.deleteFiles;
    const summary = $('#delete-files-summary');
    const files = $('#delete-file-list');
    const browser = $('#legacy-subscription-files');
    const updateSubmit = () => {
      submit.textContent = box.checked || selection.files.size ? '删除订阅和文件' : '删除订阅';
    };
    box.onchange = updateSubmit;
    bindOldSubscriptionFiles(form, path, selection, updateSubmit);
    api(path + '/files')
      .then(r => {
        if (!form.isConnected) return;
        if (!r.files.length) {
          summary.textContent = '没有找到有归属记录的本机文件。';
          browser.open = true;
          return;
        }
        box.disabled = false;
        summary.textContent = '共 ' + r.files.length + ' 个文件，' + bytes(r.totalSize) + '。';
        files.hidden = false;
        files.innerHTML =
          r.files
            .slice(0, 200)
            .map(f => html`<div><span title="${f.path}">${f.path}</span><small>${bytes(f.size)}</small></div>`)
            .join('') +
          (r.files.length > 200 ? html`<div class="muted">… 另有 ${raw(r.files.length - 200)} 个文件</div>` : '');
      })
      .catch(error => {
        if (form.isConnected) {
          summary.textContent = '无法查找已下载的文件：' + error.message;
          browser.open = true;
        }
      });
  }
  bindForm('#delete-sub-form', async data => {
    const deleteFiles = local && data.deleteFiles;
    const chosen = selection.files.size
      ? { root: selection.root, files: [...selection.files.values()], deleteFiles }
      : null;
    const r = chosen
      ? await api(path + '/delete', 'POST', chosen)
      : await api(path + (deleteFiles ? '?deleteFiles=true' : ''), 'DELETE');
    closeModal();
    if (!deleteFiles && !chosen) toast('订阅已删除');
    else
      toast(
        '已删除订阅和 ' +
          r.deleted +
          ' 个文件' +
          (r.failed.length ? '；' + r.failed.length + ' 个文件未能删除：\n' + r.failed.slice(0, 5).join('\n') : ''),
        r.failed.length > 0
      );
    await subscriptions();
  });
}

function bindOldSubscriptionFiles(form, path, selection, onChange) {
  const browser = $('#legacy-subscription-files', form);
  const selected = $('#selected-subscription-files', form);
  const entries = $('[data-legacy-entries]', browser);
  const status = $('[data-legacy-status]', browser);
  const parent = $('[data-legacy-parent]', browser);
  const actions = $('[data-legacy-actions]', browser);
  let current = null,
    loading = false;

  function setSelected(file, checked) {
    if (checked) selection.files.set(file.path, file);
    else selection.files.delete(file.path);
  }

  function matchesSelectionMode(file, mode) {
    if (mode === 'non-video') return file.kind !== 'video';
    return mode === 'all' || file.kind === mode;
  }

  function updateActions() {
    const files = current?.files || [];
    actions.hidden = !files.length;
    for (const button of actions.querySelectorAll('[data-legacy-select]')) {
      const mode = button.dataset.legacySelect;
      const available =
        mode === 'clear'
          ? files.some(file => selection.files.has(file.path))
          : files.some(file => matchesSelectionMode(file, mode));
      button.disabled = loading || !available;
    }
  }

  function updateSelection() {
    const files = [...selection.files.values()];
    selected.hidden = !files.length;
    $('summary', selected).textContent = '已勾选 ' + files.length + ' 个旧文件';
    $('.delete-file-list', selected).innerHTML = files
      .map(
        f =>
          html`<div><span title="${f.path}">${f.path}</span><button type="button" data-remove-legacy="${f.path}" aria-label="取消选择 ${f.path}">取消选择</button></div>`
      )
      .join('');
    updateActions();
    onChange();
  }

  async function show(directory) {
    if (loading) return;
    loading = true;
    updateActions();
    status.textContent = '正在读取下载目录…';
    try {
      const result = await api(
        path + '/files/browse' + (directory == null ? '' : '?directory=' + encodeURIComponent(directory))
      );
      if (!form.isConnected) return;
      if (selection.root != null && selection.root !== result.root) {
        selection.files.clear();
        updateSelection();
      }
      selection.root = result.root;
      current = result;
      $('[data-legacy-directory]', browser).textContent = result.directory;
      parent.hidden = result.parent == null;
      status.textContent = result.files.length
        ? '可核对 ' + result.files.length + ' 个文件。'
        : result.folders.length
          ? '可进入子目录查看文件。'
          : '此目录没有可选文件。';
      entries.innerHTML =
        result.folders
          .map(
            folder =>
              html`<button type="button" class="legacy-subdirectory" data-legacy-folder="${folder.path}">${folder.name} /</button>`
          )
          .join('') +
        result.files
          .map(
            (file, index) =>
              html`<label class="check legacy-file"><input type="checkbox" data-legacy-file="${index}"${raw(selection.files.has(file.path) ? ' checked' : '')}><span title="${file.path}">${file.name}</span><small>${bytes(file.size)}${raw(file.matchesHistory ? ' · 与订阅历史同名' : '')}</small></label>`
          )
          .join('');
      entries.scrollTop = 0;
    } catch (error) {
      if (form.isConnected) status.textContent = '无法读取下载目录：' + error.message;
    } finally {
      loading = false;
      updateActions();
    }
  }

  browser.ontoggle = () => {
    if (browser.open && !current) show(null);
  };
  parent.onclick = () => show(current.parent);
  entries.onclick = event => {
    const folder = event.target.closest('[data-legacy-folder]');
    if (folder) show(folder.dataset.legacyFolder);
  };
  entries.onchange = event => {
    const box = event.target;
    const file = current?.files[box.dataset.legacyFile];
    if (!file) return;
    setSelected(file, box.checked);
    updateSelection();
  };
  actions.onclick = event => {
    const button = event.target.closest('[data-legacy-select]');
    if (!button || button.disabled || !current) return;
    const mode = button.dataset.legacySelect;
    const boxes = entries.querySelectorAll('[data-legacy-file]');
    current.files.forEach((file, index) => {
      const checked = matchesSelectionMode(file, mode);
      setSelected(file, checked);
      boxes[index].checked = checked;
    });
    updateSelection();
  };
  selected.onclick = event => {
    const button = event.target.closest('[data-remove-legacy]');
    if (!button) return;
    const path = button.dataset.removeLegacy;
    selection.files.delete(path);
    const index = current?.files.findIndex(file => file.path === path);
    const box = $('[data-legacy-file="' + index + '"]', entries);
    if (box) box.checked = false;
    updateSelection();
  };
}

function filterField(label, name, value, regexName, enabled) {
  return html`<div class="filter-field"><label for="sub-${name}">${label}</label><div class="filter-input"><input id="sub-${name}" name="${name}" value="${value}"><button type="button" class="regex-toggle" data-regex="${regexName}" aria-label="${label}：使用正则表达式" title="使用正则表达式" aria-pressed="${!!enabled}"><span aria-hidden="true">.*</span></button></div></div>`;
}
function regexOptions(form) {
  return Object.fromEntries(
    [...form.querySelectorAll('[data-regex]')].map(button => [
      button.dataset.regex,
      button.getAttribute('aria-pressed') === 'true'
    ])
  );
}

export function editSubscription(source = {}) {
  const s = {
    name: '',
    url: '',
    nodeId: state.config.selectedNodeId,
    directory: '',
    namePath: '',
    season: 0,
    filter: '',
    excludeFilter: '',
    isFilterRegex: false,
    enabled: true,
    skipExisting: false,
    ...source,
    autoDir: false
  };
  modal(
    source.id ? '编辑订阅' : '添加订阅',
    html`<form id="sub-form"><div class="form-grid">${raw(field('订阅名称', 'name', s.name, 'text', 'maxlength="120" placeholder="留空则根据订阅源自动生成"'))}<label>下载节点<select name="nodeId">${raw(nodeOptions(s.nodeId))}</select></label><div class="full sub-feed-field">${raw(field('RSS / Atom 地址', 'url', s.url, 'url', 'required'))}${raw(autofillButton())}</div><div class="full subscription-directory">${raw(directoryField('下载目录', s.directory))}<div class="hint directory-path"><span data-final-directory></span></div></div>${raw(field('作品目录名', 'namePath', s.namePath))}${raw(field('季度（0 = 不分季）', 'season', s.season, 'number', 'min="0" max="999"'))}<div class="full form-grid">${raw(filterField('包含关键词（多个用 | 分隔）', 'filter', s.filter, 'isFilterRegex', s.isFilterRegex))}${raw(
      filterField(
        '排除关键词',
        'excludeFilter',
        s.excludeFilter,
        'isExcludeFilterRegex',
        s.isExcludeFilterRegex ?? s.isFilterRegex
      )
    )}</div><div class="full stack">${raw(check('启用自动检查', 'enabled', s.enabled))}${raw(!source.id ? check('仅追更：首次检查跳过已有资源，不下载', 'skipExisting', s.skipExisting) : '')}</div></div><div class="form-actions"><button type="button" id="preview-sub">预览匹配</button><button type="submit" class="primary">保存订阅</button></div></form>`
  );
  bindDirectory($('#sub-form'), true);
  bindAutofill($('#sub-form'));
  $('#sub-form')
    .querySelectorAll('[data-regex]')
    .forEach(
      button =>
        (button.onclick = () =>
          button.setAttribute('aria-pressed', String(button.getAttribute('aria-pressed') !== 'true')))
    );
  let previewing = false;
  async function preview(data, confirmSave = false) {
    const form = $('#sub-form');
    if (previewing || form.dataset.aiFilling) return false;
    previewing = true;
    form.dataset.previewing = 'true';
    form.querySelector('#sub-ai-fill').disabled = true;
    try {
      return await showPreview(data, confirmSave);
    } finally {
      previewing = false;
      delete form.dataset.previewing;
      form.dispatchEvent(new Event('subscription-idle'));
    }
  }
  async function showPreview(data, confirmSave) {
    const form = $('#sub-form');
    const result = await api('/subscriptions/preview', 'POST', data);
    if (!form.isConnected || !$('#modal').open) return false;
    const matched = result.items.filter(x => x.matches);
    const ignored = result.items.filter(x => !x.matches);
    const row = x =>
      html`<div class="file-row preview-row${raw(x.matches ? '' : ' ignored')}"><span class="badge ${raw(x.matches ? '' : 'paused')}">${raw(x.matches ? '匹配' : '忽略')}</span><span class="preview-title">${x.item.title}</span></div>`;
    const content = result.items.length
      ? (matched.length
          ? html`<div class="preview-matched">${raw(matched.map(row).join(''))}</div>`
          : '<p class="hint preview-empty">当前筛选没有匹配到资源</p>') +
        (ignored.length
          ? html`<details class="preview-ignored"${raw(matched.length ? '' : ' open')}><summary><span>已忽略（${ignored.length} 条）</span></summary><div class="preview-ignored-list">${raw(ignored.map(row).join(''))}</div></details>`
          : '')
      : empty('暂无资源', '此订阅源还没有发布内容。');
    let directory = '';
    const missingName = confirmSave && !data.namePath?.trim();
    const suggested = missingName && result.suggestedNamePath;
    if (confirmSave) {
      directory = html`<section class="subscription-save-directory" aria-label="保存目录确认">${raw(
        missingName
          ? html`<p><strong>作品目录名未填写</strong></p><p class="hint">RSS 名称：${result.title}</p>${raw(
              suggested
                ? html`<label class="check"><input type="checkbox" data-use-feed-name checked><span>使用「<strong>${suggested}</strong>」作为作品目录名</span></label><p class="hint">取消勾选将保持作品目录名留空。</p>`
                : '<p class="hint">未能从 RSS 名称生成有效的目录名。确认后将保持留空，也可以返回手动填写。</p>'
            )}`
          : '<p><strong>确认下载目录</strong></p>'
      )}<p class="hint">最终下载路径</p><output data-save-directory aria-live="polite">${suggested ? result.directory.suggested : result.directory.current}</output></section>`;
    }
    const confirmation = previewDialog(
      '订阅匹配预览',
      html`${raw(directory)}<p class="hint preview-summary">${result.title} · ${matched.length} / ${result.items.length} 条匹配</p><div class="file-list preview-list">${raw(content)}</div>`,
      confirmSave ? '确认保存订阅' : ''
    );
    const choice = $('#feed-preview [data-use-feed-name]');
    let useSuggested = !!choice;
    if (choice)
      choice.onchange = () => {
        useSuggested = choice.checked;
        $('#feed-preview [data-save-directory]').textContent = useSuggested
          ? result.directory.suggested
          : result.directory.current;
      };
    if (!(await confirmation) || !form.isConnected || !$('#modal').open) return false;
    if (confirmSave) {
      if (useSuggested) {
        data.namePath = result.suggestedNamePath;
        form.elements.namePath.value = data.namePath;
        form.elements.namePath.dispatchEvent(new Event('input', { bubbles: true }));
      }
      if (!data.name?.trim()) {
        data.name = result.suggestedName;
        form.elements.name.value = data.name;
      }
    }
    return true;
  }
  $('#preview-sub').onclick = e =>
    run(async () => {
      const form = $('#sub-form');
      await preview({
        url: form.elements.url.value,
        filter: form.elements.filter.value,
        excludeFilter: form.elements.excludeFilter.value,
        ...regexOptions(form)
      });
    }, e.target);
  bindForm('#sub-form', async (data, form) => {
    const payload = { ...s, ...data, ...regexOptions(form) };
    if (!(await preview(payload, true))) return;
    const saved = await api('/subscriptions', 'POST', payload);
    if (!source.id) {
      statusFilter = 'all';
      query = '';
    }
    rememberDirectory(data.nodeId, data.directory);
    closeModal();
    toast('订阅已保存');
    if (!source.id && data.enabled) showCheck(await api('/subscriptions/check', 'POST', { id: saved.id }));
    if (state.page === 'subscriptions') await subscriptions();
  });
}

function showCheck(result) {
  const duplicates = result.duplicates ? '，重复资源跳过 ' + result.duplicates + ' 条' : '';
  toast('检查完成：提交 ' + result.submitted + ' 个任务，首次跳过 ' + result.skipped + ' 条' + duplicates);
  if (result.errors?.length) toast(result.errors.join('\n'), true);
}
