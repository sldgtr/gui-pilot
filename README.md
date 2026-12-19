# GUI Pilot

Windows desktop automation for MCP clients. Inspect a window, take an annotated screenshot, then act on a control by reference. The default path uses UI Automation or window messages. Chromium debugging and a separate Windows Sandbox desktop are optional.

面向 MCP 客户端的 Windows 桌面自动化工具。先定位窗口，再从标注截图中选取控件编号进行操作。默认使用 UI 自动化或窗口消息，也支持 Chromium 调试和独立的 Windows Sandbox 桌面。

**Trust boundary · 权限范围**  
Only connect trusted clients. Tools can read visible data, launch programs and send real input. Screenshots and logs may contain private information. Keep the local token and configuration backups private.  
只接入可信客户端。工具能读取屏幕内容、启动程序和发送真实输入。截图和日志可能包含隐私，请妥善保管本地令牌与配置备份。

## Quickstart · 快速开始

- Windows 10 x64 build 19041 or later, or Windows 11 x64. Use a signed-in interactive desktop with Windows PowerShell 5.1 and Task Scheduler.  
  Windows 10 x64（内部版本 19041 起）或 Windows 11 x64，需已登录的交互桌面、Windows PowerShell 5.1 和任务计划程序。
- Verified build tools · 已验证的构建工具 — .NET SDK 6.0.428 (`net6.0-windows10.0.19041.0`), Node.js 24.15.0 on PATH. No npm install. NuGet restore may need network access.  
  请将 Node.js 加入 PATH，无需安装 npm 包。首次还原 NuGet 依赖可能需要联网。
- The host bundles .NET 6, a legacy runtime outside support. Review this dependency before deployment.  
  宿主自带已结束支持的 .NET 6 运行时，部署前请评估风险。

### Downloads · 按需下载

Get the host once from [Releases](https://github.com/sldgtr/gui-pilot/releases/latest), then pick one adapter per client. Adapter archives omit the executable. Extract each into a permanent directory. Run the indicated command from that directory. Preview without --apply first.

从发布页下载一次宿主，再按客户端选适配包。各包不含宿主，请解压到固定目录，在解压目录运行对应命令。首次可去掉 --apply 预览。

| Client 客户端 | Download 下载 | Setup 接入 |
|---|---|---|
| Windows x64 | [GuiPilot.Host.exe](https://github.com/sldgtr/gui-pilot/releases/latest/download/GuiPilot.Host.exe) | Save and run in 保存并启动于 `%LOCALAPPDATA%\GuiPilot\app\host` |
| Codex | [gui-pilot-codex.zip](https://github.com/sldgtr/gui-pilot/releases/latest/download/gui-pilot-codex.zip) | `node scripts/setup-harness.mjs --harness codex --skill --apply` |
| Claude Code | [gui-pilot-claude-code.zip](https://github.com/sldgtr/gui-pilot/releases/latest/download/gui-pilot-claude-code.zip) | `node scripts/setup-harness.mjs --harness claude --skill --apply` |
| OpenCode | [gui-pilot-opencode.zip](https://github.com/sldgtr/gui-pilot/releases/latest/download/gui-pilot-opencode.zip) | `node scripts/setup-harness.mjs --harness opencode --skill --apply` |
| Cursor | [gui-pilot-cursor.zip](https://github.com/sldgtr/gui-pilot/releases/latest/download/gui-pilot-cursor.zip) | `node scripts/setup-harness.mjs --harness cursor --apply` |
| DSH | [dsh-gui-pilot.zip](https://github.com/sldgtr/gui-pilot/releases/latest/download/dsh-gui-pilot.zip) | `dsh plugin --profile default add "C:\Tools\dsh-gui-pilot"` |

For ZIP installs use the extracted MCP server. For DSH replace the profile and folder, then enable the native bundle. Alternatively use `@deepseek-ai/dsh-mcp-client` with a stdio adapter. Enable only one route. Restart the MCP client and try `gui_status` followed by `gui_windows`.

ZIP 安装使用解压目录内的 MCP 脚本。DSH 请替换配置名和路径，在插件管理中启用原生插件，也可用上述 MCP 客户端接入 stdio，二选一。重启 MCP 客户端，依次调用 `gui_status` 和 `gui_windows`。

### Source install · 源码安装

Run in PowerShell as the desktop user. This publishes the executable, registers or updates the limited interactive **GUI Pilot Host** logon task and checks health. Replace codex with another client name as needed.

用当前桌面用户在源码根目录执行。安装脚本发布宿主，注册或更新普通权限登录任务并检查健康状态。可把 codex 换成其他客户端名。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
node scripts/setup-harness.mjs --harness codex
.\scripts\setup-harness.ps1 -Harness codex -Skill -Apply
```

`--harness all` previews all clients by default. `--apply` updates the four MCP configs. DSH always prints manual instructions. `--skill` copies skills for Codex, Claude and OpenCode. Backups of changed files go to `%LOCALAPPDATA%\GuiPilot\config-backups`. Restore the printed backup to its original path to undo an update. For a custom source install set `GUI_PILOT_HOME` before installing and configuring.

默认预览全部客户端，`--apply` 会修改四份 MCP 配置，DSH 始终只打印说明。`--skill` 可为前三种客户端复制技能。已有文件在修改前备份到上述目录，回滚时按输出路径复制回原位。自定义源码安装目录时请先设置 `GUI_PILOT_HOME`。

| Harness | Default file 默认配置 |
|---|---|
| codex | `~/.codex/config.toml` |
| claude | `~/.claude.json` |
| opencode | `~/.config/opencode/opencode.json` |
| cursor | `~/.cursor/mcp.json` |

Use `--config` with one client for strict JSON or simple Codex TOML. Merge complex TOML and JSON with comments manually. For a Claude project use the command below. The bundled Claude plugin is an alternative to writing a config.

指定单个客户端后可用 `--config` 选择标准 JSON 或简单的 Codex TOML。复杂 TOML 和带注释的 JSON 请手动合并。下例配置 Claude 项目，也可单独加载随包提供的 Claude 插件。

```powershell
node scripts/setup-harness.mjs --harness claude --config .mcp.json --apply
```

## Controls · 操作约定

Use `target.hwnd` with `gui_snapshot`, then pass a fresh `ref` to `gui_click` or `gui_read`. Coordinates default to window-relative physical pixels. Verify the result with another snapshot. `gui_window` sends asynchronous requests for `minimize` (without activation) and `close` (`WM_CLOSE`, which may prompt to save). Check `gui_windows` afterwards.

用 `target.hwnd` 指定窗口，调用 `gui_snapshot` 后把最新的 `ref` 传给 `gui_click` 或 `gui_read`。坐标默认是窗口内的物理像素，操作后重新截图核实。`gui_window` 的 `minimize` 请求非激活最小化，`close` 发送 `WM_CLOSE`，可能弹出保存提示。两者均为异步请求，请用 `gui_windows` 确认结果。

### Foreground control · 前台接管

On the main desktop, `mode: "auto"` uses background actions. For `mode: "input"` and `gui_window` with `action: "focus"`, GUI Pilot checks the on-screen warning and cancel button, then counts down for at least two seconds. A known caller can continue on the same window during a 28-second lease. Missing caller labels, a different window or an expired lease require another countdown. Caller labels are self-reported. Set `GUI_PILOT_CALLER` or send `X-GuiPilot-Caller` to identify the client.

Move the mouse or press a key to interrupt. The default cooldown is five seconds. Double-tap **Esc** during takeover or use the stop button to pause. **Ctrl+Alt+Esc** toggles pause. Clients can end a lease with `gui_release`. Turning off `showOverlay` blocks main-desktop takeover. A request with `allowForeground: false` cannot explicitly take focus or inject physical input.

GUI Pilot watches background control actions for unexpected activation and pointer movement. Detection is best effort. Windows can deny focus restoration, and an application may already have processed an action. Inspect the result before retrying, especially after `outcome_unknown`. Avoid simultaneous desktop automation tools.

默认的 `auto` 走后台。主桌面上，`input` 模式或 `gui_window` 的 `focus` 操作开始前会检查提示条和取消按钮，至少倒数两秒。已标明来源的调用者在同一窗口连续操作时，最后一次操作结束后 28 秒内可沿用接管状态。换窗口、来源不明或超时会重新预告。来源由客户端通过 `GUI_PILOT_CALLER` 或请求头 `X-GuiPilot-Caller` 自报。

移动鼠标或按键可打断接管，默认冷却 5 秒。接管时连按两次 **Esc** 或点停止按钮可暂停，**Ctrl+Alt+Esc** 暂停或恢复。`gui_release` 主动结束接管。关闭提示后，主桌面不允许前台接管。单次调用传 `allowForeground: false` 可禁止主动聚焦和物理输入。

后台控件操作会监测异常激活和指针移动。短暂变化可能漏检，Windows 也可能拒绝恢复原窗口。操作有可能已经生效，遇到 `outcome_unknown` 等错误时先检查结果，不要直接重试。

Merge these settings into `%LOCALAPPDATA%\GuiPilot\config.json` and restart the host. 将以下设置合并到该配置文件后重启宿主。

```json
{ "showOverlay": true, "policy": { "allowForegroundInput": true, "userYieldCooldownMs": 5000 } }
```

## Troubleshooting · 故障排查

The main host requires **127.0.0.1:38420**. Only sandbox mode accepts a different port. Identify the listener before changing anything. If another application owns the port, reconfigure it. Check `%LOCALAPPDATA%\GuiPilot\logs` and the task path. If the client cannot find Node, use the full path returned below.

主桌面端口固定，只有沙盒模式允许改端口。先查监听进程，若由其他程序占用，请调整该程序配置。再核对日志和任务路径。客户端找不到 Node 时，填写查到的完整路径。

```powershell
Get-NetTCPConnection -LocalPort 38420 -State Listen | Select-Object LocalAddress, OwningProcess
(Get-ScheduledTask -TaskName 'GUI Pilot Host').Actions
(Get-Command node.exe).Source
```

## Uninstall · 卸载

Remove the client entry and close connected clients first to prevent automatic re-registration. Verify the task path above before running these commands. Delete only your dedicated install folder afterwards. Review any remaining data in `%LOCALAPPDATA%\GuiPilot` before deleting it, especially backups.

先移除客户端条目并关闭已连接的客户端，避免任务自动重建。核实上述任务路径后执行下面的命令，再删除专用安装目录。清理数据目录前请检查备份，需要回退时先恢复原配置。

```powershell
Stop-ScheduledTask -TaskName 'GUI Pilot Host'
Unregister-ScheduledTask -TaskName 'GUI Pilot Host' -Confirm:$false
```

[Architecture · 架构](docs/DESIGN.md) · [Verification · 验证](docs/REPORT.md) · [MIT License](LICENSE)
