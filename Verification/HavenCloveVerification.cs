using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU-only regressions for Haven's recorded Clove smoke/decay actors. No scene import,
// renderer, synthetic casts or guessed ultimate duration is involved.
static class HavenCloveVerification
{
 internal const string ReplaySha256="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
 const string Smoke="/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke";
 const string Decay="/Game/Characters/Smonk/S0/Ability_Q/DebuffKnife/DecayLauncher/";
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();
  void Check(string name,bool passed)=>checks[name]=passed;
  Check("active_replay_is_source_haven",ReplayPacks.Active.ReplaySha256==ReplaySha256);
  Check("native_boop_notify_does_not_start_at_cast_edge",HavenCloveNotifyClock.AgeSeconds(1000,1107)<0&&HavenCloveNotifyClock.AgeSeconds(1000,1108)>0);
  Check("native_boop_notify_age_reseeks_without_accumulation",Math.Abs(HavenCloveNotifyClock.AgeSeconds(1000,1200)-.09237619)<.000000001&&HavenCloveNotifyClock.AgeSeconds(1000,1100)<0);
  Check("native_boop_camera_offset_preserved",HavenCloveNotifyClock.OffsetUe==new Vector3D(63,-16,-2));
  Check("native_boop_finite_emitters_keep_full_native_duration",HavenCloveNotifyClock.NaturalEndSeconds(1,1,0,false,.5,false)==1.5);
  Check("native_boop_zero_duration_burst_is_bounded_by_native_life",HavenCloveNotifyClock.NaturalEndSeconds(double.PositiveInfinity,0,0,false,.75,true)==.75);
  Check("unknown_looping_notify_is_not_given_an_invented_cutoff",HavenCloveNotifyClock.NaturalEndSeconds(double.PositiveInfinity,0,0,false,.75,false) is null);
  if(!checks.Values.All(x=>x))return Write();
  var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var vfx=NativeVfx.LoadBundled();
  var objects=data.PresentationWorldObjects;var smokes=objects.Where(o=>o.ClassPath==Smoke||o.ClassPath==Smoke+"_PDS").ToArray();
  var impacts=objects.Where(o=>o.ClassPath==Decay+"GameObject_Smonk_Q_DecayExplosion").ToArray();
  Check("source_loader_keeps_original_678_objects",data.WorldObjects.Count==678);
  Check("presentation_restores_70_normal_and_4_postdeath_smokes",smokes.Count(o=>o.ClassPath==Smoke)==70&&smokes.Count(o=>o.ClassPath==Smoke+"_PDS")==4);
  Check("presentation_restores_all_six_recorded_decay_impacts",impacts.Length==6);
  Check("source_omissions_are_not_relabelled_recorded_rotation",!data.WorldObjects.Any(o=>o.ClassPath==Smoke||o.ClassPath==Smoke+"_PDS"||o.ClassPath==Decay+"GameObject_Smonk_Q_DecayExplosion"));
  Check("recovered_actor_guids_are_unique",objects.Select(o=>o.ActorGuid).Distinct().Count()==objects.Count);
  Check("all_80_restored_actors_have_recorded_owner",smokes.Concat(impacts).All(o=>NativeVfxScene.OwnerOf(o) is 1 or 7));
  foreach(var (guid,owner,start,end) in new[]{(28756,1,1208686L,1215679L),(28786,7,1213788L,1220781L),(37878,1,1692770L,1699763L),(39936,1,1794787L,1801782L)})
  {
   var o=smokes.SingleOrDefault(o=>o.ActorGuid==guid);
   Check($"postdeath_{guid}_recorded_pawn_owner_and_lifetime",o is not null&&NativeVfxScene.OwnerOf(o)==owner&&o.StartMs==start&&o.EndMsExclusive==end);
  }
  foreach(var o in smokes)
  {
   var actor=vfx.ActorFor(o.ClassPath);if(actor is null){Check($"smoke_{o.ActorGuid}_native_class",false);continue;}
   var phases=NativeVfxScene.SmokePhases(vfx,actor,o,false,out var truncated);var pds=o.ClassPath.EndsWith("_PDS",StringComparison.Ordinal);var loopEnd=pds?6.5:14.5;
   Check($"smoke_{o.ActorGuid}_recorded_start_and_native_loop",phases.Any(p=>p.Key=="FXC_SmokeStartTelegraph"&&p.Start==0)&&phases.Any(p=>p.Key=="FXC_SmokeIntroLoop"&&p.Start==1));
   if(truncated)Check($"smoke_{o.ActorGuid}_early_close_no_invented_outro",!phases.Any(p=>p.Key is "FXC_SmokeEndTelegraph" or "FXC_SmokeOutro")&&phases.Where(p=>p.Key=="FXC_SmokeIntroLoop").All(p=>Math.Abs(p.Start+p.Stop-(o.EndMsExclusive-o.StartMs)/1000d)<.000001));
   else Check($"smoke_{o.ActorGuid}_native_warning_and_outro_times",phases.Any(p=>p.Key=="FXC_SmokeEndTelegraph"&&p.Start==loopEnd-1.5)&&phases.Any(p=>p.Key=="FXC_SmokeOutro"&&p.Start==loopEnd));
  }
  var pairs=new[]{(8910,8938),(10872,10938),(14590,14642),(25114,25148),(35488,35510),(43804,43828)};
  foreach(var (projectileGuid,impactGuid) in pairs)
  {
   var projectile=objects.Single(o=>o.ActorGuid==projectileGuid);var impact=NativeVfxScene.ImpactFor(data,projectile);
   Check($"meddle_{projectileGuid}_uses_its_recorded_impact",impact?.ActorGuid==impactGuid&&impact.StartMs==projectile.EndMsExclusive);
   if(impact is null)continue;
   var first=NativeVfxScene.Flight(projectile,impact,0);var last=NativeVfxScene.Flight(projectile,impact,(impact.StartMs-projectile.StartMs)/1000d);
   Point3D Ue(Point3D p)=>new(p.X,-p.Y,p.Z);
   Check($"meddle_{projectileGuid}_flight_keeps_recorded_endpoints",(first.Position-Ue(projectile.LocationCm)).Length<.000001&&(last.Position-Ue(impact.LocationCm)).Length<.000001);
  }
  var ultimate=match.Events.Where(e=>e.Kind==MatchEventKind.Ultimate&&e.Player is 1 or 7).ToArray();
  Check("only_five_recorded_ultimate_markers",ultimate.Select(e=>(e.Player,e.TimeMs)).SequenceEqual(new[]{(7,451062L),(1,767747L),(7,958698L),(1,1775881L),(7,1999866L)}));
  Check("ultimate_markers_have_recorded_resurrection_edges",ultimate.All(e=>match.AliveIntervals(e.Player).Any(a=>a.Start>=e.TimeMs&&a.Start<=e.TimeMs+10)));
  var ghostWindows=HavenCloveGhost.Build(RecordedAbilityEffects.LoadBundled().Effects);
  Check("ghost_swap_uses_only_five_exact_recorded_windows",ghostWindows.Select(w=>(w.CharacterGuid,w.StartMs,w.EndMs)).SequenceEqual(new[]{(1320,451075L,454575L),(704,767761L,771257L),(1320,958719L,960222L),(704,1775900L,1779276L),(1320,1999879L,2001655L)}));
  Check("ghost_swap_boundaries_are_half_open",ghostWindows.All(w=>!w.Active(w.StartMs-1)&&w.Active(w.StartMs)&&w.Active(w.EndMs-1)&&!w.Active(w.EndMs)));
  var sourceRoot=System.Numerics.Matrix4x4.CreateTranslation(10,0,0);var sourceHand=System.Numerics.Matrix4x4.CreateTranslation(12,0,0);var extraBind=System.Numerics.Matrix4x4.CreateTranslation(0,1,0);
  var copied=HavenCloveGhost.CopyGlobals(["Root","Hand","Virtual"],[-1,0,1],[System.Numerics.Matrix4x4.Identity,System.Numerics.Matrix4x4.Identity,extraBind],name=>name=="Root"?sourceRoot:name=="Hand"?sourceHand:null);
  Check("ghost_copy_pose_uses_component_space_parent_and_native_extra_bind",copied[0]==sourceRoot&&copied[1]==sourceHand&&copied[2]==extraBind*sourceHand);
  var ability=AbilityViewmodels.Load();Check("native_clove_ability_library_available",ability is not null);
  if(ability is not null)
  {
   var effects=AbilityViewmodels.EffectsForReplay(ability).Where(e=>e.CharacterGuid is 704 or 1320&&e.Fxc.Contains("/Characters/Smonk/",StringComparison.Ordinal)).ToArray();
   Check("819_clove_plays_from_current_replay_not_pearl",effects.Length==819&&effects.Select(e=>e.Fxc).Distinct().Count()==34);
   foreach(var (leaf,count) in new[]{("FXC_Smonk_E_Equip",104),("FXC_Smonk_E_Cast",63),("FXC_Smonk_Q_Equip",27),("FXC_Smonk_Q_Fire",6),("FXC_Smonk_Q_FireInput",7),("FXC_Smonk_C_Reactive_CastOutro",17),("FXC_Smonk_X_ReactiveRes_Repositioning",5),("FXC_Smonk_X_Escape_Deactivate",5)})
    Check($"recorded_{leaf}_count",effects.Count(e=>e.Fxc.EndsWith('/'+leaf,StringComparison.Ordinal))==count);
   var played=0;var correctlyAnchored=0;
   foreach(var nativeAbility in ability.Abilities.Values.Where(a=>a.Agent=="Smonk"))
   foreach(var edge in effects.Where(e=>nativeAbility.Montages.Any(m=>m.Fxc==e.Fxc)))
   {
    played++;var equipment=data.EquipmentIntervals.FirstOrDefault(e=>e.CharacterGuid==edge.CharacterGuid&&e.ClassName==nativeAbility.EquipmentClass&&edge.PlayMs>=e.StartMs&&edge.PlayMs<e.EndMsExclusive);
    if(equipment is null)continue;
    if(AbilityViewmodels.Instances(ability,nativeAbility,equipment,edge.PlayMs+1).Any(i=>i.Fxc==edge.Fxc&&i.StartMs==edge.PlayMs&&!i.Ended&&i.Weight>0))correctlyAnchored++;
   }
   Check("all_234_native_hand_animation_edges_anchor_to_haven",played==234&&correctlyAnchored==played);
   var ghost=effects.SingleOrDefault(e=>e.CharacterGuid==1320&&e.PlayMs==451075&&e.Fxc.EndsWith("/FXC_Smonk_X_CosmeticResMeshSwap",StringComparison.Ordinal));
   var shortReposition=effects.SingleOrDefault(e=>e.CharacterGuid==1320&&e.PlayMs==960214&&e.Fxc.EndsWith("/FXC_Smonk_X_ReactiveRes_Repositioning",StringComparison.Ordinal));
   Check("ultimate_ghost_uses_recorded_stop_edge",ghost?.StopMs==454575);
   Check("cancelled_reposition_keeps_recorded_8ms_not_native_2s",shortReposition?.StopMs==960222);
  }
  return Write();
  int Write()
  {
   var passed=checks.Values.All(x=>x);File.WriteAllText(Path.Combine(output,"haven-clove-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,NoGpu=true,NoSceneImport=true},new JsonSerializerOptions{WriteIndented=true}));
   foreach(var check in checks)Console.WriteLine((check.Value?"PASS ":"FAIL ")+check.Key);return passed?0:1;
  }
 }
}
