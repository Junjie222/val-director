# Release build of AtlasCheck with the OpenTK packages the Studio uses (restored from nuget.org or the local NuGet cache).
$ErrorActionPreference='Stop'
$here=Split-Path -Parent $MyInvocation.MyCommand.Path
& dotnet build (Join-Path $here 'AtlasCheck.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
"built: $((Get-FileHash -Algorithm SHA256 (Join-Path $here 'bin\Release\net10.0\AtlasCheck.dll')).Hash.ToLowerInvariant())"
