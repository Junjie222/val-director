# Full regression set for the Dolly pass build, off-screen, one run at a time through run-app.ps1.
param([string]$Tag="r1")
$Pass="C:\Users\USER\Documents\Codex\2026-10-13\task-5\dolly-pass-20261018"
$exe="$Pass\build\desktop\bin\Release\net10.0-windows\VALORANT-MVM-Dolly-Trial.exe"
$reg="$Pass\regression-$Tag";New-Item -ItemType Directory -Force $reg|Out-Null
$runs=@(
 @("studio-startup","--verify-studio-startup",""),@("dolly","--verify-dolly",""),@("match-data","--verify-match-data",""),@("timeline","--verify-timeline",""),
 @("overlays","--verify-overlays",""),@("keybinds","--verify-keybinds",""),@("shot-editor","--verify-shot-editor",""),@("shot-editor-gpu","--verify-shot-editor-gpu",""),
 @("cine-project","--verify-cine-project",""),@("capture-loader","--capture-loader",""),@("startup","--verify-startup",""),
 @("cinematic-1","--verify-cinematic-workflow",""),@("cinematic-2","--verify-cinematic-workflow",""),@("cinematic-3","--verify-cinematic-workflow",""),
 @("cinematic-pt","--verify-cinematic-workflow","MVM_EXPORT_PATHTRACE=1;MVM_EXPORT_SPP=8"),@("studio-old","--verify-studio",""),
 @("ak","--verify-ak-coverage",""),@("second-actor","--verify-second-actor",""),@("wallpanel","--verify-wallpanel-normal",""),@("volume-ab","--verify-source-volume",""),
 @("measure.json","--measure-playback",""),
 @("pov-968-own.png","--render-pov","7|462000"),@("pov-world-300000.png","--render-pov","-1|300000"),@("pov-1510-462000.png","--render-pov","8|462000"))
foreach($r in $runs){
 $env=@{};$extra=@()
 if($r[1] -eq "--render-pov"){$extra=$r[2] -split "\|"}else{foreach($kv in ($r[2] -split ";" | Where-Object {$_})){$k,$v=$kv -split "=",2;$env[$k]=$v}}
 $out="$reg\$($r[0])";$args2=@($r[1],$out)+$extra
 $res=& "$Pass\run-app.ps1" -Exe $exe -Arguments $args2 -Env $env -TimeoutMinutes 40
 $verdict=""
 $json=@("$out\verification.json","$out\dolly-verification.json","$out\studio-startup-verification.json","$out\studio-verification.json","$out\match-data-verification.json","$out\timeline-verification.json","$out\overlay-verification.json","$out\keybinds-verification.json","$out\shot-editor-verification.json","$out\cine-project-verification.json","$out\startup-verification.json")|Where-Object{Test-Path $_}|Select-Object -First 1
 if($r[0] -like "*.json"){$json=$out}
 if($json -and (Test-Path $json)){try{$d=Get-Content $json -Raw|ConvertFrom-Json;$n=if($d.Checks -is [array]){@($d.Checks).Count}elseif($d.Checks){$d.Checks}else{""};$verdict="passed=$($d.Passed) checks=$n"}catch{$verdict="json unreadable"}}
 elseif($r[0] -like "*.png"){$verdict=if(Test-Path $out){"png sha=$((Get-FileHash $out).Hash.Substring(0,16))"}else{"no png"}}
 elseif(Test-Path $out){$verdict="files=$((Get-ChildItem $out -Recurse -File).Count)"}
 "{0,-22} {1} {2}" -f $r[0],$res[0],$verdict
 Get-ChildItem (Split-Path $out) -Filter "$($r[0])*error*" -ErrorAction SilentlyContinue|ForEach-Object{"   ERR "+((Get-Content $_.FullName -TotalCount 2) -join ' ')}
 if(Test-Path $out -PathType Container){Get-ChildItem $out -Filter "*error*.txt" -ErrorAction SilentlyContinue|ForEach-Object{"   ERR "+((Get-Content $_.FullName -TotalCount 2) -join ' ')}}
}
