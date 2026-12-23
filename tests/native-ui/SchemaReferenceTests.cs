using System;
using System.IO;
using System.Text.Json.Nodes;
using FluentCode.Services.NativeUi;

internal static class SchemaReferenceTests
{
    internal static void Run(string repo, Action<bool, string> require)
    {
        var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(repo, "tests/native-ui/fixtures/schema-refs.expected.json")))!;
        require(expected["parserVersion"]!.GetValue<string>() == "1.4.1", "Named-definition oracle version");
        var count = 0;
        foreach (var group in expected["groups"]!.AsArray())
        {
            var catalog = NativeUiCatalog.Default;
            if (group!["catalog"] is { } manifest)
            {
                var path = Path.Combine(Path.GetTempPath(), "native-ui-schema-" + Guid.NewGuid().ToString("N") + ".json");
                try { File.WriteAllText(path, manifest.ToJsonString()); catalog = NativeUiCatalog.Load(path); }
                finally { if (File.Exists(path)) File.Delete(path); }
            }
            require(catalog.Components.Count == group!["compiledSchemas"]!.AsObject().Count, "Only component definitions enter the catalog");
            foreach (var (name, schemas) in group["compiledSchemas"]!.AsObject())
            {
                var parameters = catalog.Components[name];
                require(parameters.Count == schemas!.AsArray().Count, name + " compiled parameter count");
                for (var i = 0; i < parameters.Count; i++)
                    require(JsonNode.DeepEquals(JsonNode.Parse(parameters[i].Schema.GetRawText()), schemas[i]),
                        name + "/" + parameters[i].Name + " recursively expands exactly like 1.4.1 compileSchema");
            }
            var parser = new NativeUiParser(catalog);
            foreach (var item in group["cases"]!.AsArray())
            {
                count++;
                var source = item!["source"]!.GetValue<string>();
                var parsed = parser.Parse(source);
                require(JsonNode.DeepEquals(parsed.ToJson(), item["parse"]), "Named-definition materialization: " + source + "\nACTUAL " + parsed.ToJson());
                require((parsed.Errors.Count == 0) == item["valid"]!.GetValue<bool>(), "Named-definition valid/invalid: " + source);
                var streaming = new NativeUiStreamParser(parser);
                foreach (var snapshot in item["streaming"]!.AsArray())
                {
                    var length = snapshot!["length"]!.GetValue<int>();
                    require(JsonNode.DeepEquals(streaming.Set(source[..length], length == source.Length).ToJson(), snapshot["result"]),
                        "Named-definition streaming: " + source + " at " + length);
                }
            }
        }
        Console.WriteLine($"PASS {count} official named-definition compile/materialization/streaming cases");
    }
}
