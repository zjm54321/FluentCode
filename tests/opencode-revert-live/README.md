# Real-server withdrawal check (headless, opt-in)

Source-links the product's OpenCode client, interaction gate and session-control coordinator into a console host.
It tests withdrawal/restore against a real **throw-away** server, real Git snapshots and a scripted local model.
It is deliberately **not registered in `tests/run-suite.py`, CI, or any default test entry**.

Needs WSL with the installed `opencode` CLI (its adjacent unwrapped `.opencode-wrapped` binary), `bun`, Git,
Python 3; Windows PowerShell and a cached Windows .NET 10 SDK/reference pack. It installs nothing.
Windows must reach WSL on `127.0.0.1` and read its `\\wsl.localhost\…` UNC files; failure stops the run.

From the clone root:

```bash
bash tests/opencode-revert-live/run.sh
# When other automated builds or test runs share this machine, put the Windows part (compile + scenarios,
# about five seconds) behind the lock they use. LIVE_RUN_WRAPPER is a command prefix, for example:
LIVE_RUN_WRAPPER="flock /path/to/shared.lock" bash tests/opencode-revert-live/run.sh
```

`LIVE_ROOT` changes the WSL-native run-log root (default `/tmp/opencode/revert-live`). `LIVE_PROGRESS_FILE`
optionally receives UTC progress lines. Each run creates new evidence under this clone's `artifacts/`.
`LIVE_EXIT=0` means every check passed; `1` means a finding; `2` means setup/isolation stopped the run.
`results.txt`, `summary.json`, `findings.json`, per-scenario request lists, and sanitized `answers.jsonl`
keep the client facts. WSL logs retain version, model request shapes/markers, both isolation checks and teardown.
`windows-run.json` records the locked compile/scenario duration. No request headers are recorded.

Coverage: no-file withdrawal; restore/keep/cancel file choices; earlier and moved stages; finalization by the next
prompt; interrupt/wait/stage; more than 100 history rows; queued-prompt refusal; actual message types; deletion.
Targets are supplied directly like the page's message menu. No page classes or UI are linked.
Server differences remain failing checks, with request/answer evidence; the harness does not fix product code.

## Never touches

- The owner's service on **49375**, its password, configuration, database, authentication files or Windows DPAPI store.
- The context proxy on **127.0.0.1:18789**, the installed CLI wrapper, or any process it did not start.
- A real model provider, an npm/NuGet download, the app build, desktop windows, input or UI automation.
- Other test runners or the suite registration.

The two services bind only `127.0.0.1`; HTTP proxies and redirects are disabled. All server HOME/XDG directories,
configuration and database live inside the new run directory; ancestor-project discovery is disabled.
The config uses only the bundled native OpenAI-compatible provider, with all other providers denied, no external
plugins. Every name in the installed package's bundled MCP inventory is explicitly configured `disabled:true`
using the native `mcp.servers` schema and a never-run `true` command. Runtime MCP names may only be those names,
all disabled. Native and compiled-in QoL components remain built-ins and their `/api/plugin` inventory is INFO;
external origins or any usable non-scripted provider stop the run. Inventory reads disable proxies and redirects.
Known QoL proxy startup artifacts also stop it, even inside the isolated run root: that proxy would be an
unwanted third endpoint. `BILLION_CONTEXT_PLUGIN=0` disables that compiled-in component for this run.
The script checks its server's open regular files and ownership of the loopback listener before API access and
before teardown. Both services and their helper children run inside one transient systemd user scope (fallback:
a new user/PID namespace; neither available means STOP). The process and listener inventories are recorded before
API calls and teardown; MCP/proxy processes and any third listener are forbidden. Teardown stops exactly that scope
(or its owned namespace launcher), checks it is empty and neither port listens, then removes the random password
and disposable data/repository. Nothing outside that containment is signalled. Slim factory failure is INFO.
The run-local native `agents.build` entry supplies a primary agent bound to `scripted/live`; an otherwise empty
v2 sandbox has no build agent. This uses the server's documented config-agent schema, not the owner's defaults.

This proves nothing about on-screen menus/dialogs, the owner's actual service/plugins, or his long sessions.
