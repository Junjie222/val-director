param(
 [Parameter(Mandatory=$true)][string]$Output,
 [string]$Dotnet='dotnet',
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
$sourcePath=Join-Path $sourceRoot 'Rendering\Gpu\GpuPathTracer.cs'
$source=Get-Content -LiteralPath $sourcePath -Raw
function FunctionBody([string]$Name){
 $match=[regex]::Match($source,'\b(?:float|vec3)\s+'+[regex]::Escape($Name)+'\s*\([^)]*\)\s*\{')
 if(-not $match.Success){throw "Production GLSL function missing: $Name"}
 $start=$match.Index;$depth=1;$at=$match.Index+$match.Length
 while($depth -gt 0 -and $at -lt $source.Length){if($source[$at] -eq '{'){$depth++};if($source[$at] -eq '}'){$depth--};$at++}
 if($depth -ne 0){throw "Production GLSL function is unbalanced: $Name"}
 return $source.Substring($start,$at-$start)
}
$visibility=FunctionBody 'traceRelightVisibility'
$remainder=FunctionBody 'traceBakedRemainder'
# Execute the production function bodies, changing only GLSL/C# syntax and
# providing System.Numerics.Vector3 equivalents of the GLSL built-ins.
$generated=$visibility+"`n"+$remainder
$generated=[regex]::Replace($generated,'\bconst\s+vec3\b','vec3')
$generated=[regex]::Replace($generated,'\bvec3\s*\(','new Vector3(')
$generated=[regex]::Replace($generated,'\bvec3\b','Vector3')
$generated=[regex]::Replace($generated,'\b(?:[0-9]+\.[0-9]*|\.[0-9]+|[0-9]+[eE][+-]?[0-9]+)(?:[eE][+-]?[0-9]+)?\b', '$&f')
$generated=[regex]::Replace($generated,'(?m)^(\s*)(float|Vector3)\s+(traceRelightVisibility|traceBakedRemainder)\(', '$1internal static $2 $3(')
$production="using System.Numerics;`ninternal static partial class RelightProduction {`n$generated`n}`n"
[IO.File]::WriteAllText((Join-Path $outputRoot 'Production.cs'),$production)
[IO.File]::WriteAllText((Join-Path $outputRoot 'production-glsl.txt'),$visibility+"`n"+$remainder)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Harness.cs') -Destination (Join-Path $outputRoot 'Harness.cs')
Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $outputRoot 'GpuPathTracer.input.txt')
[IO.File]::WriteAllText((Join-Path $outputRoot 'Harness.csproj'),@'
<Project Sdk="Microsoft.NET.Sdk">
 <PropertyGroup>
  <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors><UseSharedCompilation>false</UseSharedCompilation>
 </PropertyGroup>
</Project>
'@)
if($PrepareOnly){Write-Output "Prepared CPU production-GLSL arithmetic harness: $outputRoot";return}
$old=@{};foreach($name in @('TEMP','TMP','DOTNET_CLI_HOME','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','DOTNET_NOLOGO','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_PROCESSOR_COUNT','DOTNET_GCHeapHardLimit','MSBUILDDISABLENODEREUSE')){$old[$name]=[Environment]::GetEnvironmentVariable($name)}
try {
 $env:TEMP=Join-Path $repository '.local\tmp';$env:TMP=$env:TEMP
 New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null
 $env:DOTNET_CLI_HOME=Join-Path $outputRoot '.cache\dotnet';$env:NUGET_PACKAGES=Join-Path $outputRoot '.cache\packages'
 $env:NUGET_HTTP_CACHE_PATH=Join-Path $outputRoot '.cache\nuget-http';$env:DOTNET_NOLOGO='1';$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
 $env:DOTNET_PROCESSOR_COUNT='1';$env:DOTNET_GCHeapHardLimit='0x10000000';$env:MSBUILDDISABLENODEREUSE='1'
 & $Dotnet build (Join-Path $outputRoot 'Harness.csproj') -m:1 --disable-build-servers -p:UseSharedCompilation=false -v:minimal
 if($LASTEXITCODE -ne 0){throw 'CPU arithmetic harness build failed.'}
 & $Dotnet (Join-Path $outputRoot 'bin\Debug\net10.0\Harness.dll') $outputRoot $sourcePath
 if($LASTEXITCODE -ne 0){throw 'CPU arithmetic checks failed.'}
} finally {foreach($entry in $old.GetEnumerator()){[Environment]::SetEnvironmentVariable($entry.Key,$entry.Value)}}
