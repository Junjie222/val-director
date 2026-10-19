# Runs agent export jobs one at a time through run-locked.ps1 (machine-wide mutex; refuses while VALORANT runs). Each job writes a new
# folder export-agents\<job-name>; existing folders are skipped (never overwritten). Usage: .\run-exports.ps1 -Jobs agent-assets-Vampire,agent-assets-Hunter | -All [-Prefix agent-assets-]
param([string[]]$Jobs=@(),[switch]$All,[string]$Prefix='agent-assets-',[int]$TimeoutMinutes=120)
$ErrorActionPreference='Stop'
$P=$PSScriptRoot;$T=Split-Path $P -Parent
$exe=if($Prefix -eq 'agent-assets-'){"$P\AgentAssetExport\bin\Release\net10.0\AgentAssetExport.exe"}else{"$P\AgentAssetExport\bin-plus\AgentAssetExport.exe"};$runner="$T\bodies-pass-20261018\run-locked.ps1"
if($All){$Jobs=Get-ChildItem "$P\jobs" -Filter "$Prefix*.json"|ForEach-Object{$_.BaseName}}
New-Item -ItemType Directory -Force "$P\export-agents"|Out-Null
foreach($j in $Jobs){
 $out="$P\export-agents\$j";if(Test-Path $out){"skip $j (exists)";continue}
 $res=& $runner -Exe $exe -Arguments @("$T\approved-fmodel\bundle",'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks',"$T\mapping-trial\VALORANT_13.06_format4_no_version_metadata.usmap","$P\jobs\$j.json",$out) -TimeoutMinutes $TimeoutMinutes
 "$j :: "+(($res|Select-Object -First 1))+" :: "+(($res|Where-Object{$_ -match '^items '})|Select-Object -Last 1)
}
"DONE"
