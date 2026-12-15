using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FluentCode.Services.OpenCode.ComputerUse;

/// <summary>Only the geometry observed on this native connection may authorize coordinate conversion.</summary>
internal sealed class OpenCodeCuaCoordinates
{
    private sealed record Frame(double Width, double Height, uint? PixelWidth = null, uint? PixelHeight = null);
    private readonly Dictionary<(string App, string Window), Frame> _frames = new();

    internal void Prepare(JsonObject parameters)
    {
        string[] axes = parameters.ContainsKey("x") ? ["x", "y"]
            : parameters.ContainsKey("fromX") ? ["fromX", "fromY", "toX", "toY"] : [];
        if (axes.Length == 0) return;
        var key = (parameters["appHandle"]!.GetValue<string>(), parameters["windowId"]!.GetValue<string>());
        if (!_frames.TryGetValue(key, out var frame) || frame.Width <= 0 || frame.Height <= 0)
            throw new OpenCodeCuaRefusal("请先读取目标窗口的最新状态，再使用坐标。");
        var relative = parameters["relative"]?.GetValue<bool>() == true;
        if (!relative && frame.PixelWidth is null)
            throw new OpenCodeCuaRefusal("请先截取目标窗口的最新截图，再使用绝对像素坐标。");
        parameters.Remove("relative");
        for (var i = 0; i < axes.Length; i++)
        {
            var size = i % 2 == 0 ? frame.Width : frame.Height;
            var pixels = i % 2 == 0 ? frame.PixelWidth : frame.PixelHeight;
            var value = parameters[axes[i]]!.Deserialize<double>();
            if (!double.IsFinite(value) || value < 0 || (relative ? value > 999 || value != Math.Truncate(value) : value >= pixels!.Value))
                throw new OpenCodeCuaRefusal("坐标超出目标窗口或截图范围。");
            parameters[axes[i]] = relative ? Math.Min(value * size / 1000, Math.Max(0, size - 1)) : value * size / pixels!.Value;
        }
    }

    internal void InvalidateScreenshot(string app, string window)
    {
        if (_frames.TryGetValue((app, window), out var frame))
            _frames[(app, window)] = new(frame.Width, frame.Height);
    }

    internal void Observe(string method, string app, string? window, JsonNode result)
    {
        if (method == "screenshot")
        {
            if (window is null || result["windowId"]!.GetValue<string>() != window)
                throw new OpenCodeCuaRefusal("CUA 截图不属于请求的窗口。");
            var frame = FrameFrom(result);
            _frames[(app, window)] = frame with
            {
                PixelWidth = result["pixelWidth"]!.GetValue<uint>(), PixelHeight = result["pixelHeight"]!.GetValue<uint>(),
            };
            return;
        }
        if (method is not ("getState" or "listWindows")) return;
        var windows = (method == "getState" ? result["windows"]! : result).AsArray();
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in windows)
        {
            var id = item!["windowId"]!.GetValue<string>();
            var frame = FrameFrom(item);
            observed.Add(id);
            if (!_frames.TryGetValue((app, id), out var old) || old.Width != frame.Width || old.Height != frame.Height)
                _frames[(app, id)] = frame;
        }
        foreach (var key in _frames.Keys.Where(key => key.App == app && !observed.Contains(key.Window)).ToArray())
            _frames.Remove(key);
    }

    private static Frame FrameFrom(JsonNode item)
        => new(item["bounds"]!["width"]!.GetValue<double>(), item["bounds"]!["height"]!.GetValue<double>());
}
