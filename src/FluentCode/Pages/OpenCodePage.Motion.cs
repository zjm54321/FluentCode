using System;
using System.Numerics;
using FluentCode.Motion;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

// Page-level Fluent motion: session switch, scroll-to-bottom pill and InfoBar entrances. Everything here animates one
// composition Visual at a time (never the transcript's children) and short-circuits under reduce-motion.
public sealed partial class OpenCodePage
{
    private bool _transcriptStepPending;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _loadingTextTimer;

    partial void QueueTranscriptFirstFrame(Action acceptedFrame, ref bool queued)
    {
        if (!IsLoaded || !_pageActive || !_hostWindowVisible) return;
        queued = true;
        void Detach()
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFrame;
            Unloaded -= OnUnload;
        }
        void OnFrame(object? sender, object args)
        {
            Detach();
            // Rendering supplies the first transcript frame; side panels run at low priority afterwards.
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => acceptedFrame()))
                acceptedFrame();
        }
        void OnUnload(object sender, RoutedEventArgs args) { Detach(); acceptedFrame(); }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFrame;
        Unloaded += OnUnload;
    }

    partial void QueueAfterTranscriptFirstFrame(Action action, ref bool queued)
    {
        queued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            await WaitForTranscriptFirstFrameAsync();
            action();
        });
    }

    private void InitializePageMotion()
    {
        AttachInfoBarEntrance(PermissionBar);
        AttachInfoBarEntrance(MessageBar);
        AttachOverlayEntrance(PermissionOverlayHost);
        AttachOverlayEntrance(QuestionOverlayHost);
        SessionLayoutStates.CurrentStateChanged += (_, args) => PlayLayoutEntrance(args.NewState?.Name);
        // Normal ↔ shell composer: the card fill cross-fades (167ms) instead of snapping to the terminal colour.
        FluentMotion.Bind(ComposerCard, enabled => ComposerCard.BackgroundTransition = enabled ? new BrushTransition { Duration = FluentMotion.Duration(FluentMotion.Fast) } : null);
    }

    /// <summary>
    /// Home / session / blank new-session layouts: the arriving surface rises 8px with a 250ms fade. The blank page
    /// staggers wordmark → preferences → composer by 50ms (333ms each), three elements only.
    /// </summary>
    private void PlayLayoutEntrance(string? state)
    {
        if (IsSettingsTabSelected || IsAutomationsTabSelected)
        {
            // Silent accepted navigation can change the covered layout. Retain its NEW visibility,
            // not the snapshot from when the utility tab first opened.
            _utilityHomeVisibility = state == "HomeLayout" ? Visibility.Visible : Visibility.Collapsed;
            _utilityLayoutVisibility = state == "HomeLayout" ? Visibility.Collapsed : Visibility.Visible;
            ApplyUtilitySurfaces();
            return;
        }
        // A hidden surface cannot rely on a Composition batch completing. Invalidate it
        // synchronously on every transition, including reduce-motion and rapid tab switches.
        FluentMotion.Settle(HomePageHost);
        if (state == "HomeLayout") EnsureHomeSurfaceVisible();
        else HomePageHost.Visibility = Visibility.Collapsed;
        if (!FluentMotion.Enabled) return;
        switch (state)
        {
            case "HomeLayout":
                // Keep Home readable in its first frame; never fade the whole catalog from zero.
                FluentMotion.Animate(HomePageHost, 1, 1, new Vector3(0, 8, 0), Vector3.Zero,
                    null, 1, FluentMotion.Normal, FluentMotionTokens.Decelerate);
                break;
            case "SessionLayout":
                FluentMotion.SlideFadeIn(SessionLayoutRoot, new Vector3(0, 8, 0));
                break;
            case "NewSessionLayout":
                var step = TimeSpan.FromMilliseconds(50);
                if (NewSessionHeader.Children.Count > 0) FluentMotion.SlideFadeIn(NewSessionHeader.Children[0], new Vector3(0, 12, 0), FluentMotion.Slow);
                FluentMotion.SlideFadeIn(BlankPreferencesHost, new Vector3(0, 12, 0), FluentMotion.Slow, step);
                FluentMotion.SlideFadeIn(ComposerCell, new Vector3(0, 12, 0), FluentMotion.Slow, step * 2);
                break;
        }
    }

    private void EnsureHomeSurfaceVisible()
    {
        if (IsSettingsTabSelected || IsAutomationsTabSelected) { ApplyUtilitySurfaces(); return; }
        FluentMotion.Settle(HomePageHost);
        HomePageHost.Opacity = 1;
        HomePageHost.Visibility = Visibility.Visible;
        SettingsTabHost.Visibility = Visibility.Collapsed;
        AutomationsTabHost.Visibility = Visibility.Collapsed;
    }

    // InfoBar collapses itself when IsOpen turns false (and NoticeDismissal relies on the CloseButton close reason),
    // so only the entrance is animated: drop in from −8px with a 250ms fade.
    private static void AttachInfoBarEntrance(InfoBar bar)
        => bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) =>
        {
            if (bar.IsOpen) FluentMotion.SlideFadeIn(bar, new Vector3(0, -8, 0));
            else FluentMotion.Settle(bar);
        });

    // Permission / question cards rise 24px with a 250ms fade over the composer. Leaving stays instant: the host's
    // Visibility gates the composer's IsEnabled and the terminal airspace, which must not lag behind the decision.
    private static void AttachOverlayEntrance(UIElement host)
        => host.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (host.Visibility == Visibility.Visible) FluentMotion.SlideFadeIn(host, new Vector3(0, 24, 0));
            else FluentMotion.Settle(host);
        });

    /// <summary>
    /// Session switch, part 1. The transcript is never hidden: rows kept in memory are drawn in this same turn and
    /// are simply there, and an emptied transcript has nothing to hide. This only ends a step that is still running
    /// and notes that the rows of this switch may step in (<see cref="RevealTranscript"/>).
    /// </summary>
    private void BeginTranscriptSwitchMotion()
    {
        // MessageHost is ScrollView.Content: ScrollPresenter owns its Translation/Scale expressions.
        // Animate the viewport, never reset or animate that scroll-managed content visual.
        FluentMotion.Settle(MessageScroll);
        _transcriptStepPending = true;
    }

    /// <summary>
    /// Session switch, part 2: called when the rows of the switch are on screen; only the first call counts.
    /// Rows that arrived from the server after an empty moment step in by opacity alone, 0.6 to 1 in 83 ms: they
    /// can be read from their first frame and do not move. Everything else gets no animation
    /// (<see cref="TranscriptStepsIn"/>).
    /// </summary>
    private void RevealTranscript()
    {
        if (!_transcriptStepPending) return;
        _transcriptStepPending = false;
        if (TranscriptStepsIn(_sessionSwitchPerformance?.OpenKind, _conversationView.Children.Count, FluentMotion.Enabled))
            FluentMotion.FadeIn(MessageScroll, FluentMotion.Faster, fromOpacity: 0.6f);
    }

    // The loading text of an empty transcript is held back (MessagesLoadingTextDelay); this shows it when due.
    // A little later than the delay, because the timer and the stopwatch that decides are different clocks.
    partial void OnMessagesLoadingStarted()
    {
        if (_loadingTextTimer is null)
        {
            _loadingTextTimer = DispatcherQueue.CreateTimer();
            _loadingTextTimer.IsRepeating = false;
            _loadingTextTimer.Interval = MessagesLoadingTextDelay + TimeSpan.FromMilliseconds(30);
            _loadingTextTimer.Tick += LoadingTextTimer_Tick;
        }
        _loadingTextTimer.Stop();
        _loadingTextTimer.Start();
    }

    private void LoadingTextTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        UpdateEmptyState();
    }

    private void StopLoadingTextTimer()
    {
        if (_loadingTextTimer is not { } timer) return;
        timer.Stop();
        timer.Tick -= LoadingTextTimer_Tick;
        _loadingTextTimer = null;
    }

    /// <summary>Scroll-to-bottom pill: appears rising 12px with scale 0.9→1 (167ms), leaves sinking 8px (83ms). Only on real changes.</summary>
    private void SetScrollToBottomVisible(bool visible)
    {
        if (visible) FluentMotion.Show(ScrollToBottomButton, new Vector3(0, 12, 0), FluentMotion.Fast, fromScale: 0.9f);
        else FluentMotion.Hide(ScrollToBottomButton, new Vector3(0, 8, 0));
    }

    /// <summary>
    /// Jump-to-bottom click: animate with the ScrollView's own curve when within three viewports; farther jumps stay instant
    /// (an animated scroll across a long transcript realizes every row on the way).
    /// </summary>
    private bool ShouldAnimateJumpToBottom()
        => FluentMotion.Enabled && MessageScroll.ScrollableHeight - MessageScroll.VerticalOffset <= Math.Max(1, MessageScroll.ViewportHeight) * 3;
}
