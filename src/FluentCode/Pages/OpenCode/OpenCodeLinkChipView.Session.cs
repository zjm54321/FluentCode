using System;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FluentCode.Pages.OpenCode;

internal static partial class OpenCodeLinkChipView
{
    /// <summary>
    /// The chip of a session a message names, by its id or by an opencode://session/… link. One family with the link
    /// chip beside it: the box, corner, line height and baseline are CreateTranscriptChip's, number for number. It
    /// shows the session's title, or the short id until the title is known, or <paramref name="words"/> when a Markdown
    /// link gave it its own. A click opens the session in this window; nothing of it reaches a browser.
    /// </summary>
    internal static Button CreateSessionChip(string sessionId, OpenCodeSessionLinkHost host, bool dark, string? words = null)
    {
        var hc = HighContrast;
        var look = new ChipLook { Dark = dark };
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Full };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, -1, 0, -1) };
        // The glyph has no colour of its own: it takes the label's, in either theme and under the pointer.
        var icon = new Viewbox { Child = new FontIcon { Glyph = OpenCodeSessionLinkHost.Glyph, FontSize = 14, Width = 14, Height = 14 }, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(icon);
        content.Children.Add(label);
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(4, 0, 6, 0),
            MinHeight = 0, MinWidth = 0,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            UseSystemFocusVisuals = true,
        };
        void Paint(bool forDark)
        {
            if (hc) return;
            var (fill, stroke, _) = Colors(forDark);
            button.Background = new SolidColorBrush(fill);
            button.BorderBrush = new SolidColorBrush(stroke);
        }
        if (!hc)
        {
            Paint(dark);
            foreach (var theme in new[] { false, true })
            {
                var (_, stroke, hover) = Colors(theme);
                button.Resources.ThemeDictionaries[theme ? "Dark" : "Light"] = new ResourceDictionary
                {
                    ["ButtonBackgroundPointerOver"] = new SolidColorBrush(hover), ["ButtonBackgroundPressed"] = new SolidColorBrush(hover),
                    ["ButtonBorderBrushPointerOver"] = new SolidColorBrush(stroke), ["ButtonBorderBrushPressed"] = new SolidColorBrush(stroke),
                };
            }
        }
        else
        {
            button.Background = ThemeBrush("SystemColorWindowColorBrush", Windows.UI.Color.FromArgb(255, 0, 0, 0));
            button.BorderBrush = ThemeBrush("SystemColorWindowTextColorBrush", Windows.UI.Color.FromArgb(255, 255, 255, 255));
        }
        // Called again when the server has answered: the title takes the short id's place where the chip stands.
        void Show()
        {
            var (title, missing) = host.Info(sessionId);
            var titled = words is not null || !string.IsNullOrWhiteSpace(title);
            label.Text = OpenCodeLinkChipParser.Ellipsize(words ?? OpenCodeSessionLinkHost.Label(sessionId, title));
            // A session this server does not have is quieter; in high contrast the tooltip alone says so.
            content.Opacity = missing && !hc ? 0.6 : 1;
            AutomationProperties.SetName(button, (titled ? "会话：" : "会话 ") + label.Text);
            AutomationProperties.SetHelpText(button, missing ? OpenCodeSessionLinkHost.MissingText : sessionId);
            ToolTipService.SetToolTip(button, missing ? OpenCodeSessionLinkHost.MissingText
                : string.IsNullOrWhiteSpace(title) ? sessionId : title.Trim() + "\n" + sessionId);
        }
        AutomationProperties.SetAutomationId(button, "OpenCodeSessionChip");
        button.Click += (_, _) => host.Open(sessionId);
        var menu = new MenuFlyout();
        menu.Items.Add(Item("打开会话", "\uE8A7", () => host.Open(sessionId)));
        menu.Items.Add(Item("复制会话链接", "\uE71B", () => Copy(OpenCodeSessionLink.Write(sessionId) ?? sessionId)));
        menu.Items.Add(Item("复制会话 ID", "\uE8C8", () => Copy(sessionId)));
        button.ContextFlyout = menu;
        AlignInline(button, label, icon);
        FollowTheme(button, look, Paint);
        // Asked when the chip comes on screen, never before: the conversation keeps only the rows near the viewport.
        // The host holds this delegate weakly; the handler below keeps it alive as long as the chip.
        // By then the page may have learned the title by itself (its list arrived after this message was drawn).
        Action show = Show;
        button.Loaded += (_, _) => { show(); host.Ask(sessionId, show); };
        Show();
        return button;
    }
}
