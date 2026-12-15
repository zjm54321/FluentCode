using System;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Layout D metadata: <see cref="Header"/> (title → copyable session id) opens the right session card;
/// <see cref="Directory"/> (read-only cwd) sits above <see cref="Footer"/> (OpenCode logo · version · green dot)
/// in the bottom-right card. No session-content ownership.
/// </summary>
internal sealed class OpenCodeRightPanelView
{
    public FrameworkElement Header { get; }
    public FrameworkElement Directory { get; }
    public Button Footer { get; }
    public Button CopyButton { get; }
    /// <summary>Beside the id row: copies the session's link (opencode://session/…). The row itself still copies the id it shows.</summary>
    public Button LinkButton { get; } = new()
    {
        Content = new FontIcon { Glyph = "\uE71B", FontSize = 12 }, Padding = new Thickness(8, 4, 8, 4),
        VerticalAlignment = VerticalAlignment.Stretch, IsEnabled = false,
    };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _id = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _directory = new() { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>复制图标：复制后原位变成 ✓（ActionFeedback），不再显示“已复制”文字。</summary>
    internal FontIcon CopyGlyph { get; } = new() { Glyph = "\uE8C8", FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _version = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextLineBounds = TextLineBounds.Tight };
    private readonly Image _logo = new() { Width = 72, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _dot = new() { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };

    public OpenCodeRightPanelView()
    {
        CopyButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
                Children = { _id, CopyGlyph },
            },
        };
        Grid.SetColumn((FrameworkElement)((Grid)CopyButton.Content).Children[1], 1);
        AutomationProperties.SetAutomationId(CopyButton, "OpenCodeRightPanelCopySessionId");
        AutomationProperties.SetName(CopyButton, "复制会话 ID");
        AutomationProperties.SetAutomationId(LinkButton, "OpenCodeRightPanelCopySessionLink");
        AutomationProperties.SetName(LinkButton, "复制会话链接");
        ToolTipService.SetToolTip(LinkButton, "复制会话链接");
        AutomationProperties.SetAutomationId(_title, "OpenCodeRightPanelSessionTitle");
        AutomationProperties.SetAutomationId(_id, "OpenCodeRightPanelSessionId");
        AutomationProperties.SetAutomationId(_directory, "OpenCodeRightPanelDirectoryValue");
        AutomationProperties.SetHelpText(_title, "只读");
        AutomationProperties.SetHelpText(_id, "只读");
        AutomationProperties.SetHelpText(_directory, "只读");
        AutomationProperties.SetName(_title, OpenCodeAccessibilityText.MetadataName("会话标题", null));
        AutomationProperties.SetName(_id, OpenCodeAccessibilityText.MetadataName("会话 ID", null));
        AutomationProperties.SetName(_directory, OpenCodeAccessibilityText.MetadataName("工作目录", null));
        // Hierarchy: title (Subtitle ramp) → session ID (quiet monospace copy row) → cwd (label + readable path).
        _title.Style = OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.SubtitleStyleKey);
        _id.Style = OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.CodeStyleKey);
        _id.IsTextSelectionEnabled = false; // the row is a copy button; selection would swallow its click
        _directory.Style = OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.CodeStyleKey);
        // Native inset copy row: monospace ID and a copy glyph, with the full value in its tooltip.
        CopyButton.Padding = new Thickness(8, 4, 8, 4);
        // The containing card supplies padding; only the separate To Do viewport scrolls.
        var copyRow = new Grid
        {
            ColumnSpacing = 4, Children = { CopyButton, LinkButton },
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
        };
        Grid.SetColumn(LinkButton, 1);
        Header = new StackPanel { Spacing = 8, Children = { _title, copyRow } };
        // Read-only directory in a quiet inset box: folder glyph + one-line path (full path in the tooltip; selectable).
        var folder = new FontIcon { Glyph = "\uE8B7", FontSize = 14, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        var directoryRow = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { folder, _directory },
        };
        Grid.SetColumn(_directory, 1);
        var directoryBox = new Border
        {
            Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Child = directoryRow,
        };
        directoryBox.Style = OpenCodeInsightsTheme.InsetBox(); // ThemeResource setters follow light / dark / high contrast
        AutomationProperties.SetAutomationId(directoryBox, "OpenCodeRightPanelDirectory");
        Directory = directoryBox;
        _dot.Style = OpenCodeInsightsTheme.Dot(OpenCodeInsightsTheme.Success);
        _version.Style = OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.CaptionSubtleStyleKey);
        // Logo · version · green dot (no connected label); chevron says it opens details. Quiet until hover.
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 10, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        var footerRow = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _logo, _version, _dot } },
                chevron,
            },
        };
        Grid.SetColumn(chevron, 1);
        Footer = new Button
        {
            Margin = new Thickness(-4, 0, -4, 0), Padding = new Thickness(4, 6, 4, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = footerRow,
        };
        if (OpenCodeInteractionUi.TryStyle("OpenCodeTransparentToolButtonStyle") is { } footerStyle) Footer.Style = footerStyle;
        Footer.BorderThickness = new Thickness(0); // a quiet row on the card; hover/pressed fill still marks it as a button
        AutomationProperties.SetAutomationId(Footer, "OpenCodeRightPanelConnection");
        ToolTipService.SetToolTip(Footer, "连接详情");
        OpenCodeThemeAssets.BindWordmark(_logo);
    }

    public void RenderSession(OpenCodeRightPanelPresentation? session)
    {
        _title.Text = session?.Title ?? string.Empty;
        ToolTipService.SetToolTip(_title, string.IsNullOrEmpty(_title.Text) ? null : _title.Text);
        _id.Text = session?.SessionId ?? string.Empty;
        _directory.Text = session?.Directory ?? string.Empty;
        AutomationProperties.SetName(_title, OpenCodeAccessibilityText.MetadataName("会话标题", _title.Text));
        AutomationProperties.SetName(_id, OpenCodeAccessibilityText.MetadataName("会话 ID", _id.Text));
        AutomationProperties.SetName(_directory, OpenCodeAccessibilityText.MetadataName("工作目录", _directory.Text));
        ToolTipService.SetToolTip(_directory, string.IsNullOrEmpty(_directory.Text) ? null : _directory.Text);
        Directory.Visibility = string.IsNullOrEmpty(_directory.Text) ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(CopyButton, session is null ? null : "复制会话 ID");
        CopyButton.IsEnabled = session is not null;
        LinkButton.IsEnabled = OpenCodeSessionLink.IsId(session?.SessionId);
    }

    internal string DirectoryText => _directory.Text;
    internal string VersionText => _version.Text;

    public void RenderConnection(string? version, bool connected, OpenCodeServerProductKind product = OpenCodeServerProductKind.Unknown)
    {
        _version.Text = OpenCodeRightPanelPresentation.Version(version, product);
        _dot.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(Footer, OpenCodeRightPanelPresentation.ConnectionName(_version.Text, product, version));
    }

}
