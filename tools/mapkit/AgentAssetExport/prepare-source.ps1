param([Parameter(Mandatory=$true)][string]$SourceRoot,[switch]$Restore,[switch]$SecurityFixes)
$ErrorActionPreference='Stop'
$pin='7afcbb323c9fd9445d5452856b18b1d732d2dccd'
$repo=(Resolve-Path -LiteralPath $SourceRoot).Path
function GitValue([string]$Path,[string[]]$GitArgs) {
 $value=& git -c core.longpaths=true -C $Path @GitArgs
 if($LASTEXITCODE -ne 0){throw "Git verification failed at $Path"}
 return ($value -join "`n").Trim()
}
if((GitValue $repo @('rev-parse','HEAD')) -ne $pin){throw 'CUE4Parse checkout does not match the pinned commit'}
if((GitValue $repo @('remote','get-url','origin')).TrimEnd('/') -ne 'https://github.com/FabianFG/CUE4Parse.git'){throw 'Unexpected CUE4Parse origin'}
if($SecurityFixes){
 & (Join-Path $PSScriptRoot 'apply-source-security.ps1') -SourceRoot $repo | Out-Null
 $changes=GitValue $repo @('diff','--name-only','HEAD','--')
 if($changes -ne 'Directory.Packages.props'){throw 'Unexpected tracked changes beyond verified security override'}
}else{
 if(GitValue $repo @('status','--porcelain','--untracked-files=no','--ignore-submodules=all')){throw 'Tracked source modifications detected; use explicit -SecurityFixes for the reviewed patch'}
}
$acl=Join-Path $repo 'CUE4Parse-Natives\ACL\external\acl'
$rtm=Join-Path $acl 'external\rtm'
foreach($item in @(@($acl,'414689d5cff4286a7898487a46dc5e48005d38da','https://github.com/nfrechette/acl.git'),@($rtm,'d7982f2b2524feeb322f424b29cf43df30b5d5b7','https://github.com/nfrechette/rtm.git'))) {
 if((GitValue $item[0] @('rev-parse','HEAD')) -ne $item[1]){throw "Submodule pin mismatch: $($item[0])"}
 if(GitValue $item[0] @('status','--porcelain','--untracked-files=no','--ignore-submodules=all')){throw "Tracked submodule source modifications detected"}
 if((GitValue $item[0] @('remote','get-url','origin')).TrimEnd('/') -ne $item[2]){throw "Unexpected submodule origin: $($item[0])"}
}
$resources=@(Get-ChildItem -LiteralPath (Join-Path $repo 'CUE4Parse-Conversion\Resources') -File | Where-Object Extension -eq '.dll' | ForEach-Object { [ordered]@{File=$_.Name;Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })
$record=[ordered]@{Schema='mapkit-source-preflight/1';Commit=$pin;SourceVerified=$true;NativeResources=$resources;RestoreCompleted=$false;FullRuntimeVerified=$false;Blockers=@('Embedded upstream native DLL source/license qualification','Managed OodleSharp is default; format coverage unverified, native downloads forbidden','No installed-asset runtime validation yet')}
$artifactRoot=Join-Path (Split-Path -Parent $repo) 'verification'
New-Item -ItemType Directory -Force $artifactRoot | Out-Null
if($Restore) {
 # Restore only. No native build or conversion executable is launched.
 $env:DOTNET_PROCESSOR_COUNT='1';$env:DOTNET_GCHeapHardLimit='0x20000000';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
 $env:NUGET_PACKAGES=Join-Path $artifactRoot 'packages'
 $env:TEMP=Join-Path $artifactRoot 'tmp';$env:TMP=$env:TEMP
 New-Item -ItemType Directory -Force $env:TEMP | Out-Null
 $lockDirectory=if($SecurityFixes){'source-locks-security'}else{'source-locks'}
 foreach($name in @('CUE4Parse','CUE4Parse-Conversion')) {
  $saved=Join-Path $PSScriptRoot "$lockDirectory/$name.packages.lock.json"
  $target=Join-Path $repo "$name/packages.lock.json"
  if(Test-Path $saved){
   if((Test-Path $target) -and ((Get-FileHash $saved).Hash -ne (Get-FileHash $target).Hash)){throw "Existing lock differs from checked-in lock: $name"}
   if(!(Test-Path $target)){Copy-Item -LiteralPath $saved -Destination $target}
  }
 }
 $project=Join-Path $repo 'CUE4Parse-Conversion\CUE4Parse-Conversion.csproj'
 $arguments=@('restore',$project,'--use-lock-file','--source','https://api.nuget.org/v3/index.json','--disable-parallel','-p:CUE4PARSE_SKIP_NATIVE=true')
 if($SecurityFixes -and !(Test-Path (Join-Path $PSScriptRoot 'source-locks-security'))){$arguments+='--force-evaluate'}
 elseif((Test-Path (Join-Path $repo 'CUE4Parse\packages.lock.json')) -and (Test-Path (Join-Path $repo 'CUE4Parse-Conversion\packages.lock.json'))){$arguments+='--locked-mode'}
 $env:MVM_TASK5=$artifactRoot;$env:MVM_MEMORY_LIMIT_BYTES='805306368';$env:MVM_AVAILABLE_RAM_FLOOR='1073741824'
 # Separate PowerShell keeps run-locked's exit from ending this preflight.
 $quote={param($s) "'"+$s.Replace("'","''")+"'"}
 $runner=Join-Path (Split-Path -Parent $PSScriptRoot) 'run-locked.ps1'
 $dotnet=(Get-Command dotnet -ErrorAction Stop).Source
 $command='& '+(& $quote $runner)+' -Exe '+(& $quote $dotnet)+' -TimeoutMinutes 10 -Arguments @('+(($arguments|ForEach-Object{& $quote $_}) -join ',')+')'
 & powershell -NoProfile -Command $command
 if($LASTEXITCODE -ne 0){throw "Guarded restore failed: $LASTEXITCODE"}
 $record.RestoreCompleted=$true
 $record.SecurityFixes=[bool]$SecurityFixes
 $record.LockFiles=@(foreach($projectName in @('CUE4Parse','CUE4Parse-Conversion')) { $lock=Join-Path $repo "$projectName\packages.lock.json"; if(!(Test-Path $lock)){throw "Restore lock missing: $projectName"}; Copy-Item -LiteralPath $lock -Destination (Join-Path $artifactRoot "$projectName.packages.lock.json"); [ordered]@{Project=$projectName;Sha256=(Get-FileHash $lock -Algorithm SHA256).Hash.ToLowerInvariant()} })
}
$record|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $artifactRoot 'source-preflight.json')
$record|ConvertTo-Json -Depth 6


