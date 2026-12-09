using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode;
using FluentCode.Services.Rendering;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Automation;
using Windows.Storage.Streams;
using HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment;
using VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment;
using Visibility = Microsoft.UI.Xaml.Visibility;

namespace FluentCode.Pages.OpenCode;

/// <summary>OpenCode 消息富文本的呈现样式。</summary>
public enum OpenCodeRichTextStyle
{
    /// <summary>正文（助手 text 部件 / 用户消息）：默认字号、不透明。</summary>
    Body = 0,

    /// <summary>思考过程（reasoning 部件）：12px、75% 不透明。</summary>
    Reasoning = 1,
}

/// <summary>
/// OpenCode 消息富文本呈现器：把一段消息源文本（Markdown，或作为 Markdown 处理的 HTML 片段）
/// 转成<strong>原生控件子树</strong>（<see cref="RichTextBlock"/> / <see cref="Paragraph"/> /
/// <see cref="Run"/> / <see cref="Grid"/> / <see cref="Border"/> 等）。
/// </summary>
/// <remarks>
/// <para>
/// 普通 sealed 业务类（<strong>不是</strong>控件子类）：构造时创建同一实例的根
/// <see cref="StackPanel"/> 并经 <see cref="Element"/> 暴露；不派生控件、不自定义模板、不重写测量、不自绘、
/// 普通 Markdown 不创建 WebView；Mermaid 和 LaTeX 由独立渲染器生成原生图像。
/// </para>
/// <para>
/// 安全边界（<strong>唯一</strong>复用共享 <see cref="SafeContentRenderer"/>，未削弱其策略）：
/// <list type="number">
/// <item>源文本先经 Markdig（本地管线，HTML 保留）转为 HTML——这是共享
/// <c>SafeContentRenderer.RenderMarkdown</c> 的 <c>DisableHtml</c> 语义之外的<strong>本 helper 局部管线</strong>，
/// 用于保留安全 inline HTML；<strong>未修改</strong>共享渲染器的 <c>DisableHtml</c> 语义。</item>
/// <item>随后<strong>必定</strong>经共享 <see cref="SafeContentRenderer.SanitizeHtml"/> 清洗：移除全部属性
/// （含 href/src/style/on*）、资源元素（HTML img 等）、script/style/form/iframe/object 等；因此模型输出
/// 不能执行脚本、加载任意外部资源或产生可导航链接。</item>
/// <item>真正 Markdown AST 图片另经显式会话作用域与受限栅格文件传输，HTML img 永不进入图片加载路径。</item>
/// <item>只解析<strong>已清洗</strong>后的 fragment（AngleSharp 仅作为解析器，不做净化）；遍历 DOM 时
/// 只读取标签名与文本，忽略一切属性，不注入任何 URL 或可执行内容。</item>
/// <item>Markdig/清洗/解析任一步抛异常（如超过 256K 输入）→ 降级为<strong>可选择的明示纯文本</strong>，
/// 展示<strong>完整</strong>原文，绝不截断、绝不注入未渲染原文、绝不静默消失。</item>
/// </list>
/// </para>
/// <para>
/// 支持的常用富文本：标题（h1–h6）、段落、粗体/斜体/下划线、有序/无序列表（含嵌套）、引用、
/// 围栏/缩进代码块（等宽、长行换行）、行内代码、表格（等比例列内换行）、分隔线、定义列表。
/// 有意<strong>不</strong>支持（降级为纯文本，见合同）：删除线（s/del）、上/下标（sub/sup）、
/// 链接跳转（<c>a</c> 仅保留文字、不保留 href、不可点击）、HTML 图片、外部资源、任意网页完整 HTML 布局。
/// </para>
/// </remarks>
public sealed class OpenCodeRichTextPresenter
{
    /// <summary>嵌套深度上限：超过即降级为纯文本，避免恶意深层嵌套导致栈溢出。</summary>
    private const int MaximumDepth = 64;

    // 用户可选等宽字体（F11）：构建时取当前值；整块文本元素另经 AppFonts.Apply 随设置实时更新。
    private static FontFamily MonospaceFont => AppFonts.Monospace;

    // 标题字号：Body 与 Reasoning 两套（Reasoning 更小）。
    private static readonly double[] BodyHeadingSizes = { 20, 18, 16, 15, 14, 14 };
    private static readonly double[] ReasoningHeadingSizes = { 14, 13, 12, 12, 12, 12 };

    private readonly StackPanel _root = new()
    {
        Spacing = 6,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly OpenCodeImageRenderLifetime _renderLifetime = new();
    private readonly OpenCodeRichTextRenderGate _renderGate = new();
    private readonly OpenCodeStreamingRenderSchedule _renderSchedule = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _renderTimer;
    private object? _lastImageScope;
    // Keep the originating surface policy across image-scope rebinds and Unloaded/Loaded rerenders.
    private readonly bool _expandCodeBlocks = OpenCodeToolDetailContent.IsFullDetailBuild;
    private readonly List<Func<Task>> _pendingImageLoads = new();
    private string? _lastSource;
    private OpenCodeRichTextStyle _lastStyle;
    // Link chips: a URL at the very end of a still-growing source stays text until the source is idle (no flicker).
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _chipSettleTimer;
    private string? _settledSource;

    /// <summary>
    /// Set by a host whose text cannot grow (a user's message, a queued prompt): a link at its very end is a chip in
    /// the first render. Left false, the text may still be streaming, and such a link stays text until the source has
    /// been idle for a moment, so an address that is still being written never flickers into a chip.
    /// </summary>
    internal bool TextIsComplete { get; set; }
    private bool _lastTextIsComplete;

    // A native UI card may inherit the transcript's image scope, but must never use it.
    // This fixed host policy disables images, link/attachment chips and the Mermaid and LaTeX browser renderers.
    private readonly bool _nativeUiSandbox;

    /// <summary>
    /// Files of the rendered user message: "[Image N]" / "[PDF N]" become chips only when backed by an N-th file of that
    /// kind (spec §5). Zero for assistant text.
    /// </summary>
    internal (int Images, int Pdfs) AttachmentCounts { get; set; }
    private (int Images, int Pdfs) _lastAttachmentCounts;

    /// <summary>
    /// Set by the conversation and the queue for a user's message and an assistant's text: a session named there, by
    /// its id or by an opencode://session/… link, becomes a session chip. Left null (tool output, reasoning, previews,
    /// cards), such text renders as it always did.
    /// </summary>
    internal OpenCodeSessionLinkHost? SessionLinks { get; set; }

    [ThreadStatic] private static ChipContext? _chips;
    [ThreadStatic] private static MathContext? _math;
    private sealed record MathContext(OpenCodeMarkdownMathPlan Plan, bool Render);
    private sealed record ChipContext(bool Dark, int PendingTailStart, int Images, int Pdfs,
        OpenCodeSessionLinkHost? Sessions = null, string? PendingSession = null)
    {
        /// <summary>Markdown links of this render whose target names a session: the link element and the session's id.</summary>
        internal readonly Dictionary<IElement, string> NamedSessions = new();
    }
    internal long FullRenderCount { get; private set; }
    internal long IncrementalRenderCount => 0; // Coalescing preserves the full parser/sanitizer contract.
    internal long CoalescedRenderCount { get; private set; }
    internal double TotalRenderMilliseconds { get; private set; }
    internal double LastRenderMilliseconds => _renderSchedule.LastRenderMilliseconds;

    /// <summary>承载原生控件子树的根元素（构造时创建，同一实例；由调用方入树）。</summary>
    public FrameworkElement Element => _root;

    /// <summary>最近一次 <see cref="Render"/> 是否因转换异常处于明示纯文本降级态（供诊断/静态验证）。</summary>
    public bool IsPlainFallback { get; private set; }

    /// <summary>
    /// Optional message menu that replaces the default text flyout on every selectable text this presenter
    /// renders (re-applied after each render). Null keeps the platform TextCommandBarFlyout.
    /// </summary>
    internal Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase? TextContextFlyout
    {
        get => _textContextFlyout;
        set { _textContextFlyout = value; if (value is not null) OpenCodeMessageContextMenu.Apply(_root, value); }
    }
    private Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase? _textContextFlyout;
    private Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase? _textOnlyFlyout;

    /// <summary>创建空的呈现器；通过 <see cref="Render"/> 填充内容。</summary>
    public OpenCodeRichTextPresenter() : this(nativeUiSandbox: false) { }

    internal OpenCodeRichTextPresenter(bool nativeUiSandbox)
    {
        _nativeUiSandbox = nativeUiSandbox;
        // Reparenting can deliver the old Unloaded after the new Loaded.
        _root.Unloaded += (_, _) =>
        {
            if (_root.IsLoaded) return;
            _renderTimer?.Stop();
            _renderLifetime.Cancel();
        };
        _root.Loaded += async (_, _) =>
        {
            if (_renderLifetime.IsCanceled) Render(_lastSource, _lastStyle);
            // Child Loaded can precede the presenter's own Loaded. Start those images
            // only now, with the original generation/token and all scope fences intact.
            var pending = _pendingImageLoads.ToArray();
            _pendingImageLoads.Clear();
            foreach (var load in pending) await load();
        };
    }

    /// <summary>
    /// 就地渲染一段源文本到 <see cref="Element"/> 的子树（保留根元素身份，便于增量更新与滚动保持）。
    /// </summary>
    /// <param name="source">Markdown 源文本或 HTML 片段；null/空白 → 折叠（不渲染）。</param>
    /// <param name="style">正文或思考样式。</param>
    public void Render(string? source, OpenCodeRichTextStyle style)
    {
        var imageScope = _nativeUiSandbox ? null : OpenCodeImageContext.Find(_root);
        var force = _renderLifetime.IsCanceled || style != _lastStyle || !ReferenceEquals(imageScope, _lastImageScope)
            || AttachmentCounts != _lastAttachmentCounts || TextIsComplete != _lastTextIsComplete;
        _lastSource = source;
        _lastStyle = style;
        _lastImageScope = imageScope;
        _lastAttachmentCounts = AttachmentCounts;
        _lastTextIsComplete = TextIsComplete;
        if (!_renderSchedule.Request(source, force, RenderClockMilliseconds))
        {
            CoalescedRenderCount++;
            if (_renderTimer is null)
            {
                _renderTimer = _root.DispatcherQueue.CreateTimer();
                _renderTimer.IsRepeating = false;
                _renderTimer.Tick += (_, _) =>
                {
                    if (_renderSchedule.HasPending && !_renderLifetime.IsCanceled) RenderNow(_lastSource, _lastStyle);
                };
            }
            if (!_renderTimer.IsRunning)
            {
                _renderTimer.Interval = TimeSpan.FromMilliseconds(_renderSchedule.RemainingMilliseconds(RenderClockMilliseconds));
                _renderTimer.Start();
            }
            return;
        }
        RenderNow(source, style);
    }

    private static double RenderClockMilliseconds => Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    private void RenderNow(string? source, OpenCodeRichTextStyle style)
    {
        _renderTimer?.Stop();
        using var detailScope = OpenCodeToolDetailContent.DetailBuildScope(_expandCodeBlocks);
        var imageScope = _nativeUiSandbox ? null : OpenCodeImageContext.Find(_root);
        if (!_renderGate.ShouldRender(source, (style, AttachmentCounts, TextIsComplete), imageScope, _renderLifetime.IsCanceled)) return;
        var started = Stopwatch.GetTimestamp();
        FullRenderCount++;
        try
        {
            RenderCore(source, style);
        }
        finally
        {
            var duration = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            TotalRenderMilliseconds += duration;
            _renderSchedule.Rendered(RenderClockMilliseconds, duration);
        }
    }

    private void RenderCore(string? source, OpenCodeRichTextStyle style)
    {
        var (generation, renderToken) = _renderLifetime.Begin();
        _pendingImageLoads.Clear();
        _root.Opacity = style == OpenCodeRichTextStyle.Reasoning ? 0.75 : 1.0;

        if (string.IsNullOrWhiteSpace(source))
        {
            _root.Children.Clear();
            _root.Visibility = Visibility.Collapsed;
            IsPlainFallback = false;
            return;
        }

        _root.Visibility = Visibility.Visible;

        List<UIElement> blocks;
        try
        {
            blocks = new List<UIElement>();
            // A link at the very end of text that may still be streaming stays text until the source is idle.
            // Text the host declared complete has no such link: all its chips form in this render.
            var pendingTail = _nativeUiSandbox ? null : OpenCodeLinkChipParser.PendingTail(source, TextIsComplete, _settledSource);
            // The same for a session named at the very end: one more character could make it a path or a longer word.
            var pendingSession = _nativeUiSandbox || SessionLinks is null ? null
                : OpenCodeSessionLinkHost.PendingTail(source, TextIsComplete, _settledSource);
            if (pendingTail is not null || pendingSession is not null) ScheduleChipSettle(source, style);
            else _chipSettleTimer?.Stop();
            _chips = _nativeUiSandbox ? null : new ChipContext(_root.ActualTheme == ElementTheme.Dark
                || _root.ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark,
                pendingTail is null ? 0 : 1, AttachmentCounts.Images, AttachmentCounts.Pdfs, SessionLinks, pendingSession);
            _pendingTailUrl = pendingTail?.Url;
            var math = OpenCodeMarkdownMathPlan.Build(source);
            _math = math.Formulas.Count == 0 ? null : new(math, Render: !_nativeUiSandbox);
            foreach (var segment in OpenCodeMarkdownImagePlan.Build(math.MarkdownSource))
            {
                if (segment.IsImage)
                    blocks.Add(_nativeUiSandbox ? CreatePlainTextBlock("［图片未支持：" + segment.Alt + "］")
                        : CreateMarkdownImage(segment.Text, segment.Alt, segment.Title, generation, renderToken));
                else
                {
                    // The sanitizer drops every href: surface real [text](https://…) targets as text the chip pass sees.
                    var (html, safe) = OpenCodeMarkdownTextPlan.Build(OpenCodeLinkChipParser.RewriteMarkdownLinks(segment.Text));
                    blocks.AddRange(BuildBlocks(safe, style, html, _nativeUiSandbox));
                }
            }

            // 成功解析但清洗后无任何可渲染内容（如整段仅含被移除的 img/script）：
            // 仍以明示纯文本展示完整原文，避免消息“凭空消失”。
            if (blocks.Count == 0)
            {
                blocks = new List<UIElement> { BuildPlainFallback(source) };
                IsPlainFallback = true;
            }
            else
            {
                IsPlainFallback = false;
            }
        }
        catch (Exception)
        {
            // 绝不截断/丢失原文：完整原文以可选择纯文本展示，并显式标注未渲染。
            blocks = new List<UIElement> { BuildPlainFallback(source) };
            IsPlainFallback = true;
        }

        finally
        {
            _chips = null;
            _math = null;
        }
        _root.Children.Clear();
        foreach (var block in blocks)
        {
            _root.Children.Add(block);
        }
        OpenCodeMessageContextMenu.Apply(_root, _textContextFlyout ?? (_textOnlyFlyout ??= OpenCodeMessageContextMenu.CreateTextOnly()));
    }

    [ThreadStatic] private static string? _pendingTailUrl;

    private void ScheduleChipSettle(string source, OpenCodeRichTextStyle style)
    {
        if (_chipSettleTimer is null)
        {
            _chipSettleTimer = _root.DispatcherQueue.CreateTimer();
            _chipSettleTimer.IsRepeating = false;
            _chipSettleTimer.Interval = TimeSpan.FromMilliseconds(1500);
            _chipSettleTimer.Tick += (_, _) =>
            {
                // Still the same text after the idle window: the message ended; form the tail chip now.
                if (_renderLifetime.IsCanceled || !string.Equals(_lastSource, _pendingSettle, StringComparison.Ordinal)) return;
                _settledSource = _lastSource;
                RenderCore(_lastSource, _lastStyle);
            };
        }
        _pendingSettle = source;
        _ = style;
        _chipSettleTimer.Stop();
        _chipSettleTimer.Start();
    }
    private string? _pendingSettle;

    // Native wrapping and star columns consume the parent's finite measure constraint.
    // Never stamp MaxWidth from this shrink-to-fit root's own ActualWidth: that makes
    // narrower children the permanent constraint and centers Stretch text above attachments.

    private FrameworkElement CreateMarkdownImage(string reference, string alt, string? title, int generation, CancellationToken renderToken)
    {
        var label = string.IsNullOrWhiteSpace(alt) ? "图片" : alt;
        var status = new TextBlock { Text = label + " · 正在加载…", TextWrapping = TextWrapping.Wrap };
        AppFonts.Apply(status, AppFontSlot.Body);
        var image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(image, label);
        var panel = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(image);
        panel.Children.Add(status);
        var surface = new Border { Child = panel, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 4) };
        AutomationProperties.SetAutomationId(surface, "OpenCodeMarkdownImage");
        AutomationProperties.SetName(surface, label);
        ToolTipService.SetToolTip(surface, string.IsNullOrWhiteSpace(title) ? label : title);
        // Image is loaded only after entering the explicitly bound subtree, never from a selected/global source.
        surface.Loaded += async (_, _) =>
        {
            Task Load() => LoadMarkdownImageAsync(image, status, reference, label, generation, renderToken);
            if (!_root.IsLoaded)
            {
                _pendingImageLoads.Add(Load);
                return;
            }
            await Load();
        };
        return surface;
    }

    private async Task LoadMarkdownImageAsync(Image image, TextBlock status, string reference, string alt,
        int generation, CancellationToken renderToken)
    {
        var scope = OpenCodeImageContext.Find(_root);
        bool Current() => _renderLifetime.IsCurrent(generation, renderToken) && _root.IsLoaded
            && scope is { IsCurrent: true } && ReferenceEquals(scope, OpenCodeImageContext.Find(_root));
        if (!Current())
        {
            status.Text = alt + " · 图片上下文不可用";
            status.Visibility = Visibility.Visible;
            return;
        }
        status.Text = alt + " · 正在加载…";
        status.Visibility = Visibility.Visible;
        try
        {
            var file = await scope!.ReadAsync(reference, renderToken);
            if (!Current()) return;
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(file.Bytes);
                await writer.StoreAsync();
            }
            if (!Current()) return;
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = 1920 };
            await bitmap.SetSourceAsync(stream);
            if (!Current()) return;
            image.Source = bitmap;
            image.Visibility = Visibility.Visible;
            status.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (Current())
            {
                status.Text = alt + " · 图片无法加载（仅支持会话目录内的栅格图片）";
                status.Visibility = Visibility.Visible;
            }
        }
    }

    // ------------------------------------------------------------------ 解析（仅解析已清洗 fragment）

    private sealed record CodeLanguage(string Name);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IElement, CodeLanguage> CodeLanguages = new();

    private static List<UIElement> BuildBlocks(string safeHtml, OpenCodeRichTextStyle style, string generatedHtml, bool nativeUiSandbox = false)
    {
        var parser = new HtmlParser();
        var document = parser.ParseDocument("<body></body>");
        var context = document.Body ?? document.DocumentElement
            ?? throw new InvalidOperationException("无法建立 HTML 片段解析上下文。");
        var nodes = parser.ParseFragment(safeHtml, context);

        // The sanitizer still removes ALL attributes. Recover only a normalized lexer hint
        // from matching generated code text; no original DOM node or attribute is rendered.
        var generated = parser.ParseDocument(generatedHtml);
        var originals = generated.QuerySelectorAll("pre");
        var index = 0;
        var links = _chips?.Sessions is null ? null : new List<IElement>();
        void BindCodeLanguage(INode node, int depth)
        {
            if (depth > MaximumDepth) return;
            if (node is IElement { LocalName: "a" } link) links?.Add(link);
            if (node is IElement pre && pre.LocalName == "pre")
            {
                if (index < originals.Length && originals[index].TextContent == pre.TextContent)
                {
                    var originalCode = originals[index].QuerySelector("code");
                    foreach (var name in (originalCode?.GetAttribute("class") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        if (name.StartsWith("language-", StringComparison.OrdinalIgnoreCase))
                        {
                            CodeLanguages.Add(pre, new CodeLanguage(name[9..].Equals("mermaid", StringComparison.OrdinalIgnoreCase)
                                ? nativeUiSandbox ? "text" : "mermaid" : OpenCodeFileDetailPolicy.NormalizeLanguage(name[9..])));
                            break;
                        }
                }
                index++;
            }
            foreach (var child in node.ChildNodes) BindCodeLanguage(child, depth + 1);
        }
        foreach (var node in nodes) BindCodeLanguage(node, 0);
        // The sanitizer removes every link target too. A target that names a session is recovered the same way, and
        // only that: no other target is read, and nothing of a target is ever rendered or opened.
        if (links is { Count: > 0 })
        {
            var named = OpenCodeMarkdownTextPlan.SessionTargets(links, generated.QuerySelectorAll("a").ToList());
            for (var i = 0; i < links.Count; i++)
                if (named[i] is { } session) _chips!.NamedSessions[links[i]] = session;
        }

        var blocks = new List<UIElement>();
        AppendBlocks(blocks, nodes, style, 0);
        return blocks;
    }

    private static void AppendBlocks(
        List<UIElement> blocks, IEnumerable<INode> nodes, OpenCodeRichTextStyle style, int depth)
    {
        foreach (var node in nodes)
        {
            switch (node.NodeType)
            {
                case NodeType.Text:
                    if (!string.IsNullOrWhiteSpace(node.TextContent))
                    {
                        blocks.Add(CreateParagraph(node, style));
                    }

                    break;

                case NodeType.Element:
                    if (node is IElement element)
                    {
                        var block = CreateBlock(element, style, depth);
                        if (block is not null)
                        {
                            blocks.Add(block);
                        }
                    }

                    break;
            }
        }
    }

    private static UIElement? CreateBlock(IElement element, OpenCodeRichTextStyle style, int depth)
    {
        if (depth > MaximumDepth)
        {
            return CreatePlainTextBlock(RestoreMath(element.TextContent));
        }

        switch (element.LocalName)
        {
            case "p":
                return CreateParagraph(element, style);
            case "h1":
            case "h2":
            case "h3":
            case "h4":
            case "h5":
            case "h6":
                return CreateHeading(element, style);
            case "ul":
                return CreateList(element, ordered: false, style, depth);
            case "ol":
                return CreateList(element, ordered: true, style, depth);
            case "blockquote":
                return CreateQuote(element, style, depth);
            case "pre":
                if (_math?.Plan.WholeDisplay(element.TextContent) is { } formula) return CreateDisplayMath(formula, style);
                return CreateCodeBlock(element);
            case "table":
                return CreateTable(element, style, depth);
            case "hr":
                return CreateSeparator();
            case "dl":
                return CreateDefinitionList(element, style, depth);
            case "div":
            case "section":
            case "article":
            case "main":
            case "body":
            case "header":
            case "footer":
            case "nav":
            case "aside":
            {
                var panel = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
                var childBlocks = new List<UIElement>();
                AppendBlocks(childBlocks, element.ChildNodes, style, depth + 1);
                foreach (var child in childBlocks)
                {
                    panel.Children.Add(child);
                }

                return panel.Children.Count == 0 ? null : panel;
            }

            default:
                // 未知/内联标签出现在块级位置：按段落处理（保留其安全后代文本与格式）。
                return CreateParagraph(element, style);
        }
    }

    // ------------------------------------------------------------------ 块级构造

    private static RichTextBlock CreateRichTextBlock(OpenCodeRichTextStyle style, bool wrap = true)
    {
        var block = new RichTextBlock
        {
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            IsTextSelectionEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        if (style == OpenCodeRichTextStyle.Reasoning)
        {
            block.FontSize = 12;
        }

        return block;
    }

    private static UIElement CreateParagraph(INode node, OpenCodeRichTextStyle style)
    {
        if (_math?.Plan.WholeDisplay(node.TextContent) is { } formula) return CreateDisplayMath(formula, style);
        return CreateParagraphContent(node.NodeType == NodeType.Text ? new[] { node } : node.ChildNodes, style)
            ?? CreatePlainTextBlock(RestoreMath(node.TextContent));
    }

    private static UIElement? CreateParagraphContent(IEnumerable<INode> nodes, OpenCodeRichTextStyle style)
    {
        var block = CreateRichTextBlock(style);
        var paragraph = new Paragraph();
        StackPanel? split = null;
        void Flush()
        {
            if (paragraph.Inlines.Count == 0) return;
            block.Blocks.Add(paragraph);
            split!.Children.Add(block);
            block = CreateRichTextBlock(style);
            paragraph = new Paragraph();
        }
        foreach (var node in nodes)
        {
            if (_math is { } context && node.NodeType == NodeType.Text)
            {
                var atLineStart = paragraph.Inlines.Count == 0 || paragraph.Inlines[^1] is LineBreak;
                var text = NormalizeInlineText(node.TextContent ?? string.Empty, atLineStart);
                var at = 0;
                foreach (var match in context.Plan.Find(text))
                {
                    if (!match.Formula.Display) continue;
                    AppendTextWithMath(paragraph.Inlines, text[at..match.Offset], block, inCode: false);
                    split ??= new StackPanel { Spacing = 6 };
                    Flush();
                    split.Children.Add(CreateDisplayMath(match.Formula, style));
                    at = match.Offset + match.Length;
                }
                if (at != 0)
                {
                    AppendTextWithMath(paragraph.Inlines, text[at..], block, inCode: false);
                    continue;
                }
            }
            if (node is IElement { LocalName: "p" or "pre" } element
                && _math?.Plan.WholeDisplay(element.TextContent) is { } display)
            {
                split ??= new StackPanel { Spacing = 6 };
                Flush();
                split.Children.Add(CreateDisplayMath(display, style));
            }
            else AppendInlines(paragraph.Inlines, new[] { node }, 0, block);
        }
        if (split is not null) { Flush(); return split; }
        if (paragraph.Inlines.Count == 0) return null;
        block.Blocks.Add(paragraph);
        return block;
    }

    private static UIElement CreateDisplayMath(OpenCodeMathFormula formula, OpenCodeRichTextStyle style)
        => _math is { Render: true } ? new OpenCodeMathBlockView(formula, style) : CreatePlainTextBlock(formula.Source);

    private static string RestoreMath(string text) => _math?.Plan.Restore(text) ?? text;

    private static UIElement CreateHeading(IElement element, OpenCodeRichTextStyle style)
    {
        var level = element.LocalName.Length == 2 && char.IsDigit(element.LocalName[1])
            ? element.LocalName[1] - '0'
            : 6;
        level = Math.Clamp(level, 1, 6);
        var sizes = style == OpenCodeRichTextStyle.Reasoning ? ReasoningHeadingSizes : BodyHeadingSizes;

        var block = CreateRichTextBlock(style);
        block.FontSize = sizes[level - 1];
        block.FontWeight = FontWeights.SemiBold;
        block.Margin = new Thickness(0, level <= 2 ? 6 : 4, 0, 2);

        var paragraph = new Paragraph();
        AppendInlines(paragraph.Inlines, element.ChildNodes, 0, block);
        if (paragraph.Inlines.Count == 0)
        {
            return CreatePlainTextBlock(RestoreMath(element.TextContent));
        }

        block.Blocks.Add(paragraph);
        return block;
    }

    private static UIElement CreateList(IElement list, bool ordered, OpenCodeRichTextStyle style, int depth)
    {
        var panel = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Stretch };
        var index = 1;

        foreach (var child in list.ChildNodes)
        {
            if (child is not IElement item || item.LocalName != "li")
            {
                continue;
            }

            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var marker = new TextBlock
            {
                Text = ordered ? index.ToString(CultureInfo.InvariantCulture) + "." : "•",
                FontSize = style == OpenCodeRichTextStyle.Reasoning ? 12 : 14,
                VerticalAlignment = VerticalAlignment.Top,
                IsTextSelectionEnabled = true,
            };
            Grid.SetColumn(marker, 0);
            row.Children.Add(marker);

            // 内容列用 StackPanel + 星列 Grid，保证正文获得有限宽度可换行（不会无限测量）。
            var content = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Stretch };
            var inlineNodes = item.ChildNodes.Where(node => node is not IElement { LocalName: "ul" or "ol" });
            if (CreateParagraphContent(inlineNodes, style) is { } itemText) content.Children.Add(itemText);

            foreach (var node in item.ChildNodes)
            {
                if (node is IElement nested && nested.LocalName is "ul" or "ol")
                {
                    var nestedBlock = CreateList(nested, nested.LocalName == "ol", style, depth + 1);
                    content.Children.Add(nestedBlock);
                }
            }

            if (content.Children.Count == 0)
            {
                content.Children.Add(CreatePlainTextBlock(RestoreMath(item.TextContent)));
            }

            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            panel.Children.Add(row);

            index++;
        }

        if (panel.Children.Count == 0)
        {
            return CreatePlainTextBlock(list.TextContent);
        }

        return panel;
    }

    private static UIElement CreateQuote(IElement quote, OpenCodeRichTextStyle style, int depth)
    {
        var inner = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        var innerBlocks = new List<UIElement>();
        AppendBlocks(innerBlocks, quote.ChildNodes, style, depth + 1);
        foreach (var child in innerBlocks)
        {
            inner.Children.Add(child);
        }

        var border = new Border
        {
            BorderThickness = new Thickness(3, 0, 0, 0),
            Style = TryStyle("OpenCodeDividerBorderStyle"),
            Padding = new Thickness(10, 2, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = inner,
        };

        return border;
    }

    private static UIElement CreateCodeBlock(IElement pre)
    {
        var source = pre.TextContent ?? string.Empty;
        var code = new TextBlock
        {
            Text = source,
            FontFamily = MonospaceFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        AppFonts.Apply(code, AppFontSlot.Monospace);
        OpenCodeMessageContextMenu.MarkCode(code, source);

        var language = CodeLanguages.TryGetValue(pre, out var hint) ? hint.Name : "text";
        OpenCodeCodePalette.BindText(code, OpenCodeDetailTextPolicy.CodeDisplayText(source), language);

        // No inner viewport: wheel gestures and vertical extent belong to the conversation/popup body.
        var frame = OpenCodeToolDetailContent.CodeBlockFrame(code, source, language);
        return language == "mermaid" ? new OpenCodeMermaidView(source, frame) : frame;
    }

    private static UIElement? CreateTable(IElement table, OpenCodeRichTextStyle style, int depth)
    {
        var rows = new List<IElement>();
        CollectTableRows(table, rows);
        if (rows.Count == 0)
        {
            return null;
        }

        var cellRows = new List<List<IElement>>(rows.Count);
        var columns = 0;
        foreach (var row in rows)
        {
            var cells = new List<IElement>();
            foreach (var child in row.ChildNodes)
            {
                if (child is IElement cell && cell.LocalName is "th" or "td")
                {
                    cells.Add(cell);
                }
            }

            cellRows.Add(cells);
            columns = Math.Max(columns, cells.Count);
        }

        if (columns == 0)
        {
            return null;
        }

        var grid = new Grid();
        for (var c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var r = 0; r < cellRows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cells = cellRows[r];
            for (var c = 0; c < cells.Count; c++)
            {
                var cell = cells[c];
                var border = CreateTableCell(cell, cell.LocalName == "th", style, depth);
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }

        return new Border
        {
            Style = TryStyle("OpenCodeSubtleSurfaceStyle"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = grid,
        };
    }

    private static Border CreateTableCell(IElement cell, bool header, OpenCodeRichTextStyle style, int depth)
    {
        var block = CreateRichTextBlock(style);
        if (header)
        {
            block.FontWeight = FontWeights.SemiBold;
        }

        var paragraph = new Paragraph();
        AppendInlines(paragraph.Inlines, cell.ChildNodes, depth + 1, block);
        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Inlines.Add(new Run { Text = NormalizeInlineText(RestoreMath(cell.TextContent ?? string.Empty)) });
        }

        block.Blocks.Add(paragraph);

        return new Border
        {
            BorderThickness = new Thickness(1),
            Style = TryStyle("OpenCodeCardOutlineStyle"),
            Padding = new Thickness(6, 3, 6, 3),
            Child = block,
        };
    }

    private static UIElement CreateDefinitionList(IElement list, OpenCodeRichTextStyle style, int depth)
    {
        var panel = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Stretch };

        foreach (var child in list.ChildNodes)
        {
            if (child is not IElement entry)
            {
                continue;
            }

            if (entry.LocalName == "dt")
            {
                var term = CreateRichTextBlock(style);
                term.FontWeight = FontWeights.SemiBold;
                var paragraph = new Paragraph();
                AppendInlines(paragraph.Inlines, entry.ChildNodes, depth + 1, term);
                term.Blocks.Add(paragraph.Inlines.Count > 0
                    ? paragraph
                    : new Paragraph { Inlines = { new Run { Text = NormalizeInlineText(RestoreMath(entry.TextContent ?? string.Empty)) } } });
                panel.Children.Add(term);
            }
            else if (entry.LocalName == "dd")
            {
                var definition = new StackPanel
                {
                    Spacing = 6,
                    Margin = new Thickness(14, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                var definitionBlocks = new List<UIElement>();
                AppendBlocks(definitionBlocks, entry.ChildNodes, style, depth + 1);
                foreach (var definitionBlock in definitionBlocks)
                {
                    definition.Children.Add(definitionBlock);
                }

                if (definition.Children.Count == 0)
                {
                    definition.Children.Add(CreatePlainTextBlock(RestoreMath(entry.TextContent)));
                }

                panel.Children.Add(definition);
            }
        }

        if (panel.Children.Count == 0)
        {
            return CreatePlainTextBlock(list.TextContent);
        }

        return panel;
    }

    private static UIElement CreateSeparator() => new Border
    {
        Height = 1,
        Style = TryStyle("OpenCodeDividerSurfaceStyle"),
        Margin = new Thickness(0, 4, 0, 4),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    // ------------------------------------------------------------------ 行内构造

    private static void AppendInlines(InlineCollection target, IEnumerable<INode> nodes, int depth, RichTextBlock typography, bool inCode = false)
    {
        foreach (var node in nodes)
        {
            switch (node.NodeType)
            {
                case NodeType.Text:
                {
                    var atLineStart = (depth == 0 && target.Count == 0) || (target.Count > 0 && target[^1] is LineBreak);
                    var text = NormalizeInlineText(node.TextContent ?? string.Empty, atLineStart);
                    if (text.Length > 0)
                    {
                        AppendTextWithMath(target, text, typography, inCode);
                    }

                    break;
                }

                case NodeType.Element:
                    if (node is IElement element)
                    {
                        AppendInlineElement(target, element, depth, typography, inCode);
                    }

                    break;
            }
        }
    }

    private static void AppendTextWithMath(InlineCollection target, string text, RichTextBlock typography, bool inCode)
    {
        var at = 0;
        if (_math is { } context)
            foreach (var match in context.Plan.Find(text))
            {
                if (match.Offset > at) AppendTextWithChips(target, text[at..match.Offset], inCode);
                if (inCode || !context.Render) target.Add(new Run { Text = match.Formula.Source });
                else target.Add(new InlineUIContainer { Child = new OpenCodeMathInlineView(match.Formula, typography) });
                at = match.Offset + match.Length;
            }
        if (at < text.Length) AppendTextWithChips(target, text[at..], inCode);
    }

    /// <summary>
    /// Plain text with http(s) links and file-backed "[Image N]" tokens as inline chips. Never inside code; a URL that
    /// may still be streaming stays text. The underlying message text (copy, "复制整段") is untouched.
    /// Where the host asked for it, a session named in the text is a chip as well, under the same two rules, and never
    /// where a link chip already stands.
    /// </summary>
    private static void AppendTextWithChips(InlineCollection target, string text, bool inCode)
    {
        var context = _chips;
        if (inCode || context is null)
        {
            target.Add(new Run { Text = text });
            return;
        }
        var pieces = new List<(int Start, int Length, Func<UIElement> Create)>();
        foreach (var link in OpenCodeLinkChipParser.Find(text))
        {
            if (_pendingTailUrl is { } pending && link.Url == pending && link.End == text.Length) continue;
            if (OpenCodeLinkChipParser.Parse(link.Url) is not { } chip) continue;
            pieces.Add((link.Start, link.Length, () => OpenCodeLinkChipView.CreateTranscriptChip(chip, context.Dark)));
        }
        if (context.Sessions is { } sessions)
            foreach (var named in OpenCodeSessionLink.Find(text))
            {
                if (named.End == text.Length && named.SessionId == context.PendingSession) continue;
                if (pieces.Any(p => named.Start < p.Start + p.Length && p.Start < named.End)) continue;
                pieces.Add((named.Start, named.Length, () => OpenCodeLinkChipView.CreateSessionChip(named.SessionId, sessions, context.Dark)));
            }
        foreach (var token in OpenCodeComposerChips.AttachmentTokens(text, context.Images, context.Pdfs))
        {
            if (pieces.Any(p => token.Start < p.Start + p.Length && p.Start < token.Start + token.Length)) continue;
            pieces.Add((token.Start, token.Length, () => OpenCodeLinkChipView.CreateAttachmentChip(token.Number, token.Pdf, context.Dark)));
        }
        if (pieces.Count == 0)
        {
            target.Add(new Run { Text = text });
            return;
        }
        var at = 0;
        foreach (var piece in pieces.OrderBy(p => p.Start))
        {
            if (piece.Start > at) target.Add(new Run { Text = text[at..piece.Start] });
            target.Add(new InlineUIContainer { Child = piece.Create() });
            at = piece.Start + piece.Length;
        }
        if (at < text.Length) target.Add(new Run { Text = text[at..] });
    }

    private static void AppendInlineElement(InlineCollection target, IElement element, int depth, RichTextBlock typography, bool inCode)
    {
        if (depth > MaximumDepth)
        {
            var text = NormalizeInlineText(RestoreMath(element.TextContent ?? string.Empty));
            if (text.Length > 0)
            {
                target.Add(new Run { Text = text });
            }

            return;
        }

        switch (element.LocalName)
        {
            case "br":
                target.Add(new LineBreak());
                break;
            case "strong":
            case "b":
                AddSpan(target, new Bold(), element, depth, typography, inCode);
                break;
            case "em":
            case "i":
                AddSpan(target, new Italic(), element, depth, typography, inCode);
                break;
            case "u":
                AddSpan(target, new Underline(), element, depth, typography, inCode);
                break;
            case "a" when !inCode && _chips is { Sessions: { } host } rendering && rendering.NamedSessions.TryGetValue(element, out var linked):
            {
                // [words](ses_…) or [words](opencode://session/ses_…): the link's own words on a session chip. Words
                // that are themselves the id or the link say no more than the chip's own label does.
                var words = NormalizeInlineText(RestoreMath(element.TextContent ?? string.Empty)).Trim();
                target.Add(new InlineUIContainer { Child = OpenCodeLinkChipView.CreateSessionChip(linked, host, rendering.Dark,
                    words.Length == 0 || OpenCodeSessionLink.SessionId(words, linkTarget: true) is not null ? null : words) });
                break;
            }
            case "code":
            {
                // A span that holds one session id or one session link and nothing else is a reference, not code.
                if (!inCode && _chips is { Sessions: { } named } chips && OpenCodeSessionLink.SessionId(element.TextContent) is { } session)
                {
                    target.Add(new InlineUIContainer { Child = OpenCodeLinkChipView.CreateSessionChip(session, named, chips.Dark) });
                    break;
                }
                var span = new Span { FontFamily = MonospaceFont, FontSize = 12 };
                AppendInlines(span.Inlines, element.ChildNodes, depth + 1, typography, inCode: true);
                if (span.Inlines.Count > 0)
                {
                    target.Add(span);
                }

                break;
            }

            default:
                // a（href 已被移除，仅保留文字、不可点击）、s/del、sub/sup、span 及其他内联：
                // 直接透传其安全后代（不做删除线/上下标/链接跳转）。
                AppendInlines(target, element.ChildNodes, depth + 1, typography, inCode);
                break;
        }
    }

    private static void AddSpan(InlineCollection target, Span span, IElement element, int depth, RichTextBlock typography, bool inCode)
    {
        AppendInlines(span.Inlines, element.ChildNodes, depth + 1, typography, inCode);
        if (span.Inlines.Count > 0)
        {
            target.Add(span);
        }
    }

    // ------------------------------------------------------------------ 纯文本降级 / 工具

    private static UIElement CreatePlainTextBlock(string? text) => new TextBlock
    {
        Text = text ?? string.Empty,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    private static UIElement BuildPlainFallback(string source)
    {
        const int chunkChars = 4000;
        var panel = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(new TextBlock
        {
            Text = "［内容无法安全渲染，已按纯文本显示］",
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
        });
        // 完整原文，不截断；超大文本按段拆分到多个 TextBlock，避免单个 TextBlock 超出 dwmcorei 表面上限。
        var offset = 0;
        while (offset < source.Length || (source.Length == 0 && offset == 0))
        {
            var end = Math.Min(source.Length, offset + chunkChars);
            if (end < source.Length)
            {
                var breakAt = source.LastIndexOf('\n', end - 1, Math.Min(512, end - offset));
                if (breakAt > offset) end = breakAt + 1;
                else if (char.IsHighSurrogate(source[end - 1])) end--;
            }

            panel.Children.Add(new TextBlock
            {
                Text = source[offset..end],
                FontFamily = MonospaceFont,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
            if (source.Length == 0) break;
            offset = end;
        }
        return panel;
    }

    private static string NormalizeInlineText(string text, bool atLineStart = false)
        => OpenCodeMarkdownTextPlan.NormalizeInlineText(text, atLineStart);

    private static void CollectTableRows(IElement table, List<IElement> rows)
    {
        foreach (var child in table.ChildNodes)
        {
            if (child is not IElement element)
            {
                continue;
            }

            switch (element.LocalName)
            {
                case "tr":
                    rows.Add(element);
                    break;
                case "thead":
                case "tbody":
                case "tfoot":
                    foreach (var inner in element.ChildNodes)
                    {
                        if (inner is IElement row && row.LocalName == "tr")
                        {
                            rows.Add(row);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>样式中的 ThemeResource Setter 随主题更新；键缺失时保持原生默认外观。</summary>
    private static Style? TryStyle(string key)
    {
        try
        {
            if (Application.Current?.Resources is { } resources)
            {
                return resources[key] as Style;
            }
        }
        catch
        {
            // 资源字典在极端时机（关闭中）可能不可用；回退默认外观即可。
        }

        return null;
    }
}
