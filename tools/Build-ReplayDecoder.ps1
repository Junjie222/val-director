#requires -Version 5.1
# Source-built decoder + provenance receipt. Does not install, publish, or read replay/game data.
# Framework-dependent by default (runs on the .NET 10 runtime the Studio already needs); -SelfContained bundles the runtime.
# -RuntimePath names a .NET folder relative to the decoder's own folder; the decoder starts on it when it is there.
param([Parameter(Mandatory=$true)][string]$OutputDirectory,[switch]$ValidateOnly,[switch]$SelfContained,[string]$RuntimePath)
$ErrorActionPreference='Stop'
$checkout=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$source=(Resolve-Path (Join-Path $PSScriptRoot 'replay-decoder')).Path
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(!$output.StartsWith($checkout+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
   $output.StartsWith($source+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
 throw 'Use a new output directory inside the checkout .local tree, outside decoder source.'
}
if(Test-Path -LiteralPath $output){throw 'Output directory already exists; builds never overwrite existing output.'}
for($ancestor=[IO.DirectoryInfo]::new($output);$null -ne $ancestor;$ancestor=$ancestor.Parent){
 if($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Build output ancestors cannot be links.'}
}
function Source-Pins {
 $rows=@(Get-ChildItem -LiteralPath $source -Recurse -File -Force|Where-Object {$_.FullName -notmatch '[\\/](bin|obj|\.git)[\\/]'}|Sort-Object FullName|ForEach-Object{
  if($_.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Decoder source cannot contain links.'}
  [ordered]@{path=$_.FullName.Substring($source.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
 })
 return ,$rows
}
$before=Source-Pins
if(!(Test-Path -LiteralPath (Join-Path $source 'packages.lock.json'))){throw 'Pinned decoder dependency lock file is required.'}
if($ValidateOnly){[ordered]@{status='inputs_valid';source_files=$before.Count;build_performed=$false}|ConvertTo-Json;return}
$temp=Join-Path $checkout '.local/tmp';New-Item -ItemType Directory -Force -Path $temp|Out-Null
$env:TEMP=$temp;$env:TMP=$temp;$env:DOTNET_CLI_HOME=Join-Path $checkout '.local/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false';$env:DOTNET_PROCESSOR_COUNT='1';$env:DOTNET_GCHeapHardLimit='0x40000000'
New-Item -ItemType Directory -Path $output|Out-Null
$project=Join-Path $source 'DecoderCli.csproj';$config=Join-Path $source 'NuGet.Config';$published=Join-Path $output 'publish'
# The SDK takes this list only from the environment.
if($RuntimePath){$env:AppHostDotNetSearch='AppRelative;Global';$env:AppHostRelativeDotNet=$RuntimePath}else{Remove-Item Env:AppHostDotNetSearch,Env:AppHostRelativeDotNet -ErrorAction SilentlyContinue}
& dotnet restore $project -r win-x64 --locked-mode --configfile $config --disable-build-servers -p:RestorePackagesWithLockFile=true -v:minimal
if($LASTEXITCODE){throw 'Pinned dependency restore failed; no build receipt was produced.'}
& dotnet publish $project -c Release -r win-x64 --self-contained $(if($SelfContained){'true'}else{'false'}) --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:DebugType=None -p:DebugSymbols=false -o $published -v:minimal
if($LASTEXITCODE){throw 'Decoder build failed; no build receipt was produced.'}
$after=Source-Pins
if(($before|ConvertTo-Json -Depth 4 -Compress) -cne ($after|ConvertTo-Json -Depth 4 -Compress)){throw 'Decoder source changed during build; do not use this output.'}
$files=@(Get-ChildItem -LiteralPath $published -Recurse -File|Where-Object {$_.Extension -ne '.pdb'}|Sort-Object FullName|ForEach-Object{
 [ordered]@{path=$_.FullName.Substring($published.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
})
$receipt=[ordered]@{
 schema='director-decoder-build-receipt-1';upstream_commit='df428f6ca4ce050589f77ff0cbb545787440f341'
 self_contained=[bool]$SelfContained;runtime_identifier='win-x64';build_errors=0;source_files=$after;published_files=$files
 validation='source-built; replay and rendering acceptance not run by this build command'
}
$receipt|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $output 'build-receipt.json') -Encoding utf8
Write-Output 'Decoder publish and source-matching build-receipt.json produced. This command does not validate replay fidelity.'
