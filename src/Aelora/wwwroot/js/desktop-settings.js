import { $, esc, api, toast, run, html, raw } from './core.js';

export function desktopSettings(desktop) {
  if (!desktop?.available) return '';
  const tray = Boolean(desktop.tray);
  const mac = desktop.platform === 'macos';
  const bundle = mac && desktop.bundle;
  const autoStartLabel = mac
    ? '开机自动启动（登录后在后台运行，双击应用即可打开界面）'
    : tray
      ? '开机自动启动（登录后静默驻留系统托盘）'
      : '开机自动启动（登录后隐藏窗口运行）';
  const hint = mac
    ? (tray ? '关闭浏览器后程序仍在后台运行，可通过菜单栏重新打开。' : '关闭浏览器后程序仍在后台运行。') +
      '自启设置在下次登录时生效。' +
      (bundle ? '将 Aelora 拖到「应用程序」或 Dock，便于再次打开。' : '移动程序目录后，请重新设置自启和快捷方式。')
    : tray
      ? '关闭浏览器后程序仍在系统托盘运行，点击托盘图标或桌面快捷方式可随时重新打开，不会重复启动多个实例。移动程序目录后请重新设置自启和快捷方式。'
      : '此开关立即生效。启动完成后自动打开默认浏览器。移动程序目录后，请重新设置自启和快捷方式。';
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
  return html`<section class="settings-section" id="desktop"><div class="section-header"><h2>桌面与启动</h2><p class="section-desc">${raw(description)}</p></div><div class="settings-group"><label class="check"><input type="checkbox" id="desktop-autostart" ${raw(desktop.autoStart ? 'checked' : '')}>${raw(autoStartLabel)}</label>${raw(legacyAutoStart)}<p class="hint">${raw(hint)}</p>${raw(dataHint)}<div class="backup-actions" style="margin-top:12px">${raw(
    bundle
      ? ''
      : '<button type="button" id="desktop-shortcut" class="secondary-action"><span>⚡</span><div><strong>创建桌面快捷方式</strong><small>在桌面生成启动图标</small></div></button>'
  )}<button type="button" id="desktop-open-downloads" class="secondary-action"><span>📂</span><div><strong>打开下载目录</strong><small>在文件管理器中查看已下载文件</small></div></button><button type="button" id="desktop-open-data" class="secondary-action"><span>🗂</span><div><strong>打开数据目录</strong><small>查看配置、日志与备份数据</small></div></button><button type="button" id="desktop-quit" class="secondary-action danger-hover"><span>⏻</span><div><strong>退出程序</strong><small>安全保存任务并关闭后台服务</small></div></button></div></div></section>`;
}
export function bindDesktopSettings() {
  const toggle = $('#desktop-autostart');
  if (!toggle) return;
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
