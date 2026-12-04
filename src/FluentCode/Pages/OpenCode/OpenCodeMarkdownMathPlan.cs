using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FluentCode.Pages.OpenCode;

internal sealed record OpenCodeMathFormula(string Tex, string Source, bool Display);
internal readonly record struct OpenCodeMathMatch(int Offset, int Length, OpenCodeMathFormula Formula);

/// <summary>Extracts TeX before Markdown can interpret its punctuation; only non-HTML text tokens reach the sanitizer.</summary>
internal sealed class OpenCodeMarkdownMathPlan
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UsePreciseSourceLocation().EnableTrackTrivia().Build();

    private readonly string _prefix;
    private readonly List<OpenCodeMathFormula> _formulas = new();
    internal string MarkdownSource { get; private set; }
    internal IReadOnlyList<OpenCodeMathFormula> Formulas => _formulas;

    private OpenCodeMarkdownMathPlan(string source)
    {
        MarkdownSource = source;
        _prefix = "FluentCodeMath" + Guid.NewGuid().ToString("N") + "Q";
    }

    internal static OpenCodeMarkdownMathPlan Build(string source)
    {
        var plan = new OpenCodeMarkdownMathPlan(source);
        if (!source.Contains('$') && !source.Contains(@"\(", StringComparison.Ordinal)
            && !source.Contains(@"\[", StringComparison.Ordinal) && !source.Contains("```", StringComparison.Ordinal))
            return plan;

        var document = Markdown.Parse(source, Pipeline);
        var protectedRanges = new List<(int Start, int End, FencedCodeBlock? Fence)>();
        void Protect(SourceSpan span, FencedCodeBlock? fence = null)
        {
            if (span.Start >= 0 && span.End >= span.Start && span.End < source.Length)
                protectedRanges.Add((span.Start, span.End + 1, fence));
        }
        foreach (var node in document.Descendants())
        {
            switch (node)
            {
                case FencedCodeBlock fence:
                    var end = fence.Lines.Count > 0
                        ? Math.Max(fence.Span.End, fence.Lines.Lines![fence.Lines.Count - 1].Slice.End)
                        : fence.Span.End;
                    // Until the fence closes, Markdig can report only its opening line in Span.
                    Protect(new SourceSpan(fence.Span.Start, end), fence);
                    break;
                case CodeBlock or CodeInline or HtmlBlock or HtmlInline or AutolinkInline or LinkReferenceDefinition:
                    Protect(node.Span);
                    break;
                case LinkInline { IsImage: true } image:
                    Protect(image.Span);
                    break;
                case LinkInline link:
                    if (!string.IsNullOrEmpty(link.Url)) Protect(link.UrlSpan);
                    if (!string.IsNullOrEmpty(link.Title)) Protect(link.TitleSpan);
                    break;
            }
        }

        var ranges = protectedRanges.OrderBy(r => r.Start).ThenByDescending(r => r.End).ToArray();
        var output = new StringBuilder(source.Length);
        var copyFrom = 0;
        void Replace(int start, int end, string replacement)
        {
            output.Append(source, copyFrom, start - copyFrom).Append(replacement);
            copyFrom = end;
        }
        bool CanAdd(int length) => length is > 0 and <= OpenCodeMathPolicy.MaximumSourceLength
            && plan._formulas.Count < OpenCodeMathPolicy.MaximumFormulas;
        string Add(string tex, string raw, bool display)
        {
            var index = plan._formulas.Count;
            plan._formulas.Add(new(tex, raw, display));
            return plan._prefix + index.ToString("D3", CultureInfo.InvariantCulture) + "Q";
        }

        var rangeIndex = 0;
        for (var i = 0; i < source.Length;)
        {
            while (rangeIndex < ranges.Length && ranges[rangeIndex].End <= i) rangeIndex++;
            var limit = rangeIndex < ranges.Length ? ranges[rangeIndex].Start : source.Length;
            if (i >= limit)
            {
                var range = ranges[rangeIndex++];
                if (range.Start == i && range.Fence is { FencedChar: '`', Info: "math" } fence
                    && fence.ClosingFencedCharCount >= fence.OpeningFencedCharCount && fence.Lines.Count > 0)
                {
                    var tex = fence.Lines.ToString().Trim();
                    if (CanAdd(tex.Length))
                    {
                        var lines = fence.Lines.Lines!;
                        var start = lines[0].Slice.Start;
                        var end = lines[fence.Lines.Count - 1].Slice.End + 1;
                        // Keep the original fences and surrounding list/quote syntax. The sanitized pre contains only the token.
                        if (start >= range.Start && end <= range.End && end >= start)
                            Replace(start, end, Add(tex, source[range.Start..range.End], display: true));
                    }
                }
                i = range.End;
                continue;
            }

            var startChar = source[i];
            var pairedSlash = startChar == '\\' && i + 1 < limit && source[i + 1] is '(' or '[' && !Escaped(source, i);
            if (!pairedSlash && startChar != '$') { i++; continue; }
            var size = 2;
            var display = pairedSlash && source[i + 1] == '[';
            if (!pairedSlash)
            {
                var start = i;
                while (i < limit && source[i] == '$') i++;
                size = i - start;
                if (size > 2 || Escaped(source, start)) continue;
                display = size == 2;
                if (!display && (i >= limit || char.IsWhiteSpace(source[i]) || IsShellExpansion(source, i, limit)
                    || char.IsDigit(source[i]) && start > 0 && char.IsLetterOrDigit(source[start - 1])))
                    continue;
                i = start;
            }

            var bodyStart = i + size;
            var closing = FindClosing(source, bodyStart, limit, pairedSlash, display);
            if (closing < 0)
            {
                // CommonMark treats \(... and \[... as escapes; keep the literal slash in an incomplete formula.
                if (pairedSlash) Replace(i, i + 1, @"\\");
                i += size;
                continue;
            }

            var endAt = closing + size;
            var texSpan = source.AsSpan(bodyStart, closing - bodyStart).Trim();
            if (CanAdd(texSpan.Length))
                Replace(i, endAt, Add(texSpan.ToString(), source[i..endAt], display));
            else if (pairedSlash)
            {
                Replace(i, i + 1, @"\\");
                Replace(closing, closing + 1, @"\\");
            }
            i = endAt;
        }

        if (copyFrom > 0)
            plan.MarkdownSource = output.Append(source, copyFrom, source.Length - copyFrom).ToString();
        return plan;
    }

    private static int FindClosing(string source, int start, int limit, bool slash, bool display)
    {
        var afterNewLine = false;
        for (var i = start; i < limit; i++)
        {
            var c = source[i];
            if (slash && c == '\\' && i + 1 < limit && !Escaped(source, i))
            {
                if (source[i + 1] == (display ? ']' : ')')) return i;
                if (source[i + 1] == (display ? '[' : '(')) return -1;
            }
            if (!slash && c == '$')
            {
                var count = 1;
                while (i + count < limit && source[i + count] == '$') count++;
                if (!Escaped(source, i))
                {
                    if (display && count == 2) return i;
                    if (!display) return count == 1 && i > start && !char.IsWhiteSpace(source[i - 1])
                        && (i + 1 == source.Length || !char.IsDigit(source[i + 1])) ? i : -1;
                }
                i += count - 1;
            }
            if (c is '\r' or '\n')
            {
                if (!slash && !display && !Escaped(source, i)) return -1;
                if (c == '\r' && i + 1 < limit && source[i + 1] == '\n') i++;
                if (slash && !display && afterNewLine) return -1;
                afterNewLine = true;
            }
            else if (!char.IsWhiteSpace(c)) afterNewLine = false;
        }
        return -1;
    }

    private static bool IsShellExpansion(string source, int at, int limit)
    {
        if (source[at] == '{') return true;
        // Disambiguate an uppercase shell name followed by prose/punctuation from a delimited symbol ($X$).
        var i = at;
        while (i < limit && source[i] is (>= 'A' and <= 'Z') or '_' or (>= '0' and <= '9')) i++;
        return i - at > 1 && source[at] is >= 'A' and <= 'Z'
            && (i == limit || char.IsWhiteSpace(source[i]) || source[i] is '/' or '.' or ',' or ';' or ':');
    }

    private static bool Escaped(string source, int at)
    {
        var start = at;
        while (at > 0 && source[at - 1] == '\\') at--;
        return ((start - at) & 1) != 0;
    }

    internal IEnumerable<OpenCodeMathMatch> Find(string text)
    {
        if (_formulas.Count == 0) yield break;
        var end = 0;
        while ((end = text.IndexOf(_prefix, end, StringComparison.Ordinal)) >= 0)
        {
            var start = end;
            end += _prefix.Length;
            if (text.Length < end + 4 || text[end + 3] != 'Q'
                || !int.TryParse(text.AsSpan(end, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || index >= _formulas.Count) continue;
            end += 4;
            yield return new(start, end - start, _formulas[index]);
        }
    }

    internal OpenCodeMathFormula? WholeDisplay(string text)
    {
        var trimmed = text.Trim();
        foreach (var match in Find(trimmed))
            if (match.Offset == 0 && match.Length == trimmed.Length && match.Formula.Display)
                return match.Formula;
        return null;
    }

    internal string Restore(string text)
    {
        StringBuilder? restored = null;
        var at = 0;
        foreach (var match in Find(text))
        {
            (restored ??= new StringBuilder(text.Length)).Append(text, at, match.Offset - at).Append(match.Formula.Source);
            at = match.Offset + match.Length;
        }
        return restored?.Append(text, at, text.Length - at).ToString() ?? text;
    }
}
