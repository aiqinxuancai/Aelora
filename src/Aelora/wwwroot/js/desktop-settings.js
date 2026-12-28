import { $, api, toast, run, html, raw, icon } from './core.js';

function lanSettings(desktop, auth) {
  const lan = desktop.lan;
  if (!lan)
    return html`<div class="settings-group settings-rows"><div class="setting-row"><div class="setting-label">
    <strong>局域网访问</strong>
    <small>监听地址由启动参数或服务配置指定。移除自定义监听配置并重启后，可在这里切换。</small>
  </div></div></div>`;
  const passwordHint = auth?.passwordRequired
    ? '其他设备打开网页后需登录。'
    : html`<button type="button" class="text-button" id="desktop-lan-password">设置访问密码</button>，避免其他设备直接查看文件和修改设置。`;
  return html`<div id="desktop-lan-panel" class="settings-group settings-rows">
    <div class="setting-row desktop-toggle">
      <div class="setting-label">
        <label for="desktop-lan"><strong>局域网访问</strong></label>
        <small>允许同一网络的手机、平板或电脑访问 Aelora，切换后自动保存。</small>
        <small>${raw(passwordHint)}</small>
      </div>
      <input type="checkbox" id="desktop-lan" role="switch" ${raw(lan.enabled ? 'checked' : '')}>
    </div>
    <div class="setting-row">
      <div class="setting-label" aria-live="polite">
        <small id="desktop-lan-summary" data-local="${desktop.url}">${lanSummary(lan, desktop.url)}</small>
        <div id="desktop-lan-links">${raw(lanLinks(lan))}</div>
      </div>
      <button type="button" class="compact with-icon" id="desktop-lan-refresh" ${raw(lan.enabled ? '' : 'hidden')}>${raw(icon('refresh'))}刷新地址</button>
    </div>
  </div>`;
}

function lanSummary(lan, local) {
  if (!lan.enabled) return `仅本机访问 · ${local}`;
  return lan.urls.length ? '在同一网络的设备上打开以下地址' : '已开启，等待可用的局域网地址';
}

function lanLinks(lan) {
  if (!lan.enabled) return '';
  const links = lan.urls.map(
    url => html`<div class="lan-address"><code>${url}</code>
    <button type="button" class="text-button" data-copy="${url}">复制地址</button></div>`
  );
  return html`${raw(links.join(''))}<small>${lan.warning || '若无法连接，请检查系统防火墙是否允许 Aelora 在当前网络接收入站连接。'}</small>`;
}

function bindLanSettings() {
  const toggle = $('#desktop-lan');
  if (!toggle) return;
  const refresh = $('#desktop-lan-refresh');
  const summary = $('#desktop-lan-summary');
  const links = $('#desktop-lan-links');
  const password = $('#desktop-lan-password');
  if (password) password.onclick = () => $('#change-password')?.click();
  const update = enabled =>
    run(async () => {
      refresh.disabled = true;
      try {
        const status =
          enabled === undefined ? await api('/desktop/lan') : await api('/desktop/lan', 'PUT', { enabled });
        toggle.checked = status.enabled;
        refresh.hidden = !status.enabled;
        summary.textContent = lanSummary(status, summary.dataset.local);
        links.innerHTML = lanLinks(status);
        if (enabled !== undefined) toast(status.enabled ? '已开启局域网访问' : '已切换为仅本机访问');
      } catch (error) {
        if (enabled !== undefined) toggle.checked = !enabled;
        throw error;
      } finally {
        refresh.disabled = false;
      }
    }, toggle);
  toggle.onchange = () => {
    const enabled = toggle.checked;
    if (
      enabled &&
      password &&
      !confirm('尚未设置访问密码。能连接到这台电脑的局域网设备将可以查看文件、管理下载和修改设置。确定开启吗？')
    ) {
      toggle.checked = false;
      return;
    }
    update(enabled);
  };
  refresh.onclick = () => update();
  links.onclick = async event => {
    const button = event.target.closest('[data-copy]');
    if (!button) return;
    try {
      await navigator.clipboard.writeText(button.dataset.copy);
      toast('局域网地址已复制');
    } catch {
      const selection = window.getSelection();
      selection.selectAllChildren(button.previousElementSibling);
      toast('已选中地址，请手动复制');
    }
  };
}

export function desktopSettings(desktop, auth) {
  if (!desktop?.available) return '';
  const tray = Boolean(desktop.tray);
  const mac = desktop.platform === 'macos';
  const bundle = mac && desktop.bundle;
  const autoStartHint = mac
    ? '下次登录时生效。登录后在后台运行，双击应用即可打开界面。'
    : tray
      ? '下次登录时自动在系统托盘运行，点击托盘图标即可打开界面。'
      : '下次登录时自动在后台运行。';
  const hint = mac
    ? (tray ? '关闭浏览器后，可通过菜单栏重新打开。' : '关闭浏览器后程序仍在后台运行。') +
      (bundle ? '将 Aelora 拖到「应用程序」或 Dock，便于再次打开。' : '移动程序目录后，请重新设置自启和快捷方式。')
    : '关闭浏览器后程序仍在后台运行。移动程序目录后，请重新设置自启和快捷方式。';
  const description = mac
    ? tray
      ? '菜单栏、开机自启与本地快捷操作'
      : '开机自启与本地快捷操作'
    : tray
      ? '系统托盘、开机自启与本地快捷操作'
      : '开机自启与桌面快捷方式';
  const dataHint = desktop.dataDirectory
    ? html`<p class="hint">数据目录：<code>${desktop.dataDirectory}</code>（升级新版本时先退出程序，保留此目录即可保留配置与记录）</p>`
    : '';
  const legacyAutoStart =
    desktop.legacyAutoStart && !desktop.autoStart
      ? '<div class="callout" id="desktop-legacy-autostart" role="status"><span>检测到旧版 Aria2Fast Web 自启项。启用 Aelora 自启会自动替换并清理旧项。</span> <button type="button" id="desktop-clear-legacy-autostart" class="text-button">清理旧版自启项</button></div>'
      : '';
  return html`<section class="settings-section" id="desktop"><div class="section-header"><h2>桌面与启动</h2><p class="section-desc">局域网访问、${raw(description)}</p></div>${raw(lanSettings(desktop, auth))}<div class="settings-group settings-rows">
    <div class="setting-row desktop-toggle">
      <div class="setting-label">
        <label for="desktop-autostart"><strong>开机自动启动</strong></label>
        <small>${autoStartHint}</small>
      </div>
      <input type="checkbox" role="switch" id="desktop-autostart" ${raw(desktop.autoStart ? 'checked' : '')}>
    </div>
    <div class="desktop-actions">${raw(legacyAutoStart)}<p class="hint">${raw(hint)}</p>${raw(dataHint)}<div class="backup-actions" style="margin-top:12px">${raw(
      bundle
        ? ''
        : '<button type="button" id="desktop-shortcut" class="secondary-action"><span>⚡</span><div><strong>创建桌面快捷方式</strong><small>在桌面生成启动图标</small></div></button>'
    )}<button type="button" id="desktop-open-downloads" class="secondary-action"><span>📂</span><div><strong>打开下载目录</strong><small>在文件管理器中查看已下载文件</small></div></button><button type="button" id="desktop-open-data" class="secondary-action"><span>🗂</span><div><strong>打开数据目录</strong><small>查看配置、日志与备份数据</small></div></button><button type="button" id="desktop-quit" class="secondary-action danger-hover"><span>⏻</span><div><strong>退出程序</strong><small>安全保存任务并关闭后台服务</small></div></button></div></div></div></section>`;
}
export function bindDesktopSettings() {
  const toggle = $('#desktop-autostart');
  if (!toggle) return;
  bindLanSettings();
  const legacyNotice = $('#desktop-legacy-autostart');
  const applyStatus = status => {
    toggle.checked = status.autoStart;
    if (legacyNotice) legacyNotice.hidden = !status.legacyAutoStart;
  };
  toggle.onchange = () =>
    run(async () => {
      const enabled = toggle.checked;
      try {
        const status = await api('/desktop/autostart', 'PUT', { enabled });
        applyStatus(status);
        toast(enabled ? '已启用登录后自动启动' : '已关闭自动启动');
      } catch (error) {
        toggle.checked = !enabled;
        throw error;
      }
    }, toggle);
  const cleanupLegacy = $('#desktop-clear-legacy-autostart');
  if (cleanupLegacy)
    cleanupLegacy.onclick = () =>
      run(async () => {
        applyStatus(await api('/desktop/autostart', 'PUT', { enabled: false }));
        toast('旧版自启项已清理');
      }, cleanupLegacy);
  const shortcut = $('#desktop-shortcut');
  if (shortcut)
    shortcut.onclick = () =>
      run(async () => {
        await api('/desktop/shortcut', 'POST');
        toast('桌面快捷方式已创建');
      }, shortcut);
  const openDownloads = $('#desktop-open-downloads');
  if (openDownloads)
    openDownloads.onclick = () =>
      run(async () => {
        await api('/desktop/open-folder', 'POST', { target: 'downloads' });
        toast('已打开下载目录');
      }, openDownloads);
  const openData = $('#desktop-open-data');
  if (openData)
    openData.onclick = () =>
      run(async () => {
        await api('/desktop/open-folder', 'POST', { target: 'data' });
        toast('已打开数据目录');
      }, openData);
  const quit = $('#desktop-quit');
  if (quit)
    quit.onclick = () =>
      run(async () => {
        if (!confirm('确定退出 Aelora？后台下载与定时订阅将暂停，直到下次启动。')) return;
        await api('/desktop/quit', 'POST');
        toast('正在安全退出 Aelora…');
      }, quit);
}
