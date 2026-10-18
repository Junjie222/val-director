# Runs a VALORANT MVM exe off-screen while holding a machine-wide mutex, so only one scene-loading instance runs at a time
# (each instance peaks near 6 GB of RAM on this 16 GB machine). Waits for the WinExe to exit and prints its exit code.
# Usage: .\run-app.ps1 -Exe <path> -Arguments @('--capture-ui','C:\new\out.png','462000') [-Env @{MVM_EXPORT_PATHTRACE='1'}] [-TimeoutMinutes 30]
param([Parameter(Mandatory)][string]$Exe,[string[]]$Arguments=@(),[hashtable]$Env=@{},[int]$TimeoutMinutes=30)
$mutex=New-Object System.Threading.Mutex($false,'Global\MVM-Dolly-Pass-GPU')
try{[void]$mutex.WaitOne()}catch [System.Threading.AbandonedMutexException]{}
try{
 $base=@{MVM_OFFSCREEN='1';MVM_PROFILE_GPU_VIEWMODEL='1';MVM_PROFILE_TIMER_INTERVAL_MS='16';MVM_SOURCE_ACTOR_968='1'}
 foreach($k in $base.Keys){Set-Item "env:$k" $base[$k]};foreach($k in $Env.Keys){Set-Item "env:$k" $Env[$k]}
 $quoted=$Arguments|ForEach-Object{if($_ -match '\s'){"`"$_`""}else{$_}}
 $watch=[Diagnostics.Stopwatch]::StartNew()
 $proc=Start-Process $Exe -ArgumentList $quoted -WorkingDirectory (Split-Path $Exe) -PassThru
 if(-not $proc.WaitForExit($TimeoutMinutes*60000)){$proc.Kill();"TIMEOUT after $TimeoutMinutes min"}else{"exit=$($proc.ExitCode) seconds=$([math]::Round($watch.Elapsed.TotalSeconds,1))"}
}finally{foreach($k in $Env.Keys){Remove-Item "env:$k" -ErrorAction SilentlyContinue};$mutex.ReleaseMutex();$mutex.Dispose()}
