<div align="center">

<img src="src/Aelora/wwwroot/logo.png" alt="Aelora" height="88">

# Aelora

**好看又好用的 Aria2 网页面板：下载管理、追番订阅、媒体库与在线播放、AI 刮削与评析，电脑和手机都能用。**

[![Release](https://img.shields.io/github/v/release/aiqinxuancai/Aelora?style=flat-square)](https://github.com/aiqinxuancai/Aelora/releases)
[![Docker](https://img.shields.io/badge/docker-ghcr.io-2496ED?style=flat-square&logo=docker&logoColor=white)](https://github.com/aiqinxuancai/Aelora/pkgs/container/aelora)
![Platform](https://img.shields.io/badge/platform-Docker%20%7C%20Windows%20%7C%20macOS-555?style=flat-square)
[![License](https://img.shields.io/github/license/aiqinxuancai/Aelora?style=flat-square)](LICENSE.txt)

[快速开始](#快速开始) · [功能](#功能) · [截图](#截图) · [常见问题](#常见问题)

<img src="docs/images/downloads.png" alt="下载任务" width="100%">

</div>

## 功能

- ⚡ **一处管理所有下载**：支持 HTTP、FTP、磁力链接、种子和 Metalink，可暂停、限速、选择种子内的文件；多台 Aria2（本机、NAS、服务器）一键切换。
- 📺 **追番自动下载**：订阅任意 RSS，或在番剧日历里直接点「订阅」字幕组，新的一集发布后自动开始下载，可用关键词或正则过滤；订阅名称可留空自动生成，删除订阅时可一并删除本机已下载的文件。
- 🔍 **发现新番**：按季度、星期浏览 Mikan 新番，显示热度和更新集数，可接入 TMDB 评分。
- 🌐 **多源搜索补源**：一次搜索 Mikan、ACG.RIP、Nyaa、动漫花园、末日动漫，还能接入 Prowlarr / Jackett 覆盖更多公开站和 PT 站；Mikan 匹配到的番剧以海报列出，点开即可像番剧日历一样订阅字幕组；搜索结果可直接下载，或一键转为订阅。
- 🤖 **AI 帮你挑番、整理文件**：AI 搜索资料写出番剧评析、翻译简介、按作品自动分文件夹、整理已下载文件的名称。支持 OpenAI、Claude、Gemini 及其兼容接口。
- 🎬 **媒体库与播放**：下载完成的番剧、剧集和电影自动整理成媒体库（目录可自行添加），首页参照 Jellyfin 分为「继续观看」「接下来」和各类别的「最近添加」，从 Bangumi / TMDB 获取海报、简介和分集标题，匹配不到时可让 AI 搜索识别（支持 DeepSeek 搜索与识图），并写成 NFO 与海报供 Jellyfin / Emby / Kodi 使用；浏览器里直接播放，记住进度、自动下一集，支持外挂 ASS / SRT 字幕，也能一键用 PotPlayer、IINA、Infuse、VLC 等本机播放器打开。服务器装有 ffmpeg 时，浏览器放不了的 HEVC、MKV 会自动转封装或转码，还能切换音轨、显示内封字幕、烧录 ASS 特效字幕。
- 🔔 **下载完成提醒**：通过 PushDeer 或 Bark 推送到手机，可由 AI 把冗长的发布名精简成「作品名 第05集」，填写访问地址后可点通知直接播放。
- 📱 **手机也好用**：响应式布局加底部导航，浅色/深色主题可跟随系统；已完成的文件可以直接用浏览器取回。
- 📦 **开箱即用**：Docker 一条命令部署；Windows 解压运行，macOS 从 DMG 安装，均已内置 aria2。

## 截图

<table>
  <tr>
    <td width="50%"><img src="docs/images/library.png" alt="媒体库首页"></td>
    <td width="50%"><img src="docs/images/player.png" alt="在线播放"></td>
  </tr>
  <tr>
    <td align="center"><b>媒体库</b>：继续观看、接下来、各类别最近添加</td>
    <td align="center"><b>在线播放</b>：记住进度，切换字幕与音轨，需要时自动转码</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/library-detail.png" alt="作品详情"></td>
    <td width="50%"><img src="docs/images/anime.png" alt="发现番剧"></td>
  </tr>
  <tr>
    <td align="center"><b>作品详情</b>：海报、简介、分集标题与观看进度</td>
    <td align="center"><b>发现番剧</b>：按季度、星期浏览新番</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/anime-detail.png" alt="番剧详情与 AI 评析"></td>
    <td width="50%"><img src="docs/images/subscriptions.png" alt="我的订阅"></td>
  </tr>
  <tr>
    <td align="center"><b>番剧详情</b>：TMDB 评分、AI 评析、一键订阅字幕组</td>
    <td align="center"><b>我的订阅</b>：自动追更，过滤规则一目了然</td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/images/mobile.png" alt="手机界面"></td>
  </tr>
  <tr>
    <td colspan="2" align="center"><b>手机界面</b>：下载、媒体库、追番随时随地</td>
  </tr>
</table>

## 快速开始

### Docker（推荐，适合 NAS / 服务器）

新建一个文件夹，保存下面的内容为 `compose.yaml`：

```yaml
services:
  aelora:
    image: ghcr.io/aiqinxuancai/aelora:latest
    restart: unless-stopped
    ports:
      - "8080:8080"         # 网页
      - "16888:16888/tcp"   # BT
      - "16888:16888/udp"   # DHT
    environment:
      TZ: Asia/Shanghai
      # AELORA_PASSWORD: change-me-please  # 可选：启用登录密码（至少 12 位），也可以启动后在设置中心设置
    volumes:
      - app-data:/data
      - downloads:/downloads

volumes:
  app-data:
  downloads:
```

然后启动：

```bash
docker compose up -d
```

浏览器打开 `http://服务器IP:8080` 即可使用。默认无需密码，如需保护访问，可在「设置中心」设置访问密码，或在环境变量中填写 `AELORA_PASSWORD`（至少 12 位）。

想把文件直接下载到宿主机目录、指定镜像版本或从源码构建，请看 [部署与配置](docs/DEPLOYMENT.md)。

想在网页里播放浏览器不支持的 HEVC / MKV 视频，把镜像换成带 ffmpeg 的 `ghcr.io/aiqinxuancai/aelora:latest-ffmpeg`；使用 Intel / AMD / NVIDIA 显卡转码的配置见 [媒体库 · Docker 与显卡](docs/MEDIA-LIBRARY.md#docker-与显卡)。

### Windows / macOS

从 [Releases](https://github.com/aiqinxuancai/Aelora/releases) 下载对应平台的发行包。

- **Windows**：下载 `Aelora-win-x64.zip`，解压后双击 `Aelora.exe`。关闭浏览器后可从系统托盘或桌面快捷方式重新打开，托盘和设置中心提供开机自启与安全退出。
- **macOS**：Apple Silicon 下载 `Aelora-osx-arm64.dmg`，Intel 下载 `Aelora-osx-x64.dmg`。打开镜像，将 Aelora 拖入「应用程序」后双击。最低要求为 macOS 15 或该架构发行说明列出的更高版本。关闭浏览器后，可从菜单栏或再双击应用打开现有界面。

macOS 安装包使用 ad-hoc 签名时，首次打开如被系统阻止，可在「系统设置 → 隐私与安全性」中点「仍要打开」。

界面左下角显示当前版本和是否有新版。桌面版会在后台下载对应系统与架构的新版并校验，点「重启并更新」即可完成替换，配置与下载记录保留；Docker 部署会提示更新镜像的命令。8080 端口被占用时自动顺延到下一个可用端口。升级与旧数据迁移见 [部署与配置](docs/DEPLOYMENT.md#windows--macos-发行包)。

浏览器打开后默认可直接使用。如需登录保护，可在「设置中心」设置访问密码。

### 用手机访问

手机和电脑连同一个局域网，浏览器打开 `http://电脑IP:8080`。Windows 首次使用时请在防火墙提示中允许访问。

## 使用指南

从 Aria2Fast Web Docker 部署升级时，在旧 Compose 文件所在目录（并沿用相同的 `-p` 参数或 `COMPOSE_PROJECT_NAME`）运行 `docker compose down`，不要添加 `-v`。替换为上方的 Aelora 配置，保留 `app-data` 和 `downloads` 卷，然后运行 `docker compose pull` 与 `docker compose up -d --remove-orphans`。旧 `ARIA2FAST_*` 环境变量继续受支持；同一设置同时提供新旧变量时，非空的 `AELORA_*` 优先。macOS 应用会自动检测旧数据目录。

桌面版首次从 Aria2Fast Web 升级需要手动下载 Aelora Release。Windows 退出旧程序后，将旧程序旁的 `data/` 复制到 `Aelora.exe` 旁；macOS 用 `Aelora.app` 替换「应用程序」中的旧应用，旧数据目录会自动检测。之后的 Aelora 版本可使用应用内自动更新。

1. **设置密码（可选）**：默认无需密码；如需限制访问（尤其是公网访问），可在「设置中心」设置访问密码。
2. **添加下载**：点右上角「新建任务」，粘贴链接或磁力链接，也可以上传种子文件。
3. **订阅番剧**：在「发现番剧」中打开作品，选择字幕组点「订阅」；也可以在「我的订阅」添加任意 RSS 地址。
4. **观看**：下载完成的视频出现在「媒体库」，点开作品即可播放。浏览器放不了的格式（常见于 HEVC / MKV）可以让服务器用 ffmpeg 转码（在「设置中心 → 媒体库 → 转码」点「下载 ffmpeg」即可自动下载适合本机的版本），或用「外部播放器」打开，详见 [媒体库](docs/MEDIA-LIBRARY.md)。
5. **连接更多 Aria2**：在「设置中心」添加远程 Aria2 的 RPC 地址和密钥，之后在右上角切换节点。
6. **可选增强**：在设置中填写 AI 服务、TMDB、搜索服务或推送的 Key，即可开启对应功能。AI 评析的原理和配置见 [番剧调查与评析](docs/AI-RESEARCH.md)。

## 常见问题

<details>
<summary><b>忘记密码怎么办？</b></summary>

设置环境变量 `AELORA_PASSWORD`（至少 12 位）后重启程序，即可用新密码登录。设置后密码由环境变量管理；如需恢复免密访问，可先移除该环境变量并重启，再用该密码登录后在「设置中心」取消访问密码。

</details>

<details>
<summary><b>BT 下载速度很慢？</b></summary>

请确认 16888 端口（TCP 和 UDP）已在 Docker、防火墙和路由器中放行。下载公开资源时，可以在「设置中心 → 下载设置」开启公共 Tracker 自动更新（PT 私有种子请勿开启）。更多参数见 [下载调优](docs/DEPLOYMENT.md#下载调优)。

</details>

<details>
<summary><b>番剧页面打不开，或者种子下载失败？</b></summary>

在「设置中心」配置网络代理，或在「Mikan 站点」列表中添加其他可访问的站点，程序会自动选用可访问的站点，详见 [Mikan 站点](docs/DEPLOYMENT.md#mikan-站点)。搜索源打不开时，可以改用镜像地址，或通过 Prowlarr / Jackett 接入，详见 [资源搜索源](docs/DEPLOYMENT.md#资源搜索源)。

</details>

<details>
<summary><b>可以从外网访问吗？</b></summary>

可以，但请先在「设置中心」或通过 `AELORA_PASSWORD` 设置访问密码，通过 HTTPS 反向代理访问，并且不要对外暴露 Aria2 RPC 端口。详见 [公网访问与安全](docs/DEPLOYMENT.md#公网访问与安全)。

</details>

## 文档

- [部署与配置](docs/DEPLOYMENT.md)：Docker 进阶、环境变量、下载调优、网络设置、资源搜索源
- [桌面集成](docs/DESKTOP.md)：开机自启、桌面快捷方式、端口占用处理
- [番剧调查与评析](docs/AI-RESEARCH.md)：AI 评析的工作方式与搜索服务配置
- [媒体库](docs/MEDIA-LIBRARY.md)：媒体库首页与分类、在线播放与进度、字幕与弹幕、外部播放器、ffmpeg 转封装 / 转码与显卡、AI 刮削、NFO、集数识别与修正
- [功能说明](docs/FEATURES.md)：与桌面版的功能对照
- [开发与发布](docs/DEVELOPMENT.md)：源码运行、测试、构建与发布流程

## 许可证

Aelora 此前名为 Aria2Fast Web，衍生自原桌面项目 [Aria2Fast](https://github.com/aiqinxuancai/Aria2Fast)，以 [GPL-3.0](LICENSE.txt) 许可证发布，第三方组件见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
