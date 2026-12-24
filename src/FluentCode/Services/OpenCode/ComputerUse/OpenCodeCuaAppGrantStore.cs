using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentCode.Services.Configuration;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal enum OpenCodeCuaGrantDecision { Deny, AllowSession, AllowAlways }

internal sealed record OpenCodeCuaAppIdentity(string DisplayName, string? Aumid, string? ExecutablePath)
{
    internal bool IsValid => !string.IsNullOrWhiteSpace(Aumid)
        || !string.IsNullOrWhiteSpace(ExecutablePath) && Path.IsPathFullyQualified(ExecutablePath);

    // Never fall back to a shared host executable when an AUMID distinguishes the app.
    internal bool Matches(OpenCodeCuaAppIdentity other)
        => Aumid is not null || other.Aumid is not null
            ? Aumid is not null && string.Equals(Aumid, other.Aumid, StringComparison.Ordinal)
            : ExecutablePath is not null && string.Equals(ExecutablePath, other.ExecutablePath, StringComparison.OrdinalIgnoreCase);

    internal static OpenCodeCuaAppIdentity ReadNative(JsonElement result)
    {
        var authorization = result.GetProperty("authorization");
        var attributes = authorization.GetProperty("attributes");
        var name = OpenCodeCuaJson.String(result, "name");
        if (name is null || name != OpenCodeCuaJson.String(authorization, "name"))
            throw new OpenCodeCuaRefusal("无法验证 Windows 应用标识。");
        return new(name, Read("windows.aumid"), Read("windows.executablePath"));

        string? Read(string field)
            => attributes.TryGetProperty(field, out var values)
                ? values.EnumerateArray().Select(value => value.GetString()).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                : null;
    }
}

/// <summary>Process-wide persisted decisions; ephemeral decisions belong to a single peer attachment.</summary>
internal sealed class OpenCodeCuaAppGrantStore
{
    private static readonly Lazy<OpenCodeCuaAppGrantStore> Default = new(() => new(AppDataPaths.GetRootDirectory(null)));
    internal static OpenCodeCuaAppGrantStore Shared => Default.Value;
    private readonly object _sync = new();
    private readonly string _path;

    internal OpenCodeCuaAppGrantStore(string root) => _path = Path.Combine(root, "cua-app-grants.json");
    internal event EventHandler? RememberedChanged;
    internal event EventHandler<OpenCodeCuaAppIdentity?>? RememberedRevoked;

    internal IReadOnlyList<OpenCodeCuaAppIdentity> Remembered()
    {
        lock (_sync) return Read();
    }

    internal bool Allows(OpenCodeCuaAppIdentity app) => app.IsValid && Remembered().Any(grant => grant.Matches(app));

    internal void Remember(OpenCodeCuaAppIdentity app)
    {
        if (!app.IsValid) throw new ArgumentException("Windows 应用没有可授权的标识。", nameof(app));
        lock (_sync)
        {
            var grants = Read().Where(grant => !grant.Matches(app)).ToList();
            grants.Add(app);
            Write(grants);
        }
        RememberedChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void Revoke(OpenCodeCuaAppIdentity app)
    {
        lock (_sync) Write(Read().Where(grant => !grant.Matches(app)).ToArray());
        RememberedRevoked?.Invoke(this, app);
        RememberedChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void RevokeAll()
    {
        lock (_sync) Write([]); // Explicit revoke-all also repairs an unreadable grants file.
        RememberedRevoked?.Invoke(this, null);
        RememberedChanged?.Invoke(this, EventArgs.Empty);
    }

    private IReadOnlyList<OpenCodeCuaAppIdentity> Read()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            var grants = JsonSerializer.Deserialize<OpenCodeCuaAppIdentity[]>(stream);
            if (grants is null || grants.Any(grant => grant is null || !grant.IsValid))
                throw new InvalidDataException("已记住的 CUA 应用授权无效。");
            return grants;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    private void Write(IReadOnlyList<OpenCodeCuaAppIdentity> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

internal sealed class OpenCodeCuaSessionGrants
{
    private readonly object _sync = new();
    private readonly List<OpenCodeCuaAppIdentity> _grants = [];
    internal bool Allows(OpenCodeCuaAppIdentity app)
    {
        lock (_sync) return app.IsValid && _grants.Any(grant => grant.Matches(app));
    }

    internal void Allow(OpenCodeCuaAppIdentity app)
    {
        lock (_sync)
            if (app.IsValid && !_grants.Any(grant => grant.Matches(app))) _grants.Add(app);
    }

    internal void Clear()
    {
        lock (_sync) _grants.Clear();
    }

    internal IReadOnlyList<OpenCodeCuaAppIdentity> Snapshot()
    {
        lock (_sync) return _grants.ToArray();
    }
}
