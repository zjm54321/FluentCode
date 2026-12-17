[CmdletBinding()]
param([string]$UnpackedDirectory, [string]$ExpectedPayloadDirectory, [string]$EvidenceRoot)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$tokens = $null; $parseErrors = $null
$scriptAst = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repo 'scripts/package-msix.ps1'), [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
$forbidden = $scriptAst.FindAll({ param($node)
    $node -is [Management.Automation.Language.CommandAst] -and
    $node.GetCommandName() -in @('Import-Certificate', 'Add-AppxPackage', 'Add-AppPackage', 'Start-Process', 'Restart-Service')
}, $true)
if ($forbidden.Count) { throw 'Packaging must not install/trust/launch/elevate/restart anything.' }
[xml]$appXaml = Get-Content -Raw (Join-Path $repo 'src/FluentCode/App.xaml')
$sources = @($appXaml.SelectNodes('//*[local-name()="ResourceDictionary.MergedDictionaries"]/*') | ForEach-Object { $_.GetAttribute('Source') })
$devIndex = [array]::IndexOf($sources, 'ms-appx:///DevWinUI/Themes/Generic.xaml')
$toolkitIndex = [array]::IndexOf($sources, 'ms-appx:///CommunityToolkit.WinUI.Controls.SettingsControls/Themes/Generic.xaml')
$appIndex = [array]::IndexOf($sources, 'ms-appx:///Styles/AppTokens.xaml')
if ($devIndex -lt 0 -or $toolkitIndex -le $devIndex -or $appIndex -le $toolkitIndex) {
    throw 'Merge DevWinUI before Toolkit SettingsControls, then app overrides, to preserve shared Toolkit resources.'
}
$manifestPath = if ($UnpackedDirectory) { Join-Path $UnpackedDirectory 'AppxManifest.xml' } else { Join-Path $repo 'packaging/FluentCode.Package/Package.appxmanifest' }
[xml]$manifest = Get-Content -Raw -LiteralPath $manifestPath
$ns = [Xml.XmlNamespaceManager]::new($manifest.NameTable)
foreach ($entry in @{
    f = 'http://schemas.microsoft.com/appx/manifest/foundation/windows10'
    uap10 = 'http://schemas.microsoft.com/appx/manifest/uap/windows10/10'
    desktop = 'http://schemas.microsoft.com/appx/manifest/desktop/windows10'
    com = 'http://schemas.microsoft.com/appx/manifest/com/windows10'
    uap = 'http://schemas.microsoft.com/appx/manifest/uap/windows10'
    rescap = 'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities'
}.GetEnumerator()) { $ns.AddNamespace($entry.Key, $entry.Value) }
function Assert([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
$mathAssets = @('index.html', 'renderer.js', 'tex-svg-full.js', 'LICENSE', 'NOTICE.md') | ForEach-Object { "Assets/OpenCode/Math/$_" }
[xml]$appProject = Get-Content -Raw (Join-Path $repo 'src/FluentCode/FluentCode.csproj')
$mathContent = $appProject.SelectSingleNode('/Project/ItemGroup/Content[@Include="Assets\OpenCode\Math\**\*"]')
Assert ($null -ne $mathContent -and $mathContent.CopyToOutputDirectory -eq 'PreserveNewest' -and $mathContent.CopyToPublishDirectory -eq 'PreserveNewest') 'MathJax assets must be included in both build and publish payloads.'
$cuaTargets = @('ValidateOpenCodeCuaRuntime', 'CopyOpenCodeCuaRuntimeToOutput', 'CopyOpenCodeCuaRuntimeToPublish')
foreach ($target in $cuaTargets) {
    Assert ($null -ne $appProject.SelectSingleNode("/Project/Target[@Name='$target']")) "Missing offline CuaRuntime build target: $target"
}
Assert ($null -ne $appProject.SelectSingleNode('/Project/ItemGroup/Content[@Include="ThirdPartyNotices\CuaWindows.txt"]')) 'CUA attribution must ship in the application payload.'
[xml]$wapProject = Get-Content -Raw (Join-Path $repo 'packaging/FluentCode.Package/FluentCode.Package.wapproj')
Assert ($null -ne $wapProject.SelectSingleNode('//*[local-name()="Error"][contains(@Condition,"CuaRuntime\dsh-cua-windows.exe")]')) 'WAP must require prepared CuaRuntime before packaging.'
foreach ($relative in $mathAssets) {
    Assert (Test-Path -LiteralPath (Join-Path "$repo/src/FluentCode" $relative) -PathType Leaf) "Missing MathJax asset: $relative"
}
$identity = $manifest.SelectSingleNode('/f:Package/f:Identity', $ns)
Assert ($identity.Name -eq 'mingz.SST.OpenCodeDesktop.Fluent' -and $identity.Publisher -eq 'CN=mingz' -and $identity.Version -eq '1.2612.23.0' -and $identity.ProcessorArchitecture -eq 'x64') 'Unexpected package identity/version/publisher/architecture.'
$family = $manifest.SelectSingleNode('/f:Package/f:Dependencies/f:TargetDeviceFamily', $ns)
Assert ($family.Name -eq 'Windows.Desktop' -and $family.MinVersion -eq '10.0.19044.0' -and $family.MaxVersionTested -eq '10.0.26100.0') 'Unexpected OS contract.'
Assert ($manifest.SelectNodes('/f:Package/f:Dependencies/f:PackageDependency', $ns).Count -eq 0) 'Self-contained package must not depend on an App SDK/.NET framework package.'
$application = $manifest.SelectSingleNode('/f:Package/f:Applications/f:Application', $ns)
Assert ($application.Executable -eq 'FluentCode.exe' -and $application.EntryPoint -eq 'Windows.FullTrustApplication' -and $application.GetAttribute('TrustLevel', $ns.LookupNamespace('uap10')) -eq 'mediumIL') 'Unexpected full-trust application entrypoint.'
$toast = $manifest.SelectSingleNode('//desktop:ToastNotificationActivation', $ns)
$server = $manifest.SelectSingleNode('//com:ExeServer', $ns)
Assert ($toast.ToastActivatorCLSID -eq '77E0A389-0925-45DF-A8D1-7B7552DAB83D' -and $server.Class.Id -eq $toast.ToastActivatorCLSID -and $server.Executable -eq 'FluentCode.exe' -and $server.Arguments -eq '----AppNotificationActivated:') 'Toast COM activation contract mismatch.'
$protocols = @($manifest.SelectNodes('/f:Package/f:Applications/f:Application/f:Extensions/uap:Extension[@Category="windows.protocol"]/uap:Protocol', $ns))
Assert ($protocols.Count -eq 1 -and $protocols[0].Name -ceq 'opencode' -and $protocols[0].SelectSingleNode('uap:DisplayName', $ns).InnerText -eq 'OpenCode 会话链接') 'The package opens opencode: links, that scheme alone, under its Chinese name.'
Assert ($manifest.SelectNodes('/f:Package/f:Capabilities/*', $ns).Count -eq 1) 'A link association needs no capability beyond runFullTrust.'
Assert ($manifest.SelectNodes('//rescap:Capability[@Name="runFullTrust"]', $ns).Count -eq 1) 'Missing runFullTrust capability.'
$startupTasks = @($manifest.SelectNodes('/f:Package/f:Applications/f:Application/f:Extensions/desktop:Extension[@Category="windows.startupTask"]/desktop:StartupTask', $ns))
Assert ($startupTasks.Count -eq 1 -and $startupTasks[0].TaskId -ceq 'FluentCodeStartupTask' -and $startupTasks[0].Enabled -ceq 'false' -and $startupTasks[0].DisplayName -ceq 'FluentCode' -and $startupTasks[0].ParentNode.Executable -ceq 'FluentCode.exe' -and $startupTasks[0].ParentNode.EntryPoint -ceq 'Windows.FullTrustApplication') 'Expected exactly one opt-in FluentCode native startup task.'
Assert ($manifest.OuterXml -notmatch 'appinstaller') 'No update endpoint is authorized.'
$checked = 0
$win2DClasses = @()
if ($UnpackedDirectory) {
    . (Join-Path $repo 'tools/cua-runtime/runtime.ps1')
    $null = Read-CuaRuntimeManifest (Join-Path $UnpackedDirectory 'CuaRuntime')
    foreach ($relative in @('CuaRuntime/dsh-cua-windows.exe', 'CuaRuntime/cua-runtime-manifest.json', 'CuaRuntime/protocol.schema.json', 'CuaRuntime/LICENSE', 'ThirdPartyNotices/CuaWindows.txt')) {
        Assert (Test-Path -LiteralPath (Join-Path $UnpackedDirectory $relative) -PathType Leaf) "Missing CUA packaged payload: $relative"
    }
    $resourceEvidence = if ($EvidenceRoot) { $EvidenceRoot } else { Join-Path ([IO.Path]::GetTempPath()) ('fc-msix-pri-' + [guid]::NewGuid().ToString('N')) }
    $sourcePri = if ($ExpectedPayloadDirectory) { Join-Path $ExpectedPayloadDirectory 'FluentCode.pri' } else { '' }
    & (Join-Path $PSScriptRoot 'verify-resource-index.ps1') -PriPath (Join-Path $UnpackedDirectory 'resources.pri') -SourcePriPath $sourcePri -EvidenceRoot $resourceEvidence
    foreach ($relative in @('FluentCode.exe', 'FluentCode.dll', 'resources.pri', 'Microsoft.Terminal.Control.dll', 'Microsoft.UI.Xaml.dll', 'coreclr.dll', 'hostfxr.dll', 'System.Private.CoreLib.dll', 'BrowserRuntime/node.exe', 'BrowserRuntime/sidecar.mjs', 'BrowserRuntime/node_modules/lighthouse/package.json', 'BrowserRuntime/runtime-manifest.json', 'LICENSE', 'licenses/fluentui-system-icons-LICENSE.txt', 'ThirdPartyNotices/WindowsTerminalControl-LICENSE.txt', 'ThirdPartyNotices/OpenCode.txt', 'Assets/AppIcon/app.ico', 'Assets/Square44x44Logo.png', 'Assets/Square150x150Logo.png', 'Assets/StoreLogo.png')) {
        Assert (Test-Path -LiteralPath (Join-Path $UnpackedDirectory $relative) -PathType Leaf) "Missing packaged payload: $relative"
    }
    foreach ($relative in $mathAssets) {
        Assert (Test-Path -LiteralPath (Join-Path $UnpackedDirectory $relative) -PathType Leaf) "Missing packaged MathJax payload: $relative"
    }
    foreach ($relative in @('DevWinUI.dll', 'DevWinUI.Base.dll', 'Microsoft.Graphics.Canvas.dll', 'Microsoft.Graphics.Canvas.Interop.dll', 'Microsoft.Graphics.Canvas.winmd', 'ThirdPartyNotices/DevWinUI.txt')) {
        Assert (Test-Path -LiteralPath (Join-Path $UnpackedDirectory $relative) -PathType Leaf) "Missing DevWinUI/Win2D payload: $relative"
    }
    foreach ($relative in @('Uno.Toolkit.WinUI.dll', 'Uno.Toolkit.dll', 'Uno.UI.Extras.dll', 'ThirdPartyNotices/UnoToolkit.txt')) {
        Assert (Test-Path -LiteralPath (Join-Path $UnpackedDirectory $relative) -PathType Leaf) "Missing Uno Toolkit payload (the card layout panel): $relative"
    }
    $win2DClasses = @($manifest.SelectNodes('//f:Extension[@Category="windows.activatableClass.inProcessServer"]/f:InProcessServer[f:Path="Microsoft.Graphics.Canvas.dll"]/f:ActivatableClass', $ns))
    foreach ($class in @('Microsoft.Graphics.Canvas.CanvasDevice', 'Microsoft.Graphics.Canvas.CanvasBitmap', 'Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl')) {
        Assert ($class -in $win2DClasses.ActivatableClassId) "Missing Win2D activatable-class registration: $class"
    }
    $runtimeConfig = Get-Content -Raw (Join-Path $UnpackedDirectory 'FluentCode.runtimeconfig.json') | ConvertFrom-Json
    $rtProps = @($runtimeConfig.runtimeOptions.PSObject.Properties.Name)
    Assert (('framework' -notin $rtProps) -and ('frameworks' -notin $rtProps) -and ('includedFrameworks' -in $rtProps) -and $runtimeConfig.runtimeOptions.includedFrameworks) '.NET publish is not self-contained.'
    $metadata = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $UnpackedDirectory 'FluentCode.exe'))
    Assert ($metadata.ProductName -eq 'FluentCode' -and $metadata.FileVersion -eq '1.2612.23.0' -and $metadata.LegalCopyright.Contains('© 2026 mingz')) 'Unexpected executable product/version/copyright.'
    if ($ExpectedPayloadDirectory) {
        foreach ($file in Get-ChildItem -LiteralPath $ExpectedPayloadDirectory -File -Recurse | Where-Object Extension -ne '.pdb') {
            $relative = [IO.Path]::GetRelativePath($ExpectedPayloadDirectory, $file.FullName)
            # WAP consumes the app PRI into resources.pri; its candidates are compared above instead.
            if ($relative -eq 'FluentCode.pri') { continue }
            $target = Join-Path $UnpackedDirectory $relative
            Assert (Test-Path -LiteralPath $target -PathType Leaf) "Payload omitted by WAP: $relative"
            Assert ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $target).Hash) "Payload changed by packaging: $relative"
            $checked++
        }
        $preparedRuntime = Join-Path $repo 'artifacts/browser-runtime'
        foreach ($file in Get-ChildItem -LiteralPath $preparedRuntime -File -Recurse) {
            $relative = [IO.Path]::GetRelativePath($preparedRuntime, $file.FullName)
            $target = Join-Path (Join-Path $UnpackedDirectory 'BrowserRuntime') $relative
            Assert (Test-Path -LiteralPath $target -PathType Leaf) "Prepared BrowserRuntime file omitted: $relative"
            Assert ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $target).Hash) "Prepared BrowserRuntime differs: $relative"
        }
        $preparedCua = Join-Path $repo 'tools/cua-runtime/dist/win-x64'
        foreach ($file in Get-ChildItem -LiteralPath $preparedCua -File -Recurse) {
            $relative = [IO.Path]::GetRelativePath($preparedCua, $file.FullName)
            $target = Join-Path (Join-Path $UnpackedDirectory 'CuaRuntime') $relative
            Assert (Test-Path -LiteralPath $target -PathType Leaf) "Prepared CuaRuntime file omitted: $relative"
            Assert ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $target).Hash) "Prepared CuaRuntime differs: $relative"
        }
    }
}
$result = @{ Passed = $true; Manifest = $manifestPath; Identity = $identity.Name; Publisher = $identity.Publisher; Version = $identity.Version; PayloadFilesCompared = $checked; DevWinUIResourceOrderChecked = $true; Win2DActivatableClassCount = $win2DClasses.Count; InstalledOrLaunched = $false }
if ($EvidenceRoot) {
    New-Item -ItemType Directory -Path $EvidenceRoot -Force | Out-Null
    $result | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $EvidenceRoot 'package-validation.json')
}
$result | ConvertTo-Json
