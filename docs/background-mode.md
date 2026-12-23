# 后台模式与工作时防睡眠

关闭窗口并驻留托盘时，应用仍可接收 OpenCode 通知（见[系统托盘与后台常驻模式](notifications-and-tray.md#4-系统托盘与后台常驻模式)）。防睡眠是独立设置，默认开启，不要求窗口可见或已打开某个会话。

- **何时保护**：启用后立即查询当前 OpenCode 服务，随后每 10 秒查询，核心轮询限时 5 秒。依次检查活跃会话、后台任务和 QoL `pty_spawn` 终端（`api/experimental/persistent-pty`）；仅 `running`、未被 kill 且 `tool.retainOnExit == true` 的终端算工作，普通 UI 终端及已退出的保留终端不保护睡眠。任务或终端接口返回 404 时各自暂停探测 5 分钟，SSE 重连立即重新探测；其他错误仍视为不确定。SSE 工作事件（含 `persistent-pty.added/updated/removed`、`automation.updated`）会加快查询；断开 SSE 不会暂停核心 HTTP 查询。连接时再独立限时读取自动化，`running:true` 同样保护睡眠，404/403 有独立五分钟退避，不破坏先前确认的核心工作。
- **何时释放**：空闲、查询超时或服务短暂不可达时，已持有的请求保留到距最近一次确认工作的查询开始满 60 秒。期间再次确认有工作会延长保护。关闭设置、换连接或退出应用会立即释放。
- **Windows 行为**：保护只阻止系统自动空闲睡眠。每次确认工作时一次性重置系统空闲计时；空闲释放时也在清除并关闭电源请求后重置一次，避免累积空闲时间导致立即睡眠。关闭设置、退出或查询失败释放时不重置。仅使用 `ES_SYSTEM_REQUIRED`，不设置 `ES_CONTINUOUS` 或 `ES_DISPLAY_REQUIRED`，不重置屏幕的关闭计时，也不阻止手动睡眠。
- **排查**：`logs/runtime.log` 的 `source=SleepGuard` 记录 `HoldAcquired`、`HoldReleased`（`reason=idle|poll-failed|disabled|disposed`）、每段连续查询失败仅一次的 `PollFailed`（正常查询后重新启用记录）及 Win32 错误码。HTTP 状态警告带固定模板 `endpoint`；不记录普通轮询、会话 ID、查询参数或终端命令等数据。

## 自动化 S3 定时唤醒

- `AutomationWakeFromSleepEnabled` 默认开启，受 `PreventSleepWhileOpenCodeWorks` 总开关约束。`AutomationShortKeepAwakeMinutes` 默认 3，限定 0–30；`AutomationPreWakeSeconds` 默认 45，限定 15–180。设置页即时保存并展示当前模式、下次执行／唤醒本地时间与只读的交流电源 RTCWAKE 策略。
- 仅 `status:active` 且有 `nextDueAt` 的 `at/every/cron` 自动化参与定时策略。距最早执行时间不超过短阈值时保持系统唤醒；长定时不增加防睡眠请求，用 `CreateWaitableTimerExW` / `SetWaitableTimerEx` 在执行前缓冲时间设置**正值 UTC FILETIME**。MCP `event` 触发器不参与定时策略，但其实际运行仍算工作。
- 定时器触发立即持有 120 秒唤醒宽限并唤起轮询；真实工作出现后接管为正常防睡眠保护。工作结束仍遵循原有 60 秒工作证据宽限；空闲且下个定时较远时释放保护、保留下一次唤醒定时器。关闭自动化唤醒／总开关、断开来源或退出时撤销定时器，退休回调不能重新持有保护。
- 需要设备、固件与 Windows 支持 S3 及唤醒定时器，FluentCode 和 OpenCode 必须在后台继续存活。应用**不会主动进入睡眠**，仅允许 Windows 按空闲策略睡眠，也不修改电源计划、不提权。交流电源 `RTCWAKE` 的 `0/1/2` 分别如实展示「禁用／启用／仅限重要」；后两者不是同一个状态，普通 FluentCode 定时器在「仅限重要」下可能无法唤醒。电池策略由 Windows 独立决定。
- 日志只有固定 `WakeTimerArmed/WakeTimerFired/WakeTimerCancelled/WakeTimerFailed` 转换及数字错误码，不写自动化名称、目录、提示或命令。原生 wait 注册在取消后排空，随后关闭 timer／wait handle，不创建长期等待线程。

## 开机自动启动与静默托盘

- **系统所有权**：MSIX 清单声明默认关闭的 `desktop:StartupTask`（`TaskId="FluentCodeStartupTask"`，`Enabled="false"`）；实际开启／关闭状态完全由 Windows `Windows.ApplicationModel.StartupTask` 维护，不在 `settings.json` 复制开关。若被任务管理器或系统策略禁用，设置页“开机自动启动”如实展示对应原因。
- **静默启动到托盘**：`AppSettings.StartInTrayOnAutoStart` 默认为 `true`（旧配置无缝继承）。仅在冷启动激活类型为 `ExtendedActivationKind.StartupTask`、偏好开启且托盘图标可用时，启动直接隐藏到系统托盘而不调用 `Window.Activate()`；后台照常初始化 OpenCode 连接（自动拉起 WSL 与服务）、监听通知与防睡眠。用户随后从托盘、开始菜单、通知或 `opencode://` 链接再次激活时，主窗口正常显示。
- **后台退出判定**：当主窗口处于托盘隐藏态时，仅在 `RunInBackground` 从 `true` 显式切换为 `false` 时才退出应用，避免开启静默开机自启但关闭“关闭窗口后在后台运行”时被其他设置保存误退出。
