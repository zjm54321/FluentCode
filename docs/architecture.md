# FluentCode 系统架构与技术实现

本文档介绍 FluentCode 客户端的整体架构、组件拓扑、线程模型、安全策略与数据流。

---

## 1. 整体架构与分层

FluentCode 是基于 .NET 11 与 WinUI 3（Windows App SDK 2.7.2）构建的原生 x64 Windows 桌面应用。其内部主要分为四层：

```
┌─────────────────────────────────────────────────────────────┐
│                       WinUI 3 表现层                        │
│   MainWindow · OpenCodePage · SettingsView · WelcomeView    │
├─────────────────────────────────────────────────────────────┤
│                       领域交互与控制                        │
│   OpenCodePageSource · OpenCodeInteractionGate · Composer   │
├─────────────────────────────────────────────────────────────┤
│                       核心服务层                            │
│   SettingsService · DpapiSecretStore · SafeContentRenderer  │
│   CompletionNotificationService · TaskbarStatusService      │
├─────────────────────────────────────────────────────────────┤
│                       网络与系统基础设施                     │
│   OpenCodeClient (HTTP/SSE) · Persistent PTY (WebSocket)    │
│   Windows DPAPI · Win32 ITaskbarList3 · AppNotification     │
└─────────────────────────────────────────────────────────────┘
```

---

## 2. 关键组件与目录结构

所有核心源代码位于 `src/FluentCode/` 目录下：

### 2.1 应用程序根（`App.*.cs`）
- **单实例激活与管道（`App.Activation.cs` / `App.ActivationPipe.cs`）**：
  在主窗口创建前通过命名互斥体检查单实例。后续实例通过 Windows 本地命名管道 `FluentCode.Activation.v1.<primaryPID>` 向主实例传递命令行参数并激活前台窗口。管道限制仅允许当前 Windows 用户访问，帧大小有界保护。
- **服务中枢（`AppServices.cs`）**：
  持有单例的 `SettingsService` 与 `DpapiSecretStore`。应用所有页面共享同一个设置容器与凭据存储，杜绝各自实例化导致的配置分歧。
- **任务栏与动效策略（`App.Taskbar.cs` / `App.Motion.cs`）**：
  在主 UI 线程统一调度任务栏聚合状态；监听动效偏好并将系统动画与用户设置综合解析为 `FluentMotion` 动效令牌。

### 2.2 宿主窗口（`MainWindow.*.cs`）
- **标题栏与标签集成（`MainWindow.TitleBar.cs`）**：
  调用 `AppWindowTitleBar` API 将内容延伸至系统标题栏区域，实现 Windows 资源管理器风格的单行 TabView 布局。
- **欢迎页宿主（`MainWindow.Welcome.cs`）**：
  在初次运行且未配置有效连接时，以模态宿主覆盖整个工作区，承载 `WelcomeView` 引导页。配置成功后优雅平滑退出。
- **托盘与后台常驻（`MainWindow.Tray.cs`）**：
  维护 Win32 通知区域托盘图标，处理最小化至托盘与后台监听逻辑。

### 2.3 OpenCode 核心工作区（`Pages/OpenCodePage.*.cs`）
- **会话多标签管理（`OpenCodePage.Tabs.cs`、`Pages/OpenCode/OpenCodePinnedHomeTab.cs`）**：
  管理以首页为起点的标签序列，支持多会话独立切换与生命周期管理。用户看到并点击的“首页”放在 `SessionTabs.TabStripHeader` 里的单行原生 `TabView` 中，独立于右侧可滚动的会话列表，因此打开再多会话、滚动到任何位置，首页都始终停在最左侧且不被会话标签盖住，左右滚动按钮也显示在首页右侧；原来的 `HomeTab` 以不可见、不可点击的占位项留在列表第 0 位，让选中状态、设置标签回退、`Ctrl+Tab` 切换以及 `opencode-tabs.json` 格式保持不变。
- **消息与时间线（`OpenCodeConversationView.cs`）**：
  按逻辑回合增量合并消息。思考过程、工具调用与子代理分别分流至专用呈现器。
- **输入区（`OpenCodePage.Composer.cs`）**：
  使用一个不可变的文本/内联 token 文档；`RichEditBox` 中的图片对象各占一个字符，带编辑收据的适配器只呈现文档，不能由标签或原生 live range 推断身份。普通/全屏重挂同一个编辑器并共享输入账本、组合输入边界及模型撤销/重做；高度读取实际富文本布局。保留多模态附件、智能体/模型选择和 `@`、`/`、`!` 触发器。详见 [Composer 文档与原生适配器](composer.md)。
- **右侧面板（`OpenCodeRightPanelView.cs`）**：
  承载只读工作目录、WSL 主机快速启动器（Explorer / VS Code / VSCodium / Zed）、上下文圆环（`OpenCodeContextRing`）与实时 To-Do 列表。

### 2.4 原生终端与第三方控件（`src/ThirdParty/WindowsTerminalControl`）
- 采用微软官方开源的 Windows Terminal 核心控件，直接承载为 WinUI 子窗口（Child HWND）。
- 通过 `OpenCodePersistentPtyAirspace.cs` 进行严格的 Airspace 空域遮罩管理：当页面弹出遮罩、对话框或菜单时，原生 HWND 同步隐藏，彻底避免 WinUI 与 Win32 控件层叠撕裂。

---

## 3. 存储路径与凭据安全模型

FluentCode 严格遵循最小权限与隔离存储原则：

### 3.1 本地配置路径
- 配置文件持久化存储在当前用户的本地应用数据目录：
  ```
  %LOCALAPPDATA%\FluentCode\settings.json
  ```
- 应用只使用自身专属的配置目录，首次运行时创建全新配置，绝不扫描、合并或导入其他外部客户端的数据。
- 同一目录下的状态文件（MSIX 版位于包的 `LocalState`）：

  | 文件 | 内容 | 写入时机 |
  |---|---|---|
  | `settings.json` | 连接、外观、浏览器等设置；凭据只存引用 | 保存设置时 |
  | `opencode-model-recents.json` | 最近使用的模型（按服务器、提供方、模型） | 成功发送消息后 |
  | `opencode-tabs.json` | 标题栏标签：按服务器身份记录有序的标签列表（会话 ID 与最近标题、空白标签的项目目录、设置标签）和选中的标签 | 标签增减、换序、切换或标题变化后约 0.4 秒；隐藏到托盘、退出和窗口关闭时立即写入 |

- `opencode-tabs.json` 格式：`{"version":1,"sources":{"<服务器身份>":{"tabs":[{"kind":"session","id":"…","title":"…","selected":true},{"kind":"blank","directory":"…"},{"kind":"settings"}]}}}`。没有 `selected` 表示选中首页；首页本身不记录。不含消息内容、输入草稿或凭据。
  - 文件缺失或损坏时按没有标签启动，下次保存时重建；版本号更高（由更新的版本写入）时按没有标签启动，且本次运行不改写该文件。
  - 写入方式与 `opencode-model-recents.json` 相同：先写同目录临时文件，再原子替换。
  - 在当前服务器的标签恢复之前，不会写入该服务器的记录，因此连接失败的启动不会用空标签栏覆盖已保存的列表。恢复标签的过程如果出错，本次运行不再写入该服务器的记录；退出时保存之后不再写入。只有服务端明确回答会话不存在（HTTP 404）、已归档或是子会话时，才会从列表中移除，并且只有在当前连接已经成功返回过会话列表之后才认可这样的回答（之前的 404 视为没有回答，列表到达后再问一次）。不在已加载列表页里的标签会话按 ID 读入会话目录，刷新时仍按 ID 重读，但不计入要读取的页数（`Pages/OpenCode/OpenCodeSessionCatalogDepth.cs`）。规则见 `Services/OpenCode/OpenCodeSavedTabs.cs`，由 `tests/opencode-tabs` 覆盖。

- 同一目录下的 `logs\` 子目录（两个文件都只在本机，不上传）：

  | 文件 | 内容 | 大小 |
  |---|---|---|
  | `logs\crash.log` | 未处理异常的类型、HRESULT 和调用栈 | 只追加，不自动清理 |
  | `logs\session-open.log` | 打开会话的计时记录：每个事件一行，只有次数、字节数和毫秒数 | 最多 256 KiB；写满时丢弃较早的一半 |
  | `logs\runtime.log` | 应用警告、错误和防睡眠状态变更；仅记录 UTC 时间、级别、固定事件名及可选的 HRESULT、HTTP 状态、Win32 错误码或固定释放原因，不含提示词、凭据或服务器响应 | UTF-8，每个事件一行，后台写入；最多 256 KiB，写满时丢弃较早的一半 |

- `logs\session-open.log`（`Services/OpenCode/OpenCodeSessionOpenLog.cs`，正式版也写）用来回答“打开一个会话到底慢在哪一步”。每行以 UTC 时间和 `v=<版本号>` 开头，后面是事件名和固定顺序的 `键=值`：

  | 事件 | 含义 | 字段 |
  |---|---|---|
  | `open` | 一次打开会话，到第一帧显示出消息为止 | `kind`（`cold` 从服务端取，`warm`/`tail` 从内存取）、`tag`、`tabs`（标签数）、`kept` 和 `kept_mib`（内存里保留的会话窗口数和估算大小）、`msgs`、`apply_ms`、`frame_ms`（从点击到第一帧）；`cold` 另有下面的请求字段；行末追加 `view=hit\|miss`（是否复用了会话视觉树，原字段不变） |
  | `reconcile` | 从内存显示之后的那次服务端核对 | `result`（`connected` 接上了，`replaced` 接不上、整段替换）、`tag`、请求字段、`apply_ms` |
  | `grow` / `older` | 第一帧之后补取的更早一页 / 向上滚动取的更早一页 | `tag`、请求字段、`apply_ms` |
  | `prefetch` / `bg-refresh` | 为没有显示的标签预取 / 不在屏幕上的会话运行结束后再读一次 | `tag`、请求字段 |
  | `refresh-summary` | 当前会话的普通刷新，每分钟最多一行 | `count`、`mean_bytes`、`mean_ms`、`max_ms`（从发出请求到显示完成） |

  请求字段：`msgs`（消息条数）、`bytes`（响应体字节数）、`headers_ms`（发出请求到收到响应头）、`body_ms`（读完响应体）、`parse_ms`（解析 JSON）、`queue_ms`（响应就绪到界面线程接手）、`accept_ms`（界面线程接收，不含显示）。
  - 文件里没有会话 ID、标题、目录、主机、网址、模型名和任何消息文字。`tag` 是这个会话在本次运行中第几个被打开（`s1`、`s2`……），只用来区分同一个会话的多次打开；重启后重新编号。
  - 写入不占用界面线程：事件先进内存队列，后台线程最多每秒写一次；写入失败直接忽略；退出时最多等 200 毫秒把队列写完。
  - 格式、大小上限和“不含内容”由 `tests/message-pagination/SessionOpenLogTests.cs` 覆盖。各事件在什么时候写入见第 5.3 节。

### 3.2 凭据操作系统级加密（DPAPI）
- **加密机制**：
  敏感信息（Basic 认证密码、API 令牌、私钥）经由 Windows DPAPI（`DataProtectionScope.CurrentUser`）进行当前用户范围的操作系统加密，保存在本地。
- **配置与密钥分离**：
  `settings.json` 中仅记录抽象的 `CredentialId` 与端点元数据，不以明文形式序列化任何密码或 Token。
- **失败安全（Fail-Closed）**：
  当 DPAPI 凭据解密失败时，系统记录错误状态并拒绝连接，不静默降级为匿名访问。

---

## 4. 线程模型与调度规则

WinUI 3 应用具有严格的线程亲和性（Thread Affinity）：

```
┌────────────────────────────────────────────────────────────────┐
│               WinUI 3 STA / 主 UI 线程                         │
│  - XAML Visual Tree 渲染与布局更新                             │
│  - HWND 窗口消息、标题栏点击与拖拽                             │
│  - ITaskbarList3 COM 接口调用与任务栏角标绘制                  │
│  - AppNotificationManager 原生通知注册                         │
└────────────────┬──────────────────────────────▲────────────────┘
                 │ 派发后台任务                 │ DispatcherQueue
                 ▼                              │ 切换回 UI
┌───────────────────────────────────────────────┴────────────────┐
│                     后台工作线程池                              │
│  - OpenCodeClient HTTP REST 请求与 JSON 反序列化               │
│  - GET /api/event SSE 长连接与行缓冲读取                      │
│  - WebSocket 终端 VT 二进制字节流传输                          │
│  - BrowserRuntime Node 进程间管道通信                          │
└────────────────────────────────────────────────────────────────┘
```

- **UI 线程亲和**：
  所有与控件生命周期、动画、HWND 句柄和任务栏相关的操作必须在主 STA 线程上执行。
- **异步调度规范**：
  网络请求与数据流在后台线程池执行。数据就绪后，通过 `DispatcherQueue.TryEnqueue()` 切换回 UI 线程发布。对于高频 SSE 事件，后台管道在 50 毫秒窗口内进行节流批量合并，降低界面重排损耗。

---

## 5. 核心数据流与生命周期控制

### 5.1 数据源所有权（`OpenCodePageSource`）
为了防止跨会话串线与迟到的网络响应污染界面，FluentCode 引入了代际绑定的数据源机制：
- 每次服务配置或会话切换时，发布全新的 `OpenCodePageSource`（包含递增单调的 `Revision`）。
- 页面发起的每一个网络请求在启动时捕获当前的数据源引用与代际。
- 当数据返回时，若当前页面的数据源已经更新或撤销，迟到的响应将被静默丢弃，绝不会写入新会话。

**工作时防睡眠**：应用为当前 OpenCode 连接维护一个 `OpenCodeWorkMonitor`，每 10 秒通过 HTTP 核对整个服务的工作状态，每轮查询限时 5 秒。不依赖窗口、托盘、已跟踪会话或 SSE 连通；SSE 重连和工作事件只加快核对。空闲、短暂读取失败或 SSE 断开不会立即释放请求；独立计时器在距最近一次确认工作（从该轮查询开始计时）满 60 秒时释放，即使请求仍未返回。关闭开关、撤销连接或退出则同步释放，旧响应不能重新开启。

`WindowsSystemSleepGuard` 在持有期间只保留一个 `PowerRequestSystemRequired` 请求，每次确认工作时用 `SetThreadExecutionState(ES_SYSTEM_REQUIRED)` 一次性重置系统空闲计时，不影响屏幕关闭。释放时清除请求并关闭句柄。网络查询在后台执行；`runtime.log` 的 `SleepGuard` 记录保留请求的取得、释放及 Win32 错误，不逐轮记录。详见[后台模式](background-mode.md)。

### 5.2 状态仲裁与保护门（`OpenCodeInteractionGate`）
在权限审批与动态交互表单提交时，应用通过进程内互斥的 `OpenCodeInteractionGate` 协调：

```
 用户点击审批/提交 ──► EnterAsync(endpoint, session)
                          │
                          ├─► 重新读取服务端最新 Pending 状态（核对指纹）
                          │
                          ├─► 捕获有效数据源并在私锁内 BeginMutation
                          │
                          ├─► 执行单一 HTTP POST/DELETE
                          │     ├─ 204 Succeeded ──► CompleteMutation
                          │     ├─ 404/409       ──► Expired
                          │     └─ 断网/超时     ──► OutcomeUnknown (保持保护)
                          ▼
                       释放 Lease
```

- **排他执行**：同一会话下的并发操作被串行化，防止界面与通知双入口重复提交。
- **未知状态保护**：断网、超时、未明确 5xx 或读不懂的确认仍是 `OutcomeUnknown`，绝不自动重发。权限/表单/智能体的已有契约不变；新增会话操作恢复不借用其未知结果。
- **精确会话恢复**：gate 留存完整操作 ID、typed kind、目标指纹及必要 prompt ID/内容指纹；成对 composer/continuation 原子结算。只读 `TryPeekRetainedOperation` 不创建状态或授予写权限。`TryResolveRetainedOperation` 仅在同一租约下接受匹配快照，没有 TTL/到期、导航解除或并发写结算。
- **读取能回答的操作**：`OpenCodeOperationRecovery.ReadAndResolveAsync` 在持有 lease 时做一次有界读取：规范化 model（空 variant = default）、目标前台 active、精确 title、匹配本会话 typed 404 或 `time.archived`。当前相符/不同都解除该 readable kind 并说明；失败保留“重新读取”，下次消息历史读取再只读一次。Stop 缺席不是后台任务完成，model/rename 未匹配提示迟到覆盖风险。
- **prompt admission**：客户端 ID 与服务端生成规则相同，顺序仍用服务器响应/seq 和不透明游标。成功收据须回显 ID/原文；未知时 inbox-first 再精确 message-by-ID，严格匹配用户消息和 text 指纹，不用有限历史页的缺席作证明。找到才解除/原 token 清稿；找不到是“未确认发出”，带保护的增强/staged 发送继续锁定。只有用户同内容/同 ID 重发、重新读取或新鲜缺席加会话读取后的风险解除；当前 revert 另读，不能从 admission/command204 推断提交。
- **读不出因果关系的操作**：无 ID command/continuation、后台与插件回调的新鲜会话 GET 只启用显式未知解除，不能证明 effect。`ReadForExplicitReleaseAsync` 产生同一仍持有的 lease/快照/作用域/源撤销令牌绑定的一次性证明；默认取消的确认后才能 `TryReleaseUnknown`，保留草稿和未知结果。源撤销、换页、取消、错误 kind/scope 或失败读取均不解除；automatic history 恢复只读取。插件已有 acknowledgement 也要求这次读取，没有恢复已退役的 mutation UI。
- **来源与页面分工**：原有效来源/精确操作完成后端结算；旧页面不能改动新页面、草稿或 HWND。恢复 dialog 使用已有 STA/airspace 规则，不增定时器或后台 mutation。普通纯文本仍不新增共享锁，私有待查 ID/token 不是 mutation capability；迟到 prompt 提交后来撤回的既有风险保持记录，带保护的未确认发送仍拒绝 Stop。

### 5.3 打开会话：保留的消息窗口、首页与预取
目标是点击会话后立即看到它最新的消息。相关代码：`Pages/OpenCodePage.MessageBinding.cs`（保留）、`OpenCodePage.MessagePagination.cs`（接收与分页）、`OpenCodePage.MessagePrefetch.cs`（预取）、`Services/OpenCode/OpenCodeMessageWindowConnection.cs`（能否接上的规则）。

- **保留哪些**：每个有标签的会话，加上最近显示过的另外三个会话，各保留一个消息窗口（已加载的更早消息 + 最新一页 + 分页游标状态）。只在内存里，不写磁盘；连接来源变化时全部丢弃。有未提交回退（staged revert）的会话和正在发送过程中的会话不保留。
- **先确定底部，再选择行**：首次打开、尾部打开与返回会话在应用数据前设置跟随底部，第一轮只创建底部范围的行；数据窗口同时保留已测行高，恢复行高后才选择范围。接得上的预览核对不抢走用户已经向上滚动的阅读位置。惯性滚动期间不调用 `UpdateLayout`，每帧最多创建 5 行（可见范围优先），停下后完整实现所需范围，并沿用消息键阅读锚点。
- **会话视觉树 LRU**（`Pages/OpenCodePage.ConversationViews.cs`）：保留唯一 `MessageScroll` / `MessageHost`，最多一个活动视图加四个非活动视图。非活动视图仍在同一宿主中，但折叠、清空自动化 ID、断开视口与 Rendering 回调、关闭工具详情和上下文菜单、离开重试时钟；working 指示器监听祖先折叠停止。仅活动视图有 `OpenCodeMessageList`，所有页回调检查活动视图身份。命中同一绑定和同一数据窗口时不清空、不全量应用，直接在最新行显示；后台核对仍走原差量路径和回执门禁。标签关闭、来源失效、数据窗口驱逐或页面卸载清理缓存并移出宿主；卸载保留原活动视图的数据但断开视口，供页面重载恢复。
- **原生内容安全**：包含 `native_ui` 工具的整个会话不缓存视觉树，切换时释放卡片的 WebView2 / MediaPlayer / 原生运行时，只保留数据与行高。普通 Markdown 使用原生文本/图像；Mermaid 通过临时隔离渲染器生成图像，没有驻留 WebView。会话浏览器在独立浏览器宿主中，切换时关闭其输入并移回隐藏宿主；移动前按集合成员关系及逻辑/视觉父级脱离旧宿主，已关闭页面不再移动，页同步禁止重入。
- **上限**（单位是 `OpenCodeConversationView.EstimateMessageBytes` 的估算值）：

  | 项目 | 上限 | 超出时 |
  |---|---|---|
  | 单个窗口 | 12 MiB、600 条 | 只保留最新一页（“尾部”：丢弃更早消息，不保留游标，不带缺口标记）；最新一页本身超限则不保留 |
  | 全部窗口 | 48 MiB | 按最近使用顺序：无标签会话先缩成尾部，再丢弃；然后标签会话缩成尾部，再丢弃。刚离开的会话最后让出 |

  实测（`tests/opencode-session-return`，真实时间线控件，全部内容渲染过一次的最坏情况）：一个窗口实际占用的托管内存是估算值的 2.1 到 2.6 倍——中位大小的一页（100 条、1.4 MB JSON）估算 2.8 MiB、实际 7.5 MiB，十个这样的标签共约 75 MiB；48 MiB 估算值对应最多约 127 MB。其中大部分是每条消息缓存的指纹字符串，消息对象本身只占 1.7 MiB。
- **保留的窗口是预览**：切换时先画出保留的内容并滚到底部，然后照常向服务端刷新。刷新结果能接上（见下）就合并；接不上就像首次打开一样整段替换（丢弃更早消息、按响应重建游标、清除缺口标记），绝不把旧内容留在一个缺口上方。预览期间不请求更早一页；实时事件照常进入 reducer 但不显示，由这次刷新一并带出。这次刷新如果失败，旧内容保留并显示与普通刷新失败相同的提示；之后该会话的事件每隔至少两秒重新发起一次刷新，直到成功。预览本身不发布任何状态（不产生已读回执、执行状态或上下文统计）。
- **滚动与首帧**：向上滚动进入顶部 200 DIP 内即请求更早一页；若返回时仍在拖动或惯性滚动，等滚动静止且会话、来源和历史代际仍有效后再前插。视图用顶部可见行的键和行内偏移复位，不播放滚动动画。新增未测量行使用本会话的实测平均行高（64–320 DIP；尚未测量时 80 DIP），已接收行保持原估值直到实际测量或宽度变化；Fenwick 树索引行高前缀和与视口范围。命中保留视觉树时，右栏说明文字在首帧后的低优先级调度更新，终端归属仍同步切换。
- **能否接上**（纯函数 `OpenCodeMessageWindowConnection.Connects`，只比较消息 ID 及其顺序）：新的一页满足以下之一即接上——（一）它的第一条在已加载历史里，从那里起逐条相同，之后全是新消息；（二）已加载历史整段、按原顺序出现在新的一页里（新的一页从更早处开始），此时上方插入的消息沿用“加载更早消息”的阅读位置保持机制：跟随底部时继续在底部，否则视口顶部那一行不动。其余情况（没有交集、顺序不同、中间缺一条、ID 重复或无效、非空变为空）都算接不上。
- **首页与补页**：会话不在内存里（或只保留了尾部）时，切换后的那次刷新只取最新 30 条；第一帧显示之后立即用响应里的游标取一页更早的消息（100 条）。其他刷新一律取 100 条，包括发送、撤销、重做之后的那一次（那时要用已接纳的输入作为判断执行状态的基准，页面太短可能漏掉它之前的结束标记）。保留了完整窗口的会话，核对时取 100 条。补页合并之后，页面只做一件与执行状态有关的事：如果这个会话还没有记录过任何已结束的回合、没有被标记为运行中、也没有待定的重新基准，就把已加载历史里最后一个结束标记记为基准（只记录，绝不报告）。30 条的首页在当前回合超过 30 条时不含任何结束标记，没有这一步，该回合结束时会被当作“首次见到”而不报告。回合在补页到达之前就结束、或当前回合比已加载的 130 条还长时，仍然不报告。
- **预取与后台刷新**：切换后的第一帧之后，以及窗口从隐藏恢复可见时，为每个还没有保留窗口的标签读取一次（先读选中标签的左右邻居，再按标签顺序），一次一个；每次读取之前都等当前会话的第一帧，所以用户的切换总是优先。不在屏幕上的会话（有标签或有保留窗口）运行结束时，同样再读一次，每次运行只读一次。一次读取是一个状态请求加最新 30 条；结果按上面的规则并入或替换保留的窗口，从未显示过的标签只在总量放得下时才保留。读取不发布任何状态，失败时不提示，下次触发再试。
