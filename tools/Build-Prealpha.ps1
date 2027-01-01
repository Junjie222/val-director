# Build a review candidate from the current source. This does not install or publish it.
# By default the candidate is framework-dependent: it runs on Microsoft's .NET 10 Desktop Runtime (x64), which the bundled
# 'Start Valorant Director.cmd' offers to install when it is missing, and it carries no Microsoft runtime binaries.
# -SelfContained bundles the runtime instead; the decoder receipt must then be a self-contained build too.
# -MapTools adds the folder made by tools/Build-MapTools.ps1 as map-tools. Without it Prepare map says it has no tools.
# -Runtime copies a private .NET 10 Desktop Runtime out of an installed dotnet folder into map-tools/dotnet. The app, the replay
# decoder and the map tools all start on that one copy, so the PC needs no .NET of its own. tools/Build-Release.ps1 uses this.
param(
 [Parameter(Mandatory=$true)][string]$OutputDirectory,
 [Parameter(Mandatory=$true)][string]$PreparationBundle,
 [Parameter(Mandatory=$true)][string]$DecoderBuildReceipt,
 [string]$MapTools,
 [switch]$ValidateOnly,
 [switch]$SelfContained,
 [string]$Runtime
)
$ErrorActionPreference='Stop'
if($Runtime -and $SelfContained){throw 'Use -Runtime or -SelfContained, not both.'}
$source=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output=[IO.Path]::GetFullPath($OutputDirectory)
$bundle=(Resolve-Path -LiteralPath $PreparationBundle).Path
if(-not $output.StartsWith($source+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Output must be inside this checkout (use .local/prealpha/<new-name>).'}
if(Test-Path -LiteralPath $output){throw 'Output must be new; existing builds are never replaced.'}
if($output.StartsWith($bundle+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Output and preparation input must be separate.'}
$manifestPath=Join-Path $bundle 'preparation-tools.json'
$manifest=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if($manifest.schema -ne 'mvm-replay-preparation-tools-1'){throw 'Invalid preparation manifest.'}
function Inside-Bundle([string]$relative){
 if([IO.Path]::IsPathRooted($relative)){throw 'Preparation paths must be relative for a portable package.'}
 $path=[IO.Path]::GetFullPath((Join-Path $bundle $relative))
 if(-not $path.StartsWith($bundle+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Preparation path escaped bundle.'}
 return $path
}
foreach($pin in @($manifest.python,$manifest.worker,$manifest.decoder)+@($manifest.files)){
 $path=Inside-Bundle $pin.path
 if(-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $pin.sha256){throw ('Preparation pin mismatch: '+$pin.path)}
}
foreach($pin in @($manifest.files)){
 if($pin.path -match '^[^/\\]+\.py$'){
  $script=Join-Path $PSScriptRoot ('replaykit/'+$pin.path)
  if(-not (Test-Path -LiteralPath $script -PathType Leaf) -or (Get-FileHash -LiteralPath $script -Algorithm SHA256).Hash -ne $pin.sha256){throw ('Preparation bundle does not match current source: '+$pin.path)}
 }
}
$all=@(Get-ChildItem -LiteralPath $bundle -Recurse -Force)
$pinned=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($pin in @($manifest.files)){[void]$pinned.Add([IO.Path]::GetFullPath((Inside-Bundle $pin.path)))}
foreach($file in $all | Where-Object { -not $_.PSIsContainer }){if($file.FullName -ne $manifestPath -and -not $pinned.Contains($file.FullName)){throw ('Unpinned preparation dependency: '+$file.Name)}}
if($all | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }){throw 'Preparation bundle cannot contain links.'}
$prohibited=@('.vrf','.glb','.gltf','.pak','.ucas','.utoc','.wem','.wav','.pem','.pfx')
if($all | Where-Object { -not $_.PSIsContainer -and $_.Extension.ToLowerInvariant() -in $prohibited }){throw 'Preparation bundle contains data that cannot be shipped as tool code.'}
if(-not ($all | Where-Object { -not $_.PSIsContainer -and $_.Name -match '^(LICENSE|NOTICE|COPYING)' })){throw 'Preparation licenses are missing.'}
# Prevent silently shipping an older decoder beside newer source (the 13.09 regression).
$receipt=Get-Content -LiteralPath $DecoderBuildReceipt -Raw | ConvertFrom-Json
if($receipt.schema -ne 'director-decoder-build-receipt-1' -or $receipt.build_errors -ne 0 -or [bool]$receipt.self_contained -ne [bool]$SelfContained -or $receipt.runtime_identifier -ne 'win-x64'){throw 'Decoder build receipt is invalid.'}
$decoderSource=Join-Path $PSScriptRoot 'replay-decoder'
$decoderRuntime=Split-Path -Parent (Inside-Bundle $manifest.decoder.path)
function Assert-ReceiptFiles($root,$pins,$label){
 if(-not $pins -or $pins.Count -eq 0){throw ($label+' receipt is empty.')}
 $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
 foreach($pin in $pins){
  if([string]::IsNullOrWhiteSpace($pin.path) -or [IO.Path]::IsPathRooted($pin.path)){throw ($label+' invalid receipt path.')}
  $file=[IO.Path]::GetFullPath((Join-Path $root $pin.path))
  if(-not $file.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or -not $seen.Add($file)){throw ($label+' escaped or duplicate receipt path.')}
  if(-not (Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $pin.sha256){throw ($label+' does not match receipt: '+$pin.path)}
 }
}
Assert-ReceiptFiles $decoderSource @($receipt.source_files) 'Decoder source'
Assert-ReceiptFiles $decoderRuntime @($receipt.published_files) 'Decoder runtime'
$mapManifest=$null
if($MapTools){
 $mapRoot=(Resolve-Path -LiteralPath $MapTools).Path;$mapManifestPath=Join-Path $mapRoot 'preparation-tools.json';$mapManifest=Get-Content -LiteralPath $mapManifestPath -Raw|ConvertFrom-Json
 if($mapManifest.schema -ne 'mvm-map-preparation-tools-1'){throw 'Invalid map tools manifest.'}
 if([bool]$mapManifest.self_contained -ne [bool]($SelfContained -or $Runtime)){throw 'The map tools and this build must both carry the runtime, or neither.'}
 Assert-ReceiptFiles $mapRoot @($mapManifest.files) 'Map tools'
 $mapFiles=@(Get-ChildItem -LiteralPath $mapRoot -Recurse -Force);if($mapFiles|Where-Object{$_.Attributes -band [IO.FileAttributes]::ReparsePoint}){throw 'Map tools cannot contain links.'}
 if(@($mapFiles|Where-Object{-not $_.PSIsContainer}).Count -ne @($mapManifest.files).Count+1){throw 'Map tools contain a file that is not in their list.'}
 if($mapFiles|Where-Object{-not $_.PSIsContainer -and ($_.Extension.ToLowerInvariant() -in $prohibited -or $_.Extension -eq '.usmap')}){throw 'Map tools contain data that cannot be shipped as tool code.'}
 foreach($pin in @($mapManifest.files|Where-Object{$_.path -like 'scripts/*'})){$script=Join-Path $PSScriptRoot $pin.path.Substring(8);if(-not (Test-Path -LiteralPath $script -PathType Leaf) -or (Get-FileHash -LiteralPath $script -Algorithm SHA256).Hash -ne $pin.sha256){throw ('Map tools do not match current source: '+$pin.path)}}
}
$runtimeFiles=@()
if($Runtime -and -not $MapTools){
 # Same choice as Build-MapTools.ps1 -SelfContained, which brings this folder itself.
 $dotnetRoot=(Resolve-Path -LiteralPath $Runtime).Path
 $runtimeVersion=Get-ChildItem -LiteralPath (Join-Path $dotnetRoot 'shared/Microsoft.WindowsDesktop.App') -Directory|Where-Object{$_.Name -match '^10\.0\.\d+$' -and (Test-Path (Join-Path $dotnetRoot "shared/Microsoft.NETCore.App/$($_.Name)")) -and (Test-Path (Join-Path $dotnetRoot "host/fxr/$($_.Name)"))}|Sort-Object{[version]$_.Name}|Select-Object -Last 1|ForEach-Object{$_.Name}
 if(-not $runtimeVersion){throw 'No complete .NET 10 Desktop Runtime was found in -Runtime.'}
 $runtimeFiles=@('LICENSE.txt','ThirdPartyNotices.txt')+@("host/fxr/$runtimeVersion","shared/Microsoft.NETCore.App/$runtimeVersion","shared/Microsoft.WindowsDesktop.App/$runtimeVersion"|ForEach-Object{Get-ChildItem -LiteralPath (Join-Path $dotnetRoot $_) -Recurse -File|ForEach-Object{$_.FullName.Substring($dotnetRoot.Length+1)}})
}
if($ValidateOnly){Write-Output 'Build inputs validated; no output created.';return}
function Get-SourceSnapshot([string]$root){
 $revision=(& git -C $root rev-parse HEAD).Trim()
 if($LASTEXITCODE){throw 'Cannot identify source revision.'}
 $paths=@(& git -C $root ls-files --cached --others --exclude-standard)
 if($LASTEXITCODE){throw 'Cannot enumerate source files.'}
 $pins=@($paths | Sort-Object -Unique | ForEach-Object {
  $file=Join-Path $root $_
  if(Test-Path -LiteralPath $file -PathType Leaf){[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()}}
 })
 return [ordered]@{revision=$revision;files=$pins}
}
function Assert-UnchangedSource($before,$after){
 if(($before | ConvertTo-Json -Depth 5 -Compress) -cne ($after | ConvertTo-Json -Depth 5 -Compress)){
  throw 'Source changed during candidate build; this output is not a verified source-matching candidate. Preserve it for diagnosis and rebuild from stable source.'
 }
}
function Write-Utf8([string]$path,[string]$text){[IO.File]::WriteAllText($path,$text,(New-Object Text.UTF8Encoding $false))}
$sourceBefore=Get-SourceSnapshot $source
New-Item -ItemType Directory -Path $output | Out-Null
Write-Utf8 (Join-Path $output 'source-before.json') ($sourceBefore | ConvertTo-Json -Depth 5)
$temp=Join-Path $source '.local/tmp';New-Item -ItemType Directory -Force -Path $temp | Out-Null
$env:TEMP=$temp;$env:TMP=$temp;$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false';$env:DOTNET_PROCESSOR_COUNT='1';$env:DOTNET_GCHeapHardLimit='0x70000000'
$app=Join-Path $output 'app'
# The SDK takes this list only from the environment.
if($Runtime){$env:AppHostDotNetSearch='AppRelative;Global';$env:AppHostRelativeDotNet='map-tools/dotnet'}else{Remove-Item Env:AppHostDotNetSearch,Env:AppHostRelativeDotNet -ErrorAction SilentlyContinue}
& dotnet publish (Join-Path $source 'ValorantDirector.csproj') -c Release -r win-x64 --self-contained $(if($SelfContained){'true'}else{'false'}) --disable-build-servers -m:1 -p:PublishTrimmed=false -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false --source https://api.nuget.org/v3/index.json -o $app
if($LASTEXITCODE){throw 'Studio publish failed; incomplete candidate retained for diagnosis.'}
Copy-Item -LiteralPath $bundle -Destination (Join-Path $app 'replay-tools') -Recurse
if($MapTools){Copy-Item -LiteralPath $mapRoot -Destination (Join-Path $app 'map-tools') -Recurse}
foreach($file in $runtimeFiles){$target=Join-Path $app "map-tools/dotnet/$file";New-Item -ItemType Directory -Force (Split-Path $target -Parent)|Out-Null;Copy-Item -LiteralPath (Join-Path $dotnetRoot $file) -Destination $target}
# With its own runtime the app is started directly; the start script only looks for an installed one.
if($Runtime){Remove-Item -LiteralPath (Join-Path $app 'Start Valorant Director.cmd')}
foreach($name in @('LICENSE','THIRD_PARTY_NOTICES.md')+@(if(-not $Runtime){'README.md','CONTRIBUTING.md'})){Copy-Item -LiteralPath (Join-Path $source $name) -Destination $app}
$files=@(Get-ChildItem -LiteralPath $app -File -Recurse | Sort-Object FullName | ForEach-Object { [ordered]@{path=$_.FullName.Substring($app.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })
$sourceAfter=Get-SourceSnapshot $source
Assert-UnchangedSource $sourceBefore $sourceAfter
$revision=$sourceAfter.revision
$dirty=[bool](& git -C $source status --porcelain)
$sourceFiles=$sourceAfter.files
Write-Utf8 (Join-Path $output 'source-files.json') ($sourceFiles | ConvertTo-Json -Depth 4)
Write-Utf8 (Join-Path $output 'build-info.json') ([ordered]@{schema='valorant-director-prealpha-build-1';source_revision=$revision;source_dirty=$dirty;runtime=$(if($SelfContained){'win-x64-self-contained'}elseif($Runtime){'win-x64-private-runtime'}else{'win-x64-framework-dependent'});requires=$(if($SelfContained -or $Runtime){$null}else{'Microsoft .NET 10 Desktop Runtime (x64)'});preparation_version=$manifest.version;map_tools_version=$(if($mapManifest){$mapManifest.version}else{$null});features_trimmed=$false;validation='not_run';release_ready=$false;files=$files} | ConvertTo-Json -Depth 8)
Copy-Item -LiteralPath $DecoderBuildReceipt -Destination (Join-Path $output 'decoder-build-receipt.json')
Write-Output 'Candidate built. No feature trimming, asset bundling, installation or publication performed. Clean-room and map/replay parity checks are still required.'
