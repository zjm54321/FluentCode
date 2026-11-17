// SPDX-License-Identifier: GPL-3.0-or-later
// A picture of a native card as the product draws it, taken without showing anything to the person at the desk.
//
// What is the product's: the assembly (FluentCode.dll of a Debug build), every control library and the compiled
// resource dictionaries. The probe runs inside a copy of the product's publish folder, loads the product's App.xaml
// onto its own application object and hosts the card in the product's OpenCodeNativeUiPartView (parser, runtime,
// renderer). Everything of the product is reached by reflection: its types are internal, and nothing of its start-up
// (App, main window, services, server, tray) is created.
// What is not the product's: the page around the card. The card sits alone on a plain background at the transcript's
// card width, with the default font and settings.
//
// The conditions the owner set for a hidden test window, and where each is kept:
//   - outside every monitor            ShowSilently places it; Violation checks it before and after showing
//   - never activated, never foreground ShowWindow(SW_SHOWNOACTIVATE) only; WS_EX_NOACTIVATE; a 200 ms guard hides the
//                                       window and ends the process if it ever is active or the foreground window
//   - never topmost, not in the taskbar or Alt+Tab   WS_EX_TOOLWINDOW, no WS_EX_APPWINDOW, no WS_EX_TOPMOST
//   - no keyboard, mouse or clipboard   this file calls no input, focus or clipboard API (it reads the time of the
//                                       last input, GetLastInputInfo, and sends none)
//   - ends by itself                    a timer ends the process after 50 seconds (card-probe.ps1 ends the tree at 60)
// The picture, at the scale of the monitor (no --scale): PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT) of a XAML
// Window, which is what the desktop compositor draws; a card taller than the window is scrolled by
// ScrollViewer.ChangeView and the pages are joined by device-pixel rows. XAML's own render of the same tree
// (RenderTargetBitmap) is compared with it and the agreement is logged.
// When such a picture is evidence: while the display sleeps the compositor presents no frames and PrintWindow can
// return an older one, and the list of monitors does not tell. So a picture keeps its plain name only if, when it was
// taken, the last input was more recent than the display's idle timeout (--display-timeout, seconds, from the
// launcher; 0 = the display never turns off) and the capture differs from the one taken of the empty page just
// before the card was put in. Every other picture is named ...-not-evidence.png. The display is never woken.
// The picture, at a given scale (--scale 125): the monitors cannot give it when they are off (Windows then offers one
// 1024 x 768 display at 100%), so the card is hosted in a XAML island whose bridge is told the scale; XAML lays out
// and draws as on a monitor set to it. PrintWindow does not see an island's content, so this picture is XAML's own
// render and is named name-theme-scale-not-evidence.png: use this mode for its layout numbers, not for looks.
//
// CardProbe.exe --out directory --cards list.txt [--theme light|dark] [--scale 125] [--width 808] [--error-paths]
//               [--display-timeout seconds]
// list.txt: one .oui file per line. Per card: name-theme-scale.png and one DATA line in probe-theme-scale.log (the
// numbers and the faults a picture would show; see Describe). --error-paths: see ErrorPaths.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace CardProbe;

internal static class Program
{
    internal static string[] Arguments = [];
    private static Timer? _watchdog;

    [STAThread]
    private static void Main(string[] arguments)
    {
        Native.SetErrorMode(0x0001 | 0x0002 | 0x8000); // No error dialogs.
        _watchdog = new Timer(_ => Environment.Exit(3), null, 50_000, Timeout.Infinite);
        Arguments = arguments;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            var app = new ProbeApp();
            GC.KeepAlive(app);
        });
    }

    internal static string Option(string name, string fallback)
    {
        var index = Array.IndexOf(Arguments, name);
        return index >= 0 && index + 1 < Arguments.Length ? Arguments[index + 1] : fallback;
    }
}

/// <summary>
/// The probe's own application object. It is not the product's App class, so none of the product's start-up exists
/// here; it only loads the product's App.xaml (its compiled form in the product's resources) onto itself and answers
/// XAML's questions about types with the product's own generated type table.
/// </summary>
internal sealed partial class ProbeApp : Application, IXamlMetadataProvider
{
    internal static readonly Assembly Product = Assembly.LoadFrom(System.IO.Path.Combine(AppContext.BaseDirectory, "FluentCode.dll"));
    private readonly IXamlMetadataProvider _types = (IXamlMetadataProvider)Activator.CreateInstance(
        Product.GetTypes().First(type => type.FullName!.EndsWith("_XamlTypeInfo.XamlMetaDataProvider", StringComparison.Ordinal)))!;
    private ProbeWindow? _window;
    /// <summary>The errors XAML raised while the current card was drawn.</summary>
    internal static readonly List<string> Faults = [];

    internal ProbeApp()
    {
        // The product notes an unhandled XAML error in its crash log and goes on (App.xaml.cs). The probe goes on too
        // and puts the error in the data line of the card it belongs to.
        UnhandledException += (_, e) => { e.Handled = true; Faults.Add(string.Join(' ', e.Exception.Message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))); };
        LoadComponent(this, new Uri("ms-appx:///App.xaml"), Microsoft.UI.Xaml.Controls.Primitives.ComponentResourceLocation.Application);
    }

    public IXamlType GetXamlType(Type type) => _types.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _types.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _types.GetXmlnsDefinitions();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var directory = Program.Option("--out", "");
        var list = Program.Option("--cards", "");
        if (directory.Length == 0 || !File.Exists(list)) { Environment.Exit(64); return; }
        Directory.CreateDirectory(directory);
        var dark = Program.Option("--theme", "light") == "dark";
        _window = new ProbeWindow(directory, dark ? "dark" : "light", File.ReadAllLines(list).Where(line => line.Trim().Length > 0).ToArray(), dark,
            double.TryParse(Program.Option("--width", "808"), out var width) ? Math.Clamp(width, 200, 960) : 808);
        _window.ShowSilently();
    }
}

/// <summary>The hidden window: a XAML Window at the monitor's scale, or a bare window with a XAML island at a given scale.</summary>
internal sealed class ProbeWindow
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const double Margin = 20, ViewportHeight = 1000;
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static string _logPath = "";
    private static nint _hwnd;
    private readonly Microsoft.UI.Windowing.AppWindow _window;
    private readonly Microsoft.UI.Xaml.Hosting.DesktopWindowXamlSource? _island;
    private readonly Window? _xaml;
    private readonly Border _page = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(Margin) };
    private readonly Grid _root = new();
    private readonly StackPanel _host = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly DispatcherQueueTimer _guard;
    private readonly string _out;
    private string _suffix;
    private readonly string[] _cards;
    private readonly double _width;
    /// <summary>Seconds without input after which Windows turns the display off; 0 = never, below 0 = not told.</summary>
    private readonly double _displayTimeout = double.TryParse(Program.Option("--display-timeout", ""), out var seconds) ? seconds : -1;
    /// <summary>What PrintWindow gave last for the top of the page: the empty page before a card, then that card.</summary>
    private byte[] _previous = [];

    internal ProbeWindow(string directory, string suffix, string[] cards, bool dark, double width)
    {
        _out = directory; _suffix = suffix; _cards = cards; _width = width;
        if (Program.Option("--scale", "").Length > 0) { _window = Microsoft.UI.Windowing.AppWindow.Create(); _island = new(); }
        else { _xaml = new Window(); _window = _xaml.AppWindow; }
        _window.Title = "Native card probe (not FluentCode)";
        _hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(_window.Id);
        _guard = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _guard.Interval = TimeSpan.FromMilliseconds(200);
        _guard.Tick += OnGuardTick;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _root.Background = _page.Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20) : Windows.UI.Color.FromArgb(255, 0xF3, 0xF3, 0xF3));
        // Room below the card as high as the window, so every page can be scrolled to a whole device pixel.
        _host.Width = width; _page.Child = _host; _page.Margin = new Thickness(0, 0, 0, ViewportHeight);
        _scroll.Content = _page; _root.Children.Add(_scroll);
        _root.Loaded += OnRootLoaded;
    }

    // ---- the conditions -------------------------------------------------------------------------------------------

    internal void ShowSilently()
    {
        var style = (long)Native.GetWindowLongPtr(_hwnd, Native.GwlExStyle);
        style = (style | Native.WsExNoActivate | Native.WsExToolWindow) & ~Native.WsExAppWindow & ~Native.WsExTopmost;
        Native.SetWindowLongPtr(_hwnd, Native.GwlExStyle, (nint)style);
        _window.IsShownInSwitchers = false;
        // A bare popup: no frame, so the client area is the window, and no limit on its size from the size of the
        // monitors (a framed window cannot be made larger than the desktop).
        if (_window.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) { presenter.SetBorderAndTitleBar(false, false); presenter.IsResizable = false; }
        Native.SetWindowLongPtr(_hwnd, Native.GwlStyle, unchecked((nint)0x82000000)); // WS_POPUP | WS_CLIPCHILDREN
        // 800 pixels beyond the left edge of the whole virtual screen. The scale is known only once the window is there.
        var left = Native.GetSystemMetrics(76);
        _window.MoveAndResize(new Windows.Graphics.RectInt32(left - 1000 - 800, 100, 1000, 800));
        var scale = double.TryParse(Program.Option("--scale", ""), out var percent) ? Math.Clamp(percent, 100, 300) / 100 : Native.GetDpiForWindow(_hwnd) / 96.0;
        int width = (int)Math.Round((_width + 2 * Margin) * scale), height = (int)Math.Round(ViewportHeight * scale);
        for (var pass = 0; pass < 2; pass++) _window.MoveAndResize(new Windows.Graphics.RectInt32(left - width - 800, 100, width, height));
        if (_island is null) _xaml!.Content = _root;
        else
        {
            _island.Initialize(_window.Id);
            _island.SiteBridge.OverrideScale = (float)scale;
            _island.SiteBridge.ResizePolicy = Microsoft.UI.Content.ContentSizePolicy.ResizeContentToParentWindow;
            _island.Content = _root;
            _island.SiteBridge.Show();
        }
        _suffix += "-" + Math.Round(scale * 100);
        _logPath = System.IO.Path.Combine(_out, "probe-" + _suffix + ".log");
        if (Violation(shown: false) is { } before) Fail("NOT SHOWN: " + before, 4);
        Native.ShowWindow(_hwnd, Native.SwShowNoActivate);
        _guard.Start();
        if (Violation(shown: true) is { } after) Fail("HIDDEN AGAIN: " + after, 4);
    }

    /// <summary>The first condition that does not hold, or null.</summary>
    private static string? Violation(bool shown)
    {
        var awareness = Native.SetThreadDpiAwarenessContext(-4); // In true pixels, whatever awareness this thread has.
        try
        {
            if (!Native.GetWindowRect(_hwnd, out var rect)) return "window rectangle unreadable";
            if (Native.MonitorFromRect(ref rect, 0) != 0) return $"window ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) touches a monitor";
        }
        finally { if (awareness != 0) Native.SetThreadDpiAwarenessContext(awareness); }
        var style = (long)Native.GetWindowLongPtr(_hwnd, Native.GwlExStyle);
        if ((style & Native.WsExTopmost) != 0) return "window is topmost";
        if ((style & Native.WsExNoActivate) == 0 || (style & Native.WsExToolWindow) == 0 || (style & Native.WsExAppWindow) != 0)
            return $"window style 0x{style:X} is not a non-activating tool window";
        if (Native.GetForegroundWindow() == _hwnd || Native.GetActiveWindow() == _hwnd) return "window is active or the foreground window";
        if (shown != Native.IsWindowVisible(_hwnd)) return shown ? "window did not show" : "window is visible before it was placed";
        return null;
    }

    private static void Guard(string step) { if (Violation(shown: true) is { } violation) Fail($"CONDITION BROKEN at {step}: {violation}", 4); }
    private void OnGuardTick(DispatcherQueueTimer sender, object args) => Guard("timer");

    /// <summary>Hides the window, writes the reason and ends the process.</summary>
    internal static void Fail(string message, int code = 2)
    {
        if (_hwnd != 0) Native.ShowWindow(_hwnd, Native.SwHide);
        if (_logPath.Length > 0) Log(message + "; window hidden, exiting");
        Environment.Exit(code);
    }

    private static void Log(string message) => File.AppendAllText(_logPath, $"{Clock.ElapsedMilliseconds,6} {message}\n", Encoding.UTF8);

    // ---- the cards ------------------------------------------------------------------------------------------------

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Native.GetWindowRect(_hwnd, out var rect);
            Log($"scale={_root.XamlRoot.RasterizationScale} dpi={Native.GetDpiForWindow(_hwnd)} theme={_root.RequestedTheme} width={_width} window=({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) product={ProbeApp.Product.GetName().Version} cards={_cards.Length} mode={(_island is null ? "window" : "island")} display-timeout={_displayTimeout} idle={Native.IdleSeconds():F0}");
            if (_cards is [var job] && job.EndsWith(".elements", StringComparison.OrdinalIgnoreCase)) { await ElementProbe.Run(job, _page, _host, _suffix, _island is null ? Blank : null, Settle, Capture, Describe, Log); return; } // Element mode: ElementProbe.cs.
            var viewType = ProbeApp.Product.GetType("FluentCode.Pages.OpenCode.OpenCodeNativeUiPartView", true)!;
            foreach (var path in _cards)
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(path);
                Log("CARD " + name); // A process that ends here leaves the name of the card that ended it.
                ProbeApp.Faults.Clear();
                var view = Activator.CreateInstance(viewType, true)!;
                var card = (FrameworkElement)viewType.GetProperty("Element", Any)!.GetValue(view)!;
                _host.Children.Clear();
                if (_island is null) await Blank();
                _host.Children.Add(card);
                // The final tool state the server sends for a native_ui part.
                using var state = JsonDocument.Parse(JsonSerializer.Serialize(new { status = "completed", input = new { source = File.ReadAllText(path), title = name } }));
                void Send() => viewType.GetMethod("Update", Any, [typeof(JsonElement?)])!.Invoke(view, [state.RootElement]);
                Send();
                await Report(name, view, card);
                if (Program.Arguments.Contains("--error-paths")) await ErrorPaths(name, view, card, Send);
                (view as IDisposable)?.Dispose();
            }
            _host.Children.Clear();
            Log("DONE");
            Native.ShowWindow(_hwnd, Native.SwHide);
            Environment.Exit(0);
        }
        catch (Exception error) { Fail("FAILED " + (error is TargetInvocationException { InnerException: { } inner } ? inner : error)); }
    }

    /// <summary>The data line and the picture of what the card shows now.</summary>
    private async Task Report(string name, object view, FrameworkElement card)
    {
        _scroll.ChangeView(null, 0, null, true);
        await Settle();
        var rendered = view.GetType().GetProperty("Renderer", Any)!.GetValue(view) is not null;
        var parts = new List<object>(); var trimmed = new List<string>();
        Describe(card, card, parts, trimmed);
        var picture = await Capture(name + "-" + _suffix);
        Log("DATA " + JsonSerializer.Serialize(new { card = name, rendered, size = new[] { Math.Round(card.ActualWidth, 2), Math.Round(card.ActualHeight, 2) }, picture, faults = ProbeApp.Faults.ToArray(), trimmed, parts }));
    }

    /// <summary>
    /// The other ways to the error bar. A card that failed is reported a second time, as the server does with a tool
    /// part: the bar must be the same object, or it would open and be announced again. A card that was drawn gets the
    /// two failures of the renderer itself, a repaint and a theme change that fail (NativeUiRenderer.Repaint and its
    /// ActualThemeChanged handler): the renderer is given a last model nested deeper than the limit, so its next pass
    /// throws where a pass over a card that is too large does; then Repaint is called and the page's theme is changed.
    /// </summary>
    private async Task ErrorPaths(string name, object view, FrameworkElement card, Action send)
    {
        if (view.GetType().GetProperty("Renderer", Any)!.GetValue(view) is not { } renderer)
        {
            var before = card is Panel { Children.Count: 1 } panel ? panel.Children[0] : null;
            send();
            await Settle();
            Log($"REPEAT {name}: the same failure reported again, bar kept={before is InfoBar && card is Panel { Children.Count: 1 } after && ReferenceEquals(before, after.Children[0])}");
            return;
        }
        object? deep = null;
        var element = ProbeApp.Product.GetType("FluentCode.Services.NativeUi.NativeUiElement", true)!;
        for (var level = 0; level < 40; level++)
            deep = Activator.CreateInstance(element, "Card", new Dictionary<string, object?> { ["children"] = deep is null ? Array.Empty<object?>() : new[] { deep } }, false, true, null);
        renderer.GetType().GetField("_lastRoot", Any)!.SetValue(renderer, deep);
        renderer.GetType().GetMethod("Repaint", Any)!.Invoke(renderer, null);
        await Report(name + "+repaint-fails", view, card);
        var theme = _root.RequestedTheme;
        _root.RequestedTheme = theme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        await Report(name + "+theme-change-fails", view, card);
        _root.RequestedTheme = theme;
    }

    /// <summary>Waits until the card has kept its height for 600 ms (the table control settles its widths after 250).</summary>
    private async Task Settle()
    {
        double last = -1;
        for (int pass = 0, same = 0; pass < 30 && same < 4; pass++)
        {
            await Task.Delay(150);
            _root.UpdateLayout();
            same = _host.ActualHeight == last ? same + 1 : 0;
            last = _host.ActualHeight;
        }
    }

    /// <summary>
    /// The numbers a picture cannot give exactly, in DIP relative to the card: where a radio option's circle and label
    /// are, a checkbox's label, the width of each table column and the height of each row, the bar a failed card shows,
    /// and every text that reports it was cut. And what a picture would show as a fault:
    /// past-parent    a child that reaches more than 1 DIP past its parent where it is drawn (canvases are meant to, and
    ///                what a scrolled area cuts off is not drawn);
    /// overlap        two children of a stack that cover each other by more than 1 DIP in both directions;
    /// glyph-at-edge  an icon (its drawn square), a radio circle or a check box less than 4 DIP from the border of the
    ///                control that frames it;
    /// mark-off-line  a radio circle or check box whose centre is more than 2 DIP off the centre of its label's first line.
    /// </summary>
    private static void Describe(DependencyObject node, FrameworkElement card, List<object> parts, List<string> trimmed, Control? tile = null, Rect? seen = null)
    {
        // Not drawn, and nothing inside it either: collapsed, transparent, or without a size (only a canvas shows children outside itself).
        if (node is UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: 0 } || node is (FrameworkElement { ActualWidth: 0 } or FrameworkElement { ActualHeight: 0 }) and not Canvas) return;
        static Rect In(FrameworkElement element, UIElement frame) => element.TransformToVisual(frame).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        static bool Paints(Brush? brush) => brush is not null and not SolidColorBrush { Color.A: 0 };
        double[] Box(FrameworkElement element) { var box = In(element, card); return [Math.Round(box.X, 2), Math.Round(box.Y, 2), Math.Round(box.Width, 2), Math.Round(box.Height, 2)]; }
        string Name(FrameworkElement element) => element.GetType().Name + (element is TextBlock text ? "(" + (text.Text.Length > 12 ? text.Text[..12] : text.Text) + ")" : "") + "@" + string.Join(",", Box(element));
        void Flag(string kind, double by, FrameworkElement child, FrameworkElement parent) => parts.Add(new { kind, by = Math.Round(by, 2), child = Name(child), parent = Name(parent) });
        if (node is TextBlock { IsTextTrimmed: true } cut) trimmed.Add(cut.Text.Length > 40 ? cut.Text[..40] : cut.Text);
        if (node is RadioButton or CheckBox && ((FrameworkElement)node).ActualWidth > 0)
        {
            var control = (FrameworkElement)node;
            var mark = Descendant<FrameworkElement>(control, part => part.Name is "OuterEllipse" or "NormalRectangle");
            var label = Descendant<TextBlock>(control, text => text.Opacity > 0 && text.ActualWidth > 0);
            parts.Add(new { kind = node is RadioButton ? "radio" : "checkbox", box = Box(control), mark = mark is null ? null : Box(mark), label = label is null ? null : Box(label), text = label?.Text });
            if (mark is not null && label is not null)
            {
                // The height of one line of the label, from a copy of its text style.
                var line = new TextBlock { Text = "国", FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight, LineHeight = label.LineHeight };
                line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var off = In(mark, card).Y + mark.ActualHeight / 2 - (In(label, card).Y + Math.Min(label.ActualHeight, line.DesiredSize.Height) / 2);
                if (Math.Abs(off) > 2) Flag("mark-off-line", off, mark, label);
            }
        }
        else if (node is FrameworkElement element && node.GetType().Name is "TableViewColumnHeader" or "TableViewRow")
            parts.Add(new { kind = node.GetType().Name == "TableViewRow" ? "row" : "column", box = Box(element) });
        else if (node is InfoBar bar)
            parts.Add(new { kind = "error-bar", box = Box(bar), open = bar.IsOpen, drawn = VisualTreeHelper.GetChildrenCount(bar) > 0, title = bar.Title, text = (bar.Content as TextBlock)?.Text ?? bar.Message });
        // The control that frames what is inside it: one that draws a border or a fill of its own.
        if (node is Control framed && framed.ActualWidth > 0 && (Paints(framed.Background) || Paints(framed.BorderBrush) && framed.BorderThickness != default)) tile = framed;
        else if (tile is not null && node is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } glyph
            && (node is IconElement || glyph.Name is "OuterEllipse" or "CheckOuterEllipse" or "NormalRectangle" || node is TextBlock { Text.Length: > 0, FontFamily.Source: var font } && (font.Contains("Icons", StringComparison.Ordinal) || font.Contains("MDL2", StringComparison.Ordinal))))
        {
            var box = In(glyph, tile); var edge = tile.BorderThickness;
            // An icon is drawn in the middle of its box, as large as the shorter side (a combo box's arrow is 12 x 32).
            if (node is IconElement) { var side = Math.Min(box.Width, box.Height); box = new Rect(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2, side, side); }
            var inset = Math.Min(Math.Min(box.X - edge.Left, box.Y - edge.Top), Math.Min(tile.ActualWidth - edge.Right - box.Right, tile.ActualHeight - edge.Bottom - box.Bottom));
            if (inset < 4) Flag("glyph-at-edge", inset, glyph, tile);
            return;
        }
        if (node is (Panel or Border or ContentPresenter) and not (Canvas or ScrollContentPresenter) && node is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } parent)
        {
            var kids = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(node)).Select(index => VisualTreeHelper.GetChild(node, index)).OfType<FrameworkElement>()
                .Where(kid => kid.Visibility == Visibility.Visible && kid.Opacity > 0 && kid.ActualWidth > 0 && kid.ActualHeight > 0 && kid.RenderTransform is null or MatrixTransform).ToArray();
            var frame = In(parent, card);
            foreach (var kid in kids)
            {
                var box = In(kid, card); if (seen is { } window) box.Intersect(window);
                var over = box.IsEmpty ? 0 : Math.Max(Math.Max(frame.X - box.X, frame.Y - box.Y), Math.Max(box.Right - frame.Right, box.Bottom - frame.Bottom));
                if (over > 1) Flag("past-parent", over, kid, parent);
            }
            if (node is StackPanel || node.GetType().Name == "NativeUiFlexPanel")
                for (var a = 0; a < kids.Length; a++) for (var b = a + 1; b < kids.Length; b++)
                {
                    var one = In(kids[a], card); one.Intersect(In(kids[b], card));
                    if (!one.IsEmpty && one.Width > 1 && one.Height > 1) Flag("overlap", Math.Min(one.Width, one.Height), kids[a], kids[b]);
                }
        }
        if (node is ScrollContentPresenter { ActualWidth: > 0 } viewport) { var inner = In(viewport, card); if (seen is { } outer) inner.Intersect(outer); seen = inner; }
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(node); index < count; index++) Describe(VisualTreeHelper.GetChild(node, index), card, parts, trimmed, tile, seen);
    }

    private static T? Descendant<T>(DependencyObject parent, Func<T, bool> match) where T : class
    {
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(parent); index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T found && match(found)) return found;
            if (Descendant(child, match) is { } deeper) return deeper;
        }
        return null;
    }

    // ---- the picture ----------------------------------------------------------------------------------------------

    /// <summary>The empty page as PrintWindow gives it now: what the next card's picture has to differ from.</summary>
    private async Task Blank()
    {
        _scroll.ChangeView(null, 0, null, true);
        await Task.Delay(150);
        _root.UpdateLayout();
        Native.GetClientRect(_hwnd, out var client);
        if (!PrintClient(client.Right - client.Left, client.Bottom - client.Top, out _previous)) _previous = [];
    }

    /// <summary>The card with its margin, in device pixels: the file, its size, and whether it is evidence of looks.</summary>
    private async Task<object> Capture(string name)
    {
        var target = new RenderTargetBitmap();
        await target.RenderAsync(_page);
        var buffer = await target.GetPixelsAsync();
        var own = new byte[buffer.Length];
        using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(own);
        // XAML's own render can differ from what the screen draws: the file says so in its name.
        if (_island is not null) { await Save(name + "-not-evidence", own, target.PixelWidth, target.PixelHeight); return new { file = name + "-not-evidence.png", size = new[] { target.PixelWidth, target.PixelHeight }, evidence = false }; }
        var scale = _root.XamlRoot.RasterizationScale;
        Native.GetClientRect(_hwnd, out var client);
        int width = client.Right - client.Left, viewport = client.Bottom - client.Top;
        var height = Math.Min((int)Math.Round(_page.ActualHeight * scale), viewport * 8); // At most eight window heights.
        var step = (viewport - 40) / 20 * 20; // A whole number of device pixels and of DIP at 100% and 125%.
        var pixels = new byte[width * height * 4];
        double idle = Native.IdleSeconds(), changed = -1;
        for (var top = 0; top < height; top += step)
        {
            Guard("capture " + name);
            _scroll.ChangeView(null, top / scale, null, true);
            await Task.Delay(top == 0 ? 60 : 200);
            _root.UpdateLayout();
            var actual = (int)Math.Round(_scroll.VerticalOffset * scale);
            if (!PrintClient(width, viewport, out var page)) throw new InvalidOperationException("PrintWindow failed for " + name);
            if (top == 0)
            {
                // The share of pixels that differ from the capture before this card: none when PrintWindow returns an older frame.
                var differ = 0;
                if (_previous.Length == page.Length)
                    for (var index = 0; index < page.Length; index += 4)
                        if (Math.Abs(page[index] - _previous[index]) > 8 || Math.Abs(page[index + 1] - _previous[index + 1]) > 8 || Math.Abs(page[index + 2] - _previous[index + 2]) > 8) differ++;
                changed = _previous.Length == page.Length ? 100.0 * differ / (page.Length / 4) : -1;
                _previous = page;
            }
            var rows = Math.Min(viewport, height - actual);
            if (rows > 0) System.Buffer.BlockCopy(page, 0, pixels, actual * width * 4, rows * width * 4);
            if (viewport >= height) break;
        }
        idle = Math.Max(idle, Native.IdleSeconds());
        var awake = _displayTimeout == 0 || _displayTimeout > 0 && idle < _displayTimeout;
        var evidence = awake && changed > 0;
        var file = name + (evidence ? "" : "-not-evidence");
        await Save(file, pixels, width, height);
        Log($"EVIDENCE {file}.png: {(evidence ? "yes" : "NO")}; last input {idle:F0} s ago, display timeout {(_displayTimeout < 0 ? "not told" : _displayTimeout == 0 ? "never" : _displayTimeout + " s")}, {changed:F2}% of the pixels differ from the capture before the card");
        // How far XAML's own render is from what the compositor drew: the share of pixels within 8 levels in every channel.
        if (target.PixelWidth == width && target.PixelHeight == height)
        {
            var same = 0;
            for (var index = 0; index < pixels.Length; index += 4)
                if (Math.Abs(pixels[index] - own[index]) <= 8 && Math.Abs(pixels[index + 1] - own[index + 1]) <= 8 && Math.Abs(pixels[index + 2] - own[index + 2]) <= 8) same++;
            Log($"AGREEMENT {name}: {100.0 * same / (width * height):F2}% of {width}x{height} pixels of XAML's own render are within 8 levels of PrintWindow");
        }
        else Log($"AGREEMENT {name}: sizes differ, PrintWindow {width}x{height}, XAML's own render {target.PixelWidth}x{target.PixelHeight}");
        return new { file = file + ".png", size = new[] { width, height }, evidence, idle = Math.Round(idle), changed = Math.Round(changed, 2) };
    }

    private async Task Save(string name, byte[] pixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        var png = new byte[(int)stream.Size];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(_out, name + ".png"), png);
    }

    private static bool PrintClient(int width, int height, out byte[] pixels)
    {
        pixels = [];
        if (width <= 0 || height <= 0) return false;
        var dc = Native.CreateCompatibleDC(0);
        var header = new Native.BITMAPINFOHEADER { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bitmap = Native.CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
        if (bitmap == 0) { Native.DeleteDC(dc); return false; }
        var previous = Native.SelectObject(dc, bitmap);
        var ok = Native.PrintWindow(_hwnd, dc, 1 | 2); // PW_CLIENTONLY | PW_RENDERFULLCONTENT
        if (ok)
        {
            pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        }
        Native.SelectObject(dc, previous);
        Native.DeleteObject(bitmap);
        Native.DeleteDC(dc);
        return ok;
    }
}

internal static class Native
{
    internal const int GwlExStyle = -20, GwlStyle = -16, SwHide = 0, SwShowNoActivate = 4;
    internal const long WsExTopmost = 0x8, WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsExNoActivate = 0x08000000;
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct BITMAPINFOHEADER
    {
        internal int Size, Width, Height; internal short Planes, BitCount; internal int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern nint GetActiveWindow();
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out RECT rect);
    [DllImport("user32.dll")] internal static extern bool GetClientRect(nint window, out RECT rect);
    [DllImport("user32.dll")] internal static extern nint MonitorFromRect(ref RECT rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] internal static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] internal static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] internal static extern nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] internal static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(nint dc);
    [DllImport("kernel32.dll")] internal static extern uint SetErrorMode(uint mode);
    [DllImport("user32.dll")] internal static extern nint SetThreadDpiAwarenessContext(nint context);
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { internal uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
    /// <summary>Seconds since the last keyboard or mouse input of the person at the desk. Read only.</summary>
    internal static double IdleSeconds()
    {
        var info = new LASTINPUTINFO { Size = 8 };
        return GetLastInputInfo(ref info) ? unchecked(GetTickCount() - info.Time) / 1000.0 : double.MaxValue;
    }
}
