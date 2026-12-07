using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using AngleSharp.Html.Parser;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Rendering;
using SkiaSharp;

internal static class MarkdownMathTests
{
    private static int _checks;

    internal static void Run(string fixtures, string assets)
    {
        Parser();
        PolicyAndCache();
        Raster(fixtures, assets);
        Console.WriteLine($"PASS markdown math: {_checks} assertions (delimiter/Markdown round trip, offline allowlist, LRU, real Windows Svg.Skia raster).");
    }

    private static void Parser()
    {
        const string session = "ses_0123456789abcdefABCDEFGHIJ";
        var source = """
            FluentCodeMathFakeQ000Q: **$E = mc^2$**, and \(a+\frac{b}{c}\).

            $$\int_0^1 x^2\,dx$$

            $$
            \begin{aligned}
              a &= b \\
              c &= d
            \end{aligned}
            $$

            \[\mathbb{R}\]

            \[
              \mathcal{L} = 1
            \]

            ```math
            \text{速度}
            ```

            > a quote with $q$.

            - a list with $l$.

            | formula | link |
            | --- | --- |
            | $a\mid b$ | [past session](SESSION) |

            ![keep $alt$](./graph.png)

            [web](https://example.invalid/$not_math$)
            """.Replace("SESSION", session, StringComparison.Ordinal);
        var plan = OpenCodeMarkdownMathPlan.Build(source);
        Check(plan.Formulas.Select(f => f.Display).SequenceEqual(new[] { false, false, true, true, true, true, true, false, false, false }), "all forms in order");
        Check(plan.Formulas[1].Tex == @"a+\frac{b}{c}" && plan.Formulas[3].Tex.Contains("a &= b", StringComparison.Ordinal)
            && plan.Formulas[6].Tex == @"\text{速度}", "exact TeX bodies");
        var images = OpenCodeMarkdownImagePlan.Build(plan.MarkdownSource);
        Check(images.Count(s => s.IsImage) == 1 && images.Single(s => s.IsImage).Alt == "keep $alt$", "Markdown image preserved");
        var (html, safe) = OpenCodeMarkdownTextPlan.Build(string.Concat(images.Where(s => !s.IsImage).Select(s => s.Text)));
        var parser = new HtmlParser();
        var shown = parser.ParseDocument(safe);
        var original = parser.ParseDocument(html);
        var named = OpenCodeMarkdownTextPlan.SessionTargets(shown.QuerySelectorAll("a").ToArray(), original.QuerySelectorAll("a").ToArray());
        Check(named.SequenceEqual(new[] { session, null }), "session recognition and web link preserved");
        Check(safe.Contains("<table>", StringComparison.Ordinal) && safe.Contains("<blockquote>", StringComparison.Ordinal)
            && safe.Contains("<ul>", StringComparison.Ordinal) && safe.Contains("<strong>", StringComparison.Ordinal)
            && !safe.Contains("href=", StringComparison.Ordinal), "Markdown shape and sanitizer unchanged");
        var shownText = shown.Body!.TextContent;
        Check(plan.Find(shownText).Count() == plan.Formulas.Count
            && plan.Restore(shownText).Contains("FluentCodeMathFakeQ000Q", StringComparison.Ordinal), "nonce-bound safe-text round trip");
        Check(plan.WholeDisplay(shown.QuerySelector("pre")!.TextContent)?.Tex == @"\text{速度}", "math fence keeps native block boundary");
        var foreignPlan = OpenCodeMarkdownMathPlan.Build("$x$");
        Check(!foreignPlan.Find(plan.MarkdownSource).Any(), "tokens cannot cross documents");

        var protectedSource = """
            \$10, $100, $5 and $10, $5.00, US$20, $HOME, ${VAR}, \\(x\\), \\[y\\].

            `$code$` and `` ` $inside$ ` ``.

                $indented$
            """.ReplaceLineEndings("\n") + "\n\n\t$tabcode$\n\n" + """
            ~~~
            $tilde_fence$
            ~~~

            ```latex
            $latex$
            ```

            ```tex
            $tex$
            ```

            ```math
            $unclosed_fence$
            """;
        var excluded = OpenCodeMarkdownMathPlan.Build(protectedSource);
        Check(excluded.Formulas.Count == 0 && excluded.MarkdownSource == protectedSource, "code, currencies, variables, escapes, incomplete fence");
        foreach (var sample in new[] { "$x", "$$x", @"\(x", @"\[x", "$ alpha$", "$alpha $", "$x$2", "$x\n+y$", "\\(x\n\n+y\\)", "$$ $$" })
            Check(OpenCodeMarkdownMathPlan.Build(sample).Formulas.Count == 0, "literal " + sample);
        var incomplete = OpenCodeMarkdownMathPlan.Build(@"Streaming \( \frac{a}{b}");
        Check(OpenCodeMarkdownTextPlan.Build(incomplete.MarkdownSource).SafeHtml.Contains(@"\(", StringComparison.Ordinal), "unclosed backslash opener stays literal");
        var softBreak = OpenCodeMarkdownTextPlan.Build("测试\n测试").SafeHtml;
        Check(softBreak.Contains("<br", StringComparison.Ordinal) && softBreak.Contains("测试", StringComparison.Ordinal), "single newline preserves hard line break");
        Check(OpenCodeMarkdownTextPlan.NormalizeInlineText("\n测试", atLineStart: true) == "测试", "newline right after <br> does not become a leading space");
        Check(OpenCodeMarkdownTextPlan.NormalizeInlineText("\n", atLineStart: true) == string.Empty, "standalone newline after <br> before inline element collapses away");
        Check(OpenCodeMarkdownTextPlan.NormalizeInlineText(" 乙", atLineStart: false) == " 乙", "mid-line leading space between inline elements is preserved");
        Check(OpenCodeMarkdownMathPlan.Build(@"\(a
              +b\)").Formulas.Count == 1, "inline backslash form spans one line break");
        Check(OpenCodeMarkdownMathPlan.Build("$5 to $10. $x$").Formulas.Single().Tex == "x", "currency near formula");
        var maximum = OpenCodeMathPolicy.MaximumSourceLength;
        Check(OpenCodeMarkdownMathPlan.Build("$" + new string('x', maximum) + "$").Formulas.Count == 1, "maximum length accepted");
        var overflow = "$" + new string('x', maximum + 1) + "$";
        Check(OpenCodeMarkdownMathPlan.Build(overflow).MarkdownSource == overflow, "overlength remains readable");
        var capped = OpenCodeMarkdownMathPlan.Build(string.Concat(Enumerable.Repeat("$x$ ", OpenCodeMathPolicy.MaximumFormulas)) + "$y$");
        Check(capped.Formulas.Count == OpenCodeMathPolicy.MaximumFormulas && capped.MarkdownSource.EndsWith("$y$", StringComparison.Ordinal), "formula count cap");
    }

    private static void PolicyAndCache()
    {
        var origin = OpenCodeMathPolicy.Origin;
        foreach (var path in new[] { "index.html", "renderer.js", "tex-svg-full.js" })
            Check(OpenCodeMathPolicy.AllowsResource(origin + path), "allow " + path);
        foreach (var uri in new[] { origin, origin + "NOTICE.md", origin + "index.html?cache", origin + "index.html#fragment",
            origin + "%69ndex.html", origin + "sub/../index.html", "http://math.aif.invalid/index.html", "https://math.aif.invalid.bad/index.html",
            "https://math.aif.invalid:443/index.html", "https://example.invalid/renderer.js", "data:text/html,math" })
            Check(!OpenCodeMathPolicy.AllowsResource(uri), "deny " + uri);

        var svg = new OpenCodeMathLru<OpenCodeMathSvgKey, string>(2, 20, value => value.Length);
        var inline = new OpenCodeMathSvgKey("x", false);
        var display = new OpenCodeMathSvgKey("x", true);
        var other = new OpenCodeMathSvgKey("y", false);
        svg.Add(inline, "inline");
        svg.Add(display, "display");
        Check(svg.TryGet(inline, out var first) && first == "inline", "read touches SVG recency");
        svg.Add(other, "other");
        Check(!svg.TryGet(display, out _) && svg.TryGet(inline, out _), "display/inline keys differ; evict least recent");
        svg.Add(other, new string('a', 20));
        Check(!svg.TryGet(inline, out _) && svg.TryGet(other, out var replacement) && replacement.Length == 20, "replacement weight and eviction");
        var raster = new OpenCodeMathLru<OpenCodeMathRasterKey, string>(4, 40, value => value.Length);
        var key = new OpenCodeMathRasterKey(inline, 0xFF222222, 140, 100);
        raster.Add(key, "light");
        raster.Add(key with { Argb = 0xFFEEEEEE }, "dark");
        Check(raster.TryGet(key, out var light) && light == "light"
            && !raster.TryGet(key with { ScaleHundredths = 125 }, out _)
            && !raster.TryGet(key with { FontSizeTenths = 150 }, out _), "raster key distinguishes theme, size and DPI");
    }

    private static void Raster(string path, string assets)
    {
        using var fixtures = JsonDocument.Parse(File.ReadAllText(path));
        var root = fixtures.RootElement;
        foreach (var (file, key) in new[] { ("tex-svg-full.js", "bundleSha256"), ("renderer.js", "adapterSha256") })
            Check(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(assets, file)))) == root.GetProperty(key).GetString(),
                "checked fixture provenance: " + file);
        Check(root.GetProperty("formulas").GetArrayLength() == 15, "full fixture matrix with isolated CJK");
        const double fontSize = 26;
        foreach (var entry in root.GetProperty("formulas").EnumerateArray())
        {
            var tex = entry.GetProperty("tex").GetString()!;
            var math = new MathSvgDocument(entry.GetProperty("svg").GetString()!, entry.GetProperty("widthEx").GetDouble(),
                entry.GetProperty("heightEx").GetDouble(), entry.GetProperty("verticalAlignEx").GetDouble());
            foreach (var scale in new[] { 1.0, 1.25, 1.50 })
            {
                var ex = fontSize * OpenCodeMathRasterizer.ExPerEm * scale;
                foreach (var color in new[] { 0xFF254B6Du, 0xFFEACCB0u })
                {
                    var result = OpenCodeMathRasterizer.Rasterize(math, color, fontSize, scale)
                        ?? throw new Exception("rasterizer rejected real MathJax SVG: " + tex);
                    using var bitmap = SKBitmap.Decode(result.Png);
                    Check(bitmap is not null && bitmap.Pixels.Any(p => p == new SKColor(color)), $"exact ink for {tex} in {color:X8} at {scale}");
                    Check(bitmap!.Width == (int)Math.Ceiling(math.WidthEx * ex) && bitmap.Height == (int)Math.Ceiling(math.HeightEx * ex)
                        && result.WidthDip == bitmap.Width / scale && result.HeightDip == bitmap.Height / scale
                        && result.DescentDip == Math.Round(Math.Max(0, -math.VerticalAlignEx * ex), MidpointRounding.AwayFromZero) / scale,
                        $"pixel dimensions and baseline for {tex} at {scale}");
                }
            }
        }

        var use = new MathSvgDocument("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
              <defs><path id="glyph" d="M 1 1 H 9 V 9 H 1 Z"/></defs>
              <use href="#glyph" fill="currentColor"/>
            </svg>
            """, 3, 3, 0);
        var local = OpenCodeMathRasterizer.Rasterize(use, 0xFF0077CC, 16, 1);
        using var reused = local is null ? null : SKBitmap.Decode(local.Png);
        Check(reused?.Pixels.Any(p => p == new SKColor(0xFF0077CC)) == true, "SVG2 href normalized to xlink:href with actual ink");
        Check(OpenCodeMathRasterizer.Rasterize(use with { Svg = use.Svg.Replace("#glyph", "file:///x.svg#glyph", StringComparison.Ordinal) },
            0xFF0077CC, 16, 1) is null, "external SVG references rejected");
        Check(OpenCodeMathRasterizer.Rasterize(use with { WidthEx = 99999 }, 0xFF0077CC, 16, 1) is null
            && OpenCodeMathRasterizer.Rasterize(use with { HeightEx = 99999 }, 0xFF0077CC, 16, 1) is null, "raster dimensions bounded");
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Markdown math: " + reason);
        _checks++;
    }
}
