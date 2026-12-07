using System.Collections.Generic;
using System.Text;
using FluentCode.Services.OpenCode;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using FluentCode.Services.Rendering;

namespace FluentCode.Pages.OpenCode;

internal sealed record OpenCodeMarkdownSegment(string Text, bool IsImage = false, string Alt = "", string? Title = null);

/// <summary>Shared full-render conversion used by the native presenter and offline cadence regressions.</summary>
internal static class OpenCodeMarkdownTextPlan
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();
    private static readonly SafeContentRenderer Renderer = new();

    internal static (string Html, string SafeHtml) Build(string source)
    {
        var html = Markdown.ToHtml(source, Pipeline);
        return (html, Renderer.SanitizeHtml(html));
    }

    /// <summary>把连续的空白（含换行）折叠为单个空格；行首（段首或 &lt;br&gt; 之后）丢弃前导折叠空白，避免软换行后的换行符变成行首空格。</summary>
    internal static string NormalizeInlineText(string text, bool atLineStart = false)
    {
        if (text.Length == 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        var previousWasSpace = atLineStart;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    sb.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                previousWasSpace = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// The sanitizer removes every link target, so a link that is shown has none. The session a shown link names is
    /// recovered from the generated HTML: only when the generated links are the shown links, one for one and with the
    /// same text, and only through the session grammar (<c>[words](ses_…)</c>, <c>[words](/ses_…)</c>,
    /// <c>[words](opencode://session/ses_…)</c>). Any other target stays unread. One entry per shown link: the
    /// session's id, or null.
    /// </summary>
    internal static IReadOnlyList<string?> SessionTargets(IReadOnlyList<AngleSharp.Dom.IElement> shown, IReadOnlyList<AngleSharp.Dom.IElement> generated)
    {
        var named = new string?[shown.Count];
        if (shown.Count != generated.Count) return named;
        for (var i = 0; i < named.Length; i++)
            if (generated[i].TextContent == shown[i].TextContent)
                named[i] = OpenCodeSessionLink.SessionId(generated[i].GetAttribute("href"), linkTarget: true);
        return named;
    }
}

/// <summary>Only Markdown AST image nodes become image requests. HTML, code and escaped syntax stay text.</summary>
internal static class OpenCodeMarkdownImagePlan
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePreciseSourceLocation().Build();
    internal static IReadOnlyList<OpenCodeMarkdownSegment> Build(string source)
    {
        var document = Markdown.Parse(source, Pipeline);
        var result = new List<OpenCodeMarkdownSegment>();
        var offset = 0;
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (!link.IsImage || link.Span.Start < offset || link.Span.End < link.Span.Start) continue;
            if (link.Span.Start > offset) result.Add(new(source[offset..link.Span.Start]));
            var alt = new StringBuilder();
            foreach (var node in link.Descendants())
            {
                if (node is LiteralInline literal) alt.Append(literal.Content.ToString());
                else if (node is CodeInline code) alt.Append(code.Content);
            }
            result.Add(new(link.Url ?? string.Empty, true, alt.ToString(), link.Title));
            offset = link.Span.End + 1;
        }
        if (offset < source.Length) result.Add(new(source[offset..]));
        return result;
    }
}
