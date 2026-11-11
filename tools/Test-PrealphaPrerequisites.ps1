#requires -Version 7.0
<#
.SYNOPSIS
Inspect a local pre-alpha package without preparing data or launching software.
.DESCRIPTION
Writes JSON to stdout. A successful exit means the diagnostic ran, not that a
replay is supported. No archives are parsed and asset payload hashes are not verified.
.EXAMPLE
./Test-PrealphaPrerequisites.ps1 -AppRoot ./app -GameRoot 'C:/Riot Games/VALORANT/live'
.EXAMPLE
./Test-PrealphaPrerequisites.ps1 -AppRoot ./app -AssetRoot ./my-packs -ReplayBuild '13.09'
Use output redirection if you choose to save the report; the script itself writes no files.
#>
param(
 [Parameter(Mandatory=$true)][string]$AppRoot,
 [string[]]$AssetRoot=@(),
 [string]$GameRoot,
 [string]$ReplayBuild
)
$ErrorActionPreference='Stop'
function No-Link([string]$path){
 try{$item=Get-Item -LiteralPath $path -Force -ErrorAction Stop}catch{throw 'Required path is missing or unreadable.'}
 while($null -ne $item){
  if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Reparse-point paths are not inspected.'}
  $item=if($item -is [IO.DirectoryInfo]){$item.Parent}else{$item.Directory}
 }
}
function Read-Json([string]$path,[int]$limit=4194304){
 No-Link $path
 $stream=[IO.File]::OpenRead($path)
 try{
  if($stream.Length -gt $limit){throw 'JSON byte limit exceeded.'}
  $bytes=[byte[]]::new($limit+1);$count=0
  while($count -lt $bytes.Length){$n=$stream.Read($bytes,$count,$bytes.Length-$count);if(!$n){break};$count+=$n}
  if($count -gt $limit){throw 'JSON byte limit exceeded.'}
  return ([Text.Encoding]::UTF8.GetString($bytes,0,$count).TrimStart([char]0xfeff)|ConvertFrom-Json -AsHashtable)
 }finally{$stream.Dispose()}
}
function Inside([string]$root,[string]$relative){
 if([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative)){throw 'Expected a nonempty relative path.'}
 $path=[IO.Path]::GetFullPath((Join-Path $root $relative))
 if(-not $path.StartsWith($root.TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Path escapes its manifest directory.'}
 return $path
}
$root=[IO.Path]::GetFullPath($AppRoot)
if(!(Test-Path -LiteralPath $root -PathType Container)){throw 'AppRoot must be an existing directory.'}
No-Link $root
$blockers=[Collections.Generic.List[string]]::new()
$warnings=[Collections.Generic.List[string]]::new()
$bundle=[ordered]@{status='missing';checked_files=0;portable=$false;version=$null;error=$null}
$toolRoot=Join-Path $root 'replay-tools'
$manifestPath=Join-Path $toolRoot 'preparation-tools.json'
try{
 if(!(Test-Path -LiteralPath $manifestPath -PathType Leaf)){throw 'Preparation manifest is missing.'}
 $m=Read-Json $manifestPath 262144
 if($m.schema -ne 'mvm-replay-preparation-tools-1' -or $m.files -isnot [array] -or $m.files.Count -lt 1 -or $m.files.Count -gt 4096){throw 'Preparation schema or dependency list is invalid.'}
 $dependencyPaths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
 foreach($pin in @($m.files)){if(!$dependencyPaths.Add((Inside $toolRoot $pin.path))){throw 'Duplicate dependency paths are not permitted.'}}
 $seen=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
 $total=0L
 foreach($pin in @($m.python,$m.worker,$m.decoder)+@($m.files)){
  if(!$pin -or $pin.sha256 -notmatch '^[0-9a-fA-F]{64}$'){throw 'A required tool hash pin is invalid.'}
  $p=Inside $toolRoot $pin.path
  if($seen.ContainsKey($p)){if($seen[$p] -ne $pin.sha256){throw 'Conflicting dependency pins.'};continue}
  $seen.Add($p,$pin.sha256)
  No-Link $p
  $file=Get-Item -LiteralPath $p
  if($file.PSIsContainer){throw 'A tool dependency is not a file.'}
  $total+=$file.Length
  if($file.Length -gt 536870912 -or $total -gt 2147483648){throw 'Tool verification byte budget exceeded.'}
  $beforeLength=$file.Length;$beforeTime=$file.LastWriteTimeUtc
  if((Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash -ne $pin.sha256){throw 'A preparation dependency hash does not match.'}
  $file.Refresh();if($file.Length -ne $beforeLength -or $file.LastWriteTimeUtc -ne $beforeTime){throw 'A preparation dependency changed during inspection.'}
 }
 $bundle.status='pins_verified';$bundle.checked_files=$seen.Count;$bundle.portable=$true;$bundle.version=$m.version
}catch{if(Test-Path -LiteralPath $manifestPath -PathType Leaf){$bundle.status='invalid'};$bundle.error='Preparation manifest or dependency check failed: '+$_.Exception.GetType().Name;$blockers.Add('The complete portable preparation bundle is missing or invalid.')}

# Match the app's bounded manifest discovery. Explicit roots are only inspected;
# their presence here is not proof that the current app accepts their contents.
$roots=@((Join-Path $root 'packs'),$root)+@($AssetRoot)
$assetRows=[Collections.Generic.List[object]]::new();$manifestSeen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$directorySeen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$queue=[Collections.Generic.Queue[object]]::new()
foreach($value in $roots){
 $path=[IO.Path]::GetFullPath($value)
 if(Test-Path -LiteralPath $path -PathType Container){$queue.Enqueue(@{path=$path;depth=0})}
}
$visited=0
while($queue.Count){
 $entry=$queue.Dequeue();if(!$directorySeen.Add($entry.path)){continue}
 if(++$visited -gt 4096){$warnings.Add('Manifest scan directory limit reached; inventory is incomplete.');break}
 try{No-Link $entry.path;$children=@(Get-ChildItem -LiteralPath $entry.path -Force -ErrorAction Stop)}catch{$warnings.Add('An asset directory was inaccessible or linked.');continue}
 foreach($item in $children){
  if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){continue}
  if($item.PSIsContainer){
   if($entry.depth -lt 6 -and $item.Name -notin @('replay-tools','bin','obj','.git','.local','.worktrees','prepared-replays')){$queue.Enqueue(@{path=$item.FullName;depth=$entry.depth+1})}
   continue
  }
  if($item.Name -notin @('map-manifest.json','agents-manifest.json','players-manifest.json','pov-manifest.json','global-manifest.json') -or !$manifestSeen.Add($item.FullName)){continue}
  if($assetRows.Count -ge 2048){$warnings.Add('Manifest scan file limit reached; inventory is incomplete.');$queue.Clear();break}
  $row=[ordered]@{kind='unknown';name=$item.Name;schema=$null;status='unreadable';replay_builds=@();body_codes=@();pov_codes=@();missing_references=0;invalid_references=0;note='Candidate only; payload hashes, parser compatibility and rendering are not verified.'}
  try{
   $j=Read-Json $item.FullName;$row.schema=$j.schema
   $row.replay_builds=@(if($j.replay_builds){$j.replay_builds}elseif($j.native_compatibility.replay_builds){$j.native_compatibility.replay_builds})
   $references=[Collections.Generic.List[object]]::new()
   function Collect-Refs($value,[int]$depth){
    if($depth -gt 32){throw 'Asset reference nesting limit exceeded.'}
    if($value -is [Collections.IDictionary]){
     if($value.Contains('file')){$references.Add($value);return}
     foreach($key in $value.Keys){if($key -notin @('source','tools','layer_sources','derived_layers')){Collect-Refs $value[$key] ($depth+1)}}
    }elseif($value -is [array]){foreach($v in $value){Collect-Refs $v ($depth+1)}}
   }
   switch($j.schema){
    'mvm-map-pack-1'{$row.kind='map';$row.name=$j.codename;if(!$j.scene -or $j.placeholder){throw 'Map lacks a real scene.'};Collect-Refs $j.scene 0;Collect-Refs $j.layers 0}
    'mvm-agent-pack-1'{$row.kind='agents';if($j.players -isnot [array] -or $j.pov -isnot [array]){throw 'Agent role arrays are absent.'};$row.body_codes=@($j.players|ForEach-Object{$_.code});$row.pov_codes=@($j.pov|ForEach-Object{$_.code});Collect-Refs $j.players 0;Collect-Refs $j.pov 0}
    'mvm-player-assets-1'{$row.kind='bodies';$row.body_codes=@($j.agents|ForEach-Object{$_.code});Collect-Refs $j.agents 0}
    'mvm-pov-rigs-1'{$row.kind='pov';$row.pov_codes=@($j.agents|ForEach-Object{$_.code});Collect-Refs $j.agents 0}
    'mvm-global-assets-1'{$row.kind='global';Collect-Refs $j 0}
    default{throw 'Unrecognized asset manifest schema.'}
   }
   if($references.Count -gt 32768){throw 'Asset reference count limit exceeded.'}
   foreach($reference in $references){
    try{$path=Inside $item.DirectoryName $reference.file;if(!(Test-Path -LiteralPath $path -PathType Leaf)){$row.missing_references++}else{No-Link $path}}
    catch{$row.invalid_references++}
   }
   $row.status=if($row.missing_references -or $row.invalid_references){'incomplete'}else{'candidate_present'}
  }catch{$row.status='invalid';$row.note='Invalid or unreadable manifest/reference structure; no payload data was parsed.'}
  $assetRows.Add($row)
 }
}
$maps=@($assetRows|Where-Object {$_.kind -eq 'map' -and $_.status -eq 'candidate_present'})
$bodies=@($assetRows|Where-Object {$_.body_codes.Count -gt 0 -and $_.status -eq 'candidate_present'})
$pov=@($assetRows|Where-Object {$_.pov_codes.Count -gt 0 -and $_.status -eq 'candidate_present'})
if(!$maps.Count){$blockers.Add('No complete-looking map manifest candidates were found.')}
if(!$bodies.Count -or !$pov.Count){$blockers.Add('Both agent body and first-person arm assets are required; candidate coverage is missing.')}
$game=[ordered]@{status='not_specified';archive_pairs=0;unpaired_containers=0;game_running=$false;archive_contents='not_read';build='not_checked'}
$game.game_running=[bool](Get-Process -ErrorAction SilentlyContinue|Where-Object {$_.ProcessName -in @('VALORANT','VALORANT-Win64-Shipping')})
if($game.game_running){$blockers.Add('Close VALORANT before any asset preparation. No archives were opened by this diagnostic.')}
if($GameRoot){
 try{
  $g=[IO.Path]::GetFullPath($GameRoot);No-Link $g
  $paks=@((Join-Path $g 'ShooterGame/Content/Paks'),(Join-Path $g 'live/ShooterGame/Content/Paks'),$g)|Where-Object {Test-Path -LiteralPath $_ -PathType Container}|Select-Object -Unique
  $containers=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
  foreach($p in $paks){No-Link $p;foreach($file in Get-ChildItem -LiteralPath $p -Filter '*.utoc' -File){
   if($containers.Count -ge 4096){throw 'Archive inventory limit exceeded.'}
   if(!$containers.Add($file.FullName)){continue}
   No-Link $file.FullName;$data=[IO.Path]::ChangeExtension($file.FullName,'.ucas')
   if(Test-Path -LiteralPath $data -PathType Leaf){No-Link $data;$game.archive_pairs++}else{$game.unpaired_containers++}
  }}
  $game.status=if($game.archive_pairs){'pairs_present_contents_unverified'}else{'no_archive_pairs'}
 }catch{$game.status='unavailable';$warnings.Add('Game directory inspection failed or exceeded its safe limit.')}
}
if($game.status -in @('not_specified','no_archive_pairs','unavailable')){$warnings.Add('Game archive availability is not established. Use -GameRoot with the installed game directory.')}
$report=[ordered]@{
 schema='valorant-director-prealpha-preflight-1';read_only=$true;release_ready=$false
 preparation_bundle=$bundle
 replay_parser=[ordered]@{requested_build=$ReplayBuild;support='not_tested';note='Pinned decoder presence does not prove this replay build can be decoded. Run the actual offline preparation workflow.'}
 asset_candidates=@($assetRows);game_installation=$game
 feature_limits=@('Map and agent candidates are not full roster coverage or visual-parity proof.','Generic cold preparation still lacks several rich per-replay ability, cosmetic, inspection, death and dropped-weapon producers.','Native game audio remains unsupported by the key-free preparation path; attached user audio is separate.')
 blockers=@($blockers);warnings=@($warnings)
 next_step='Prepare an owned replay, verify its map and every roster agent, then open and export it. This report does not replace those tests.'
}
$report|ConvertTo-Json -Depth 12



