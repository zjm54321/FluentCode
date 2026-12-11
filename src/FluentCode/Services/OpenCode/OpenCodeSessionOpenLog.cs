using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

/// <summary>How a session's messages reached the first frame.</summary>
internal enum OpenCodeSessionOpenKind
{
    /// <summary>No kept window: the newest page came from the server.</summary>
    Cold,

    /// <summary>A kept full window was drawn from memory.</summary>
    Warm,

    /// <summary>A kept or prefetched newest page was drawn from memory.</summary>
    Tail,
}

/// <summary>Message pages other than the one that opens a session.</summary>
internal enum OpenCodeSessionPageKind
{
    /// <summary>The older page requested right after the first frame.</summary>
    Grow,

    /// <summary>An older page requested by scrolling.</summary>
    Older,

    /// <summary>A newest page read for a tab that is not shown.</summary>
    Prefetch,

    /// <summary>A newest page read for a kept window after its session finished a turn.</summary>
    BackgroundRefresh,
}

/// <summary>What the page keeps in memory at the moment of an open (numbers only).</summary>
internal readonly record struct OpenCodeSessionOpenKept(int Tabs, int Windows, long EstimatedBytes);

/// <summary>
/// One request as the timing record sees it. Durations are milliseconds; <c>QueueMs</c> is response ready
/// until the UI thread takes it, <c>AcceptMs</c> the UI-thread work of acceptance without the view apply.
/// </summary>
internal readonly record struct OpenCodeSessionOpenRequest(int Messages, long Bytes, double HeadersMs,
    double BodyMs, double ParseMs, double QueueMs, double AcceptMs)
{
    internal static OpenCodeSessionOpenRequest From(OpenCodeRequestTiming? timing, int messages, long takenTimestamp,
        double acceptMs)
        => timing is null
            ? new(messages, 0, 0, 0, 0, 0, acceptMs)
            : new(messages, timing.Bytes, timing.HeadersMs, timing.BodyMs, timing.ParseMs,
                timing.ReadyTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(timing.ReadyTimestamp, takenTimestamp).TotalMilliseconds,
                acceptMs);
}

/// <summary>
/// Release-build timing record of session opens: <c>&lt;app data root&gt;/logs/session-open.log</c>, UTF-8, one
/// line per event, capped at <see cref="MaxBytes"/> (the oldest half is dropped). It holds counts, sizes and
/// durations only: a session appears as the ordinal of its first open in this run (<c>s1</c>, <c>s2</c>, …), never
/// as an id, title, directory, host, URL, model or text. Callers only enqueue; the file is written by the thread
/// pool at most once per <see cref="WriteInterval"/>, and every I/O failure is swallowed.
/// </summary>
internal sealed class OpenCodeSessionOpenLog
{
    internal const int MaxBytes = 256 * 1024;
    internal static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan SummaryInterval = TimeSpan.FromMinutes(1);

    /// <summary>The app's record. Unconfigured (headless hosts) it drops every line.</summary>
    internal static OpenCodeSessionOpenLog Shared { get; } = new();

    private readonly object _sync = new();
    private readonly object _fileSync = new();
    private readonly List<string> _pending = new();
    private readonly Dictionary<string, int> _tags = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<long> _timestamp;
    private Func<string?>? _path;
    private string _version = "0";
    private bool _writeScheduled;
    private int _summaryCount;
    private long _summaryBytes;
    private double _summaryMs, _summaryMaxMs;
    private long _summaryStarted;

    internal OpenCodeSessionOpenLog(Func<DateTimeOffset>? utcNow = null, Func<long>? timestamp = null)
    {
        _utcNow = utcNow ?? (static () => DateTimeOffset.UtcNow);
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
    }

    /// <summary>
    /// Sets where the record is written. <paramref name="path"/> is resolved on the writing thread, so resolving
    /// the app data root never costs the UI thread anything. Without a resolver every line is dropped at once.
    /// </summary>
    internal void Configure(Func<string?>? path, string? version)
    {
        lock (_sync)
        {
            _path = path;
            _version = SafeVersion(version);
        }
    }

    /// <summary>The ordinal of <paramref name="sessionId"/> within this run; the id itself is never written.</summary>
    internal string Tag(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return "s0";
        lock (_sync)
        {
            if (!_tags.TryGetValue(sessionId, out var ordinal))
            {
                ordinal = _tags.Count + 1;
                _tags[sessionId] = ordinal;
            }
            return "s" + ordinal.ToString(CultureInfo.InvariantCulture);
        }
    }

    private bool Enabled
    {
        get { lock (_sync) return _path is not null; }
    }

    internal void WriteOpen(OpenCodeSessionOpenKind kind, string? sessionId, OpenCodeSessionOpenKept kept,
        OpenCodeSessionOpenRequest? request, int messages, double applyMs, double frameMs, bool viewHit = false)
    {
        if (Enabled) Write(FormatOpen(kind, Tag(sessionId), kept, request, messages, applyMs, frameMs, viewHit));
    }

    internal void WriteReconcile(bool connected, string? sessionId, OpenCodeSessionOpenRequest request, double applyMs)
    {
        if (Enabled) Write(FormatReconcile(connected, Tag(sessionId), request, applyMs));
    }

    internal static void WriteRefreshFailure(Exception error, bool reconciling)
    {
        if (!reconciling) return;
        OpenCodeRuntimeLog.Shared.Write(OpenCodeRuntimeLog.Source.Reconcile,
            error is OpenCodeTimeoutException ? OpenCodeRuntimeLog.Event.Timeout : OpenCodeRuntimeLog.Event.RefreshFailed,
            hresult: error.HResult, status: (error as OpenCodeApiException)?.StatusCode);
    }

    internal void WritePage(OpenCodeSessionPageKind kind, string? sessionId, OpenCodeSessionOpenRequest request,
        double? applyMs)
    {
        if (Enabled) Write(FormatPage(kind, Tag(sessionId), request, applyMs));
    }

    /// <summary>
    /// Counts one ordinary refresh of the selected session (request sent until applied). A summary line is written
    /// when <see cref="SummaryInterval"/> has passed since the first refresh it covers, so at most one per minute.
    /// </summary>
    internal void NoteRefresh(long bytes, double milliseconds)
    {
        string? line = null;
        lock (_sync)
        {
            if (_path is null) return;
            var now = _timestamp();
            if (_summaryCount == 0) _summaryStarted = now;
            _summaryCount++;
            _summaryBytes += Math.Max(0, bytes);
            _summaryMs += Math.Max(0, milliseconds);
            _summaryMaxMs = Math.Max(_summaryMaxMs, milliseconds);
            if (Stopwatch.GetElapsedTime(_summaryStarted, now) >= SummaryInterval) line = TakeSummary();
        }
        if (line is not null) Write(line);
    }

    private string? TakeSummary()
    {
        if (_summaryCount == 0) return null;
        var line = FormatRefreshSummary(_summaryCount, _summaryBytes / _summaryCount, _summaryMs / _summaryCount, _summaryMaxMs);
        _summaryCount = 0;
        _summaryBytes = 0;
        _summaryMs = _summaryMaxMs = 0;
        return line;
    }

    internal static string FormatOpen(OpenCodeSessionOpenKind kind, string tag, OpenCodeSessionOpenKept kept,
        OpenCodeSessionOpenRequest? request, int messages, double applyMs, double frameMs, bool viewHit = false)
    {
        var line = new StringBuilder("open kind=").Append(kind switch
        {
            OpenCodeSessionOpenKind.Warm => "warm",
            OpenCodeSessionOpenKind.Tail => "tail",
            _ => "cold",
        });
        line.Append(" tag=").Append(SafeTag(tag));
        Append(line, "tabs", kept.Tabs);
        Append(line, "kept", kept.Windows);
        line.Append(" kept_mib=").Append((Math.Max(0, kept.EstimatedBytes) / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture));
        Append(line, "msgs", messages);
        // A window drawn from memory has no request: its fields are absent rather than zero.
        if (kind == OpenCodeSessionOpenKind.Cold && request is { } read) AppendRequest(line, read, messages: false);
        AppendMs(line, "apply_ms", applyMs);
        AppendMs(line, "frame_ms", frameMs);
        line.Append(" view=").Append(viewHit ? "hit" : "miss");
        return line.ToString();
    }

    internal static string FormatReconcile(bool connected, string tag, OpenCodeSessionOpenRequest request, double applyMs)
    {
        var line = new StringBuilder("reconcile result=").Append(connected ? "connected" : "replaced");
        line.Append(" tag=").Append(SafeTag(tag));
        AppendRequest(line, request, messages: true);
        AppendMs(line, "apply_ms", applyMs);
        return line.ToString();
    }

    internal static string FormatPage(OpenCodeSessionPageKind kind, string tag, OpenCodeSessionOpenRequest request,
        double? applyMs)
    {
        var line = new StringBuilder(kind switch
        {
            OpenCodeSessionPageKind.Grow => "grow",
            OpenCodeSessionPageKind.Prefetch => "prefetch",
            OpenCodeSessionPageKind.BackgroundRefresh => "bg-refresh",
            _ => "older",
        });
        line.Append(" tag=").Append(SafeTag(tag));
        AppendRequest(line, request, messages: true);
        if (applyMs is { } apply) AppendMs(line, "apply_ms", apply);
        return line.ToString();
    }

    internal static string FormatRefreshSummary(int count, long meanBytes, double meanMs, double maxMs)
    {
        var line = new StringBuilder("refresh-summary");
        Append(line, "count", count);
        Append(line, "mean_bytes", meanBytes);
        AppendMs(line, "mean_ms", meanMs);
        AppendMs(line, "max_ms", maxMs);
        return line.ToString();
    }

    private static void AppendRequest(StringBuilder line, OpenCodeSessionOpenRequest request, bool messages)
    {
        if (messages) Append(line, "msgs", request.Messages);
        Append(line, "bytes", request.Bytes);
        AppendMs(line, "headers_ms", request.HeadersMs);
        AppendMs(line, "body_ms", request.BodyMs);
        AppendMs(line, "parse_ms", request.ParseMs);
        AppendMs(line, "queue_ms", request.QueueMs);
        AppendMs(line, "accept_ms", request.AcceptMs);
    }

    private static void Append(StringBuilder line, string key, long value)
        => line.Append(' ').Append(key).Append('=').Append(Math.Max(0, value).ToString(CultureInfo.InvariantCulture));

    private static void AppendMs(StringBuilder line, string key, double milliseconds)
        => Append(line, key, double.IsFinite(milliseconds) ? (long)Math.Round(Math.Min(milliseconds, int.MaxValue)) : 0);

    // Only the ordinal form may reach the file, whatever a caller passes.
    private static string SafeTag(string? tag)
    {
        if (tag is not { Length: > 1 and <= 11 } || tag[0] != 's') return "s0";
        for (var i = 1; i < tag.Length; i++)
            if (!char.IsAsciiDigit(tag[i])) return "s0";
        return tag;
    }

    private static string SafeVersion(string? version)
    {
        // The leading dotted number only: whatever follows it is not a version and never reaches the file.
        var length = 0;
        while (version is not null && length < version.Length && length < 24
            && (char.IsAsciiDigit(version[length]) || version[length] == '.')) length++;
        var safe = version?[..length].Trim('.');
        return string.IsNullOrEmpty(safe) ? "0" : safe;
    }

    private void Write(string body)
    {
        lock (_sync)
        {
            if (_path is null) return;
            _pending.Add(_utcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                + " v=" + _version + " " + body);
            // Runaway producers cannot grow the queue past what the file may hold anyway.
            if (_pending.Count > 4096) _pending.RemoveRange(0, _pending.Count - 2048);
            if (_writeScheduled) return;
            _writeScheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(WriteInterval).ConfigureAwait(false);
            Drain();
        });
    }

    /// <summary>
    /// Writes what is queued (and a pending refresh summary) without blocking the caller's thread, and waits for it
    /// no longer than <paramref name="wait"/>: a shutdown never hangs on a slow disk.
    /// </summary>
    internal async Task FlushAsync(TimeSpan wait)
    {
        string? summary;
        lock (_sync) summary = TakeSummary();
        if (summary is not null) Write(summary);
        var drain = Task.Run(Drain);
        try { await drain.WaitAsync(wait).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    private void Drain()
    {
        string[] lines;
        Func<string?>? resolve;
        lock (_sync)
        {
            _writeScheduled = false;
            if (_pending.Count == 0) return;
            lines = _pending.ToArray();
            _pending.Clear();
            resolve = _path;
        }
        try
        {
            if (resolve?.Invoke() is not { Length: > 0 } path) return;
            lock (_fileSync) AppendToFile(path, lines);
        }
        catch (Exception)
        {
            // A diagnostic record must never fail or slow the app: a lost batch is the whole cost.
        }
    }

    private static void AppendToFile(string path, string[] lines)
    {
        var batch = new StringBuilder();
        foreach (var line in lines) batch.Append(line).Append('\n');
        var added = Encoding.UTF8.GetBytes(batch.ToString());
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        var file = new FileInfo(path);
        if ((file.Exists ? file.Length : 0) + added.Length <= MaxBytes)
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(added, 0, added.Length);
            return;
        }
        // Over the cap: keep the newest half (whole lines only), then the new lines.
        var existing = File.ReadAllBytes(path);
        var kept = NewestLines(existing, Math.Max(0, MaxBytes / 2 - added.Length));
        var tail = NewestLines(added, MaxBytes / 2);
        using var rewritten = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        rewritten.Write(kept);
        rewritten.Write(tail);
    }

    /// <summary>The longest run of whole lines at the end of <paramref name="text"/> within <paramref name="budget"/> bytes.</summary>
    internal static ReadOnlySpan<byte> NewestLines(ReadOnlySpan<byte> text, int budget)
    {
        if (text.Length <= budget) return text;
        if (budget <= 0) return ReadOnlySpan<byte>.Empty;
        var start = text.Length - budget;
        // The byte before `start` ends a line only if it is the separator; otherwise skip the cut line.
        if (text[start - 1] != (byte)'\n')
        {
            var next = text[start..].IndexOf((byte)'\n');
            if (next < 0) return ReadOnlySpan<byte>.Empty;
            start += next + 1;
        }
        return text[start..];
    }
}
