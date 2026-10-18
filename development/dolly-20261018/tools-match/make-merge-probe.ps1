# Builds work-match-merge/desktop = work-startup/desktop + the match component, merging (not swapping) the two files both touch:
# GpuWorldRenderer.cs (startup's file + match's ActorAt helper and 3 call sites) and NativeStage.cs (startup's file + match's FirstPersonWeapon
# guard), plus App.xaml.cs / csproj test registrations. Writes unified diffs of each merge against startup's file to evidence-match\integration.
# Read-only on work-startup and work-match. Fails if any merge anchor is missing or not unique.
$pass='C:\Users\USER\Documents\Codex\2026-10-13\task-5\dolly-pass-20261018'
$startup="$pass\work-startup\desktop";$match="$pass\work-match\desktop";$probe="$pass\work-match-merge\desktop";$out="$pass\evidence-match\integration"
if(Test-Path $probe){throw "Probe copy already exists: $probe"}
New-Item -ItemType Directory -Force $out|Out-Null
robocopy $startup $probe /E /XD bin obj /NFL /NDL /NJH /NJS /NP|Out-Null
function Merge([string]$file,[object[]]$edits){
 $path="$probe\$file";$s=[IO.File]::ReadAllText($path)
 foreach($e in $edits){$n=([regex]::Matches($s,[regex]::Escape($e[0]))).Count;if($n -ne 1){throw "$file anchor found $n times: $($e[0])"};$s=$s.Replace($e[0],$e[1])}
 [IO.File]::WriteAllText($path,$s)
 git diff --no-index --no-color -- "$startup\$file" $path|Set-Content -Encoding utf8 "$out\$file.startup-merge.diff"
}
# 1) files only match changed vs the original (startup left them untouched): copy whole
foreach($f in 'MatchData.cs','MatchDataVerification.cs','PlayerTagsOverlay.cs','ReplayClip.cs','GpuReplayViewport.cs','GpuPathTracer.cs'){Copy-Item "$match\$f" "$probe\$f" -Force}
# 2) GpuWorldRenderer.cs: startup's file + ActorAt (actor 968 left out of its own POV: body, shadow, prepass)
Merge 'GpuWorldRenderer.cs' @(
 ,@('  if(secondActor?.Seek(frame.TimeMs) is { } sample)','  if(ActorAt(frame) is { } sample)')
 ,@('?-1:secondActor.RunPoseIndex(sample);var angle=-sample.SourceViewYawDeg*Math.PI/180;','?-1:secondActor!.RunPoseIndex(sample);var angle=-sample.SourceViewYawDeg*Math.PI/180;')
 ,@(" public GpuWorldRenderer(GltfScene source,RecordedSecondActor? actor=null){scene=source;secondActor=actor;}`n"," public GpuWorldRenderer(GltfScene source,RecordedSecondActor? actor=null){scene=source;secondActor=actor;}`n // The recovered actor at this frame, except in that player's own POV (SeekPov frame of #968): no body, shadow or traced geometry there.`n RecordedSecondActor.Sample? ActorAt(ReplayFrame frame)=>frame.IsOwnPovOf(RecordedSecondActor.Guid)?null:secondActor?.Seek(frame.TimeMs);`n")
 ,@('var prepassSample=secondActor?.Seek(frame.TimeMs);','var prepassSample=ActorAt(frame);')
 ,@('var actorSample=secondActor?.Seek(frame.TimeMs);','var actorSample=ActorAt(frame);'))
# 3) NativeStage.cs: startup's file + the FirstPersonWeapon guard (the WPF samplers refuse times outside the 16 windows)
Merge 'NativeStage.cs' @(
 ,@("  if(replayAnimation is not null&&viewmodelVisual is not null)`n  {`n   ViewmodelFireActive=","  // POV/world frames (SeekPov/SeekWorld) carry no first-person weapon: no viewmodel sampling (the samplers refuse times outside the 16 windows).`n  if(!frame.FirstPersonWeapon){if(viewmodelVisual is not null)viewmodelVisual.Content=null;ViewmodelAssetSequence=null;ViewmodelAssetFrame=null;ViewmodelFireActive=false;}`n  else if(replayAnimation is not null&&viewmodelVisual is not null)`n  {`n   ViewmodelFireActive="))
# 4) App.xaml.cs: match's three CLI registrations, before the catch-all
$reg=(Get-Content "$match\App.xaml.cs"|Select-String -Pattern '"--verify-match-data"|MatchDataVerification\.|"--render-tag-check"|"--render-pov"'|ForEach-Object{$_.Line}) -join "`n"
Merge 'App.xaml.cs' @(,@('  if(e.Args.Length>0&&e.Args[0].StartsWith("--")&&(e.Args.Length<3||',"$reg`n  if(e.Args.Length>0&&e.Args[0].StartsWith(`"--`")&&(e.Args.Length<3||"))
# 5) csproj: source-match content
Merge 'ValorantMvm.csproj' @(,@('  <ItemGroup><Compile Remove="devtools\**\*.cs" /></ItemGroup>','  <ItemGroup><Content Include="..\..\source-match\*" Link="source-match\%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" /></ItemGroup>
  <ItemGroup><Compile Remove="devtools\**\*.cs" /></ItemGroup>'))
"probe ready: $probe"
Get-ChildItem $out|ForEach-Object{"$($_.Name) $($_.Length) bytes"}
