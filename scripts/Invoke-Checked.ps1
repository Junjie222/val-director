param(
 [Parameter(Mandatory=$true)][ValidateSet('DesktopBuild','TestBuild','TimingBuild','MediaBuild','Bone','Timing','Media')][string]$Mode,
 [Parameter(Mandatory=$true)][ValidatePattern('^[a-z0-9-]+$')][string]$Attempt,
 [string]$NuGetConfig,
 [switch]$NoRestore
)
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$root=Split-Path -Parent $PSScriptRoot
$record=Join-Path $root ('.local/records/'+$Attempt)
if(Test-Path -LiteralPath $record){throw 'Attempt already exists; inspect before retrying'}
New-Item -ItemType Directory -Path $record,(Join-Path $root '.local/tmp'),(Join-Path $root '.local/dotnet-home') -Force|Out-Null
$limits=@{Seconds=20;Working=256MB;Private=512MB;Managed=128MB;Output=16MB;Logs=2MB;Start=800MB;Floor=400MB}
$isBuild=$Mode.EndsWith('Build')
if($isBuild){$limits.Seconds=60;$limits.Working=350MB}
if($Mode -eq 'DesktopBuild'){$limits.Seconds=240;$limits.Working=1536MB;$limits.Private=2048MB;$limits.Managed=1024MB;$limits.Output=64MB}
if($Mode -eq 'Media'){$limits.Seconds=180}
$child=$null;$mutex=$null;$held=$false;$started=$false;$reason=$null;$exitCode=98;$peakWorking=0L;$peakPrivate=0L;$initial=0L;$minimum=[long]::MaxValue
$watch=[Diagnostics.Stopwatch]::StartNew()
try{
 $mutex=[Threading.Mutex]::new($false,'Global\MVM-Dolly-Pass-GPU');try{$held=$mutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$held=$true};if(-not $held){$reason='shared_slot_busy';throw 'Offline validation slot occupied'}
 if(-not('BindMetadataGuard.Child' -as [type])){Add-Type -LiteralPath (Join-Path $PSScriptRoot 'OwnedNativeJob.cs')}
 $initial=[BindMetadataGuard.Child]::Available();$minimum=$initial;if($initial -lt $limits.Start){$reason='host_start_floor';throw 'Host available memory below800MiB'}
 $env:TEMP=Join-Path $root '.local/tmp';$env:TMP=$env:TEMP;$env:DOTNET_CLI_HOME=Join-Path $root '.local/dotnet-home'
 $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false';$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:DOTNET_GCHeapHardLimit='0x'+([long]$limits.Managed).ToString('x');$env:DOTNET_PROCESSOR_COUNT='1'
 foreach($name in @(Get-ChildItem Env:MVM_*|Select-Object -ExpandProperty Name)){if($name -ne 'MVM_R3_BASELINE'){Remove-Item -LiteralPath ('Env:'+$name)}}
 $assembly=Join-Path $root 'src/ValorantMvm/bin/Release/net10.0-windows/VALORANT-MVM-Dolly-Trial.dll'
 $project=switch($Mode){'DesktopBuild'{'src/ValorantMvm/ValorantMvm.csproj'} 'TestBuild'{'tests/BoneIntegration/BoneIntegration.csproj'} 'TimingBuild'{'tests/Timing/Timing.csproj'} 'MediaBuild'{'tests/MediaChecks/MediaChecks.csproj'} default{$null}}
 if($isBuild){$argsList=[string[]]@('build',(Join-Path $root $project),'-c','Release','--disable-build-servers','-m:1','--ignore-failed-sources','-v:quiet');if($NoRestore){$argsList+='--no-restore'};if($NuGetConfig){$argsList+=[string[]]@('--configfile',(Resolve-Path -LiteralPath $NuGetConfig).Path)};$outputRoot=Split-Path -Parent (Join-Path $root $project)}
 else{
  $sha=(Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash.ToLowerInvariant()
  $argsList=switch($Mode){
   'Bone'{[string[]]@((Join-Path $root 'tests/BoneIntegration/bin/Release/net10.0-windows/BoneIntegration.dll'),'cpu',$assembly,$sha,(Join-Path $record 'tests.json'))}
   'Timing'{[string[]]@((Join-Path $root 'tests/Timing/bin/Release/net10.0-windows/Timing.dll'),$assembly,(Join-Path $record 'results'))}
   'Media'{[string[]]@((Join-Path $root 'tests/MediaChecks/bin/Release/net10.0-windows/MediaChecks.dll'),$assembly,(Join-Path $record 'results'))}
  };$outputRoot=$record
 }
 $exe=(Get-Command dotnet -CommandType Application).Source
 $child=[BindMetadataGuard.Child]::Start($exe,[string[]]$argsList,$root,(Join-Path $record 'stdout.log'),(Join-Path $record 'stderr.log'),$limits.Private,$limits.Logs);$started=$true
 while($true){
  $s=$child.Read();$peakWorking=[Math]::Max($peakWorking,$s.Working);$peakPrivate=[Math]::Max($peakPrivate,$s.Private);$available=[BindMetadataGuard.Child]::Available();$minimum=[Math]::Min($minimum,$available)
  $bytes=0L;$folders=if($isBuild){@((Join-Path $outputRoot 'bin'),(Join-Path $outputRoot 'obj'))}else{@($record)}
  foreach($folder in $folders){if(Test-Path -LiteralPath $folder){foreach($f in Get-ChildItem -LiteralPath $folder -File -Recurse){$bytes+=$f.Length}}}
  if($watch.Elapsed.TotalSeconds -gt $limits.Seconds){$reason='wall_deadline'}elseif($s.Working -gt $limits.Working){$reason='owned_working_cap'}elseif($s.Private -gt $limits.Private){$reason='owned_private_cap'}elseif($available -lt $limits.Floor){$reason='host_running_floor'}elseif($bytes -gt $limits.Output){$reason='output_cap'}elseif($child.LogExceeded -or $child.LogFailed){$reason='log_cap'}
  if($reason){$child.Stop();break};if($child.HasExited){break};Start-Sleep -Milliseconds 100
 }
 if(-not $child.FinishLogs()){$reason='log_drain';$child.Stop()}
 $exitCode=if($reason){97}else{$child.ExitCode}
 if($Mode -eq 'Bone' -and $exitCode -eq 0){$data=Get-Content -LiteralPath (Join-Path $record 'tests.json') -Raw|ConvertFrom-Json;if($data.status -ne 'passed' -or $data.normal_app_opened -or $data.window_visible){$reason='invalid_test_receipt';$exitCode=6}}
}catch{if(-not $reason){$reason=$_.Exception.Message};$exitCode=if($started){97}else{98}}
finally{
 if($child){$child.Dispose()};if($held){$mutex.ReleaseMutex()};if($mutex){$mutex.Dispose()};$watch.Stop()
 @{Mode=$Mode;Started=$started;ExitCode=$exitCode;Reason=$reason;Seconds=$watch.Elapsed.TotalSeconds;PeakWorkingBytes=$peakWorking;PeakPrivateBytes=$peakPrivate;InitialAvailableBytes=$initial;MinimumAvailableBytes=$minimum;Limits=$limits;NormalAppOpened=$false;GpuContextRequested=$false;ActualSceneRendered=$false}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $record 'resource.json')
}
foreach($name in @('stdout.log','stderr.log')){if(Test-Path -LiteralPath (Join-Path $record $name)){Get-Content -LiteralPath (Join-Path $record $name) -Tail 8}}
Get-Content -LiteralPath (Join-Path $record 'resource.json')
exit $exitCode
