using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Services.OpenCode;
using FluentCode.Services.OpenCode.ComputerUse;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Native theme-solid 子智能体 card. The working-only filter is the default; the app-wide in-memory toggle
/// and collapsed groups survive session/stream updates. Only real child sessions are navigable.
/// </summary>
internal sealed class OpenCodeAgentTreeView : UserControl
{
    private readonly TreeView _tree;
    private readonly TreeView _terminalTree;
    private readonly FrameworkElement _terminalDivider;
    private readonly TreeView _automationTree;
    private readonly FrameworkElement _automationDivider;
    private readonly TreeView _cuaTree;
    private readonly FrameworkElement _cuaDivider;
    private readonly ToggleButton _all;
    private readonly FrameworkElement _card;
    private readonly Button _parentReturn;
    private readonly TextBlock _hint;
    private readonly Dictionary<string, bool> _expanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TreeViewNode> _groups = new(StringComparer.Ordinal);
    private IReadOnlyList<OpenCodeTreeAgent> _agents = Array.Empty<OpenCodeTreeAgent>();
    private IReadOnlyList<OpenCodeTreeShell> _shells = Array.Empty<OpenCodeTreeShell>();
    private IReadOnlyList<OpenCodeAutomationInfo> _automations = Array.Empty<OpenCodeAutomationInfo>();
    private OpenCodeCuaSidebarState? _cuaState;
    private string? _cuaVisualKey;
    private bool _automationsBusy;
    private string? _readHint;
    private static bool _showAll;
    internal event Action<string>? SessionRequested;
    internal event Action<string>? ShellRequested;
    internal event Action? ParentReturnRequested;
    internal event Action<OpenCodeAutomationInfo>? AutomationInvoked;
    internal event Action<OpenCodeAutomationInfo, OpenCodeAutomationOperation>? AutomationOperationRequested;
    internal event Action? AutomationCreateRequested;
    internal event Action? ComputerUseStopRequested;
    internal event Action<OpenCodeCuaAppIdentity>? ComputerUseRevokeRememberedRequested;
    internal event Action? ComputerUseSettingsRequested;

    internal OpenCodeAgentTreeView()
    {
        Content = (FrameworkElement)XamlReader.Load("""
            <Grid RowDefinitions="Auto,*" RowSpacing="8" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Border x:Name="Card" Grid.Row="1" Padding="8,8,8,8" Translation="0,0,16">
              <Border.Shadow>
                <ThemeShadow />
              </Border.Shadow>
              <Grid RowDefinitions="Auto,Auto,*" RowSpacing="8">
                <Grid ColumnDefinitions="*,Auto" ColumnSpacing="8" Padding="4,0,0,0">
                  <TextBlock Text="子智能体" Style="{ThemeResource BodyStrongTextBlockStyle}"
                              VerticalAlignment="Center" TextTrimming="CharacterEllipsis" />
                  <ToggleButton x:Name="All" Grid.Column="1" Height="28" Padding="8,0" MinWidth="0"
                                AutomationProperties.Name="全部智能体、终端、自动化与桌面操控"
                                ToolTipService.ToolTip="显示全部智能体、终端、自动化与桌面操控">
                    <StackPanel Orientation="Horizontal" Spacing="6">
                      <FontIcon Glyph="&#xE71C;" FontSize="12" />
                      <TextBlock Text="全部" FontSize="12" />
                    </StackPanel>
                  </ToggleButton>
                </Grid>
                <TextBlock x:Name="Hint" Grid.Row="1" Margin="4,0,0,0" TextWrapping="Wrap"
                           Style="{ThemeResource CaptionSubtleTextBlockStyle}" />
                <!-- LeftDock's star row bounds this viewport; only the tree content scrolls.
                     A bare StackPanel measured its TreeViews at infinite height, so the native
                     viewers never had overflow. One shared viewer keeps every section reachable. -->
                <ScrollViewer x:Name="TreeScroll" Grid.Row="2" VerticalScrollBarVisibility="Auto"
                              VerticalScrollMode="Auto" HorizontalScrollBarVisibility="Disabled"
                              HorizontalScrollMode="Disabled" ZoomMode="Disabled" IsTabStop="True"
                              AutomationProperties.Name="子智能体、终端、自动化与桌面操控滚动区域">
                <StackPanel>
                <TreeView x:Name="Tree" SelectionMode="None" CanDragItems="False"
                          ScrollViewer.VerticalScrollBarVisibility="Disabled" ScrollViewer.VerticalScrollMode="Disabled"
                          CanReorderItems="False" AllowDrop="False" AutomationProperties.Name="子智能体会话树">
                  <TreeView.ItemTemplate>
                    <DataTemplate><ContentPresenter Content="{Binding Content}" HorizontalAlignment="Stretch" /></DataTemplate>
                  </TreeView.ItemTemplate>
                  <TreeView.ItemContainerStyle>
                    <Style TargetType="TreeViewItem">
                      <Setter Property="HorizontalContentAlignment" Value="Stretch" />
                      <Setter Property="UseSystemFocusVisuals" Value="True" />
                      <Setter Property="MinHeight" Value="30" />
                      <Setter Property="GlyphSize" Value="10" />
                      <Setter Property="Template">
                        <Setter.Value>
                          <!-- Native TreeViewItem named parts and template settings retain native keyboard,
                                ExpandCollapse automation and keyboard input. Row invocation owns pointer toggling. -->
                          <ControlTemplate TargetType="TreeViewItem">
                            <Grid x:Name="ContentPresenterGrid" Background="Transparent"
                                  BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                                  CornerRadius="{ThemeResource ControlCornerRadius}" Margin="2,0" Padding="4,3">
                              <VisualStateManager.VisualStateGroups>
                                <VisualStateGroup x:Name="CommonStates">
                                  <VisualState x:Name="Normal" />
                                  <VisualState x:Name="PointerOver">
                                    <VisualState.Setters>
                                      <Setter Target="ContentPresenterGrid.Background" Value="{ThemeResource TreeViewItemBackgroundPointerOver}" />
                                      <Setter Target="ChevronHover.Opacity" Value="1" />
                                    </VisualState.Setters>
                                  </VisualState>
                                  <VisualState x:Name="Pressed">
                                    <VisualState.Setters>
                                      <Setter Target="ContentPresenterGrid.Background" Value="{ThemeResource TreeViewItemBackgroundPressed}" />
                                      <Setter Target="ChevronHover.Opacity" Value="1" />
                                    </VisualState.Setters>
                                  </VisualState>
                                  <VisualState x:Name="Selected">
                                    <VisualState.Setters>
                                      <Setter Target="ContentPresenterGrid.Background" Value="{ThemeResource TreeViewItemBackgroundSelected}" />
                                    </VisualState.Setters>
                                  </VisualState>
                                  <VisualState x:Name="PointerOverSelected">
                                    <VisualState.Setters>
                                      <Setter Target="ContentPresenterGrid.Background" Value="{ThemeResource TreeViewItemBackgroundSelectedPointerOver}" />
                                      <Setter Target="ChevronHover.Opacity" Value="1" />
                                    </VisualState.Setters>
                                  </VisualState>
                                  <VisualState x:Name="PressedSelected">
                                    <VisualState.Setters>
                                      <Setter Target="ContentPresenterGrid.Background" Value="{ThemeResource TreeViewItemBackgroundSelectedPressed}" />
                                      <Setter Target="ChevronHover.Opacity" Value="1" />
                                    </VisualState.Setters>
                                  </VisualState>
                                  <VisualState x:Name="Disabled">
                                    <VisualState.Setters><Setter Target="ContentPresenterGrid.Opacity" Value="0.5" /></VisualState.Setters>
                                  </VisualState>
                                  <VisualState x:Name="SelectedDisabled">
                                    <VisualState.Setters>
                                      <Setter Target="ContentPresenterGrid.Opacity" Value="0.5" />
                                    </VisualState.Setters>
                                  </VisualState>
                                </VisualStateGroup>
                              </VisualStateManager.VisualStateGroups>
                              <Grid x:Name="MultiSelectGrid" ColumnDefinitions="Auto,*,Auto" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                    Padding="{Binding RelativeSource={RelativeSource TemplatedParent}, Path=TreeViewItemTemplateSettings.Indentation}">
                                <CheckBox x:Name="MultiSelectCheckBox" Visibility="Collapsed" IsTabStop="False" AutomationProperties.AccessibilityView="Raw" />
                                <ContentPresenter x:Name="ContentPresenter" Grid.Column="1" Margin="6,0,0,0"
                                                  Content="{TemplateBinding Content}" ContentTemplate="{TemplateBinding ContentTemplate}"
                                                  ContentTransitions="{TemplateBinding ContentTransitions}"
                                                  Foreground="{TemplateBinding Foreground}" HorizontalAlignment="Stretch" VerticalAlignment="Center" />
                                <Grid x:Name="ChevronHover" Grid.Column="2" Opacity="0">
                                  <!-- Let the whole row invoke once, including the inline glyph; the native
                                       chevron must not also toggle independently on the same pointer input. -->
                                  <Grid x:Name="ExpandCollapseChevron" Width="20" IsHitTestVisible="False" Opacity="{TemplateBinding GlyphOpacity}">
                                    <TextBlock x:Name="CollapsedGlyph" Text="{TemplateBinding CollapsedGlyph}"
                                               Visibility="{Binding RelativeSource={RelativeSource TemplatedParent}, Path=TreeViewItemTemplateSettings.CollapsedGlyphVisibility}"
                                               FontFamily="{ThemeResource SymbolThemeFontFamily}" FontSize="{TemplateBinding GlyphSize}"
                                               Foreground="{TemplateBinding GlyphBrush}" VerticalAlignment="Center" HorizontalAlignment="Center"
                                               IsHitTestVisible="False" AutomationProperties.AccessibilityView="Raw" />
                                    <TextBlock x:Name="ExpandedGlyph" Text="{TemplateBinding ExpandedGlyph}"
                                               Visibility="{Binding RelativeSource={RelativeSource TemplatedParent}, Path=TreeViewItemTemplateSettings.ExpandedGlyphVisibility}"
                                               FontFamily="{ThemeResource SymbolThemeFontFamily}" FontSize="{TemplateBinding GlyphSize}"
                                               Foreground="{TemplateBinding GlyphBrush}" VerticalAlignment="Center" HorizontalAlignment="Center"
                                               IsHitTestVisible="False" AutomationProperties.AccessibilityView="Raw" />
                                  </Grid>
                                </Grid>
                              </Grid>
                            </Grid>
                          </ControlTemplate>
                        </Setter.Value>
                      </Setter>
                    </Style>
                  </TreeView.ItemContainerStyle>
                </TreeView>
                <!-- The divider is outside either TreeView: it never shares row hover/focus chrome. -->
                <Border x:Name="TerminalDivider" Height="1" Margin="4,8,4,8" Visibility="Collapsed"
                        Style="{StaticResource OpenCodeDividerSurfaceStyle}" />
                <TreeView x:Name="TerminalTree" SelectionMode="None" CanDragItems="False"
                          ScrollViewer.VerticalScrollBarVisibility="Disabled" ScrollViewer.VerticalScrollMode="Disabled"
                          CanReorderItems="False" AllowDrop="False" Visibility="Collapsed" AutomationProperties.Name="终端会话树" />
                <Border x:Name="AutomationDivider" Height="1" Margin="4,8,4,8" Visibility="Collapsed"
                        Style="{StaticResource OpenCodeDividerSurfaceStyle}" />
                <TreeView x:Name="AutomationTree" SelectionMode="None" CanDragItems="False"
                          ScrollViewer.VerticalScrollBarVisibility="Disabled" ScrollViewer.VerticalScrollMode="Disabled"
                          CanReorderItems="False" AllowDrop="False" Visibility="Collapsed" AutomationProperties.Name="自动化列表" />
                <Border x:Name="CuaDivider" Height="1" Margin="4,8,4,8" Visibility="Collapsed"
                        Style="{StaticResource OpenCodeDividerSurfaceStyle}" />
                <TreeView x:Name="CuaTree" SelectionMode="None" CanDragItems="False"
                          ScrollViewer.VerticalScrollBarVisibility="Disabled" ScrollViewer.VerticalScrollMode="Disabled"
                          CanReorderItems="False" AllowDrop="False" Visibility="Collapsed" AutomationProperties.Name="桌面操控（CUA）" />
                </StackPanel>
                </ScrollViewer>
              </Grid>
            </Border>
            <Button x:Name="ParentReturn" Content="返回上级智能体" Visibility="Collapsed"
                    HorizontalAlignment="Stretch" HorizontalContentAlignment="Center" Padding="12,10"
                    AutomationProperties.Name="返回上级智能体" />
            </Grid>
            """);
        var root = (FrameworkElement)Content;
        VerticalAlignment = VerticalAlignment.Top;
        _card = (FrameworkElement)root.FindName("Card");
        _card.Style = OpenCodeInsightsTheme.DockCard();
        _parentReturn = (Button)root.FindName("ParentReturn");
        _parentReturn.Click += (_, _) => ParentReturnRequested?.Invoke();
        _tree = (TreeView)root.FindName("Tree");
        _terminalTree = (TreeView)root.FindName("TerminalTree");
        _terminalDivider = (FrameworkElement)root.FindName("TerminalDivider");
        _automationTree = (TreeView)root.FindName("AutomationTree");
        _automationDivider = (FrameworkElement)root.FindName("AutomationDivider");
        _cuaTree = (TreeView)root.FindName("CuaTree");
        _cuaDivider = (FrameworkElement)root.FindName("CuaDivider");
        _terminalTree.ItemTemplate = _tree.ItemTemplate;
        _terminalTree.ItemContainerStyle = _tree.ItemContainerStyle;
        _automationTree.ItemTemplate = _tree.ItemTemplate;
        _automationTree.ItemContainerStyle = _tree.ItemContainerStyle;
        _cuaTree.ItemTemplate = _tree.ItemTemplate;
        _cuaTree.ItemContainerStyle = _tree.ItemContainerStyle;
        _tree.ItemInvoked += OnTreeItemInvoked;
        _terminalTree.ItemInvoked += OnTreeItemInvoked;
        _automationTree.ItemInvoked += OnTreeItemInvoked;
        _cuaTree.ItemInvoked += OnTreeItemInvoked;
        _all = (ToggleButton)root.FindName("All");
        _all.IsChecked = _showAll;
        _all.Checked += (_, _) => { _showAll = true; RenderGroups(); };
        _all.Unchecked += (_, _) => { _showAll = false; RenderGroups(); };
        _hint = (TextBlock)root.FindName("Hint");
    }

    private void OnTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs e)
    {
        var node = e.InvokedItem as TreeViewNode;
        var content = node?.Content ?? e.InvokedItem;
        if (node is not null && _groups.Values.Contains(node)) node.IsExpanded = !node.IsExpanded;
        if (content is FrameworkElement { Tag: OpenCodeTreeInstance instance }) SessionRequested?.Invoke(instance.Id);
        if (content is FrameworkElement { Tag: OpenCodeTreeShell shell }) ShellRequested?.Invoke(shell.Id);
        if (content is FrameworkElement { Tag: OpenCodeAutomationInfo automation }) AutomationInvoked?.Invoke(automation);
    }

    internal void Reset()
    {
        _card.Visibility = Visibility.Visible;
        _parentReturn.Visibility = Visibility.Collapsed;
        _tree.RootNodes.Clear();
        _terminalTree.RootNodes.Clear();
        _terminalTree.Visibility = Visibility.Collapsed;
        _terminalDivider.Visibility = Visibility.Collapsed;
        _automationTree.RootNodes.Clear();
        _automationTree.Visibility = Visibility.Collapsed;
        _automationDivider.Visibility = Visibility.Collapsed;
        _cuaTree.RootNodes.Clear();
        _cuaTree.Visibility = Visibility.Collapsed;
        _cuaDivider.Visibility = Visibility.Collapsed;
        _agents = Array.Empty<OpenCodeTreeAgent>();
        _shells = Array.Empty<OpenCodeTreeShell>();
        _automations = Array.Empty<OpenCodeAutomationInfo>();
        _cuaState = null;
        _cuaVisualKey = null;
        _automationsBusy = false;
        _expanded.Clear();
        _groups.Clear();
        _readHint = "正在读取…";
        _hint.Text = _readHint;
        _hint.Visibility = Visibility.Visible;
    }

    internal void Render(IReadOnlyList<OpenCodeTreeAgent> agents, IReadOnlyList<OpenCodeTreeShell> shells, string? hint)
    {
        _card.Visibility = Visibility.Visible;
        _parentReturn.Visibility = Visibility.Collapsed;
        _agents = agents;
        _shells = shells;
        _readHint = hint;
        RenderGroups();
    }

    internal void RenderAutomations(IReadOnlyList<OpenCodeAutomationInfo> automations, bool busy = false)
    {
        _automations = automations;
        _automationsBusy = busy;
        RenderGroups();
    }

    internal void RenderComputerUse(OpenCodeCuaSidebarState? state)
    {
        var key = CuaVisualKey(state, _showAll);
        _cuaState = state;
        if (key == _cuaVisualKey) return;
        RenderGroups();
    }

    private static string CuaVisualKey(OpenCodeCuaSidebarState? state, bool showAll)
    {
        if (state is null || !OpenCodeCuaStatusPresentation.ShowInSidebar(state, showAll)) return "hidden";
        var apps = string.Join("|", state.Apps.Select(a =>
            $"{a.App.DisplayName}\t{a.App.Aumid}\t{a.App.ExecutablePath}\t{a.IsRemembered}\t{a.IsActiveTarget}"));
        return $"{OpenCodeCuaStatusPresentation.SidebarWorking(state)}\n{state.EmergencyStopped}\n{state.StopBusy}\n"
            + $"{OpenCodeCuaStatusPresentation.ShowBar(state.Status)}\n{OpenCodeCuaStatusPresentation.SidebarBadge(state)}\n"
            + $"{OpenCodeCuaStatusPresentation.SidebarStatusLine(state)}\n{apps}";
    }

    internal void ShowParentReturn(bool enabled)
    {
        _card.Visibility = Visibility.Visible;
        _parentReturn.Visibility = Visibility.Visible;
        _parentReturn.IsEnabled = enabled;
    }

    private void RenderGroups()
    {
        foreach (var (key, node) in _groups) _expanded[key] = node.IsExpanded;
        _groups.Clear();
        _tree.RootNodes.Clear();
        _terminalTree.RootNodes.Clear();
        _terminalTree.Visibility = Visibility.Collapsed;
        _terminalDivider.Visibility = Visibility.Collapsed;
        _automationTree.RootNodes.Clear();
        _automationTree.Visibility = Visibility.Collapsed;
        _automationDivider.Visibility = Visibility.Collapsed;
        _cuaTree.RootNodes.Clear();
        _cuaTree.Visibility = Visibility.Collapsed;
        _cuaDivider.Visibility = Visibility.Collapsed;
        foreach (var agent in OpenCodeAgentTreeProjection.VisibleAgents(_agents, _showAll))
        {
            var name = OpenCodeAgentIcons.DisplayName(agent.Name);
            var children = OpenCodeAgentTreeProjection.VisibleInstances(agent.Children, _showAll);
            var rows = children.Select(instance => Row(instance.Title, instance.Model, instance.Status, instance, agent)).ToArray();
            var working = OpenCodeAgentTreeProjection.RunningCount(agent.Children);
            Group("agent:" + agent.Id, name, OpenCodeAgentIcons.Glyph(agent.Id),
                OpenCodeAgentTreeProjection.CountLabel(working, OpenCodeAgentTreeProjection.InstanceCount(agent.Children), _showAll), rows,
                agent.Children.Count == 0, name, agent.Color, agent.Id);
            var group = _groups["agent:" + agent.Id];
            for (var i = 0; i < children.Count; i++)
            {
                foreach (var nested in OpenCodeAgentTreeProjection.VisibleInstances(children[i].Children, _showAll))
                    group.Children[i].Children.Add(new TreeViewNode
                    {
                        Content = Row(nested.Title, nested.Model, nested.Status, nested,
                            _agents.FirstOrDefault(a => a.Id == nested.AgentId)),
                    });
                group.Children[i].IsExpanded = true;
            }
        }
        var shells = OpenCodeAgentTreeProjection.VisibleShells(_shells, _showAll);
        if (shells.Count > 0)
        {
            _terminalTree.Visibility = Visibility.Visible;
            _terminalDivider.Visibility = _groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var rows = new List<FrameworkElement>();
            foreach (var shell in shells)
            {
                var kind = shell.Kind switch { OpenCodeTreeShellKind.Background => "后台", OpenCodeTreeShellKind.Foreground => "前台", _ => string.Empty };
                rows.Add(Row(shell.Command, kind, shell.Status, shell));
            }
            Group("shell", "终端", "\uE756",
                OpenCodeAgentTreeProjection.CountLabel(_shells.Count(s => s.Status == OpenCodeTreeStatus.Running), _shells.Count, _showAll),
                rows, false, "终端");
        }
        var automations = OpenCodeAutomationPresentation.SidebarAutomations(_automations, _showAll);
        if (automations.Count > 0)
        {
            _automationTree.Visibility = Visibility.Visible;
            _automationDivider.Visibility = _groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var rows = automations.Select(AutomationRow).ToArray();
            Group("automation", "自动化", "\uE823",
                OpenCodeAutomationPresentation.SidebarCountLabel(_automations, _showAll),
                rows, false, "自动化");
        }
        _cuaVisualKey = CuaVisualKey(_cuaState, _showAll);
        if (_cuaState is { } cua && OpenCodeCuaStatusPresentation.ShowInSidebar(cua, _showAll))
        {
            _cuaTree.Visibility = Visibility.Visible;
            _cuaDivider.Visibility = _groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var rows = new List<FrameworkElement> { CuaStatusRow(cua) };
            rows.AddRange(cua.Apps.Select(app => CuaAppRow(cua, app)));
            Group("cua", "桌面操控", "\uE7F4", OpenCodeCuaStatusPresentation.SidebarBadge(cua), rows,
                dimmed: false, tooltip: "Windows 桌面操控（CUA）");
        }
        var hint = _readHint ?? OpenCodeAgentTreeProjection.EmptyHint(_groups.Count, _showAll);
        _hint.Text = hint ?? string.Empty;
        _hint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    private TreeViewNode Group(string key, string name, string glyph, string count,
        IReadOnlyList<FrameworkElement> rows, bool dimmed, string tooltip, string? color = null, string? agentName = null)
    {
        var content = new Grid { ColumnSpacing = 8, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = agentName is null
            ? new FontIcon { Style = OpenCodeInteractionUi.TryStyle("OpenCodeAgentTreeAccentIconStyle") }
            : OpenCodeAgentIconTheme.Create(agentName, color);
        icon.Glyph = glyph;
        content.Children.Add(key == "shell" ? OpenCodeQuickAccessStyle.TerminalIcon(14, "AccentTextFillColorPrimaryBrush") : icon);
        var label = new TextBlock { Text = name, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, MaxLines = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Style = OpenCodeInsightsTheme.TreeLabel(dimmed) };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        var counter = Caption(count);
        Grid.SetColumn(counter, 2);
        content.Children.Add(counter);
        foreach (var child in content.Children) child.IsHitTestVisible = false;
        ToolTipService.SetToolTip(content, tooltip);
        NameTreeContent(content, name + "，" + count, key switch
        {
            "automation" => CreateAutomationGroupMenu(),
            "cua" => CreateCuaGroupMenu(),
            _ => null,
        });
        var group = new TreeViewNode { Content = content, IsExpanded = !_expanded.TryGetValue(key, out var open) || open };
        foreach (var row in rows) group.Children.Add(new TreeViewNode { Content = row });
        _groups.Add(key, group);
        if (key == "shell") _terminalTree.RootNodes.Add(group);
        else if (key == "automation") _automationTree.RootNodes.Add(group);
        else if (key == "cua") _cuaTree.RootNodes.Add(group);
        else _tree.RootNodes.Add(group);
        return group;
    }

    private static void NameTreeContent(FrameworkElement content, string name, FlyoutBase? contextFlyout = null)
    {
        AutomationProperties.SetName(content, name);
        // Node mode's native peer otherwise announces TreeViewNode.ToString(), not its UI content.
        content.Loaded += (_, _) =>
        {
            DependencyObject? parent = content;
            while ((parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent)) is not null)
                if (parent is TreeViewItem item)
                {
                    AutomationProperties.SetName(item, name);
                    // Leaves need the finite row width for ellipsis; groups remain compact so the
                    // expansion chevron stays beside the name, not at the far edge of the card.
                    item.HorizontalContentAlignment = content.Tag is OpenCodeTreeInstance or OpenCodeTreeShell
                        or OpenCodeAutomationInfo or OpenCodeCuaSidebarState or OpenCodeCuaSidebarApp
                        ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                    if (contextFlyout is not null) item.ContextFlyout = contextFlyout;
                    break;
                }
        };
    }

    private Grid CuaStatusRow(OpenCodeCuaSidebarState state)
    {
        var statusText = OpenCodeCuaStatusPresentation.SidebarStatusLine(state);
        FrameworkElement indicator;
        if (OpenCodeCuaStatusPresentation.SidebarWorking(state))
        {
            indicator = OpenCodeProgressRingSync.Create(accessibleName: "正在操控桌面");
        }
        else
        {
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5) };
            var brush = state.EmergencyStopped ? OpenCodeToolTheme.Caution
                : state.Status is { HasGrant: true } ? OpenCodeToolTheme.Success : OpenCodeToolTheme.TextTertiary;
            OpenCodeToolTheme.Apply(dot, OpenCodeToolTheme.Border(brush));
            indicator = dot;
        }

        var row = CuaRow(state, statusText, indicator);
        if (!state.StopBusy && OpenCodeCuaStatusPresentation.ShowBar(state.Status))
        {
            var stop = new Button
            {
                Content = "急停", FontSize = 11, Height = 22, MinHeight = 22, MinWidth = 0,
                Padding = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(stop, "OpenCodeComputerUseStop");
            ToolTipService.SetToolTip(stop, "立即停止桌面操控并清除本次会话授权");
            stop.Click += (_, _) => ComputerUseStopRequested?.Invoke();
            Grid.SetColumn(stop, 3);
            row.Children.Add(stop);
        }
        ToolTipService.SetToolTip(row, statusText);
        NameTreeContent(row, statusText, CreateCuaMenu(state, "桌面操控设置"));
        return row;
    }

    private Grid CuaAppRow(OpenCodeCuaSidebarState state, OpenCodeCuaSidebarApp app)
    {
        var statusText = $"正在操作「{app.App.DisplayName}」";
        FrameworkElement indicator = app.IsActiveTarget ? OpenCodeProgressRingSync.Create(accessibleName: statusText)
            : new FontIcon { Glyph = "\uE73E", FontSize = 11, Style = OpenCodeToolTheme.Icon(OpenCodeToolTheme.Success) };
        var row = CuaRow(app, app.App.DisplayName, indicator);
        var caption = Caption(app.IsRemembered ? "始终允许" : "本次会话");
        caption.IsHitTestVisible = false;
        Grid.SetColumn(caption, 3);
        row.Children.Add(caption);
        var scope = app.IsRemembered ? "授权范围：始终允许（右键可撤销）" : "授权范围：仅本次会话";
        ToolTipService.SetToolTip(row, app.App.DisplayName + "\n" + (app.App.ExecutablePath ?? app.App.Aumid ?? "") + "\n" + scope);
        NameTreeContent(row, (app.IsActiveTarget ? statusText : app.App.DisplayName) + "，" + caption.Text,
            CreateCuaMenu(state, "打开桌面操控设置", app));
        return row;
    }

    private static Grid CuaRow(object tag, string text, FrameworkElement indicator)
    {
        var row = new Grid { Tag = tag, ColumnSpacing = 8, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Center;
        indicator.IsHitTestVisible = false;
        row.Children.Add(indicator);
        var title = new TextBlock
        {
            Text = text, FontSize = 12, LineHeight = 16, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
        };
        Grid.SetColumn(title, 2);
        row.Children.Add(title);
        return row;
    }

    private FlyoutBase CreateCuaGroupMenu() => CreateCuaMenu(_cuaState!, "打开桌面操控设置");

    private FlyoutBase CreateCuaMenu(OpenCodeCuaSidebarState state, string settingsLabel, OpenCodeCuaSidebarApp? app = null)
        => OpenCodeContextMenu.Create(_ =>
        {
            var commands = new List<OpenCodeContextCommand?>();
            if (app is { IsRemembered: true })
                commands.Add(new($"撤销「{app.App.DisplayName}」永久授权", "\uE74D",
                    () => ComputerUseRevokeRememberedRequested?.Invoke(app.App)) { Critical = true });
            else if (OpenCodeCuaStatusPresentation.ShowBar(state.Status))
                commands.Add(new("急停并清除会话授权", "\uE71A", () => ComputerUseStopRequested?.Invoke())
                    { Critical = true, Enabled = !state.StopBusy });
            commands.Add(new(settingsLabel, "\uE713", () => ComputerUseSettingsRequested?.Invoke()));
            return commands;
        });

    private Grid AutomationRow(OpenCodeAutomationInfo item)
    {
        var row = new Grid { Tag = item, ColumnSpacing = 8, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statusText = item.Running ? "执行中" : OpenCodeAutomationPresentation.Status(item.Status);
        FrameworkElement indicator;
        if (item.Running)
        {
            indicator = OpenCodeProgressRingSync.Create(accessibleName: statusText);
        }
        else
        {
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5) };
            var brush = item.Status == "paused" ? OpenCodeToolTheme.TextTertiary
                : item.LastOutcome == "failed" ? OpenCodeToolTheme.Caution : OpenCodeToolTheme.Success;
            OpenCodeToolTheme.Apply(dot, OpenCodeToolTheme.Border(brush));
            indicator = dot;
        }
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(indicator, 0);
        row.Children.Add(indicator);

        var title = new TextBlock
        {
            Text = OpenCodeAgentTreeProjection.RowTitle(item.Name),
            FontSize = 12,
            LineHeight = 16,
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = false,
        };
        if (item.Status == "paused")
        {
            OpenCodeToolTheme.Apply(title, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary));
            title.FontSize = 12;
            title.LineHeight = 16;
        }
        Grid.SetColumn(title, 2);
        row.Children.Add(title);

        var nextText = OpenCodeAutomationPresentation.CompactNextRun(item);
        var caption = Caption(nextText);
        caption.MaxWidth = 90;
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(caption, 3);
        row.Children.Add(caption);

        foreach (var child in row.Children) child.IsHitTestVisible = false;
        NameTreeContent(row, item.Name + "，" + nextText + "，" + statusText, CreateAutomationRowMenu(item));
        ToolTipService.SetToolTip(row, item.Name + " · " + statusText
            + "\n" + OpenCodeAutomationPresentation.Trigger(item.Trigger, item.Tz)
            + "\n下次 " + OpenCodeAutomationPresentation.Time(item.NextDueAt)
            + " · 上次 " + OpenCodeAutomationPresentation.Outcome(item.LastOutcome));
        return row;
    }

    private FlyoutBase CreateAutomationGroupMenu()
        => OpenCodeContextMenu.Create(_ => new OpenCodeContextCommand?[]
        {
            new("新建本会话自动化…", "\uE710", () => AutomationCreateRequested?.Invoke())
            {
                Enabled = !_automationsBusy,
                AutomationId = "OpenCodeAgentTreeAutomationCreate",
            },
        });

    private FlyoutBase CreateAutomationRowMenu(OpenCodeAutomationInfo item)
        => OpenCodeContextMenu.Create(_ =>
        {
            var canRun = !_automationsBusy && !item.Running && item.Trigger.Type != "event";
            var runReason = item.Running ? "自动化正在执行" : item.Trigger.Type == "event" ? "MCP 事件自动化不支持手动运行"
                : _automationsBusy ? "自动化操作进行中" : null;
            var commands = new List<OpenCodeContextCommand?>
            {
                new("立即运行", "\uE768", () => AutomationOperationRequested?.Invoke(item, OpenCodeAutomationOperation.Run))
                {
                    Enabled = canRun,
                    Description = runReason,
                    AutomationId = "OpenCodeAgentTreeAutomationRun",
                },
            };
            if (item.Status == "active")
            {
                commands.Add(new("暂停", "\uE769", () => AutomationOperationRequested?.Invoke(item, OpenCodeAutomationOperation.Pause))
                {
                    Enabled = !_automationsBusy,
                    AutomationId = "OpenCodeAgentTreeAutomationPause",
                });
            }
            else if (item.Status == "paused")
            {
                commands.Add(new("恢复", "\uE768", () => AutomationOperationRequested?.Invoke(item, OpenCodeAutomationOperation.Resume))
                {
                    Enabled = !_automationsBusy,
                    AutomationId = "OpenCodeAgentTreeAutomationResume",
                });
            }
            commands.Add(null);
            commands.Add(new("查看详情", "\uE946", () => AutomationInvoked?.Invoke(item))
            {
                AutomationId = "OpenCodeAgentTreeAutomationDetail",
            });
            commands.Add(new("在主页自动化中查看", "\uE823", () => AutomationOperationRequested?.Invoke(item, OpenCodeAutomationOperation.ShowHome))
            {
                AutomationId = "OpenCodeAgentTreeAutomationShowHome",
            });
            commands.Add(new("编辑", "\uE70F", () => AutomationOperationRequested?.Invoke(item, OpenCodeAutomationOperation.Edit))
            {
                Row = true,
                Enabled = !_automationsBusy,
                AutomationId = "OpenCodeAgentTreeAutomationEdit",
            });
            commands.Add(new("删除", "\uE74D", () => AutomationOperationRequested?.Invoke(item, OpenCodeAutomationOperation.Delete))
            {
                Row = true,
                Critical = true,
                Enabled = !_automationsBusy,
                AutomationId = "OpenCodeAgentTreeAutomationDelete",
            });
            return commands;
        });

    private static TextBlock Caption(string text)
        => new() { Text = text, Style = OpenCodeInteractionUi.TryStyle("OpenCodeAgentTreeCaptionTextStyle") };

    private static Grid Row(string title, string subtitle, OpenCodeTreeStatus status, object tag, OpenCodeTreeAgent? agent = null)
    {
        // A transparent surface makes command text and the empty trailing area invoke
        // the native TreeViewItem just like the status icon; null backgrounds do not hit-test.
        var row = new Grid { Tag = tag, ColumnSpacing = 8, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (agent is not null)
        {
            var agentIcon = OpenCodeAgentIconTheme.Create(agent.Id, agent.Color);
            Grid.SetColumn(agentIcon, 1);
            row.Children.Add(agentIcon);
        }
        var task = new TextBlock { Text = OpenCodeAgentTreeProjection.RowTitle(title), FontSize = 12, LineHeight = 16,
            VerticalAlignment = VerticalAlignment.Center, MaxLines = 1,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        if (tag is OpenCodeTreeShell)
        {
            task.Style = (Style)Application.Current.Resources[OpenCodeInteractionUi.CodeStyleKey];
        }
        // Code text styles can enable selection and consume clicks before TreeViewItem sees them.
        // Only the native full-width item owns pointer/hover/pressed/Enter interaction.
        task.IsTextSelectionEnabled = false;
        Grid.SetColumn(task, 2);
        row.Children.Add(task);
        var model = Caption(subtitle);
        model.MaxWidth = 90;
        model.VerticalAlignment = VerticalAlignment.Center;
        model.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(model, 3);
        row.Children.Add(model);
        FrameworkElement indicator;
        var statusText = status switch { OpenCodeTreeStatus.Running => "运行中", OpenCodeTreeStatus.Succeeded => "成功", OpenCodeTreeStatus.Failed => "失败", OpenCodeTreeStatus.Interrupted => "已中断", _ => "状态不可用" };
        if (tag is OpenCodeTreeShell)
        {
            // Terminal rows use the shared terminal status dot (same as the strip, list and overlay header).
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5) };
            OpenCodeTerminalUi.PaintDot(dot, status switch
            {
                OpenCodeTreeStatus.Running => OpenCodeTerminalState.Running,
                OpenCodeTreeStatus.Failed or OpenCodeTreeStatus.Interrupted => OpenCodeTerminalState.Failed,
                _ => OpenCodeTerminalState.Done,
            });
            indicator = dot;
        }
        // The default ring, phase-locked with every timeline ring (same shared clock, same 14px default look).
        else if (status == OpenCodeTreeStatus.Running) indicator = OpenCodeProgressRingSync.Create(accessibleName: statusText);
        else
        {
            var resource = status == OpenCodeTreeStatus.Succeeded ? "SystemFillColorSuccessBrush"
                : status == OpenCodeTreeStatus.Failed ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush";
            // Segoe Fluent glyphs share one optical size/baseline (text ✓/✕ glyphs drifted between fonts).
            var icon = (FontIcon)XamlReader.Load($"<FontIcon xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Foreground=\"{{ThemeResource {resource}}}\" FontSize=\"12\" />");
            icon.Glyph = status switch { OpenCodeTreeStatus.Succeeded => "\uE73E", OpenCodeTreeStatus.Failed => "\uE711", OpenCodeTreeStatus.Interrupted => "\uE73B", _ => "\uE9CE" };
            indicator = icon;
        }
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(indicator, 0);
        row.Children.Add(indicator);
        foreach (var child in row.Children) child.IsHitTestVisible = false;
        NameTreeContent(row, title + "，" + subtitle + "，" + statusText);
        ToolTipService.SetToolTip(row, title + (string.IsNullOrWhiteSpace(subtitle) ? string.Empty : " · " + subtitle) + "\n" + statusText);
        return row;
    }

}
