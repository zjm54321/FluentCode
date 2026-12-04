namespace FluentCode.Pages.OpenCode;

internal static class OpenCodeMathPolicy
{
    internal const int MaximumSourceLength = 8192;
    internal const int MaximumFormulas = 200;
    internal const int MaximumBatchSize = 32;
    internal const int MaximumSvgLength = 262144;
    internal const string Origin = "https://math.aif.invalid/";
    internal const string Index = Origin + "index.html";

    internal static bool AllowsResource(string uri) => uri is Index or Origin + "tex-svg-full.js" or Origin + "renderer.js";
}
