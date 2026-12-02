# 桌面运行与发布

Windows 和 macOS 在 HTTP 服务监听成功后打开默认浏览器（Windows 开机自启时静默驻留系统托盘，不打断系统登录）。使用实际绑定的端口，通配绑定转换为 localhost。端口占用时依次增加 1，最多尝试 100 个端口；其他错误直接报告（Windows 桌面模式弹出错误提示框并写入 `data/desktop-error.log`）。显式配置 `Kestrel:Endpoints` 时不自动修改端口。

## 单实例与系统托盘

同一数据目录仅允许运行一个实例（通过数据目录内的 `.instance.lock` 与 `.instance.json` 协调）：

- 程序已在后台运行时，再次双击 `Aria2Fast.Web.exe` 或桌面快捷方式，会直接用默认浏览器打开当前运行实例的地址并立即退出，避免重复启动或本地 aria2 端口冲突。
- Windows 桌面模式下自动常驻系统托盘，无命令行黑框：左键点击托盘图标打开界面，右键菜单提供打开界面、复制访问地址、打开下载/数据目录、开关开机自启、创建桌面快捷方式、重启本地 Aria2 以及安全退出程序；系统关机或注销时也会自动触发优雅退出以保存下载会话。

## 设置中心的桌面集成

设置中心的「桌面与启动」提供：

- **开机自动启动**：Windows 直接写入当前用户 Run 注册项（以 `--autostart` 参数启动主程序，不依赖已弃用的 VBScript / Windows Script Host），登录后静默驻留托盘；macOS 使用用户 LaunchAgent，下次登录生效。
- **创建桌面快捷方式**：Windows 通过原生 COM `IShellLinkW` 直接创建带应用图标的 `.lnk`（不调用 PowerShell 或 `wscript.exe`）；macOS 创建无终端窗口的 `.app` 启动器。
- **打开下载目录 / 打开数据目录**：在资源管理器或访达中直接打开本地目录。
- **退出程序**：优雅停止后台服务并保存 aria2 会话。

关闭浏览器不会结束服务。移动程序或数据目录后应重新创建快捷方式，并关闭再打开自启。升级新版本时，先从托盘菜单或设置中心退出程序，覆盖程序文件并保留 `data` 目录即可。macOS 系统可能要求允许后台项目。

Docker 不打开浏览器，也不显示桌面选项与托盘，相关 API 同时拒绝操作。其他无桌面部署可设置 `ARIA2FAST_DESKTOP=false`。目前仅 Windows、macOS 支持桌面集成。

## 发布方式

在 Windows .NET 10 下实际尝试 Native AOT 编译，出现 JSON 反射及 Aliyun OSS SDK AOT/裁剪警告。产物启动时在 `StateStore.Clone` 抛出 `Reflection-based serialization has been disabled for this application`，当前代码不能直接可靠地 AOT 发布。

桌面 Release 改用 `Properties/PublishProfiles/Desktop.pubxml`：自包含单文件、不裁剪、不开启 AOT，运行无需另装 .NET；Windows 目标同时设为 `WinExe`（无控制台黑框）并嵌入多尺寸应用图标。原生运行时依赖由单文件自动解压。`wwwroot`、配置文件、aria2 及其动态库和许可证仍随压缩包提供，因此“单文件”指 Web 主程序，不是整个下载器只有一个文件。

```sh
dotnet publish src/Aria2Fast.Web -c Release -r win-x64 -p:PublishProfile=Desktop -o artifacts/publish
```

macOS 使用 `osx-x64` 或 `osx-arm64`。Docker 保持常规框架依赖发布。

Release 对各平台的发布产物运行接口、下载和端口冲突测试。`tests/desktop_startup.py` 连续占用两个端口，验证最终地址、静态文件、单实例防多开及关闭桌面功能时的 API 拒绝行为。桌面 UI 测试模拟系统操作，不修改测试机器的自启和桌面。
