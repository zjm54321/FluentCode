// Exact lang-core 1.4.1 oracle; run with Bun from FluentCode, passing the QoL repository.
import { createHash } from "node:crypto";
import path from "node:path";
import { pathToFileURL } from "node:url";

const qol = path.resolve(process.argv[2] ?? process.env.NUI_QOL_ROOT ?? "/home/ming/opencode-qol");
const core = await import(pathToFileURL(path.join(qol, "kernel/node_modules/@openuidev/lang-core/dist/index.mjs")).href);
// 1.4.1 imports its private compileSchema as `p` from the validation chunk.
const coreDist = path.join(qol, "kernel/node_modules/@openuidev/lang-core/dist");
const validationChunk = [...new Bun.Glob("validation-*.mjs").scanSync(coreDist)][0]!;
const { p: compileSchema } = await import(pathToFileURL(path.join(coreDist, validationChunk)).href);
const { library, librarySchema } = await import(pathToFileURL(path.join(qol, "kernel/plugins/native-ui/src/library.ts")).href);
const folder = path.join(import.meta.dir, "fixtures");
const { examples } = await import(pathToFileURL(path.join(qol, "kernel/plugins/native-ui/src/reference.ts")).href);
for (const [name, source] of Object.entries(examples)) await Bun.write(path.join(folder, `reference-${name}.oui`), source + "\n");
for (const type of ["bar", "line", "area", "pie", "donut", "scatter"]) for (const format of ["number", "currency", "percent"]) {
  const data = type === "scatter" ? '[{x:1,y:12},{x:2,y:24},{x:3,y:18}]' : '[{x:"A",y:12},{x:"B",y:24},{x:"C",y:18}]';
  await Bun.write(path.join(folder, `chart-${type}-${format}.oui`), `root = Chart("${type}", ${data}, "x", ["y"], "${format}", "EUR", true, 220)\n`);
}
// upstream/ holds OIU gallery ports (see showcase-provenance.md); they share the same oracle.
const names = ["*.oui", "upstream/*.oui"].flatMap(pattern => [...new Bun.Glob(pattern).scanSync(folder)]).sort();
for (const name of names) {
  const source = await Bun.file(path.join(folder, name)).text();
  const parser = core.createParser(librarySchema, library.root);
  const parsed = parser.parse(source);
  const ctx = {
    getState: (key: string) => parsed.stateDeclarations[key] ?? null,
    resolveRef: (key: string): unknown => {
      const query = parsed.queryStatements.find((item: any) => item.statementId === key);
      if (query) return query.defaultsAST ? core.evaluate(query.defaultsAST, ctx) : null;
      return parsed.mutationStatements.some((item: any) => item.statementId === key) ? { status: "idle" } : null;
    },
  };
  // Query cycles are parse errors; do not attempt to evaluate their cyclic defaults.
  const evaluated = parsed.meta.errors.some((error: any) => error.code === "query-cycle") ? null
    : core.evaluateRoot(parsed, { ctx, library, store: null });
  const stream = core.createStreamingParser(librarySchema, library.root);
  const lengths = [...new Set([0, 1, Math.floor(source.length / 3), Math.floor(source.length * 2 / 3), source.length])].sort((a, b) => a - b);
  const streaming = lengths.map(length => ({ length, result: stream.set(source.slice(0, length), length === source.length) }));
  const expected = { parserVersion: "1.4.1", sha256: createHash("sha256").update(source).digest("hex"), parse: parsed, evaluated, streaming };
  await Bun.write(path.join(folder, name.replace(/\.oui$/, ".expected.json")), JSON.stringify(expected, null, 2) + "\n");
}
console.log(`lang-core 1.4.1: generated ${names.length} parse/runtime/streaming fixtures`);

// Exercise compileSchema itself as well as materialization. Synthetic named schemas cover
// paths the shipped Color/Node definitions do not currently need (aliases and recursion).
const ref = (name: string) => ({ $ref: `#/$defs/${name}` });
const probeProps = {
  data: { type: "object", properties: { color: ref("Alias"), leaf: ref("Leaf") }, required: ["color"] },
  colors: { type: "array", items: ref("Color") },
  node: ref("Node"),
  nodes: { type: "array", items: ref("Node") },
  choice: { anyOf: [ref("Color"), { type: "number" }] },
  cycle: ref("CycleA"),
  tone: { ...ref("Tone"), default: "blue" },
  unknown: ref("Missing"),
};
const syntheticSchema = {
  type: "object",
  properties: { Probe: ref("Probe"), Leaf: ref("Leaf") },
  $defs: {
    Color: { type: "string" },
    Alias: ref("Color"),
    Node: { type: "object", properties: { color: ref("Color"), children: { type: "array", items: ref("Node") } }, required: ["color"] },
    CycleA: ref("CycleB"),
    CycleB: ref("CycleA"),
    Tone: { type: "string", enum: ["red", "blue"] },
    Probe: { type: "object", properties: probeProps, required: ["data"] },
    Leaf: { type: "object", properties: { text: { type: "string" } }, required: ["text"] },
  },
};
const manifest = (schema: typeof syntheticSchema) => ({
  formatVersion: 1, langCoreVersion: "1.4.1", root: "Probe",
  limits: { sourceLength: 65_536, nodes: 4_096, depth: 64, stringLength: 16_384 },
  definitions: schema.$defs,
  components: Object.fromEntries(Object.keys(schema.properties).map(name => {
    const def = schema.$defs[name as "Probe" | "Leaf"];
    return [name, { props: Object.entries(def.properties).map(([name, type]) => ({
      name, type, required: def.required.includes(name), reactive: false,
    })) }];
  })),
});
const groups = [
  {
    name: "embedded", schema: librarySchema, root: library.root,
    sources: [
      'root = Title("Valid", null, "chart1")',
      'root = Title("Invalid", null, 42)',
      'root = Title("Invalid", null, Text("not a color"))',
      'root = Col([Text("Node"), "literal", 42, {color:"ink"}])',
      '$on = true\nroot = $on ? Title("Yes", null, "ink") : Title("No", null, 42)',
      'root = Text(["text", Badge("Node")], null, "ink")',
    ],
  },
  {
    name: "synthetic", schema: syntheticSchema, root: "Probe", catalog: manifest(syntheticSchema),
    sources: [
      'root = Probe({color:"ink"})',
      'root = Probe({color:42})',
      'root = Probe({})',
      'root = Probe({color:"ink",leaf:Leaf("ok")}, ["ink","chart1"])',
      'root = Probe({color:"ink",leaf:{text:"not a component"}}, ["ink",42,"chart1"])',
      'root = Probe({color:"ink"}, null, {color:"canvas",children:[{color:"ink"}]})',
      'root = Probe({color:"ink"}, null, {color:42})',
      'root = Probe({color:"ink"}, null, null, [{color:"ink"},{color:42}])',
      'root = Probe({color:"ink"}, null, null, null, "ink")',
      'root = Probe({color:"ink"}, null, null, null, true)',
      'root = Probe({color:"ink"}, null, null, null, null, {anything:true})',
      'root = Probe({color:"ink"}, null, null, null, null, null, "invalid")',
      'root = Probe({color:"ink"}, null, null, null, null, null, "red", {anything:true})',
    ],
  },
];
const conformance = groups.map(group => {
  const compiled = compileSchema(group.schema);
  const parser = core.createParser(group.schema, group.root);
  return {
    name: group.name, catalog: "catalog" in group ? group.catalog : undefined,
    compiledSchemas: Object.fromEntries([...compiled].map(([name, component]: [string, any]) => [name, component.params.map((param: any) => param.schema)])),
    cases: group.sources.map(source => {
      const parse = parser.parse(source);
      const stream = core.createStreamingParser(group.schema, group.root);
      return { source, valid: parse.meta.errors.length === 0, parse,
        streaming: [Math.floor(source.length / 2), source.length].map(length => ({ length, result: stream.set(source.slice(0, length), length === source.length) })) };
    }),
  };
});
await Bun.write(path.join(folder, "schema-refs.expected.json"), JSON.stringify({ parserVersion: "1.4.1", groups: conformance }, null, 2) + "\n");
console.log(`lang-core 1.4.1: generated ${conformance.reduce((n, group) => n + group.cases.length, 0)} named-definition cases`);
