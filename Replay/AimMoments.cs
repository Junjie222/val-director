namespace ValorantMvm;

// Where a replay shows each gun fully aimed: for pictures and checks of what a player sees while aiming.
internal static class AimMoments
{
 // The zoom of every gun is finished within this time of its recorded step; a moment is taken only from an aim that lasts longer.
 internal const long SettledMs=500,CalmMs=300,DrawnMs=900;
 internal sealed record Moment(int Player,string Gun,string ClassPath,int Level,long TimeMs,long AimedMs);
 internal sealed record Aim(int Player,string Gun,string ClassPath,int Level,long StartMs,long EndMs);
 // One moment per gun and zoom step, in the longest stretch of an aim without a shot, reload or draw. shots: the times this player fires.
 internal static IReadOnlyList<Moment> Of(IEnumerable<Aim> aims,Func<int,IEnumerable<long>> shots,Func<int,long,long,bool> busy)
 {
  var best=new Dictionary<(string,int),(Moment At,long Calm)>();
  foreach(var aim in aims)
  {
   long[] edges=[aim.StartMs+SettledMs,..shots(aim.Player).Where(t=>t>=aim.StartMs&&t<aim.EndMs).Order().SelectMany(t=>new[]{t,Math.Max(t+SettledMs,aim.StartMs+SettledMs)}),aim.EndMs];
   for(var i=0;i+1<edges.Length;i+=2)
   {
    var from=edges[i];var to=edges[i+1];if(to-from<CalmMs||busy(aim.Player,from,to))continue;var key=(aim.Gun,aim.Level);
    if(!best.TryGetValue(key,out var last)||to-from>last.Calm)best[key]=(new(aim.Player,aim.Gun,aim.ClassPath,aim.Level,(from+to)/2,aim.StartMs),to-from);
   }
  }
  return [..best.Values.Select(b=>b.At).OrderBy(m=>m.Gun,StringComparer.Ordinal).ThenBy(m=>m.Level)];
 }
 // Every recorded aim of the match: a zoom step of the gun a player holds, cut to the time it is in hand.
 internal static IEnumerable<Aim> Recorded(RecordedWeaponState states,MatchData match)
 {
  for(var player=0;player<match.Players.Count;player++)foreach(var held in states.EquippedIntervals(player))foreach(var zoom in states.ZoomStates(held.WeaponGuid))
  {
   var level=RecordedAim.LevelOf(zoom);var start=Math.Max(zoom.StartMs,held.StartMs+DrawnMs);var end=Math.Min(zoom.EndMsExclusive,held.EndMsExclusive);
   if(level>0&&end>start&&Gun(match,player,start,held.ClassPath) is { } gun)yield return new(player,gun,held.ClassPath??"",level,start,end);
  }
 }
 // The gun's code; an ability's own gun goes by the name of its class.
 internal static string? Gun(MatchData match,int player,long timeMs,string? classPath)=>GeneralPovWeapon.EquipmentCode(match.EquipmentAt(player,timeMs))??(classPath is {Length:>0}?HavenChamber.GunClass(classPath):null);
 internal static IReadOnlyList<Moment> Of(RecordedWeaponState states,MatchData match,ShotEvents? shots)
  =>Of(Recorded(states,match),player=>shots?.ForPlayer(player).Select(s=>s.TimeMs)??[],(player,from,to)=>states.At(player,from) is not { } at||states.Reloads(at.WeaponGuid).Any(r=>r.StartMs<to&&r.EndMsExclusive>from-200));
}
