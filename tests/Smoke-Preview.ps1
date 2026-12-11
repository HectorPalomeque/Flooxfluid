
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ReleaseFolder,[switch]$SkipRotation)
$ErrorActionPreference='Stop'
$release=(Resolve-Path -LiteralPath $ReleaseFolder).ProviderPath
$stage=Join-Path $env:TEMP ('FlooxfluidSmoke-'+[Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $stage)
$payload=Join-Path $stage 'app'
Copy-Item -LiteralPath $release -Destination $payload -Recurse
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing.Common
$probe=@'
<script>
(() => {
 const tick=setInterval(async()=>{
  if(!window.__flooxfluidWindowsReady)return;
  clearInterval(tick);
  const ready=await window.__flooxfluidWindowsReady;
  const panel=document.querySelector('#controls-panel');
  const ui=panel?.closest('.flux-ui')||document.querySelector('.flux-ui, #controls');
  const c=document.querySelector('#canvas');
  chrome.webview.postMessage('[SMOKE] '+JSON.stringify({ready,sliders:panel?.querySelectorAll('input[type=range]').length,hidden:ui&&getComputedStyle(ui).display==='none',line:window.__flooxfluidFluxSettings?.lineLength,width:c?.width,height:c?.height,cursor:getComputedStyle(c).cursor,title:document.title,renderer:typeof window.__flooxfluidFluxNativeAnimate}));
 },100);
})();
</script>
'@
$index=Join-Path $payload 'dist\index.html'
[IO.File]::WriteAllText($index,[IO.File]::ReadAllText($index).Replace('</body>',$probe+'</body>'))
function Test-Preview($name,$mode,[int]$count,[bool]$hide,[bool]$rotation){
 $profile=Join-Path $stage $name
 [void](New-Item -ItemType Directory -Path $profile)
 @{colorMode=$mode;transitionColorCount=$count;hideMousePointer=$hide;diagnosticLogging=$true;advanced=@{lineLength=540};showNowPlaying=$false;randomOrder=$false;changeMinutes=0.5;transitionSeconds=2}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath "$profile\settings.json"
 $form=[Windows.Forms.Form]::new()
 $form.ShowInTaskbar=$false;$form.StartPosition='Manual';$form.Location=[Drawing.Point]::new(-28000,-28000);$form.ClientSize=[Drawing.Size]::new(420,260);$form.Show()
 $proc=$null
 try{
  [Windows.Forms.Application]::DoEvents()
  $psi=[Diagnostics.ProcessStartInfo]::new("$payload\Flooxfluid.scr","/p $($form.Handle.ToInt64()) --diagnostic")
  $psi.UseShellExecute=$false;$psi.Environment['FLOOXFLUID_DATA_DIR']=$profile
  $proc=[Diagnostics.Process]::Start($psi)
  $sw=[Diagnostics.Stopwatch]::StartNew();$timeout=if($rotation){60}else{25};$row=$null;$log=''
  do{
   [Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 120
   if(Test-Path "$profile\Logs\latest.log"){
    $log=Get-Content -LiteralPath "$profile\Logs\latest.log" -Raw
    $m=[regex]::Match($log,'\[SMOKE\] (\{[^\r\n]+\})')
    if($m.Success){$row=$m.Groups[1].Value|ConvertFrom-Json}
   }
   $ok=$row -and $log.Contains('NavigationCompleted success=True')
   if($mode -eq 'Transitions Palette'){
    $ok=$ok -and $log.Contains('Transitions Palette initial palette =')
    if($rotation){$ok=$ok -and $log.Contains('Transitions Palette: configured palette applied = plasma.png')}
   }
  }until($ok -or $sw.Elapsed.TotalSeconds -gt $timeout -or $proc.HasExited)
  if(!$ok){
   $failure=$log -split '\r?\n'|Where-Object {$_ -match '\[ERROR\]|\[VIEWPORT-FAIL\]|\[UNHANDLED-PROMISE\]|startup failed'}|Select-Object -First 1
   throw "Preview failed for $name ($([int]$sw.Elapsed.TotalSeconds) seconds). $failure"
  }
  $cursor=if($hide){'none'}else{'auto'}
  if($row.ready -ne 'ready' -or $row.title -ne 'Flooxfluid' -or $row.sliders -ne 19 -or !$row.hidden -or $row.line -ne 540 -or $row.width -lt 400 -or $row.height -lt 240 -or $row.cursor -ne $cursor -or $row.renderer -ne 'function' -or $log.Contains('GET /colors/transitions/')){throw "Unexpected preview for $($name): $($row|ConvertTo-Json -Compress)"}
  "PASS $name (19 hidden controls, line=$($row.line), cursor CSS=$($row.cursor); rotated=$rotation)"
 }finally{
  $form.Close();$form.Dispose()
  if($proc -and !$proc.WaitForExit(1800)){$proc.Kill();$null=$proc.WaitForExit(2000)}
  if($proc){$proc.Dispose()}
 }
}
try{
 foreach($mode in 'Original','Plasma','Poolside','Gumdrop','Silver','Freedom','Dynamic Album Art'){Test-Preview ($mode -replace ' ','') $mode 6 ($mode -eq 'Gumdrop') $false}
 Test-Preview Transitions6 'Transitions Palette' 6 $false $false
 Test-Preview Transitions9 'Transitions Palette' 9 $false (!$SkipRotation)
}finally{
 $resolved=(Resolve-Path -LiteralPath $stage).ProviderPath
 if($resolved -eq $stage -and (Split-Path -LiteralPath $resolved) -eq (Resolve-Path -LiteralPath $env:TEMP).ProviderPath){
  Remove-Item -LiteralPath $resolved -Force -Recurse -ErrorAction Continue
 }
}
