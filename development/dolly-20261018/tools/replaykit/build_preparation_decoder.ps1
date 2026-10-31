param([Parameter(Mandatory=$true)][string]$OutputRoot,[Parameter(Mandatory=$true)][string]$ParserLibraryDirectory,[switch]$LowMemoryBuild)
$ErrorActionPreference='Stop'
$boundary=Get-Item -LiteralPath $PSScriptRoot
while($boundary -and -not (Test-Path -LiteralPath (Join-Path $boundary.FullName 'AGENTS.md'))) { $boundary=$boundary.Parent }
if(-not $boundary) { throw 'Repository boundary missing' }
$repo=$boundary.FullName
$output=[IO.Path]::GetFullPath($OutputRoot)
$libraries=(Resolve-Path -LiteralPath $ParserLibraryDirectory).Path
foreach($path in @($output,$libraries)) { if(-not $path.StartsWith($repo+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Decoder build path escaped repository' } }
if(Test-Path -LiteralPath $output) { throw 'Decoder build output must be new' }
New-Item -ItemType Directory -Path $output | Out-Null
$env:TEMP=Join-Path $repo '.local\tmp'; $env:TMP=$env:TEMP
$env:DOTNET_CLI_HOME=Join-Path $repo '.local\dotnet-home'
$env:NUGET_PACKAGES=Join-Path $repo '.local\nuget-packages'
$env:NUGET_HTTP_CACHE_PATH=Join-Path $repo '.local\nuget-http-cache'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$mode=if($LowMemoryBuild){'low-memory-small-harness'}else{'normal'}
$startFloor=if($LowMemoryBuild){768MB}else{1536MB}
$workingCap=if($LowMemoryBuild){350MB}else{800MB}
$privateCap=if($LowMemoryBuild){512MB}else{1GB}
$deadline=if($LowMemoryBuild){150}else{120}
$env:DOTNET_GCHeapHardLimit=if($LowMemoryBuild){'0x08000000'}else{'0x20000000'}
$env:DOTNET_PROCESSOR_COUNT=if($LowMemoryBuild){'1'}else{'2'}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PreparationNativeMemory {
 [StructLayout(LayoutKind.Sequential)] public struct Status { public uint Length; public uint Load; public ulong TotalPhysical,AvailablePhysical,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,AvailableExtended; }
 [DllImport("kernel32.dll", SetLastError=true)] static extern bool GlobalMemoryStatusEx(ref Status value);
 public static long Available() { var value=new Status();value.Length=(uint)Marshal.SizeOf<Status>();if(!GlobalMemoryStatusEx(ref value))throw new System.ComponentModel.Win32Exception();return checked((long)value.AvailablePhysical); }
}
'@
function Free-Ram { [PreparationNativeMemory]::Available() }
$initial=Free-Ram
if($initial -lt $startFloor) { @{status='waiting_for_resources';profile=$mode;available_bytes=$initial;required_bytes=$startFloor;working_cap_bytes=$workingCap;private_cap_bytes=$privateCap;deadline_seconds=$deadline} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'build-resource-report.json'); throw "Decoder build needs $($startFloor/1MB) MiB available RAM ($mode)" }
$project=Join-Path $PSScriptRoot 'decoder-cli\DecoderCli.csproj'
$config=Join-Path $PSScriptRoot 'decoder-cli\NuGet.Config'
$buildArguments='build "{0}" -c Release --disable-build-servers -m:1 --configfile "{1}" -p:UseSharedCompilation=false -p:ParserLibraryDirectory="{2}" -p:BaseIntermediateOutputPath="{3}/obj/" -p:OutputPath="{3}/bin/" -v:quiet' -f $project,$config,$libraries,$output
$process=Start-Process dotnet -ArgumentList $buildArguments -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $output 'build.log') -RedirectStandardError (Join-Path $output 'build.stderr.log')
$owned=[Collections.Generic.HashSet[int]]::new(); $owned.Add($process.Id) | Out-Null
$watch=[Diagnostics.Stopwatch]::StartNew();$peak=0L;$privatePeak=0L;$minimumFree=$initial;$reason=$null
while(-not $process.HasExited) {
 $children=Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='MSBuild.exe' OR Name='csc.exe'"
 for($pass=0;$pass -lt 3;$pass++) { foreach($child in $children) { if($owned.Contains([int]$child.ParentProcessId)) { $owned.Add([int]$child.ProcessId) | Out-Null } } }
 $working=0L;$private=0L
 foreach($ownedId in $owned) { $p=Get-Process -Id $ownedId -ErrorAction SilentlyContinue;if($p) { $working+=$p.WorkingSet64;$private+=$p.PrivateMemorySize64 } }
 $peak=[Math]::Max($peak,$working);$privatePeak=[Math]::Max($privatePeak,$private);$free=Free-Ram;$minimumFree=[Math]::Min($minimumFree,$free)
 if($watch.Elapsed.TotalSeconds -gt $deadline) { $reason="$deadline second build cap" }
 elseif($working -gt $workingCap -or $private -gt $privateCap) { $reason='Owned build tree memory cap' }
 elseif($free -lt 400MB) { $reason='Host available RAM below400MiB' }
 if($reason) { foreach($ownedId in @($owned | Sort-Object -Descending)) { Stop-Process -Id $ownedId -ErrorAction SilentlyContinue };break }
 Start-Sleep -Milliseconds 500;$process.Refresh()
}
$process.WaitForExit();$watch.Stop()
$files=Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'decoder-cli') -File -Recurse | Where-Object { $_.Extension -in '.cs','.csproj','.config','.json','.md' } | ForEach-Object { @{path=$_.FullName;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} }
@{schema='mvm-preparation-decoder-build-1';profile=$mode;start_floor_bytes=$startFloor;working_cap_bytes=$workingCap;private_cap_bytes=$privateCap;deadline_seconds=$deadline;managed_heap_limit=$env:DOTNET_GCHeapHardLimit;processor_count=$env:DOTNET_PROCESSOR_COUNT;guard_sha256=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant();exit_code=$process.ExitCode;stop_reason=$reason;seconds=$watch.Elapsed.TotalSeconds;peak_working_bytes=$peak;peak_private_bytes=$privatePeak;minimum_available_ram_bytes=$minimumFree;source_pins=@($files);owned_pids=@($owned)} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'build-resource-report.json') -Encoding utf8
Get-Content -LiteralPath (Join-Path $output 'build.log') -Tail 25
if($reason) { throw $reason }
exit $process.ExitCode
