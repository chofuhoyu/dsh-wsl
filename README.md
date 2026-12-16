# DeepSeek Harness (WSL)

把运行在 WSL2 里的 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness)（DSH）放到 Windows 桌面：桌面上只有一个快捷方式，点击后由系统托盘负责启停 WSL 中的 DSH，并用 Edge 的应用窗口（`--app`）打开 Web UI，而不是普通浏览器标签页。窗口使用独立的 Edge 配置目录，没有收藏夹、扩展、标签栏这些容易分心的东西。

> 非 DeepSeek 官方项目。项目里的 DSH 图标取自本机安装的 DeepSeek Harness 应用，仅用于保持一致的桌面体验。

## 功能

- **桌面快捷方式 + 系统托盘**：桌面图标取自 DSH 桌面端自带的高清图标，并带橙色 `WSL` 角标；单实例运行，再次双击快捷方式会唤起已有托盘实例。
- **启动即时反馈**：双击图标后立刻在接下来 DSH 窗口将打开的那块显示器中央显示启动卡片（不会抢走当前窗口的焦点），先告诉你“正在启动 WSL 中的 DSH”，再依次显示“正在连接 WSL…”“正在检查并更新 DSH…”“正在 WSL 中启动 DSH 服务…”“正在等待 DSH 就绪…”“DSH 已就绪，正在打开窗口…”。不用干等 Edge 窗口出现，也不用怀疑有没有点到图标。**不会把 DSH 窗口强制送到某块副屏**：Edge 会保存应用窗口上次的位置和大小，下次启动直接按这个用户自己选定的位置打开，启动卡片也显示在同一块显示器上；首次没有可用记录时，窗口位置交给 Windows/Edge 决定（默认主屏），卡片跟随该显示器。窗口出现后卡片自动消失。启动失败时卡片会保留错误原因（点击关闭，15 秒后也会自动关闭）；开机后台启动（`--background`）不会显示卡片。
- **重新打开窗口更可靠**：关闭 Edge 窗口后再次点击图标，会等待上一个 Edge 进程完全退出再启动新窗口，按上次保存的位置和大小打开并带到前台，确认页面加载完成；如果窗口停留在 `127.0.0.1` 的加载转圈页，会自动刷新恢复。若检测到 WSL 里的 DSH 进程仍在但 HTTP 已无响应（常见于关闭窗口后重开），会自动重启 DSH、重新获取地址并在原来的位置打开新窗口，而不是把一张永远加载不出来的页面留给用户。
- **左键点击托盘**：打开 DSH 窗口；如果 DSH 尚未运行则先启动。窗口已存在时聚焦已有窗口，不重复开窗口。
- **现代化的右键菜单**：自绘的圆角浮层会跟随 Windows 明暗主题和显示器 DPI 缩放，用状态徽标、图标按钮、开关和可展开的工具区代替旧式系统菜单；整帧离屏合成、原子更新，展开或收起「工具与日志」不会闪烁；支持方向键、`Tab`、`Enter`、`Esc`。功能保持完整：
  - 打开 DeepSeek Harness
  - 重启 / 停止 DSH 服务
  - 检查 DSH 更新（运行中会停止、更新、重启并重新打开窗口）
  - 启动时自动更新 DSH（默认开启）
  - 开机时在后台启动（只启动托盘，不自动拉服务）
  - 查看托盘日志 / DSH 服务日志 / 数据目录 / 配置文件
  - 重新创建桌面快捷方式
  - 退出（停止 WSL 中的 DSH 并关闭 DSH 窗口）
- **始终使用最新 DSH**：每次启动托盘或点击托盘启动时，先对照 npm 的 `@deepseek-ai/dsh@latest`。有新版就先更新再启动；更新检查失败时回退到已安装版本，不阻塞离线使用。
- **自包含运行时**：Windows 端是单个自包含 exe（不需要安装 .NET 运行时），WSL 辅助脚本内嵌在 exe 里。WSL 中会自动准备托管的 Node.js（官方包 + SHA256 校验）、npm 全局前缀、pnpm 和 DSH，全部放在用户目录，不需要 sudo，也不动系统包。
- **类似原生桌面端**：Edge 使用 `--app=<DSH URL> --user-data-dir=<独立目录>` 启动，只显示一个简洁应用窗口，类似原生 DSH 桌面端的单窗口体验。
- **无翻译弹窗**：在独立 Edge 配置中关闭“提供页面翻译”选项，英文页面在中文 Windows 上打开时不再弹出翻译提示。
- **安全边界**：DSH 只监听 WSL 内的 `127.0.0.1`，Windows 通过 WSL2 localhost 转发访问；托盘只停止自己 PID 文件记录并校验过启动时间的 DSH 进程，不影响你自己在 WSL 里手动启动的其他 DSH。

## 前置条件

- Windows 10/11 x64
- 已安装 WSL2 和至少一个 Linux 发行版（默认使用 WSL 的默认发行版）
- 已安装 Microsoft Edge（`msedge.exe`）
- 首次运行能访问 npm registry 和 `nodejs.org`
- WSL 内有 `bash`、`curl`、`tar`、`sha256sum`、`base64`（主流发行版都自带）

当前托管 Node.js 使用 Node 26 LTS 系列（例如 v26.15.0），满足 DSH 0.3.x 的 `^24.22.3 || >=26.13.1` 要求。

## 安装

### 从仓库安装

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```

脚本会把 exe 复制到 `%LOCALAPPDATA%\Programs\dsh-wsl\DshWslTray.exe`，并在桌面创建 `DeepSeek Harness (WSL).lnk`，然后启动。

可选参数：

| 参数 | 作用 |
|---|---|
| `-NoLaunch` | 安装后不立即启动 |
| `-Autostart` | 同时在“启动”文件夹创建 `--background` 快捷方式 |
| `-ExePath <path>` | 指定要安装的 exe（默认用仓库里的发布产物） |
| `-Uninstall` | 停止托盘、删除桌面/启动快捷方式和安装目录（保留 WSL 数据） |

### 从 GitHub Release 安装

先把 [install.ps1](install.ps1) 下载到本地再执行（避免直接 `iex` 远程脚本）：

```powershell
iwr https://raw.githubusercontent.com/chofuhoyu/dsh-wsl/main/install.ps1 -OutFile $env:TEMP\dsh-wsl-install.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File $env:TEMP\dsh-wsl-install.ps1
```

脚本会自动下载最新 Release 里的 `DshWslTray.exe`。也可以直接下载 Release 中的 exe 运行；安装后在托盘菜单中选择“重新创建桌面快捷方式”即可。

## 使用

1. 双击桌面上的 **DeepSeek Harness (WSL)**。
2. 接下来 DSH 窗口将打开的显示器中央会立刻出现启动状态卡片，并随启动阶段更新；随后 DSH 的 Edge 应用窗口会按上次保存的位置和大小（首次则跟随 Edge/Windows 的默认位置）直接打开，卡片自动消失。你可以随时把窗口拖到任意显示器并调整大小，下次启动会记住。托盘图标也会出现（Windows 11 可能把它收进 `^` 隐藏图标区，可以拖出来固定）。
3. 首次启动会准备 WSL 运行时并安装 DSH，可能需要一两分钟；之后几秒即可打开。开机后台启动的托盘不会显示卡片，首次手动打开时才显示。
4. 点击托盘图标打开或聚焦 DSH 应用窗口；右键托盘进行启停、更新、退出等操作。
5. 关闭 Edge 应用窗口只会关闭窗口，WSL 中的 DSH 仍在运行（托盘仍在）。下次点击托盘会在该位置重新打开。如果 DSH 的 HTTP 服务此时已经无响应，托盘会自动重启服务并重新打开页面。要真正停止服务，用“停止 DSH 服务”或“退出（停止 WSL 中的 DSH）”。

### 命令行控制

同一个 exe 也带了一些控制命令，会通过本地命名管道发给正在运行的托盘：

| 命令 | 作用 |
|---|---|
| `DshWslTray.exe` | 默认：如果没有托盘则启动并打开；如果已有托盘则唤起窗口 |
| `DshWslTray.exe --background` | 没有托盘时只启动托盘，不启动 DSH、不打开窗口 |
| `DshWslTray.exe --show` | 打开 / 聚焦 DSH（等同左键点击托盘） |
| `DshWslTray.exe --stop` | 停止 WSL 中的 DSH（托盘继续运行） |
| `DshWslTray.exe --restart` | 重启 DSH |
| `DshWslTray.exe --update` | 检查并更新 DSH |
| `DshWslTray.exe --exit` | 停止 DSH 并退出托盘 |
| `DshWslTray.exe --create-shortcut` | 创建/刷新桌面快捷方式后退出 |
| `DshWslTray.exe --enable-startup` | 创建开机后台托盘快捷方式后退出 |
| `DshWslTray.exe --disable-startup` | 删除开机后台托盘快捷方式后退出 |

## 配置

配置文件位于 `%LOCALAPPDATA%\dsh-wsl\settings.json`，首次运行自动生成。修改后从托盘退出并重新打开本应用使其生效。

```json
{
  "port": 3080,
  "profile": "web",
  "autoUpdateOnStart": true
}
```

| 字段 | 默认值 | 说明 |
|---|---|---|
| `distro` | 不写 = WSL 默认发行版 | WSL 发行版名，例如 `"Ubuntu-24.04"` 或 `"archlinux"` |
| `port` | `3080` | DSH Web 在 WSL 内监听的端口，也是 Windows 访问的端口。若本机已有程序占用该端口，改这里 |
| `profile` | `"web"` | DSH profile；`desktop` 是 Electron 保留名，不能用 |
| `workspace` | 不写 = WSL 的 `$HOME` | DSH 启动时的工作目录，必须是 WSL 内的绝对路径 |
| `autoUpdateOnStart` | `true` | 启动时是否检查并更新到 npm 最新版 |

## 数据位置

| 内容 | 位置 |
|---|---|
| Windows 托盘与设置 | `%LOCALAPPDATA%\dsh-wsl\` |
| 托盘日志 | `%LOCALAPPDATA%\dsh-wsl\logs\tray.log` |
| Edge 独立配置目录 | `%LOCALAPPDATA%\dsh-wsl\edge-profile\` |
| WSL 托管 Node.js | `~/.local/share/dsh-wsl/node/` |
| WSL 托管的 DSH / pnpm | `~/.local/share/dsh-wsl/tools/` |
| WSL 服务日志 | `~/.local/share/dsh-wsl/logs/dsh-web.log` |
| DSH 自己的 profile、会话、凭证 | WSL 的 `~/.dsh/`（沿用你已有的数据） |

DSH 服务日志里包含本次进程的启动 token，不要公开分享。

## 工作原理

1. Windows 端是 .NET 10 WinForms 托盘程序（单文件、自包含、win-x64），托盘右键菜单是自绘的现代浮层 `TrayMenuForm`，不再使用系统默认的 `ContextMenuStrip`；菜单以分层窗口呈现，展开工具区时整帧更新位置、尺寸和像素。`scripts/dsh-wsl.sh` 作为嵌入资源随 exe 发布。
2. 启动时托盘把辅助脚本写到 WSL 的 `~/.local/share/dsh-wsl/bin/dsh-wsl`，然后按需要调用 `prepare`、`check`、`start`、`status`、`stop`。
3. `prepare` 会：
   - 如托管 Node 不存在或不满足版本要求，从 `nodejs.org` 下载官方 linux-x64/arm64 包并校验 SHA256，解压到用户目录；
   - 用托管 npm 将 `@deepseek-ai/dsh@latest` 安装/更新到 `~/.local/share/dsh-wsl/tools`；
   - 如缺少 pnpm，也装到同一前缀，方便 DSH 插件管理。
4. `start` 使用 `setsid`/`nohup` 在后台启动 `node <dsh>/lib/bin.js --profile web --host 127.0.0.1 --port 3080 --no-open`，记录 PID、启动时间、日志偏移，并由 `status` 从本轮日志中解析带 token 的 `dsh web: http://127.0.0.1:3080/?token=...` 地址。
5. 托盘拿到 URL 后，用 Edge 的 `--app=<url>` 和独立 `--user-data-dir` 启动窗口。启动前读取 Edge 独立配置中保存的 `app_window_placement`，把用户上次选定的位置和大小通过 `--window-position` / `--window-size` 传给 Edge（没有可用记录时只给默认大小，位置交给 Windows/Edge 决定）；窗口出现后不再用 `SetWindowPos` 强行移动它。启动卡片按同一份保存位置选择显示器。后续点击托盘时通过窗口标题和进程名定位这个窗口并置前。
6. `stop` 只向 PID 文件里记录且启动时间匹配的进程组发送 SIGTERM，等待其退出后再清理状态。托盘退出时会先关 Edge 应用窗口，再停止 DSH。

## 已知限制

- **这不是 PWA 安装**：用的是 Edge 的 `--app` 应用窗口，没有地址栏和标签栏，但不是通过 Edge“安装应用”生成的独立 PWA；外观上仍是一个 Edge 窗口。
- **首次准备需要联网**：会下载约 30 MB 的 Node.js 和 DSH 的 npm 依赖。npm registry 不可达时，已安装过 DSH 的情况下会继续用旧版本。
- **DSH 仍处于 developer preview**：上游可能有破坏性变更。当前版本按 DSH 0.3.x 的 Node engines 要求准备运行时；如果未来上游提高 Node 要求，需要更新 `scripts/dsh-wsl.sh` 里的 `NODE_CHANNEL` / `NODE_MIN_VERSION`。
- **升级可能在启动时花一些时间**：按“始终使用最新”的设计，更新发生在服务启动前；运行中手动更新会短暂停止并重启 DSH。
- **端口冲突**：Windows 侧发现端口已被其他程序监听时会报错，请在设置里换一个 `port`。WSL 内部若端口被其他进程占用，DSH 会启动失败，日志里会显示原因。
- **Windows 11 托盘图标默认可能折叠**：新图标常被放进 `^` 区，需要手动拖出固定。

## 开发与构建

要求 .NET 10 SDK。

```powershell
dotnet build .\src\DshWslTray\DshWslTray.csproj -c Release
dotnet publish .\src\DshWslTray\DshWslTray.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\publish
```

产物是 `artifacts/publish/DshWslTray.exe`。GitHub Actions 会在每次 push 时构建，并在推送 `v*` 标签时把 exe 和 `install.ps1` 发布到 GitHub Release。

WSL 辅助脚本也可以单独调试：

```bash
bash -n scripts/dsh-wsl.sh
# 在 WSL 中上传后：
~/.local/share/dsh-wsl/bin/dsh-wsl prepare --update
~/.local/share/dsh-wsl/bin/dsh-wsl check
~/.local/share/dsh-wsl/bin/dsh-wsl start --port 3080 --profile web
~/.local/share/dsh-wsl/bin/dsh-wsl status
~/.local/share/dsh-wsl/bin/dsh-wsl stop
```

项目结构：

```text
src/DshWslTray/        C# WinForms 托盘程序
scripts/dsh-wsl.sh     WSL 侧 Node/DSH 管理与进程监督
install.ps1            Windows 安装/卸载脚本
.github/workflows/     构建与 Release 工作流
```

## 与现有项目的关系

开发前调研过一些相近项目，例如 [liyu34/dsh-wsl-tray](https://github.com/liyu34/dsh-wsl-tray)、[fancr-code/dsh-tray-launcher](https://github.com/fancr-code/dsh-tray-launcher)、[Binaryinject/dsh-tray](https://github.com/Binaryinject/dsh-tray) 等。它们分别覆盖了 WSL 托盘、Windows 托盘或浏览器应用窗口等部分需求；本项目按“WSL2 + Edge 应用窗口 + 独立配置目录 + 托盘启停/退出 + 自动使用最新 DSH”的组合重新实现，不修改 DSH 源码，也不要求把 DSH 安装成 DSH 插件。
