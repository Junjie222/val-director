# Offline build of TexTool (WPF imaging from the .NET 10 Windows desktop SDK; no NuGet packages: the local NuGet.Config clears
# every package source).
$ErrorActionPreference='Stop'
$here=Split-Path -Parent $MyInvocation.MyCommand.Path
& dotnet build (Join-Path $here 'TexTool.csproj') -c Release --nologo -v q --disable-build-servers -p:UseSharedCompilation=false --configfile (Join-Path $here 'NuGet.Config')
if($LASTEXITCODE -ne 0){throw "build failed: $LASTEXITCODE"}
"built: $((Get-FileHash -Algorithm SHA256 (Join-Path $here 'bin\Release\net10.0-windows\TexTool.dll')).Hash.ToLowerInvariant())"
