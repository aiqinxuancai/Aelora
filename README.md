<div align="center">

<img src="src/Aelora/wwwroot/art/mark.svg" alt="Aelora" height="96">

# Aelora

**用 Aria2 自动追番，从订阅新番到继续观看**

番剧日历 · 追番订阅 · 下载管理 · 媒体库与在线播放 · AI 评析与刮削

[![Release](https://img.shields.io/github/v/release/aiqinxuancai/Aelora?style=flat-square)](https://github.com/aiqinxuancai/Aelora/releases)
[![Docker](https://img.shields.io/badge/docker-ghcr.io-2496ED?style=flat-square&logo=docker&logoColor=white)](https://github.com/aiqinxuancai/Aelora/pkgs/container/aelora)
![Platform](https://img.shields.io/badge/platform-Docker%20%7C%20Windows%20%7C%20macOS-555?style=flat-square)
[![License](https://img.shields.io/github/license/aiqinxuancai/Aelora?style=flat-square)](LICENSE.txt)

[功能](#功能) · [截图](#截图) · [快速开始](#快速开始) · [常见问题](#常见问题) · [文档](#文档)

<img src="docs/images/anime.png" alt="Aelora 番剧日历，按放送日查看本季番剧与最新集数" width="100%">

</div>

## 功能

### 📺 追番订阅

- 在**番剧日历**按季度、星期浏览新番，查看热度和最新集数。配置 TMDB 后还可查看评分
- 选择字幕组并订阅即可**自动追更**，也能添加其他 RSS 地址，用关键词或正则表达式过滤发布
- **多源搜索**可同时查询 Mikan、ACG.RIP、Nyaa、动漫花园、末日动漫，也能接入 Prowlarr / Jackett。按 `/` 聚焦顶部搜索框，找到资源后可直接下载或创建订阅

### ⚡ 下载管理

- 支持 HTTP、FTP、磁力链接、种子和 Metalink，可暂停、限速、挑选种子里要下载的文件
- 同时连接多台 Aria2（本机、NAS、服务器），右上角一键切换
- 下载完成推送到手机（PushDeer / Bark），可点通知直接播放

### 🎬 媒体库与播放

- 下载好的番剧、剧集和电影自动整理成海报墙，「继续观看」「接下来」一目了然
- 自动获取 Bangumi / TMDB 的海报、简介和分集标题，可写出 NFO 供 Jellyfin / Emby / Kodi 使用
- 浏览器播放支持记忆进度、自动下一集、外挂字幕和弹幕
- 手机横屏时自动铺满网页，可在[全屏内选集和调整字幕、弹幕](docs/MEDIA-LIBRARY.md#横屏与全屏)，切集继续全屏
- 配合 ffmpeg，HEVC、MKV 也能在浏览器里播放，可切换音轨、显示内封字幕、烧录 ASS 特效字幕，支持显卡加速
- 也可一键用 PotPlayer、IINA、Infuse、VLC 等本机播放器打开

### 🤖 AI 助手（可选）

- 联网调查作品，写出附带来源的番剧评析和推荐分
- 翻译简介、按作品自动分文件夹、整理已下载文件的名称
- 媒体库认不出的作品交给 AI 搜索识别，支持识图
- 把冗长的发布名精简成「作品名 第05集」作为推送标题
- 支持 OpenAI、Claude、Gemini 及各类兼容接口（如 DeepSeek）

### 📦 开箱即用

- Docker、Windows、macOS 均内置 aria2，无需另外安装
- 手机底部导航，桌面侧栏。浅色与深色主题可跟随系统，也可在右上角切换
- 桌面版常驻托盘 / 菜单栏，支持开机自启和应用内一键更新

## 截图

番剧日历、字幕组与发布信息来自[蜜柑计划](https://mikanime.tv/)，媒体库的海报和分集资料来自 [Bangumi](https://bgm.tv/subject/400602)。播放器展示[《葬送的芙莉莲》第 6 集官方剧照](https://frieren-anime.jp/story/1st/ep06/)。下载队列、订阅状态和观看进度为演示数据。[查看截图来源与生成方法](docs/DEVELOPMENT.md#readme-截图)

<table>
  <tr>
    <td width="50%"><img src="docs/images/anime-detail.png" alt="番剧简介与字幕组列表"></td>
    <td width="50%"><img src="docs/images/subscriptions.png" alt="我的订阅"></td>
  </tr>
  <tr>
    <td align="center"><b>番剧详情</b><br><sub>查看简介与更新，选择字幕组订阅</sub></td>
    <td align="center"><b>我的订阅</b><br><sub>按名称或追更状态筛选，查看过滤规则</sub></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/downloads.png" alt="下载任务界面"></td>
    <td width="50%"><img src="docs/images/library.png" alt="深色主题下的媒体库"></td>
  </tr>
  <tr>
    <td align="center"><b>下载任务</b><br><sub>查看传输速度，搜索和批量管理任务</sub></td>
    <td align="center"><b>媒体库</b><br><sub>继续观看，浏览最近添加的番剧和电影</sub></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/library-detail.png" alt="葬送的芙莉莲作品详情"></td>
    <td width="50%"><img src="docs/images/player.png" alt="葬送的芙莉莲第 6 集播放器"></td>
  </tr>
  <tr>
    <td align="center"><b>作品详情</b><br><sub>海报、简介、分集标题与观看进度</sub></td>
    <td align="center"><b>在线播放</b><br><sub>切换剧集、设置弹幕、标记已看</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/images/mobile.png" alt="手机界面"></td>
  </tr>
  <tr>
    <td colspan="2" align="center"><b>手机界面</b><br><sub>下载、追番、看片，随时随地</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/images/player-landscape.png" alt="手机横屏选集，画面与剧集列表并排显示"></td>
  </tr>
  <tr>
    <td colspan="2" align="center"><b>横屏选集</b><br><sub>保留完整画面，切集后继续全屏播放</sub></td>
  </tr>
</table>

## 快速开始

### 🐳 Docker（推荐 NAS / 服务器）

新建一个文件夹，把下面的内容保存为 `compose.yaml`：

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
      # AELORA_PASSWORD: change-me-please  # 可选：访问密码（至少 12 位），也可以之后在设置中心设置
    volumes:
      - app-data:/data
      - downloads:/downloads

volumes:
  app-data:
  downloads:
```

在该文件夹中启动：

```bash
docker compose up -d
```

浏览器打开 `http://服务器IP:8080` 即可使用。

> [!TIP]
> 想在浏览器里播放 HEVC / MKV，把镜像换成 `ghcr.io/aiqinxuancai/aelora:latest-ffmpeg`。显卡转码、把文件直接存到宿主机目录等进阶配置见 [部署与配置](docs/DEPLOYMENT.md)。

<details>
<summary>不用 Compose？一条 <code>docker run</code> 也可以</summary>

```bash
docker run -d --name aelora --restart unless-stopped \
  -p 8080:8080 -p 16888:16888/tcp -p 16888:16888/udp \
  -e TZ=Asia/Shanghai \
  -v aelora-data:/data -v aelora-downloads:/downloads \
  ghcr.io/aiqinxuancai/aelora:latest
```

</details>

### 💻 Windows / macOS

| 系统 | 下载 | 安装 |
| --- | --- | --- |
| Windows | [Aelora-win-x64.zip](https://github.com/aiqinxuancai/Aelora/releases/latest/download/Aelora-win-x64.zip) | 解压后双击 `Aelora.exe` |
| macOS · Apple 芯片 | [Aelora-osx-arm64.dmg](https://github.com/aiqinxuancai/Aelora/releases/latest/download/Aelora-osx-arm64.dmg) | 打开 DMG，把 Aelora 拖进「应用程序」 |
| macOS · Intel | [Aelora-osx-x64.dmg](https://github.com/aiqinxuancai/Aelora/releases/latest/download/Aelora-osx-x64.dmg) | 同上 |

启动后会自动在浏览器中打开界面。关闭浏览器后程序会继续在系统托盘（macOS 为菜单栏）运行，点击图标即可重新打开。历史版本见 [Releases](https://github.com/aiqinxuancai/Aelora/releases)。

> [!NOTE]
> macOS 需要 15 或更高版本。首次打开如果被系统阻止，请到「系统设置 → 隐私与安全性」点击「仍要打开」。

### 📱 在手机上使用

请让手机和电脑或 NAS 连接到同一个受信任的局域网。

- **Windows / macOS** 默认仅本机访问。从旧版升级后也请先在电脑上打开「设置中心 → 桌面与启动 → 局域网访问」，将显示的完整地址复制到手机浏览器。端口被占用时会自动顺延，具体以页面为准。
- **Docker / NAS** 使用服务器的局域网 IP 和对外映射的 Web 端口，例如 `http://192.168.1.20:8080`。

建议先在「设置中心 → 外观与访问」设置访问密码。连接失败时，请检查[网卡地址与防火墙](docs/DESKTOP.md#局域网访问)。

## 上手指南

1. **添加下载**：点右上角「新建任务」，粘贴链接、磁力链接，或上传种子文件。
2. **订阅番剧**：在「发现番剧」打开作品，选择字幕组点「订阅」；也可以在「我的订阅」添加任意 RSS 地址。
3. **观看**：下载完成的视频会出现在「媒体库」，点开即可播放。遇到浏览器放不了的格式，到「设置中心 → 媒体库 → 转码」点「下载 ffmpeg」，或改用外部播放器。
4. **开启更多功能**：在「设置中心」填写 AI 服务、TMDB、推送或远程 Aria2 等信息，对应功能即可使用。

> [!IMPORTANT]
> 默认无需密码即可访问。如果要开放到公网，请先在「设置中心」设置访问密码，并通过 HTTPS 反向代理访问。

## 常见问题

<details>
<summary><b>如何更新？</b></summary>

- **桌面版**：有新版时界面左下角会提示，点「重启并更新」即可，配置和下载记录都会保留。
- **Docker**：在 `compose.yaml` 所在目录执行 `docker compose pull && docker compose up -d`。

</details>

<details>
<summary><b>BT 下载速度很慢？</b></summary>

请确认 16888 端口（TCP 和 UDP）已在 Docker、防火墙和路由器中放行。下载公开资源时，可在「设置中心 → 下载设置」开启公共 Tracker 自动更新（PT 私有种子请勿开启）。更多参数见 [下载调优](docs/DEPLOYMENT.md#下载调优)。

</details>

<details>
<summary><b>番剧页面打不开，或者种子下载失败？</b></summary>

在「设置中心」配置网络代理，或在「Mikan 站点」列表中添加其他可访问的站点，程序会自动选用能访问的那个，详见 [Mikan 站点](docs/DEPLOYMENT.md#mikan-站点)。某个搜索源打不开时，可以改用镜像地址，或通过 Prowlarr / Jackett 接入，详见 [资源搜索源](docs/DEPLOYMENT.md#资源搜索源)。

</details>

<details>
<summary><b>可以从外网访问吗？</b></summary>

可以，但请先设置访问密码、通过 HTTPS 反向代理访问，并且不要对外暴露 Aria2 RPC 端口。详见 [公网访问与安全](docs/DEPLOYMENT.md#公网访问与安全)。

</details>

<details>
<summary><b>忘记密码怎么办？</b></summary>

设置环境变量 `AELORA_PASSWORD`（至少 12 位）后重启程序，即可用新密码登录。此时密码由环境变量管理；如需取消密码，先移除该环境变量并重启，再用这个密码登录，到「设置中心」取消即可。

</details>

<details>
<summary><b>从 Aria2Fast Web 升级？</b></summary>

Aelora 就是改名后的 Aria2Fast Web，配置、订阅和下载都可以直接沿用，旧的 `ARIA2FAST_*` 环境变量也继续有效。

- **Docker**：先在旧目录执行 `docker compose down`（**不要加 `-v`**，否则会删除数据），把配置换成上方的 `compose.yaml` 并保留原有的两个卷，再执行 `docker compose pull && docker compose up -d --remove-orphans`。
- **Windows**：退出旧程序，把旧目录中的 `data` 文件夹复制到新的 `Aelora.exe` 旁边。
- **macOS**：用 Aelora 替换「应用程序」中的旧应用即可，旧数据会自动识别。

完整步骤见 [部署与配置](docs/DEPLOYMENT.md#从-aria2fast-web-升级)。

</details>

## 文档

| 文档 | 内容 |
| --- | --- |
| [部署与配置](docs/DEPLOYMENT.md) | Docker 进阶、环境变量、下载调优、网络代理、资源搜索源 |
| [桌面集成](docs/DESKTOP.md) | 系统托盘、开机自启、自动更新 |
| [媒体库](docs/MEDIA-LIBRARY.md) | 播放、字幕与弹幕、外部播放器、ffmpeg 转码与显卡、AI 刮削、NFO |
| [番剧调查与评析](docs/AI-RESEARCH.md) | AI 评析的工作方式与搜索服务配置 |

## 许可证

Aelora（原名 Aria2Fast Web）衍生自桌面项目 [Aria2Fast](https://github.com/aiqinxuancai/Aria2Fast)，以 [GPL-3.0](LICENSE.txt) 许可证发布，第三方组件见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。想参与开发，请看 [开发指南](docs/DEVELOPMENT.md)。
