using System;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// 用户自己的消息气泡（wave5 H14）：默认最多显示约 2 行；内容更长时右下角出现原生 chevron 按钮
/// （AutomationId <c>OpenCodeUserMessageToggle_{messageKey}</c>，名称包含消息摘要）切换完整显示。
/// 内容元素（富文本呈现器的根）实例不重建；折叠只限制可见高度（内部 ScrollViewer 以无限高度测量内容，
/// 据 ExtentHeight 判断是否超出两行），不截断或改写文本。展开状态在同一气泡的后续更新中保留。
/// 普通 sealed 业务类（不是控件子类）：原生 Border + Grid + ScrollViewer + Button，内置样式与主题画刷。
/// <para>
/// 卡片点击发出的消息（<see cref="NativeUiCardSelectionText"/>）在句子下面多一行“卡片选择”：小图标、标签和
/// “名称：值”条目，Caption 字号、次要文字色，不可选中（右键仍是这条消息自己的菜单）。它和句子在同一个两行折叠区里：
/// Body 一行 20 + 间距 4 + Caption 一行 16 = 40，所以一行句子加一行数据与两行消息一样高、不出现 chevron；
/// 句子更长或条目更多时，多出的部分收在折叠线以下，由同一个 chevron 展开。
/// </para>
/// </summary>
internal sealed class OpenCodeUserBubbleView
{
    /// <summary>折叠时的可见高度：Body 文本两行（行高 20）。</summary>
    internal const double CollapsedHeight = 40;
    // InlineUIContainer aligns its bottom to the baseline, but chips/math paint below it.
    internal const double InlineDescentPadding = 4;

    /// <summary>“卡片选择”行与句子之间的间距；与待投递气泡里附件说明行的间距相同。</summary>
    internal const double CardSelectionGap = 4;

    /// <summary>“卡片选择”行的行高（Caption 的标准行高）。固定下来，使两行折叠的算术不随用户所选字体变化。</summary>
    internal const double CardSelectionLineHeight = 16;

    // Segoe Fluent Icons "CheckboxComposite": a ticked box, for a choice made on a card.
    private const string CardSelectionGlyph = "\uE73A";

    private readonly Border _bubble;
    private readonly OpenCodeMessageAutomationGroup _automationGroup = new();
    private readonly ScrollViewer _clip;
    private readonly StackPanel _stack;
    private readonly Button _toggle;
    private readonly FontIcon _chevron;
    private bool _expanded;
    private bool _overflows;
    private FrameworkElement? _widthOwner;
    private XamlRoot? _observedRoot;
    private double _rasterizationScale;
    private Windows.Foundation.Size _rootSize;
    private Grid? _cardSelection;
    private TextBlock? _cardSelectionEntries;
    private string? _accessibilityText;

    /// <param name="content">要承载的内容元素（实例不重建；由本视图入树）。</param>
    internal OpenCodeUserBubbleView(FrameworkElement content, bool delivered = true, FrameworkElement? attachments = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        // The clip holds the content and, under it, the card data of a card click (added when there is one).
        // Built once: the content is never moved to another parent afterwards.
        _stack = new StackPanel { Padding = new Thickness(0, 0, 0, InlineDescentPadding) };
        _stack.Children.Add(content);
        _clip = new ScrollViewer
        {
            Content = _stack,
            MaxHeight = CollapsedHeight + InlineDescentPadding,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            ZoomMode = ZoomMode.Disabled,
            IsTabStop = false,
        };
        _clip.SizeChanged += (_, _) => UpdateOverflow();
        _stack.SizeChanged += (_, _) => UpdateOverflow();

        _chevron = new FontIcon { Glyph = "\uE70D", FontSize = 12 };
        _toggle = new Button
        {
            Content = _chevron,
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 0,
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            BorderThickness = new Thickness(0),
            Visibility = Visibility.Collapsed,
            Style = OpenCodeInteractionUi.TryStyle("OpenCodeTransparentToolButtonStyle"),
        };
        _toggle.Click += (_, _) => SetExpanded(!_expanded);

        var layout = new Grid { ColumnSpacing = 4 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_clip, 0);
        Grid.SetColumn(_toggle, 1);
        layout.Children.Add(_clip);
        layout.Children.Add(_toggle);
        if (attachments is not null)
        {
            // Only text is collapsed to two lines; images remain visible inside the bubble.
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(attachments, 1);
            Grid.SetColumnSpan(attachments, 2);
            layout.Children.Add(attachments);
        }

        var surface = _automationGroup;
        var tint = new Border { Opacity = 0.12, IsHitTestVisible = false, CornerRadius = new CornerRadius(7) };
        OpenCodeToolTheme.Apply(tint, OpenCodeToolTheme.Border(OpenCodeToolTheme.Accent));
        surface.Children.Add(tint);
        if (!delivered)
        {
            // MQ1b / A1: keep the normal fill and geometry; pending adds only an outline.
            var outline = new Rectangle
            {
                RadiusX = 8, RadiusY = 8, StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false,
                Style = OpenCodeThemedXaml.BrushStyle("Rectangle", ("Stroke", "AccentTextFillColorPrimaryBrush")),
            };
            surface.Children.Add(outline);
        }
        surface.Children.Add(layout);
        _bubble = new Border
        {
            Child = surface,
            HorizontalAlignment = HorizontalAlignment.Right,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        };
        layout.Padding = new Thickness(12, 8, 8, 8);
        OpenCodeToolTheme.Apply(_bubble, OpenCodeToolTheme.Border(OpenCodeToolTheme.SolidBase, OpenCodeToolTheme.CardStroke));
        // Size against the message column, not the window or a fixed pixel limit.
        _bubble.Loaded += (_, _) =>
        {
            if (_widthOwner is not null) _widthOwner.SizeChanged -= WidthOwnerChanged;
            _widthOwner = VisualTreeHelper.GetParent(_bubble) as FrameworkElement;
            if (_widthOwner is not null) _widthOwner.SizeChanged += WidthOwnerChanged;
            if (_observedRoot is not null) _observedRoot.Changed -= RootChanged;
            _observedRoot = _bubble.XamlRoot;
            if (_observedRoot is not null)
            {
                _rasterizationScale = _observedRoot.RasterizationScale;
                _rootSize = _observedRoot.Size;
                _observedRoot.Changed += RootChanged;
            }
            FitWidth();
            UpdateOverflow();
        };
        _bubble.Unloaded += (_, _) =>
        {
            if (_bubble.IsLoaded) return; // Keep the newer parent's width subscription.
            if (_widthOwner is not null) _widthOwner.SizeChanged -= WidthOwnerChanged;
            _widthOwner = null;
            if (_observedRoot is not null) _observedRoot.Changed -= RootChanged;
            _observedRoot = null;
        };
        ApplyToggleText();
    }

    private void FitWidth()
    {
        if (_widthOwner is not null && _widthOwner.ActualWidth > 0) _bubble.MaxWidth = _widthOwner.ActualWidth * 0.72;
    }

    private void WidthOwnerChanged(object sender, SizeChangedEventArgs args) => FitWidth();

    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_rasterizationScale == sender.RasterizationScale && _rootSize == sender.Size) return;
        _rasterizationScale = sender.RasterizationScale;
        _rootSize = sender.Size;
        FitWidth();
        _bubble.InvalidateMeasure();
        UpdateOverflow();
    }

    internal FrameworkElement Element => _bubble;

    internal bool IsExpanded => _expanded;

    internal void SetAccessibilityContext(string messageKey, string? text)
    {
        _accessibilityText = text;
        AutomationProperties.SetAutomationId(_automationGroup, OpenCodeAccessibilityText.MessageAutomationId("OpenCodeUserMessage", messageKey));
        AutomationProperties.SetAutomationId(_toggle, OpenCodeAccessibilityText.MessageAutomationId("OpenCodeUserMessageToggle", messageKey));
        AutomationProperties.SetName(_automationGroup, OpenCodeAccessibilityText.MessageName(false, text));
        ApplyToggleText();
    }

    /// <summary>
    /// 卡片点击发出的消息：在句子下面显示（或更新）“卡片选择”一行；null 或没有可显示的条目时不显示。
    /// 只影响显示：复制、撤回、放回输入框用的仍是消息的完整原文。
    /// </summary>
    internal void SetCardSelection(NativeUiCardSelection? selection)
    {
        if (selection is null || selection.IsEmpty)
        {
            if (_cardSelection is not null) _cardSelection.Visibility = Visibility.Collapsed;
            return;
        }

        if (_cardSelection is null)
        {
            // [icon | 卡片选择 | name：value · name：value …]; the entries wrap under themselves, not under the label.
            var icon = new FontIcon
            {
                Glyph = CardSelectionGlyph,
                FontSize = 12,
                Margin = new Thickness(0, (CardSelectionLineHeight - 12) / 2, 0, 0), // Centred on the first line.
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
            };
            OpenCodeToolTheme.Apply(icon, OpenCodeToolTheme.Icon(OpenCodeToolTheme.TextSecondary));
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw); // Decorative: the label says it.
            var label = CardSelectionLine(NativeUiCardSelectionText.Label, TextWrapping.NoWrap);
            label.Margin = new Thickness(4, 0, 8, 0);
            _cardSelectionEntries = CardSelectionLine(string.Empty, TextWrapping.Wrap);
            _cardSelection = new Grid { Margin = new Thickness(0, CardSelectionGap, 0, 0) };
            _cardSelection.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _cardSelection.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _cardSelection.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(label, 1);
            Grid.SetColumn(_cardSelectionEntries, 2);
            _cardSelection.Children.Add(icon);
            _cardSelection.Children.Add(label);
            _cardSelection.Children.Add(_cardSelectionEntries);
            AutomationProperties.SetAutomationId(_cardSelection, "OpenCodeUserMessageCardSelection");
            _stack.Children.Add(_cardSelection);
        }

        _cardSelectionEntries!.Text = selection.Summary;
        _cardSelection.Visibility = Visibility.Visible;
    }

    // Caption size in the secondary text colour (a ThemeResource inside the shared style: light, dark and high
    // contrast follow by themselves). Not selectable, so a right-click reaches the bubble's own message menu.
    private static TextBlock CardSelectionLine(string text, TextWrapping wrapping)
    {
        var line = OpenCodeInteractionUi.StyledText(text, OpenCodeInteractionUi.CaptionSubtleStyleKey);
        line.TextWrapping = wrapping;
        line.LineHeight = CardSelectionLineHeight;
        line.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        line.VerticalAlignment = VerticalAlignment.Top;
        return line;
    }

    private void UpdateOverflow()
    {
        var full = Math.Max(_clip.ExtentHeight, _stack.ActualHeight);
        var overflows = full > CollapsedHeight + InlineDescentPadding + 1;
        if (overflows == _overflows)
        {
            return;
        }

        _overflows = overflows;
        _toggle.Visibility = overflows || _expanded ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        _clip.MaxHeight = expanded ? double.PositiveInfinity : CollapsedHeight + InlineDescentPadding;
        _toggle.Visibility = _overflows || expanded ? Visibility.Visible : Visibility.Collapsed;
        ApplyToggleText();
    }

    private void ApplyToggleText()
    {
        _chevron.Glyph = _expanded ? "\uE70E" : "\uE70D";
        AutomationProperties.SetName(_toggle, OpenCodeAccessibilityText.UserToggleName(_accessibilityText, _expanded));
        AutomationProperties.SetItemStatus(_toggle, OpenCodeAccessibilityText.ExpansionStatus(_expanded));
        AutomationProperties.SetItemStatus(_automationGroup, OpenCodeAccessibilityText.ExpansionStatus(_expanded));
        ToolTipService.SetToolTip(_toggle, _expanded ? "收起消息" : "展开消息");
    }
}
