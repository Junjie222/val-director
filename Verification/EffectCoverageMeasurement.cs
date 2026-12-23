using System.IO;
namespace ValorantMvm;

// How much of each match's recorded ability objects this build draws, for the check runner: MVM_COVERAGE_REPLAYS is a folder with replay
// packs. One line per match with the reason codes of EffectCoverage, then one line per class that is not drawn. Names only the map.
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
   }
  }
  finally{ReplayPacks.Activate(before);}
  return lines;
 }
}
