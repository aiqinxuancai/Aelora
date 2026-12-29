# 实际测试记录

## 2026-12-29 侧栏版本信息与启动检查

| 场景 | 实测结果 |
| --- | --- |
| Windows 启动检查 | 使用临时目录和默认 GitHub 发行版接口启动开发版。一次实测中，服务在启动后 1.48 秒就绪，首次查询显示正在检查，2.80 秒时已取得发行版信息。未下载或安装更新 |
| 慢响应与重复检查 | 让本地测试接口暂缓响应，首页照常打开。检查期间同时发起手动检查，发行版接口只收到一次请求。响应后，侧栏、设置页和已打开的弹窗自动显示结果 |
| 侧栏布局 | Chromium 和 WebKit 检查浅色、深色、窄侧栏与低高度窗口。版本按钮高 30 像素，猫咪显示时下方留出 20 像素。长版本号截断后仍显示检查失败提示 |
| 回归 | Release 构建通过。140 项 .NET 测试、`python tests/integration.py`、`node tests/browser/smoke.cjs` 均通过。另验证关闭自动检查后仍能手动检查 |

## 2026-12-28 桌面局域网访问和滑动开关

| 环境 | 实际检查 |
| --- | --- |
| Windows 桌面实例 | `python tests/desktop_lan.py` 使用临时配置与随机密码。本机占用 8080 时，回环与网卡入口都使用 8081。退出并重新启动后仍可通过网卡地址登录，关闭后该地址停止接受连接，本机继续访问。通过局域网入口操作桌面开关和退出程序返回 403 |
| 地址冲突与配置优先级 | 单独占用网卡端口后，界面不列出绑定失败的地址。释放后刷新即可恢复。分别指定 `--urls` 和 `Kestrel:Endpoints` 时，已保存的开关不会覆盖指定监听地址 |
| Chromium 与 WebKit | 使用 Windows 实例执行登录、开启、复制入口可点击性、刷新、页面重载和关闭检查。在 320、390、540、760、761、801、865、960、1080、1440 像素宽的窗口检查设置页，覆盖长数据目录、资源搜索源的说明宽度、开关尺寸和减少动画偏好 |
| 浏览器自动化 | 自启使用模拟接口验证空格键操作。覆盖无密码提示、取消、失败回滚、复制地址、订阅正则过滤、自动检查、弹幕和多选文件。未改变实际自启设置 |
| 回归 | Release 构建通过，测试项目有 4 条 Windows 平台兼容性警告。140 项 .NET 测试、`python tests/desktop_startup.py`、`python tests/integration.py` 和 `node tests/browser/smoke.cjs` 通过 |

局域网连接从同一台电脑访问本机的私有网卡地址，未使用实体手机跨设备验证，也未在 macOS 真机验证。测试没有修改系统防火墙。

## 2026-12-28 媒体库横屏播放

| 环境 | 实际检查 |
| --- | --- |
| Chromium 与 WebKit 触屏视口 | 从 390 × 844 转到 844 × 390，再测 667 × 375。视频框覆盖整个网页，退出后完整显示，旋回竖屏恢复普通模式。分别用 VP8 WebM 和 H.264 MP4 播放本地测试视频，检查字幕、弹幕、控制栏隐藏与唤醒、选集和 8 秒倒计时连播 |
| Chromium 系统全屏 | 选集、自动播放下一集后，`document.fullscreenElement` 仍为同一播放器，视频节点保持连接。模拟请求被拒、视频专用全屏接口、剧集加载失败后重试，检查离开播放页时恢复导航 |
| FFmpeg 与 HLS | 用含两条 FLAC 音轨的 VP9 文件验证全屏暂停时切换音轨。核对 HLS 请求选中了第二条音轨，恢复位置误差小于 0.3 秒，保持暂停并可继续播放 |
| 构建和回归 | Release 构建通过，首次编译测试项目报告 4 条 Windows 平台兼容性警告。139 项 .NET 测试、`python tests/integration.py` 和 `node tests/browser/smoke.cjs` 均通过 |
| 播放器演示 | 桌面截图随原有 8 张截图生成。新增横屏图后，批量运行遇到 Bangumi 分集接口超时。用这次成功请求的 28 集分集资料和第 6 集官方剧照单独截取[横屏选集](../images/player-landscape.png)，检查剧集列表和画面互不遮挡 |

`tests/browser/player-screen.cjs` 随浏览器回归运行。双音轨测试在 `tests/browser/library-transcode.cjs` 中，需要 ffmpeg 和 ffprobe。WebKit 使用 Playwright 模拟视口，iPhone 系统播放器的调用通过接口模拟验证。未在实体 iPhone 上测试浏览器地址栏、刘海安全区和系统播放器界面。

## 2026-12-28 橙色主题、移动端下载列表与 README 截图

| 检查 | 结果 |
| --- | --- |
| Release 构建和核心测试 | 0 个警告，0 个错误。139 项测试通过 |
| 接口与播放 | `python tests/integration.py` 通过，覆盖订阅、媒体库、字幕、转封装、转码和 HLS 拖动 |
| 界面回归 | `node tests/browser/smoke.cjs` 通过，覆盖今日放送、搜索快捷键、订阅筛选、主题切换、批量选择与刷新后保留焦点 |
| 真实下载 | `node tests/browser/real.cjs` 在移动端提交本地 aria2 任务并取回 81,920 字节的测试文件。文件名和 SHA-256 校验通过 |
| README 截图 | `node tests/browser/readme-screenshots.cjs` 完成 8 张截图。蜜柑返回本季 93 部作品，媒体库请求了 11 部作品的 Bangumi 资料。[数据来源和复现步骤](../DEVELOPMENT.md#readme-截图) |

下载列表在 Playwright 的 Chromium 和 WebKit 下分别验证了 320、390、540、760、768、930、1024、1100、1440 像素宽度。检查标题始终单行，勾选区域、文件名和状态互不重叠，操作按钮留在列表内。WebKit 下把两行截断放到按钮内的文字元素上后，长文件名也能正确省略。测试使用浏览器模拟视口，未在实体手机上运行。

## 2026-12-21 结构整理：启动、媒体库、测试运行器与前端模板

- `Program.cs` 的服务注册、中间件和启动参数解析分别移到 `Hosting/AeloraServices.cs`、`AeloraPipeline.cs` 和 `LaunchArguments.cs`，注册顺序（含托管服务的启动顺序）与中间件行为不变。`LibraryService` 拆出 `LibraryScraper`（资料与 AI 刮削）、`LibraryArtwork`（海报与背景图）和 `LibraryViews`（页面视图），从 760 行减到约 320 行。原来返回匿名 `object` 的 33 处改为带类型的记录。
- 接口 JSON 结构用快照对照：包装 `tests/integration.py` 的 `api()`，记录每个接口响应的「路径:类型」与各层键顺序，分别在改动前（HEAD 的 worktree）和改动后各跑一次。改动前同一份代码两次运行 107 个接口完全一致；改动后 105 个一致，另 2 个（订阅列表与备份）只多出 `lastError` 为字符串的情况，原因是测试故意停用代理期间后台订阅检查恰好运行，记录了连接错误，键集合与顺序不变。
- 核心测试运行器改为失败后继续运行并汇总，有失败时退出码为 1，可按名称片段筛选；用临时改坏的测试确认失败被报告、其余 138 项照常运行。`integration.py` 按功能拆成夹具与三个检查模块，拆分前后除 `FEED_VERSION` 改为经 `integration_harness` 读取外，代码行完全一致；其他脚本仍从 `integration` 导入。
- 前端用 Prettier 3.10.3 格式化（关闭嵌入语言格式化：开启时会把 `html` 模板中的标记当作 HTML 重排，插入空白和 `<br />`，导致订阅预览无法显示）。HTML 字符串拼接用基于 AST 的工具改写为 `html` 模板：`esc(x)` 变为默认转义的 `${x}`，其余未转义的插值变为 `${raw(x)}`，在 11 个刁钻样例与 13×13 种输入（含 `null`、`undefined`、`NaN`、数组、自定义 `toString` 的对象）上共 1859 次比较输出逐字相同。之后逐一审查，把数字、计数、`bytes()`、`time()` 等纯文本和代码中的常量改回默认转义（125 处），未发现远程文字未经转义插入的情况。四个名为 `html` 的函数参数改名为 `markup`，否则会遮蔽模板标签。冒烟测试新增 `html-template.cjs`，在页面中验证转义、`raw()` 与空值行为。
- Release 构建无警告、无错误；139 项 .NET 测试通过。`tests/integration.py`（11 项）、`desktop_startup.py`、`test_bundle_macos.py`、`notifications.py` 与 `node tests/browser/smoke.cjs` 通过。用 `scripts/install-aria2.ps1` 安装官方 aria2 1.37.0 后，`integration.py --real-aria`、`local_tuning.py`、`real_downloads.py`、`mikan_fallback.py` 和 `tests/browser/real.cjs` 通过。本机没有 ffmpeg，转码相关部分跳过，README 截图脚本也因生成演示视频需要 ffmpeg 未运行。

## 2026-12-21 状态读取不再整份复制；AI 评析移出 state.json

- `StateStore.Read()` 原先每次序列化再反序列化整份状态，每个请求的鉴权、下载列表轮询（每次约 7 次）、活动页轮询、每 8 秒的完成检查都会调用。新增不复制的 `Query()`，`Read()` 改为从缓存的已保存 JSON 反序列化，读取不再等待写盘的锁；58 处只读访问改用 `Query()`。数据文件中的中文不再写成 `\uXXXX`。AI 评析与简介翻译（含调查来源正文）移到 `ai-cache.json`，启动时自动从 `state.json` 迁移，先复制再清空，两边都有时保留较新的评析。
- 用合成的重度数据（150 份评析、5000 条下载记录、60 个订阅各 150 条历史）测得：`state.json` 21.4 MB → 4.1 MB（另有 8.5 MB 的 `ai-cache.json`），一次 `Read()` 230 ms → 25 ms，一次 `Log()` 362 ms → 77 ms，鉴权读取密码从一次完整复制降到纳秒级。
- 下载列表请求 aria2 时用 `keys` 只取列表需要的字段（含集成测试检查的 `infoHash`），详情仍单独请求完整状态。
- 尝试过让 `HttpGateway` 共享连接池，已撤回：对响应后关闭连接却不声明 `Connection: close` 的服务器（如测试夹具的 HTTP/1.0 服务），.NET 会复用已失效的连接，GET 会自动重试，POST 不会；复现中 POST 失败 137/240，而 aria2 RPC 全是 POST。改为每次请求仍用独立连接，只把读取代理设置改为 `Query()`。
- 新增 3 项测试（迁移与较新评析优先、`Query()` 快照隔离及 `Update` 返回值不影响已保存状态、中文不转义且旧的转义文件可读）。当时 138 项 .NET 测试、模拟与真实 aria2 的集成测试、`real_downloads.py`、冒烟测试与 `real.cjs` 均通过。

## 2026-12-10 推送标题限定中文名；手机上的删除订阅与订阅预览

- AI 精简推送标题此前要求「没有中文名时使用原名，不要自行翻译」，因此「[Sakurato] Steel Ball Run: JoJo no Kimyou na Bouken [02]…」推送为罗马字标题。现在提示要求作品名为简体中文：名称、文件名或下载目录中有中文名时直接使用并转为简体，只有外文名时使用通行中文译名，确实不知道时才保留原名，不得逐词硬译或编造。请求中新增 `folder`，内容为下载目录的最后三级（兼容 Windows 路径），订阅目录名（如「飙马野郎 JOJO的奇妙冒险」）可直接提供中文名，更上层的路径不发送。AI 仍返回外文名时照常推送该精简标题，不判为失败，以免退回冗长原名并暂停 AI 2 分钟。
- 删除订阅 →「选择旧文件」在手机上文件名互相重叠：列表是限高 180px 的 grid，文件行设置了 `min-height:30px`，这使行的最小尺寸固定为 30px，不再按内容计算；文件较多、列表需要滚动时，行被压回 30px，换行的长文件名溢出到下一行。Chromium 与 WebKit 都能复现（4 个以上长文件名、390px 宽）。改为 `grid-auto-rows:max-content`，行高始终按内容计算；手机上文件大小移到文件名下方，文件名可用宽度从约 184px 增至 244px。
- 订阅匹配预览在 iPhone Safari 上只剩标题栏和一行路径：`.preview-body` 使用 `flex:1`（基准 0%），iOS Safari 在高度自适应的对话框中把它算成 0，只剩上下内边距 22px。用 `flex-basis:0` 模拟得到对话框高 79px、正文 22px，与截图一致；改为 `flex:1 1 auto`，内容较少时按内容高度显示，较多时仍在 88dvh 内滚动。本机的 Playwright WebKit（26.5）不会出现此问题，无法完全复现 iOS 上的表现。
- Release 构建无警告、无错误；135 项 .NET 测试通过，提示测试新增 `folder` 字段和中文名要求。`python tests/notifications.py` 通过，新增：Windows 订阅目录只发送最后三级。`node tests/browser/smoke.cjs` 通过（转码部分因本机无 ffmpeg 跳过）；新增 390px 下长文件名列表滚动时各行不溢出、不重叠，以及预览正文 `flex-basis` 为 `auto` 且未被压缩。两项检查分别在旧 CSS 下失败（溢出 4 行；`0%`）。识别效果使用模拟模型验证，未调用真实付费模型。

## 2026-12-10 网络代理只用于订阅与下载

- 「网络代理地址」只用于订阅、Mikan、资源站 / Torznab、种子预取和 Tracker 列表。以下请求改为直接连接，仍遵循系统代理与 `HTTP(S)_PROXY` 环境变量：所有 AI 模型请求（翻译、评析、订阅信息补全、媒体库刮削、文件整理、推送标题、连接测试）；AI 网络搜索（Keenable、Brave、Serper、SerpApi、Tavily，以及 DeepSeek 搜索与读取接口）；PushDeer / Bark 推送；检查更新、校验文件与安装包下载；ffmpeg 版本查询、校验与下载；Bangumi / TMDB 元数据、番剧详情的 TMDB 查询和媒体库海报。AI 模型请求经过代理的行为从首个版本起就存在。此前「检查更新失败」和「ffmpeg 下载停滞」会提示配置网络代理，现改为提示检查网络连接或系统代理；设置页与文档同步修改。
- 复现：将代理设为本机未监听的端口，修改前 AI 连接测试、两个推送测试、Bangumi 搜索都返回 502，检查更新报告无法连接，原因都是代理端口拒绝连接；同时订阅预览也失败，说明本机回环地址同样经过代理，测试有效。
- Release 构建无警告、无错误；135 项 .NET 测试通过。`python tests/integration.py` 新增：代理不可用时订阅预览仍失败，AI 测试（含指定接口）、PushDeer / Bark 测试、检查更新与 Bangumi 搜索均成功。全部通过（转码部分因本机无 ffmpeg 跳过）；`python tests/notifications.py` 通过。TMDB、各搜索服务与 ffmpeg 使用固定的公网地址，无法接入本地模拟服务，只做了代码检查。

## 2026-12-10 AI 精简推送标题

- 「通知推送」新增「AI 精简标题」开关（默认关闭）。开启后，下载完成时由当前使用的 AI 接口从种子名 / 文件名中提取作品名、季度和集数，PushDeer 与 Bark 推送「作品名 第2季 第05集」，不再推送完整发布名。季度、集数格式异常时只去掉这一部分，保留作品名；作品名缺失、过长或返回内容无法解析时按原名推送。每个任务只请求一次 AI，渠道重试时沿用同一标题；AI 失败或 30 秒无响应后，2 分钟内不再请求，并在活动日志中记录警告。
- Release 构建无警告、无错误；135 项 .NET 测试通过，新增标题解析与格式化（季度、合集、小数集、SP/OVA、异常字段、无效回答）和提示内容（中文不转义、批量任务附带其他视频文件、声明文件名不可信）。
- `python tests/notifications.py` 通过，新增：开关默认关闭且不请求 AI；两个测试按钮返回并推送 AI 标题；Bark 失败重试期间 AI 仅被请求一次、两个渠道标题一致；AI 返回 401 时测试按钮报告原因并按原名发送，自动推送按原名发送并记录警告。`python tests/integration.py` 通过（转码部分因本机无 ffmpeg 跳过）。
- `node tests/browser/smoke.cjs` 通过，无 JS 错误；`notifications.cjs` 新增开关保存、测试提示显示 AI 标题或失败原因。截图检查了桌面与 390px 手机下的设置分组（`artifacts/screenshots/push-ai-{1440,390}.png`）。识别效果使用模拟模型验证，未调用真实付费模型。

## 2026-12-03 macOS Intel 的 DMG 创建偶发占用

- 用户提供的发布日志显示应用签名已通过 `codesign --verify --deep --strict`，失败点为 `hdiutil create` 的 `Resource busy`，并非 `install_name_tool` 的签名失效提示或最低 macOS 版本。GitHub runner 官方仓库记录了同类偶发问题（`actions/runner-images#7522`）；日志未提供具体占用进程，不能确定是哪个后台服务。
- DMG 创建仅对明确的 `Resource busy` 最多尝试 4 次，分别等待 2 / 4 / 8 秒。每次使用独立的临时输出路径，失败的部分镜像不参与后续重试；成功后先 `hdiutil verify` 再进入原有签名、公证与最终发布流程。其他错误直接失败，打印磁盘镜像状态、剩余空间与工作目录文件占用，诊断失败不覆盖原始错误。
- `python tests/test_bundle_macos.py` 在 Windows 上 12 项通过、1 项真实 macOS 测试跳过。新增覆盖：首次成功不等待、部分镜像不复用、重试耗尽、磁盘空间等错误不重试、校验失败不发布、重试期间不重复应用公证和 DMG 签名，以及已有输出保护与诊断失败。两个 macOS CI runner 现在额外运行真实 DMG 创建与格式检查。
- `actionlint` 与 Python 语法检查通过；本机没有可用的 macOS 执行环境，尚未在真实 Intel runner 上复现或验证此次修改。远程工作流未触发，重跑旧 tag 的失败任务仍使用旧脚本，需包含修改的新提交触发验证。

## 2026-12-02 镜像发布与 macOS 检查解耦

- 将 `macos-bundle` 原样移至独立的 `ci-macos.yml`，继续在分支推送、PR 和 Release 调用时检查 Intel / Apple Silicon。`ci.yml` 保留原有 Linux 测试和 Docker 检查。
- Release 的 `image` 只依赖 Linux / Docker 的 `checks`；桌面 `binaries` 依赖 `checks` 和 `macos-checks`，最终 GitHub Release 仍等待安装包与镜像完成。因此 macOS 的排队或失败不再阻塞 GHCR 镜像构建与推送。
- `actionlint 1.7.12` 对三个工作流校验通过；结构检查确认所有原有检查任务、触发条件、权限和构建步骤保持一致，本地可复用工作流引用有效，依赖符合上述规则。未触发远程工作流，正在运行的 Release 使用其启动时的旧配置。

## 2026-12-02 订阅 AI 补全信息

- 用「AI 补全信息」按钮替换表单内的「AI 按作品分目录」开关。仅在 RSS 地址有效且当前模型的地址、模型名和 API Key 配置完整时可用；点击后读取订阅源标题及最多 24 条资源标题，填入作品目录名、季度、订阅名称，实时更新最终路径，用户核对后保存。旧订阅数据的自动分目录行为保留兼容，经过新表单保存后使用明确的作品名和季度。
- 按钮包含可用时的星光呼吸与扫光、识别中的旋转与跳点、成功后三个字段依次高亮和星光效果，支持系统减少动态效果偏好。请求期间禁止预览或保存，RSS / 手填信息改变或关闭弹窗后的旧结果不覆盖表单；失败及不完整响应保留原值。
- Release 构建无警告、无错误，129 项核心测试通过；新增 AI 结果校验和提示内容限长测试。`python tests/integration.py` 通过，使用本地模拟模型覆盖 Chat Completions、Responses、Claude、Gemini 的补全请求、目录名规范化、无模型时提前拒绝、信息不完整时拒绝以及补全过程不修改订阅。
- `node tests/browser/smoke.cjs` 通过，无 JS 错误；覆盖按钮可用条件、三项填充和路径联动、加载互斥、失败重试、手工修改与关窗重开后的响应保护、补全后保存确认、桌面与 390px 手机布局。截图在 `artifacts/screenshots/subscription-autofill-{1440,390,working}.png`。识别效果使用模拟模型验证，未调用用户付费模型。

## 2026-12-02 手动订阅目录确认

- 作品目录名留空时，保存预览读取 RSS 名称并建议有效的目录名；可以采用建议、保持留空或返回修改。最终路径由服务端复用实际下载的拼接逻辑生成，包含自定义 / 节点默认目录、AI 作品名占位和季度。确认后才保存，RSS 请求失败与取消均保留表单。
- `dotnet build -c Release` 通过，无警告、无错误；126 项核心测试通过，新增 RSS / Atom 只取订阅源自身标题的回归，避免把某集标题当作目录名。
- `python tests/integration.py` 通过，新增预览不写入订阅、自定义 Windows 路径、本机及远程默认目录、RPC 默认目录、手填目录名清理与非法值校验。
- `node tests/browser/smoke.cjs` 通过，无 JS 错误；新增 `subscription-directory.cjs` 覆盖使用建议、保持留空、返回 / Escape 不保存、手填目录名保留、AI 与季度路径、RSS 错误保留表单，以及桌面 / 390px 手机无横向溢出。截图在 `artifacts/screenshots/subscription-directory-{1440,390}.png`。

## 2026-12-02 macOS Intel 发布任务偶发失败

- 现象：v1.1.3 首次运行时，Intel 任务的 `tests/macos_app.py` 在服务已监听、实例已发布后，首个页面请求在 5 秒内没有响应；Apple Silicon 与 Windows 通过。该版本的 macOS 程序与已在同一 Intel 任务通过的 v1.1.2 相同，重新运行后全部通过，判断为慢速 Intel runner 上的冷启动超时（发布未启用 ReadyToRun，首个请求需 JIT 整条管道，同时打开 Safari、启动 aria2 与 Mikan 站点检测）。日志需要仓库管理员权限，未能看到异常类型。
- 处理：首个页面请求最多重试 60 秒（每次 10 秒），接口请求超时由 5 秒改为 15 秒；失败时输出每次请求的异常、端口的 `lsof` 与相关进程的 CPU 和状态。本机用首个请求耗时 12 秒的模拟服务验证了重试与记录。

## 2026-12-02 Docker 镜像显示「开发版」

- 原因：版本号默认值改为 `0.0.0-dev` 后，只有桌面发行包在发布时传入 tag；`Dockerfile` 的 `dotnet publish` 和 Release 的镜像构建都没有传入，正式镜像一律显示「开发版」，且开发版不会提示新版本。
- 修复：`Dockerfile` 新增 `APP_VERSION` 构建参数，Release 的两个镜像（含 ffmpeg 版）传入 tag；CI 的 Docker 任务以 `APP_VERSION=v9.9.9-ci` 构建，并断言 `/api/update` 返回该版本、`docker` 模式、非开发版。
- 本机没有 Docker：用与 `Dockerfile` 相同的参数执行 `dotnet publish`（框架依赖、`UseAppHost=false`、`InformationalVersion=v1.2.3`），以容器环境变量运行，`/api/update` 返回 `v1.2.3`、`docker`、非开发版；也验证了参数为空时 shell 不追加任何选项。镜像本身的构建与 CI 断言需推送后由 GitHub Actions 验证。

## 2026-12-02 端口顺延、版本与自动更新、设置页精简

- 端口：启动前检查回环地址上的占用（Windows 用独占绑定，其他系统用回环连接），再沿用绑定失败重试。实测本机 `GetActiveTcpListeners` 返回的监听列表不完整，未采用。
- `python tests/desktop_startup.py` 通过，新增「其他程序只监听 127.0.0.1 时顺延到下一端口」；改动前的同一场景在 Windows 上实测会直接绑定成功，localhost 访问到的是对方程序。
- `python tests/desktop_update.py`（新增）在 Windows 上通过：发布 v0.0.1 与 v0.0.2 两个自包含版本，本地模拟 GitHub Release，检查、下载、SHA256 校验、替换程序并重启到 v0.0.2，`data` 保留、备份目录清除、重启后记录「已更新到」。Release CI 的 Windows 任务会运行该测试。
- 125 项 .NET 测试通过（新增版本解析与比较、Release 与校验文件解析、各平台安装包选择、端口顺延、安装替换与失败恢复）；`python tests/integration.py` 通过（新增更新接口：非桌面部署只提示、拒绝下载与安装）；`node tests/browser/smoke.cjs` 通过（新增 `update.cjs`：侧栏版本、设置行、Docker 与无法自更新的提示、手动检查、下载进度、就绪后安装并在新实例上自动刷新），无 JS 错误。另截图检查了侧栏、设置页（浅色、深色、390px 手机）与更新弹窗各状态。
- 未验证：macOS 上的自动更新（挂载 DMG、替换「应用程序」中的应用、登录项启动时安装程序脱离进程组）、真实 GitHub 接口与大文件经代理下载、带凭据的签名版本自更新。

## 2026-12-02 macOS 审查修复

- 修复：启动器等待超时后不再结束仍在启动的后台服务；DMG / 临时迁移路径下拒绝开启自启，登录项目标缺失时显示为未开启；菜单栏或托盘「重启 Aria2」与退出并发时先完成会话保存（各平台统一加锁）；退出过程中忽略菜单操作；启动器打开已有实例失败时不再报启动失败，刚启动 2 秒内不重复打开浏览器；`desktop.log` 超过 10 MB 时轮转（含登录项启动）；菜单栏成功操作显示系统通知；非 `x.y.z` 的 tag 不再导致整个 Release 失败；公证时先给应用附加公证票据再打包 DMG；`bundle-manifest.json` 恢复记录依赖来源路径。
- Windows 上通过：Release 构建无警告，121 项 .NET 测试（新增自启目标解析、临时位置判断、日志轮转），4 项打包单测（新增 tag 版本解析、manifest 来源），`python tests/integration.py`，`python tests/desktop_startup.py`。
- 未运行：本轮修改后的 `tests/macos_app.py`、macOS 上的启动器超时与子进程自行报错路径、登录项日志轮转（`dup2` 切换标准输出）、系统通知显示，以及带凭据的应用 + DMG 两次公证流程，需要在 Mac 和 Release CI 上验证。

## 2026-12-02 macOS DMG 与桌面启动

- Apple Silicon macOS 27.2 上构建 ad-hoc 签名的 arm64 DMG。该机的 Homebrew aria2 及依赖的 Mach-O 下限为 macOS 27.0，CI 会按架构重新测量。
- `python3 tests/macos_app.py <app> <dmg>` 通过。验证镜像挂载、应用签名、启动器退出后后台留存、并发启动只有一个实例、普通 LaunchServices 二次打开、菜单栏就绪、内置 aria2 实际下载、静默自启、在隔离的用户目录注册与移除 LaunchAgent、退出保存会话，以及替换应用后恢复暂停任务。
- 用独立测试登录项通过 `launchctl bootstrap` 在实际 GUI 会话中验证静默启动、菜单栏以及移除后清理运行记录。Rosetta 下通过 x64 自包含应用启动、菜单栏、再次打开与退出。
- Windows x64 自包含 GUI 产物交叉构建通过，容器环境标志下桌面集成禁用。Release 构建、118 项 .NET 测试、3 项打包单测、平铺版端口重试、真实 aria2 集成和下载会话测试均通过。
- macOS arm64 设置页触发 ffmpeg 一键下载后，实际安装的 ffmpeg 与 ffprobe 9.1 均可运行。浏览器桌面设置专项在 Windows 模拟、macOS DMG、旧平铺版和无桌面模式通过。浏览器全量在 390px 设置页报横向溢出，使用同一环境在修改前的提交复现。
- 待验收：实际注销再登录、浏览器下载后的首次安全放行、TCC 与防火墙交互、Intel 真机、最低系统版本实机、Docker 镜像和凭据驱动的正式公证。当前 ad-hoc 应用已通过本地代码签名校验，Gatekeeper 评估要求用户放行。

## 2026-12-01 自动下载 ffmpeg、资源搜索来源标签位置

- 设置页「转码」新增「下载 ffmpeg」：Windows 用 gyan.dev release essentials（ffmpeg.org 链接的版本），优先从 gyan 的 GitHub 发布下载，失败时改从 gyan.dev；Linux / macOS（x64、arm64）用 ffmpeg.martin-riedl.de 的静态构建。都按公布的 SHA256 校验后保存到数据目录的 `ffmpeg` 文件夹；未填写「ffmpeg 位置」时优先使用。资源搜索的来源标签从标题前移到第二行开头，标题左对齐。
- 113 项核心测试通过（新增 5 项）：从 GitHub 发布中选出 essentials zip 及其摘要（没有摘要、非 HTTPS、同名的 .7z / .sha256 都不选）、各系统与处理器对应的下载地址（Windows on Arm 用 x64，32 位 ARM / x86 / 其他系统不提供）、两种校验文件格式、只从压缩包顶层或 bin 文件夹取程序（文档目录里的同名文件、`../` 路径都不会被取用）、查找顺序（设置的位置 → 下载的版本 → 程序目录 → PATH）。
- `python tests/integration.py` 通过：`/api/library/ffmpeg` 返回本机可下载的版本、来源和保存位置，下载状态为空闲；测试中不实际下载。
- `node tests/browser/smoke.cjs` 通过：搜索结果所有标题左边缘一致、标题内不再有来源标签；设置页下载按钮显示本机对应的版本与来源。另截图检查了搜索结果与转码设置。
- 下载来源的核实：gyan.dev 的稳定地址重定向到 `ffmpeg-9.1-essentials_build.zip`（119 MB，旁边有 `.sha256`），压缩包内为 `…/bin/ffmpeg.exe`、`ffprobe.exe`（只读取压缩包末尾的目录确认）；martin-riedl 的 Linux / macOS 地址都返回 9.1 的 zip（约 30 MB）且实际文件旁有 `.sha256`；下载 macOS arm64 的 ffprobe 核对：校验值一致、为带代码签名的 arm64 程序、权限 755。
- Windows 实测（本机、未设代理）：直接从 gyan.dev 下载只有约 24 KB/s（119 MB 需约 1.5 小时，两次尝试都没等到完成），同一文件从 gyan 的 GitHub 发布约 1.1 MB/s，于是改为优先 GitHub。改后端到端：14 秒下载 119 MB，按 GitHub 摘要校验通过，安装 `ffmpeg.exe` / `ffprobe.exe` 到数据目录，检测到 9.1（可用 libx264、h264_nvenc、h264_qsv、h264_vaapi、h264_amf），libx264 测试编码 0.23 秒；下载进行中再次点击不会重复下载。martin-riedl 实测约 360 KB/s。
- 未验证：Linux 与 macOS 上实际下载后运行（只核实了来源、格式、校验与签名）；GitHub 不可用时改从 gyan.dev 的切换（gyan.dev 的地址、重定向和 `.sha256` 已单独核实）。

## 2026-12-01 Mikan 站点只在后台检测

- 站点检测改为只在后台进行：服务启动时（作为第一个后台服务，先于订阅检查与媒体库扫描）、保存了不同的站点或网络代理时、在设置页点「重新检测」时。请求不再触发检测，连接失败也不再重新检测并重试；检测进行中时请求等待其结果。
- 108 项核心测试通过（新增 1 项）：检测之前请求直接使用列表第一个站点，且不会启动检测。
- `python tests/integration.py` 通过：统计模拟站点首页（检测时请求）的次数，日历、详情、搜索、海报、RSS 预览都不增加；只改订阅间隔不重新检测；改站点列表恰好在后台检测一次；「重新检测」再检测一次。
- 直接启动发布版（默认设置、不发任何请求）：服务 1.1 秒后可访问，1.4 秒时读取站点状态，两个默认站点已检测完毕（959 ms、1102 ms），说明检测由启动触发而非请求触发。

## 2026-12-01 Mikan 站点列表、订阅海报、自动命名与删除文件

- 107 项核心测试通过（新增 5 项）：旧版主站 + 备用站点迁移为列表且不再写回、站点列表校验（只接受协议和域名、去重、上限）、Mikan 链接识别与换站、海报路径过滤与代理地址、订阅自动命名（Mikan 作品与字幕组、搜索关键词、RSS 标题、域名）。Release 构建无警告。
- `python tests/integration.py` 通过：不可访问的第一个站点被跳过；用 `mikanani.me` 保存的 RSS 从选中的站点读取；海报经服务端获取、带浏览器缓存头，SVG 与越界路径被拒绝；订阅海报、自动命名、远程节点订阅删除。
- `python tests/integration.py --real-aria` 通过：真实 aria2 下载后删除订阅及文件，只删除该订阅的文件，同一目录中另一订阅的文件保留，任务从下载列表移除；不勾选时文件保留。
- `python tests/mikan_fallback.py`（真实 aria2）10 项通过：种子按列表依次尝试，单站点不回退，重复站点只请求一次，旧失败任务重试。
- `node tests/browser/smoke.cjs` 通过（新增 `subscription-manage.cjs`）：订阅卡片海报与加载失败时移除、名称留空自动生成、删除确认窗口（取消、远程节点提示、本机无文件时选项禁用）、Mikan 站点列表与检测结果、浮动保存栏与未保存提示、手机上保存栏位于底部导航之上；无 JS 错误。另截图检查了桌面与 390px 手机布局。
- `python tests/live_mikan.py` 对真实 mikanime.tv 通过：站点检测 913 ms，真实海报（43 KB）经服务端获取，用 mikanani.me 地址保存的字幕组 RSS 从 mikanime.tv 读取，条目数一致。另手动检查站点列表 `mikanani.me, mikanime.tv`：两者都可访问时选用 mikanani.me；详情页 404 的「葬送的芙莉莲」第一季海报来自搜索结果。第一次运行时日历请求在 40 秒后超时，随后单独计时为 0.9 秒，重跑通过，判断为当时网络波动。
- 截图时发现启动时的默认站点检测比随后修改设置触发的检测晚完成，覆盖了设置页显示的结果；已改为只记录最新一次检测，并在浏览器测试中断言显示的站点与保存的列表一致。
- 未验证：代理较慢或站点被墙时首次请求最多等待约 10 秒检测；Windows 上 aria2 正在写入大文件时停止任务后立即删除的情况（删除会重试约 2 秒，仍失败的文件会在提示与活动记录中列出）。

## 2026-12-01 资源搜索加入 Mikan 番剧与资源

- `dotnet build -c Release` 无警告、无错误；102 项核心测试通过（新增 2 项，修改 2 项）。覆盖：Mikan 搜索页番剧列表解析（实体、海报、去重、列表外链接）、Mikan RSS 中 `<torrent><pubDate>` 按北京时间解析且不覆盖标准 `pubDate`、Mikan 搜索源地址与开关顺序、旧配置默认启用 Mikan。
- `python tests/integration.py` 通过：模拟 Mikan 搜索页与搜索 RSS；番剧搜索只读到资源表格之前（表格后的条目不会出现）；空关键词返回 400；详情页 404 的作品回退为「全部字幕组」番剧 RSS。
- `node tests/browser/smoke.cjs` 通过：搜索结果上方显示番剧海报与更新角标，点开与番剧日历相同的详情窗口（字幕组、订阅、AI 评析、跨源搜索）；Mikan 资源按发布时间排在最前；Mikan 搜索转订阅；设置页 Mikan 开关；无 JS 错误。另截图检查了桌面和 390px 手机布局。
- `python tests/live_mikan.py`（新增搜索检查）对真实 mikanime.tv 通过：日历作品出现在按名搜索的番剧中，Mikan 搜索资源 55 条均有发布时间。另手动检查「葬送」：返回两部番剧；第一季（3141）详情页在 Mikan 上返回 404，回退后的番剧 RSS 有 772 条。
- 由于本机 `bin/Release` 被残留的测试进程占用，集成与浏览器测试使用 `TEST_PUBLISH_DIR` 指向的 Debug 发布版运行。
- 未验证：Mikan 搜索页在代理较慢时的耗时（Mikan 生成完整页面后才开始返回，提前停止读取只节省传输与解析）。

## 2026-11-26 媒体库首页改版与 README 截图更新

- 只改了前端、测试与文档，后端代码未变动，本次未重新运行核心测试与 `tests/integration.py`。
- `node tests/browser/smoke.cjs`（带与不带 ffmpeg 各一次）通过，无 JS 错误。新增与改写的检查：首页只显示「我的媒体」与「最近添加的番剧」两栏（没有观看记录时不出现继续观看 / 接下来），番剧入口显示作品数；首页搜索无结果时的提示；从「全部作品」进入作品页后返回链接回到该列表；看过第 1 集后首页「接下来」出现第 2 集；点「电影」入口进入电影列表，分类切换显示当前类别；栏目标题进入对应类别，再切换到「全部」；390px 手机上首页没有横向溢出。
- 调试中发现：电影目录扫描会让番剧重新获取资料，短时间内显示文件夹名，测试改为按名称前缀匹配并核对作品数；分类切换最初用了 `<nav>` 元素，被侧边栏的全局 `nav a` 样式影响（选中项出现描边），已改为普通容器。
- `node tests/browser/readme-screenshots.cjs` 重新生成全部 README 截图，新增媒体库首页、作品详情与播放器三张，手机拼图换成下载、媒体库首页与番剧日历。逐张查看了桌面深浅色、作品列表、无背景图与无海报时的继续观看卡片（测试截图 `library-wall.png`）。播放器截图的视频用 ffmpeg 8.1 生成。
- 未验证：Safari / iOS 上横向滚动栏目的回弹与吸附效果；作品很多（数百部）时首页的渲染速度。

## 2026-11-26 AI 刮削增强（DeepSeek、识图）与 NFO 写入

- `dotnet build -c Release` 通过，无警告、无错误；99 项核心测试通过（新增 6 项）。覆盖：DeepSeek 搜索与 Fetch 的请求格式（Bearer Key、沿用 DeepSeek AI 接口的 Key、检索词截到 128 字、`summary` 作为正文、Markdown 中的图片）；直接读取网页时提取 og:image 与 img（含懒加载、相对地址，排除 data:）；四种 AI 协议的图片输入格式，无图片时请求体不变；agent 查看图片（只能看工具结果中出现过的图片、图片随下一轮发送、笔记保留、无识图模型时不提供该工具）与结论中的类型、背景图、每集信息校验；Bangumi 标签与制作公司、分集简介，TMDB 类型、制作公司与背景图；NFO 写入（作品文件夹的 tvshow.nfo、海报、背景图与季海报，季文件夹的 season.nfo，每集 NFO 的标题、季、集、日期、简介与 XML 转义，跳过小数集数，电影文件夹与散落电影，资料更新后重写，不覆盖没有标记的 NFO 与已有图片）。
- `python tests/integration.py` 通过：第一阶段经 Mikan 匹配的作品在下载目录中写出 tvshow.nfo（含 Bangumi ID、简介）、PNG 海报与季海报、season.nfo，以及带分集标题和日期的每集 NFO；AI 刮削匹配的剧集写出 tvshow.nfo 与每集 NFO，AI 整理的电影写出 movie.nfo；网页读取方式设置校验。带 ffmpeg 的转码测试、`--real-aria`、`notifications.py` 同样通过。
- `node tests/browser/smoke.cjs`（带与不带 ffmpeg）发现新增的较长下拉选项让 390px 手机上的设置页横向溢出，已让表单列可收缩并限制下拉框宽度，修复后通过，无 JS 错误。
- 未验证：没有 DeepSeek Key，未真实调用 DeepSeek 搜索与 Fetch；没有使用真实的识图模型；未在真实 Jellyfin / Emby / Kodi 中导入生成的 NFO（格式按 Kodi NFO 规范编写）。

## 2026-11-26 媒体库分类、AI 刮削与 Keenable 搜索

- `dotnet build -c Release` 通过，无警告、无错误；93 项核心测试通过（新增 7 项）。覆盖：电影名与年份解析（含片名中带年份数字的情况）；媒体目录解析（下载目录内的相对路径、外部目录的 `@ID` 路径、嵌套目录排除、越界路径拒绝、已删除文件返回 404 而非符号链接错误、设置校验与 ID 生成）；按目录分类扫描（番剧根目录跳过 tvshows / movies、剧集季度与集数、电影文件夹的分段与花絮、散落电影按片名与年份区分、外部目录暂时缺失时保留）；TMDB 电影与单季解析、Bangumi 条目类型；AI 刮削 agent（只接受查到过的条目 ID、拒绝未出现过的网址、无效 JSON 与不可用工具、步数用尽、无法确定）；Keenable 免费接口与带 Key 接口的请求格式、`snippet` 取代空的 `description`、五个搜索服务的回退顺序与关闭搜索。
- `python tests/integration.py` 通过：默认三个媒体目录、重复目录与非法类别被拒绝、添加下载目录之外的电影目录；剧集与电影的分类、季度与年份；外部目录的视频可以分段读取；未配置 AI 时拒绝刮削；模拟 AI 按文件夹分别走通「搜索 Bangumi 后确认条目」「整理网页资料」「无法确定」三种结论，以及常规匹配失败后的自动刮削（原因写入作品错误信息，重新扫描后结果保留）；搜索服务设置校验。带 ffmpeg 的转码测试、`--real-aria`、`notifications.py` 同样通过。
- `node tests/browser/smoke.cjs`（带与不带 ffmpeg 各一次）通过：设置页默认三个媒体目录、添加目录保存后刷新仍在并获得 ID、删除目录、默认搜索服务为 Keenable；默认电影目录中的电影出现在「电影」分页，卡片显示年份，详情页为「视频文件」且没有「集数」按钮，播放页标题为电影名。无 JS 错误。
- 一次性联网检查（未加入测试集）：Keenable 免费接口（只带应用名请求头）返回结果，`description` 为空、正文在 `snippet` 中，与实现一致。
- 海报锯齿：对比同一张 Bangumi 封面的 800px 与 400px 版本在 176px 宽卡片上的渲染并放大检查，圆角边缘的抗锯齿正常，锯齿来自大幅缩小；改用 400px 版本并去掉悬停放大后更平滑。
- 未验证：真实 AI 模型的刮削效果（测试使用脚本化的模拟模型），真实 TMDB（没有测试用的 Key），Keenable 带 Key 接口与频率限制。

## 2026-11-26 媒体库第三阶段（ffmpeg 转封装 / 转码）

- 测试用的 ffmpeg 为 FFmpeg-Builds 发布的 Windows 版 8.1（`ffmpeg-n8.1-latest-win64-gpl`），放在临时目录，通过 `TEST_FFMPEG` 指定，未安装到系统。没有 ffmpeg 时相关测试会跳过；CI 会先安装发行版的 ffmpeg。
- `dotnet build -c Release` 通过，无警告、无错误；86 项核心测试通过（新增 6 项）。覆盖：ffprobe 结果解析（跳过封面图、HEVC Main 10 位深、多音轨、ASS / SRT / PGS 字幕分类与字体附件）；H.264、HEVC、AV1、VP9 与音频的 RFC 6381 编码名；关键帧解析与分段边界（转封装每个 GOP 一段、转码每 4 秒一段）；HLS 播放列表；转封装、转码、从中间开始、烧录 ASS / 图形字幕、去隔行、VAAPI / NVENC / QSV 的 ffmpeg 参数；ffmpeg 查找顺序；转码设置校验。
- `python tests/integration.py`（带 ffmpeg）通过：用 ffmpeg 生成 H.264 + AAC + 内封 ASS + 字体、HEVC 10bit + FLAC、VP9 + FLAC 三个测试视频；检测与测试编码器、媒体信息、内封 ASS 转 WebVTT（顶部对齐与换行）；转封装会话直接请求第 4 段时从该处重启 ffmpeg，读取分段内的 `tfdt` 确认时间戳为 8.0 秒，与播放列表一致，第 0 段为 0 秒；HEVC 10bit 转码为 480p 的 H.264，直接请求中间分段的时间戳同样正确；HEVC 转封装使用 Safari 需要的 hvc1；烧录内封 ASS；非法参数、结束会话后 404、关闭转码后不可用。
- GitHub Actions（Ubuntu 自带的 ffmpeg 6.1）发现：较旧的 ffmpeg 生成测试视频时，会按 AAC 编码延迟把整个文件的时间轴后移约 20 毫秒（字幕和画面同时后移，播放仍同步），使写死精确时间的断言失败。已改为允许这一偏移，并按实际时长计算转码分段数。修改后用 8.1 复测通过；本机未能运行 6.1 复现，以 CI 结果为准。
- 开发中发现并修正：ffmpeg 的 HLS 封装默认让每个任务的分段时间戳从 0 开始，拖动后重启的分段会错位，加上 `movflags=+frag_discont` 后保留原时间轴；转封装的输出端定位会平移时间戳，用 `-output_ts_offset` 补回；AAC 编码延迟让音频起点为负，写入分段后变成极大的值，改用 `make_non_negative`。
- `node tests/browser/smoke.cjs`（带 ffmpeg，Playwright 自带的 Chromium）通过：VP9 / FLAC 的 MKV 自动选择直接播放；切换为转封装后 hls.js 以 MediaSource 播放，拖动到 8.5 秒后继续播放；离开时结束服务端会话；H.264 视频的字幕菜单列出内封 ASS 与烧录选项，浏览器无法解码 H.264 时不提供转封装。无 JS 错误。之后又连续运行了 14 次，全部通过；开发过程中出现过一次断言失败，没有保存完整日志，之后再未复现，原因未查明。
- 一次性检查（未加入测试集）：用本机安装的 Chrome（支持 H.264 和 HEVC 硬解）打开同一批视频：HEVC 10bit 与 H.264 自动直接播放；手动转码为 480p 后拖动到 9 秒继续播放（854×480）；内封 ASS 作为字幕轨显示；烧录字幕后拖动到 5 秒，字幕在画面顶部、与时间轴同步。
- 无 ffmpeg 时的 `integration.py`、`smoke.cjs`，以及 `integration.py --real-aria` 通过，P2 前的播放行为不变。
- 未验证：Docker 镜像构建（本机没有 Docker，`WITH_FFMPEG` 构建参数只检查了 shell 语法和分支）、显卡直通与硬件编码器（NVENC / QSV / VAAPI / VideoToolbox / AMF 只验证了参数生成）、Safari / iOS 的原生 HLS、真实字幕组发布的大文件（数 GB 的 MKV 提取内封字幕与关键帧需要读完整个文件）、同时转码上限与闲置回收（依赖时间，未写自动测试）。

## 2026-11-26 媒体库第二阶段（海报墙与播放）

- `dotnet build -c Release` 通过，无警告、无错误；80 项核心测试通过（新增 9 项）。覆盖：字幕组语言标记（简繁、双语、粘连写法如 `jpsc`、中文标记）；字幕查找（同名、`Subs` 文件夹、不同命名时按作品与集数匹配、排除其他集）；SRT / ASS 转 WebVTT（标签过滤与转义、`\N` 换行、顶部对齐、跳过注释、绘图与倒序时间行）；UTF-8 BOM、UTF-16 与 GBK 解码；继续观看的选集规则；集数修正跨扫描保留、文件消失后清除；进度的 90% 看完规则、重看不改变已看、标为未看；签名链接被篡改、换密钥、改密码和文件删除后失效；推送播放链接；下载目录缺失或为空时保留索引。
- `python tests/integration.py` 通过：视频 Range 请求（206、`Content-Range`、MKV 类型）、播放页数据、字幕转 WebVTT、不存在的视频与字幕返回 404、进度校验与继续观看、整部 / 单集标记、签名链接免登录访问（Range 与 HEAD）、篡改链接与未登录访问 API 被拒绝、M3U 链接、Bangumi 搜索、未配置 AI 时拒绝识别、模拟 AI 识别（含代码块包裹的 JSON 和多余条目）、识别结果跨扫描保留、手动修改与非法值、恢复自动识别、访问地址校验。
- `python tests/integration.py --real-aria` 通过：真实 aria2 下载完成一个本地 `.mkv` 后，Bark 推送带有正确的播放页链接。
- `node tests/browser/smoke.cjs` 通过：用 Playwright 自带 ffmpeg 录制几秒的 WebM 作为测试视频；海报墙搜索与筛选、作品页分集标题与资料来源、修正匹配的 Bangumi 搜索、点击后自动播放、默认简体字幕与 ASS 换行 / 顶部对齐、字幕选择记忆、快捷键与暂停时保存进度、下载 M3U 并免登录读取视频、播完显示下一集并自动标记已看、继续观看、单集标记、无法解码的文件提示外部播放器、未知视频提示；390px 手机媒体库页无横向溢出；无 JS 错误。另截图检查了深色模式下的海报墙、作品页、播放页，以及手机布局。
- 一次性检查（未加入测试集）：32 秒视频从 0:15 继续播放、「从头播放」、离开页面时保存进度。
- `notifications.py`、`real_downloads.py`、`local_tuning.py`、`mikan_fallback.py` 通过。
- 未在真实浏览器中验证 HEVC / H.265、10bit、FLAC 等格式的实际表现（测试环境的 Chromium 不含专有解码器），也未在真机上验证 PotPlayer、IINA、Infuse、VLC、MX Player、nPlayer 的唤起；外部播放器通过签名链接读取视频的部分已测试。

## 2026-11-26 媒体库第一阶段（数据打通）

- `dotnet build -c Release` 通过，无警告、无错误；71 项核心测试通过（新增 10 项）。覆盖：21 种发布命名的作品名、季度、集数与特别篇 / 花絮识别；季度与特典文件夹；订阅目录、季度文件夹、合集文件夹与散落文件分组；重新扫描时保留资料和首次入库时间；订阅身份变化时重置自动匹配但保留手动匹配；订阅目录认领规则；Bangumi 条目、分集与搜索解析，续作与无关结果的挑选；海报文件头校验；扫描跳过下载中、隐藏和 NAS 系统目录；索引损坏时另存并重建；下载完成时沿磁力父任务记录订阅来源。
- `python tests/integration.py` 通过：模拟的 Mikan 页面与 Bangumi API 覆盖订阅目录经 Mikan 链接匹配、分集标题、回写订阅 `bgmId`、搜索兜底、拒收 SVG 海报、海报缓存头、手动匹配与失败、不存在作品和非法 ID 返回 404、设置校验、关闭后拒绝扫描、所有 Bangumi 请求带项目 User-Agent。
- `node tests/browser/smoke.cjs` 通过：番剧页订阅时保存 Mikan ID；设置页媒体库分区的保存、立即扫描、状态显示与刷新后恢复；无 JS 错误。另截图检查了桌面和 390px 手机布局。
- `integration.py --real-aria`、`real_downloads.py`（含真实任务完成后的后台监控）、`notifications.py`、`local_tuning.py`、`mikan_fallback.py` 通过。
- 一次性只读联网检查（未加入测试集）：用真实 Mikan 与 Bangumi、按真实发布命名的空文件，5 部作品全部匹配正确，包括 Mikan 链接、罗马字名搜索、繁体名第二季、合集文件夹第二季；海报为 140–170 KB 的 JPEG。该检查发现繁体第二季曾被匹配到第一季，已修正并补充单元测试。
- 未在真实 NAS（Synology / 群晖目录结构）或大量文件（数千集）的目录上测试扫描耗时。

## 2026-11-25 多下载源搜索与通用种子预取

- `dotnet build -c Release` 通过，无警告、无错误；61 项核心测试通过（新增 15 项），覆盖 Nyaa / DMHY / ACG.RIP / Torznab / Kisssub 解析、大小换算、旧订阅去重键不变、Torznab 错误文档、API Key 注入与隐藏、搜索地址与镜像路径、预取匹配规则和配置校验。
- `python tests/integration.py` 通过：多源并行搜索与单源失败隔离（模拟 503 人机验证）、分类透传与非法分类拒绝、Torznab 能力测试与错误 Key、订阅地址不含 API Key 但预览和检查可用、下载链接 302 跳转磁力链、合法种子 / 跳转链 / HTML 错误页 / 无法连接时交由节点 / 关闭开关、备份不含 API Key。
- `python tests/mikan_fallback.py`（真实 aria2）全部通过，Mikan 主备站点切换与旧失败任务重试行为不变；`integration.py --real-aria`、`local_tuning.py`、`notifications.py`、`real_downloads.py` 通过。
- `node tests/browser/smoke.cjs` 通过：日历 / 搜索切换、结果合并与来源标记、未知大小显示「—」、一键订阅与下载、详情页跨源搜索、设置保存与 Torznab 测试、390px 手机无横向溢出，无 JS 错误。
- 未连接真实 ACG.RIP、Nyaa、动漫花园、末日动漫或 Prowlarr / Jackett；各站真实 RSS 结构以调研为准，站点改版后可能需要调整。

## 2026-10-13 Bark 与独立通知开关

- `dotnet build -c Release` 通过，无警告、无错误；46 项核心测试通过。
- `python tests/notifications.py` 使用本地模拟接口验证两种推送的请求格式、Bark 服务地址自动补全（有无末尾斜杠及完整 `/push` 地址）、缺少 Key、服务端错误、非法 Bark 地址、四种开关组合，以及失败渠道重试时成功渠道不重复发送。
- `python tests/integration.py` 与 `node tests/browser/smoke.cjs` 通过；浏览器覆盖两个测试按钮、开关独立保存与刷新恢复、桌面及手机布局，无 JS 错误。
- 未使用真实 PushDeer / Bark 设备凭据验证手机收件。

## 2026-10-05 弹窗与番剧卡片回归

- 下载与订阅弹窗共用目录选择器，空值显示当前节点默认路径；未配置远程默认目录时查询真实 RPC 的 dir。历史保存在当前浏览器，按节点分别保留最近 20 个成功使用的自定义目录。
- 订阅最终目录按「基础目录 / 作品目录 / AI 识别名 / Season N」顺序实时展示；AI 尚未识别时展示占位说明，作品目录采用与服务端一致的非法字符处理。
- 订阅预览使用独立模态窗口；返回、关闭或 Escape 后原表单保持不变；预览匹配同时应用包含与排除规则。
- 卡片封面固定比例、顶部对齐，标题固定两行并省略，移除标题下说明。可见卡片按需加载标记，服务端限制四路并发并缓存十分钟。
- Hot 按原桌面阈值：5–6 个字幕组为粉色，7–100 个为紫色；更新数为最近 24 小时有首条发布的字幕组数；最新集数为各字幕组首条发布解析所得集数的最大值。复用原项目集数提取工具，不把首页资源数量当成集数。
- 19 项核心测试、接口测试、桌面/390px 手机浏览器回归通过，覆盖目录跨弹窗复用、刷新持久化、节点历史隔离、预览返回状态、两行标题、Hot 和集数呈现。真实 Mikan 抽样解析通过。

测试日期：2026-10-03。系统：Windows；Web 为 .NET 10 Release、自包含 win-x64 发布；下载引擎为 GitHub 官方 aria2 1.37.0。

## 已通过

- 17 项 C# 核心测试、HTTP fixture 集成测试、Chromium 五页面回归测试。
- 从独立工作目录启动 Windows 自包含程序，并调用捆绑引擎完成真实下载。
- 94,208 字节自有测试内容的 SHA256 为 e1aa857c8b6a2cffcf368085bd95feecda6e746af5d09933587c0c1b188c2f88；下载到磁盘及浏览器取回后的内容均一致。
- 暂停任务的 GID、状态和全局限速/并发数在本地引擎重启后恢复。
- 已完成文件的认证访问、HTTP Range、中文改名与旧路径失效。
- 自建 Torrent 上传、选文件、暂停、引擎重启恢复及移除；该项不验证公网 BT 传输。
- 自建 Metalink 上传、HTTP 下载和引擎 SHA256 校验。
- 远程节点接口连接真实本机引擎、错误密钥拒绝、后台完成记录；未测试异地网络。
- Chromium 390×844 手机模拟触摸视口：界面提交任务、完成显示、文件取回和校验；1440×1000 桌面截图；系统及自选主题、刷新后持久化，无脚本错误。
- 真实 Mikan 源只读访问：2026 年秋季列表 29 部，抽样详情 12 个字幕组，RSS 预览 100 条；不触发内容下载。

实际测试发现 aria2 不接受原 HTTP 客户端生成的 chunked JSON-RPC 请求；已改为序列化后用 StringContent 发送，显式产生 Content-Length。fixture 同步拒绝分块 RPC 请求，覆盖此回归。

## 复现（PowerShell，项目根目录）

    dotnet build Aelora.sln -c Release
    dotnet run --project tests/Aelora.Tests -c Release --no-build
    dotnet publish src/Aelora -c Release -r win-x64 --self-contained true -o artifacts/win-x64-check
    ./scripts/install-aria2.ps1 -Destination artifacts/win-x64-check/aria2
    $env:TEST_PUBLISH_DIR=(Resolve-Path artifacts/win-x64-check).Path
    $env:PYTHONUTF8='1'
    python tests/integration.py
    python tests/integration.py --real-aria
    python tests/real_downloads.py
    npm --prefix tests/browser install
    Push-Location tests/browser
    npx playwright install chromium
    Pop-Location
    node tests/browser/smoke.cjs
    node tests/browser/real.cjs
    python tests/live_mikan.py

真实下载脚本使用临时数据目录、随机 Web/RPC 端口和本地自有 HTTP 内容，不读取桌面配置。Mikan 检查为可选联网测试，不加入离线 CI。未设置 TEST_PUBLISH_DIR 时普通测试使用本项目构建输出；真实测试仍需可用的 aria2。

## 证据与限制

本机生成的报告保存在 artifacts/real-download-results.json、artifacts/real-browser-results.json、artifacts/live-mikan-results.json，截图在 artifacts/screenshots/。artifacts 不纳入源码版本管理；Actions 会上传相应测试证据。

Windows 自包含发布及启动已有测试记录。macOS 真机验证范围见本页 2026-12-02 记录。Docker、远程 GitHub Actions 和 GHCR/Release 实际发布仍待验证。手机验证使用 Chromium 模拟器。公网 BT/FTP、付费 AI、TMDB/Tavily、OSS 与 PushDeer 的凭据端到端调用仍待验证。
