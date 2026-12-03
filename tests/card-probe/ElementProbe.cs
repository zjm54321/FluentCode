// SPDX-License-Identifier: GPL-3.0-or-later
// The card probe's element mode: the product's own controls instead of a native card, in the same hidden window, with
// the same conditions, capture and evidence test (CardProbe.cs; nothing of those is repeated here). It answers "where
// is every part of this surface, and what does it look like" for a build of the product, so that two builds can be
// compared part by part. tests/card-probe/element-probe.ps1 starts it; not part of tests/run-suite.py.
//
// What is hosted is the product's real view, built by its own constructor through reflection, never a copy of it:
//   terminal  OpenCodePersistentPtyOverlay holding an OpenCodePersistentPtyView that shows a "live" terminal and the
//             side list (OpenCodeTerminalSwitcher) of an OpenCodePersistentPtyInventoryView fed with four terminals.
//             No terminal exists: the view's renderer creates its native child window only when a session is attached,
//             and none is, so the terminal area is the empty well.
//   browser   OpenCodeBrowserOverlay with no page bound: the toolbar as the constructor builds it, every command
//             enabled, the address field empty. No WebView2 is created.
//   tile      the >_ quick-access tile of the same inventory (its running dot), alone on the page background.
//   revertbar OpenCodeRevertBar, the bar under the transcript while a revert is staged, alone on the page background at
//             the width of the conversation column (w). It draws what the product's own
//             OpenCodeRevertBarPresentation.Describe says about a stage parsed by the product's own
//             SessionControlJson.Revert: files=3 (one put back, one changed back with a long path, one removed), 120,
//             0 (a snapshot that changed no file) or nosnapshot; messages=N withdrawn; running=1 (恢复 refused);
//             open=1 opens the file list the way its link does. Scenes: tests/card-probe/revert-bar.elements.
//   dots      NOT a view of the product: an experiment of this probe. The same 6- and 8-DIP dot built six ways (see Dots),
//             to learn which construction changes the pixels of a rounded dot.
// What is not the product's: the size given to the card (w, h below), the page around it, and the states: a pointer
// state is set with VisualStateManager.GoToState (no pointer is moved), and where the product also changes a row when
// the pointer enters it (the side list shows × instead of the status dot), the row's own flag and paint method are
// used, as its PointerEntered handler does. Keyboard focus is never moved, so focus rectangles are not covered.
//
// The job file (*.elements, one scene per line):  name surface=terminal|browser|tile|revertbar|dots [w=760] [h=320]
//   [list=0|1] [over=target] [press=target] [inside=target] [disable=target,target]
//   revertbar only: [messages=3] [files=3|120|0|nosnapshot] [open=1] [running=1]
// over, press: the control's visual state PointerOver or Pressed, plus what "inside" does. inside: only what the product
// itself keeps when the pointer enters (see PointerInside), for a control whose pointer state cannot be set from outside.
// target: an AutomationId, glyph:E72C (the command whose icon is that glyph) or name:text (the accessible name starts
// with text). Per scene: one DATA line (every element of the surface with its box in DIP relative to the surface's
// frame, and what Describe of CardProbe.cs flags) and one picture, named and judged as the card pictures are.
using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace CardProbe;

internal static class ElementProbe
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const string Ui = "FluentCode.Pages.OpenCode.";

    /// <summary>Hosts every scene of <paramref name="job"/> in the probe's page and ends the process.</summary>
    internal static async Task Run(string job, FrameworkElement page, Panel host, string suffix, Func<Task>? blank, Func<Task> settle, Func<string, Task<object>> capture,
        Action<DependencyObject, FrameworkElement, List<object>, List<string>, Control?, Rect?> describe, Action<string> log)
    {
        foreach (var line in File.ReadAllLines(job).Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#'))
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var options = words.Skip(1).Select(word => word.Split('=', 2)).Where(pair => pair.Length == 2).ToDictionary(pair => pair[0], pair => pair[1]);
            string Option(string key, string fallback) => options.TryGetValue(key, out var value) ? value : fallback;
            log("SCENE " + line); // A process that ends here leaves the scene that ended it.
            ProbeApp.Faults.Clear();
            host.Children.Clear();
            if (blank is not null) await blank();
            var surface = Option("surface", "");
            double width = double.Parse(Option("w", "760")), height = double.Parse(Option("h", "320"));
            var bar = surface == "tabbar" ? TabBarProbe.Build(width, Option) : null; // The tab bar: TabBarProbe.cs.
            var (root, frame) = surface switch
            {
                "tabbar" => (bar!.Root, bar.Frame),
                "terminal" => Terminal(width, height, Option("list", "")),
                "browser" => Browser(width, height),
                "tile" => Tile(),
                "revertbar" => RevertBar(width, int.Parse(Option("messages", "3")), Option("files", "3"), Option("open", "0") == "1", Option("running", "0") == "1"),
                "dots" => Dots(),
                _ => throw new ArgumentException("unknown surface in: " + line),
            };
            host.Children.Add(root);
            await settle();
            if (bar is not null) await bar.Arrange(settle);
            var applied = new List<string>();
            foreach (var target in Option("disable", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Find(root, target) is { } control) { control.IsEnabled = false; applied.Add("disabled " + Label(control)); }
                else applied.Add("NOT FOUND " + target);
            foreach (var (key, state) in new[] { ("over", "PointerOver"), ("press", "Pressed") })
                if (Option(key, "") is { Length: > 0 } target)
                {
                    if (Find(root, target) is not { } control) { applied.Add("NOT FOUND " + target); continue; }
                    // A stock list item has no states in XAML (its presenter draws them in code) and answers False: such a
                    // state can only come from a real pointer, so no picture of it is taken as one (see "inside").
                    applied.Add($"{state} {Label(control)}: GoToState={VisualStateManager.GoToState(control, state, false)}{PointerInside(control)}");
                }
            // The part of a pointer's entry that the product keeps itself, without the control's pointer state.
            if (Option("inside", "") is { Length: > 0 } entered)
                applied.Add(Find(root, entered) is { } control ? "pointer inside " + Label(control) + PointerInside(control) : "NOT FOUND " + entered);
            if (applied.Count > 0) await settle();
            var nodes = new List<object>(); var parts = new List<object>(); var trimmed = new List<string>();
            if (bar is null || Option("dump", "0") == "1") Dump(root, frame, 0, nodes); // A bar of forty tabs is thousands of elements: its own numbers are under "bar".
            describe(root, frame, parts, trimmed, null, null);
            var picture = await capture(words[0] + "-" + suffix);
            log("DATA " + JsonSerializer.Serialize(new
            {
                scene = words[0], surface, line, applied, size = new[] { width, height },
                frame = frame.GetType().Name + "@" + string.Join(",", Box(frame, page)), picture, faults = ProbeApp.Faults.ToArray(), trimmed, flags = parts, bar = bar?.Measure(), nodes,
            }));
        }
        host.Children.Clear();
        ProbeWindow.Fail("DONE", 0); // Hides the window and ends the process, as after the last card.
    }

    // ---- the surfaces -----------------------------------------------------------------------------------------------

    /// <summary>Four terminals as the server reports them; the second is the one shown in the card.</summary>
    private static object Inventory()
    {
        const string rows = """
            [{"id":"pty_1","title":"build","command":"bash","args":[],"cwd":"/home/dev/app","status":"running","pid":101,"exitCode":null,"sessionID":"ses_probe","foregroundProcess":null,"size":{"cols":120,"rows":30},"output":{"head":0,"tail":0},"userTitle":"build"},
             {"id":"pty_2","title":"server","command":"bash","args":[],"cwd":"/home/dev/app","status":"running","pid":102,"exitCode":null,"sessionID":"ses_probe","foregroundProcess":null,"size":{"cols":120,"rows":30},"output":{"head":0,"tail":0},"userTitle":"server"},
             {"id":"pty_3","title":"tests","command":"bash","args":[],"cwd":"/home/dev/app","status":"exited","pid":103,"exitCode":0,"sessionID":"ses_probe","foregroundProcess":null,"size":{"cols":120,"rows":30},"output":{"head":0,"tail":0},"userTitle":"tests"},
             {"id":"pty_4","title":"deploy","command":"bash","args":[],"cwd":"/home/dev/app","status":"exited","pid":104,"exitCode":1,"sessionID":"ses_probe","foregroundProcess":null,"size":{"cols":120,"rows":30},"output":{"head":0,"tail":0},"userTitle":"deploy"}]
            """;
        var info = ProbeApp.Product.GetType("FluentCode.Services.OpenCode.PersistentPtyInfo", true)!;
        var inventory = Create("OpenCodePersistentPtyInventoryView");
        Listen(inventory);
        Call(inventory, "Render",
            Record("OpenCodePersistentPtyInventoryContext", ("ViewId", Guid.NewGuid()), ("Generation", 1L), ("SessionId", "ses_probe")),
            Record("OpenCodePersistentPtyInventoryState", ("Phase", "Ready"), ("Rows", JsonSerializer.Deserialize(rows, typeof(ImmutableArray<>).MakeGenericType(info)))));
        Call(inventory, "SetOpen", "pty_2");
        return inventory;
    }

    private static (FrameworkElement Root, FrameworkElement Frame) Terminal(double width, double height, string list)
    {
        var viewType = Kind("OpenCodePersistentPtyView");
        // The list's expansion is remembered for the app session in a static; each scene states it (empty = not chosen yet).
        viewType.GetField("ListExpanded", Any)!.SetValue(null, list.Length == 0 ? null : list == "1");
        var view = (FrameworkElement)Create("OpenCodePersistentPtyView");
        Listen(view); // The page listens to every request of the view; a command without a listener is disabled.
        Call(view, "SetSwitcher", Activator.CreateInstance(Kind("OpenCodeTerminalSwitcher"), Any, null, [Inventory()], null)!);
        Call(view, "Render", Record("OpenCodePersistentPtyPresentation",
            ("Context", Record("OpenCodePersistentPtyViewContext", ("ViewId", Guid.NewGuid()), ("Generation", 1L), ("SessionId", "ses_probe"), ("PtyId", "pty_2"))),
            ("Title", "server"), ("Directory", "/home/dev/app"), ("Phase", "Live"), ("Role", "Controller"), ("CanTakeControl", true), ("InputAuthorized", true)));
        var overlay = (FrameworkElement)Create("OpenCodePersistentPtyOverlay");
        overlay.GetType().GetProperty("Content", Any)!.SetValue(overlay, view);
        Call(overlay, "SetSurfaceSize", width, height);
        return (new Grid { Width = width + 48, Height = height + 48, Children = { overlay } }, view);
    }

    private static (FrameworkElement Root, FrameworkElement Frame) Browser(double width, double height)
    {
        var overlay = (FrameworkElement)Activator.CreateInstance(Kind("OpenCodeBrowserOverlay"), Any, null, [new Grid()], null)!;
        Call(overlay, "SetSurfaceSize", width, height);
        return (new Grid { Width = width + 48, Height = height + 48, Children = { overlay } }, (FrameworkElement)overlay.GetType().GetField("_toolbar", Any)!.GetValue(overlay)!);
    }

    private static (FrameworkElement Root, FrameworkElement Frame) Tile()
    {
        var inventory = Inventory();
        var tile = (FrameworkElement)inventory.GetType().GetProperty("Button", Any)!.GetValue(inventory)!;
        return (new Border { Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Left, Child = tile }, tile);
    }

    /// <summary>
    /// The staged-revert bar as the page hosts it: the product's control, its model and its parser; only the stage's
    /// JSON (what a server would answer to revert/stage) and the column width are the probe's.
    /// </summary>
    private static (FrameworkElement Root, FrameworkElement Frame) RevertBar(double width, int messages, string files, bool open, bool running)
    {
        (string File, string Status, int Additions, int Deletions)[] rows = files switch
        {
            "3" =>
            [
                ("README.md", "added", 12, 0),
                ("src/FluentCode/Pages/OpenCode/a-folder-with-a-long-name-for-the-probe/another-long-folder-name/and-one-more-level/OpenCodeConversationViewWithALongFileName.cs", "modified", 42, 17),
                ("docs/draft-notes.md", "deleted", 0, 128),
            ],
            "120" => Enumerable.Range(1, 120).Select(index => ($"src/module{index % 7}/File{index:000}.cs", index % 9 == 0 ? "added" : index % 5 == 0 ? "deleted" : "modified", index * 3 % 97, index * 7 % 41)).ToArray(),
            _ => [],
        };
        var json = files == "nosnapshot" ? """{"messageID":"msg_probe"}""" : JsonSerializer.Serialize(new
        {
            messageID = "msg_probe", snapshot = "snapshot",
            files = rows.Select(row => new { file = row.File, patch = "", additions = row.Additions, deletions = row.Deletions, status = row.Status }),
        });
        using var document = JsonDocument.Parse(json);
        var stage = ProbeApp.Product.GetType("FluentCode.Services.OpenCode.SessionControlJson", true)!.GetMethod("Revert", Any)!.Invoke(null, [document.RootElement]);
        var model = Kind("OpenCodeRevertBarPresentation").GetMethod("Describe", Any)!.Invoke(null, [messages, stage, running]);
        var bar = (FrameworkElement)Create("OpenCodeRevertBar");
        Listen(bar);
        Call(bar, "Update", model);
        if (open) Call(bar, "SetFilesExpanded", true); // What a click on the file count does.
        return (new Grid { Width = width, HorizontalAlignment = HorizontalAlignment.Left, Children = { bar } }, bar);
    }

    /// <summary>
    /// An experiment, not a product view: one dot per construction, the same size, radius (half the size, as a local
    /// value) and fill, each at a whole-pixel position at every scale from 100 % to 200 %. Border = the dot the product
    /// drew by hand; Grid = the element the stock InfoBadge template is made of, bare; GridChild = that Grid with one
    /// collapsed child, as in the stock template (which has two); BorderChild = a Border with a collapsed child; Badge =
    /// a stock InfoBadge with the radius pinned, as the product builds its dots; BadgeAuto = one with the stock radius.
    /// </summary>
    private static (FrameworkElement Root, FrameworkElement Frame) Dots()
    {
        var canvas = new Canvas { Width = 520, Height = 60 };
        var index = 0;
        foreach (var size in new[] { 6d, 8d })
        {
            SolidColorBrush Fill() => new(Windows.UI.Color.FromArgb(255, 0x0F, 0x7B, 0x0F));
            var radius = new CornerRadius(size / 2);
            foreach (var dot in new FrameworkElement[]
            {
                new Border { Name = "Border" + size, CornerRadius = radius, Background = Fill() },
                new Grid { Name = "Grid" + size, CornerRadius = radius, Background = Fill() },
                new Grid { Name = "GridChild" + size, CornerRadius = radius, Background = Fill(), Children = { new TextBlock { Visibility = Visibility.Collapsed } } },
                new Border { Name = "BorderChild" + size, CornerRadius = radius, Background = Fill(), Child = new TextBlock { Visibility = Visibility.Collapsed } },
                new InfoBadge { Name = "Badge" + size, CornerRadius = radius, Background = Fill() },
                new InfoBadge { Name = "BadgeAuto" + size, Background = Fill() },
            })
            {
                dot.Width = dot.Height = size;
                Canvas.SetLeft(dot, 20 + 40 * index++); Canvas.SetTop(dot, 20);
                canvas.Children.Add(dot);
            }
        }
        return (new Border { Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Left, Child = canvas }, canvas);
    }

    // ---- the product, by reflection ---------------------------------------------------------------------------------

    private static Type Kind(string name) => ProbeApp.Product.GetType(Ui + name, true)!;
    private static object Create(string name) => Activator.CreateInstance(Kind(name), true)!;

    private static object? Call(object target, string name, params object?[] arguments)
        => target.GetType().GetMethods(Any).First(method => method.Name == name && method.GetParameters().Length == arguments.Length).Invoke(target, arguments);

    /// <summary>A record of the product through its primary constructor: named values, a constant's name for an enum, the default for the rest.</summary>
    private static object Record(string name, params (string Name, object? Value)[] values)
    {
        var constructor = Kind(name).GetConstructors(Any).OrderByDescending(candidate => candidate.GetParameters().Length).First();
        return constructor.Invoke(constructor.GetParameters().Select(parameter =>
        {
            var given = values.FirstOrDefault(value => value.Name == parameter.Name);
            if (given.Name is null) return parameter.HasDefaultValue ? parameter.DefaultValue : parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;
            return parameter.ParameterType.IsEnum && given.Value is string constant ? Enum.Parse(parameter.ParameterType, constant) : given.Value;
        }).ToArray());
    }

    /// <summary>A listener that does nothing on every event the view declares itself, as the page has one on each.</summary>
    private static void Listen(object view)
    {
        foreach (var source in view.GetType().GetEvents(Any | BindingFlags.DeclaredOnly))
        {
            var invoke = source.EventHandlerType!.GetMethod("Invoke")!;
            var parameters = invoke.GetParameters().Select(parameter => Expression.Parameter(parameter.ParameterType)).ToArray();
            source.GetAddMethod(true)!.Invoke(view, [Expression.Lambda(source.EventHandlerType, Expression.Default(invoke.ReturnType), parameters).Compile()]);
        }
    }

    // ---- states -----------------------------------------------------------------------------------------------------

    private static string Label(FrameworkElement element)
        => element.GetType().Name + "[" + (AutomationProperties.GetAutomationId(element) is { Length: > 0 } id ? id : AutomationProperties.GetName(element)) + "]";

    private static Control? Find(DependencyObject root, string target)
    {
        if (root is Control { Visibility: Visibility.Visible } control)
        {
            if (target.StartsWith("glyph:", StringComparison.Ordinal))
            {
                var glyph = ((char)Convert.ToInt32(target[6..], 16)).ToString();
                if (control is ButtonBase && Descendants(control).OfType<FontIcon>().Any(icon => icon.Glyph == glyph)) return control;
            }
            else if (target.StartsWith("name:", StringComparison.Ordinal)) { if (AutomationProperties.GetName(control).StartsWith(target[5..], StringComparison.Ordinal)) return control; }
            else if (AutomationProperties.GetAutomationId(control) == target) return control;
        }
        if (root is UIElement { Visibility: Visibility.Collapsed }) return null;
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(root); index < count; index++)
            if (Find(VisualTreeHelper.GetChild(root, index), target) is { } found) return found;
        return null;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(root); index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }

    /// <summary>
    /// What the product itself does when the pointer enters: an object of the product on the way up from the control
    /// (or the Tag of one) that keeps a flag "_hover" and a method "Paint" gets the flag set and paints, as its
    /// PointerEntered handler does. Nothing else of the product keeps pointer state outside the visual states.
    /// </summary>
    private static string PointerInside(DependencyObject control)
    {
        for (var node = control; node is not null; node = VisualTreeHelper.GetParent(node))
            foreach (var owner in new[] { node, (node as FrameworkElement)?.Tag })
                if (owner?.GetType() is { } type && type.Assembly == ProbeApp.Product && type.GetField("_hover", Any) is { } flag && type.GetMethod("Paint", Any, Type.EmptyTypes) is { } paint)
                {
                    flag.SetValue(owner, true); paint.Invoke(owner, null);
                    return ", " + type.Name + "._hover set and Paint called";
                }
        return "";
    }

    // ---- the numbers ------------------------------------------------------------------------------------------------

    private static double[] Box(FrameworkElement element, UIElement frame)
    {
        var box = element.TransformToVisual(frame).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return [Math.Round(box.X, 3), Math.Round(box.Y, 3), Math.Round(box.Width, 3), Math.Round(box.Height, 3)];
    }

    private static string? Colour(Brush? brush)
        => brush is SolidColorBrush solid ? $"#{(byte)Math.Round(solid.Color.A * solid.Opacity):X2}{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}" : brush?.GetType().Name;

    /// <summary>
    /// Every element under <paramref name="node"/>, in tree order: d depth, t type, n name, id AutomationId, b box in DIP
    /// relative to <paramref name="frame"/>, and only where they say something: hidden (collapsed: listed, not entered),
    /// o opacity, fill (background or shape fill), fg (text or icon colour), r corner radius, edge (border thickness and
    /// colour), text, glyph and its font size, off (disabled), sel (selected item), overflow (moved behind "…"), brushes
    /// (a stock list item's fills per pointer state).
    /// </summary>
    private static void Dump(DependencyObject node, UIElement frame, int depth, List<object> nodes)
    {
        if (node is FrameworkElement element)
        {
            var entry = new Dictionary<string, object?> { ["d"] = depth, ["t"] = element.GetType().Name };
            if (element.Name is { Length: > 0 } name) entry["n"] = name;
            if (AutomationProperties.GetAutomationId(element) is { Length: > 0 } id) entry["id"] = id;
            nodes.Add(entry);
            if (element.Visibility == Visibility.Collapsed) { entry["hidden"] = 1; return; }
            entry["b"] = Box(element, frame);
            if (element.Opacity != 1) entry["o"] = Math.Round(element.Opacity, 3);
            var fill = element switch { Panel panel => panel.Background, Border border => border.Background, Control control => control.Background, Shape shape => shape.Fill, ContentPresenter presenter => presenter.Background, _ => null };
            if (Colour(fill) is { } colour) entry["fill"] = colour;
            var ink = element switch { TextBlock text => text.Foreground, IconElement icon => icon.Foreground, _ => null };
            if (Colour(ink) is { } inkColour) entry["fg"] = inkColour;
            var radius = element switch { Border border => border.CornerRadius, Grid grid => grid.CornerRadius, Control control => control.CornerRadius, ContentPresenter presenter => presenter.CornerRadius, _ => default };
            if (radius != default) entry["r"] = radius.TopLeft == radius.BottomRight && radius.TopRight == radius.BottomLeft && radius.TopLeft == radius.TopRight ? radius.TopLeft : radius.ToString();
            if (element is Rectangle { RadiusX: > 0 } rectangle) entry["r"] = rectangle.RadiusX;
            var (edge, edgeBrush) = element switch { Border border => (border.BorderThickness, border.BorderBrush), Control control => (control.BorderThickness, control.BorderBrush), _ => (default(Thickness), (Brush?)null) };
            if (edge != default) entry["edge"] = edge + " " + Colour(edgeBrush);
            if (element is TextBlock { Text.Length: > 0 } block) entry["text"] = block.Text.Length > 24 ? block.Text[..24] : block.Text;
            if (element is FontIcon { Glyph.Length: > 0 } font) { entry["glyph"] = ((int)font.Glyph[0]).ToString("X4"); entry["fs"] = font.FontSize; }
            if (element is Control { IsEnabled: false }) entry["off"] = 1;
            if (element is ListViewItem { IsSelected: true }) entry["sel"] = 1;
            // What the stock list item will fill its plate with in each pointer state: drawn in code, so read here.
            if (element is ListViewItemPresenter chrome)
                entry["brushes"] = new Dictionary<string, string?>
                {
                    ["PointerOver"] = Colour(chrome.PointerOverBackground), ["Pressed"] = Colour(chrome.PressedBackground), ["Selected"] = Colour(chrome.SelectedBackground),
                    ["SelectedPointerOver"] = Colour(chrome.SelectedPointerOverBackground), ["SelectedPressed"] = Colour(chrome.SelectedPressedBackground), ["Indicator"] = Colour(chrome.SelectionIndicatorBrush),
                };
            if (element is AppBarButton { IsInOverflow: true } or AppBarSeparator { IsInOverflow: true }) entry["overflow"] = 1;
        }
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(node); index < count; index++) Dump(VisualTreeHelper.GetChild(node, index), frame, depth + 1, nodes);
    }
}
