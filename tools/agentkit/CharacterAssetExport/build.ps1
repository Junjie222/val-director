# Local build against an explicitly supplied native reader dependency folder (not distributed with this repository). No NuGet
# packages: the local NuGet.Config clears every package source; the four referenced assemblies are copied beside the built exe
# and their own dependencies resolve from the folder at run time.
# Writes BUILD-INFO.json next to the built exe.
param([Parameter(Mandatory=$true)][string]$Bundle)
$ErrorActionPreference='Stop'
$Bundle=(Resolve-Path -LiteralPath $Bundle).Path
foreach($name in @('CUE4Parse.dll','CUE4Parse-Conversion.dll','OffiUtils.dll','Newtonsoft.Json.dll')){if(!(Test-Path -LiteralPath (Join-Path $Bundle $name) -PathType Leaf)){throw "Missing dependency: $name"}}
$here=Split-Path -Parent $MyInvocation.MyCommand.Path;$out=Join-Path $here 'bin\Release\net10.0'
& dotnet build (Join-Path $here 'CharacterAssetExport.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false "-p:MvmBundle=$Bundle" --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
function Sha($p){(Get-FileHash -Algorithm SHA256 $p).Hash.ToLowerInvariant()}
$info=[ordered]@{BuiltUtc=(Get-Date).ToUniversalTime().ToString('o');Sdk=(& dotnet --version);SourceProgramCsSha256=Sha (Join-Path $here 'Program.cs')
 ProjectSha256=Sha (Join-Path $here 'CharacterAssetExport.csproj');BuiltDllSha256=Sha (Join-Path $out 'CharacterAssetExport.dll')}
$info.Dependencies=@(foreach($name in @('CUE4Parse.dll','CUE4Parse-Conversion.dll','OffiUtils.dll','Newtonsoft.Json.dll')){$path=Join-Path $Bundle $name;[ordered]@{File=$name;Sha256=Sha $path;AssemblyVersion=[Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString()}})
$info|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 (Join-Path $out 'BUILD-INFO.json')
"built: $($info.BuiltDllSha256)"
