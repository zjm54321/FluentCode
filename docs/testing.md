# FluentCode 自动化测试指南

本文档全面介绍 FluentCode 的自动化测试体系、测试架构设计、测试套件运行方法以及全部 31 个关键 Runner 的技术覆盖范围。

---

## 1. 测试架构与设计哲学

FluentCode 采用严格的自动化测试策略，确保在快速重构与协议迭代中代码稳健：

- **源码直链编译（Source-Linked Headless Harness）**：
  大多数 Runner 不启动完整的 WinUI 窗口，而是通过 Windows .NET 11 的 `csc` 编译器，将真实的业务源码（`Services/**/*.cs`、`Models/**/*.cs` 等）与专用的轻量测试夹具直接编译，开启 `/warnaserror`，保证核心逻辑的自动化测试覆盖。
- **产物隔离与候选不变性（Immutable Candidate Checks）**：
  测试套件的驱动脚本（`tests/run-suite.py`）要求输出根目录必须为全新创建的路径。在执行测试前后，驱动程序会校验 Git 跟踪及未跟踪的工作区文件哈希，确保测试过程不会产生残留垃圾或篡改源码。
- **环境隔离（Disposable Sandbox）**：
  涉及应用启动与持久化测试的用例（如 `startup-smoke`），通过设置环境变量 `FC_STARTUP_SMOKE_ROOT` 强制将数据与配置重定向至临时沙盒目录，绝不读写用户的生产配置目录 `%LOCALAPPDATA%\FluentCode`。

---

## 2. 运行完整测试套件

所有命令都从客户端仓库根目录执行（独立克隆根目录，或父仓库中的 `clients/windows` 子模块目录）。在 WSL（Linux）环境下，保留原有 Windows PowerShell / `wslpath` 调用方式：

```bash
# 规划并依次执行所有 31 个测试用例（需要指定一个全新的产物输出目录）
python3 tests/run-suite.py --root "artifacts/fluentcode-import-suite-$(date -u +%Y%m%dT%H%M%SZ)" --execute
```

在原生 Windows Python 3.12+ 和 PowerShell 7 环境下，加 `--windows`，无需安装 WSL。`pwsh` 和 .NET 11 SDK 必须在 PATH 中：

```powershell
python tests/run-suite.py --windows --root "artifacts\windows-ci-suite-$(Get-Date -Format yyyyMMddTHHmmss)" --execute
```

- 若省略 `--execute`，驱动脚本仅打印执行计划与各个 Runner 的参数配置。
- 输出目录必须是客户端 `artifacts/` 下的全新目录；旧有 `scripts-move-suite-*` 等命名仍可使用。候选哈希限定为当前客户端仓库的输入文件，不包含父仓库的 Linux 内核文件。
- 测试过程中会输出每个 Runner 的耗时与执行状态，并在指定的证据目录下输出每个用例的日志（`results.json`、编译日志与执行快照）。

`tests/opencode-revert-live/` 另有一套真实服务器的撤回 / 恢复检查，没有注册到自动化套件或 CI。它自己启动一个用完就删的服务器和本地脚本模型，在临时 Git 仓库里检查消息与文件，不连接你正在用的服务，也不打开窗口。在 WSL 中从仓库根目录运行 `bash tests/opencode-revert-live/run.sh`；同一台机器上还有别的自动构建或测试在跑时，用 `LIVE_RUN_WRAPPER` 给 Windows 那一段（编译和检查，约五秒）加上它们共用的锁，例如 `LIVE_RUN_WRAPPER="flock <锁文件>" bash tests/opencode-revert-live/run.sh`，让它排队执行。需要本机已有的 OpenCode、Bun 和 Windows .NET 11 SDK，日志与检查结果的路径会在结束时打印出来。

它检查的是：没改文件时直接撤回；改了文件时的三种选择（撤回并改回文件、只撤回消息、取消）；撤回更早的一条消息；把已有的撤回点再往前移；下一条消息发出后撤回不能再恢复；运行中先停止再撤回；消息超过 100 条；有排队消息时拒绝撤回。它只说明客户端的撤回逻辑和真实服务器对得上，不包含界面上的菜单和对话框。

### Windows CI

`opencode-qol` 父仓库的 `.github/workflows/windows-client.yml` 递归检出子模块，使用短路径 Windows 克隆、.NET 11 SDK 和原生 `--windows` 模式。父仓库的 gitlink 更新触发 CI；只向客户端独立仓库提交不会自动推进父仓库的锁定版本。先准备 BrowserRuntime，再运行 Debug 构建以恢复 NuGet 依赖。套件用 `--exclude startup-smoke` 运行其余 **30 项**；这些默认入口不启用 `-RealWsl`、`-PanelFeedback` 或现场 OpenCode 后端。浏览器审计使用自建回环夹具；若未安装 Chrome，现有 Chrome 专项用例会明确跳过。

随后单独运行 Release 发布和 `tests/startup-smoke/run.ps1 -PublishDirectory <本次发布目录>`，避免冒烟测试重复发布；再构建自包含 MSIX，解包校验清单与载荷哈希。工作流上传发布目录、未签名 MSIX 及测试证据，仅 `fluentcode-v*` 标签触发 Windows Release ZIP/MSIX。Linux 的 `v*` 发布工作流保持独立；CI 不提供签名证书，MSIX 需签名后才能安装。构建、签名与手动安装步骤见 [MSIX 指南](msix.md)。

原生构建和启动冒烟脚本的相对 `-EvidenceRoot`、`-PublishDirectory` 均以客户端根目录（`clients/windows`）为基准，不依赖 PowerShell 启动时的进程工作目录。

---

## 3. 核心测试清单（31 项关键测试）

自动化套件共包含 **31 个测试项**（29 个 PowerShell 测试 + 2 个 Node.js 运行时测试），下表顺序与 `tests/run-suite.py` 的执行顺序一致：

| 序号 | 测试 Runner 路径 | 核心验证范围 |
|:---:|---|---|
| 1 | `tests/opencode-auth/run.ps1` | BaseUrl 格式校验、DPAPI 凭据加密与解密、Basic 与 Bearer 认证请求头组装、禁止自动重定向与凭据脱敏 |
| 2 | `tests/opencode-connection/run.ps1` | HTTP 连接生命周期、端点拼接规范、请求超时强制熔断、取消令牌链与异常信息脱敏 |
| 3 | `tests/opencode-ssh/run.ps1` | SSH 连接：`ssh` 命令行与 `-o` 参数转义、主机密钥校验与独立的 known_hosts 文件、隧道进程归属与进程退出时的 Job 清理、凭据脱敏；使用隔离文件、伪 CLI、回环 socket 与自有无窗口进程，不连接真实主机 |
| 4 | `tests/opencode-pairing/run.ps1` | V2 一次性配对链接解析、合法性校验、显式 GET 兑换流程与非自动持久化约定；生成配对码、各连接类型的地址、可编辑链接框（二维码内容、可用性、换配对码时保留地址）与按服务记住的地址（只存地址、独立文件、损坏内容忽略） |
| 5 | `tests/opencode-event-sync/run.ps1` | SSE 事件流解析、50ms 批量合并、断线恢复；真实页面处理函数/权限卡片/遮罩的子会话请求归属、回复 HTTP/Gate、初始 pending/重连/回退、父子导航、忙碌/IME 与未知拒绝恢复（原生控件为替身） |
| 6 | `tests/message-pagination/run.ps1` | 会话消息历史双向分页拉取、不透明 Cursor 游标维护、增量更新与分页边界对齐；打开会话的全过程：内存里保留的消息窗口（保留哪些、上限、收缩顺序、核对后接上或替换）、首页 30 条与随后的更早一页、后台预取与运行结束后的刷新、切换时的显示状态序列、计时记录的格式；撤回点比已加载消息更早时逐页读到撤回点（每 100 条一次请求、读到即停、一页失败即停且轮询不重试、会话变化即停） |
| 7 | `tests/opencode-view-ack/run.ps1` | 界面确认机制、未处理提示同步、会话未读计数与已观测执行状态 |
| 8 | `tests/opencode-observations/run.ps1` | 权威会话状态、active 快照与 idle 终态；未打开子会话/孙会话权限和表单的通知跟踪、无关根排除、重连与跟踪退役，保留 root-only 完成通知规则 |
| 9 | `tests/notification-form/run.ps1` | 原生 Toast 通知组装、交互按钮与输入表单 Nonce 映射、`OpenCodeInteractionGate` 仲裁与未知结果锁定；真实提问卡片/遮罩的“其他”单多选输入、延迟焦点与刷新保留回归（受控调度/原生控件替身，不是物理输入法自动化） |
| 10 | `tests/opencode-composer/run.ps1` | 不可变文档、重复标签/相邻 token 编辑收据、属性测试、模型撤销/重做、原始发送/复制偏移，以及原有输入账本、字符触发器、多模式草稿与持有恢复协议 |
| 11 | `tests/opencode-composer-hookup/run.ps1` | 输入区按键管线：隧道阶段 Enter 拦截、Shift+Enter 换行、IME 中文输入法 80ms 选词保护、发送与停止按钮动态切换；撤回 / 恢复的页面流程：不弹提示框、`/undo` 的目标与跳过非气泡行、任意消息作为撤回点、输入框有内容时把文字接在后面、运行中先停止再撤回、排队消息拒绝、每种失败的通知文字、回复丢失后按会话状态判定、离开会话期间结果未知时回来自动读取、撤回提示条的内容（含无快照目录） |
| 12 | `tests/opencode-commands-attachments/run.ps1` | 斜杠命令目录读取与 204 回调确认；附件 Base64 编码、MIME 白名单、单文件与总容量大小硬上限截断 |
| 13 | `tests/opencode-queued-withdraw/run.ps1` | 服务端收件箱（inbox）排队条目展示、本地归属校验与消息安全撤回 |
| 14 | `tests/opencode-plugin-mutations/run.ps1` | MCP 服务连接/断开控制、插件运行状态查询、动态功能声明与连接详情浮层模型 |
| 15 | `tests/opencode-session-controls/run.ps1` | 会话控制流：运行期中断（Interrupt）、Agent 角色热切换、大模型切换与会话元数据修改；撤回 / 恢复（`RevertAsync`）：只带 `messageID` 的请求、1,000 条消息的会话也只有一次队列读取加一次请求、停止 → 等待 → 撤回的顺序与各自失败、409 的处理、回复丢失时一次状态读取在两个方向上的判定且不留保护、状态也读不到时的未知与“重新读取”、保留在仲裁门里的撤回由后来的页面按指纹判定、`ResolveRevertUnknown` 不触碰其他操作的未知状态 |
| 16 | `tests/opencode-session-ui-state/run.ps1` | 会话前端运行态投影、正在执行动效短语（Working Phrases）上下文匹配与状态同步 |
| 17 | `tests/fluent-motion/run.ps1` | Fluent 物理动画令牌、贝塞尔曲线参数计算、系统动画设置与用户“减弱动态效果”偏好仲裁 |
| 18 | `tests/startup-smoke/run.ps1` | **端到端发布冒烟**：编译并发布 Release 产物，拉起独立沙盒进程运行至少 15 秒，验证 HWND 句柄可用性与 UI 调度器就绪标记 |
| 19 | `tests/opencode-session-return/run.ps1` | 子代理会话层级导航、祖先链（Ancestry）拓扑合法性复核与一键安全返回原点；用真实时间线控件测量保留窗口的实际内存（`KEPTMEM` 行）和接收一页消息时界面线程的耗时分布（`ACCEPT` 行）；消息菜单的撤回 / 恢复：你发的每条消息都有撤回、运行中的菜单文字、恢复在运行中禁用、对话视图对“是不是你发的气泡”的判断与 `/undo` 目标一致（每种通知行各一个样例） |
| 20 | `tests/opencode-capabilities/run.ps1` | 服务端特性嗅探、目录级扩展指令发现与多工作区环境配置适配 |
| 21 | `tests/opencode-browser-engine/run.ps1` | 会话级浏览器工作区生命周期、WebView2 与外部 Chrome 引擎切换、未保存设置脏状态导航拦截 |
| 22 | `tests/browser-runtime/run.ps1` | 离线浏览器运行时 C# 宿主集成、反向隧道回调（`tunnel.open/read/write`）、CDP 代理与 Lighthouse 审计 |
| 23 | `tests/opencode-browser-settings/run.ps1` | 浏览器配置持久化、用户数据目录隔离、回环代理白名单与禁止自代理循环 |
| 24 | `tests/desktop-bridge-qol/run.ps1` | 桌面增强 QoL 功能：紧凑 Token 格式化（如 `82.3K` / `1M`）、Billion 上下文遥测与压缩块列表投影 |
| 25 | `tests/opencode-persistent-pty/run.ps1` | 原生终端卡片布局、WinUI 空域（Airspace）同步遮挡与恢复、Windows Terminal 子窗口生命周期 |
| 26 | `tests/opencode-persistent-pty-transport/run-backend.ps1` | 终端底层 WebSocket 传输协议、VT100 字节流解析、服务端权威网格尺寸协商（Resize）与控制权接管 |
| 27 | `tests/opencode-tool-presentation/run.ps1` | 工具行呈现：会话/终端类工具按精确名称命名与配图标、不套用文件读取/差异视图，会话工具两代输出（session-reader 0.1.2 与 0.2.0 的各种读取方式、截断说明、认不出时回退）的解析与工具行文字，通用详情构建与分组仅标题行悬停高亮；悬停预览与来源行之间让出相邻一整行、详情浮层跟随应用/Windows 主题、大详情视图对读屏软件标为带名称的对话框且标题为一级标题、悬停预览只接没有被其他控件用掉的 Esc 并在预览关闭时停止监听（规则按真值表执行，接线读语法树；读屏实际读出的内容和按键本身不在此覆盖）、完成通知使用 Fluent 完成/出错字形；悬停提示文案简洁，快捷键统一为“名称（快捷键）”，并保留标题、路径等隐藏值 |
| 28 | `tests/opencode-tabs/run.ps1` | 标题栏标签的保存与恢复：顺序与选中项往返、损坏/更高版本文件、恢复前不写入（连接失败后退出保留原文件）、重连后恢复、已删除会话移除、列表外会话按 ID 查询、通知目标优先、不同服务器互不影响、首页不记录、设置标签唯一、延迟合并写入与原子替换、恢复失败后不写入、列表到达前的 404 不算删除、退出保存后不再写入、按 ID 读入的会话不增加刷新页数 |
| 29 | `tests/native-ui/run.ps1` | 原生卡片：OpenUI Lang 1.4.1 解析器一致性、命名/递归 `$defs` 与本地响应式运行时；不依赖 WinUI 的渲染规则（颜色对比度、百分比长度、弹性份额、图标字形）、按压块规则、地图瓦片与导航、媒体与地图外框 |
| 30 | `tests/browser-runtime/runtime.test.mjs` | Node.js 侧运行时单元测试：本地 HTTP/CONNECT/WebSocket 隧道代理、TCP 半关闭与背压控制 |
| 31 | `tests/browser-runtime/audit.test.mjs` | Node.js 侧审计单元测试：真机 Lighthouse 快照审计、CDP 会话扁平化与审计取消清理 |

---

## 4. 独立桌面回归测试（Theme Refresh Regression）

除了无人值守的 31 项自动化套件外，仓库中还包含一项针对 Windows 桌面环境的真机主题刷新测试：

- **脚本路径**：`tests/theme-refresh/run.ps1`
- **执行方式**：
  ```powershell
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\theme-refresh\run.ps1 `
      -PublishDirectory "<Release发布目录>" `
      -EvidenceRoot "<全新证据目录>"
  ```
- **测试机理**：
  该用例在同一进程中测试动态深浅主题刷新。测试脚本会通过修改 Windows 注册表 `AppsUseLightTheme` 键值并在系统广播 `WM_SETTINGCHANGE` 消息，模拟真实的 Windows 系统在浅色与深色之间往复切换（Light → Dark → Light）。
- **校验内容**：
  启动内置测试桩，捕获 XAML 视觉树并比对像素：
  - 窗口 Mica 底色与实色回退更新。
  - 品牌文字标（Wordmark）与第三方模型提供商图标（OpenAI、DeepSeek 等）的 SVG 矢量图是否即时反色。
  - 原生终端着色器与快速访问编辑器按钮的前景继承色是否正确更新。
  - 测试结束前在 `finally` 块中**严格还原用户原有的 Windows 系统主题设置**。
> **注意**：由于该测试会直接改变宿主 Windows 桌面的外观，因此故意排除在全自动套件之外，需开发者手动触发。

---

## 5. 原生卡片静默取图（Card Probe）

`tests/card-probe/card-probe.ps1` 不在自动化套件内，用来看一张原生卡片在产品渲染器里实际长什么样：它启动独立的小程序 `CardProbe.exe`（不是 FluentCode），在一份 Debug 发布目录的副本里加载产品程序集和产品的资源字典，用产品的 `OpenCodeNativeUiPartView` 渲染 `.oui` 文件，每张卡片输出一张图片和一行布局数据（单位 DIP）：表格各列宽度、各行高度，单选项圆圈与标题的位置，失败卡片的错误条，被截断的文字，以及图片上会显出来的四类问题：子元素超出父元素（`past-parent`）、同一排里的兄弟元素互相重叠（`overlap`）、图标或单选圆圈离所在控件的边框不足 4 DIP（`glyph-at-edge`）、圆圈或复选框的中心与首行文字的中心相差超过 2 DIP（`mark-off-line`）；绘制时 XAML 报出的错误记在同一行的 `faults` 里。窗口放在所有显示器之外，不激活、不置顶、不进任务栏和 Alt+Tab，不发送键盘鼠标输入、不碰剪贴板；进程 50 秒内自行退出，脚本在 60 秒时结束整个进程树并报告是否有残留进程。运行方式：先构建产品，再执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/card-probe/card-probe.ps1 -Build -Out <新目录> -Cards <.oui 文件或目录> [-Theme light|dark] [-Scale 125|100|0] [-Width 808]`。加上 `-ErrorPaths` 会把通向错误条的其它路径也走一遍：失败的卡片再上报一次（日志里的 `REPEAT` 行，错误条必须还是同一个），渲染成功的卡片让渲染器在重绘和主题切换时各失败一次（数据行 `名称+repaint-fails`、`名称+theme-change-fails`）。`-Scale 0` 用显示器自身的缩放并以 `PrintWindow` 取图，这才是屏幕上的真实画面；指定缩放（默认 125）时图片是 XAML 自己的渲染结果，文件名以 `-not-evidence` 结尾，不能当作外观的证据，这种方式只用来核对布局数字。`-Scale 0` 的图片也只有在显示器醒着时才算证据：显示器休眠后合成器不再出新的画面，`PrintWindow` 可能拿到旧画面，而显示器列表看不出休眠（休眠的显示器仍在列表里；显示器关闭时 Windows 只报告一块 1024×768、100% 的显示器）。因此探针对每张图片检查两件事：取图时距离上一次键盘鼠标输入的时间短于显示器的关闭时限（脚本从当前电源计划读取），并且这张图与放入卡片之前拍下的空白页不同。两项都满足，文件才叫 `名称-主题-缩放.png`，否则同样以 `-not-evidence` 结尾；日志里每张图有一行 `EVIDENCE`，脚本开头的 `DISPLAY` 行给出空闲秒数、关闭时限和显示器是否醒着。加上 `-RequireAwake` 时，显示器已休眠就什么也不启动并以 5 退出。探针只读取上一次输入的时间，从不唤醒显示器。`-Scale 0` 时高卡片要分页取图，用 `-Batch 8` 让每个进程只画 8 张。

数据行里还有两组用来核对改动的数字。`shape` 是由卡片里每个元素的类型和位置算出的指纹，完整文本在 `<输出目录>/shape/名称-主题-缩放.txt`：同一张卡片在两次构建里指纹相同，布局就完全相同，所以改动渲染器之后可以对全部卡片比较前后两次的指纹，看哪些卡片变了、变在哪里。`tables` 列出卡片里每张表格规划列宽的次数（`plans`：渲染器在表格外层容器的测量阶段按父级给出的宽度规划，并自己计数，这里读的就是这个数；1.2611.24 及更早的构建没有这层容器，按“首次渲染 1 次，之后表格宽度每变化 1 次”计，与当时渲染器重新规划的条件相同）、父级最后一次给出的宽度（`offer`，不限宽时为 `unlimited`）、表格宽度每次变化后的值（`widths`，来回变化说明规划没有稳定）、是否已经稳定（`settled`）和各列最终的宽度与设定（`columns`）；`-TableQuiet <毫秒>` 设定表格宽度多久不变才算稳定（默认 1500）。`layout` 是这张卡片从放入页面到报告为止的布局开销：`passes` 是页面完成的布局次数（静止的页面为 0，所以卡片引起的每一次都算在内），`sizes` 按顺序列出卡片自身取过的每个尺寸（多于一项说明卡片被重新布局，同一尺寸再次出现说明尺寸来回变化）；两者都在取图之前读取。`-PopoverContent` 把每个 Popover 要显示的内容放进一个 `FlyoutPresenter`，排在卡片下方一起布局，用来量弹出层里的表格；它不打开任何弹出层（打开的弹出层是另一个窗口），所以得到的是布局数字，不是弹出层的实际画面。

布局无法稳定的卡片（XAML 的 layout cycle：错误 `0x802B0014`，或 `UpdateLayout` 抛出的 `0x88000FA8`）记在该卡片数据行的 `faults` 里，不取图。出过这种错误的页面此后不再布局任何内容，把卡片拿掉也一样，所以探针画完这张卡片就以 7 退出，脚本为它后面的卡片另起一个进程（`PROBE` 行里的 `stopped-after`），一张这样的卡片不会让后面的卡片漏测；这个退出码不改变脚本自己的退出码，要找这类卡片就看 `faults`。加上 `-Passive` 时探针自己不请求布局，错误会像在产品里那样到达应用的未处理异常处理函数（日志里的 `UNHANDLED` 行和数据行的 `unhandled`），数据行的 `live` 记下放着这张卡片时页面是否还在布局：3 秒内完成的布局次数和新到的错误数，以及在卡片下方新加的一行文字是否得到尺寸、改字后宽度是否跟着变。

`-Media on|off` 看卡片里的图片、播放器和地图自己做了什么：开关“自动加载图片、音频、视频和地图”通过探针自己的设置文件传给产品的设置服务（`on` 不写文件，即默认值；`off` 写入例外项），卡片先被滚到可见区域之外再滚回来，探针最多等 30 秒，直到没有元素还在加载，然后在 `MEDIA` 行里用 JSON 写出卡片里每个媒体元素和按钮的状态（`items`）以及联系过的主机和请求次数（`hosts`）。`on` 会真的访问卡片里写的地址，所以只用于地址可以访问的卡片；`off` 的 `shape` 指纹应与改动前的构建相同。每次只跑一张卡片。

`-FocusJump` 不画卡片（仍要给 `-Cards` 一个文件），用来看“没有控件处理的点击”把焦点送到哪里：一个原样的 `ScrollView` 里放一列内容，顶部一个控件，中间 3000 DIP 空白，底部一个按钮、一块代替图片的色块和另一个按钮；滚到底部后，探针调用 `ScrollView` 在收到未处理的左键点击时自己调用的 `Focus(Pointer)`，再依次让底部按钮获得焦点后隐藏、用键盘方式聚焦顶部控件、调用产品的 `NativeUiFocus.Release` 后隐藏，每一步在 `FOCUS` 行里写出滚动位置和焦点所在的元素。顶部控件分别用按钮和文本框，`ScrollView` 分别按自身样式（不是 Tab 停靠点）和按修复后的设置（是 Tab 停靠点）各做一遍。探针不发送任何输入：它先把自己的窗口设为禁用，Windows 因此不会把键盘焦点交给它，窗口不可能被激活；代价是 XAML 在这种情况下不触发 `GotFocus`，所以控件得到焦点后自己做的事（文本框把自己滚进视野）不会发生。这些行说明的是焦点去了哪里，不是视图随后是否跳动；后者只能在真实窗口里用鼠标确认。

`-PxSweep` 也不画卡片（仍要给 `-Cards` 一个文件，并给 `-Scale`，一个进程只测一个缩放）：对 1 到 2000 个设备像素，把长度写成 `px / 缩放` 交给 XAML 布局，再看测量时给到子元素的宽度、期望尺寸、排列尺寸和位置乘回缩放后是不是原来的像素；日志里每种写法一行 `SWEEP` 和一行 `HEAD`。结论见 `tests/card-probe/PxSweep.cs` 文件头：非整数缩放下，测量时给出的宽度会被向下取到整像素，每经过一层原生元素还可能再少一个像素，排列尺寸和位置则不变。

`-Resize` 在同一个进程里把一张已经排好的卡片依次改到 511、340、240，再回到最初的宽度，然后（给了 `-Scale` 时）把缩放改成 100% 再改回来，每一步之后都按平常的方式报告一次（`name+511`、`name+340`、`name+240`、`name+back`、`name+s100`、`name+sback`）。`name+back` 的元素框必须与 `name` 相同，`name+340` 必须与单独一个进程在 340 下排出的相同；否则说明布局留着别的宽度下的尺寸。配合 `-Batch 2` 使用。`-Automation` 另外写出 `automation/` 下每张卡片的自动化树（有自动化对等体的元素，按顺序）。`-FlexHarness` 不画卡片：把 Uno Toolkit 的 FlexPanel、DevWinUI 的 FlexPanel 和原生 StackPanel 放在一起，测嵌套深度下的测量次数、在一个宽度测量而在另一个宽度排列、以及“长文本加按钮”的一行（日志里的 `DEPTH`、`SQUEEZE`、`ROW` 行），以及卡片 Grid 面板在“刚好不够两列”的宽度测量、再宽两个设备像素排列时是否仍按测量时的列数摆放（`GRID` 行，结尾必须是 `consistent`）；这是选用 Uno 面板的依据，升级该包时要重跑。`tests/card-probe/layout-slice.oui` 是布局用的切片卡片（长文本、按钮行、带标签的输入、单选卡片、可点的表格、彩色 Box 里的卡片、按份额分配的 Box、并排两列、图片旁的文字）。
