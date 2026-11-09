using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Source-only fixtures prepared for the normal CPU runner. No assets, rigs,
// poses, scene window or GPU are needed to exercise these phase contracts.
internal static class HavenOmenSmokeVerification
{
 internal static int Run(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new Omen smoke verification output directory.");
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();void Check(string key,bool value)=>checks.Add(key,value);
  const string prefix="/Game/Characters/Wraith/S0/VFX/Ability_E/";
  var templates=new Dictionary<string,string>{{"AllyParticle",prefix+"Wraith_4_DomeTwist_ALLY_VFX"},{"EnemyParticle",prefix+"Wraith_4_DomeTwist_FOE_VFX"},{"EndAllyParticle",prefix+"Wraith_4_DomeTwistOutro_ALLY_VFX"},{"EndEnemyParticle",prefix+"Wraith_4_DomeTwistOutro_FOE_VFX"}};
  var component=new NativeVfx.Component("ParticleSystem_GEN_VARIABLE","ParticleSystemComponent",null,null,default,default,new(.82,.8200001,.8200001),true,templates["AllyParticle"],null,[]);
  var actor=new NativeVfx.Actor(NativeVfxScene.OmenSmokeZone,[component],new Dictionary<string,double>{{"SmokeDelayTime",.3},{"SmokeDuration",14.7},{"SmokeContractDuration",1}},default,[],templates);
  var zone=new AbilityData.Object(3990,NativeVfxScene.OmenSmokeZone,"Default__Zone_Wraith_4_Smoke_C","world_object",54084,70087,true,new Point3D(6798.9,8349.3,289.7),0,1114);
  var ally=NativeVfxScene.OmenSmokePhases(actor,zone,true,out var truncated);var enemy=NativeVfxScene.OmenSmokePhases(actor,zone,false,out _);var unknown=NativeVfxScene.OmenSmokePhases(actor,zone,null,out _);
  Check("omen_direct_template_family_only",NativeVfxScene.IsOmenSmokeZone(actor)&&!NativeVfxScene.IsOmenSmokeZone(actor with{Path="/Game/Characters/Wushu/S0/Ability_4/GameObject_Wushu_4_SmokeZone"}));
  Check("native_component_transform_preserved",NativeVfxScene.OmenSmokeComponent(actor)==component);
  Check("loop_and_outro_require_actual_staged_systems",NativeVfxScene.OmenSmokeTemplatesReady(actor,true,path=>templates.Values.Contains(path))&&!NativeVfxScene.OmenSmokeTemplatesReady(actor,true,path=>path==templates["AllyParticle"])&&!NativeVfxScene.OmenSmokeTemplatesReady(actor,true,_=>false));
  Check("missing_native_templates_fail_soft",!NativeVfxScene.OmenSmokeTemplatesReady(actor with{Templates=new Dictionary<string,string>()},true,_=>true));
  Check("hidden_loop_is_not_enabled_by_the_adapter",!NativeVfxScene.OmenSmokeTemplatesReady(actor with{Components=[component with{Visible=false}]},true,_=>true));
  Check("unknown_parent_or_socket_is_not_silently_discarded",!NativeVfxScene.OmenSmokeTemplatesReady(actor with{Components=[component with{Parent="NonidentityParent"}]},true,_=>true)&&!NativeVfxScene.OmenSmokeTemplatesReady(actor with{Components=[component with{Socket="UnresolvedSocket"}]},true,_=>true));
  Check("normal_life_native_loop_and_outro",!truncated&&ally.Count==2&&ally[0].Start==.3&&ally[0].Stop==14.7&&ally[1].Start==15&&ally[1].Stop==1&&ally.All(p=>p.End==16.003));
  Check("native_team_templates_selected",ally[0].System==templates["AllyParticle"]&&ally[1].System==templates["EndAllyParticle"]&&enemy[0].System==templates["EnemyParticle"]&&enemy[1].System==templates["EndEnemyParticle"]&&unknown[0].System==templates["AllyParticle"]);
  Check("no_phase_before_delay_or_after_recorded_owner_close",!NativeVfxScene.OmenSmokePhaseActive(ally[0],.299)&&NativeVfxScene.OmenSmokePhaseActive(ally[0],.3)&&NativeVfxScene.OmenSmokePhaseActive(ally[1],15)&&ally.All(p=>!NativeVfxScene.OmenSmokePhaseActive(p,16.003)));
  var early=NativeVfxScene.OmenSmokePhases(actor,zone with{EndMsExclusive=62084},true,out var earlyClose);
  Check("early_recorded_close_never_invents_outro",earlyClose&&early.Count==1&&early[0].Stop==7.7&&early[0].End==8);
  Check("close_before_native_delay_draws_nothing",NativeVfxScene.OmenSmokePhases(actor,zone with{EndMsExclusive=54284},true,out _).Count==0);
  var bound=NativeVfxScene.OmenSmokePhases(actor,zone with{EndRecorded=false},true,out _);
  Check("unrecorded_replay_bound_never_invents_outro",bound.Count==1);
  Check("reverse_queries_do_not_change_phase_plan",ally.SequenceEqual(NativeVfxScene.OmenSmokePhases(actor,zone,true,out _))&&early.SequenceEqual(NativeVfxScene.OmenSmokePhases(actor,zone with{EndMsExclusive=62084},true,out _)));
  // Synthetic considers every named mesh present. A supplied projection mesh
  // must not make an authored decal drawable as ordinary particle geometry.
  const string emitters="""
  [{"name":"projector","typedata":{"type":"ParticleModuleTypeDataMesh","properties":{"bIsDecal":true,"Mesh":{"ObjectPath":"/Engine/EngineMeshes/ParticleCube.2"}}}},
   {"name":"ordinary","typedata":{"type":"ParticleModuleTypeDataMesh","properties":{"bIsDecal":false,"Mesh":{"ObjectPath":"/Game/Fixture/Mesh.2"}}}}]
  """;
  var meshEmitters=NativeVfx.Synthetic("/Verification/DecalMeshType",emitters).Emitters;
  Check("authored_decal_is_not_drawn_as_mesh_when_geometry_is_present",meshEmitters is [{Kind:"unsupported",Mesh:"/Engine/EngineMeshes/ParticleCube"},{Kind:"mesh",Mesh:"/Game/Fixture/Mesh"}]);
  File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=checks.Values.All(x=>x),Checks=checks,Scope="CPU direct-template phase/readiness fixtures only. Runtime hook, native assets, material graph and pixels remain separate acceptance."},new JsonSerializerOptions{WriteIndented=true}));
  return checks.Values.All(x=>x)?0:1;
 }
}
