# GUI Pilot

[![CI](https://github.com/sldgtr/gui-pilot/actions/workflows/ci-release.yml/badge.svg)](https://github.com/sldgtr/gui-pilot/actions/workflows/ci-release.yml)

[English](./README.md) · [安全说明](./SECURITY.md) · [Releases](https://github.com/sldgtr/gui-pilot/releases)

**让 Agent 在后台操作 Windows 应用，把鼠标留给你。** 你可以继续在当前窗口写东西，让 Agent 去另一个窗口读表单、选控件或填文字。默认通过 Windows UI 自动化和窗口消息操作。部分程序不响应后台消息，截图也可能让最小化窗口恢复显示。

![GUI Pilot 后台 UIA 标注与操作实录](./assets/demo.gif)

## 从源码试用（Node.js 20 以上，无需安装依赖）

Node.js 20 可用 `cdp_targets` 列出页面。`cdp_snapshot` 和 `cdp_act` 需要全局 `WebSocket`，请用启用了该功能的 Node.js 22 或更高版本运行桥接进程。

~~~sh
git clone --depth 1 https://github.com/sldgtr/gui-pilot.git
cd gui-pilot
node bin/gui-pilot.mjs --help
~~~

## 快速开始

在已登录的 Windows x64 桌面上使用，系统要求 Windows 10 内部版本 19041 或更高，Node.js 20 以上。宿主自带 .NET 8。先预览下载地址和各客户端配置。

```powershell
node bin/gui-pilot.mjs
```

以下命令均在仓库目录中运行。默认预览全部客户端，GUI Pilot 只有收到 `--apply` 才会写入。以 Codex 为例，用普通桌面用户执行以下命令。

```powershell
node bin/gui-pilot.mjs setup --harness codex --skill --download-host --apply
node bin/gui-pilot.mjs doctor
```

重启客户端，依次调用 `gui_status` 和 `gui_windows`。doctor 只读检查系统、宿主文件、鉴权健康接口和配置条目，不会启动宿主。看到配置条目后，还要通过客户端实际调用确认连接。

## 选择客户端

`--harness` 可选一个客户端，默认 `all`。下表路径均相对于用户主目录。Codex、Claude Code、Gemini CLI 和 OpenCode 可加 `--skill` 安装技能。单个客户端可用 `--config <路径>` 指定 JSON 或 TOML 文件。

| 客户端 | 参数 | 配置文件 |
| --- | --- | --- |
| Codex | `codex` | `.codex/config.toml` |
| Claude Code | `claude` | `.claude.json` |
| Cursor | `cursor` | `.cursor/mcp.json` |
| Windsurf | `windsurf` | `.codeium/windsurf/mcp_config.json` |
| Gemini CLI | `gemini` | `.gemini/settings.json` |
| OpenCode | `opencode` | `.config/opencode/opencode.json` |

选 `--harness dsh` 会打印按配置档安装的命令和 stdio 设置。请手动安装 [DSH 原生适配器](./adapters/dsh/README.md)，或选 MCP 方式接入，两者只开一条。Codex 也可通过仓库内的[插件清单](./.codex-plugin/plugin.json)加载技能和[本地 MCP 命令](./.mcp.json)，从插件根目录运行，这种方式需另装宿主。

## 安装和回退

- `install-host --apply` 或 `setup --download-host --apply` 会在 `%LOCALAPPDATA%\GuiPilot\app\host\GuiPilot.Host.exe` 缺失时从 GitHub Release v1.3.1 下载。仅遇到 404 时回退到最新稳定版，版本可能较旧。安装器限制 HTTPS 来源，有 SHA256SUMS.txt 就校验，已有 EXE 保持原样。新宿主以当前用户普通权限注册交互式登录任务 `GUI Pilot Host`。
- 接入时将 Node 桥接程序复制到应用目录，清理临时缓存不影响运行。用 `GUI_PILOT_HOME` 自定义专用程序目录，用户数据仍在 `%LOCALAPPDATA%\GuiPilot`。覆盖前的文件保存在 `config-backups`，回退时按需恢复。复杂 TOML 或带注释的 JSON 可能需要手动合并。
- 离线安装可从 [Releases](https://github.com/sldgtr/gui-pilot/releases) 获取 EXE 和适配器 ZIP。保留解压目录，在其中运行 `node scripts/setup-harness.mjs --harness codex --apply`。从源码安装需要兼容的 .NET SDK，用 `powershell.exe -File .\scripts\install.ps1` 编译并注册宿主，再配置客户端。源码安装脚本可能替换旧版。

## 用控件编号操作

1. 用 `target.hwnd` 或 `target.windowRef` 锁定窗口，调用 `gui_snapshot` 获取带 Set-of-Mark 标注的快照，控件按 `e1` 到 `eN` 编号。
2. 假如“保存”是 `e7`，用同一窗口目标加 `"ref": "e7"` 调用 `gui_click`，再用 `gui_read` 或新快照核对结果。界面变化后重新取编号。
3. 控件列表够用时设 `includeImage: false`，省去反复传图的 Token 开销和坐标猜测。自绘界面可尝试 OCR，已授权的本地 Chromium 调试会话可用 CDP。

## 保留控制权

**Ctrl+Alt+Esc 暂停或恢复。** 显式指定 `mode: "input"` 或请求 `gui_window` 的 focus 操作时，新接管必须先显示至少两秒倒计时。同一已标明来源的调用者操作同一窗口，最后一次操作后 28 秒内可复用租约。来源由客户端自报。移动鼠标或按键会打断接管，默认让权 5 秒。接管时双击 Esc 可暂停，`gui_release` 可主动结束接管。

单次操作传 `allowForeground: false` 可禁止主动聚焦和物理输入。要长期禁用，请把下面设置合并进 `%LOCALAPPDATA%\GuiPilot\config.json` 并重启宿主。

```json
{ "showOverlay": true, "policy": { "allowForegroundInput": false, "userYieldCooldownMs": 5000 } }
```

焦点和鼠标监测可能漏掉瞬间变化。收到 `outcome_unknown` 后先检查结果，避免重复操作。只接入可信客户端。陌生应用建议先用 `workstation_status` 检查 Windows Sandbox，再用 `workstation_start` 启动，把 `target.workstation` 指定为 `sandbox`。来宾系统能联网，有可写共享目录，敏感文件请放在映射范围之外。

## 排障与卸载

检查 `127.0.0.1:38420` 的监听进程、任务执行路径、客户端的 Node PATH 和 `%LOCALAPPDATA%\GuiPilot` 下的日志。不要停止来源不明的监听进程。注册失败时，先检查 PowerShell 策略和任务归属，再手动启动已保存的宿主。

卸载时先移除客户端配置和复制的技能，关闭客户端以防自动注册。核对任务路径后在任务计划程序中停止并注销对应任务，再删除专用安装目录。清理用户数据前检查备份、截图和凭据。

[架构](./docs/DESIGN.md) · [第三方声明](./THIRD_PARTY_NOTICES.md) · [MIT 许可](./LICENSE)
