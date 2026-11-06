namespace ValorantMvm;

// A Sova projectile and its spawned result have different replicated lifetimes.
// Native CDO PostStopDestroyDelay: recon = 1 s, shock = 0 s. In Haven the sonar
// begins 992-1000 ms before its projectile channel closes; the shock explosion
// begins at the close. Bind compatible recorded actors at that stop edge, once.
// Linkage is inferred from these recorded channels and native timers; a missing
// impact/close stays absent. No hit, damage cause or ricochet path is invented.
internal static class HavenSovaImpactBindings
{
 internal const string ReconProjectile="/Game/Characters/Hunter/S0/Ability_Q/Projectile_Hunter_Q_RevealBolt";
 internal const string ReconImpact="/Game/Characters/Hunter/S0/Ability_Q/GameObject_Hunter_Q_SonarBolt";
 internal const string ShockProjectile="/Game/Characters/Hunter/S0/Ability_4/Projectile_Hunter_4_ExplosiveBolt";
 internal const string ShockImpact="/Game/Characters/Hunter/S0/Ability_4/GameObject_Hunter_4_ExplosiveBolt_Explosion";
 internal const long ReconPostStopDestroyMs=1000,ShockPostStopDestroyMs=0,ReplicationToleranceMs=100;
 static readonly object gate=new();static IReadOnlyList<AbilityData.Object>? cachedObjects;static IReadOnlyDictionary<int,AbilityData.Object>? cached;
 internal static bool Supports(AbilityData.Object projectile)=>projectile.Kind=="projectile"&&projectile.ClassPath is ReconProjectile or ShockProjectile;
 // Effect context can name the victim or another runtime object. When the wire
 // records an Instigator, compare caster identities independently of that context.
 static bool SameCaster(AbilityData.Object projectile,AbilityData.Object impact)
  =>projectile.InstigatorPawnGuid>0||impact.InstigatorPawnGuid>0
   ?projectile.InstigatorPawnGuid==0||impact.InstigatorPawnGuid==0||projectile.InstigatorPawnGuid==impact.InstigatorPawnGuid
   :projectile.ContextCharacterGuid==0||impact.ContextCharacterGuid==0||projectile.ContextCharacterGuid==impact.ContextCharacterGuid;
 internal static AbilityData.Object? ImpactFor(IReadOnlyList<AbilityData.Object> objects,AbilityData.Object projectile)
 {
  if(!Supports(projectile))return null;
  lock(gate)
  {
   if(!ReferenceEquals(cachedObjects,objects)||cached is null){cached=Build(objects);cachedObjects=objects;}
   return cached.TryGetValue(projectile.ActorGuid,out var impact)?impact:null;
  }
 }
 internal static IReadOnlyDictionary<int,AbilityData.Object> Build(IReadOnlyList<AbilityData.Object> objects)
 {
  var result=new Dictionary<int,AbilityData.Object>();var claimed=new HashSet<int>();
  foreach(var p in objects.Where(Supports).OrderBy(x=>x.StartMs).ThenBy(x=>x.ActorGuid))
  {
   if(!p.EndRecorded)continue;
   var recon=p.ClassPath==ReconProjectile;var impactClass=recon?ReconImpact:ShockImpact;
   var stop=p.EndMsExclusive-(recon?ReconPostStopDestroyMs:ShockPostStopDestroyMs);
   var pick=objects.Where(o=>o.Kind=="world_object"&&o.ClassPath==impactClass&&!claimed.Contains(o.ActorGuid)
    &&o.StartMs>=p.StartMs&&Math.Abs(o.StartMs-stop)<=ReplicationToleranceMs
    &&SameCaster(p,o))
    .OrderBy(o=>Math.Abs(o.StartMs-stop)).ThenBy(o=>o.StartMs).ThenBy(o=>o.ActorGuid).FirstOrDefault();
   if(pick is null)continue;result[p.ActorGuid]=pick;claimed.Add(pick.ActorGuid);
  }
  return result;
 }
}
