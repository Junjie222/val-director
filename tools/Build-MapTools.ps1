# Puts the map tools a release needs into one folder: <app>/map-tools. Copies files that are already built; it builds, downloads and installs nothing.
#   -OutputDirectory  new folder. Copy it next to Valorant-Director.exe as "map-tools".
#   -Exporters        output folder of tools/Build-Exporters.ps1 -Animation (the guns and body animations need the animation decoder).
#   -Python           unpacked "Windows embeddable package (64-bit)" of CPython 3.12 from python.org, with its LICENSE.txt.
#   -Tested           folder with tested-inputs.json and the receipts it names (optional). Without it every game version is marked "not tested".
#   -SelfContained    adds a private .NET 10 runtime from -DotNet. Without it the tools use the .NET 10 Desktop Runtime the Studio needs anyway.
# The folder holds program files and licences only: no game files, no mappings, no replay.
param([Parameter(Mandatory=$true)][string]$OutputDirectory,[Parameter(Mandatory=$true)][string]$Exporters,[Parameter(Mandatory=$true)][string]$Python,[string]$Tested,[switch]$SelfContained,[string]$DotNet="$env:ProgramFiles\dotnet")
$ErrorActionPreference='Stop'
$tools=$PSScriptRoot;$repo=Split-Path $tools -Parent;$out=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $out){throw 'The output folder must be new.'}
function Sha([string]$file){(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()}
function Json([string]$file){[IO.File]::ReadAllText($file)|ConvertFrom-Json}
$exports=(Resolve-Path -LiteralPath $Exporters).Path;$runtime=(Resolve-Path -LiteralPath $Python).Path
$built=Json (Join-Path $exports 'exporters.json');if($built.schema -ne 'director-exporters-build-1'){throw 'This is not an output folder of Build-Exporters.ps1.'}
$copies=New-Object System.Collections.Generic.List[object];$expected=@{}
function Add-File([string]$source,[string]$target,[string]$sha){$copies.Add([pscustomobject]@{source=$source;target=$target});if($sha){$expected[$target]=$sha}}

# Exporters and their libraries, exactly as the exporter build recorded them.
$libraries=Join-Path $exports 'dependencies';$record=Join-Path $libraries 'dependencies.json'
if((Sha $record) -ne $built.dependencies.sha256){throw 'The library folder is not the one the exporters were built with.'}
Add-File $record 'dependencies/dependencies.json' $built.dependencies.sha256
if(!(Json $record).animation_decoder){throw 'The exporters were built without the animation decoder. Run Build-Exporters.ps1 again with -Animation.'}
$programs='AgentAssetExport','CharacterAssetExport','AnimationAssetExport','EffectAssetExport','SoundAssetExport','MapCensus','MapBuiltData','MapEnv','SceneCheck','TexTool','AtlasCheck','Mappings'
foreach($file in (Json $record).files){Add-File (Join-Path $libraries $file.path) "dependencies/$($file.path)" $file.sha256}
foreach($name in $programs)
{
 $program=$built.exporters|Where-Object{$_.name -eq $name};if(!$program){throw "The exporter build has no $name."}
 # A tool built from other source than this checkout would not match its scripts and licences.
 foreach($source in $program.sources){$file=Join-Path $repo $source.path;if(!(Test-Path -LiteralPath $file) -or (Sha $file) -ne $source.sha256){throw "$name was built from other source: $($source.path). Run Build-Exporters.ps1 again."}}
 foreach($file in $program.files){Add-File (Join-Path $exports "exporters/$name/$($file.path)") "tools/$name/$($file.path)" $file.sha256}
}
Add-File (Join-Path $tools 'mappings/LICENSE.txt') 'tools/Mappings/LICENSE.txt'

# Scripts. The kits and replaykit stay side by side, and the three version scripts stay together: they import each other by place.
Get-ChildItem -LiteralPath (Join-Path $tools 'mapkit') -File|Where-Object{($_.Extension -eq '.py' -and $_.Name -notlike 'test_*') -or $_.Name -in 'run-locked.ps1','resize_png.ps1'}|ForEach-Object{Add-File $_.FullName "scripts/mapkit/$($_.Name)"}
foreach($kit in @('agentkit','animkit','povkit','spikekit','vfxkit','audiokit')+@('skinkit'|Where-Object{Test-Path (Join-Path $tools $_)})){Get-ChildItem -LiteralPath (Join-Path $tools $kit) -File -Filter *.py|Where-Object{$_.Name -notlike 'test_*'}|ForEach-Object{Add-File $_.FullName "scripts/$kit/$($_.Name)"}}
Add-File (Join-Path $tools 'replaykit/make_map_pack.py') 'scripts/replaykit/make_map_pack.py'
foreach($name in 'installed_native_build_scan.py','native_archive_sample.py','map_compatibility_evidence.py'){Add-File (Join-Path $tools $name) "scripts/$name"}

# Python: the official package as it is, locked to its own library.
$parts=@(Get-ChildItem -LiteralPath $runtime -Force);$names=@($parts|ForEach-Object{$_.Name})
foreach($name in 'python.exe','python312.dll','python312.zip','python312._pth','LICENSE.txt'){if($names -notcontains $name){throw "The Python folder has no $name. Unpack the CPython 3.12 embeddable package for 64-bit Windows."}}
if($parts|Where-Object{$_.PSIsContainer -or $_.Extension -notin '.exe','.dll','.pyd','.zip','._pth','.txt','.cat'}){throw 'The Python folder must hold the embeddable package only.'}
if(Get-Content -LiteralPath (Join-Path $runtime 'python312._pth')|Where-Object{$_.Trim() -and !$_.Trim().StartsWith('#') -and $_.Trim() -notin 'python312.zip','.'}){throw 'The Python folder has added search paths.'}
$parts|ForEach-Object{Add-File $_.FullName "python/$($_.Name)"}

if($SelfContained)
{
 $version=Get-ChildItem -LiteralPath (Join-Path $DotNet 'shared/Microsoft.WindowsDesktop.App') -Directory|Where-Object{$_.Name -match '^10\.0\.\d+$' -and (Test-Path (Join-Path $DotNet "shared/Microsoft.NETCore.App/$($_.Name)")) -and (Test-Path (Join-Path $DotNet "host/fxr/$($_.Name)"))}|Sort-Object{[version]$_.Name}|Select-Object -Last 1|ForEach-Object{$_.Name}
 if(!$version){throw 'No complete .NET 10 Desktop Runtime was found in -DotNet.'}
 foreach($part in "host/fxr/$version","shared/Microsoft.NETCore.App/$version","shared/Microsoft.WindowsDesktop.App/$version"){$from=(Resolve-Path -LiteralPath (Join-Path $DotNet $part)).Path;Get-ChildItem -LiteralPath $from -Recurse -File|ForEach-Object{Add-File $_.FullName "dotnet/$part/$($_.FullName.Substring($from.Length+1).Replace('\','/'))"}}
 foreach($name in 'LICENSE.txt','ThirdPartyNotices.txt'){Add-File (Join-Path $DotNet $name) "dotnet/$name"}
}
Add-File (Join-Path $repo 'LICENSE') 'LICENSE';Add-File (Join-Path $repo 'THIRD_PARTY_NOTICES.md') 'THIRD_PARTY_NOTICES.md'

$staging="$out.partial";if(Test-Path -LiteralPath $staging){throw "Remove the unfinished folder first: $staging"}
function Copy-Pinned([string]$source,[string]$target)
{
 if($target -match '\.(vrf|glb|gltf|pak|ucas|utoc|wem|wav|usmap|pem|pfx|pdb)$'){throw "This file does not belong in the tools: $target"}
 $path=Join-Path $staging $target;New-Item -ItemType Directory -Force (Split-Path $path -Parent)|Out-Null
 Copy-Item -LiteralPath $source -Destination $path;$sha=Sha $path;if($expected[$target] -and $expected[$target] -ne $sha){throw "This file changed after it was built: $target"}
 return [ordered]@{path=$target;sha256=$sha;bytes=(Get-Item -LiteralPath $path).Length}
}
$roles=[ordered]@{mappings='tools/Mappings/Mappings.exe';mapkit='scripts/mapkit/mapkit.py';package_map='scripts/mapkit/package_generated_map.py';build_scan='scripts/installed_native_build_scan.py';archive_sample='scripts/native_archive_sample.py';compatibility='scripts/map_compatibility_evidence.py'
  export='tools/AgentAssetExport/AgentAssetExport.exe';guard='scripts/mapkit/run-locked.ps1';census='tools/MapCensus/MapCensus.exe';builtdata='tools/MapBuiltData/MapBuiltData.exe';environment='tools/MapEnv/MapEnv.exe';scene_check='tools/SceneCheck/SceneCheck.exe';texture='tools/TexTool/TexTool.exe';atlas_check='tools/AtlasCheck/AtlasCheck.exe'
  characters='scripts/agentkit/prepare_characters.py';character_export='tools/CharacterAssetExport/CharacterAssetExport.exe';animation_export='tools/AnimationAssetExport/AnimationAssetExport.exe';effect_export='tools/EffectAssetExport/EffectAssetExport.exe';sound_export='tools/SoundAssetExport/SoundAssetExport.exe'}
# Abilities, skins and sounds: named only when this checkout has them. The Studio switches the ones that are not named off.
foreach($extra in @('effects','vfxkit/prepare_effects.py'),@('cosmetics','skinkit/prepare_cosmetics.py'),@('sounds','audiokit/prepare_sounds.py')){if(Test-Path -LiteralPath (Join-Path $tools $extra[1])){$roles[$extra[0]]="scripts/$($extra[1])"}}
$files=@($copies|Sort-Object target|ForEach-Object{Copy-Pinned $_.source $_.target})
# The version names the tool files (exporters, dependencies and scripts). Bundled runtimes and test receipts are pinned in files but left out of toolVersion so receipts remain valid across runtime patch updates and self-contained/framework-dependent builds.
$hash=[Security.Cryptography.SHA256]::Create();$text=($files|Where-Object{$_.path -notlike 'dotnet/*' -and $_.path -notlike 'python/*'}|ForEach-Object{"$($_.sha256) $($_.path)`n"}) -join ''
$toolVersion=-join($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))|ForEach-Object{$_.ToString('x2')})
$rows=@()
if($Tested)
{
 $folder=(Resolve-Path -LiteralPath $Tested).Path;$rows=@((Json (Join-Path $folder 'tested-inputs.json')))
 foreach($row in $rows)
 {
  $receipt=Json (Join-Path $folder $row.qualification_receipt);if($receipt.tool_version -ne $toolVersion){throw "$($row.qualification_receipt) was made with other tools (this folder is version $toolVersion)."}
  $row.qualification_receipt="tested/$($row.qualification_receipt)"
 }
 Get-ChildItem -LiteralPath $folder -Recurse -File|Where-Object{$_.Name -ne 'tested-inputs.json'}|ForEach-Object{$files+=Copy-Pinned $_.FullName "tested/$($_.FullName.Substring($folder.Length+1).Replace('\','/'))"}
}
$manifest=[ordered]@{schema='mvm-map-preparation-tools-1';version=$toolVersion;python='python/python.exe'
 tools=$roles
 dependency_root='dependencies';renderer_root='tools/AtlasCheck';self_contained=[bool]$SelfContained;supported_inputs=$rows;files=$files}
[IO.File]::WriteAllText((Join-Path $staging 'preparation-tools.json'),($manifest|ConvertTo-Json -Depth 8),(New-Object Text.UTF8Encoding $false))
if($SelfContained)
{
 # Every tool must start on the runtime in this folder, not on one that happens to be installed here.
 $trace="$staging.trace";$env:COREHOST_TRACE='1';$env:COREHOST_TRACEFILE=$trace
 try
 {
  foreach($name in $programs)
  {
   if(Test-Path -LiteralPath $trace){Remove-Item -LiteralPath $trace}
   $null=Start-Process -FilePath (Join-Path $staging "tools/$name/$name.exe") -WindowStyle Hidden -Wait -PassThru
   if(![IO.File]::ReadAllText($trace).Contains('Resolved fxr ['+(Join-Path $staging 'dotnet').Replace('/','\'))){throw "$name does not use the runtime in this folder."}
  }
 }
 finally{Remove-Item Env:COREHOST_TRACE,Env:COREHOST_TRACEFILE;if(Test-Path -LiteralPath $trace){Remove-Item -LiteralPath $trace}}
}
Move-Item -LiteralPath $staging -Destination $out
$size=($files|ForEach-Object{$_.bytes}|Measure-Object -Sum).Sum
Write-Host "Map tools version $toolVersion`: $($files.Count) files, $([math]::Round($size/1MB,1)) MB in $out"
