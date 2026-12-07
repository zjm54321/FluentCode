# Composer 文档与 RichEditBox 适配器

## 唯一数据源

`OpenCodeComposerDocument` 是不可变的有序 `TextRun | InlineToken` 文档。token 持有不透明 ID、类型、原始值、可读标签及可选附件引用。图片 / PDF 编号分别按当前文档顺序连续为 1..k；删除、前插、撤销 / 重做均重新编号和更新标签，不改变 token ID 或附件引用。历史 high-water 仅保留兼容数据，不决定显示 / 发送编号。控制器不再用可变字符串加平行 span 表维护身份。

原生 story 的每个图片为一个 U+FFFC / UTF-16 位置；文档换行规范为 LF，适配器与原生 CR 双向转换，只移除一个不可删除的末尾 EOP，不 Trim 用户空格或换行。复制整段 run，不能逐 UTF-16 位置调用 ITextRange.GetText（它会扩展 surrogate pair）。

完整发送序列化随不可变文档一次计算：URL 保持原始值，提及为 `@id`，图片为 `[Image N]`，PDF 为 `[PDF N]`；同一遍历生成官方 agent/skill 的原始字符串偏移。发送的文件先按文档中附件 token 顺序排列，再附加无行内 token 的附件；各类第 N 个 token 对应各类第 N 个文件，不能使用附件创建顺序替代文档顺序。`Snapshot.Text`、菜单使用的 raw-coordinate 引用及旧页面命令兼容接口只是派生投影，不是编辑器标签文本或身份源。切片复制保留文档编号，不会重新授予 token/附件身份。

## 原生编辑收据

`OpenCodeComposerEditor` 是真实 RichEditBox，使用 `ITextRange.InsertImage`。不得持有 native live range 作为身份锚点：在对象左边插字会扩展该范围，原生 Undo 还会破坏相邻对象范围。

适配器在 SelectionChanged 保存编辑前选区，并在 PreviewKeyDown / KeyDown / CharacterReceived 刷新。TextChanging 从编辑前选区和编辑后 caret 推导精确插入/删除范围，校验范围外前后缀、surrogate 边界与存活对象顺序；删除重复标签对象依赖此收据，不按标签或字符串 diff 猜存活者。校验失败进入既有 held/recovery 流程。

粘贴、剪切、菜单转换/删除、浏览器插入、选定提及、图片插入与撤销/重做先产生模型事务，ACK 后再受保护地改写原生文档。Paste 在第一个 await 之前设置 Handled，只读取纯文本，或交给已有的附件暂存事务。内部拖放关闭。原生 UndoLimit=0，模型历史同时保留 token ID、附件引用与 anchor/head。

EditorSync 保留 baseline / input revision / 提交 ACK / reentrant predecessor / source-draft ownership 规则。待合并输入带文档观察；重入只能重基到自身前序 ACK。被拒输入不会被渲染或发送重试；新的真实编辑只恢复普通文本，不继承旧附件能力。原有 slot CAS、来源只读恢复及 accepted-draft handoff 不变。

## 组合输入、呈现与全屏

- TSF 组合期间不改写原生文档、移动选区或提交文档；Ended 后仍保留写保护，下一次 Normal 优先级调度先读取原生编辑器的最终文本，再释放视图保护并确认编辑。只读恢复可读取可见 preedit，不把它变成已提交模型。
- 预编辑期间 Enter 交给输入法；若 Enter 确认了组合，接下来 80 ms 内的尾随 Enter 被消费，不换行也不发送。若用空格、数字键等确认，不启用该保护窗口：收尾期间按下的新 Enter 在最终文本确认后最多发送一次，新的组合、Escape、失焦或切换草稿会取消这次发送。Shift+Enter 始终保留换行；全屏普通编辑仍用 Enter 换行、Ctrl+Enter 发送。
- 工具栏智能体 / 模型 / 强度在组合开始时按原有禁用样式变暗，在提交或取消的原生回调 drain 后恢复。composition state 独立通知页面刷新两处工具栏，不依赖 preedit 的模型文本事件（RichEdit 组合期间本来就不能发布模型编辑）。普通非 IME 输入不额外禁用工具栏。
- `@` 候选的 USER-edit arm 必须跨越相同文档的 ACK-only snapshot delivery：`Reconcile` 即使内容不变也会交付 snapshot；只有 `EditorSync.IsWriting` 的真实应用写回可以清除 arm，不能在候选计算前把刚确认的输入撤销。`/` 仍按已确认修订打开目录，组合提交后在 drain 边界评估。`!` 通过派生控件 `OnCharacterReceived` 的 base 前 `PreviewCharacterReceived`、仅在真实前置 caret=0 时进入独立终端；不能依赖 RichEdit 类处理器已消费的普通 CharacterReceived 事件，也不把 `!` 写入消息草稿。
- 仍为微软官方 WinUI RichEditBox；子类显式使用 `DefaultRichEditBoxStyle`，使其沿用旧 TextBox 的现代 TextControl 背景、边框、圆角和焦点资源，而不是子类的旧版默认模板。普通模式 padding 仍为 `12,9,12,9`；占位符只占一行，不能用 CJK 占位符撑高空编辑器。
- 位图显示 agent glyph + 名称、既有站点图标/受限 favicon + 简称、真实图片缩略图 + 图片 N。缓存含内容、编辑器实际主题/高对比度、字体、字号、有效文字缩放和 RasterizationScale。字号变化即使全命中缓存也排到属性回调之后再重投影，等 XAML 把新默认格式交给 RichEdit。重绘不是用户编辑，也不增加模型历史。
- 芯片不是可编辑 OLE 图片：以 handledEventsToo 处理 PointerPressed / DoubleTapped，将单击 / 双击定位到最近的字符边缘；从芯片开始拖动仍建立文字范围。键盘 Shift+Arrow、Ctrl+A 及范围复制 / 剪切不做全局选区折叠。PointerReleased 保留 Ctrl+click 链接打开和预览路由。原生对象 extent 偏离缓存尺寸时只重投影规范位图，不生成模型编辑或 undo；组合期间不介入指针选区或修复。
- 行高取同字体、字号及 `editor.TextScale` 的 Latin / CJK 全行度量，设为默认段落的 `LineSpacingRule.Exactly`（DIP × 72/96 转 TOM points）；组合前已设置，组合中不重新格式化。芯片高度不超过文字行高，图标 / 缩略图缩至行内。`InsertImage` 宽高与 ascent 都是 DIP，ascent 是位图标签的基线位置（不是 0）；RasterizationScale 只改变 PNG 像素数，不重复放大布局。位图按芯片的自然尺寸渲染（`RenderAsync(visual)`，不传尺寸：`RenderTargetBitmap` 的尺寸参数是 DIP，它自己再乘显示缩放）。`OpenCodeComposerNativeGeometry.ChipRaster` 给出图片盒子：宽度向上取到“整数 DIP 且整数设备像素”（125% / 175% 为 4 DIP 的倍数，150% 为 2 DIP 的倍数，芯片因此最多宽 3 DIP，余量平分到两侧），高度仍是行高；`FitPixels` 只裁剪或补透明像素。已知限制（1.2611.22 在 125% 屏幕上的截图实测）：PNG 的像素数不决定屏幕上的清晰度。WinUI 3 的 RichEdit（WinUIEdit.dll 的 `CImage::CheckSize` / `CImage::CreateBitmapSource`）绘制前用 WIC（Fant）把图片缩到它的显示矩形；XAML 宿主向它报告 96 DPI 和单位变换（microsoft/microsoft-ui-xaml，tag winui3/release/2.6.5，`src/dxaml/xcp/core/native/text/Controls/HWRenderTarget.cpp` 的 `GetDpi` / `GetTransform`），所以这个矩形就是 DIP 尺寸；XAML 再把这张“每 DIP 一个像素”的图按自然尺寸贴上去，由显示缩放线性放大（同一 tag，`src/dxaml/xcp/core/native/text/Common/D2DTextDrawingContext.cpp` 的 `HwRenderImages`）。因此显示缩放高于 100% 时，输入框里的位图芯片必然发虚，文字最明显；位图的分辨率、对齐和 DPI 元数据都改变不了这一点，只有 100% 时是一比一。因此芯片改由 XAML 实时绘制，见下一条。Left / Right 仍由原生编辑器按一个字符跨越芯片，旁边的 caret 不因位图变高。
- transcript / queued prompt 的原生 InlineUIContainer 以子元素底边为基线；共享芯片通过标签实测 descent 的负底 margin 对齐，不使用固定 20 高或 -4 偏移。
- 原生 patch 先备齐全部图片，再在一个同步、版本受保护的 UI turn 中写入。原生画面落后于已确认模型时，紧接粘贴的文字、surrogate pair 与删除先作为模型操作排队，不能被临时只读吞掉，也不能用旧画面的选区覆盖模型 caret；画面一致时的主题重绘不锁住普通输入。TOM SetText 只在同步受保护写入期间临时解除只读，之后恢复。
- 普通/全屏重挂同一个 RichEditBox 与伴随视图，不创建第二个编辑账本。组合中、有 pending receipt 或尚在渲染时拒绝重挂；ACK 后恢复焦点及方向性选区。处理 WinUI 旧宿主 Unloaded 延迟到新宿主 Loaded 之后的情况。
- 自增高只读取真实 viewport 完成布局后 TOM 首 / 末行的坐标差，加一行行高及相同 border / padding（AllowOffClient 保留滚动区外的行；surface DesiredSize 会被 viewport 裁切，不能代替全文高度）。不对 surface 做假想宽度的 Measure（RichEdit 在 Arrange 才换行），不临时修改约束再测量；按实际全文高度将 MinHeight 限制在 40 DIP 与五行上限之间。未达最大高度时滚动条 Hidden（仍允许 caret 滚动，不占宽）；达到最大高度才 Auto。工具栏单 / 双排的假想紧凑宽度只用独立文字 / 芯片宽度投影，不决定编辑器高度或滚动条。全屏仍重挂同一编辑器，在有限的全屏 viewport 中使用 Auto 滚动条。
- 紧凑宽度投影使用 `RichTextBlock` 的 `Paragraph` 承载 `InlineUIContainer`，不能放进 `TextBlock.Inlines`（WinUI 会返回 `E_INVALIDARG`）。芯片宽度读取已验证的规范位图尺寸，不在该投影中查询尚未布局的 TOM 对象。原生 patch 期间沿用上次完成的测量，`NativeLayoutReady` 后重新计算。
- 实时芯片层（`OpenCodeComposerEditor.ChipOverlay.cs`）：文档里每个芯片仍是一张 `InsertImage` 图片，盒子、ascent、替代文本都不变，只是图片换成 1×1 全透明 PNG（`OpenCodeComposerNativeGeometry.TransparentPicture`）；看得见的芯片是 `OpenCodeComposerBitmapCache.BuildAsync` 造出的同一个 XAML 元素（位图也由它渲染，两条路径只有这一个构造处），放在编辑器自身模板里 `ContentElement` 之上的一层 `Canvas` 中，随编辑器一起换宿主。这一层只负责画：不写文档、选区和焦点，`IsHitTestVisible=false`，不是 Tab 停靠点，自动化树里没有它的子节点（朗读仍读图片的替代文本）；指针命中仍走 `OpenCodeComposerEditor.Pointer.cs`。
  - 位置：图片在原生 story 里按对象字符找（`PicturePositions` / `TryMatchPictures`），所以模型与原生文本暂时不一致时（输入法组合、尚未接受的原生输入）芯片仍跟着图片走。横向取 TOM 矩形的 x，纵向取该行基线：`PlaceChip` 让标签基线落在 `RoundPixel(基线 × 缩放)`，滚动整体平移 `TextViewport.ScrollPixels`（`RoundPixel(-偏移 × 缩放)`，两次取整分开做，实测如此）。TOM 的“client”坐标是内容坐标；单击、Ctrl+单击、悬停及鼠标菜单按裁剪后的实际绘制盒命中，键盘菜单仍用光标位置。文字拖选和位图回退路径在视口与 TOM 之间应用同样的滚动位移。
  - 刷新只用实例事件（`TextChanging`、`TextChanged`、`SelectionChanged`、组合事件、焦点、`SizeChanged`、模板里 `ScrollViewer.ViewChanged`、一次渲染结束），没有静态事件，也不用 `CompositionTarget.Rendering`。
  - 选中：RichEdit 把选区里的图片反色，透明图片会变成一块白。芯片层用当前的选区底色盖住反色盒子，文字、字体图标和矢量标记用对比度更高的黑色或白色（高对比度下用系统 Highlight / HighlightText）；缩略图和站点图片保留原色。只有 RichEdit 自己显示选区时才这样画（选区的 Active 位，或设置了失焦选区色）。
  - 回退：模板部件找不到、几何调用抛出或返回非有限 / 空值、空闲时图片与芯片对不上，这个编辑器就改回不透明位图并保持到销毁（`FailChipLayer`，输出一行诊断，不重试）；改写完成之前旧芯片不撤，中间不会缺芯片。忙碌状态（组合中、受保护写入、渲染进行中、原生文本领先模型、编辑器尚无尺寸）不算失败；空闲时第一次读失败只在本轮之后再读一次（`OverlayStep`）。
  - 高对比度下芯片底色不透明，芯片两侧各留 1 DIP 给文本层画的光标。
  - 测量：`tests/richedit-prototype/chip-probe.ps1`（不显示在任何显示器上的测试窗口，不激活、不发输入、60 秒内自行结束）。125% 下实时芯片标签的边缘陡度为 1.00（位图为 0.77），标签基线与同行文字在同一像素行。
- `OpenCodeComposerNativeGeometry` 在 TOM / 位图调用前验证有限、正值和 ascent ≤ height；布局 DIP 尺寸向上取整，避免正的小数被截为零。composer 安全预算为图像 4096 DIP、每边光栅 4096 px、段落 1638 pt（至少一个 twip），不是声明 TOM 的最大值。段落 points 转换只移除一次文字缩放。URL 位图在原始粘贴事务提交前准备；尺寸无效时原文作为一次普通文本粘贴，撤销一次即恢复。后续原生图片插入失败只显式降级失败 token 为其原始文本，保留其他 token 身份和选区方向；其他失败继续使用既有 held/recovery 流程。粘贴、芯片指针与布局回调边界只拦截 COM / 参数异常，不使用全局异常吞噬。

## 回复丢失时的发送

- 普通文字和带附件的 prompt 都先生成客户端消息 ID，准备包含 ID 的同一份请求，严格核对收据里的 ID 与发送原文。文件/提及验证和 28 MiB 请求体预算包含 ID；不按消息 ID 排序或分页。
- 回复丢失、超时、读不懂或 5xx 后，在原租约下先读取 inbox，再用精确 ID 读取消息记录。找到相符的用户消息就显示“已发出”，按原始、未改动的草稿 token 清输入；编辑过或已换绑的草稿不清。消息已发出不代表助手已完成，也不能只凭历史存在推断仍在运行。
- 两次成功读取都没有找到 ID 时，带附件/增强发送及 staged continuation 显示“未确认发出”，保留发送、模型及撤回等保护。只允许用户选择相同内容与 ID 的“再发一次”、“重新读取”，或成功缺席读取加新鲜会话读取之后的“解除保护”。自动下次消息读取只检查 ID，不重发、不解除缺席保护。
- “相同内容”是实际发送的 text、文件内容与顺序、agents、skills/提及位置、delivery、endpoint 和 session 完全相同，按不含 ID 的真实请求指纹核对。草稿不同不提供旧 ID 重发，说明“草稿已改动”；409 废弃旧 ID。解除保护默认取消，警告旧消息仍可能到达，让后来新做的撤回变成最终结果并删除消息，解除后仍说不知道有没有发出，草稿保留。
- 普通纯文本发送不新增共享锁，只在私有草稿状态保留 ID/指纹及原 token，并提供再次读取；这不是新的草稿或写操作授权。槽位保持公开不透明，没有 binding/source/client/lease；保留的 token 只用于精确清稿。纯文本迟到消息可能提交后来撤回的既有风险未改变。带保护的不确定发送仍不能 Stop，因为 continuation 已占用控制槽。
- 发送已经找到但曾有 staged revert 时，另读当前 revert，说明现在仍有撤回或没有读到撤回状态，不把这些情况说成已提交。无 ID 的服务器命令及 remaining continuation、转入后台的读取只能显示当前状态：成功读取后提供显式“解除保护”，解除后仍未知，不清未知草稿或推断完成。未读到状态时只保留“重新读取”。
- 这些入口复用 `OpenCodeOperationRecoveryCopy`、现有通知/按钮/ContentDialog；确认时在同一租约下持有一次性新鲜读取证明，使用当前源/页面所有权和默认取消，XAML dialog 同步隐藏 native HWND。页面离开只阻止旧结果显示，不以离开本身解除保护。

## 待投递消息：排队 ⇄ 插入当前回合

- 服务端 inbox 仍列出的任一条用户输入都可反复切换，不论由哪个客户端发出（另一个 FluentCode、网页端、终端客户端，或本客户端在重启 / 切换会话之前发出的）。inbox 条目不记录发送方，`PATCH` 也不带任何归属参数，所以能否切换只看服务端当前列表，不看本页的发送记录。系统生成的 inbox 工作项（synthetic / compaction / move）不可切换。
- 待投递气泡（插入当前回合）左侧常驻一个只有图标的“改为排队”按钮：与输入框“当前回合结束后发送”按钮相同的时钟图标和 32×32 尺寸，使用系统 `SubtleButtonStyle`（无边框，悬停才有底色，处理中只变灰），悬停提示为“改为排队”，朗读名称为“改为排队：消息内容”（可能同时有多条待投递消息）。它不随悬停出现或消失，Tab 可达；气泡下方不再有说明文字或按钮，待投递行与送达后的气泡等高，送达时不跳动。右键 / Shift+F10 / 长按菜单保留同一图标的“改为排队”。
- 排队行（输入框上方）与之成对：可切换的条目在消息右侧常驻一个只有图标的“改为插入当前回合”按钮，图标是输入框发送按钮的纸飞机（`E724`，与排队的时钟一眼可辨），同样 32×32、`SubtleButtonStyle`，悬停提示为“改为插入当前回合”，朗读名称为“改为插入当前回合：消息内容”（可能同时排着多条）。它不随悬停出现或消失，Tab 可达，处理中只变灰；按钮占一个固定 32px 的位置，条目不可切换时该位置留空，消息文字不会因此变宽、变窄或换行。行内不再显示“当前回合结束后发送”的说明文字（列表标题的悬停提示和行的朗读名称仍说明投递方式）。
- 排队行的“撤回”也是常驻的图标按钮（撤回箭头 `E7A7`，与各处菜单里的“撤回”同一图标），紧挨在“改为插入当前回合”左侧，同样 32×32、`SubtleButtonStyle`，悬停提示“撤回”，朗读名称“撤回待投递消息：消息内容”。行内不再有悬停才出现的按钮，所以触摸时不存在看不见却能点中的操作。两个按钮各占固定 32px、相距 4px，逐行对齐，“改为插入当前回合”始终在行尾；“撤回”仍只对本页发出的消息提供，其他客户端的消息该位置留空，右键菜单里也不出现“撤回”。撤回的处理（进度环、成功 / 失败图标、是否放回输入框）不变。
- 排队行的右键 / Shift+F10 / 长按菜单与对话消息同一形状：复制、全选、复制整段，再按该行有哪些按钮加上同一图标的“改为插入当前回合”和“撤回”；菜单打开时读取状态，处理中或该行已被替换时这些项不可用。
- 排队列表的标题是一行纯文字：“排队 N 条 · 下一条：”加第一条消息的预览，放不下时以省略号结尾。预览里的链接写成下方那一行芯片上的简称（例如 `opencode #4821`），不显示完整地址，地址里的用户名和令牌也就不会出现在标题里；简称紧挨着文字时补一个空格。行内仍按原文渲染，图标由芯片显示。行内保持为文字的地址（代码里的、紧贴英文单词的）在标题里也照原样显示。标题不放芯片：标题本身是展开 / 收起列表的开关，里面不再嵌一个可以点击的控件。预览文字由 `OpenCodeLinkChipParser.PreviewText` 生成，与芯片用同一套识别和简称规则。
- 排队行、待投递气泡和已发送的用户消息都是已经写完的文字，结尾的链接和消息里其他链接一样立即显示为芯片。呈现器（`OpenCodeRichTextPresenter`）默认把文字当作可能还在输出：正好位于末尾的链接先保持文字，同一段文字停顿约 1.5 秒后才变成芯片，避免地址还没写完就闪成芯片；承载方知道文字不会再变长时设置 `TextIsComplete = true`，呈现器就不再等待（上述三处都已设置；助手消息的文字没有设置，行为不变）。哪个链接需要等待由 `OpenCodeLinkChipParser.PendingTail` 判定。
- 切换先读取当前会话 inbox，再发送一次 `PATCH /api/session/{sessionID}/inbox/{inboxID}`，最后回读 inbox；只有实际列表的模式决定排队行 / 插入气泡，不把 204 当作更改或投递证明。
- 已不在待投递列表、已经显示于对话记录、不是用户输入、处理中、服务端拒绝或结果未确认均给出简短提示。404 提示会话 / 消息不可用，409 提示服务端拒绝切换；两者仍尝试回读列表，不重试 PATCH。无法确认时不乐观修改，也不自动重试；后续列表显示请求的模式或条目已消失才解除该条目的未确认状态。确认空列表也会清理，而非当作未读取。
- 输入框 Enter 仍直接插入当前回合，独立排队按钮仍只负责新的发送手势；本次修改不记忆或重设计输入框发送模式。

## 撤回与恢复

`/undo`、`/redo`、消息菜单的“撤回这条及之后 / 恢复已撤回的内容”和撤回提示条上的“恢复”走同一条路径（`RunNativeRollbackAsync` → `OpenCodeSessionControlCoordinator.RevertAsync`）。不会改回文件的撤回直接执行；可能改回文件、或者判断不了时，先弹出选择框（见下面“改不改回文件”）。恢复不弹框。

**撤回到哪一条**

- 消息菜单：你自己发的每一条消息都可以作为撤回点，包括很早以前的消息。请求里带的就是那条消息的 ID。
- `/undo`：撤回你发的最近一条消息；已经有撤回时再用一次，就再往前撤一条，不需要先恢复。
- “你自己发的消息”由对话视图自己判断（`OpenCodeConversationView.IsUserBubble`，取自它画气泡时用的那份投影）：画成通知或小标签的行（指令通知、后台完成、“转入后台”通知、插件内部触发）不是气泡，菜单里没有撤回，`/undo` 也会跳过它们。AI 的回复不是撤回点。
- `/undo` 只看已经加载的历史；其中没有你发的消息时，才往前一页一页读（每页 100 条），读到一条为止。读不到某一页就停下并提示，不循环。

**发出的请求**

| 情况 | 请求（按顺序） |
|---|---|
| 会话空闲时撤回 | `GET inbox`（看有没有排队的消息）→ `GET session`、`GET message`（判断会不会改回文件）→ 需要时弹选择框 → `POST revert/stage {messageID}`（或加 `files:false`） |
| 会话运行中撤回 | `GET inbox` → `POST interrupt` → `POST experimental/session/{id}/wait`（最长等一次请求的超时，默认 30 秒）→ `POST revert/stage` |
| 恢复 | `DELETE revert` |
| 回复丢失、超时或读不懂 | 再加一次 `GET session/{id}`，用会话自己的状态判断有没有生效 |

- **改不改回文件**（`ReadRevertFilesAsync` → `SessionRevertFilePolicy.Evaluate`，都在同一个租约里，在停止和撤回之前）：先读一次会话状态，再从最新一页往前读消息（每页 100 条，最多 4 页，总共最长 10 秒），只看 AI 回复自带的快照信息（`snapshot.start`、`snapshot.files`），不保留正文。
  - 读到了撤回点、之后的回复都已结束、没有一条带文件：直接撤回，不弹框，请求体不带 `files`。
  - 之后的回复带了文件：选择框列出这些文件（“可能改回 N 个文件”），按钮是“撤回并改回文件”（默认）、“只撤回消息”、“取消”。
  - 判断不了（会话正在运行、有回复没结束、读取失败、4 页内没读到撤回点、读到不认识的消息类型）：选择框写“现在不知道会不会改回文件”，没有默认按钮。
  - “只撤回消息”发送 `{messageID, files:false}`。服务器在已有撤回的基础上再往前撤时，仍会把上一次撤回改回的文件改回去，所以只有读到“当前没有撤回，或上一次撤回没有改回文件”时才提供这个按钮；停止运行之前和发送撤回之前各再读一次，读不到或情况变了就不撤回，提示“没能确认文件能保持现在的样子，这次没有撤回。请再试一次。”。服务器的回答里文件数不是 0 时按无效回答处理。
  - 取消、关闭选择框、切到别的会话或标签页：什么都不发送，也不停止运行，没有通知。
  - 页面没显示在运行、服务器却回答正在运行，而且之前是按“空闲”判断的：停止之前再问一次（运行中的会话可能改了更多文件）。
- 不再读整段历史、权限、提问或运行状态，也不比较多次读取的结果。会话有多长，请求都是这几个。
- 运行中的会话：菜单项显示为“停止运行并撤回”，`/undo` 的说明里也写了会先停止。只有事先说明过，才会停止运行。页面没显示在运行、服务器却回答正在运行时，菜单撤回不会擅自停止，而是提示“会话正在运行。再点一次会先停止运行。”，下一次菜单撤回就照这句话做。
- 有消息在排队时不撤回，也不停止运行，提示“还有 N 条消息在排队。先在队列里撤回或发出它们，再来撤回。”。原因：撤回之后发送会把排队的消息一起删掉，恢复则会让它们开始执行，两者都不应该悄悄发生。
- 恢复不会停止运行：运行中时菜单项和提示条的按钮是禁用的，写着“先停止运行”。
- 输入框里有内容不影响撤回：撤回的文字接在已有内容后面，中间空一行；附件和已选命令保持不变。已选了服务器命令时，文字不接到命令参数后面，而是放在一条通知里。只放回文字：原消息带附件时提示一次“附件没有放回输入框，需要重新添加。”。
- 请求发出后切换到别的会话，请求不会被取消，结果照常确认；但不会在别的会话里显示任何提示或改动输入框。

**结果**

- 成功后没有通知：文字已经在输入框里，读屏会播报“已撤回，文字已放回输入框”“已撤回”或“已恢复”；对话下方出现撤回提示条。
- 没有生效时给出一条通知，每种原因一句话（都在 `OpenCodeRollbackCopy` 里）。如果这次操作已经先停止了运行，通知里会说明运行已经停止。服务器的原始错误文字不会显示。
- 回复没收到时不会重发请求，而是读一次会话状态：状态里的撤回位置就是这条消息，说明已经撤回；恢复之后状态里没有撤回，说明已经恢复。读到之后，会话的保护随即解除。
- 只有这次读取也失败，才显示“撤回结果未知”，通知上有“重新读取”按钮（只读一次状态，不发送任何修改）。之后每次读取这个会话的消息时也会自动再试一次，连接恢复后提示会自己消失并给出结果。离开这个会话再回来，同样会自动读取；仍然读不到就再显示一次这条通知。
- 服务器改回文件时出错（HTTP 500）：消息没有撤回，但部分文件可能已经改动，通知会明确这样说，不会说“没有变化”。
- 这个会话里别的操作（发送、停止、切换模型）结果未知时，不能撤回，先通过那次操作的读取/风险确认核对；不再提示必须重启。撤回的窄结算入口仍不会解除别的种类。

**撤回提示条**

有撤回时，对话最后一条消息下面有一条提示（`OpenCodeRevertBar`，在滚动内容里，位置就是截断处）：

- “已撤回 N 条消息 · 改回了 M 个文件”。N 是从撤回点起你自己发的消息数。点“改回了 M 个文件”在原地展开列表：已放回 / 已改回 / 已删除、路径、增删行数；最多列 100 个，其余只给数目。
- 目录没有文件快照（不是 git 仓库）时显示“已撤回 N 条消息 · 这个目录没有文件快照，文件没有改回”。只有服务器返回的文件列表里确实有文件，才会说改回了文件。
- “发送下一条消息后，就不能再恢复了。”
- “恢复”按钮，和 `/redo` 相同。

撤回点比已加载的消息更早时，页面会一页一页往前读，直到读到撤回点（撤回点离最新一页每远 100 条多一次请求），期间对话区显示“正在读取更早的消息…”。读到之后显示撤回点之前的对话和提示条。某一页读不到就停下，按现有方式提示；“刷新消息”可以重新开始。

文字和判断都在不依赖 WinUI 的类型里（`OpenCodeMessageRollbackPolicy`、`OpenCodeRollbackCopy`、`OpenCodeRevertBarPresentation`），由 `tests/opencode-session-controls/Program.cs`（请求顺序和各种回复）、`tests/opencode-composer-hookup/NativeActions.cs`（页面流程、通知文字、提示条内容）、`tests/opencode-session-return/TranscriptMenuTests.cs`（菜单和气泡判断）、`tests/message-pagination/Program.cs`（读到撤回点）覆盖。

### 撤回之后发送

撤回之后发送下一条消息，服务器会让这次撤回成为最终结果：已撤回的消息被永久删除，撤回时改回的文件保持当时的样子，不能再恢复。客户端不调用单独的 commit 接口，发送本身就是这一步。

- 普通消息（含带附件的消息），且这次撤回没有恢复文件：直接发送，不提示。
- 撤回改回过文件（会话 `revert.files` 非空，和提示条上“改回了 M 个文件”是同一个事实）：提示一次“发送这条消息？”，一句话说明已撤回的消息会被永久删除、改回的 N 个文件保持现在的样子。默认按钮是“取消”；取消后什么都不变，仍然可以恢复。撤回现在总是让服务器改回文件，所以只要那条消息之后 AI 改过文件，发送前就会有这一次确认。
- 服务器命令：即使没有恢复文件也提示一次“发送这条命令？”。204 只确认命令回调，不说明这次撤回是否已成为最终结果。剩余 continuation 保留保护；成功读取当前会话后可显式解除，仍不归因于命令回调或说操作成功，提示框说明不会自动重发。
- 发送时读到的撤回和页面上显示的不是同一次（其他窗口或设备又撤回了一条、页面还没读到这次撤回等）：不会按旧的认识直接发送，提示一次并用一行说明。
- 会话状态读不出来，或者之前有一次操作的结果未知：不提示也不发送，和以前一样给出“未发送”通知。

是否需要提示由 `OpenCodeSessionControlCoordinator.PrepareContinuationAsync` 决定（规则在 `SessionControlContinuationRule`），不是页面决定的：页面只把按下发送时显示的撤回位置（`SessionControlOrigin.ObservedStage`）和发送的种类交给它。它在持有会话租约的情况下重新读取会话状态，三个条件同时成立才放行：发送的是普通消息；读到的撤回没有恢复文件；读到的撤回就是页面当时显示的那一次。放行和确认后发送拿到的是同一种许可，都绑定在刚读到的那次撤回和当前草稿上，只能用一次。

提示框的文字和默认按钮在不依赖 WinUI 的 `OpenCodeContinuationConfirmationState` 里，由 `tests/opencode-composer-hookup/ContinuationActions.cs` 覆盖；放行规则由 `tests/opencode-session-controls/Program.cs` 覆盖。

撤回之后、发送之前，对话下方的撤回提示条一直在，写明发送下一条消息后就不能再恢复；每条消息的菜单里也有“恢复已撤回的内容”。

## 验证

协议回归：`tests/opencode-session-controls/run.ps1`、`tests/opencode-composer/run.ps1`、`tests/opencode-composer-hookup/run.ps1`、`tests/opencode-plugin-mutations/run.ps1`、`tests/opencode-session-return/run.ps1`、`tests/message-pagination/run.ps1`，均传新的 EvidenceRoot；编译 composer 的其他现有 runner 同样保留。新增 prompt/显式解除矩阵覆盖立即/后来读取、未确认保留、用户同 ID 重发、原 token 清稿、来源/种类隔离及新鲜证明；不会启动原生窗口或访问运行中的服务。

待投递切换回归：`tests/opencode-queued-withdraw/run.ps1` 编译真实页面投递处理器、收据投影、排队行、待插入气泡和触摸显示逻辑，以假的 HTTP handler / 原生控件边界覆盖三次连续切换、气泡左侧常驻按钮的结构与右键菜单项、排队行两个常驻按钮的结构与右键菜单项、其他视图仍在使用的触摸显示辅助逻辑、其他客户端消息的双向切换（本页无任何发送记录）、仅收据投影、空列表清理、204 后模式未变、404 / 409、撤回归属与来源 / 会话隔离；不访问运行中的服务或启动桌面窗口，也不证明屏幕上的实际外观。

真实适配器 scratch harness 不注册到 run-suite，不构建或启动 FluentCode：

```powershell
tests/richedit-prototype/build-run.ps1 -LogRoot <已有日志目录> -Adapter
# 手动输入法/朗读/显示缩放：加 -Manual；只编译：加 -BuildOnly
# 无 SendInput / 不改共享剪贴板的真实产品粘贴回归：加 -PasteOnly
```

它链接生产文档、收据、RichEditBox 适配器、位图缓存、URL parser、favicon policy 与 glyph 源码；只替换 controller boundary / snapshot host，不伪造 native TextChanging、SendInput 或 UIA。覆盖相邻重复标签删除、左边界插字、跨 token 替换、方向键/整选、模型撤销重做、复制/纯文本粘贴、EOP/CRLF/surrogate、UIA alt、实际富文本高度与双向重挂后的焦点/选区。组合重挂拒绝用实际适配器状态机模拟；不等于物理中文 TSF 验证。

`-PasteOnly` 加载实际 Debug `FluentCode.dll` 的 controller / view / editor，把 `DataPackageView` 交给原生 Paste 与 Ctrl+V 共享的 `RequestPaste` 处理器（不是仅调用下游 helper）。覆盖 URL、已有芯片旁的纯文本 / 多行文本、空草稿纯文本 / 多行文本、真实 TextScaleFactor / DPI、原生及紧凑高度测量、无效 ascent 的普通文本退化与一次撤销。共享桌面启动仍需 Active session、无现存 fixture 以及 capture lock；编译和等待不得持有锁。锁宿主可先 `-BuildOnly`，再以 `-SkipBuild -SingleAttempt` 启动；非空闲输入测试返回 75 给宿主释放锁后重试。

仍需手动验证：Microsoft Pinyin 中文模式连续两次组合与候选 Enter（包括芯片相邻/替换、首次粘贴新芯片后立即组合、全屏收起请求）；Narrator 实际语音；真实 100/150/200% 显示器缩放与基线/清晰度；Windows 10 19044。自动结果覆盖当前 Windows 主机，不替代这些项目。
