# 开发与发布

Aelora 此前名为 Aria2Fast Web，源自桌面项目 [Aria2Fast](https://github.com/aiqinxuancai/Aria2Fast)，现为可独立构建的 ASP.NET Core 10 Web 应用，不依赖 WPF 或原项目目录。

## 源码运行

需要 .NET 10 SDK。在项目根目录执行：

    dotnet run --project src/Aelora

然后访问 http://localhost:8080 。

源码构建的版本号为 `0.0.0-dev`（界面显示「开发版」），不会自动更新；Release 构建通过 `-p:InformationalVersion=<tag>` 写入版本号，Docker 镜像通过 `--build-arg APP_VERSION=<tag>` 传入；未传入时镜像同样显示「开发版」，也不会提示更新镜像。

源码运行需要自行安装 aria2，或在设置中指定它的执行文件。Windows 可以执行 `scripts/install-aria2.ps1`，默认安装到 Debug 输出目录下的 `aria2` 子目录。Docker 镜像和 GitHub Release 发行包会自动包含 aria2。

## 测试

    dotnet build Aelora.sln -c Release
    dotnet run --project tests/Aelora.Tests -c Release --no-build
    python tests/integration.py
    cd tests/browser
    npm install
    npx playwright install chromium
    node smoke.cjs

- 核心测试不需要额外的测试框架（`tests/Aelora.Tests/TestRunner.cs`）：某项失败时报告异常并继续运行其余测试，最后汇总，有失败时退出码为 1。在 `--` 后传入名称片段只运行名称包含它的测试，例如 `dotnet run --project tests/Aelora.Tests -c Release --no-build -- Mikan 评析`。同一文件中的测试共享准备工作，有的依赖前面的测试，因此单独运行可能失败而整体运行通过。
- 接口测试用本地 HTTP fixtures 模拟 RPC、Mikan 和 AI 服务。`tests/integration.py` 是入口，夹具与启动在 `integration_harness.py`，检查按功能分在 `integration_subscriptions.py`、`integration_anime.py` 和 `integration_library.py`；其他测试脚本仍从 `integration` 导入 `start_app` 等。
- 发行 CI 还会用 `tests/integration.py --real-aria` 和 `tests/real_downloads.py`，验证捆绑的 aria2 能真实下载，以及会话恢复、Torrent 和 Metalink。
- 常规 CI 运行 `tests/browser/real.cjs`，通过模拟手机浏览器下载并校验取回的文件。Docker CI 验证容器启动、认证和本地 RPC。
- 测试截图输出到 `artifacts/screenshots`。实测命令、结果和未验证范围见 [测试记录](dev/TESTING.md)，功能迁移差异见 [功能迁移对照](dev/FEATURES.md)。

## README 截图

完成上方的 Playwright 与 Chromium 安装后，在仓库根目录联网运行以下命令。

    dotnet build Aelora.sln -c Release
    node tests/browser/readme-screenshots.cjs

脚本通过 `tests/integration.py --serve` 启动独立的临时实例，用 Playwright 打开项目页面。截图使用的番剧会随季度和源站更新。

| 画面 | 数据和图片来源 |
| --- | --- |
| 番剧日历、番剧详情 | 通过 Aelora 的番剧接口请求[蜜柑计划](https://mikanime.tv/)的本季条目、海报、简介和更新集数 |
| 下载任务、我的订阅 | 从蜜柑字幕组和 RSS 预览获取发布名称、大小及订阅源。队列、速度、过滤规则和订阅状态为演示数据 |
| 媒体库、作品详情 | 从 [Bangumi](https://bgm.tv/subject/400602) 请求作品、海报、评分和分集资料。本地文件列表和观看进度为演示数据 |
| 继续观看、播放器 | 对应集数的官方剧照取自[葬送的芙莉莲](https://frieren-anime.jp/story/1st/ep06/)、[孤独摇滚！](https://bocchi.rocks/tv/story/?id=04)、[夜晚的水母不会游泳](https://yorukura-anime.com/story/03.html)和[魔女之旅](https://majotabi.jp/#S6)。桌面播放和横屏选集都使用第 6 集官方剧照作为播放前封面 |

截图脚本不创建真实订阅、不下载正片，也不需要 ffmpeg。首页和登录页的主题插画保存在 `src/Aelora/wwwroot/art`，仅用于界面装饰。

设置 `MIKAN_TEST_URL` 可指定蜜柑站点，设置 `SHOTS_OUT` 可更改输出目录。脚本等待可见海报加载，全部 9 张截图成功后才写入目标目录，默认输出到 `docs/images`。网络或素材请求失败时，保留原截图，检查报错中的站点后重试。

## GitHub Actions 发布

把本目录作为独立 GitHub 仓库的根目录。推送任意 tag 会触发 `.github/workflows/release.yml`：先运行检查，再发布：

- GHCR 镜像：linux/amd64、linux/arm64
- 自包含发行包：Windows x64、macOS Intel x64、macOS Apple Silicon arm64
- `SHA256SUMS.txt` 和 `Aelora-source.tar.gz`

带连字符的 tag（如 `v1.0.0-beta`）标记为预发行版；不带连字符的 tag 会同时更新 `latest`。

流程使用仓库自带的 `GITHUB_TOKEN`，声明了 `packages:write` 和 `contents:write`；组织策略仍需允许发布 Packages 和 Release。首次公开镜像时，可能需要在 GHCR 包设置中调整可见性。

## 桌面发行包

在 Windows .NET 10 下实际尝试 Native AOT 编译，出现 JSON 反射及 Aliyun OSS SDK AOT/裁剪警告。产物启动时在 `StateStore.Clone` 抛出 `Reflection-based serialization has been disabled for this application`，当前代码不能直接可靠地 AOT 发布。

桌面 Release 改用 `Properties/PublishProfiles/Desktop.pubxml`：自包含单文件、不裁剪、不开启 AOT，运行无需另装 .NET；Windows 目标同时设为 `WinExe`（无控制台黑框）并嵌入多尺寸应用图标。原生运行时依赖由单文件自动解压。`wwwroot`、配置文件、aria2 及其动态库和许可证仍随压缩包提供，因此“单文件”指 Web 主程序，不是整个下载器只有一个文件。

```sh
dotnet publish src/Aelora -c Release -r win-x64 -p:PublishProfile=Desktop -o artifacts/publish
```

macOS 使用 `osx-x64` 或 `osx-arm64`，并以 `-p:IncludeNativeLibrariesForSelfExtract=false` 发布 DMG 的主程序。Docker 使用常规框架依赖发布。

Release 对各平台的发布产物运行接口、下载和端口冲突测试。`tests/desktop_startup.py` 连续占用两个端口，验证最终地址、静态文件、单实例防多开及关闭桌面功能时的 API 拒绝行为。桌面 UI 测试模拟系统操作，不修改测试机器的自启和桌面。

Windows 和 macOS 在 Release 构建后可单独运行 `python tests/desktop_lan.py`。测试要求有可用的私有 IPv4 地址，会用临时数据目录和随机密码短暂启动局域网监听，通过本机网卡地址验证登录、端口顺延、开关保存、冲突恢复和关闭连接，不会修改系统防火墙。

macOS 打包时先运行 `scripts/bundle-macos.py` 准备平铺发布目录中的 `aria2/`，再由 `scripts/bundle-macos-app.py` 生成签名后的应用和 DMG。启用 Developer ID 签名和公证需要同时配置 GitHub Actions Secrets：`MACOS_CERT_P12`（Base64 的证书和私钥）、`MACOS_CERT_PASSWORD`、`APPLE_TEAM_ID`、`APPLE_NOTARY_KEY`（Base64 的 `.p8`）、`APPLE_NOTARY_KEY_ID` 和 `APPLE_NOTARY_ISSUER_ID`。全部留空时使用 ad-hoc 签名。

`tests/macos_app.py <app> <dmg>` 挂载镜像并验证签名、从临时安装位置启动、下载、退出和会话恢复。存在 Aqua 登录会话时同时检查 LaunchServices 和菜单栏状态。

## 代码规范

源代码按项目规范使用 CRLF，C# 文件为 UTF-8 BOM；Shell、Dockerfile 与 workflow 使用适合 Linux 执行的 LF。

前端（`src/Aelora/wwwroot/js` 与 CSS）用 Prettier 格式化，配置在 `.prettierrc.json`，CI 会检查：

    npx prettier@3.10.3 --write "src/Aelora/wwwroot/js/*.js" "src/Aelora/wwwroot/*.css"

页面中的 HTML 用 `core.js` 的 `html` 模板标签构建：`${value}` 按 `esc()` 转义，只有本身就是标记的值（另一个 `html` 结果，或返回标记的辅助函数）才用 `${raw(value)}` 原样插入。来自服务器、订阅源、文件名或用户输入的文字不要放进 `raw()`。`html` 返回普通字符串，所以嵌套的模板也要用 `raw()`，例如 `` html`<ul>${raw(items.map(x => html`<li>${x}</li>`).join(''))}</ul>` ``。不要把局部变量或参数命名为 `html` 或 `raw`，以免遮蔽这两个函数。

许可证见 [LICENSE.txt](../LICENSE.txt)，第三方组件归属见 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。

## 内部文档

- [测试记录](dev/TESTING.md)：每次改动的实测命令、结果和未验证范围
- [功能迁移对照](dev/FEATURES.md)：与原桌面版的功能对照和验证范围
- [macOS 桌面体验改进计划](dev/MACOS-PLAN.md)：DMG、菜单栏与签名公证的设计记录和真机验证清单
- [多动漫下载源接入规划](dev/ANIME-SOURCES-PLAN.md)：搜索源与 Torznab 的设计记录，日历源（第 3 阶段）尚未实施
