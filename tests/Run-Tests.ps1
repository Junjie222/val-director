# Builds the app and every test runner that needs no game data or GPU, runs them one at a time and prints one line each.
# Usage: ./tests/Run-Tests.ps1 [-Only Timing,Checks] [-SkipBuild] [-SkipApp] [-SkipPython]. Results go to a new folder under test-results.
param([string[]]$Only,[switch]$SkipBuild,[switch]$SkipApp,[switch]$SkipPython,[string]$Results)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
if(!$Results){$Results=Join-Path $repo ('test-results/run-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))}
# The tests compare full paths, so a relative folder is resolved here.
$Results=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Results)
if(Test-Path $Results){throw 'The results folder must be new.'}
New-Item -ItemType Directory $Results|Out-Null
Get-ChildItem Env:MVM_* -ErrorAction SilentlyContinue|ForEach-Object{Remove-Item ('Env:'+$_.Name)}
$env:MVM_OFFSCREEN='1';$framework='net10.0-windows';$app=Join-Path $repo "bin/Release/$framework";$dll=Join-Path $app 'Valorant-Director.dll'
$script:failed=0;$lines=New-Object System.Collections.Generic.List[string]
function Invoke-Tool([string]$Label,[string]$File,[string[]]$Arguments)
{
 # Start-Process keeps native output out of the error stream and always reports the exit code.
 $quoted=$Arguments|ForEach-Object{'"'+$_+'"'};$log=Join-Path $Results "$Label.log"
 $process=Start-Process $File -ArgumentList $quoted -WorkingDirectory $repo -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
 $null=$process.Handle;$process.WaitForExit();return $process.ExitCode
}
function Add-Result([string]$Name,[int]$Code)
{
 $line=if($Code -eq 0){"pass  $Name"}else{$script:failed++;"FAIL  $Name (exit $Code, see $Name.log)"};$lines.Add($line);Write-Host $line
}
function Build([string]$Project,[string]$Label,[string[]]$Properties=@('-p:BuildProjectReferences=false'))
{
 $code=Invoke-Tool "build-$Label" 'dotnet' (@('build',(Join-Path $repo $Project),'-c','Release','--disable-build-servers','-m:1','-p:UseSharedCompilation=false','--nologo')+$Properties)
 if($code -ne 0){Add-Result "build-$Label" $code;return $false};return $true
}
if(!$SkipBuild -and !$SkipApp){if(!(Build 'ValorantDirector.csproj' 'app')){exit 1}}
$python=@("$env:LOCALAPPDATA/Programs/Python/Python312/python.exe","$env:LOCALAPPDATA/Programs/Python/Python313/python.exe","$env:LOCALAPPDATA/Programs/Python/Python311/python.exe")|Where-Object{Test-Path $_}|Select-Object -First 1
if(!$python){$found=Get-Command python -ErrorAction SilentlyContinue;if($found){$python=$found.Source}}
$sha=(Get-FileHash $dll -Algorithm SHA256).Hash.ToLowerInvariant()
function Out-Path([string]$Name){Join-Path $Results $Name}
# Name, framework, argument lists (one run each). The app assembly is loaded from its own build folder.
$classes=Get-ChildItem (Join-Path $repo 'Verification') -Filter *Verification.cs|Where-Object{Select-String -Path $_.FullName -SimpleMatch 'public static IReadOnlyList<string> Run()' -Quiet}|ForEach-Object{$_.BaseName}
$runners=@(
 @{Name='Checks';Runs=@($classes|ForEach-Object{,@($dll,$_,(Out-Path "$_.json"))})},
 @{Name='BoneIntegration';Runs=@(,@('cpu',$dll,$sha,(Out-Path 'bone/tests.json')))},
 @{Name='Timing';Runs=@(,@($dll,(Out-Path 'timing')))},
 @{Name='MediaChecks';Runs=@(,@($dll,(Out-Path 'media')))},
 @{Name='AgentDisplayNames';Runs=@(,@(,$dll))},
 @{Name='WeaponIdentity';Runs=@(,@(,$dll))},
 @{Name='CampathGraph';Runs=@(,@($dll,(Out-Path 'campath-graph.json')))},
 @{Name='RecordedEmitters';Runs=@(,@($dll,(Out-Path 'recorded-emitters.json')))},
 @{Name='TimelineSelection';Runs=@(,@($dll,(Out-Path 'timeline-selection.json')))},
 @{Name='CharacterMaterials';Runs=@(,@(,(Out-Path 'character-materials')))},
 @{Name='GameInstallFinder';Runs=@(,@(,(Out-Path 'game-install-finder')))},
 @{Name='MapPreparation';Runs=@(,@(,(Out-Path 'map-preparation')))},
 @{Name='MappingsTool';Runs=@(,@(,(Out-Path 'mappings-tool')))},
 @{Name='PhotographicEntry';Runs=@(,@($dll,(Join-Path $repo 'App.xaml'),(Out-Path 'photographic-entry')))},
 @{Name='PhotographicExport';Runs=@(,@($dll,(Out-Path 'photographic-export')))},
 @{Name='PhotographicPlate';Runs=@(,@(,(Out-Path 'photographic-plate')))},
 @{Name='PhotographicRender';Runs=@(,@(,(Out-Path 'photographic-render')))},
 @{Name='PhotographicStorage';Runs=@(,@(,(Out-Path 'photographic-storage')))},
 @{Name='PhotographicWorkflow';Runs=@(,@(,(Out-Path 'photographic-workflow')))},
 @{Name='PreparationStorage';Runs=@(,@($dll,(Out-Path 'preparation-storage'),"$python"))},
 @{Name='ProjectCheckpoints';Runs=@(,@(,(Out-Path 'project-checkpoints')))},
 # The parser is built from source for this platform, as Build-ReplayDecoder.ps1 does, so its lock files stay as they are.
 @{Name='ReplayDecoder';Assembly='Replay.Valorant.Tests';Properties=@('-p:RuntimeIdentifier=win-x64','-p:SelfContained=false');Runs=@(,@(,(Out-Path 'replay-decoder')))},
 @{Name='SoundExport';Runs=@(,@(,(Out-Path 'sound-export')))},
 @{Name='ReleaseReadiness';Runs=@(,@(,(Out-Path 'release-readiness')))})
New-Item -ItemType Directory (Out-Path 'bone')|Out-Null
foreach($runner in $runners)
{
 $name=$runner.Name;if($Only -and $Only -notcontains $name){continue}
 $properties=@{};if($runner.Properties){$properties.Properties=$runner.Properties};$assembly=if($runner.Assembly){$runner.Assembly}else{$name}
 if(!$SkipBuild -and !(Build "tests/$name/$name.csproj" $name @properties)){continue}
 $exe=Get-ChildItem (Join-Path $repo "tests/$name/bin/Release") -Recurse -Filter "$assembly.dll"|Where-Object{$_.FullName -notmatch '[\\/]ref[\\/]'}|Select-Object -First 1
 # Runners that start copies of themselves need their own executable, not the shared dotnet host.
 $own=[IO.Path]::ChangeExtension($exe.FullName,'.exe');$file=if(Test-Path $own){$own}else{'dotnet'};$first=if(Test-Path $own){@()}else{@($exe.FullName)}
 $index=0;foreach($run in $runner.Runs){$label=if($name -eq 'Checks'){$run[1]}else{$name};$index++;Add-Result $label (Invoke-Tool $label $file ($first+$run))}
}
if(!$SkipPython -and $python -and (!$Only -or $Only -contains 'Python'))
{
 foreach($folder in 'tests','tools/agentkit','tools/animkit','tools/audiokit','tools/mapkit','tools/photographic','tools/povkit','tools/replaykit','tools/spikekit','tools/vfxkit')
 {
  $label='python-'+($folder -replace '/','-');Add-Result $label (Invoke-Tool $label $python @('-B','-m','unittest','discover','-s',$folder,'-p','test_*.py'))
 }
}
$lines|Set-Content (Out-Path 'summary.txt') -Encoding utf8
Write-Host "$($lines.Count-$script:failed) passed, $script:failed failed. Logs: $Results"
exit ([int]($script:failed -gt 0))
