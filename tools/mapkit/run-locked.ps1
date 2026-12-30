param([Parameter(Mandatory=$true)][string]$Exe,[string[]]$Arguments=@(),[int]$TimeoutMinutes=60)
$ErrorActionPreference='Stop'
if($TimeoutMinutes -lt 1 -or $TimeoutMinutes -gt 1440){throw 'TimeoutMinutes must be 1..1440'}
$Exe=(Resolve-Path -LiteralPath $Exe -ErrorAction Stop).Path
function GameRunning { @(Get-Process -ErrorAction Stop | Where-Object { $_.ProcessName -in @('VALORANT','VALORANT-Win64-Shipping') }).Count -gt 0 }
function QuoteArgument([string]$value) {
  # Windows CRT quoting. No shell evaluation of child arguments.
  '"' + [regex]::Replace([regex]::Replace($value, '(\\*)"', '$1$1\"'), '(\\+)$', '$1$1') + '"'
}
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class MemStatus { [StructLayout(LayoutKind.Sequential)] public class Info { public uint Length=64; public uint Load; public ulong TotalPhys,AvailPhys,TotalPage,AvailPage,TotalVirtual,AvailVirtual,AvailExtended; } [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(Info info); public static ulong Available() { var i=new Info(); GlobalMemoryStatusEx(i); return i.AvailPhys; } }
"@
$recordRoot=if($env:MVM_TASK5){$env:MVM_TASK5}else{Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) '.local\mapkit'}
New-Item -ItemType Directory -Path $recordRoot -Force | Out-Null
$records=Join-Path $recordRoot 'run-records'; New-Item -ItemType Directory -Path $records -Force | Out-Null
$id=(Split-Path -Leaf $Exe)+'-'+(Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfff')+'-'+$PID
$stdout=Join-Path $records ($id+'.stdout.log'); $stderr=Join-Path $records ($id+'.stderr.log')
$drive=New-Object System.IO.DriveInfo([System.IO.Path]::GetPathRoot($recordRoot))
$timeout=if($env:MVM_TIMEOUT_SECONDS){[int]$env:MVM_TIMEOUT_SECONDS}else{$TimeoutMinutes*60}
$limit=if($env:MVM_MEMORY_LIMIT_BYTES){[long]$env:MVM_MEMORY_LIMIT_BYTES}else{1342177280}
$floor=if($env:MVM_AVAILABLE_RAM_FLOOR){[long]$env:MVM_AVAILABLE_RAM_FLOOR}else{419430400}
$diskFloor=if($env:MVM_FREE_DISK_FLOOR){[long]$env:MVM_FREE_DISK_FLOOR}else{16106127360}
$mutex=New-Object System.Threading.Mutex($false,'Global\MVM-Dolly-Pass-GPU')
$held=$false; $proc=$null; $reason=$null; $low=$null; $scarce=$null; $peak=[long]0; $minAvailable=[long]::MaxValue; $code=98; $started=Get-Date
try {
  # Other programs often need memory for a moment only. Wait for it instead of losing the work done before this job.
  $wait=if($env:MVM_WAIT_SECONDS){[int]$env:MVM_WAIT_SECONDS}else{900};$waited=Get-Date
  while([MemStatus]::Available() -lt 1073741824 -and ((Get-Date)-$waited).TotalSeconds -lt $wait -and -not (GameRunning)){Start-Sleep -Seconds 5}
  if([MemStatus]::Available() -lt 1073741824){throw 'available physical RAM below 1.0GiB start threshold'}
  if($drive.AvailableFreeSpace -lt $diskFloor){throw "REFUSED: free disk space below $([math]::Round($diskFloor/1GB,1)) GiB"}
  if(GameRunning) { throw 'REFUSED: VALORANT game running' }
  # A render or another map tool may hold it for minutes. With MVM_GUARD_TURN the run that started this one holds it for all its exports.
  $turn=$env:MVM_GUARD_TURN -eq 'held';$waited=Get-Date
  if(-not $turn){do {try {$held=$mutex.WaitOne([TimeSpan]::FromSeconds(5))} catch [System.Threading.AbandonedMutexException] {$held=$true}} while(-not $held -and ((Get-Date)-$waited).TotalSeconds -lt $wait -and -not (GameRunning))}
  if(GameRunning) { throw 'REFUSED: VALORANT game started while waiting' }
  if(-not $held -and -not $turn) { throw 'TIMEOUT waiting for offline/GPU mutex' }
  $quoted=($Arguments | ForEach-Object { QuoteArgument $_ }) -join ' '
  $started=Get-Date
  $proc=Start-Process -FilePath $Exe -ArgumentList $quoted -PassThru -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr
  $null=$proc.Handle
  while(-not $proc.HasExited) {
    Start-Sleep -Milliseconds 250; $proc.Refresh()
    if($proc.HasExited){break}
    $peak=[math]::Max($peak,$proc.WorkingSet64); $available=[long][MemStatus]::Available(); $minAvailable=[math]::Min($minAvailable,$available)
    # A dip is normal while other programs work and this job is small. One that lasts ends the job, sooner when very little is left.
    if($available -ge $floor){$low=$null}elseif(!$low){$low=Get-Date};if($available -ge $floor/2){$scarce=$null}elseif(!$scarce){$scarce=Get-Date}
    if(GameRunning){$reason='VALORANT game started'}elseif(((Get-Date)-$started).TotalSeconds -gt $timeout){$reason='hard deadline'}elseif($proc.WorkingSet64 -gt $limit){$reason='own process RSS limit'}elseif(($low -and ((Get-Date)-$low).TotalSeconds -gt 60) -or ($scarce -and ((Get-Date)-$scarce).TotalSeconds -gt 20)){$reason='available physical RAM floor'}elseif($drive.AvailableFreeSpace -lt $diskFloor){$reason="free disk space below $([math]::Round($diskFloor/1GB,1)) GiB"}
    if($reason){& taskkill /PID $proc.Id /T /F | Out-Null; $proc.WaitForExit(); break}
  }
  $proc.WaitForExit(); $code=if($reason){97}else{$proc.ExitCode}
} catch { $reason=$_.Exception.Message; $code=98 } finally {
  if($proc -and -not $proc.HasExited){& taskkill /PID $proc.Id /T /F | Out-Null;$proc.WaitForExit()}
  if($held){$mutex.ReleaseMutex()};$mutex.Dispose()
  [ordered]@{Exe=$Exe;Arguments=$Arguments;StartedUtc=$started.ToUniversalTime().ToString('o');Seconds=[math]::Round(((Get-Date)-$started).TotalSeconds,2);PeakWorkingSetBytes=$peak;MinimumAvailablePhysicalBytes=$minAvailable;ProcessLimitBytes=$limit;AvailableFloorBytes=$floor;TimeoutSeconds=$timeout;ExitCode=$code;AbortReason=$reason;Stdout=$stdout;Stderr=$stderr}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $records ($id+'.json')) -Encoding utf8
}
if(Test-Path -LiteralPath $stdout){Get-Content -LiteralPath $stdout}; if(Test-Path -LiteralPath $stderr){Get-Content -LiteralPath $stderr}
if($reason){Write-Output "GUARD: $reason"}; Write-Output "exit=$code"; exit $code






