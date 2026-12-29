# 部署与配置

本文是 [README](../README.md) 快速开始的补充，介绍 Docker、桌面发行包的完整配置，以及下载调优和网络相关设置。

从 Aria2Fast Web 升级时，现有 `ARIA2FAST_*` 环境变量仍可使用。macOS 应用会在新的 `~/Library/Application Support/Aelora` 不存在时自动检测旧目录 `~/Library/Application Support/Aria2Fast.Web`。Docker 镜像已迁移到 `ghcr.io/aiqinxuancai/aelora`。

## Docker

默认 `compose.yaml` 只拉取 GHCR 镜像，不需要源码或 Dockerfile，可直接用于 Unraid Compose Manager 等管理器。

1. 复制 `.env.example` 为 `.env`（可选；默认无需密码，如需启用登录密码，可填写至少 12 个字符的 `AELORA_PASSWORD`，或在启动后到设置中心设置）。
2. 执行 `docker compose pull`，然后 `docker compose up -d`。

### 从 Aria2Fast Web 升级

1. 在旧 Compose 文件所在目录运行 `docker compose down`，不要加 `-v`；沿用相同的 `-p` 参数或 `COMPOSE_PROJECT_NAME`，以保留 `app-data` 和 `downloads` 命名卷的实际名称。
2. 更新 `compose.yaml`，将服务名改为 `aelora`，镜像设为 `ghcr.io/aiqinxuancai/aelora:latest`，并保留原有两个卷及其 `/data`、`/downloads` 挂载。
3. 保留现有 `ARIA2FAST_PASSWORD`、`ARIA2FAST_DATA_DIR` 和 `ARIA2FAST_DOWNLOAD_DIR` 值即可，Compose 会将它们传给容器；相应的 `AELORA_*` 值非空时优先使用。若旧 `.env` 设置了 `ARIA2FAST_PORT`、`ARIA2FAST_IMAGE` 或 `ARIA2FAST_WITH_FFMPEG`，请分别改名为 `AELORA_PORT`、`AELORA_IMAGE` 或 `AELORA_WITH_FFMPEG`。
4. 执行 `docker compose pull`，然后 `docker compose up -d --remove-orphans`。

不要运行 `docker compose down -v`，它会删除保存配置和下载的卷。若自行管理容器，先备份 `/data` 与 `/downloads`，再切换镜像地址。

镜像内置 aria2，以非 root 用户运行，对外公开 Web `8080`、BT TCP `16888` 和 DHT UDP `16888` 端口；Aria2 RPC 只在容器内部监听。

**指定镜像版本**：将 `.env` 中的 `AELORA_IMAGE` 设置为 `ghcr.io/aiqinxuancai/aelora:v1.0.0`，再执行 `docker compose pull` 和 `docker compose up -d --no-build`。

**带 ffmpeg 的镜像**：媒体库要转码播放浏览器不支持的视频时，把 `AELORA_IMAGE` 设置为 `ghcr.io/aiqinxuancai/aelora:latest-ffmpeg`（或 `ghcr.io/aiqinxuancai/aelora:v1.0.0-ffmpeg`）。它另外包含 ffmpeg 和 VAAPI 驱动；用显卡转码需要把 `/dev/dri` 或 NVIDIA GPU 开放给容器，仓库提供了 `compose.vaapi.yaml` 和 `compose.nvidia.yaml`，用法见 [媒体库 · Docker 与显卡](MEDIA-LIBRARY.md#docker-与显卡)。

**从源码构建**：在含 Dockerfile 的完整项目根目录执行：

    docker compose -f compose.yaml -f compose.build.yaml up -d --build

构建带 ffmpeg 的镜像时，在命令前加上 `AELORA_WITH_FFMPEG=true`。本地构建配置单独放在 `compose.build.yaml`，使用镜像部署时不要启用这个覆盖文件。旧版配置请移除 `build: .`；如果还有 `pull_policy: build` 也应移除，否则管理器可能跳过拉取，尝试本地构建。

### 数据与下载目录

| 卷 | 容器路径 | 内容 |
| --- | --- | --- |
| `app-data` | `/data` | 配置、订阅历史、Aria2 会话、Cookie 密钥 |
| `downloads` | `/downloads` | 下载的文件 |

- 想把文件直接存到宿主机目录，可把命名卷改为目录映射，例如 `/mnt/media/downloads:/downloads`。容器以 `app` 用户（UID 1654）运行，需确保该目录可读写，例如 `sudo chown -R 1654:1654 /mnt/media/downloads`。
- 更新镜像时保留两个卷。不要用 `docker compose down -v`，它会删除数据卷。

### 环境变量

| 环境变量 | 用途 |
| --- | --- |
| `AELORA_PASSWORD` | 可选，至少 12 个字符的管理员密码，每次启动时应用；留空则默认无需密码（可在设置中心设置）；设置后密码由环境变量管理 |
| `AELORA_DATA_DIR` | 配置、订阅历史、Aria2 会话和 Cookie 密钥目录，Docker 镜像默认 `/data` |
| `AELORA_DOWNLOAD_DIR` | 首次运行时的默认本地下载目录，Docker 镜像默认 `/downloads` |
| `AELORA_LOCAL_ENABLED` | `true` / `false`，启动时覆盖本地引擎开关 |
| `AELORA_DESKTOP` | `false` 关闭桌面集成（自动打开浏览器、自启等） |
| `AELORA_PORT` | Compose 对外映射的 Web 端口，默认 `8080` |
| `AELORA_IMAGE` | Compose 使用的 GHCR 镜像，默认 `ghcr.io/aiqinxuancai/aelora:latest` |
| `AELORA_WITH_FFMPEG` | 源码构建 Compose 覆盖配置是否安装 ffmpeg，默认 `false` |
| `ASPNETCORE_URLS` | 指定 Web 监听地址时优先于桌面开关。桌面版默认 `http://localhost:8080`，非桌面版默认 `http://0.0.0.0:8080`。端口被占用时依次顺延 |
| `AELORA_UPDATE_CHECK` | 默认在服务启动后立即检查新版本，随后每 12 小时检查一次。`false` 关闭这两项自动检查，仍可手动检查 |
| `AELORA_UPDATE_URL` | 检查新版本使用的 GitHub Release 接口地址，默认本项目的 `releases/latest`，一般无需修改 |

## Windows / macOS 发行包

从 [Releases](https://github.com/aiqinxuancai/Aelora/releases) 下载对应平台的发行包：

- Windows 使用 `Aelora-win-x64.zip`。解压到可写目录后双击 `Aelora.exe`，程序常驻系统托盘。
- macOS Intel 使用 `Aelora-osx-x64.dmg`，Apple Silicon 使用 `Aelora-osx-arm64.dmg`。最低要求至少为 macOS 15，以当期发行说明中对应架构的实测产物下限为准。

打开 DMG 后，将 Aelora 拖到「应用程序」，弹出镜像，再双击已安装的应用。使用 ad-hoc 签名的版本如果在首次打开时被阻止，请先对照 Release 的 `SHA256SUMS.txt` 检查包的校验和，然后在「系统设置 → 隐私与安全性」点「仍要打开」。发行包自带 .NET 和 aria2，macOS 也包含所需动态库。

### 从 Aria2Fast Web 桌面版升级

首次改用 Aelora 时，请从 [Releases](https://github.com/aiqinxuancai/Aelora/releases) 手动下载对应发行包。Windows 先退出旧程序，再把旧 `Aria2Fast Web` 目录中的 `data/` 复制到新 `Aelora.exe` 所在目录，保留配置与历史记录。macOS 将 `/Applications` 中的旧应用替换为 `Aelora.app`，如果 `~/Library/Application Support/Aelora` 尚不存在，Aelora 会自动继续使用 `~/Library/Application Support/Aria2Fast.Web`。后续 Aelora 版本可照常使用应用内自动更新。

关闭浏览器后，Windows 通过系统托盘、macOS 通过菜单栏继续运行，也可再次双击打开界面。

桌面版支持自动更新（见 [桌面集成 · 版本与自动更新](DESKTOP.md#版本与自动更新)）。手动升级时先安全退出程序。Windows 替换程序文件并保留 `data`。macOS 替换「应用程序」中的应用，默认数据仍在 `~/Library/Application Support/Aelora`，下载在其下的 `downloads`。可以从设置中心或菜单栏打开这两个目录。

旧 macOS 应用包的数据目录会自动迁移使用：如果 `~/Library/Application Support/Aelora` 尚不存在，而 `~/Library/Application Support/Aria2Fast.Web` 存在，Aelora 会继续使用旧目录；两个目录都存在时优先使用新目录。旧 macOS 平铺版的数据仍在解压目录的 `data/` 中，退出旧程序后可将其内容复制到新数据目录，或使用 `AELORA_DATA_DIR` 指向旧目录。迁移或移动应用后，如果之前开了自启，请在新应用的设置中心关闭再开启一次，以更新启动路径。其他部署也可以使用数据目录变量指定固定位置。

仍在使用已核验的旧发行包时，可在终端运行 `xattr -dr com.apple.quarantine "<解压目录>"` 清除包内各文件的隔离标记，并建议将程序放到 `~/Applications`，以便登录项运行。

桌面版默认仅本机访问。手机访问请先设置访问密码，再开启「设置中心 → 桌面与启动 → [局域网访问](DESKTOP.md#局域网访问)」。开机自启、桌面快捷方式和端口占用处理见 [桌面集成](DESKTOP.md)。

## 公网访问与安全

- 默认无需密码，开放到公网或不信任网络前请务必在「设置中心」或通过 `AELORA_PASSWORD` 设置访问密码。
- 公网访问请使用 HTTPS 反向代理，并尽量限制访问来源。
- 不要对外公开 Aria2 RPC 端口。
- 配置文件包含服务密钥，请保护好数据目录或数据卷；设置页面会向浏览器返回可编辑的密钥。
- 账号为单管理员，不提供多用户隔离。

## 下载调优

「设置中心 → 下载设置」提供 BT TCP / DHT UDP 端口、HTTP 连接与分片、BT 连接上限、总上传/下载限速、DHT 和 PEX 等选项。

- 总上传/下载限速保存后立即生效，已有任务也会生效；其他调优参数保存后，需要在节点管理中重启本地服务。
- 配置随应用数据持久化，不要手动编辑启动时生成的 `aria2.conf`。
- 默认同时下载 3 个任务、HTTP 8 连接 / 8 分片、BT 最多 128 个连接；已保存的全局参数优先。
- HTTP 分片对 BT 无效；没有人做种的资源，调整参数也无法保证提速。

### 公共 Tracker

公共 Tracker 自动更新默认关闭。只下载公共 BT 资源时，可以开启它并点击「保存并更新 Tracker」，默认每天从 [ngosang/trackerslist](https://github.com/ngosang/trackerslist) 精选列表更新。

- 最多支持 5 个列表来源，接受 HTTP / HTTPS / UDP Tracker，去重后最多保留 100 个。
- 下载列表时使用设置中的网络代理；失败时保留上次有效缓存，一小时后重试。
- 手动 Tracker 与自动列表合并，种子自带的 Tracker 不会被删除。
- 更新只影响后续新任务，已有任务不会自动修改；关闭此功能后请重启本地服务。
- **PT 私有种子不要开启公共 Tracker。**

### 连接诊断

「连接诊断」显示 RPC 状态、实际参数、本机监听端口、Tracker 更新状态，以及活跃 BT 任务的连接数、做种连接数和下载速度。它不进行公网探测，本机正在监听并不代表外部可达。

Docker 默认映射 16888 TCP / UDP。修改设置中的端口后，请同步修改 `compose.yaml` 的端口映射，并按网络环境配置路由器端口转发和防火墙。

## 资源搜索源

「探索番剧」页顶部可以在「番剧日历」和「资源搜索」之间切换。番剧详情里的「在其他下载源中搜索」会带上作品名直接搜索，用来补充 Mikan 上没有的资源。

搜索包含 Mikan 时，结果上方以海报列出名称匹配的 Mikan 番剧（超过 6 部可展开），点开后的窗口与番剧日历相同，可以查看字幕组更新、按字幕组订阅和 AI 评析。Mikan 在搜索中列出、但详情页无法打开（返回 404）的作品，窗口中只提供「全部字幕组」的番剧 RSS 订阅。Mikan 的资源与其他站点的结果一起按发布时间排列。

在「设置中心 → 资源搜索源」中可以：

- 启用或停用 Mikan、ACG.RIP、Nyaa、动漫花园、末日动漫（前四个默认启用）。Mikan 使用「下载设置」中「Mikan 站点」选中的站点。
- 为每个站点填写镜像或反向代理地址，支持带路径前缀，例如 `https://mirror.example/dmhy`；留空使用官方地址。
- 添加 Torznab 索引器（Prowlarr / Jackett），填写 Torznab 地址、API Key 和分类（5070 为动漫），可先点「测试连接」确认。

所有请求都通过「网络代理地址」发出。本应用**不内置**绕过 Cloudflare 等人机验证的功能；某个站点触发验证时，搜索结果会提示原因，请改用镜像，或在 Prowlarr / Jackett（可搭配 FlareSolverr）中接入该站点。

搜索结果旁的「＋ 订阅」会把这次搜索的 RSS 地址转为普通订阅，之后可以和其他订阅一样设置过滤规则、目录和 AI 分目录。Torznab 订阅地址中不保存 API Key，由服务器在请求时自动补上；备份和 OSS 同步中下载记录的 API Key 也会被隐藏。删除索引器后，用它创建的订阅将无法再获取数据。

### 服务端预取种子

「设置中心 → 下载设置 → 订阅与网络」中的「由服务端经代理预取种子文件」默认开启。它适用于 `.torrent` 链接、Torznab 下载链接，以及标注为 `application/x-bittorrent` 的订阅附件。Web 服务通过网络代理读取并校验种子，再通过 `aria2.addTorrent` 提交，aria2 只添加 BT 下载任务。

- 站点返回错误页面或损坏的文件时直接报错，不会创建无效任务。
- 下载链接跳转到磁力链（Prowlarr / Jackett 常见）时，自动改用磁力链。
- Web 服务连不上站点时，改由下载节点直接下载，并在活动记录中提示。

Mikan 种子始终由服务端预取，不受此开关影响。

## Mikan 站点

「设置中心 → 下载设置 → 订阅与网络」中的「Mikan 站点」是一个列表，每行一个，只填协议和域名（可带端口），默认为 `https://mikanime.tv` 与 `https://mikanani.me`。旧版本的「Mikan 源站地址」和「种子备用站点」会自动合并成这个列表。

服务启动时在后台经网络代理检测每个站点，选用最靠前的可访问站点，通常 1 秒左右完成（每个站点最多等待 10 秒）；修改站点或网络代理并保存后会再次在后台检测，只改其他设置不会。访问 Mikan 时直接使用选中的站点，不会逐次检测，也不会因为某次请求失败而换站；只有检测尚未完成时（刚启动或刚修改设置的几秒内），请求才会等它的结果。站点中途无法访问时，在设置页点「重新检测」（会先保存设置）即可改用其他站点。设置页显示每个站点的检测结果；所有站点都不可访问时暂时使用第一个，并在活动记录中提示。

选中的站点用于所有 Mikan 请求：

- 番剧日历、详情、更新角标、资源搜索与 Mikan RSS（包括用其他 Mikan 地址保存的订阅）。
- 海报：由 Web 服务经网络代理获取后提供给浏览器，浏览器不直接访问 Mikan；只接受 JPEG、PNG、GIF、WebP。
- 种子：先从选中的站点下载，失败、超时或返回的不是种子时，保留路径和查询参数依次尝试列表中的其他站点；全部失败时分别显示原因。新建任务、订阅任务和旧失败任务的「重试」都按此处理，保存后无需重启。

## 管理订阅

- **订阅名称**可以留空，保存时根据订阅源生成：Mikan 订阅用作品名（字幕组订阅再加上字幕组），搜索类订阅用「关键词 · 站点」，其他订阅用 RSS 标题，读不到时用站点域名。
- **海报**：来自 Mikan 的订阅在卡片左侧显示番剧海报；没有 Mikan 作品但已被媒体库匹配的订阅显示媒体库海报。
- **删除订阅**会弹出确认窗口。对本机订阅，可开启「同时删除有归属记录的本机文件」，清理已识别的下载及同名字幕、NFO。未完成的任务会先停止，相关任务从下载列表移除，变空的子目录一并清理。已登记的文件在 aria2 重启或下载列表清理后仍可识别。归属记录缺失时，弹窗会自动展开「选择旧文件」，可在订阅的下载目录及其子目录中核对和勾选要删除的文件，与订阅历史同名的文件优先显示。当前目录支持全选、仅选视频、仅选非视频、仅选字幕和清空选择。远程节点上的文件请在对应节点管理。
