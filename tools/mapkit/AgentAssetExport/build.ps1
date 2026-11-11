# Local build against explicitly supplied CUE4Parse dependencies (not approved for redistribution) (no NuGet packages: the local NuGet.Config clears
# every package source; references are Private=false and resolve from the bundle at run time). Optional -Bundle overrides
# the bundle folder. Writes BUILD-INFO.json next to the built exe.
param([Parameter(Mandatory=$true)][string]$Bundle)
$ErrorActionPreference='Stop'
$Bundle=(Resolve-Path -LiteralPath $Bundle).Path
foreach($name in @('CUE4Parse.dll','CUE4Parse-Conversion.dll','OffiUtils.dll','Newtonsoft.Json.dll','SharpGLTF.Core.dll')) { if(!(Test-Path -LiteralPath (Join-Path $Bundle $name) -PathType Leaf)){throw "Missing dependency: $name"} }
$here=Split-Path -Parent $MyInvocation.MyCommand.Path;$out=Join-Path $here 'bin\Release\net10.0'
& dotnet build (Join-Path $here 'AgentAssetExport.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false "-p:MvmBundle=$Bundle" --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
function Sha($p){(Get-FileHash -Algorithm SHA256 $p).Hash.ToLowerInvariant()}
$info=[ordered]@{BuiltUtc=(Get-Date).ToUniversalTime().ToString('o');Sdk=(& dotnet --version);SourceProgramCsSha256=Sha (Join-Path $here 'Program.cs')
 ProjectSha256=Sha (Join-Path $here 'AgentAssetExport.csproj');BuiltDllSha256=Sha (Join-Path $out 'AgentAssetExport.dll');Bundle=$Bundle;Cue4ParseSha256=Sha (Join-Path $Bundle 'CUE4Parse.dll')}
$info.Sources=@(foreach($path in @((Join-Path $here 'Program.cs'),(Join-Path $here 'MeshPrecision.cs'),(Join-Path $here '../NativeSafety.cs'))) { [ordered]@{File=(Split-Path -Leaf $path);Sha256=Sha $path} })
$info.Dependencies=@(foreach($name in @('CUE4Parse.dll','CUE4Parse-Conversion.dll','OffiUtils.dll','Newtonsoft.Json.dll','SharpGLTF.Core.dll')) { $path=Join-Path $Bundle $name; [ordered]@{File=$name;Sha256=Sha $path;AssemblyVersion=[Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString()} })
$info|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 (Join-Path $out 'BUILD-INFO.json')
"built: $($info.BuiltDllSha256)"
