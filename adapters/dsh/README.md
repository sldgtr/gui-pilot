# GUI Pilot · DSH 原生插件

[English](README.en.md) · MIT

直接在 Cordis 注册 23 个 Windows 桌面、Chromium 和 Windows Sandbox 工具。无需 npm 依赖、MCP 中转或编译。**插件包不含宿主。**

Node.js 20 可用 `cdp_targets` 列出页面。`cdp_snapshot` 和 `cdp_act` 需要全局 `WebSocket`，请用启用了该功能的 Node.js 22 或更高版本运行插件。

1. 在已登录的 Windows x64 桌面，从 [GUI Pilot Releases](https://github.com/sldgtr/gui-pilot/releases) 下载 `GuiPilot.Host.exe`，保存到 `%LOCALAPPDATA%\GuiPilot\app\host\` 并启动。也可在 GUI Pilot 源码根目录运行 `powershell.exe -File .\scripts\install.ps1` 安装登录任务。宿主内置 .NET 8。
2. 解压本插件，在 PowerShell 将下面示例中的配置名和目录替换成自己的。保留解压目录，在插件管理中启用该包。

```powershell
dsh plugin --profile default add "C:\Tools\dsh-gui-pilot"
```

3. 先调用 `gui_status`，再用 `gui_windows` 选窗口，传 `target.hwnd` 调用 `gui_snapshot`，按最新编号操作。截图优先通过 DSH 附件返回，附件不可用时查看本地路径。请勿同时加载同名 MCP 工具。

默认访问 `http://127.0.0.1:38420`，从当前用户的 `%LOCALAPPDATA%\GuiPilot\token` 读取认证信息。连接失败会尝试启动已有的 `GUI Pilot Host` 任务。检查托盘和同一用户的日志目录。沙盒需要 Windows Sandbox 功能及标准宿主目录，自定义目录可设置 `GUI_PILOT_HOME`。

仅在可信会话中启用。工具可读取屏幕、输入、启动程序、执行网页脚本及沙盒命令。截图和日志可能包含隐私。按 Ctrl+Alt+Esc 暂停或恢复。源码测试使用 Node.js 24 运行 `node --test`。
