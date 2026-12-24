# Builds the asset reader libraries from pinned source and every exporter in tools/ against them, into one new folder:
#   <OutputDirectory>/dependencies   the libraries (this is the folder the exporters call the bundle, MVM_BUNDLE), with licenses/
#   <OutputDirectory>/exporters/...  one folder per tool
#   <OutputDirectory>/exporters.json what was built from what, with hashes
# Needs the .NET 10 SDK and git. -Source and -PackageSource accept local folders (separate several package sources with ';'), so the build also works offline.
# -Animation also compiles the native animation decoder (needs the Visual Studio C++ tools); only animkit and agentkit animation jobs use it.
param(
 [Parameter(Mandatory=$true)][string]$OutputDirectory,
 [string]$Source='https://github.com/FabianFG/CUE4Parse.git',
 [string[]]$PackageSource=@('https://api.nuget.org/v3/index.json'),
 [string]$Dependencies,
 [string[]]$Only,
 [switch]$Animation,
 [switch]$KeepWork
)
$ErrorActionPreference='Stop'
$pin='7afcbb323c9fd9445d5452856b18b1d732d2dccd';$aclPin='414689d5cff4286a7898487a46dc5e48005d38da';$rtmPin='d7982f2b2524feeb322f424b29cf43df30b5d5b7'
$all='mapkit/AgentAssetExport','mapkit/MapCensus','mapkit/MapBuiltData','mapkit/MapEnv','mapkit/SceneCheck','mapkit/TexTool','mapkit/AtlasCheck','agentkit/CharacterAssetExport','animkit/AnimationAssetExport','vfxkit/EffectAssetExport','audiokit/SoundAssetExport','mappings/Mappings'
$Only=@($Only|ForEach-Object{$_ -split ','}|Where-Object{$_});$unknown=@($Only|Where-Object{$_ -notin @($all|Split-Path -Leaf)});if($unknown.Count){throw "Unknown tool: $($unknown -join ', ')"}
$tools=$PSScriptRoot;$repo=Split-Path $tools -Parent;$recipe=Join-Path $tools 'dependencies'
$out=[IO.Path]::GetFullPath($OutputDirectory);if(Test-Path -LiteralPath $out){throw 'The output folder must be new.'}
$work=Join-Path $out 'work';$bundle=Join-Path $out 'dependencies'
New-Item -ItemType Directory -Force $work,(Join-Path $work 'tmp')|Out-Null
$env:TEMP=Join-Path $work 'tmp';$env:TMP=$env:TEMP;$env:NUGET_PACKAGES=Join-Path $work 'packages';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:DOTNET_NOLOGO='1';$env:CUE4PARSE_SKIP_NATIVE='true'
$sources=@($PackageSource|ForEach-Object{$_ -split ';'}|Where-Object{$_}|ForEach-Object{'--source';if(Test-Path -LiteralPath $_){(Resolve-Path -LiteralPath $_).Path}else{$_}})
function Sha([string]$Path){(Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()}
function Run([string]$What,[string]$File,[string[]]$Arguments)
{
 $log=Join-Path $work (($What -replace '[^A-Za-z0-9]+','-')+'.log');Write-Host $What
 $previous=$ErrorActionPreference;$ErrorActionPreference='Continue';& $File @Arguments *> $log;$code=$LASTEXITCODE;$ErrorActionPreference=$previous
 if($code -ne 0){Get-Content $log -Tail 25|Write-Host;throw "$What failed ($code). Log: $log"}
}
function Checkout([string]$What,[string]$From,[string]$To,[string]$Commit)
{
 Run "Get $What source" 'git' @('-c','core.longpaths=true','clone','--no-checkout','-c','core.longpaths=true','-c','core.autocrlf=false','-c','core.eol=lf',$From,$To)
 Run "Check out $What" 'git' @('-C',$To,'checkout','--detach',$Commit)
 if((& git -C $To rev-parse HEAD) -ne $Commit){throw "$What is not at the pinned commit."}
}
function Sources([string]$Root){@(@(Get-ChildItem -LiteralPath $Root -Recurse -File|Where-Object{$_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.Extension -in '.cs','.csproj','.config','.bin'}|Sort-Object FullName)+@(Get-ChildItem -LiteralPath (Join-Path $tools 'mapkit') -File -Filter *.cs)|ForEach-Object{[ordered]@{path=$_.FullName.Substring($repo.Length+1).Replace('\','/');sha256=Sha $_.FullName}})}
$receipt=[ordered]@{schema='director-exporters-build-1';sdk=(& dotnet --version);dependencies=$null;exporters=@()}

if($Dependencies)
{
 # A folder this script made before; its own list is checked, then the folder is copied as it is.
 $given=(Resolve-Path -LiteralPath $Dependencies).Path;$record=Get-Content -LiteralPath (Join-Path $given 'dependencies.json') -Raw|ConvertFrom-Json
 if($record.schema -ne 'director-dependencies-1'){throw 'This is not a dependency folder made by this script.'}
 foreach($file in $record.files){if((Sha (Join-Path $given $file.path)) -ne $file.sha256){throw "Changed dependency file: $($file.path)"}}
 Copy-Item -LiteralPath $given -Destination $bundle -Recurse
}
else
{
 $checkout=Join-Path $work 'CUE4Parse';Checkout 'CUE4Parse' $Source $checkout $pin
 $patch=Join-Path $recipe 'cue4parse-valorant.patch';Run 'Apply the VALORANT build patch' 'git' @('-C',$checkout,'apply','--whitespace=nowarn',$patch)
 # The source holds archive keys of other games. No key belongs in a release, and these tools read VALORANT only.
 $blanked=0
 foreach($file in Get-ChildItem -LiteralPath (Join-Path $checkout 'CUE4Parse'),(Join-Path $checkout 'CUE4Parse-Conversion') -Recurse -File -Filter *.cs)
 {
  $text=[IO.File]::ReadAllText($file.FullName);$keys=[regex]::Matches($text,'new FAesKey\("0x[0-9A-Fa-f]{64}"\)').Count
  if($keys){[IO.File]::WriteAllText($file.FullName,[regex]::Replace($text,'new FAesKey\("0x[0-9A-Fa-f]{64}"\)','new FAesKey(new byte[32])'));$blanked+=$keys}
 }
 if($blanked -ne 4){throw "Expected 4 archive keys of other games in the pinned source, found $blanked."}
 foreach($name in 'CUE4Parse','CUE4Parse-Conversion'){Copy-Item -LiteralPath (Join-Path $recipe "$name.packages.lock.json") -Destination (Join-Path $checkout "$name/packages.lock.json")}
 $project=Join-Path $checkout 'CUE4Parse-Conversion/CUE4Parse-Conversion.csproj'
 Run 'Restore locked packages' 'dotnet' (@('restore',$project,'--locked-mode','-p:RestorePackagesWithLockFile=true','--disable-build-servers')+$sources)
 Run 'Build the asset reader libraries' 'dotnet' @('build',$project,'-c','Release','--no-restore','--disable-build-servers','-m:1','-p:UseSharedCompilation=false','-p:CopyLocalLockFileAssemblies=true','-p:DebugType=None','-p:DebugSymbols=false','-v:minimal')
 $built=Join-Path $checkout 'CUE4Parse-Conversion/bin/Release/net10.0'
 New-Item -ItemType Directory $bundle|Out-Null
 Get-ChildItem -LiteralPath $built -File -Filter *.dll|Copy-Item -Destination $bundle
 # The only native library the map and look exporters load: PNG encoding.
 Copy-Item -LiteralPath (Join-Path $built 'runtimes/win-x64/native/libSkiaSharp.dll') -Destination $bundle
 $licenses=Join-Path $bundle 'licenses';New-Item -ItemType Directory (Join-Path $licenses 'CUE4Parse')|Out-Null
 foreach($name in 'LICENSE','NOTICE'){Copy-Item -LiteralPath (Join-Path $checkout $name) -Destination (Join-Path $licenses 'CUE4Parse')}
 Copy-Item -LiteralPath $patch -Destination (Join-Path $licenses 'CUE4Parse/CHANGES.patch')
 $components=New-Object System.Collections.Generic.List[object]
 $components.Add([ordered]@{name='CUE4Parse, CUE4Parse-Conversion';version=$pin;licence='Apache-2.0';copyright='Copyright (c) 2026 FabianFG';project='https://github.com/FabianFG/CUE4Parse';changes='CHANGES.patch in licenses/CUE4Parse; archive keys of other games replaced with zeros'})
 $lock=Get-Content -LiteralPath (Join-Path $recipe 'CUE4Parse-Conversion.packages.lock.json') -Raw|ConvertFrom-Json
 # Packages whose package file names only a licence address.
 $known=@{'K4os.Compression.LZ4'='MIT';'K4os.Compression.LZ4.Streams'='MIT';'K4os.Hash.xxHash'='MIT';'VGAudio'='MIT'};$holders=@{'OodleSharp'='Copyright (c) 2026 NotOfficer';'OggVorbisEncoder'='Steve Lillis';'Serilog.Sinks.Console'='Copyright (c) Serilog Contributors';'Fmod5Sharp'='Copyright (c) 2021 Sam Byass'}
 foreach($package in ($lock.dependencies.'net10.0'.PSObject.Properties|Where-Object{$_.Value.type -ne 'Project'}|Sort-Object Name))
 {
  $id=$package.Name.ToLowerInvariant();$folder=Join-Path $env:NUGET_PACKAGES "$id/$($package.Value.resolved)";if(!(Test-Path $folder)){continue}
  $assemblies=@(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter *.dll|ForEach-Object{$_.Name}|Sort-Object -Unique|Where-Object{Test-Path (Join-Path $bundle $_)});if(!$assemblies.Count){continue}
  [xml]$spec=[IO.File]::ReadAllText((Join-Path $folder "$id.nuspec"));$meta=$spec.package.metadata
  $licence=if($meta.license.type -eq 'expression'){$meta.license.'#text'}elseif($meta.license.type -eq 'file'){"see licenses/$id"}else{$known[$package.Name]};if(!$licence){throw "No known licence for $($package.Name)."}
  $texts=@(Get-ChildItem -LiteralPath $folder -File|Where-Object{$_.Name -match '^(LICEN[CS]E|NOTICE|THIRD-?PARTY)'})
  if($texts.Count){New-Item -ItemType Directory (Join-Path $licenses $id)|Out-Null;$texts|Copy-Item -Destination (Join-Path $licenses $id)}
  $copyright=if($meta.copyright){[string]$meta.copyright}elseif($holders[$package.Name]){$holders[$package.Name]}else{[string]$meta.authors}
  $components.Add([ordered]@{name=$package.Name;version=$package.Value.resolved;licence=$licence;copyright=$copyright;project=[string]$meta.projectUrl;nuget_content_hash=$package.Value.contentHash;files=$assemblies})
 }
 if($Animation)
 {
  $native=Join-Path $checkout 'CUE4Parse-Natives';$acl=Join-Path $native 'ACL/external/acl';$local=Test-Path -LiteralPath $Source
  $aclSource=if($local){Join-Path (Resolve-Path -LiteralPath $Source).Path 'CUE4Parse-Natives/ACL/external/acl'}else{'https://github.com/nfrechette/acl.git'};$rtmSource=if($local){Join-Path $aclSource 'external/rtm'}else{'https://github.com/nfrechette/rtm.git'}
  if(Test-Path $acl){Remove-Item -LiteralPath $acl -Recurse -Force};Checkout 'ACL' $aclSource $acl $aclPin
  $rtm=Join-Path $acl 'external/rtm';if(Test-Path $rtm){Remove-Item -LiteralPath $rtm -Recurse -Force};Checkout 'RTM' $rtmSource $rtm $rtmPin
  $studio=& (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
  if(!$studio){throw 'The animation decoder needs the Visual Studio C++ tools.'}
  # Two source files, so no CMake. /MT keeps the C++ runtime inside the DLL: nobody has to install one to use it.
  $script=Join-Path $native 'build-decoder.cmd'
  [IO.File]::WriteAllLines($script,@('@echo off','cd /d "%~dp0" || exit /b 1','set TEMP=.','set TMP=.',"call `"$studio\VC\Auxiliary\Build\vcvars64.bat`" || exit /b 1",'cl /nologo /LD /O2 /MT /EHsc /std:c++14 /DNDEBUG /DWITH_ACL /DWIN_EXPORT /I ACL\external\acl\includes /I ACL\external\acl\external\rtm\includes /I common ACL\ACL.cpp Features.cpp /Fe:CUE4Parse-Natives.dll /link /Brepro || exit /b 1'),(New-Object Text.UTF8Encoding $false))
  Push-Location -LiteralPath $native;try{Run 'Build the animation decoder' $env:ComSpec @('/d','/c','.\build-decoder.cmd')}finally{Pop-Location} # by name, and TEMP=. inside: cmd misreads paths with brackets
  Copy-Item -LiteralPath (Join-Path $native 'CUE4Parse-Natives.dll') -Destination $bundle
  foreach($pair in @(@('ACL',$acl,$aclPin,'https://github.com/nfrechette/acl'),@('RTM',$rtm,$rtmPin,'https://github.com/nfrechette/rtm'))){New-Item -ItemType Directory (Join-Path $licenses $pair[0])|Out-Null;Copy-Item -LiteralPath (Join-Path $pair[1] 'LICENSE') -Destination (Join-Path $licenses $pair[0]);$components.Add([ordered]@{name=$pair[0];version=$pair[2];licence='MIT';copyright='Copyright (c) Nicholas Frechette and contributors';project=$pair[3];files=@('CUE4Parse-Natives.dll')})}
 }
 $lines=@('Asset reader libraries used by the exporters. The licence texts are in the folders beside this file;','CUE4Parse/NOTICE holds the MIT, Apache 2.0 and BSD 2-Clause texts for the packages listed without a folder of their own.','')+@($components|ForEach-Object{"$($_.name) $($_.version)`r`n  $($_.licence). $($_.copyright)`r`n  $($_.project)"})
 [IO.File]::WriteAllLines((Join-Path $licenses 'README.txt'),$lines,(New-Object Text.UTF8Encoding $false))
 $files=@(Get-ChildItem -LiteralPath $bundle -Recurse -File|Sort-Object FullName|ForEach-Object{[ordered]@{path=$_.FullName.Substring($bundle.Length+1).Replace('\','/');bytes=$_.Length;sha256=Sha $_.FullName}})
 $record=[ordered]@{schema='director-dependencies-1';cue4parse_commit=$pin;patch_sha256=Sha $patch;lock_sha256=@(foreach($name in 'CUE4Parse','CUE4Parse-Conversion'){Sha (Join-Path $recipe "$name.packages.lock.json")});animation_decoder=[bool]$Animation;components=$components;files=$files}
 [IO.File]::WriteAllText((Join-Path $bundle 'dependencies.json'),($record|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding $false))
}
$receipt.dependencies=[ordered]@{path='dependencies';sha256=Sha (Join-Path $bundle 'dependencies.json')}

# The programs look for a runtime in ../../dotnet first (Build-MapTools.ps1 -SelfContained puts one there), then for the installed one.
# Only publish writes that into the program, and it reads the list of places from the environment: on the command line the ';' would end the value.
$env:AppHostDotNetSearch='AppRelative;Global';$env:AppHostRelativeDotNet='../../dotnet'
# No commit name in a program: unchanged source gives the same file, so a map run stopped before an update keeps what the program exported.
$common=@('-c','Release','--disable-build-servers','-m:1','--nologo','-v:minimal','-p:UseSharedCompilation=false','-p:DebugType=None','-p:DebugSymbols=false','-p:IncludeSourceRevisionInInformationalVersion=false',"-p:MvmBundle=$bundle")+$sources
foreach($project in $all)
{
 $name=Split-Path $project -Leaf;if($Only.Count -and $Only -notcontains $name){continue}
 $folder=Join-Path $tools $(if($name -eq 'Mappings'){'mappings'}else{$project});$target=Join-Path $out "exporters/$name"
 Run "Build $name" 'dotnet' (@('publish',(Join-Path $folder "$name.csproj"),'-o',$target)+$common)
 # Only the Windows x64 native files are used.
 $runtimes=Join-Path $target 'runtimes';if(Test-Path $runtimes){Get-ChildItem -LiteralPath $runtimes -Directory|Where-Object{$_.Name -ne 'win-x64'}|Remove-Item -Recurse -Force}
 $receipt.exporters+=[ordered]@{name=$name;sources=@(Sources $folder);files=@(Get-ChildItem -LiteralPath $target -Recurse -File|Sort-Object FullName|ForEach-Object{[ordered]@{path=$_.FullName.Substring($target.Length+1).Replace('\','/');bytes=$_.Length;sha256=Sha $_.FullName}})}
}
[IO.File]::WriteAllText((Join-Path $out 'exporters.json'),($receipt|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding $false))
if(!$KeepWork){Remove-Item -LiteralPath $work -Recurse -Force}
Write-Host "Built $($receipt.exporters.Count) tools in $out"
