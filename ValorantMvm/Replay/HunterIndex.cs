using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Clip hunter: one row per recorded kill, with numbers that help find clip-worthy moments. Kill time, killer, victim, weapon, headshot and
// wallbang are recorded. Distance and killer speed come from recorded positions. Flick is DERIVED: the peak view-turn rate over the 250 ms
// before the kill from recorded view angles, whose sample rate varies, so it is a guide, not a measurement. Ammo comes from the killer's
// last recorded shot within 300 ms of the kill (ability and knife kills have none; the recorded -1 means unknown). Missing data is null and shows as a dash.
sealed record HunterRow(int Index,long TimeMs,int Round,int Killer,int Victim,string Weapon,bool Headshot,bool Wallbang,double? DistanceM,double? SpeedMps,double? FlickDegPerS,int? AmmoLeft,int StreakInRound,long? SinceLastKillMs)
{
 internal bool LastBullet=>AmmoLeft==0;
}
static class HunterIndex
{
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MatchData,HunterRow[]> cache=new();
 internal static IReadOnlyList<HunterRow> For(MatchData match,ShotEvents? shots)=>cache.GetValue(match,m=>Build(m,shots));
 internal static HunterRow[] Build(MatchData match,ShotEvents? shots)
 {
  var rows=new List<HunterRow>();var kills=match.Kills.OrderBy(k=>k.TimeMs).ThenBy(k=>k.Killer).ThenBy(k=>k.Victim).ToArray();
  for(var i=0;i<kills.Length;i++)
  {
   var k=kills[i];var round=match.Rounds.FirstOrDefault(r=>k.TimeMs>=r.StartMs&&k.TimeMs<=r.EndMs)?.Number??0;
   var ks=match.Sample(k.Killer,k.TimeMs);var vs=match.Sample(k.Victim,k.TimeMs-30);
   // Over 150 m means one of them is in a separate space (Iso's Kill Contract arena sits far from the map): no honest distance.
   double? distance=ks is { } a&&vs is { } b&&(a.NativeRootCm-b.NativeRootCm).Length is var d&&d<=15000?Math.Round(d/100,1):null;
   double? speed=match.Sample(k.Killer,k.TimeMs-100) is { } s0&&match.Sample(k.Killer,k.TimeMs+100) is { } s1?Math.Round(Flat(s1.NativeRootCm-s0.NativeRootCm)/100/.2,1):null;
   var shot=shots?.ForPlayer(k.Killer).Where(s=>s.TimeMs<=k.TimeMs+30&&s.TimeMs>=k.TimeMs-300).OrderByDescending(s=>s.TimeMs).FirstOrDefault();
   var before=kills.Take(i).Where(o=>o.Killer==k.Killer&&match.Rounds.FirstOrDefault(r=>o.TimeMs>=r.StartMs&&o.TimeMs<=r.EndMs)?.Number==round).ToArray();
   rows.Add(new(i,k.TimeMs,round,k.Killer,k.Victim,k.Weapon,k.Headshot,k.Wallbang,distance,speed,Flick(match,k.Killer,k.TimeMs),shot is {AmmoAfter:>=0}?shot.AmmoAfter:null,before.Length+1,before.Length>0?k.TimeMs-before[^1].TimeMs:null));
  }
  return [..rows];
 }
 static double Flat(Vector3D v)=>Math.Sqrt(v.X*v.X+v.Y*v.Y);
 // Peak angular rate between consecutive 25 ms view samples in the 250 ms before the kill; null if any sample is missing.
 internal static double? Flick(MatchData match,int player,long timeMs)
 {
  double peak=0;PlayerSample? prev=null;
  for(var t=timeMs-250;t<=timeMs;t+=25)
  {
   if(match.Sample(player,t) is not { } s)return null;
   if(prev is { } p){var dy=CameraMath.Wrap(s.ViewYawDeg-p.ViewYawDeg);var dp=s.ViewPitchDeg-p.ViewPitchDeg;peak=Math.Max(peak,Math.Sqrt(dy*dy+dp*dp)/.025);}
   prev=s;
  }
  return Math.Round(peak);
 }
}
