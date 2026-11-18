# Silent pictures of native cards (tests/card-probe/CardProbe.cs). Not part of tests/run-suite.py.
# It never starts FluentCode: CardProbe.exe is its own program that loads the product's assembly and resource
# dictionaries from a copy of a Debug publish folder and shows one window outside every monitor, without activation,
# without input. Run it under the build lock:  bash /tmp/opencode/lane.sh run <lane> powershell.exe -NoProfile
#   -ExecutionPolicy Bypass -File tests/card-probe/card-probe.ps1 -Build -Out <dir> -Cards <file or directory>
#   -Out    directory for the pictures and probe-theme-scale.log. A picture is name-theme-scale.png only when it is
#           evidence of looks (see -Scale 0); every other one is name-theme-scale-not-evidence.png
#   -Cards  one .oui file, or a directory of .oui files
#   -Theme  light | dark          -Width  card width in DIP (808)
#   -Scale  percent, 125 by default (the owner's setting): XAML's own render, layout numbers only, never evidence.
#           0 = a real window at the scale of the nearest monitor, captured with PrintWindow. Such a picture is
#           evidence only while the display is awake: the last input is more recent than the display's idle timeout
#           and the capture differs from the one of the empty page before the card (the probe checks both per
#           picture and logs an EVIDENCE line). The list of monitors does not tell: an idle display sleeps and is
#           still listed. Nothing here wakes the display.
#   -Passive  the probe asks for no layout pass itself: an error in one (a layout cycle) then reaches the
#           application's unhandled-error handler, as it does in the product, instead of the probe's own call; the
#           data line then says under "live" whether the page still lays out with the card in it
#   -PopoverContent  what each Popover would show is laid out below the card in a FlyoutPresenter, the control an
#           open flyout puts it in; nothing is opened (an open flyout is a window of its own). Layout numbers only
#   -TableQuiet  milliseconds without a change of any table's width before a card is reported (1500); a longer wait
#           shows that a table has come to rest. Use a smaller -Batch with it: a probe process ends itself after 50 s
#   -Media  on | off: what the card's pictures, players and maps do by themselves. The switch "自动加载图片、音频、视频和
#           地图" reaches the product through a settings file of the probe's own, read by the product's settings service
#           (on = no file, the default; off = the stored exception). The card is scrolled past the visible part of
#           the page once, the probe waits (30 s at most) until nothing says it is loading, and a MEDIA line tells
#           what each element holds and which hosts were asked. With on, the card's own addresses ARE contacted.
#           One card per run: a probe process ends itself after 50 s
#   -FocusJump  no card is drawn (-Cards is still needed, any file): where the focus goes and whether the view moves
#           when a stock ScrollView gets what an unhandled click gives it, Focus(Pointer); FOCUS lines in the log.
#           The window is disabled first, so it cannot become active; no input is sent
#   -PxSweep  no card is drawn (-Cards is still needed, any file): for 1 to 2000 device pixels, whether the length
#           px / scale comes back as the same pixel from measure, arrange and placement (SWEEP and HEAD lines in the
#           log; tests/card-probe/PxSweep.cs). Give -Scale: one process is one scale
#   -FlexHarness  no card is drawn (-Cards is still needed, any file): the three candidate flex panels (Uno Toolkit's,
#           DevWinUI's, a stock StackPanel as the yardstick) in the cases a card's boxes cannot show: nesting depth,
#           measured at one width and arranged at another, a long text beside a button (DEPTH, SQUEEZE and ROW lines;
#           tests/card-probe/FlexHarness.cs). The record of why the Uno panel was chosen; run it again on an upgrade
#   -Automation  also writes automation/name-theme-scale.txt: every element that has an automation peer, in order
#   -Resize  after a card is reported at -Width, its host is set to 511, 340, 240 and back to the first width in the
#           same process, then the scale to 100% and back (given -Scale only), and the card is reported after each
#           step as name+511, name+340, name+240, name+back, name+s100, name+sback. Use -Batch 2
#   -RequireAwake  do nothing and exit 5 unless the last input is more recent than the display's idle timeout
#   -Batch  cards per probe process (16; use 8 with -Scale 0, where tall cards are captured page by page)
#   -App    the product's publish folder (default: the newest artifacts/native-debug-*/publish of this clone)
#   -Build  build the probe first (offline, from the NuGet cache; never the product)
#   -ErrorPaths  the other ways to the error bar: a card that failed is reported a second time (REPEAT line: the bar
#           must stay the same), and the renderer of a card that was drawn is made to fail in a repaint and in a theme
#           change (data lines name+repaint-fails and name+theme-change-fails)
# Each probe process draws at most -Batch cards and ends by itself within 50 seconds; this script ends its whole process
# tree after 60 at the latest, also when the script itself is stopped, and reports whether a probe process is left.
# A card whose layout does not come to rest (XAML's "layout cycle") leaves its page unable to lay out anything more.
# The probe reports that card and ends with 7; this script then starts a new process for the cards behind it, so one
# such card does not hide the others. That card is found by its "faults" in the log; it does not change the exit code.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Out,
    [Parameter(Mandatory=$true)][string]$Cards,
    [ValidateSet('light','dark')][string]$Theme = 'light',
    [ValidateRange(0,300)][int]$Scale = 125,
    [int]$Width = 808,
    [string]$App = '',
    [switch]$Build,
    [switch]$ErrorPaths,
    [switch]$RequireAwake,
    [switch]$Passive,
    [switch]$PopoverContent,
    [ValidateSet('','on','off')][string]$Media = '',
    [switch]$FocusJump,
    [switch]$PxSweep,
    [switch]$Resize,
    [switch]$FlexHarness,
    [switch]$Automation,
    [ValidateRange(0,20000)][int]$TableQuiet = 0,
    [ValidateRange(1,16)][int]$Batch = 16
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (!$App) { $App = Get-ChildItem (Join-Path $repo 'artifacts') -Directory -Filter 'native-debug-*' | Sort-Object Name | Select-Object -Last 1 | ForEach-Object { Join-Path $_.FullName 'publish' } }
if (!$App -or !(Test-Path (Join-Path $App 'FluentCode.dll'))) { throw "No product build at '$App'; build the product first (lane.sh build)." }
$App = (Resolve-Path $App).Path
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$files = @(if (Test-Path $Cards -PathType Container) { Get-ChildItem $Cards -Filter '*.oui' | Sort-Object Name | ForEach-Object FullName } else { (Resolve-Path $Cards).Path })
if ($files.Count -eq 0) { throw "No .oui file at $Cards." }
if (Get-Process -Name CardProbe -ErrorAction SilentlyContinue) { throw 'A CardProbe process is already running; refusing to start another.' }
$bin = Join-Path $PSScriptRoot 'bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64'
if ($Build) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
    if (-not $msbuild) { throw 'Visual Studio MSBuild missing; nothing will be installed.' }
    $cache = Join-Path $env:USERPROFILE '.nuget\packages'
    & $msbuild (Join-Path $PSScriptRoot 'CardProbe.csproj') /restore /t:Build /m:1 /nologo /verbosity:minimal /warnaserror /p:TreatWarningsAsErrors=true /p:Configuration=Debug /p:Platform=x64 "/p:RestoreSources=$cache" /p:RestoreLockedMode=true /p:NuGetAudit=false "/flp:logfile=$Out\card-probe-msbuild.log;verbosity=minimal;encoding=UTF-8"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if (!(Test-Path (Join-Path $bin 'CardProbe.exe'))) { throw "Probe not built: $bin (use -Build)." }
# The probe runs in a copy of the product's folder, so the product's build output stays as it was built.
$mirror = Join-Path $PSScriptRoot 'bin\app'
& robocopy.exe $App $mirror /MIR /XF *.pdb FluentCode.exe /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying the product's folder failed: robocopy $LASTEXITCODE" }
foreach ($name in 'CardProbe.exe', 'CardProbe.dll', 'CardProbe.runtimeconfig.json') { Copy-Item (Join-Path $bin $name) $mirror -Force }
# The product's compiled resources (App.xaml, Styles, the control libraries' themes) under the name the probe's process looks for.
Copy-Item (Join-Path $mirror 'FluentCode.pri') (Join-Path $mirror 'resources.pri') -Force
# The product keeps its data under this root when it is set; nothing of the user's is read or written.
$env:FC_STARTUP_SMOKE_ROOT = Join-Path $Out 'appdata'
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class CardProbeLauncher {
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
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("kernel32.dll")] static extern uint GetTickCount();
    // Seconds since the last keyboard or mouse input. Read only.
    public static double IdleSeconds() {
        LASTINPUTINFO info = new LASTINPUTINFO(); info.Size = 8;
        return GetLastInputInfo(ref info) ? unchecked(GetTickCount() - info.Time) / 1000.0 : double.MaxValue;
    }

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
# The display state, read before the run. With the monitors off Windows offers one 1024 x 768 display at 100% and a
# hidden window cannot get the monitor's scale. A display that sleeps after its idle timeout is still listed, but
# the compositor presents no frames and PrintWindow can return an older one: hence the idle test.
Add-Type -AssemblyName System.Windows.Forms
$screens = @([System.Windows.Forms.Screen]::AllScreens | ForEach-Object { '{0}x{1}{2}' -f $_.Bounds.Width, $_.Bounds.Height, $(if ($_.Primary) { ' primary' } else { '' }) })
$off = $screens.Count -eq 1 -and $screens[0] -like '1024x768*'
# Seconds of idle after which the display turns off (the plan's VIDEOIDLE value for the present power source; 0 = never).
$indexes = @(powercfg.exe /query SCHEME_CURRENT SUB_VIDEO VIDEOIDLE | Select-String '0x[0-9a-fA-F]{8}\s*$' | ForEach-Object { [Convert]::ToInt32(($_.Line -replace '.*(0x[0-9a-fA-F]{8})\s*$', '$1'), 16) })
$battery = [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus -eq 'Offline'
$timeout = if ($indexes.Count -ge 2) { $indexes[$indexes.Count - $(if ($battery) { 1 } else { 2 })] } else { -1 }
$idle = [Math]::Round([CardProbeLauncher]::IdleSeconds())
$awake = !$off -and ($timeout -eq 0 -or ($timeout -gt 0 -and $idle -lt $timeout))
$evidence = if ($Scale -ne 0) { 'no (a given scale is XAML''s own render: layout numbers only)' } elseif (!$awake) { 'NO (display off or asleep: layout numbers only)' } else { 'per picture (see the EVIDENCE lines of the log)' }
Write-Output "DISPLAY screens=[$($screens -join ', ')] monitors-off=$off idle-seconds=$idle display-timeout=$timeout display-awake=$awake pictures-are-evidence=$evidence"
if ($RequireAwake -and !$awake) { Write-Output 'REFUSED: the display is off or asleep (last input older than the display timeout); nothing was started.'; exit 5 }
$exe = Join-Path $mirror 'CardProbe.exe'
$worst = 0; $next = 0; $stopped = Join-Path $Out 'stopped.txt'
while ($next -lt $files.Count) {
    $start = $next; $count = [Math]::Min($Batch, $files.Count - $start)
    $list = Join-Path $Out ('cards-' + $start + '.txt')
    $files[$start..($start + $count - 1)] | Set-Content -Encoding UTF8 $list
    Remove-Item $stopped -ErrorAction SilentlyContinue
    $arguments = '--out "' + $Out + '" --cards "' + $list + '" --theme ' + $Theme + ' --width ' + $Width + ' --display-timeout ' + $timeout
    if ($Scale -ne 0) { $arguments += ' --scale ' + $Scale }
    if ($ErrorPaths) { $arguments += ' --error-paths' }
    if ($Passive) { $arguments += ' --passive' }
    if ($PopoverContent) { $arguments += ' --popover-content' }
    if ($Media) { $arguments += ' --media ' + $Media }
    if ($FocusJump) { $arguments += ' --focus-jump' }
    if ($PxSweep) { $arguments += ' --px-sweep' }
    if ($FlexHarness) { $arguments += ' --flex-harness' }
    if ($Automation) { $arguments += ' --automation' }
    if ($Resize) { $arguments += ' --resize' }
    if ($TableQuiet -gt 0) { $arguments += ' --table-quiet ' + $TableQuiet }
    $processId = 0; $forced = $false; $started = [DateTime]::UtcNow
    $code = [CardProbeLauncher]::Run($exe, $arguments, $mirror, 60000, [ref]$processId, [ref]$forced)
    $seconds = [Math]::Round(([DateTime]::UtcNow - $started).TotalSeconds, 1)
    Start-Sleep -Milliseconds 300
    $left = @(Get-Process -Name CardProbe -ErrorAction SilentlyContinue).Count
    # Exit 7: the probe stopped after a card whose layout did not come to rest and left the number of cards it drew.
    $drawn = $count
    if ($code -eq 7 -and (Test-Path $stopped)) { $drawn = [Math]::Max(1, [Math]::Min($count, [int](Get-Content $stopped -Raw))); Remove-Item $stopped }
    Write-Output "PROBE cards=$start.. pid=$processId exit=$code forced-end=$forced seconds=$seconds processes-left=$left$(if ($drawn -lt $count) { " stopped-after=$drawn" })"
    if ($left -ne 0) { exit 126 }
    if ($code -ne 0 -and $code -ne 7) { $worst = $code }
    $next = $start + $drawn
}
exit $worst
