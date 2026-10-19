# Copied-package acceptance: runs each suite from the copied package's own exe, serially, off-screen, under the machine-wide GPU mutex,
# and writes acceptance.json (Complete/Passed per suite, DLL hash before and after). Usage: .\run-copied-checks.ps1 -Package <dir> -Evidence <new dir>
param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $Evidence){throw 'Use a new evidence directory.'}
New-Item -ItemType Directory -Path $Evidence|Out-Null
$exe=Join-Path $Package 'app\VALORANT-MVM-Dolly-Trial.exe';$dll=Join-Path $Package 'app\VALORANT-MVM-Dolly-Trial.dll';$hash=(Get-FileHash -LiteralPath $dll).Hash.ToLowerInvariant()
$runner='C:\Users\USER\Documents\Codex\2026-10-13\task-5\production-pass-20261018\run-app.ps1';$results=[System.Collections.Generic.List[object]]::new()
function Save-Ledger([bool]$Complete){[pscustomobject]@{Complete=$Complete;Passed=($results|Where-Object{!$_.Passed}).Count -eq 0;Package=$Package;DllSha256=$hash;Results=$results}|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $Evidence 'acceptance.json')}
$suites=@(
 @('studio-layout','--verify-studio-layout','studio-layout'),@('scene-environment','--verify-scene-environment','scene-environment.json'),@('timeline','--verify-timeline','timeline'),
 @('work-area','--verify-work-area','work-area'),@('keybinds','--verify-keybinds','keybinds'),@('composition','--verify-composition','composition.json'),@('cine-project','--verify-cine-project','cine-project'),
 @('abilities','--verify-abilities','abilities.json'),@('studio-polish','--verify-studio-polish','studio-polish'),@('reyna','--verify-reyna','reyna'),@('dolly','--verify-dolly','dolly'),
 @('player-visibility','--verify-player-visibility','player-visibility'),@('animation-studio','--verify-animation-studio','animation-studio'),@('iso-scene','--verify-iso-scene','iso-scene'),@('production','--verify-production','production'),@('native-vfx','--verify-native-vfx','native-vfx'))
foreach($s in $suites){
 $target=Join-Path $Evidence $s[2];$watch=[Diagnostics.Stopwatch]::StartNew();$out=@(& $runner -Exe $exe -Arguments @($s[1],$target) -Env @{MVM_GL_46='1'} -TimeoutMinutes 30)
 $passed=($out|Where-Object{$_ -match '^exit=0 seconds='}).Count -eq 1
 $errors=@(Get-ChildItem $Evidence -Recurse -Filter '*error*.txt' -ErrorAction SilentlyContinue|Where-Object{$_.FullName -like "$target*"});if($errors){$passed=$false}
 if($passed){$reports=if(Test-Path -LiteralPath $target -PathType Container){@(Get-ChildItem -LiteralPath $target -File -Filter '*.json')}else{@(Get-Item -LiteralPath $target)};foreach($f in $reports){$v=Get-Content -LiteralPath $f.FullName -Raw|ConvertFrom-Json;if(($v.PSObject.Properties.Name -contains 'Passed') -and !$v.Passed){$passed=$false}}}
 $results.Add([pscustomobject]@{Name=$s[0];Passed=$passed;Seconds=[math]::Round($watch.Elapsed.TotalSeconds,1);Runner=$out});Save-Ledger $false;"$($s[0]) passed=$passed $out"
}
if((Get-FileHash -LiteralPath $dll).Hash.ToLowerInvariant() -ne $hash){throw 'Candidate DLL changed during acceptance.'}
Save-Ledger $true;"COMPLETE $hash"
