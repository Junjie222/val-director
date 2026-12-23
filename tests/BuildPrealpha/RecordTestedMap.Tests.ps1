# Runs tools/Record-TestedMap.ps1 on run folders made here from stand-in files. No game data.
param([string]$Work=(Join-Path ([IO.Path]::GetTempPath()) ('tested-map-check-'+[Guid]::NewGuid().ToString('N'))))
$ErrorActionPreference='Stop'
$script=(Resolve-Path (Join-Path $PSScriptRoot '../../tools/Record-TestedMap.ps1')).Path
function Write-Json([string]$file,$value){[IO.File]::WriteAllText($file,($value|ConvertTo-Json -Depth 8))}
$good="PROGRESS Exporting part 1 of 1`nverify: 12/12 checks passed; failed: []`nlighting-verify: 9/9 passed, 0 skipped -> C:\private\verification.json`nenv-verify: 5/5`nmaterials-verify: 10/10`n"
function Make([string]$name,[string]$map='Rook',[scriptblock]$change={})
{
 $run=Join-Path $Work $name;$pack=Join-Path $run 'published';New-Item -ItemType Directory $pack|Out-Null;[IO.File]::WriteAllText((Join-Path $pack 'scene.glb'),"scene of $name")
 $request=@{schema='mvm-map-preparation-request-1';NativePackage="/Game/Maps/$map/$map";InstallRoot='C:\private';tool_version='v1';executable_sha256='e'*64;mappings_sha256='d'*64;graphics_check=$true}
 $receipt=@{schema='mvm-map-preparation-receipt-1';state='completed';message='';manifest=(Join-Path $pack 'map-manifest.json');finished_utc='2026-12-22T00:00:00Z'}
 $manifest=@{codename=$map;name="$map (test)";scene=@{file='scene.glb';sha256=(Get-FileHash (Join-Path $pack 'scene.glb') -Algorithm SHA256).Hash.ToLowerInvariant();triangles_indexed=3};layers=@{sun=@{};volume=@{}};native_compatibility=@{native_package="/Game/Maps/$map/$map";replay_builds=@('++Ares-Core+release-13.10')}}
 $log=@{text=$good};& $change $request $receipt $manifest $log
 Write-Json (Join-Path $run 'request.json') $request;Write-Json (Join-Path $run 'receipt.json') $receipt;Write-Json $receipt.manifest $manifest;Write-Json (Join-Path $run 'attempt.json') @{Steps=@('One','Two')}
 # An earlier, stopped start of the same step.
 [IO.File]::WriteAllText((Join-Path $run 'stage-03-stdout.log'),"verify: 1/12 checks passed; failed: []`n");(Get-Item (Join-Path $run 'stage-03-stdout.log')).LastWriteTime=(Get-Date).AddHours(-1)
 [IO.File]::WriteAllText((Join-Path $run 'stage-03-run-2-stdout.log'),$log.text);return $run
}
$passed=0;$tested=Join-Path $Work 'tested'
& $script -Run (Make 'first') -Tested $tested 6>$null;& $script -Run (Make 'second' 'Jam') -Tested $tested 6>$null
$rows=@([IO.File]::ReadAllText((Join-Path $tested 'tested-inputs.json'))|ConvertFrom-Json|ForEach-Object{$_})
if($rows.Count -ne 2 -or $rows[0].native_packages[0] -ne '/Game/Maps/Rook/Rook' -or $rows[1].qualification_receipt -ne '13.10-jam.json' -or $rows[1].replay_build -ne '++Ares-Core+release-13.10'){throw 'The list of tested maps is wrong.'};$passed++
$proof=[IO.File]::ReadAllText((Join-Path $tested '13.10-rook.json'))|ConvertFrom-Json
if($proof.schema -ne 'mvm-map-tools-qualification-1' -or $proof.tool_version -ne 'v1' -or @($proof.checks.PSObject.Properties|Where-Object{$_.Value.passed -and $_.Value.receipt -eq 'tested/13.10-rook-run.json'}).Count -ne 6){throw 'The receipt is wrong.'};$passed++
$run=[IO.File]::ReadAllText((Join-Path $tested '13.10-rook-run.json'))|ConvertFrom-Json;if($run.checks_passed.verify -ne 12 -or $run.checks_passed.'materials-verify' -ne 10 -or $run.triangles -ne 3){throw 'The counts are wrong.'};$passed++
if(@(Get-ChildItem $tested|Select-String -SimpleMatch 'private').Count){throw 'A local path was written.'};$passed++
$cases=[ordered]@{
 'did not finish'={param($q,$r,$m,$l) $r.state='failed'}
 'left out the graphics check'={param($q,$r,$m,$l) $q.graphics_check=$false}
 'verify did not pass every check'={param($q,$r,$m,$l) $l.text=$good.Replace('12/12','11/12')}
 'lighting-verify skipped a check'={param($q,$r,$m,$l) $l.text=$good.Replace('0 skipped','1 skipped')}
 'has no result of env-verify'={param($q,$r,$m,$l) $l.text=$good.Replace('env-verify','other')}
 'belongs to another run'={param($q,$r,$m,$l) $m.native_compatibility.native_package='/Game/Maps/Jam/Jam'}
 'was changed after the run'={param($q,$r,$m,$l) $m.scene.sha256='0'*64}
 'made with other map tools'={param($q,$r,$m,$l) $q.tool_version='v2';$m.codename='Pitt'}
 'Already recorded'={param($q,$r,$m,$l)}
}
$n=0;foreach($case in $cases.GetEnumerator()){$n++;$message='';$folder=Make "bad-$n" 'Rook' $case.Value;try{& $script -Run $folder -Tested $tested 6>$null}catch{$message=$_.Exception.Message};if($message -notlike "*$($case.Key)*"){throw "Expected '$($case.Key)', got '$message'."};$passed++}
"Tested map record: $passed checks passed."
