import { desktopSettings, bindDesktopSettings } from './desktop-settings.js';
import { versionRow } from './update.js';
import { localTuning, tuningOptions, bindLocalTuning } from './local-tuning.js';
import {
  $,
  esc,
  state,
  api,
  toast,
  run,
  modal,
  closeModal,
  heading,
  icon,
  field,
  switchField,
  bindForm,
  refreshConfig,
  formData,
  time,
  bytes,
  html,
  raw
} from './core.js';

// Build the shortcuts from rendered sections, including desktop-only settings.
function bindSectionLinks() {
  const links = $('#settings-links');
  const sections = [...document.querySelectorAll('#settings-form > .settings-section')];
  links.innerHTML = sections
    .map(section => html`<button type="button" aria-controls="${section.id}">${$('h2', section).textContent}</button>`)
    .join('');
  const buttons = [...links.querySelectorAll('button')];
  buttons.forEach((button, i) => {
    button.onclick = () => sections[i].scrollIntoView({ block: 'start' });
  });
  let active;
  function highlight() {
    const top = links.getBoundingClientRect().bottom + 40;
    const index = sections.findLastIndex(section => section.getBoundingClientRect().top <= top);
    const button = buttons[Math.max(index, 0)];
    if (active === button) return;
    active?.removeAttribute('aria-current');
    active = button;
    active.setAttribute('aria-current', 'location');
    links.scrollLeft = active.offsetLeft - (links.clientWidth - active.offsetWidth) / 2;
  }
  highlight();
  window.addEventListener('scroll', highlight, { passive: true });
  state.leave = () => window.removeEventListener('scroll', highlight);
}

export async function settings() {
  await refreshConfig();
  if (state.page !== 'settings') return;
  state.leave?.();
  const s = state.config.settings;
  const auth = state.config.auth || { passwordRequired: false, managedByEnv: false };
  $('#content').innerHTML =
    html`${raw(heading('设置中心'))}<div class="settings-single-page"><nav id="settings-links" aria-label="设置分区"></nav><div class="settings-content"><form id="settings-form">${raw(generalSection(auth, state.config.update))}${raw(desktopSettings(state.config.desktop, auth))}<section class="settings-section" id="nodes" data-section="nodes"><div class="section-header"><h2>下载节点</h2><p class="section-desc">管理本地和远程 Aria2 下载节点</p><button type="button" id="new-node" class="header-action">＋ 添加远程节点</button></div><div class="settings-group"><div class="nodes-list">${raw(
      state.config.nodes
        .map(
          n =>
            html`<div class="node-card"><div class="node-info"><div class="node-header"><strong>${n.name}</strong>${raw(
              n.id === 'local'
                ? html`<span class="badge ${raw(state.config.local.running ? 'success' : '')}">${raw(state.config.local.running ? '运行中' : '未启动')}</span>`
                : '<span class="badge">远程</span>'
            )}</div><div class="node-url">${n.url}</div></div><div class="node-actions"><button data-test-node="${n.id}" class="compact">测试连接</button>${raw(
              n.id !== 'local'
                ? html`<button data-edit-node="${n.id}" class="compact">编辑</button><button data-delete-node="${n.id}" class="compact danger">删除</button>`
                : '<button id="restart-local" class="compact">重启服务</button>'
            )}</div></div>`
        )
        .join('')
    )}${raw(state.config.local.error ? html`<div class="callout error">${state.config.local.error}</div>` : '')}</div></div></section><section class="settings-section" id="download" data-section="download"><div class="section-header"><h2>下载设置</h2><p class="section-desc">配置本地 Aria2 和自动订阅</p></div><div class="settings-group"><h4>本地 Aria2 服务</h4><div class="form-grid">${raw(switchField('启用服务器本地 Aria2', 'localEnabled', s.localEnabled))}${raw(field('RPC 端口', 'localRpcPort', s.localRpcPort, 'number', 'min="1024" max="65535"'))}${raw(field('执行文件路径', 'aria2Executable', s.aria2Executable, 'text', 'placeholder="留空自动查找"'))}${raw(field('本地下载目录', 'downloadDirectory', s.downloadDirectory, 'text', 'required'))}</div></div>${raw(localTuning(s, state.config.trackers))}<div class="settings-group"><h4>订阅与网络</h4><div class="form-grid">${raw(
      field(
        '订阅检查间隔（分钟）',
        'subscriptionIntervalMinutes',
        s.subscriptionIntervalMinutes,
        'number',
        'min="1" max="1440"'
      )
    )}<div class="full mikan-sites"><label>Mikan 站点（每行一个，靠前的优先）<textarea name="mikanSites" rows="3" required spellcheck="false" autocomplete="off">${(s.mikanSites || []).join('\n')}</textarea></label><div class="mikan-site-status"><div id="mikan-site-status" role="status" aria-live="polite">正在检测站点…</div><button type="button" id="mikan-check" class="compact">重新检测</button></div><p class="hint">程序启动时在后台检测，选用最靠前的可访问站点，修改站点或网络代理并保存后重新检测；访问时直接使用选中的站点，不再逐次检测。番剧日历、详情、海报、搜索、RSS 订阅都通过选中的站点（经网络代理）获取，种子下载失败时依次尝试其他站点。站点中途无法访问时，点「重新检测」即可改用其他站点。</p></div><div class="full">${raw(switchField('由服务端经代理预取种子文件（推荐）', 'proxyTorrentDownloads', s.proxyTorrentDownloads ?? true))}<p class="hint">.torrent 链接与 Torznab 下载链接先由 Web 服务经网络代理下载并校验，站点跳转到磁力链时自动改用磁力链。Mikan 种子始终如此处理。</p></div><div class="full">${raw(
      field(
        '网络代理地址',
        'proxyUrl',
        s.proxyUrl,
        'url',
        'placeholder="http://host:port（仅用于订阅、资源站与种子下载）"'
      )
    )}</div></div><p class="hint">修改执行文件、端口或目录后，请先保存设置，然后在节点管理中重启 Aria2 服务。</p></div></section>${raw(sourcesSection(s))}${raw(librarySection(s))}<section class="settings-section" id="ai" data-section="ai"><div class="section-header"><h2>AI 与智能功能</h2><p class="section-desc">配置 AI 服务与番剧智能分析</p><button type="button" id="new-ai" class="header-action">＋ 添加 AI 接口</button></div><div class="settings-group"><h4>AI 接口配置</h4>${raw(
      s.aiProfiles.length
        ? html`<div class="ai-profiles-list">${raw(
            s.aiProfiles
              .map(
                p =>
                  html`<div class="ai-profile-card"><div class="ai-profile-info"><div class="ai-profile-header"><strong>${p.name}</strong>${raw(
                    s.selectedAiId === p.id || (!s.selectedAiId && s.aiProfiles[0] === p)
                      ? ' <span class="badge primary">使用中</span>'
                      : ''
                  )}</div><div class="ai-profile-meta"><span class="ai-protocol">${p.protocol}</span><span class="ai-model">${p.modelName}</span></div><div class="ai-profile-url">${p.baseUrl}</div></div><div class="ai-profile-actions"><button type="button" data-select-ai="${p.id}" aria-pressed="${s.selectedAiId === p.id || (!s.selectedAiId && s.aiProfiles[0] === p)}" class="compact ${raw(s.selectedAiId === p.id || (!s.selectedAiId && s.aiProfiles[0] === p) ? 'primary' : '')}">${raw(s.selectedAiId === p.id || (!s.selectedAiId && s.aiProfiles[0] === p) ? '已启用' : '启用')}</button><button type="button" data-edit-ai="${p.id}" class="compact">编辑</button><button type="button" data-delete-ai="${p.id}" class="compact danger">删除</button></div></div>`
              )
              .join('')
          )}</div>`
        : '<div class="empty-state"><p class="hint">尚未配置 AI 接口，点击右上角「添加 AI 接口」开始。</p></div>'
    )}</div><div class="settings-group"><h4>AI 功能开关</h4><div class="form-grid">${raw(switchField('查看详情时自动翻译简介', 'translateSummary', s.translateSummary))}${raw(switchField('查看详情时自动生成评析', 'autoReview', s.autoReview))}</div></div><div class="settings-group"><h4>第三方服务密钥</h4><div class="form-grid">${raw(
      field(
        'TMDB API Key',
        'tmdbApiKey',
        s.tmdbApiKey,
        'password',
        'autocomplete="off" placeholder="用于获取番剧详细信息"'
      )
    )}<label>AI 网络搜索<select name="searchProvider">${raw(
      [
        ['keenable', 'Keenable（默认，无 Key 也可用）'],
        ['deepseek', 'DeepSeek 搜索（需要 Key，按次计费）'],
        ['brave', 'Brave Search'],
        ['serper', 'Serper'],
        ['serpapi', 'SerpApi'],
        ['tavily', 'Tavily'],
        ['none', '不使用网络搜索']
      ]
        .map(
          ([v, n]) =>
            html`<option value="${v}"${raw((s.searchProvider || 'keenable') === v ? ' selected' : '')}>${n}</option>`
        )
        .join('')
    )}</select></label>${raw(
      field(
        'Keenable API Key（可选）',
        'keenableApiKey',
        s.keenableApiKey,
        'password',
        'autocomplete="off" placeholder="留空使用免费接口"'
      )
    )}<label>AI 读取网页<select name="fetchProvider">${raw(
      [
        ['direct', '直接读取（免费，仅公开静态页面）'],
        ['deepseek', 'DeepSeek Fetch（需要 Key，按次计费，能读取更多网站）']
      ]
        .map(
          ([v, n]) =>
            html`<option value="${v}"${raw((s.fetchProvider || 'direct') === v ? ' selected' : '')}>${n}</option>`
        )
        .join('')
    )}</select></label>${raw(
      field(
        'DeepSeek API Key（搜索与读取网页）',
        'deepSeekApiKey',
        s.deepSeekApiKey,
        'password',
        'autocomplete="off" placeholder="留空时使用 DeepSeek AI 接口的 Key"'
      )
    )}${raw(field('Brave Search API Key', 'braveApiKey', s.braveApiKey, 'password', 'autocomplete="off"'))}${raw(field('Serper API Key', 'serperApiKey', s.serperApiKey, 'password', 'autocomplete="off"'))}${raw(field('SerpApi Key', 'serpApiKey', s.serpApiKey, 'password', 'autocomplete="off"'))}${raw(field('Tavily API Key', 'tavilyApiKey', s.tavilyApiKey, 'password', 'autocomplete="off"'))}</div><p class="hint">所选 AI 接口用于翻译、评析、订阅信息补全、文件整理与推送标题精简。TMDB 提供番剧元数据。评析可自主搜索、读取网页并调查原作，结果长期保存，切换模型后仍可查看。AI 评析与 AI 刮削的网络搜索默认使用 Keenable：不填 Key 时走免费接口（只发送检索词和应用名，请求次数受限），填写 Key 可提高额度。所选服务优先，失败时自动尝试其他可用服务（其余服务需要填写 Key）。网页正文抓取无需密钥，仅支持公开静态页面。</p></div></section><section class="settings-section" id="notification" data-section="notification"><div class="section-header"><h2>通知推送</h2><p class="section-desc">下载完成时接收即时通知</p></div><div class="settings-group"><h4>PushDeer 配置</h4><div class="form-grid">${raw(switchField('启用 PushDeer 下载完成推送', 'pushEnabled', s.pushEnabled))}${raw(field('PushDeer Key', 'pushKey', s.pushKey, 'password', 'autocomplete="off"'))}<div class="full">${raw(field('推送接口地址', 'pushEndpoint', s.pushEndpoint, 'url', 'required'))}</div></div><button type="button" id="test-push" class="secondary-action" style="margin-top:12px"><span>${raw(icon('check'))}</span><div><strong>测试 PushDeer</strong><small>保存当前设置并发送测试通知</small></div></button></div><div class="settings-group"><h4>Bark 配置</h4><div class="form-grid">${raw(switchField('启用 Bark 下载完成推送', 'barkEnabled', s.barkEnabled))}${raw(field('Bark 设备 Key', 'barkKey', s.barkKey, 'password', 'autocomplete="off"'))}<div class="full">${raw(
      field(
        'Bark 服务地址',
        'barkEndpoint',
        s.barkEndpoint ?? 'https://api.day.app/',
        'url',
        'required placeholder="https://api.day.app/"'
      )
    )}</div></div><p class="hint">从 Bark App 获取设备 Key。支持自建服务，只需填写服务地址，自动补上 /push。两个渠道可独立启用；测试通知不受开关限制。</p><button type="button" id="test-bark" class="secondary-action" style="margin-top:12px"><span>${raw(icon('check'))}</span><div><strong>测试 Bark</strong><small>保存当前设置并发送测试通知</small></div></button></div><div class="settings-group"><h4>AI 精简标题</h4><div class="form-grid">${raw(switchField('用 AI 提取剧集名和集数作为推送标题', 'aiPushTitle', s.aiPushTitle))}</div><p class="hint">开启后，所选 AI 接口会从文件名和下载目录中提取中文作品名和集数，推送「葬送的芙莉莲 第2季 第05集」这样的简短标题，代替冗长的原始文件名；只有外文名时使用通行的中文译名。未配置 AI、识别失败或 30 秒内无响应时，仍按原文件名推送。开启后，测试按钮会用一个示例发布名演示效果。</p></div><div class="settings-group"><h4>推送中的播放链接</h4><div class="form-grid"><div class="full">${raw(
      field(
        '外部访问地址',
        'publicUrl',
        s.publicUrl ?? '',
        'url',
        'placeholder="https://aelora.example.com（留空则不附带链接）"'
      )
    )}</div></div><p class="hint">填写从手机等设备访问本站的地址（如反向代理后的域名）。本地下载的视频完成后，推送会附带播放页链接：Bark 点击通知直接打开，PushDeer 显示在正文中。若已设置访问密码，打开时需要登录。</p></div></section><section class="settings-section" id="backup" data-section="backup"><div class="section-header"><h2>备份与同步</h2><p class="section-desc">订阅数据的导入导出与云端同步</p></div><div class="settings-group"><h4>本地备份</h4><div class="backup-actions"><a href="/api/backup" download class="secondary-action"><span>${raw(icon('download'))}</span><div><strong>导出订阅 JSON</strong><small>下载完整备份文件</small></div></a><button type="button" id="import-backup" class="secondary-action"><span>${raw(icon('upload'))}</span><div><strong>导入订阅数据</strong><small>从备份文件恢复</small></div></button></div><input type="file" id="backup-file" accept=".json" hidden></div><div class="settings-group"><h4>OSS 云端同步</h4><div class="form-grid">${raw(switchField('启用定时自动同步', 'ossAutoSync', s.oss.autoSync))}${raw(field('同步间隔（分钟）', 'ossIntervalMinutes', s.oss.intervalMinutes || 30, 'number', 'min="1" max="1440"'))}${raw(field('OSS Endpoint', 'ossEndpoint', s.oss.endpoint, 'url', 'placeholder="对象存储服务地址"'))}${raw(field('Bucket 名称', 'ossBucket', s.oss.bucket, 'text', 'placeholder="存储桶名称"'))}${raw(field('Access Key ID', 'ossAccessKeyId', s.oss.accessKeyId, 'text', 'placeholder="访问密钥 ID"'))}${raw(
      field(
        'Access Key Secret',
        'ossAccessKeySecret',
        s.oss.accessKeySecret,
        'password',
        'autocomplete="off" placeholder="访问密钥"'
      )
    )}<div class="full">${raw(field('对象 Key', 'ossObjectKey', s.oss.objectKey, 'text', 'placeholder="备份文件在 OSS 中的路径"'))}</div></div><div class="backup-actions" style="margin-top:12px"><button type="button" id="oss-upload" class="secondary-action"><span>${raw(icon('upload'))}</span><div><strong>上传到 OSS</strong><small>覆盖云端备份</small></div></button><button type="button" id="oss-download" class="secondary-action"><span>${raw(icon('download'))}</span><div><strong>从 OSS 合并</strong><small>拉取并合并云端数据</small></div></button></div><p class="hint">备份包含订阅规则与历史记录，不包含密钥和密码。导入采用合并模式，跨设备需先匹配节点 ID。</p></div></section><div class="settings-footer"><span class="settings-dirty" hidden>有未保存的更改</span><button class="primary large" type="submit">保存所有设置</button></div></form></div></div>`;

  bindSectionLinks();
  bindDesktopSettings();
  // Theme setup
  const currentTheme = window.getTheme();
  $('#theme-' + currentTheme).checked = true;
  document
    .querySelectorAll('[name="theme-choice"]')
    .forEach(radio => (radio.onchange = e => window.setTheme(e.target.value)));
  const settingsLogout = $('#settings-logout');
  if (settingsLogout)
    settingsLogout.onclick = e =>
      run(async () => {
        await api('/auth/logout', 'POST');
        window.dispatchEvent(new Event('auth-expired'));
      }, e.currentTarget);

  const save = async () => {
    const data = formData($('#settings-form'));
    const localOptions = tuningOptions(data, state.config.settings.localOptions);
    const settings = {
      ...state.config.settings,
      ...data,
      localOptions,
      oss: {
        autoSync: data.ossAutoSync,
        intervalMinutes: data.ossIntervalMinutes,
        endpoint: data.ossEndpoint,
        bucket: data.ossBucket,
        accessKeyId: data.ossAccessKeyId,
        accessKeySecret: data.ossAccessKeySecret,
        objectKey: data.ossObjectKey
      }
    };
    for (const key of Object.keys(settings))
      if (
        (key.startsWith('oss') && key !== 'oss') ||
        (key.startsWith('library') && key !== 'library') ||
        key.startsWith('src-')
      )
        delete settings[key];
    settings.library = {
      ...state.config.settings.library,
      enabled: data.libraryEnabled,
      fetchMetadata: data.libraryFetchMetadata,
      scanIntervalMinutes: data.libraryScanIntervalMinutes,
      bangumiApiUrl: data.libraryBangumiApiUrl,
      aiScrape: data.libraryAiScrape,
      writeNfo: data.libraryWriteNfo,
      folders: folderSettings(),
      autoDanmaku: data.libraryAutoDanmaku,
      danmakuServer: data.libraryDanmakuServer,
      danmakuToken: data.libraryDanmakuToken,
      transcoding: data.libraryTranscoding,
      ffmpegPath: data.libraryFfmpegPath,
      videoEncoder: data.libraryVideoEncoder,
      maxHeight: Number(data.libraryMaxHeight),
      maxTranscodes: data.libraryMaxTranscodes,
      vaapiDevice: data.libraryVaapiDevice
    };
    settings.mikanSites = String(data.mikanSites || '')
      .split(/[\s,，]+/)
      .filter(Boolean);
    settings.animeSources = {
      ...state.config.settings.animeSources,
      ...Object.fromEntries(
        SOURCES.map(([key]) => [
          key,
          { enabled: data['src-' + key + '-enabled'], baseUrl: data['src-' + key + '-baseUrl'] || '' }
        ])
      ),
      mikan: { enabled: data['src-mikan-enabled'], baseUrl: '' }
    };
    await api('/settings', 'PUT', settings);
    await refreshConfig();
    markDirty(false);
  };
  const footer = $('.settings-footer');
  const markDirty = dirty => {
    if (!footer.isConnected) return;
    footer.classList.toggle('dirty', dirty);
    footer.querySelector('.settings-dirty').hidden = !dirty;
  };
  for (const type of ['input', 'change'])
    $('#settings-form').addEventListener(type, e => {
      if (e.target.name && e.target.type !== 'file' && e.target.name !== 'theme-choice') markDirty(true);
    });
  const showMikan = r => {
    const el = $('#mikan-site-status');
    if (el) el.innerHTML = mikanStatus(r);
  };
  api('/mikan/sites')
    .then(showMikan)
    .catch(error => {
      const el = $('#mikan-site-status');
      if (el) el.textContent = '站点状态读取失败：' + error.message;
    });
  $('#mikan-check').onclick = e =>
    run(async () => {
      await save();
      $('#mikan-site-status').textContent = '正在检测站点…';
      const r = await api('/mikan/sites/check', 'POST');
      showMikan(r);
      toast(r.active ? '当前使用 ' + r.active : '没有可访问的 Mikan 站点', !r.sites.some(x => x.available));
    }, e.currentTarget);
  bindLocalTuning(save);
  bindForm('#settings-form', async () => {
    await save();
    toast('设置已保存');
  });
  $('#new-node').onclick = () => editNode();
  $('#new-ai').onclick = () => editAi();
  $('#new-torznab').onclick = () => editTorznab();
  const torznab = id => state.config.settings.animeSources.torznab.find(e => e.id === id);
  document
    .querySelectorAll('[data-edit-torznab]')
    .forEach(b => (b.onclick = () => editTorznab(torznab(b.dataset.editTorznab))));
  document.querySelectorAll('[data-test-torznab]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          const r = await api('/anime/torznab/test', 'POST', torznab(b.dataset.testTorznab));
          toast(torznabSummary(r));
        }, b))
  );
  document.querySelectorAll('[data-delete-torznab]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          if (!confirm('删除此 Torznab 索引器？使用它的订阅将无法再获取 API Key。')) return;
          await api('/anime/torznab/' + encodeURIComponent(b.dataset.deleteTorznab), 'DELETE');
          await reloadAiSettings();
        }, b))
  );
  document
    .querySelectorAll('[data-edit-node]')
    .forEach(b => (b.onclick = () => editNode(state.config.nodes.find(n => n.id === b.dataset.editNode))));
  document.querySelectorAll('[data-test-node]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          const r = await api('/nodes/' + b.dataset.testNode + '/test', 'POST');
          toast('连接成功 · Aria2 ' + r.version);
        }, b))
  );
  document.querySelectorAll('[data-delete-node]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          if (!confirm('删除此远程节点？')) return;
          await api('/nodes/' + b.dataset.deleteNode, 'DELETE');
          await settings();
        }, b))
  );
  document.querySelectorAll('[data-select-ai]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          await api('/ai/profiles/' + encodeURIComponent(b.dataset.selectAi) + '/select', 'POST');
          await reloadAiSettings();
          toast('已切换使用的 AI 模型');
        }, b))
  );
  document
    .querySelectorAll('[data-edit-ai]')
    .forEach(b => (b.onclick = () => editAi(state.config.settings.aiProfiles.find(p => p.id === b.dataset.editAi))));
  document.querySelectorAll('[data-delete-ai]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          if (!confirm('删除此 AI 接口？')) return;
          await api('/ai/profiles/' + encodeURIComponent(b.dataset.deleteAi), 'DELETE');
          await reloadAiSettings();
        }, b))
  );
  $('#restart-local').onclick = e =>
    run(async () => {
      await save();
      const r = await api('/local/restart', 'POST');
      if (r.error) throw new Error(r.error);
      toast('本地 Aria2 已重启');
      await settings();
    }, e.target);
  const pushTested = (name, r) =>
    r?.aiError
      ? toast(name + ' 测试通知已用原文件名发送，AI 精简标题失败：' + r.aiError, true)
      : toast(name + ' 测试通知已发送' + (r?.aiTitle ? '，AI 标题：' + r.aiTitle : ''));
  $('#test-push').onclick = e =>
    run(async () => {
      await save();
      pushTested('PushDeer', await api('/push/test', 'POST'));
    }, e.currentTarget);
  $('#test-bark').onclick = e =>
    run(async () => {
      await save();
      pushTested('Bark', await api('/bark/test', 'POST'));
    }, e.currentTarget);
  const showLibrary = r => {
    const el = $('#library-status');
    if (el) el.textContent = libraryStatus(r);
  };
  api('/library/status')
    .then(showLibrary)
    .catch(error => {
      const el = $('#library-status');
      if (el) el.textContent = '媒体库状态读取失败：' + error.message;
    });
  $('#add-folder').onclick = () => {
    $('#library-folders').insertAdjacentHTML('beforeend', folderRow());
    $('#library-folders .folder-row:last-child .folder-path').focus();
  };
  $('#library-folders').onclick = e => {
    const b = e.target.closest('[data-remove-folder]');
    if (b) b.closest('.folder-row').remove();
  };
  let ffmpegInfo = null,
    following = false;
  const showFfmpeg = r => {
    ffmpegInfo = r;
    const el = $('#ffmpeg-status');
    if (el) el.textContent = ffmpegStatus(r);
    const d = r.download,
      button = $('#ffmpeg-download'),
      note = $('#ffmpeg-download-note');
    if (!d || !button) return;
    button.disabled = !d.supported || d.status.state === 'running';
    note.textContent = d.supported
      ? '适用于 ' + d.platform + '，来自 ' + d.site + '，约 ' + bytes(d.approximateBytes) + '，保存到 ' + d.folder
      : '当前系统没有可自动下载的版本，请手动安装';
    if (d.status.state === 'running') followDownload();
  };
  // The download runs on the server; follow its progress until it ends, also when the page is opened again meanwhile.
  const followDownload = async () => {
    if (following) return;
    following = true;
    try {
      for (let s = await api('/library/ffmpeg/download'); ; s = await api('/library/ffmpeg/download')) {
        const el = $('#ffmpeg-status');
        if (!el?.isConnected) return;
        if (s.state !== 'running') {
          if (s.message) toast(s.message, s.state === 'failed');
          showFfmpeg(await api('/library/ffmpeg?refresh=true'));
          if (s.state === 'failed') el.textContent = s.message;
          return;
        }
        el.textContent =
          s.message +
          (s.total
            ? '：' +
              bytes(s.received) +
              ' / ' +
              bytes(s.total) +
              '（' +
              Math.floor((s.received * 100) / s.total) +
              '%）'
            : s.received
              ? '：' + bytes(s.received)
              : '');
        await new Promise(resolve => setTimeout(resolve, 1000));
      }
    } finally {
      following = false;
    }
  };
  api('/library/ffmpeg')
    .then(showFfmpeg)
    .catch(error => {
      const el = $('#ffmpeg-status');
      if (el) el.textContent = 'ffmpeg 状态读取失败：' + error.message;
    });
  $('#ffmpeg-detect').onclick = e =>
    run(async () => {
      await save();
      const r = await api('/library/ffmpeg?refresh=true');
      showFfmpeg(r);
      toast(r.available ? '已找到 ffmpeg' : r.error, !r.available);
    }, e.currentTarget);
  $('#ffmpeg-download').onclick = e =>
    run(async () => {
      const r = ffmpegInfo;
      if (
        r?.available &&
        !r.ffmpeg.startsWith(r.download.folder) &&
        !confirm('已找到 ffmpeg：' + r.ffmpeg + '\n下载的版本会优先使用，硬件编码支持可能不同。仍要下载吗？')
      )
        return;
      await api('/library/ffmpeg/download', 'POST');
      await followDownload();
    }, e.currentTarget);
  $('#ffmpeg-test').onclick = e =>
    run(async () => {
      await save();
      const r = await api('/library/ffmpeg/test', 'POST', { encoder: $('[name=libraryVideoEncoder]').value });
      toast('编码器可用 · 2 秒测试画面用时 ' + r.seconds + ' 秒');
    }, e.currentTarget);
  const decodeStatus = $('#ffmpeg-decode-status');
  $('#ffmpeg-decode-test').onclick = e =>
    run(async () => {
      decodeStatus.hidden = false;
      decodeStatus.classList.remove('error-text');
      decodeStatus.textContent = '正在测试服务器硬件解码…';
      try {
        const results = await api('/library/ffmpeg/test-decode', 'POST', {
          ffmpegPath: $('[name=libraryFfmpegPath]').value,
          vaapiDevice: $('[name=libraryVaapiDevice]').value
        });
        decodeStatus.textContent = results
          .map(
            ({ method, codec, seconds, error }) =>
              (method === 'videotoolbox' ? 'VideoToolbox' : method.toUpperCase()) +
              ' · ' +
              codec +
              ' · ' +
              (error ? '失败 · ' + error : '通过 · ' + seconds + ' 秒')
          )
          .join('\n');
        decodeStatus.classList.toggle(
          'error-text',
          results.every(r => r.error)
        );
      } catch (error) {
        decodeStatus.classList.add('error-text');
        decodeStatus.textContent = '硬解测试失败：' + error.message;
      }
    }, e.currentTarget);
  $('#library-scan').onclick = e =>
    run(async () => {
      await save();
      const r = await api('/library/scan', 'POST');
      showLibrary(r);
      toast(
        '扫描完成 · ' +
          r.series +
          ' 部作品，' +
          r.episodes +
          ' 个视频' +
          (r.fetchMetadata ? '；海报与简介将在后台获取' : '')
      );
    }, e.currentTarget);
  $('#oss-upload').onclick = e =>
    run(async () => {
      if (!confirm('用当前订阅覆盖 OSS 中的备份对象？')) return;
      await save();
      await api('/backup/oss/upload', 'POST');
      toast('已上传 OSS');
    }, e.target);
  $('#oss-download').onclick = e =>
    run(async () => {
      await save();
      const r = await api('/backup/oss/download', 'POST');
      toast('已合并 ' + r.imported + ' 条订阅');
    }, e.target);
  $('#import-backup').onclick = () => $('#backup-file').click();
  $('#backup-file').onchange = e =>
    run(async () => {
      const file = e.target.files[0];
      if (!file) return;
      const parsed = JSON.parse(await file.text());
      const r = await api('/backup/import', 'POST', parsed);
      toast('已导入 ' + r.imported + ' 条订阅');
      e.target.value = '';
    });
  const changePassword = $('#change-password');
  if (changePassword)
    changePassword.onclick = () => {
      const hasPassword = Boolean(auth.passwordRequired);
      modal(
        hasPassword ? '修改访问密码' : '设置访问密码',
        html`<form id="password-form" class="stack">${raw(
          hasPassword
            ? field('当前密码', 'currentPassword', '', 'password', 'required autocomplete="current-password"')
            : ''
        )}${raw(
          field(
            '新密码（至少 12 字符）',
            'newPassword',
            '',
            'password',
            'required minlength="12" autocomplete="new-password"'
          )
        )}${raw(
          field('确认新密码', 'confirmPassword', '', 'password', 'required minlength="12" autocomplete="new-password"')
        )}<button class="primary" type="submit">${raw(hasPassword ? '更新密码并重新登录' : '设置密码并重新登录')}</button></form>`
      );
      bindForm('#password-form', async data => {
        if (data.newPassword !== data.confirmPassword) throw new Error('两次输入的密码不一致');
        await api(
          '/auth/password',
          'POST',
          hasPassword
            ? { currentPassword: data.currentPassword, newPassword: data.newPassword }
            : { newPassword: data.newPassword }
        );
        closeModal();
        window.dispatchEvent(new Event('auth-expired'));
        toast(hasPassword ? '密码已更新，请重新登录' : '访问密码已设置，请重新登录');
      });
    };
  const clearPassword = $('#clear-password');
  if (clearPassword)
    clearPassword.onclick = () => {
      modal(
        '取消访问密码',
        html`<form id="clear-password-form" class="stack"><p class="hint">取消后无需登录即可访问工作空间，仅建议在受信任的本机或局域网环境使用。</p>${raw(field('当前密码', 'currentPassword', '', 'password', 'required autocomplete="current-password"'))}<button class="primary" type="submit">确认取消访问密码</button></form>`
      );
      bindForm('#clear-password-form', async data => {
        await api('/auth/password/clear', 'POST', { currentPassword: data.currentPassword });
        closeModal();
        await settings();
        toast('已取消访问密码');
      });
    };
}

const THEMES = [
  ['auto', icon('auto'), '跟随系统'],
  ['light', icon('sun'), '浅色'],
  ['dark', icon('moon'), '深色']
];
function generalSection(auth, update) {
  const themes = html`<div class="theme-selector" role="radiogroup" aria-label="外观主题">${raw(
    THEMES.map(
      ([value, icon, label]) =>
        html`<label class="theme-option"><input type="radio" name="theme-choice" value="${value}" id="theme-${value}"><span class="theme-card">${raw(icon)} ${label}</span></label>`
    ).join('')
  )}</div>`;
  return html`<section class="settings-section" id="general" data-section="general"><div class="section-header"><h2>外观与访问</h2><p class="section-desc">主题、访问密码与版本更新</p></div><div class="settings-group settings-rows"><div class="setting-row"><div class="setting-label"><strong>主题</strong><small>仅保存在当前浏览器</small></div>${raw(themes)}</div>${raw(passwordRow(auth))}<div class="setting-row" id="settings-version">${raw(versionRow(update))}</div></div></section>`;
}

// Logging out only makes sense with a password; without one the workspace opens directly again.
function passwordRow(auth) {
  const logout = '<button type="button" id="settings-logout" class="compact danger-hover">退出登录</button>';
  if (auth.managedByEnv)
    return html`<div class="setting-row"><div class="setting-label"><strong>访问密码</strong><small>已由环境变量 <code>AELORA_PASSWORD</code> 管理，修改后重启服务生效</small></div><div class="row-actions">${raw(logout)}</div></div>`;
  if (auth.passwordRequired)
    return html`<div class="setting-row"><div class="setting-label"><strong>访问密码</strong><small>已开启登录验证</small></div><div class="row-actions"><button type="button" id="change-password" class="compact">修改访问密码</button><button type="button" id="clear-password" class="compact danger-hover">取消访问密码</button>${raw(logout)}</div></div>`;
  return '<div class="setting-row"><div class="setting-label"><strong>访问密码</strong><small>未设置，无需登录即可访问。通过公网或共享网络访问时建议设置</small></div><div class="row-actions"><button type="button" id="change-password" class="compact">设置访问密码</button></div></div>';
}

const SOURCES = [
  ['acgRip', 'ACG.RIP', 'https://acg.rip', '华语新番与字幕组资源最全，国内直连较好'],
  ['nyaa', 'Nyaa', 'https://nyaa.si', '全球最大动漫 BT 站：生肉、英字、BD 合集；大陆需代理或镜像'],
  ['dmhy', '动漫花园', 'https://share.dmhy.org', '老牌华语综合站，冷门与老番较全；大陆需代理或镜像'],
  ['acgnx', '末日动漫', 'https://share.acgnx.se', '动漫花园风格的备用站，域名偶有变化']
];
function sourcesSection(s) {
  const sources = s.animeSources || {};
  const endpoints = sources.torznab || [];
  return html`<section class="settings-section" id="sources" data-section="sources"><div class="section-header"><h2>资源搜索源</h2><p class="section-desc">「发现番剧 → 资源搜索」与番剧详情补源使用的下载站</p><button type="button" id="new-torznab" class="header-action">＋ 添加 Torznab</button></div><div class="settings-group"><h4>内置下载源</h4><div class="source-config-list"><div class="source-config">${raw(switchField('Mikan', 'src-mikan-enabled', sources.mikan?.enabled ?? true))}<small class="hint">番剧条目与字幕组资源；搜索时在结果上方列出匹配的番剧，点开可订阅字幕组</small><small class="hint">使用「下载设置 → Mikan 站点」中选中的站点</small></div>${raw(
    SOURCES.map(
      ([key, name, url, desc]) =>
        html`<div class="source-config">${raw(switchField(name, 'src-' + key + '-enabled', sources[key]?.enabled))}<small class="hint">${desc}</small><input name="src-${key}-baseUrl" type="url" aria-label="${name} 源站或镜像地址" placeholder="${url}" value="${sources[key]?.baseUrl === url ? '' : sources[key]?.baseUrl || ''}"></div>`
    ).join('')
  )}</div><p class="hint">可填写镜像或反向代理地址，留空使用官方地址；请求经「网络代理地址」发出。本应用不内置绕过人机验证的功能，遇到验证时请改用镜像，或通过 Prowlarr / Jackett 接入。</p></div><div class="settings-group"><h4>Torznab 聚合索引器（Prowlarr / Jackett）</h4>${raw(
    endpoints.length
      ? html`<div class="ai-profiles-list">${raw(
          endpoints
            .map(
              e =>
                html`<div class="ai-profile-card torznab-card"><div class="ai-profile-info"><div class="ai-profile-header"><strong>${e.name}</strong><span class="badge ${raw(e.enabled ? 'success' : 'paused')}">${raw(e.enabled ? '已启用' : '已停用')}</span></div><div class="ai-profile-meta"><span class="ai-protocol">${raw(e.categories ? '分类 ' + esc(e.categories) : '全部分类')}</span><span class="ai-model">${raw(e.apiKey ? '已配置 API Key' : '未配置 API Key')}</span></div><div class="ai-profile-url">${e.url}</div></div><div class="ai-profile-actions"><button type="button" data-test-torznab="${e.id}" class="compact">测试</button><button type="button" data-edit-torznab="${e.id}" class="compact">编辑</button><button type="button" data-delete-torznab="${e.id}" class="compact danger">删除</button></div></div>`
            )
            .join('')
        )}</div>`
      : '<div class="empty-state"><p class="hint">尚未添加索引器。点击右上角「添加 Torznab」，即可通过 Prowlarr / Jackett 统一接入公开站与 PT 私有站。</p></div>'
  )}<p class="hint">站点登录、Cookie 与反爬由 Prowlarr / Jackett 处理（可搭配 FlareSolverr）。API Key 只保存在服务器，转为订阅时的地址中不包含 API Key。</p></div></section>`;
}
function librarySection(s) {
  const l = s.library || {};
  return html`<section class="settings-section" id="library" data-section="library"><div class="section-header"><h2>媒体库</h2><p class="section-desc">整理本地下载目录中的视频，按作品获取海报、简介与分集标题</p><button type="button" id="library-scan" class="header-action">立即扫描</button></div><div class="settings-group"><h4>扫描与资料获取</h4><div class="form-grid">${raw(switchField('启用媒体库', 'libraryEnabled', l.enabled ?? true))}${raw(switchField('从 Bangumi 获取海报与简介', 'libraryFetchMetadata', l.fetchMetadata ?? true))}${raw(
    field(
      '定时扫描间隔（分钟）',
      'libraryScanIntervalMinutes',
      l.scanIntervalMinutes || 60,
      'number',
      'min="5" max="1440"'
    )
  )}${raw(
    field(
      'Bangumi API 地址',
      'libraryBangumiApiUrl',
      l.bangumiApiUrl || 'https://api.bgm.tv',
      'url',
      'required placeholder="https://api.bgm.tv"'
    )
  )}</div><p class="hint">扫描下方「媒体目录」中列出的本机目录（默认是本地下载目录及其中的 tvshows、movies），本地任务下载完成后自动入库；远程节点下载的文件可以挂载到本机后作为媒体目录添加。从「发现番剧」订阅的作品通过 Mikan 页面精确关联 Bangumi 条目；其他视频按文件夹或文件名搜索匹配，Bangumi 找不到时，若已填写 TMDB API Key 会再查 TMDB。这些请求直接连接，不经过「网络代理地址」。</p><p id="library-status" class="hint" role="status" aria-live="polite">正在读取媒体库状态…</p></div><div class="settings-group"><h4>媒体目录</h4><div id="library-folders" class="folder-list">${raw((l.folders || []).map(folderRow).join(''))}</div><button type="button" id="add-folder" class="compact">＋ 添加目录</button><p class="hint">每个目录选择一个类别：番剧优先匹配 Bangumi，剧集和电影在填写 TMDB API Key 后优先匹配 TMDB。相对路径（以及留空）位于「本地下载目录」之内，例如默认的 tvshows、movies 在 Docker 中就是 /downloads/tvshows、/downloads/movies；也可以填写绝对路径添加其他位置的视频。位于另一个目录之内的目录按自己的类别整理。</p>${raw(switchField('常规匹配找不到时，自动用 AI 刮削（每部作品一次，需要配置 AI 接口）', 'libraryAiScrape', l.aiScrape ?? true))}${raw(
    switchField(
      '把刮削到的资料写入媒体目录（NFO 与海报，Jellyfin / Emby / Kodi 可直接读取）',
      'libraryWriteNfo',
      l.writeNfo ?? true
    )
  )}</div><div class="settings-group"><h4>在线弹幕</h4><div class="form-grid"><div class="full">${raw(switchField('播放时自动从弹弹play PC 获取弹幕', 'libraryAutoDanmaku', l.autoDanmaku ?? false))}</div>${raw(
    field(
      '弹弹play PC 服务地址',
      'libraryDanmakuServer',
      l.danmakuServer || '',
      'url',
      'placeholder="http://192.168.1.10:80"'
    )
  )}${raw(field('远程访问密钥（可选）', 'libraryDanmakuToken', l.danmakuToken || '', 'password', 'autocomplete="off"'))}</div><p class="hint">在弹弹play PC 开启「媒体库远程访问」，并让两边媒体库收录同一视频。填写 Aelora 服务器能访问的地址。有本地弹幕文件时，播放器会优先使用本地弹幕。</p></div><div class="settings-group"><h4>转码（ffmpeg，可选）</h4><div class="form-grid">${raw(switchField('浏览器放不了时，用 ffmpeg 转封装或转码', 'libraryTranscoding', l.transcoding ?? true))}${raw(
    field(
      'ffmpeg 位置',
      'libraryFfmpegPath',
      l.ffmpegPath || '',
      'text',
      'placeholder="留空自动查找（下载的版本、程序目录、PATH）"'
    )
  )}<label>视频编码器<select name="libraryVideoEncoder">${raw(
    ENCODERS.map(
      ([v, n]) => html`<option value="${v}"${raw((l.videoEncoder || 'libx264') === v ? ' selected' : '')}>${n}</option>`
    ).join('')
  )}</select></label><label>转码分辨率上限<select name="libraryMaxHeight">${raw(
    [
      [1080, '1080p'],
      [720, '720p'],
      [480, '480p'],
      [1440, '1440p'],
      [2160, '2160p'],
      [0, '不限制（保持原始）']
    ]
      .map(([v, n]) => html`<option value="${v}"${raw((l.maxHeight ?? 1080) === v ? ' selected' : '')}>${n}</option>`)
      .join('')
  )}</select></label>${raw(field('同时转码的视频数', 'libraryMaxTranscodes', l.maxTranscodes || 2, 'number', 'min="1" max="8"'))}${raw(field('VAAPI 设备（Linux）', 'libraryVaapiDevice', l.vaapiDevice || '/dev/dri/renderD128', 'text'))}</div><div class="backup-actions" style="margin-top:12px"><button type="button" id="ffmpeg-detect" class="secondary-action"><span>${raw(icon('search'))}</span><div><strong>检测 ffmpeg</strong><small>保存设置并查找 ffmpeg 与 ffprobe</small></div></button><button type="button" id="ffmpeg-test" class="secondary-action"><span>${raw(icon('active'))}</span><div><strong>测试编码器</strong><small>用所选编码器转码 2 秒测试画面</small></div></button><button type="button" id="ffmpeg-decode-test" class="secondary-action"><span>${raw(icon('video'))}</span><div><strong>测试硬解</strong><small>用内置样片验证服务器硬件解码</small></div></button><button type="button" id="ffmpeg-download" class="secondary-action" disabled><span>${raw(icon('download'))}</span><div><strong>下载 ffmpeg</strong><small id="ffmpeg-download-note">正在读取适合本机的版本…</small></div></button></div><p id="ffmpeg-status" class="hint" role="status" aria-live="polite">正在检测 ffmpeg…</p><p id="ffmpeg-decode-status" class="hint pre" role="status" aria-live="polite" hidden></p><p class="hint">播放时先判断浏览器能否直接播放；不能时，画面编码浏览器支持就只转封装（几乎不占 CPU），否则转码为 H.264。没有 ffmpeg 时只能直接播放原文件或用外部播放器，也可以点「下载 ffmpeg」自动下载适合本机系统和处理器的静态版本（校验 SHA256 后保存到数据目录，Docker 中更新镜像后仍然保留）。硬件编码器需要对应的显卡驱动，Docker 中还要映射 /dev/dri 等设备；需要 VAAPI 时建议使用带 ffmpeg 的镜像。</p></div></section>`;
}
const CATEGORIES = [
  ['Anime', '番剧'],
  ['Series', '剧集'],
  ['Movie', '电影']
];
function folderRow(f = { id: '', path: '', category: 'Anime' }) {
  return html`<div class="folder-row" data-folder="${f.id || ''}"><input type="text" class="folder-path" aria-label="目录路径" value="${f.path || ''}" placeholder="留空表示本地下载目录本身"><select class="folder-category" aria-label="类别">${raw(
    CATEGORIES.map(
      ([v, n]) => html`<option value="${v}"${raw(f.category === v ? ' selected' : '')}>${n}</option>`
    ).join('')
  )}</select><button type="button" class="compact danger" data-remove-folder>删除</button></div>`;
}
const folderSettings = () =>
  [...document.querySelectorAll('#library-folders .folder-row')].map(r => ({
    id: r.dataset.folder,
    path: r.querySelector('.folder-path').value.trim(),
    category: r.querySelector('.folder-category').value
  }));
const ENCODERS = [
  ['libx264', 'x264 软件编码（兼容性最好）'],
  ['h264_nvenc', 'NVIDIA NVENC'],
  ['h264_qsv', 'Intel Quick Sync（QSV）'],
  ['h264_vaapi', 'VAAPI（Linux 核显 / AMD）'],
  ['h264_videotoolbox', 'Apple VideoToolbox'],
  ['h264_amf', 'AMD AMF（Windows）']
];
const ffmpegStatus = r =>
  r.available
    ? '已找到 ' +
      r.version +
      '（' +
      r.ffmpeg +
      '）· 可用编码器：' +
      (r.encoders.length ? r.encoders.join('、') : '无 H.264 编码器') +
      (r.enabled ? '' : ' · 转码已关闭')
    : r.error || '没有找到 ffmpeg';
const libraryStatus = r =>
  !r.enabled
    ? '媒体库已关闭'
    : r.scanning
      ? '正在扫描…'
      : !r.lastScan
        ? '尚未扫描'
        : '共 ' +
          r.series +
          ' 部作品、' +
          r.episodes +
          ' 个视频 · 已匹配 ' +
          r.matched +
          (r.pending ? ' · 待获取 ' + r.pending : '') +
          (r.unmatched ? ' · 未找到 ' + r.unmatched : '') +
          (r.failed ? ' · 获取失败 ' + r.failed : '') +
          ' · 上次扫描 ' +
          time(r.lastScan) +
          (r.warning ? ' · ' + r.warning : '');
const mikanStatus = r =>
  !r.sites.length
    ? '尚未检测'
    : html`<ul class="mikan-site-list">${raw(
        r.sites
          .map(
            x =>
              html`<li class="${raw(x.available ? 'ok' : 'failed')}"><span class="mikan-site-url">${x.url}</span>${raw(x.url === r.active && x.available ? '<span class="badge success">使用中</span>' : '')}<small>${raw(x.available ? '可访问 · ' + x.elapsedMs + ' ms' : esc(x.error || '不可访问'))}</small></li>`
          )
          .join('')
      )}</ul>${raw(r.sites.some(x => x.available) ? '' : '<p class="hint error">所有站点都无法访问，请检查网络代理。</p>')}`;
const torznabSummary = r =>
  '连接成功' +
  (r.title ? ' · ' + r.title : '') +
  ' · ' +
  r.categories +
  ' 个分类' +
  (r.anime ? ' · 含动漫分类' : '') +
  (r.searchAvailable ? '' : ' · 未开启搜索') +
  ' · ' +
  r.elapsedMs +
  ' ms';
function editTorznab(source = {}) {
  modal(
    source.id ? '编辑 Torznab 索引器' : '添加 Torznab 索引器',
    html`<form id="torznab-form" class="stack">${raw(field('名称', 'name', source.name || 'Prowlarr', 'text', 'required maxlength="60"'))}${raw(field('Torznab 地址', 'url', source.url || '', 'url', 'required placeholder="http://192.168.1.10:9696/1/api"'))}${raw(field('API Key', 'apiKey', source.apiKey || '', 'password', 'autocomplete="off"'))}${raw(
      field(
        '分类（逗号分隔，留空搜索全部）',
        'categories',
        source.categories ?? '5070',
        'text',
        'placeholder="5070" pattern="[0-9, ]*"'
      )
    )}${raw(switchField('启用此索引器', 'enabled', source.enabled ?? true))}<p class="hint">Prowlarr：打开索引器复制 Torznab 地址（形如 http://主机:9696/1/api），API Key 位于「设置 → 通用」。Jackett：复制索引器的「Torznab Feed」地址，或使用 all 聚合地址。5070 为动漫分类。</p><div class="ai-editor-actions"><button type="button" id="test-torznab">测试连接</button><button type="submit" class="primary">保存索引器</button></div><div id="torznab-test-result" class="callout" role="status" aria-live="polite" hidden></div></form>`
  );
  const form = $('#torznab-form');
  const result = $('#torznab-test-result');
  const test = $('#test-torznab');
  const payload = () => ({ ...source, ...formData(form), ...(source.id ? { id: source.id } : {}) });
  form.addEventListener('input', () => {
    if (!result.hidden) {
      result.textContent = '参数已修改，请重新测试。';
      result.className = 'callout';
    }
  });
  test.onclick = async () => {
    if (!form.reportValidity()) return;
    test.disabled = true;
    result.hidden = false;
    result.className = 'callout';
    result.textContent = '正在连接索引器…';
    try {
      const r = await api('/anime/torznab/test', 'POST', payload());
      if (form.isConnected) {
        result.className = 'callout ai-test-success';
        result.textContent = torznabSummary(r);
      }
    } catch (error) {
      if (form.isConnected) {
        result.className = 'callout error';
        result.textContent = '连接失败\n' + error.message;
      }
    } finally {
      test.disabled = false;
    }
  };
  bindForm('#torznab-form', async () => {
    await api('/anime/torznab', 'POST', payload());
    closeModal();
    toast('索引器已保存');
    await reloadAiSettings();
  });
}

function editNode(source = {}) {
  modal(
    source.id ? '编辑节点' : '添加远程节点',
    html`<form id="node-form" class="stack">${raw(field('节点名称', 'name', source.name || '远程节点', 'text', 'required'))}${raw(field('JSON-RPC 地址', 'url', source.url || 'http://127.0.0.1:6800/jsonrpc', 'url', 'required'))}${raw(field('RPC Secret', 'secret', source.secret || '', 'password', 'autocomplete="off"'))}${raw(field('远程默认下载目录', 'downloadDirectory', source.downloadDirectory || ''))}<p class="hint">地址从 Web 服务端连接。远程 Aria2 需启用 HTTP RPC，并允许 Web 服务器访问。</p><button class="primary" type="submit">保存节点</button></form>`
  );
  bindForm('#node-form', async data => {
    await api('/nodes', 'POST', { ...source, ...data });
    closeModal();
    toast('节点已保存');
    await settings();
  });
}
function editAi(source = {}) {
  const protocols = [
    ['OpenAIChatCompletions', 'OpenAI 兼容 · Chat Completions'],
    ['OpenAIResponses', 'OpenAI · Responses'],
    ['Claude', 'Anthropic · Messages'],
    ['Gemini', 'Google · Gemini']
  ];
  modal(
    source.id ? '编辑 AI 配置' : '添加 AI 配置',
    html`<form id="ai-form" class="stack">${raw(field('配置名称', 'name', source.name || 'AI 服务', 'text', 'required'))}<label>接口协议<select name="protocol">${raw(
      protocols
        .map(([v, t]) => html`<option value="${v}" ${raw(source.protocol === v ? 'selected' : '')}>${t}</option>`)
        .join('')
    )}</select></label>${raw(field('API 基础地址', 'baseUrl', source.baseUrl || 'https://api.openai.com', 'url', 'required'))}${raw(field('模型名称', 'modelName', source.modelName || '', 'text', 'required placeholder="填写服务商提供的模型 ID"'))}${raw(field('API Key', 'apiKey', source.apiKey || '', 'password', 'required autocomplete="off"'))}${raw(switchField('模型支持识图（图片输入），AI 刮削时可以查看候选海报', 'vision', source.vision))}<p class="hint">填写基础地址，不含 chat/completions 等末尾路径。兼容地址可包含 /v1。</p><div class="ai-editor-actions"><button type="button" id="test-ai">测试连接</button><button type="submit" class="primary">保存 AI 配置</button></div><div id="ai-test-result" class="callout" role="status" aria-live="polite" hidden></div></form>`
  );
  const form = $('#ai-form');
  const result = $('#ai-test-result');
  const test = $('#test-ai');
  let revision = 0;
  form.addEventListener('input', () => {
    revision++;
    if (!result.hidden) {
      result.textContent = '参数已修改，请重新测试。';
      result.className = 'callout';
    }
  });
  test.onclick = async () => {
    if (!form.reportValidity()) return;
    const current = revision;
    test.disabled = true;
    test.textContent = '连接中…';
    result.hidden = false;
    result.className = 'callout';
    result.textContent = '正在请求 AI 服务，请稍候…';
    try {
      const reply = await api('/ai/test-profile', 'POST', formData(form));
      if (!form.isConnected || revision !== current) return;
      result.className = 'callout ai-test-success';
      result.textContent = '连接成功 · ' + reply.elapsedMs + ' ms\\n返回内容：\\n' + reply.text;
    } catch (error) {
      if (form.isConnected && revision === current) {
        result.className = 'callout error';
        result.textContent = '连接失败\\n' + error.message;
      }
    } finally {
      test.disabled = false;
      test.textContent = '测试连接';
    }
  };
  bindForm('#ai-form', async data => {
    await api('/ai/profiles', 'POST', { ...source, ...data, ...(source.id ? { id: source.id } : {}) });
    closeModal();
    toast('AI 配置已保存');
    await reloadAiSettings();
  });
}

async function reloadAiSettings() {
  const draft = formData($('#settings-form'));
  await settings();
  for (const [name, value] of Object.entries(draft)) {
    const input = $('#settings-form').elements.namedItem(name);
    if (!input) continue;
    if (input.type === 'checkbox') input.checked = value;
    else if (input.tagName !== 'SELECT' || [...input.options].some(o => o.value === String(value))) input.value = value;
  }
}
