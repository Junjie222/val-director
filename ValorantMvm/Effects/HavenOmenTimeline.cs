namespace ValorantMvm;

// The recorded Arrive one-shot FXC is emitted with the last source-position sample; the
// next movement sample is the destination. Small teleports (Haven has four below
// 10 m) must cut this interval just like the large displacement track flags do.
// Exact observations remain available; no destination, cast or body fade is made
// up from an equipment selection. This cache is invalidated when replay changes.
internal static class HavenOmenTimeline
{
 internal const string ShortTeleportArrive="/Game/Characters/Wraith/S0/Ability_E/FXC_Wraith_E_ShortTeleport_Arrive";
 static readonly ReplayCache<IReadOnlyDictionary<int,long[]>> arrivals=new();
 static IReadOnlyDictionary<int,long[]> Arrivals()=>arrivals.Get(_=>RecordedAbilityEffects.LoadBundled().Effects
  .Where(e=>e.Kind=="oneshot"&&e.Basis=="recorded"&&e.Path==ShortTeleportArrive)
  .GroupBy(e=>e.CharacterGuid).ToDictionary(g=>g.Key,g=>g.Select(e=>e.TimeMs).Distinct().Order().ToArray()));
 internal static bool HasTeleportCut(int characterGuid,long previousSampleMs,long nextSampleMs)
  =>characterGuid>0&&previousSampleMs<nextSampleMs&&Arrivals().TryGetValue(characterGuid,out var times)&&ContainsBoundary(times,previousSampleMs,nextSampleMs);
 internal static bool ContainsBoundary(IReadOnlyList<long> times,long previousSampleMs,long nextSampleMs)
 {
  if(previousSampleMs>=nextSampleMs)return false;var low=0;var high=times.Count;
  while(low<high){var middle=low+(high-low)/2;if(times[middle]<previousSampleMs)low=middle+1;else high=middle;}
  return low<times.Count&&times[low]<nextSampleMs;
 }
}
