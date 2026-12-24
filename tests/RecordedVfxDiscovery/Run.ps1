param(
 [Parameter(Mandatory=$true)][string]$Output,
 [Parameter(Mandatory=$true)][string]$Dotnet,
 [switch]$PrepareOnly
)
$ErrorActionPreference='Stop'
$sourceRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$repository=$sourceRoot
while($repository -and -not (Test-Path -LiteralPath (Join-Path $repository 'ValorantDirector.csproj'))){$repository=Split-Path $repository -Parent}
if(-not $repository){throw 'Cannot find the repository workspace boundary.'}
$outputRoot=[IO.Path]::GetFullPath($Output)
if(-not $outputRoot.StartsWith($repository.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Output must stay inside the repository.'}
if(Test-Path -LiteralPath $outputRoot){throw 'Output must be a new directory.'}
New-Item -ItemType Directory -Path $outputRoot | Out-Null
function Slice([string]$Text,[string]$Start,[string]$End){
 $first=$Text.IndexOf($Start,[StringComparison]::Ordinal)
 if($first -lt 0){throw "Source start marker missing: $Start"}
 $last=$Text.IndexOf($End,$first,[StringComparison]::Ordinal)
 if($last -lt 0){throw "Source end marker missing: $End"}
 return $Text.Substring($first,$last-$first)
}
$vfx=Get-Content -LiteralPath (Join-Path $sourceRoot 'Effects\NativeVfxRecordedWorld.cs') -Raw
$packs=Get-Content -LiteralPath (Join-Path $sourceRoot 'Projects\DataPacks.cs') -Raw
$paths=Get-Content -LiteralPath (Join-Path $sourceRoot 'Verification\ReplayPreparationVerification.cs') -Raw
$inventory=Get-Content -LiteralPath (Join-Path $sourceRoot 'Replay\AutomaticReplayInventory.cs') -Raw
$body=Slice $vfx ' static readonly object recordedWorldGate' ' // The Info panel reports'
$failure=Slice $vfx ' static bool RecordedAssetFailure' "`n}"
$packFields=Slice $packs ' readonly record struct InstalledStamp' ' static InstalledSnapshot? installedSnapshot;'
$packFields+=' static InstalledSnapshot? installedSnapshot;'
$assetRoots=Slice $packs ' internal static IEnumerable<string> AssetRoots' ' internal static IEnumerable<string> Roots()'
$polling=Slice $packs ' // Home polls installed pack metadata' ' static void Discover()'
$pathClass=Slice $paths 'static class ReplayPreparationPaths' 'static class ReplayPreparationVerification'
$characters=Get-Content -LiteralPath (Join-Path $sourceRoot 'Characters\PreparedCharacters.cs') -Raw
$charactersManifest=Slice $characters ' internal const string Manifest' "`n"
$build=Slice $inventory ' internal static bool IsFullReplayBuild' ' internal static string[]? OptionalReplayBuilds'
$generated="using System.IO;`nusing System.Text.Json;`nusing System.Security.Cryptography;`nnamespace ValorantMvm;`n"+
 "internal static partial class NativeVfxScene {`n$body`n$failure`n}`n"+
 "static partial class ReplayPacks {`n$packFields`n$assetRoots`n$polling`n}`n"+
 "static class PreparedCharacters {`n$charactersManifest`n}`n"+
 "static class AutomaticReplayInventory {`n$build`n}`n$pathClass"
[IO.File]::WriteAllText((Join-Path $outputRoot 'Production.cs'),$generated)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Harness.cs') -Destination (Join-Path $outputRoot 'Harness.cs')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'App\LinkPaths.cs') -Destination (Join-Path $outputRoot 'LinkPaths.cs')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'Projects\PreparationStorage.cs') -Destination (Join-Path $outputRoot 'PreparationStorage.cs')
[IO.File]::WriteAllText((Join-Path $outputRoot 'Harness.csproj'),@'
<Project Sdk="Microsoft.NET.Sdk">
 <PropertyGroup>
  <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors><UseSharedCompilation>false</UseSharedCompilation>
 </PropertyGroup>
</Project>
'@)
New-Item -ItemType Directory -Path (Join-Path $outputRoot 'reparse-target') | Out-Null
New-Item -ItemType Junction -Path (Join-Path $outputRoot 'reparse-root') -Target (Join-Path $outputRoot 'reparse-target') | Out-Null
if($PrepareOnly){Write-Output "Prepared source-only harness: $outputRoot";return}
$free=(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory
if($free -lt 1GB/1KB){throw 'Less than 1 GiB free RAM. Harness prepared; execution deferred.'}
$old=@{};foreach($name in @('TEMP','TMP','DOTNET_CLI_HOME','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','DOTNET_NOLOGO','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_PROCESSOR_COUNT','DOTNET_GCHeapHardLimit','MSBUILDDISABLENODEREUSE')){$old[$name]=[Environment]::GetEnvironmentVariable($name)}
try {
 $env:TEMP=Join-Path $repository '.local\tmp';$env:TMP=$env:TEMP
 New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null
 $env:DOTNET_CLI_HOME=Join-Path $outputRoot '.cache\dotnet';$env:NUGET_PACKAGES=Join-Path $outputRoot '.cache\packages'
 $env:NUGET_HTTP_CACHE_PATH=Join-Path $outputRoot '.cache\nuget-http';$env:DOTNET_NOLOGO='1';$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
 $env:DOTNET_PROCESSOR_COUNT='1';$env:DOTNET_GCHeapHardLimit='0x20000000';$env:MSBUILDDISABLENODEREUSE='1'
 & $Dotnet build (Join-Path $outputRoot 'Harness.csproj') -m:1 --disable-build-servers -p:UseSharedCompilation=false -v:minimal
 if($LASTEXITCODE -ne 0){throw 'Harness build failed.'}
 & $Dotnet (Join-Path $outputRoot 'bin\Debug\net10.0\Harness.dll') $outputRoot
 if($LASTEXITCODE -ne 0){throw 'Harness checks failed.'}
} finally {foreach($entry in $old.GetEnumerator()){[Environment]::SetEnvironmentVariable($entry.Key,$entry.Value)}}
