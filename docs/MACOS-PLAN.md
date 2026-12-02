# macOS 桌面体验改进计划

> **状态（2026-12-02）**：规划中，尚未开始实施。macOS 发行包从未在真机运行过（见 [FEATURES.md](FEATURES.md) 与 [TESTING.md](TESTING.md)），本文中标注「待真机验证」的判断都需要在 Mac 上确认。

## 目标

让 macOS 用户能像 Windows 用户一样**下载、双击、使用**：

1. 不打开终端也能启动，关闭浏览器后服务仍在后台运行，再次双击就能打开界面；
2. 首次运行时，系统安全提示只需处理一次，并且有清楚的指引；
3. 启动失败时有可见的提示，而不是什么都不发生；
4. 开机自启、退出、升级的行为与设置页文案一致。

## 现状诊断

### 当前用户流程

1. 下载 `Aria2Fast.Web-osx-*.tar.gz` → 解压（通常落在 `~/Downloads`）→ 双击 `Start.command`；
2. 被 Gatekeeper 拦截（没有签名和公证），去「系统设置 → 隐私与安全性」放行；
3. 服务在终端窗口里运行，**关掉终端服务就停了**；
4. 在网页设置里点「创建桌面快捷方式」，才得到不开终端的 `.app` 启动器。

### 问题清单

| # | 问题 | 位置 | 影响 |
| --- | --- | --- | --- |
| P1 | 压缩包解压后每个文件都带 `com.apple.quarantine`：`Start.command`、主程序、`aria2c` 和每个 dylib 都会被单独检查。macOS 15 去掉了「右键 → 打开」的绕过办法；`aria2c` 由后台进程启动，被拦时用户可能看不到弹窗（待真机验证） | 发布流程 | 首次运行要放行好几次，aria2 可能直接启动失败 |
| P2 | 发行包里没有 `.app`，第一次只能用终端启动 | [release.yml](../.github/workflows/release.yml) | 门槛高 |
| P3 | 设置里生成的 `.app` 是 shell 脚本 `exec` 主程序，进程身份仍属于这个 bundle。再次双击时，LaunchServices 认为应用已经在运行，只会发 reopen 事件，不会启动新进程，于是「单实例时打开浏览器」的逻辑不会执行，双击没有反应（待真机验证）；另外这个 `.app` 没有图标 | [DesktopService.cs](../src/Aria2Fast.Web/Services/DesktopService.cs) `CreateShortcut` | 「再次双击打开界面」失效 |
| P4 | 开机自启时 macOS 也会打开浏览器（只排除了 Windows），但设置页写的是「登录后隐藏窗口运行」 | [DesktopService.cs](../src/Aria2Fast.Web/Services/DesktopService.cs) `Started`、[desktop-settings.js](../src/Aria2Fast.Web/wwwroot/js/desktop-settings.js) | 每次登录都弹浏览器，与文案不符 |
| P5 | 启动失败和「数据目录被占用」只在 Windows 上弹窗 | [Program.cs](../src/Aria2Fast.Web/Program.cs) 两处 `ShowErrorBox` | 通过 `.app` 或自启启动失败时，用户什么都看不到 |
| P6 | 数据目录默认在程序目录下，程序常被放在 `~/Downloads`。`~/Downloads`、`~/Documents`、`~/Desktop` 受 TCC 管控，launchd 启动这些位置的程序、访问其中文件时经常报 `Operation not permitted` | [Program.cs](../src/Aria2Fast.Web/Program.cs)、[StateStore.cs](../src/Aria2Fast.Web/Infrastructure/StateStore.cs) | 开机自启可能悄悄失败（待真机验证） |
| P7 | aria2 来自 `macos-15` 构建机上的 Homebrew，预编译包通常以 macOS 15 为最低版本；CI 只在 15 上运行过 `--version` | [bundle-macos.py](../scripts/bundle-macos.py) | macOS 14 及更早的系统很可能无法运行 aria2 |
| P8 | 没有菜单栏图标，后台运行时没有可见入口，退出只能进网页设置 | — | 不知道程序是否在运行，也不方便退出 |
| P9 | `Start.command` 写死打印 `http://localhost:8080`，自动换端口后地址就不对了 | [start-macos.command](../scripts/start-macos.command) | 小问题，容易误导 |
| P10 | 数据目录的默认值在三处各自计算：`Program.cs` 的启动锁、`Program.cs` 的 DataProtection、`StateStore` | 同上 | 改默认位置时容易漏改，导致不一致 |

## 实施方案

按「先小修、再改发布形态、再做原生集成、最后签名」的顺序分四个阶段。每个阶段都可以单独发布。

### Phase 0：小修与文档（不改发布结构）

改动小，可在 Windows 本机完成编码和单元测试。

1. **自启不弹浏览器（P4）**：`DesktopService.Started` 中，macOS 的 `--autostart` 也不打开浏览器，与 Windows 一致；设置页文案改成「登录后在后台运行，双击应用即可打开界面」。
2. **启动失败提示（P5）**：新增 `MacShell.ShowErrorDialog(title, message)`，通过 `/usr/bin/osascript -e 'display dialog ... buttons {"好"} with icon stop'` 显示（参数用 `ArgumentList` 传入，并转义 AppleScript 字符串）。`Program.cs` 中两处 `ShowErrorBox` 改为调用跨平台的 `DesktopDialogs.ShowError`。只在 `desktopMode` 下、且不是由终端启动时弹窗（终端里已能看到错误输出）。
3. **`Start.command`（P9）**：不再打印写死的地址，改为提示「启动后会自动打开浏览器；关闭此窗口将停止服务」。
4. **文档（P1、P6）**：README 与 DEPLOYMENT 补充：
   - 解压后先运行 `xattr -dr com.apple.quarantine <解压目录>`，一次去掉所有隔离标记；
   - 建议把程序目录放到 `~/Applications`，不要放在 `~/Downloads`、`~/Documents`、`~/Desktop`。
5. **在 CI 中确认最低系统版本（P7）**：`bundle-macos.py` 打包后读取 `aria2c` 及各 dylib 的 `LC_BUILD_VERSION minos`，写入 `bundle-manifest.json`，并打印到 Release 日志。确认实际下限后写进 README。
6. **集中计算路径（P10，为 Phase 1 做准备）**：新增 `Infrastructure/AppPaths.cs`，统一提供 `ContentRoot`、`DataDirectory`（默认值）和 `BundledAria2`，替换上面三处计算以及 `LocalAriaService` 中的 aria2 路径。这一步行为不变。

### Phase 1：以 `.app` + `.dmg` 发布（解决 P1、P2、P3、P6）

#### Bundle 结构

```
Aria2Fast Web.app/
  Contents/
    Info.plist
    MacOS/
      Aria2Fast.Web            ← 单文件主程序（CFBundleExecutable）
    Helpers/
      aria2/aria2c, *.dylib    ← bundle-macos.py 原样输出，@loader_path 无需改
      aria2/licenses/ …
    Resources/
      AppIcon.icns
      wwwroot/
      appsettings.json
      LICENSE.txt, THIRD-PARTY-NOTICES.md, README.md
```

- `Contents/MacOS` 里只放可执行代码，资源放在 `Resources`，这样 `codesign` 才能干净地封装整个 bundle（以后公证也要求这样）。
- `AppPaths` 检测到 `BaseDirectory` 形如 `*.app/Contents/MacOS/` 时：
  - `ContentRoot` = `../Resources`；
  - `BundledAria2` = `../Helpers/aria2/aria2c`；
  - 默认 `DataDirectory` = `~/Library/Application Support/Aria2Fast.Web`（bundle 内不可写，写入还会破坏签名；`ARIA2FAST_DATA_DIR` 仍然优先）。
  - 默认下载目录仍为 `数据目录/downloads`，具体见下方「待确认」第 5 条。
- 平铺的 tar.gz 布局（以及 Windows）行为不变。

#### 启动器 / 服务进程分离（解决 P3、P5）

由 LaunchServices 启动的进程会占用这个 bundle 的「运行中」身份，必须尽快退出，下次双击才会重新执行。因此主程序在 bundle 中运行、且没有 `--server` 参数时，进入**启动器模式**：

1. 用 `InstanceLock.ReadRunning` 检查实例：已有实例 → 打开浏览器，退出；
2. 否则以 `--server` 参数（并带上原有参数）启动自身，作为独立的后台子进程，stdout/stderr 写入 `数据目录/desktop.log`；
3. 等待最多约 20 秒，直到 `.instance.json` 出现（成功 → 退出）或子进程退出（失败 → 用 Phase 0 的对话框显示错误摘要和日志路径）。

服务进程照常运行现在的 `Program.cs` 逻辑，由它打开浏览器。LaunchAgent 直接以 `--server --autostart` 启动服务进程，不经过启动器。

> 风险：启动器退出后，子进程会被 launchd 接管，需要在真机上确认它不会随启动器一起被结束，TCC 授权提示里显示的也是「Aria2Fast Web」。

#### 设置页调整

- 在 bundle 中运行时，**隐藏**「创建桌面快捷方式」，改为提示「把 Aria2Fast Web 拖到『应用程序』或 Dock」。`DesktopService.Status()` 新增 `bundle` 字段，前端据此切换界面。tar.gz 布局保留现有的启动器 `.app`，但同样改用 `--server` 参数，以修复 P3。
- 数据目录说明里显示新位置。

#### 图标

`favicon.ico` 最大只有 256px，`logo.png` 是 317×416 且不是正方形，都不够做 Retina 下的 `icns`（需要 1024×1024）。需要补充一张 **1024×1024 的正方形图标源**（`assets/AppIcon.png`）。CI 中用 `sips` 生成各尺寸，再用 `iconutil -c icns` 打包。

#### 打包与签名（CI）

在 `release.yml` 的 macOS 任务中，平铺目录测试通过后新增以下步骤：

1. `scripts/bundle-macos-app.py`：组装上面的结构，并从模板生成 `Info.plist`：
   - `CFBundleIdentifier=com.aria2fast.web`、`CFBundleName`/`CFBundleDisplayName`；
   - `CFBundleShortVersionString`/`CFBundleVersion` 取 tag；
   - `CFBundleIconFile=AppIcon`、`LSUIElement=true`（没有 AppKit 事件循环时不能显示 Dock 图标，否则会被系统标记为「未响应」）；
   - `LSMinimumSystemVersion` 取 Phase 0 确认的实际下限。
2. 由内向外 ad-hoc 签名：Helpers 中的 dylib 与 `aria2c` → 主程序 → 整个 bundle；然后运行 `codesign --verify --deep --strict`。签名之后不能再修改 bundle 内任何文件，否则会提示「已损坏」。
3. `hdiutil create -format UDZO` 生成 `Aria2Fast.Web-osx-<arch>.dmg`，内含 `.app` 和指向 `/Applications` 的快捷方式。
4. 冒烟测试（新增 `tests/macos_app.py`）：
   - 直接运行 `Contents/MacOS/Aria2Fast.Web`（并设置 `ARIA2FAST_DATA_DIR`），验证启动器能拉起服务进程、页面可访问、aria2 从 Helpers 启动、再次运行能识别已有实例、启动器进程会退出；
   - 用 `open` 启动一次，验证 LaunchServices 路径可用；
   - 最后检查签名。

#### 预期首次运行体验（待真机验证）

用户打开 dmg，把应用拖进「应用程序」，第一次打开时被拦截，去「隐私与安全性」点一次「仍要打开」。整个 bundle 作为一个整体评估，内部的 aria2 与 dylib 不再需要单独放行。

#### 旧版数据迁移

旧 tar.gz 用户的数据在解压目录的 `data/` 下。新版不自动搜索旧数据，文档里说明两种做法：把旧 `data/` 的内容复制到 `~/Library/Application Support/Aria2Fast.Web`，或设置 `ARIA2FAST_DATA_DIR`。（macOS 版此前没有在真机上验证过，预计实际用户很少。）

### Phase 2：菜单栏图标（解决 P8）

在服务进程中通过 Objective-C 运行时的 P/Invoke（`objc_getClass`、`sel_registerName`、`objc_msgSend`）创建 `NSStatusItem`。菜单与 Windows 托盘对齐：打开界面、复制访问地址、打开下载/数据目录、开机自启开关、重启本地 Aria2、退出。

- AppKit 必须在主线程运行：macOS 桌面模式下，Web 主机移到后台线程运行，主线程运行 `NSApplication`（激活策略设为 `Accessory`）；Web 主机停止时调用 `[NSApp terminate:]`，从菜单退出时调用 `StopApplication`。
- 把 `WindowsTrayService` 中与平台无关的菜单逻辑（菜单项、执行动作）抽出来，两个平台共用。
- 开机自启可以考虑改用 `SMAppService`（macOS 13+），这样会以「Aria2Fast Web」的名字出现在「登录项」中。需要先确认 ad-hoc 签名下能否使用，不能用就保留 LaunchAgent。
- 风险：objc 互操作容易出错，又没法在本机调试，完全依赖真机反复验证，工作量明显大于前两个阶段。

### Phase 3：签名与公证（可选，取决于是否购买 Apple Developer）

1. Developer ID Application 证书与公证凭据放进 GitHub Secrets（`MACOS_CERT_P12`、`MACOS_CERT_PASSWORD`、`APPLE_TEAM_ID` 以及 notarytool 的 API Key）；没有配置 Secrets 时，CI 回退到 Phase 1 的 ad-hoc 签名。
2. 开启 Hardened Runtime。.NET 需要的 entitlements：`com.apple.security.cs.allow-jit`、`allow-unsigned-executable-memory`。为避免 `disable-library-validation`，`.app` 发布时关闭 `IncludeNativeLibrariesForSelfExtract`，让 .NET 原生库放在 `Contents/MacOS` 中，由我们的证书一起签名。
3. 运行 `notarytool submit --wait`，然后对 dmg 执行 `stapler staple`。
4. 完成后，用户双击即可运行，不会再看到安全提示；之后也可以考虑提供自建的 Homebrew tap cask。

## 真机验证清单

每个阶段发布前，至少在一台 Apple Silicon 设备上完成以下检查（如有条件，Intel 也做一遍）：

- [ ] 从浏览器下载 → 首次打开要放行几次、出现了哪些提示
- [ ] 本地 aria2 能正常启动，并完成真实下载
- [ ] 关闭浏览器后再次双击，能打开界面，且只有一个实例
- [ ] 开机自启：登录后在后台运行，不弹浏览器；关闭自启后不再启动
- [ ] 从设置页（Phase 2 起也包括菜单栏）退出后，aria2 会话已保存
- [ ] 升级：替换 `.app` 后数据保留
- [ ] 下载目录设在 `~/Downloads` 时，TCC 授权提示的名称正确，授权后能正常写入
- [ ] 开启系统防火墙时，监听 `0.0.0.0` 的提示是否正常
- [ ] 设置页一键下载的 ffmpeg 能运行（目前未验证）
- [ ] 用旧版本系统（如 macOS 14）启动，确认最低版本限制是否和预期一致

## 待确认

1. **是否有 Mac 真机？** 有哪些系统版本和芯片？Phase 1 之后的每一步都依赖真机验证，只靠 CI 只能覆盖「能启动」这一层。
2. **是否购买 Apple Developer（99 美元/年）？** 决定 Phase 3 是否实施；不购买时，首次运行必然会有一次手动放行。
3. **发布形态**：只提供 dmg，还是同时保留 tar.gz（给命令行或无头场景，比如把 Mac mini 当下载机）？建议两者都保留。
4. **最低支持的 macOS 版本**：如果 Phase 0 确认 aria2 要求 macOS 15，是接受这个限制，还是改为在 CI 中从源码编译 aria2 并指定 `MACOSX_DEPLOYMENT_TARGET` 来支持更旧的系统（打包时间会明显变长）？
5. **默认下载目录**：保持 `数据目录/downloads`（在 `~/Library` 里，用户不容易找到），还是改为 `~/Downloads/Aria2Fast`（更直观，但首次写入会触发 TCC 授权提示）？
6. **图标源文件**：需要一张 1024×1024 的正方形图标。
