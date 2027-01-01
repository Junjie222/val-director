namespace ValorantMvm;

// Looks only: of every recorded ability thing of the matches found under MVM_DATA_ROOTS, how much of its own is ever to be seen, at the moments
// that matter. Finds things whose data is there and that still never show. Needs no graphics card. MVM_REPORT_MATCH: only this match.
public static class AbilityPresenceReport
{
 internal static readonly long[] Moments=[50,150,300,500,800,1200,1800,2600,3600,5000,8000,-100,100,300];
 // The moments of a thing's life, from its start; the last three lie around its end.
 internal static IEnumerable<long> MomentsOf(long life)=>Moments.Select((m,i)=>i<Moments.Length-3?m:life+m).Where(m=>m>=0&&m<=life+300).Distinct().Order();
 internal static NativeVfxScene.Part[] Own(ReplayFrame frame,string classPath)=>[..NativeVfxScene.RasterWorld(frame).Where(p=>p.Vertices.Length>=3&&p.Alpha>.02&&p.Source.StartsWith(classPath+" /",StringComparison.Ordinal))];
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();var only=Environment.GetEnvironmentVariable("MVM_REPORT_MATCH");
  foreach(var pack in ReplayPacks.All.Where(p=>!p.BuiltIn&&p.Abilities is not null&&(only is null or ""||p.Abilities!.Path.Contains(only,StringComparison.OrdinalIgnoreCase))))
  {
   ReplayPacks.Activate(pack);if(ReplayPacks.MapFor(pack) is not { } map){lines.Add($"{pack.MapName}: no map");continue;}
   var clip=ReplayClip.MatchOnly(map,pack.ReplayPath);var match=MatchData.LoadBundled();lines.Add($"{pack.MapName} {pack.Build}");
   foreach(var g in AbilityData.LoadBundled().PresentationWorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&!o.PresentationAnchorOnly).GroupBy(o=>o.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
   {
    var most=0;var at=0L;var seen=new Dictionary<string,int>(StringComparer.Ordinal);
    foreach(var o in g.OrderByDescending(x=>x.EndMsExclusive-x.StartMs).ThenBy(x=>x.StartMs).Take(2))foreach(var ms in MomentsOf(Math.Min(o.EndMsExclusive,match.DurationMs)-o.StartMs))
    {
     if(o.StartMs+ms>match.DurationMs)continue;var own=Own(clip.SeekWorld(o.StartMs+ms),o.ClassPath);foreach(var s in own.Select(p=>p.Source[(o.ClassPath.Length+3)..]).Distinct())seen[s]=seen.GetValueOrDefault(s)+1;
     if(own.Length>most){most=own.Length;at=ms;}
    }
    static string Short(string s)=>string.Join(" / ",s.Split(" / ").Select(x=>x[(x.LastIndexOf('/')+1)..]).Distinct());
    lines.Add($"  {(most==0?"NOTHING":"shows "+most)} {g.Key[(g.Key.LastIndexOf('/')+1)..]} x{g.Count()}{(most==0?"":$" at {at} ms: {string.Join("; ",seen.OrderByDescending(x=>x.Value).Take(6).Select(x=>Short(x.Key)))}")}");
   }
  }
  return lines;
 }
}
