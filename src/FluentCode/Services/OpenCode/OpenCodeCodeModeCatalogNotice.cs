using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;

namespace FluentCode.Services.OpenCode;

internal enum OpenCodeCatalogChange
{
    AddedNamespace, AddedTool, ChangedNamespace, ChangedTool, RemovedNamespace, RemovedTool, AddedSkill, RemovedSkill,
}

/// <summary>A read-only projection of facts in the bounded instruction body; the original is kept verbatim.</summary>
internal sealed record OpenCodeCodeModeCatalogNotice(
    string Body, bool Replaced, ImmutableArray<(OpenCodeCatalogChange Kind, string Name)> Changes, string Summary)
{
    internal const string Title = "Code Mode 工具目录更新";
    private const string Replacement = "This catalog supersedes the previous Code Mode tool catalog.";
    private const string Identifier = @"[A-Za-z0-9_$][A-Za-z0-9_$./:-]{0,255}";
    private static readonly Regex NamespaceBullet = new(@"^(" + Identifier + @") \(\d+ tools?\b", RegexOptions.CultureInvariant);
    private static readonly Regex QuotedNamespace = new("`(" + Identifier + ")`", RegexOptions.CultureInvariant);
    // toolExpression emits dot identifiers or JSON-string bracket segments, including mixed and nested paths.
    private static readonly Regex ToolPath = new("""\btools(?:\.[A-Za-z_$][A-Za-z0-9_$]*|\["(?:[^"\\\r\n]|\\.)*"\])+""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex SkillId = new("^" + Identifier + "$", RegexOptions.CultureInvariant);

    // The caller supplies the existing instruction projection's bounded body.
    internal static OpenCodeCodeModeCatalogNotice Parse(string body)
    {
        var changes = ImmutableArray.CreateBuilder<(OpenCodeCatalogChange Kind, string Name)>();
        var seen = new HashSet<(OpenCodeCatalogChange, string)>();
        var rest = body.AsSpan(OpenCodeInstructionNoticeProjection.CodeModeCatalogPrefix.Length).TrimStart();
        var replaced = rest.StartsWith(Replacement, StringComparison.Ordinal);
        if (replaced) rest = rest[Replacement.Length..];
        OpenCodeCatalogChange? listing = null;

        void Add(OpenCodeCatalogChange kind, string name)
        {
            if (seen.Add((kind, name))) changes.Add((kind, name));
        }
        void ReadMatches(OpenCodeCatalogChange kind, Regex regex, string text, int group)
        {
            listing = null;
            foreach (Match match in regex.Matches(text))
                Add(kind, match.Groups[group].Value);
        }
        foreach (var raw in rest.EnumerateLines())
        {
            var line = raw.Trim();
            if (line.SequenceEqual("New tools are available:") || line.SequenceEqual("New tools are available in addition to those previously listed:"))
                listing = OpenCodeCatalogChange.AddedTool;
            else if (line.SequenceEqual("Changed tool listings supersede the previously listed ones:"))
                listing = OpenCodeCatalogChange.ChangedTool;
            else if (line.SequenceEqual("New skills are available in addition to those previously listed:"))
                listing = OpenCodeCatalogChange.AddedSkill;
            else if (line.StartsWith("New tool namespaces are available:", StringComparison.Ordinal))
                ReadMatches(OpenCodeCatalogChange.AddedNamespace, QuotedNamespace, line.ToString(), 1);
            else if (line.StartsWith("The following namespace inventories changed;", StringComparison.Ordinal))
                ReadMatches(OpenCodeCatalogChange.ChangedNamespace, QuotedNamespace, line.ToString(), 1);
            else if (line.StartsWith("The following tool namespaces are no longer available and must not be used:", StringComparison.Ordinal))
                ReadMatches(OpenCodeCatalogChange.RemovedNamespace, QuotedNamespace, line.ToString(), 1);
            else if (line.StartsWith("The following tools are no longer available and must not be called:", StringComparison.Ordinal))
                ReadMatches(OpenCodeCatalogChange.RemovedTool, ToolPath, line.ToString(), 0);
            else if (line.StartsWith("The following skill IDs are no longer available and must not be used:", StringComparison.Ordinal))
            {
                listing = null;
                var ids = line[(line.IndexOf(':') + 1)..].Trim().TrimEnd('.');
                foreach (var range in ids.Split(','))
                {
                    var id = ids[range].Trim().Trim('`').ToString();
                    if (SkillId.IsMatch(id)) Add(OpenCodeCatalogChange.RemovedSkill, id);
                }
            }
            else if (listing is OpenCodeCatalogChange.AddedTool or OpenCodeCatalogChange.ChangedTool
                && line.StartsWith("- ", StringComparison.Ordinal))
            {
                var item = line[2..].TrimStart().TrimStart('`').ToString();
                var tool = ToolPath.Match(item);
                if (tool.Success && tool.Index == 0) Add(listing.Value, tool.Value);
                else if (listing == OpenCodeCatalogChange.AddedTool && NamespaceBullet.Match(item) is { Success: true } ns)
                    Add(OpenCodeCatalogChange.AddedNamespace, ns.Groups[1].Value);
            }
            else if (listing == OpenCodeCatalogChange.AddedSkill && line.StartsWith("<id>", StringComparison.Ordinal)
                && line.EndsWith("</id>", StringComparison.Ordinal))
            {
                var id = line[4..^5].ToString();
                if (SkillId.IsMatch(id)) Add(OpenCodeCatalogChange.AddedSkill, id);
            }
            else if (listing != OpenCodeCatalogChange.AddedSkill || !line.StartsWith("<", StringComparison.Ordinal))
                listing = null;
        }

        var details = changes.ToImmutable();
        var summary = new List<string>(3);
        void Summarize(string action, OpenCodeCatalogChange ns, OpenCodeCatalogChange tool, OpenCodeCatalogChange? skill = null)
        {
            var names = details.Where(change => change.Kind == ns || change.Kind == tool || change.Kind == skill)
                .Where(change => change.Kind != tool || !details.Any(parent => parent.Kind == ns
                    && change.Name.StartsWith("tools." + parent.Name + ".", StringComparison.Ordinal)))
                .Select(change => change.Kind == tool ? OpenCodeCuaPresentation.Find(change.Name)?.Name
                    ?? change.Name["tools".Length..].TrimStart('.') : change.Name)
                .Select(OpenCodeCuaPresentation.DisplayIdentity)
                .Distinct(StringComparer.Ordinal).Take(3).ToArray();
            if (names.Length == 0) return;
            var shown = string.Join("、", names.Take(2).Select(name => name.Length <= 32
                ? name : name[..(char.IsHighSurrogate(name[31]) ? 31 : 32)] + "…"));
            summary.Add(action + " " + shown + (names.Length > 2 ? " 等" : string.Empty));
        }
        if (!replaced)
        {
            Summarize("新增", OpenCodeCatalogChange.AddedNamespace, OpenCodeCatalogChange.AddedTool, OpenCodeCatalogChange.AddedSkill);
            Summarize("变更", OpenCodeCatalogChange.ChangedNamespace, OpenCodeCatalogChange.ChangedTool);
            Summarize("移除", OpenCodeCatalogChange.RemovedNamespace, OpenCodeCatalogChange.RemovedTool, OpenCodeCatalogChange.RemovedSkill);
        }
        return new(body, replaced, details, replaced ? "已替换为最新目录" : summary.Count > 0
            ? string.Join(" · ", summary) : "工具目录已更新");
    }
}
