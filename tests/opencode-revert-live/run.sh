#!/usr/bin/env bash
# Two self-owned loopback services; only compilation/scenarios take the optional lane lock.
set -Eeuo pipefail
umask 077
clone=$(pwd -P)
test -f tests/opencode-revert-live/LiveProgram.cs && test -f src/FluentCode/FluentCode.csproj || {
  printf 'STOP: run from the FluentCode clone root.\n'; exit 2;
}
command -v opencode >/dev/null || { printf 'STOP: missing prerequisite opencode.\n'; exit 2; }
entry=$(readlink -f -- "$(command -v opencode)")
bin_dir=$(dirname -- "$entry")
# Nix makeWrapper can place the package's own launcher behind .opencode-wrapped_.
if test -x "$bin_dir/.opencode-wrapped_"; then
  entry=$(readlink -f -- "$bin_dir/.opencode-wrapped_")
  bin_dir=$(dirname -- "$entry")
fi
server="$bin_dir/.opencode-wrapped"
test -x "$server" || { printf 'STOP: unwrapped .opencode-wrapped binary is unavailable.\n'; exit 2; }
server=$(readlink -f -- "$server")
bundled="$(dirname "$(dirname "$server")")/lib/opencode-qol/plugins/bundled-mcp/servers.json"
test -f "$bundled" || { printf 'STOP: bundled MCP inventory is unavailable.\n'; exit 2; }
if [[ ${1:-} == --discover-only ]]; then
  printf 'server=%s\nbundled=%s\n' "$server" "$bundled"
  exit 0
fi
for command in bun bash git python3 powershell.exe wslpath true; do
  command -v "$command" >/dev/null || { printf 'STOP: missing prerequisite %s.\n' "$command"; exit 2; }
done
bun=$(readlink -f "$(command -v bun)")
bash=$(readlink -f "$(command -v bash)")
git=$(readlink -f "$(command -v git)")
isolated_path="$(dirname "$bun"):$(dirname "$bash"):$(dirname "$git")"
root=$(readlink -m "${LIVE_ROOT:-/tmp/opencode/revert-live}")
case "$root" in
  /|/mnt|/mnt/*|*/.config/opencode|*/.config/opencode/*|*/.local/share/opencode|*/.local/share/opencode/*|*/.local/state/opencode|*/.local/state/opencode/*)
    printf 'STOP: LIVE_ROOT must be a disposable WSL-native location, not an owner data/config path.\n'; exit 2 ;;
esac
# Upstream discovers this system directory even with project discovery disabled. Do not let it read a host config.
if test -e /etc/opencode; then
  printf 'STOP: upstream would discover /etc/opencode; no host configuration was read.\n'; exit 2
fi
mkdir -p -- "$root"
stamp=$(date -u +%Y%m%dT%H%M%S%NZ)
run="$root/run-$stamp"
mkdir -- "$run"
mkdir -p -- "$run/sandbox/"{home,cache,xdg-config,data,state,config,tmp,transpiler-cache} "$run/repository"
evidence="$clone/artifacts/opencode-revert-live-$stamp"
model_script="$clone/tests/opencode-revert-live/mock-model.ts"
server_pid=''; model_pid=''; server_port=''; model_port=''; config_checked=0
unit="revert-live-${stamp,,}.scope"; containment=''; scope_group=''; scope_runner=''
progress() {
  local line
  line="$(date -u +%Y-%m-%dT%H:%M:%SZ) $*"
  printf '%s\n' "$line" >> "$run/progress.txt"
  if test -n "${LIVE_PROGRESS_FILE:-}"; then printf '%s\n' "$line" >> "$LIVE_PROGRESS_FILE"; fi
}
owns_pid() {
  python3 - "$1" "$run" "$model_script" <<'PY'
import pathlib
import sys

try:
    command = pathlib.Path(f"/proc/{int(sys.argv[1])}/cmdline").read_bytes().replace(b"\0", b" ")
except FileNotFoundError:
    raise SystemExit(1)
raise SystemExit(0 if sys.argv[2].encode() in command or sys.argv[3].encode() in command else 1)
PY
}
check_fds() {
  python3 - "$server_pid" "$run" "$server_port" "$1" <<'PY' | tee -a "$run/isolation.txt"
import os
import pathlib
import stat
import sys

pid, run_root, port, phase = sys.argv[1:]
allowed_root = run_root + "/"
socket_inodes: set[str] = set()
violations: list[str] = []
regular_count = 0
try:
    for descriptor in pathlib.Path(f"/proc/{pid}/fd").iterdir():
        try:
            target = os.readlink(descriptor)
            mode = descriptor.stat().st_mode
        except FileNotFoundError:
            continue
        if target.startswith("socket:["):
            socket_inodes.add(target[8:-1])
        if not stat.S_ISREG(mode):
            continue
        regular_count += 1
        clean = target.removesuffix(" (deleted)")
        allowed = clean.startswith(allowed_root) or clean.startswith("/nix/store/")
        # The installed unwrapped QoL binary can auto-start a proxy even with empty plugin declarations.
        # A run-local proxy is still a forbidden third service, not one of our two scripted endpoints.
        if "bili-proxy-" in clean or "/billion-context/proxy-starting" in clean:
            allowed = False
        print(f"ISOLATION {phase} regular {'PASS' if allowed else 'FAIL'} {target}")
        if not allowed:
            violations.append(target)
    listeners = pathlib.Path(f"/proc/{pid}/net/tcp").read_text().splitlines()[1:]
    owned_listener = any(
        row.split()[1] == f"0100007F:{int(port):04X}"
        and row.split()[3] == "0A"
        and row.split()[9] in socket_inodes
        for row in listeners
    )
    proxy_artifacts = [item for item in pathlib.Path(run_root).rglob("*")
                       if item.name.startswith("bili-proxy-") or item.name == "proxy-starting"]
    for artifact in proxy_artifacts:
        if str(artifact) not in violations:
            violations.append(str(artifact))
            print(f"ISOLATION {phase} FAIL unexpected QoL proxy artifact {artifact}")
except (FileNotFoundError, PermissionError):
    print(f"ISOLATION {phase} FAIL server PID unavailable")
    raise SystemExit(2)
print(f"ISOLATION {phase} {'PASS' if owned_listener and not violations else 'FAIL'} "
      f"regular={regular_count} owned_loopback_listener={owned_listener}")
raise SystemExit(0 if owned_listener and not violations else 2)
PY
}
check_scope() {
  if test "$containment" = systemd; then
    scope_group=$(systemctl --user show "$unit" -p ControlGroup --value)
    test -n "$scope_group" || { printf 'STOP: own scope has no ControlGroup.\n'; return 2; }
  fi
  python3 - "$run" "$containment" "$scope_group" "$scope_runner" "$server_port" "$model_port" "$1" <<'PY' | tee -a "$run/isolation.txt"
import json
import os
import pathlib
import sys

root, containment, group, runner, server_port, model_port, phase = sys.argv[1:]
def members():
    if containment == "systemd":
        return sorted({int(pid) for file in pathlib.Path("/sys/fs/cgroup" + group).rglob("cgroup.procs")
                       for pid in file.read_text().split()})
    # The fallback owns a fresh PID namespace; enumerate only that namespace, never a process name.
    init = int(pathlib.Path(root, "namespace-init.pid").read_text())
    namespace = os.readlink(f"/proc/{init}/ns/pid")
    result = []
    for item in pathlib.Path("/proc").iterdir():
        if not item.name.isdigit():
            continue
        try:
            if os.readlink(item / "ns/pid") == namespace:
                result.append(int(item.name))
        except FileNotFoundError:
            pass
    return sorted(result)

pids = members()
violations = []
inodes = set()
processes = []
bundled = json.loads(pathlib.Path(root, "bundled-mcp.json").read_text())
mcp_commands = {value["command"][0] for value in bundled.values()}
for pid in pids:
    try:
        args = pathlib.Path(f"/proc/{pid}/cmdline").read_bytes().decode().strip("\0").split("\0")
        command = " ".join(args)
        processes.append({"pid": pid, "command": command})
        print(f"INFO {phase} contained PID={pid} {command}")
        if any(arg in mcp_commands for arg in args) or "--mcp" in args or any(
            marker in command for marker in ["billion-context", "bili-proxy", "mcp-nixos"]
        ):
            violations.append(f"forbidden MCP/proxy process {pid}")
        for fd in pathlib.Path(f"/proc/{pid}/fd").iterdir():
            try:
                target = os.readlink(fd)
                if target.startswith("socket:["):
                    inodes.add(target[8:-1])
            except FileNotFoundError:
                pass
    except FileNotFoundError:
        continue
listeners = []
for protocol in ["tcp", "tcp6", "udp", "udp6"]:
    for line in pathlib.Path("/proc/net", protocol).read_text().splitlines()[1:]:
        fields = line.split()
        if fields[9] not in inodes or (protocol.startswith("tcp") and fields[3] != "0A"):
            continue
        address, raw_port = fields[1].split(":")
        port = int(raw_port, 16)
        listeners.append({"protocol": protocol, "address": address, "port": port})
        if protocol != "tcp" or address != "0100007F" or port not in {int(server_port), int(model_port)}:
            violations.append(f"unexpected contained listener {protocol} {fields[1]}")
if not pids:
    violations.append("empty containment before teardown/API")
for item in pathlib.Path(root).rglob("*"):
    if item.name.startswith("bili-proxy-") or item.name == "proxy-starting":
        violations.append(f"forbidden proxy artifact {item}")
for name in ["server.txt", "model-events.jsonl", "model-stderr.txt"]:
    file = pathlib.Path(root, name)
    if file.exists() and "proxy-starting" in file.read_text(errors="replace"):
        violations.append(f"forbidden proxy-starting marker in {name}")
result = dict(containment=containment, control_group=group, processes=processes, listeners=listeners, violations=violations)
pathlib.Path(root, f"containment-{phase}.json").write_text(json.dumps(result, indent=2) + "\n")
print(f"ISOLATION {phase} CONTAINMENT {'FAIL' if violations else 'PASS'} " + json.dumps(result))
raise SystemExit(2 if violations else 0)
PY
}
check_config() {
  python3 - "$run" "$server_port" "$model_port" "$1" <<'PY' | tee -a "$run/isolation.txt"
import base64
import json
import pathlib
import sys
import urllib.parse
import urllib.request

root, server_port, model_port, phase = sys.argv[1:]
password = pathlib.Path(root, "password").read_text().strip()
base_url = f"http://127.0.0.1:{int(server_port)}"
query = urllib.parse.urlencode({"location[directory]": root + "/repository"})


class NoRedirect(urllib.request.HTTPRedirectHandler):
    """Keep every isolation read on the already verified, self-owned listener."""

    def redirect_request(self, request, fp, code, message, headers, new_url):
        return None


opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())


def read_route(route: str):
    """Read one allowlisted route on this run's server, without proxy or redirects."""
    if route not in ["/api/config", "/api/plugin", "/api/provider", "/api/mcp"]:
        raise ValueError("Isolation route is not allowlisted")
    request = urllib.request.Request(base_url + route + "?" + query, headers={
        "Authorization": "Basic " + base64.b64encode(("opencode:" + password).encode()).decode()
    })
    with opener.open(request, timeout=15) as response:
        return json.load(response)


try:
    entries = read_route("/api/config")
except Exception as error:
    print(f"ISOLATION {phase} FAIL own-server config read: {type(error).__name__}")
    raise SystemExit(2)
if not isinstance(entries, list):
    print(f"ISOLATION {phase} FAIL config route did not return documents")
    raise SystemExit(2)
documents = [entry["info"] for entry in entries if entry.get("type") == "document"]
providers: dict = {}
for document in documents:
    providers.update(document.get("providers", {}))
paths_safe = all(not entry.get("path") or entry["path"].startswith(root + "/") for entry in entries)
plugins_empty = all(not document.get("plugins") for document in documents)
mcp_expected = json.loads(pathlib.Path(root, "opencode.live.json").read_text())["mcp"]["servers"]
mcp_config = {}
for document in documents:
    mcp_config.update(document.get("mcp", {}).get("servers", {}))
mcp_disabled = mcp_config == mcp_expected
provider_local = list(providers) == ["scripted"] and providers["scripted"].get("settings", {}).get(
    "baseURL"
) == f"http://127.0.0.1:{int(model_port)}/v1"
provider_local = provider_local and providers["scripted"].get("package") == "@opencode/ai/providers/openai-compatible"
merged = {}
for document in documents:
    merged.update(document)
model = merged.get("model", {})
title_model = merged.get("agents", {}).get("title", {}).get("model", {})
models_local = all(selection.get("providerID") == "scripted" and selection.get("model") == "live"
                   for selection in [model, title_model])
policies = merged.get("policies", [])
restricted = {"action": "provider.use", "resource": "*", "effect": "deny"} in policies and {
    "action": "provider.use", "resource": "scripted", "effect": "allow"
} in policies
safe = paths_safe and plugins_empty and mcp_disabled and provider_local and models_local and restricted
safe = safe and merged.get("snapshots") is True and merged.get("update") == "disable"
safe = safe and merged.get("share") == "disabled"
summary = {"phase": phase, "paths_inside_run": paths_safe, "external_plugins": 0 if plugins_empty else "FAIL",
           "disabled_mcp_names": sorted(mcp_config), "mcp_all_disabled": mcp_disabled, "configured_providers": sorted(providers),
           "scripted_endpoint_only": provider_local, "model_and_title_local": models_local,
           "other_providers_denied": restricted, "safe": safe}
if safe:
    try:
        import time
        deadline = time.monotonic() + (8.0 if phase == "before-api" else 0.0)
        while True:
            plugins = read_route("/api/plugin")["data"]
            available = read_route("/api/provider")["data"]
            mcp_servers = read_route("/api/mcp")["data"]
            if sorted(provider["id"] for provider in available) == ["scripted"] or time.monotonic() >= deadline:
                break
            time.sleep(0.25)
    except Exception as error:
        print(f"ISOLATION {phase} FAIL own-server runtime inventory: {type(error).__name__}")
        raise SystemExit(2)
    builtins = sorted(plugin.get("id", "(unnamed)") for plugin in plugins
                      if plugin.get("source", {}).get("type") == "builtin")
    external = [{"id": plugin.get("id"), "source": plugin.get("source")} for plugin in plugins
                if plugin.get("source", {}).get("type") != "builtin"]
    usable = sorted(provider["id"] for provider in available)
    mcp_safe = all(server.get("name") in mcp_expected and server.get("status", {}).get("status") == "disabled"
                   for server in mcp_servers)
    safe = not external and mcp_safe and usable == ["scripted"]
    summary.update(builtin_plugins=builtins, external_plugin_origins=external, usable_providers=usable,
                   runtime_mcp_servers=len(mcp_servers),
                    runtime_mcp_identity=[{key: server[key] for key in ["name", "id", "status"] if key in server}
                                         for server in mcp_servers], safe=safe)
    print("INFO native built-in server plugins: " + json.dumps(builtins))
pathlib.Path(root, f"config-{phase}.json").write_text(json.dumps(summary, indent=2) + "\n")
print(f"ISOLATION {phase} CONFIG {'PASS' if safe else 'FAIL'} " + json.dumps(summary))
raise SystemExit(0 if safe else 2)
PY
}
teardown() {
  local code=$? stopped=1
  trap - EXIT INT TERM
  set +e
  if test -n "$containment"; then check_scope before-teardown || code=2; fi
  if test -n "$server_pid" && kill -0 "$server_pid" 2>/dev/null && owns_pid "$server_pid"; then
    if check_fds before-teardown; then
      if test "$config_checked" = 1; then check_config before-teardown || code=2; fi
    else code=2; fi
  fi
  if test "$containment" = systemd; then
    systemctl --user stop "$unit" || { code=2; stopped=0; }
  elif test "$containment" = namespace; then
    if owns_pid "$scope_runner"; then kill -TERM "$scope_runner"; else code=2; stopped=0; fi
  fi
  if test -n "$scope_runner"; then wait "$scope_runner" 2>/dev/null || true; fi
  python3 - "$run" "$scope_group" <<'PY'
import os
import pathlib
import sys
root, group = sys.argv[1:]
remaining = []
if group:
    remaining = [pid for file in pathlib.Path("/sys/fs/cgroup" + group).rglob("cgroup.procs") for pid in file.read_text().split()]
for item in pathlib.Path("/proc").iterdir():
    if item.name.isdigit() and int(item.name) != os.getpid():
        try:
            if root.encode() in (item / "cmdline").read_bytes():
                remaining.append(item.name)
        except FileNotFoundError:
            pass
line = "TEARDOWN_CONTAINMENT=" + (",".join(sorted(set(remaining))) if remaining else "empty; no process names run folder")
print(line)
with pathlib.Path(root, "isolation.txt").open("a") as output:
    output.write(line + "\n")
raise SystemExit(2 if remaining else 0)
PY
  if test "$?" != 0; then code=2; stopped=0; fi
  python3 - "$server_port" "$model_port" <<'PY' | tee -a "$run/isolation.txt"
import pathlib
import sys

ports = {int(port) for port in sys.argv[1:] if port}
remaining = []
for name in ["tcp", "tcp6"]:
    for line in pathlib.Path("/proc/net", name).read_text().splitlines()[1:]:
        fields = line.split()
        if fields[3] == "0A" and int(fields[1].split(":")[1], 16) in ports:
            remaining.append(fields[1])
print("TEARDOWN_LISTENERS=" + (",".join(remaining) if remaining else "none"))
raise SystemExit(2 if remaining else 0)
PY
  if test "${PIPESTATUS[0]}" != 0; then code=2; stopped=0; fi
  rm -f -- "$run/password"
  if test "$stopped" = 1; then
    # Exactly the two new directories created above, never any owner path or clone artifacts.
    printf 'Removing disposable directories: %s/sandbox %s/repository\n' "$run" "$run"
    rm -rf -- "$run/sandbox" "$run/repository"
  fi
  progress "Run finished LIVE_EXIT=$code evidence=$evidence"
  printf '{"live_exit":%s,"evidence":"%s","run_root":"%s"}\n' "$code" "$evidence" "$run" > "$run/run.json"
  # A setup/isolation stop still has an actual ignored evidence directory, not a merely proposed Windows path.
  mkdir -p -- "$evidence"
  for log in version.txt isolation.txt progress.txt config-before-api.json config-before-teardown.json containment-before-api.json containment-before-teardown.json run.json; do
    if test -f "$run/$log"; then cp -- "$run/$log" "$evidence/$log"; fi
  done
  if ! test -f "$evidence/windows-run.json"; then
    printf '{"exit":null,"locked_seconds":0,"skipped":"Stopped before the Windows host/build lock"}\n' > "$evidence/windows-run.json"
  fi
  printf 'LIVE_EXIT=%s\nEvidence directory: %s\nRun logs: %s\n' "$code" "$evidence" "$run"
  exit "$code"
}
trap teardown EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# No inherited provider credentials, proxy variables, service settings, or owner caches.
isolated_env=(env -i "PATH=$isolated_path" "HOME=$run/sandbox/home" "OPENCODE_TEST_HOME=$run/sandbox/home"
  "XDG_CACHE_HOME=$run/sandbox/cache" "XDG_CONFIG_HOME=$run/sandbox/xdg-config"
  "XDG_DATA_HOME=$run/sandbox/data" "XDG_STATE_HOME=$run/sandbox/state"
  "OPENCODE_CONFIG_DIR=$run/sandbox/config" "OPENCODE_DB=$run/sandbox/opencode.db"
  "OPENCODE_CONFIG=$run/opencode.live.json" 'OPENCODE_CONFIG_CONTENT={}'
  'OPENCODE_DISABLE_PROJECT_CONFIG=true' 'OPENCODE_DISABLE_CLAUDE_CODE=true'
  'OPENCODE_DISABLE_FILEWATCHER=true' 'OPENCODE_DISABLE_MODELS_FETCH=true' 'OPENCODE_DISABLE_FFF=true'
  "BUN_RUNTIME_TRANSPILER_CACHE_PATH=$run/sandbox/transpiler-cache" "TMPDIR=$run/sandbox/tmp"
  'GIT_CONFIG_NOSYSTEM=1' 'GIT_CONFIG_GLOBAL=/dev/null' 'GIT_CONFIG_SYSTEM=/dev/null'
  'GIT_AUTHOR_NAME=Revert Live Harness' 'GIT_AUTHOR_EMAIL=revert-live@example.invalid'
  'GIT_COMMITTER_NAME=Revert Live Harness' 'GIT_COMMITTER_EMAIL=revert-live@example.invalid'
  'BILLION_CONTEXT_PLUGIN=0' 'LANG=C.UTF-8' 'TZ=UTC' 'npm_config_offline=true')
read -r server_port model_port < <(python3 - <<'PY'
import socket

sockets = []
ports = []
while len(ports) < 2:
    listener = socket.socket()
    listener.bind(("127.0.0.1", 0))
    port = listener.getsockname()[1]
    if port in [49375, 18789]:
        listener.close()
        continue
    sockets.append(listener)
    ports.append(port)
print(*ports)
PY
)
python3 - "$clone/tests/opencode-revert-live/opencode.live.json" "$run/opencode.live.json" "$model_port" "$bundled" "$(readlink -f "$(command -v true)")" <<'PY'
import json
import pathlib
import sys

source, output, port, bundled, true_binary = sys.argv[1:]
config = json.loads(pathlib.Path(source).read_text().replace("__MODEL_PORT__", port))
servers = json.loads(pathlib.Path(bundled).read_text())
config["mcp"] = {"servers": {name: {"type": "local", "command": [true_binary], "disabled": True} for name in servers}}
pathlib.Path(output).write_text(json.dumps(config, indent=2) + "\n")
pathlib.Path(output).with_name("bundled-mcp.json").write_text(json.dumps(servers, indent=2) + "\n")
PY
python3 - "$run/password" <<'PY'
import pathlib
import secrets
import sys

pathlib.Path(sys.argv[1]).write_text(secrets.token_hex(24) + "\n")
PY
chmod 600 "$run/password"
"${isolated_env[@]}" "$git" -c gc.auto=0 -c maintenance.auto=false init --quiet "$run/repository"
printf 'kept-before\n' > "$run/repository/kept.txt"
printf 'anchor-before\n' > "$run/repository/anchor.txt"
"${isolated_env[@]}" "$git" -c gc.auto=0 -c maintenance.auto=false -C "$run/repository" add kept.txt anchor.txt
"${isolated_env[@]}" "$git" -c gc.auto=0 -c maintenance.auto=false -C "$run/repository" -c commit.gpgsign=false commit --quiet --no-gpg-sign -m 'Seed isolated revert files'
"${isolated_env[@]}" "$server" --version > "$run/version.txt" 2>&1 || {
  printf 'STOP: unwrapped binary did not run independently; see %s/version.txt.\n' "$run"; exit 2;
}
printf 'Server version: '; tr '\n' ' ' < "$run/version.txt"; printf '\n'
cat > "$run/contained.sh" <<'SH'
set -euo pipefail
run=$1; binary=$2; port=$3; bun=$4; model=$5; model_port=$6
trap 'exit 0' TERM INT
"$bun" "$model" "$run" "$run/repository" "$model_port" > "$run/model-events.jsonl" 2> "$run/model-stderr.txt" < /dev/null &
printf '%s\n' "$!" > "$run/model.pid"
bash -c '
  run=$1; binary=$2; port=$3
  IFS= read -r OPENCODE_PASSWORD < "$run/password"
  export OPENCODE_PASSWORD OPENCODE_SERVER_USERNAME=opencode
  cd "$run/repository"
  exec -a "revert-live:$run:$binary" "$binary" serve --hostname 127.0.0.1 --port "$port"
' throwaway "$run" "$binary" "$port" > "$run/server.txt" 2>&1 < /dev/null &
printf '%s\n' "$!" > "$run/server.pid"
wait -n
SH
if command -v systemd-run >/dev/null && command -v systemctl >/dev/null; then
  systemd-run --user --scope --quiet --unit="$unit" -- "${isolated_env[@]}" "$bash" "$run/contained.sh" \
    "$run" "$server" "$server_port" "$bun" "$model_script" "$model_port" > "$run/scope.txt" 2>&1 < /dev/null &
  scope_runner=$!
  for ((attempt=0; attempt<50; attempt++)); do
    if test -f "$run/server.pid"; then containment=systemd; break; fi
    kill -0 "$scope_runner" 2>/dev/null || break
    sleep 0.1
  done
fi
if test -z "$containment"; then
  # Only fall back after a failed scope creation, never while an uncertain launcher still runs.
  if test -n "$scope_runner" && kill -0 "$scope_runner" 2>/dev/null; then
    containment=systemd; progress 'STOP: scope creation did not settle'; exit 2
  fi
  command -v unshare >/dev/null || { progress 'STOP: scope unavailable and unshare missing'; exit 2; }
  unshare --user --map-user="$(id -u)" --map-group="$(id -g)" --pid --fork --kill-child --mount-proc \
    "${isolated_env[@]}" "$bash" "$run/contained.sh" "$run" "$server" "$server_port" "$bun" "$model_script" "$model_port" \
    > "$run/namespace.txt" 2>&1 < /dev/null &
  scope_runner=$!; containment=namespace
fi
ready=0
for ((attempt=0; attempt<300; attempt++)); do
  kill -0 "$scope_runner" 2>/dev/null || { printf 'STOP: containment exited during startup; see run logs.\n'; exit 2; }
  if test -f "$run/model-ready.json" && grep -Fq "server listening on http://127.0.0.1:$server_port" "$run/server.txt"; then ready=1; break; fi
  sleep 0.1
done
test "$ready" = 1 || { printf 'STOP: unwrapped isolated startup did not become ready.\n'; exit 2; }
# Bun records host PIDs; locate the server inside the verified containment (namespace PIDs differ).
if test "$containment" = systemd; then
  model_pid=$(< "$run/model.pid")
  server_pid=$(< "$run/server.pid")
else
  # The unshare launcher owns this one init; record its host PID before enumerating its namespace.
  python3 - "$scope_runner" "$run" <<'PY'
import pathlib,sys
pid, root = sys.argv[1:]
children = pathlib.Path(f"/proc/{pid}/task/{pid}/children").read_text().split()
if len(children) != 1: raise SystemExit("STOP: namespace launcher does not own exactly one init")
pathlib.Path(root, "namespace-init.pid").write_text(children[0])
PY
  server_pid=$(python3 - "$run" <<'PY'
import pathlib,sys
marker = ("revert-live:" + sys.argv[1] + ":").encode()
for item in pathlib.Path("/proc").iterdir():
    if item.name.isdigit():
        try:
            if (item / "cmdline").read_bytes().startswith(marker): print(item.name)
        except FileNotFoundError: pass
PY
)
  model_pid=$(python3 - "$run" "$model_script" <<'PY'
import pathlib,sys
for item in pathlib.Path("/proc").iterdir():
    if item.name.isdigit():
        try:
            args = (item / "cmdline").read_bytes().split(b"\0")
            if sys.argv[1].encode() in args and sys.argv[2].encode() in args: print(item.name)
        except FileNotFoundError: pass
PY
)
fi
progress "Started contained scripted model PID=$model_pid port=$model_port; unwrapped server PID=$server_pid port=$server_port; $containment $unit"
check_scope before-api || { progress 'STOP: initial containment check failed'; exit 2; }
check_fds before-api || { progress 'STOP: initial FD isolation check failed'; exit 2; }
check_config before-api || { progress 'STOP: initial configured-provider/plugin/MCP isolation check failed'; exit 2; }
config_checked=1
progress 'Decision: own PID/listener, file descriptors, configured provider, models, external plugins and MCP are isolated; starting locked Windows part'
printf 'Run logs: %s\nEvidence directory: %s\n' "$run" "$evidence"
wrapper=()
if test -n "${LIVE_RUN_WRAPPER:-}"; then read -r -a wrapper <<< "$LIVE_RUN_WRAPPER"; fi
set +e
"${wrapper[@]}" powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(wslpath -w "$clone/tests/opencode-revert-live/run.ps1")" \
  -EvidenceRoot "$(wslpath -w "$evidence")" -BaseUrl "http://127.0.0.1:$server_port" \
  -PasswordFile "$(wslpath -w "$run/password")" -Directory "$run/repository" -DirectoryUnc "$(wslpath -w "$run/repository")" \
  > "$run/windows.txt" 2>&1
code=$?
set -e
tr -d '\r' < "$run/windows.txt"
progress "Windows run exited code=$code"
exit "$code"
