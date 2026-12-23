using System.IO;
namespace ValorantMvm;

// How much of each match's recorded ability objects this build draws, for the check runner: MVM_COVERAGE_REPLAYS is a folder with replay
// packs. One line per match with the reason codes of EffectCoverage, then one line per class that is not drawn. Names only the map.
// MVM_COVERAGE_SAMPLE=1 also places up to three objects of every drawn class at seven moments of their life and just after it and names the classes that put
// nothing into the scene.
public static class EffectCoverageMeasurement
{
 public static IReadOnlyList<string> Run()
 {
  if(Environment.GetEnvironmentVariable("MVM_COVERAGE_REPLAYS") is not {Length:>0} folder)throw new InvalidOperationException("MVM_COVERAGE_REPLAYS names the folder with the replay packs.");
  var lines=new List<string>();var before=ReplayPacks.Active;
  try
  {
   foreach(var file in Directory.EnumerateFiles(folder,"replay-manifest.json",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
   {
    var pack=ReplayPacks.ReadReplay(file);ReplayPacks.Activate(pack);var sets=EffectSets.Current;
    if(EffectCoverage.Current() is not { } report){lines.Add($"{pack.MapName}: {string.Join(" ",EffectCoverage.Notes(pack.Build,sets,null))}");continue;}
    var reasons=report.Left.GroupBy(m=>m.Reason).OrderBy(g=>g.Key,StringComparer.Ordinal).Select(g=>$"{g.Key} {g.Sum(m=>m.Count)}");var paths=HavenSovaMotion.RecordedTracks;
    lines.Add($"{pack.MapName}: {report.Actors} objects, {report.Drawn} drawn, {report.Actors-report.Drawn} not ({string.Join(", ",reasons)}); {report.Plain.Values.Sum()} plain smokes; {paths} recorded paths{(HavenSovaMotion.LoadFailure is { } why?" ("+why+")":"")}; {sets.Sources.Count} source(s), game version {EffectSets.VersionName(sets.NearBuild??pack.Build)}");
    foreach(var m in report.Left)lines.Add($"  {pack.MapName} {m.Count} x {m.ClassPath}: {m.Reason}{(m.Detail is null?"":" - "+m.Detail)}");
    foreach(var note in EffectCoverage.Notes(pack.Build,sets,report))lines.Add($"  {pack.MapName} note: {note}");
    if(Environment.GetEnvironmentVariable("MVM_COVERAGE_SAMPLE")=="1")lines.AddRange(Sampled(pack.MapName));
   }
  }
  finally{ReplayPacks.Activate(before);}
  return lines;
 }
 static IEnumerable<string> Sampled(string map)
 {
  var data=AbilityData.LoadBundled();var vfx=NativeVfx.LoadBundled();var classes=0;var empty=new List<string>();var watch=System.Diagnostics.Stopwatch.StartNew();var frames=0;
  foreach(var group in data.PresentationWorldObjects.Where(o=>EffectCoverage.Counts(o)&&NativeVfxScene.WhyNotDrawn(vfx,data,o) is null).GroupBy(o=>o.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
  {
   classes++;var parts=0;var triangles=0L;
   foreach(var o in group.OrderByDescending(o=>o.EndMsExclusive-o.StartMs).Take(3))foreach(var share in new[]{.02,.1,.3,.5,.7,.9,.99,-1})
   {
    var pose=new CameraPose(o.LocationCm.X+500,o.LocationCm.Y,o.LocationCm.Z+150,0,0,0,90);frames++;
    foreach(var p in NativeVfxScene.World(new ReplayFrame(share<0?o.EndMsExclusive+200:o.StartMs+(long)((o.EndMsExclusive-o.StartMs)*share),pose,0,0,false,false,"coverage")))if(p.Source.StartsWith(o.ClassPath,StringComparison.Ordinal)){parts++;triangles+=p.Indices.Length/3;}
   }
   if(parts==0)empty.Add($"  {map} nothing placed: {group.Count()} x {group.Key}");else if(Environment.GetEnvironmentVariable("MVM_COVERAGE_VERBOSE")=="1")empty.Add($"  {map} placed {group.Key}: {parts} parts, {triangles} triangles");
  }
  return [$"  {map} sampled: {classes} drawn classes, {empty.Count(l=>l.Contains("nothing placed",StringComparison.Ordinal))} put nothing into the scene; {watch.ElapsedMilliseconds/Math.Max(1,frames)} ms a frame",..empty];
 }
}
