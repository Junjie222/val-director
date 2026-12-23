# Runs the map tools check of Build-Prealpha.ps1 on a folder made here from stand-in files. Builds nothing.
param([string]$Work=(Join-Path ([IO.Path]::GetTempPath()) ('map-tools-check-'+[Guid]::NewGuid().ToString('N'))))
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot '../../tools/Build-Prealpha.ps1';$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors);if($errors.Count){throw ($errors|Out-String)}
$helper=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Assert-ReceiptFiles'},$true)
$list=$ast.Find({param($n) $n -is [Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq '$prohibited'},$true)
$check=$ast.Find({param($n) $n -is [Management.Automation.Language.IfStatementAst] -and $n.Clauses[0].Item1.Extent.Text -eq '$MapTools' -and $n.Extent.Text -match 'mapManifest'},$true)
if(!$helper -or !$list -or !$check){throw 'The map tools check is missing.'}
$tools=(Resolve-Path (Join-Path $PSScriptRoot '../../tools')).Path
. ([scriptblock]::Create($helper.Extent.Text));. ([scriptblock]::Create($list.Extent.Text))
$body=[scriptblock]::Create('param($MapTools,$SelfContained,$prohibited);'+$check.Extent.Text.Replace('$PSScriptRoot','$tools')+';$mapManifest.version')
function Make([string]$name,[scriptblock]$change){
 $root=Join-Path $Work $name;New-Item -ItemType Directory (Join-Path $root 'scripts')|Out-Null
 Copy-Item (Join-Path $tools 'installed_native_build_scan.py') (Join-Path $root 'scripts');[IO.File]::WriteAllText((Join-Path $root 'LICENSE'),'licence')
 $files=@(Get-ChildItem $root -Recurse -File|ForEach-Object{[ordered]@{path=$_.FullName.Substring($root.Length+1).Replace('\','/');sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$_.Length}})
 $manifest=@{schema='mvm-map-preparation-tools-1';version='stand-in';self_contained=$false;files=$files}
 & $change $root $manifest
 [IO.File]::WriteAllText((Join-Path $root 'preparation-tools.json'),($manifest|ConvertTo-Json -Depth 5));return $root
}
$passed=0
if((& $body (Make 'good' {}) $false $prohibited) -ne 'stand-in'){throw 'Good map tools were refused.'};$passed++
$cases=[ordered]@{
 'both carry the runtime'={param($r,$m) $m.self_contained=$true}
 'Invalid map tools manifest'={param($r,$m) $m.schema='other'}
 'does not match receipt'={param($r,$m) [IO.File]::WriteAllText((Join-Path $r 'LICENSE'),'changed')}
 'not in their list'={param($r,$m) [IO.File]::WriteAllText((Join-Path $r 'extra.dll'),'x')}
 'cannot be shipped'={param($r,$m) $f=Join-Path $r 'a.usmap';[IO.File]::WriteAllText($f,'x');$m.files+=[ordered]@{path='a.usmap';sha256=(Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant();bytes=1}}
 'do not match current source'={param($r,$m) $f=Join-Path $r 'scripts/installed_native_build_scan.py';[IO.File]::AppendAllText($f,'#');($m.files|Where-Object{$_.path -like '*.py'}).sha256=(Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant()}
}
$n=0;foreach($case in $cases.GetEnumerator()){$n++;$message='';$root=Make "bad-$n" $case.Value;try{$null=& $body $root $false $prohibited}catch{$message=$_.Exception.Message};if($message -notlike "*$($case.Key)*"){throw "Expected '$($case.Key)', got '$message'."};$passed++}
"Map tools check: $passed checks passed."
