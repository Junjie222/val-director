# Development loop for the native-VFX pass: stage canonical source, build the mirror, then run each named check serially through
# the machine-wide GPU mutex, off-screen. Usage: .\dev-run.ps1 -Tag r2 -Checks studio-layout,scene-environment,studio-polish
param([Parameter(Mandatory)][string]$Tag,[string[]]$Checks=@(),[switch]$NoBuild)
$ErrorActionPreference='Stop'
$P=$PSScriptRoot;$exe="$P\build\desktop\bin\Release\net10.0-windows\VALORANT-MVM-Dolly-Trial.exe";$run='C:\Users\USER\Documents\Codex\2026-10-13\task-5\production-pass-20261018\run-app.ps1'
if(-not $NoBuild){
 & "$env:LOCALAPPDATA\Programs\Python\Python312\python.exe" -B "$P\prepare-build.py" | Out-Null
 Push-Location "$P\build\desktop";try{$out=dotnet build ValorantMvm.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false -v:q -nologo 2>&1}finally{Pop-Location}
 $errors=$out|Select-String -Pattern ' error '|ForEach-Object{$_.Line}|Sort-Object -Unique;if($errors){$errors|Select-Object -First 20;throw 'Build failed.'};'build ok'
}
$root="$P\dev-checks\$Tag";New-Item -ItemType Directory -Force $root|Out-Null
$map=@{'studio-layout'=@('--verify-studio-layout','layout');'scene-environment'=@('--verify-scene-environment','scene.json');'studio-polish'=@('--verify-studio-polish','polish');'iso-scene'=@('--verify-iso-scene','iso-scene');'dolly'=@('--verify-dolly','dolly');'timeline'=@('--verify-timeline','timeline');'work-area'=@('--verify-work-area','work-area.json');'keybinds'=@('--verify-keybinds','keybinds');'composition'=@('--verify-composition','composition.json');'production'=@('--verify-production','production');'animation-studio'=@('--verify-animation-studio','animation-studio');'cine-project'=@('--verify-cine-project','cine-project');'player-visibility'=@('--verify-player-visibility','player-visibility');'abilities'=@('--verify-abilities','abilities.json');'reyna'=@('--verify-reyna','reyna');'ui-capture'=@('--capture-studio','ui');'native-vfx'=@('--verify-native-vfx','native-vfx');'native-gallery'=@('--capture-native-gallery','gallery')}
foreach($c in $Checks){
 $spec=$map[$c];if(-not $spec){throw "Unknown check $c"}
 $target=Join-Path $root $spec[1];$res=& $run -Exe $exe -Arguments @($spec[0],$target) -Env @{MVM_GL_46='1'} -TimeoutMinutes 30
 $err=@(Get-ChildItem $root -Recurse -Filter '*error*.txt' -ErrorAction SilentlyContinue|Where-Object{$_.FullName -like "$target*"})
 "$c $res"+$(if($err){' FAILED'}else{''})
 foreach($e in $err){Get-Content $e.FullName|Select-Object -First 4}
}
