---
name: gui-pilot
description: 控制 Windows 桌面应用与 L4 独立工位。适用于后台读取窗口、截屏、查找控件、点击和输入，以及通过 CDP 操作本机 Chromium 页面。
---

先调用 `gui_status`，确认宿主在线。若自动启动失败，检查当前用户的 GUI Pilot Host 登录任务或手动启动 GuiPilot.Host.exe。用 `gui_windows` 定位，尽量通过 `target.hwnd` 或 `target.windowRef` 锁定一个窗口。用 `gui_snapshot` 获取控件编号，按 `ref` 发出动作，再用新快照或 `gui_read` 核实结果。新快照后使用新编号。坐标默认是窗口内物理像素，屏幕坐标明确写 `space: "screen"`。

日常用 `mode: "auto"`。网页或 Electron 已开放本地调试端口时，优先使用 `cdp_targets`、`cdp_snapshot`、`cdp_act`。自绘界面尝试 OCR、按目标文本定位或指定窗口坐标。后台组合键依赖目标程序对窗口消息的支持，要读取结果确认生效。

后台动作无效时（如游戏/自绘窗口不响应后台消息），可直接使用 `mode: "input"` 切前台物理输入（会短暂抢占焦点/鼠标）。可用 Windows Sandbox 时，也可把目标设为 `workstation: "sandbox"`。

`allowForeground: false` 会拒绝 `input` 和 `focus`，主桌面还受 `policy.allowForegroundInput` 限制。`gui_window` 的 `minimize` 请求非激活最小化，`close` 发送 WM_CLOSE，可能触发保存提示。用 `gui_windows` 核实结果。

遇见 `paused_by_user` 即停止动作，告知用户可用悬浮条「恢复」、Ctrl+Alt+Esc 或托盘菜单恢复（前台接管期间用户连按两下 Esc 也可急停）。遇见 `user_yielding` 表示用户正在操作鼠标或键盘，系统已自动让权冷却（默认 5 秒），不要立即重试抢焦点。密码框、密码管理器及支付窗口交给用户亲自操作。读取截图失败时保留具体错误，按窗口重新定位。
