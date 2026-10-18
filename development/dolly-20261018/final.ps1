# Final checks from the copied Dolly package itself: start-up flow, studio editor, camera workflow (3x raster + 1x path-traced export).
$Pass="C:\Users\USER\Documents\Codex\2026-10-13\task-5\dolly-pass-20261018"
$Pkg="C:\Users\USER\Documents\Codex\2026-10-13\task-5\VALORANT-MVM-Cinematic-Handoff-20261018-Dolly"
$exe="$Pkg\app\VALORANT-MVM-Dolly-Trial.exe";$fv="$Pkg\final-verification";New-Item -ItemType Directory $fv|Out-Null
$runs=@(@("studio-startup","--verify-studio-startup",@{}),@("dolly","--verify-dolly",@{}),@("cinematic-workflow-1","--verify-cinematic-workflow",@{}),@("cinematic-workflow-2","--verify-cinematic-workflow",@{}),
 @("cinematic-workflow-3","--verify-cinematic-workflow",@{}),@("cinematic-workflow-pathtraced-export","--verify-cinematic-workflow",@{MVM_EXPORT_PATHTRACE='1';MVM_EXPORT_SPP='8'}))
foreach($r in $runs){
 $out="$fv\$($r[0])";$res=& "$Pass\run-app.ps1" -Exe $exe -Arguments @($r[1],$out) -Env $r[2] -TimeoutMinutes 30
 $json=@("$out\verification.json","$out\dolly-verification.json","$out\studio-startup-verification.json")|Where-Object{Test-Path $_}|Select-Object -First 1
 $v=if($json){$d=Get-Content $json -Raw|ConvertFrom-Json;"passed=$($d.Passed) checks=$(@($d.Checks).Count)"}else{"no result"}
 "{0,-38} {1} {2}" -f $r[0],$res[0],$v
 Get-ChildItem $out -Filter "*error*.txt" -ErrorAction SilentlyContinue|ForEach-Object{"   ERR "+((Get-Content $_.FullName -TotalCount 3) -join ' ')}
}
