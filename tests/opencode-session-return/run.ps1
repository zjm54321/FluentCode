# Offline source-linked return-navigation tests. No restore, packages, live UI/service or production writes.
param([string]$EvidenceRoot = '')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dotnet = (Get-Command dotnet.exe).Source
$dotnetRoot = Split-Path $dotnet
$sdk = Get-ChildItem (Join-Path $dotnetRoot 'sdk') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$pack = Get-ChildItem (Join-Path $dotnetRoot 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk -or !$pack) { throw '.NET 11 SDK/reference pack required.' }
$output = if ($EvidenceRoot) { $EvidenceRoot } else { Join-Path ([IO.Path]::GetTempPath()) ('opencode-session-return-' + [guid]::NewGuid().ToString('N')) }
New-Item -ItemType Directory -Path $output | Out-Null
Write-Output "Evidence directory: $output"

# Fail closed on missing/duplicate names, changed indentation or unsupported method form.
# Capture complete current bodies, including multiline expression-bodied helpers, with no fallback.
function Extract-Method([string]$Source, [string]$Name) {
    $lines = $Source -split '\r?\n'
    $starts = @(for ($i = 0; $i -lt $lines.Length; $i++) {
        if ($lines[$i] -match ('^    private [^\r\n]*\b' + [regex]::Escape($Name) + '(?:<[^>]+>)?\(')) { $i }
    })
    if ($starts.Count -ne 1) { throw "Expected one production method: $Name" }
    $start = $starts[0]
    $body = $false; $expression = $false
    for ($i = $start; $i -lt $lines.Length; $i++) {
        if ($i -gt $start -and $lines[$i] -match '^    (private|public|internal) ') { throw "Missing method boundary: $Name" }
        if (!$body -and $lines[$i] -match '=>') { $expression = $true }
        if (!$expression -and $lines[$i] -eq '    {') { $body = $true }
        if (($body -and $lines[$i] -eq '    }') -or ($expression -and $lines[$i].TrimEnd().EndsWith(';'))) {
            return ($lines[$start..$i] -join "`r`n")
        }
    }
    throw "Unsupported production method form: $Name"
}
$pagePath = Join-Path $repo 'src/FluentCode/Pages/OpenCodePage.xaml.cs'
$page = [IO.File]::ReadAllText($pagePath)
$names = @('SwitchToSessionAsync', 'NavigateToSessionAsync', 'CancelSessionOperations',
    'IsRootSession', 'RebuildSessionList', 'InsertSessionItemFirst', 'SelectSessionItem',
    'IsCurrentBindingFields', 'IsCurrentBinding', 'BindingLost',
    'CreateOperationToken', 'TryStartRead', 'ProcessNavigationTargetAsync', 'LocateSessionAsync',
    'DescribeNavigationReadFailure', 'ApplyNavigationResult', 'OnPageUnloaded', 'PausePage', 'InvalidateForSourceChange', 'DisposeOwnClient')
$methods = @($names | ForEach-Object { Extract-Method $page $_ })
$catalog = [IO.File]::ReadAllText("$repo/src/FluentCode/Pages/OpenCodePage.SessionPagination.cs")
$methods += Extract-Method $catalog 'ApplySessionCatalogRead'
$builtinPath = Join-Path $repo 'src/FluentCode/Pages/OpenCodePage.BuiltinActions.cs'
$methods += Extract-Method ([IO.File]::ReadAllText($builtinPath)) 'ResetAcceptedHistoryProjection'
$methods += Extract-Method $page 'OrderMessages'
$methods += Extract-Method $page 'IsScrollContextCurrent'
$sourceReady = [regex]::Match($page, '(?m)^    private bool SourceReady =>[^;]*;')
if (!$sourceReady.Success) { throw 'Missing production SourceReady property.' }
$methods += $sourceReady.Value
$header = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using FluentCode.Services.Notifications;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using TextBlock = FluentCode.Pages.ReturnHostTextBlock;
namespace FluentCode.Pages;
public sealed partial class OpenCodePage
{
'@
$extracted = Join-Path $output 'OpenCodePage.Extracted.cs'
($header + "`r`n" + ($methods -join "`r`n`r`n") + "`r`n}`r`n") | Set-Content -Encoding UTF8 $extracted

$production = @()
$production += "$repo/src/FluentCode/Services/OpenCode/OpenCodeCuaPresentation.cs"
@('OpenCodeRuntimeLog.cs', 'OpenCodeClient.cs', 'OpenCodeClient.Interactions.cs', 'OpenCodeClient.Agents.cs', 'OpenCodeClient.View.cs',
    'OpenCodeClient.Prompts.cs', 'OpenCodeClient.Attachments.cs', 'OpenCodeClient.Skills.cs',
    'OpenCodeDesktopBridge.cs', 'OpenCodeClient.PluginRpc.cs', 'OpenCodeModelFavoritesRpc.cs',
    'OpenCodeClient.SessionInfo.cs', 'OpenCodeClient.SessionControls.cs', 'OpenCodeDtos.SessionControls.cs', 'OpenCodeClient.ImageFiles.cs', 'OpenCodeImageFile.cs', 'OpenCodeAttachment.cs', 'OpenCodeDtos.Commands.cs', 'OpenCodeClientOptions.cs', 'OpenCodeSocketTransport.cs', 'OpenCodeAuthenticationMode.cs', 'OpenCodeConstants.cs',
    'OpenCodeJson.cs', 'OpenCodeExceptions.cs', 'OpenCodeInstructionNotice.cs', 'OpenCodeInstructionSource.cs', 'OpenCodeCodeModeCatalogNotice.cs', 'OpenCodeClient.Projects.cs', 'OpenCodeDtos.Projects.cs', 'OpenCodeToolImageResolver.cs', 'OpenCodeUserAttachments.cs', 'OpenCodeManualBackgroundIndex.cs', 'OpenCodeMachineNotice.cs', 'OpenCodeShellCompletion.cs', 'OpenCodeNoticeDismissals.cs', 'OpenCodeSessionAncestry.cs',
    'OpenCodeDtos.Agents.cs', 'OpenCodeDtos.Common.cs', 'OpenCodeDtos.Forms.cs', 'OpenCodeDtos.Inbox.cs',
    'OpenCodeDtos.Location.cs', 'OpenCodeDtos.Messages.cs', 'OpenCodeDtos.Permissions.cs', 'OpenCodeDtos.Sessions.cs', 'OpenCodeTodoReplay.cs', 'OpenCodeCapabilityStatus.cs', 'OpenCodeDtos.Capabilities.cs', 'OpenCodeSessionOpenLog.cs', 'OpenCodeMessageWindowConnection.cs', 'OpenCodeSessionLink.cs', 'OpenCodeClient.Events.cs', 'OpenCodeEventReducer.cs') | ForEach-Object {
    $production += Join-Path "$repo/src/FluentCode/Services/OpenCode" $_
}
@('OpenCodePageSource.cs', 'OpenCodeInteractionGate.cs', 'NotificationInteractions.cs', 'NotificationArgumentCodec.cs',
    'NotificationActivationInfo.cs', 'NotificationSource.cs', 'OpenCodeExecutionProjection.cs') | ForEach-Object {
    $production += Join-Path "$repo/src/FluentCode/Services/Notifications" $_
}
@('OpenCodePage.SessionReturn.cs', 'OpenCodePage.SubagentNavigation.cs',
    'OpenCodePage.ViewAcknowledgement.cs', 'OpenCodePage.ViewVisibility.cs', 'OpenCodePage.MarkdownImages.cs', 'OpenCodePage.MessageBinding.cs', 'OpenCodePage.MessagePagination.cs', 'OpenCodePage.SwitchPerformance.cs') | ForEach-Object {
    $production += Join-Path "$repo/src/FluentCode/Pages" $_
}
@('OpenCodeConversationView.cs', 'OpenCodeConversationWindow.cs', 'OpenCodeConversationViewCache.cs', 'OpenCodeTurnOutline.cs', 'OpenCodeTurnEndProjection.cs', 'OpenCodeErrorRecoveryProjection.cs', 'OpenCodeSubagentPresentation.cs', 'OpenCodeSubagentTaskTitles.cs', 'OpenCodeAgentIcons.cs',
    'OpenCodeAccessibilityText.cs',
    'OpenCodeBrowserToolPresentation.cs', 'OpenCodeToolRowPresentation.cs', 'OpenCodeLineDiff.cs', 'OpenCodeStepRunPresentation.cs', 'OpenCodeToolDetailBuiltinData.cs', 'OpenCodeDisplayText.cs', 'OpenCodeSessionToolData.cs', 'OpenCodeExecuteInnerCatalog.cs', 'OpenCodeContextStatusParser.cs',
    'OpenCodeSessionTracking.cs', 'OpenCodeNotificationIntegration.cs', 'OpenCodeChildChatReadSession.cs', 'OpenCodeMarkdownImageScope.cs', 'OpenCodeInteractionUi.cs', 'OpenCodeWorkingClock.cs',
    'OpenCodeShellTerminalText.cs', 'OpenCodeShellTerminalPreview.cs', 'OpenCodeMessageRollbackPolicy.cs', 'OpenCodeSessionLinkHost.cs',
    'OpenCodeTimestampFormatter.cs', 'OpenCodeTimestampView.cs') | ForEach-Object {
    $production += Join-Path "$repo/src/FluentCode/Pages/OpenCode" $_
}
$production += Join-Path "$repo/src/FluentCode/Services/NativeUi" 'NativeUiHostContracts.cs'
# The transcript reads a card click back for display with the real recogniser (pure: System.Text.Json only).
$production += Join-Path "$repo/src/FluentCode/Services/NativeUi" 'NativeUiCardSelection.cs'
@('NativeUiAssistantRequestedEventArgs.cs', 'NativeUiBrowserRequestedEventArgs.cs') | ForEach-Object {
    $production += Join-Path "$repo/src/FluentCode/Pages/OpenCode/NativeUi" $_
}
# Reuse only inert WinUI/presenter definitions; neither old test runner nor old scenarios are included.
$commonHost = Join-Path $PSScriptRoot 'ConversationView.TestHost.cs'
$commonHostInput = $commonHost
# Keep the inert-host shape check identical for LF and Windows CRLF checkouts.
$commonText = [IO.File]::ReadAllText($commonHostInput).Replace("`r`n", "`n")
$anchor = '    public class FrameworkElement : UIElement'
if ([regex]::Matches($commonText, [regex]::Escape($anchor)).Count -ne 1) { throw 'Missing/ambiguous inert FrameworkElement shape.' }
if (!$commonText.Contains('event Action<object, SizeChangedEventArgs>? SizeChanged')) { throw 'FrameworkElement size-change stimulus missing.' }
$commonHost = Join-Path $output 'ConversationView.NativeSurface.cs'
[IO.File]::WriteAllText($commonHost, $commonText)
$tests = @($commonHost, (Join-Path $PSScriptRoot 'OpenCodePage.TestHost.cs'), (Join-Path $PSScriptRoot 'ChildChat.TestHost.cs'), (Join-Path $PSScriptRoot 'Program.cs'), (Join-Path $PSScriptRoot 'SubagentCompletionNoticeTests.cs'), (Join-Path $PSScriptRoot 'PtyCompletionNoticeTests.cs'), (Join-Path $PSScriptRoot 'GroupFinalizeTests.cs'), (Join-Path $PSScriptRoot 'TranscriptMenuTests.cs'), (Join-Path $PSScriptRoot 'PopupRowTests.cs'))
$tests += Join-Path $PSScriptRoot 'StreamingApplyTests.cs'
$tests += Join-Path $PSScriptRoot 'ConversationPerformanceTests.cs'
$tests += Join-Path $PSScriptRoot 'ConversationPoolContracts.cs'
$tests += Join-Path $PSScriptRoot 'SubagentUpdateTests.cs'
$tests += Join-Path $PSScriptRoot 'ImageCompletionNoticeTests.cs'
$tests += Join-Path $PSScriptRoot 'SwitchPerformanceTests.cs'
$tests += Join-Path $PSScriptRoot 'TurnEndProjectionTests.cs'
$tests += Join-Path $PSScriptRoot 'ManualBackgroundNoticeTests.cs'
$tests += Join-Path $PSScriptRoot 'MachineNoticeTests.cs'
$tests += Join-Path $PSScriptRoot 'MachineNoticeRowTests.cs'
$tests += Join-Path $PSScriptRoot 'CodeModeCatalogNoticeTests.cs'
$tests += Join-Path $PSScriptRoot 'InformationalNoticeTests.cs'
$tests += Join-Path $PSScriptRoot 'CardSelectionBubbleTests.cs'
# Link verbatim bubble metadata methods; clipping/layout remain the existing inert boundary.
$bubbleSource = [IO.File]::ReadAllText("$repo/src/FluentCode/Pages/OpenCode/OpenCodeUserBubbleView.cs")
$bubbleMembers = @()
foreach ($name in @('SetAccessibilityContext', 'ApplyToggleText')) {
    $matches = [regex]::Matches($bubbleSource, ('(?ms)^    (?:internal|private) [^\r\n]*\b' + $name + '\([^\r\n]*\)\r?\n    \{.*?^    \}'))
    if ($matches.Count -ne 1) { throw "Missing/ambiguous production bubble metadata member: $name" }
    $bubbleMembers += $matches[0].Value
}
$bubbleExtracted = Join-Path $output 'BubbleAccessibility.Extracted.cs'
"using Microsoft.UI.Xaml.Automation;using Microsoft.UI.Xaml.Controls;namespace FluentCode.Pages.OpenCode;internal sealed partial class OpenCodeUserBubbleView {`n" + ($bubbleMembers -join "`n") + "`n}" | Set-Content -Encoding UTF8 $bubbleExtracted
$tests += $bubbleExtracted
$tests += Join-Path $PSScriptRoot 'AccessibilityTests.cs'
$assembly = Join-Path $output 'OpenCodeSessionReturnTests.dll'
$arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
$references = @(Get-ChildItem (Join-Path $pack.FullName 'ref/net11.0/*.dll'))
$arguments += $references | ForEach-Object { '/reference:"' + $_.FullName + '"' }
$arguments += ($production + $tests + @($extracted)) | ForEach-Object { '"' + $_ + '"' }
$responseFile = Join-Path $output 'compile.rsp'
$arguments | Set-Content -Encoding UTF8 $responseFile
$compiler = Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll'
New-Item -ItemType File -Path (Join-Path $output 'compile.log') -Force | Out-Null
& $dotnet exec $compiler "@$responseFile" 2>&1 | Tee-Object -FilePath (Join-Path $output 'compile.log')
if ($LASTEXITCODE -ne 0) { throw "Headless compilation failed: $LASTEXITCODE" }
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 (Join-Path $output 'OpenCodeSessionReturnTests.runtimeconfig.json')
Write-Output "Headless compilation passed (SDK $($sdk.Name); $($methods.Count) extracted members; warnings treated as errors)."
& $dotnet $assembly $repo 2>&1 | Tee-Object -FilePath (Join-Path $output 'test.log')
if ($LASTEXITCODE -ne 0) { throw "Headless tests failed: $LASTEXITCODE" }
