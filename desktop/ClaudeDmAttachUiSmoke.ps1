
param([string]$AppDirectory=(Join-Path $PSScriptRoot 'artifacts/claude-dm-attach-preview'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Security
$root=Join-Path $env:TEMP ('cab-attach-ui-'+[guid]::NewGuid().ToString('N')); "EVIDENCE=$root"
$data=Join-Path $root data; $defaultWork=Join-Path $root 'default-project'; $trustedParent=Join-Path $root 'trusted-projects'; $work=Join-Path $trustedParent 'child'; $config=Join-Path $root claude
$trustedRoots=$defaultWork + [Environment]::NewLine + $trustedParent
$bucket=[regex]::Replace($work,'[^A-Za-z0-9]','-')
$sessions=Join-Path $config "projects/$bucket"; $registry=Join-Path $config sessions
New-Item -ItemType Directory -Path $data,$defaultWork,$work,$sessions,$registry -Force|Out-Null
$id=[guid]::NewGuid().ToString('D')
$file=Join-Path $sessions "$id.jsonl"
$manualId=[guid]::NewGuid().ToString('D')
$manualBucket=[regex]::Replace($defaultWork,'[^A-Za-z0-9]','-')
$manualSessions=Join-Path $config "projects/$manualBucket"
New-Item -ItemType Directory -Path $manualSessions -Force|Out-Null
(@{type='user';sessionId=$manualId;cwd=$defaultWork;entrypoint='cli';isSidechain=$false;message=@{content='CAB manual synthetic title to compare the shared picker'}}|ConvertTo-Json -Compress) |
 Set-Content -Encoding utf8NoBOM -LiteralPath (Join-Path $manualSessions "$manualId.jsonl")
@(
 (@{type='custom-title';sessionId=$id;customTitle='CAB private synthetic title'}|ConvertTo-Json -Compress)
 (@{type='user';sessionId=$id;cwd=$work;entrypoint='cli';isSidechain=$false;message=@{content='CAB private synthetic prior turn'}}|ConvertTo-Json -Compress)
) | Set-Content -Encoding utf8NoBOM -LiteralPath $file
function waitfor($f,$desc,[int]$sec=22){$limit=(Get-Date).AddSeconds($sec);do{$v=&$f;if($v){return $v};Start-Sleep -Milliseconds 170}while((Get-Date)-lt$limit);throw "Timed out: $desc"}
function json($name,$x){$x|ConvertTo-Json -Depth 8|Set-Content -Encoding utf8NoBOM -LiteralPath (Join-Path $data $name)}
$portFile=Join-Path $root port.txt
$fixture=Join-Path $PSScriptRoot fixtures/conversation-chat-server.cjs
$exe=Join-Path $AppDirectory ChatAgentBridge.Desktop.exe
$agent=Join-Path $PSScriptRoot ChatAgentBridge.TestAgent/bin/Debug/net10.0/ChatAgentBridge.TestAgent.exe
if(!(Test-Path $agent)){throw 'Build the offline test agent first.'}
$node=[Diagnostics.ProcessStartInfo]::new((Get-Command node.exe).Source)
$node.UseShellExecute=$true
$node.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
$node.ArgumentList.Add($fixture); $node.ArgumentList.Add($portFile)
$server=[Diagnostics.Process]::Start($node)
$p=$null
try {
 [void](waitfor {Test-Path $portFile} 'loopback server port' 10)
 $endpoint='http://127.0.0.1:'+(Get-Content $portFile -Raw).Trim()
 $protected='dpapi:'+ [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes('offline-ui-fixture'),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
 json settings.json @{SchemaVersion=1;WorkspaceRoot=$defaultWork;TrustedWorkspaceRoots=$trustedRoots;AgentProvider='claude';AgentMode='exec';AgentExecutable=$agent;AgentPermissionMode='read-only';AutoConnectProvider='none';ChatApprovalMode='auto';ChatResultMode='auto';RequireApproval=$false;MattermostServerUrl=$endpoint;MattermostChannelId='ui-channel';MattermostToken=$protected;MattermostAllowedUserIds='alice';MattermostAllowDirectMessages=$true}
 json onboarding.json @{SchemaVersion=3;Step=4;Status='completed'}
 json consent.json @{PolicyVersion='2026-10-20.2';AcceptedAtUtc=[DateTimeOffset]::UtcNow.ToString('O')}
 json language.json @{Language='en'}
 json appearance.json @{Theme='light'}
 json tips.json @{Seen=@('chat-connect')}
 json background.json @{CloseBehavior='AskEveryTime'}
 json portable-update.json @{SchemaVersion=1;AutomaticChecksEnabled=$false}
 json update-notice.json @{SchemaVersion=1;LastObservedVersion='1.2.0';DismissedVersion='1.2.0'}
 $s=[Diagnostics.ProcessStartInfo]::new($exe)
 $s.WorkingDirectory=$root
 $s.ArgumentList.Add('--data-dir');$s.ArgumentList.Add($data)
 $s.Environment['CAB_WINUI_DATA_DIR']=$data
 $s.Environment['CLAUDE_CONFIG_DIR']=$config
 $s.Environment['CAB_TEST_AGENT_VERSION']='Claude Code 1.2.3 (offline fixture)'
 $p=[Diagnostics.Process]::Start($s)
 $hw=waitfor {$p.Refresh();if($p.MainWindowHandle -ne [IntPtr]::Zero){$p.MainWindowHandle}} 'app window' 30
 function el($value,[bool]$byName=$false){
   $tree=[Windows.Automation.AutomationElement]::FromHandle($hw)
   $property=if($byName){[Windows.Automation.AutomationElement]::NameProperty}else{[Windows.Automation.AutomationElement]::AutomationIdProperty}
   $tree.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new($property,$value))
 }
 function go($name){$e=waitfor {$x=el $name;if($x -and $x.Current.IsEnabled){$x}} $name;$pat=$null;if($e.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pat)){$pat.Invoke()}else{$e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}}
 function send($msg,$channel='ui-dm',$author='alice',$post='attach-root',$thread='', [bool]$quiet=$false,$createdAt=$null){
  $payload=@{text=$msg;channel=$channel;user=$author;id=$post;thread=$thread;plain=$quiet}
  if($null -ne $createdAt){$payload.createAt=$createdAt}
  $body=ConvertTo-Json -Compress $payload
  Invoke-RestMethod "$endpoint/test/request" -ContentType application/json -Method Post -Body $body|Out-Null
 }
 function replies { (Invoke-RestMethod "$endpoint/test/results").replies }
 function shot($name){winapp ui screenshot -a $p.Id -w $hw.ToInt64() -o (Join-Path $root $name)|Out-Null}
 function assert($check,$message){if(!$check){throw $message}}
 function attach-badge { $chat=el NavChat; $chat -and $chat.Current.Name -like '*Claude Code connection request pending*' }
 function not-run { assert (!(Test-Path (Join-Path $data 'history.json')) -or !(Select-String -Quiet -Path (Join-Path $data 'history.json') -Pattern '"startedAt"')) 'A request ran before local approval' }
 go NavWorkbench; go OpenLocalClaudeSession
 $manualCombo=waitfor {el LocalClaudeSessionList} 'manual session picker'
 $manualExpand=$manualCombo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
 $manualExpand.Expand()
 [void](waitfor {
   $tree=[Windows.Automation.AutomationElement]::FromHandle($hw)
   $tree.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
     Where-Object {$_.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem -and $_.Current.Name -like "CAB manual synthetic title to compare the shared picker.*$($manualId.Substring(0,8))*"} | Select-Object -First 1
 } 'manual session title and metadata')
 shot 'manual-claude-picker.png'
 $manualExpand.Collapse()
 $manualDialog=el LocalClaudePicker
 $closeId=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'CloseButton')
 $manualClose=$manualDialog.FindFirst([Windows.Automation.TreeScope]::Descendants,$closeId)
 $manualClose.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
 go NavChat;go ConnectMattermost
 [void](waitfor {(Invoke-RestMethod "$endpoint/test/results").connections -eq 1} 'connected')
 send 'attach' 'ui-channel' 'alice' 'not-dm'
 [void](waitfor {replies|Where-Object message -like '*one-to-one*'} 'channel denied')
 send 'attach' 'ui-group-dm' 'alice' 'group-not-allowed'
 send 'attach' 'ui-dm' 'bob' 'not-allowed'
 Start-Sleep -Milliseconds 500
 assert (!(el ClaudeAttachReviewButton) -or (el ClaudeAttachReviewButton).Current.IsOffscreen) 'Unauthorized user opened attach'
 not-run
 send 'attach' 'ui-dm' 'alice' 'stale-post' '' $false ([DateTimeOffset]::UtcNow.AddMinutes(-11).ToUnixTimeMilliseconds())
 [void](waitfor {replies|Where-Object message -like '*request is stale*'} 'expired remote post refused')
 send '@cc-agent-bot attach' 'ui-dm' 'alice' 'nested-post' 'old-root' $true
 [void](waitfor {replies|Where-Object message -like '*not as a thread reply*'} 'nested attach refused')
 go NavAbout
 send '@cc-agent-bot attach' 'ui-dm' 'alice' 'attach-root' '' $true
 [void](waitfor {replies|Where-Object message -like '*expires in 10 minutes*'} 'DM queued')
 [void](waitfor {attach-badge} 'Chat badge visible from another page')
 shot 'dm-attach-pending-badge.png'
 go NavChat
 $notice=waitfor {el ClaudeAttachNotice} 'attach request banner'
 $reviewButton=waitfor {el ClaudeAttachReviewButton} 'review action for spacing check'
 assert (($notice.Current.BoundingRectangle.Bottom - $reviewButton.Current.BoundingRectangle.Bottom) -ge 8) 'Attach actions have insufficient bottom space'
 shot 'dm-attach-notice.png'
 send 'do not run before approval' 'ui-dm' 'alice' 'hold' 'attach-root' $true
 [void](waitfor {replies|Where-Object message -like '*Nothing has run*'} 'pending chat gated')
 not-run
 go ClaudeAttachReviewButton
 $combo=waitfor {el ClaudeAttachSessionList} 'session picker'
 assert (!(el PrimaryButton).Current.IsEnabled) 'Choice and close confirmation must be explicit'
 $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
 $choice=waitfor {
   $tree=[Windows.Automation.AutomationElement]::FromHandle($hw)
   $tree.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
     Where-Object {$_.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem -and $_.Current.Name -like '*CAB private synthetic title*'}|Select-Object -First 1
 } 'synthetic session choice'
 shot 'dm-attach-picker.png'
 $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
 [void](waitfor { $folder=el ClaudeAttachSelectedFolder; if($folder -and $folder.Current.Name -like "*$work*"){$folder} } 'trusted child folder shown before confirmation')
 (waitfor {el ClaudeAttachClosed} "original CLI close acknowledgment").GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
 shot 'dm-attach-review.png'
 $liveRegistry=Join-Path $registry "$PID.json"
 @{pid=$PID;sessionId=$id}|ConvertTo-Json -Compress|Set-Content -Encoding utf8NoBOM -LiteralPath $liveRegistry
 go PrimaryButton
 [void](waitfor {el 'The request or session is unavailable. Check the current trusted working folder, close the original CLI, and try again.' $true} 'live CLI rejected')
 assert (@(replies|Where-Object message -like 'Connected. Reply*').Count -eq 0) 'A live CLI was attached'
 Remove-Item -LiteralPath $liveRegistry
 (waitfor {el ClaudeAttachClosed} 'close acknowledgment after rejection').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
 go PrimaryButton
 [void](waitfor {replies|Where-Object message -like 'Connected. Reply*'} 'attach confirmation')
 [void](waitfor {!(attach-badge)} 'badge clears on approval')
 not-run
 $store=Get-Content (Join-Path $data sessions.json) -Raw|ConvertFrom-Json
 assert (@($store.Bindings).Count -eq 1 -and $store.Bindings[0].SessionId -eq $id -and $store.Bindings[0].WorkspaceRoot -eq $work) 'Wrong saved binding or folder'
 send 'fixture-launch-contract' 'ui-dm' 'alice' 'after-attach' 'attach-root' $true
 [void](waitfor {replies|Where-Object message -like '*claude-e2e: resumed*'} 'same session resumed' 35)
 $contract=Get-Content (Join-Path $work launch-contract.json) -Raw|ConvertFrom-Json
 $resumeArg=[array]::IndexOf($contract.arguments,'--resume')
 $modeArg=[array]::IndexOf($contract.arguments,'--permission-mode')
 assert ($resumeArg -ge 0 -and $contract.arguments[$resumeArg+1] -eq $id -and $modeArg -ge 0 -and $contract.arguments[$modeArg+1] -eq 'plan') 'Wrong CLI session or permission mode'
 $items=replies
 assert (@($items|Where-Object {$_.message -like '*CAB private synthetic*' -or $_.message -like "*$work*" -or $_.message -like "*$id*"}).Count -eq 0) 'Private session metadata reached chat'
 assert (@($items|Where-Object {$_.message -like '*claude-e2e: resumed*' -and $_.root_id -eq 'attach-root' -and $_.channel_id -eq 'ui-dm'}).Count -eq 1) 'Result posted to incorrect conversation'
 send 'separate new DM message' 'ui-dm' 'alice' 'new-top-level' '' $true
 [void](waitfor {replies|Where-Object message -like '*claude-e2e: new*'} 'top-level DM starts a separate conversation' 35)
 $latest=Get-Content (Join-Path $data sessions.json) -Raw | ConvertFrom-Json
 assert (@($latest.Bindings|Where-Object {$_.Key.ThreadId -eq 'new-top-level' -and $_.SessionId -ne $id}).Count -eq 1) 'New top-level message reused the imported session'
 send '@cc-agent-bot attach' 'ui-dm' 'alice' 'dismiss-attach' '' $true
 [void](waitfor {attach-badge} 'badge for another request')
 go ClaudeAttachDismissButton
 [void](waitfor {!(attach-badge)} 'badge clears on dismissal')
 send '@cc-agent-bot attach' 'ui-dm' 'alice' 'expire-attach' '' $true ([DateTimeOffset]::UtcNow.AddMinutes(-10).AddSeconds(8).ToUnixTimeMilliseconds())
 [void](waitfor {attach-badge} 'badge for soon-to-expire request' 5)
 [void](waitfor {!(attach-badge)} 'badge clears on expiry' 15)
 send '@cc-agent-bot attach' 'ui-dm' 'alice' 'settings-change-attach' '' $true
 [void](waitfor {attach-badge} 'pending attach before settings change')
 $savedSettings=Get-Content (Join-Path $data 'settings.json') -Raw | ConvertFrom-Json
 $savedSettings.TrustedWorkspaceRoots=$trustedRoots + [Environment]::NewLine + (Join-Path $work 'additional-test-root')
 json settings.json $savedSettings
 go ClaudeAttachReviewButton
 [void](waitfor { $hint=el ClaudeAttachReviewError; if($hint -and !$hint.Current.IsOffscreen -and $hint.Current.Name -like '*Settings or permissions changed*'){$hint} } 'inline settings-changed reason')
 assert (!(el ClaudeAttachSessionList)) 'Changing trusted roots allowed an old request to open'
 go ClaudeAttachDismissButton
 [void](waitfor {!(attach-badge)} 'invalidated request dismissed')
 $savedSettings.TrustedWorkspaceRoots=$trustedRoots
 json settings.json $savedSettings
 send '@cc-agent-bot attach' 'ui-dm' 'alice' 'window-close-attach' '' $true
 [void](waitfor {attach-badge} 'pending attach before window close')
 go ClaudeAttachReviewButton
 [void](waitfor {el ClaudeAttachSessionList} 'review dialog before window close')
 assert ($p.CloseMainWindow()) 'Could not send title-bar close to test CAB'
 [void](waitfor {el WindowCloseConfirmation} 'window close confirmation after review was dismissed')
 assert (!(el ClaudeAttachSessionList)) 'Session review is still open on the same window'
 assert (attach-badge) 'Closing the selector unexpectedly accepted or rejected the request'
 'PASS: trusted child session visible, exact folder and session resumed, default unchanged, pending badge, inline settings-change reason, title-bar close, authorization and private metadata retained.'
}
catch { if($hw) { shot 'failure.png' }; throw }
finally {
 if($p -and !$p.HasExited -and $p.Path -eq $exe){[void]$p.CloseMainWindow();[void]$p.WaitForExit(3500)}
 if($p -and !$p.HasExited -and $p.Path -eq $exe){Stop-Process -InputObject $p}
 if($server -and !$server.HasExited){Stop-Process -InputObject $server}
}
