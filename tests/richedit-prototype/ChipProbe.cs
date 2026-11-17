using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace RichEditPrototype;

/// <summary>
/// Silent measurement of composer chips:
/// `--chip-probe --out directory [--place left|right] [--theme dark|light] [--scale 100] [--via x,y] [--pictures] [--mark-candidate file]`.
/// --mark-candidate file: a path string to draw beside the production brand marks, converted the way production does.
/// --via x,y moves the window, while it is still hidden, to that point of the desktop first: an attempt to give it the
/// scale of the monitor there before it is placed outside every monitor and shown. The log's first line says what it got.
/// --scale 100 gives the window no DPI awareness, so XAML renders it at 100% whatever the monitors are set to (a window
/// outside every monitor always gets the primary monitor's scale). --pictures ends the live chip layer first, so the same
/// build shows the opaque pictures it falls back to.
/// It measures what a screen shows without showing anything on one. The conditions it holds to, and checks itself:
///   - the window lies outside every monitor (checked before it is shown and five times a second after that);
///   - it is shown without activation, is never the foreground window and never topmost;
///   - it is a tool window: no taskbar button, not in Alt+Tab;
///   - it sends no keyboard or mouse input, moves no focus and never touches the clipboard;
///   - the process ends by itself after at most 50 seconds (chip-probe.ps1 ends the process tree at 60).
/// If a condition does not hold the window is hidden at once and the process exits with code 4.
/// Nothing here calls into the automated input fixtures of this harness.
/// </summary>
internal sealed class ChipProbeWindow : Window
{
    private const int SelfExitMilliseconds = 50_000;
    private static Timer? _watchdog;
    private static string _logPath = "";
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    private readonly nint _hwnd;
    private readonly string _out;
    private readonly string _place;
    private readonly bool _dark;
    private readonly bool _pictures;
    private readonly string _via;
    private readonly string _candidate;
    private uint _viaDpi;
    private readonly Grid _root = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Width = 760, Height = 620 };
    private readonly StackPanel _stack = new() { Spacing = 14, Margin = new Thickness(24) };
    private readonly Grid _editorHost = new() { Width = 640, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly OpenCodeComposerEditor _editor = new()
    {
        // The composer as OpenCodePage.xaml declares it.
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(12, 9, 12, 9), MinHeight = 40, MaxHeight = 140,
    };
    private readonly RichEditBox _plain = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(12, 9, 12, 9), MinHeight = 40, Width = 640,
        HorizontalAlignment = HorizontalAlignment.Left,
    };
    private readonly TextBlock _reference = new() { Text = "localhost:8922 linux.do/latest HHHH", TextWrapping = TextWrapping.NoWrap };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _guardTimer;
    private readonly Guid _draft = Guid.NewGuid();
    private OpenCodeComposerDocument _current = OpenCodeComposerDocument.Empty;
    private OpenCodeComposerSelection _selection;
    private OpenCodeComposerDocumentObservation? _pending;
    private FrameworkElement? _transcriptChip;
    // Chips of the conversation and bare icons, for the colours each one has in the tree (Themes).
    private Button? _globeChip, _wrongFlagChip;
    private Border? _attachmentChip;
    private FrameworkElement? _monochromeGlobe, _monochromeState;
    private bool _started;

    /// <summary>Called first thing in the process: no error dialogs, and a hard end that does not depend on the UI thread.</summary>
    internal static void ArmProcess()
    {
        ChipProbeNative.SetErrorMode(0x0001 | 0x0002 | 0x8000); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX
        _watchdog = new Timer(_ => Environment.Exit(3), null, SelfExitMilliseconds, Timeout.Infinite);
    }

    internal static ChipProbeWindow? Launch(string[] arguments)
    {
        string Option(string name, string fallback)
        {
            var index = Array.IndexOf(arguments, name);
            return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : fallback;
        }
        var directory = Option("--out", "");
        if (directory.Length == 0) { Environment.Exit(64); return null; }
        Directory.CreateDirectory(directory);
        _logPath = Path.Combine(directory, "chip-probe.log");
        // This thread's windows only; it changes nothing for any other window or process.
        if (Option("--scale", "") == "100") ChipProbeNative.SetThreadDpiAwarenessContext(-1);
        var window = new ChipProbeWindow(directory, Option("--place", "left"), Option("--theme", "dark") != "light", arguments.Contains("--pictures"), Option("--via", ""), Option("--mark-candidate", ""));
        return window.ShowSilently() ? window : null;
    }

    private ChipProbeWindow(string directory, string place, bool dark, bool pictures, string via, string candidate)
    {
        _candidate = candidate;
        _via = via;
        _pictures = pictures;
        _out = directory;
        _place = place;
        _dark = dark;
        Title = "Composer chip probe (not FluentCode)";
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _guardTimer = DispatcherQueue.CreateTimer();
        _guardTimer.Interval = TimeSpan.FromMilliseconds(200);
        _guardTimer.Tick += OnGuardTick;
        Activated += OnActivated;

        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _root.Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20) : Windows.UI.Color.FromArgb(255, 0xF3, 0xF3, 0xF3));
        _reference.FontFamily = _editor.FontFamily;
        _reference.FontSize = _editor.FontSize;
        _stack.Children.Add(_reference);
        _editorHost.Children.Add(_editor);
        _stack.Children.Add(_editorHost);
        _stack.Children.Add(_plain);
        _root.Children.Add(_stack);
        Content = _root;

        // The production wiring of OpenCodeComposerView: brand icons, no online metadata here.
        OpenCodeComposerBitmapCache.SiteIcon = (link, isDark) => OpenCodeLinkChipView.CreateIcon(link, isDark);
        OpenCodeComposerBitmapCache.OnlineEnabled = () => OpenCodeLinkChipView.OnlineEnabled;
        OpenCodeComposerBitmapCache.IconOptions = () => OpenCodeLinkChipView.Monochrome.ToString();
        _editor.DocumentChanging += OnDocumentChanging;
        _editor.DocumentChanged += OnDocumentChanged;
        _root.Loaded += OnRootLoaded;
    }

    // ---- the conditions -------------------------------------------------------------------------------------------

    private bool ShowSilently()
    {
        var style = (long)ChipProbeNative.GetWindowLongPtr(_hwnd, ChipProbeNative.GwlExStyle);
        style = (style | ChipProbeNative.WsExNoActivate | ChipProbeNative.WsExToolWindow) & ~ChipProbeNative.WsExAppWindow & ~ChipProbeNative.WsExTopmost;
        ChipProbeNative.SetWindowLongPtr(_hwnd, ChipProbeNative.GwlExStyle, (nint)style);
        AppWindow.IsShownInSwitchers = false;
        // Outside the whole virtual screen, 800 pixels beyond its left or right edge. The nearest monitor decides the scale.
        var left = ChipProbeNative.GetSystemMetrics(76);
        var width = ChipProbeNative.GetSystemMetrics(78);
        const int windowWidth = 1100, windowHeight = 900, margin = 800;
        var x = _place == "right" ? left + width + margin : left - windowWidth - margin;
        if (_via.Split(',') is [var viaX, var viaY] && int.TryParse(viaX, out var atX) && int.TryParse(viaY, out var atY))
        {
            // Only a window that has never been shown may be over a monitor.
            if (ChipProbeNative.IsWindowVisible(_hwnd))
            {
                File.WriteAllText(_logPath, "NOT SHOWN: the window is visible before it was placed\n", Encoding.UTF8);
                Environment.Exit(4);
                return false;
            }
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(atX, atY, 400, 300));
            _viaDpi = ChipProbeNative.GetDpiForWindow(_hwnd);
        }
        for (var pass = 0; pass < 2; pass++) // A change of scale on the way resizes the window: place it twice.
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, 200, windowWidth, windowHeight));
        if (Violation(shown: false) is { } before)
        {
            File.WriteAllText(_logPath, "NOT SHOWN: " + before + "\n", Encoding.UTF8);
            Environment.Exit(4);
            return false;
        }
        ChipProbeNative.ShowWindow(_hwnd, ChipProbeNative.SwShowNoActivate);
        _guardTimer.Start();
        if (Violation(shown: true) is { } after)
        {
            ChipProbeNative.ShowWindow(_hwnd, ChipProbeNative.SwHide);
            File.WriteAllText(_logPath, "HIDDEN AGAIN: " + after + "\n", Encoding.UTF8);
            Environment.Exit(4);
            return false;
        }
        return true;
    }

    /// <summary>The first condition that does not hold, or null.</summary>
    private string? Violation(bool shown)
    {
        // In true pixels, whatever awareness this thread has.
        var awareness = ChipProbeNative.SetThreadDpiAwarenessContext(-4);
        try
        {
            if (!ChipProbeNative.GetWindowRect(_hwnd, out var rect)) return "window rectangle unreadable";
            if (ChipProbeNative.MonitorFromRect(ref rect, 0) != 0) return $"window ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) touches a monitor";
        }
        finally { if (awareness != 0) ChipProbeNative.SetThreadDpiAwarenessContext(awareness); }
        var style = (long)ChipProbeNative.GetWindowLongPtr(_hwnd, ChipProbeNative.GwlExStyle);
        if ((style & ChipProbeNative.WsExTopmost) != 0) return "window is topmost";
        if ((style & ChipProbeNative.WsExNoActivate) == 0 || (style & ChipProbeNative.WsExToolWindow) == 0 || (style & ChipProbeNative.WsExAppWindow) != 0)
            return $"window style 0x{style:X} is not a non-activating tool window";
        if (ChipProbeNative.GetForegroundWindow() == _hwnd) return "window is the foreground window";
        if (shown != ChipProbeNative.IsWindowVisible(_hwnd)) return shown ? "window did not show" : "window is visible before it was placed";
        return null;
    }

    private void Guard(string step)
    {
        if (Violation(shown: true) is not { } violation) return;
        ChipProbeNative.ShowWindow(_hwnd, ChipProbeNative.SwHide);
        Log($"CONDITION BROKEN at {step}: {violation}; window hidden, exiting");
        Environment.Exit(4);
    }

    private void OnGuardTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => Guard("timer");

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        ChipProbeNative.ShowWindow(_hwnd, ChipProbeNative.SwHide);
        Log("CONDITION BROKEN: the window was activated; window hidden, exiting");
        Environment.Exit(4);
    }

    // ---- log and captures -----------------------------------------------------------------------------------------

    private static void Log(string message) => File.AppendAllText(_logPath, $"{Clock.ElapsedMilliseconds,6} {message}\n", Encoding.UTF8);
    private static void Data(object value) => Log("DATA " + JsonSerializer.Serialize(value, Json));
    private static double[] A(Rect rect) => [rect.X, rect.Y, rect.Width, rect.Height];
    private static double[] A(Point point) => [point.X, point.Y];
    private double Scale => _root.XamlRoot.RasterizationScale;

    /// <summary>An element's box in device pixels of the captures (the root's top-left corner is 0,0).</summary>
    private double[] Pixels(FrameworkElement element)
    {
        var box = element.TransformToVisual(_root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return [box.X * Scale, box.Y * Scale, box.Width * Scale, box.Height * Scale];
    }

    private static T? Descendant<T>(DependencyObject parent, Func<T, bool>? match = null) where T : class
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T found && (match is null || match(found))) return found;
            if (Descendant(child, match) is { } deeper) return deeper;
        }
        return null;
    }

    private Task Idle()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ready.TrySetResult());
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private async Task Settle()
    {
        for (var pass = 0; pass < 3; pass++) await Idle();
        _root.UpdateLayout();
        await Task.Delay(120);
        await Idle();
    }

    /// <summary>
    /// The window as the desktop compositor draws it (PrintWindow with full content), in device pixels of the client
    /// area. This is the instrument: on a bitmap chip at 125% it shows the signature of the user's screenshot, a picture
    /// of one pixel per DIP magnified 1.25 times with linear filtering. XAML's own render of the tree
    /// (RenderTargetBitmap) does not show that signature for RichEdit content and is kept only as a second opinion.
    /// </summary>
    private async Task Capture(string name, bool renderTarget = false)
    {
        Guard("capture " + name);
        _root.UpdateLayout();
        await Task.Delay(80);
        int[]? printed = null, rendered = null;
        if (PrintClient(out var pixels, out var width, out var height))
        {
            await Save(name + "-pw", pixels, width, height);
            printed = [width, height];
        }
        if (renderTarget)
        {
            var target = new RenderTargetBitmap();
            await target.RenderAsync(_root);
            var buffer = await target.GetPixelsAsync();
            var bytes = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
            await Save(name + "-rtb", bytes, target.PixelWidth, target.PixelHeight);
            rendered = [target.PixelWidth, target.PixelHeight];
        }
        Data(new { kind = "capture", name, pw = printed, rtb = rendered });
    }

    private bool PrintClient(out byte[] pixels, out int width, out int height)
    {
        pixels = [];
        ChipProbeNative.GetClientRect(_hwnd, out var client);
        width = client.Right - client.Left;
        height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0) return false;
        var dc = ChipProbeNative.CreateCompatibleDC(0);
        var header = new ChipProbeNative.BITMAPINFOHEADER { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bitmap = ChipProbeNative.CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
        if (bitmap == 0) { ChipProbeNative.DeleteDC(dc); return false; }
        var previous = ChipProbeNative.SelectObject(dc, bitmap);
        var ok = ChipProbeNative.PrintWindow(_hwnd, dc, 1 | 2); // PW_CLIENTONLY | PW_RENDERFULLCONTENT
        if (ok)
        {
            pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        }
        ChipProbeNative.SelectObject(dc, previous);
        ChipProbeNative.DeleteObject(bitmap);
        ChipProbeNative.DeleteDC(dc);
        return ok;
    }

    /// <summary>name.png to look at; name.bgra (width, height as two little-endian ints, then BGRA rows) to measure.</summary>
    private async Task Save(string name, byte[] bgra, int width, int height)
    {
        using (var raw = File.Create(Path.Combine(_out, name + ".bgra")))
        {
            raw.Write(BitConverter.GetBytes(width));
            raw.Write(BitConverter.GetBytes(height));
            raw.Write(bgra, 0, width * height * 4);
        }
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        var png = new byte[(int)stream.Size];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(Path.Combine(_out, name + ".png"), png);
    }

    // ---- the controller boundary (a host double, as in the adapter fixture) ---------------------------------------

    private OpenCodeComposerSnapshot Snapshot() => new(new(_draft), _current, _selection, Array.Empty<AdapterAttachment>());

    private void OnDocumentChanging()
    {
        var next = _editor.Observation;
        if (next is null) return;
        _pending = _pending is { } first ? next with { Before = first.Before, IsValid = first.IsValid && next.IsValid } : next;
    }

    private void OnDocumentChanged()
    {
        var observation = _pending;
        _pending = null;
        if (observation is null) return;
        if (!observation.IsValid || !_current.SameContent(observation.Before))
        {
            Log("controller: invalid receipt " + _editor.NativeFailure);
            return;
        }
        _current = observation.Document;
        _selection = observation.Selection;
        _editor.ApplySnapshot(Snapshot());
    }

    private bool Rendered() => _editor.CanReparent && _editor.ReadStory() == _current.Story
        && _editor.ObjectMap.Select(x => x.Id).SequenceEqual(_current.Objects.Select(x => x.Token.Id));

    private async Task WaitRendered(string step)
    {
        for (var pass = 0; pass < 160 && !Rendered(); pass++) await Task.Delay(25);
        if (!Rendered()) throw new InvalidOperationException($"{step}: the editor did not reach the document (failure: {_editor.NativeFailure})");
        await Settle();
    }

    private async Task Install(OpenCodeComposerDocument document, string step)
    {
        _pending = null;
        _current = document;
        _selection = new OpenCodeComposerSelection(0, 0);
        _editor.ApplySnapshot(Snapshot());
        await WaitRendered(step);
    }

    private static OpenCodeComposerInlineToken Link(string url)
        => new(Guid.NewGuid(), OpenCodeComposerInlineKind.Link, url, OpenCodeLinkChipParser.Parse(url)!.Label);

    // ---- measurements ---------------------------------------------------------------------------------------------

    private const PointOptions Client = PointOptions.ClientCoordinates | PointOptions.Start | PointOptions.AllowOffClient;

    // A refused call is a finding, not the end of the run: it is logged as NaN.
    private static double[] PointOf(ITextRange range, VerticalCharacterAlignment vertical)
    {
        try
        {
            range.GetPoint(HorizontalCharacterAlignment.Left, vertical, Client, out var point);
            return A(point);
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { return [double.NaN, double.NaN]; }
    }

    private static double[] RectOf(ITextRange range)
    {
        try
        {
            range.GetRect(PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var rect, out _);
            return A(rect);
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { return [double.NaN, double.NaN, double.NaN, double.NaN]; }
    }

    private static int PositionAt(RichEditTextDocument document, Point point)
    {
        try { return document.GetRangeFromPoint(point, PointOptions.ClientCoordinates).StartPosition; }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { return -1; }
    }

    private static object Range(RichEditTextDocument document, int start, int length)
    {
        var range = document.GetRange(start, start + length);
        return new
        {
            start, length, rect = RectOf(range), top = PointOf(range, VerticalCharacterAlignment.Top),
            baseline = PointOf(range, VerticalCharacterAlignment.Baseline), bottom = PointOf(range, VerticalCharacterAlignment.Bottom),
        };
    }

    /// <summary>Everything TOM and XAML say about where things are, for one state of the production editor.</summary>
    private void Geometry(string name, IEnumerable<(int Start, int Length)> texts)
    {
        var scroller = Descendant<ScrollViewer>(_editor)!;
        var presenter = Descendant<ScrollContentPresenter>(scroller)!;
        var document = _editor.Document;
        var story = _editor.ReadStory();
        var pictures = OpenCodeComposerNativeGeometry.PicturePositions(story);
        // Side finding 2 of the diagnosis: which coordinates do the point queries take once the box is scrolled?
        var hits = new List<object>();
        var origin = presenter.TransformToVisual(_editor).TransformPoint(new Point(0, 0));
        foreach (var position in pictures)
        {
            var rect = RectOf(document.GetRange(position, position + 1));
            if (!double.IsFinite(rect[0])) continue;
            var centre = new Point(rect[0] + rect[2] / 2, rect[1] + rect[3] / 2);
            var asViewport = new Point(centre.X, centre.Y - scroller.VerticalOffset);
            hits.Add(new
            {
                position,
                tomPoint = A(centre),
                fromTomPoint = PositionAt(document, centre),
                fromViewportPoint = PositionAt(document, asViewport),
                // The production hit test takes a point of the editor control, as a pointer event gives it.
                hitTokenAtTomPoint = _editor.HitToken(new Point(origin.X + centre.X, origin.Y + centre.Y))?.Id == IdAt(position),
                hitTokenAtViewportPoint = _editor.HitToken(new Point(origin.X + asViewport.X, origin.Y + asViewport.Y))?.Id == IdAt(position),
            });
        }
        Data(new
        {
            kind = "geometry", name, scale = Scale, story = story.Replace('\n', '|').Replace(OpenCodeComposerDocument.ObjectCharacter, '#'),
            editor = Pixels(_editor), viewport = Pixels(presenter), reference = Pixels(_reference),
            transcriptChip = _transcriptChip is null ? null : Pixels(_transcriptChip),
            transcriptLabel = _transcriptChip is not null && Descendant<TextBlock>(_transcriptChip, text => text.Text.Length > 1) is { } label ? Pixels(label) : null,
            verticalOffset = scroller.VerticalOffset, scrollableHeight = scroller.ScrollableHeight, extentHeight = scroller.ExtentHeight,
            viewportHeight = scroller.ViewportHeight, horizontalOffset = scroller.HorizontalOffset,
            storyTop = PointOf(document.GetRange(0, 0), VerticalCharacterAlignment.Top),
            pictures = pictures.Select(position => Range(document, position, 1)).ToArray(),
            texts = texts.Select(text => Range(document, text.Start, text.Length)).ToArray(),
            hits,
            lineHeight = _editor.LineMetrics.Height, lineBaseline = _editor.LineMetrics.Baseline, fontSize = _editor.FontSize,
            selection = new[] { document.Selection.StartPosition, document.Selection.EndPosition }, selectionOptions = (int)document.Selection.Options,
            focusState = _editor.FocusState.ToString(),
#if CHIP_OVERLAY
            // The live layer: each chip's box in DIPs of the text viewport, to compare with its picture above.
            live = _editor.LiveChips, layerFailure = _editor.ChipLayerFailure, layerReads = _editor.ChipLayerReads,
            chips = _editor.LiveChipBoxes.Select(chip => new { position = chip.Position, box = A(chip.Box), shown = chip.Shown, selected = chip.Selected }).ToArray(),
#endif
        });
    }

    private static string Hex(Brush? brush)
        => brush is SolidColorBrush solid ? $"#{solid.Color.A:X2}{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}" : brush?.GetType().Name ?? "none";

    private static void Collect<T>(DependencyObject parent, List<T> found) where T : class
    {
        if (parent is T match) found.Add(match);
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) Collect(VisualTreeHelper.GetChild(parent, index), found);
    }

    /// <summary>The colour of the first glyph icon in an element, or else of its first path.</summary>
    private static string IconColour(DependencyObject? parent)
    {
        if (parent is null) return "none";
        var glyphs = new List<FontIcon>();
        Collect(parent, glyphs);
        if (glyphs.Count != 0) return Hex(glyphs[0].Foreground);
        var paths = new List<Microsoft.UI.Xaml.Shapes.Path>();
        Collect(parent, paths);
        return paths.Count != 0 ? Hex(paths[0].Fill) : "none";
    }

    /// <summary>
    /// The colours chips and their icons have in the tree, beside the three themes that can disagree: the element's (what
    /// the user sees around the chip), the application's (fixed when the process starts) and Windows' at this moment.
    /// </summary>
    private async Task Themes(string name)
    {
        object Chip(Control? chip) => new { fill = Hex(chip?.Background), stroke = Hex(chip?.BorderBrush), icon = IconColour(chip) };
        // The fill under the pointer, without a pointer: the button is put into that visual state and back.
        var hover = "none";
        if (_globeChip is { } button)
        {
            VisualStateManager.GoToState(button, "PointerOver", false);
            await Idle();
            await Task.Delay(60);
            var presenters = new List<ContentPresenter>();
            Collect(button, presenters);
            if (presenters.Count != 0) hover = Hex(presenters[0].Background);
            VisualStateManager.GoToState(button, "Normal", false);
            await Idle();
        }
        var composer = new List<FontIcon>();
        Collect(_editor, composer);
        Data(new
        {
            kind = "theme", name, element = _root.ActualTheme.ToString(), application = Application.Current.RequestedTheme.ToString(),
            windowsAppsUseLightTheme = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", null),
            elementOutsideAnyTree = new Border().ActualTheme.ToString(), highContrast = OpenCodeLinkChipView.HighContrast,
            globeChipUnderThePointer = hover, globeChip = Chip(_globeChip), laptopChip = Chip(_transcriptChip as Control), chipBuiltForTheOtherTheme = Chip(_wrongFlagChip),
            attachmentChip = new { fill = Hex(_attachmentChip?.Background), stroke = Hex(_attachmentChip?.BorderBrush), icon = IconColour(_attachmentChip) },
            monochromeGlobeIcon = IconColour(_monochromeGlobe), monochromeStateIcon = IconColour(_monochromeState),
            composerIcons = composer.GroupBy(icon => (icon.Glyph == "\uE774" ? "globe " : icon.Glyph == "\uE7F8" ? "laptop " : "other ") + Hex(icon.Foreground))
                .Select(group => group.Key + " x" + group.Count()).ToArray(),
            composerLive = _editor.LiveChips,
        });
    }

    private Guid? IdAt(int position)
    {
        foreach (var item in _editor.ObjectMap)
            if (item.Position == position) return item.Id;
        return null;
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs args)
    {
        if (_started) return;
        _started = true;
        try
        {
            await Settle();
            ChipProbeNative.GetWindowRect(_hwnd, out var rect);
            // The log starts with the scale the window actually got.
            File.WriteAllText(_logPath, FormattableString.Invariant(
                $"scale={Scale} dpi={ChipProbeNative.GetDpiForWindow(_hwnd)} place={_place} theme={(_dark ? "dark" : "light")} overlay={Overlay} via={(_via.Length == 0 ? "none" : _via)} dpi-there={_viaDpi} window=({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) on-monitor=no activated=no topmost=no\n"),
                Encoding.UTF8);
            Guard("start");
            await Run();
            Guard("end");
            Log("DONE");
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            Log("FATAL " + error);
            Environment.Exit(2);
        }
    }

#if CHIP_OVERLAY
    private const string Overlay = "built";
#else
    private const string Overlay = "not built";
#endif

    private async Task Run()
    {
        var localhost = OpenCodeLinkChipParser.Parse("http://localhost:8922")!;
        _transcriptChip = OpenCodeLinkChipView.CreateTranscriptChip(localhost, _dark);
        _transcriptChip.HorizontalAlignment = HorizontalAlignment.Left;
        _stack.Children.Insert(1, _transcriptChip);
        // The conversation's chips beside it: an ordinary site (globe), one built with the flag of the other theme, as a
        // message rendered before it is in the tree gets it when the application's theme is not the window's, an
        // attachment chip, and with monochrome icons a bare globe and a state icon.
        var ordinary = OpenCodeLinkChipParser.Parse("https://linux.do/latest")!;
        _globeChip = OpenCodeLinkChipView.CreateTranscriptChip(ordinary, _dark);
        _wrongFlagChip = OpenCodeLinkChipView.CreateTranscriptChip(ordinary, !_dark);
        _attachmentChip = OpenCodeLinkChipView.CreateAttachmentChip(1, false, _dark);
        var colours = new FluentCode.Services.Configuration.AdapterLinkChips { MonochromeIcons = true };
        FluentCode.Services.Configuration.AppServices.Settings.Current = new() { LinkChips = colours };
        _monochromeGlobe = OpenCodeLinkChipView.CreateIcon(ordinary, _dark);
        _monochromeState = OpenCodeLinkChipView.CreateStateIcon(FluentCode.Services.LinkChips.OpenCodeLinkState.Open, OpenCodeLinkKind.Issue, _dark);
        colours.MonochromeIcons = false;
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var element in new FrameworkElement[] { _globeChip, _wrongFlagChip, _attachmentChip, _monochromeGlobe, _monochromeState }) themeRow.Children.Add(element);
        _stack.Children.Add(themeRow);
        await Settle();
        Log($"editor font={_editor.FontFamily.Source} size={_editor.FontSize} textScale={_editor.TextScale} line={_editor.LineMetrics.Height} baseline={_editor.LineMetrics.Baseline}");
#if CHIP_OVERLAY
        if (_pictures) _editor.FailChipLayer("the probe asked for pictures");
        Log($"chips live={_editor.LiveChips} failure={_editor.ChipLayerFailure}");
#endif

        // 1. At rest: two chips between text, and the same words as text of the editor itself on the second line.
        var a = Link("http://localhost:8922");
        var b = Link("https://linux.do/latest");
        var rest = OpenCodeComposerDocument.Text("HHHHHHHHHH\nlocalhost:8922 linux.do/latest HHHH").InsertToken(4, 0, a).InsertToken(9, 0, b);
        await Install(rest, "rest");
        var restTexts = new[] { (0, 4), (5, 4), (10, 2), (13, 30), (44, 4) };
        Geometry("rest", restTexts);
        await Capture("rest", renderTarget: true);

        // 2. Text typed natively before the chips: the native story is ahead of the model until the controller accepts.
        _editor.Document.Selection.SetRange(0, 0);
        _editor.Document.Selection.TypeText("ab");
        Geometry("typed-before-accept", [(0, 6), (7, 4)]);
        await WaitRendered("typed");
        Geometry("typed", [(0, 6), (7, 4), (12, 2), (15, 30), (46, 4)]);
        await Capture("typed");

        // 2b. A composition as the input method runs it, without one: the editor is told that a composition began, text
        //     appears natively before the chips and the model is not told. Then the composition ends.
        _editor.Document.Selection.SetRange(1, 1);
        _editor.BeginNativeComposition();
        _editor.Document.Selection.TypeText("nihao");
        Geometry("composing", [(0, 11), (12, 4)]);
        await Settle();
        Geometry("composing-settled", [(0, 11), (12, 4)]);
        await Capture("composing");
        _editor.EndNativeComposition();
        await WaitRendered("composed");
        Geometry("composed", [(0, 11), (12, 4)]);

        // 3. A narrower box: the line wraps and the chips move.
        _editorHost.Width = 300;
        await Settle();
        Geometry("narrow", [(0, 6), (7, 4), (12, 2), (15, 30), (46, 4)]);
        await Capture("narrow");
        _editorHost.Width = 640;
        await Settle();

        // 4. Nine lines in a box that shows six: scrolled by whole and by fractional device pixels.
        var runs = new List<OpenCodeComposerRun>();
        for (var line = 0; line < 9; line++)
        {
            runs.Add(new OpenCodeComposerTextRun((line == 0 ? "" : "HH\n") + "HHHH"));
            runs.Add(Link(line % 2 == 0 ? "http://localhost:8922" : "https://linux.do/latest"));
        }
        runs.Add(new OpenCodeComposerTextRun("HH"));
        await Install(OpenCodeComposerDocument.Empty.Replace(0, 0, runs), "lines");
        var lineTexts = Enumerable.Range(0, 9).Select(line => (line * 8, 4)).ToArray();
        var scroller = Descendant<ScrollViewer>(_editor)!;
        foreach (var offset in new[] { 0d, 1, 2, 3, 4, 19, 38, 47.6, 1000 })
        {
            scroller.ChangeView(null, offset, null, true);
            await Settle();
            var name = FormattableString.Invariant($"scroll-{offset:0.#}");
            Geometry(name, lineTexts);
            await Capture(name, renderTarget: offset is 38);
        }
        scroller.ChangeView(null, 0, null, true);
        await Settle();

        // 4b. Other font sizes: is the baseline RichEdit draws on a whole DIP, as TOM reports it, or a fraction?
        foreach (var fontSize in new[] { 16d, 18, 13 })
        {
            _editor.FontSize = fontSize;
            await WaitRendered("font " + fontSize);
            var name = FormattableString.Invariant($"font-{fontSize:0}");
            Geometry(name, lineTexts);
            await Capture(name);
        }
        _editor.FontSize = 14;
        await WaitRendered("font 14");
        // The chips of size 14 are cached, so that render completed inside the property change, before XAML gave RichEdit
        // the new default character format: the text kept size 13. Writing the document again uses the new format.
        var lines = _current;
        await Install(OpenCodeComposerDocument.Text("H"), "reset");
        await Install(lines, "lines again");

        // 5a. A selection in an editor without focus: RichEdit hides it. Are the pictures inside it drawn as usual?
        _editor.Document.Selection.SetRange(0, 20);
        await Settle();
        Geometry("selected-hidden", lineTexts);
        await Capture("selected-hidden");

        // 5. Selected chips as the editor shows them today. The window never has focus, so the colour for a selection
        //    without focus is set, for this fixture only, to the colour of a focused selection.
        _editor.SelectionHighlightColorWhenNotFocused = _editor.SelectionHighlightColor;
        await Settle();
        Geometry("selected", lineTexts);
        await Capture("selected");
        _editor.Document.Selection.SetRange(0, 0);
        await Settle();

        // 6. A plain RichEditBox: text, a transparent 1x1 picture stretched to a chip's box, an opaque chip picture, and a
        //    transparent picture of full size; first unselected, then all selected.
        var picture = await OpenCodeComposerBitmapCache.GetAsync(_editor, a, null);
        var size = OpenCodeComposerNativeGeometry.ImageSize(picture.Width, picture.Height, picture.Ascent);
        _plain.SelectionHighlightColorWhenNotFocused = _plain.SelectionHighlightColor;
        _plain.Document.SetText(TextSetOptions.None, "HHHHHHHHHHHHHHHH");
        var format = _plain.Document.GetDefaultParagraphFormat();
        format.SetLineSpacing(LineSpacingRule.Exactly, OpenCodeComposerNativeGeometry.ParagraphSpacing(_editor.LineMetrics.Height, 1));
        _plain.Document.SetDefaultParagraphFormat(format);
        _plain.Document.GetRange(0, 17).ParagraphFormat = format;
        var full = new byte[size.Width * size.Height * 4];
        foreach (var (position, png) in new[] { (12, await Encode(full, size.Width, size.Height)), (8, picture.Png), (4, OpenCodeComposerNativeGeometry.TransparentPicture) })
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream)) { writer.WriteBytes(png); await writer.StoreAsync(); writer.DetachStream(); }
            stream.Seek(0);
            _plain.Document.GetRange(position, position).InsertImage(size.Width, size.Height, size.Ascent, VerticalCharacterAlignment.Baseline, "picture", stream);
        }
        await Settle();
        PlainGeometry("plain");
        await Capture("plain");
        _plain.Document.Selection.SetRange(0, 19);
        await Settle();
        PlainGeometry("plain-selected");
        await Capture("plain-selected");

        // 6a. The brand marks, which are path strings XAML parses when a chip is built: does each one build, and what does
        //     it look like? In the input box as chips, and once large, straight from the production icon factory.
        var marks = new[] { "https://github.com/cli/cli", "https://gitlab.com/gitlab-org/gitlab", "https://gitee.com/mindspore/docs", "https://codeberg.org/forgejo/forgejo" };
        var large = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Left };
        var icons = new List<object>();
        var markRuns = new List<OpenCodeComposerRun> { new OpenCodeComposerTextRun("HH") };
        foreach (var url in marks)
        {
            var link = OpenCodeLinkChipParser.Parse(url)!;
            string? error = null;
            string type = "";
            double[]? bounds = null;
            try
            {
                var icon = OpenCodeLinkChipView.CreateIcon(link, _dark);
                type = icon.GetType().Name;
                if (icon is Microsoft.UI.Xaml.Shapes.Path path) bounds = A(path.Data.Bounds);
                large.Children.Add(new Viewbox { Width = 96, Height = 96, Child = icon });
            }
            catch (Exception failure) // Whatever the parser throws is the finding.
            {
                error = $"{failure.GetType().Name} 0x{failure.HResult:X8} {failure.Message}";
                large.Children.Add(new Border { Width = 96, Height = 96 });
            }
            icons.Add(new { url, site = link.Site.ToString(), label = link.Label, icon = type, bounds, error });
            markRuns.Add(Link(url));
            markRuns.Add(new OpenCodeComposerTextRun(" "));
        }
        markRuns.Add(new OpenCodeComposerTextRun("HH"));
        if (_candidate.Length != 0)
        {
            string? error = null;
            double[]? bounds = null;
            try
            {
                var shape = new Microsoft.UI.Xaml.Shapes.Path { Fill = _reference.Foreground, Stretch = Stretch.Uniform, Width = 14, Height = 14 };
                shape.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), File.ReadAllText(_candidate).Trim());
                bounds = A(shape.Data.Bounds);
                large.Children.Add(new Viewbox { Width = 96, Height = 96, Child = shape });
            }
            catch (Exception failure) { error = $"{failure.GetType().Name} 0x{failure.HResult:X8} {failure.Message}"; }
            icons.Add(new { url = "candidate " + System.IO.Path.GetFileName(_candidate), site = "", label = "", icon = "Path", bounds, error });
        }
        _stack.Children.Add(large);
        string? renderError = null;
        try { await Install(OpenCodeComposerDocument.Empty.Replace(0, 0, markRuns), "marks"); }
        catch (InvalidOperationException failure) { renderError = failure.Message; }
        await Settle();
        // A chip that cannot be built is turned into plain text by the editor: fewer objects than links.
        Data(new { kind = "marks", icons, links = marks.Length, objects = _current.Objects.Count, pictures = OpenCodeComposerNativeGeometry.PicturePositions(_editor.ReadStory()).Length,
            nativeFailure = _editor.NativeFailure, renderError, large = Pixels(large), monochrome = OpenCodeLinkChipView.Monochrome });
        Geometry("marks", [(0, 2)]);
        await Capture("marks");
        _stack.Children.Remove(large);
        await Install(lines, "lines after the marks");

#if CHIP_OVERLAY
        // 6b. An input box without chips: the layer must not read the document, whatever happens in the box.
        if (_editor.LiveChips)
        {
            await Install(OpenCodeComposerDocument.Text("plain text\nsecond line\n3\n4\n5\n6\n7\n8\n9"), "no chips");
            var before = _editor.ChipLayerReads;
            _editor.Document.Selection.SetRange(0, 0);
            _editor.Document.Selection.TypeText("typed ");
            await WaitRendered("no chips typed");
            _editor.Document.Selection.SetRange(2, 9);
            scroller.ChangeView(null, 30, null, true);
            _editorHost.Width = 500;
            await Settle();
            _editorHost.Width = 640;
            await Settle();
            Geometry("no-chips", [(0, 16), (17, 11)]);
            await Capture("no-chips");
            Data(new { kind = "no-chips", readsBefore = before, readsAfter = _editor.ChipLayerReads, live = _editor.LiveChips, layerFailure = _editor.ChipLayerFailure, chips = _editor.LiveChipBoxes.Count });
            // The last chip deleted natively: hidden at once, gone from the layer once the edit is accepted.
            await Install(OpenCodeComposerDocument.Text("ab").InsertToken(1, 0, a), "one chip");
            var placed = _editor.LiveChipBoxes.Count(chip => chip.Shown);
            _editor.Document.Selection.SetRange(1, 1);
            _editor.Document.Selection.Delete(TextRangeUnit.Character, 1);
            var atOnce = _editor.LiveChipBoxes.Count(chip => chip.Shown);
            await WaitRendered("chip deleted");
            var reads = _editor.ChipLayerReads;
            _editor.Document.Selection.SetRange(0, 1);
            await Settle();
            Data(new { kind = "last-chip-deleted", placed, shownAtOnce = atOnce, story = _editor.ReadStory(), readsAfterAccept = reads, readsLater = _editor.ChipLayerReads, live = _editor.LiveChips, layerFailure = _editor.ChipLayerFailure });
            await Capture("last-chip-deleted");
            await Install(lines, "lines once more");
        }

        // 6c. The window's theme changes while the process runs, as it does when Windows switches between dark and light
        //     and the application follows: which chips take the new theme? Then back again.
        await Themes("built");
        _root.RequestedTheme = _dark ? ElementTheme.Light : ElementTheme.Dark;
        await Settle();
        await WaitRendered("theme changed");
        await Themes("after the theme changed");
        await Capture("theme-changed");
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        await Settle();
        await WaitRendered("theme back");
        await Themes("after the theme changed back");

        // 7. The layer ends while chips are on screen: the editor must show opaque pictures again, with nothing missing.
        if (_editor.LiveChips)
        {
            _editor.FailChipLayer("the probe ended the layer");
            // Logged in the same turn: the chips are still placed. No capture here: a capture waits for a frame, and by then
            // the pictures are written (the write and the removal of the chips are one synchronous block, so one frame).
            Geometry("fallback-at-once", lineTexts);
            await WaitRendered("fallback");
            Geometry("fallback", lineTexts);
            await Capture("fallback");
        }
#endif
    }

    private void PlainGeometry(string name)
    {
        var presenter = Descendant<ScrollContentPresenter>(_plain)!;
        _plain.Document.GetText(TextGetOptions.None, out var story);
        Data(new
        {
            kind = "plain", name, scale = Scale, story = story.Replace('\r', '|').Replace(OpenCodeComposerDocument.ObjectCharacter, '#'),
            viewport = Pixels(presenter), editor = Pixels(_plain),
            pictures = OpenCodeComposerNativeGeometry.PicturePositions(story).Select(position => Range(_plain.Document, position, 1)).ToArray(),
            texts = new[] { Range(_plain.Document, 0, 4), Range(_plain.Document, 5, 4) },
            highlight = _plain.SelectionHighlightColor is { } brush ? new int[] { brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B } : null,
        });
    }

    private static async Task<byte[]> Encode(byte[] bgra, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        var png = new byte[(int)stream.Size];
        reader.ReadBytes(png);
        return png;
    }
}

/// <summary>Window queries, one non-activating show, and a capture of the probe's own window. No input, no focus, no clipboard.</summary>
internal static class ChipProbeNative
{
    internal const int GwlExStyle = -20;
    internal const long WsExTopmost = 0x8, WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsExNoActivate = 0x08000000;
    internal const int SwHide = 0, SwShowNoActivate = 4;
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct BITMAPINFOHEADER
    {
        internal uint Size; internal int Width, Height; internal ushort Planes, BitCount; internal uint Compression, SizeImage;
        internal int XPelsPerMeter, YPelsPerMeter; internal uint ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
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
}
