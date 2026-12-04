using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Configuration;
using FluentCode.Services.Rendering;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace FluentCode.Pages.OpenCode;

/// <summary>One warm, isolated browser per XAML root. The host is a sibling of the app frame, never a transcript child.</summary>
internal sealed class OpenCodeMathRenderer
{
    private static readonly ConditionalWeakTable<XamlRoot, OpenCodeMathRenderer> Renderers = new();
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Panel _root;
    private readonly Canvas _host = new() { Width = 0, Height = 0, Opacity = 0, IsHitTestVisible = false };
    private readonly DispatcherQueueTimer _idle;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly OpenCodeMathLru<OpenCodeMathSvgKey, MathSvgDocument?> _svgCache =
        new(512, 24 * 1024 * 1024, value => 2 * (value?.Svg.Length ?? 0));
    private readonly OpenCodeMathLru<OpenCodeMathRasterKey, MathRaster?> _rasterCache =
        new(512, 48 * 1024 * 1024, value => value?.Png.Length ?? 0);
    private readonly Dictionary<OpenCodeMathSvgKey, TaskCompletionSource<MathSvgDocument?>> _svgPending = new();
    private readonly Dictionary<OpenCodeMathRasterKey, Task<MathRaster?>> _rasterPending = new();
    private readonly Queue<OpenCodeMathSvgKey> _queue = new();
    private WebView2? _worker;
    private bool _draining, _disposed;

    private OpenCodeMathRenderer(Panel root)
    {
        _root = root;
        _idle = root.DispatcherQueue.CreateTimer();
        _idle.Interval = TimeSpan.FromSeconds(45);
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => CloseWorker();
    }

    internal static OpenCodeMathRenderer? Find(XamlRoot? xamlRoot) =>
        xamlRoot?.Content is Panel panel ? Renderers.GetValue(xamlRoot, _ => new(panel)) : null;

    internal static void Release(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null || !Renderers.TryGetValue(xamlRoot, out var renderer)) return;
        Renderers.Remove(xamlRoot);
        renderer.Dispose();
    }

    internal Task<MathRaster?> RenderAsync(OpenCodeMathFormula formula, uint argb, double fontSize, double scale)
    {
        if (_disposed || formula.Tex.Length is 0 or > OpenCodeMathPolicy.MaximumSourceLength)
            return Task.FromResult<MathRaster?>(null);
        TouchIdle();
        var key = new OpenCodeMathRasterKey(new(formula.Tex, formula.Display), argb,
            (int)Math.Round(fontSize * 10), (int)Math.Round(scale * 100));
        if (_rasterCache.TryGet(key, out var raster)) return Task.FromResult(raster);
        if (_rasterPending.TryGetValue(key, out var pending)) return pending;
        var task = RasterAsync(key);
        if (!task.IsCompleted) _rasterPending.Add(key, task);
        return task;
    }

    private async Task<MathRaster?> RasterAsync(OpenCodeMathRasterKey key)
    {
        try
        {
            var document = await SvgAsync(key.Svg);
            if (document is null || _disposed) return null;
            var token = _lifetime.Token;
            var raster = await Task.Run(() => OpenCodeMathRasterizer.Rasterize(document, key.Argb,
                key.FontSizeTenths / 10.0, key.ScaleHundredths / 100.0), token);
            if (_disposed) return null;
            _rasterCache.Add(key, raster);
            return raster;
        }
        catch (Exception) { return null; }
        finally { _rasterPending.Remove(key); }
    }

    private Task<MathSvgDocument?> SvgAsync(OpenCodeMathSvgKey key)
    {
        if (_svgCache.TryGet(key, out var cached)) return Task.FromResult(cached);
        if (_svgPending.TryGetValue(key, out var existing)) return existing.Task;
        var pending = new TaskCompletionSource<MathSvgDocument?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _svgPending.Add(key, pending);
        _queue.Enqueue(key);
        _idle.Stop();
        if (!_draining)
        {
            _draining = true;
            // Low priority lets all native views loaded in this UI turn join the same WebView call.
            if (!_root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () => await DrainAsync()))
                Dispose();
        }
        return pending.Task;
    }

    private async Task DrainAsync()
    {
        try
        {
            while (!_disposed && _queue.Count > 0)
            {
                var batch = new OpenCodeMathSvgKey[Math.Min(OpenCodeMathPolicy.MaximumBatchSize, _queue.Count)];
                for (var i = 0; i < batch.Length; i++) batch[i] = _queue.Dequeue();
                try
                {
                    var token = _lifetime.Token;
                    var worker = await EnsureWorkerAsync(token);
                    var results = await ExecuteBatchAsync(worker, batch, token);
                    for (var i = 0; i < batch.Length; i++)
                    {
                        if (_disposed) return;
                        _svgCache.Add(batch[i], results[i]);
                        _svgPending.Remove(batch[i], out var request);
                        request?.TrySetResult(results[i]);
                    }
                }
                catch (Exception)
                {
                    CloseWorker();
                    // A worker failure is not a TeX failure: future requests may start a fresh worker.
                    foreach (var request in _svgPending.Values) request.TrySetResult(null);
                    _svgPending.Clear();
                    _queue.Clear();
                    return;
                }
            }
        }
        finally { _draining = false; TouchIdle(); }
    }

    private async Task<CoreWebView2> EnsureWorkerAsync(CancellationToken ct)
    {
        if (_worker?.CoreWebView2 is { } alreadyWarm) return alreadyWarm;
        var view = new WebView2 { Width = 1, Height = 1, IsTabStop = false, IsHitTestVisible = false };
        _worker = view;
        _root.Children.Add(_host);
        _host.Children.Add(view);
        var userData = Path.Combine(AppDataPaths.GetRootDirectory(null), "Math", "UserData");
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, null)
            .AsTask().WaitAsync(StartupTimeout, ct);
        await view.EnsureCoreWebView2Async(env).AsTask().WaitAsync(StartupTimeout, ct);
        var core = view.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsWebMessageEnabled = true;
        core.SetVirtualHostNameToFolderMapping("math.aif.invalid", Path.Combine(AppContext.BaseDirectory, "Assets",
            "OpenCode", "Math"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!OpenCodeMathPolicy.AllowsResource(e.Request.Uri))
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Type: text/plain");
        };
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != OpenCodeMathPolicy.Index;
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;

        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavigation(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args) => loaded.TrySetResult(args.IsSuccess);
        core.NavigationCompleted += OnNavigation;
        try
        {
            core.Navigate(OpenCodeMathPolicy.Index);
            if (!await loaded.Task.WaitAsync(StartupTimeout, ct))
                throw new IOException("MathJax assets could not load.");
        }
        finally { core.NavigationCompleted -= OnNavigation; }
        return core;
    }

    private static async Task<MathSvgDocument?[]> ExecuteBatchAsync(CoreWebView2 core, OpenCodeMathSvgKey[] batch, CancellationToken ct)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var rendered = new TaskCompletionSource<MathSvgDocument?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (args.Source != OpenCodeMathPolicy.Index) return;
            try
            {
                var json = args.WebMessageAsJson;
                if (json.Length > 2 * OpenCodeMathPolicy.MaximumBatchSize * OpenCodeMathPolicy.MaximumSvgLength)
                    throw new InvalidDataException("MathJax batch output exceeds the size limit.");
                using var message = JsonDocument.Parse(json);
                var root = message.RootElement;
                if (root.GetProperty("token").GetString() != nonce) return;
                var results = root.GetProperty("results");
                if (results.ValueKind != JsonValueKind.Array || results.GetArrayLength() != batch.Length)
                    throw new InvalidDataException("MathJax returned an invalid batch.");
                rendered.TrySetResult(results.EnumerateArray().Select(result =>
                    result.ValueKind == JsonValueKind.Object
                    && result.GetProperty("svg").GetString() is { Length: <= OpenCodeMathPolicy.MaximumSvgLength } svg
                        ? new MathSvgDocument(svg, result.GetProperty("widthEx").GetDouble(), result.GetProperty("heightEx").GetDouble(),
                            result.GetProperty("verticalAlignEx").GetDouble())
                        : null).ToArray());
            }
            catch (Exception ex) { rendered.TrySetException(ex); }
        }

        void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args) =>
            rendered.TrySetException(new IOException("MathJax WebView process stopped."));

        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += OnProcessFailed;
        try
        {
            var script = $"window.renderMathBatch({JsonSerializer.Serialize(batch, JsonOptions)}, {JsonSerializer.Serialize(nonce)})";
            await core.ExecuteScriptAsync(script).AsTask().WaitAsync(BatchTimeout, ct);
            return await rendered.Task.WaitAsync(BatchTimeout, ct);
        }
        finally
        {
            core.WebMessageReceived -= OnMessage;
            core.ProcessFailed -= OnProcessFailed;
        }
    }

    private void TouchIdle()
    {
        if (_disposed || _draining || _worker is null) return;
        _idle.Stop();
        _idle.Start();
    }

    private void CloseWorker()
    {
        _idle.Stop();
        if (_worker is not { } view) return;
        _worker = null;
        _host.Children.Remove(view);
        _root.Children.Remove(_host);
        view.Close();
    }

    private void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        CloseWorker();
        foreach (var request in _svgPending.Values) request.TrySetResult(null);
        _svgPending.Clear();
        _queue.Clear();
    }
}
