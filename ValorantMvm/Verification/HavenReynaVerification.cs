using System.Text.Json;
namespace ValorantMvm;

// CPU-only acceptance on the actual Haven pack and replay-scoped source FXCs. No map import or GPU rendering.
static class HavenReynaVerification
{
 const string Haven="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
 const string Leer="/Game/Characters/Vampire/S0/Ability_4/GameObject_Vampire_4_NearsightAOE_Source";
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();void Check(string name,bool value)=>checks[name]=value;
  Check("source_haven_replay_active",ReplayPacks.Active.ReplaySha256==Haven);if(!checks.Values.All(x=>x))return Write();
  var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var windows=AgentKitStates.All();var effects=NativeVfx.LoadBundled().RecordedEffects;
  var bodies=data.PresentationWorldObjects;var eyes=bodies.Where(o=>o.ClassPath==Leer).ToArray();var orbs=bodies.Where(AgentKitStates.IsSoulOrb).ToArray();
  Check("reyna_recorded_character_identity",match.Players[2].CharacterGuid==806&&match.Players[2].AgentCodename==AgentKitStates.Reyna);
  Check("original_678_actor_layer_preserved",data.WorldObjects.Count==678);
  Check("all_20_leer_source_eyes_restored",eyes.Length==20&&eyes.All(o=>o.ContextCharacterGuid==806));
  var eyeActor=NativeVfx.LoadBundled().ActorFor(Leer);Check("one_native_Leer_perspective_at_a_time",eyeActor is not null&&new bool?[]{true,false,null}.All(ally=>eyeActor.Components.Count(c=>c.Type=="ParticleSystemComponent"&&c.Visible&&AgentKitStates.LeerComponentVisible(Leer,c.Name,ally))==1));
  Check("six_usable_pools_and_one_hidden_autoheal_pool",orbs.Length==6&&bodies.Count(o=>o.ClassPath==AgentKitStates.ReynaQ+"GameObject_Vampire_Q_Heal_HealPool_AutoActivate")==1);
  Check("no_rotation_omission_relabelled_as_source_object",!data.WorldObjects.Any(o=>o.ClassPath==Leer||o.ClassPath.Contains("GameObject_Vampire_Q_Heal_HealPool",StringComparison.Ordinal)));
  Check("20_actual_leer_throws_not_40_equipment_intervals",effects.Count(e=>e.Player==2&&e.Path=="/Game/Characters/Vampire/S0/Ability_4/FXC_Vampire_4_NearsightAOE_Throw")==20&&data.EquipmentIntervals.Count(e=>e.Player==2&&e.ClassName=="Ability_Vampire_4_NearsightAoE")==40);
  foreach(var (start,activeEnd,end,variant,orb) in new[]{(599022L,600514L,601115L,"invis",15368),(695405L,696906L,697507L,"invuln",16984),(703922L,705419L,706021L,"invuln",17088)})
  {
   var d=windows.SingleOrDefault(w=>w.Player==2&&w.Kind=="dismiss"&&w.StartMs==start);var outro=windows.SingleOrDefault(w=>w.Player==2&&w.Kind=="dismiss_end"&&w.StartMs==activeEnd);
   Check($"dismiss_{start}_exact_variant_active_outro_pool",d is not null&&d.ActiveEndMs==activeEnd&&d.EndMs==end&&d.Variant==variant&&d.Orb?.ActorGuid==orb&&outro is not null&&outro.Recorded&&outro.EndMs==end);
  }
  foreach(var (start,castEnd,stop) in new[]{(571029L,572029L,620076L),(1656355L,1657355L,1665856L)})
  {
   var cast=windows.SingleOrDefault(w=>w.Player==2&&w.Kind=="empress_cast"&&w.StartMs==start);var active=windows.SingleOrDefault(w=>w.Player==2&&w.Kind=="empress"&&w.StartMs==start);
   Check($"empress_{start}_source_cast_start_and_stop",cast is not null&&active is not null&&cast.EndMs==castEnd&&active.EndMs==stop&&active.Recorded);
   if(active is not null)Check($"empress_{start}_reverse_seek_edges",new[]{stop,start,stop-1,start-1,castEnd}.All(t=>active.Active(t)==(t>=start&&t<stop)));
  }
  var heal=windows.SingleOrDefault(w=>w.Player==2&&w.Kind=="devour");var auto=windows.SingleOrDefault(w=>w.Player==2&&w.Kind=="devour_auto");
  Check("devour_exact_source_clock_and_context_pool",heal is not null&&heal.Recorded&&heal.StartMs==1208733&&heal.EndMs==1211725&&heal.Orb?.ActorGuid==28708);
  Check("automatic_heal_uses_recorded_context_without_Q_cast",auto is not null&&auto.Recorded&&auto.StartMs==598464&&auto.EndMs==600358&&auto.Orb?.ActorGuid==15392);
  var owner=NativeVfxScene.OwnerEffects();
  Check("devour_beam_starts_at_source_play_not_Q_unequip",owner.Any(e=>e.Player==2&&e.Container==AgentKitStates.ReynaQ+"FXC_Vampire_Q_BloodPoolInUse"&&e.StartMs==1208733&&e.StopMs==1211725&&e.Orb?.ActorGuid==28708));
  Check("empress_owner_effect_includes_cast_and_stops_at_death",owner.Any(e=>e.Player==2&&e.Container==AgentKitStates.ReynaX+"FXC_Vampire_X_Frenzy_WorldPostProcess"&&e.StartMs==571029&&e.StopMs==620076&&e.HardEndMs==620076));
  foreach(var t in new[]{600514L,599022L,600513L,599021L,601115L})Check($"dismiss_body_reverse_seek_{t}",(AgentKitStates.BodyEffect(2,t)=="reyna_dismiss_hidden")== (t>=599022&&t<600514));
  var library=AbilityViewmodels.Load();Check("native_FP_library_present",library is not null);
  if(library is not null)
  {
   foreach(var leaf in new[]{"Ability_Vampire_4_NearsightAoE","Ability_Vampire_E_Escape","Ability_Vampire_Q_Heal","Ability_Vampire_X_Frenzy"})Check($"native_FP_{leaf}_has_complete_montages",library.Abilities.TryGetValue(leaf,out var ability)&&ability.Montages.Length>0);
   var edges=AbilityViewmodels.EffectsForReplay(library).Where(e=>e.CharacterGuid==806).ToArray();
   Check("FP_uses_current_replay_Leer_throw_edges",edges.Count(e=>e.Fxc.EndsWith("/FXC_Vampire_4_NearsightAOE_Throw",StringComparison.Ordinal))==20);
  }
  // Read the runtime catalog used by body rendering, rather than accepting a task-local staging artifact as mounted delivery.
  // Its loader already enforces /3P/ source paths, source skeleton pins and rejects FP provenance in a body clip.
  var tp=ThirdPersonAbilityAnimations.Load();var routes=tp.Routes.Where(r=>r.Agent==AgentKitStates.Reyna).ToArray();
  var clips=tp.Clips.Values.Where(c=>c.Name.StartsWith("ab3p:TP_Vampire_",StringComparison.Ordinal)).ToArray();
  Check("aggregate_mounts_all_20_native_Reyna_TP_clips",clips.Length==20&&clips.All(c=>!c.Additive&&c.Skeleton.Names.Length==121));
  Check("aggregate_mounts_all_34_native_Reyna_TP_routes",routes.Length==34&&routes.Select(r=>(r.Fxc,r.Montage)).Distinct().Count()==12&&routes.Select(r=>r.Montage).Distinct(StringComparer.Ordinal).Count()==10);
  Check("aggregate_Reyna_TP_routes_resolve_native_body_clips",routes.Length>0&&routes.All(r=>r.Segments.All(s=>s.Clip.StartsWith("ab3p:TP_Vampire_",StringComparison.Ordinal)&&tp.Clips.ContainsKey(s.Clip))));
  foreach(var (slot,count) in new[]{("UpperBody",10),("LowerBody",10),("Face",12),("FullbodyOverRide",2)})
   Check("aggregate_native_Reyna_slot_"+slot,routes.Count(r=>r.Slot==slot)==count);
  return Write();
  int Write()
  {
   var passed=checks.Values.All(x=>x);File.WriteAllText(Path.Combine(output,"haven-reyna-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,NoGpu=true,NoSceneImport=true},new JsonSerializerOptions{WriteIndented=true}));
   foreach(var (name,value) in checks)Console.WriteLine((value?"PASS ":"FAIL ")+name);return passed?0:1;
  }
 }
}
