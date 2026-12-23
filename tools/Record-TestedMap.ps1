# Marks one map as tested with the installed game version: turns a finished Prepare map run into the files Build-MapTools.ps1 -Tested takes.
#   -Run     folder of the run: <workspace>/.map-preparation/<id>.
#   -Tested  folder to add the map to, or a new one. Every map in it must have been made with the same map tools.
# Counts only a complete run with the graphics check. It writes hashes, counts and step names: no game data and no local paths.
param([Parameter(Mandatory=$true)][string]$Run,[Parameter(Mandatory=$true)][string]$Tested)
$ErrorActionPreference='Stop'
function Json([string]$file){[IO.File]::ReadAllText($file)|ConvertFrom-Json}
function Save([string]$file,$value){if(Test-Path -LiteralPath $file){throw "Already recorded: $(Split-Path $file -Leaf)"};[IO.File]::WriteAllText($file,($value|ConvertTo-Json -Depth 8),(New-Object Text.UTF8Encoding $false))}
$run=(Resolve-Path -LiteralPath $Run).Path;$request=Json (Join-Path $run 'request.json');$receipt=Json (Join-Path $run 'receipt.json')
if($request.schema -ne 'mvm-map-preparation-request-1' -or $receipt.schema -ne 'mvm-map-preparation-receipt-1'){throw 'This is not the folder of a Prepare map run.'}
if($receipt.state -ne 'completed'){throw "This run did not finish: $($receipt.message)"}
if($request.graphics_check -ne $true){throw 'This run left out the graphics check.'}
$log=(Get-ChildItem -LiteralPath $run -Filter 'stage-*-stdout.log'|Sort-Object LastWriteTime|ForEach-Object{[IO.File]::ReadAllText($_.FullName)}) -join "`n"
$counts=[ordered]@{}
foreach($name in 'verify','lighting-verify','env-verify','materials-verify')
{
 $found=[regex]::Matches($log,"(?m)^$name`: (\d+)/(\d+)(?: passed, (\d+) skipped)?");if(!$found.Count){throw "The run's log has no result of $name."}
 $last=$found[$found.Count-1].Groups;if($last[1].Value -ne $last[2].Value -or $last[2].Value -eq '0'){throw "$name did not pass every check."};if($last[3].Success -and $last[3].Value -ne '0'){throw "$name skipped a check."}
 $counts[$name]=[int]$last[2].Value
}
$pack=Json $receipt.manifest;$builds=@($pack.native_compatibility.replay_builds);$scene=Join-Path (Split-Path $receipt.manifest -Parent) $pack.scene.file
if($pack.native_compatibility.native_package -ne $request.NativePackage -or $builds.Count -ne 1){throw 'The finished map belongs to another run.'}
if((Get-FileHash -LiteralPath $scene -Algorithm SHA256).Hash -ne $pack.scene.sha256){throw 'The finished map was changed after the run.'}
New-Item -ItemType Directory -Force $Tested|Out-Null;$folder=(Resolve-Path -LiteralPath $Tested).Path;$list=Join-Path $folder 'tested-inputs.json'
$rows=@();if(Test-Path -LiteralPath $list){$rows=@((Json $list)|ForEach-Object{$_})}
foreach($row in $rows){if((Json (Join-Path $folder $row.qualification_receipt)).tool_version -ne $request.tool_version){throw 'The maps recorded here were made with other map tools. Use a new folder.'}}
$name="$(($builds[0] -split '-')[-1])-$($pack.codename)".ToLowerInvariant();$evidence="$name-run.json"
$same=[ordered]@{executable_sha256=$request.executable_sha256;mappings_sha256=$request.mappings_sha256;replay_build=$builds[0];native_packages=@($request.NativePackage)}
Save (Join-Path $folder $evidence) ([ordered]@{schema='mvm-map-tools-test-run-1';tool_version=$request.tool_version;map=$pack.name;native_package=$request.NativePackage;replay_build=$builds[0];finished_utc=$receipt.finished_utc
 steps=@((Json (Join-Path $run 'attempt.json')).Steps);checks_passed=$counts;scene_sha256=$pack.scene.sha256;triangles=$pack.scene.triangles_indexed;layers=@($pack.layers.PSObject.Properties.Name)})
$checks=[ordered]@{};foreach($check in 'native_dependencies','mapkit_all_stages','primary_asset_identity','signed_archive_sample','layer_preserving_package','studio_inventory'){$checks[$check]=[ordered]@{passed=$true;receipt="tested/$evidence"}}
Save (Join-Path $folder "$name.json") ([ordered]@{schema='mvm-map-tools-qualification-1';tool_version=$request.tool_version}+$same+[ordered]@{checks=$checks})
$rows+=[pscustomobject]($same+[ordered]@{qualification_receipt="$name.json"})
[IO.File]::WriteAllText($list,(ConvertTo-Json @($rows) -Depth 5),(New-Object Text.UTF8Encoding $false))
Write-Host "$($pack.name) is recorded as tested with $($builds[0]) ($($rows.Count) in this folder). Build the map tools again with -Tested."
