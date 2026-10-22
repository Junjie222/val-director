# Offline build of AtlasCheck against the OpenTK DLLs the Studio already ships (no NuGet packages: the local NuGet.Config clears every
# package source; references are Private=false and resolve from the app bin at run time). Optional -AppBin overrides that folder.
param([string]$AppBin='C:\Users\USER\Documents\Codex\2026-10-13\task-5\native-vfx-pass-20261019\build\desktop\bin\Release\net10.0-windows')
$ErrorActionPreference='Stop'
$here=Split-Path -Parent $MyInvocation.MyCommand.Path
& dotnet build (Join-Path $here 'AtlasCheck.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false "-p:MvmAppBin=$AppBin" --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
"built: $((Get-FileHash -Algorithm SHA256 (Join-Path $here 'bin\Release\net10.0\AtlasCheck.dll')).Hash.ToLowerInvariant())"
