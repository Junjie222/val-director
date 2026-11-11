# Offline build of SceneCheck against SharpGLTF.Core 1.0.6 from the local NuGet cache (the app's own glTF package; the local
# NuGet.Config lists only that cache, so nothing is downloaded). Writes BUILD-INFO.json next to the built exe.
$ErrorActionPreference='Stop'
$here=Split-Path -Parent $MyInvocation.MyCommand.Path;$out=Join-Path $here 'bin\Release\net10.0'
& dotnet build (Join-Path $here 'SceneCheck.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
function Sha($p){(Get-FileHash -Algorithm SHA256 $p).Hash.ToLowerInvariant()}
$info=[ordered]@{BuiltUtc=(Get-Date).ToUniversalTime().ToString('o');Sdk=(& dotnet --version);SourceProgramCsSha256=Sha (Join-Path $here 'Program.cs')
 ProjectSha256=Sha (Join-Path $here 'SceneCheck.csproj');BuiltDllSha256=Sha (Join-Path $out 'SceneCheck.dll');SharpGltfCoreSha256=Sha (Join-Path $out 'SharpGLTF.Core.dll')}
$info|ConvertTo-Json|Set-Content -Encoding utf8 (Join-Path $out 'BUILD-INFO.json')
"built: $($info.BuiltDllSha256)"
