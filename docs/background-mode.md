# 后台模式与工作时防睡眠

关闭窗口并驻留托盘时，应用仍可接收 OpenCode 通知（见[系统托盘与后台常驻模式](notifications-and-tray.md#4-系统托盘与后台常驻模式)）。防睡眠是独立设置，默认开启，不要求窗口可见或已打开某个会话。

- **何时保护**：启用后立即查询当前 OpenCode 服务，随后每 10 秒查询，单轮限时 5 秒。依次检查活跃会话、后台任务和 QoL `pty_spawn` 终端（`api/experimental/persistent-pty`）；仅 `running`、未被 kill 且 `tool.retainOnExit == true` 的终端算工作，普通 UI 终端及已退出的保留终端不保护睡眠，不检查 automation。任务或终端接口返回 404 时各自暂停探测 5 分钟，SSE 重连立即重新探测；其他错误仍视为不确定。SSE 工作事件（含 `persistent-pty.added/updated/removed`）会加快查询；断开 SSE 不会暂停 HTTP 查询。
- **何时释放**：空闲、查询超时或服务短暂不可达时，已持有的请求保留到距最近一次确认工作的查询开始满 60 秒。期间再次确认有工作会延长保护。关闭设置、换连接或退出应用会立即释放。
- **Windows 行为**：保护只阻止系统自动空闲睡眠。每次确认工作时一次性重置系统空闲计时；空闲释放时也在清除并关闭电源请求后重置一次，避免累积空闲时间导致立即睡眠。关闭设置、退出或查询失败释放时不重置。仅使用 `ES_SYSTEM_REQUIRED`，不设置 `ES_CONTINUOUS` 或 `ES_DISPLAY_REQUIRED`，不重置屏幕的关闭计时，也不阻止手动睡眠。
- **排查**：`logs/runtime.log` 的 `source=SleepGuard` 记录 `HoldAcquired`、`HoldReleased`（`reason=idle|poll-failed|disabled|disposed`）、每段连续查询失败仅一次的 `PollFailed`（正常查询后重新启用记录）及 Win32 错误码。HTTP 状态警告带固定模板 `endpoint`；不记录普通轮询、会话 ID、查询参数或终端命令等数据。
