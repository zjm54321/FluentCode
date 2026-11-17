// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Models;

namespace FluentCode.Services.NativeUi;

/// <summary>What a card does with one picture, player or map when it appears.</summary>
internal enum NativeUiAutoLoadDecision
{
    /// <summary>The card fetches it by itself once it is near the visible part of the transcript.</summary>
    Automatic,
    /// <summary>Nothing is fetched until the user presses the element's own button.</summary>
    OnClick,
    /// <summary>The address is not one a card may fetch; no button can start it either.</summary>
    Refused,
}

/// <summary>
/// The one rule for media in native cards: setting, kind and address in, decision out. No UI types, so
/// tests/native-ui checks it as a table. The renderer asks it on every pass and never decides on its own.
/// </summary>
internal static class NativeUiAutoLoad
{
    /// <summary>Downloads a card started by itself that may run at once, over all cards. A click is not counted.</summary>
    internal const int ConcurrentDownloads = 4;
    /// <summary>How far outside the visible part of the transcript an element may be and still load, in DIP.</summary>
    internal const double ViewportMargin = 600;
    /// <summary>
    /// The largest audio or video file a card fetches by itself. A longer file waits for a click, which keeps
    /// the 128 MB limit: a card that merely scrolls past must not pull a film.
    /// </summary>
    internal const long AutomaticMediaBytes = 16 * 1024 * 1024;

    internal static readonly NativeUiDownloadSlots Downloads = new(ConcurrentDownloads);

    /// <summary>
    /// Set by the offline showcase capture, which presses every load button itself and counts what its fixtures
    /// were asked for: there, cards wait for a click whatever the settings say. Nothing else sets it.
    /// </summary>
    internal static bool ClickOnly { get; set; }

    /// <summary>The switch as stored. A settings file written before the switch existed has it on.</summary>
    internal static bool Setting(NativeUiMapSettings? settings) => !ClickOnly && (settings?.AutoLoadMedia ?? true);

    /// <summary>
    /// <paramref name="address"/> is the component's own address: <c>src</c> for Image, Video and Audio, the
    /// <c>src</c> values joined by line breaks for ImageGallery, <c>video</c> for YouTube. A map has none; its
    /// tiles come from the provider chosen in the settings. SearchImage has no picture address at all, only
    /// words to search for, so it stays a link the user opens.
    /// </summary>
    internal static NativeUiAutoLoadDecision Decide(bool setting, string kind, string? address)
    {
        var allowed = kind switch
        {
            "Image" or "Video" or "Audio" => address is not null && NativeUiMediaPolicy.Https(address),
            "ImageGallery" => address is { Length: > 0 } && address.Split('\n').All(NativeUiMediaPolicy.Https),
            "YouTube" => address is not null && NativeUiMediaPolicy.YouTubeId(address) is not null,
            "Map" or "MapMarker" => true,
            "SearchImage" => true,
            _ => false,
        };
        if (!allowed) return NativeUiAutoLoadDecision.Refused;
        return setting && kind != "SearchImage" ? NativeUiAutoLoadDecision.Automatic : NativeUiAutoLoadDecision.OnClick;
    }

    /// <summary>
    /// Whether an element is in or close to the visible part of the transcript. <paramref name="viewportTop"/>
    /// and <paramref name="viewportHeight"/> describe the visible part in the element's own coordinates, which is
    /// what the framework reports; an element outside every viewport is reported with an empty one.
    /// </summary>
    internal static bool Near(double viewportTop, double viewportHeight, double elementHeight, double margin = ViewportMargin)
        => viewportHeight >= 0 && !double.IsInfinity(viewportTop) && !double.IsNaN(viewportTop) && !double.IsNaN(elementHeight)
            && viewportTop - margin <= Math.Max(0, elementHeight) && viewportTop + viewportHeight + margin >= 0;

    /// <summary>What the card says when a file is too long to fetch by itself.</summary>
    internal static string TooLargeText(long? bytes)
        => bytes is { } length && length > 0
            ? "文件较大（约 " + Math.Max(1, (long)Math.Round(length / 1048576d)) + " MB），点击后加载。"
            : "文件较大，点击后加载。";

    /// <summary>
    /// What a failed download says. The limits' own sentences are kept; anything from the network stack is in
    /// the system's language and wording, so it is replaced by one plain sentence.
    /// </summary>
    internal static string FailureText(Exception error)
        => error is InvalidOperationException or NativeUiMediaTooLargeException && error.Message.Length is > 0 and <= 60
            ? error.Message
            : error is OperationCanceledException or TimeoutException ? "下载超时，请检查网络后重试。" : "无法下载，请检查网络或地址后重试。";
}

/// <summary>Thrown instead of downloading when a file is longer than the card may fetch by itself.</summary>
internal sealed class NativeUiMediaTooLargeException(long? bytes) : Exception(NativeUiAutoLoad.TooLargeText(bytes))
{
    internal long? Bytes { get; } = bytes;
}

/// <summary>
/// A counted gate for downloads. It holds no card: a waiter is a pending task that leaves the queue when its
/// token is cancelled, which a card does when it is removed or its address changes.
/// </summary>
internal sealed class NativeUiDownloadSlots(int capacity)
{
    private readonly SemaphoreSlim _slots = new(capacity, capacity);
    private int _waiting;
    internal int Capacity { get; } = capacity;
    internal int Free => _slots.CurrentCount;
    internal int Waiting => Volatile.Read(ref _waiting);

    internal async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _waiting);
        try { await _slots.WaitAsync(cancellationToken); }
        finally { Interlocked.Decrement(ref _waiting); }
        return new Slot(_slots);
    }

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) slots.Release(); }
    }
}
