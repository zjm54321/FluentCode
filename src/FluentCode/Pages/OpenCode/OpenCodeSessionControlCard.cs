using System.Numerics;
using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

// Presentation only. All selections and operation authority stay with the existing page/selector.
internal sealed class OpenCodeSessionControlCard : Grid
{
    internal OpenCodeNativeComboBox AgentButton { get; } = Entry("OpenCodeSidebarAgent", "选择智能体");
    internal Button ModelButton { get; } = ModelEntry();
    internal OpenCodeNativeComboBox VariantButton { get; } = Entry("OpenCodeSidebarVariant", "选择推理强度");
    private readonly Grid _editableRows = new() { ColumnSpacing = 4 };
    private readonly Grid _persistentBudgetStrip = new() { Visibility = Visibility.Collapsed, RowSpacing = 3,
        Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _persistentBudgetStatus = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Style = OpenCodeToolTheme.Text("TextFillColorSecondaryBrush") };
    private readonly ProgressBar _persistentBudgetProgress = new() { Height = 3, Minimum = 0, Maximum = 100, IsIndeterminate = false,
        Visibility = Visibility.Collapsed };
    // Layout D bottom-left floating card: in-app acrylic, card stroke, 8 radius, raised with a system ThemeShadow.
    private readonly Border _chrome = new() { Padding = new Thickness(8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
        Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 16) };

    internal OpenCodeSessionControlCard()
    {
        // Same outer edges as the 子智能体 card above; the dock grid owns the gutter and the 12epx card gap.
        AutomationProperties.SetAutomationId(this, "OpenCodeSessionControlCard");
        var rows = _editableRows;
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumnSpan(AgentButton, 2);
        Grid.SetRow(ModelButton, 1);
        Grid.SetRow(VariantButton, 1);
        Grid.SetColumn(VariantButton, 1);
        // Keep the original first gap without adding a Grid row gap for the collapsed budget.
        ModelButton.Margin = VariantButton.Margin = new Thickness(0, 4, 0, 0);
        // Model keeps the flexible width; effort is short ("高" / "xhigh"), capped so long variants ellipsize.
        VariantButton.MinWidth = 64;
        VariantButton.MaxWidth = 104;
        rows.Children.Add(AgentButton);
        rows.Children.Add(ModelButton);
        rows.Children.Add(VariantButton);
        InitializePersistentBudgetStrip();
        Grid.SetRow(_persistentBudgetStrip, 2);
        Grid.SetColumnSpan(_persistentBudgetStrip, 2);
        rows.Children.Add(_persistentBudgetStrip);
        _chrome.Child = rows;
        Children.Add(_chrome);
        _chrome.Style = OpenCodeInsightsTheme.DockCard(); // ThemeResource setters: light / dark / high contrast
    }

    private void InitializePersistentBudgetStrip()
    {
        AutomationProperties.SetAutomationId(_persistentBudgetStrip, "OpenCodePersistentBudgetStrip");
        AutomationProperties.SetName(_persistentBudgetProgress, "持续模式预算已用比例");
        for (var row = 0; row < 3; row++) _persistentBudgetStrip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _persistentBudgetStrip.Children.Add(new Border { Height = 1,
            Style = OpenCodeThemedXaml.BrushStyle("Border", ("Background", "DividerStrokeColorDefaultBrush")) });
        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var accent = OpenCodeToolTheme.Text("AccentTextFillColorPrimaryBrush");
        header.Children.Add(new TextBlock { Text = "∞", FontSize = 12, Style = accent, VerticalAlignment = VerticalAlignment.Center });
        var title = new TextBlock { Text = "持续深入", FontSize = 11, FontWeight = FontWeights.SemiBold, Style = accent,
            VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(_persistentBudgetStatus, 2);
        header.Children.Add(title);
        header.Children.Add(_persistentBudgetStatus);
        Grid.SetRow(header, 1);
        _persistentBudgetStrip.Children.Add(header);
        Grid.SetRow(_persistentBudgetProgress, 2);
        _persistentBudgetStrip.Children.Add(_persistentBudgetProgress);
    }

    internal void RenderPersistentBudget(bool isPersistentSelected, OpenCodePersistentBudget? latestBudget)
    {
        var active = latestBudget?.IsActive == true;
        _persistentBudgetStrip.Visibility = isPersistentSelected || active ? Visibility.Visible : Visibility.Collapsed;
        _persistentBudgetProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active && latestBudget is { DeadlineMs: { } deadline })
        {
            var now = DateTimeOffset.Now;
            var elapsed = (latestBudget.ProgressFraction(now.ToUnixTimeMilliseconds()) ?? 0) * 100;
            var remaining = latestBudget.RemainingMs(now.ToUnixTimeMilliseconds()) ?? 0;
            var duration = OpenCodePersistentBudget.FormatDuration(remaining);
            _persistentBudgetProgress.Value = elapsed;
            _persistentBudgetStatus.Text = remaining > 0 ? "剩 " + duration : duration;
            var tooltip = $"已用 {elapsed:0}% · {latestBudget.SummaryText(now)}"
                + "\n任务截止：" + OpenCodePersistentBudget.FormatLocalTimestamp(deadline)
                + (latestBudget.RenewedMs is { } renewed ? "\n上次续期：" + OpenCodePersistentBudget.FormatLocalTimestamp(renewed) : string.Empty);
            ToolTipService.SetToolTip(_persistentBudgetStrip, tooltip);
            AutomationProperties.SetHelpText(_persistentBudgetProgress, tooltip);
        }
        else
        {
            _persistentBudgetStatus.Text = isPersistentSelected ? "发送后启动 24 小时滚动预算" : "预算已结束";
            ToolTipService.SetToolTip(_persistentBudgetStrip, "持续深入 · " + _persistentBudgetStatus.Text);
        }
    }

    internal void Render(string agent, string? color, string? modelId, string modelName, string variant,
        string scope, bool agentEnabled, bool modelEnabled, bool variantEnabled, string? agentDescription, bool pendingAgent = false,
        bool pendingModel = false)
    {
        if (_chrome.Child != _editableRows) _chrome.Child = _editableRows;
        _chrome.Visibility = Visibility.Visible;
        Describe(AgentButton, "智能体：" + agent, scope, agentDescription);
        Describe(ModelButton, "模型：" + modelName, scope + (pendingModel ? " · 下次发送生效" : string.Empty));
        Describe(VariantButton, "推理强度：" + variant, scope + (pendingModel ? " · 下次发送生效" : string.Empty));
        AgentButton.IsEnabled = agentEnabled;
        ModelButton.IsEnabled = modelEnabled;
        VariantButton.IsEnabled = variantEnabled;
    }

    internal void RenderReadOnly(OpenCodeChildSessionControl value)
    {
        // Preserve the exact same two-row native controls. Only the child's execution projection seeds them.
        if (_chrome.Child != _editableRows) _chrome.Child = _editableRows;
        _chrome.Visibility = Visibility.Visible;
        RenderPersistentBudget(false, null);
        var noChoices = Array.Empty<OpenCodeNativeComboBox.Choice>();
        AgentButton.Render(value.Agent is { } agent ? new[] { OpenCodeNativeComboBox.Agent(new(agent, agent, null, true, null)) }
            : noChoices, value.Agent, false);
        var model = value.ModelName is { } name && value.Model is { } reference
            ? new FluentCode.Services.OpenCode.OpenCodeModelInfo { Id = reference.Id, ProviderId = reference.ProviderId, Name = name } : null;
        RenderModelButton(ModelButton, model, false);
        var effort = new OpenCodeEffortChoice(value.Model?.Variant);
        VariantButton.Render(value.Effort is { } label ? new[] { OpenCodeNativeComboBox.Effort(value.Model?.Variant, label) } : noChoices, effort, false);
        Describe(AgentButton, "智能体：" + (value.Agent ?? "未知"), "子智能体会话仅供查看。", readOnly: true);
        Describe(ModelButton, "模型：" + (value.ModelName ?? "未知"), "子智能体会话仅供查看。", readOnly: true);
        Describe(VariantButton, "推理强度：" + (value.Effort ?? OpenCodeModelPresentation.VariantLabel(null)), "子智能体会话仅供查看。", readOnly: true);
    }

    private static OpenCodeNativeComboBox Entry(string id, string name)
    {
        var button = new OpenCodeNativeComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 4, 6, 4), MinWidth = 0, MinHeight = 32 };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static Button ModelEntry()
    {
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 4, 6, 4), MinWidth = 0, MinHeight = 32 };
        AutomationProperties.SetAutomationId(button, "OpenCodeSidebarModel");
        AutomationProperties.SetName(button, "选择模型");
        return button;
    }

    internal static void RenderModelButton(Button button, OpenCodeModelInfo? model, bool enabled, bool expanded = true)
    {
        var identity = model?.ProviderId + "\t" + model?.Id + "\t" + model?.Name + "\t" + expanded;
        if (button.Tag as string != identity)
        {
            button.Tag = identity;
            button.Content = model is null ? new TextBlock { Text = "未知" }
                : expanded ? OpenCodeModelLogo.Label(model.Id, model.Name!) : OpenCodeModelLogo.Create(model.Id, model.Name);
        }
        button.IsEnabled = enabled;
    }

    private static void Describe(Control button, string name, string scope, string? tooltip = null, bool readOnly = false)
    {
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, scope);
        ToolTipService.SetToolTip(button, tooltip ?? name + (readOnly ? "（只读）" : string.Empty));
    }
}
