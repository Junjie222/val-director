# GPU evidence for the match component; every run goes through run-app.ps1 (machine-wide mutex, MVM_OFFSCREEN=1).
param([string]$Suffix='run1')
$pass='C:\Users\USER\Documents\Codex\2026-10-13\task-5\dolly-pass-20261018'
$exe="$pass\work-match\desktop\bin\Release\net10.0-windows\VALORANT-MVM-Dolly-Trial.exe"
$ref='C:\Users\USER\Documents\Codex\2026-10-13\task-5\VALORANT-MVM-Cinematic-Handoff-20261017-Studio\app\VALORANT-MVM-Studio-Trial.exe'
$ev="$pass\evidence-match\gpu-$Suffix";New-Item -ItemType Directory -Force $ev|Out-Null
$runs=@(
 @{Exe=$exe;Args=@('--render-pov',"$ev\pov-1510-100000-camera-only.png",'8','100000')},
 @{Exe=$exe;Args=@('--render-pov',"$ev\pov-760-54250-other-player.png",'5','54250')},
 @{Exe=$exe;Args=@('--render-pov',"$ev\pov-1510-462000-window5-weapon.png",'8','462000')},
 @{Exe=$exe;Args=@('--render-frame',"$ev\frame-dolly-match-462000.png",'462000')},
 @{Exe=$ref;Args=@('--render-frame',"$ev\frame-studio-reference-462000.png",'462000')})
foreach($r in $runs){$line=& "$pass\run-app.ps1" -Exe $r.Exe -Arguments $r.Args;$msg="$(Get-Date -Format HH:mm:ss) $($r.Args -join ' ') -> $line";$msg;Add-Content -Encoding utf8 "$ev\runs.log" $msg}
