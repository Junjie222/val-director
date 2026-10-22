# Offline build of MapBuiltData against the approved CUE4Parse bundle DLLs (no NuGet packages: the local NuGet.Config clears
# every package source; references are Private=false and resolve from the bundle at run time). Optional -Bundle overrides
# the bundle folder. Writes BUILD-INFO.json next to the built exe.
param([string]$Bundle='C:\Users\USER\Documents\Codex\2026-10-13\task-5\approved-fmodel\bundle')
$ErrorActionPreference='Stop'
$here=Split-Path -Parent $MyInvocation.MyCommand.Path;$out=Join-Path $here 'bin\Release\net10.0'
& dotnet build (Join-Path $here 'MapBuiltData.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false "-p:MvmBundle=$Bundle" --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
function Sha($p){(Get-FileHash -Algorithm SHA256 $p).Hash.ToLowerInvariant()}
$info=[ordered]@{BuiltUtc=(Get-Date).ToUniversalTime().ToString('o');Sdk=(& dotnet --version);SourceProgramCsSha256=Sha (Join-Path $here 'Program.cs')
 ProjectSha256=Sha (Join-Path $here 'MapBuiltData.csproj');BuiltDllSha256=Sha (Join-Path $out 'MapBuiltData.dll');Bundle=$Bundle;Cue4ParseSha256=Sha (Join-Path $Bundle 'CUE4Parse.dll')}
$info|ConvertTo-Json|Set-Content -Encoding utf8 (Join-Path $out 'BUILD-INFO.json')
"built: $($info.BuiltDllSha256)"
