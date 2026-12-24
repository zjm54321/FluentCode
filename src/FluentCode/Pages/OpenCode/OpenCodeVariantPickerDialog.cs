using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

// The ListView's native selection pill is the only selection chrome. The page still rechecks the exact basis.
internal static class OpenCodeVariantPickerDialog
{
    internal static async Task<OpenCodeModelPickerResult> ShowAsync(XamlRoot owner, OpenCodeModelPickerPresentation presentation,
        FrameworkElement? anchor = null)
    {
        var cancelled = new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Cancelled, null, null);
        anchor = OpenCodePickerFlyout.Anchor(owner, anchor, "OpenCodeSidebarVariant");
        var row = OpenCodeModelPresentation.CurrentRow(presentation);
        if (row is null || anchor is null) return cancelled;
        var state = new OpenCodeModelPickerState(presentation);
        state.SelectModel(row.ProviderId, row.ModelId);
        var original = presentation.Current switch { OpenCodeModelCurrent.Explicit e when e.Key.Variant != "default" => e.Key.Variant, _ => null };
        state.SelectVariant(original);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true,
            Width = row.Variants.Any(OpenCodeComposerEffort.IsPersistent) ? System.Math.Clamp(owner.Size.Width - 24, 168, 300) : 168,
            MaxHeight = System.Math.Max(32, owner.Size.Height - 80) };
        AutomationProperties.SetAutomationId(list, "OpenCodeStrengthPickerOptions");
        AutomationProperties.SetName(list, "推理强度");
        list.Items.Add(new ListViewItem { Content = OpenCodeModelPresentation.VariantLabel(null, row.DefaultVariant, row.Variants), Tag = null, MinHeight = 34 });
        foreach (var variant in row.Variants.OrderBy(OpenCodeComposerEffort.IsPersistent))
        {
            var name = OpenCodeModelPresentation.VariantLabel(variant);
            var item = new ListViewItem { Content = name, Tag = variant, MinHeight = 34 };
            if (OpenCodeComposerEffort.IsPersistent(variant))
            {
                const string caption = "24 小时滚动自检，直至任务验证完成 · 仅主会话";
                item.Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = name, FontWeight = FontWeights.SemiBold,
                            Style = OpenCodeToolTheme.Text("AccentTextFillColorPrimaryBrush") },
                        new TextBlock { Text = caption, FontSize = 11, TextWrapping = TextWrapping.Wrap,
                            Style = OpenCodeToolTheme.Text("TextFillColorSecondaryBrush") },
                    },
                };
                item.MinHeight = 44;
                AutomationProperties.SetName(item, name + " · " + caption);
            }
            list.Items.Add(item);
        }
        list.SelectedIndex = original is null ? 0 : -1;
        for (var i = 1; i < list.Items.Count; i++)
            if (list.Items[i] is ListViewItem { Tag: string id } && id == original) list.SelectedIndex = i;
        try
        {
            return await OpenCodePickerFlyout.ShowAsync(anchor, list, cancelled, choose =>
                list.ItemClick += (_, e) =>
                {
                    if (OpenCodeNativeListChoice.ResolveItem(list, e.ClickedItem) is not { } item || !state.SelectVariant(item.Tag as string)) return;
                    choose(state.TryFreezeConfirmation() ?? cancelled);
                }, () => list.Focus(FocusState.Programmatic));
        }
        finally { state.Close(); }
    }
}
