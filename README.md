# T3 GUI Pilot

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

Run from the source root in PowerShell as the intended desktop user. The installer publishes a single executable, registers or replaces the **T3 GUI Pilot Host** logon task (`Interactive`, `Limited`), starts it and checks its health. The second command prints configuration only.

在源码根目录用目标桌面用户的 PowerShell 执行。第一条命令发布单文件宿主，注册或更新当前用户的普通权限登录任务，启动后检查健康状态。第二条只打印配置。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
node .\scripts\migrate-configs.mjs
```

Default install · 默认安装位置 — `%LOCALAPPDATA%\GuiPilot\app`. Set `$env:GUI_PILOT_HOME` before both commands or pass `-InstallRoot` to both PowerShell scripts (`--install-root` for Node). Use a dedicated directory. `-InstallSkill` copies the optional skill into `skill\gui-pilot` under that directory.

自定义位置时，两条命令运行前统一设置 `$env:GUI_PILOT_HOME`，或给两个 PowerShell 脚本都传 `-InstallRoot`（Node 用 `--install-root`）。请选择专用目录，安装时可加 `-InstallSkill` 将技能文件复制到安装目录下的 `skill\gui-pilot`。

## MCP stdio · 接入客户端

Merge the generated entry into your client's server list. For clients with a form, use `node` as the command and the absolute path as a single argument. Replace the example path below. Restart the client, call `gui_status`, then `gui_windows`.

把生成的条目合并到客户端已有的服务器列表。表单式客户端填写命令 `node`，将脚本绝对路径作为一个参数。下方路径仅作示例。重启客户端后依次调用 `gui_status` 和 `gui_windows`。

```json
{
  "mcpServers": {
    "desktop-control": {
      "command": "node",
      "args": ["C:\\Tools\\GuiPilot\\mcp\\server.mjs"]
    }
  }
}
```

For TOML clients such as Codex · 使用 TOML 的客户端可按此填写

```toml
[mcp_servers.desktop-control]
command = "node"
args = ['C:\Tools\GuiPilot\mcp\server.mjs']
```

**Optional migration · 可选迁移**  
Preview one existing file with `--config` (strict JSON, `opencode.json` or simple Codex TOML with single-line arguments). Only `--t3` discovers T3 Antigravity profiles. Add `--apply` to write after review. Backups go to `%LOCALAPPDATA%\GuiPilot\config-backups`. PowerShell equivalents are `-Config`, `-T3` and `-Apply`.

用 `--config` 预览单个已有配置文件，支持标准 JSON、`opencode.json` 和参数写在单行的简单 Codex TOML。只有 `--t3` 才查找 T3 的 Antigravity 配置。确认预览后追加 `--apply` 才会备份并写入。复杂 TOML 或带注释的 JSON 请手动合并。

```powershell
node .\scripts\migrate-configs.mjs --config .\client.json
node .\scripts\migrate-configs.mjs --t3
```

## Controls · 操作约定

Use `target.hwnd` with `gui_snapshot`, then pass a fresh `ref` to `gui_click` or `gui_read`. Coordinates default to window-relative physical pixels. Verify the result with another snapshot. `gui_window` sends asynchronous requests for `minimize` (without activation) and `close` (`WM_CLOSE`, which may prompt to save). Check `gui_windows` afterwards.

用 `target.hwnd` 指定窗口，调用 `gui_snapshot` 后把最新的 `ref` 传给 `gui_click` 或 `gui_read`。坐标默认是窗口内的物理像素，操作后重新截图核实。`gui_window` 的 `minimize` 请求非激活最小化，`close` 发送 `WM_CLOSE`，可能弹出保存提示。两者均为异步请求，请用 `gui_windows` 确认结果。

`mode: "auto"` is the default. Explicit `mode: "input"` or window action `focus` can interrupt the user. `allowForeground: false` vetoes either request. To disable both on the main desktop, merge the following into `%LOCALAPPDATA%\GuiPilot\config.json` and restart the host. Pause or resume via **Ctrl+Alt+Esc** or the tray menu.

默认使用 `auto`。显式选择 `input` 或 `focus` 可能打断用户，单次调用传 `allowForeground: false` 可拒绝这两种操作。要在主桌面禁用两者，将下列内容合并到上述配置文件并重启宿主。可用 **Ctrl+Alt+Esc** 或托盘菜单暂停和恢复。

```json
{ "policy": { "allowForegroundInput": false } }
```

## Troubleshooting · 故障排查

The main host requires **127.0.0.1:38420**. Only sandbox mode accepts a different port. Identify the listener before changing anything. If another application owns the port, reconfigure it. Check `%LOCALAPPDATA%\GuiPilot\logs` and the task path. If the client cannot find Node, use the full path returned below.

主桌面端口固定，只有沙盒模式允许改端口。先查监听进程，若由其他程序占用，请调整该程序配置。再核对日志和任务路径。客户端找不到 Node 时，填写查到的完整路径。

```powershell
Get-NetTCPConnection -LocalPort 38420 -State Listen | Select-Object LocalAddress, OwningProcess
(Get-ScheduledTask -TaskName 'T3 GUI Pilot Host').Actions
(Get-Command node.exe).Source
```

## Uninstall · 卸载

Remove the client entry and close connected clients first to prevent automatic re-registration. Verify the task path above before running these commands. Delete only your dedicated install folder afterwards. Review any remaining data in `%LOCALAPPDATA%\GuiPilot` before deleting it, especially backups.

先移除客户端条目并关闭已连接的客户端，避免任务自动重建。核实上述任务路径后执行下面的命令，再删除专用安装目录。清理数据目录前请检查备份，需要回退时先恢复原配置。

```powershell
Stop-ScheduledTask -TaskName 'T3 GUI Pilot Host'
Unregister-ScheduledTask -TaskName 'T3 GUI Pilot Host' -Confirm:$false
```

[Architecture · 架构](docs/DESIGN.md) · [Verification · 验证](docs/REPORT.md) · [MIT License](LICENSE)
