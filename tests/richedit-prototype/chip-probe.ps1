# Silent measurement of composer chips (tests/richedit-prototype/ChipProbe.cs). It starts the harness in its
# --chip-probe mode only; that mode shows one window outside every monitor, without activation, and sends no input.
#   -Out      directory for chip-probe.log and the captures (created; must not hold an earlier run)
#   -Place    left  = beyond the left edge of the desktop (the nearest monitor, and so the scale, is the leftmost one)
#             right = beyond the right edge
#   -Theme    dark | light
#   -Scale    monitor = the scale Windows gives the window (the primary monitor's); 100 = rendered at 100% (the window gets
#             no DPI awareness)
#   -Via      x,y: a point of the desktop the still hidden window is moved to first, to take that monitor's scale
#   -MarkCandidate  a file holding a path string, drawn beside the production brand marks
#   -Pictures the editor falls back to opaque pictures at once, for a comparison in the same build
#   -Build    build the harness first (offline, from the NuGet cache; never the product)
# The probe ends by itself within 50 seconds. This script ends its whole process tree after 60 at the latest, also
# when the script itself is stopped (the job object closes with it), and reports whether a probe process is left.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Out,
    [ValidateSet('left','right')][string]$Place = 'left',
    [ValidateSet('dark','light')][string]$Theme = 'dark',
    [ValidateSet('monitor','100')][string]$Scale = 'monitor',
    [string]$Via = '',
    [string]$MarkCandidate = '',
    [switch]$Pictures,
    [switch]$Build
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$limitSeconds = 60
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
if (Test-Path (Join-Path $Out 'chip-probe.log')) { throw "$Out already holds a probe run; give a new directory." }
if ($Build) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
    if (-not $msbuild) { throw 'Visual Studio MSBuild missing; nothing will be installed.' }
    $cache = Join-Path $env:USERPROFILE '.nuget\packages'
    & $msbuild (Join-Path $PSScriptRoot 'RichEditPrototype.csproj') /restore /t:Build /m:1 /nologo /verbosity:minimal /warnaserror /p:TreatWarningsAsErrors=true /p:Configuration=Debug /p:Platform=x64 "/p:RestoreSources=$cache" /p:RestoreLockedMode=true /p:NuGetAudit=false "/flp:logfile=$Out\chip-probe-msbuild.log;verbosity=minimal;encoding=UTF-8"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$exe = Join-Path $PSScriptRoot 'bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\RichEditPrototype.exe'
if (!(Test-Path $exe)) { throw "Harness not built: $exe (use -Build)." }
if (Get-Process -Name RichEditPrototype -ErrorAction SilentlyContinue) { throw 'A RichEditPrototype process is already running; refusing to start another.' }
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class ChipProbeLauncher {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)] struct BASIC_LIMITS {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)] struct EXTENDED_LIMITS {
        public BASIC_LIMITS Basic; public IO_COUNTERS Io; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessW(string application, StringBuilder command,
        IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref EXTENDED_LIMITS limits, int length);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    // Starts the probe suspended inside a job that dies with this launcher, without the "application starting" cursor,
    // and ends the whole job when the time is up. Returns the exit code, or 124 after a forced end.
    public static int Run(string exe, string arguments, string directory, int milliseconds, out int processId, out bool forced) {
        processId = 0; forced = false;
        IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        try {
            EXTENDED_LIMITS limits = new EXTENDED_LIMITS();
            limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(EXTENDED_LIMITS)))) throw new Win32Exception();
            STARTUPINFO startup = new STARTUPINFO();
            startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            startup.dwFlags = 0x80; // STARTF_FORCEOFFFEEDBACK
            PROCESS_INFORMATION process;
            StringBuilder command = new StringBuilder("\"" + exe + "\" " + arguments);
            if (!CreateProcessW(exe, command, IntPtr.Zero, IntPtr.Zero, false, 0x4 /* CREATE_SUSPENDED */, IntPtr.Zero, directory, ref startup, out process))
                throw new Win32Exception();
            try {
                processId = process.dwProcessId;
                if (!AssignProcessToJobObject(job, process.hProcess)) {
                    int error = Marshal.GetLastWin32Error();
                    TerminateProcess(process.hProcess, 125);
                    throw new Win32Exception(error, "The probe could not be put under the launcher's job; it was not started.");
                }
                ResumeThread(process.hThread);
                if (WaitForSingleObject(process.hProcess, (uint)milliseconds) != 0) {
                    forced = true;
                    TerminateJobObject(job, 124);
                    WaitForSingleObject(process.hProcess, 5000);
                }
                uint code;
                GetExitCodeProcess(process.hProcess, out code);
                return unchecked((int)code);
            }
            finally { CloseHandle(process.hThread); CloseHandle(process.hProcess); }
        }
        finally { CloseHandle(job); } // Closing the job ends anything of the tree that is still alive.
    }
}
'@
$arguments = '--chip-probe --out "' + $Out + '" --place ' + $Place + ' --theme ' + $Theme
if ($Scale -eq '100') { $arguments += ' --scale 100' }
if ($Via -match '^-?\d+,-?\d+$') { $arguments += ' --via ' + $Via }
if ($MarkCandidate) { $arguments += ' --mark-candidate "' + (Resolve-Path $MarkCandidate).Path + '"' }
if ($Pictures) { $arguments += ' --pictures' }
$processId = 0
$forced = $false
$started = [DateTime]::UtcNow
$code = [ChipProbeLauncher]::Run($exe, $arguments, (Split-Path $exe), $limitSeconds * 1000, [ref]$processId, [ref]$forced)
$seconds = [Math]::Round(([DateTime]::UtcNow - $started).TotalSeconds, 1)
Start-Sleep -Milliseconds 300
$left = @(Get-Process -Name RichEditPrototype -ErrorAction SilentlyContinue).Count
$log = Join-Path $Out 'chip-probe.log'
$first = if (Test-Path $log) { Get-Content $log -TotalCount 1 -Encoding UTF8 } else { '(no log written)' }
Write-Output "PROBE pid=$processId exit=$code forced-end=$forced seconds=$seconds processes-left=$left"
Write-Output "PROBE first log line: $first"
if ($left -ne 0) { exit 126 }
exit $code
