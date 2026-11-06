using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU lifecycle fixtures. These timestamps/identities are from Haven bd16ef19;
// this runner does not claim native animation, particles or rendered acceptance.
internal static class HavenSovaVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();
  void Check(bool ok,string label)=>checks[label]=ok;
  AbilityData.Object Actor(int guid,string path,string kind,long start,long end,int owner=0,bool endRecorded=true)
   =>new(guid,path,path,kind,start,end,endRecorded,new Point3D(),0,owner);
  var q1=Actor(35196,HavenSovaImpactBindings.ReconProjectile,"projectile",1531500,1533508);
  var q2=Actor(35216,HavenSovaImpactBindings.ReconProjectile,"projectile",1531750,1536376);
  var hit1=Actor(35236,HavenSovaImpactBindings.ReconImpact,"world_object",1532516,1534812);
  var hit2=Actor(35302,HavenSovaImpactBindings.ReconImpact,"world_object",1535383,1537685);
  AbilityData.Object[] overlap=[q1,q2,hit1,hit2];var assigned=HavenSovaImpactBindings.Build(overlap);
  Check(assigned.TryGetValue(35196,out var a)&&a.ActorGuid==35236,"first_Haven_recon_keeps_its_sonar");
  Check(assigned.TryGetValue(35216,out var b)&&b.ActorGuid==35302,"overlapping_Haven_recon_uses_second_sonar");
  Check(assigned.Values.Select(x=>x.ActorGuid).Distinct().Count()==2,"one_sonar_is_never_claimed_by_two_arrows");
  var reversed=HavenSovaImpactBindings.Build(overlap.Reverse().ToArray());
  Check(reversed.Count==2&&reversed[35196].ActorGuid==35236&&reversed[35216].ActorGuid==35302,"reverse_seek_and_input_order_keep_same_bindings");
  var shock=Actor(4258,HavenSovaImpactBindings.ShockProjectile,"projectile",67915,68907);
  var sonar=Actor(4272,HavenSovaImpactBindings.ReconImpact,"world_object",67923,70220);
  var explosion=Actor(4316,HavenSovaImpactBindings.ShockImpact,"world_object",68907,72913);
  var mixed=HavenSovaImpactBindings.Build([shock,sonar,explosion]);
  Check(mixed.TryGetValue(4258,out var c)&&c.ActorGuid==4316,"shock_dart_cannot_bind_nearby_recon_sonar");
  Check(!HavenSovaImpactBindings.Build([q1,explosion]).ContainsKey(q1.ActorGuid),"recon_cannot_bind_shock_explosion");
  Check(!HavenSovaImpactBindings.Build([q2,hit1]).ContainsKey(q2.ActorGuid),"old_sonar_outside_native_stop_delay_is_not_reused");
  Check(!HavenSovaImpactBindings.Build([q1 with{ContextCharacterGuid=914},hit1 with{ContextCharacterGuid=1016}]).ContainsKey(q1.ActorGuid),"conflicting_recorded_owners_are_rejected");
  Check(HavenSovaImpactBindings.Build([q1 with{ContextCharacterGuid=914},hit1]).ContainsKey(q1.ActorGuid),"missing_effect_context_preserves_lifecycle_binding");
  Check(HavenSovaImpactBindings.Build([q1 with{InstigatorPawnGuid=914,ContextCharacterGuid=1114},hit1 with{InstigatorPawnGuid=914,ContextCharacterGuid=1522}]).ContainsKey(q1.ActorGuid),"recorded_caster_overrides_different_effect_targets");
  Check(!HavenSovaImpactBindings.Build([q1 with{InstigatorPawnGuid=914},hit1 with{InstigatorPawnGuid=1016}]).ContainsKey(q1.ActorGuid),"different_recorded_casters_cannot_share_an_impact");
  Check(HavenSovaImpactBindings.Build([q1 with{InstigatorPawnGuid=914},hit1 with{ContextCharacterGuid=1016}]).ContainsKey(q1.ActorGuid),"effect_context_is_not_promoted_to_an_unproven_caster");
  Check(!HavenSovaImpactBindings.Build([q1 with{EndRecorded=false},hit1]).ContainsKey(q1.ActorGuid),"unrecorded_channel_close_cannot_anchor_an_impact");
  Check(!HavenSovaImpactBindings.Supports(shock with{ClassPath="/Game/Characters/Wushu/S0/Ability_4/Projectile_Wushu_4_Smoke"}),"other_agents_keep_their_existing_resolver");
  Check(!HavenSovaImpactBindings.Supports(hit1),"world_objects_are_not_treated_as_projectiles");
  Check(!HavenSovaImpactBindings.Build([q1,hit1 with{StartMs=q1.StartMs-1}]).ContainsKey(q1.ActorGuid),"impact_must_begin_after_its_arrow_launch");
  var rawCounts=new Dictionary<string,int>();
  if(ReplayPacks.Active.ReplaySha256.StartsWith("bd16ef19",StringComparison.Ordinal)&&AbilityData.Available)
  {
   var source=AbilityData.LoadBundled();var objects=source.WorldObjects;var actual=HavenSovaImpactBindings.Build(objects);
   var recon=objects.Where(x=>x.ClassPath==HavenSovaImpactBindings.ReconProjectile).ToArray();
   var shocks=objects.Where(x=>x.ClassPath==HavenSovaImpactBindings.ShockProjectile).ToArray();
   rawCounts["recon_projectiles"]=recon.Length;rawCounts["shock_projectiles"]=shocks.Length;rawCounts["bound_impacts"]=actual.Count;
   Check(recon.Length==50&&shocks.Length==15,"Haven_fixture_covers_all_65_rotation_present_arrows");
   Check(actual.Count==55&&actual.Values.Select(x=>x.ActorGuid).Distinct().Count()==55,"Haven_raw_layer_binds_all_41_sonars_and_14_explosions_once");
   Check(actual.TryGetValue(35216,out var second)&&second.ActorGuid==35302,"actual_Haven_raw_layer_keeps_concurrent_recon_ownership");
   if(source.PresentationWorldObjects.Count>objects.Count)
   {
    var presented=HavenSovaImpactBindings.Build(source.PresentationWorldObjects);rawCounts["presentation_bound_impacts"]=presented.Count;
    Check(presented.Count==65&&presented.Values.Select(x=>x.ActorGuid).Distinct().Count()==65,"Haven_recovery_keeps_all_65_recorded_impact_anchors_once");
    Check(presented.TryGetValue(3746,out var omittedSonar)&&omittedSonar.ActorGuid==3860,"missing_rotation_sonar_still_anchors_its_recorded_arrow");
    Check(presented.TryGetValue(30276,out var omittedShock)&&omittedShock.ActorGuid==30302,"missing_rotation_shock_effect_still_anchors_its_recorded_arrow");
   }
  }
  var passed=checks.Values.All(x=>x);File.WriteAllText(Path.Combine(output,"haven-sova-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,RawCounts=rawCounts,Scope="CPU recorded-lifecycle bindings only; no GPU, native animation, listening or clean-machine acceptance."},new JsonSerializerOptions{WriteIndented=true}));
  foreach(var item in checks)Console.WriteLine((item.Value?"PASS ":"FAIL ")+item.Key);
  if(!passed)throw new InvalidOperationException("Sova lifecycle verification failed: "+string.Join(", ",checks.Where(x=>!x.Value).Select(x=>x.Key)));
  return 0;
 }
}
