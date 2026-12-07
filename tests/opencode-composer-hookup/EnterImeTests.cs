using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

internal static class EnterImeTests
{
    internal static async Task Run()
    {
        using (var f = new Program.Fixture())
        {
            f.Page.BeginIme();
            Program.Check(!f.Page.Press(VirtualKey.Enter) && f.Http.Posts == 0, "preedit Enter reaches TSF, not submission");
            f.Page.EndIme("confirmed", enterDown: true);
            Program.Check(f.Page.ImeGuardArmed && f.Page.Press(VirtualKey.Enter) && f.Http.Posts == 0,
                "Enter-confirmed TSF commit consumes the trailing key even before settlement");
            f.Page.DrainIme();
            f.Page.PinImeGuardForTest();
            Program.Check(f.Page.Press(VirtualKey.Enter) && f.Http.Posts == 0 && f.Page.Snapshot.Text == "confirmed",
                "Enter guard after settlement consumes the key without newline, send, or latch");
            f.Page.Shift = true;
            Program.Check(!f.Page.Press(VirtualKey.Enter), "Shift+Enter passes during the Enter guard");
            f.Page.Shift = false;
            f.Page.ExpireImeGuardForTest();
            Program.Check(f.Page.Press(VirtualKey.Enter) && f.Http.Posts == 1, "guarded Enter did not latch after the guard expired");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.BeginIme();
            f.Page.EndIme("Space-confirmed commit", enterDown: false);
            f.Page.Shift = true;
            Program.Check(!f.Page.Press(VirtualKey.Enter), "Shift+Enter passes during non-Enter settlement");
            f.Page.Shift = false;
            Program.Check(!f.Page.ImeGuardArmed && f.Page.Press(VirtualKey.Enter, repeat: 1) && f.Http.Posts == 0,
                "fresh Enter after Space is consumed and waits for the native commit");
            Program.Check(f.Page.Press(VirtualKey.Enter, repeat: 2, wasDown: true) && f.Page.Press(VirtualKey.Enter, repeat: 1)
                && f.Http.Posts == 0, "repeat and extra press during one settle cannot add submissions");
            f.Page.DrainIme(viewFirst: true);
            Program.Check(f.Page.PreparedAtSettlement && f.Http.Posts == 1 &&
                f.Http.Body!.Contains("Space-confirmed commit", StringComparison.Ordinal),
                "view-first dispatch still prepares with the final native text at settlement and sends once");
            Program.Check(f.Page.Press(VirtualKey.Enter, repeat: 2, wasDown: true) && f.Http.Posts == 1,
                "held Enter is swallowed after settlement too");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.BeginIme();
            f.Page.EndIme("digit-confirmed commit", enterDown: false);
            f.Page.DrainIme();
            Program.Check(f.Page.PreparedAtSettlement && f.Page.Press(VirtualKey.Enter, repeat: 1) && f.Http.Posts == 1,
                "fresh Enter immediately after normal settlement submits without an 80 ms wait");
        }
        foreach (var cancel in new[] { "preedit", "focus", "Escape", "reset", "slot" })
        {
            using var f = new Program.Fixture();
            f.Page.BeginIme();
            f.Page.EndIme("do not submit", enterDown: false);
            Program.Check(f.Page.Press(VirtualKey.Enter, repeat: 1), $"deferred Enter queued before {cancel}");
            switch (cancel)
            {
                case "preedit":
                    f.Page.BeginIme();
                    f.Page.EndIme("new cycle", enterDown: false);
                    break;
                case "focus": f.Page.LoseImeFocus(); break;
                case "Escape": f.Page.Press(VirtualKey.Escape, alreadyHandled: true); break;
                case "reset": f.Page.ResetIme(); break;
                case "slot": f.Page.TransitionImeSlot(); break;
            }
            f.Page.DrainIme(viewFirst: true);
            Program.Check(f.Http.Posts == 0, $"{cancel} cancels the queued submission");
        }
        foreach (var handledKeyUp in new[] { true, false })
        {
            using var f = new Program.Fixture();
            f.Page.Text("menu args");
            await f.Page.LoadMenu();
            Program.Check(f.Page.Press(VirtualKey.Enter, repeat: 1) && f.Page.Snapshot.SelectedCommand == "review"
                && f.Http.Posts == 0, "first physical Enter accepts only the menu row");
            Program.Check(f.Page.Press(VirtualKey.Enter, repeat: 2, wasDown: true)
                && f.Page.Press(VirtualKey.Enter) && f.Http.Posts == 0, "physical and synthetic held Enter do not submit");
            if (handledKeyUp) f.Page.Composer.RaiseHandledEnterKeyUp();
            Program.Check(f.Page.Press(VirtualKey.Enter, repeat: handledKeyUp ? 0 : 1) && f.Http.Posts == 1,
                handledKeyUp ? "handled KeyUp releases latch" : "real fresh press recovers missed KeyUp");
        }
        Console.WriteLine("PASS Enter/IME hookup: real page handlers and composition drain; simulated WinUI key routing and native text.");
    }
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        private bool _compositionEndedWithEnter;
        internal bool ImeGuardArmed => _compositionEndedWithEnter && _lastCompositionEndedAt != DateTimeOffset.MinValue;
        internal bool PreparedAtSettlement { get; private set; }
        internal void PinImeGuardForTest() => _lastCompositionEndedAt = DateTimeOffset.MaxValue;
        internal void ExpireImeGuardForTest() => _lastCompositionEndedAt = DateTimeOffset.MinValue;
        internal void BeginIme()
        {
            var native = _composerView!.BeginIme();
            Composer_TextCompositionStarted(native, new());
        }
        internal void EndIme(string text, bool enterDown)
        {
            var native = _composerView!.EndIme(text);
            InputKeyboardSource.EnterDown = enterDown;
            try { Composer_TextCompositionEnded(native, new()); }
            finally { InputKeyboardSource.EnterDown = false; }
        }
        internal void DrainIme(bool viewFirst = false)
        {
            var view = _composerView!;
            void Settled(object? sender, EventArgs e) => PreparedAtSettlement = view.PrepareSubmission();
            view.CompositionSettled += Settled;
            try { view.DrainIme(viewFirst); }
            finally { view.CompositionSettled -= Settled; }
        }
        internal void LoseImeFocus()
        {
            _composerView!.LoseImeFocus();
            Composer_LostFocus(Composer, new());
        }
        internal void ResetIme() => _composerView!.ResetIme();
        internal void TransitionImeSlot() { _composerView!.BeginDraftSlotTransition(); _composerView.EndDraftSlotTransition(); }
        internal bool Press(VirtualKey key, int repeat = 0, bool wasDown = false, bool alreadyHandled = false)
        {
            var e = new KeyRoutedEventArgs { Key = key, KeyStatus = new(repeat, wasDown), Handled = alreadyHandled };
            Composer_PreviewKeyDown(Composer, e);
            if (!e.Handled) Composer_KeyDown(Composer, e);
            return e.Handled;
        }
    }
}

namespace FluentCode.Pages.OpenCode
{
    internal sealed partial class OpenCodeComposerView
    {
        private readonly OpenCodeComposerComposition _composition = new();
        private readonly ImeDispatchQueue _dispatcher = new();
        private OpenCodeComposerViewLifetime _lifetime = null!;
        private ImeEditorDouble? _editor;
        private OpenCodeComposerInputEvidenceSource _inputEvidence => Evidence;
        private int _slotTransitionDepth;

        private void InitializeImeDouble()
        {
            _lifetime = new(Scheduler, () => { });
            _composition.Changed += active => CompositionChanged?.Invoke(active);
            _editor = new(_dispatcher, text =>
            {
                editor!.Text = text;
                Evidence.RecordTextChanging();
            });
            _editor.DocumentChanged += NotifyEditorTextChanged;
        }
        internal RichEditBox BeginIme()
        {
            var native = _editor!;
            native.SetBasis(editor!.Text);
            native.BeginNativeComposition();
            OnEditorCompositionStarted(native, new());
            return native;
        }
        internal RichEditBox EndIme(string text)
        {
            var native = _editor!;
            native.Story = text;
            native.EndNativeComposition();
            OnEditorCompositionEnded(native, new());
            return native;
        }
        internal void LoseImeFocus() => OnEditorLostFocus(_editor!, new());
        internal void ResetIme() => _composition.Reset();
        internal void DrainIme(bool viewFirst) => _dispatcher.Drain(viewFirst);
        private void WakeAfterComposition() => RequestRender();
    }

    internal sealed partial class ImeEditorDouble(ImeDispatchQueue queue, Action<string> observe) : RichEditBox
    {
        private ImeDispatchQueue DispatcherQueue => queue;
        private OpenCodeComposerDocument _model = OpenCodeComposerDocument.Empty;
        private OpenCodeComposerDocument? _imeBefore;
        private OpenCodeComposerSelection _imeSelection;
        private char? _pendingHighSurrogate { get; set; }
        private bool _composing, _compositionEnded;
        private long _compositionVersion;
        internal bool IsComposing => _composing;
        internal string Story = "";
        internal event Action? DocumentChanged;
        internal void SetBasis(string text) { _model = OpenCodeComposerDocument.Text(text); Story = text; }
        private string ReadStory() => Story;
        private OpenCodeComposerSelection ReadSelection() => default;
        private void ObserveNative(OpenCodeComposerDocument before, OpenCodeComposerSelection selection) => observe(Story);
        private void QueueNativeRender() { }
        private void QueueChipGeometryCheck() { }
        private void QueueChipLayerRefresh() { }
    }

    internal sealed class ImeDispatchQueue
    {
        private readonly List<Action> pending = new();
        internal bool TryEnqueue(DispatcherQueuePriority priority, Action action)
        {
            Program.Check(priority == DispatcherQueuePriority.Normal, "IME drains at Normal priority");
            pending.Add(action);
            return true;
        }
        internal void Drain(bool newestFirst)
        {
            while (pending.Count > 0)
            {
                var index = newestFirst ? pending.Count - 1 : 0;
                var action = pending[index];
                pending.RemoveAt(index);
                action();
            }
        }
    }
}

namespace Microsoft.UI.Dispatching { internal enum DispatcherQueuePriority { Low, Normal } }
namespace Windows.UI.Core { internal enum CoreVirtualKeyStates { None, Down } }
namespace Microsoft.UI.Input
{
    internal static class InputKeyboardSource
    {
        internal static bool EnterDown;
        internal static CoreVirtualKeyStates GetKeyStateForCurrentThread(VirtualKey key)
            => key == VirtualKey.Enter && EnterDown ? CoreVirtualKeyStates.Down : CoreVirtualKeyStates.None;
    }
}
namespace Microsoft.UI.Xaml
{
    internal static class UIElement { internal static readonly object KeyUpEvent = new(); }
}
namespace Microsoft.UI.Xaml.Input
{
    internal readonly record struct TestKeyStatus(int RepeatCount, bool WasKeyDown);
    internal delegate void KeyEventHandler(object sender, KeyRoutedEventArgs e);
    public sealed partial class KeyRoutedEventArgs { internal TestKeyStatus KeyStatus; }
}
namespace Microsoft.UI.Xaml.Controls
{
    internal class RichEditBox { }
    internal sealed class TextCompositionStartedEventArgs { }
    internal sealed class TextCompositionEndedEventArgs { }
    public sealed partial class TextBox
    {
        private KeyEventHandler? handledKeyUp;
        internal void AddHandler(object routedEvent, KeyEventHandler handler, bool handledEventsToo)
        {
            if (ReferenceEquals(routedEvent, UIElement.KeyUpEvent) && handledEventsToo) handledKeyUp += handler;
        }
        internal void RaiseHandledEnterKeyUp() => handledKeyUp?.Invoke(this, new() { Key = VirtualKey.Enter, Handled = true });
    }
}
