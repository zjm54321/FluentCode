using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// The same native editor/adapter in both composer surfaces. Native positions are UTF-16 with one position
/// per image. Text/selection projections are raw send text for existing page commands, never label-to-URL spans.
/// </summary>
public sealed partial class OpenCodeComposerEditor : RichEditBox
{
    private OpenCodeComposerDocument _model = OpenCodeComposerDocument.Empty;
    private OpenCodeComposerDocument _native = OpenCodeComposerDocument.Empty;
    private OpenCodeComposerDocument _approved = OpenCodeComposerDocument.Empty;
    private OpenCodeComposerSelection _selection;
    private OpenCodeComposerSelection _before;
    private OpenCodeComposerDocument? _imeBefore;
    private OpenCodeComposerSelection _imeSelection;
    private OpenCodeComposerDocumentObservation? _observation;
    private IReadOnlyDictionary<Guid, byte[]> _thumbnails = new Dictionary<Guid, byte[]>();
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher;
    private readonly UISettings _settings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private long _revision;
    private long _renderVersion;
    private long _compositionVersion;
    private long _colorsVersion;
    private int _writing;
    private int _renderJobs;
    private bool _loaded;
    private bool _composing;
    private bool _compositionEnded;
    private bool _armed;
    private bool _requestedReadOnly;
    private Guid _draft;
    private OpenCodeComposerToken _appliedToken;
    private string _nativeStyle = "";
    private OpenCodeComposerDocument? _renderRequested;
    private string _requestedStyle = "";
    private bool _restoreFocus;
    private bool _restoreSelectionPending;
    private char? _pendingHighSurrogate;
    private ScrollViewer? _contentScroller;
    private TextBlock? _placeholder;
    private double _lastContentHeight;
    private double _lastCompactHeight;
    private (string Font, double Size, double Scale, OpenCodeComposerLineMetrics Metrics)? _lineMetricsCache;
    private bool NativeBehindModel => !_native.SameContent(_model) || ReadStory() != _model.Story;
    internal bool NativeLayoutPending => NativeBehindModel || _renderJobs != 0;
    internal event Action<CharacterReceivedRoutedEventArgs>? PreviewCharacterReceived;
    private bool CanEditModel => !_composing && !_requestedReadOnly && NativeFailure is null;
    internal event Action? DocumentChanging;
    internal event Action? DocumentChanged;
    internal event Action<bool>? UndoRequested;
    internal event Action<OpenCodeComposerEditor, DataPackageView>? SpecialPasteRequested;
    internal event Action? NativeLayoutReady;
    internal event Action? ReparentCompleted;
    internal Func<bool>? PrepareModelOperation { get; set; }
    /// <summary>What a session chip pasted here shows (the title, else the short id); null where sessions cannot be opened.</summary>
    internal Func<string, string?>? SessionLabel { get; set; }
    internal OpenCodeComposerDocument ModelDocument => _model;
    internal long NativeMeasurementVersion { get; private set; }
    internal double NativeMeasurementWidth => _contentScroller?.ViewportWidth ?? 0;
    internal OpenCodeComposerDocumentObservation? Observation => _observation;
    internal OpenCodeComposerSelection NativeSelection => _selection;
    internal IReadOnlyList<(int Position, Guid Id)> ObjectMap { get; private set; } = Array.Empty<(int, Guid)>();
    internal bool IsComposing => _composing;
    internal bool CanReparent => IsLoaded && !_composing && _observation is null && _renderJobs == 0
        && NativeFailure is null && _native.SameContent(_model) && ReadStory() == _model.Story;
    internal bool ModelCanUndo { get; set; }
    internal bool ModelCanRedo { get; set; }
    internal string? NativeFailure { get; private set; }

    public OpenCodeComposerEditor()
    {
        _dispatcher = DispatcherQueue;
        DefaultStyleKey = typeof(RichEditBox);
        // A subclass does not receive WinUI's implicit RichEditBox style. Select the SAME modern
        // TextControl resources as the old stock TextBox, rather than the legacy fallback template.
        Style = (Style)Application.Current.Resources["DefaultRichEditBoxStyle"];
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Hidden);
        Document.UndoLimit = 0;
        AllowDrop = false;
        CanDrag = false;
        InitializeChipPointerInput();
        DragStarting += (_, args) => args.Cancel = true;
        DragOver += (_, args) => { args.AcceptedOperation = DataPackageOperation.None; args.Handled = true; };
        Drop += (_, args) => { args.AcceptedOperation = DataPackageOperation.None; args.Handled = true; };
        Paste += (_, args) => { args.Handled = true; RequestPaste(); }; // No deferral: native rich paste is ALWAYS consumed now.
        CopyingToClipboard += (_, args) => { args.Handled = true; TryCopySelection(); };
        CuttingToClipboard += (_, args) => { args.Handled = true; CutSelectionToClipboard(); };
        PreviewKeyDown += OnPreviewKey;
        KeyDown += (_, _) => CaptureBefore();
        KeyUp += (_, _) => { _armed = false; CaptureBefore(); };
        SelectionChanged += (_, _) =>
        {
            if (_writing != 0 || _composing || !_native.SameContent(_model)) return;
            // RichEdit can move the selection during its edit notification. Verify the story once
            // against the accepted native document before trusting coordinates for the next receipt.
            if (ReadStory() != _native.Story) return;
            _selection = ReadSelection();
            if (!_armed) _before = _selection;
        };
        TextChanging += (_, args) =>
        {
            if (_writing != 0 || _composing) return;
            if (!args.IsContentChanging) { QueueChipGeometryCheck(); return; }
            ObserveNative(_native, _before);
        };
        TextChanged += (_, _) => { if (_writing == 0 && !_composing) DocumentChanged?.Invoke(); };
        TextCompositionStarted += (_, _) => BeginNativeComposition();
        TextCompositionEnded += (_, _) => EndNativeComposition();
        Loaded += (_, _) =>
        {
            EnsureLoadedSubscriptions();
            QueueNativeRender();
            RestoreReparentedFocus();
        };
        Unloaded += (_, _) =>
        {
            // WinUI can deliver the old host's Unloaded AFTER a reinsert/Loaded in another live panel.
            // Such a notification must not strand a live editor or revoke its new host's subscriptions.
            if (Parent is FrameworkElement { IsLoaded: true }) return;
            _loaded = false;
            _renderVersion++;
            _compositionVersion++;
            _composing = false;
            _compositionEnded = false;
            _imeBefore = null;
            _settings.TextScaleFactorChanged -= OnTextScaleChanged;
            _settings.ColorValuesChanged -= OnColorsChanged;
            if (XamlRoot is { } root) root.Changed -= OnRootChanged;
        };
        ActualThemeChanged += (_, _) => QueueNativeRender();
        LayoutUpdated += (_, _) => { if (_restoreSelectionPending) RestoreReparentedFocus(); };
        RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => QueueNativeRender());
        RegisterPropertyChangedCallback(FontFamilyProperty, (_, _) => QueueNativeRender());
        RegisterPropertyChangedCallback(IsTextScaleFactorEnabledProperty, (_, _) => QueueNativeRender());
        InitializeChipLayer();
    }

    protected override void OnCharacterReceived(CharacterReceivedRoutedEventArgs args)
    {
        // The RichEdit class handler consumes ordinary CharacterReceived before instance handlers.
        // Offer page-owned literal intents (notably !) BEFORE that native insertion, not after it.
        if (!_composing) PreviewCharacterReceived?.Invoke(args);
        if (args.Handled) return;
        if (CanEditModel && (NativeBehindModel || _pendingHighSurrogate is not null))
        {
            var code = (int)args.Character;
            if (code >= 32 || code is '\r' or '\n')
            {
                args.Handled = true;
                string text;
                if (code > char.MaxValue) text = char.ConvertFromUtf32(code);
                else if (char.IsHighSurrogate((char)code)) { _pendingHighSurrogate = (char)code; return; }
                else text = _pendingHighSurrogate is { } high && char.IsLowSurrogate((char)code)
                    ? new string(new[] { high, (char)code }) : ((char)code).ToString();
                _pendingHighSurrogate = null;
                ReplaceSelection(text);
                return;
            }
        }
        CaptureBefore(arm: true);
        base.OnCharacterReceived(args);
    }

    protected override void OnApplyTemplate()
    {
        if (_contentScroller is { } oldScroller)
        {
            oldScroller.ContextRequested -= OnChipContextRequested;
            oldScroller.ViewChanged -= OnChipLayerView;
        }
        base.OnApplyTemplate();
        _contentScroller = GetTemplateChild("ContentElement") as ScrollViewer;
        if (_contentScroller is { } scroller)
        {
            scroller.ContextRequested += OnChipContextRequested;
            scroller.ViewChanged += OnChipLayerView;
        }
        _placeholder = GetTemplateChild("PlaceholderTextContentPresenter") as TextBlock;
        AttachChipLayer();
        try { UpdateLineMetrics(); }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { ReportNativeBoundary("template metrics", error); }
    }

    internal OpenCodeComposerLineMetrics LineMetrics
    {
        get
        {
            var family = FontFamily;
            var size = FontSize;
            var scale = EffectiveTextScale;
            if (_lineMetricsCache is { } cached && cached.Font == family.Source && cached.Size == size && cached.Scale == scale)
                return cached.Metrics;
            var metrics = OpenCodeComposerLineMetrics.Measure(family, size, scale);
            _lineMetricsCache = (family.Source, size, scale, metrics);
            return metrics;
        }
    }

    private void UpdateLineMetrics()
    {
        if (_composing) return; // Never change TOM formatting inside a TSF composition.
        var line = LineMetrics;
        // TOM linear spacing is in points (72/in), not the DIPs (96/in) used by XAML/InsertImage.
        // RichEdit applies text scaling itself, so store the unscaled paragraph metric.
        var scale = EffectiveTextScale;
        var spacing = OpenCodeComposerNativeGeometry.ParagraphSpacing(line.Height, scale);
        // TOM rejects formatting on a read-only RichEditBox with E_ACCESSDENIED (e.g. composer locked while
        // disconnected). Formatting is not user input, so lift read-only for this synchronous call only and
        // restore the exact previous value (callers may already hold it unlocked for a guarded patch).
        var wasReadOnly = base.IsReadOnly;
        try
        {
            if (wasReadOnly) base.IsReadOnly = false;
            var format = Document.GetDefaultParagraphFormat();
            format.SetLineSpacing(LineSpacingRule.Exactly, spacing);
            format.SpaceBefore = 0;
            format.SpaceAfter = 0;
            Document.SetDefaultParagraphFormat(format);
            Document.GetRange(0, ReadStory().Length + 1).ParagraphFormat = format;
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            ReportNativeBoundary("paragraph metrics", error); // Keep native default spacing; text remains editable.
        }
        finally
        {
            if (wasReadOnly) base.IsReadOnly = true;
        }
        if (_placeholder is { } placeholder)
        {
            placeholder.LineHeight = line.Height / scale;
            placeholder.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            placeholder.TextWrapping = TextWrapping.NoWrap;
        }
    }

    // Raw-text compatibility is a derived projection. The immutable document is the only token authority.
    public string Text
    {
        get
        {
            if (!_composing || _imeBefore is not { } before) return _model.RawText;
            // Read-only recovery can capture visible TSF preedit without publishing/mutating the document.
            var story = ReadStory();
            if (OpenCodeComposerEditReceipt.TryCreate(before.Story, story, _imeSelection, ReadSelection(), out var receipt)
                && receipt.TryApply(before, story, out var preview)) return preview.RawText;
            Document.GetText(TextGetOptions.UseObjectText, out var visible);
            return OpenCodeComposerDocument.Normalize(visible); // Readable recovery only; never guessed token authority.
        }
        set
        {
            if (_composing || value == Text) return;
            var next = OpenCodeComposerDocument.Text(value).WithHighWater(_model.ImageHighWater);
            StageDocument(next, new(next.Length, next.Length));
        }
    }
    public int SelectionStart { get => _model.TextOffset(_selection.Start); set => Select(value, SelectionLength); }
    public int SelectionLength { get => _model.TextOffset(_selection.End) - SelectionStart; set => Select(SelectionStart, value); }
    public string SelectedText
    {
        get => _model.Serialize(_selection.Start, _selection.End - _selection.Start).Text;
        set => ReplaceSelection(value);
    }
    public bool CanUndo => ModelCanUndo;
    public bool CanRedo => ModelCanRedo;
    public new bool IsReadOnly
    {
        get => base.IsReadOnly;
        set { _requestedReadOnly = value; RefreshReadOnly(); }
    }
    private void RefreshReadOnly() => base.IsReadOnly = _requestedReadOnly || NativeFailure is not null || NativeBehindModel;
    public void Undo() { if (CanEditModel) UndoRequested?.Invoke(false); }
    public void Redo() { if (CanEditModel) UndoRequested?.Invoke(true); }
    public void Select(int start, int length)
    {
        var textLength = Text.Length;
        start = Math.Clamp(start, 0, textLength);
        var end = Math.Clamp(start + Math.Max(0, length), start, textLength);
        _selection = new(_model.NativeOffset(start), _model.NativeOffset(end, end: true));
        if (!_composing && _renderJobs == 0 && ReadStory() == _model.Story)
        {
            _writing++;
            try { SetNativeSelection(); }
            finally { _writing--; }
            _before = _selection;
        }
    }
    public void SelectAll() => Select(0, Text.Length);
    public void CopySelectionToClipboard()
    {
        if (!TryCopySelection()) throw new InvalidOperationException("剪贴板当前不可用，文字未复制。");
    }
    private bool TryCopySelection()
    {
        if (_composing || _selection.Start == _selection.End) return false;
        try
        {
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetText(SelectedText);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            return true;
        }
        catch (Exception) { return false; }
    }
    public void CutSelectionToClipboard()
    {
        if (!CanEditModel) return;
        if (!TryCopySelection()) return; // A busy clipboard must never turn Cut into data loss.
        ReplaceSelection("");
    }
    public void PasteFromClipboard() => RequestPaste();

    internal void BeginNativeComposition()
    {
        _pendingHighSurrogate = null;
        _composing = true;
        _compositionEnded = false;
        _compositionVersion++;
        _imeBefore = _model;
        _imeSelection = ReadSelection();
    }
    internal void EndNativeComposition()
    {
        _compositionEnded = true;
        var version = ++_compositionVersion;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (version == _compositionVersion) FlushEndedComposition();
        });
    }

    // Called off the TSF stack, either by our own queue or by the view before it releases its write guard.
    internal void FlushEndedComposition()
    {
        if (!_compositionEnded) return;
        _compositionEnded = false;
        if (!_composing || _imeBefore is not { } before) return;
        _imeBefore = null;
        _composing = false;
        if (ReadStory() != before.Story) ObserveNative(before, _imeSelection);
        DocumentChanged?.Invoke();
        QueueNativeRender();
        QueueChipGeometryCheck();
        QueueChipLayerRefresh();
    }
    internal bool TryReparent(Panel target, int? index = null)
    {
        if (!CanReparent || Parent is not Panel previous || ReferenceEquals(previous, target)) return false;
        var selection = _selection;
        _restoreFocus = FocusState != FocusState.Unfocused;
        _restoreSelectionPending = true;
        previous.Children.Remove(this);
        if (index is { } position) target.Children.Insert(position, this);
        else target.Children.Add(this);
        _selection = selection;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RestoreReparentedFocus);
        return true;
    }
    private void RestoreReparentedFocus()
    {
        if (!_restoreSelectionPending || !IsLoaded || _composing || _observation is not null || _renderJobs != 0 || ReadStory() != _model.Story) return;
        var selection = _selection;
        _writing++;
        try
        {
            // Focus may restore RichEdit's own previous caret; set our exact anchor/head AFTER focus succeeds.
            if (_restoreFocus && !Focus(FocusState.Programmatic)) return;
            _selection = selection;
            SetNativeSelection();
        }
        finally { _writing--; }
        _restoreSelectionPending = false;
        _restoreFocus = false;
        ReparentCompleted?.Invoke();
    }

    private void RequestPaste(DataPackageView? content = null)
    {
        try
        {
            if (!CanEditModel || PrepareModelOperation?.Invoke() == false) return;
            // Native Paste/Ctrl+V and the no-input fixture enter this exact handler. The fixture
            // supplies a snapshot instead of touching the user's shared clipboard.
            content ??= Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Bitmap) || content.Contains(StandardDataFormats.StorageItems))
            {
                SpecialPasteRequested?.Invoke(this, content);
                return;
            }
            if (content.Contains(StandardDataFormats.Text)) _ = PastePlainAsync(content);
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { ReportNativeBoundary("paste handler", error); }
    }
    private async Task PastePlainAsync(DataPackageView content)
    {
        var revision = _revision;
        var selection = _selection;
        var draft = _draft;
        var token = _appliedToken;
        var document = _model;
        string? text = null;
        bool Current() => CanEditModel && revision == _revision && selection == _selection && draft == _draft
            && token == _appliedToken && document.SameContent(_model);
        try
        {
            text = OpenCodeComposerDocument.Normalize(await content.GetTextAsync());
            if (!Current()) return;
            var raw = OpenCodeComposerChips.SingleLink(text);
            var label = raw is null ? null : OpenCodeLinkChipParser.Parse(raw)?.Label;
            // A pasted session id or session link, alone, is a session chip. Its text is kept and sent as pasted; the
            // label is what is known now and is not rewritten later, so nothing writes into the box behind the user.
            if (label is null && OpenCodeComposerChips.SingleSession(text) is { } named && SessionLabel?.Invoke(named.SessionId) is { } title)
                (raw, label) = (named.Raw, OpenCodeLinkChipParser.Ellipsize(title));
            if (raw is not null && label is not null)
            {
                var inline = new OpenCodeComposerInlineToken(Guid.NewGuid(), OpenCodeComposerInlineKind.Link, raw, label);
                // Prepare/validate before publishing the paste: a bad bitmap is ordinary text in
                // the original paste transaction, not a second undo step or lost clipboard value.
                var bitmap = await OpenCodeComposerBitmapCache.GetAsync(this, inline, null);
                OpenCodeComposerNativeGeometry.ImageSize(bitmap.Width, bitmap.Height, bitmap.Ascent);
                if (!Current()) return;
                var offset = text.IndexOf(raw, StringComparison.Ordinal);
                var runs = new OpenCodeComposerRun[] { new OpenCodeComposerTextRun(text[..offset]), inline,
                    new OpenCodeComposerTextRun(text[(offset + raw.Length)..]) };
                var next = _model.Replace(selection.Start, selection.End - selection.Start, runs);
                var caret = selection.Start + next.Length - (_model.Length - (selection.End - selection.Start));
                StageDocument(next, new(caret, caret));
            }
            else ReplaceSelection(text); // @agent / [Image N] text never manufactures token capabilities.
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            ReportNativeBoundary("text/link paste", error);
            try { if (text is not null && Current()) ReplaceSelection(text); }
            catch (Exception fallback) when (OpenCodeComposerNativeGeometry.IsRecoverable(fallback)) { ReportNativeBoundary("plain paste fallback", fallback); }
        }
    }
    internal bool ReplaceSelection(string text)
    {
        if (!CanEditModel) return false;
        var next = _model.Replace(_selection.Start, _selection.End - _selection.Start, text);
        var caret = _selection.Start + next.Length - (_model.Length - (_selection.End - _selection.Start));
        StageDocument(next, new(caret, caret));
        return true;
    }
    internal bool AppendText(string text)
    {
        if (!CanEditModel) return false;
        var next = _model.Replace(_model.Length, 0, text);
        StageDocument(next, new(next.Length, next.Length));
        return true;
    }
    internal void StageDocument(OpenCodeComposerDocument document, OpenCodeComposerSelection selection)
    {
        if (_composing) return;
        var before = _model;
        _model = document;
        _selection = selection.Clamp(document.Length);
        _observation = new(before, document, _selection);
        _revision++;
        RefreshReadOnly();
        DocumentChanging?.Invoke();
        DispatcherQueue.TryEnqueue(() => DocumentChanged?.Invoke());
    }
    internal void PresentPlainRecovery(string text)
    {
        _pendingHighSurrogate = null;
        _model = OpenCodeComposerDocument.Text(text);
        _approved = _model;
        _selection = new(_model.Length, _model.Length);
        _observation = null;
        NativeFailure = null;
        QueueNativeRender();
    }
    internal void ApplySnapshot(OpenCodeComposerSnapshot snapshot)
    {
        if (_composing) return;
        if (_draft != snapshot.Token.Draft) _pendingHighSurrogate = null;
        if (_draft != snapshot.Token.Draft || !_model.SameContent(snapshot.Document)) _selection = snapshot.Selection.Clamp(snapshot.Document.Length);
        _draft = snapshot.Token.Draft;
        _appliedToken = snapshot.Token;
        _model = snapshot.Document;
        _approved = snapshot.Document;
        _thumbnails = snapshot.Attachments.Where(x => x.Presentation?.Thumbnail is not null)
            .ToDictionary(x => x.Id, x => x.Presentation!.Thumbnail!);
        ModelCanUndo = snapshot.CanUndo;
        ModelCanRedo = snapshot.CanRedo;
        _observation = null;
        NativeFailure = null;
        QueueNativeRender();
        QueueChipLayerRefresh();
    }

    private void CaptureBefore(bool arm = false)
    {
        if (_writing != 0 || _composing || !_native.SameContent(_model) || ReadStory() != _native.Story) return;
        _before = ReadSelection();
        _selection = _before;
        if (arm) _armed = true;
    }
    private void OnPreviewKey(object sender, KeyRoutedEventArgs args)
    {
        if (_compositionEnded) FlushEndedComposition();
        CaptureBefore(arm: args.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End or VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu));
        if (_composing) return;
        var control = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        var shift = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
        // RichEdit maps Shift+Enter to vertical tab (\v); insert a canonical newline directly instead.
        if (CanEditModel && shift && !control && args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            ReplaceSelection("\n");
            return;
        }
        if (CanEditModel && NativeBehindModel && !control && args.Key is (VirtualKey.Back or VirtualKey.Delete))
        {
            args.Handled = true;
            if (shift && args.Key == VirtualKey.Delete) { CutSelectionToClipboard(); return; }
            var start = _selection.Start;
            var end = _selection.End;
            if (start == end)
            {
                if (args.Key == VirtualKey.Back && start > 0) { start--; if (OpenCodeComposerDocument.SplitsSurrogate(_model.Story, start)) start--; }
                else if (args.Key == VirtualKey.Delete && end < _model.Length) { end++; if (OpenCodeComposerDocument.SplitsSurrogate(_model.Story, end)) end++; }
            }
            if (start != end)
            {
                var document = _model.Replace(start, end - start, "");
                StageDocument(document, new(start, start));
            }
            return;
        }
        if (!control) return; // Native Left/Right/Shift/Backspace/Delete/Home/End remain untouched.
        if (args.Key == VirtualKey.Z) { args.Handled = true; if (shift) Redo(); else Undo(); }
        else if (args.Key == VirtualKey.Y) { args.Handled = true; Redo(); }
        else if (args.Key == VirtualKey.C) { args.Handled = true; TryCopySelection(); }
        else if (args.Key == VirtualKey.X) { args.Handled = true; CutSelectionToClipboard(); }
        else if (args.Key == VirtualKey.V) { args.Handled = true; RequestPaste(); }
        else if (args.Key == VirtualKey.A) { args.Handled = true; SelectAll(); }
    }
    private void ObserveNative(OpenCodeComposerDocument before, OpenCodeComposerSelection selection)
    {
        var story = ReadStory();
        var after = ReadSelection();
        var described = OpenCodeComposerEditReceipt.TryCreate(before.Story, story, selection, after, out var receipt);
        if (described && story == before.Story && before.Objects.Count == 0 && receipt.Removed == 0 && receipt.Inserted.Length == 0)
        {
            _selection = after;
            _before = after;
            return; // Empty native initialization, not a user edit or an object-identity assertion.
        }
        var valid = described && receipt.TryApply(before, story, out _)
            && (story != before.Story || receipt.Removed != 0 || receipt.Inserted.Length != 0);
        if (valid)
        {
            receipt.TryApply(before, story, out var document);
            _model = document;
            _native = document;
            _selection = receipt.SanitizedAfter.Clamp(document.Length);
            ObjectMap = document.Objects.Select(x => (x.Position, x.Token.Id)).ToArray();
            _observation = new(before, document, _selection);
        }
        else
        {
            Document.GetText(TextGetOptions.UseObjectText, out var readable);
            _model = OpenCodeComposerDocument.Text(readable);
            _selection = new(_model.Length, _model.Length);
            _observation = new(before, _model, _selection, IsValid: false);
            ObjectMap = Array.Empty<(int, Guid)>();
        }
        _before = _selection;
        _armed = false;
        _revision++;
        DocumentChanging?.Invoke();
    }
    internal string ReadStory()
    {
        Document.GetText(TextGetOptions.None, out var text);
        if (text.EndsWith('\r')) text = text[..^1]; // Exactly one native EOP; user space/newlines survive.
        return OpenCodeComposerDocument.Normalize(text);
    }
    private OpenCodeComposerSelection ReadSelection()
    {
        var selection = Document.Selection;
        return (selection.Options & SelectionOptions.StartActive) != 0
            ? new(selection.EndPosition, selection.StartPosition) : new(selection.StartPosition, selection.EndPosition);
    }
    private void SetNativeSelection()
    {
        Document.Selection.SetRange(_selection.Start, _selection.End);
        var options = Document.Selection.Options;
        Document.Selection.Options = _selection.Head < _selection.Anchor
            ? options | SelectionOptions.StartActive : options & ~SelectionOptions.StartActive;
    }
    internal double TextScale => _settings.TextScaleFactor;
    internal double EffectiveTextScale => IsTextScaleFactorEnabled ? TextScale : 1;
    private string StyleKey => $"{ActualTheme}|{_accessibility.HighContrast}|{FontFamily.Source}|{FontSize}|{EffectiveTextScale}|{XamlRoot?.RasterizationScale ?? 1}|{_colorsVersion}|{OpenCodeComposerBitmapCache.OnlineEnabled()}|{OpenCodeComposerBitmapCache.IconOptions()}|{(LiveChips ? "live" : "pictures")}";
    private void OnTextScaleChanged(UISettings sender, object args) => _dispatcher.TryEnqueue(QueueNativeRender);
    private void OnColorsChanged(UISettings sender, object args) => _dispatcher.TryEnqueue(() =>
    {
        _colorsVersion++;
        OpenCodeComposerBitmapCache.InvalidateColors();
        QueueNativeRender();
    });
    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => QueueNativeRender();
    private void EnsureLoadedSubscriptions()
    {
        if (_loaded || !IsLoaded) return;
        _loaded = true;
        _settings.TextScaleFactorChanged += OnTextScaleChanged;
        _settings.ColorValuesChanged += OnColorsChanged;
        if (XamlRoot is { } root) root.Changed += OnRootChanged;
    }
    private void QueueNativeRender()
    {
        if (_composing || !IsLoaded || NativeFailure is not null || !_approved.SameContent(_model)) return;
        EnsureLoadedSubscriptions();
        var style = StyleKey;
        if (_native.SameContent(_model) && ReadStory() == _model.Story && _nativeStyle == style) return;
        if (_renderJobs != 0 && _renderRequested is { } pending && pending.SameContent(_model) && _requestedStyle == style) return;
        _renderRequested = _model;
        _requestedStyle = style;
        _ = RenderNativeAsync(_model, style, ++_renderVersion, _revision);
    }
    private async Task RenderNativeAsync(OpenCodeComposerDocument document, string style, long version, long revision)
    {
        _renderJobs++;
        Guid? renderingToken = null;
        var images = new List<(int Position, Guid Id, OpenCodeComposerBitmapCache.Bitmap Bitmap,
            (int Width, int Height, int Ascent) Size, InMemoryRandomAccessStream Stream)>();
        var chips = new List<LiveChip>();
        var dispatcherOpen = true;
        try
        {
            RefreshReadOnly();
            // A warm bitmap/live cache must not let this write run inside the font property
            // callback, before XAML has propagated the new default format to RichEdit.
            if (_nativeStyle != style)
            {
                var turn = new TaskCompletionSource();
                dispatcherOpen = DispatcherQueue.TryEnqueue(() => turn.SetResult());
                if (!dispatcherOpen) return;
                await turn.Task;
                if (!OwnsRender()) return;
            }
            foreach (var item in document.Objects)
            {
                renderingToken = item.Token.Id;
                byte[]? thumbnail = null;
                if (item.Token.AttachmentId is { } attachment) _thumbnails.TryGetValue(attachment, out thumbnail);
                // Drawn live, the chip leaves a transparent picture with its box in the document; otherwise the picture is the chip.
                var chip = await PrepareLiveChipAsync(item.Token, thumbnail);
                if (chip is not null) chips.Add(chip);
                var bitmap = chip?.Placeholder ?? await OpenCodeComposerBitmapCache.GetAsync(this, item.Token, thumbnail);
                var size = OpenCodeComposerNativeGeometry.ImageSize(bitmap.Width, bitmap.Height, bitmap.Ascent);
                if (bitmap.Png.Length == 0) throw new ArgumentException("Composer image data must not be empty.");
                var stream = new InMemoryRandomAccessStream();
                images.Add((item.Position, item.Token.Id, bitmap, size, stream));
                using (var writer = new DataWriter(stream)) { writer.WriteBytes(bitmap.Png); await writer.StoreAsync(); writer.DetachStream(); }
                stream.Seek(0);
            }
            if (!OwnsRender()) return;
            // The live layer ended while this render was preparing: the finally block renders again, with pictures only.
            if (chips.Count != 0 && (!LiveChips || chips.Count != images.Count)) return;
            _writing++;
            _chipPatching = true;
            try
            {
                // TOM rejects SetText on a read-only RichEditBox. Unlock ONLY this synchronous guarded patch,
                // after every await/ownership check; no native input can interleave in this UI turn.
                base.IsReadOnly = false;
                renderingToken = null;
                Document.SetText(TextSetOptions.None, string.Concat(document.Runs.OfType<OpenCodeComposerTextRun>().Select(x => x.Text)).Replace('\n', '\r'));
                UpdateLineMetrics();
                foreach (var image in images)
                {
                    renderingToken = image.Id;
                    Document.GetRange(image.Position, image.Position).InsertImage(image.Size.Width, image.Size.Height, image.Size.Ascent,
                        VerticalCharacterAlignment.Baseline, image.Bitmap.Alt, image.Stream);
                }
                renderingToken = null;
                _selection = _selection.Clamp(document.Length);
                SetNativeSelection();
                Document.UndoLimit = 0;
                if (ReadStory() != document.Story) throw new InvalidOperationException("Native composer patch did not preserve the exact model story.");
                _native = document;
                _nativeStyle = style;
                NativeMeasurementVersion++;
                _before = _selection;
                ObjectMap = document.Objects.Select(x => (x.Position, x.Token.Id)).ToArray();
                _canonicalChipSizes.Clear();
                for (var i = 0; i < document.Objects.Count; i++)
                    _canonicalChipSizes.Add(document.Objects[i].Token.Id, images[i].Size);
                CommitLiveChips(document, chips);
            }
            finally
            {
                _chipPatching = false;
                try { RefreshReadOnly(); }
                finally { _writing--; }
            }
        }
        catch (Exception error)
        {
            if (!OwnsRender()) return;
            if (OpenCodeComposerNativeGeometry.IsRecoverable(error) && renderingToken is { } id && _model.SameContent(document))
            {
                ReportNativeBoundary("chip render; using plain text", error);
                try
                {
                    var plain = OpenCodeComposerNativeGeometry.PlainToken(document, id, _selection);
                    StageDocument(plain.Document, plain.Selection); // Explicit valid observation; unrelated token IDs survive.
                    return;
                }
                catch (Exception fallback) when (OpenCodeComposerNativeGeometry.IsRecoverable(fallback)) { error = fallback; }
            }
            ReportNativeRenderFailure(error);
        }
        finally
        {
            foreach (var image in images) image.Stream.Dispose();
            DiscardLiveChips(chips);
            _renderJobs--;
            try
            {
                RefreshReadOnly();
                QueueChipLayerRefresh();
                RestoreReparentedFocus();
                if (_renderJobs == 0 && dispatcherOpen)
                {
                    QueueNativeRender(); // A canceled unload render must not strand the next loaded host.
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        try { NativeLayoutReady?.Invoke(); }
                        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { ReportNativeBoundary("native layout callback", error); }
                    });
                }
            }
            catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { ReportNativeRenderFailure(error); }
        }

        bool OwnsRender() => IsLoaded && !_composing && version == _renderVersion && revision == _revision
            && _model.SameContent(document) && style == StyleKey;
    }

    private static void ReportNativeBoundary(string operation, Exception error)
        => System.Diagnostics.Debug.WriteLine($"Composer {operation}: {error.GetType().Name} HRESULT=0x{error.HResult:X8}");

    private void ReportNativeRenderFailure(Exception error)
    {
        NativeFailure = error.ToString();
        var readable = OpenCodeComposerDocument.Text(_model.RawText);
        var selection = _selection;
        try
        {
            Document.GetText(TextGetOptions.UseObjectText, out var visible);
            readable = OpenCodeComposerDocument.Text(visible);
            selection = ReadSelection();
        }
        catch (Exception recovery) when (OpenCodeComposerNativeGeometry.IsRecoverable(recovery)) { ReportNativeBoundary("native failure readback", recovery); }
        _observation = new(_model, readable, selection, IsValid: false);
        try
        {
            DocumentChanging?.Invoke(); // Existing held/recovery UI owns non-chip failures; never guess token identity.
            DocumentChanged?.Invoke();
        }
        catch (Exception notification) when (OpenCodeComposerNativeGeometry.IsRecoverable(notification)) { ReportNativeBoundary("native failure notification", notification); }
    }

    internal double MeasureContentHeight() { TryMeasureContentHeight(out var height); return height; }

    internal bool TryMeasureContentHeight(out double height)
    {
        // RichEdit reflows at Arrange, not at a speculative child.Measure(width). Get the first
        // and last laid-out lines from TOM, including off-viewport text. The surface DesiredSize
        // is clipped to its viewport once scrolling is enabled; it is NOT the document extent.
        var chrome = Padding.Top + Padding.Bottom + BorderThickness.Top + BorderThickness.Bottom;
        var line = LineMetrics.Height;
        height = Math.Max(line + chrome, _lastContentHeight);
        if (_contentScroller is null || !IsLoaded || _writing != 0 || _renderJobs != 0) return false;
        try
        {
            const PointOptions options = PointOptions.ClientCoordinates | PointOptions.Start | PointOptions.AllowOffClient;
            Document.GetRange(0, 0).GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top, options, out var first);
            var end = ReadStory().Length;
            Document.GetRange(end, end).GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top, options, out var last);
            var measured = Math.Max(line, last.Y - first.Y + line) + chrome;
            if (!double.IsFinite(measured) || measured <= 0) throw new ArgumentException("Native composer height must be finite and positive.");
            height = _lastContentHeight = measured;
            return true;
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            ReportNativeBoundary("native height", error);
            return false; // Keep the last arranged viewport until the next native-layout wake-up.
        }
    }

    internal double MeasureCompactContentHeight(double width) { TryMeasureCompactContentHeight(width, out var height); return height; }

    internal bool TryMeasureCompactContentHeight(double width, out double height)
    {
        // This projection chooses toolbar ROWS only, never the editor's height. Its invariant
        // compact width prevents the wide/compact row choice from measuring its own output.
        var line = LineMetrics.Height;
        height = Math.Max(line, _lastCompactHeight);
        if (_writing != 0 || _renderJobs != 0 || !_native.SameContent(_model)) return false;
        // TextBlock rejects InlineUIContainer with E_INVALIDARG. Embedded UI belongs to a
        // RichTextBlock Paragraph, even for this disconnected, measurement-only projection.
        var text = new RichTextBlock { FontFamily = FontFamily, FontSize = OpenCodeComposerNativeGeometry.FontSize(FontSize, EffectiveTextScale), FontWeight = FontWeight,
            FontStyle = FontStyle, CharacterSpacing = CharacterSpacing, FlowDirection = FlowDirection, Language = Language,
            IsTextScaleFactorEnabled = false, TextWrapping = TextWrapping.Wrap,
            LineHeight = line, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        var paragraph = new Paragraph();
        text.Blocks.Add(paragraph);
        foreach (var run in _model.Runs)
        {
            if (run is OpenCodeComposerTextRun plain)
            {
                paragraph.Inlines.Add(new Run { Text = plain.Text });
            }
            else
            {
                var token = (OpenCodeComposerInlineToken)run;
                if (!_canonicalChipSizes.TryGetValue(token.Id, out var size)) return false;
                var image = OpenCodeComposerNativeGeometry.ImageSize(size.Width, size.Height, 0);
                paragraph.Inlines.Add(new InlineUIContainer { Child = new Border { Width = image.Width, Height = 0 } });
            }
        }
        text.Measure(new(Math.Max(1, width), double.PositiveInfinity));
        height = _lastCompactHeight = Math.Max(line, text.DesiredSize.Height);
        return true;
    }
}
