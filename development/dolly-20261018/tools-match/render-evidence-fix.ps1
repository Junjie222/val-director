# GPU evidence for the review fixes (own-POV body, labels, tags); every run goes through run-app.ps1 (machine-wide mutex, MVM_OFFSCREEN=1).
param([string]$Suffix='fix1')
$pass='C:\Users\USER\Documents\Codex\2026-10-13\task-5\dolly-pass-20261018'
$exe="$pass\work-match\desktop\bin\Release\net10.0-windows\VALORANT-MVM-Dolly-Trial.exe"
$ev="$pass\evidence-match\gpu-$Suffix";New-Item -ItemType Directory -Force $ev|Out-Null
$runs=@(
 @{Args=@('--render-pov',"$ev\pov-968-462000-own-pov.png",'7','462000')},
 @{Args=@('--render-pov',"$ev\pov-1510-462000-window5-weapon.png",'8','462000')},
 @{Args=@('--render-pov',"$ev\pov-1510-100000-camera-only.png",'8','100000')},
 @{Args=@('--render-pov',"$ev\pov-1510-100000-camera-only-rerun.png",'8','100000')},
 @{Args=@('--render-pov',"$ev\pov-760-54250-other-player.png",'5','54250')},
 @{Args=@('--render-pov',"$ev\pov-1204-525000-arena.png",'2','525000')},
 @{Args=@('--render-pov',"$ev\pov-968-462000-own-pov-traced16.png",'7','462000','640','360','16')},
 @{Args=@('--render-pov',"$ev\pov-968-462000-traced16-actor-off.png",'7','462000','640','360','16');Env=@{MVM_TRACE_ACTOR_OFF='1'}})
foreach($r in $runs){$envs=if($r.Env){$r.Env}else{@{}};$line=& "$pass\run-app.ps1" -Exe $exe -Arguments $r.Args -Env $envs;$msg="$(Get-Date -Format HH:mm:ss) $($r.Args -join ' ') $(($envs.GetEnumerator()|ForEach-Object{"$($_.Key)=$($_.Value)"}) -join ' ') -> $line";$msg;Add-Content -Encoding utf8 "$ev\runs.log" $msg}
