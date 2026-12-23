# Starts a release zip the way a stranger's PC would, and refuses it when anything of this PC is needed.
#   ./tests/Release/Test-CleanMachine.ps1 -Zip <release.zip> -Results <new folder> [-Replay <file.vrf> [-ReplaySeconds 600]]
# It unpacks into a folder with spaces and non-English letters, marks every file as downloaded from the internet, gives the app an empty
# user profile and a PATH with Windows only, and removes every MVM_, DOTNET_ and PYTHON variable. Then it checks:
#   1. the zip against its .sha256 and its file list, and that the content check accepts the unpacked files;
#   2. app, replay decoder and bundled Python run from the unpacked folder, on the runtime inside it;
#   3. an ordinary start stays open and leaves no crash report;
#   4. --check-start pictures Home, Play yourself, Setup and Prepare map (look at them: this script cannot judge a picture);
#   5. no file the app loaded, and nothing it wrote, points outside Windows, the unpacked folder and the empty profile.
# The app stays off-screen. Without -NeedsGraphics a PC with no OpenGL 4.6 (a build server) passes when Home says so.
# What this cannot copy: another Windows version, another graphics card, SmartScreen's own window, a PC without VALORANT.
param([Parameter(Mandatory=$true)][string]$Zip,[Parameter(Mandatory=$true)][string]$Results,[string]$Replay,[int]$ReplaySeconds=20,[switch]$NeedsGraphics,[string]$WorkRoot=[IO.Path]::GetTempPath(),[switch]$Keep)
$ErrorActionPreference='Stop'
function Full([string]$path){$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path)}
$Zip=(Resolve-Path -LiteralPath $Zip).Path;$Results=Full $Results;if(Test-Path -LiteralPath $Results){throw 'The results folder must be new.'};New-Item -ItemType Directory $Results|Out-Null
$passed=New-Object System.Collections.Generic.List[string]
function Check([bool]$ok,[string]$what){if(!$ok){throw "FAILED: $what"};$passed.Add($what);Write-Host "ok  $what"}
# Letters outside every single-byte Windows code page together: u-umlaut, Polish l, Cyrillic, Japanese. Written as codes so this file stays ASCII.
$odd=-join(0xFC,0x142,0x416,0x65E5|ForEach-Object{[char]$_})
$work=Join-Path $WorkRoot ("vd clean $odd "+[Guid]::NewGuid().ToString('N').Substring(0,6));$place=Join-Path $work 'My Games & Tools';$user=Join-Path $work 'Some One'
New-Item -ItemType Directory $place,"$user\AppData\Local\Temp","$user\AppData\Roaming","$user\Documents","$user\Desktop"|Out-Null
$app=Join-Path $place 'Valorant Director'

# ---------- 1: the zip ----------
$sha=(Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
if(Test-Path -LiteralPath "$Zip.sha256"){Check (([IO.File]::ReadAllText("$Zip.sha256") -split '\s+')[0] -eq $sha) 'The zip matches its .sha256 file'}
Add-Type -AssemblyName System.IO.Compression.FileSystem;[IO.Compression.ZipFile]::ExtractToDirectory($Zip,$place)
Check (@(Get-ChildItem -LiteralPath $place).Count -eq 1 -and (Test-Path -LiteralPath "$app\Valorant-Director.exe")) 'The zip holds one folder with the app in it'
$list=[IO.File]::ReadAllText("$app\release-files.json")|ConvertFrom-Json;$found=@(Get-ChildItem -LiteralPath $app -Recurse -File -Force)
Check ($found.Count -eq @($list.files).Count+1) "The file list names every file ($($found.Count) with the list itself)"
$wrong=@($list.files|Where-Object{(Get-FileHash -LiteralPath (Join-Path $app $_.path) -Algorithm SHA256).Hash -ne $_.sha256});Check ($wrong.Count -eq 0) 'Every unpacked file has its listed SHA-256'
# What Explorer does to files from a downloaded zip.
foreach($file in $found){Set-Content -LiteralPath $file.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" -Encoding ASCII}

# ---------- the environment of a stranger ----------
$system=[Environment]::GetFolderPath('System');$windows=[Environment]::GetFolderPath('Windows')
$clean=@{};foreach($name in 'SystemRoot','SystemDrive','windir','ComSpec','PATHEXT','OS','PROCESSOR_ARCHITECTURE','PROCESSOR_IDENTIFIER','PROCESSOR_LEVEL','PROCESSOR_REVISION','NUMBER_OF_PROCESSORS','ProgramData','ALLUSERSPROFILE','ProgramFiles','ProgramFiles(x86)','ProgramW6432','CommonProgramFiles','CommonProgramFiles(x86)','CommonProgramW6432','PUBLIC'){$value=[Environment]::GetEnvironmentVariable($name);if($value){$clean[$name]=$value}}
$clean['PATH']="$system;$windows;$system\Wbem;$system\WindowsPowerShell\v1.0";$clean['USERNAME']='someone';$clean['USERPROFILE']=$user;$clean['HOMEDRIVE']=$user.Substring(0,2);$clean['HOMEPATH']=$user.Substring(2)
$clean['LOCALAPPDATA']="$user\AppData\Local";$clean['APPDATA']="$user\AppData\Roaming";$clean['TEMP']="$user\AppData\Local\Temp";$clean['TMP']=$clean['TEMP'];$clean['MVM_OFFSCREEN']='1'
function Start-Clean([string]$file,[string]$arguments,[hashtable]$more=@{},[string]$log)
{
 $info=New-Object Diagnostics.ProcessStartInfo $file,$arguments;$info.UseShellExecute=$false;$info.CreateNoWindow=$true;$info.WorkingDirectory=$system
 if($log){$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true}
 $info.EnvironmentVariables.Clear();foreach($set in $clean,$more){foreach($key in $set.Keys){$info.EnvironmentVariables[$key]=[string]$set[$key]}}
 return [Diagnostics.Process]::Start($info)
}
function Invoke-Clean([string]$file,[string]$arguments,[hashtable]$more=@{},[int]$seconds=60)
{
 $process=Start-Clean $file $arguments $more 'yes';$out=$process.StandardOutput.ReadToEndAsync();$bad=$process.StandardError.ReadToEndAsync()
 if(!$process.WaitForExit($seconds*1000)){$process.Kill();throw "FAILED: $file did not end in $seconds s"};$process.WaitForExit()
 return [pscustomobject]@{Code=$process.ExitCode;Text=($out.Result+$bad.Result)}
}
$runtime=Join-Path $app 'map-tools\dotnet';$home_=Join-Path $user 'AppData\Local\VALORANT Movie Maker'
function Uses-OwnRuntime([string]$trace){(Test-Path -LiteralPath $trace) -and [IO.File]::ReadAllText($trace).Contains("Resolved fxr [$runtime\host\fxr\")}
$ok=$false
try
{
 # ---------- 2: programs ----------
 $python=Join-Path $app 'replay-tools\python\python.exe'
 $run=Invoke-Clean $python '-c "import sys,json,hashlib,zlib,ctypes;print(ascii(sys.prefix),ascii(sys.path))"';Check ($run.Code -eq 0 -and $run.Text -notmatch 'site-packages') 'The bundled Python starts and sees no other Python'
 $run=Invoke-Clean $python "-B `"$app\replay-tools\prepare_replay.py`" --help";Check ($run.Code -eq 0) 'The replay preparation script loads'
 $run=Invoke-Clean "$app\replay-tools\decoder\BoundedReplayDecoder.exe" '' @{COREHOST_TRACE='1';COREHOST_TRACEFILE="$user\decoder.trace"};Check (Uses-OwnRuntime "$user\decoder.trace") 'The replay decoder starts on the runtime in the zip'
 $run=Invoke-Clean $python "-B `"$PSScriptRoot\..\..\tools\release\check_release.py`" check `"$app`"";Check ($run.Code -eq 0) 'The content check accepts the unpacked files'

 # ---------- 3: an ordinary start ----------
 if($Replay){$demos="$user\AppData\Local\VALORANT\Saved\Demos";New-Item -ItemType Directory $demos|Out-Null;Copy-Item -LiteralPath (Resolve-Path -LiteralPath $Replay).Path -Destination (Join-Path $demos '00000000-0000-0000-0000-000000000000.vrf')}
 $start=Start-Clean "$app\Valorant-Director.exe" '' @{COREHOST_TRACE='1';COREHOST_TRACEFILE="$user\app.trace"}
 $stays=!$start.WaitForExit(12000);if($stays){$start.Kill();$start.WaitForExit()}
 Check $stays 'An ordinary start is still open after 12 seconds';Check (Uses-OwnRuntime "$user\app.trace") 'The app starts on the runtime in the zip'
 Check (@(Get-ChildItem -LiteralPath $user -Recurse -File -ErrorAction SilentlyContinue|Where-Object{$_.FullName -match '\\crash'}).Count -eq 0) 'No crash report was written'

 # ---------- 4: pictures ----------
 $watch=[Diagnostics.Stopwatch]::StartNew();$checkFolder=Join-Path $user 'start check'
 $check=Start-Clean "$app\Valorant-Director.exe" ("--check-start `"$checkFolder`" "+$(if($Replay){$ReplaySeconds}else{4}))
 if(!$check.WaitForExit(120000+1000*$ReplaySeconds)){$check.Kill();throw 'FAILED: --check-start did not end in time'}
 if($check.ExitCode){$why=if(Test-Path -LiteralPath "$checkFolder.error.txt"){[IO.File]::ReadAllText("$checkFolder.error.txt")}else{'no message'};throw "FAILED: --check-start ended with $($check.ExitCode): $why"}
 Copy-Item -LiteralPath $checkFolder -Destination (Join-Path $Results 'start') -Recurse;$report=[IO.File]::ReadAllText("$checkFolder\start-check.json")|ConvertFrom-Json
 Check ($report.Pages.home.PageName -eq 'home' -and !$report.Pages.home.ErrorText) "Home opens with no error ($([math]::Round($watch.Elapsed.TotalSeconds)) s for the whole check)"
 Check (@($report.Replays).Count -eq 0 -or !(@($report.Replays|Where-Object{$_.Present}).Count)) 'No replay comes with the app'
 Check (!$report.Pages.home.NewProjectEnabled) 'New project waits for a replay that is ready'
 if($Replay){Check (@($report.Pages.home.Demos).Count -eq 1 -and $report.Pages.home.Demos[0].UnsupportedReason) "The replay in the Demos folder is listed and says what it needs: $($report.Pages.home.Demos[0].UnsupportedReason)"}
 else{Check (@($report.Pages.home.Demos).Count -eq 0) 'No demo is listed that is not there'}
 Check ($report.Pages.'play-yourself'.PlayStatusText -match 'not included') 'Play yourself says that Strafe Studio is not included'
 $notices=@($report.Pages.home.Notices|ForEach-Object{$_.Id});Check ($notices -notcontains 'files' -and $notices -notcontains 'folder' -and $notices -notcontains 'output') "Home reports nothing wrong with the copy itself (notices: $(if($notices){$notices -join ', '}else{'none'}))"
 if($NeedsGraphics -or $report.Graphics.Supported){Check ($report.Graphics.Supported -and $notices -notcontains 'opengl') "OpenGL works: $($report.Graphics.Renderer)"}else{Check ($notices -contains 'opengl') 'Without OpenGL 4.6, Home says so'}
 $ready=@{};foreach($item in $report.Pages.setup){$ready[$item.Feature]=$item.State};Check ($ready['Replay preparation'] -eq 'Ready' -and $ready['Preparation workspace'] -eq 'Ready') 'Setup finds the replay tools and a place to work'
 $hasMaps=Test-Path -LiteralPath "$app\map-tools\preparation-tools.json"
 if($hasMaps){Check (@($report.Pages.setup|Where-Object{$_.Feature -eq 'Map preparation' -and ($_.State -eq 'Ready' -or $_.Explanation -match 'not found on this PC')}).Count -eq 1) 'Setup accepts the map tools'}

 # ---------- 5: nothing from this PC ----------
 $allowed=@("$app\","$user\","$windows\","$env:ProgramFiles\WindowsApps\","$env:ProgramData\")
 Check ([IO.Path]::GetFullPath($report.Runtime).StartsWith("$runtime\",[StringComparison]::OrdinalIgnoreCase)) 'The app runs on .NET from its own folder'
 # Graphics drivers, overlays and input methods load their own files into every program; the app cannot name them.
 $foreign=@($report.Modules|Where-Object{$file=$_;!($allowed|Where-Object{$file.StartsWith($_,[StringComparison]::OrdinalIgnoreCase)})});$foreign|Set-Content (Join-Path $Results 'other-programs-in-the-process.txt') -Encoding utf8
 Check (@($foreign|Where-Object{$_ -match 'dotnet|python|valorant|director|OpenTK|SharpGLTF|\\Documents\\|\\\.local\\|\\bin\\Release\\'}).Count -eq 0) "No library of this PC's tools was loaded ($($foreign.Count) files of drivers and overlays, listed in the results)"
 foreach($folder in $report.Folders.PSObject.Properties){Check ($folder.Value -and ([string]$folder.Value).StartsWith("$user\",[StringComparison]::OrdinalIgnoreCase)) "Folder $($folder.Name) is in the new profile"}
 # The real profile and this checkout must not be named in anything the app wrote.
 $names=@([Environment]::GetEnvironmentVariable('USERPROFILE'),(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path)|Where-Object{$_ -and !$work.StartsWith($_,[StringComparison]::OrdinalIgnoreCase)}
 if($work.StartsWith($env:USERPROFILE,[StringComparison]::OrdinalIgnoreCase)){Write-Host 'note: the work folder is inside the real profile, so only the checkout path is searched for. Use -WorkRoot to search for both.'}
 $texts=@(Get-ChildItem -LiteralPath $user -Recurse -File|Where-Object{$_.Extension -in '.json','.txt','.log','.jsonl','.mvmcine' -and $_.Length -lt 20MB});$hits=@($texts|Where-Object{$text=[IO.File]::ReadAllText($_.FullName).Replace('\\','\');@($names|Where-Object{$text.IndexOf($_,[StringComparison]::OrdinalIgnoreCase) -ge 0}).Count -gt 0})
 Check ($hits.Count -eq 0) "None of the $($texts.Count) files it wrote names this PC's folders"
 $changed=@($list.files|Where-Object{$file=Get-Item -LiteralPath (Join-Path $app $_.path) -ErrorAction SilentlyContinue;!$file -or $file.Length -ne $_.bytes});Check ($changed.Count -eq 0 -and @(Get-ChildItem -LiteralPath $app -Recurse -File -Force).Count -eq $found.Count) 'The app folder is unchanged after use'
 $ok=$true
}
finally
{
 $passed|Set-Content (Join-Path $Results 'passed.txt') -Encoding utf8
 [ordered]@{schema='valorant-director-clean-test-1';passed=$ok;zip=(Split-Path $Zip -Leaf);sha256=$sha;version=$list.version;source_revision=$list.source_revision;checks=$passed;unpacked_to='a new folder with spaces and non-English letters'}|ConvertTo-Json -Depth 4|Set-Content (Join-Path $Results 'clean-test.json') -Encoding utf8
 if($Keep){Write-Host "Kept: $work"}else{try{[IO.Directory]::Delete("\\?\$work",$true)}catch{Write-Host "Could not remove $work`: $($_.Exception.Message)"}}
}
Write-Host "$($passed.Count) checks passed. Look at the pictures in $(Join-Path $Results 'start')."
