# GPU evidence for review round 3 (ultimate markers, NativeStage FirstPersonWeapon guard, SeekWorld frame); every run goes through run-app.ps1.
param([string]$Suffix='r3',[string]$Exe='')
$pass='C:\Users\USER\Documents\Codex\2026-10-13\task-5\dolly-pass-20261018'
if(-not $Exe){$Exe="$pass\work-match\desktop\bin\Release\net10.0-windows\VALORANT-MVM-Dolly-Trial.exe"}
$ev="$pass\evidence-match\gpu-$Suffix";New-Item -ItemType Directory -Force $ev|Out-Null
$runs=@(
 @{Args=@('--render-pov',"$ev\pov-1510-462000-window5-weapon.png",'8','462000')},
 @{Args=@('--render-pov',"$ev\pov-968-462000-own-pov.png",'7','462000')},
 @{Args=@('--render-pov',"$ev\pov-1510-100000-camera-only.png",'8','100000')},
 @{Args=@('--render-pov',"$ev\pov-760-54250-other-player.png",'5','54250')},
 @{Args=@('--render-pov',"$ev\pov-1510-120000-dead-no-pov.png",'8','120000')},
 @{Args=@('--render-pov',"$ev\world-300000-seekworld.png",'-1','300000')})
foreach($r in $runs){$envs=if($r.Env){$r.Env}else{@{}};$line=(& "$pass\run-app.ps1" -Exe $Exe -Arguments $r.Args -Env $envs) -join ' ';$msg="$(Get-Date -Format HH:mm:ss) $($r.Args -join ' ') -> $line";$msg;Add-Content -Encoding utf8 "$ev\runs.log" $msg}
