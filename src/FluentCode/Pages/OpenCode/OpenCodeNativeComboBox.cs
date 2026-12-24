using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

internal sealed record OpenCodeEffortChoice(string? Id);

// Real ComboBox: its template owns the popup, highlight, check, keyboard and disabled states.
public sealed class OpenCodeNativeComboBox : ComboBox
{
    internal sealed record Choice(object Key, string Name, Func<FrameworkElement> CreateVisual, string Identity,
        Func<FrameworkElement>? CreateCompactVisual = null, Func<FrameworkElement>? CreatePopupVisual = null)
    {
        public FrameworkElement Visual => CreateVisual();
        public override string ToString() => Name; // Native incremental text search uses the display name.
    }
    private sealed class ChoiceItem : ComboBoxItem
    {
        private readonly Choice _choice;
        private FrameworkElement _visual;

        internal ChoiceItem(Choice choice)
        {
            _choice = choice;
            _visual = CreatePopupVisual();
            Content = _visual;
            if (choice.CreatePopupVisual is not null)
                RegisterPropertyChangedCallback(IsSelectedProperty, (_, _) =>
                {
                    if (_visual is PersistentEffortPopup persistent) persistent.SetSelected(IsSelected);
                });
        }

        public override string ToString() => _choice.Name;

        private FrameworkElement CreatePopupVisual()
        {
            var visual = (_choice.CreatePopupVisual ?? _choice.CreateVisual)();
            if (visual is PersistentEffortPopup persistent) persistent.SetSelected(IsSelected);
            return visual;
        }

        // Stock ComboBox moves the selected UIElement row into its closed ContentPresenter and, when the
        // drop-down reopens, writes *whatever that presenter then holds* straight into this item's template
        // ContentPresenter (bypassing ContentControl.Content). OpenCodeNativeComboBox replaces the closed
        // presenter's content with its own (often icon-only) visual, so the selected row came back as a bare
        // gauge/glyph without its label. Reclaim the row: never let a foreign visual render here.
        private ContentPresenter? _presenter;

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (ReferenceEquals(_presenter, GetTemplateChild("ContentPresenter"))) return;
            _presenter = GetTemplateChild("ContentPresenter") as ContentPresenter;
            _presenter?.RegisterPropertyChangedCallback(ContentPresenter.ContentProperty, (_, _) => Reclaim());
            Reclaim();
        }

        private void Reclaim()
        {
            if (_presenter is null || _presenter.Content is null || ReferenceEquals(_presenter.Content, _visual)) return;
            // The original row may still be parented by the closed selection presenter; never share one element.
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_visual) is not null) { _visual = CreatePopupVisual(); Content = _visual; }
            _presenter.Content = _visual;
        }
    }

    private sealed class PersistentEffortPopup : Grid
    {
        private readonly OpenCodeComposerEffortGauge _gauge = new() { VerticalAlignment = VerticalAlignment.Center };

        internal PersistentEffortPopup(string name)
        {
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Children.Add(new Border { Height = 1, Margin = new Thickness(0, 2, 0, 4),
                Style = OpenCodeThemedXaml.BrushStyle("Border", ("Background", "DividerStrokeColorDefaultBrush")) });
            var lines = new StackPanel();
            lines.Children.Add(PersistentTitle(name));
            lines.Children.Add(new TextBlock { Text = "24 小时滚动自检 · 仅主会话", FontSize = 11,
                Style = OpenCodeToolTheme.Text("TextFillColorSecondaryBrush") });
            var row = PersistentRow(_gauge, lines);
            SetRow(row, 1);
            Children.Add(row);
        }

        internal void SetSelected(bool selected) => _gauge.RenderPersistent(selected);
    }

    private bool _rendering;
    private string? _itemsIdentity;
    private object? _current;
    private bool _labelExpanded = true;
    private ContentPresenter? _selectionPresenter;
    private Choice? _selectionVisualChoice;
    private bool _selectionVisualExpanded;
    // The effort box only (ShowDefaultEffort): what the closed box shows while no row is selected.
    private bool _effortBox;
    private Choice? _unselected;
    // No model is known here, so the gauge gets no levels: SemanticTicks would invent them.
    private static readonly Choice DefaultEffort = Effort(null, ticks: Array.Empty<OpenCodeEffortTick>());
    internal event Action<object>? ChoiceChanged;

    public OpenCodeNativeComboBox()
    {
        // Implicit styles are exact-type lookups. This derived control otherwise falls
        // back to the platform ComboBox template, not WinUI's rounded overlay template.
        Style = (Style)Application.Current.Resources["DefaultComboBoxStyle"];
        Resources["ComboBoxThemeMinWidth"] = 0d; // Stock template background otherwise imposes 64epx in icon-only mode.
        IsTextSearchEnabled = true;
        PlaceholderText = "未知";
        MinWidth = 0;
        MinHeight = 32;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        // Supply native containers directly: runtime Binding to an internal CLR record's
        // Visual getter is not a reliable WinRT property surface in the packaged app.
        SelectionChanged += (_, _) =>
        {
            UpdateSelectionVisual();
            if (_rendering || !IsEnabled || SelectedItem is not ComboBoxItem { Tag: Choice choice } || Equals(_current, choice.Key)) return;
            _current = choice.Key;
            ChoiceChanged?.Invoke(choice.Key);
        };
        DropDownClosed += (_, _) => UpdateSelectionVisual(force: true);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        // Keep the platform popup, automation peer and keyboard behavior; only remove
        // the redundant closed-control arrow from these compact agent/effort choices.
        if (GetTemplateChild("DropDownGlyph") is FrameworkElement glyph) glyph.Visibility = Visibility.Collapsed;
        _selectionPresenter = GetTemplateChild("ContentPresenter") as ContentPresenter;
        // Stock WinUI reserves a 38px second column for the arrow. Span it rather
        // than replacing the native template or clipping compact selection icons.
        if (_selectionPresenter is not null) Grid.SetColumnSpan(_selectionPresenter, 2);
        UpdateSelectionVisual(force: true);
    }

    internal void SetLabelExpanded(bool expanded)
    {
        _labelExpanded = expanded;
        UpdateSelectionVisual();
    }

    /// <summary>
    /// Makes this the effort box. A level that is not known, or that the current model does not offer, runs at the
    /// model's default, so the closed box then shows the 默认 row (its gauge alone while labels are collapsed) and
    /// not "未知". Nothing is selected by this: choosing 默认 in the list is still a real choice.
    /// </summary>
    internal void ShowDefaultEffort()
    {
        _effortBox = true;
        PlaceholderText = OpenCodeModelPresentation.VariantLabel(null); // What the stock template shows by itself.
        _unselected = DefaultEffort;
        UpdateSelectionVisual(force: true);
    }

    private void UpdateSelectionVisual(bool force = false)
    {
        if (_selectionPresenter is null) return;
        var choice = (SelectedItem as ComboBoxItem)?.Tag as Choice ?? _unselected;
        if (!force && ReferenceEquals(choice, _selectionVisualChoice) && _selectionVisualExpanded == _labelExpanded) return;
        _selectionVisualChoice = choice;
        _selectionVisualExpanded = _labelExpanded;
        // Only the closed selection visual changes. Popup containers always keep full labels.
        _selectionPresenter.Content = choice is null ? new TextBlock { Text = PlaceholderText }
            : !_labelExpanded && choice.CreateCompactVisual is { } compact ? compact() : choice.CreateVisual();
    }

    internal void Render(IReadOnlyList<Choice> choices, object? current, bool enabled)
    {
        _rendering = true;
        try
        {
            var identity = string.Join("\n", choices.Select(c => c.Identity));
            if (_itemsIdentity != identity)
            {
                _itemsIdentity = identity;
                Items.Clear();
                foreach (var choice in choices)
                {
                    var item = new ChoiceItem(choice) { Style = (Style)Application.Current.Resources["DefaultComboBoxItemStyle"],
                        Tag = choice };
                    AutomationProperties.SetName(item, choice.Name);
                    Items.Add(item);
                }
            }
            // The current model's own 默认 row when it has one: its gauge carries that model's levels.
            if (_effortBox) _unselected = Items.OfType<ComboBoxItem>().Select(item => item.Tag as Choice)
                .FirstOrDefault(choice => choice?.Key is OpenCodeEffortChoice { Id: null }) ?? DefaultEffort;
            _current = current;
            SelectedItem = Items.OfType<ComboBoxItem>().FirstOrDefault(c => c.Tag is Choice choice && Equals(choice.Key, current));
            UpdateSelectionVisual();
            IsEnabled = enabled;
        }
        finally { _rendering = false; }
    }

    internal static Choice Agent(OpenCodeAgentPickerRow row) => new(row.Id, OpenCodeAgentIcons.DisplayName(row.Name), () =>
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(AgentGlyph(row));
        panel.Children.Add(new TextBlock { Text = OpenCodeAgentIcons.DisplayName(row.Name), TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(panel, OpenCodeAgentIcons.DisplayName(row.Name));
        return panel;
    }, row.Id + "\t" + row.Name + "\t" + row.Color, () => AgentGlyph(row));

    private static FontIcon AgentGlyph(OpenCodeAgentPickerRow row)
    {
        var glyph = OpenCodeAgentIconTheme.Create(row.Id, row.Color, 16);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        return glyph;
    }

    internal static Choice Model(OpenCodeModelInfo model) => new(new OpenCodeModelChoiceKey(model.ProviderId!, model.Id!, null), model.Name!,
        () => OpenCodeModelLogo.Label(model.Id, model.Name!), model.ProviderId + "\t" + model.Id + "\t" + model.Name);

    internal static IReadOnlyList<Choice> Agents(IEnumerable<OpenCodeAgentPickerRow> rows) => rows.Where(r => r.Selectable).Select(Agent).ToArray();
    internal static IReadOnlyList<Choice> Models(IEnumerable<OpenCodeModelInfo> models) => models.Where(m => m.Enabled != false)
        .OrderBy(m => m.ProviderId, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).Select(Model).ToArray();
    private static OpenCodeComposerEffortGauge EffortGauge(string? id, IReadOnlyList<OpenCodeEffortTick>? ticks)
    {
        var gauge = new OpenCodeComposerEffortGauge { VerticalAlignment = VerticalAlignment.Center };
        gauge.Render(ticks ?? OpenCodeComposerEffort.SemanticTicks(id));
        return gauge;
    }
    private static TextBlock PersistentTitle(string label) => new()
    {
        Text = label, Style = OpenCodeToolTheme.Text("AccentTextFillColorPrimaryBrush"), FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
    };

    private static Grid PersistentRow(FrameworkElement gauge, FrameworkElement text)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(gauge);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    internal static Choice Effort(string? id, string? label = null, IReadOnlyList<OpenCodeEffortTick>? ticks = null)
    {
        var key = new OpenCodeEffortChoice(id);
        var name = label ?? OpenCodeModelPresentation.VariantLabel(id);
        var identity = "effort:" + (id ?? "<null>") + "\t" + label;
        if (OpenCodeComposerEffort.IsPersistent(id))
            return new(key, name, () => PersistentRow(EffortGauge(id, null), PersistentTitle(name)), identity,
                () => EffortGauge(id, null), () => new PersistentEffortPopup(name));

        return new(key, name, () =>
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            panel.Children.Add(EffortGauge(id, ticks));
            panel.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }, identity + "\t" + string.Join("|", ticks?.Select(tick => tick.Id + ":" + tick.Angle + ":" + tick.Selected) ?? Array.Empty<string>()),
            () => EffortGauge(id, ticks));
    }

    internal static IReadOnlyList<Choice> Efforts(OpenCodeModelInfo? model) => model is null ? Array.Empty<Choice>()
        : new string?[] { null }.Concat((model.Variants ?? new()).Select(v => v.Id).Where(id => id is not null)).Distinct()
            .OrderBy(OpenCodeComposerEffort.IsPersistent)
            .Select(id => Effort(id, ticks: OpenCodeComposerEffort.Ticks(model, id))).ToArray();
}
