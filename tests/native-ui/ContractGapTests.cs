// SPDX-License-Identifier: GPL-3.0-or-later
// Places where the client and the server plugin (opencode-qol kernel/plugins/native-ui) disagreed about what a
// valid card is. Each check runs the client code; none of them reads the server.
using System;
using System.Linq;
using FluentCode.Services.NativeUi;

internal static class ContractGapTests
{
    internal static void Run(Action<bool, string> require)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }
        var catalog = NativeUiCatalog.Default; var parser = new NativeUiParser(catalog);

        // Token limit: the server skips whitespace before counting (validate.ts, scan), so line breaks are free.
        static bool Refused(Action action) { try { action(); return false; } catch (NativeUiLimitException) { return true; } }
        string Numbers(int count) => "x = [" + string.Concat(Enumerable.Repeat("1,", count)) + "]"; // 2 * count + 4 tokens
        var full = Numbers((catalog.Limits.Nodes - 4) / 2);
        Check(NativeUiSyntax.Tokenize(full, catalog.Limits).Count(token => token.Kind is not (NativeUiTokenKind.Newline or NativeUiTokenKind.EOF)) == catalog.Limits.Nodes,
            "The fixture has exactly as many tokens as the limit allows");
        Check(!Refused(() => NativeUiSyntax.Tokenize(full, catalog.Limits)), "A program with exactly 4,096 tokens is accepted");
        Check(Refused(() => NativeUiSyntax.Tokenize(full + "\ny = 1", catalog.Limits)), "One token more than the limit is still refused");
        Check(!Refused(() => NativeUiSyntax.Tokenize(full.Replace(",", ",\n", StringComparison.Ordinal) + new string('\n', 5000), catalog.Limits)),
            "Line breaks do not count toward the token limit, inside brackets or between statements");
        var spaced = parser.Parse("$n = 1\n" + new string('\n', 60000) + "root = Text(\"ok\")");
        using (var runtime = new NativeUiRuntime(spaced, catalog))
            Check(spaced.Errors.Count == 0 && runtime.EvaluateRoot() is { TypeName: "Text" },
                "A short program with 60,000 blank lines between its statements parses and renders, as the server accepts it");

        Console.WriteLine($"PASS native-ui contract gaps; {checks} checks");
    }
}
