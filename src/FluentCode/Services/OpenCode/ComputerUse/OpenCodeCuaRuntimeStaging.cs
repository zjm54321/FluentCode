using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Configuration;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal sealed record OpenCodeCuaStagedRuntime(string Directory, string Executable, string RuntimeKey);

internal sealed class OpenCodeCuaRuntimeStaging
{
    private const string ManifestName = "cua-runtime-manifest.json";
    private const string HelperName = "dsh-cua-windows.exe";
    private readonly string _bundle;
    private readonly string _root;
    private sealed record Payload(string Path, string Sha256, long Bytes);

    internal OpenCodeCuaRuntimeStaging(string? bundle = null, string? dataRoot = null)
    {
        _bundle = bundle ?? Path.Combine(AppContext.BaseDirectory, "CuaRuntime");
        _root = Path.Combine(dataRoot ?? AppDataPaths.GetRootDirectory(null), "CuaRuntime");
    }

    internal async Task<OpenCodeCuaStagedRuntime> StageAsync(CancellationToken ct)
    {
        RejectLink(_bundle);
        var manifestPath = Path.Combine(_bundle, ManifestName);
        RejectLink(manifestPath);
        var manifest = await File.ReadAllBytesAsync(manifestPath, ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(manifest);
        var body = document.RootElement;
        if (!body.GetProperty("schemaVersion").ValueEquals(1) || OpenCodeCuaJson.String(body, "helperExe") != HelperName
            || OpenCodeCuaJson.String(body, "runtimeId") != "win-x64")
            throw Invalid();

        var files = new Dictionary<string, Payload>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in body.GetProperty("files").EnumerateArray())
        {
            var path = OpenCodeCuaJson.String(item, "path");
            var hash = OpenCodeCuaJson.String(item, "sha256");
            if (path is null || path.Split('/').Any(segment => segment.Length == 0
                    || segment.EndsWith('.') || segment.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')))
                || string.Equals(path, ManifestName, StringComparison.OrdinalIgnoreCase)
                || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit)
                || !item.GetProperty("bytes").TryGetInt64(out var bytes) || bytes < 0
                || !files.TryAdd(path, new(path, hash.ToLowerInvariant(), bytes))) throw Invalid();
        }
        if (!files.TryGetValue(HelperName, out var exe) || exe.Path != HelperName || exe.Bytes == 0) throw Invalid();

        // Fail before writing anything if any shipped payload is missing, unlisted or has changed.
        await VerifyAsync(_bundle, files, staged: false, ct).ConfigureAwait(false);
        var staged = Path.Combine(_root, Convert.ToHexStringLower(SHA256.HashData(manifest)));
        Directory.CreateDirectory(_root);
        RejectLink(_root);
        if (!Directory.Exists(staged))
        {
            var temporary = Path.Combine(_root, ".stage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            try
            {
                foreach (var entry in files.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    var to = Path.Combine(temporary, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(SafePath(_bundle, entry.Path), to);
                }
                await VerifyAsync(temporary, files, staged: true, ct).ConfigureAwait(false);
                try { Directory.Move(temporary, staged); }
                catch (IOException) when (Directory.Exists(staged)) { } // Another verified staging operation won.
            }
            finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); }
        }
        await VerifyAsync(staged, files, staged: true, ct).ConfigureAwait(false);
        return new(staged, Path.Combine(staged, HelperName), exe.Sha256);
    }

    private static async Task VerifyAsync(string root, Dictionary<string, Payload> files, bool staged, CancellationToken ct)
    {
        RejectLink(root);
        // Never enumerate through a junction. Only the helper's known diagnostic file may appear outside the manifest.
        var directories = new Stack<string>();
        directories.Push(root);
        while (directories.TryPop(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                ct.ThrowIfCancellationRequested();
                var attributes = RejectLink(entry);
                if (attributes.HasFlag(FileAttributes.Directory)) { directories.Push(entry); continue; }
                var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                if (!files.ContainsKey(relative) && relative != (staged ? "dsh-cua-windows.log" : ManifestName))
                    throw Invalid();
            }
        }
        foreach (var entry in files.Values)
        {
            await using var stream = new FileStream(SafePath(root, entry.Path), FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, useAsync: true);
            if (stream.Length != entry.Bytes
                || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)) != entry.Sha256)
                throw Invalid();
        }
    }

    private static string SafePath(string root, string relative)
    {
        var path = root;
        foreach (var segment in relative.Split('/'))
        {
            path = Path.Combine(path, segment);
            RejectLink(path);
        }
        return path;
    }

    private static FileAttributes RejectLink(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
        return attributes;
    }

    private static InvalidDataException Invalid() => new("CUA 运行时文件未通过完整性验证。");
}
