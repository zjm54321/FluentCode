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
//               [--display-timeout seconds] [--popover-content] [--table-quiet milliseconds] [--passive]
//               [--px-sweep]   no card: whether a length of whole device pixels survives layout at this scale (PxSweep.cs)
// list.txt: one .oui file per line. Per card: name-theme-scale.png and one DATA line in probe-theme-scale.log (the
// numbers and the faults a picture would show; see Describe). --error-paths: see ErrorPaths. --popover-content: see
// LayOutPopovers. --passive: the probe never asks for a layout pass itself, so an error in one reaches the
// application's handler as it does in the product (each arrival is counted; the first ones are in the log as they
// come), and the data line says under "live" whether the page still lays out with the card in it (see Live).
// Exit codes: 0 the list was drawn (a card's own faults are in its data line), 2 the probe failed, 3 its 50 seconds were
// up, 4 a condition for the window did not hold, 7 a card's layout did not come to rest and cards are left (see there).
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
    /// <summary>The errors XAML raised while the current card was drawn, and how many reached the handler (the list keeps the first 8).</summary>
    internal static readonly List<string> Faults = [];
    internal static int Unhandled;

    internal ProbeApp()
    {
        // The product notes an unhandled XAML error in its crash log and goes on (App.xaml.cs). The probe goes on too
        // and puts the error in the data line of the card it belongs to.
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            var fault = $"0x{e.Exception.HResult:X8} " + string.Join(' ', e.Exception.Message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (++Unhandled <= 8) Faults.Add(fault);
            if (Unhandled <= 3 || Unhandled % 100 == 0) ProbeWindow.Note($"UNHANDLED #{Unhandled} {fault}");
        };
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
            double.TryParse(Program.Option("--width", "808"), out var width) ? Math.Clamp(width, 200, 1920) : 808);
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
    /// <summary>The tables of the current card and every width each of them was given, in order, with the time.</summary>
    private readonly List<(FrameworkElement Table, FrameworkElement? Host, List<double> Widths, List<long> At)> _tables = [];
    /// <summary>
    /// Set when the layout of the current card did not come to rest: a layout pass failed (a layout cycle) or, with
    /// --passive, an error reached the application's handler or the page stopped laying out. The card is reported as it
    /// stands, without a picture.
    /// </summary>
    private bool _broken;
    /// <summary>A card is reported once no table of it has changed its width for this long, in milliseconds (the table control settles its own widths 250 ms after a change).</summary>
    private static readonly int TableQuiet = int.TryParse(Program.Option("--table-quiet", ""), out var quiet) ? Math.Clamp(quiet, 300, 20_000) : 1500;
    /// <summary>When the current card was handed to the product's view, on the probe's clock.</summary>
    private long _cardStart;
    private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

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
    /// <summary>A line in the log from outside this class, once there is a log.</summary>
    internal static void Note(string message) { if (_logPath.Length > 0) Log(message); }

    // ---- the cards ------------------------------------------------------------------------------------------------

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Native.GetWindowRect(_hwnd, out var rect);
            Log($"scale={_root.XamlRoot.RasterizationScale} dpi={Native.GetDpiForWindow(_hwnd)} theme={_root.RequestedTheme} width={_width} window=({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) product={ProbeApp.Product.GetName().Version} cards={_cards.Length} mode={(_island is null ? "window" : "island")} display-timeout={_displayTimeout} idle={Native.IdleSeconds():F0}");
            if (_cards is [var job] && job.EndsWith(".elements", StringComparison.OrdinalIgnoreCase)) { await ElementProbe.Run(job, _page, _host, _suffix, _island is null ? Blank : null, Settle, Capture, Describe, Log); return; } // Element mode: ElementProbe.cs.
            var viewType = ProbeApp.Product.GetType("FluentCode.Pages.OpenCode.OpenCodeNativeUiPartView", true)!;
            if (Program.Arguments.Contains("--flex-harness"))
            {
                _scroll.Visibility = Visibility.Collapsed;
                FlexHarness.Run(_root, Log); // See FlexHarness.cs.
                Log("DONE"); Native.ShowWindow(_hwnd, Native.SwHide); Environment.Exit(0);
            }
            if (Program.Arguments.Contains("--px-sweep"))
            {
                _scroll.Visibility = Visibility.Collapsed;
                PxSweep.Run(_root, Log); // See PxSweep.cs.
                Log("DONE"); Native.ShowWindow(_hwnd, Native.SwHide); Environment.Exit(0);
            }
            if (Program.Arguments.Contains("--focus-jump"))
            {
                await FocusJump();
                Log("DONE"); Native.ShowWindow(_hwnd, Native.SwHide); Environment.Exit(0);
            }
            var media = Program.Option("--media", "");
            if (media.Length > 0) await MediaSettings(media == "off");
            for (var index = 0; index < _cards.Length; index++)
            {
                var path = _cards[index];
                var name = System.IO.Path.GetFileNameWithoutExtension(path);
                Log("CARD " + name); // A process that ends here leaves the name of the card that ended it.
                ProbeApp.Faults.Clear(); ProbeApp.Unhandled = 0;
                var view = Activator.CreateInstance(viewType, true)!;
                var card = (FrameworkElement)viewType.GetProperty("Element", Any)!.GetValue(view)!;
                _host.Children.Clear();
                if (_island is null) await Blank();
                FlexZero(); _passes = 0; _sizes.Clear(); _root.LayoutUpdated += CountPass; card.SizeChanged += NoteSize;
                _host.Children.Add(card);
                // The final tool state the server sends for a native_ui part.
                using var state = JsonDocument.Parse(JsonSerializer.Serialize(new { status = "completed", input = new { source = File.ReadAllText(path), title = name } }));
                void Send() => viewType.GetMethod("Update", Any, [typeof(JsonElement?)])!.Invoke(view, [state.RootElement]);
                _tables.Clear(); _broken = false; _cardStart = Clock.ElapsedMilliseconds;
                Send();
                WatchTables(view);
                if (Program.Arguments.Contains("--popover-content")) LayOutPopovers(view);
                if (media.Length > 0) await MediaWait();
                await Report(name, view, card);
                if (Program.Arguments.Contains("--resize") && !_broken) await Resize(name, view, card);
                _root.LayoutUpdated -= CountPass; card.SizeChanged -= NoteSize;
                if (media.Length > 0) MediaReport(name, card);
                if (Program.Arguments.Contains("--error-paths") && !_broken) await ErrorPaths(name, view, card, Send);
                (view as IDisposable)?.Dispose();
                // A page whose layout did not come to rest lays out nothing more, also after the card is taken out (measured:
                // a sound card put in next gets no size). So the cards behind it need a new process: the probe ends here
                // with 7 and leaves the number of cards it has drawn for the launcher, which starts one for the rest.
                if (_broken && index + 1 < _cards.Length)
                {
                    File.WriteAllText(System.IO.Path.Combine(_out, "stopped.txt"), (index + 1).ToString(Invariant));
                    Fail($"STOPPED after {name}: its layout did not come to rest; {_cards.Length - index - 1} cards of this list are left for a new process", 7);
                }
            }
            _host.Children.Clear();
            Log("DONE");
            Native.ShowWindow(_hwnd, Native.SwHide);
            Environment.Exit(0);
        }
        catch (Exception error) { Fail("FAILED " + (error is TargetInvocationException { InnerException: { } inner } ? inner : error)); }
    }

    // ---- where the focus goes after a click nothing handles (--focus-jump) ----------------------------------------------

    /// <summary>
    /// No card is drawn. A stock ScrollView stands over a tall column: one control at the top, 3,000 DIP of plain
    /// space, then a button and a plain block (the place of a loaded picture) at the bottom. Scrolled to the bottom,
    /// the probe calls what the ScrollView itself calls when a left click reaches it unhandled, Focus(Pointer)
    /// (microsoft-ui-xaml, winui3/release/2.6.5, src/controls/dev/ScrollView/ScrollView.cpp:680-701), and reads
    /// which element has the focus and where the view is, before and after. Then the bottom button is focused and
    /// hidden (a focused control that goes away), and last the top control is focused as the keyboard does it, which
    /// must scroll. Last the product's own rule for a control that goes away (NativeUiFocus.Release) is called before
    /// the button is hidden. Each is done with the top control a Button and a TextBox, and with the ScrollView as it is
    /// when nothing sets IsTabStop (its own style says False once it is in the tree) and with the value the fix sets, True.
    /// What this does NOT show: Windows gives a disabled window no keyboard focus, and without it XAML raises no
    /// GotFocus, so what a control does when it receives the focus (a text box scrolls itself into view) is not run.
    /// The lines say where the focus goes, not that the view then jumps.
    /// No input is sent. The window is disabled first (EnableWindow false): Windows then refuses to give it the
    /// keyboard focus, so XAML's own request for it cannot make the window active; the probe checks that after every
    /// call and stops at once if the window is active or in front.
    /// </summary>
    private async Task FocusJump()
    {
        Native.EnableWindow(_hwnd, false);
        Log($"FOCUS window enabled={Native.IsWindowEnabled(_hwnd)} win32-focus={Native.GetFocus():X}");
        if (Native.IsWindowEnabled(_hwnd)) Fail("FOCUS: the window could not be disabled; nothing was measured", 4);
        _scroll.Visibility = Visibility.Collapsed;
        string Focused()
        {
            var element = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(_root.XamlRoot);
            return element is null ? "nothing" : element.GetType().Name + (element is FrameworkElement { Name.Length: > 0 } named ? " '" + named.Name + "'" : "") + (element is Control control ? " (" + control.FocusState + ")" : "");
        }
        foreach (var text in new[] { false, true })
            foreach (var tabStop in new[] { false, true })
            {
                Control top = text ? new TextBox { Name = "top", Width = 300, HorizontalAlignment = HorizontalAlignment.Left } : new Button { Name = "top", Content = "top" };
                var load = new Button { Name = "load", Content = "load" };
                var column = new StackPanel { Children = { top, new Border { Height = 3000 }, load, new Border { Name = "picture", Height = 300, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x80, 0x80, 0x80)) }, new Button { Name = "after", Content = "after" } } };
                var view = new ScrollView { Name = "transcript", Content = column, Height = 600, VerticalAlignment = VerticalAlignment.Top };
                if (tabStop) view.IsTabStop = true;
                _root.Children.Add(view);
                async Task Rest(int milliseconds = 300) { for (var waited = 0; waited < milliseconds; waited += 100) { await Task.Delay(100); Pass(); Guard("focus"); } }
                async Task Bottom() { view.ScrollTo(0, view.ScrollableHeight, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore)); await Rest(); }
                string State() => $"offset={Math.Round(view.VerticalOffset, 1)} of {Math.Round(view.ScrollableHeight, 1)} focus={Focused()}";
                var label = $"FOCUS top={(text ? "TextBox" : "Button")} scroll-view-tab-stop={view.IsTabStop}{(tabStop ? " (set, as the fix does)" : " (from the control's own style)")}";
                await Rest(); await Bottom();
                Log($"{label} | 1 scrolled to the bottom: {State()}");
                var took = view.Focus(FocusState.Pointer);
                Guard("focus"); await Rest();
                Log($"{label} | 2 unhandled click = ScrollView.Focus(Pointer) returned {took}: {State()} win32-focus={Native.GetFocus():X}");
                await Bottom();
                took = load.Focus(FocusState.Pointer); Guard("focus"); await Rest();
                Log($"{label} | 3 click on the bottom button = Focus(Pointer) returned {took}: {State()}");
                load.Visibility = Visibility.Collapsed; await Rest();
                Log($"{label} | 4 the focused bottom button is hidden: {State()}");
                load.Visibility = Visibility.Visible; await Bottom();
                took = load.Focus(FocusState.Keyboard); Guard("focus"); await Rest(); await Bottom();
                Log($"{label} | 5 bottom button focused by keyboard, view at the bottom again: {State()}");
                load.Visibility = Visibility.Collapsed; await Rest();
                Log($"{label} | 6 the keyboard-focused bottom button is hidden: {State()}");
                load.Visibility = Visibility.Visible; await Bottom();
                took = top.Focus(FocusState.Keyboard); Guard("focus"); await Rest();
                Log($"{label} | 7 top control focused by keyboard = Focus(Keyboard) returned {took}: {State()}");
                // The product's own rule for a control that a card takes away (absent in builds before the fix).
                var release = ProbeApp.Product.GetType("FluentCode.Pages.OpenCode.NativeUiFocus")?.GetMethod("Release", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (release is null) Log($"{label} | 8-9 skipped: this product build has no NativeUiFocus.Release");
                else
                {
                    await Bottom();
                    took = load.Focus(FocusState.Pointer); Guard("focus"); await Rest();
                    release.Invoke(null, [load]); Guard("focus"); load.Visibility = Visibility.Collapsed; await Rest();
                    Log($"{label} | 8 clicked bottom button released by the product's rule, then hidden: {State()}");
                    load.Visibility = Visibility.Visible; await Bottom();
                    took = load.Focus(FocusState.Keyboard); Guard("focus"); await Rest(); await Bottom();
                    release.Invoke(null, [load]); Guard("focus"); load.Visibility = Visibility.Collapsed; await Rest();
                    Log($"{label} | 9 keyboard-focused bottom button released by the product's rule, then hidden: {State()}");
                }
                _root.Children.Remove(view); await Rest(200);
            }
    }

    // ---- pictures, players and maps (--media on|off) -----------------------------------------------------------------

    /// <summary>
    /// Every request the product's code sends in this process and how each ended (the status, or the error's type and
    /// first words), from the runtime's own notices.
    /// </summary>
    private sealed class HttpWatch : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        internal readonly List<(long At, string Host)> Requests = [];
        internal readonly List<string> Ends = [];
        public void OnNext(System.Diagnostics.DiagnosticListener listener) { if (listener.Name == "HttpHandlerDiagnosticListener") listener.Subscribe(this); }
        public void OnNext(KeyValuePair<string, object?> notice)
        {
            if (notice.Value is not { } data) return;
            var address = (data.GetType().GetProperty("Request")?.GetValue(data) as System.Net.Http.HttpRequestMessage)?.RequestUri;
            var host = address is null ? "?" : address.Scheme + "://" + address.Host;
            if (notice.Key == "System.Net.Http.HttpRequestOut.Start" && address is not null)
                lock (Requests) Requests.Add((Clock.ElapsedMilliseconds, host));
            else if (notice.Key == "System.Net.Http.HttpRequestOut.Stop")
                lock (Requests) Ends.Add(host + " " + (data.GetType().GetProperty("Response")?.GetValue(data) is System.Net.Http.HttpResponseMessage response ? ((int)response.StatusCode).ToString(Invariant) : data.GetType().GetProperty("RequestTaskStatus")?.GetValue(data)?.ToString()));
            else if (notice.Key == "System.Net.Http.Exception" && data.GetType().GetProperty("Exception")?.GetValue(data) is Exception error)
                lock (Requests) Ends.Add(host + " " + error.GetType().Name + ": " + (error.InnerException ?? error).Message.Split('\n')[0]);
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
    private static readonly HttpWatch Http = new();

    /// <summary>
    /// The switch "自动加载图片、音频、视频和地图" is given to the product the way the product gets it: a settings file,
    /// read by the product's own settings service. The file is the probe's own (FC_STARTUP_SMOKE_ROOT, set by the
    /// launcher, puts it under the output folder); with any other path the probe stops before it touches it.
    /// on = no settings file, which is what a user of an earlier version has; off = the stored exception.
    /// </summary>
    private async Task MediaSettings(bool onClick)
    {
        System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(Http);
        var settings = ProbeApp.Product.GetType("FluentCode.Services.Configuration.AppServices", true)!.GetProperty("Settings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;
        var file = (string)settings.GetType().GetProperty("SettingsFilePath", Any)!.GetValue(settings)!;
        if (!System.IO.Path.GetFullPath(file).StartsWith(System.IO.Path.GetFullPath(_out) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) Fail("--media: the settings file is not under the output folder: " + file);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        if (onClick) File.WriteAllText(file, "{\"nativeUiMap\":{\"loadMediaOnClick\":true}}");
        else if (File.Exists(file)) File.Delete(file);
        await (Task)settings.GetType().GetMethod("LoadAsync", Any)!.Invoke(settings, [CancellationToken.None])!;
        var current = settings.GetType().GetProperty("Current", Any)!.GetValue(settings)!;
        var map = current.GetType().GetProperty("NativeUiMap", Any)!.GetValue(current)!;
        Log($"MEDIA-SETTINGS file={(File.Exists(file) ? File.ReadAllText(file) : "(none: the defaults)")} autoLoadMedia={map.GetType().GetProperty("AutoLoadMedia", Any)!.GetValue(map)}");
    }

    private static bool Loading(DependencyObject node)
    {
        if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        if (node is TextBlock { Text: var words } && words.Contains("正在加载", StringComparison.Ordinal)) return true;
        if (node is Button { Content: string label } && label.Contains("正在加载", StringComparison.Ordinal)) return true;
        for (int index = 0, children = VisualTreeHelper.GetChildrenCount(node); index < children; index++) if (Loading(VisualTreeHelper.GetChild(node, index))) return true;
        return false;
    }

    /// <summary>
    /// Lets the card do what it does by itself. Every part of it passes the visible part of the page once, as when a
    /// reader scrolls down (ScrollViewer.ChangeView; no input is sent), then the probe waits until nothing in the
    /// card says it is loading and no request has started for 2.5 s, 30 s at most.
    /// </summary>
    private async Task MediaWait()
    {
        lock (Http.Requests) { Http.Requests.Clear(); Http.Ends.Clear(); }
        var start = Clock.ElapsedMilliseconds;
        await Settle();
        for (double top = 0; top < _host.ActualHeight && !_broken; top += 600) { _scroll.ChangeView(null, top, null, true); await Task.Delay(200); Pass(); }
        _scroll.ChangeView(null, 0, null, true);
        while (!_broken && Clock.ElapsedMilliseconds - start < 30_000)
        {
            await Task.Delay(250); Pass();
            long last; lock (Http.Requests) last = Http.Requests.Count > 0 ? Http.Requests[^1].At : start;
            if (Clock.ElapsedMilliseconds - start > 3000 && Clock.ElapsedMilliseconds - last > 2500 && !Loading(_host)) break;
        }
        Log($"MEDIA-WAIT {Clock.ElapsedMilliseconds - start} ms, still loading={Loading(_host)}");
        // Where each player stands now; the report, about a second later, says how far it has moved since.
        _positions.Clear(); _positionsAt = Clock.ElapsedMilliseconds;
        void Players(DependencyObject node)
        {
            if (node is MediaPlayerElement { MediaPlayer: { } player } element) _positions[element] = player.PlaybackSession.Position.TotalSeconds;
            for (int index = 0, children = VisualTreeHelper.GetChildrenCount(node); index < children; index++) Players(VisualTreeHelper.GetChild(node, index));
        }
        Players(_host);
    }
    private readonly Dictionary<MediaPlayerElement, double> _positions = [];
    private long _positionsAt;

    /// <summary>
    /// What each picture, player, gallery and map of the card holds, and which hosts were asked. "shown" is false for
    /// an element that is, or is inside, a collapsed one. A picture's "pixels" are its decoded size: 0 or null = empty.
    /// A player's "moved" is how far its position went in the "overMs" since the wait ended: 0 = it is not playing.
    /// </summary>
    private void MediaReport(string name, FrameworkElement card)
    {
        var items = new List<object>();
        double[] Box(FrameworkElement element) => [Math.Round(element.ActualWidth, 1), Math.Round(element.ActualHeight, 1)];
        static int[]? Pixels(object? source) => source is BitmapSource bitmap ? [bitmap.PixelWidth, bitmap.PixelHeight] : null;
        static Image? Picture(DependencyObject node)
        {
            if (node is Image image) return image;
            if (node is ContentControl { Content: DependencyObject content }) return Picture(content);
            return node is Panel panel ? panel.Children.Select(Picture).FirstOrDefault(found => found is not null) : null;
        }
        void Walk(DependencyObject node, bool shown)
        {
            if (node is UIElement { Visibility: Visibility.Collapsed }) shown = false;
            switch (node)
            {
                case MediaPlayerElement player:
                    var session = player.MediaPlayer?.PlaybackSession;
                    items.Add(new
                    {
                        kind = "player", id = Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(player), shown, box = Box(player),
                        source = player.MediaPlayer?.Source is not null, state = session?.PlaybackState.ToString(),
                        seconds = Math.Round(session?.NaturalDuration.TotalSeconds ?? 0, 1), position = Math.Round(session?.Position.TotalSeconds ?? 0, 2),
                        moved = _positions.TryGetValue(player, out var earlier) ? Math.Round((session?.Position.TotalSeconds ?? 0) - earlier, 3) : (double?)null,
                        overMs = Clock.ElapsedMilliseconds - _positionsAt,
                        autoPlay = player.AutoPlay || player.MediaPlayer?.AutoPlay == true,
                    });
                    return;
                case FlipView flip:
                    items.Add(new { kind = "gallery", shown, box = Box(flip), pictures = flip.Items.OfType<DependencyObject>().Select(item => Pixels(Picture(item)?.Source)).ToArray() });
                    return;
                case Image image:
                    items.Add(new { kind = "picture", shown, box = Box(image), pixels = Pixels(image.Source) });
                    break;
                case Button { Content: string label } button:
                    items.Add(new { kind = "button", label, shown, enabled = button.IsEnabled });
                    break;
                case FrameworkElement map when map.GetType().Name == "MapControl":
                    items.Add(new { kind = "map", shown, box = Box(map) });
                    return;
            }
            for (int index = 0, children = VisualTreeHelper.GetChildrenCount(node); index < children; index++) Walk(VisualTreeHelper.GetChild(node, index), shown);
        }
        Walk(card, true);
        string[] hosts, ends;
        lock (Http.Requests) { hosts = Http.Requests.GroupBy(request => request.Host).Select(group => group.Key + " x" + group.Count()).ToArray(); ends = Http.Ends.GroupBy(end => end).Select(group => group.Key + " x" + group.Count()).ToArray(); }
        Log("MEDIA " + JsonSerializer.Serialize(new { card = name, hosts, ends, items }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    /// <summary>
    /// Counts how often each table of the card plans its column widths, and records every change of its width
    /// ("widths": whether the table settled, kept shrinking or went back and forth). The renderer plans in the measure
    /// pass of the table's host, from the width the parent offers, and counts that itself (TableHost.Plans,
    /// NativeUiRenderer.Data.cs): that count is "plans", and "offer" is the width last offered. A build through
    /// 1.2611.24 has no host: it planned once when it drew the table and again on every change of the table's width,
    /// so there "plans" is 1 + the changes of width. The tables are taken from the renderer's own list before the first
    /// layout pass, so none is missed, also one that is not in the tree (the content of a Popover).
    /// </summary>
    private void WatchTables(object view)
    {
        foreach (var visual in Visuals(view))
        {
            if (ElementOf(visual) is not { } element) continue;
            var host = element.GetType().Name == "TableHost" ? element : null;
            var table = host is Panel { Children.Count: 1 } panel ? panel.Children[0] as FrameworkElement : element;
            if (table is null || table.GetType().Name != "TableView") continue;
            var widths = new List<double>(); var at = new List<long>();
            table.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) { widths.Add(Math.Round(e.NewSize.Width, 2)); at.Add(Clock.ElapsedMilliseconds); } };
            _tables.Add((table, host, widths, at));
        }
    }

    /// <summary>The width an element was last offered by its parent; a parent that sets no limit offers "unlimited".</summary>
    private static object Offer(FrameworkElement element)
        => Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetAvailableSize(element).Width is var width && double.IsFinite(width) ? Math.Round(width, 2) : "unlimited";

    /// <summary>Everything the renderer of the card has made, in its own list (NativeUiRenderer._visuals), and the element of one entry.</summary>
    private static IEnumerable<object> Visuals(object view)
        => view.GetType().GetProperty("Renderer", Any)!.GetValue(view) is { } renderer && renderer.GetType().GetField("_visuals", Any)?.GetValue(renderer) is System.Collections.IDictionary visuals
            ? visuals.Values.Cast<object>().ToArray() : [];
    private static FrameworkElement? ElementOf(object visual) => visual.GetType().GetProperty("Element", Any)?.GetValue(visual) as FrameworkElement;

    /// <summary>
    /// --popover-content: what each Popover of the card would show is laid out below the card, inside a FlyoutPresenter
    /// (the control an open flyout puts its content in, with the product's style for it) that is offered unlimited
    /// width, as a popup offers it. Nothing is opened: an open flyout is a window of its own, and the conditions at the
    /// top of this file are kept for one window only. So this is the layout an open Popover would have, not a sight of
    /// one. A table in there is in "tables" of the data line; the card's own parts and shape do not include it.
    /// </summary>
    private void LayOutPopovers(object view)
    {
        var aside = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Margin };
        foreach (var visual in Visuals(view))
        {
            if (ElementOf(visual) is not Button { Flyout: Flyout { Content: FrameworkElement content } flyout } || content.Parent is not null) continue;
            flyout.Content = null; // One parent at a time: the flyout is never opened here.
            aside.Children.Add(new FlyoutPresenter { Content = content, VerticalAlignment = VerticalAlignment.Top });
        }
        if (aside.Children.Count > 0) _host.Children.Add(aside);
    }

    /// <summary>Each column of a table as it ends: its width, and what its width was set to (content, a share, pixels) with its minimum.</summary>
    private static string[] Columns(FrameworkElement table)
    {
        if (table.GetType().GetProperty("Columns", Any)?.GetValue(table) is not System.Collections.IEnumerable columns) return [];
        return columns.Cast<object>().Select(column =>
        {
            var type = column.GetType();
            var actual = type.GetProperty("ActualWidth", Any)?.GetValue(column) is double value ? value : double.NaN;
            var set = type.GetProperty("Width", Any)?.GetValue(column) is GridLength length
                ? length.IsAuto ? "auto" : length.Value.ToString("0.#", Invariant) + (length.IsStar ? "*" : "px") : "?";
            var least = type.GetProperty("MinWidth", Any)?.GetValue(column) is double min ? " min " + min.ToString("0.#", Invariant) : "";
            return actual.ToString("0.#", Invariant) + " " + set + least;
        }).ToArray();
    }

    // What the card's layout cost until it came to rest. "passes": layout passes XAML completed on the page between
    // the card going in and its report (LayoutUpdated; a page at rest completes none), so it counts every pass the
    // card caused, whichever element asked for it. "sizes": each size the card itself took, in order; more than one
    // entry means the card was laid out again at another size, and a size that comes back means it went to and fro.
    // Both are read before the picture is taken. Named methods, removed after each card.
    private int _passes;
    private readonly List<double[]> _sizes = new();
    private void CountPass(object? sender, object e) => _passes++;
    private void NoteSize(object sender, SizeChangedEventArgs e) => _sizes.Add([Math.Round(e.NewSize.Width, 1), Math.Round(e.NewSize.Height, 1)]);

    // ---- the same card at other widths, in one process (--resize) ---------------------------------------------------------

    /// <summary>
    /// What a person does who drags the window's edge: the card that was laid out at the first width gets 511, 340
    /// and 240 and then the first width again, without being built anew, and is reported after each step (boxes,
    /// flags, counters, cycle detection). A layout that keeps sizes from an earlier width shows here: name+back must
    /// have the boxes of name, and name+340 those of a card laid out at 340 in a process of its own. With a given
    /// scale the island is then told 100% and the first scale again (the move between two monitors): name+s100,
    /// name+sback.
    /// </summary>
    private async Task Resize(string name, object view, FrameworkElement card)
    {
        var first = _host.Width;
        foreach (var (label, width) in new[] { ("+511", 511d), ("+340", 340d), ("+240", 240d), ("+back", first) })
        {
            if (_broken) return;
            _host.Width = width; _tables.ForEach(entry => { entry.Widths.Clear(); entry.At.Clear(); });
            await Report(name + label, view, card);
        }
        if (_island is null || _broken) return;
        var scale = _island.SiteBridge.OverrideScale;
        foreach (var (label, value) in new[] { ("+s100", 1f), ("+sback", scale) })
        {
            if (_broken) return;
            _island.SiteBridge.OverrideScale = value;
            await Settle();
            Log($"RESCALE {name}{label}: island told {value}, XAML reports {_root.XamlRoot.RasterizationScale}");
            await Report(name + label, view, card);
        }
    }

    // ---- the flex panel's counters and the automation tree ---------------------------------------------------------------
    private static readonly Type? FlexType = ProbeApp.Product.GetType("FluentCode.Pages.OpenCode.NativeUiFlex");
    private static readonly string[] FlexFields = ["Measures", "Arranges", "Replans", "Narrower", "AutoWraps"];
    private static void FlexZero() { if (FlexType is not null) foreach (var field in FlexFields) FlexType.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, 0); }
    /// <summary>
    /// With the switch on: how often the card's flex panels were measured and arranged, how often one was arranged at
    /// another size than it asked for (it then plans again from its children's measured sizes), how often at a
    /// narrower one, and per nesting depth of flex panels: the panels there, the most often one was measured, and the sum.
    /// </summary>
    private static object? FlexCounts(FrameworkElement card)
    {
        if (FlexType is not { } flexType) return null;
        var depths = new SortedDictionary<int, (int Panels, int Most, int Sum)>();
        void Walk(DependencyObject node, int depth)
        {
            if (flexType.IsInstanceOfType(node))
            {
                var count = (int)flexType.GetField("Count", Any)!.GetValue(node)!; depth++;
                depths[depth] = depths.TryGetValue(depth, out var seen) ? (seen.Panels + 1, Math.Max(seen.Most, count), seen.Sum + count) : (1, count, count);
            }
            for (int index = 0, count = VisualTreeHelper.GetChildrenCount(node); index < count; index++) Walk(VisualTreeHelper.GetChild(node, index), depth);
        }
        Walk(card, 0);
        if (depths.Count == 0) return null;
        int Read(string field) => (int)flexType.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        return new { measures = Read("Measures"), arranges = Read("Arranges"), replans = Read("Replans"), narrower = Read("Narrower"), autoWraps = Read("AutoWraps"), depths = depths.Select(entry => new[] { entry.Key, entry.Value.Panels, entry.Value.Most, entry.Value.Sum }).ToArray() };
    }
    /// <summary>What a screen reader is given: control type, class and the first words of the name, in order, indented by depth.</summary>
    private static void Automation(DependencyObject node, StringBuilder text, int depth)
    {
        if (node is UIElement { Visibility: Visibility.Collapsed }) return;
        // Layout panels and borders have no peer; every element that has one is a line, nested as the elements are.
        if (node is UIElement element && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(element) is { } peer)
        {
            var name = peer.GetName() ?? ""; if (name.Length > 24) name = name[..24];
            text.Append(' ', depth).Append(peer.GetAutomationControlType()).Append(' ').Append(peer.GetClassName()).Append(" '").Append(name.Replace('\n', ' ')).Append('\'')
                .Append(peer.IsControlElement() ? "" : " raw").Append(peer.IsKeyboardFocusable() ? " focusable" : "").Append(element is Control { IsTabStop: true } ? " tabstop" : "").Append('\n');
            depth++;
        }
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(node); index < count; index++) Automation(VisualTreeHelper.GetChild(node, index), text, depth);
    }

    /// <summary>The data line and the picture of what the card shows now.</summary>
    private async Task Report(string name, object view, FrameworkElement card)
    {
        _scroll.ChangeView(null, 0, null, true);
        await Settle();
        // A table plans its columns again on every change of its width: wait until none has changed for a while.
        for (var since = Clock.ElapsedMilliseconds; !_broken && Clock.ElapsedMilliseconds - since < Math.Max(12_000, 3 * TableQuiet) && _tables.Any(entry => entry.At.Count > 0 && Clock.ElapsedMilliseconds - entry.At[^1] < TableQuiet);) { await Task.Delay(150); Pass(); }
        // Passive: no picture of a card that raised an error or left the page unable to lay out (XAML's own render would wait for ever).
        var live = Program.Arguments.Contains("--passive") ? await Liveness() : null;
        if (live is { Rests: false } || Program.Arguments.Contains("--passive") && ProbeApp.Unhandled > 0) _broken = true;
        var rendered = view.GetType().GetProperty("Renderer", Any)!.GetValue(view) is not null;
        var parts = new List<object>(); var trimmed = new List<string>();
        Describe(card, card, parts, trimmed);
        var boxes = new StringBuilder(); var elements = 0;
        Shape(card, card, boxes, ref elements);
        Directory.CreateDirectory(System.IO.Path.Combine(_out, "shape"));
        File.WriteAllText(System.IO.Path.Combine(_out, "shape", name + "-" + _suffix + ".txt"), boxes.ToString(), Encoding.UTF8);
        var shape = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(boxes.ToString())))[..12];
        var layout = new { passes = _passes, sizes = _sizes.ToArray(), flex = FlexCounts(card) };
        if (Program.Arguments.Contains("--automation"))
        {
            var tree = new StringBuilder();
            Automation(card, tree, 0);
            Directory.CreateDirectory(System.IO.Path.Combine(_out, "automation"));
            File.WriteAllText(System.IO.Path.Combine(_out, "automation", name + "-" + _suffix + ".txt"), tree.ToString(), Encoding.UTF8);
        }
        // No picture of a card whose layout did not come to rest: XAML's own render would wait for it for ever.
        object? picture = _broken ? null : await Capture(name + "-" + _suffix);
        var now = Clock.ElapsedMilliseconds;
        var tables = _tables.Select(entry => new
        {
            inTree = entry.Table.XamlRoot is not null && entry.Table.ActualWidth > 0,
            width = Math.Round(entry.Table.ActualWidth, 2),
            plans = entry.Host?.GetType().GetProperty("Plans", Any)?.GetValue(entry.Host) is int count ? count : 1 + entry.Widths.Count,
            offer = Offer(entry.Host ?? entry.Table),
            widths = entry.Widths.ToArray(),
            atMs = entry.At.Select(time => time - _cardStart).ToArray(),
            quietMs = entry.At.Count > 0 ? now - entry.At[^1] : -1,
            settled = entry.At.Count == 0 || now - entry.At[^1] >= TableQuiet,
            columns = Columns(entry.Table),
        }).ToArray();
        Log("DATA " + JsonSerializer.Serialize(new { card = name, rendered, size = new[] { Math.Round(card.ActualWidth, 2), Math.Round(card.ActualHeight, 2) }, shape, elements, picture, faults = ProbeApp.Faults.ToArray(), unhandled = ProbeApp.Unhandled, live, layout, tables, trimmed, parts }));
    }

    /// <summary>
    /// The type and box of every element the card draws, one per line, indented by depth (shape/name-theme-scale.txt;
    /// its hash is "shape" in the data line). Two builds lay a card out alike exactly when this text is the same, so a
    /// change to the renderer can be checked against every card: which ones moved, and what in them.
    /// </summary>
    private static void Shape(DependencyObject node, FrameworkElement card, StringBuilder text, ref int count, int depth = 0)
    {
        if (node is UIElement { Visibility: Visibility.Collapsed }) return;
        if (node is FrameworkElement element)
        {
            var box = element.TransformToVisual(card).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            text.Append(' ', depth).Append(element.GetType().Name).Append(System.Globalization.CultureInfo.InvariantCulture, $" {Math.Round(box.X, 1)},{Math.Round(box.Y, 1)} {Math.Round(box.Width, 1)}x{Math.Round(box.Height, 1)}");
            if (element is TextBlock { Text.Length: > 0 } words) text.Append(' ').Append(words.Text.Length > 16 ? words.Text[..16] : words.Text).Replace('\n', ' ', text.Length - Math.Min(16, words.Text.Length), Math.Min(16, words.Text.Length));
            text.Append('\n'); count++;
        }
        for (int index = 0, children = VisualTreeHelper.GetChildrenCount(node); index < children; index++) Shape(VisualTreeHelper.GetChild(node, index), card, text, ref count, depth + 1);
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
        for (int pass = 0, same = 0; pass < 30 && same < 4 && !_broken; pass++)
        {
            await Task.Delay(150);
            Pass();
            same = _host.ActualHeight == last ? same + 1 : 0;
            last = _host.ActualHeight;
        }
    }

    /// <summary>What the page did while the card was in it and the probe asked for no layout pass (--passive).</summary>
    /// <param name="PassesIn3s">Layout passes XAML completed in three seconds; a page at rest completes none.</param>
    /// <param name="ErrorsIn3s">Errors that reached the application's handler in the same three seconds.</param>
    /// <param name="LineLaidOut">A line of text added below the card got a size within a second.</param>
    /// <param name="LineFollowsItsText">The same line got its new width within a second of a change of its text.</param>
    /// <param name="Rests">The page still lays out and has come to rest.</param>
    private sealed record Live(int PassesIn3s, int ErrorsIn3s, bool LineLaidOut, bool LineFollowsItsText, bool Rests);

    private async Task<Live> Liveness()
    {
        int passes = 0, errors = ProbeApp.Unhandled;
        void Count(object? sender, object e) => passes++;
        _root.LayoutUpdated += Count;
        await Task.Delay(3000);
        _root.LayoutUpdated -= Count;
        var line = new TextBlock { Text = "x" };
        _host.Children.Add(line);
        await Task.Delay(1000);
        var first = line.ActualWidth;
        line.Text = "a line that is much wider than one letter";
        await Task.Delay(1000);
        var follows = line.ActualWidth > first + 20;
        _host.Children.Remove(line);
        return new Live(passes, ProbeApp.Unhandled - errors, first > 0, follows, first > 0 && follows && passes < 30);
    }

    /// <summary>
    /// One layout pass, unless the probe is passive. XAML gives up on a layout that does not come to rest (0x88000FA8,
    /// "layout cycle detected"): the card is then reported as it stands, with the error among its faults, and the next
    /// card is drawn.
    /// </summary>
    private void Pass()
    {
        if (_broken || Program.Arguments.Contains("--passive")) return;
        try { _root.UpdateLayout(); }
        catch (Exception error) { _broken = true; ProbeApp.Faults.Add($"layout pass failed: 0x{error.HResult:X8} {error.Message}".Trim()); }
    }

    /// <summary>
    /// The numbers a picture cannot give exactly, in DIP relative to the card: where a radio option's circle and label
    /// are, a checkbox's label, the width of each table column and the height of each row, the bar a failed card shows,
    /// and every text that reports it was cut. And what a picture would show as a fault:
    /// past-parent    a child that reaches more than 1 DIP past its parent where it is drawn (canvases are meant to, and
    ///                what a scrolled area or an element's own clip rectangle cuts off is not drawn);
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
            if (node is StackPanel || node.GetType().Name is "NativeUiFlex")
                for (var a = 0; a < kids.Length; a++) for (var b = a + 1; b < kids.Length; b++)
                {
                    var one = In(kids[a], card); one.Intersect(In(kids[b], card));
                    if (!one.IsEmpty && one.Width > 1 && one.Height > 1) Flag("overlap", Math.Min(one.Width, one.Height), kids[a], kids[b]);
                }
        }
        // An element that cuts what it holds to a rectangle (the table's host) is a window like a scrolled area.
        if (node is FrameworkElement { Clip: { Transform: null } cut_ } clipped) { var inner = clipped.TransformToVisual(card).TransformBounds(cut_.Rect); if (seen is { } outer) inner.Intersect(outer); seen = inner; }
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
    [DllImport("user32.dll")] internal static extern nint GetFocus();
    [DllImport("user32.dll")] internal static extern bool EnableWindow(nint window, bool enable);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(nint window);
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
