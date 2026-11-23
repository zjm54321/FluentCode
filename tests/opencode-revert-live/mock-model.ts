import path from "node:path"

type Message = {
  role: string
  content?: string | Array<{ type?: string; text?: string }>
  tool_calls?: unknown[]
}
type Completion = {
  model: string
  stream?: boolean
  messages: Message[]
  tools?: Array<{ function?: { name?: string } }>
}

const [runRoot, repository, rawPort] = process.argv.slice(2)
if (!runRoot || !repository || !rawPort || path.dirname(repository) !== runRoot) {
  throw new Error("Expected the run root, its repository, and a loopback port.")
}
const port = Number(rawPort)
if (!Number.isInteger(port) || port <= 0 || port > 65535 || [49375, 18789].includes(port)) {
  throw new Error("Unsafe scripted-model port.")
}
const allowedFiles = new Set(["new.txt", "kept.txt", "b.txt", "c.txt", "first.txt"])
const encoder = new TextEncoder()
let requestNumber = 0

function text(message: Message): string {
  if (typeof message.content === "string") return message.content
  return (message.content ?? []).filter((part) => part.type === "text").map((part) => part.text ?? "").join("\n")
}

function log(event: Record<string, unknown>): void {
  // stdout is redirected to the run's model-events.jsonl. Never log headers or message bodies.
  console.log(JSON.stringify({ utc: new Date().toISOString(), ...event }))
}

const server = Bun.serve({
  hostname: "127.0.0.1",
  port,
  idleTimeout: 60,
  async fetch(request) {
    const url = new URL(request.url)
    if (request.method !== "POST" || !["/chat/completions", "/v1/chat/completions"].includes(url.pathname)) {
      return new Response("Not found", { status: 404 })
    }
    const body = await request.json() as Completion
    if (body.model !== "live" || !Array.isArray(body.messages)) {
      log({ event: "rejected", reason: "Unexpected model or message shape" })
      return Response.json({ error: { message: "Only the scripted live model is available" } }, { status: 400 })
    }
    const id = ++requestNumber
    const lastUserIndex = body.messages.findLastIndex((message) => message.role === "user")
    const lastUser = lastUserIndex < 0 ? "" : text(body.messages[lastUserIndex])
    const markers = [...lastUser.matchAll(/\[\[(write [\s\S]*?|delay \d+)\]\]/g)].map((match) => match[1])
    const toolNames = (body.tools ?? []).map((tool) => tool.function?.name ?? "")
    const afterTools = body.messages.slice(lastUserIndex + 1).some((message) => message.role === "tool")
    const writes = toolNames.length && !afterTools
      ? [...lastUser.matchAll(/\[\[write ([a-zA-Z0-9._-]+)=(.*?)\]\]/gs)].map((match) => {
        if (!allowedFiles.has(match[1])) throw new Error("Scripted write outside the fixed test file set")
        return { path: path.join(repository, match[1]), content: match[2].replaceAll("\\n", "\n") }
      })
      : []
    if (writes.length && !toolNames.includes("write")) {
      log({ event: "rejected", id, reason: "Native write tool not offered", tools: toolNames })
      return Response.json({ error: { message: "Native write tool not offered" } }, { status: 400 })
    }
    // Auxiliary requests (title, etc.) never execute markers or delays.
    const delay = toolNames.length && !afterTools ? Number(/\[\[delay (\d+)\]\]/.exec(lastUser)?.[1] ?? 0) : 0
    if (delay > 30) throw new Error("Scripted delay exceeds the test's 30-second ceiling")
    log({ event: "request", id, model: body.model, stream: body.stream === true,
      roles: body.messages.map((message) => message.role), tools: toolNames, markers, afterTools })

    const answer = writes.length ? {
      role: "assistant",
      content: null,
      tool_calls: writes.map((write, index) => ({
        id: `call_live_${id}_${index}`, type: "function",
        function: { name: "write", arguments: JSON.stringify(write) },
      })),
    } : { role: "assistant", content: toolNames.length ? "Scripted turn complete." : "Live withdrawal test" }
    const finishReason = writes.length ? "tool_calls" : "stop"
    const usage = { prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 }
    if (!body.stream) {
      if (delay) await Bun.sleep(delay * 1000)
      log({ event: "finished", id })
      return Response.json({ id: `chatcmpl-live-${id}`, object: "chat.completion", created: Math.floor(Date.now() / 1000),
        model: "live", choices: [{ index: 0, message: answer, finish_reason: finishReason }], usage })
    }

    let cancelled = false
    const stream = new ReadableStream<Uint8Array>({
      async start(controller) {
        const send = (delta: unknown, finish: string | null = null, finalUsage?: typeof usage) => {
          if (cancelled) return
          controller.enqueue(encoder.encode(`data: ${JSON.stringify({ id: `chatcmpl-live-${id}`,
            object: "chat.completion.chunk", created: Math.floor(Date.now() / 1000), model: "live",
            choices: [{ index: 0, delta, finish_reason: finish }], ...(finalUsage ? { usage: finalUsage } : {}) })}\n\n`))
        }
        send({ role: "assistant", content: "" })
        if (delay) {
          log({ event: "delay-open", id, seconds: delay })
          await Bun.sleep(delay * 1000)
        }
        if (cancelled) return
        if (writes.length) {
          send({ tool_calls: writes.map((write, index) => ({ index, id: `call_live_${id}_${index}`,
            type: "function", function: { name: "write", arguments: JSON.stringify(write) } })) })
        } else {
          send({ content: "Scripted turn complete." })
        }
        send({}, finishReason, usage)
        controller.enqueue(encoder.encode("data: [DONE]\n\n"))
        controller.close()
        log({ event: "finished", id })
      },
      cancel() { cancelled = true; log({ event: "cancelled", id }) },
    })
    return new Response(stream, { headers: { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" } })
  },
})
await Bun.write(path.join(runRoot, "model-ready.json"), JSON.stringify({ pid: process.pid, port: server.port }))
log({ event: "listening", pid: process.pid, host: "127.0.0.1", port: server.port })
