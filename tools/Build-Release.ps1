# Makes the release zip of Valorant Director with one command:
#   ./tools/Build-Release.ps1 -OutputDirectory .local/release/try-1 [-MapTools <folder>]
# The zip needs nothing installed: it carries one private .NET runtime and Python for the preparation tools. It holds no game files.
# Nothing is installed, published or uploaded. Works in Windows PowerShell 5.1 and later.
#   -OutputDirectory  new folder inside this checkout's .local. It gets the zip, its .sha256 and the build records.
#   -MapTools         folder made by tools/Build-MapTools.ps1 -SelfContained. Without it the zip has no Prepare map tools, and the app says so.
#   -Exporters        output of tools/Build-Exporters.ps1; the map tools are then made here. Use this or -MapTools.
#   -Tested           with -Exporters: folder with the receipts of tested maps (see Build-MapTools.ps1).
#   -Python           unpacked CPython 3.12 embeddable package. Without it the pinned one is downloaded from python.org.
#   -DotNet           dotnet folder whose newest .NET 10 Desktop Runtime goes into the zip.
#   -PrivateFile      text file with words that must not appear in any file, one per line. Keep it outside the repository.
#   -AllowDirty       build although files in the checkout are not committed. For trying things out.
param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$MapTools,[string]$Exporters,[string]$Tested,[string]$Python,[string]$DotNet="$env:ProgramFiles\dotnet",[string]$PrivateFile,[switch]$AllowDirty)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path;$out=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if(!$out.StartsWith((Join-Path $repo '.local')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Use a new folder inside .local of this checkout.'}
if(Test-Path -LiteralPath $out){throw 'The output folder must be new.'}
if($MapTools -and $Exporters){throw 'Use -MapTools or -Exporters, not both.'}
$revision=(& git -C $repo rev-parse HEAD).Trim();$dirty=[bool](& git -C $repo status --porcelain)
if($dirty -and !$AllowDirty){throw 'The checkout has changes that are not committed. A release is built from a commit; -AllowDirty makes a trial build.'}
[xml]$project=[IO.File]::ReadAllText((Join-Path $repo 'ValorantDirector.csproj'));$version=($project.Project.PropertyGroup|ForEach-Object{$_.Version}|Where-Object{$_})|Select-Object -First 1
if($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$'){throw 'ValorantDirector.csproj has no semantic version number.'}
$infoVersion=($project.Project.PropertyGroup|ForEach-Object{$_.InformationalVersion}|Where-Object{$_})|Select-Object -First 1
if($infoVersion -cne $version){throw "ValorantDirector.csproj <Version> ($version) does not match <InformationalVersion> ($infoVersion)."}
$work=Join-Path $out 'work';New-Item -ItemType Directory $work|Out-Null
function Step([string]$text){Write-Host "== $text"}
# The scripts below end with an exception when something fails; programs are checked by their exit code.
function Assert-Exit([string]$what){if($LASTEXITCODE){throw "$what failed (exit $LASTEXITCODE)."}}

if($Python){$Python=(Resolve-Path -LiteralPath $Python).Path}
else
{
 Step 'Python for the preparation tools'
 $package=Join-Path $work 'python-embed.zip';$ProgressPreference='SilentlyContinue';[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
 Invoke-WebRequest 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip' -OutFile $package -UseBasicParsing
 if((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3'){throw 'The Python download is not the pinned file.'}
 $Python=Join-Path $work 'python';Expand-Archive -LiteralPath $package -DestinationPath $Python
}
$interpreter=Join-Path $Python 'python.exe'

Step 'Replay decoder'
# The decoder sits in replay-tools/decoder and starts on the one runtime of the zip.
& (Join-Path $PSScriptRoot 'Build-ReplayDecoder.ps1') -OutputDirectory (Join-Path $work 'decoder') -RuntimePath '../../map-tools/dotnet'

Step 'Replay preparation tools'
& $interpreter -B (Join-Path $PSScriptRoot 'replaykit/package_preparation_tools.py') --out (Join-Path $work 'replay-tools') --decoder-dir (Join-Path $work 'decoder/publish') --python-dir $Python --workspace-root $repo
Assert-Exit 'Packing the replay preparation tools'

if($Exporters)
{
 Step 'Map tools'
 $MapTools=Join-Path $work 'map-tools';$more=@{};if($Tested){$more.Tested=$Tested}
 & (Join-Path $PSScriptRoot 'Build-MapTools.ps1') -OutputDirectory $MapTools -Exporters $Exporters -Python $Python -SelfContained -DotNet $DotNet @more
}
elseif(!$MapTools){Step 'No map tools were given: Prepare map will say that this copy has none'}

Step 'App'
$more=@{};if($MapTools){$more.MapTools=(Resolve-Path -LiteralPath $MapTools).Path}
& (Join-Path $PSScriptRoot 'Build-Prealpha.ps1') -OutputDirectory (Join-Path $out 'candidate') -PreparationBundle (Join-Path $work 'replay-tools') -DecoderBuildReceipt (Join-Path $work 'decoder/build-receipt.json') -Runtime $DotNet @more
$app=Join-Path $out 'candidate/app'
$start=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'release/START-HERE.txt')).Replace('{version}',$version).Replace('{revision}',$revision)
[IO.File]::WriteAllText((Join-Path $app 'START-HERE.txt'),($start -replace "`r?`n","`r`n"),(New-Object Text.UTF8Encoding $false))

Step 'Check and zip'
$zip=Join-Path $out "Valorant-Director-$version-win-x64.zip"
# Names of this PC and its folders must not be in any file. The usual names of build machines are ordinary words.
$private=@($repo,$env:USERPROFILE);foreach($word in $env:USERNAME,$env:COMPUTERNAME){if($word -and $word.Length -ge 5 -and $word -notmatch '^(runner|runneradmin|admin|administrator|user)$'){$private+=$word}}
$arguments=@('-B',(Join-Path $PSScriptRoot 'release/check_release.py'),'zip',$app,'--out',$zip,'--version',$version,'--revision',$(if($dirty){"$revision+changes"}else{$revision}));foreach($word in $private){$arguments+=@('--private',$word)}
if($PrivateFile){$arguments+=@('--private-file',(Resolve-Path -LiteralPath $PrivateFile).Path)}
& $interpreter @arguments
Assert-Exit 'The content check'
$sha=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant();[IO.File]::WriteAllText("$zip.sha256","$sha  $(Split-Path $zip -Leaf)`n")
$sizes=Get-ChildItem -LiteralPath $app -Recurse -File|Measure-Object Length -Sum
Write-Host ("{0}`n{1:n1} MB zipped, {2:n1} MB in {3} files unpacked, SHA-256 {4}" -f $zip,((Get-Item -LiteralPath $zip).Length/1MB),($sizes.Sum/1MB),$sizes.Count,$sha)
if($dirty){Write-Host 'Trial build: the checkout has changes that are not committed.'}
