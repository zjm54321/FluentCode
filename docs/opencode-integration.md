# OpenCode 协议集成指南

本文档全面描述 FluentCode 与 OpenCode / opencode-qol 后端之间的通信契约，包括 HTTP REST 接口、SSE 事件流、认证与数据安全、交互仲裁门（Gate）、离线浏览器协议、Windows CUA 以及 PTY 终端流传输。

展示契约以 **OpenCode QoL v2.4.4-qol.1 / oh-my-opencode-slim 3.0.8 / Billion Context 0.1.218** 为准，继续兼容 v2.2.5 的后台通知、计划模式提醒和会话工具输出。沿用 OpenCode V2 与现有 PTY 协议，不新增调用或委派通道。

---

## 定时自动化（OpenCode v2.6.7）

左侧「子智能体」卡片条状列表、主页按需切换视图与命令面板入口见 [automations.md](automations.md)。

- 客户端契约核对 `packages/schema/src/automation.ts`、`packages/protocol/src/groups/automation.ts` 与服务端 handler。`GET/POST api/experimental/automation` 列表／创建；`GET/PATCH/DELETE api/experimental/automation/{automationID}` 读取／更新／删除；`POST .../{pause,resume,run}` 控制。除删除严格要求 `204` 外，响应均为 `{ data }`。列表支持 `sessionID`、`directory`；所有 ID 和查询值独立 URL 编码。
- `OpenCodeAutomationInfo` 保留 `projectID`、可选 `sessionID`、trigger/action、状态、运行次数、输出与原始 JSON state；`time.created/updated` 投影为 `CreatedAt/UpdatedAt`。所有 UTC 时间同时接受 epoch 毫秒数字与 ISO-8601 字符串；非法／超范围时间拒绝为脱敏协议错误。prompt 目标在线格式为 `action.to = { session }` 或 `{ subagent, model? }`，不是 action 的平铺字段。
- 创建的 `expires/timeout` 是服务端解析的字符串，state 为 JSON。PATCH 缺省字段不发送，`ClearExpires/ClearTimeout` 发 `false`，`ResetState` 发 JSON `null`。客户端沿用认证、有限超时与不重试约定；后续工作台的显式变更仍须经现有交互 Gate，传输结果未知时不得自动重放。
- HTTP 不授予 MCP event watch 创建／更新权限：此类操作仍要求本地会话中的 automation 工具授权。事件触发器只展示／读取，不参与 Windows 定时唤醒策略。
- 全局后台监测在会话、job、工具 PTY 原有防睡眠证据之外读取自动化。运行中的自动化即活动工作；自动化 `404/403` 使用独立五分钟能力退避，SSE 重连清除，不影响原有活动工作防睡眠。

## 首页返回与会话性能

- 首页隐藏时只维护目录、标题和操作目标；会话/状态事件合并为待刷新标记，返回首页才投影列表。空白新会话的项目选择器继续读取最新目录。
- 从其他标签返回首页时保留有结果的筛选；空结果的归档、项目或搜索筛选清回全部活动会话。任何空结果筛选均提供「查看全部会话」；设置覆盖层与首页透明度同步落定，行退出最多等待 1 秒。
- 会话数据缓存保持每窗口 600 行 / 12 MiB、总计 48 MiB 的估算上限。最新一页过大时保留预算内连续的最新消息，不跳过超大的末条消息；截断尾部只是视觉预览，仍须权威刷新后恢复历史游标。
- CUA 与浏览器在每次接入（含 SSE 重连）优先所选根标签，后台接入起点按各自来源管理器间隔 100 ms；关闭、撤销来源会取消等待。后台标签不因选择变化而分离，协议、授权与旧连接清理屏障保持不变。
- 浏览器原生表面移动/分离中的 COM 或非法父级异常仅记录错误类型；移动成功后才发布可输入的显示页面。

## Windows 桌面操控（CUA，方案 1）

- 要求服务端支持 `opencode.qol.cua` v1（OpenCode QoL v2.4.4-qol.8 起）。复用当前认证和精确 `location[directory]` 路由；客户端拥有 Windows 助手，服务端不启动助手、不增加监听端口。
- `POST api/rpc/opencode.qol.cua/{attach,heartbeat,detach,pull,respond}` 使用 `{"input": {...}}` / `{"output": ...}`。`attach` 带 `protocolVersion:1, sessionID, directory`，返回服务端签发的 `connectionID` 与 `acceptedMethods`；响应即就绪屏障。心跳每 10 秒，服务端租期 30 秒。不存在协议时安静停用，仅在 SSE 重连后再次探测。
- **先订阅再 attach**，仅从现有 `/api/event` 扇出 `rpc.opencode.qol.cua.control`。按 `connectionID` 与 `sessionID` 同时过滤 `command / cancel / detached`。`command` 只唤醒 `pull`，`commandID` 在执行前去重；响应和截图不走 SSE。只有已打开、服务端已确认且目录精确的**根会话标签**可附着；查看子智能体不创建 CUA 附着。
- 设置 `OpenCodeCuaEnabled` 与 `OpenCodeCuaAllowSystemInput` 均默认关闭。后者独立限制 `activate / show / launchApp / pressKey / sendKeyEvent / typeText / paste / scroll`、`useSystemInput: true`，以及 `performAction` 的 `Window.*`、`Transform.*`、`Dock.*`（前缀不区分大小写）；这些操作在启动或调用助手前被拒绝。本机许可不代替 OpenCode `cua` / `cua_system_input` 权限。
- 禁用系统输入时，后台修改操作在 FluentCode 位于前台时尝试持有 Windows 前台切换锁；其他应用位于前台时，最多等 600 毫秒寻找 120 毫秒的输入空档。目标应用仍可能自行激活。焦点变化诊断只记录固定操作名和锁状态，不记录窗口或进程标识。
- `OpenCodeCuaKeepDisplayAwake` 默认开启，仅启用 CUA 且有实际 CUA 指令执行时请求 `DisplayRequired`，与全局 `SystemRequired` 分离。活动跨所有已打开的根标签汇总（只看各 peer 的实际执行态 `Running`，不因历史应用授权把后续非 CUA 编码/检索轮次绑住）。最后一次 CUA 指令结束后保持 60 秒以衔接相邻操作间的模型思考间隙；新 CUA 指令到达取消冷却，急停（没有其他活动根标签）、关闭设置或来源/页面退出立即释放。正常释放后一次性重置显示空闲计时，不保留线程唤醒状态。此保护针对自动熄屏及其锁屏，不解锁桌面，不阻止手动 Win+L，也不能覆盖独立强制的安全锁屏策略。
- CUA 与浏览器复用来源级 `/api/event`，切换会话不会重建订阅。CUA 重连使用进程级 `clientInstanceID` 和同一 peer 的上次 `replaceConnectionID`，旧版拒绝这两个可选字段时回退到原有 v1 请求。暂时的心跳故障会在租约内重试；重新接入不重放旧操作。
- 自动恢复同一连接配置时保留打开的标签，在服务验证后重载所选会话与列表。已同步到前端的未发送草稿随原标签恢复，未同步的输入则保留为只读；切换连接配置或账号时旧标签及草稿仍只读，不移交给新账号。
- `getApp` 读取助手提供的原生应用授权标识，在返回任何句柄前用 stock `ContentDialog` 请求「仅本次会话允许 / 记住并允许 / 拒绝」，默认按钮是拒绝，未显示、超时或拒绝均关闭访问。AUMID 按大小写匹配；没有 AUMID 时用忽略大小写的完整可执行路径。绝不用名称或图标认证，也不因共用宿主路径把不同 AUMID 的应用视为同一个应用。持久授权原子写入数据目录 `cua-app-grants.json`，设置可逐项或全部撤销。所有会话临时授权和不透明句柄在连接结束时清除。
- 原生助手固定为 `deepseek-harness dsh-v0.3.0-rc.2` / `5cbf6b8d614020bb10f4c1343b0f26c61a40767f`。启动前验证 `CuaRuntime/cua-runtime-manifest.json` 的每个文件字节数及 SHA-256，将完整负载复制到可写数据目录 `CuaRuntime/<manifest SHA-256>` 并再次核验，绝不直接从 WindowsApps 启动。清单提供本机完整性校验，不是签名。命名管道限制当前用户，UTF-8 无 BOM JSONL 有界传输，响应上限 8 MiB。
- 25 个公开操作映射到原生协议；`findApps / paste / drag / getState` 的宿主资源预算由客户端填写。原生发现结果的 `name` 映射为 `displayName`，原生授权、图标和额外动作字段不回传。能力报告 `appLevelAccessibility:false, keyboard:["window"]`；系统输入能力反映本机设置。截图验证 PNG / canonical Base64，并将 `window-pixels` 标记归一为 `screenshot-pixels`；**编码数据不得超过 5 MiB**，其它 JSON 结果不得超过 512 KiB。坐标基于当前连接最新窗口观察和截图映射；绝对坐标必须先截图。
- 活动根标签的左侧栏默认只在执行操作时显示「桌面操控」和「急停」；打开「全部」可查看空闲授权或已急停状态。急停立即取消本机工作，发送原生 `cancel`、排空对应响应、调用 `releaseHeldInputs`、发送 `close` 等待 `closed`，关闭管道和连接器 stdin EOF 并核实退出。关闭管道也释放后台窗口消息的按键。随后在现有 `OpenCodeInteractionGate` 租约下尝试服务端中断，未知结果保留 `OutcomeUnknown`，不自动重发。清理或分离未确认时如实提示。急停后同一标签不自动重连，需关闭并重新打开；SSE 取消与断开同样释放输入，重连必须重新选择和观察应用。

---

## 1. 服务发现与认证模型

FluentCode 支持灵活的服务连接方式，并采用标准协议与安全认证。

### 1.1 服务地址规范
- **BaseUrl** 为 OpenCode 服务根地址，例如 `http://localhost:4096`。
- 客户端在发起请求时自动拼接 `api/...`。如果配置的 BaseUrl 末尾包含 `/api` 或 `/api/`，客户端会自动剥离末尾字段，杜绝 `/api/api` 冗余路径。
- BaseUrl 必须是合法的绝对 HTTP/HTTPS URL，不允许在地址中携带嵌入式 userinfo、query 参数或 fragment 锚点。

### 1.2 认证模式（Authentication Mode）
| 模式 | 描述 | 请求头行为 |
|---|---|---|
| **None** | 免密本地服务 | 不发送任何认证请求头 |
| **Basic** | 标准 HTTP 基本认证 | 发送 `Authorization: Basic Base64(username:password)` |
| **Bearer** | 共享令牌或配对链接 | 发送 `Authorization: Bearer <Secret>` |

- **安全要求**：凭据仅在每次请求发出时写入请求的 `Authorization` 头，绝不写入全局 `DefaultRequestHeaders`、日志、URL 查询参数或未捕获的异常信息中。
- **禁止自动重定向**：内置 `HttpClient` 强制设置 `AllowAutoRedirect = false`，防止 3xx 重定向时凭据意外泄漏到第三方主机。

### 1.3 一次性配对链接（V2 Pairing Link）
当用户粘贴后端生成的一次性配对链接后，在连接表单中点击“连接 OpenCode”，客户端本地解析端点与授权凭据，通过显式 GET 请求完成兑换，并在验证通过后经 Windows DPAPI 加密写入配置。未点击连接前不会自动发起网络请求。如果兑换后需要放弃，可点击“放弃配对结果”。

### 1.4 生成配对链接与二维码（`POST api/pair`）
“连接其他设备”（设置 › 账号与连接，以及连接浮层）向当前已连接的服务要一个一次性配对码，并显示链接与二维码。

- **请求**：`POST api/pair`，无请求体，带当前连接的认证头；响应 `{ "code", "expires_in" }`（秒）。配对码只接受 `A-Z a-z 0-9 _ -`，有效期必须在 1 秒到 24 小时之间，否则按协议错误处理。
- **链接**：`<origin>/auth/connect/<code>`。显示前一律经 `OpenCodePairingService.Parse` 复核，FluentCode 只显示它自己会接受的链接。
- **origin 规则**：远程连接用已配置的服务 origin；WSL 连接提供这台电脑的 `127.0.0.1:<端口>`，以及有默认网关的网卡的局域网 IPv4（仅 http）；SSH 连接只有隧道的本地端口。三者都可以改填自定义地址。服务地址带路径前缀时无法组成有效链接，只能自定义。客户端不探测地址是否可达；WSL 服务要让其他设备访问，需要在 WSL 里运行 `opencode service set hostname 0.0.0.0`（该命令会先停止服务），再运行 `opencode service start`。
- **链接的组成**：协议、主机、端口（合称地址），固定路径 `/auth/connect/`，以及一次性配对码。有效期不在链接里：它由服务端记着，界面按 `expires_in` 倒计时。链接里没有密码；对方设备用配对码向 `<地址>/auth/connect/<配对码>` 兑换一次，换到连接凭据后配对码即作废。
- **可编辑的链接框**（规则在 `Services/OpenCode/Pairing/OpenCodePairingLinkEdit.cs`，与界面无关）：
  - 二维码、“复制链接”编码或复制的就是框里的文字（只去掉首尾空白），不做任何改写。框里的文字被改过时，“在这台电脑的浏览器打开”也打开它；没改过时仍用 FluentCode 自己在用的地址。
  - 可用的条件：长度不超过 512，`OpenCodePairingService.Parse` 接受，并且配对码与当前这一个完全相同。地址部分随便改（IP、主机名、端口、http/https），FluentCode 不检查能否访问。
  - 不可用（空、格式不对、配对码对不上）：不显示二维码，“复制链接”和打开不可用，链接框下方用一句话说明；二维码的位置照留，页面不跳。不弹窗，不拦输入。回环地址可用但不显示二维码。
  - 框里的文字与生成的链接不同时显示“恢复原链接”。在“链接使用的地址”里另选一项或改自定义地址，会用新生成的链接替换框里的内容。
  - **换配对码**（点“重新生成”，或过期、交给浏览器之后再生成）：只改过地址的链接，把用户写的地址原样接到新配对码上；其他情况（改坏了、配对码对不上）原样保留文字，说明配对码已重新生成，并给出“恢复原链接”。带旧配对码的文字不会生成二维码。
- **记住改过的地址**（`Services/OpenCode/Pairing/OpenCodePairingAddressMemory.cs`）：关闭对话框时，如果框里是只改了地址的可用链接，就把这个地址（`http(s)://主机[:端口]`，不含路径和配对码）按服务记下来；下次为同一个服务打开时，把它接到新配对码上，状态行照常显示“恢复原链接”。点“恢复原链接”、另选地址后关闭，都会忘掉它；框里的文字不能用时不改动已记住的。存放在数据目录下单独的 `opencode-pairing-address.json`（每个服务一条，最多 32 条，键是不含凭据的端点标识），不进 `settings.json`，所以不会触发重新连接。读回来的内容必须是规范的地址，否则丢弃；配对码和整条链接从不写入。
- **二维码**：只为非回环地址生成；矢量绘制，固定黑码白底，四周留白不少于 4 模块，不随主题或高对比度变色。底板大小固定，链接长短只影响模块大小。
- **生命周期**：每次显式操作（打开对话框、点“重新生成”）发一次请求；不自动重试、不后台续期，过期后显示已过期。关闭对话框或连接变化时取消请求并清空配对码。配对码不写日志、不持久化、不进诊断；复制只在用户点击时发生，并且不进剪贴板历史、不漫游。
- **错误**：401/403 提示重新连接；404/405 提示服务版本不支持；超时与传输失败各有固定文案。不读取错误响应体。
- **未覆盖**：通过隧道的远程访问（CLI 的 `opencode pair --remote`）没有对应的 HTTP 接口，FluentCode 不提供。

---

## 2. 核心 REST API 契约

FluentCode 客户端接入了以下 OpenCode V2 核心端点：

### 实时会话元数据与 UI 响应性

- V2 自动命名及手动重命名均发出 `session.renamed`，数据为 `{ sessionID, title }`；移动会话发出 `session.moved`，数据为 `{ sessionID, location, projectID?, subpath? }`，其中 `location` 是目录字符串。旧 `session.location.selected` 保持兼容。
- 标题与目录属于来源级元数据，在消息工作流缓冲之前立即投影到活动／非活动标签、主页缓存、归档、子智能体树、右侧概况及窗口上下文；托盘后台保留期间同样同步。移动仅更新目录绑定，不清空消息或草稿。重命名同时排队保存标签标题。
- 每会话标题／目录有单调版本栅栏；已接纳 SSE 或本地操作结果在当前连接生命周期内优先于 REST 元数据，旧列表、单会话及历史边界响应不能回滚它们。来源替换及 SSE 重连时清除投影与栅栏，使断线期间遗漏的改名／移动可由重连后的 REST 刷新补齐。
- SSE 每个 UI 调度回合最多排空 64 个事件或 16ms（至少处理一个）；批次投影完成后，以 `DispatcherQueuePriority.Normal` 去重排队续批，让输入、滚动及渲染穿插执行。
- 可见窗口每 1000ms 从后台投递一个极小 UI 探针，最多一个在途。达到 2000ms 未响应时，`runtime.log` 记录 `source=Ui message=UiFreeze durationMs=<整数> queueDepth=<整数>`；持续停滞最多在 5／15／30 秒升级，恢复时记录一次 `UiRecovered` 及总停滞时长。Windows 计时优先使用排除睡眠和休眠的 `QueryUnbiasedInterruptTime`；后台检查本身间隔达到 10 秒时丢弃在途探针，避免把挂起或整个进程的停顿记成 UI 卡死。记录无会话 ID、标题、路径、提示词或凭据。托盘隐藏／窗口不可见时停用计时器，关闭窗口时释放看门狗；窗口可见性仅由 STA 生命周期采样。

| 方法 | 路径 | 主要参数 / 请求体 | 预期响应 | 核心语义与约束 |
|---|---|---|---|---|
| `GET` | `api/location` | 可选 `location[directory]` | `Location.PublicInfo` | 查询工作区状态与运行环境信息 |
| `GET` | `api/agent` | `location[directory]` | `{ location, data: Agent.Info[] }` | 提供智能体身份、模式、颜色与有序权限规则 |
| `GET` | `api/session` | `limit`, `order`, `search`, `project`, `subpath`, `archived`, `parentID`, `directory`, `cursor` | `{ data: Session.Info[], cursor }` | 省略 archived 返回活动与归档；活动首页明确 `archived=false`，归档区明确 `archived=true`，均 `parentID=null`，独立不透明游标 |
| `PATCH` | `api/session/{id}` | `{ archived: true }` / `{ archived: false }` | `204 No Content` | 归档 / 取消归档，分别由 `ArchiveRoot` / `UnarchiveRoot` 的 fail-closed 租约保护 |
| `POST` | `api/session` | `{ parentID?, title?, agent?, model?, location? }` | `{ data: Session.Info }` | 创建新会话 |
| `POST` | `api/session/{id}/fork` | `{}` 或 `{ before: "<messageID>" }` | `{ data: Session.Info }` | 整会话分叉或从指定用户消息之前分叉；由 `ForkSession` fail-closed 租约保护，超时保持 `OutcomeUnknown` 不盲目重试；`400 empty_session` 与 `404` 为明确拒绝。会话固定（`AppSettings.PinnedOpenCodeSessions`）为客户端按服务端身份本地持久化的有序列表（最多 200 条），不走服务端接口，归档会话保留固定状态 |
| `POST` | `api/session/{id}/prompt` | `{ text, files?, agents?, skills? }` | `{ data: Session.Inbox.User }` | **仅代表服务端接纳并排程输入，不代表模型执行完毕** |
| `POST` | `api/session/{id}/interrupt` | 可选 `resume` | `{ interrupted: bool }` | 中断当前正在执行的回合 |
| `GET` | `api/session/{id}/message` | `limit`, `order`, `cursor` | `{ data: Message.Info[], cursor }` | 拉取会话消息快照；支持从旧到新与从新到旧两种序列。打开会话取 `order=desc&limit=30`，第一帧之后用返回的 `cursor` 再取 `limit=100` 的更早一页；此后的刷新取 `order=desc&limit=100`；后台为标签读取时取 `order=desc&limit=30`（见 [架构文档](architecture.md) 第 5.3 节） |
| `GET` | `api/session/{id}/inbox` | — | `{ data: Inbox.Info[] }` | 查询当前排队中尚未处理的输入条目 |
| `GET` | `api/session/{id}/permission` | — | `{ data: Permission.Request[] }` | 查询当前等待用户审批的敏感权限请求 |
| `POST` | `api/session/{id}/command` | `{ name, text }` | `204 No Content` | 执行斜杠命令或自定义扩展指令 |
| `POST` | `api/session/{id}/revert/stage` | `{ messageID }`（不带 `files`，由服务器把该消息之后改动的文件改回去）；用户选了“只撤回消息”时为 `{ messageID, files: false }`（跳过这一次的文件改回，但上一次撤回已改回的文件仍会被服务器改回，见 composer.md） | `{ data: revert }`，其中 `revert = { messageID, snapshot?, files? }` | 把会话撤回到这条消息之前；可以在已有撤回的基础上再往前撤，不需要先清除。会话运行中返回 `409 SessionBusyError`；消息不存在返回 `404 MessageNotFoundError`（查找在改文件之前，会话和文件都没有变化）。`snapshot` 缺失表示目录没有文件快照，`files` 为空 |
| `DELETE` | `api/session/{id}/revert` | — | `204 No Content` | 清除撤回：消息和文件全部恢复。运行中返回 `409` |
| `POST` | `api/experimental/session/{id}/wait` | — | `204 No Content` | 会话不在运行时返回（空闲时立即返回）；服务器不设超时，客户端用一次请求的超时（默认 30 秒）作为上限。实验性接口：没有这个路由的服务器返回的 404 与“会话不存在”的 404 按错误体区分 |

### 服务端产品识别与 QoL 独享功能

`GET api/info` 只返回上游版本号（例如 OpenCode QoL v2.4.4-qol.1 返回 `"version": "2.4.4"`），不能用来区分服务端是不是 OpenCode QoL。客户端在安装连接来源时读取一次 `GET api/plugin`（服务端默认位置），按下面的规则判断，结果只用于显示名称和提示文字：

- **OpenCode QoL**：列表中至少有一个 `id` 以 `opencode.qol.` 开头且 `source.type == "builtin"` 的插件（QoL 把自己的插件编译进服务端）。手动安装的同名插件（`package` / `local` 来源）不算。
- **OpenCode**：列表读取成功，但没有这样的插件。
- **未知**：列表尚未读取或读取失败。此时按普通 OpenCode 显示，不会提示“不是 QoL”。

版本号按服务端报告的原样显示，客户端不拼接 `-qol.N`。

每项 QoL 独享功能是否可用，由它自己的探测结果决定，与产品名称无关：

| 功能 | 探测 | 服务端没有时 |
|---|---|---|
| 模型收藏、自动发现 Billion 地址 | `POST api/rpc/opencode.qol.desktop-bridge/hello` 返回协议版本 1 及 `model.favorites.v1` / `billion.origin.v1` | 入口隐藏 |
| 持久终端 | `GET api/info` 的 `capabilities.persistentPty` | `false`、未声明或读取失败时终端按钮和列表都不显示（未声明或读取失败不会被记住，下次刷新会重新询问）；服务端声明支持但列表读取失败时，显示“暂时无法读取终端列表” |
| 原生卡片设置 | `GET api/plugin` 中 `opencode.qol.native-ui` 为 `active` | “设置 › 原生卡片”分类隐藏（设置值保留）；应用启动后尚未得到回答时同样隐藏，断开连接后沿用最近一次回答 |

Desktop Bridge 的握手结果对应五种状态：已连接、未安装（HTTP 404 或 `rpc.method_not_found`）、版本过旧（协议版本 1 但缺少客户端用到的能力）、版本不匹配（没有共同的协议版本）、无法确认（网络、认证或响应格式错误，不视为未安装）。连接详情“服务”下的 Desktop Bridge 行显示该状态。未安装、过旧或不匹配时，每个服务（按连接端点识别）每种状态在应用运行期间只提示一次，重新连接同一服务不再提示。

### 智能体提及与 OMO 汇报
- Agent.Info 保留 `id`, `name`, `model`, `request`, `system`, `description`, `mode`, `hidden`, `color`, `steps`, `permissions`。`permissions` 是有序的 `{ action, resource, effect }` 规则数组；OMO 的 `permission.task` 在 V2 中映射为 `action: "subagent"`，`resource` 匹配子智能体 ID。当前主智能体的最后一条匹配规则决定候选可见性，动作与资源支持 `*`，`deny` 隐藏，`allow` / `ask` 保留；没有当前主智能体或匹配规则时保留原候选，服务端继续负责授权。只筛选非隐藏的 `subagent` / `all` 智能体，不筛选 Skill，也不硬编码主智能体的允许名单。
- v2.4.4-qol.1 的 Brainstorm（Ideator、Scout、Red-Team）与 Scribe（Doc-Researcher、Drafter、Fact-Checker、Stylist、Typesetter）沿用同一套服务端权限规则和智能体显示名；没有专用图标的成员使用默认图标。
- `task_report` 的参数为 `kind: "progress" | "escalation"` 与经过修剪、非空、最多 2000 字符的 `message`。两个字符串结果仅说明已向主会话排队（可选“未唤醒”）；详情译为中文并保留“主会话尚未确认处理”，不据此确认子任务结束。
- 主会话的合成文本 `<subagent-update id="uuid" kind="progress|escalation">` 包含 `From @agent (session child-id):` 与完整消息，末尾附有 `SLIM_INTERNAL_INITIATOR` 标记。有效更新以“汇报进度 / 上报问题”为行名，后接与子智能体行相同的显示名及消息摘要，复用现有子会话导航，并作为中性提示行折入相邻处理过程分组；不作为回合边界、不改变分组运行 / 终态或成功计数。缺少或异常的 UUID、类型、来源、子会话或闭合标签，以及空白 / 超长消息，回退为同样折入分组的通用内部消息。
- `task_status` / `task_cancel` 同时读取 V2 `sessionID` 和旧 `task_id`，复用已知子会话的智能体 / 标题。缺失、未知、`(unconfirmed)` 或明确不确定的状态不作为终态成功；不根据自由文本推断子任务完成。

### 折叠提醒与指令更新

- `Services/OpenCode/OpenCodeMachineNotice.cs` recognizes persisted messages from the built-in `opencode.plan` and `opencode.goal` plugins. User and assistant messages, including quotations and attachment-bearing goal prompts, keep their existing presentation.
- v2.4.4 Plan enter/leave instructions are persisted by `session.instructions.updated` as `type: "system"`. The Plan row requires `metadata.notice == "instructions"`, the sole source `core/agent`, and the exact plain-text template from `packages/core/src/plugin/plan.ts`. The usual instruction sanitizer still strips other fields; the bounded original text is read from the detail-only field. Combined updates and other instruction text stay generic instruction notices. Legacy v2.2.5 uses the exact `<system-reminder>` enter/leave templates without instruction metadata. The enter template's sole variable is one nonblank directory line; other wording, extra text or incomplete wrappers do not match.
- Goal continuation and `/goal resume` still supply `metadata.source == "goal"`, a nonblank string `goalID`, and no description. These markers identify the notice independently of its wording. The described goal kickoff remains unchanged; the context-only goal reminder is not persisted to the conversation.
- An individual plan enter/leave row is labeled `计划模式提醒`; an individual goal continuation/resume row is labeled `目标续跑`. The body stays in detail, and the individual row button retains AutomationId `OpenCodeMachineNotice`.
- One click pins the existing shared `OpenCodeToolDetailPopup`; hover preview, keyboard activation and Escape use that surface's existing behavior. The full original text is preserved verbatim and shown as plain text only in detail. No server message, request or execution state is changed.
- Recognition participates in the existing snapshot fingerprint and retained-window lifecycle: changed classification replaces the old entry; offscreen history retains the notice data needed to project a group or merged row without changing the accepted messages.
- `system` 消息的有界指令正文以 `The Code Mode tool catalog has changed.` 开头时，显示为“Code Mode 工具目录更新”。可识别的命名空间、工具和技能变更以简短摘要及结构化详情呈现；未知变更仍保留原文。悬停或点击复用工具详情浮层，普通文件指令仍使用原有查看方式。
- 目录更新、普通指令（例如 `core/date` 或 `AGENTS.md`）、计划提醒、目标续跑、加载技能、切换模型／智能体、上下文压缩，以及仅精确匹配的中断／重启后继续提示，均可折入“已处理”。紧邻首个处理步骤之前的提示按原顺序放在展开列表顶部；处理过程之间及末尾的提示仍在各自的原位置。不改变处理组首步骤、展开记忆、时长或成功／出错计数。用户消息、回合结束、正文及其他可见边界不被跨越；未识别的 `system` / `synthetic` 正文照常显示。
- 没有折入处理组时，单条继续使用自己的行和操作；连续多条合为一个 30px 行。仅目录更新显示“Code Mode 工具目录已更新”，仅普通指令显示“指令已更新”和来源，同类提示显示该类名称，混合提示显示“系统更新与提醒”和各类短标签。右侧显示最后一条记录的可切换时间；悬停或点击共享详情，按原顺序查看所有记录的精确时间、类型、摘要／结构化变更及可查看的原文。合并只影响行的呈现，消息键、原始快照和分页顺序不变。

### 后台完成通知、图片与视频

- v2.4.4 将 shell、subagent、image、video、codemode 的 `synthetic` 完成正文统一封装为 `<background-result kind="…" …>…</background-result>`；客户端结合 `metadata.source` 核对类型，显示净正文，不展示封装标签。v2.2.5 的 `<shell>`、`<subagent>`、`<image>` 仍可读取。用户触发“转入后台”的通知首尾措辞不变，项目列表另外支持 `- codemode: Code Mode script`；没有可确认的发起行时，只显示这次转入后台，不把历史通知当成仍在运行的证据。
- `generate_image`（v2.2.5 名为 `experimental_image_generate`）的输入为 `prompt`、可选 `path`、可选 `images`（1–8 个，待修改的原图或风格参考，请求中不区分）和可选 `model`；调用立即返回，`metadata` 为 `{ path: 不带扩展名的路径, model, jobID }`。工具行名为“生成图片”（带 `images` 时为“带参考图生成”），目标是“文件名 · 提示词首行”，摘要带模型名。调用返回不等于图片已生成：未收到通知时显示“已在后台开始”，给模型的说明只在“原始数据”保留。
- 图片通知为 `{ source: "generate_image", jobID, state, path }` 与 `<background-result kind="image" id="jobID" state="…">…</background-result>`；旧 `source: "experimental_image_generate"` 和 `<image>` 也可识别。视频工具 `generate_video` 的通知使用 `kind="video"` 与 `source: "generate_video"`，显示“生成视频（后台）”，详情为净正文（包括服务端返回的保存路径），不自动预览。Code Mode 的工具名仍为 `execute`，后台任务使用 `kind="codemode"`、`source: "codemode"` 与 `jobID`，显示“脚本执行（后台）”；普通同步 `execute` 仍显示“运行代码”。视频和脚本关联调用后由通知更新状态、正文；仅收到发起回执时不算成功。Code Mode 内层目录也识别 `automation.create/list/pause/resume/delete`，只翻译展示，不调用。
- 取消不是失败。`cancelled` 的行是中性的灰色“已取消”：名称与目标用次要文字色（`TextFillColorSecondaryBrush`），图标用第三级文字色（`TextFillColorTertiaryBrush`），没有红色底和边框、没有“失败”前缀、没有错误图标，详情里没有红色错误条，分组头也不计入“出错”。只按结构化信号判断：通知的 `state` 为 `cancelled`（或 `canceled`），或图片调用自身的 `error.type` 为 `aborted`（用户在调用返回前停止了回合）；不看正文措辞。`error` 仍是整行红色的“失败”。
- 同一规则也用于其他报告 `cancelled` 的后台任务：后台终端（`shell`）与插件后台任务的调用行和完成通知行同样显示灰色“已取消”（终端若带退出码，写作“已取消 · 退出码 N”，不标红）。子智能体不变：取消的子智能体仍是琥珀色的“已取消”通知，发起行按失败计。`killed`（已终止）、`interrupted`（已中断）、`timeout`（超时）以及其他工具被中断的调用仍按失败显示。
- 图片路径只取自 `completed` 通知正文第一行 `Image request finished. Saved image: <绝对路径> (<provider/model>).`：外层 `id` 须与 `jobID` 相同，路径须是绝对路径、不含控制字符、扩展名为 `.png` / `.jpg` / `.webp` / `.gif` 之一，且去掉扩展名后等于 `metadata.path`。任一条不满足时通知照常显示，但不带图片，不猜扩展名。
- 图片在详情浮层里显示（悬停预览、点击打开大图），走与其他工具图片相同的会话文件读取：打开详情时才读取，离开即取消，上限 10 MiB，读取失败在图片下方说明原因。通知按 `jobID` 关联原调用：两者相邻时只保留调用行，它显示终态和图片；中间隔了回答时通知另起一行“图片生成（后台）”。
- 其余新增呈现：`acp_read_original_image`“查看原图”（目标为消息引用，摘要为尺寸与大小，图片取自输出中 `Local copy:` 的绝对路径）、`task_reply`“答复子智能体请求”、`codegraph_codegraph_explore`“探索代码关系”；`marketplace_inspect`、`session_diff`、`ast_grep_search`、`ast_grep_replace` 补充了目标与摘要（`session_diff` 的摘要规则见下一节）。摘要只来自已核实的输出形态，认不出时留空。工具名 `native_ui` 在工具行和会话记录里显示为“原生卡片”。

### 会话工具（session-reader 插件）

`session_list`、`session_read`、`session_diff` 来自 OpenCode QoL 内置的 `opencode.qol.session-reader` 插件。它的输出是写给模型看的文本，客户端从中解析出工具行的目标、摘要和专用详情。两代插件同时支持，按输出文本本身区分，不看服务端版本号：

| | 0.1.2（v2.2.5-qol.2） | 0.2.0（v2.2.5-qol.4、v2.4.4-qol.1） |
| --- | --- | --- |
| `session_read` 抬头 | `# 标题` 后空一行，再是 `Session:` / `Directory:` | `# 标题`、`Session:`、`Directory:` 连续三行 |
| 正文 | `## Turn N` 下的 `### User` / `### Assistant` 等块，工具为 `[Tool: name (status)]` | 带编号的消息 `## #19 assistant · 11-16 04:45 · model`，工具为 `- [15] name status 预览 → N chars` |
| 模式 | `summary`、`recent`、`slice`、`diff` | `summary`（续接概要）、`recent`、`slice`、`message`、`search`、`diff` |
| `session_list` 的 `updated` | 毫秒数 | ISO 字符串；另有 `created`、`agent`、`outcome`，`parentID` 始终存在（主会话为 `null`） |
| 没有差异时 | `No file diffs for this session.` | `Snapshot diffs are not recorded for this session.`，后面可能跟一份从工具输入里查到的写入文件列表 |

0.2.0 的输出按下列标志识别，输入里的 `mode` 只用来给详情标题取名。标志缺失时不猜，回退为通用的输入 / 输出视图，工具行不显示摘要：

| 输出 | 标志 | 工具行摘要 | 详情 |
| --- | --- | --- | --- |
| 续接概要（`summary`） | 抬头第四行是 `Parent:`，正文以插件自己的小节标题开头 | “概要 · 21 条消息” | 抬头各项（父会话、创建 / 更新、消息数、智能体、模型、费用、Token、结束方式）逐行显示；小节依次为用户消息、最新 To Do、回答过的提问、子智能体、写入或修改过的文件、阶段摘要、最后几步 |
| 消息列表（`recent` / `slice`） | `Messages #a–#b of T`，其后每条消息以 `## #N 类型 · 时间` 开头 | “第 19–21 条，共 21 条”；带类型或工具筛选、编号不连续时为“2 条消息（第 3–9 条之间），共 12 条”；被输出上限截断时加“ · 未读完” | 按编号排列的消息，每条标出编号、发言方、时间和模型；工具调用逐行列出，`detail=full` 时可展开输入、输出和元数据 |
| 单条消息（`message`） | 消息标题行后紧跟 `Message ID: … · K parts` | “第 20 条消息”，没读完时加“ · 未读完” | 这一条消息的各个部分；工具部分带输入、元数据和分页读出的输出 |
| 搜索（`search`） | `H hits in M matching messages for "关键词". Showing up to L, newest first.` | “搜索“parentID”：48 处命中” / “……：没有命中” | 每处命中一块：消息编号、发言方、所在位置（正文、思考、压缩摘要、某个工具的输入或输出）和上下文片段，关键词加粗 |
| 没有内容 | `Messages: 0 of T.`、`Message not found: X. This history has N messages.`、`Message #N has K parts; part P does not exist.`、`Session not found:`、`Session read is unavailable:`、`Invalid session_read input:` | “没有符合条件的消息”“未找到消息 3”“未找到这个会话”等 | 一条说明；服务端给出的原因原样附在下面 |

解析规则：

- **只读取视图需要的部分。** 消息编号只增不减且不超出抬头声明的范围，同一条消息里的部分序号只增不减；工具的输入和输出按插件声明的长度（`Input (N chars):`、`Output (N chars):`）截取。因此正文或工具输出里引用的 `## #N …` 不会被当成新消息。
- **内容不丢。** 认不出的抬头行、小节里认不出的行、长度对不上的工具块都按原文显示。消息类型不限于用户和助手：`idle`（运行结束）、`compaction`、`shell`、`skill`、`system`、`synthetic`、`agent-switched`、`model-switched`、`location-switched` 有中文名称，客户端没见过的类型原样显示。
- **续读指令不显示，但截断要说明。** `Read: session_read({...})`、`Continue: session_read({...})` 以及只含这类指令的 `## Read more` 小节是给智能体的，不作为内容显示；它们所在的位置换成一句说明，例如“…（中间省略 1200 字，全文 1300 字）…”“已达输出上限，第 3 条及之后的消息没有读出”“还有 45 处命中没有列出”。`## Read more` 里如果还有别的内容，整节保留。
- **`session_list`**：`updated` 的数字和 ISO 两种形式都遵循与首页会话行、时间线回合结束分隔条一致的时间格式：不足 12 小时显示“刚刚”或相对时间；12 小时起或时间戳在将来时显示本地日期和时分。悬停查看精确时间，点击切换到秒，跨年时显示年份。子会话一行在 ID 前显示它的智能体；`outcome` 为 `failed` / `interrupted` 时在更新时间下方显示“失败”/“已中断”，工具行摘要里也计数（“3 个会话 · 1 个失败”）。带 `parentID` 的调用，工具行目标是“ses_4f2a9c1e 的子会话”（会话 ID 的前 12 个字符；列表里没有父会话的标题），`parentID` 为字面量 `null` 时是“仅主会话”。
- **`session_diff` 与 `session_read` 的 `diff` 模式**：摘要取自输出里的那句话，不取 `metadata.files`，因为“没有记录差异”和“确实没有改动”时它都是 0。“未记录文件改动”（后面可带“ · 写入过 3 个文件”）、“这个文件没有记录改动”、“无法读取文件改动”、“没有文件改动”（仅 0.1.2 的 `No file diffs for this session.`）各自对应一种输出；`metadata.files` 大于 0 时为“3 个文件 · +12 −4”。没有补丁时详情显示这句说明和写入文件列表，有补丁时沿用通用视图。

- **同一份输出只解析一次。** 工具行的目标、摘要和每次打开的详情共用一份解析结果，结果记在输出文本的字符串实例上（弱引用键，随消息快照一起释放；记住的只有解析出的数据，不含控件）。同一个工具片段快照的各种呈现共用同一个输出字符串（`OpenCodeToolRowPresentation.JoinTextOutput`）；流式输出每次更新都是新的字符串，各自解析。0.1.2 的记录、会话列表和差异结果还取决于调用的输入或元数据（模式与会话 ID、搜索词与 `parentID`、文件数与增删行数），这些参数不同时重新解析。

实现在 `Pages/OpenCode/OpenCodeSessionToolData.cs`（解析与工具行文字，不依赖 WinUI）和 `Pages/OpenCode/OpenCodeToolDetailSessions.cs`（详情视图），由 `tests/opencode-tool-presentation`（`SessionReaderTests.cs` 为 0.2.0，`Program.cs` 的 `SessionToolViews` 为 0.1.2）覆盖。

### 附件规范（Attachments）
在发送 Prompt 时，客户端支持挂载文件附件：
- **数量限制**：单次请求最多 10 个附件。
- **容量上限**：单文件原始大小上限 10 MiB，单请求附件总上限 20 MiB，序列化后的整个 JSON 载荷严格限制在 28 MiB 以内。
- **格式规范**：仅接受规范 Base64 编码的 `data:` URL，支持常见的图片（PNG/JPEG/GIF/WebP）、PDF、纯文本及 Markdown 文件。文件路径在发送前会被移除，确保不向服务端泄露本地文件系统结构。
- **图片粘贴事务**：先在当前草稿令牌下读取、校验附件，不发布半成品；随后一次模型事务同时确认内联 token、`[Image N]` 发送文本与附件。确认返回的令牌立即成为编辑器基线，不等待位图异步渲染。读取或插入期间切换会话会撤销原粘贴，不能把附件带入新草稿；单链接粘贴也只有一次模型确认，没有“原生粘贴后再替换标签”的第二次编辑。
- **文档与发送**：链接/提及/图片身份由不可变文档中的不透明 token ID 持有。按 run 一次序列化为原始 URL、`@id`、`[Image N]`，在同一次遍历中计算官方 agent/skill 的原始文本偏移；普通与带附件发送均使用这一结果。原生图片 alt text 仅供无障碍朗读，不是身份标记或发送文本。编辑收据、模型历史与全屏重挂约束见 [composer.md](composer.md)。
- **未同步输入恢复**：被拒绝的输入保留显示且禁止发送，不在渲染时自动重放。当前草稿仍有效时，新的真实编辑可重新绑定文本；“清空并恢复”显式清除文本、芯片及附件。来源失效后的只读恢复仍走页面原有的显式放弃/新草稿流程，不把旧来源附件或发送权限转移到新会话；组合输入期间不能清空。
- **排队消息展示**：待投递与已投递用户消息共享附件投影、图片缩略图及 `[Image N]` / `[PDF N]` 芯片规则，仅本条消息实际持有第 N 个对应附件时生成芯片。剪贴板图片的 `clipboard` 来源名显示为“图片”，不显示为原始附件名称。排队列表标题里的下一条消息预览是纯文字，其中的链接显示为芯片简称而不是地址（见 [composer.md](composer.md)）。
- **消息布局与跨屏缩放**：正文、列表、代码和表格直接按父容器提供的有限宽度换行，不把正文自身的旧宽度写回 `MaxWidth`。链接、会话和附件芯片是不可拆行的行内元素，详情换行遍历止于芯片边界；用户气泡两行折叠区额外保留 4 DIP 的基线下沿空间，不将这部分计为第三行。跨屏 DPI 或消息列宽度变化时重新测量当前行并丢弃未显示行的旧高度估计；停放的会话恢复时使用当前列宽度和缩放，正文继续左对齐。

### 会话链接（`opencode://session/<sessionID>`）

OpenCode 目前没有正式发布的会话链接；上游三个未合并的 PR（#64180、#59061、#59058，跟踪 issue #44167）都使用 `opencode://session/<sessionID>`，FluentCode 采用同一写法。全部规则在 `Services/OpenCode/OpenCodeSessionLink.cs` 一处（不依赖 WinUI），会话记录、输入框、复制命令和 Windows 链接激活都只通过它读写。

- **写出**：只有 `opencode://session/<sessionID>` 一种，不带服务器、项目、消息或任何参数。
- **读入一个完整链接**：
  - 协议 `opencode`、主机 `session`，不分大小写，只按 ASCII 比较；
  - 路径恰好一段：`ses_` 加 1–64 个 `0-9A-Za-z_-`（`ses_` 必须小写）；
  - `?` 和 `#` 之后的内容不读取也不校验（`?message=msg_1` 被忽略）；
  - 整个链接不超过 2,048 个字符。
- **拒绝（不是会话链接，也不打开任何东西）**：带用户名/密码或端口；多一段路径或结尾多一个 `/`；ID 里有 `%`；链接中任何位置有空白或控制字符；超过 2,048 个字符；其他协议（`openchamber:`、`fluentcode:`、`https:` 等一律不读）。
- **三种结果**：会话链接；主机不是 `session` 的其他 `opencode:` 链接（“不是会话链接”）；无法识别。主机是 `session` 但写法不对的归入“无法识别”，不算“其他 opencode 链接”。
- **文字中的会话 ID**：`ses_` 加恰好 26 个 `0-9A-Za-z`。前面可以是开头、中日韩文字、空白、括号、引号、`:`、`=`、`,`；不能是其他文字的字母数字、`_`、`-`、`.`，前面连续的一串字符里不能有 `/` 或 `\`（路径、网址），也不能是查询参数的值（`?a=ses_…`、`&a=ses_…`）。后面可以是结尾、中日韩文字、空白、标点；不能是字母数字、`_`、`-`、`/`、`\`，也不能是 `.` 加字母数字（文件名）。
- **文字中的会话链接**：前面的规则同上，另外紧贴 `:` 时不识别（中文后面的半角冒号除外）；句末标点 `. , ; : ! ? ' * ~ ) ]` 不算进链接；整段必须能按上面的规则读成会话链接，否则不生成芯片，其中的 ID 也不单独生成芯片。
- **只做导航**：打开会话链接或点击会话芯片只会切换到该会话。不新建会话，不发送或填入文字，不切换服务器，不关闭或替换草稿；会话不在当前服务器上时只提示，不查找其他已保存的服务器。
- **读取**：标题与打开都只用 `GET api/session/{id}`。按 ID 读到的结果不写入会话目录、分页状态、标签标题或已保存的标签；会话不在已加载的列表里时，由标签恢复使用的同一入口把根会话加入列表。子会话逐级读取父会话直到根会话，最多 8 级；读不到根会话时不打开。
- **Windows 链接激活**（MSIX）：清单登记 `windows.protocol` / `opencode`。`App.Activation.cs` 把 Windows 交来的链接原文直接交给上面的读取规则，不保存、不写入日志；诊断只记录种类：`protocol-session`、`protocol-foreign`、`protocol-invalid`。应用已在运行时经现有单实例转交到主窗口；冷启动时等页面连接就绪后打开，与通知指向的会话一样优先于已保存的标签选择；同一时刻只保留一个等待中的链接，新的覆盖旧的；链接到达后连接换成了另一台服务器，则丢弃。

---

## 3. SSE 实时事件流（`GET api/event`）

为保证实时交互体验，FluentCode 优先采用 Server-Sent Events（SSE）长连接流式接收会话生命周期事件。

### 3.1 订阅与消息合并
1. **连接建立**：页面首先向服务端发起 `GET api/event` 握手。订阅成功后，再拉取初始会话快照。
2. **事件合并队列**：由于大模型推理与工具调用会高频产生细粒度事件，客户端在后台维护一个约 50 毫秒的有界合并窗口，避免每一个 SSE 字符都触发 WinUI 控件树的排版刷新。
3. **身份对齐**：流式推送的 `session.text.delta` 与 `session.reasoning.delta` 按照稳定的消息 ID 与部件序号（ordinal）在内存中就地追加，抓取期间的实时内容优先级高于旧 HTTP 快照。

### 3.2 常见事件类型
- `server.connected`：SSE 握手成功。
- `session.step.started` / `session.step.ended`：回合内单步执行的开始与结束，携带模型、Token 统计与开销信息。
- `session.text.started` / `session.text.delta` / `session.text.ended`：模型助手回答流。
- `session.reasoning.started` / `session.reasoning.delta` / `session.reasoning.ended`：深度思考流。即使初始文本为空，也会立即创建进行中的思考节点；`time.completed` 字段用于标识思考是否已正式收口。
- `session.tool.called` / `progress` / `success` / `failed`：工具执行的完整生命周期。
- `session.inbox.enqueued` / `session.inbox.cancelled`：输入排队与撤回事件。

### 3.3 断线恢复与降级轮询
- **指数退避重连**：当 SSE 流断开时，客户端按 1秒、2秒、4秒、8秒、15秒 的退避阶梯尝试重新建立连接。
- **REST 回退（Fallback）**：长连接中断超过 12 秒后，客户端自动退避为基于 REST 接口的只读静默轮询，恢复连通后重新核对消息游标与未处理权限。

**防睡眠单独看整个服务的工作量**，本机 WSL 和远程 SSH 用同一套逻辑：
- `GET /api/session/active` 返回 `{ data: { [sessionID]: { type: "running" } } }`。它列出这个 OpenCode 进程里正在执行的会话，包含子会话，不限于打开的标签页。
- 有活跃会话时直接确认工作；没有时才查 OpenCode v2.4.4 的 `GET /api/experimental/job?status=running`（返回 `{ data: Job.Info[] }`）。不按会话或种类筛选，只要有一条 `status` 是 `running` 就算后台工作，包括已转到后台的命令。接口返回 `404` 时，当前连接不再探测该接口；换连接后会重新探测。其他读取错误或未知状态属于本轮无法确认，不算空闲或接口不支持。
- 启用后每 10 秒查询一次，即使 `GET /api/event` 未连通。SSE 重连或收到 `session.execution.*`、`session.idle`、`session.status` 或 `experimental.job.updated`（任务在 `data.info`）会尽快重查，两次查询至少隔 250 毫秒。事件本身不算工作证据；空闲或查询失败时，现有防睡眠请求延续到距最近一次确认工作满 60 秒。详见[后台模式](background-mode.md)。

### 3.4 子会话权限与表单
- 当前会话的子会话（含未打开的更深后代）的 `permission.asked/replied` 与 `form.created/replied/cancelled` 在消息/发送工作流过滤之前处理，合并到现有交互卡片；显示请求不会切换当前会话、清空草稿或滚动父会话。
- 首次打开、重连、重新激活及 SSE 不可用时的回退轮询，按 `GET api/session?parentID=...` 的真实父子关系逐层分页，补读后代的 pending permission/form；不读取后代消息或 inbox。无关根会话排除在外。
- `form.created` 的会话归属来自 `data.form.sessionID`；`permission.replied` 的请求标识来自 `data.requestID`。回复、重新核对与未知结果恢复均使用请求自己的 `sessionID`，提交前重新验证祖先链并进入该会话的共享 Gate。
- “拒绝”的连带范围与未知结果保护仅覆盖请求所属会话。子会话隐藏输入框时保留权限/提问遮罩宿主；IME 与全局交互忙碌仍沿用既有延迟/禁用规则。
- 主窗口中的子会话在窄屏底栏保留左右侧栏入口；历史命令卡用当前会话绑定打开终端记录。只读子会话预览与主时间线使用同类虚拟化滚动容器，预览内的原生卡片轮播保留横向滚动。
- App 生命周期通知监视器可为已跟踪会话的、经真实祖先链验证的未打开后代发送权限/表单通知；子会话完成/失败通知仍受 root-only 策略抑制，重连快照仍静默恢复。

---

### 3.5 会话标签工作指示（v3）
- 标题头部使用 `Grid(Auto, *)`：16×16 状态位（右间距 8 DIP）先分配宽度，标题在剩余宽度内省略；不再用 `MaxWidth = 200`，不修改标签模板。空闲时整格收起，标题多出 24 DIP。
- 显示优先级为：等待你 > 重试中 > 主会话工作中 > 未读失败/中断 > 子智能体工作中 > 新回复 > 空闲。主会话使用强调色 14 DIP 原生同步环，只有子智能体在跑时使用次要文字色同款环且没有角标；与未读组合时仅在圈心加 6 DIP 圆点。
- 重试使用静止 `E72C` 注意色箭头；待处理使用注意色实心叹号；失败使用危险色 `F138 + F13D` 环加叉，用户中断使用次要文字色 `E73B` 无环实心小方块（10 号字，表示已停止而非出错）。所有图形使用主题资源；减少动画与共享 `RingPhase` 行为沿用时间线/智能体树同步器。
- `OpenCodeSessionRetryMark(Attempt, At, Message)` 仅由页面按会话叠加。V2 `session.retry.scheduled` 读取 `attempt/at/error.message`，旧 `session.status(type=retry)` 读取 `attempt/next/message`；次数必须为正、期限必须有限。其他执行活动与终止事件清除重试，即使 `Working` 不变也刷新标签。
- `BackgroundWorking`（三值事实）与 `BackgroundChildCount` 按 `QuestionPending` 的原始证据时间、绑定、过期及事件连续性规则保存；外层事实缺失不更新计数，明确 false/unknown 或过期后计数清零。没有子会话证据的监视器事件观察保持 null，不以主会话 idle 推断整棵树结束。
- 正常连接 SSE 时，页面已接纳的消息执行投影及经验证的子会话树也发布同一事实/计数。关系只从当前来源/会话的接纳结果建立；子会话事件可直接更新后台父标签，最后一个子会话终止后清零。事实租约绑定原页面来源、修订、页面代际及精确事件覆盖；跨断线不续借旧兄弟状态，旧来源/会话结果不能发布。不新增轮询、协议或服务端调用。
- 历史后台启动只证明父子关系及未解决的保护状态，不直接证明子会话仍在运行。灰环/计数仅取当前子会话事件、现有 active 读取的正证据或新鲜已验证子会话树状态；active 缺席不能当作子会话完成。终态在父历史加载前到达也会保留；树重绘保留原 GET 时间/事件覆盖，父历史与新兄弟事件不能续借已断线的子会话状态。
- 选中会话且窗口激活时，本地 UI 存储消费该会话已有完成水位；保持选中期间收到的新完成也立即视为已读。切换标签、首页、隐藏/失活与来源重绑撤销查看租约，旧页面回调不能撤销新所有者。仅新后台助手轮次完成能重新产生未读；查看不清除权限/提问、工作状态或交互保护。服务端回执沿用同一查看条件：窗口在前台且标签选中，会话 idle 并有终态，当前历史覆盖精确 `Time.Idle` 且 idle 布局已就绪；不要求视口几何证明。每个精确水位只 POST 一次，仅不确定或丢失的 POST 自动有界重试。
- `ObservedIdleWatermark` 只记录新鲜且 id 匹配的 Info GET 原始 idle 水位。查看时可覆盖这个已知主轮次水位，即使未解决子会话暂缓了完成结论；离开后子会话才结束也不会重新标记这轮未读。该水位不生成完成结论、不放开执行保护、也不授权服务端 POST。
- 查看回执不使用 `CaptureIdleViewport` 或原生裁剪/祖先几何证明；已删除该死路径。POST 前重新读取同一会话 Info：当前历史覆盖的 idle 水位必须与 `Time.Idle` 完全一致，且 `Outcome` 为 `succeeded` / `failed` / `interrupted`；进行中清空 outcome 或更新的执行开始事件均阻止旧水位 POST。成功回执按来源/会话/水位去重；仅已经开始但不确定的回执自动有界重试，并先核对持久化 `Time.Viewed`，已落库则不重复 POST。POST 前已知失败不自动重试，新的显式前台进入可再次尝试。停止后的 interrupted 新水位沿用同一流程。
- 标签 `Name` 仍为“标题（id）”；中文状态放在 `ItemStatus` 和 `HelpText`，状态变化时发 `ItemStatusProperty` 变更事件。图形槽及子图形均为 UIA Raw，避免重复朗读；重试次数不按秒更新。
- 标签头实机证据使用测试专用 `FC_INDICATOR_CAPTURE_TEST=1` + `FC_SHELL_CAPTURE_TEST=1` + 独立 `FC_STARTUP_SMOKE_ROOT` 三重门。单次离线启动复用真实标签构造/状态路径，以 `RenderTargetBitmap` 输出 1920/1024 宽、浅/深色四帧；1024 使用 8 个会话标签（长标题标签兼作工作中）并保留首页项。`tests/opencode-indicator-capture/capture.sh` 持有共享捕获锁，PowerShell 先检查 Active 会话及 RichEditPrototype，再启动/关闭唯一自持 PID；3× 裁图仅复制原始像素，不发送桌面输入、不抓屏、不连接服务端。

### 3.6 首页进度自动更新
- 首页左侧导航顶部依次为“全部项目”“已归档”和项目；窄模式芯片依次为“全部”“已归档”和最多四个项目，其余项目在“…”菜单中。“已归档”复用原生项目行模板、主题资源与单选行为（UIA ID `OpenCodeHomeArchived` / `OpenCodeHomeArchivedChip`），数量徽标在归档首次加载前留空。选择归档时 `IsArchivedSelected=true`、`SelectedProject=null`，中间唯一会话列表切换为归档专栏；选择全部或项目回到活动列表，无底部归档展开区。
- 首次选择“已归档”才读 `archived=true&parentID=null`；归档列表拥有独立游标、深度和 `ArchivedLoadMoreFailed`，但共享目录读门。归档行按 `time.archived` 降序排列于“已归档”计数标题下，支持打开、复制链接/ID、取消归档、重命名、删除。搜索只筛选当前专栏已加载的标题、项目名/路径或 ID；活动搜索不触发归档读取。中间列表原生无限滚动继续当前专栏的分页，加载中显示尾部进度行，失败停止自动分页并显示“重试加载更多”或“重新读取”；初次加载、空结果和错误显示在中间状态区。
- `session.archived` / `session.unarchived` 只带 `{sessionID}`：立即切换已知根会话的两个投影与打开标签的归档状态，再按精确 ID 核对。外部归档保留标签和未发送输入；明确用户归档经确认后关闭对应标签。明确取消归档回到活动列表并清除提示。恢复的归档根会话与 `opencode://session/<id>` 均可打开，不能判为 `Gone`。
- 归档标签在工具提示、UIA Name/ItemStatus 标明“已归档”。浮层使用非关闭型 Informational `InfoBar`，不占内容布局，显示“此会话已归档，继续发送消息不会自动取消归档。”和受操作保护的“取消归档”按钮；重叠的原生终端持有 airspace 租约。发送 prompt 不会自动取消归档。
- 通知监视器接纳归档/取消归档事件：归档清除该会话 pending 通知、完成未读状态与已显示通知；归档期间不新发通知，取消归档后恢复新事件通知。它不自动批准权限、回答表单或解除操作保护。
- 首页显示会话状态、进行中/等待回答、结束结果、未读点、时间分组及项目的已加载会话数/工作环，不新增百分比进度条。`GET api/event` 默认覆盖服务端所有 location；事件流是易失的，断线期间的事件不会重放。
- 原生创建/派生、删除、移动、归档/取消归档、重命名、元数据/用量、查看和执行生命周期事件按会话 ID 合并，只读最新 `Session.Info`；派生或缺少目标 ID 时补读列表前沿。每批最多读取 16 个待更新 ID，子会话不混入首页根列表。
- 回到首页、窗口重新可见及 SSE 重新连接时，补读已加载列表深度和 active 状态；被新会话挤出前沿的旧行按精确 ID 核对，不因只返回最新 50 条而丢失。来源/页面代际、修订、列表 epoch 与读取期间的新事件共同阻止旧结果覆盖新状态或复活已删除行。
- `GET api/session/active` 表示当前进程持有的前台 drain，并非单轮执行结果；没有独立的原生 drain 清单变更事件。因此仅在首页且窗口可见时，每 15 秒有界核对一次 active 清单。变为空闲时再核对该根会话的元数据；缺席只改变前台工作事实，不生成完成/未读，也不推断子智能体已结束。SSE 不可用时同一调度补读元数据；正常 SSE 下不周期重扫会话目录。
- 首页目录、会话目录/元数据、active 与续页共用单航班读门，不与续页 HTTP 重叠；隐藏时不启动请求，离开首页或换源撤销自动读取。失败保留行并按 2、4、8、16、30 秒退避；自动重试只读元数据，绝不重发写操作。
- 未打开根会话的结束/未读来自真实 `Outcome + Time.Idle/Viewed`，较新的完成水位和本地已查看水位优先；仅供首页投影，不加入通知跟踪、不消费查看租约、不 POST 查看回执。`OpenCodeHomeStatus.IsCompletionObserved` 单独表示当前完成结论及水位与本次客户端运行的 `OpenCodeSessionUiState.Completion` 相符；仅有持久化历史或较新的持久化完成不会借用旧本地完成的观察标记。`IsUnread` 与未读点规则不变。
- 首页“需要你处理”仅收录 `QuestionPending == true`、`PendingAction == true`，或 `IsCompletionObserved && IsUnread && Working != true` 的会话；工作中等待权限批准也入组。仅凭历史判定的未读留在普通日期分组。提问、待处理及操作保护继续使用 App 的原有状态观察；`MutationProtected` 包括忙碌仲裁门和结果未知等保护，不等同于等待用户回答或批准，本身不触发此分组，原有保护提示与写操作门保持不变。
- 原生行、标签及工作环就地更新，按来源/会话保留容器；目录移动更新项目归属而不替换同一会话行。重排保持可见行锚点与键盘焦点；打开的菜单保留宿主、执行时核对最新目标/修订。项目项/窄布局筛选项也按 key 复用。1 秒命名时钟只核对本地日期/时区和调度，释放页面时解绑；午夜分组变化不依赖服务端事件。

## 4. 状态仲裁门（`OpenCodeInteractionGate`）

权限审批（Permission）与交互表单（Form）涉及敏感操作，必须防止网络重试或多入口（如系统通知与页面按钮）并发引发的重复执行。

### 4.1 互斥租约（Lease Protocol）
- 任何写操作必须首先调用 `gate.EnterAsync(endpoint, session)` 获取租约。
- 同一会话下的审批被严格串行化。在租约期内，系统重新拉取服务端权威 Pending 状态并核对请求指纹。若指纹不一致（说明范围已改变），系统取消当前操作并重新向用户展示变更后的内容。

### 4.2 保护状态与未知结局（`OutcomeUnknown`）
- 权限/表单的成功确认仍是明确的 `204 No Content`；会话操作遵循各自的严格成功信封，例如 Stop 的 `interrupted` 布尔值、prompt 的 ID/原文收据。读不懂的成功回复也按未知结果处理。
- 如果请求发生超时、网络中断或未明确的 HTTP 5xx 错误，操作状态被严格判定为 `OutcomeUnknown`（结局未知）。
- **禁止自动重发**：回复丢失后，在同一租约下做一次有界权威读取。只有读取能回答的操作才自动解除精确保护；读取失败保留保护并提供“重新读取”。下次读取该会话的消息时再做一次只读恢复，不靠计时器、到期或离开页面解除。读取的 10 秒超时不是保护的期限。
- `TryPeekRetainedOperation` 只探测已有的 composer/control 元数据，不发请求、不授权写操作。`Lease.TryResolveRetainedOperation` 在租约下核对完整操作 ID、种类、目标指纹及成对 continuation；错误/旧快照或进行中的写操作不能解除。权限、表单和智能体的已有恢复规则保持不变。

| 操作 | 权威读取与判断 | 读取后的保护 |
|---|---|---|
| 撤回 / 恢复 | `GET api/session/{id}` 的 `revert` 与目标 ID/指纹相符，或恢复后已经没有 revert | 已生效或未生效都解除精确保护；失败保留。原 `ResolveRevertUnknown` / `TryPeekRevertUnknown` 仍只处理这两种 |
| 切换模型 | 同一会话的 model，比较目标指纹；省略 variant 等同 `default` | 当前相符/不同都解除，并说明当前结果；不同结果说明迟到请求仍可能覆盖之后的选择 |
| Stop（会话、子会话、浏览器） | `GET api/session/active` 中目标会话缺席或仍为 `running` | 两种结果都解除；缺席仅说明这个前台会话没有运行，也可能原本空闲，不推断后台任务或其他会话完成。未知目标类型/失败保留 |
| 根会话改名 / 删除 / 归档 / 取消归档 | 精确 title 指纹；严格匹配本会话的 `SessionNotFoundError` 404；归档验证 `IsArchived`，取消归档验证 `!IsArchived`（`time.archived` 可选毫秒时间戳） | 一次权威 GET，当前已生效/未生效都解除，读不出保留保护；不重发。取消归档提示为“已取消归档” / “会话没有取消归档” / “不知道会话有没有取消归档”，保留时提供“重新读取”。明确用户归档关闭对应标签，外部归档保留标签与草稿 |
| 带保护的 prompt | 先查本会话 inbox，再按客户端消息 ID 查 `GET api/session/{id}/message/{messageID}`，避免晋升竞态和分页漏查 | 找到相符用户消息才解除并按原始 token 清草稿；两次成功读取都找不到仍为“未确认发出”，保护不解除 |
| command / continuation、转入后台、插件预设/清空 | 新鲜 `GET session/{id}` 只能给出当前会话/revert，不能归因于这次无 ID 回调 | 成功读取仅启用显式“解除保护”；失败保留。解除后仍报告未知，不推断命令、后台完成、预设或清空成功 |

- prompt 使用客户端生成的 `msg_` ID：低 48 位的毫秒时间 × `0x1000` 加自增计数，12 位小写十六进制，再加 14 个密码学随机字节对 62 字符表取余。格式与服务端相同，时间片会回绕；对话顺序由服务端 seq/inbox enqueued_seq 和响应顺序决定，游标保持不透明，不按 ID 排序。
- prompt 收据必须回显提交的 ID 和原文。重发身份的 SHA-256 覆盖真实发送的 text、按顺序的 files、agents、skills/提及位置、delivery、endpoint 和 session，不包括 ID；任何内容不同都不复用旧 ID，409 废弃旧 ID。网关/通用/其他 session/message 的 404 或读不懂的消息不作为缺席。
- “未确认发出”只有三个用户入口：相同内容与 ID 的“再发一次”、一次“重新读取”、或新鲜缺席读取和成功会话读取之后的风险确认“解除保护”。草稿改变时不提供旧 ID 重发。解除必须警告旧消息仍可能到达，把后来新做的撤回变成最终结果并删除消息；不说“没有发出”。自动恢复只读取，不选择重发或解除。
- 普通纯文本路径也发送/保留 ID 并提供读取，但不新增共享保护锁；迟到消息可能提交后来撤回的既有风险未改变。未知发送中的 Stop 仍拒绝，因为 staged continuation 已占用控制槽。
- 找到 staged prompt 后另外读取当前 revert；剩余或读不出的 revert 不说已提交。无 ID 命令的 204 回调确认与撤回影响分开。显式解除使用同一仍持有的 lease、精确快照和源撤销令牌绑定的一次性新鲜读取证明，默认取消的风险确认不清草稿；取消、换页、源撤销或失败读取不解除。
- 插件的已有 `AcknowledgeUnknownAsync` 同样先在租约下读取当前会话，再显式解除并保留 `OutcomeUnknown`；本地 `GetProtectionAsync` 仍不发 RPC。当前没有预设/清空 mutation 或 acknowledgement 的生产 UI 调用者，不恢复这些已退役入口。
- 后端结算属于原操作/有效来源，即使页面已离开；显示、草稿和 HWND 操作仍属于当前页面/STA。Home 根操作提供同一读取按钮，进入目标消息也会只读恢复；导航本身不是结算证据。
- 停止运行（interrupt）与等待空闲（wait）不是撤回本身：它们失败时没有发出过撤回请求，保护直接解除，通知里说明运行是否已被停止。

---

## 5. 隔离浏览器侧载协议（Browser Sidecar Protocol）

FluentCode 包含独立的 Node.js 运行时，用于会话浏览器的网络隧道与性能分析。

- **会话接入生命周期**：根会话的浏览器 peer 由打开的会话标签管理，活动路由使用根标签会话，而非正在只读查看的子会话。进入或退出子会话查看不会中断或重新接入根会话，也不会仅因查看而给子会话添加 `browser` 工具。子会话仅在确认运行时接入（最多 8 个），完成后断开，即使仍在查看该子会话也不保留接入。
- **进程间通信**：C# 宿主与打包的 `node.exe sidecar.mjs` 通过重定向的 `stdin` / `stdout` 进行基于行换行的 UTF-8 JSON-RPC 通信。
- **本地回环代理**：Node 运行时启动本地 HTTP 代理，仅绑定本地回环地址（127.0.0.1）与临时端口，且每次启动动态生成认证密码。
- **反向网络隧道**：页面通过代理发起的网络连接经由 C# 的 `tunnel.open` / `tunnel.read` / `tunnel.write` 回传至服务端网络。远程网页访问 `localhost` 直接解析为开发服务器，避免暴露桌面端本地内网。
- **CDP 与 Lighthouse 审查**：支持调用 Chrome DevTools Protocol（CDP）捕获页面快照，并在专用 Worker 线程中执行标准的 Lighthouse 审计，结果以 HTML/JSON 报告形式流式传回。

---

## 6. 原生 PTY 终端通信协议

交互式终端通过 WebSocket 与服务端的持久 PTY 模块建立双向通信：

- **数据流与编码**：底层传输规范的 VT100 / xterm 控制序列与原始 UTF-8 字符流。
- **服务端权威几何（Geometry）**：终端的行列尺寸由服务端严格仲裁。界面卡片触发“适应窗口”时，先计算目标行列数并向服务端发送尺寸变更提议（Resize）；收到服务端的确认帧后，本地 Windows Terminal 解析器再重放对应尺寸的视图。
- **控制权接管（Takeover）**：终端连接建立后默认处于被动观察模式（Observer），防止键盘误输入打断长任务。用户在终端卡片上双击后，客户端向服务端发送控制权接管信令，转入交互模式（Controller）。

### PTY 后台完成通知

QoL 原生 PTY 的 `synthetic/system` 通知以 `metadata.source="pty"`、`ptyID`、`state` 标识，正文为 `PTY <id> (<title>) finished: <JSON>. Read retained output with pty_read.`。客户端核对信封中的 id、标题、终态及 `tool.completionID` 与消息 id 一致后，复用现有“终端（后台）”时间线行，仅展示用户标题/任务描述、终态、退出码和终端 id；退出码 0 为完成，非零、终止或超时保持失败提示，未提供退出码不推断成功。

通知 JSON 中的命令参数、目录、进程及输出游标不作为正文或详情显示，不自动调用 `pty_read`，也不从 JSON 的 `sessionID` 创建终端/子会话导航权限。来源不匹配、普通用户/助手引用、格式不完整或 id 不一致的内容保留原有呈现，不按正文关键词猜测或删除。
## OpenCode v2.6.7 native parity

- Model catalogs retain optional `experimental.defaultVariant`. The native effort selector and composer hint show `默认（持续）` / `默认（高）` only when the default is a listed variant; `persistent` is labeled `持续`. Default remains a null/omitted override, not a substituted explicit variant.
- Session tabs and the global command palette expose Markdown and JSON export. `OpenCodeClient.ExportSessionAsync(sessionId, sanitize, ct)` reads `GET /api/experimental/session/:sessionID/export?sanitize=false|true`, preserving the `{ data: { info, messages } }` response. JSON retains all server-projected fields; the pure `OpenCodeSessionExportFormatter` produces a transcript and Windows-safe filenames. Export uses the server's complete settled-message projection, not the currently loaded message window. Normal UI export requests `sanitize=false`; the exported file contains the session's text and attachments.
- Agent trees load two descendant levels using owner-filtered pages and a visited-ID set. Child sessions retain their own tree and a direct verified-parent return action (`返回上级智能体`). Grandchild navigation rechecks the server ancestry and source/session binding; it does not infer ownership from a row title.
- Image job notices recognize both `Saved image:` and v2.6.7 `Saved N images:`. Every verified saved path is retained in tool and notice previews, with provider `Note:` warnings shown as facts. Existing attachments/content rendering already iterates every returned image. Unsupported formats retain the notice text instead of inventing a preview path. `generate_image`'s 16-image limit applies to reference inputs, not an assumed fixed number of returned images.

