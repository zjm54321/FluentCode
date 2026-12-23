# Pinned Windows CUA helper payload

Preparation pins the unmodified DeepSeek helper from `deepseek-ai/deepseek-harness`
tag `dsh-v0.3.0-rc.4`, commit
`22a53e17f6b4c38096bfa655da76c46f2f9887b3` (MIT), upgraded on 2026-12-23.
Upstream `CuaWindows.csproj` sets `AssemblyName=dsh-cua-windows`: the output is
**`dsh-cua-windows.exe`**, targeting **.NET Framework 4.8 / win-x64**, not .NET 11.
Windows 10 21H2 and later include .NET Framework 4.8; the helper remains a separate
process/assembly graph from FluentCode.

```powershell
.\tools\cua-runtime\prepare.ps1
.\tools\cua-runtime\verify-helper.ps1 -ReportPath '<new evidence directory>\cua-helper-protocol.md'
```

Preparation downloads only the exact commit ZIP and checks its tracked SHA-256,
or exports that commit from `-UpstreamSourceDir` (a Git checkout at the pin).
It publishes into a fresh isolated tree with upstream locked NuGet dependencies,
using the installed SDK (`-DotNetPath` can explicitly select another installed SDK).
Only explicit preparation performs network restore/downloads. Ordinary build,
publish and MSIX packaging never prepare/download the helper.

The complete publish output, binding redirects, upstream `LICENSE`, and
`protocol.schema.json` go into ignored `tools/cua-runtime/dist/win-x64/`.
`cua-runtime-manifest.json` records the commit, executable, SDK and lowercase
SHA-256/byte length of every payload file; only the manifest itself is excluded
from its file table. Offline validation requires the exact file set, rejects
dot-paths/reparse points, and checks every hash/length. No DLL is selected or
trimmed by hand.

Build/publish fail clearly if the bundle is absent, then replace the entire
`CuaRuntime/` output/publish directory with the verified local candidate. This
prevents stale net48 DLLs surviving dependency updates. WAP treats it as opaque
payload, not application references or activation metadata; packaging also
checks reused publish output against the prepared candidate. Attribution ships
as `ThirdPartyNotices/CuaWindows.txt`.

The verification script checks all payload bytes, stages a new writable temporary
copy, launches only that helper, validates the connector endpoint and exact
hello/ready identity, sends only read-only `getCapabilities`, receives `closed`,
and releases the connector/lifetime Job. It requires zero helper processes before
and after and records the exact observed JSON/arguments in Markdown plus JSON.
It neither launches FluentCode nor sends GUI/input/screenshot/clipboard actions.

The shared server writes `dsh-cua-windows.log` beside its executable. The later
application integration must verify and stage the **complete** payload into
per-user writable storage (MSIX `LocalState`) before launching, preserving binding
redirects and keeping logs private. Do not launch from read-only WindowsApps.
The endpoint is scoped by current-user SID, Windows session and executable hash;
the executable-only runtime key does not validate dependency DLLs.
